# 球球实验场 · Unity 手机单机工程

目标：横屏手机上的启动页 → 主页 → 模式选择 → 15 分钟对局 → 结算 → 主页。

## 启动

用 Unity Hub 添加本目录，使用已安装的 `2022.3.62f3c1`。打开 `Assets/Ball/Scenes/Bootstrap.unity` 后按 Play。入口由 `BallApplication` 自动创建。Windows 开发包位于 `Builds/Windows/CellGarden.exe`，用于辅助验证；手机导出步骤见 [MOBILE_BUILD.md](MOBILE_BUILD.md)。

Android 调试包已生成：`Builds/Android/CellGarden.apk`，约 19.6 MiB，ARM64，最低 Android 7.0。构建和签名验证通过，真机运行待验证。

## 单机模式

自由模式：1 名本地玩家与 39 名 AI，各自为战。团战：40 名玩家分为 3 队，同队不吞噬，结算按队伍总质量判定胜方。练习：1 名本地玩家与 5 名 AI。三种模式均为 900 秒有效模拟时间；暂停和后台不计时。

触控：左摇杆移动，右侧点击分裂、长按吐球。桌面辅助：WASD/方向键或按住空白区域移动，Space 分裂，E 吐球，Esc 暂停。

已实现移动、吞噬、16 分身上限、合球冷却、吐球、绿刺触发分裂、衰减、AI、重生、排名和质量结算。绿刺和吐球目前为单机设计版本，尚未迁移 Godot 中完整的原生行为与 Q20 定点规则；不要把本版本当作原版精确复刻。

## 验证

编辑器菜单 `Ball/Verify Domain` 执行每模式两份相同种子 22,500 步回放，核对 15 分钟结算、确定性、位置边界、质量有效性、暂停和结束后冻结。`Ball/Prepare Project` 创建入口场景和构建设置。

Windows Development Player 传入 `-ballSmoke`，执行真实渲染与页面生命周期检查，截图保存在 `Builds/Windows/Smoke`。日志中的 `BALL_SMOKE PASSED` 才表示这项运行验证通过。桌面模拟性能不能替代手机真机帧率验证。

## 素材

美术资源已经导入 Unity 的 `Assets/Ball/Runtime/Resources/Art`。映射见 `Assets/Ball/Runtime/Resources/Art/ASSET_MAP.md`。中文字体优先使用从官方资源包提取的 `yuehei.otf`，缺失时回退到 Noto Sans SC；备用字体的许可证位于 `Assets/Ball/Runtime/Resources/Fonts/OFL.txt`。
