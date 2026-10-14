# 联机场景记录复用验证报告

日期：2026-10-12。范围为自建客户端增量提交、原子状态校验、固定包分配对照与 Android 实际对局。本轮没有新增官方 SO 逆向结论，官方证据仍见[官方协议分析报告](2026-10-12_official-network-protocol-analysis-report.md)。完整联机目标继续进行。

## 已验证的结果

`ReplicatedScene.Apply` 已取消每个 Entity/PlayerView 更新的 `Clone()` 分配，改为客户端私有记录复用。完整候选通过摘要后才提交；验证失败不修改当前场景，下次可回收失败候选并恢复。消息提交后被修改、非零字段变为零值、彩豆同代次退出/进入 AOI、坏摘要、基线替换，以及未知 canonical 字段拒绝均通过回归。

固定数据集包括 800 球、2850 彩豆、600 吐球。180 次更新中，每次移动全部 1400 个动态实体；预热 20 次，测量 160 次。基线与增量编码数据的 SHA-256 在优化前后完全一致：

`3CDA7DBE80987D5FE0AF14497A1189FB2EA6542CE95C6DBDDCBC9B63015E8163`

| .NET 固定数据集指标 | 优化前 E-1 | 优化后 E-2 |
|---|---:|---:|
| decoded Apply 每提交分配 | 101556 B | 712 B |
| ParseFrom + Apply 每提交分配 | 235897 B | 135020 B |
| decoded Apply P95 | 2.687 ms | 1.224 ms |
| ParseFrom + Apply P95 | 2.332 ms | 2.456 ms |

同一数据集下，decoded Apply 分配下降约 99.3%，包含解析的分配下降约 42.8%。Protobuf 解析仍创建消息对象，712 B 不代表整个网络接收路径的分配。

CPU 耗时不构成稳定提升结论：最终代码在 E-3 并行构建期间的 encoded P95 为 3.821 ms，另一次最终包回放为 2.325 ms；停止构建与应用负载后 E-2 为 2.456 ms。保留这些记录，不能仅挑选最快样本声称解析性能改善。确定收益是分配减少，CPU 上限仍需更长的隔离基准。

## 真实应用与手机对局

完整服务端校验通过 `BALL_NETWORK_SERVER_VERIFY PASS`。Windows 与 Android 的真实应用流程分别通过 `processed=79` 与 `processed=78`，覆盖注册登录、在线列表、房间开局、操作结果、设置、自动重连、观战、匹配与退出账号，运行现有 UI/HTTP/WebSocket 路径。

49 个电脑客户端加 1 台手机的 55 秒负载通过，初始质量 1000。电脑客户端处理输入 56855 条，拒绝 0，提交状态 66930 次，重基线和 fresh-ticket 重连成功。所有电脑视图的球峰值 171、吐球峰值 434。tickRate=24.867 的分母包括末尾拉取手机报告的等待，不能当作纯服务器 tick 性能计时。

手机预热 5 秒、采样约 30 秒，采样后截图。设备为 Xiaomi 22081212C、Vulkan、2712×1220，使用 Android ARM64 IL2CPP 开发包。

| 手机指标 | E-6 当前样本 |
|---|---:|
| 帧数 / 时间 | 1815 / 30.0018 s |
| 帧间隔 P50 / P95 / P99 / 最大 | 16.61 / 18.36 / 18.87 / 29.40 ms |
| Pump P95 / P99 | 1.574 / 1.734 ms |
| Render 提交 P95 / P99 | 0.866 / 1.017 ms |
| 对局 Update P95 / P99 | 2.448 / 2.674 ms |
| AOI 内球 / 吐球峰值 | 82 / 298 |
| 实际绘制带皮肤球峰值 | 31 |
| 有效分配均值 / GC 计数差值 | 14327.55 B/帧 / 58 |
| 接收 / 发送 Protobuf payload | 5007078 / 67567 B |
| 接收 / 发送 envelope | 1483 / 1484 |
| 服务器 tick 跨度 | 255 → 1005 |

帧间隔包含帧率控制与等待；渲染提交不包含 GPU 时间；字节不包含传输头。上一轮手机样本约 18162 B/帧，但实体轨迹、提交数与接收字节不同，不能把手机分配差值全部归因于记录池，或给出严格的真机优化百分比。

![手机实际对局](../work/room_android_profile_record_pool_mobile.png)

## 实现与协议边界

- 双字典保留 candidate/committed 关系。未修改记录可共享引用；清理 staging 时按 ID 和 `ReferenceEquals` 判断，只有不再属于 committed 的记录才能回收。失败候选也遵循此规则。
- Entity 池上限为 `64*16 + 10000 + 1024 + 64 = 12112`，PlayerView 池上限 64。回收玩家记录时清除昵称引用。
- 复制显式覆盖全部当前字段，包括零值，不使用 `MergeFrom`。输入消息记录与已提交私有记录不共享可变对象。
- 新记录复制前校验。保留的私有记录此前已校验；增量不能改变配置，因此取消对全体保留记录的重复格式校验。候选视野、玩家总数、身份与完整 canonical hash 仍在提交前检查。
- `room.proto` 的 canonical 契约要求拒绝未知字段。已知字段副本和源消息的 `CalculateSize()` 不同则明确拒绝 Entity/PlayerView，ViewRect 同样处理，不静默丢弃未知字段。这是版本 1 契约的执行，不是通用 protobuf 前向兼容策略。
- 基线配置变化重新校验全部新记录，成功后再分配表现数组。旧版本、坏摘要、重复变更等原子校验继续有效。

主要源码：[ReplicatedScene](../unity_ball/Assets/Ball/Network/ReplicatedScene.cs)、[回归与固定包基准](../server/tests/SceneLoadChecks.cs)。`server/client` 与 Unity 编译同一客户端源码。

## Evidence → Finding → Path

以下编号仅属于本报告，不替代官方逆向 case 的证据编号。

| ID | 证据文件 | SHA-256 |
|---|---|---|
| E-1 | `work/network_record_pool_before_packets.log` | `A51A44285AB6764F6445F9417AD796B2D82BB20ADE75B2E6F9228ABF9EAD7FEC` |
| E-2 | `work/network_record_pool_final_isolated_packets.log` | `478829F337D00242F5449C33FF6B51C1FF567F7A5A3BDA574164E23929CDAB7E` |
| E-3 | `work/network_record_pool_final_verify.log` | `F0666E5487AB244A9B619F28A7777AE11D37A34A81626BB1AB0A4DD5BC5FF124` |
| E-4 | `work/network_record_pool_final_windows_smoke.log` | `293A342E2F0FDE6F5C55A045E071FC02A2981174C1B519FD5BE86D43020165F3` |
| E-5 | `work/network_record_pool_android_smoke.log` | `F76ED65376A1645B2819B4948A69DAA153E7715936F8B1DD276109FBB42A8B71` |
| E-6 | `work/room_android_profile_record_pool_mobile.json` | `9E3DDA52DC6F0B19E28B349AC68791C1E9D2B5C1D4CF62EFDC716669255EDB92` |
| E-7 | `work/room_android_profile_record_pool_mobile.png` | `5A721453C739002EB4640045D3E62E63DB6A82E8B84C89B115B0C119450D1A16` |
| E-8 | `work/room_android_profile_record_pool.json` | `ACAAB69D09CD48DA7F52F7A584485D09238EA00DCE160FD2E349859148A70F59` |

**F-1，validated**：同一固定包 fixture 下，客户端私有记录复用显著减少分配；依据 E-1/E-2。全部输入包编码 hash 和测量规模相同。耗时数据未证明 encoded 路径稳定加速。

**F-2，validated**：本轮没有破坏已覆盖的原子提交、输入隔离、AOI 和应用流程；依据 E-2/E-3/E-4/E-5。回归包括拒绝未知字段、失败候选恢复和 source mutation，不仅是能够启动。

**F-3，validated with bounded scope**：当前手机完成该 50 席位场景中的真实对局渲染与持续操作；依据 E-6/E-7/E-8。AOI 和实际绘制数量不同，未验证持续 800 球手机画面。

**P-1**：解析 envelope → 清理 staging 中退役的私有记录 → 复制并校验新记录 → 校验候选全集 hash → 切换 committed → 投影到表现数组 → 确认状态提交。拒绝路径保留 committed，下一次 staging 清理可复用失败候选。

**P-2**：隔离权威房间 → 49 个桌面输入源 + 1 个真实手机客户端 → 正常分身吐球/移动 → 应用 Pump 与 Render 采样 → 采样结束后生成 JSON 与截图。

## 复现与构建

要求现有 .NET SDK、Unity 2022.3.62f3c1、Android 工具链和设备 `a402ea77`。固定包基准不需要手机；历史优化前日志已归档，当前源码执行生成优化后结果。临时入场票据由负载程序生成，推送/读取后删除，报告不含票据。

```powershell
Set-Location E:/ballofball
& E:/ballofball/server/Verify.ps1
& E:/ballofball/tools/dotnet/dotnet.exe run --no-build --project server/tests/Ball.DomainChecks.csproj -c Release
& E:/ballofball/tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release
& E:/ballofball/tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 55 50 E:/ballofball/work/room_record_pool_recheck.json mobile 1000
```

Unity 构建入口为 `Ball.Editor.NetworkVerification.BuildWindows/BuildAndroid`。最终包 `unity_ball/Builds/Android/CellGardenNetwork.apk` 已安装并用于 E-5/E-6/E-7/E-8，大小 61233527 B，SHA-256：

`153F2739296F941DD74186DDFFF897EF9B5E24DB36B832918242CA3A6E79CB25`

源码身份：`ReplicatedScene.cs` 为 `52238F18A17DB100BD03CEC4D1CEF71D9761596566F010EFEF43E07D65F0761B`；`SceneLoadChecks.cs` 为 `7DD0D3FA94E3FF8F027F957CB3CD9C41827D75B847927B3CCD981541B9C4F839`。

后续继续处理 Protobuf 解析、canonical 摘要成本、持续高碎片和吐球负载、实际移动响应与吞噬表现，以及后台恢复、公网弱网和生产 TLS/传输。数小时长跑、双手机独立网络、生产 Linux 容量与可靠 UDP 仍未完成；本轮不能作为完整联机目标已实现的结论。
