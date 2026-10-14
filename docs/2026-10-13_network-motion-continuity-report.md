# 联机移动与实体生命周期连续性验证

日期：2026-10-13。本轮范围是自建 Unity 客户端的表现插值、实体进出 AOI 和删除/槽位复用，以及现有联机流程回归。没有新增官方 SO 逆向结论；官方协议证据仍见[官方协议报告](2026-10-12_official-network-protocol-analysis-report.md)。完整联机目标继续进行。

## 结果与实现

球体和吐球以同一生命代次重新进入 AOI 时，旧实现仅按数组槽中的代次选择插值起点，会从隐藏前的位置插向新位置。新增回归在修改客户端前实际失败，记录为 `AOI body reentry interpolated from hidden position`。吐球采用同样的旧代次判断，但这条历史日志因先失败于球体，没有执行到吐球断言。修复后，连续可见且代次相同才保留历史；新进入、重新进入、槽位复用和替换基线从当前权威位置显示。

另一处是接收更新后重新开始插值的起点。现在 Unity 向 `RoomConnection.Pump` 传入旧显示时间线的 alpha；收到首条场景消息时保存旧时间线上当前应显示的位置，所有消息逐条验证并提交后，再将仍连续可见的实体的表现历史接到这个位置。权威目标、质量、实体存在性、canonical hash 和逐条提交确认仍来自服务器。缓存只影响表现数组的 `Previous`。

例如旧状态从 X=10 移向 X=14，alpha=0.25 时显示 X=11；同一次 Pump 收到 X=18、22、26 三条连续状态后，下一段从 X=11 插到 X=26。退出后重新进入、被吃、新分身/吐球、生命代次变化及替换基线均不会借用旧生命的显示点。没有场景消息的 Pump 不扫描表现缓冲；有更新时只处理球体、动态吐球和刺，不为静态彩豆复制插值历史。缓冲首次使用后复用。

修改位置：

- [ReplicatedScene](../unity_ball/Assets/Ball/Network/ReplicatedScene.cs)：AOI 连续性判断，`BeginPresentationFrame` / `EndPresentationFrame`，代次与基线隔离。
- [RoomConnection](../unity_ball/Assets/Ball/Network/RoomConnection.cs)：每次 Pump 只保存一次旧显示点，逐条提交后接续表现历史。
- [BallApplication](../unity_ball/Assets/Ball/Runtime/Application/BallApplication.cs)：传入当前插值 alpha，延续现有跨度适应和渲染流程。
- [SceneLoadChecks](../server/tests/SceneLoadChecks.cs)、[Unity 构建检查](../unity_ball/Assets/Ball/Editor/NetworkVerification.cs)：确定性生命周期与突发更新检查。
- [负载程序](../server/load/Program.cs)：桌面负载客户端采用同一 Pump 插值入口，逐次检查连续生命的自有分身起点。

## 验证范围

| 检查 | 结果与边界 |
|---|---|
| 修改前回归 | 球体同代次 AOI 再入失败；历史日志 E-1 |
| 生命周期/插值回归 | 球、吐球、刺同代次再入；正常移动；突发更新；空闲帧；坏摘要原子拒绝；同批隐藏再入；代次复用；真实删除；新分身/吐球；基线替换和 canonical hash 均通过 |
| 实际 Pump 队列 | 通过真实 `RoomConnection.Pump(.25f)` 消费三条确定性 delta，显示起点为 X=11，权威目标 X=26，确认顺序为 2/3/4/5；这是反射注入接收队列的检查，不是实际 TCP 乱序实验 |
| 表现缓冲分配 | 预热后 1000 次 Begin/End 的线程分配增量为 0；不包括 Protobuf 解析、ACK 和首次缓冲创建 |
| 完整服务端回归 | `BALL_NETWORK_SERVER_VERIFY PASS`，Node 4 项集成测试通过，现有输入、业务、观战和重连检查通过 |
| Unity 构建 | Windows 与 Android ARM64 IL2CPP 构建通过；均包含 `BALL_NETWORK_PRESENTATION PASSED` |
| 实际应用流程 | Windows 与 Android 都通过 `processed=79`，包含账号、在线列表、房间、对局、设置、重连、观战和匹配流程 |
| 49 桌面 + 1 手机 | 55.228 秒通过，56952 条输入处理、0 拒绝、66813 次提交；重基线和重连成功 |
| 有序 TCP 延迟/积压 | 50 客户端、40.015 秒通过，权威 24.991Hz，41814 条输入处理、0 拒绝、48938 次提交；99550 次自有分身连续性检查通过，停止/吐球释放、排队分身动作、重基线和重连成功 |

TCP 代理每方向延迟 40～100ms，上行在 6～6.8 秒暂存，下行在 12～13.6 秒暂存；另含 1.5 秒客户端暂停消费和一次主动断线重连。它保持字节顺序，不模拟 UDP 丢包或独立公网。

固定编码 fixture 仍为 800 球、2850 彩豆、600 吐球，180 次更新，20 次预热，160 次测量。数据 SHA-256 仍是 `3CDA7DBE80987D5FE0AF14497A1189FB2EA6542CE95C6DBDDCBC9B63015E8163`。E-2 中 decoded Apply 为 712 B/提交、P95 1.286ms，ParseFrom + Apply 为 135021 B/提交、P95 2.511ms。这项固定包基准没有调用表现 Begin/End，不能用它证明新表现路径的 CPU 成本。

## Android 采样

设备为 Xiaomi 22081212C，2712×1220，Vulkan，开发 APK，通过 ADB reverse 连接本机权威房间。手机真实应用采样 30.003 秒、1814 帧：

| 指标 | 本轮样本 |
|---|---:|
| 帧间隔 P95 / P99 | 18.428 / 18.981ms |
| 网络 Pump P95 / P99 | 1.575 / 1.704ms |
| 渲染提交 P95 / P99 | 0.936 / 1.105ms |
| 应用更新 P95 / P99 | 2.507 / 2.790ms |
| 有效分配平均 | 13962.57 B/帧 |
| GC 计数差值 | 56 |
| AOI 球 / 吐球峰值 | 75 / 296 |
| 实际绘制带皮肤球峰值 | 41 |

采样中的实际 FPS 均值约 60.46；帧间隔包含帧节奏，渲染提交不含 GPU 执行。采样轨迹和 payload 与上一轮不同，不能以差值百分比归因于本轮修复。手机画面不代表持续 800 球渲染，单张截图也不能证明运动连续性；连续性结论来自确定性检查和弱网负载的逐次检查。

## Evidence → Finding → Path

以下证据编号只用于本报告，文件均位于项目根目录下。

| ID | 文件 | SHA-256 |
|---|---|---|
| E-1 | `work/network_motion_before.log` | `0B0032037DBA1D137DADD788E6BE7E32E5BF6951B209B6486AA2C8141E53BB8B` |
| E-2 | `work/network_motion_verify.log` | `DEBF415CF95B4E364F1B1CBA334A408CD2BBC689C100FAE6D4C1127FF9C0F513` |
| E-3 | `work/network_motion_windows_build.log` | `7FA12A52C06E1FDBC2ECCF8F6D6E9D578D598553D3356E8CF4D5AA6BD0C3BAEF` |
| E-4 | `work/network_motion_android_build.log` | `75B66D6F31F25E2723C3786FA09A9DD263FD7AB3F13FDBAA349576223498BB75` |
| E-5 | `work/network_motion_windows_smoke.log` | `D647CDC9382DE2D40E4CA3A5F1C7532C365800D32F51B6FF5F51DE8F1CFC9D6A` |
| E-6 | `work/network_motion_android_smoke.log` | `5C1E37E758CD7B71B964F073E6572207A717841BB7B504BBE0829771027BCE18` |
| E-7 | `work/room_android_profile_motion.json` | `E2C2A13349CCE126EA9F988038F341F60EFC16DD54B62ADCD39275557E711C5E` |
| E-8 | `work/room_android_profile_motion_mobile.json` | `E00FB312F127FCC8B7284A0D50F205C10E5AA3B7E0AF680F8B7C8EE602605623` |
| E-9 | `work/room_android_profile_motion_mobile.png` | `257C4DB50408190B4505376EE89026E409F1A8D6B53612B08FC9A4E0D31D1DEE` |
| E-10 | `work/room_weak_motion_50.json` | `022B1D5E7A27393630BB0806D1B00E0079A712E0B6F7E5F997C8E2F17CE04C55` |

**F-1，validated**：同代次球体 AOI 再入存在旧位置插值问题，已修复；依据 E-1/E-2。修复后吐球、刺及生命周期相关路径也通过相应检查。

**F-2，validated**：新表现路径在突发提交、正常连续生命以及有序 TCP 暂存/恢复下保持起点连续；依据 E-2/E-10。没有假定新分身、槽位复用或新基线属于同一段连续运动。

**F-3，validated，范围有限**：构建、已覆盖业务流程和本机真实手机对局通过；依据 E-3～E-9。不代表公网、多手机、所有 Android 设备或持续高实体容量已验收。

**P-1**：旧显示时间线 alpha → Pump 收到首条完整场景消息 → 保存动态实体显示点 → 逐条验证 candidate/hash → 更新权威投影并按生命/可见性隔离历史 → 逐条 ACK → 连续实体接回显示点 → 使用现有跨度适应渲染。基线替换清除旧显示捕获。

**P-2**：真实权威房间 → 50 个共享客户端 → 代理延迟/上下行暂存 → 显示时间线更新 → 自有分身位置逐次比较 → 动作与提交计数、恢复结果写入 JSON。

## 复现与交付

需要本机 .NET SDK、Unity 2022.3.62f3c1 和现有 Android 工具链。手机检查需要设备 `a402ea77`。E-1 为修改前归档，当前源码执行的是修复后回归。

```powershell
Set-Location E:/ballofball
& E:/ballofball/server/Verify.ps1
& E:/ballofball/tools/dotnet/dotnet.exe run --project server/load/Ball.RoomLoad.csproj -c Release -- 40 50 E:/ballofball/work/room_weak_motion_recheck.json weak
& E:/ballofball/tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 55 50 E:/ballofball/work/room_motion_mobile_recheck.json mobile 1000
```

运行完整 Verify 若遇到现有服务锁定 DLL，先执行 `server/Stop-LocalServers.ps1`，结束后通过 `server/Start-LocalServers.ps1` 恢复。Unity 构建入口为 `Ball.Editor.NetworkVerification.BuildWindows/BuildAndroid`；应用流程使用开发参数 `-ballNetworkSmoke` 或 Android extra `ballNetworkSmoke=true`。采样参数使用后已在手机上显式关闭，恢复普通主页。本机 7080/7081 服务保持可用。

最新 APK 为 `unity_ball/Builds/Android/CellGardenNetwork.apk`，已安装并用于 E-6～E-9，61237770 字节，SHA-256：

`71179E8366116BB54D1EBCAB918DB985CA0D81A25BC0941FC1451957F85E9AF3`

源码身份：

| 文件 | SHA-256 |
|---|---|
| `ReplicatedScene.cs` | `B88321A885F67FCC34AD938CE7817AA15F989D0B289ED0B4DF91008BCDCDBD49` |
| `RoomConnection.cs` | `C991BE1C59DBF614A7F4112710B882F96B3055C0B5E8CA17B5400EBF2AB3AC30` |
| `BallApplication.cs` | `50C9C0D179A3D01E244014E3CF378D785D67F04416BD78B9930DD686DBCF02B9` |
| `SceneLoadChecks.cs` | `683071313FE6AF164E0C71BDED4FADAF4138AC28A22416A2D4FCF3964D144C6F` |
| `server/load/Program.cs` | `9337B588044553843EED79E00724815A4380D2EAD25A735B8FF7221041C9167D` |

后续仍需处理 Protobuf 解析与摘要成本、持续高分身/吐球表现、后台恢复、公网和独立多设备同步、长时间稳定性及生产部署。TLS、可靠 UDP 和生产 Linux 容量尚未验收，本轮不构成完整目标完成。

## 本轮追加：受控者短窗口预测

为降低输入到画面响应的等待，网络表现层新增 `NetworkPrediction`。它只对当前 `ControlledSlot` 的球做最多 100ms 的显示外推，速度曲线复用 `MatchSimulation.MoveBodies` 的半径公式；收到新的权威 `StateId`、进入重连/基线、停轮盘、喂球或分身时立即清零。预测不修改 `ReplicatedScene`，不生成吞噬、质量、分身或吐球结果，因此服务端仍是唯一裁决者。

### Evidence → Finding → Path

- E-11：`work/network_prediction_windows_build_final_20261013.log` 输出 `BALL_NETWORK_PREDICTION PASSED max_age=0.1` 和 `BALL_NETWORK_WINDOWS_BUILD PASSED`。
- E-12：`work/network_prediction_server_verify_final_20261013.log` 输出 `BALL_NETWORK_SERVER_VERIFY PASS`，共享 protobuf/客户端和 5 项房间测试通过。
- F-4，validated：预测年龄、位移上限、权威 state 重置、喂球禁用均通过确定性检查；依据 E-11。
- P-3：输入命令 → `NetworkPrediction.SetCommand` → 渲染帧短外推 → 权威 `StateId` 到达后清零 → `ReplicatedScene` 继续作为最终状态，依据 E-11/E-12。

该改动已经编入 Windows 构建，但尚未完成加入预测后的 Android 长时间高分身帧时间对照，也没有把预测扩大到敌球或任何碰撞结果。

本轮 Android ARM64 构建和真机联机烟测随后完成：构建日志 `work/network_prediction_android_build_20261013.log` 输出 `BALL_NETWORK_PREDICTION PASSED`、`BALL_NETWORK_ANDROID_BUILD PASSED`；`work/network_background_android_smoke_20261013.log` 输出 `BALL_NETWORK_ANDROID_BACKGROUND_VERIFY PASS`、`BALL_NETWORK_APPLICATION_SMOKE PASSED processed=89`。短样本记录 `fps=55.0`、帧间隔 P95 16.53ms、渲染提交 P95 0.463ms；该样本包含后台恢复和 UI/观战流程，不是持续高分身基准。
