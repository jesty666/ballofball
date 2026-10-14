using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

internal static class UdpGapReportChecks
{
    private static void Check(bool value, string reason)
    { if (!value) throw new InvalidOperationException(reason); }

    public static async Task Run()
    {
        CheckSingleGap(false);
        CheckSingleGap(true);
        CheckFragmentGap();
        CheckLongGap(0);
        CheckLongGap(65520);
        CheckDuplicateAndLostRetry();
        CheckInvalidReports();
        CheckLegacyPeer();
        foreach (bool requested in new[] { false, true })
            foreach (bool supported in new[] { false, true }) await CheckNegotiation(requested, supported);
        Console.WriteLine("UDP_GAP_REPORT_CHECKS PASS before_rto single_gap gap70 bounded64 wrap duplicate_suppression lost_retry_fallback invalid_reports legacy_peer negotiated_four_pairs");
    }

    private static void CheckSingleGap(bool enabled)
    {
        var sender = new DatagramReliableChannel(0x7160, gapReports: enabled);
        var receiver = new DatagramReliableChannel(0x7160, gapReports: enabled);
        var packets = Enumerable.Range(0, 2).Select(index => sender.Send([(byte)index], DatagramProtocol.FlagReliable, 0)).ToArray();
        receiver.Receive(Decode(packets[1]), 20);
        sender.Receive(Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 20)), 40);
        var retries = sender.Retry(40);
        Check(retries.Count == (enabled ? 1 : 0), "Single gap did not recover strictly before its initial 100 ms deadline");
        if (enabled)
        {
            Check(Decode(retries[0]).Sequence == 0 && sender.ExplicitGapRequests == 1 && sender.FastRetransmissions == 1,
                "Single gap retried the wrong packet");
            var delivered = receiver.Receive(Decode(retries[0]), 60);
            Check(delivered.Count == 2 && delivered[0][0] == 0 && delivered[1][0] == 1, "Recovery changed ordered delivery");
            sender.Receive(Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 60)), 80);
            Check(sender.PendingCount == 0, "Recovered gap was not retired");
        }
        Console.WriteLine("UDP_SINGLE_GAP " + JsonSerializer.Serialize(new { enabled, before_rto_ms = 40,
            retries = retries.Count, fastRetries = sender.FastRetransmissions, explicitRequests = sender.ExplicitGapRequests }));
    }

    private static void CheckLongGap(ushort start)
    {
        const uint id = 0x7161;
        var sender = new DatagramReliableChannel(id, initialSend: start, gapReports: true);
        var receiver = new DatagramReliableChannel(id, initialReceive: start, gapReports: true);
        var packets = Enumerable.Range(0, 70).Select(index => sender.Send([(byte)index], DatagramProtocol.FlagReliable, 0)).ToArray();
        receiver.Receive(Decode(packets[69]), 10);
        var ack = Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 10));
        Check(DatagramGapReport.TryRead(ack.Payload, out ushort high, out int count) && count == 64 &&
            high == unchecked((ushort)(start + 69)) && ack.Payload.Length == 136, "Long gap report is not bounded to 64 sequences");
        sender.Receive(ack, 20);
        var retries = sender.Retry(20);
        Check(retries.Count == 64 && sender.PendingCount == 69, "Long gap confirmed absent packets or omitted requested retries");
        var delivered = new List<byte[]>();
        foreach (var retry in retries) delivered.AddRange(receiver.Receive(Decode(retry), 30));
        Check(delivered.Count == 64, "First bounded report changed delivery order");
        sender.Receive(Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 30)), 40);
        retries = sender.Retry(40);
        Check(retries.Count == 5 && sender.PendingCount == 5, "Gap beyond the 32 bit ACK window did not recover");
        foreach (var retry in retries) delivered.AddRange(receiver.Receive(Decode(retry), 50));
        Check(delivered.Select(value => (int)value[0]).SequenceEqual(Enumerable.Range(0, 70)), "Long gap recovery duplicated or lost payloads");
        sender.Receive(Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 50)), 60);
        Check(sender.PendingCount == 0 && sender.ExplicitGapRequests == 69, "Wrapped report left pending packets");
    }

    private static void CheckDuplicateAndLostRetry()
    {
        var sender = new DatagramReliableChannel(0x7162, gapReports: true);
        var receiver = new DatagramReliableChannel(0x7162, gapReports: true);
        sender.Send([0], DatagramProtocol.FlagReliable, 0);
        receiver.Receive(Decode(sender.Send([1], DatagramProtocol.FlagReliable, 0)), 10);
        var ack = Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 10));
        sender.Receive(ack, 20);
        Check(sender.Retry(20).Count == 1, "Missing head was not retried");
        // Drop that retry, then repeat the same report on every millisecond.
        for (int now = 21; now < 150; now++)
        {
            sender.Receive(ack, now);
            Check(!sender.HasFastRetries && sender.Retry(now).Count == 0, "Duplicate report caused a retransmission storm");
        }
        Check(sender.Retry(150).Count == 1 && sender.FastRetransmissions == 1 && sender.ExplicitGapRequests == 1,
            "Loss of the early retry did not fall back to its timeout");
    }

    private static void CheckFragmentGap()
    {
        const uint id = 0x7166;
        var sender = new DatagramReliableChannel(id, timed: true, gapReports: true);
        var receiver = new DatagramReliableChannel(id, timed: true, gapReports: true);
        byte[] payload = Enumerable.Range(0, DatagramReliableChannel.MaxMessageBytes).Select(index => (byte)(index * 13)).ToArray();
        var packets = sender.SendMessage(payload, 0);
        foreach (var packet in packets.Skip(1))
            Check(receiver.Receive(Decode(packet), 10).Count == 0, "Incomplete fragmented message escaped ordered delivery");
        sender.Receive(Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 10)), 20);
        Check(sender.EchoRoundTripSamples == 1 && sender.SmoothedRttMillis == 20,
            "Highest reported receipt beyond the ACK bitmap did not validate its timing echo");
        var retries = sender.Retry(20);
        Check(retries.Count == 1 && Decode(retries[0]).Sequence == 0, "Fragment report retried an unrequested body");
        var delivered = receiver.Receive(Decode(retries[0]), 30);
        Check(delivered.Count == 1 && delivered[0].SequenceEqual(payload), "Fragment gap changed the baseline payload");
        sender.Receive(Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 30)), 40);
        Check(sender.PendingCount == 0, "Fragment gap left acknowledged data pending");
    }

    private static void CheckInvalidReports()
    {
        var invalid = new List<(byte[] Payload, ushort Ack, uint Bits, byte Flags)>
        {
            (DatagramGapReport.Encode(10, new ushort[] { 0 }), 65535, 0, DatagramProtocol.FlagAckOnly), // future high
            (DatagramGapReport.Encode(3, new ushort[] { 3 }), 65535, 0, DatagramProtocol.FlagAckOnly), // missing high
            (DatagramGapReport.Encode(3, new ushort[] { 65535 }), 65535, 0, DatagramProtocol.FlagAckOnly), // before ACK
            (DatagramGapReport.Encode(3, new ushort[] { 1, 0 }), 65535, 0, DatagramProtocol.FlagAckOnly), // unsorted
            (DatagramGapReport.Encode(3, new ushort[] { 0, 0 }), 65535, 0, DatagramProtocol.FlagAckOnly), // duplicate
            (DatagramGapReport.Encode(3, new ushort[] { 0 }), 65535, 1, DatagramProtocol.FlagAckOnly), // confirms gap
            (DatagramGapReport.Encode(3, new ushort[] { 0 })[..^1], 65535, 0, DatagramProtocol.FlagAckOnly), // truncated
            (DatagramGapReport.Encode(3, new ushort[] { 0 }).Concat(new byte[] { 0 }).ToArray(), 65535, 0, DatagramProtocol.FlagAckOnly),
            (DatagramGapReport.Capability(), 65535, 0, DatagramProtocol.FlagAckOnly),
            (DatagramGapReport.Encode(3, new ushort[] { 0 }), 65535, 0, 0), // piggyback is not a report
            (DatagramGapReport.Encode(3, new ushort[] { 0 }), 4, 0, DatagramProtocol.FlagAckOnly), // future ACK
        };
        foreach (var item in invalid)
        {
            var sender = new DatagramReliableChannel(0x7163, gapReports: true);
            for (int i = 0; i < 4; i++) sender.Send([(byte)i], DatagramProtocol.FlagReliable, 0);
            sender.Receive(new DatagramPacket(0x7163, (byte)(item.Flags | DatagramProtocol.FlagAckValid), 0, item.Ack, item.Bits, item.Payload), 20);
            Check(sender.ExplicitGapRequests == 0 && sender.Retry(20).Count == 0, "Invalid report scheduled a fast retry");
        }
        var retired = new DatagramReliableChannel(0x7164, gapReports: true);
        for (int i = 0; i < 4; i++) retired.Send([(byte)i], DatagramProtocol.FlagReliable, 0);
        retired.Receive(new DatagramPacket(0x7164, DatagramProtocol.FlagAckOnly | DatagramProtocol.FlagAckValid, 0, 3, 0, []), 10);
        retired.Receive(new DatagramPacket(0x7164, DatagramProtocol.FlagAckOnly | DatagramProtocol.FlagAckValid, 0, 65535, 0,
            DatagramGapReport.Encode(3, new ushort[] { 0 })), 20);
        Check(retired.PendingCount == 0 && retired.Retry(20).Count == 0, "Retired report resurrected an acknowledged packet");
    }

    private static void CheckLegacyPeer()
    {
        var old = new DatagramReliableChannel(0x7165);
        old.Send([0], DatagramProtocol.FlagReliable, 0); old.Send([1], DatagramProtocol.FlagReliable, 0);
        old.Receive(new DatagramPacket(0x7165, DatagramProtocol.FlagAckOnly | DatagramProtocol.FlagAckValid, 0, 65535, 2,
            DatagramGapReport.Encode(1, new ushort[] { 0 })), 20);
        Check(old.PendingCount == 1 && old.ExplicitGapRequests == 0 && old.Retry(20).Count == 0,
            "Legacy mode processed the unnegotiated extension");
    }

    private static async Task CheckNegotiation(bool requested, bool supported)
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var connection = new RoomConnection { GapReports = requested };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var endpoint = (IPEndPoint)server.Client.LocalEndPoint!;
        var connecting = connection.ConnectAsync("udp://127.0.0.1:" + endpoint.Port, "fixture-ticket", "fixture-room", 1, timeout.Token);
        var received = await server.ReceiveAsync(timeout.Token);
        var hello = Decode(received.Buffer);
        Check(Envelope.Parser.ParseFrom(hello.Payload).Hello.GapReports == requested && !hello.HasTiming,
            "Initial handshake lost the capability or legacy header");
        var remote = new DatagramReliableChannel(hello.ConnectionId);
        remote.Receive(hello, 0);
        // ACK-only payload with the same marker is not capability acceptance.
        await server.SendAsync(remote.Send(DatagramGapReport.Capability(), DatagramProtocol.FlagAckOnly, 0), received.RemoteEndPoint);
        await connecting;
        Check(!connection.UdpGapReportsEnabled, "Ordinary ACK enabled an unaccepted capability");
        await server.SendAsync(remote.Send(supported ? DatagramGapReport.Capability() : [], DatagramProtocol.FlagHandshakeAck, 0), received.RemoteEndPoint);
        if (requested && supported)
            while (!connection.UdpGapReportsEnabled) await Task.Delay(1, timeout.Token);
        else await Task.Delay(30, timeout.Token);
        Check(connection.UdpGapReportsEnabled == (requested && supported), "Capability negotiation failed for requested=" + requested + " supported=" + supported);
        Check(connection.Failure == null, "Capability payload leaked into the room envelope parser");
    }

    private static DatagramPacket Decode(byte[] bytes)
    {
        Check(DatagramProtocol.TryDecode(bytes, out var packet), "Gap fixture CRC failed");
        return packet;
    }
}
