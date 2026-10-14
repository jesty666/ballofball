# 手机局内网络延迟诊断与前台 Wi-Fi 管理

本轮为联网对局增加 Android 前台 Wi-Fi 低延迟请求，并验证离开对局、后台与前台恢复时的释放和重建。完成手机内核抓包、服务端有界包头记录、PC 抓包尝试及离线分析工具。手机测试保持约 60.45～60.50 FPS，但上行延迟和重传仍有波动，尚未解决。发送优先级实验没有稳定收益，生产默认 `UdpTrafficClass=0`。设置页不在本轮范围内，整体局内优化继续进行。

范围沿用 [scope.md](../work/network_protocol_case/scope.md)，仅测试自建房间进程和用户手机。这里没有新增官方服务端协议结论，也没有把自建工程实现当作官方逻辑。报告采用通用工程结构，`flavor=null`。

## 实现与生命周期

- `AndroidNetworkLatency` 使用应用 context 创建非引用计数 `WifiLock`。Android 29 及以上请求 `WIFI_MODE_FULL_LOW_LATENCY=4`，较早版本请求 `FULL_HIGH_PERF=3`。
- 仅在联网对局、连接有效、应用有焦点且未暂停时持有；失焦、后台、离开房间时释放。移动网络上的请求不代表 Wi-Fi 链路有效。
- Gradle 后处理通过 `XmlDocument` 补齐 `WAKE_LOCK`、`ACCESS_WIFI_STATE`，不替换整个 manifest。
- 实际手机前台记录 `held=True mode=4`，无线接口 `power_save=off`；退出后恢复 `power_save=on`。后台 smoke 验证恢复重新持有，回大厅不再持有。
- `UdpTrafficClass` 默认零；非零仅供诊断 fixture。EF=184 两次实验结果不一致，不启用为生产默认，也未加入设置页。

正式代码的可验证行为是前后台 Wi-Fi 请求管理，不能据此声称已经消除全部网络等待。

## 测量工具和边界

`RoomLoad mobile-capture` 在手机运行有时间上限的 root `tcpdump`，只抓本次房间 UDP 端口。读取完整结束统计后拉取 PCAP；没有结束统计的样本明确失败。结束采样、断开负载与房间后再等待抓包，等待不会延长报告的负载测量区间。

服务端 `BALL_UDP_TRACE=1` 启用最多 65,536 条包头记录，排除 loopback，不保存票据或应用 payload。记录有效 peer 收包、发送调用、发送 continuation 与失败，内部接口仍需 internal key。`send_completed` 的时间包含 continuation 调度延迟，不是网卡发送完成或无线交付。`received` 在解码与 peer 校验后记录，不是服务器内核到达时间。

`analyze_room_udp_capture.py` 使用 dpkt 解析 PCAP/PCAPNG，检查 BALL v2 长度、CRC、序号与 ACK bitmap，重组 latest-state 消息。提供实际 `firstTick..lastTick` 范围的内核更新间隔、输入确认、重传和包头时间分析；分析 JSON 不导出应用内容。原始 PCAP 属于自建短期 fixture，可能含已过期的准入票据，不作为公开附件。

手机内核 InputFrame 首发至 InputResult 首收的间隔不包含用户操作排队及 Unity Pump。`processed` 按 applied tick 选样，`superseded` 无 applied tick，按结果到达时间选样。移动 profile 的分身通常发生在预热窗口，本轮测量窗中的分身确认样本为零，不能用该字段评价手机分身延迟。

跨时钟“首次到达额外等待”按各方向减去最小观测差。它假设短期时钟偏移稳定，不校正漂移，包含丢失原包和重传先到的影响，不能称为绝对单向延迟或链路 RTT。

## 手机样本

每次 50 席位、49 PC 客户端加一部 Xiaomi 22081212C，初始质量 1000，负载 60 秒，手机在预热后测量约 30 秒。各次实体规模与网络状态并非完全一致；重传数包含全连接预热，FPS 包含帧率 pacing。全部成功手机捕获报告 kernel dropped=0。

| 样本 | FPS | Unity 提交间隔 P95 | 全连接重传 | Wi-Fi 锁 |
|---|---:|---:|---:|---|
| 改动前 baseline | 60.481 | 162.13 ms | 175 | 无 |
| 新包锁开启 | 60.498 | 51.06 ms | 369 | 持有 |
| 同包锁关闭 | 60.495 | 51.03 ms | 577 | 未持有 |
| 有服务端记录、默认 TOS | 60.474 | 51.09 ms | 660 | 持有 |
| EF 首次 | 60.474 | 83.00 ms | 22 | 持有 |
| 默认 TOS 复测 | 60.464 | 51.15 ms | 521 | 持有 |
| EF 复测 | 60.445 | 51.12 ms | 617 | 持有 |
| PC 网卡抓包尝试 | 60.491 | 50.81 ms | 503 | 持有 |
| PC 全栈抓包尝试 | 60.496 | 70.43 ms | 407 | 持有 |

来源为 `work/room_udp_packet_baseline_20261013*`、`work/room_wifi_latency_*`、`work/room_wifi_qos_*`、`work/room_udp_*path_20261013*`。每帧托管分配仍约 29～37 KB，本轮不声称 GC 或分配已经优化。

baseline 手机内核完整场景间隔 P95 149.43 ms，Unity 为 162.13 ms，证明成批到达在 Unity Pump 之前已存在。锁关闭对照也约 51 ms，因此不能把 baseline 到新包的改善全部归因于低延迟锁。

EF 首次将重传降到 22，但复测升到 617；processed 确认 P95 分别 62.46/116.20 ms，首次场景更新还更差。这不足以支持默认使用 EF。

## 已定位与仍未定位的等待

`room_wifi_latency_traced_final_analysis_20261013.json` 记录：

| 指标 | P95 |
|---|---:|
| 手机内核 processed 输入确认 | 91.04 ms |
| 手机内核 superseded 输入确认 | 403.76 ms |
| 服务器收到可靠包至 ACK 发起 | 0.0056 ms |
| 发起发送至完成 continuation | 0.0521 ms |
| 服务器 latest 消息发起间隔 | 50.53 ms |
| 手机首发至服务器首收额外等待 | 231.80 ms |
| 服务器首发至手机首收额外等待 | 4.42 ms |

该 trace 共 23,215 条，未淘汰。手机可靠上行和服务端收包计数相差一次未记录握手，重复上行也被服务端观察到。这些记录支持继续调查手机发出之后至服务端读到之前的上行路径；无法单独区分手机无线驱动、AP、链路、Windows 栈与进程接收等待。

`capture_room_udp_path.ps1` 仅在 pktmon 空闲且无已有筛选器时启动，按手机 IP/UDP 限定范围，自动清理自己的 fixture。初次 `nics` 抓到 1,573 条，后续 `all` 抓到 11,992 条；分离 Realtek NIC component 11 和 TCPIP component 55 后各 1,499 条。均未捕获上行，且只覆盖部分下行。ETL 未报告事件丢失，但这不证明捕获面完整。

两份 PC 捕获与 NIC/TCPIP 导出均保留。分析器将其标记 `INSUFFICIENT_COVERAGE`，退出码 2，不输出伪造延迟。该限制的根因尚未确定，不能据此说 Windows 接收队列正常或异常。Windows 默认 socket 接收/发送缓冲实测 65,536 字节，仅作为后续假设，本轮未盲目改大或修改可靠通道 RTO。

另有一次手机 capture 缺少结束统计而失败，同时发生 Windows 构建；保留失败日志、profile、trace 和手动拉取的 interrupted PCAP。没有证明构建导致抓包失败。

## 验证与产物

- Android ARM64 IL2CPP 与 Windows 批处理构建成功，最新包已安装。
- 完整 `server/Verify.ps1` 通过，含有界包头测试、权威模拟、局内同步、UDP 可靠性与五项 Node 集成测试。
- 修正 Node 真实房间测试复用默认 UDP7082 的端口冲突：测试通过 `BALL_UDP_PORT=0` 获取独立 UDP 端口。保留失败回归日志与修正后完整通过日志。
- Python 六项测试通过，覆盖序号回绕、ACK/重组、实际 tick 选窗、host ACK 时间、PCAPNG 读取、跨时钟及覆盖不足。
- 当前 APK 真实 HOME 10 秒恢复通过，`old_session=1 new_session=2 stale_actions=0`，观战恢复 target=6，应用 smoke processed=87，Wi-Fi 前台/后台/大厅持有状态符合预期。

APK：[CellGardenNetwork.apk](../unity_ball/Builds/Android/CellGardenNetwork.apk)，61,358,502 字节，SHA-256 `142f95a58251355f1d7cbbacf9e852317242c1255f79b52be16f7b049bccf976`。归档保存身份，未复制 APK 本体。

## 证据链

[E-048](../work/network_protocol_case/evidence/E-048.md) 的不可变归档包含代码、生成协议、依赖版本、原始捕获、负例、JSON、日志和截图，manifest 位于 `evidence/artifacts/wifi_latency_e048/manifest.json`，通过 `archive_wifi_latency.ps1 -VerifyOnly` 核验各文件哈希。此前 E-046/E-047 保留原归档。

- E-048 → F-095：前后台 Wi-Fi 管理、平台构建与恢复已验证。
- E-048 → F-096：上行额外等待与重传波动仍存在；锁关闭与 EF 复测阻止归因或默认启用优先级。
- E-048 → F-097：PC 捕获缺上行，只能认定覆盖不足。
- E-048 → P-044：前台连接 → 请求低延迟 → 双端诊断 → 原始捕获核验 → 结果归档 → 后台释放与新会话恢复。

完整结构字段见 [case-handoff.md](../work/network_protocol_case/report/case-handoff.md)，进度见 [timeline.md](../work/network_protocol_case/timeline.md)。

## 复现与下一步

以下命令在项目根目录 PowerShell 中执行，使用已安装的 Python313 和 NuGet protoc31.1；手机必须处于可达 LAN，IP、设备和 component id 应以当前机器为准。Unity 启动命令返回不代表编译已完成，需核对 build log 的实际退出状态。

```powershell
./server/Verify.ps1
& ./tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release
& 'C:/Program Files/Python313/python.exe' -m pip install -r work/capture_protocol/requirements.txt
& C:/Users/Administrator/.nuget/packages/grpc.tools/2.78.0/tools/windows_x64/protoc.exe --proto_path=server/protocol --python_out=work/capture_protocol server/protocol/room.proto
& 'C:/Program Files/Python313/python.exe' work/test_room_udp_capture.py
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/latency_recheck.json actions 1000 udp mobile mobile-host=192.168.110.24 mobile-capture
& 'C:/Program Files/Python313/python.exe' work/analyze_room_udp_capture.py work/latency_recheck.pcap --server-ip 192.168.110.24 --profile work/latency_recheck_mobile.json --host-trace work/latency_recheck.host-trace.json --out work/latency_recheck_analysis.json
./work/capture_room_udp_path.ps1 -OutputName udp_path_recheck -Components all
./work/verify_network_background_android.ps1 -OutputName latency_background_recheck
./work/archive_wifi_latency.ps1 -VerifyOnly
```

后台 helper 需要本项目本地业务服务与房间服务运行。冷启动可用 `Start-LocalServers.ps1`；重编译出现 DLL 锁时先用 `Stop-LocalServers.ps1` 停止本项目记录的服务。

下一步先获得覆盖足够的 PC 收包记录，再处理上行发送/重传归因、可靠确认等待、快照体积和托管分配。公网 NAT、独立两手机、无线切换、带宽限制、长时间实体压力与持久恢复仍未验收，WI-006 保持进行中。
