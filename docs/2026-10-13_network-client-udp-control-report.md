# 客户端 UDP 控制发送与收包解耦

本轮将 Unity 客户端的 ACK 和快速重传交给已有的重传唤醒循环统一发送。可靠包集中到达时，仅保留一个待发 ACK 标记，发送时读取最新累计序号和选择位图；收包循环不再等待发送锁执行快速重传。真实 UDP 负例复现旧 ACK 任务积压，修改后验证了集中确认、重复包再次确认、空闲唤醒、快速重传期间继续收包和关闭取消。Android 构建、安装、局域网对局及后台/观战恢复通过。整体联机目标仍在进行，强弱网重传和确认延迟尚未解决。

范围沿用 [scope](../work/network_protocol_case/scope.md)，属于自建项目工程验证，flavor=null。本轮没有新增官方 wire 协议结论，也没有修改 E-043 原生回放确认的 RTT/RTO 算法。检查当前源码发现客户端已使用 `GetRetryWaitMillis` 截止时间等待；历史 E-052 对客户端 50ms 轮询的描述不能直接用于当前代码。

## 实现

旧 `ReceiveUdpLoopAsync` 为每个可靠包启动 `SendUdpAckOnlyAsync`。每个任务都有独立取消源、定时器和发送锁等待；发送被占用时，多条任务最终发送相同的最新 ACK。检测到快速重传后，收包循环还直接等待 `FlushUdpRetriesAsync`，阻止后续 UDP 数据读取。

现在 `udpGate` 同时保护可靠窗口和 `udpAckPending`。收到可靠包，包括重复包，置位并唤醒现有 `udpRetryWake`；窗口变化仍会唤醒重传截止时间计算。单一控制 worker 取得 `sendLock` 后构造当前 ACK、清除标记并收集到期重传，先发 ACK 再发重传。新包在发送期间到达会重新置位并唤醒下一次发送，不能被先前快照清除。没有延迟 ACK 的固定等待时间，也没有为每个包排入发送任务。

可靠消息序号、累计 ACK/32 位选择确认、CRC、分片、RTO、Karn 采样、退避、快速重传判定和输入执行顺序保持原实现。WebSocket 路径无修改。ACK 可以合并但不保证任意流量都减少同一比例的包量；发包仍受发送锁、socket 和 OS 调度约束。

## 验证

`ClientUdpControlChecks` 接入完整回归，并提供 `--client-udp-control` 入口。测试使用真实回环 UDP 和生产收包/控制发送循环，反射仅用于注入 socket、可靠窗口和占用发送锁。

- 阻塞发送，先接收 96 个可靠包。旧实现失败于 `ACK burst queued redundant sends behind the lock`；修改后释放锁只发一个累计序号 95 的 ACK。该条件有意制造发送积压，不代表一般网络流量能减少 96 倍。
- 丢弃上一 ACK，再送重复包，仍返回确认；随后空闲发送新包得到序号 96 的确认。
- 丢弃上行序号零，选择确认三个后续包，触发快速重传；发送锁保持占用时再发送下行可靠包，确认收包继续推进。释放锁后恰好重传缺口，远端按顺序收到四条消息。
- worker 等待发送锁时关闭连接，收包和发送任务在测试期限内完成，没有运行错误。

完整 .NET 回归通过，包含真实 UDP 丢包/乱序、基线分片、重连、输入调度、吞噬/吃豆/吐球/分身复制与 WebSocket 发送优先级。Android ARM64 IL2CPP 构建通过，APK 已覆盖安装。Node 构建与全部五项业务/真实房间集成测试通过，见归档 `udp_control_business_checks_20261013.log`。

| 同一新版房间服务，50 座位 | 新版强弱网首次 | 旧版客户端对照 | 新版强弱网复测 |
|---|---:|---:|---:|
| 测量时长 | 30s | 30s | 30s |
| 权威 Hz | 24.993 | 24.987 | 24.994 |
| 分身确认 | 400/400 | 400/400 | 400/400 |
| 拒绝输入 | 0 | 0 | 0 |
| 客户端重传总数 | 50026 | 49842 | 49531 |
| 各连接输入确认 P95 平均 | 446.87ms | 442.63ms | 443.99ms |
| 各连接分身确认 P95 平均 | 348.72ms | 338.39ms | 345.77ms |
| 各连接场景间隔 P95 平均 | 196.38ms | 198.71ms | 201.15ms |
| 完整 fixture | PASS | FAIL：停顿后未提交新基线 | PASS |

所有强弱网组双向注入 60ms 延迟、丢包、突发丢包、重复、额外乱序和 ACK 丢失；没有限制带宽。旧客户端 DLL 哈希与 E-053 不可变归档一致，新旧都连接本轮同一新版服务 DLL。旧版恢复失败记录完整保留，不能将它当作全面通过的对照，也不能凭新版两次恢复成功声称修复了该非确定性失败。实体/包轨迹不同，表内百分位是各连接统计的平均值，没有证明这次改动降低端到端长尾延迟。高重传量在旧版对照中同样存在。

手机局域网 49 PC + 1 手机的 55 秒 fixture 通过，PC 分身 392/392、拒绝零。手机自身 30 秒测量约 60.465 FPS、19001.88 B/frame、GC 20、重传 54、场景间隔 P95 51.52ms、Pump P95 1.8312ms。截图实际显示皮肤、名字、彩豆、吐球、HUD。这个动态场景没有旧 APK 同条件对照，不支持将分配或重传下降全部归因于 ACK 合并。

手机后台 10 秒恢复：`old_session=1 new_session=2 stale_actions=0`，观战恢复 `target=6`，应用 smoke `processed=81`。此生命周期检查通过 ADB reverse 使用 WebSocket，不能代替 UDP 网络切换验收。另有新版 50 人/30 秒 WebSocket 动作负载作为回退验证，分身 400/400、拒绝零、权威 24.993Hz，原始 JSON 保留。

## 产物与复现

APK：`unity_ball/Builds/Android/CellGardenNetwork.apk`，61363635 字节，SHA-256 `66e4eb6b3d6d1cbf40951d3feddcdecad252ade732b8c66443c769c76328f8ad`。归档保存 APK 身份，未重复复制 APK 本体。服务端源码未改变，本轮没有重启常驻服务或停止其他 Unity 项目。

在 `E:/ballofball` 执行：

```powershell
& ./tools/dotnet/dotnet.exe run --project server/tests/Ball.DomainChecks.csproj -c Release --artifacts-path E:/ballofball/work/udp_control_artifacts_20261013 -- --client-udp-control
& ./tools/dotnet/dotnet.exe run --project server/tests/Ball.DomainChecks.csproj -c Release --artifacts-path E:/ballofball/work/udp_control_artifacts_20261013
& ./tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release --artifacts-path E:/ballofball/work/udp_control_artifacts_20261013
$env:BALL_ROOM_SERVER_DLL='E:/ballofball/work/udp_control_artifacts_20261013/bin/Ball.RoomServer/release/Ball.RoomServer.dll'
& ./tools/dotnet/dotnet.exe work/udp_control_artifacts_20261013/bin/Ball.RoomLoad/release/Ball.RoomLoad.dll 30 50 work/udp_control_repro.json actions 1000 udp-harsh
& ./work/archive_client_udp_control.ps1 -VerifyOnly
```

手机 profile 需要连接设备 `a402ea77`、可达电脑的当前 LAN IPv4、新版 APK，命令额外使用 `55 50 ... actions 1000 udp mobile mobile-host=192.168.110.24`。重新运行负载前应等待其他负载 fixture 完成。后续仍需上行延迟归因、拥塞与发送预算、分配/GC、独立双手机、公网 NAT、TLS/WSS、Wi-Fi/蜂窝切换及持久恢复验证。

## Evidence → Finding → Path

[E-054](../work/network_protocol_case/evidence/E-054.md) 保存本轮源码、实际新旧 DLL、负例、完整回归、强弱网对照、手机数据、平台构建和生命周期日志。各文件 SHA-256 与 APK 身份见 [manifest](../work/network_protocol_case/evidence/artifacts/client_udp_control_e054/manifest.json)，历史官方重传依据继续引用 E-043。

F-108：severity=n/a_re，status=validated，confidence=high，location=`RoomConnection.ReceiveUdpLoopAsync / FlushUdpControlAsync / RetryUdpLoopAsync`，evidence_ids=[E-054]。单一控制发送 worker 将 ACK 等待任务数量限制为常量，并使快速重传等待期间收包继续进行；重复确认和原可靠顺序通过真实 UDP 测试。

F-109：severity=n/a_re，status=validated，confidence=high，location=`ClientUdpControlChecks / RoomLoad / Android application`，evidence_ids=[E-054]。本地回归、手机渲染和生命周期证据支持集成可用；强弱网高重传、数百毫秒确认长尾以及旧版一次恢复失败均保留，没有证明端到端性能收益或生产网络可靠性。

P-050：path_type=callflow。UDP 可靠包 → 可靠窗口校验/去重 → 一个 ACK 待发标记与既有 wake 信号 → 收包继续解析独立 envelope → 控制 worker 在发送锁后捕获最新 ACK 与到期重传 → 原可靠协议发送 → 生产客户端与房间/手机回归 → 证据归档。
