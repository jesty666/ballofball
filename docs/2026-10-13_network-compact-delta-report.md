# 局内实体移动紧凑增量

本轮为自建联机协议增加握手协商的实体移动差值。相同 80 个权威 tick、50 个视角的 4,000 个场景消息，总编码量从 5,515,064 B 降至 4,825,141 B，减少 12.51%；两种客户端逐次重建出的完整状态哈希一致。新版 APK 的手机关闭/开启/复测均约 60.46～60.47 FPS。手机实体数量和网络流量随对局变化，不能将全部实测差值归因于编码。开启后的场景提交间隔 P95 仍约 82～83 ms，延迟优化尚未完成。

范围沿用 [scope.md](../work/network_protocol_case/scope.md)，报告采用 `flavor=null`。这是自建服务器与 Unity 客户端的工程改动，没有新增官方 SO、服务端或 wire 协议结论。设置页暂缓。

## 协议与重建

`RoomHello.compact_deltas` 使用字段 3。服务器仅为声明支持的连接发送 `SceneDelta.motions`（字段 8）；未协商继续完整 `upserts`。WebSocket 和 UDP 均保存连接能力，新客户端默认启用，负载工具支持 `compact-off`。旧服务器忽略 hello 的新增字段后仍可发完整记录；本轮实测旧模式使用新版本客户端关闭能力，未启动历史服务器二进制。

`EntityMotion` 包含 entity_id、life_generation、坐标差值、速度差值、绝对 mass 和绝对 merge_tick。差值相对 delta 声明的 `base_state_id`，即使最新到达状态更晚也不能更换基准。静态 kind、owner、color 或 generation 改变、新出生、差值溢出时发送完整实体；仅当 motion 的实际 Protobuf 编码更小时选用差值。

客户端从当前或保留历史基准复制独立实体，再应用 checked 加法及绝对质量/合并 tick；支持速度、merge_tick 归零。删除、完整更新和 motion 共用实体变更去重。缺失基准、generation 错误、冲突、溢出、无效实体和错误哈希均拒绝，已提交读模型不变。完整 canonical SHA-256 校验和既有原子提交、插值、确认、历史限制保留；没有增加另一套简化状态哈希。

## 固定输入证据

两条路径来自相同模拟 tick 与 AOI，独立客户端分别经过序列化、解析、重建和哈希校验。每个消息包含完整 envelope；计数不含 datagram header、可靠重传或初始 baseline，也不测 CPU/分配。

| 指标 | 结果 |
|---|---:|
| 场景消息 | 4,000 |
| 紧凑实体更新 | 118,279 |
| 完整记录模式编码量 | 5,515,064 B |
| 紧凑模式编码量 | 4,825,141 B |
| 节省 | 689,923 B / 12.5098% |

fixture SHA-256：`1695b71f4ab04a4defacc58d00cea0e4fa11f506c612a6d93d8b2c479c5ca94`。来源：`work/compact_delta_server_verify_pass_20261013.log`。不能把 12.51% 表述为整条网络链路或手机帧率的改善比例。

## Android 同包对照

Xiaomi 22081212C，Android SDK 33，ARM64 IL2CPP Development、Vulkan、2712×1220、60 帧档。每组 50 席位（49 PC + 1 手机），初始质量 1000，持续移动、分身、吐球；负载约 60 秒，手机预热后采样约 30 秒。三次串行运行，无 Unity 构建或另一个负载 fixture 重叠。

| 指标 | 关闭 | 开启 | 开启复测 |
|---|---:|---:|---:|
| FPS | 60.470 | 60.464 | 60.466 |
| 分配/帧 | 25,892 B | 24,121 B | 23,479 B |
| GC 次数 | 25 | 24 | 24 |
| 窗口接收字节 | 5,578,156 | 5,060,792 | 4,797,348 |
| 可见球峰值 | 79 | 83 | 82 |
| 可见吐球峰值 | 331 | 307 | 295 |
| 紧凑更新数（连接累计） | 0 | 188,379 | 176,095 |
| 场景间隔 P95 | 68.47 ms | 82.92 ms | 82.11 ms |
| 主线程 Pump P95 | 2.912 ms | 2.454 ms | 3.400 ms |
| 全连接重传 | 284 | 30 | 75 |

来源：`work/compact_delta_mobile_{off,on,recheck}_20261013_mobile.json`。手机报告同时核对请求能力与实际非零/零 motion 数，确认协商生效。紧凑计数和重传是连接累计，收发字节、GC、分配和场景间隔是测量窗口。实体、流量和重传不同，且复测 Pump P95 变大，因此不声称整体 CPU、延迟或 FPS 提升。截图已检查，球体、皮肤、白色名字、彩豆和吐球轨迹正常显示。

## 正确性与回归

完整 `server/Verify.ps1` 通过：紧凑基准/生命周期/哈希原子性专项，双模式各 75 commits 的吃豆、吐球吞噬、分身、保护合并、敌方吞噬、死亡复活、延迟 generation 替换、刺爆和团队最终球测试，以及五项 Node 集成测试。Node 独立解析器重建 motion，并检查同房间已协商和未协商客户端。

50 人 harsh UDP 首次通过，权威频率约 25.00 Hz；400 次分身中 399 次执行确认、1 次明确 `resync_rejected`（slot 26/session 1/action 5），零其他失败、零未返回结果动作。该动作发生在重新同步期间，不能称为 400 次全部执行。客户端短停顿、替换 baseline、重连和有界状态窗口均通过。每个连接有双向延迟、抖动、突发丢包、ACK 丢失和重复，不包含带宽限速或公网链路。

50 人 30 秒 WebSocket 紧凑与关闭能力两组通过，各 400 次分身全部执行确认。紧凑组实际收到 3,472,424 次 motion，关闭组为零。Windows/Android 构建及 Unity 读模型复用、插值和预测回归通过，新 APK 已安装。

独立 60 秒 harsh UDP 复测通过，400 次分身全部执行确认、零同步拒绝，权威频率约 24.99 Hz。首次/复测的各客户端场景间隔 P95 平均为 193.30/187.58 ms，权威输入排队 P95 平均 2.18/2.31 ms，分身结果 P95 平均 432.91/444.21 ms。这是各连接百分位的平均值，不是全部样本的联合 P95。长尾动作延迟仍存在；复测通过不消除首次的明确拒绝事实。

本项目本地服务已恢复。真实 HOME 十秒后 `old_session=1 new_session=2 stale_actions=0`，观战恢复 target=6，应用 smoke processed=81。用户其他项目 Unity PID 25584 保持运行。

中间失败日志保留：首次编译的 `SceneDelta` 命名歧义已用 alias 解决；归零协议测试原先错误地假定该次 motion 必定比完整记录更小，修正为分别检查发送端尺寸选择和显式 patch 的归零语义。修正后完整回归通过，没有为了通过测试放宽运行时检查。

APK：[CellGardenNetwork.apk](../unity_ball/Builds/Android/CellGardenNetwork.apk)，61,364,517 B，SHA-256 `b41baccb621517ef420333e0f2a1fc59db08071980e7be832af25724a70b5113`。Unity build summary 的 totalSize 是构建报告统计，APK 身份使用实际文件长度与 SHA-256。

## 证据与复现

本轮 E-050 → F-100 记录协商、基准差值、完整哈希等价和固定编码量；E-050 → F-101 记录手机实测及其限制；P-046 记录从 hello 到服务器选择、独立重建、原子提交的路径。结构化记录见 [case-handoff.md](../work/network_protocol_case/report/case-handoff.md)，进度见 [timeline.md](../work/network_protocol_case/timeline.md)。归档脚本保存源码、协议 DLL、Python 解码字段、失败/通过日志、负载 JSON 与截图，以及 APK 身份；旧归档独立保留。

```powershell
./server/Stop-LocalServers.ps1
./server/Verify.ps1
./server/Sync-UnityProtocol.ps1
& ./tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release
& E:/unityhub_assets/2022.3.62f3c1/Editor/Unity.exe -batchmode -nographics -quit -projectPath E:/ballofball/unity_ball -executeMethod Ball.Editor.NetworkVerification.BuildAndroid -logFile E:/ballofball/work/compact_android_repro.log
# Wait for Unity completion and verify build success in the log.
& C:/Users/Administrator/AppData/Local/Android/Sdk/platform-tools/adb.exe -s a402ea77 install -r unity_ball/Builds/Android/CellGardenNetwork.apk
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/compact_off_repro.json actions 1000 udp mobile mobile-host=192.168.110.24 compact-off
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/compact_on_repro.json actions 1000 udp mobile mobile-host=192.168.110.24
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/compact_harsh_repro.json actions 1000 udp-harsh
./server/Start-LocalServers.ps1
./work/verify_network_background_android.ps1 -OutputName compact_background_repro
./work/archive_compact_delta.ps1 -VerifyOnly
```

后续继续处理 Protobuf/socket/渲染分配、上行与可靠动作确认延迟、重新同步期间动作拒绝、带宽/拥塞预算。PC 入站抓包覆盖仍不足；独立两手机、公网 NAT、无线切换、持续高实体和持久恢复未验收。WI-006 与整体目标保持进行中。
