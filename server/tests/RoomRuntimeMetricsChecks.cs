using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static partial class RoomRuntimeMetricsChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
    private static JsonElement Snapshot(object value) => JsonSerializer.SerializeToElement(value, Json);
    private static object Internal(string name) => Activator.CreateInstance(typeof(RuntimeHistogram).Assembly.GetType("Ball.RoomServer."+name)!, true)!;
    private static object? Call(object target, string name, params object[] args)
        => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(target, args);
    private static async Task Until(Func<bool> condition, string label)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        { if (timer.Elapsed.TotalSeconds > 4) throw new InvalidOperationException("Runtime metrics timed out: "+label); await Task.Delay(3); }
    }

    public static async Task Run()
    {
        DatagramTransmissionMetricsChecks.Run();
        CheckHistogram();
        CheckBandwidthWindows();
        CheckAuthorityAndCoverage();
        CheckClosedRing();
        await CheckSocketCompletion();
        await CheckUdpWireBytes();
        await CheckEverySimulationTick();
        Console.WriteLine("ROOM_RUNTIME_METRICS_CHECKS PASS bounded_histograms null_without_sample strict_12_20_40ms full_zero_windows baseline_separation poststep_authority_life_coverage closed_ring socket_completion actual_udp_header_fragment_retry_bytes pure_control_every_step checkpoint_capture");
    }

    private static void CheckHistogram()
    {
        var histogram = new RuntimeHistogram();
        var empty = histogram.Snapshot();
        Check(empty.Samples == 0 && empty.Minimum is null && empty.Maximum is null && empty.Mean is null &&
            empty.P99UpperBound is null, "No samples fabricated zero timing percentiles");
        foreach (double value in new[] { 12000.0,12001,20000,20001,40000,40001,2000000 }) histogram.Observe(value);
        histogram.Observe(double.NaN); histogram.Observe(double.PositiveInfinity); histogram.Observe(-1);
        var result = histogram.Snapshot();
        Check(result.Samples == 7 && result.InvalidSamples == 3 && result.Overflow == 1 && result.Over12ms == 6 &&
            result.Over20ms == 4 && result.Over40ms == 2, "Timing histogram strict boundary or overflow mismatch");
        Check(result.P99UpperBound == 2000000 && result.BucketCounts.Sum()+result.Overflow == result.Samples,
            "Overflow percentile did not use a valid upper bound");
        result.BucketCounts[0] = long.MaxValue; result.UpperBounds[0] = 0;
        Check(histogram.Snapshot().BucketCounts[0] != long.MaxValue && histogram.Snapshot().UpperBounds[0] == 50,
            "Histogram snapshot leaked mutable storage");
        var bytes = new RuntimeHistogram("bytes", [0,65536]); bytes.Observe(65536);
        Check(bytes.Snapshot().Over12ms is null, "Byte histogram mislabeled thresholds as timing");
    }

    private static void CheckBandwidthWindows()
    {
        // Inject monotonic timestamps into the small accumulator; no wall-clock
        // sleeps or synthetic samples in the production host are required.
        var windows = Internal("RuntimeBandwidth"); long start = 100*Stopwatch.Frequency, second = Stopwatch.Frequency;
        Call(windows,"Initialize",start);
        Call(windows,"Add",100,RuntimeAppClass.Baseline,start+second/4);
        Call(windows,"SceneState",true,false,start+second/2);
        Call(windows,"Roll",start+second*3);
        var first = Snapshot(Call(windows,"Snapshot",start+second*3)!);
        Check(first.GetProperty("completeWindows").GetInt64() == 3 &&
            first.GetProperty("all").GetProperty("samples").GetInt64() == 3 &&
            first.GetProperty("all").GetProperty("sum").GetDouble() == 100 &&
            first.GetProperty("steady").GetProperty("samples").GetInt64() == 2 &&
            first.GetProperty("steady").GetProperty("sum").GetDouble() == 0,
            "Idle complete windows or initial partial baseline exclusion were lost");
        Call(windows,"Add",65537,RuntimeAppClass.Delta,start+second*3+second/4);
        Call(windows,"Roll",start+second*4);
        Call(windows,"SceneState",true,true,start+second*4+second/4);
        Call(windows,"Add",10,RuntimeAppClass.Baseline,start+second*4+second/3);
        Call(windows,"SceneState",true,false,start+second*4+second/2);
        Call(windows,"Close",start+second*5+second/2);
        var closed = Snapshot(Call(windows,"Snapshot",start+second*10)!);
        Check(closed.GetProperty("completeWindows").GetInt64() == 5 &&
            closed.GetProperty("steady").GetProperty("samples").GetInt64() == 3 &&
            closed.GetProperty("baseline").GetProperty("sum").GetDouble() == 110 &&
            closed.GetProperty("over65536SteadyWindows").GetInt64() == 1,
            "Resync contaminated steady windows or closing fabricated idle windows");
        var partial = Internal("RuntimeBandwidth"); Call(partial,"Initialize",start);
        Call(partial,"Close",start+second/2);
        Check(Snapshot(Call(partial,"Snapshot",start+second*3)!).GetProperty("all").GetProperty("p95UpperBound").ValueKind == JsonValueKind.Null,
            "An incomplete session fabricated a full-window bandwidth percentile");
    }

    private static void CheckAuthorityAndCoverage()
    {
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free,players:50,foodCount:2,playerStartMass:400,uniformStartMass:true));
        // Test the scanner's slot/life accounting against an explicit authoritative
        // read model; this is not a claim that a gameplay run sustained 800 bodies.
        for (int index=0; index<simulation.Bodies.Length; index++)
        {
            simulation.Bodies[index].Active = index%16 < 8;
            simulation.Bodies[index].Owner = index/16;
            simulation.Bodies[index].Generation = index+1;
        }
        var metrics = Internal("RoomRuntimeMetrics"); Call(metrics,"Initialize",simulation);
        var spec = new RoomSpec("METRICS-SCAN","METRICS-SCAN",1,"free",50,2,400,[]);
        var initial = Snapshot(Call(metrics,"Snapshot",spec)!);
        Check(initial.GetProperty("authority").GetProperty("current").GetProperty("bodies").GetInt32() == 400 &&
            initial.GetProperty("authority").GetProperty("samples").GetInt64() == 0,
            "Initial seed was counted as postStep coverage");
        foreach (ref var body in simulation.Bodies.AsSpan()) body.Active = true;
        Call(metrics,"ObserveAuthority",simulation,false); Call(metrics,"ObserveAuthority",simulation,false);
        // A reused slot is a remove plus birth even while its active count is unchanged.
        simulation.Bodies[0].Generation += 10000;
        Call(metrics,"ObserveAuthority",simulation,false);
        for(int index=0; index<simulation.Bodies.Length; index++) if(index%16 >= 8) simulation.Bodies[index].Active = false;
        Call(metrics,"ObserveAuthority",simulation,false);
        var result = Snapshot(Call(metrics,"Snapshot",spec)!).GetProperty("authority");
        var coverage = result.GetProperty("coverage").EnumerateArray().Single(row=>row.GetProperty("atLeastBodies").GetInt32()==800);
        Check(result.GetProperty("peak").GetProperty("bodies").GetInt32() == 800 &&
            result.GetProperty("current").GetProperty("bodies").GetInt32() == 400 &&
            result.GetProperty("perOwnerBodies").EnumerateArray().All(value=>value.GetInt32()==8) &&
            result.GetProperty("transitions").GetProperty("bodyBorn").GetInt64()==401 &&
            result.GetProperty("transitions").GetProperty("bodyRemoved").GetInt64()==401 &&
            coverage.GetProperty("ticks").GetInt64()==3 && coverage.GetProperty("currentConsecutiveTicks").GetInt64()==0 &&
            coverage.GetProperty("longestConsecutiveTicks").GetInt64()==3,
            "Authority peak/life transitions/threshold consecutive coverage mismatch");
        var peer = new RuntimePeerMetrics(new RuntimeTransportRegistry(),Guid.NewGuid(),"udp","InterNetwork");
        peer.View(1,[new Entity{Kind=EntityKind.Body},new Entity{Kind=EntityKind.Feed}]);
        Check(Snapshot(peer.Snapshot()).GetProperty("view").GetProperty("current").GetProperty("total").GetInt32()==2,
            "Per-peer view counts were replaced by global authority counts"); peer.Close();
    }

    private static void CheckClosedRing()
    {
        var registry = new RuntimeTransportRegistry();
        for(int index=0;index<257;index++)
        {
            var peer = new RuntimePeerMetrics(registry,Guid.NewGuid(),"udp","InterNetwork");
            peer.Queued(37,RuntimeSendReason.AckOnly,RuntimeAppClass.Other,Stopwatch.GetTimestamp()); peer.SendStarted();
            peer.Removed(37,RuntimeSendReason.AckOnly,RuntimeAppClass.Other,"completed"); peer.Close();
        }
        var result=Snapshot(registry.Snapshot());
        Check(result.GetProperty("activePeers").GetArrayLength()==0 && result.GetProperty("closedPeers").GetArrayLength()==256 &&
            result.GetProperty("closedPeersDropped").GetInt64()==1 &&
            result.GetProperty("totals").GetProperty("udp").GetProperty("txSocketCompletedDatagramBytes").GetInt64()==257*37,
            "Closed-peer bounded ring lost its drop marker or lifetime transport totals");
    }

    private static async Task CheckSocketCompletion()
    {
        var registry = new RuntimeTransportRegistry(); using var socket = new HeldSocket();
        var peer = new Peer(socket,registry); peer.Send(new byte[100],RuntimeAppClass.Baseline);
        var sender=peer.RunSendAsync();
        await socket.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var blocked=Snapshot(peer.RuntimeMetrics.Snapshot());
        Check(blocked.GetProperty("counters").GetProperty("socket").GetProperty("txSocketCompletedMessages").GetInt64()==0 &&
            blocked.GetProperty("backlog").GetProperty("outstandingBytes").GetInt32()==100,
            "Queue acceptance was incorrectly counted as a completed socket send");
        socket.Release.TrySetResult();
        await Until(()=>Snapshot(peer.RuntimeMetrics.Snapshot()).GetProperty("counters").GetProperty("socket").GetProperty("txSocketCompletedPayloadBytes").GetInt64()==100,"WS send completion");
        peer.Stop("disconnected"); await sender; peer.Lifetime.Dispose();
        Check(Snapshot(registry.Snapshot()).GetProperty("closedPeers").GetArrayLength()==1,"WS close was not archived");
        using var uncancellable = new HeldSocket { IgnoreCancellation=true };
        var stopping = new Peer(uncancellable,registry); stopping.Send(new byte[19],RuntimeAppClass.Delta);
        var stoppingSender=stopping.RunSendAsync(); await uncancellable.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        stopping.Stop("disconnected");
        Check(!Snapshot(stopping.RuntimeMetrics.Snapshot()).GetProperty("closed").GetBoolean(),"Stop finalized before its uncancellable send completed");
        uncancellable.Release.TrySetResult(); await stoppingSender; stopping.Lifetime.Dispose();
        var stopped=Snapshot(stopping.RuntimeMetrics.Snapshot());
        Check(stopped.GetProperty("closed").GetBoolean() && stopped.GetProperty("backlog").GetProperty("outstandingBytes").GetInt32()==0 &&
            stopped.GetProperty("counters").GetProperty("socket").GetProperty("txSocketCompletedPayloadBytes").GetInt64()==19,
            "Closing snapshot lost the last successful in-flight send");
        using var failureSocket = new HeldSocket { Fail=true }; failureSocket.Release.TrySetResult();
        var failed = new Peer(failureSocket,registry); failed.SendPriority(new byte[7],RuntimeAppClass.InputResult); failed.Send(new byte[11]);
        await failed.RunSendAsync(); failed.Lifetime.Dispose();
        var failure=Snapshot(failed.RuntimeMetrics.Snapshot()).GetProperty("counters").GetProperty("socket");
        Check(failure.GetProperty("txSocketCompletedMessages").GetInt64()==0 && failure.GetProperty("txSocketFailedPayloadBytes").GetInt64()==7 &&
            failure.GetProperty("txAbandonedPayloadBytes").GetInt64()==11,"Failed/abandoned sends were counted as transmitted bytes");
    }

    private static async Task CheckUdpWireBytes()
    {
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        await using var registry=new RoomRegistry(logs);
        var totals=new RuntimeTransportRegistry();
        await using var host=new UdpRoomHost(0,registry,new Admission(new string('m',40)),logs.CreateLogger("metrics-udp"),runtimeTransports:totals);
        using var receiver=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        await using var actor=new RoomActor(new RoomSpec("WIRE-METRICS","WIRE-METRICS",1,"free",1,0,400,[]),logs.CreateLogger("metrics-wire"));
        var peer=new UdpRoomHost.UdpPeer(host,actor,0x7171,(IPEndPoint)receiver.Client.LocalEndPoint!,latestState:true,timedDatagrams:true);
        var observed=new List<byte[]>();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(4));
        async Task Receive(int count)
        { for(int index=0;index<count;index++) observed.Add((await receiver.ReceiveAsync(deadline.Token)).Buffer); }
        try
        {
            await receiver.SendAsync(new byte[9],new IPEndPoint(IPAddress.Loopback,host.Port));
            await receiver.SendAsync(DatagramProtocol.Encode(0x7199,DatagramProtocol.FlagAckOnly,0,0,0,ReadOnlySpan<byte>.Empty),new IPEndPoint(IPAddress.Loopback,host.Port));
            await Until(()=>Snapshot(totals.Snapshot()).GetProperty("totals").GetProperty("udp").GetProperty("rxDatagrams").GetInt64()==2,"host RX metrics");
            var rx=Snapshot(totals.Snapshot()).GetProperty("totals").GetProperty("udp");
            Check(rx.GetProperty("rxDecodeRejected").GetInt64()==1 && rx.GetProperty("rxUnknownConnection").GetInt64()==1 &&
                rx.GetProperty("rxDatagramBytes").GetInt64()==9+DatagramProtocol.HeaderBytes+DatagramProtocol.ChecksumBytes,"Invalid/unknown UDP receive bytes were omitted");
            Check(peer.Send(new byte[2500],RuntimeAppClass.Baseline),"Fragmented UDP send failed");
            await Receive(3);
            // The peer is intentionally not admitted into the host registry;
            // manually run one real retry pump after its normal RTO.
            peer.MarkAdmitted(); await Task.Delay(115);
            Call(peer,"Pump"); await Receive(4); // three retries plus ACK-only
            Check(peer.SendLatest(new byte[31],RuntimeAppClass.Delta),"Latest UDP send failed"); await Receive(1);
            peer.SendHandshakeAck(); await Receive(1);
            await Until(()=>Snapshot(peer.RuntimeMetrics.Snapshot()).GetProperty("backlog").GetProperty("outstandingBytes").GetInt32()==0,"UDP completion");
            var state=Snapshot(peer.RuntimeMetrics.Snapshot()); var counters=state.GetProperty("counters"); var wire=counters.GetProperty("socket");
            Check(counters.GetProperty("appAcceptedPayloadBytes").GetInt64()==2531 &&
                wire.GetProperty("txSocketCompletedDatagrams").GetInt64()==observed.Count &&
                wire.GetProperty("txSocketCompletedDatagramBytes").GetInt64()==observed.Sum(bytes=>bytes.Length),
                "Completed UDP bytes omitted protocol headers/fragments/ACKs/retries or double-counted application bytes");
            long ClassBytes(string kind)=>wire.GetProperty("completedByAppClass").EnumerateArray().Single(row=>row.GetProperty("kind").GetString()==kind).GetProperty("bytes").GetInt64();
            long ReasonPackets(string kind)=>wire.GetProperty("completedByReason").EnumerateArray().Single(row=>row.GetProperty("kind").GetString()==kind).GetProperty("packets").GetInt64();
            Check(ClassBytes("Baseline")==observed.Take(6).Sum(bytes=>bytes.Length) && ReasonPackets("FirstReliable")==3 &&
                ReasonPackets("RetryRto")==3 && ReasonPackets("LatestState")==1 && ReasonPackets("AckOnly")==1 && ReasonPackets("HandshakeAck")==1,
                "Opaque baseline retry class or mutually exclusive actual-send reason was lost");
            var reliable=state.GetProperty("backlog").GetProperty("reliable");
            Check(reliable.GetProperty("pendingDatagrams").GetInt32()==3,"Retry metrics changed reliable pending semantics");
        }
        finally
        {
            peer.Stop("disconnected"); await (Task)typeof(UdpRoomHost.UdpPeer).GetProperty("SendCompletion",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(peer)!;
            peer.Lifetime.Dispose();
        }
        Check(Snapshot(totals.Snapshot()).GetProperty("closedPeers").GetArrayLength()==1,"UDP close totals were not archived");
        var closed=Snapshot(peer.RuntimeMetrics.Snapshot()); var bandwidth=closed.GetProperty("bandwidth");
        Check(closed.GetProperty("backlog").GetProperty("outstandingBytes").GetInt32()==0 &&
            bandwidth.GetProperty("all").GetProperty("sum").GetDouble()+bandwidth.GetProperty("partialWindowBytes").GetInt64()==observed.Sum(bytes=>bytes.Length),
            "UDP final full windows plus partial window lost completed datagram bytes");
        var stopping=new UdpRoomHost.UdpPeer(host,actor,0x7172,(IPEndPoint)receiver.Client.LocalEndPoint!,latestState:true);
        for(int index=0;index<64;index++) Check(stopping.SendLatest(new byte[31],RuntimeAppClass.Delta),"UDP stop race enqueue failed");
        stopping.Stop("disconnected"); await (Task)typeof(UdpRoomHost.UdpPeer).GetProperty("SendCompletion",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(stopping)!;
        var stopped=Snapshot(stopping.RuntimeMetrics.Snapshot()); var stoppedWire=stopped.GetProperty("counters").GetProperty("socket");
        var stoppedBandwidth=stopped.GetProperty("bandwidth");
        Check(stopped.GetProperty("closed").GetBoolean() && stopped.GetProperty("backlog").GetProperty("outstandingBytes").GetInt32()==0 &&
            stoppedWire.GetProperty("txQueuedDatagrams").GetInt64()==stoppedWire.GetProperty("txSocketCompletedDatagrams").GetInt64()+stoppedWire.GetProperty("txSocketFailedDatagrams").GetInt64()+stoppedWire.GetProperty("txAbandonedDatagrams").GetInt64() &&
            stoppedWire.GetProperty("txSocketCompletedDatagramBytes").GetInt64()==stoppedBandwidth.GetProperty("all").GetProperty("sum").GetDouble()+stoppedBandwidth.GetProperty("partialWindowBytes").GetInt64(),
            "UDP stop race final snapshot did not reconcile completed/failed/abandoned and complete/partial bytes");
        stopping.Lifetime.Dispose();
    }

    private static async Task CheckEverySimulationTick()
    {
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        string directory=Path.Combine(Path.GetTempPath(),"ball-runtime-metrics-"+Guid.NewGuid().ToString("N"));
        try
        {
            await using var store=new RoomCheckpointStore(directory);
            var actor=new RoomActor(new RoomSpec("PURE-CONTROL-METRICS","PURE-CONTROL-METRICS",1,"free",1,32,4000,
                [new MemberSpec("metrics",0,"Metrics")]),logs.CreateLogger("metrics-actor"),store);
            using var peer=new ActorPeer(); peer.Actor=actor;
            try
            {
                Check(await actor.AttachAsync(peer,new AdmissionClaims(actor.Spec.RoomId,1,"metrics",0,"player",DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30,"metrics-ticket"),CancellationToken.None),"Metrics actor attach failed");
                var baseline=await peer.Baseline.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var control=peer.Wrap(baseline); control.Control=new ControlFrame{ControlSeq=1,Steering=SteeringIntent.SetDirection,DirectionX=32767};
                actor.Receive(peer.Id,control);
                await Until(()=>peer.Controls.Contains(1u),"pure control applied");
                await Until(()=>actor.CurrentTick>=27,"periodic checkpoint tick");
            }
            finally { await actor.StopAsync(false); }
            var metrics=Snapshot(actor.RuntimeMetrics); var timings=metrics.GetProperty("timings"); long advanced=metrics.GetProperty("advancedTicks").GetInt64();
            Check(advanced>=27 && timings.GetProperty("simulation").GetProperty("samples").GetInt64()==advanced &&
                metrics.GetProperty("authority").GetProperty("samples").GetInt64()==advanced &&
                timings.GetProperty("actorWork").GetProperty("samples").GetInt64()==advanced &&
                Snapshot(actor.Status).GetProperty("processedInputs").GetInt64()==0,
                "Simulation timings depended on action-result traffic instead of every advancing pure-control tick");
            Check(timings.GetProperty("checkpointCapture").GetProperty("samples").GetInt64()>0 &&
                metrics.GetProperty("checkpointCapture").GetProperty("lastRandomOperationsLength").GetInt32()>0 &&
                timings.GetProperty("worldCapture").GetProperty("samples").GetInt64()>0 &&
                timings.GetProperty("viewProjectionHash").GetProperty("samples").GetInt64()>0 &&
                Snapshot(peer.RuntimeMetrics.Snapshot()).GetProperty("view").GetProperty("current").GetProperty("total").GetInt32()>0,
                "Checkpoint/world/view operation metrics were not sampled");
        }
        finally { if(Directory.Exists(directory)) Directory.Delete(directory,true); }
    }

    private sealed class ActorPeer:IRoomPeer,IDisposable
    {
        public Guid Id{get;}=Guid.NewGuid(); public CancellationTokenSource Lifetime{get;}=new(); public string? CloseReason{get;private set;}
        public bool SupportsIndependentControls=>true; public RuntimePeerMetrics RuntimeMetrics{get;}
        public int MaxPayloadBytes=>IRoomPeer.MaxEnvelopeBytes; public int MaxLatestPayloadBytes=>MaxPayloadBytes;
        public bool SupportsLatestState=>false; public bool SupportsCompactDeltas=>true;
        public RoomActor Actor=null!; public TaskCompletionSource<Envelope> Baseline{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentBag<uint> Controls{get;}=new();
        public ActorPeer(){RuntimeMetrics=new(new RuntimeTransportRegistry(),Id,"fixture","not_observed");}
        public Envelope Wrap(Envelope baseline)=>new(){ProtocolVersion=1,RoomId=Actor.Spec.RoomId,RoomGeneration=1,
            SessionGeneration=baseline.SessionGeneration,SubscriptionGeneration=baseline.SubscriptionGeneration,BaselineId=baseline.BaselineId};
        public bool Send(byte[] bytes)
        {
            var envelope=Envelope.Parser.ParseFrom(bytes);
            if(envelope.Baseline is not null)
            {
                var commit=Wrap(envelope); commit.Committed=new StateCommitted{StateId=envelope.Baseline.StateId,StateSha256=envelope.Baseline.StateSha256};
                Actor.Receive(Id,commit); Baseline.TrySetResult(envelope);
            }
            if(envelope.ControlResult is not null) Controls.Add(envelope.ControlResult.ControlSeq);
            return true;
        }
        public void Stop(string reason){CloseReason??=reason;Lifetime.Cancel();}
        public bool SendLatest(byte[] bytes)=>Send(bytes);
        public void Dispose(){RuntimeMetrics.Close();Lifetime.Dispose();}
    }

    private sealed class HeldSocket:WebSocket
    {
        public readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously), Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Fail, IgnoreCancellation;
        public override WebSocketCloseStatus? CloseStatus=>null; public override string? CloseStatusDescription=>null;
        public override WebSocketState State=>WebSocketState.Open; public override string? SubProtocol=>null;
        public override void Abort(){} public override void Dispose(){}
        public override Task CloseAsync(WebSocketCloseStatus closeStatus,string? statusDescription,CancellationToken token)=>Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus,string? statusDescription,CancellationToken token)=>Task.CompletedTask;
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer,CancellationToken token)=>throw new NotSupportedException();
        public override async Task SendAsync(ArraySegment<byte> buffer,WebSocketMessageType type,bool end,CancellationToken token)
        { Entered.TrySetResult(); if(IgnoreCancellation)await Release.Task; else await Release.Task.WaitAsync(token); if(Fail)throw new WebSocketException("fixture_socket_failure"); }
    }
}
