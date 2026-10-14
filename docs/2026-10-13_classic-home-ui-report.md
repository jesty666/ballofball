# 经典主页 UI 更新记录

本次将 Unity 主页调整为用户提供的《球球大作战》经典绿色主页参考布局，并保留现有主页按钮的实际功能。实现目标是让手机上第一屏具备左侧游戏/聊天栏、左上玩家信息、中央装扮球、右侧昵称与服务器操作区、右上入口、底部四个功能入口和悬浮岛装饰。范围为用户提供的参考图、本地已解包资源、自建 Unity 项目以及用户授权连接的 Android 设备；本次未修改官方应用和服务。

## 变更

- `ScreenUI.Home` 使用独立的全屏背景层，避免页面底色遮住背景纹理。
- 统一右上入口为更多玩法、组队大厅、装扮、观战频道、找朋友和设置。
- 统一模式入口、昵称输入、服务器选择、开始比赛、团战模式和联机大厅的尺寸与位置。
- 中央装扮球缩小到参考图比例，并加入左下悬浮岛装饰。
- 新增官方解包图标的导入记录和候选图集检查脚本：`work/prepare_home_reference_art.py`。
- 官方完整悬浮岛 mesh 尚未在已定位的主页 UI bundle 中找到；`reference_island.png` 是用户参考图的裁片，来源已在 `Home/sources.json` 标注。

## Evidence -> Finding -> Path

### E-001

- title: Windows 主页截图
- source_type: screenshot
- source_ref: `work/home_reference_windows_smoke.log`
- artifact_path: `unity_ball/Builds/NetworkWindows/Smoke/home.png`
- repro_command: `Builds/NetworkWindows/CellGarden.exe -ballSettingsSmoke -screen-width 1600 -screen-height 720 -screen-fullscreen 0`
- raw_excerpt: `BALL_SETTINGS_SMOKE PASSED`

### E-002

- title: Android 主页截图与包安装
- source_type: screenshot
- source_ref: ADB device `a402ea77`
- artifact_path: `work/cellgarden_home_20261013.png`
- repro_command: `adb -s a402ea77 install -r unity_ball/Builds/Android/CellGardenNetwork.apk`
- raw_excerpt: `Success`; focused activity is `org.cellgarden.offline/com.unity3d.player.UnityPlayerActivity`

### F-001

- title: 主页布局与交互通过回归
- severity: info
- category: design
- status: validated
- evidence_ids: [E-001, E-002]
- location: `unity_ball/Assets/Ball/Runtime/UI/ScreenUI.Home.cs`
- impact: 主页入口和已有主页功能保持可用，Android 首屏已显示经典绿色布局。
- confidence: high
- repro_steps:
  1. 安装 `CellGardenNetwork.apk`。
  2. 启动应用并查看主页。
  3. 点击设置、魔法屋、服务器、开始比赛和团战模式入口。
- remediation: n/a

### Path-001

`ShowHome -> ScreenUI.Home -> HomeShortcut/HomeButton -> ShowHomeSkins/ShowHomeServers/ShowModes`

## 构建与校验

- Windows build: `BALL_NETWORK_WINDOWS_BUILD PASSED`
- Windows 16:9 smoke: `BALL_SETTINGS_SMOKE PASSED`
- Windows 三种玩法、暂停、设置与结果路由 smoke: `BALL_SMOKE PASSED`，日志 `work/home_reference_gameplay_smoke.log`
- Android build: `BALL_NETWORK_ANDROID_BUILD PASSED`
- APK: `unity_ball/Builds/Android/CellGardenNetwork.apk`
- APK SHA-256: `FCD34F1EE9D6524919DE5F3982973CFA1448386F2E53EDADEBA39B208295580B`
- 本地服务健康检查：`{"status":"ok","roomHostReady":true,"protocolVersion":1}`

手机截图：`work/cellgarden_home_20261013.png`、`work/cellgarden_home_settings_20261013.png`、`work/cellgarden_home_skins_20261013.png`、`work/cellgarden_home_modes_20261013.png`。首屏截图 SHA-256：`D5639C4071A34EEDD3487FAD26C6DAF2DECF4E644CB41A968B2598120A865A05`。

主页图形已经更新；聊天、找朋友和观战入口目前沿用联机大厅路由，宠物岛沿用装扮入口，排行榜仍显示现有暂无排名状态。官方活动和社交业务没有因这次 UI 更新而实现，不能据此称为官方完整业务复刻。
