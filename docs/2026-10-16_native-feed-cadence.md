# 原版持续吐球调度核对

本轮确认：当前项目的固定 120ms 长按策略不能标为“原版间隔”。原库初始化写入
127ms，但原版实机样本的连续发送间隔约为 78ms；二者不能相互代替。已恢复原库
526 号参数更新的解析、校验和赋值路径，尚未获得这段实机对局生效的更新消息。
本轮保留生产玩法常数，不把初始值或抓包中位数直接填进服务端。

用户另行指定的“孢子碰边停住，斜向保留沿边运动”继续有效，详见
[已交付的边界规则](2026-10-16_feed-boundary-stop.md)。原库调度分析不改变该选择。

## 原始依据和执行范围

- 原始恢复镜像：`/Users/orange/Downloads/ball/hot_cache/analysis_libscene_user.so`，
  SHA256 `9296df84e00317fcdd953aa1c08c3e4eca8779ce66f2f5d123c62d3cb4a5160e`。
- 管理层接口：`/Users/orange/Downloads/ball/cs_dump/dump.cs` 的 `FeedType`、
  `UdpSendOpt`、`SetParamList`。旧的顶层 `Downloads/cs_dump` 路径现已失效。
- 当前 ELF 包装的 `.text` 与原镜像对应字节相同。交叉引用扫描启用了 Capstone
  `skipdata` 并核对扫描末端；不能把遇到嵌入数据提前停止后的空结果当“无调用”。
- `work/feed-cadence-20261016/` 保存反汇编、三份可重跑脚本、输出和来源哈希。
  全程只在 Unicorn 中执行 ARM64 字节，不在宿主加载原版 SO，不连接原版服务。

| 原库入口（RVA） | 本轮确认 |
| --- | --- |
| `SceneMgr::simple_encode` `0xc0e20` | 两个间隔初始值均为 127，经原始 XOR 循环写入字符串 |
| getter A `0xc5388` / getter B `0xc5954` | 解码为十进制；数值 0 回退到 127；不等于空字符串可安全回退 |
| `SceneMgr::FeedType` `0xc0ac0` | 单次和长按有独立门槛；释放类型清空两个长按期限 |
| `SceneMgr::SyncMsgLoop` `0xc2474` | 后台循环也持续检查长按期限，并非仅 Unity UI 回调推进 |
| `RetUpdateFeedInterval::Unmarshal` `0x6f328` | 恢复 526 号消息五个字段与对象内存映射 |
| `handleFeedUpdate` `0xc3a34` | 原始摘要运算、判断及 setter 调用用合成消息执行验证 |
| `simple_encode_set` `0xc6c20` | 独立 A/B 赋值；非强制路径包含原始调用者范围检查 |

16 组调度夹具执行原始初始化、getter、setter、选择器指令；只替代 libc 字符串/
十进制转换及最终网络发送边界。发送桩只记录尝试，不冒充真实命令送达或产球。
`SyncMsgLoop` 本轮是静态调用链核对，没有执行整个后台线程或测出原版 UI 频率。

另 5 组消息夹具执行原始构造、protobuf 解析、handler、MD5、比较分支、调用者
范围检查、setter 和 getter。只替代有界分配/复制、十进制及十六进制格式化等
libc 边界。消息均为合成测试数据，没有导出实机身份、参数签名或原始网络载荷。

## 调度语义

长按 `type=1` 的 A/B 期限分别推进，条件是当前毫秒数**严格大于**期限，或期限为
0。`flag=0` 通过 B 发送 kind 2；`flag=1` 通过 A 发送 kind 3。另一路期限即使
本次不发送仍会更新，不能合成一个公共 cooldown。`type=2` 清零 A/B 期限。

单次 `type=0` 要求当前毫秒数严格大于下一次点击期限。原库先将该期限设为
`now+60`，再检查一秒窗口内的 10 次限制；因此被窗口限制拒绝的点击也可能推进
60ms 门槛。`flag=0/1` 分别发送 kind 1/3。边界等号与拒绝后的计数顺序均已执行核对。

127ms 是初始配置，不是可见发送周期。例如在受控 16ms 轮询中间隔为 128ms，
40ms 轮询则为 160ms。这些是夹具结果，不是原版手机的实际调用频率。

## 526 号消息的已确认部分

原始 `msgParse` 在 `0xc1fe8` 匹配 526，解析成功后把以下字段传给 handler：

| protobuf 字段 | 类型 | handler 用途 |
| --- | --- | --- |
| 1 | uint32 | 间隔 A |
| 2 | string | 校验文本，不写入报告 |
| 3 | uint32 | 辅助校验数值 |
| 4 | bool | 强制标志 |
| 5 | uint32 | 间隔 B |

5 组原始消息执行结果：有效合成消息可分别设 A/B；校验不符且不强制时保持原值；
强制分支可更新；A=0 整条更新不生效；A 非零、B=0 时 B 的 getter 回退到 127。
这恢复了**更新接受与赋值逻辑**，并未恢复原版服务端如何选出实际参数。

## 既有实机抓包对照

离线重读用户此前授权的 `session02-app10339.pcap`，共 27452 条记录。复用已恢复的
CRC、分片重组和 Zstd 边界后再识别消息，不做载荷字节搜索。未完整解码/丢失的
部分继续未知，不能据此断言原版从未发送 526。

- 吐球 47 号命令共 826 包，可靠重传去重 13 包后为 813 条：kind 1 为 41 条，
  kind 2 为 772 条，kind 3 为 0 条。
- kind 2 的 735 个不超过 500ms 的相邻间隔，中位数 77.617ms，P10 72.463ms，
  P90 80.996ms。该分布包含网络调度和抓包抖动，不能直接作为权威产球间隔。
- 当前可确认的下行消息中没有 526。不能从 127ms 初始化值解释这段约 78ms 的
  实际连续发送；也不能从包间隔反推未知的 A/B 配置或精确 UI 调用周期。

## 当前代码与下一步

`MatchSimulation.TrySelectHeldFeedPulse` 仍是显式的项目兼容输入策略：固定 120ms，
由 40ms 权威步进处理。单次原生物理吐球已分离，仍可独立核对。要替换兼容策略，
需同时确定实际参数来源、单次/长按输入映射，以及对应的权威执行与预测版本。
旧回放和已有对局不能静默变速。

该调度核对仅新增证据与文档，没有据此修改生产间隔或重启后端。核对时运行的是
`20261016T062610Z-9a5593` 的边界停止版本；Mac 恢复 IPv6 后已复核公网健康状态。
其后新增的收藏功能另见[魔法屋与孢子收藏](2026-10-16_spore-house.md)。
这些结果不代表弱网、满真人容量、双手机或 120Hz 体验已完成验收。

重跑方式（仓库根目录）：

```sh
work/native-ingame-audit-20261015/.venv/bin/python work/feed-cadence-20261016/native_feed_cadence.py
work/native-ingame-audit-20261015/.venv/bin/python work/feed-cadence-20261016/native_feed_update.py
work/native-ingame-audit-20261015/.venv/bin/python work/feed-cadence-20261016/probe_capture.py
```
