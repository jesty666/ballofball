# 手机优先构建说明

这个工程的目标平台是 Android/iOS 横屏手机。单机规则运行在固定 25 Hz，渲染目标 60 FPS；模拟和渲染分开，所以手机掉帧时不会改变游戏规则。

## 操作

- 左下角虚拟摇杆：移动。每个指针 ID 独立处理，松手保持方向；点击空白处停止，暂停/失焦清零。
- 右下角“分裂”：点击一次。
- 右侧“吐球”：按住连续吐球。
- 顶部“暂停”：切入后台时也会自动暂停，避免手机锁屏期间对局继续消耗。

## 性能预算

- 模拟固定 25 Hz；单次模拟步骤不超过 6 个，应用恢复时不会无限追帧。
- 食物、球体和绿刺使用共享 Mesh 批量提交，不创建数千个 `GameObject`、`Collider` 或 `Rigidbody`。
- 食物只有在 `FoodVersion` 变化时重建网格，球体只绘制相机可见范围。
- 编辑器 `Ball/Verify Domain` 会运行 40 人、2850 食物、15 分钟的三种模式回放，并检查确定性、边界、暂停和结算。

## 当前本机验证边界

已安装与编辑器 `2022.3.62f3c1` 匹配的官方 Android Build Support。独立工具链在 `E:/ballofball/tools/android`：JDK 11.0.14.1、NDK r23b、SDK API 35、Build Tools 34.0.0。构建入口 `Ball.Editor.ProjectTools.BuildAndroid` 设置这些路径并输出 `Builds/Android/CellGarden.apk`，使用 IL2CPP 和 ARM64。

主工程在编辑器中打开时，复制 Assets、Packages、ProjectSettings 到 `E:/ballofball/verification_mobile`，在副本执行批处理构建，避免关闭或占用用户的编辑器。主工程的构建包与验证日志随后从副本同步。

ADB 当前未连接设备，尚不能证明 APK 真机安装、多点触控和热稳定帧率。iOS 仍需要 macOS/Xcode 构建环境。
