using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using System.Reflection;

public static class DynamicFeedCapacityChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    public static void Run()
    {
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 9127,
            players: 1, foodCount: 0, playerStartMass: 30000, uniformStartMass: true, minimumViruses: 0));
        simulation.SetHumanControlled(0, true);
        Check(simulation.Config.DynamicFeedExpansion, "New match did not enable dynamic feed storage");
        Check(simulation.Pellets.Length == MatchSimulation.InitialDynamicFeedCapacity,
            "New match did not start with the official feed pool capacity");

        // Fill the initial pool with distant active records, then execute one
        // real feed pulse. This isolates the expansion boundary from normal
        // projectile flight and ingestion timing.
        for (int i = 0; i < simulation.Pellets.Length; i++)
        {
            var position = new V2(10 + (i % 8), 10 + (i / 8));
            simulation.Pellets[i] = new Pellet { Active = true, Position = position,
                Previous = position, Mass = 1, Color = 0, LifeGeneration = 1 };
        }
        typeof(MatchSimulation).GetField("worldEntityGeneration", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(simulation, 1);
        var command = new PlayerCommand { Direction = new V2(1, 0), Feed = true };
        simulation.Step(new PlayerCommand { Direction = new V2(1, 0) });
        simulation.Step(new[] { command });
        int activeFeeds = simulation.Pellets.Count(p => p.Active);
        Check(simulation.Pellets.Length > MatchSimulation.InitialDynamicFeedCapacity,
            "Feed pool did not grow after exhausting its initial capacity");
        Check(simulation.FeedProducerSlots.Length == simulation.Pellets.Length - simulation.Config.FoodCount &&
            activeFeeds > 0, "Expanded feed pool did not preserve storage metadata");
        Check(simulation.Pellets.Length - simulation.Config.FoodCount <= MatchSimulation.MaxNetworkDynamicFeedSlots,
            "Feed pool exceeded its network safety bound");

        var checkpoint = simulation.CaptureCheckpoint();
        var restored = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 9127,
            players: 1, foodCount: 0, playerStartMass: 30000, uniformStartMass: true, minimumViruses: 0));
        restored.RestoreCheckpoint(checkpoint);
        Check(restored.Pellets.Length == simulation.Pellets.Length &&
            restored.Pellets.SequenceEqual(simulation.Pellets),
            "Dynamic feed checkpoint did not preserve storage and state");

        using var recorder = new SimulationFrameRecorder(simulation, 1, 1);
        var encoded = recorder.CaptureBaseline().Encode();
        var replayed = SimulationBaseline.Decode(encoded).Restore();
        Check(replayed.Pellets.Length == simulation.Pellets.Length &&
            replayed.Pellets.SequenceEqual(simulation.Pellets),
            "Dynamic feed replay baseline did not preserve storage and state");

        var spec = new RoomSpec("DYNAMIC-FEED", "DYNAMIC-FEED", 1, "free", 1, 0, 30000,
            [new MemberSpec("dynamic-feed-owner", 0, "Owner")]);
        var world = SceneReplication.CaptureWorld(simulation, spec);
        var view = SceneReplication.Capture(world, 0, null, null,
            new ViewRect { MinX = 0, MinY = 0, MaxX = 250 * SceneReplication.Scale, MaxY = 250 * SceneReplication.Scale });
        var baseline = SceneReplication.Baseline(view, simulation, 0, 1);
        var scene = new ReplicatedScene();
        scene.Apply(new Envelope { ProtocolVersion = 1, RoomId = spec.RoomId,
            RoomGeneration = 1, SessionGeneration = 1, SubscriptionGeneration = 1,
            BaselineId = 1, ServerTick = view.Tick, Baseline = baseline });
        Check(scene.Pellets.Length == simulation.Pellets.Length &&
            scene.Pellets.Count(p => p.Active) == activeFeeds,
            "Replicated scene did not grow to the authority feed capacity");

        var legacy = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1,
            foodCount: 0, minimumViruses: 0, dynamicFeedExpansion: false));
        Check(!legacy.Config.DynamicFeedExpansion &&
            legacy.Pellets.Length == MatchSimulation.LegacyDynamicFeedCapacity,
            "Legacy fixed-capacity configuration was not preserved");
        legacy.SetHumanControlled(0, true);
        legacy.Bodies[0].Velocity = legacy.Bodies[0].LastVelocity = new V2(.3f, 0);
        for (int i = 0; i < legacy.Pellets.Length; i++)
        {
            var position = new V2(10 + (i % 32), 10 + (i / 32));
            legacy.Pellets[i] = new Pellet { Active = true, Position = position,
                Previous = position, Mass = 1, Color = 0, LifeGeneration = 1 };
        }
        typeof(MatchSimulation).GetField("worldEntityGeneration", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(legacy, 1);
        legacy.Step(new PlayerCommand { Direction = new V2(1, 0), Feed = true });
        Check(legacy.Pellets.Length == MatchSimulation.LegacyDynamicFeedCapacity,
            "Legacy fixed-capacity simulation expanded unexpectedly");
        Console.WriteLine($"DYNAMIC_FEED_CAPACITY_CHECKS PASS initial={MatchSimulation.InitialDynamicFeedCapacity} expanded={simulation.Pellets.Length - simulation.Config.FoodCount} active={activeFeeds} legacy={MatchSimulation.LegacyDynamicFeedCapacity}");
    }
}
