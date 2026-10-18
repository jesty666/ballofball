using Ball.Domain;
using Ball.RoomServer;
using Microsoft.Extensions.Logging.Abstractions;

internal static class TeamWorldPolicyChecks
{
    private static void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException("Team world policy: "+reason);}
    private static int Leader(MatchSimulation sim)=>( (int[])typeof(MatchSimulation).GetField("aiLeaders",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(sim)!)[0];
    public static void Run()
    {
        var teams=new MatchConfig(GameMode.Teams,players:2,playerStartMass:1);
        var free=new MatchConfig(GameMode.Free,players:2,playerStartMass:1);
        Check(teams.FoodCount==3400&&teams.MinimumViruses==18,"team density changed");
        Check(free.FoodCount==3000&&free.MinimumViruses==14,"new free density");
        CheckPopulation(teams,60,6);
        CheckPopulation(free,36,2);
        // The explicit eight-virus population is also the old refill policy.
        // Both JSON checkpoints and binary replay must retain that cadence.
        var legacyFree=new MatchConfig(GameMode.Free,players:2,foodCount:2850,playerStartMass:1,minimumViruses:8);
        CheckPopulation(legacyFree,30,1);
        var legacyFreeCheckpoint=new MatchSimulation(legacyFree).CaptureCheckpoint();legacyFreeCheckpoint.MinimumViruses=null;
        new MatchSimulation(legacyFree).RestoreCheckpoint(legacyFreeCheckpoint);
        bool freeRejected=false;var newFree=new MatchSimulation(free);var newFreeBefore=SimulationBaseline.Capture(newFree,1,1).Encode();
        try{newFree.RestoreCheckpoint(legacyFreeCheckpoint);}catch(ArgumentException){freeRejected=true;}
        Check(freeRejected&&newFreeBefore.SequenceEqual(SimulationBaseline.Capture(newFree,1,1).Encode()),"old free checkpoint silently upgraded or rejection mutated state");
        CheckAuthorityDefaults();
        CheckSpawnMass();
        var oldConfig=new MatchConfig(GameMode.Teams,players:6,foodCount:20,independentBotTeams:false,minimumViruses:8);
        var old=new MatchSimulation(oldConfig);var legacy=old.CaptureCheckpoint();legacy.IndependentBotTeams=null;legacy.MinimumViruses=null;
        new MatchSimulation(oldConfig).RestoreCheckpoint(legacy);
        var current=new MatchSimulation(new MatchConfig(GameMode.Teams,players:6,foodCount:20));
        byte[] before=SimulationBaseline.Capture(current,1,1).Encode();bool rejected=false;
        try{current.RestoreCheckpoint(legacy);}catch(ArgumentException){rejected=true;}
        Check(rejected&&before.SequenceEqual(SimulationBaseline.Capture(current,1,1).Encode()),"legacy policy silently reinterpreted or rejection mutated state");
        foreach(bool independent in new[]{true,false})
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Teams,players:6,foodCount:0,teamIds:new[]{1,1,1,1,1,2},independentBotTeams:independent));
            Array.Clear(sim.VirusActive);
            for(int owner=0;owner<6;owner++)sim.SetHumanControlled(owner,owner==5);
            for(int frame=0;frame<200;frame++)
            {
                sim.Step(new PlayerCommand[6]);
                if(independent)Check(Leader(sim)==-1&&sim.AISupportFeeds==0&&
                    Enumerable.Range(0,5).All(owner=>sim.IntentForBot(owner)!=BotIntent.Support),"pure bots used leader pooling or donation");
            }
            if(!independent)Check(Leader(sim)>=0,"legacy pooling rule was changed");
        }
        Console.WriteLine("TEAM_WORLD_POLICY_CHECKS PASS teams_food3400_viruses18_refill60_6 free_food3000_viruses14_refill36_per120ms_2_per_second free_teams_all_slots_start_respawn50_normal_split_feed food_adds1 protection3s checkpoint_replay legacy100_24_preserved pure_bot_teams_independent human_support_separate");
    }

    private static void CheckSpawnMass()
    {
        foreach(var mode in new[]{GameMode.Free,GameMode.Teams})
        {
            var foodConfig=new MatchConfig(mode,players:2,foodCount:1,playerStartMass:50,uniformStartMass:true,minimumViruses:0);
            var foodSeed=new MatchSimulation(foodConfig).CaptureCheckpoint();
            foodSeed.HumanControlled[1]=true;
            foodSeed.Bodies[0].Position=foodSeed.Bodies[0].Previous=new V2(125,125);
            foodSeed.Bodies[16].Position=foodSeed.Bodies[16].Previous=new V2(20,20);
            foodSeed.Pellets[0].Position=foodSeed.Pellets[0].Previous=new V2(125,125);
            var foodWorld=new MatchSimulation(foodConfig);foodWorld.RestoreCheckpoint(foodSeed);foodWorld.Step(new PlayerCommand[2]);
            Check(foodWorld.PlayerMass[0]==51&&!foodWorld.Pellets[0].Active,"one food must add exactly one score to fifty-point spawn");
            var config=new MatchConfig(mode,players:4,foodCount:0,playerStartMass:50,uniformStartMass:true,minimumViruses:0);
            var sim=new MatchSimulation(config);
            Check(sim.PlayerMass.All(mass=>mass==50)&&sim.SpawnVersions.All(version=>version==1),"initial fifty score not applied to every human/AI seat");
            for(int owner=0;owner<4;owner++)sim.SetHumanControlled(owner,true);
            foreach(bool split in new[]{true,false})
            {
                var actionWorld=new MatchSimulation(config);
                for(int owner=0;owner<4;owner++)actionWorld.SetHumanControlled(owner,true);
                var move=Enumerable.Range(0,4).Select(_=>new PlayerCommand{Direction=new V2(1,0)}).ToArray();
                for(int tick=0;tick<3;tick++)actionWorld.Step(move);
                move[0]=new PlayerCommand{Direction=new V2(1,0),Split=split,Feed=!split};
                actionWorld.Step(move);
                Check(split?actionWorld.Bodies.Count(body=>body.Active&&body.Owner==0)==2:
                    actionWorld.Pellets.Any(p=>p.Active),"fifty score did not permit normal "+(split?"split":"feed"));
            }
            var actions=Enumerable.Range(0,4).Select(_=>new PlayerCommand{Direction=new V2(1,0),Split=true,Feed=true}).ToArray();
            // Kill an owner after growth and fragmentation. Both the continuing
            // authority and its checkpoint/replay restorations must respawn at
            // the configured start mass, never the pre-death mass.
            sim.Bodies[0].Mass=500;
            var warmup=Enumerable.Range(0,4).Select(_=>new PlayerCommand{Direction=new V2(1,0)}).ToArray();
            for(int tick=0;tick<3;tick++)sim.Step(warmup);
            sim.Step(actions);
            Check(sim.Bodies.Count(body=>body.Active&&body.Owner==0)>1,"respawn fixture did not fragment");
            for(int id=0;id<MatchConfig.MaxFragments;id++)sim.Bodies[id].Active=false;
            Array.Clear(sim.Pellets);
            sim.Step(new PlayerCommand[4]);
            var checkpoint=sim.CaptureCheckpoint();var resumed=new MatchSimulation(config);resumed.RestoreCheckpoint(checkpoint);
            var replay=SimulationBaseline.Capture(sim,1,1).Encode();var restored=SimulationBaseline.Decode(replay).Restore();
            for(int tick=0;tick<80&&sim.SpawnVersions[0]<2;tick++)
                foreach(var world in new[]{sim,resumed,restored})world.Step(new PlayerCommand[4]);
            foreach(var world in new[]{sim,resumed,restored})
                Check(world.SpawnVersions[0]==2&&world.PlayerMass[0]==50&&world.Bodies.Count(body=>body.Active&&body.Owner==0)==1&&
                    world.SpawnProtectionRemaining(0)>0&&world.SpawnProtectionRemaining(0)<=3,"respawn fifty score or three-second protection not retained");
            var expected=SimulationBaseline.Capture(sim,1,1).Encode();
            Check(expected.SequenceEqual(SimulationBaseline.Capture(resumed,1,1).Encode())&&
                expected.SequenceEqual(SimulationBaseline.Capture(restored,1,1).Encode()),"respawn continuation differs after recovery");
            var legacy=new MatchSimulation(new MatchConfig(mode,players:4,foodCount:0,playerStartMass:100,uniformStartMass:true,minimumViruses:0));
            Check(legacy.PlayerMass.All(mass=>mass==100),"explicit legacy start mass reinterpreted");
        }
    }

    private static void CheckPopulation(MatchConfig config,int foodBatch,int virusBatch)
    {
        var sim=new MatchSimulation(config);sim.SetHumanControlled(1,true);Array.Clear(sim.Bodies);
        Check(sim.VirusActive.Count(v=>v)==config.MinimumViruses,"initial virus population");
        for(int i=0;i<600;i++)sim.Pellets[i].Active=false;
        Array.Clear(sim.VirusActive);
        for(int i=0;i<2;i++)sim.Step(new PlayerCommand[2]);
        Check(sim.Pellets.Take(config.FoodCount).Count(p=>p.Active)==config.FoodCount-600,"food replenished before three-tick cadence");
        sim.Step(new PlayerCommand[2]);
        Check(sim.Pellets.Take(config.FoodCount).Count(p=>p.Active)==config.FoodCount-600+foodBatch,"food replenishment batch");
        for(int i=3;i<24;i++)sim.Step(new PlayerCommand[2]);
        Check(sim.VirusActive.All(v=>!v),"viruses replenished before one-second cadence");
        sim.Step(new PlayerCommand[2]);
        Check(sim.VirusActive.Count(v=>v)==virusBatch,"virus replenishment cadence");
        for(int i=25;i<100;i++)sim.Step(new PlayerCommand[2]);
        Check(sim.VirusActive.Count(v=>v)==Math.Min(config.MinimumViruses,virusBatch*4),"empty population refill target/budget");
        Check(sim.Pellets.Take(config.FoodCount).All(p=>p.Active),"consumed food not restored within four seconds");
        var checkpoint=sim.CaptureCheckpoint();var resumed=new MatchSimulation(config);resumed.RestoreCheckpoint(checkpoint);
        var bytes=SimulationBaseline.Capture(sim,1,1).Encode();var restored=SimulationBaseline.Decode(bytes).Restore();
        Check(bytes.SequenceEqual(SimulationBaseline.Capture(restored,1,1).Encode()),"density policy replay round trip");
        for(int i=0;i<100;i++){sim.Step(new PlayerCommand[2]);restored.Step(new PlayerCommand[2]);resumed.Step(new PlayerCommand[2]);}
        var expected=SimulationBaseline.Capture(sim,1,1).Encode();
        Check(expected.SequenceEqual(SimulationBaseline.Capture(restored,1,1).Encode())&&
            expected.SequenceEqual(SimulationBaseline.Capture(resumed,1,1).Encode()),"density replay/checkpoint continuation");
        Check(sim.VirusActive.Count(v=>v)==config.MinimumViruses,"virus target not fully restored or exceeded");
    }

    private static void CheckAuthorityDefaults()
    {
        foreach(var mode in new[]{GameMode.Free,GameMode.Teams})
        foreach(int? storedViruses in new int?[]{null,8,mode==GameMode.Teams?24:14,mode==GameMode.Teams?18:14})
        {
            bool recovered=storedViruses!=null;
            // The null-metadata legacy case is represented by an existing
            // checkpoint too; a separate no-checkpoint actor tests new rooms.
            int food=recovered?mode==GameMode.Teams?3400:2850:mode==GameMode.Teams?3400:3000;
            var spec=new RoomSpec("density","density",1,mode==GameMode.Teams?"teams":"free",2,food,1,[]);
            MatchSimulationCheckpoint? checkpoint=null;
            if(recovered)
                checkpoint=new MatchSimulation(new MatchConfig(mode,players:2,foodCount:food,playerStartMass:1,uniformStartMass:true,
                    minimumViruses:storedViruses!.Value)).CaptureCheckpoint();
            var actor=new RoomActor(spec,NullLogger.Instance,checkpoint:checkpoint);
            try
            {
                var sim=(MatchSimulation)typeof(RoomActor).GetField("simulation",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(actor)!;
                Check(sim.Config.MinimumViruses==(storedViruses??(mode==GameMode.Teams?18:14)),"authority changed explicit or new density");
            }
            finally{actor.DisposeAsync().AsTask().GetAwaiter().GetResult();}
            if(storedViruses!=8)continue;
            checkpoint!.MinimumViruses=null;
            var legacyActor=new RoomActor(spec,NullLogger.Instance,checkpoint:checkpoint);
            try
            {
                var sim=(MatchSimulation)typeof(RoomActor).GetField("simulation",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(legacyActor)!;
                Check(sim.Config.MinimumViruses==8&&sim.Config.FoodCount==food,"authority upgraded missing legacy population metadata");
            }
            finally{legacyActor.DisposeAsync().AsTask().GetAwaiter().GetResult();}
        }
    }
}
