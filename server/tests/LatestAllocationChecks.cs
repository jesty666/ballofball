using System.Diagnostics;
using System.Text.Json;
using Ball.Network;

internal static class LatestAllocationChecks
{
    public static void Run()
    {
        const int count = 3000, warmup = 100;
        var sender = new DatagramLatestChannel(772);
        var packets = new List<byte[]>();
        var messages = new byte[count + warmup][][];
        var content = Enumerable.Range(0, 12000).Select(i => (byte)i).ToArray();
        for (int i = 0; i < messages.Length; i++)
        {
            sender.SendMessage(content, packets);
            messages[i] = packets.AsEnumerable().Reverse().ToArray();
        }
        object Replay(bool borrowed)
        {
            var receiver = new DatagramLatestChannel(772);
            var owned = new List<byte[]>(); var segments = new List<ArraySegment<byte>>();
            void One(int index)
            {
                foreach (var bytes in messages[index])
                {
                    if (borrowed)
                    {
                        if (!DatagramProtocol.TryDecodeBorrowed(bytes, out var header, out var payload)) throw new Exception("Borrowed decode failed");
                        receiver.ReceiveBorrowed(header, payload, segments);
                    }
                    else
                    {
                        if (!DatagramProtocol.TryDecode(bytes, out var packet)) throw new Exception("Owned decode failed");
                        receiver.Receive(packet, owned);
                    }
                }
                var result = borrowed ? segments.Single().AsSpan() : owned.Single().AsSpan();
                if (!result.SequenceEqual(content)) throw new Exception("Latest benchmark payload mismatch");
            }
            for (int i = 0; i < warmup; i++) One(i);
            var timings = new double[count];
            long before = GC.GetAllocatedBytesForCurrentThread(), started = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
            {
                long tick = Stopwatch.GetTimestamp(); One(i + warmup);
                timings[i] = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
            }
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Array.Sort(timings);
            if (borrowed && allocated != 0) throw new Exception("Warmed borrowed latest channel allocated " + allocated);
            return new { borrowed, bytesPerMessage = (double)allocated / count, elapsedMillis = elapsed,
                p95Millis = timings[(int)((count - 1) * .95)] };
        }
        Console.WriteLine("LATEST_ALLOCATION_BENCH " + JsonSerializer.Serialize(new {
            passed = true, count, payloadBytes = content.Length, owned = Replay(false), borrowed = Replay(true),
            scope = "Identical pre-encoded reverse-order fragments, shared channel decode/reassembly only; owned compatibility API versus borrowed API. Excludes sockets, protobuf, Unity and server simulation; not a historical runtime comparison."
        }));
    }
}
