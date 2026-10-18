using System.Collections.Concurrent;
using System.Diagnostics;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class InitialControlCommitChecks
{
    public static async Task Run()
    {
        await CheckDelayedCommit(false);
        await CheckDelayedCommit(true);
        await CheckSameBatchCommit();
        Console.WriteLine("INITIAL_CONTROL_ORDER_CHECKS PASS early_latest_retained_no_precommit_motion same_batch_commit_first late_commit_expires_old_sample fresh_reassertion");
    }

    private static async Task CheckDelayedCommit(bool expire)
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Error));
        using var peer = new CommitPeer();
        var id = expire ? "INITIAL-EXPIRED" : "INITIAL-EARLY";
        await using var actor = new RoomActor(new RoomSpec(id, id, 1, "free", 1, 0, 4000,
            [new MemberSpec("initial", 0, "Initial")], false, 4242), logs.CreateLogger("initial-order"));
        peer.Actor = actor;
        Check(await actor.AttachAsync(peer, Claims(id), CancellationToken.None), "Initial attach failed");
        var baseline = await peer.Next(message => message.Baseline is not null);
        var early = Wrap(baseline); early.Control = new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection,
            DirectionX = 32767, FeedHeld = true };
        var before = actor.CurrentTick; actor.Receive(peer.Id, early);
        await Until(() => actor.CurrentTick > before + 2);
        Check(!peer.Controls.ContainsKey(1), "PRECOMMIT_CONTROL_DROPPED: fresh latest control must remain pending until the initial commit, not be rejected");
        Check(System.Text.Json.JsonSerializer.SerializeToElement(actor.Status).GetProperty("FeedActions").GetInt64() == 0,
            "Precommit retained control entered simulation");
        // The real actor creates another baseline while still uncommitted;
        // its body/feed payload proves the pending state did not move or feed.
        await Task.Delay(220);
        var resync = Wrap(baseline); resync.Resync = new ResyncRequest { Reason = "initial-observation" };
        actor.Receive(peer.Id, resync);
        var observed = await peer.Next(message => message.Baseline is not null && message.BaselineId != baseline.BaselineId);
        var initialBody = baseline.Baseline.Entities.Single(entity => entity.Kind == EntityKind.Body);
        var pendingBody = observed.Baseline.Entities.Single(entity => entity.Kind == EntityKind.Body);
        Check(initialBody.X == pendingBody.X && initialBody.Y == pendingBody.Y && pendingBody.VelocityX == 0 && pendingBody.VelocityY == 0 &&
            observed.Baseline.Entities.All(entity => entity.Kind != EntityKind.Feed), "Uncommitted early control moved/fed authority");
        if (expire) await Task.Delay(3100);
        var commit = Wrap(observed); commit.Committed = new StateCommitted { StateId = observed.Baseline.StateId, StateSha256 = observed.Baseline.StateSha256 };
        before = actor.CurrentTick; actor.Receive(peer.Id, commit);
        var result = await peer.Next(message => message.ControlResult?.ControlSeq == 1);
        Check(result.ControlResult.Result == (expire ? "input_expired" : "processed"), "Initial commit mishandled retained sample age");
        Check((result.ControlResult.AppliedTick == 0) == expire, "Expired initial control acquired a simulation tick");
        if (!expire) Check(result.ControlResult.AppliedTick <= before + 2, "Fresh initial control waited an extra tick after commit");
        var fresh = Wrap(observed); fresh.Control = new ControlFrame { ControlSeq = 2, Steering = SteeringIntent.Stop };
        actor.Receive(peer.Id, fresh);
        var next = await peer.Next(message => message.ControlResult?.ControlSeq == 2);
        Check(next.ControlResult.Result == "processed" && next.ControlResult.AppliedTick > 0, "Expired initial sample poisoned fresh control seq");
        Check(peer.CloseReason is null, "Valid early control closed the session");
    }

    private static async Task CheckSameBatchCommit()
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Error));
        using var peer = new CommitPeer { HoldBaseline = true };
        const string id = "INITIAL-SAME-BATCH";
        await using var actor = new RoomActor(new RoomSpec(id, id, 1, "free", 1, 0, 4000,
            [new MemberSpec("initial", 0, "Initial")], false, 4242), logs.CreateLogger("initial-same-batch"));
        peer.Actor = actor;
        var attach = actor.AttachAsync(peer, Claims(id), CancellationToken.None);
        try
        {
            await peer.BaselineEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var baseline = await peer.Next(message => message.Baseline is not null);
            var commit = Wrap(baseline); commit.Committed = new StateCommitted { StateId = baseline.Baseline.StateId, StateSha256 = baseline.Baseline.StateSha256 };
            Check(actor.Receive(peer.Id, commit), "Initial commit mailbox full");
            var control = Wrap(baseline); control.Control = new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.Stop };
            Check(actor.Receive(peer.Id, control), "Initial control inbox full");
        }
        finally { peer.ReleaseBaseline.Set(); }
        Check(await attach.WaitAsync(TimeSpan.FromSeconds(3)), "Held initial attach failed");
        var result = await peer.Next(message => message.ControlResult?.ControlSeq == 1);
        Check(result.ControlResult.Result == "processed" && result.ControlResult.AppliedTick == 1,
            "Correct initial Committed then Control order failed in the same actor batch");
    }

    private static AdmissionClaims Claims(string id) => new(id, 1, "initial", 0, "player",
        DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30, Guid.NewGuid().ToString("N"));
    private static Envelope Wrap(Envelope message) => new() { ProtocolVersion = 1, RoomId = message.RoomId,
        RoomGeneration = message.RoomGeneration, SessionGeneration = message.SessionGeneration,
        SubscriptionGeneration = message.SubscriptionGeneration, BaselineId = message.BaselineId };
    private static async Task Until(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition()) { Check(timer.Elapsed.TotalSeconds < 3, "Initial actor did not advance"); await Task.Delay(2); }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private sealed class CommitPeer : IRoomPeer, IDisposable
    {
        private readonly ConcurrentQueue<Envelope> messages = new();
        public readonly ConcurrentDictionary<uint, ControlResult> Controls = new();
        public readonly TaskCompletionSource BaselineEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim ReleaseBaseline = new(false);
        public bool HoldBaseline { get; init; }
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
            var message = Envelope.Parser.ParseFrom(bytes); messages.Enqueue(message);
            if (message.ControlResult is { } control) Controls[control.ControlSeq] = control.Clone();
            if (HoldBaseline && message.Baseline is not null)
            {
                BaselineEntered.TrySetResult();
                if (!ReleaseBaseline.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException("Initial baseline barrier timed out");
            }
            return true;
        }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
        public async Task<Envelope> Next(Func<Envelope, bool> predicate)
        {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed.TotalSeconds < 3)
            {
                while (messages.TryDequeue(out var message)) if (predicate(message)) return message;
                await Task.Delay(2);
            }
            throw new TimeoutException("Initial control result missing");
        }
        public void Dispose() { ReleaseBaseline.Set(); ReleaseBaseline.Dispose(); Lifetime.Dispose(); }
    }
}
