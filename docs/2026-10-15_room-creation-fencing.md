# 房间创建许可与迟到请求隔离（2026-10-15）

后续部署更新：本轮后端已在无活跃房间时更新到 Mac 本机服务，原数据库保留。部署后与最新客户端的证据见 [恢复与隔离汇总](2026-10-15_network-recovery-fencing.md)；下文“未部署”描述保留专项测试当时的范围。

本次针对 [大厅恢复报告](2026-10-15_lobby-recovery-durability.md) 中保留的“业务重启后旧 POST 仍可迟到创建”窗口。源码已实现，测试进度见下文；**本报告编写时尚未部署到本机运行服务**。这不是所有房间恢复、网络优化都完成的声明。

## 先复现的故障

新增 [operation-fencing.test.ts](../server/business/test/operation-fencing.test.ts) 启动真实 C# 宿主、真实 Node 业务进程和临时 PGlite 数据库。测试代理收到完整创建 POST 后暂停转发；业务进程 `SIGKILL`，新业务进程从磁盘恢复成 waiting 并接受成员变化，然后才放行旧 POST。

旧代码两例均失败：旧 POST 返回 **200** 并创建原 roster 的 tick-zero 房间。一例只重启业务，另一例在放行前还重启宿主。日志：[operation-fencing-before-20261015.log](../work/operation-fencing-before-20261015.log)。没有改动运行中的游戏房间或用户数据。

## 当前协议

所有接口仍需内部认证 key，完整 specification 包含 roomId、roomGeneration、requestId 和固定成员 roster。

1. `POST /internal/rooms/prepare`，body 为完整 RoomSpec；返回 `{ "permit": { "bootEpoch": "…", "nonce": "…" } }`。两个数字使用十进制字符串，避免 JavaScript 整数精度丢失。
2. `POST /internal/rooms` 改为 `{ "spec": <RoomSpec>, "permit": <permit> }`。**无许可、未知许可、已撤销/到期许可都不能新建**。已存在且完整 specification 一致时可返回原 authority，不能换 roster 或从 tick zero 重建。
3. `POST /internal/rooms/reconcile-or-fence`，body 为 `{ "roomId", "roomGeneration", "requestId", "spec" }`。与创建使用同一个 registry 锁：严格匹配存活房间则返回 `existing`，否则撤销同 identity 的全部待用许可并返回 `fenced`。这包括业务尚未来得及保存 permit 的崩溃窗口。不存在可消费许可时，遗留无 spec 记录可以被拒绝创建；存在房间或待用许可时，不凭不完整 specification 放宽核对。

Node 的顺序为：更新 starting、固定 specification/新代次并 flush → Prepare → 持久化 permit 并再次 flush → 创建 POST。任一前置持久化屏障失败都不发创建请求。启动后的不确定结果通过原子 reconcile 协调；服务或存储不可达时继续 starting，不能拿一个 GET missing 当终态。只有 `fenced` 才可释放为 waiting。

每次新的 waiting → start 都轮换 requestId 并推进 roomGeneration；找到原 authority 的恢复保持原 identity。这样新的显式开局不会复用旧操作，也不会让原 generation 的 admission ticket 进入新模拟。新增可空 `lobby_rooms.creation_permit` 列；旧记录无需人工伪造许可。

## 有界存储与安全回收

[RoomCreationPermits.cs](../server/room/RoomCreationPermits.cs) 最多保存 **128** 个待用许可，每个绑定完整 specification，使用单调时钟 **30 秒**硬到期。同 identity/相同 specification 的 Prepare 重试复用未到期许可；同 identity 不同 specification 显式冲突。

安全性来自“只有当前已登记的正向许可才能创建”，并非“保留墓碑一段时间后假定网络中没有旧消息”：

- 同 boot 内 nonce 单调递增且不复用，溢出时拒绝发放；撤销、消费、到期均可删除许可。旧 POST 在回收后查不到许可，仍被拒绝，即使随后为相同 spec 发放了一个新 nonce。
- 宿主启动前在 checkpoint 目录的受控子目录 `creation-operations/` 原子更新并持久推进 boot epoch，整个进程持有该目录的独占锁。新 boot 的 nonce 即使从 1 重新计数，旧 boot 的 POST 也不匹配。
- 因此不需要无限保留每个操作的终态墓碑，也不会因为累计历史操作数而永久填满容量。满 128 时拒绝新的 Prepare；到期条目被清理后容量恢复。

独占锁和持久状态不是可随意清理的缓存。初始化过的 boot 状态丢失/损坏时启动失败，不静默重置为 epoch 1。该保证覆盖同一持久目录的进程崩溃/重启；目录回滚到旧备份、人工删状态、共享目录上运行未遵守协议的旧宿主，以及整个文件系统的断电持久性，需要单独的迁移/存储保证，不能从本次进程测试推断。

## 删除与 admission 故障

[RoomRegistry.cs](../server/room/RoomRegistry.cs) 删除时保留 closing identity，直到原 actor 停止且严格 checkpoint 删除成功；期间不允许该 roomId 新建或 admission。删除失败返回 503，并保留相同 identity 供重试，不把下一次重试伪装为 404。并发删除共享同一个 cleanup Task；实际 Stop/Delete 在 registry 全局锁外执行，成功后短暂持锁释放 identity。这样旧清理操作不能在新 authority 已入座后删除其 checkpoint，也不会因某房间慢盘清理暂停其他房间的 UDP `Find`。

[Program.cs](../server/room/Program.cs) 对持久化故障返回稳定、不泄露磁盘详情的 503；retire 的 I/O 失败同样处理。WebSocket admission 已升级后遇到持久化失败，以受控原因关闭。模拟与 admission checkpoint 的原子封装另由对应恢复专项验证，不以创建许可替代它。

## 验证进度

- Node 构建与大厅/业务专项 **47/47 通过**：[operation-fencing-node-focused-20261015.log](../work/operation-fencing-node-focused-20261015.log)。包括 permit 第二持久化屏障失败不发送 POST。
- 同一真实双进程/代理回归 **2/2 通过**：[operation-fencing-process-20261015.log](../work/operation-fencing-process-20261015.log)。旧 POST 变为 **409 / operation_fenced**；宿主再重启一次也拒绝旧请求；新的显式 start 以更高 generation、新 requestId 和修改后的 roster 成功。
- [RoomOperationFenceChecks.cs](../server/tests/RoomOperationFenceChecks.cs) 新构建定向 **PASS**：[operation-fencing-checks-20261015.log](../work/operation-fencing-checks-20261015.log)。覆盖完整 spec、无许可/撤销/到期、128 上限与回收、单调 30 秒、重启 serial 重用但旧 epoch 拒绝、目录独占、删除失败 closing 重试与慢盘期间另一活房 lookup。CLI 为 `--room-operation-fence`。
- 全量 `npm run build && npm test` **50/50 通过**：[operation-fencing-business-full-20261015.log](../work/operation-fencing-business-full-20261015.log)。包括上述真实进程回归、真实 WebSocket/C# client admission、房间状态复制与业务恢复。首次全量发现测试仍缓存 create 时的旧 generation；现以实际 ticket generation 核对恢复，未放宽生产身份校验。
- 慢盘锁的前置失败：[operation-fencing-delete-lock-before-20261015.log](../work/operation-fencing-delete-lock-before-20261015.log)。测试持住真实 Store 的 I/O gate，旧 DLL 清理占住 registry 锁，另一活房 Find 超过一秒不能完成；同一测试在锁外共享 cleanup 修复后通过。该受控阻塞用于证明锁依赖，不是吞吐量或广域网时延基准。

部署顺序必须先停止旧业务与旧宿主，再启动新宿主，最后由新业务执行 restore+flush；不能让新业务向没有 fence 接口的旧宿主恢复，也不能在旧宿主还可能接收迟到 legacy POST 时将新宿主视作唯一 authority。现有工具、负载程序及 HTTP 测试需同步改成 Prepare → permit → POST，禁止保留无许可可创建的兼容入口。
