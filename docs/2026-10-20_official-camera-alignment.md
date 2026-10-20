# 普通 2D 对局视野对齐

根据本次核对的小游戏 `GameCoreCenter.GetPlayerView`、`CameraFollow.Update2D / GetOrthAndtarget` 和 `DrawCircle.ViewRadius`，修复当前 Unity 项目的四处差异。范围是项目已有的普通静态皮肤、自由/团队/练习镜头；不据此宣称还原了官方特殊房间或动态 ZoomScale 皮肤。

- 镜头位置直接使用己方分身视野包围框的中点。球的位置仍来自当前网络呈现样本；移除了其后的独立 `SmoothCamera` 阻尼及已无调用者的工具方法。
- 缩放保留普通官方非线性目标、100 上限、差值 0.01 门槛和逐帧 `Clamp01(delta * 5)` Lerp。移除了平滑后立即包住分身的额外修正，包含修正也不再绕过 100 上限。因此突然散开的分身在镜头追上前可能短暂超出画面，这是按已读官方普通镜头路径处理的结果。
- 普通 `ViewRadius` 使用目标 `Radius`，由 `Score2Radius` 计算；球体显示用的合并/体积动画继续独立执行。仅当官方皮肤配置开启 ZoomScale 时才会改取实际变换缩放；目前本项目静态图片皮肤没有该配置。
- 增加服务端权威 `RoomSpec.ViewCoe`，随基线和每个增量绝对下发。0/缺省表示 1 倍，否则按百分之一换算，在非线性缩放前乘入范围。缺省值没有伪造为已捕获的官方线上参数；本次确认的是代码映射，未抓到官方当前房间的实际非默认系数。

`SceneBaseline.view_coe` 使用字段 23，`SceneDelta.view_coe` 使用字段 10。显示系数不进入原有物理状态摘要，不改变 Domain 物理、历史回放或 AOI 矩形。每个增量携带绝对值，跳过中间最新状态不会依赖历史系数。客户端在完整场景校验成功后才发布系数，坏包、旧状态不能提前改变镜头；旧服务端省略字段时默认 1 倍，旧客户端忽略新增字段。房间配置的新字段缺省时不写入 JSON，旧存档仍可读取。

原有本地可选复活缩放保留，动画目标会随当前分身范围更新；其内的强制包围修正也已移除。网络订阅继续上报实际最终镜头范围，服务端保留预取边界和己方球强制订阅，避免把相机平滑与网络裁剪混在一起。

验证通过：

- `bash server/sync-unity-protocol.sh`：生成并同步 Unity 协议 DLL。
- `dotnet run --project server/tests/Ball.DomainChecks.csproj -c Release -- --view-coefficient work/official-camera-20261020`：真实服务端基线/紧凑增量序列化、系数变更/恢复、坏状态原子拒绝、旧状态保持、基线替换及配置序列化。
- `bash tools/build-unity.sh camera-verify`：Unity 6000.3.26f1 编译、原有 30/60/90/120/144 Hz 相机回归，以及读取上述服务端包后的实际 `ReplicatedScene → NetworkPresentation → WorldRenderer` 检查。确认镜头直接对齐呈现球中心、不同显示半径历史产生相同取景、系数作用于非线性公式之前、突发分身不触发包围吸附、100 上限生效。
- `--camera-view-aoi`：宽屏/纵向分身、边缘对象、服务端预取和客户端状态校验通过。
- `--action-presentation`：30/60/90 Hz 动作呈现、真实分身/合并生命周期和恢复通过；原来直接测试独立相机阻尼工具的断言已移除，镜头改由 Unity 实际渲染路径验证。

Unity 日志：`unity_ball/Logs/mac-camera-verify-build.log`。以上是编辑器 Mono 和本机 .NET 验证，本次没有构建/安装 Android 包。服务端尚未发布：`root@ball.714217.xyz` 的现有 SSH 登录返回 `Permission denied (publickey,password)`；没有可用的已认证连接。新客户端可继续使用旧服务端，系数按缺省 1 倍运行。

## 吐球/吃回孢子的微抖调整

后续用户反馈促成了一项明确的本地呈现调整：同一生命、分身拓扑不变时，
小幅目标显示半径变化使用独立的0.10秒指数响应，避免积分上下跳使包围框
中点每次偏移。该滤波不使用球体的长时间显示动画，也不滤波球位置。
分身数量、观察者、生命变化以及较大半径变化立即重置。此处是为减少
微抖增加的本项目处理，不能再把小幅积分变化期间的取景称为逐帧完全
等同原始普通2D相机。详见2026-10-20_feed-camera-micro-jitter.md。
