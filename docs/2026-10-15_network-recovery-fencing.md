# 房间启动隔离、准入恢复与客户端状态确认（2026-10-15）

本轮继续处理联机文档中尚未完成的恢复问题。分身出生停顿与孢子飞行的呈现修复见各自报告；这份记录只覆盖业务请求、房间生命周期、入场票与客户端状态确认。

**当前状态：后端已升级到 Mac 本机服务，数据库保留；Node 50/50、C# 全套、Mac 七例真实 HTTP 恢复与完整原生应用烟测通过。** 本轮 Android 普通包和独立 Debug 包均已编译，但无线 ADB 当前无设备，尚未安装或执行手机验证。主页 UI 正在继续修改，最终构建版本与 artifact 哈希待最终 manifest 登记，不能把本报告的 Mac 结果自动用于后续新包。

## 本机部署

[部署记录](../work/network-recovery-deployment-20261015.json) 确认升级前无活跃房间，保留原数据库，替换业务和宿主进程后服务 ready。部署后检查中，已撤销许可的创建请求返回 409，旧无许可创建请求返回 400，检查结束时仍无活跃测试房间。这是本机受控升级及接口检查，不代表已部署到外部生产服务器。

创建许可、准入恢复等专项报告中原先的“未部署”段落保留为该阶段的历史范围；当前部署与客户端验收状态以本汇总为准。

## 已复现的故障

- 旧业务进程创建房间的 POST 被代理暂存，业务进程被 SIGKILL，新进程恢复数据库并允许编辑 roster 后，旧 POST 再放行仍能创建旧 roster 的房间。原回归两例均收到不应出现的 HTTP 200，其中一例还重启了房间宿主。前置记录：`work/operation-fencing-before-20261015.log`。
- 房间宿主从真实检查点重建后，已退役成员的旧票和新票都能入场；已消费票据可以重放；新 session generation 回到 1，旧输入头未被正确隔离。前置记录：`work/room-admission-recovery-before-20261015.log`。
- 客户端把会员关系变更的 503 当作普通失败，按钮立即重新可用。由于请求可能已经生效，再次点击并不能证明是在执行一次新操作。

## 房间创建的正向许可

内部创建协议改为两个步骤：`POST /internal/rooms/prepare` 接收完整固定 `RoomSpec`，返回 `{permit:{bootEpoch,nonce}}`；`POST /internal/rooms` 只接受 `{spec,permit}`。旧的无许可 HTTP 创建入口关闭，可信进程内测试便利方法不属于 HTTP 后门。

业务层依次持久化 `starting + provisionSpec`、申请许可、持久化 `creationPermit`，之后才发送创建 POST。匹配仍需先保存 `assigning + roomId`。恢复和不确定结果只调用 `/internal/rooms/reconcile-or-fence`，找到相同 identity/specification 则恢复同一 authority；确认不存在时原子撤销该 identity 的许可，才允许回到 waiting。恢复不重新申请旧操作的许可，也不重新发送创建 POST。

许可同时绑定完整 specification、roomId、roomGeneration 与 requestId。每次宿主启动前，在检查点目录下 `creation-operations/` 独占打开所有权文件并递增持久 boot epoch；旧 boot 许可失效。单 boot nonce 不复用，最多 128 个待用许可，按单调时钟 30 秒过期后回收；未知、撤销、过期或旧 boot 许可均不能创建。无需永久累计删除标记。显式重新开局使用新的 requestId 并推进 roomGeneration。

删除房间时保留 closing identity，停止及检查点删除未成功前禁止相同 roomId 新建。删除失败返回可重试的 503，不能变成“已经不存在”的假成功。并发删除必须共享清理任务，磁盘操作不能持有所有房间共用的查找锁。

## 准入与检查点

检查点 envelope 升级为格式 2，模拟与 admission metadata 原子替换同一个文件。保存退役名单、未过期的 consumed ticket ID、账号 session generation 水位、原始 UTC detach 时间及 pending reservation；不恢复 socket、输入队列、ACK 或传输窗口。

准入分两次持久屏障：先消费票据并预留 generation，保留原座位离线期限；回到 actor 后再次确认取消、过期、容量和最新 generation，再持久化 active intent。第二次写成功后才 `MarkAdmitted`、替换旧连接和发送 baseline。磁盘 IO 在 writer 上执行，actor 不同步等盘。IO 失败不返回成功，也不提前停止仍有效的旧连接。旧 generation 的迟到 completion 不能替换新连接。

在第 29 秒开始的 phase-one pending 请求，取消后不会续掉原 30 秒离线期限；第 31 秒即使重建 registry 也拒绝恢复。第二阶段已经落盘、但确认尚未发出时崩溃属于连接结果不明，不能声称完整回滚。票据和 generation 的消耗也不回滚，重连申请新票。

格式 1 缺少准入元数据，恢复时隔离准入 60 秒，隔离期限立即随升级检查点持久化。已知旧 runtime 每推进一 tick 最多处理 256 个 mailbox 项，迁移用 `(tick + 1) * 256` 作为旧 generation 上界；这是限定于本仓库格式 1 实现的迁移依据。达到 uint 上界则拒绝，不能回绕。旧检查点中已关闭 human-control 的分配席位按该版本不变量恢复为退役。没有假设随机数必然比旧 generation 大。

## 客户端结果确认

`BusinessMutationGuard` 保护建房、加入、准备、开局、退出、匹配、取消匹配和接受组队邀请。传输中断、取消、5xx 或无效响应后，阻止再次提交这类操作，直到后发且成功的 `/v1/me` 读取完成；更早已在途的 GET 无权清除后来失败的操作水位。明确的 4xx 拒绝不会被当作已生效。心跳等不改变会员关系的请求仍可执行。

界面不自动重放原操作：读取到房间就恢复同一房间，读取到匹配则恢复原进度，无活跃关系则回大厅。读取也失败时显示“重新确认”，该按钮只读取状态。切页、换客户端或退出登录后，旧异步回调不得覆盖新页面。临时无法读取会话不再直接跳成登录失败。取消匹配期间暂停原轮询的状态跳转，避免它绕过结果确认。

`/v1/me` 表示当前业务状态的读取，不是磁盘持久化成功证明。客户端提示使用“结果待确认 / 已读取当前状态”，不声称原请求已经回滚或可靠保存。

## 验证记录

- Node 构建与全量测试：[operation-fencing-business-full-20261015.log](../work/operation-fencing-business-full-20261015.log)，**50/50 通过**。C# 完整回归：[network-recovery-domain-full-20261015.log](../work/network-recovery-domain-full-20261015.log)，退出码 0，含创建许可、准入恢复、checkpoint、传输和复制检查；不能仅用定向检查代替这份全量结果。
- 新旧真实进程对比：`work/operation-fencing-process-20261015.log`，两例均将旧 POST 拒绝为 `409 operation_fenced`，随后显式新开局使用新 requestId、更高 generation 和新 roster 成功。
- C# 准入恢复：`work/room-admission-recovery-final-20261015.log`，包含真实文件重建、退役/旧票拒绝、新票合法恢复、generation 1→2、旧输入隔离、慢 IO tick 继续、重叠 reservation、两阶段屏障、取消和真实 IO 失败、29/31 秒原 lease、旧格式迁移与 uint 上界。
- Unity 编辑器构建验证包含 `BALL_BUSINESS_MUTATION_GUARD PASSED`：并发提交、未知结果拦截、旧读取水位、明确拒绝、取消及 session reset。
- 部署后的 Mac 原生玩家真实 UI / HTTP 回归：[network-recovery-player-reviewed-20261015/summary.json](../work/network-recovery-player-reviewed-20261015/summary.json)，**七例通过，退出码 0**。覆盖建房响应丢失后 `/me` 首次读取失败、`/me` 成功但房间详情读取失败、准备响应丢失、离房 204 响应丢失、取消匹配与旧轮询竞争、已有匹配意图恢复后不再次匹配、真实会话撤销后 ready/refresh 401 返回登录。代理计数中的六类目标请求均为 1，已有匹配意图场景的匹配 POST 也只有 1 次。成功响应丢失、读取失败、会话撤销分别作为不同证据，不把它们合称数据库故障测试。
- 部署后的完整 Mac 原生应用流程：[network-recovery-mac-application-smoke-20261015.log](../work/network-recovery-mac-application-smoke-20261015.log)，记录 `BALL_NETWORK_APPLICATION_SMOKE PASSED processed=78`。它补充真实应用流程回归，不替代手机、长跑或公网验收。
- 前置 Mac 四例真实 HTTP 丢响应测试保留于 `work/business-recovery-player-final-20261015/summary.json`。这些是补齐七例前的阶段证据，不再作为本轮最终覆盖数。
- `work/business-recovery-player-20261015/` 保留首轮失败：测试误把 Unity JsonUtility 对 JSON null 生成的空 DTO 当作有效房间；生产恢复分支原本已检查 id，修正测试断言与清理后重跑通过。`work/business-recovery-player-before-deploy-20261015.log` 为第一次错误可执行文件名的启动失败，不算执行证据。

## 保留边界

本方案是单业务所有者、单宿主目录所有者的恢复协议，不是多活数据库或跨机共识。正向许可不负责证明管理员回滚/删除 epoch 文件后的连续性，已初始化却缺失的 boot 文件会阻止启动。检查点仍可能丢失最近未写入的模拟 tick；原子文件替换与进程崩溃测试不证明机器断电和文件系统故障下的完整持久性。

分身积压与持续方向/停止状态分离、50 人长跑容量、蜂窝跨公网 IPv6、HTTPS/WSS 与 UDP 传输安全仍按索引继续实施与验收。不能用本报告的恢复测试替代这些验收。

本轮两个 Android APK 目前只证明构建成功，未安装、未运行新版手机恢复测试。此前 Android 动作、孢子和分身的验收只适用于各自留档版本；后续 UI 新构建还需核对最终 manifest 与对应运行结果。


后端部署后的动作回归：`work/network-recovery-mac-split-regression-reviewed-20261015/summary.json` 通过。新版服务与当前 Mac 玩家经全局 IPv6、轻微波动代理完成 4 次真实分身；15 个新小球的初始高速停锚相邻帧为 0，首次绘制后移动 p95 为 17.06 ms。仅为同一网络的一台真实玩家，不是双机、跨公网或容量证据。首次工具运行因仍缓存建房时 generation 而在启动后安全拒绝替换测试房间；改为采用 start 返回的 generation 后重跑，原失败目录仍保留。
