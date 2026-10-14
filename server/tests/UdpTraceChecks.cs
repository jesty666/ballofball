using System.Net;
using System.Text.Json;
using Ball.Network;
using Ball.RoomServer;

internal static class UdpTraceChecks
{
    public static void Run()
    {
        var trace = new UdpTraceBuffer();
        var packet = DatagramProtocol.Encode(99, DatagramProtocol.FlagReliable | DatagramProtocol.FlagAckValid,
            65535, 123, 0x89abcdef, System.Text.Encoding.ASCII.GetBytes("fixture_secret_payload"));
        trace.Record("received", new IPEndPoint(IPAddress.Loopback, 1234), packet);
        trace.Record("received", new IPEndPoint(IPAddress.Parse("192.0.2.1"), 1234), [1, 2]);
        using (var empty = JsonDocument.Parse(JsonSerializer.Serialize(trace.Snapshot())))
            if (empty.RootElement.GetProperty("entries").GetArrayLength() != 0) throw new Exception("Trace recorded loopback/short packet");
        var remote = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 1234);
        for (int i = 0; i < 65537; i++) trace.Record("received", remote, packet);
        string json = JsonSerializer.Serialize(trace.Snapshot());
        using var snapshot = JsonDocument.Parse(json);
        var root = snapshot.RootElement;
        var entry = root.GetProperty("entries")[0];
        if (root.GetProperty("retired").GetInt32() != 1 || root.GetProperty("entries").GetArrayLength() != 65536 ||
            entry.GetProperty("Connection").GetUInt32() != 99 || entry.GetProperty("Sequence").GetUInt32() != 65535 ||
            entry.GetProperty("AckBits").GetUInt32() != 0x89abcdef || json.Contains("fixture_secret_payload"))
            throw new Exception("Trace bounds/header-only contract failed");
        var timedTrace = new UdpTraceBuffer();
        byte[] fragment = new byte[12];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(fragment.AsSpan(4, 4), 1192);
        timedTrace.Record("received", remote, DatagramProtocol.Encode(99, DatagramProtocol.FlagReliable | DatagramProtocol.FlagFragment,
            1, 0, 0, fragment, true, 42, 21));
        using var timed = JsonDocument.Parse(JsonSerializer.Serialize(timedTrace.Snapshot()));
        if (timed.RootElement.GetProperty("entries")[0].GetProperty("FragmentOffset").GetInt32() != 1192)
            throw new Exception("Timed trace read timing fields as fragment offset");
        Console.WriteLine("UDP_TRACE_CHECKS PASS bounded header_only loopback_ignored short_ignored");
    }
}
