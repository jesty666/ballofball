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
using Microsoft.Extensions.Logging;

internal static class ClientRecoveryChecks
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static void Check(bool value,string reason)
    { if(!value) throw new InvalidOperationException(reason); }

    public static async Task Run()
    {
        CheckRoomHeartbeat();
        await CheckCancellation();
        await CheckConsumedTicketFallback();
        Console.WriteLine("CLIENT_RECOVERY_CHECKS PASS silent_room_timeout heartbeat_keeps_idle_alive wrong_session_timeout ended_disposed_no_timeout cancellation_no_ticket consumed_udp_ticket_fresh_ws");
    }

    private static void Enqueue(RoomConnection connection,Envelope message) =>
        typeof(RoomConnection).GetMethod("EnqueueReceived",Private)!.Invoke(connection,[message,message.CalculateSize()]);
    private static void Age(RoomConnection connection,int seconds) =>
        typeof(RoomConnection).GetField("lastRoomActivityAt",Private)!.SetValue(connection,
            Stopwatch.GetTimestamp()-seconds*Stopwatch.Frequency);

    private static void CheckRoomHeartbeat()
    {
        using var active=new RoomConnection(); Enqueue(active,Baseline()); active.Pump();
        uint state=active.Scene.StateId;
        // A spectator or player in settings sends no input. Unchanged scenes
        // remain healthy as long as the authority's room heartbeat is arriving.
        for(uint i=1;i<=6;i++)
        {
            Age(active,RoomConnection.RoomHeartbeatTimeoutSeconds-1);
            var heartbeat=Header(); heartbeat.Heartbeat=new Heartbeat { ProbeId=i };
            Enqueue(active,heartbeat); active.Pump();
            Check(active.Failure==null&&active.Scene.StateId==state,"Idle heartbeat did not preserve a healthy room");
        }
        Age(active,RoomConnection.RoomHeartbeatTimeoutSeconds+1); active.Pump();
        Check(active.Failure=="room_heartbeat_timeout","Silent spectator/settings room did not fail for reconnection");

        using var stale=new RoomConnection(); Enqueue(stale,Baseline()); stale.Pump();
        Age(stale,RoomConnection.RoomHeartbeatTimeoutSeconds+1);
        var old=Header(); old.SessionGeneration=2; old.Heartbeat=new Heartbeat { ProbeId=9 };
        Enqueue(stale,old); stale.Pump();
        Check(stale.Failure=="room_heartbeat_timeout","A different session's heartbeat renewed current room activity");

        using var ended=new RoomConnection(); Enqueue(ended,Baseline()); ended.Pump();
        int endedEvents=0; ended.MatchEnded+=_=>endedEvents++;
        var terminal=Header(); terminal.Ended=new RoomEnded { Reason="fixture_end" };
        Enqueue(ended,terminal); ended.Pump(); Age(ended,RoomConnection.RoomHeartbeatTimeoutSeconds+1); ended.Pump();
        Check(endedEvents==1&&ended.Failure==null,"Finished match was misclassified as an interrupted room");

        using var disposed=new RoomConnection(); Enqueue(disposed,Baseline()); disposed.Pump();
        disposed.Dispose(); Age(disposed,RoomConnection.RoomHeartbeatTimeoutSeconds+1); disposed.Pump();
        Check(disposed.Failure==null,"Background disposal reported a liveness failure");
    }

    private static async Task CheckCancellation()
    {
        using var silentUdp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        int newTickets=0, fallbackConnections=0;
        using var stop=new CancellationTokenSource(100);
        try
        {
            await RoomConnector.ConnectAsync(new RoomConnectionTicket { RoomId="CANCEL",RoomGeneration=1,Ticket="original",
                UdpEndpoint=$"udp://127.0.0.1:{((IPEndPoint)silentUdp.Client.LocalEndPoint!).Port}",Endpoint="ws://127.0.0.1:1" },
                _=> { newTickets++; throw new InvalidOperationException("Cancellation issued a fallback ticket"); },
                udp=> { if(!udp) fallbackConnections++; return new RoomConnection(); },stop.Token);
            throw new InvalidOperationException("Canceled UDP connection unexpectedly completed");
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        Check(newTickets==0&&fallbackConnections==0,"Canceled room join entered transport fallback");
    }

    private static async Task CheckConsumedTicketFallback()
    {
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        await using var registry=new RoomRegistry(logs);
        var room=registry.Provision(new RoomSpec("FALLBACK","FALLBACK",1,"free",1,0,1000,
            [new MemberSpec("fallback",0,"Fallback")]));
        string key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)); var admission=new Admission(key);
        string oldTicket=Sign(key,"original"),newTicket=Sign(key,"replacement");
        using var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var originalPeer=new DroppedPeer();
        using var reservation=new TcpListener(IPAddress.Loopback,0); reservation.Start();
        int port=((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        using var listener=new HttpListener(); listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var consume=Task.Run(async()=>
        {
            var bytes=(await udp.ReceiveAsync(deadline.Token)).Buffer;
            Check(DatagramProtocol.TryDecode(bytes,out var packet),"UDP fixture handshake did not decode");
            var hello=Envelope.Parser.ParseFrom(packet.Payload);
            Check(hello.Hello?.Ticket==oldTicket,"UDP attempt used the wrong initial ticket");
            Check(await room.AttachAsync(originalPeer,admission.Verify(oldTicket),deadline.Token),"UDP fixture failed to consume admission");
            // Admission succeeded, but every downlink packet including the
            // handshake ACK is lost. The listening UDP socket stays open.
        },deadline.Token);
        var accept=listener.GetContextAsync();
        int newTickets=0;
        var connecting=RoomConnector.ConnectAsync(new RoomConnectionTicket { RoomId="FALLBACK",RoomGeneration=1,
            Ticket=oldTicket,UdpEndpoint=$"udp://127.0.0.1:{((IPEndPoint)udp.Client.LocalEndPoint!).Port}",Endpoint=$"ws://127.0.0.1:{port}/" },
            async token=>
            {
                await consume.WaitAsync(token);
                using var reused=new DroppedPeer();
                Check(!await room.AttachAsync(reused,admission.Verify(oldTicket),token),"Fixture did not actually consume its one-use ticket");
                newTickets++;
                return new RoomConnectionTicket { RoomId="FALLBACK",RoomGeneration=1,Ticket=newTicket,Endpoint=$"ws://127.0.0.1:{port}/" };
            },_=>new RoomConnection(),deadline.Token);
        var context=await accept.WaitAsync(deadline.Token);
        var upgraded=await context.AcceptWebSocketAsync(null);
        using var socket=upgraded.WebSocket;
        var peer=new Peer(socket);
        var send=Task.CompletedTask;
        try
        {
            var hello=Envelope.Parser.ParseFrom((await peer.ReceiveAsync(deadline.Token))!);
            Check(hello.Hello?.Ticket==newTicket,"WebSocket fallback replayed consumed UDP admission");
            Check(await room.AttachAsync(peer,admission.Verify(hello.Hello!.Ticket),deadline.Token),"Fresh WebSocket ticket was rejected");
            send=peer.RunSendAsync();
            using var connection=await connecting;
            while(!connection.Scene.Ready)
            { connection.Pump(); await Task.Delay(5,deadline.Token); }
            Check(!connection.UsesUdp&&newTickets==1&&connection.Scene.SessionGeneration>=2,
                "Fallback did not establish a fresh reliable room session");
        }
        finally { peer.Stop("fixture_complete"); socket.Abort(); await send; peer.Lifetime.Dispose(); }
    }

    private static string Sign(string key,string id)
    {
        static string Url(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
        string payload=Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { roomId="FALLBACK",roomGeneration=1,
            accountId="fallback",playerSlot=0,role="player",expiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30,ticketId=id })));
        return payload+"."+Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),Encoding.ASCII.GetBytes(payload)));
    }
    private static Envelope Header()=>new() { ProtocolVersion=1,RoomId="HEARTBEAT",RoomGeneration=1,
        SessionGeneration=1,SubscriptionGeneration=1,BaselineId=1 };
    private static Envelope Baseline()
    {
        var simulation=new MatchSimulation(new MatchConfig(GameMode.Free,players:1,foodCount:0));
        var spec=new RoomSpec("HEARTBEAT","HEARTBEAT",1,"free",1,0,100,[new MemberSpec("idle",0,"Idle")]);
        var snapshot=SceneReplication.Capture(SceneReplication.CaptureWorld(simulation,spec),0,null);
        var message=Header(); message.Baseline=SceneReplication.Baseline(snapshot,simulation,-1,1); return message;
    }
    private sealed class DroppedPeer:IRoomPeer,IDisposable
    {
        public Guid Id { get; }=Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; }=new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes=>IRoomPeer.MaxEnvelopeBytes;
        public bool SupportsLatestState=>false;
        public bool SupportsCompactDeltas=>true;
        public int MaxLatestPayloadBytes=>MaxPayloadBytes;
        public bool Send(byte[] bytes)=>true;
        public bool SendLatest(byte[] bytes)=>true;
        public void Stop(string reason) { CloseReason=reason; Lifetime.Cancel(); }
        public void Dispose()=>Lifetime.Dispose();
    }
}
