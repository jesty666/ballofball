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

// The real actor is paused in its initial baseline Send. Its periodic loop
// cannot advance while this fixture invokes the same actor's actual private
// ingress/selection/Step/Publish methods. There is one authority, no copied
// physics formula, and no race against a 40ms timer or expiry Task.Delay.
public static class OwnedStateWireChecks
{
    public static async Task Run()
    {
        await CheckExecutionBoundary();
        await CheckColdPausedCheckpoint();
        await CheckOmission(owned: false, independent: true, watch: false);
        await CheckOmission(owned: true, independent: false, watch: false);
        await CheckOmission(owned: true, independent: true, watch: true);
        Console.WriteLine("OWNED_STATE_WIRE_CHECKS PASS real_actor_manual_selection_step_publish same_tick_full_bytes canonical_hash " +
            "received_not_executed queued_split invalid_mass_attempt expiry_cancel_no_ack paused_resume_once paused_lease_expiry " +
            "cold_paused_checkpoint_expiry fresh_post_resume immutable_prior_snapshot spectator_legacy_omission default_hash_unchanged");
    }

    private static async Task CheckExecutionBoundary()
    {
        await using var fixture = await ActorFixture.Create(owned: true, independent: true, watch: false);
        var initial = fixture.Initial;
        var initialView = fixture.Capture();
        VerifyWire(fixture, initial, initialView, 0, 0);
        fixture.Commit(initial);

        fixture.Control(1, SteeringIntent.SetDirection, 32767, 0);
        fixture.DrainControls();
        var received = fixture.Capture();
        Check(received.Tick == initialView.Tick && received.OwnedPrediction!.ProcessedControlSeq == 0,
            "A received/drained latest control was acknowledged before Domain stepped");
        Check(fixture.SessionUInt("LastControlSeq") == 1, "Fixture failed to exercise the accepted-control watermark");
        var moved = fixture.StepAndPublish();
        VerifyWire(fixture, moved.Wire, moved.View, 1, 0);
        fixture.Commit(moved.Wire);
        var movedState = OwnedSimulationStateCodec.Decode(moved.View.OwnedPrediction!.Physics.ToByteArray());
        Check(movedState.Direction.X == 1 && movedState.Direction.Y == 0, "Selected movement did not reach owner physics");

        // Mass30 is below the native split gate. These still become executed
        // attempts, one per tick, so prediction cannot replay invalid actions
        // forever. The second queued sequence must not leak into the first.
        fixture.Split(1); fixture.Split(2);
        Check(fixture.SessionUInt("AcceptedSplitSeq") == 2 && fixture.Capture().OwnedPrediction!.ProcessedSplitSeq == 0,
            "A queued reliable split was acknowledged early");
        var firstSplit = fixture.StepAndPublish();
        VerifyWire(fixture, firstSplit.Wire, firstSplit.View, 1, 1);
        Check(OwnedSimulationStateCodec.Decode(firstSplit.View.OwnedPrediction!.Physics.ToByteArray()).FragmentCount == 1,
            "Invalid-mass split unexpectedly created a child");
        Check(fixture.Peer.HasInput(1, "processed"), "Invalid-mass action was not attempted by the real actor");
        fixture.Commit(firstSplit.Wire);
        var secondSplit = fixture.StepAndPublish();
        VerifyWire(fixture, secondSplit.Wire, secondSplit.View, 1, 2);
        Check(firstSplit.View.OwnedPrediction.ProcessedSplitSeq == 1 && firstSplit.Wire.Delta.OwnedPrediction.ProcessedSplitSeq == 1,
            "A later tick mutated a published owner snapshot");
        fixture.Commit(secondSplit.Wire);

        // Advance only the received-control lease timestamp, without sleeping.
        // Its LastControlSeq is newer, but the expired attempt never executes.
        fixture.Control(2, SteeringIntent.SetDirection, 0, 32767);
        fixture.DrainControls();
        fixture.SetSession("LastControlActivity", OldStamp());
        var expiredControl = fixture.StepAndPublish();
        VerifyWire(fixture, expiredControl.Wire, expiredControl.View, 1, 2);
        Check(fixture.Peer.HasControl(2, "input_expired"), "Fixture did not exercise actual latest-control expiry");
        Check(OwnedSimulationStateCodec.Decode(expiredControl.View.OwnedPrediction!.Physics.ToByteArray()).Direction.LengthSquared == 0,
            "Owner physics did not reflect the actual expired-control stop");
        fixture.Commit(expiredControl.Wire);

        fixture.Split(3, OldStamp());
        Check(fixture.Capture().OwnedPrediction!.ProcessedSplitSeq == 2, "Received stale split advanced execution watermark");
        var expiredSplit = fixture.StepAndPublish();
        VerifyWire(fixture, expiredSplit.Wire, expiredSplit.View, 1, 2);
        Check(fixture.Peer.HasInput(3, "input_expired") && fixture.SessionUInt("LastSplitSeq") == 3,
            "Fixture did not separate terminal expiry from execution");
        fixture.Commit(expiredSplit.Wire);

        fixture.Split(4);
        fixture.Call("CancelInputs", fixture.Session, "resync_rejected");
        Check(fixture.Peer.HasInput(4, "resync_rejected") && fixture.SessionUInt("LastSplitSeq") == 4 &&
            fixture.Capture().OwnedPrediction!.ProcessedSplitSeq == 2,
            "Cancelled input advanced execution rather than only terminal-disposition state");
        var cancelled = fixture.StepAndPublish();
        VerifyWire(fixture, cancelled.Wire, cancelled.View, 1, 2);
        fixture.Commit(cancelled.Wire);

        // A non-playing Domain must not consume either pending lane. A short
        // pause resumes the same bounded attempt exactly once, with its true
        // execution tick, rather than leaving a selected held seq unackable.
        fixture.Simulation.SetPaused(true);
        fixture.Control(3, SteeringIntent.Stop, 0, 0); fixture.DrainControls();
        fixture.Split(5);
        uint pausedTick = fixture.Capture().Tick;
        fixture.Call("Step");
        var paused = fixture.Capture();
        Check(paused.Tick == pausedTick && paused.OwnedPrediction!.ProcessedControlSeq == 1 &&
            paused.OwnedPrediction.ProcessedSplitSeq == 2, "A non-advancing Domain Step acknowledged selected inputs");
        Check(!fixture.Peer.HasInput(5, "processed") && !fixture.Peer.HasControl(3, "processed"),
            "Paused actor consumed a pending attempt before its Domain could run");
        fixture.Simulation.SetPaused(false);
        var resumed = fixture.StepAndPublish();
        VerifyWire(fixture, resumed.Wire, resumed.View, 3, 5);
        Check(fixture.Peer.InputCount(5, "processed") == 1 && fixture.Peer.ControlCount(3, "processed") == 1,
            "Short-pause resume lost or duplicated an actual pending attempt");
        fixture.Commit(resumed.Wire);
        var held = fixture.StepAndPublish();
        VerifyWire(fixture, held.Wire, held.View, 3, 5);
        Check(fixture.Peer.InputCount(5, "processed") == 1, "Held resumed movement repeated its reliable split");
        fixture.Commit(held.Wire);

        // Simulate a long paused wall-clock lease with timestamps, not sleeps.
        // Neither queued attempt is consumed while paused; both are explicitly
        // expired on resume, so they never enter the execution watermark.
        fixture.Simulation.SetPaused(true);
        fixture.Control(4, SteeringIntent.SetDirection, 32767, 0); fixture.DrainControls();
        fixture.Split(6, OldStamp());
        fixture.SetSession("LastControlActivity", OldStamp());
        fixture.SetSession("LastActivity", OldStamp());
        fixture.Call("Step");
        Check(fixture.Capture().Tick == held.View.Tick && !fixture.Peer.HasInput(6, "input_expired"),
            "Paused selection consumed a wall-clock-expired input before resume");
        fixture.Simulation.SetPaused(false);
        var longResume = fixture.StepAndPublish();
        VerifyWire(fixture, longResume.Wire, longResume.View, 3, 5);
        Check(fixture.Peer.HasControl(4, "input_expired") && fixture.Peer.HasInput(6, "input_expired") &&
            !fixture.Peer.HasControl(4, "processed") && !fixture.Peer.HasInput(6, "processed"),
            "Long-pause resume replayed inputs beyond their three-second leases");
        Check(OwnedSimulationStateCodec.Decode(longResume.View.OwnedPrediction!.Physics.ToByteArray()).Direction.LengthSquared == 0,
            "Long paused lease revived stale movement");
        fixture.Commit(longResume.Wire);

        // Hash every independently mutable field of the new atomic record.
        var owned = cancelled.View.OwnedPrediction!;
        var altered = owned.Clone(); var physics = altered.Physics.ToByteArray(); physics[^1] ^= 1;
        altered.Physics = ByteString.CopyFrom(physics);
        Check(!CanonicalHash(cancelled.View, altered).Equals(cancelled.View.Hash), "Physics bytes escaped canonical hash");
        altered = owned.Clone(); altered.ProcessedControlSeq++;
        Check(!CanonicalHash(cancelled.View, altered).Equals(cancelled.View.Hash), "Control execution watermark escaped canonical hash");
        altered = owned.Clone(); altered.ProcessedSplitSeq++;
        Check(!CanonicalHash(cancelled.View, altered).Equals(cancelled.View.Hash), "Split execution watermark escaped canonical hash");

        bool refused = false;
        try
        {
            SceneReplication.Capture(fixture.Simulation, fixture.Actor.Spec, 0, null,
                new OwnedPredictionState { Physics = ByteString.CopyFrom(new byte[OwnedSimulationStateCodec.MaxEncodedBytes + 1]) });
        }
        catch (InvalidDataException) { refused = true; }
        Check(refused, "Replication accepted an over-limit owner image");
    }

    private static async Task CheckOmission(bool owned, bool independent, bool watch)
    {
        await using var fixture = await ActorFixture.Create(owned, independent, watch);
        var initial = fixture.Initial;
        Check(initial.Baseline.OwnedPrediction is null, "Spectator/legacy capability received private owned physics");
        Check(initial.Baseline.StateSha256.Equals(CanonicalHash(fixture.Capture(), null)),
            "Omitted feature changed the legacy canonical hash bytes");
        fixture.Commit(initial);
        var next = fixture.StepAndPublish();
        Check(next.Wire.Delta.OwnedPrediction is null && next.View.OwnedPrediction is null &&
            next.Wire.Delta.StateSha256.Equals(CanonicalHash(next.View, null)),
            "Spectator/legacy delta gained owner data or changed the default hash");
    }

    private static async Task CheckColdPausedCheckpoint()
    {
        await using var fixture = await ActorFixture.Create(owned: true, independent: true, watch: false, pausedCheckpoint: true);
        var initial = fixture.Capture();
        VerifyWire(fixture, fixture.Initial, initial, 0, 0);
        Check(OwnedSimulationStateCodec.Decode(initial.OwnedPrediction!.Physics.ToByteArray()).Phase == MatchPhase.Paused,
            "Cold restore did not retain the checkpoint's paused phase");
        fixture.Commit(fixture.Initial);
        fixture.Control(1, SteeringIntent.SetDirection, 32767, 0); fixture.DrainControls();
        fixture.Split(1, OldStamp());
        fixture.SetSession("LastControlActivity", OldStamp());
        fixture.SetSession("LastActivity", OldStamp());
        fixture.Call("Step");
        Check(fixture.Capture().Tick == initial.Tick && !fixture.Peer.HasInput(1, "processed"),
            "Cold paused room consumed an attempt without advancing");
        fixture.Simulation.SetPaused(false);
        var expired = fixture.StepAndPublish();
        VerifyWire(fixture, expired.Wire, expired.View, 0, 0);
        Check(fixture.Peer.HasInput(1, "input_expired") && fixture.Peer.HasControl(1, "input_expired"),
            "Cold paused room ignored the original three-second arrival/control lease");
        fixture.Commit(expired.Wire);
        fixture.Control(2, SteeringIntent.SetDirection, 0, 32767); fixture.DrainControls(); fixture.Split(2);
        var fresh = fixture.StepAndPublish();
        VerifyWire(fixture, fresh.Wire, fresh.View, 2, 2);
        Check(fixture.Peer.InputCount(2, "processed") == 1 && !fixture.Peer.HasInput(1, "processed"),
            "Expired cold-start commands poisoned a fresh post-resume attempt");
    }

    private static void VerifyWire(ActorFixture fixture, Envelope envelope, ViewSnapshot view, uint control, uint split)
    {
        var owned = envelope.Baseline?.OwnedPrediction ?? envelope.Delta?.OwnedPrediction;
        Check(owned is not null && owned.Physics.Length > 0 && owned.Physics.Length <= OwnedSimulationStateCodec.MaxEncodedBytes,
            "Negotiated active owner did not receive a bounded full state");
        var state = OwnedSimulationStateCodec.Decode(owned!.Physics.ToByteArray());
        Check(state.Owner == 0 && state.Tick == envelope.ServerTick && state.AuthoritativeTick == envelope.ServerTick &&
            view.Tick == envelope.ServerTick, "Owner physics and scene were captured at different ticks/owners");
        Check(owned.ProcessedControlSeq == control && owned.ProcessedSplitSeq == split,
            "Scene contains received/queued/terminal rather than executed input sequence");
        Check(owned.Physics.Span.SequenceEqual(OwnedSimulationStateCodec.Encode(fixture.Simulation.CaptureOwnedState(0))),
            "Wire image omitted or changed authoritative owner physics");
        var hash = envelope.Baseline?.StateSha256 ?? envelope.Delta!.StateSha256;
        Check(hash.Equals(CanonicalHash(view, owned)) && hash.Equals(view.Hash),
            "Published scene and owner image are not covered by the same canonical identity");
    }

    private static ByteString CanonicalHash(ViewSnapshot view, OwnedPredictionState? owned)
    {
        var canonical = new CanonicalState { ServerTick = view.Tick, ObservedSlot = view.ObservedSlot,
            View = view.View, OwnedPrediction = owned };
        canonical.Entities.Add(view.OrderedEntities); canonical.Players.Add(view.Players);
        return ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray()));
    }

    private static long OldStamp() => Stopwatch.GetTimestamp() - (long)(Stopwatch.Frequency * 3.25);
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

    private sealed class ActorFixture : IAsyncDisposable
    {
        private readonly ILoggerFactory logs;
        private readonly Task<bool> attachment;
        public readonly RoomActor Actor;
        public readonly BarrierPeer Peer;
        public readonly Envelope Initial;
        public object Session { get; }
        public MatchSimulation Simulation { get; }

        private ActorFixture(ILoggerFactory logs, RoomActor actor, BarrierPeer peer, Task<bool> attachment)
        {
            this.logs = logs; Actor = actor; Peer = peer; this.attachment = attachment;
            Initial = peer.History.Single(message => message.Baseline is not null);
            var sessions = (IDictionary)Field(actor, "sessions")!;
            Session = sessions[peer.Id]!;
            Simulation = (MatchSimulation)Field(actor, "simulation")!;
            Array.Clear(Simulation.VirusActive);
        }

        public static async Task<ActorFixture> Create(bool owned, bool independent, bool watch, bool pausedCheckpoint = false)
        {
            var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Error));
            var peer = new BarrierPeer(owned, independent);
            var id = "OWNED-WIRE-" + Guid.NewGuid().ToString("N");
            MatchSimulationCheckpoint? checkpoint = null;
            if (pausedCheckpoint)
            {
                var source = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4242, players: 1, foodCount: 0,
                    playerStartMass: 30, uniformStartMass: true));
                source.SetHumanControlled(0, true); source.SetPaused(true); checkpoint = source.CaptureCheckpoint();
            }
            var actor = new RoomActor(new RoomSpec(id, id, 1, "free", 1, 0, 30,
                [new MemberSpec("wire-owner", 0, "Owner")], watch, 4242), logs.CreateLogger("owned-wire"),
                checkpoint: checkpoint, admission: checkpoint is null ? null : new RoomAdmissionCheckpoint());
            var claims = new AdmissionClaims(id, 1, watch ? "wire-watch" : "wire-owner", watch ? -1 : 0,
                watch ? "watch" : "player", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, Guid.NewGuid().ToString("N"),watch?"wire-owner":null);
            var attachment = actor.AttachAsync(peer, claims, CancellationToken.None);
            try
            {
                var arrived = await Task.WhenAny(peer.InitialBarrier.Task, attachment).WaitAsync(TimeSpan.FromSeconds(5));
                if (arrived == attachment && !await attachment) throw new InvalidOperationException("Fixture admission rejected before baseline");
                await peer.InitialBarrier.Task.WaitAsync(TimeSpan.FromSeconds(5));
                return new ActorFixture(logs, actor, peer, attachment);
            }
            catch
            {
                peer.Release.Set(); await actor.DisposeAsync(); peer.Dispose(); logs.Dispose(); throw;
            }
        }

        public Envelope Wrap() => new() { ProtocolVersion = 1, RoomId = Initial.RoomId,
            RoomGeneration = Initial.RoomGeneration, SessionGeneration = Initial.SessionGeneration,
            SubscriptionGeneration = Initial.SubscriptionGeneration, BaselineId = SessionUInt("BaselineId") };

        public void Commit(Envelope source)
        {
            var message = Wrap();
            message.Committed = new StateCommitted { StateId = source.Baseline?.StateId ?? source.Delta!.StateId,
                StateSha256 = source.Baseline?.StateSha256 ?? source.Delta!.StateSha256 };
            Call("Handle", Session, message, Stopwatch.GetTimestamp());
            Check((bool)Field(Session, "HasCommittedBaseline")!, "Real actor rejected valid canonical state commit");
        }

        public void Control(uint sequence, SteeringIntent steering, int x, int y)
        {
            var message = Wrap(); message.Control = new ControlFrame { ControlSeq = sequence, Steering = steering,
                DirectionX = x, DirectionY = y };
            Check(Actor.Receive(Peer.Id, message), "Real control inbox refused fixture input");
        }
        public void DrainControls() => Call("DrainControls");
        public void Split(uint sequence, long? enqueuedAt = null)
        {
            var message = Wrap(); message.Split = new SplitFrame { ActionSeq = sequence, DirectionX = 32767 };
            Call("Handle", Session, message, enqueuedAt ?? Stopwatch.GetTimestamp());
        }
        public ViewSnapshot Capture() => (ViewSnapshot)Call("CaptureView", Session, null)!;
        public (Envelope Wire, ViewSnapshot View) StepAndPublish()
        {
            Call("Step");
            var view = Capture();
            Call("Publish", Session);
            var message = Peer.History.LastOrDefault(value => value.Delta is not null && value.ServerTick == view.Tick);
            Check(message is not null, "Real actor did not publish the selected post-step scene");
            return (message!, view);
        }
        public uint SessionUInt(string name) => (uint)Field(Session, name)!;
        public void SetSession(string name, object value) => FindField(Session.GetType(), name).SetValue(Session, value);
        public object? Call(string method, params object?[] arguments)
        {
            try { return typeof(RoomActor).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Actor, arguments); }
            catch (TargetInvocationException error) when (error.InnerException is not null)
            { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        }
        private static object? Field(object value, string name) => FindField(value.GetType(), name).GetValue(value);
        private static FieldInfo FindField(Type type, string name) => type.GetField(name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Fixture field missing: " + name);
        public async ValueTask DisposeAsync()
        {
            // Cancel first, then release the original actor continuation. It
            // cannot race with any assertion or another manual step now.
            var stopping = Actor.DisposeAsync().AsTask();
            Peer.Release.Set();
            try { await stopping.WaitAsync(TimeSpan.FromSeconds(5)); await attachment.WaitAsync(TimeSpan.FromSeconds(5)); }
            finally { Peer.Dispose(); logs.Dispose(); }
        }
    }

    private sealed class BarrierPeer(bool owned, bool independent) : IRoomPeer, IDisposable
    {
        private int blocked;
        public readonly ConcurrentQueue<Envelope> History = new();
        public readonly TaskCompletionSource InitialBarrier = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim Release = new();
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool SupportsLatestState => false;
        public bool SupportsCompactDeltas => true;
        public bool SupportsIndependentControls => independent;
        public bool SupportsOwnedPrediction => owned;
        public bool Send(byte[] bytes)
        {
            var message = Envelope.Parser.ParseFrom(bytes); History.Enqueue(message);
            if (message.Baseline is not null && Interlocked.CompareExchange(ref blocked, 1, 0) == 0)
            {
                InitialBarrier.TrySetResult();
                Check(Release.Wait(TimeSpan.FromSeconds(30)), "Manual actor baseline barrier was not released");
            }
            return true;
        }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public bool HasInput(uint sequence, string result) => History.Any(message => message.InputResult?.InputSeq == sequence && message.InputResult.Result == result);
        public bool HasControl(uint sequence, string result) => History.Any(message => message.ControlResult?.ControlSeq == sequence && message.ControlResult.Result == result);
        public int InputCount(uint sequence, string result) => History.Count(message => message.InputResult?.InputSeq == sequence && message.InputResult.Result == result);
        public int ControlCount(uint sequence, string result) => History.Count(message => message.ControlResult?.ControlSeq == sequence && message.ControlResult.Result == result);
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
        public void Dispose() { Release.Set(); Release.Dispose(); Lifetime.Dispose(); }
    }
}
