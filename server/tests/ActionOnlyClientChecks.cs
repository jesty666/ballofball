using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

internal static class ActionOnlyClientChecks
{
    public static async Task Run()
    {
        await CheckUdp(false);
        await CheckUdp(true);
        Console.WriteLine("ACTION_ONLY_CLIENT_CHECKS PASS real_udp action_fifo split_direction_snapshot click_direction_snapshot retained_steering retained_held no_control_sequence legacy_fallback");
    }

    private static async Task CheckUdp(bool legacy)
    {
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        await using var registry=new RoomRegistry(logs);
        string key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var host=new UdpRoomHost(0,registry,new Admission(key),logs.CreateLogger("action-only-client"));
        string roomId=legacy?"ACTION-ONLY-LEGACY":"ACTION-ONLY-MODERN";
        registry.Provision(new RoomSpec(roomId,roomId,1,"free",1,0,4000,[new MemberSpec("player",0,"Player")],false,4364));
        using var client=new RoomConnection {IndependentControls=!legacy};
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var controls=new List<ControlFrame>();
        var submitted=new List<InputFrame>();
        var results=new List<InputResult>();
        client.ControlSubmitted+=frame=>controls.Add(frame.Clone());
        client.InputSubmitted+=frame=>submitted.Add(frame.Clone());
        client.InputProcessed+=frame=>results.Add(frame.Clone());
        await client.ConnectAsync("udp://127.0.0.1:"+host.Port,Ticket(key,roomId),roomId,1,timeout.Token);
        await PumpUntil(client,()=>client.Scene.Ready,"initial baseline");
        Check(client.IndependentControlsEnabled==!legacy,"Unexpected control negotiation");

        if(legacy)
        {
            client.SubmitAction(new PlayerCommand {Direction=new V2(0,-1),Split=true,Feed=true});
            await PumpUntil(client,()=>results.Count==1,"legacy combined action");
            Check(client.LastSubmittedControlSequence==0&&submitted.Count==1&&submitted[0].FeedHeld&&
                submitted[0].DirectionY==-32767&&submitted[0].SplitActionSeq==1&&results[0].Result=="processed",
                "Legacy SubmitAction did not preserve combined-input fallback");
            return;
        }

        client.Submit(new PlayerCommand {Direction=new V2(1,0),Feed=true,FastHeldFeed=true});
        await PumpUntil(client,()=>client.LastAcknowledgedControlSequence>0,"initial held steering");
        uint controlSequence=client.LastSubmittedControlSequence;
        int controlCount=controls.Count;
        V2[] expected={new(-.25f,.5f),new(0,1),new(0,-1),new(1,0),new(-1,0),new(0,1),new(0,-1),new(.5f,0)};
        for(int i=0;i<expected.Length;i++)
        {
            // Continuous fields deliberately disagree with the already submitted
            // state. Only the event-specific direction may enter the action lane.
            client.SubmitAction(new PlayerCommand {Direction=new V2(0,-.5f),Feed=false,
                Split=i!=1,HasSplitDirection=i!=1,SplitDirection=expected[i],
                FeedClick=i==1,FeedClickDirection=expected[i],FeedClickMilliseconds=i==1?100:0});
            Check(client.LastSubmittedControlSequence==controlSequence&&controls.Count==controlCount,
                "Submitting an action created a continuous control");
        }
        Check(client.InFlightInputCount==6&&client.PendingSplitActionCount==2,"Action FIFO did not retain events beyond its in-flight window");
        PlayerCommand retained=PrivateField<PlayerCommand>(client,"latestCommand");
        ControlFrame latest=PrivateField<ControlFrame>(client,"latestControl");
        Check(retained.Direction.X==1&&retained.Direction.Y==0&&retained.Feed&&retained.FastHeldFeed&&
            latest.DirectionX==32767&&latest.DirectionY==0&&latest.FeedHeld&&PrivateField<bool>(client,"queuedFeedHeld"),
            "Action-only submission replaced held or steering state");
        await PumpUntil(client,()=>results.Count==expected.Length,"ordered actions");
        Check(submitted.Count==expected.Length&&results.All(result=>result.Result=="processed")&&
            results.Select(result=>result.InputSeq).SequenceEqual(Enumerable.Range(1,expected.Length).Select(value=>(uint)value)),
            "Actions did not execute once in FIFO order");
        for(int i=0;i<expected.Length;i++)
            Check(submitted[i].DirectionX==(int)(expected[i].X*32767f)&&submitted[i].DirectionY==(int)(expected[i].Y*32767f)&&
                submitted[i].SplitActionSeq==(i==1?0:(uint)i+1)&&results[i].SplitActionSeq==(i==1?0:(uint)i+1),
                "Event direction snapshot or split/click ordering changed at index "+i);
        Check(results[1].FeedClickBorn,"Click action did not reach physical birth handling");
        Check(client.LastSubmittedControlSequence==controlSequence&&controls.Count==controlCount&&
            client.InFlightInputCount==0&&client.PendingSplitActionCount==0,"Action completion changed the control lane or left pending actions");
        await Task.Delay(120);client.Pump();
        Check(results.Count==expected.Length,"A completed reliable action was replayed");
    }

    private static T PrivateField<T>(RoomConnection client,string name)
    { return (T)typeof(RoomConnection).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(client)!; }
    private static void Check(bool condition,string message)
    { if(!condition)throw new InvalidOperationException(message); }
    private static async Task PumpUntil(RoomConnection client,Func<bool> done,string label)
    {
        var timer=Stopwatch.StartNew();
        while(!done())
        {
            client.Pump();
            Check(client.Failure is null,label+": "+client.Failure);
            if(timer.ElapsedMilliseconds>5000)throw new TimeoutException(label);
            await Task.Delay(5);
        }
    }
    private static string Ticket(string key,string roomId)
    {
        static string B64(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
        string payload=B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {roomId,roomGeneration=1,accountId="player",playerSlot=0,
            role="player",expiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60,ticketId=Guid.NewGuid().ToString("N")})));
        return payload+"."+B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),Encoding.ASCII.GetBytes(payload)));
    }
}
