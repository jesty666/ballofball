using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using System.Security.Cryptography;
using System.Text;
using Ball.RoomServer;
using Ball.Network.V1;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class FeedClickChecks
{
    static void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    public static async Task Run()
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures/native-feed-click-v1.json")));
        var gate=new FeedClickGate(fixture.RootElement.GetProperty("initialWindow").GetInt64());
        foreach(var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
            Check(gate.TrySelect(row.GetProperty("nowMs").GetInt64())==(row.GetProperty("emittedKinds").GetArrayLength()>0),"Original ARM64 click oracle mismatch: "+row);
        var edge=new FeedClickGate();Check(!edge.TrySelect(0)&&edge.TrySelect(1)&&!edge.TrySelect(61)&&edge.TrySelect(62),"Strict 60ms boundary");
        gate=new FeedClickGate(1000);for(int i=0;i<10;i++)Check(gate.TrySelect(1000+i*61),"10 click quota");
        Check(!gate.TrySelect(1999)&&!gate.TrySelect(2000)&&!gate.TrySelect(2059)&&gate.TrySelect(2060),"Quota rejection must still advance deadline");
        Check(!gate.TrySelect(-1)&&!gate.TrySelect(long.MaxValue),"Invalid clock overflow");
        CheckReplay();
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Warning));
        await CheckActor(logs,true);await CheckActor(logs,false);await CheckUdp(logs,true);await CheckUdp(logs,false);
        Console.WriteLine("FEED_CLICK_CHECKS PASS raw_ARM64_oracle strict_60ms ten_counter_window quota_rejection_deadline physical_pulse_under_120ms replay_v2 negotiated_actor exact_once no_birth old_client_guard");
    }
    static void CheckReplay()
    {
        var sim=new MatchSimulation(new MatchConfig(GameMode.Free,seed:181018,players:1,foodCount:0,playerStartMass:400,uniformStartMass:true));
        sim.SetHumanControlled(0,true);var cp=sim.CaptureCheckpoint();Array.Clear(cp.VirusActive);cp.Bodies[0].Position=cp.Bodies[0].Previous=new V2(125,125);cp.Bodies[0].Velocity=cp.Bodies[0].LastVelocity=new V2(1,0);cp.FeedAt[0]=777;sim.RestoreCheckpoint(cp);
        using var recorder=new SimulationFrameRecorder(sim,17,1);using var replay=new ConfirmedSimulationReplay(17);
        replay.InstallBaseline(recorder.CaptureBaseline());
        for(int i=0;i<3;i++){
            var frame=recorder.Step(new[]{new PlayerCommand {Direction=new V2(1,0),FeedClick=i!=1,FeedClickMilliseconds=100+i*40,FeedClickDirection=new V2(1,0)}});
            var decoded=SimulationFrame.Decode(frame.Encode());
            Check(decoded.Command(0).FeedClick==(i!=1)&&decoded.Command(0).FeedClickMilliseconds==(i==1?0:100+i*40),"Click replay roundtrip/legacy zero defaults");
            Check(replay.Receive(decoded).Disposition==SimulationReplayDisposition.Applied,"Click replay diverged");
        }
        Check(sim.Bodies[0].Mass==372&&sim.CaptureOwnedState(0).FeedAt==777,"Independent clicks still blocked by held120ms/sentinel");
    }
    static async Task CheckActor(ILoggerFactory logs,bool enabled)
    {
        using var peer=new Probe {Enabled=enabled};
        await using var actor=new RoomActor(new RoomSpec("CLICK-"+enabled,"CLICK",1,"free",1,0,50,[new MemberSpec("click-player",0,"Click")],false,181018),logs.CreateLogger("click"));peer.Actor=actor;
        Check(await actor.AttachAsync(peer,new AdmissionClaims(actor.Spec.RoomId,1,"click-player",0,"player",DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30,"click-ticket"),CancellationToken.None),"Attach");
        var baseline=await peer.Wait(m=>m.Baseline!=null);Check(baseline.Baseline.FeedClicks==enabled,"Capability echo");await Task.Delay(120);
        Envelope Wrap()=>new(){ProtocolVersion=1,RoomId=actor.Spec.RoomId,RoomGeneration=1,SessionGeneration=baseline.SessionGeneration,SubscriptionGeneration=baseline.SubscriptionGeneration,BaselineId=baseline.BaselineId};
        async Task<InputResult> Click(uint sequence,ulong clock){var msg=Wrap();msg.Split=new SplitFrame {ActionSeq=sequence,FeedClick=true,ClickMilliseconds=clock,DirectionX=32767};Check(actor.Receive(peer.Id,msg),"Click inbox");return (await peer.Wait(m=>m.InputResult?.InputSeq==sequence)).InputResult;}
        if(!enabled){var bad=Wrap();bad.Split=new SplitFrame {ActionSeq=1,FeedClick=true,ClickMilliseconds=100,DirectionX=32767};actor.Receive(peer.Id,bad);for(int i=0;i<100&&!peer.Lifetime.IsCancellationRequested;i++)await Task.Delay(10);Check(peer.CloseReason!=null&&peer.Snapshots.IsEmpty,"Unnegotiated click executed");return;}
        var control=Wrap();control.Control=new ControlFrame {ControlSeq=1,Steering=SteeringIntent.SetDirection,DirectionX=32767};actor.Receive(peer.Id,control);await peer.Wait(m=>m.ControlResult?.ControlSeq==1);
        var a=await Click(1,100);Check(a.Result=="processed"&&a.FeedClickBorn&&a.SplitActionSeq==0,"First actual click birth");
        var b=await Click(2,160);Check(b.Result=="click_rate"&&!b.FeedClickBorn,"Exactly60ms must reject");
        var c=await Click(3,161);Check(c.Result=="processed"&&c.FeedClickBorn,"61ms click must bypass held120ms");
        float mass=peer.Snapshots[3];var dup=await Click(3,161);Check(dup.Equals(c),"Retry changed terminal result");
        await Task.Delay(90);Check(peer.Snapshots.Count==2&&peer.Snapshots[3]==mass,"Duplicate click executed twice");
        for(uint i=4;i<=8;i++){await Task.Delay(65);await Click(i,161+(i-3)*70);}
        // A forged large clock jump cannot reset the quota window.
        var future=await Click(9,1000000);Check(future.Result=="click_rate"&&!future.FeedClickBorn,"Unbounded future click clock accepted");
        // New legal clicks with insufficient mass acknowledge the event but must not play a birth sound.
        await Task.Delay(80);var noBirth=await Click(10,600);Check(noBirth.Result=="processed"&&!noBirth.FeedClickBorn,"No-birth incorrectly confirms sound");
    }
    static async Task CheckUdp(ILoggerFactory logs,bool enabled)
    {
        await using var registry=new RoomRegistry(logs);var key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var host=new UdpRoomHost(0,registry,new Admission(key),logs.CreateLogger("click-udp"));
        string roomId="CLICK-UDP-"+enabled;
        registry.Provision(new RoomSpec(roomId,roomId,1,"free",1,0,400,[new MemberSpec("player",0,"Player")],false,181018));
        static string B64(byte[] b)=>Convert.ToBase64String(b).TrimEnd('=').Replace('+','-').Replace('/','_');
        var payload=B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {roomId,roomGeneration=1,accountId="player",playerSlot=0,role="player",expiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60,ticketId=Guid.NewGuid().ToString("N")})));
        string ticket=payload+"."+B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),Encoding.ASCII.GetBytes(payload)));
        using var client=new RoomConnection {FeedClicks=enabled};using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var results=new List<InputResult>();var predictedSplits=new List<SplitFrame>();client.InputProcessed+=r=>results.Add(r.Clone());client.SplitSubmitted+=r=>predictedSplits.Add(r.Clone());
        async Task Pump(Func<bool> done){var timer=Stopwatch.StartNew();while(!done()){client.Pump();Check(client.Failure==null,"UDP failure: "+client.Failure);Check(timer.ElapsedMilliseconds<5000,"UDP click timeout");await Task.Delay(5);}}
        await client.ConnectAsync("udp://127.0.0.1:"+host.Port,ticket,roomId,1,timeout.Token);await Pump(()=>client.Scene.Ready);
        Check(client.FeedClicksEnabled==enabled,"UDP capability");
        client.Submit(new PlayerCommand {Direction=new V2(1,0)});await Pump(()=>client.LastAcknowledgedControlSequence>0);
        // Split and short click in the same render interval retain both events,
        // but only split enters the local predicted-split ledger.
        client.Submit(new PlayerCommand {Direction=new V2(1,0),Split=true,FeedClick=true,FeedClickDirection=new V2(0,1),FeedClickMilliseconds=100});
        await Pump(()=>results.Count==(enabled?2:1));
        Check(results.All(r=>r.Result=="processed")&&predictedSplits.Count==1,"UDP FIFO/legacy negotiation");
        Check(results[0].SplitActionSeq==1&&(!enabled||results[1].SplitActionSeq==0&&results[1].FeedClickBorn),"UDP click became a split or lost birth");
        if(enabled){await Task.Delay(70);client.Submit(new PlayerCommand {Direction=new V2(1,0),FeedClick=true,FeedClickDirection=new V2(1,0),FeedClickMilliseconds=161});await Pump(()=>results.Count==3);Check(results[2].FeedClickBorn,"UDP second click not born");}
        Console.WriteLine("FEED_CLICK_UDP PASS enabled="+enabled+" callbacks="+results.Count);
    }
    sealed class Probe:IRoomPeer,IDisposable
    {
        public string? CloseReason {get;private set;}
        public bool Enabled;public RoomActor Actor=null!;readonly ConcurrentQueue<Envelope> messages=new();public readonly ConcurrentDictionary<uint,float> Snapshots=new();
        public Guid Id{get;}=Guid.NewGuid();public CancellationTokenSource Lifetime{get;}=new();public int MaxPayloadBytes=>IRoomPeer.MaxEnvelopeBytes;public int MaxLatestPayloadBytes=>MaxPayloadBytes;
        public bool SupportsLatestState=>false;public bool SupportsCompactDeltas=>false;public bool SupportsIndependentControls=>true;public bool SupportsFeedClicks=>Enabled;
        public bool Send(byte[] bytes){var m=Envelope.Parser.ParseFrom(bytes);
            if(m.InputResult is {AppliedTick:>0} r&&!Snapshots.ContainsKey(r.InputSeq)){var sim=(MatchSimulation)typeof(RoomActor).GetField("simulation",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(Actor)!;Snapshots.TryAdd(r.InputSeq,sim.Bodies.Where(b=>b.Active&&b.Owner==0).Sum(b=>b.Mass));}
            messages.Enqueue(m);
            if(m.Baseline!=null||m.Delta!=null)Actor.Receive(Id,new Envelope {ProtocolVersion=1,RoomId=m.RoomId,RoomGeneration=m.RoomGeneration,SessionGeneration=m.SessionGeneration,SubscriptionGeneration=m.SubscriptionGeneration,BaselineId=m.BaselineId,Committed=new StateCommitted {StateId=m.Baseline?.StateId??m.Delta.StateId,StateSha256=m.Baseline?.StateSha256??m.Delta.StateSha256}});
            return true;}
        public bool SendLatest(byte[] bytes)=>Send(bytes);public void Stop(string reason){CloseReason=reason;Lifetime.Cancel();}
        public async Task<Envelope> Wait(Func<Envelope,bool> predicate){var watch=Stopwatch.StartNew();while(watch.Elapsed.TotalSeconds<4){while(messages.TryDequeue(out var m))if(predicate(m))return m;await Task.Delay(2);}throw new TimeoutException("Click response missing");}
        public void Dispose()=>Lifetime.Dispose();
    }
}
