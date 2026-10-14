# 联机协议证据查阅索引

日期：2026-10-12。官方客户端离线研究和自建实现分开记录。官方服务端代码未取得，完整wire兼容尚未恢复；当前自建后端和共享客户端已通过本机测试，Android开发APK和首轮真机应用烟测已通过，高负载/弱网/生产验收仍未完成。

## 先看哪些文件

| 文件 | 内容 |
|---|---|
| [主报告](2026-10-12_official-network-protocol-analysis-report.md) | 官方连接、传输、同步帧、业务入场、观战及证据边界；最新官方证据见8.25，自建分块实现见8.26 |
| [架构](2026-10-12_self-hosted-network-architecture.md) | Node业务/C#权威房间、自建协议决定及官方证据映射 |
| [实施进度](2026-10-12_network-implementation-progress.md) | 当前实际代码与测试，已含Android分块基线烟测和未完成验收项 |
| [E-032](../work/network_protocol_case/evidence/E-032.md) | 本轮原指令回放、离线解码、完整边界与manifest哈希 |
| [E-033](../work/network_protocol_case/evidence/E-033.md) | 10组生命周期回放、同批新增删除、托管待创建取消、静态字节核验 |
| [E-034](../work/network_protocol_case/evidence/E-034.md) | 15个原始托管方法、6组静态控制流检查及条件缓存归还 |
| [E-035](../work/network_protocol_case/evidence/E-035.md) | 模式门控的普通/优化/预测分流、队列追赶预算和优化接收回调 |
| [E-036](../work/network_protocol_case/evidence/E-036.md) | 自建64KiB基线分块、2MiB上限、声明/装配字节数校验、SHA-256原子装配、5秒半包超时和Android烟测 |
| [Findings/Paths](../work/network_protocol_case/report/case-handoff.md) | 可审查的全部结论；最新F-083/P-036 |
| [时间线](../work/network_protocol_case/timeline.md) | 追加分析记录及证据编号 |
| [范围](../work/network_protocol_case/scope.md) | 官方研究限定本机离线资料 |

## 对局内研究重点

| 主题 | 原始证据 | 已确认与限制 |
|---|---|---|
| 移动、分身、吐球指令 | E-009/E-010/E-013 | 紧凑字段、move→split→feed本地顺序；服务端执行确认未知 |
| 连续帧与基线 | E-020/E-021 | 原始对象恢复、frame连续性、部分前缀已执行；不能声称事务回滚 |
| 吞噬、质量、删除 | E-023 | 内部质量增量、危险/删除分支与延期回收；生命周期不能随意丢弃 |
| 可见输出与积压 | E-029/E-032 | 模拟继续、保留未读输出、恢复后当前移动/最终质量；不是服务器AOI证明 |
| 出生、删除与合球输出 | E-033 | 父球preid、同批adds/removes、待创建取消；直接贴合合球不证明自然冷却 |
| 对象缓存 | E-001/E-010/E-032/E-034 | 获取与newobj后备、移动/质量归还、场景条件归还和吞噬动画早退；完整生命周期及手机GC尚未测 |
| hash与恢复 | E-024/E-025/E-030 | 本地快照/MD5/报告；服务端比较、错误结果与恢复规则未知 |

## 本轮复现

```powershell
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/decode_official_scene.py --kind sync --hex 64000a06087c1202076010d901
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_output_resume_replay.py --out E:/ballofball/work/network_output_resume_rerun.json
& E:/ballofball/work/archive_network_output_resume.ps1 -VerifyOnly
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_lifecycle_resume_replay.py --out E:/ballofball/work/network_lifecycle_resume_rerun.json
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_lifecycle_static.py --out E:/ballofball/work/network_lifecycle_static_rerun.json
& E:/ballofball/work/archive_network_lifecycle.ps1 -VerifyOnly
& 'C:/Program Files/Python313/python.exe' E:/ballofball/work/network_managed_pool_static.py --out E:/ballofball/work/network_managed_pool_static_rerun.json
& E:/ballofball/work/archive_network_managed_pool.ps1 -VerifyOnly
& E:/ballofball/work/extract_network_scene_dispatch.ps1
& E:/ballofball/work/archive_network_scene_dispatch.ps1 -VerifyOnly
& 'C:/Program Files/Python313/python.exe' C:/Users/Administrator/.codex/skills/reverse-skill/case-review/scripts/review_case.py E:/ballofball/work/network_protocol_case --verify-hashes --strict --format json
```

第一条解出frame124、slot7的split+feed、独立field2=217。`sync`从应用号100开始，不含UDP/TCP传输头；`local`仅支持20250702原生到Unity格式。完整hex在`work/network_output_resume_replay.json`的`cases[].resumed_hex`，可传`--kind local --hex`。末尾index不是已证明的输入执行ACK，delta不是RTT，local格式不携带frame。

E-032 → F-071/F-072/F-073 → P-030分别对应积压后的状态投影、两种缓冲的解码和静态缓存获取路径。3组原始ARM64回放、6条旧输出解码、10条坏输入工具校验通过；重复运行结果SHA256相同，30项哈希核对通过。该阶段严格审查[结果](../work/network_protocol_case/report/2026-10-12-output-resume-review.json)为32证据、73结论、30路径、0错误、0警告。

下一阶段优先验收自建对局的移动、吞噬、彩豆、分身、吐球网络行为及弱网负载，再以手机CPU/分配/带宽结果决定缓存和增量优化。此索引不把已有接口通过视为完整手机联机目标完成。

E-033 → F-074/F-075/F-076 → P-031补齐本地积压中的生命周期。连续分身保留6条出生及父球ID；连续吐球的6条出生中有ID同时删除；新分身、接触彩豆也可同批新增删除。托管`PreRemoveBall`取消未创建对象的静态路径已记录，未测实际Unity动画/GC。该阶段归档57项哈希检查通过，审查保存为`work/network_protocol_case/report/2026-10-12-lifecycle-review.json`。

E-034 → F-077/F-078 → P-032补齐选定缓存归还路径，15个原始方法与6组静态控制流检查通过，两次输出相同，9项哈希核对通过。吞噬动画提前返回只证明跳过本方法尾部归还，不是全局泄漏结论；完整MsgBall拥有者、异常/退出、真实调度和AndroidGC仍待验证。

E-035 → F-079/F-080 → P-033补齐场景分发边界。有效程序集精确引用普查扫描256349个方法体，保留19个完整方法；VideoGame=132与BigSpore=163使用帧同步队列，追赶预算为3/2/当前待处理条目。此为客户端证据，不证明官方服务端节奏或wire兼容。

E-036 → F-081 → P-034记录自建大基线实现：小基线单包不超过256KiB，大基线按64KiB发送，完整装配不超过2MiB并要求声明总字节数精确匹配后再用SHA-256校验；Unity只在整包验证后提交，半包5秒超时关闭。277299字节/5块fixture、伪造总量拒绝、服务端验证及更新后的Windows/Android构建通过；真机烟测77次操作早于此次字节数校验变更。该证据不恢复官方wire，也不代替真实大房间、弱网、TLS/WSS或高负载验收。
E-037 → F-082 → P-035记录自建大增量保护：`RoomActor`在发送前计算完整delta envelope大小，超过256KiB时转入新的基线/分块路径，不把大包误判为socket故障；`DELTA_BUDGET_CHECKS PASS small_bytes=24 oversized_bytes=277247`、完整服务端和真实房间集成验证通过。该证据仍不证明自然大delta频率、弱网、公网TLS/WSS或生产容量。
E-038 → F-083 → P-036记录自建房间编码优化：每个权威tick只构造一次量化实体世界和玩家/视野边界，各订阅复用不可变记录完成AOI筛选与hash。两视角等价性通过；50人/2850彩豆基准中重复构造138.36ms，复用投影59.98ms。该证据是Windows服务端基准，不代表手机帧率或生产容量。

最新严格审查见[Markdown结果](../work/network_protocol_case/report/case-review.md)和[JSON结果](../work/network_protocol_case/report/case-review.json)：36证据、81结论、34路径、0错误、0警告。
