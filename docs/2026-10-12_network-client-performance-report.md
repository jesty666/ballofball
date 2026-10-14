# 联机客户端状态复制优化与验收记录

日期：2026-10-12。范围：自建房间、共享 Unity 网络客户端、Windows 本机负载和单台 Android 的应用流程。官方逆向依据仍见[协议分析报告](2026-10-12_official-network-protocol-analysis-report.md)及[原始分析范围](../work/network_protocol_case/scope.md)。本文记录自建实现测量，没有新增官方协议结论。

客户端复制场景改为复用候选字典、排序列表和规范化序列化缓冲区，减少每次状态提交的分配；收到的变更记录仍克隆，全部验证通过才交换候选与已提交状态。修复彩豆同代次重新进入视野及颜色变化不触发静态渲染刷新。完整服务端回归、Unity 验证、Android 构建与真机业务/对局流程通过。50 个真实客户端两分钟保持约 25Hz，当前仍缺少真实房间 800 分身和弱网/手机帧时间专项验收。

## 改动与调用路径

- `unity_ball/Assets/Ball/Network/ReplicatedScene.cs`：双字典交换，复用排序/编码缓存，只对实际编码长度计算摘要；验证失败保留已提交场景。
- `server/tests/SceneLoadChecks.cs`：彩豆 AOI 回归、错误代次拒绝恢复、800 球状态处理基准。参考摘要使用独立的标准 Protobuf 编码与排序。
- `unity_ball/Assets/Ball/Editor/NetworkVerification.cs`：在 Unity 运行大场景缩小后的摘要验证、彩豆重新进入视野、坏 delta 原子拒绝及后续恢复检查。
- `server/load/Program.cs`：修正仓库根目录定位，启动隔离房间进程并驱动同一份 `RoomConnection` 源码；退出时清理客户端与房间进程。
- `NetworkApplicationSmoke.cs`：退出账号后检查新主页的“开始比赛”及已退出会话，替换过期的“单机大厅”文字判断。

P-1：真实房间 WebSocket → `RoomConnection` 后台解析 → Unity 主线程 `Pump` → `ReplicatedScene.Apply` 候选验证/摘要 → 字典交换/表现模型 → 提交确认。证据 E-2、E-4、E-5 支持 F-1、F-3。

## 测量结果

| 项目 | 原始 30 秒 | 优化后 30 秒 | 优化后 120 秒 |
|---|---:|---:|---:|
| 客户端 | 50 | 50 | 50 |
| 权威 tick/s | 25.022 | 25.020 | 24.999 |
| 输入执行结果 | 31267 | 31266 | 126666 |
| 输入拒绝结果 | 0 | 0 | 0 |
| 观察到的状态提交 | 36968 | 36706 | 149553 |
| 可见球峰值 | 58 | 58 | 58 |
| 可见吐球峰值 | 264 | 268 | 392 |
| 整个客户端进程分配字节 | 1724335520 | 530519544 | 2167519472 |
| 进程分配/观察到的提交 | 46644 | 14453 | 14493 |
| 50 客户端 Pump 循环 P95，ms | 7.881 | 7.461 | 6.526 |
| 50 客户端 Pump 循环 P99，ms | 23.359 | 23.374 | 12.000 |

30 秒对照按观察到的提交数归一后，整个客户端进程分配下降约 69.0%。分配包含网络收发、协议解析和负载驱动，不是单次 `Apply` 或手机每帧分配；Pump 循环包含 50 个客户端和统计。运行期间构建/测试负载不同，不能据此声称 P99 延迟显著改善。每次 1.5 秒主线程暂停消费及显式连接替换均恢复成功。

独立满场景基准：50 玩家、800 球、2850 彩豆、600 吐球，预生成增量，每次移动全部 1400 个动态实体。20 次预热后测量 160 次 `Apply`；完整回归中的 P95 为 1.998ms，分配 101556 字节/提交，基线 120122 字节。测量仅覆盖 Windows CoreCLR 客户端校验/投影，不包含消息生成、服务端模拟、网络、Unity 渲染或 Android。

真实房间负载中 `PlayerStartMass` 只影响 owner 0，其余玩家保持现有 100 初始质量，所以峰值 58 球，尚未达到 800 球；本文不修改离线玩法来人为提升测试结果。`committedStates` 统计每轮 Pump 后的 StateId 变化，可能少于 Pump 内实际应用次数。

## Evidence

| ID | 原始文件 | SHA-256 |
|---|---|---|
| E-1 | [原始 30 秒](../work/room_load_initial.json) | `838f8769c88cdd53dbc2a804d5b8bf4764f8d0f492bb0d051aaae58b48381662` |
| E-2 | [优化后 30 秒](../work/room_load_client_buffers.json) | `ab0772c81da5750235dc22d5603b46f332be9a7f4c64dd5120b4f8b2175f0240` |
| E-3 | [优化后 120 秒](../work/room_load_client_buffers_120s.json) | `2487fe8a370b6b91de35142455fdf24ecaa1a8706b472e4674861216dc90a02f` |
| E-4 | [完整回归日志](../work/network_client_buffers_server_verify.log) | `37315647d812b6fab5f19e1103c277c18b1feab3e43e182440c8f12ba4966089` |
| E-5 | [Unity/Android 构建日志](../work/unity_network_android_client_buffers_v3.log) | `06b0c0e66ef134cb892fbf70fefafce4280d26ae2f93b657764bd109bf49dabb` |
| E-6 | [真机通过标记](../work/network_android_client_buffers_smoke.log) | `b4c204d4b7742bfd9b561b706b660d932de5ffb7a7eff100b7e4aa05dd90669f` |

## Findings

- F-1，validated，confidence high，E-1/E-2：复用缓存后进程分配/观察到的提交减少约 69.0%，40ms 权威步长与协议保持。位置：`ReplicatedScene.Apply/Hash`。
- F-2，validated，confidence high，E-4/E-5：同代次彩豆重新进入 AOI 会使静态食物渲染失效；坏摘要/错误代次拒绝后后续有效状态仍能提交。位置：`ReplicatedScene.Project`。
- F-3，validated，confidence high，E-3/E-6：50 客户端两分钟负载及单台 Android 应用流程通过；不能推广到生产容量或公网弱网。真机标记 `BALL_NETWORK_APPLICATION_SMOKE PASSED processed=78`。

## 复现与产物

在 `E:/ballofball` 的 PowerShell 执行。负载测试需要先构建房间，使用随机 localhost 端口/临时票据密钥，报告不包含密钥。

```powershell
& E:/ballofball/server/Verify.ps1
& E:/ballofball/tools/dotnet/dotnet.exe run --project server/load/Ball.RoomLoad.csproj -c Release -- 120 50 E:/ballofball/work/room_load_recheck.json
& E:/unityhub_assets/2022.3.62f3c1/Editor/Unity.exe -batchmode -quit -projectPath E:/ballofball/unity_ball -executeMethod Ball.Editor.NetworkVerification.BuildAndroid -logFile E:/ballofball/work/unity_network_recheck.log
```

真机验证先运行 `server/Start-LocalServers.ps1`，安装 APK 并映射本机端口；开发烟测会创建临时测试账号/房间并驱动真实 UI，结束后退出测试会话。

```powershell
& E:/ballofball/server/Start-LocalServers.ps1
$taskAdb='C:/Users/Administrator/AppData/Local/Android/Sdk/platform-tools/adb.exe'
& $taskAdb -s a402ea77 install -r E:/ballofball/unity_ball/Builds/Android/CellGardenNetwork.apk
& $taskAdb -s a402ea77 reverse tcp:7080 tcp:7080
& $taskAdb -s a402ea77 reverse tcp:7081 tcp:7081
& $taskAdb -s a402ea77 shell am force-stop org.cellgarden.offline
& $taskAdb -s a402ea77 shell am start -n org.cellgarden.offline/com.unity3d.player.UnityPlayerActivity --ez ballNetworkSmoke true
& $taskAdb -s a402ea77 logcat -d -s Unity
```

APK：`unity_ball/Builds/Android/CellGardenNetwork.apk`，61201662 字节，SHA-256 `9e703856d5f5b67416e71bb3c3291fa53fe1cbfbdb4470bd957fd363700995df`。构建日志的 totalSize 是构建报告统计量，不是压缩 APK 文件大小。截图：[主页](../work/home_device_client_buffers.png)、[真机流程](../work/network_android_client_buffers_smoke/)。

## 下一轮验收

真实房间高分身负载、受控延迟/抖动/断网、Android 帧时间与 GC、后台恢复和双设备同步仍需落实。两分钟 Windows 测试不覆盖持续运行数小时、Linux 生产容量、HTTPS/WSS、可靠 UDP、房间重启恢复。完整联机目标继续进行。
