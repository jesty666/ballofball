using Ball.Domain;

internal static class HumanTeammateSupportChecks
{
    private static void Check(bool ok,string reason)
    { if(!ok)throw new InvalidOperationException("Human teammate support: "+reason); }
    private static Body Cell(int owner,float mass,float x,float y,int generation) => new() {
        Active=true,Owner=owner,Mass=mass,Position=new V2(x,y),Previous=new V2(x,y),ExternalId=-1,
        Generation=generation,Velocity=new V2(1,0),LastVelocity=new V2(1,0),MergeAt=1000 };
    private static MatchSimulation World(float humanMass=100,float botMass=600,bool enabled=true,GameMode mode=GameMode.Teams,int[]? teams=null)
    {
        var sim=new MatchSimulation(new MatchConfig(mode,players:3,foodCount:0,duration:720,
            uniformStartMass:true,teamIds:mode==GameMode.Teams?teams??new[]{1,1,2}:null,humanTeammateSupport:enabled));
        var cp=sim.CaptureCheckpoint();cp.Tick=100;cp.Generation=100;
        Array.Clear(cp.Bodies);Array.Clear(cp.Pellets);Array.Clear(cp.VirusActive);Array.Clear(cp.ProtectionUntil);
        cp.HumanControlled[0]=cp.HumanControlled[2]=true;cp.HumanControlled[1]=false;
        cp.Bodies[0]=Cell(0,humanMass,120,125,1);cp.Bodies[0].Velocity=default;
        cp.Bodies[16]=Cell(1,botMass,112,125,2);cp.Bodies[32]=Cell(2,100,230,230,3);cp.Bodies[32].Velocity=default;
        sim.RestoreCheckpoint(cp);return sim;
    }
    public static void Run()
    {
        var small=World();small.Step(new PlayerCommand[3]);
        Check(small.IntentForBot(1)==BotIntent.Support&&small.AISupportFeeds==1&&small.AISplitActions==0,
            "Bot did not feed a smaller human without an enemy target");
        Check(small.PlayerMass[1]<600&&small.PlayerMass[1]>550,"Support changed action mass rules");
        var received=small.PlayerMass[0];int notices=0;
        for(int i=0;i<700;i++)
        {
            small.Step(new PlayerCommand[3]);
            notices+=small.LastIngestions.Count(e=>e.EnemyEliminated);
            if(small.Bodies.Count(b=>b.Active&&b.Owner==1)==1&&small.PlayerMass[1]<=32)break;
        }
        Check(small.AISplitActions>0&&small.AISupportFeeds>1,"Bot did not continue from feed to split support");
        Check(small.Bodies.Count(b=>b.Active&&b.Owner==1)==1&&small.PlayerMass[1]<=32,
            "Bot stopped before exhausting legal split/feed mass: mass="+small.PlayerMass[1]+" cells="+small.Bodies.Count(b=>b.Active&&b.Owner==1));
        Check(small.PlayerMass[0]>received+400&&notices==0,"Human did not receive support or friendly support announced a kill");
        int feeds=small.AISupportFeeds,splits=small.AISplitActions;
        for(int i=0;i<30;i++)small.Step(new PlayerCommand[3]);
        Check(small.AISupportFeeds==feeds&&small.AISplitActions==splits,"Exhausted bot kept issuing unsuccessful actions");
        Check(small.CaptureCheckpoint().AISupportPhases[1]==BotSupportPhase.Grow&&small.IntentForBot(1)!=BotIntent.Support,
            "Exhausted donor kept hovering in support instead of farming");
        float departedGap=(small.Bodies.First(b=>b.Active&&b.Owner==1).Position-small.Bodies[0].Position).Length;
        var growthReplay=SimulationBaseline.Decode(SimulationBaseline.Capture(small,1,1).Encode()).Restore();
        var growthRecovery=World();growthRecovery.RestoreCheckpoint(small.CaptureCheckpoint());
        for(int i=0;i<100;i++)
        {
            small.Step(new PlayerCommand[3]);growthReplay.Step(new PlayerCommand[3]);growthRecovery.Step(new PlayerCommand[3]);
            byte[] expected=SimulationBaseline.Capture(small,1,1).Encode();
            Check(expected.SequenceEqual(SimulationBaseline.Capture(growthReplay,1,1).Encode())&&
                expected.SequenceEqual(SimulationBaseline.Capture(growthRecovery,1,1).Encode()),"Farming phase lost on replay/recovery");
        }
        Check((small.Bodies.First(b=>b.Active&&b.Owner==1).Position-small.Bodies[0].Position).Length>departedGap+2,
            "Exhausted donor did not leave the human's immediate area");
        // Native pellet ingestion crosses the return threshold, then a real
        // distant donor steers home before resuming legal split/feed actions.
        var grown=World(1000,179);var growing=grown.CaptureCheckpoint();growing.AISupportPhases[1]=BotSupportPhase.Grow;
        growing.Bodies[16].Position=growing.Bodies[16].Previous=new V2(65,125);
        growing.Pellets[0]=new Pellet {Active=true,Mass=3,Position=new V2(65,125),Previous=new V2(65,125),LifeGeneration=1};
        grown.RestoreCheckpoint(growing);grown.Step(new PlayerCommand[3]);
        Check(grown.PlayerMass[1]>=180,"Growth fixture did not ingest the native pellet");
        float farGap=(grown.Bodies[16].Position-grown.Bodies[0].Position).Length;
        int feedBefore=grown.AISupportFeeds,splitBefore=grown.AISplitActions;
        for(int i=0;i<140;i++)grown.Step(new PlayerCommand[3]);
        Check((grown.Bodies[16].Position-grown.Bodies[0].Position).Length<farGap-5&&
            grown.CaptureCheckpoint().AISupportPhases[1]==BotSupportPhase.Deliver,"Grown bot did not return from beyond encounter range");
        for(int i=0;i<400&&grown.AISupportFeeds==feedBefore&&grown.AISplitActions==splitBefore;i++)grown.Step(new PlayerCommand[3]);
        Check(grown.AISupportFeeds>feedBefore||grown.AISplitActions>splitBefore,"Returned bot never resumed donation");

        foreach(int corruption in new[]{0,1,2})
        {
            var target=World();byte[] before=SimulationBaseline.Capture(target,1,1).Encode();var invalid=target.CaptureCheckpoint();
            if(corruption==0)invalid.AISupportPhases=null!;
            else if(corruption==1)invalid.AISupportPhases[1]=(BotSupportPhase)99;
            else invalid.HumanSupportGrowthCycle=false;
            bool invalidRejected=false;try{target.RestoreCheckpoint(invalid);}catch(ArgumentException){invalidRejected=true;}
            Check(invalidRejected&&before.SequenceEqual(SimulationBaseline.Capture(target,1,1).Encode()),"Invalid growth phase mutated a live simulation");
        }
        var large=World(1000,200);large.Step(new PlayerCommand[3]);
        Check(large.AISplitActions==1&&large.AISupportFeeds==0,"Edible donor did not split to a larger human");
        var distant=World();distant.Bodies[0].Position=distant.Bodies[0].Previous=new V2(30,30);distant.Step(new PlayerCommand[3]);
        Check(distant.IntentForBot(1)!=BotIntent.Support&&distant.AISupportFeeds==0,"Bot fed a remote player across the map");
        foreach(var sim in new[]{World(mode:GameMode.Free),World(teams:new[]{1,2,3}),World(teams:new[]{0,0,2}),World(enabled:false)})
        {sim.Step(new PlayerCommand[3]);Check(sim.AISupportFeeds==0,"Free/enemy/unassigned/legacy bot used forced human support");}
        var botOnly=World();botOnly.SetHumanControlled(0,false);botOnly.Step(new PlayerCommand[3]);
        Check(botOnly.AISupportFeeds==0,"A bot was mistaken for a human recipient");
        var protectedHuman=World(1000,200);var cp=protectedHuman.CaptureCheckpoint();cp.ProtectionUntil[0]=protectedHuman.Elapsed+3;
        protectedHuman.RestoreCheckpoint(cp);protectedHuman.Step(new PlayerCommand[3]);
        Check(protectedHuman.AISplitActions==0&&protectedHuman.AISupportFeeds==1,"Bot split cells into an invulnerable receiver");
        var blocked=World();blocked.Bodies[32].Mass=1000;blocked.Bodies[32].Position=blocked.Bodies[32].Previous=new V2(117,125);
        blocked.Step(new PlayerCommand[3]);
        Check(blocked.AISplitActions==0&&blocked.AISupportFeeds==0,"Donation fed an enemy blocking the recipient");
        var full=World(5000,50);for(int i=1;i<16;i++)full.Bodies[16+i]=Cell(1,50,112,125,10+i);
        full.Step(new PlayerCommand[3]);
        Check(full.AISupportFeeds==1&&full.AISplitActions==0,"Full fragment slots did not fall back to feeding");

        foreach(int policy in new[]{0,1,2})foreach(bool stops in new[]{false,true})foreach(int respawn in new[]{2,3})
        {
            bool enabled=policy>0;
            var cfg=new MatchConfig(GameMode.Teams,players:3,foodCount:0,teamIds:new[]{1,1,2},
                humanTeammateSupport:enabled,humanSupportGrowthCycle:policy==2,feedStopsAtBoundary:stops,respawnProtectionSeconds:respawn);
            var sim=new MatchSimulation(cfg);var encoded=SimulationBaseline.Capture(sim,1,1).Encode();
            var restored=SimulationBaseline.Decode(encoded).Restore();
            Check(restored.Config.HumanTeammateSupport==enabled&&restored.Config.HumanSupportGrowthCycle==(policy==2)&&restored.Config.FeedStopsAtBoundary==stops&&
                restored.Config.RespawnProtectionTicks==respawn*25&&encoded.SequenceEqual(SimulationBaseline.Capture(restored,1,1).Encode()),
                "New/legacy replay rules failed exact round trip");
        }
        var source=World();for(int i=0;i<40;i++)source.Step(new PlayerCommand[3]);
        var replay=SimulationBaseline.Decode(SimulationBaseline.Capture(source,1,1).Encode()).Restore();
        var recovery=World();recovery.RestoreCheckpoint(source.CaptureCheckpoint());
        for(int i=0;i<180;i++)
        {
            source.Step(new PlayerCommand[3]);replay.Step(new PlayerCommand[3]);recovery.Step(new PlayerCommand[3]);
            var encoded=SimulationBaseline.Capture(source,1,1).Encode();
            Check(encoded.SequenceEqual(SimulationBaseline.Capture(replay,1,1).Encode())&&
                encoded.SequenceEqual(SimulationBaseline.Capture(recovery,1,1).Encode()),"Support diverged after checkpoint/replay at "+source.Tick);
        }
        bool rejected=false;try {World(enabled:false).RestoreCheckpoint(source.CaptureCheckpoint());}catch(ArgumentException){rejected=true;}
        Check(rejected,"Recovery silently changed the human support policy");
        Console.WriteLine("HUMAN_TEAMMATE_SUPPORT_CHECKS PASS nearby_human_only feed_small_then_split drain_to_legal_minimum leave_to_farm native_pellet_growth return_at_180 repeat_donation no_enemy_feed protected_receiver full_slots cooldown no_friendly_notice legacy_rules twelve_replay_configs farming_checkpoint_determinism");
    }
}
