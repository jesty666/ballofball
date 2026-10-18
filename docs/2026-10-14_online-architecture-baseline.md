# 联机架构基线

日期：2026-10-14。

这份文档冻结当前联机系统的职责边界和协议依据。官方客户端的逆向结果用于恢复行为、时序和优化原则；自建服务使用 `ball.network.v1`，不宣称与官方线上字节格式兼容。

当前 Mac 开发环境运行的是 HTTP 业务接口、UDP 实时通道和 WS 回退；下图 HTTPS/WSS 表示公网部署要求，尚未完成公网 TLS/NAT 验收。旧 Android 设备与 Windows profile 数据是当时版本的历史记录，不能替代当前 Mac 构建的真机验证。当前审查与修复见 [Mac 联机审查](2026-10-14_network-mac-review.md)。

2026-10-15 输入契约补充：本文新增的 `independent_controls` 已部署到 Mac 本机服务；完整回归、50 客户端 UDP 丢包短测和 Mac 三例原始绘制轨迹通过，新 Android 包尚未安装验证。当前结果见[独立控制与分身报告](2026-10-15_network-independent-controls.md)。下方 2026-10-14 的 Android profile 数据保持原样，不能用作新通道验收。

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
| 输入 | 操作带连续序号，可靠发送；移动意图和分身动作需要分别处理 | legacy 保留 `InputFrame`；新源码以 `independent_controls` 协商独立完整持续控制与可靠分身事件，首次场景提交后才执行 |
| 场景 | 服务端输出场景消息，客户端解析后更新本地读模型；新同步路径按帧处理 | `SceneBaseline` 建立代次，`SceneDelta` 按 `base_state_id` 链接，提交前验证规范哈希 |
| 压缩 | 接收路径存在 Zstandard 分支 | 自建协议以显式 `packed_owned_physics` 协商有界、逐消息独立的物理镜像无损打包；这是自建零游程/非零位掩码编码，不能称为官方 Zstandard 分支或官方 wire 兼容 |
| 校验 | 客户端存在初始化快照/摘要和不一致检查路径 | `CanonicalState` 按字段号、实体 ID、玩家槽位规范化后计算 SHA-256；摘要失败原子拒绝 |
| 心跳/重连 | 心跳、连接状态和业务重连分开；重新登录后建立新场景代次 | `Heartbeat`、`session_generation`、`subscription_generation` 分离；旧会话输入和 UDP 包一律丢弃 |
| 观战 | 观战连接不拥有输入控制权，切换目标需要新的场景订阅 | `role=watch` 票据只读；`WatchTarget` 触发新订阅代次和新基线 |

官方分析没有证明服务端内部如何生成全部场景，也没有证明其线上 UDP 头部可以直接复用。因此自建服务只复用已验证的时序和状态责任。`server/protocol/room.proto` 定义 Protobuf 应用消息；UDP 头、ACK、重传窗口、分片与 latest 通道由 `server/protocol/DatagramProtocol.cs` 定义，两者是不同层。

## 自建协议生命周期

```text
注册/登录
  -> presence heartbeat
  -> 创建房间或进入匹配
  -> 业务层签发 30 秒一次性 room ticket
  -> RoomHello(ticket, capabilities)
  -> SceneBaseline / BaselineBegin+Chunk
  -> StateCommitted(state_id, sha256)
  -> 协商成功：ControlFrame -> ControlResult（独立最新持续状态）
                SplitFrame -> InputResult（可靠 FIFO 分身）
     未协商：  InputFrame -> InputResult（legacy 合并输入）
  -> SceneDelta -> StateCommitted
  -> Heartbeat / ResyncRequest / WatchTarget
  -> 断线时换 session_generation，重新取票并重新提交基线
```

基线和增量都按订阅代次隔离。观战、重连、AOI 重新进入和实体槽位复用不能沿用旧代次的状态。增量窗口、分片、ACK、RTO 和最新状态合并是自建优化，不能在客户端代码中假定它们等同于官方内部常量。

### 独立输入通道的源码契约（待部署与客户端验收）

客户端以 `RoomHello.independent_controls=true` 请求，服务端在 `SceneBaseline.independent_controls` 回显确认；未回显时继续 legacy，单 session 内不切换能力、不混用两套输入。控制与动作仍由已鉴权连接决定席位，旧 session、未来/零 baseline 和不匹配 subscription 不接受；已建立 session 的旧 baseline 在途操作可继续按有效期裁决。

`ControlFrame` 使用独立递增、允许跳号的 `control_seq`，仅含绝对 `Stop`/`SetDirection` 与完整方向、`feed_held`、`centered_feed`、`target_relative_feed`。客户端将松手继续走的意图解析为完整状态，不在此通道发送 `KeepDirection`。服务端仅保留已准入 peer 的一个最新控制槽；旧值、重复值不回滚状态、不续租。UDP 控制走独立上行 `DatagramLatestChannel`，仅允许 `FlagUnreliable`、未分片且应用载荷不超过 512 字节的 Control envelope，不等待可靠分身窗口；WS 回退保持应用语义，但仍有 TCP 队头等待。`ControlResult` 是独立累计确认，不推进分身 ACK。

`SplitFrame.action_seq` 连续递增，经可靠 FIFO 每 tick 最多尝试一次，携带请求时捕获的历史方向；该方向只参与分身目标计算，不改写当 tick 的最新 held 移动、停止或吐球状态。新模式中 `InputResult.input_seq=split_action_seq=action_seq`，重复事件返回原终态而不重放。`processed` 表示已按玩法条件尝试，体积不足仍可不产生子球。客户端最多 6 个分身在途等待结果、另有 32 个待发送；服务端每 session 最多排队 32 个分身。控制槽和确认时序独立于这些窗口，legacy 原调度保留。

持续控制与单个分身各有 3 秒服务端应用入口有效期。控制只由新的有效控制样本续租，过期将 held 置停止、吐球松开；分身、心跳、控制重发都不续 held lease。分身按自身 `Room.Receive` 到达时间计龄（含 mailbox 等待），fresh 仍可独立裁决，过期按 FIFO 返回 `input_expired`，不能因一包不可靠控制丢失就吞掉刚到的可靠动作。这不是客户端发起到执行的跨端 3 秒保证。

首次基线的 `StateCommitted` 实际写出前，客户端只保留意图，不发送控制或分身。UDP 两条通道仍可乱序；服务端首次提交前仅在固定槽保留最新控制且不执行，提交后 fresh 当 tick 应用，已过 3 秒则返回 `input_expired`，新样本可继续生效。首次提交前的一次性分身立即以 `resync_rejected` 终态消费，不能在提交后复活。已建立 session 替换基线时，控制和动作继续发送，保留序号与各自有效期，首提交发送门不重新关闭；断线换 session 则重新走首次提交且不自动重放旧动作。

统计也按通道拆分：客户端 profile/load 的持续控制使用 `ControlResult` 和 `processedControls/rejectedControls`；新模式的 `InputResult`、`processedInputs/rejectedInputs` 是分身裁决。控制拒绝不污染分身拒绝计数，也不释放其在途窗口。服务端 room 级 input 计数只来自 `InputResult`，若同房间混有 legacy peer 会汇总两种输入；legacy input 指标仍包括合并状态，不能直接与新 split 指标比较。mailbox 和 authority queue 互不重叠，simulation 包含在 queue 内，均不能当作纯网络 RTT。原始 Android profile 保留旧口径。

## 当前实现状态

### 2026-10-16 物理镜像传输缩减

`RoomHello.packed_owned_physics` 只在 owned movement 与 independent controls 同时请求时提供；服务端基线回显后启用，同 session 冻结。旧客户端或旧服务器继续原始 `physics` 字段，新会话重新协商。`physics` 与 `packed_physics` 严格互斥；没有节省时仍发送原始字段。解包上限 16 KiB，并在分配展开数组前核对长度、算法与完整规范语法；拒绝消息不会部分提交。

规范场景哈希与 Domain 物理编码仍使用原始字节。该改动没有更改移动、分身、吐球或吞噬常量，也不是从官方 so 推断出的压缩格式。源码、完整 .NET 回归、原始成本与新旧二进制互通证据保存在 `work/owned-wire-20261016/`。

同一新构建的 on/off 短测均保留自由60人与团战40人完整席位。自由平均物理 payload 为 1467→264.73 字节，团战为 1387→379.64 字节；实际编码出站流量分别下降约41.96%与43.00%。这些是独立世界运行的描述性对照，不能据此宣称 CPU 或操作延迟改善。四组总体仍未通过全部容量门：开启后自由仍有12个会话超过带宽门，团战带宽门通过但累计 actor P99 仍超20ms预算。原始失败和门槛均保留，不代替高密度、长时间或跨公网验收。

`RuntimeMetrics.ScenePayloadSubmissions` 记录的是场景消息首次提交给 peer 的逻辑字节与返回值，包含物理、动作日志和其余 protobuf 字段分项；不代表 socket 实际发送完成。真实编码出站、重传与 UDP framing 另取 transport 计数。`OwnedCapture`、`OwnedEncode`、`OwnedPacking` 分开计时，不能把整个 Publish 或其残余全部归因于物理镜像。

### 2026-10-16 场景投影分配缩减

Actor 已消费有序实体数组，现将每订阅快照的实体 Dictionary 改为首次查询时创建，并在同一 Actor 内复用 canonical protobuf 工作区的重复字段容量。工作区只参与原始 canonical 序列化与 SHA，退出时清空引用；返回快照仍独立保留自己的数组、视野与 owned clone。公开 record 的相等性不再依赖缓存状态，`with { Entities = ... }` 会切断旧字典缓存并重新建立顺序。正常有序世界走无分配唯一性检查；手工乱序世界保留原顺序并检查可见重复 ID。

此轮只修改房间服务器两份源文件和回归入口/新用例。Domain 22份、协议5份、网络客户端12份、Unity Runtime 51份已有归档源码逐文件保持不变。完整 .NET 回归退出码0；新增68组快照、853项功能/结构断言与独立 eager 参考核对 canonical 字节/SHA、baseline、普通/compact delta、原始/打包 owned、动作出生、同 tick 多订阅、异常恢复和 record 缓存语义。结构断言本身不是分配率或 FPS 测试。

下表为相同 before harness/client、相同配置与原门槛、顺序运行的两对30秒满席短测，整个私有宿主进程的描述性结果：

| 场景 | 托管分配（十进制 MB/s）修改前→后 | 进程 CPU（ms/墙钟秒）修改前→后 | 采样期 actor P99 桶（ms）修改前→后 |
|---|---:|---:|---|
| 自由60人 | 82.44→56.80（−31.1%） | 953.68→830.98 | (24,32]→(16,20] |
| 团战40人 | 57.18→40.36（−29.4%） | 706.36→636.64 | (16,20]→(16,20] |

两种模式总体仍 FAIL：累计 actor P99 上界自由32ms、团战24ms，仍超原20ms预算；自由另有10个会话未过原每会话带宽门，团战带宽门通过。自由 actor 采样均值没有改善（9.97→10.11ms），不能把分配下降写成所有耗时都下降。不同运行并非逐 tick 配对，字节合同未改，不能将带宽会话数变化归因于此修改；也不能宣称真机帧率、手感、跨公网或长时满载通过。证据与所有原始失败保存在 `work/actor-cpu-20261016/` 的 `capture-comparison.json`、独立分析、完整回归日志和源码清单中。

- Node.js：账号、刷新令牌、presence、在线分页、好友、好友请求、房间、自由60席与团战8队×5席、匹配、邀请和一次性票据。容量按2026-10-15用户新要求更新，旧50席测试仍是历史证据。
- C# 房间：40ms 权威模拟、连续输入、分身/吐球动作队列、AOI、完整基线、增量、哈希、重同步、重连、观战、UDP 可靠层和 WebSocket 回退。
- Unity：登录/注册、联机大厅、在线列表、房间准备和开局、好友详情、观战、团战邀请、局内网络 HUD 与后台恢复。
- 大厅状态：在线列表和房间列表在大厅页每 5 秒静默刷新；离开大厅、进入好友搜索、房间、设置或对局后立即停止，不新增实时长连接。
- UDP 入站：Unity 可靠通道使用有界 borrowed payload segment，完整消息在网络线程解析后才进入主线程 FIFO；分片仍独立重组，避免网络 buffer 生命周期泄漏。
- 房间观测：`/internal/rooms` 额外报告已发送输入结果、已处理/被替代/被拒绝输入、分身/吐球动作数，以及邮箱、排队和模拟阶段的最大微秒耗时；这些字段只读，不参与权威裁决，便于高分身与弱网 profile 区分网络拥塞和模拟压力。
- 验证入口：Mac 使用 `server/verify.sh`，Windows 使用 `server/Verify.ps1`，覆盖 C# 构建、UDP ACK/重传/分片/丢包、输入重同步、场景复制、50 席位边界、Node 业务测试和真实房间集成测试。最新执行结果见 Mac 联机审查。

本轮真实 Android 局域网 UDP profile（`work/room_online_goal_udp_20261014.json`）也已通过：50 席位、55.23 秒、权威 tick 25.008Hz，处理输入 51,650、拒绝 0，UDP 重传 231，重连恢复成功。手机端直接使用 UDP，30 秒采样平均 60.48 FPS，网络 Pump P95 1.77ms，输入结果 P95 64.23ms；手机原始采样见 `work/room_online_goal_udp_20261014_mobile.json`，截图见同名前缀 PNG。

## 接下来按这个顺序推进

1. 先完成真实 Android 双设备同房间验收，分别覆盖 UDP、TCP 回退、重连、观战和团战分身/吐球。
2. 再补公网部署所需的 HTTPS/WSS、UDP NAT 可达性、限流和密钥轮换；本机回环测试不能替代这些条件。
3. 对局内继续以移动、吞噬、吃彩豆、分身、吐球的输入确认延迟和状态连续性为核心指标，记录 tick、Pump、渲染、GC、payload 和 P95/P99。
4. 最后扩展好友实时推送、邀请通知、观战目标列表和跨房间社交状态，不改变权威房间的协议责任边界。
