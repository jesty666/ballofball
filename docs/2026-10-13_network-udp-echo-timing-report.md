# UDP 回显计时与高 RTT 重传采样

本轮定位并复现了自建 UDP 的 RTT 采样盲区：当实际 RTT 高于初始 100ms RTO，全部原始包都会先重传；原协议没有回显时间，Karn 规则排除重传包后，估算可能一直保持初始值。固定 120ms RTT、零丢包、100 包的原通道产生 100 次重传且 SRTT=0；新增可协商的发送标记回显后只产生启动阶段的 4 次重传，SRTT=120ms。官方原始 ARM64 ACK 回放确认了其基于回显时间更新 RTT 的路径。不过强丢包实测出现重传减少、操作确认变慢的取舍，因此正式 Unity 对局默认关闭新能力，负载与 profile 可显式启用继续验证。不能把本轮标记为全部弱网优化完成。

范围沿用 [scope](../work/network_protocol_case/scope.md)，报告 flavor=null。静态函数、原始 SO 身份与导入/导出依赖沿用 E-009/E-043 的不可变证据；本轮新增原始指令回放与自建工程实现，没有重新声称完整 wire 互操作或官方服务器行为。整体架构目标仍在进行。

## 官方依据与复现

`JeUdpClient::HandleAckMsg` RVA `0x92868` 读取服务端方向 ACK 的 `+4 LE32` 回显时间，用客户端当前时钟减去回显值，调用 `JeUdpSocket::updaterto` RVA `0x8e5a4`。E-043 原始 `Update` 回放已经验证每次重传写入新的发送时钟。官方本身使用方向不同的头、缺失序号列表和 32 位时间，不能把本项目的累计 ACK/位图头称为官方格式。

新增 `work/network_scene_echo_clock_replay.py` 在既有 Unicorn 框架中实际执行原 ACK handler 与 RTT estimator，以空本地队列、socket/锁/内存适配器作为边界；没有真实官方网络访问。原始 SO SHA-256 为 `9296df84e00317fcdd953aa1c08c3e4eca8779ce66f2f5d123c62d3cb4a5160e`。三例均得到 sample=120、variance=60、SRTT=120、RTO=360ms：

| 夹具 | 回显时钟 | 当前时钟 | 原生 RTT |
|---|---:|---:|---:|
| 原始发送确认在一次重传后到达 | 1000 | 1120 | 120ms |
| 重传发送确认 | 1100 | 1220 | 120ms |
| uint32 时钟回绕 | 4294967264 | 88 | 120ms |

这些明确构造的 ACK 证明原生采样和回绕，不证明官方服务端如何选择回显、真实收发调度或丢包链路收益。

## 自建能力与兼容

增加 `RoomHello.timed_datagrams`，初始握手仍是旧 v2 datagram。服务端仅在 hello 声明后启用 v3 reliable/control；客户端收到 v3 响应后才启用发送 v3。未声明的旧客户端仍使用 v2，旧服务端忽略 protobuf 新字段并返回 v2 时，新客户端保持原路径。latest-state lane 继续使用 v2，没有加大其头部。

自建 v3 保留原始 20 字节字段，增加两个 8 字节 network-order 标记：发送 token 位于 +20，回显 token 位于 +28；总头 36 字节，payload 上限仍为 1200，最大 UDP 数据为 1237 字节。CRC 覆盖新字段。这里的 token 是自建方案，服务器直接带回收到的标记，发送端从本地有界记录查发送时间，不交换时钟，不要求跨机时钟同步。

每次可靠发送或重传产生不同 uint64 token。512 槽固定记录保存 token、可靠序号和发送时间；取样需 token 精确命中、当前时间不倒退，并且当前 ACK 的累计序号或选择位图确认该可靠序号。每次 token 最多采样一次，过期/未知 token 忽略。原始确认在重传后到达仍按原发送记录计算，重传确认按重传记录计算；即使可靠包已被前一确认删除，有界历史仍能验证迟到的另一次发送。没有保留无界逐包时间表。v2 路径继续保留 Karn 规则。

RTO 算法沿用 E-043 已比对的官方整数移位、30..500ms 上限和加法退避，没有为压低测试数字另设 RTO。这个更准确的估算会降低提前重传，但也可能让真实丢失的队首包等更久。当前快速重传是自建位图规则，并非官方缺失列表；长尾不能仅靠修改 RTO 解决。

正常 `RoomConnection.TimedDatagrams` 和 `BallApplication` 默认为 false。负载工具的实验比较默认启用，`timing-off` 显式关闭；profile 从配置读开关。设置页面没有新增实验选项。解析器、borrowed payload 偏移、头部诊断和 PCAP 读取器已同时支持 v2/v3。

## 验证与实测

新增 `UdpTimingChecks` 接入完整 .NET 回归：原高 RTT 负例、固定虚拟路径原/新对照、原始/重传回显区分、重复确认不重复采样、未知标记、倒退时钟、未确认序号、选择确认、600 次发送跨序号回绕及512槽覆盖、v2 fallback、v3 borrowed offset、完整 CRC 和短头拒绝。已有可靠顺序、分片、窗口和动作回归保持通过。Python 6 项 PCAP 测试通过，夹具包含 v2/v3 混合 ACK/可靠包和 v3 分片偏移。Node 构建与5项真实房间/业务测试通过。最终 Android ARM64 IL2CPP 构建返回0，APK已安装。

固定零丢包测试是1ms虚拟时钟、每40ms发送、双向各60ms，使用生产可靠通道，不包含 socket/OS/主线程。原协议100次重传，回显4次，最终RTO130ms；这个单因素结果可以复现该采样盲区，不代表手机网络减少96%的重传。

| 50 人/30s强弱网，同源开关对照 | OFF首次 | ON首次 | ON复测 | OFF最终 |
|---|---:|---:|---:|---:|
| 完整 fixture | PASS | PASS | PASS | PASS |
| 分身确认 | 400/400 | 400/400 | 400/400 | 400/400 |
| 拒绝输入 | 0 | 0 | 0 | 0 |
| 客户端重传总数 | 36484 | 11809 | 11867 | 48956 |
| 各连接输入确认P95平均 | 528.15ms | 740.34ms | 750.47ms | 451.04ms |
| 各连接分身确认P95平均 | 357.38ms | 546.10ms | 522.83ms | 368.64ms |
| 最终各连接RTO平均 | 167.28ms | 237.82ms | 243.92ms | 100.68ms |
| 回显有效采样总数 | 0 | 41442 | 41680 | 0 |

双向注入60ms基础延迟、额外160ms乱序、定期丢包、突发丢包、重复和ACK丢失，不是带宽限制或公网。各组实体/包轨迹不同；首次OFF与ON测试期间部分重叠Android构建，ON复测期间还发生完整回归/构建，故不能把数值当作严格控制的生产性能测量。最终OFF在平台构建后再运行，仍显示这种取舍。表中P95是每连接百分位的平均，不是全部样本混合的P95。重复结果足以阻止默认启用，尚不足以完整归因延迟退化。

同一最终APK的55s局域网49PC+1手机ON/OFF均PASS，PC分身各392/392、零拒绝。手机30s测量如下：

| 手机样本 | ON | OFF |
|---|---:|---:|
| FPS | 60.470 | 60.484 |
| B/frame | 23134.02 | 26217.86 |
| GC次数 | 26 | 26 |
| 客户端重传 | 4 | 279 |
| 回显采样 | 1766 | 0 |
| 场景间隔P95 | 50.64ms | 83.18ms |
| Pump P95 | 2.599ms | 2.717ms |

两个手机样本的质量、实体数量、流量和无线状态不同，没有以本表声称普遍减少GC/延迟。截图目视确认皮肤、球名、彩豆、吐球与HUD。HOME10s后使用新会话 `old_session=1 new_session=2 stale_actions=0`，观战target6恢复，application smoke processed86；该生命周期检查走ADB reverse/WebSocket，不等于UDP跨网切换验收。

## 部署与证据

最终 APK `unity_ball/Builds/Android/CellGardenNetwork.apk`，61369375字节，SHA-256 `32d2341dad6bda593611ea07dd0d55b9483c0037887b4b67e88d7b5adf1ee31a`，普通对局默认OFF。新版共享协议DLL与Unity插件DLL哈希一致。确认常驻房间为空后通过项目脚本受控重启，room28496、business20848在7081/7080与UDP7082健康，其他Unity25584保留。

[E-055](../work/network_protocol_case/evidence/E-055.md) 与 [manifest](../work/network_protocol_case/evidence/artifacts/udp_echo_timing_e055/manifest.json) 记录代码、协议、实际DLL、原生输出、负例、全回归、四组负载、手机开关样本、平台构建与后台恢复日志。APK记录身份，不重复复制本体。时间线见 [timeline](../work/network_protocol_case/timeline.md)。

F-110：severity=n/a_re，status=validated，confidence=high，location=`JeUdpClient::HandleAckMsg / JeUdpSocket::updaterto`，evidence_ids=[E-009,E-043,E-055]。原始ACK基于回显时钟求RTT，并支持显式回绕样本；仅为本地原始代码回放。

F-111：severity=n/a_re，status=validated，confidence=high，location=`DatagramReliableChannel.SampleEcho / RoomHello.timed_datagrams / RoomConnection`，evidence_ids=[E-055]。原Karn路径在固定120ms链路无法采样，新增有界回显记录解决明确夹具；强丢包确认延迟退化，能力默认OFF，普遍收益未证明。

P-051：path_type=callflow。hello capability → v2握手/v3响应协商 → 每次可靠发送独立token及固定历史 → 远端回显收到标记 → 当前ACK验证序号和本地时间 → 原整数RTT/RTO估算 → 真实强弱网和手机开关验证 → 默认OFF与不可变归档。

## 复现与下一步

从 `E:/ballofball` 运行：

```powershell
& 'C:/Program Files/Python313/python.exe' ./work/network_scene_echo_clock_replay.py
& ./tools/dotnet/dotnet.exe run --project server/tests/Ball.DomainChecks.csproj -c Release --artifacts-path E:/ballofball/work/udp_timing_artifacts_20261013 -- --udp-timing
& ./tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release --artifacts-path E:/ballofball/work/udp_timing_artifacts_20261013
$env:BALL_ROOM_SERVER_DLL='E:/ballofball/work/udp_timing_artifacts_20261013/bin/Ball.RoomServer/release/Ball.RoomServer.dll'
& ./tools/dotnet/dotnet.exe work/udp_timing_artifacts_20261013/bin/Ball.RoomLoad/release/Ball.RoomLoad.dll 30 50 work/echo_off_repro.json actions 1000 udp-harsh timing-off
& ./tools/dotnet/dotnet.exe work/udp_timing_artifacts_20261013/bin/Ball.RoomLoad/release/Ball.RoomLoad.dll 30 50 work/echo_on_repro.json actions 1000 udp-harsh
& 'C:/Program Files/Python313/python.exe' ./work/test_room_udp_capture.py
& ./work/archive_udp_echo_timing.ps1 -VerifyOnly
```

下一步优先解析当前累计/选择ACK在乱序、队首丢失和分片时的等待，按官方缺失列表行为核对触发证据，并评估发送预算/拥塞与主线程等待。不得为了减少重传而接受更慢的操作确认，也不得为了更低延迟无依据降低所有RTO。整体仍需独立双手机、公网NAT、TLS/WSS、Wi-Fi/蜂窝切换、长跑多房间和持久恢复。
