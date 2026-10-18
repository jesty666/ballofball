# GitCode 发布与游戏内更新

客户端 **1.0.25 / versionCode 28**，已发布到用户指定的
[GitCode 仓库](https://gitcode.com/qq_40677486/balls/releases)。版本配置已写入
[main/updates/android.json](https://gitcode.com/qq_40677486/balls/blob/main/updates/android.json)，
首次策略为 `enabled=true`、`forceUpdate=false`、最低版本号 `0`。

## 玩家行为

正式 Android 包启动到空闲主页后检查一次，关于页显示当前版本并提供检查更新。
账号恢复、匹配、其他弹窗和对局期间推迟自动提示；自动检查失败保持静默，手动检查
提供重试。比较实际 Android `versionCode`，不按版本字符串猜测新旧。

更新弹窗沿用浅绿圆角布局，显示版本变化、包体大小和可滚动的更新内容。下载显示
进度、已下载大小与速度，可取消或失败后重试；下载期间提供取消按钮。强制更新隐藏
关闭按钮、消费返回键，保留主动退出；翻页不会绕过独立更新层，不用制造闪退实现。

文件通过 `DownloadHandlerFile` 直接写入私有缓存的 `.part`，总量按清单限制；后台
或取消时删除未完成文件。完成后在工作线程核对准确字节数和 SHA-256，原子改名。
明确禁止 HTTPS 重定向降级到 HTTP；测试回环例外只用于开发专用调用，发行包没有
这些测试入口。[Unity 下载处理文档](https://docs.unity3d.com/cn/6000.0/ScriptReference/Networking.DownloadHandlerFile.html)
说明了直接写文件的行为。

点安装后，Java 再核对新版本号、包名和当前已安装应用的签名。APK 由非导出、只读、
仅允许特定更新文件名与缓存目录的 ContentProvider 供系统安装器读取，使用临时 URI
授权。首次安装来源授权只在点击安装后交给系统，回来再点继续安装。
遵循 [Android 安装来源检查](https://developer.android.com/reference/android/content/pm/PackageManager#canRequestPackageInstalls())
及 [ContentProvider URI 授权](https://developer.android.com/guide/topics/manifest/provider-element.html)；
未自动授予权限，也没有使用存储目录的广泛共享权限。

## 发布流程

`scripts/publish-gitcode-release.mjs` 独立于 RocoAssistant 运行，参考其本地脚本的
安全 curl 配置方式，Token 通过 stdin 传入，不放命令行或客户端。项目使用自己的
正式签名公钥指纹、包名、仓库和说明文件。只发布分发说明、APK、摘要及更新 JSON，
没有把当前源码工作树、服务器数据或提取资源推送到 GitCode。

发布先校验 APK 非开发、包名、原签名，再上传和核对公开下载；确认 latest 后，最后
使用文件 SHA 做条件更新，写入版本 JSON 并以无 Token 请求复核。相同版本不同
APK、版本回退、未验证附件都不能激活新配置；中途失败可用同一命令继续。
`--config-only` 支持调整相同已发布 APK 的强制更新、最低版本及暂停状态。
完整用法见 [发布操作说明](../release/README.md)。

首次真实发布在 APK 上传后遇到旧例子使用 Release id 的问题。已按当前官方
[PATCH /releases/:tag](https://docs.gitcode.com/docs/apis/patch-api-v-5-repos-owner-repo-releases-tag/)
修正并补入无 id 返回值的测试；第一次未激活 JSON，重试复用并核对已有附件成功。
JSON 文件接口依据 [GitCode 文件写入](https://docs.gitcode.com/docs/apis/post-api-v-5-repos-owner-repo-contents-path/)
和 [公开 raw 文件](https://docs.gitcode.com/docs/apis/get-api-v-5-repos-owner-repo-raw-path/)。

## 验证范围

- 发布脚本 8 项 Node 检查通过：正式包标识、清单、签名上传头隔离、版本冲突、空仓库
  初始化、部分上传续办、公开下载失败不激活、重试幂等及仅配置调整。
- Mac Unity 真正请求本机隔离 HTTP 服务，**34 项检查通过、0 运行时错误**，覆盖检查
  失败重试、当前/暂停版本、可选/强制策略、取消、截断、错误摘要、不安全重定向、
  HTML/非法来源响应、原子提交、安装授权/继续安装的模拟状态及匹配/登录提示避让。
- 两种横屏尺寸 1600×900、2400×1080 更新弹窗实渲；查看长内容滚动、进度、就绪、
  必须更新和失败重试状态。原 `HomeLayoutSmoke` 全部通过，关于页按钮已查看。
- 正式 APK 原签名、org.cellgarden.offline、code 28、ARM64/非开发、特殊安装权限、
  非导出只读 Provider 和两个 Java 类均已核对。开发测试类与安装模拟入口未打入包。
- 发布后，Mac 客户端从真实 GitCode 无 Token 读取 JSON，下载完整约 52.4 MiB APK 并
  校验成功。没有点击系统安装器，未在安卓真机验收安装来源授权或覆盖安装。

证据目录 `work/gitcode-update-20261017/` 包含脚本检查、构建日志、UI 截图、真实发布
日志、APK 信息及公开客户端结果；产物为
`unity_ball/Builds/Android/Ball-1.0.25-Android-arm64.apk`。
真实分发文件的摘要以 `delivery-manifest.json` 为准。

**1.0.24 及更早客户端需先手动安装本版**，不能凭云端 JSON 为旧包补出更新代码。
本轮未修改、重新部署游戏后端；此前版本仍为 `20261017T080337Z-00b567`。
