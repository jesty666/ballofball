# 局内输入确认分段计时与 UDP 对照

> 日期：2026-10-13
> 范围：自建 C# 房间、Unity 客户端、用户提供的官方 SO 离线逆向证据

## 结论

本轮把移动、分身、吐球输入的确认延迟拆成客户端发送等待、UDP/服务端发送与传输恢复、房间 mailbox 等待、权威模拟和客户端接收队列。50 客户端强丢包测试显示，权威模拟本身不是主要瓶颈；最慢 5% 的长尾主要来自可靠 UDP 的传输恢复和服务端发送路径。新计时字段不改变协议语义，旧客户端读取时保持默认零值。

GAP1 缺失序号扩展继续默认关闭。强丢包对照中它把输入确认 P95 均值从约 443ms 降到约 426ms，把分身确认 P95 均值从约 339ms 降到约 328ms，但重传量从 48,590 增至 54,657。该收益尚未由两部手机或公网 NAT 证明，因此不默认启用。

## 改动

- `server/protocol/room.proto`：`InputResult` 增加 `mailbox_micros` 和 `simulation_micros`。
- `server/room/RoomActor.cs`：输入进入 mailbox 时记录主机单调时钟；权威 `simulation.Step` 单独计时；结果返回时携带阶段数据。
- `server/room/InputTickScheduler.cs`：增加饱和的主机单调时间差转换，保留输入合并后的原始 mailbox 时间。
- `unity_ball/Assets/Ball/Network/RoomConnection.cs`：记录发送队列、主机结果到达后的客户端接收队列、mailbox、权威队列和模拟时间；发送记录使用对象而非额外字节复制。
- `server/load/Program.cs`：输出每客户端 P95、最慢 5% 样本的分段均值，以及分身结果 P95。
- `unity_ball/Assets/Ball/Runtime/Application/NetworkApplicationProfile.cs`：Android profile 记录输入结果及各阶段分布。
- `server/room/UdpRoomHost.cs`：每个 UDP peer 使用单消费者、有界出站队列，可靠包按入队顺序实际发送；队列超过 4MB 时关闭该连接，避免并发 `SendAsync` 造成序号发送顺序和排队不可观测。

## 证据

### E-timing-checks

`server/tests/Ball.DomainChecks.csproj -- --input-timing` 通过。专项夹具人为占用客户端发送锁并暂停 UI Pump，分别观测到发送等待约 78ms、接收队列等待约 110ms；同时验证旧 protobuf 结果字段默认为零、阶段时间不重叠、分身和吐球仍按原顺序处理。

在新增 UDP 单消费者队列后，`server/tests/Ball.DomainChecks.csproj` 完整回归仍通过；日志：`work/udp_serial_send_full_checks_20261013.log`。UDP 可靠、分片、GAP1、重连、端点隔离、观战和客户端状态回归均通过。

### E-full-checks

完整 `server/tests/Ball.DomainChecks.csproj` 通过，包括 UDP 重传、GAP1 边界、分片、优先级发送、输入顺序、重连、观战和客户端状态哈希。日志：`work/input_timing_checks_20261013.log`。

### E-load-off

文件：`work/input_timing_harsh_off_20261013.json`。Windows loopback、50 客户端、30 秒、强丢包、真实 UDP 房间。结果：tick 约 24.99Hz，处理输入 14,990，输入确认 P95 均值 442.68ms，重传 48,590。各客户端 P95 均值：mailbox 46.10ms、权威队列 2.79ms、模拟 1.87ms、发送队列 1.71ms、接收队列 22.39ms、传输与服务端发送剩余 368.05ms。

### E-load-gap

文件：`work/input_timing_harsh_on_20261013.json`。同一夹具开启协商 GAP1。结果：tick 约 24.98Hz，处理输入 15,438，输入确认 P95 均值 425.93ms，分身确认 P95 均值 327.68ms，重传 54,657。各客户端 P95 均值：mailbox 45.85ms、权威队列 2.65ms、模拟 1.62ms、发送队列 2.11ms、接收队列 23.02ms、传输与服务端发送剩余 339.48ms。

两组结果都来自确定性本机丢包夹具，不能当作公网或手机实测。最慢 5% 样本的均值也支持同一结论：关闭 GAP1 时总延迟约 470.24ms，其中传输与服务端发送约 418.30ms；开启后总延迟约 447.50ms，其中该部分约 395.20ms。

### E-serial-send

在 UDP peer 出站队列改为单消费者后重新构建并运行同样的 50 客户端、30 秒强丢包夹具：`work/udp_serial_send_postqueue_20261013.json`，回归通过，tick 24.99Hz，处理输入 14,927，重传 49,264。输入确认 P95 均值为 447.32ms，传输与服务端发送剩余为 363.73ms，分身确认 P95 均值为 345.54ms。该单次夹具与此前 442.68ms/368.05ms 处于同一波动范围，不能宣称它降低了公网延迟；它的直接收益是可靠序号实际发送顺序可控、出站队列有界且不再为每个包并发启动 socket 发送任务。

### E-android-build

Unity 编辑器回归通过：`BALL_GAMEPLAY_REGRESSION PASSED`、`BALL_VERIFY PASSED`。Android ARM64 IL2CPP 构建通过：`work/input_timing_android_20261013.log` 中的 `BALL_NETWORK_ANDROID_BUILD PASSED bytes=378502127`。当前包 SHA-256：`6F5969924909A208AFEE9E9F010B9FD79BEC50DA1D4A0FD2D9CE8B377662FF36`。该构建已生成但本轮没有把它当作两手机网络验收证据。

## 官方依据边界

官方 `libqcore.so/libscene.so` 的 ACK、缺失序号、RTO、平滑 RTT 和重传行为来自保存的 ARM64 离线回放；没有官方服务器源代码或官方实时流量。自建服务继续使用可协商的自有协议，报告中的 GAP1 不是官方线上 wire 格式。官方离线证据用于指导可靠通道的行为边界，不能声称已经恢复官方服务器实现。

## Evidence → Finding → Path

| ID | Evidence | Finding |
|---|---|---|
| F-timing | E-timing-checks、E-full-checks | 阶段计时和兼容字段通过回归，动作顺序、分身和吐球确认没有被改变。 |
| F-tail | E-load-off、E-load-gap | 强丢包长尾主要在传输恢复/服务端发送；房间模拟约 2ms 量级，不能通过继续压缩模拟代码解决。 |
| F-gap | E-load-off、E-load-gap、既有官方回放 | GAP1 有可测收益但增加重传预算，继续默认关闭，待手机 LAN/公网对照。 |
| F-build | E-android-build | Android 产物包含本轮客户端统计与协议字段，构建及编辑器回归通过。 |
| F-serial-send | E-full-checks、E-serial-send | UDP peer 出站发送现在串行且有界；单次强丢包对照未证明 P95 降低，继续保留分段数据做下一轮传输恢复优化。 |

`P-input`: 客户端提交 → 出站队列 → UDP 可靠通道/重传 → 房间 mailbox → 40ms 权威 tick → 模拟 → InputResult → 客户端接收队列 → 分身/吐球确认回调。

## 下一步

下一轮应继续对可靠通道的缺口等待做端到端记录，特别是序号缺口出现时的首次发送、ACK 到达、GAP1 报告、RTO 和最终 `InputResult` 发送时间。随后用手机 LAN UDP profile 复测，并单独覆盖多分身持续吐球；在这些数据完成前，不调整 RTO 常数或默认打开 GAP1。
