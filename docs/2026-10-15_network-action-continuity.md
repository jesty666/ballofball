# 联机操作连续性、默认服务器与登录恢复

本报告记录该轮动作/登录包的证据与哈希。后续孢子飞行修复、新包及逐孢子最终绘制点验证见 [孢子飞行专项](2026-10-15_network-feed-flight.md)；球体或镜头回归通过不能直接证明孢子飞行连续。

## 问题与定位

用户在稳定局域网也能复现：移动中改变方向、居中停止、吐球、分身，尤其质量不足时连续点分身，画面仍反复顿挫。前一轮 `network-jitter-smoothing` 的手机定量统计只覆盖稳态直行，主动排除了速度变化后的 0.6 秒，最终测试房间没有执行分身和吐球，因此未覆盖这些触发条件。

代码与真实 `MatchSimulation` 轨迹复现确认两处呈现错误：

1. 自有球绘制在较旧的缓冲位置上叠加“最新权威速度沿新输入方向”的位移，混用了不同时间域。
2. `SetCommand` 把 `Split/Feed/CenteredFeed` 排除出移动预测。即使服务器因质量不足没有执行分身，显示偏移仍撤回，下一次普通移动又恢复。停止和急转向也会叠加人为的额外速度变化。

`RoomActor` 对质量不足的分身没有额外移动或重基线；本轮没有证据支持通过修改权威 tick、分身物理或吞噬规则来处理这个稳定 LAN 触发点。

## 生产路径修改

- `NetworkPresentation` 自有球直接沿已验证的同一服务器历史轨迹取样，较远端播放时钟前移固定 40 ms，保留至少 40 ms 初始余量。`WorldRenderer` 默认 buffered 路径不再调用向量 `DisplayOffset`，按钮和转向不会临时增减第二条位置补偿。
- 保留 16 快照、80–160 ms 自适应缓冲、单调播放时间与最多 60 ms 外推。自有球在独立取样时钟上处理迟到恢复，防止只给远端纠偏而自有球回跳。
- 网络相机采用 120 ms 临界阻尼跟随，吸收分身出生/合并改变包围矩形中心的跳变。真实重生、重新定位和基线切换仍重新锚定；保证分身在视野内的缩放约束保留。
- 输入仍发送服务器，分身质量、冷却与片数由服务器判定。质量不足时继续点分身也会发出动作；客户端没有用可能过时的质量过滤合法动作。
- 旧 `DisplayOffset` 与 legacy 路径保留供开发回归比较，普通启动默认使用新 buffered 路径。

这是一轮呈现连续性修复，不是完整客户端物理回滚预测。动作结果仍等待权威状态；网络长时间中断超出外推窗口仍会停下。

## 默认入口与延迟

首页默认“自建服务器”，开始比赛/团战/自由玩法走网络匹配。未登录时打开认证并保留所选模式，认证后先恢复已有房间或排队，再发起所选匹配；“本地练习”需明确选择。练习模式仍为本地玩法。

对局独立显示“往返延迟”，每秒单探针测量、HUD 每 0.2 秒更新。现有 Heartbeat 请求经过房间正常会话校验后回显；测量从实际发送开始到后台收包时间，排除客户端发送锁等待与 UI Pump 等待，包含网络往返和服务器邮箱调度。不能把它等同于纯链路 RTT 或触摸到显示时延。UDP 传输 ACK SRTT 继续作为单独诊断值。

探针绑定 room/session/probe ID，忽略重复和错配；5 秒没有新样本即显示暂无响应，断开显示连接中断，新连接不继承旧样本。首页 HTTP `/health` 的耗时标为“服务器 HTTP”，与对局的测量口径分开。

## 自动登录

首次登录成功后，App 显式启用持久会话；普通测试 BusinessClient 默认纯内存，测试账号不覆盖用户会话。下次启动通过 refresh 接口验证后恢复用户名和登录状态。密码、access token 和账号对象不落盘，只保存 endpoint 绑定的 refresh 凭证与到期时间：

- macOS 使用 Keychain。
- Android 使用 Keystore 不可导出 AES-GCM 密钥，endpoint 为认证附加数据，密文保存在应用内部不备份目录。
- refresh 轮换后更新存储；撤销/到期/退出清除；临时连接失败保留以便重试；取消、Dispose 或退出后的旧请求不能写回会话。
- 安全存储删除失败时，用不含秘密的 endpoint 哈希标记阻止下次恢复，显式登录并保存成功后解除。Dispose 不会删除有效会话。

升级前没有保存的会话无法凭用户名恢复，需要登录一次；之后无需每次重输密码。自建服务器地址仍可在认证页配置。

## 确定性动作回归

`server/tests/ActionPresentationChecks.cs` 使用真实原生 `MatchSimulation`、序列化后的 `ReplicatedScene` 与生产同一个最终球位置函数。30/60/90 FPS 均包含操作后全部帧，没有剔除转向、停止或吐球窗口。旧算法作为测试内 reference 同轨迹比较。

60 FPS 结果（空间单位为世界坐标，加速度为世界坐标/秒²）：

| 场景 | 旧算法 | 新算法 |
| --- | ---: | ---: |
| 无效分身相对无动作的最大位置差 | 0.67258 | 0 |
| 居中停止窗口峰值加速度 | 172.13 | 30.76 |
| 90° 转向窗口峰值加速度 | 176.80 | 43.50 |
| 180° 转向窗口峰值加速度 | 131.81 | 61.52 |
| 持续吐球窗口峰值加速度 | 232.77 | 2.33 |
| 真实分身/自然合并相机最大单帧位移 | 3.08309 | 0.36850 |

新位置与同一权威历史取样的路径误差为 0；仍保留原生转向加速度。这个比较证明去掉了额外的人为呈现运动，不能换算为公网端到端操作时延。

专项命令：

```sh
~/.dotnet/dotnet run --project server/tests/Ball.DomainChecks.csproj -c Release -- --action-presentation
~/.dotnet/dotnet run --project server/tests/Ball.DomainChecks.csproj -c Release -- --presentation-jitter
~/.dotnet/dotnet run --project server/tests/Ball.DomainChecks.csproj -c Release -- --room-latency
```

以上专项及 prediction-continuity 已通过，完整 C# 套件也通过。Node 14 项已复测通过。旧 Node 吐球测试原来断言“当前实体表必须仍有吐球”，而球可能在下一 tick 被吞回；改为检查实际提交的出生 delta，没有更改权威行为或增加固定等待。

原始日志在本机 `work/action-presentation-20261015.log`、`work/action-presentation-jitter-20261015.log`、`work/action-room-latency-20261015.log`、`work/network-actions-server-verify-20261015.log`、`work/network-actions-node-final-20261015.log`。首轮全量日志末尾保留了旧测试失败，后者为修正后的 Node 全量结果，不应将首轮失败日志标成单次全过。

## 实际 Player 验证入口

`NetworkApplicationProfile` 的 `dual-actions` 在 30 秒测量中依次执行直行、分身、吐球降低质量、质量不足继续分身、居中停止、90°/180° 转向、持续吐球和继续移动。逐帧 CSV 保存最终绘制点、相机位置和缩放、输入、权威速度/质量、实体 ID/生命代次/呈现代次及 inactive 槽位，包含操作后的 0–600 ms 与慢帧。测量期间使用预分配缓冲，结束才写磁盘。

两台安卓用 `tools/verify-dual-android.py --scenario dual-actions`；Mac 支持 `-ballNetworkProfile CONFIG -ballNetworkProfileOutput FOLDER`。配置含短期票据，读取后删除，汇总不写令牌和密码。`ownMotion/peerMotion` 仍只表示旧的稳态指标，不可当作动作窗口结果。

### 本机实际执行结果

`tools/verify-action-player.py` 在新建、同队、无 AI 的两成员房间内连接 **一个**真实 Mac Player，另一个成员不连接；通过 Mac 的全局 IPv6 访问实际 HTTP、UDP 房间服务。两次完整操作场景均通过执行度与原始帧完整性校验，房间/票据/会话清理均成功：

| 场景 | 全部记录帧 | 测量 FPS | 低质量分身请求 | 输入确认 P95 | 场景提交间隔 P95 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 稳定连接 | 2,627 | 58.88 | 2 | 35.26 ms | 53.11 ms |
| 延迟波动 | 2,648 | 59.00 | 1 | 154.99 ms | 100.92 ms |

每次均完成 27 次分身请求与全部九阶段，服务端确实执行分身/吐球；记录中还包含片数上限的无效请求、出生与移除。延迟波动由唯一房间的 IPv6 UDP 代理注入：上行 5/20/5/35 ms、下行 5/70/10/45 ms 循环，每 8 秒末尾 350 ms 加入 100/140 ms 波峰。未主动丢包，无意外队列溢出或发送错误。

对应本机证据：`work/action-mac-clean-20261015/` 与 `work/action-mac-mild-20261015/` 内的 `summary.json`、`network-profile-report.json`、`network-profile-actions.csv` 和游戏截图。CSV 各有 84,064 / 84,736 行槽位记录，未丢任何记录帧。这些 Player 结果证明实际代码执行和完整取样；动作平滑改善的因果比较来自前文同轨迹的新旧 reference，不能仅凭此表的 FPS 或确认耗时判定。

Mac 的真实业务/画面 smoke 通过默认服务器认证入口、用户名与局内昵称隔离、对局延迟显示、好友/邀请/开房、动作确认、后台恢复/重连/观战、匹配和退出。日志 `work/network-actions-app-smoke-20261015.log`；对局截图见 `work/network-actions-ui-evidence-20261015/gameplay.png`，已目视确认独立绿色延迟标签。首页 1600×900 / 2400×1080 两比例回归通过，默认开始和团战走网络回调，显式选择本地练习后走本地，证据 `work/network-default-home-20261015/`。

实际 Mac Keychain + HTTP 免密码恢复、轮换、退出、取消、endpoint 隔离、服务器撤销与临时网络故障保留均通过；测试只用隔离命名空间，没有写用户凭据。结果在 `work/network-session-mac-20261015/result.json`。Android 13 真机同一套 HTTP/Keystore 验证也已通过，结果在 `work/network-session-android13-20261015/result.json`。

Mac / Android Debug / Android 三种构建成功，两个 APK 签名验证通过。包记录在 `work/network-actions-artifacts-20261015.json`：

- `CellGardenNetworkDebug.apk`：81,410,581 字节，SHA-256 `15268627c7e7c328b0ba043b9a17bf55ad720312dff2ca333e94d090c10e05c2`。
- `CellGardenNetwork.apk`：81,410,573 字节，SHA-256 `2c1d6eec6aac1f8e3a9617b1582730fff2157f7f07068b384c08fcc24134fb08`。

构建结束后 ADB 自动发现暂时失效；使用 macOS Bonjour 发现并解析 Android 13 当前无线调试端口，已恢复连接并通过 `install -r` 升级独立 `org.cellgarden.macdebug`，APK 哈希与构建产物一致。原 `org.cellgarden.offline` 保留未卸载。按用户选择，本轮只验收这台 Android 13 与 Mac，没有本轮新版双 Android 结果。

Android 13 两轮真实 Player 的执行度/逐帧完整性均通过：稳定连接 2,721 帧、60.46 FPS、28 次分身请求（低质量 2 次），输入确认 P95 50.31 ms；注入同样波动 2,721 帧、60.46 FPS、28 次请求（低质量 3 次），输入确认 P95 134.01 ms。两轮均有真实分身/吐球与完整九阶段，均无丢帧记录、输入拒绝、代理溢出或发送错误；此处“无丢帧记录”指采样缓冲完整，不代表没有渲染慢帧。证据在 `work/action-android13-clean-20261015/`、`work/action-android13-mild-20261015/`，每轮 CSV 87,072 行。真机截图已目视确认对局独立显示往返延迟。

测试结束已关闭全部测试标记并返回正常主页，目视确认默认自建服务器、首页 HTTP 延迟、原昵称与皮肤保留。当前没有旧的可恢复凭证，主页明确显示未登录，首次登录后才会保存有效会话。`work/network-actions-phone-final-20261015/report.json` 记录安装哈希、原包保留、普通前台进程和无测试 fixture 日志，`home.png` 是最终真机主页。

## 仍需区分的限制

- 同 Wi-Fi 使用 Mac 公网 IPv6 地址验证的是 IPv6 联机，不等于移动网络跨公网验证。
- 明显长延迟或丢包时，当前 6 个在途输入、32 个待发分身队列仍保留历史动作顺序；积压可能推迟新的停止/方向。将分身方向与持续移动拆成独立语义需要单独协议设计，不能静默丢掉合法分身。本轮的稳定 LAN 抖动在没有这个积压时也能复现，已由呈现修改解决。
- 帧率、确认数量、CSV 完整或服务器执行过动作均不能独自证明画面平滑；需结合确定性 reference 和真实渲染轨迹分析。
