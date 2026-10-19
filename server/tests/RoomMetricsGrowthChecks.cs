using System.Reflection;
using Ball.Domain;
using Ball.Network.V1;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;
internal static partial class RoomRuntimeMetricsChecks
{
    private static MatchSimulation FullFeedPool()
    {
        var sim=new MatchSimulation(new MatchConfig(GameMode.Free,seed:9127,players:1,foodCount:0,playerStartMass:30000,uniformStartMass:true,minimumViruses:0));
        sim.SetHumanControlled(0,true);sim.Step(new PlayerCommand{Direction=new V2(1,0)});
        FillFeedPool(sim);
        typeof(MatchSimulation).GetField("worldEntityGeneration",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(sim,1);
        return sim;
    }
    private static void FillFeedPool(MatchSimulation sim)
    {
        for(int i=0;i<sim.Pellets.Length;i++)
        {var p=new V2(10+i%32,10+i/32);sim.Pellets[i]=new Pellet{Active=true,Position=p,Previous=p,Mass=1,LifeGeneration=1};}
    }
    public static async Task RunGrowth()
    {
        var sim=FullFeedPool();var metrics=Internal("RoomRuntimeMetrics");Call(metrics,"Initialize",sim);
        var spec=new RoomSpec("GROWTH","GROWTH",1,"free",1,0,30000,[new("owner",0,"Owner")]);
        int initial=sim.Pellets.Length;
        for(int expansion=0;expansion<5;expansion++)
        {
            FillFeedPool(sim);Call(metrics,"ObserveAuthority",sim,false);
            var before=Snapshot(Call(metrics,"Snapshot",spec)!).GetProperty("authority").GetProperty("transitions");
            long born=before.GetProperty("feedBorn").GetInt64(),removed=before.GetProperty("feedRemoved").GetInt64();
            int capacity=sim.Pellets.Length;
            for(int tick=0;tick<5&&sim.Pellets.Length==capacity;tick++)sim.Step(new PlayerCommand{Direction=new V2(1,0),Feed=true});
            Check(sim.Pellets.Length>capacity,"Real feed did not grow the pool");
            Call(metrics,"ObserveAuthority",sim,false);Call(metrics,"ObserveAuthority",sim,false);
            var after=Snapshot(Call(metrics,"Snapshot",spec)!).GetProperty("authority");
            Check(after.GetProperty("transitions").GetProperty("feedBorn").GetInt64()==born+1&&after.GetProperty("transitions").GetProperty("feedRemoved").GetInt64()==removed,
                "Growth lost old lifetimes, fabricated absent-slot deaths, or counted the new birth twice");
            Check(after.GetProperty("current").GetProperty("feed").GetInt32()==capacity+1,"Growth count incorrect");
        }
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Critical));
        var live=FullFeedPool();
        using(var peer=new ActorPeer())
        await using(var actor=new RoomActor(spec,logs.CreateLogger("growth"),checkpoint:live.CaptureCheckpoint(),admission:new RoomAdmissionCheckpoint()))
        {
            peer.Actor=actor;
            Check(await actor.AttachAsync(peer,new AdmissionClaims(spec.RoomId,1,"owner",0,"player",DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60,"growth-ticket"),default),"growth attach failed");
            var baseline=await peer.Baseline.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var command=peer.Wrap(baseline);command.Control=new ControlFrame{ControlSeq=1,Steering=SteeringIntent.SetDirection,DirectionX=32767,FeedHeld=true};actor.Receive(peer.Id,command);
            await Until(()=>Snapshot(actor.RuntimeMetrics).GetProperty("authority").GetProperty("current").GetProperty("feed").GetInt32()>initial,"live feed growth");
            int tick=actor.CurrentTick;await Until(()=>actor.CurrentTick>=tick+5,"post-growth authority continues");
            Check(!actor.IsFaulted&&peer.CloseReason is null,"Live actor or peer died after feed expansion");
            // Inject an observation-only defect. Simulation and transport must survive.
            var observer=typeof(RoomActor).GetField("runtimeMetrics",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(actor)!;
            observer.GetType().GetField("owners",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(observer,Array.Empty<int>());
            await Until(()=>!Snapshot(actor.Status).GetProperty("authorityMetricsAvailable").GetBoolean(),"metrics isolation");
            tick=actor.CurrentTick;await Until(()=>actor.CurrentTick>=tick+5,"authority survives observation failure");
            Check(!actor.IsFaulted&&peer.CloseReason is null,"Optional metrics failure killed gameplay");
        }
        await using(var registry=new RoomRegistry(logs))
        {
            var actor=registry.Provision(spec);Check(registry.Healthy,"new registry unhealthy");
            typeof(RoomActor).GetField("actorFailure",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(actor,"FixtureFailure");
            Check(!registry.Healthy&&Snapshot(actor.Status).GetProperty("faulted").GetBoolean(),"Failed actor advertised healthy");
        }
        Console.WriteLine("ROOM_METRICS_GROWTH PASS five_real_expansions exact_life_counts live_actor_survives_growth observer_failure_isolated failed_room_health");
    }
}
