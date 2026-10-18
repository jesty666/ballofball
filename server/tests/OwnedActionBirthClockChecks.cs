using System.Collections;
using System.Reflection;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// A local action runs at the previous scene clock, then integrates its first
//40ms interval. Canonical AOI epochs remain first-verified snapshot times.
public static class OwnedActionBirthClockChecks
{
    public static void Run()
    {
        int clockFailures=0;
        foreach(bool split in new[]{true,false})
            if(!PartialStep(split,.035728696717))clockFailures++;
        Check(clockFailures==0,"Predicted action birth was labelled post-tick rather than the original execution clock: "+clockFailures+" cases");
        Console.WriteLine("OWNED_ACTION_BIRTH_CLOCK_CHECKS PASS original_action_clock partial_split partial_feed " +
            "start_to_end_alpha actual_pending_input no_command_no_birth canonical_hash_unchanged buffered_epoch_unchanged");
    }
    private static bool PartialStep(bool split,double lead)
    {
        var sim=new MatchSimulation(new MatchConfig(GameMode.Free,seed:443,players:1,foodCount:0,
            playerStartMass:140,uniformStartMass:true));sim.SetHumanControlled(0,true);
        var cp=sim.CaptureCheckpoint();cp.Tick=597;Array.Clear(cp.VirusActive);
        cp.Bodies[0].Position=cp.Bodies[0].Previous=new V2(125,125);
        cp.Bodies[0].Velocity=cp.Bodies[0].LastVelocity=new V2(7,0);sim.RestoreCheckpoint(cp);
        sim.Step([new PlayerCommand {Direction=new V2(1,0),Split=true}], [new SimulationActionSource(8,1,0,0)]);
        Check(sim.Tick==598&&sim.Bodies.Count(b=>b.Active)==2,"First actual split did not establish two canonical parents");
        var spec=new RoomSpec("OWNED-BIRTH-CLOCK","OWNED-BIRTH-CLOCK",1,"free",1,0,140,[new MemberSpec("owner",0,"Owner")],true,443);
        var journal=new ActionBirthState {SpawnVersion=(uint)sim.SpawnVersions[0],ReceiptFloor=1};
        var owned=new OwnedPredictionState {Physics=ByteString.CopyFrom(sim.CaptureOwnedState(0).Encode()),
            ProcessedSplitSeq=1,ActionBirths=journal};
        var view=SceneReplication.Capture(sim,spec,0,null,owned);var baseline=SceneReplication.Baseline(view,sim,0,1);
        baseline.IndependentControls=true;
        var envelope=new Envelope {ProtocolVersion=1,RoomId=spec.RoomId,RoomGeneration=1,SessionGeneration=8,
            SubscriptionGeneration=1,BaselineId=1,ServerTick=(uint)sim.Tick,Baseline=baseline};
        var scene=new ReplicatedScene();scene.Apply(Envelope.Parser.ParseFrom(envelope.ToByteArray()));
        byte[] beforeState=scene.OwnedState.Encode(),beforeHash=scene.CreateAcknowledgment(envelope).ToByteArray();
        var buffered=new NetworkPresentation();buffered.Capture(scene,100);buffered.Advance(100+lead);
        Check(buffered.OwnedRenderServerTimeSeconds<sim.Tick*.04&&!buffered.TryBodySample(0,true,out _),
            "Buffered playhead exposed a canonical epoch before its first verified snapshot");
        buffered.Advance(100.2);
        Check(buffered.TryBodySample(0,true,out var canonicalSample)&&canonicalSample.BornAt==sim.Tick*.04&&
            !buffered.TryBodySample(2,true,out _),"Canonical first-verified epoch was backdated or exposed an unverified child");
        var p=new NetworkOwnedPrediction();p.Capture(scene,100,0);
        const double inputTime=100.03;
        p.Submit(new ControlFrame {ControlSeq=1,Steering=SteeringIntent.SetDirection,DirectionX=32767,
            FeedHeld=!split,FeedStreamSeq=split?0u:1u},inputTime);
        if(split)p.Submit(new SplitFrame {ActionSeq=2,DirectionX=32767},inputTime);
        p.Advance(100+lead);

        var kernel=new OwnedPredictionSimulation();kernel.Install(scene.OwnedState);
        var command=new PlayerCommand {Direction=new V2(1,0),Feed=!split,Split=split,
            HasSplitDirection=split,SplitDirection=new V2(1,0),SplitRatio=.5f};
        Check(kernel.Step(command,599,new SimulationActionSource(8,split?2u:0,split?0u:1,split?0u:1)),"Reference shared kernel did not step");
        var trace=kernel.CaptureActionTrace();
        Check(trace.AttemptCount==1&&trace.BirthCount==2,"Shared action did not create exactly one birth per actual parent");
        var attempt=trace.Attempt(0);double onset=attempt.ActionClockMilliseconds/1000.0,postTick=attempt.AppliedTick*.04;
        Check(attempt.ActionClockMilliseconds==598*40L&&attempt.AppliedTick==599&&
            attempt.Source.SessionGeneration==8&&(split?attempt.Source.SplitActionSequence==2:attempt.Source.FeedEmissionOrdinal==1),
            "Shared trace did not preserve the actual pre-update clock and selected action identity");
        Check(inputTime<=100+lead&&inputTime<=100.04,"Input was selected before it was submitted");
        Check(p.RenderServerTimeSeconds>=onset&&p.RenderServerTimeSeconds<postTick,
            "Partial sample is not within the real action's start-to-posttick interval");
        float alpha=(float)((p.RenderServerTimeSeconds-onset)/.04);
        bool metadataCorrect=true;
        for(int n=0;n<trace.BirthCount;n++)
        {
            var birth=trace.Birth(n);
            Check(birth.ActionClockMilliseconds==attempt.ActionClockMilliseconds&&birth.AppliedTick==attempt.AppliedTick,
                "Birth and attempt clocks disagree");
            V2 actual,expected;double born;ulong visual;
            if(split)
            {
                int slot=birth.ChildAbsoluteSlot;
                Check(p.TryBodySample(slot,out var sample)&&sample.Active&&sample.Generation==birth.ChildLifeGeneration,
                    "Partial split child was not the same actual shared-kernel life");
                var end=kernel.GetBody(slot);expected=end.Previous+(end.Position-end.Previous)*alpha;actual=sample.Position;
                visual=p.BodyVisualIdentity(slot);born=p.BodyBirthTime(slot);
            }
            else
            {
                var end=kernel.FeedAtSlot(birth.ChildAbsoluteSlot);expected=end.Previous+(end.Position-end.Previous)*alpha;
                var sample=Enumerable.Range(0,p.PredictedActionFeedCount).Select(p.ActionFeedSample)
                    .Single(f=>f.LifeGeneration==birth.ChildLifeGeneration);
                actual=sample.Position;visual=sample.VisualIdentity;born=VisualBorn(p,visual);
            }
            Check((actual-expected).Length<.00002f,"Partial action position did not match exact shared start-to-end alpha");
            bool correct=Math.Abs(born-onset)<1e-9&&p.RenderServerTimeSeconds>=born;
            metadataCorrect&=correct;
            Console.WriteLine($"OWNED_ACTION_BIRTH_CLOCK kind={(split?"split":"feed")} applied={attempt.AppliedTick} " +
                $"action_ms={birth.ActionClockMilliseconds} render={p.RenderServerTimeSeconds:R} old_posttick={postTick:R} " +
                $"born={born:R} alpha={alpha:R} position_error={(actual-expected).Length:R} stable={visual} metadata_correct={correct}");
        }
        var noCommand=new NetworkOwnedPrediction();noCommand.Capture(scene,100,0);noCommand.Advance(100+lead);
        int visible=Enumerable.Range(0,16).Count(slot=>noCommand.TryBodySample(slot,out _));
        Check(visible==2&&noCommand.PredictedActionFeedCount==0,"No-command control produced a phantom child/feed");
        Check(beforeState.SequenceEqual(scene.OwnedState.Encode())&&beforeHash.SequenceEqual(scene.CreateAcknowledgment(envelope).ToByteArray()),
            "Local birth-clock metadata changed canonical authority or hash");
        Check(buffered.TryBodySample(0,true,out var unchanged)&&unchanged.BornAt==canonicalSample.BornAt&&
            !buffered.TryBodySample(2,true,out _),"Local action metadata changed independent buffered birth gating");
        return metadataCorrect;
    }
    private static double VisualBorn(NetworkOwnedPrediction predictor,ulong id)
    {
        var visuals=(IDictionary)typeof(NetworkOwnedPrediction).GetField("actionVisuals",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(predictor)!;
        object visual=visuals[id]!;
        return (double)visual.GetType().GetField("BornAt",BindingFlags.Instance|BindingFlags.Public)!.GetValue(visual)!;
    }
    private static void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);}
}
