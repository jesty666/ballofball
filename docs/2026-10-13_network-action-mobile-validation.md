# 联机动作与 Android 压测验证

## 验证范围

本次验证覆盖自建 C# 权威房间、Unity 网络客户端、Node 业务服务，以及真实 Android 客户端。房间配置为团战模式 50 个席位、2850 个彩豆、初始质量 1000；压力客户端持续移动、分身和吐球，并观察实体生命周期、增量提交、重连和基线恢复。

## 结果

| 场景 | 结果 | 关键数据 |
| --- | --- | --- |
| 50 客户端动作压力 | PASS | 25.01 秒，24.91 Hz，400 次分身全部有权威结果，吐球出生 106927 次 |
| 弱网动作压力 | PASS | 30.02 秒，40ms 基础延迟、60ms 抖动、上下行阻塞，402 次分身全部确认，基线和重连恢复 |
| Android + 49 个桌面客户端 | PASS | 50.21 秒，房间 24.86 Hz，392 次分身确认，输入 51487，拒绝 0 |

Android 设备为 Xiaomi 22081212C，Vulkan，30 秒真实渲染采样为 60.50 FPS；帧间隔 P50/P95/P99 为 16.62/18.03/18.63ms，网络泵送 P95 为 1.33ms，渲染提交 P95 为 0.70ms，应用更新 P95 为 2.03ms。采样期间 GC 次数为 54，平均托管分配约 13.2KB/帧。

## 证据文件

- `work/room_action_stress_result3_20261013.json`
- `work/room_weak_action_stress_20261013.json`
- `work/room_android_action_profile_20261013.json`
- `work/room_android_action_profile_20261013_mobile.json`
- `work/room_android_action_profile_20261013_mobile.png`

## 当前边界

当前房间传输仍以 WebSocket/TCP 为主；弱网代理验证的是有序 TCP 字节流延迟、抖动和短暂阻塞，不等同于 UDP 丢包/乱序。可靠 UDP 优化路径、两台真实 Android 同房间互联、公网 HTTPS/WSS 和长时间高实体测试仍需单独完成。
