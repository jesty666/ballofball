using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

internal static class SplitPresentationChecks
{
    private static void Check(bool value,string reason) { if(!value) throw new InvalidOperationException(reason); }
    private static void Near(V2 actual,V2 expected,float tolerance,string reason)
    { Check((actual-expected).Length<=tolerance,reason+$" error={(actual-expected).Length:F6}"); }

    public static void Run()
    {
        SplitPresentationReproChecks.Run();
        foreach(int fps in new[]{30,60,90}) ParentMassAndClocks(fps);
        ShortLifeAndReplacement(); RecoveryEpochs(); BaselineObserverAndHotStorage();
        Console.WriteLine("SPLIT_PRESENTATION_CHECKS PASS real_domain_serialized no_child_birth_freeze parent_mass_same_clock owned_40ms short_consumed_child slot_reuse historical_spawn baseline_observer_reset recovery_epoch ring_cache hot_zero_alloc");
    }
    private static void ParentMassAndClocks(int fps)
    {
        var fixture=new Fixture(); var presentation=new NetworkPresentation(); int tick=1,ownedEarly=0,worldEarly=0;
        bool sawWorldBehindOwned=false,sawSplit=false;
        for(int frame=0;frame<=fps*3;frame++) {
            double now=frame/(double)fps;
            while(tick*.04<=now+.00000001) {
                fixture.Step(new PlayerCommand{Direction=new V2(1,0),Split=tick==50});
                fixture.Deliver(); presentation.Capture(fixture.Scene,tick*.04); tick++;
            }
            if(!fixture.Scene.Ready) continue;
            presentation.Advance(now);
            bool ownedChild=presentation.TryBodySample(1,true,out var owned);
            bool worldChild=presentation.TryBodySample(1,false,out var world);
            bool ownedParent=presentation.TryBodySample(0,true,out var parent);
            if(ownedChild) {
                Check(presentation.OwnedRenderServerTimeSeconds>=owned.BornAt,"Owned child was visible before verified epoch birth");
                Check(owned.Owner==0&&owned.SpawnVersion==fixture.Scene.SpawnVersions[0],"Owned sample lost owner/spawn metadata");
                Check(parent.Mass<500,"Child appeared while the parent's rendered mass still represented its unsplit life"); sawSplit=true;
            }
            if(presentation.OwnedRenderServerTimeSeconds<2&&ownedParent&&fixture.Scene.ServerTick>=50) {
                Check(parent.Mass>600,"Latest split mass was displayed before the owned playhead reached the action"); ownedEarly++;
            }
            if(worldChild) Check(presentation.RenderServerTimeSeconds>=world.BornAt,"World child appeared before birth");
            if(ownedChild&&!worldChild&&presentation.RenderServerTimeSeconds<2) { sawWorldBehindOwned=true; worldEarly++; }
        }
        Check(sawSplit&&sawWorldBehindOwned&&ownedEarly>0,"Clock/mass fixture missed the split transition");
        Console.WriteLine($"SPLIT_TIME_DOMAINS fps={fps} latestMassHeldUntilBirthFrames={ownedEarly} ownedVisibleWorldNotYetFrames={worldEarly} ownedLeadMs=40");
    }
    private static void ShortLifeAndReplacement()
    {
        var fixture=new Fixture(2);
        for(int i=0;i<52;i++) fixture.Step(new PlayerCommand());
        fixture.Simulation.Bodies[0].Position=fixture.Simulation.Bodies[0].Previous=new V2(100,100);
        fixture.Simulation.Bodies[16].Position=fixture.Simulation.Bodies[16].Previous=new V2(210,210);
        fixture.Simulation.Bodies[16].Mass=20000;
        var presentation=new NetworkPresentation(); int tick=fixture.Simulation.Tick+1,start=tick;
        double birth=(start+2)*.04,death=(start+3)*.04,replacement=(start+5)*.04;
        int childLife=0,newLife=0,visibleShort=0,visibleNew=0; bool preservedOldWhileCanonicalNew=false;
        for(int frame=0;frame<=80;frame++) {
            double now=(start-1)*.04+frame/60d;
            while(tick*.04<=now+.00000001) {
                if(tick==start+3) {
                    fixture.Simulation.Bodies[16].Position=fixture.Simulation.Bodies[16].Previous=fixture.Simulation.Bodies[1].Position;
                    fixture.Simulation.Bodies[16].Velocity=new V2();
                }
                if(tick==start+4) fixture.Simulation.Bodies[16].Position=fixture.Simulation.Bodies[16].Previous=new V2(210,210);
                if(tick==start+5) {
                    fixture.Simulation.Bodies[1]=new Body {Active=true,Owner=0,Generation=10000,Mass=55,Position=new V2(100,100),Previous=new V2(100,100)};
                    fixture.Simulation.SpawnVersions[0]++;
                }
                fixture.Step(new PlayerCommand{Direction=new V2(1,0),Split=tick==start+2}); fixture.Deliver();
                presentation.Capture(fixture.Scene,tick*.04);
                if(tick==start+2) { childLife=fixture.Simulation.Bodies[1].Generation; Check(fixture.Simulation.Bodies[1].Active,"Real split child was not born"); }
                if(tick==start+3) Check(!fixture.Simulation.Bodies[1].Active,"Native enemy ingestion did not consume the one-tick child");
                if(tick==start+5) newLife=fixture.Simulation.Bodies[1].Generation;
                tick++;
            }
            if(!fixture.Scene.Ready) continue;
            presentation.Advance(now);
            bool drawn=presentation.TryBodySample(1,true,out var sample); double t=presentation.OwnedRenderServerTimeSeconds;
            if(t<birth-.000001||t>death+.000001&&t<replacement-.000001) Check(!drawn,"Child appeared before birth or across a dead interval");
            if(!drawn) continue;
            Check(t>=sample.BornAt,"Sample exposed future body epoch");
            if(sample.LifeGeneration==childLife) {
                visibleShort++; Check(t<death+.000001&&sample.Mass<500&&sample.SpawnVersion==1,"Short child's historical metadata was overwritten");
                if(fixture.Scene.Bodies[1].Generation!=sample.LifeGeneration) preservedOldWhileCanonicalNew=true;
            } else {
                Check(sample.LifeGeneration==newLife&&sample.Mass<60&&sample.SpawnVersion==2&&t>=replacement-.000001,
                    "Reused slot inherited old body mass/life/spawn"); visibleNew++;
            }
        }
        Check(visibleShort>=1&&visibleNew>3,"A confirmed one-tick child disappeared before its playback interval");
        // Death and replacement here are two ticks apart; the short child is
        // preserved after canonical removal. A separate recovery test verifies
        // old-live/new-canonical replacement without a dead gap.
        Console.WriteLine($"SPLIT_SHORT_LIFE birthServerTime={birth:F3} deathServerTime={death:F3} visibleShortFrames={visibleShort} reusedLifeFrames={visibleNew} preservedOldWhileCanonicalNew={preservedOldWhileCanonicalNew}");
    }
    private static void RecoveryEpochs()
    {
        var fixture=new Fixture(); var presentation=new NetworkPresentation();
        for(int tick=1;tick<=20;tick++) {
            fixture.Step(new PlayerCommand{Direction=new V2(1,0)}); fixture.Deliver();
            presentation.Capture(fixture.Scene,tick*.04); presentation.Advance(tick*.04); _=presentation.TryBodySample(0,true,out _);
        }
        presentation.Advance(.89);
        Check(presentation.TryBodySample(0,true,out var before),"Recovery fixture had no body");
        fixture.Step(new PlayerCommand{Direction=new V2(0,1)}); fixture.Deliver(); presentation.Capture(fixture.Scene,.89);
        Check(presentation.TryBodySample(0,true,out var after),"Late same-life turn hid the body");
        Near(after.Position,before.Position,.0001f,"Late same-life recovery snapped the owned display");
        int oldLife=after.LifeGeneration; uint oldEpoch=after.Epoch;
        fixture.Simulation.Bodies[0].Generation+=10000; fixture.Simulation.Bodies[0].Mass=123;
        fixture.Simulation.Bodies[0].Position=fixture.Simulation.Bodies[0].Previous=new V2(130,130);
        fixture.Step(new PlayerCommand()); fixture.Deliver(); presentation.Capture(fixture.Scene,.90);
        presentation.Advance(.93);
        Check(presentation.TryBodySample(0,false,out var historical)&&historical.LifeGeneration==oldLife&&historical.Epoch==oldEpoch,
            "Future authority replacement discarded an older active playback life");
        Check(presentation.TryBodySample(0,true,out var owned)&&owned.LifeGeneration==fixture.Scene.Bodies[0].Generation&&owned.Mass==123,
            "Owned clock failed to reach the new life's historical interval");
        Check((owned.Position-before.Position).Length>20&&owned.Epoch!=oldEpoch,"Replacement body inherited old-life correction");
    }
    private static void BaselineObserverAndHotStorage()
    {
        var fixture=new Fixture(2); var presentation=new NetworkPresentation(); long allocated=0;
        for(int tick=1;tick<=100;tick++) {
            fixture.Step(new PlayerCommand{Direction=new V2(1,0)}); fixture.Deliver();
            var authority=fixture.Scene.Bodies[0];
            long before=GC.GetAllocatedBytesForCurrentThread();
            presentation.Capture(fixture.Scene,tick*.04); presentation.Advance(tick*.04);
            _=presentation.TryBodySample(0,true,out _); _=presentation.TryBodySample(16,false,out _);
            if(tick>32) allocated+=GC.GetAllocatedBytesForCurrentThread()-before;
            Near(fixture.Scene.Bodies[0].Position,authority.Position,0,"Body presentation changed canonical position");
            Check(fixture.Scene.Bodies[0].Mass==authority.Mass,"Body presentation changed canonical mass");
        }
        Check(allocated==0&&presentation.BufferedSnapshotCount==16,$"Warmed body history allocated {allocated} bytes or grew unbounded");
        fixture.Deliver(rebaseline:true,observed:1,controlled:-1); presentation.Capture(fixture.Scene,4.01);
        Check(!presentation.TryBodySample(0,true,out _)&&!presentation.TryBodySample(16,true,out _),"New baseline reused old body history");
        presentation.Advance(4.11);
        Check(presentation.TryBodySample(16,true,out var watched)&&watched.Owner==1,"Observer baseline did not rebuild the body sample");
        Check(presentation.RenderServerTimeSeconds>=watched.BornAt,"Spectator acquired the owned 40ms clock");
        presentation.Reset(); Check(!presentation.TryBodySample(16,true,out _),"Reset retained old body samples");
    }
    private sealed class Fixture
    {
        public readonly MatchSimulation Simulation;
        public readonly ReplicatedScene Scene=new();
        private readonly RoomSpec spec;
        private ViewSnapshot? previous;
        private uint state,baseline=1,subscription=1;
        public Fixture(int players=1)
        {
            Simulation=new(new MatchConfig(GameMode.Free,players:players,foodCount:0,playerStartMass:800,uniformStartMass:true));
            for(int owner=0;owner<players;owner++) Simulation.SetHumanControlled(owner,true);
            Simulation.Bodies[0].Position=Simulation.Bodies[0].Previous=new V2(100,100);
            spec=new("SPLIT-HISTORY","SPLIT-HISTORY",1,"free",players,0,800,
                Enumerable.Range(0,players).Select(index=>new MemberSpec("split"+index,index,"split"+index)).ToArray());
        }
        public void Step(PlayerCommand command)
        {
            Array.Clear(Simulation.VirusActive);
            var commands=new PlayerCommand[Simulation.Config.Players]; commands[0]=command; Simulation.Step(commands);
        }
        public void Deliver(bool rebaseline=false,int observed=0,int controlled=0)
        {
            if(rebaseline) { baseline++; subscription++; }
            var view=SceneReplication.Capture(Simulation,spec,observed,previous?.View);
            uint next=++state;
            var message=new Envelope {ProtocolVersion=1,RoomId=spec.RoomId,RoomGeneration=1,SessionGeneration=1,
                SubscriptionGeneration=subscription,BaselineId=baseline,ServerTick=view.Tick};
            if(previous==null||rebaseline) message.Baseline=SceneReplication.Baseline(view,Simulation,controlled,next);
            else message.Delta=SceneReplication.Delta(previous,view,Simulation,next-1,next);
            var ack=Scene.Apply(Envelope.Parser.ParseFrom(message.ToByteArray()));
            Check(ack.Committed.StateSha256.Equals(view.Hash),"Serialized body history changed canonical hash"); previous=view;
        }
    }
}
