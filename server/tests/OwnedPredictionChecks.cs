using System.Diagnostics;
using Ball.Domain;
#if !OWNED_DOMAIN_ONLY
using System.Collections.Concurrent;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
#endif

// Differential tests use the real full-world authority on one side and the
// isolated owned kernel on the other. No expected movement formula is copied.
// This validates shared-Domain movement, not the full original native world,
// cross-runtime determinism, or speculative ownership of action births.
public static class OwnedPredictionChecks
{
    public static Task Run()
    {
        RunDomain();
#if !OWNED_DOMAIN_ONLY
        return RunWire();
#else
        return Task.CompletedTask;
#endif
    }

    public static void RunDomain()
    {
        int steps = 0;
        foreach (float mass in new[] { 50f, 4000f })
            steps += CheckMovement(mass, false);
        steps += CheckMovement(400f, true);
        CheckCodecAndAtomicity();
        CheckGuards();
        Console.WriteLine("OWNED_PREDICTION_DOMAIN_CHECKS PASS differential_steps=" + steps +
            " turn_stop_quantized_motion confirmed_fragments codec_nonfinite_bounds atomic_failure lead_limit");
    }

    private static MatchSimulation EmptyWorld(float mass = 100, int players = 3, int owner = 2)
    {
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4417, duration: 120,
            players: players, foodCount: 0, playerStartMass: mass, uniformStartMass: true));
        for (int p = 0; p < players; p++)
        {
            simulation.SetHumanControlled(p, true);
            var body = simulation.Bodies[p * 16];
            body.Position = body.Previous = p == owner ? new V2(210, 210) : new V2(20 + p * 25, 20);
            body.Velocity = body.LastVelocity = body.Impulse = body.Steering = new V2();
            body.MergeAt = 1000;
            simulation.Bodies[p * 16] = body;
        }
        Array.Clear(simulation.VirusActive);
        return simulation;
    }

    private static PlayerCommand Motion(int step)
    {
        // These directions are the exact values reconstructed from the wire,
        // including an analog direction and a full centered stop.
        return (step % 64) switch
        {
            < 12 => new PlayerCommand { Direction = new V2(1, 0) },
            < 24 => new PlayerCommand { Direction = new V2(0, 1) },
            < 36 => new PlayerCommand(),
            < 48 => new PlayerCommand { Direction = new V2(-1, 0) },
            < 56 => new PlayerCommand { Direction = new V2(8192f / 32767f, -16384f / 32767f) },
            _ => new PlayerCommand()
        };
    }

    private static int CheckMovement(float mass, bool confirmedFragments)
    {
        const int owner = 2;
        var authority = EmptyWorld(mass);
        var commands = new PlayerCommand[3];
        if (confirmedFragments)
        {
            commands[owner] = new PlayerCommand { Direction = new V2(1, 0) };
            authority.Step(commands);
            commands[owner].Split = true;
            authority.Step(commands);
            commands[owner].Split = false;
            for (int i = 0; i < 4; i++) authority.Step(commands);
            Check(authority.CaptureOwnedState(owner).FragmentCount == 2, "Owned movement fixture did not create two confirmed fragments");
        }
        var predictor = new OwnedPredictionSimulation();
        for (int i = 0; i < 160; i++)
        {
            // Reset from actual authority periodically; each independent run
            // remains within the bounded prediction horizon and crosses many
            // 25-tick decay boundaries without importing any foreign physics.
            if (i % 8 == 0)
                predictor.Install(OwnedSimulationStateCodec.Decode(OwnedSimulationStateCodec.Encode(authority.CaptureOwnedState(owner))));
            var command = Motion(i);
            commands[owner] = command;
            Array.Clear(authority.VirusActive);
            authority.Step(commands);
            Check(predictor.Step(command, predictor.Tick + 1), "Owned movement unexpectedly refused a valid next tick");
            SamePhysics(authority.CaptureOwnedState(owner), predictor.Capture(), "movement tick " + authority.Tick);
        }
        return 160;
    }

    private static void SamePhysics(OwnedSimulationState expected, OwnedSimulationState actual, string context)
    {
        Check(expected.Tick == actual.Tick && expected.Owner == actual.Owner && expected.SpawnVersion == actual.SpawnVersion &&
            expected.FragmentCount == actual.FragmentCount && expected.CollisionFragmentCount == actual.CollisionFragmentCount,
            context + ": owned identity/counts differ");
        Same(expected.Direction, actual.Direction, context + " direction");
        Same(expected.Center, actual.Center, context + " center");
        Same(expected.MovementTarget, actual.MovementTarget, context + " target");
        Same(expected.PlayerMass, actual.PlayerMass, context + " player mass");
        Same(expected.FeedAt, actual.FeedAt, context + " feed deadline");
        for (int i = 0; i < 16; i++)
        {
            var a = expected.BodyAt(i); var b = actual.BodyAt(i);
            Check(a.Active == b.Active && a.Owner == b.Owner && a.ExternalId == b.ExternalId && a.Generation == b.Generation,
                context + ": body identity/lifetime differs at " + i);
            Same(a.Mass, b.Mass, context + " body mass"); Same(a.MergeAt, b.MergeAt, context + " merge deadline");
            Same(a.Position, b.Position, context + " body position"); Same(a.Previous, b.Previous, context + " previous position");
            Same(a.Velocity, b.Velocity, context + " velocity"); Same(a.LastVelocity, b.LastVelocity, context + " saved velocity");
            Same(a.Impulse, b.Impulse, context + " impulse"); Same(a.Steering, b.Steering, context + " steering");
        }
    }

    private static void CheckCodecAndAtomicity()
    {
        var authority = EmptyWorld(); var state = authority.CaptureOwnedState(2);
        byte[] bytes = OwnedSimulationStateCodec.Encode(state);
        Check(bytes.Length > 1000 && bytes.Length <= OwnedSimulationStateCodec.MaxEncodedBytes, "Owned payload size is unbounded/unexpected");
        var copy = state.CopyBodies(); copy[0].Position = new V2(1, 1);
        Same(state.BodyAt(0).Position, authority.Bodies[32].Position, "Owned snapshot array alias");
        Check(bytes.SequenceEqual(OwnedSimulationStateCodec.Encode(OwnedSimulationStateCodec.Decode(bytes))), "Owned codec roundtrip changed complete bytes");
        var predictor = new OwnedPredictionSimulation(); predictor.Install(state);
        byte[] before = OwnedSimulationStateCodec.Encode(predictor.Capture());
        var invalid = new List<byte[]> { Array.Empty<byte>(), bytes[..7], bytes[..^1], bytes.Concat(new byte[] { 0 }).ToArray(), new byte[OwnedSimulationStateCodec.MaxEncodedBytes + 1] };
        void Corrupt(int offset, byte[] value) { var x = (byte[])bytes.Clone(); value.CopyTo(x, offset); invalid.Add(x); }
        // Published codec v1 header/field offsets, exercised as untrusted wire
        // bytes. These do not derive any expected gameplay trajectory.
        Corrupt(0, BitConverter.GetBytes(0)); // magic
        Corrupt(8, BitConverter.GetBytes(MatchSimulation.PhysicsRevision + 1));
        Corrupt(12, BitConverter.GetBytes(-1)); // tick
        Corrupt(20, BitConverter.GetBytes(-1)); // owner
        Corrupt(24, BitConverter.GetBytes(65)); // player count
        Corrupt(40, BitConverter.GetBytes(float.NaN)); // duration
        Corrupt(44, BitConverter.GetBytes(float.PositiveInfinity)); // direction.x
        Corrupt(52, BitConverter.GetBytes(float.NegativeInfinity)); // center.x
        Corrupt(80, BitConverter.GetBytes(float.NaN)); // aggregate mass
        Corrupt(96, [2]); // canonical bool
        Corrupt(111, BitConverter.GetBytes(17)); // exact owned body count
        Corrupt(124, BitConverter.GetBytes(float.NaN)); // first body mass
        foreach (byte[] malformed in invalid)
        {
            Check(!OwnedSimulationStateCodec.TryDecode(malformed, out var rejected) && rejected is null, "Invalid owned bytes were accepted");
            MustReject(() => predictor.Install(OwnedSimulationStateCodec.Decode(malformed)), "Invalid owned install did not reject");
            Check(before.SequenceEqual(OwnedSimulationStateCodec.Encode(predictor.Capture())), "Failed owned install mutated the live prediction");
        }
        var invalidCommands = new[] {
            new PlayerCommand { Direction = new V2(float.NaN,0) },
            new PlayerCommand { Direction = new V2(float.PositiveInfinity,0) },
            new PlayerCommand { HasSplitDirection=true, SplitDirection = new V2(0,float.NaN) },
            new PlayerCommand { SplitRatio=float.NaN }
        };
        foreach (var command in invalidCommands)
        {
            MustReject(() => predictor.Step(command, predictor.Tick + 1), "Nonfinite owned command accepted");
            Check(before.SequenceEqual(OwnedSimulationStateCodec.Encode(predictor.Capture())), "Invalid owned command partially advanced state");
        }
        MustReject(() => predictor.Step(new PlayerCommand(), predictor.Tick + 2), "Owned clock gap accepted");
        Check(before.SequenceEqual(OwnedSimulationStateCodec.Encode(predictor.Capture())), "Invalid clock partially advanced state");
        MustReject(() => predictor.Install(null!), "Null install accepted");
        Check(before.SequenceEqual(OwnedSimulationStateCodec.Encode(predictor.Capture())), "Null install cleared valid prediction");
    }

    private static void CheckGuards()
    {
        var authority = EmptyWorld(); var predictor = new OwnedPredictionSimulation(); predictor.Install(authority.CaptureOwnedState(2));
        for (int i = 0; i < OwnedSimulationState.MaxLeadSteps; i++) Check(predictor.Step(Motion(i), predictor.Tick + 1), "Bounded lead ended early");
        byte[] before = OwnedSimulationStateCodec.Encode(predictor.Capture());
        Check(!predictor.Step(Motion(0), predictor.Tick + 1), "Owned prediction exceeded its authoritative lead bound");
        Check(before.SequenceEqual(OwnedSimulationStateCodec.Encode(predictor.Capture())), "Refused lead limit mutated state");
        authority.SetHumanControlled(2, false); predictor.Install(authority.CaptureOwnedState(2));
        before = OwnedSimulationStateCodec.Encode(predictor.Capture());
        Check(!predictor.Step(Motion(0), predictor.Tick + 1), "Owned predictor advanced an AI owner");
        Check(before.SequenceEqual(OwnedSimulationStateCodec.Encode(predictor.Capture())), "AI-owner refusal mutated state");
    }

#if !OWNED_DOMAIN_ONLY
    public static async Task RunWire()
    {
        CheckWireAtomicity();
        CheckClientMovement();
        await CheckActorWatermarks();
        Console.WriteLine("OWNED_PREDICTION_WIRE_CHECKS PASS canonical_hash binary_atomicity queued_action_not_ack invalid_split_attempt coalesced_control precommit_reject replacement_session");
    }

    private static RoomSpec Spec(string id, float mass = 32) => new(id, id, 1, "free", 1, 0, mass,
        [new MemberSpec("owned-player", 0, "Owned")], true, 4417);
    private static OwnedPredictionState Physics(MatchSimulation simulation, uint control = 0, uint split = 0) => new()
    { Physics = ByteString.CopyFrom(OwnedSimulationStateCodec.Encode(simulation.CaptureOwnedState(0))), ProcessedControlSeq = control, ProcessedSplitSeq = split };
    private static Envelope SceneEnvelope(RoomSpec spec, uint tick) => new() { ProtocolVersion = 1, RoomId = spec.RoomId,
        RoomGeneration = spec.RoomGeneration, SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1, ServerTick = tick };

    private static void CheckWireAtomicity()
    {
        var simulation = EmptyWorld(players: 1, owner: 0); var spec = Spec("OWNED-ATOMIC", 100);
        var first = SceneReplication.Capture(simulation, spec, 0, null, Physics(simulation));
        var baseline = SceneEnvelope(spec, (uint)simulation.Tick);
        baseline.Baseline = SceneReplication.Baseline(first, simulation, 0, 1);
        baseline.Baseline.IndependentControls = true;
        var client = new ReplicatedScene(); client.Apply(Envelope.Parser.ParseFrom(baseline.ToByteArray()));
        Check(client.OwnedState is not null && client.ProcessedOwnedControlSequence == 0, "Owned baseline did not commit");
        simulation.Step(new[] { new PlayerCommand { Direction = new V2(1, 0) } });
        var valid = SceneReplication.Capture(simulation, spec, 0, first.View, Physics(simulation, 1));
        var delta = SceneEnvelope(spec, (uint)simulation.Tick);
        delta.Delta = SceneReplication.Delta(first, valid, simulation, 1, 2, true);
        var tampered = delta.Clone(); tampered.Delta.OwnedPrediction.ProcessedControlSeq++;
        var before = client.OwnedState!.Encode(); var oldBody = client.Bodies[0];
        MustReject(() => client.Apply(Envelope.Parser.ParseFrom(tampered.ToByteArray())), "Unhashed owned watermark mutation accepted");
        Check(client.StateId == 1 && before.SequenceEqual(client.OwnedState!.Encode()), "Hash failure changed committed owner state");
        Same(oldBody.Position, client.Bodies[0].Position, "Hash failure changed committed body");
        var bad = Physics(simulation, 1); byte[] broken = bad.Physics.ToByteArray(); BitConverter.GetBytes(float.NaN).CopyTo(broken, 124);
        bad.Physics = ByteString.CopyFrom(broken);
        var invalid = SceneReplication.Capture(simulation, spec, 0, first.View, bad);
        var poison = SceneEnvelope(spec, (uint)simulation.Tick);
        poison.Delta = SceneReplication.Delta(first, invalid, simulation, 1, 2, true);
        MustReject(() => client.Apply(Envelope.Parser.ParseFrom(poison.ToByteArray())), "Correctly hashed nonfinite owned image accepted");
        Check(client.StateId == 1 && before.SequenceEqual(client.OwnedState!.Encode()), "Binary failure changed committed owner state");
        client.Apply(Envelope.Parser.ParseFrom(delta.ToByteArray()));
        Check(client.StateId == 2 && client.ProcessedOwnedControlSequence == 1 && client.OwnedState!.Tick == simulation.Tick,
            "Valid state failed after rejecting poisoned candidate");
        var old = SceneReplication.Capture(simulation, spec, 0, first.View);
        Check(!old.Hash.Equals(valid.Hash), "Owned physics was excluded from canonical hash");
    }

    private static void CheckClientMovement()
    {
        const double arrival = 100;
        var source = EmptyWorld(players: 1, owner: 0); var commands = new[] { new PlayerCommand { Direction = new V2(1, 0) } };
        for (int i = 0; i < 10; i++) source.Step(commands);
        var checkpoint = source.CaptureCheckpoint(); var spec = Spec("OWNED-CLIENT", 100);
        var view = SceneReplication.Capture(source, spec, 0, null, Physics(source));
        var envelope = SceneEnvelope(spec, (uint)source.Tick); envelope.Baseline = SceneReplication.Baseline(view, source, 0, 1);
        envelope.Baseline.IndependentControls = true;
        var scene = new ReplicatedScene(); scene.Apply(Envelope.Parser.ParseFrom(envelope.ToByteArray()));
        var olderScene = new ReplicatedScene(); olderScene.Apply(Envelope.Parser.ParseFrom(envelope.ToByteArray()));
        byte[] canonical = scene.OwnedState!.Encode(); V2 oldPosition = scene.Bodies[0].Position;
        foreach (bool stop in new[] { false, true })
        {
            var prediction = new NetworkOwnedPrediction(); prediction.Capture(scene, arrival, .08);
            prediction.Submit(new ControlFrame { ControlSeq = 1, Steering = stop ? SteeringIntent.Stop : SteeringIntent.SetDirection,
                DirectionY = stop ? 0 : 32767, FeedHeld = true }, arrival + .001);
            prediction.Advance(arrival + .04);
            Check(prediction.TryBodySample(0, out var sample) && !prediction.TryBodySample(16, out _) && prediction.ControlsSlot(0),
                "Verified own motion did not produce a scoped render sample");
            var reference = EmptyWorld(players: 1, owner: 0); reference.RestoreCheckpoint(checkpoint);
            commands[0] = stop ? new PlayerCommand() : new PlayerCommand { Direction = new V2(0, 1) };
            reference.Step(commands); reference.Step(commands);
            Check((sample.Position - reference.Bodies[0].Position).Length < .0002f &&
                (sample.Velocity - reference.Bodies[0].Velocity).Length < .0002f,
                "Pending turn/stop failed to replay actual owned motion before a new authority scene");
            Check(sample.Generation == scene.Bodies[0].Generation && sample.Mass == scene.Bodies[0].Mass,
                "Motion-only sample changed authoritative life or mass");
            Check(canonical.SequenceEqual(scene.OwnedState.Encode()) && oldPosition.Equals(scene.Bodies[0].Position),
                "Local movement prediction mutated the canonical authority scene");
            prediction.Advance(double.NaN);
            Check(!prediction.TryBodySample(0, out _), "Nonfinite local clock left a render sample active");
            prediction.Advance(arrival + NetworkOwnedPrediction.MaxStateSilenceSeconds + .001);
            Check(!prediction.TryBodySample(0, out _), "Expired authority state remained eligible for owned sampling");
        }
        var pending = new NetworkOwnedPrediction(); pending.Capture(scene, arrival, .08);
        var first = new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection, DirectionY = 32767 };
        pending.Submit(first, arrival + .001); pending.Submit(first.Clone(), arrival + .002);
        pending.Submit(new ControlFrame { ControlSeq = 2, Steering = SteeringIntent.Stop }, arrival + .003);
        Check(pending.PendingControlCount == 2, "Duplicate same wire sequence consumed prediction history");
        commands[0] = new PlayerCommand { Direction = new V2(0, 1) }; source.Step(commands);
        var current = SceneReplication.Capture(source, spec, 0, view.View, Physics(source, 1));
        var delta = SceneEnvelope(spec, (uint)source.Tick); delta.Delta = SceneReplication.Delta(view, current, source, 1, 2, false);
        scene.Apply(Envelope.Parser.ParseFrom(delta.ToByteArray())); pending.Capture(scene, arrival + .04, .08);
        Check(pending.PendingControlCount == 1, "Applied control ACK incorrectly removed a newer pending Stop");
        pending.Capture(olderScene, arrival + .05, .08);
        Check(pending.PendingControlCount == 1, "Older authority scene retired a pending wire control");
        for (uint i = 3; i <= 1000; i++) pending.Submit(new ControlFrame { ControlSeq = i, Steering = SteeringIntent.Stop }, arrival + .05 + i * .000001);
        Check(pending.PendingControlCount == 128, "Coalesced local control history was not bounded");
        pending.Capture(scene, double.PositiveInfinity, .08);
        Check(!pending.TryBodySample(0, out _), "Nonfinite authority arrival left sampling enabled");
        pending.Reset(); Check(pending.PendingControlCount == 0 && !pending.TryBodySample(0, out _), "Session reset retained prediction state");
        var legacyView = SceneReplication.Capture(source, spec, 0, null);
        var explicitNull = SceneReplication.Capture(source, spec, 0, null, null);
        var legacyEnvelope = SceneEnvelope(spec, (uint)source.Tick); legacyEnvelope.Baseline = SceneReplication.Baseline(legacyView, source, 0, 1);
        Check(legacyView.OwnedPrediction is null && explicitNull.Hash.Equals(legacyView.Hash) && legacyEnvelope.Baseline.OwnedPrediction is null,
            "Legacy feature-off canonical bytes/hash changed");
        var legacyScene = new ReplicatedScene(); legacyScene.Apply(legacyEnvelope);
        pending.Capture(legacyScene, arrival, .08); pending.Advance(arrival + .04);
        Check(!pending.TryBodySample(0, out _), "Legacy scene enabled private owned prediction");
    }

    private static async Task CheckActorWatermarks()
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        using var peer = new PredictionPeer { AutoCommit = false };
        await using var actor = new RoomActor(Spec("OWNED-ACKS"), logs.CreateLogger("owned-acks")); peer.Actor = actor;
        Check(await actor.AttachAsync(peer, Claims(actor, "owned-player", 0, "player", "owned-ticket"), CancellationToken.None), "Owned actor attach failed");
        var baseline = await peer.WaitFor(e => e.Baseline is not null);
        Check(baseline.Baseline.OwnedPrediction is not null && baseline.Baseline.OwnedPrediction.ProcessedSplitSeq == 0,
            "Negotiated owned baseline absent or acknowledged unsent action");
        var early = peer.Wrap(baseline); early.Split = new SplitFrame { ActionSeq = 1, DirectionX = 32767 }; actor.Receive(peer.Id, early);
        var rejected = await peer.WaitFor(e => e.InputResult?.InputSeq == 1);
        Check(rejected.InputResult.Result == "resync_rejected" && rejected.InputResult.AppliedTick == 0, "Precommit action was not terminally rejected");
        peer.AutoCommit = true; peer.Commit(baseline);
        await Until(() => actor.CurrentTick > baseline.ServerTick + 1, "owned initial commit");
        var move = peer.Wrap(baseline); move.Control = new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection, DirectionX = 32767 };
        peer.PauseWarmup = true; actor.Receive(peer.Id, move);
        try
        {
            await peer.WarmupApplied.Task.WaitAsync(TimeSpan.FromSeconds(4));
            for (uint seq = 2; seq <= 4; seq++)
            {
                var split = peer.Wrap(baseline); split.Split = new SplitFrame { ActionSeq = seq, DirectionX = 32767 }; actor.Receive(peer.Id, split);
            }
            for (uint seq = 2; seq <= 200; seq++)
            {
                var stop = peer.Wrap(baseline); stop.Control = new ControlFrame { ControlSeq = seq, Steering = SteeringIntent.Stop }; actor.Receive(peer.Id, stop);
            }
            var stale = peer.Wrap(baseline); stale.Control = new ControlFrame { ControlSeq = 199, Steering = SteeringIntent.SetDirection, DirectionY = 32767 }; actor.Receive(peer.Id, stale);
        }
        finally { peer.ReleaseWarmup.Set(); }
        var one = await peer.WaitFor(e => e.InputResult?.InputSeq == 2);
        var two = await peer.WaitFor(e => e.InputResult?.InputSeq == 3);
        var three = await peer.WaitFor(e => e.InputResult?.InputSeq == 4);
        var final = await peer.WaitFor(e => e.Delta?.OwnedPrediction?.ProcessedSplitSeq == 4);
        Check(one.InputResult.Result == "processed" && two.InputResult.Result == "processed" && three.InputResult.Result == "processed" &&
            one.InputResult.AppliedTick < two.InputResult.AppliedTick && two.InputResult.AppliedTick < three.InputResult.AppliedTick,
            "Reliable queued action attempts did not execute once per distinct tick");
        var atOne = peer.History.FirstOrDefault(e => e.ServerTick == one.InputResult.AppliedTick && e.Delta?.OwnedPrediction is not null);
        Check(atOne is not null && atOne.Delta.OwnedPrediction.ProcessedSplitSeq == 2,
            "Scene acknowledged a future queued split or failed to resolve the current invalid-mass attempt");
        Check(atOne!.Delta.OwnedPrediction.ProcessedControlSeq == 200, "Latest Stop control was not tied to its actual execution snapshot");
        var state = OwnedSimulationStateCodec.Decode(atOne.Delta.OwnedPrediction.Physics.ToByteArray());
        Check(state.FragmentCount == 1 && state.Direction.LengthSquared == 0, "Invalid split created a body or stale control revived motion");
        Check(final.Delta.OwnedPrediction.ProcessedSplitSeq == 4, "Final execution watermark missing");
        using var replacement = new PredictionPeer { AutoCommit = true }; replacement.Actor = actor;
        Check(await actor.AttachAsync(replacement, Claims(actor, "owned-player", 0, "player", "owned-replacement"), CancellationToken.None), "Replacement attach failed");
        var fresh = await replacement.WaitFor(e => e.Baseline is not null);
        Check(fresh.SessionGeneration > baseline.SessionGeneration && fresh.Baseline.OwnedPrediction.ProcessedControlSeq == 0 &&
            fresh.Baseline.OwnedPrediction.ProcessedSplitSeq == 0 && peer.CloseReason == "replaced_session", "Old sequence watermarks contaminated new session");
        actor.Receive(peer.Id, move); actor.Receive(peer.Id, early);
        await Until(() => actor.CurrentTick > fresh.ServerTick + 2, "replacement old-peer exclusion");
        Check(replacement.CloseReason is null && replacement.History.Where(e => e.Delta?.OwnedPrediction is not null)
            .All(e => e.Delta.OwnedPrediction.ProcessedControlSeq == 0 && e.Delta.OwnedPrediction.ProcessedSplitSeq == 0),
            "Retired peer packets acknowledged inputs in the new generation");
        using var watcher = new PredictionPeer { AutoCommit = true }; watcher.Actor = actor;
        Check(await actor.AttachAsync(watcher, Claims(actor, "owned-watcher", -1, "watch", "owned-watch-ticket"), CancellationToken.None), "Watcher attach failed");
        var watchBaseline = await watcher.WaitFor(e => e.Baseline is not null);
        Check(watchBaseline.Baseline.OwnedPrediction is null, "Spectator received another player's private owned physics");
    }
    private static AdmissionClaims Claims(RoomActor actor, string account, int slot, string role, string ticket) => new(actor.Spec.RoomId,
        actor.Spec.RoomGeneration, account, slot, role, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, ticket,role=="watch"?actor.Spec.Members[0].AccountId:null);
    private sealed class PredictionPeer : IRoomPeer, IDisposable
    {
        private readonly ConcurrentQueue<Envelope> messages = new();
        public readonly ConcurrentQueue<Envelope> History = new();
        public RoomActor Actor = null!;
        public bool AutoCommit, PauseWarmup;
        public readonly TaskCompletionSource<bool> WarmupApplied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim ReleaseWarmup = new();
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool SupportsLatestState => false;
        public bool SupportsCompactDeltas => true;
        public bool SupportsIndependentControls => true;
        public bool SupportsOwnedPrediction => true;
        public Envelope Wrap(Envelope source) => new() { ProtocolVersion = 1, RoomId = source.RoomId, RoomGeneration = source.RoomGeneration,
            SessionGeneration = source.SessionGeneration, SubscriptionGeneration = source.SubscriptionGeneration, BaselineId = source.BaselineId };
        public void Commit(Envelope message)
        {
            var result = Wrap(message); result.Committed = new StateCommitted { StateId = message.Baseline?.StateId ?? message.Delta.StateId,
                StateSha256 = message.Baseline?.StateSha256 ?? message.Delta.StateSha256 }; Actor.Receive(Id, result);
        }
        public bool Send(byte[] bytes)
        {
            var message = Envelope.Parser.ParseFrom(bytes); History.Enqueue(message); messages.Enqueue(message);
            if (AutoCommit && (message.Baseline is not null || message.Delta is not null)) Commit(message);
            if (PauseWarmup && message.ControlResult?.ControlSeq == 1)
            {
                PauseWarmup = false; WarmupApplied.TrySetResult(true);
                Check(ReleaseWarmup.Wait(TimeSpan.FromSeconds(4)), "Owned fixture warmup release timed out");
            }
            return true;
        }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason ??= reason; try { Lifetime.Cancel(); } catch (ObjectDisposedException) { } }
        public async Task<Envelope> WaitFor(Func<Envelope, bool> predicate)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < 5)
            {
                while (messages.TryDequeue(out var message)) if (predicate(message)) return message;
                await Task.Delay(2);
            }
            throw new TimeoutException("Owned peer response missing: " + CloseReason);
        }
        public void Dispose() { ReleaseWarmup.Set(); ReleaseWarmup.Dispose(); Lifetime.Dispose(); }
    }
    private static async Task Until(Func<bool> condition, string context)
    {
        var clock = Stopwatch.StartNew();
        while (!condition()) { Check(clock.Elapsed.TotalSeconds < 5, "Owned check timed out: " + context); await Task.Delay(2); }
    }
#endif
    private static void Same(float a, float b, string reason) => Check(BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b), reason);
    private static void Same(V2 a, V2 b, string reason) { Same(a.X, b.X, reason + " x"); Same(a.Y, b.Y, reason + " y"); }
    private static void MustReject(Action action, string reason)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException) { return; }
        throw new InvalidOperationException(reason);
    }
    private static void Check(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
}
