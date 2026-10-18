# GitCode 一键发布

正式分发仓库：[qq_40677486/balls](https://gitcode.com/qq_40677486/balls)。
APK 在 Releases，版本配置在 main 分支的
[updates/android.json](https://gitcode.com/qq_40677486/balls/blob/main/updates/android.json)。

先把游戏的 `ProjectSettings.asset` 中 `bundleVersion` 和 `AndroidBundleVersionCode`
提高，并同步本目录 `android-notes.json` 的 `version`、`title` 和 `notes`。
`notes` 是更新弹窗显示的内容，每个数组元素是一条，可以写长说明并滚动查看。

已打包时，在项目根目录执行：

```sh
node scripts/publish-gitcode-release.mjs --apk ./unity_ball/Builds/Android/CellGardenNetwork.apk
```

也可以双击根目录 `Publish GitCode.command`，先构建正式包再执行相同发布流程。
Node.js 22+、curl、Android Build Tools 必须可用；脚本能找到本机 Unity 自带 JDK。
本机 `.env.gitcode` 已复用现有发布凭证配置，文件被 Git 忽略；其他机器可复制
`.env.gitcode.example` 并填写自己的 Token。**Token 不会进入游戏或云端 JSON。**

先预览：

```sh
node scripts/publish-gitcode-release.mjs --apk ./unity_ball/Builds/Android/CellGardenNetwork.apk --dry-run
```

预览不联网，会校验正式包签名并把待发布文件与 JSON 放在
`work/gitcode-release/v<版本>/`。正式发布会初始化空仓库、创建预发布、上传 APK 和
SHA-256 文件、实际下载核对内容，再切换 latest 并写入云端 JSON。更新配置最后生效，
同一命令可补完部分失败；已有同名文件会先比较内容，拒绝覆盖不同 APK 或回退版本。

## 控制更新策略

云端 JSON 的下面字段可以在 GitCode 编辑，或者通过本地发布配置和脚本调整。

| 字段 | 作用 |
| --- | --- |
| `enabled` | `false` 暂停推荐更新，优先于强制更新设置 |
| `version` / `versionCode` | 显示版本 / 比较用的 Android 版本号，由 APK 自动读取 |
| `notes` | 玩家可滚动查看的更新内容，纯文字数组 |
| `forceUpdate` | `true` 时所有低于本版的客户端都必须更新 |
| `minSupportedVersionCode` | 低于这个数字的旧客户端必须更新，其他旧客户端可稍后更新；默认 `0` |
| `apkUrl` / `apkSize` / `sha256` | 下载地址、准确字节数和摘要，发布时自动生成并校验 |

**安装包版本号、包名、签名与 JSON 必须一致，不能只修改 JSON 版本数字冒充新 APK。**
单纯调整已有版本的策略时，可以先修改 `android-notes.json`，再执行：

```sh
node scripts/publish-gitcode-release.mjs --apk ./unity_ball/Builds/Android/CellGardenNetwork.apk --config-only
```

也支持 `--force-update`、`--min-supported-code 28`、`--disabled`。例如只把当前已发布
版本改成强制更新，在上面命令后加 `--force-update`。恢复可选时把本地配置的
`forceUpdate` 改回 `false`、最低版本改回 `0`，不带强制参数重新执行配置命令。
配置模式仍会确认远端的同一 APK，且不会重复上传附件。

更新 JSON 的公开读取地址为：

```text
https://api.gitcode.com/api/v5/repos/qq_40677486/balls/raw/updates/android.json?ref=main
```

## 玩家更新流程

先手动安装 **1.0.25 或更新版本**，之前的包没有内置更新代码。
以后启动进入空闲主页会检查一次，或者点“关于 → 检查更新”。可选更新可稍后再说，
强制更新需要更新或主动退出；进行中的对局不会被弹窗打断。

点“立即更新”后显示进度、已下载大小和速度，支持取消、失败重试。
切后台会取消未完成下载，返回后可重新下载；完整且校验通过的缓存包可以复用。
完成后点“立即安装”，首次按 Android 系统提示允许此应用安装来源，再回游戏点
“继续安装”，由系统确认覆盖安装。不会自动获取安装权限。

实现与验证记录见 [GitCode 游戏内更新](../docs/2026-10-17_gitcode-app-updates.md)。
