using Ball.Domain;
using Ball.RoomServer;

public static class CheckpointChecks
{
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
        Console.WriteLine("CHECKPOINT_CHECKS PASS tick=" + original.Tick + " random_operations=" + checkpoint.RandomOperations.Length);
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
