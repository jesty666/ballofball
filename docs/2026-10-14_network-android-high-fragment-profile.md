# Android 高分身 UDP 联机验收

日期：2026-10-14。

本轮使用最新 Android ARM64 开发包，在局域网 `192.168.110.24` 上运行 50 席位团战房间：49 个桌面客户端 + 1 台 `a402ea77` 真机，权威房间初始质量 `16000`，持续 55 秒，UDP、`latest_state`、紧凑增量和 timed datagram 均开启。手机实际运行 `org.cellgarden.offline` 的 Unity 网络 profile。

## 结果

| 指标 | 结果 |
|---|---:|
| 总体验收 | PASS |
| 权威 tick | 25.013 Hz |
| 桌面已处理输入 | 56,210 |
| 桌面状态提交 | 67,056 |
| 桌面峰值可见球 | 283 |
| 手机帧率 | 60.470 FPS |
| 手机帧间隔 P95 | 17.79 ms |
| 手机网络 Pump P95 | 0.93 ms |
| 手机渲染提交 P95 | 0.76 ms |
| 手机峰值可见球 | 82 |
| 手机峰值移动吐球 | 179 |
| 手机 GC 次数 | 29 |
| 手机托管分配均值 | 17,840.9 B/frame |
| UDP 重传 | 247 |
| UDP 接收分片 | 291（手机 7） |
| 手机最新状态消息 | 876（主动压缩 33） |
| 手机 timed datagram 回显 | 1,890，平滑 RTT 7 ms |

报告文件：`work/room_android_profile_20261014_high_fragment_udp.json`、`work/room_android_profile_20261014_high_fragment_udp_mobile.json`，真机截图为 `work/room_android_profile_20261014_high_fragment_udp_mobile.png`。

## 修复的测试隔离问题

`server/load/Program.cs` 之前让临时房间宿主使用默认 checkpoint 目录。若目录中已有 `LOAD` 快照，新的压力规格会被房间宿主按设计拒绝为 409。现在每次负载运行创建独立的临时 `BALL_CHECKPOINT_DIR`，进程结束后清理，不会读取或修改正式本地房间 checkpoint。

## 复现

```powershell
& E:/ballofball/tools/dotnet/dotnet.exe build E:/ballofball/server/load/Ball.RoomLoad.csproj -c Release
& E:/ballofball/tools/dotnet/dotnet.exe run --no-build --project E:/ballofball/server/load/Ball.RoomLoad.csproj -c Release -- 55 50 E:/ballofball/work/room_android_profile_20261014_high_fragment_udp.json mobile 16000 udp mobile-host=192.168.110.24
```

本轮验证的是当前设备、当前局域网和 55 秒窗口，不等同于公网 NAT、长时间运行、双手机独立网络或生产 TLS 验收。手机托管分配仍是主要的后续优化指标。
