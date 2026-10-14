# 场景刷新期间保留已建立会话的操作

本轮修复服务器刷新场景快照时中断移动、吐球并拒绝分身的问题。原实现把视图确认状态同时用作操作执行资格，每次替换 baseline 清空待执行输入与持续操作；旧 baseline 的在途输入也收到 `resync_rejected`。现在已完成首次场景确认的同一会话继续按序执行操作，视图恢复独立进行。两次 50 人 harsh UDP 测试各 400 次分身全部执行确认、输入拒绝为零。分身确认 P95 仍约 425～441 ms，本轮修复行为而未解决传输长尾延迟。

范围沿用 [scope.md](../work/network_protocol_case/scope.md)，`flavor=null`。这是自建权威服务器的工程修复，不是官方服务端或 SO 的新增结论。设置页暂缓。

## 行为与身份边界

服务器 `Session.HasCommittedBaseline` 单独记录本次会话是否完成首次确认。`Ready` 仍控制场景增量发布，不能以未经确认的 baseline 作为客户端增量基点；初始及替换快照的完整哈希校验保持。

初始场景未确认的输入依旧返回明确拒绝。首次确认后，替换 baseline 保留待执行输入与 held movement/feed，不重置已执行/已接受的 split 序号。连续输入使用原有调度器合并，遇到下一次未执行分身停止合并，保证动作顺序。输入不寻址客户端自称拥有的实体，按已鉴权会话的玩家席位执行，因此同一 session/subscription 内旧 baseline 的在途操作可以继续执行。

房间、会话、订阅仍必须匹配；零 baseline、未来 baseline 不能进入输入通道。重复 inputSeq 返回原裁决，不能再次分身。更换 socket 后创建新 Session，不转移待执行队列与 held command；旧 peer 被移除，携带旧 session 的新连接输入关闭连接。观战连接仍没有操作权限。失联三秒后继续清空 held command 与待执行输入，刷新快照不会使已清空的动作重新开始。

Unity 客户端逻辑、协议 schema 和 APK 本轮未改。客户端主动进入 Resynchronizing 后仍暂停新输入发送并保留本地有界队列，提交完整 baseline 后恢复发送；已在途操作由服务器继续裁决。后台/重连通过既有新会话路径清空旧动作。本轮不做客户端分身/吞噬预测。

## 可复现回归

新增 `InputResyncChecks`，先针对旧运行时代码执行，失败日志 `input_resync_before_20261013.log` 明确复现 `Baseline refresh interrupted held movement/feed before replacement ACK`。修改后的可靠场景与 latest-state 两模式均通过：

- 确认初始场景后按住移动/吐球，连续两次刷新且不 ACK，检查位置继续变化、质量下降和吐球出生。
- 旧 baseline 的 Stop/feed-release 在替换未确认时获得执行结果。
- 分身输入放在刷新前后，检查两次动作分别在连续 tick 执行，最终四个球；重复包裁决完全一致。
- 恢复完整状态确认后继续收到合法增量。
- 连接替换使 session 增加，初始未确认分身被拒绝、旧 peer 分身不执行，确认后累积序号不重放拒绝动作。
- 观战输入拒绝、旧 session 输入关闭连接。
- 独立真实计时测试等待 3.25 秒，不响应心跳；检查三秒超时停止移动和吐球，后续刷新不恢复旧操作。

首次修改后可靠场景断言已通过，但 fixture 的 peer 先于 actor 析构导致 `CancellationTokenSource disposed`。将三个 peer 的生命周期移到 actor 外层，后续两模式及超时测试通过；失败日志保留，不改生产逻辑掩盖清理错误。

完整 `server/Verify.ps1` 包含上述专项、吃豆/吞噬/分身/吐球/死亡复活与双模式完整状态哈希测试，以及五项 Node 集成测试。Node 独立 WebSocket 客户端覆盖旧 baseline 输入执行、重复裁决、Stop、生效后的球数和后续第二次分身。负载工具新增严格门槛：已建立会话出现任何分身 `resync_rejected` 即失败，仍核对每次提交都有结果，不能只把“明确拒绝”计为压力测试成功。

## 50 席位负载

两组 harsh UDP 各约 60 秒，50 个桌面真实协议客户端，初始质量 1000、持续移动/吐球/分身。双向固定延迟 60 ms、部分额外 160 ms 抖动、数据/ACK 丢失、突发丢包及重复，另有停 Pump、强制替换 baseline 和重连检查；不含带宽限速、公网或独立手机无线链路。

| 指标 | 首测 | 复测 |
|---|---:|---:|
| 权威 tick/s | 25.012 | 24.995 |
| 分身执行/提交 | 400/400 | 400/400 |
| 同步拒绝分身 | 0 | 0 |
| 其他输入拒绝 | 0 | 0 |
| 分身结果 P95 的各连接平均 | 424.67 ms | 441.45 ms |
| 权威排队 P95 的各连接平均 | 2.295 ms | 2.211 ms |
| 场景间隔 P95 的各连接平均 | 186.63 ms | 197.10 ms |
| 连接总重传 | 30,206 | 29,479 |
| 观测球出生 | 11,992 | 12,519 |
| 观测吐球出生 | 148,267 | 153,254 |

各连接百分位的平均值不是全部输入样本的联合 P95。球/吐球出生按各观察者统计，不能视作唯一世界实体数。首测/复测均确认短停顿、替换 baseline、重连恢复、显示插值连续性和复制窗口有界。本轮超时专项的编译/执行曾与压力 fixture 的部分时间重叠，因此这不是独立生产容量认证，也不是严格单变量性能比较。

原 E-050 首次样本的 399 次执行与 1 次明确同步拒绝仍保存在旧归档；新行为通过专项前后复现证明，不修改旧证据。

50 人 30 秒 WebSocket 默认紧凑与关闭能力两组通过，各 400 次分身全部执行确认、零输入拒绝。关闭能力组紧凑更新数为零，兼容完整实体记录。最终完整 `Verify.ps1` 通过全部专项及五项 Node 集成测试。

## Android 实测

同一 E-050 APK 对新服务器，Xiaomi 22081212C，Vulkan、2712×1220、ARM64 IL2CPP Development，60 帧档，49 PC + 1 手机，共 50 席位。预热后约 30 秒采样：

| 指标 | 本轮手机 |
|---|---:|
| FPS | 60.481 |
| 分配/帧 | 23,237 B |
| GC 次数 | 23 |
| 场景间隔 P95 | 50.84 ms |
| Pump P95 | 2.894 ms |
| 接收字节（测量窗口） | 4,476,177 |
| 紧凑更新（连接累计） | 166,511 |
| 重传（连接累计） | 9 |
| 可见球/吐球峰值 | 66 / 287 |

负载的 49 个桌面参与者 392 次分身全部执行确认；手机 profile 自身的按钮动作不包含在该桌面动作总数中，不能称为 50 人全部分身确认计数。手机报告通过、完整画面截图已检查；帧率含 pacing，GPU 执行不在 render submit 计时内。不同对局实体与网络状态不支持把场景间隔较前次降低归因于本轮服务器更改。

客户端 APK：61,364,517 B，SHA-256 `b41baccb621517ef420333e0f2a1fc59db08071980e7be832af25724a70b5113`，与 E-050 相同。服务器实际构建 DLL 保存到 E-051 归档；没有新的 Unity 构建或客户端协议变更。

真实 HOME 十秒后恢复 `old_session=1 new_session=2 stale_actions=0`，观战恢复 target=6，应用 smoke processed=88，恢复画面已检查。本项目服务已恢复为新服务器，其他项目 Unity PID 25584 保持运行。

## 证据与复现

E-051 → F-102 记录控制资格与视图 Ready 分离、前后复现和身份边界；F-103 记录强制无分身同步拒绝的 socket/手机回归及长尾限制。P-047 是鉴权输入、去重/调度、权威结果与独立视图恢复的调用路径。结构化记录见 [case-handoff.md](../work/network_protocol_case/report/case-handoff.md)，进度见 [timeline.md](../work/network_protocol_case/timeline.md)。原 E-050/E-049 归档保持独立。

```powershell
./server/Stop-LocalServers.ps1
& ./tools/dotnet/dotnet.exe run --project server/tests/Ball.DomainChecks.csproj -c Release -- --input-resync
./server/Verify.ps1
& ./tools/dotnet/dotnet.exe build server/load/Ball.RoomLoad.csproj -c Release
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/input_resync_harsh_repro.json actions 1000 udp-harsh
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 60 50 work/input_resync_mobile_repro.json actions 1000 udp mobile mobile-host=192.168.110.24
& ./tools/dotnet/dotnet.exe run --no-build --project server/load/Ball.RoomLoad.csproj -c Release -- 30 50 work/input_resync_ws_repro.json actions 1000
./server/Start-LocalServers.ps1
./work/verify_network_background_android.ps1 -OutputName input_resync_background_repro
./work/archive_input_resync.ps1 -VerifyOnly
```

整体目标与 WI-006 继续进行中。仍需优化可靠输入/动作确认延迟、Protobuf/socket/渲染分配、带宽/拥塞预算；PC 入站捕获覆盖、独立两手机、公网 NAT、无线切换、持续高实体、生产 TLS/WSS 与持久恢复没有完成验收。
