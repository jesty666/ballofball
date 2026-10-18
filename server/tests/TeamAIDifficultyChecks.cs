using Ball.Domain;
using Ball.RoomServer;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;
using System.Text.Json;

internal static class TeamAIDifficultyChecks
{
    private static void Check(bool ok,string reason)
    {if(!ok)throw new InvalidOperationException("Team AI difficulty: "+reason);}
    private static MatchSimulation World(BotDifficulty difficulty,bool humans=false,int food=0)
    {
        var config=new MatchConfig(GameMode.Teams,players:6,foodCount:food,duration:720,playerStartMass:50,uniformStartMass:true,
            teamIds:new[]{1,1,1,1,1,2},minimumViruses:0,aiDifficulty:difficulty);
        var sim=new MatchSimulation(config);var cp=sim.CaptureCheckpoint();cp.Tick=100;
        Array.Clear(cp.Bodies);Array.Clear(cp.ProtectionUntil);Array.Clear(cp.Pellets);Array.Clear(cp.VirusActive);
        V2[] positions={new(50,50),new(55,50),new(170,170),new(175,170),new(160,175),new(230,30)};
        for(int owner=0;owner<6;owner++)
        {
            cp.HumanControlled[owner]=owner==5||(humans&&owner==0);
            cp.Bodies[owner*16]=new Body {Active=true,Owner=owner,ExternalId=-1,Mass=50,Generation=owner+1,
                Position=positions[owner],Previous=positions[owner],Velocity=new(1,0),LastVelocity=new(1,0)};
        }
        cp.Generation=6;sim.RestoreCheckpoint(cp);return sim;
    }
    private static void Position(MatchSimulation sim,int owner,float mass,float x,float y)
    {
        var b=sim.Bodies[owner*16];b.Mass=mass;b.Position=b.Previous=new(x,y);sim.Bodies[owner*16]=b;
    }
    public static void Run()
    {
        CheckDifficultySeparation();CheckHumanDelivery();CheckDocking();CheckPairsAndRover();CheckStableTargets();CheckRecovery();CheckAuthority();
        Console.WriteLine("TEAM_AI_DIFFICULTY_CHECKS PASS low_wander medium_hunt all_levels_human_delivery high_pairs_2_2_rover virus_harvest stable_analog checkpoint_replay rejection_atomic authority");
    }
    private static void CheckDifficultySeparation()
    {
        foreach(var level in new[]{BotDifficulty.Low,BotDifficulty.Medium,BotDifficulty.High})
        {
            var sim=World(level);Position(sim,0,300,100,100);Position(sim,5,50,115,100);
            bool pursuit=false;
            for(int i=0;i<15;i++)
            {sim.Step(new PlayerCommand[6]);pursuit|=sim.GoalForBot(0)==BotGoal.Pursue||sim.IntentForBot(0)==BotIntent.SplitAttack;}
            Check(level==BotDifficulty.Low?!pursuit:pursuit,"pursuit not separated at "+level);
            if(level==BotDifficulty.Low)Check(sim.AISplitActions==0,"low bots launched an active split attack");
        }
    }
    private static void CheckHumanDelivery()
    {
        foreach(var level in new[]{BotDifficulty.Low,BotDifficulty.Medium,BotDifficulty.High})
        {
            var sim=World(level,true);Position(sim,0,1000,125,125);Position(sim,1,200,112,125);
            bool growing=false;V2 drained=new();
            for(int i=0;i<300;i++)
            {
                sim.Step(new PlayerCommand[6]);
                if(sim.CaptureCheckpoint().AISupportPhases[1]==BotSupportPhase.Grow){growing=true;drained=sim.Bodies.First(b=>b.Active&&b.Owner==1).Position;break;}
            }
            Check(sim.AISupportFeeds+sim.AISplitActions>0&&sim.PlayerMass[0]>1000,"no resources delivered to human at "+level);
            Check(growing,"donor did not leave for growth at "+level);
            float before=(drained-sim.Bodies[0].Position).Length;
            for(int i=0;i<80;i++)sim.Step(new PlayerCommand[6]);
            var cp=sim.CaptureCheckpoint();
            Check((cp.Centers[1]-sim.Bodies[0].Position).Length>before+1,"drained donor loitered around human at "+level);
            Check(sim.AIHarvests==0&&sim.AITeamTransfers==0,"human team ran pure-bot tactics at "+level);
            Check(cp.BotTeamPlans.Take(2).All(p=>p.Leader<0&&p.Harvester<0),"human team received pair roles");
            Check(Enumerable.Range(1,4).All(owner=>sim.GoalForBot(owner)!=BotGoal.Pursue&&sim.GoalForBot(owner)!=BotGoal.Harvest),"human helpers hunted instead of farming/delivering");
            VerifyContinuation(sim);
            // Match the staggered owner-1 planning tick. Setting exactly 180
            // several physics ticks early would decay below the threshold.
            while((sim.Tick+1)%5!=1)sim.Step(new PlayerCommand[6]);
            int donor=Array.FindIndex(sim.Bodies,b=>b.Active&&b.Owner==1);
            Check(donor>=0,"growth donor disappeared in isolated support scenario");
            var grown=sim.Bodies[donor];grown.Mass=180;sim.Bodies[donor]=grown;
            sim.Step(new PlayerCommand[6]);
            Check(sim.CaptureCheckpoint().AISupportPhases[1]==BotSupportPhase.Deliver&&sim.GoalForBot(1)==BotGoal.Deliver,
                "grown helper did not return at 180 at "+level+" goal="+sim.GoalForBot(1)+
                " phase="+sim.CaptureCheckpoint().AISupportPhases[1]+" mass="+sim.PlayerMass[1]);
        }
    }
    private static void CheckDocking()
    {
        var sim=World(BotDifficulty.High,true);sim.Step(new PlayerCommand[6]);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var target=typeof(MatchSimulation).GetMethod("CalculateMovementTarget",flags)!;
        V2 center=(V2)target.Invoke(sim,new object[]{1,new V2()})!;
        V2 station=center+new V2(.8f,0);
        var raw=(V2)typeof(MatchSimulation).GetMethod("SupportDirection",flags)!.Invoke(sim,new object[]{1,station})!;
        var result=(V2)typeof(MatchSimulation).GetMethod("SupportSteering",flags)!.Invoke(sim,new object[]{1,sim.Bodies[16],station})!;
        Check(raw.Length>0&&raw.Length<.5f&&result.Length<=raw.Length+.0001f,"small docking input became full speed");
    }
    private static void CheckPairsAndRover()
    {
        var sim=World(BotDifficulty.High);Position(sim,0,400,50,50);Position(sim,1,200,55,50);
        Position(sim,2,350,170,170);Position(sim,3,180,175,170);Position(sim,4,180,160,175);
        for(int v=0;v<2;v++)
        {sim.VirusActive[v]=true;sim.VirusMass[v]=100;sim.Viruses[v]=sim.VirusPrevious[v]=v==0?new(70,50):new(190,170);sim.VirusGenerations[v]=v+1;}
        var seed=sim.CaptureCheckpoint();seed.WorldEntityGeneration=2;sim.RestoreCheckpoint(seed);
        bool pair0=false,pair1=false,rover=false,recoveredHarvest=false,recoveredDelivery=false;
        for(int i=0;i<350;i++)
        {
            sim.Step(new PlayerCommand[6]);var state=sim.CaptureCheckpoint();
            pair0|=state.BotTeamPlans[0].Leader==0&&state.BotTeamPlans[0].Harvester==1;
            pair1|=state.BotTeamPlans[1].Leader==2&&state.BotTeamPlans[1].Harvester==3;
            rover|=state.BotPlans[4].Goal==BotGoal.Deliver&&(state.BotPlans[4].Partner==0||state.BotPlans[4].Partner==2);
            Check(state.BotTeamPlans.Take(2).All(p=>p.Leader!=4&&p.Harvester!=4),"rover became a fixed pair role");
            if(!recoveredHarvest&&state.BotPlans.Any(p=>p.Goal==BotGoal.Harvest))
            {VerifyContinuation(sim);recoveredHarvest=true;}
            if(!recoveredDelivery&&state.BotPlans.Any(p=>p.Goal==BotGoal.Deliver))
            {VerifyContinuation(sim);recoveredDelivery=true;}
        }
        Check(pair0&&pair1&&rover,"two independent pairs and roaming supplier not assigned");
        Check(sim.AIHarvests>0,"cooperative harvest never actually burst a spike");
        Check(sim.AITeamTransfers>0,"paired/roaming delivery never emitted resources");
        Check(recoveredHarvest&&recoveredDelivery,"active harvest/delivery recovery was not exercised");
        var lower=World(BotDifficulty.Medium);for(int i=0;i<100;i++)lower.Step(new PlayerCommand[6]);
        Check(lower.AIHarvests==0&&lower.AITeamTransfers==0,"medium enabled advanced cooperation");
    }
    private static void CheckStableTargets()
    {
        var sim=World(BotDifficulty.Low);Position(sim,0,200,3,3);
        var cp=sim.CaptureCheckpoint();cp.BotPlans[0].Goal=BotGoal.Wander;cp.BotPlans[0].Destination=new(50,3);cp.BotPlans[0].Until=sim.Elapsed+10;
        cp.BotPlans[0].ProgressAt=sim.Elapsed;cp.BotPlans[0].ProgressPosition=new(3,3);sim.RestoreCheckpoint(cp);
        V2 previous=new();int reversals=0;float travel=0;
        for(int i=0;i<150;i++)
        {
            V2 before=sim.Bodies[0].Position;sim.Step(new PlayerCommand[6]);travel+=(sim.Bodies[0].Position-before).Length;
            V2 direction=sim.Bodies[0].Steering.Normalized;
            if(previous.LengthSquared>.1f&&direction.LengthSquared>.1f&&previous.X*direction.X+previous.Y*direction.Y<-.5f)reversals++;
            if(direction.LengthSquared>.1f)previous=direction;
        }
        Check(travel>5&&reversals<=3,"wall waypoint stalled or oscillated: travel="+travel+" reversals="+reversals);
    }
    private static void CheckRecovery()
    {
        var json=new JsonSerializerOptions {IncludeFields=true,IgnoreReadOnlyProperties=true};
        foreach(var level in new[]{BotDifficulty.Legacy,BotDifficulty.Low,BotDifficulty.Medium,BotDifficulty.High})
        {
            var sim=World(level);for(int i=0;i<40;i++)sim.Step(new PlayerCommand[6]);
            var cp=JsonSerializer.Deserialize<MatchSimulationCheckpoint>(JsonSerializer.Serialize(sim.CaptureCheckpoint(),json),json)!;
            var resumed=new MatchSimulation(sim.Config);resumed.RestoreCheckpoint(cp);
            var replay=SimulationBaseline.Decode(SimulationBaseline.Capture(sim,1,1).Encode()).Restore();
            for(int i=0;i<120;i++)
            {
                foreach(var world in new[]{sim,resumed,replay})world.Step(new PlayerCommand[6]);
                var expected=SimulationBaseline.Capture(sim,1,1).Encode();
                Check(expected.SequenceEqual(SimulationBaseline.Capture(resumed,1,1).Encode())&&expected.SequenceEqual(SimulationBaseline.Capture(replay,1,1).Encode()),"checkpoint/replay diverged at "+level+" tick="+sim.Tick);
            }
            if(level==BotDifficulty.Legacy)continue;
            foreach(int corruption in Enumerable.Range(0,5))
            {
                var invalid=sim.CaptureCheckpoint();var before=SimulationBaseline.Capture(sim,1,1).Encode();
                if(corruption==0)invalid.BotPlans=null!;
                else if(corruption==1)invalid.AIDifficulty=0;
                else if(corruption==2)invalid.BotPlans[0].Destination.X=float.NaN;
                else if(corruption==3)invalid.BotTeamPlans[0].Leader=4;
                else invalid.BotPlans[0].Until=sim.Elapsed+1000;
                bool rejected=false;try{sim.RestoreCheckpoint(invalid);}catch(ArgumentException){rejected=true;}
                Check(rejected&&before.SequenceEqual(SimulationBaseline.Capture(sim,1,1).Encode()),"invalid plan partially changed live state");
            }
        }
    }
    private static void VerifyContinuation(MatchSimulation source)
    {
        var json=new JsonSerializerOptions {IncludeFields=true,IgnoreReadOnlyProperties=true};
        var checkpoint=source.CaptureCheckpoint();var expected=new MatchSimulation(source.Config);expected.RestoreCheckpoint(checkpoint);
        var resumed=new MatchSimulation(source.Config);
        resumed.RestoreCheckpoint(JsonSerializer.Deserialize<MatchSimulationCheckpoint>(JsonSerializer.Serialize(checkpoint,json),json)!);
        var replay=SimulationBaseline.Decode(SimulationBaseline.Capture(source,1,1).Encode()).Restore();
        var commands=new PlayerCommand[source.Config.Players];
        for(int i=0;i<100;i++)
        {
            expected.Step(commands);resumed.Step(commands);replay.Step(commands);
            Check(SimulationBaseline.Capture(expected,1,1).Encode().SequenceEqual(SimulationBaseline.Capture(resumed,1,1).Encode())&&
                SimulationBaseline.Capture(expected,1,1).Encode().SequenceEqual(SimulationBaseline.Capture(replay,1,1).Encode()),
                "active cooperation changed after checkpoint/binary replay recovery");
        }
    }
    private static void CheckAuthority()
    {
        foreach(int level in new[]{1,2,3})
        {
            var spec=new RoomSpec("ai-test-"+level,"AI-"+level,1,"teams",40,0,50,Array.Empty<MemberSpec>(),DurationSeconds:720,AiDifficulty:level);
            var actor=new RoomActor(spec,NullLogger.Instance);
            var sim=(MatchSimulation)typeof(RoomActor).GetField("simulation",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(actor)!;
            Check((int)sim.Config.AIDifficulty==level,"authority dropped selected difficulty");
        }
        var old=new RoomSpec("old","OLD-AI",1,"free",2,0,50,Array.Empty<MemberSpec>());
        Check(!JsonSerializer.Serialize(old).Contains("AiDifficulty"),"legacy canonical room spec changed");
        bool invalid=false;try{new RoomActor(old with {AiDifficulty=3},NullLogger.Instance);}catch(ArgumentException){invalid=true;}
        Check(invalid,"free authority accepted team-only AI option");
    }
}
