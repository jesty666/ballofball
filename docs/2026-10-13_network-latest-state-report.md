# 最新场景状态 UDP 同步与手机验证

日期：2026-10-13。报告类型为自建协议实现与验证，`flavor = null`。范围与授权见 [scope.md](../work/network_protocol_case/scope.md)。

## 结论

已将 Unity UDP 场景更新与可靠动作流分开。最新 delta 相对已确认的权威快照生成，丢失中间状态后仍可校验并提交后续完整候选；分身指令、输入处理结果、基线与控制消息继续可靠传输。50 人重度本地丢包测试通过，权威约 25 Hz，状态间隔 P95 约 196 ms。49 电脑客户端加 1 台手机的局域网测试通过，手机 30 秒采样约 60.5 FPS，状态提交间隔 P95 约 51 ms。完整应用流程和真实 HOME 切后台 10 秒后的恢复也通过。

双通道、ACK 相对增量、64 条历史和超时策略都是本项目设计。官方已重放的 RTT/RTO 证据仍是 [E-043](../work/network_protocol_case/evidence/E-043.md)；本次没有新增官方服务端 wire 或拥塞算法结论。整体联机目标继续进行。

## 协议与提交规则

共享定义：`server/protocol/room.proto`。UDP 传输版本仍为 2，业务 Envelope 版本仍为 1。

| 消息 | Envelope 字段 | 传输与用途 |
|---|---|---|
| `RoomHello` | 10 | 可靠握手；新增内部字段 2 `latest_state`，旧客户端默认为 false |
| `InputFrame` / `InputResult` | 11 / 12 | 可靠、有序；连续输入序号及独立分身动作序号 |
| `SceneBaseline` | 13 | 可靠；完整候选校验后提交 |
| `SceneDelta` | 14 | 声明能力后走最新状态通道；其余连接走可靠链 |
| `StateCommitted` | 15 | 可靠；状态 ID 与 canonical SHA-256 确认 |
| `ResyncRequest` / `WatchTarget` | 16 / 17 | 可靠；重新基线或切换订阅 |
| `BaselineBegin` / `BaselineChunk` | 21 / 22 | 可靠；应用层大基线装配 |

最新状态通道使用 `FlagUnreliable=0x80` 和独立 ushort 序号。完整消息上限 256 KiB；超过 1200 字节时，分片头的大端 int32 `total` / `offset` 各占 4 字节。同一消息的所有片共用序号；缺片不进入可靠重传队列。接收端只交付完整的新消息，拒绝重复、过期和错误连接，重组保留有界的最近消息，支持 16 位回绕。

服务端每 tick 从最后一次通过 hash 确认的快照生成 delta，而非依赖上一条已发送但可能丢失的状态。每会话最多保留 64 条、合计 1 MiB 待确认 delta，超限退休最旧项。对退休状态的迟到 ACK 不推进确认基准；错误 hash 仍触发重新基线。已确认快照落后权威超过 50 tick，即 2 秒时，开始可靠基线恢复。

客户端保留 64 个已提交状态的历史字典，允许后续 delta 引用较旧的确认基准。记录在历史间共享，只有改变的记录被复制；引用计数采用对象身份，避免 Protobuf 的值相等误判。仍需完整 canonical hash 一致才能原子提交，坏候选不改变当前场景。新基线清理旧历史，旧订阅和旧会话不得穿透。

WebSocket 和旧 UDP 客户端保留原来的 8 条可靠增量窗口与 1 秒重基线规则。最新通道只接受 `SceneDelta`，不会接管分身事件、输入执行确认或观战控制。

## 原始证据与结果

证据编号 [E-046](../work/network_protocol_case/evidence/E-046.md)，不可变副本及 SHA-256 列表在 [manifest.json](../work/network_protocol_case/evidence/artifacts/latest_state_e046/manifest.json)。

归档 34 项文件逐项 hash 验证通过；完整 case 的严格审查结果见 [latest-state-case-review.md](../work/network_protocol_case/report/latest-state-case-review.md)，0 errors、0 warnings。

| 测试 | 时长 / 席位 | 权威 Hz | 状态提交/人/秒 | 平均每客户端间隔 P95 / P99 |
|---|---|---:|---:|---:|
| 上一版可靠有序重度 fixture | 60 秒 / 50 | 24.998 | 9.193 | 275.1 / 409.0 ms |
| 最新状态重度 fixture | 60 秒 / 50 | 24.995 | 11.604 | 196.2 / 256.0 ms |
| 普通 UDP | 30 秒 / 50 | 25.027 | 24.667 | 49.7 / 64.7 ms |
| WebSocket | 30 秒 / 50 | 24.789 | 24.588 | 48.0 / 63.2 ms |

重度 fixture 双向对可靠和最新状态包同时注入损伤：存活包延迟 60 ms，每第 11 个数据包额外延迟 160 ms，每第 17 个丢弃，97 次数据到达中的第 80–85 个突发丢弃，每第 19 个 ACK-only 丢弃，每第 13 个存活数据包重复。它不模拟带宽上限或公网。两版轨迹和恢复探针不同，上表是观测对照，不能当作严格控制变量的性能百分比。

最新状态重度样本处理 41,592 条输入、116 条拒绝，400 次分身指令均收到 `processed`，没有未归账分身结果。`processed` 只表示权威已处理，玩法限制可能使某次分身不产生实体。样本观察到自有分身峰值 16、可见球峰值 100、吐球峰值 1018，并执行 115,967 次分身表现连续性检查。未确认窗口峰值 50 条 / 1,042,884 字节，低于 64 条 / 1 MiB 限制。

恢复探针分开验证：1.5 秒短暂停顿后，在恢复约 14 ms 时达到落后权威不超过 8 tick 的门槛，当次为 7 tick；3 秒长暂停顿后约 381 ms 完成新基线并达到同一门槛，当次为 2 tick。短暂停顿不再强制要求换基线。重连验证新会话代次递增。

### Android 局域网

原始结果：`work/room_latest_final_mobile_20261013.json`、`work/room_latest_final_mobile_20261013_mobile.json` 及同名 PNG。

- 49 桌面加 1 台 Xiaomi 22081212C，同房间约 60 秒；权威 24.959 Hz，55,724 条桌面输入，0 拒绝，392 次桌面分身处理确认。
- 手机 ARM64 IL2CPP Development、Vulkan、2712×1220；30.002 秒，1814 帧，60.462 FPS。这次为 60 帧档采样，不是 90/120 帧验收。
- 帧间隔 P95 / P99 为 19.843 / 20.596 ms；Pump P95 为 3.053 ms；渲染提交 P95 为 0.997 ms，不含 GPU 执行。
- 测量期状态提交 748 次，间隔 P95 / P99 为 51.335 / 66.740 ms；队列停留 P95 为 18.089 ms。
- 全连接收到最新状态 872 条，跳过状态 2 条，基线提交仅 1 次；最新接收计数覆盖预热和测量两阶段。有效 GC 计数差值 31，平均托管分配计数约 33,350 B/帧。
- 手机可见球峰值 69、吐球峰值 331、实际带皮肤绘制球峰值 43。不能扩展成持续 800 球或多机公网结论。
- 测量期接收 Protobuf payload 为 5,680,961 字节；该统计不包括 UDP 头和重传包的全部线速字节。

### 构建与应用

`work/latest_state_final_server_verify_20261013.log` 包含 `LATEST_STATE_CHECKS PASS`、`GAMEPLAY_REPLICATION_CHECKS PASS`、`BALL_NETWORK_SERVER_VERIFY PASS`，5 项 Node 业务/真实房间集成测试通过。覆盖吞噬、食物/吐球摄入、分身、槽复用、合并保护、死亡复活、刺、观战和重连；最新通道另验证缺片、乱序、回绕、外来连接、有界重组、跳状态、坏 hash 原子拒绝、历史池和订阅隔离。

`work/latest_state_android_build_20261013.log` 包含 Android 构建成功标记。已同步 Unity 协议 DLL，并安装当前 APK：`unity_ball/Builds/Android/CellGardenNetwork.apk`，61,354,128 字节，SHA-256 `5448AD18ACEAE4855094E657124A85EF2AD85B000D601237384FD9A642E697A5`。

`work/latest_state_android_application_smoke_20261013.log` 记录 `BALL_NETWORK_APPLICATION_SMOKE PASSED processed=77`：真实 UI/API 的注册登录、在线玩家、建房准备开局、设置期间持续联网、自动重连、观战切换、匹配取消与成功匹配。

`work/latest_state_android_background_smoke_20261013.log` 记录 `device=True`、`old_session=1 new_session=2 stale_actions=0`、`BALL_NETWORK_SPECTATOR_RESUME PASSED target=6`、`BALL_NETWORK_APPLICATION_SMOKE PASSED processed=94`。HOME 离开 10 秒后恢复新会话，不重放旧操作；观战目标也保留。后者的观战暂停段使用应用生命周期调用，不能当作第二次真实 HOME 测试。辅助脚本只读取本轮应用 PID 的日志，不清空设备全局日志。

## 失败样本与修正

`work/room_latest_pooled_harsh_20261013.json` 保留为 FAIL。它有两个明确失败：旧测试要求 1.5 秒暂停必然换基线；负载程序还启动了未重新构建的旧房间 DLL，状态响应缺少 `maxLatestUncommittedStates`。现已分开短暂停顿追赶与超过 2 秒后的新基线验证，并让负载项目通过 `ReferenceOutputAssembly=false` 引用房间项目，正常 build/run 会先构建宿主。使用 `--no-build` 时仍由调用者保证已构建。

首轮克隆全部历史的通过样本 `work/room_latest_harsh_20261013.json` 也保留。当前实现改用共享记录和有界引用计数；最终重度样本整个桌面客户端/损伤注入 harness 分配约 3.575 GB。该统计包括全部 50 客户端及 fixture，不等于单客户端分配，也不是手机帧分配。

## Finding 与 Path

### F-091：最新状态可以越过可靠流缺口，仍需完整 hash 提交

- severity: n/a_re
- category: design
- status: validated
- evidence_ids: [E-046]
- confidence: high
- location: `DatagramLatestChannel`; `RoomActor.PublishLatest`; `ReplicatedScene.Apply`
- impact: 丢失中间 delta 不再强制阻塞后续完整状态；重度 fixture 的状态更新间隔缩短。
- remediation: 继续降低 delta 编码体积、发送预算和客户端分配；可靠动作确认延迟尚未充分改善。

### F-092：当前 Android 包通过最新状态接收和应用恢复验证

- severity: n/a_re
- category: other
- status: validated
- evidence_ids: [E-046]
- confidence: high
- location: `NetworkApplicationProfile`; `NetworkApplicationSmoke`; `verify_network_background_android.ps1`
- impact: 真机直接使用最新通道，HOME 恢复建立新会话且不重放旧操作。
- remediation: 补双手机、公网与切换 Wi-Fi/移动网络的验证。

### P-042：确认基准到最新状态提交

- path_type: callflow
- evidence_ids: [E-046]
- start: `RoomActor` 完成权威 tick
- goal: 缺失中间状态时仍提交一致的新场景
- steps: `PublishLatest` 相对已确认快照生成 delta → `DatagramLatestChannel` 分片/选取完整新消息 → `RoomConnection` 排队 → `ReplicatedScene` 从当前或历史 base 重建候选并验证 hash → 原子投影 → 可靠 `StateCommitted` 更新服务端确认基准。
- residual_risks: 动作确认仍有可靠有序等待；没有带宽预算、拥塞控制和多设备公网长期验收。

## 复现

```powershell
Set-Location E:/ballofball
& ./server/Verify.ps1
& ./tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/latest_state_recheck_harsh.json actions 1000 udp-harsh
& ./server/Sync-UnityProtocol.ps1
& E:/unityhub_assets/2022.3.62f3c1/Editor/Unity.exe -batchmode -nographics -quit -projectPath E:/ballofball/unity_ball -executeMethod Ball.Editor.NetworkVerification.BuildAndroid -logFile E:/ballofball/work/latest_state_recheck_build.log
```

Windows 上 Unity GUI 启动器可能在编辑器仍构建时立即返回，须核对实际编辑器进程结束和日志成功标记后再安装。手机 LAN 压测要求当前开发 APK 已安装，ADB 设备在线；按电脑实际局域网 IPv4 替换以下地址：

```powershell
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/latest_state_recheck_mobile.json actions 1000 udp mobile mobile-host=192.168.110.24
& ./work/verify_network_background_android.ps1 -OutputName latest_state_background_recheck
& ./work/archive_latest_state.ps1 -VerifyOnly
```

切后台脚本需要本地业务/房间服务已在 7080/7081/7082 运行；`server/Start-LocalServers.ps1` 可启动，已占端口先核对本项目进程。归档验证不依赖未来工作目录源码仍与此次相同。

## 时间线与剩余工作

时间线见 [timeline.md](../work/network_protocol_case/timeline.md)。本轮依次完成恢复探针与构建依赖修正、历史池边界测试、完整服务端回归、50 人重度/普通 UDP/WS、Android 构建安装、49+1 手机采样、应用流程和真实 HOME 恢复。

重度 fixture 的输入处理结果 P95 仍约 627 ms，动作链路需要继续优化。手机平均托管分配约 33 KB/帧，也没有完成分配目标。下一步重点是动作确认与发送预算、字段级增量编码和独立多设备验证。公网 NAT、TLS/WSS、Wi-Fi/蜂窝切换、小时级负载、外部 PostgreSQL 与业务/房间持久恢复仍缺少验收证据，不能将本轮通过视为整体联机完成。
