# 在这台 Mac 开发

项目现在使用 **Unity 6.3 LTS / 6000.3.26f1（Apple Silicon）**。在 Unity Hub 中添加 `unity_ball` 子目录，或直接双击根目录的 `Open Unity.command`。

## 日常开发

正式包使用 `Build Android.command` 或 `bash tools/build-unity.sh android`：输出
`unity_ball/Builds/Android/CellGardenNetwork.apk`，现为正式签名、非开发构建，默认
连接域名正式服。独立调试版继续用 `Build Android Debug.command`。请保留并私下
备份 `~/.local/share/ballofball/android-signing/` 中的正式签名，后续升级不能更换。
启动图、1.0.1 安装包与验证说明见 [正式包说明](docs/2026-10-16_production-launch.md)。

1. 双击 `Open Unity.command` 打开编辑器。第一次图形界面启动会显示 Unity 软件条款窗口，阅读后勾选同意并继续即可进入项目。
2. 打开 `Assets/Ball/Scenes/Bootstrap.unity`，点击 Play。场景本身是空的，游戏会自动创建界面和世界。
3. 双击 C# 脚本会打开 Visual Studio Code；也可以打开 `Ball of Ball.code-workspace` 同时查看客户端和服务端。
4. 修改客户端后，在 Unity 菜单 `Ball/Verify Domain` 运行现有游戏逻辑检查。

已安装 VS Code 的 Unity、C# 和 C# Dev Kit 扩展；Unity 的 IDE 集成包会自动生成项目文件。

## 联机开发

双击 `server/start.command` 启动业务、房间和 UDP 服务；双击 `server/stop.command` 停止。按当前测试要求，启动入口默认选择 Mac 活跃网卡上的非临时全局 IPv6；HTTP/WS 监听 `::`，UDP 绑定选中的具体 IPv6，并同步客户端开发配置。这样 UDP 回包不会被 Mac 的临时 IPv6 地址替换。

当前配置的业务地址为 **http://[240e:460:8070:3f2f:7:c2a0:f3c:7051]:7080**（2026-10-15 本局结算与互关版本，在用户恢复 IPv6 后已同步新地址、保留数据升级服务）。Mac 和安卓手机的联机登录页面使用这个完整地址；IPv6 的 URL 需要方括号。网络地址变化后重新启动服务，再重新打包 APK；已有 APK 也可以直接在登录页修改地址。

当前网卡同时有自动配置和 DHCPv6 的全局地址，自动选择若提示候选不唯一，可明确使用稳定地址启动：`./server/start-local.sh --public-host 2409:8a38:80a2:dee0:18f3:5ab0:b901:8815 --bind-host ::`。本次服务已使用此地址，UDP 回包也绑定同一地址。

命令行入口：

```sh
./server/start-local.sh --ipv6
# 手动指定本机地址：
./server/start-local.sh --public-host 2409:8a38:80a0:c8a0:1ca0:7d8e:2cd0:e9e2 --bind-host ::
./server/stop-local.sh
./server/verify.sh
./server/sync-unity-protocol.sh
```

协议文件 `server/protocol/room.proto` 修改后执行同步脚本，再回 Unity 等待编译完成。本地账号数据和服务密钥保存在忽略提交的 `server/data`；重启服务会继续使用这些数据。

## 构建

- 双击 `Build Android.command`，输出 `unity_ball/Builds/Android/CellGardenNetwork.apk`。
- 两台手机的旧 Windows 包签名与 Mac 不同。双击 `Build Android Debug.command` 输出独立 `CellGardenNetworkDebug.apk`，包名为 `org.cellgarden.macdebug`、应用名为 `Cell Garden Debug`，可以与原版共存。
- 双击 `Build Mac.command`，输出 `unity_ball/Builds/NetworkMac/CellGarden.app`。
- 也可在 Unity 菜单 `Ball/Build` 选择 Android 或当前电脑的构建。

双击构建入口使用 `verification_mac/project` 副本，因此主项目编辑器可以保持打开。构建日志在 `unity_ball/Logs/mac-android-build.log` 和 `mac-mac-build.log`。

## 工具链

- Android SDK：复用 Android Studio 的 `~/Library/Android/sdk`。
- SDK 命令行工具：更新为 Unity 6.3 所需的 16.0。
- NDK 和 JDK：使用当前 Unity 编辑器内的配套版本，不再引用旧 Windows 的 `tools/android`。
- 服务端：Node.js 24.21.0 与 .NET SDK 10.0.401；启动脚本会自动发现本机安装。
- IPv6：业务 HTTP、房间 WS 和 UDP 均支持全局 IPv6 地址；HTTP/WS 的 `::` 监听保留 IPv4 兼容，本轮 UDP 使用公布的具体 IPv6 地址。
- .NET CLI 已加入登录终端的 PATH；新开终端可直接运行 `dotnet`。

需要替换 Android 工具链时，可设置 `BALL_ANDROID_SDK`、`BALL_ANDROID_NDK`、`BALL_ANDROID_JDK`。需要替换编辑器时，可给构建脚本设置 `UNITY_EDITOR`。

APK 为 ARM64 开发调试包，最低 Android 7.1（API 25）、目标 API 35。手机需启用开发者选项与 USB 调试后，才能通过 ADB 安装和验证真机运行。

## 本次验证（2026-10-14）

- Unity 项目编译、三种玩法的确定性回放和网络协议检查通过。
- Mac ARM64 客户端成功构建，实际运行的单机界面与玩法检查通过。
- Mac 客户端完整联机流程通过：注册、好友、邀请、房间对局、后台恢复、重连、观战与匹配。
- 服务端编译与现有测试通过，局域网服务和实际 UDP 双客户端负载检查通过。
- Android APK 已成功构建，当前约 77.5 MiB；签名验证通过，确认 ARM64、最低 API 25、目标 API 35。

客户端运行日志在 `unity_ball/Builds/mac-player-smoke.log` 和 `unity_ball/Builds/mac-network-smoke.log`；联机截图在 `unity_ball/Builds/NetworkMac/CellGarden.app/NetworkSmoke`。初始 Mac 配置阶段未进行安卓手机真机安装与运行验证。

随后两台 Android 手机已升级独立调试包，并通过同 Wi-Fi 全局 IPv6 的双机 UDP/WS 测试：2 真人诊断房间中均约 60 FPS，输入确认 P95 为 UDP 49.17/50.34 ms、WS 33.71/65.90 ms，拒绝 0；Android 13 手机自身完整 HTTP/UI 流程也通过。该结果不代表跨运营商公网或 50 台手机容量。联机修复、原始记录与统计范围见 `docs/2026-10-14_network-mac-review.md`。

2026-10-15 第一轮启用连续快照时间线与自适应缓冲，并更新两台手机的 **Cell Garden Debug**。同 Wi-Fi 全局 IPv6 注入波动对比中，对方稳态直行的停顿样本从约 14%–16% 降到 0；这个定量结果排除了转向后 0.6 秒，不代表操作瞬态已平滑。缓冲会增加呈现延迟；当轮数值与范围见 [网络波动画面平滑](docs/2026-10-15_network-jitter-smoothing.md)。

同日关系页面按提供的参考图改版：首页底部“关系”直接打开独立页面，搜索、在线/昵称排序、7 行分页、申请接受/拒绝及好友详情继续使用真实好友服务。顶部关注栏明确显示“互关”数量；目前服务只支持双向好友，粉丝、官方认证与私聊入口显示未开放，头像使用默认球、缺失的段位不填假值。两档布局和登录取消返回检查通过，19 张示例数据截图位于 `work/relations-layout-final-20261015`；真实服务器完整业务/联机应用检查通过，日志为 `work/relations-business-smoke-20261015.log`。

主页随后按新标注参考图精简：移除活动、宠物入口、大球/浮岛等装饰，主区保留本轮昵称、服务器、更多玩法、开始与团战，底部保留关系、排行榜、魔法屋。主页单独按 `1600×900` 设计并横向适配手机宽屏，关系页仍使用自己的 `1600×720` 比例。左上账号名只读取当前登录会话的 `account.username`，不再读取本轮昵称；未登录时显示“未登录”。编辑/随机昵称及换肤均不会覆盖账号名，12 字中文昵称可单行完整显示。两种画幅的 10 张布局截图与检查结果在 `work/home-layout-final-20261015`；实际登录、改昵称、退出登录及完整联机流程通过，日志为 `work/home-business-smoke-20261015.log`。

本轮进一步修复移动中操作导致的呈现抖动：无效分身不会反复收回位置补偿，转向/停止/吐球沿同一服务器轨迹播放，相机连续跟随分身/合并变化。首页默认服务器，局内每秒测量真实往返延迟，登录后通过 Keychain / Android Keystore 保存 refresh 会话供下次自动登录。Mac 与 Android 13 真机各两轮稳定/波动动作场景、C# 回归、Node 14 项、完整应用流程及两平台安全存储均通过；新版 Mac/两种 APK 已构建并验证签名。Android 13 已 install -r 升级独立调试包并回到正常主页，原应用保留。详细范围、原始逐帧记录、包哈希与剩余限制见 [联机操作连续性报告](docs/2026-10-15_network-action-continuity.md)。

2026-10-15 孢子专项进一步修复了“先在出生点停几帧再飞”和弱网外推速度时间单位错误，按历史生命绘制短寿命/被吞噬/槽位复用的孢子。本轮 Mac 与 Android 13 稳定/轻微波动四轮均未测到运动孢子的可见停顿，C# 全套及新版 Mac 完整应用流程通过。新 Mac、普通 APK、独立 Debug APK 已构建并验证签名，Android 13 的 Debug 应用已升级并恢复正常主页。保留既有播放缓冲，并未实现本地孢子预测；具体口径、包哈希和限制见 [孢子飞行专项](docs/2026-10-15_network-feed-flight.md)。

随后用户确认吐球正常，继续修复新分身出现后短暂停锚：Body 按完整历史生命、质量及 spawn 取样，母球缩小、新球出生和镜头使用同一时域。Mac 与 Android 13 稳定/波动四轮共 60 个新小球均在首次绘制后的下一帧移动，C# 全套、普通 Mac UI 流程及新包安卓吐球弱网回归通过。Android 13 Debug 已升级最新包；普通 APK 与 Mac 也已构建，最新哈希和证据见 [新分身出生停顿](docs/2026-10-15_network-split-birth.md)。

2026-10-15 主页居中与联机 UI：主操作区及关系/排行榜/魔法屋改为同中线，16:9 与手机宽屏使用均匀边距；联机各页面统一关系页的浅绿样式。Mac 两种画幅共 22 张布局截图、新 UI 下 7 例 HTTP 恢复和完整联机应用流程通过。当前新包版本见 `work/network-ui-build-manifest-20261015.json`；是否已安装手机及真机运行结果以该记录和 [UI 报告](docs/2026-10-15_network-ui-alignment.md) 为准。后端已完成本机受控升级，保留数据库，见 [恢复汇总](docs/2026-10-15_network-recovery-fencing.md)。
