# 联机传输优化与协议边界报告

> 日期：2026-10-13  
> 范围：官方 `libscene.so.runtime.so` 离线 ARM64 回放，以及本项目自建 Node.js 业务服务、C# 权威房间、Unity Android 客户端的可靠 UDP 优化。  
> 报告类型：普通逆向与自建实现验证，`flavor = null`。

## 执行摘要

官方回放确认了可靠场景传输的 RTT/RTO 更新、缺口立即到期和到期重试间隔，相关结论固定在 E-043 和原始 ARM64 SHA-256 上。本项目把官方可复现的 RTO 估算接入共享 UDP 通道，同时保留明确标注为自建的 ACK 位图、分片、快速缺口重传和窗口上限。共享收发器改为复用调用方收集器，空闲路径达到 0 字节线程分配，32 字节往返基准从 512.01 B 降至 296.01 B。50 人重度本地丢包/延迟 fixture 在 60 秒内保持约 25 Hz，输入和分身结果可恢复；上一版手机 APK 的 LAN UDP 断链已由 E-045 的带诊断新包复测通过。

## 范围与授权

范围和授权见 [`work/network_protocol_case/scope.md`](../work/network_protocol_case/scope.md)。官方结论只来自用户提供 APK/so 的离线分析；自建测试只访问本机随机端口、隔离房间进程和用户提供的 ADB 设备。该报告不声称访问官方服务器，也不把自建 wire 当作官方兼容实现。

## 证据链

### E-043：官方 RTO 与重试回放

- `source_ref`：`demo_godot/libscene.so.runtime.so`、`work/network_scene_retry_policy_replay.py`。
- 原始 so SHA-256：`9296df84e00317fcdd953aa1c08c3e4eca8779ce66f2f5d123c62d3cb4a5160e`。
- 复现：

  ```powershell
  & 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_scene_retry_policy_replay.py --out E:/ballofball/work/network_scene_retry_policy_collectors_20261013.json
  ```

- 结果：`OFFICIAL_RETRY_POLICY_REPLAY PASS rtt_sequences=4 gap_sequences=4 immediate_gap additive_backoff cap500`。
- 解释：初始 RTO 100 ms；RTT 与方差按原始函数更新；RTO 限制在 30–500 ms；ACK 处理把缺口段立即设为到期；更新循环按当前 socket RTO 的一半增加段重试间隔，上限 500 ms。
- 限制：socket、时钟、分配器、互斥锁和队列是离线桩，不能证明官方线上包字节、服务端执行 ACK 或拥塞控制。

### E-044：自建收集器与重度 UDP 恢复

- 归档：[`udp_collectors_e044/manifest.json`](../work/network_protocol_case/evidence/artifacts/udp_collectors_e044/manifest.json)。
- 共享回归：`UDP_COLLECTOR_GAP_CHECKS PASS shuffled96x8 wrap selective_bitmap reference_gap_counts repeated_ack empty_collectors idle_allocated_bytes=0`。
- 分配基准：原始 `512.0084 B/round-trip`，收集器复用后 `296.0084 B/round-trip`；测试不含 socket、Protobuf、Unity 和房间模拟。
- 重度 fixture：60 秒、50 个桌面客户端、24.9977 Hz、39,280 个输入执行、27,581 个状态提交、重基线和重连成功；双向注入 76,355 次丢包、31,139 次重复、820,477 次延迟、28,101 次突发丢包和 23,052 次 ACK-only 丢包。
- 自建边界：快速缺口触发阈值、32 位位图、分片格式、4096 包/4 MiB 窗口、12 次发送上限均是本项目设计，不是官方常量。

### E-045：刷新后的 Android LAN UDP 采样

- 归档：[`mobile_udp_e045/manifest.json`](../work/network_protocol_case/evidence/artifacts/mobile_udp_e045/manifest.json)。
- 49 台桌面 + 1 台 Xiaomi 22081212C：`BALL_ROOM_LOAD PASS`，55.2158 秒、56,513 个输入、0 拒绝。
- 手机：30.0033 秒、3,626 帧、120.853 FPS、`usesUdp=true`、RTO 173 ms；2712×1220、Vulkan。
- 这是单设备局域网验证；不证明公网 NAT、双手机、网络切换、长时间高实体负载或所有设备的 120 FPS。

### F-088：官方 RTT/RTO 规则已被重放并接入自建层

- `severity: n/a_re`
- `category: reverse_algo`
- `status: validated`
- `evidence_ids: [E-043]`
- `location: server/protocol/DatagramProtocol.cs: UpdateRoundTrip/Retry; native RVA 0x8e5a4, 0x92868, 0x93a74`
- `confidence: high`
- `impact`：弱网下重传时间不再使用过时固定值，能随观测 RTT 和方差调整并保持上下限。
- `remediation`：继续加入拥塞/发送预算控制，不能从本回放推定官方拥塞算法。

### F-089：共享收集器降低了自建 UDP 临时分配，旧手机断链样本保留为回归

- `severity: medium`
- `category: design`
- `status: validated`
- `evidence_ids: [E-044]`
- `location: server/protocol/DatagramProtocol.cs; server/room/UdpRoomHost.cs; unity_ball/Assets/Ball/Network/RoomConnection.cs`
- `confidence: high`
- `impact`：桌面重度 fixture 能恢复；旧 APK 曾在约 4.8 秒后出现 `profile_connection_lost`，服务端记录 `udp_retransmit_limit pending=13`，该样本保留用于回归，E-045 已用带诊断的新 APK 通过同规模 LAN 采样。
- `remediation`：使用已加入具体 `RoomConnection.Failure` 的新 APK，分别验证设备发送 ACK、服务端 pending 退休、接收窗口和 Wi-Fi 网络切换；失败样本不得覆盖。

### F-090：Android LAN UDP 采样已通过

- `severity: n/a_re`
- `category: implementation`
- `status: validated`
- `evidence_ids: [E-045]`
- `location: Unity NetworkApplicationProfile; RoomConnection UDP loops; server/load mobile profile`
- `confidence: high`
- `impact`：一台 Xiaomi 22081212C 在 50 人房间中完成 30 秒 UDP 采样，120.853 FPS，服务器侧输入 0 拒绝。
- `remediation`：继续验证双设备、网络切换、公网 NAT、小时级长跑和高实体持续吐球。

## 调用路径

```mermaid
flowchart LR
  official[官方 ARM64 libscene.so] --> replay[离线桩回放]
  replay --> rto[RTT/RTO 规则]
  rto --> channel[自建 DatagramReliableChannel]
  client[Unity RoomConnection] <--> channel
  server[UdpRoomHost / UdpPeer] <--> channel
  channel --> ordered[乱序缓存与按序交付]
  ordered --> protobuf[Protobuf Envelope]
  protobuf --> scene[Unity 主线程 hash / 插值 / 表现]
  scene --> input[InputResult / StateCommitted]
  input --> server
```

## 验证命令

```powershell
& E:/ballofball/server/Verify.ps1
& E:/ballofball/work/archive_network_retry_policy.ps1 -Phase Native -VerifyOnly
& E:/ballofball/work/archive_network_retry_policy.ps1 -Phase Implementation -VerifyOnly
& E:/ballofball/tools/dotnet/dotnet.exe run --project E:/ballofball/server/tests/Ball.DomainChecks.csproj -c Release -- --udp-allocation
& E:/ballofball/tools/dotnet/dotnet.exe run --no-build --project E:/ballofball/server/load/Ball.RoomLoad.csproj -c Release -- 60 50 E:/ballofball/work/room_udp_collectors_harsh_join_20261013.json actions 1000 udp-harsh
```

`server/Verify.ps1` 当前结果为 `BALL_NETWORK_SERVER_VERIFY PASS`。Android 构建结果为 `BALL_NETWORK_ANDROID_BUILD PASSED`；旧失败样本保留在 `work/room_udp_collectors_mobile_20261013.json`，新通过样本和截图归档在 E-045。

## 时间线

- 先复现官方 ARM64 RTT/RTO 与缺口路径，固定 E-043。
- 接入自适应 RTO，并将发送、接收、重试容器改为调用方复用。
- 通过回绕、乱序、重复 ACK、分片、空闲分配和服务端完整回归。
- 通过 50 人重度本地 UDP fixture。
- 手机 LAN 采样先发现 `udp_retransmit_limit` 断链，随后通过具体客户端失败原因记录和新 APK 复测通过。

## 后续路径

P-040：`RoomConnection` 接收 UDP → 共享通道处理 ACK/缺口 → `FlushUdpRetriesAsync` → Protobuf 队列 → Unity `Pump` → canonical hash 与 `StateCommitted`；并行的服务器路径为 `UdpRoomHost.ReceiveLoopAsync` → `UdpPeer.Receive` → `RoomActor.Receive`。下一轮增加 ACK 退休计数和连接生命周期指标，再验证双设备、网络切换和持续高实体对局。

整体联机目标仍未完成：公网 NAT、TLS/WSS、双手机同房间、数小时长跑、生产容量、业务/房间持久恢复和官方服务端 wire/执行语义仍缺少验收证据。
