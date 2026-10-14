# 局内 UDP 场景接收缓冲优化

本轮去掉手机 latest-state 通道每个 UDP 分片的 payload 复制，复用有界拼接缓冲。固定 12 KB 消息的解码与重组测试中，预热后分配从 owned API 的 24,376 B/消息降至 borrowed API 的 0 B/消息。真实手机新版两次采样约 60.48 FPS、24.9～25.1 KB/帧、30 秒 GC 25 次；旧包样本为 38.8 KB/帧、35 次。实体与收包量不同，不能把全部下降归因于本轮改动。场景提交间隔 P95 仍约 83 ms，网络延迟未解决。

范围沿用 [scope.md](../work/network_protocol_case/scope.md)。这是自建联网工程优化，没有新增官方服务端行为或 wire 协议结论，报告采用 `flavor=null`。设置页不在范围内。

## 缓冲与所有权

`DatagramProtocol.TryDecodeBorrowed` 完整执行原来的版本、长度和 CRC 检查，返回空 payload 的包头以及指向原始接收数组的 `ArraySegment<byte>`。原有 `TryDecode` 仍返回拥有独立 payload 数组的包，用于可靠通道及已有调用者。

`DatagramLatestChannel.ReceiveBorrowed` 同步读取分片，将内容写到通道自己的可复用拼接数组。返回 segment 的 Count 是消息长度，而不是数组容量。完成、被更新消息淘汰和乱序窗口淘汰的缓冲都可回收。复用时重置完整分片标记，单独记录 Total 和 PartCount，避免大消息后的短消息泄露旧尾部或无法完成。

不完整拼接最多 8 条；活跃、池中、最后借出的拼接对象合计最多 9 个。每个 byte buffer 最多 256 KiB，因此拼接 byte buffer 的理论上限约 2.25 MiB/连接，另有少量分片标记和集合开销。首次接收、增长及并发不完整消息仍会分配，不能声称所有场景下始终零分配。

借出结果仅在下一次 Receive 之前有效。Unity 在接收线程上立即使用 Protobuf 的数组区间 API 解析，再把独立 Envelope 入队；主线程 Pump 不持有可复用网络数组。测试保留已解析的长字符串与 ByteString，随后复用底层缓冲，验证原消息不变。

原有 `Receive(DatagramPacket,List<byte[]>)` 兼容 API 为结果复制独立数组，保证调用者保留旧结果时不会被后续接收覆盖。可靠通道仍复制非空 payload，再按原有顺序和 ACK 规则处理。latest-state 无 ACK 字段，单独处理不会跳过可靠 ACK 确认。消息编码与 BALL v2 格式未改。

## 固定输入测试

3,000 条预先编码的 12,000 B 消息，各分片逆序到达，预热 100 条。两条路径读取完全相同的编码数组；计时和分配不含消息生成。

| 指标 | owned 兼容 API | borrowed API |
|---|---:|---:|
| 分配/消息 | 24,376 B | 0 B |
| 总耗时 | 992.68 ms | 1,019.77 ms |
| 处理 P95 | 0.3684 ms | 0.3487 ms |

来源：`work/latest_borrowed_allocation_pass_20261013.log`。这是最终代码的两种 API 对照，不能叫做完整历史版本或手机运行时对照。不含 socket、Protobuf、场景 Apply、渲染或服务器模拟。CPU 总耗时没有改善，不声称整体帧率提升；结果支持减少该段分配。

## Android 实测

Xiaomi 22081212C，Android ARM64 IL2CPP Development、Vulkan、2712×1220、60 帧档。每个房间 50 席位，49 PC 加一手机、初始质量 1000、持续移动/吐球/分身。负载约 60 秒，手机预热后采样约 30 秒。

| 指标 | 旧 APK | 新 APK | 新 APK 复测 |
|---|---:|---:|---:|
| FPS | 60.482 | 60.484 | 60.480 |
| 平均托管分配/帧 | 38,831 B | 25,074 B | 24,868 B |
| GC 次数 | 35 | 25 | 25 |
| 测量窗口接收字节 | 7,325,184 | 5,447,962 | 5,346,929 |
| 可见球峰值 | 87 | 76 | 83 |
| 可见吐球峰值 | 369 | 343 | 346 |
| 场景提交间隔 P95 | 82.62 ms | 83.60 ms | 83.04 ms |
| 全连接重传 | 23 | 26 | 23 |

来源：`latest_borrowed_mobile_{before,after,recheck}_20261013_mobile.json`。旧包 SHA-256 见 E-048，为 `142f95a58251355f1d7cbbacf9e852317242c1255f79b52be16f7b049bccf976`。新包身份见下文。

复测前约 30 秒还同时运行了独立 50 人 WebSocket fixture，属于额外 PC 负载，不能作为严格单变量对照。各次场景、收包体积、实体峰值不同；手机平均分配下降只作观测，固定输入 benchmark 才隔离了本轮缓冲差异。FPS 含 pacing，GC recorder 有效；更新间隔和重传未证明改善。Protobuf 对象、socket 接收数组和其他局内对象仍会分配。

## 正确性与构建

- 完整 `server/Verify.ps1` 通过，含权威模拟、吃豆/吞噬、分身/吐球、死亡/复活、最新状态重组与五项 Node 集成测试。
- borrowed 专项验证 CRC、引用区间、尺寸增长/缩小、准确长度、16 位回绕、owned 结果保留、排队 Protobuf 生命周期以及活跃/池中/借出合计上限。
- 追加 bounded-pool 检查后的最终 domain suite 通过；没有再修改运行时源码。
- 50 人 60 秒 harsh UDP 通过：400 次分身全部获执行确认，零分身失败/重基线拒绝；短停顿、重基线和重连检查通过。总输入另有 93 条拒绝，不等于分身拒绝。该样本与 Unity 构建重叠，权威频率 24.49 Hz，不是独立生产容量认证。
- 50 人 30 秒 WebSocket 回归通过。
- Windows 与 Android 构建通过，新包已安装；真实 HOME 10 秒恢复 `old_session=1 new_session=2 stale_actions=0`，观战 target=6，应用 smoke processed=82。

中间 nullable 编译失败和 DLL 被本项目常驻进程锁定的失败日志均保留。修正 nullable 标注，使用本项目 Stop/Start helper 重编译后恢复服务；未关闭用户其他 Unity 项目。

APK：[CellGardenNetwork.apk](../unity_ball/Builds/Android/CellGardenNetwork.apk)，61,360,962 B，SHA-256 `0fd83d604f602f060e9476920cd059360525a592bcd1134f54ead12d8d614fde`。归档记录 APK 身份，不复制 APK 本体。

## 证据与复现

[E-049](../work/network_protocol_case/evidence/E-049.md) 归档代码、协议 DLL、测试、日志、手机 JSON 与截图。E-049 → F-098 记录借用缓冲的所有权及有界复用；E-049 → F-099 记录 mobile 结果与未改善的网络间隔；P-045 记录从校验 datagram、拼接、同步解析到独立消息入队和原子场景提交的路径。完整字段见 [case-handoff.md](../work/network_protocol_case/report/case-handoff.md)，进度见 [timeline.md](../work/network_protocol_case/timeline.md)。

```powershell
./server/Stop-LocalServers.ps1
./server/Verify.ps1
& ./tools/dotnet/dotnet.exe run --no-build --project server/tests/Ball.DomainChecks.csproj -c Release -- --latest-allocation
./server/Sync-UnityProtocol.ps1
& ./tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/latest_buffer_harsh_recheck.json actions 1000 udp-harsh
& E:/unityhub_assets/2022.3.62f3c1/Editor/Unity.exe -batchmode -nographics -quit -projectPath E:/ballofball/unity_ball -executeMethod Ball.Editor.NetworkVerification.BuildAndroid -logFile E:/ballofball/work/latest_buffer_android_recheck.log
# 核对 Unity log 的真实退出状态后安装。
& C:/Users/Administrator/AppData/Local/Android/Sdk/platform-tools/adb.exe -s a402ea77 install -r unity_ball/Builds/Android/CellGardenNetwork.apk
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/latest_buffer_mobile_recheck.json actions 1000 udp mobile mobile-host=192.168.110.24
./server/Start-LocalServers.ps1
./work/verify_network_background_android.ps1 -OutputName latest_buffer_background_recheck
./work/archive_latest_buffers.ps1 -VerifyOnly
```

接下来继续处理 Protobuf/局内分配、快照大小、上行延迟和可靠确认等待。PC 入站捕获覆盖不足仍未解决；公网 NAT、独立两手机、无线切换、持续高实体压力和持久恢复未验收。WI-006 保持进行中。
