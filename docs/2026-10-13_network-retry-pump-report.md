# 服务器 UDP 重传检查间隔

本轮把自建服务器重传检查从固定 50 ms 改为默认 10 ms，并保留配置对照与运行统计。现有可靠通道 RTO 可低至 30 ms，50 ms 检查会使已经到期的包多等一个调度间隔。固定虚拟时钟的 50 个发送相位测试中，额外等待均值从 24.5 ms 降到 4.5 ms，重复包只交付一次。四组真实 50 人丢包测试各 400 次分身全部确认；10 ms 两组输入确认 P95 的各连接平均值约 516～518 ms，50 ms 两组约 574～575 ms。分身确认仍约 398～437 ms，长尾延迟尚未解决。

范围沿用 [scope.md](../work/network_protocol_case/scope.md)，报告 `flavor=null`。这是自建服务器的调度优化，不是新增官方 SO/wire 或服务器行为结论。E-043 的既有 ARM64 证据支持 RTO 30～500 ms、选定 RTT 更新和退避逻辑；**10 ms 是本工程的检查周期，不是官方常量**。设置页不在范围内。

## 实现与约束

`UdpRoomHost.DefaultRetryPumpMillis=10`，环境变量 `BALL_UDP_RETRY_PUMP_MS` 可选 5～50 ms；无效整数或越界在启动时失败。每次检查仍调用原 `DatagramReliableChannel.Retry`，包只有达到原 DueAt 或满足原快速重传条件才发送。CRC、序号、可靠交付、ACK、RTO/Karn 采样、加性退避和尝试上限保持。`DatagramProtocol.cs` 没有修改，Unity 的重传检查仍为 50 ms。

循环使用 ConcurrentDictionary 支持并发移除的枚举，去掉每次检查的 peer 数组快照，避免提高检查频率时同时增加全连接数组复制。`UdpPeer.Pump` 仍使用连接锁保护 channel；鉴权、房间输入与场景确认规则保留。ACK 的 50 ms 补发门槛不变，只是检查它的周期更短。

`/internal/udp-metrics` 使用现有内部鉴权，记录配置、实际循环数、peer 访问数、检查工作时间、单次工作超配置周期的次数、进程 CPU 累计与进程累计分配。CPU 和分配是整个房间进程，不是 UDP 通道自身或存活堆大小。负载工具 `host-retry-pump-ms=50` 传入隔离子进程，结果核对实际配置，避免测试旧服务或错误档位。指标在测试结束前采集，包含启动/入场时间，不只包含 60 秒动作窗口。

## 固定相位测试

`RetryPumpChecks` 使用真实可靠通道的编码、CRC 解码、ACK 和重传实现，先用 10 ms RTT 将 RTO 预热到 30 ms，然后在相同 50 个发送相位各丢失一个可靠包。1 ms 虚拟时钟模拟固定周期检查，检查未到期不重传、序号/payload 一致、重复只交付一次、确认后窗口释放、重传 ACK 不污染 RTO。

| 指标 | 50 ms 检查 | 10 ms 检查 |
|---|---:|---:|
| 到期后额外等待均值 | 24.5 ms | 4.5 ms |
| 到期后额外等待最大值 | 49 ms | 9 ms |

来源 `work/retry_pump_phase_20261013.log`。不含 socket、OS 定时器抖动、CPU、真实丢包链路和输入执行等待。不能称为真实动作延迟下降 20 ms，也不保证运行时最多等 9 ms。

## 50 人丢包对照

串行运行顺序为 50、10、10、50 ms，均使用本轮同一个服务器版本和同一个桌面客户端版本。50 ms 组是当前代码配置对照，包含相同新统计和枚举方式，不是完整历史二进制。各组 50 席位、初始质量 1000、约 60 秒持续移动/分身/吐球，含短停 Pump、替换 baseline 和新会话重连。

harsh fixture 在双向路径引入固定 60 ms 延迟、部分 160 ms 抖动、单包/突发/ACK 丢失与重复，不包含带宽限速或公网。四组期间没有 Unity 构建、另一个负载测试或专项编译并行运行。

| 指标 | 50 ms 首组 | 10 ms 首组 | 10 ms 复测 | 50 ms 复测 |
|---|---:|---:|---:|---:|
| 输入确认 P95，各连接平均 | 575.29 ms | 518.18 ms | 516.08 ms | 574.20 ms |
| 分身确认 P95，各连接平均 | 423.63 ms | 414.97 ms | 398.13 ms | 436.82 ms |
| 场景间隔 P95，各连接平均 | 192.14 ms | 191.60 ms | 193.97 ms | 185.23 ms |
| 分身执行/提交 | 400/400 | 400/400 | 400/400 | 400/400 |
| 同步拒绝分身 | 0 | 0 | 0 | 0 |
| 权威 tick/s | 25.00 | 24.99 | 24.98 | 25.00 |
| 进程 CPU 累计 | 41.797 s | 42.047 s | 43.516 s | 41.609 s |
| 检查工作累计 | 0.692 s | 1.874 s | 1.943 s | 0.717 s |
| 检查次数 | 1,253 | 3,978 | 3,980 | 1,254 |
| 检查工作超周期次数 | 0 | 1 | 2 | 0 |
| 重传数 | 29,972 | 31,447 | 31,508 | 30,542 |
| 进程累计分配 | 8,990,790,640 B | 8,423,562,648 B | 8,824,921,296 B | 8,738,216,432 B |
| 可见球峰值 | 104 | 70 | 111 | 110 |
| 可见吐球峰值 | 375 | 488 | 430 | 1,015 |

来源 `retry_pump_harsh_{before,after,recheck,control}_20261013.json`。各连接百分位的平均值不是全部样本合并后的 P95。相同延迟/丢包规则随实际包序列触发，不是字节完全相同的网络回放，实体和流量也不同。结果支持这组 fixture 下输入确认有所改善，不支持普遍的收益比例、整个网络或场景延迟已解决。

10 ms 配置的实际循环约 3,980 次/62.7 秒，平均间隔约 15.8 ms，低于配置所对应的 100 Hz；这里是总次数与时间的观测，未诊断定时器/线程调度原因，不能把配置值当作实时保证。更短检查增加约 1.2 秒/分钟的检查工作及部分重传，进程 CPU 也有变化。保留 50 ms 配置作部署对照；多房间/大量连接的开销和拥塞预算尚未验收。

## Android 同包对照

同一 E-050 APK 对 50 ms 和 10 ms 服务器配置，并追加 10 ms 复测，各为 49 PC + 1 手机、初始质量 1000、约 60 秒，手机预热后采样约 30 秒。Xiaomi 22081212C、SDK 33、ARM64 IL2CPP Development、Vulkan、2712×1220、60 帧档。

| 指标 | 50 ms 对照 | 10 ms 首测 |
|---|---:|---:|
| FPS | 60.475 | 60.475 |
| 分配/帧 | 23,110 B | 19,662 B |
| GC 次数 | 23 | 19 |
| 场景提交间隔 P95 | 67.98 ms | 50.61 ms |
| Pump P95 | 2.743 ms | 2.211 ms |
| 测量窗口接收字节 | 4,621,066 | 3,185,054 |
| 可见球/吐球峰值 | 82 / 315 | 74 / 277 |
| 连接累计重传 | 200 | 726 |
| 连接累计紧凑更新 | 166,825 | 109,778 |

追加 10 ms 复测：60.482 FPS、24,719 B/帧、GC 24 次、场景间隔 P95 65.91 ms、Pump P95 2.767 ms、窗口接收 4,810,063 B、81/306 可见球/吐球峰值、连接重传 522 次、紧凑更新 171,306。49 个 PC 参与者仍为 392/392 分身确认、零同步拒绝/失败。复测前已停止本项目常驻服务，负载期间不与另一对局并行。

三组的 49 个 PC 参与者各 392 次分身全部确认、零输入拒绝；手机按钮动作不包含在桌面动作计数中。截图已检查，球体、名字、皮肤、彩豆和吐球轨迹有实际画面。10 ms 首测重传更多且收包/实体更少；复测的分配与 Pump 又回升，重传仍高于控制组，保留这些观察。不能把较低分配、GC、Pump 或场景间隔全部归因于改动，也不声称普遍减少重传或改善手机输入长尾。本轮桌面局部收益不能当作整个手机链路已完成。

APK 实际长度 61,364,517 B，SHA-256 `b41baccb621517ef420333e0f2a1fc59db08071980e7be832af25724a70b5113`，与 E-050/E-051 相同。真实 HOME 十秒后恢复 `old_session=1 new_session=2 stale_actions=0`，观战 target=6，应用 smoke processed=89。本项目服务已切到默认 10 ms 的版本；用户其他 Unity PID 25584 保持运行。

## 回归与证据

完整 `server/Verify.ps1` 通过：原 ARM64 RTT/退避 fixture、快速缺口与重复 ACK 抑制、CRC/窗口/分片回绕、完整 canonical hash、紧凑/完整场景的吃豆/吞噬/分身吐球/死亡复活、刷新期操作保留与新会话隔离，以及五项 Node 集成测试。Node 另外验证 `/internal/udp-metrics` 未鉴权返回 401，已鉴权报告默认周期和非负 CPU/分配。客户端与 schema 未改变，本轮没有新的 Unity 构建。

E-052 → F-104 记录检查周期、虚拟相位与原重传约束；F-105 记录负载结果、开销和限制；P-048 是定时检查到到期包重发与权威动作确认的路径。结构化记录见 [case-handoff.md](../work/network_protocol_case/report/case-handoff.md)，进度见 [timeline.md](../work/network_protocol_case/timeline.md)。归档保存源码、实际服务器 DLL、四组配置对照、指标、手机结果与 APK 身份；前面 E-050/E-051 归档独立保留。

```powershell
./server/Stop-LocalServers.ps1
& ./tools/dotnet/dotnet.exe run --project server/tests/Ball.DomainChecks.csproj -c Release -- --retry-pump
./server/Verify.ps1
& ./tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/retry_pump_50_repro.json actions 1000 udp-harsh host-retry-pump-ms=50
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/retry_pump_10_repro.json actions 1000 udp-harsh host-retry-pump-ms=10
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/retry_pump_mobile_repro.json actions 1000 udp mobile mobile-host=192.168.110.24 host-retry-pump-ms=10
./server/Start-LocalServers.ps1
./work/verify_network_background_android.ps1 -OutputName retry_pump_background_repro
./work/archive_retry_pump.ps1 -VerifyOnly
```

整体目标与 WI-006 继续进行中。客户端 50 ms 检查、可靠动作长尾、Protobuf/socket/渲染分配与服务器较高累计分配仍是优化对象；带宽/拥塞预算、PC 入站捕获覆盖、独立两手机、公网 NAT、无线切换、持续高实体、TLS/WSS 与持久恢复未完成验收。
