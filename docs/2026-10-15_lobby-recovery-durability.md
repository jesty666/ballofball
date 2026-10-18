# 大厅持久化与启动恢复验证（2026-10-15）

后续部署更新：本轮后端已在无活跃房间时更新到 Mac 本机服务，原数据库保留。部署后与最新客户端的证据见 [恢复与隔离汇总](2026-10-15_network-recovery-fencing.md)；下文“未部署”描述保留专项测试当时的范围。

本轮修改仅在源码和测试中完成，**尚未部署到运行中的业务服务**。范围是 Node 大厅写入失败、房间启动不确定状态、匹配记录跨 key 部分提交后的恢复；不代表整个联机系统或分布式一致性工作已经完成。

后续源码已进一步封住本文原先保留的跨进程迟到 POST 窗口，采用有界正向创建许可、宿主 boot epoch 与原子 reconcile-or-fence；最新协议及 **50/50 全量 Node**、C# 定向证据见 [房间创建许可与迟到请求隔离](2026-10-15_room-creation-fencing.md)。本文下方的 starting/GET 与 34/46 项结果保留为前一阶段记录，当前实现以该后续报告为准。

## 修复的具体故障

| 故障 | 当前行为 |
| --- | --- |
| 数据库写入失败被持久化队列吞掉，HTTP 仍返回成功；失败后后续写入可能永久受阻 | 失败返回稳定的 `503 / lobby_persistence_unavailable`，不暴露数据库详情；按 room/attempt key 保留最新不可变快照与 revision，后续 `flush()` 或维护轮次可重试。无关 key 的成功不会清掉另一 key 的失败。 |
| 排队期间房间对象变化，旧 save 与 delete 交错可能复活删除记录 | 入队时捕获成员、状态及 provision specification 的快照；同 key 最新 revision 覆盖旧操作，完成旧 save 不会清除后来的 delete。 |
| `starting` 尚未落盘就 POST 创建宿主；请求超时被当作失败，房间重新允许编辑 | POST 前等待 `starting + provisionSpec` 持久化，匹配还需同一屏障中的 `assigning + roomId`。持久化失败不发 POST；不确定的 POST 结果保留 `starting` 和固定 roster，只读查询宿主。 |
| 宿主实际创建成功，但业务进程在收到响应前崩溃 | 恢复时按 roomId/generation/requestId 及已有固定 specification 核对宿主；找到后恢复 `running`，保留原 deadline，不新建 tick-zero 模拟。身份或 roster 冲突显式失败。 |
| room key 已落盘，attempt key 仍是旧的 `queued/null roomId`；重启后同一成员留在旧 waiting，又被自动分配到新房间 | 先按恢复后的有效房间归并占位，再恢复最新匹配代次；已有占位的冲突 queue 终止，维护分配也要求成员无房间。两个存活 authority 重叠时返回 `room_membership_conflict`，不猜测所有者。 |
| 旧队列覆盖后来取消/新匹配；旧 running 已丢失又被错误计入成员冲突 | 新尝试的 createdAt 按账号严格递增。恢复用最新代次与终态水位抑制旧队列；旧记录同刻有取消时取消优先，同刻多 active 无法排序时全部终止自动恢复。宿主缺失后变为 finished 的房间不占活跃成员。 |

## 恢复与客户端重试契约

`flush()` 覆盖调用入口时所有 dirty key 的 revision；同 key 后来的成功快照也能覆盖该水位，入口之后新增的其他 key 不属于该次屏障。并发调用可以共享当前写入轮次；尚未被该轮采样的目标在后续轮次写入。失败保留 dirty，不持续忙重试，也不污染后续 Promise。

HTTP 503 **不保证回滚内存操作**。例如创建房间后写入失败，进程内房间仍存在；客户端应先读取 `/v1/me` 协调当前 room/match，再决定是否重试，不能把每次 503 都当作“服务端什么都没有发生”。进程在写入恢复前终止，尚未持久化的内存变化仍可能丢失。

运行中启动 POST 结果不确定时，即使一次 GET 返回 missing，也不能证明旧 POST 不会稍后执行。因此继续保持 `starting`；重试 start 仅 GET，不再次 POST，直到找到原 identity。取消 assigning 不会将其重排 queued。启动前的数据库失败或明确的 4xx 终态拒绝才能退回 waiting。

重启后 missing 的 starting 沿既有恢复契约可回 waiting。对匹配空壳，只有 durable `attempt.roomId` 能证明其来源时才释放并允许重排/取消。无该链接时，旧 queue 与手动建房的历史无法区分：保留 waiting 房间、终止冲突 queue，由玩家明确退出房间后重新匹配，不凭名称或时间猜测删房。找到存活 authority 时可将其旧 queued crash image 归并为该房间的 assigned，不创建第二个房间。

终态历史按原维护契约保留一小时；恢复只读取每账号最新终态水位，不加载全部取消历史及其账号资料。过期且没有保留 attempt 的代次水位、已被回收的 current id 同步释放。旧 starting 没有 deadline 时使用 900 秒业务回收 lease，**不会增加宿主模拟的剩余时间**。

`/health` 增加 `lobbyPersistenceReady/lobbyPersistenceDirtyCount`：只有已知写失败导致 503 degraded，普通新写入等待不改变 ready，恢复成功后回 ready。恢复纠正写入失败会阻止启动 ready。关闭时即使 flush 失败仍会关闭数据库，同时将失败传给调用者。

## 证据与复核

源码：[lobby.ts](../server/business/src/lobby.ts)、[app.ts](../server/business/src/app.ts)。专项测试：[lobby-persistence-failure.test.ts](../server/business/test/lobby-persistence-failure.test.ts)、[lobby-persistence.test.ts](../server/business/test/lobby-persistence.test.ts)。测试使用真实临时 PGlite 数据库、可注入 save/delete 失败的数据库包装、可“创建后抛错/查询暂不可达”的宿主替身；部分持久化测试关闭再打开数据库，crash 图测试直接构造跨 key 提交后的数据库状态。

关键测试名称：

- `Failed room save is reported, retained and retried into restartable state`
- `Concurrent flush watermarks persist latest immutable snapshot and keys joining an active pass`
- `A queued delete supersedes an in-flight save without resurrecting the room`
- `HTTP returns stable 503, health degrades only after failure and close still releases database`
- `Starting must be durable before the authority is provisioned and database failure remains retryable`
- `A provision that creates then times out reconciles read-only instead of reopening an editable room`
- `A missing status after a timed-out provision remains unconfirmed and never reissues the creating POST`
- `Starting crash window restores an existing authority as running with its original roster and deadline`
- `Unknown matching keeps durable linked assigning attempts, and cancellation cannot turn it back into queued`
- `Partial key commits cannot keep an old waiting membership while allocating the same queued players again`
- `An unlinked old queue never proves that a manually created starting room is disposable`
- `A missing prior running room does not conflict with a surviving authoritative membership`
- `Two surviving authorities for the same member fail restoration instead of choosing an owner`
- `A legacy equal-timestamp cancellation vetoes an active queue regardless of UUID order`
- `Ambiguous legacy active generations with the same timestamp are expired instead of arbitrarily resumed`
- `Restore bounds terminal history and account loading to the existing retention contract`
- `Maintenance releases expired generation watermarks and dangling current attempt references`

验证命令：

```sh
cd server/business
npm run build
node --import tsx --test test/lobby-persistence-failure.test.ts test/lobby-persistence.test.ts test/business.test.ts
```

最新专项结果 **46/46 通过**，日志：[lobby-recovery-final-20261015.log](../work/lobby-recovery-final-20261015.log)。最后源码冻结后 root 再次执行 TypeScript 构建和全量 `npm test`，**47/47 通过**，包括真实 C# 房间进程的协议/准入流程，日志：[lobby-business-test-final-20261015.log](../work/lobby-business-test-final-20261015.log)。这仍属于测试进程验收，未部署到运行服务。

前置失败证据保存在 `work/lobby-starting-before-20261015.log`、`work/lobby-start-durability-before-20261015.log`、`work/lobby-matching-before-20261015.log`、`work/lobby-partial-commit-before-20261015.log`。后者是最初六个 crash 回归的失败记录；最后评审收紧了无来源证据时的恢复要求，由猜测释放改为保守保留 waiting。

## 明确保留的边界

**此处记录的迟到 POST 边界已由后续创建许可修复覆盖。** 前一阶段中，原业务进程发出的创建请求可能在宿主队列中等待，重启后 GET missing 不能证明旧请求以后不会执行，因此 confirmed-missing → waiting 留有窗口。当前实现已改为原子撤销正向许可后才可回 waiting，并通过 boot epoch 拒绝宿主重启前的许可；详见上述后续报告。它解决该特定重放窗口，仍不等于所有业务操作都有跨进程 exactly-once 语义。

room 与 attempt 仍是独立 key 持久化，不是跨 key 原子事务。本次归并修复了上述可复现的部分提交图与重复占位；没有把所有分布式失败、房间模拟 checkpoint、旧 ticket/退役缓存、外部数据库故障都宣布闭环。双 authority 身份冲突需要运维协调后恢复，服务不会自动删除任一存活模拟。
