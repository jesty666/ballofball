using System.Diagnostics;
using System.Net.WebSockets;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Channels;
using Ball.Network.V1;
using Ball.Domain;
using Ball.Network;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class PeerSendSchedulingChecks
{
    private static void Check(bool condition, string reason)
    { if (!condition) throw new InvalidOperationException(reason); }

    public static async Task Run()
    {
        await CheckOrderAndFairness();
        await CheckIdleWake();
        await CheckLimitsAndCancellation();
        await CheckStopRace();
        await CheckActorResultLanes(false);
        await CheckActorResultLanes(true);
        await CheckRealWebSocketBacklog();
        Console.WriteLine("PEER_SEND_SCHEDULING PASS priority_fifo scene_fifo eight_result_burst idle_wake limits cancellation stop_race initial_baseline resync duplicate_result");
    }

    private static byte[] Message(int id, int size = 8)
    { var bytes = new byte[size]; BitConverter.TryWriteBytes(bytes, id); return bytes; }

    private static int RetainedBytes(Peer peer) =>
        (int)typeof(Peer).GetField("queuedBytes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(peer)!;

    private static async Task CheckOrderAndFairness()
    {
        using var socket = new ControlledSocket(holdFirst: true);
        var peer = new Peer(socket);
        Check(peer.Send(Message(0)), "Initial scene enqueue failed");
        var sender = peer.RunSendAsync();
        try
        {
            await socket.FirstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            for (int id = 1; id <= 16; id++) Check(peer.Send(Message(id)), "Scene backlog enqueue failed");
            for (int id = 101; id <= 110; id++) Check(peer.SendPriority(Message(id)), "Result enqueue failed");
            socket.ReleaseFirst.TrySetResult();
            var actual = new List<int>();
            for (int i = 0; i < 27; i++) actual.Add(BitConverter.ToInt32(await socket.Read()));
            var expected = new[] { 0 }.Concat(Enumerable.Range(101, 8)).Concat(new[] { 1, 109, 110 })
                .Concat(Enumerable.Range(2, 15));
            Check(actual.SequenceEqual(expected), "Priority burst changed FIFO order or starved scene messages");
            Check(RetainedBytes(peer) == 0, "Successful sends retained queue byte budget");
        }
        finally { peer.Stop("fixture_complete"); await sender; peer.Lifetime.Dispose(); }
    }

    private static async Task CheckIdleWake()
    {
        using var socket = new ControlledSocket();
        var peer = new Peer(socket);
        var sender = peer.RunSendAsync();
        try
        {
            for (int id = 0; id < 16; id++)
            {
                Check(peer.SendPriority(Message(id)), "Idle priority enqueue failed");
                Check(BitConverter.ToInt32(await socket.Read()) == id, "Idle sender missed a wake or duplicated a result");
            }
            Check(peer.Send(Message(16)), "Idle normal enqueue failed");
            Check(BitConverter.ToInt32(await socket.Read()) == 16, "Normal lane failed to wake after priority-only traffic");
        }
        finally { peer.Stop("fixture_complete"); await sender; peer.Lifetime.Dispose(); }
    }

    private static async Task CheckLimitsAndCancellation()
    {
        foreach (string limit in new[] { "priority", "normal", "bytes", "oversize" })
        {
            using var socket = new ControlledSocket();
            var peer = new Peer(socket);
            if (limit == "oversize")
            {
                Check(!peer.Send(Message(1, Peer.MaxEnvelopeBytes + 1)), "Oversize message accepted");
                Check(peer.CloseReason == null, "Oversize send changed caller-owned stop policy");
                peer.Stop("oversize_fixture");
            }
            else
            {
                int count = limit == "priority" ? 32 : limit == "normal" ? 128 : 16;
                for (int i = 0; i < count; i++) Check(limit == "priority" ? peer.SendPriority(Message(i)) :
                    peer.Send(Message(i, limit == "bytes" ? Peer.MaxEnvelopeBytes : 8)), "Queue stopped below configured limit");
                Check(!(limit == "priority" ? peer.SendPriority(Message(999)) : limit == "normal" ?
                    peer.Send(Message(999)) : peer.SendPriority(Message(999))), "Full queue accepted more data");
                Check(peer.CloseReason == "send_queue_limit", "Queue overflow close reason changed");
            }
            await peer.RunSendAsync();
            Check(RetainedBytes(peer) == 0 && !peer.Send(Message(9)) && !peer.SendPriority(Message(10)),
                "Stopped sender retained buffers or accepted new messages");
            peer.Lifetime.Dispose();
        }
        using var blocked = new ControlledSocket(holdFirst: true);
        var cancelled = new Peer(blocked);
        Check(cancelled.Send(Message(1)), "Blocked-send fixture enqueue failed");
        var task = cancelled.RunSendAsync();
        await blocked.FirstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Check(cancelled.SendPriority(Message(2)) && cancelled.Send(Message(3)), "Cancellation fixture backlog failed");
        cancelled.Stop("fixture_cancelled");
        await task.WaitAsync(TimeSpan.FromSeconds(2));
        Check(cancelled.CloseReason == "fixture_cancelled" && RetainedBytes(cancelled) == 0,
            "Cancelling in-flight send corrupted byte budget or close reason");
        cancelled.Lifetime.Dispose();

        using var failing = new ControlledSocket(failSend: true);
        var failed = new Peer(failing);
        Check(failed.SendPriority(Message(1)) && failed.Send(Message(2)), "Failure fixture enqueue failed");
        await failed.RunSendAsync();
        Check(failed.CloseReason == "send_failed" && RetainedBytes(failed) == 0, "Socket failure retained queued data");
        failed.Lifetime.Dispose();

        using var stalled = new ControlledSocket(holdFirst: true);
        var timedOut = new Peer(stalled);
        Check(timedOut.Send(Message(1)) && timedOut.SendPriority(Message(2)), "Timeout fixture enqueue failed");
        var timedSender = timedOut.RunSendAsync();
        await stalled.FirstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await timedSender.WaitAsync(TimeSpan.FromSeconds(7));
        Check(timedOut.CloseReason == "send_failed" && RetainedBytes(timedOut) == 0,
            "Stalled socket did not enforce its send timeout and release queued data");
        timedOut.Lifetime.Dispose();
    }

    private static async Task CheckStopRace()
    {
        for (int repeat = 0; repeat < 100; repeat++)
        {
            using var socket = new ControlledSocket();
            var peer = new Peer(socket);
            var sender = peer.RunSendAsync();
            await Task.WhenAll(Task.Run(() => {
                for (int i = 0; i < 24; i++) peer.SendPriority(Message(i));
            }), Task.Run(() => {
                for (int i = 0; i < 24; i++) peer.Send(Message(i));
            }), Task.Run(() => peer.Stop("race_stop")));
            await sender.WaitAsync(TimeSpan.FromSeconds(2));
            Check(RetainedBytes(peer) == 0 && !peer.SendPriority(Message(100)), "Stop/enqueue race corrupted sender lifetime");
            peer.Lifetime.Dispose();
        }
    }

    private static async Task CheckActorResultLanes(bool earlyInput)
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        using var peer = new RecordingPeer();
        await using var actor = new RoomActor(new RoomSpec("LANE", "LANE", 1, "free", 1, 0, 2000,
            [new MemberSpec("lane", 0, "Lane")]), logs.CreateLogger("result-lanes"));
        Check(await actor.AttachAsync(peer, new AdmissionClaims("LANE", 1, "lane", 0, "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, Guid.NewGuid().ToString()), CancellationToken.None), "Lane attach failed");
        var baseline = (await peer.Wait(message => message.Baseline != null)).Message;
        Envelope Wrap(Envelope header) => new() { ProtocolVersion = 1, RoomId = "LANE", RoomGeneration = 1,
            SessionGeneration = header.SessionGeneration, SubscriptionGeneration = header.SubscriptionGeneration,
            BaselineId = header.BaselineId };
        uint sequence = 1;
        void Input(Envelope header, uint seq)
        {
            var input = Wrap(header); input.Input = new InputFrame { InputSeq = seq, Steering = SteeringIntent.Stop };
            Check(actor.Receive(peer.Id, input), "Actor input mailbox full");
        }
        if (earlyInput)
        {
            Input(baseline, sequence++);
            var rejected = await peer.Wait(message => message.InputResult != null);
            Check(!rejected.Priority && rejected.Message.InputResult.Result == "resync_rejected", "Pre-baseline rejection overtook the initial baseline");
        }
        var committed = Wrap(baseline); committed.Committed = new StateCommitted {
            StateId = baseline.Baseline.StateId, StateSha256 = baseline.Baseline.StateSha256 };
        Check(actor.Receive(peer.Id, committed), "Initial commit mailbox full");
        Input(baseline, sequence);
        var first = await peer.Wait(message => message.InputResult?.InputSeq == sequence);
        Check(first.Priority == !earlyInput && first.Message.InputResult.Result == "processed", "Committed result used the wrong lane");
        Input(baseline, sequence);
        var duplicate = await peer.Wait(message => message.InputResult?.InputSeq == sequence);
        Check(duplicate.Priority == first.Priority && duplicate.Message.InputResult.Equals(first.Message.InputResult),
            "Cached result changed lane or executed again");
        var refresh = Wrap(baseline); refresh.Resync = new ResyncRequest { Reason = "result_lane_fixture" };
        Check(actor.Receive(peer.Id, refresh), "Refresh mailbox full");
        var replacement = await peer.Wait(message => message.BaselineId > baseline.BaselineId && message.Baseline != null);
        Input(baseline, ++sequence);
        var during = await peer.Wait(message => message.InputResult?.InputSeq == sequence);
        Check(during.Priority == !earlyInput && during.Message.InputResult.Result == "processed",
            "Replacement baseline suppressed control or changed result lane");
        Check(replacement.Message.BaselineId > baseline.BaselineId && peer.CloseReason == null, "Result lane fixture disconnected");
    }

    private static async Task CheckRealWebSocketBacklog()
    {
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start(); int port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        using var client = new RoomConnection();
        var accepted = listener.GetContextAsync();
        var connecting = client.ConnectAsync($"ws://127.0.0.1:{port}/", "fixture", "WIRE", 1, CancellationToken.None);
        var context = await accepted.WaitAsync(TimeSpan.FromSeconds(3));
        var upgrade = await context.AcceptWebSocketAsync(null);
        using var socket = new ControlledSocket(holdFirst: true, inner: upgrade.WebSocket, holdOrdinal: 2);
        var peer = new Peer(socket);
        await connecting;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var hello = Envelope.Parser.ParseFrom((await peer.ReceiveAsync(deadline.Token))!);
        Check(hello.Hello?.Ticket == "fixture", "Real WebSocket hello was not received");
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 0, playerStartMass: 2000));
        var spec = new RoomSpec("WIRE", "WIRE", 1, "free", 1, 0, 2000, [new MemberSpec("wire", 0, "Wire")]);
        var view = SceneReplication.Capture(SceneReplication.CaptureWorld(simulation, spec), 0, null);
        Envelope Wrap(uint baseline) => new() { ProtocolVersion = 1, RoomId = "WIRE", RoomGeneration = 1,
            SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = baseline };
        var initial = Wrap(1); initial.Baseline = SceneReplication.Baseline(view, simulation, 0, 1);
        Check(peer.Send(initial.ToByteArray()), "Initial wire baseline failed");
        var sender = peer.RunSendAsync();
        var errors = new List<string>(); var results = new List<uint>();
        client.ProtocolError += errors.Add;
        client.InputProcessed += result => results.Add(result.InputSeq);
        async Task PumpUntil(Func<bool> predicate)
        {
            var until = Stopwatch.StartNew();
            while (!predicate())
            {
                client.Pump();
                Check(errors.Count == 0 && client.IsConnected, "Wire fixture disconnected: " + string.Join(',', errors));
                if (until.Elapsed > TimeSpan.FromSeconds(3)) throw new InvalidOperationException("Wire fixture pump timed out");
                await Task.Delay(2);
            }
        }
        async Task<Envelope> ReceiveInput()
        {
            while (true)
            {
                var envelope = Envelope.Parser.ParseFrom((await peer.ReceiveAsync(deadline.Token))!);
                if (envelope.Input != null) return envelope;
            }
        }
        try
        {
            await PumpUntil(() => client.Scene.Ready);
            client.Submit(new PlayerCommand { Direction = new V2(1, 0), Split = true, Feed = true });
            client.Pump();
            var input = await ReceiveInput();
            var crowded = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 10000, playerStartMass: 2000));
            var world = SceneReplication.CaptureWorld(crowded, spec);
            world.Views[0] = new ViewRect { MaxX = 250 * 1024, MaxY = 250 * 1024 };
            var replacement = SceneReplication.Baseline(SceneReplication.Capture(world, 0, null), crowded, 0, 2).ToByteArray();
            const int chunkBytes = 32 * 1024;
            int chunks = (replacement.Length + chunkBytes - 1) / chunkBytes;
            Check(chunks > 2, "Wire baseline fixture is too small to exercise chunk backlog");
            var begin = Wrap(2); begin.BaselineBegin = new BaselineBegin { StateId = 2, ChunkCount = (uint)chunks,
                TotalBytes = (uint)replacement.Length, PayloadSha256 = ByteString.CopyFrom(SHA256.HashData(replacement)) };
            Check(peer.Send(begin.ToByteArray()), "Wire baseline begin enqueue failed");
            await socket.FirstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            for (int index = 0; index < chunks; index++)
            {
                var chunk = Wrap(2); chunk.BaselineChunk = new BaselineChunk { StateId = 2, Index = (uint)index,
                    Payload = ByteString.CopyFrom(replacement, index * chunkBytes, Math.Min(chunkBytes, replacement.Length - index * chunkBytes)) };
                Check(peer.Send(chunk.ToByteArray()), "Wire baseline chunk enqueue failed");
            }
            var result = Wrap(2); result.InputResult = new InputResult { InputSeq = input.Input.InputSeq,
                SplitActionSeq = input.Input.SplitActionSeq, Result = "processed", AppliedTick = 1 };
            Check(peer.SendPriority(result.ToByteArray()), "Wire result enqueue failed");
            var timer = Stopwatch.StartNew();
            socket.ReleaseFirst.TrySetResult();
            await PumpUntil(() => results.Count == 1 && client.Scene.BaselineId == 2);
            var frames = new List<Envelope>();
            // The capture records actual completed production socket sends.
            for (int i = 0; i < 3 + chunks; i++) frames.Add(Envelope.Parser.ParseFrom(await socket.Read()));
            Check(frames[1].BaselineBegin != null && frames[2].InputResult?.InputSeq == input.Input.InputSeq &&
                frames.Skip(3).Select(frame => frame.BaselineChunk.Index).SequenceEqual(Enumerable.Range(0, chunks).Select(index => (uint)index)),
                "Result did not bypass replacement chunks or changed chunk order on the real WebSocket");
            Check(client.InFlightInputCount == 0 && client.LastAcknowledgedInputSequence == input.Input.InputSeq,
                "Client lost the result arriving before its baseline");
            client.Submit(new PlayerCommand { Direction = new V2(0, 1), Split = true }); client.Pump();
            var next = await ReceiveInput();
            Check(next.Input.InputSeq == input.Input.InputSeq + 1 && next.Input.SplitActionSeq == input.Input.SplitActionSeq + 1,
                "Client could not continue sequential actions after replacement baseline");
            var nextResult = Wrap(2); nextResult.InputResult = new InputResult { InputSeq = next.Input.InputSeq,
                SplitActionSeq = next.Input.SplitActionSeq, Result = "processed", AppliedTick = 2 };
            Check(peer.SendPriority(nextResult.ToByteArray()), "Continued result enqueue failed");
            await PumpUntil(() => results.Count == 2);
            Check(results.SequenceEqual(new[] { input.Input.InputSeq, next.Input.InputSeq }), "Real wire results arrived out of order");
            Console.WriteLine($"PEER_SEND_WIRE PASS result_during_replacement_chunks sequential_split_feed results={results.Count} chunks={chunks} baseline_bytes={replacement.Length} release_to_commit_ms={timer.Elapsed.TotalMilliseconds:F2}");
        }
        finally { peer.Stop("wire_complete"); await sender; peer.Lifetime.Dispose(); upgrade.WebSocket.Dispose(); }
    }

    private sealed class RecordingPeer : IRoomPeer, IDisposable
    {
        private readonly Channel<(Envelope Message, bool Priority)> messages = Channel.CreateUnbounded<(Envelope, bool)>();
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool SupportsLatestState => false;
        public bool SupportsCompactDeltas => true;
        public bool Send(byte[] bytes) => messages.Writer.TryWrite((Envelope.Parser.ParseFrom(bytes), false));
        public bool SendPriority(byte[] bytes) => messages.Writer.TryWrite((Envelope.Parser.ParseFrom(bytes), true));
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
        public async Task<(Envelope Message, bool Priority)> Wait(Func<Envelope, bool> predicate)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (true)
            {
                var item = await messages.Reader.ReadAsync(deadline.Token);
                if (predicate(item.Message)) return item;
            }
        }
        public void Dispose() => Lifetime.Dispose();
    }

    private sealed class ControlledSocket(bool holdFirst = false, bool failSend = false, WebSocket? inner = null, int holdOrdinal = 1) : WebSocket
    {
        private readonly Channel<byte[]> sent = Channel.CreateUnbounded<byte[]>();
        private int sends;
        public TaskCompletionSource FirstEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseFirst { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override string? SubProtocol => null;
        public override WebSocketState State => WebSocketState.Open;
        public async Task<byte[]> Read()
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            return await sent.Reader.ReadAsync(deadline.Token);
        }
        public override async Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken cancellation)
        {
            if (Interlocked.Increment(ref sends) == holdOrdinal)
            {
                FirstEntered.TrySetResult();
                if (holdFirst) await ReleaseFirst.Task.WaitAsync(cancellation);
            }
            cancellation.ThrowIfCancellationRequested();
            if (failSend) throw new WebSocketException("fixture_failure");
            Check(type == WebSocketMessageType.Binary && end, "Sender changed binary envelope framing");
            if (inner != null) await inner.SendAsync(buffer, type, end, cancellation);
            sent.Writer.TryWrite(buffer.AsSpan().ToArray());
        }
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellation) =>
            inner?.ReceiveAsync(buffer, cancellation) ?? throw new NotSupportedException();
        public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken cancellation) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken cancellation) => Task.CompletedTask;
        public override void Abort() { }
        public override void Dispose() { }
    }
}
