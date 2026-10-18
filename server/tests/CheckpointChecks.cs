using Ball.Domain;
using Ball.RoomServer;
using System.Text.Json;

public static class CheckpointChecks
{
    private static readonly JsonSerializerOptions CheckpointJson = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };

    public static void Run()
    {
        var config = new MatchConfig(GameMode.Teams, seed: 77, players: 4, foodCount: 40,
            playerStartMass: 250, uniformStartMass: true);
        var spec = new RoomSpec("CHECKPOINT", "CHECKPOINT", 1, "teams", 4, 40, 250,
            [new MemberSpec("p0", 0, "指南针")]);
        var original = new MatchSimulation(config);
        var command = new PlayerCommand { Direction = new V2(.7f, .2f), Feed = true, TargetRelativeFeed = true, SplitRatio = .5f };
        for (int tick = 0; tick < 30; tick++) original.Step(new[] { command, new PlayerCommand(), new PlayerCommand(), new PlayerCommand() });

        var checkpoint = original.CaptureCheckpoint();
        Check(checkpoint.RandomOperations.Length > 0, "Checkpoint did not record random operations");
        var restored = new MatchSimulation(config);
        restored.RestoreCheckpoint(checkpoint);
        AssertSameView(original, restored, spec, "immediate restore");

        for (int tick = 0; tick < 35; tick++)
        {
            var next = new PlayerCommand {
                Direction = new V2((tick % 3 - 1) * .6f, .35f),
                Feed = tick % 2 == 0, TargetRelativeFeed = tick % 2 == 0, SplitRatio = .5f
            };
            original.Step(new[] { next, new PlayerCommand(), new PlayerCommand(), new PlayerCommand() });
            restored.Step(new[] { next, new PlayerCommand(), new PlayerCommand(), new PlayerCommand() });
        }
        AssertSameView(original, restored, spec, "future replay");
        var originalCheckpoint = original.CaptureCheckpoint();
        var restoredCheckpoint = restored.CaptureCheckpoint();
        Check(originalCheckpoint.RandomOperations.SequenceEqual(restoredCheckpoint.RandomOperations), "Random stream diverged after restore");
        CheckPhysicsRevision(config, spec, original);
        CheckAIStateValidation(config, original);
        CheckRandomStateValidation(config, original);
        CheckBotTargetReplay();
        CheckBotSupportReplay();
        Console.WriteLine("CHECKPOINT_CHECKS PASS tick=" + original.Tick + " random_operations=" + checkpoint.RandomOperations.Length);
    }

    private static void CheckRandomStateValidation(MatchConfig config, MatchSimulation source)
    {
        var target = new MatchSimulation(config);
        string before = PhysicsState(target);
        var checkpoint = source.CaptureCheckpoint();
        checkpoint.RandomOperations[checkpoint.RandomOperations.Length - 1] = 255;
        bool rejected = false;
        try { target.RestoreCheckpoint(checkpoint); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected && before == PhysicsState(target), "Invalid random stream partially replaced a live simulation");
        Console.WriteLine("CHECKPOINT_RANDOM_VALIDATION PASS invalid_tail_atomic_rejection");
    }

    private static void CheckAIStateValidation(MatchConfig config, MatchSimulation source)
    {
        var target = new MatchSimulation(config);
        string before = PhysicsState(target);
        var invalidStates = new (string Name, Action<MatchSimulationCheckpoint> Corrupt)[] {
            ("old incomplete active snapshot", c => ClearAIState(c)),
            ("future AI revision", c => c.AIStateRevision++),
            ("missing target array", c => c.AITargets = null!),
            ("truncated target generations", c => c.AITargetGenerations = new int[1]),
            ("missing action cooldowns", c => c.AIActionAt = null!),
            ("truncated intents", c => c.AIIntents = new BotIntent[1]),
            ("negative target", c => c.AITargets[0] = -2),
            ("out of bounds target", c => c.AITargets[0] = c.Bodies.Length),
            ("negative generation", c => c.AITargetGenerations[0] = -1),
            ("future generation", c => c.AITargetGenerations[0] = c.Generation + 1),
            ("target without life generation", c => { c.AITargets[0] = 0; c.AITargetGenerations[0] = 0; }),
            ("negative cooldown", c => c.AIActionAt[0] = -1),
            ("NaN cooldown", c => c.AIActionAt[0] = float.NaN),
            ("infinite cooldown", c => c.AIActionAt[0] = float.PositiveInfinity),
            ("out of bounds cooldown", c => c.AIActionAt[0] = c.Tick * MatchConfig.Step + 6),
            ("negative intent", c => c.AIIntents[0] = (BotIntent)(-1)),
            ("unknown intent", c => c.AIIntents[0] = (BotIntent)99),
            ("negative split count", c => c.AISplitActions = -1),
            ("negative feed count", c => c.AISupportFeeds = -1),
            ("impossible action count", c => c.AISplitActions = int.MaxValue)
        };
        foreach (var (name, corrupt) in invalidStates)
        {
            var checkpoint = source.CaptureCheckpoint(); corrupt(checkpoint);
            bool rejected = false;
            try { target.RestoreCheckpoint(checkpoint); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "Invalid AI checkpoint was accepted: " + name);
            Check(before == PhysicsState(target), "Rejected AI checkpoint mutated destination: " + name);
        }
        foreach (MatchPhase phase in new[] { MatchPhase.Playing, MatchPhase.Paused })
        {
            var old = source.CaptureCheckpoint(); ClearAIState(old); old.Phase = (int)phase;
            bool rejected = false;
            try { target.RestoreCheckpoint(old); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "An incomplete AI checkpoint was resumed");
        }
        foreach (int physicsRevision in new[] { 0, MatchSimulation.PhysicsRevision })
        {
            var old = source.CaptureCheckpoint(); ClearAIState(old);
            old.PhysicsRevision = physicsRevision; old.Phase = (int)MatchPhase.Finished;
            target.RestoreCheckpoint(RoundTrip(old));
            Check(target.Phase == MatchPhase.Finished && target.Tick == old.Tick,
                "A completed checkpoint without historical AI data became unreadable");
            var beforeFinishedStep = PhysicsState(target);
            target.Step(new PlayerCommand[config.Players]);
            Check(beforeFinishedStep == PhysicsState(target), "A legacy finished match resumed simulation");
        }
        var partiallyWritten = source.CaptureCheckpoint(); partiallyWritten.Phase = (int)MatchPhase.Finished;
        partiallyWritten.AIStateRevision = 0;
        bool partialRejected = false;
        try { target.RestoreCheckpoint(partiallyWritten); }
        catch (ArgumentException) { partialRejected = true; }
        Check(partialRejected, "Partial AI state was mistaken for legacy completed history");
        Console.WriteLine("AI_CHECKPOINT_VALIDATION PASS invalid=" + invalidStates.Length + " active_and_paused_rejected legacy_finished_readable");
    }

    private static void CheckBotTargetReplay()
    {
        var config = new MatchConfig(GameMode.Practice, seed: 973, players: 4, foodCount: 16,
            playerStartMass: 100, uniformStartMass: true);
        var source = new MatchSimulation(config);
        source.SetHumanControlled(2, true); source.SetHumanControlled(3, true);
        Array.Clear(source.VirusActive);
        Place(source, 0, 100, new V2(15, 15));
        Place(source, 1, 1000, new V2(100, 100), new V2(3, 0));
        Place(source, 2, 100, new V2(115, 100));
        Place(source, 3, 100, new V2(116.5f, 100));
        var commands = new PlayerCommand[config.Players];
        source.Step(commands);
        var firstDecision = source.CaptureCheckpoint();
        Check(firstDecision.AITargets[16] == 32 && firstDecision.AITargetGenerations[16] == source.Bodies[32].Generation,
            "Bot fixture did not choose its initial real target");
        Check(firstDecision.AISplitActions > 0 && firstDecision.AIActionAt[1] > source.Elapsed,
            "Bot fixture did not execute a real split and arm its cooldown");
        while (source.Tick < 5) source.Step(commands);
        V2 parent = source.Bodies[16].Position;
        Place(source, 2, 100, parent + new V2(20, 1));
        Place(source, 3, 100, parent + new V2(19, -1));
        var forgottenTarget = source.CaptureCheckpoint();
        Array.Fill(forgottenTarget.AITargets, -1); Array.Clear(forgottenTarget.AITargetGenerations);
        var withoutHysteresis = new MatchSimulation(config); withoutHysteresis.RestoreCheckpoint(forgottenTarget);
        source.Step(commands); // Owner 1 plans again at tick 6.
        withoutHysteresis.Step(commands);
        var decision = source.CaptureCheckpoint();
        Check((source.Bodies[32].Position - source.Bodies[16].Position).Length >
            (source.Bodies[48].Position - source.Bodies[16].Position).Length,
            "Target hysteresis fixture did not give the alternative a better raw distance score");
        Check(decision.AITargets[16] == 32 && decision.AIActionAt[1] > source.Elapsed,
            "Target hysteresis or active split cooldown was not exercised before capture");
        Check(withoutHysteresis.CaptureCheckpoint().AITargets[16] == 48,
            "Discarding target history did not change the real bot's target decision");
        ReplayEveryPhysicsTick(config, source, 500, "sticky split target");
    }

    private static void CheckBotSupportReplay()
    {
        var config = new MatchConfig(GameMode.Teams, seed: 974, players: 4, foodCount: 16,
            playerStartMass: 100, uniformStartMass: true, teamIds: new[] { 1, 1, 2, 2 },humanTeammateSupport:false);
        // This counterfactual reproduces the original leader-pooling cooldown
        // bug. New human-donation cycles have their own persisted-phase replay
        // coverage and must not silently redefine this historical fixture.
        var source = new MatchSimulation(config);
        source.SetHumanControlled(2, true); source.SetHumanControlled(3, true);
        Array.Clear(source.VirusActive);
        Place(source, 0, 400, new V2(100, 100));
        Place(source, 1, 200, new V2(110, 100), new V2(1, 0));
        Place(source, 2, 100, new V2(125, 100));
        Place(source, 3, 100, new V2(220, 220));
        var commands = new PlayerCommand[config.Players];
        source.Step(commands);
        var checkpoint = source.CaptureCheckpoint();
        Check(checkpoint.AISupportFeeds > 0 && checkpoint.AIActionAt[1] > source.Elapsed,
            "Support fixture did not execute a real feed and arm its cooldown");
        var restored = new MatchSimulation(config); restored.RestoreCheckpoint(RoundTrip(checkpoint));
        // Reproduce the former restore bug without bypassing the new missing
        // state rejection: all other saved state, including counters, is kept.
        var lostCooldown = RoundTrip(checkpoint); Array.Clear(lostCooldown.AIActionAt);
        var broken = new MatchSimulation(config); broken.RestoreCheckpoint(lostCooldown);
        bool observedPhysicalDivergence = false;
        for (int i = 0; i < 20; i++)
        {
            source.Step(commands); restored.Step(commands); broken.Step(commands);
            AssertSamePhysics(source, restored, "support cooldown replay tick " + source.Tick);
            if (!source.Pellets.SequenceEqual(broken.Pellets) || !source.Bodies.SequenceEqual(broken.Bodies))
                observedPhysicalDivergence = true;
        }
        Check(observedPhysicalDivergence && broken.AISupportFeeds > source.AISupportFeeds,
            "Missing AI cooldown did not reproduce the old physical restart divergence");
        ReplayEveryPhysicsTick(config, source, 500, "support feed cooldown");
        Console.WriteLine("AI_CHECKPOINT_OLD_STATE_REPRO PASS lost_cooldown_changes_real_bodies_or_pellets");
    }

    private static void ReplayEveryPhysicsTick(MatchConfig config, MatchSimulation source, int ticks, string stage)
    {
        var checkpoint = RoundTrip(source.CaptureCheckpoint());
        var restored = new MatchSimulation(config); restored.RestoreCheckpoint(checkpoint);
        AssertSamePhysics(source, restored, stage + " immediate restore");
        for (int i = 0; i < ticks; i++)
        {
            var commands = new PlayerCommand[config.Players];
            commands[0] = new PlayerCommand { Direction = new V2((i % 11 - 5) * .1f, (i % 7 - 3) * .1f),
                Feed = i % 5 == 0, Split = i % 37 == 0, SplitRatio = .5f, TargetRelativeFeed = true };
            source.Step(commands); restored.Step(commands);
            AssertSamePhysics(source, restored, stage + " future tick " + source.Tick);
        }
        Console.WriteLine("AI_CHECKPOINT_REPLAY PASS scenario=" + stage.Replace(' ', '_') + " ticks=" + ticks +
            " final_tick=" + source.Tick + " splits=" + source.AISplitActions + " support_feeds=" + source.AISupportFeeds);
    }

    private static void Place(MatchSimulation simulation, int owner, float mass, V2 position, V2 velocity = default)
    {
        int id = owner * MatchConfig.MaxFragments;
        Body body = simulation.Bodies[id];
        body.Active = true; body.Mass = mass; body.Position = body.Previous = position;
        body.Velocity = body.LastVelocity = velocity; body.MergeAt = 0;
        simulation.Bodies[id] = body;
    }

    private static void ClearAIState(MatchSimulationCheckpoint checkpoint)
    {
        checkpoint.AIStateRevision = 0;
        checkpoint.AITargets = checkpoint.AITargetGenerations = null!;
        checkpoint.AIActionAt = null!; checkpoint.AIIntents = null!;
        checkpoint.AISplitActions = checkpoint.AISupportFeeds = 0;
    }

    private static MatchSimulationCheckpoint RoundTrip(MatchSimulationCheckpoint checkpoint) =>
        JsonSerializer.Deserialize<MatchSimulationCheckpoint>(JsonSerializer.Serialize(checkpoint, CheckpointJson), CheckpointJson)!;

    private static string PhysicsState(MatchSimulation simulation) =>
        JsonSerializer.Serialize(simulation.CaptureCheckpoint(), CheckpointJson);

    private static void AssertSamePhysics(MatchSimulation left, MatchSimulation right, string stage)
    {
        // Every stored body/pellet/virus and all private simulation, AI,
        // random-stream and statistics state, without view culling/quantization.
        Check(PhysicsState(left) == PhysicsState(right), stage + " complete physics state diverged");
    }

    private static void CheckPhysicsRevision(MatchConfig config, RoomSpec spec, MatchSimulation source)
    {
        var target = new MatchSimulation(config);
        var before = SceneReplication.Capture(target, spec, 0, null).Hash;
        foreach (int revision in new[] { 0, 1, MatchSimulation.PhysicsRevision + 1, -1 })
        foreach (MatchPhase phase in new[] { MatchPhase.Playing, MatchPhase.Paused })
        {
            var incompatible = source.CaptureCheckpoint();
            incompatible.PhysicsRevision = revision; incompatible.Phase = (int)phase;
            bool rejected = false;
            try { target.RestoreCheckpoint(incompatible); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "Resumable checkpoint with incompatible native clock rules was accepted");
            Check(before.Equals(SceneReplication.Capture(target, spec, 0, null).Hash),
                "Rejected physics checkpoint partially modified the destination");
        }
        var finished = source.CaptureCheckpoint();
        finished.PhysicsRevision = 0; finished.Phase = (int)MatchPhase.Finished;
        target.RestoreCheckpoint(finished);
        Check(target.Phase == MatchPhase.Finished && target.Tick == source.Tick,
            "Legacy completed match history was lost during the native clock upgrade");
        finished.PhysicsRevision = MatchSimulation.PhysicsRevision + 1;
        bool futureRejected = false;
        try { target.RestoreCheckpoint(finished); }
        catch (ArgumentException) { futureRejected = true; }
        Check(futureRejected, "Unknown future checkpoint revision was interpreted as completed legacy data");
    }

    private static void AssertSameView(MatchSimulation left, MatchSimulation right, RoomSpec spec, string stage)
    {
        var leftView = SceneReplication.Capture(left, spec, 0, null);
        var rightView = SceneReplication.Capture(right, spec, 0, null);
        Check(leftView.Hash.Equals(rightView.Hash), stage + " canonical hash mismatch");
        Check(leftView.Entities.Count == rightView.Entities.Count, stage + " entity count mismatch");
        Check(left.Tick == right.Tick && left.FoodVersion == right.FoodVersion, stage + " counters mismatch");
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
