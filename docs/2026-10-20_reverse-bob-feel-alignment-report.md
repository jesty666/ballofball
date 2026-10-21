# 球球大作战普通二维手感逆向与对齐报告

> 日期：2026-10-20，时区 Asia/Shanghai。文档类型：普通逆向工程，`flavor = null`。
> 对照项目：`E:\ballofball\unity_ball`；本轮基线：`main`，`a2e8932`。
> 范围：[scope.md](E:/ballofball/work/2026-10-20-feel-parity/scope.md)；过程：[timeline.md](E:/ballofball/work/2026-10-20-feel-parity/timeline.md)。
> 当前验证状态：E-033进一步移除普通2D取景的额外0.10秒半径缓冲，直接采用目标显示半径。相同142份真实权威输入、单/双球与四档帧率共16组42650项通过，逐组中心和缩放公式误差均为0；完整Unity实际退出0，96项长帧公式及全部既有分组通过。历史3D半径状态保留。E-033固定93项源码和321项证据，E-032及更早证据未覆盖。此结论限普通非ZoomScale、零额外偏移的公式及项目呈现输入，不等于官方在线实机完整1:1；未构建新Player或部署。见第17节。
> 后续补证（2026-10-21）：E-034真实完整Scene.Update原生8/8、公开Domain.Step八例/169项通过，未发现新的确定排序差异；E-036取得一份Team活球相机参数，但该时点ZoomScale及live526/held仍未知。E-033提交`b5a3a42`与远端food排序缓存`b298337`合入`25ce917`后已push并核实远端，合并后`--official-feel-checks`实际退出0；冻结清单继续只代表原时点。见第17.4、18、19节。
> 输入阶段验收（E-035）：轮盘真实UGUI派发采用同目标严格float阈值，触摸40..0px、鼠标固定4px；混合模块选择与非默认hover配置继承均已修复。最终真实Unity退出0，25例247项及完整分组通过，相机96项、真实吐球吃回42650项/16组继续零公式误差。最新独立冻结101项source/323项evidence，239项及原23例阶段保持各自历史身份，见第20节；未声称真机或官方完整1:1。
> 当前补证（E-037至E-039）：新增原始命中对象变化的提前起拖分支，包含零delta；最终完整Unity退出0、摇杆31例340项、组件几何146项通过，见第22节。普通held两层调用链已恢复，但用户回复后的当前采样仍无SelfPlayer/native scene，不能把首页`.12`当作重复吐球周期，见第21节。尚未完成官方普通对局的动态手感验收。
> 最新输入验收（E-040、E-041）：独立点击资格、逐样本float累计、原始对象释放身份及先release后click的两路顺序已实施。最终`e040-attempt3`真实Unity退出0，摇杆71例1048项、input202及完整聚合通过，相机96项/真实feed42650项16组center/zoom误差0；初始23项红灯、首轮夹具失败及顺序红灯均保留，五轮四保护文件一致。用户新回复后的100样本仍无有效活球/native root，约13.658秒后的独立截图为首页下载客户端弹窗，不判断用户未入局。Canceled保留项目no-click政策，普通活球动态验收继续，见第23节。
> 最新镜头验收（E-042）：补全非默认或变化ViewCoe的全局倍率插值；真实修复前262项84失败，owner延迟出现边界269项单失败，最终完整Unity退出0、269项0失败、最大误差`1.5258789e-5`（容差`1e-4`）。既有camera96与feed42650项16组仍为零公式误差。默认恒定1路径保持等价，未把此条件性差异解释为普通吐球抖动；当前设备独立截图仍是首页下载客户端弹窗，见第24节。

## 1. 概述

本轮以手机上的 `com.ztgame.bob` 为参考，核对普通二维模式的轮盘、动作输入、远端呈现、质量变化以及主场景物理。恢复代码确认的输入映射、移动发送门控、分身入口、点吐点击语义、半径动画、位置递推和逐球速度箭头已落实到本地Unity。主库14个关键函数同一性、11个非空网格案例及槽位差分定位了吞噬调度差异；独立版本化的逐球交互和30分衰减政策已贯通checkpoint、replay、hash、owned预测、协议协商及房间配置。E-028修复主刺消费顺序和普通半径绝对时钟，E-029接入整数方向/独立力度和精确动作向量，E-030修复接受拖拽回中心再释放恢复旧方向。E-031实施独立Legacy64/ExpandBlocks64V1容量政策并完成跨模块验收，新增8个原生优先级案例进一步确认逐球抢食与跨owner不重扫。E-032对齐普通2D相机完整帧delta，新增真实权威吐球、自然吃回、预测身份确认及连续renderer的16组对照；E-033随后移除普通2D额外0.10秒半径缓冲，相机公式96项和真实动作链42650项/16组通过，中心和zoom对照误差均0，完整Unity实际退出0。此前缓冲引起的差异保留为历史测量，不据此认定用户画面抖动。普通房live526、长按、PRNG及服务器衰减时机仍未知。用户最新要求与官方比对，不预设存在视野问题；测试证明所列本地合同，未证明完整原作或真机手感等价。

## 2. 范围与样本

用户明确指定对照 Unity 项目为 `E:\ballofball\unity_ball`，目标是改善轮盘、吞噬、分身和吐球手感。授权工作包括读取已连接设备目标的本地样本和运行时映射、分析恢复的 IL/native 代码、修改本地客户端并验证。用户指定本机 `7890` 代理；本次 pull 时该端口未监听，使用实际 mihomo `7897` 端口的临时 Git 参数，未改全局代理或手机业务链路。代码从 `25bfb81` 快进到 `a2e8932`，原有本地改动保留。

本轮修改包含输入、客户端动作提交、呈现，以及 `Assets/Ball/Domain` 的版本化交互/衰减、协议、房间和本地业务配置工厂；E-027至E-030保留各阶段记录。E-030容量专项只交付证据和设计；E-031才实施容量生产合同并完成最终.NET、业务和Unity验收，包含WS可空计时guard。线上服务和发布指针未修改。已有本地 `.meta`、`Packages/packages-lock.json`、`ProjectSettings/ProjectVersion.txt` 等脏改动保留；源码清单记录冻结时点，不将全部差异归为本轮编写。E-031时点普通相机非线性公式及0.10秒半径缓冲沿用本地政策，大帧delta差异与连续吐球吃回对照留后续E-032；用户明确选择的held80ms等策略单独记录。

最终再次使用临时7897代理及 `http.version=HTTP/1.1` 执行 `pull --ff-only origin main`，返回 `Already up to date`，`main/origin/main=a2e8932`、提交差0/0。首次TLS连接EOF后重试成功，现有改动保留。

| 样本 | 身份与用途 |
| --- | --- |
| `BobMainScript.loaded.dll` | 恢复的真实托管 IL，45,224,448 字节，SHA-256 见 E-001；不是仅有类型声明的 dummy DLL |
| HTPX 运行时 metadata | 已保存结构恢复校验；推断 metadata v31，记录数和表边界见 `recovery-validation.json`，不由文件头名称推断完整加密算法 |
| 原盘 `libscene.so` | SHA-256 `aabf93a06cf082eb3a6235658ef2e31da039f498e92cdb845539d2ab81406496` |
| 旧 oracle 来源 `demo_godot/libscene.so.runtime.so` | SHA-256 `9296df84e00317fcdd953aa1c08c3e4eca8779ce66f2f5d123c62d3cb4a5160e` |
| 本轮 `libscene.fresh-analysis.so` | SHA-256 `2ea30f2bc750c1a4aa5e588d5ce841890a5c3a0b781b20b6b188ef0551ebf244`；依据新映射重建的分析副本 |

主库的 ELF 依赖包括 `liblog.so`、`libz.so`、`libandroid.so`、`libdl.so`、`libc.so`、`libm.so`、`libstdc++.so`。恢复符号共 2022 个导出，其中 81 个 gameplay 导出，完整导入/导出信息见 [scene-fresh-elf.json](E:/ballosballs4.0/analysis/2026-10-20-feel-alignment/native/scene-fresh-elf.json)。

旧案 `E:\ballosballs4.0\analysis\2026-10-20-bob` 为封存来源；本轮新映射和物理反例位于 `E:\ballosballs4.0\analysis\2026-10-20-feel-alignment`。读取这些目录不等同于修改原客户端。

## 3. 已实现的对应改动

### 3.1 轮盘与移动发送

原作设置面板将敏感度 `0..100%` 映射为 `40..0` 屏幕像素的拖拽启动门槛。移动发送目标间隔由 `GameCoreCenter.RefreshSendOffset` 映射为 `Lerp(.04, GameConfig.JostickOffset, percentage*.01)`；本样本的回退值是 `.01` 秒。本轮按该证据更新此前 `40..1px`、`80..10ms` 的旧解释。敏感度不被用作归一化杆量的额外死区。

`SendMove` 在 `FixedUpdate` 中先判断方向变化和严格 `timeoffset > SendOffset`，发送后清零，最后累加 fixed delta；方向未变时保留累计额度。本项目据此把在线移动提交移到真实 `FixedUpdate`，保留“先检查、后累加”及不变方向的额度，不用渲染帧取模代替门控。若固定步长为 20ms，持续改变方向且每次发送后计时归零时，40ms 目标的可观察发送间隔为 60ms，10ms 目标为 20ms；已有累计额度时下一次变化可更早提交。该门控不等于服务器物理步长，也不限定离散动作节奏。

本轮后续只读采样在目标首页活动弹窗状态取得 `fixedDeltaTime=.02`、`timeScale=1`、`Config.ConfigObj.GameConfig.JostickOffset=.01` 和实例 `SendOffset=.04`，无脚本错误并自动 detach（E-015）。这验证了当前进程数值；采样时没有进入对局，不能据此认定所有普通房间最终配置相同。

轮盘保留释放后的方向锁存，正常点击仍可触发停球；取消、被 UI 抢占或触点丢失不被当作正常点击。拖拽已被 EventSystem 接受时不再要求第二个归一化幅度阈值。

只读复核发现VirtualStick无条件处理PointerUp时，EventSystem先派发Canceled可能误触发点击停球。修复后实现IPointerClickHandler：EventSystem up只释放并保存点击候选，click确认才停球；原始触控Ended保留正常点击资格，Canceled、失去owner和UI取消均不触发停球，两个入口的先后次序去重。点击停球同时ReleaseTouch，保证KeepLastDirection=false。通过真实StandaloneInputModule.ProcessTouchPress的派发回归及生产原始触控处理路径，输入检查由48增至83，postreview完整分组通过（E-022）。

对应位置：`ControlSettings.cs`、`GameInput.cs`、`BallApplication.FixedUpdate`、`ScreenUI.cs`、`SettingsPanel.cs`。

E-029在上述人类输入入口增加`NativeHumanSteering`：按Unity原有float运算截断出整数`way/power`，再由恢复的Q20整数表解码；不再把原生样本经过32767二维量化后还原。`way=360,power=100`产生零方向但保留非零独立力度，影响多碎片向公共中心的回拢。原生极小非零样本即使截断到`power=0`，松手仍保留该最新样本；旧raw模式继续使用原epsilon。详细持久化、协商及验证见E-029和F-011。

E-030另修复真实拖拽返回精确中心后的锁存：`VirtualStick.UpdateFromScreen`经`SetDraggedTouchDirection`保存每个已接受的物理样本，零也覆盖`persistedDirection`。松手、取消或UI释放因此保持最新零，不恢复更早方向。通用`SetTouchDirection(zero,false)`继续保留既有fallback；该修复不将样本标记为`TouchCentered=true`、不触发点击专用force-send，也不改变E-029最小非零native样本合同。详见F-012和E-030。

E-035将这套阈值落实到真实`StandaloneInputModule.Process`派发：新增`OfficialStandaloneInputModule`仅为`VirtualStick`替换UGUI整数`>=`启动门，使用同目标严格float `>`，触摸读取40..0px设置、鼠标固定4px。已由相同owner的raw入口接受的拖拽继续更新；点击、拖动、释放仍交给base派发，`useDragThreshold`在`finally`恢复。`ScreenUI`创建或升级模块，保留导航、inputOverride、forceModuleActive及enabled配置；已有Official与plain混合时重用Official、移除exact plain，自定义第三方模块保留。`GameInput`旧raw零向量`1e-6`合同未改，详见F-020和第20节。

### 3.2 分身与点吐动作

原作 `PlayerInGameButton` 分开处理 `OnClick` 与 `OnPress` 的分身触发分支。本轮默认采用完成点击的语义，保留用户选择按下触发的设置。`HoldButton` 的 pointer 身份用于防止取消点击误触发。

后续E-024进一步确认：真实分身入口先判断本方活球，再执行严格`.12f*.5f`时间门与十次DateTime计数窗；该门跨取消、死亡、清输入和新连接保留。点吐在实际OnClick入队，按下/抬起只控制held。静止持续按压严格超过观测默认1秒清除click资格；40px触摸/10px鼠标点击门与拖拽状态分开。raw轮盘同目标拖拽严格超过设置阈值才开始；UGUI已经接受的拖拽继续更新，不加第二道门。这些改动由E-026验收，加入新物理政策后的完整回归见E-027，原83项postreview属于历史观察。

输入动作改为 FIFO 队列，同一渲染帧内多次分身/点吐不再压成单个布尔边沿。分身保存动作发生时已提交的方向；点吐保存自己的时间和方向。在线独立控制通过 `RoomConnection.SubmitAction` 复用既有动作序号、重试和确认机制，动作提交不产生新的移动修订，不绕过移动节奏。旧协议继续走已有兼容路径。

旧协议没有独立动作方向字段，分身随固定发送节拍与同次原始移动方向合并，方向未变化时也会排动作；现代协议每渲染帧排可靠 FIFO。点吐的相对时钟和额度窗口只在真实连接切换或离线新局重置，打开设置、清输入和同连接重新绑定均不刷新额度。同连接绑定保留已提交分身方向。

离线启用现有 `FeedClicks` 语义，使短点吐球使用离散边沿。本轮没有把实时 native 截获值、历史约 78ms 抓包间隔或项目既有长按 80ms 策略称为原作当前普通房间的官方节奏。

对应位置：`GameInput.actions/TryConsumeAction`、`HoldButton`、`ScreenUI`、`RoomConnection.SubmitAction/EnqueueActions`、`BallApplication.Update`。

### 3.3 半径动画与吞噬显示

普通 `DrawCircle` 的动画期限固定为 `1.7s`，插值系数为 `.588 + setting*.001`，设置范围 `-10..10`，默认 `0`。这不是把动画总时长改为 `1/(.588+offset)`。动画开始时捕获系数，并以`deadline=Time.time+1.7`记录期限；每次渲染按`deadline-Time.time`计算进度，不受运动delta上限影响。任意 score 改变会重新开始，即使量化后目标半径恰好相同。E-028修复此前renderer将delta裁到0.1秒造成的低帧率/漏渲染延长，并接入训练加球、重置分数和清分身三个即时渲染入口。

小于 `camera.orthographicSize*.00125` 的半径变化直接落位。结束条件为严格 `deadline < Time.time`，没有补上原作该路径没有的最终强制 snap。时钟不变时每次渲染仍按同一进度执行一次插值，不等于冻结可见半径；旧delta API保留合成时钟合同。吞噬后的最新质量驱动目标半径；被吞普通实体按确认移除隐藏，没有添加统一的“被吞球飞入”动画。特殊食物 `FlyQueue`、3D `FlyEatQueue`、QBouncy 骨骼变形属于独立分支，不能泛化为普通二维球体行为。

对应位置：`BodyVisualState.cs`、`AppearanceSettings.cs`、`WorldRenderer.cs`。普通吞噬分支的附加证据见 [视觉分析附件](E:/ballosballs4.0/analysis/2026-10-20-bob/managed-visual-evidence/2026-10-20_reverse-bob-visual-report.md)。

实际网络 renderer 检查发现同 generation 的 AOI 重入会沿用旧尺寸，形成预期 `2.06`、实际 `6.430819` 的反例。本轮在新 latest 模式按 presentation epoch 重置可见半径，保留 owned 的稳定视觉身份桥接；`unity-verification-5.log` 中有效网络重入检查已通过。

### 3.4 普通二维最新状态呈现

普通场景更新没有统一进入历史播放队列；原作 `MoveBall` 用最新包覆盖 `NetPosition/NetVelocity`，保留当前 `CurPos`。每个渲染帧先 `NetPosition += velocity*dt`，随后对 `NetPosition-CurPos` 做一次分段递推：平方误差 `<.00003` 直接落位；否则严格按 `<16/<64/<144/其余` 选择 `10/20/30/50`，系数 `Clamp01(dt*rate)`。原作代码先写一次 `.3` Lerp 后立即以 `CurPos` 覆盖 transform，不能再叠一层 `.3` 平滑。

本项目新增显式 `NetworkPresentation(true)` 模式，并在普通二维运行时启用。远端球、孢子、病毒和队友/好友位置使用同一 latest 呈现队列；质量、生命、出生和移除使用最新已验证快照，位置沿上述递推收敛，不再叠加旧 recovery correction。无速度字段的好友/队友位置不凭空外推。孢子的同生命预测落点桥接直接更新 `Current`，继续由同一递推收敛；生命替换不得继承旧桥接。

默认构造 `NetworkPresentation()` 保留历史行为。普通二维远端 latest-motion 与官方路径一样，每帧按最新速度推进 `NetPosition` 并追随；该路径不再在60ms后停住。历史 buffered 路径仍有独立的60ms外推限额；`0..250`边界、按速度放宽的 teleport/epoch 判断和 controlled owner 的预测与 owned fallback 仍按项目策略处理。这里对齐的是普通远端运动递推，不代表原作所有分支逐字等价。原作普通玩家的 `NetMoveing` 并非只有远端调用；本地预测仍是项目集成选择。

对应位置：`NetworkPresentation.cs`、`BallApplication.CaptureNetworkScene`。相机中心、缩放没有因latest呈现增加额外平滑；方向箭头的后续独立修正见第10节。

latest 模式的动态孢子池增长现在迁移全部快照、已有运动状态和相关数组，按新增 feed 槽位整体后移 virus/cosmetic 索引，保留现有 Epoch、BornAt、CurPos、时钟与 owned 历史。专项验证在扩容前后对照已有实体连续性，随后 Capture 和 Advance/sample 热路径均为零分配。默认历史模式保留原有容量行为。

## 4. 主物理核结论与未闭合差异

详细原生证据见 [native/main-findings.md](E:/ballosballs4.0/analysis/2026-10-20-feel-alignment/native/main-findings.md)。fresh 采集时间为 `2026-10-20T10:58:03Z`，PID 和映射基址仅用于定位本次证据，不是跨进程常量。

14 个关键函数的新映射与旧 oracle 来源逐字节相同，包括 `Scene::Update`、`Player::Update`、`BallPlayer::Move/Feed/Break/ResetTogetherTime`、`BallMove::canEat` 和 `Player::EatSelfBall`。这证明这些函数体的同一性，不证明当前线上配置、调用入口或完整服务器等价。

| 核 | 与本次对齐相关的已知行为 |
| --- | --- |
| 主 `libscene / FixedScene` | 玩家每 40ms tick 两次约 20ms Move；普通孢子/刺球每 40ms 一次，Q20 阻尼 `907018`，约 `.865`；母、子球各用自身半径计算合球保护 |
| `libqcore / LibCore` | 另一条 20ms、`.93` 弹道路径；已分析分裂路径的子球使用母球半径，不直接替换主场景 |

确定反例：大球玩家的 200 分球在 `(100,100)` 静止，小球玩家的 100 分球在 `(101.5,100)` 以 `(50,0)` 向右移动。原生先更新大球玩家时，小球尚未移动就被吞噬，大球变 300；先更新小球玩家时小球逃出，仍为 200/100。E-009记录的旧Domain全体移动后交互，相同保存目标与普通公开Step均保留小球。该历史结果说明单独对齐局部公式不足；E-027的新政策改为逐球移动后即时交互，LegacyGlobal保留原合同。

原生 `Scene::UpdatePlayer` 还存在PRNG控制的正序/逆序遍历，运行开关和种子未确认。E-027明确选择PlayerIds正序作为项目MainPerBallV1政策，不声称它等于原作当前线上遍历。最小顺序反例使用空网格边界，后续真实非空网格案例补齐下表；这些客户端结果不证明原作在线服务器的权威调度。

### 4.1 非空网格的 11 个原生案例

`main-cells-native.json` 于 `2026-10-20T11:30:38Z` 归档，11 项案例断言全部通过。执行真实 ARM64 的 Player::Update、Move×2、RangeAreaCells、std::function 回调、Cell::EatByPlayer、SortList 插入、各对象移除、canEat、SetScore、BeBreak、原生球池/构造/addBall；只有分配/释放和内存复制为模拟器服务。夹具初始化网格、对象和空闲球池，上一视图矩形由原生ResetRect刷新；食物/孢子/刺回收池留空，析构回收不在覆盖内。

| 案例 | 原生结果 |
| --- | --- |
| 同格乱序插入食物/孢子 | food2、7、19，再feed3、8、17；质量仍200 |
| 较早格feed99、较晚格food2 | 先feed99，证明格顺序先于类别/ID |
| 当前200，敌ID2=160、ID3=140 | ID2失败，吃ID3后340；不重测ID2 |
| 交换上述敌球ID | 200→340→500，两敌移除 |
| 当前200吃食物1/孢子14，附近敌160 | 食物/孢子移除但仍200，敌保留 |
| 已满16碎片，当前200吃刺100再面对敌220 | 200→300，刺分身因容量返回，再吃敌→520 |
| 当前一球200吃刺100，有空闲球池 | 母球30，真实构造9个30分子球；子球未在当前Update移动 |
| 当前200向右初速度50，食物在旧内接矩形 | 缓存快路径移除；移动后直接canEat=0 |
| 当前10、近中心孢子14 | 缓存快路径移除；直接canEat=0 |
| 同格刺7=100、刺8=10，当前200且满碎片 | 先预筛刺8失败；吃刺7→300后不重筛，刺8保留 |
| 将第二颗刺放到后面的格子 | 较晚格看到新质量300，吃刺8后310 |

格子按y/x行优先；每格食物、孢子各按unsigned ID升序，再预筛选并依序消费刺。自己和敌人的BallList按真实unsigned BallID升序，不能直接等同于项目slot或Generation插入序。敌球只测一次，成功后即时增重仅影响后续候选；刺同格先筛选，跨格则看到之前的增长。普通type0刺生成的新球不加入当前玩家旧移动快照。

这些是客户端 `libscene` 的预测/本地语义。食物/孢子可被旧缓存矩形移除而不在此路径加质量，且快路径能绕过直接canEat的几何或质量门槛。E-027只移入有序候选、单次测试、刺预筛和生命快照等交互结构；权威食物/孢子消费继续严格Q20资格及一次加分。原作服务器结算、确认/纠正/回滚和线上调度仍需运行时证据。[兼容方案](E:/ballosballs4.0/analysis/2026-10-20-feel-alignment/native/interaction-compatibility-plan.md) 保留为设计来源，当前实施与格式合同见E-027。

### 4.2 补充8个原生优先级案例

E-031新增[priority-native.json](E:/ballofball/work/2026-10-20-feel-parity/priority-followup-e031/priority-native.json)，8/8通过，SHA256为`e1c688215eedca8f4c1fac4fe95f8c831c47ba52005a260c3942be0feb689d06`。完整输入、初始球列表、真实事件、最终质量及脚本/来源hash在附件；[专项报告](E:/ballofball/work/2026-10-20-feel-parity/priority-followup-e031/2026-10-20_reverse-bob-priority-report.md)区分原生运行结果与项目只读源码对照。

| 新例 | 原生结果 |
| --- | --- |
| 同owner同位置200/500分球争目标 | 低BallID的200球先移除食物/孢子并吃敌140到340，500球不取得共同目标 |
| 满16碎片争刺 | 低ID200先吃刺100到300，满容量不生玩家子球，再吃敌140到440；500球仍500 |
| 有容量时争刺 | 低ID200吃刺后变30，真实出生9球；后执行的500球吃敌140到640；新生球本次不移动 |
| 第一半步自合后处理网格/敌 | 首次Move入口150，合100后第二次Move入口250，食物/孢子移除后吃敌180到430；被合球不再移动 |
| 自合后先吃刺 | 150合100再吃刺100，母35；敌180保留，证明刺分裂先于敌球资格 |
| 跨owner前向增重 | 200依序吃owner2的140、owner3的240，最终580 |
| 跨owner不回扫 | owner2的240先失败，owner3的140成功到340；先前240仍保留 |
| 下一本方球重新取敌列表 | 本方200先拒敌ID2=240、吃ID3=140到340；随后本方500取得当前敌表，再吃剩余240到740 |

项目的owner-entry有序生命快照、Move×2/self merge→网格→敌owner/body单遍以及下一本方球重取敌表，与本轮证据静态吻合；没有据此追加生产优先级改动，也未声称8例均在新Domain测试中逐例执行。第一/第四例原生340/430与项目权威源码预期355/445的差异来自食物/孢子15分立即加分政策，不能将官方客户端不加分的路径直接搬成服务器规则。

### 4.3 在线参数边界

普通在线吐球的静态链已确认：`InitLibFreeType → FreeTypeClick → ReqFreeType(0) → NetUdpClient.ReqFeedType → ExternDllManager.FeedType`，与本地/UGC的SelfPlayerEvent共享门不同，见E-024。当前普通房的分支是否生效、`PlayerSpiting`/526配置及实际长按间隔仍缺live证据；早先进入比赛被拒绝的记录保留其时点，E-036后来已抓到Team活球，但未取得这些吐球字段。UGC按钮`ClickCountPerSec`、主库历史A/B初始127ms及严格60ms点吐窗口均不能代替本次普通房实测；E-036约10ms的SendOffset也只表示移动提交目标。80ms长按与吐球碰边停住/沿边滑动是现有项目选择。

## 5. Evidence

以下 E-001 至 E-010 的 `observed_at=2026-10-20`、`source_type=file`、`supersedes=none`。文件在共享工作区以外时，`artifact_path` 为其绝对证据路径；未移动封存来源。`R-*` 为本节后方可直接执行的复现命令。每项连接同号或相应 WI，见 scope。

| ID | source_ref / artifact_path | content_hash（SHA-256） | raw_excerpt / repro_command |
| --- | --- | --- | --- |
| E-001 | `E:\ballosballs4.0\analysis\2026-10-20-bob\artifacts\BobMainScript.loaded.dll` | `8c8752b40a00396c46a02b222f8d398e72a58ff4668c02883ad77d555ffdbc98` | 真实 IL 源程序集；R-01；WI-001 |
| E-002 | `E:\ballosballs4.0\analysis\2026-10-20-bob\managed-evidence\verified-il\GameSettingSystemPanel.il.txt` | `03b533b5557f3ec377bc0fb188f87f5ab72253baf7510a56c02c175122716059` | `SetTouchThresholdShow: Lerp(40,0,percent*.01)`；R-02；WI-002 |
| E-003 | `E:\ballosballs4.0\analysis\2026-10-20-bob\managed-evidence\decompiled\GameCoreCenter.decompiled.cs` | `4b877fbf13b650f1d6107296717427d49fc61ec369cfcd9604178ea9da6ff4bf` | `SendMove` 先严格 `>` 再累加，`RefreshSendOffset` 从 .04 起；R-02；WI-002 |
| E-004 | `E:\ballosballs4.0\analysis\2026-10-20-bob\managed-evidence\PlayerInGameButton.il.txt` | `2b73a361c4648dd7342dd7c39a3523ce92edc9228a9b20ed2a712012395739dd` | `OnClick/OnPress` 分支与 `DevideClickTypeSetting`；R-02；WI-002 |
| E-005 | `E:\ballosballs4.0\analysis\2026-10-20-bob\managed-evidence\DrawCircle.il.txt` | `69f5af62aabc04b40df7cbd8e1722838d67ae4b23ffdcae63e8e754e4b85f200` | `ATime=1.7`、系数 `.588+offset`；R-02；WI-003 |
| E-006 | `E:\ballosballs4.0\analysis\2026-10-20-bob\managed-evidence\ControlBase.il.txt` | `27d9482d3aaf4dc8d114443446ece369df786c80c5dc2708dd0ae67e374bd06a` | `NetMoveing`、`3E-05`、分段 dt 系数；R-02；WI-003 |
| E-007 | `E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\native\scene-fresh-verification.json` | `90f82f48ff84ad83ccca53ffbf134a87888ee310cd00712b0dfd33efd3551e33` | 14/14 函数 `identical=true`，每段映射与函数哈希；R-03；WI-004 |
| E-008 | `E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\native\main-order-native.json` | `413b4246fbaacf8376df2c9b2187b065ee0951130448114f29468dfcb29d05b5` | 正反顺序得到 300/dead 与 200/alive；R-03；WI-004 |
| E-009 | `E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\native\main-order-domain.json` | `ec58cecf79bed6bf7cd96600b0e22614a85e173a3abdb94df356d285c656efa5` | 相同目标与公开 Step 均 200/alive；R-03；WI-004 |
| E-010 | `E:\ballofball\work\2026-10-20-feel-parity\input-verification.json` | `18d6163afcf907b598243222e9fd90c0f0a108f57ea0fde6753a1056d80a332c` | `passed=true, checks=48, unityVersion=2022.3.62f3c1`；R-04；WI-005 |

### E-011

- title: 最新普通二维呈现专项通过。
- observed_at: 2026-10-20。
- source_type: command。
- source_ref: 下列 R-05 在本地 SDK 执行，退出码 0。
- content_hash: n/a。
- artifact_path: 最终相同专项结果已保存在E-020的domain-checks-final.log，含零分配计数。
- repro_command: R-05。
- raw_excerpt: `OFFICIAL_LATEST_PRESENTATION_CHECKS PASS native_motion_golden strict_thresholds latest_mass_removal births_epochs same_life_feed_bridge virus_cohort owned_fallback_unchanged cosmetic_locations hot_zero_alloc`；Advance/sample 与 Capture 均 `0 bytes`。
- linked_workitem: WI-005。
- supersedes: none。

### E-012

- title: 本轮验证日志与失败路径。
- observed_at: 2026-10-20，报告初稿记录点。
- source_type: log。
- source_ref: `E:\ballofball\work\2026-10-20-feel-parity\unity-body.log`、`unity-verification-4.log`、`domain-checks.log`、`domain-checks-all.log`。
- content_hash: n/a；此条记录早期多轮日志，最终固定快照与hash另见E-018/E-020，不以后续成功覆盖早期失败。
- artifact_path: 本条source_ref列出的早期日志；最终归档见E-018/E-020。
- repro_command: R-04、R-05；完整 domain 分组使用 `--official-feel-checks`。
- raw_excerpt: input 48、movement cadence 28、body visual 和 camera 单项 PASS；旧分身方向检查和 NativeFeedPulse NoBirth 断言分别中止了早期完整分组。NoBirth 固定容量旧 fixture 随后已修正；`--official-feel-checks` 聚合继续执行其余组后，仅报告 NativeFeedPulseChecks 历史 held 精确快照失败。既有 `a9403b2` 的 30 分衰减地板历史兼容缺口见 E-013。
- linked_workitem: WI-005。
- supersedes: none；后续成功记录应追加，保留失败记录。

### E-013

- title: 既有衰减地板没有区分历史物理版本。
- observed_at: 2026-10-20。
- source_type: command。
- source_ref: `git show a9403b2` 与当时 `IngestionRules.cs:18`、`MatchSimulation.cs:909`；当前已由E-027增加独立政策，旧行号仅定位历史观察。
- content_hash: n/a；Git 对象 `a9403b231fd228e1646a8bf3906bac2824814f9c` 为固定来源。
- artifact_path: n/a。
- repro_command: `git -C 'E:\ballofball' show a9403b2 -- unity_ball/Assets/Ball/Domain/IngestionRules.cs unity_ball/Assets/Ball/Domain/MatchSimulation.cs`。
- raw_excerpt: `MinimumMassToEatSpore = 30f`；衰减条件增加 owner 总质量大于该地板，并将衰减结果钳制到该地板，没有配置/PhysicsRevision 分流。列级探针确认历史held的物理/权威owned/预测owned哈希各有137/480行不同；全部动作trace与deadline一致，详见E-019。
- linked_workitem: WI-004,WI-005。
- supersedes: none。

### E-014

- title: 箭头旧实现观察，普通2D已由E-023/E-026更新。
- observed_at: 2026-10-20。
- source_type: command。
- source_ref: `E:\ballofball\unity_ball\Assets\Ball\Runtime\Presentation\WorldRenderer.Direction.cs`、项目 `AGENTS.md:598`。
- content_hash: n/a；本轮只读代码观察。
- artifact_path: n/a。
- repro_command: `rg -n 'StableMovementAxis|Mathf.Exp|Mathf.Clamp|540|nearThreshold' 'E:\ballofball\unity_ball\Assets\Ball\Runtime\Presentation\WorldRenderer.Direction.cs'`。
- raw_excerpt: 本条历史观察时存在共享目标、近目标滞回、逐球缓存方向、指数角度插值和角速度钳制。当前只有3D保留该路径；普通2D现使用每球Velocity及完整Quaternion，见E-023/E-026。上述命令读取当前源码，不重建历史观察。
- linked_workitem: WI-003。
- supersedes: none。

### 复现命令

R-01：核验程序集及基线，不改写来源。

```powershell
git -C 'E:\ballofball' rev-parse --short main
Get-FileHash -Algorithm SHA256 -LiteralPath 'E:\ballosballs4.0\analysis\2026-10-20-bob\artifacts\BobMainScript.loaded.dll'
```

R-02：重查保存的输入与呈现证据。ILSpy 如需重新导出，使用 `E:\ballosballs4.0\analysis\2026-10-20-bob\tools\ilspycmd.exe` 和 E-001，先设置 `DOTNET_ROOT=E:\ballofball\tools\dotnet`；这些文件只说明客户端方法，不补足当前在线配置。

```powershell
rg -n 'SetTouchThresholdShow|ldc.r4 40|ldc.r4 0|SetJostickOffsetShow' 'E:\ballosballs4.0\analysis\2026-10-20-bob\managed-evidence\verified-il\GameSettingSystemPanel.il.txt'
rg -n 'SendMove\(|timeoffset|RefreshSendOffset|NewUpdateScene|MoveBall\(' 'E:\ballosballs4.0\analysis\2026-10-20-bob\managed-evidence\decompiled\GameCoreCenter.decompiled.cs'
rg -n 'OnClick|OnPress|DevideClickTypeSetting' 'E:\ballosballs4.0\analysis\2026-10-20-bob\managed-evidence\PlayerInGameButton.il.txt'
rg -n 'ATime|0.588|1.7' 'E:\ballosballs4.0\analysis\2026-10-20-bob\managed-evidence\DrawCircle.il.txt'
rg -n 'NetMoveing|3E-05|DeltaTime10|DeltaTime20|DeltaTime30|DeltaTime50' 'E:\ballosballs4.0\analysis\2026-10-20-bob\managed-evidence\ControlBase.il.txt'
```

R-03：新映射、函数同一性与更新顺序。需要本机 Python 已有 Unicorn、Capstone、pyelftools；完整边界和源码散列在 native 附件。重跑会更新派生结果，比较前先保留现有 JSON。

```powershell
& 'C:\Program Files\Python313\python.exe' 'E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\native\verify_fresh_scene.py' 'E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\scene-runtime.json'
& 'C:\Program Files\Python313\python.exe' 'E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\native\replay_main_order.py'
& 'C:\Program Files\Python313\python.exe' 'E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\native\replay_main_cells.py'
& 'E:\ballofball\tools\dotnet\dotnet.exe' run --project 'E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\native\order-domain\OrderProbe.csproj' -- 'E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\native\main-order-domain.json'
```

R-04：真实 Unity 验证入口为 `Ball.Editor.OfficialInputVerification.Run`、`OfficialMovementCadenceVerification.Run`、`OfficialBodyVisualVerification.Run`；整组入口为 `Ball.Editor.OfficialFeelVerification.Run`。本轮使用本机 Unity 2022.3.62f3c1 的 batch `-executeMethod` 执行，`-officialInputReport` 与 `-officialMovementCadenceReport` 分别指定两个JSON，`-logFile` 指定独立日志；完整命令与退出记录见E-018。该Editor验证通过不等同于使用仓库HEAD指定的Unity6000成功构建。

R-05：本地 .NET 专项。

```powershell
& 'E:\ballofball\tools\dotnet\dotnet.exe' run --project 'E:\ballofball\server\tests\Ball.DomainChecks.csproj' --no-restore -- --official-latest-presentation
& 'E:\ballofball\tools\dotnet\dotnet.exe' run --project 'E:\ballofball\server\tests\Ball.DomainChecks.csproj' --no-restore -- --official-feel-checks
```

### E-015

- title: 当前首页进程的固定步长与摇杆发送配置只读采样。
- observed_at: 2026-10-20T19:25:08.149689+08:00。
- source_type: file。
- source_ref / artifact_path: `E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\runtime-settings.json`。
- content_hash: `673a9a6f40bab79c280a42c668bdb42e9ccb16fdc6a5dfb412097d77c83d3afa`。
- raw_excerpt: `fixedDeltaTime=0.01999999955,timeScale=1,JostickOffset=0.00999999978,SendOffset=0.03999999911,errors=[]`。
- repro_command: `py -3.13 E:\ballosballs4.0\analysis\2026-10-20-bob\runtime.py E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\runtime_settings.js --pid <current-target-pid> --output <new-evidence-path> --timeout 15`；运行前以 adb 核对实际 PID，输出必须为新文件。
- linked_workitem: WI-002,WI-005；finding: F-001。
- limitations: 截图 `phone-runtime-settings.png` 确认处于首页弹窗，未观测普通房生效分支或长按吐球节奏；仅读取标量，未调用 gameplay 方法。
- supersedes: none；补充此前缺少真机固定步长与当前配置的证据。

### E-016 至 E-020：最终原生与本地验证归档

以下均 `observed_at=2026-10-20`、`source_type=file`、`supersedes=none`，是最终保存的观察；E-018更新E-012的最终状态但保留原失败日志。各行给出固定文件SHA256，不将报告自身hash写回报告。

| ID | source_ref / artifact_path | content_hash（SHA-256） | raw_excerpt / repro_command / linked_workitem |
| --- | --- | --- | --- |
| E-016 | `E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\native\main-cells-native.json` | `b35b9e3a47f83b196f87a118adaefef1c5b57059adae5ca644fa64a5e65d4ab6` | 11/11真实非空网格消费链；脚本SHA256 `2172c3fb50d0acda1a43ab554eda8e7fae57576946e9b7bf3ec489f457d25c53`；R-03；WI-004 |
| E-017 | `E:\ballofball\work\2026-10-20-feel-parity\movement-cadence.json` | `eaefa8f853de266df90397485e8e7c1afe3a4bf83c65a6e83ca8cb2e84662492` | `passed:true,checks:59,controls:9,actions:4,legacyInputs:5`；E-010输入JSON仍48且passed:true；R-04；WI-002,WI-005 |
| E-018 | `E:\ballofball\work\2026-10-20-feel-parity\unity-verification-final.log` | `5c4628812249c1a7cdd56ab9c3346691643e3bc1fbf1649adb299d1c08b18647` | `OFFICIAL_FEEL_VERIFICATION PASS input body_visual camera gameplay network`，`return code 0`；R-04；WI-005 |
| E-019 | `E:\ballosballs4.0\analysis\2026-10-20-feel-alignment\native\feed-held-fixture-diff.json` | `f6a370f0c573ac50a3286a2b5b9cf1a8bdfacd761342e2d7d96d2056a5fd9522` | `480/480,differingRows=137,columnDifferences=[0,0,0,137,137,137,0,0,0]`，始于30分frame23/tick50；native附件的FeedFixtureProbe命令；WI-004,WI-005 |
| E-020 | `E:\ballofball\work\2026-10-20-feel-parity\domain-checks-final.log` | `29142203848503255c27546884a894777ef83f78102b8939c1b1b2a500b9fdec` | `--official-feel-checks` 18/19，唯一失败NativeFeedPulseChecks.HeldBeforeSourceFixture，非零退出；R-05；WI-005 |

E-018原始启动参数保存在日志头部，执行方法为 `Ball.Editor.OfficialFeelVerification.Run`，使用真实工程和独立日志；结果末尾明确返回0。E-019直接编译采样时的全部Domain源文件并保存源码SHA256，解释失败列而不替换旧fixture。E-016各案例输入、事件、移除/质量/出生结果与模拟边界完整保留。

### E-021：Windows构建失败，无新可执行文件

- title: 当前机器的构建前置检查失败。
- observed_at: 2026-10-20。
- source_type: file。
- source_ref / artifact_path: `E:\ballofball\work\2026-10-20-feel-parity\unity-windows-build.log`。
- content_hash: `ee14ab3b961b8a1e192f99f42e42e07bfe5b5d9aa39b973313ae6e194bca52cb`。
- raw_excerpt: `Unity splash setting was not applied`；`Packaged DevelopmentServer.json must contain a valid HTTP(S) businessEndpoint`；`Build Finished, Result: Failure`；`return code 1`。
- repro_command: 原始batch参数见该日志头部，临时 `OfficialFeelVerification.BuildWindows` 包装调用现有 `NetworkVerification.BuildWindows`；临时包装已删除，保留Run验证入口。只读核对可执行 `git -C 'E:\ballofball' show HEAD:unity_ball/ProjectSettings/ProjectVersion.txt` 和 `rg -n 'DevelopmentServer' 'E:\ballofball\.gitignore'`。
- linked_workitem: WI-005,WI-006。
- limitations: 本机仅安装Unity2022.3.62f3c1；HEAD指定6000.3.26f1，用户此前已本地改成2022，保留该改动。Apply尝试关闭show/showUnityLogo后检查仍失败；Assets中无DevelopmentServer.json，该本地配置及meta被.gitignore第68/69行忽略。没有新exe交付，不将Editor PASS表述为构建成功。
- cleanup: 已撤回本轮构建对原先clean的ProjectSettings.asset的全量重序列化，`git diff --exit-code`返回0；仅删除本轮临时BuildWindows包装，保留验证Run。未重置用户已有ProjectVersion或其他脏改动。
- supersedes: none。

### E-022：取消触点修复后的完整验证（历史源码）

- title: VirtualStick取消路径修复及postreview Unity整组通过。
- observed_at: 2026-10-20。
- source_type: file。
- source_ref / artifact_path: 下表三个新文件；保留E-010/E-017/E-018旧文件及hash。
- repro_command: R-04的Run入口，日志头保存实际batch参数；本次输出使用独立postreview文件名。
- raw_excerpt: `OFFICIAL_INPUT_VERIFICATION PASS checks=83`；movement `checks=59`、controls9/actions4/legacyInputs5；body/camera/GameplayRegression/NetworkVerification与总入口PASS；`return code 0`。
- linked_workitem: WI-002,WI-005,WI-006。
- supersedes: none；补充修复后的最终状态，不覆写早期观察。

| artifact_path | content_hash（SHA-256） | 结果 |
| --- | --- | --- |
| `E:\ballofball\work\2026-10-20-feel-parity\unity-verification-postreview.log` | `130d0c04ed851f584c868f9468568c0cd3e0548570b20404d97a7aeb011208e7` | 完整PASS链，真实进程退出0 |
| `E:\ballofball\work\2026-10-20-feel-parity\input-verification-postreview.json` | `9bfe36475d3c2f7d515ce7515d896796a0abd4b03856ada8441f5f7d1146108b` | passed:true，83 checks，含真实EventSystem释放派发 |
| `E:\ballofball\work\2026-10-20-feel-parity\movement-cadence-postreview.json` | `eaefa8f853de266df90397485e8e7c1afe3a4bf83c65a6e83ca8cb2e84662492` | passed:true，59 checks，9/4/5 |

首轮postreview的测试fixture缺少BaseInputModule.OnEnable生命周期，导致eventSystem=null，退出1；原日志/JSON另存 `unity-verification-postreview-attempt1.log`、`input-verification-postreview-attempt1.json`。补齐fixture生命周期后整组通过，没有弱化生产输入校验。验证前后ProjectSettings/Packages逐文件hash一致，ProjectSettings.asset干净，用户既有lock/version改动未变。

## 6. Findings

### F-001：输入设置映射与移动门控可以从真实 IL 还原

- severity: n/a_re；category: reverse_algo；status: validated。
- evidence_ids: [E-001, E-002, E-003, E-010, E-012, E-015, E-017, E-018, E-022, E-024, E-026]。
- location: `GameSettingSystemPanel.SetTouchThresholdShow`、`GameCoreCenter.SendMove/RefreshSendOffset`；本地 `ControlSettings`、`BallApplication.FixedUpdate`。
- impact: 屏幕拖拽门槛和发送时机影响起杆、转向及快速改方向；不应把目标间隔直接当作恒定实际采样周期。
- confidence: high；residual_risk: 首页进程已观测 `.01`，进入具体房间后仍可能覆盖配置。
- repro_steps: 按 R-02 核查 IL，再通过 R-04 验证真实组件的严格门控和保留额度。
- remediation: 已实现上述映射和门控；真机延迟不由 Editor 结果代替。
- E-028补证边界: 新原生证据确认整数degree/power、361项Q20表和power乘10485的合同；本阶段尚未接入本地输入，因此现有输入179项PASS不代表该字节合同已经对应。

### F-002：离散动作应与移动修订分开提交并保留顺序

- severity: n/a_re；category: design；status: validated。
- evidence_ids: [E-004, E-010, E-012, E-017, E-018, E-020, E-022, E-024, E-026]。
- location: `PlayerInGameButton`；本地 `GameInput.actions`、`HoldButton`、`RoomConnection.SubmitAction`。
- impact: 同帧多个动作不丢边沿，动作提交不改变已锁存的移动方向和节奏。
- confidence: high；residual_risk: FIFO/Action-only 是对既有项目协议的对应实现，不表示原作使用相同传输格式。
- repro_steps: R-02 复查点击/按下分支；R-04 检查真实 ScreenUI、取消、同帧队列和方向锁存。
- remediation: 已接入真实OnClick点吐、存活资格前置的分身门及UI点击资格；E-026完成该阶段Unity整组验收，E-031完整回归继续通过，早期.NET真实UDP action-only专项见E-020。可靠FIFO为项目保留策略。

### F-003：普通半径变化使用固定期限和捕获系数

- severity: n/a_re；category: reverse_algo；status: validated。
- evidence_ids: [E-002, E-005, E-012, E-018, E-028]。
- location: `DrawCircle`；本地 `BodyVisualState.Advance`、`WorldRenderer`。
- impact: 连续吞噬、合球和微小增重的显示响应不同于简单指数平滑；期限、阈值和 retarget 次序均影响观感。
- confidence: high；residual_risk: 特殊皮肤、特殊模式和 3D 表现另行分析。
- repro_steps: R-02 核查常量和设置缩放；R-04 执行固定数值、连续增重、阈值、结束帧和真实 renderer 移除检查。
- remediation: 已实现普通路径，默认merge offset为0；E-028由`Time.time`驱动绝对float期限，修复运动delta裁剪对半径时钟的影响，真实renderer低帧率、漏渲染、静止时钟及owned身份迁移均通过。

### F-004：普通二维位置是最新网络锚点加一层 CurPos 递推

- severity: n/a_re；category: reverse_algo；status: validated。
- evidence_ids: [E-001, E-003, E-006, E-011, E-018, E-020]。
- location: `ControlBase.NetMoveing`、`GameCoreCenter.MoveBall/NewUpdateScene`；本地 `NetworkPresentation`。
- impact: 远端质量和死亡不再等待历史播放；位置误差由单层原作递推处理，同生命孢子桥接不叠第二套 correction。
- confidence: high；residual_risk: 本项目保留 60ms 外推上限、边界、teleport 防护及 owned 预测，不声明全对象逐字相同。
- repro_steps: R-02 核查收包和运动方法；R-05 对照独立手算黄金值、严格阈值、生命周期、孢子桥接和零分配检查。
- remediation: 普通二维显式启用；默认构造与 owned fallback 保留原行为。

### F-005：局部原生规则一致不能消除世界交互顺序差异

- severity: n/a_re；category: design；status: validated。
- evidence_ids: [E-007, E-008, E-009, E-016, E-025, E-027]。
- location: native `Player::Update` RVA `0xaa66c`、`Scene::UpdatePlayer` RVA `0x9f280`；本地 `MatchSimulation.Step`。
- impact: 同 tick 中近距离追吃可以出现大球 300/小球死亡与大球 200/小球存活的确定差异。
- confidence: high；residual_risk: 已补11个非空网格案例，但当前线上PRNG开关/种子、服务器权威调度/结算及特殊类型/回收仍未知。
- repro_steps: R-03 重建/比对 fresh 函数，并运行原生正反顺序及当前 Domain 最小反例。
- remediation: 已实施独立MainPerBallV1及稳定生命顺序，贯通replay/checkpoint/hash/owned；97项交互和四政策网络矩阵通过。PlayerIds正序及Main末尾衰减明确为项目政策，原作PRNG与衰减时机未证实，见E-027。

### F-006：当前普通房长按节奏尚未闭合

- severity: n/a_re；category: reverse_algo；status: candidate。
- evidence_ids: [E-001, E-003, E-007, E-024]；补充来源为native附件的历史FeedType oracle；普通在线caller已由E-024静态确认。
- location: `GameCoreCenter.AutoSpiting/PlayerSpiting`、`HTimeTool.isLibFreeType`、`SceneMgr::FeedType`、526 配置。
- impact: 不能把 UGC ClickCountPerSec、历史抓包均值、实时任意 native 值或用户选择的 80ms 直接标成原作普通房官方间隔。
- confidence: medium。
- repro_steps: 复查E-024静态分流；后续需在可进入的真实普通房观测实际调用分支和生效配置，再复测长按节奏。
- remediation: 保留现有项目 80ms 策略，暂不据未证实的值改物理或线上配置。

### F-007：既有衰减地板存在历史快照兼容缺口

- severity: n/a_re；category: design；status: validated。
- evidence_ids: [E-012, E-013, E-019, E-020, E-027]。
- location: `IngestionRules.MinimumMassToEatSpore`、`MatchSimulation` 衰减分支；`NativeFeedPulseChecks.HeldBeforeSourceFixture`。
- impact: E-019/E-020记录未版本化地板造成旧held的137/480行物理及两种owned哈希差异；E-027已通过独立DecayPolicy消除该旧夹具回归，480行原expected不变。
- confidence: high；residual_risk: 无标记的中间地板checkpoint/replay/codec1/2与更早Legacy共用版本，payload本身不能识别来源；本次没有自动迁移。
- repro_steps: E-013保留历史补丁；按E-027执行 `--official-feel-checks`、`--physics-policies` 和四政策full/owned对照。
- remediation: 已增加Legacy=0/SporeFloor30=1、独立配置标记、owned codec3及协商，新房间显式1/1，旧缺字段按0/0。部署前仍需按明确来源清单迁移中间存档，并一致处理room spec与Node provision identity；不能按质量、时间或payload猜测。

### F-008：普通箭头使用每球速度和缓存百分比Quaternion

- severity: n/a_re；category: reverse_algo；status: validated。
- evidence_ids: [E-014, E-023, E-026]。
- location: `ControlPlayer.ArrowUpdate`、`UINetData.BallArrowRotatePercent`、main `Move/ToMsgBall`；本地`StableMovementAxis`和`ControlSettings.ArrowRotatePercent`。
- impact: 惯性、分身和分离时的速度方向不同于共享目标；首次更新、静止保向及设置缓存也会改变箭头转向。完整旋转的right/up必须分别投影，不能由投影right的垂线替代up。
- confidence: high；residual_risk: 当前曲尾轮廓、1..5预设、显隐及3D路径是保留的项目行为；Editor Transform对照不证明原作真机所有prefab/引擎版本下的画面等价。
- repro_steps: E-023原生Move/ToMsgBall数例证明速度来源；E-026以真实Transform递推及24帧逐顶点投影核验本地算法。
- remediation: 普通2D已按Velocity、严格sqrMagnitude>.001、捕获系数和完整Quaternion实现；输入/移动/箭头与Unity整组通过。特殊模式及真机逐帧对照仍需继续。

### F-009：客户端网格消费不能直接等同于服务器权威结算

- severity: n/a_re；category: reverse_algo；status: validated。
- evidence_ids: [E-007, E-016, E-025, E-027]。
- location: RangeAreaCells `0x9e038`、Cell::EatByPlayer `0x991e4`、Player::Update `0xaa66c`、ResetRect `0xb4ea0`。
- impact: unsigned BallID顺序、候选只测一次、同格刺预筛选与新生球快照会改变本地消费链；食物/孢子缓存快路径又能在直接canEat失败时移除且不在这里加分。照搬为权威Domain会混淆预测移除与结算。
- confidence: high；residual_risk: 只证明客户端libscene路径，当前在线确认/纠正/回滚、服务器调度与特殊类型/析构回收未覆盖。
- repro_steps: R-03执行replay_main_cells.py，核查11个案例的事件和后置原生canEat查询，详见第4.1节。
- remediation: MainPerBallV1已落实稳定key、格内有序单次消费、同格刺预筛和新生球快照边界；权威消费保持严格资格和一次结算。新旧政策由格式与网络能力隔离，full/owned计数缓存及未来导入ID碰撞已修复，见E-027。

### F-010：主刺吞孢子必须在每颗消费后立即分刺

- severity: n/a_re；category: reverse_algo；status: validated。
- evidence_ids: [E-028]；原生十例与独立SHA256清单见该节附件。
- location: 主`Scene::UpdateFeedWheel` `0x9e420`、`Wheel::Break` `0xb0a38`；本地`AdvanceMainWorldProjectiles/ResolveMainWheelFeeds`。
- impact: 200分刺吞两颗14分孢子时，原生先分107+107、母刺再变121；旧集中消费/排队分刺得到57/114/57共三刺，并改变推力方向与子刺第一步。
- confidence: high；residual_risk: 普通type0和指定输入已验证；固定64容量差异已由E-031的独立V1政策修复，Legacy64保留旧语义；浮点/Q20容差、特殊刺及完整回收仍有边界。
- repro_steps: 执行E-028的`replay_main_wheel_flow.py`并核对10例事件，再运行`--main-wheel-interactions`和`--official-feel-checks`。
- remediation: MainPerBallV1先移动全部孢子，再按入口刺生命快照逐刺移动、完整预筛候选、逐孢子即时Break；新生刺下次参加世界弹体阶段，同次仍可参加后续玩家吞噬。LegacyGlobal保留旧结果，公开Step接线和40项检查通过。

### F-011：相同二维方向不代表相同原生力度状态

- severity: n/a_re；category: reverse_algo；status: validated。
- evidence_ids: [E-029]；该证据项包含独立逐对原生执行oracle、真实双碎片执行和本地验证三种来源。
- location: `Scene::Move` `0xa40c8`、`BallPlayer::Move` `0xb17b0`；`NativeSteeringRules`、`NativeHumanSteering`和`MatchSimulation.MovementPower`。
- impact: `way=360,power=100`与STOP均为零向量，但原生两个碎片的首次回拢速度约相差3.33倍；仅保存Direction、向量长度或32767量化会改变输入、恢复和预测。极小样本松手恢复旧大力度也会产生可见跳变。
- confidence: high；residual_risk: 36,461对解码逐位一致，float项目与原生双碎片8tick最大位置误差约`4.58e-5`，非完整轨迹逐位相同，未证明线上服务器或真机等价。
- repro_steps: 核对E-029独立oracle摘要与双碎片事件，运行`--native-steering`、`--native-steering-network`及`OfficialFeelVerification.Run`。
- remediation: 原生SET保存精确方向和独立整数力度；KEEP、恢复和预测共同保留，STOP/raw SET/所有权清理共同清除；协商独立能力并使用精确动作向量，旧raw字节保持兼容。

### F-012：已接受拖拽的精确零必须覆盖旧锁存方向

- severity: n/a_re；category: reverse_algo；status: validated。
- evidence_ids: [E-030]；包含原作`UITouchControl.Update/ResetJoystick`与`GameCoreCenter.Move/SendMove`的IL，以及修复前实际Unity失败和修复后真实组件130项检查。
- location: `GameInput.SetDraggedTouchDirection`、`VirtualStick.UpdateFromScreen`与`ReleasePointer`。
- impact: 拖拽先向+X、再回基座精确中心后，旧实现松手会恢复约`(0.8761904,0)`并重新移动；原作拖动时写当前零，释放只复位外观，不恢复旧向量。
- confidence: high；residual_risk: 本地Editor覆盖16种native/raw、固定/浮动与四类释放组合，尚无匹配Player真机手感对照。
- repro_steps: 阅读`followup-stick-geometry/accepted-center-audit.md`；核对`stick-geometry-e030-before.json`的实际失败，再以修复后完整Unity入口执行130项几何检查。
- remediation: 已实施独立accepted-drag入口，在正常`SetTouchDirection`之后保存本次原始方向（含零）；保留通用noncenter-zero fallback、点击停球与正常移动cadence。

### F-013：64是原生刺池块大小，固定世界上限会改变分刺

- severity: n/a_re；category: reverse_algo；status: validated；implementation_status: implemented_in_E031。
- evidence_ids: [E-030,E-031]；E-030固定原生五例及修复前Domain四例；E-031另以807项Domain、真实UDP/WS和1685项Unity容量检查验收实施。
- location: 原生`Scene::Scene` `0xc2e40`、`DynamicObjectPool<BallWheel>::new_object`、`Wheel::Break`；项目`MatchSimulation.FreeVirusSlot/BreakWheel`。
- impact: E-030修复前64刺时母刺200吞14，原生扩容后母/子107、世界65刺，旧项目母214；再吞一颗原生母121/子107，旧项目母228。E-031 V1现按64槽扩块保留原生质量链，Legacy64保留该历史分支。
- confidence: high；residual_risk: 已证明保存客户端主库普通type0行为；未证明线上房间随后不调整参数，未覆盖OOM、特殊类型或UINT32编号环绕。
- repro_steps: 按`followup-capacity/2026-10-20_reverse-wheel-capacity-report.md`执行原生容量、完整构造与独立Domain探针，使用该专项冻结的原源码身份。
- remediation: E-031已贯通独立容量政策、六数组/scratch/grid、checkpoint/replay/hash、协议、复制/呈现和新旧peer准入。新工厂显式V1，缺省/历史标记继续Legacy64；10000是工程界限，不是原生总量上限。

### F-014：容量扩展必须保持独立政策和完整生命周期合同

- severity: n/a_re；category: design；status: validated；implementation_status: implemented_in_E031。
- evidence_ids: [E-030,E-031]。
- location: `VirusCapacityRules`、`MatchSimulation`六数组、`RoomCheckpointStore`、`RoomActor`准入、`ReplicatedScene`和`NetworkPresentation`。
- impact: 第65/129颗刺既能出生、持久化和经真实UDP/WS传输，又保留旧状态/epoch/时钟及未协商peer的拒绝边界；同时修复WS观战camera发送缺失Timing时的实际空引用。
- confidence: high；residual_risk: 10000为工程保护，原生OOM/特殊刺/编号环绕和线上服务器实现仍未覆盖。
- repro_steps: 以第15节新标签运行verify-e031；旧53份二进制图像保持原字节，新envelope4严格校验六数组/政策；实际renderer两模式高槽像素和生命周期检查。
- remediation: 已实施并完成E-031最终.NET、业务及Unity验收，历史失败不覆盖。

### F-015：当前球不回扫，下一本方球重取敌方当前列表

- severity: n/a_re；category: reverse_algo；status: validated。
- evidence_ids: [E-016,E-031]；其中新增8例有真实指令轨迹及对应Player::Update静态证据。
- location: `Player::Update` `0xaa77c/0xaaa54/0xaaa74/0xaaac8/0xaab78/0xaac28`。
- impact: 低BallID本方小球可先于大球取得共同目标；刺爆后立即改变当前资格；先前失败目标可能留给下一本方球，而不是本次增重后回扫。
- confidence: high；residual_risk: 项目对应仅本轮只读审计，未新增逐例Domain运行；线上owner遍历、可见列表和服务器权威规则仍未知。
- repro_steps: 运行priority-followup-e031/replay_priority_followup.py，使用新输出保留冻结JSON；8例及边界见第4.2节。
- remediation: 当前MainPerBallV1静态结构吻合，未发现新确定优先级缺陷；项目严格权威食物评分单列。

### F-016：普通相机的大帧delta差异已由E-032对齐

- severity: n/a_re；category: reverse_algo；status: validated；implementation_status: implemented_in_E032。
- evidence_ids: [E-031,E-032]；原作BOBGameData.UpdateTime/CameraFollow.Update2D的IL、修复前反例及E-032真实组件和连续吐球吃回验证。
- location: `BOBGameData.il.txt:1707` Method0x0213、`CameraFollow.il.txt:502` Method0x0250；E-031 `WorldRenderer.cs:480/657`。
- impact: 原作直接`Clamp01(Time.deltaTime*5)`，E-031先把delta裁到0.1；0.2秒帧系数1与0.5。真实Before最大误差4.0204773、实际退出1；修复后普通2D与历史3D共96项最大误差均0。
- confidence: high（IL及真实组件对照）；residual_risk: .10秒半径缓冲仍为本地政策；16组真实吐球吃回量化差异见E-032，不外推为原作线上网络或用户存在抖动。
- repro_steps: 第16节`verify-e032.ps1`新标签；完整authority→wire→prediction/presentation→renderer对照使用真实出生及自然吃回，不以人工mass pulse替代。
- remediation: 普通2D zoom使用完整帧delta，严格.01门及3D保留；E-032完整Unity通过，组合42634项/16组通过。

### F-017：普通2D取景移除非官方小半径缓冲

- severity: n/a_re；category: reverse_algo；status: validated；implementation_status: implemented_in_E033。
- evidence_ids: [E-005,E-032,E-033]。
- location: `GameCoreCenter.GetPlayerView` Method0x12b9、`DrawCircle.get_ViewRadius`、`WorldRenderer.RenderCore`。
- impact: 官方非ZoomScale分支以呈现位置加减立即更新的目标Radius构造bounds；本地0.10秒半径响应使吐球/吃回期间取景不同。E-033修复前16组实测差异保留，修复后同输入16组的中心及zoom最大误差均为0。
- confidence: high；residual_risk: 动态ZoomScale皮肤、OffsetRight、特殊模式、全局viewscale变更及官方实时网络尚未以本组夹具证明。
- repro_steps: 以新标签执行`verify-e033.ps1 -Target Unity -Label e033-rerun`；Before专用于已记录的旧filter源码，不能在修复后当作预期失败运行。
- remediation: 普通2D直接使用`BodyVisualState.DisplayRadius`；保留可见半径动画、非线性zoom、严格.01门及历史3D。以真实权威吐球自然吃回的公式对照取代人工mass pulse的“抑制抖动”阈值测试。

### F-020：轮盘真实派发必须保留严格float阈值与模块选择

- severity: n/a_re；category: reverse_algo；status: validated；implementation_status: implemented_in_E035。
- evidence_ids: [E-024,E-026,E-035]；官方IL/ARM64与鼠标阈值只读值、安装的UGUI源码，以及实际EventSystem派发红绿互证。
- location: `UICamera.ProcessPress/ProcessTouch`、`GameSettingSystemPanel.SetTouchThresholdShow`、`OfficialStandaloneInputModule.ProcessDrag/Configure`、`ScreenUI`。
- impact: UGUI整数`>=`会在40px等值时提前启动，或将39.6px四舍五入后拒绝39.8px；鼠标误用触摸设置也改变轮盘启动。只添加Official而让enabled plain仍被EventSystem选中，会继续走旧门槛。
- confidence: high；residual_risk: 只对齐同目标启动门，目标切换的官方`last/current`独立分支、真机触摸采样及线上时序未由本测试证明。
- repro_steps: 第20.5节以新Label运行`verify-e035-configuration.ps1 -Target Unity`；真实`BaseInput.inputOverride → module.Process`驱动raycast、press、drag和release，非直接调用目标回调。
- remediation: 仅轮盘使用触摸40..0px/鼠标4px严格float门；保留accepted raw-first相同owner连续性与base派发。初始化重用Official并移除exact plain，需继承时复制完整序列化配置并显式保留inputOverride/enabled，已enabled Official保留自身配置。最终25例247项及完整Unity通过，含实际hover事件，GameInput旧epsilon不变。

## 7. Paths

### P-001

- title: 输入设置到本地动作提交。
- path_type: callflow。
- start: 玩家拖动轮盘或点击分身/吐球。
- goal: 保持屏幕阈值、已提交方向、动作顺序和移动门控一致。
- steps:
  1. 由百分比设置生成屏幕像素阈值和目标发送间隔；raw同目标拖拽严格超过阈值，已获EventSystem接受的拖拽不增加第二道门；evidence: E-002,E-003,E-024,E-026；finding: F-001。
  2. 轮盘锁存方向，固定更新严格门控提交移动；evidence: E-003,E-010,E-012；finding: F-001。
  3. 完成OnClick点吐；分身先检查活球再通过严格60ms/十次窗，点击资格处理取消/长按/区外；FIFO保存已获准动作；evidence: E-004,E-024,E-026；finding: F-002。
  4. `SubmitAction` 进入既有可靠动作流，不增加移动修订；evidence: E-012；finding: F-002。
  5. 原生整数way/power与精确动作向量分别进入协商通道；独立power贯通authority、Owned、baseline、checkpoint和replay；tiny power0松手保留最新原始样本；evidence: E-029；finding: F-011。
  6. 已接受轮盘拖拽经独立入口保存当前原始样本，含精确零；正常up、raw ended/canceled和UI释放保留该最新值，不生成点击force-send；evidence: E-030；finding: F-012。
  7. `ScreenUI`配置实际可选Official模块；`BaseInput.inputOverride → module.Process → raycast/press → ProcessDrag`对轮盘应用严格float门，accepted same-owner直接继续，再由base完成拖动/点击/释放；evidence: E-024,E-026,E-035；finding: F-020。
- residual_risks: Editor/本地协议验证不证明真机触控、网络延迟或普通房 live 参数相同。

### P-002

- title: 已验证快照到普通二维画面。
- path_type: callflow。
- start: `ReplicatedScene` 提交最新已验证状态。
- goal: 最新质量/生命与连续运动、半径动画共同呈现。
- steps:
  1. 原作普通收包更新 NetPosition，保留同生命 CurPos；evidence: E-003,E-006；finding: F-004。
  2. 每帧先推进网络锚点，再按严格平方阈值递推一次；evidence: E-006,E-011；finding: F-004。
  3. 最新score触发固定1.7s绝对`Time.time`期限，移除立即隐藏；真实renderer低帧率、漏渲染及owned身份迁移保持该时钟；evidence: E-005,E-012,E-028；finding: F-003。
  4. 本地 controlled bodies 使用保留的预测/fallback，现有相机使用其既有呈现来源；evidence: E-011,E-012；finding: F-004。
  5. 每球当前Velocity驱动普通箭头，低速保向、首次/设置捕获系数及完整Quaternion的right/up投影；evidence: E-023,E-026；finding: F-008。
  6. E-031按64/128边界迁移virus与cosmetic尾部状态，latest/buffered均保留时钟、epoch和已有camera/半径；真实Camera.Render检查高槽可见/移除；evidence: E-031；finding: F-014。
- residual_risks: 60ms外推/边界/teleport防护、曲尾轮廓、显隐和3D为项目保留策略；普通相机full-delta已在E-032对齐，0.10秒半径缓冲的量化差异单列，原作真机及特殊模式仍需对照。

### P-003

- title: 主场景证据到版本化交互实现。
- path_type: solve。
- start: 本轮新采集 `libscene.so` 映射。
- goal: 以可复现顺序证据修复本地交互，并保留历史格式及明确项目政策。
- steps:
  1. 核验各映射散列并与旧 oracle 比对 14 个函数；evidence: E-007；finding: F-005。
  2. 执行原生逐球 Move×2 后即时交互，改变玩家遍历顺序；evidence: E-008；finding: F-005。
  3. 用相同初值运行当时旧Domain保存目标与公开Step，固定历史反例；evidence: E-009；finding: F-005。
  4. 通过真实非空网格、排序、质量链和刺分身构造执行11案例；evidence: E-016；finding: F-009。
  5. 对照槽位置换、扎刺吞敌和自合存活身份，定位稳定key、有序生命快照及完整持久化需求；evidence: E-025；finding: F-005,F-009。
  6. 以独立InteractionSchedule/DecayPolicy实现有序生命快照、严格权威消费和政策标记，修复full/owned缓存与导入ID空间；evidence: E-027；finding: F-005,F-007,F-009。
  7. 核验21组、97项、四政策UDP/WS、新旧peer、真实Unity及满房Release成本；evidence: E-027；finding: F-005,F-007,F-009。
  8. 实际执行主UpdateFeedWheel十例，按入口生命快照、完整候选预筛和逐孢子即时Break修复Main世界弹体阶段，保留Legacy；evidence: E-028；finding: F-010。
  9. 以53项源码清单、22组.NET、40项刺检查、真实Unity绝对动画时钟、四政策网络和独立Release成本验收新阶段，保留E-027日志/hash；evidence: E-028；finding: F-003,F-010。
  10. 实际执行完整原生构造、满64/128后的分块与回收，独立Domain探针重现当时满64拒绝分刺，固定修复前证据；evidence: E-030；finding: F-013。
  11. 实施独立V1容量，保留53份旧二进制图像，完成六数组/存档/网络准入/稀疏复制/呈现及WS可空Timing guard；26组.NET、807项容量和1685项真实Unity容量验收后冻结88项source/122项evidence；evidence: E-031；finding: F-013,F-014。
  12. 执行8个新增原生竞争/增重案例，证明低BallID先处理、当前球不回扫、下一本方球重新取敌列表；项目只读审计未发现新确定排序缺陷；evidence: E-031；finding: F-015。
- residual_risks: 特殊类型、完整回收分支、原作线上PRNG/权威结算和衰减时机仍未证明；工程容量10000不是官方上限；本地满房性能不等于生产实测，无标记中间存档需按来源迁移。

## 8. 验证记录与失败处理

| 检查 | 本报告记录点已观察的结果 | 证据/限制 |
| --- | --- | --- |
| .NET build | E-031最终Release通过，0 warnings/0 errors | attempt1保留CS0104，最终不表示Unity Player构建成功 |
| 真实输入组件 | E-035-configuration-hover PASS，180 checks | 继续覆盖动作/拖拽边界，等值拒绝及越界接受已按严格门修正 |
| 轮盘真实派发与模块选择 | E-035-configuration-hover PASS，25例247项 | 含float触摸/固定4px鼠标、raw-first、释放、其他UI、混合模块及真实hover；初期及各Before失败保留 |
| 已接受拖拽回中心 | E-031-final PASS，130 checks | native/raw×固定/浮动×四类释放16组合；通用noncenter-zero fallback独立保留 |
| 原生输入贯通 | E-031-final Unity 36,538项PASS | 原生oracle36,461对、精确sender/action/队列/预测及tiny-source回归 |
| 真实移动提交 | E-031-final PASS，106 checks | controls11/actions5/legacyInputs5及显式政策玩法检查 |
| 普通2D箭头 | E-031-final PASS，876 checks | Velocity/低速门、缓存/生命、3D兼容及24帧真实Transform对照 |
| 半径/移除/相机独立 | E-031-final PASS | 绝对Time.time期限、5FPS、漏渲染、静止时钟、owned身份迁移及既有移除检查 |
| 最新二维呈现 | E-031-final PASS | 既有黄金数值/生命/bridge/owned等继续通过；新增virus双模式640帧连续性 |
| 相机公式 | E-033 96项PASS | 普通2D/历史3D最大误差均0；E-032 Before最大误差4.0204773、实际退出1 |
| 真实吐球吃回相机对照 | E-033 42650项/16组PASS | 142份权威pb，单/双球×30/60/120/144 FPS×两种到达时序；普通2D直接目标半径，中心和zoom误差均0 |
| main 局部 oracle | projectile 400步、ingestion 1405例、selfmerge 6例、clock 8例 PASS | native 附件与 E-012；不覆盖全局顺序 |
| 非空native交互 | PASS，11案例 | E-016；真实消费链，限客户端主库语义，非服务器权威等价 |
| 新增原生优先级 | E-031 8/8通过 | 真实完整Player::Update；项目本轮只读对照，食物权威加分政策单列 |
| 完整帧吞噬优先级 | E-034原生8/8、Domain八例/169项PASS | 真实Scene.Update与项目公开Step；受控正序，food/feed权威计分与Legacy末尾衰减单列，见第18节 |
| 官方实时相机参数 | E-036五次采样完成，一份Team活球 | BallCount=1、Radius=.75、score10；活球ZoomScale未知，后续BigBall空球false/false不能倒推，见第19节 |
| .NET `--official-feel-checks` | E-031最终26/26，退出0 | 新增容量Domain/网络两组；attempt2的WS sparse失败保留 |
| 合并后.NET复核 | `25ce917`运行`--official-feel-checks`实际退出0 | 包含远端food排序缓存；本次工具执行未另建冻结日志或清单，不扩写为新的Unity验收，见第17.4节 |
| 历史held/owned | E-031旧480行held及480步owned差分通过 | expected/golden不变，E-019的137行差异为修复前记录 |
| Main交互 | E-031 97项PASS | 顺序/单次候选/扎刺/出生/稳定key/ID导入与满房 |
| Main刺吞孢子 | E-031 40项PASS、10个真实原生案例 | 格序/ID、完整预筛、即时分刺、新生边界与公开Step |
| 四政策网络与房间 | E-031专项PASS | 真实UDP/WS、新旧peer、非法消息原子拒绝；另room-checkpoint专项通过 |
| 旧owned packing/训练 | E-031最终PASS | 真实UDP/WS、分片baseline、重连、回执退休与训练目标；动态孢子专项也通过 |
| 原生刺容量/回收 | E-030历史五例及完整构造证明差异；E-031已实施V1 | 807项Domain、53份旧图像、UDP/WS高槽65/129/10000；工程界限不外推官方上限 |
| Unity刺容量 | E-031-final 1685项PASS | latest/buffered各55帧；Camera.Render高槽上屏改变267像素、离屏0，既有camera/半径/刺位置误差0 |
| 业务验证 | E-031 build及13项持久化通过 | E-027另4项历史host-policy检查保留，无发布 |
| 满房Release成本 | E-028独立平均2.642ms，P95 3.787ms，最差6.760ms | 历史源码性能；E-029聚合附带成本不作为新独立基准 |
| Unity完整分组 | E-035-configuration-hover全组PASS、实际退出0 | 相机96项/真实动作链42650项16组仍零公式误差；四保护文件before/after/current一致，旧阶段清单按时点保存 |
| Windows Player构建 | 失败，退出1，无新exe | E-021；本机Editor版本与HEAD不同，splash检查及缺少DevelopmentServer.json失败 |

保留的失败记录包括：latest 测试首次因 fixture 使用协议非法颜色 `7` 被 `ReplicatedScene.Validate` 拒绝，修为合法 `4`；owned 历史生命 fixture 初始 `.08` 恰好到达新生命，改为 `.05` 以真正检查旧生命桥接。修正后 R-05 退出码为 0，没有通过修改生产校验或 owned 实现来适配错误 fixture。

早期完整Domain分组在NativeFeedPulseChecks.NoBirth的容量断言中止；测试侧显式dynamicFeedExpansion:false恢复旧固定1024池语义。E-020阶段聚合19组，仅HeldBeforeSourceFixture失败：137/480行物理/权威owned/预测owned哈希不同，动作trace和deadline全同，原因是a9403b2的30分地板未版本化（F-007）。E-027完成独立政策后，旧held480行在原expected下通过，新地板另有显式政策覆盖；历史日志和散列保留。

早期Unity完整分组在“Each fragment used its own target-derived split axis”中止，旧fixture的Generation=0及插入顺序问题已在测试侧修正。最终unity-verification-final.log包含完整PASS链和明确return code 0，移动专项扩充至59检查，两个JSON均passed:true。早期日志继续保留，最终成功没有覆盖这些失败来源。

其后只读复核发现EventSystem先处理Canceled的误停球路径，修复后新增真实派发及原始触控终止次序检查。postreview首次因fixture未调用BaseInputModule.OnEnable而失败，独立保留attempt1；补齐生命周期后，该阶段输入83、移动59及完整Unity分组PASS/退出0，详见E-022。旧final表示修复前观察，E-026至E-030各保留阶段意义；E-031为容量合同及WS可空Timing修复后的最新源码验收，见第15节。E-031 attempt1的SceneDelta名称歧义、attempt2的真实WS sparse超时及根因定位日志均保留；最终通过来自修复后统一重跑。

Windows构建另行失败退出1。日志同时记录启动logo/splash设置未生效和缺少合法DevelopmentServer.json；本机只有Unity2022.3.62f3c1，而HEAD指定6000.3.26f1，现有本地降级是用户既有改动。没有为打包猜造本地服务器配置，也没有新exe交付。构建造成的ProjectSettings.asset全量重序列化已撤回至构建前clean状态；临时BuildWindows包装已移除，Run验证入口保留，用户已有ProjectVersion及其他改动保留。

## 9. 后续验收边界

E-031已完成版本化刺容量实施与最终跨模块验收，Legacy64保留历史语义，新工厂显式V1，10000仅为工程界限。新增8个原生优先级例未暴露新的确定项目排序缺陷，官方客户端食物不加分与项目严格权威即时加分仍须区分。E-032已对齐相机full-delta并完成大帧及真实吐球自然吃回连续对照；E-033进一步移除普通2D额外0.10秒半径缓冲，同输入16组的中心和zoom对照误差均0，历史3D保留原状态。到达时序有变化的60/120/144 FPS出现可取消的额外未claim预览，但真实birth均确认相同identity，不能强求所有预览都成为真实birth。用户目标是官方比对，不预设存在抖动。普通房live526/长按、PRNG、源设备prefab和服务器权威调度仍未知，PlayerIds正序及Main末尾衰减仍是项目政策；客户端300个空世界tick无衰减不证明服务器规则。还需处理无标记历史存档、Player构建及真机同条件对照，完整目标继续；Editor/.NET通过不表示发布或完整等价。

E-034将八例扩大到完整Scene与公开Domain.Step，目标归属及生命结果未暴露新的确定排序差异；自合后爆刺的本方在敌owner随后行动时会被吞完，完整帧终态不能沿用单owner边界。E-036后来已取得Team活球和该时点镜头倍率、偏移及非线性参数，因此早先“设备禁赛”不再代表所有后续时点；同一活球的ZoomScale/ZoomScale3D仍未取得，普通房526和held节奏仍未闭合。两项补证都不证明任意输入、官方服务器或完整真机手感等价。

## 10. 后续箭头、动作与顺序复核

本节接续E-022的历史验收；旧postreview通过只覆盖其记录时的源码。再次执行pull，`main`与`origin/main`均为`a2e8932`，本地改动保留。持久目标仍是完整手感对应，第9节不能用来缩小用户的原始范围。

### E-023 / F-008：普通箭头的真实输入与百分比

- source_type: file/native execution；observed_at: 2026-10-20；supersedes: E-014/F-008的未完成解释，保留旧验收历史。
- artifact_path: `E:/ballosballs4.0/analysis/2026-10-20-feel-alignment/arrow-followup/`。
- content_hash: `ControlPlayer.il.txt`为`ff9ffe15f4d426afb1efe90a217f23a90e0b69fc6e7604e1839bcf078cd080b5`；`UINetData.il.txt`为`5ce9926e48559e52718e174cb3f5106ddb2691183ae47d32664dafcaf9d9232a`。
- raw_excerpt: `ControlPlayer.ArrowUpdate`读取`NetVelocity`，严格`sqrMagnitude>.001`才执行`Quaternion.Lerp`；`IsOldArrow`仅构造器写true。`CreateArrow`从identity开始。`UINetData`首次读取/设置时缓存`Lerp(Clamp01(Time.deltaTime*16),1,ratio/100)`，普通每帧不重算。
- finding: 原默认10是百分比，不是指数速度或角速度。现有1..5保留为5/7.5/10/12.5/15%的项目预设；源UI实际为0..100%。完整Quaternion状态必须跨帧保存，不能仅从XY方向重建。
- main核锚点: 主fresh `BallPlayer::Move 0xb17b0`在`0xb21ec..0xb221c`将position+velocity写到next；`ToMsgBall 0xb4cb4`导出position/next；`SceneMgr::UpdateSyncMsg 0xc4c58 → Player::GetSceneMsg 0xabbc0`经真实vtable到该方法。托管`MoveBall`以`nx-x/ny-y`设置`NetVelocity`。曾查到的qcore `0x1b3c20/0x1b5acc`已排除，不作为主核依据。
- impact / P-002: 分身弹道、惯性及分离时，轮盘共享目标方向不能替代每颗球的当前速度。普通2D对应这一速度来源、低速保向和Quaternion插值；3D保留既有目标/滞回路径，模拟器共享物理目标本身不改。
- verification: 新`OfficialArrowVerification`检查实际网格、真实Transform连续递推、完全反向/角度跨界、首次/设置缓存与生命身份；最终执行结果另记E-026，不由静态IL直接声明通过。
- native数例: `main-arrow-velocity-native.json`的SHA256为`0ec73447e132e87e7a8253baadded8f9c46218ba15416500d7d9c3b65a6bd477`。质量200、位置(100,100)、速度(5,0)、目标(100,120)经原生20ms Move后，包反解速度为(4.501,.129)；箭头目标约1.64166度、.34系数首帧约.558162度，共享目标方法则为90度/29.8991度。该文件与`probe-main-arrow-velocity.py`在同一附件目录。

### E-024 / F-002：动作门控和真实UI释放

- source_type: file/runtime capture；observed_at: 2026-10-20；supersedes: 本报告3.2中尚未覆盖的动作入口细节。
- artifact_path: `action-followup/findings.md`及同目录IL/ARM64反汇编，另有`runtime-ui-input.json`、`runtime-ui-fields.json`。
- content_hash: 两份runtime JSON依次为`a2467af201acd24b2da064e86b64cff39eb76b51d5796e4b6329053a435a6de6`、`79588cee3c7970582f277e1f8df4be2625fd8709a0624fc2b9e9b8526b100835`；`action-followup/GameCoreCenter.il.txt`为`f5b6edcf83737c00d337edffae27d12e5b93dcbdc4f43a8c7831c6fa0a44612e`。
- raw_excerpt: 默认`DivideDamping=true`时，分身先检查`HaveSelfBall`，再严格要求`ThreadTime-last>.12f*.5f`，以及十次DateTime计数窗；状态只在构造/获准请求时改变，死亡、清理和新局不重置。项目使用连续realtime，未复制原10ms工作线程的漂移。
- caller: 普通在线`InitLibFreeType → FreeTypeClick → ReqFreeType(0) → NetUdpClient.ReqFeedType → ExternDllManager.FeedType`；不通过本地/UGC的SelfPlayerEvent共享吐球门。
- runtime: 仅读取当前PID17971的UICamera函数字节、字段和字符串，未调用UI/gameplay方法；五个16KiB窗口均核验附件散列。`ProcessRelease 0x2492198`先`OnPress(false)`再`OnClick`；`ProcessTouch 0x2490f4c`持续静止按压超时清click，`longPressTooltip=false`不阻止清除。首页三实例tooltipDelay均1秒，普通房是否覆盖未知。
- remediation / P-001: 真实分身入口前置存活资格及限频；已获准动作仍保留可靠FIFO。点吐从按下改为完成OnClick入队，按下/抬起只控制held。动作按钮和停球手势共用源语义的点击资格，覆盖长按、滑出和raw/EventSystem两种次序。
- drag边界: `ProcessTouch 0x2490fc8..0x2491058`按输入类型选阈值并平方；`ProcessPress 0x2491d10 fcmp`、`0x2491d18 b.le`使同目标totalDelta恰等于阈值时不启动拖拽，严格超过才在`0x2491d48`写dragStarted。点击比较和目标变化分支另计。raw路径已对应严格门；UGUI自身在等号接受的拖拽保留兼容，不二次否决。
- compatibility: 用户选择的held80ms、可靠方向快照、Unity取消/区外释放无click保留。源UDP的hasBreak布尔合并、源NGUI的小距离区外click回退以及Canceled作为release的差异不冒充已复刻。
- device_limit: 点击普通开始比赛后原作提示“当前设备禁止加入游戏”，截图`phone-continue-start.png`的SHA256为`bf8443af6755a0bc5c77b3c063d3e5cc09c1a923fd3cf4d58b980e99ca1e2306`。未取得普通房live参数；首页参数不能替代该证据。

### E-025 / F-005,F-009：槽位、扎刺与自合身份差分

- source_type: command；observed_at: 2026-10-20；supersedes: none。
- artifact_path: `E:/ballosballs4.0/analysis/2026-10-20-feel-alignment/native/domain-cells-followup/`。
- content_hash: `run-manifest.json`为`45e6191dbe5a60dc8fc865a99ea5b8bac218eb797892c875e7651262b2b9b3e7`；`validation-summary.json`为`fddf4d067364b009ed0c181663b9f11c350b4067ccdc2ea36403778e3a7e96ac`。
- repro_command: 在该目录执行`./Run-Probe.ps1`；前后核对Domain源码散列，不修改生产。原11案例复用，新增3个native自合前缀与23个Domain案例，验证PASS。
- raw_excerpt: 敌球ID顺序案例native质量340/500，Domain为500/340，置换物理槽后反转；扎刺再吞敌native520、Domain300。全局反向消费会提前释放碎片槽；自合换槽可改变存活球身份。
- finding / P-003: 当前差异是可复现的更新/候选/生命身份顺序。新实现需稳定球key及分配计数器、有序生命快照、独立InteractionSchedule/DecayPolicy、checkpoint/replay/hash与owned codec3/能力协商。不能只挪一个交互调用，也不能将客户端食物/孢子不本地加分和宽松缓存删除搬进权威Domain。
- residual_risk: E-025阶段未改Domain；后续实施见E-027。native客户端证据不证明原作线上服务器调度，旧衰减夹具expected保留。

### E-026：动作、拖拽和箭头修复后的统一验收（阶段记录）

- source_type: command/log；observed_at: 2026-10-20；linked_workitem: WI-002,WI-003,WI-005,WI-006。
- source_ref: 本机`Unity 2022.3.62f3c1`，入口`Ball.Editor.OfficialFeelVerification.Run`；PowerShell以`Start-Process -Wait -PassThru`获取真实退出码0，日志亦含`return code 0`。
- artifact_path / content_hash:

| 文件（均位于`E:\ballofball\work\2026-10-20-feel-parity`） | SHA-256 | 结果 |
| --- | --- | --- |
| `unity-verification-action-arrow.log` | `3133953b1b26f747950546aab234d28555b60c5a41d445c6ef57e9260beece17` | 完整分组PASS，真实退出0 |
| `input-verification-action-arrow.json` | `bb237fe275a44847833bbe95b70c44583105363de26f117a33586919aff1325f` | passed:true，179 checks |
| `movement-cadence-action-arrow.json` | `423f7be6fb98bb49689ad788848e495700cabf98045c57342e9f328dbff9f95d` | passed:true，106 checks；controls11/actions5/legacyInputs5 |
| `arrow-verification-action-arrow.json` | `717c8bab076f8431f5f7b313edada2af18cc4ac74d145fff7ebc1ae3f6f6d747` | passed:true，876 checks，24帧真实Transform对照 |

- raw_excerpt: `OFFICIAL_FEEL_VERIFICATION PASS input body_visual camera arrow gameplay network`；移动、半径、相机、玩法、网络序列化/复用/呈现/预测均通过。箭头24帧完整Quaternion角差均0，14顶点轮廓的最大XY投影误差为`2.0370491711219074E-06`。
- failure_handling: attempt1缺少相机.pb夹具，attempt2嵌套Graphic未提交Canvas depth，均保留原日志。attempt3输入168/移动106/半径/相机通过，箭头旋转匹配但错误地以projectedRight的垂线构造side，导致反向时宽度同时缩短；日志和三个JSON归档为`*-action-arrow-attempt3`。修复为分别投影完整Quaternion的right/up，逐顶点对照真实Transform；原测试的XY单位长度假设改为源Transform的实际投影尺寸。raw同目标等号拖拽门也按ARM64证据修正，真实UGUI已接受拖拽的路径保留。随后本条完整分组通过，没有改物理expected。
- source_boundary: 当前曲尾轮廓/显隐/预设和固定网格深度仍为项目选择，测试不证明源设备所有prefab或引擎版本画面相同。此前.NET18/19及Windows构建失败没有因本次Editor通过而变为成功，未生成新exe或发布。
- workspace_check: 本批相关目录`git diff --check`退出0；Domain及`ProjectSettings.asset`无Git差异。验证前后以下四个文件SHA256相同，用户既有lock/version改动保留：

| 文件 | 验证前后相同的SHA-256 |
| --- | --- |
| `unity_ball/ProjectSettings/ProjectSettings.asset` | `d7de0a94dcdead5e370a26362da23c386ad6fcb75b17033971f6d05ddf0b9cbb` |
| `unity_ball/ProjectSettings/ProjectVersion.txt` | `93eba324bad77e6764a40d1b8a2020e7b69424102a2b2f3b17b69afdf7dd67a0` |
| `unity_ball/Packages/manifest.json` | `7ba58b1abf24aca55950ddb9e03a8df7b50a374d7e00e0867b17c027a72dc6c6` |
| `unity_ball/Packages/packages-lock.json` | `4e00d62f4be013c0a9bc26b504c750edfbff78dab4b1c18354798bb667df0b6a` |

- supersedes: 更新E-022之后源码的验收状态；历史观察、失败日志和散列保留。

复现时使用新的`e026-rerun`报告名，保留本条固定日志与JSON；相机目录包含此前已验证的七个.pb夹具：

```powershell
$verificationRoot = 'E:\ballofball\work\2026-10-20-feel-parity'
$verificationArgs = @(
    '-batchmode', '-quit', '-projectPath', 'E:\ballofball\unity_ball',
    '-executeMethod', 'Ball.Editor.OfficialFeelVerification.Run',
    '-screen-width', '1280', '-screen-height', '720',
    '-officialInputReport', "$verificationRoot\input-verification-e026-rerun.json",
    '-officialMovementCadenceReport', "$verificationRoot\movement-cadence-e026-rerun.json",
    '-officialArrowReport', "$verificationRoot\arrow-verification-e026-rerun.json",
    '-officialCameraFixture', "$verificationRoot\camera-action-arrow",
    '-logFile', "$verificationRoot\unity-verification-e026-rerun.log"
)
$verificationProcess = Start-Process -FilePath 'E:\unityhub_assets\2022.3.62f3c1\Editor\Unity.exe' `
    -ArgumentList $verificationArgs -WindowStyle Hidden -Wait -PassThru
$verificationProcess.ExitCode
```

## 11. E-027：版本化交互、衰减与兼容验收（历史阶段）

- observed_at: 2026-10-20；source_type: source/command/log；linked_workitem: WI-002至WI-006。
- source_ref: 该阶段工作树的Domain、协议、房间与业务实现，以及下表固定日志和JSON；`main/origin/main=a2e8932`。后续整数输入及当时.NET验收见E-029，拖拽回中心修复阶段的Unity验收见E-030。
- supersedes: 该阶段更新E-020、E-025、E-026之后源码的实施及验收状态；现为历史阶段，原探针、失败和散列继续保留。
- finding_ids: F-005,F-007,F-009；相关输入/呈现回归为F-001至F-004,F-008；path_id: P-003，并回归P-001/P-002。

### 11.1 实施的政策与生命顺序

`MatchConfig.Interactions` 显式选择 `InteractionSchedule.LegacyGlobal=0 / MainPerBallV1=1`，`MatchConfig.Decay` 独立选择 `DecayPolicy.Legacy=0 / SporeFloor30=1`，四种组合均可恢复和验证。训练场、本地菜单、SceneMatch与benchmark显式选择新政策；旧训练simulator入口保留历史合同。

Main先按PlayerIds正序遍历玩家，对当前owner按稳定 `OrderKey` 捕获 `(slot, Generation, OrderKey)` 生命快照。每球两次半步Move后立即处理格内食物、孢子、刺和敌球，同格刺统一预筛，敌候选依序只查一次且当前球为receiver。删除后复用slot的新生球不能冒充旧生命进入移动快照。自合、分身、导入、扎刺出生和训练靶均保存稳定key。

外部非负BallId映射为 `id+1`，Main本地key从 `1UL << 32` 开始，避免本地占位球与未来导入ID碰撞；恢复时校验counter和活动生命key。已覆盖两个玩家占位球随后绑定ID1、0、intMax及后续Move/Score/Remove链。另修复新调度full/owned未刷新 `collisionFragmentCounts` 的派生缓存差异。owner最小质量下界只以 `receiver.Mass <= ownerMin` 保守剪枝，扎刺后更新下界，不用近似的1.3浮点比较代替吞噬资格。

权威消费继续使用严格Q20资格和一次加分。原作客户端宽松缓存删除及食物/孢子不本地加分不作为本项目服务器结算规则。Main目前在全部玩家调度后执行衰减：这是独立版本化的项目选择，尚无新主库证据证明相同时机。PlayerIds正序同样不证明原作PRNG开关/种子；当前命名不表示完整原作实现。

### 11.2 持久化、预测与协议合同

checkpoint增加可空政策字段，新交互配置的replay/state/hash才写稳定keys和counter；独立配置suffix区分交互与衰减，旧replay、codec1/2及既有expected保持字节不变。owned codec3尾部依次包含boundary布尔、interaction字节、decay字节、16个keys及counter。仅启用新衰减而不启用新调度时，keys规范为全0、counter为1；非法或非规范尾部原子拒绝。训练靶静止合同另以 `-trainingtargets1` 标记，false不改旧字节。四政策的full/owned在split、feed、转向和25tick衰减边界逐字段一致。

`RoomHello.physics_policies=21` 用于能力协商；`SceneBaseline.interaction_schedule=27 / decay_policy=28` 始终发送真实房间政策，baseline没有另加同名能力布尔。房间统一的owned门槛保留原controls/player/self资格，并要求两政策均Legacy或peer支持新政策。旧peer进入新政策房间时，owned、action births、packing和enemy ingestion扩展一起关闭，权威状态继续呈现。

`ReplicatedScene` 在commit前拒绝非法政策、baseline与decodedOwned不一致、未协商的新owned及同session政策变化，重复baseline提前返回前也检查政策。RoomSpec使用默认0且默认值不写JSON以保持旧身份；Registry校验政策，Actor拒绝checkpoint/spec不一致。业务唯一 `hostSpecification` 工厂为新房间写显式1/1，旧持久化spec按原身份恢复。Unity协议DLL已同步，其SHA256为 `97EB69AE3197D531DADDCC0534DA31F52F8B8BCB3D156448A54FB126A874F46B`。

兼容边界仍存在：未标记的中间地板checkpoint/replay/codec1/2与更早Legacy共享版本，payload本身不能识别来源。本次没有自动迁移。部署前必须按明确来源清单处理存档，并保持room spec和Node provision identity一致；缺字段按0/0解释不等于自动识别了中间版本。

### 11.3 固定验收证据

下列E-027历史文件均在 `E:\ballofball\work\2026-10-20-feel-parity`，散列另保存为 `physics-policy-final.sha256`。source manifest含51项当时已修改/未跟踪的 `.cs/.proto/.ts/.dll`，当时全部逐项校验匹配；其中包含此前修改，不将全部源码归为本轮作者。E-028另存53项清单，不覆盖此处任何日志或hash。

最终逐项核验清单15个文件及manifest51项全部匹配。全工作树 `git diff --check` 退出2，仅列原有Home美术目录37个 `.meta` 文件的222处行尾空格；未修改这些既有文件。排除该目录既有 `.meta` 后检查退出0，报告、scope、timeline和校验清单的独立行尾检查通过。没有活动Unity、DomainChecks或本轮Node测试进程。

| 文件 | SHA-256 | 结果/用途 |
| --- | --- | --- |
| `physics-policy-source-manifest.json` | `FF8681280E184137350F202A5284BD11F6A37FB10E3D7AADBADB428550E4B825` | 当前51项源码/协议DLL身份 |
| `physics-policy-build.log` | `B4566144661C65322B0AE2C394B539F2B001F07DF1262E21AB2BBA8E9D493284` | Debug，0 warnings/0 errors |
| `physics-policy-release-build.log` | `17C02877D5D65B9B959B729E76682801A2B8453E10EAB7978F012FCB853A23C4` | Release，0 warnings/0 errors |
| `dotnet-physics-policy-suite.log` | `B791FE295D9BE55B74A89C6E89AF9CB39D43EC7322C9BA973145EBB14AFE4EDC` | 21组全部通过，退出0 |
| `unity-verification-physics-policy.log` | `87091150A4CB330B44A3D5985F8624D7C18E49438631A42C02D9A1AD82AAB0B4` | 完整分组PASS，真实退出0 |
| `input-verification-physics-policy.json` | `BB237FE275A44847833BBE95B70C44583105363DE26F117A33586919AFF1325F` | passed:true，179项 |
| `movement-cadence-physics-policy.json` | `423F7BE6FB98BB49689AD788848E495700CABF98045C57342E9F328DBFF9F95D` | passed:true，106项，controls11/actions5/legacyInputs5 |
| `arrow-verification-physics-policy.json` | `717C8BAB076F8431F5F7B313EDADA2AF18CC4AC74D145FFF7EBC1AE3F6F6D747` | passed:true，876项 |
| `main-interactions-release-final.log` | `2BE8588D5B1603FA4E8C0D0E158A72D05F07B8063C3C06A9EB0DCAA6AFCC4A42` | 97项；独立Release性能 |
| `physics-policy-network-final.log` | `773052168B959813748D2319597F2D28701A3F64F62B8332713E1C0C7BA8B8C7` | 四政策真实UDP/WS及新旧peer |
| `owned-packing-physics-policy.log` | `5707E6D185B4815F9277F25F33B0133FC420E4CD3CA674C3EC86CF5A0DAE1A26` | 旧packing、分片baseline与重连通过 |
| `training-physics-policy.log` | `7DF8B68A411C5C737FF33BF13568951C4063272D0A6805AE825C1D2FBBEA04D8` | 训练场、静止目标及真实吞噬通过 |
| `business-policy-host-checks.log` | `7D1567DFF863AD18716DE2C129E6DD99E808738FFD7EE825B32CCC8776BAF79F` | operation fencing与AI difficulty，4/4 |
| `business-policy-lobby-restore.log` | `333709F77CB5B64408401B8F0D9C09FF004510E2FD55115130CCCBFA382FA232` | lobby persistence，13/13 |

`server/tests/Program.cs`明确执行21个分组，最终日志没有 `OFFICIAL_FEEL_CHECK FAIL` 并包含总PASS。MainInteractionChecks共97项；PhysicsPolicyChecks覆盖legacy默认/字节、独立fingerprint、checkpoint/key/counter校验、codec3、四政策full/owned、replay suffix和静止训练目标。原held480行及旧owned480步通过，expected/golden未修改。房间政策冻结、持久化、恢复及非法配置原子拒绝也通过。业务 `npm run build` 已成功；两份固定业务测试日志合计17项，不将其称为全业务测试。

Unity日志含 `OFFICIAL_FEEL_VERIFICATION PASS input body_visual camera arrow gameplay network` 和 `return code 0`，使用直接 `.WaitForExit()` 后 `.Refresh()` 取得真实 `ExitCode=0`。输入179、移动106、箭头876项及完整玩法/网络验证通过；ProjectSettings、ProjectVersion、manifest、lock验证前后与E-026表中散列相同。

独立Release性能为50人、800活碎片、食物容量3000，预热60tick后测100tick：平均2.586ms，P95 3.465ms，最差5.706ms，累计分配6400B，即64B/tick。聚合Debug日志中的较高耗时不替代该Release数据；本地成本不等于生产服务器实测，也不是零分配。

### 11.4 失败保留与复现

首次新版Unity在旧 `VerifyDecaySporeFloor` 默认配置改为Legacy后失败；当次日志 `unity-verification-physics-policy-attempt1.log` 的SHA256为 `392958F6865A4A22D25D1FD63EFF1C72CF73F6A8A02861953F2ACECF6DCB87CD`，当次三个JSON另存 `physics-policy-checks/`。修正测试为显式四政策矩阵，保留原floor断言并补Legacy继续衰减断言，随后整组通过。首次 `Start-Process -Wait` 包装在Unity已退出后等待其进程树，停止的仅是该次wrapper；Unity自身失败退出1的历史保留。最终使用下面的直接等待方式。

此前尝试补取主库衰减证据时，IDA服务健康但旧数据库session不存在，`open.ps1`因本机未找到IDADIR失败；未新装或重采集，未因此宣称取得衰减时机。E-021的Windows构建失败仍有效，本轮未重跑Player构建、未产生新exe、未部署。

以下在仓库根目录执行，复现输出使用新名字，保留上述固定文件。运行Unity前关闭该项目的其他Editor；相机目录使用已保存的七个.pb夹具。

```powershell
Set-Location 'E:\ballofball'
$verificationDotnet = 'E:\ballofball\tools\dotnet\dotnet.exe'
& $verificationDotnet build server/tests/Ball.DomainChecks.csproj --no-restore
if ($LASTEXITCODE -ne 0) { throw 'Debug build failed' }
& $verificationDotnet build server/tests/Ball.DomainChecks.csproj -c Release --no-restore
if ($LASTEXITCODE -ne 0) { throw 'Release build failed' }
foreach ($verificationCase in @('--official-feel-checks', '--physics-policy-network', '--owned-packing-integration', '--training-camp')) {
    & $verificationDotnet run --no-build --project server/tests/Ball.DomainChecks.csproj -- $verificationCase
    if ($LASTEXITCODE -ne 0) { throw "Check failed: $verificationCase" }
}
& $verificationDotnet run -c Release --no-build --project server/tests/Ball.DomainChecks.csproj -- --main-interactions
if ($LASTEXITCODE -ne 0) { throw 'Release interaction check failed' }
```

业务构建与13项恢复检查：

```powershell
Set-Location 'E:\ballofball\server\business'
npm run build
if ($LASTEXITCODE -ne 0) { throw 'Business build failed' }
node --import tsx --test test/lobby-persistence.test.ts
if ($LASTEXITCODE -ne 0) { throw 'Lobby persistence check failed' }
```

Unity完整分组使用独立的 `e027-rerun` 文件名：

```powershell
$verificationRoot = 'E:\ballofball\work\2026-10-20-feel-parity'
$verificationArgs = @(
    '-batchmode', '-quit', '-projectPath', 'E:\ballofball\unity_ball',
    '-executeMethod', 'Ball.Editor.OfficialFeelVerification.Run',
    '-screen-width', '1280', '-screen-height', '720',
    '-officialInputReport', "$verificationRoot\input-verification-e027-rerun.json",
    '-officialMovementCadenceReport', "$verificationRoot\movement-cadence-e027-rerun.json",
    '-officialArrowReport', "$verificationRoot\arrow-verification-e027-rerun.json",
    '-officialCameraFixture', "$verificationRoot\camera-action-arrow",
    '-logFile', "$verificationRoot\unity-verification-e027-rerun.log"
)
$verificationProcess = Start-Process -FilePath 'E:\unityhub_assets\2022.3.62f3c1\Editor\Unity.exe' `
    -ArgumentList $verificationArgs -WindowStyle Hidden -PassThru
$verificationProcess.WaitForExit()
$verificationProcess.Refresh()
"UNITY_VERIFICATION_EXIT_CODE=$($verificationProcess.ExitCode)"
if ($verificationProcess.ExitCode -ne 0) { throw 'Unity verification failed' }
```

E-027阶段可交付结论为本地版本化实现和上述验收证据；后续阶段见第12至15节。原作普通房仍拒绝设备加入，尚无live526、长按参数、PRNG或服务器权威等价证据；完整1:1目标继续保持。

## 12. E-028：主刺即时分刺与绝对动画时钟验收（历史阶段）

- observed_at: 2026-10-20；源码清单记录`2026-10-20T21:58:39.0922634+08:00`；source_type: native execution/source/command/log。
- source_ref: `e028-source-manifest.json`的53项工作树文件、`verify-e028.ps1`、下表日志与JSON，以及主刺/动画/场景时钟专项附件；基线`a2e893218fc4ca367bd2ad81dc0505cc33f6a080`。
- supersedes: 作为E-027之后的新源码验收；E-027及更早日志、JSON、source manifest和hash保留原阶段意义，不覆盖。
- linked_workitem: WI-002至WI-006；finding_ids: F-003,F-010，并回归F-001至F-009；path_id: P-003，关联P-001/P-002。

### 12.1 主世界弹体顺序

真实主`Scene::UpdateFeedWheel`先移动全部孢子，再按unsigned ID有序的入口刺快照，逐刺移动并收集全部初态合格孢子。候选按y/x格序、格内unsigned孢子ID处理；每颗消费加分后立即判断`>200`并执行`Wheel::Break`，之后才处理下一候选。初态拒绝的候选不会因增长重筛，已接受候选也不会因母刺分裂缩小而被重新拒绝。新生刺不进入当前世界阶段旧快照，下次才移动/吞孢子；同次之后的玩家阶段仍能吞到它。

最小反例为200分母刺依次吃两颗14分、方向+X/+Y的孢子。原生先214→107+107，再由母刺吞第二颗得到121，最终只有两刺；旧集中消费再排队Break会得到57/114/57共三刺。本地MainPerBallV1已经按此顺序修复并接到公开`Step`；LegacyGlobal仍保留三刺历史合同。新scratch按动态孢子池扩容，不进入checkpoint/replay，也不消耗独立玩家key。E-028时点项目固定64刺的满容量策略仍为差异，后来由E-031独立V1修复；浮点/Q20容差、特殊刺及完整回收继续保留边界。

原生十例最终输出时间为`2026-10-20T13:52:50.831617+00:00`，SHA256为`7C9480B790E8F5EBA26E0CC84D1AB4DCE018CE57563870876228B9FF69F6A00E`。完整输入/事件与复现见[主刺专项报告](E:/ballofball/work/2026-10-20-feel-parity/followup-main-flow/2026-10-20_reverse-main-wheel-flow-report.md)、[原生JSON](E:/ballofball/work/2026-10-20-feel-parity/followup-main-flow/replay_main_wheel_flow.json)及[八项原生证据清单](E:/ballofball/work/2026-10-20-feel-parity/followup-main-flow/native-evidence.sha256)。独立报告保留39项旧探针的历史说明，并已追加E-028最终40项全部通过的实际验收，与统一日志`MAIN_WHEEL_INTERACTION_CHECKS PASS checks=40 native_cases=10`一致。

### 12.2 半径使用真实游戏时钟

原作`BOBGameData.UpdateTime`读取`UnityEngine.Time.time`，`DrawCircle`记录`deadline=RunTime+1.7f`，每次渲染按`Clamp01(1-(deadline-RunTime)*coefficient)`递推，仅在`deadline<RunTime`时停止，不补最终snap。之前本地renderer把共享delta裁到0.1秒再推进半径，低帧率和漏渲染会拉长实际期限。E-028增加绝对float时钟入口`AdvanceAt/RenderAtGameTime`，应用传入`Time.time`；三个训练即时入口加球/重置分数/清分身同样接入。运动、预测和3D继续使用各自既有delta合同，旧Render API保留完整调用delta的合成动画时钟。

真实renderer验证包括5FPS、动画与运动时钟独立、漏渲染、时钟不变、期限停止且不snap、量化半径相同仍retarget，以及owned可见身份跨canonical槽迁移。1000→4000分夹具在0.2秒应达到约7.189825，旧裁剪只到6.812480；新路径通过。证据见[settings-animation-audit.md](E:/ballofball/work/2026-10-20-feel-parity/followup-settings/settings-animation-audit.md)和最新Unity的`OFFICIAL_BODY_VISUAL_VERIFICATION PASS ... absolute_game_clock low_fps skipped_render owned_clock_migration`；专项笔记已同步E-028实际退出0、完整分组与四个保护文件hash不变的最终验收。

### 12.3 最新日志与证据固定

本节文件根目录为`E:\ballofball\work\2026-10-20-feel-parity`。[e028-final.sha256](E:/ballofball/work/2026-10-20-feel-parity/e028-final.sha256)冻结21份文件，清单自身SHA256为`CC8EF806B127A834F93BBE35CF79A328A059EB7E2FBA9940F6634EECC3766D4E`。53项源码在文档审查时逐项hash一致；该清单记录工作树身份，包含此前修改，不将所有差异归为本轮作者。

| 文件 | 观察结果/用途 |
| --- | --- |
| `e028-source-manifest.json` | 53项源码/协议DLL，逐项核验一致 |
| `verify-e028.ps1` | Release与Unity两条实际验证入口，命令失败即中止 |
| `dotnet-build-e028.log` | Release成功，0警告/0错误 |
| `official-feel-e028.log` | 22组全PASS，聚合入口退出0；Main交互97项、刺40项/原生10例、旧held/owned480行或步通过 |
| `physics-policy-network-e028.log` | 四政策真实UDP/WS、新旧peer、owned/births/packing/enemy能力门控及非法消息原子拒绝PASS |
| `owned-packing-e028.log` | 旧packing、分片baseline、真实split/feed和重连PASS |
| `training-e028.log` | 训练场与静止600分目标合同PASS |
| `main-interactions-release-e028-isolated.log` | 独立Release成本：平均2.642ms、P95 3.787ms、最差6.760ms，分配6400B |
| `main-interactions-release-e028.log` | 首次Release检查与Unity并发，保留原日志，不作为独立成本依据 |
| `unity-verification-e028.log` | input/body_visual/camera/arrow/gameplay/network全链PASS，含新的绝对游戏时钟检查 |
| `unity-exit-e028.log` | 直接WaitForExit/Refresh取得`UNITY_VERIFICATION_EXIT_CODE=0` |
| `input-verification-e028.json` | passed:true，179项 |
| `movement-cadence-e028.json` | passed:true，106项，controls11/actions5/legacyInputs5 |
| `arrow-verification-e028.json` | passed:true，876项 |
| `body-radius-curve-e028.json` | 记录普通半径曲线actual/expected；整体成功由Unity真实body检查确认，该JSON本身没有passed字段 |
| `unity-input-files-before-e028.json` / `unity-input-files-after-e028.json` | ProjectSettings.asset、ProjectVersion.txt、manifest.json、packages-lock.json共4项前后hash相同 |
| `followup-main-flow/*`、`followup-settings/settings-animation-audit.md` | 主刺JSON/原生清单/专项报告及动画审查笔记，按21项冻结清单收录 |

独立性能在50人、800活碎片、food容量3000、预热60tick后测100tick，6400B合64B/tick。聚合日志的附带成本及首次与Unity并发的成本都不替代isolated数据；该结果不是生产实测或零分配声明。E-027的2.586/3.465/5.706ms继续表示其历史源码结果。

实际验证脚本命令如下；脚本固定输出E-028文件名，后续复现应先更换输出标签，保留本次封存文件。

```powershell
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e028.ps1' -Target DotNet
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e028.ps1' -Target Unity
& 'E:\ballofball\tools\dotnet\dotnet.exe' run -c Release --no-build --project 'E:\ballofball\server\tests\Ball.DomainChecks.csproj' -- --main-interactions
```

最后一条在Unity结束后独立执行，对应isolated日志。没有重跑业务构建或Windows Player构建，没有产生新exe或部署。

### 12.4 原始目标继续与新增证据边界

[主场景时钟与输入补证](E:/ballosballs4.0/analysis/2026-10-20-feel-alignment/native/decay-prng-followup/2026-10-20_reverse-main-scene-clock-report.md)记录四组质量10/30/30.001/200，各75tick、合计300个完整空世界tick均不变，且此路径无SetScore调用。`UpdateScore`只汇总质量，客户端另有外部signed delta同步路径；这些结果不能推断原作权威服务器没有衰减、不能确定其调度位置，也不支持据此禁用项目衰减。PlayerIds正序和末尾衰减仍是明确项目政策；普通房PRNG开关/种子未取得。

同附件已通过36,461对合法degree/power的原生表转换和11项wire链例，确认Q20表、`powerRaw=power*10485`、负数向下取整及degree360的零向量边界。E-028源码尚未接入这一输入合同，当时179/106项测试不覆盖该新增缺口；随后实施与验收见E-029。普通房live526/长按配置、实际服务端调度、真机手感、特殊模式、未标记历史存档迁移和匹配Unity版本的Player构建仍未闭合。E-028保留该阶段验收身份，完整轮盘、吞噬、分身、吐球与合球的1:1目标继续保持。

## 13. E-029：原生输入、独立力度与精确动作（历史阶段）

- title: 原生整数输入已贯通本地人类输入、权威、预测与恢复。
- observed_at: 2026-10-20；source_type: original native execution/source/command/log。
- source_ref: `followup-input/native-steering-oracle.json`、`two-fragment-power-native.json`、`e029-source-manifest.json`及本节日志；仓库基线仍为`a2e893218fc4ca367bd2ad81dc0505cc33f6a080`。
- artifact_path: 下表均相对于`E:\ballofball\work\2026-10-20-feel-parity`；测试fixture位于`server/tests/Fixtures/native-steering-golden.json`。
- content_hash: 原生oracle及测试fixture同为`5042AE4FB988B39B437860EFA354FA4E6DF58733BCB673EDF1C56C9B8897D77B`；双碎片JSON为`437215FE212CF015F1709030391F5A150C1B1EA2891EFF672FF4365646BD683A`。本地最终源码与日志由独立E-029清单固定。
- repro_command: 本节末尾命令；原生probe依赖本机已保存的fresh代码与emulator依赖，重现时须更换输出标签以保留冻结文件。
- raw_excerpt: `NATIVE_STEERING_CHECKS PASS native_oracle_pairs=36461 two_fragment_native_ticks=16`；`BALL_OFFICIAL_NATIVE_STEERING PASS checks=36538`；`NATIVE_STEERING_LEASE PASS transport=UDP/WS ... pending_prediction_cleared`。
- linked_workitem: WI-002,WI-004,WI-005,WI-006；finding_ids: F-011；path_id: P-001。
- supersedes: E-028之后的新实施与验收；E-028尚未接入输入的描述保留为当时观察，旧日志、源码清单和SHA256清单均不覆盖。

### 13.1 为什么必须单独保存力度

原生`Scene::Move`按已恢复的361项sin/cos整数表计算方向。`powerRaw=power*10485`，乘积用有符号算术右移20位，负数向下取整；不能用有符号除法代替，也不能由浮点三角函数重建表。way允许`0..360`，power允许`0..100`；way360不可取模为0，其表项给出零向量，但power100仍是`1048500/1048576`。

独立oracle直接逐对读取原始ARM64`Scene::Move`内存，没有调用Domain或表计算来生成expected。36,461组`powerRaw/xRaw/yRaw`按固定little-endian int32顺序的SHA256为`c48f1725a24c351bdb9991a7f75c935df595ccb5a0ebdc58837cc470ca3b9c8b`。本地解码按该摘要及11个显式wire样本验证。

双碎片probe使用逐字节相同的初始状态，每例执行8次完整`Scene.Update`。两例总计16个完整tick、96次`BallPlayer.Move`；同零方向而power100/power0时，每tick回拢轨迹持续不同，分离力为零、质量/期限/flags不变。第一次速度约相差3.33倍，证明scalar是独立物理状态。float项目对原生两轨迹的最大位置误差分别为`4.57764e-5`和`3.05176e-5`，不是逐位相同。四份probe证据独立清单`native-two-fragment.sha256`的SHA256为`41643F535D61D943032DF365F7A369E2D825CAB5E169FEE50B4844B39894C805`。

### 13.2 实施和兼容合同

`NativeHumanSteering`按Unity float的magnitude、Normalize和Vector3.Angle生成整数way/power，力度截断而非四舍五入。GameInput默认仍接受raw，应用本地Bind或在线协商后启用native人类入口；AI、raw profile和既有原始Domain调用保留原路径。移动节奏比较整数样本身份，同零向量的不同力度不会被合并。

`PlayerCommand`显式携带`HasNativeSteering/NativeWay/NativePower`；每owner新增`NativePowerRaw=-1`代表raw。native SET同时保存精确方向与力度，KEEP保持两者，STOP/raw SET/原有所有权清理同时清除。Owned安装、空pending预测、无动作能力分支、训练与回放复制均保留该状态。没有新增死亡STOP或跨生命可靠动作fence：Domain/held steering沿用既有生命周期，原有spawn边界仍清理预测动作样本。

checkpoint/baseline/hash增加可选的版本化native状态尾部；仅native状态使用Owned codec4、selected frame4和JSON room envelope3，全raw保持旧格式和旧字节。非法长度、范围、不规范全raw尾部、AI owner override及混合命令在修改状态前拒绝。

能力通过Hello22/Baseline29的`native_steering`单独协商，并要求independent controls。Control10 nested pair保留显式零；Split8的CapturedDirection使用两项optional float，精确保留已捕获方向、零及负零。Room与客户端预测共用`NativeInputCodec`，旧32767分支继续兼容。未协商、同时携带raw/native、非法/未知nested字段和spectator steering均被拒绝。旧peer首次接手native状态时在首baseline前冻结Owned资格，同会话即使raw清掉力度也不重新开启；native新会话可正常恢复codec4。

### 13.3 独立复核和失败记录

只读审查发现tiny-source反例：先输入`.5`，再输入`.0005`，native力度已截断到0，旧epsilon缓存却在松手后恢复`.5/power50`。修复后native按原始分量精确非零保存最新样本；raw模式保留原epsilon。缓存、release和KEEP三处统一，新增native/raw各4项，共8项；真实Unity native检查由36,530增至36,538。

Unity首轮因新增meta GUID长度错误退出1，修正后第二轮通过；tiny-source修复后的正式第三次完整分组再次PASS/实际退出0。attempt1/attempt2记录保留。ProjectSettings.asset、ProjectVersion.txt、manifest.json和packages-lock.json四项before/after/current哈希均相同。

早期.NET失败包含WS rebaseline夹具在200ms resync gate前请求，以及旧UDP丢包代理关闭期间Windows ICMP `ConnectionReset`。测试现等待真实session门限，并仅在代理接收循环对该可恢复socket状态继续接收；生产校验和断言未放宽。attempt3的旧packing等待当前scene同时存在两条回执超时，确认是合法ACK裁剪与跨tick到达的夹具错误：实际自然UDP例出现两次真实出生但当前快照最多一条回执。现由`SceneCommitted`逐次累积出生证据，并增加先确认/退休分身回执再吐球的确定回归，`max_retained_receipts=1`时通过；6秒timeout、物理/字节/hash断言和生产代码均未改。最终统一.NET整组实际退出0，失败轮日志保留为attempt3。

### 13.4 验证材料和复现

[e029-source-manifest.json](E:/ballofball/work/2026-10-20-feel-parity/e029-source-manifest.json)在`2026-10-20T22:41:10.8632880+08:00`记录79项源码、C# metadata、项目链接、协议DLL及独立fixture，SHA256为`C9CD4D1012B1CB4E1487A81B713523B55F92CE190D5FDE5AD029DD5045ED2E78`；包括此前本地改动，不将全部差异归为E-029作者。[e029-final.sha256](E:/ballofball/work/2026-10-20-feel-parity/e029-final.sha256)冻结27份证据，清单SHA256为`2C4B27162608CB193A299D7890A33DFAE20667B8D6403ACCBB6C3D60048FF0B8`。冻结时另核对E-028的21份证据和双碎片4份原生证据全部匹配；E-028的53项历史源码清单原文件保留，不将其与已修改的E-029工作树等同。限定源码`git diff --check`通过，原有Home metadata不作清理。

| 文件 | 已观察结果/用途 |
| --- | --- |
| `dotnet-build-e029.log` | 最终Release成功，0警告/0错误 |
| `native-steering-e029.log` | 36,461对、16tick、四政策full/owned、持久化/hash/frame/room版本全部PASS |
| `native-steering-network-e029.log` | 真实UDP/WS、精确split/feed、非法/旧peer、packing、rebaseline及三秒租约恢复PASS |
| `official-feel-e029.log` | 最终24组全PASS，包括旧held480行和owned480步 |
| `physics-policy-network-e029.log` | 四政策真实UDP/WS及非法消息原子拒绝PASS |
| `owned-packing-e029.log` / `training-e029.log` | 旧raw/packed新会话、真实split/feed、分片baseline、确定回执退休回归及训练场全部PASS |
| `unity-verification-e029.log` / `unity-exit-e029.log` | 完整input/native/body/camera/arrow/gameplay/network PASS，实际退出0 |
| `native-steering-unity-e029.json` | passed:true，36,538项；真实sender、动作队列、应用cadence复制和无action能力Owned回放 |
| `input-verification-e029.json` / `movement-cadence-e029.json` / `arrow-verification-e029.json` | passed:true，分别179/106/876项 |
| `unity-input-files-before-e029.json` / `unity-input-files-after-e029.json` | 四保护文件hash相同，并再次与当前文件核对 |
| `followup-input/*` | 独立原生oracle、双碎片完整运行、设计合同和复现脚本；不是线上普通房采样 |

```powershell
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e029.ps1' -Target DotNet
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e029.ps1' -Target Unity
```

脚本固定E-029输出名，冻结后复现应先采用新标签。该阶段没有部署或新Player构建；普通房live526/长按、PRNG、服务器调度与衰减时机、64刺满容量/特殊分支、真机对照及未标记存档迁移仍未闭合。完整1:1目标继续保持。

## 14. E-030：已接受拖拽回中心与刺容量证据（历史阶段）

- title: 精确中心样本释放修复、当前Unity全链验收和独立容量差异确认。
- observed_at: 2026-10-20，Asia/Shanghai；final Unity输出完成于22:54:09，源码冻结于`2026-10-20T23:00:53.2361716+08:00`。
- source_type: file/command/log；source_ref: 原作`UITouchControl`/`GameCoreCenter` IL、`followup-stick-geometry/accepted-center-audit.md`、本节固定日志及`followup-capacity`原生/Domain执行材料。
- content_hash: 下表各文件hash；81项源码清单SHA256为`3F4216BD8C9294ED81CF535BB693627A8F9A8B5BD387895A31B6BCD1C58C75E2`，43项证据清单SHA256为`03F1CD384D3BCCA0D1B2328496FCFDC4FDBE4AA1DF56A74E6E4F157E02927EF9`。
- artifact_path: `E:\ballofball\work\2026-10-20-feel-parity\e030-source-manifest.json`、`e030-final.sha256`及下表所列相对case路径。
- linked_workitem: WI-002,WI-004,WI-005,WI-006；finding_ids: F-012,F-013；path_ids: P-001,P-003。
- supersedes: E-029的Unity源码验收状态；不覆盖E-029原始材料，不把其.NET结果改写为本轮运行。

### 14.1 精确零锁存与真实组件红绿证据

原作拖动时每次读取`StickTF.localPosition * MaxLengthfen1`并调用`GameCoreCenter.Move`，包含精确零；`Move`直接写方向，`ResetJoystick`只清拖动和视觉状态。因此“+X拖动→回精确中心→释放”应保留零。旧项目通用noncenter-zero fallback使`persistedDirection`还停留在+X，实际组件释放时恢复该值。

Before对照只将`VirtualStick.UpdateFromScreen`恢复为旧调用，新helper虽存在但未被该入口调用；此对照源码身份单独保存在`unity-sources-e030-before.json`，不宣称它与E-029源码逐字节相同。实际Unity在第9项报`Accepted center release restored the earlier nonzero steering ... actual=0.8761904,0`并退出1，脚本仅在匹配该错误后认定重现成立。

修复使用独立`SetDraggedTouchDirection`入口：先按原语义调用`SetTouchDirection(direction,false,targetRelativeFeed)`，再将本次原始方向写入`persistedDirection`，精确零同样覆盖。真实拖拽改走该入口，删除无用`centered=false`局部变量；通用直接调用fallback、tiny native非零样本、目标相对feed、点击停球和正常发送门控仍有各自合同。修复不将样本标记为`TouchCentered=true`，也不转成ForceSend。

新增`OfficialStickGeometryVerification`使用实际`ScreenUI`、`VirtualStick`和EventSystem，覆盖native/raw×固定/浮动×pointer-up/raw-ended/raw-canceled/UI-release的16组合及通用fallback。首轮完整修复后成功材料保留为`*-e030-attempt1`；随后补齐测试备份键`controls.joystickResponseSpeed`，让敏感度、响应速度和固定设置均恢复，再跑完整聚合获得final130项PASS及实际退出0。

### 14.2 容量已证明的差异与待实施合同

完整原生`Scene::Scene(250,250,123456789)`已执行至ret，默认50×50格子，刺池初始1块×64且free64。五例执行证明63→64不扩块，64→65和128→129分别新增第二、第三块；64刺吞两颗孢子母121/子107。完整移除/回收再创建确认最早空闲块、块内LIFO `[3,1]`及复用地址仍分配新ID1066/1067/1068，逻辑列表保持unsigned ID顺序。

独立修复前Domain探针四例以E-030时点实际Release源码执行，63边界可分刺，64边界母214/228且无子刺，状态`PASS_CURRENT_MISMATCH_REPRODUCED`表示差异重现成功。该专项没有生产容量改动。`followup-capacity/capacity-contract.md`为当时的下一阶段设计：独立Legacy64/ExpandBlocks64V1政策、六数组/scratch/grid扩容、Legacy单ulong快照修复、checkpoint/replay/hash与room envelope、独立能力协商、复制容量校验和presentation连续迁移；随后E-031实施见第15节。Owned不含世界刺，不能仅因容量升级codec；工程上限属于实现资源界限，不能写成原生总数限制。

### 14.3 固定材料与验收边界

| 材料（相对case根） | 结果或SHA256 |
| --- | --- |
| `stick-geometry-e030-before.json` | `passed:false/checks:9`；`9CFF3CA3FF8E24A5AF5705E966AD276C12A3928C917A48665CE1F619A6D1B16A` |
| `unity-exit-e030-before.log` | 实际退出1；`B70A2BB4E673C4A204A1D187CE32F65A45980FF9A75F079ACE2EBAC9B3C6053B` |
| `stick-geometry-e030.json` | `passed:true/checks:130`；`EA1CD247173E3B412D339D097395F62B1E0A70B134D32B6A2BC337D325E70E3B` |
| `unity-verification-e030.log` | 完整PASS含`stick_geometry`；`62301E9F4F80A68BBF1D70FE1ACED498571F18D48AACE1BFA0904758583B2130` |
| `unity-exit-e030.log` | 实际退出0；`36550650392E37542E65377CC2AADB564C0E5B99C986EAE1BD876FD576C6A941` |
| `unity-sources-e030.json` | 三项最终输入/Editor源码身份；`E58537DA159C2FB9AE1E98DAB7987F979E4761DA10D5CCB3974BCB0EBC6ECC3E` |
| `native-steering-unity-e030.json` | `passed:true/checks:36538`；`B24DA1A4997C883D77B84D87CA115A23AD25A8A94F2862012C40139A229FC6DA` |
| `input-verification-e030.json` / `movement-cadence-e030.json` / `arrow-verification-e030.json` | 均passed:true，分别179/106/876项，完整hash由E-030证据清单固定 |
| `unity-input-files-before-e030.json` / `unity-input-files-after-e030.json` | 四保护文件before/after/current一致 |
| `followup-capacity/wheel-capacity-native.json` | 五例PASS；`a2c3585ea256f9490d27b6a643ec08aa2cfc2b4bafe473429e4d1a7426396b9c` |
| `followup-capacity/wheel-pool-initialization-native.json` | 完整原生构造PASS；`d686e8bba71e8b9d083325861a98a88896442983dc268b4bd3b606f7e813bb90` |
| `followup-capacity/domain-capacity-before.json` | E-030修复前固定64差异四例；`D2F209D0721F8DB38A53F0796A22448F398121F70E5F19635F92D1283FE1A960` |
| `followup-capacity/native-capacity.sha256` | 十项原生专项材料；`E5E4E8E0EE3D84EF38C827F3CDFEAA6B8964D0FA0B0CFEA4249B6E2EF84CED5F` |

[e030-source-manifest.json](E:/ballofball/work/2026-10-20-feel-parity/e030-source-manifest.json)固定81项源码、metadata、项目链接、协议DLL及独立fixture，包括先前本地工作，不将所有差异归于本阶段。[e030-final.sha256](E:/ballofball/work/2026-10-20-feel-parity/e030-final.sha256)固定43份证据；冻结时另逐项验证E-029的27份、E-028的21份和容量专项10份全部匹配。E-029历史源码清单不用于证明E-030已改文件仍同hash，所有旧清单保留。

E-030只重跑完整Unity，未重跑.NET、业务或独立性能；Release0警告/0错误、24组official-feel和UDP/WS等结果仍归E-029。容量专项证明客户端普通type0及本地缺口，未证明线上配置、OOM/特殊类型/编号环绕。普通房live526、长按/PRNG、服务器权威、历史无标记存档迁移、真机手感与Player构建仍待完成，本阶段没有构建新Player或部署。

### 14.4 复现

完整验证入口为`verify-e030.ps1 -Mode Final`，脚本固定e030输出名并拒绝覆盖；冻结后须先采用新证据标签。`-Mode Before`依赖已记录的旧调用对照，不能在修复后的源码上当作通过测试。聚焦真实组件的独立复现命令如下，首次使用该新输出路径：

```powershell
& 'E:\unityhub_assets\2022.3.62f3c1\Editor\Unity.exe' -batchmode -quit -projectPath 'E:\ballofball\unity_ball' -executeMethod Ball.Editor.OfficialStickGeometryVerification.Run -screen-width 1280 -screen-height 720 -officialStickGeometryReport 'E:\ballofball\work\2026-10-20-feel-parity\stick-geometry-e030-rerun.json' -logFile 'E:\ballofball\work\2026-10-20-feel-parity\unity-stick-geometry-e030-rerun.log'
```

原生与Domain容量复现命令见[容量专项报告](E:/ballofball/work/2026-10-20-feel-parity/followup-capacity/2026-10-20_reverse-wheel-capacity-report.md)。原生脚本固定输出路径，需保留原始产物；Domain探针按修复前源码与特征断言执行，后续容量实现后不应再把该Before缺口断言视为当前验收。完整目标继续active。

## 15. E-031：独立刺容量政策与跨模块验收

- title: 原生64块扩容合同的Domain、持久化、协商与呈现实施，以及补充吞噬优先级证据。
- observed_at: 2026-10-20，Asia/Shanghai；源码冻结于`2026-10-20T23:25:00.4308658+08:00`；补充优先级原生执行记录为`2026-10-20T15:19:18.221109+00:00`。
- source_type: native execution/source/command/log。
- source_ref: `VirusCapacityRules.cs`及`e031-source-manifest.json`所列88项源码；`verify-e031.ps1`、下表日志/JSON、`capacity-e031`审计和`priority-followup-e031`原生专项。
- artifact_path: `E:\ballofball\work\2026-10-20-feel-parity`；各材料按本节相对路径定位，原E-028/E-029/E-030及原生容量目录保持封存身份。
- content_hash: 88项源码清单SHA256为`95917DED1A637CBF42CAE7771DD0152C1022AEB20B6AE70706E1D4230AF312C9`；122项证据清单SHA256为`8D4F27F040B269393365F3474FD83E31A797D7A7A1BB09572B02FE3F4DC1EBD9`；重点文件见15.3。
- repro_command: 15.4的新标签命令；原生补证脚本使用独立输出目录，已有冻结文件不可覆盖。
- linked_workitem: WI-002至WI-006；finding_ids: F-013,F-014,F-015,F-016，并回归F-001至F-012；path_ids: P-001,P-002,P-003。
- supersedes: E-030之后的当前容量实施和本地源码验收状态；E-030仍表示当时中心释放修复及Before容量缺口，历史日志、清单和hash不覆盖。

### 15.1 独立容量合同及兼容实施

新增`VirusCapacityPolicy`：`Legacy64=0`为缺省，`ExpandBlocks64V1`从64按块增长，最后一块截至工程上限10000。10000是项目资源限制，原生证据只证明块大小和动态扩容，未证明官方世界总上限。新本地与在线配置工厂显式选V1；历史配置按原身份恢复，容量策略独立于交互和衰减政策，配置指纹增加`-viruspool1`后缀。

Domain同步扩展刺的六组数组、scratch及网格；稳定生命快照保留新生本阶段不Move、后续玩家阶段可见、回收复用新生命的合同。Legacy路径以动态生命快照替代单`ulong`，防止索引大于63时移位别名。checkpoint缺省策略仍为0，恢复先验证所有输入再安装，保持精确容量、生命和顺序；full/replay/hash、训练及AI高槽读取相应贯通。53份旧二进制图像逐字节保持，世界刺不属于Owned数据，本轮没有为容量引入owned codec5或frame5。

网络使用独立Hello字段`virus_capacity_v1=23`和Baseline字段`virus_capacity_policy=30`。V1房间即使当前仅64存储，也在ticket/session/reservation消耗前拒绝未协商的player和watch；新能力与既有physics/native输入协商分开。room envelope4承载V1，旧1/2/3格式保留原规则；合法8例及畸形30例验证通过。真实UDP/WS覆盖稀疏第65、129、10000槽的增长、运动、隐藏及重入，接收端先验证全部候选再安装，session内政策固定。

latest和buffered两种`NetworkPresentation`增长时迁移已有运动状态、Epoch、BornAt、半径/相机历史及feed扩容偏移，持续流中保持原有实体状态。真实Unity每种模式55帧，Camera.Render确认高槽刺上屏改变像素267/267、离屏0/0；相机位置/缩放、原有body半径及原有virus位置误差均为0。此证据覆盖容量扩展连续性，不等于已完成真实吐球吃回的相机对照。

### 15.2 失败保留与最终验证

初次Release build因测试中的`SceneDelta`名称歧义失败，原日志保留为`dotnet-build-e031-attempt1.log`。统一attempt2在真实WS sparse测试超时，原日志保留为`official-feel-e031-attempt2.log`；定位为实际发送链`FlushSpectatorCamera → QueueControl(frame,null) → SendQueuedControlAsync`对可空`Timing`无条件执行`Interlocked.CompareExchange`。修复仅在Timing非null时记录发送时间，真实控制帧继续发送。最终统一重跑全部通过，不能把该失败改写为单纯等待时间不足。

最终Release build为0警告/0错误；official-feel共26组PASS，包含容量Domain807项、envelope8/30以及真实UDP/WS。dynamic-feed-capacity、四政策网络、旧packing、training和room-checkpoint均PASS。Business重新build并通过13项持久化检查；E-027曾运行的额外4项继续作为历史结果，不计入本次13项。

首次`e031`及WS修复后的`e031-final`完整Unity均实际退出0。最终六份计数JSON均`passed:true`：virus1685/native36538/input179/geometry130/cadence106/arrow876；body/camera/gameplay/network等既有分组继续通过。ProjectSettings.asset、ProjectVersion.txt、manifest.json和packages-lock.json四个保护文件before/after hash一致。没有新Player构建或部署；独立性能成本仍引用E-028，未将其改写为本阶段测量。

补充8个原生优先级案例全部通过：低BallID先取得同位置资源；自合发生在Move半步内部；刺在敌人前处理；敌owner与敌球单遍、失败候选不回扫；下一本方球重新取得敌owner当前列表。原生`Player::Update`中的本方快照`0xaa77c`、Move×2`0xaaa54/0xaaa74`、网格`0xaaac8`、逐敌owner当前表`0xaab78`及单遍候选`0xaac28`与当前MainPerBallV1静态结构吻合，未发现新的确定优先级错误。本轮没有执行新Domain对应8例。原生客户端此路径移除food/feed而不加分，项目严格权威即时加15是显式政策；案例1/4原生340/430与项目源码预期355/445分别记录，不冒充同值实测。

相机另有仅静态确认的差异：原作`BOBGameData.UpdateTime`按完整`Time.deltaTime`计算`Clamp01(dt*5)`，普通`CameraFollow.Update2D`在误差大于`.01`时使用该系数；E-031 renderer先将delta裁到0.1秒。0.2秒帧对应原作系数1、本地0.5，E-031未修改，标为F-016/pending_E032。此前0.10秒半径过滤属于本地优化；用户当前关注官方对照，不预设真实吐球一定抖动。实际权威吐球出生、减速追上、吃回再经OwnedState校正的连续夹具仍待后续运行，Owned kernel本身不预测ingestion。

### 15.3 固定材料与验收边界

| 材料（相对case根） | 结果或SHA256 |
| --- | --- |
| `dotnet-build-e031.log` | Release 0警告/0错误；`B1F41F07FC8D03F12A5F60C9D1D5015000F54F17B47C7F22212DF085F03B99E4` |
| `official-feel-e031.log` | 26组PASS，容量807项、envelope8/30、真实UDP/WS；`F9F6721C4D8D736DC3B8B0B5072E9BCA41C264EAC3EE418458F3B644F386111E` |
| `unity-verification-e031-final.log` | 全链PASS含virus_capacity；`84D8975F4F9246E3837A207D58DACD3094819F25657CACDE2750910A443C271F` |
| `unity-exit-e031-final.log` | 实际退出0；`36550650392E37542E65377CC2AADB564C0E5B99C986EAE1BD876FD576C6A941` |
| `virus-capacity-e031-final.json` | 1685项、latest/buffered各55帧、真实像素；`0BA24A2153CCD577D28ECE517E9EEF522CCC31544B86CA8CF326F9ACEE8F63F3` |
| `native-steering-unity-e031-final.json` / `input-verification-e031-final.json` / `stick-geometry-e031-final.json` / `movement-cadence-e031-final.json` / `arrow-verification-e031-final.json` | 分别36538/179/130/106/876项，均passed:true；逐项hash由122项清单固定 |
| `business-build-e031.log` | build通过；`70F47A6B95AFFC0E47DAE74616359D0CC209DFE0728DF2776B1C43B340B94DB7` |
| `business-lobby-persistence-e031.log` | 13项PASS；`33072A315BBFD12BBD5D91C2A371C2470BB212B69FD558880E9676377146AE85` |
| `priority-followup-e031/priority-native.json` | 原生8/8；`e1c688215eedca8f4c1fac4fe95f8c831c47ba52005a260c3942be0feb689d06` |
| `priority-followup-e031/replay_priority_followup.py` | 新探针；`7C10035E64CAD3F7FD6DBF878847B8B1FAD5443235E5E791513BD2F368E54FF6` |
| `capacity-e031/domain-implementation-audit.md` / `capacity-e031/network-implementation-audit.md` | Domain与网络专项实现审计；网络审计写于最终统一重跑前，最终结果以上述固定日志为准 |
| `e031-source-manifest.json` | 88项source；`95917DED1A637CBF42CAE7771DD0152C1022AEB20B6AE70706E1D4230AF312C9` |
| `e031-final.sha256` | 122项evidence；`8D4F27F040B269393365F3474FD83E31A797D7A7A1BB09572B02FE3F4DC1EBD9` |

源码清单包括先前本地工作，不将所有差异归于E-031。E-031最终独立审核全部通过：source88/88、evidence122/122，历史E-02821/E-02927/E-03043/native-capacity10逐项匹配，Unity四个保护文件before/after/current一致；清单hash与上述固定值相同。旧清单保持原阶段意义，88项source只固定上述时点，后续E-032相机代码改变须使用新清单，不能把本次审核外推为后续源码验收。

本阶段完成显式容量合同及其本地验证；普通房live526、长按/PRNG、线上owner调度/可见列表和服务器权威、特殊类型、无标记历史存档迁移、完整真机手感及Player构建仍有边界。新增优先级8例属于原生执行加项目静态对照，相机差异属于静态待修；完整1:1目标保持active。

### 15.4 复现

使用新标签保留E-031固定日志；Unity依赖DotNet生成同标签的七个camera pb输入，按以下顺序执行：

```powershell
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e031.ps1' -Target DotNet -Label e031-rerun
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e031.ps1' -Target Business -Label e031-rerun
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e031.ps1' -Target Unity -Label e031-rerun
```

脚本拒绝覆盖已有日志，不能再次以`e031`或`e031-final`标签覆盖冻结材料。原生8例的输入、函数范围和独立输出要求见[吞噬优先级专项报告](E:/ballofball/work/2026-10-20-feel-parity/priority-followup-e031/2026-10-20_reverse-bob-priority-report.md)；这里记录复现方式，不表示已经用新标签再次执行。E-032应以实际权威吐球及吃回驱动连续scene/presentation/prediction/renderer对照，保留E-031验收身份。

## 16. E-032：普通2D相机公式与真实吐球吃回对照

- title: 普通2D缩放完整帧delta对齐与连续权威吐球、自然吃回、预测身份确认和renderer验证。
- observed_at: 2026-10-20，Asia/Shanghai；source_type: source/command/log/serialized Domain fixtures。
- source_ref: `WorldRenderer.cs`、`OfficialCameraVerification.cs`、新增`OfficialFeedCameraVerification.cs`及其meta、`FeedCameraFixtureChecks.cs`、`Program.cs`和聚合验证接线。
- artifact_path: `E:\ballofball\work\2026-10-20-feel-parity`；下表采用相对case路径。
- content_hash: 本次更新尚无E-032冻结清单，不声明新hash；E-031及更早固定清单保持原身份。
- repro_command: 本节末尾的新标签命令；本次最终实际调用为`verify-e032.ps1 -Target Unity -Label e032-attempt3`。
- linked_workitem: WI-003,WI-005,WI-006；finding_ids: F-016；path_id: P-002。
- supersedes: 当前相机“仅静态确认、待E-032”的实施及验证状态；第15节继续表示E-031冻结时点，不改写历史证据。

### 16.1 公式差异与窄范围修改

原作`BOBGameData.UpdateTime`为`Clamp01(Time.deltaTime*5)`，普通`CameraFollow.Update2D`在差值严格大于`.01`时Lerp。项目E-031先把帧delta裁到0.1秒，因此0.2秒帧系数由原作1变为0.5；真实修复前组件验证最大误差4.0204773，实际Unity退出1。

生产修改仅让普通2D zoom使用完整渲染帧delta，严格`.01`门和3D原有裁剪行为保留。最终相机公式96项PASS，`maxOrdinaryError=0`、`maxLegacy3DError=0`。0.10秒半径缓冲继续作为本地策略，未将其称为官方公式。用户明确要求“也不是抖动把 也或许没有问题 主要是想让你和官方比对下就是了”，本阶段按行为对照记录，不预设存在视野抖动缺陷。

### 16.2 真实出生、自然吃回与连续呈现

`FeedCameraFixtureChecks`由实际FullDomain生成单球/双球两组连续权威轨迹，导出2个baseline及140个compact delta，共142份pb；包含Owned images、动作回执和processed controls。初始化后不手动改世界，实际吐球出生均在tick5，单球自然吃回tick54，双球分别tick69/70，合计3次真实birth和3次自然吃回。Owned kernel不预测ingestion，吃回质量经权威状态校正进入预测/呈现链。

真实Unity连续使用scene/prediction/presentation/renderer，覆盖30/60/120/144 FPS、单球/双球、0与40至50ms到达偏移、RTT80ms，共16组42634项PASS。以本地保留半径策略与官方公式参照对照，单球中心最大差小于`.000494px`，最大zoom差`.1050987244`；双球中心最大差`.8030726314px`，最大zoom差`.0346870422`。这些是本地0.10秒半径策略对应的量化差异，不据此判断用户画面抖动，也不声称取得官方线上同条件网络实测。

60/120/144 FPS且到达时序变化的组合有额外未claim预览：单球1个、双球2个，均随release消失；所有真实birth都由原预览相同identity确认。预览可因输入到达或停止而取消，不能把`preview数量==真实birth数量`当作必要条件。attempt1/attempt2因该错误测试假设失败，原日志保留；最终移除这一等式要求，并增加tick、质量、生命和confirmed实体的实际验证，生产预测规则未因该断言改变。

### 16.3 实际材料与最终验收

| 材料（相对case根） | 实际结果 |
| --- | --- |
| `unity-verification-e032-before.log` / `unity-exit-e032-before.log` | 修复前公式反例，最大误差4.0204773，实际退出1 |
| `dotnet-build-e032.log` / `feed-camera-fixture-e032.log` | fixture构建及实际FullDomain导出通过，2baseline+140delta、3birth/3自然吃回 |
| `camera-e032/feed-chain/feed-camera-fixtures.json` | 单/双球权威轨迹与142份pb的输入清单 |
| `unity-verification-e032.log` / `unity-verification-e032-attempt2.log` | 错误要求所有预览成为真实birth的失败记录，保留历史观察 |
| `camera-e032-attempt3/camera-frame-delta.json` | `passed:true`，96项，普通2D及历史3D最大误差均0 |
| `camera-e032-attempt3/feed-chain/feed-camera-comparison.json` | `passed:true`，42634项、16组，逐组记录中心/zoom差和预览确认身份 |
| `unity-verification-e032-attempt3.log` / `unity-exit-e032-attempt3.log` | 完整input/native_steering/stick_geometry/virus_capacity/body_visual/camera/arrow/gameplay/network PASS，实际退出0 |

E-032本地验收覆盖上述公式和真实连续链，未新增Player构建或部署。E-031的122/122证据、历史21/27/43/10和四保护文件独立复核仍表示其冻结时点；没有使用旧源码清单证明E-032新文件已冻结。本次文档更新不虚构E-032 manifest或hash。

采用未使用的新标签复现，保留现有结果；`FormulaBefore`针对已保存修复前对照，不能在修复后源码上当作通过测试：

```powershell
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e032.ps1' -Target DotNet -Label e032-rerun
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e032.ps1' -Target Unity -Label e032-rerun
```

## 17. E-033：普通目标半径取景的直接对照

- title: 依据真实调用链移除普通2D的额外小半径滤波，以完整吐球自然吃回轨迹检验公式一致性。
- observed_at: 2026-10-20，本机Asia/Shanghai；精确时间由源码清单记录。
- source_type: recovered IL/source/actual Unity execution；linked_workitem: WI-003,WI-005,WI-006；finding_ids: F-017；path_ids: P-002。
- source_ref: `GameCoreCenter.GetPlayerView` Method0x12b9/RVA560352；`DrawCircle.ViewRadius/SetRadius/Score2Radius`；`camera-e033-before`与`camera-e033`。
- artifact_path: `E:\ballofball\work\2026-10-20-feel-parity`。
- content_hash: `e033-source-manifest.json`为`E2BF1429C6F45ACDED5776D4CE7FAED5D22F583A9526E9E4C2D55D1E72833F1E`；`e033-final.sha256`为`B0CEDAB54D321D64EF179B9156874BFFBB2A815D7F8BB95E399019F57B1139EF`。
- supersedes: E-032关于当前普通2D保留0.10秒半径策略的实施状态；不改写其历史结果和已冻结文件。

### 17.1 分支证据与实施

真实路径为`CameraFollow.Update2D/GetOrthAndtarget → GameCoreCenter.GetPlayerView`，不能用相似的`PlayerBase.GetPlayerView`代替直接证据。普通分支对本方每球读取`SelfControl.CurPos`和`ViewRadius`，取矩形中点；`ViewRadius`在`ZoomScale=false`时直接返回目标`Radius`。`SetRadius`先立即更新Radius，再启动可见尺寸动画，故非ZoomScale相机不应继承1.7秒动画或额外0.10秒逐球半径滤波。

E-033普通2D改为直接使用量化目标显示半径，历史3D仍取原`CameraViewRadiusState`，该状态继续逐帧维护以保持模式切换连续性。可见半径动画、呈现位置、物理、缩放公式及动作预测均未为此改变。删除人工交替586/600质量并断言“跳动必须减小”的旧测试；当前用户要求是官方行为对照，真实FullDomain动作链按官方目标半径独立计算的中心和zoom成为相应验收条件。

官方仍有其他分支：ZoomScale或ZoomScale3D配置可使ViewRadius取实际transform scale；全局`curviewscale`向`viewscale`做delta系数Lerp，默认初始化1；`ViewScaleFactor`初始化.5；非观战位置有外界裁剪，最终相机还可增加`OffsetRight*Size`。这些规则不能被“所有配置都直接零偏移”概括。本项目静态普通皮肤和本组正常边界、恒定倍率夹具只证明其中对应路径，后续运行时采样及特殊分支另行记录。

### 17.2 红绿与真实完整回归

Before仅增强真实链验收，生产仍为提交`914a4c2`的半径filter；实际Unity退出1，16组完整结果全部落盘，首个断言报告单球30fps zoom差`.0906496`。这与E-032已量化的单球最大zoom差`.1050987244`、双球最大中心差`.8030726314px`一致，不将其定性为用户画面抖动。

生产修复后实际Unity退出0。`camera-e033/feed-chain/feed-camera-comparison.json`为`passed:true/checks:42650/trials:16`，各组`maxCenterDifferencePixels=0`、`maxZoomDifference=0`、`finalZoomDifference=0`；保留相同真实出生、自然吃回、生命周期、权威质量、可取消预览与确认身份断言。相机长帧96项、输入179/native36538/geometry130/virus1685/cadence106/arrow876及body/gameplay/network分组全部通过。没有因相机对齐更改Owned不预测ingestion的职责。

`freeze-e033.ps1`记录93项source、321项evidence；冻结时逐项验证历史E02821/E02927/E03043/E031122/E032646及native-capacity10均匹配，Unity四个保护文件before/after/current一致。源码清单只代表该阶段，后续输入边界修复须另行记录；未新增.NET或业务重跑、Player构建和部署。

### 17.3 复现与调用路径

```powershell
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e033.ps1' -Target Unity -Label e033-rerun
```

脚本从已冻结的E-032真实输入和E-031相机系数fixture复制只读数据到新目录，拒绝覆盖已有标签。P-002在此补充：真实权威出生/回吃 → 验证并安装wire状态 → owned/presentation选定样本 → 直接目标Radius构造bounds → 官方非线性目标与完整帧delta Lerp；每步由E-032/E-033输入和实际渲染结果关联。剩余风险仍包括官方实时参数、特殊模式/皮肤、服务器调度及真机同条件对照，完整目标保持active。

### 17.4 提交、远端合并与复核

E-033六个源码/验证/文档文件提交为`b5a3a42150c98c952a8bd5319d48c271d427ad15`。push前发现远端新增`b29833758e3869303c0bf018b3610c63431ff119`，内容为`MatchSimulation.Interactions.cs`的静态food排序缓存；无冲突合入merge提交`25ce91747c49918fb71932993de370091ff28db6`，随后push成功，`ls-remote`已核实远端main与该提交一致。此状态对应本次记录时点。

合并后实际执行以下.NET聚合命令，工具返回退出码0。该次执行未新增冻结日志文件或清单；E-033已有93项源码、321项证据及完整Unity退出0仍对应合并前冻结时点，不能将旧source清单当作合并后全部Domain源码身份，也不将本次.NET结果改写为新的Unity或Player验收。

```powershell
& 'E:\ballofball\tools\dotnet\dotnet.exe' run --project server/tests/Ball.DomainChecks.csproj --configuration Release --no-restore -- --official-feel-checks
```

## 18. E-034：真实完整场景与公开Step吞噬顺序对照

- title: 将E-031八个单owner案例扩展为真实完整Scene.Update，并以同球初值运行项目公开Step。
- observed_at: 2026-10-20至2026-10-21，Asia/Shanghai；精确执行顺序见[专项timeline](E:/ballofball/work/2026-10-20-feel-parity/priority-followup-e034/timeline.md)。
- source_type: file / actual native emulation / public Domain execution；linked_workitem: WI-004,WI-005,WI-006；finding_ids: F-018；path_ids: P-003。
- source_ref: [完整帧专项报告](E:/ballofball/work/2026-10-20-feel-parity/priority-followup-e034/2026-10-20_reverse-bob-fulltick-priority-report.md)、`priority-fulltick-native.json`、`priority-fulltick-domain.json`。
- artifact_path: `work/2026-10-20-feel-parity/priority-followup-e034`。
- content_hash: native JSON=`603FB0104C96D34705FBBFA9AC714DF0E3F3143A71C1F25EE45EA409604AAD52`；Domain JSON=`C22B24BE8BE7655C25B9F6F27FF6A1B58A96ABB0B35C571A842C58935669F84A`；48项source清单=`49A737BB8C0E766C8D979A8DFE7854C60EB889BA230CE85AE21A38D13246C75B`；15项证据清单=`A717925327CD0A83F2A3DA19CFDC6C34A73B92EA01D30AD4F8B648B0F409FA48`。
- raw_excerpt: 原生八例通过；Domain`8/8`、`169 checks`通过，最终构建0warning/error。
- supersedes: E-031关于八例“仅原生单owner实测、项目仅静态对照”的后续覆盖范围；旧单owner结果及冻结文件保留。

### 18.1 执行边界与八例结果

原生探针实际调用`Scene.Update(0x9e2c0)`，完整执行投射物、Scene自身owner调度、全部Player.Update、UpdateScore/UpdateView及TimeAction。受控`random_player=0`下，真实入口和返回Trace证实顺序为`[1,2]`或`[1,2,3]`；不是在Python中手工串接owner。首owner返回边界再次核对旧E-031质量/生命，八例全保留原义。

Domain探针通过公开checkpoint建立初值后只调用一次公开`Step(PlayerCommand[])`，配置显式为`MainPerBallV1 / Legacy / ExpandBlocks64V1`，导入外部PlayerIds一致；没有反射私有内核或步后写世界。运行引用当时已有Release Domain DLL，原件与复制件SHA256均为`6DCD527A555BBBD29B28CDC2A129DAA61ED95CA9A1DE25D8DA16A4C6C6C0CE49`。八例均实际运行，169项检查覆盖目标归属、生命、质量、真实吞噬事件及新生球不进入旧移动快照。

| 案例 | 原生完整帧 | 项目公开Step |
| --- | --- | --- |
| 低ID小球抢共同目标 | 本方340/500，敌删除 | 本方355/500，权威food/feed增加15 |
| 满16球抢刺 | 本方440/500及14颗远处10分球，无新生，敌删除 | 相同质量、生命与目标归属 |
| 抢刺后敌目标换归属 | 小球母30+9子30，大球吃敌到640 | 相同；9个新生命未参加入口移动快照 |
| 首半步自合再吃敌，frame25 | 150+100合并后吞敌180，到430 | 权威食物/孢子加15后445，Legacy末尾衰减到443.97650146484375 |
| 自合、吃刺、被后续敌owner反吞，frame25 | 首owner母35+9子35；敌随后吞完10球到530 | 本方全删，敌10次吞噬仅最后一次消灭，Legacy衰减后528.781005859375 |
| 跨owner即时增重 | 200→340→580，两敌删除 | 相同归属、质量和事件顺序 |
| 跨owner不回扫 | 先拒240、再吃140到340，240保留 | 相同；无回扫事件 |
| 下一本方球重取敌当前列表 | 小球340、大球740，两敌删除 | 相同；第一吞噬非消灭、第二为消灭 |

### 18.2 Finding、政策差异与调用路径

F-018，`severity=n/a_re`、`category=reverse_algo`、`status=validated`、`confidence=high`，evidence_ids=[E-031,E-034]，location=`Scene.Update / MatchSimulation.Step`：八例受控正序完整帧未发现新的确定排序差异。自合再爆刺例证明单owner边界不等于整帧终态。原生客户端food/feed移除不本地加分与项目即时权威加15，以及frame25项目Legacy末尾衰减，分别解释表内质量差异；不据此修改权威政策或声称官方服务器采用相同规则。

P-003补充路径：保存的E-031输入 → 真实Scene.Update及owner边界Trace（E-034/F-018）→ 完整帧生命/质量 → 相同球初值的公开checkpoint与Step（E-034/F-018）→ 按声明政策检查质量、事件及新生快照。Domain公开API没有逐owner回调，本轮未伪造Domain入口Trace。其Step会重算移动目标，不能外推Q20/float全轨迹、任意边界、回收或线上PRNG/服务器调度等价。

### 18.3 复现和冻结

复现命令、依赖及失败日志见专项报告“复现”节；探针拒绝覆盖已有JSON，须使用独立新标签/目录。本轮首构建输出路径设置警告和首运行checkpoint代次夹具验证失败均保留，修正夹具和构建参数后最终0warning/error、八例/169项通过，未修改生产代码。原生8/8、Domain8/8与全部15项证据均由独立清单冻结；48项source清单只绑定当时来源，后续远端缓存合并不重写该清单。

## 19. E-036：官方Team活球相机实时参数

- title: 只读采集官方进程实时相机参数，区分Team活球与后续BigBall空球配置。
- observed_at: 2026-10-21，Asia/Shanghai；Team活球为`2026-10-21T00:03:52.229955+08:00`，其余精确时间见summary。
- source_type: memory / file / recovered IL；linked_workitem: WI-002,WI-003,WI-005,WI-006；finding_ids: F-019；path_ids: P-001,P-002。
- source_ref: [实时专项报告](E:/ballofball/work/2026-10-20-feel-parity/camera-runtime-e036/live-20261021/2026-10-21_camera-live-e036-report.md)、`live-camera-summary.json`、两次原collector结果、三次FlatBuffer补充结果及七份getter IL。
- artifact_path: `work/2026-10-20-feel-parity/camera-runtime-e036/live-20261021`。
- content_hash: summary=`73ACF972589B277FD075FE76CDCF71F47F8E10FF9737194DF58CB3D24EB11C2B`；20项`live-camera.sha256`=`1E2E5B29F29419495142F4473AB3106FF015CCB6AC02868087ABC2A5C5D2688C`。
- raw_excerpt: 五次`completed=true`、`script_error=false`、`errors=[]`；其中一次SelfPlayer非空且BallCount=1。
- supersedes: 补充早先未取得的对局活球参数；设备拒绝比赛的旧截图仍为原时点证据，不覆盖它。

### 19.1 真实值及模式边界

动态PID17971的原collector attempt1取得mode1/Team、SelfPlayer非空但BallCount=0，不能算活球。attempt2才取得Team活球：`BallCount=1`、`Radius=.75`、`mScore=curScore=10`、`Size=6.928203582763672`。后续三个补充采样均为mode8/BigBall、BallCount=0、Radius/score=0、Size=`16.089088439941406`、OutSide=270。mode枚举值由固定哈希真实IL核对。

五次共同采得`OffsetRight=0`、`CameraFollow.ViewScale=1`、`GameCoreCenter.viewscale=curviewscale=1`、`ViewScaleFactor=.5`、非线性除数`8/1.5`、`SendOffset=.009999999776482582`秒。读取是顺序字段快照，没有暂停游戏，不能当作同一原子帧，也不覆盖所有皮肤、模式或未来时点。

### 19.2 Finding及尚未确认参数

F-019，`severity=n/a_re`、`category=reverse_algo`、`status=validated`、`confidence=high`，evidence_ids=[E-036]，location=`GameCoreCenter / CameraFollow / DrawCircle`：上述Team活球及共同相机字段为实际采得值；活球时`ZoomScale/ZoomScale3D`仍未知。原collector按字段名读取计算属性得到`available=false`，不能写成false。

七份真实getter IL证明ShopBaseConfig从FlatBuffer ByteBuffer读取vtable key294/262的int并比较`>0`，空ByteBuffer分支返回false。补充collector仅字段读取及按该规则解释已有内存，三次均在后续BigBall空球时得到ByteBuffer=null、false/false；这既不能倒推此前Team活球皮肤flags，也没有实测覆盖非空buffer解析路径。约10ms的SendOffset只表示移动提交目标，未恢复live526或native-held字段，不能推出长按吐球间隔。

P-001/P-002补充只读路径：动态`adb pidof` → 短时attach → metadata字段定位 → 读取core/camera/player及配置字节 → 按已核实getter规则解释 → 保存结果 → detach（E-036/F-019）。本批没有游戏输入、对象写入、未知gameplay getter调用或持久hook。下一步同条件镜头判断仍需BallCount>0时同时取得皮肤flags；普通房526/held继续未闭合。

### 19.3 冻结与只读复核

本批独立清单绑定20个文件，包括本目录除清单自身外的16个文件及相邻原collector、两个原始结果等4个来源；本目录连同清单共17个文件。写入本补记前已执行下列只读复核，返回`passed=true`、`hashed_files=20`、`captures_verified=5`；固定IL样本SHA256为`8C8752B40A00396C46A02B222F8D398E72A58FF4668C02883AD77D555FFDBC98`。本补记不修改这批冻结文件。

```powershell
& 'E:\ballofball\work\2026-10-20-feel-parity\camera-runtime-e036\live-20261021\freeze-live-camera-e036.ps1' -VerifyOnly
```

## 20. E-035：严格float轮盘阈值与真实模块选择

- title: 官方同目标拖拽门的真实UGUI派发修复，以及混合输入模块两例红绿验证。
- observed_at: 2026-10-21，Asia/Shanghai；混合模块阶段冻结于`2026-10-21T00:23:21.8785256+08:00`，hover后续冻结于`2026-10-21T00:28:57.9858776+08:00`。
- source_type: file / recovered IL / runtime field / actual Unity execution；linked_workitem: WI-002,WI-005,WI-006；finding_ids: F-020；path_ids: P-001。
- source_ref: E-024/E-026官方输入证据、安装的`com.unity.ugui@1.0.0`、`OfficialStandaloneInputModule.cs`、`ScreenUI.cs`、`OfficialJoystickThresholdVerification.cs`、本节日志和JSON。
- artifact_path: `work/2026-10-20-feel-parity`，以下均为case相对路径。
- content_hash: `e035-configuration-source-manifest.json`的101项source清单SHA256=`3CAF7DB1AE7895A5827965A638F58785BE6045CB4F5B0BF63ECF18279AE6A3CC`；`e035-configuration-final.sha256`的172项evidence清单SHA256=`580DF3EA90A2E421AF7B511762C22F5B23173229B6A3C18B9C99A7266077AEEE`。
- content_hash_latest: hover后续101项source清单SHA256=`A8F4B54F431508109C76442BBF1F03AA9045E68DA6EF8F0F8DC3A61CBDC885C4`；323项evidence清单SHA256=`CBF5E75FF41F190DB04ADB6E2474AF3DFC3708DDDF4D4AC3D59FEBD8FC833E38`，文件及验收见20.4。
- repro_command: 第20.5节新标签命令；固定标签输出拒绝覆盖。
- raw_excerpt: 混合模块阶段`cases=25 checks=239`，hover后续`cases=25 checks=247`；完整聚合`PASS input joystick_threshold native_steering stick_geometry virus_capacity body_visual camera arrow gameplay network`，各阶段Unity实际退出0。
- supersedes: E-026之后真实UGUI启动门及默认模块升级的实施状态；保留初期23例、混合模块Before和所有历史freeze，不将本次清单用于证明后续修改的源码。

### 20.1 官方门槛与窄范围修复

官方`SetTouchThresholdShow`将`Lerp(40,0,percent*.01)`直接存入Single阈值。`ProcessTouch`区分touch `+0x44`与mouse `+0x3c`并平方，`ProcessPress 0x2491d10/0x2491d18`的`fcmp/b.le`证明同目标启动为严格`>`；已有运行时字段样本给出mouseDragThreshold=4。安装的UGUI `PointerInputModule.cs:337`则以整数`pixelDragThreshold`作`>=`，touch及mouse均经virtual `ProcessDrag`。例如阈值40px时等值应拒绝，39.6px时39.8px应接受，不能用四舍五入后的整数代替。

新增`OfficialStandaloneInputModule.ProcessDrag`只对`VirtualStick`使用触摸float设置或固定4px鼠标门。`data.dragging`或相同touchID的raw入口已经接受时继续拖拽，避免回中心被二次门控；临时关闭`useDragThreshold`后交给base，`finally`恢复。其他UI继续用UGUI原门与派发。`ScreenUI`创建/升级模块，复制导航、inputOverride、forceModuleActive及enabled配置；混合模块修复重用Official、移除exact plain，disabled Official继承enabled plain配置，已enabled Official保持自身配置，自定义第三方模块保留。

`GameInput`本阶段没有修改，旧raw零向量`1e-6`及KeepLast合同保留。官方`last/current`目标切换另有独立启动分支；本测试的区外释放保持项目no-click兼容，不声明已复刻该分支。该修复也不提供真机触控或网络时延测量。

### 20.2 真实派发红绿与失败来源

测试通过`BaseInput.inputOverride → module.Process`驱动真实raycast、press、virtual-drag和release，再检查`VirtualStick/GameInput`，包含实际`EventSystem.Update`的模块自动选择。新增两个辅助组件及meta位于Runtime/Input、namespace `Ball.Runtime`，整体受`#if UNITY_EDITOR`保护；不生成Player中的测试组件。

| 阶段材料 | 实际观察 | 解释 |
| --- | --- | --- |
| 初期attempt1/2及相关日志 | GUID长度及Editor组件附加问题 | 测试基础设施错误，保留日志；修正GUID并将可附加helper移入Editor条件编译的Runtime文件，不计为生产差异 |
| `joystick-threshold-e035-before-attempt3.json` / 对应Unity日志 | 23例、200项、10失败，真实Unity退出1 | 9个有效派发/配置差异；另1个旧raw微向量release夹具要求过严，不冒充第10个生产缺陷 |
| `joystick-threshold-e035.json` / `unity-exit-e035.log` | 23例232项及完整聚合通过，Unity退出0 | 微向量fixture改验真实legacy KeepLast、保留向量及无click-stop；未改生产epsilon |
| `joystick-threshold-e035-configuration-before.json` / 对应日志 | 25例239项、恰好2失败，Unity退出1 | disabled Official + enabled plain、plain-first且二者enabled，真实EventSystem均仍选plain；脚本退出0只表示预期红例复现成功 |
| `joystick-threshold-e035-configuration.json` / `unity-exit-e035-configuration.log` | 25例239项全通过，Unity退出0 | 两种混合配置先实际选plain，再经ScreenUI配置后自动选唯一enabled Official；原23例继续覆盖 |

混合模块缺口来自已存在Official时提前返回；修复后执行同一真实选择流程，不以手动`ChangeEventSystem`选择目标模块代替。初期失败和修复后成功材料各自保存。

### 20.3 完整回归与两阶段冻结

`unity-verification-e035-configuration.log`完整通过：input180、joystick25例239项、native36538、geometry130、virus1685、cadence106、arrow876，以及body/camera/gameplay/network。相机公式96项和真实权威吐球自然吃回42650项/16组继续通过，逐组center/zoom误差0。四保护文件的before/after/current一致；本阶段没有新增Player构建或部署，也未重跑新的.NET、Business或独立性能基准。

原23例阶段`e035-source-manifest.json`固定101项source，SHA256=`FC3673A126C1F06418B952CA6B8C1EC85F5F95C2D4EF56FFC0E7ED50129989F9`；`e035-final.sha256`固定181项evidence，SHA256=`0C10D94D81797B8FF43351C3967988ECA9DB24E605CE0C152BEBDE3D20BC570B`。这些材料保持原样，只代表23例时点，不要求其source hash与后续混合修复相同。

`freeze-e035-configuration.ps1`已核验旧181项证据，再独立固定本次101项source/172项evidence及四保护文件，hash见本节Evidence。新清单不覆盖旧清单，也不将E-033/E-034/E-036的来源与结果改写为本次采集。冻结后独立复核提出私有序列化`m_SendPointerHoverToParent=false`的条件性兼容疑点；该25例239项阶段不宣称覆盖此选项，随后红绿及新冻结见20.4。

### 20.4 hover配置继承的红绿与最新冻结

`e035-configuration-hover-before`真实Unity退出1，25例246项恰好1失败`existing_plain_module_configuration_and_idempotence`。原plain模块将`m_SendPointerHoverToParent=false`，手列复制遗漏这个私有序列化选项；实际鼠标Process/raycast派发得到child enter=1、parent enter=1，违背父节点应为0的配置。该失败已固定，未改写为单纯反射字段差异。

生产`copyPrevious`分支改为`JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(previous), configured)`复制完整序列化选项，再显式赋`inputOverride/enabled`；已有enabled Official继续保留自身设置。最终`e035-configuration-hover`真实Unity退出0、25例247项、failures0。实际子节点enter/exit各1、父节点均0；both-enabled另外验证Official自身hover=true。input180/native36538/geometry130/virus1685/cadence106/arrow876及body/camera/gameplay/network全PASS，相机96项/feed42650项16组中心和zoom误差0，四保护文件before/after/current一致。

`freeze-e035-hover.ps1`已验证原configuration172项证据，再于`2026-10-21T00:28:57.9858776+08:00`独立固定101项source/323项evidence：`e035-hover-source-manifest.json` SHA256=`A8F4B54F431508109C76442BBF1F03AA9045E68DA6EF8F0F8DC3A61CBDC885C4`，`e035-hover-final.sha256` SHA256=`CBF5E75FF41F190DB04ADB6E2474AF3DFC3708DDDF4D4AC3D59FEBD8FC833E38`。原23例181项及混合模块172项证据、源码清单保持原样。此处闭合该已复现hover选项缺口，不外推所有未知模块配置。

### 20.5 复现与持续边界

首次使用以下新标签可复现本阶段真实Unity聚合；脚本复用既有冻结的authority相机输入，不覆盖任何已有日志：

```powershell
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e035-configuration.ps1' -Target Unity -Label e035-configuration-hover-rerun
```

`-Target Before`使用既定Before断言，不能在修复后源码上当作当前通过测试。P-001本阶段为`ScreenUI配置 → EventSystem自动选择 → BaseInput样本 → 官方严格门 → base派发 → 轮盘原始方向/释放合同`，由E-024/E-026/E-035及F-020关联。普通房live526、held节奏、活球ZoomScale和线上PRNG/权威时序仍未闭合；完整目标保持active。该阶段尚无新的commit/push记录，后续提交必须记录实际结果。

实际派发验证运行于Edit Mode，Play Mode延迟Destroy分支未单独执行。

### 20.6 已提交与推送的实际状态

E-035代码、测试及正式报告提交为`946f7c2325b78a5c1ee0f87c3016205c8b805fb9`。远端新增`7c10671765dda5918ea83bbd06784d02c7cb0ed4`修复静态缓存复用导致的孢子网格自循环，无冲突合入`8179effe6fe6fc41ac393116ce983a1b59b3180b`。合并后`.NET --official-feel-checks`实际退出0，push成功，独立`ls-remote`核实main为`8179eff`。日志`dotnet-official-postmerge-e035-hover.log` SHA256=`6C49B27B8BDAF0F1EE9D6FE9B93BFBCE251DE776773FE6D208AFE73D5FDB4755`。旧101source/323evidence仍表示合并前冻结，不将它们用于证明合并后Domain源码身份。原有AGENTS、Home metadata、package lock及ProjectVersion脏改动保留且未提交。

## 21. E-038与E-039：普通长按吐球调用链及当前采样

- observed_at: 2026-10-21，Asia/Shanghai；当前feed样本为`00:53:39.929–00:53:41.988`。
- source_type: recovered IL / complete native disassembly / memory / screenshot；linked_workitem: WI-002,WI-003,WI-005,WI-006。
- source_ref: [调用链专项](E:/ballofball/work/2026-10-20-feel-parity/e038-held-caller/2026-10-21_reverse-held-caller-report.md)、[当前采样审计](E:/ballofball/work/2026-10-20-feel-parity/e039-live-current/2026-10-21_reverse-current-capture-audit.md)。
- content_hash: E-038的36项`e038-held-caller.sha256`清单SHA256=`CD59DFD41196C94131716DEE5882608A69BE335554982BD6E15647B6BF90A4CB`；E-039审计报告SHA256=`5A8B00B27D7D3E16FD2E90C047F5C44F733AC7DF45D0FAD2995342B11A716638`；feed采样器SHA256=`C066213CAFDA10AFFD229AD6677BF96F88A1179B62596AABC35D1992D93067F4`。
- supersedes: 补充普通native重复循环的定位和当前EncryptFloat解码覆盖；不改变E-036历史活球身份，也未取得普通活球A/B实值。

### 21.1 两层节奏与可读取的native配置

F-021，`severity=n/a_re/category=reverse_algo/status=validated/confidence=high`，evidence_ids=[E-038]：普通`isLibFreeType=true`路径在按住时设置`lastSendSpiting=ThreadTime+.05`，随后严格超过`.12`才首次提交一次`ReqFreeType(1)`，native后台循环再按A/B两套期限重复。逻辑启动条件为严格`>.17`，不是墙钟已实测170ms，也不是每120ms连续产球。`maxFeedSpeedNum`来自UGC按钮配置，只影响非lib分支；`SendOffset`控制移动提交。

P-004（callflow）为`OnPress → FreeTypePress → AutoSpiting/FreeTypeSpiting → ReqFreeType/ReqFeedType → SceneMgr::FeedType → SyncMsgLoop`。13个完整native函数已与fresh runtime归档段逐字节核对。`NetUdpClient.UdpPtr`就是SceneMgr root；`+0x328/+0x340`的两个24字节libc++ string，经逐字节XOR `0x86`后十进制解析，保存当前A/B门控配置。当前毫秒在`+0x1c`，期限在`+0x308/+0x30c`。空root、坏字符串及解码未执行不能当成官方127ms默认值。526消息的`FeedInterval/Verify/Time/Force/SFeedInterval`与native字段已核对，当前字段优先于等待下一条消息。

### 21.2 用户回复后实际取得的样本

用户回复进入普通对局后，动态PID17968的100次只读feed采样全部`_SelfPlayer=null/UdpPtr=0x0`，随后camera也没有活球与皮肤配置输出。稍后截图显示首页“请前往下载球球大作战官方客户端”弹窗。已向用户核对ADB设备与客户端；截图不用于推断此前每个瞬间，也不据此认定客户端来源或具体失败原因。

F-022，`severity=n/a_re/category=reverse_algo/status=validated/confidence=high`，evidence_ids=[E-038,E-039]：EncryptFloat实例的封闭父泛型静态key、数组和index均可只读定位。当前100份原始值重算XOR/IEEE754全部一致，`SpitingDeltaTime≈.12`，`metadataStable=true`仅表示读前后index/数组引用一致。采样跨度2059ms，99个实际间隔20–22ms；均为顺序读取，非原子帧。普通native A/B及deadline读取分支本次未执行，不视为其运行时验收。

本批没有输入注入、游戏对象写入、gameplay getter/setter调用或持久hook。项目held80ms继续是用户已选政策，未由首页`.12`字段改写或标成官方实测周期。P-004的当前配置后半段、活球ZoomScale及吐球/自然吃回时的动态镜头仍需同一有效对局的证据，完整目标保持active。

## 22. E-037：原始命中对象变化时提前起拖

- observed_at: 2026-10-21，Asia/Shanghai；基线`8179effe6fe6fc41ac393116ce983a1b59b3180b`。
- source_type: recovered ARM64 / source / actual Unity execution；linked_workitem: WI-002,WI-005,WI-006；finding_ids: F-023；path_ids: P-001。
- source_ref: [目标变化专项](E:/ballofball/work/2026-10-20-feel-parity/e037-target-change/2026-10-21_reverse-drag-target-report.md)、`joystick-threshold-e037-before.json`、`joystick-threshold-e037-attempt5.json`及对应Unity日志。
- content_hash: `2026-10-21T01:08:00.0666919+08:00`冻结101项`e037-source-manifest.json`，SHA256=`D287171662D9FD82F699B91385B48C881A84ADBB01EDA3B1828518B1A24C864D`；803项`e037-final.sha256`，SHA256=`20B554B9738958B0D2B3B66C275130799EFF945FAEA83C287F5CCEA0A4CE47C1`。冻结前逐项复核旧E-035 hover323项，保留旧清单及全部失败材料。
- raw_excerpt: Before为31例322项、恰6失败、Unity退出1；最终为31例340项、0失败、完整聚合及Unity退出0。
- supersedes: E-035之后仅按同目标距离门决定第一次起拖的实施状态；不将此前阶段描述改写为当时已经覆盖目标变化。

### 22.1 官方分支与生产修复

F-023，`severity=n/a_re/category=reverse_algo/status=validated/confidence=high`，evidence_ids=[E-024,E-035,E-037]：官方`ProcessTouches`先保存`last=current`，再更新原始hit；`ProcessPress`在未起拖且`last(+0x38)!=current(+0x40)`时直接起拖，零delta也允许。5份原始ARM64窗口及25个opcode锚点已核对。初按仅初始化，不能把Began的新目标误当成变化；必须比较原始对象，多个子图形共享handler仍可能发生变化。未取得官方实际Collider布局，不能把项目屏幕中线称为官方边界。

`VirtualStick`在BeginPointer保存实际按下hit，在第一次接受前加入原始目标变化条件，release/reset清理；`OfficialStandaloneInputModule`复用`pointerPressRaycast`并要求同owner。非零位移继续base派发；新接受且delta为零时显式派发begin/drag并保留UGUI清理顺序、Cursor lock守卫与finally恢复。已接受拖动继续采样，其他UI继续base。原始零向量与方向锁存、held80ms均未为此改变。

P-001补充为`原始按下hit → 首次实际hit变化或严格float距离门 → 同owner接受 → 原轮盘采样 → 已采方向释放合同`。六个新增案例经真实`BaseInput.inputOverride → module.Process → RaycastAll`验证2px命中变化、零delta遮挡、共享handler子Image变化，各覆盖后续raw-first/module-first；初按先确认未起拖。

### 22.2 失败保留与测试坐标修正

| 标签 | 实际结果 | 解释 |
| --- | --- | --- |
| `e037-before` | 31例322项、恰6个`changed_*`失败，Unity退出1 | 真实生产分支缺失；原25例通过。包装脚本参数与局部变量大小写冲突随后修正，未覆盖已有红灯 |
| `e037` | 聚合先在旧input释放断言失败，Unity退出1 | 旧测试错误要求变hit门内Moved仍不起拖；改验真实起拖、保留已采方向及非click释放不stop |
| `e037-attempt2` | input194通过，摇杆31例337项、3个module-first向量失败 | 世界空间渲染夹具的camera与raw null-camera映射不同；共同平移root/camera到屏幕中心，加入6点投影同值守卫 |
| `e037-attempt3` | 摇杆31例340项通过，geometry第38项失败，Unity退出1 | 固定中心使用人工WorldSpace camera，精确中心前置条件需单独核对 |
| `e037-attempt4` | 固定中心前置守卫失败，Unity退出1 | 起点原本就是`(80,240)`；event-camera得到`(-80,-1.52587891E-05)`，null-camera得到精确`(-80,0)`。取整假说被数据否定 |
| `e037-attempt5` | input194、摇杆31例340项、geometry146及完整聚合通过，Unity退出0 | 几何组件回调按生产Overlay使用null camera；真实RaycastAll/CanBeginAt仍作前置验证，固定中心精确守卫和所有零方向/释放断言保留 |

人工camera只服务离屏渲染和命中验证。geometry为直接组件回调测试，真实module派发由31例专项承担；没有给生产增加epsilon或放宽精确零断言。最终native36538、virus1685、cadence106、arrow876及body/gameplay/network全部PASS，相机96项与真实吐球/自然吃回42650项16组通过，各组center/zoom误差0；Unity四保护文件在所有尝试before/after及最终current一致。

### 22.3 复现与持续边界

使用未使用的新标签运行，保留已落盘失败和成功输出：

```powershell
& 'E:\ballofball\work\2026-10-20-feel-parity\verify-e037.ps1' -Target Unity -Label e037-rerun
```

本批没有新增.NET/业务或独立性能重跑，没有构建Player或部署。初次按下raw-first、鼠标目标变化和默认轮盘路径外的`pointerPress!=pointerDrag`清理未分别实跑。官方dragStarted不直接取消点击，项目已接受拖动后不click的兼容合同仍存在；31例绿灯不证明完整NGUI点击/取消状态机1:1。普通活球held A/B、皮肤与动态镜头仍需有效局内采样，完整目标保持active。

## 23. E-040与E-041：独立点击资格、释放顺序与本次局内采样缺口

- observed_at: 2026-10-21，Asia/Shanghai；基线`d801db14daa78503d444c67539fcc3caaf76ec55`。
- source_type: recovered ARM64 / source / actual Unity execution / saved live capture；linked_workitem: WI-002,WI-003,WI-005,WI-006；finding_ids: F-024,F-025；path_ids: P-001,P-004。
- source_ref: [E040点击状态机专项](E:/ballofball/work/2026-10-20-feel-parity/e040-click-state/2026-10-21_reverse-official-click-report.md)、`joystick-threshold-e040-before.json`、`joystick-threshold-e040-order-before.json`、`joystick-threshold-e040-attempt3.json`及对应Unity日志；[E041已保存采样审计](E:/ballofball/work/2026-10-20-feel-parity/e041-live-match/2026-10-21_e041-live-sampling-report.md)。
- raw_excerpt: 初始Before62例890项、23失败、Unity退出1；attempt2为66例965项及完整聚合通过。独立review后的order-before71例1044项恰1失败，统一释放顺序后最终attempt3为71例1048项、0失败、input202及完整聚合通过、Unity退出0。
- supersedes: 更新第22节之后“一律禁止accepted drag点击”的实施状态；纠正旧`action-followup/findings.md`和E037专项对释放fallback字段与阈值的命名，历史证据及冻结保留。

### 23.1 官方独立资格与精确单精度累计

F-024，`severity=n/a_re/category=reverse_algo/status=validated/confidence=high`，evidence_ids=[E-024,E-037,E-040]：`dragStarted`与`clickNotification`是独立状态。ongoing逐样本`totalDelta += delta`，同目标零delta会早退，跨原始对象可零delta起拖。已起拖时仅`N==2 && Q>clickThreshold²`清资格，等于保留，回到起点不恢复已清资格；尚未起拖且命中pressed时，长按严格超过tooltipDelay才清资格，已起拖不走此长按门。

释放先通知`OnPress(false)`再检查点击，不能加入`!dragStarted`条件。第一层为`dragged==current`；否则fallback要求非Controller、N有效且`Q<dragThreshold²`，进入内层仍要求`pressed==current`。旧报告将fallback阈值称为clickThreshold以及混淆pressed/dragged的表述在此纠正。普通pressed==dragged且回调不改字段时，可简化为N有效且释放raw对象==按下raw对象；共享UGUI handler不代表原始对象相同。释放本身不累计release-only位移。静态核对为5个窗口hash、58条opcode、17个字段，两次离线复核均通过。

`VirtualStick`与`HoldButton`保存独立资格、原始对象及累计位移，module/raw双入口按每组件精确坐标去重，避免重复累加。浮点反例`80f → 40.000004f → 120f`的累计x为`40.000004f`，平方约`1600.0004f`；首尾相减为40f、平方1600f，40px边界的点击结果因此不同，该反例两种执行次序均进入真实派发回归。代码逐分量精确比较坐标，未使用`Vector2 ==`近似比较；持续微位移未作为单独已实跑案例。

P-001补充为`实际ongoing样本 → 精确delta累计/原始对象观察 → 独立dragStarted与点击资格 → Ended不累加终点 → 释放后按N与原始对象决定点击`。原始NGUI回调可改写字段，本轮简化合同只适用于项目普通轮盘/按钮路径。Canceled继续保留项目no-click政策，未称完整官方click/cancel已经1:1。

### 23.2 阶段验证、夹具修正与顺序审查

| 标签 | 实际结果 | 解释 |
| --- | --- | --- |
| `e040-before` | 62例890项、23失败、Unity退出1 | 低位移已起拖点击、等值边界、返回原对象、不同raw同handler、release-only位移及Hold目标变化长按等真实差异 |
| `e040` | 摇杆66例965项通过，完整聚合退出1 | 晚期`GameplayRegression` centered tap直接回调未填真实raycast，不能将局部绿灯称完整通过 |
| `e040-attempt2` | input202、摇杆66例965项及完整聚合通过，Unity退出0 | `GameplayRegression`补初始press/current命中及center tap同raw守卫；原有方向/停止断言保留 |
| 后续独立源码审查 | raw-first可点击释放先click、module先release | 两路最终方向相同但事件顺序不同，新增两路顺序及起拖后>1秒案例 |
| `e040-order-before` | 71例1044项恰1失败、Unity退出1 | 仅raw-first顺序例失败，日志只有centered sample→zero release；module-first及小拖/零delta目标变化起拖后>1秒案例通过 |
| `e040-attempt3` | 71例1048项、0失败、input202及完整聚合通过，Unity退出0 | `ReleasePointer`统一先ReleaseTouch/收视觉，再按锁存资格OnClick；两路均验证原方向release→centered sample→zero release |

`NormalGameplaySmoke`两文件的按钮夹具也由空raycast改为真实Overlay屏幕位置、`RaycastAll`及handler所有权检查。此处只修直接回调夹具以满足生产原始对象合同。所有既有失败材料保留。

最终Unity `2022.3.62f3c1`实际退出0，native36538、geometry146、virus1685、cadence106、arrow876及body/camera/gameplay/network全部通过；相机96项ordinary/legacy3D最大误差0，真实吐球/自然吃回42650项、16组最大center/zoom误差0。五轮Unity before/after四保护文件共40条与current独立比较均一致，生产与夹具源码已独立审查。复现使用`verify-e040.ps1 -Target Unity -Label e040-rerun`新标签；脚本拒绝覆盖输出。截至本节整合尚未创建本批commit/push或新freeze，未新增.NET/业务或独立性能运行、Player构建与部署。

### 23.3 用户回复后的实际采样与边界

F-025，`severity=n/a_re/category=other/status=validated/confidence=high`，evidence_ids=[E-041]：用户回复“已进入官方普通对局”后，在已连接设备/PID17968保存100份样本，实际时间`01:15:38.175..01:15:40.233 +08:00`、跨度2058ms、99个20..21ms间隔；全部`SelfPlayer=null/UdpPtr=0`，native A/B、deadline、活球皮肤和镜头分支未执行。最后快照约13.658秒后的独立截图显示首页下载官方客户端弹窗，不能倒推整段期间的逐帧画面或判断用户没有入局。

100份`SpitingDeltaTime`保存值XOR/IEEE754离线重算为`0.11999999731779099`，只证明托管启动门的保存字段内部一致，不是native重复吐球间隔。E041首审计受PowerShell日期自动转换影响，时间统计已由`offline-audit-02.json`明确取代，首轮保留；校正结果另由Node.js独立确认。采样原始JSON SHA256=`2FCF734F9AFFD1533A92CD87536B590A9457ADA3E21DF2001AA24EDE67E331DB`，校正审计SHA256=`26E68665BA10E539FED1248BFF4D0ECF10B2E065CB29EB81D38CC778E8CE13C0`。P-004的普通native重复节奏仍缺有效活球运行时样本，held80ms政策继续保留；活球ZoomScale、动态镜头与真机手感继续待证，完整目标active。

## 24. E-042：全局视野倍率的两层插值与生命周期

- observed_at: 2026-10-21，Asia/Shanghai；基线`7cbae1820fe38a160078b049bf7e2991c3831882`。
- source_type: recovered managed IL / source / actual Unity execution / independent device screenshot；linked_workitem: WI-003,WI-005,WI-006；finding_id: F-026；path_id: P-002。
- source_ref: [E042专项报告](E:/ballofball/work/2026-10-20-feel-parity/e042-viewscale/2026-10-21_reverse-viewscale-report.md)、`camera-e042-before/camera-viewscale-frames.json`、`camera-e042-owner-before/camera-viewscale-frames.json`、`camera-e042-attempt2/camera-viewscale-frames.json`及对应真实Unity日志；[独立代码审查](E:/ballofball/work/2026-10-20-feel-parity/e042-viewscale/final-code-review.md)。

F-026，`severity=n/a_re/category=reverse_algo/status=validated/confidence=high`，evidence_ids=[E-042]：`GameCoreCenter.GetPlayerView`在`IL_059e..05b3`执行`curviewscale=Lerp(curviewscale,viewscale,BOBGameData.deltatime)`，再将该值乘入基础视野，之后才执行普通非线性和相机`delta*5`插值。此前项目直接使用网络目标，缺少内层状态。fresh Mono.Cecil重读固定SHA/MVID程序集，54项检查通过，13方法完整IL、8份历史确定性导出一致，遍历38,224类型/256,398方法确认16处三字段写点、0字段取址。

### 24.1 实施与适配边界

`WorldRenderer`新增初值1的独立`currentViewScale`，只在有活球取景时以完整非负帧delta推进；half extent已含官方默认`.5`，不再重复乘该因子。内层倍率进入非线性前，外层严格`.01`门及`delta*5`不变。无球时保留倍率，重新同步baseline或切换owner不直接重置。独立保存产生倍率生命周期记录的owner/version，只有同已记录owner的明确SpawnVersion变化才把current重置1，避免先切到空owner、随后出现活球时误用旧owner版本。

项目网络ViewCoe继续作为只读权威目标；官方普通Relife会同时重置target/current为1，本项目仅重置呈现current，后续仍追随权威target，这是协议适配。3D仍用历史raw target输出，私有倍率随有球帧推进、切回2D承接，未宣称官方3D完整等价。官方特殊观战入口current=.6未自动套到普通owner切换。新局既有流程创建新renderer；同会话baseline不是新局。

### 24.2 真实验证与失败记录

| 标签 | 真实结果 | 说明 |
| --- | --- | --- |
| `e042-before` | 262项、84失败，最大误差4.5287733，Unity退出1 | 变化系数缺失内层插值的红灯 |
| `e042` | 266项、0失败，最大误差`1.5258789e-5`，完整Unity退出0 | 初始实施；尚未覆盖owner切换后延迟出现 |
| `e042-owner-before` | 269项、恰1失败，最大误差0.5673943，Unity退出1 | 独立审查补`owner_delayed_live`，证实旧owner版本被误作新owner重生 |
| `e042-attempt2` | 269项、0失败，最大误差`1.5258789e-5`，完整Unity退出0 | 绑定owner/version后通过；结果在`1e-4`容差内，不写成严格零 |

逐帧覆盖内层1→2→.5→1→1.5、负/零/高帧率/长delta、初始非1、同会话baseline、无球与同生命恢复、明确重生、直接和延迟owner切换、3D旧输出与切回。双owner夹具经canonical hash重新计算后由真实`ReplicatedScene.Apply`接收；重生版本与空球阶段是renderer读取模型的直接变更，未声称服务器重生网络链已新增验证。

最终旧相机96项ordinary/legacy3D误差0，真实吐球、自然吃回42650项/16组中心与zoom误差0，input202、摇杆71例1048项、native36538、geometry146、virus1685、cadence106、arrow876及完整聚合通过。四轮四保护文件before/after/current一致；独立代码审查通过。复现使用`verify-e042.ps1 -Target Unity -Label e042-rerun`新标签，脚本拒绝覆盖已有目录与结果。

### 24.3 仍待实测的内容

本次ADB只核对连接及前台包，并独立截图；画面仍为首页下载官方客户端弹窗，没有重复进行相同空root采样。截图不判断用户此前是否入局，也不提供活球或native参数。尚无普通吐球、吃回会改变全局倍率的静态证据，因此不以F-026解释普通画面抖动。恒定1路径退化为此前已验公式；普通live held A/B、皮肤ZoomScale、动态真机对照继续未知，用户held80ms保持。多条消息在一次render前质量先变再恢复、可能丢失可见半径重启的候选只作待证，未据公式推导改写生产。没有新.NET/业务/性能运行、Player构建、部署或发布指针修改，完整目标仍active。

## 25. E-043与E-044：逐消息质量变化与本次设备状态

- observed_at: 2026-10-21，Asia/Shanghai；基线`12be794b6aef5d41a16587e6de063e27ed5965bc`。
- source_type: saved managed IL / source / actual Unity execution / read-only device sampling；linked_workitem: WI-003,WI-005,WI-006；finding_id: F-027；path_id: P-002。
- source_ref: [E043专项](E:/ballofball/work/2026-10-20-feel-parity/e043-score-events/2026-10-21_reverse-score-events-report.md)、[独立审查](E:/ballofball/work/2026-10-20-feel-parity/e043-score-events/final-code-review.md)、`body-commits-e043-before.json`、`body-commits-e043-guard-before.json`、`body-commits-e043-attempt2.json`及对应Unity日志；[E044采样审计](E:/ballofball/work/2026-10-20-feel-parity/e044-live-match/2026-10-21_reverse-live-match-report.md)。
- supersedes: 第24.3节的多消息质量变化候选，在本节限定的普通远端呈现范围内完成实际红绿验证；既有冻结和失败输出保留。

### 25.1 官方接收与每帧插值的顺序

F-027，`severity=n/a_re/category=reverse_algo/status=validated/confidence=high`，evidence_ids=[E-043]：官方`SetScore`相同分数直接返回，不同分数进入`PreSetRadius → SetRadius(force=true)`；动画仍受`IsRadiusAnima`与严格`abs(current-target)>ScaleSize`控制。满足条件时`ASetRadius`保存当前显示值、目标、系数和`RunTime+1.7`期限，本方法不插值；`ASettingRadius`才在渲染帧插值，已过期则只停止，不补最终snap。阈值内变化立即吸附，因此中间消息不能只压成最终质量或修订号。

保存`DrawCircle.il.txt`的五方法共447条指令，与E033独立方法IL逐行一致；token为`06000D78/79/7B/73/76`。`SetScore:0000..0007`为同分短路；`SetRadius:0038..0051`启动、`0067..008e`立即吸附；`ASetRadius:00bd..00c8`设期限；`ASettingRadius:000b..001f`过期停止、`0020..003e`计算进度、`005e..0084`更新缩放。普通非自定义缩放分支是本次对照范围，未套用SnayTLife或ZoomScale覆盖。

项目原先只在render比较最终质量：1000→4000已动画到`.2s`后，`.4s`连续接收4014、4000，原render得到半径`8.5233612`，官方逐接收模型为`7.1920881`；连续同分4000、4000则应继续原期限。1000→1004→4000在一次render前还必须保留1004引起的立即吸附。

### 25.2 实施与实际验证

`BodyVisualState.ReceiveAt`仅更新质量目标、阈值吸附、捕获系数及绝对期限，`AdvanceAt`每render只插值一次。`NetworkPresentation.TryCommittedBodySample`纯读最新已提交远端样本，不设置`presented`或移动播放时间；应用在每次前台`Capture`之后立即调用renderer接收，以`Time.time`作为动画时钟。接收状态按presentation实例和正epoch隔离，life/AOI/spawn变化重建；render不能再次清掉同epoch已接收的状态。自身预测、缓冲呈现和3D继续使用原render流程。

| 标签 | 实际结果 | 说明 |
| --- | --- | --- |
| `e043-before` | 28项、4失败，最大误差2.1918087，Unity退出1 | 多次消息回原分数、相同量化半径及中间snap差异 |
| `e043` | 28项、0失败，最大误差`4.7683716e-7`，完整Unity退出0 | 首轮接收与插值分离 |
| `e043-guard-before` | 55项、恰1失败，最大误差6.4174333，Unity退出1 | 默认接收epoch0误抑制controlled新baseline的Epoch0 fallback重置 |
| `e043-attempt2` | 55项、0失败，最大误差`9.5367432e-7`，完整Unity退出0 | 仅正epoch可抑制reset；最终在`3e-5`容差内通过 |

新增合同覆盖重复分数、一次draw前多次commit、量化目标相同、阈值内中间snap、life/AOI/spawn、接收后漏render跨期限、首次批量消息播放时间、新实例复用数字epoch、同实例Reset、接收后修改设置及controlled fallback。真实`ReplicatedScene.Apply`对canonical SHA验证后进入Capture/renderer；官方参考模型将SetScore与Draw分开，不使用生产`BodyVisualState`求期望。

最终原有input202、摇杆71例1048项、native36538、geometry146、virus1685、cadence106、arrow876及body/gameplay/network通过。旧相机96项ordinary/legacy3D最大误差0；倍率269项最大误差`1.5258789e-5`；真实吐球自然吃回42650项/16组center和zoom误差0。四轮四保护文件before/after/current一致。复现用`verify-e043.ps1 -Target Unity -Label e043-rerun`新标签，不覆盖历史输出。

本修复保证前台普通2D latest远端已提交消息的接收顺序。后台通知原本合并、单个消息内部eat后的临时分数、owned预测内的质量事件没有由本次修复恢复；不据55项绿灯声明所有手感已1:1。P-002补充为`verified commit → latest remote score纯读 → ReceiveAt按消息更新 → Render一次AdvanceAt`。没有新.NET/业务/性能运行、Player构建或部署，held80ms保持。

### 25.3 用户新入局通知后的E044样本

在设备`a402ea77`、PID17968保存100份新样本，时间为`01:57:28.910..01:57:30.971 +08:00`，跨度2061ms，99个间隔20..22ms；全部SelfPlayer空、UdpPtr零、native feed/A/B不可用，采样器和Frida错误均0。约11.767秒后的独立截图仍为首页下载官方客户端弹窗；不是同刻画面，不用于否认用户此前入局。已向用户核对是否同一台小米22081212C及同一独立客户端，仍待回复，不再重复空采样。

100份`.1199999973`仅证明已保存EncryptFloat的XOR/IEEE754自洽，不是普通长按重复间隔。原始JSON SHA256=`8085358D1FCD83F35BD660EAF87E7BC4DEB0D81501BAA28336A8EDF482F652AB`，独立审计SHA256=`4197AD6A5F4117AC51FCAB37DC97ABFA33479F58D6F1025A2F7AE9E0CCE4579E`。普通live held、活球皮肤配置和动态真机对照继续未知，完整目标active。

### 25.4 普通远端球在状态间隔中的推进

静态官方托管路径每个渲染帧推进 `NetPosition += NetVelocity * deltaTime`，没有在普通移动分支把累计无状态时间封顶在60ms；新权威位置到达时更新网络目标并保留当前显示位置，再按误差档位追随。本项目普通二维远端 latest-motion 已去掉此前60ms停走限额，保留同一误差追随递推。普通测试夹具逐帧推进，在超过200ms无新状态后验证位置仍连续移动，并验证新权威状态到达后显示位置不跳变、下一帧继续平滑追随。`--official-latest-presentation` 通过。

这是托管源码/反编译路径的算法对齐和本地夹具结果，不是官方客户端在真实100–200ms RTT下的实测，也不是部署后端的网络体验验证。稳定RTT本身通常会增加输入和状态的往返时延，不必然改变状态包到达间隔；到包成簇、丢包或抖动才会造成状态间隔拉长。后端 FIFO 发送积压与房间tick耗时仍需结合运行时 UDP 队列字节/繁忙时长、tick速率、状态提交间隔和客户端到包间隔采样判断。
