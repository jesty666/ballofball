using System.Reflection;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

internal static class SporeProducerChecks
{
    public static void Run()
    {
        var sim=new MatchSimulation(new MatchConfig(GameMode.Free,players:2,foodCount:0,duration:720,uniformStartMass:true,playerStartMass:400));
        var cp=sim.CaptureCheckpoint();cp.Tick=100;Array.Clear(cp.VirusActive);cp.Bodies[16].Position=cp.Bodies[16].Previous=new V2(125,125);
        cp.Bodies[16].LastVelocity=cp.Bodies[16].Velocity=new V2(1,0);sim.RestoreCheckpoint(cp);
        typeof(MatchSimulation).GetMethod("ExecuteFeedPulse",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(sim,[1,new V2(1,0),false,(long?)4000]);
        int index=Array.FindIndex(sim.Pellets,p=>p.Active);if(index<0||sim.FeedProducerSlots[index]!=1)throw new Exception("Feed producer not captured");
        var checkpoint=sim.CaptureCheckpoint();var restored=new MatchSimulation(sim.Config);restored.RestoreCheckpoint(checkpoint);
        if(restored.FeedProducerSlots[index]!=1)throw new Exception("Feed appearance provenance lost on restore");
        var spec=new RoomSpec("SPORES","SPORES",1,"free",2,0,400,[new("a",0,"蓝鲸"),new("b",1,"青蛙")]);
        var view=SceneReplication.Capture(SceneReplication.CaptureWorld(restored,spec),1,null);
        var entity=view.Entities.Values.First(e=>e.Kind==EntityKind.Feed);
        if(entity.OwnerSlot!=2)throw new Exception("Feed producer must be one-based on wire");
        var baseline=new Envelope {ProtocolVersion=1,RoomId="SPORES",RoomGeneration=1,SessionGeneration=1,SubscriptionGeneration=1,BaselineId=1,
            ServerTick=(uint)sim.Tick,Baseline=SceneReplication.Baseline(view,restored,1,1)};
        var scene=new ReplicatedScene();scene.Apply(Envelope.Parser.ParseFrom(baseline.ToByteArray()));
        if(scene.FeedProducerSlots[index]!=1)throw new Exception("Client lost feed producer");
        checkpoint.FeedProducerSlots=null;restored.RestoreCheckpoint(checkpoint);
        if(restored.FeedProducerSlots.Any(x=>x!=-1))throw new Exception("Legacy checkpoint fabricated producer");
        var raw=SimulationBaseline.Capture(sim,1,1).Encode();
        sim.FeedProducerSlots[index]=0;
        if(!raw.SequenceEqual(SimulationBaseline.Capture(sim,1,1).Encode()))throw new Exception("Cosmetic producer changed physics replay bytes");
        Console.WriteLine("PASS spore producer birth/checkpoint/legacy/wire/physics isolation");
    }
}
