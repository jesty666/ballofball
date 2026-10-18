using System.Text.Json;
using Ball.Domain;

internal static class FreeBeginnerBotChecks
{
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };
    private static void Check(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    public static void Run()
    {
        var config = new MatchConfig(GameMode.Free, seed: 973, players: 2, foodCount: 0, minimumViruses: 0,
            playerStartMass: 50, uniformStartMass: true);
        var sim = new MatchSimulation(config); sim.SetHumanControlled(0, true);
        var cp = sim.CaptureCheckpoint(); Array.Clear(cp.VirusActive); Array.Clear(cp.ProtectionUntil);
        cp.Bodies[0].Position = cp.Bodies[0].Previous = new V2(135, 125);
        cp.Bodies[16].Mass = 1000; cp.Bodies[16].Position = cp.Bodies[16].Previous = new V2(115, 125);
        cp.Bodies[16].Velocity = cp.Bodies[16].LastVelocity = new V2(1, 0);
        sim.RestoreCheckpoint(cp); sim.Step(new PlayerCommand[2]);
        var first = sim.CaptureCheckpoint();
        Check(first.AITargets[16] == -1 && first.Directions[1].X < 0,
            "Large free bot targeted or approached an edible nearby human");
        Check(sim.IntentForBot(1) != BotIntent.Pursue && sim.IntentForBot(1) != BotIntent.SplitAttack,
            "Free bot retained tactical hunt intent");
        var resumed = new MatchSimulation(config); resumed.RestoreCheckpoint(first);
        for (int tick = 0; tick < 150; tick++) { sim.Step(new PlayerCommand[2]); resumed.Step(new PlayerCommand[2]); }
        Check(sim.AISplitActions == 0, "Free bot launched a deliberate split attack");
        Check(JsonSerializer.Serialize(sim.CaptureCheckpoint(), Json) == JsonSerializer.Serialize(resumed.CaptureCheckpoint(), Json),
            "Beginner bot wander diverged across checkpoint restore");
        // Accept a genuine checkpoint saved immediately after an attack by
        // the previous deployed policy, whose cooldown was 5.2 seconds.
        var legacy = sim.CaptureCheckpoint(); legacy.AIActionAt[1] = sim.Elapsed + 5.2f;
        resumed.RestoreCheckpoint(legacy);
        legacy.AIActionAt[1] = sim.Elapsed + 5.3f; bool rejected = false;
        try { resumed.RestoreCheckpoint(legacy); } catch (ArgumentException) { rejected = true; }
        Check(rejected, "Out-of-policy cooldown passed checkpoint validation");
        Console.WriteLine("FREE_BEGINNER_BOT_CHECKS PASS no_human_target nearby_avoidance no_split_attack deterministic_recovery previous_5.2s_cooldown bounded_validation");
    }
}
