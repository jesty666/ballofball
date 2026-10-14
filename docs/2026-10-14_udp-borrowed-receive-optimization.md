# UDP 入站 borrowed 接收优化

日期：2026-10-14。范围是自建 `ball.network.v1` 的 Unity UDP 客户端和共享可靠通道；不改变官方线上 wire 格式，也不把该实现宣称为官方协议兼容。

## 问题

Unity 的可靠 UDP 接收路径先从 `UdpClient.ReceiveAsync` 得到 datagram，再把 payload 复制到新数组，随后可靠通道按序交付。每个可靠包至少多一次 payload 复制；高分身、吐球和弱网重传时会增加托管分配和 Pump 压力。

## 改动

- `DatagramPacket` 增加 `PayloadOffset`、`PayloadCount`、`PayloadSegment` 和 `PayloadSpan`，并提供 `Borrowed` 工厂。
- `DatagramReliableChannel.ReceiveBorrowed` 使用调用方拥有的 `ArraySegment<byte>` 进入乱序窗口和按序交付队列。
- `RoomConnection.ReceiveUdpLoopAsync` 不再调用 `borrowed.AsSpan().ToArray()`，而是在后台接收线程同步解析 segment，然后只把已经解析的 `Envelope` 放入主线程 FIFO。
- 分片消息仍复制到独立重组缓冲；完整消息交付前不会释放或复用 datagram 数组，因此不会把短生命周期 buffer 暴露给 Unity 主线程。
- 原有 `Receive(..., List<byte[]>)` API 保留，用于服务端兼容路径和旧回归。

## 所有权不变量

1. `UdpClient.ReceiveAsync` 返回的数组由接收循环持有到本次 segment 解析完成。
2. 可靠窗口可以保留该数组以等待缺口补齐；窗口总量仍受 4096 包和 4 MiB 限制。
3. `RoomConnection` 入队的是 protobuf `Envelope`，不是 `ArraySegment<byte>`，主线程不会依赖网络线程数组的生命周期。
4. 分片重组使用独立数组，完成后交付 segment；下一次接收只会回收内部引用，不会修改已解析的消息。

## 验证

- `server/Verify.ps1`：`BALL_NETWORK_SERVER_VERIFY PASS`。
- 真实 UDP 房间：握手、基线、输入、分片、重连和丢包回归通过；该路径实际调用 `RoomConnection.ReceiveBorrowed`。
- 20,000 次共享通道回环基准：旧兼容接收路径 `360.01 B/round-trip`，borrowed 路径 `248 B/round-trip`，减少约 31.1%；本基准包含编码、解码、ACK 和空重试，不含 socket、Protobuf、Unity 和房间模拟。
- 12,000 字节最新状态 borrowed 基准保持 `0 B/message` 的通道层额外分配；该结果只覆盖已有 latest borrowed API。

## 边界

本轮没有改变 ACK、RTO、窗口、输入序号或场景复制语义。公网 NAT、TLS/WSS、双手机同房间和长时间高碎片仍需单独验收。
