# 场景复制 Capture 热路径优化

日期：2026-10-14。

本轮针对权威房间的 `SceneReplication.Capture` 做了局部优化，保持现有协议责任边界、快照哈希、AOI、重连、观战和基线/增量提交语义不变。

## 改动

`WorldSpatialIndex.Collect` 继续复用 actor 内部的候选索引列表，并在返回前按实体索引原地排序。`Capture` 不再对每个 AOI 使用 LINQ `OrderBy(...).ToArray()`；它先统计可见实体数量，再一次性创建精确大小的有序数组和字典，第二遍填充快照。`CaptureWorld` 的实体生成顺序按类型和槽位递增，和 `EntityId` 顺序一致，因此排序后的索引可以直接作为规范实体顺序。

规范哈希不再调用 `CanonicalState.ToByteArray()` 创建一块短命大数组，而是使用 `ArrayPool<byte>` 的租用缓冲写入同一 protobuf 编码，再对精确长度计算 SHA-256，完成后立即归还缓冲。摘要内容和编码字节保持不变。

快照仍然拥有自己的 `Dictionary<ulong, Entity>`、`Entity[]`、`PlayerView[]`、`ViewRect` 和哈希字节串。空间索引的可变候选列表不会被快照持有，也不会被发送线程读取。

## 验证

完整服务器验证：

- `BALL_NETWORK_SERVER_VERIFY PASS`
- UDP ACK、重传、分片、丢包、重连和端点隔离通过
- 复制顺序 700 个 fixture 通过
- 客户端基线、delta、AOI、哈希、记录隔离、插值和观战相关回归通过
- Node 账号、房间、匹配、好友和团战邀请测试 7/7 通过

复制 delta 基准（相同 50 个视图、2985 个实体、1000 次）：

| 指标 | 旧参考实现 | 当前实现 |
|---|---:|---:|
| 编码字节总量 | 29,495,000 | 29,495,000 |
| 托管分配 | 168,152,000 B | 49,728,000 B |
| 总耗时 | 394.59 ms | 48.76 ms |
| P95 | 0.6856 ms | 0.0501 ms |

高分身弱网房间回归命令：

```powershell
& E:/ballofball/tools/dotnet/dotnet.exe run --project E:/ballofball/server/load/Ball.RoomLoad.csproj -c Release --no-restore -- 30 50 E:/ballofball/work/room_network_20261014_replication_opt.json weak 16000
```

结果：`passed=true`，50 席位、30.010 秒、`25.028Hz`，处理输入 31,152、拒绝 0，203/203 分身动作确认，分身出生 14,827，吐球出生 150,900，重基线、短暂停顿、重连均恢复。权威房间进程分配约 1.29 GB/30 秒，仍属于下一轮持续优化和 Android profile 的关注项；本机 loopback 压力不代表公网或手机帧时间。

Android 真机 profile：

- 设备：小米 22081212C，Vulkan，实际 IL2CPP 对局渲染路径
- 55.239 秒房间运行，50 席位，权威 tick `24.994Hz`，输入处理 56,458、拒绝 0
- 手机采样 30.003 秒，`60.46 FPS`，帧间隔 P95 `18.68ms`、P99 `19.10ms`
- 网络 Pump P95 `1.762ms`，渲染提交 P95 `1.133ms`，应用更新 P95 `2.914ms`
- 可见实体峰值 78 个球、286 个吐球，场景提交 748 次，GC 计数有效且为 59 次
- 手机端基线、重连、重基线恢复通过；本次使用 WebSocket/ADB reverse，尚未代表公网 UDP 或 TLS

原始结果：[room_network_20261014_replication_android.json](../work/room_network_20261014_replication_android.json)。

## 后续

下一步继续测量 `CanonicalState.ToByteArray()`、哈希缓冲和 protobuf Envelope 构造的分配，并做 Android 真机高实体 profile；优化必须继续保持不可变快照和订阅独立性。
