# 房间准入状态与检查点恢复

2026-10-15 历史部署更新：当时后端已在无活跃房间时更新到 Mac 本机服务，原数据库保留。部署后与对应客户端的证据见 [恢复与隔离汇总](2026-10-15_network-recovery-fencing.md)；下文历史日志保留专项测试当时的范围。

2026-10-16 契约更新：未结束、未主动退出且仍属于该次分配的成员，断开传输后可凭新有效票据恢复；detach 本身不退役，也不再以断线 30 秒为成员失效门槛。票据过期、已消费票据、退役名单、房间和 session generation、取消及持久化屏障继续生效。可控时钟下断线 29/31/180/600 秒后的真实 checkpoint/registry 重建专项已通过；完整 .NET 回归已通过，部署与客户端测试的当前边界见上述 2026-10-16 报告，服务与新包尚待部署，不能据此宣布上线或真机通过。最新范围见 [重连与社区更新](2026-10-16_reconnect-community.md)。

本轮只修改源码和测试，未部署到运行服务。这里补充 [原模拟检查点说明](2026-10-14_room-checkpoint-recovery.md)：只恢复模拟、不保存用票和退役状态，不能保证重启后的准入安全。

## 已复现的故障

使用真实 HMAC 票据验证、`RoomCheckpointStore` 文件写入、释放旧 registry 后重新构造 registry，原实现出现五项失败：

- 已主动退役的成员，重启后使用原已消费票据被接纳。
- 同一个退役成员使用新票据也被接纳。
- 未退役成员的未过期已消费票据，重启后能再次使用。
- 合法成员的新连接，其 session generation 从 1 重新开始。
- 将旧连接的 session header 放到恢复后的新连接上，未被 `wrong_session` 拒绝。

失败日志：[room-admission-recovery-before-20261015.log](../work/room-admission-recovery-before-20261015.log)。这是文件持久化和 actor/registry 重建测试，未冒充独立 OS 进程或线上部署验证。

## 新恢复契约

格式 2 的同一个原子 envelope 保存 `Spec`、权威模拟和 `Admission`：

| 状态 | 恢复行为 |
| --- | --- |
| `RetiredAccounts` | 在本房间身份内持续禁用玩家入座，新票据也不能撤销退役。 |
| `UsedTickets` | 保留尚未过期的消费水位，重启不能使票据复活。过期项按既有上限回收。 |
| `Generations` | 新会话严格增加账号水位；到 `uint.MaxValue` 拒绝新入座，不回绕。 |
| `LastDetachedAtUnixMs` | 保存 UTC 断线观测时间；跨进程保留该记录，但不将它作为未结束成员的 30 秒准入截止时间。 |
| `PendingAdmissions` | 预留已消费票据和 generation，并保留原断线记录；恢复不重放这次请求，也不把未完成的 pending 当作已入座。 |
| transport / input | socket、ACK、基线、旧输入、分身队列、持续按键均不恢复。 |

仍属于同一分配、对局未结束且未退役的成员可用新票据恢复，包括长时间 detach 的成员；主动退出后不可凭新票据重新占回该席位。未消费且仍有效的旧票据仍按现有 claims 接受；没有加入签发时间或 boot token，不能宣称撤销了所有重启前签发的未用票据。取消入座请求不会退还已消费票据，后续恢复须重新取票。

断线发生本身没有持久化成功 ACK。保留的是最近成功写入的断线时间；若进程在断线元数据写入前死亡，恢复只能依据上一份成功检查点，不能推断未记录的事件。

## 入座与退役的持久化屏障

入座分两阶段，actor 不等待磁盘 IO：

1. 在 mailbox 中验证分配成员、未结束状态、退役名单和票据 claims，预留新 generation 和消费票据，保存 pending 状态及原断线记录。
2. 第一阶段落盘后回到 mailbox，重新检查取消、peer 生命周期、最新 generation、容量和对局状态。通过后写入 active intent，第二阶段也落盘后，才 `MarkAdmitted`、替换旧 socket、发送基线并返回成功。

同账号旧 reservation 的迟到完成不能覆盖更新 generation。第一阶段期间取消保留原断线记录，不能把该 pending 提升为已准入；该请求预留的票据与代次仍不可重用。2026-10-16 专项在第 29 秒挂住写入后取消，确认断线记录持久保留，再重建 registry，以新票据及更新 generation 恢复未结束成员；这与主动退役后仍须拒绝是两个状态。

active intent 已经持久化、客户端尚未收到入座 ACK 时，连接结果属于 unknown。此时崩溃可恢复为允许新票据重连的活跃座位。第二阶段后发现取消或写入失败会恢复内存中的旧断线时间并排队修正；修正落盘前仍有上述 unknown 窗口，不能将取消宣称为整个操作已回滚。票据和 generation 预留不回滚，客户端重试应取新票据。

退役先在内存禁入并停止该成员连接，只有退役元数据与模拟一同落盘后才返回成功。磁盘错误报告 `IOException`，HTTP 返回 503；503 不保证内存操作回滚。普通会话替换的写入失败或取消，不会提前停止仍正常连接的旧 socket。

Store 写线程在独立 IO 锁中完成序列化、临时文件和原子替换；actor 的 Enqueue 和完成水位不获取该 IO 锁。后续快照可覆盖同房间待写快照，但只有成功写入覆盖相应 revision 的状态才完成持久化 waiter。IO 失败不假成功，之后的新写入可恢复。

## 格式 1 的迁移

旧文件没有已用票据记录，无法安全判断一张仍有效的旧票是否已消费。恢复保留原模拟，先隔离新准入 60 秒，覆盖 `Admission.Verify` 允许的最大票据寿命；固定截止时间随升级后的 metadata 保存，之后的重启不重新计算它。

v1 actor 的构造会将所有 `Spec.Members` 设为 human，只有明确 Retire 将对应 human 位改为 false；普通断线与 AI/Step 不修改该位。因此可恢复确定的退役成员，但不能把一个仍为 human 的不明座位猜成退役。v1 中已经遗失的断线时间无法重建，迁移不伪造这个历史期限。

旧版每个推进 tick 最多处理 256 个 mailbox work，所以任何账号的旧 generation 不超过 `(checkpoint.Tick + 1) * 256`。迁移使用这一已知版本的上界作为初始 floor；溢出时 fail closed。它是针对该版本的证明，不能套用于任意第三方 checkpoint，也没有用随机数代次替代隔离保证。

## 验证

以下 2026-10-15 日志记录旧实现当时的断线期限行为，保留作历史证据，不作为当前“断线超过 30 秒即失去席位”的契约。2026-10-16 的长断线恢复专项覆盖 29/31/180/600 秒、取消 pending 后重新取票、registry 重建及主动退役后的拒绝；完整回归与后续部署结果由 [本轮报告](2026-10-16_reconnect-community.md) 单独记录。

新增 [RoomAdmissionRecoveryChecks.cs](../server/tests/RoomAdmissionRecoveryChecks.cs) 覆盖真实文件重建、退役旧/新票据、已用票据、合法新票据控制、旧 header 隔离、无最终 shutdown save 的 ACK 屏障、两阶段慢 IO、重叠入座、取消、实际磁盘写失败、原断线期限、旧格式迁移及代次耗尽。

最终日志：[room-admission-recovery-final-20261015.log](../work/room-admission-recovery-final-20261015.log)。关键结果是退役两类票据均拒绝、已用票据拒绝、合法会话 `1 → 2`、旧 header `wrong_session`；重叠 reservation 旧请求 false、新请求 true；29 秒 pending 取消后 31 秒及重启后均拒绝；v1 保留原 tick，隔离后活跃成员以 generation 1281 恢复，已知退役成员继续拒绝。

原 [RoomCheckpointChecks](../server/tests/RoomCheckpointChecks.cs)、[RoomAdmissionChecks](../server/tests/RoomAdmissionChecks.cs)、[InputResyncChecks](../server/tests/InputResyncChecks.cs) 回归均通过，日志分别为 `work/room-admission-checkpoint-regression-20261015.log`、`work/room-admission-history-regression-20261015.log`、`work/room-admission-input-resync-regression-20261015.log`。检查点仍保留已结束模拟只写一次的原约束。

```sh
dotnet run --project server/tests/Ball.DomainChecks.csproj -c Release -- --room-admission-recovery
```

房间创建许可与迟到 POST 的 fencing 属于相邻实现，另行验证；本报告不把准入检查点测试扩大为整个业务恢复、分布式 exactly-once 或断电持久性证明。
