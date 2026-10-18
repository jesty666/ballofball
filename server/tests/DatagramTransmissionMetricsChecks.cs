using Ball.Network;

internal static class DatagramTransmissionMetricsChecks
{
    public static void Run()
    {
        foreach (bool timed in new[] { false, true })
        {
            foreach (bool gapReports in new[] { false, true })
            {
                CheckWireAndFragmentTags(timed, gapReports);
                CheckFastRetryReason(timed, gapReports);
            }
            CheckMixedRetryReasons(timed);
        }
        CheckLegacyAndDirectSendTags();
        Console.WriteLine("DATAGRAM_TRANSMISSION_METRICS_CHECKS PASS first_fragment_tags pending_tag_retention old_api_wire_counter_timing_parity sequence_wrap selective_and_explicit_fast_retry rto_fallback");
    }

    private static void CheckWireAndFragmentTags(bool timed, bool gapReports)
    {
        const uint connection = 0x7190;
        var legacy = new DatagramReliableChannel(connection, 65530, timed: timed, gapReports: gapReports);
        var tagged = new DatagramReliableChannel(connection, 65530, timed: timed, gapReports: gapReports);
        var bytes = new List<byte[]>();
        var transmissions = new List<DatagramTransmission>();
        var expectedTags = new Dictionary<ushort, uint>();
        int[] sizes = { 0, 31, 1195, 1196, 1200, 1201, 8193 };
        for (int i = 0; i < sizes.Length; i++)
        {
            byte[] payload = Enumerable.Range(0, sizes[i]).Select(value => (byte)(value * 13 + i)).ToArray();
            uint tag = i == 0 ? 0 : uint.MaxValue - (uint)i;
            legacy.SendMessage(payload, 0, bytes);
            if (i == 0) tagged.SendMessage(payload, 0, transmissions);
            else tagged.SendMessage(payload, 0, transmissions, tag);
            CheckBytes(bytes, transmissions);
            foreach (var transmission in transmissions)
            {
                Check(transmission.AppTag == tag && transmission.Reason == DatagramTransmissionReason.ReliableFirst,
                    "First-send fragments did not share the application tag and first-send reason");
                expectedTags.Add(Decode(transmission.Bytes).Sequence, tag);
            }
            CheckState(legacy, tagged, 0);
        }
        Check(tagged.SentFragments > 2, "Fragment metadata check did not exercise fragmented messages");
        Check(expectedTags.ContainsKey(ushort.MaxValue) && expectedTags.ContainsKey(0),
            "Application tag check did not cross sequence wrap");

        legacy.Retry(99, bytes);
        tagged.Retry(99, transmissions);
        Check(bytes.Count == 0 && transmissions.Count == 0, "Retry collector retained old first-send entries before RTO");
        foreach (long now in new[] { 100L, 250L })
        {
            legacy.Retry(now, bytes);
            tagged.Retry(now, transmissions);
            CheckBytes(bytes, transmissions);
            Check(transmissions.Count == expectedTags.Count, "RTO retry omitted a pending packet");
            foreach (var transmission in transmissions)
                Check(transmission.AppTag == expectedTags[Decode(transmission.Bytes).Sequence] &&
                    transmission.Reason == DatagramTransmissionReason.RetryRto,
                    "RTO retry used another message's tag or the wrong reason");
            CheckState(legacy, tagged, now);
        }
    }

    private static void CheckFastRetryReason(bool timed, bool gapReports)
    {
        const uint connection = 0x7191;
        var legacy = new DatagramReliableChannel(connection, timed: timed, gapReports: gapReports);
        var tagged = new DatagramReliableChannel(connection, timed: timed, gapReports: gapReports);
        var receiver = new DatagramReliableChannel(connection, timed: timed, gapReports: gapReports);
        var bytes = new List<byte[]>();
        var transmissions = new List<DatagramTransmission>();
        int count = gapReports ? 2 : 4;
        var originals = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            byte[] payload = { (byte)i };
            legacy.SendMessage(payload, 0, bytes);
            tagged.SendMessage(payload, 0, transmissions, 100 + (uint)i);
            CheckBytes(bytes, transmissions);
            originals[i] = transmissions[0].Bytes;
        }

        DatagramPacket ack = default;
        for (int i = 1; i < count; i++)
        {
            receiver.Receive(Decode(originals[i]), 10);
            ack = Decode(receiver.Send(Array.Empty<byte>(), DatagramProtocol.FlagAckOnly, 10));
            legacy.Receive(ack, 20);
            tagged.Receive(ack, 20);
            if (!gapReports && i < 3)
                Check(!tagged.HasFastRetries, "Fewer than three fresh later confirmations scheduled a fast retry");
        }
        Check(tagged.HasFastRetries && tagged.PendingCount == 1, "Missing head was not ready for a fast retry");
        legacy.Retry(20, bytes);
        tagged.Retry(20, transmissions);
        CheckBytes(bytes, transmissions);
        Check(transmissions.Count == 1 && transmissions[0].AppTag == 100 &&
            transmissions[0].Reason == DatagramTransmissionReason.RetryFast &&
            Decode(transmissions[0].Bytes).Sequence == 0,
            "Fast retry did not carry the missing pending packet's tag and actual reason");
        Check(tagged.Retransmissions == 1 && tagged.FastRetransmissions == 1 &&
            tagged.ExplicitGapRequests == (gapReports ? 1 : 0), "Fast retry counter semantics changed");
        CheckState(legacy, tagged, 20);

        // Repeated evidence must not label the eventual timeout as another fast retry.
        for (int now = 21; now <= 25; now++)
        {
            legacy.Receive(ack, now);
            tagged.Receive(ack, now);
        }
        legacy.Retry(25, bytes);
        tagged.Retry(25, transmissions);
        Check(bytes.Count == 0 && transmissions.Count == 0 && !tagged.HasFastRetries,
            "Duplicate ACK evidence repeated a fast retry");
        long due = 25 + tagged.GetRetryWaitMillis(25);
        legacy.Retry(due - 1, bytes);
        tagged.Retry(due - 1, transmissions);
        Check(bytes.Count == 0 && transmissions.Count == 0, "Fast retry changed the next timeout deadline");
        legacy.Retry(due, bytes);
        tagged.Retry(due, transmissions);
        CheckBytes(bytes, transmissions);
        Check(transmissions.Count == 1 && transmissions[0].AppTag == 100 &&
            transmissions[0].Reason == DatagramTransmissionReason.RetryRto &&
            tagged.Retransmissions == 2 && tagged.FastRetransmissions == 1,
            "Loss after a fast retry did not retain its tag and fall back to the RTO reason");
        CheckState(legacy, tagged, due);
    }

    private static void CheckLegacyAndDirectSendTags()
    {
        var channel = new DatagramReliableChannel(0x7192);
        var legacyCollector = new List<byte[]>();
        channel.SendMessage(new byte[] { 1 }, 0, legacyCollector);
        channel.SendMessage(new byte[] { 2 }, 0);
        channel.Send(new byte[] { 3 }, DatagramProtocol.FlagReliable, 0);
        channel.Send(new byte[] { 4 }, DatagramProtocol.FlagReliable | DatagramProtocol.FlagHandshake, 0, uint.MaxValue);
        channel.Send(Array.Empty<byte>(), DatagramProtocol.FlagAckOnly, 0, 42);
        var transmissions = new List<DatagramTransmission>();
        channel.Retry(100, transmissions);
        Check(transmissions.Count == 4 && channel.PendingCount == 4,
            "Legacy/direct send metadata changed reliable pending packet admission");
        foreach (var transmission in transmissions)
        {
            ushort sequence = Decode(transmission.Bytes).Sequence;
            Check(transmission.AppTag == (sequence == 3 ? uint.MaxValue : 0) &&
                transmission.Reason == DatagramTransmissionReason.RetryRto,
                "Legacy API did not default to tag zero or direct send lost its opaque tag");
        }
    }

    private static void CheckMixedRetryReasons(bool timed)
    {
        const uint connection = 0x7193;
        var legacy = new DatagramReliableChannel(connection, timed: timed);
        var tagged = new DatagramReliableChannel(connection, timed: timed);
        var receiver = new DatagramReliableChannel(connection, timed: timed);
        var bytes = new List<byte[]>();
        var transmissions = new List<DatagramTransmission>();
        var originals = new byte[5][];
        for (int i = 0; i < originals.Length; i++)
        {
            byte[] payload = { (byte)i };
            legacy.SendMessage(payload, 0, bytes);
            tagged.SendMessage(payload, 0, transmissions, 200 + (uint)i);
            originals[i] = transmissions[0].Bytes;
        }
        for (int i = 1; i <= 3; i++)
        {
            receiver.Receive(Decode(originals[i]), 10);
            var ack = Decode(receiver.Send(Array.Empty<byte>(), DatagramProtocol.FlagAckOnly, 10));
            legacy.Receive(ack, 20);
            tagged.Receive(ack, 20);
        }
        // Both deadlines have expired: the missing head still takes the actual
        // fast branch, while the unconfirmed tail takes the RTO branch.
        legacy.Retry(100, bytes);
        tagged.Retry(100, transmissions);
        CheckBytes(bytes, transmissions);
        Check(transmissions.Count == 2, "Mixed retry check did not retain a missing head and unconfirmed tail");
        foreach (var transmission in transmissions)
        {
            ushort sequence = Decode(transmission.Bytes).Sequence;
            Check(sequence is 0 or 4 && transmission.AppTag == 200 + (uint)sequence &&
                transmission.Reason == (sequence == 0 ? DatagramTransmissionReason.RetryFast : DatagramTransmissionReason.RetryRto),
                "Mixed retry used a batch-wide reason, a deadline guess or another pending packet's tag");
        }
        CheckState(legacy, tagged, 100);
    }

    private static void CheckBytes(List<byte[]> legacy, List<DatagramTransmission> tagged)
    {
        Check(legacy.Count == tagged.Count, "Typed collector changed packet count");
        for (int i = 0; i < legacy.Count; i++)
            Check(legacy[i].AsSpan().SequenceEqual(tagged[i].Bytes), "Application metadata changed encoded datagram bytes");
    }

    private static void CheckState(DatagramReliableChannel legacy, DatagramReliableChannel tagged, long now)
    {
        Check(legacy.PendingCount == tagged.PendingCount && legacy.BufferedCount == tagged.BufferedCount &&
            legacy.PendingPayloadBytes == tagged.PendingPayloadBytes && legacy.BufferedPayloadBytes == tagged.BufferedPayloadBytes &&
            legacy.Retransmissions == tagged.Retransmissions && legacy.FastRetransmissions == tagged.FastRetransmissions &&
            legacy.SentFragments == tagged.SentFragments && legacy.ReceivedFragments == tagged.ReceivedFragments &&
            legacy.ExplicitGapRequests == tagged.ExplicitGapRequests && legacy.EchoRoundTripSamples == tagged.EchoRoundTripSamples &&
            legacy.RetryTimeoutMillis == tagged.RetryTimeoutMillis && legacy.SmoothedRttMillis == tagged.SmoothedRttMillis &&
            legacy.RttVarianceMillis == tagged.RttVarianceMillis && legacy.HasFastRetries == tagged.HasFastRetries &&
            legacy.GetRetryWaitMillis(now) == tagged.GetRetryWaitMillis(now),
            "Typed collector changed reliability counters, RTT sampling or retry timing");
    }

    private static DatagramPacket Decode(byte[] bytes)
    {
        Check(DatagramProtocol.TryDecode(bytes, out var packet), "Transmission was not a valid datagram");
        return packet;
    }

    private static void Check(bool value, string reason)
    { if (!value) throw new InvalidOperationException(reason); }
}
