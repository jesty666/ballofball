# 局内操作确认发送优先级

本轮为自建 WebSocket 房间发送端增加有界操作确认队列，避免 `InputResult` 排在尚未发送的场景消息和替换基线分块之后。首次基线之前的结果仍遵守 FIFO，确认消息彼此保持顺序；连续最多发送 8 条确认后，让出一条普通消息。模拟、客户端协议和 UDP 可靠窗口规则不变。本轮没有新增官方 wire 协议或官方服务端调度结论。整体联机目标仍在进行。

范围沿用 [scope](../work/network_protocol_case/scope.md)。本次是工程优化验证，报告 flavor=null；官方依据仍来自已有原生逆向报告，不把本项目的 8 条突发预算声称为官方参数。

## 实现与顺序边界

`Peer.SendPriority` 使用容量 32 的独立 FIFO，普通队列容量 128，两者与正在发送的消息共享 4MiB 字节预算。`sendGate` 保护入队、出队、字节记账和关闭，信号只在成功入队时释放；发送循环退出时排空未发送缓冲。每条发送保留 5 秒超时，调用 `Stop` 会取消正在等待或发送的任务。优先级只能越过应用层尚未发送的数据，无法抢占已进入 TCP/WebSocket 的消息。

`RoomActor.RecordResult` 和重复输入的缓存结果使用同一发送入口。正常客户端首次完整基线提交后可使用优先队列，替换基线期间仍保留该资格。若客户端曾在首次基线提交前发输入，该会话的所有确认固定走普通 FIFO，避免初始 `resync_rejected` 被后续优先结果超越。正常客户端本来就不会在 `Scene.Ready=false` 时提交输入。

客户端 `AcceptInputResult` 要求严格连续 `input_seq`，并与 in-flight 队首一致。替换基线组装期间 `Scene.Ready` 仍为 true，合法同会话确认可以先于场景提交到达。UDP 的 `IRoomPeer.SendPriority` 默认仍调用普通 `Send`，未增设会破坏可靠序号的优先通道。

## 验证结果

`PeerSendSchedulingChecks` 已接入完整 .NET 回归，并支持 `--peer-send-scheduling` 独立入口：

- 阻塞首条发送，排入 16 条场景与 10 条确认，严格核对实际发送序列：8 条确认、一条场景、剩余确认，再继续场景 FIFO。
- 空闲后重复唤醒、普通队列恢复、两队列容量、总字节上限、超大单包、关闭后拒绝、发送失败、5 秒超时、在途取消与缓冲清理。
- 100 次正常/优先入队与 Stop 并发竞态，无保留字节或关闭后重新入队。
- 真实 RoomActor 首次基线资格、提前输入拒绝、已提交输入执行、重复输入缓存结果、替换基线期间控制保留及同通道结果。
- 真实本地 TCP/WebSocket 与生产 `RoomConnection`：256164 字节替换基线分成 8 块；阻塞开始消息，在后续分块前插入操作确认。客户端在分块装配中接受该确认，完成 SHA-256 基线提交，继续发送下一次分身并接受连续确认。

最后一项使用真实 WebSocket 帧和生产发送循环，服务端在测试中构造合法确认，动作执行由独立 actor 与负载回归验证。这不是官方服务器测试。完整回归中的释放到完整提交约 54.74ms 仅是该次本机调度观察，不能当作网络延迟收益。

完整 .NET 测试退出码 0，涵盖原 UDP 丢包重传、输入刷新、所有权与会话隔离、场景 hash、完整/紧凑两种 75-commit 游戏流程，以及分片基线。Node 5 项业务集成测试全部通过，包含登录注册、房间与匹配、在线权限、刷新令牌、观战与重连、真实 C# 房间和 C# 客户端。

| 50 人 / 30 秒 / 质量 1000 / 持续分身吐球 | WebSocket | UDP |
|---|---:|---:|
| 权威更新 Hz | 25.024 | 25.009 |
| processed 输入 | 31075 | 28458 |
| 拒绝输入 | 0 | 0 |
| 预期 / 确认分身 | 400 / 400 | 400 / 400 |
| 失败分身 | 0 | 0 |
| 各连接输入确认 P95 平均 | 66.21ms | 63.77ms |
| 各连接分身确认 P95 平均 | 51.64ms | 51.12ms |
| 各连接场景间隔 P95 平均 | 48.03ms | 48.09ms |

两组均为本机回归，重基线、短停顿和重连通过；没有注入公网带宽限制，也没有手机弱网对照。表中是每连接百分位的平均值，不能等同于合并总体 P95，不能由这两次负载推导优先队列带来多少毫秒普遍收益。确定性的收益是应用队列中确认能越过积压分块，且场景不被无限饿死。

## 当前运行与后续

所有测试使用隔离编译目录，新增 `BALL_ROOM_SERVER_DLL`、`BALL_CLIENT_SMOKE_DLL` 测试路径覆盖，使负载和 Node 联调能使用实际新版 DLL，不必在验证期间停止已有服务。完成验证后查询本地 `/internal/rooms` 为空，通过项目 Start/Stop 脚本更新服务。业务 PID 20484、房间 PID 34492，TCP 7080/7081、UDP 7082 已确认，健康检查通过。上一轮小球速度修正也随新版共享域 DLL 生效。用户另一个 Unity PID 25584 未停止。本轮没有新 Android 包，使用上一轮已安装 APK。

待完成的目标仍包括移动端 UDP 成批到达与高重传归因、客户端分配与 GC、拥塞及发送预算、独立双手机、公网 NAT、TLS/WSS、Wi-Fi/蜂窝切换和持久房间恢复。当前队列改善只涉及 WebSocket 回退通道。

## Evidence → Finding → Path

E-053 归档源码、实际 DLL、负载 JSON、完整回归、Node 日志、启动日志和本报告，见 [manifest](../work/network_protocol_case/evidence/artifacts/result_priority_e053/manifest.json)；每个文件包含 source、artifact_path、SHA-256。证据定义见 [E-053](../work/network_protocol_case/evidence/E-053.md)，时间线见 [timeline](../work/network_protocol_case/timeline.md)。

F-106：severity=n/a_re，status=validated，confidence=high，location=`Peer / RoomActor.RecordResult / SendInputResult`，evidence_ids=[E-053]。优先确认、严格 FIFO、公平预算与首次基线资格通过确定性发送及真实客户端检查。

F-107：severity=n/a_re，status=validated，confidence=high，location=`PeerSendSchedulingChecks / RoomLoad / Node real room`，evidence_ids=[E-053]。真实分块装配、50 人两传输动作确认和业务联调通过；证据仅证明本地范围，不覆盖手机弱网改善。

P-049：path_type=callflow。权威输入执行或缓存结果 → 首次基线资格与会话固定发送通道 → 有界确认 FIFO → 每 8 条让出普通场景 → WebSocket 二进制帧 → 客户端同会话验证与连续序号确认 → 替换基线装配提交后继续操作。

## 复现

从 `E:/ballofball` 运行：

```powershell
& ./tools/dotnet/dotnet.exe run --project server/tests/Ball.DomainChecks.csproj -c Release --artifacts-path E:/ballofball/work/priority_artifacts_20261013 -- --peer-send-scheduling
& ./tools/dotnet/dotnet.exe run --project server/tests/Ball.DomainChecks.csproj -c Release --artifacts-path E:/ballofball/work/priority_artifacts_20261013
& ./tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release --artifacts-path E:/ballofball/work/priority_artifacts_20261013
$env:BALL_ROOM_SERVER_DLL='E:/ballofball/work/priority_artifacts_20261013/bin/Ball.RoomServer/release/Ball.RoomServer.dll'
& ./tools/dotnet/dotnet.exe work/priority_artifacts_20261013/bin/Ball.RoomLoad/release/Ball.RoomLoad.dll 30 50 work/priority_ws_recheck.json actions 1000
& ./tools/dotnet/dotnet.exe work/priority_artifacts_20261013/bin/Ball.RoomLoad/release/Ball.RoomLoad.dll 30 50 work/priority_udp_recheck.json actions 1000 udp
& ./work/archive_result_priority.ps1 -VerifyOnly
```
