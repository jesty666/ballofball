using System.Diagnostics;
using Ball.Domain;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

internal static class RoomCapacityChecks
{
    private static void Check(bool condition,string reason)
    { if(!condition)throw new InvalidOperationException(reason); }
    private static void Reject(Action action,string reason)
    { bool rejected=false;try{action();}catch(ArgumentException){rejected=true;}Check(rejected,reason); }

    public static async Task Run()
    {
        Check(TeamRules.TeamCount==8 && TeamRules.MaxMembersPerTeam==5 && MatchConfig.MaxFreePlayers==50,
            "Current product capacity constants diverged");
        await using(var currentRegistry=new RoomRegistry(logsForCapacity()))
        {
            var current=new RoomSpec("current","CURRENT50",1,"free",50,0,100,[],DurationSeconds:720);
            currentRegistry.Prepare(current);
            Reject(()=>currentRegistry.Prepare(current with {Players=51}),"New free authority admitted player 51");
        }
        var free=new MatchConfig(GameMode.Free,players:60,foodCount:0);
        Check(free.Players==60,"Free mode rejected 60 players");
        Reject(()=>new MatchConfig(GameMode.Free,players:61,foodCount:0),"Free mode accepted player 61");
        Reject(()=>new MatchConfig(GameMode.Free,players:61,foodCount:0,allowLegacyTeamCapacity:true),"Team compatibility bypassed the free limit");
        var teams=new MatchConfig(GameMode.Teams,players:40,foodCount:0);
        Check(teams.TeamCount==8 && Enumerable.Range(0,40).Select(teams.ExternalTeamId).Distinct().Count()==8 &&
            Enumerable.Range(0,40).GroupBy(teams.ExternalTeamId).All(group=>group.Count()==5),"Default forty-player roster was not eight teams of five");
        Reject(()=>new MatchConfig(GameMode.Teams,players:41,foodCount:0),"New team game accepted player 41");
        Reject(()=>new MatchConfig(GameMode.Teams,players:9,foodCount:0,teamIds:Enumerable.Range(100,9).ToArray()),"New team game accepted a ninth explicit team");
        Reject(()=>new MatchConfig(GameMode.Teams,players:7,foodCount:0,teamIds:[1,1,1,1,1,1,2]),"New roster accepted a sixth team member");
        Reject(()=>TeamRules.CreateBalancedRoster(41),"Default roster helper admitted legacy capacity implicitly");
        var legacy=new MatchConfig(GameMode.Teams,players:50,foodCount:0,allowLegacyTeamCapacity:true);
        Check(legacy.TeamCount==10 && legacy.ExternalTeamId(49)==10,"Explicit historical roster wrapped teams nine and ten into current teams");
        Reject(()=>new MatchConfig(GameMode.Teams,players:51,foodCount:0,allowLegacyTeamCapacity:true),"Legacy compatibility exceeded its historical cap");
        await CheckLegacyCheckpoint(legacy);
        Console.WriteLine("ROOM_CAPACITY_CHECKS PASS free50_new_registry_reject51 legacy_domain60_reject61 teams8x5_reject41 ninth_team sixth_member explicit_legacy50 real_checkpoint_registry_restart new_prepare_strict");
    }

    private static ILoggerFactory logsForCapacity()=>LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));

    private static async Task CheckLegacyCheckpoint(MatchConfig configuration)
    {
        string directory=Path.Combine(Path.GetTempPath(),"ball-capacity-checkpoint-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        try
        {
            await using var store=new RoomCheckpointStore(Path.Combine(directory,"checkpoints"));
            using var permits=new RoomCreationPermitStore(Path.Combine(directory,"operations"));
            var spec=new RoomSpec("LEGACY-CAPACITY","LEGACY-CAPACITY",1,"teams",50,0,100,
                [new MemberSpec("legacy-first",0,"First"),new MemberSpec("legacy-last",49,"Last")]);
            var simulation=new MatchSimulation(configuration);
            for(int tick=0;tick<3;tick++)simulation.Step(new PlayerCommand());
            await store.EnqueueDurableAsync(spec,simulation.CaptureCheckpoint(),new RoomAdmissionCheckpoint());
            int firstTick;
            await using(var registry=new RoomRegistry(logs,store,suppliedPermits:permits))
            {
                var actor=registry.Find(spec.RoomId);Check(actor is not null,"Legacy checkpoint was silently discarded");
                Check(actor!.Spec.Players==50,"Legacy authority was silently reduced to forty slots");
                var clock=Stopwatch.StartNew();
                while(actor.CurrentTick<=3 && clock.Elapsed.TotalSeconds<3)await Task.Delay(5);
                Check(actor.CurrentTick>3,"Restored legacy authority did not continue from its saved tick");firstTick=actor.CurrentTick;
                Reject(()=>registry.Prepare(spec with{RoomId="NEW-LEGACY-FORBIDDEN",RequestId="NEW-LEGACY-FORBIDDEN"}),
                    "HTTP prepare validation allowed a new legacy-sized room");
            }
            await store.FlushAsync();
            await using(var registry=new RoomRegistry(logs,store,suppliedPermits:permits))
            {
                var actor=registry.Find(spec.RoomId);Check(actor is not null && actor.CurrentTick>=firstTick && actor.Spec.Players==50,
                    "A second real registry restart lost legacy identity, capacity or progress");
                Reject(()=>registry.Prepare(spec),"An existing oversized checkpoint weakened new prepare validation");
            }
            Check(store.LoadAll().Single().Spec.Members.Any(member=>member.PlayerSlot==49),"Legacy slot 49 was dropped from persisted membership");
        }
        finally{Directory.Delete(directory,true);}
    }
}
