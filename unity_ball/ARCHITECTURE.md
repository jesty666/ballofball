# 架构与迁移分析

## 已检查的原工程

`../demo_godot/godot_ball/scripts/gameplay/gameplay_controller.gd` 同时管理输入、设置面板、HUD、资源加载、模拟调度和绘制；约 85 KB。这使触控、规则、画面和页面生命周期修改互相影响。

`scripts/app/app.gd` 有启动和主页路由，但主页设置会进入对局；`set_mode_id()` 只保存名称，没有落实模式规则。现有模拟模块约 60 KB，具备网格、原生可选内核和丰富回归检查，说明性能问题不能只凭代码大小判断。配置启用了 40 人与 2850 食物，值得保留作为压力目标。

`../demo_godot/cs_dump/battle_interfaces.cs` 明确标注只提取声明，`dump.cs` 也有大量空方法体。它们能确认模块和字段，但不足以证明执行逻辑。当前已使用动态符号、runtime GOT 和 Capstone 分析 ARM64 `libqcore`，证据见 `QCORE_CALL_CHAIN.md`；Godot 旧 Q20 与当前 double 版本需要分别验证。

## 当前实现边界

The Unity implementation is intentionally split into two assemblies:

```text
BallApplication (route + clock)
  -> ScreenUI / GameInput / WorldRenderer
  -> MatchSimulation (fixed-step state)
      -> IngestionRules / SpatialGrid (pure domain)
```

Settings is a presentation feature. `SettingsPanel` owns graphics and control
categories, while `ControlLayoutEditor` is a temporary full-screen editor with
draft state and explicit Save/Cancel. `ControlSettings` and
`AppearanceSettings` are the only persistence boundary. Godot control and
close icons use the cached `Art()` path. Settings paper and ink textures are
generated once by `SettingsPanel` and shared with the layout editor.

The qcore evidence is kept separate from gameplay code. `QCORE_CALL_CHAIN.md`
records symbol addresses, decoded constants and confidence. A native finding
is promoted into C# only after a deterministic regression covers its boundary;
unknown cell traversal and special wheel variants stay behind the existing
local policy until their current-version evidence is sufficient.

## 联机架构与官方协议证据

官方 `libscene.so`/`libqcore.so` 的场景边界已单独整理在
`../work/network_protocol_case/report/2026-10-12-scene-dispatch-review.md`。
证据显示，场景连接先完成入场和会话代数协商，随后收到带
`room_id`、`room_generation`、`session_generation`、`subscription_generation`、
`baseline_id` 与 `server_tick` 的基线；正常运行只发送增量，动态视野对象通过
订阅代数进出集合。增量不连续、哈希不匹配或切后台恢复时，客户端停止应用后续
增量，发起 resync，服务端重新下发基线。观战使用独立的 watch 订阅和目标槽位，
不会复用玩家输入通道。官方导出符号能确认这些状态机和字段语义，但没有证据表明
自建服务器可以直接兼容官方线上 wire 格式。

本工程采用两层服务：Node.js 控制面负责账号、好友、在线状态、房间、匹配、票据和
权限；C# 房间进程负责固定 40 ms 权威模拟、空间 AOI、输入序列检查、状态哈希、
增量/基线和观战目标。Unity `RoomConnection` 只做传输、队列、ACK/重试、基线分片校验、
重连和短时显示预测，`ReplicatedScene` 是唯一提交场景状态的入口。客户端预测不能改变
权威质量、吞噬、分身、吐球或合球结果。

控制面当前提供登录注册、在线列表、自由/团战房间（团战最多 10 队、每队 5 个席位）、
匹配、房间票据和好友关系接口。好友列表合并大厅 presence，可从好友详情加入等待房间，
或通过 watch 票据进入正在进行的房间；进入对局后继续复用动态 AOI 和重连基线流程。

组队邀请也由控制面负责：`room_invites` 持久化邀请的房间代数、目标队伍、状态和两分钟过期时间。
只有等待中的团战成员可以邀请已建立好友关系的账号；服务端在接受邀请时再次校验房间状态、席位和
账号是否已占用其他房间，然后才把账号加入目标队伍。邀请状态使用条件更新，重复接受或过期邀请不会
重复占用席位。Unity 大厅提供收到的邀请列表，房间页可按当前队伍打开好友列表并发送邀请，接受后
直接回到对应房间等待页。

Settings smoke coverage runs against the real runtime UI rather than only
constructing prefabs. It switches both categories, enters the full-screen
layout editor, checks Cancel, saves a changed wheel size, reopens it, and
closes the overlay. The smoke runner writes screenshots under
`Builds/Windows/Smoke`. The runner renders its UI to a temporary RenderTexture
so hidden windows produce inspectable captures. Both 1280x720 and 1600x720
settings runs passed; logs are `settings_verified_runtime.log` and
`settings_wide_runtime.log`. These verify UI and persistence, not Android
touchscreen behavior. The newer capture path copies the enabled world camera
and puts the canvas inside its clipping range, so gameplay captures now include
the world. `lifecycle_buttons_runtime.log` verifies the home and mode button
callbacks, pause/resume, all three 900-second simulations, terminal clock
freeze, result/home callbacks and camera disposal at 1600x720. It accelerates
simulation and cannot establish sustained mobile frame rate.

## 依赖方向

```text
BallApplication → MatchSimulation (Ball.Domain)
                → ScreenUI / GameInput / WorldRenderer (Ball.Runtime)
ProjectTools    → Domain / Runtime (仅 Editor)
```

`Ball.Domain.asmdef` 设置 `noEngineReferences`：规则不引用 UnityEngine、场景、UI 或网络。`MatchConfig` 是一次对局的不可变配置；`PlayerCommand` 是输入边界；`MatchResult` 是结束后不可变结果。`MatchSimulation` 保存对局所有实体、计时和规则，通过固定步骤推进。后续服务器可运行同一核心，不需要把 UI 移到服务器。

`BallApplication` 管路由、模拟时钟与创建/释放对局。`ScreenUI` 管页面显示及信号，`GameInput` 将桌面/触控转成命令，`WorldRenderer` 读取状态并插值绘制。当前同线程只读模拟视图；将来多线程必须使用双缓冲快照，不能让渲染读正在写入的数组。

团战使用每局解析后的队伍 roster。`TeamRules` 提供本地三队轮转默认值，`MatchConfig` 接收官方 `AddPlayer(..., teamid, ...)` 的外部 ID，并在入口压缩成稳定的本地队伍槽位。碰撞、队伍质量、结果排名和 HUD 都读取同一份解析结果，不在 UI 中自行推断。`MatchSimulation` 同步维护三队质量和质心缓存，AI 使用复用的质心做轻量队伍聚拢策略，不创建临时队伍集合。`MatchResult.TeamScore` 单独保存本队总质量，避免结算页把个人分数当作队伍分数。`Runtime/Presentation/TeamPresentation` 统一队名和颜色，世界渲染、排行榜与结算页不再各自维护一套视觉映射。

`Domain/MatchClock` 已从应用壳中独立出来，固定步长只由 `MatchConfig.Step` 定义，并覆盖了最大追帧积累和插值比例。`IMatchReadModel` 是渲染层的零拷贝只读契约；`MatchSimulation` 通过显式适配实现它，因此回放或网络快照可以替换渲染输入而不引入 Unity 依赖。

## 生命周期

启动 → 主页 → 模式选择 → 对局 Playing ↔ Paused → Finished → 结算 → 主页。

只有固定模拟步骤消耗时间。对局结束后不再推进；结算保留独立结果，释放相机、世界网格和输入状态。退出本局标为 Abandoned。切后台自动暂停，恢复时由玩家继续。

对局设置建立在暂停之上；设置存在时不可恢复模拟。返回键按布局编辑器、设置、暂停的顺序关闭临时状态。布局取消丢弃草稿。输入清空同步重置轮盘及操作按钮的触点，避免新触摸被旧触点占用。UI 拥有弹层顺序，BallApplication 拥有对局暂停状态。

## 性能策略

- 25 Hz 规则 + 60 FPS 插值，输入每模拟步骤消费一次，分裂命令不会随补帧重复。
- 固定容量数组存储最多 64×16 球体；槽位复用，避免实体频繁创建销毁。
- 食物与球体使用侵入式空间格子查询，格子节点使用整数索引，不创建临时列表。
- AI 每 5 个步骤更新一次；食物查询局部区域。AI 威胁扫描当前仍遍历球体，极端分裂压力下应测量再优化。
- 食物批次按版本号更新；可见球体共享网格；UI 文本每 0.2 秒更新。
- 网格重建、全地图食物批次上传和相机视野扩大仍需在中低端手机测量。下一步可按空间块维护静态食物批次，降低 CPU 与 GPU 上传。

## 迁移范围

新工程已建立单机流程和独立规则边界。当前使用浮点模拟，不具备所有原生算术和随机数精度。吐球有独立弹道速度和衰减；移动采用双半步积分、外接范围目标和速度分离。普通绿刺支持移动、喂球、延后分裂和玩家炸刺，并有分身容量与质量回归。团战已具备三队归属、同队免伤、队伍质量排行榜和胜负结果；队伍协作 AI、队友复活策略、正式团战 UI 主题仍需继续迁移验证。特殊刺、逐 cell 时序、皮肤动画和原版操作手感仍需继续迁移验证。

不把已有 dump 当作源码复制。后续按“规则证据 → C# 核心实现 → 边界测试 → 手机压力验证”逐项推进。
# Scene Snapshot and Team Match Boundary

The managed scene bridge exposes `AddPlayer(id, ballnum, teamid, x, y, score)` and `AddBall(userid, x, y, score)`. Unity keeps those fields in `Domain/SceneRoster` and converts the snapshot into `MatchConfig` before constructing `MatchSimulation`.

`MatchConfig` normalizes external team IDs into two or three local team slots. The local mode selector defaults to three balanced teams; an explicit scene snapshot may describe a two-team training or room setup. `MatchSimulation` then creates the initial fragments from the snapshot, preserving player order, owner identity, score, and position without creating one Unity GameObject per ball. When no snapshot is supplied, the existing deterministic local spawn policy remains active.

The external `teamid` is kept separately from the compact local slot used by
ranking and colors. For qcore-compatible collision rules, only a matching
non-zero external ID is a friendly team; `teamid == 0` remains the ordinary
no-team path. A matching teammate can be consumed while that target player has
more than one ball; the final ball is protected, using the authoritative
`ballnum` when the scene adapter supplied it.

`BallApplication.StartSceneMatch` is the Runtime handoff for a future network or official-scene adapter. It builds the same immutable configuration and uses the same renderer, HUD, pause, respawn, and result lifecycle as the local mode selector.

The native scene library also exports add/remove/move/feed/score messages. `Domain/SceneDelta` is the transport-neutral boundary for those incremental updates; adapters can decode `MsgBall`, `BallMove`, `BallEat`, `BallScore`, and `MsgFeed` into deltas without mutating simulation arrays directly. `MatchSimulation.ApplySceneDelta` applies authoritative body add/move/remove/score updates between fixed steps; feed/wheel/player creation remains an explicit unsupported policy until its ownership and ordering rules are decoded.

The following rules are verified locally: same-team fragments cannot consume one another, opposing teams use the normal ingestion predicate, team mass and weighted centers are recomputed from active fragments, the team ranking/result uses aggregate team mass, and the UI reads the same team projection. The three-team roster and AI regrouping policy are local game-mode policy; the supplied native evidence does not prove those values are fixed by the original client.
