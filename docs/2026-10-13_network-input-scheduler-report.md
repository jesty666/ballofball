# 局内输入排队优化

本轮处理服务端积压的移动、停止和吐球状态，同时保留每次分身的执行顺序。50 人、60 秒重度 UDP 弱网对照中，各客户端队列等待 P95 的平均值由 152.28 ms 降到 2.09 ms；整体输入确认 P95 的平均值由 633.69 ms 降到 591.46 ms。400 次分身全部获得执行确认。分身确认 P95 未改善，网络传输、重传与确认仍需继续优化。设置页没有修改，整体联机工作仍在进行。

这属于本项目权威服务端的调度优化，没有新增官方服务端输入合并或 wire 协议结论。范围沿用 [scope.md](../work/network_protocol_case/scope.md)，原始记录见 [E-047](../work/network_protocol_case/evidence/E-047.md)。

## 执行规则

- 每 tick 合并连续状态输入，选择最近的一条。
- 遇到尚未执行的 `split_action_seq` 时停止合并，在该 tick 执行这次分身。后面的分身留待后续 tick。
- `KeepDirection` 继承被替代样本中的最新明确方向或停止状态，避免松手后意外停止或恢复旧方向。
- 旧连续样本返回 `superseded`，`applied_tick=0`；实际选中样本返回 `processed`。结果仍按 `input_seq` 顺序可靠返回。
- 重基线、输入过期、重复输入和队列上限保留原来的拒绝或去重语义。重复输入只重发原结果。

`InputResult` 新增字段 5 `queue_micros`，测量从 `ReceiveInput` 入队到结果生成的耗时，包含本次模拟执行时间，不包含此前网络接收和 actor mailbox 等待。不能据此估算全部服务端处理时间。分身 `processed` 表示指令经过权威模拟；是否产生新球仍受体重、数量等游戏规则约束。

## 对照数据

两组均为 50 客户端、60 秒、初始质量 1000、持续吐球和分身。双向注入 60 ms 延迟、额外抖动、单包丢失、连续丢包、ACK 丢失与重复包；没有带宽限制，也不是公网。下表 P95 是各客户端 P95 的平均值，不是全体样本合并后的 P95。

| 指标 | 原 FIFO | 合并状态 |
|---|---:|---:|
| 权威更新 Hz | 24.995 | 24.994 |
| 队列等待 P95 | 152.28 ms | 2.09 ms |
| 输入结果往返 P95 | 633.69 ms | 591.46 ms |
| 分身结果往返 P95 | 466.72 ms | 474.43 ms |
| 执行确认的分身 | 381 | 400 |
| 重基线明确拒绝的分身 | 19 | 0 |
| 失败或被替代的分身 | 0 | 0 |
| 被替代的连续输入 | 未统计 | 23,797 |
| 场景更新间隔 P95 | 203.36 ms | 202.51 ms |

来源：`work/room_input_fifo_instrumented_20261013.json` 和 `work/room_input_coalesced_harsh_20261013.json`。这是一组相同 fixture 的对照，不能把两次随机场景、连接恢复差异归因于唯一因素。队列等待改善明确；分身网络确认未改善。

## 回归与手机验证

完整 `server/Verify.ps1` 通过，包含新调度测试、真实丢包 UDP socket、场景一致性以及 5 项 Node 业务集成测试。新增测试验证停止、吐球释放、方向继承、累计分身序号、独立 tick 执行、有序结果与重复结果去重。更新了旧的“每个输入都必须 processed”断言，改为逐个核对真正的分身动作和最终停止。另修复测试代理关闭时的 Windows UDP socket reset 竞态；没有改变生产 socket 策略。两次回归失败日志均保留。

普通 UDP 和 WebSocket 各 50 人 30 秒、弱 TCP 50 人 40 秒回归通过。测试继续核对输入确认、动作结果、短停顿追赶、重基线、重连、可见实体出生/移除和渲染位置连续性。

Android ARM64 IL2CPP 构建通过，新 APK 已安装到 Xiaomi 22081212C。两次 49 电脑客户端 + 1 手机 UDP LAN 采样均完成，但网络节奏有明显差异：

| 手机 30 秒采样 | 首次 | 复测 |
|---|---:|---:|
| FPS | 60.469 | 60.474 |
| 场景提交间隔 P95 | 164.43 ms | 50.92 ms |
| Pump P95 | 3.32 ms | 2.88 ms |
| 托管分配/帧 | 29,501 B | 38,660 B |
| GC 次数 | 29 | 35 |
| 全连接 UDP 重传 | 15 | 720 |
| 全连接基线提交 | 1 | 1 |

FPS 是帧间隔含 pacing 的采样，两次都使用 60 帧档。全连接计数包含预热，不等于仅 30 秒测量窗口。首次更新约成批到达，复测恢复约 25 Hz；未找到能证明原因的网络取证，不能声称 LAN 抖动已经修好，也不能把实体规模不同造成的分配差异当作优化成果。

真实 HOME 后台 10 秒、前台恢复、自动重连与观战目标恢复通过：`old_session=1 new_session=2 stale_actions=0 device=True`，完整应用 smoke `processed=92`。对应日志为 `work/input_coalesced_android_background_20261013.log`。

APK：`unity_ball/Builds/Android/CellGardenNetwork.apk`，61,354,139 B，SHA-256 `0d4d999a29d59fcfed9b946338b9a848bb89242e671c519ca67e36260a367cb9`。

## 证据链与复现

E-047 保存 30 项源码、DLL、日志、JSON 和截图的不可变副本，manifest SHA-256 为 `401cb333ee7cf9c1d636a471be18fd81b359555227c8d962e5df3145c1935389`。APK 记录身份，归档没有复制 APK。此前 E-046 的 34 项 hash 仍全部通过。

E-047 → F-093：连续状态合并消除旧状态排队，保留每次分身与明确结果语义。E-047 → F-094：手机新包通过应用恢复，但 LAN 场景到达节奏与重传次数仍有波动。调用路径 P-043 记录从输入入队、状态合并、模拟执行到客户端确认的顺序，详见 [case-handoff.md](../work/network_protocol_case/report/case-handoff.md)。

```powershell
# 先停止本项目常驻服务，避免 DLL 被占用。
./server/Stop-LocalServers.ps1
./server/Verify.ps1
& ./tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/input_recheck_harsh.json actions 1000 udp-harsh
./server/Sync-UnityProtocol.ps1
& E:/unityhub_assets/2022.3.62f3c1/Editor/Unity.exe -batchmode -nographics -quit -projectPath E:/ballofball/unity_ball -executeMethod Ball.Editor.NetworkVerification.BuildAndroid -logFile E:/ballofball/work/input_recheck_android_build.log
# 安装新包后运行手机采样；mobile-host 使用本机可达的 LAN 地址。
& C:/Users/Administrator/AppData/Local/Android/Sdk/platform-tools/adb.exe -s a402ea77 install -r unity_ball/Builds/Android/CellGardenNetwork.apk
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/input_recheck_mobile.json actions 1000 udp mobile mobile-host=192.168.110.24
./server/Start-LocalServers.ps1
./work/verify_network_background_android.ps1 -OutputName input_recheck_background
./work/archive_input_scheduler.ps1 -VerifyOnly
```

旧 FIFO 对照需使用 E-047 归档中的 FIFO测量 JSON；本轮归档保存最终合并实现，直接运行当前代码不会重新产生旧版本行为。

后续优先诊断手机 LAN 成批到达和偏高重传，再处理数据体积、每帧分配和发送预算。公网 NAT、独立多手机、Wi-Fi/蜂窝切换、长时间高实体负载和持久房间恢复仍未验收。
