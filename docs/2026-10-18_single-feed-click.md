# 单击吐球门槛对齐（2026-10-18）

本轮仅对齐 main SceneMgr::FeedType(type=0) 已确认的点击门槛，不声称还原完整原版操作手感。

## 原库证据

原始 ARM64 文件 `analysis_libscene_user.so` SHA-256：
`9296df84e00317fcdd953aa1c08c3e4eca8779ce66f2f5d123c62d3cb4a5160e`。
选择器 RVA `0xc0ac0`，点击分支 `0xc0af4..0xc0b38`。
构造器 `0xbf354` 清零计数，`0xbf370` 写入初始窗口时钟。

按原始指令顺序：

1. `now <= next` 拒绝；严格超过 60ms 才能再次选择。
2. 先写 `next = now + 60`。
3. 如果已接受十次且 `now-window < 1000`，拒绝本次，但保留新的 next。
4. 达到十次且窗口满一秒，清零计数并把 window 移到 now；接受本次并加一。

这是计数窗口，不能解释成任意滚动一秒最多十次，也不是整秒桶。
`server/tests/Fixtures/native-feed-click-v1.json` 保留原生 Unicorn 执行结果，
来源为 `work/feed-cadence-20261016/native-cadence-result.json` 的 manualTap。
初始窗口 1000、首次点击 1000，1060 拒绝、1061 接受，第十次1549，
1610 拒绝并把 next 推到1670；2000 接受并重开窗口。

## 实现范围

- UI pointer-down 捕获点击、方向和相对连接起点的单调毫秒；松开不清除待发点击。
- 客户端与服务端共享纯 C# FeedClickGate；窗口起点零，时钟平移不改变门槛。
- 服务端独立校验；客户端时钟相对首次点击的推进不得超过主机推进加250ms。
- 通过 feed_clicks 能力协商；沿用有序可靠 action FIFO 和去重，事件字段明确区别分身。
- 同帧分身与点击依次保留，先分身后点击；每个40ms服务端步最多消费一个可靠事件。
- 点击直接调用物理 pulse，不读写旧 held 冷却。持续按住120ms之后才启用旧长按流。
- 长按仍是原有120ms兼容策略；官方长按由消息526动态配置，目前抓包没有可确认配置值。
- 点击不进入分身/长按的本地预测账本，等待权威出生；实际低延迟/弱网手感仍须真机确认。
- 只有实际出生的点击返回 feed_click_born 音效确认；可靠结果去重，低质量无出生不播放。
- 旧客户端/旧服务器不协商点击，保留原长按行为。
- 仅含旧命令的 replay format1 字节保持原样；含点击的帧用 format2，记录新命令字段。
  不改变原物理参数和 checkpoint/PhysicsRevision。

## 验证与证据

`work/feed-click-20261018/` 保存源码改动前备份、构建日志和测试输出。
`--feed-click` 覆盖原库点击测试数据、60ms等号边界、第十次后拒绝推进deadline、
小于120ms两次真实出生、旧/新回放、真实actor重试去重/无出生/能力拒绝、
真实RoomConnection到UdpRoomHost的协商、同帧分身+点击与旧客户端回退。
既有原生物理pulse/held480行精确状态检查、可靠action恢复和输入回归继续运行。
Unity GameplayAudioSmoke增加短按锁存、长按延迟/松开、点击确认与静音检查。

本轮结果：原库点击测试数据、真实UDP新/旧能力、独立控制丢包、action birth、
原生pulse含480行旧held状态、确认帧回放、action恢复均通过。Unity Mac
输入与音效12项通过；Android签名正式包1.0.33/code36通过元数据与签名验证。
服务器20261017T172336Z-50b2d0已部署，公网health正常；GitCode公开APK与
updates/android.json已校验并发布。未进行本轮Android真机操作手感验收。
