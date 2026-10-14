using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using Ball.Network;

namespace Ball.RoomServer;

// Optional bounded fixture telemetry. Contains headers, never admission payloads.
public sealed class UdpTraceBuffer
{
    public sealed record Entry(double Millis, string Phase, uint Connection, byte Flags, ushort Sequence,
        ushort Ack, uint AckBits, int Bytes, int FragmentOffset);
    private const int MaxEntries = 65536;
    private readonly Queue<Entry> entries = new();
    private readonly object gate = new();
    private readonly long started = Stopwatch.GetTimestamp();
    private int retired;

    public void Record(string phase, IPEndPoint remote, ReadOnlySpan<byte> bytes)
    {
        if (IPAddress.IsLoopback(remote.Address) || bytes.Length < DatagramProtocol.HeaderBytes + DatagramProtocol.ChecksumBytes) return;
        byte flags = bytes[5];
        int headerBytes = bytes[4] == DatagramProtocol.TimedVersion ? DatagramProtocol.TimedHeaderBytes : DatagramProtocol.HeaderBytes;
        int offset = (flags & DatagramProtocol.FlagFragment) != 0 && bytes.Length >= headerBytes + 9 ?
            BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(headerBytes + 4, 4)) : -1;
        var entry = new Entry(Stopwatch.GetElapsedTime(started).TotalMilliseconds, phase,
            BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(6, 4)), flags,
            BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(10, 2)), BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(12, 2)),
            BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(14, 4)), bytes.Length, offset);
        lock (gate)
        {
            if (entries.Count == MaxEntries) { entries.Dequeue(); retired++; }
            entries.Enqueue(entry);
        }
    }

    public object Snapshot()
    {
        lock (gate) return new { maxEntries = MaxEntries, retired, entries = entries.ToArray(),
            scope = "Validated non-loopback receive and socket send invocation/completion headers; monotonic host-relative milliseconds; not a packet capture or network delivery confirmation." };
    }
}
