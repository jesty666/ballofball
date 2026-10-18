using Ball.Domain;

namespace Ball.Training;

internal static class SelfTests
{
    public static object Run()
    {
        int passed = 0;
        void Check(bool condition, string name)
        { if (!condition) throw new InvalidOperationException("selftest: " + name); passed++; }
        var sim = Arena.NewSimulation(3107);
        Check(sim.Config.Players == 40 && sim.Config.TeamCount == 8 && sim.Config.Duration == 720 &&
            sim.Config.FoodCount == 3400 && sim.Config.MinimumViruses == 18 && sim.PlayerMass.All(m => m == 50), "production rules");
        var a = new Arena(0, 3001, 0, 30 * 25, "scripted", new());
        var b = new Arena(0, 3001, 0, 30 * 25, "scripted", new());
        Check(Enumerable.Range(0, 40).All(i => a.Sim.IsHumanControlled(i) == (i < 5)), "whole training team externally controlled");
        Check(a.Decisions(0).All(f => f.Obs.Length == 64 && !f.Mask[0] && f.Mask.Length == 6 &&
            f.Obs.All(v => float.IsFinite(v) && Math.Abs(v) <= 1)), "bounded feature schema");
        var da = new List<AgentFrame>(); var ta = new List<AgentFrame>(); var ea = new List<object>();
        var db = new List<AgentFrame>(); var tb = new List<AgentFrame>(); var eb = new List<object>();
        while (!a.Done)
        {
            a.Advance(10, [], da, ta, ea); b.Advance(10, [], db, tb, eb);
            Check(a.Sim.Tick == b.Sim.Tick && a.Sim.PlayerMass.SequenceEqual(b.Sim.PlayerMass) &&
                a.Sim.Bodies.Zip(b.Sim.Bodies).All(pair => pair.First.Position.X == pair.Second.Position.X && pair.First.Position.Y == pair.Second.Position.Y),
                "deterministic seed/actuator");
            da.Clear(); db.Clear();
        }
        Check(ta.Any(f => f.Interrupted) && a.Sim.Phase == MatchPhase.Playing && a.Sim.Tick == 750, "training truncation bootstraps, does not finish match");
        var c = new TacticalController(sim, 0, 0, 3107);
        // Isolate a local perception fixture; this mutation never occurs in train/evaluate.
        for (int i = 0; i < sim.Bodies.Length; i++) sim.Bodies[i].Active = false;
        sim.Bodies[0] = new Body { Active = true, Owner = 0, Mass = 50, Position = new V2(100, 100) };
        sim.Bodies[80] = new Body { Active = true, Owner = 5, Mass = 1, Position = new V2(240, 240) };
        Check(c.Observe().Prey == -1, "enemy outside 55-unit perception excluded");
        // The production initial protection must still mask pursuit.
        sim.Bodies[80].Position = new V2(110, 100);
        Check(c.Observe().Prey == -1 && sim.SpawnProtectionRemaining(5) > 0, "protected prey excluded");
        sim.Bodies[0].Mass = 30000;
        sim.Bodies[1] = new Body { Active = true, Owner = 0, Mass = 30000, Position = new V2(105, 100) };
        sim.PlayerMass[0] = 60000; sim.TeamMass[0] = 300000;
        Check(c.Observe().Observation.All(v => float.IsFinite(v) && Math.Abs(v) <= 1), "aggregate score above per-cell cap is still bounded");
        var production = new Arena(0, 42, 7, 25, "production", new());
        Check(Enumerable.Range(0, 40).All(i => !production.Sim.IsHumanControlled(i)), "unmodified rule baseline has no helper recipients");
        return new { passed, tests = new[] { "rules", "external-five", "observations", "determinism", "truncation", "local-enemies", "spawn-protection", "aggregate-score", "baseline" } };
    }
}
