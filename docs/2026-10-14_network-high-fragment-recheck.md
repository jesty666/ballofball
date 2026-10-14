# 50 席位高分身弱网复核

日期：2026-10-14。该复核使用当前 `server/load/Ball.RoomLoad` 和当前协议/Unity 网络客户端，目标是验证多人对局中移动、吞噬、吃豆、分身和吐球的权威执行及状态复制恢复。

## 结果

`work/room_network_20261014_highfrag.json` 返回 `passed=true`。

| 项目 | 结果 |
|---|---:|
| 持续时间 | 30.01 s |
| 客户端/席位 | 50 |
| 权威 tick | 25.027 Hz |
| 已处理输入 | 31,067 |
| 拒绝输入 | 0 |
| 分身动作 | 203 提交 / 203 确认 |
| 吐球出生 | 150,252 |
| 分身出生 | 14,620 |
| 最高可见球数 | 201 |
| 最高可见吐球数 | 205 |
| 重基线恢复 | 通过 |
| 短暂停顿恢复 | 通过，约 146.6 ms |
| 长暂停恢复 | 通过，约 146.6 ms |

测试使用 40 ms 基础 tick、双向 40 ms 延迟和最高 60 ms 抖动，并加入有序 TCP 暂停；它不是 UDP 丢包测试，也不是 Android 帧率测试。

## 性能观察

服务端权威模拟 P95 约 1.7 ms，单客户端输入确认在大多数席位的 P95 约 65 ms；整体客户端压力循环 P95 约 6.52 ms，P99 约 20.84 ms。测试进程累计托管分配约 1.50 GB，客户端压测 harness 约 492 MB，说明下一步优化重点是多订阅场景复制和编码分配，而不是玩法裁决或动作可靠性。

## 复现

```powershell
& E:/ballofball/tools/dotnet/dotnet.exe run --project E:/ballofball/server/load/Ball.RoomLoad.csproj -c Release --no-restore -- 30 50 E:/ballofball/work/room_network_20261014_highfrag.json weak 16000
```

范围限制：Windows loopback、一个进程驱动 50 个共享客户端；没有证明公网 NAT、TLS/WSS、独立双手机、UDP 丢包或 Android 的帧时间和 GC。
