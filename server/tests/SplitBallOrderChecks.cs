using System.Reflection;
using Ball.Domain;

internal static class SplitBallOrderChecks
{
    private static readonly MethodInfo Split = typeof(MatchSimulation).GetMethod("Split", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static void Check(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    private static MatchSimulation World(int count)
    {
        var sim = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 0, playerStartMass: 1000, uniformStartMass: true));
        sim.SetHumanControlled(0, true);
        var cp = sim.CaptureCheckpoint(); Array.Clear(cp.Bodies); Array.Clear(cp.VirusActive); cp.Generation = 200;
        cp.Directions[0] = new V2(1, 0);
        for (int i = 0; i < count; i++)
        {
            int slot = count == 15 && i == 14 ? 15 : i;
            cp.Bodies[slot] = new Body { Active = true, Owner = 0, Generation = slot == 15 ? 1 : 20 + slot,
                Mass = 1000, Position = new V2(30 + slot * 10, 125), Previous = new V2(30 + slot * 10, 125),
                Velocity = new V2(1, 0), LastVelocity = new V2(1, 0), ExternalId = -1, MergeAt = 1000 };
        }
        sim.RestoreCheckpoint(cp); return sim;
    }
    private static void Act(MatchSimulation sim) => Split.Invoke(sim, new object[] { 0, new V2(1, 0), .5f });
    public static void Run()
    {
        var cap = World(15); Act(cap);
        Check(cap.Bodies.Count(b => b.Active) == 16 && cap.Bodies[15].Mass == 500 && cap.Bodies[0].Mass == 1000,
            "Reused lower slot displaced the oldest eligible parent at the 16-ball cap");
        var gated = World(15); gated.Bodies[15].Mass = 30; Act(gated);
        Check(gated.Bodies[15].Mass == 30 && gated.Bodies[0].Mass == 500,
            "Ineligible oldest ball blocked the next eligible parent");
        var snapshot = World(1); Act(snapshot);
        Check(snapshot.Bodies.Count(b => b.Active) == 2 && snapshot.Bodies[0].Mass == 500 && snapshot.Bodies[1].Mass == 500,
            "A newborn split recursively in the same action");
        Act(snapshot);
        Check(snapshot.Bodies.Count(b => b.Active) == 4 && snapshot.Bodies.Take(4).All(b => b.Mass == 250),
            "Newborn did not join the next action snapshot");
        var resumed = World(15); var restored = World(1); restored.RestoreCheckpoint(resumed.CaptureCheckpoint()); Act(resumed); Act(restored);
        Check(resumed.Bodies.Select(b => (b.Active,b.Generation,b.Mass)).SequenceEqual(restored.Bodies.Select(b => (b.Active,b.Generation,b.Mass))),
            "Checkpoint restore changed split parent priority");
        Console.WriteLine("SPLIT_BALL_ORDER_CHECKS PASS oldest_before_reused_slot skip_ineligible cap16 fixed_snapshot next_action checkpoint");
    }
}
