# 自建联机架构与协议契约

日期：2026-10-12。本文保留架构与责任边界；服务器、Unity联机和大厅UI已经有本机实现，当前实现与验收状态见 [联机实现阶段报告](2026-10-12_network-implementation-progress.md)。官方逆向证据和自建实现证据分开记录。

## 1. 选型结论

业务后端使用 Node.js/TypeScript，实时房间使用独立 C# 权威模拟进程，复用现有 `Ball.Domain`。Unity 接收权威场景状态，以插值和受限的本地移动预测改善手感。初版不要求 Android IL2CPP 与服务端逐位锁步一致。

这个决定有两个依据：官方主玩法已经验证了紧凑输入、连续帧、基线、可见增量与背压的价值；现有 Domain 已能脱离 Unity 独立编译，50 人高分身场景也能在本机推进。官方客户端包含本地模拟，但当前 C# 工程使用 float、`Math` 和 `System.Random`，同机回放一致不能证明跨运行时一致。自建方案继承已验证的同步原则，使用自己的服务端契约，不宣称与官方 wire 兼容。

范围对应 [scope](../work/network_protocol_case/scope.md)。官方分析见 [主报告](2026-10-12_official-network-protocol-analysis-report.md)，本机探测见 [原始结果](../work/network_domain_probe.json)、E-031/F-069/F-070/P-029。所有参数标为“初始预算”的内容均为自建决定，不是官方常量。

## 2. 官方证据到实现决定

| 已验证行为 | 证据 | 自建决定 | 未证明的部分 |
|---|---|---|---|
| 业务通道与实时房间通道分离 | E-001/E-016/E-026 | HTTP/WSS 大厅与独立房间连接 | 官方服务器语言与部署 |
| 紧凑移动/操作、输入索引回绕 | E-009/E-010/E-013 | 小型输入，执行确认与传输确认分开 | 官方输入执行 ACK 契约 |
| 连续帧、非空基线和实体所属 | E-020/E-021/E-022 | 身份、版本、完整基线、连续状态提交 | 官方远端基线生成 |
| dirty 输出与未读缓冲背压 | E-010/E-029 | 每订阅增量、提交 ACK、有限积压 | 官方服务器 AOI 实现 |
| ring 之外存在 overflow | E-029 | 限制整个队列字节与年龄 | 真实并发调度 |
| hash 触发、生成和报告 | E-024/E-025/E-030 | 校验限定同一版本、帧与基线 | 官方 hash 比较和恢复响应 |
| 目标切换与本地观战输出 | E-027/E-028/E-029 | 观战订阅代次与基线原子提交 | 官方权限及模式政策 |
| 取消提示不等同票据终态 | E-027/E-028 | 服务端裁决匹配终态，幂等取消 | 官方取消竞态裁决 |

后续官方研究与自建实现可并行推进。服务器侧未知契约由自建协议定义并测试；它们不构成无限等待客户端逆向的前提。

## 3. 独立核心探测

使用全部 12 个当前 Domain C# 源文件，优化编译，不引用 Unity。Windows 10、i5-11400F、12 逻辑处理器、Unity 附带 x86 Mono 6.13.0。模拟 step 为工程当前 `.04 s`，即 25 Hz；不能从这个设置推出官方服务器帧率。

| 场景 | 测量帧数 | 初始/最终球数 | 满 800 球的入步次数 | 平均 ms | P95 ms | P99 ms | 最大 ms |
|---|---:|---|---:|---:|---:|---:|---:|
| 50 人团战常规局 | 1200 | 50 / 50 | 0 | 0.212 | 0.261 | 0.340 | 0.580 |
| 800 分身自然演化 | 1200 | 800 / 766 | 52 | 4.118 | 5.765 | 8.296 | 10.635 |
| 每步恢复 800 分身 | 400 | 800 / 800 | 400 | 3.434 | 3.734 | 3.892 | 9.467 |

每步恢复场景只计 `Step`，重置不计时；它改变了自然空间聚集、质量和运动历史，不能取代演化场景。常规场景峰值 51 球，AI 分身 2 次；两个高分身场景没有 AI 分身/支援吐球动作，不能声称已测满员同时吐球。三场景测量段 GC 各代次数均为 0，未测分配字节。未包括编码、网络、手机渲染、长期多房间运行和 Linux/CoreCLR。

1500 帧双实例每帧公开状态 SHA256 相同，最终摘要为 `9a3f37966d2b448c97a2025336027e1fa93a494ec578b801f7c0f623ad077a01`。比较包括球、食物、刺、质量、队伍中心、复活版本与公开计数；不含私有 RNG、AI 规划和冷却内部字段。没有跨端确定性证明，也没有可持久化恢复的完整服务端 checkpoint。

复现当前源码：

```powershell
& E:/ballofball/work/run_network_domain_probe.ps1 -OutPath E:/ballofball/work/network_domain_probe_rerun.json
```

复现冻结源码，保留首次结果：

```powershell
& E:/ballofball/work/network_protocol_case/evidence/artifacts/domain_probe/run_network_domain_probe.ps1 `
  -DomainPath E:/ballofball/work/network_protocol_case/evidence/artifacts/domain_probe/Domain `
  -ProbePath E:/ballofball/work/network_protocol_case/evidence/artifacts/domain_probe/network_domain_probe.cs `
  -ExePath E:/ballofball/work/network_domain_probe_archived_rerun.exe `
  -OutPath E:/ballofball/work/network_domain_probe_archived_rerun.json
```

## 4. 部署与所有权

```mermaid
flowchart LR
  phone["Unity 手机客户端"] -->|"HTTPS / WSS"| api["Node.js 业务服务"]
  api --> db["PostgreSQL"]
  api -->|"分配 / 入场 / 租约"| room["C# 房间进程"]
  phone -->|"独立二进制 WSS"| room
  room --> domain["单一拥有者 Ball.Domain"]
  room --> replication["订阅视野 / 增量 / 基线"]
  replication --> phone
  api --> presence["在线状态与匹配调度"]
```

初版只部署业务服务、数据库和房间进程三类组件。Node 使用受支持的 LTS、TypeScript、Fastify 和 `ws`；PostgreSQL 保存账号、凭据摘要、刷新会话和房间成员记录。房间以 .NET 受支持的 LTS 为目标，Domain 共享源码独立构建，不能依赖 Unity Editor/Mono 目录部署。版本与依赖在实现阶段锁定并做 Unity IL2CPP 兼容验证。

单机版在线状态和匹配调度由一个 Node 进程拥有；房间进程可以拥有多个独立房间，每个房间有唯一模拟执行者和固定 tick 调度。网络 IO、编码和提交不能同时修改模拟数组。增加第二业务实例前引入 Redis 原子票据、presence lease 与调度租约；Redis 不是第一阶段的必需组件。

房间成员身份由业务分配、房间服务确认。数据库持久记录不等于活跃房间状态。初版进程崩溃后该房间终止并返回明确结束原因；传输断线可以重连，但不承诺进程崩溃后原地继续。后者需要完整 checkpoint、确定性 RNG 状态和提交日志，单独验收。

Node 到 C# 使用有身份验证的内部 HTTP 控制接口；所有命令带 `requestId`、`roomId`、`roomGeneration`，房间重复请求返回同一结果。对局热路径不逐帧经过 Node 或数据库。业务服务只保存当前 room lease、成员角色与最终结算，模拟拥有者裁决移动、质量、吞噬、分身、吐球、刺、死亡与复活。

## 5. 传输与同步方式

初版业务连接及房间连接均使用 TLS 上的 WebSocket。二进制消息采用 schema 固定、跨 C#/TS 可生成的 Protobuf；大批实体位置另用指定字节序与量化单位的紧凑块。没有启用 WebSocket 自动压缩；先测带宽和编码成本，只对大基线评估压缩与解压上限。

选择 WSS 是第一阶段具体实现决定。它能直接走 Node、C# 和 Unity 的同一测试链，具备 TLS；TCP 丢包导致的队头阻塞必须通过弱网验收。下一阶段评估 LiteNetLib 的可靠 UDP 数据通道，业务仍走 TLS，房间 WSS 保留为 fallback。LiteNetLib 本身不能被当作 TLS 等价的鉴权/加密层；在手机 AOT、加密传输、拥塞/MTU/重组限制验收前不切换默认通道，也不手写官方可靠 UDP。

服务端以 25 Hz 推进现有模拟，初始状态发布 25 Hz，渲染 60 Hz。观察者可以降频；竞技玩家降频要过手感回归。tick 是逻辑时间，积压不得让 `dt` 变大或无上限追帧；连续过载时停止新房间分配，房间按明确策略终止或迁移，不默默改变物理。

首版远端实体插值，初始缓冲 2 tick/80 ms，可在 2～4 tick 范围随抖动调整。第一条可玩版本只做插值；第二步仅预测自己移动，不预测吞噬、质量结算、死亡、复活或刺爆分身。预测具备 8 tick/320 ms 上限，断线或长期无权威更新后冻结并重同步。输入立即反馈轮盘和按钮；分身/吐球实体出生由权威事件确认，是否加入临时表现须单独测量，不能建立本地假吞噬。

这些时间是自建初始预算。当前 probe 没有证明公网手感、带宽或移动端帧率已经达标。

## 6. 消息与提交契约

### 6.1 共同身份

应用消息携带 `protocolVersion`、`roomId`、`roomGeneration`、`sessionGeneration`、`messageType`。场景消息额外带 `subscriptionGeneration`、`baselineId`、`serverTick`；增量带 `baseStateId/newStateId`。账号 ID、控制玩家 ID、观战目标 ID 分开。客户端不提交自称拥有的玩家身份，由已鉴权连接决定。

`roomGeneration` 隔离房间重建，`sessionGeneration` 隔离重连旧 socket，`subscriptionGeneration` 隔离观战切换，`baselineId` 隔离场景重新初始化。旧代次场景和迟到业务回调不能写入当前场景；旧 session 的输入不能执行。同一已完成首次同步的 session/subscription 内，输入以连续序号和分身动作序号寻址已鉴权玩家席位，不引用快照实体；替换 baseline 不取消已排队输入，同会话旧 baseline 的在途输入仍按序裁决。未来 baseline、零 baseline 和不匹配 subscription 不接受，首次场景提交前输入明确拒绝。

| 消息 | 必需字段 | 接收效果 |
|---|---|---|
| RoomHello | 一次性入场票据、协议/玩法版本 | 验证身份，创建 session generation |
| InputFrame | inputSeq、方向/状态、有限动作列表 | 校验和排队，不表示已执行 |
| InputResult | inputSeq、appliedTick、执行/拒绝结果 | 表示该帧输入已完成服务端裁决 |
| BaselineBegin/Chunk/Commit | 基线身份、tick、块数/字节数、摘要 | 在暂存区装配并一次提交 |
| StateDelta | baseStateId/newStateId、实体变化 | 基于当前已提交视图原子应用 |
| StateCommitted | baselineId、stateId、tick | 服务端更新该订阅增量基点 |
| ResyncRequest | 当前身份、基线、最后提交、失败原因 | 幂等创建新基线代次 |
| WatchTargetRequest/Result | 请求 ID、目标、订阅代次、结果 | 验证权限后分配新基线 |
| Heartbeat/HeartbeatReply | 单调探测 ID、服务端 tick | 测延迟与活性，不确认输入 |

### 6.2 输入

`inputSeq` 使用 uint32，单会话内递增并在连接寿命上限前换代，避免依赖 1～254 小窗口。运动为最新持续状态，动作有独立 `actionSeq`。移动允许在尚未执行时合并；已确认排队的分身动作不可覆盖、丢失或重复执行。

方向用两个有符号 16 bit 分量量化，指定解码、舍入和有效范围；服务端重新限幅。显式区分 `SetDirection`、`KeepDirection`、`Stop`，保留松手继续走、点击中心停止的现有手感。`feedHeld` 与中心/目标相对吐球意图分别编码；持续吐球按服务端冷却执行，单次分身按动作序号去重。相同 tick 分身先于吐球，与当前核心次序一致。

target-relative 意图不能再引入无依据的轮盘 UI 退出阈值。服务器按每个玩家当前球组中心与指定轮盘配置计算目标；配置必须由匹配玩法版本定义并在基线携带。量化后的轻微方向、Stop 和 KeepDirection 分别回归，特别验证交叉吐球。

每 tick 最多应用一个合成运动状态与有限动作数；初始输入预算 25 帧/s，突发允许 50 帧/s 的有限窗口。超过预算返回明确拒绝，不用客户端 tick 直接倒退模拟。客户端时间只用于诊断和映射，执行 tick 由服务器指定。未收到权威更新时最多保存 8 tick 输入；换 session 后不自动重放旧分身动作，先取 InputResult/基线确定结果。

### 6.3 基线、增量与实体生命期

初版基线包括配置/版本、玩家身份与队伍、可见球、所有自己的分身、食物与吐球、刺、安全区、质量榜、复活剩余时间、当前观察目标和提交 tick。视图基线用于显示，不是可重新推进完整服务器物理的 checkpoint。只用 seed 生成食物需跨端验证；初版直接复制权威食物状态和后续增删，避免把 `System.Random` 视为跨端契约。

所有网络实体有独立稳定 `entityId` 和 `lifeGeneration`，不直接复用数组 slot。新生、删除、离开视野、再次进入分别编码；视野隐藏不能当作死亡。玩家名字/皮肤只在身份更新时发，字号、白色字体、遮挡排序仍由客户端渲染规则处理。自己的全部活跃球强制在订阅集中，画面按现有包围范围扩大，不能因中心 AOI 把快小球裁掉。

基线在暂存区验证所有块、总字节上限、身份、实体所属和摘要后一次提交；有缺块时保留旧展示但禁止把两代数组混合。当前实现中单envelope上限为256KiB，超过后使用字段21/22按64KiB分块，完整基线最多2MiB，SHA-256覆盖原始`SceneBaseline`字节串，客户端5秒内未收齐即清理半包并关闭连接。重连/复活位置切换按当前镜头规则在新点附近过渡，不从死亡点长距离拉镜头。

增量相对该订阅最后确认的 `stateId` 构建。客户端验证整包后提交新 state；相同包幂等，基点不匹配请求 resync。服务端可以等待一个未确认包，后续 dirty 集合持续累计；客户端确认后再发累计增量。若过旧则换基线，而不是丢掉一个删除事件再继续。AOI 进入携带完整实体记录，离开携带隐藏记录，删除墓碑保留至各订阅确认或过期重基线。

每订阅只读快照与dirty版本由单一拥有者发布；发送线程不持有可变 Domain 数组。客户端主线程使用已验证双缓冲读模型，网络线程不能改 Unity 对象。输出丢帧可合并展示状态，不能覆盖未确认的生命周期或输入裁决。

### 6.4 校验与恢复

状态复制模式校验规范化后的视图消息，字段排序、量化、版本和 tick 明确；它不是把服务器私有状态 MD5 与插值后的客户端图像比。完整模拟 hash 只适用于双方实际执行同版本模拟、取同帧状态的未来模式。

发现解析失败、代次错误、增量基点缺失、摘要不符或积压超限后，进入 Resynchronizing，停止当前代状态提交、保留稳定画面，申请新基线。客户端完整提交后恢复新输入发送和镜头追踪；服务端将视图 Ready 与已完成首次提交的控制资格分开，同一会话替换视图期间保留已持有的移动/吐球状态并继续裁决在途输入，失联三秒仍清空操作。首次连接或新 session 仍须先提交初始场景；重连不重放旧动作。官方 E-030 的局部配置保留行为作为已观察事实记录，自建协议不允许半包提交。本段自建输入恢复行为见 E-051。

## 7. 业务状态机

| 工作流 | 状态与裁决 |
|---|---|
| 登录注册 | 注册 -> 已建账号 -> 登录 -> access session；刷新凭据轮换，重复刷新/退出按明确会话状态返回 |
| 房间 | Waiting -> Starting -> Running -> Finished/Closed；建房只创建等待房间，房主开局幂等；成员/准备状态带 roomVersion |
| 匹配 | Queued -> Assigning -> Assigned 或 Cancelled/Expired；attemptId+stateVersion；取消与分配由同一调度者原子裁决 |
| 入场 | TicketIssued -> Connecting -> BaselineLoading -> Playing/Watching；房间服务确认成员才进入可玩状态 |
| 断线 | Connected -> Reconnecting -> BaselineLoading -> Connected，或 Expired -> Home/Result |
| 观战切换 | WatchingA -> RequestingB -> LoadingB -> WatchingB；失败回到 A，旧 A 消息不能覆盖 B |

注册使用账号、昵称与密码，密码通过成熟 Argon2id 库存摘要，token 不写普通日志。access session 初始 15 分钟，refresh 初始 30 天，房间入场票据初始 30 秒、一用且绑定账号/房间/角色/版本；这些都是自建配置，不来自官方 30 秒客户端回调年龄门。内部 admission 幂等消费，合法短时间网络重试返回同一成员结果，不能重复创建席位。

团战容量明确为最多 10 队、每队 5 人、50 玩家；观战有独立名额和带宽预算。队伍、是否允许观战和观战范围为房间配置。观战连接不可发送控制输入。禁止用客户端目标字段或本地切换分支决定控制权。

初始心跳 3 秒、presence lease 15 秒、对局成员断线保留 30 秒；手机后台会暂停客户端收发，服务端对局仍继续。失联 3 秒后服务端停止该玩家持续移动/吐球输入，席位保留，重连先拉权威基线。主动松手仍保持运动，与失联超时是两个状态。断线代打 AI 属可选房间规则，不默认打开。

全服在线列表按 presence lease 去重，分页返回昵称、公开状态和可公开房间摘要，不能把 socket 数量当人数；返回 `presenceVersion/asOf`，明确它是某时刻的在线视图，不保证跨分页瞬时一致。房间加入权限由服务端验证。

匹配取消与分配竞态：如果 Cancelled 已提交，不可再发可用票据；如果 Assigned 先提交，取消返回已分配及退出方式。过期回调按 attemptId 丢弃。手机重开页面查询终态，不能根据弹窗推断服务端已取消。

重连：HTTPS 刷新业务身份 -> 查询房间成员 -> 获取新连接票据 -> 增加 sessionGeneration -> 失效旧 socket -> 接收新完整基线。旧输入 ACK、旧任务回调、旧观战目标和旧半包一律隔离。成员保留期过后返回 Expired，UI 结束等待。

## 8. 当前 Unity 改造位置

| 位置 | 当前行为 | 联机改造 |
|---|---|---|
| Domain/MatchSimulation.Step | 仅玩家 0 指令，其他玩家本地 AI | 增加按玩家 command batch 和 human/bot 控制来源；AI 在权威房间运行 |
| Domain/MatchConfig、Body | float/RNG；slot 与外部 ID 混合 | 版本化配置、网络实体 ID/生命代次，不声称跨端锁步 |
| Domain/SceneRoster、SceneDelta | 不含速度、冷却、完整 RNG/AI 状态 | 不作为完整 checkpoint；新建明确视图消息 |
| Domain/SceneAuthorityAdapter | 4096 事件去重，无帧/基线门 | 由网络提交层检查身份/基线/状态链，再调用展示适配 |
| Runtime/BallApplication | MatchSimulation 直接驱动、暂停时停对局 | 保留离线模式；联机用 session 和远端只读模型，服务端持续推进 |
| Runtime/Presentation/WorldRenderer | 已接 IMatchReadModel；owner0/SpawnVersions[0] | 显式 LocalPlayerSlot/ObservedPlayerSlot，渲染读取身份与提交版本 |
| Runtime/Input/GameInput | 持续方向、中心停、target-relative feed | 原意图编码，动作序号与输入排队，轮盘行为回归 |
| Runtime/UI/ScreenUI | Splash/Home/ModeSelect/Gameplay/Result | 新增账号、房间、匹配、在线、重连与观战流程 |

共享 Domain 只提取多人指令入口和服务器状态读出，不在此阶段重写物理手感。手机保持 2D 美术、已设置的白色名字、图层遮挡、轮盘布局、水墨设置页与复活附近镜头过渡；网络结果驱动这些表现。

## 9. 手机 UI 流程

首屏为账号登录/注册，已登录直接进入大厅。大厅展示账号、模式、快速匹配、自建房间和在线入口；横屏保留安全区。房间页面显示房间号、10 队最多 5 个席位、房主、准备与开局状态；队伍列表可滚动但操作区固定，避免手机文字挤压。

匹配页有真实状态与取消按钮，分配中避免重复提交；取消结果来自服务器。在线页分页，按昵称搜索、可公开的入房/观战入口。观战页有目标列表、当前目标高亮、切换加载和返回；不显示吐球/分身控制。

对局 HUD 保留紧凑质量栏、自己高亮的榜单和齿轮设置。重连期间显示连接状态、有限进度反馈及退出；不会假装已经恢复控制。切后台恢复有 Loading baseline 状态；房间过期、版本不匹配和进程终止各有明确结果。页面样式沿用当前美术和水墨设置，不在 HUD 展示协议实现说明。

## 10. 初始预算与验收门

| 项目 | 初始预算/验收 | 当前证据状态 |
|---|---|---|
| 模拟 | 25 Hz；目标单房间模拟 P99 <=12 ms，总 tick 工作 P99 <=20 ms | 本机模拟三个场景通过目标；总工作与生产运行时未测 |
| 输入 | 25 Hz 状态；8 tick 有限历史；动作单独去重 | C#房间和Unity客户端已实现并通过领域/跨语言/真机短测；高负载仍未测 |
| 积压 | 每 session 发送/接收各 <=512 KiB、未提交状态年龄 <=1 s；另设进程全局硬预算 | 当前发送队列4MiB、客户端接收队列4MiB；慢消费者会重基线或断开，生产容量未测 |
| 解码 | 单 envelope <=256 KiB；基线总量 <=2 MiB、块数和装配 5 s 限制；超限拒绝 | 已实现64KiB分块和SHA-256；277299字节/5块客户端检查通过，真实大房间与弱网仍需验收 |
| 带宽 | 初始普通 AOI 每玩家下行 P95 <=64 KiB/s；含基线、ACK、重传分别计量 | 未测；800 球全可见另报告，不藏入均值 |
| 单机部署 | 50 玩家、800 分身、2850 食物、刺与同时吐球，多房间长跑 | 仅当前单房间 CPU 探测，不能宣布房间容量 |
| 手机 | Android IL2CPP、60 FPS 目标，网络解码/名字/榜单/大视野共同测量 | ARM64 IL2CPP构建和首轮真机网络烟测通过；帧率、GC和高实体压力未测 |
| 弱网 | RTT 50/100/200 ms，丢包 0/1/5/10%，抖动 20/50 ms；WSS 队头阻塞单列 | 未测；以动作不丢/不重、最终提交一致及恢复时间判定 |

进程全局预算初始按最多活跃 session 数乘 per-session 队列上限再加共享历史预算，必须按部署内存配置；不能每条连接有上限而无限接收连接。内存、基线和并发房间各设准入门。持续记录 tick delay、队列字节/年龄、baseline 成功/失败、input result 延迟、AOI 实体数、编码大小、重连耗时和手机帧时间。

端到端必测：双手机移动/停止/松手保持；多分身轻拖交叉吐球；同时分身吐球动作恰好执行一次；大小球相机完整包含；吞噬/质量服务器一致；10x5 队容量边界；满房/房主退出/重复开局；匹配取消竞态；业务 token 刷新；网络切换/旧 socket 迟到/后台 10 秒与保留期过期；观战目标切换/目标死亡/权限失败；基线缺块/坏摘要/未知实体/丢 delta/慢客户端；800 分身与多人持续吐球的长跑。

## 11. 实现顺序与冻结边界

1. 独立 C# 多玩家输入入口，显式 human/bot 控制来源，稳定实体身份；目标 Linux/.NET 构建与现有玩法回归（已完成首轮）。
2. 房间二进制 WS/WSS、两端同 schema、基线/增量提交、输入执行结果；两个 Unity 客户端通过服务端运行同一房间（本机和Android短测已完成，WSS部署待验收）。
3. Node/PostgreSQL 登录注册、入场票据、房间及匹配；手机大厅/房间/在线列表接真实状态（本机PGlite和手机短测已完成，外部PostgreSQL待验收）。
4. 断线与后台恢复、观战目标原子切换、慢客户端背压；完整业务和场景失败用例（自动重连、观战、慢消费者新基线已测，后台/弱网待验收）。
5. 测量 AOI/dirty、紧凑块与本地移动预测；达到手机/弱网/带宽目标，评估 UDP/fallback，冻结 v1 协议和容量配置（分块已实现，真实大房间、高负载、弱网和生产部署待验收）。

当前冻结的是责任划分和提交规则：服务器权威、单一模拟拥有者、身份代次、输入执行确认、基线原子提交、增量基点和有界积压。字段数值、压缩和生产容量要经实现测量才能冻结。旧官方证据归档保持不可修改；自建实现新增证据单独编号。当前已经完成本机服务、Unity客户端、Android开发APK和短时真机联机验证，但不表示官方wire兼容、生产容量、TLS/WSS、弱网或60 FPS已经完成。

归档源码独立重跑通过，三场景实体数量边界及1500步最终公开摘要一致，原始重跑结果另存于`work/network_domain_probe_archived_rerun.json`。分块基线检查为277299字节/5块，完整服务端验证、Windows构建、Android ARM64 IL2CPP构建和真机应用烟测均通过；证据见`work/network_protocol_case/evidence/E-036.md`。严格审查需在新增证据后重新生成，审查证明引用和文件身份，不能代替网络/生产/手机高负载验收。图源码为`work/self_hosted_network_architecture.mmd`，已尝试渲染；本机没有mmdc，因此仅交付可编辑Mermaid，未交付SVG。
