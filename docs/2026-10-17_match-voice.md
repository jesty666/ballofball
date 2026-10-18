# 局内五秒短语音

本页记录 1.0.9。1.0.10 的麦克风位置、同局发言互斥与最新验证见
[发言互斥、局内提示与 10 分出生](2026-10-17_voice-floor-and-score.md)。

网络对局右上角、延迟图标左侧新增麦克风。点击申请系统权限并录制最多五秒，
再次点击可提前结束；不足 0.2 秒不发送。录完向同局其他玩家广播，发送者无
自己回声。自由/团战匹配和自建房共用；团战也是全局收听，观战者只可收听。
录音图标变红、显示倒计时；收听时显示本轮名字。设置“局内语音”可停播并
丢弃新消息，重新开启不补播。切后台、失焦、重连、退出立即取消媒体操作。

## dump、SO、抓包交叉核对

只读输入及 SHA-256 见 `work/match-voice-20261017/official-voice-evidence.json`。

- `cs_dump/dump.cs:70734` 的 `GGVoiceSDK.AndroidGVoiceEngine` 指向 `gvoice-sdk`，
  `joinRoom` RVA `0x2318a0c` 接受独立 `roomUrl/roomKey`；有麦克风/远端扬声器、
  AEC、录制、停止、播放接口。私有录制 `0x2319c68`、停止 `0x2319d70`、
  播放 `0x2319e2c`，公开 `StartRecord` 包装 `0x231a54c`。
- 磁盘 `official_libil2cpp.so` 对应位置仍是保护后非正常指令，不能用 dump 空
  方法体或这种反汇编推断具体算法。所给目录也没有 `libgvoice-sdk.so`。
- 对照 `official_libscene.so` 的 ELF 和还原镜像 `analysis_libscene_user.so`，
  确认 `usercmd::RetVoiceInfo::MarshalTo` RVA `0x662ac`、`Unmarshal` `0x66674`。
  它写 protobuf 风格字符串/标量/重复标量字段；还不能确认字段名、包 ID 或
  音频媒体。输出见 `scene-voice-symbols.json`、`scene-voice-disassembly.asm`。
- 有效抓包 `session02-app10339.pcap` 为 179.49 秒；已确认移动/分身、吐球。
  当时没有用户确认开启原版麦克风，未知消息不能直接标为语音。损坏 session01
  不参与判断。没有解码、回放、转写或上传他人音频。

本实现参考录制/播放/房间生命周期，自建短语音，不宣称恢复原版语音协议。

## 传输与生命周期

[Concentus 2.2.2](https://www.nuget.org/packages/Concentus/2.2.2) 托管 Opus，
16 kHz 单声道、16 kbps、20 ms 帧。编解码放工作任务，Unity 主线程仅处理麦克风、
HTTP、AudioSource。五秒合成音完整传输 **10,554 字节**；随包附 BSD 许可证
`StreamingAssets/licenses/Concentus.txt`。同步脚本复制固定 NuGet 版本。

完整媒体走房间 **7081 HTTP**，只有很小的凭证和通知走可靠通道，避免把大音频
塞入移动 latest、持续控制、分身 FIFO 或场景复制。UDP→WS 回退仍用该次票据
返回的房间来源。新增协商 `RoomHello.room_voice=14`，`Envelope.voice_session=27`、
`voice_notice=28`；旧端未协商时省略新消息，物理/replay 格式不变。

| 请求 | 约定 |
| --- | --- |
| `POST /rooms/{id}/voice` | BVC1 完整短录音，`X-Ball-Voice-Id` 为一次发送 UUID |
| `GET /rooms/{id}/voice/{clipId}` | 只给发送时已就绪的本局接收连接 |
| `Authorization: Bearer ...` | 活连接独立临时语音凭证，连接替换/移除即撤销 |

BVC1 含采样数、编码器 lookahead、逐帧长度。限制 0.2～5 秒、24 KiB、255 帧、
每帧 120 字节及实际 TOC 的 20 ms。客户端核对 SHA-256、采样数，解码裁掉
编码器延迟。异常、过期、切后台期间消息直接丢弃，不中断游戏。

服务器提供权威发言者名字；只广播给当前已提交基线的其他连接，包括观战。
重连和后来进入者不能读取旧段，观战不能上传。上传先授权，再有界读取，普通
和分块正文都限 24 KiB。8 个 HTTP 上传槽、每账号五秒间隔、房间五秒最多五条；
重复 UUID/同正文只确认一次，不重复广播，异正文拒绝。

音频只临时存在内存，每房间最多八条，30 秒后不可读取并定期清理。响应
`Cache-Control: no-store`；不写账号、历史、检查点或音频日志。播放队列最多三段、
网络通知最多四条，超龄/后台消息丢弃，不无限积压。

Manifest 新增 `RECORD_AUDIO`、可选麦克风硬件及
`unityplayer.SkipPermissionsDialog=true`，只在按钮点击时请求权限，遵循
[Unity 运行时权限说明](https://docs.unity.com/en-us/engine/6000.3/manual/platform-specific/android/developing/device-features-and-permissions/requesting-permissions)。
拒绝/关闭弹窗走 `PermissionDenied` 兜底，见
[PermissionCallbacks](https://docs.unity3d.com/cn/6000.0/ScriptReference/Android.PermissionCallbacks.html)。

## 验证和边界

- `MatchVoiceChecks`：实际 Opus 波形、8/16/44.1/48/96 kHz 单双声道、五秒采样、
  静音/噪声、包长/TOC/时长非法输入、取消；通知有界/去重/重置。
- actor 和真实 Kestrel：旧端省略、当前受众、观战只读、无自己回声、权威名字、
  重试去重、冷却、TTL、重连凭证撤销、普通/分块 413、401/400、no-store；
  传输时 authority tick 继续推进。
- 完整 C# 回归退出 0，见 `full-domain-checks.log`。业务 TypeScript 编译通过；
  本轮业务 API/数据库模型未改。
- 两个随机 MemoryStore 账号、私有新数据库，真实 Mac Unity 经本机全局 IPv6
  UDP 入局，UnityWebRequest 发/收、后台 Opus 和 AudioSource 五秒播放通过。
  同时移动、关闭语音立即停播、重开不补播、显式 Suspend 停播通过。
  `mac-voice-final-report.json`、`mac-voice-final-images/` 为复验证据。
  首次退出时发现 AudioSource 销毁顺序异常，已加空对象保护，复验退出无异常。
- 合成音测试不访问麦克风，不自动授权；倒计时截图是明确 UI 预览。本机全局
  IPv6 不等于蜂窝跨公网或弱网验收。首次交付时 ADB 为空；随后已在 Android 16
  小米 23113RKC6C 上覆盖安装 1.0.9 并打开，自动登录正常，无启动录音授权弹窗，
  应用日志未见运行异常。当前麦克风仍未授权，等待用户主动点按/授权并试说；
  手机实际录音和双手机音质不能写成通过。后续证据见
  `work/match-voice-device-20261017/verification.json`。

正式签名 **1.0.9 / versionCode 11**、应用名“球”。准确 APK 哈希、证书、部署
和线上健康状态见 `work/match-voice-20261017/delivery-manifest.json`。只更新
自有后端容器，保留账号、历史、密钥和检查点，不在生产建测试用户。
