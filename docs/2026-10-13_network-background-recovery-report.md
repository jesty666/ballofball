# 联机后台恢复验证

本轮修复 Unity 联机应用切后台后继续保留旧房间 socket 的生命周期缺口。恢复时使用新票据、新会话和完整基线，清理持续移动、吐球和待发分身；观战恢复原目标和权限。此策略属于自建协议实现，不能扩大为官方 wire 行为结论。范围是自有 Unity 客户端与本机 Node/C# 服务，官方研究授权范围另见 [scope](../work/network_protocol_case/scope.md)。报告 flavor 为 null。

## Evidence

| ID | 类型及来源 | 观察 | 复现 |
|---|---|---|---|
| BG-E1 | 源码 `unity_ball/Assets/Ball/Runtime/Application/BallApplication.cs` | 后台清输入、释放 socket；前台重新请求票据、接收基线；记录观战目标 | `rg -n 'SuspendNetworkConnection\|ReconnectNetworkRoom' unity_ball/Assets/Ball/Runtime/Application/BallApplication.cs` |
| BG-E2 | 日志 `work/network_background_windows_smoke_20261013.log` | `BACKGROUND_RECOVERED old_session=1 new_session=2 stale_actions=0 device=False`；`SPECTATOR_RESUME PASSED target=6`；`APPLICATION_SMOKE PASSED processed=78` | 运行下方 Windows 命令 |
| BG-E3 | 日志 `work/network_background_server_verify_20261013.log` | 5 项 Node/房间集成通过，`BALL_NETWORK_SERVER_VERIFY PASS` | `& E:/ballofball/server/Verify.ps1` |
| BG-E4 | 日志 `work/network_background_windows_final_build_20261013.log` | `BALL_NETWORK_WINDOWS_BUILD PASSED` | Unity 批处理 `Ball.Editor.NetworkVerification.BuildWindows` |
| BG-E5 | 日志 `work/network_background_android_smoke_20261013.log` | 真机 `onPause` 后输出 `BALL_NETWORK_SUSPENDED version=1`，恢复为 `old_session=1 new_session=2 stale_actions=0 device=True`；辅助 socket 重建、观战恢复、`BALL_NETWORK_APPLICATION_SMOKE PASSED processed=91` | `& E:/ballofball/work/verify_network_background_android.ps1` |

## Findings

- BG-F1，design / validated / high，证据 BG-E1、BG-E2：新的 session generation 隔离旧 socket 和旧操作队列，Windows 实际房间恢复后未重放分身或持续喂球。
- BG-F2，design / validated / high，证据 BG-E1、BG-E2：观战恢复保留观察目标，并确认 `ControlledSlot=-1`；没有获得玩家控制权限。
- BG-F3，design / validated / high，证据 BG-E3：本轮客户端改动后的服务端权威、复制生命周期、状态窗口、房间清理与业务测试继续通过。
- BG-F4，design / validated / high，证据 BG-E5：Android 真机 HOME/恢复路径完成验证；系统暂停不会让旧输入、吐球或分身动作在新会话中重放。

## Path

BG-P1，callflow：`OnApplicationPause(true)` → 清 GameInput、记录观战目标、释放 RoomConnection（BG-E1 / BG-F1）→ `OnApplicationPause(false)` → 请求新 ticket → 接收并提交完整基线 → 新 session generation（BG-E1、BG-E2、BG-E5 / BG-F1）→ 恢复观战目标并确认无控制槽（BG-E2、BG-E5 / BG-F2）。

## 复现

```powershell
& E:/ballofball/server/Start-LocalServers.ps1
& E:/ballofball/unity_ball/Builds/NetworkWindows/CellGarden.exe -ballNetworkSmoke -screen-width 1600 -screen-height 720 -logFile E:/ballofball/work/network_background_windows_smoke_20261013.log
```

服务已经运行时只执行第二条命令。测试使用真实 UI/HTTP/WebSocket 与权威房间；Android 另有 `verify_network_background_android.ps1` 执行真实 HOME/恢复。公网 TLS、网络切换、可靠 UDP、双手机、长时间高分身负载及服务进程重启恢复仍未完成，完整联机目标保持进行中。
