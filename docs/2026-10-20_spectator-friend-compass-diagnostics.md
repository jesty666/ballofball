# 观战视野、自由互关方向标与后端诊断

观战原本只在本地更新 RoomConnection 的相机缓存，FlushInputs 却因 ControlledSlot=-1 直接返回；服务器因此拿不到观战者实际的宽屏/缩放范围。现在双方协商 spectator_camera，观战者在独立 latest 控制通道中以最高 10Hz 发送仅含 STOP 和 CameraView 的数据。SeparatedInputInbox 验证会话、序列、坐标和角色，拒绝观战者的移动、吐球和分身意图。Actor 在元数据路径更新 CameraView，不进入 PlayerCommand、动作确认或目标切换。首次观战基线优先采用目标玩家已有的实际相机范围，后续采用观战者自己的范围，并保留原有 24 世界单位预取和世界裁边。旧端不发送新能力，保留原路径。

自由模式方向标复用团战的绿色屏幕边缘箭头和紧邻名字：任一分身进入视角则隐藏，允许与 HUD、其他标记重叠。控件按需要扩容，最多 64 个。自由观战不显示观战者自己的远端好友指针；团战仍遵循被观战队伍的规则。

位置授权来自既有 /rooms/:id/social 的权威互关查询。业务服务为当前自由房间成员签发 30 秒 HMAC 授权，绑定 scope、账号、房间、generation 和 requestId；客户端沿用五秒社交刷新发送授权。Actor 验签后按账号重新解析当前有效真人席位，只发送仍存活的互关玩家球群包围中心，不发送路人/AI/观战者私有位置，不向 AOI 增加伪造球体。授权不写 checkpoint。朋友离开/死亡后下一状态不再发布，取消互关由下一次社交刷新撤销，未续期授权到期失效。

FriendLocations 是每条 baseline/delta 上的绝对 cosmetic metadata，空列表清除旧值，不依赖被跳过的 latest 状态。客户端验证能力、模式、角色、槽位、真人身份、出生代次、边界、重复和未知字段后，在完整场景 hash 验证成功时才提交副本。旧 canonical physics 字节不变。方向中心复用 NetworkPresentation 的远端播放时间轴和出生/死亡重置，不按网络到达时刻直接跳动。

诊断日志包括 room_started、room_peer_attached、room_peer_left、room_baseline 原因、room_runtime 和 udp_runtime。房间每 30 秒汇总 tickHz、阶段、玩家/观战人数、整帧/物理/发布平均及最大耗时、超过 40ms 的循环数、重基线数、待确认场景字节、球体数和孢子池容量。超过 80ms 的慢循环警告最多十秒一次。UDP 每 30 秒汇总重传泵平均耗时/超时次数、连接数、可恢复 socket 错误、整个房间进程的 CPU/分配/GC 增量；异常断开额外记录 room/peer/connection、原因、待确认数、RTT/RTO 和累计重传。重基线详细事件每连接限五秒一次。保持 Docker 20MB × 3 文件轮转，不记录签名授权、票据、凭据、语音或留言正文。

验证证据：

- 新增 SocialCompassCameraChecks：真实 Actor/收件箱验证观战 AOI 扩大、玩家 AOI 不受影响、固定目标、观战操作拒绝、签名/过期/错误账号授权、撤销、仅互关位置、无额外物理球、共享插值、元数据原子拒绝和旧端回退；真实 UDP RoomConnection 验证观战端实际上报，而非只手工构造服务端消息。
- 新增 business friend-locations 测试：真实 HTTP、数据库互关查询和 HMAC，验证一向关注排除、房间/账号绑定、取消互关和观战无授权。原业务 171 项回归通过，新增 1 项单独通过。
- 原 TeamCompass（包含稳定性/UDP 协商）、SeparatedClientControl、CameraViewAoi 和 CameraViewClient 回归通过；Unity 官方相机 Editor 检查通过。
- Unity 实际开发 Player 以 1600×900、2400×1080 检查团战与自由好友 HUD；实际服务器 envelope -> ReplicatedScene -> NetworkPresentation -> WorldRenderer -> HUD 链路检查好友标记与大球观战边缘菜豆。报告和截图位于 work/social-camera-20261020/。
- 这是本机服务/Unity 验证，不宣称 Android 真机、跨公网弱网或满员性能验收。

部署结果：20261020T042944Z-e2d596 已激活到 ball.714217.xyz。104 个后端源文件与镜像 release manifest 哈希逐个相符；两个容器健康，业务/房间/历史同步/持久化健康检查全部通过。公开域名 UDP 三次探测约 4.98/6.51/4.30ms，仅代表当前这条网络路径。服务器实际输出 udp_runtime 30 秒汇总。客户端实际 Unity 画面最终报告 visual-complete/report.json 通过，包含远端好友元数据与大球观战边缘食物验证；未发布新 APK，也未进行 Android 真机验证。
