# 球球实验场 · Unity 手机工程

当前流程：横屏主页默认开始服务器自由匹配；团战入口先组队、邀请好友并准备，再由队长开局。每局15分钟。

## 启动

用 Unity Hub 添加本目录，使用 `6000.3.26f1`（Unity 6.3 LTS）。打开 `Assets/Ball/Scenes/Bootstrap.unity` 后按 Play。入口由 `BallApplication` 自动创建。Mac 开发配置和一键构建见 [MAC_SETUP.md](../MAC_SETUP.md)；手机导出步骤见 [MOBILE_BUILD.md](MOBILE_BUILD.md)。

Mac 构建的 Android 输出路径为 `Builds/Android/CellGardenNetwork.apk`，手机调试使用独立共存的 `CellGardenNetworkDebug.apk`。最新主页与团战流程、安装包及验证见[主页匹配与团战组队](../docs/2026-10-15_home-team-matching.md)。用户选择稍后安装，新包不自动操作手机。早期全局 IPv6 和双机验证见 [Mac 联机审查](../docs/2026-10-14_network-mac-review.md)，不代表新版手机已复测。

恢复后端已升级到本机服务；Mac 七例真实 HTTP/UI 恢复与完整原生应用 `processed=78` 通过，详见 [恢复与隔离汇总](../docs/2026-10-15_network-recovery-fencing.md)。这些结果属于该报告对应的网络恢复构建，后续 UI 新包需要对应回归。

## 单机模式

自由模式最多60席，各自为战；团战最多8队、每队5席，结算按队伍总质量判定胜方。服务器未占真人的席位由AI控制，同队吞噬按最后一球保护规则处理，不是完全禁止。练习最多6席。离线暂停会停止本地模拟；联机服务器时钟继续推进，打开设置和切后台不暂停其他玩家。

触控：左摇杆移动，右侧点击分裂、长按吐球。桌面辅助：WASD/方向键或按住空白区域移动，Space 分裂，E 吐球，Esc 暂停。

已实现移动、吞噬、16 分身上限、合球冷却、吐球、绿刺触发分裂、衰减、AI、重生、排名和质量结算。绿刺和吐球目前为单机设计版本，尚未迁移 Godot 中完整的原生行为与 Q20 定点规则；不要把本版本当作原版精确复刻。

## 验证

编辑器菜单 `Ball/Verify Domain` 执行每模式两份相同种子 22,500 步回放，核对 15 分钟结算、确定性、位置边界、质量有效性、暂停和结束后冻结。`Ball/Prepare Project` 创建入口场景和构建设置。

Desktop Development Player 传入 `-ballSmoke`，执行真实渲染与页面生命周期检查，截图保存到播放器旁的 `Smoke` 目录（当前 Mac 包位于 `.app/Smoke`）。日志中的 `BALL_SMOKE PASSED` 才表示这项运行验证通过。桌面模拟性能不能替代手机真机帧率验证。

## 素材

美术资源已经导入 Unity 的 `Assets/Ball/Runtime/Resources/Art`。映射见 `Assets/Ball/Runtime/Resources/Art/ASSET_MAP.md`。中文字体优先使用从官方资源包提取的 `yuehei.otf`，缺失时回退到 Noto Sans SC；备用字体的许可证位于 `Assets/Ball/Runtime/Resources/Fonts/OFL.txt`。
