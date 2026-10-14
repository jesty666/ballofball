# 对局联机弱网与输入流控报告

日期：2026-10-12。本文记录本轮对共享 Unity 客户端和 C# 权威房间的输入流控、重同步和弱网回归，不把本机代理结果外推为公网或手机帧率结论。

## 结论

延迟和短时有序断流期间，客户端现在最多保持 6 个未确认输入；移动/吐球状态只保留最新值，分身动作进入独立的小队列。服务端对旧基线到达的输入消耗连续序号并返回 `resync_rejected`，因此重基线后不会卡在 input gap，也不会重新执行已经被拒绝的分身。40 秒、50 客户端的真实房间测试保持 24.9989Hz，0 个输入拒绝，重基线、重连、下行恢复和单次 Stop 恢复均通过。

这些结果使用 Windows loopback 上的原始 TCP 有序延迟代理：每方向基础 40ms、确定性 60ms 内抖动，上行 6.0--6.8 秒暂存，下行 12.0--13.6 秒暂存。代理没有模拟 UDP 丢包、乱序、移动网络切换或公网带宽；Android 只执行应用流程回归。

## Evidence → Finding → Path

### E-001

- title: 50 客户端弱网房间回归
- observed_at: 2026-10-12
- source_type: file
- source_ref: `work/room_weak_stop_50.json`
- content_hash: `9D427C77B1C526F76A4275D2DDF9DE00705F500002AC2BC4440E83C31C1D6584`
- repro_command: `E:/ballofball/tools/dotnet/dotnet.exe run --project server/load/Ball.RoomLoad.csproj -c Release -- 40 50 E:/ballofball/work/room_weak_stop_50.json weak`
- raw_excerpt: `passed=true; tickRate=24.998900110892368; processedInputs=41817; rejectedInputs=0; rebaselineRecovered=true; reconnected=true; weakStopRecovered=true`
- linked_workitem: WI-001

### E-002

- title: 流控和分身动作统计
- observed_at: 2026-10-12
- source_type: file
- source_ref: `work/room_weak_stop_50.json`
- content_hash: same as E-001
- repro_command: same as E-001
- raw_excerpt: `slot=0 expectedSplits=7; acknowledgedSplitSequences=[1..7]; peakInFlightInputs=6; peakPendingSplitActions=2; inputResultP95Millis=252.2508`
- linked_workitem: WI-001

### E-003

- title: 跨基线迟到输入回归
- observed_at: 2026-10-12
- source_type: log
- source_ref: `work/network_weak_server_verify_v2.log`
- content_hash: `B3F9F5F6B493ABAADB9DFAB84CD6D7D14BF8AE2555E2C33656D36A615437ABC2`
- repro_command: `E:/ballofball/server/Verify.ps1`
- raw_excerpt: `tests 4; pass 4; BALL_NETWORK_SERVER_VERIFY PASS`
- linked_workitem: WI-001

### E-004

- title: Android 应用回归与构建
- observed_at: 2026-10-12
- source_type: log
- source_ref: `work/network_android_weak_smoke.log` and `work/unity_network_android_weak_v2.log`
- content_hash: `1F410795EFF8D1E1889D8D8A451FC634636985FD43E1AC985BD89A445A163036` (smoke log); `714489D20E7697938758E4592DEA03515E80D22D653C6192E5E3BAA68BAA39616` (build log)
- repro_command: install `unity_ball/Builds/Android/CellGardenNetwork.apk`, set ADB reverse 7080/7081, launch with `--ez ballNetworkSmoke true`
- raw_excerpt: `BALL_NETWORK_APPLICATION_SMOKE PASSED processed=78`; `BALL_NETWORK_ANDROID_BUILD PASSED`
- linked_workitem: WI-002

### F-001

- title: 弱网输入流控与跨基线序号恢复
- severity: info
- category: design
- status: validated
- evidence_ids: [E-001, E-002, E-003]
- location: `unity_ball/Assets/Ball/Network/RoomConnection.cs`; `server/room/RoomActor.cs`
- impact: 延迟期间不会无限补发移动采样；分身点击不会与移动状态互相覆盖；重同步旧输入会得到明确结果。
- confidence: high
- repro_steps:
  1. 运行 E-001 命令。
  2. 观察 JSON 中 `peakInFlightInputs=6`、7 个分身 action 全部确认。
  3. 运行 E-003 命令，观察跨基线旧输入和后续输入回归。
- remediation: n/a（实现已落地）

### F-002

- title: 验证范围仍限于有序 TCP 代理
- severity: low
- category: design
- status: accepted_risk
- evidence_ids: [E-001, E-004]
- location: `server/load/WeakNetworkProxy.cs`
- impact: 尚不能证明 UDP 丢包/乱序、网络切换、后台挂起和公网 TLS 场景。
- confidence: high
- repro_steps:
  1. 查看 E-001 的 `scope` 字段。
  2. 对照 E-004 的 Android smoke 范围。
- remediation: 后续加入可配置丢包/乱序/带宽代理、Android suspend/resume 和双设备公网环境。

### Path P-001：输入到权威执行

1. Unity `Submit` 更新最新移动/吐球状态；分身 action 单独入队。
2. `FlushInputs` 在 6 个未确认输入以内写入单一发送 FIFO，并记录序号和延迟。
3. `RoomActor.ReceiveInput` 校验连续序号；旧基线输入记录 `resync_rejected`，当前基线输入进入本 tick 队列。
4. `Step` 每个 40ms 权威 tick 只取一个输入，产生 `InputResult` 和场景 delta。
5. 客户端按序确认结果并计算延迟；状态暂停或基线替换不改变动作序号契约。

## 代码变化

- `RoomConnection` 增加 6 条未确认输入上限、最新状态合并、分身动作队列、按序结果确认和延迟诊断。
- `RoomActor` 为迟到/重同步输入保留序号连续性，明确返回 `resync_rejected`，并集中记录结果。
- `server/load/WeakNetworkProxy.cs` 提供可重复的有序延迟、抖动和短时暂存测试。
- `server/business/test/room.test.ts` 增加旧基线输入、重复输入、拒绝分身不重放和恢复后新分身回归。

## APK

本轮 Android ARM64 开发 APK：`unity_ball/Builds/Android/CellGardenNetwork.apk`，SHA-256 `3B0428B9A66440E7864B387FF363FCDCBB720298CDA73D636E7562C975934FB0`，大小 61211146 字节。该哈希只标识构建产物，不代表公网服务部署完成。
