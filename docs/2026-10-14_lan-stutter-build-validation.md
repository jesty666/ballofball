# 局域网联机卡顿复测

日期：2026-10-14

## 现象与处理

局域网对局出现“走一小段、抖一下”的观感，服务端历史日志曾出现 `udp_retransmit_limit`。手机与电脑在同一网段，但 Wi-Fi RTT 有明显抖动，因此本轮让 Unity 普通联机默认协商 `RoomHello.timed_datagrams`，使用回显时间更新 UDP RTO，减少初始 RTO 过小造成的误重传和可靠输入队列阻塞。服务端仍保留 v2 fallback。

## 验证

- `server/tests/Ball.DomainChecks.csproj`：UDP 协议、重传、乱序、分片、高 RTT、最新状态和客户端控制回归全部通过。
- Android ARM64 IL2CPP 构建：`BALL_NETWORK_ANDROID_BUILD PASSED`，包大小 61,451,941 bytes。
- 当前 APK SHA-256：`E860B35A2895C088BA29FE5D87D40270D30EEB4F90EE7DA9567AA7EE74D219E1`。
- 已安装到设备 `a402ea77` 并启动，Unity 日志正常出现 `BALL_FRAME_RATE target=90 requested_display_hz=90`，未发现应用崩溃。
- ADB 到电脑 `192.168.110.24` 的四次 ping：3.29ms、3.58ms、4.48ms、48.9ms，0% 丢包；这说明链路可达，但仍存在无线抖动。

该结果确认修复已进入手机包，并通过了协议与启动验证。实际双机对局的体感仍应在当前 Wi-Fi 下观察；若仍抖动，下一步应抓取双方 UDP 时间线，区分无线排队、服务端发送调度和客户端渲染追赶，不能只靠继续增大重传次数解决。
