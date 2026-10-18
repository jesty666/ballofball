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

internal static class ClientIpv6Checks
{
    private static void Check(bool value,string message)
    { if(!value) throw new InvalidOperationException(message); }

    public static async Task Run()
    {
        Check(Socket.OSSupportsIPv6,"This IPv6 verification requires IPv6 sockets");
        await CheckUdp(IPAddress.IPv6Loopback,"[::1]","IPV6",trafficClass:184);
        await CheckUdp(IPAddress.Loopback,"127.0.0.1","IPV4");
        await CheckUdp(IPAddress.Loopback,"[::ffff:127.0.0.1]","MAPPED");
        var addresses=await Dns.GetHostAddressesAsync("localhost");
        var first=addresses.First(address=>address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6);
        if(first.IsIPv4MappedToIPv6) first=first.MapToIPv4();
        await CheckUdp(first,"localhost","DNS");
        await CheckIpv6Cancellation();
        await CheckIpv6WebSocket();
        Console.WriteLine("CLIENT_IPV6_CHECKS PASS ipv6_literal_udp_baseline_movement ipv4_preserved mapped_ipv4 localhost_dns cancelled_no_fallback ipv6_ws_uri");
    }

    private static async Task CheckUdp(IPAddress bind,string host,string roomId,int trafficClass=0)
    {
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        await using var registry=new RoomRegistry(logs);
        var spec=new RoomSpec(roomId,roomId,1,"free",1,0,1000,[new MemberSpec("ipv6",0,"IPv6")]);
        registry.Provision(spec);
        string key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var server=new UdpRoomHost(0,registry,new Admission(key),logs.CreateLogger("client-ipv6"),bindAddress:bind);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int fallbacks=0;
        using var client=await RoomConnector.ConnectAsync(new RoomConnectionTicket { RoomId=roomId,RoomGeneration=1,
            Ticket=Sign(key,roomId),UdpEndpoint=$"udp://{host}:{server.Port}/rooms/{roomId}",Endpoint="ws://127.0.0.1:1" },
            _=> { fallbacks++; throw new InvalidOperationException("Working UDP entered reliable fallback"); },
            _=>new RoomConnection { UdpTrafficClass=trafficClass,TimedDatagrams=true },timeout.Token);
        await Until(client,()=>client.Scene.Ready,timeout.Token);
        Check(client.IndependentControlsEnabled,"Address fixture did not negotiate independent controls: "+roomId);
        float before=client.Scene.Bodies[0].Position.X;
        var processedControls=new HashSet<uint>();
        uint movementControl=0;
        client.ControlSubmitted+=control=> { if(movementControl==0&&control.Steering==SteeringIntent.SetDirection&&
            control.DirectionX==32767&&control.DirectionY==0&&!control.FeedHeld) movementControl=control.ControlSeq; };
        client.ControlProcessed+=result=> { if(result.Result=="processed") processedControls.Add(result.ControlSeq); };
        client.Submit(new PlayerCommand { Direction=new V2(1,0) });
        await Until(client,()=>movementControl>0&&processedControls.Contains(movementControl)&&client.Scene.Bodies[0].Position.X>before+.001f,timeout.Token);
        Check(client.LastAcknowledgedControlSequence>=movementControl&&client.LastSubmittedInputSequence==0&&
            client.LastAcknowledgedInputSequence==0,"Address movement entered the split sequence: "+roomId);
        var socket=(UdpClient)typeof(RoomConnection).GetField("udpSocket",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(client)!;
        Check(client.UsesUdp&&fallbacks==0&&socket.Client.AddressFamily==bind.AddressFamily,
            "Client selected the wrong IP family or did not use UDP: "+roomId);
        Check(client.Scene.RoomId==roomId&&client.Scene.ControlledSlot==0&&client.Scene.StateId>1,
            "IP family change failed to preserve the authority/session lifecycle");
        Console.WriteLine($"CLIENT_IP_ADDRESS_CHECK PASS {roomId} family={socket.Client.AddressFamily} movement={client.Scene.Bodies[0].Position.X-before:F4}");
    }

    private static async Task CheckIpv6Cancellation()
    {
        using var silent=new UdpClient(new IPEndPoint(IPAddress.IPv6Loopback,0));
        using var stop=new CancellationTokenSource(100);
        int newTickets=0,fallbacks=0;
        try
        {
            await RoomConnector.ConnectAsync(new RoomConnectionTicket { RoomId="CANCEL-IPV6",RoomGeneration=1,Ticket="unused",
                UdpEndpoint=$"udp://[::1]:{((IPEndPoint)silent.Client.LocalEndPoint!).Port}",Endpoint="ws://[::1]:1" },
                _=> { newTickets++; throw new InvalidOperationException("Canceled IPv6 join requested a new ticket"); },
                udp=> { if(!udp) fallbacks++; return new RoomConnection(); },stop.Token);
            throw new InvalidOperationException("Canceled IPv6 handshake completed successfully");
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        Check(newTickets==0&&fallbacks==0,"Canceled IPv6 join entered reliable fallback");
    }

    private static async Task CheckIpv6WebSocket()
    {
        // HttpListener's managed prefix parser rejects IPv6 brackets on macOS;
        // Kestrel exercises the same IPv6 listener used by the room service.
        var builder=WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options=>options.Listen(IPAddress.IPv6Loopback,0));
        await using var listener=builder.Build(); listener.UseWebSockets();
        var accepted=new TaskCompletionSource<WebSocket>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestHost=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listener.Run(async context=> {
            requestHost.TrySetResult(context.Request.Headers.Host.ToString());
            using var upgraded=await context.WebSockets.AcceptWebSocketAsync();
            accepted.TrySetResult(upgraded);
            await release.Task;
        });
        await listener.StartAsync();
        var endpoint=new UriBuilder(listener.Urls.Single()) { Scheme="ws",Path="/rooms/IPV6-WS" }.Uri.AbsoluteUri;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int newTickets=0;
        var connect=RoomConnector.ConnectAsync(new RoomConnectionTicket { RoomId="IPV6-WS",RoomGeneration=1,Ticket="ipv6-ws",
            Endpoint=endpoint },
            _=> { newTickets++; throw new InvalidOperationException("Direct IPv6 WebSocket requested a fallback ticket"); },
            _=>new RoomConnection(),timeout.Token);
        try
        {
            Check(await requestHost.Task.WaitAsync(timeout.Token)==new Uri(endpoint).Authority,
                "IPv6 WebSocket Host header did not preserve bracketed authority");
            var socket=await accepted.Task.WaitAsync(timeout.Token);
            using var client=await connect;
            var bytes=new byte[8192];
            var received=await socket.ReceiveAsync(bytes,timeout.Token);
            var hello=Envelope.Parser.ParseFrom(bytes,0,received.Count);
            Check(hello.Hello?.Ticket=="ipv6-ws"&&!client.UsesUdp&&newTickets==0,"IPv6 WebSocket URL/hello was not preserved");
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Free,players:1,foodCount:0));
            var spec=new RoomSpec("IPV6-WS","IPV6-WS",1,"free",1,0,100,[]);
            var snapshot=SceneReplication.Capture(SceneReplication.CaptureWorld(simulation,spec),0,null);
            var baseline=new Envelope { ProtocolVersion=1,RoomId="IPV6-WS",RoomGeneration=1,SessionGeneration=1,
                SubscriptionGeneration=1,BaselineId=1,Baseline=SceneReplication.Baseline(snapshot,simulation,0,1) };
            await socket.SendAsync(baseline.ToByteArray(),WebSocketMessageType.Binary,true,timeout.Token);
            await Until(client,()=>client.Scene.Ready,timeout.Token);
            Check(client.Scene.ControlledSlot==0,"IPv6 WebSocket did not commit its authority baseline");
            socket.Abort();
        }
        finally { release.TrySetResult(); await listener.StopAsync(); }
    }

    private static async Task Until(RoomConnection client,Func<bool> condition,CancellationToken token)
    {
        while(!condition())
        {
            client.Pump();
            Check(client.Failure==null,"IPv6 client failed: "+client.Failure);
            await Task.Delay(5,token);
        }
    }
    private static string Sign(string key,string room)
    {
        static string Url(byte[] value)=>Convert.ToBase64String(value).TrimEnd('=').Replace('+','-').Replace('/','_');
        string payload=Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { roomId=room,roomGeneration=1,
            accountId="ipv6",playerSlot=0,role="player",expiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30,ticketId=Guid.NewGuid().ToString("N") })));
        return payload+"."+Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),Encoding.ASCII.GetBytes(payload)));
    }
}
