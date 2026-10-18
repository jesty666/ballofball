using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

// The actual actor is held at its first baseline Send, so its real ingress,
// selection, physics and publication can be exercised without timer races.
public static class ActionBirthWireChecks
{
    public static async Task Run()
    {
        await AttemptsStreamsAndCommit();
        await TerminalAndEmpty();
        await ShortLivedBirth();
        await LimitsAndClosedStream();
        await ColdRecoveryChangesScope();
        await Omission();
        Console.WriteLine("ACTION_BIRTH_WIRE_CHECKS PASS actual_actor_split_once empty_attempt actual_feed_gate stream_refresh_release_repress " +
            "sameframe_dead_birth cumulative_latest_receipts hash_commit_only same_session_baseline bounds_new_session cold_restore_scope legacy_omission");
    }

    private static async Task AttemptsStreamsAndCommit()
    {
        await using var f = await Fixture.Create(); f.Commit(f.Initial);
        var initial = f.State(); Check(initial.ReceiptFloor == 1 && initial.ReceiptTip == 0 && initial.FeedStreamSeq == 0, "New session did not start empty");
        f.Control(1, false, 0); f.Drain();
        Check(f.Capture().OwnedPrediction!.ProcessedControlSeq == 0 && f.State().FeedStreamSeq == 0, "Queued control was treated as executed");
        f.Split(1); f.Split(1); f.Step();
        var split = f.State(); var receipt = split.Receipts.Single();
        Check(receipt.Kind == ActionBirthKind.Split && receipt.SplitActionSeq == 1 && receipt.Disposition == ActionDisposition.Executed &&
            receipt.Births.Count == 1 && receipt.Births[0].ParentSlot == 0 && receipt.Births[0].ChildEntityId >> 32 == 1 &&
            receipt.AppliedTick == f.Source.Tick && receipt.ActionClockMillis == (ulong)(f.Source.Tick - 1) * 40,
            "Actual split did not retain its true parent/child/action clock");
        uint childLife = receipt.Births[0].ChildLifeGeneration;
        Check(f.Source.Bodies.Any(b => b.Active && b.Generation == childLife), "Split mapping did not identify a real child");
        f.Split(1); Check(f.State().ReceiptTip == 1, "Reliable retry created a second receipt");
        f.Control(2, true, 1); f.Drain();
        Check(f.State().FeedStreamSeq == 0 && !f.State().FeedHeld, "Received feed hold leaked before a Domain step");
        f.Step(); var pulse = f.State();
        Check(pulse.FeedStreamSeq == 1 && pulse.FeedHeld && pulse.NextEmissionOrdinal == 2 && pulse.Receipts.Count == 2,
            "First actual feed pulse failed to consume exactly ordinal one");
        Check(pulse.Receipts[1].Kind == ActionBirthKind.Feed && pulse.Receipts[1].EmissionOrdinal == 1 &&
            pulse.Receipts[1].Births.Count == f.Source.CaptureActionTrace(0).BirthCount, "Feed mapping omitted real births");
        var immutable = pulse.ToByteArray();
        f.Control(3, true, 1, 0, 32767); f.Drain(); f.Step();
        Check(f.State().NextEmissionOrdinal == 2 && f.State().ReceiptTip == 2,
            "Direction refresh/closed cooldown consumed a pulse ordinal");
        // Old control and equal-sequence retries are ignored before validation;
        // they cannot release or reopen a stream out of execution order.
        f.Control(2, false, 0); f.Control(3, false, 0); f.Drain();
        Check(f.Peer.CloseReason is null, "Old control retry was incorrectly treated as a malformed stream");
        f.Step(); f.Step();
        Check(f.State().NextEmissionOrdinal == 3 && f.State().Receipts.Last().EmissionOrdinal == 2,
            "Held feed did not open its second physical cooldown pulse");
        f.Control(4, false, 1); f.Drain(); f.Step();
        Check(!f.State().FeedHeld && f.State().FeedStreamSeq == 1 && f.State().NextEmissionOrdinal == 3,
            "Release reset or reassigned the selected hold identity");
        f.Control(5, true, 3); f.Drain(); f.Step();
        Check(f.State().FeedHeld && f.State().FeedStreamSeq == 3 && f.State().NextEmissionOrdinal is 1 or 2,
            "Coalesced repress did not select a fresh stream identity");
        Check(immutable.SequenceEqual(pulse.ToByteArray()), "Later steps mutated a published cumulative receipt state");

        // Real latest-state publication can skip all prior state IDs: every
        // uncommitted receipt remains in the latest absolute journal.
        var wire = f.Publish(); var state = wire.Delta.OwnedPrediction.ActionBirths;
        Check(state.ReceiptFloor == 1 && state.ReceiptTip >= 3 && state.Receipts.Count == state.ReceiptTip,
            "Latest scene dropped an uncommitted receipt or introduced a sequence hole");
        var view = f.Capture(); var originalHash = view.Hash;
        var altered = view.OwnedPrediction!.Clone(); altered.ActionBirths.Receipts[0].Births[0].PostStepAlive ^= true;
        Check(!Hash(view, altered).Equals(originalHash), "Birth mapping escaped canonical hash");
        var gap = view.OwnedPrediction.Clone(); gap.ActionBirths.Receipts.RemoveAt(0);
        bool rejectedGap = false;
        try { SceneReplication.Capture(f.Source, f.Actor.Spec, 0, null, gap); }
        catch (InvalidDataException) { rejectedGap = true; }
        Check(rejectedGap, "Canonical capture accepted a receipt interval with a sequence hole");
        uint tip = state.ReceiptTip;
        var wrong = wire.Clone(); wrong.Delta.StateSha256 = ByteString.CopyFrom(new byte[32]); f.Commit(wrong);
        Check(f.State().ReceiptFloor == 1, "Unverified hash ACK retired birth receipts");
        var baseline = f.Peer.History.Last(e => e.Baseline is not null);
        Check(baseline.Baseline.OwnedPrediction.ActionBirths.ReceiptTip == tip && f.State().ReceiptFloor == 1,
            "Same-session replacement baseline discarded unconfirmed mappings");
        f.Commit(baseline);
        Check(f.State().ReceiptTip == tip && f.State().ReceiptFloor == tip + 1 && f.State().Receipts.Count == 0,
            "Matching canonical commit did not retire precisely its cumulative receipt tip");
        Console.WriteLine($"ACTION_BIRTH_COMMIT_WINDOW wrong_hash_floor=1 preserved_tip={tip} committed_floor={f.State().ReceiptFloor} remaining=0");
    }

    private static async Task TerminalAndEmpty()
    {
        await using var f = await Fixture.Create(mass: 30); f.Commit(f.Initial);
        f.Control(1, false, 0); f.Drain(); f.Split(1); f.Step();
        var empty = f.State().Receipts.Single();
        Check(empty.Disposition == ActionDisposition.NoBirth && empty.Births.Count == 0 && empty.AppliedTick == f.Source.Tick &&
            f.Capture().OwnedPrediction!.ProcessedSplitSeq == 1, "Insufficient-mass execution was not a completed empty attempt");
        f.Split(2, Stopwatch.GetTimestamp() - (long)(Stopwatch.Frequency * 3.25)); f.Step();
        Check(f.State().Receipts.Last().Disposition == ActionDisposition.Expired && f.State().Receipts.Last().AppliedTick == 0 &&
            f.Capture().OwnedPrediction!.ProcessedSplitSeq == 1, "Expired action leaked into executed watermark");
        f.Split(3); f.Call("CancelInputs", f.Session, "resync_rejected");
        Check(f.State().Receipts.Last().Disposition == ActionDisposition.Rejected && f.State().Receipts.Last().Births.Count == 0,
            "Cancelled/rejected action did not explicitly resolve its token");
        f.Control(2, true, 1); f.Drain(); f.Step();
        var pulse = f.State().Receipts.Last();
        Check(pulse.Kind == ActionBirthKind.Feed && pulse.Disposition == ActionDisposition.NoBirth && pulse.EmissionOrdinal == 1 &&
            f.State().NextEmissionOrdinal == 2, "Opened empty feed pulse did not consume its own ordinal");
    }

    private static async Task ShortLivedBirth()
    {
        await using var f = await Fixture.Create(shortLife: true); f.Commit(f.Initial);
        int parentLife = f.Source.Bodies[0].Generation;
        f.Control(1, true, 1); f.Drain(); f.Step();
        var pulse = f.State().Receipts.Single(); var born = pulse.Births.Single();
        Check(pulse.Disposition == ActionDisposition.Executed && born.ParentLifeGeneration == parentLife &&
            born.ChildEntityId >> 32 == 2 && !born.PostStepAlive,
            "Same-frame consumed spore lost its real birth identity or was misreported as no-birth");
        Check(!f.Capture().Entities.ContainsKey(born.ChildEntityId), "Short-life fixture did not actually consume the newborn before publication");
        Check(f.Publish().Delta.OwnedPrediction.ActionBirths.Receipts.Single().Births.Single().Equals(born),
            "Short-life receipt vanished on actual scene serialization");
        Console.WriteLine($"ACTION_BIRTH_SHORT_LIFE applied_tick={pulse.AppliedTick} real_births=1 post_step_alive=false current_entity_absent=true");
    }

    private static async Task LimitsAndClosedStream()
    {
        await using (var f = await Fixture.Create())
        {
            f.Commit(f.Initial);
            // The latest lane can coalesce an entire hold+release before the
            // server selects either. It sees a newer closed stream and must
            // neither disconnect nor invent a pulse for that unseen press.
            f.Control(1, false, 7); f.Drain();
            Check(f.State().FeedStreamSeq == 0, "Queued coalesced release changed executed stream state");
            f.Step();
            Check(f.State().FeedStreamSeq == 7 && !f.State().FeedHeld && f.State().NextEmissionOrdinal == 1 &&
                f.State().ReceiptTip == 0 && f.Peer.CloseReason is null, "Coalesced unseen hold/release was rejected or invented a birth");
            f.Control(2, true, 8); f.Drain(); f.Step();
            Check(f.State().FeedStreamSeq == 8 && f.State().FeedHeld && f.State().ReceiptTip == 1 &&
                f.State().Receipts.Single().FeedStreamSeq == 8, "New hold after coalesced release could not emit normally");
        }
        await using (var f = await Fixture.Create())
        {
            f.Commit(f.Initial); f.Control(1, true, 1); f.Drain(); f.Step();
            f.Control(2, false, 1); f.Drain(); f.Step();
            f.Control(3, true, 1); f.Drain(); f.Step();
            Check(f.Peer.CloseReason == "invalid_feed_stream", "Closed stream was allowed to emit again under the same token");
        }
        await using (var f = await Fixture.Create(mass: 30))
        {
            f.Commit(f.Initial);
            for (uint i = 1; i <= 65; i++) { f.Split(i); f.Step(); }
            Check(f.Peer.CloseReason == "action_birth_window" && f.Peer.History.Any(e => e.Error?.Code == "action_birth_window") &&
                f.State().Receipts.Count == 64 && f.State().ReceiptFloor == 1 && f.State().ReceiptTip == 64,
                "Receipt overflow silently truncated a cumulative journal");
        }
        await using (var f = await Fixture.Create(mass: 30))
        {
            f.Commit(f.Initial); f.Split(1); f.Step();
            var queue = (IEnumerable)Field(f.Session, "BirthReceipts")!;
            var entry = queue.Cast<object>().Single();
            entry.GetType().GetProperty("CreatedAt")!.SetValue(entry, Stopwatch.GetTimestamp() - (long)(Stopwatch.Frequency * 2.1));
            f.Call("Publish", f.Session);
            Check(f.Peer.CloseReason == "action_birth_window" && f.State().ReceiptFloor == 1, "Receipt age expiry silently forgot unresolved tokens");
        }
    }

    private static async Task ColdRecoveryChangesScope()
    {
        await using var old = await Fixture.Create(); old.Commit(old.Initial);
        old.Split(1); old.Step(); uint generation = old.Initial.SessionGeneration;
        var checkpoint = old.Source.CaptureCheckpoint();
        var admission = (RoomAdmissionCheckpoint)old.Call("CaptureAdmission")!;
        await using var restored = await Fixture.Create(spec: old.Actor.Spec, checkpoint: checkpoint, admission: admission);
        Check(restored.Initial.SessionGeneration > generation && restored.State().ReceiptTip == 0 && restored.State().FeedStreamSeq == 0,
            "Cold room recovery reused an old birth identity scope");
        restored.Commit(restored.Initial); restored.Split(1); restored.Step();
        Check(restored.State().Receipts.Single().SplitActionSeq == 1 && restored.Initial.SessionGeneration != generation,
            "Fresh session reused a counter without changing its authenticated scope");
        Console.WriteLine($"ACTION_BIRTH_COLD_SCOPE old_generation={generation} restored_generation={restored.Initial.SessionGeneration} " +
            "same_room_generation=true new_baseline_tip=0 fresh_split_seq=1");
    }

    private static async Task Omission()
    {
        foreach (var flags in new[] { (false, true, true, false),
            (true, false, true, false), (true, true, false, false), (true, true, true, true) })
        {
            await using var f = await Fixture.Create(births: flags.Item1, owned: flags.Item2, independent: flags.Item3, watch: flags.Item4);
            Check(f.Initial.Baseline.OwnedPrediction?.ActionBirths is null && f.Capture().OwnedPrediction?.ActionBirths is null,
                "Unnegotiated, legacy or spectator scene received private action metadata");
            var view = f.Capture(); Check(Hash(view, view.OwnedPrediction).Equals(view.Hash), "Omitted capability changed canonical encoding");
        }
    }

    private static ByteString Hash(ViewSnapshot view, OwnedPredictionState? owned)
    {
        var canonical = new CanonicalState { ServerTick = view.Tick, ObservedSlot = view.ObservedSlot, View = view.View, OwnedPrediction = owned };
        canonical.Entities.Add(view.OrderedEntities); canonical.Players.Add(view.Players);
        return ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray()));
    }
    private static object? Field(object value, string name) => value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(value);
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ILoggerFactory logs;
        private readonly Task<bool> attachment;
        public readonly RoomActor Actor;
        public readonly BarrierPeer Peer;
        public readonly Envelope Initial;
        public readonly object Session;
        public readonly MatchSimulation Source;
        private Fixture(ILoggerFactory logs, RoomActor actor, BarrierPeer peer, Task<bool> attachment)
        {
            this.logs = logs; Actor = actor; Peer = peer; this.attachment = attachment;
            Initial = peer.History.Single(e => e.Baseline is not null);
            Session = ((IDictionary)Field(actor, "sessions")!)[peer.Id]!;
            Source = (MatchSimulation)Field(actor, "simulation")!;
        }
        public static async Task<Fixture> Create(float mass = 1000, bool shortLife = false, bool births = true,
            bool owned = true, bool independent = true, bool watch = false, RoomSpec? spec = null,
            MatchSimulationCheckpoint? checkpoint = null, RoomAdmissionCheckpoint? admission = null)
        {
            var logs = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Error));
            var peer = new BarrierPeer(births, owned, independent);
            string id = "ACTION-BIRTH-" + Guid.NewGuid().ToString("N");
            spec ??= new RoomSpec(id, id, 1, "free", 2, 0, mass,
                [new MemberSpec("birth-owner", 0, "Owner"), new MemberSpec("birth-other", 1, "Other")], true, 443);
            if (checkpoint is null)
            {
                var source = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 443, players: 2, foodCount: 0,
                    playerStartMass: mass, uniformStartMass: true));
                source.SetHumanControlled(0, true); source.SetHumanControlled(1, true);
                checkpoint = source.CaptureCheckpoint(); checkpoint.Tick = 100; Array.Clear(checkpoint.VirusActive);
                for (int p = 0; p < 2; p++)
                {
                    var body = checkpoint.Bodies[p * 16];
                    body.Position = body.Previous = p == 0 ? new V2(125, 125) : new V2(shortLife ? 132 : 210, shortLife ? 125 : 210);
                    body.Velocity = body.LastVelocity = p == 0 ? new V2(7, 0) : new V2();
                    body.Impulse = body.Steering = new V2(); body.MergeAt = 1000;
                    if (shortLife && p == 1) body.Mass = 20000;
                    checkpoint.Bodies[p * 16] = body;
                }
                admission = new RoomAdmissionCheckpoint();
            }
            var actor = new RoomActor(spec, logs.CreateLogger("action-birth"), checkpoint: checkpoint, admission: admission);
            var claims = new AdmissionClaims(spec.RoomId, 1, watch ? "birth-watch" : "birth-owner", watch ? -1 : 0,
                watch ? "watch" : "player", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60, Guid.NewGuid().ToString("N"),watch?"birth-owner":null);
            var attach = actor.AttachAsync(peer, claims, CancellationToken.None);
            try
            {
                var arrived = await Task.WhenAny(peer.Barrier.Task, attach).WaitAsync(TimeSpan.FromSeconds(5));
                if (arrived == attach && !await attach) throw new InvalidOperationException("Birth fixture admission refused");
                await peer.Barrier.Task.WaitAsync(TimeSpan.FromSeconds(5));
                return new Fixture(logs, actor, peer, attach);
            }
            catch { peer.Release.Set(); await actor.DisposeAsync(); peer.Dispose(); logs.Dispose(); throw; }
        }
        private Envelope Wrap() => new() { ProtocolVersion = 1, RoomId = Actor.Spec.RoomId, RoomGeneration = 1,
            SessionGeneration = Initial.SessionGeneration, SubscriptionGeneration = 1, BaselineId = (uint)Field(Session, "BaselineId")! };
        public void Control(uint sequence, bool held, uint stream, int x = 32767, int y = 0)
        { var e = Wrap(); e.Control = new ControlFrame { ControlSeq = sequence, Steering = SteeringIntent.SetDirection,
            DirectionX = x, DirectionY = y, FeedHeld = held, FeedStreamSeq = stream }; Actor.Receive(Peer.Id, e); }
        public void Split(uint sequence, long? at = null)
        { var e = Wrap(); e.Split = new SplitFrame { ActionSeq = sequence, DirectionX = 32767 }; Call("Handle", Session, e, at ?? Stopwatch.GetTimestamp()); }
        public void Drain() => Call("DrainControls");
        public void Step() => Call("Step");
        public ViewSnapshot Capture() => (ViewSnapshot)Call("CaptureView", Session, null)!;
        public ActionBirthState State() => Capture().OwnedPrediction!.ActionBirths;
        public Envelope Publish()
        { Call("Publish", Session); return Peer.History.Last(e => e.Delta is not null && e.ServerTick == Source.Tick); }
        public void Commit(Envelope source)
        { var e = Wrap(); e.Committed = new StateCommitted { StateId = source.Baseline?.StateId ?? source.Delta.StateId,
            StateSha256 = source.Baseline?.StateSha256 ?? source.Delta.StateSha256 }; Call("Handle", Session, e, Stopwatch.GetTimestamp()); }
        public object? Call(string method, params object?[] args)
        {
            try { return typeof(RoomActor).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Actor, args); }
            catch (TargetInvocationException e) when (e.InnerException is not null) { ExceptionDispatchInfo.Capture(e.InnerException).Throw(); throw; }
        }
        public async ValueTask DisposeAsync()
        {
            var stop = Actor.DisposeAsync().AsTask(); Peer.Release.Set();
            try { await stop.WaitAsync(TimeSpan.FromSeconds(5)); await attachment.WaitAsync(TimeSpan.FromSeconds(5)); }
            finally { Peer.Dispose(); logs.Dispose(); }
        }
    }
    private sealed class BarrierPeer(bool births, bool owned, bool independent) : IRoomPeer, IDisposable
    {
        private int blocked;
        public readonly ConcurrentQueue<Envelope> History = new();
        public readonly TaskCompletionSource Barrier = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim Release = new();
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool SupportsLatestState => true;
        public bool SupportsCompactDeltas => true;
        public bool SupportsIndependentControls => independent;
        public bool SupportsOwnedPrediction => owned;
        public bool SupportsActionBirths => births;
        public bool Send(byte[] bytes)
        {
            var e = Envelope.Parser.ParseFrom(bytes); History.Enqueue(e);
            if (e.Baseline is not null && Interlocked.CompareExchange(ref blocked, 1, 0) == 0)
            { Barrier.TrySetResult(); Check(Release.Wait(TimeSpan.FromSeconds(30)), "Birth actor barrier timed out"); }
            return true;
        }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
        public void Dispose() { Release.Set(); Release.Dispose(); Lifetime.Dispose(); }
    }
}
