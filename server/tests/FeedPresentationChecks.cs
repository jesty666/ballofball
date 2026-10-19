using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

internal static class FeedPresentationChecks
{
    private static void Check(bool value, string reason)
    { if (!value) throw new InvalidOperationException(reason); }
    private static void Near(V2 actual, V2 expected, float tolerance, string reason)
    { Check((actual - expected).Length <= tolerance, reason + $" error={(actual-expected).Length:F6}"); }

    public static void Run()
    {
        foreach (int fps in new[] { 30, 60, 90 })
        {
            BirthTrace(fps, "lan", _ => 0, _ => false);
            BirthTrace(fps, "arrival_60_20", tick => tick % 2 == 0 ? .02 : 0, _ => false);
            BirthTrace(fps, "burst", tick => tick % 20 == 16 ? .07 : tick % 20 == 17 ? .03 : 0, _ => false);
            BirthTrace(fps, "two_lost_snapshots", _ => 0, tick => tick % 20 is 15 or 16);
        }
        WallSecondVelocity(); LifecycleAndNoGhost(); WallBoundary(false); WallBoundary(true); HotAllocation();
        Console.WriteLine("FEED_PRESENTATION_CHECKS PASS real_domain_serialized birth_visibility no_future_anchor_freeze feed_virus_wall_velocity held_multifragment short_consumed_feed queued_death_reuse aoi_slotreuse_no_ghost wall_bounce canonical_unchanged hot_zero_alloc");
    }

    private sealed record Pending(double Arrival, ViewSnapshot View);
    private sealed class Tracked
    {
        public int Life;
                public double FirstObserved,LastNewTime;
        public V2 LastNew,LastOld,Anchor;
        public bool NewVisible,OldVisible;
    }
    private static void BirthTrace(int fps, string label, Func<int,double> delay, Func<int,bool> lost)
    {
        var fixture=new Fixture(2000); var presentation=new NetworkPresentation();
        var pending=new List<Pending>(); var tracked=new Tracked[MatchSimulation.InitialDynamicFeedCapacity];
        var observedBirths=new Dictionary<int,double>();
        int tick=1,oldFrozen=0,newFrozen=0,newIntervals=0,seen=0,visible=0,peakBodies=0;
        float maxSpeed=0,maxAuthorityWallSpeed=0; long cappedIntervals=0;
        for(int frame=0;frame<=fps*4;frame++)
        {
            double now=frame/(double)fps;
            while(tick*.04<=now+.000000001)
            {
                fixture.Step(new PlayerCommand {Direction=new V2(1,0),Split=tick==20,Feed=tick>=25&&tick<80});
                var view=fixture.Capture();
                if(!lost(tick)) pending.Add(new(tick*.04+delay(tick),view));
                tick++;
            }
            pending.Sort((a,b)=>a.Arrival.CompareTo(b.Arrival));
            while(pending.Count>0&&pending[0].Arrival<=now+.000000001)
            {
                var delivered=pending[0]; pending.RemoveAt(0);
                if(delivered.View.Tick<=fixture.Scene.ServerTick&&fixture.Scene.Ready) continue;
                fixture.Deliver(delivered.View);
                presentation.Capture(fixture.Scene,delivered.Arrival);
                int deliveredFeedCount=fixture.Scene.Pellets.Length-fixture.Scene.Config.FoodCount;
                if(tracked.Length<deliveredFeedCount) Array.Resize(ref tracked,deliveredFeedCount);
                for(int i=0;i<deliveredFeedCount;i++)
                {
                    var feed=fixture.Scene.Pellets[fixture.Scene.Config.FoodCount+i];
                    if(!feed.Active) { if(tracked[i]!=null) { tracked[i].NewVisible=false; tracked[i].OldVisible=false; } continue; }
                    if(tracked[i]==null||tracked[i].Life!=feed.LifeGeneration)
                    {
                        tracked[i]=new Tracked {Life=feed.LifeGeneration,FirstObserved=fixture.Scene.ServerTick*.04,Anchor=feed.Position};
                        observedBirths[feed.LifeGeneration]=fixture.Scene.ServerTick*.04; seen++;
                    }
                    maxAuthorityWallSpeed=Math.Max(maxAuthorityWallSpeed,feed.Velocity.Length);
                }
                peakBodies=Math.Max(peakBodies,fixture.Scene.Bodies.Count(body=>body.Active));
            }
            if(!fixture.Scene.Ready) continue;
            presentation.Advance(now);
            _=presentation.BodyPosition(0,fixture.Scene.Bodies[0]);
            int feedCount=fixture.Scene.Pellets.Length-fixture.Scene.Config.FoodCount;
            if(tracked.Length<feedCount) Array.Resize(ref tracked,feedCount);
            for(int i=0;i<feedCount;i++)
            {
                var feed=fixture.Scene.Pellets[fixture.Scene.Config.FoodCount+i];
                bool drawn=presentation.TryFeedSample(i,out var sample);
                V2 point=sample.Position;
                if(drawn)
                {
                    Check(observedBirths.TryGetValue(sample.LifeGeneration,out double birth),
                        "Presentation drew a feed life absent from all confirmed states");
                    Check(presentation.RenderServerTimeSeconds>=birth-.00000001,
                        "Feed was drawn at a server-time birth that the playback had not reached");
                }
                if(!feed.Active) continue;
                var item=tracked[i];
                // A reused slot may still display the previous life at the
                // buffered time. Its birth belongs to that historical life,
                // not to the newer authoritative occupant of this slot.
                drawn=drawn&&sample.LifeGeneration==feed.LifeGeneration;
                var older=presentation.RenderServerTimeSeconds<item.FirstObserved?item.Anchor:point;
                if(now-item.FirstObserved<.3&&feed.Velocity.Length>1)
                {
                    if(item.OldVisible&&(older-item.LastOld).LengthSquared<.00000001f) oldFrozen++;
                    if(drawn&&item.NewVisible)
                    {
                        double dt=now-item.LastNewTime;
                        bool cap=presentation.RenderServerTimeSeconds>presentation.LatestServerTimeSeconds+NetworkPresentation.MaxExtrapolationSeconds+.000001;
                        if(cap) cappedIntervals++;
                        else {
                            newIntervals++;
                            if((point-item.LastNew).LengthSquared<.00000001f) newFrozen++;
                            maxSpeed=Math.Max(maxSpeed,(point-item.LastNew).Length/(float)dt);
                        }
                    }
                }
                if(drawn&&!item.NewVisible) visible++;
                item.LastOld=older; item.OldVisible=true; 
                item.LastNew=point; item.NewVisible=drawn; item.LastNewTime=now;
            }
        }
        Check(peakBodies>=2&&seen>=8&&visible>=8,"Trace did not exercise held multi-fragment feed births");
        Check(oldFrozen>0,"Old getter did not reproduce the future-anchor freeze");
        Check(newIntervals>20&&newFrozen==0,"Visible new feeds retained birth-buffer frozen frames");
        Check(maxSpeed<=maxAuthorityWallSpeed*1.101f+.1f,"Feed presentation added a two-times-speed pulse");
        Console.WriteLine($"FEED_BIRTH_TRACE {label} fps={fps} birthsSeen={seen} oldFutureAnchorFrozen={oldFrozen} newVisibleFrozen={newFrozen} visibleIntervals={newIntervals} cappedIntervals={cappedIntervals} newPeakSpeed={maxSpeed:F4} nativeWallSpeedBound={maxAuthorityWallSpeed:F4}");
    }

    private static void WallSecondVelocity()
    {
        var fixture=new Fixture(500); var presentation=new NetworkPresentation();
        // Exercise an established moving player's feed. Main Feed rejects a
        // newly spawned player whose current and saved velocities are zero.
        fixture.Simulation.Bodies[0].LastVelocity=new V2(1,0);
        fixture.ClearViruses=false;
        fixture.Simulation.VirusActive[0]=true; fixture.Simulation.Viruses[0]=new V2(115,120);
        fixture.Simulation.VirusMass[0]=100; fixture.Simulation.VirusVelocity[0]=new V2(20,0);
        for(int tick=1;tick<=20;tick++)
        {
            fixture.Step(new PlayerCommand {Direction=new V2(1,0),Feed=tick==1});
            fixture.Deliver(fixture.Capture()); presentation.Capture(fixture.Scene,tick*.04); presentation.Advance(tick*.04);
            _=presentation.BodyPosition(0,fixture.Scene.Bodies[0]);
        }
        var feed=fixture.Scene.Pellets[0]; var virus=fixture.Scene.Viruses[0]; var virusVelocity=fixture.Scene.VirusVelocity[0];
        Check(feed.Active&&fixture.Scene.VirusActive[0],"Velocity fixture entities disappeared");
        presentation.Advance(.9);
        double extrap=presentation.RenderServerTimeSeconds-presentation.LatestServerTimeSeconds;
        Check(extrap>.019&&extrap<.021,"Velocity fixture did not reach a 20ms extrapolation");
        Check(TryPosition(presentation,0,out var position),"Established feed disappeared during extrapolation");
        Near(position,feed.Position+feed.Velocity*(float)extrap,.0001f,"Feed extrapolation slowed the main full-tick velocity");
        Near(presentation.VirusPosition(0,virus,fixture.Scene.VirusLifeGeneration(0),true),virus+virusVelocity*(float)extrap,.0001f,
            "Virus extrapolation slowed the main full-tick velocity");
        float oldDistance=feed.Velocity.Length*(float)(extrap*.5),newDistance=(position-feed.Position).Length;
        Check(newDistance>oldDistance*1.99f,"Old half-speed extrapolation reference did not reproduce its displacement error");
        Console.WriteLine($"FEED_EXTRAPOLATION oldHalfSpeedDistance={oldDistance:F6} correctedDistance={newDistance:F6} wallSeconds={extrap:F6}");
    }

    private static bool TryPosition(NetworkPresentation presentation,int index,out V2 point)
    {
        bool visible=presentation.TryFeedSample(index,out var sample); point=sample.Position; return visible;
    }
    private static void LifecycleAndNoGhost()
    {
        var fixture=new Fixture(500); var presentation=new NetworkPresentation();
        fixture.Simulation.Bodies[0].LastVelocity=new V2(1,0);
        int tick=1,lifeA=0,lifeB=0,visibleA=0,visibleB=0; uint firstEpoch=0,reentryEpoch=0;
        bool sawHistoricalOldLife=false;
        for(int frame=0;frame<=90;frame++) {
            double now=frame/60d;
            while(tick*.04<=now+.00000001) {
                if(tick==6) fixture.Simulation.Pellets[0].Position=new V2(220,220);
                if(tick==7) { fixture.Simulation.Pellets[0].Position=new V2(110,100); fixture.Simulation.Pellets[0].Velocity=new V2(10,0); }
                if(tick==12) fixture.Simulation.Pellets[0].Active=false;
                fixture.Step(new PlayerCommand {Direction=new V2(1,0),Feed=tick==1||tick==13});
                if(tick==13) {fixture.Simulation.Pellets[0].Color=3;fixture.Simulation.FeedProducerSlots[0]=-1;}
                fixture.Deliver(fixture.Capture()); presentation.Capture(fixture.Scene,tick*.04);
                if(tick==1) lifeA=fixture.Scene.Pellets[0].LifeGeneration;
                if(tick==13) lifeB=fixture.Scene.Pellets[0].LifeGeneration;
                tick++;
            }
            if(!fixture.Scene.Ready) continue;
            presentation.Advance(now); _=presentation.BodyPosition(0,fixture.Scene.Bodies[0]);
            bool drawn=presentation.TryFeedSample(0,out var sample); double t=presentation.RenderServerTimeSeconds;
            bool gap=t<.04-.00001||t>.24001&&t<.27999||t>.48001&&t<.51999;
            if(gap) Check(!drawn,"Feed was visible before birth or during its confirmed hidden/dead interval");
            if(!drawn) continue;
            Check(sample.LifeGeneration==lifeA||sample.LifeGeneration==lifeB,"Feed sample returned an unrelated life");
            if(sample.LifeGeneration==lifeA) {
                visibleA++; Check(sample.Color==0&&sample.Mass==14&&sample.ProducerSlot==0,"A future slot replacement overwrote historical mass/color/producer");
                Check(t<.48001,"Old feed life survived beyond its death timestamp");
                if(t<.24) { if(firstEpoch==0) firstEpoch=sample.Epoch; Check(sample.Epoch==firstEpoch,"Continuous feed changed epoch"); }
                if(t>.28) { reentryEpoch=sample.Epoch; Check(reentryEpoch!=firstEpoch&&sample.Position.X>109,"AOI re-entry inherited hidden history"); }
                if(fixture.Scene.Pellets[0].LifeGeneration!=sample.LifeGeneration) sawHistoricalOldLife=true;
            } else {
                visibleB++; Check(sample.Color==3&&sample.Mass==14&&sample.ProducerSlot==-1&&t>=.51999,"Reused feed appeared with old metadata or before birth");
                Check(sample.Epoch!=firstEpoch&&sample.Epoch!=reentryEpoch,"Reused slot retained its old presentation epoch");
            }
        }
        Check(lifeA>0&&lifeB!=lifeA&&visibleA>5&&visibleB>5,"Lifecycle fixture missed one of its visible lives");
        // At t=.52 the renderer is still around t=.44: latest authority is B,
        // while the historically active A must retain its own appearance.
        Check(sawHistoricalOldLife,"No old-life sample survived a future canonical slot replacement");
        Console.WriteLine($"FEED_LIFECYCLE visibleOldLifeFrames={visibleA} visibleNewLifeFrames={visibleB} firstEpoch={firstEpoch} reentryEpoch={reentryEpoch} preservedHistoricalColorMass={sawHistoricalOldLife}");
        ShortLifeAndQueuedTransitions();
    }
    private static void ShortLifeAndQueuedTransitions()
    {
        var fixture=new Fixture(500); var presentation=new NetworkPresentation();
        var views=new Dictionary<int,ViewSnapshot>();
        for(int tick=1;tick<=8;tick++) {
            if(tick==4) fixture.Simulation.Bodies[0].Position=fixture.Simulation.Pellets[0].Position;
            fixture.Step(new PlayerCommand {Direction=new V2(1,0),Feed=tick==3||tick==6});
            if(tick==6){fixture.Simulation.Pellets[0].Color=4;fixture.Simulation.FeedProducerSlots[0]=-1;}
            views[tick]=fixture.Capture();
        }
        Check(views[3].OrderedEntities.Any(e=>e.Kind==EntityKind.Feed)&&!views[4].OrderedEntities.Any(e=>e.Kind==EntityKind.Feed),
            "Native fixture did not consume its feed exactly one tick after birth");
        for(int tick=1;tick<=3;tick++) {
            fixture.Deliver(views[tick]); presentation.Capture(fixture.Scene,tick*.04); presentation.Advance(tick*.04);
            _=presentation.BodyPosition(0,fixture.Scene.Bodies[0]);
        }
        // Death and replacement are both queued before the next render; a
        // currently presented old life must not inherit the future slot data.
        presentation.Advance(.22);
        fixture.Deliver(views[4]); presentation.Capture(fixture.Scene,.16);
        fixture.Deliver(views[5]); presentation.Capture(fixture.Scene,.20);
        fixture.Deliver(views[6]); presentation.Capture(fixture.Scene,.24);
        Check(presentation.TryFeedSample(0,out var old)&&old.Color==0&&old.ProducerSlot==0&&old.LifeGeneration!=fixture.Scene.Pellets[0].LifeGeneration,
            "Queued death/new-life commits discarded the one-tick historical life");
        int shortLifeFrames=0;
        for(int frame=0;frame<=10;frame++) {
            presentation.Advance(.22+frame/60d); double t=presentation.RenderServerTimeSeconds;
            bool visible=presentation.TryFeedSample(0,out var sample);
            if(t>=.12&&t<.16) { Check(visible&&sample.Color==0,"One-tick feed was never rendered"); shortLifeFrames++; }
            if(t>.16001&&t<.23999) Check(!visible,"Dead old feed ghosted through its inactive interval");
            if(t>=.24&&visible) Check(sample.Color==4&&sample.LifeGeneration!=old.LifeGeneration,"Replacement feed borrowed old identity");
        }
        Check(shortLifeFrames>0,"Short-lived feed had no visible render frame");
        Console.WriteLine($"FEED_SHORT_LIFE authorityBirthTick=3 authorityConsumedTick=4 historicalVisibleFrames={shortLifeFrames} queuedReplacementTick=6 oldColor=0 newColor=4 noPostDeathGhost=true");
    }

    private static void WallBoundary(bool stops)
    {
        var fixture=new Fixture(500,stops); var presentation=new NetworkPresentation();
        fixture.Simulation.Bodies[0].Position=fixture.Simulation.Bodies[0].Previous=new V2(230,110);
        fixture.Simulation.Pellets[0]=new Pellet {Active=true,Position=new V2(249,110),Previous=new V2(249,110),
            Velocity=new V2(50,0),Mass=14,LifeGeneration=500};
        bool bounced=false;
        for(int tick=1;tick<=8;tick++)
        {
            fixture.Step(new PlayerCommand()); fixture.Deliver(fixture.Capture());
            presentation.Capture(fixture.Scene,tick*.04); presentation.Advance(tick*.04);
            _=presentation.BodyPosition(0,fixture.Scene.Bodies[0]);
            if(fixture.Scene.Pellets[0].Velocity.X<0) bounced=true;
        }
        Check(stops?!bounced:bounced,"Wall fixture did not retain its selected rule");
        var latest=fixture.Scene.Pellets[0]; presentation.Advance(.42);
        Check(TryPosition(presentation,0,out var point),"Wall-bounced feed became invisible");
        Check(point.X<=latest.Position.X+.0001f&&point.X>=0&&point.X<=250,"Extrapolated feed moved into the wall after authority contact");
        if(stops)Check(latest.Velocity.X==0&&Math.Abs(point.X-latest.Position.X)<.0001f,"Stopped feed bounced/froze away from the authoritative wall");
    }

    private static void HotAllocation()
    {
        var fixture=new Fixture(2000); var presentation=new NetworkPresentation(); long allocated=0;
        for(int tick=1;tick<=100;tick++)
        {
            fixture.Step(new PlayerCommand {Direction=new V2(1,0),Feed=tick<65}); fixture.Deliver(fixture.Capture());
            var feed=fixture.Scene.Pellets[0];
            long before=GC.GetAllocatedBytesForCurrentThread();
            presentation.Capture(fixture.Scene,tick*.04); presentation.Advance(tick*.04);
            _=TryPosition(presentation,0,out _);
            if(tick>32) allocated+=GC.GetAllocatedBytesForCurrentThread()-before;
            Near(fixture.Scene.Pellets[0].Position,feed.Position,0,"Presentation modified canonical feed position");
            Near(fixture.Scene.Pellets[0].Velocity,feed.Velocity,0,"Presentation modified canonical feed velocity");
        }
        Check(allocated==0,$"Warm feed presentation allocated {allocated} bytes");
    }

    private sealed class Fixture
    {
        public readonly MatchSimulation Simulation;
        public readonly ReplicatedScene Scene=new() {AllowLatestState=true};
        public bool ClearViruses=true;
        private readonly RoomSpec spec;
        private ViewSnapshot? previous;
        public Fixture(float mass,bool feedStopsAtBoundary=true)
        {
            Simulation=new(new MatchConfig(GameMode.Free,players:1,foodCount:0,playerStartMass:mass,uniformStartMass:true,feedStopsAtBoundary:feedStopsAtBoundary));
            Simulation.Bodies[0].Position=Simulation.Bodies[0].Previous=new V2(100,100);
            Array.Clear(Simulation.VirusActive);
            spec=new("FEED-PRESENTATION","FEED-PRESENTATION",1,"free",1,0,mass,[new("feed",0,"feed")]);
        }
        public void Step(PlayerCommand command)
        { if(ClearViruses) Array.Clear(Simulation.VirusActive); Simulation.Step(command); }
        public ViewSnapshot Capture()=>SceneReplication.Capture(Simulation,spec,0,previous?.View);
        public void Deliver(ViewSnapshot view)
        {
            var message=new Envelope {ProtocolVersion=1,RoomId=spec.RoomId,RoomGeneration=1,SessionGeneration=1,
                SubscriptionGeneration=1,BaselineId=1,ServerTick=view.Tick};
            if(previous==null) message.Baseline=SceneReplication.Baseline(view,Simulation,0,view.Tick);
            else message.Delta=SceneReplication.Delta(previous,view,Simulation,previous.Tick,view.Tick);
            var parsed=Envelope.Parser.ParseFrom(message.ToByteArray());
            var ack=Scene.Apply(parsed);
            Check(ack.Committed.StateSha256.Equals(view.Hash),"Serialized feed projection changed the canonical hash");
            previous=view;
        }
    }
}
