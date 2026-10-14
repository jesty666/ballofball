using System.Diagnostics;
using System.Text.Json;
using Ball.Network;

internal static class DatagramAllocationChecks
{
    public static void Run()
    {
        var sender = new DatagramReliableChannel(501, 65500);
        var receiver = new DatagramReliableChannel(501, 0, 65500);
        var payload = new byte[32];
        var delivered = new List<byte[]>();
        var retries = new List<byte[]>();
        const int warmup = 1000, iterations = 20000;
        void RoundTrip(long now)
        {
            var bytes = sender.Send(payload, DatagramProtocol.FlagReliable, now);
            if (!DatagramProtocol.TryDecode(bytes, out var packet)) throw new Exception("Benchmark packet invalid");
            receiver.Receive(packet, delivered, now + 5);
            if (delivered.Count != 1 || !delivered[0].AsSpan().SequenceEqual(payload)) throw new Exception("Benchmark delivery mismatch");
            var ack = receiver.Send([], DatagramProtocol.FlagAckOnly, now + 5);
            if (!DatagramProtocol.TryDecode(ack, out packet)) throw new Exception("Benchmark ACK invalid");
            sender.Receive(packet, delivered, now + 10);
            sender.Retry(now + 10, retries);
            if (delivered.Count != 0 || sender.PendingCount != 0 || retries.Count != 0)
                throw new Exception("Benchmark ACK or retry mismatch");
        }
        for (int i = 0; i < warmup; i++) RoundTrip(i * 20L);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++) RoundTrip((warmup + i) * 20L);
        clock.Stop();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var borrowedSender = new DatagramReliableChannel(502, 65500);
        var borrowedReceiver = new DatagramReliableChannel(502, 0, 65500);
        var segments = new List<ArraySegment<byte>>();
        void BorrowedRoundTrip(long now)
        {
            var bytes = borrowedSender.Send(payload, DatagramProtocol.FlagReliable, now);
            if (!DatagramProtocol.TryDecodeBorrowed(bytes, out var packet, out var segment))
                throw new Exception("Borrowed benchmark packet invalid");
            packet = DatagramPacket.Borrowed(packet.ConnectionId, packet.Flags, packet.Sequence, packet.Acknowledgement,
                packet.AcknowledgementBits, segment, packet.HasTiming, packet.TransmitToken, packet.EchoToken);
            borrowedReceiver.ReceiveBorrowed(packet, segments, now + 5);
            if (segments.Count != 1 || !segments[0].AsSpan().SequenceEqual(payload))
            {
                int segmentCount = segments.Count == 0 ? -1 : segments[0].Count;
                int segmentOffset = segments.Count == 0 ? -1 : segments[0].Offset;
                throw new Exception($"Borrowed benchmark delivery mismatch count={segments.Count} payload={segmentCount} offset={segmentOffset}");
            }
            var ack = borrowedReceiver.Send([], DatagramProtocol.FlagAckOnly, now + 5);
            if (!DatagramProtocol.TryDecodeBorrowed(ack, out packet, out segment))
                throw new Exception("Borrowed benchmark ACK invalid");
            packet = DatagramPacket.Borrowed(packet.ConnectionId, packet.Flags, packet.Sequence, packet.Acknowledgement,
                packet.AcknowledgementBits, segment, packet.HasTiming, packet.TransmitToken, packet.EchoToken);
            borrowedSender.ReceiveBorrowed(packet, segments, now + 10);
            borrowedSender.Retry(now + 10, retries);
            if (segments.Count != 0 || borrowedSender.PendingCount != 0 || retries.Count != 0)
                throw new Exception("Borrowed benchmark ACK or retry mismatch");
        }
        for (int i = 0; i < warmup; i++) BorrowedRoundTrip(i * 20L);
        long borrowedBefore = GC.GetAllocatedBytesForCurrentThread();
        var borrowedClock = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++) BorrowedRoundTrip((warmup + i) * 20L);
        borrowedClock.Stop();
        long borrowedAllocated = GC.GetAllocatedBytesForCurrentThread() - borrowedBefore;
        Console.WriteLine("UDP_ALLOCATION_BENCH " + JsonSerializer.Serialize(new {
            passed = true, iterations, payloadBytes = payload.Length,
            allocatedBytes = allocated, bytesPerRoundTrip = (double)allocated / iterations,
            elapsedMillis = clock.Elapsed.TotalMilliseconds,
            borrowedAllocatedBytes = borrowedAllocated,
            borrowedBytesPerRoundTrip = (double)borrowedAllocated / iterations,
            borrowedElapsedMillis = borrowedClock.Elapsed.TotalMilliseconds,
            scope = "Shared channel only, encode/decode + ordered payload + ACK + empty retry; excludes sockets, protobuf, Unity and server simulation."
        }));
    }
}
