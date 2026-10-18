using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

// Actual RoomConnection/UDP lease recovery plus shared presentation/physics
// checks. This does not validate Unity renderer submission or phone smoothness.
public static class OwnedActionRecoveryChecks
{
    public static async Task Run()
    {
        ClosedFeedDoesNotChangeMass();
        ActionBridgeCanBeUsedAgainAfterSettling();
        await ActualClientRenewsExpiredHold();
        Console.WriteLine("OWNED_ACTION_RECOVERY_CHECKS PASS actual_udp_actor_lease_closed_rekey fresh_stream_restored " +
            "closed_old_control_no_phantom_mass newer_hold_still_predicts stale_false_no_cancel two_bridges_after_settle canonical_unchanged");
    }

    private sealed class World
    {
        public readonly MatchSimulation Source;
        public readonly RoomSpec Spec;
        public World(float mass=400,bool moving=true)
        {
            Source=new MatchSimulation(new MatchConfig(GameMode.Free,seed:4417,duration:120,players:1,foodCount:0,
                playerStartMass:mass,uniformStartMass:true));
            Source.SetHumanControlled(0,true);var cp=Source.CaptureCheckpoint();cp.Tick=100;Array.Clear(cp.VirusActive);
            cp.Bodies[0].Position=cp.Bodies[0].Previous=new V2(125,125);
            cp.Bodies[0].Velocity=cp.Bodies[0].LastVelocity=moving?new V2(7,0):default;
            cp.Bodies[0].Impulse=cp.Bodies[0].Steering=default;cp.Bodies[0].MergeAt=1000;
            cp.Directions[0]=moving?new V2(1,0):default;
            Source.RestoreCheckpoint(cp);
            string id="OWNED-ACTION-RECOVERY-"+Guid.NewGuid().ToString("N");
            Spec=new RoomSpec(id,id,1,"free",1,0,mass,[new MemberSpec("owner",0,"Owner")],true,4417);
        }
        public ReplicatedScene Scene(uint stream=0,bool held=false,uint next=0,uint control=0)
        {
            var journal=new ActionBirthState {SpawnVersion=(uint)Source.SpawnVersions[0],ReceiptFloor=1,
                FeedStreamSeq=stream,FeedHeld=held,NextEmissionOrdinal=next};
            var owned=new OwnedPredictionState {Physics=ByteString.CopyFrom(Source.CaptureOwnedState(0).Encode()),
                ProcessedControlSeq=control,ActionBirths=journal};
            var view=SceneReplication.Capture(Source,Spec,0,null,owned);
            var e=new Envelope {ProtocolVersion=1,RoomId=Spec.RoomId,RoomGeneration=1,SessionGeneration=1,
                SubscriptionGeneration=1,BaselineId=1,ServerTick=(uint)Source.Tick,
                Baseline=SceneReplication.Baseline(view,Source,0,1)};
            e.Baseline.IndependentControls=true;
            var result=new ReplicatedScene();result.Apply(Envelope.Parser.ParseFrom(e.ToByteArray()));return result;
        }
        public void Step() {Array.Clear(Source.VirusActive);Source.Step([new PlayerCommand()]);}
    }
    private static ControlFrame Hold(uint sequence,uint stream) => new() {ControlSeq=sequence,Steering=SteeringIntent.SetDirection,
        DirectionX=32767,FeedHeld=true,FeedStreamSeq=stream};

    private static void ClosedFeedDoesNotChangeMass()
    {
        var world=new World();var closed=world.Scene(stream:1,held:false,next:1,control:1);
        byte[] canonical=closed.OwnedState.Encode();var p=new NetworkOwnedPrediction();p.Capture(closed,100,0);
        p.Submit(Hold(2,1),100);p.Advance(100.04);
        var expected=new OwnedPredictionSimulation();expected.Install(closed.OwnedState);
        Check(expected.Step(new PlayerCommand {Direction=new V2(1,0)},101),"Reference motion step refused");
        Check(p.TryBodySample(0,out var body)&&body.Mass==expected.GetBody(0).Mass&&
            (body.Position-expected.GetBody(0).Position).Length<.001f&&p.PredictedActionFeedCount==0,
            "Closed old hold created an invisible spore but still removed parent mass or changed movement");
        Check(canonical.SequenceEqual(closed.OwnedState.Encode()),"Closed hold prediction changed canonical physics");
        // A strictly newer local stream remains a valid pending press even
        // while the latest server image still describes the old closed hold.
        p.Submit(Hold(3,2),100.041);p.Advance(100.08);
        Check(p.TryBodySample(0,out var fresh)&&fresh.Mass<body.Mass&&p.PredictedActionFeedCount>0,
            "Closing an expired stream also blocked an actually new local hold");

        var pendingWorld=new World();var initial=pendingWorld.Scene();var pending=new NetworkOwnedPrediction();
        pending.Capture(initial,100,0);pending.Submit(Hold(1,1),100.001);
        pending.Capture(pendingWorld.Scene(),100.002,0);pending.Advance(100.04);
        Check(pending.PredictedActionFeedCount>0&&pending.TryBodySample(0,out var pendingBody)&&pendingBody.Mass<initial.Bodies[0].Mass,
            "An old never-held server journal cancelled a local hold before it could execute");
    }

    private static void ActionBridgeCanBeUsedAgainAfterSettling()
    {
        var world=new World(mass:1000,moving:false);var p=new NetworkOwnedPrediction();var initial=world.Scene();
        p.Capture(initial,100,0);p.Advance(100);
        Check(p.TryBodySample(0,out var first)&&p.BridgeFromRendered(0,first.Generation,first.Position+new V2(3.5f,0)),
            "First valid action bridge was rejected");
        // Keep real new authority flowing while the stationary .5wu/s visual
        // correction settles. No private correction arrays are manipulated.
        ReplicatedScene current=initial;
        for(int i=1;i<=200;i++)
        {
            world.Step();current=world.Scene();double now=100+i*.04;
            p.Capture(current,now,0);p.Advance(now);
        }
        Check(p.TryBodySample(0,out var settled)&&(settled.Position-current.Bodies[0].Position).Length<.05f,
            "Actual action correction did not settle before the second bridge test");
        byte[] canonical=current.OwnedState.Encode();V2 previous=settled.Position+new V2(1,0);
        Check(p.BridgeFromRendered(0,settled.Generation,previous)&&p.TryBodySample(0,out var bridged)&&
            (bridged.Position-previous).Length<.00002f,"Second legal action bridge reused a stale non-action correction bound");
        Check(!p.BridgeFromRendered(0,settled.Generation,previous+new V2(4.1f,0)),"Action bridge accepted a distant accumulated correction");
        Check(canonical.SequenceEqual(current.OwnedState.Encode()),"Action bridge modified committed owner physics");
    }

    private static async Task ActualClientRenewsExpiredHold()
    {
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Error));
        await using var registry=new RoomRegistry(logs);
        string key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var host=new UdpRoomHost(0,registry,new Admission(key),logs.CreateLogger("owned-lease-recovery"));
        string room="OWNED-LEASE-"+Guid.NewGuid().ToString("N");
        var actor=registry.Provision(new RoomSpec(room,room,1,"free",1,0,1000,[new MemberSpec("player",0,"Player")],false,4417));
        using var client=new RoomConnection {OwnedPrediction=true,ActionBirths=true};
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var submitted=new List<ControlFrame>();bool observedSelectedClosure=false;
        client.ControlSubmitted+=c=>submitted.Add(c.Clone());
        client.SceneCommitted+=(scene,_)=>
        {
            var state=scene.ActionBirths;
            if(state!=null&&state.FeedStreamSeq==1&&!state.FeedHeld&&scene.ProcessedOwnedControlSequence>=1)
                observedSelectedClosure=true;
        };
        await client.ConnectAsync("udp://127.0.0.1:"+host.Port,Ticket(key,room),room,1,timeout.Token);
        await PumpUntil(client,()=>client.Scene.Ready&&client.ActionBirthsEnabled,"initial action baseline");
        client.Submit(new PlayerCommand {Direction=new V2(1,0),Feed=true});
        await PumpUntil(client,()=>client.Scene.ActionBirths is {FeedStreamSeq:1,FeedHeld:true}&&
            client.Scene.ProcessedOwnedControlSequence>=1,"selected initial feed hold");
        Check(submitted.Count>0&&submitted[0].FeedStreamSeq==1,"First held control did not allocate stream one");
        // Age only the real actor's control lease, not its activity/session.
        // The next actual 40ms Step performs the same expiry as a long uplink
        // blackout, while the client continues receiving/committing scenes.
        var sessions=(IDictionary)Field(actor,"sessions")!;
        object session=sessions.Values.Cast<object>().Single();
        session.GetType().GetField("LastControlActivity",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!
            .SetValue(session,Stopwatch.GetTimestamp()-(long)(Stopwatch.Frequency*3.25));
        await PumpUntil(client,()=>observedSelectedClosure&&client.Scene.ActionBirths is {FeedStreamSeq:2,FeedHeld:true},
            "fresh stream after actual server lease closure");
        Check(client.IsConnected&&client.Failure is null&&submitted.Any(c=>c.FeedHeld&&c.FeedStreamSeq==2)&&
            client.LastSubmittedFeedStreamSequence==2,"Continuous local hold reused the closed stream or recursively rekeyed it");
        Check(submitted.Where(c=>c.FeedHeld).All(c=>c.FeedStreamSeq is 1 or 2),"Lease recovery allocated unbounded hold identities");
        Console.WriteLine("OWNED_ACTION_LEASE_RECOVERY actual_udp=true selected_stream=1 expired_lease=true observed_closed=true resumed_stream=2 connected=true");
    }
    private static async Task PumpUntil(RoomConnection client,Func<bool> condition,string label)
    {
        var watch=Stopwatch.StartNew();
        while(!condition())
        {
            client.Pump();if(client.Failure!=null)throw new InvalidOperationException(label+": "+client.Failure);
            if(watch.ElapsedMilliseconds>5000)throw new TimeoutException(label);
            await Task.Delay(5);
        }
    }
    private static string Ticket(string key,string room)
    {
        static string B64(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
        string payload=B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {roomId=room,roomGeneration=1,accountId="player",playerSlot=0,
            role="player",expiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30,ticketId=Guid.NewGuid().ToString("N")})));
        return payload+"."+B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),Encoding.ASCII.GetBytes(payload)));
    }
    private static object? Field(object value,string name)=>value.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!.GetValue(value);
    private static void Check(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
