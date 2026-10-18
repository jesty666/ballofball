using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// Shared presentation API checks. These exercise actual committed replication
// and physics samples, not Unity renderer submission or touch-to-photon timing.
public static class OwnedPresentationBridgeChecks
{
    private const int Owner = 1, Slot = Owner * 16;
    private const double Arrival = 100;

    public static void Run()
    {
        RoundTripUsesLastRenderedPoint();
        RejectsInvalidBridges();
        BufferedLifeIsTheActuallySampledLife();
        Console.WriteLine("OWNED_PRESENTATION_BRIDGE_CHECKS PASS owned_buffered_owned_first_frame_continuity actual_buffered_life finite_scope_distance_guards canonical_unchanged shared_api_only");
    }

    private sealed class Fixture
    {
        public readonly MatchSimulation Source;
        public readonly ReplicatedScene Scene = new();
        public readonly NetworkPresentation Buffered = new();
        public readonly NetworkOwnedPrediction Owned = new();
        private readonly RoomSpec spec = new("OWNED-BRIDGE", "OWNED-BRIDGE", 1, "free", 2, 0, 100,
            [new MemberSpec("bridge-other", 0, "Other"), new MemberSpec("bridge-owner", Owner, "Owner")], true, 4417);
        private ViewSnapshot view;
        public Envelope Envelope { get; private set; }

        public Fixture()
        {
            Source = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4417, duration: 120,
                players: 2, foodCount: 0, playerStartMass: 100, uniformStartMass: true));
            for (int p = 0; p < 2; p++)
            {
                Source.SetHumanControlled(p, true);
                var body = Source.Bodies[p * 16];
                body.Position = body.Previous = new V2(125 + (1 - p) * 20, 125);
                body.Velocity = body.LastVelocity = body.Impulse = body.Steering = new V2();
                body.MergeAt = 1000;
                Source.Bodies[p * 16] = body;
            }
            Array.Clear(Source.VirusActive);
            for (int i = 0; i < 10; i++) Step();
            var owned = Physics();
            view = SceneReplication.Capture(Source, spec, Owner, null, owned);
            Envelope = Header(); Envelope.Baseline = SceneReplication.Baseline(view, Source, Owner, 1);
            Envelope.Baseline.IndependentControls = true;
            Scene.Apply(Ball.Network.V1.Envelope.Parser.ParseFrom(Envelope.ToByteArray()));
            Buffered.Capture(Scene, Arrival); Owned.Capture(Scene, Arrival, .08);
            Buffered.Advance(Arrival + .05); Owned.Advance(Arrival + .05);
        }

        public void Step() => Source.Step([new PlayerCommand(), new PlayerCommand { Direction = new V2(1, 0) }]);
        private OwnedPredictionState Physics() => new() { Physics = ByteString.CopyFrom(Source.CaptureOwnedState(Owner).Encode()) };
        private Envelope Header() => new() { ProtocolVersion = 1, RoomId = spec.RoomId, RoomGeneration = 1,
            SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1, ServerTick = (uint)Source.Tick };
        public void Publish(double arrival)
        {
            var next = SceneReplication.Capture(Source, spec, Owner, view.View, Physics());
            var envelope = Header(); envelope.Delta = SceneReplication.Delta(view, next, Source, Scene.StateId, Scene.StateId + 1);
            Scene.Apply(Ball.Network.V1.Envelope.Parser.ParseFrom(envelope.ToByteArray()));
            view = next; Envelope = envelope;
            Buffered.Capture(Scene, arrival); Owned.Capture(Scene, arrival, .08);
        }
        public NetworkPresentation.BodyPresentationSample BufferedSample()
        {
            Check(Buffered.TryBodySample(Slot, true, out var sample), "Missing actual buffered owned-time sample");
            return sample;
        }
        public Body OwnedSample()
        {
            Check(Owned.TryBodySample(Slot, out var body), "Missing active owned prediction sample");
            return body;
        }
    }

    private static void RoundTripUsesLastRenderedPoint()
    {
        var f = new Fixture(); var canonical = new Canonical(f);
        f.Owned.Advance(Arrival + .08); f.Buffered.Advance(Arrival + .08);
        var ownedRendered = f.OwnedSample(); var bufferedBefore = f.BufferedSample();
        Check((ownedRendered.Position - bufferedBefore.Position).Length > .1f,
            "Bridge fixture has no actual difference between prediction and buffered trajectories");
        Check(f.Buffered.BridgeOwnedFromRendered(Slot, ownedRendered.Generation, ownedRendered.Position),
            "Same-life owned-to-buffered bridge was rejected");
        Near(f.BufferedSample().Position, ownedRendered.Position, "First buffered frame changed last rendered owned position");
        // Advance the genuine buffered history once. Re-entry must use this
        // actual displayed point, not a raw/canonical position or old sample.
        f.Buffered.Advance(Arrival + .096); f.Owned.Advance(Arrival + .096);
        var bufferedRendered = f.BufferedSample();
        Check(f.Owned.BridgeFromRendered(Slot, bufferedRendered.LifeGeneration, bufferedRendered.Position),
            "Same-life buffered-to-owned bridge was rejected");
        Near(f.OwnedSample().Position, bufferedRendered.Position, "First owned frame changed last rendered buffered position");
        f.Owned.Advance(Arrival + .112);
        Check(Finite(f.OwnedSample().Position) && (f.OwnedSample().Position - bufferedRendered.Position).Length < .5f,
            "Bridge produced a nonfinite or unbounded next movement sample");
        canonical.Unchanged(f);
    }

    private static void RejectsInvalidBridges()
    {
        var f = new Fixture(); var canonical = new Canonical(f);
        var buffered = f.BufferedSample(); var predicted = f.OwnedSample();
        var points = new[] { new V2(float.NaN, 125), new V2(125, float.NaN),
            new V2(float.PositiveInfinity, 125), new V2(125, float.NegativeInfinity) };
        foreach (var point in points)
        {
            Check(!f.Buffered.BridgeOwnedFromRendered(Slot, buffered.LifeGeneration, point), "Buffered bridge accepted nonfinite position");
            Check(!f.Owned.BridgeFromRendered(Slot, predicted.Generation, point), "Owned bridge accepted nonfinite position");
        }
        foreach (int index in new[] { -1, 0, Slot + 1, 32 })
        {
            Check(!f.Buffered.BridgeOwnedFromRendered(index, buffered.LifeGeneration, buffered.Position), "Buffered bridge accepted foreign/inactive/out-of-range slot");
            Check(!f.Owned.BridgeFromRendered(index, predicted.Generation, predicted.Position), "Owned bridge accepted foreign/inactive/out-of-range slot");
        }
        Check(!f.Buffered.BridgeOwnedFromRendered(Slot, buffered.LifeGeneration + 100, buffered.Position), "Buffered bridge accepted another life");
        Check(!f.Owned.BridgeFromRendered(Slot, predicted.Generation + 100, predicted.Position), "Owned bridge accepted another life");
        Near(f.BufferedSample().Position, buffered.Position, "Rejected buffered bridge mutated presentation");
        Near(f.OwnedSample().Position, predicted.Position, "Rejected owned bridge mutated presentation");
        var bufferedLimit = buffered.Position + new V2(4, 0);
        var ownedLimit = predicted.Position + new V2(4, 0);
        Check(f.Buffered.BridgeOwnedFromRendered(Slot, buffered.LifeGeneration, bufferedLimit), "Buffered bridge rejected exact 4-world-unit bound");
        Check(f.Owned.BridgeFromRendered(Slot, predicted.Generation, ownedLimit), "Owned bridge rejected exact 4-world-unit bound");
        Check(!f.Buffered.BridgeOwnedFromRendered(Slot, buffered.LifeGeneration, buffered.Position + new V2(4.01f, 0)), "Buffered bridge accepted distant teleport");
        Check(!f.Owned.BridgeFromRendered(Slot, predicted.Generation, predicted.Position + new V2(4.01f, 0)), "Owned bridge accumulated correction beyond 4-world-unit bound");
        Near(f.BufferedSample().Position, bufferedLimit, "Rejected teleport changed buffered correction");
        Near(f.OwnedSample().Position, ownedLimit, "Rejected teleport changed owned correction");
        f.Owned.Enabled = false;
        Check(!f.Owned.BridgeFromRendered(Slot, predicted.Generation, predicted.Position), "Disabled prediction accepted bridge");
        var empty = new NetworkPresentation();
        Check(!empty.BridgeOwnedFromRendered(Slot, predicted.Generation, predicted.Position), "Uninitialized buffered presentation accepted bridge");
        canonical.Unchanged(f);
    }

    private static void BufferedLifeIsTheActuallySampledLife()
    {
        var f = new Fixture(); int oldLife = f.BufferedSample().LifeGeneration;
        f.Step();
        var checkpoint = f.Source.CaptureCheckpoint();
        var replacement = checkpoint.Bodies[Slot]; replacement.Generation = ++checkpoint.Generation;
        replacement.Position = replacement.Previous = replacement.Position + new V2(.1f, 0);
        checkpoint.Bodies[Slot] = replacement; f.Source.RestoreCheckpoint(checkpoint);
        f.Publish(Arrival + .06);
        var canonical = new Canonical(f);
        Check(f.Scene.Bodies[Slot].Generation == replacement.Generation && oldLife != replacement.Generation,
            "Replacement fixture did not commit a genuine new authoritative life");
        var oldBuffered = f.BufferedSample();
        Check(oldBuffered.LifeGeneration == oldLife, "Fixture must still sample history before the newly committed birth");
        Check(!f.Buffered.BridgeOwnedFromRendered(Slot, replacement.Generation, oldBuffered.Position),
            "Buffered bridge checked latest canonical life instead of actual historical sample life");
        Check(f.Buffered.BridgeOwnedFromRendered(Slot, oldLife, oldBuffered.Position), "Valid historical buffered life was rejected");
        f.Owned.Advance(Arrival + .06);
        Check(!f.Owned.BridgeFromRendered(Slot, oldLife, oldBuffered.Position), "Owned re-entry carried previous-life correction into replacement");
        var newOwned = f.OwnedSample();
        Check(newOwned.Generation == replacement.Generation &&
            f.Owned.BridgeFromRendered(Slot, replacement.Generation, newOwned.Position), "New active owned life was not eligible");
        f.Buffered.Advance(Arrival + .20);
        var newBuffered = f.BufferedSample();
        Check(newBuffered.LifeGeneration == replacement.Generation &&
            !f.Buffered.BridgeOwnedFromRendered(Slot, oldLife, newBuffered.Position), "Expired historical life was still bridge-eligible");
        canonical.Unchanged(f);
    }

    private sealed class Canonical
    {
        private readonly byte[] physics, acknowledgment;
        private readonly Body[] bodies;
        private readonly uint tick, state, control, split;
        public Canonical(Fixture f)
        {
            physics = f.Scene.OwnedState.Encode(); bodies = (Body[])f.Scene.Bodies.Clone();
            acknowledgment = f.Scene.CreateAcknowledgment(f.Envelope).ToByteArray();
            tick = f.Scene.ServerTick; state = f.Scene.StateId;
            control = f.Scene.ProcessedOwnedControlSequence; split = f.Scene.ProcessedOwnedSplitSequence;
        }
        public void Unchanged(Fixture f)
        {
            Check(physics.SequenceEqual(f.Scene.OwnedState.Encode()) && bodies.SequenceEqual(f.Scene.Bodies) &&
                acknowledgment.SequenceEqual(f.Scene.CreateAcknowledgment(f.Envelope).ToByteArray()) &&
                tick == f.Scene.ServerTick && state == f.Scene.StateId &&
                control == f.Scene.ProcessedOwnedControlSequence && split == f.Scene.ProcessedOwnedSplitSequence,
                "Presentation bridge mutated canonical physics, bodies, tick, processed watermarks or committed hash");
        }
    }
    private static bool Finite(V2 p) => float.IsFinite(p.X) && float.IsFinite(p.Y);
    private static void Near(V2 a, V2 b, string message) => Check((a - b).Length <= .00002f, message);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
