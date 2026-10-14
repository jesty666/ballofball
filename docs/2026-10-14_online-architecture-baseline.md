# 联机架构基线

日期：2026-10-14。

这份文档冻结当前联机系统的职责边界和协议依据。官方客户端的逆向结果用于恢复行为、时序和优化原则；自建服务使用 `ball.network.v1`，不宣称与官方线上字节格式兼容。

## 架构决定

后端采用 Node.js + Fastify 作为控制面，采用独立 C# 房间服务作为实时权威面。Node.js 适合账号、会话、在线状态、好友关系、房间编排、匹配和一次性票据；40ms 固定 tick、吞噬判定、分身/吐球动作、AOI 快照和 UDP/TCP 传输由 C# 房间服务负责。这样 Node 的事件循环不会被高分身对局的模拟和序列化阻塞，也不会让业务重启直接破坏正在运行的房间。

```text
Unity 手机客户端
   |
   +-- HTTPS -- Node.js 业务层
   |              |-- 注册/登录/刷新/注销
   |              |-- presence、在线列表、好友和邀请
   |              |-- 房间、团战队伍、匹配和票据
   |              `-- 房间宿主编排与持久化
   |
   `-- WSS/UDP -- C# 权威房间
                  |-- 25 Hz 固定 tick
                  |-- 输入序号与动作去重
                  |-- 物理、吞噬、食物、刺、分身、吐球
                  |-- AOI 基线/增量、哈希和重同步
                  `-- 观战、重连、可靠 UDP 与 TCP 回退
```

## 官方逆向约束

以下约束来自 `docs/2026-10-12_official-network-protocol-analysis-report.md` 及其证据包：

| 范围 | 观察到的行为 | 自建实现的对应约束 |
|---|---|---|
| 房间连接 | UDP 优先，连接失败时回退 TCP；房间连接和业务/RPC 不是同一命名空间 | 票据同时返回 `endpoint` 与 `udpEndpoint`，Unity 先尝试 UDP，再回退可靠 WebSocket |
| 模拟节拍 | 场景时间以 40ms 帧推进 | C# 房间以 `MatchConfig.Step = 0.04` 为唯一权威步长 |
| 输入 | 操作带连续序号，可靠发送；移动意图和分身动作需要分别处理 | `InputFrame.input_seq` 连续递增；`split_action_seq` 独立去重；服务器只执行已提交基线后的输入 |
| 场景 | 服务端输出场景消息，客户端解析后更新本地读模型；新同步路径按帧处理 | `SceneBaseline` 建立代次，`SceneDelta` 按 `base_state_id` 链接，提交前验证规范哈希 |
| 压缩 | 接收路径存在 Zstandard 分支 | 自建 UDP/WS 传输保留压缩协商位；Protobuf 业务字段不与压缩层混用 |
| 校验 | 客户端存在初始化快照/摘要和不一致检查路径 | `CanonicalState` 按字段号、实体 ID、玩家槽位规范化后计算 SHA-256；摘要失败原子拒绝 |
| 心跳/重连 | 心跳、连接状态和业务重连分开；重新登录后建立新场景代次 | `Heartbeat`、`session_generation`、`subscription_generation` 分离；旧会话输入和 UDP 包一律丢弃 |
| 观战 | 观战连接不拥有输入控制权，切换目标需要新的场景订阅 | `role=watch` 票据只读；`WatchTarget` 触发新订阅代次和新基线 |

官方分析没有证明服务端内部如何生成全部场景，也没有证明其线上 UDP 头部可以直接复用。因此自建服务只复用已验证的时序和状态责任，传输头、窗口和分片规则由 `room.proto` 明确规定。

## 自建协议生命周期

```text
注册/登录
  -> presence heartbeat
  -> 创建房间或进入匹配
  -> 业务层签发 30 秒一次性 room ticket
  -> RoomHello(ticket, capabilities)
  -> SceneBaseline / BaselineBegin+Chunk
  -> StateCommitted(state_id, sha256)
  -> InputFrame -> InputResult
  -> SceneDelta -> StateCommitted
  -> Heartbeat / ResyncRequest / WatchTarget
  -> 断线时换 session_generation，重新取票并重新提交基线
```

基线和增量都按订阅代次隔离。观战、重连、AOI 重新进入和实体槽位复用不能沿用旧代次的状态。增量窗口、分片、ACK、RTO 和最新状态合并是自建优化，不能在客户端代码中假定它们等同于官方内部常量。

## 当前实现状态

- Node.js：账号、刷新令牌、presence、在线分页、好友、好友请求、房间、团战 10 队 × 5 席位、匹配、邀请和一次性票据。
- C# 房间：40ms 权威模拟、连续输入、分身/吐球动作队列、AOI、完整基线、增量、哈希、重同步、重连、观战、UDP 可靠层和 WebSocket 回退。
- Unity：登录/注册、联机大厅、在线列表、房间准备和开局、好友详情、观战、团战邀请、局内网络 HUD 与后台恢复。
- 大厅状态：在线列表和房间列表在大厅页每 5 秒静默刷新；离开大厅、进入好友搜索、房间、设置或对局后立即停止，不新增实时长连接。
- UDP 入站：Unity 可靠通道使用有界 borrowed payload segment，完整消息在网络线程解析后才进入主线程 FIFO；分片仍独立重组，避免网络 buffer 生命周期泄漏。
- 房间观测：`/internal/rooms` 额外报告已发送输入结果、已处理/被替代/被拒绝输入、分身/吐球动作数，以及邮箱、排队和模拟阶段的最大微秒耗时；这些字段只读，不参与权威裁决，便于高分身与弱网 profile 区分网络拥塞和模拟压力。
- 验证：`server/Verify.ps1` 已通过 C# 构建、UDP ACK/重传/分片/丢包、输入重同步、场景复制、50 席位边界、Node 业务测试和真实房间集成测试。

本轮真实 Android 局域网 UDP profile（`work/room_online_goal_udp_20261014.json`）也已通过：50 席位、55.23 秒、权威 tick 25.008Hz，处理输入 51,650、拒绝 0，UDP 重传 231，重连恢复成功。手机端直接使用 UDP，30 秒采样平均 60.48 FPS，网络 Pump P95 1.77ms，输入结果 P95 64.23ms；手机原始采样见 `work/room_online_goal_udp_20261014_mobile.json`，截图见同名前缀 PNG。

## 接下来按这个顺序推进

1. 先完成真实 Android 双设备同房间验收，分别覆盖 UDP、TCP 回退、重连、观战和团战分身/吐球。
2. 再补公网部署所需的 HTTPS/WSS、UDP NAT 可达性、限流和密钥轮换；本机回环测试不能替代这些条件。
3. 对局内继续以移动、吞噬、吃彩豆、分身、吐球的输入确认延迟和状态连续性为核心指标，记录 tick、Pump、渲染、GC、payload 和 P95/P99。
4. 最后扩展好友实时推送、邀请通知、观战目标列表和跨房间社交状态，不改变权威房间的协议责任边界。
