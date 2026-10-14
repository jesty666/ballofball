# 可靠UDP、分片与手机对局验证

日期：2026-10-13。整体联机目标保持进行中。本轮实现的是自建传输版本2，不是官方服务器wire兼容协议。官方CRC与可靠传输证据仍来自[官方协议报告](2026-10-12_official-network-protocol-analysis-report.md)和[E-040](../work/network_protocol_case/evidence/E-040.md)，没有新增官方服务器动作执行结论。

## 实现与依据

Node.js继续承担账号、房间、匹配和入场票据；C#房间处理权威玩法，Unity主线程验证状态、插值和表现。移动、吞噬、彩豆、分身、吐球继续沿用权威状态复制和InputResult；传输ACK只表示包接收，不等于操作已执行。

共享实现位于`server/protocol/DatagramProtocol.cs`，通过`Sync-UnityProtocol.ps1`同步DLL。Unity与独立客户端使用同一个`RoomConnection.cs`，服务端`UdpPeer`也使用相同可靠通道。

| 规则 | 实现 |
| --- | --- |
| 序号 | 可靠包从0开始，16位回绕；ACK-only和握手确认不消耗可靠序号 |
| ACK | 最后连续包的累计序号，位图表示之后32个包；AckValid区分空ACK |
| 接收 | 最多4096包/4MiB乱序缓存，按序交付，重复包不再提交 |
| 重传 | 初始RTO100ms，按官方回放规则更新并限制30–500ms；到期段按当前RTO一半加性增长，最多12次发送；已累计/选择性确认的包移出窗口 |
| 会话 | connectionId与远端地址绑定；重复握手只确认，新票据产生新session，旧包不污染新会话 |
| 分片 | 完整Envelope最多256KiB，单包payload最多1200字节；片头8字节，数据最多1192字节 |
| 重组 | 验证total、offset、范围和顺序，完整后一次性交给Protobuf；缺片阻止后续消息提前交付 |
| 大基线 | 超256KiB采用应用层Begin/Chunk，总量最多2MiB，仍校验总字节和SHA-256 |
| 远端退出 | 共享socket忽略ConnectionReset/ConnectionRefused，其他peer继续收包；失败peer独立清理 |

官方E-040证明CRC8反射多项式0xE0、init/xorout 0xFF，以及累计ACK/缺口/16位回绕。新增E-043回放固定了官方RTO初值100ms、30–500ms边界、RTT/方差更新和到期段的加性重试间隔。本项目已采用该RTO估算和边界；32位位图、分片头、4096包窗口、快速缺口阈值和12次发送上限仍是自建实现，不能标注为官方常量。完整拥塞控制仍需继续落实。

## 传输版本2布局

所有多字节整数均为大端。完整数据报最多1221字节，不包括IP/UDP头。

| 偏移 | 字节 | 字段 |
| --- | --- | --- |
| 0 | 4 | Magic `0x42414C4C` |
| 4 | 1 | Version=2 |
| 5 | 1 | flags：Reliable=1，Handshake=2，HandshakeAck=4，AckOnly=8，Close=16，AckValid=32，Fragment=64 |
| 6 | 4 | connectionId |
| 10 | 2 | sequence |
| 12 | 2 | cumulative acknowledgement |
| 14 | 4 | 后续32包位图；bit0对应ACK+1 |
| 18 | 2 | payload长度，最多1200 |
| 20 | N | payload；Fragment时先total:int32、offset:int32，然后片段数据 |
| 20+N | 1 | CRC8，覆盖此前所有字节 |

握手要求可靠序号0，不接受分片/ACK-only/Close等混合标志。解码入口为`DatagramProtocol.TryDecode`，编码入口为`Encode`；可复现布局、CRC、乱序和回绕验证的命令为下文`Verify.ps1`。

## 故障证据与处理路径

本轮为本地自建服务实现与验证；官方离线样本范围见[scope](../work/network_protocol_case/scope.md)。用户已要求实现自建服务并授权ADB真机测试，以下测试只访问本机测试房间和用户设备。

| 证据 | 观察 | 结论与处理 |
| --- | --- | --- |
| `work/room_udp_android_diagnostic2_20261013_server.log` | `UDP room host stopped receiving`，SocketException 10054，ReceiveLoopAsync退出 | F-1：远端UDP关闭误终止全局收包；内层捕获端点错误，继续ReceiveAsync |
| `work/udp_fragment_verify_release_20261013.log` | `UDP_ENDPOINT_ISOLATION_CHECKS PASS`；关闭端点后另一连接执行输入，处理187次socket错误；非法混合握手被忽略 | F-1处理路径通过真实socket隔离回归 |
| 同一日志 | 缺片、重复片、跨回绕重组、256KiB、非法头/范围/偏移/交错消息检查通过 | F-2：完整Envelope可跨MTU可靠传送，不将片段作为Protobuf提前提交 |
| `work/room_udp_loss_final_20261013.json` | 50客户端双向丢包/重复/延迟，分片、重传、重连和状态提交全部通过 | F-2在多人持续动作场景有效；不证明公网拥塞或NAT兼容 |
| `work/room_udp_android_final_20261013_mobile.json` | usesUdp=true、5677个接收分片，实际Unity应用渲染采样 | F-3：LAN手机真实使用UDP，未通过WS回退或ADB TCP reverse替代 |

路径为：已验证入场票据 → 可靠握手 → 乱序包累计/选择性确认 → 分片完整重组 → Protobuf队列 → 主线程canonical hash验证 → StateCommitted → 权威InputResult。坏片或重试超限只关闭对应peer；操作和场景提交仍使用上层代次与摘要校验。

最初两轮压力失败的JSON和日志保留在`work/room_udp_loss_diagnostic3_20261013*`及`work/room_udp_android_diagnostic2_20261013*`。不将失败样本覆盖为通过。修复后的50人UDP测试与49+1手机测试在不同房间进程、随机端口并行进行。

## 验证结果

| 验证 | 结果与范围 |
| --- | --- |
| 完整服务端回归 | `BALL_NETWORK_SERVER_VERIFY PASS`，Node5项集成、权威玩法、场景原子提交与生命周期、真实socket可靠传输 |
| 原语 | 70包缺口、选择性/累计ACK、重复去重、65550次序号迭代、ACK-only、窗口/重试上限、256KiB、缺片跨回绕和非法片头通过 |
| 真socket丢包 | 27条输入全部处理、2次分身；20次丢包、29次重复、22次乱序；客户端7次重传 |
| 大基线 | 13个分片、581个可见彩豆、SHA-256验证，丢包4次后恢复 |
| 50人动作弱网120秒 | 24.9957Hz，110761条输入执行、0拒绝，45971次场景提交；400次分身均确认 |
| 同一压力注入 | 43776次丢包、49034次重复、63750次20ms延迟；每客户端双向处理；客户端9897次重传、411163个接收分片 |
| 同一压力实体 | 可见球峰值95、玩家自有分身峰值16；205574次吐球出生观察为各客户端累加，不能当作不同实体总数 |
| 49桌面+1手机55秒 | 24.8100Hz，54505条桌面输入执行、0拒绝；196次桌面分身确认；重基线与新票据重连通过 |
| Unity构建 | Windows和Android ARM64 IL2CPP均通过；序列化、插值、表现连续性和预测验证通过；APK已安装 |

固定规则的丢包模型是每17次可靠包到达丢一次、每13次重复一次、每11次延迟20ms，双向作用于全部桌面客户端，也会作用于重传。它没有实现公网带宽、随机长突发丢包或NAT切换。重组按序交付仍有缺口等待：本轮弱网45971次提交约为每玩家7.66次/秒，低于25Hz权威步进，需要继续改善弱网状态新鲜度。

旧负载工具用最早接收tick除以运行时间，会混入连接准备阶段，使结果错误地超过25Hz。当前改为压力开始前读取真实服务器tick、结束再读取，用Stopwatch测量；此前`room_udp_large_actions_20261013.json`的tickRate不作为正确服务器频率证据。该旧样本只保留输入/动作/分片观察。

### 手机30秒采样

Xiaomi 22081212C，2712×1220，Vulkan，沿用用户当前120帧设置。usesUdp=true，手机接收分片5677、客户端重传75；这两项是连接生命周期计数，其余payload流量是30秒采样差值，不包含UDP头和重传字节。

| 指标 | 值 |
| --- | --- |
| 采样 | 3623帧，30.0042秒，120.75FPS |
| 帧间隔P50/P95/P99 | 8.28 / 10.53 / 14.10ms |
| 主线程Pump P95/P99 | 2.18 / 5.29ms |
| 渲染提交P95 | 0.99ms，不含GPU执行 |
| 应用更新P95 | 3.33ms |
| 托管分配均值 | 20521.83B/帧；recorder有效 |
| GC次数差值 | 138 |
| AOI可见球/吐球峰值 | 81 / 379 |
| 实际绘制皮肤球峰值 | 32 |
| 采样payload接收 | 5259609B，1437个Envelope |

截图`work/room_udp_android_final_20261013_mobile.png`已目视检查，球皮肤、名字、彩豆、吐球和HUD实际渲染。该样本不证明800球手机全场景稳定120FPS，也不能与此前60档、不同轨迹的WS样本直接计算性能提升百分比。GC和分配仍偏高，下一阶段需减少UDP packet/ACK临时对象、协议解析和消息队列分配。

## 复现

```powershell
Set-Location E:/ballofball
& E:/ballofball/server/Verify.ps1
& E:/ballofball/server/Sync-UnityProtocol.ps1
& E:/ballofball/tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release
& E:/ballofball/tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 120 50 E:/ballofball/work/room_udp_loss_recheck.json actions 1000 udp-loss
& E:/ballofball/tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 55 50 E:/ballofball/work/room_udp_android_recheck.json mobile 1000 udp mobile-host=192.168.110.24
```

手机须已安装当前开发APK，同网段可达电脑UDP端口；按当前LAN替换mobile-host。测试程序创建独立房间进程和随机UDP端口，结束自动关闭并清除电脑临时票据文件。`mobile`在采样结束返回主页，关闭端点时服务器继续服务桌面玩家。

构建日志：`work/udp_fragment_unity_windows_20261013.log`、`work/udp_fragment_unity_android_20261013.log`。APK：`unity_ball/Builds/Android/CellGardenNetwork.apk`，SHA-256 `DCB804362A25D39506E9C6EE4DFAE9CDA5B45110B2913CEE2DC76A6102C80F66`。

## 仍待完成

RTO自适应规则已接入，完整拥塞控制仍未实现；所有可靠消息仍共享有序通道，缺口会延迟后续场景，需继续优化状态新鲜度并保持动作结果正确性。手机GC、带宽和长突发弱网需专项优化。独立两手机同房间、公网NAT/网络切换、HTTPS/WSS、数小时长跑、生产Linux容量、业务/房间进程持久恢复与完整上线配置仍未通过验收。官方wire鉴权、包化与服务器操作执行机制也不能由离线函数回放推定为完全还原。整体目标未完成。

## 本轮增量结果

共享可靠通道增加了调用方拥有的发送、接收和重试收集器，避免每个 UDP 收包创建空交付列表、ACK 退休列表或重试列表。独立回归确认乱序 96 包、8 组随机顺序、16 位回绕、重复 ACK 和空闲路径保持一致；10,000 次空闲路径的线程分配为 0 字节。32 字节完整收发基准从原始 512.01 B/round-trip 降至 296.01 B/round-trip，测试范围只包括协议原语，不包含 socket、Protobuf、Unity 和房间模拟。

50 人、60 秒重度自建 UDP 注入通过：权威 tick 24.9977 Hz，39,280 个输入执行，96 个输入被服务器按玩法/会话规则拒绝，27,581 个状态提交，重基线与重连通过；注入包含 76,355 次丢包、31,139 次重复、820,477 次延迟，28,101 次连续突发丢包和 23,052 次 ACK-only 丢包。该结果证明连接在极端本地 fixture 下能恢复，不代表公网体验。

该重度压力的提交频率为每客户端约 9.19 次/秒，P95/P99 提交间隔均值约 275/409 ms；这是可靠有序通道在大量缺口和延迟下的状态新鲜度退化，后续要把输入/动作可靠队列与场景状态更新进一步分级，避免大基线和历史缺口阻塞最新场景。

本轮 49 台桌面 + 1 台手机的 UDP 采样未通过：手机报告在 120 FPS、约 4.8 秒测量后出现 `profile_connection_lost`，服务端记录该手机 peer `udp_retransmit_limit pending=13`。该失败样本已保留，不能宣称手机当前版本的持续 UDP 采样通过；下一步会使用带具体 `RoomConnection.Failure` 原因的 APK 重跑，定位 ACK 停止、接收窗口或设备网络原因。

随后已用加入具体 `RoomConnection.Failure` 记录的新 APK 复测同样的 49 台桌面 + 1 台手机 LAN 场景：`BALL_ROOM_LOAD PASS`，55.2158 秒、服务器输入 56,513、拒绝 0；手机 UDP profile 30.0033 秒、3,626 帧、120.853 FPS、`usesUdp=true`、RTO 173 ms。旧失败 JSON 仍作为回归样本保留；新 JSON、截图和 APK 归档在 `work/network_protocol_case/evidence/artifacts/mobile_udp_e045/`。该通过结果仍只覆盖单手机 LAN，不代表公网 NAT、双手机或长时间容量。
