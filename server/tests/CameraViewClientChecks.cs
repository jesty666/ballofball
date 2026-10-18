using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

// Actual independent-control websocket and UDP bytes. This verifies the
// transport/camera cache contract, not Unity camera framing or phone pixels.
public static class CameraViewClientChecks
{
    public static async Task Run()
    {
        await WebSocketWire();
        await UdpWire();
        Console.WriteLine("CAMERA_VIEW_CLIENT_CHECKS PASS real_ws real_udp floor_ceil clipped_world finite_nonempty " +
            "before_ready_omitted queued_detached same_seq_retry_immutable latest_control_coalescing no_action_sequence_change");
    }
    private static void Check(bool value,string message) { if(!value)throw new InvalidOperationException(message); }
    private static bool Same(ViewRect? a,ViewRect? b)=>a is null?b is null:a.Equals(b);
    private static ViewRect Rect(int minx,int miny,int maxx,int maxy)=>new() {MinX=minx,MinY=miny,MaxX=maxx,MaxY=maxy};
    private static readonly ViewRect A=Rect(1024,2048,3073,4097);
    private static readonly ViewRect B=Rect(10240,20480,30720,40960);
    private static readonly ViewRect C=Rect(20480,30720,40960,51200);
    private static readonly BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;

    private static async Task Exercise(RoomConnection client,Func<ControlFrame[]> controls,
        Func<Func<bool>,string,Task> until,bool retries)
    {
        uint actionBefore=client.LastSubmittedInputSequence;
        // This was set before baseline readiness; the first real control must
        // remain absent, not synthesize a server-owned Scene.View rectangle.
        client.Submit(new PlayerCommand {Direction=new V2(1,0)});
        uint initial=client.LastSubmittedControlSequence;
        await until(()=>controls().Any(c=>c.ControlSeq==initial),"initial camera omission");
        Check(controls().Where(c=>c.ControlSeq==initial).All(c=>c.CameraView is null),"Pre-ready camera leaked onto control wire");
        var sendLock=(SemaphoreSlim)typeof(RoomConnection).GetField("sendLock",Private)!.GetValue(client)!;
        uint first;
        await sendLock.WaitAsync();
        try
        {
            uint seq=client.LastSubmittedControlSequence;
            client.SetCameraView(1.0001f,2.0002f,3.0003f,4.0004f);
            Check(client.LastSubmittedControlSequence==seq,"Camera update allocated a control sequence");
            client.Submit(new PlayerCommand {Direction=new V2(0,1)});first=client.LastSubmittedControlSequence;
            client.SetCameraView(10,20,30,40);
        }
        finally {sendLock.Release();}
        await until(()=>controls().Any(c=>c.ControlSeq==first),"detached queued camera");
        Check(controls().Where(c=>c.ControlSeq==first).All(c=>Same(c.CameraView,A)),"Later setter rewrote a queued camera or nonconservative quantization");
        if(retries)
        {
            await until(()=>controls().Count(c=>c.ControlSeq==first)>=2,"same-sequence retry");
            Check(controls().Where(c=>c.ControlSeq==first).All(c=>Same(c.CameraView,A)),"Control retry acquired a later camera value");
        }
        uint final;
        await sendLock.WaitAsync();
        try
        {
            client.Submit(new PlayerCommand {Direction=new V2(1,0)}); // B
            client.SetCameraView(20,30,40,50);
            client.Submit(new PlayerCommand {Direction=new V2(-1,0)});final=client.LastSubmittedControlSequence; // C
            client.SetCameraView(100,110,120,130); // no control; cannot alter C
        }
        finally {sendLock.Release();}
        await until(()=>controls().Any(c=>c.ControlSeq==final),"latest coalesced camera control");
        Check(controls().Where(c=>c.ControlSeq==final).All(c=>Same(c.CameraView,C)&&c.DirectionX<0),"Latest control lost its matching camera snapshot");
        Check(controls().Where(c=>c.ControlSeq==final-1).All(c=>Same(c.CameraView,B)),"Earlier control acquired the coalesced control's camera");
        // Protobuf exposure is detached too: a consumer cannot change a later
        // retry's cached latestControl through ControlSubmitted's event clone.
        client.ControlSubmitted+=c=> {if(c.CameraView is not null)c.CameraView.MaxX=1;};
        async Task Expect(float x0,float y0,float x1,float y1,ViewRect? expected,string label)
        {
            client.SetCameraView(x0,y0,x1,y1);client.Submit(new PlayerCommand());
            uint seq=client.LastSubmittedControlSequence;
            await until(()=>controls().Any(c=>c.ControlSeq==seq),label);
            Check(controls().Where(c=>c.ControlSeq==seq).All(c=>Same(c.CameraView,expected)),label+" was incorrect on real wire");
        }
        await Expect(-20,-30,300,400,Rect(0,0,256000,256000),"world clipping");
        await Expect(-float.MaxValue,-float.MaxValue,float.MaxValue,float.MaxValue,Rect(0,0,256000,256000),"finite overflow-safe clipping");
        await Expect(float.NaN,0,10,10,null,"NaN omission");
        await Expect(0,0,float.PositiveInfinity,10,null,"Infinity omission");
        await Expect(3,0,3,10,null,"empty omission");
        await Expect(10,0,3,10,null,"inverted omission");
        await Expect(-20,-20,-10,-10,null,"outside-world omission");
        Check(client.LastSubmittedInputSequence==actionBefore&&client.PendingSplitActionCount==0,
            "Camera-only/control updates created a split action or changed independent action sequences");
        CameraCacheAllocation(client);
    }

    private static void CameraCacheAllocation(RoomConnection client)
    {
        // A real ready connection, changing camera values on every render.
        // Receive workers cannot contribute to this thread's allocation count.
        for(int i=0;i<1000;i++) client.SetCameraView(i%100,.25f,i%100+10.5f,20.75f);
        uint sequence=client.LastSubmittedControlSequence;
        long before=GC.GetAllocatedBytesForCurrentThread();
        const int updates=100000;
        for(int i=0;i<updates;i++) client.SetCameraView(i%100,.25f,i%100+10.5f,20.75f);
        long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        Check(client.LastSubmittedControlSequence==sequence,"Camera cache measurement emitted gameplay controls");
        Console.WriteLine("CAMERA_CACHE_ALLOCATION updates="+updates+" allocated_bytes="+allocated);
        Check(allocated==0,"Render-time camera cache allocated managed objects");
    }

    private static async Task WebSocketWire()
    {
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o=>o.Listen(IPAddress.Loopback,0));
        await using var app=builder.Build();app.UseWebSockets();
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var accepted=new TaskCompletionSource<WebSocket>(TaskCreationOptions.RunContinuationsAsynchronously);
        var incoming=new ConcurrentQueue<Envelope>();Exception? receiveError=null;
        app.Run(async context=>
        {
            using var ws=await context.WebSockets.AcceptWebSocketAsync();accepted.TrySetResult(ws);
            try
            {
                var buffer=new byte[65536];using var stream=new MemoryStream();
                while(!stop.IsCancellationRequested)
                {
                    stream.SetLength(0);WebSocketReceiveResult part;
                    do {part=await ws.ReceiveAsync(new ArraySegment<byte>(buffer),stop.Token);
                        if(part.MessageType==WebSocketMessageType.Close)return;stream.Write(buffer,0,part.Count);}while(!part.EndOfMessage);
                    incoming.Enqueue(Envelope.Parser.ParseFrom(stream.ToArray()));
                }
            }
            catch(Exception e) when(e is OperationCanceledException or WebSocketException or ObjectDisposedException) { }
            catch(Exception e) {receiveError=e;}
        });
        await app.StartAsync(stop.Token);
        using var client=new RoomConnection();
        client.SetCameraView(1,2,3,4); // deliberately before baseline
        string endpoint=new UriBuilder(app.Urls.Single()) {Scheme="ws",Path="/camera-view"}.Uri.AbsoluteUri;
        await client.ConnectAsync(endpoint,"isolated-camera-view-fixture","CAMERA-VIEW-WS",1,stop.Token);
        var socket=await accepted.Task.WaitAsync(stop.Token);
        async Task Until(Func<bool> condition,string label)
        {
            var watch=Stopwatch.StartNew();
            while(!condition()) {client.Pump();if(receiveError is not null)throw receiveError;
                Check(client.Failure is null,label+": "+client.Failure);
                if(watch.ElapsedMilliseconds>4000)throw new TimeoutException(label);await Task.Delay(2,stop.Token);}
        }
        var sim=new MatchSimulation(new MatchConfig(GameMode.Free,players:1,foodCount:0,playerStartMass:1000));
        var spec=new RoomSpec("CAMERA-VIEW-WS","CAMERA-VIEW-WS",1,"free",1,0,1000,[new MemberSpec("player",0,"Player")]);
        var view=SceneReplication.Capture(sim,spec,0,null);
        var baseline=SceneReplication.Baseline(view,sim,0,1);baseline.IndependentControls=true;
        var initial=new Envelope {ProtocolVersion=1,RoomId=spec.RoomId,RoomGeneration=1,SessionGeneration=1,
            SubscriptionGeneration=1,BaselineId=1,ServerTick=(uint)sim.Tick,Baseline=baseline};
        await socket.SendAsync(new ArraySegment<byte>(initial.ToByteArray()),WebSocketMessageType.Binary,true,stop.Token);
        await Until(()=>client.Scene.Ready&&incoming.Any(e=>e.Committed is not null),"real WS initial commit");
        await Exercise(client,()=>incoming.Where(e=>e.Control is not null).Select(e=>e.Control).ToArray(),Until,true);
        client.Dispose();stop.Cancel();socket.Abort();await app.StopAsync();
    }

    private static async Task UdpWire()
    {
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Error));
        await using var registry=new RoomRegistry(logs);string key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var host=new UdpRoomHost(0,registry,new Admission(key),logs.CreateLogger("camera-view-client"),bindAddress:IPAddress.Loopback);
        string room="CAMERA-VIEW-UDP-"+Guid.NewGuid().ToString("N");
        registry.Provision(new RoomSpec(room,room,1,"free",1,0,1000,[new MemberSpec("player",0,"Player")]));
        using var relay=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var target=new IPEndPoint(IPAddress.Loopback,host.Port);IPEndPoint? remote=null;
        var controls=new ConcurrentQueue<ControlFrame>();
        var forwarding=Task.Run(async()=>
        {
            try
            {
                while(!stop.IsCancellationRequested)
                {
                    var packet=await relay.ReceiveAsync(stop.Token);
                    if(packet.RemoteEndPoint.Equals(target)) {if(remote is not null)await relay.SendAsync(packet.Buffer,remote,stop.Token);}
                    else
                    {
                        remote=packet.RemoteEndPoint;
                        if(DatagramProtocol.TryDecode(packet.Buffer,out var decoded)&&
                            (decoded.Flags&DatagramProtocol.FlagUnreliable)!=0)
                        {
                            var e=Envelope.Parser.ParseFrom(decoded.Payload);
                            if(e.Control is not null)controls.Enqueue(e.Control);
                        }
                        await relay.SendAsync(packet.Buffer,target,stop.Token);
                    }
                }
            }
            catch(Exception e) when(e is OperationCanceledException or ObjectDisposedException) { }
        });
        using var client=new RoomConnection();client.SetCameraView(1,2,3,4);
        string ticket=Ticket(key,room);
        await client.ConnectAsync("udp://127.0.0.1:"+((IPEndPoint)relay.Client.LocalEndPoint!).Port,ticket,room,1,stop.Token);
        async Task Until(Func<bool> condition,string label)
        {
            var watch=Stopwatch.StartNew();
            while(!condition()) {client.Pump();Check(client.Failure is null,label+": "+client.Failure);
                if(forwarding.IsFaulted)await forwarding;
                if(watch.ElapsedMilliseconds>4000)throw new TimeoutException(label);await Task.Delay(2,stop.Token);}
        }
        try {await Until(()=>client.Scene.Ready&&client.IndependentControlsEnabled,"real UDP initial baseline");
            await Exercise(client,()=>controls.ToArray(),Until,false);}
        finally {client.Dispose();stop.Cancel();relay.Dispose();await forwarding;}
    }
    private static string Ticket(string key,string room)
    {
        static string B64(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
        string payload=B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {roomId=room,roomGeneration=1,accountId="player",playerSlot=0,
            role="player",expiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30,ticketId=Guid.NewGuid().ToString("N")})));
        return payload+"."+B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),Encoding.ASCII.GetBytes(payload)));
    }
}
