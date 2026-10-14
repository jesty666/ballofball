# 验证记录 · 2026-10-10

## 最新显示状态与流程检查

`visual_windows.log`、`visual_android.log`：最新核心重放及显示半径的连续性、收敛、槽位复用回归通过。`visual_flow.log`：当前版本 `BALL_SMOKE PASSED`，三种模式推进完整 900 秒、暂停/恢复、结算和主页释放检查均完成。本次隐藏窗口运行只证明生命周期，不作为页面画面验证证据。新版 APK 已安装；手机 16 分身持续吐球短测约 60 FPS，日志 `device_visual_stress.log`。普通缩放响应已迁移，特殊皮肤和吞入动画仍未全部还原。

## 已通过

使用本机 Unity `2022.3.62f3c1` 在独立目录 `E:/ballofball/verification_mobile` 完成源文件编译和 Windows Development Player 构建。主工程保持可供编辑器打开。

`verified_build.log`：自由/团战/练习每模式 22,500 步，两个相同种子实例逐步对比，质量、激活标记、X 坐标一致，位置边界及 NaN 检查通过。三种模式在 900 秒产生结果，结束后不再推进；暂停/恢复和提前结束标记通过。

桌面模拟平均耗时：自由 0.194 ms，团战 0.206 ms，练习 0.101 ms。此结果不包含手机 GPU、触摸设备、温升和实际 APK 运行，不能用来保证手机 60 FPS。

`runtime_verify.log`：`BALL_SMOKE PASSED`。以 1560×720 可见窗口运行主页、模式选择、三种对局/暂停/结算并返回主页。每次返回主页后检查 Match 为空、对局相机已销毁。全部步骤没有错误/异常日志。

截图在 `Builds/Windows/Smoke`。已人工查看 `game-Free.png` 和 `modes.png`：画面非空白、中文显示、按钮/文字无重叠、摇杆与动作按钮两侧布局正常。隐藏窗口截图为空白，因此弃用隐藏窗口结果，以可见窗口输出作为画面证据。

## 仍待验证

Android/iOS 真机安装、刘海与手势区域安全区、多点触控实际设备操作、发热后帧时间、极端 16 分身人数压力、精确孢子弹射/绿刺行为。当前测试没有证明原版位级一致性，也没有证明所有手机尺寸都符合布局要求。

## Android 构建准备与补充压力检查

已安装匹配的 Android Build Support，并下载独立 JDK 11、NDK r23b、API 35 和 Build Tools 34。APK 构建过程日志位于验证副本 `android_build.log`。

补充测试构造 40 人、每人 16 分身，确认真实活动数量达到 640，运行 1,500 步。桌面测量 P50=0.371 ms、P95=0.992 ms、P99=1.047 ms、最大 1.228 ms；此项仅证明核心模拟压力场景，未覆盖手机渲染和温升。

长程回放已补充 Y 坐标一致性以及质量 NaN/Infinity 检查。三种模式再次通过。

Android ARM64/IL2CPP Development APK 构建成功，日志 `android_build.log` 中有 `BALL_ANDROID_BUILD PASSED`；安装包 `Builds/Android/CellGarden.apk` 为 20,586,204 字节。`apksigner verify --verbose` 验证 APK v2 签名通过。此证据证明构建与签名成功，不证明真机安装和帧率。

## Godot 美术复用

已复用 Godot 天空、开始按钮、球体、绿刺、摇杆和正式操作图标，以及食物渐变。资源映射在 `Assets/Ball/Runtime/Resources/Art/ASSET_MAP.md`。最终桌面编译及核心回归通过，实际查看主页和自由模式画面，中文、背景、透明贴图和操作按钮正常。最后的画面冒烟运行在团战阶段终止，日志无最终 PASSED，因此不宣称此次所有页面生命周期已重新通过。原有通过记录仍对应此前版本。

包含新素材和按钮底衬的 APK 已重新构建成功，日志 `art_android.log` 中有 `BALL_ANDROID_BUILD PASSED`，同步至 `Builds/Android/CellGarden.apk` 并验证签名。此前 APK 大小记录对应旧包。
# Architecture And Cache Follow-Up (2026-10-10)

Settings UI follow-up: RuntimeSmoke -ballSettingsSmoke exercises category
switching, full-screen editor opening, Cancel persistence isolation, Save,
reopen, overlay close and original preference restoration. The 1280x720 and
1600x720 runtime logs both report BALL_SETTINGS_SMOKE PASSED. Captures under
Builds/Windows/Smoke were visually inspected; settings background/selected
state now use runtime Sprite borders for nine-slice scaling, option labels
were shifted away from navigation, and the close icon has dark contrast.
Builds/settings_final_android.log confirms Android build and all regressions
passed. Touchscreen validation remains outstanding while the device is locked.

Godot inspection: gameplay_controller.gd has 1656 lines and simulation.gd has
1399 lines. The application shell is separate, but home settings still enter
gameplay to reach the settings UI. Its tick combines movement, wheel handling,
food ingestion, player ingestion, compaction, replenishment and respawn.
Q20 fixtures belong to libscene-era behavior and cannot establish equivalence
to the current double libqcore without version-specific evidence.

Unity Step now names movement, interaction, world replenishment and respawn
stages. Interaction order is explicitly marked provisional. This extraction
preserves the current local order, rather than claiming native scheduling.
Respawn deadlines now start on first detected death; a regression checks the
full three seconds and subsequent death. Ranking storage supports the domain's
64-player capacity. Static bean mesh invalidation now uses StaticFoodVersion,
separate from spore birth/absorption; camera and appearance changes retain
their existing cache invalidation paths.

Builds/stages_respawn_verify.log passed domain and gameplay checks before the
static cache change. Builds/static_food_cache.log is the Android build and
verification record for the combined changes.

## 水墨设置与复活镜头 (2026-10-10)

设置与全屏布局编辑器使用一次性生成的宣纸、墨迹纹理及朱红选中标记；操作图标继续复用已有资源。
死亡 HUD 显示三秒复活倒计时，存活后自动隐藏。默认镜头直接切到复活点；设置可持久化选择 0.35 秒平滑过渡。
使用 SpawnVersions 区分复活与分身槽位复用。镜头过渡预缓存沿途彩豆，彩豆多边形方向预计算，孢子按更新后的相机视野裁剪。

`Builds/ink_final_windows.log`：三种完整对局、640 球压力、玩法回归通过。
有 2850 彩豆的复活镜头回归显示直接切换和平滑过渡均只重建一次静态食物网格。
`Builds/ink_settings_final.log` 的设置操作冒烟与 `Builds/ink_respawn_runtime.log` 的死亡/复活冒烟均 PASSED。
实际查看 `Builds/Windows/Smoke` 的设置、编辑器、死亡倒计时及复活截图，内容可见且未相互遮挡。
上述网格次数证明重复上传减少，不代表已测得手机 GPU 帧时间或消除全部掉帧；设备锁屏时无法完成触控和真机帧率验证。
`Builds/ink_final_android.log` 显示 `BALL_ANDROID_BUILD PASSED`，最终 APK 已通过 adb 覆盖安装至设备 `5c7c338b`，返回 `Success`。

## 单机页面流程补充验证 (2026-10-10)

`Builds/lifecycle_buttons_build.log` 完成 Windows 开发构建与核心回归。
`Builds/lifecycle_buttons_runtime.log` 返回 `BALL_SMOKE PASSED`：等待启动自动进入主页，通过真实 Button.onClick 打开模式页并逐一选择自由、团战、练习模式；三局配置均为 900 秒。
暂停期间 tick 不变，继续按钮恢复 Playing；模拟快进至自然结束后 Remaining=0，Finished 状态不再消费命令，结果未标记 Abandoned。结算返回按钮进入主页且释放对局相机。
此前 `Builds/lifecycle_final_runtime.log` 同样通过直接路由版本。1600x720 的自由对局和团战结算截图已实际查看，世界、中文、计时和返回按钮正常。
快进 22500 步证明模拟与页面生命周期，并非手机连续运行 15 分钟的温升或帧率测试。按钮测试通过 onClick，不代表设备上的触控命中测试。

## 普通分身弹道与动作速度门槛

根据运行时 ARM64 Break/Feed 路径，普通分身初速度改为 `(child.Radius+7)*5`，移除无证据的 0.85 折扣。当前速度为零时历史方向不能单独启用分身/吐球。
`Builds/native_split_android.log` 全部规则回归及 Android 构建通过；新增停止但有历史速度的动作检查，以及 100/1000/10000 质量分身弹道和质量守恒检查。
APK 已覆盖安装设备 `5c7c338b`，adb 返回 Success。本轮未完成手机手感对比，不能据此宣称与官方全量一致。具体指令地址与剩余差异见 QCORE_CALL_CHAIN.md。

## 低速方向记忆

官方 Move 仅在速度小于 0.001 且转向幅度小于 0.01 时停止更新方向；Unity 已移除原来速度至少 1 的门槛。动作方向无法归一化时采用官方正 X 兜底，Feed 的对应指令位于 0x1b5894-0x1b58c4。
`Builds/slow_direction_android.log` 规则回归和 Android 构建通过。新增质量 30000、输入幅度 0.03 的低速方向记忆、回中吐球方向和反转方向检查。APK 已安装到 `5c7c338b`，返回 Success；真机手感验证仍未完成。

## 设置与输入边界

返回键先取消最上层布局草稿，再关闭设置，最后切换暂停；设置存在时 TogglePause 不允许恢复底下的对局。
HoldButton.Stop 重置持有触点，暂停/输入清空同时停止轮盘、分身和吐球触点。规则回归检查清空后新触点可再次按住，旧触点抬起不干扰新触点。
`Builds/modal_input_corrected_windows.log` 构建与核心回归通过；`Builds/modal_input_corrected_runtime.log` 三模式完整流程冒烟 PASSED，增加设置下计时冻结、恢复保护、布局取消与继续按钮检查。
初次 `modal_input_runtime.log` 因测试选错隐藏齿轮标签的索引失败；修正测试定位后重跑通过。返回键按键事件本身尚未在真机验证。
`Builds/modal_input_android.log` Android 构建通过，APK 已安装设备 `5c7c338b`，返回 Success。手机包内的测试脚本仍是修正索引前版本，测试未自动启用，不影响功能代码。

## 可见彩豆缓存与桌面压力测量

增加 CPU 模拟/渲染 P95/P99、静态食物上传次数，并为开发 Windows 包添加 `-ballBenchmark`，30 秒自动结束。统计使用固定数组；Android 仍通过 intent 的 ballBenchmark 开启。
WorldRenderer 在静态彩豆版本变化时逐项比较缓存区域内的 ID 和坐标，区域内容未改变则跳过网格上传。视野越出缓存、材质变更或缓存区域内容改变仍立即重建。Commit 避免 SetTriangles 和显式 RecalculateBounds 重复计算边界。
`Builds/visible_food_windows.log` 的回归检查视野外吞食不上传、视野内补生会上传，并通过完整核心回归。

1280x720、同 seed 的 30 秒压力运行：`cpu_metrics_culled.log` 为修改前，`visible_food_benchmark.log` 为修改后。均实际达到玩家 16 分身，持续吐球，tick 250/375/500/625 的活动球数量一致为 55/60/66/88；均自动结束。
五个五秒窗口食物重建次数由 119/123/123/122/122 降为 104/105/94/94/71，合计 609 -> 468，减少约 23%。窗口之间可能遗漏首帧一次，统计并非全程精确计数。
渲染平均 CPU 毫秒由 0.758/1.123/1.194/0.881/0.611 变为 0.604/0.891/0.854/0.764/0.604；最大窗口 P99 由 2.478 到 2.393，部分窗口 P99 反而上升，不能证明普遍尾延迟改善。运行均约 59 FPS，首次窗口有约 62-65 毫秒尖峰。每版本仅一次运行，机器负载未隔离，不作统计显著性结论。
模拟与渲染均有尖峰，当前数据不能判定唯一瓶颈；仍需分段分析以及 GPU/温升真机验证。本轮 adb devices 列表为空，不能进行手机安装或测试。

## 吐球距离、名字与简约皮肤 (2026-10-10)

官方 `Scene::Update` 传给 `Cell::render` 的积分间隔是 0.02；Unity 规则 tick 为 0.04，因此吐球和刺移动改用 `Step*0.5`，保留 0.93 衰减与边界反弹。`feed_skin_windows.log` 的 `BALL_VERIFY PASSED` 含位移夹具，确认每步距离为速度乘 0.02；完整 Windows 冒烟 `feed_skin_runtime.log` 返回 `BALL_SMOKE PASSED`。
所有球显示所属名字，默认玩家为“你”，AI 使用“小番茄/青柠/桃桃/蓝莓”等短名。AI 球使用共享批次颜色并额外绘制低成本扁平脸；小番茄变体增加绿色叶片。玩家自己的球保持现有外观。名字按屏幕近似固定字号限制，避免大球文字无限放大。
地图网格从 5 单位间距改为 2.5，仍然只在 WorldRenderer 创建时生成，理论上不会增加运行时网格重建，但顶点数量翻倍，需真机 GPU 验证。
`Builds/final_delivery_android.log` 显示最终 Android 构建通过，APK 文件大小 29,170,115 字节，SHA256 为 `ED27E9E83529F48F89829CCD96BCE212A481E0E29B23BE7C4982F051C03E2390`。当前设备未连接（`adb devices` 为空），按用户要求已完成打包但无法安装或触控验证。

名字 TextMesh 改为可见状态复用：不再每帧批量启停对象，文字内容和位置隔帧更新。`Builds/name_pool_benchmark.log` 的同配置 30 秒压力达到 16 分身，约 59.6 FPS；渲染 P99 窗口为 2.346/2.868/2.487/2.537/3.071 ms，较加入名字后的首次测量有所下降，但仍需手机 GPU 验证。
最终 APK 已由 `Builds/name_pool_final_android.log` 重新构建，`BALL_VERIFY PASSED`、`BALL_ANDROID_BUILD PASSED`；文件大小 29,170,115 字节，SHA256 为 `6FA78BDF467C326FDDE84638ED010B9CB938A96239008EF2273F24C9A8AAE713`。设备仍未连接，未安装验证。

## 官方 Feed 路径对齐 (2026-10-11)

重新读取 `demo_godot/hot_cache/qcore_mechanics.asm` 中
`BallPlayer::Feed` (`0x1b579c`) 后，Unity 的吐球实现改为：使用实际指令
方向，回中时使用球体保存方向，最终以正 X 兜底；扣除 14 质量后，出生点为
`球心 + 方向 * 更新后的半径`，速度为`(半径 + 7) * 5`。出生后立即执行
官方 `BorderCheck(..., 1.0)` 的逐轴反弹。随后仍由 `0.93` 阻尼和 `0.02`
积分间隔处理移动。删除了此前无官方证据的固定 `0.10` 速度系数及额外出生
间距。

名字渲染继续使用固定容量池；文字内容只在对象首次创建或所属玩家变化时更新，
字号超过阈值才重建字形，位置保持每帧同步，避免分身/吐球压力下反复重建
`TextMesh` 网格。完整 Unity 副本回归日志为
`verify_official_feed_20261011/official_feed_verify4.log`，包含
`BALL_GAMEPLAY_REGRESSION PASSED` 和 `BALL_VERIFY PASSED`。

The split/center-feed fix was verified in `split_cross_fix_verify.log`: the native same-owner deadline and `isNear` merge gate passed, rapid split retained protected fragments, and same-tick split plus a centered wheel produced one feed on each crossing axis. Android rebuild `split_cross_fix_android.log` finished successfully; the APK SHA-256 is `A241F5D0220005A2C45276CEE4E9D13017C427690FFC573A32770B9378C2BCEE`.

## 分身保护与中心交叉吐球 (2026-10-11)

重新对照 `libqcore.so` 的 `BallPlayer::Break` (`0x1b4ee4`)、
`BallPlayer::Move` (`0x1b3c20`) 和 `BallWheel::Break`：官方在两个分身
创建路径都把保护截止时间写成当前 native 时钟加
`radius * 14 * 986316800`，移动阶段在同玩家候选吞噬前检查这个截止时间。
Unity 以前使用 `max(0.5, radius * 1.4)`；现已改为按官方 native 时钟
`1e10 tick/秒` 精确换算的 `radius * 1.38084352` 秒，并保留分离速度保护。
刺爆分身同样使用该截止时间。

轮盘输入仍只接收左半屏。视觉轮盘在中心 `12%` 范围吸附为零，领域层保留
官方 `0.003` 死区；回中时每个分身按自己的位置/保存方向求轴，因此左右
分身吐球会形成交叉轨迹。新增快速连续分身保护回归和中心多分身交叉吐球
回归。

`Builds/split_deadline_verify.log`：`BALL_GAMEPLAY_REGRESSION PASSED`、
`BALL_VERIFY PASSED`。自由/团战/练习长程回放、640 球压力、中心交叉吐球和
分身保护均通过。此次仅完成离线 Unity 验证，真机触控和手机帧时间仍需设备
重新连接后确认。

对应 Android 包由 `Builds/split_deadline_android.log` 构建，日志包含
`BALL_ANDROID_BUILD PASSED`；`Builds/Android/CellGarden.apk` 大小
29,166,641 bytes，SHA256 为
`835D62D4245AB3E6385D2D7AEFB900A082BA64F82FC54E48F5F0157284ECCAF2`。
本次构建结束时 `adb devices` 为空，因此未安装和进行真机触控复测。

## 分身自吞回归修正 (2026-10-11)

`libqcore.so` 的 `BallPlayer::Move` (`0x1b3c20`) 会在积分前先尝试同
owner 合并；合并未发生时，仍按 `2 * (gap + 0.2) / radius` 执行分身排斥，
排斥不会因为保护时间结束而停用。Unity 已按该顺序调整：移动前合并，移动时
持续排斥，移动后才进入敌对/队友吞噬遍历。这样远距离分身不会被移动目标拉回
后误判为自吞，真正满足 `isNear` 的近距离分身仍会合并。

`post_split_fix_verify.log`：三种模式长程回放、640 球压力、玩法回归均通过，
并新增了保护期后分离、重叠合并和中心交叉吐球检查。`post_split_fix_android.log`
完成 Android 构建；最新 APK 为 `Builds/Android/CellGarden.apk`，大小
29,166,641 bytes，SHA256 为
`18974574EC629482AF88D6D41343B7652148D143F94D1983D0D2FE53BC2EE104`。
当前环境没有 `adb` 可执行文件，未进行设备安装和触控复测。

## 分身自吞与中心吐球最终复核 (2026-10-11)

重新逐条核对 `libqcore.so.runtime.so` 的 `BallMove::isNear`：在 `0x1b45b8`
之后两次半径计算都是 `receiverRadius - consumedRadius * 0.3`，最终比较的是
该值的平方；本次最终源码保持官方单边平方公式。分身问题的修复点仍是
`BallPlayer::Move` 的顺序：移动前同 owner 合并，未合并时持续排斥，移动后
才进入跨 owner 吞噬遍历。

`qcore_final_verify.log`：三种模式、640 球压力、分身保护、重叠/分离合并、
中心交叉吐球和团战吞噬回归全部通过，`BALL_VERIFY PASSED`。
`qcore_final_android.log`：`BALL_ANDROID_BUILD PASSED`。
最终 APK：`Builds/Android/CellGarden.apk`，SHA-256
`BF881657DDC7C649DA8885E1F0B4B131C28EBFA595EF4D63C166991CC079A7C7`。
本次构建时 adb 设备列表为空，未进行真机安装。

## 团战场景权威边界 (2026-10-11)

根据 `qcore_mechanics.asm` 的 `Player::render` (`0x1bdd84-0x1be190`) 对齐
团战事件顺序：目标实时球数为 1 且双方队伍都是同一个非零 teamid 时跳过；
其他情况先 `removeBall`，再生成 `MsgEat`、增加接收球质量并刷新视图/积分。

Unity 新增 `SceneEvent.Eat` 与 `SceneAuthorityAdapter`，把 `RecvEventMsg`
的吞噬结果和本地碰撞分成独立边界。显式事件 ID 去重，错误 owner、同 owner
事件和最后一球事件均拒绝；本地碰撞先于网络事件或网络事件先于本地碰撞都不会
重复扣球数或增加质量。`SceneDelta.SetScore(ballid, score)` 对齐官方
`SetScore` P/Invoke 签名，同时保留 owner-qualified 兼容重载。

`team_authority_verify2.log`：三种模式长程回放、640 球压力、同队吞噬、最后一球
保护、重复 `MsgEat` 去重和无 owner 质量事件全部通过，`BALL_VERIFY PASSED`。

`team_authority_android.log`：Android ARM64/IL2CPP 构建通过，`BALL_ANDROID_BUILD PASSED`。
最终 APK SHA-256：`51E2F130C0A739C7331233A8F795F81CDCAB13638DF8A07E3156EA6AFAD17543`。
构建时 adb 设备列表为空，未进行真机安装。

## 分身自吞与近中心吐球复核 (2026-10-11)

按 `libqcore.so` 的 `BallPlayer::Move` (`0x1b3c20`) 和 `Player::render`
(`0x1bdd84`) 重新收紧了所有吞噬入口：同 `Owner` 的球只能进入同 owner
合并分支，跨 owner/team 吞噬遍历会拒绝无效 owner 和同 owner 候选。中心吐球
把手机轮盘的近中心残差统一视为 omitted direction，按每个分身相对玩家目标点
求轴；这样 `0.03/0.08/0.11` 的近中心输入仍会交叉，`0.12` 以上才保持显式
输入方向。

`Builds/center_self_fix_verify.log`：三种模式、640 球压力、分身保护、同 owner
重叠/分离合并、近中心和显式方向吐球全部通过，包含
`BALL_GAMEPLAY_REGRESSION PASSED`、`BALL_VERIFY PASSED`。

`Builds/center_self_fix_android.log`：Android ARM64/IL2CPP 构建通过，
`BALL_ANDROID_BUILD PASSED bytes=156826313`。最新 APK 为
`Builds/Android/CellGarden.apk`，SHA-256 为
`0D3F03053E5CA18DFB1CCD90F67F63D289A9E4B9E9A50659086654E0D0A1423D`。
本轮构建时 adb 设备列表为空，未进行真机安装和触控复测。


