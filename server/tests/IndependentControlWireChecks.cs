using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class IndependentControlWireChecks
{
    public static async Task Run()
    {
        await CheckUdp(true);
        await CheckUdp(false);
        Console.WriteLine("INDEPENDENT_CONTROL_WIRE_CHECKS PASS real_udp first_control_lost_fresh_split_survives reliable_gap_does_not_block_stop malformed_flags_payload_size_endpoint_ignored replay_old_latest_ignored split_fifo_once legacy_negotiation");
    }

    private static async Task CheckUdp(bool independent)
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Error));
        var directory = Path.Combine(Path.GetTempPath(), "ball-control-wire-" + Guid.NewGuid().ToString("N"));
        var store = new RoomCheckpointStore(directory);
        var registry = new RoomRegistry(logs, store);
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var host = new UdpRoomHost(0, registry, new Admission(key), logs.CreateLogger("control-wire"));
        const uint connection = 7251;
        var roomId = independent ? "CONTROL-WIRE" : "LEGACY-WIRE";
        var actor = registry.Provision(new RoomSpec(roomId, roomId, 1, "free", 1, 0, 4000,
            [new MemberSpec("wire-player", 0, "Wire")], false, 4242));
        using var raw = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = new IPEndPoint(IPAddress.Loopback, host.Port);
        var channel = new DatagramReliableChannel(connection, initialSend: 1);
        var channelGate = new object();
        var latest = new DatagramLatestChannel(connection);
        var messages = new ConcurrentQueue<Envelope>();
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var hello = new Envelope { ProtocolVersion = 1, RoomId = roomId, RoomGeneration = 1,
            Hello = new RoomHello { Ticket = Ticket(key, roomId), IndependentControls = independent } };
        await raw.SendAsync(DatagramProtocol.Encode(connection, DatagramProtocol.FlagReliable | DatagramProtocol.FlagHandshake,
            0, 0, 0, hello.ToByteArray()), endpoint);

        var reader = Task.Run(async () =>
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    var datagram = await raw.ReceiveAsync(lifetime.Token);
                    if (!DatagramProtocol.TryDecode(datagram.Buffer, out var packet)) continue;
                    List<byte[]> delivered; byte[] ack;
                    lock (channelGate) { delivered = channel.Receive(packet); ack = channel.Send([], DatagramProtocol.FlagAckOnly, 0); }
                    await raw.SendAsync(ack, endpoint);
                    foreach (var payload in delivered)
                    {
                        if (payload.Length == 0) continue;
                        var message = Envelope.Parser.ParseFrom(payload);
                        messages.Enqueue(message);
                        if (message.Baseline is not null || message.Delta is not null)
                        {
                            var commit = Address(message);
                            commit.Committed = new StateCommitted { StateId = message.Baseline?.StateId ?? message.Delta.StateId,
                                StateSha256 = message.Baseline?.StateSha256 ?? message.Delta.StateSha256 };
                            byte[] bytes;
                            lock (channelGate) bytes = channel.Send(commit.ToByteArray(), DatagramProtocol.FlagReliable, 0);
                            await raw.SendAsync(bytes, endpoint);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        });
        try
        {
            var baseline = await Next(messages, message => message.Baseline is not null);
            Check(baseline.Baseline.IndependentControls == independent, "Capability echo changed legacy/default negotiation");
            await Task.Delay(90); // Commit is sent by the actual UDP reader above.
            Envelope Control(uint seq, SteeringIntent steering, bool feed = false)
            {
                var envelope = Address(baseline);
                envelope.Control = new ControlFrame { ControlSeq = seq, Steering = steering,
                    DirectionX = steering == SteeringIntent.SetDirection ? 32767 : 0, FeedHeld = feed };
                return envelope;
            }
            if (!independent)
            {
                await raw.SendAsync(latest.Send(Control(1, SteeringIntent.SetDirection).ToByteArray()), endpoint);
                var legacy = Address(baseline); legacy.Input = new InputFrame { InputSeq = 1, Steering = SteeringIntent.SetDirection, DirectionX = 32767 };
                byte[] bytes; lock (channelGate) bytes = channel.Send(legacy.ToByteArray(), DatagramProtocol.FlagReliable, 0);
                await raw.SendAsync(bytes, endpoint);
                var processed = await Next(messages, message => message.InputResult is not null);
                Check(processed.InputResult.Result == "processed" && processed.InputResult.InputSeq == 1, "Legacy UDP lane stopped working");
                return;
            }
            // Simulate a lost initial control datagram: a valid reliable event
            // arrives first. It is attempted once with default Stop held state,
            // rather than silently canceled merely because no control arrived.
            var firstAction = Address(baseline); firstAction.Split = new SplitFrame { ActionSeq = 1, DirectionX = 32767 };
            byte[] firstActionBytes; lock (channelGate) firstActionBytes = channel.Send(firstAction.ToByteArray(), DatagramProtocol.FlagReliable, 0);
            await raw.SendAsync(firstActionBytes, endpoint);
            var firstActionResult = await Next(messages, message => message.InputResult?.InputSeq == 1);
            Check(firstActionResult.InputResult.Result == "processed" && firstActionResult.InputResult.AppliedTick > 0,
                "A missing unreliable control swallowed a fresh reliable split");
            await raw.SendAsync(latest.Send(Control(1, SteeringIntent.SetDirection, true).ToByteArray()), endpoint);
            var warmup = await Next(messages, message => message.ControlResult?.ControlSeq == 1);
            Check(warmup.ControlResult.Result == "processed", "Initial negotiated control did not apply");
            var peers = (ConcurrentDictionary<uint, UdpRoomHost.UdpPeer>)typeof(UdpRoomHost)
                .GetField("peers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(host)!;
            var admitted = peers[connection];

            byte[] withheld = [];
            for (uint action = 2; action <= 4; action++)
            {
                var split = Address(baseline); split.Split = new SplitFrame { ActionSeq = action, DirectionX = 32767 };
                byte[] bytes; lock (channelGate) bytes = channel.Send(split.ToByteArray(), DatagramProtocol.FlagReliable, 0);
                if (action == 2) withheld = bytes;
                else await raw.SendAsync(bytes, endpoint);
            }
            // These packets must neither execute actions nor advance the control
            // channel's datagram head. A valid low sequence follows all of them.
            var badControl = Control(900, SteeringIntent.SetDirection, true).ToByteArray();
            await raw.SendAsync(DatagramProtocol.Encode(connection, DatagramProtocol.FlagUnreliable | DatagramProtocol.FlagFragment, 30000, 0, 0, badControl), endpoint);
            await raw.SendAsync(DatagramProtocol.Encode(connection, DatagramProtocol.FlagUnreliable | DatagramProtocol.FlagAckValid, 30000, 0, 0, badControl), endpoint);
            var nonControl = Address(baseline); nonControl.Split = new SplitFrame { ActionSeq = 2, DirectionX = 32767 };
            await raw.SendAsync(DatagramProtocol.Encode(connection, DatagramProtocol.FlagUnreliable, 30000, 0, 0, nonControl.ToByteArray()), endpoint);
            var oversized = Control(900, SteeringIntent.SetDirection); oversized.RoomId = new string('x', 600);
            await raw.SendAsync(DatagramProtocol.Encode(connection, DatagramProtocol.FlagUnreliable, 30000, 0, 0, oversized.ToByteArray()), endpoint);
            using (var outsider = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                await outsider.SendAsync(DatagramProtocol.Encode(connection, DatagramProtocol.FlagUnreliable, 30000, 0, 0, badControl), endpoint);
            var stopBytes = latest.Send(Control(50, SteeringIntent.Stop).ToByteArray());
            await raw.SendAsync(stopBytes, endpoint);
            var stopped = await Next(messages, message => message.ControlResult?.ControlSeq == 50);
            Check(stopped.ControlResult.Result == "processed", "Latest Stop waited for missing reliable action");
            Check(JsonSerializer.SerializeToElement(actor.Status).GetProperty("SplitActions").GetInt64() == 1,
                "A split escaped the missing reliable event or unreliable payload gate");
            // Even a newly delivered datagram carrying an old control sequence
            // cannot revive movement/feed after the cumulative Stop result.
            await raw.SendAsync(latest.Send(Control(1, SteeringIntent.SetDirection, true).ToByteArray()), endpoint);
            await raw.SendAsync(withheld, endpoint);
            uint previousTick = stopped.ControlResult.AppliedTick;
            for (uint action = 2; action <= 4; action++)
            {
                var result = await Next(messages, message => message.InputResult?.InputSeq == action);
                Check(result.InputResult.Result == "processed" && result.InputResult.SplitActionSeq == action &&
                    result.InputResult.AppliedTick > previousTick, "Reliable split order/cumulative result contract changed");
                previousTick = result.InputResult.AppliedTick;
            }
            await raw.SendAsync(withheld, endpoint);
            await Task.Delay(90);
            Check(admitted.CloseReason is null && JsonSerializer.SerializeToElement(actor.Status).GetProperty("SplitActions").GetInt64() == 4,
                "Repeated reliable split executed twice or malformed latest packets killed admitted peer");
            var reliableControl = Control(100, SteeringIntent.SetDirection);
            byte[] wrongLane; lock (channelGate) wrongLane = channel.Send(reliableControl.ToByteArray(), DatagramProtocol.FlagReliable, 0);
            await raw.SendAsync(wrongLane, endpoint);
            await Until(() => admitted.CloseReason is not null);
            Check(admitted.CloseReason == "control_requires_latest_lane", "UDP accepted control inside reliable event stream");
        }
        finally
        {
            lifetime.Cancel(); await reader;
            await host.DisposeAsync(); await registry.DisposeAsync(); await store.DisposeAsync();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static Envelope Address(Envelope message) => new() { ProtocolVersion = 1, RoomId = message.RoomId,
        RoomGeneration = message.RoomGeneration, SessionGeneration = message.SessionGeneration,
        SubscriptionGeneration = message.SubscriptionGeneration, BaselineId = message.BaselineId };
    private static async Task<Envelope> Next(ConcurrentQueue<Envelope> messages, Func<Envelope, bool> predicate)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 3)
        {
            while (messages.TryDequeue(out var message)) if (predicate(message)) return message;
            await Task.Delay(2);
        }
        throw new TimeoutException("Independent UDP control response missing");
    }
    private static async Task Until(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition()) { Check(timer.Elapsed.TotalSeconds < 3, "Independent UDP control condition timed out"); await Task.Delay(2); }
    }
    private static string Ticket(string key, string room)
    {
        static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var payload = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { roomId = room, roomGeneration = 1,
            accountId = "wire-player", playerSlot = 0, role = "player", expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30,
            ticketId = Guid.NewGuid().ToString("N") })));
        return payload + "." + Encode(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(payload)));
    }
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
