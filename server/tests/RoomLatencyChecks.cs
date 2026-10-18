using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

internal static class RoomLatencyChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool value, string reason)
    { if (!value) throw new InvalidOperationException(reason); }
    private static void Set(RoomConnection connection, string field, object value) =>
        typeof(RoomConnection).GetField(field, Private)!.SetValue(connection, value);
    private static T Get<T>(RoomConnection connection, string field) =>
        (T)typeof(RoomConnection).GetField(field, Private)!.GetValue(connection)!;

    public static async Task Run()
    {
        await CheckTransport(false);
        await CheckTransport(true);
        Console.WriteLine("ROOM_LATENCY_CHECKS PASS real_ws_udp send_lock_excluded pump_wait_excluded mismatched_probe_session_ignored single_pending duplicate_ignored stale_sample baseline_preserves_rtt dispose_fresh_connection");
    }

    private static async Task CheckTransport(bool udp)
    {
        uint oldProbe;
        await using (var fixture = await Fixture.Start(udp))
        {
            var connection = fixture.Connection;
            var sendLock = Get<SemaphoreSlim>(connection, "sendLock");
            await sendLock.WaitAsync();
            try
            {
                await Until(() => connection.Scene.Ready, () => connection.Pump());
                // Repeated updates while the first probe waits for the socket
                // must retain one pending probe, even when its period expires.
                await Task.Delay(120);
                int queued = Get<int>(connection, "queuedOutgoingMessages");
                for (int i = 0; i < 8; i++)
                { Set(connection, "nextRoundTripProbeAt", 0L); connection.Pump(); }
                Check(Get<int>(connection, "queuedOutgoingMessages") == queued,
                    "Blocked sender accumulated periodic probes");
                Check(!connection.HasRoundTripSample, "Unanswered probe showed a sample");
            }
            finally { sendLock.Release(); }
            var probe = await fixture.NextProbe(); oldProbe = probe.Heartbeat.ProbeId;
            long count = connection.ReceivedEnvelopes;
            var wrong = Reply(probe); wrong.SessionGeneration++;
            await fixture.Send(wrong);
            var mismatched = Reply(probe); mismatched.Heartbeat.ProbeId++;
            await fixture.Send(mismatched);
            await Until(() => connection.ReceivedEnvelopes >= count + 2);
            connection.Pump();
            Check(connection.RoundTripSampleCount == 0 && !connection.HasRoundTripSample,
                "A mismatched session or probe produced a latency sample");

            await Task.Delay(60);
            count = connection.ReceivedEnvelopes;
            await fixture.Send(Reply(probe));
            await Until(() => connection.ReceivedEnvelopes > count);
            await Task.Delay(220); // The background receiver runs; UI Pump does not.
            connection.Pump();
            Check(connection.HasRoundTripSample && connection.RoundTripSampleCount == 1,
                "Production socket heartbeat did not produce a sample");
            double measured = connection.RoundTripMillis;
            Check(measured >= 45 && measured < 200,
                $"Probe did not exclude blocked send/UI wait: {measured:F2} ms ({(udp ? "UDP" : "WS")})");
            Check(connection.RoundTripSampleAgeMillis >= 200,
                "Sample freshness started at UI Pump rather than socket arrival");
            count = connection.ReceivedEnvelopes;
            await fixture.Send(Reply(probe));
            await Until(() => connection.ReceivedEnvelopes > count); connection.Pump();
            Check(connection.RoundTripSampleCount == 1, "Duplicate echo was sampled again");

            // A replacement view in the same transport/session does not make
            // an otherwise recent RTT estimate invalid.
            count = connection.ReceivedEnvelopes;
            await fixture.Send(Baseline(2));
            await Until(() => connection.ReceivedEnvelopes > count); connection.Pump();
            Check(connection.Scene.BaselineId == 2 && connection.HasRoundTripSample,
                "Same-session replacement baseline discarded a recent RTT");
            Set(connection, "lastRoundTripReplyAt", Stopwatch.GetTimestamp() - 6 * Stopwatch.Frequency);
            Check(!connection.HasRoundTripSample && connection.RoundTripMillis == 0,
                "Expired latency remained available to the HUD");
            connection.Pump();
            Check(!connection.HasRoundTripSample && connection.RoundTripSampleCount == 1,
                "Expiry reset the cumulative sample counter or renewed a stale sample");
            connection.Dispose();
            Check(!connection.HasRoundTripSample && connection.RoundTripSampleCount == 0,
                "Disposed transport retained its RTT state");
            Console.WriteLine($"ROOM_LATENCY_{(udp ? "UDP" : "WS")} sample={measured:F2}ms send_hold=120ms pump_hold=220ms");
        }

        await using var fresh = await Fixture.Start(udp);
        await Until(() => fresh.Connection.Scene.Ready, () => fresh.Connection.Pump());
        var next = await fresh.NextProbe();
        Check(next.Heartbeat.ProbeId != oldProbe && !fresh.Connection.HasRoundTripSample,
            "Fresh connection reused the prior probe or sample");
        var stale = Reply(next); stale.Heartbeat.ProbeId = oldProbe;
        long received = fresh.Connection.ReceivedEnvelopes;
        await fresh.Send(stale);
        await Until(() => fresh.Connection.ReceivedEnvelopes > received); fresh.Connection.Pump();
        Check(fresh.Connection.RoundTripSampleCount == 0, "Prior connection's echo became a fresh sample");
        await fresh.Send(Reply(next));
        await Until(() => fresh.Connection.HasRoundTripSample, () => fresh.Connection.Pump());
        Check(fresh.Connection.RoundTripSampleCount == 1, "Fresh connection did not measure its own echo");
    }

    private static async Task Until(Func<bool> condition, Action? pump = null)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(3)) throw new TimeoutException("Room latency fixture did not advance");
            pump?.Invoke(); await Task.Delay(2);
        }
    }
    private static Envelope Header(uint baseline = 1) => new() { ProtocolVersion = 1, RoomId = "LATENCY",
        RoomGeneration = 1, SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = baseline };
    private static Envelope Reply(Envelope probe)
    { var reply = probe.Clone(); reply.Heartbeat.Reply = true; return reply; }
    private static Envelope Baseline(uint id = 1)
    {
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 0));
        var spec = new RoomSpec("LATENCY", "LATENCY", 1, "free", 1, 0, 100,
            [new MemberSpec("latency", 0, "Latency")]);
        var snapshot = SceneReplication.Capture(SceneReplication.CaptureWorld(simulation, spec), 0, null);
        var message = Header(id); message.Baseline = SceneReplication.Baseline(snapshot, simulation, 0, id); return message;
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public readonly RoomConnection Connection = new();
        private readonly ConcurrentQueue<Envelope> probes = new();
        private readonly CancellationTokenSource stop = new();
        private readonly SemaphoreSlim sendLock = new(1, 1);
        private readonly object channelGate = new();
        private HttpListener? listener;
        private WebSocket? socket;
        private UdpClient? udp;
        private IPEndPoint? clientEndpoint;
        private DatagramReliableChannel? channel;
        private Task worker = Task.CompletedTask;
        private Exception? failure;
        private static long Now => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);

        public static async Task<Fixture> Start(bool useUdp)
        {
            var fixture = new Fixture();
            try
            {
                Task connecting;
                if (useUdp)
                {
                    fixture.udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                    fixture.worker = fixture.ReceiveUdp();
                    connecting = fixture.Connection.ConnectAsync($"udp://127.0.0.1:{((IPEndPoint)fixture.udp.Client.LocalEndPoint!).Port}",
                        "fixture-ticket", "LATENCY", 1, fixture.stop.Token);
                }
                else
                {
                    using var reservation = new TcpListener(IPAddress.Loopback, 0); reservation.Start();
                    int port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
                    fixture.listener = new HttpListener(); fixture.listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                    fixture.listener.Start();
                    var accepting = fixture.listener.GetContextAsync();
                    connecting = fixture.Connection.ConnectAsync($"ws://127.0.0.1:{port}/", "fixture-ticket", "LATENCY", 1, fixture.stop.Token);
                    var context = await accepting.WaitAsync(TimeSpan.FromSeconds(3));
                    fixture.socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
                    fixture.worker = fixture.ReceiveWebSocket();
                    await fixture.Send(Baseline());
                }
                await connecting.WaitAsync(TimeSpan.FromSeconds(3));
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }

        public async Task<Envelope> NextProbe()
        {
            await Until(() => !probes.IsEmpty || failure != null);
            if (failure != null) throw new InvalidOperationException("Room latency server failed", failure);
            Check(probes.TryDequeue(out var result), "Room latency probe disappeared"); return result!;
        }
        private void Received(Envelope message)
        { if (message.Heartbeat != null && !message.Heartbeat.Reply) probes.Enqueue(message); }

        public async Task Send(Envelope message)
        {
            byte[] bytes = message.ToByteArray();
            await sendLock.WaitAsync(stop.Token);
            try
            {
                if (socket != null)
                    await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Binary, true, stop.Token);
                else
                {
                    var packets = new List<byte[]>();
                    lock (channelGate) channel!.SendMessage(bytes, Now, packets);
                    foreach (var packet in packets) await udp!.SendAsync(packet, clientEndpoint!, stop.Token);
                }
            }
            finally { sendLock.Release(); }
        }

        private async Task ReceiveWebSocket()
        {
            try
            {
                var buffer = new byte[8192]; using var stream = new MemoryStream();
                while (!stop.IsCancellationRequested)
                {
                    stream.SetLength(0); WebSocketReceiveResult result;
                    do
                    {
                        result = await socket!.ReceiveAsync(new ArraySegment<byte>(buffer), stop.Token);
                        if (result.MessageType == WebSocketMessageType.Close) return;
                        stream.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);
                    Received(Envelope.Parser.ParseFrom(stream.ToArray()));
                }
            }
            catch (Exception error) when (stop.IsCancellationRequested || error is WebSocketException or ObjectDisposedException)
            { if (!stop.IsCancellationRequested) failure = error; }
        }
        private async Task ReceiveUdp()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var received = await udp!.ReceiveAsync(stop.Token);
                    Check(DatagramProtocol.TryDecode(received.Buffer, out var packet), "Probe UDP packet failed validation");
                    bool hello = channel == null;
                    clientEndpoint = received.RemoteEndPoint;
                    List<byte[]> delivered;
                    lock (channelGate)
                    {
                        channel ??= new DatagramReliableChannel(packet.ConnectionId);
                        delivered = channel.Receive(packet, Now);
                    }
                    foreach (var bytes in delivered) if (bytes.Length != 0) Received(Envelope.Parser.ParseFrom(bytes));
                    if ((packet.Flags & DatagramProtocol.FlagReliable) != 0)
                    {
                        byte[] ack;
                        lock (channelGate) ack = channel.Send([], (byte)(DatagramProtocol.FlagAckOnly |
                            (hello ? DatagramProtocol.FlagHandshakeAck : 0)), Now);
                        await sendLock.WaitAsync(stop.Token);
                        try { await udp.SendAsync(ack, clientEndpoint, stop.Token); }
                        finally { sendLock.Release(); }
                    }
                    if (hello) await Send(Baseline());
                }
            }
            catch (Exception error) when (stop.IsCancellationRequested || error is SocketException or ObjectDisposedException)
            { if (!stop.IsCancellationRequested) failure = error; }
        }

        public async ValueTask DisposeAsync()
        {
            Connection.Dispose(); stop.Cancel(); socket?.Abort(); socket?.Dispose(); udp?.Dispose(); listener?.Close();
            try { await worker.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (OperationCanceledException) { }
            stop.Dispose(); sendLock.Dispose();
        }
    }
}
