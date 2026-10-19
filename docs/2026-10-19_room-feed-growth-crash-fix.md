# 吐球扩容触发房间崩溃修复

生产证据与本地复现见 `work/server-disconnect-audit-20261019/analysis.md`。RoomRuntimeMetrics 的 previousPellets 只按开局容量初始化，实际吐球池128→256时 ObserveAuthority 在旧数组上索引新槽位，导致房间actor退出。

## 修复

- 统计观察在持锁状态下按当前实体容量扩展历史数组，保留已有生命周期，并把新槽位初始化为 -1（不存在），避免虚构出生/死亡计数。
- 逐帧权威实体观察失败时记录一次错误并禁用该项采集，保留真实模拟与状态同步；不捕获/掩盖物理Step失败或内存耗尽。
- actor异常退出设置显式Faulted状态；房间健康检查返回503而非继续报告正常。故障房间不再出现在观战浏览中，也不再接受UDP握手和WebSocket升级。
- 参与者查询/加入/退出接口对故障房间及已关闭邮箱返回可识别的503，防止ChannelClosedException持续变成未处理HTTP500。
- 业务恢复发现Faulted房间时视为服务不可用，不能视作房间不存在而释放账号席位。正常旧host没有该附加字段时保持兼容。

本次没有修改UDP重传次数、心跳、AI、游戏密度、排名/奖励或客户端协议。不是对所有网络原因断连的统一修复。故障状态识别不等于新增任意actor自动重启；本次卡住房间通过受控部署时的原有检查点恢复流程恢复。

## 验证

- `--room-metrics-growth`：五次真实吐球扩容、准确生命周期计数；真实房间扩容后继续推进和保持连接；观察器缺陷注入后继续推进；Faulted房间健康状态。
- `--dynamic-feed-capacity`：突破1024、扩容上限、检查点与回放、客户端解码及旧规则兼容。
- `--room-runtime-metrics`：既有指标采样、网络计数和每帧观察回归。
- `--room-admission-recovery`：持久票据、旧连接隔离、退出、重连、检查点和长期恢复回归。
- 业务 `lobby-persistence.test.ts`、`operation-fencing.test.ts` 共14项通过；`room-fault.test.ts` 验证故障host不会被误判为不存在。
- TypeScript编译、.NET构建及diff检查通过。

## 部署

发布 `20261019T063552Z-cf382a`，沿用现有账号、密钥、房间与存档。业务和房间health均正常。

真实复核：374C3AC7、4D26B5CD均保留generation=2，从原检查点恢复，采样期间分别推进135ticks，Faulted=false、AuthorityMetricsAvailable=true，检查点写入失败数0。更新后的日志未发现原数组越界、actor stopped或关闭邮箱异常。该复核是部署后短时验证，不是长期压测。
