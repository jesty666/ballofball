# 手机优先构建说明

当前正式包为“球”1.0.1（版本号 3），使用正式签名、ARM64 / IL2CPP，约 51.2 MiB；
默认连接域名服务器，关闭 Unity 启动标识和开发标记，保留独立调试入口。签名备份、
启动素材与本轮实际验证范围见[正式包说明](../docs/2026-10-16_production-launch.md)。
以下旧容量、时间和 Windows 工具链描述仅按其原版本理解。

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

当前开发机已迁至 Apple Silicon Mac，编辑器版本为 Unity 6.3 LTS `6000.3.26f1`。SDK 复用 `~/Library/Android/sdk`，NDK r27c 和 JDK 17 跟随 Unity 编辑器；构建入口统一调用 `BuildEnvironment.ConfigureAndroid`。根目录 `Build Android.command` 使用独立副本构建，输出 `Builds/Android/CellGardenNetwork.apk`。下列 Windows 路径和旧工具链记录保留作历史验证依据。

在 Mac 上实际构建成功，最新 APK 约 77.5 MiB，签名验证通过；ABI 为 ARM64，最低 Android 7.1（API 25）、目标 API 35。Mac 客户端的单机和完整联机流程测试均通过；后续联机与全局 IPv6 双手机测试见 `docs/2026-10-14_network-mac-review.md`。日常操作见根目录 `MAC_SETUP.md`。

### 旧 Windows 配置记录

已安装与编辑器 `2022.3.62f3c1` 匹配的官方 Android Build Support。独立工具链在 `E:/ballofball/tools/android`：JDK 11.0.14.1、NDK r23b、SDK API 35、Build Tools 34.0.0。构建入口 `Ball.Editor.ProjectTools.BuildAndroid` 设置这些路径并输出 `Builds/Android/CellGarden.apk`，使用 IL2CPP 和 ARM64。

主工程在编辑器中打开时，复制 Assets、Packages、ProjectSettings 到 `E:/ballofball/verification_mobile`，在副本执行批处理构建，避免关闭或占用用户的编辑器。主工程的构建包与验证日志随后从副本同步。

ADB 当前未连接设备，尚不能证明 APK 真机安装、多点触控和热稳定帧率。iOS 仍需要 macOS/Xcode 构建环境。
