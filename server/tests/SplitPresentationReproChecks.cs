using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// Before/after diagnostic for the real split child trajectory. The archived
// before log was produced by the previous position-only production path.
internal static class SplitPresentationReproChecks
{
    public static void Run()
    {
        int frozen=0;
        foreach(int fps in new[]{30,60,90}) {
            frozen+=Trace(fps,"lan",_=>0);
            frozen+=Trace(fps,"arrival_60_20",tick=>tick%2==0?.02:0);
            frozen+=Trace(fps,"mild_burst",tick=>tick%12==4?.045:tick%12==5?.025:0);
        }
        if(frozen==0) Console.WriteLine("SPLIT_PRESENTATION_REPRO PASS no_visible_future_birth_anchor_freeze");
        if(frozen>0) throw new InvalidOperationException($"Split child was already visible but fixed at its future birth anchor for {frozen} moving frame intervals");
    }
    private static int Trace(int fps,string label,Func<int,double> delay)
    {
        var fixture=new Fixture(); var presentation=new NetworkPresentation(); var prediction=new NetworkPrediction();
        int tick=1,frozen=0,beforeBirthFrames=0,parentMassTargetAheadFrames=0;
        double firstVisible=-1,firstMoved=-1,birthTime=0,previousTime=0;
        float previousTarget=0,peakGeometryJump=0,peakChildSpeed=0,peakChildAcceleration=0;
        float peakParentSpeed=0,peakParentAcceleration=0,launchVelocity=0;
        V2 previousChild=new(),childVelocity=new(),previousParent=new(),parentVelocity=new();
        bool hadChild=false,hadParent=false,hasChildVelocity=false; uint childLife=0;
        for(int frame=0;frame<=fps*3;frame++) {
            double now=frame/(double)fps;
            while(tick*.04+delay(tick)<=now+.000000001) {
                fixture.Step(new PlayerCommand {Direction=new V2(1,0),Split=tick==50});
                presentation.Capture(fixture.Scene,tick*.04+delay(tick)); tick++;
            }
            if(!fixture.Scene.Ready) continue;
            presentation.Advance(now);
            float minX=float.MaxValue,maxX=float.MinValue;
            if(!presentation.TryBodySample(0,true,out var parentSample)) continue;
            V2 parentPoint=parentSample.Position;
            if(hadParent&&now>=1.8&&now<2.4) {
                var velocity=(parentPoint-previousParent)*(float)fps;
                peakParentSpeed=Math.Max(peakParentSpeed,velocity.Length);
                peakParentAcceleration=Math.Max(peakParentAcceleration,(velocity-parentVelocity).Length*fps);
                parentVelocity=velocity;
            }
            previousParent=parentPoint; hadParent=true;
            for(int slot=0;slot<16;slot++) {
                var body=fixture.Scene.Bodies[slot]; if(!body.Active) continue;
                if(slot==1&&birthTime==0) { birthTime=fixture.Scene.ServerTick*.04; launchVelocity=body.Velocity.Length; }
                if(!presentation.TryBodySample(slot,true,out var sample)) continue;
                V2 point=sample.Position; float radius=IngestionRules.Radius(sample.Mass);
                minX=Math.Min(minX,point.X-radius); maxX=Math.Max(maxX,point.X+radius);
                if(slot!=1) continue;
                if(firstVisible<0) firstVisible=now;
                bool beforeBirth=presentation.OwnedRenderServerTimeSeconds<birthTime-.000000001;
                if(beforeBirth) {
                    beforeBirthFrames++;
                    if(parentSample.Mass<600) parentMassTargetAheadFrames++;
                }
                if(hadChild&&body.Generation==childLife&&now-firstVisible<.3) {
                    float displacement=(point-previousChild).Length;
                    if(displacement<.000001f&&body.Velocity.Length>1) frozen++;
                    if(displacement>.00001f&&firstMoved<0) firstMoved=now;
                    V2 velocity=(point-previousChild)*(float)(1/(now-previousTime));
                    peakChildSpeed=Math.Max(peakChildSpeed,velocity.Length);
                    if(hasChildVelocity) peakChildAcceleration=Math.Max(peakChildAcceleration,(velocity-childVelocity).Length*fps);
                    childVelocity=velocity; hasChildVelocity=true;
                }
                previousChild=point; previousTime=now; childLife=(uint)body.Generation; hadChild=true;
            }
            float target=(minX+maxX)*.5f;
            if(now>1.8&&now<2.3) peakGeometryJump=Math.Max(peakGeometryJump,Math.Abs(target-previousTarget));
            previousTarget=target;
        }
        if(firstVisible<0||firstMoved<0) throw new InvalidOperationException("Native split reproduction did not launch a tracked child");
        Console.WriteLine($"SPLIT_BIRTH_REPRO {label} fps={fps} authorityBirth={birthTime:F4} firstVisible={firstVisible:F4} firstMotion={firstMoved:F4} visibleToFirstMotionMs={(firstMoved-firstVisible)*1000:F3} futureVisibleFrames={beforeBirthFrames} frozenMovingIntervals={frozen} childLaunchAuthoritySpeed={launchVelocity:F4} childPeakRenderedSpeed={peakChildSpeed:F4} childPeakRenderedAcceleration={peakChildAcceleration:F4} parentPeakRenderedSpeed={peakParentSpeed:F4} parentPeakRenderedAcceleration={peakParentAcceleration:F4} latestMassTargetAheadFrames={parentMassTargetAheadFrames} latestGeometryTargetJump={peakGeometryJump:F5} scope=real_domain_serialized_production_body_position_camera_target_proxy_no_socket");
        return frozen;
    }
    private sealed class Fixture
    {
        public readonly MatchSimulation Simulation=new(new MatchConfig(GameMode.Free,players:1,foodCount:0,playerStartMass:800,uniformStartMass:true));
        public readonly ReplicatedScene Scene=new();
        private readonly RoomSpec spec=new("SPLIT-REPRO","SPLIT-REPRO",1,"free",1,0,800,[new("split",0,"split")]);
        private ViewSnapshot? previous;
        private uint state;
        public Fixture() { Simulation.Bodies[0].Position=Simulation.Bodies[0].Previous=new V2(100,100); }
        public void Step(PlayerCommand command)
        {
            Array.Clear(Simulation.VirusActive); Simulation.Step(command);
            var view=SceneReplication.Capture(Simulation,spec,0,previous?.View);
            uint next=++state;
            var message=new Envelope {ProtocolVersion=1,RoomId=spec.RoomId,RoomGeneration=1,SessionGeneration=1,
                SubscriptionGeneration=1,BaselineId=1,ServerTick=view.Tick};
            if(previous==null) message.Baseline=SceneReplication.Baseline(view,Simulation,0,next);
            else message.Delta=SceneReplication.Delta(previous,view,Simulation,next-1,next);
            var ack=Scene.Apply(Envelope.Parser.ParseFrom(message.ToByteArray()));
            if(!ack.Committed.StateSha256.Equals(view.Hash)) throw new InvalidOperationException("Split fixture canonical mismatch");
            previous=view;
        }
    }
}
