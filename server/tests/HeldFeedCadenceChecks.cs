using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

internal static class HeldFeedCadenceChecks
{
    static void Check(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
    public static async Task Run()
    {
        foreach(bool fast in new[]{false,true})CheckKernel(fast);
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Error));
        await CheckUdp(logs,false);await CheckUdp(logs,true);
        Console.WriteLine("HELD_FEED_CADENCE_CHECKS PASS80ms_every_two_ticks legacy120ms_every_three_ticks full_owned_same_gate format1_3_replay real_udp_capability action_birth_ordinals prediction_policy");
    }
    static void CheckKernel(bool fast)
    {
        var sim=new MatchSimulation(new MatchConfig(GameMode.Free,seed:181080,players:1,foodCount:0,playerStartMass:1000,uniformStartMass:true));sim.SetHumanControlled(0,true);
        var cp=sim.CaptureCheckpoint();Array.Clear(cp.VirusActive);cp.Bodies[0].Position=cp.Bodies[0].Previous=new V2(125,125);cp.Bodies[0].Velocity=cp.Bodies[0].LastVelocity=new V2(1,0);sim.RestoreCheckpoint(cp);
        using var record=new SimulationFrameRecorder(sim,80,1);using var replay=new ConfirmedSimulationReplay(80);replay.InstallBaseline(record.CaptureBaseline());
        var owned=new OwnedPredictionSimulation();owned.Install(sim.CaptureOwnedState(0));var ticks=new List<int>();int ordinal=1;
        for(int n=1;n<=10;n++){
            var command=new PlayerCommand {Direction=new V2(1,0),Feed=true,FastHeldFeed=fast};
            float before=sim.Bodies[0].Mass;
            var frame=record.Step(new[]{command});var decode=SimulationFrame.Decode(frame.Encode());
            Check(BitConverter.ToInt32(frame.Encode(),4)==(fast?3:1)&&decode.Command(0).FastHeldFeed==fast,"Replay cadence version");
            Check(replay.Receive(decode).Disposition==SimulationReplayDisposition.Applied,"Cadence replay diverged");
            owned.Step(command,n,new SimulationActionSource(1,0,1,(uint)ordinal));var trace=owned.CaptureActionTrace();
            if(sim.Bodies[0].Mass<before){ticks.Add(n);ordinal++;}
            Check(owned.Capture().FeedAt==sim.CaptureOwnedState(0).FeedAt&&owned.Capture().PlayerMass==sim.PlayerMass[0],"Full/owned cadence or mass differs");
            Check(trace.FeedPulseOpened==(sim.Bodies[0].Mass<before),"Owned pulse trace differs");
        }
        Check(ticks.SequenceEqual(fast?new[]{1,3,5,7,9}:new[]{1,4,7,10}),"Actual held pulse spacing: "+string.Join(',',ticks));
        Console.WriteLine("HELD_FEED_KERNEL fast="+fast+" ticks="+string.Join(',',ticks));
    }
    static async Task CheckUdp(ILoggerFactory logs,bool fast)
    {
        await using var registry=new RoomRegistry(logs);var key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var host=new UdpRoomHost(0,registry,new Admission(key),logs.CreateLogger("held80"));string roomId="HELD80-"+fast;
        registry.Provision(new RoomSpec(roomId,roomId,1,"free",1,0,1000,[new MemberSpec("player",0,"Player")],false,181080));
        static string B64(byte[] b)=>Convert.ToBase64String(b).TrimEnd('=').Replace('+','-').Replace('/','_');
        var payload=B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{roomId,roomGeneration=1,accountId="player",playerSlot=0,role="player",expiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60,ticketId=Guid.NewGuid().ToString("N")})));
        var ticket=payload+"."+B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),Encoding.ASCII.GetBytes(payload)));
        using var client=new RoomConnection {HeldFeed80=fast,OwnedPrediction=true,ActionBirths=true};using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var prediction=new NetworkOwnedPrediction();double Now()=>Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
        client.SceneCommitted+=(scene,_)=>prediction.Capture(scene,Now(),.01);client.ControlSubmitted+=c=>prediction.Submit(c,Now());
        async Task Pump(Func<bool> done){var timer=Stopwatch.StartNew();while(!done()){client.Pump();Check(client.Failure==null,"UDP "+client.Failure);Check(timer.ElapsedMilliseconds<5000,"Held UDP timeout");prediction.Advance(Now()+.08);await Task.Delay(5);}}
        await client.ConnectAsync("udp://127.0.0.1:"+host.Port,ticket,roomId,1,cancel.Token);await Pump(()=>client.Scene.Ready);
        Check(client.HeldFeed80Enabled==fast&&prediction.HeldFeed80==fast,"Authority/prediction policy differs");
        client.Submit(new PlayerCommand {Direction=new V2(1,0)});
        await Pump(()=>client.LastAcknowledgedControlSequence>0);
        client.Submit(new PlayerCommand {Direction=new V2(1,0),Feed=true});
        var receipts=new SortedDictionary<uint,ActionBirthReceipt>();
        await Pump(()=>{var journal=client.Scene.ActionBirths;if(journal!=null)foreach(var r in journal.Receipts)if(r.Kind==ActionBirthKind.Feed)receipts[r.ReceiptSeq]=r;return receipts.Count>=3;});
        var feed=receipts.Values.Take(3).ToArray();int interval=fast?2:3;
        Console.WriteLine("HELD_FEED_UDP_TRACE fast="+fast+" "+JsonSerializer.Serialize(feed.Select(r=>new {r.AppliedTick,r.EmissionOrdinal,births=r.Births.Count,r.Disposition})));
        Check(feed.All(r=>r.Births.Count==1)&&feed[1].AppliedTick-feed[0].AppliedTick==interval&&feed[2].AppliedTick-feed[1].AppliedTick==interval,"UDP authority pulse ticks differ");
        client.Submit(new PlayerCommand());
        Console.WriteLine("HELD_FEED_UDP fast="+fast+" receipts="+receipts.Count+" predicted_policy="+prediction.HeldFeed80);
    }
}
