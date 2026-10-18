using Ball.Network;
using System.Text.Json;

internal static class UdpTimingChecks
{
    private static void Check(bool condition, string reason)
    { if (!condition) throw new InvalidOperationException(reason); }

    public static void Run()
    {
        var legacy = Measure(new DatagramReliableChannel(0x7150), new DatagramReliableChannel(0x7150));
        var measurement = Measure(new DatagramReliableChannel(0x7150, timed: true), new DatagramReliableChannel(0x7150, timed: true));
        Console.WriteLine("UDP_HIGH_RTT_BENCH " + JsonSerializer.Serialize(new {
            packets = 100, oneWayMillis = 60, loss = 0, legacyRetries = legacy.Retries,
            legacySmoothed = legacy.Smoothed, legacyRto = legacy.Rto,
            timedRetries = measurement.Retries, timedSmoothed = measurement.Smoothed, timedRto = measurement.Rto }));
        Check(measurement.Smoothed == 120 && measurement.Retries < 5 && legacy.Retries == 100 && legacy.Smoothed == 0,
            "Loss-free 120ms path did not learn RTT after the initial 100ms retry");
        CheckWire();
        CheckIpv6PacketBudget();
        CheckAmbiguousAndInvalidEchoes();
        CheckBoundedHistory();
        Console.WriteLine("UDP_TIMING_CHECKS PASS high_rtt_no_loss original_and_retry_echo duplicate_suppression invalid_echo_selective_ack history_bound mixed_v2_v3 borrowed_crc_header_bounds");
    }

    private static DatagramPacket Decode(byte[] bytes)
    {
        Check(DatagramProtocol.TryDecode(bytes, out var packet), "Timing fixture CRC failed");
        return packet;
    }

    private static void CheckWire()
    {
        foreach (int size in new[] { 0, 1, 1200 })
        {
            var payload = Enumerable.Range(0, size).Select(i => (byte)i).ToArray();
            byte[] bytes = DatagramProtocol.Encode(12, DatagramProtocol.FlagReliable, 65535, 0, 0x80000001, payload,
                true, 0x0102030405060708, 0x8877665544332211);
            var packet = Decode(bytes);
            Check(packet.HasTiming && packet.TransmitToken == 0x0102030405060708 && packet.EchoToken == 0x8877665544332211 &&
                packet.Sequence == 65535 && packet.Payload.SequenceEqual(payload) && bytes.Length == size + 37,
                "Timed header did not round trip");
            Check(DatagramProtocol.TryDecodeBorrowed(bytes, out var header, out var borrowed) && header.HasTiming &&
                header.TransmitToken == packet.TransmitToken && borrowed.Offset == 36 && borrowed.AsSpan().SequenceEqual(payload),
                "Borrowed timed payload has wrong offset or timing fields");
            bytes[25] ^= 1;
            Check(!DatagramProtocol.TryDecode(bytes, out _), "Corrupted timing token passed checksum");
        }
        var truncated = DatagramProtocol.Encode(1, 0, 0, 0, 0, []);
        truncated[4] = 3; truncated[^1] = DatagramProtocol.ComputeChecksum(truncated.AsSpan(0, truncated.Length - 1));
        Check(!DatagramProtocol.TryDecode(truncated, out _), "Truncated v3 header accepted");
        var legacy = Decode(DatagramProtocol.Encode(1, 0, 0, 0, 0, []));
        Check(!legacy.HasTiming && legacy.TransmitToken == 0 && legacy.EchoToken == 0, "Legacy header changed");
    }

    private static void CheckIpv6PacketBudget()
    {
        var sender = new DatagramReliableChannel(17, timed: true);
        var receiver = new DatagramReliableChannel(17, timed: true);
        var packets = new List<byte[]>();
        var delivered = new List<byte[]>();
        foreach (int size in new[] { 1195, 1196, 1200, 1201, 8193, DatagramReliableChannel.MaxMessageBytes })
        {
            byte[] payload = Enumerable.Range(0, size).Select(i => (byte)(i * 7)).ToArray();
            sender.SendMessage(payload, 0, packets);
            foreach (var bytes in packets)
                Check(bytes.Length + 40 + 8 <= 1280, "Timed datagram exceeded the IPv6 minimum MTU budget");
            int completed = 0;
            foreach (var bytes in packets.AsEnumerable().Reverse())
            {
                receiver.Receive(Decode(bytes), delivered, 0);
                foreach (var message in delivered)
                { Check(message.AsSpan().SequenceEqual(payload), "MTU-sized fragmentation corrupted the message"); completed++; }
            }
            Check(completed == 1, "MTU-sized fragments did not deliver exactly once");
            sender.Receive(Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 0)), 0);
        }
        Check(sender.PendingCount == 0, "MTU-sized fragment acknowledgment left pending packets");
        // Older timed peers can still send the previous 1200-byte payload.
        var compatible = new DatagramReliableChannel(18, timed: true);
        var oldPacket = DatagramProtocol.Encode(18, DatagramProtocol.FlagReliable, 0, 0, 0, new byte[1200], true);
        Check(compatible.Receive(Decode(oldPacket)).Single().Length == 1200, "Older timed payload was rejected");
        Console.WriteLine("UDP_IPV6_MTU_CHECKS PASS timed1195 legacy_header1196_to1200 fragmentation1201_to256KiB reorder_exact_once legacy1200_receive");
    }

    private static void CheckAmbiguousAndInvalidEchoes()
    {
        var sender = new DatagramReliableChannel(13, timed: true);
        var receiver = new DatagramReliableChannel(13, timed: true);
        var original = Decode(sender.Send([1], DatagramProtocol.FlagReliable, 0));
        var retry = Decode(sender.Retry(100).Single());
        Check(original.TransmitToken != retry.TransmitToken, "Retry reused original transmission token");
        receiver.Receive(original, 60);
        var originalAck = Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 60));
        sender.Receive(originalAck, 120);
        Check(sender.SmoothedRttMillis == 120 && sender.PendingCount == 0 && sender.EchoRoundTripSamples == 1,
            "Late original ACK after retry produced ambiguous RTT");
        sender.Receive(originalAck, 121);
        Check(sender.EchoRoundTripSamples == 1, "Duplicate echo updated RTT twice");
        receiver.Receive(retry, 160);
        sender.Receive(Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 160)), 220);
        Check(sender.SmoothedRttMillis == 120 && sender.EchoRoundTripSamples == 2, "Retry echo failed after original ACK retired sequence");

        var gap = new DatagramReliableChannel(14, timed: true);
        var packet = Decode(gap.Send([2], DatagramProtocol.FlagReliable, 10));
        gap.Receive(new DatagramPacket(14, DatagramProtocol.FlagAckValid, 0, 0, 0, [], true, 0, ulong.MaxValue), 130);
        Check(gap.EchoRoundTripSamples == 0, "Unknown echo token affected RTT");
        gap.Receive(new DatagramPacket(14, DatagramProtocol.FlagAckValid, 0, 0, 0, [], true, 0, packet.TransmitToken), 5);
        Check(gap.EchoRoundTripSamples == 0, "Backward time was used as RTT");
        // The echo may outlive pending removal, but must still be confirmed by this ACK.
        gap.Receive(new DatagramPacket(14, DatagramProtocol.FlagAckValid, 0, 65535, 0, [], true, 0, packet.TransmitToken), 130);
        Check(gap.EchoRoundTripSamples == 0, "Unconfirmed echo sequence was sampled");
        gap.Receive(new DatagramPacket(14, DatagramProtocol.FlagAckValid, 0, 65535, 1, [], true, 0, packet.TransmitToken), 130);
        Check(gap.EchoRoundTripSamples == 1 && gap.SmoothedRttMillis == 120, "Selective ACK did not validate echo sample");
        // Timing negotiation starts with v2; a legacy server remains usable.
        var mixed = new DatagramReliableChannel(15, timed: true);
        var old = new DatagramReliableChannel(15);
        old.Receive(Decode(mixed.Send([3], DatagramProtocol.FlagReliable, 0)));
        mixed.Receive(Decode(old.Send([], DatagramProtocol.FlagAckOnly, 0)), 10);
        Check(mixed.SmoothedRttMillis == 10 && mixed.EchoRoundTripSamples == 0 && mixed.PendingCount == 0,
            "Legacy Karn sample fallback failed");
    }

    private static void CheckBoundedHistory()
    {
        var sender = new DatagramReliableChannel(16, 65530, timed: true);
        var receiver = new DatagramReliableChannel(16, initialReceive: 65530, timed: true);
        byte[]? oldAck = null;
        for (int i = 0; i < 600; i++)
        {
            receiver.Receive(Decode(sender.Send([1], DatagramProtocol.FlagReliable, i * 2)), i * 2);
            var bytes = receiver.Send([], DatagramProtocol.FlagAckOnly, i * 2);
            oldAck ??= bytes;
            sender.Receive(Decode(bytes), i * 2 + 1);
        }
        Check(sender.EchoRoundTripSamples == 600 && sender.PendingCount == 0, "Echo history failed sequence wrap");
        sender.Receive(Decode(oldAck!), 2000);
        Check(sender.EchoRoundTripSamples == 600, "Overwritten history token changed RTT");
    }

    private static (long Retries, int Smoothed, int Rto) Measure(DatagramReliableChannel sender, DatagramReliableChannel receiver)
    {
        var events = new PriorityQueue<(byte[] Bytes, bool Down), int>();
        var retries = new List<byte[]>();
        int sent = 0;
        for (int now = 0; now < 12000; now++)
        {
            if (sent < 100 && now % 40 == 0)
            {
                events.Enqueue((sender.Send([(byte)sent++], DatagramProtocol.FlagReliable, now), true), now + 60);
            }
            while (events.TryPeek(out var message, out int at) && at <= now)
            {
                events.Dequeue();
                Check(DatagramProtocol.TryDecode(message.Bytes, out var packet), "Virtual path packet CRC failed");
                if (message.Down)
                {
                    receiver.Receive(packet, now);
                    events.Enqueue((receiver.Send([], DatagramProtocol.FlagAckOnly, now), false), now + 60);
                }
                else sender.Receive(packet, now);
            }
            sender.Retry(now, retries);
            foreach (var retry in retries) events.Enqueue((retry, true), now + 60);
            if (sent == 100 && events.Count == 0 && sender.PendingCount == 0)
                return (sender.Retransmissions, sender.SmoothedRttMillis, sender.RetryTimeoutMillis);
        }
        throw new InvalidOperationException("Loss-free virtual path did not drain");
    }
}
