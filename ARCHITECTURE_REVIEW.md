# 球球单机复刻架构审计

更新时间：2026-10-10

## 目标边界

当前目标是手机单机闭环：启动页 -> 主页 -> 模式选择 -> 对局 -> 15 分钟倒计时 -> 结算 -> 返回主页。规则核心需要能脱离 UI 和渲染运行，后续才能接入联网服务器、回放和真机压力测试。

## 当前工程形态

### Godot

入口是 `demo_godot/godot_ball/scenes/app.tscn`，由 `scripts/app/app.gd` 路由启动页、主页和对局。旧 `main.tscn`/`main.gd` 保留为兼容测试入口。

模拟位于 `scripts/simulation.gd`，包含空间索引、Q20 辅助路径、吞噬、分身、吐球、绿刺、AI 和重生。原先的 `gameplay_controller.gd` 约 1656 行，同时管理输入、设置、模拟节拍、HUD、资源和 `_draw`；它是历史兼容层，不适合继续承载新功能。

已落地的边界：

- `GameplaySession`：动作请求、吐球节流、分身冷却和固定 tick 顺序。
- `SettingsStore`：配置文件 schema、兼容键和自定义布局持久化。
- `GameplayBackgroundRenderer`：背景、网格和地图边界。
- `GameplayMinimapRenderer`：小地图绘制。
- 食物绘制缓冲：可见列表、多边形数组、批量 Mesh 数组跨帧复用。
- `GameplayFoodBuffers`：将上述食物渲染缓冲从控制器成员区集中管理。

### Unity

Unity 工程 `unity_ball` 按程序集分为：

```text
Ball.Domain  -> 规则、实体、空间格子、MatchClock、只读状态契约
Ball.Runtime -> Unity 应用路由、输入、UI、相机和渲染
Ball.Editor  -> 核心回归、运行时冒烟和构建工具
```

`Ball.Domain` 设置了 `noEngineReferences`。`MatchClock` 位于 Domain，固定步长唯一来自 `MatchConfig.Step`；`IMatchReadModel` 让 `WorldRenderer` 不再绑定具体模拟类，并且不复制实体数组。

## libqcore 证据状态

证据来自 `demo_godot/hot_cache/qcore_mechanics.asm`、运行时 GOT 解析和 Capstone ARM64 离线导出，调用链记录在 `unity_ball/QCORE_CALL_CHAIN.md`。

已确认并接入回归的规则包括：普通吞噬质量倍率 1.3、质量上限 30000、移动阻尼 0.93、绿刺边界半径、普通分身发射速度 `(radius + 7) * 5`、吐球/刺积分间隔 0.02、低速动作门槛和部分延后炸刺队列。

仍不能当作完整官方复刻的部分：逐 cell 容器遍历顺序、特殊绿刺变体、完整 `BeBreak3` 分支、线上快照节奏、所有 Q20 随机数和原生算术的端到端轨迹。

## 性能判断

当前主要风险不是单一算法，而是移动端分配和批量提交：

- Godot 历史路径在食物选择和多边形绘制中会产生短命数组；本轮已先改为复用缓冲。
- 大视野下食物候选数和绘制面积仍会增加，必须以 Android 压力场景测量。
- Unity 使用固定容量实体数组、空间格子和共享 Mesh；桌面压力日志约 59 FPS，但不能替代手机 GPU、温升和长时间压力数据。
- 任何“优化有效”的结论都必须同时记录模拟毫秒、渲染毫秒、P95/P99、活动球数和彩豆数。

## 验证入口

Godot 回归脚本位于 `demo_godot/godot_ball/tests/`，其中包括应用路由、输入、食物缓存、布局和 `GameplaySession`。Unity 编辑器入口是 `Ball.Editor.ProjectTools.Verify`，核心回归集中在 `GameplayRegression.Verify`。

当前工作环境没有 Godot/Unity 编辑器。工程自带 ADB 位于 `tools/android/SDK/platform-tools/adb.exe`，但最近检查设备列表为空，因此没有把 APK 安装、触控、FPS 或温升写成已验证结果。

## 下一步顺序

1. 在 Godot 可运行环境执行新增 `SettingsStore`、`GameplaySession`、食物缓存回归。
2. 继续把食物选择/实体绘制从兼容控制器移入独立 renderer，保持复用缓冲，不引入每帧复制。
3. 在 Unity 编辑器重建当前源码并运行 Domain、Windows 冒烟和 Android 构建。
4. 设备连接后安装新 APK，分别采集基础场景、16 分身连续吐球、绿刺压力和 15 分钟生命周期数据。
5. 只有在逐项证据齐全后，才把对应 native 近似提升为默认规则。
