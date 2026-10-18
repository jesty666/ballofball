# 联机页面与主页居中（2026-10-15）

按用户反馈，以现有关系页作为视觉依据。联机大厅、在线玩家、建房、房间成员、邀请、登录及结果重试页改用同一浅绿背景、橄榄绿文字、交替绿列表和柔绿按钮。大厅与房间的主操作按实际数量居中排列，表头、内容列和操作列对齐；登录保留主页背景，表单增加清楚的字段标签。

主页原来的主操作区与底部入口仍沿用删除活动入口前的偏右坐标。本次把昵称/服务器/开始比赛/更多/团战作为一个整体居中；关系、排行榜和魔法屋以同一内容中线等距排列。宽屏增加相等边距，不再按各自横坐标向右拉散。左侧导航、账号头像及右上设置保留各自边缘位置。

实现：[主页](../unity_ball/Assets/Ball/Runtime/UI/ScreenUI.Home.cs)、[联机页面](../unity_ball/Assets/Ball/Runtime/UI/ScreenUI.Network.cs)。网络协议、动作呈现与对局 HUD 没有因本次视觉调整改动，按钮名称、回调、表单字段和未知结果的只读重试保持可用。

## 验证

- Mac 构建通过：`work/network-ui-mac-build-20261015.log`。
- [布局记录](../work/network-ui-layout-20261015/result.txt)：1600×900 与 2400×1080 两种比例的截图均已逐页检查；主页断言主操作区与底部导航同中线、等间距，所有主页入口完整位于画面内。额外覆盖联机大厅、在线、建房、房间、重试及登录。布局截图使用明确的样例数据，不创建真实房间。
- 新 UI 下的 [7 例真实 HTTP 恢复](../work/network-ui-recovery-player-20261015/summary.json) 全部通过，保留单次 POST 与只读确认要求。
- 完整原生应用流程 `work/network-ui-mac-application-smoke-20261015.log` 通过，`processed=77`；登录、真实社交/邀请、创建/准备/开局、观战、重连与退出账号均通过，新 UI 的真实业务截图保存在 `work/network-ui-mac-application-smoke-20261015/`。

预览：[主页 16:9](../work/network-ui-layout-20261015/1600x900_home.png)、[主页宽屏](../work/network-ui-layout-20261015/2400x1080_home.png)、[联机大厅](../work/network-ui-layout-20261015/1600x900_network_lobby.png)、[房间宽屏](../work/network-ui-layout-20261015/2400x1080_network_room.png)、[登录](../work/network-ui-layout-20261015/1600x900_network_login.png)。

最终 Mac、普通 APK 和独立 Debug APK 均已构建，两个 APK 的 v2 签名验证通过；当时的版本指纹与源码/构建副本一致性记录于 `work/network-ui-build-manifest-20261015.json`。用户随后选择先取安装包、稍后安装，因此本版尚无新 UI 真机验收。服务器恢复的独立范围见 [恢复汇总](2026-10-15_network-recovery-fencing.md)。

同日后续：通用构建路径已被[独立控制通道版本](2026-10-15_network-independent-controls.md)更新；本报告对应的原 UI APK 归档在 `unity_ball/Builds/Android/UI-20261015/`，旧 manifest 是历史指纹，不应与当前路径直接比较。新版本保留本次 UI，另有本轮 Mac 完整应用与三例动作原始画面回归；新 Android 包仍按用户选择稍后安装。
