# 官方联机协议与同步架构逆向分析报告

日期：2026-10-12  
目标版本：官方 APK `83001137` 及其 arm64 原生库  
分析对象：`official_bob_base.apk`、有效托管程序集内存提取、`libqcore.so`、`libscene.so` 等

阶段说明：E-001～E-031形成时尚未实现服务器，文中对应记录属于历史分析阶段。当前自建后端、共享网络客户端、Android开发APK和首轮真机UI/HTTP/WebSocket烟测已运行验证，公网弱网、高负载和生产部署仍未完成，见[实现进度](2026-10-12_network-implementation-progress.md)。E-035补充官方场景分发与模式门控的静态证据，E-036记录自建大基线分块，E-037记录自建增量超限回退，E-038记录自建每tick共享世界快照，E-039记录Unity插值与Android构建，E-040补充官方libscene可靠传输回放；官方证据与自建证据保持分开。

## 1. 结论摘要

官方客户端的联机部分不是单一连接，而是两个层级：

1. 网关/RPC 层负责登录、房间管理、业务请求、回调和 push。
2. 房间实时层由 `UnityNetwork.RoomSocket` 管理，优先使用 UDP，失败后切换 TCP；移动、吐球、分身、复活以及场景同步均在这个层级出现。

房间实时层又分成三条数据路径：

- 普通 TCP：带长度和压缩标志的帧，支持粘包/半包和请求 ID。
- 普通 UDP：native 输出缓冲区前 2 字节是小端消息号，后面交给统一消息解析器。
- 场景优化 UDP：使用独立 native 缓冲区和 `NewSceneParse2`，将场景移动/操作压缩成专用字节流。

主玩法原生同步路径接收连续场景帧，每帧先执行内部场景消息，再执行紧凑玩家操作，最后推进 `FixedScene::Scene`。客户端据可见对象和变化标记生成供 Unity 使用的增量输出。因此官方新同步路径包含客户端本地模拟，不能概括为“服务器只发坐标、客户端只展示”。托管层另外保留普通场景、预测、缓存和增删球平滑路径。

主玩法 `libscene.so` 已确认输入消息号 `100`、方向不同的传输头、可靠队列、缺失序号确认、动态重传超时、乱序缓存、分片重组和 Zstandard 接收路径。离线 ARM64 指令回放进一步验证了操作解码、同步帧 protobuf 编码、帧连续性、原生增量输出和输出背压。完整外层 wire 与初始化对应关系、登录鉴权、服务端帧生成节奏和重传最终失败条件仍需补证。自建后端及共享客户端已进入实现验证，Android首轮真机烟测通过；这仍不构成官方wire兼容。

新增输入验证确认普通操作索引在1～254之间回绕，复活返回0；托管代码用场景返回索引做时间统计，但不会删除已经匹配的时间戳，因此不能单靠它证明服务器已执行到哪个输入。另有独立`VPlayer`模拟器及只更新移动的预测回调；接口、字段和分发条件已经恢复，主玩法运行时启用条件仍未证明。

重连分析进一步确认：超时重试与失败回调重试的标志写入顺序不同，不能概括为每次重试都重新等待3秒。UDP释放包含原生线程通知/等待、传输可靠队列、场景对象和消息队列的释放；托管输入统计在新建连接时重置。新场景frame0可接受任意首帧号，这只证明连续性基线，不证明旧会话隔离或服务端恢复鉴权。详见4.4～4.6及E-014。

双网络分析确认首次发送只走当前活跃socket，可靠包到期后才按双网络开关遍历全部socket重传。活跃链路选择有1500ms绑定后冷却、延迟/丢包阈值，关闭双网络会复位到第一socket；不能把“偏好已开启”“两句柄可用”“当前链路”合成一个状态。网关版本门选择原生TCP，房间fallback仍new托管TCP。详见4.8、6.14及E-016；原生TCP连接、解析和退出的选定指令路径见E-018，OS实际路由和真实线程调度未验证。

E-033补齐展示积压中的实体生命周期：分身出生保留`preid`，连续吐球保留多次出生，同一ID可以在一次本地输出中同时出现在`adds/removes`。原始托管消费者先处理待新增，再处理移动、吃球、删除和质量；删除可直接取消尚未创建的球。10组原指令回放通过，详见8.24；此结果不扩展为官方服务器广播策略或自然合球冷却证明。

E-034进一步确认选定托管消费者中的消息归还位置：移动/质量记录在正常处理末尾归还，场景归还受`IsFrameSync`控制，吞噬动画分支提前返回。完整十五个方法和六组静态控制流检查见8.25；完整池生命周期和手机GC仍未测量。

## 2. 证据与可信度

### 2.1 主要证据

| 证据 | 位置 | 用途 |
|---|---|---|
| 托管网络 IL | `work/network_unitynetwork_il.txt` | 连接状态机、TCP/UDP 解析、帧处理、场景解析 |
| 托管消息 IL | `work/network_usercmd_il.txt` | 消息字段、protobuf-like 编码、消息类型 |
| 核心业务 IL | `work/network_core_il.txt` | 场景分发、预测、心跳、房间 opcode 调用 |
| 团战/AI 报告 | `work/team_ai_reverse_report.md` | 团战容量和客户端 AI 证据边界 |
| 原生库 | `_official_extract_20261011_1`、`official_assets_20261011` | 场景/移动/吞噬导出符号和 native 入口 |

### 2.2 状态标记

- **已确认**：由托管 IL 的控制流、字段读写或直接导出符号支持。
- **有边界推断**：由多个已确认行为推导出的设计意图，不能当作字节级协议事实。
- **未知**：当前证据不足，搭建服务器时必须通过抓包、native 动态观测或客户端回放补齐。

### 2.3 Scope 摘要

本报告的范围、授权依据、样本路径、离线网络边界和排除项记录在 [scope.md](/E:/ballofball/work/network_protocol_case/scope.md)。分析只针对用户提供的官方 APK、其本地解包结果、有效托管程序集和对应 native 库；没有连接第三方生产服务。

### 2.4 Evidence 记录

| E-id | source_ref | content_hash | repro_command | 观察内容 |
|---|---|---|---|---|
| E-001 | `work/network_unitynetwork_il.txt` | `CC1001397EA17B510A0AF95616A8356E3B7E70DA99DA08F76CBC7EC27005328F` | `Get-Content E:\ballofball\work\network_unitynetwork_il.txt` | RoomSocket、TCP/UDP、帧解析、压缩、场景解析、UDP 操作合并 |
| E-002 | `work/network_usercmd_il.txt` | `A08C1971CCC50B2D61480FFE317FB375A41C4EE0268307D8B60DB6E407A9ADDA` | `Get-Content E:\ballofball\work\network_usercmd_il.txt` | usercmd 消息字段和 protobuf-like 序列化 |
| E-003 | `work/network_core_il.txt` | `3618A5790010E153083E3C64CC496E636F352F3208BB244E02A7AF70BF29DF31` | `Get-Content E:\ballofball\work\network_core_il.txt` | GameCoreCenter 场景分发、预测、心跳和房间发送调用 |
| E-004 | `work/team_ai_reverse_report.md` | `B5A01767D41A48F15BE4E906E06CA566325C4BC38E92592B8B9FB87B251FDBC6` | `Get-Content E:\ballofball\work\team_ai_reverse_report.md` | 团战容量与客户端 AI 证据边界 |
| E-005 | `official_bob_base.apk` | `74A9E34FFF88F6D8D3068BB4C2F886739383120D7B221D285BD2B216A5E09E14` | `Get-FileHash -Algorithm SHA256 E:\ballofball\official_bob_base.apk` | 逆向目标 APK 身份 |

新增证据 E-006（Zstandard）、E-007（qcore 本地队列边界）与 E-008（托管字节序和优化输出布局）见 case 的 evidence 目录。E-006/007 可用 `python work/network_native_evidence.py --out work/network_native_evidence.json` 重现；源文件 SHA256 记录在输出 `sources` 中，E-008 的源哈希同 E-001。

E-009 为主玩法 `libscene.so` 传输证据：原始 ELF、保存的 runtime/IL2CPP dump、恢复副本、66 个原生函数的反编译/汇编及离线指令回放均已归档。清单 `work/network_protocol_case/evidence/artifacts/network_scene_manifest.json` 的 SHA256 为 `af55f0e7ae5d3222039ddc96d95c4ed1ce1d5e26014328ad468c810db6d7748e`，其中逐项记录 23 个文件的哈希。该库有 `libc/libdl/libz` 等依赖，但静态网络导入较稀疏；动态导入、内部 GOT 解析和 socket 发送函数汇编均保存在 `network_scene_evidence.json`。不能据导入表稀疏认定没有网络逻辑。

E-010/E-011/E-012 单独归档同步链、注册表、初始化和握手分析，清单 `work/network_protocol_case/evidence/artifacts/network_sync_manifest.json` 的 SHA256 为 `5d5700e305591abd948d4582fe53e6405a72f926c85212bd6e5a67a8efaf2580`，含23个文件。初始251函数导出含字符串 `None` 和错误原型，不能视为全部成功反编译；25个同步重点函数、15个初始化/步长函数和12个握手/生命周期函数在重建flow/修正签名后补齐。部分大型函数仍有局部变量恢复警告，结论以原始汇编和离线指令回放为准。各回放JSON逐项列出桩边界；没有把场景mutator、关闭回调或socket桩当作完整物理/真实联机验证。

E-013单独归档输入索引、统计和模拟器证据，清单`work/network_protocol_case/evidence/artifacts/network_input_manifest.json`的SHA256为`b3ff56de517fbd83584be02f9de56f443d4d66e81a599bfe542d645a08674d75`，含10个文件。导出21个托管方法、24个直接引用窗口和11个原生函数。验证包括600次原生输入发送、1次复活、7组模拟器分支、3组含球体的原生schema往返，以及16组保留原始IL的本地CLR统计检查。所有桩和时间替换写在回放输出中。

E-014归档重连与释放证据，清单`work/network_protocol_case/evidence/artifacts/network_reconnect_manifest.json`的SHA256为`fd9706fa24ff19f8c881fa9d2b08c2aac09a9d1dcaa4ceba52e4668a9cb40da6`，含10个文件。导出35个托管完整方法、52个直接引用窗口、8个原生重点函数及其汇编。12组托管验证采用原始IL指令解释器，区别于E-013的CLR移植；14组原生验证执行ARM64关闭、析构及帧门控指令。原生OS、线程、分配器和下层析构为记录桩，没有证明真实并发或服务器恢复。

E-015归档业务重连和TCP生命周期证据，清单`work/network_protocol_case/evidence/artifacts/network_resume_tcp_manifest.json`的SHA256为`d215e0116557031bf2eee3d079141c661d551150d3b2161d2c7c6a3b7946b819`，含5个文件。导出60个完整方法及84个直接引用窗口，执行25组原始IL解释回放。线程/socket/事件、Unity调度和业务外部调用使用明确记录的桩；未验证实际等待线程唤醒、并发和服务器恢复。

E-016归档路由和双网络证据，清单`work/network_protocol_case/evidence/artifacts/network_routes_manifest.json`的SHA256为`b4c3185207d5e35739ced2b65417432a7f90d764b55ce8a7e8ad5c2c8e69b8a5`，含12个文件和七项既有依赖身份。导出43个托管方法、六项类型/枚举、33个直接引用窗口及17个原生函数。29组托管IL解释回放和原始ARM64双socket发送/重传/TTL/绑定/链路选择回放全部PASS。原生网络绑定外部符号未定名，系统路由、真实并发及服务端行为仍未知。

E-017归档原生 TCP 证据，清单 `work/network_protocol_case/evidence/artifacts/network_tcp_native_manifest.json` 的 SHA256 为 `e24dcc0f38c9ad9e7c575acbc416c7460549a9a80a656fa334e85b20cf885fbf`，含10个文件和五项依赖身份。20个初始 TCP/task/socket/SceneMgr 函数、4个缓冲/构造/回调函数及19个跳板完成符号校验；原始 ARM64 回放覆盖56组缓冲、发送、接收、状态和生命周期分支。接收上限严格为1 MiB，缓冲是线性整理/扩容，client传给task的flags固定为0。短写保留剩余数据，但下一次发送前会进入队列条件等待；真实调度、DNS、解压回调和服务端行为仍未验证。

E-018补充原生TCP连接、解压回调和退出验证，清单 `work/network_protocol_case/evidence/artifacts/network_tcp_connect_parse_manifest.json` 的 SHA256 为 `90d57198fc594b5fb64ae4bd263fe7a14c67b24fe80e6056e85b9a0f88ff8b7a`，含6个文件和8项依赖身份。16个完整函数、40个跳板、TCP虚表和4个ZSTD内存回调槽完成捕获；60组回放覆盖Connect轮转/门、msgParse、Terminate、解压包装、原生ZSTD raw/RLE和完整opcode恢复管线。zlib外部ABI使用本机1.3.1 DLL，线程/系统/地址provider为明确桩；没有声称恢复真实网络、全部ZSTD块或managed回调绑定。

E-019归档原生UDP优先和TCP fallback管理器，清单 `work/network_protocol_case/evidence/artifacts/network_fallback_manifest.json` 的 SHA256 为 `fe5ea90a8ea1422eaecc1bc03ff964d4bd6aa736aac0f7bc6ac5cf0f0c332149`，含7个文件和9项依赖身份。9个函数、24个跳板和两套虚表完成捕获；33组原始指令回放覆盖14个UDP Status门、14个CheckConnect场景和5个入口。请求的休眠参数、状态分支和TCP次基类指针实际执行；constructor/function-object move、connect、退出析构、线程构造和系统nanosleep使用明确桩。

E-020补齐非空场景恢复，清单 `work/network_protocol_case/evidence/artifacts/network_scene_populated_manifest.json` 的 SHA256 为 `8f0ac6bc5fc14cb8abe48b5999935fc5f88bd7899a8e2b619813044c090faa20`，含8个文件和11项依赖身份。捕获114个函数、86个跳板、26个数据指针槽及相关虚表；27组原始ARM64回放覆盖16组schema、8组场景及3组种子生成。仅外部内存ABI使用桩，实际执行的hook均在明确白名单内；未将容器、对象构造或随机生成替换成手写逻辑。见8.12。

E-021补齐非空基线后的连续帧、登录替换、完整析构及食物移除，清单 `work/network_protocol_case/evidence/artifacts/network_baseline_flow_manifest.json` 的 SHA256 为 `4eaff3acf9b011c5e188b1c973b4ff39761055353dfb4acffce311e2b067ada1`，含8个文件、13项既有依赖和1项Cecil工具身份。捕获281个函数、247个跳板及56个数据槽，无反编译异常；28组回放实际执行原始场景指令。队列/线程创建仍是记录边界，没有真实消费者。E-020的工作源与归档身份保持不变。见8.13。

E-022补齐非空玩家属性和轮盘配置更新，清单 `work/network_protocol_case/evidence/artifacts/network_attrs_manifest.json` 的 SHA256 为 `803ecd0b89c7f400098f48cdece97520bba0e6fdb9b2f1c4fa9218e5b638fb00`，含8个文件、11项依赖和1项Cecil工具身份。捕获225个函数、111个跳板及14个数据槽，5组原始ARM64回放全部通过；没有把属性更新或unordered_map行为替换为手写模拟。见8.14。

E-023提取已固化E-021/E-022中的29项函数记录及3个Cecil类型，并执行15组带断言的原始ARM64分数/删除回放。清单 `work/network_protocol_case/evidence/artifacts/network_scores_manifest.json` 的 SHA256 为 `543e0828bf594a657b9ef64854a8401966c6e9a8739705be5107491c28fce5ab`，含6个文件和17项依赖；未重新捕获IDA或修改旧归档。证明Score为ZigZag32累加增量、玩家删除受DangerRect门控并延迟回收、刺删除路径独立。见8.15。哈希审查同时修正E-022文档中过期的清单引用，14个E-022/E-023归档文件和28项依赖逐项一致。

E-024提取22项原生函数及41条原始格式化包装指令，10组原始回放验证全状态快照和opcode108的原生MD5。清单 `work/network_protocol_case/evidence/artifacts/network_checksum_manifest.json` 的 SHA256 为 `4c11d6666dc9fecbd04a757bc927aa53d10dc74393a0eba6b2ecbfa1440a9f88`，含5个文件和17项依赖。MD5没有被桩替换；只有外部libc变参格式化ABI使用适配器。见8.16。

E-025补齐`UpdateSyncMsg`到`RetCheckSyncData`本地发送边界。清单 `work/network_protocol_case/evidence/artifacts/network_checksum_send_manifest.json` 的 SHA256 为 `b67e7a64388bc4a1bd3cf18e3efa319dbcfc80f41d628d6ed42db28580120a2c`，含7个文件、19项依赖和1项Cecil工具身份；6组原始回放通过。验证非零校验帧以opcode108/reliable=1提交，发送后清pending frame，不读取回调返回；没有把这说成网络投递成功。见8.17。

### 2.5 Findings 记录

| F-id | severity | category | evidence_ids | confidence | location | status |
|---|---|---|---|---|---|---|
| F-001 | n/a_re | reverse_algo | [E-001] | high | `UnityNetwork.RoomSocket.Connect/ReConnect` | validated |
| F-002 | n/a_re | reverse_algo | [E-001] | high | `MessageParse.Write/Read`, `NetTCPClient.recvNetData` | validated |
| F-003 | n/a_re | reverse_algo | [E-001, E-002] | high | `NetUdpClient.updateRecvMsg/updateRecvMsgFrame` | validated |
| F-004 | n/a_re | reverse_algo | [E-001, E-003] | high | `GameCoreCenter.UpdateScene/UpdatePredict`, `MessageParse.NewSceneParse*` | validated |
| F-005 | n/a_re | design | [E-001, E-003, E-008, E-009, E-010] | medium | optimized outer wire/server generation | candidate; native output and execution recovered, server correlation remains open |
| F-006 | n/a_re | reverse_algo | [E-003, E-004] | medium | `NetworkUpdater` AI/room paths | candidate; client-side decision tree not recovered |
| F-007 | n/a_re | reverse_algo | [E-006] | high | qcore `decompress`, `Decompress` | validated; flag 2 uses Zstandard |
| F-008 | n/a_re | reverse_algo | [E-007] | high | qcore `SendSceneCmd`, `SceneMgr::RecvSceneMsg/RecvEventMsg` | validated; local queue boundary |
| F-009 | n/a_re | reverse_algo | [E-008] | high | `NewSceneParse2`, `ReadNPositonInt16`, `updateRecvMsg` | validated; native-output buffer semantics |
| F-010 | n/a_re | reverse_algo | [E-001, E-009] | high | main `scene` binding, `UdpSendOpt`, `ReqSceneSync` | validated; opcode 100 carries reliable batched input |
| F-011 | n/a_re | reverse_algo | [E-009] | high | `AsyncSend/udpParse/HandleAckMsg/Update/updaterto` | validated; directional transport, gap ACK, adaptive RTO, ordering and fragmentation |
| F-012 | n/a_re | reverse_algo | [E-009] | high | `udpParse/msgParse`, `Zstd::Decompress` | validated; receive compression flag 0x80 |
| F-013 | n/a_re | reverse_algo | [E-010] | high | `ExecSyncMsg/UpdateSyncMsg/GetSceneMsg/MsgSceneToStruct` | validated; sequential native execution and pending grouped output |
| F-014 | n/a_re | reverse_algo | [E-003, E-010] | high | main opcode16 heartbeat | validated; UTF-8 Seq/Args and metrics-only callback |
| F-015 | n/a_re | reverse_algo | [E-001, E-010] | high | `Scene::Update`, login `NewSync` | validated; frame*40ms and login field42 switch |
| F-016 | n/a_re | reverse_algo | [E-010, E-011] | high | `SceneMgr::msgParse`, `Scene::Init/ReInit` | validated; login replacement and in-scene initialization are distinct |
| F-017 | n/a_re | reverse_algo | [E-009, E-012] | high | `JeUdpClient` handshake and timers | validated; packet fields, attempt/silence gates and retry wait |
| F-018 | n/a_re | reverse_algo | [E-013, E-010] | high | `UdpSendOpt/CalculationOptJank` | validated; 1..254 operation indices and non-consuming timestamp statistics |
| F-019 | n/a_re | reverse_algo | [E-013, E-003] | high | `ReqSimulator/VPlayer/UpdatePredict` | validated interface and schema; main-game activation is unproven |
| F-020 | n/a_re | reverse_algo | [E-014, E-001] | high | `RoomSocket.Update/ReConnect/UdpCheckConnect` | validated; timeout retry flag is overwritten by caller |
| F-021 | n/a_re | reverse_algo | [E-014] | high | `NetUdpClient.Free/.ctor`, native close/destructors | validated selected teardown order; live concurrency unproven |
| F-022 | n/a_re | reverse_algo | [E-014, E-011] | high | `ExecSyncMsg` frame0 and continuity gates | validated; session isolation is not established by frame alone |
| F-023 | n/a_re | reverse_algo | [E-015, E-014] | high | business reconnect coroutine / MsgLogin | validated; transport success and LoginOk are distinct |
| F-024 | n/a_re | reverse_algo | [E-015, E-001] | high | TCP pool / callbacks / reset | validated selected branches; runtime concurrency remains open |
| F-025 | n/a_re | reverse_algo | [E-015] | high | TCP sendData | validated; Socket.Send return count is discarded |
| F-026 | n/a_re | reverse_algo | [E-016, E-009] | high | AsyncSend/Update dual routes | validated; active-only initial send versus reliable retransmit fan-out |
| F-027 | n/a_re | reverse_algo | [E-016] | high | JNI handles/Update/TTL | validated native control and switch thresholds; OS routing unproven |
| F-028 | n/a_re | reverse_algo | [E-016, E-015] | high | gateway/room/dual managed routes | validated version, preference, catch and reporting gates |
| F-029 | n/a_re | reverse_algo | [E-017] | high | native TCP AsyncSend/RecvLoop/wrreserve | validated LE24 framing, linear reserve, literal flags0 and strict 1 MiB receive cap |
| F-030 | n/a_re | reverse_algo | [E-017, E-015] | high | native SendLoop/socket wrappers | validated pending short-write bytes and queue wait boundary; real scheduling remains open |
| F-031 | n/a_re | reverse_algo | [E-017] | high | native TCP Status/Close/Start | validated selected gates; Connect/Terminate extended by E-018, real lifecycle remains open |
| F-032 | n/a_re | reverse_algo | [E-018, E-017] | high | native TCP Connect/rotation globals | validated old-index rotation, consumed failure gate and Start-rejection socket ownership; DNS/connect remain stubbed |
| F-033 | n/a_re | reverse_algo | [E-018, E-017] | high | native msgParse/vector insertion | validated codec dispatch, opcode restoration, indirect callback arguments and selected malformed lengths; managed wiring open |
| F-034 | n/a_re | reverse_algo | [E-018, E-017] | high | ZLib/Zstd wrappers/Task Terminate | validated wrapper gates and ordered joins/deletion; native ZSTD raw/RLE, external zlib/join boundaries only |
| F-035 | n/a_re | reverse_algo | [E-019, E-018, E-016] | high | SceneMgr CheckConnect/UdpConnect/UDP Status | validated UDP-first status polling, max101 requested sleeps and cancel branches; real timing unproven |
| F-036 | n/a_re | reverse_algo | [E-019] | high | manager TCP secondary base/failure cleanup | validated +224 object pointer, success ready write and failed-pointer cleanup; full readiness ownership remains open |
| F-037 | n/a_re | reverse_algo | [E-020, E-011] | high | Scene Init/ReInit/schema | validated populated owner-linked reconstruction and seeded generation; nonempty Attrs/Props and caller lifecycle remain open |
| F-038 | n/a_re | reverse_algo | [E-020, E-014] | high | direct ReInit duplicate/empty handling | validated retention and duplicate-player pool ownership; no production leak claim |
| F-039 | n/a_re | reverse_algo | [E-021, E-010, E-020] | high | ExecSyncMsg / original Update | validated outer-frame authority at client boundary and legal-prefix commit; server generation open |
| F-040 | n/a_re | reverse_algo | [E-021, E-020, E-014] | high | Final / SceneD2 / login caller | validated backing/frame/counter retention versus complete tracked native allocation release |
| F-041 | n/a_re | reverse_algo | [E-021, E-011, E-015] | high | native login parser / msgParse | validated NewSync replacement independent of ok; queue/thread scheduling stubbed |
| F-042 | n/a_re | reverse_algo | [E-021, E-020] | high | EatByPlayer / RemoveFood / canEat | validated food removal without fixture score award and selected raw Q20 gates |
| F-043 | n/a_re | reverse_algo | [E-022] | high | SetPlayerAttrs / Player::UpdateAttrs / SetAttrs | validated signed attribute scaling, recognized-key updates, duplicate-key field/tree divergence and unknown-player skip |
| F-044 | n/a_re | reverse_algo | [E-022] | high | SetWheelProps / GetWheelProps | validated cfg/property first-value-wins insertion, zero/missing lookup and later-update behavior |
| F-045 | n/a_re | reverse_algo | [E-023] | high | RetSetBallScores / SetBallScores | validated ZigZag32 additive delta, exact1048 scaling, repeated application and player grass overwrite |
| F-046 | n/a_re | reverse_algo | [E-023] | high | SetBallScores / removeBall / Feed2 / Update | validated danger-gated player deletion, native loss/last-ball feeds, deferred player reclamation and separate wheel removal |
| F-047 | n/a_re | reverse_algo | [E-024, E-022] | high | GetInitData / RetInitSyncData | validated full entity/config serialization, strict capacity gate, exact position sensitivity and auxiliary attrs export |
| F-048 | n/a_re | reverse_algo | [E-024, E-021] | high | ExecSyncMsg opcode108 / native MD5 | validated pre-Update hash/frame recording, lowercase digest and old-value retention after capacity failure |
| F-049 | n/a_re | reverse_algo | [E-025, E-024, E-010] | high | UpdateSyncMsg / RetCheckSyncData | validated nonzero pending frame reliable opcode108 submission, frame0 gate and latest-batch collapse |
| F-050 | n/a_re | reverse_algo | [E-025, E-024] | high | UpdateSyncMsg post-send state | validated pending clear without callback return check, retained-old checksum after capacity failure and frame-gap close |
| F-063 | n/a_re | reverse_algo | [E-029, E-010] | high | SyncMsgLoop / msgParse | validated original queue consumption, string cleanup, stop/ready gates and ring wrap |
| F-064 | n/a_re | reverse_algo | [E-029] | high | PushMsg / ChkTmpBufList | validated overflow retention and promotion by next producer; total queue not limited to512 |
| F-065 | n/a_re | reverse_algo | [E-029, E-028, E-010] | high | UpdateSyncMsg / GetSceneMsg / UdpRecvSceneMsg | validated native target view copy/ratio, output backpressure, stopped receive and active drain/resume |
| F-066 | n/a_re | reverse_algo | [E-030, E-025, E-024] | high | ExecSyncMsg108 / ReqCheckSyncData / msgParse | validated payload-independent checksum trigger, empty request schema and distinct outer routing |
| F-067 | n/a_re | reverse_algo | [E-030, E-021] | high | ExecSyncMsg / SetData / UpdateSyncMsg | validated selected malformed schema gates, configuration surviving failed baseline and gap-before-ReInit |
| F-068 | n/a_re | reverse_algo | [E-030, E-004, E-025] | high | managed module reference census | validated bounded absence of direct external checksum references and direct registrations |

### 2.6 Path 记录

#### P-001

- `title`: 房间实时消息调用/解析路径
- `path_type`: `callflow`
- `start`: `NetworkUpdater` 或游戏输入操作
- `goal`: `GameCoreCenter` 场景状态更新
- `steps`:
  1. `RoomSocket.Send` 根据 `_useUdp` 选择 UDP 直发或 TCP `NetPool` — evidence: E-001 — finding: F-001
  2. TCP 经长度帧/压缩解析，UDP 经 `m_Buf` 或 `m_SBuf` 进入 `MessageParse` — evidence: E-001 — finding: F-002, F-003
  3. `NewSceneParse`/`NewSceneParse2` 生成 `MsgScene` — evidence: E-001, E-002 — finding: F-004
  4. `OnMsgScene`、`OnMsgGameScene` 或 `OnMsgPredictScene` 调用 `GameCoreCenter` — evidence: E-003 — finding: F-004
- `residual_risks`: native同步执行和输出见E-010/P-006；优化外层wire/初始化对应关系、服务端frame生成、鉴权和重传最终失败条件仍需补证。

#### P-004 / P-005

- `P-004`, `path_type=callflow`: `UserOpt -> UdpSendOpt -> ReqSceneSync -> opcode 100 -> reliable AsyncSend -> ACK/gap list -> Update resend`，证据 E-001/E-009，结论 F-010/F-011。
- `P-005`, `path_type=callflow`: `datagram -> type/flags/checksum -> order/cache -> fragment reassembly -> Zstd -> native callback`，证据E-009/E-008，结论F-011/F-012。
- `P-006`, `path_type=callflow`: `RetSceneSync -> sequential frame execution -> native simulation -> visible dirty output -> MsgSceneToStruct -> UdpRecvSceneMsg -> NewSceneParse2`，证据E-010，结论F-013。
- `P-007`, `path_type=callflow`: 主房间opcode16心跳发送、注册和接收指标，证据E-001/E-003/E-010，结论F-014。
- `P-010`, `path_type=callflow`: 操作索引生成、场景返回index和托管时间统计，证据E-013/E-010，结论F-018。
- `P-011`, `path_type=callflow`: 模拟器请求、移动预测输出和托管展示，证据E-013/E-003，结论F-019；未证明上层运行时启用。
- `P-012`, `path_type=callflow`: 重连入口、托管Free、native线程/队列/场景释放、新连接和场景基线，证据E-014/E-011，结论F-020～F-022；由离线片段组成，未验证真实端到端重连。
- `P-013`, `path_type=callflow`: 业务重连协程、连接结果、可靠opcode1重新登录、延时LoginOk检查和剩余次数重试，证据E-015/E-014/E-011，结论F-023～F-025；Unity调度、实际线程和服务端恢复仍未验证。
- `P-014`, `path_type=callflow`: 双网络偏好/版本门、原生句柄和mask、首次发送/可靠重传、链路选择及TTL报告，证据E-016/E-009/E-015，结论F-026～F-028；由离线片段组成，系统路由和外部包装映射仍未证明。
- 完整结构化字段和步骤见 case 的 `report/case-handoff.md`。
- `P-015`, `path_type=callflow`: 原生TCP opcode封装、线性队列、局部发送缓冲、短写等待、拆包/粘包和虚回调边界，证据E-017/E-016/E-015，结论F-029～F-031；E-017停在虚msgParse入口，后续选定解压路径见P-016。
- `P-016`, `path_type=callflow`: 候选连接轮转、flags解压/普通分发、opcode恢复、局部指针引用回调与关闭/join/socket释放，证据E-018/E-017/E-016，结论F-032～F-034；真实DNS、线程调度和managed绑定仍待证实。
- `P-017`, `path_type=callflow`: 原生manager入口、UDP状态轮询、50ms休眠/取消检查、TCP次基类连接和失败清理，证据E-019/E-018/E-016，结论F-035/F-036；没有替代房间托管fallback或真实系统连接验证。
- `P-020`, `path_type=callflow`: `RetSetPlayerAttrs -> Scene::SetPlayerAttrs -> Player::UpdateAttrs/SetAttrs`及`WheelCfgProp -> SetWheelProps -> GetWheelProps`，证据E-022，结论F-043/F-044；仅证明客户端原生应用语义，服务端授权、发送时序和真实worker消费仍未知。
- `P-021`, `path_type=callflow`: `opcode107 -> RetSetBallScores -> SetBallScores -> Feed2/removeBall -> Update`及独立刺删除路径，证据E-023/E-021/E-022，结论F-045/F-046；直接应用回放证明客户端增量/回收顺序，未证明服务端事件生成。
- `P-022`, `path_type=callflow`: `opcode108 -> GetInitData -> RetInitSyncData::MarshalTo -> native MD5 -> local hash/frame -> Update`，证据E-024/E-021/E-022，结论F-047/F-048；未恢复服务端比较或不一致恢复协议。
- `P-023`, `path_type=callflow`: `opcode108 -> GetInitData/MD5 -> RetCheckSyncData -> UpdateSyncMsg -> reliable opcode108`，证据E-025/E-024/E-010，结论F-049/F-050；回放止于本地transport vtable，ACK/服务端比较未恢复。
- `P-027`, `path_type=callflow`: `msgParse -> PushMsg -> SyncMsgLoop -> UpdateSyncMsg -> target view -> GetSceneMsg -> UdpRecvSceneMsg`，证据E-029/E-028/E-010，结论F-063～F-065；原始指令回放，系统等待和并发是适配边界，服务端观战基线未知。
- `P-028`, `path_type=callflow`: `inner108/106/101 -> original parse/apply/hash -> frame Update or negative result -> manager close boundary`，证据E-030/E-025/E-024/E-021，结论F-066～F-068；已验证客户端局部状态，未恢复服务端hash不一致响应。

### 2.7 Timeline 摘要

完整时间线见 [timeline.md](/E:/ballofball/work/network_protocol_case/timeline.md)。关键节点是：2026-10-11 完成 APK/程序集准备；2026-10-12 完成托管网络 IL 提取与核对；2026-10-12 形成协议报告并保留 native 未知项。

## 3. 总体网络架构

### 3.1 网关/RPC 层

托管层存在 `UnityNetwork.RpcClient`，其职责包括：

- `RpcInit(ip, port, key, version)` 初始化网关地址和版本信息。
- `RpcCall` 生成请求 ID、保存回调并发送请求。
- `RpcResult` 按请求 ID 匹配回调。
- push 消息与请求响应分开处理。
- 维护 RPC 状态、连接时间和重连相关状态。

RPC 的消息号、模块号和房间实时 opcode 不是同一命名空间。业务 HTTP/RPC 的 `module/cmd` 不能直接当作 `RoomSocket.Send` 的实时消息号。

### 3.2 房间实时层

`UnityNetwork.RoomSocket` 保存当前地址、连接类型、消息解析器、UDP/TCP 连接对象、重连次数和心跳时间。场景消息注册入口包括：

- `RegNewSceneMsg`：普通/新场景消息回调。
- `RegPredictSceneMsg`：预测场景消息回调。
- `SetNewSync`：受 `PlayerHandle.OpenNewSync` 开关控制的新同步路径。

房间层的逻辑可以抽象为：

```text
                 +-------------------+
                 |  RpcClient 网关层  |
                 | 登录/房间/业务请求 |
                 +---------+---------+
                           |
                    房间地址/密钥/版本
                           v
                 +-------------------+
                 |  RoomSocket       |
                 | 连接、重连、心跳   |
                 +----+----------+---+
                      |          |
              UDP 优先|          |TCP fallback
                      v          v
             +-------------+  +-------------+
             | 普通 UDP    |  | TCP 帧流    |
             | 操作/消息   |  | RPC式帧解析 |
             +------+------+  +------+------+ 
                    |                |
                    +-------+--------+
                            v
                 +---------------------+
                 | MessageParse        |
                 | MsgScene/事件/操作  |
                 +----------+----------+
                            v
                 +---------------------+
                 | GameCoreCenter      |
                 | 普通/新同步/预测    |
                 +---------------------+
```

## 4. 连接选择与重连

### 4.1 UDP/TCP 选择

`RoomSocket.Connect(address, address2, callback, isUdp, RoomConnectType)` 的已确认逻辑：

1. 停止旧的 ping 对象，保存地址、回调和房间连接类型，并将 `reconnectCount` 清零。
2. 当地址按 `/` 切分只有一段、再按 `:` 切分超过两段时，会关闭 `_OpenUdp`。这是原始分支条件，不能误写成普通`host:port`也会关闭UDP。
3. `HTimeTool.isLibFreeType` 为真时强制走 UDP。
4. 否则只有 `isUdp && _OpenUdp` 同时满足时才调用 `UdpConnect`，其余情况调用 `TcpConnect`。

### 4.2 UDP 连接与 fallback

`UdpConnect`：

- 设置 `_useUdp=true`、`_udpConnecting=true`。
- 将连接超时设置为当前时间后约 3 秒。
- 创建 `NetUdpClient`，注入同一个 `MessageParse`。
- 通过 native `ExternDllManager.UdpConnect` 建立 socket。

超时或失败进入 `ReConnect`：

- UDP 当前连接且 `reconnectCount < 1` 时先再次尝试 UDP。
- 后续重连切换到 TCP。
- 每次重连增加 `reconnectCount`。
- UDP 链路失败会上报 `GameReportTool.SendUDPLinkFail()`。

这是连接选择规则；主玩法紧凑输入的native可靠发送另有E-009验证，不能仅用连接选择推导可靠性。

### 4.3 RoomSocket.Update

`RoomSocket.Update` 负责：

- UDP 连接中等待 `NeedUpdate`，必要时驱动 UDP 状态更新。
- 登录成功后的断链回调。
- TCP 连接的更新。
- ping 更新。

### 4.4 超时重试与回调重试的实际差异

`Update`检查的是严格`_linkTimeout < DateTime.Now`，恰好到3秒还不走超时分支。超时路径为：

```text
Update
  -> ReConnect
       -> Disconnect(false)
       -> UdpConnect: _udpConnecting=true，设置新的Now+3s
       -> reconnectCount++
  -> _udpConnecting=false
  -> return
```

最后一行覆盖了新尝试的标志。因此第一次超时启动UDP重试后，后续`Update`单独不会再依据这个新deadline触发重试。`UdpCheckConnect(false)`的顺序不同：它先清标志再调用`ReConnect`，新尝试的true能保留；第一次失败再试UDP，下一次失败转TCP。native握手/超时另有自己的计数和回调，见6.12及E-012，不能把上述托管差异推断成整个客户端永远不再重连。

`HTimeTool.isLibFreeType`为真时`ReConnect`直接返回。`Disconnect(false)`保留内部登录标志，但连接对象置空后公开`LoginOk`仍为false；后续`UdpConnect/TcpConnect`清内部标志。正常已登录断链的`Update`先清标志再通知`closeCallBack`，回放确认重复Update不会重复这次通知。

这些结论由完整IL和12组解释回放支持。解释器遇到未支持指令或外部调用会失败；它没有执行CLR、Unity、真实socket或线程调度。

### 4.5 连接释放、缓存和线程的所有权

| 层级 | 已确认行为 | 验证边界 |
|---|---|---|
| `NetUdpClient.Free` | 先清`onLinkFunc`；连接标志0直接返回。普通分支设`_freeed=true`、连接0、state=-5；调用native关闭，清四个字节缓存和`RecvMsgQueue` | 解释执行原始IL；native调用为桩。Free没有托管Thread.Join |
| 新建`NetUdpClient` | 清/创建`OptTimeCatchDic`、`IndexValueList`、统计数组与计数；清UserOpt、输入索引；复用并清零static固定缓存 | 构造IL执行；GCHandle、线程、版本查询为桩 |
| native `UdpClose` | 设manager+576停止位，notify_all，等待+568线程；设+760停止位，等待+768线程；终止/删除传输对象，析构manager，释放并将句柄置0 | 真实ARM64控制流；系统及下层调用记录桩，重复/空句柄返回-11 |
| `JeUdpClient::Terminate` | 发送Close，请求200ms sleep，调用虚表Close；等待+40/+48线程，释放+632可靠队列记录内的payload | 两组真实指令回放；没有实际睡眠、网络发送或线程等待 |
| `JeUdpClient::Close` | 原子单次关闭门；有效epoll中移除socket，关闭epoll/socket，写state4；已关闭返回-5 | 三组真实指令回放；epoll/close/原子外部辅助为受控桩 |
| client/manager析构 | client释放接收及可靠队列payload和存储；manager释放Scene，清+408/+584消息队列并析构成员 | 两组回放覆盖填充的transport队列和manager Scene指针；其它容器为空，下层析构为桩 |
| TCP | `Free`只调用Close；`ReSet`只在非空发送线程已停止时Set事件；CleanAll清两队列并替换事件；普通房间重建client/pool | E-015原始IL解释回放及静态引用；真实唤醒和并发未验证，见4.7 |

不能把“native线程join已存在”写成“托管接收线程已经join”：后者循环末尾检查`_isConnected==1`，Free通过标志请求退出，没有显式等待。static `UdpPtr`和缓存复用还需要实际并发分析才能证明旧线程绝不触碰新连接。构造时清统计也不等于Free时清统计；这两种时点必须分别记录。

### 4.6 新场景首帧不是会话隔离证明

E-011已验证NewSync登录替换Scene；E-014进一步对比旧/新场景的frame门：

| 本地frame | 到达frame | native结果 |
|---:|---:|---|
| 700 | 400 | 拒绝 |
| 0 | 400 | 接受，建立400 |
| 400 | 401 | 接受 |
| 400 | 700 | 拒绝 |
| 0 | 700 | 同样接受 |

这支持“新Scene重新开始连续帧”的结论，但frame0无法单独区分合法初始化流与旧流残留。不能把表格写成已证明重连后所有旧帧都会被拒绝；transport/session字段、队列清理和登录/初始化必须组合分析。服务端恢复票据、房间身份验证、旧输入如何去重和新基线生成仍未恢复。

### 4.7 业务重连和TCP生命周期

`NetworkUpdater.ReconnectRoom`设`ReConnectTimes=2`并停止已有协程。普通界面调用`CheckRoomConnectedNet`，panel22走观战登录。已导出实际`MoveNext`而非只看迭代器创建包装器：

1. 设置OpenUdp、调用DualNetworkManager.BeforeConnectRoom，等待一次FixedUpdate。
2. `Disconnect(true)`清登录并释放旧连接，再`RestSocket`，等待一次FixedUpdate。
3. 调用Connect；闭包通过Interlocked.Exchange写结果，成功1、失败2。等待期间每次FixedUpdate减fixedDeltaTime，初值6秒，isLibFreeType为10秒。
4. 成功分支再等一次FixedUpdate后调用LoginAC。随后记录4秒等待，再进入所有分支共有的2秒等待。失败/超时直接进入2秒等待。
5. 检查LoginOk。未登录则减ReConnectTimes；只有游戏panel存在且剩余次数大于0才停止协程并启动下一次检查。

因此连接成功不是登录成功。主玩法回调复用`LoginKey`，roomType3使用PlayerAccount，其余PlayerName；`MsgLogin`填key/name/native版本/UGCCodeVer/BgMusic，先调用`ReadyGame(false,true)`，再发送可靠opcode1。没有恢复服务端票据验证、旧输入重发或断点续帧规则。4/2秒是Unity协程yield参数，离线回放没有实际等待，也不把它们声称为精确墙钟期限。

| TCP边界 | 原始实现及验证结果 | 尚未证明 |
|---|---|---|
| Close | CompareExchange(state,0,1)返回旧值；旧0直接返回，旧1变0后关闭，旧-1仍-1但继续关闭 | 并发顺序、失败连接残留资源 |
| Free/ReSet | Free仅Close；ReSet对非空且IsAlive=false的发送线程Set事件；三方法无Join/Abort | 活线程是否被OS关闭及时唤醒 |
| CleanAll | 清send/recv队列，Close旧AutoResetEvent，创建未触发新事件 | 旧等待线程遇到事件释放时的真实表现 |
| onSendDataThread | 循环外捕获sendEvent，每轮WaitOne(2分钟)再sendData；异常区域已导出 | 本轮只做静态断言，未执行等待/异常调度 |
| ConnectionCallback | 普通BeginConnect实际目标；CleanAll后重建接收缓存、设连接1，无条件新建/启动两线程，再onLink | 延迟的旧Connect回调或多地址回调竞态 |
| SocketConnectionCallback | NetManager平台入口；CleanAll后设连接1、先onLink，再接收缓存；仅字段null才建线程 | 哪个平台运行时调用、旧线程是否复用 |
| RoomSocket.TcpConnect | 每次new NetTCPClient，构造创建独立NetPool；Disconnect先Free再置null | 旧对象线程何时真正退出 |
| sendData | Socket.Send(byte[])返回值直接pop；注入3/10字节返回均继续取下个10字节包 | 实机短写发生率、异常恢复 |

不能把两种成功回调合成一个流程，也不能由旧事件捕获就断言普通房间每次重连必定卡住。实际房间路径新建连接对象，事件复用首先是平台入口/对象复用和异步竞态的待验证边界。25组解释回放覆盖上述选定分支，遇到未支持的指令或外部调用即失败；线程/socket/API结果为桩，区别于CLR或Unity运行。

### 4.8 网关与房间路由及双网络托管控制

`NetManager.Connect`清旧网关连接和接收队列，按`CheckVersionInt(19003002,false)`选择`NetTCPCpp`或`NetTCPClient`。它与独立懒创建的`NetManager._instanceRoom`不同：`RoomSocket.TcpConnect`直接new托管`NetTCPClient`，不能把网关的原生TCP版本门应用到所有房间fallback。

`RoomSocket.Connect`在地址没有`/`且按`:`拆出超过两个部分时将`_OpenUdp=false`。普通分支要求请求isUdp和本地_OpenUdp均true才走UDP；`isLibFreeType`直接调用UdpConnect，越过这两门。回放只验证这段字符串判定与路由调用，并非完整IPv6规范解析或真实连接。

| 双网络托管入口 | 原始行为 | 已执行边界 |
|---|---|---|
| 本地偏好 | `DualNetworkChannelToggle_{ID}`，默认false | 以fixture玩家ID和本地偏好桩执行原始IL |
| BeforeConnectRoom/SetState | 读偏好，版本门`(19,4,3,false)`后Enable或Disable | 版本不过不调用native |
| Enable | 写偏好true、report action2、native command1；正常返回native==1，Exception返回true | 注入native异常进入原始catch；true不证明原生已生效 |
| Disable/query | Disable写false/report1/command2；query command0，catch返回false | 正常/失败返回均回放 |
| GetPing/Ping | 同版本门、反射方法存在门；调用native TTL，保留其返回值；type2映射Cellular1，其余Wifi0 | type0/1/2及重复结果回放；只有类型变化才report3/4 |

29组回放解释捕获IL，未支持的opcode/API会失败；偏好/版本/反射/report、native接口与实际Connect用明确桩。没有把它称为CLR/Unity运行。`ExternDllManager`不在本轮程序集，捕获不到PInvoke并不代表不存在外部包装；`UdpDualNetworkState/UdpNewTTL`到native导出的完整映射仍待补。

`NetTCPCpp`完整方法已导出，但还未执行线程/发送分支。可静态看到static TcpPtr/接收缓存、Connect后台线程、成功TcpConnect启动recv线程而该方法无直接OnLink(true)、Close在native TcpClose之前Join recvThread，recv的-5分支又可调用Close。它们是下一轮要验证的调用/线程边界，不能据此断言所有网关连接失败或必然自Join卡死。原生TCP外层帧与托管压缩参数也尚未做完整映射。

## 5. TCP 帧格式

### 5.1 普通发送帧

从 `MessageParse.Write(NetPacketSend)` 和 `NetTCPClient.recvNetData` 恢复出的普通 TCP 帧：

```text
offset  size  meaning
0       3     little-endian length = message_number(2) + payload_length
3       1     compression flag
4       2     little-endian Int16 message number
6       N     protobuf-like 或自定义消息体
```

长度字段不包含自身的 3 字节长度和 1 字节压缩标志，表示后续消息号与 body 的长度。

### 5.2 带 request ID 的帧

请求/响应路径还存在带 UInt64 请求 ID 的帧：

```text
offset  size  meaning
0       3     little-endian length = message_number(2) + request_id(8) + body
3       1     compression flag
4       2     little-endian message number
6       8     UInt64 request ID, little-endian
14      N     body
```

具体哪一类房间消息携带 request ID，应由对应发送调用的 `needId` 参数确认；不能对所有 opcode 一概套用带 ID 帧。

### 5.3 压缩

- body 先由 `WriteProto` 序列化。
- body 大于 `1024` 字节时进入 `CompressData`。
- 托管实现使用 `zlib.ZOutputStream`。
- 接收端 flag `0` 直接解析；flag `1` 使用 `zlib.ZInputStream`；flag `2` 调用 native `ExternDllManager.decompress`。

保存的 qcore 运行时指令与 GOT 指针进一步确认 flag `2` 使用 **Zstandard**：`decompress`（RVA `0xee6d8`）调用 `ZSTD_getDecompressedSize`（`0xfd078`）和 `ZSTD_decompress`（`0xfe56c`）。另一个 `Decompress`（`0x19bc94`）分派 flag `1` 到 `LibCore::ZLib::Decompress`，flag `2` 到 `LibCore::Zstd::Decompress`。ZSTD 函数是库内定义，调用目标由保存的 GOT 指针与 ELF 动态符号交叉验证（E-006）。

此处确认了解压算法；具体哪些消息启用压缩、字典和压缩等级尚未恢复。

### 5.4 TCP 粘包/半包

`NetTCPClient.recvNetData` 使用 `BytesStream` 缓存接收数据：

- 长度不足时恢复读取位置，等待下一次 `Receive`。
- 一次接收可循环解析多个完整帧。
- 收到的包进入 `NetPool`，发送和接收对象均有池化路径。

这说明服务器和客户端都不能依赖“一次 socket Receive 对应一个消息”。

## 6. UDP 数据路径

### 6.1 普通 UDP

`NetUdpClient.updateRecvMsg` 的托管部分已确认：

1. native `ExternDllManager.UdpRecv` 写入 `m_Buf`。
2. `m_Buf[0]` 和 `m_Buf[1]` 按小端组合成消息号：`buf[0] | (buf[1] << 8)`（方法 `0x22704`，IL `003f..004f`）。
3. body 从 offset 2 开始，长度为 `len - 2`。
4. 调用 `MessageParse.Read(messageNumber, body, 0, bodyLength)`。
5. 结果放入并发 `RecvMsgQueue`。
6. 接收线程没有数据时 sleep 约 10 ms。

这一处消息号与 TCP 消息号均为 little-endian；普通场景内部的定长整数仍有 big-endian 读法，不能对所有字段统一套用一个字节序。这是 `UdpRecv` 交给托管层的缓冲区格式；外层传输头已经在 6.8/6.9 恢复，不能把托管 offset2 当作原始 datagram 的 offset2。

### 6.2 场景优化 UDP

`StartRecvMsgScene` 启动独立线程，调用 native `ExternDllManager.UdpRecvSceneMsg` 写入 `m_SBuf`。每次读到数据时：

- 调用 `MessageParse.NewSceneParse2(buf, ref Optindex)`；解析游标从 `0` 开始，`Optindex` 是解析输出，并非起始偏移。
- 解析结果仍进入统一 `RecvMsgQueue`。
- 回调使用 `NewSceneMsgHandle`。
- 通过 `CalculationOptJank` 记录优化通道延迟。

`NewSceneParse2` 在版本门槛 `19002003` 后使用一套自定义字节格式，不能把它当成普通 protobuf `MsgScene` 的直接序列化。

已确认传给该方法的 native 输出缓冲区布局（E-008）：

| 顺序 | 字段 | 编码/条件 |
|---|---|---|
| 1 | LE32 本地输出格式标记 | 当前 `MsgSceneToStruct` 固定写 `20250702`；不是场景 frame，也不是 UDP 外层版本头 |
| 2 | adds count 与 adds | count LE32；每项 id/type/score/color/x/y/nx/ny 为 4 字节，own 为 8 字节，均按小端拼接 |
| 3 | 每项 adds 的 Preid | 同时满足客户端版本检查 `>=19002003` 与格式标记 `>=20240601` 时读取 LE32 |
| 4 | score count 与 score | count LE32；每项 id、score 各 LE32 |
| 5 | moves count 与 moves | count LE32；每项 id、x、y、nx、ny 各 LE32 |
| 6 | eats count 与 eats | count LE32；每项 source、target 各 LE32 |
| 7 | removes count 与 removes | count LE32；每项 id LE32 |
| 8 | ownerballs count 与 ownerballs | 仅格式标记 `>=20250702` 时存在；count 与 id LE32 |
| 9 | 输出 `Optindex` | 1 byte，IL `069e..06a6` 写入 ref 参数 |
| 10 | `OptDeltaTime` | native 同步处理开始至生成输出的本地耗时，100 微秒量化；托管乘 `0.1f` 得到毫秒，非 server tick/网络 RTT |

这里的 32 位坐标与普通场景的 16 位读法不同；这是 native 到托管的接口格式。E-010 已恢复 `UdpRecvSceneMsg` 的复制/清空行为及其上游 serializer，确认它不是 UDP 原始包布局。当前每条 add 为44字节、score8字节、move20字节、eat8字节、remove/ownerball4字节。

### 6.3 客户端操作合并

`NetUdpClient` 有一个 `OptStr UserOpt`，包含：

- `hasMove` 与两个 UInt16 参数。
- `hasFeed`。
- `hasBreak`。
- `hasRelife` 与两个 UInt16 参数。

`OptMove`、`OptFeed`、`OptBreak`、`OptRelife` 只设置标志和参数；真正发送在 `NetUdpClient.Update` 中统一调用：

```text
UdpSendOpt(udpPtr,
           hasMove,
           hasFeed,
           hasBreak,
           hasRelife,
           param1,
           param2)
```

复活操作具有优先级：`hasRelife` 为真时单独发送复活参数，不与同一批移动/吐球/分身标志混发。普通操作发送后立即清空 `UserOpt`。

这是一种明确的客户端批处理设计：同一更新窗口中的输入被合成一包，减少 syscall 和 UDP 包数量，也避免移动、吐球、分身在不同包中产生不必要的时序抖动。

### 6.4 UDP 卡顿统计

托管层维护：

- `OptDetalAry`，容量 255。
- `OptDetalCount`。
- `OptDetalJankCount` 与 `OptDetalBigJankCount`。
- 普通阈值约 180 ms，大卡顿阈值约 240 ms。
- 通过 `OptTimeCatchDic` 记录发送操作索引与发送后的时间戳。

这是客户端观测指标，不能直接当作服务器 tick 或网络重传间隔。

`CalculationOptJank` 使用输出索引查询 `OptTimeCatchDic`，按 `DateTime.Now.Ticks` 差计算耗时，匹配采样后清空 `CurOptIndex`，但不删除字典key。未知正索引不采样且保留`CurOptIndex`。这支持“耗时关联索引”的结论，不能单独证明该字节是完整 ACK 或可靠传输序号；新增原始IL回放与原生输入检查见8.10。

### 6.5 原生证据更新范围

以下 6.7 至 6.12 记录主玩法 `libscene.so` 的传输结果（E-009），8.4 至 8.8 补充原生同步和输出（E-010）。IL2CPP 包装函数的动态绑定字符串明确为 library `scene` 和 `UdpSendOpt/UdpRecvSceneMsg/UdpConnect`。鉴权、完整外层优化 wire/初始化对应关系、服务端 frame 生成和重传最终失败条件仍未完整恢复。

### 6.6 qcore 本地队列与网络边界

qcore 的 `SendSceneCmd`（`0x1ee9d4`）把四个输入整数排列为 `[arg1,arg0,arg2,arg3]`，调用 `SceneMgr::GetMe` 后进入 `AddUserCmd`（`0x1ee0c8`）。旧声明的参数名 `id,cmd,power,way` 仅作交叉参考；确认的事实是第二个输入整数成为 vector 第 0 项。`AddUserCmd` 先检查 `this+0x10` 的状态，再对 `this+0x70` 的 mutex 加锁，操作 `this+0x98` 容器并解锁；它是本地场景命令队列入口，不能直接等同 `UdpSendOpt` 的 wire 编码。

`SceneMgr::RecvSceneMsg`（`0x1ea8dc`）锁定本地场景队列，从 `this+0x40` 取出场景对象，复制/出队后调用 `MsgSceneToBytes`（`0x1ed274`）写 caller buffer。`RecvEventMsg`（`0x1eaaa8`）在另一把锁下调用 `MsgEventToBytes`（`0x1edd5c`）。因此这里的 Recv 指“调用者提取 native 场景输出”，不是网络 ingress；二者也不能与 `UdpRecvSceneMsg` 混称（E-007）。

命令容器的 `push_back` 与场景容器的 `pop_front` 也已由 GOT 指针解析到 `std::__ndk1::deque` 对应符号（E-007）。这些结论来自已有运行时 dump。dump 的原始 maps/捕获命令本轮未重新归档；基址 `0x6cc741e000` 来自既有捕获记录，脚本校验了 15 个 GOT 指针对应的 RVA 与 ELF 符号。磁盘加固 ELF 的 IDA 数据库只恢复少量函数，不作为业务反编译依据。

### 6.7 主玩法输入负载

`SceneMgr::UdpSendOpt` 位于 RVA `0xbffec`。普通操作先限制方向到 `360`、力度到 `100`；没有移动标志时二者置零。其紧凑负载按以下方式构造：

| 字节 | 含义 |
|---|---|
| 0 | 已保存的 1 字节玩家/会话标识候选值，来自 `SceneMgr+24`；完整初始化语义仍需追踪 |
| 1 | move=`0x80`、feed=`0x40`、break=`0x20`；复活走单独分支 |
| 2..3 | 仅 move 存在时：byte2=`(power << 1) | ((way >> 8) & 1)`，byte3=`way & 255` |
| 尾字节 | 普通操作关联索引；按模 `255` 更新并跳过零，连续600次回放确认落在 `1..254` |

普通操作无 move 时负载为 3 字节，有 move 时为 5 字节。复活分支写标志 `0/1`，非零坐标时再写两个 LE16 原始参数，为 2 或 6 字节，不复用普通方向/力度编码。

上述原始字节作为 `ReqSceneSync` 的 protobuf-like field 1：tag `10`，随后 varint 长度和 bytes。最终调用发送接口的应用消息号为 `100`，reliable 参数为 `1`。这证明官方将移动/吐球/分身组合后的输入也走可靠传输，不能简单称作“移动输入全部可丢弃”。该操作索引与传输层 16 位序列号不同。

### 6.8 客户端发送数据包

`JeUdpClient::AsyncSend` (`0x90be0`) 的普通发送路径已用保存的 ARM64 指令离线执行验证：

| 偏移 | 长度 | 客户端发送字段 |
|---:|---:|---|
| 0 | 1 | 发送校验字节 |
| 1 | 1 | 类型 `4`=可靠，`5`=非可靠 |
| 2 | 4 | `client+112` 的连接/会话候选字段，LE32 |
| 6 | 2 | 分别来自可靠/非可靠计数器的序列号，LE16 |
| 8 | 4 | 本地单调时钟毫秒的低 32 位，LE32 |
| 12 | 2 | 所有发送共用的另一个递增计数，LE16；不能当作 server frame |
| 14 | 2 | 应用消息号，LE16 |
| 16 | N | 应用负载 |

发送校验实际是 `(packet[1] + packet[2] + packet[3] + packet.length) & 255`，不是覆盖全体 payload 的 CRC。`JeUdpSocket::send` 直接把构造后的缓冲区交给底层 socket 发送。可靠包复制到队列，不可靠包不保存。队列记录为 48 字节；已有记录数量 `>600` 时拒绝继续可靠发送，此处不应表述成恰好 600 条的严格最大容量。

### 6.9 接收格式、乱序与分片

`udpParse` (`0x9338c`) 按 `packet[1] & 0x0f` 区分类型 `1/2/4/5/7/9`。它消费的是服务端到客户端格式，不能套用 6.8 的发送偏移：

- 可靠 type `4`：接收序号在 `+2` LE16。ACK 标志为 `0x10`。数据时间字段在 `+6`，但 `0x20` 分支会改从 `+4` 读取，其业务含义还需追踪。
- 无 ACK 标志时：先回应 ACK，再用 16 位回绕比较判断旧包/期待包/未来包；未来包保存到有序列表，期待包到达后连续排空队列。
- `0x40` 表示继续积累分片；第一片保留完整头，后续片跳过 8 字节；最后一片触发应用分发。不能将这 8 字节分片头与 10 字节完整数据头混用。
- `msgParse` (`0x93190`) 从完整数据包 `+10` 交付 body。类型 `5` 同样从 `+10` 交付，并丢弃比已期待序号更旧的包；其分支使用直接 unsigned 比较，不能假定与可靠回绕处理完全相同。
- 完整数据 flags 的 `0x80` 调用 `Zstd::Decompress` (`0x8d6ec`)；可靠重组后才解压，非可靠分支也支持该标志。

可靠接收先校验：初始状态 `255`，逐个处理 `packet[1..length)`，`state=table[state XOR byte]`，最终 XOR `255` 与 `packet[0]` 比较。256 项原表在 RVA `0x3c279`，离线枚举匹配反射多项式 `0xE0`；这里记录参数，不套用不相符的标准 CRC 名称。离线回放验证正确校验通过、校验字节翻转被拒绝。非可靠 type `5` 分支没有相同 CRC 检查。

### 6.10 ACK 实际包含缺失列表

客户端构造的 ACK 是发送方向格式：`checksum:u8, flags=0x14:u8, session:LE32, base:LE16, echoedTime:LE32, missing:LE16[]`。列表构造在期望序号到最新接收序号之间查找未进入乱序缓存的序号。总长度在追加列表前检查 `>=32`，不是 ACK 位图。

服务端 ACK 的接收偏移则为 `base:+2 LE16`、`echoedTime:+4 LE32`、`missing:+8 LE16[]`。`HandleAckMsg` (`0x92868`) 用当前时钟减回显时间更新 RTO，然后处理可靠发送队列：

- 没有缺失列表时，删除不晚于 base 的累计已确认记录，比较按 16 位有符号差支持回绕。
- 有缺失列表时，列表中的记录把 next due 写成当前时钟，等待下一次 `Update` 立即重发；这些记录不是已确认项。
- 有缺失列表的删除边界比“删除 base 之前所有非缺失项”更保守。离线案例 `[101,102,103,104]`、base=`104`、missing=`[102]` 最终保留 `[102,103]`，其中 `102` 立即到期；不能据此假设 `103` 已在本次全部释放。

离线确认了三个案例：累计 base=`102`、缺失列表 `[102]`、以及 `[65534,65535,0,1]` 在 base=`0` 时只保留 `1`。

### 6.11 动态 RTO 与连接状态

`JeUdpSocket` 构造常量使初始 RTO 为 `100ms`。`updaterto` (`0x8e5a4`) 维护平滑 RTT 和偏差：平滑值按 `1/8` 更新；偏差依据分支按 `1/4` 或 `1/32` 更新；RTO 约为 `srtt + max(10,4*rttvar)`，限制在 `30..500ms`。首次 RTT 样本为 `100ms` 时，离线执行得到 RTO=`300ms`。

`AsyncSend` 可靠记录的初始等待取 socket 当前 RTO。`Update` (`0x93a74`) 到期时增加重试计数，把等待增加约当前 socket RTO 的一半并封顶 `500ms`，刷新发送时间和 next due，并重发保存的数据包。发送包的时间字段 `+8` 在重传时更新；不能把所有 500ms 常量都当成首次重传间隔。

连接状态至少为 `1`=初始化过程中、`2`=已建立、`4`=关闭请求。发送 Init 使用 type=`1`，包体为 `LE32 time + ASCII SL`；cookie 使用 flags=`0x82` 并携带12字节 cookie；ping 使用 type=`7` 并携带时间与会话字；关闭使用 type=`9`、会话字和零`LE16`。接收type=`2`的18字节包建立状态并保存8字节连接字段与4字节会话字段；type=`7`清socket ping标志；type=`9`长度不是6或会话字匹配时进入关闭状态。`Update`有初始化尝试计数`>=11`、接收静默超过5000ms的关闭条件，以及候选/初始化定时器。可靠段到期将等待增加当前socket RTO的一半并封顶500ms；选定路径没有独立的重试次数关闭条件。完整地址选择、epoll/线程生命周期和远端鉴权仍未确认。

### 6.12 握手与计时离线回放

`network_scene_handshake_replay.py` 对原生指令执行4种控制包、8种接收响应、4组候选rank、8种定时器分支和7种可靠重传样本，结果为`PASS`。保存的C++虚表指针还校验出关闭目标为`JeUdpClient::Close` RVA `0x90738`。

| 客户端控制包 | 总长度 | 字段（全部小端） |
|---|---|---|
| Init | 8 | checksum:u8, type1:u8, time:u32, ASCII SL |
| Cookie | 18 | checksum:u8, flags0x82:u8, time:u32, cookie:12bytes |
| Ping | 10 | checksum:u8, type7:u8, time:u32, session:u32 |
| Close | 8 | checksum:u8, type9:u8, session:u32, zero:u16 |

上述checksum是客户端发送方向的加和校验`(packet[1]+packet[2]+packet[3]+length)&255`，不能和服务端可靠type4接收的CRC混同。Init遍历socket与候选地址列表发送，随后清该socket候选计数；并写`client+68=time+500`作为下次Init时限、`client+72=time+300`作为候选响应等待时限。收到type1的18字节响应会经过`addbestser`记录候选rank/cookie/地址快照，达到预期候选数时将`client+72`写成当前时间，使Update可立即尝试cookie。

`addbestser`优先保留第一个响应，之后只有更大的rank字节才覆盖保存的cookie和地址；相同或更小rank仍增加响应计数。4组回放输入10、9、10、11，依次保留10、10、10、11。`initbestser`只清计数，已有rank/cookie字节仍留在内存，但计数为0时下一响应会覆盖；rank含义不是已证实的RTT或业务优先级。

状态1的Update在已有socket且尝试数不少于11时调用Close；否则候选等待到期且有候选时发送cookie并清候选计数，或Init时限到期时增加尝试数并发送Init。状态2只在`lastReceive!=0 && lastReceive+5000<now`时按该分支关闭：刚好5000ms不关，5001ms关，lastReceive为0不执行这一超时。此条件与每个可靠段的重传时限独立。

重传fixture覆盖未到期、刚到期、接近500ms上限、retry254/255及RTO100/101/300。retry是u8，255到期后回绕到0且仍重传，没有走Close；等待100ms在socket RTO100/101时变成150ms，RTO300时变成250ms，均服从整数截断的`min(500,oldWait+RTO/2)`。这证明所选Update分支没有次数截断，不代表全部生命周期保证无限重试。

接收门控直接执行`udpParse`：type2要求长度18并且当前状态不是2；已建立状态下重复type2不覆盖会话字段。type9长度6时会话不匹配被忽略，而长度不是6时仍进入状态4，按原始分支记录，不能补写一个不存在的严格长度检查。`RecvLoop`恢复汇编显示收包长度大于3才调`udpParse`；本轮没有执行epoll/socket接收线程，也没有验证远端身份鉴权。

### 6.13 离线验证边界

`network_scene_transport_replay.py` 使用 Unicorn 执行保存的 ARM64 代码，socket、时钟、分配器、锁和队列 helper 以本地桩替代，没有真实网络访问。发送序列递增、流 append/set_value、头部/校验计算、ACK 控制流、CRC 和 RTO 核心指令来自样本。回放结果见 `work/network_scene_transport_replay.json`。

验证覆盖实际发送头两种模式、客户端 ACK 构造、服务端 ACK 累计/缺失/回绕、接收校验通过/拒绝、RTO初始化/样本以及握手状态机选定分支。socket、时钟、分配、锁和关闭边界仍为桩；尚未执行真实网络握手、真实包到场景输出的全链转换或服务端互操作。`network_scene_transport_detail.json` 保存了66个函数及汇编，握手重点函数和回放见 E-012。

### 6.14 双socket的发送、句柄和活跃链路

本节结论来自E-016原始ARM64执行。`DualNetworkState(0)`查询；非零命令设置enabled=`command==1`后查询；`isDualNetwork`还要求两个全局句柄均不是-1。JNI `updateNetworkHandles`只读取X2/X3，未消费假设的第五参数；第一个句柄变化写mask1，第二个变化根据已有mask写2或3。后来第一个单独变化会把未消费mask2覆盖成1，不是持续OR累加。`getNetworkHandles`复制enabled/两句柄/mask后清0，也未证明原子fetch-and-clear；真实并发更新是否丢失需另证。

`AsyncSend`在8组enabled/active/reliable组合中均只发当前socket。`Update`到期可靠重传在enabled时遍历全部socket，关闭时只发旧active；若旧active是第二socket，先经它重传，再写active=第一socket。4组重传都保留同一个可靠段/序号和payload，更新时间及等待到期值，不是创建两个独立逻辑输入。

mask1/2/3分别重新绑定第一/第二/两条socket；mask0不绑定。`boundHandle`调用未定名外部thunk`0x100130(handle,fd)`，再写第三参数到socket+148；调用处传当前client时钟。该参数不是network_type。没有确认外部符号为`android_setsocknetwork`，也没有执行内核路由。

| 活跃链路门 | 原始条件和边界回放 |
|---|---|
| 候选选择 | 扫描socket首int的较小值；关闭双网络则复位第一socket并停止双链路搜索 |
| 运行状态 | 所选`JeUdpSocket::isRunning`原始函数当前恒返回1，不补写连接检查 |
| 绑定后等待 | 候选socket+148加1500严格小于now才继续；1500相等不切换 |
| 候选loss为0 | 候选是第一且metric<60，或candidate metric+30<active metric，可以切换 |
| 丢包差 | candidate loss+2<active loss；等于2不切，差3切 |
| 时间字段 | candidate socket+28>active+28+2000；等于2000不切，2001切。字段产生来源还未恢复 |

候选不是旧active时才执行上述候选条件。原始分支还允许单链路可靠发送错误且candidate metric<300时切换；此项在汇编中可见，本轮11组选择fixture未注入该错误组合，未标作执行验证。选择fixture提供metric、loss和时间字段，不证明线上采样或实际切换收益。

UDP TTL返回active socket首int；socket列表至少两个元素才写type1=第一、type2=其它。关闭/null-active返回0且不写type；单socket不写type。TCP TTL恒30且不写type。`NewTTL`空manager为-1，不live或无transport为-11，有效transport才虚调用TTL。5组UDP、1组TCP、4组manager回放覆盖这些门，不能把恒定TCP30当成实测RTT。

### 6.15 原生 TCP 帧、缓冲与发送调度

E-017在原始 ARM64 中验证以下结构。它是 `JeTcpClient/JeTcpTask` 路径，不能据此把网关原生 TCP、房间托管 TCP 和 UDP 的传输头合并。

| 原生 TCP 字段 | 偏移 | 事实 |
|---|---:|---|
| body长度 | 0..2 | LE24，不含4字节头 |
| flags | 3 | task支持传入u8；client AsyncSend无论requested flags为何都传0 |
| opcode | 4..5 | client先向outstream追加LE16 opcode |
| 应用数据 | 6.. | client追加原始payload，task包装长度帧 |

`RecvLoop`按LE24读长度，严格大于`0x100000`才拒绝。exact 1 MiB的body连同4字节头交给虚`msgParse`，1 MiB+1在读body前关闭。拆分头、拆分body、一次recv包含两个帧、零body和存储扩容均通过回放。零/负recv终止任务。此处只回放task帧门，不证明零body能被client业务解析器合法接受；`msgParse`静态代码直接读取flags，缺少完整最小业务长度验证。

发送队列使用`JeByteBuffer`线性缓冲，保留baseline/read/write偏移。`wrreserve`在消费前缀可复用时整理未读字节，空间不足时扩容；本轮执行其原始指令，覆盖已消费前缀、已有数据、2048和65536字节负载。它不是已证明的环形队列。

`SendLoop`初始局部缓冲为1024字节，必要时也扩容；在mutex下把task队列复制过去并将队列read/write重置到baseline，随后解锁发送。正的短写会推进局部read指针，保持剩余数据。然而下一轮先检查task队列并等待条件变量，未先检查局部是否还有待发数据。14字节请求只发送3字节时，回放记录到“已有11字节待发仍进入wait”；注入下一次8字节入队后，下一send请求19字节，完整拼成原14字节帧再加新8字节帧。另一个fixture在wait处模拟取消，唤醒后仍尝试剩余11字节。边界hook没有真正等待，因此结论是原始分支次序，不是线上发生频率或等待时长。

socket包装层把system -1且errno11/4转换成0，其它测试errno32转换成-1。发送task遇0仍可等待/继续，接收task遇0则关闭；不能把两侧0的控制流混称。fatal -1发送和零/负接收走socket close、notify_all、重置缓冲偏移及虚关闭回调。`JeTcpClient::OnClose`捕获函数只有RET，不能由此推断managed `OnLink(false)`通知。

`Status`读取client closed byte+232及state+416；task另有stop byte+32，两者不能合并。closed返回-5，state0/1返回-1，state2的最近接收年龄不超过3000000微秒返回0，3000001微秒返回-5；state4返回-5，所测state3不检查年龄而返回0。它表示本地状态，不证明服务器仍在线。`Close`是一次性关闭门，重复调用无新close/notify/callback；`Start`缺socket或任务已运行返回0，关闭任务且有socket时构造两个线程handle，已有首handle则触及`std::terminate`边界。实际线程构造、销毁、等待和atomic并发由明确桩替换。

E-017在虚`msgParse`入口停止，压缩包装/Connect/Terminate当时仅静态捕获。E-018在6.16补充其选定执行路径，E-019在6.17补充原生SceneMgr fallback；完整socket到managed主线程的绑定、DNS及真实调度仍待补证，不能由单线程回放代替。

### 6.16 原生 TCP 连接、解压回调和退出

E-018共60组回放。以下结论来自原始ARM64指令，地址解析provider、socket连接结果、线程创建/系统join/时钟、内存API及业务callback等边界逐项记录在JSON中。

`Connect`先取得候选vector；为空返回-15，没有消耗client连接门。候选项是32字节记录，string占前24字节、port在+24。client+232的CAS要求旧值1，通过后置0，state+416置1；失败门返回-3。全局`remembered`位于0x111558，`rotation`位于0x11155c，remembered>=1时从remembered-1开始。原始0x979bc～0x979d4先取旧rotation、求余选择候选，再递增rotation；不能使用反编译显示的前置自增描述。每次失败清remembered，最多尝试候选数次。所有候选失败时销毁/释放socket、返回-2，但client门仍0、state仍1，对同对象再次Connect直接返回-3。Task Start拒绝则返回-3，socket仍保存在+8。成功构造两个记录线程、写接收时间微秒、state2并返回0；DNS和真实系统connect没有执行。

`msgParse`先把当前rotation记入尚为0的remembered，再更新时间戳+408，之后才处理flags。因此解压失败也会刷新这些字段。flags1/2从frame+6取压缩数据，以u32(frameLen-6)传ZLib/Zstd包装；解压成功后原始vector插入函数在结果前恢复frame+4的两字节opcode，覆盖扩容和原位插入。所测flags0/3/255直接回调frame+4、frameLen-4。self+272存函数对象，vtbl+48调用参数包含“局部data指针的地址”和“局部length的地址”；记录hook实际解引用这些参数，成功返回1。解压非零结果通过虚表进入原始Client Close/Task Close，返回0且无业务callback；OnClose仍实际执行RET。

最小长度需要分层判断：task可交付总长4的零body，plain回调长度0，但不证明上层业务接受；压缩总长4/5会把4294967294/4294967295传入codec桩，回放只记录并返回错误，没有读取巨大内存。直接调用plain总长3会产生u64长度下溢，但不是已证明task可正常产生的帧。null函数对象触及异常边界，由hook记录并停止；真实异常传播和managed绑定未验证。

| codec验证 | 原始包装行为 | 执行边界 |
|---|---|---|
| ZLib，8组 | 初始容量2×压缩长度；0成功缩到实际长度；-5把codec返回长度翻倍重试；-4映射-1，-3映射-2；10次失败或其它持续错误最终-3 | 本机zlib1.dll 1.3.1的uncompress ABI及受控错误返回；原始external符号身份/Android版本未严格恢复 |
| Zstd包装，6组 | 帧声明长度0返回-1；非0先resize再decode，返回长度必须exact；synthetic 1MiB+1声明也允许分配 | size/decoder受控桩，证明包装层门；大输出不是实压缩帧验证 |
| 原生ZSTD，7组 | raw4字节、RLE1000字节成功；空/unknown size/无效头为-1；不匹配/截断为-2 | 原始size reader、wrapper和decoder；仅4个捕获回调槽和内部PLT重定位，内存API为桩；未测entropy-coded块/字典 |
| msgParse全管线，4组 | flags1/2各一个成功和损坏包；成功得到opcode+1000解压字节，损坏关闭task | ZLib外部ABI或原生ZSTD RLE；原始解析/插入/关闭，业务回调为记录hook |

1000个重复字节压成17字节的zlib fixture实际经过34、68、136、272、544、1088容量，6次后成功。包装层未见独立解压输出cap；结合E-017，1MiB只约束收到的task body，不能作为解压后大小限制。压缩算法启用选择、字典和工作预算仍未恢复。

`Task::Terminate`先走一次性Close，唤醒并复位收发偏移；再join self+24线程，随后self+16线程。原始std::thread::join包装调用外部join边界，桩返回0后原始包装将handle清0。socket存在时执行原始socket析构，经过shutdown/close系统桩，把fd置-1，再free并清self+8。8组用例包括已关闭、一/两/零线程、重复调用和Client包装返回0；synthetic open无socket路径仅记录空指针，不能证明真实系统函数允许它。线程实际退出、阻塞时长和竞态仍未知。

### 6.17 原生 UDP 优先与 TCP 切换

E-019执行原始 `SceneMgr::CheckConnect`（0xc1bb0）、`UdpConnect`（0xbf68c）、UDP Status、sleep转换和TCP次基类跳板。33组回放包含14个状态组合、14个管理器分支和5个入口；连接结果、constructor/function-object move、terminate/destructor、线程创建和系统休眠为记录桩。

`CheckConnect`先将manager+760置0，停止/删除旧连接，再分配800字节UDP对象，调用存储地址+896和端口+920。UDP `Connect`返回值并不直接决定fallback。管理器接着查询虚Status：closed byte+56置1返回-5；state+60为0/1返回-1，2/3返回0，4返回-5，所测大于4返回0。Status0立即将manager+922置1；Status-5立即切换，其它状态每轮请求50,000,000ns休眠后检查+760取消。

计数0开始，先查状态，再判断counter>=101，随后才sleep和递增，因此持续pending时恰好101次sleep、102次Status。请求睡眠累计5.05秒，不包含connect耗时、状态查询和调度，不能写成测得的固定总超时。第102次若Status0，成功分支先于计数上限，仍使用UDP。取消后直接结束CheckConnect并保留当前UDP对象，清理必须由独立拥有者路径负责。

fallback先terminate/delete UDP，再分配432字节TCP对象；manager保存allocation+224，指向第二个基类，虚Connect跳板先减224再调用主对象。TCP return0将ready+922置1；非0执行terminate/delete并清manager连接指针。记录构造桩省略函数对象clone/destruction，因此这里不宣称回调复制链完整恢复。

`UdpConnect`入口要求+760低位1，否则返回-1。入口存储短/长string和port，构造检查线程，原有handle+768为0时接收新handle并返回0，非0触及std::terminate边界。`CheckConnect`自身不清ready+922：synthetic原值1、UDP失败、TCP失败场景中它仍为1而连接指针为0；调用者可能在其它入口清它，不能据此声称线上必现错误。后续需要验证ready的全部读写和实际callback/线程绑定。

这条原生manager路径与4.4托管RoomSocket的3秒超时/重试、4.8的房间TCP构造不是同一个状态机，不能合并其等待数值或把该对象偏移当作wire字段。

## 7. 消息序列化与已确认字段

### 7.1 常规消息

大部分 `usercmd` 类型继承 `PbObj`，实现 `Size`、`MarshalTo` 和 `Unmarshal`，使用 protobuf-like varint/tag 编码；非 `PbObj` 类型走 `ProtoBuf.Serializer`。字段 tag 必须以 `MarshalTo` 为准，不能只根据字段声明顺序猜测。

### 7.2 已确认消息字段

| 类型 | 字段 |
|---|---|
| `MsgMove` | field 1 `way:Int32`；field 2 `power:Int32` |
| `MsgUdpLogin` | field 1 `id:UInt64` |
| `MsgUdpMove` | field 1 `id:UInt64`；field 2 `power:UInt32` |
| `UdpBallMove` | field 1 `id:UInt32`；field 2 `pos:UInt64` |
| `MsgSceneUdpMove` | repeated field 1 `balls<UdpBallMove>` |
| `MsgBreak` | field 1 `BeBreak:UInt32`；field 2 `BreakCount:UInt32` |
| `MsgFeed` | field 1 `Flag:UInt32` |
| `MsgRelife` | field 1 `name:string`；2 `time:UInt32`；3 `frame:UInt32`；4 `NameSkin:UInt32`；5 `Id:UInt64`；6 `Posx:UInt32`；7 `Posy:UInt32`；8 `PowerProtect:UInt32` |
| `ReqHeartBeat` | 空消息，`Size=0`，`MarshalTo` 不写 body |

`MsgRelife` 的直接 tag 证据是：`name=10`、`time=16`、`frame=24`、`NameSkin=32`、`Id=40`、`Posx=48`、`Posy=56`、`PowerProtect=64`。

### 7.3 已直接确认的房间 opcode

有效程序集已枚举 876 处直接 `MessageData.RegHandle/RegLuaHandle` 调用，含嵌套类型，保留各自 caller 和 IL 窗口。`NetworkUpdater.NetManagerInit` 有375处、`NetManagerTeamInit` 有232处；这些入口还调用其他注册模块，不能将直接调用数量理解成运行时唯一消息号总数。当前已人工核对的主房间项如下：

| opcode | 含义 | 证据 |
|---:|---|---|
| 1 | `MsgLoginResult` -> `OnMsgLoginResult` | 主房间注册 IL |
| 5 | `MsgScene` -> `OnMsgScene` | 主房间注册 IL |
| 13 | `MsgScene` -> `OnMsgGameScene` | 主房间注册 IL |
| 16 | `ClientHeartBeat` -> `OnMsgClientHeartBeat` | 主房间注册 IL及发送入口 |
| 72 | `RetPlayerState` -> `OnRetPlayerState` | 主房间注册 IL |
| 100 | 主玩法紧凑输入 `ReqSceneSync`，可靠发送 | `libscene SceneMgr::UdpSendOpt 0xbffec`，E-009 |

提取文件是 `work/network_registry_calls.json`，字面 opcode 是 IL 窗口候选，需要逐 caller 核对，不能把UGC、小游戏、语音和聊天的相同整数编号合并。完整运行时/Lua 注册、所有房间类型的调用路径仍需继续筛选。

## 8. 场景同步模型

### 8.1 `MsgScene` 内容

普通场景消息至少包含以下集合：

```text
frame
adds
score
removes
eats
moves
ownerballs
rotations
scales
attrs
```

`NewSceneParse` 的解析顺序已确认：

1. 读取 `frame`。
2. 读取 adds 数量，并解析 `MsgBall`。
3. 读取 score 数量，解析球 ID 和质量。
4. 读取 removes 数量，解析球 ID。
5. 读取 eats 数量，解析 source/target。
6. 读取 moves 数量，解析 `BallMove`。

`BallMove` 读取 `id, x, y, nx, ny`。`ReadPositonInt16` 读取无符号 BE16；`ReadNPositonInt16(base)` 只根据 `base < 10000` 选择有符号 BE16 或无符号 BE16，本身没有加减 base。该入口直接把读值赋给 nx/ny，不能称为已恢复的坐标增量相加算法。能确认的是定长整数坐标与场景事件分组，nx/ny 的运动语义还需结合调用者和 native 实现。

### 8.2 三条客户端处理路径

托管层存在：

- `GameCoreCenter.UpdateScene(MsgScene, bool)`：常规场景应用。
- `GameCoreCenter.NewUpdateScene(MsgScene)`：新同步入口。
- `GameCoreCenter.UpdatePredict(MsgScene)`：预测场景移动应用。
- `HandleSceneData()`：消费缓存的场景数据。
- `ClearCacheSceneDataQueue()`：清理缓存。
- `MoveBall(BallMove)`：单球移动事件。
- `EatBall(BallEat, int)`：吞噬事件。
- `BallMoveUpdate()`：移动更新。
- `SmoothAddAndRemoveBall()`：增删球平滑。
- `PlayerWayManager.Apply(MsgPlayerWay)`：玩家方向/路径应用。

`UpdatePredict` 只遍历 `moves` 并入缓存队列，说明预测与完整 add/eat/remove 快照是分离的。`UpdateScene` 在 frame-sync 开关打开时也会把场景对象放入并发缓存队列。

### 8.3 帧间隔与节奏

`RoomSocket` 静态字段：

- `Version=1`
- `DefaultGapTime=0.1`
- `HeartPackTime=3.0f`
- `startFrame=0`

`UpdateMsgScene` 在第一帧记录 `startFrame/startTime/prevFrame/prevTime`；后续按 frame 增量和实际到达时间更新 `gapTime`、`gapTimeVal`，并对异常帧间隔进行范围判断。这里能确认客户端在做帧节奏估计和丢帧/异常节奏过滤，但不能把 `0.1` 直接解释成服务器固定 tick。

### 8.4 原生同步帧结构

`ExecSyncMsg`（RVA `0xa4688`）接收本地应用缓冲区，前两字节必须为LE16 opcode100，随后反序列化 `RetSceneSync`。它和上行 `ReqSceneSync` 共用应用号100，但消息方向与结构不同。

| 消息 | 字段 | tag | 内容 |
|---|---|---:|---|
| `RetSceneSync` | 1 | 10 | repeated `MsgFrame`，length-delimited |
| `RetSceneSync` | 2 | 16 | uint32，函数返回此值，再以u8传给本地输出 index；服务端生成含义仍需关联 |
| `MsgFrame` | 1 | 8 | uint32 场景 frame |
| `MsgFrame` | 2 | 18 | bytes 紧凑玩家操作流 |
| `MsgFrame` | 3 | 26 | bytes 内部场景消息流 |

每条内部消息为 `payloadLength:u24 LE + opcode:u16 LE + payload`。原生回放验证了6组frame字段边界以及MarshalTo/Unmarshal往返。外层 field2、传输seq和场景frame不是同一字段。

### 8.5 帧内执行顺序和一致性

当当前 frame 非零时，收到的下一帧必须等于 `current+1`，重复帧或缺口返回-1；当前frame为0的初始化状态允许接受其他起始帧。批量含多帧时逐帧检查，若第二帧跳号，第一帧已经执行，没有事务回滚。离线fixture验证了连续、重复、跳号、初始化起点和部分执行边界。

每帧先执行内部消息，随后解码并执行操作，最后调用 `Scene::Update(incomingFrame)`。内部号72设置玩家状态，101 Init/ReInit，102加入玩家/必要时出生球，104新增球，105删除球，106场景数据，107质量，108触发场景初始数据MD5校验，109更新玩家属性。110在本函数无对应分支，不能沿用旧摘要的“110属性更新”。E-025补齐校验生成到本地发送vtable的离线路径：非零pending frame封成RetCheckSyncData并以opcode108/reliable=1提交，调用者随后清frame；这不等于可靠队列ACK或服务端比较。

操作流以 `playerIndex:u8 + flags:u8` 起始。flags>=32时move80/feed40/break20，move追加两字节方向/力度；flags<32走加球/复活分支，0无参数，1追加两LE16，2追加一LE16，3追加三LE16。该下行流不附上行普通操作的尾部索引。playerIndex通过场景索引表查userId；操作顺序move、break、feed。24组解码fixture和“内部addballs -> break -> feed -> update”原指令调度验证通过。

### 8.6 同步线程与背压

`msgParse` 将opcode100入独立sync队列并notify；`SyncMsgLoop` 消费512槽、每槽32字节的ring，读指针 `&0x1ff` 回绕。同步线程可绑定little-core mask，存在condition-variable timed wait和10ms调度检查。这些是客户端线程节奏，不能称为服务端tick。

`UpdateSyncMsg` 在native scene上执行同步包，把返回索引单独保存；随后检查校验请求、玩家和视野状态。只有 `pendingLength==0` 时才调用 `Player::GetSceneMsg` 和 `ResetSceneMsg`。已有输出未读时模拟仍可推进，输出buffer保持原内容，dirty场景消息没有在该分支清空。这是一个pending buffer的背压边界，并非按包无限堆积Unity输出。占用/空闲两组原指令fixture已验证。

`UdpRecvSceneMsg` 持锁复制pending buffer、清length；无数据时返回-6。原指令两次读取fixture验证第一次拿到数据、第二次无数据。

### 8.7 本地输出与耗时

`Player::GetSceneMsg` 收集自己的球、视野玩家/对象、move/score变化标记以及场景增删项；至少一个集合非空才生成输出。其内部 `stMsgScene+144` 存frame、+148存index、+150存delta。`MsgSceneToStruct`（RVA `0x7e1cc`）忽略frame，固定写格式标记20250702，再写6个集合和index/delta。

`UpdateSyncMsg` 记录同步开始的单调时钟微秒值；生成输出时以 `(now_us-start_us)*0.01` 传u16 delta。12.3ms模拟时钟fixture得到123，托管 `NewSceneParse2` 乘0.1得到12.3ms。因此这是本地处理耗时的100微秒量化值，不能作为网络RTT或server tick。u16的宽度/回绕需保留，不能假定无限范围。

序列化fixture覆盖每组0、1、9、13项，核对全部字节、长度、SIMD批量路径和尾字段。`MsgSceneToBytes` 为另一条protobuf-like本地输出，不能混作这一固定格式。

### 8.8 自建方案的含义

官方native客户端有固定点本地场景执行、连续frame和一致性检查路径；目前未取得服务器实现，不能声称恢复了服务器的广播范围、确定性保证或帧率。自建方案要先决定是否采用“服务器权威帧 + 客户端可重复执行”，并建立同一输入跨平台重放测试。若改为仅快照/插值，必须明确这是设计选择，不能标成官方原样架构。AOI和dirty输出目前确认于native到Unity边界，不足以证明服务器也按同一视野裁剪网络帧。

### 8.9 模拟步长与新同步初始化

原生 `Scene::Update`（RVA `0x9e2c0`）写 `scene+132=frame`、`scene+136=frame*40`，并把Fix原始整数41943传给 `UpdateFeedWheel/UpdatePlayer`。三组原指令fixture已核对。结合20位小数的定点表示，41943/1048576约为0.04秒；这是主玩法每帧本地模拟步长，不能将condition-variable的10ms检查或实际包到达间隔混为模拟步长，也不能由此证明每个datagram只含一帧。

主房间 `NetworkUpdater.MsgLogin` 将name/key填入 `MsgLogin`，取 `UdpGetVersion`，以opcode1发送，`needId=true`。UGC条件分支另有版本入口/opcode1511，不属于主玩法。name/key为UTF-8 length-delimited字段，tag10/18；key生成、有效期和服务器校验尚未恢复。

`MsgLoginResult` 的field42 `NewSync` 为bool，wire tag336（varint字节D0 02），原生对象+328。最小 `ok=true,NewSync=true` payload `08 01 D0 02 01` 经native反序列化再序列化一致。托管成功回调设置`LoginOk=true`，读取NewSync调用`RoomSocket.SetNewSync`。native `SceneMgr::msgParse` 同时把登录消息放入托管队列；当NewSync为真时先析构旧`FixedScene::Scene`，再分配并调用720字节场景构造函数。这是登录基线替换，不是`ReInit`。

`RetInitSyncData` 的原生字段顺序已由 `MarshalTo/Unmarshal` 和回放确认：`IsInit`、`Frame`、`RoomType`、`TeamType`、`SceneRate`、`MaxFoodNum`、`MaxWheelNum`、`NewBallId`、`SafeRect`、两个普通varint `FixS0/FixS1`、重复 `SyncPlayer/FoodData/FeedData/WheelData/GrassesData`、`WheelCfgProp`以及`RandomPlayer`。托管对象还有`Predict` field17，但当前原生解码没有处理case17；不能把托管schema直接当作native完全等同。

| Field | 名称 | Wire type / tag | 原生对象偏移 |
|---|---|---|---|
| 1 | IsInit | bool / 8 | +8 |
| 2 | Frame | uint32 varint / 16 | +12 |
| 3 | RoomType | uint32 varint / 24 | +16 |
| 4 | TeamType | uint32 varint / 32 | +20 |
| 5 | SceneRate | uint32 varint / 40 | +24 |
| 6 | MaxFoodNum | uint32 varint / 48 | +28 |
| 7 | MaxWheelNum | uint32 varint / 56 | +32 |
| 8 | NewBallId | uint32 varint / 64 | +36 |
| 9 | SafeRect | length-delimited / 74 | pointer +40 |
| 10 / 11 | FixS0 / FixS1 | int64普通varint / 80, 88 | +48 / +56 |
| 12 | Players | repeated SyncPlayer / 98 | vector +64 |
| 13 | Foods | repeated FoodData / 106 | vector +88 |
| 14 | Feeds | repeated FeedData / 114 | vector +112 |
| 15 | Wheels | repeated WheelData / 122 | vector +136 |
| 16 | Grasses | repeated GrassesData / 130 | vector +160 |
| 17 | Predict | 托管bool / 136，native按未知字段跳过 | 无已确认原生字段 |
| 18 | Props | repeated WheelCfgProp / 146 | vector +184 |
| 19 | RandomPlayer | bool / 152 | +208 |

`SafeRect`子消息的field1/2/3分别是原始int64定点centerX、centerY、range；原生对象+8/+16/+24。负的FixS0/FixS1按二补码64位普通varint序列化，非ZigZag。4组回放含0、正数、-1、int64最小/最大值；field17在输入出现，但native再次序列化不保留它。

opcode100的`ExecSyncMsg`先校验外层frame：已有frame非零时，下一帧必须是`current+1`；初始化状态允许第一个起始frame。只有通过此门控后，内部opcode101才按`IsInit`选择`Scene::Init`或`Scene::ReInit(self,data,keep_user)`，随后调用`Scene::Update(frame)`。离线回放覆盖4组SafeRect/seed往返、6组接受/拒绝分发和2组原生空集合状态。

`Scene::Init`复制房间/队伍/速率/数量/随机种子，建立Props索引，并按数量和随机状态生成食物、刺。`Scene::ReInit`复制frame/time、房间/队伍、速率、数量、NewBallId和随机状态，重建安全矩形、玩家/球以及食物、吐球、刺和草对象池；`keep_user`用于保留本地玩家映射。恢复出的`ReInit`函数体没有一个统一的旧世界清理调用，空集合fixture保留了预置的一个刺对象索引列表；这只证明该函数体自身不是通用清理器，完整清理条件仍需追踪调用者和各对象池析构。

登录生命周期另有4组回放：首次NewSync、存在旧场景的NewSync、关闭NewSync、损坏登录包。原始`msgParse`与`MsgLoginResult`解码真实执行；队列/线程/场景构造析构用记录桩，核对“清登录输出队列→入登录消息→启动线程→旧场景析构/释放→新场景分配/构造”的分支调用顺序。此用例不证明线程调度安全或析构释放完整性。实际`Init/ReInit`用例只覆盖空重复集合和零生成数量，食物/刺随机生成及非空池恢复尚未回放。

因此重连设计必须明确三种状态：登录时的原生场景替换、101初始化基线和后续连续增量帧。完整初始化schema、失败/重连生命周期和服务端生成节奏仍待恢复。

### 8.10 操作索引、延迟统计与执行确认

连续执行600次原始`SceneMgr::UdpSendOpt` ARM64函数和真实`ReqSceneSync`序列化，确认普通操作尾部的index循环是`1..254 -> 1`，跳过0，也不使用255。前两个回绕均验证；普通输入通过opcode100可靠发送。复活分支使用独立动作格式、返回0，且不递增普通操作计数器。

托管`NetUdpClient.Update`在非复活发送后写`OptTimeCatchDic[returnIndex] = DateTime.Now.Ticks`。收到本地场景输出时，`NewSceneParse2`把输出尾部index写进`Optindex`；接收线程先把场景回调入队，再执行`CalculationOptJank`。索引由下行`RetSceneSync.field2`传到原生`GetSceneMsg`，但该链仍没有服务端生成field2的证据。

`CalculationOptJank`的行为由原始IL移植到本地CLR执行确认：

| 条件 | 实际行为 |
|---|---|
| index为0或负数 | 不采样 |
| index为正但字典没有此key | 不采样；CurOptIndex保留该值 |
| 正index匹配时间戳 | 计算DateTime差的毫秒数，转Int16，写255槽环形数组 |
| 同一index再次出现 | 再次使用旧时间戳采样，不删除key |
| 同一个发送key被新操作复用 | 新时间戳覆盖旧值；回放示例从125ms变为80ms |
| 系统时钟向后移动 | 可记录负耗时；回放得到-50ms |

默认卡顿门槛是严格`>180ms`，大卡顿门槛严格`>240ms`，还必须超过`OptDetalPre3Avg()`的比较值；`>240ms`分支不会同时计入普通卡顿计数。该比较函数读取前三槽，若三个样本均非0，返回`2 * 整数除法平均值`，否则返回0。180、181、240、241的边界和数组回绕已经执行验证。配置可修改门槛；本表记录静态默认值。

这是一条客户端操作耗时指标链，时间包含传输、服务器处理/等待、native执行和接收线程读取之前的延迟；采样发生在Unity主线程消费排队回调之前。它不是纯网络RTT，也不是本地输出的`delta * 0.1ms`。现有证据不能证明field2是累计确认、逐操作结果或已应用输入水位。自建协议应另行明确定义`lastExecutedInputSequence`和房间代次，并使用单调时钟计时，避免把重复统计或短索引复用用于关键确认。

### 8.11 独立模拟器和预测入口

程序集保留`NetworkUpdater.ReqSimulator -> NetUdpClient.ReqSimulator -> ExternDllManager.UpdateSimulator`包装链。遍历全部类型（含嵌套类型）只找到包装层的直接`ReqSimulator`调用；没有找到更上层游戏逻辑直接调用`NetworkUpdater.ReqSimulator`。这个搜索不覆盖Lua、反射或其他程序集，故只证明接口存在，不能证明普通主玩法总是启用。

`ReqSimulator`在已连接且非UGC房间时把对象protobuf序列化，传入native模拟器。请求输出时传`m_SBufPtr2`，不请求时传空指针；只有请求输出且native返回0，随后拿到packet并有解析器，才调用`NewSceneParse2`并排队`PredictSceneMsgHandle`。参数中的opcode在该方法体内不被使用，这不是把opcode再次发给官方房间的网络发送路径。

原生`UpdateSimulator`在manager为空时返回-1，否则转发到`manager+928`的`VPlayer`对象。`VPlayer::UpdateSimulator`保留解码失败-14、`SetData`门-15、无输出/无变化-6和有移动输出0的分支。恢复出的非空`SetData`会返回真，并按Type2重建球体、再应用方向/力度；因此-15的正常触发条件仍未知，不能把它写成普通Type校验失败。输出请求推进Fix raw41943的步长（Q20约0.04秒），仅把变化的移动写成`MsgSceneToStruct`。`VPlayer::Update`对每个球执行两次半步`VBallPlayer::Move`；这次只恢复静态调用，不声称完整移动回放通过。

模拟器schema已经用真实原生marshal/unmarshal往返验证：

| 消息 | field | 名称 | wire类型 |
|---|---:|---|---|
| ReqSimulatorData | 1 | Type | uint32 varint |
| ReqSimulatorData | 2 / 3 | Width / Height | uint32 varint |
| ReqSimulatorData | 4 / 5 | Way / Power | uint32 varint |
| ReqSimulatorData | 6 | Balls | repeated PlayerBall，length-delimited |
| PlayerBall | 1 | Id | uint32 varint |
| PlayerBall | 2 / 3 | PosX / PosY | uint32 varint |
| PlayerBall | 4 / 5 | SpeedX / SpeedY | sint32 ZigZag |
| PlayerBall | 6 | Score | uint32 varint |

`VPlayer::SetData`对Type1应用方向、Type2重建球体和边界后应用方向；位置、速度和质量先乘0.01，再转Q20定点。方向上限360、力度上限100。其他Type的非空对象也返回真，但不进入这些更新分支。Type1/2的运行时调用来源、频率、初始数据生成和实际启用开关仍待证实；Type2是函数体中明确的重建分支，但不等于已证明线上模式使用它。

托管输出走`OnMsgPredictScene -> GameCoreCenter.UpdatePredict`，只遍历moves调用`MoveBall`，随后把消息归还`CachScene`。这段方法没有分身/吞噬等事件更新，也没有输入历史删除、回滚或重新执行的逻辑。预测展示流应与连续权威场景流分开；不能从方法名推断官方具有完整rollback/reconciliation协议。

### 8.12 非空初始化、对象归属与恢复边界

E-020实际执行原始`Scene`构造函数（0xc2e40）、`Init`（0x9a01c）、`ReInit`（0x9abec）和schema读写路径。回放输入是本地构造的消息，未连接官方服务。有效托管程序集原始字段/IL单独归档，字段名称与native偏移分别核对，避免把`SyncPlayer`的field5误写成分身数量：它是`TeamName`。

| 消息 | 已验证的field顺序 | 回放范围 |
|---|---|---|
| BallData | 1 Id; 2 Score; 3/4 PosX/Y; 5/6 SpeedX/Y; 7/8 PowerX/Y; 9/10 PrePosX/Y; 11 TogetherTime; 12 BehindGrasses | 零值、正负、整数边界和完整运动/合球元数据恢复 |
| FoodData | 1 Id; 2 Score; 3/4 PosX/Y | 同上leaf往返及默认质量/格子边界 |
| FeedData | 1 Id; 2 Score; 3/4 PosX/Y; 5/6 SpeedX/Y; 7/8 PowerX/Y; 9 Owner; 10 FType; 11 PreId | 同上leaf往返及三种Owner路径 |
| WheelData | 1 Id; 2 Score; 3/4 PosX/Y; 5/6 SpeedX/Y; 7/8 PowerX/Y; 9 WType; 10 LastScoreTime; 11 PreId; 12 CfgId; 13 SpeedRate | 同上leaf往返及普通/特殊刺计数 |
| GrassesData | 1 Id; 2/3 X/Y; 4 Left; 5 Right; 6 Top; 7 Bottom; 8 Type | 同上leaf往返及重复ID归还对象池 |
| SyncPlayer | 1 Id; 2 SId; 3 Color; 4 TeamId; 5 TeamName; 6 Power; 7/8 PowerWayX/Y; 9 Balls; 10 State; 11 StTime; 12 Combine; 13 Decay; 14 SpeedCoe; 15 Attrs | 两个嵌套Balls的读写，玩家主要字段恢复；非空Attrs未执行 |

标量为wire0、普通二补码varint，负数不是ZigZag；序列化省略零标量。这里只证明schema及上述实例的恢复，不把所有字段的schema支持等同于当前玩法读取全部字段，例如`Decay`已读写但该Player构造路径未见复制。

**非空恢复结果。** 输入含两个玩家、三个分身、食物、吐球、普通/特殊刺和两类草丛。恢复frame123、time4920（40ms/frame）、room/team/rate、NewBallId、SafeRect和随机种子；本地标记按玩家ID与`keep_user`相等设置，SId映射恢复。分身的Score/位置、Speed/Power、PrePos、TogetherTime及BehindGrasses均核对原始内存。

吐球Owner为0时构造为无所属对象，Player指针0、Color1；Owner为已注册玩家ID时使用该玩家指针和Color；非零Owner找不到玩家时跳过。Food Score0被输入对象写成Q20的1，Feed Score0写成Q20的14。超出实际格子索引的食物构造后退回对象池。普通刺计数只包含WType0且PreId0；其他刺仍存在于列表。食物登记在Cell的食物SortList，吐球/刺同时有Cell和Scene列表。玩家分身经`addBall`进入Player列表及显示消息，但此处Cell指针仍为0，后续何时登记需要追调用流程，不能声称此时所有对象已完成空间索引。

**复用不等于覆盖。** 对已填充Scene直接再次调用空集合`ReInit`，frame/time更新而原Players/Foods/Feeds/Wheels/Grasses保留。重复玩家ID时旧Player及球列表保留，新Player被析构并delete；该直接调用下ball pool已用数从1增加到2。重复Ball ID发生在同一个新Player内部、以及重复草丛ID则归还拒绝对象的池槽。这些是函数边界观察；未恢复真实上层reset/新Scene顺序之前，不能称线上必然泄漏或把直接重复调用作为重连规范。

**对象池与生成优化。** Scene构造预分配food512、feed128、wheel64、grass64、ball64个对象/块；本地宽高50/50实例有100个Cell。合成65-ball快照确实扩到两个ball块，已用65、总容量128，这是存储容量验证，不能推出玩法允许65分身。所有原始池控制、SortList、vector扩容和MsgBall虚析构执行；外部分配ABI是有界模拟堆，free只记录且不复用。

`Init`采用数量和种子生成食物/刺，所测输入中的显式玩家和食物列表未被消费；four foods/two wheels产生ID1..6，原有NewBallId0变成6，未复制输入9000，frame/time维持0。两个相同种子实例生成相同原始定点质量/半径/坐标；另一组种子结果不同。它与逐项恢复数据的`ReInit`用途不同。E-020未覆盖后续帧和上层替换，E-021在8.13补齐相应离线边界；非空Attrs/Props、会话代次、真实分配器和线程竞争仍未验证。

### 8.13 非空基线、连续帧和登录替换的原始执行

E-021执行原始`ExecSyncMsg`（0xa4688）、`Update`（0x9e2c0）、`Final`（0x9d97c）、`SceneD2`（0xc29e8）及`SceneMgr::msgParse`（0xc1f9c）。28组回放包括13组帧、2组析构、7组登录和6组食物/判定用例。外部内存、固定时钟、队列和线程边界逐项记录；域对象更新没有被手写替代。

**帧提交。** 非空基线后，124/125/126连续帧真实推进分身位置；重复123和跳帧125拒绝执行。一次批次为124/126时，124已经提交，126被拒绝，返回失败但不回滚124。因此失败返回不能解释为整包未生效。已有非零frame时先做外层连续性检查，随后才处理内层opcode101；inner baseline frame900在合法outer frame11的`Update`后变为11/time440。旧frame0允许首个outer frame400，并最终为400/time16000。这是客户端接收门和提交顺序，未证明服务端生成策略。

**清空与析构。** `Final`将玩家/对象列表清空，所有池槽变为空闲，但保留池/容器底层指针、frame123/time4920及普通刺计数1。直接在此Scene恢复下一份基线后，该计数变为2。不能把`Final`定义成完整场景reset。独立的填充场景`SceneD2`及`Final`复用后的`SceneD2`均释放全部被回放跟踪的native分配；外部模拟堆不回收地址，没有真实allocator性能结论。非deleting析构本身不释放调用者拥有的Scene容器；登录调用者在析构后另行`delete`该容器。留在`Final`后的分配不能据此称为线上泄漏。

**登录。** 原始`MsgLoginResult`解析独立核对：`ok`在native+8，`id`在+16，`MapWidth`是field34/+296，`MapHeight`是field38/+312，`NewSync`是field42/+328。独立60/40字段解码与实际50/50登录构造实例分开验证，不能把托管字段声明序号当protobuf号。解析失败保留旧场景且不创建线程；解析成功先清空/推入manager+408队列，再创建线程。原始指令将模拟句柄123转移到manager+568，并清空局部句柄后调用其析构。队列和线程函数是记录桩，123不是真实OS句柄。

合法`NewSync=true`时实际完整析构旧填充Scene、释放容器、分配720字节并调用原始构造函数；即使`ok=false`也进入该native分支。`NewSync=false`则保留旧Scene。这里不能推出业务层接受失败登录，E-015仍有独立`LoginOk`门。新场景手工提交opcode101/frame400及401/402均成功推进；未执行登录工作线程消费队列，不称为完整端到端恢复。

**食物和质量。** 直接`ReInit`先登记food301，原始`Update`按`UpdateFeedWheel → UpdatePlayer → TimeAction`执行。附近食物经`EatByPlayer → RemoveFood → BallFood`析构被移除并退回池槽；远处食物保留，两组分身质量合计都未增加。该路径证明客户端移除/显示对象 bookkeeping，服务端质量事件仍需单独追踪。四组原始`canEat`调用核对Q20的严格质量门，以及经过粗略距离门后的近距离/半径分支，不能把合成半径fixture当完整合法玩法状态。

### 8.14 玩家属性和轮盘配置更新的原始执行

E-022对`RetSetPlayerAttrs`、`SyncAttrValue`、`WheelCfgProp`做了原始Cecil字段/IL与ARM64函数交叉核对，并在已填充Scene上执行5组原始回放。玩家属性消息的`PlayerId`为field1，`Combine`/`SpeedCoe`为有符号field2/3，重复属性为field7嵌套消息；属性值使用普通二补码varint，不能套用场景Q20质量字段的解释。

`Scene::SetPlayerAttrs`按已排序的玩家ID查找，未知玩家被跳过。`UpdateAttrs`对非零Combine/SpeedCoe乘以10485；`SetAttrs`识别type1/2/5为10485倍值、type4为`value << 20`，type5同时切换加速标志。回放显示同一批次的重复type1会让专用运行字段取最后值，但辅助属性树只保留第一次插入值；这是原生实现的两个状态面，不能在服务器设计中悄悄合并成单一覆盖语义。

`SetWheelProps`把配置ID和属性ID存入嵌套unordered_map，使用唯一插入：同一配置下重复属性以及之后再次更新已有键都会保留第一次值，新键才插入；缺失配置/属性的`GetWheelProps`返回0。该行为已通过重复、零值、缺失和第二次更新用例验证。回放只证明客户端应用规则，不证明服务端何时发送或业务上允许哪些属性。

### 8.15 分数增量、危险区吐球与分阶段删除

E-023对三种托管schema和原始ARM64读写器交叉核对，并执行15组断言回放。消息外层field1为Players、field2为Wheels；PlayerBalls的field1为UInt64 PlayerId、field2为Balls；BallScore的field1～5依次为Id、Int32 Score、DangerRect、BehindGrasses、NeedDel。Score使用ZigZag32编码，0、±1和Int32两端点均原始往返通过；它与E-022的普通二补码属性varint不同。

`SetBallScores`对已有玩家球和刺计算`oldRaw + 1048 * signedScore`，再调用原始虚拟分数setter。该常量是1048，不能用10485或直接将消息Score作为绝对质量。用例中500 Q20球收到640后为524958720，收到-7后为524280664。重复条目按顺序累加；同一消息应用两次会再加一次，应用函数自身不做消息去重。未知玩家、球和刺均跳过。玩家BehindGrasses每条直接覆盖，省略字段解码为false，因此能清除前一条的true；刺不使用玩家的+268/+269布局。

玩家路径只有DangerRect=true才继续执行减重吐球和NeedDel删除。单独NeedDel=true不会删除；DangerRect/NeedDel均true时，原始`removeBall`移除玩家列表成员、记录删除输出ID、设置+269并加入Scene待回收集合，此时对象池used不变。下一次原始`Scene::Update`清待回收集合并归还槽位；不能把列表消失和立即回收当成一件事。危险区Score=-100000的fixture生成3个原始Feed2；删除某玩家最后一球还额外生成1个Feed2，均通过原始随机/容器/构造路径执行。完整减重阈值、上限及setter饱和端点仍需独立边界用例，不能从这两例推导全部数量规则。

刺路径先应用分数、调用原始更新虚函数，再检查NeedDel；删除依赖Cell移除成功，随后移除Scene列表并归还刺对象池。fixture删501后只剩502、pool used从2到1；保留刺的负增量标记dirty。byte+176属于输出新增标记，不能据此声称对象存活。所有执行hook仅为外部内存ABI和固定时钟，无物理/显示函数替换；本轮没有执行真实worker、网络或服务器。

### 8.16 全状态快照与opcode108校验阶段

E-024的10组原始回放验证`GetInitData`构造并序列化RetInitSyncData：含场景参数、frame、随机种子、边界、玩家及其球体、各Cell食物、吐球、刺、草丛和轮盘配置。填充fixture输出220字节，原始decode/re-encode及同一场景重复序列化保持完全相同；坐标只变一个Q20原始单位就会改变字节。这里仅证明受控状态的稳定性，未证明unordered配置以不同插入历史构建时也具有跨端canonical顺序。

容量小于所需Size时返回length0且输出未写；容量恰为220和大于220均完整输出，并保留尾部canary。配置/属性更新后的fixture输出242字节；玩家专用attr1为99对应raw1038015，但导出的辅助attr1是首次插入值7。这延续E-022的专用字段/辅助树差异，因此快照不是把所有运行字段逐字节复制，也不能假设这个哈希覆盖全部运行态。

内部opcode108调用GetInitData，然后执行原始mbedtls MD5，将16字节digest以32个小写十六进制字符存到Scene+636，记录Scene+632的frame。原始MD5与独立hashlib结果一致；原始格式化wrapper执行，外部libc va_list仅为ABI适配。对incoming124，已填充场景记录hash frame123，空场景记录0，随后当前frame的Update推进为124。因此它是本帧Update前的校验；较早的内部消息也可能已经修改状态，不能简单叫“完整上一帧末尾哈希”，更不能叫输入执行ACK。

调用者缓冲不足时GetInitData返回0，opcode108不更新旧hash和hash frame，但当前frame仍继续Update。回放保留旧frame77及旧字节，没有任何formatter调用。E-024限定本地生成/存储；E-025继续验证发送位置。服务端比较、错误检测和重同步响应尚未确认。

### 8.17 校验消息的发送门和pending状态

`SceneMgr::UpdateSyncMsg`在`ExecSyncMsg`成功后读取Scene+632的pending hash frame。若为0，不构造或发送RetCheckSyncData；因此新空场景的frame0校验会生成本地digest但不提交。非零时把Frame field1和32字节小写Sign field2写入消息，必要时扩容本地发送缓冲，再通过transport虚表以opcode108、reliable=1发送。E-025的native Unmarshal/MarshalTo往返验证了payload。

发送后Scene+632被写0，不读取发送回调的返回值。受控callback返回1和0的两组结果都清pending，后续合法帧不重复发送；这只说明调用者边界，不能推导底层队列是否接受。一个批次含124/125两个校验触发时只提交最后的Frame124。若GetInitData容量不足但已有旧Frame77/旧Sign，发送分支仍可能提交保留下来的旧值；之后同样清0。若外层帧连续性失败，先走关闭路径，不发送校验并保留旧pending frame。

托管Cecil扫描显示`RetCheckSyncData`字段为UInt32 Frame和String Sign，类型外没有直接IL operand引用；这不排除native、Lua或运行时注册。外部字符串长度适配器的符号身份未证明，行为从原始assign(char const*)调用者推导；mutex、时间、格式化及transport send/close也为离线边界。原始场景/MD5/消息构造和发送分支执行，可靠队列、ACK、socket、服务端比对和不一致恢复仍开放。

### 8.18 登录、建房、开局与观战的业务通道

E-026提取41个托管方法、49个消息类型及其字段依赖，保存完整Room/Team初始化IL，新增25组原始IL控制流回放。HTTP、发送、UI、时间和配置为离线适配器；本节不把请求提交视为服务器处理成功。消息构造/序列化IL已提取，业务消息字节往返尚未执行。

| 通道 | 入口/命令 | 已确认请求内容和作用 |
|---|---|---|
| HTTP账号 | 998 / `ReqLoginSMSCode` | `tel/dev`，调用`httpRequestNoLogin` |
| HTTP账号 | 999 / `ReqLoginGetToken` | `tel/dev/smscode`，响应类型有Token/UserID/Tel |
| HTTP进入房间 | 5 / `RequestLogin` | `ver/model/oid/ticket/ucoo/chooseskin/koflag/extparam/usenameskin/watchroomtype/giftduelwatch` |
| HTTP房间查询 | 801 / `GetBuildRoom` | `t/f/tt`；参数意义和分页/过滤规则尚待调用者验证 |
| HTTP观战 | 165 / `RetWatchGetPlayerList` | `roomid/idlist`，不是全服在线用户查询 |
| Team | 16 / `ToCreateRoom` | ReqCreateRoom的Name/Model/Priv/Type/Params/TeamType/MapID；该入口未赋Passwd |
| Team | 30 / `JoinCreateRoom` | ReqJoinTRoom的UserId/Passwd/QrCode；UserId不能直接改名为roomId |
| Team | 18 / `ReqRoomTeamList` | 空请求，刷新当前房间队伍；创建返回code0后调用 |
| Team | 27 / `StartRoomGame` | 空ReqStartRGame，创建与开局是两步 |
| Team | 6 / `ReqStartTeamGame` | RoomType/Character/Chapter/Difficulty |
| Team | 221 / `ReqStartBigBall` | MType/ShareSkin/InvUIds/SkinId/RoomType/ActId/ThemeId/TicketNum/Params |
| Room | 507 / `SendGetPlayerList` | PlayerInRoom空列表请求，可靠标志1；返回是房间玩家列表 |
| Room | 511 / `ReqWatcherUserList` | Num，可靠标志1；返回是观战名单，不能解释为全站presence |

同一个opcode必须绑定通道和方向。例如Team16建房与Room16心跳并非同一消息，不能合并成全局编号表。`NetManagerTeamInit`先从Team实例取得TCP MessageData再注册回调，Room初始化另用Room实例。

`LoginWatchFriend`对本地ID仅执行callback；对他人用model2、目标oid和watchroomtype进入`RequestLogin`。账号为空或缺少Cookie先走`HttpReqLogo`。其成功回调仅保留playername/model/oid，再调用RequestLogin时把ticket、ucoo、chooseid、koflag、extparam、usenameskin、watchroomtype、giftduelwatch重置；错误回调不继续。已登录路径若ucoo=0且配置InGameSettingOpen.Key为1，会读取本地NotLoginCoopRoom覆盖ucoo。以上为客户端分支，不能证明服务器观战权限。

`RetIntoFRoom`含Err/Addr/Key/UId/RoomId/Priv/OtherId/AddrAll/PowerId/NewSync/ExtParam；`RetStartGame`含Address/Key/AddressAll/Delay/NewSync/CountDown/KCPAddr/RoomType等。普通OnRetStartGame分支实际把Address作为OnStartGame的第1和第3参数，不能仅因存在AddressAll/KCPAddr就声称该分支消费了它们。OnStartGame写入ServerIP和LoginKey；后续房间登录与基线是独立步骤。完整回调/协程链和服务端分配策略尚未恢复。

HTTP响应使用ProtoBuf属性的类型与手写MarshalTo类型分开保存。Cecil对部分ProtoMember构造参数返回null，因此额外记录原始attribute blob；此处未独立解码blob，不将null解释成缺少tag，也不按字段声明顺序猜wire编号。未发现这里的名单消息可以代替全服在线列表。

### 8.19 匹配等待、退出与观战入场回调

E-027新增61组原始托管IL回放，同时执行选定请求/响应的`Size/MarshalTo/Unmarshal`和`PbFunc`。UI、时间、配置、传输提交、地址适配和协程启动仍为离线边界。68个方法、166个消息类型、原始RoomType枚举和242个引用窗口保存到证据包；未修改官方程序集或旧归档。

| 通道 | 消息 | 已验证字段/入口 |
|---|---|---|
| Team11 | ReqJoinTeamGame | RoomId UInt32 field1、UserId UInt64 field2 |
| Team208 | ReqStartFGame | uncoop UInt32 field1、newbietype UInt32 field2；由ReqFreeWaitGame提交 |
| Team56 | ReqTeamWaitData | RoomType，由ReqTeamWaitGame提交 |
| Team59 | ReqReloadWaitData | RoomType，重载等待状态 |
| Team488 | ReqExitMatch | UserId UInt64 field1、RoomType UInt32 field2；实际MatchingBestShowPanel退出按钮发送 |
| Team167/168 | UGC2Start/StopMatching | ChapterID、GameUUID；Start消息还有默认GameVer=0，当前入口未赋值 |
| Room43 | ReqChangeWatcher | ToId UInt64 field1、可靠标志1；切换观战目标 |

`OnRetExitMatch`仅显示提示，不能据此推导服务端取消已成功或客户端队列被清空。UGC2Stop响应为null时忽略；非null时最终调用OpenPopPanel(panel0)，非零RetCode先显示错误提示。这些UI回调没有提供匹配取消/分配并发的服务器裁决证据。Room620～623的MatchRoom消息是另一组房间内初始化/进度/通知/结束注册，不能仅凭名称把它们当作Team匹配队列的完整状态机。

`IntoFRoomBack`的连接闭包以DateTime差检查响应年龄：29.999和30秒继续，30.001秒直接返回，尚未写Addr/Key。它是客户端回调期限，不能解释成服务器Key有效期。继续后写ServerIP/ LoginKey；curModel2的SetGameServer第二参数取RetIntoFRoom.NewSync，其他模型为true。`watchgame_tcp`开启时，curModel2的CheckRoomConnectedNet.use_udp取NewSync，其他模型仍为true；关闭该配置时默认use_udp=true。回放仅记录协程参数，不替代真实调度。ServerIP被作为连接的两份地址参数，不能声称这里使用了AddrAll。

连接成功闭包调用原始`MsgLogin`，默认opcode1/reliable1。ugcMap非null或RoomConnectType=1时取UGC版本，否则取Udp版本；始终赋UGCCodeVer和BgMusic。UGC测试地图额外赋UGCTestMap/UGCTestID。type1且UGCSystem.curMapBigVer=2改发opcode1511。ExtParam为SingleWatch或RoomType141/143的原始枚举名时调用ReadyGame_1v1GiftDuel，否则ReadyGame(false,true)。这些分支及原始枚举转换经过回放，但仍不证明登录成功后的服务端场景内容。

`RetStartGame`完整字段1..12为Address、Key、AddressAll、Delay、NewSync、CountDown、KCPAddr、RoomType、UGCBigVer、UGCMapID、UGCOfficial、IsEmu；strings为UTF-8 length-delimited，其余为varint。原始往返包含UInt64最大UGCMapID，写入末尾canary保持。请求零值省略、UInt32/UInt64端点也完成往返。ReqChangeWatcher重复field1取后值、未知varint/length字段跳过；tag0/错误wire type返回-2，值截断/过长返回-1。该结论限定在已执行schema，不能外推所有消息。

### 8.20 匹配响应消费者与观战目标更新

E-028补充40个托管方法、38个schema、541个直接引用窗口和6个通道注册点。41组原始IL回放与28组原始ARM64解析回放通过，共69组；没有新连接官方服务，也没有修改E-026/E-027归档。托管程序集身份/引用保存在提取结果，原生样本复用E-010/E-021已记录的身份和静态捕获。

| 通道 | 响应 | 已恢复的消费者 |
|---|---|---|
| Team74 | RetMatchInfo | 非null时缓存matchinfo并展示MatchingReadyMateUIPanel |
| Team76 | RetMatchInfo4 | 清isInNewBieTeam；IsWarmGame且ModeReadyConfig存在时展示GameReadyPanel，否则MatchingBestShowPanel |
| Team78 | RetUpdateMatchUserNum4 | UserNum/Model/TeamType/TotalNum为fields1..4；非null时更新MatchingBestShowPanel |
| Team488 | RetExitMatch | RoomType为field1；回调只显示提示67196，持续1秒，不存储取消终态 |
| Room223 | RetTLifeNoticeWatch | MemId/Cd/AutoCd/Kick为fields1..4；原生更新观战目标，托管更新当前显示玩家 |
| Room405 | RetPartnerNoticeWatch | MemId/Cd/ZoneRatio为fields1..3；原生更新目标和比例，托管静态IL更新视野比例 |

`ViewPlayerItem::ItemClick`先过滤无用户、已经在看的用户、不在PlayerDic的用户和isRobot用户。PlayerInGame页面21发送可靠Room43，保持现有SelfPlayerID；ViewerInGame页面22通常重新走LoginWatchFriend/model2入场，RoomType21例外为本地切换SelfPlayerID和PlayerBase.SelfPlayer。其他页面不提交。这三条路径经过回放，不可合并成“点击即完成网络切换”。这里的SelfPlayerID参与观察对象/表现选择，不能直接拿来作为自建账号身份或控制权限。

原生`SceneMgr::msgParse`在223/405分支先把原包PushMsg到manager+408，然后检查Scene指针并执行原始Unmarshal。存在Scene且解析成功才以STLR写scene+504目标ID；405同时写scene+512的ZoneRatio。28组回放覆盖有效、UInt64最大值、空包、重复目标、tag错误、截断、wire类型错误及有无Scene。空payload解析成功，目标变为0，405比例也变为0；重复MemId保留最后值；错误包保持原生旧目标，但仍入队。回放仅记录队列提交，不调度实际消费者，也没有执行完整托管错误包处理。

已归档的`UpdateSyncMsg`静态汇编在0xc50c0使用LDAR读取scene+504。随后查找目标Player，复制位置/视野相关存储到observer Player，可按scene+512调整边界，再调用UpdateViewPlayers/GetSceneMsg。这一段本轮只做静态关联，没有把其视野字段复制或完整连续帧回放标记为已执行。更不能据此认定每个Room43都会收到223/405：这些是按玩法注册的通知，Room43到具体响应的服务端关联仍未知。

托管TLife通知先调用cleanRoomInGame，再写SelfPlayerID、清位置列表，随后直接索引PlayerDic。目标缺失的离线样例到达字典异常边界，未继续AddRecord。Immortal通知则先ContainsKey，缺失时保持旧目标。这是客户端不同消费者的差异，不是生产环境异常概率。Partner的`viewscale=ZoneRatio*0.01`、`curviewscale=0.6`来自原始IL，当前静态确认，没有运行浮点/死亡UI分支。四个简单响应schema执行了原始字节往返；复杂RetMatchInfo4列表serializer仅保存IL，没有声称完整字节回放。

匹配74/76/78信息、488退出提示、实时房间入场及观战通知是不同边界。客户端这些回调不能恢复服务端取消与分配的裁决、权限验证或新目标基线提交。

### 8.21 原始同步worker、溢出队列和观战输出（E-029）

E-029补齐此前只静态关联的worker消费和观战视野。`network_worker_replay.py`执行原始ARM64的`msgParse/PushMsg/SyncMsgLoop/UpdateSyncMsg/ExecSyncMsg/Scene::Update`；11组队列和6组视野回放全部通过。IDA保留10个关键函数的完整汇编、反编译、调用/xref/字段记录，函数字节逐一匹配同一runtime样本。7个文件、19项依赖和2个主机工具身份已归档，manifest SHA256为`780db162c4e31d6dbb4d02c27db64569aa2d61e4944bd37f00b8a6385c2bbdd0`。

`msgParse`的opcode100锁manager+672，向manager+584队列PushMsg，再通知manager+712。`SyncMsgLoop`入口release-store清manager+576停止标记，使用等待和ready字节manager+24门控。队列是512个32字节槽，read/write在manager+656/+664；原代码识别libc++短/长字符串，调用UpdateSyncMsg后清字符串长度/首字节和槽ready，再以`(index+1)&0x1ff`推进。已覆盖短/长、同包多帧、独立连续包、空队列、ready关闭、停止前/一条后、511→0回绕和gap路径。gap样例的关闭后停止由fixture明确写入，不能反推官方close会自动设置stop。

513包样例留下512个ring槽和1条overflow。worker先消费至frame635，ring清空但overflow仍为1；下一次PushMsg调用ChkTmpBufList，先提升frame636再入队637，后续worker消费到637。worker主循环不调用ChkTmpBufList，溢出采用可扩展deque。因此“512槽”不是全路径内存上限，也不能假定worker在没有下一次生产者提交时会主动提升overflow。

两名玩家通过原始ReInit创建；场景自身Update先计算视野，然后原始UpdateSyncMsg acquire-load scene+504查目标。目标存在时复制Player+112/+120/+128及+136..+160字段；ZoneRatio非0时按Q20比例`floor(ratio*2^20/100)`缩放目标范围，围绕复制的位置重算边界，再执行UpdateViewPlayers。ratio0直接保留目标边界，100保持目标大小，150扩大。目标不存在或0时跳过复制，检查的是同一帧模拟结束后的字段未改，不代表相机停留在上帧。该复制不转移球所属或控制权。

视野复制在pending输出检查前发生。占用的4字节输出保持原样，模拟继续，但不执行GetSceneMsg/ResetSceneMsg；空闲路径真实执行这两个函数和MsgSceneToStruct，生成20250702格式标记、6集合和index217，记录完整字节并检查输出canary。`UdpRecvSceneMsg`停止状态直接返回-6、保留pending长度；fixture切换活动状态后读出返回0、字节一致并清长度，再读为空返回-6。占用样例读出后下一帧125恢复生成351字节输出。目标缺失/0的本地输出307字节；这些大小只属于当前合成场景，不是固定协议长度。

时间、互斥、条件等待/通知、内存和transport是明确adapter；停止时机是确定性调度，affinity和feed调度关闭。视野fixture直接设置target/ratio，没有声称跑通Room43→服务端授权→新基线→远程连续帧。真实OS并发、订阅代次和Unity渲染仍是边界。

### 8.22 校验请求与解析失败后的恢复边界（E-030）

E-030新增16组原始ARM64回放，以及覆盖整个当前托管模块的恢复相关名称/直接引用检索。归档9个文件、22项依赖和3项主机工具身份，manifest SHA256为`ecace37d25a6b2c3680eacbdab446105b2a6654e7cfc9a4f1b641e46a7d757db`。12个native字节区间匹配原始样本；其中4个关键函数有IDA反编译，8个ReqCheckSyncData符号别名因数据库没有函数定义，保存ELF符号长度范围内的Capstone反汇编，不伪造伪代码。

内层opcode108不解析payload。空、任意文本和错误protobuf载荷都触发同一frame123状态的原始MD5，之后推进124并发送RetCheckSyncData，再清pending。ReqCheckSyncData原生Size/MarshalTo返回0，Unmarshal对选定任意输入也返回0；托管schema同样无字段。它不能携带“服务端比较通过/失败”结果。外层opcode108/101经msgParse只入普通队列，选定样例没有执行同步、校验或基线初始化；不要把内层控制消息与外层同编号消息混为一条路径。

错误处理存在明确差异：空外层100可以成功且不推进帧；错误外层100或内层101令ExecSyncMsg失败，manager走transport close边界。错误内层106/109的schema则被跳过，合法外层帧仍推进124。内层106有效载荷直接设置max food/wheel和安全范围，输入坐标/半径使用精确`10485`系数。

同一frame124中先有效106、后错误101时，106的配置和安全范围已改变，frame仍为123，并触发close。因此不能把单帧原生执行概括成“全部成功才原子提交”。frame125包含基线也不能越过frame123的连续性门：检测gap后没有再次执行ReInit。这些是局部原函数回放，关闭后服务器如何回复、重连如何清理或是否重发基线尚无证据。

托管扫描记录38217个类型、256349个有方法体的方法、8046768条IL指令；显式检索CheckSync/SyncError/SyncFail/Resync/ReSync/RetInitSyncData/ReqInitSyncData/RetSetSceneData/RetRemoveBalls，保留8个类型、273个引用窗口和6个RoomSocket/NetUdpClient接收/更新/重连方法。CheckSyncData的12条直接成员引用都在serializer内部；与同源直接注册清单比对，没有外部直接引用或直接注册。该检索的否定结论只覆盖当前模块直接IL和模式，不能排除Lua、反射、其他模块、native或服务端的错误处理。接收/重连方法本轮仅静态捕获，未冒充端到端自动恢复测试。

所有内部消息长度都完整，错误样例只破坏schema payload；不据此声称已验证内层长度越界、真实并发或生产网络。服务端checksum比较、错误结果、补帧和新基线仍须自建定义或取得额外证据。

### 8.23 未读输出后的移动与质量恢复（E-032）

本轮继续执行原始ARM64的`UpdateSyncMsg/ExecSyncMsg/Scene::Update/SetBallScores/GetSceneMsg/MsgSceneToStruct/ResetSceneMsg/UdpRecvSceneMsg`，新增3组延迟消费者回放。先在frame124生成未读输出，再输入连续帧；此时旧输出字节保持完全一致，`GetSceneMsg`调用次数不增加，模拟中的坐标或质量仍然变化。读走旧输出后，在下一帧生成当前投影。

| 场景 | 未读期间的输入 | 恢复输出 | 球101的dirty字节177/178 |
|---|---|---|---|
| 连续移动 | frames125～127，slot7、move、力度100、方向90 | frame128，79字节，2条当前move | 1/0 → 0/0 |
| 两次质量修改 | +640、+320，原始累计`1048*960` Q20 raw | frame127，87字节，球101只有1条score=30095 | 1/1 → 0/0 |
| 质量增加再撤回 | +640、-640，质量回到原始300 Q20 | frame127，87字节，仍输出1条score=30000 | 1/1 → 0/0 |

score是本地输出的绝对值，不能与内部107的有符号质量增量混同。第三例说明dirty由处理过修改保留，不等于仅比较最终值。输出生成后再清dirty；时间delta30来自合成时钟，不能当作真机耗时或RTT。此处证明客户端内部展示背压，不证明官方服务器只广播最终坐标，也不证明可以丢弃吞噬/新增/删除事件。

从原始托管IL进一步核对`GetCahcheScene/MsgBall/BallEat/CachMove/BallScore`：五个helper都先`ConcurrentQueue.TryDequeue`，失败才`newobj`。`NewSceneParse2`先清六个列表，再使用缓存helper解析。E-032保存完整六个方法及原始行号；这是静态对象获取路径，不是完整回收生命周期或零分配的证明。我们当前复制客户端的clone、字典、排序、摘要分配仍需手机实测后优化。

新增[离线解码脚本](../work/decode_official_scene.py)显式选择`sync`应用缓冲或`local`原生到Unity输出；不猜UDP/TCP外层。应用号100含重复MsgFrame与独立field2；每帧含frame、操作bytes和内部消息bytes。内部头是u24LE长度+u16LE号。`local`只支持标记20250702：六集合按adds44、scores8、moves20、eats8、removes4、ownerballs4字节记录解码，尾为index:u8/delta:u16LE；没有frame字段。独立解码6条旧归档原函数输出和本轮输出通过；4条坏local/6条坏sync被工具拒绝，此拒绝策略不冒充官方错误处理。

E-032完整记录见[证据](../work/network_protocol_case/evidence/E-032.md)，F-071～F-073/P-030见[结构化结论](../work/network_protocol_case/report/case-handoff.md)。归档4文件、21依赖和Python工具身份，30项哈希检查通过；manifest SHA256为`16ee08ff5dee01c811643d76f4ad64aba5c4a6cf59e4e006b5ba4f5f3228f0c4`。继续复用原IDA/IL捕获，没有声称本轮重新提取二进制或访问官方服务器。

```powershell
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/decode_official_scene.py --kind sync --hex 64000a06087c1202076010d901
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_output_resume_replay.py --out E:/ballofball/work/network_output_resume_rerun.json
& E:/ballofball/work/archive_network_output_resume.ps1 -VerifyOnly
```

第一条可直接解出frame124、playerIndex7、split+feed及field2=217。完整本地hex保存在回放JSON的`cases[].resumed_hex`，用`--kind local --hex`解码。实网wire、服务端输入执行ACK、hash比较与恢复响应仍是未知。

### 8.24 积压期间的分身、吐球和实体生命周期（E-033）

E-032证明最新移动/绝对质量可以在展示恢复后输出，未覆盖完整生命周期。本轮新增10组原始ARM64回放，先在frame124留下真实未读输出，随后执行连续帧的分身、吐球、内层104新增彩豆或107删除。旧输出始终字节相同，`GetSceneMsg`次数保持不变；读走旧输出后，下一帧输出积压期间的生命周期记录。再次读走并推进一帧，选定场景不重复输出`adds/eats/removes`；六个玩家输出集合已被`ResetSceneMsg`清空。

| 场景 | 恢复后的关键记录 | 证据边界 |
|---|---|---|
| 一次分身 | type1球9001/9002，own1001，preid101/102 | 出生记录保存父球身份 |
| 两个连续分身帧 | 六条出生，preid依次101/102/101/102/9001/9002 | 多次出生未合并成最后一条 |
| 三个连续吐球帧 | 六条type4出生；9001/9003同时在removes | 分集合输出，不是全局时间排序 |
| 已显示球102删除 | removes102，当前ownerballs不再含102 | 107测试使用danger+delete |
| 新分身9001未读前删除 | adds9001及removes9001同时存在 | 不能只投影存活对象而忽略已保留出生 |
| 彩豆18,10新增 | type2 add9001，仍存活 | 可见范围内选定位置 |
| 彩豆10,10新增后消失 | type2 add9001和remove9001 | 本轮未推导彩豆服务端质量裁决 |
| 自球102合入101 | eats(source101,target102)、remove102、score101=40000、ownerballs仅101 | 明确写入接触坐标并直接调用原函数；未测试自然冷却 |

split+feed同帧也执行：输出两条分身出生和四条吐球出生，若干吐球ID同时被删除。分身出生缓存位于玩家adds集合，食物/吐球生命周期也有cell缓存；玩家adds计数为0并不意味着场景没有待输出出生。输出的各个集合不能当作逐事件时间线，例如三次吐球的add顺序为9001/9003/9005/9002/9004/9006。

原始`GameCoreCenter.NewUpdateScene` IL补上消费者依据。选定生命周期调用顺序为`PreAddBall → MoveBall → EatBall → PreRemoveBall → UpdateBallScore`，更早会设置ownerballs，期间还存在rotation/scale等非主球阶段。`PreRemoveBall`先查询`PreAddBallDic`，找到时从对应`PreAddBallList`和总字典删除后立即返回；否则查询已创建的`BallDic`，或移除食物。这样同批出生/删除可以取消尚未创建的表现对象。这里是原始IL静态观察，不声称已经真机执行、零分配或完整对象池归还验证。

本轮重新打开本地IDA库并保存GetSceneMsg完整反编译、ResetSceneMsg/removeBall/food schema/AddFood结果。`EatSelfBall`反编译失败，IDA disasm还跳过未定义字节，因此另从原始524字节符号范围完整反汇编131条ARM64指令，保留失败原文。5段新读IDA字节与冻结运行库一致。原始导入/导出来源沿用E-002；没有以失效反编译输出补造代码。

脚本及原始hex见[回放](../work/network_lifecycle_resume_replay.py)和[结果](../work/network_lifecycle_resume_replay.json)。[E-033](../work/network_protocol_case/evidence/E-033.md)连接F-074～F-076/P-031。15归档文件、25依赖、2工具身份，57项哈希核验通过；manifest SHA256为`a72a169d0dc6d365a53d9d835c452a8d96ca2bdf116755347535cdc6d34437d5`。

```powershell
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_lifecycle_resume_replay.py --out E:/ballofball/work/network_lifecycle_resume_rerun.json
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_lifecycle_static.py --out E:/ballofball/work/network_lifecycle_static_rerun.json
& E:/ballofball/work/archive_network_lifecycle.ps1 -VerifyOnly
```

本节限定客户端内部native到Unity的输出。外部内存、锁、时钟和transport回调仍是离线适配器；贴合合球是显式几何夹具。官方服务器AOI、敌球吞噬授权、事件可靠投递、输入执行ACK、自动合球冷却和Android渲染继续保留未知。

### 8.25 托管消息缓存归还与引用生命周期（E-034）

本轮复用E-001/E-003的不可变托管IL，核验两份原始捕获SHA256后提取十五个完整方法及原始行号。新增脚本对六个方法检查普通控制流的返回路径，逐一探索条件分支；此过程不执行官方托管方法，也不模拟异常、外部调用或判断条件的可达性。

| 方法 | 原始IL中的归还/返回位置 | 限定结论 |
|---|---|---|
| `MoveBall` | `CachMove.Enqueue`在IL_0169，正常返回IL_016e | 已创建、待创建、找不到ID的分支均汇入末尾归还；异常未建模 |
| `UpdateBallScore` | `CachScore.Enqueue`在IL_007f，正常返回IL_0084 | 更新现有/待创建球或找不到ID后归还记录 |
| `UpdatePredict` | `CachScene.Enqueue`在IL_0044 | 移动处理之后归还场景；不证明被调用方不保留记录 |
| `NewUpdateScene` | IL_02b8读取`IsFrameSync`，IL_02c6归还场景 | 同一正常返回点有归还与跳过归还两条路径 |
| `EatBall` | 动画分支先`FlyQueue.Enqueue`，IL_0551直接返回；尾部IL_05b6才归还`CachEat` | 动画分支跳过本方法末尾的归还；不能据此声称全局泄漏或没有其他归还机制 |
| `ClearCacheSceneDataQueue` | 重置`IsFrameSync`并`CacheDataQ.Clear` | 本方法没有逐个取出场景并归还的循环 |

五个解析缓存helper仍是`TryDequeue`成功复用、失败`newobj`。`NewSceneParse2`先清空六个列表，包含`ownerballs`；`NewUpdateScene`则把`ownerballs`列表直接赋给`PlayerBase.BallIDList`。因此完整优化设计还必须核对引用在下一次解析复用前的有效期；目前没有真实线程调度或更广泛消费者证据，不能将这一赋值推导为已发生竞态。

此结果细化8.23的“完整回收未确认”：选定移动/质量/预测方法已经找到归还位置，但`MsgBall`被表现对象和待创建结构保留多久、异常/退出/动画如何释放、全模块其他归还路径及手机分配量仍未知。静态对象池不能直接证明零GC或解释实际掉帧。

[脚本](../work/network_managed_pool_static.py)和[结果](../work/network_managed_pool_static.json)连接[E-034](../work/network_protocol_case/evidence/E-034.md)、F-077/F-078及P-032。两次运行JSON SHA256均为`24160b10aa6cdb10942ff9b7ccc61fb9d2408d803cb198d4164ffbfbb4ca68dc`。归档3文件、2项原始IL依赖、1项Python身份，9项哈希检查通过；manifest SHA256为`d875201bfb43bb4fac9bdff050c8217b1f5d4c3e61f19d94d17fd8e98e10d15f`。

```powershell
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_managed_pool_static.py --out E:/ballofball/work/network_managed_pool_static_rerun.json
& E:/ballofball/work/archive_network_managed_pool.ps1 -VerifyOnly
```

### 8.26 自建大基线分块实现（E-036）

E-036属于自建工程验证，不是官方客户端或官方服务端证据。共享 schema 在`Envelope`中新增字段21 `BaselineBegin`和字段22 `BaselineChunk`。服务端保留单个 WebSocket envelope 256 KiB 上限；当完整`SceneBaseline`超过该上限时，按64 KiB切块，携带块数、总字节数和原始基线SHA-256，完整装配上限为2 MiB。小基线仍走原有单包路径。

Unity `RoomConnection`在主线程装配分块，拒绝空块、重复索引、越界索引、超过64 KiB的块、总量超过2 MiB、声明总字节数与实际装配字节数不一致和摘要不匹配；未收齐时不触碰`ReplicatedScene`，收齐并解析成功后才一次性提交。半包超过5秒会清理暂存状态并关闭连接，避免只收到`BaselineBegin`后无限等待。服务端和客户端发送/接收队列仍受字节预算限制。

现有独立客户端fixture生成277299字节基线并组装为5块，同时验证伪造`TotalBytes`时拒绝，输出`BASELINE_CHUNK_CHECKS PASS bytes=277299 chunks=5`。完整服务端验证输出`BALL_NETWORK_SERVER_VERIFY PASS`；更新后的Windows构建和Android ARM64 IL2CPP构建均通过，真机应用烟测输出`BALL_NETWORK_APPLICATION_SMOKE PASSED processed=77`（此前同流程为79）。这些结果证明自建协议实现及本机链路，不证明官方分块格式、TLS/WSS、公网弱网、自然大房间基线或高负载容量。

### 8.27 自建增量超限回退（E-037）

E-037属于自建工程验证，不是官方客户端或官方服务端证据。`RoomActor.Publish`现在先构造完整`SceneDelta` envelope并计算编码大小，再把它标记为该订阅的待确认状态。若大小超过`Peer.MaxEnvelopeBytes`的256 KiB上限，服务端直接开启新的基线流程，由已有的64 KiB分块、2 MiB总量和SHA-256校验路径发送；不会把超大的delta交给`Peer.Send`后再以输出队列错误断开玩家。

完整`server/Verify.ps1`通过，新增预算fixture输出`DELTA_BUDGET_CHECKS PASS small_bytes=24 oversized_bytes=277247`，并覆盖C#领域检查、分块检查、Node业务测试和真实C#房间集成测试。预算分支已经直接验证；仍需800+实体、多分身同时吐球和弱网场景验证自然回退频率、带宽和手机帧时间。

### 8.28 自建每tick共享世界快照（E-038）

E-038属于自建工程验证。`SceneReplication.CaptureWorld`在权威模拟tick完成后一次性构造量化实体记录、玩家记录和每个玩家的视野边界；`RoomActor`按模拟tick缓存这份不可变快照，多个订阅只进行AOI筛选、排序和hash。两个观察席位的缓存/非缓存投影hash与实体数量完全一致。

50玩家、2850彩豆、8轮×50订阅的Windows CoreCLR基准输出`WORLD_SNAPSHOT_BENCH PASS fresh_ms=138.36 shared_ms=59.98 entities=2908`。这证明减少了房间服务端重复编码工作，但不等同Android帧率、网络带宽或生产容量结果；真实高实体场景还需空间索引、弱网和手机测量。

## 9. 心跳、连接保活与 ping

### 9.1 房间心跳

`NetworkUpdater.HeartPackUpdate` 在房间登录成功且当前时间达到 `SendHeartTime` 时调用 `SendClientHeartBeat`。后者发送：

```text
RoomSocket.Send(opcode=16, NetworkUpdater.heartbeat, needId=true)
```

发送后调用 `RoomSocket.setSendHeartTime()`，下一次发送时间为 `realtimeSinceStartup + 3.0s`。

`ClientHeartBeat` 有两个UTF-8字符串：field1 `Seq`（tag10）、field2 `Args`（tag18），空字符串不写。opcode16在主房间注册为同一类型并进入 `OnMsgClientHeartBeat`；该回调仅调用 `BugReportTool.AddGet(Time.time)` 和 `GetHeart()`，没有读取Seq/Args。可以确认双向客户端绑定和指标用途，不能据此声称服务器逐字回显或将Seq解释成传输序号。

### 9.2 `ReqHeartBeat` 不可混同

`usercmd.ReqHeartBeat` 是空消息，组队入口 `NetManagerTeamInit` 直接注册候选为opcode10，和主房间opcode16不同。`OnSendREqHeartBeat` 还出现约20秒重连相关时间和约15秒下一次响应时间，具体生命周期仍需恢复。这里必须按通道分开。

### 9.3 地址 ping

`PingNet`：

- 地址按 `/` 分割，再按 `_` 取第一个部分构造 `AddressInfo`。
- ping 最小间隔约 2.5 秒。
- 单次 ping 超时约 0.5 秒。
- ping 包首字节为 `EchoFlag=8`，后续写入 UInt32 时钟。
- `GetBest()` 当前托管实现直接返回地址列表第一个元素，不能声称已按最低 ping 排序。

## 10. 团战和 AI 证据边界

### 10.1 团战容量

现有托管证据显示：

- `GameDefine.get_CreatRoomTeamCount()` 的无配置默认值为 8，可被 `CreatRoomTeamCount` 覆盖。
- `NewTeamPlayReadyUIPanel.get_MemberCount()` 普通玩法返回 5；`MType == 10` 的特殊玩法返回 2。
- 这些代码不能证明所有玩法固定为 10 队。

用户截图对应的本地团战入口可以采用 10 队、每队 5 人，但这属于本地产品规则，不能写成官方全局协议常量。

### 10.2 AI

托管层确实有：

- `usercmd.MsgPlayer.IsRobot`
- `NetworkUpdater.ReqInitAiRobots`
- `NetworkUpdater.ReqAddAiRobots`
- `NotifyAIArmyState`
- `NotifyAIArmyNotice`
- `GameCoreCenter.UpdateAIArmyStateInfo`

`libqcore.so` 导出符号包含场景、移动、吐球、分身、吞噬和消息序列化入口，但当前导出符号和字符串中没有 `Robot`、`Bot`、`AI` 或团队决策函数。现有证据更支持“客户端展示机器人身份/军团状态，行为决策由服务器计算，再通过玩家/球体移动消息下发”的判断；这仍是有边界推断，不能声称恢复了官方 AI 行为树。

## 11. 对自建服务器的架构建议

以下是依据已确认行为整理的实现边界，不是官方 wire protocol 的声称复刻：

### 11.1 分层

```text
Gateway/API
  - 登录、账号、房间匹配、配置、版本
  - 请求 ID、回调、push

Room service
  - 房间生命周期和玩家连接
  - UDP 优先，TCP fallback
  - 输入批处理、心跳、断线重连

Authoritative simulation
  - 固定 tick
  - 球体移动、吐球、分身、吞噬、刺、质量
  - 服务器裁决，客户端不能提交结果

Replication
  - 初始状态和连续 server frame
  - 紧凑操作与场景更正事件
  - 操作确认和一致性检查
  - AOI/dirty 的设计须区分服务端裁剪与客户端输出裁剪

Client presentation
  - 可重复执行的客户端模拟、输入预测和服务器更正
  - 可见增量输出和有界缓存/背压
  - 插值、吞噬/增删球平滑
```

### 11.2 第一版协议应明确的字段

即使不兼容官方字节格式，自建协议也应保留官方已经暴露出的语义：

- `roomId/playerId/ballId`。
- `frame` 或单调递增的 server tick。
- 输入序号、客户端时间、方向/力度、吐球/分身/复活操作。
- `adds/score/removes/eats/moves` 分组。
- 质量、位置、方向和皮肤/名字属性的更新边界。
- 快照确认号、最近已处理输入号和重连后的完整快照请求。

UDP 输入可按官方 `UserOpt` 在一个更新窗口合并普通动作，复活保持单独优先级。官方主玩法已确认使用独立操作索引和可靠传输序号；自建协议仍需明确房间代次、输入序号、最近处理输入号和幂等规则，不能把传输 ACK 当成服务器已执行动作的确认。

### 11.3 可靠性策略

建议将消息分为：

- **可靠事件**：登录、加入/离开、分身、吞噬、复活、质量变更、完整快照。
- **可丢弃状态**：高频移动、方向、视野内非关键位置。
- **心跳/确认**：单独通道，携带 server frame 和最近输入号。

这是自建架构建议。官方主玩法的紧凑输入包本身可靠发送，接收端同时有可靠、有序/可丢弃类型；应分别设计输入可靠性、关键事件可靠性和状态新旧判定。分身/吐球必须幂等，旧移动方向应能被更新方向覆盖，避免可靠队列积压造成陈旧操作延迟。可选用成熟传输实现，但不能把选型参数写成官方事实。

设计时还需将 `transportSequence`、`inputSequence`、`serverTick` 和 `snapshotBaseline` 分开；官方的16位传输序号、1字节操作索引、场景uint32 frame、本地格式标记20250702和100微秒耗时用途不同。连续可重放帧必须保序且可靠，不能把其中的move操作当作可随意丢弃的坐标状态；可丢弃状态策略仅适用于额外快照/展示通道。客户端缓存、插值和预测必须在transport重排后工作，重连/完整初始化建立新基线；服务器权威仍是自建设计要求，不是从未取得的server代码中得出的结论。

### 11.4 输入确认和预测的边界

自建架构应单独定义输入执行确认，不能复用官方短操作索引统计作为完整确认规则。建议输入包含房间代次和单调序号，由服务器在完成该帧裁决后返回明确的已执行序号；分身/吐球的去重状态与传输ACK各自维护。延迟指标拆为网络往返、发送至执行确认、native执行耗时和主线程展示等待，用单调时钟记录。

客户端预测应作为可协商能力：记录基线frame/房间代次，重连时清理预测输入历史和旧展示结果，随后从新的权威基线恢复。预测输出只服务展示，分身、吞噬、质量与复活的结果以权威场景事件为准。这里是自建设计建议；官方接口启用条件、权威更正与回滚算法仍未恢复。

### 11.5 重连状态与取消顺序

以下是依据4.4～4.6提出的自建设计，字段名称和恢复协议并非官方已恢复字段：

1. 每次连接尝试分配`connectionAttemptId`，只有当前尝试可以改变状态；超时和失败回调进入同一状态机，由它设置下一次deadline，使用单调时钟。
2. 旧连接先停止接受/提交新任务，撤销回调入口，唤醒并等待收发/场景工作线程退出，再归还消息、可靠队列、场景池和缓冲。停止操作要幂等，不能在持锁时等待可能需要同一锁的线程。
3. 每个房间会话使用`roomEpoch`，基线具有`baselineId`和`serverTick`。收到完整、验证通过的基线之前，不消费增量；所有输入、事件和预测结果都携带或绑定当前代次。
4. 明确断线输入策略：移动取最新方向；分身/吐球等事件按唯一序号去重，已执行事件不能因重发再执行。只有服务器明确确认的`executedInputSequence`能裁掉输入历史，transportACK不能替代它。
5. 新基线落地后重建客户端模拟/展示，清旧预测历史和插值窗口；记录连接耗时、基线下载、追帧深度、重传积压和展示延迟。缓存可复用，但复用必须发生在旧拥有者退出之后。

这些要求是后续协议设计约束，目前没有写服务器或Unity联机代码，也没有把官方的timeout标志覆盖当作需要照搬的规则。

E-015补充两条设计约束：连接状态分为transport-ready、登录成功、权威基线可用，只有最后阶段才能恢复玩法输入；TCP由单一writer持有帧buffer和发送offset，完整写完才出队，并按连接尝试管理取消及背压。这是自建设计建议。官方业务确实有独立LoginOk检查，但本轮没有恢复服务端baseline-ready确认字段，也没有把其丢弃Send返回值的行为作为实现要求。

### 11.6 可选多路径与逻辑会话分离

依据E-016，自建架构可以把socket/网络句柄/质量采样/切换迟滞作为可选路由策略，可靠段、ACK、操作去重仍属于一个逻辑会话。首次发送、重传和多路副本分别计数；多路副本不得变成两个分身/吐球事件。链路切换不应自动重置输入序号或场景基线，是否重新鉴权由明确的会话协议决定。

用户偏好、双路径可用、当前active和实际绑定成功应分别展示/记录；用单调时钟和显式句柄generation，避免读后清零的发布竞态。这是自建建议。官方阈值来自客户端样本，但它的系统路由与服务端去重/鉴权仍未恢复，第一版是否开启双路径及参数不能据离线fixture直接定为官方完整策略。

### 11.7 TCP 发送与帧边界

依据E-015/E-017，自建传输应记录当前待发buffer和offset，只在待发数据为空时等待新入队；短写后的续发不能依赖下一次业务动作。系统返回可重试错误时等待socket可写或有上限的重试调度，取消时明确选择丢弃或排空，避免停止后仍从普通发送分支续发。此为自建建议，未伪装成官方实现。

把封包长度、解压后长度、最小业务头和总队列字节数分别限额，先验证帧再解析opcode。官方的1 MiB接收cap只约束压缩前task body；E-018的包装门也未见独立解压cap，需增加输出/扩容次数/codec处理耗时预算，校验减法前的最小opcode长度，避免长度下溢。网关原生TCP与房间托管TCP使用不同路径，兼容适配应分别测试，不能只用一种成功fixture替代全部链路。

接收callback应明确数据所有权：同步解析后返回，或者复制到有界自有队列，禁止保存回调的局部指针引用。连接失败时由单一拥有者关闭并释放socket，换新连接尝试对象/代次或显式完整复位，不能默认复用消耗过的连接门；Start失败的资源同样要清理。退出按取消、唤醒、线程停止、释放资源的顺序实现，并独立测试迟到回调。这些是依据E-018提出的自建设计约束，不是官方服务器代码结论。

E-019补充：UDP尝试、TCP fallback和业务登录应使用显式状态及同一attempt代次；成功/取消/失败分别定义指针拥有者和ready复位，不能只凭一字节ready判断新连接成功。等待预算以单调deadline管理，记录connect耗时与poll/scheduler耗时；官方原生请求5.05秒休眠和托管3秒门是不同路径的观察，第一版参数需在自有网络条件下验证。

### 11.8 基线恢复的对象拥有者和提交顺序

依据E-020，自建方案应先在独立场景中验证并构建基线：玩家ID/SId唯一性、分身ID唯一性、对象所属玩家、有效坐标和对象总预算都明确检查。所属依赖先建立，再登记空间索引、显示状态和连续帧起点，全部完成后由单一拥有者提交新的场景代次；失败时释放未提交场景，旧代次的输入/增量不能写入新对象池。

完整快照、部分补充和空集合语义需要在协议中明确。完整快照的空集合意味着该类对象为空；部分补充可以不出现该类集合，但必须有显式消息类型或字段语义。重复完整快照通过baseline ID判断重复或替换，不能逐项new后依赖SortList拒绝来实现幂等。对象池归还归属必须覆盖玩家拒绝及嵌套分身失败，池容量与玩法分身上限分别设置。这是自建设计建议，官方上层reset生命周期尚未完整恢复。

初始生成可单独指定种子、地图/配置版本和初始ID状态，但只用种子不足以证明客户端与服务端全程一致；完整快照需包含实际运动/合球元数据，基线后以已确认的server frame接连续操作。不要把`Init`与`ReInit`的函数名映射成两种网络消息而省略实际调用者和IsInit分发证据。

### 11.9 基线启用、逐帧提交与模拟裁决边界

依据E-021，自建方案应把连接成功、业务登录成功、基线就绪三个阶段显式区分。失败登录不得激活新的玩法状态；新基线先验证房间代次和所属关系，再由一个场景拥有者提交。连续增量必须绑定该代次和基线起点；旧frame连续性检查与完整基线替换分别设计，不能将携带基线的包自动视为可以跨越任意跳帧。

选择逐帧提交时，要返回或记录最后成功的`serverTick`，发生包中后续帧错误时从明确已提交点恢复，避免重播前面合法帧的分身/吐球。完整基线提交可以采用独立构建后一次替换；它与多帧批次是否事务化是不同决定。这些是自建设计，官方客户端用例只证实已有合法前缀不回滚。

复用存储和复用场景状态应有不同接口。对象池容量可复用，玩家/实体列表、ID映射、计数、frame/time、待输出增量、预测输入和句柄代次必须有明确复位契约；E-021的普通刺计数保留说明只调用清对象函数不足以证明完整reset。客户端食物移除可以服务预测/展示，权威质量、吞噬、分身和复活仍由服务器事件裁决并确认。此为后续架构约束，目前没有实现服务器或Unity联机。

### 11.10 属性与配置更新的协议约束

依据E-022，自建协议应把全量快照中的Q20质量/运动字段与增量属性消息分开定义。属性更新需要携带玩家ID并按服务器认可的属性键校验；未知玩家更新应被忽略或显式报告，不能创建隐式玩家。对于同一批次的重复键，服务器必须提前确定是“最后值覆盖”还是“第一次值生效”，客户端原生实现本身存在专用字段最后值与辅助树第一次值并存的差异，不能直接把它当作通用覆盖规则。

轮盘/配置表应区分缺失、零值和已存在的零值；客户端`GetWheelProps`以0表示缺失，也可能与合法零值相同，因此自建协议需要额外的存在性语义。若需要可重复回放，配置更新应带版本或批次序号，并在房间代次切换时整体替换或明确保留规则。上述是基于客户端边界提出的自建约束，未声称恢复服务端属性授权或发送时序。

### 11.11 分数增量去重与实体删除阶段

依据E-023，自建协议必须显式区分绝对质量快照与有符号分数增量，并定义单位、范围、所属实体与房间代次。官方客户端应用函数再次收到同一增量会再次累加，故自建帧/事件去重需要在应用前完成；传输收到ACK不等于业务事件只执行一次。恢复时以最后已提交serverTick/baseline ID决定补帧或替换基线，不能将丢失的加减质量事件默认为可以覆盖坐标后继续。

删除应有确定的阶段：实体退出可交互集合、产生一次删除事件、结束本帧对该对象的引用、最后回收存储。玩家球与刺的官方路径不同，不能共用未经验证的偏移和生命周期假设。由危险区减重衍生的吐球必须由服务器裁决且附属到同一事件/帧，客户端重播不得重复生成；具体实现是后续自有协议设计，非本轮恢复的官方服务端代码。

### 11.12 Node.js服务边界与准备实现的功能

Node.js/TypeScript适用于账号登录注册、房间创建/列表、匹配队列、在线状态和观战票据；HTTP负责查询和命令，推送连接负责大厅变更。账号数据落持久存储，在线状态按连接租约/代次维护，不用房间实时实体列表直接充当全站在线列表。这里只确定职责，框架、存储和实现均尚未冻结。

实时房间模拟与大厅API隔离进程，由一个房间拥有者推进固定tick、裁决输入和发布有界增量。初期可以评估Node.js独立worker/进程，但不得让一个API事件循环承担全部房间物理、压缩和数据库调用；Node.js Number对大于2^53的整数不精确，官方Int64 Q20乘法/移位也不能直接改成JS bitwise32。若后续要求精确复用Unity C#规则，C#房间进程是候选；若使用TypeScript，需要明确整数表示并用跨语言回放校验。按对象数、分身、吐球、AI、观战者和网络预算压测后决定，当前不以“Node.js能收UDP”等同“同步性能已满足”。

重连流程设计为鉴权恢复会话、绑定新的连接代次、确认当前房间和最后提交tick、发送补帧或完整基线、最后恢复输入；观战使用只读会话和独立视野订阅，禁止发送玩家操作，并对观战缓冲和广播扇出分别限额。这些是满足用户功能要求的架构候选，官方观战完整协议尚未恢复。首页/大厅UI的入口包括登录注册、创建/加入房间、匹配、在线列表和设置；房间入口包括准备/开始、成员列表、观战和重连状态。UI在协议冻结后实现。

### 11.13 同步校验的阶段、有效性和跨端一致性

依据E-024，自建校验消息应同时携带room generation、baseline ID、serverTick、校验阶段、schema/config版本和有效性。明确选择“整帧所有操作与物理完成后”或其他可复现阶段，客户端与服务器严格一致；不可将客户端局部frame编号直接作为已执行输入确认。长度不足、字段缺失或序列化失败应生成显式invalid结果，不能把未更新的旧hash当作当前成功校验。

序列化顺序按实体类型及ID固定，属性/配置按键排序，整数编码、Q20舍入/溢出和默认零字段规则一致。先做双方离线轨迹与快照对比，再决定采样周期、CPU/带宽预算和校验失败后的补帧/整基线恢复策略。MD5在此只作为状态分歧检测的既有客户端实现证据，不提供会话鉴权；服务器权威检查仍独立。整体跨端相同模拟状态，以及官方哈希实际投递/比较并未由本轮离线回放证明。

E-025补充：自建实现必须把“本地生成成功”“进入可靠发送队列”“对端确认/比较完成”拆成三个状态。若采用pending单槽，要定义批次内取最新还是保留最早，并在发送失败/重连时决定旧样本丢弃、重发或标记过期。客户端观察到的发送后清零不能直接复刻为服务器的确认语义。

### 11.14 业务大厅与实时房间的契约边界

E-026支持拆分账号HTTP、Team大厅命令和Room实时消息。自建第一版保留这些职责边界，采用自己明确版本化的契约。Node.js/TypeScript负责账号/会话、房间大厅、匹配队列和全服在线租约；独立房间进程拥有模拟tick、输入裁决、完整基线和观战输出。官方客户端响应只证明有Address/Key等分配结果，不能由此还原其后台微服务或匹配算法。

创建房间成功只建立大厅；加入/退出/准备改变成员版本；房主发起开始后由匹配/分配逻辑发出房间入场票据，客户端连接并确认基线后启用输入。自建票据应约束accountId、roomId、roomGeneration、player/spectator角色、有效期和连接代次。重复创建/开始请求带requestId并返回相同结果，回调必须校验请求代次。这里是架构设计，非已恢复的官方字段。

在线列表从全服presence租约查询，至少分清大厅、匹配中、游戏中、观战中和断线宽限期。按页返回公开资料和状态；房间成员/观战名单是独立查询。观战进入房间需单独的只读票据和完整基线，绑定baselineId/serverTick后连续消费增量，目标切换改变视野订阅而非玩家控制权限。匹配取消与匹配成功并发、房间启动失败回滚和连接替换都需要明确状态机。

实现前还需补证：业务响应字节编码、真实入场调度、服务端匹配等待/取消/分配、观战基线与目标切换、checksum不一致响应，以及同步worker的真实OS并发。E-027/E-028补齐客户端入场/通知消费，E-029补齐原始worker消费和本地视野输出。协议冻结要有跨端回放和失序/重复/断线恢复样例；不能把客户端请求回放当作完整大厅或服务端已恢复。

### 11.15 匹配尝试、入场和观战订阅的状态边界

依据E-027，自建协议需要匹配attemptId和stateVersion。匹配服务以单一状态迁移处理Queued→Allocated或Queued→Cancelled；取消若已分配，应返回明确的当前结果和退出/释放规则，不能同时给客户端“已取消”和有效入场票据。等待重载是查询同一attempt状态；断线恢复不能创建第二份队列项。退出匹配、退出大厅、退出实时房间分别裁决。该状态机是自建设计，官方服务器取消并发规则尚无证据。

入场回调携带admissionGeneration，只允许当前请求修改ServerIP/会话；使用单调时钟衡量客户端请求年龄，服务器票据expiry独立验证。客户端依次经过Allocated→Connecting→RoomLogin→BaselineReady→Active，连接成功只允许发RoomLogin，不直接启用移动。游戏和观战分别配置角色权限、输入能力和传输偏好；具体UDP/TCP选择由自建协议明确协商，不能照抄一个未验证生产配置值。

观战切换为viewerSubscriptionGeneration增加、申请目标、接收目标基线、确认基线提交、消费连续帧。服务器在回复中标明baselineId/serverTick/目标和订阅代次；旧代次帧丢弃。观察到的ReqChangeWatcher只携带ToId，后续全量基线/增量替换和权限检查仍需恢复。Node.js业务层维护attempt/admission状态，独立房间拥有baseline/tick/视野订阅；两者通过明确幂等命令交互。

### 11.16 观察对象、消息验证和匹配结果分离

E-028进一步要求自建客户端保存accountId、controlledPlayerId和observedPlayerId三个独立概念。点击先更新selectedTarget，目标请求携带subscriptionGeneration；旧视野保持到新baseline和必需实体已提交，再更新committedTarget。目标不在实体表时等待或返回明确错误，不能先覆盖已提交目标再直接索引缺失实体。RoomType21的本地切换是官方特定表现分支，不应变成服务器控制授权规则。

入站消息应完成长度/schema/会话/订阅代次验证后再交给相应消费者。E-028证明官方原生错误包也会进入托管队列，因此队列收到数据不能代表解析成功或目标已提交。自建协议需要明确的订阅结果与baseline关联；静态看到的原生目标ID和视野比例不足以代替它们。

匹配退出提示与取消终态分开。业务服务记录attemptId/stateVersion和唯一终态，房间进程只接收成功分配的入场命令；UI按匹配状态更新展示，不能从一条提示反推票据已经失效。这些字段和裁决仍是自建设计建议，并非已恢复的官方字段。

### 11.17 队列预算、单一模拟拥有者和展示背压

E-029说明自建队列需要限制完整积压的字节数和年龄，包含溢出容器；单独设置512槽不等于有界内存。满队列策略需明确为拒收、断开/重同步或暂停入场，不能悄悄丢弃影响确定性模拟的已提交帧。房间进程保持单一模拟拥有者，接收队列与输出缓冲分别计量，停止/重连通过generation防止旧线程消费新会话数据。

模拟推进、视野选择和Unity读取是三个独立阶段。已有未读输出时保留该输出并累计后续dirty变化；消费后再发布新的视野结果。自建实现应给输出附带serverTick、sessionGeneration和subscriptionGeneration，明确目标切换时的基线提交。以上字段是设计建议，原生样本未提供服务端订阅契约，也没有证明传输ACK等于输入执行确认。

### 11.18 自建恢复契约与分析可证明范围

E-030要求把校验请求、客户端报告、服务器比较结果和恢复提交拆成明确状态。自建hash报告绑定sessionGeneration、baselineId、serverTick、simulationVersion与configVersion；服务端只比较仍保留且版本相同的同帧权威快照。无法取得同帧状态时返回不可比较，不能误报不一致。校验不能替代账号身份、输入合法性或服务器权威碰撞/吞噬裁决。

发生帧缺口、解析失败或明确不一致后，客户端停止提交当前模拟状态，申请新的基线代次；服务端发新baselineId及连续增量起点，客户端完整验证后一次提交。旧代次数据丢弃；重复基线请求幂等。重连允许恢复身份与房间成员关系，但不得复用已受损的模拟副本。官方106→坏101的局部状态保留不应成为自建失败恢复的默认规则。

| 边界 | 当前证据 | 继续工作的依据 |
|---|---|---|
| 客户端输入编码、顺序执行、worker和dirty输出 | E-009/E-010/E-013/E-021/E-029原始回放 | 作为同步实现和跨端回放的已知基础 |
| 校验生成、发送、局部解析失败 | E-024/E-025/E-030原始回放 | 设计明确的校验有效性和基线恢复状态 |
| 官方服务端输入执行ACK、hash比较、取消裁决和观战授权 | 客户端证据不足 | 列为未知；自建服务端需独立定义与验证，不能伪称恢复官方实现 |
| 所有玩法/模块的协议兼容 | 仅逐通道选定路径，Lua/其他模块未穷尽 | 不把主玩法证据扩展成全部官方功能兼容 |
| 自建登录注册、房间、匹配、在线列表、重连和观战 | 当前仍是架构建议，未实现 | 以原目标需求定义业务状态机、端到端用例和容量预算 |

Node.js/TypeScript适合账号、大厅、在线状态和匹配业务；实时房间继续按单一模拟拥有者与隔离进程设计。选择Node房间进程还是独立模拟运行时，需要以跨端确定性、50人团战实体数量、输入排队和手机帧率预算验证，不能从官方客户端native实现反推服务器语言。架构候选和官方证据分别记录，尚未宣布完整协议冻结或实现完成。

### 11.19 现有模拟核心探测与自建架构决定

E-031 是自有工程证据，不是新增官方二进制结论。当前全部12个 Domain 源文件已在不引用 Unity 的条件下独立编译运行。本机 Windows/x86 Mono 测量中，50人常规局单步 P99 为0.340ms；800分身自然演化为8.296ms（仅52步进入时满800，最终766）；每步人为恢复800分身为3.892ms（400步均满800，重置不计时）。不能只拿峰值球数声称整个测量持续满载，也不能用重置场景替代自然聚集。1500步同机公开状态摘要逐步一致；私有 RNG/AI/冷却与跨端确定性未验证。

据此，自建初始选型明确为 Node.js/TypeScript 业务服务、独立 C# 权威房间和 Unity 状态展示。初版使用独立二进制 WSS 房间连接，评估可靠 UDP 作为后续数据通道；当前 float/Math/System.Random 核心不直接作为跨端锁步契约。官方客户端本地模拟事实保持不变；状态复制是基于当前自有代码验证范围作出的工程决定。

独立文档 [自建联机架构与协议契约](2026-10-12_self-hosted-network-architecture.md) 给出官方证据映射、具体部署、输入执行结果、基线原子提交、每订阅增量基点、实体生命期、四类代次、队列预算，以及注册登录/房间/匹配/在线列表/重连/观战和手机UI改造顺序。生产 Linux/.NET、序列化与网络、多房间和多人同时吐球、Android手感与弱网尚未测试。服务端未知契约由自建方案明确裁决，不作为无限逆向前提；本轮仍未实现服务器或Unity联机。

### 11.20 生命周期积压与待创建表现对象

E-033说明官方客户端对绝对状态与生命周期采用不同处理：最新移动/质量可以合并，但出生、父球、吃球、删除需要保存可应用的关系。自建复制契约应明确同批新增/删除的最终状态及表现事件，提交前检查引用与生命代次；尚未创建的表现对象收到删除时取消其创建。此处是由证据支持的设计要求，不是本轮修改自建服务端或Unity消费者的结果。

不能照搬分集合遍历为服务器全局事件时序，也不能把客户端未读输出长度门当作远程ACK。若积压超过预算，应使用已验证的重新基线流程恢复状态，并独立定义可丢弃的动画事件；需要补充服务端产生、发送、客户端提交及渲染间的端到端负载测试。

### 11.21 自建消息缓存的拥有者与消费边界

E-034支持在解析记录完成拷贝和展示消费之后归还短生命周期对象，并要求分别审计动画、预测、取消、异常和场景退出分支。插值历史、已提交状态和长期保留的名单应有独立的有效期；不能把仍被引用的列表或对象立即放回池。缓存大小和收益以Android分配/GC实测决定。本节是自建设计建议，没有修改Unity联机实现，也不声称照搬官方即可获得零分配。

### 11.22 场景消息的模式分流与追赶预算

E-035 对有效托管程序集做了七个精确成员身份的直接引用普查，并保留 19 个完整方法。`OnMsgGameScene` 以 `UpdateScene(scene,true)` 进入游戏场景路径；普通 `OnMsgScene` 使用 `UpdateScene(scene,false)`，预测消息单独进入 `UpdatePredict`。`RoomSocket.RegNewSceneMsg` 注册的优化回调由 `NetUdpClient.updateRecvMsgFrame` 解析 `NewSceneParse2`、入队后再计算本地抖动统计。

托管代码只在 `RoomType.VideoGame=132` 和 `RoomType.BigSpore=163` 设置 `IsFrameSync` 并排队场景；`BallUpdate` 也只对这两个模式调用 `HandleSceneData`。队列深度达到 6 时本帧处理 3 条，达到 2 时处理 2 条，否则处理当前条数。这是官方客户端的模式门控和本地追赶策略，不是官方服务端 tick、ACK、UDP 头或模式开放状态的证明。自建客户端应保持普通、预测、观战和优化场景队列隔离，并在超过预算时走原子基线恢复。

### 11.23 已实现的自建基线分块与客户端超时

官方证据只提供客户端场景连续性、原生输出背压和局部恢复边界；自建协议将这些约束落成自己的 Protobuf 契约。`BaselineBegin`/`BaselineChunk`不尝试复刻官方字段或服务端 wire，而是为大实体视野提供有界传输。实现冻结的责任关系是：房间服务生成完整基线，按64 KiB发送；客户端在独立暂存区校验所有块和SHA-256；只有完成解析的整份基线才能替换已提交场景。5秒装配超时、2 MiB总量上限和4 MiB队列上限是自建预算，必须通过真实大房间、弱网和手机性能继续校准。

## 12. Evidence -> Finding -> Path

| Evidence | Finding | Path |
|---|---|---|
| `network_unitynetwork_il.txt:227-390` | RoomSocket 选择 UDP/TCP、UDP 超时和重连入口 | `RoomSocket.Connect/UdpConnect/TcpConnect/ReConnect` |
| `network_unitynetwork_il.txt:594-626` | UDP 直发、TCP 进入 NetPool、Update 驱动连接 | `RoomSocket.Send/Update` |
| `network_unitynetwork_il.txt:952-994` | 3 秒房间心跳间隔、默认 gap | `setSendHeartTime`、静态构造 |
| `network_unitynetwork_il.txt:1214-1677` | MsgScene 字段顺序、定长坐标和事件集合 | `MessageParse.NewSceneParse` |
| `network_unitynetwork_il.txt:1714-...` | 新同步优化字节流和版本门槛 | `MessageParse.NewSceneParse2` |
| `network_unitynetwork_il.txt:3240-3575` | TCP 帧、WriteProto、压缩/解压 | `MessageParse.Write/Read/CompressData/DecompressData` |
| `network_unitynetwork_il.txt:4405-...` | TCP 粘包/半包缓存和池化 | `NetTCPClient.recvNetData` |
| `network_unitynetwork_il.txt:5076-5232` | UDP 普通/场景接收线程、消息号和 10 ms sleep | `NetUdpClient.Connect/updateRecvMsg/updateRecvMsgFrame` |
| `network_unitynetwork_il.txt:5415-5459`、`6023-6060` | 输入操作合并和复活优先级 | `NetUdpClient.Update/OptMove/OptFeed/OptBreak/OptRelife` |
| `network_core_il.txt:11015-11027`、`13499-13520` | 3 秒心跳调度、opcode 16 ClientHeartBeat | `NetworkUpdater.HeartPackUpdate/SendClientHeartBeat` |
| `network_core_il.txt:13460-13497` | 普通场景、新场景、预测场景分发 | `OnMsgScene/OnMsgGameScene/OnMsgPredictScene` |
| `network_usercmd_il.txt:12973-14250` | 实时消息字段和 protobuf-like tag | `MsgMove` 至 `MsgRelife` |
| `network_usercmd_il.txt:15852-15880` | ReqHeartBeat 为空消息 | `ReqHeartBeat` |
| `work/team_ai_reverse_report.md` | 团战容量和客户端 AI 证据边界 | 现有团队/AI 逆向报告 |
| E-014 `network_reconnect_managed/native`及两份回放 | 超时与回调重试差异、线程/缓存释放、首帧门控 | P-012 / F-020～F-022 |
| E-015 `network_resume_tcp_managed/replay` | 业务重连协程、独立登录检查、TCP回调差异和发送返回处理 | P-013 / F-023～F-025 |
| E-016 `network_routes_managed/native`及两种回放 | 网关/房间路由、双网络控制、首次发送/重传、TTL及活跃链路门 | P-014 / F-026～F-028 |
| E-017 `network_tcp_native/details/replay` | 原生帧、线性缓冲、待发短写等待、1 MiB接收门及status/lifecycle边界 | P-015 / F-029～F-031 |
| E-018 `network_tcp_e018_details/connect_parse_replay` | Connect轮转/失败门、解压opcode恢复、callback形态、codec包装和join后释放 | P-016 / F-032～F-034 |
| E-019 `network_fallback_details/replay` | UDP Status门、原生manager等待/取消、TCP次基类绑定和失败清理 | P-017 / F-035/F-036 |
| E-020 `network_scene_populated_managed/details/replay` | 非空恢复、对象所属、池扩容、重复/空集合边界与种子生成 | P-018 / F-037/F-038 |
| E-021 `network_baseline_flow_details/replay`、`network_scene_login_managed` | 非空连续帧、合法前缀提交、Final/D2拥有者、登录替换及食物移除 | P-019 / F-039～F-042 |
| E-022 `network_attrs_details/managed/replay` | 玩家属性字段、缩放/键更新、未知玩家处理及轮盘配置插入/查询语义 | P-020 / F-043～F-044 |
| E-023 `network_scores_details/managed/replay` | ZigZag分数增量、重复应用、DangerRect吐球/删除门、延迟池回收及刺删除 | P-021 / F-045～F-046 |
| E-024 `network_checksum_details/replay` | 完整状态序列化、精确容量门、辅助属性导出、原始MD5、Update前校验和失败旧值保留 | P-022 / F-047～F-048 |
| E-025 `network_checksum_send_details/managed/replay` | RetCheckSyncData字段、可靠opcode108本地发送、frame0/批次/旧值和pending清除边界 | P-023 / F-049～F-050 |
| E-026 `network_business_managed/replay` | 通道限定的账号/房间请求、建房/开局分离、观战model2和补登录参数重置、入场路由字段 | P-024 / F-051～F-054 |
| E-027 `network_admission_managed/replay` | 匹配退出/等待重载、Room43目标切换、原始schema字节、30秒入场门和登录分支 | P-025 / F-055～F-058 |
| E-028 `network_consumers_managed/replay`、`network_watch_native_replay` | 点击路由、Team响应消费、原生223/405解析与目标更新、托管缺失目标差异 | P-026 / F-059～F-062 |
| E-029 `network_worker_ida/replay` | 原始worker消费、overflow提升、目标视野复制/比例、输出背压和读出恢复 | P-027 / F-063～F-065 |
| E-030 `network_recovery_managed/ida/replay` | 空校验触发schema、payload独立MD5、错误schema分支、局部配置保留和有界引用否定结论 | P-028 / F-066～F-068 |
| E-031 `network_domain_probe`及冻结自有源码 | 独立Domain编译、真实实体计数的性能探测、同机公开状态回放和多人入口差距 | P-029 / F-069～F-070 |
| E-032 `network_output_resume_replay`及解码器 | 未读本地输出期间最新移动/质量保留、缓存获取静态IL | P-030 / F-071～F-073 |
| E-033 `network_lifecycle_resume_replay/static` | 积压期间分身父球、出生/删除组合、合球事件及待创建取消静态IL | P-031 / F-074～F-076 |
| E-034 `network_managed_pool_static` | 选定托管记录归还、条件场景归还、动画提前返回及列表引用复用 | P-032 / F-077/F-078 |
| E-035 `network_scene_dispatch_managed` | 模式门控的普通/优化/预测/观战分流、队列追赶预算和优化接收回调 | P-033 / F-079/F-080 |
| E-036 `chunked_baseline/manifest.json` | 自建64 KiB基线分块、2 MiB上限、SHA-256原子装配、5秒半包超时和Android烟测 | P-034 / F-081 |
| E-037 `delta_budget_fallback/manifest.json` | 增量编码超过256 KiB时回退到基线/分块路径 | P-035 / F-082 |
| E-038 `world_snapshot_cache/manifest.json` | 每个权威tick共享不可变世界快照，订阅复用完成AOI投影 | P-036 / F-083 |

## 13. 可复现提取命令

```powershell
Get-Content E:\ballofball\work\network_unitynetwork_il.txt
Get-Content E:\ballofball\work\network_usercmd_il.txt
Get-Content E:\ballofball\work\network_core_il.txt
rg -n "RoomSocket::Send|UdpSendOpt|NewSceneParse|ClientHeartBeat" `
  E:\ballofball\work\network_unitynetwork_il.txt `
  E:\ballofball\work\network_core_il.txt
```

有效托管程序集内存提取位于：

```text
E:\ballofball\work\compass_evidence\loaded_6d12b20030.dll
```

旧的 `BobMainScript.dll` 不是本轮有效程序集证据，不应继续作为协议结论依据。

重连部分复现命令：

```powershell
& E:/ballofball/work/extract_network_reconnect.ps1
& E:/ballofball/work/Invoke-NetworkIda.ps1 -Tool py_eval -Arguments @{code="exec(open('E:/ballofball/work/network_reconnect_ida.py', encoding='utf-8').read())"}
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_reconnect_managed_replay.py --out E:/ballofball/work/network_reconnect_managed_replay.json
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_reconnect_native_replay.py --out E:/ballofball/work/network_reconnect_native_replay.json
& E:/ballofball/work/extract_network_resume_tcp.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_resume_tcp_replay.py --out E:/ballofball/work/network_resume_tcp_replay.json
& E:/ballofball/work/extract_network_routes.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_routes_replay.py --out E:/ballofball/work/network_routes_replay.json
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_routes_managed_replay.py --out E:/ballofball/work/network_routes_managed_replay.json
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_tcp_native_replay.py --out E:/ballofball/work/network_tcp_native_replay.json
& E:/ballofball/work/archive_network_tcp_native.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_tcp_connect_parse_replay.py --out E:/ballofball/work/network_tcp_connect_parse_replay.json
& E:/ballofball/work/archive_network_tcp_connect_parse.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_fallback_replay.py --out E:/ballofball/work/network_fallback_replay.json
& E:/ballofball/work/archive_network_fallback.ps1
& E:/ballofball/work/extract_network_scene_populated.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_scene_populated_replay.py --out E:/ballofball/work/network_scene_populated_replay.json
& E:/ballofball/work/archive_network_scene_populated.ps1
& E:/ballofball/work/extract_network_login_managed.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_baseline_flow_replay.py --out E:/ballofball/work/network_baseline_flow_replay.json
& E:/ballofball/work/archive_network_baseline_flow.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/extract_network_scores.py
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_scores_replay.py --out E:/ballofball/work/network_scores_replay.json
& E:/ballofball/work/archive_network_scores.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/extract_network_checksum.py
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_checksum_replay.py --out E:/ballofball/work/network_checksum_replay.json
& E:/ballofball/work/archive_network_checksum.ps1
& E:/ballofball/work/extract_network_checksum_send_managed.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/extract_network_checksum_send.py
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_checksum_send_replay.py --out E:/ballofball/work/network_checksum_send_replay.json
& E:/ballofball/work/archive_network_checksum_send.ps1
& E:/ballofball/work/extract_network_business.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_business_replay.py --out E:/ballofball/work/network_business_replay.json
& E:/ballofball/work/archive_network_business.ps1
& E:/ballofball/work/extract_network_admission.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_admission_replay.py --out E:/ballofball/work/network_admission_replay.json
& E:/ballofball/work/archive_network_admission.ps1
& E:/ballofball/work/extract_network_consumers.ps1
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_consumers_replay.py --out E:/ballofball/work/network_consumers_replay.json
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_watch_native_replay.py --out E:/ballofball/work/network_watch_native_replay.json
& E:/ballofball/work/archive_network_consumers.ps1
& E:/ballofball/work/Invoke-NetworkIda.ps1 -Database network_worker_e029 -Tool py_eval -Arguments @{code="exec(open('E:/ballofball/work/network_worker_ida.py',encoding='utf-8').read())"} -OutputPath E:/ballofball/work/network_worker_ida_rpc.json -TimeoutSeconds 60
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_worker_replay.py --out E:/ballofball/work/network_worker_replay.json
& E:/ballofball/work/archive_network_worker.ps1
& E:/ballofball/work/verify_network_worker.ps1
& E:/ballofball/work/extract_network_recovery.ps1
& E:/ballofball/work/Invoke-NetworkIda.ps1 -Database network_recovery_e030 -Tool py_eval -Arguments @{code="exec(open('E:/ballofball/work/network_recovery_ida.py',encoding='utf-8').read())"} -OutputPath E:/ballofball/work/network_recovery_ida_rpc.json -TimeoutSeconds 60
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_recovery_replay.py --out E:/ballofball/work/network_recovery_replay.json
& E:/ballofball/work/archive_network_recovery.ps1
& E:/ballofball/work/verify_network_recovery.ps1
```

E-035复现命令：

```powershell
& E:/ballofball/work/extract_network_scene_dispatch.ps1
& E:/ballofball/work/archive_network_scene_dispatch.ps1 -VerifyOnly
```

E-036自建实现验证命令：

```powershell
& E:/ballofball/server/Verify.ps1
& E:/ballofball/server/Sync-UnityProtocol.ps1
& 'C:/Program Files/Python313/python.exe' C:/Users/Administrator/.codex/skills/reverse-skill/case-review/scripts/review_case.py E:/ballofball/work/network_protocol_case --verify-hashes --strict --format json
```

## 14. 待补证据清单

1. 主玩法输入、传输、native同步执行和本地输出已离线验证；补齐优化外层wire、登录初始化和重连恢复的完整对应关系。
2. 已枚举876个程序集直接注册点；继续逐通道验证全部房间/模式注册、运行时Lua和模块注册。
3. `ClientHeartBeat`字段、opcode16收发绑定和客户端回调已恢复；继续确认Seq/Args运行时内容、服务端响应生成与超时语义。
4. 格式标记、局部耗时、帧连续性、输入1..254回绕、field2到输出index传递和托管统计已验证；继续确认field2的服务端应用执行语义、输入ACK和frame关联。
5. TCP compression flag 2 已确认是 Zstandard；继续确认启用范围、字典和压缩等级。
6. 通过受控抓包或运行时 hook 确认登录密钥、版本协商、鉴权和加密边界。
7. 只有在上述证据补齐后，才考虑与官方客户端 wire-level 互操作；当前阶段先按语义架构搭建自有协议设计。
8. 独立VPlayer模拟器schema、包装分发和移动预测回调已恢复；继续确认主玩法实际启用路径、完整物理回放、预测历史和权威更正边界。
9. E-020补齐非空ReInit和种子Init；E-021补齐填充Scene的Final/D2、登录新Scene替换和手工基线后的原始连续帧；E-022补齐非空Attrs/Props的客户端应用语义；E-029补齐原始worker队列消费和视野输出。继续验证真实OS并发、基线后帧的服务端权威、旧线程/static句柄复用、真实等待/迟到回调、DNS/socket connect、完整managed回调绑定、manager ready写入生命周期和服务端恢复。
10. 双网络首次发送/重传、句柄mask、TTL和链路切换门已经离线验证；继续恢复外部包装/绑定符号、metric/时间字段来源、句柄更新并发、DNS/epoll/系统路由和发送错误触发切换分支。
11. E-023补齐opcode107的直接分数应用与删除回收；继续验证分数setter饱和边界、危险区吐球阈值/上限、opcode108校验快照及剩余控制消息，并补齐登录、建房、匹配和观战的业务通道契约。
12. E-024补齐opcode108本地快照/校验生成，E-025补齐本地RetCheckSyncData发送门；继续恢复可靠ACK、hash比较和不一致恢复路径，验证配置容器插入历史是否影响序列化顺序，以及跨端运行态/辅助树覆盖差异。

本清单描述官方研究的开放边界，不是自建实现必须穷尽的阻塞清单。E-031完成当前核心独立可运行性和本机性能初筛；接下来优先验证自建多人指令边界、目标生产运行时、完整基线/增量/执行结果及弱网，而官方服务器独有契约继续标未知。自建协议不承诺官方wire互操作。

E-033扩展第9项中的生命周期覆盖到10个离线场景，仍不覆盖全部敌球吞噬、自然合球门或服务器事件裁决。优先补充显式事件生命代次/同批出生删除的自建应用验证，再处理真实手机消费者与积压；不把本地投影结论扩大为服务器行为。

## 15. 当前交付边界

本报告已整理托管架构、主玩法可靠传输、原生同步帧执行、可见增量输出、背压，以及重连关闭/线程/缓存/场景基线、业务登录协程、TCP生命周期、网关/房间路由和双网络链路选择的已验证边界。自建后端、共享客户端和大基线分块当前已完成本机验证，Android开发APK及首轮真机应用烟测通过；全部官方协议兼容尚未恢复。生产运行时、自然大房间、手机高实体帧率、端到端弱网和TLS/WSS验收继续进行，官方服务器侧未知单独记录，不能把自建实现当作官方协议复刻。

最新补充E-018的60组TCP连接/解压/退出及E-019的33组UDP优先/fallback回放，具体边界见6.16/6.17；E-017的56组帧/缓冲验证保持独立身份。整体目标继续active，未把“case审查通过”当作“官方联机已全部恢复”的证明。

E-020的27组初始化回放保持独立身份。E-021新增28组原始帧/析构/登录/食物回放，更新8.13和11.9，已归档并完成证据链审查。非空属性、实际worker消费和权威事件/输入执行确认仍是待补项，整体分析继续进行。
E-022新增5组原始属性/配置回放，更新8.14和11.10，已归档并完成哈希复制校验。属性的服务端授权、worker消费和权威事件发送时序仍未恢复，整体分析继续进行。

E-023新增15组分数/删除/回收断言回放，更新8.15、11.11及11.12。E-023已固化6个文件和17项依赖，纠正E-022的文档哈希；旧归档保持不变。Node.js业务层和独立实时房间进程作为架构候选，未编写服务器、Unity联机或大厅UI，协议仍未冻结。

E-024新增10组快照/MD5断言回放，更新8.16和11.13，固化5个文件和17项依赖。仅libc格式化为外部ABI适配；原始MD5实际执行。不能把本地校验恢复与官方服务端比较/补帧策略等同。完整联机协议和同步架构分析仍在进行，下一项优先追踪校验消费者和剩余控制消息。

E-025新增6组校验发送/清pending断言回放，更新8.17、11.13和E-025交接链。7个文件、19项依赖和Cecil工具身份已归档。发送回调/可靠队列/ACK/服务器比较均是边界；Node.js业务服务和独立实时房间仍只是架构候选。

E-026新增25组业务请求/控制流回放，更新8.18和11.14，固化5个文件、5项依赖及Cecil身份。登录、创建/加入、自定义房间开局、Team开局请求和观战名单的客户端边界已恢复；完整匹配/入场/观战基线、官方服务端权限和校验不一致恢复仍待补证。当前仍处于协议分析阶段。

E-027新增61组入场/匹配等待/观战切换和原始schema回放，更新8.19/11.15。5个文件、7项依赖和Cecil身份已固化。客户端回调年龄和运输参数、MsgLogin版本/opcode选择、RetStartGame完整字节往返已验证；服务器匹配取消竞态、真实协程/迟到回调、观战基线与checksum错误恢复仍是开放边界。

E-027最终strict审查通过：27证据、58结论、25路径，errors/warnings均为0；独立核验18项文件/依赖哈希。本轮E-028新增41组托管和28组原生回放，更新8.20/11.16，固化7个文件、9项依赖及Cecil身份。观战请求、通知解析、展示目标和静态视野输出的边界更清楚；仍未恢复服务端基线生成、权限或取消裁决。本阶段只交付逆向证据和报告，没有实现服务器、Unity联机或大厅UI。

E-029补齐11组原始worker和6组观战输出回放，更新8.21/11.17及F-063～F-065/P-027；7个文件、19项依赖和2个主机工具身份固化。E-028的视野静态边界由本轮动态证据补充，旧归档不变。客户端队列消费和本地视野输出已验证，真实系统并发、服务端观战基线、权限/取消裁决与checksum不一致恢复仍未恢复。

E-029最终strict审查见`work/network_protocol_case/report/2026-10-12-worker-review.json`：PASS，29证据、65结论、27路径、7工作项、25时间线事件，errors/warnings均为0。`verify_network_worker.ps1`独立核验35项工作副本/归档/依赖/工具哈希及manifest身份通过。审查证明证据链和身份完整，不代表官方联机全部恢复。

E-030新增16组原始校验触发/错误分支回放、全模块直接引用检索和12项native字节证据，更新8.22/11.18及F-066～F-068/P-028。9文件、22依赖、3工具身份固化；43项独立哈希检查通过。strict审查为PASS：30证据、68结论、28路径、7工作项、26时间线事件，错误/警告均0。服务端不一致响应和恢复契约保持未知，没有实现服务器、Unity联机或大厅UI；完整目标继续进行。

E-031新增自有工程独立编译、三场景性能探测和1500步同机公开状态回放，固化23文件与3工具身份，新增F-069/F-070/P-029和11.19。自建架构已有独立文档；选定Node业务/C#权威、初版WSS和有界状态复制，明确未测生产/网络/移动端与官方服务端未知边界。此次是证据与架构交付，不是服务器、客户端联机或手机UI实现完成。

冻结源码另行独立编译重跑通过，三场景实体数变化与1500步最终公开状态摘要一致；重跑原始结果为`work/network_domain_probe_archived_rerun.json`，未覆盖首次归档。E-031独立核验38项归档/工具/测量源码身份通过。最终严格审查保存于`work/network_protocol_case/report/2026-10-12-architecture-review.json`：31证据、70结论、29路径、7工作项、27时间线事件，错误/警告均0。Mermaid可编辑源码和文档内嵌图保留；本机缺少mmdc，未生成独立SVG。

E-032新增3组原始ARM64延迟消费者回放、6条既有输出独立解码、4条坏local/6条坏sync工具校验，以及6个托管缓存获取/解析方法的原始IL。第二次回放JSON与首次SHA256相同：`8ca31ebc1315f7c193494f415342e4485a1e2c7ce28b62283b2a39453004a3e1`。30项归档/依赖/工具哈希核对通过。最新strict审查见`work/network_protocol_case/report/2026-10-12-output-resume-review.json`，32证据、73结论、30路径，错误/警告均0。官方服务器比较/执行ACK与完整恢复仍未知；手机UI/Android联机和网络负载性能仍未验收。

E-033新增10组原始ARM64生命周期回放、5段runtime一致的IDA字节、完整131条合球原始汇编，以及3个托管消费者方法的静态IL。15文件、25依赖、2工具身份固化，57项哈希核验通过；报告补充8.24/11.20。自然合球冷却、敌球服务器授权、实网投递和手机渲染仍未验证；本轮交付为逆向证据及报告。

E-034新增十五个原始托管方法和六组普通控制流静态检查，更新8.25/11.21及F-077/F-078/P-032。两次输出逐字节一致，9项归档/依赖/工具身份检查通过；E-032/E-033的30/57项核验继续通过。结论限定缓存获取及选定方法中的归还边界，完整生命周期、真实Unity线程和手机GC保持待测。

## 16. 本轮联机协议补证与客户端构建

### 16.1 E-039：Unity插值与Android构建

`NetworkInterpolation.SmoothSpan` 的确定性回归通过：单tick保持40ms，8tick突发被限制到最多4tick，随后按EWMA向观测间隔收敛；重连、基线替换和观战切换可重置为单tick。Unity protobuf读模型、坏基线原子拒绝也通过。Windows Development构建和Android ARM64 IL2CPP Development构建均成功，APK为`unity_ball/Builds/Android/CellGardenNetwork.apk`，SHA-256为`1c4f2f1ce4c53303c9a3e669769983da50c375c51f7f6489fb382a750acf99b7`。

这只证明自建客户端构建和读模型边界，不证明官方wire兼容、手机60 FPS、GC、弱网或双设备同步。

### 16.2 E-040：官方libscene可靠传输控制流

对哈希固定的`demo_godot/libscene.so.runtime.so`执行原始ARM64离线回放，结果为`NETWORK_SCENE_TRANSPORT_REPLAY PASS`。选定路径显示：可靠opcode 100使用独立传输类型并保留重传段，初始RTO为100ms；选定100ms样本更新到300ms。接收校验表匹配反射多项式`0xE0`，init/xorout均为`0xFF`，损坏报文被拒绝。累计ACK会清理已确认序列，显式缺口保留待重传，16位序列回绕通过，原始路径可生成出站ACK。

E-040的socket、时钟、分配器、互斥和队列边界均为离线桩。因此它确认客户端native传输控制流与字段语义，不能确认官方服务器包化、鉴权、命令幂等、操作执行ACK或真实弱网行为。自建协议继续采用独立的执行结果与状态提交确认，不把传输ACK当作物理操作完成。

本轮案例严格审查结果：`work/network_protocol_case/report/case-review.md` / `.json` 为`PASS`，42条证据、87条finding、39条path，errors/warnings均为0。新增复现与链路文档为`work/network_protocol_case/report/2026-10-12-interpolation-build-review.md`、`2026-10-12-official-transport-replay-review.md`和`2026-10-12-fifo-aoi-review.md`。

本轮实现补强另见 [client/AOI review](../work/network_protocol_case/report/2026-10-12-fifo-aoi-review.md)：E-041 将 Unity 客户端握手后的发送统一为单消费者FIFO，E-042 将自建权威快照投影改为每tick空间AOI索引，并用独立线性遍历验证实体集合一致。两项属于自建协议实现，不扩展为官方服务器行为结论。

本阶段新增E-036/E-037自建实现证据：64 KiB基线分块、2 MiB总量上限、声明/装配字节数一致性、SHA-256原子装配、5秒半包超时，以及增量超过256 KiB时自动回退基线均已写入代码。277299字节/5块fixture通过，并拒绝声明总量少1字节但摘要正确的测试包；完整服务端验证及更新后的Windows/Android构建通过。`work/network_android_smoke_timeout.log`的77次操作为字节数校验变更前的真机短测，新APK尚未重跑真机烟测；E-037的自然大delta回退和弱网恢复仍需专门压力验证。

最新带哈希核验的strict审查已保存为`work/network_protocol_case/report/case-review.md`及`case-review.json`：PASS，38证据、83结论、36路径、7工作项、34时间线事件，错误/警告均0。该审查验证案例引用、证据身份和可追溯性；完整官方协议、实房大基线、弱网、50客户端长跑与手机60 FPS仍未验收。
