using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class SeparatedClientControlChecks
{
    public static async Task Run()
    {
        await CheckInitialCommitLoss();
        await CheckUdp(false);
        await CheckUdp(true);
        Console.WriteLine("SEPARATED_CLIENT_CONTROL_CHECKS PASS real_client_udp negotiated legacy_fallback initial_commit_loss callback_submit_order six_inflight_pending_actions reliable_first_split_loss latest_stop_before_actions split_fifo_once");
    }

    private static async Task CheckInitialCommitLoss()
    {
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        await using var registry=new RoomRegistry(logs);
        var key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var host=new UdpRoomHost(0,registry,new Admission(key),logs.CreateLogger("initial-control"));
        const string roomId="CLIENT-INITIAL-COMMIT";
        registry.Provision(new RoomSpec(roomId,roomId,1,"free",1,0,4000,[new MemberSpec("player",0,"Player")],false,4364));
        await using var proxy=new SplitLossProxy(host.Port) { HoldFirstCommit=true };
        using var client=new RoomConnection();
        int submitted=0;
        var controls=new List<ControlResult>();
        client.SceneCommitted+=(_,_)=>
        {
            if(client.BaselineCommits==1&&submitted++==0)
                client.Submit(new PlayerCommand { Direction=new V2(1,0),Feed=true });
        };
        client.ControlProcessed+=frame=>controls.Add(frame.Clone());
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await client.ConnectAsync("udp://127.0.0.1:"+proxy.Port,Ticket(key,roomId),roomId,1,timeout.Token);
        await PumpUntil(client,()=>controls.Count>0,"initial control after first commit loss");
        Check(proxy.DroppedCommits>0&&proxy.ControlsBeforeCommitRecovery>0,
            "Fixture did not deliver independent controls before reliable initial commit recovered");
        Check(!proxy.GameplayBeforeFirstCommit,"A SceneCommitted callback sent gameplay before writing the first commit");
        Check(controls.All(frame=>frame.Result=="processed"),"Normal initial UDP reordering rejected a valid control");
        Check(client.LastAcknowledgedControlSequence>0&&client.LastSubmittedInputSequence==0,
            "Initial continuous control entered the split sequence space");
        Console.WriteLine($"SEPARATED_CLIENT_INITIAL_COMMIT PASS withheld_commits={proxy.DroppedCommits} early_controls={proxy.ControlsBeforeCommitRecovery} processed_tick={controls[0].AppliedTick}");
    }

    private static async Task CheckUdp(bool legacy)
    {
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        await using var registry=new RoomRegistry(logs);
        var key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var host=new UdpRoomHost(0,registry,new Admission(key),logs.CreateLogger("separated-client"));
        string roomId=legacy?"CLIENT-LEGACY":"CLIENT-SEPARATE";
        registry.Provision(new RoomSpec(roomId,roomId,1,"free",1,0,4000,[new MemberSpec("player",0,"Player")],false,4364));
        await using var proxy=new SplitLossProxy(host.Port);
        using var client=new RoomConnection { IndependentControls=!legacy };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await client.ConnectAsync("udp://127.0.0.1:"+proxy.Port,Ticket(key,roomId),roomId,1,timeout.Token);
        await PumpUntil(client,()=>client.Scene.Ready,"initial baseline");
        Check(client.IndependentControlsEnabled==!legacy,"Capability was not negotiated exactly");
        if(legacy)
        {
            int processed=0; client.InputProcessed+=_=>processed++;
            client.Submit(new PlayerCommand { Direction=new V2(1,0) });
            await PumpUntil(client,()=>processed>0,"legacy combined input");
            Check(client.LastSubmittedControlSequence==0,"Legacy client sent an independent control");
            return;
        }
        uint movingControl=0,stopControl=0,stopTick=0;
        var controls=new ConcurrentQueue<ControlResult>();
        var actions=new List<InputResult>();
        client.ControlSubmitted+=frame=> { if(frame.Steering==SteeringIntent.Stop) stopControl=frame.ControlSeq; else movingControl=frame.ControlSeq; };
        client.ControlProcessed+=frame=> { controls.Enqueue(frame.Clone()); if(frame.ControlSeq==stopControl&&frame.Result=="processed") stopTick=frame.AppliedTick; };
        client.InputProcessed+=frame=>actions.Add(frame.Clone());
        client.Submit(new PlayerCommand { Direction=new V2(1,0),Feed=true });
        await PumpUntil(client,()=>client.LastAcknowledgedControlSequence>=movingControl&&movingControl!=0,"initial movement control");
        proxy.HoldFirstSplit=true;
        for(int i=0;i<20;i++)
            client.Submit(new PlayerCommand { Direction=i%2==0?new V2(1,0):new V2(0,1),Split=true,Feed=true });
        Check(client.InFlightInputCount==6&&client.PendingSplitActionCount==14,"Fixture did not fill the real action window and pending queue");
        client.Submit(new PlayerCommand());
        await PumpUntil(client,()=>stopTick!=0,"independent Stop while split reliable packet is withheld");
        Check(proxy.DroppedSplits>0,"Fixture never withheld a real reliable split datagram");
        Check(actions.Count==0,"Stop confirmation waited for reliable split recovery");
        Check(client.InFlightInputCount==6&&client.PendingSplitActionCount==14,"Stop entered the action window");
        await PumpUntil(client,()=>actions.Count==20,"all split actions after selective loss",9000);
        Check(actions.All(result=>result.Result=="processed")&&actions.Select(result=>result.InputSeq).SequenceEqual(Enumerable.Range(1,20).Select(value=>(uint)value)),
            "Split FIFO result stream was skipped or duplicated");
        Check(actions[0].AppliedTick>stopTick,"Reliable split loss still blocked newer control execution");
        Check(client.InFlightInputCount==0&&client.PendingSplitActionCount==0&&client.Failure is null,"Action window did not drain cleanly");
        await Task.Delay(150); client.Pump();
        Check(actions.Count==20,"Retransmission replayed a completed split");
        Console.WriteLine($"SEPARATED_CLIENT_UDP_STOP PASS stop_tick={stopTick} first_split_tick={actions[0].AppliedTick} dropped_first_split_packets={proxy.DroppedSplits} results={actions.Count}");
    }

    private static async Task PumpUntil(RoomConnection client,Func<bool> condition,string label,int millis=5000)
    {
        var deadline=Stopwatch.StartNew();
        while(!condition())
        {
            client.Pump();
            if(client.Failure is not null) throw new InvalidOperationException(label+": "+client.Failure);
            if(deadline.ElapsedMilliseconds>millis) throw new TimeoutException(label);
            await Task.Delay(5);
        }
    }
    private static void Check(bool condition,string message) { if(!condition) throw new InvalidOperationException(message); }
    private static string Ticket(string key,string roomId)
    {
        static string B64(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
        var payload=B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { roomId,roomGeneration=1,
            accountId="player",playerSlot=0,role="player",expiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60,ticketId=Guid.NewGuid().ToString("N") })));
        return payload+"."+B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),Encoding.ASCII.GetBytes(payload)));
    }

    private sealed class SplitLossProxy : IAsyncDisposable
    {
        private readonly UdpClient front=new(new IPEndPoint(IPAddress.Loopback,0));
        private readonly UdpClient back=new(new IPEndPoint(IPAddress.Loopback,0));
        private readonly CancellationTokenSource lifetime=new();
        private readonly Task upstream,downstream;
        private IPEndPoint? client;
        private ushort? withheldSequence;
        private ushort? withheldCommitSequence;
        private long releaseAt;
        private long commitReleaseAt;
        private int dropped;
        private int droppedCommits,earlyControls;
        private int gameplayBeforeFirstCommit;
        private bool sawCommit;
        public volatile bool HoldFirstSplit;
        public bool HoldFirstCommit;
        public bool GameplayBeforeFirstCommit=>Volatile.Read(ref gameplayBeforeFirstCommit)!=0;
        public int DroppedSplits=>Volatile.Read(ref dropped);
        public int DroppedCommits=>Volatile.Read(ref droppedCommits);
        public int ControlsBeforeCommitRecovery=>Volatile.Read(ref earlyControls);
        public int Port=>((IPEndPoint)front.Client.LocalEndPoint!).Port;
        public SplitLossProxy(int port)
        { back.Connect(IPAddress.Loopback,port); upstream=Up(); downstream=Down(); }
        private async Task Up()
        {
            try
            {
                while(!lifetime.IsCancellationRequested)
                {
                    UdpReceiveResult packet;
                    try { packet=await front.ReceiveAsync(lifetime.Token); }
                    catch(SocketException error) when(error.SocketErrorCode==SocketError.ConnectionReset) { continue; }
                    Volatile.Write(ref client,packet.RemoteEndPoint);
                    bool drop=false;
                    if(DatagramProtocol.TryDecode(packet.Buffer,out var application)&&application.Payload.Length>0&&
                        (application.Flags&(DatagramProtocol.FlagFragment|DatagramProtocol.FlagAckOnly|DatagramProtocol.FlagHandshake))==0)
                    {
                        var message=Envelope.Parser.ParseFrom(application.Payload);
                        if(message.PayloadCase==Envelope.PayloadOneofCase.Committed)
                        {
                            sawCommit=true;
                            if(HoldFirstCommit)
                            {
                                if(withheldCommitSequence is null)
                                {
                                    withheldCommitSequence=application.Sequence;
                                    commitReleaseAt=Stopwatch.GetTimestamp()+Stopwatch.Frequency*350/1000;
                                }
                                if(application.Sequence==withheldCommitSequence&&Stopwatch.GetTimestamp()<commitReleaseAt)
                                { drop=true; Interlocked.Increment(ref droppedCommits); }
                            }
                        }
                        if(message.PayloadCase is Envelope.PayloadOneofCase.Control or Envelope.PayloadOneofCase.Split)
                        {
                            if(!sawCommit) Volatile.Write(ref gameplayBeforeFirstCommit,1);
                            if(message.PayloadCase==Envelope.PayloadOneofCase.Control&&withheldCommitSequence.HasValue&&
                                Stopwatch.GetTimestamp()<commitReleaseAt) Interlocked.Increment(ref earlyControls);
                        }
                    }
                    if(HoldFirstSplit&&DatagramProtocol.TryDecode(packet.Buffer,out var decoded)&&
                        (decoded.Flags&(DatagramProtocol.FlagReliable|DatagramProtocol.FlagHandshake|DatagramProtocol.FlagFragment|DatagramProtocol.FlagAckOnly|DatagramProtocol.FlagUnreliable))==DatagramProtocol.FlagReliable&&decoded.Payload.Length>0)
                    {
                        var envelope=Envelope.Parser.ParseFrom(decoded.Payload);
                        if(envelope.PayloadCase==Envelope.PayloadOneofCase.Split)
                        {
                            if(withheldSequence is null) { withheldSequence=decoded.Sequence; releaseAt=Stopwatch.GetTimestamp()+Stopwatch.Frequency*350/1000; }
                            drop=decoded.Sequence==withheldSequence&&Stopwatch.GetTimestamp()<releaseAt;
                        }
                    }
                    if(drop) Interlocked.Increment(ref dropped);
                    else await back.SendAsync(packet.Buffer,lifetime.Token);
                }
            }
            catch(OperationCanceledException) when(lifetime.IsCancellationRequested) { }
        }
        private async Task Down()
        {
            try
            {
                while(!lifetime.IsCancellationRequested)
                {
                    UdpReceiveResult packet;
                    try { packet=await back.ReceiveAsync(lifetime.Token); }
                    catch(SocketException error) when(error.SocketErrorCode==SocketError.ConnectionReset) { continue; }
                    var destination=Volatile.Read(ref client);
                    if(destination is not null) await front.SendAsync(packet.Buffer,destination,lifetime.Token);
                }
            }
            catch(OperationCanceledException) when(lifetime.IsCancellationRequested) { }
        }
        public async ValueTask DisposeAsync()
        { lifetime.Cancel(); await Task.WhenAll(upstream,downstream); front.Dispose(); back.Dispose(); lifetime.Dispose(); }
    }
}
