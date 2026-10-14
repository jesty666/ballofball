# 小分身速度原生核对与修正

日期：2026-10-13。范围沿用 [scope](../work/network_protocol_case/scope.md) 的用户提供 APK、SO、工程和 ADB 设备授权；普通逆向报告，flavor=null。本轮只修改移动速度上限及网络预测，未修改相机、分身弹射、吐球或交叉吐球。

## 结论

官方普通速度是 `min(9, 1 + 13 / (radius + 1))`，当前 Unity 错写成 `1 + min(9, 13 / (radius + 1))`。最小球因此达到 10，超过官方的 9；先前声称已有公式完全一致的记录不准确。已修正模拟与网络预测，原生代码回放、编辑器完整回归、Android 构建通过，APK 已覆盖安装并正常启动。

影响范围是质量低于约 5.729 的小球。质量 10 以上的普通曲线不受这个括号错误影响。用户视频无法直接给出小球实际质量、房间倍率和分身初速度，因此本报告不把视频全部速度差归因于上限错误，也不承诺所有小分身与大球同速。官方本身允许明显的大小球速度差。

## 官方依据

1. `demo_godot/hot_cache/qcore_mechanics.asm` 中 `LibCore::BallMove::SetScore`（0x1b5c28）：0x1b5c60 求 `13/(radius+1)`，0x1b5c64 先加 1，0x1b5c68～0x1b5ca0 与 9 比较取小值，最后乘 `[0x70]` 的倍率。
2. 本轮重新打开已还原 `work/libscene_network_restored.so.i64`，实际反编译主场景 `FixedScene::BallPlayer::SetMaxSpeed`（0xb1758）。它读取玩家 A/B，计算 `A/(pow(radius,B)+1)`，先封顶 8 再加 1；A=13、B=1 时与 qcore 上限 9 等价。`Move`（0xb17b0）另乘玩家 SpeedCoe，含草丛等特殊分支，不应将其与普通曲线混为一谈。
3. `FixedScene::Player::Update`（0xaa66c）每球调用两次半步 `Move`；普通速度响应为 `velocity += (desired * speed - velocity) * .1`。自建模拟的两半步节拍已符合这条普通路径，无需调整全体移动速度。

IDA 导入查询记录 53 项，含 malloc/free、memcpy/memmove、mmap、文件函数和动态加载等系统边界。导出符号来自 scene names 查询及既有 ELF 符号表。旧 camera session worker 不可达，本轮使用技能 open.ps1 新建 `speed_scene_20261013`，未以旧会话失败结果当作反编译证据。

## 原生执行与工程对照

`work/speed_native_replay_20261013.py` 使用现有 Unicorn 回放框架，真实执行 ARM64 `SetMaxSpeed`、`RawPow`、`RawSqrt` 和 `Move`。普通玩家 A=13/B=1/SpeedCoe=1，无草丛加速、兄弟碰撞、豆或敌人；8 档体重分别使用初速度 0 和 50，共 16 条 48 tick 轨迹。位置、半径和目标是显式测试输入，半径按现有质量换算供应；它不是官方联网实测。

| 质量 | 原生普通最高速度 | 修正前 Unity 速度 |
|---|---:|---:|
| 1 | 9 | 10 |
| 2 | 9 | 9.761670 |
| 5 | 9 | 9.125000 |
| 10 | 8.407479 | 8.407477 |
| 30 | 6.943035 | 6.943036 |
| 100 | 5.213030 | 5.213030 |
| 1000 | 2.735113 | 2.735114 |
| 30000 | 1.356177 | 1.356178 |

这里是稳定普通移动速度，不能作为刚分身的弹射速度硬限制。初速度 50 的轨迹依照官方惯性衰减，仍可暂时超过 9，本轮没有人为截掉分身惯性。

独立 .NET 比较程序直接使用当前 `Ball.Domain`，将上述 16 条轨迹前 24 tick 与原生输出逐点对照，共 384 样本：最大位置误差 0.00051116943，最大速度误差 0.00021648407。比较在第 25 tick 自建自然减重前停止，避免将未执行的减重混进移动积分验证。额外验证一个质量 1000 的大球与质量 1 的小球共用目标：速度比 3.2905395，符合原生 `9/2.735113`；50ms 网络预测的小球前移为 0.45。

初次回放使用距球 900 单位的目标，Q20 归一化倒数截断放大了与浮点工程的差异。最终改为地图内距球 50 单位的目标，保持全速条件且更符合实际范围；比较容差没有放宽。未将该首次测量差异当作游戏参数错误。

## 修改与验证

- `Assets/Ball/Domain/MatchSimulation.cs`：完整曲线封顶 9。该源文件也是自建房间服务的共享模拟实现。
- `Assets/Ball/Network/NetworkPrediction.cs`：相同上限，避免展示预测仍使用旧的 10。
- `GameplayRegression.cs`：8 档原生独立速度样本、首 tick 速度与位移、最小球上限、转向及模拟回归。
- `NetworkVerification.cs`：最小球预测位移检查。
- `QCORE_CALL_CHAIN.md`：纠正先前“公式已一致”的文字。

完整 `Ball.Editor.ProjectTools.Verify` 返回 0，`BALL_GAMEPLAY_REGRESSION PASSED`、`BALL_VERIFY PASSED`。Android ARM64 IL2CPP 构建返回 0，`BALL_NETWORK_ANDROID_BUILD PASSED`，预测专项通过。房间服务使用隔离输出构建，0 警告 0 错误。

手机 a402ea77 已安装本轮 APK 并正常启动，PID 31280，启动日志显示 target=90。这验证安装和启动，不等同于手机上完成 384 点速度采样或帧率压力测试。现有联机房间服务未停止，仍运行原先已加载的 DLL；新版共享模拟需要服务下一次重启才生效。APK 本地模拟与客户端预测已更新。

## Evidence → Finding → Path

所有 SHA-256 见 [manifest](../work/speed_manifest_20261013.json)。以下路径均相对 `E:/ballofball`。

| ID | source_ref / artifact_path | content_hash | repro_command |
|---|---|---|---|
| E-imports | `work/speed_scene_imports_20261013.json` | manifest SHA-256 | `work/Invoke-NetworkIda.ps1 -Tool entity_query -Database speed_scene_20261013 -Arguments @{queries=@{kind='imports';count=100}}` |
| E-native | `work/speed_scene_setmax_20261013.json`, `work/speed_scene_move_20261013.json`, `work/speed_scene_player_update_20261013.json` | manifest SHA-256 / update n/a | IDA decompile 0xb1758、0xb17b0、0xaa66c |
| E-qcore | `demo_godot/hot_cache/qcore_mechanics.asm` | n/a：既有抽取证据，本轮核对指令 | `Get-Content demo_godot/hot_cache/qcore_mechanics.asm \| Select-Object -Skip 2784 -First 40` |
| E-replay | `work/speed_native_replay_20261013.json` | manifest SHA-256 | 下方 Python 命令 |
| E-compare | `work/speed_validation_20261013/Program.cs` 与控制台 PASS | n/a：可重复运行检查 | 下方 .NET 命令 |
| E-build | `work/speed_verify_20261013.log`, `work/speed_android_20261013.log`, APK | manifest SHA-256 | Unity Verify / BuildAndroid |

F-1：severity=medium，status=validated，confidence=high，location=`MatchSimulation.MoveBodies / NetworkPrediction.Offset`，evidence_ids=[E-native,E-qcore,E-replay,E-compare]。括号错误使最小球稳定速度偏高最多约 11.1%；已修正。

F-2：severity=n/a_re，status=validated，confidence=high，location=`FixedScene::BallPlayer::Move / Player::Update`，evidence_ids=[E-native,E-replay,E-compare]。普通大小球速度差和两半步惯性存在于原生实现。结论限于明确列出的普通参数，不包含所有官方模式及服务器属性。

P-1：path_type=callflow。质量 → 半径 → SetMaxSpeed 半径曲线及上限（E-native/F-1）→ 共享目标与普通 steering → 两次半步 Move（E-native/F-2）→ 384 点工程对照（E-compare）→ 模拟及预测修正 → 构建与安装（E-build）。

时间线：2026-10-13 读取用户视频抽帧与现有代码；复核 qcore 指令；重新打开 scene 库并记录导入、原生速度及 Move；执行 16 条原生轨迹；修正公式及先前记录；完整回归；384 点比较；Android 构建、覆盖安装与正常启动。原视频质量不足以还原精确质量/速度，不作额外猜测。

## 复现

```powershell
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/speed_native_replay_20261013.py
& E:/ballofball/tools/dotnet/dotnet.exe run --project E:/ballofball/work/speed_validation_20261013/SpeedValidation.csproj -c Release --artifacts-path E:/ballofball/work/speed_server_artifacts_20261013 -- E:/ballofball/work/speed_native_replay_20261013.json
& E:/unityhub_assets/2022.3.62f3c1/Editor/Unity.exe -batchmode -nographics -quit -projectPath E:/ballofball/unity_ball -executeMethod Ball.Editor.ProjectTools.Verify -logFile E:/ballofball/work/speed_verify_recheck.log
```

APK：[CellGardenNetwork.apk](../unity_ball/Builds/Android/CellGardenNetwork.apk)。原生回放输出：[speed_native_replay_20261013.json](../work/speed_native_replay_20261013.json)。

## 21:00 现状复核

本次恢复任务后确认速度修正已在源码中，因此没有重复修改速度或调整相机。重新执行上述原生回放与 .NET 对照：16 条原生轨迹 PASS，384 个采样点 PASS，最大位置误差 0.00051116943、最大速度误差 0.00021648407，大小球速度比 3.2905395。回放 JSON 的 SHA-256 仍为 FC5FD861B6E3876BB093A2306C216188C174B5F2B5E0F7731667E09BA1DFF11E。

E-current-server：通过现有 Mono.Cecil 脚本读取 `server/room/bin/Release/net10.0/Ball.Domain.dll` 的 `MatchSimulation.MoveBodies`，IL_002a～IL_0048 显示常数 9、1、13，先执行除法和加法，再调用 Math.Min；该 DLL SHA-256 为 B9DEDE7DD9A20802EA8ED068DDB4AC9CFB9BEDD71AA142127B41FD41C670E5A7。文件修改时间 19:39:45 早于监听 7081 的房间进程 PID 28496 启动时间 20:29:53。因此前文“运行中的房间服务仍为旧版”是首次构建时的历史状态，当前服务已在后续工作中更新，无需再次重启。

E-current-device：ADB 从设备 a402ea77 的 `org.cellgarden.offline` 安装路径拉回 base.apk 到 `work/speed_installed_recheck_20261013.apk`，SHA-256 为 32D2341DAD6BDA593611EA07DD0D55B9483C0037887B4B67E88D7B5ADF1EE31A，与当前电脑上的 CellGardenNetwork.apk 相同。该包是后续网络工作生成的新版，不能再用前文首次速度构建的 APK 哈希识别它。此检查证明安装版本一致，并非新的手机速度实测。

本次 IDA 查询返回旧 speed_scene_20261013 worker 不可达，未将失败响应作为新反编译证据；结论依赖前文保存的反编译、既有导入证据和本次实际 ARM64 执行。F-1 的修正仍有效；F-2 的边界仍是普通 A=13/B=1/SpeedCoe=1 路径。视频没有提供准确质量及模式倍率，不能把全部可见速度差都归因于原先最多约 11.1% 的上限错误。

## 最新用户请求复核

用户本轮仅要求核对小分身移动速度，其他已修复的玩法保持现状。交接摘要中的联机优化不属于本轮任务。当前 `MatchSimulation.MoveBodies` 与 `NetworkPrediction.Offset` 都已使用 `min(9, 1 + 13/(radius+1))`，本轮没有重复调整速度参数。

E-current-imports：技能 `start.ps1` 返回 `OK:68:reuse`。13337 supervisor 的 `idb_list` 只列出 13338 GUI 上的桌面 `arm64-v8a/libqcore.so.i64`，session_id 为空；带空 database 的 supervisor 查询失败。因此转向已枚举的 13338 GUI MCP，成功执行 `survey_binary(detail_level='minimal')` 与 `entity_query(queries={kind:'imports',count:100})`。样本 SHA-256 为 `f363829385a67cdab4b99bcceee750359870fd712cb603e4b727f8fbb52b460a`，53 项导入，内存类含 malloc/calloc/free/memcpy/memmove/mmap/munmap，文件类含 fopen/fread/fwrite/fclose，动态链接类含 dlopen/dlsym/dlclose，线程类含 pthread_mutex_lock/unlock。GUI IDB 只有 269 个已定义函数，不能把这次概况当作完整解密后的 qcore 分析。content_hash=n/a：本轮 RPC 返回值；来源为 `http://127.0.0.1:13338/mcp` 的上述查询，协议为 JSON-RPC `tools/call`。

E-current-replay：复跑 `speed_native_replay_20261013.py`，16 条原生轨迹 PASS；复跑 `SpeedValidation.csproj`，384 点 PASS，最大位置误差 `0.00051116943`、最大速度误差 `0.00021648407`，质量 1/1000 的速度比 `3.2905395`。命令沿用本文“复现”节。该测试验证普通无碰撞路径与合成参数，不覆盖服务器下发的全部模式属性、同胞碰撞或视频中的准确质量。

E-latest-device：ADB 查询 `org.cellgarden.offline` 的 base.apk，并在设备执行 `sha256sum`。设备包与电脑当前 `CellGardenNetwork.apk` SHA-256 均为 `4449F3594E4D1E5BC3DAE3CFB0C41AD35438AB7B97CAF5D65BF979B48AB16435`；电脑包修改时间为 2026-10-13 21:33:28，大小 61375533 字节。这是版本一致性核对，不是新的手机速度实测。

F-current：severity=n/a_re，status=validated，confidence=high，location=`MatchSimulation.MoveBodies / NetworkPrediction.Offset`，evidence_ids=[E-current-replay,E-latest-device,E-native,E-qcore]。已修正的最小球上限仍有效，本轮普通无碰撞路径未发现新的速度超标；不得扩大为“视频中的所有移动差异均已证明正确”。

P-current：path_type=callflow。当前共享模拟及客户端预测公式 → 原生 ARM64 回放 → 384 点工程对照 → 设备安装包版本核对。时间线：核对当前源码和既有视频抽帧，复跑原生回放及对照，查询 GUI IDA 概况/导入边界，核对 APK，补记本节；本轮没有重新构建 APK或更改其他玩法。

GUI 补充查询：`decompile(addr='0x1b5c28')` 返回 `code=null`、`Decompilation failed at 0x1b5c28`。这份桌面 IDB 未提供新的 SetScore 伪代码；本轮公式结论继续依赖已保存的还原后 qcore 汇编、scene 伪代码与本轮成功执行的 ARM64 回放，不将失败响应当作公式证据。

## 2026-10-14 分身速度复核

用户视频中看到的“大球分身后小球明显更快”，与官方的两段式速度模型一致，不足以证明当前实现超速：

- `libqcore.so::BallPlayer::Break` 写入子球初速度 `direction * (5 * childRadius + 35)`；Unity 的 `((child.Radius + 7) * 5)` 与该表达式完全相同。
- `libqcore.so::BallPlayer::Move` 每个 40ms 更新拆成两个 20ms 半步，速度按 `v += (desired * speed - v) * 0.1` 回落；Unity 的 `MoveBodies` 保持相同节拍和系数。
- 普通稳态速度仍是 `min(9, 1 + 13/(radius+1))`。因此小质量球的稳态速度高于大球，且分身后的短窗口还会保留弹射惯性。

本轮重新执行 `speed_native_replay_20261013.py` 和 `SpeedValidation.csproj`：16 条原生普通移动轨迹、384 个位置/速度样本均通过，最大位置误差 `0.00051116943`、最大速度误差 `0.00021648407`；Unity 完整 `Ball.Editor.ProjectTools.Verify` 也通过。当前没有证据支持降低分身初速度或再加一层速度上限；这样做会直接偏离官方 `Break` 行为。

本轮未修改源码、未重新构建 APK。若设备上仍表现为持续高速而不是分身后短暂高速，应记录同一球的质量、分身后前 1 秒位置/速度以及是否处于联网模式，再区分官方弹射惯性、网络显示预测（`NetworkPrediction.Offset`）或相机跟随造成的视觉放大。
