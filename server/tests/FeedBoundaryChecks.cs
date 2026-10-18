using System.Reflection;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

internal static class FeedBoundaryChecks
{
    private static void Check(bool ok,string reason)
    { if(!ok)throw new InvalidOperationException("Feed boundary: "+reason); }
    private static MatchSimulation World(bool stops=true,int respawn=3)
    {
        var sim=new MatchSimulation(new MatchConfig(GameMode.Free,players:1,foodCount:0,duration:720,
            playerStartMass:400,uniformStartMass:true,respawnProtectionSeconds:respawn,feedStopsAtBoundary:stops));
        var cp=sim.CaptureCheckpoint();cp.Tick=100;cp.FeedAt[0]=0;cp.ProtectionUntil[0]=0;
        Array.Clear(cp.VirusActive);sim.RestoreCheckpoint(cp);return sim;
    }
    public static void Run()
    {
        foreach(var axis in new[]{new V2(-1,0),new V2(1,0),new V2(0,-1),new V2(0,1),
            new V2(-1,-1).Normalized,new V2(-1,1).Normalized,new V2(1,-1).Normalized,new V2(1,1).Normalized})
        {
            var sim=World();float r=sim.Bodies[0].Radius*.5f;
            V2 p=new(axis.X<0?r:axis.X>0?250-r:125,axis.Y<0?r:axis.Y>0?250-r:125);
            sim.Bodies[0].Position=sim.Bodies[0].Previous=p;sim.Bodies[0].Velocity=sim.Bodies[0].LastVelocity=axis;
            typeof(MatchSimulation).GetMethod("ExecuteFeedPulse",BindingFlags.Instance|BindingFlags.NonPublic)!
                .Invoke(sim,[0,axis,false,(long?)4000]);
            var born=sim.Pellets.First(feed=>feed.Active);
            Check(born.Velocity.LengthSquared==0,"Edge/corner birth reversed or escaped the wall");
            Check(sim.Bodies[0].Mass==386&&born.Mass==14,"Birth changed mass accounting");
        }
        foreach(int axis in new[]{0,1})foreach(int sign in new[]{-1,1})
        {
            var feed=new Pellet {Active=true,Mass=14,Position=axis==0?new V2(sign<0?.1f:249.9f,125):new V2(125,sign<0?.1f:249.9f),
                Velocity=axis==0?new V2(sign*20,5):new V2(5,sign*20)};
            var next=MatchSimulation.StepProjectile(feed);
            Check((axis==0?next.Velocity.X:next.Velocity.Y)==0,"Wall normal did not stop");
            Check(Math.Abs((axis==0?next.Velocity.Y:next.Velocity.X)-4.325f)<.00001f,"Wall tangent was stopped/reflected");
            float boundary=axis==0?next.Position.X:next.Position.Y;
            for(int i=0;i<100;i++)next=MatchSimulation.StepProjectile(next);
            Check((axis==0?next.Position.X:next.Position.Y)==boundary,"Stopped feed drifted away from boundary");
            var legacy=MatchSimulation.StepProjectile(feed,false);
            Check((axis==0?legacy.Velocity.X:legacy.Velocity.Y)*sign<0,"Legacy native rebound was erased");
        }
        foreach(bool stops in new[]{false,true})foreach(int respawn in new[]{2,3})
        {
            var sim=World(stops,respawn);var baseline=SimulationBaseline.Capture(sim,1,1);
            var restored=SimulationBaseline.Decode(baseline.Encode()).Restore();
            Check(restored.Config.FeedStopsAtBoundary==stops&&restored.Config.RespawnProtectionTicks==respawn*25&&
                SimulationBaseline.Capture(restored,1,1).Encode().SequenceEqual(baseline.Encode()),"Replay rules failed exact round trip");
            var raw=sim.CaptureOwnedState(0).Encode();var owned=OwnedSimulationStateCodec.Decode(raw);
            Check(owned.FeedStopsAtBoundary==stops&&owned.Encode().SequenceEqual(raw)&&BitConverter.ToInt32(raw,4)==(stops?2:1),"Owned codec rule or legacy bytes changed");
            var kernel=new OwnedPredictionSimulation();kernel.Install(owned);
            Check(kernel.Capture().FeedStopsAtBoundary==stops,"Owned prediction installed a different boundary rule");
            var spec=new RoomSpec("FEEDWALL","FEEDWALL",1,"free",1,0,400,[new("human",0,"边界测试")]);
            var view=SceneReplication.Capture(SceneReplication.CaptureWorld(sim,spec),0,null);
            var wire=new Envelope {ProtocolVersion=1,RoomId=spec.RoomId,RoomGeneration=1,SessionGeneration=1,
                SubscriptionGeneration=1,BaselineId=1,ServerTick=(uint)sim.Tick,Baseline=SceneReplication.Baseline(view,sim,0,1)};
            var scene=new ReplicatedScene();scene.Apply(Envelope.Parser.ParseFrom(wire.ToByteArray()));
            Check(scene.Config.FeedStopsAtBoundary==stops,"Wire baseline did not retain boundary rule");
            var checkpoint=sim.CaptureCheckpoint();var recovered=World(stops,respawn);recovered.RestoreCheckpoint(checkpoint);
            Check(recovered.CaptureCheckpoint().FeedStopsAtBoundary==stops,"Checkpoint lost boundary rule");
            bool rejected=false;try {World(!stops,respawn).RestoreCheckpoint(checkpoint);}catch(ArgumentException){rejected=true;}
            Check(rejected,"Checkpoint silently changed boundary rules");
        }
        Console.WriteLine("FEED_BOUNDARY_CHECKS PASS eight_birth_edges_corners four_normal_stops tangent_sliding no_reverse_mass_conservation owned_codec_v1_v2 replay_four_rules checkpoint_identity native_rebound_preserved wire_rule");
    }
}
