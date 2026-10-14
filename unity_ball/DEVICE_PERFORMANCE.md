# 真机性能对照 · 2026-10-10

设备：ADB 序列号 5c7c338b，model 23113RKC6C，2400×1080。已成功安装并启动当前 Android ARM64 IL2CPP Development APK。

## 规则资料检查

检查了 `demo_godot/cs_dump/battle_interfaces.cs`、`dump.cs`、`script.json`。其中直接可用的核心入口为 `ExternDllManager` 外部函数：NewScene、AddPlayer、AddBall、AddFeed、Break、SetMaxSpeedTimes、SendSceneCmd 等，方法声明没有 native 实现体。不能根据空方法体声称完整原版规则已还原。

Godot `simulation.gd` 中已有可读恢复结果：`split_launch_raw` 使用 `35 + 5×radius`，`feed` 使用动作目标及当前/保存速度，分裂出生点在母球半径方向，合球有独立截止时间。后续移动修正已迁移发射速度和出生点，并增加双半步转向、外接范围目标和速度分离。详细证据、手机多分身测试和剩余差异见 `MOVEMENT_VALIDATION.md`。

## 优化与采样

当前 `WorldRenderer` 限制静态食物提交到相机视野加 5 单位边距；视野离开缓存边界或食物版本变化时重建。球体排序由插入排序改为复用数组比较器的 Array.Sort。未修改模拟规则，以便对照。

开发包 `FrameMetrics` 每 5 秒输出帧时间 P50/P95/P99/最大值、模拟与渲染 CPU 耗时、GC 次数。Android intent 的 `ballBenchmark=true` 启用固定种子、固定移动、周期分裂、持续吐球；`ballFullFood=true` 关闭食物裁剪。正常启动不启用自动输入。采样是 Unity 帧间隔和 CPU 计时，不是 GPU 时间，也不是屏幕实际呈现延迟。

`gfxinfo` 对 Unity SurfaceView 未提供有效游戏帧统计，因此不以其空统计作通过证据。

## 结果

原始日志 `device_full_food.log` 和 `device_visible_food.log`。同包同种子场景依次执行，首个窗口包含初始化开销；两组没有随机化测试顺序，也没有锁定温度，结果属于一次现场对照。

全地图版本前 30 秒的渲染 CPU 均值约 1.012–2.565 ms/帧，可见区域版本对应窗口约 0.215–0.275 ms/帧；优化版本持续超过 2 分钟，后续窗口约 0.232–0.307 ms/帧。常规场景大部分窗口 60.1 FPS，P95 约 16.64–16.68 ms。启动窗口出现 44.92–67.41 ms 单帧峰值。仍有每隔数个窗口一次 GC。

该场景约 39–42 个活动球体，没有覆盖所有 40 人同时 16 分身的真机压力；未复现用户报告的严重掉帧，也没有证明其不存在。尚需长时间热稳定测试、极端碰撞、多个触点、后台恢复和闪烁连续画面检查。

APK 已同步至 `Builds/Android/CellGarden.apk`，构建日志 `perf_android.log` 包含回归及 Android 构建通过标记。自动测试已停止，手机恢复正常入口。
