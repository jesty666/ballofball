# 联机实现阶段报告

日期：2026-10-12。整体目标保持进行中。当前已接入Unity联机页面并构建Android ARM64开发APK；本机端到端和首轮真机应用验证通过，公网弱网及高负载验收尚未完成。

2026-10-14 组队邀请链路已接入：新增 `room_invites` 持久表、邀请过期/重复/权限校验、接受时的团战席位复核和条件状态更新。Node API 提供邀请列表、发出、接受、拒绝；Unity 大厅显示收到的邀请，等待中的团战房间可打开好友列表按当前队伍邀请，接受后直接进入房间。新增业务测试通过，Node 7/7、C# 房间/UDP完整验证通过；Android ARM64 IL2CPP 网络构建通过，APK 为 `unity_ball/Builds/Android/CellGardenNetwork.apk`（本轮未安装到设备）。这属于自建控制面语义，不是官方线上 wire 兼容结论。

2026-10-14 对局内同步优化：UDP `latest_state` 模式下，Unity `RoomConnection.Pump` 会合并连续场景 delta，只保留该连续段中最新状态；基线、输入结果、心跳、错误和重同步消息保持原顺序，WebSocket 连续 delta 不跳帧。新增 `LatestStatesCompacted` 运行指标，用于 Android profile 区分“服务端未发送”和“客户端主动丢弃过时显示状态”。Unity 网络回归和 Android ARM64 IL2CPP 构建通过，APK SHA-256 为 `1FD0449E19C9151386340B38C427CDB032AA51D266D56DEB4F3AA2E4302484FD`。该优化只影响显示追赶，不改变权威输入、吞噬、吃豆、分身或吐球结果。

2026-10-14 场景复制热路径优化见[Capture优化报告](2026-10-14_replication-capture-optimization.md)：AOI候选索引原地排序、精确大小快照数组/字典、规范哈希使用 `ArrayPool<byte>`，保持 canonical hash 不变。50席位高分身弱网和完整 `Verify.ps1` 通过；Android 真机 30秒 profile 为 60.46 FPS、帧间隔 P95 18.68ms、Pump P95 1.762ms，仍需继续测公网 UDP/TLS 和持续高实体手机压力。

2026-10-13 最新进展见[最新状态同步报告](2026-10-13_network-latest-state-report.md)：场景delta与可靠动作流分离，按已确认快照生成增量，客户端保留64个共享记录历史并坚持完整hash验证。50人60秒重度UDP损伤通过，权威24.995Hz，状态间隔P95/P99为196.24/255.96ms；普通UDP和WS各30秒通过。新APK已同步协议DLL并安装，49桌面加1手机LAN通过，手机60档30秒采样60.462FPS、状态间隔P95 51.335ms、Pump P95 3.053ms、托管分配约33KB/帧。完整应用与真实HOME切后台10秒恢复通过，不重放旧操作。中间FAIL样本保留；动作结果P95约627ms、分配、发送预算、公网、多设备和持久恢复仍需继续优化与验收。

2026-10-13 最新传输实现以[可靠UDP验证报告](2026-10-13_network-udp-reliability-report.md)为准：双向可靠重传、累计ACK/后续32包位图、ACK-only不占序号、16位回绕和透明Envelope分片已经验证。修复Windows远端端口关闭产生10054导致共享UDP接收循环退出的问题；隔离回归处理202次端点错误后其他玩家仍可提交输入。50人两分钟UDP丢包压力通过110761条执行输入、400次分身确认、0拒绝，权威24.996Hz。49桌面+1手机LAN UDP通过，手机当前120档30秒采样120.75FPS、帧间隔P95 10.53ms、Pump P95 2.18ms、平均托管分配20.5KB/帧、GC138次；分配仍需优化。旧段落中的5次重试和按MTU拆BaselineChunk说明已被本次实现替代。整体目标继续进行，尚未证明公网、独立双手机、拥塞控制、数小时长跑或房间持久恢复完成。

2026-10-13 最新进展见[移动与生命周期连续性报告](2026-10-13_network-motion-continuity-report.md)：修复球/吐球同代次 AOI 再入旧位置插值，并将更新后的表现起点接到旧显示时间线。完整回归、Windows/Android 应用流程通过；50 客户端有序 TCP 延迟/暂存场景通过 99550 次自有分身连续性检查，输入拒绝 0。49+1 手机样本帧间隔 P95 18.43ms、Pump P95 1.575ms，实际绘制带皮肤球峰值41。该验证仍不等于公网、独立多设备或持续800球手机渲染已完成。

最新客户端记录复用见[记录池验证报告](2026-10-12_network-record-pool-report.md)：固定包 fixture hash 相同，decoded Apply 分配从101556降至712 B/提交，包含Protobuf解析从235897降至135020 B/提交。完整服务端、Windows/Android应用与49+1手机负载通过；手机30秒帧间隔P95为18.36ms、有效分配14327.55 B/帧，实际绘制带皮肤球峰值31。不同手机轨迹不能用于严格前后百分比，整体目标保持进行中。

此前客户端优化验收见[状态复制性能报告](2026-10-12_network-client-performance-report.md)：双字典/排序/编码缓存复用与彩豆同代次AOI重新进入刷新修复通过。50客户端120秒保持24.999Hz，126666条输入执行结果、0拒绝，暂停消费后重基线及断线重连成功；实际球峰值58，不能当作800球服务端压力。独立800球/2850彩豆/600吐球客户端投影P95为1.998ms。Android ARM64重新构建安装，真实应用流程通过`processed=78`，手机设备为原有`a402ea77`。完整服务端回归仍通过。30秒对照按状态提交数归一的客户端进程分配下降69.0%，不是手机帧分配或60FPS结论。

## 1. 已写入的实现

Node.js/TypeScript服务在`server/business`，C#权威房间在`server/room`，共享schema在`server/protocol/room.proto`。业务实现账号注册/登录、Argon2id密码摘要、access/refresh会话轮换、房间/准备/开局、匹配和取消状态、在线列表及player/watch一次性入场票据。数据库支持本地PGlite持久运行与PostgreSQL连接配置，当前实际测试使用PGlite。

Domain新增按每个玩家提交的指令批次，以及显式真人/机器人控制来源。旧单人入口保持，现有物理与手感常量未重写。食物、吐球和刺新增生命代次，服务端编码避免数组槽复用误认同一实体。房间使用单一拥有者actor，网络输入和输出排队有限制。

房间协议实现权威连续tick、完整视图基线、相对已提交视图的增量、输入处理结果、重复分身动作去重、隐藏/删除区别、状态摘要、重基线、观战目标代次和重连session代次。C#和JavaScript使用相同Protobuf schema；规范化hash明确省略proto3默认值并固定实体/玩家排序，已修复跨语言默认零值重编码差异。大基线增加`BaselineBegin`/`BaselineChunk`分块路径：单个envelope仍限制为256KiB，块大小64KiB，总装配上限2MiB，收齐后要求声明总字节数精确匹配并以SHA-256校验，最后一次性提交。增量发送前也检查完整Envelope大小，超过256KiB自动转基线，避免大视野更新被误判为连接故障。服务端每个权威tick只构造一次不可变`WorldSnapshot`，订阅复用完成AOI筛选和hash；50人/2850彩豆基准中重复构造138.36ms，复用投影59.98ms。

`unity_ball/Assets/Ball/Network`是共享客户端真实源码，不是测试替身。`RoomConnection`使用ClientWebSocket，后台线程只接收，主线程Pump验证/提交，收发积压均有上限；`ReplicatedScene`完整验证候选后更新只读场景。相机支持显式观察席位，名字目录支持网络玩家名单。手机应用已调用这条路径，登录注册、房间、匹配、在线名单采用现有水墨UI资源。

## 2. 验证与原始入口

| 验证 | 结果 | 范围 |
|---|---|---|
| C#房间、Domain、协议、客户端及smoke构建 | PASS，0警告/错误 | .NET10/CoreCLR，共享核心netstandard2.1 |
| Domain多人检查 | PASS | 3玩家独立输入、空闲真人隔离AI、KeepDirection、同帧分身吐球、非法批次不推进 |
| 旧入口等价 | PASS，2000帧 | 每帧球/食物结构与新批量入口一致 |
| 旧本机公开状态回放 | PASS，1500帧摘要未变 | 与E-031首次公开状态hash一致，不代表跨端锁步 |
| C#复制场景检查 | PASS | 基线、delta、SHA256、坏摘要原子拒绝、插值历史 |
| 基线分块检查 | PASS，277299字节/5块 | 64KiB分块、2MiB上限、声明/实际字节数校验、SHA-256重组和完整客户端投影 |
| 增量预算保护 | PASS | 发送前检查完整delta envelope，超过256KiB回退基线；自然大delta压力仍待补测 |
| 世界快照复用 | PASS | 50人/2850彩豆基准，重复构造138.36ms，复用投影59.98ms；仅为Windows服务端基准 |
| Unity插值与构建回归 | PASS | 一 tick 40ms、8 tick突发上限4 tick、恢复与重置检查通过；Windows与Android ARM64 IL2CPP开发构建通过；仍未测真机帧时间/GC |
| 官方libscene传输回放 | PASS | 原始ARM64离线回放验证可靠/普通opcode100、CRC、RTO、累计ACK、缺口重传与16位回绕；不等于官方服务器执行确认 |
| Unity发送顺序与服务端AOI | PASS | 客户端改为单FIFO/单发送循环，服务端快照加入空间索引；线性AOI集合对照通过，完整 Node/C# 房间回归通过 |
| HTTP业务测试 | PASS | 账号、权限、在线、准备/开局、ticket角色、refresh一次轮换/退出 |
| 数据库持久与并发刷新 | PASS | 重开本地数据库账号保留；并发refresh只一个成功 |
| 团战席位/取消竞态 | PASS | 10x5容量、取消先提交与Assigning先提交 |
| 真实房间跨语言集成 | PASS | C#进程、JS两玩家/观战、共享C#客户端，hash、连续delta、输入结果、动作重复、观战限制/切换、重连替换旧socket、慢消费者新基线、Node实际开局 |

总验证脚本`server/Verify.ps1`通过`BALL_NETWORK_SERVER_VERIFY PASS`；Node共4项集成测试通过。真实房间测试会自己启动并关闭测试进程，随机端口与密钥，无需预先运行服务器。独立客户端smoke使用手机客户端同一源码建立真实WebSocket连接。

Unity完整编辑器回归日志为`work/unity_network_domain_verify.log`，已出现`BALL_VERIFY PASSED`、`BALL_GAMEPLAY_REGRESSION PASSED`和`BALL_WHEEL_REGRESSION PASSED`，编辑器正常退出。自由/团战/练习分别22500步通过；800球压力单步P99为8.381ms。分块Windows构建记录在`work/unity_network_windows_build_totalbytes.log`，Android ARM64 IL2CPP构建记录在`work/unity_network_android_build_totalbytes.log`；最新真机日志`work/network_android_smoke_timeout.log`包含`BALL_NETWORK_APPLICATION_SMOKE PASSED processed=77`。此前同一流程处理过79个操作。这些是本机开发构建和短时烟测，不是高负载或60 FPS验收。

Unity Mono序列化专项日志为`work/unity_network_serialization_verify.log`，第325行记录`BALL_NETWORK_UNITY_SERIALIZATION PASSED`，第511行确认正常退出。实际执行了Protobuf编码/解析、场景投影和坏基线拒绝；补齐`System.Runtime.CompilerServices.Unsafe`依赖后通过。此结果不代表Android IL2CPP/AOT或手机WebSocket已经通过。

本轮新增插值/构建回归日志为`work/unity_network_windows_interpolation_v4.log`和`work/unity_network_android_interpolation_v4.log`，均包含插值边界与Unity序列化通过标记；Android APK为`unity_ball/Builds/Android/CellGardenNetwork.apk`，SHA-256为`1c4f2f1ce4c53303c9a3e669769983da50c375c51f7f6489fb382a750acf99b7`，大小61191354字节。此处只证明构建和确定性验证，不证明真机60 FPS、弱网重传或双设备同步。

本轮对局同步实现补强：`RoomConnection` 的 Hello 之后所有输入、提交确认、心跳、重同步和观战请求进入单一有界 FIFO，限制32条/512KiB，避免并发发送任务造成顺序不确定；`SceneReplication` 在每个权威tick构造 `WorldSpatialIndex`，订阅只查询相交格子并保留精确AABB与自己的分身强制可见规则。`server/Verify.ps1` 新增独立 `WORLD_AOI_GRID_CHECKS PASS slots=2 exact_entity_sets=true`，本轮基准为 `fresh_ms=163.19 shared_ms=63.89 entities=2908`。

```powershell
& E:/ballofball/server/Verify.ps1
& E:/ballofball/server/Sync-UnityProtocol.ps1
& E:/ballofball/server/Start-LocalServers.ps1
Invoke-RestMethod http://127.0.0.1:7080/health
```

启动/停止、API及完整协议说明见 [server/README](../server/README.md)。本地启动仅监听127.0.0.1，使用HTTP/WS；TLS部署尚未验证。SDK10.0.401下载后按微软release metadata SHA512验证，Node24.11.1。

2026-10-12本轮只读复查：业务7080的`/health`返回`status=ok, roomHostReady=true, protocolVersion=1`。这是当前本机服务存活检查，不是公网或手机端验收；进程信息见`server/data/local-processes.json`，密钥不写入报告。

## 3. 距最终目标的差距

新增[Android联机帧时间采样](2026-10-12_network-android-frame-profile-report.md)：49电脑客户端+1手机真实房间通过，手机30秒同步AOI峰值84球/292吐球，实际绘制带皮肤球峰值28。帧间隔P95 18.50ms、Pump P95 1.62ms、渲染提交P95 1.00ms；有效分配约18KB/帧、GC计数差值64，仍需优化，不能据此宣称持续800球或全设备60FPS。接收缓冲已复用，全席位出生质量限定到权威房间的`UniformStartMass=true`，单机默认规则保持原样。最新APK和哈希见该报告。

登录/注册、房间、匹配、在线和观战已经接入手机UI和应用路由，应用层增加新票据重连及后台输入清理。后台长驻/恢复的操作系统生命周期仍需专项验收。基线已经支持单包和分块两条路径：单envelope <=256KiB，超过后按64KiB分块，总装配上限2MiB，摘要校验失败或5秒内未收齐会拒绝并关闭连接。业务账号/会话持久，房间/匹配/presence仍在内存，进程重启后的成员恢复未实现。

本轮补齐多人高分身压力：`SpawnPlayer` 现在让所有席位使用 `PlayerStartMass`，不再只给 owner 0 使用大质量。50席位、40秒、16000初始质量回归峰值可见分身201，权威tick 25.0204Hz、输入拒绝0，且重基线/重连/弱网上行下行暂存通过；详情见[多人高分身压力报告](2026-10-12_network-high-fragment-load-report.md)。Android ARM64 APK已重新构建并在真机应用烟测中通过`processed=77`。

当前已有本机协议、核心、业务、Android应用及50客户端两分钟负载证据；没有证明生产Linux容量、多人持续吐球全负载、数小时长跑、TLS、公网弱网、可靠UDP或Android60FPS。客户端状态复制已完成首轮分配优化，手机分配/CPU仍需专项测量，不能从Domain单步CPU反推手机体验。真实房间自然产生超过256KiB基线的稳定场景仍需补测。上述事项继续按完整目标推进，不缩小为“接口与测试完成”就结束。

官方传输补证保存在`work/network_protocol_case/evidence/E-040.md`：`libscene.so`原始ARM64回放显示可靠opcode100会保留重传段，初始RTO为100ms，选定100ms样本更新到300ms；接收CRC使用反射多项式0xE0、init/xorout 0xFF；累计ACK、显式缺口和16位序号回绕均已通过。由于socket、时钟和队列边界是离线桩，官方服务器包化、鉴权和“操作已执行”ACK仍未确认。

## 4. 应用接入与本轮验证

`BusinessClient`使用UnityWebRequest，令POST明确携带JSON，正确处理204空正文；会话代次隔离迟到登录/刷新结果，销毁时取消挂起任务。应用不持久保存明文密码或票据。页面代次隔离迟到查询及退出账号回调。房间每秒轮询版本，presence每5秒续期；房主开局先调用业务接口，其他成员检测到running后入场。

对局在首基线验证完成后创建表现层。输入每渲染帧最多提交一次40ms当前指令，避免暂停后的补发洪峰；插值按状态到达时间与服务端tick跨度累计，HUD每200ms更新。设置清理输入并继续消费服务器状态，不暂停权威时钟。退出玩家对局执行业务leave，退出观战只释放观战连接。连接中断最多30秒尝试新票据/新RoomConnection，不重发旧分身动作；观战恢复和目标切换遵守基线保护间隔。

真实开发player烟测由`NetworkApplicationSmoke`驱动实际页面按钮、HTTP与WebSocket，开发构建且显式参数才启用。Windows首轮完整通过，日志`work/network_application_smoke_v4.log`记录`BALL_NETWORK_APPLICATION_SMOKE PASSED processed=78`。Android首轮IL2CPP真机也记录相同标记；手机为`a402ea77 / 22081212C`，通过ADB reverse连接本机7080/7081。该流程覆盖注册、在线tab、房间成员/准备轮询、开局、持续输入结果、设置不断开、旧连接替换后应用自动重连、观战订阅、业务leave、取消匹配和退出会话。更完整的登录/在线观战/成功匹配验收继续在后续日志记录。

Windows截图在`unity_ball/Builds/NetworkWindows/NetworkSmoke`；首轮手机截图已拉取到`work/network_android_smoke_v1`，包含注册/大厅/在线/房间/对局/设置/重连。已目视核对桌面大厅和对局、手机在线列表，非空渲染且布局无相互遮盖。烟测短时间/本机连接不证明稳定帧率、800球、两台手机或公网性能。

构建入口为`Ball.Editor.NetworkVerification.BuildWindows/BuildAndroid`；开发构建设置`InsecureHttpOption.DevelopmentOnly`及Android Internet权限，生产仍需HTTPS/WSS。APK路径`unity_ball/Builds/Android/CellGardenNetwork.apk`，现有应用标识`org.cellgarden.offline`保持。USB断线或Unity重启ADB可能清除reverse，手机测试前必须重新确认7080/7081映射。

2026-10-13 后台恢复补强：进入后台时释放旧房间 socket，前台通过新票据和完整基线恢复，并丢弃旧输入队列；观战恢复原目标和无控制权限。Windows 实际房间烟测、应用全流程及服务器 5 项测试通过；Android 真机 HOME/恢复也通过 `BALL_NETWORK_ANDROID_BACKGROUND_VERIFY PASS`，日志中 session `1→2`、`stale_actions=0`、观战恢复和 `processed=91` 均已确认，详情见 [后台恢复报告](2026-10-13_network-background-recovery-report.md)。

2026-10-13 低延迟传输补强：新增 `server/protocol/DatagramProtocol.cs`，定义连接 ID、版本、标志、16 位序号、累计 ACK/32 位位图和 CRC8；`DatagramAckWindow` 覆盖重复包、乱序包及序号回绕。房间服务新增 `UdpRoomHost`/`UdpPeer`，握手包中的 Protobuf `RoomHello` 使用同一票据签名校验，连接绑定到远端地址和 connection id；服务端维护有界可靠发送窗口、初始 RTO100ms并按RTT/方差更新、30–500ms夹限、12次发送上限及 ACK-only 包。Unity `RoomConnection` 已支持 `udp://` 端点，先等待握手确认，再接收基线/增量并自动发送 ACK；业务票据新增 `udpEndpoint`，应用优先 UDP，握手失败时新建 WebSocket 连接回退。

本轮新增验证：`DATAGRAM_PROTOCOL_CHECKS PASS round_trip checksum_wrap cumulative_ack`、`UDP_ROOM_TRANSPORT_CHECKS PASS ticket_binding handshake_ack baseline client_baseline input`。后者启动真实 UDP socket，签发短期入场票据，完成服务端握手、Unity共享客户端基线装配和输入提交。UDP 基线块按 MTU 预算发送，客户端装配上限提升到4096块但仍受2MiB总字节、SHA-256和超时保护。`server/Verify.ps1`、Node业务测试及 Unity `BALL_NETWORK_WINDOWS_BUILD PASSED` 均通过。

当前 UDP 仍是自建协议实现，不声称与官方 wire 字节兼容；公网 NAT、丢包/乱序长跑、TLS/WSS、双手机同房间和真实移动端 UDP 权限/网络切换仍需单独验收。官方协议证据继续以本报告前文和 `docs/2026-10-12_official-network-protocol-analysis-report.md` 为准。
2026-10-14 房间宿主已接入版本化、原子替换的 `MatchSimulationCheckpoint`：每约1秒保存权威模拟，启动时恢复房间，旧会话/输入/ACK窗口不恢复并要求新基线；关闭房间会删除 checkpoint。`ROOM_CHECKPOINT_CHECKS` 与真实本机宿主进程重启复测通过，详情见[房间 checkpoint 恢复报告](2026-10-14_room-checkpoint-recovery.md)。

2026-10-14 Node 控制面已接入 `lobby_rooms`、`lobby_members` 和 `match_attempts` 持久表。业务进程启动时恢复等待中/运行中房间和匹配队列，并对运行中房间重新 provision；presence 仍按15秒租约从离线开始。新增 `Lobby restores rooms and match attempts while presence starts offline` 回归，Node 全部 8 项测试通过。
