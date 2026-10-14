# 自建联机服务

已实现 Node.js 账号/大厅接口、独立 C# 权威房间、Protobuf 场景复制和 Unity 联机页面。职责边界、官方逆向依据和自建协议责任见[联机架构基线](../docs/2026-10-14_online-architecture-baseline.md)。Android ARM64 开发 APK 及首轮真机应用验证已通过，公网弱网和 Android 高负载性能尚未验收。当前验证范围见[实施进度](../docs/2026-10-12_network-implementation-progress.md)。

## 本地运行

本机 Node.js 为24.11.1，.NET SDK10.0.401安装在`tools/dotnet`，SDK下载的SHA512已与微软release metadata一致。生产使用受支持的Node LTS和.NET10，不依赖Unity安装路径。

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

开发环境使用PGlite持久数据库，执行PostgreSQL SQL，账号、会话、房间成员、房间状态和匹配尝试可跨重启保留；设置`DATABASE_URL`即可使用PostgreSQL。房间宿主的权威模拟 checkpoint 默认写入`server/data/room-checkpoints`，可通过`BALL_CHECKPOINT_DIR`覆盖。房间宿主重启会恢复最近一次原子 checkpoint，然后要求客户端重新拿票据并建立完整基线；旧连接、ACK窗口和待处理输入不会恢复。Node业务进程启动时会从`lobby_rooms`、`lobby_members`和`match_attempts`重建控制面，并对运行中房间重新执行幂等 provision。在线 presence 是15秒租约，业务进程重启后不会伪造在线状态，用户需要重新 heartbeat。

生产环境提供`BALL_INTERNAL_KEY`、`BALL_TICKET_KEY`、`DATABASE_URL`、`BALL_ROOM_HOST_URL`、`BALL_PUBLIC_ROOM_URL`和`BALL_PUBLIC_UDP_URL`；房间服务监听`BALL_UDP_PORT`（默认7082），业务票据同时返回可靠WS/WSS地址和低延迟UDP地址。业务服务前置HTTPS，房间可靠连接前置WSS，UDP端口需单独放行。内部密钥至少32字节；内部控制接口不暴露给手机。当前本机HTTP/WS/UDP只用于开发验证，不代表TLS、公网NAT或跨网部署已完成。

## 验证

UDP 回显计时通过 `RoomHello.timed_datagrams` 协商 v3 reliable/control 头，latest-state 和初始握手保留 v2。当前 Unity 普通对局默认开启，客户端可通过 `timing-off` 的负载参数关闭以做对照；详见[计时报告](../docs/2026-10-13_network-udp-echo-timing-report.md)。固定高 RTT 零丢包的采样问题已验证修复；强丢包场景的操作确认仍应单独测量。

```powershell
& E:/ballofball/server/Verify.ps1
& E:/ballofball/server/Sync-UnityProtocol.ps1
```

验证脚本构建C#服务端/客户端，检查三个玩家独立控制、松手持续、同帧分身吐球、坏指令整批拒绝、2000帧旧入口等价。客户端场景测试检查完整基线、增量、摘要、坏摘要不提交与插值历史。Node测试验证账号、权限、持久化、刷新竞争、10x5席位、取消竞态；另启动真实C#进程，使用JavaScript和共享C#客户端验证连续状态、执行结果、重复动作、观战、重连、慢消费者新基线和HTTP真实开局。

客户端还检查彩豆同代次重新进入AOI、颜色变化刷新及错误代次拒绝后的恢复，执行800球/2850彩豆/600吐球的独立复制场景基准。真实房间50客户端负载使用相同Unity网络源码，启动隔离进程并清理；运行前先构建房间：

```powershell
& E:/ballofball/tools/dotnet/dotnet.exe run --project E:/ballofball/server/load/Ball.RoomLoad.csproj -c Release -- 120 50 E:/ballofball/work/room_load_recheck.json
```

120秒本机验收通过，实际可见球峰值58，尚不覆盖800分身权威房间或手机帧时间。数据与测试范围见[客户端性能报告](../docs/2026-10-12_network-client-performance-report.md)。

弱网输入流控可运行 50 客户端、40 秒有序 TCP 延迟/暂存回归：

```powershell
& E:/ballofball/tools/dotnet/dotnet.exe run --project E:/ballofball/server/load/Ball.RoomLoad.csproj -c Release -- 40 50 E:/ballofball/work/room_weak_stop_50.json weak
```

该测试覆盖上行短时暂存、下行短时暂存、重基线、重连、单次 Stop 恢复和连续分身动作；详情见[弱网输入流控报告](../docs/2026-10-12_network-weak-input-flow-control-report.md)。它不模拟 UDP 丢包/乱序或公网带宽。

高分身压力使用同一负载命令和 `playerStartMass=16000`：50 个席位都会按配置质量出生，40 秒回归峰值可见分身201，报告见[多人高分身压力报告](../docs/2026-10-12_network-high-fragment-load-report.md)。这项压力数据仍是Windows服务端/共享客户端结果，不是Android帧时间。

Android真机可用`mobile`模式占用1个席位，电脑驱动另外49个：

```powershell
& E:/ballofball/tools/dotnet/dotnet.exe build E:/ballofball/server/load/Ball.RoomLoad.csproj -c Release
& E:/ballofball/tools/dotnet/dotnet.exe run --no-build --project E:/ballofball/server/load/Ball.RoomLoad.csproj -c Release -- 55 50 E:/ballofball/work/room_android_profile_recheck.json mobile 1000
```

当前入口使用ADB设备`a402ea77`，需要已安装支持`ballNetworkProfile`的开发APK。自动创建临时房间、票据/端口映射并拉取30秒的帧时间、Pump、渲染、GC、payload字节和截图；采集后返回主页。第五参数为初始质量，单机默认出生规则由`UniformStartMass=false`保持。测量范围和原始证据见[Android帧时间报告](../docs/2026-10-12_network-android-frame-profile-report.md)。

Protobuf定义在`protocol/room.proto`，C#生成依赖版本由csproj固定，Node依赖由package-lock.json固定。`Sync-UnityProtocol.ps1`将协议DLL与Google.Protobuf导入Unity，`Assets/Ball/Network`同时作为独立客户端项目编译。更改协议后须重新生成/同步，不手改生成文件。

## 业务API

除health、register/login/refresh外均使用`Authorization: Bearer accessToken`。消息字段为camelCase。

| 方法 | 路径 | 行为 |
|---|---|---|
| POST | `/v1/auth/register` | username、nickname、password注册 |
| POST | `/v1/auth/login` | username、password；返回账号、access/refresh与过期时刻 |
| POST | `/v1/auth/refresh` | 单次轮换refreshToken，旧access失效 |
| POST | `/v1/auth/logout` | 撤销当前会话 |
| GET | `/v1/me` | 当前账号、房间与匹配状态 |
| POST | `/v1/presence/heartbeat` | 续15秒在线lease |
| GET | `/v1/online?offset=0&limit=25&search=` | 分页在线列表、asOf和版本 |
| GET/POST | `/v1/rooms` | 列表/创建，mode为free或teams |
| GET | `/v1/rooms/:id` | 房间成员/准备/开局状态 |
| POST | `/v1/rooms/:id/join` | team为自由0或团战1..10 |
| POST | `/v1/rooms/:id/ready` | ready与可选team |
| POST | `/v1/rooms/:id/start` | 房主开局、需全员准备、机器人补满 |
| POST | `/v1/rooms/:id/leave` | 撤销控制权并退出成员 |
| POST | `/v1/rooms/:id/ticket` | role=player/watch，30秒一次性票据与房间endpoint |
| GET | `/v1/room-invites` | 当前账号收到和发出的组队邀请，过期邀请会在读取时标记 |
| POST | `/v1/rooms/:id/invites` | 等待中的团战成员邀请已建立好友关系的账号加入指定队伍 |
| POST | `/v1/room-invites/:id/accept` | 原子消费邀请并加入房间队伍，返回邀请与最新房间 |
| POST | `/v1/room-invites/:id/reject` | 拒绝待处理邀请 |
| POST | `/v1/matches` | mode匹配，5秒可机器人补员开局 |
| GET/POST | `/v1/matches/:id`、`/cancel` | 查询/裁决取消终态 |

房间开局为自由40玩家或团战50玩家，未占真人席位为AI。取消先提交则不能分配；Assigning先提交则返回该状态，成功后可按房间退出流程处理。自动匹配为开发可运行策略，不是已逆向恢复的官方匹配规则。

## 实时协议

连接票据endpoint，5秒内发送二进制RoomHello。成功返回SceneBaseline；客户端验证后发送StateCommitted。只有基线提交后真人输入可被执行。WebSocket及未声明`latest_state`的UDP客户端使用连续delta：服务器按40ms tick相对最后已发送状态生成差异，最多保留8条未确认状态，delta序列化字节合计上限1MiB。StateCommitted携带状态ID及canonical hash，匹配保留快照后累计确认该状态之前的链；客户端同一次Pump仅发送最后一个成功校验状态的确认。窗口满时暂停场景发送，释放额度后继续从最后已发送状态生成差异；最旧delta超1秒未提交则新基线，基线超过5秒未提交断开。单次基线独立遵守2MiB总量上限，需确认后才恢复delta窗口。服务端与客户端完整队列仍有限制。窗口数和字节预算为自建设计，不是已恢复的官方常量。

新版Unity UDP握手声明`RoomHello.latest_state=true`。场景delta改走`FlagUnreliable=0x80`的独立序号通道，每条delta相对最后已通过hash确认的快照生成，缺失中间状态时允许提交更新的完整候选；动作、输入结果、基线和控制消息仍用原可靠通道。服务端最多保留64条/1MiB待确认delta，超限退休旧记录；客户端保留64份共享不可变记录的历史视图，支持服务端尚未收到新ACK时仍引用旧base。已确认快照落后权威超过50 tick时重建基线。每条最新消息上限256KiB，分片共用消息序号，缺片不阻塞后续完整消息；重组仅保留有界的最近消息。旧客户端保持原路径。该双通道与窗口策略是自建方案，官方RTT/RTO证据不证明官方也使用本方案。验证结果见[最新状态同步报告](../docs/2026-10-13_network-latest-state-report.md)。

实时连接优先使用票据中的`udpEndpoint`。UDP传输版本为2，Protobuf业务协议版本仍为1。头部包含flags、connectionId、16位sequence、累计ACK、32位ACK位图、payload长度和CRC8；握手payload仍是同一Protobuf `RoomHello`，服务端验证短期票据并绑定远端地址。可靠序号从0开始，只有可靠数据消耗序号；累计ACK表示最后连续收齐的包，位图表示其后32包，`FlagAckValid`区分尚未收到数据的空ACK。双方缓存乱序、按序交付和重传，初始RTO为100ms，按RTT/方差更新并限制30–500ms，到期重试间隔按当前RTO的一半加性增长，窗口限制4096包/4MiB，12次发送后退出。重复握手不重新入场，旧connectionId不进入新会话。UDP握手超时或不可达时，Unity创建新的WebSocket连接回退。该UDP层是自建优化传输，不宣称与官方wire字节兼容。

Unity `RoomConnection` 在 `latest_state` UDP模式下会合并连续到达的场景delta，只保留连续段中最新的显示状态；基线、输入结果、心跳、错误和重同步消息保持原顺序，WebSocket连续delta仍逐条应用。该逻辑只减少客户端追赶过时画面的时间，不跳过权威输入、吞噬、吃豆、分身或吐球结果。运行时 profile 输出 `latestStatesCompacted` 计数，用于区分服务端没有发送和客户端主动丢弃过时显示状态。

单个UDP payload上限1200字节，连同头和CRC最多1221字节。1201至256KiB的完整Envelope通过`FlagFragment`透明分片，片头为大端总字节数和偏移各4字节；完整重组后才交给Protobuf。大增量因此无需仅因超过MTU而重发基线。超过256KiB的基线仍使用应用层`BaselineBegin`/64KiB `BaselineChunk`，再由传输层分片；保持2MiB总量、SHA-256和超时检查。服务端共享UDP socket遇到远端端口关闭产生的ConnectionReset/ConnectionRefused会继续收包，独立peer按自己的重传/活性限制退出。

50人UDP丢包动作与Android局域网采样的结果见[可靠UDP验证报告](../docs/2026-10-13_network-udp-reliability-report.md)。复现入口：

```powershell
& E:/ballofball/tools/dotnet/dotnet.exe build E:/ballofball/server/room/Ball.RoomServer.csproj -c Release
& E:/ballofball/tools/dotnet/dotnet.exe run --project E:/ballofball/server/load/Ball.RoomLoad.csproj -c Release -- 120 50 E:/ballofball/work/room_udp_loss_recheck.json actions 1000 udp-loss
& E:/ballofball/tools/dotnet/dotnet.exe run --project E:/ballofball/server/load/Ball.RoomLoad.csproj -c Release -- 55 50 E:/ballofball/work/room_udp_mobile_recheck.json mobile 1000 udp mobile-host=192.168.110.24
```

`udp-loss`对每个桌面客户端双向注入丢包/重复/20ms延迟；`weak`只用于TCP，两者不能混用。手机UDP需要同一局域网可达的电脑IPv4与UDP端口，按当前电脑地址替换`mobile-host`；ADB TCP reverse不能转发UDP。手机需安装当前开发APK并连接ADB。服务器tick速率从真实房间起止采样计算，排除连接准备期间tick。fixture退出会释放测试房间进程、socket和临时票据文件。

基线小于等于256KiB时直接放入一个envelope；超过后发送`BaselineBegin`（字段21）和多个`BaselineChunk`（字段22）。每块上限64KiB，完整基线总量上限2MiB，`BaselineBegin.payloadSha256`校验原始`SceneBaseline`字节串。客户端必须收齐所有索引、验证总量和SHA-256后才一次性提交，缺块、重复块、越界、摘要错误或5秒内未收齐都会拒绝连接。当前已有277299字节/5块装配检查；真实房间自然生成的大基线仍需高实体场景补测。没有将seed当作跨端生成契约，权威食物状态直接复制。量化单位为1/1024，tick40ms。

输入采用连续uint32 inputSeq，方向int16范围[-32767,32767]，显式Stop/SetDirection/KeepDirection；客户端最多保留6条未确认输入，移动/吐球只保留最新状态，分身使用独立有界action队列。旧基线迟到输入会消耗序号并返回`resync_rejected`，避免恢复后input gap或重复分身；分身独立actionSeq去重，持续吐球由服务器冷却。InputResult=`processed`只说明经过权威处理，质量不足等玩法限制仍可能令分身/吐球无效果，不表示必然生成实体。3秒无活性停止持续输入，15秒关闭连接，玩家断线保留30秒；新会话递增sessionGeneration并替换旧连接。

hash为规范化CanonicalState的SHA256：字段按schema编号编码，proto3零/false/空字符串省略，entities按entityId排序、players按slot排序。不得将protobufjs显式零字段重新编码后直接比较C#省略零值的编码。摘要只检查复制视图，不比较插值画面或私有物理状态。entityId包含类型与slot，lifeGeneration隔离slot复用；隐藏和删除分开。

观战连接独立角色和订阅代次，不能发控制输入。目标切换需新基线提交，旧订阅不再提交。Unity相机支持显式观察owner，名字目录支持网络玩家名单；手机流程已经启用这条路径。

## 继续实施

UDP 可靠控制通道现在提供可协商的 `gap_reports` 能力。它是自建扩展，不是官方线上线格式：接收端在发现乱序缺口时，用有界的 `GAP1` ACK-only 载荷列出缺失序号；发送端只对每个序号提前重传一次，后续丢失回到 RTO。能力必须由双方在握手中声明，旧客户端会忽略该载荷。默认仍关闭，因为 50 客户端强丢包对照中它把输入确认 P95 从 450.42ms 降到 423.21ms，但重传从 49,802 增到 51,737；它适合在实测高延迟/丢包配置中显式启用。

Unity登录/大厅、房间/匹配/在线、联机对局和观战已接入，自动重连、Android IL2CPP、基线分块、UDP回环与首轮真机应用验证通过。接下来专项验证后台恢复、独立多设备、高分身/持续吐球、UDP丢包乱序及弱网。生产持久房间/业务重启恢复、50客户端长跑、真实公网NAT、可配置限速和TLS仍需落实，不能把当前短时本机测试当作整体目标完成。
