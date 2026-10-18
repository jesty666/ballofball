# 吐球碰边停止

用户要求吐出的孢子碰到地图边缘停住，不再弹回来。新对局取消垂直于墙面的
外向速度，保留沿墙面的切向速度；对角撞到角落时两个方向都停止。普通球、
刺球、吐球质量、冷却、衰减、吞噬和同帧回收规则不改。

## 原有问题与原生证据

`ExecuteFeedPulse` 原来在出生位置被地图裁剪后，直接把对应轴的初始速度取反。
四个方向均能复现约 39.295 世界单位/秒的反向发射，见
`work/feed-edge-20261016/before.json`。飞行中的 `StepProjectile` 另有碰墙速度
乘以 -0.1 的处理。因此原来既有出生时的强反向，也有飞行后的轻微回弹。

保留的原始 ARM64 回放 `server/tests/Fixtures/main-projectile-motion.json`
记录主库 UpdateFeedWheel、FeedMove、BorderCheck 的真实执行轨迹，源 SO SHA256
为 `9296df84e00317fcdd953aa1c08c3e4eca8779ce66f2f5d123c62d3cb4a5160e`。
靠墙孢子第 1 帧的 X 速度从正值变为负值，原版确实有轻微回弹。本次“碰边停住”
是用户指定的产品调整，不把它表述成对原版行为的逐字节复刻。

## 权威、预测与版本

出生点仍按孢子半径的一半约束在地图内，但不再把发射方向翻转。飞行中碰边
只清零发生碰撞的速度分量，斜向孢子可以沿边滑行并按原系数衰减。服务器、
本地模拟、未确认吐球预测和已认领孢子外推都使用相同的规则。

MatchConfig 的 `FeedStopsAtBoundary` 默认开启。场景基线标识为
`ball-domain-network-3-feedstop`，自有物理 codec v2 显式携带该标志；新版客户端
同时读取旧基线及 codec v1，旧版客户端不能把新规则误当成旧规则预测，需要
覆盖安装新 APK。压缩物理仍使用原有有界编码，展开后再完整校验。

完整回放分别标识 2/3 秒复活及旧回弹/新停止四种配置。旧版原生轨迹与 held-feed
固定样本显式采用旧回弹规则，原始样本和字节指纹不重新生成。JSON 检查点保存
边界规则；旧检查点缺少标志时按旧回弹恢复，不静默改变未结束对局的物理。
新规则从新开的对局生效，重连已有旧局仍沿用它原来的规则。

## 验证与交付

证据位于 `work/feed-edge-20261016`，最终发布和安装包身份见 `delivery-manifest.json`。

- `before.json` / `after.json`：四个方向出生反向及飞行碰墙的前后对照。
- `FeedBoundaryChecks`：四边、四角、质量守恒、法向停止、切向保留、100 步不回弹，
  四种回放配置、codec v1/v2、基线及检查点规则一致性。
- `OwnedActionPredictionChecks`：实际吐球出生回执、临时到 canonical 身份认领、
  碰墙后已认领孢子轨迹与共享权威逐帧一致，旧回弹也单独覆盖。
- `FeedPresentationChecks`：新停止和旧回弹的网络呈现，以及原有生命周期和零分配检查。
- `domain-full-fourth.log`：完整 .NET 回归；137 个 PASS 标签不是独立测试用例数量。
- `linux-release-checks.log`：Linux Docker 中使用待发布 Domain/Room/Protocol DLL，
  验证边界、已认领预测、原生 held 固定字节和 400 步原生运动样本；无网络和生产数据库访问。

Unity 画面报告、真实域名匹配报告及后端最终健康检查也在同一证据目录，按实际
完成结果记录。界面夹具不等于手机测试，短局功能测试不等于弱网或容量验收。

最终后端 `20261016T062610Z-9a5593` 已通过 `run-release.sh` 切换，健康检查全部
通过，持久化数据、密钥及无关容器保留。`visual/report.json` 在 1600×900 和
2400×1080 中验证真实 Domain 孢子碰边及滑行，截图已人工查看。
`normal-live/result.json` 通过正常客户端注册/恢复、50 人自由匹配、IPv6 UDP、
移动/分身/吐球及清理，`feedStopsAtBoundary=true` 同时确认线上权威和自有预测
的规则，Unity 错误数为 0。测试不包含真实手机触屏碰边操作。

安卓交付包为 `unity_ball/Builds/Android/CellGardenNetworkDebug-20261016-feed-edge-stop.apk`，
SHA256 为 `397126b6d879bfe871425356dc57a038408cd34e76d207c6a8dd0c9930715c01`。
已校验原有 debug 签名，保留横幅自适应和真人/人机人数显示，按用户选择交付
安装包，未自动安装到手机。
