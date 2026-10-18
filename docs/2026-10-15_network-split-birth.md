# 新分身出生后的轻微停顿

状态：显示层修复、C# 全套、新 Mac/Android 构建、Mac 与 Android 13 稳定/波动四轮分身专项均通过；手机已升级，吐球弱网回归通过。前一轮孢子修复已得到用户“吐球正常了”的实测反馈，本轮继续处理“刚分出来的小球顿一下”。

## 原因与修复

旧 Renderer 一收到最新权威 Active 就显示新分身，`OwnedBodyPosition.Sample` 在自有播放时间早于新生命 BornAt 时只能返回固定 Anchor。稳定网络下自有时间线比最新状态落后约 40 ms，因此新球已经显示却先停两三帧；更大的缓冲会加长这个窗口。母球的最新质量和新球的出生也没有处在同一播放时刻。

已有动作回归主要测母球轨迹和镜头，新分身检查还要求首次位置等于最新权威位置，没有检查它在首次显示后是否连续运动。此前通过不能证明这次症状已覆盖。

新增 `TryBodySample` 返回播放时刻的完整 Body 生命、位置、质量、owner、spawn 与 epoch。母球质量变化、新球出生和运动沿同一历史时间线；自有仍使用既有 +40 ms 提前量，其他球仍用世界播放时钟。`WorldRenderer` 的球体、皮肤、文字、层序及镜头范围都读取同一份历史样本，不提前把尚未显示的分身计入镜头。

死亡与槽位复用同样走历史生命边界，不能靠隐藏短寿命分身获得零停顿。世界/自有纠偏按正在播放的 epoch 保存，不会因当前 canonical 已复用槽位而借用另一生命的偏移。真实重生和基线/观战切换清除旧历史，镜头按显示的 spawn 身份重新锚定。

本轮没有改服务器分身规则、质量门槛、冲量或冷却，没有改已验收的孢子采样规则。仍受 80–160 ms 世界缓冲、+40 ms 自有时间提前量、60 ms 外推和 16 快照历史上限约束，没有新增本地分身预测。

## 先失败再修复的证据

`SplitPresentationReproChecks` 采用真实原生 `MatchSimulation`、序列化及生产历史采样：

| 60 FPS 场景 | 旧版首次显示→首次移动 | 旧版显示后高速停锚区间 | 新版首次显示→首次移动 | 新版高速停锚区间 |
| --- | ---: | ---: | ---: | ---: |
| 稳定到包 | 50.0 ms | 2 | 16.7 ms | 0 |
| 60/20 ms 交替 | 50.0 ms | 2 | 16.7 ms | 0 |
| 短突发 | 66.7 ms | 3 | 16.7 ms | 0 |

旧 child 初始权威速度约 46.81，不是真实静止。30/60/90 FPS 均复现并修复。新版不在验证出生时间之前显示，parent 质量也不再提前变化。第一次显示时刻相对权威状态的等待仍存在；表格衡量出现后是否停锚，不是触摸到动作结果的总延迟。

`SplitPresentationChecks` 还验证：单 tick 存活的真实敌方吞噬 child（2.20→2.24 s）仍可显示两个历史渲染帧；同槽新生命保留各自质量与 spawn；同一时刻世界仍显示旧生命、自有已进入新生命时不串纠偏；基线/观战切换、环形覆盖、热路径零分配及 canonical 不变。

日志：`work/split-presentation-before-20261015.log`、`work/split-presentation-checks-20261015.log`。

生产 Body 采样源码冻结后 root 重新运行 C# 全套，退出码 0，包含新的 split 生命周期、Feed、动作连续性、预测、传输与房间回归，日志 `work/split-domain-full-20261015.log`。Unity Mac 构建验证通过，实际 Renderer 使用新采样 API，位置 getter 的旧 reference 不能代替新路径验收。

## 实际 Player 验证口径

旧 Mac 实际 Player 的 `dual-actions` 原始记录在 `work/split-mac-before-20261015/`。出生段可见小球停锚约 15–34 ms，首次显示→首次观察到移动约 31–53 ms，出生段没有超过 100 ms 的长帧，且镜头仍在移动。这是补充定位证据，不能与新场景直接作受控百分比对比。

该旧轮次因为通用夹具没有观察到“所有分身体积均不足”而整体验收失败，保留原 FAIL，不把逐帧证据改称整轮通过。旧 CSV 的显示生命由当时实现推定；新 CSV 单独记录 authority 与最终 render life/epoch/mass/radius、播放时间及 verified epoch birth 时间，避免错拼生命周期。

第一轮新 `split-flight`（`work/split-mac-clean-20261015/`）虽然显示停锚为零，但发现自动输入仍混入 `GameInput.Poll/Consume` 的物理键盘 Space/E，提交了预定四次以外的分身及吐球。严格脚本判 FAIL，保留污染证据。开发 profile 随后改用独立 scripted command 与一次性 split 通道，普通游戏输入不变；Unity 构建中的 `BALL_PROFILE_INPUT` 验证普通 UI 状态无法覆盖测试命令、分身只消费一次及 Clear 清除动作。最终验收必须使用此后的独立新目录。

新的 `split-flight` 专项为单个真实客户端、双成员同队、无 AI、初始质量 800，预热后沿同方向运动，间隔 3 s 发出四次分身请求，不吐球。保留所有 LateUpdate、所有选中成员的 16 个槽位及出生后帧，不排除 0.6 s 动作窗口。脚本检查实际出生、完整原始帧、没有提前绘制及出现后的停锚。

`rendered` 表示经过视野裁剪后提交了球体/皮肤几何，不保证最终 GPU 栅格化或没有被其他球遮挡。`render_born_at` 是该呈现 epoch 首次 verified 状态的时间，不是真实物理出生或输入确认时间。强断包、长期负载和跨公网仍需独立验收。

## 最终 Player 结果

| Player / 链路 | 全量帧 / 行 | 测量阶段新小球 | 出现后初始高速停锚区间 | 首次显示→首次观察移动 p50 / p95 | 首次观察权威→首次显示 p50 / p95 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Mac / 稳定 | 2644 / 84608 | 15 | 0 | 15.55 / 15.82 ms | 56.46 / 56.46 ms |
| Mac / 轻微波动 | 2639 / 84448 | 15 | 0 | 15.20 / 16.08 ms | 51.02 / 84.14 ms |
| Android 13 / 稳定 | 2723 / 87136 | 15 | 0 | 16.27 / 16.27 ms | 48.94 / 49.74 ms |
| Android 13 / 轻微波动 | 2723 / 87136 | 15 | 0 | 19.03 / 19.03 ms | 80.22 / 82.74 ms |

以上最终目录为 `work/split-mac-clean-final-20261015/`、`work/split-mac-mild-final-20261015/`、`work/split-android-clean-final-20261015/`、`work/split-android-mild-final-20261015/`，严格场景四轮均 PASS：每轮四次请求、服务器四次分身、15 次实际 child 出生、没有 Feed 或额外请求、完整逐帧采集及本轮房间/会话清理通过。60 个测量阶段 child 均在首次绘制后的下一采集帧移动，没有首次移动前的可见间断。采用单客户端全局 IPv6 与同孢子专项的轻微 UDP 波动代理，不证明双设备或跨公网。

所有出生轨迹保留，身份按实际 render life/epoch 分段。`measuredBirthSummary` 仅附加汇总首次绘制在测量阶段的新生命，预热初始 baseline 和完整 segments/raw 仍保留。这一选择自身不证明输入与出生因果，结合本夹具四次请求及服务器/场景出生计数确认。

四轮出生轨迹没有超过 100 ms 的采集间隔；Mac 完整原始记录各保留一个首次预热长帧（稳定轮 frame 1 为约 232 ms），两轮 Android 完整记录没有此类长间隔，不能声称所有运行都没有慢帧。停锚指标不是动作延迟；首次可见现在服从历史时间线，未消除服务器确认与播放缓冲。同 tick 内没有占据任一完整历史快照的零时长中间生命不保证显示。

新版 Mac 完整应用 UI 流程另行通过，日志 `work/split-mac-application-smoke-20261015.log`，包括默认服务器、用户名、局内延迟、后台恢复、观战恢复及退出登录。该流程没有启用独占 profile 输入，仍验证普通游戏操作路径。

最后用同一新版 Android 包再次跑孢子轻微波动场景：2722 帧、121421 行、227 个可见生命、40645 个有效运动区间，运动中可见停顿 0、可见间断 0、长帧区间 0，场景验收及清理通过，目录 `work/split-feed-android-mild-regression-20261015/`。这项实际回归确认修改 Body/相机接入后，已验收的孢子路径仍连续。

## 本轮构建

Mac、独立 Android Debug 和普通 Android 均构建成功；两种 APK 的 v2 签名验证通过。当前文件与吐球专项当轮不同：

| APK | 字节数 | SHA-256 |
| --- | ---: | --- |
| `unity_ball/Builds/Android/CellGardenNetworkDebug.apk` | 81422525 | `0126e5e1ee3d976664eaa0a97b287c76a704feff76b649274463f05b1defa858` |
| `unity_ball/Builds/Android/CellGardenNetwork.apk` | 81422513 | `0142ec0f3408ffb39aec500074a33533c3e1cb72e319a8fb26c6f3041f1dbb88` |

构建输入副本与最终源码 SHA-256 一致，APK、Mac 可执行文件和实际 `Ball.*.dll` 均记录在 `work/split-build-manifest-20261015.json`。Android 13 / 22081212C 通过 `install -r` 升级独立 `org.cellgarden.macdebug`，保留原应用与用户数据。

自动测试结束后已恢复普通启动，所有测试 intent 开关关闭；主页截图 `work/split-phone-final-20261015/home.png`。这些 Player 测试沿用当前运行服务；另行通过 Node 47 项回归的大厅恢复源码仍未部署，其跨进程 fence 和客户端协调要求见 [大厅恢复报告](2026-10-15_lobby-recovery-durability.md)。
