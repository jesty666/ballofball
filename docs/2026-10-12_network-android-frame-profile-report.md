# Android 联机帧时间采样报告

日期：2026-10-12。范围为自建权威房间、共享 Unity 客户端和 Android 真机；本轮没有新增官方协议逆向结论。完整联机目标仍在进行中。

## 本轮结果

最终 Android ARM64 IL2CPP 开发包与隔离房间联跑通过：49 个电脑客户端加 1 台手机占满 50 席位，每席位初始质量 1000，连续移动、分身和吐球。电脑客户端还执行暂停消费后的重基线及 fresh-ticket 重连。手机通过已有应用对局渲染路径显示名字和已提取的官方皮肤，先预热 5 秒，再采样 30 秒；截图在采样结束后生成。

| 手机指标 | 最终样本 |
|---|---:|
| 设备 / 图形 API / 分辨率 | Xiaomi 22081212C / Vulkan / 2712×1220 |
| 采样数 / 实测时间 | 1815 帧 / 30.0075 秒 |
| 帧间隔 P50 / P95 / P99 / 最大值 | 16.52 / 18.50 / 19.27 / 28.56 ms |
| `RoomConnection.Pump` P95 / P99 | 1.62 / 2.12 ms |
| `WorldRenderer.Render` 提交 P95 / P99 | 1.00 / 1.29 ms |
| 网络对局 Update P95 / P99 | 2.65 / 3.59 ms |
| 手机同步 AOI 内球 / 吐球峰值 | 84 / 292 |
| 实际画面绘制的带皮肤球峰值 | 28 |
| Protobuf 接收 / 发送字节 | 4371467 / 62979 |
| Protobuf 接收 / 发送 envelope 数 | 1399 / 1401 |
| 有效 `GC Allocated In Frame` 均值 | 18162 B/帧 |
| `GC.CollectionCount(0)` 差值 | 64 |

帧间隔包含系统/Unity 的等待与帧率控制，不是纯 CPU 时间。渲染提交计时不包含 GPU 执行时间。字节数是 Protobuf payload，不含 TCP、WebSocket、HTTP 或 TLS 头。GC 指标是运行时计数，不表示每次都产生可见停顿。AOI 内球数也不等于画面中实际绘制的球数。

电脑侧 55 秒负载通过：56415 条已处理输入，0 拒绝，重基线/重连成功。所有电脑客户端视图的球峰值170、吐球峰值407。JSON 中 tickRate=24.889Hz 的分母包含结束时拉取手机报告的时间，不能把它当作纯服务器 tick 计时。上述数据没有证明手机能持续绘制800个球，也没有证明其他手机或公网环境的性能。

## 实现变化

- `RoomConnection` 增加只读收发 payload 字节/envelope 计数，并复用有界接收 `MemoryStream`；按实际长度解析，取消每包 `ToArray` 副本。队列上限和原子状态校验保持有效。
- `BallApplication` 开发包增加 Pump、渲染提交、对局 Update 的 CPU 计时；联机分支接入已有五秒日志指标。
- `NetworkApplicationProfile` 仅在开发构建并显式开启 `ballNetworkProfile` 时安装，使用既有对局 UI/Input/Renderer。采集数组固定容量，录制阶段不截图、不生成逐帧 JSON。
- 负载程序新增 `mobile` 模式，自动生成30秒入场票据、推送临时配置、设置 ADB reverse、启动手机并拉取报告和截图。电脑临时票据文件推送后删除，手机文件解析后删除；报告不包含票据。
- 房间全席位同出生质量改为显式 `MatchConfig.UniformStartMass`：权威房间启用，单机默认保持仅0号玩家使用调试质量。全席位质量与单机默认规则都有回归断言。

接收缓冲复用取消了明确的每包缓冲分配，但不能根据本轮手机样本声称总分配或GC已下降。优化前后实体轨迹、状态提交频率和网络字节不同：第一轮57球/1336152接收字节，复测62球/1930191字节；最终皮肤场景84球/4371467字节。后续应在固定包回放下比较分配，再处理解析、复制记录、hash和UI分配。

## Evidence → Finding → Path

本文的证据编号仅用于本报告，不属于官方逆向 case 的 E-001…编号。

| ID | 原始证据 | SHA-256 |
|---|---|---|
| E-1 | `work/room_android_profile_final_mobile.json` | `E158AA4C0735D84B7E63E219843246CE09D2B3501F829BA581637E04E83FCD12` |
| E-2 | `work/room_android_profile_final.json` | `49039F14BB09B837A4B7ECF8CB3DC2EE0DE950D6E77683612DFAC532A385A738` |
| E-3 | `work/network_mobile_profile_server_verify.log` | `D95015D66F6E4FCBDA5687CE8645FE1CA88E22315BB2308882B730F887A87B92` |
| E-4 | `work/unity_network_android_profile_final.log` | `C87E1E9F5C8101F8C1A8DA5E906C8099B4386473B6328CE159BA3A5048CEADFA` |
| E-5 | `work/room_android_profile_final_mobile.png` | `22942D7278D8060DFB0819EE7CC31C60B121D5F4C121E201D7781EAD1B7B238F` |

**F-1（validated，high confidence）**：本机50席位网络场景、手机正常分身吐球和官方皮肤绘制链路可持续提交；依据 E-1/E-2，位置为 `NetworkApplicationProfile`、`BallApplication`、`RoomConnection`。手机采样751个服务器tick跨度，采样时间30秒，提交状态持续增长。验证范围是当前设备上的短时场景。

**F-2（validated，high confidence）**：整体内存分配仍值得优化；依据 E-1，其有效均值约18KB/帧、GC计数差值64。位置为接收解析、`ReplicatedScene.Apply`、名字/UI/渲染路径；没有凭该整体指标断言某一个模块占比最高。

**P-1**：负载程序提供50人房间与一次性票据 → 手机读取并删除配置 → `EnterProfileRoom` 接入现有应用 → `RoomConnection.Pump` 校验/提交场景 → 实际 Input/WorldRenderer/HUD 工作 → LateUpdate 记录帧间隔和CPU/GC指标 → 停止采样 → 保存JSON及截图 → 返回主页。

## 复现

需要 USB 连接当前设备 `a402ea77`，已安装开发APK，并已构建房间程序。负载程序自动启动并关闭随机本机端口的隔离房间，不使用常驻业务房间，也不修改账号数据库。

```powershell
Set-Location E:/ballofball
& E:/ballofball/tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release
& E:/ballofball/tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 55 50 E:/ballofball/work/room_android_profile_recheck.json mobile 1000
Get-FileHash work/room_android_profile_final_mobile.png -Algorithm SHA256
```

输出为指定的房间报告，以及同前缀 `_mobile.json` / `_mobile.png`。第五参数控制测试房间初始质量，省略为16000；`mobile` 要求50席位和至少50秒时长。初轮手机JSON虽然完成，截图未生成导致初轮整体负载失败；修复为采样后离屏截图后，最终整体负载与图片均通过，不把初轮失败改写为成功。

## 构建与后续

最终APK为 `unity_ball/Builds/Android/CellGardenNetwork.apk`，大小61229164字节，SHA-256 `899B297392097366AB678FB5F66086D126B81FB22F57E2821271E1133305755F`。完整服务端验证、Unity序列化/插值/状态缓冲检查及Android构建通过，最终手机压力和截图已使用该包。

下一步是固定数据包回放的分配对照、持续高碎片/吐球场景、Android后台恢复、独立设备网络延迟、服务器CPU/发送字节诊断，以及生产WSS/TLS与可靠UDP传输。当前实验不支持宣称完整联机目标或全设备60FPS已经完成。
