# 1.0.39 孢子显示推离修复

1.0.38的`KeepNewFeedOutsideBodies`把孢子的显示坐标挪出所有活球的显示半径。
确认流在首次显示时调用，预测流每帧调用，导致靠近的球看起来推着孢子走。
实际孢子坐标、吃孢子规则和积分结算未被该函数修改。

移除函数及两处调用。孢子保留原有权威/插值/预测采样位置；复用已有在球体
后方的深度测试遮挡，不增加位置偏移。保留孢子生产者皮肤、生命标记和预测/
确认流交接。不修改后端物理、移动速度、吞噬距离或吐球节奏。

## 证据与验证

- `work/feed-push-analysis-20261018/result.json`：原函数源代码不变的.NET执行，
  固定在x=110的14分孢子在靠近的400分球前被画到111.955、112.955等位置。
  实际EatFood仍能将400分加到414分。这不是手机复现录像。
- `work/release-1.0.39/owned-feed-renderer-report.json`：Unity Mono实际预测渲染，
  54帧生命/接管/回退链路的权威状态校验通过，4个合成重叠位置的实际孢子
  网格中心与输入采样一致。重叠采样仅为显示契约测试，不篡改权威状态。
- `work/release-1.0.39/pre-fix-owned-feed-report.json`：只在验证副本临时换回旧版
  WorldRenderer，同一用例触发预期错误`Approaching mother pushes predicted feed
  position away`；随后自动恢复验证副本的修复源码。
- `work/release-1.0.39/display/report.json`：Mac Unity两个横屏比例，241项通过、
  0运行错误。包含真实Domain吐球出生、球靠近静止孢子而显示不偏移、实际EatFood
  恢复积分并清除网格、两颗己方球以相反方向吐球时坐标一致。
- `.NET --spore-producer`和`--owned-action-prediction`通过。
- 当前ADB列表为空，本轮未声明完成Android手机交互测试。

正式版本1.0.39，Android versionCode 42；复用原正式签名和生产域名。
本次修复仅需更新客户端，后端沿用已部署的`20261018T100011Z-1de4d3`。

正式包已发布GitCode `v1.0.39`，原签名校验、公开APK下载SHA256一致性及
匿名更新JSON核对通过。更新JSON最后激活，保持可选更新、最低支持版本0。
下载：https://gitcode.com/qq_40677486/balls/releases/download/v1.0.39/ball-v1.0.39-android.apk
