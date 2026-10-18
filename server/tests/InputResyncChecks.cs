using System.Collections.Concurrent;
using System.Diagnostics;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class InputResyncChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    public static async Task Run()
    {
        await RunMode(false);
        await RunMode(true);
        await CheckExpiry();
    }

    private static async Task CheckExpiry()
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        using var peer = new TestPeer(true);
        await using var actor = new RoomActor(new RoomSpec("EXPIRY", "EXPIRY", 1, "free", 1, 0, 2000,
            [new MemberSpec("expiry", 0, "Expiry")]), logs.CreateLogger("input-expiry"));
        Check(await actor.AttachAsync(peer, new AdmissionClaims("EXPIRY", 1, "expiry", 0, "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, "expiry"), CancellationToken.None), "Expiry attach failed");
        var baseline = await peer.WaitFor(message => message.Baseline != null);
        Envelope Wrap(Envelope header) => new() { ProtocolVersion = 1, RoomId = "EXPIRY", RoomGeneration = 1,
            SessionGeneration = header.SessionGeneration, SubscriptionGeneration = header.SubscriptionGeneration,
            BaselineId = header.BaselineId };
        var ack = Wrap(baseline); ack.Committed = new StateCommitted {
            StateId = baseline.Baseline.StateId, StateSha256 = baseline.Baseline.StateSha256 };
        Check(actor.Receive(peer.Id, ack), "Expiry ACK mailbox full");
        var input = Wrap(baseline); input.Input = new InputFrame { InputSeq = 1, Steering = SteeringIntent.SetDirection,
            DirectionX = 32767, FeedHeld = true };
        Check(actor.Receive(peer.Id, input), "Expiry input mailbox full");
        await peer.WaitFor(message => message.InputResult?.InputSeq == 1);
        var refresh = Wrap(baseline); refresh.Resync = new ResyncRequest { Reason = "expiry_fixture" };
        Check(actor.Receive(peer.Id, refresh), "Expiry refresh mailbox full");
        var replacement = await peer.WaitFor(message => message.BaselineId > baseline.BaselineId && message.Baseline != null);
        await Task.Delay(3250);
        refresh = Wrap(replacement); refresh.Resync = new ResyncRequest { Reason = "expired_capture" };
        Check(actor.Receive(peer.Id, refresh), "Expired capture mailbox full");
        var stopped = await peer.WaitFor(message => message.BaselineId > replacement.BaselineId && message.Baseline != null);
        await Task.Delay(280);
        refresh = Wrap(stopped); refresh.Resync = new ResyncRequest { Reason = "stopped_capture" };
        Check(actor.Receive(peer.Id, refresh), "Stopped capture mailbox full");
        var still = await peer.WaitFor(message => message.BaselineId > stopped.BaselineId && message.Baseline != null);
        var stoppedBody = stopped.Baseline.Entities.Single(entity => entity.Kind == EntityKind.Body);
        var stillBody = still.Baseline.Entities.Single(entity => entity.Kind == EntityKind.Body);
        Check(stoppedBody.X == stillBody.X && stoppedBody.Y == stillBody.Y && stoppedBody.Mass == stillBody.Mass &&
            still.Baseline.Entities.Count(entity => entity.Kind == EntityKind.Feed) <=
                stopped.Baseline.Entities.Count(entity => entity.Kind == EntityKind.Feed),
            "Expired held movement/feed resumed when baseline refresh renewed activity");
        Check(peer.CloseReason == null, "Expiry fixture connection closed unexpectedly");
        Console.WriteLine("INPUT_RESYNC_EXPIRY PASS inactivity_three_seconds clears_held_move_feed no_refresh_replay");
    }

    private static async Task RunMode(bool latest)
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        using var peer = new TestPeer(latest);
        using var replacement = new TestPeer(latest);
        using var watcher = new TestPeer(latest);
        await using var actor = new RoomActor(new RoomSpec("RESYNC", "RESYNC", 1, "free", 1, 0, 2000,
            [new MemberSpec("player", 0, "Resync")]), logs.CreateLogger("input-resync"));
        AdmissionClaims Claims(string ticket, string role = "player") => new("RESYNC", 1,
            role == "player" ? "player" : "watcher", role == "player" ? 0 : -1, role,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, ticket,role=="watch"?"player":null);
        Check(await actor.AttachAsync(peer, Claims("first"), CancellationToken.None), "Resync attach failed");
        var initial = await peer.WaitFor(message => message.Baseline != null);
        Envelope Wrap(Envelope header) => new() { ProtocolVersion = 1, RoomId = "RESYNC", RoomGeneration = 1,
            SessionGeneration = header.SessionGeneration, SubscriptionGeneration = header.SubscriptionGeneration,
            BaselineId = header.BaselineId };
        void Send(TestPeer target, Envelope message)
        { Check(actor.Receive(target.Id, message), "Resync mailbox full"); }
        void Commit(TestPeer target, Envelope baseline)
        {
            var message = Wrap(baseline);
            message.Committed = new StateCommitted { StateId = baseline.Baseline.StateId, StateSha256 = baseline.Baseline.StateSha256 };
            Send(target, message);
        }
        Envelope Input(Envelope header, uint sequence, SteeringIntent steering, uint split = 0, bool feed = false)
        {
            var message = Wrap(header);
            message.Input = new InputFrame { InputSeq = sequence, Steering = steering,
                DirectionX = steering == SteeringIntent.SetDirection ? 32767 : 0,
                SplitActionSeq = split, FeedHeld = feed, TargetRelativeFeed = feed };
            return message;
        }
        Envelope Refresh(Envelope header)
        {
            var message = Wrap(header); message.Resync = new ResyncRequest { Reason = "fixture" }; return message;
        }
        async Task<Envelope> Result(TestPeer target, uint sequence) =>
            await target.WaitFor(message => message.InputResult?.InputSeq == sequence);

        Commit(peer, initial);
        Send(peer, Input(initial, 1, SteeringIntent.SetDirection, feed: true));
        Check((await Result(peer, 1)).InputResult.Result == "processed", "Initial movement did not execute");
        Send(peer, Refresh(initial));
        var heldBaseline = await peer.WaitFor(message => message.BaselineId > initial.BaselineId && message.Baseline != null);
        await Task.Delay(240);
        Send(peer, Refresh(heldBaseline));
        var continued = await peer.WaitFor(message => message.BaselineId > heldBaseline.BaselineId && message.Baseline != null);
        var heldBody = heldBaseline.Baseline.Entities.Single(entity => entity.Kind == EntityKind.Body);
        var continuedBody = continued.Baseline.Entities.Single(entity => entity.Kind == EntityKind.Body);
        Check(continuedBody.X > heldBody.X && continuedBody.Mass < heldBody.Mass &&
            continued.Baseline.Entities.Count(entity => entity.Kind == EntityKind.Feed) >
                heldBaseline.Baseline.Entities.Count(entity => entity.Kind == EntityKind.Feed),
            "Baseline refresh interrupted held movement/feed before replacement ACK");

        Send(peer, Input(initial, 2, SteeringIntent.Stop));
        var stopped = (await Result(peer, 2)).InputResult;
        Check(stopped.Result == "processed" && stopped.AppliedTick > continued.ServerTick,
            "Old-baseline Stop/feed release was rejected during replacement");
        // Keep the second replacement unacknowledged, and put one split on
        // each side of another refresh before the authority takes its input.
        await Task.Delay(240);
        var firstSplit = Input(initial, 3, SteeringIntent.SetDirection, 1, feed: true);
        Send(peer, firstSplit);
        Send(peer, Refresh(continued));
        Send(peer, Input(initial, 4, SteeringIntent.KeepDirection, 2, feed: true));
        var splitBaseline = await peer.WaitFor(message => message.BaselineId > continued.BaselineId && message.Baseline != null);
        var splitOne = (await Result(peer, 3)).InputResult;
        var splitTwo = (await Result(peer, 4)).InputResult;
        Check(splitOne.Result == "processed" && splitTwo.Result == "processed" &&
            splitTwo.AppliedTick == splitOne.AppliedTick + 1,
            "Queued/in-flight splits were lost or reordered across baseline refresh");
        Send(peer, Input(splitBaseline, 5, SteeringIntent.Stop, 2));
        Check((await Result(peer, 5)).InputResult.Result == "processed", "Replacement-baseline Stop was rejected");
        Send(peer, firstSplit.Clone());
        Check((await Result(peer, 3)).InputResult.Equals(splitOne), "Split duplicate did not replay its original result");
        await Task.Delay(240);
        Send(peer, Refresh(splitBaseline));
        var final = await peer.WaitFor(message => message.BaselineId > splitBaseline.BaselineId && message.Baseline != null);
        Check(final.Baseline.Entities.Count(entity => entity.Kind == EntityKind.Body) == 4,
            "Split execution count differs from four bodies after two distinct actions");
        Commit(peer, final);
        await peer.WaitFor(message => message.Delta != null && message.BaselineId == final.BaselineId);
        Check(peer.CloseReason == null, "Resync closed established peer");

        Check(await actor.AttachAsync(replacement, Claims("replacement"), CancellationToken.None), "Replacement attach failed");
        var fresh = await replacement.WaitFor(message => message.Baseline != null);
        Check(fresh.SessionGeneration == initial.SessionGeneration + 1 && peer.CloseReason == "replaced_session",
            "Reconnect did not retire the old session");
        Send(peer, Input(final, 6, SteeringIntent.SetDirection, 3));
        Send(replacement, Input(fresh, 1, SteeringIntent.SetDirection, 1, feed: true));
        var early = (await Result(replacement, 1)).InputResult;
        Check(early.Result == "resync_rejected" && early.AppliedTick == 0, "Fresh session bypassed initial baseline gate");
        Commit(replacement, fresh);
        Send(replacement, Input(fresh, 2, SteeringIntent.Stop, 1));
        Check((await Result(replacement, 2)).InputResult.Result == "processed", "Fresh committed session could not control player");
        var freshDelta = await replacement.WaitFor(message => message.Delta != null);
        var scene = new Ball.Network.ReplicatedScene { AllowLatestState = latest };
        scene.Apply(fresh); scene.Apply(freshDelta);
        Check(scene.Bodies.Count(body => body.Active) == 4, "Old or initial-rejected split replayed after reconnect");

        Check(await actor.AttachAsync(watcher, Claims("watcher", "watch"), CancellationToken.None), "Watcher attach failed");
        var watchBaseline = await watcher.WaitFor(message => message.Baseline != null);
        Commit(watcher, watchBaseline);
        Send(watcher, Input(watchBaseline, 1, SteeringIntent.Stop, 1));
        Check((await watcher.WaitFor(message => message.Error?.Code == "spectator_input")).Error.Code == "spectator_input",
            "Watcher acquired player input authority");
        var wrongSession = Input(fresh, 3, SteeringIntent.Stop, 1); wrongSession.SessionGeneration = initial.SessionGeneration;
        Send(replacement, wrongSession);
        await replacement.WaitStopped();
        Check(replacement.CloseReason == "wrong_session", "Old-session input was accepted on replacement connection");
        Console.WriteLine("INPUT_RESYNC_CHECKS PASS latest=" + latest +
            " held_move_feed stop_release pending_inflight_split_order duplicate_once repeated_refresh initial_gate reconnect_isolation spectator_gate");
    }

    private sealed class TestPeer(bool latest) : IRoomPeer, IDisposable
    {
        private readonly ConcurrentQueue<Envelope> outgoing = new();
        private readonly List<Envelope> waiting = new();
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public bool SupportsLatestState => latest;
        public bool SupportsCompactDeltas => true;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool Send(byte[] bytes) { outgoing.Enqueue(Envelope.Parser.ParseFrom(bytes)); return true; }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
        public async Task<Envelope> WaitFor(Func<Envelope, bool> predicate)
        {
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed.TotalSeconds < 2)
            {
                while (outgoing.TryDequeue(out var message)) waiting.Add(message);
                int index = waiting.FindIndex(message => predicate(message));
                if (index >= 0) { var found = waiting[index]; waiting.RemoveAt(index); return found; }
                await Task.Delay(2);
            }
            throw new TimeoutException("Input resync response missing: close=" + CloseReason);
        }
        public async Task WaitStopped()
        {
            var deadline = Stopwatch.StartNew();
            while (CloseReason == null && deadline.Elapsed.TotalSeconds < 2) await Task.Delay(2);
            Check(CloseReason != null, "Wrong-session peer did not stop");
        }
        public void Dispose() => Lifetime.Dispose();
    }
}
