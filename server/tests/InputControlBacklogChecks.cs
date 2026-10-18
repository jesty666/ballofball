using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Ball.Domain;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

// The pre-fix combined-input reproduction and its 120ms failure are retained in
// work/input-control-backlog-before-20261015.log. This tests the negotiated lane.
internal static class InputControlBacklogChecks
{
    private sealed record Applied(InputResult Result, PlayerCommand Command, MatchSimulationCheckpoint State);
    private sealed record ControlApplied(ControlResult Result, PlayerCommand Command, MatchSimulationCheckpoint State);

    public static async Task Run()
    {
        await InitialControlCommitChecks.Run();
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        using var peer = new ProbePeer();
        await using var actor = new RoomActor(new RoomSpec("CONTROL-BACKLOG", "CONTROL-BACKLOG", 1, "free", 1, 0, 4000,
            [new MemberSpec("backlog-player", 0, "Backlog")], false, 4242), logs.CreateLogger("control-backlog"));
        peer.Actor = actor;
        Check(await actor.AttachAsync(peer, new AdmissionClaims(actor.Spec.RoomId, 1, "backlog-player", 0, "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30, "control-backlog-ticket"), CancellationToken.None), "Attach failed");
        var baseline = await peer.WaitFor(message => message.Baseline is not null);
        Check(baseline.Baseline.IndependentControls, "Baseline did not negotiate controls");
        Envelope Wrap() => new() { ProtocolVersion = 1, RoomId = actor.Spec.RoomId, RoomGeneration = 1,
            SessionGeneration = baseline.SessionGeneration, SubscriptionGeneration = baseline.SubscriptionGeneration,
            BaselineId = baseline.BaselineId };
        // Initial commit must be processed before this sample; samples arriving
        // before it are terminally rejected and periodically reasserted by clients.
        await Until(() => actor.CurrentTick > baseline.ServerTick+1, "initial commit");
        var warmup = Wrap(); warmup.Control = new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection, DirectionX = 32767, FeedHeld = true };
        Check(actor.Receive(peer.Id, warmup), "Warmup inbox full");
        try
        {
            // Send() pauses the actor after this real movement tick. All four
            // following actions therefore enter the same actor mailbox batch,
            // eliminating a timer-boundary race from the reproduction.
            await peer.WarmupApplied.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var directions = new[] { (32767, 0), (0, 32767), (-32767, 0) };
            for (var index = 0; index < directions.Length; index++)
            {
                var split = Wrap(); split.Split = new SplitFrame { ActionSeq = (uint)index+1,
                    DirectionX = directions[index].Item1, DirectionY = directions[index].Item2 };
                Check(actor.Receive(peer.Id, split), "Split mailbox full");
            }
            // Flood enough coalescible controls to overflow the old 256-item
            // mailbox. Their storage must remain one fixed latest slot.
            for (uint sequence = 2; sequence <= 2000; sequence++)
            {
                var latest = Wrap(); latest.Control = new ControlFrame { ControlSeq = sequence, Steering = SteeringIntent.Stop };
                Check(actor.Receive(peer.Id, latest), "Latest Stop/feed-release inbox full");
            }
            var stale = Wrap(); stale.Control = new ControlFrame { ControlSeq = 1999, Steering = SteeringIntent.SetDirection,
                DirectionX = 32767, FeedHeld = true };
            Check(actor.Receive(peer.Id, stale), "Old control inbox full");
        }
        finally { peer.ReleaseWarmup.Set(); }

        for (uint sequence = 1; sequence <= 3; sequence++) await peer.WaitUntilApplied(sequence);
        for (uint sequence = 1; sequence <= 3; sequence++)
        {
            var expected = sequence;
            await peer.WaitFor(message => message.InputResult?.InputSeq == expected);
        }
        var first = peer.Applied[1]; var final = peer.Controls[2000];
        var events = Enumerable.Range(1, 3).Select(sequence => peer.Applied[(uint)sequence]).ToArray();
        var newbornCounts = new List<int>(); var axes = new List<object>();
        var previousLives = peer.Controls[1].State.Bodies.Where(body => body.Active).Select(body => body.Generation).ToHashSet();
        bool capturedDirections = true;
        for (var index = 0; index < events.Length; index++)
        {
            var born = events[index].State.Bodies.Where(body => body.Active && !previousLives.Contains(body.Generation)).ToArray();
            newbornCounts.Add(born.Length);
            foreach (var body in born)
            {
                var velocity = body.Velocity;
                capturedDirections &= index switch { 0 => velocity.X > Math.Abs(velocity.Y),
                    1 => velocity.Y > Math.Abs(velocity.X), _ => -velocity.X > Math.Abs(velocity.Y) };
                axes.Add(new { split = index+1, life = body.Generation, vx = velocity.X, vy = velocity.Y });
            }
            previousLives = events[index].State.Bodies.Where(body => body.Active).Select(body => body.Generation).ToHashSet();
        }

        // A repeated old envelope must replay its original terminal result,
        // rather than execute the event a second time.
        var duplicate = Wrap(); duplicate.Split = new SplitFrame { ActionSeq = 2, DirectionY = 32767 };
        Check(actor.Receive(peer.Id, duplicate), "Duplicate mailbox full");
        var replay = await peer.WaitFor(message => message.InputResult?.InputSeq == 2);
        Check(replay.InputResult.Equals(peer.Applied[2].Result), "Duplicate result changed");
        await Task.Delay(90);
        var status = JsonSerializer.SerializeToElement(actor.Status);
        var splitCount = status.GetProperty("SplitActions").GetInt64();
        Console.WriteLine("INPUT_CONTROL_BACKLOG_TRACE " + JsonSerializer.Serialize(new {
            firstSplitTick = first.Result.AppliedTick, latestStopTick = final.Result.AppliedTick,
            stopDelayedTicks = final.Result.AppliedTick-first.Result.AppliedTick,
            firstHeldX = first.Command.Direction.X, firstHeldY = first.Command.Direction.Y,
            firstFeedHeld = first.Command.Feed, firstFeedCooldown = first.State.FeedAt[0],
            splitCount, newbornCounts, capturedDirections, axes }));

        var failures = new List<string>();
        if (final.Result.AppliedTick != first.Result.AppliedTick) failures.Add("latest Stop/feed release waited behind FIFO splits");
        if (events.Any(item => item.Command.Feed)) failures.Add("an old split revived released feedHeld");
        if (events.Any(item => item.State.Directions[0].LengthSquared > .000001f)) failures.Add("historical split steering replaced the latest Stop");
        if (splitCount != 3 || !newbornCounts.SequenceEqual(new[] { 1, 2, 4 }) || !capturedDirections)
            failures.Add("split FIFO/captured direction/exactly-once invariant failed");
        Check(peer.CloseReason is null, "Valid backlog closed the peer: " + peer.CloseReason);
        Check(failures.Count == 0, "LATEST_CONTROL_BLOCKED_BY_SPLIT_BACKLOG: " + string.Join("; ", failures));

        // Established-session resync preserves both sequence lanes and in-flight
        // controls/actions addressed to the preceding baseline.
        await Task.Delay(220);
        var resync = Wrap(); resync.Resync = new ResyncRequest { Reason = "test" };
        Check(actor.Receive(peer.Id, resync), "Resync mailbox full");
        var replacement = await peer.WaitFor(message => message.Baseline is not null && message.BaselineId != baseline.BaselineId);
        Check(replacement.Baseline.IndependentControls && replacement.SessionGeneration == baseline.SessionGeneration, "Resync changed capability/session");
        var afterResync = Wrap(); afterResync.Control = new ControlFrame { ControlSeq = 3000, Steering = SteeringIntent.SetDirection, DirectionY = 32767 };
        Check(actor.Receive(peer.Id, afterResync), "Old-baseline control not accepted");
        var fourth = Wrap(); fourth.Split = new SplitFrame { ActionSeq = 4, DirectionX = 32767 };
        Check(actor.Receive(peer.Id, fourth), "Old-baseline split not accepted");
        await peer.WaitUntilApplied(4);
        await Until(() => peer.Controls.ContainsKey(3000), "resynced control");
        Check(peer.Applied[4].Command.Direction.Y == 1 && peer.Applied[4].Result.Result == "processed", "Resync lost latest control or action seq");

        // Heartbeats, old controls and new action requests cannot refresh the
        // independently expiring movement/feed lease.
        var staleControl = Wrap(); staleControl.Control = new ControlFrame { ControlSeq = 3000, Steering = SteeringIntent.SetDirection, DirectionX = 32767, FeedHeld = true };
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 3.15)
        {
            var heartbeat = Wrap(); heartbeat.Heartbeat = new Heartbeat { ProbeId = 1 };
            Check(actor.Receive(peer.Id, heartbeat), "Heartbeat mailbox full"); actor.Receive(peer.Id, staleControl);
            await Task.Delay(100);
        }
        var expired = Wrap(); expired.Split = new SplitFrame { ActionSeq = 5, DirectionX = 32767 };
        Check(actor.Receive(peer.Id, expired), "Expired split mailbox full");
        var expiredResult = await peer.WaitFor(message => message.InputResult?.InputSeq == 5);
        Check(expiredResult.InputResult.Result == "processed" && expiredResult.InputResult.AppliedTick > 0 &&
            peer.Applied[5].Command.Direction.LengthSquared == 0 && !peer.Applied[5].Command.Feed,
            "Fresh split was swallowed or split/heartbeat/duplicate control renewed expired held state");
        Check(peer.CloseReason is null, "Lease expiry disconnected active peer");
        var mixed = Wrap(); mixed.Input = new InputFrame { InputSeq = 6, Steering = SteeringIntent.Stop };
        Check(actor.Receive(peer.Id, mixed), "Mixed input mailbox full");
        await Until(() => peer.CloseReason is not null, "mixed lane rejection");
        Check(peer.CloseReason == "input_mode_mismatch", "Negotiated session accepted legacy input");
        Console.WriteLine("INPUT_CONTROL_BACKLOG_CHECKS PASS latest_stop_feed_release_next_tick split_fifo_historical_direction_exact_once coalesced2000 old_control_ignored resync_preserved independent_lease mixed_lane_rejected");
        await CheckInitialCommit(logs);
        await CheckActionBound(logs, false);
        await CheckActionBound(logs, true);
        await CheckActionExpiry(logs);
        await IndependentControlWireChecks.Run();
    }

    private static async Task CheckInitialCommit(ILoggerFactory logs)
    {
        using var peer = new ProbePeer { AutoCommit = false, PauseWarmup = false };
        await using var actor = new RoomActor(new RoomSpec("CONTROL-INITIAL", "CONTROL-INITIAL", 1, "free", 1, 0, 4000,
            [new MemberSpec("initial-player", 0, "Initial")], false, 4242), logs.CreateLogger("control-initial"));
        peer.Actor = actor;
        Check(await actor.AttachAsync(peer, new AdmissionClaims(actor.Spec.RoomId, 1, "initial-player", 0, "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30, "control-initial-ticket"), CancellationToken.None), "Initial attach failed");
        var baseline = await peer.WaitFor(message => message.Baseline is not null);
        Envelope Wrap() => new() { ProtocolVersion = 1, RoomId = actor.Spec.RoomId, RoomGeneration = 1,
            SessionGeneration = baseline.SessionGeneration, SubscriptionGeneration = baseline.SubscriptionGeneration, BaselineId = baseline.BaselineId };
        var earlyControl = Wrap(); earlyControl.Control = new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection, DirectionX = 32767, FeedHeld = true };
        var earlySplit = Wrap(); earlySplit.Split = new SplitFrame { ActionSeq = 1, DirectionX = 32767 };
        actor.Receive(peer.Id, earlyControl);
        var initialTick = actor.CurrentTick;
        await Until(() => actor.CurrentTick > initialTick+1, "retained initial control");
        Check(!peer.Controls.ContainsKey(1), "Initial control entered simulation before commit");
        actor.Receive(peer.Id, earlySplit);
        var splitResult = await peer.WaitFor(message => message.InputResult?.InputSeq == 1);
        Check(splitResult.InputResult.Result == "resync_rejected" && splitResult.InputResult.AppliedTick == 0, "Initial action was not consumed/rejected");
        var commit = Wrap(); commit.Committed = new StateCommitted { StateId = baseline.Baseline.StateId, StateSha256 = baseline.Baseline.StateSha256 };
        var before = actor.CurrentTick; actor.Receive(peer.Id, commit);
        var controlResult = await peer.WaitFor(message => message.ControlResult?.ControlSeq == 1);
        Check(controlResult.ControlResult.Result == "processed" && controlResult.ControlResult.AppliedTick > 0, "Initial control was not retained across commit");
        await Until(() => actor.CurrentTick > before+1, "explicit initial commit");
        // Replaying a consumed precommit action after readiness stays terminal.
        actor.Receive(peer.Id, earlySplit);
        var replay = await peer.WaitFor(message => message.InputResult?.InputSeq == 1);
        Check(replay.InputResult.Equals(splitResult.InputResult), "Readiness revived a precommit split");
        var fresh = Wrap(); fresh.Control = new ControlFrame { ControlSeq = 2, Steering = SteeringIntent.SetDirection, DirectionX = 32767 };
        actor.Receive(peer.Id, fresh);
        await peer.WaitFor(message => message.ControlResult?.ControlSeq == 2);
        var accepted = Wrap(); accepted.Split = new SplitFrame { ActionSeq = 2, DirectionX = 32767 };
        actor.Receive(peer.Id, accepted); await peer.WaitUntilApplied(2);
        Check(JsonSerializer.SerializeToElement(actor.Status).GetProperty("SplitActions").GetInt64() == 1,
            "Consumed precommit split altered the new event sequence or executed later");

        // Unknown peer ids cannot allocate ingress storage. A replacement peer
        // owns a fresh generation/slot and old-peer packets cannot poison it.
        var inbox = typeof(RoomActor).GetField("controls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(actor)!;
        var slots = (System.Collections.IDictionary)inbox.GetType().GetField("slots", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(inbox)!;
        for (int i = 0; i < 1000; i++) actor.Receive(Guid.NewGuid(), fresh);
        Check(slots.Count == 1, "Unknown controls allocated unbounded admission slots");
        using var replacement = new ProbePeer { PauseWarmup = false };
        replacement.Actor = actor;
        Check(await actor.AttachAsync(replacement, new AdmissionClaims(actor.Spec.RoomId, 1, "initial-player", 0, "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30, "replacement-control-ticket"), CancellationToken.None), "Replacement attach failed");
        var nextBaseline = await replacement.WaitFor(message => message.Baseline is not null);
        Check(nextBaseline.SessionGeneration > baseline.SessionGeneration && peer.CloseReason == "replaced_session", "Session generation did not rotate");
        actor.Receive(peer.Id, fresh);
        Check(slots.Count == 1, "Old peer resurrected its ingress slot");
        await Until(() => actor.CurrentTick > nextBaseline.ServerTick+1, "replacement commit");
        var nextControl = new Envelope { ProtocolVersion = 1, RoomId = actor.Spec.RoomId, RoomGeneration = 1,
            SessionGeneration = nextBaseline.SessionGeneration, SubscriptionGeneration = nextBaseline.SubscriptionGeneration,
            BaselineId = nextBaseline.BaselineId, Control = new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.Stop } };
        actor.Receive(replacement.Id, nextControl);
        var first = await replacement.WaitFor(message => message.ControlResult?.ControlSeq == 1);
        Check(first.ControlResult.Result == "processed", "Replacement inherited the previous session's control seq");
        // Authenticated peer id with a stale generation must not accept a high
        // sequence and silently leave the new session's controls corrupted.
        var wrongGeneration = nextControl.Clone(); wrongGeneration.SessionGeneration = baseline.SessionGeneration;
        wrongGeneration.Control.ControlSeq = 9000; actor.Receive(replacement.Id, wrongGeneration);
        await Until(() => replacement.CloseReason is not null, "stale generation rejection");
        Check(replacement.CloseReason == "wrong_session", "Control accepted stale session generation");
        Console.WriteLine("INITIAL_CONTROL_COMMIT_CHECKS PASS precommit_consumed_terminal periodic_fresh_control replacement_generation unknown_peer_bounded");
    }

    private static async Task CheckActionBound(ILoggerFactory logs, bool overflow)
    {
        using var peer = new ProbePeer();
        var id = overflow ? "CONTROL-OVERFLOW" : "CONTROL-BOUND";
        await using var actor = new RoomActor(new RoomSpec(id, id, 1, "free", 1, 0, 4000,
            [new MemberSpec("bound-player", 0, "Bound")], false, 4242), logs.CreateLogger("control-bound"));
        peer.Actor = actor;
        Check(await actor.AttachAsync(peer, new AdmissionClaims(id, 1, "bound-player", 0, "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30, id), CancellationToken.None), "Bound attach failed");
        var baseline = await peer.WaitFor(message => message.Baseline is not null);
        Envelope Wrap() => new() { ProtocolVersion = 1, RoomId = id, RoomGeneration = 1, SessionGeneration = baseline.SessionGeneration,
            SubscriptionGeneration = baseline.SubscriptionGeneration, BaselineId = baseline.BaselineId };
        await Until(() => actor.CurrentTick > baseline.ServerTick+1, "bound initial commit");
        var warmup = Wrap(); warmup.Control = new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection, DirectionX = 32767 };
        actor.Receive(peer.Id, warmup);
        try
        {
            await peer.WarmupApplied.Task.WaitAsync(TimeSpan.FromSeconds(3));
            for (uint action = 1; action <= (overflow ? 33 : 32); action++)
            {
                var split = Wrap(); split.Split = new SplitFrame { ActionSeq = action, DirectionX = 32767 };
                Check(actor.Receive(peer.Id, split), "Bounded test mailbox full");
            }
            var stop = Wrap(); stop.Control = new ControlFrame { ControlSeq = 2, Steering = SteeringIntent.Stop };
            Check(actor.Receive(peer.Id, stop), "Bounded control inbox full");
        }
        finally { peer.ReleaseWarmup.Set(); }
        if (overflow)
        {
            await Until(() => peer.CloseReason is not null, "33-action queue limit");
            Check(peer.CloseReason == "input_queue_limit", "33-action queue did not reject overflow");
        }
        else
        {
            await peer.WaitUntilApplied(32);
            var ticks = Enumerable.Range(1, 32).Select(seq => peer.Applied[(uint)seq].Result.AppliedTick).ToArray();
            Check(peer.CloseReason is null && peer.Applied.Count == 32 && ticks.Distinct().Count() == 32 && ticks[^1]-ticks[0] == 31 &&
                peer.Applied.Values.All(value => value.Command.Direction.LengthSquared == 0 && !value.Command.Feed),
                "32-event FIFO did not remain bounded, one/tick, or independent from latest Stop");
        }
        Console.WriteLine("CONTROL_ACTION_BOUND_CHECKS PASS count=" + (overflow ? 33 : 32) + (overflow ? " overflow_rejected" : " fifo_once_one_per_tick_latest_stop"));
    }

    private static async Task CheckActionExpiry(ILoggerFactory logs)
    {
        using var peer = new ProbePeer { PauseTimeoutSeconds = 5 };
        await using var actor = new RoomActor(new RoomSpec("CONTROL-EXPIRY", "CONTROL-EXPIRY", 1, "free", 1, 0, 4000,
            [new MemberSpec("expiry-player", 0, "Expiry")], false, 4242), logs.CreateLogger("control-expiry"));
        peer.Actor = actor;
        Check(await actor.AttachAsync(peer, new AdmissionClaims(actor.Spec.RoomId, 1, "expiry-player", 0, "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30, "control-expiry-ticket"), CancellationToken.None), "Expiry attach failed");
        var baseline = await peer.WaitFor(message => message.Baseline is not null);
        Envelope Wrap() => new() { ProtocolVersion = 1, RoomId = actor.Spec.RoomId, RoomGeneration = 1,
            SessionGeneration = baseline.SessionGeneration, SubscriptionGeneration = baseline.SubscriptionGeneration, BaselineId = baseline.BaselineId };
        await Until(() => actor.CurrentTick > baseline.ServerTick+1, "expiry initial commit");
        var warmup = Wrap(); warmup.Control = new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection, DirectionX = 32767 };
        actor.Receive(peer.Id, warmup);
        try
        {
            await peer.WarmupApplied.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var old = Wrap(); old.Split = new SplitFrame { ActionSeq = 1, DirectionX = 32767 };
            Check(actor.Receive(peer.Id, old), "Old split mailbox full");
            await Task.Delay(3150);
            var stop = Wrap(); stop.Control = new ControlFrame { ControlSeq = 2, Steering = SteeringIntent.Stop };
            actor.Receive(peer.Id, stop);
            var fresh = Wrap(); fresh.Split = new SplitFrame { ActionSeq = 2, DirectionY = 32767 };
            Check(actor.Receive(peer.Id, fresh), "Fresh split mailbox full");
        }
        finally { peer.ReleaseWarmup.Set(); }
        var expired = await peer.WaitFor(message => message.InputResult?.InputSeq == 1);
        Check(expired.InputResult.Result == "input_expired" && expired.InputResult.AppliedTick == 0,
            "An event stalled before mailbox acceptance refreshed its own 3s age");
        await peer.WaitUntilApplied(2);
        Check(peer.Applied[2].Command.Direction.LengthSquared == 0 && !peer.Applied[2].Command.Feed &&
            JsonSerializer.SerializeToElement(actor.Status).GetProperty("SplitActions").GetInt64() == 1,
            "Expired action blocked or replayed before the next fresh action");
        Console.WriteLine("CONTROL_ACTION_EXPIRY_CHECKS PASS ingress_age_includes_mailbox old_event_terminal fresh_event_once");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static async Task Until(Func<bool> condition, string label)
    {
        var timer = Stopwatch.StartNew();
        while (!condition()) { Check(timer.Elapsed.TotalSeconds < 4, "Timed out: " + label); await Task.Delay(2); }
    }

    private sealed class ProbePeer : IRoomPeer, IDisposable
    {
        private readonly ConcurrentQueue<Envelope> messages = new();
        public readonly ConcurrentDictionary<uint, Applied> Applied = new();
        public readonly ConcurrentDictionary<uint, ControlApplied> Controls = new();
        public readonly TaskCompletionSource WarmupApplied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim ReleaseWarmup = new(false);
        public bool AutoCommit { get; init; } = true;
        public bool PauseWarmup { get; init; } = true;
        public int PauseTimeoutSeconds { get; init; } = 3;
        public RoomActor Actor = null!;
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool SupportsLatestState => false;
        public bool SupportsCompactDeltas => false;
        public bool SupportsIndependentControls => true;
        public bool Send(byte[] bytes)
        {
            var message = Envelope.Parser.ParseFrom(bytes);
            if (message.InputResult is { Result: "processed" } result && !Applied.ContainsKey(result.InputSeq))
            {
                // This callback runs on the real actor after simulation.Step;
                // inspect there, never race the simulation from the test thread.
                var simulation = (MatchSimulation)typeof(RoomActor).GetField("simulation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Actor)!;
                var commands = (PlayerCommand[])typeof(RoomActor).GetField("commands", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Actor)!;
                Applied.TryAdd(result.InputSeq, new Applied(result.Clone(), commands[0], simulation.CaptureCheckpoint()));
            }
            if (message.ControlResult is { Result: "processed" } control && !Controls.ContainsKey(control.ControlSeq))
            {
                var simulation = (MatchSimulation)typeof(RoomActor).GetField("simulation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Actor)!;
                var commands = (PlayerCommand[])typeof(RoomActor).GetField("commands", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Actor)!;
                Controls.TryAdd(control.ControlSeq, new ControlApplied(control.Clone(), commands[0], simulation.CaptureCheckpoint()));
                if (control.ControlSeq == 1 && PauseWarmup)
                {
                    WarmupApplied.TrySetResult();
                    if (!ReleaseWarmup.Wait(TimeSpan.FromSeconds(PauseTimeoutSeconds))) throw new TimeoutException("Backlog fixture did not release actor");
                }
            }
            messages.Enqueue(message);
            if (AutoCommit && (message.Baseline is not null || message.Delta is not null))
                Check(Actor.Receive(Id, new Envelope { ProtocolVersion = 1, RoomId = message.RoomId,
                    RoomGeneration = message.RoomGeneration, SessionGeneration = message.SessionGeneration,
                    SubscriptionGeneration = message.SubscriptionGeneration, BaselineId = message.BaselineId,
                    Committed = new StateCommitted { StateId = message.Baseline?.StateId ?? message.Delta.StateId,
                        StateSha256 = message.Baseline?.StateSha256 ?? message.Delta.StateSha256 } }), "Commit mailbox full");
            return true;
        }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { if (CloseReason is not null) return; CloseReason = reason; Lifetime.Cancel(); }
        public async Task WaitUntilApplied(uint sequence)
        {
            var timer = Stopwatch.StartNew();
            while (!Applied.ContainsKey(sequence)) { Check(timer.Elapsed.TotalSeconds < 3, "Missing applied input " + sequence); await Task.Delay(2); }
        }
        public async Task<Envelope> WaitFor(Func<Envelope, bool> predicate)
        {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed.TotalSeconds < 3)
            {
                while (messages.TryDequeue(out var message)) if (predicate(message)) return message;
                await Task.Delay(2);
            }
            throw new TimeoutException("Backlog peer response missing");
        }
        public void Dispose() { ReleaseWarmup.Set(); ReleaseWarmup.Dispose(); Lifetime.Dispose(); }
    }
}
