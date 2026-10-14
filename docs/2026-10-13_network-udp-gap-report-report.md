# UDP 缺失序号恢复

日期：2026-10-13。范围沿用 [scope](../work/network_protocol_case/scope.md)：用户提供的官方 APK/SO、当前自建 C# 房间和 Unity 客户端。官方依据来自离线 ARM64 回放，不是官方服务器实时抓包。

## 结论

官方 ACK 处理会把 ACK 载荷中的缺失序号直接标记为当前时间，下一次 `Update` 立即重传。现有实现此前只有累计 ACK、32 位选择性 ACK 和“三个后续确认”的快速重传门槛，单缺口只能等待 RTO。本轮增加了可协商的自建 `GAP1` ACK-only 扩展：接收端列出有界缺口，发送端每个 pending 序号最多接受一次显式提前重传，重复报告不会产生重传风暴，旧客户端保持原路径。

## 官方证据

- `work/network_scene_retry_policy_replay.py` 与 `work/network_scene_transport_replay.py`：原生 `JeUdpClient::HandleAckMsg`（0x92868）解析缺失序号，设置对应段 due 为当前时钟；`JeUdpClient::Update`（0x93A74）在 due 到达时发送。
- `work/udp_gap_official_retry_recheck_20261013.json`：四组 RTT、缺口、回绕和重试策略原生回放通过。
- 官方路径边界：回放使用本地 socket、时钟、队列和分配器桩，没有官方线上流量。

## 修改

- `server/protocol/DatagramProtocol.cs`：新增 `DatagramGapReport`，magic 为自建 `GAP1`；最多 64 个序号，严格校验排序、范围、确认位和回绕。
- `server/protocol/room.proto`：`RoomHello.gap_reports` 能力位。
- `server/room/UdpRoomHost.cs`：服务端仅在握手声明后创建支持缺失报告的通道，并在握手 ACK 中返回能力标记。
- `unity_ball/Assets/Ball/Network/RoomConnection.cs`：客户端声明能力并等待握手确认后启用。
- `server/load/Program.cs`：新增 `gap-reports` 压测开关和指标。

## 验证

`server/tests/Ball.DomainChecks.csproj -- --udp-gap-report` 通过：

- 单缺口在初始 100ms RTO 前 40ms 触发恢复；关闭扩展时不会提前重传。
- 70 包缺口限制为每次最多 64 个序号，后续窗口继续恢复；覆盖 16 位序号回绕。
- 分片基线缺口恢复后只交付一次完整消息。
- 重复报告不重复催发；提前重传丢失后按 RTO 回退。
- 无效、未来、重复、乱序、截断报告和未协商旧端均不触发提前重传。
- 客户端 UDP 控制线程、ACK、快速恢复和取消测试通过。

完整 C#/Unity 回归和 50 客户端强丢包压测也通过。对照命令：

```powershell
& E:/ballofball/tools/dotnet/dotnet.exe run --project E:/ballofball/server/tests/Ball.DomainChecks.csproj -c Release --artifacts-path E:/ballofball/work/udp_gap_artifacts_20261013 -- --udp-gap-report
& E:/ballofball/tools/dotnet/dotnet.exe work/udp_gap_artifacts_20261013/bin/Ball.RoomLoad/release/Ball.RoomLoad.dll 30 50 E:/ballofball/work/udp_gap_off_harsh_20261013.json actions 1000 udp-harsh timing-off
& E:/ballofball/tools/dotnet/dotnet.exe work/udp_gap_artifacts_20261013/bin/Ball.RoomLoad/release/Ball.RoomLoad.dll 30 50 E:/ballofball/work/udp_gap_on_harsh_20261013.json actions 1000 udp-harsh timing-off gap-reports
```

| 模式 | 输入确认 P95 均值 | 重传 | 快速重传 | 显式缺口请求 | 处理输入 |
|---|---:|---:|---:|---:|---:|
| 关闭 | 450.42 ms | 49,802 | 4,480 | 0 | 14,692 |
| 开启 | 423.21 ms | 51,737 | 9,281 | 9,556 | 15,356 |

这组数据是 Windows loopback 上的确定性强丢包夹具，不等同手机公网结果；因此默认关闭，需在目标网络上重新测量后再决定是否打开。

在普通丢包夹具中，关闭/开启的输入确认 P95 均值分别为 98.51ms / 82.18ms，处理输入 26,640 / 28,375；重传 4,982 / 6,988。两组都通过房间负载检查，结果同样说明该能力以重传预算换取更短的缺口等待。

## Evidence → Finding → Path

| ID | Evidence | Finding |
|---|---|---|
| E-official | `work/udp_gap_official_retry_recheck_20261013.json`, `work/network_scene_retry_policy_replay.py` | 官方缺失序号会立即进入重传 due |
| E-checks | `work/udp_gap_full_checks_20261013.log` | 自建扩展边界、回绕、分片、旧端和控制线程检查通过 |
| E-load | `work/udp_gap_off_harsh_20261013.json`, `work/udp_gap_on_harsh_20261013.json` | 延迟收益与重传代价已量化 |
| E-unity | `work/udp_gap_unity_verify_20261013.log` | Unity 完整回归通过 |

另有 `work/udp_gap_android_20261013.log`：ARM64 IL2CPP 网络 APK 构建返回 0；构建后的 `unity_ball/Builds/Android/CellGardenNetwork.apk` 已生成。

Path：乱序到达 → 接收窗口生成缺口列表 → 协商的 `GAP1` ACK-only → 发送端校验并提前重传一次 → 可靠有序交付；重复/非法报告 → 丢弃并继续原 RTO。

## 未完成边界

尚未用两部独立手机和公网 NAT 测量该扩展，也没有把它默认打开。继续重点应放在手机 UDP 的真实弱网、高分身/持续吐球操作确认以及长期房间稳定性。

本轮结束时已用最新源码重建并重启项目本地服务：HTTP 业务 `7080`、房间/WS `7081`、UDP `7082` 健康检查均通过；当前进程记录在 `server/data/local-processes.json`。最新 Android ARM64 APK 已覆盖安装到 ADB 设备 `a402ea77`，应用启动日志显示正常进入 90Hz 请求路径。
