using Ball.Network;
using Ball.RoomServer;
using System.Text.Json;

internal static class RetryPumpChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    public static void Run()
    {
        var legacy = Measure(50);
        var current = Measure(UdpRoomHost.DefaultRetryPumpMillis);
        Check(current.Mean < legacy.Mean && current.Maximum < legacy.Maximum,
            "Shorter server poll did not reduce fixed phase retry overshoot");
        Console.WriteLine("RETRY_PUMP_PHASE_BENCH " + JsonSerializer.Serialize(new {
            phases = 50, rtoMillis = 30, legacyPollMillis = 50,
            currentPollMillis = UdpRoomHost.DefaultRetryPumpMillis,
            legacyOvershootMeanMillis = legacy.Mean, currentOvershootMeanMillis = current.Mean,
            legacyOvershootMaxMillis = legacy.Maximum, currentOvershootMaxMillis = current.Maximum,
            scope = "Virtual 1ms clock, same50 send phases, lost single packet after10ms RTT warmup, real reliable-channel encode/decode/retry and duplicate delivery. No sockets, CPU, OS timer jitter or end-to-end action timing."
        }));
    }

    private static (double Mean, int Maximum) Measure(int pollMillis)
    {
        var overshoots = new List<int>();
        DatagramPacket Decode(byte[] bytes)
        {
            Check(DatagramProtocol.TryDecode(bytes, out var packet), "Retry fixture CRC failed");
            return packet;
        }
        for (int phase = 0; phase < 50; phase++)
        {
            var sender = new DatagramReliableChannel(0x5152);
            var receiver = new DatagramReliableChannel(0x5152);
            receiver.Receive(Decode(sender.Send([1], DatagramProtocol.FlagReliable, 0)));
            sender.Receive(Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, 0)), 10);
            Check(sender.RetryTimeoutMillis == 30 && sender.PendingCount == 0, "Retry warmup did not reach minimum RTO");
            int sentAt = 100 + phase, dueAt = sentAt + sender.RetryTimeoutMillis;
            var lost = Decode(sender.Send([(byte)phase, 2, 3], DatagramProtocol.FlagReliable, sentAt));
            var collector = new List<byte[]>();
            bool recovered = false;
            for (int now = sentAt; now < dueAt + pollMillis; now++)
            {
                if (now % pollMillis != 0) continue;
                sender.Retry(now, collector);
                if (now < dueAt) Check(collector.Count == 0, "Polling interval caused an early retransmission");
                if (collector.Count == 0) continue;
                Check(collector.Count == 1 && now >= dueAt, "Retry included unrelated packet or preceded RTO");
                var retry = Decode(collector[0]);
                Check(retry.Sequence == lost.Sequence && retry.Payload.SequenceEqual(lost.Payload), "Retry changed action identity/payload");
                var delivered = receiver.Receive(retry);
                Check(delivered.Count == 1 && delivered[0].SequenceEqual(lost.Payload) && receiver.Receive(retry).Count == 0,
                    "Repeated retransmit did not deliver the action exactly once");
                sender.Receive(Decode(receiver.Send([], DatagramProtocol.FlagAckOnly, now)), now + 10);
                Check(sender.PendingCount == 0 && sender.Retransmissions == 1 && sender.FastRetransmissions == 0,
                    "Recovered packet left pending state or unexpected fast retries");
                Check(sender.RetryTimeoutMillis == 30, "Retransmitted ACK contaminated RTO");
                overshoots.Add(now - dueAt); recovered = true; break;
            }
            Check(recovered, "Scheduled retry failed to recover before next poll");
        }
        return (overshoots.Average(), overshoots.Max());
    }
}
