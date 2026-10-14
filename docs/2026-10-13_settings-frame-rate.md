# 设置页与帧率选项

设置页参考 ADB 设备 `a402ea77` 上 `com.ztgame.bob` 的游戏设置实机页面，使用浅绿面板、横向栏目、分隔行和方形绿色勾选态。参考截图：`work/official_game_settings_20261013.png`。

## 行为

- 帧率：低 30、高 60、超高 90、极限 120；默认 60。
- 点击立即更新 `Application.targetFrameRate`，保存到 `appearance.frameRate`，启动时恢复。
- Android 在 UI 线程请求同一分辨率的屏幕模式。30 优先请求 60 Hz，60/90/120 优先请求对应模式；没有对应模式时选择可用模式。系统可以限制请求，目标帧率不等于所有设备都能持续达到的实际帧率。
- 游戏模拟时钟保持原有固定步长。
- 画质、控制、镜头栏目保留材质、MSAA、轮盘模式、复活镜头和全屏自定义布局。
- 设置页新增官方风格的音效、其他栏目；音效开关、球球名字、触感反馈、省电模式均持久化到 `PlayerPrefs`。
- 画质页的四档帧率改为同一横向行展示，选中态使用绿色方形勾选框，布局对齐官方游戏设置页。

## 验证

- Windows 构建通过：`work/settings_fps_windows_build.log`。
- 宽屏与 16:9 设置回归通过：`work/settings_fps_windows_smoke.log`、`work/settings_fps_windows_16x9_smoke.log`。
- 回归逐一点击四档，检查目标帧率、PlayerPrefs、切换栏目及重开选中态；完成后恢复原设置。
- 三种玩法、暂停、设置、自定义布局、结果路由通过：`work/settings_fps_gameplay_smoke.log` 中 `BALL_SMOKE PASSED`。
- 最终 Android 构建通过：`work/settings_fps_android_final_build.log`。
- 已安装至 `a402ea77`，包名 `org.cellgarden.offline`。
- 实机依次请求 30/60/90/120，日志为 `BALL_FRAME_RATE target=... requested_display_hz=...`。
- 本轮实机日志：`work/settings_ui_android_20261013.log`，包含四档完整序列：30→60 Hz、60→60 Hz、90→90 Hz、120→120 Hz。
- 120 档观察到屏幕活动模式 ID 2（120 Hz）；90 档观察到请求基础模式 ID 3，但当次读取活动模式仍为 ID 2，不能据此宣称已测得稳定 90 FPS。
- 强制结束并重新启动后保留 120 档，截图：`work/cellgarden_settings_restarted_20261013.png`。
- 本轮重启后设置页截图：`work/settings_ui_restarted_120_open.png`；四档画质页截图：`work/settings_ui_120.png`。
- 最终恢复手机原来的 60 档，PlayerPrefs 确认为 60；设置页截图：`work/cellgarden_settings_fps_final_20261013.png`。
- 修正 Android UI 线程读取 `Debug.isDebugBuild` 的异常：在调用前从 Unity 主线程捕获值。最终应用进程日志无该异常。

APK：`unity_ball/Builds/Android/CellGardenNetwork.apk`。

首次设置页验证版本 SHA-256：`328360B399ABBBD1F0501BDDFBC98DCC15A06EFAEB6058239B974211E2D0FD6C`。

## 当前安装版本复核（08:04）

- 当前 APK SHA-256：`DCB804362A25D39506E9C6EE4DFAE9CDA5B45110B2913CEE2DC76A6102C80F66`。
- ADB 实际点击四档，逐次读取设备 PlayerPrefs，保存值依次为 30、60、90、120。
- 同一进程日志确认请求刷新率依次为 60、60、90、120 Hz，验证结束保留测试前的 120 档。
- 当前设置页截图：`work/frame_settings_live_verified_20261013.png`；已核对四档文字、选中状态、分类页签与布局。
- 本轮复核复用已经完成的设置实现，没有重新修改游戏或网络逻辑。

本次未进行四档持续游戏负载的帧率基准测试，已验证的是设置应用、持久化、窗口刷新率请求、UI 和现有流程回归。

## 当前安装版本复核（09:19）

- 工作目录中的当前 APK 为 `unity_ball/Builds/Android/CellGardenNetwork.apk`，SHA-256：`5D37E5335465FC312BC17F7AF37B1D22C5358285370CD930AA5BBA609972A27E`。
- 当前代码保留四档设置、立即应用、保存和启动恢复逻辑；已有 Windows 设置回归及三种玩法回归日志仍为 `PASSED`。
- 本次通过设备 root 修改帧率偏好后逐次重新启动，启动日志依次确认 `target=30 requested_display_hz=60`、`target=60 requested_display_hz=60`、`target=90 requested_display_hz=90`、`target=120 requested_display_hz=120`。这是启动恢复与窗口模式请求的验证，不代替实际 FPS 测量。
- 四次读取活动面板模式均为 ID 2（120 Hz），系统未保证跟随窗口请求；不能据此宣称测得稳定 90 FPS。
- 验证后将帧率偏好恢复为本次重启验证前读取的 90，未改动其他偏好。
- 重新打开官方游戏设置页，截图：`work/official_game_settings_recheck_latest.png`，核对浅绿面板、横向栏目、行分隔和方形勾选布局。手机最终停留在官方游戏设置页。
- 本次复用已有设置实现，没有修改游戏代码或重新构建 APK。
