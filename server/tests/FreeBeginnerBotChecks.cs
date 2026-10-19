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
        for (int tick = 0; tick < 900; tick++) { sim.Step(new PlayerCommand[2]); resumed.Step(new PlayerCommand[2]); }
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
        VerifyLimitedPursuit();
        VerifyOffer();
        Console.WriteLine("FREE_BEGINNER_BOT_CHECKS PASS bounded_local_pursuit at_most_two no_split_attack rare_offer deterministic_recovery previous_5.2s_cooldown bounded_validation");
    }

    private static void PlanAll(MatchSimulation sim)
    {
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        typeof(MatchSimulation).GetMethod("UpdateAI",flags)!.Invoke(sim,null);
        for(int owner=1;owner<sim.Config.Players;owner++)
            typeof(MatchSimulation).GetMethod("PlanBot",flags)!.Invoke(sim,new object[]{owner});
    }

    private static MatchSimulation NearbyWorld(float seconds,float humanMass=100,float botMass=400)
    {
        var sim=new MatchSimulation(new MatchConfig(GameMode.Free,seed:0,players:6,foodCount:0,
            minimumViruses:0,playerStartMass:50,uniformStartMass:true));
        var cp=sim.CaptureCheckpoint();cp.Tick=(int)Math.Round(seconds/MatchConfig.Step);
        Array.Clear(cp.ProtectionUntil);Array.Clear(cp.VirusActive);
        for(int owner=0;owner<6;owner++)
        {
            ref var body=ref cp.Bodies[owner*16];body.Mass=owner==0?humanMass:botMass;
            double angle=owner*Math.PI*2/5;
            float distance=cp.Bodies[0].Radius+body.Radius+6;
            body.Position=body.Previous=owner==0?new V2(125,125):new V2(125+(float)Math.Cos(angle)*distance,125+(float)Math.Sin(angle)*distance);
            body.Velocity=body.LastVelocity=new V2();
        }
        sim.RestoreCheckpoint(cp);return sim;
    }

    private static void VerifyLimitedPursuit()
    {
        var sim=NearbyWorld(6);PlanAll(sim);var cp=sim.CaptureCheckpoint();
        Check(Enumerable.Range(1,5).Count(owner=>sim.IntentForBot(owner)==BotIntent.Pursue)==2,
            "Free pursuit must involve only the two overlapping scheduled bots");
        Check(cp.AITargets[16]==0&&cp.AITargets[32]==0&&cp.AITargets[48]==-1,
            "Scheduled bots did not choose the human or an unscheduled bot also hunted");
        Check(sim.AISplitActions==0,"Free pursuit used a split attack");

        cp.Tick=180;sim.RestoreCheckpoint(cp);PlanAll(sim);
        Check(sim.IntentForBot(1)!=BotIntent.Pursue,"Bot continued hunting after its five-second turn");

        sim=NearbyWorld(6);PlanAll(sim);cp=sim.CaptureCheckpoint();
        cp.Bodies[16].Position=cp.Bodies[16].Previous=new V2(125+cp.Bodies[0].Radius+cp.Bodies[16].Radius+25,125);
        sim.RestoreCheckpoint(cp);PlanAll(sim);
        Check(sim.IntentForBot(1)!=BotIntent.Pursue,"Bot chased an escaped target outside the local range");

        sim=NearbyWorld(6);cp=sim.CaptureCheckpoint();cp.ProtectionUntil[0]=sim.Elapsed+3;
        sim.RestoreCheckpoint(cp);PlanAll(sim);
        Check(Enumerable.Range(1,5).All(owner=>sim.IntentForBot(owner)!=BotIntent.Pursue),"Bots hunted a protected human");

        sim=NearbyWorld(6,humanMass:1000);PlanAll(sim);
        Check(sim.IntentForBot(1)==BotIntent.Retreat,"Bot did not abandon a human who became larger");

        sim=NearbyWorld(6);cp=sim.CaptureCheckpoint();
        cp.Bodies[64].Mass=5000;cp.Bodies[64].Position=cp.Bodies[64].Previous=cp.Bodies[16].Position+new V2(10,0);
        sim.RestoreCheckpoint(cp);PlanAll(sim);
        Check(sim.IntentForBot(1)==BotIntent.Retreat,"Pursuit overrode a nearby actual threat");
    }

    private static void VerifyOffer()
    {
        var sim=NearbyWorld(45.5f,humanMass:2000,botMass:50);PlanAll(sim);var cp=sim.CaptureCheckpoint();
        V2 toward=cp.Bodies[0].Position-cp.Bodies[80].Position;
        Check(sim.IntentForBot(5)==BotIntent.Pursue&&
            cp.Directions[5].X*toward.X+cp.Directions[5].Y*toward.Y>0,
            "Selected smaller bot did not deliberately approach the edible human");
        Check(Enumerable.Range(1,5).Count(owner=>sim.IntentForBot(owner)==BotIntent.Pursue)==1&&sim.AISplitActions==0,
            "Offer behavior spread to all bots or launched splits");
        cp.Tick=1240;sim.RestoreCheckpoint(cp);PlanAll(sim);
        Check(sim.IntentForBot(5)!=BotIntent.Pursue,"Gift approach continued beyond its short window");
    }
}
