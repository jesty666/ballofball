using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;

internal static class OfficialLatestPresentationChecks
{
    private const int RemoteSlot=16;
    private static void Check(bool value,string reason)
    { if(!value)throw new InvalidOperationException("Official latest presentation: "+reason); }
    private static void Near(float actual,float expected,string reason)
    { Check(Math.Abs(actual-expected)<.00004f,reason+$" actual={actual:R} expected={expected:R}"); }

    public static void Run()
    {
        GoldenMotion(); GoldenThresholds(); LatestLifecycle(); FeedBridge(); SharedDynamicMotion();
        OwnedFallbackIsUnchanged(); CosmeticLocations(); CapacityAndAllocation(); VirusCapacityGrowth();
        Console.WriteLine("OFFICIAL_LATEST_PRESENTATION_CHECKS PASS native_motion_golden strict_thresholds latest_mass_removal births_epochs same_life_feed_bridge virus_cohort owned_fallback_unchanged cosmetic_locations hot_zero_alloc virus_growth_latest_buffered");
    }

    private static void GoldenMotion()
    {
        var f=new Fixture();var presentation=new NetworkPresentation(true);
        f.Apply(1,Body(1,100,velocity:4));presentation.Capture(f.Scene,0);
        Check(presentation.TryBodySample(RemoteSlot,false,out var born),"Confirmed birth hidden behind the historical playhead");
        Near(born.Position.X,100,"Birth anchor");
        // ControlBase.NetMoveing IL: Net+=v*dt; Cur+=(Net-Cur)*Clamp01(dt*10).
        // Starting at 100, v=4, dt=.01 gives these independently derived values.
        float[] expected={100.004f,100.0116f,100.02244f};
        for(int i=0;i<expected.Length;i++)
        {
            presentation.Advance((i+1)*.01);
            Check(presentation.TryBodySample(RemoteSlot,false,out var sample),"Continuous body missing");
            Near(sample.Position.X,expected[i],"Native low-error motion checkpoint "+i);
            Near(presentation.BodyPosition(RemoteSlot,f.Scene.Bodies[RemoteSlot]).X,expected[i],"Body APIs disagree");
            Check(sample.Epoch==born.Epoch&&sample.BornAt==born.BornAt&&sample.VisualIdentity==0,"Continuous remote identity changed");
        }
        // The official latest-state path keeps NetPosition moving while the
        // state stream is quiet. Cross a 260ms state gap with normal render
        // frames to ensure we do not
        // freeze at the project's former 60ms local cap.
        for(int frame=4;frame<=30;frame++)presentation.Advance(frame*.01);
        Check(presentation.TryBodySample(RemoteSlot,false,out var afterGap),"Body missing after a long state gap");
        Check(afterGap.Position.X>100.8f&&afterGap.Position.X<101.2f,
            "Latest-mode motion stopped or snapped during a state gap");
        Check(presentation.ExtrapolationSeconds>.20,
            "Latest-mode diagnostics still reported the historical 60ms cap");
        f.Apply(2,Body(1,101.2f,velocity:4));presentation.Capture(f.Scene,.3);
        Check(presentation.TryBodySample(RemoteSlot,false,out var recovered),"Recovered body missing");
        Near(recovered.Position.X,afterGap.Position.X,"Packet arrival snapped CurPos instead of preserving the display point");
        Check(presentation.RecoveryCorrections==0,"Latest motion acquired an additional legacy recovery correction");
        presentation.Advance(.31);
        Check(presentation.TryBodySample(RemoteSlot,false,out recovered),"Recovered next frame missing");
        Check(recovered.Position.X>afterGap.Position.X&&recovered.Position.X-afterGap.Position.X<.1f,
            "Recovery did not use a smooth single-frame native recurrence");
    }

    private static void GoldenThresholds()
    {
        // Initial 250 velocity only permits this valid same-life relocation
        // through the existing speed-aware teleport guard. The second pose stops.
        float[] distances={5f/1024,6f/1024,4095f/1024,4,8191f/1024,8,12287f/1024,12};
        float[] expected={100.0048828125f,100.0005859375f,100.39990234375f,100.8f,101.5998046875f,102.4f,103.59970703125f,106};
        for(int i=0;i<distances.Length;i++)
        {
            var f=new Fixture();var presentation=new NetworkPresentation(true);
            f.Apply(1,Body(1,100,velocity:250));presentation.Capture(f.Scene,0);
            Check(presentation.TryBodySample(RemoteSlot,false,out var first),"Threshold birth missing");
            f.Apply(2,Body(1,100+distances[i]));presentation.Capture(f.Scene,0);
            presentation.Advance(.01);
            Check(presentation.TryBodySample(RemoteSlot,false,out var sample),"Threshold sample missing");
            Near(sample.Position.X,expected[i],"Strict native squared-distance threshold "+i);
            Check(sample.Epoch==first.Epoch&&presentation.TeleportResets==0,"Threshold fixture was reset as a new life");
        }
    }

    private static void LatestLifecycle()
    {
        var f=new Fixture();var presentation=new NetworkPresentation(true);
        f.Apply(1,Body(1,100,mass:100));presentation.Capture(f.Scene,0);
        Check(presentation.TryBodySample(RemoteSlot,false,out var first),"First life missing");
        f.Apply(2,Body(1,100,mass:200));presentation.Capture(f.Scene,.04);
        Check(presentation.TryBodySample(RemoteSlot,false,out var grown)&&grown.Mass==200,"Latest mass waited for historical playback");
        Check(grown.Epoch==first.Epoch&&grown.BornAt==first.BornAt,"Growth restarted the life");
        f.Apply(3);presentation.Capture(f.Scene,.04);
        Check(!presentation.TryBodySample(RemoteSlot,false,out _),"Consumed body survived its confirmed removal");
        f.Apply(4,Body(1,150,mass:50));presentation.Capture(f.Scene,.04);
        Check(presentation.TryBodySample(RemoteSlot,false,out var reentry)&&reentry.Epoch!=first.Epoch,"Same-generation AOI reentry reused the removed epoch");
        Near(reentry.Position.X,150,"AOI reentry inherited old CurPos");
        Check(reentry.BornAt==.16,"Reentry birth time disagrees with CapturePose");
        f.Apply(5,Body(1,160,life:2));presentation.Capture(f.Scene,.04);
        Check(presentation.TryBodySample(RemoteSlot,false,out var replacement)&&replacement.LifeGeneration==2&&replacement.Epoch!=reentry.Epoch,"Reused body slot retained previous life");
        Near(replacement.Position.X,160,"Replacement body anchor");
        f.SpawnVersion=2;f.Apply(6,Body(1,170,life:2));presentation.Capture(f.Scene,.04);
        Check(presentation.TryBodySample(RemoteSlot,false,out var respawn)&&respawn.SpawnVersion==2&&respawn.Epoch!=replacement.Epoch,"Respawn did not reset presentation");
        Near(respawn.Position.X,170,"Respawn inherited animation state");
        f.Rebaseline(7,Body(1,180,life:2));presentation.Capture(f.Scene,.04);
        Check(presentation.TryBodySample(RemoteSlot,false,out var baseline)&&baseline.Epoch!=respawn.Epoch,"Rebaseline reused a previous epoch");
        Near(baseline.Position.X,180,"Rebaseline inherited an old trajectory");
        Body[] canonical=(Body[])f.Scene.Bodies.Clone();
        byte[] acknowledgment=f.Scene.CreateAcknowledgment(f.Envelope).ToByteArray();
        uint state=f.Scene.StateId,tick=f.Scene.ServerTick;
        presentation.Advance(.1);presentation.TryBodySample(RemoteSlot,false,out _);
        Check(f.Scene.StateId==state&&f.Scene.ServerTick==tick&&f.Scene.Bodies.SequenceEqual(canonical)&&
            f.Scene.CreateAcknowledgment(f.Envelope).ToByteArray().SequenceEqual(acknowledgment),"Presentation mutated canonical state");
    }

    private static void FeedBridge()
    {
        var f=new Fixture();var presentation=new NetworkPresentation(true);
        f.Apply(1,Dynamic(EntityKind.Feed,120,life:1,producer:2,color:4));presentation.Capture(f.Scene,0);
        Check(presentation.TryFeedSample(0,out var born)&&born.ProducerSlot==1&&born.Color==4,"Latest feed birth or appearance missing");
        Check(presentation.BridgeFeedFromRendered(0,1,new V2(120.5f,100)),"Same-life feed bridge rejected");
        Check(presentation.TryFeedSample(0,out var bridged),"Bridged feed missing");
        Near(bridged.Position.X,120.5f,"Feed bridge did not retain the rendered point");
        presentation.Advance(.01);
        Check(presentation.TryFeedSample(0,out bridged)&&bridged.Epoch==born.Epoch,"Feed bridge changed epoch");
        Near(bridged.Position.X,120.45f,"Feed bridge added a second correction smoother");
        foreach(var invalid in new[]{new V2(float.NaN,100),new V2(float.PositiveInfinity,100),new V2(130,100)})
            Check(!presentation.BridgeFeedFromRendered(0,1,invalid),"Invalid feed bridge accepted");
        f.Apply(2);presentation.Capture(f.Scene,.01);
        Check(!presentation.TryFeedSample(0,out _)&&!presentation.BridgeFeedFromRendered(0,1,new V2(120,100)),"Dead feed survived or accepted a bridge");
        f.Apply(3,Dynamic(EntityKind.Feed,150,life:2,producer:0,color:3));presentation.Capture(f.Scene,.01);
        Check(presentation.TryFeedSample(0,out var replacement)&&replacement.LifeGeneration==2&&replacement.Epoch!=born.Epoch&&replacement.ProducerSlot==-1&&replacement.Color==3,"Feed replacement reused identity or appearance");
        Near(replacement.Position.X,150,"Feed replacement inherited the previous bridge");
        Check(!presentation.BridgeFeedFromRendered(0,1,replacement.Position),"Previous feed life could bridge into replacement");
        Check(presentation.BridgeFeedFromRendered(0,2,replacement.Position+new V2(4,0)),"Exact feed bridge distance bound rejected");
    }

    private static void SharedDynamicMotion()
    {
        var f=new Fixture();var presentation=new NetworkPresentation(true);
        f.Apply(1,Body(1,100,velocity:4),Dynamic(EntityKind.Feed,100,velocity:4),Dynamic(EntityKind.Virus,100,velocity:4));
        presentation.Capture(f.Scene,0);
        presentation.Advance(.01);
        Check(presentation.TryBodySample(RemoteSlot,false,out var body),"Dynamic body cohort missing");
        Check(presentation.TryFeedSample(0,out var feed),"Dynamic feed cohort missing");
        Near(body.Position.X,100.004f,"Body cohort golden");
        Near(feed.Position.X,body.Position.X,"Feed uses a different presentation clock");
        Near(presentation.VirusPosition(0,f.Scene.Viruses[0],f.Scene.VirusLifeGeneration(0),true).X,body.Position.X,"Virus uses a different presentation clock");
    }

    private static void OwnedFallbackIsUnchanged()
    {
        var f=new Fixture();var legacy=new NetworkPresentation();var latest=new NetworkPresentation(true);
        f.Apply(1,Body(0,100,velocity:4),Body(1,120,velocity:4));legacy.Capture(f.Scene,0);latest.Capture(f.Scene,0);
        legacy.Advance(.05);latest.Advance(.05);
        Check(legacy.TryBodySample(0,true,out var before),"Legacy owned fallback missing");
        Check(latest.TryBodySample(0,true,out var same),"Latest-mode owned fallback missing");
        Near(same.Position.X,before.Position.X,"Latest mode changed owned fallback time");
        Near(latest.OwnedBodyPosition(0,f.Scene.Bodies[0]).X,legacy.OwnedBodyPosition(0,f.Scene.Bodies[0]).X,"OwnedBodyPosition changed");
        Near(latest.BodyPosition(0,f.Scene.Bodies[0]).X,legacy.BodyPosition(0,f.Scene.Bodies[0]).X,"Owned BodyPosition changed");
        var rendered=before.Position+new V2(.5f,0);
        Check(legacy.BridgeOwnedFromRendered(0,before.LifeGeneration,rendered)&&latest.BridgeOwnedFromRendered(0,before.LifeGeneration,rendered),"Owned fallback bridge changed");
        latest.TryBodySample(0,true,out same);Near(same.Position.X,rendered.X,"Owned bridge point changed");
        f.Apply(2,Body(0,110,life:2),Body(1,120,velocity:4));legacy.Capture(f.Scene,.05);latest.Capture(f.Scene,.05);
        Check(legacy.TryBodySample(0,true,out before)&&latest.TryBodySample(0,true,out same)&&same.LifeGeneration==before.LifeGeneration,"Latest mode changed the actually sampled owned life");
        Near(same.Position.X,before.Position.X,"Owned historical life changed");
        Check(!latest.BridgeOwnedFromRendered(0,2,same.Position),"Latest canonical life bypassed owned historical bridge validation");
    }

    private static void CosmeticLocations()
    {
        var f=new Fixture();var presentation=new NetworkPresentation(true);
        f.Friend=new V2(100,100);f.Apply(1);presentation.Capture(f.Scene,0);
        Check(presentation.TryTeamLocation(1,out var first),"Latest friend location missing before historical playback");
        Near(first.X,100,"Friend birth anchor");
        f.Friend=new V2(101,100);f.Apply(2);presentation.Capture(f.Scene,0);
        presentation.Advance(.01);
        Check(presentation.TryTeamLocation(1,out var moved),"Moving friend location missing");
        Near(moved.X,100.1f,"Friend location did not use the latest cohort recurrence");
        f.Friend=null;f.Apply(3);presentation.Capture(f.Scene,.01);
        Check(!presentation.TryTeamLocation(1,out _),"Revoked friend location survived latest metadata");
    }

    private static void CapacityAndAllocation()
    {
        var f=new Fixture();var presentation=new NetworkPresentation(true);
        var referenceFixture=new Fixture();var reference=new NetworkPresentation(true);
        f.Friend=referenceFixture.Friend=new V2(100,100);
        Entity[] initial={Body(0,95,velocity:4),Body(1,100,velocity:4),
            Dynamic(EntityKind.Feed,120,velocity:4),Dynamic(EntityKind.Virus,110,velocity:4)};
        f.Apply(1,initial);presentation.Capture(f.Scene,0);
        referenceFixture.Apply(1,initial);reference.Capture(referenceFixture.Scene,0);
        presentation.Advance(.01);reference.Advance(.01);
        Check(presentation.TryBodySample(RemoteSlot,false,out var beforeBody),"Pre-growth remote body missing");
        Check(reference.TryBodySample(RemoteSlot,false,out _),"Reference pre-growth remote body missing");
        Check(presentation.TryFeedSample(0,out var beforeFeed),"Pre-growth feed missing");
        Near(beforeBody.Position.X,100.004f,"Pre-growth recurrence checkpoint");
        V2 beforeVirus=presentation.VirusPosition(0,f.Scene.Viruses[0],f.Scene.VirusLifeGeneration(0),true);
        double beforeClock=presentation.RenderServerTimeSeconds;
        int expanded=MatchSimulation.InitialDynamicFeedCapacity+1;
        Entity[] next={Body(0,96,life:2),Body(1,100.04f,velocity:4),
            Dynamic(EntityKind.Feed,120.04f,velocity:4),Dynamic(EntityKind.Virus,110.04f,velocity:4),
            Dynamic(EntityKind.Feed,130,index:expanded)};
        f.Friend=referenceFixture.Friend=new V2(101,100);
        f.Apply(2,next);presentation.Capture(f.Scene,.01);
        referenceFixture.Apply(2,next[..^1]);reference.Capture(referenceFixture.Scene,.01);
        Check(presentation.TryFeedSample(expanded,out var grown)&&grown.Position.X==130,"Latest storage failed to grow with dynamic feed capacity");
        Check(presentation.TryBodySample(RemoteSlot,false,out var afterBody)&&afterBody.Epoch==beforeBody.Epoch&&
            afterBody.BornAt==beforeBody.BornAt,"Feed growth restarted an existing body life");
        Near(afterBody.Position.X,beforeBody.Position.X,"Feed growth reset an existing body CurPos");
        Check(presentation.TryFeedSample(0,out var afterFeed)&&afterFeed.Epoch==beforeFeed.Epoch,"Feed growth restarted an existing feed life");
        Near(afterFeed.Position.X,beforeFeed.Position.X,"Feed growth reset an existing feed CurPos");
        Near(presentation.VirusPosition(0,f.Scene.Viruses[0],f.Scene.VirusLifeGeneration(0),true).X,beforeVirus.X,"Feed growth moved the virus storage tail");
        Check(presentation.TryTeamLocation(1,out var friend)&&friend.X==100,"Feed growth reset a cosmetic location");
        Check(presentation.RenderServerTimeSeconds==beforeClock&&presentation.BufferedSnapshotCount==2,"Feed growth reset the owned clock or snapshot history");
        presentation.Advance(.05);reference.Advance(.05);
        Check(presentation.TryBodySample(0,true,out var owned),"Post-growth owned fallback missing");
        Check(reference.TryBodySample(0,true,out var expectedOwned),"Reference owned fallback missing");
        Check(owned.LifeGeneration==1&&owned.LifeGeneration==expectedOwned.LifeGeneration,"Feed growth replaced a historical owned fallback with the latest life");
        Near(owned.Position.X,expectedOwned.Position.X,"Feed growth changed owned fallback motion");
        Check(presentation.TryFeedSample(0,out afterFeed),"Post-growth feed cohort missing");
        Check(reference.TryFeedSample(0,out var expectedFeed),"Reference feed cohort missing");
        Near(afterFeed.Position.X,expectedFeed.Position.X,"Feed growth changed old feed recurrence");
        Near(presentation.VirusPosition(0,f.Scene.Viruses[0],f.Scene.VirusLifeGeneration(0),true).X,
            reference.VirusPosition(0,referenceFixture.Scene.Viruses[0],referenceFixture.Scene.VirusLifeGeneration(0),true).X,"Post-growth virus mapping differs");
        Check(presentation.TryTeamLocation(1,out friend),"Post-growth cosmetic cohort missing");
        Check(reference.TryTeamLocation(1,out var expectedFriend),"Reference cosmetic cohort missing");
        Near(friend.X,expectedFriend.X,"Post-growth cosmetic mapping differs");
        for(int i=0;i<256;i++)HotFrame(presentation,f.Scene,.05+i*.001);
        long before=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<10000;i++)HotFrame(presentation,f.Scene,.4+i*.001);
        long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        Check(allocated==0,"Latest sample/advance path allocated "+allocated+" bytes");
        long captured=0;
        for(uint tick=3;tick<40;tick++)
        {
            f.Apply(tick,next);
            before=GC.GetAllocatedBytesForCurrentThread();presentation.Capture(f.Scene,11+tick*.04);
            captured+=GC.GetAllocatedBytesForCurrentThread()-before;
        }
        Check(captured==0,"Latest capture path allocated after warmup: "+captured);
        Console.WriteLine($"OFFICIAL_LATEST_GC advance_samples_bytes={allocated} capture_bytes={captured} expanded_feed_index={expanded}");
    }

    private static void VirusCapacityGrowth()
    {
        foreach(bool latest in new[]{false,true})
        foreach(bool growFeeds in new[]{false,true})
        {
            var f=new Fixture(true);var referenceFixture=new Fixture(true);
            var presentation=new NetworkPresentation(latest);var reference=new NetworkPresentation(latest);
            uint originalBodyEpoch=0,originalFeedEpoch=0;
            for(uint tick=1;tick<=40;tick++)
            {
                float moved=(tick-1)*.04f;
                Entity[] common={Body(0,95+moved,velocity:1),Body(1,100+moved,velocity:1),
                    Dynamic(EntityKind.Feed,120+moved,velocity:1),Dynamic(EntityKind.Virus,110+moved,velocity:1)};
                var entities=common.ToList();
                if(tick>=8)entities.Add(Dynamic(EntityKind.Virus,140,index:64));
                if(tick>=12)entities.Add(Dynamic(EntityKind.Virus,150,index:128));
                if(growFeeds&&tick>=8)entities.Add(Dynamic(EntityKind.Feed,130,index:MatchSimulation.InitialDynamicFeedCapacity+1));
                if(growFeeds&&tick>=12)entities.Add(Dynamic(EntityKind.Feed,135,index:MatchSimulation.InitialDynamicFeedCapacity+257));
                f.Friend=referenceFixture.Friend=new V2(100+moved,100);
                double arrival=(tick-1)*.04;
                double clock=presentation.RenderServerTimeSeconds;
                int buffered=presentation.BufferedSnapshotCount;
                f.Apply(tick,entities.ToArray());referenceFixture.Apply(tick,common);
                presentation.Capture(f.Scene,arrival);reference.Capture(referenceFixture.Scene,arrival);
                if(tick==8||tick==12)
                {
                    Check(presentation.RenderServerTimeSeconds==clock,"Virus capacity growth reset the playhead");
                    Check(presentation.BufferedSnapshotCount==Math.Min(buffered+1,NetworkPresentation.SnapshotCapacity),"Virus capacity growth discarded history");
                }
                Check(presentation.BufferedSnapshotCount==reference.BufferedSnapshotCount,"Growth changed the snapshot ring");
                Check(Math.Abs(presentation.BufferDelaySeconds-reference.BufferDelaySeconds)<1e-12,"Growth reset jitter state");
                for(int frame=0;frame<4;frame++)
                {
                    double now=arrival+frame*.01;
                    presentation.Advance(now);reference.Advance(now);
                    foreach(int bodyIndex in new[]{0,RemoteSlot})
                    {
                        bool visible=presentation.TryBodySample(bodyIndex,bodyIndex==0,out var body);
                        bool expectedVisible=reference.TryBodySample(bodyIndex,bodyIndex==0,out var expected);
                        Check(visible==expectedVisible,"Virus growth changed body visibility");
                        if(visible)
                        {
                            Near(body.Position.X,expected.Position.X,"Virus growth changed body history");
                            Check(body.LifeGeneration==expected.LifeGeneration&&body.BornAt==expected.BornAt,"Virus growth restarted a body life");
                            if(bodyIndex==RemoteSlot)
                            {if(originalBodyEpoch==0)originalBodyEpoch=body.Epoch;Check(body.Epoch==originalBodyEpoch,"Virus growth changed body epoch");}
                        }
                    }
                    bool feedVisible=presentation.TryFeedSample(0,out var feed);
                    Check(feedVisible==reference.TryFeedSample(0,out var expectedFeed),"Virus growth changed feed visibility");
                    if(feedVisible)
                    {
                        Near(feed.Position.X,expectedFeed.Position.X,"Virus growth changed old feed history");
                        if(originalFeedEpoch==0)originalFeedEpoch=feed.Epoch;
                        Check(feed.Epoch==originalFeedEpoch,"Virus growth restarted old feed life");
                    }
                    Near(presentation.VirusPosition(0,f.Scene.Viruses[0],f.Scene.VirusLifeGeneration(0),true).X,
                        reference.VirusPosition(0,referenceFixture.Scene.Viruses[0],referenceFixture.Scene.VirusLifeGeneration(0),true).X,"Virus growth changed old virus history");
                    bool centerVisible=presentation.TryTeamLocation(1,out var center);
                    bool expectedCenterVisible=reference.TryTeamLocation(1,out var expectedCenter);
                    Check(centerVisible&&expectedCenterVisible,"Growth lost cosmetic center");
                    Near(center.X,expectedCenter.X,"Virus/feed growth moved the center tail");
                }
                Check(f.Scene.Viruses.Length==(tick>=12?192:tick>=8?128:64),"Sparse virus slot did not expand in 64-slot blocks");
            }
        }
        Console.WriteLine("VIRUS_CAPACITY_PRESENTATION PASS modes=2 feed_growth_variants=2 frames=640 boundaries=64/128 ring_wrap preserved_motion_epochs_clocks_centers");
    }

    private static void HotFrame(NetworkPresentation presentation,ReplicatedScene scene,double now)
    {
        presentation.Advance(now);presentation.TryBodySample(RemoteSlot,false,out _);presentation.TryFeedSample(0,out _);
        presentation.BodyPosition(RemoteSlot,scene.Bodies[RemoteSlot]);presentation.TryTeamLocation(1,out _);
    }

    private static Entity Body(int owner,float x,uint life=1,float velocity=0,uint mass=100)=>new()
    { EntityId=(1ul<<32)|(uint)(owner*16+1),Kind=EntityKind.Body,OwnerSlot=(uint)owner,LifeGeneration=life,
        X=(int)Math.Round(x*1024),Y=100*1024,VelocityX=(int)(velocity*1024),Mass=mass*1024 };
    private static Entity Dynamic(EntityKind kind,float x,uint life=1,float velocity=0,uint producer=0,uint color=0,int index=0)=>new()
    { EntityId=((kind==EntityKind.Virus?3ul:2ul)<<32)|(uint)(index+1),Kind=kind,OwnerSlot=producer,LifeGeneration=life,
        X=(int)Math.Round(x*1024),Y=100*1024,VelocityX=(int)(velocity*1024),Mass=(kind==EntityKind.Feed?14u:100u)*1024,Color=color };

    private sealed class Fixture
    {
        public readonly ReplicatedScene Scene=new(){AllowFriendLocations=true};
        private readonly bool dynamicViruses;
        public Fixture(bool dynamicViruses=false)
        {this.dynamicViruses=dynamicViruses;Scene.AllowVirusCapacityV1=dynamicViruses;}
        public uint SpawnVersion=1;
        public V2? Friend;
        public Envelope Envelope {get;private set;}=new();
        private uint state,baseline=1;
        private Entity[] previous=[];
        public void Rebaseline(uint tick,params Entity[] entities){baseline++;Apply(tick,entities,true);}
        public void Apply(uint tick,params Entity[] entities)=>Apply(tick,entities,false);
        private void Apply(uint tick,Entity[] entities,bool rebaseline)
        {
            var players=new[]{new PlayerView{Slot=0,Nickname="Owner",SpawnVersion=1},new PlayerView{Slot=1,Nickname="Remote",SpawnVersion=SpawnVersion}};
            var view=new ViewRect{MaxX=250*1024,MaxY=250*1024};
            var canonical=new CanonicalState{ServerTick=tick,View=view};
            canonical.Entities.Add(entities.OrderBy(entity=>entity.EntityId));canonical.Players.Add(players);
            var hash=ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray()));
            var message=new Envelope{ProtocolVersion=1,RoomId="OFFICIAL-LATEST",RoomGeneration=1,SessionGeneration=1,
                SubscriptionGeneration=1,BaselineId=baseline,ServerTick=tick};
            var friend=Friend.HasValue?new PlayerLocation{Slot=1,X=(int)(Friend.Value.X*1024),Y=(int)(Friend.Value.Y*1024),SpawnVersion=SpawnVersion}:null;
            if(state==0||rebaseline)
            {
                message.Baseline=new SceneBaseline{StateId=++state,PlayersCount=2,ControlledSlot=0,Mode="free",DurationTicks=22500,
                    WorldSize=250*1024,StepMillis=40,CoordinateScale=1024,MassScale=1024,SimulationVersion=MatchSimulation.SimulationVersion,
                    View=view,StateSha256=hash,IndependentControls=true,FriendLocations=true,
                    VirusCapacityPolicy=dynamicViruses?(uint)VirusCapacityPolicy.ExpandBlocks64V1:0};
                message.Baseline.Entities.Add(entities);message.Baseline.Players.Add(players);
                if(friend!=null)message.Baseline.Friends.Add(friend);
            }
            else
            {
                message.Delta=new Ball.Network.V1.SceneDelta{BaseStateId=state,StateId=++state,View=view,StateSha256=hash};
                message.Delta.Upserts.Add(entities);message.Delta.Players.Add(players);
                if(friend!=null)message.Delta.Friends.Add(friend);
                foreach(var old in previous)
                    if(!entities.Any(entity=>entity.EntityId==old.EntityId))message.Delta.Removals.Add(new EntityRemoval{EntityId=old.EntityId,LifeGeneration=old.LifeGeneration});
            }
            Scene.Apply(message);Envelope=message;previous=entities.Select(entity=>entity.Clone()).ToArray();
        }
    }
}
