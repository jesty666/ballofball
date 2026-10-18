# 自建联机服务

2026-10-17 当前后端 `20261017T045237Z-064c57` 按全队最高段位自动分配团战人机：
青铜到白金低级，钻石/大师中级，王者/超神高级。同档匹配，排队后固定本局强度，
取消重排才重新读取段位。客户端正式版 1.0.16 移除手动强度控件，旧修改接口拒绝
覆盖自动规则。149 项业务测试、真实服务链路、候选 Linux 镜像及公网检查通过。
真人队伍仍使用发育送球助手，高级纯人机保留两组搭档和一名游走补给。
详见[按段位分配 AI](../docs/2026-10-17_rank-based-team-ai.md)，上一版行为证据在
[团战 AI 三档](../docs/2026-10-17_team-ai-difficulty.md)。

局内五秒短语音使用协商后的 `room_voice` 能力：房间 7081 HTTP 临时中转有界
Opus 媒体，可靠游戏通道只传小通知。活连接独立凭证、观战只读、30 秒读取有效期，
不写入检查点/历史；旧端省略新消息。协议和验证见
[局内五秒短语音](../docs/2026-10-17_match-voice.md)。

最新昵称限制：后端 `20261016T082131Z-b422d6` 将新本轮昵称限制为最多 12 字，
保留旧房间/队列的既有名字以支持恢复，Node 119/119。客户端取消孢子流光与发光，
恢复静态原图。详见[当前魔法屋与昵称规则](../docs/2026-10-16_spore-house.md)。

最新孢子收藏：后端 `20261016T074724Z-b0fe58` 已加入 48 款孢子、前 5 款免费、
43 项权威战绩任务和永久收藏/装备保存。房间成员装备包含本人；魔法屋和局内纹理
需使用新版客户端。见 [魔法屋与孢子收藏](../docs/2026-10-16_spore-house.md)。

最新吐球规则：后端 `20261016T062610Z-9a5593` 已启用新对局孢子碰边停止、斜吐
沿边滑动，服务器与客户端预测一致。新客户端需覆盖安装；旧回放和旧检查点
保持原规则，见 [吐球碰边停止](../docs/2026-10-16_feed-boundary-stop.md)。

最新增量：已部署全局吞噬横幅反馈及复活 3 秒保护，保留旧端协商兼容与历史规则
回放，见 [吞噬广播与复活保护](../docs/2026-10-16_match-feedback-respawn.md)。

2026-10-16 当前正式后端已迁至 `http://ball.714217.xyz:7080`，Docker 数据与原密钥保留，旧 Mac 权威服务停止。新自由模式 50 人，团战 8×5，两模式均为 12 分钟。已完成固定目标观战、自由模式中途加入及最小总质量 AI 替换；完整 .NET 和 Node 113 项通过，真实域名 WS/UDP 与 Unity 观战转参赛、长断线恢复通过。部署、证据和测试边界见 [域名后端与中途加入](../docs/2026-10-16_remote-backend-and-late-join.md)，后续更新使用 [Docker 部署流程](deployment/README.md)。下面的 Mac/手机记录属于其注明的历史版本。

已实现 Node.js 账号/大厅接口、独立 C# 权威房间、Protobuf 场景复制和 Unity 联机页面。2026-10-15 创建许可、准入恢复与客户端结果确认已升级到 Mac 本机服务，原数据库保留；恢复专项的 Node 50/50、C# 全套、Mac 七例 HTTP 恢复和完整原生应用证据见[恢复与隔离汇总](../docs/2026-10-15_network-recovery-fencing.md)。联机 UI 和主页居中已完成，当前新协议 Android 两包也已编译并验证签名，版本及哈希见 `work/independent-control-build-manifest-20261015.json`；用户选择稍后安装，手机尚未验收。历史 Android 验收见[实施进度](../docs/2026-10-12_network-implementation-progress.md)；职责边界见[联机架构基线](../docs/2026-10-14_online-architecture-baseline.md)。

同日后续已把协商后的独立持续控制与可靠分身通道升级到本机服务，升级前确认无活跃房间、保留数据备份，升级后健康检查通过，见 [部署记录](../work/independent-control-deployment-20261015.json)。50 个共享客户端 UDP harsh 注入测试运行 50 秒、24.975 Hz，处理 400 个分身和 45,477 个控制、两类拒绝均为 0；同版本 Mac 完整应用 smoke、全操作/分身/吐球三例轻微波动原始绘制轨迹均通过。这些是本机传输与应用验证，新协议手机包未验收，先前 UI APK 不包含此协议改动；手机安装按用户选择稍后进行。契约、原始证据与后续范围见[持续控制与分身事件分离](../docs/2026-10-15_network-independent-controls.md)，不能据此宣布联机优化整体完成。

## 本地运行

后续在 Mac 上开发。业务服务要求 Node.js 24+，房间服务的 SDK 版本由 `global.json` 固定为 .NET 10.0.401（允许同一版本线的更新补丁）。SDK 与 Unity 编辑器独立安装。

在 Finder 双击 `server/start.command`，会构建服务、安装缺失的 npm 依赖、选择 Mac 当前网络的非临时全局 IPv6。HTTP/WS 监听 `::`，UDP 绑定公布的具体 IPv6，保持回包源地址一致。双击 `server/stop.command` 正常停止业务和房间服务。启动窗口可以关闭，服务会继续在后台运行；电脑重启后需要重新启动。切换 Wi-Fi 或 IP 变化后，先停止再启动，并把新地址填入游戏的业务 API 设置。

也可以在项目根目录使用 Terminal：

```bash
./server/start-local.sh --ipv6
curl http://127.0.0.1:7080/health
./server/stop-local.sh
```

启动完成后会显示 `Business API`、`Room WS` 和 `Room UDP` 地址，并把业务地址写入本机忽略提交的 `unity_ball/Assets/Ball/Runtime/Resources/DevelopmentServer.json`，供下一次 Editor Play 或开发包构建读取。游戏中的业务 API 地址仍可手动修改。IPv6 URL 使用方括号，例如 `http://[2409:8a38:80a0:c8a0:1ca0:7d8e:2cd0:e9e2]:7080`；房间票据自动发布对应 IPv6 WS/UDP 地址。`--lan` 仍可显式启用 IPv4 开发模式。

只在本机测试时运行 `./server/start-local.sh`，HTTP、WebSocket 与 UDP 都只监听回环地址。自定义参数示例：

```bash
./server/start-local.sh --public-host 192.168.1.20 --bind-host 0.0.0.0 \
  --business-port 7080 --room-port 7081 --udp-port 7082
```

脚本优先使用 `BALL_DOTNET` 指定的 .NET，其次在 `PATH`、`~/.dotnet/dotnet` 和项目 `tools/dotnet/dotnet` 中查找。Node/npm 使用当前环境或 `BALL_NODE_BINARY` / `BALL_NPM_BINARY`。Finder 启动不依赖 Windows 的盘符。进程状态记录在 `server/data/local-processes.json`，带进程身份校验；停止脚本先发送正常退出信号，避免结束与项目无关的进程。

原 Windows 电脑仍可使用 PowerShell 脚本（原机器的 SDK/Node 路径需要按当地安装修改）：

```powershell
Set-Location E:/ballofball/server/business
& D:/nodejs/npm.cmd ci
& E:/ballofball/server/Start-LocalServers.ps1
Invoke-RestMethod http://127.0.0.1:7080/health
```

手机与电脑在同一局域网时，可让票据直接返回局域网地址（把地址替换成电脑的 IPv4）：

```powershell
& E:/ballofball/server/Start-LocalServers.ps1 -PublicHost 192.168.110.24 -BindHost 0.0.0.0
```

`PublicHost`只写入业务层返回的 WebSocket/UDP endpoint，`BindHost`控制 Node 与 C# 房间监听地址；默认值仍是本机回环地址。局域网模式需要放行 `BusinessPort`、`RoomPort` 和 `UdpPort`，手机端不再依赖 ADB reverse 才能走 UDP。

启动脚本默认监听本机，自动生成本地内部通信与票据密钥，保存于`server/data/local-config.json`，不会打印密钥。使用局域网参数时按需放行端口。进程号与日志在`server/data`。更换端口可用`-BusinessPort`、`-RoomPort`和`-UdpPort`。

开发环境使用 PGlite 持久数据库，执行 PostgreSQL SQL；账号、会话、房间成员、房间状态和匹配尝试可跨重启保留，设置 `DATABASE_URL` 即可使用 PostgreSQL。checkpoint 默认目录为 `server/data/room-checkpoints`，可通过 `BALL_CHECKPOINT_DIR` 覆盖。格式 2 将权威模拟与退役名单、已消费票据、session generation 和 UTC 断线观测记录原子保存；重启恢复最近成功写入的状态，客户端重新取票并建立完整基线。未结束且未主动退出的已分配成员不因 detach 超过 30 秒失去恢复资格；断线记录仍保留，但不再作为成员准入截止时间。旧连接、ACK 窗口和待处理输入不会恢复；过期/已消费票据、退役名单、generation 和取消屏障仍须检查。

Node 从 `lobby_rooms`、`lobby_members` 和 `match_attempts` 重建控制面。running 房间核对原宿主 identity/固定规格，缺失时结束并释放成员；starting 使用原子 `reconcile-or-fence`，只恢复同一 authority 或撤销原创建许可，不重新 provision。每次新的显式开局轮换 requestId 并推进 roomGeneration。在线 presence 是 15 秒租约，重启后从离线开始，需要重新 heartbeat。

内部创建须先 `POST /internal/rooms/prepare`（完整 RoomSpec），再将返回许可与规格一起以 `{spec,permit}` 发到 `POST /internal/rooms`；旧无许可 HTTP 创建入口已关闭。许可使用单调 30 秒期限，待用上限 128；未知、撤销、到期或旧 boot 许可不能新建。`creation-operations/` 子目录保存 boot 代次并持有独占所有权，不能当普通缓存删除。升级应先停止旧业务与旧宿主，再启动新宿主，最后让新业务 restore+flush；详细契约见[创建许可报告](../docs/2026-10-15_room-creation-fencing.md)和[准入恢复报告](../docs/2026-10-15_room-admission-recovery.md)。

生产环境提供`BALL_INTERNAL_KEY`、`BALL_TICKET_KEY`、`DATABASE_URL`、`BALL_ROOM_HOST_URL`、`BALL_PUBLIC_ROOM_URL`和`BALL_PUBLIC_UDP_URL`；房间服务监听`BALL_UDP_PORT`（默认7082），UDP 绑定可通过 `BALL_UDP_BIND_HOST` 单独指定，省略时沿用 `BALL_BIND_HOST`。业务票据同时返回可靠WS/WSS地址和低延迟UDP地址。业务服务前置HTTPS，房间可靠连接前置WSS，UDP端口需单独放行。内部密钥至少32字节；内部控制接口不暴露给手机。当前本机HTTP/WS/UDP只用于开发验证，不代表TLS、公网NAT或跨网部署已完成。

## 验证

UDP 回显计时通过 `RoomHello.timed_datagrams` 协商 v3 可靠数据/ACK 头，latest-state、独立上行 ControlFrame 和初始握手保留 v2。当前 Unity 普通对局默认开启，客户端可通过 `timing-off` 的负载参数关闭以做对照；详见[计时报告](../docs/2026-10-13_network-udp-echo-timing-report.md)。固定高 RTT 零丢包的采样问题已验证修复；强丢包场景的操作确认仍应单独测量。

```bash
./server/verify.sh
./server/sync-unity-protocol.sh
```

验证脚本构建C#服务端/客户端，检查三个玩家独立控制、松手持续、同帧分身吐球、坏指令整批拒绝、2000帧旧入口等价。客户端场景测试检查完整基线、增量、摘要、坏摘要不提交与插值历史。Node测试验证账号、权限、持久化、刷新竞争、10x5席位、取消竞态；另启动真实C#进程，使用JavaScript和共享C#客户端验证连续状态、执行结果、重复动作、观战、重连、慢消费者新基线和HTTP真实开局。

客户端还检查彩豆同代次重新进入AOI、颜色变化刷新及错误代次拒绝后的恢复，执行800球/2850彩豆/600吐球的独立复制场景基准。真实房间50客户端负载使用相同Unity网络源码，启动隔离进程并清理；运行前先构建房间：

```bash
dotnet run --project server/load/Ball.RoomLoad.csproj -c Release -- 120 50 work/room_load_recheck.json
```

120秒本机验收通过，实际可见球峰值58，尚不覆盖800分身权威房间或手机帧时间。数据与测试范围见[客户端性能报告](../docs/2026-10-12_network-client-performance-report.md)。

弱网输入流控可运行 50 客户端、40 秒有序 TCP 延迟/暂存回归：

```bash
dotnet run --project server/load/Ball.RoomLoad.csproj -c Release -- 40 50 work/room_weak_stop_50.json weak
```

该测试覆盖上行短时暂存、下行短时暂存、重基线、重连、单次 Stop 恢复和连续分身动作；详情见[弱网输入流控报告](../docs/2026-10-12_network-weak-input-flow-control-report.md)。它不模拟 UDP 丢包/乱序或公网带宽。

高分身压力使用同一负载命令和 `playerStartMass=16000`：50 个席位都会按配置质量出生，40 秒回归峰值可见分身201，报告见[多人高分身压力报告](../docs/2026-10-12_network-high-fragment-load-report.md)。这项压力数据仍是Windows服务端/共享客户端结果，不是Android帧时间。

Android真机可用`mobile`模式占用1个席位，电脑驱动另外49个：

```bash
dotnet build server/load/Ball.RoomLoad.csproj -c Release
dotnet run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 55 50 work/room_android_profile_recheck.json mobile 1000
```

需要已安装支持 `ballNetworkProfile` 的开发 APK。ADB 优先使用 `BALL_ADB`，否则从 `ANDROID_SDK_ROOT` / `ANDROID_HOME` 或 Mac 的 `~/Library/Android/sdk` 查找，再回退到 `PATH`。默认连接唯一在线设备；多台设备时设置 `BALL_ADB_SERIAL`（或 `ANDROID_SERIAL`），无需修改源码。自动创建临时房间、票据/端口映射并拉取30秒的帧时间、Pump、渲染、GC、payload字节和截图；采集后返回主页。第五参数为初始质量，单机默认出生规则由`UniformStartMass=false`保持。测量范围和原始证据见[Android帧时间报告](../docs/2026-10-12_network-android-frame-profile-report.md)。

Protobuf定义在`protocol/room.proto`，C#生成依赖版本由csproj固定，Node依赖由package-lock.json固定。Mac 使用 `sync-unity-protocol.sh` 将协议 DLL、Google.Protobuf 与 Unsafe 依赖导入 Unity，Windows 可用 `Sync-UnityProtocol.ps1`。`Assets/Ball/Network`同时作为独立客户端项目编译。更改协议后须重新生成/同步，不手改生成文件。

## 业务API

除health、register/login/refresh外均使用`Authorization: Bearer accessToken`。消息字段为camelCase。

| 方法 | 路径 | 行为 |
|---|---|---|
| POST | `/v1/auth/register` | username、nickname、password注册 |
| POST | `/v1/auth/login` | username、password；返回账号、access/refresh与过期时刻 |
| POST | `/v1/auth/refresh` | 单次轮换refreshToken，旧access失效 |
| POST | `/v1/auth/logout` | 撤销当前会话 |
| GET | `/v1/me` | 当前账号、房间与匹配状态 |
| POST | `/v1/me/avatar` | 当前账号头像，skinId 为内置纹理 ID+1，0 为默认；返回更新资料 |
| POST | `/v1/presence/heartbeat` | 续15秒在线lease |
| GET | `/v1/online?offset=0&limit=25&search=` | 分页在线列表、asOf和版本 |
| GET | `/v1/rankings?offset=0&limit=10` | 真实全服成长积分榜，limit 1..20；返回 offset/limit/total/players，条目含 position/accountId/username/nickname/rankPoints/rankLabel/rank |
| GET | `/v1/social/players/:id/profile` | 公开资料入口，供排行榜、在线与好友列表跳转 |
| GET/POST | `/v1/rooms` | 列表/创建，mode为free或teams；创建可选本轮 nickname |
| GET | `/v1/rooms/:id` | 房间成员/准备/开局状态 |
| POST | `/v1/rooms/:id/join` | team为自由0或团战1..8；可选本轮 nickname |
| POST | `/v1/rooms/:id/ready` | ready与可选team |
| POST | `/v1/rooms/:id/start` | 房主开局、需全员准备、机器人补满 |
| POST | `/v1/rooms/:id/leave` | 撤销控制权并退出成员 |
| POST | `/v1/rooms/:id/ticket` | role=player/watch，30秒一次性票据与房间endpoint |
| GET | `/v1/room-invites` | 当前账号收到和发出的组队邀请，过期邀请会在读取时标记 |
| POST | `/v1/rooms/:id/invites` | 等待中的团战成员邀请已建立好友关系的账号加入指定队伍 |
| POST | `/v1/room-invites/:id/accept` | 原子消费邀请并加入房间队伍，可选本轮 nickname；返回 `{invite,room}` |
| POST | `/v1/room-invites/:id/reject` | 拒绝待处理邀请 |
| POST | `/v1/matches` | mode匹配，可选本轮 nickname；5秒可机器人补员开局 |
| GET/POST | `/v1/matches/:id`、`/cancel` | 查询/裁决取消终态 |
| GET/POST | `/v1/party` | 读取/创建本队5席组队状态；创建可选本轮 nickname，不创建自建房间 |
| POST | `/v1/party/nickname` | `{nickname}` 更新当前成员自己的本轮名，仅空闲队伍允许 |
| POST | `/v1/party/match` | 队长开始整队匹配，可选自己的本轮 nickname |
| POST | `/v1/party/leave` | 离开当前队伍 |
| POST | `/v1/party/invites` | `{inviteeAccountId}` 邀请符合条件的好友；5秒内同 pending 幂等返回，冷却后刷新邀请版本 |
| GET | `/v1/party-invites?direction=incoming` | 默认仅收到的 pending；`direction=outgoing` 查已发 pending，供发送端恢复冷却 |
| POST | `/v1/party-invites/:id/accept` | 可选本轮 nickname；允许替换受邀者空闲单人队，返回 `{invite,party}` |
| POST | `/v1/party-invites/:id/reject` | 拒绝待处理队伍邀请 |

房间开局为自由最多60玩家，或团战最多8队、每队5人（40席），未占真人席位为AI。主页默认进入自由匹配；团战入口展示自己的5人队，邀请好友后由队长开始整队匹配，不展示其余7队，也不要求自建房间的准备流程。创建房间另走成员准备与房主开局。取消先提交则不能分配；Assigning先提交则返回该状态，成功后可按房间退出流程处理。自动匹配为开发可运行策略，不是已逆向恢复的官方匹配规则。旧50席团战只允许从已有检查点恢复，新建请求不能使用兼容入口。详见[主页匹配与团战组队](../docs/2026-10-15_home-team-matching.md)。

可选 `nickname` 最多24字符，仅作为本轮显示名；未传时保留旧调用行为，不改登录账号 `username` 或公开资料昵称。队伍成员返回独立 `roundNickname`，空闲时可单独修改自己，匹配中/对局中拒绝修改。客户端 `BusinessClient` 旧签名保留，新重载在取消 token 前传入 nickname。

队伍邀请返回原字段及 Unix 毫秒 `updatedAt`、`resendAvailableAt` 和 `inviterRankLabel`。pending 邀请在5秒内重试不生成新通知版本；冷却后重邀刷新同一 id 的时间和有效期，接收端以 `id + updatedAt` 识别更新。发送端按服务器 deadline 倒计时，不能用永久“已邀请”标记禁用按钮。轻量通知卡仅在非 Gameplay 页面出现，后台取消专属轮询并在恢复前台后重查；局内打开设置也不会弹卡。上述接口与 UI 当前为源码实现，部署和真机结果见 [本轮报告](../docs/2026-10-16_reconnect-community.md)。

## 实时协议

连接票据endpoint，5秒内发送二进制RoomHello。成功返回SceneBaseline；客户端验证后发送StateCommitted。真人操作须完成该 session 的首次基线提交；已建立 session 的替换基线与输入资格分开，见下文重同步规则。WebSocket及未声明`latest_state`的UDP客户端使用连续delta：服务器按40ms tick相对最后已发送状态生成差异，最多保留8条未确认状态，delta序列化字节合计上限1MiB。StateCommitted携带状态ID及canonical hash，匹配保留快照后累计确认该状态之前的链；客户端同一次Pump仅发送最后一个成功校验状态的确认。窗口满时暂停场景发送，释放额度后继续从最后已发送状态生成差异；最旧delta超1秒未提交则新基线，基线超过5秒未提交断开。单次基线独立遵守2MiB总量上限，需确认后才恢复delta窗口。服务端与客户端完整队列仍有限制。窗口数和字节预算为自建设计，不是已恢复的官方常量。

新版Unity UDP握手声明`RoomHello.latest_state=true`。场景delta改走`FlagUnreliable=0x80`的独立序号通道，每条delta相对最后已通过hash确认的快照生成，缺失中间状态时允许提交更新的完整候选；分身动作、输入结果、控制结果、基线和心跳仍用可靠通道。另行协商的上行持续控制走独立 latest 通道，见下文 `independent_controls` 契约；它与下行场景不共享序号或重组状态。服务端最多保留64条/1MiB待确认delta，超限退休旧记录；客户端保留64份共享不可变记录的历史视图，支持服务端尚未收到新ACK时仍引用旧base。已确认快照落后权威超过50 tick时重建基线。每条最新场景消息上限256KiB，分片共用消息序号，缺片不阻塞后续完整消息；重组仅保留有界的最近消息。旧客户端保持原路径。该通道与窗口策略是自建方案，官方RTT/RTO证据不证明官方也使用本方案。场景通道的历史验证结果见[最新状态同步报告](../docs/2026-10-13_network-latest-state-report.md)。

实时连接优先使用票据中的`udpEndpoint`。UDP基本传输版本为2，协商回显计时后可靠数据/ACK可使用版本3，Protobuf业务协议版本仍为1。头部包含flags、connectionId、16位sequence、累计ACK、32位ACK位图、payload长度和CRC8；握手payload仍是同一Protobuf `RoomHello`，服务端验证短期票据并绑定远端地址。可靠通道序号从0开始，ACK和握手确认不消耗可靠数据序号，latest通道各有独立消息序号；累计ACK表示最后连续收齐的可靠包，位图表示其后32包，`FlagAckValid`区分尚未收到数据的空ACK。双方缓存可靠乱序包、按序交付和重传，初始RTO为100ms，按RTT/方差更新并限制30–500ms，到期重试间隔按当前RTO的一半加性增长，窗口限制4096包/4MiB，12次发送后退出。重复握手不重新入场，旧connectionId不进入新会话。UDP握手超时或不可达时，Unity重新向业务层取得同房间、同角色的新票据，再创建WebSocket连接回退；取消连接不会请求新票或启动回退。该UDP层是自建优化传输，不宣称与官方wire字节兼容。

Unity `RoomConnection` 在 `latest_state` UDP模式下会合并连续到达的场景delta，只保留连续段中最新的显示状态；基线、输入结果、心跳、错误和重同步消息保持原顺序，WebSocket连续delta仍逐条应用。该逻辑只减少客户端追赶过时画面的时间，不跳过权威输入、吞噬、吃豆、分身或吐球结果。运行时 profile 输出 `latestStatesCompacted` 计数，用于区分服务端没有发送和客户端主动丢弃过时显示状态。

UDP 接收 payload 上限仍为 1200 字节。v2 头加 CRC 后最多 1221 字节；协商时间戳后可靠分片 payload 最多 1195 字节，连同 v3 头与 CRC 最多 1232 字节，加基础 IPv6/UDP 头后不超过 1280 字节。1196～1200 字节完整小消息采用已有 v2 头，保留旧分片总长度规则；1201 至 256 KiB 的完整 Envelope 通过 `FlagFragment` 透明分片，片头为大端总字节数和偏移各 4 字节。完整重组后才交给 Protobuf。超过 256 KiB 的基线使用应用层 Begin/Chunk，总量最多 2 MiB，仍校验摘要与超时。共享 UDP 收包不等待准入；64 槽、4 worker 的握手队列隔离忙/已关闭房间，独立 peer 按各自重传和活性限制退出。

50人UDP丢包动作与Android局域网采样的结果见[可靠UDP验证报告](../docs/2026-10-13_network-udp-reliability-report.md)。复现入口：

```bash
dotnet build server/room/Ball.RoomServer.csproj -c Release
dotnet run --project server/load/Ball.RoomLoad.csproj -c Release -- 120 50 work/room_udp_loss_recheck.json actions 1000 udp-loss
dotnet run --project server/load/Ball.RoomLoad.csproj -c Release -- 55 50 work/room_udp_mobile_recheck.json mobile 1000 udp mobile-host=192.168.1.20
```

`udp-loss`对每个桌面客户端双向注入丢包/重复/20ms延迟；`weak`只用于TCP，两者不能混用。上面的旧 `mobile-host` 手机入口需要同一局域网可达的电脑 IPv4 与 UDP 端口，按当前电脑地址替换 `mobile-host`；ADB TCP reverse不能转发UDP。手机需安装当前开发APK并连接ADB。服务器tick速率从真实房间起止采样计算，排除连接准备期间tick。fixture退出会释放测试房间进程、socket和临时票据文件。

以下双机和画面平滑记录属于先前版本，不覆盖本轮独立控制通道的手机包验收。双手机全局 IPv6 诊断使用 `python3 tools/verify-dual-android.py --transport udp` 或 `--transport ws`。先安装 `CellGardenNetworkDebug.apk`，服务通过 `--ipv6` 启动；两条 `--serial` 明确选择设备，默认隔离 2 真人诊断房间。结果与边界见 [Mac 联机审查](../docs/2026-10-14_network-mac-review.md)。旧 `server/load ... mobile-host` 入口仍是 IPv4 单手机历史 profile，不能据此宣称 IPv6 双机完成。 本轮独立调试包的真实 IPv6 双机 UDP 与直接 WS 均通过，两机约 60 FPS、输入拒绝为 0；Android 13 自身完整业务 HTTP/UI 流程也通过。范围为同 Wi-Fi、2 真人诊断房，详细延迟和日志见上述审查报告。

画面平滑专项可加 `--scenario dual-jitter --udp-jitter mild --presentation legacy|buffered`。工具仅为隔离房间临时代理 UDP，记录实际延迟/调度、最终绘制位置的速度与停顿；默认 `buffered` 使用连续快照时间线。2026-10-15 双真机对比及缓冲延迟代价见 [网络波动画面平滑](../docs/2026-10-15_network-jitter-smoothing.md)，该结果不替代跨公网或高负载验收。

基线小于等于256KiB时直接放入一个envelope；超过后发送`BaselineBegin`（字段21）和多个`BaselineChunk`（字段22）。每块上限64KiB，完整基线总量上限2MiB，`BaselineBegin.payloadSha256`校验原始`SceneBaseline`字节串。客户端必须收齐所有索引、验证总量和SHA-256后才一次性提交，缺块、重复块、越界、摘要错误或5秒内未收齐都会拒绝连接。当前已有277299字节/5块装配检查；真实房间自然生成的大基线仍需高实体场景补测。没有将seed当作跨端生成契约，权威食物状态直接复制。量化单位为1/1024，tick40ms。

新源码以 `RoomHello.independent_controls=true` 请求独立输入通道，由 `SceneBaseline.independent_controls=true` 回显确认；未回显时保留 legacy `InputFrame`，同一 session 不切换能力、不混用输入格式。方向量化范围仍是 [-32767,32767]。新 `ControlFrame` 仅发送绝对 `Stop`/`SetDirection` 与完整方向、`feed_held`、`centered_feed`、`target_relative_feed`；客户端先把松手继续走的意图解析为完整状态，`KeepDirection` 只保留在 legacy wire。UDP 控制使用独立上行 `DatagramLatestChannel`，仅接受 `FlagUnreliable`、未分片且应用载荷不超过 512 字节的 Control envelope，不进入可靠窗口；客户端一个最新发送槽、服务端每个已准入 peer 一个最新槽，未知连接不能分配槽。

持续控制以独立递增、可跳号的 `control_seq` 和累计 `ControlResult` 确认；分身以可靠 `SplitFrame.action_seq` 连续 FIFO 发送，每 tick 最多尝试一次，携带请求时捕获的历史方向。历史方向只用于每个母球的分身目标计算，不覆盖最新 held 移动、停止或吐球松手。新模式的 `InputResult.input_seq=split_action_seq=action_seq`，重复事件重放原终态结果，不能重复执行。客户端最多 6 个分身在途等待结果、另有 32 个待发送，服务端每 session 最多排队 32 个分身；控制发送和确认不受该动作窗口限制。legacy 保留 6 条合并输入确认窗口和原输入调度。`processed` 表示按玩法条件裁决尝试，质量或球数限制仍可令分身无子球，不能当作实际出生计数。

客户端实际写出首次 `StateCommitted` 后才发送新通道控制与分身；场景回调内的输入先留在本地。UDP 两条通道仍可乱序：服务端首次提交前仅保留一个最新控制且不执行，提交后按原到达时间检查有效期，fresh 同 tick 应用、过期返回 `input_expired`；首次提交前的 `SplitFrame` 和 legacy 输入得到终态 `resync_rejected` 并消费序号，不能提交后补执行。同一已完成首次提交的 session/subscription 替换 baseline 时，仍接受 `0 < baselineId <= 当前baselineId` 的在途控制和动作，不一律拒绝旧 baseline。已建立新通道会话在重同步期间继续发送控制和分身，首提交门不重新关闭；未来/零 baseline、旧 session 或不匹配 subscription 不能执行。

新通道的持续控制和每个分身各有 3 秒服务端应用入口有效期。只有新的有效控制样本续 held lease；心跳、分身和旧序号重发不续租，到期将移动置停止并松开吐球。分身按自身 `Room.Receive` 到达时间计龄，包含 mailbox 等待；过期按 FIFO 返回 `input_expired`，仍有效的新动作不因控制暂时丢包而被取消。这不是客户端点击至执行的跨端三秒保证。连接无应用活性 15 秒关闭不等于成员退役；对局未结束且成员未主动退出时，新有效票据可恢复。重连递增 sessionGeneration、替换旧连接，不自动重放旧动作，仍保留票据、退役及取消屏障。

控制确认与分身确认分别采样：新模式下 `processedControls/rejectedControls` 来自 `ControlResult`，`processedInputs/rejectedInputs` 来自分身 `InputResult`，控制拒绝不污染分身拒绝或推进动作序号；同房间混有 legacy peer 时，room 级 input 计数会汇总两种输入，不能当作纯分身计数。局内 RTT 使用独立往返探针，mailbox/模拟或动作确认耗时不能直接当作网络 RTT。当前本机 HTTP/WS 与 UDP 均未加密，公网 HTTPS/WSS、UDP 加密与 NAT 仍须单独部署验证；WS 独立控制只消除应用层互相排队，不能绕过 TCP 队头等待。完整契约和验收范围见[持续控制与分身事件分离](../docs/2026-10-15_network-independent-controls.md)。

hash为规范化CanonicalState的SHA256：字段按schema编号编码，proto3零/false/空字符串省略，entities按entityId排序、players按slot排序。不得将protobufjs显式零字段重新编码后直接比较C#省略零值的编码。摘要只检查复制视图，不比较插值画面或私有物理状态。entityId包含类型与slot，lifeGeneration隔离slot复用；隐藏和删除分开。

观战连接独立角色和订阅代次，不能发控制输入。目标切换需新基线提交，旧订阅不再提交。Unity相机支持显式观察owner，名字目录支持网络玩家名单；手机流程已经启用这条路径。

## 继续实施

UDP 可靠控制通道现在提供可协商的 `gap_reports` 能力。它是自建扩展，不是官方线上线格式：接收端在发现乱序缺口时，用有界的 `GAP1` ACK-only 载荷列出缺失序号；发送端只对每个序号提前重传一次，后续丢失回到 RTO。能力必须由双方在握手中声明，旧客户端会忽略该载荷。默认仍关闭，因为 50 客户端强丢包对照中它把输入确认 P95 从 450.42ms 降到 423.21ms，但重传从 49,802 增到 51,737；它适合在实测高延迟/丢包配置中显式启用。

本机单所有者下的业务/房间恢复、迟到创建隔离、准入元数据和客户端不确定结果确认已实现并部署，范围见[恢复汇总](../docs/2026-10-15_network-recovery-fencing.md)。独立持续控制与可靠分身也已部署，50 客户端 UDP harsh 短测、同版本 Mac 完整应用和三例逐帧动作验证已通过；新协议 Android 两包已生成，手机安装及独立多设备的画面和弱网验收稍后进行。生产存储及灾难恢复、50 客户端长跑、真实公网 NAT、限速和 TLS 仍需独立完成。本机短测不代表这些整体目标已经完成。
