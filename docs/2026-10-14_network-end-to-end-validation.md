# 联机端到端验收记录

日期：2026-10-14。范围是自建 Node.js 业务服务、C# 权威房间、Unity Android 客户端和本机 ADB 设备。官方协议研究只用于行为、时序和同步设计依据；自建协议仍是 `ball.network.v1`，不宣称官方 wire 兼容。

本文 Android 设备 `a402ea77`、Windows 路径和 APK hash 均对应当时留档版本。当前开发机已迁至 Mac，初始配置阶段未接安卓设备，之后追加了两台手机调试；当前 Mac 的修复、构建与验收结果另见 [Mac 联机审查](2026-10-14_network-mac-review.md)，不能把下列历史手机结果视为新 APK 的重复验收。

## 已验证链路

- `server/Verify.ps1`：C# 房间/客户端构建、UDP 可靠性、输入序列、基线/增量、重连、观战、50 席位边界、Node 账号/房间/匹配/好友/邀请测试全部通过。
- Android 真机 `a402ea77`：安装 `unity_ball/Builds/Android/CellGardenNetwork.apk`，通过 ADB reverse 连接本机业务和房间 WebSocket。
- Android 真机 `a402ea77`：同一局域网 UDP 验证通过，电脑驱动 49 个桌面席位、手机占 1 个席位；这次使用 `udpEndpoint`，不是 ADB reverse 的 WebSocket 回退。
- 真机页面：注册/登录、联机大厅、在线列表、房间成员、准备/开局、局内同步、切后台、重连、观战目标恢复。
- 关键日志：
  - `BALL_NETWORK_BACKGROUND_READY session=1`
  - `BALL_NETWORK_SUSPENDED version=1`
  - `BALL_NETWORK_BACKGROUND_RECOVERED old_session=1 new_session=2 stale_actions=0 device=True`
  - `BALL_NETWORK_SPECTATOR_RESUME PASSED target=6`
  - `BALL_NETWORK_APPLICATION_SMOKE PASSED processed=98`
  - `BALL_NETWORK_ANDROID_BACKGROUND_VERIFY PASS`

## 复现

```powershell
Invoke-RestMethod http://127.0.0.1:7080/health
Invoke-RestMethod http://127.0.0.1:7081/health
& E:/ballofball/work/verify_network_background_android.ps1 -OutputName network_background_android_smoke_20261014_goal
```

原始日志：`work/network_background_android_smoke_20261014_goal.log`。

真机截图：`work/network_background_android_smoke_20261014_goal/`，包括 `register.png`、`lobby.png`、`online.png`、`room.png`、`gameplay.png`、`spectator.png` 和恢复截图。

## 当前协议边界

### 局域网 UDP 采样（2026-10-14）

原始结果：`work/room_network_20261014_replication_android_udp.json`。

- 50 席位、55 秒、权威 tick `25.012Hz`，处理输入 `51,465`，拒绝 `0`。
- `udpTransport=true`，收到分片 `482`，重传 `220`，未触发强制 UDP 丢包模式。
- 短停顿恢复 `24.1ms`、长停顿恢复 `70.0ms`，重基线和重连均通过。
- 最新状态复制保持连续，`peakVisibleBodies=163`、`peakVisibleFeeds=380`；该结果验证的是 Android 局域网传输和同步链路，不替代两台真实 Android 同房间或公网 NAT 验收。

### UDP 弱网房间采样（2026-10-14）

原始结果：`work/room_network_20261014_udp_loss.json`。该场景对 50 席位注入 UDP 丢包、重复和乱序，持续 55 秒并执行移动、分身和吐球动作。

- `udpTransport=true`，处理输入 `48,824`，拒绝 `0`；收到分片 `621`，重传 `8,681`。
- 重基线、短暂停顿和重连均恢复；该场景没有触发长暂停测试，因此不把长暂停恢复记为已验证。
- 峰值可见实体为 `280` 个球、`931` 个彩豆；客户端 Pump P95 为 `14.14ms`。

### 局域网服务启动入口（2026-10-14）

`server/Start-LocalServers.ps1` 现在支持 `-PublicHost` 与 `-BindHost`。使用 `192.168.110.24` 和 `0.0.0.0` 在隔离端口启动后，业务健康检查、房间健康检查和 UDP `0.0.0.0` 监听均通过；默认回环服务随后保持运行。该入口只验证地址发布和监听，不替代两台真实 Android 的端到端对局。

已固定的自建 v1 责任边界是：Node 负责账号、presence、好友、房间、匹配和一次性票据；C# 房间负责 40ms 权威模拟、输入序列、动作去重、基线/增量、AOI、UDP/WSS fallback、重连和观战；Unity 负责输入意图、插值、有限自移动预测和原子读模型提交。

尚未宣称完成的项目是公网 HTTPS/WSS、真实公网 NAT、两台真实 Android 同房间、50 客户端长时间高分身压力和公网弱网参数验收。房间 checkpoint 与业务恢复已有实现，进度和边界见 [房间恢复报告](2026-10-14_room-checkpoint-recovery.md)及 Mac 联机审查；它们不等于多宿主迁移或生产容灾。这些条件需要独立的部署环境与测试数据，不能用本机短测替代。

### 当前版本 Android 高分身复测（2026-10-14）

原始结果：`work/room_android_profile_20261014_current.json`。本次使用当前 APK、当前共享模拟和当前房间服务，手机 `a402ea77` 走局域网 UDP，49 个桌面客户端驱动其余席位，持续 55.25 秒，初始质量 16000。

- 权威 tick `24.9945Hz`；处理输入 `56,350`，拒绝 `0`，分身动作 `196/196` 确认，吐球动作 `51,502`。
- `udpTransport=true`，UDP 重传 `199`，短停顿恢复 `2.10ms`，长停顿恢复 `69.98ms`，重基线和重连均通过。
- 手机保持 `60.47 FPS`；帧间隔 P95 `17.35ms`，网络 Pump P95 `0.594ms`，渲染提交 P95 `0.608ms`。
- 手机收到最新状态 `873` 条，主动压缩 `23` 条；没有输入拒绝、分身重放或同步失败。

该结果证明当前局内同步在真实 Android UDP、多人高分身和持续吐球下可运行；它仍然不替代公网 NAT、双手机独立网络和长时间生产压测。

### 接收包装与场景哈希复用复测（2026-10-14）

本轮在 `RoomConnection` 中加入了 `Received` 包装对象池，并在 `ReplicatedScene.Hash` 中复用连接生命周期内的 `SHA256` 实例。对象池回归、Unity 完整验证和 Android ARM64 构建均通过；哈希复用后的包已覆盖安装到 `a402ea77`。

最新同条件 UDP profile：`work/room_android_profile_20261014_hash.json`。50 席位、49 个桌面驱动、手机初始质量 16000，持续 55 秒。权威频率 `24.9951Hz`，处理输入 `56,182`、拒绝 `0`，分身确认 `196/196`，吐球约 `51,356`；手机 `60.48 FPS`，GC `27`，网络 Pump P95 `0.8703ms`，渲染提交 P95 `0.6736ms`，托管分配均值 `16,047.6 B/frame`。短停顿、长停顿、重基线、重连、UDP 时序和最新状态恢复均通过。

该结果不能把绝对帧分配下降全部归因于哈希复用，因为两轮场景提交数量不同；按场景提交归一化后仍约 `22.9 KB/commit`。下一步的主要热点是 protobuf `ParseFrom` 及场景候选复制，而不是 `Received` 包装或 `SHA256.Create`。

### ACK 延迟物化复测（2026-10-14）

本轮验证了 `RoomConnection.Pump` 的 ACK 延迟物化：同一批主线程消息只为最后一个当前有效场景状态创建 `StateCommitted`，基线、输入结果、心跳、错误、重连和观战控制仍按原顺序处理。`ReplicatedScene.Apply(message, false)` 只负责原子提交，批处理结束后由 `IsCurrentState` / `CreateAcknowledgment` 生成确认，过时或被拒绝的状态不会被 ACK。

服务器 `Verify.ps1` 和 Unity `Ball.Editor.ProjectTools.Verify` 均通过。当前 Android UDP profile 原始结果为 `work/room_ack_android_profile_20261014.json`，手机采样为 `work/room_ack_android_profile_20261014_mobile.json`：50 席位、55.26 秒、权威 `24.9986Hz`，处理输入 `56,181`、拒绝 `0`，分身确认 `196/196`，吐球 `51,355`；短停顿、长停顿、重基线和重连均恢复。手机 `60.49 FPS`，Pump P95 `0.7426ms`，渲染提交 P95 `0.736ms`，GC `37`，主动压缩过时状态 `1` 条。

该 profile 是局域网 UDP 和一台真实 Android 加 49 个桌面驱动客户端的验证，不替代两台真实 Android、公网 NAT、HTTPS/WSS 或长时间生产压测。

### ACK 版本 Android 生命周期冒烟（2026-10-14）

当前 `CellGardenNetwork.apk` 覆盖安装到设备 `a402ea77` 后，运行 `work/verify_network_background_android.ps1 -OutputName network_ack_background_android_20261014` 通过。日志 `work/network_ack_background_android_20261014.log` 记录了注册/登录、大厅在线列表、房间、局内同步、切后台、重新建立 session、观战目标恢复和应用流程：`BALL_NETWORK_BACKGROUND_READY session=1`、`BALL_NETWORK_BACKGROUND_RECOVERED old_session=1 new_session=2 stale_actions=0`、`BALL_NETWORK_SPECTATOR_RESUME PASSED target=2`、`BALL_NETWORK_APPLICATION_SMOKE PASSED processed=94`。
