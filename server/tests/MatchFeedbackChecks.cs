using System.Collections.Concurrent;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class MatchFeedbackChecks
{
    private static void Check(bool value,string reason)
    { if(!value) throw new InvalidOperationException("Match feedback: "+reason); }
    private static Body Body(int owner,float mass,V2 point,int life) => new() {
        Active=true,Owner=owner,ExternalId=-1,Mass=mass,Position=point,Previous=point,Generation=life,MergeAt=1000 };
    private static MatchSimulation World(bool fragments=false)
    {
        var sim=new MatchSimulation(new MatchConfig(GameMode.Free,players:3,foodCount:0,duration:720,playerStartMass:400,uniformStartMass:true));
        var cp=sim.CaptureCheckpoint();cp.Tick=100;cp.Generation=100;
        Array.Clear(cp.Bodies);Array.Clear(cp.VirusActive);Array.Clear(cp.Pellets);
        for(int i=0;i<3;i++){cp.HumanControlled[i]=true;cp.ProtectionUntil[i]=0;}
        cp.Bodies[0]=Body(0,5000,new V2(20,20),1);cp.Bodies[16]=Body(1,400,new V2(20,20),2);
        if(fragments)cp.Bodies[17]=Body(1,100,new V2(20,20),3);
        cp.Bodies[32]=Body(2,100,new V2(230,230),4);
        sim.RestoreCheckpoint(cp);return sim;
    }
    public static async Task Run()
    {
        CheckEliminationNotices();CheckRespawnBoundary();CheckWireState();CheckSocialAtomicState();await CheckActorFanout();await CheckSpectatorCounts();
        Console.WriteLine("MATCH_FEEDBACK_CHECKS PASS enemy_last_fragment_only teammates_silent kill_credit_at_removal outside_aoi spectators legacy_omission respawn75_ticks both_sides_protected split_inherits checkpoint_deadline no_reconnect_replay atomic_bounded_stream stale_life_expiry live_committed_spectator_counts_replacement_disconnect_zero_legacy_omission");
    }
    private static void CheckSocialAtomicState()
    {
        var state=new MatchFeedbackState();state.Apply(new MatchFeedback{Sequence=1,Initial=true},10,3);
        var value=new MatchFeedback{Sequence=2};value.Social.Add(new SocialNotice{Kind=SocialNoticeKind.Watching,ActorName="观众",TargetSlot=1,EventTick=11});
        var bad=value.Clone();bad.Social.Add(new SocialNotice{Kind=(SocialNoticeKind)999,ActorName="伪造",TargetSlot=1,EventTick=11});
        bool rejected=false;try{state.Apply(bad,11,3);}catch(System.IO.InvalidDataException){rejected=true;}
        Check(rejected&&state.Sequence==1&&!state.TryDequeueSocial(out _),"Invalid social mutated partial state");
        Check(state.Apply(value,11,3)&&state.TryDequeueSocial(out var notice)&&notice.ActorName=="观众","Valid social missing");
        Check(!state.Apply(value,11,3)&&!state.TryDequeueSocial(out _),"Duplicate social replayed");
    }
    private static void CheckEliminationNotices()
    {
        foreach(var mode in new[]{GameMode.Free,GameMode.Teams})
        {
            var config=new MatchConfig(mode,players:3,foodCount:0,teamIds:mode==GameMode.Teams?new[]{1,2,3}:null);
            var sim=new MatchSimulation(config);var cp=World(true).CaptureCheckpoint();
            // The second fragment is initially outside the eater's reach.
            cp.Bodies[17].Position=cp.Bodies[17].Previous=new V2(120,120);
            cp.HumanTeammateSupport=config.HumanTeammateSupport;
            cp.HumanSupportGrowthCycle=config.HumanSupportGrowthCycle;
            cp.IndependentBotTeams=config.IndependentBotTeams;cp.MinimumViruses=config.MinimumViruses;
            cp.AISupportPhases=config.HumanSupportGrowthCycle?new BotSupportPhase[config.Players]:null;
            if(mode==GameMode.Teams){cp.TeamMass=new float[3];cp.TeamCenters=new V2[3];}
            sim.RestoreCheckpoint(cp);sim.Step(new PlayerCommand[3]);
            Check(sim.LastIngestions.Count==1&&!sim.LastIngestions[0].EnemyEliminated&&sim.Bodies[17].Active,
                "Ordinary fragment announced in "+mode);
            Check(sim.GetEnemyBodyIngestions(0)==1&&sim.GetPlayerMatchStatistics(0).BodyIngestions==1&&sim.GetPlayerMatchStatistics(0).PlayerEliminations==0,
                "Fragment audio/history counters were changed");
            // A different eater takes the final fragment. Credit belongs to
            // this removal, not the earlier partial eater or same-tick totals.
            sim.Bodies[32].Mass=5000;sim.Bodies[32].Position=sim.Bodies[32].Previous=sim.Bodies[17].Position;
            sim.Step(new PlayerCommand[3]);
            Check(sim.LastIngestions.Count==1&&sim.LastIngestions[0] is {Eater:2,Victim:1,EnemyEliminated:true},
                "Final fragment did not produce exactly one enemy kill");
        }
        var team=new MatchSimulation(new MatchConfig(GameMode.Teams,players:3,foodCount:0,teamIds:new[]{1,1,2}));
        var state=team.CaptureCheckpoint();var world=World(true).CaptureCheckpoint();
        state.Bodies=world.Bodies;state.Tick=world.Tick;state.Generation=world.Generation;
        Array.Clear(state.VirusActive);Array.Clear(state.Pellets);Array.Clear(state.ProtectionUntil);
        Array.Fill(state.HumanControlled,true);team.RestoreCheckpoint(state);team.Step(new PlayerCommand[3]);
        Check(team.LastIngestions.Count==1&&team.LastIngestions.All(e=>!e.EnemyEliminated)&&
            team.GetPlayerMatchStatistics(0).BodyIngestions==1&&team.GetEnemyBodyIngestions(0)==0&&team.Bodies.Count(b=>b.Active&&b.Owner==1)==1,
            "Teammate handoff announced or historical body ingestion changed");
        var simultaneous=World(true);simultaneous.Step(new PlayerCommand[3]);
        Check(simultaneous.LastIngestions.Count==2&&simultaneous.LastIngestions.Count(e=>e.EnemyEliminated)==1,
            "Same-tick fragments produced multiple announcements");
        var own=World();own.Bodies[16]=default;own.Bodies[1]=Body(0,100,own.Bodies[0].Position,8);
        own.Bodies[0].MergeAt=own.Bodies[1].MergeAt=0;own.Step(new PlayerCommand[3]);
        Check(own.LastIngestions.Count==0,"Own merge generated an announcement");
    }
    private static void CheckRespawnBoundary()
    {
        var sim=World();var commands=new PlayerCommand[3];sim.Step(commands);
        Check(!sim.Bodies[16].Active&&sim.LastIngestions.Count==1&&sim.LastIngestions[0] is {Tick:101,Eater:0,Victim:1},"No actual removal notice");
        int oldSpawn=sim.SpawnVersions[1];
        while(sim.SpawnVersions[1]==oldSpawn&&sim.Tick<185)sim.Step(commands);
        int born=sim.Tick,until=sim.SpawnProtectionUntilTick(1);
        Check(sim.Bodies[16].Active&&until==born+75&&Math.Abs(sim.SpawnProtectionRemaining(1)-3)<.00001f,"Respawn is not exactly 75 protected ticks");
        var recovered=World();recovered.RestoreCheckpoint(sim.CaptureCheckpoint());
        Check(recovered.SpawnProtectionUntilTick(1)==until&&recovered.LastIngestions.Count==0,"Recovery restarted protection or replayed an ingestion");
        // An invulnerable respawn cannot attack a smaller opponent either;
        // splitting inherits owner protection instead of resetting its deadline.
        sim.Bodies[0].Mass=100;sim.Bodies[16].Mass=1000;
        commands[1]=new PlayerCommand { Split=true,Direction=new V2(1,0) };
        Stack(sim);sim.Bodies[16].LastVelocity=new V2(1,0);sim.Step(commands);commands[1]=default;
        Check(sim.Bodies[0].Active&&sim.Bodies[16].Active&&sim.Bodies[17].Active&&sim.SpawnProtectionUntilTick(1)==until,
            "Protected attack/split changed immunity: tick="+sim.Tick+" born="+born+" until="+until+" actual="+sim.SpawnProtectionUntilTick(1)+
            " bodies="+sim.Bodies[0].Active+","+sim.Bodies[16].Active+","+sim.Bodies[17].Active+" mass="+sim.Bodies[16].Mass+" human="+sim.IsHumanControlled(1));
        sim.Pellets[1]=new Pellet {Active=true,Mass=14,Position=sim.Bodies[16].Position,Previous=sim.Bodies[16].Position,LifeGeneration=15,SpawnTick=-1};
        while(sim.Tick<until-1)
        {
            Stack(sim);sim.Step(commands);
            Check(sim.Bodies[0].Active&&sim.Bodies[16].Active&&sim.Bodies[17].Active&&sim.LastIngestions.Count==0,"Protection ended early or spore created notice");
        }
        Check(Math.Abs(sim.SpawnProtectionRemaining(1)-.04f)<.00001f,"Last protected tick lost");
        recovered.RestoreCheckpoint(sim.CaptureCheckpoint());
        Check(Math.Abs(recovered.SpawnProtectionRemaining(1)-.04f)<.00001f,"Reconnect renewed last protected tick");
        sim.Bodies[0].Mass=5000;Stack(sim);sim.Step(commands);
        Check(sim.Tick==until&&sim.SpawnProtectionRemaining(1)==0&&!sim.Bodies[16].Active&&!sim.Bodies[17].Active&&sim.LastIngestions.Count==2,
            "Protection blocked ingestion after exactly 3 seconds");
        // The replay configuration labels this product rule separately from
        // retained native 2-second historical runners and checkpoint deadlines.
        Check(System.Text.Encoding.UTF8.GetString(SimulationBaseline.Capture(sim,1,1).Encode()).Contains(MatchSimulation.ReplayRulesVersion),"Replay rule not identified");
        foreach(int seconds in new[]{2,3})
        {
            var source=new MatchSimulation(new MatchConfig(GameMode.Free,players:3,foodCount:0,respawnProtectionSeconds:seconds));
            var baseline=SimulationBaseline.Capture(source,1,1);var restored=SimulationBaseline.Decode(baseline.Encode()).Restore();
            Check(restored.Config.RespawnProtectionTicks==seconds*25&&SimulationBaseline.Capture(restored,1,1).Encode().SequenceEqual(baseline.Encode()),
                "Historical/new respawn replay rule did not round trip exactly");
        }
        // Both expressions are mathematically 2 seconds, but can differ by
        // one float ULP. Old recordings retain the original addition order.
        var legacy=new MatchSimulation(new MatchConfig(GameMode.Free,players:3,foodCount:0,duration:720,respawnProtectionSeconds:2));
        for(int tick=1;tick<=512;tick++)
        {
            var cp=legacy.CaptureCheckpoint();cp.Tick=tick-1;cp.Bodies[16]=default;cp.RespawnAt[1]=tick*MatchConfig.Step;
            Array.Clear(cp.VirusActive);for(int i=0;i<3;i++)cp.HumanControlled[i]=true;
            legacy.RestoreCheckpoint(cp);legacy.Step(new PlayerCommand[3]);
            Check(legacy.Bodies[16].Active&&BitConverter.SingleToInt32Bits(legacy.CaptureCheckpoint().ProtectionUntil[1])==
                BitConverter.SingleToInt32Bits(legacy.Elapsed+2),"Historical protection float operation order changed");
        }
    }
    private static void Stack(MatchSimulation sim)
    {
        foreach(int slot in new[]{0,16,17})if(sim.Bodies[slot].Active)
        {sim.Bodies[slot].Position=sim.Bodies[slot].Previous=new V2(100,100);sim.Bodies[slot].Impulse=sim.Bodies[slot].Velocity=sim.Bodies[slot].LastVelocity=default;}
    }
    private static MatchFeedback Initial(uint until=175) => new() { Sequence=1,Initial=true,
        Protections={new SpawnProtection {OwnerSlot=1,SpawnVersion=2,UntilTick=until}} };
    private static MatchFeedback Notice(uint sequence=2) => new() { Sequence=sequence,
        Ingestions={new IngestionNotice {EaterSlot=0,VictimSlot=1,EaterName="草莓",VictimName="塔坦",Bodies=2,EventTick=101}} };
    private static void CheckWireState()
    {
        var state=new MatchFeedbackState();state.Apply(Initial(),100,3);
        Check(state.ProtectionRemaining(1,2,100)==3&&state.PendingNotices==0,"Initial protection/history mismatch");
        Check(state.ProtectionRemaining(1,2,174)>.039f&&state.ProtectionRemaining(1,2,175)==0&&state.ProtectionRemaining(1,3,100)==0,"Deadline or life binding failed");
        state.Apply(Notice(),101,3);Check(state.PendingNotices==1&&state.ProtectionRemaining(1,2,101)==0,"Complete protection image not applied");
        Check(!state.Apply(Notice(),101,3)&&state.PendingNotices==1,"Duplicate replayed notice");
        Check(state.TryDequeue(out var value)&&value.EaterName=="草莓"&&value.VictimName=="塔坦"&&value.Bodies==2,"Immutable names/count missing");
        foreach(var invalid in new[]{
            new MatchFeedback {Sequence=4},new MatchFeedback {Sequence=3,Initial=true},
            new MatchFeedback {Sequence=3,Protections={new SpawnProtection {OwnerSlot=1,SpawnVersion=2,UntilTick=200}}},
            new MatchFeedback {Sequence=3,Ingestions={new IngestionNotice {EaterSlot=1,VictimSlot=1,EaterName="a",VictimName="b",Bodies=1,EventTick=102}}},
            new MatchFeedback {Sequence=3,Ingestions={new IngestionNotice {EaterSlot=0,VictimSlot=1,EaterName="a",VictimName="b",Bodies=17,EventTick=102}}}
        })
        {
            bool rejected=false;try{state.Apply(invalid,102,3);}catch(InvalidDataException){rejected=true;}
            Check(rejected&&state.Sequence==2&&state.PendingNotices==0,"Invalid feedback partially committed");
        }
        for(uint i=3;i<73;i++){var n=Notice(i);n.Ingestions[0].EventTick=100+i;state.Apply(n,100+i,3);}
        Check(state.PendingNotices==64&&state.DroppedNotices==6,"Stalled client notice queue unbounded");
        var reconnect=new MatchFeedbackState();reconnect.Apply(Initial(176),150,3);
        Check(reconnect.PendingNotices==0&&reconnect.ProtectionRemaining(1,2,150)<1.05f,"New session replayed history/renewed protection");
        var bytes=Initial().ToByteArray().Concat(new byte[]{0x78,1}).ToArray();
        bool unknown=false;try{new MatchFeedbackState().Apply(MatchFeedback.Parser.ParseFrom(bytes),100,3);}catch(InvalidDataException){unknown=true;}
        Check(unknown,"Unknown nested stream fields accepted");
    }
    private sealed class TestPeer(bool feedback,bool spectators=false,bool autoCommit=true) : IRoomPeer,IDisposable
    {
        public Guid Id{get;}=Guid.NewGuid();public CancellationTokenSource Lifetime{get;}=new();
        public string? CloseReason{get;private set;}public int MaxPayloadBytes=>IRoomPeer.MaxEnvelopeBytes;
        public bool SupportsLatestState=>false;public bool SupportsCompactDeltas=>false;
        public bool SupportsMatchFeedback=>feedback;public int MaxLatestPayloadBytes=>MaxPayloadBytes;
        public bool SupportsSpectatorCounts=>spectators;
        public RoomActor Actor=null!;public readonly ConcurrentQueue<Envelope> Messages=new();
        private readonly ReplicatedScene scene=new();
        public Exception? Error;
        public bool Send(byte[] bytes)
        {
            var e=Envelope.Parser.ParseFrom(bytes);Messages.Enqueue(e);
            try
            {
                if(e.Baseline is not null||e.Delta is not null)
                {scene.Apply(e);if(autoCommit)Actor.Receive(Id,scene.CreateAcknowledgment(e));}
                if(e.Feedback is not null)scene.Feedback.Apply(e.Feedback,e.ServerTick,scene.Config.Players);
            }
            catch(Exception error){Error=error;throw;}
            return true;
        }
        public bool SendLatest(byte[] bytes)=>Send(bytes);
        public void Commit()=>Actor.Receive(Id,scene.CreateAcknowledgment(Messages.Last(e=>e.Baseline is not null)));
        public int SpectatorCount=>scene.Feedback.SpectatorCount;
        public void Stop(string reason){CloseReason??=reason;Lifetime.Cancel();}
        public void Dispose()=>Lifetime.Dispose();
    }
    private static async Task CheckSpectatorCounts()
    {
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Error));
        var spec=new RoomSpec("spectator-counts","SPECTATOR-COUNTS",1,"free",2,0,50,
            [new MemberSpec("target",0,"被观战者"),new MemberSpec("other",1,"另一位玩家")]);
        using var player=new TestPeer(true,true);using var oldPlayer=new TestPeer(true);
        using var pending=new TestPeer(true,true,false);using var oldWatch=new TestPeer(true);
        using var replacement=new TestPeer(true,true);
        await using var actor=new RoomActor(spec,logs.CreateLogger("counts"));
        async Task Attach(TestPeer peer,string account,int slot,string role)
        {
            peer.Actor=actor;
            Check(await actor.AttachAsync(peer,new AdmissionClaims(spec.RoomId,1,account,slot,role,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60,Guid.NewGuid().ToString("N"),role=="watch"?"target":null),CancellationToken.None),"count fixture attach failed");
        }
        async Task Wait(Func<bool> ready,string reason)
        {
            var until=DateTime.UtcNow.AddSeconds(3);
            while(!ready()&&DateTime.UtcNow<until)await Task.Delay(10);
            Check(ready(),reason);
        }
        await Attach(player,"target",0,"player");await Attach(oldPlayer,"other",1,"player");
        Check(player.Messages.First(e=>e.Feedback is not null).Feedback is {HasSpectatorCount:true,SpectatorCount:0},"Initial zero count missing");
        await Attach(pending,"viewer",-1,"watch");
        await Task.Delay(100);
        Check(player.SpectatorCount==0,"Uncommitted spectator counted");
        pending.Commit();await Wait(()=>player.SpectatorCount==1,"First actual spectator missing");
        await Attach(oldWatch,"legacy-viewer",-1,"watch");
        await Wait(()=>player.SpectatorCount==2,"Legacy watcher not counted");
        await Wait(()=>actor.Spectating?.Players.Single(p=>p.AccountId=="target").SpectatorCount==2,"Recommendation target count missing");
        Check(actor.Spectating!.Players.Length==2&&actor.Spectating.Players.Single(p=>p.AccountId=="other").SpectatorCount==0,
            "Room-total watcher count leaked to another target or watchers appeared as players");
        await Attach(replacement,"viewer",-1,"watch");
        await Wait(()=>pending.CloseReason=="replaced_session"&&replacement.SpectatorCount==2&&player.SpectatorCount==2,"Reconnect double counted or lost observer");
        Check(player.Messages.All(e=>e.Feedback is null||e.Feedback.SpectatorCount<=2),"Reconnect temporarily double counted");
        replacement.Lifetime.Cancel();
        await Wait(()=>player.SpectatorCount==1,"Cancelled observer stayed counted");
        actor.Leave(oldWatch.Id);await Wait(()=>player.SpectatorCount==0,"Last departure did not clear count");
        await Wait(()=>actor.Spectating?.Players.Single(p=>p.AccountId=="target").SpectatorCount==0,"Recommendation retained departed spectators");
        oldPlayer.Lifetime.Cancel();
        await Wait(()=>actor.Spectating?.Players.Length==1,"Disconnected player remained recommended");
        foreach(var legacy in new[]{oldPlayer,oldWatch})
            Check(legacy.Error is null&&legacy.Messages.All(e=>e.Feedback is null||!e.Feedback.HasSpectatorCount),"Unnegotiated count reached legacy feedback client");
        Check(player.Error is null&&replacement.Error is null&&pending.Error is null,"Counts rejected by real scene state");
        var state=new MatchFeedbackState();state.Apply(new MatchFeedback{Sequence=1,Initial=true,SpectatorCount=2},10,2);
        bool rejected=false;try{state.Apply(new MatchFeedback{Sequence=2,SpectatorCount=17},11,2);}catch(InvalidDataException){rejected=true;}
        Check(rejected&&state.Sequence==1&&state.SpectatorCount==2,"Invalid population partially mutated state");
        state.Apply(new MatchFeedback{Sequence=2,SpectatorCount=0},11,2);
        Check(state.SpectatorCount==0,"Explicit zero left stale count");
    }
    private static async Task CheckActorFanout()
    {
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Error));
        var sim=World(true);var cp=sim.CaptureCheckpoint();cp.ProtectionUntil[1]=112*MatchConfig.Step;
        var spec=new RoomSpec("feedback-request","FEEDBACK-ROOM",1,"free",3,0,400,
            [new MemberSpec("eater",0,"草莓"),new MemberSpec("victim",1,"塔坦"),new MemberSpec("far",2,"视野外玩家")],DurationSeconds:720);
        using var eater=new TestPeer(true);using var victim=new TestPeer(true);
        using var watch=new TestPeer(true);using var legacy=new TestPeer(false);
        await using var actor=new RoomActor(spec,logs.CreateLogger("feedback"),checkpoint:cp,admission:new RoomAdmissionCheckpoint());
        eater.Actor=victim.Actor=watch.Actor=legacy.Actor=actor;
        foreach(var item in new[]{(eater,"eater",0,"player"),(victim,"victim",1,"player"),(watch,"watch",-1,"watch"),(legacy,"legacy",-1,"watch")})
        {
            var claims=new AdmissionClaims(spec.RoomId,1,item.Item2,item.Item3,item.Item4,DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60,
                Guid.NewGuid().ToString("N"),item.Item4=="watch"?"far":null);
            Check(await actor.AttachAsync(item.Item1,claims,CancellationToken.None),"Could not attach test peer");
        }
        Check(!watch.Messages.First(m=>m.Baseline is not null).Baseline.Entities.Any(e=>e.Kind==EntityKind.Body&&e.OwnerSlot<2),"Observer was not outside collision AOI");
        DateTime end=DateTime.UtcNow.AddSeconds(3);
        while(!watch.Messages.Any(m=>m.Feedback?.Ingestions.Count>0)&&DateTime.UtcNow<end)await Task.Delay(10);
        foreach(var peer in new[]{eater,victim,watch})
        {
            Check(peer.Error is null,"Client rejected actor feedback: "+peer.Error);
            var initial=peer.Messages.First(m=>m.Feedback is not null).Feedback;
            Check(initial.Initial&&initial.Sequence==1&&initial.Ingestions.Count==0,"Entry replayed announcements");
            var notice=peer.Messages.Single(m=>m.Feedback?.Ingestions.Count>0).Feedback.Ingestions.Single();
            Check(notice is {EaterName:"草莓",VictimName:"塔坦",Bodies:1,EaterSlot:0,VictimSlot:1},"Enemy elimination missing or fragments announced");
        }
        Check(!legacy.Messages.Any(m=>m.Feedback is not null)&&legacy.Error is null,"Unnegotiated legacy peer got new message");
        string directory=Path.GetFullPath("work/match-feedback-20261016/wire-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        int index=0;
        foreach(var e in watch.Messages.Where(m=>m.Baseline is not null||m.Delta is not null||m.Feedback is not null))
            File.WriteAllBytes(Path.Combine(directory,(index++).ToString("D4")+".bin"),e.ToByteArray());
        File.WriteAllText(Path.Combine(directory,"scope.txt"),"Real RoomActor reliable spectator stream; observed account is outside collision AOI. No fake mass inference.\n");
        Console.WriteLine("MATCH_FEEDBACK_WIRE_FIXTURE "+directory);
    }
}
