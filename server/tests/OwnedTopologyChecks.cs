using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// Exercises actual shared physics and committed scene data. Rendering may
// predict same-owner merging through the native-derived shared physics, but
// must never invent new lives, world ingestion, hydration or respawn.
public static class OwnedTopologyChecks
{
    public static void Run()
    {
        SelfMergeTopology();
        DeadRequiresAuthoritativeRespawn();
        HydrationRefusesAtomically();
        DelayedSnapshotKeepsMotionBounded();
        Console.WriteLine("OWNED_TOPOLOGY_CHECKS PASS actual_selfmerge_native_trajectory dead_no_local_respawn hydration_stepfalse_atomic authority_respawn delayed_snapshot_motion_bounded");
    }

    private static MatchSimulation World()
    {
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4417, duration: 120,
            players: 1, foodCount: 0, playerStartMass: 100, uniformStartMass: true));
        simulation.SetHumanControlled(0, true);
        var checkpoint = simulation.CaptureCheckpoint();
        checkpoint.Tick = 100;
        var body = checkpoint.Bodies[0];
        body.Position = body.Previous = new V2(125, 125);
        body.Velocity = body.LastVelocity = body.Impulse = body.Steering = new V2();
        body.MergeAt = 0;
        checkpoint.Bodies[0] = body;
        Array.Clear(checkpoint.VirusActive);
        simulation.RestoreCheckpoint(checkpoint);
        return simulation;
    }

    private static ReplicatedScene Scene(MatchSimulation source, string id)
    {
        var spec = new RoomSpec(id, id, 1, "free", 1, 0, 100,
            [new MemberSpec("owned-topology-player", 0, "Owned")], true, 4417);
        var owned = new OwnedPredictionState {
            Physics = ByteString.CopyFrom(OwnedSimulationStateCodec.Encode(source.CaptureOwnedState(0)))
        };
        var view = SceneReplication.Capture(source, spec, 0, null, owned);
        var envelope = new Envelope { ProtocolVersion = 1, RoomId = spec.RoomId, RoomGeneration = 1,
            SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1, ServerTick = (uint)source.Tick,
            Baseline = SceneReplication.Baseline(view, source, 0, 1) };
        envelope.Baseline.IndependentControls = true;
        var scene = new ReplicatedScene();
        scene.Apply(Envelope.Parser.ParseFrom(envelope.ToByteArray()));
        return scene;
    }

    private static void SelfMergeTopology()
    {
        var source = World();
        var checkpoint = source.CaptureCheckpoint();
        var first = checkpoint.Bodies[0];
        first.Generation = 1; first.Velocity = first.LastVelocity = new V2(3, 0);
        var second = first;
        second.Generation = 2; second.Position = second.Previous = new V2(125.2f, 125);
        second.Velocity = second.LastVelocity = new V2(0, 1);
        checkpoint.Bodies[0] = first; checkpoint.Bodies[1] = second; checkpoint.Generation = 2;
        source.RestoreCheckpoint(checkpoint);
        var state = source.CaptureOwnedState(0);
        Check(state.FragmentCount == 2, "Merge fixture did not start with two actual fragments");

        var kernel = new OwnedPredictionSimulation(); kernel.Install(state);
        Check(kernel.Step(new PlayerCommand(), 101), "Merge fixture refused a valid complete step");
        Check(kernel.GetBody(0).Active && !kernel.GetBody(1).Active && kernel.GetBody(0).Mass > first.Mass &&
            kernel.GetBody(0).Generation == first.Generation && !Same(kernel.GetBody(0).Position, first.Position),
            "Real kernel must merge while preserving receiver life and changing its trajectory");

        var prediction = new NetworkOwnedPrediction(); prediction.Capture(Scene(source, "OWNED-TOPOLOGY"), 100, 0);
        prediction.Advance(100); prediction.Advance(100.04);
        bool firstVisible = prediction.TryBodySample(0, out var a), secondVisible = prediction.TryBodySample(1, out var b);
        Check(firstVisible && !secondVisible, "Native self-merge was replaced by an artificial authority topology fence");
        Check((a.Position-kernel.GetBody(0).Position).Length<.0001f && Same(a.Velocity,kernel.GetBody(0).Velocity) &&
            a.Mass==kernel.GetBody(0).Mass && a.Generation==first.Generation,
            "Self-merge display did not continue the shared native-derived receiver trajectory");
        Check(source.Bodies[0].Mass==first.Mass && source.Bodies[1].Active && source.Bodies[1].Mass==second.Mass,
            "Display hypothesis mutated the authoritative simulation");
    }

    private static void DeadRequiresAuthoritativeRespawn()
    {
        var source = World();
        var checkpoint = source.CaptureCheckpoint();
        for (int i = 0; i < 16; i++) checkpoint.Bodies[i].Active = false;
        // Already due on the next authority step. Local prediction must not
        // run UpdateRespawns or manufacture a new life from this deadline.
        checkpoint.RespawnAt[0] = 0;
        source.RestoreCheckpoint(checkpoint);
        var dead = source.CaptureOwnedState(0);
        Check(dead.FragmentCount == 0 && dead.RespawnAt < dead.Tick * .04, "Dead fixture has no due respawn deadline");
        var kernel = new OwnedPredictionSimulation(); kernel.Install(dead);
        byte[] before = kernel.Capture().Encode();
        for (int attempt = 0; attempt < 4; attempt++)
        {
            Check(!kernel.Step(new PlayerCommand { Direction = new V2(1, 0) }, dead.Tick + 1),
                "Dead owned kernel advanced or locally respawned");
            Check(before.SequenceEqual(kernel.Capture().Encode()), "Dead Step=false changed physics or clock");
        }
        var prediction = new NetworkOwnedPrediction(); prediction.Capture(Scene(source, "OWNED-DEAD"), 100, .08);
        prediction.Submit(new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection, DirectionX = 32767 }, 100.001);
        prediction.Advance(100.04);
        Check(!prediction.TryBodySample(0, out _), "Dead authority produced a visible locally respawned body");

        source.Step([new PlayerCommand()]);
        var alive = source.CaptureOwnedState(0);
        Check(alive.FragmentCount == 1 && alive.SpawnVersion > dead.SpawnVersion,
            "Fixture authority did not perform a real due respawn");
        prediction.Submit(new ControlFrame { ControlSeq = 2, Steering = SteeringIntent.Stop }, 100.039);
        prediction.Capture(Scene(source, "OWNED-DEAD"), 100.04, .08);
        prediction.Advance(100.04);
        Check(prediction.TryBodySample(0, out var respawned) && respawned.Generation == alive.GetBody(0).Generation &&
            respawned.Mass == alive.GetBody(0).Mass && Same(respawned.Position, alive.GetBody(0).Position),
            "A new authoritative spawn was hidden, offset by an old life, or given speculative mass");
    }

    private static void HydrationRefusesAtomically()
    {
        var source = World(); var checkpoint = source.CaptureCheckpoint();
        checkpoint.AuthoritativeBallCountKnown[0] = true;
        checkpoint.AuthoritativeBallCounts[0] = 2;
        checkpoint.AuthoritativeHydrating[0] = true;
        source.RestoreCheckpoint(checkpoint);
        var partial = source.CaptureOwnedState(0);
        Check(partial.AuthoritativeHydrating && partial.FragmentCount == 1 && partial.AuthoritativeBallCount == 2,
            "Hydration fixture must have one known fragment and one missing authoritative fragment");
        var kernel = new OwnedPredictionSimulation(); kernel.Install(partial);
        byte[] before = kernel.Capture().Encode();
        Check(!kernel.Step(new PlayerCommand { Direction = new V2(1, 0) }, partial.Tick + 1),
            "Hydrating kernel advanced incomplete owned physics");
        Check(before.SequenceEqual(kernel.Capture().Encode()), "Hydrating Step=false changed clock or physics");
        var prediction = new NetworkOwnedPrediction(); prediction.Capture(Scene(source, "OWNED-HYDRATING"), 100, .08);
        prediction.Advance(100.04);
        Check(prediction.TryBodySample(0, out var known) && Same(known.Position, partial.GetBody(0).Position) &&
            known.Mass == partial.GetBody(0).Mass && !prediction.TryBodySample(1, out _),
            "Hydration guessed missing bodies or moved incomplete owned physics");
    }

    private static bool Same(V2 a, V2 b) => a.X == b.X && a.Y == b.Y;
    private static void DelayedSnapshotKeepsMotionBounded()
    {
        var source = World();
        var prediction = new NetworkOwnedPrediction(); prediction.Capture(Scene(source, "OWNED-JITTER"), 100, 0);
        prediction.Submit(new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection, DirectionX = 32767 }, 100.001);
        prediction.Advance(100);
        Check(prediction.TryBodySample(0, out var previous), "No initial owned body");
        // The real mild UDP capture held a snapshot for about 194ms. At the
        // old 160ms prediction cap its two moving bodies froze for 34ms.
        // Preserve actual shared physics, rather than hiding those samples.
        for (int sample = 1; sample <= 20; sample++)
        {
            prediction.Advance(100 + sample * .01);
            Check(prediction.TryBodySample(0, out var current) && current.Position.X > previous.Position.X + .00001f,
                "Moving owned body froze before a 200ms delayed snapshot could arrive");
            Check(current.Mass == source.Bodies[0].Mass && current.Generation == source.Bodies[0].Generation,
                "Delayed motion invented authoritative mass or life");
            previous = current;
        }
        prediction.Advance(100.28);
        Check(prediction.LeadSeconds <= NetworkOwnedPrediction.MaxLeadSeconds + 1e-8, "Owned prediction exceeded its bound");
        prediction.Advance(100.321);
        Check(!prediction.Active, "Stale server state allowed unbounded autonomous motion");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
