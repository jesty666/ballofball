# Mac 联机审查与双手机验证

后续针对轻微网络波动的呈现优化，见 [网络波动下的画面平滑](2026-10-15_network-jitter-smoothing.md)。本报告保留第一轮 IPv6/稳态验证与安装包证据。

日期：2026-10-14～15。用户关注移动卡顿、瞬移和操作延迟。本轮对照 `docs` 的协议设计，审查实际 Unity 客户端、Node 业务层、C# 权威房间和 UDP 传输，再用回归、实际客户端与真实 Android 设备验证。

## 架构结论

保留现有职责划分：Node 处理账号、大厅和一次性票据，C# 以 25 Hz 推进权威模拟，Unity 接收场景并进行表现插值和有限自移动预测。UDP 的可靠输入/动作/基线通道与 latest 场景通道分开，WebSocket 作为回退。发现的问题主要来自显示连续性、准入调度和失败恢复，不能仅靠增加重传次数或预测时长解决。

`room.proto` 定义 Protobuf 应用消息，`DatagramProtocol.cs` 定义 UDP 头、ACK、重传、分片和独立 latest 序号空间。当前本地开发是 HTTP/WS 与未加密 UDP。2026-10-16 新增自建 `packed_owned_physics` 显式协商与有界无损镜像打包，原始规范哈希不变；没有实现官方 Zstandard 分支，自建打包和紧凑增量编码都不表示官方 wire 兼容。公网 TLS/NAT 验收仍与本轮局域网验证分开。

## 已修复的问题

| 问题 | 修改前的证据或触发条件 | 当前处理 |
|---|---|---|
| 新快照使自有球回拉 | 旧源码确定性复现：最终显示点从 10.2 回到 10.0，捕获只保留插值点，漏了预测偏移 | 捕获和绘制共用最终显示位置计算；停止偏移平滑衰减，新生命、基线和观战隔离旧预测 |
| 一个房间准入阻塞全局 UDP | 共享收包循环等待房间 Attach；旧 DLL 对已关闭房间 Hello 抛错后全局收包结束，健康房间也无法回复 | 64 槽队列、4 个可等待退出的准入 worker；输入/ACK 收包继续，失败只清理当前 peer |
| 未准入 ACK 被当成成功握手 | peer 等待 actor 时重传 pump 可发送 ack=0，客户端提前结束连接等待 | actor 在实际接受会话后标记准入；待准入 peer 不发 ACK、不处理应用输入；实际 ConnectAsync 回归验证等待到准入才成功 |
| UDP 回退重用失效票据 | UDP 已消费一次性票据，但下行握手丢失；WS 重用旧票会被拒绝 | 回退重新申请同房间、同角色的新票；取消不申请新票、不继续连接 |
| 静默断线后画面永久冻结 | 旧源码静默 20 秒仍 connected=true、Failure=NULL；普通 UDP ACK 不证明房间仍活着 | 有效会话消息和 3 秒房间心跳续活，静默 15 秒触发现有重连；正常终局、后台释放不误判 |
| 玩家退房后的业务恢复冲突 | 开局 A/B，B 退出，再恢复业务；删减名单与宿主原始准入名单冲突，旧逻辑将运行房间降为 waiting | 持久保存不可变开局规格；恢复仅通过一次 GET 核对既存宿主身份与规格，不发送会创建新局的 POST；缺失权威房间则结束并释放席位 |
| 观战历史耗尽后拒绝合法玩家 | 256 个账号历史使已有玩家也无法重连，尚未入场的预留玩家也会被拒绝 | 仅限制未知新增观战账号；已有账号和固定成员可重连/首次接入，资源仍有界 |
| checkpoint Flush 和 IO 失败 | 移除最后 pending 与标记 writing 间有竞态；IO 异常使写线程退出，后续 Flush 挂起 | 排空状态同锁观察；写失败明确报告，写线程保留，后续成功可恢复；关闭始终取消并等待线程 |
| 终局重复写盘与分身指标失真 | 固定终局 tick 每 40 ms 重写快照；累计 split_seq 被每条后续移动重复计数 | 同 tick 周期 checkpoint 只捕获一次；分身指标按实际新动作计数 |
| latest 分片序号边界 | 超过半个 ushort 周期的小包后，大包重组头过旧，后续分片被丢弃 | 小包也推进重组头，回归覆盖半周期、完整回绕与再次分片；属于传输边界验证，不声称本次短局观察到该故障 |
| IPv6 UDP 回包源地址变化 | Mac 的 `::` UDP 监听向手机发送时选用临时 IPv6，和票据公布的稳定地址不同；connected UDP 客户端会过滤下行，首轮基线无 ACK | HTTP/WS 保留 `::`；本地 IPv6 启动入口通过独立 `BALL_UDP_BIND_HOST` 将 UDP 绑定到公布的稳定地址，保证回包来源一致 |
| Unity WebSocket IPv6 握手失败 | Mac 实际应用在 IPv6 WS 升级失败；Unity 自带 Mono 的独立探针捕获 `Host: ::1:端口`，缺少 IPv6 方括号，400 响应复现同一异常栈 | IPv6 WS 显式设置 `Host` 为 URI 的 `Authority`，发送 `[IPv6]:端口`；独立 Mono 探针升级 101 并进入 Open，DNS/IPv4 保留原行为 |

相关实现：`unity_ball/Assets/Ball/Network/{RoomConnection,RoomConnector,NetworkPrediction,ReplicatedScene}.cs`、`Runtime/Presentation/WorldRenderer.cs`、`server/room/{UdpRoomHost,RoomActor,RoomCheckpointStore}.cs`、`server/business/src/{lobby,database}.ts` 和 `server/protocol/DatagramProtocol.cs`。

## 自动与 Mac 验证

- C# 现有传输、重传、输入、场景复制、动作与生命周期检查通过；新增显示连续性、静默恢复、一次性票据回退、准入历史、共享 UDP 调度和 checkpoint 回归通过。
- Node 业务、持久化和真实 C# 房间集成 14 项测试通过；包括两玩家退房后恢复、原始名单、新旧数据库、身份/规格冲突和查完宿主消失不重建的场景。
- 50 个真实共享客户端、30.012 秒、初始质量 16000、双向 UDP 丢包/重复/乱序 fixture：权威 24.992 Hz，处理输入 30,180、拒绝 0，400/400 分身操作确认；重基线、短/长停顿和重连恢复通过。此处是 Mac 上的桌面负载，不是 50 台手机。
- Mac ARM64 客户端完整应用流程通过：注册、好友、邀请、房间、后台恢复、重连、观战和匹配；`BALL_NETWORK_APPLICATION_SMOKE PASSED processed=77`。
- 普通 Android APK、独立 Android 调试 APK和 Mac ARM64 客户端构建通过。调试 APK 为 `org.cellgarden.macdebug` / `Cell Garden Debug`，与旧 Windows 签名的原版共存，不删除原版数据。

日志：`work/network-ipv6-server-verify.log`、`work/network-mac-review-server-final.log`、`work/network-mac-review-business-final.log`、`work/network-mac-review-udp-handshake-final.log`、`work/network-mac-review-checkpoint.log`、`work/network-mac-review-udp-loss.json`、`unity_ball/Builds/mac-network-smoke-review.log`。旧源码的显示/静默复现保存在 `work/client-audit-pre`。

## 双手机真实设备验证

设备为 Xiaomi 23113RKC6C（Android 16）和 Xiaomi 22081212C（Android 13），通过同一局域网访问 Mac。脚本为 `tools/verify-dual-android.py`，只操作独立调试包，用真实业务账号和票据进入同一个团战房间，并持续维护 presence。报告不写入密码、票据或会话令牌。

随后测试目标改为 Mac 的全局 IPv6 地址 `2409:8a38:80a0:c8a0:1ca0:7d8e:2cd0:e9e2`。两手机到该地址的路由均为同一 `/64` 的 `wlan0` 直连；用户选择先测同 Wi-Fi 的全局 IPv6，跨运营商 WAN 不在本轮结果中。

客户端 UDP 原先固定 IPv4 socket，现按实际 literal/DNS 地址创建 IPv4/IPv6 socket；服务端支持 IPv6 与双栈 UDP，业务/WS/UDP URL 自动补 IPv6 方括号。真实 `::1` UDP/WS 的基线、移动、取消与 IPv4 对照通过。带时间戳可靠数据报的分片按 1280 字节 IPv6 基础 IP/UDP 预算限制，新旧头仍互通；1196～1200 字节单包采用已有 v2 头，大消息缩小分片，避免改变旧 peer 的分片总长度规则。最低 MTU 依据 [RFC 8200 §5](https://datatracker.ietf.org/doc/html/rfc8200#section-5)；该预算不替代实际路径 MTU 验收。

首轮 IPv4 标准 50 席位（2 真人、48 AI）样本保留在 `work/dual-android-udp-20261014-current`：两机约 60 FPS、输入确认 P95 为 34.22/50.32 ms、状态间隔 P95 约 51 ms、拒绝 0；Android 13 自动输入未完成汇合，分身阶段未覆盖，因此没有记为完整功能通过。后续双机诊断采用本轮唯一房间的隔离 2 真人、0 AI、质量 1000、种子 4364，初始相距约 0.576 单位；它验证双机动作与传输，不代表标准 50 人容量。

首轮 IPv6 记录为失败（`work/dual-android-ipv6-udp-20261015`）：Android 13 锁屏暂停，Android 16 进入测试房间失败，服务端基线全部未确认。随后内核源地址选路探针确认 `::` 向手机回包时选用 `…:8931:89b0:1a9:974a`，具体绑定稳定地址后保持 `…:1ca0:7d8e:2cd0:e9e2`；证据为 `work/ipv6-udp-source-selection.json`。探针不发包，后续真机重跑用于验证实际传输。

等待手机恢复调试连接期间，Mac 完整应用的 IPv6 业务 HTTP/主玩家 UDP 已能进入对局，但辅助 WS 连接失败。使用 Unity 自带 Mono 的独立 TCP 头捕获进一步确认 IPv6 `Host` 缺方括号，修正后 101/Open；证据在 `work/mono-ipv6-ws-diagnostic`。生产入口独立 UDP 绑定/默认兼容/无效配置/正常退出专项通过，记录在 `work/ipv6-udp-bind-env-check.json`。

修正 IPv6 源地址和 WS Host 后，最新 Mac ARM64 完整应用流程已通过（`unity_ball/Builds/mac-network-smoke-ipv6.log`，`BALL_NETWORK_APPLICATION_SMOKE PASSED processed=77`）。实际游戏截图覆盖对局、后台恢复、重连、观战与匹配。

最新普通/独立调试 APK 已重新构建并通过签名验证，各约 77.5 MiB，ARM64、最低 API 25、目标 API 35。两手机已实际升级同一独立调试包，Android 本机 `base.apk` SHA-256 都为 `b095207b1942f96b762d7e19ba8b498078e651e61a2c3de4335359f896923c25`；构建记录在 `work/ipv6-build-artifacts.json`，设备哈希在各轮 `summary.json`。

UDP 与直接 WS 双机测试均完整通过，`performanceFindings` 为空。每轮独立创建本轮唯一房间与新票据，WS 轮清空 UDP endpoint，直接验证 IPv6 WS；没有复用 UDP 已消费票据。每台默认 15 秒汇合预热、30 秒帧采样；脚本循环执行移动、停止、分身和持续吐球阶段。

| 传输 | 手机 | FPS | 输入确认 P95（ms） | 场景提交间隔 P95（ms） | 对方可见帧/采样帧 | 拒绝输入 |
|---|---|---:|---:|---:|---:|---:|
| UDP | Android 16 | 60.13 | 49.17 | 50.86 | 1804/1804 | 0 |
| UDP | Android 13 | 60.47 | 50.34 | 51.33 | 1815/1815 | 0 |
| WS | Android 16 | 60.13 | 33.71 | 50.68 | 1804/1804 | 0 |
| WS | Android 13 | 60.48 | 65.90 | 51.85 | 1815/1815 | 0 |

- UDP：权威推进约 25.050 Hz，双机测量窗口重叠 749 tick；服务器处理输入 2288、拒绝 0、分身 6、吐球 199。
- WS：权威推进约 25.060 Hz，双机测量窗口重叠 748 tick；服务器处理输入 1914、拒绝 0、分身 5、吐球 168。

UDP 两机全连接重传数为 0/1，最终 RTO 均为 30 ms。双方实际同房间、控制不同席位，采样期权威 AOI 对方可见率为 100%；移动提交、截图及服务器动作计数证明真实双机互动。计数是权威 AOI，可见率不表示逐帧网络到达，动作结果不等同于触摸到画面延迟。输入结果分布与输入/重传计数包含预热；FPS、场景提交间隔和 AOI 帧使用 30 秒采样。两协议来自独立随机采样，不能把数字差异归因于唯一协议，也不逐阶段宣称延迟已经验收。 WS 轮服务器另计 `supersededInputs=379`，`inputResultsSent=2293=processedInputs 1914+supersededInputs 379`，说明已有调度合并了连续意图；这类结果不算输入拒绝，报告未按手机细分，不能把 Android 13 较少的 processed 数字解释为丢包。

原始记录：`work/dual-android-ipv6-udp-20261015-fixed`、`work/dual-android-ipv6-ws-20261015-fixed`。两轮功能/体验指标分别评估，正常退出后出现的未消费场景积压属于尾段，不能解释成测量期间卡顿；本轮唯一测试房间均清理完成。

Android 13 手机自身 HTTP/UI 的完整应用验证通过：`BALL_NETWORK_APPLICATION_SMOKE PASSED processed=76`，注册/登录、好友邀请、开局、重连、观战、匹配与退出均使用本机全局 IPv6；与双机 profile 从 Mac 申请票据的路径分别验证。恢复标记为 `old_session=1 new_session=2 stale_actions=0 device=False`，生命周期 pause/resume 是现有开发测试的模拟调用，不能扩大为实际系统 HOME、息屏或网络切换验收。报告、只含启动 PID 的 Unity 日志与各页截图保存在 `work/android13-ipv6-ui-20261015-fixed`。 测试结束两台已恢复普通 `Cell Garden Debug` 首页，本轮诊断房和完整流程创建的房间均已释放，原 `org.cellgarden.offline` 保留，IPv6 服务健康并继续运行；最终首页截图和清理记录在 `work/dual-android-final-home-20261015`。

## 2026-10-16 物理镜像打包真机对照

`work/owned-wire-20261016/android-old` 与 `android-new` 使用同一台 Android13、同一个新房间宿主、独立固定种子4364/质量140的两成员团战 fixture；只有一个真实渲染客户端，另一成员不接入。每轮预热2秒、测量30秒，双向注入固定 mild UDP 延迟序列。原始动作、吐球和分身校验均通过。此测试绕过业务匹配，不能代替正常入口、满员或跨公网验证。

旧 APK SHA 为 `af27259748a07e10226e167e86501fba9155f18376fc66216bf81f343c4b0f90`，新 APK 为 `2ef4b07ccab5090cfa7a86fd93c7f54c4bfe9d0764916eef1b36c5cec380cd04`；预检实际读取已安装 `base.apk` 的 SHA。旧包报告没有打包能力字段，保持 unavailable；服务端本局计数确认919条场景全部为原始镜像。新包报告与服务端计数都确认启用打包，919条镜像的原始等价字节为1,134,965，实际镜像 payload 为367,060字节（不含其余场景字段、UDP头或重传）。

| 真机30秒独立运行 | 旧包 | 新包 |
|---|---:|---:|
| 平均 FPS | 60.49 | 60.49 |
| 帧间隔 P95 / P99（ms） | 19.46 / 20.61 | 19.94 / 21.49 |
| 全进程托管分配均值（B/frame） | 13,248 | 12,289 |
| Gen0 GC | 12 | 10 |

两轮都保留全部动作瞬态，低体积分身阶段确有移动覆盖。未记录目标帧率设置，场景轨迹也不是逐 tick 配对，因此比较保持描述性：不能据此宣称帧时间或手感改善，分配和GC也不是某个函数的独立归因。新旧完整 raw、真实安装哈希、删除前本局首次场景 handoff 分项及比较限制见 `android-comparison.json` 与各轮 `wrapper-result.json`。

正常 Mac+Android 入口的 `mac-android-normal-packed-v1` 在手机注册后等待截图文件时超时；`v2` 复用局内 profile 截图时访问了主页尚不存在的 gameplay camera，发生 NullReferenceException。两次都尚未释放匹配 barrier，原始 FAIL 完整保留。最终独立验证组件按 [Unity 6.3 截图 API 文档](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/ScreenCapture.CaptureScreenshotAsTexture.html) 在 `WaitForEndOfFrame` 后获取完整屏幕纹理并显式写 PNG，不依赖局内相机；只在测量前后截图，不改生产玩法、物理或采集窗口。后续结果必须引用新的独立运行目录。

修复后的 `mac-android-normal-packed-v3` 使用一台真实 Mac 与 Android13，通过打包默认的 IPv6 7080 端点、正常主页 UI 进入同一个自由60席匹配，实际2个人类客户端，其余为普通 AI。两端均完成45秒窗口，owned/independent/action/packed 能力均实际协商；没有 endpoint/factory override、Profile 或内部房间 fixture。手机约60.52 FPS，Mac约58.98 FPS，P99帧间隔分别22.21/21.15ms，均无 session 变更。

全部5,622帧均保留。相机视口与物理地图交集在每一帧都被已提交 Scene.View 完整覆盖；这是几何覆盖检查，不是全实体或像素 oracle。无提前绘制出生、重复自有球稳定ID或未知ID行；出生观察器的初始高速锚点冻结为0，吐球/分身原始观察校验没有失败。低体积分身阶段仍有手机706、Mac990对符合原 `speed>=1wu/s` 定义的移动样本，原地冻结比例均为0。

本轮整体依旧 FAIL：手机727帧、Mac710帧没有自有球，两端各4次重生，连续动作覆盖因此不完整。没有删掉死亡、墙边或慢帧，也没有降低覆盖门槛；不能把局部观察器通过扩大成全局手感通过。完整结果见 `normal-v3-review.json`、`normal-v3-offline-analysis.json` 和原始 v3 双端目录。

上述正常匹配使用 v3 APK `e43b08c83af71ed98388fe8d39020ed3ae4962002340e67b5b4e87b06e233918`，归档 `work/owned-wire-20261016/artifacts-v3/apk/CellGardenNetworkDebug.apk`。相较上述新旧 profile 的 v1，新 v3 仅修改开发验证截图；Mac归档中的 Domain/Network/Protocol DLL逐字节相同，Runtime DLL因验证组件变更而不同。不能将 v1 的30秒 profile误写为v3 APK的直接采样。当前宿主已升级，已有业务数据库在停进程后物理备份，业务代码、数据 schema 和原密钥没有变更；健康与部署记录见 `deployment-validation.json`。

最后恢复普通应用时，Android13 仍保存早期 IPv6 地址，因此出现检测/自动登录超时。先核对历史部署记录，再比较历史停机备份与当前 PostgreSQL `pg_control` 的 cluster identifier，并确认密钥配置字节相同，才将这个精确旧 URL 导入同一数据库身份的受保护发布历史。没有从任意默认列表或手机号用户名猜测别名，没有在宿主解密/导出用户令牌。现有客户端只会对可信旧地址执行设备内会话迁移，显式 Custom 地址仍保留。

最终交付为 v4 APK `c70e2e83fd943716605c5d3d09cf4bd23db82da372b110a37400b1208bd64768`，已覆盖安装并读取两台实际 `base.apk` 哈希确认一致。v4 相比 v3 唯一源码输入变化是 Resource 的可信历史地址列表；Mac 四个 Ball 托管 DLL 均逐字节相同。两台在所有诊断开关关闭后普通启动，均显示原账号、已自动登录及当前服务器；截图大厅 HTTP 往返为33/32ms，不是局内 UDP RTT。证据见 `legacy-endpoint-lineage-proof.json`、`verified-endpoint-import.json`、`device-delivery-v4/`。当前构建见 `artifacts-v4/`，v1/v2/v3 与各次失败继续保留。

## 2026-10-16 投影工作区与无球期间孢子续航

房间服务器已应用延迟实体字典和 Actor canonical 工作区复用；完整 .NET 回归通过后，确认零连接对局、停止两个受管进程，再保存 PGlite/房间 checkpoint/密钥的私有物理备份并更新房间 bundle。业务代码、schema 和原密钥未变，恢复健康检查通过。两对30秒满席短测的进程分配率下降约31.1%/29.4%，累计 actor 耗时门仍未通过；完整计量边界见架构基线与 `work/actor-cpu-20261016/`。

更新宿主后的普通 Mac+Android13 运行保存在 `mac-android-normal-after`。两端使用既有 v4 客户端，由默认 IPv6 端点、主页自由60席匹配进入同局，2个真人与58个普通AI，完整采集45秒。Mac 59.10 FPS、Android13 60.49 FPS，P99帧间隔20.80/21.09ms；不是新旧逐 tick 配对，也未记录用户目标帧率，不据此宣称帧率改善。全部5,626帧（含预热）相机视口∩地图都由已提交 Scene.View 覆盖，未见提前出生、重复自有稳定ID或零ID自有绘制行。

此轮整体仍 FAIL，原始记录和门槛未修改：Mac 1,068/2,660、Android13 546/2,724个测量帧无自有球，分别6/3次重生。无球窗口约75个权威tick后恢复且spawn+1、session不变、状态继续推进，符合3秒死亡重生边界；raw不含击杀来源，不能确定具体碰撞者。其他连续操作覆盖条件成立。主报告 claimedVisuals=0 是 await 覆盖检查失败后跳过赋值的次生诊断；原始 Capture 实际为26/31，随后诊断代码改为在 finally 记录有效连接的计数，不捕获原异常、不降低任何覆盖门槛。

Android13孢子原验证器记录0/2,512个移动对静止，Mac记录9/1,345。9个全部位于无球等待期间，远离地图边界、没有触碰预测上限；原CSV缺具体呈现通道，因此只靠这段raw不能逐条证明其内部路径。源码另发现确定耦合：身体重放因无球返回false，将steps清零；confirmed feed也复用这个steps，导致仍存活的已认领孢子停在最近权威位置。

新增 `ConfirmedFeedOwnerDeathChecks` 用真实 Domain 吐球、实际出生回执、完整场景校验和公开预测 API 确认走已认领通道。旧代码高速/低速两个无球用例均失败：首16ms位移0，较原飞行函数预期差0.470428/0.003395世界单位；活球对照通过。修复仅让 confirmed feed 使用原先已经限幅的步数/插值比例，provisional feed仍绑定实际完成的身体重放。Domain、协议、预测上限、超时和 session/spawn/life/terminal 边界不变；新用例通过，实际新包画面尚需单独复测，不能把共享API结果倒写为此前9帧已经通过。证据在 `work/feed-owner-death-20261016/`。

本轮普通启动恢复时，Mac原 secured IPv6 已从en0消失而两个服务回环健康，导致手机旧地址curl7。随后零连接条件下将同一DB/密钥的服务切换至新的secured IPv6；受保护发布历史保留原三个URL，原current自动进入可信别名。新的Resource需要随客户端构建分发；没有改写设备账号、解密导出令牌或将未知自定义地址当成可信别名。端点变化记录在 `work/actor-cpu-20261016/endpoint-refresh.json`。

## 后续边界

历史 Windows/Android `a402ea77` 的 profile 与 APK hash 是当时版本证据，不代表新 Mac 包重新真机验收。公网 HTTPS/WSS、UDP NAT/网络切换、长时间生产负载与跨宿主容灾仍需独立环境。当前 HTTP 限流按 IP 共享，公网多个玩家共用 NAT 时需要单独按认证账号设计预算；本轮两台手机局域网测试不覆盖该部署条件。
