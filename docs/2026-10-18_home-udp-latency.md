# 主页服务器延迟改为 UDP 往返

主页原先以 UnityWebRequest 请求业务端 /health 的耗时作为延迟。
现在匿名读取 /v1/network 中由服务器发布的 udpEndpoint（与对局票据使用同一配置），
每个业务地址缓存 60 秒，再向实际游戏 UDP 监听端口发出独立探针。
HTTP 只发现地址，不参与延迟计算；没有 UDP 回包不回退成 HTTP 数值。

## 测量与生命周期

- 24 字节定长请求与回复，16 字节随机 nonce；校验版本、类型、长度和 nonce。
- 连接式 UDP 校验回包来源；最多并行尝试四个 DNS 地址，错开 150ms。
- 在后台工作线程用 Stopwatch 记录发包到有效回包时间，排除 DNS、发现地址和主线程等待。
- UDP 探测总时限 3 秒，无重传；保持主页原有 5 秒探测调度和已有显示格式。
- 切后台、失去焦点、离开主页、切换业务地址及销毁时取消，关闭未完成的 socket。
- 原有页面代次/地址检查继续过滤过期结果，恢复前台后清除旧读数并重测。
- 服务端直接在 UdpRoomHost 回复，不申请票据、不建房、不创建玩家。
- 请求/回复同长，拒绝回复包/错误头；每秒最多回复 512 个请求，不维护任意来源 IP 表。
- 探针统计独立于房间协议流量；旧客户端、房间认证和局内心跳不变。

## 本地验证

`--home-server-latency` 使用生产 UdpRoomHost 与 ServerLatencyProbe，验证 IPv4/IPv6、
无建房副作用、回复长度、错误类型/nonce、延迟消费不影响 RTT、取消和静默超时。
`--room-latency` 回归实际 WebSocket/UDP 房间心跳、会话隔离、发送锁和 UI 等待排除、过期清除。
`--client-ipv6` 回归 IPv6/IPv4/mapped IPv4/DNS 房间连接、移动和取消。
业务 TypeScript 编译与 business.test.ts 六个测试通过，含匿名发现真实发布地址且不建房。
Unity macOS 开发 Player 编译及内置 NetworkVerification 通过。

日志：work/home-udp-checks-20261018.log、work/home-udp-business-20261018.log、
work/home-udp-unity-build-20261018.log、unity_ball/Logs/mac-mac-build.log。

## 线上部署

2026-10-18 已通过 tools/deploy-backend.py 部署 release `20261018T022333Z-bfa85a`，
仅替换 ball-business/ball-room；按原部署流程停止服务后冷备份 data/secrets.env，保留原有数据与密钥。
公网 /health 返回 status=ok、roomHostReady=true、playerHistorySyncReady=true、lobbyPersistenceReady=true。
匿名 /v1/network 发布 `udp://ball.714217.xyz:7082`、probeVersion=1。
使用生产 ServerLatencyProbe 直接从 Mac 经公网 IPv6 测得三次 UDP RTT：53.04、35.29、43.09ms。
这些是本次链路样本，不承诺其他设备或后续网络也保持同样时延。

部署证据：work/home-udp-deploy-20261018.log、
work/backend-releases/20261018T022333Z-bfa85a/result.json、work/home-udp-public-20261018.log。
## Android 发布

正式版 1.0.35 / versionCode 38 已构建并上传 GitCode，继续使用原正式签名，
org.cellgarden.offline、名称“球”、非 Development、关闭 Unity 启动标识。
首次构建遇到本机 Unity 许可证会话失效，启动 Unity Hub 恢复会话后重新构建成功。
发布脚本签名校验通过，公开 APK 与校验附件下载核对成功后激活 updates/android.json，
随后匿名读取的 JSON 与本地清单逐字段相同。保留 optional / minSupportedVersionCode=0。

- APK：56,198,543 字节。
- SHA-256：126c454ec2b2b044e3a189cbe191aec7e4c8ab88bf5a3dc6a911e3331b820478。
- 下载：https://gitcode.com/qq_40677486/balls/releases/download/v1.0.35/ball-v1.0.35-android.apk
- 更新 JSON：https://api.gitcode.com/api/v5/repos/qq_40677486/balls/raw/updates/android.json?ref=main

版本号、内置更新记录和 release/android-notes.json 同步更新。发布/更新脚本九项测试通过。
构建日志：work/home-udp-android-build-retry-20261018.log、unity_ball/Logs/mac-android-build.log。
发布日志：work/home-udp-publish-20261018.log，匿名校验文件在 work/gitcode-release/v1.0.35/。
需安装新版后显示主页 UDP RTT；本轮没有通过 ADB 安装或完成真机 UI 检测。
