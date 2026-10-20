# 普通 2D 相机扩大视野连续性修复

2026-10-20 更新：用户要求进一步对齐官方，当前已移除网络镜头位置阻尼和即时包含保险，普通视野改取目标半径并接入服务端系数。下文保留历史实施记录，当前行为见 [后续对齐记录](2026-10-20_official-camera-alignment.md)。

日期：2026-10-13。分析与实施仅涉及相机表现及其验证场景，范围沿用 [scope](../work/network_protocol_case/scope.md) 中的本地工程、用户提供的官方资源与 ADB 设备授权。报告类型为普通逆向，flavor=null。

## 结论与证据边界

用户提供的视频显示大小分身逐渐分离时视野扩大不连续。旧代码在目标视野增长超过 3 个世界单位或当前视野的 20% 时立即赋值并清空阻尼速度；这个判断仅看大小差，没有验证是否发生新分身，因此普通移动也可能触发吸附。旧代码还围绕质量加权中心取范围，并把旧镜头中心纳入目标计算。

本轮直接读取官方已解出的 `loaded_6d12b20030.dll`，确认普通 2D 的相机呈现实现位于托管 `CameraFollow`，不在 qcore 的视图计算入口。`CameraFollow.Update2D` 使用 `Mathf.Lerp(current, view, BOBGameData.DeltaTime5)`；`BOBGameData.UpdateTime` 将该系数设为 `Clamp01(Time.deltaTime * 5)`。普通模式的中心直接设为整体视野矩形中心，特殊房间模式另有分支。

IDA 对还原后的 `libscene_network_restored.so` 反编译成功，`FixedScene::Player::UpdateView`（0xab0f4）和 `VPlayer::UpdateView`（0xafdb4）均聚合视图矩形并计算中点及非线性范围。直接解包 qcore 的 0x1bee20 反编译失败；它的符号不能作为已还原算法证据。本次没有以失败的 qcore 伪代码作为实现依据。

## 已确认的普通分支

托管 `PlayerBase.GetPlayerView` / `GameCoreCenter.GetPlayerView` 根据球的显示位置、半径求上下左右边界，并计算包围框中心和长宽比修正后的跨度。`CameraFollow.Start` 设置 `ViewScale=1`、`viewScale_divisor=8`、`viewScale_maxDivisor=1.5`。普通无 LightNum 加成分支的目标及更新等价于：

```csharp
float extent = Mathf.Max(height, width / aspect) * 0.5f;
float target = Mathf.Min(extent * Mathf.Max(8f / Mathf.Sqrt(extent), 1.5f), 100f);
float next = Mathf.Lerp(current, target, Mathf.Clamp01(deltaTime * 5f));
```

`Update2D` 仅在目标与当前差值大于 0.01 时执行缩放更新。SO 中的 FixedScene 路径使用 Q20 定点运算，还含 native 视图缓存/范围扩张，不应将 native AOI 范围和实际 Unity 相机大小重复叠加。

自建客户端保留复活点立即定位及可选本地复活缩放。2026-10-19 拉取远端后，普通 2D 分支移除了客户端额外的最小半高 16；官方普通 `CameraFollow.GetOrthAndtarget` 只有非线性目标、上限 100 和逐帧平滑，特殊模式的独立下限不套用到普通房间。为了维持已有“所有分身可见”的要求，只有实际包围范围超过当前相机时才做最低限度的包含修正；这个保险并非官方 `Update2D` 的代码。

## 修改

- [WorldRenderer](../unity_ball/Assets/Ball/Runtime/Presentation/WorldRenderer.cs)：相机中心使用包围框中点；目标不依赖上一帧镜头中心；普通缩放采用官方逐帧 Lerp；移除阈值吸附、阻尼速度、历史最大目标缓存和额外的 16 半高下限。用于移动/交叉吐球的 `PlayerCenter` 仍为质量加权中心。
- [GameplayRegression](../unity_ball/Assets/Ball/Editor/GameplayRegression.cs)：25Hz 位置更新、30/60/90/120Hz 渲染、大小球同时移动、水平与垂直分离、停止、移除小球后的收缩；另验证官方公式与相机中心，并检查输入中心未变化。
- [CameraContinuitySmoke](../unity_ball/Assets/Ball/Runtime/Application/CameraContinuitySmoke.cs)：仅开发包显式 `ballCameraSmoke=true` 启用，真实渲染逐帧记录，持续分离 6 秒、停止 2 秒、移除小球并收缩 2 秒；不连接官方服务器、不使用 AI 轨迹。

## 验证

编辑器完整 `Ball.Editor.ProjectTools.Verify` 通过，含原有复活、分身可见、轮盘、吞噬及 AI 回归。新的 8 组相机轨迹均通过，纵向扩大最大单帧变化分别为 0.1749 / 0.0875 / 0.0583 / 0.0437 世界单位；横向为 0.0917 / 0.0457 / 0.0304 / 0.0228。测试保证持续分离时不反向收缩、不中途停住、不会裁剪自有分身；小球删除后视野收敛。

Android ARM64 IL2CPP 最终构建通过并安装到设备 Xiaomi 22081212C。10 秒实际渲染 fixture 记录 599 帧，通过扩张连续性、自有球可见性、收缩收敛检查。最大扩大速度为 6.0945 世界单位/秒，帧间隔 P95/P99 为 16.5343/16.5362ms；最终半高 19.76835，收敛到该大球的目标视野。编辑器覆盖不同渲染频率不等于在设备上切换四种刷新率测试，也不代表多人高压力或弱网场景完整验收。

2026-10-19 拉取 `30c3d4c` 后的相机专用回归 `Ball.Editor.GameplayRegression.VerifyCameraOnly` 通过，覆盖 30/60/90/120/144 Hz 的横向、纵向分离、停止、移除分身后的收缩，以及质量 25 单球的官方紧视野目标。全量 `Ball.Editor.ProjectTools.Verify` 本次在相机用例之前的既有 `VerifyMovement` 独立断言处停止，未据此判定相机失败。

首次 fixture 因首帧采用下一 tick 位置、随后回到插值起点，在前 0.02 秒出现两次回退。已保留 [首次记录](../work/camera_continuity_device_20261013/report.json)；修正 fixture 的预热后重新构建并测量，未为通过测试降低断言。最终记录见 [设备 JSON](../work/camera_continuity_device_final_20261013/report.json) 和 [扩大视野截图](../work/camera_continuity_device_final_20261013/expanded.png)，SHA-256 为 `1FBD5196F15117D7F9C5ED8FA721C029254C2F8A3EA9F9E2E8349BAC2D86A32F`（JSON）。开发 fixture 每帧写入内存记录，帧节奏指标仅用于本次简化轨迹。

最终 APK：[CellGardenNetwork.apk](../unity_ball/Builds/Android/CellGardenNetwork.apk)，SHA-256 `A79E4E73E1EA1655F6EAE60B57902514FA4430256070F9E89E4FA52BE50C15B9`。最终构建日志：[camera_continuity_android_final_20261013.log](../work/camera_continuity_android_final_20261013.log)，SHA-256 `A892C6FB4A581CC69EBB68158B4D3B38DFD68F514E4F23EFE45E487B70B5A7DF`。测试 extra 已关闭，手机恢复普通启动。

视频使用本地 ffmpeg 解码生成 [抽帧图](../work/camera_user_video_sheet.jpg)。原视频为 2880x1700、12.73 秒、平均约 14.77fps；这会限制从录屏推断真实游戏帧间抖动的精度。没有采到旧版本相机 telemetry，故不宣称每个可见停顿均由网络造成。

## Evidence → Finding → Path

证据均为本地离线文件；本报告命令以 `E:/ballofball` 为工作目录。工具为 Unity 2022.3.62f3c1、Mono.Cecil、IDA MCP 与本地 ffmpeg。

| ID | source_ref / artifact_path | content_hash | repro_command |
|---|---|---|---|
| E-imports | `work/camera_qcore_gui_imports.json`, `work/camera_scene_restored_imports.json` | n/a | `work/Invoke-NetworkIda.ps1 -Tool entity_query -Database camera_scene_restored -Arguments @{queries=@{kind='imports';count=10}}` |
| E-IL | `work/camera_official_timing_il.txt` | AD70F2469945E2A28CD401E757D138B47FCEB5B5A23C7C1AC69707BA750CCEAB | `work/inspect_compass_il.ps1 -TypeFilter '^BOBGameData$\|^CameraFollow$' -MethodFilter '.' -OperandFilter 'DeltaTime5\|viewScale_divisor\|viewScale_maxDivisor'` |
| E-bounds | `work/camera_official_bounds_il.txt` | A1DE98194F0B037FCCA4C51185DD3638332FFF8F51D6CA0C80E73D62418A6392 | `work/inspect_compass_il.ps1 -TypeFilter '^GameCoreCenter$\|^PlayerBase$' -MethodFilter '^GetPlayerView$'` |
| E-native | `work/camera_scene_updateview.json` | 92D5E2402F99E4C41DD95DB4E9CD0F28F227BEE693C2E7F2B5618603D5CA6EA2 | `work/Invoke-NetworkIda.ps1 -Tool decompile -Database camera_scene_restored -Arguments @{addr='0xab0f4'}` |
| E-tests | `work/camera_continuity_verify_20261013.log` | 2E5C8E2C2A3F16204198650FFE8F857728B0E9495B01363BD18D649C4B449515 | Unity CLI `-batchmode -nographics -quit -projectPath E:/ballofball/unity_ball -executeMethod Ball.Editor.ProjectTools.Verify` |
| E-qcore-limit | `work/camera_qcore_gui_updateview.json`, `work/camera_runtime_updateview.json` | n/a | IDA `decompile` 0x1bee20；观察为失败，未获得算法 |
| E-device | `work/camera_continuity_device_final_20261013/report.json` | 1FBD5196F15117D7F9C5ED8FA721C029254C2F8A3EA9F9E2E8349BAC2D86A32F | 安装本轮 APK 后执行下方 ADB fixture 命令并 pull `files/CameraSmoke` |

E-imports 记录 qcore 53 项导入，含内存、文件、动态加载、pthread、信号相关函数；scene 样本查询同类系统导入。runtime qcore 的纯内存映像没有传统导入表，这属于样本形态限制。官方托管程序集 SHA-256 为 `1DBFC5162CD68E45E41D2DE179405923FC8EC28A1D40D58B13C9FDBBE1BCE970`；还原 scene 的 SHA-256 为 `7F3C4C5F8822B73C75398D539BA863EBE50E88D1094B4CE1C625713A9DBB17A8`。

**F-1**：severity=medium，status=validated，confidence=high，location=`WorldRenderer.Render`，evidence_ids=[E-tests,E-IL]。旧阈值不能区分普通移动与拓扑变化，存在瞬间写入视野的表现路径；新实现去除该路径，持续分离测试通过。视频每一次停顿的确切占比未量化。

**F-2**：severity=n/a_re，status=validated，confidence=high，location=`CameraFollow.Update2D / BOBGameData.UpdateTime / PlayerBase.GetPlayerView`，evidence_ids=[E-IL,E-bounds,E-native]。官方普通 2D 相机中心与逐帧平滑已取得实际 IL/native 证据，不能仅从 qcore 符号推出。

**F-3**：severity=n/a_re，status=validated，confidence=high，location=`CameraContinuitySmoke / WorldRenderer.Render`，evidence_ids=[E-tests,E-device]。自建相机在确定性多帧率回归及该手机实际 60Hz 渲染 fixture 中扩大视野连续，未裁出自有球并可平滑收缩；此结论不扩展到所有网络环境或玩家手动轨迹。

**P-1**：path_type=callflow。球的显示位置与半径 → 自有分身整体包围框（E-bounds/F-2）→ 框中点与 aspect 修正 extent → 官方普通非线性目标（E-IL/F-2）→ 每渲染帧 DeltaTime5 Lerp → 实际包含保险与复活例外 → 连续性回归（E-tests/F-1）。剩余边界：服务器到客户端位置的网络抖动、帧率压力与特殊官方模式不是本轮完整还原目标。

## 时间线与复现

2026-10-13：读取视频；检查旧相机；核对官方托管 IL；尝试 qcore 反编译并记录失败；转已还原 scene 取得 UpdateView 伪代码；替换临时 SmoothDamp 方案；修正旧短位移测试；完整回归通过；Android 构建通过并准备设备逐帧验证。

```powershell
& E:/unityhub_assets/2022.3.62f3c1/Editor/Unity.exe -batchmode -nographics -quit -projectPath E:/ballofball/unity_ball -executeMethod Ball.Editor.ProjectTools.Verify -logFile E:/ballofball/work/camera_continuity_recheck.log
& E:/unityhub_assets/2022.3.62f3c1/Editor/Unity.exe -batchmode -quit -projectPath E:/ballofball/unity_ball -executeMethod Ball.Editor.NetworkVerification.BuildAndroid -buildTarget Android -logFile E:/ballofball/work/camera_continuity_android_recheck.log
& E:/ballofball/tools/android/SDK/platform-tools/adb.exe -s a402ea77 shell am start -n org.cellgarden.offline/com.unity3d.player.UnityPlayerActivity --ez ballCameraSmoke true
```

实机场景结束后重新普通启动清除 `ballCameraSmoke` extra；它没有改变玩家设置。业务与房间服务保持运行。
