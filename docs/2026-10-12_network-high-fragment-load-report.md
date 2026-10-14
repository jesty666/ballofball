# 多人高分身权威房间压力报告

日期：2026-10-12。本文补充验证房间配置质量在所有席位上的一致性，以及多人分身状态复制在高碎片场景下的行为。

后续范围修正：全席位配置质量现由权威房间显式启用`MatchConfig.UniformStartMass=true`；单机默认仍仅为0号玩家应用调试质量。新增Android采样与最新构建见[真机帧时间报告](2026-10-12_network-android-frame-profile-report.md)。本文以下数据保留为当时的Windows测量记录。

## 结论

修复前 `MatchSimulation.SpawnPlayer` 只给 0 号席位使用 `PlayerStartMass`，其他席位固定为 100；这使服务端压力数据无法代表团战。现在所有席位都使用房间的 `PlayerStartMass`，且本地 Domain 回归增加了全席位质量断言。

50 个真实共享客户端、40 秒、每席位初始质量 16000，并同时执行移动、吐球、连续分身、重基线和重连后，权威房间保持 25.0204Hz，输入拒绝为 0，峰值可见分身 201，状态提交 49025 次。该数据是 Windows 服务端/客户端压力结果，不是 Android FPS。

## Evidence → Finding → Path

### E-001

- title: 全席位高分身房间回归
- observed_at: 2026-10-12
- source_type: file
- source_ref: `work/room_high_fragments_50.json`
- content_hash: `F40A80D312498B17C7DDF6DD39B341C79CFEB4D18E65A71EA6A2659195B922DF`
- repro_command: `E:/ballofball/tools/dotnet/dotnet.exe run --project server/load/Ball.RoomLoad.csproj -c Release -- 40 50 E:/ballofball/work/room_high_fragments_50.json weak`
- raw_excerpt: `passed=true; tickRate=25.020400749934147; processedInputs=41818; rejectedInputs=0; peakVisibleBodies=201; rebaselineRecovered=true; reconnected=true`
- linked_workitem: WI-003

### E-002

- title: 全席位出生质量回归断言
- observed_at: 2026-10-12
- source_type: log
- source_ref: `work/network_all_players_mass_verify.log`
- content_hash: `2FDD72D18FC71342E397C136FE0D61500CE0C0AABEA39E3F1F0D8E3D8D94B3E2`
- repro_command: `E:/ballofball/server/Verify.ps1`
- raw_excerpt: `DOMAIN_CHECKS PASS`; `BALL_NETWORK_SERVER_VERIFY PASS`
- linked_workitem: WI-003

### F-001

- title: 房间质量配置曾被 owner 特判截断
- severity: medium
- category: design
- status: validated
- evidence_ids: [E-001, E-002]
- location: `unity_ball/Assets/Ball/Domain/MatchSimulation.cs:416`
- impact: 非 0 号玩家不能按房间质量进行多次分身，团战压力、质量排序和 AOI 状态复制均被低估。
- confidence: high
- repro_steps:
  1. 运行 E-002，验证每个隔离玩家的 `PlayerMass` 都等于配置质量。
  2. 运行 E-001，观察高分身峰值与 25Hz 权威 tick。
- remediation: 已将 `SpawnPlayer` 改为所有席位使用 `Config.PlayerStartMass`。

### Path P-001：房间质量到复制负载

1. 业务房间将 `playerStartMass` 写入 `RoomSpec`。
2. 权威 Domain 为每个席位按同一配置生成初始 Body。
3. 分身动作在同一权威 tick 批量执行，最多使用每个玩家 16 个槽位。
4. `SceneReplication.CaptureWorld` 为全部动态实体构造不可变快照，再按 AOI 投影。
5. 客户端按状态摘要提交并持续确认 delta；重基线或重连不改变实体代次。

## 构建产物

Android ARM64 开发 APK 已重新构建：`unity_ball/Builds/Android/CellGardenNetwork.apk`，SHA-256 `6831E2D3ABFEB8C753DD465C3B0DF10D47C497EBC4F54AC961757FDD93232C0D`，文件大小 61211596 字节。构建日志包含 `BALL_NETWORK_UNITY_SERIALIZATION PASSED`、`BALL_NETWORK_UNITY_REUSE PASSED` 和 `BALL_NETWORK_ANDROID_BUILD PASSED`。

仍需后续在真机采集 201+ 分身的主线程帧时间、GC 和网络字节；本报告不把服务端 pump 时间当作手机性能。
