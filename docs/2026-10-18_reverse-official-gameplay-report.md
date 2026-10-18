# 球球大作战官方局内逻辑逆向分析报告

> 分析日期：2026-10-18（+08:00）  
> 目标：`com.ztgame.bob`，设备 `a402ea77`，版本 19.7.3  ；项目：`E:\ballofball`  
> 范围：只读分析官方 APK、`libqcore.so`、`libscene.so`、HybridCLR/IL2CPP 运行时和已保存热更新资源；本轮没有修改官方包、进程内存、Godot、Unity 或服务器代码。

## 1. 执行摘要

本次分析把用户反馈的五组问题映射到了官方的输入状态机、相机视野、分身容器、物理边界和名字/箭头显示调用面。官方原生层已经确认：所有己方球先合并成一个整体矩形，再计算一个目标视野；球体移动先更新速度和位置，再执行边界修正；分身和吐球在创建后先做边界处理，再设置发射速度；吃球则先通过 `canEat`，移除对象后才增加质量。热更新层进一步确认了 `UITouchControl`、`ControlPlayer`、`ControlPlayerBase`、`CameraFollow` 和 `SceneOptimize` 的方法/字段入口，但 HybridCLR 方法地址是共享解释器入口，不能把它直接当作 C# 原生实现或精确阈值。

对当前 Godot 实现的对照显示，摇杆死区默认是 `0.0`，`stop()` 会清空方向；主体渲染只按 `depth`/插入顺序排序，名字在主体循环中直接绘制；这些都是需要后续工程修正的明确差异。相机“卡一下再扩大”的现象可以被官方的整体视野模型排除为“小球单独触发缩放”，但平滑时间常数仍需真实对局动态采样后才能给出官方数值。

## 2. 范围与授权

- Scope：[`work/official-review-20261018/scope.md`](../work/official-review-20261018/scope.md)
- 授权状态：`granted`，own-system/lab；目标仅为用户自有设备、APK 和本地保存的热更新副本。
- Case 目录：`E:\ballofball\work\official-review-20261018`
- 原始材料：`device-apk`、`device-hot`、`il2cpp-targets-pid5179.json`、ARM64 汇编文本。

## 3. 证据索引

| Evidence | 内容 | 关键结论 |
|---|---|---|
| E-001 | APK、原生库、设备和 SHA-256 | 固定分析对象和授权设备 |
| E-002 | `libqcore.so` ELF 导入/导出 | 确认 `Move/Feed/Break/BeBreak/UpdateView/EatByPlayer` 原生符号 |
| E-003 | PID 5179 HybridCLR 运行时枚举 | 确认摇杆、箭头、名字、相机、分身容器方法和字段 |
| E-004 | 热更新配置和训练文案 | `UseOldArrow=1`、`OldTouchThreshold=1`、名字合批开关和交叉吐球文案 |
| E-005 | `UpdateView`、`BallMove::Move`、`BorderCheck` 汇编 | 整体视野、移动和边界处理顺序/常量 |
| E-006 | `Break/BeBreak/Feed/EatByPlayer` 汇编 | 分身、吐球、吃球的创建和判定顺序 |
| E-007 | root ADB 和 `/proc/5179/maps` | 运行时同时加载 qcore、scene、il2cpp 和 metadata；热更新数据位于私有 files |
| E-008 | Godot 源码对照 | 明确当前项目输入、相机、排序和容器行为差异 |

## 4. 官方调用和数据路径

```mermaid
flowchart LR
    A[触摸事件] --> B[UITouchControl\nOnPress/OnDrag/OnClick]
    B --> C[SetStickPos + Update\nResetJoystick]
    C --> D[ControlPlayer\nShowArrow/UpdateArrowState/ArrowUpdate]
    D --> E[Player/Scene 移动]
    E --> F[BallMove::Move]
    F --> G[BorderCheck]
    G --> H[Player::UpdateView\nUnionFrom 全部己方球]
    H --> I[CameraFollow\nUpdate2D/PullUp/PullDown]
    E --> J[Break/BeBreak/Feed]
    J --> K[先边界检查\n再设置初速度]
    K --> L[Scene::AddBall/AddFeed]
    L --> M[SceneOptimize 排序\nControlPlayerBase 名字/箭头]
```

## 5. Findings

### F-001 摇杆和箭头是分层状态机，精确死区尚未从静态材料恢复

**证据**：E-003、E-004。

官方 `UITouchControl` 同时存在 `OnPress`、`OnPressNew`、`OnDragStart`、`OnDrag`、`OnDragNew`、`SetStickPos`、`OnClick`、`Update`、`ResetJoystick`，并保存 `isTouching`、`isDraging`、`touchID`、`blockedPressTouchID`、`MaxLength=32`、`MaxLengthfen1=56`、`SqrMaxLength=104` 和 `originPos=92`。箭头不在摇杆类内直接完成，而是经过 `ControlPlayer.ShowArrow`、`UpdateArrowState`、`ReShowArrow`、`ClearArrow`、`ArrowUpdate` 和 `ArrowControl.SetAngle/OnUpdate`。配置 `UseOldArrow=1`、`OldTouchThreshold=1`，说明当前客户端启用旧箭头/触控分支；它不能单独推导出像素级死区。

**对照项目**：[`joystick.gd`](../demo_godot/godot_ball/scripts/joystick.gd) 的 `touch_threshold` 默认 `0.0`，`stop()` 同时清空 `vector` 和 `knob_vector`；没有官方状态机中的拖动状态、触点阻塞 ID 和箭头更新层。这个差异可以解释“轻微重拉时箭头消失”和“太敏感”，但具体死区值仍需动态采样或从完整热更 IL 恢复。

**置信度**：调用面和开关 high；项目差异 high；官方精确死区 low。

**Path（call）**：`ScreenTouch -> UITouchControl.OnPress/OnDrag -> SetStickPos/Update -> ControlPlayer.UpdateArrowState/ArrowUpdate -> Move`。

### F-002 官方视野以所有己方球的整体矩形为输入，不会由单个小球独立触发跳变

**证据**：E-003、E-005、E-008。

`LibCore::Player::UpdateView` 先遍历己方球并用 `Rect::UnionFrom` 聚合整体矩形，然后按整体宽高和屏幕宽高比计算目标视野。汇编中出现 `0.375`、`0.5`、`sqrt`、`8/sqrt(size)`、最小倍率 `1.5` 和约 `100` 的上限相关常量。热更新 `CameraFollow` 提供 `Update2D`、`GetOrthAndtarget`、`PullUpView`、`PullDownView`、`MoveToPos`、`PlayPosMoveToSelfAnim`，字段包括 `Lerp=88`、`ViewScale=92`、`viewsize=148`。

**对照项目**：[`gameplay_controller.gd`](../demo_godot/godot_ball/scripts/gameplay/gameplay_controller.gd) 已经按 `camera_bounds(0, own_group)` 聚合己方球并调用 `camera_visual.advance`；[`camera_visual.gd`](../demo_godot/godot_ball/scripts/camera_visual.gd) 使用固定 `delta*5` 的插值。官方的 `Update2D` 入口仍是 HybridCLR 共享入口，静态证据不足以确定官方 `Lerp` 的真实时间常数。因此可以确认项目不应按每个小球单独缩放，但不能把 `delta*5` 宣称为官方参数。

**结论**：用户视频中的“一卡一卡扩大”更应从目标视野重复重算、相机呈现阶段抖动、插值系数和帧间采样检查；不能用“官方就是分段扩大”解释。

**置信度**：整体矩形模型 high；项目当前聚合路径 high；平滑参数 low/medium。

**Path（data）**：`Player.BallList -> Rect::UnionFrom -> GetOrthAndtarget -> CameraFollow.Update2D/Pull* -> camera projection`。

### F-003 分身创建顺序是容器顺序的一部分，不能用“最后创建的球优先”作为官方规则

**证据**：E-003、E-006。

`BallPlayer::Break` 要求质量大于 `36`，方向归一化后扣除母球质量；子球沿方向偏移，出生速度为 `(radius + 7) * 14`，最后调用 `Player::addBall`。`BeBreak` 根据当前质量和球数计算分裂数量，最多受 `16` 限制；每个子球逐个创建，先 `BorderCheck`，以 `(radius + 7) * 8` 设置速度，再逐个 `addBall`。热更新层另有 `PlayerBase.BallList`、`BallIDList`、`BallCount`、`CheckOwnerballs`、`AddBall`、`RemoveBall`、`SceneOptimize.SortObjItemByScale` 和 `OptimizeSelfObjItemList`。

**对照项目**：[`simulation.gd`](../demo_godot/godot_ball/scripts/simulation.gd) 的 `split()` 遍历 `owned(owner)` 快照，子球用 `balls.append(child)`；`compact_live_arrays()` 保持数组的存活元素顺序；`resolve_own_ball_pairs()` 依赖该顺序遍历配对，但吞并接收者按质量选择。项目侧已避免把渲染顺序当作物理顺序，但仍需要在后续测试中记录“动作事件顺序、BallList 顺序、渲染顺序”三条日志，才能解释“最后分出来的球先分身”。

**合球冷却**：原生路径在成功自球吞并后对接收球和其余同主人的球分别追加基于半径的冷却，并以当前时间加上半径上限封顶；它不是一个全局固定计时器。项目当前实现的 `merge_deadline_ms()` 采用 receiver `8000`、siblings `2000` 的半径系数，但 `merge_multiplier` 来自当前捕获配置，不代表所有官方模式的最终值。

**置信度**：创建顺序、上限和容器入口 high；完整官方排序键及当前模式冷却数值 medium。

**Path（call/data）**：`Wheel/Break event -> BeBreak/Break -> NewBall -> BorderCheck -> Player.AddBall -> BallList/BallIDList -> CheckOwnerballs/SceneOptimize`。

### F-004 吐球贴墙问题的官方顺序是“创建、边界修正、再给发射速度”

**证据**：E-006、E-008。

`BallPlayer::Feed` 要求质量大于 `16`，创建固定质量 `14` 的孢子；方向归一化后先创建 `BallFeed`，调用 `BorderCheck(scene, 1.0)`，再按 `(radius + 7) * 5` 设置初速度，最后 `Scene::AddFeed`。`BallPlayer::Move` 自身也会在位置更新后再次执行边界检查；`Cell::EatByPlayer` 则先 `canEat`，移除对象，再累加质量并触发 `EatFeed/EatWheel`。

**对照项目**：[`simulation.gd`](../demo_godot/godot_ball/scripts/simulation.gd) 的 `feed()` 计算 `action_birth_raw()` 后直接 `add_food()` 并写入 `raw_velocity`。移动孢子在 tick 中会边界修正，但“创建瞬间先修正出生点，再设置初速度”的调用顺序需要作为独立回归用例验证，特别是小球朝墙吐球时。

**置信度**：官方顺序 high；项目瞬时贴墙行为差异 medium。

**Path（call）**：`Feed action -> BallFeed ctor -> BorderCheck(1.0) -> velocity=(r+7)*5 -> Scene.AddFeed -> BallMove.Move/BorderCheck`。

### F-005 名字、箭头、小球隐藏和大球名字位置已有官方调用面，但阈值尚未被静态恢复

**证据**：E-003、E-004。

`ControlPlayerBase` 包含 `GetNameDisplayText`、`ShowName`、`HideName`、`NameUpdate`、`HideLocalLabel`、`ShowLocal`、`ShowPlayerRank`、`OnBigBallChanged`，字段为 `TName`、`TLocal`、`TRank`、`NamePos`、`curviewscale`、`ViewScaleFactor`、`maxBallNameScale`。这证明名字不是简单地永远画在球中心；显示文本、名字对象、局部标签、排行和大球变化是分层逻辑。当前证据没有恢复“小球在何种视野/屏幕尺寸下隐藏名字和箭头”的精确比较式，也没有证明大球名字上移的具体比例。

**对照项目**：[`gameplay_controller.gd`](../demo_godot/godot_ball/scripts/gameplay/gameplay_controller.gd) 在同一主体绘制循环中以 `draw_string` 直接绘制名字，文本字号按 `r*0.30` 限制在 `12..26`，位置是球心附近；这与官方存在独立 `TName/NamePos/NameUpdate/HideLocalLabel` 的调用面不一致，也会使遮挡和大小球标签表现不稳定。

**置信度**：官方分层调用面 high；精确阈值 low；项目差异 high。

**Path（call/data）**：`PlayerBase.GetPlayerView/curviewscale -> ControlPlayerBase.CheckNeedShow/NameUpdate -> TName/TLocal/ShowName/HideName -> render layer`。

## 6. 当前项目的优先回归矩阵

| 用例 | 需要观察的事件顺序 | 官方参考 |
|---|---|---|
| 轻微拖动摇杆 | `OnPress -> OnDragStart -> OnDrag -> SetStickPos -> ArrowUpdate` 是否保持同一箭头对象 | E-003、E-004 |
| 点左半屏后松手 | 松手后方向是否保持；下一次点击是否只负责停止 | E-003；项目差异见 E-008 |
| 大球+小球快速同向移动 | 视野目标是否单调、每帧只更新一次 | E-005 |
| 连续多次分身 | 子球 ID、BallList index、事件 index、渲染 order 分开记录 | E-003、E-006 |
| 自球互吐 | 孢子创建/物理位置/特效绘制的时间戳和深度分别记录 | E-006 |
| 小球朝墙吐 | 出生位置是否已 clamp，再开始移动；不得先把速度叠加到墙外 | E-006 |
| 大球遮挡小球 | 球体、孢子、名字、箭头分别记录 layer/order；不能只看球体半径排序 | E-003、E-008 |

## 7. 动态分析状态与限制

已完成：

- root ADB 只读确认，官方进程 PID 5179 和原生库映射确认（E-007）。
- 热更新运行时类、方法 token、字段偏移枚举（E-003）。
- 原生 ARM64 静态反汇编和关键常量/调用顺序恢复（E-005、E-006）。
- 配置、训练文案和场景数据对照（E-004）。

尚未完成：

- 未在普通真实对局中对 `UITouchControl`、`ControlPlayerBase.NameUpdate` 和 `CameraFollow.Update2D` 做完整 Frida 调用参数采样。
- 未从 HybridCLR 共享解释器入口恢复出名字/箭头的精确阈值、DOTween 时间曲线或完整 C# IL。
- 未以官方当前线上模式逐帧验证所有合球冷却变体；`merge_multiplier` 和 `BeBreak3` 不能跨模式外推。

## 8. 复现命令

以下命令只读取本地 case 和设备状态：

```powershell
$case = 'E:\ballofball\work\official-review-20261018'
Get-FileHash "$case\device-apk\base.apk" -Algorithm SHA256
Get-FileHash "$case\7LibCore6Player10UpdateViewEPNS_5SceneE.asm.txt" -Algorithm SHA256
Get-FileHash "$case\7LibCore8BallMove4MoveEPNS_5SceneEd.asm.txt" -Algorithm SHA256

$adb = 'C:\Users\Administrator\Desktop\Scrcpy-scripts-main\adb.exe'
& $adb -s a402ea77 shell su -c id
& $adb -s a402ea77 shell pidof com.ztgame.bob
& $adb -s a402ea77 shell su -c 'cat /proc/5179/maps | grep -E "lib(qcore|scene|il2cpp)|global-metadata"'
```

## 9. 结论和后续建议

当前最有把握的修复方向不是继续猜参数，而是先把项目侧的状态和渲染层拆开：摇杆输入保持触点状态和方向锁存，箭头单独维护显示状态；相机只接受一次整体视野目标并在 LateUpdate/渲染阶段平滑消费；分身用稳定的 BallList/ID 顺序处理动作事件；孢子出生先做边界修正；名字、箭头和皮肤进入独立的可遮挡渲染层。完成这一步后，再用真实对局动态采样填入官方阈值，才能避免用临时比例覆盖不同模式的逻辑。

## 10. Case 关联

- Timeline：[`work/official-review-20261018/timeline.md`](../work/official-review-20261018/timeline.md)
- Work items：[`work/official-review-20261018/workitems.md`](../work/official-review-20261018/workitems.md)
- Evidence：[`work/official-review-20261018/evidence`](../work/official-review-20261018/evidence)
