using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class UdpHandshakeChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static async Task Run()
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        var directory = Path.Combine(Path.GetTempPath(), "ball-handshake-check-" + Guid.NewGuid().ToString("N"));
        var store = new RoomCheckpointStore(directory);
        var registry = new RoomRegistry(logs, store);
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var host = new UdpRoomHost(0, registry, new Admission(key), logs.CreateLogger("udp-handshake"));
        var endpoint = new IPEndPoint(IPAddress.Loopback, host.Port);
        using var raw = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var client = new RoomConnection();
        using var holding = new HoldingPeer();
        try
        {
            await CheckAdmissionBeforeAck(registry, host, key);
            var closed = registry.Provision(Spec("CLOSED"));
            // Reproduce a lookup/removal race with a registry entry whose
            // mailbox has already closed, before a new hello reaches AttachAsync.
            ((CancellationTokenSource)typeof(RoomActor).GetField("lifetime", Private)!.GetValue(closed)!).Cancel();
            await ((Task)typeof(RoomActor).GetField("loop", Private)!.GetValue(closed)!).WaitAsync(TimeSpan.FromSeconds(2));
            await raw.SendAsync(Hello("CLOSED", 101, Ticket(key, "CLOSED", "player", false)), endpoint);
            await Task.Delay(80);

            var healthy = registry.Provision(Spec("HEALTHY"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await client.ConnectAsync($"udp://127.0.0.1:{host.Port}", Ticket(key, "HEALTHY", "player", false),
                "HEALTHY", 1, timeout.Token);
            await Until(() => client.Scene.Ready, client);
            Check(client.Failure is null, "One closed-room hello killed the shared UDP receive loop");

            var duplicate = Hello("HEALTHY", 102, Ticket(key, "HEALTHY", "duplicate-watcher", true));
            for (int i = 0; i < 16; i++) await raw.SendAsync(duplicate, endpoint);
            var peers = (ConcurrentDictionary<uint, UdpRoomHost.UdpPeer>)typeof(UdpRoomHost).GetField("peers", Private)!.GetValue(host)!;
            await Until(() => peers.ContainsKey(102) && Connected(healthy) == 2, client);
            using (var duplicateTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            {
                bool sawBaseline = false;
                var channel = new DatagramReliableChannel(102);
                while (!sawBaseline)
                {
                    var bytes = await raw.ReceiveAsync(duplicateTimeout.Token);
                    if (!DatagramProtocol.TryDecode(bytes.Buffer, out var packet) || packet.ConnectionId != 102) continue;
                    foreach (var payload in channel.Receive(packet))
                    {
                        if (payload.Length == 0) continue;
                        var message = Envelope.Parser.ParseFrom(payload);
                        if (message.Baseline is null) continue;
                        Check(message.SessionGeneration == 1, "Duplicate hello admitted another session");
                        sawBaseline = true;
                    }
                    await raw.SendAsync(channel.Send([], DatagramProtocol.FlagAckOnly, 0), endpoint);
                }
            }
            Check(Connected(healthy) == 2, "Duplicate hello created multiple watcher sessions");

            var busy = registry.Provision(Spec("BUSY"));
            var holdingAttach = busy.AttachAsync(holding, new AdmissionClaims("BUSY", 1, "player", 0, "player",
                DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, "holding"), CancellationToken.None);
            await holding.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            for (int i = 0; i < UdpRoomHost.HandshakeWorkers; i++)
                await raw.SendAsync(Hello("BUSY", (uint)(200 + i), Ticket(key, "BUSY", "busy-watcher-" + i, true)), endpoint);
            await Until(() => peers.Values.Count(peer => peer.Room == busy) == UdpRoomHost.HandshakeWorkers, client);
            for (int i = 0; i < UdpRoomHost.MaxPendingHandshakes * 2; i++)
                await raw.SendAsync(Hello("BUSY", (uint)(1000 + i), Ticket(key, "BUSY", "queued-watcher-" + i, true)), endpoint);
            var queue = (Channel<(IPEndPoint Remote, DatagramPacket Packet)>)typeof(UdpRoomHost).GetField("handshakes", Private)!.GetValue(host)!;
            await Until(() => queue.Reader.Count == UdpRoomHost.MaxPendingHandshakes, client);
            Check(queue.Reader.Count <= UdpRoomHost.MaxPendingHandshakes, "Handshake flood exceeded its bounded queue");

            // Every admission worker is waiting on a deliberately busy room.
            // Another room must still receive, ACK and execute its input before
            // the blocked actor is released.
            client.Submit(new PlayerCommand { Direction = new V2(1, 0), Split = true });
            await Until(() => client.LastAcknowledgedInputSequence > 0, client);
            Check(!holding.Release.IsSet && client.Failure is null,
                "Busy-room admission blocked the healthy room's reliable input/ACK progress");
            Console.WriteLine("UDP_HANDSHAKE_PROGRESS_CHECKS PASS closed_room_isolated duplicate_admitted_once busy_room_input_ack_progress bounded_admission_queue");

            await host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            var workers = (Task[])typeof(UdpRoomHost).GetField("handshakeLoops", Private)!.GetValue(host)!;
            Check(workers.All(worker => worker.IsCompleted) && queue.Reader.Count == 0,
                "UDP disposal left admission workers or queued hello packets alive");
            Check(peers.IsEmpty, "UDP disposal retained pending admission peers");
            holding.Release.Set();
            await holdingAttach.WaitAsync(TimeSpan.FromSeconds(2));
            Console.WriteLine("UDP_HANDSHAKE_SHUTDOWN_CHECKS PASS cancel_busy_admissions join_workers drain_queued_hellos");
        }
        finally
        {
            holding.Release.Set();
            await host.DisposeAsync();
            await registry.DisposeAsync();
            await store.DisposeAsync();
            Directory.Delete(directory, true);
        }
    }

    private static async Task CheckAdmissionBeforeAck(RoomRegistry registry, UdpRoomHost host, string key)
    {
        const string roomId = "ADMISSION-ACK";
        var room = registry.Provision(Spec(roomId));
        using var holding = new HoldingPeer();
        using var client = new RoomConnection();
        var initialAttach = room.AttachAsync(holding, new AdmissionClaims(roomId, 1, "player", 0, "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, "holding-admission"), CancellationToken.None);
        try
        {
            await holding.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var connect = client.ConnectAsync($"udp://127.0.0.1:{host.Port}", Ticket(key, roomId, "player", false),
                roomId, 1, timeout.Token);
            var peers = (ConcurrentDictionary<uint, UdpRoomHost.UdpPeer>)typeof(UdpRoomHost).GetField("peers", Private)!.GetValue(host)!;
            await Until(() => peers.Values.Any(peer => peer.Room == room), client);
            // Pump runs every 10 ms and would previously ACK the received hello
            // after 50 ms even though the room has not accepted this connection.
            await Task.Delay(150);
            Check(!connect.IsCompleted, "Transport ACK completed UDP connect before room admission");
            holding.Release.Set();
            await initialAttach.WaitAsync(TimeSpan.FromSeconds(2));
            await connect.WaitAsync(TimeSpan.FromSeconds(2));
            await Until(() => client.Scene.Ready, client);
            Check(client.Scene.SessionGeneration == 2 && client.Failure is null,
                "Admission ACK gating blocked the first accepted baseline or its commit");
            Check(client.IndependentControlsEnabled, "Admission fixture did not negotiate independent controls");
            bool processed = false;
            uint movementControl = 0;
            client.ControlSubmitted += control => { if (movementControl == 0 && control.Steering == SteeringIntent.SetDirection &&
                control.DirectionX == 32767 && control.DirectionY == 0 && !control.FeedHeld) movementControl = control.ControlSeq; };
            client.ControlProcessed += result => processed |= movementControl > 0 && result.ControlSeq == movementControl && result.Result == "processed";
            client.Submit(new PlayerCommand { Direction = new V2(1, 0) });
            await Until(() => processed, client);
            Check(movementControl > 0 && client.LastAcknowledgedControlSequence >= movementControl && client.LastSubmittedInputSequence == 0 &&
                client.LastAcknowledgedInputSequence == 0, "Admission movement polluted the split acknowledgement lane");
            Console.WriteLine("UDP_ADMISSION_ACK_CHECKS PASS pending_connect_waits actor_accepts_then_baseline_commits");
        }
        finally
        {
            holding.Release.Set();
            await initialAttach.WaitAsync(TimeSpan.FromSeconds(2));
            await registry.RemoveAsync(roomId, 1);
        }
    }

    private static RoomSpec Spec(string id) => new(id, id, 1, "free", 1, 0, 1000,
        [new MemberSpec("player", 0, "Player")]);

    private static int Connected(RoomActor room) => JsonSerializer.SerializeToElement(room.Status).GetProperty("Connected").GetInt32();

    private static string Ticket(string key, string room, string account, bool watcher)
    {
        static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var payload = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { roomId = room, roomGeneration = 1,
            accountId = account, playerSlot = watcher ? -1 : 0, role = watcher ? "watch" : "player",
            watchAccountId = watcher ? "player" : null, expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, ticketId = Guid.NewGuid().ToString("N") })));
        return payload + "." + Encode(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(payload)));
    }

    private static byte[] Hello(string room, uint connection, string ticket) => DatagramProtocol.Encode(connection,
        DatagramProtocol.FlagReliable | DatagramProtocol.FlagHandshake, 0, 0, 0,
        new Envelope { ProtocolVersion = 1, RoomId = room, RoomGeneration = 1, Hello = new RoomHello { Ticket = ticket } }.ToByteArray());

    private static async Task Until(Func<bool> condition, RoomConnection client)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed.TotalSeconds < 2)
        { client.Pump(); await Task.Delay(5); }
        Check(condition(), "UDP handshake fixture timed out: " + client.Failure);
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    private sealed class HoldingPeer : IRoomPeer, IDisposable
    {
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool SupportsLatestState => false;
        public bool SupportsCompactDeltas => false;
        public bool Send(byte[] bytes) { Entered.TrySetResult(); Release.Wait(); return true; }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
        public void Dispose() { Release.Dispose(); Lifetime.Dispose(); }
    }
}
