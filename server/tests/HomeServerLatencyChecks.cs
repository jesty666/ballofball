using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Ball.Network;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

internal static class HomeServerLatencyChecks
{
    private static void Check(bool value,string message)
    { if(!value)throw new InvalidOperationException(message); }

    public static async Task Run()
    {
        await CheckHost(IPAddress.Loopback,"127.0.0.1");
        if(Socket.OSSupportsIPv6)await CheckHost(IPAddress.IPv6Loopback,"[::1]");
        await CheckReplyIdentityAndClock();
        using var silent=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        string endpoint=$"udp://127.0.0.1:{((IPEndPoint)silent.Client.LocalEndPoint!).Port}";
        using(var stop=new CancellationTokenSource(80))
        {
            var watch=Stopwatch.StartNew();
            try { await ServerLatencyProbe.MeasureAsync(endpoint,stop.Token); throw new InvalidOperationException("Canceled probe returned a sample"); }
            catch(OperationCanceledException)when(stop.IsCancellationRequested) { }
            Check(watch.ElapsedMilliseconds<1000,"Cancel did not release the pending receive promptly");
        }
        try { await ServerLatencyProbe.MeasureAsync(endpoint,CancellationToken.None); throw new InvalidOperationException("Silent UDP returned a fabricated sample"); }
        catch(TimeoutException) { }
        Console.WriteLine("HOME_SERVER_LATENCY_CHECKS PASS real_game_socket_ipv4_ipv6 no_room_admission nonce_and_type_validation receive_clock cancellation timeout_no_http_fallback");
    }

    private static async Task CheckHost(IPAddress bind,string host)
    {
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        await using var registry=new RoomRegistry(logs);
        await using var server=new UdpRoomHost(0,registry,new Admission(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))),
            logs.CreateLogger("home-probe"),bindAddress:bind);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        double result=await ServerLatencyProbe.MeasureAsync($"udp://{host}:{server.Port}",timeout.Token);
        Check(result>=0&&result<1000,"Production UDP listener did not return a bounded sample");
        Check(registry.Status().Length==0&&registry.PendingCreationPermits==0,"Home probe created a room/admission");
        using var raw=new UdpClient(bind.AddressFamily); raw.Connect(bind,server.Port);
        var request=ServerProbeProtocol.CreateRequest();
        await raw.SendAsync(request,timeout.Token);
        var reply=await raw.ReceiveAsync(timeout.Token);
        Check(reply.Buffer.Length==request.Length&&ServerProbeProtocol.MatchesReply(reply.Buffer,request),"Probe amplified/mismatched reply");
        var broken=(byte[])request.Clone();broken[4]++;
        Check(!ServerProbeProtocol.IsRequest(broken)&&!ServerProbeProtocol.IsRequest(reply.Buffer)&&
            !ServerProbeProtocol.IsRequest(request.Concat(new byte[]{0}).ToArray()),"Invalid probe header was accepted");
        Console.WriteLine($"HOME_UDP_GAME_SOCKET {bind.AddressFamily} rtt_ms={result:F3} rooms=0");
    }

    private static async Task CheckReplyIdentityAndClock()
    {
        using var server=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var measuring=ServerLatencyProbe.MeasureAsync($"udp://127.0.0.1:{((IPEndPoint)server.Client.LocalEndPoint!).Port}",stop.Token);
        var received=await server.ReceiveAsync(stop.Token);
        await server.SendAsync(received.Buffer,received.RemoteEndPoint,stop.Token); // Plain reflection must not count.
        var wrong=ServerProbeProtocol.CreateReply(ServerProbeProtocol.CreateRequest());
        await server.SendAsync(wrong,received.RemoteEndPoint,stop.Token);
        await Task.Delay(80,stop.Token);
        Check(!measuring.IsCompleted,"Request reflection/wrong nonce became a latency sample");
        await server.SendAsync(ServerProbeProtocol.CreateReply(received.Buffer),received.RemoteEndPoint,stop.Token);
        await Task.Delay(250,stop.Token); // Simulate delayed UI consumption.
        double measured=await measuring;
        Check(measured>=70&&measured<250,$"UI wait leaked into UDP measurement: {measured:F2}");
    }
}
