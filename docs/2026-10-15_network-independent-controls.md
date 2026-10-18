# 持续控制与分身事件分离

日期：2026-10-15。独立控制与可靠分身已部署到 Mac 本机 IPv6 服务；完整 C#/Node 回归、50 客户端 UDP 丢包短测、Mac 完整应用和三例原始画面记录通过。Android ARM64 两包已构建并通过 APK v2 签名验证，版本和哈希见 `work/independent-control-build-manifest-20261015.json`。用户选择稍后安装，因此新协议手机体验尚未验证。

## 问题与改动

此前移动、吐球按住状态和分身点击共用输入帧与六条执行确认窗口。分身 FIFO 积压时，新方向、停止及吐球松手必须等待；历史分身帧还会重新写入旧移动/吐球状态。服务端旧版反例中，三次分身使停止晚了三个 tick，即 120 ms。这是输入调度反例，不是画面卡顿或公网延迟的测量。

新客户端请求 `RoomHello.independent_controls`，以 `SceneBaseline.independent_controls` 回显决定是否启用。未协商时保留原 `InputFrame` 路径，不假定旧服务端认识新字段。

| 消息 | 责任 | 顺序与积压 |
| --- | --- | --- |
| `ControlFrame` | 完整方向、停止、持续吐球及吐球模式状态；只发送绝对 `Stop` / `SetDirection`，客户端先解析 `KeepDirection` | 独立控制序号；客户端一个最新发送槽、服务端每个已准入连接一个最新槽。可合并过时状态，不等分身确认 |
| `ControlResult` | 控制的处理/拒绝结果，成功时含应用 tick 与阶段耗时 | 可累计跳过被合并或丢失的控制样本；不确认分身，不解除动作窗口 |
| `SplitFrame` | 一次分身点击及点击时捕获的方向 | 可靠 FIFO，每 tick 最多尝试一个；过期事件可以批量终结。动作结果严格按序。客户端六条在途加 32 条待发，服务端最多 32 条待处理 |
| `InputResult` | 新模式下只裁决可靠分身事件；旧模式仍裁决合成输入 | `processed` 表示已裁决尝试，不保证质量/球数条件允许实际生出子球 |

UDP 上行控制使用独立、不分片的 latest 通道，控制 payload 上限 512 字节，不进入可靠重传窗口。丢失后由更新的完整状态替代；缺少确认时，主线程最多在一秒内每 80 ms 重发同一控制序号。重发不创建新意图，也不延长服务端控制有效期。WS 共享有序 TCP，只能消除应用队列相互阻挡，不能绕过 TCP 的丢包等待。

服务端每 tick 在有界动作邮箱前后读取控制槽，动作只携带历史分身方向，不覆盖最新移动/吐球状态。Domain 按点击方向和当前球组边界计算历史目标，再为各母球计算原生发射轴；没有将所有子球强行设为同一轴。旧调用路径的 80 tick 模拟及 canonical 指纹保持一致：`ff8a119a074007daf1e06ac9fbf2f1e77ef329125e44d2ade2e1dfb1995f532c`。

## 生命周期约束

- 客户端实际写出首次场景 `Committed` 后才发送控制和分身；基线回调内的输入先留在本地。UDP 仍可能重排，服务端在首次确认前只保留一份最新控制，不执行，收到确认后再检查原始入口年龄。
- 未首次确认的分身得到终态 `resync_rejected`，不等待确认后补执行。已建立会话的替换基线不取消控制资格，重同步期间仍能停止和松开吐球。
- 只有更高控制序号延长持续操作的三秒有效期。心跳、动作或同序号重传都不能延长；过期清空移动/吐球。分身单独按原始入口三秒过期，包含邮箱等待，不因持续控制暂时丢失而吞掉仍有效的动作。
- 新 session 清空旧动作；旧身份/订阅、非法控制模式和乱序动作按既有身份与去重规则处理。未知连接不能创建控制槽，移除连接也不会被迟到包复活。
- 控制确认耗时和分身确认耗时分别采样。局内显示仍用独立往返探针的 RTT，不把动作确认当作网络延迟。

## 当前证据

| 证据 | 结果与范围 |
| --- | --- |
| `work/input-control-backlog-before-20261015.log` | 旧版三次分身使停止延后 120 ms 的失败反例 |
| `work/initial-control-order-before-20261015.log` | 提前到达的控制被首次基线门错误消费的失败反例 |
| `work/initial-control-order-final-20261015.log` | 最新控制同 tick 应用；历史方向和一次执行；2000 样本合并；首次确认、重同步、有效期、服务端队列 32/33 边界、真实 UDP 非法包及兼容专项 |
| `work/separated-client-control-20261015.log` | 实际共享客户端 + UDP 丢包代理：首确认包丢失仍恢复；六条在途加 14 条待发动作期间，停止第 5 tick 应用，首分身第 17 tick 才恢复，20 动作按序确认且不重复。此夹具没有声称压满客户端 32 条待发上限 |
| `work/independent-control-full-checks-20261015.log` | 完整 C# 测试退出 0；包含新专项、旧输入兼容、重同步、重连、IPv6、复制及玩法回归，legacy 指纹一致 |
| `work/independent-control-business-tests-20261015.log` | Node 50/50；包含实际房间宿主和客户端集成 |
| `work/independent-control-ws-weak-20261015.json` | 六个真实 WS 客户端、30 秒、24.99 Hz；3892 控制、34 动作，拒绝 0；受损客户端六在途加四待发，14 分身全部确认，停止/松手和替换基线恢复通过。回环夹具有意注入 TCP 停顿，不是公网测量 |
| `work/independent-control-ws-legacy-20261015.json` | 同版本显式关闭协商的六客户端 WS 比较，30 秒通过，控制计数为 0、合成输入 3861、拒绝 0；这是旧路径兼容验证，不将它与新模式动作数量直接比较 |
| `work/independent-control-udp-harsh-20261015.json` | 50 个真实共享 UDP 客户端，50.01 秒、24.975 Hz；双向延迟、乱序、成串丢包和重复下，400 分身全部唯一确认、45477 控制确认、两类拒绝均为 0，重连和重同步通过。峰值每视图 95 球/139 孢子、单玩家 16 球，不将此称为同时可见 800 球或长跑验收；确认计时样本 45477、缺失 0 |
| `work/independent-control-mac-application-smoke-20261015.log` | 新 Mac 原生完整流程通过，持续控制 54、本次具体分身结果 1、拒绝 0、`input_scope=split_only`；真实 RTT 标签、后台恢复、观战和退出通过，12 张截图归档在 `work/independent-control-mac-application-20261015/` |
| `work/independent-control-mac-actions-mild-20261015/summary.json` | 单个真实 Mac 客户端、2 真人同队成员/另一成员离线、无 AI、Mac 全局 IPv6 经轻微波动代理；转向/停止/吐球/无效分身全部操作原始 2650 帧通过。17 个球生命首次出现段出生停锚 0；4519 对孢子运动帧冻结 0；848 控制计时样本、缺失 0 |
| `work/independent-control-mac-split-mild-20261015/summary.json` | 相同路径的分身专项：4 个请求、15 个新球出现段、2657 原始帧、出生高速停锚 0；912 控制计时样本、缺失 0。不由客户端请求标记推断每个球的输入到出生延迟 |
| `work/independent-control-mac-feed-mild-20261015/summary.json` | 相同路径的孢子专项：2649 原始帧、39673 对可见运动帧、冻结 0；931 控制计时样本、缺失 0。没有因历史呈现生命落后最新权威而误判幽灵 |
| `work/independent-control-deployment-20261015.json` | 升级前 0 房间、正常停止后数据备份、保留数据库/密钥、以相同 IPv6 重启；健康检查通过。最终 manifest 再确认服务就绪且本轮测试房间已清理为 0 |

## 构建与使用

新调试包是 `unity_ball/Builds/Android/CellGardenNetworkDebug-20261015-controls.apk`，81,506,481 字节，SHA-256 为 `3e96b52c47679277aad6ca80c422685512b3b9c431c43ca0fbbefe4dc493b9a9`。包 ID 为 `org.cellgarden.macdebug`，ARM64，使用 Mac 原有调试签名，不必卸载旧 Windows 签名的原应用。普通包也已生成并记录在 manifest。两个版本化文件保留固定名称，通用 `CellGardenNetworkDebug.apk` / `CellGardenNetwork.apk` 指向当前新构建。

之前交付的 UI 包已保留在 `unity_ball/Builds/Android/UI-20261015/`，其旧 manifest 记录的是当时通用路径与当时哈希；不能用它证明新通道。新 manifest 记录新服务、Mac 四个程序集、APK 哈希、10 个源文件与构建副本一致，以及安装未执行的范围。

运行 `server/verify.sh` 可重新构建并执行完整 C#/Node 测试；独立输入专项可运行 `dotnet server/tests/bin/Release/net10.0/Ball.DomainChecks.dll --input-control-backlog` 或 `--separated-client-control`。Mac 原始轨迹入口为 `python3 tools/verify-action-player.py --platform mac --scenario dual-actions --trace-feeds --udp-jitter mild --output <新目录>`，另有 `split-flight` / `feed-flight`。验证工具默认要求确实协商新通道；历史比较必须显式使用 `--allow-legacy-input`，不能以自动回退冒充新协议通过。控制确认时间属于执行延迟，不能替代局内往返 RTT；缺失计时输出为不可用，不填 0 ms。

## 继续验收

手机安装按用户选择稍后进行，新协议双机与真实触屏手感仍需现场验收。Mac 本机使用全局 IPv6 不证明跨运营商/蜂窝路径；生产传输加密、目标宿主运行时、明确高实体规模的长时间容量及本地发射预测/时域对齐仍是独立要求，不能由本轮短测替代。当前完整联机目标继续进行。
