# 自定义启动画面与 Android 正式包

启动画面使用新生成的绿色球球插画，中文标题“球”、副标题“AI 自制精简版”，
底部显示准备状态和 IPv6 网络要求。保留现有 1.2 秒启动节奏，没有虚构加载百分比。
全屏插画按比例覆盖屏幕、标题与状态位于安全区；Android 应用图标也使用新的
绿色球球图标。孢子仍为用户指定的静态原图，没有重新启用流光。

## 构建入口和正式签名

- `bash tools/build-unity.sh android` / `Build Android.command`：真正的非 Development
  正式 APK；包名沿用 `org.cellgarden.offline`，应用名“球”，版本 1.0.1，版本号 3。
- 正式业务地址仍为 `http://ball.714217.xyz:7080`，构建前校验该值。该地址使用 HTTP，
  正式包显式使用 `AlwaysAllowed` 传输策略；不可保留仅开发包可用的 HTTP 策略。
- ARM64 / IL2CPP Release；关闭脚本调试和 Profiler 连接。保留完整游戏与自动登录流程。
- `android-debug` 保持独立 `org.cellgarden.macdebug` 与开发标记，便于后续诊断。
- 首次创建的正式签名位于 `/Users/orange/.local/share/ballofball/android-signing/`，
  私钥和 `release-signing.json` 均为 0600，目录 0700，不进入仓库。**请私下备份整个
  目录，后续升级必须复用同一签名。** `tools/prepare-android-release-signing.py` 在
  已有配置时只复用，配置不完整则拒绝生成替代密钥。可通过 `BALL_ANDROID_SIGNING_CONFIG`
  指定备份恢复后的配置路径；不在命令参数、日志或构建回执中写密码。
- 正式版和之前的独立调试版是两个应用，登录存储隔离；正式版首次登录后继续自动登录。

本次只改客户端启动与打包，不需要更新后端。

## Unity 标识和验证范围

通过 Unity 6.3 的正式 `PlayerSettings.SplashScreen.show` / `showUnityLogo` 关闭引擎
启动屏，并在每次构建前核对读回值，不修改引擎文件。API 参见
[Unity 6.3 SplashScreen.show](https://docs.unity.com/en-us/engine/6000.3/script-reference/unityeditor/playersettings/splashscreen/show)。

证据在 `work/production-launch-20261016/`。首次实际截图发现新图被旧格式的精简 meta
迁移成单通道，背景变白；虽然旧夹具的资源存在检查通过，人工图像检查拒绝该结果。
原始截图和日志保留在 `visual-white-import/`。已改为完整当前版本 RGB 导入设置，
构建前强制 Default 彩色纹理和无压缩，并重新构建、查看实际画面。

正式包名与签名保持不变；按用户后续要求，应用显示名与启动标题统一为“球”，
版本号递增到 3，以便覆盖已安装的本轮早期包。

启动、主页与既有 UI 的 Mac 横屏检查覆盖 1600×900 和 2400×1080；正式 APK 另外核对
签名、Android manifest、包名/版本、ARM64、非调试标记与打包配置。不能据此推断双手机、
跨公网弱网或 120Hz 性能已经验收。

最终文件为 `unity_ball/Builds/Android/Ball-1.0.1-Android-arm64.apk`，约 51.2 MiB。
正式签名与原持久私钥指纹一致，manifest 的应用名为“球”，版本号 3，非调试，
开发检查类没有进入 IL2CPP。已在 Android 16 小米覆盖安装并冷启动，目标包名、
前台 Activity、版本号、实际对局截图及启动异常计数均核对通过。

手机录屏在旋转时停留在竖屏桌面，未作为启动插画的视觉通过证据，现场移入
`phone-recorder-inconclusive/`。启动插画完整画面以同源码/素材的 Mac 双比例实际
渲染验证为准；真机证明的范围是安装、冷启动与实际对局显示。完整交付与哈希见
同目录 `delivery-manifest.json`。

## 生成素材与原始提示词

使用内置 image_gen（imagegen 技能），未使用 CLI/API fallback。最终图片已复制进项目：

- `unity_ball/Assets/Ball/Runtime/Resources/Art/Launch/launch_background.png`
- `unity_ball/Assets/Ball/Runtime/Resources/Art/Launch/app_icon.png`

背景提示词：

```text
Use case: stylized-concept
Asset type: actual landscape mobile game launch background, 16:9, edge-to-edge artwork without a device frame.
Primary request: a clean, polished startup illustration for a small ball-eating multiplayer game whose existing interface uses mint green, light lime and soft cream clouds.
Subject: a few original glossy round jelly balls with tiny friendly faces, one leaf-green hero ball and two smaller yellow/blue balls, floating low in the scene among small luminous pellet dots. Keep them simple and original.
Scene/backdrop: airy abstract mint-and-lime world with broad soft cream cloud shapes, subtle rounded hills and gentle depth. Premium casual game illustration, playful and calm.
Composition: landscape 16:9; place the three balls as a compact group in the lower third, not cropped; keep the central upper half spacious and low-detail so native Chinese title text can be overlaid cleanly. Keep the extreme left/right edges decorative only, safe for crop on wide phones.
Lighting: soft daylight, gentle rounded highlights and restrained shadows; no harsh bloom or glowing streaks.
Text: none. No letters, logos, watermark, UI controls, progress bars, Unity marks or official game characters. This is a production background asset, not a screenshot or mockup.
```

图标提示词（以上背景图作为参考图）：

```text
Use case: precise-object-edit
Asset type: square Android game launcher icon that also appears briefly on the Android system launch screen.
Use the provided illustration only as reference for its original friendly leaf-green round jelly hero. Create a clean square app icon with that same single glossy green round character, two small leaf sprouts, round dark friendly eyes, tiny happy mouth and rosy cheeks. Face must be large and recognizable at 64px. Mint-to-cream soft background, gently rounded casual-game 3D rendering. Character fully within the central 66% safe zone with generous margins for Android adaptive circular cropping. No other characters, hills, text, letters, watermark, logo, device frame, app mockup or glowing streaks. Flat square raster icon asset, opaque background.
```
