using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;

namespace Ball.RoomServer;

public sealed class UdpRoomHost : IAsyncDisposable
{
    private const int MaxPeers = 1024;
    private readonly UdpClient socket;
    private readonly RoomRegistry registry;
    private readonly Admission admission;
    private readonly ILogger logger;
    private readonly RuntimeTransportRegistry runtimeTransports;
    private readonly ConcurrentDictionary<uint, UdpPeer> peers = new();
    private readonly object admissionGate = new();
    public const int HandshakeWorkers = 4;
    public const int MaxPendingHandshakes = 64;
    private readonly Channel<(IPEndPoint Remote, DatagramPacket Packet)> handshakes =
        Channel.CreateBounded<(IPEndPoint, DatagramPacket)>(new BoundedChannelOptions(MaxPendingHandshakes)
            { SingleReader = false, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task receiveLoop;
    private readonly Task retryLoop;
    private readonly Task[] handshakeLoops;
    public const int DefaultRetryPumpMillis = 10;
    public int RetryPumpMillis { get; }
    private long retryPumps, retryPeerVisits, retryPumpTicks, retryPumpOverruns;
    private long lastRuntimeLog = Stopwatch.GetTimestamp(), loggedPumps, loggedPumpTicks, loggedOverruns;
    private double loggedCpuMillis = ReadCpuMillis();
    private long loggedAllocatedBytes = GC.GetTotalAllocatedBytes();
    private int loggedGen0 = GC.CollectionCount(0), loggedGen1 = GC.CollectionCount(1), loggedGen2 = GC.CollectionCount(2);
    private readonly long startedAt = Stopwatch.GetTimestamp();
    private readonly double startedCpuMillis = ReadCpuMillis();
    private readonly long startedAllocated = GC.GetTotalAllocatedBytes();
    private int stopped;
    private long recoverableSocketErrors;
    private long probeWindowAt;
    private int probeWindowCount;
    private long probeRequests, probeReplies, probeRateLimited;
    private readonly UdpTraceBuffer? trace;

    public UdpRoomHost(int port, RoomRegistry registry, Admission admission, ILogger logger, UdpTraceBuffer? trace = null,
        int retryPumpMillis = DefaultRetryPumpMillis, IPAddress? bindAddress = null, RuntimeTransportRegistry? runtimeTransports = null)
    {
        if (retryPumpMillis < 5 || retryPumpMillis > 50) throw new ArgumentOutOfRangeException(nameof(retryPumpMillis));
        RetryPumpMillis = retryPumpMillis;
        this.registry = registry; this.admission = admission; this.logger = logger;
        this.runtimeTransports = runtimeTransports ?? new RuntimeTransportRegistry();
        this.trace = trace;
        var address = bindAddress ?? IPAddress.Any;
        socket = new UdpClient(address.AddressFamily);
        try
        {
            // A wildcard IPv6 listener also serves IPv4 clients. A specific
            // address keeps its requested interface/address-family boundary.
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
                socket.Client.DualMode = address.Equals(IPAddress.IPv6Any);
            socket.Client.Bind(new IPEndPoint(address, port));
        }
        catch { socket.Dispose(); throw; }
        var local = (IPEndPoint)socket.Client.LocalEndPoint!;
        Port = local.Port; BindHost = local.Address.ToString();
        DualMode = address.AddressFamily == AddressFamily.InterNetworkV6 && socket.Client.DualMode;
        handshakeLoops = Enumerable.Range(0, HandshakeWorkers).Select(_ => HandshakeLoopAsync()).ToArray();
        receiveLoop = ReceiveLoopAsync(); retryLoop = RetryLoopAsync();
    }

    public int Port { get; }
    public string BindHost { get; }
    public bool DualMode { get; }
    public long RecoverableSocketErrors => Interlocked.Read(ref recoverableSocketErrors);
    public object RetryMetrics => new { retryPumpMillis = RetryPumpMillis,
        pumps = Interlocked.Read(ref retryPumps), peerVisits = Interlocked.Read(ref retryPeerVisits),
        pumpWorkMillis = Interlocked.Read(ref retryPumpTicks) * 1000.0 / Stopwatch.Frequency,
        pumpOverruns = Interlocked.Read(ref retryPumpOverruns),
        elapsedSeconds = Stopwatch.GetElapsedTime(startedAt).TotalSeconds,
        processCpuMillis = ReadCpuMillis() - startedCpuMillis,
        processAllocatedBytes = GC.GetTotalAllocatedBytes() - startedAllocated,
        homeProbes = new { scope = "stateless 24-byte UDP home probes, excluded from room-protocol totals",
            requests = Interlocked.Read(ref probeRequests), replies = Interlocked.Read(ref probeReplies),
            rateLimited = Interlocked.Read(ref probeRateLimited) } };

    private static double ReadCpuMillis()
    {
        using var process = Process.GetCurrentProcess();
        return process.TotalProcessorTime.TotalMilliseconds;
    }

    private async Task ReceiveLoopAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                UdpReceiveResult datagram;
                try { datagram = await socket.ReceiveAsync(lifetime.Token).ConfigureAwait(false); }
                // A closed remote UDP port can surface as ICMP/WSAECONNRESET on
                // this shared socket. It must not terminate reception for all peers.
                catch (SocketException error) when (!lifetime.IsCancellationRequested &&
                    error.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionRefused)
                {
                    Interlocked.Increment(ref recoverableSocketErrors);
                    logger.LogDebug("Ignored remote UDP endpoint error: {Error}", error.SocketErrorCode);
                    continue;
                }
                if (ServerProbeProtocol.IsRequest(datagram.Buffer))
                {
                    Interlocked.Increment(ref probeRequests);
                    // Bound unauthenticated work without retaining arbitrary IPs.
                    long now=Stopwatch.GetTimestamp();
                    if (now-probeWindowAt>=Stopwatch.Frequency) { probeWindowAt=now; probeWindowCount=0; }
                    if (++probeWindowCount<=512)
                    {
                        var reply=ServerProbeProtocol.CreateReply(datagram.Buffer);
                        try
                        {
                            await socket.SendAsync(reply, datagram.RemoteEndPoint, lifetime.Token).ConfigureAwait(false);
                            Interlocked.Increment(ref probeReplies);
                        }
                        catch (SocketException) when (!lifetime.IsCancellationRequested) { }
                    }
                    else Interlocked.Increment(ref probeRateLimited);
                    continue;
                }
                runtimeTransports.UdpTotals.Rx(datagram.Buffer.Length);
                if (!DatagramProtocol.TryDecode(datagram.Buffer, out var packet) || packet.ConnectionId == 0)
                { runtimeTransports.UdpTotals.RejectedRx("decode"); continue; }
                if ((packet.Flags & DatagramProtocol.FlagHandshake) != 0)
                {
                    // Admission waits for a room tick. Bound that work separately
                    // so an arriving player cannot pause every connected peer's ACKs.
                    if (!handshakes.Writer.TryWrite((datagram.RemoteEndPoint, packet))) runtimeTransports.UdpTotals.RejectedRx("handshake_queue");
                    continue;
                }
                if (!peers.TryGetValue(packet.ConnectionId, out var peer)) { runtimeTransports.UdpTotals.RejectedRx("unknown"); continue; }
                if (!peer.Matches(datagram.RemoteEndPoint)) { runtimeTransports.UdpTotals.RejectedRx("endpoint"); continue; }
                peer.RuntimeMetrics.ReceivedDatagram(datagram.Buffer.Length);
                trace?.Record("received", datagram.RemoteEndPoint, datagram.Buffer);
                peer.Receive(packet);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { logger.LogError(error, "UDP room host stopped receiving"); }
    }

    private async Task HandshakeLoopAsync()
    {
        try
        {
            while (await handshakes.Reader.WaitToReadAsync(lifetime.Token).ConfigureAwait(false))
                while (handshakes.Reader.TryRead(out var request))
                {
                    lifetime.Token.ThrowIfCancellationRequested();
                    await AcceptHandshakeAsync(request.Remote, request.Packet).ConfigureAwait(false);
                }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private async Task AcceptHandshakeAsync(IPEndPoint remote, DatagramPacket packet)
    {
        if ((packet.Flags & DatagramProtocol.FlagReliable) == 0 || packet.Sequence != 0 ||
            (packet.Flags & (DatagramProtocol.FlagFragment | DatagramProtocol.FlagAckOnly |
                DatagramProtocol.FlagHandshakeAck | DatagramProtocol.FlagClose)) != 0) return;
        if (peers.TryGetValue(packet.ConnectionId, out var existing))
        {
            if (existing.Matches(remote)) { existing.RuntimeMetrics.ReceivedDatagram(WireLength(packet)); existing.SendHandshakeAck(); }
            else runtimeTransports.UdpTotals.RejectedRx("endpoint");
            return;
        }
        if (peers.Count >= MaxPeers) return;
        Envelope hello;
        try { hello = Envelope.Parser.ParseFrom(packet.Payload); }
        catch (InvalidProtocolBufferException) { return; }
        if (hello.ProtocolVersion != 1 || hello.PayloadCase != Envelope.PayloadOneofCase.Hello) return;
        var room = registry.Find(hello.RoomId);
        if (room is null || room.IsFaulted || hello.RoomGeneration != room.Spec.RoomGeneration) return;
        AdmissionClaims claims;
        try { claims = admission.Verify(hello.Hello.Ticket); }
        catch (Exception error) when (error is InvalidDataException or FormatException or System.Text.Json.JsonException) { return; }
        if (claims.RoomId != hello.RoomId || claims.RoomGeneration != hello.RoomGeneration) return;
        var peer = new UdpPeer(this, room, packet.ConnectionId, remote, hello.Hello.LatestState, hello.Hello.CompactDeltas, hello.Hello.TimedDatagrams, hello.Hello.GapReports,
            hello.Hello.IndependentControls, hello.Hello.OwnedPrediction, hello.Hello.ActionBirths, hello.Hello.PackedOwnedPhysics, hello.Hello.EnemyBodyIngestions, hello.Hello.MatchFeedback, hello.Hello.TeamLocations, hello.Hello.SocialNotices, hello.Hello.RoomVoice,hello.Hello.VoiceFloorControl,hello.Hello.SpectatorCounts,hello.Hello.FeedClicks,hello.Hello.HeldFeed80, hello.Hello.FriendLocations, hello.Hello.SpectatorCamera, hello.Hello.PhysicsPolicies, hello.Hello.NativeSteering, hello.Hello.VirusCapacityV1);
        peer.RuntimeMetrics.ReceivedDatagram(WireLength(packet));
        peer.RuntimeMetrics.AppReceived(packet.Payload.Length);
        peer.ObserveHandshake(packet);
        bool reserved;
        lock (admissionGate) reserved = peers.Count < MaxPeers && peers.TryAdd(packet.ConnectionId, peer);
        if (!reserved)
        {
            peer.Stop("connection_id_collision");
            await peer.SendCompletion.ConfigureAwait(false);
            return;
        }
        bool admitted = false;
        try
        {
            admitted = await room.AttachAsync(peer, claims, lifetime.Token).ConfigureAwait(false);
            admitted &= !lifetime.IsCancellationRequested && !peer.Lifetime.IsCancellationRequested;
            if (admitted) peer.SendHandshakeAck();
        }
        catch (IOException error)
        {
            // Admission is not acknowledged until its ticket reservation is
            // durable. A failed write rejects only this pending handshake.
            logger.LogWarning(error, "UDP admission persistence failed: {RoomId}", room.Spec.RoomId);
        }
        catch (Exception error) when (error is ChannelClosedException or ObjectDisposedException)
        {
            // The registry lookup can race room removal. Retire this attempt,
            // while the shared socket and other rooms continue receiving.
            logger.LogDebug(error, "UDP admission raced room shutdown: {RoomId}", room.Spec.RoomId);
        }
        finally
        {
            if (!admitted)
            {
                peer.Stop("admission_rejected");
                await peer.SendCompletion.ConfigureAwait(false);
            }
        }
    }

    internal bool Send(UdpPeer peer, byte[] bytes, RuntimeSendReason reason, RuntimeAppClass kind)
    {
        if (lifetime.IsCancellationRequested) return false;
        return peer.Enqueue(bytes, reason, kind);
    }

    private static int WireLength(DatagramPacket packet) => packet.Payload.Length + DatagramProtocol.ChecksumBytes +
        (packet.HasTiming ? DatagramProtocol.TimedHeaderBytes : DatagramProtocol.HeaderBytes);

    internal void Remove(UdpPeer peer)
    {
        peers.TryRemove(new KeyValuePair<uint, UdpPeer>(peer.ConnectionId, peer));
        peer.Room.Leave(peer.Id);
    }

    private async Task RetryLoopAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(RetryPumpMillis));
            while (await timer.WaitForNextTickAsync(lifetime.Token).ConfigureAwait(false))
            {
                long before = Stopwatch.GetTimestamp(), visits = 0;
                // ConcurrentDictionary supports removal during enumeration;
                // avoid copying all peers on every retry poll.
                foreach (var pair in peers) { pair.Value.Pump(); visits++; }
                long elapsed = Stopwatch.GetTimestamp() - before;
                Interlocked.Increment(ref retryPumps);
                Interlocked.Add(ref retryPeerVisits, visits);
                Interlocked.Add(ref retryPumpTicks, elapsed);
                if (elapsed * 1000.0 / Stopwatch.Frequency > RetryPumpMillis) Interlocked.Increment(ref retryPumpOverruns);
                long stamp = Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(lastRuntimeLog, stamp).TotalSeconds >= 30)
                {
                    long pumps = Interlocked.Read(ref retryPumps), ticks = Interlocked.Read(ref retryPumpTicks), overruns = Interlocked.Read(ref retryPumpOverruns);
                    logger.LogInformation("udp_runtime peers={Peers} pump_count={Pumps} pump_mean_ms={MeanMs:F3} pump_overruns={Overruns} recoverable_socket_errors_total={SocketErrors} process_cpu_ms={CpuMs:F1} process_alloc_mb={AllocatedMb:F1} gc0={Gc0} gc1={Gc1} gc2={Gc2}",
                        peers.Count, pumps - loggedPumps, (ticks - loggedPumpTicks) * 1000.0 / Stopwatch.Frequency / Math.Max(1, pumps - loggedPumps),
                        overruns - loggedOverruns, Interlocked.Read(ref recoverableSocketErrors), ReadCpuMillis() - loggedCpuMillis,
                        (GC.GetTotalAllocatedBytes() - loggedAllocatedBytes) / (1024d * 1024), GC.CollectionCount(0) - loggedGen0,
                        GC.CollectionCount(1) - loggedGen1, GC.CollectionCount(2) - loggedGen2);
                    loggedCpuMillis = ReadCpuMillis(); loggedAllocatedBytes = GC.GetTotalAllocatedBytes();
                    loggedGen0 = GC.CollectionCount(0); loggedGen1 = GC.CollectionCount(1); loggedGen2 = GC.CollectionCount(2);
                    lastRuntimeLog = stamp; loggedPumps = pumps; loggedPumpTicks = ticks; loggedOverruns = overruns;
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        lifetime.Cancel(); handshakes.Writer.TryComplete(); socket.Dispose();
        var active = peers.Values.ToArray();
        foreach (var peer in active) peer.Stop("udp_host_stopped");
        try { await Task.WhenAll(new[] { receiveLoop, retryLoop }.Concat(handshakeLoops)
            .Concat(active.Select(peer => peer.SendCompletion))).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        finally
        {
            while (handshakes.Reader.TryRead(out _)) { }
            lifetime.Dispose();
        }
    }

    public sealed class UdpPeer : IRoomPeer
    {
        private readonly UdpRoomHost host;
        private readonly object gate = new();
        private readonly DatagramReliableChannel channel;
        private readonly DatagramLatestChannel latestChannel;
        private readonly DatagramLatestChannel controlChannel;
        private readonly List<byte[]> controlDelivered = new();
        public const int MaxControlPayloadBytes = 512;
        private readonly List<byte[]> delivered = new();
        private readonly List<DatagramTransmission> sendPackets = new();
        private readonly List<byte[]> latestSendPackets = new();
        private readonly List<DatagramTransmission> retryPackets = new();
        private readonly record struct OutgoingDatagram(byte[] Bytes, RuntimeSendReason Reason, RuntimeAppClass Kind);
        private readonly Channel<OutgoingDatagram> outbound = Channel.CreateBounded<OutgoingDatagram>(new BoundedChannelOptions(2048)
            { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
        private readonly object outboundGate = new();
        private readonly Task sendLoop;
        private int queuedBytes;
        private const int MaxQueuedBytes = 4 * 1024 * 1024;
        private long lastAckSent;
        private int stopped;
        private int admitted;
        private int peakPendingDatagrams, peakBufferedDatagrams, peakPendingPayloadBytes, peakBufferedPayloadBytes;
        public UdpPeer(UdpRoomHost host, RoomActor room, uint connectionId, IPEndPoint remote, bool latestState = false, bool compactDeltas = false, bool timedDatagrams = false, bool gapReports = false,
            bool independentControls = false, bool ownedPrediction = false, bool actionBirths = false, bool packedOwnedPhysics = false, bool enemyBodyIngestions = false, bool matchFeedback = false, bool teamLocations = false, bool socialNotices = false, bool roomVoice = false,bool voiceFloor=false,bool spectatorCounts=false,bool feedClicks=false,bool heldFeed80=false, bool friendLocations=false, bool spectatorCamera=false, bool physicsPolicies=false, bool nativeSteering=false, bool virusCapacityV1=false)
        { this.host = host; Room = room; ConnectionId = connectionId; Remote = remote;
            SupportsLatestState = latestState;
            SupportsCompactDeltas = compactDeltas;
            SupportsIndependentControls = independentControls;
            SupportsFeedClicks=feedClicks&&independentControls;
            SupportsHeldFeed80=heldFeed80&&independentControls;
            SupportsOwnedPrediction = ownedPrediction;
            SupportsPhysicsPolicies = physicsPolicies;
            SupportsNativeSteering = nativeSteering && independentControls;
            SupportsVirusCapacityV1 = virusCapacityV1;
            SupportsActionBirths = actionBirths;
            SupportsPackedOwnedPhysics = packedOwnedPhysics && ownedPrediction && independentControls;
            SupportsEnemyBodyIngestions = enemyBodyIngestions && ownedPrediction && independentControls;
            SupportsMatchFeedback = matchFeedback;
            SupportsTeamLocations = teamLocations;
            SupportsFriendLocations = friendLocations;
            SupportsSpectatorCamera = spectatorCamera && independentControls;
            SupportsSocialNotices = matchFeedback && socialNotices;
            SupportsRoomVoice = roomVoice;
            SupportsVoiceFloor = roomVoice&&voiceFloor;
            SupportsSpectatorCounts = matchFeedback&&spectatorCounts;
            channel = new DatagramReliableChannel(connectionId, timed: timedDatagrams, gapReports: gapReports); latestChannel = new DatagramLatestChannel(connectionId);
            controlChannel = new DatagramLatestChannel(connectionId);
            RuntimeMetrics = new(host.runtimeTransports, Id, "udp", remote.AddressFamily.ToString());
            RuntimeMetrics.Reliable(() => { lock (gate) return new {
                PendingDatagrams = channel.PendingCount, BufferedDatagrams = channel.BufferedCount,
                PeakPendingDatagrams = peakPendingDatagrams, PeakBufferedDatagrams = peakBufferedDatagrams,
                GeneratedRetransmissions = channel.Retransmissions, GeneratedFastRetransmissions = channel.FastRetransmissions,
                SmoothedRttMillis = channel.SmoothedRttMillis, RttVarianceMillis = channel.RttVarianceMillis, RetryTimeoutMillis = channel.RetryTimeoutMillis,
                PendingPayloadBytes = channel.PendingPayloadBytes, BufferedPayloadBytes = channel.BufferedPayloadBytes, ReassemblyBytes = (long?)null,
                PeakPendingPayloadBytes = peakPendingPayloadBytes, PeakBufferedPayloadBytes = peakBufferedPayloadBytes,
                Scope = "reliable channel tracked pending/buffered packet payloads include fragment headers; excludes wire headers, reassembly and object/capacity; retries here are generated, completed retry bytes are socket counters" }; });
            sendLoop = SendLoopAsync(); }
        public Guid Id { get; } = Guid.NewGuid();
        public RuntimePeerMetrics RuntimeMetrics { get; }
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes => DatagramReliableChannel.MaxMessageBytes;
        public bool SupportsLatestState { get; }
        public bool SupportsCompactDeltas { get; }
        public bool SupportsIndependentControls { get; }
        public bool SupportsOwnedPrediction { get; }
        public bool SupportsPhysicsPolicies { get; }
        public bool SupportsNativeSteering { get; }
        public bool SupportsVirusCapacityV1 { get; }
        public bool SupportsActionBirths { get; }
        public bool SupportsPackedOwnedPhysics { get; }
        public bool SupportsEnemyBodyIngestions { get; }
        public bool SupportsMatchFeedback { get; }
        public bool SupportsTeamLocations { get; }
        public bool SupportsFriendLocations { get; }
        public bool SupportsSpectatorCamera { get; }
        public bool SupportsSocialNotices { get; }
        public bool SupportsRoomVoice { get; }
        public bool SupportsVoiceFloor { get; }
        public bool SupportsSpectatorCounts { get; }
        public bool SupportsFeedClicks {get;}
        public bool SupportsHeldFeed80 {get;}
        public int MaxLatestPayloadBytes => DatagramReliableChannel.MaxMessageBytes;
        public RoomActor Room { get; }
        public uint ConnectionId { get; }
        public IPEndPoint Remote { get; }
        internal Task SendCompletion => sendLoop;

        private static IPAddress CanonicalAddress(IPAddress address)
            => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

        public bool Matches(IPEndPoint endpoint) => endpoint.Port == Remote.Port &&
            CanonicalAddress(endpoint.Address).Equals(CanonicalAddress(Remote.Address));
        public void ObserveHandshake(DatagramPacket packet) { lock (gate) { channel.Receive(packet, NowMillis()); ObserveReliableBacklog(); } }

        internal bool Enqueue(byte[] bytes, RuntimeSendReason reason, RuntimeAppClass kind)
        {
            if (bytes is null || bytes.Length == 0 || Lifetime.IsCancellationRequested || host.lifetime.IsCancellationRequested) return false;
            bool accepted;
            lock (outboundGate)
            {
                accepted = queuedBytes + bytes.Length <= MaxQueuedBytes && outbound.Writer.TryWrite(new(bytes, reason, kind));
                if (accepted) { queuedBytes += bytes.Length; RuntimeMetrics.Queued(bytes.Length, reason, kind, Stopwatch.GetTimestamp()); }
                else RuntimeMetrics.QueueRejected(bytes.Length, reason, kind);
            }
            if (!accepted) { Stop("udp_send_queue_limit"); return false; }
            host.trace?.Record("send_queued", Remote, bytes);
            return true;
        }

        private async Task SendLoopAsync()
        {
            try
            {
                while (await outbound.Reader.WaitToReadAsync(Lifetime.Token).ConfigureAwait(false))
                    while (true)
                    {
                        OutgoingDatagram next;
                        lock (outboundGate) { if (!outbound.Reader.TryRead(out next)) break; RuntimeMetrics.SendStarted(); }
                        var bytes = next.Bytes; bool completed = false;
                        try
                        {
                            await host.socket.SendAsync(bytes, bytes.Length, Remote).ConfigureAwait(false);
                            completed = true;
                            host.trace?.Record("send_completed", Remote, bytes);
                        }
                        catch (Exception error) when (error is SocketException or ObjectDisposedException)
                        {
                            host.trace?.Record("send_failed", Remote, bytes);
                            if (!Lifetime.IsCancellationRequested && !host.lifetime.IsCancellationRequested) Stop("udp_send_failed");
                            return;
                        }
                        finally { lock (outboundGate) { queuedBytes -= bytes.Length;
                            RuntimeMetrics.Removed(bytes.Length, next.Reason, next.Kind, completed ? "completed" : "failed"); } }
                    }
            }
            catch (OperationCanceledException) when (Lifetime.IsCancellationRequested || host.lifetime.IsCancellationRequested) { }
            finally
            {
                outbound.Writer.TryComplete();
                lock (outboundGate) while (outbound.Reader.TryRead(out var next)) { queuedBytes -= next.Bytes.Length;
                    RuntimeMetrics.Removed(next.Bytes.Length, next.Reason, next.Kind, "abandoned"); }
                RuntimeMetrics.Close();
            }
        }

        public bool Send(byte[] bytes)
            => Send(bytes, RuntimeAppClass.Other);
        public bool Send(byte[] bytes, RuntimeAppClass kind)
        {
            if (bytes is null || bytes.Length > MaxPayloadBytes || Lifetime.IsCancellationRequested) return false;
            lock (gate)
            {
                try
                {
                    channel.SendMessage(bytes, NowMillis(), sendPackets, (uint)kind);
                    ObserveReliableBacklog();
                    lastAckSent = Stopwatch.GetTimestamp();
                    foreach (var packet in sendPackets) if (!SendTransmission(packet)) return false;
                    RuntimeMetrics.AppAccepted(bytes.Length, kind);
                    return true;
                }
                catch (InvalidDataException error) { Stop(error.Message); return false; }
            }
        }

        public bool SendLatest(byte[] bytes)
            => SendLatest(bytes, RuntimeAppClass.Other);
        public bool SendLatest(byte[] bytes, RuntimeAppClass kind)
        {
            if (bytes is null || bytes.Length > MaxLatestPayloadBytes || Lifetime.IsCancellationRequested) return false;
            lock (gate)
            {
                try
                {
                    latestChannel.SendMessage(bytes, latestSendPackets);
                    foreach (var packet in latestSendPackets) if (!host.Send(this, packet, RuntimeSendReason.LatestState, kind)) return false;
                    RuntimeMetrics.AppAccepted(bytes.Length, kind);
                    return true;
                }
                catch (InvalidDataException error) { Stop(error.Message); return false; }
            }
        }

        public void SendHandshakeAck()
        {
            if (Volatile.Read(ref admitted) == 0) return;
            lock (gate)
            {
                var packet = channel.Send(channel.GapReportsEnabled ? DatagramGapReport.Capability() : Array.Empty<byte>(), DatagramProtocol.FlagHandshakeAck, NowMillis());
                lastAckSent = Stopwatch.GetTimestamp(); host.Send(this, packet, RuntimeSendReason.HandshakeAck, RuntimeAppClass.Hello);
            }
        }

        public void MarkAdmitted() => Volatile.Write(ref admitted, 1);

        internal void Receive(DatagramPacket packet)
        {
            if (Volatile.Read(ref admitted) == 0 || Lifetime.IsCancellationRequested) return;
            // The latest-control lane has no ACK/window dependency on reliable
            // split traffic. It admits only a small, complete control envelope;
            // invalid payloads cannot advance its datagram sequence either.
            if ((packet.Flags & DatagramProtocol.FlagUnreliable) != 0)
            {
                if (!SupportsIndependentControls || packet.Flags != DatagramProtocol.FlagUnreliable ||
                    packet.Payload.Length == 0 || packet.Payload.Length > MaxControlPayloadBytes) return;
                try
                {
                    var control = Envelope.Parser.ParseFrom(packet.Payload);
                    if (control.PayloadCase != Envelope.PayloadOneofCase.Control) return;
                    lock (gate)
                    {
                        if (!controlChannel.Receive(packet, controlDelivered) || controlDelivered.Count == 0) return;
                    }
                    RuntimeMetrics.AppReceived(packet.Payload.Length);
                    Room.Receive(Id, control);
                }
                catch (InvalidProtocolBufferException) { Stop("invalid_udp_envelope"); }
                return;
            }
            try
            {
                lock (gate)
                {
                    long now = NowMillis();
                    channel.Receive(packet, delivered, now);
                    ObserveReliableBacklog();
                    if (channel.HasFastRetries)
                    {
                        channel.Retry(now, retryPackets);
                        foreach (var item in retryPackets) SendTransmission(item);
                    }
                    if ((packet.Flags & DatagramProtocol.FlagReliable) != 0) SendAckLocked();
                }
            }
            catch (InvalidDataException error) { Stop(error.Message); return; }
            foreach (var payload in delivered)
            {
                if (payload.Length == 0) continue;
                try
                {
                    var message = Envelope.Parser.ParseFrom(payload);
                    RuntimeMetrics.AppReceived(payload.Length);
                    if (message.PayloadCase == Envelope.PayloadOneofCase.Control) { Stop("control_requires_latest_lane"); return; }
                    if (!Room.Receive(Id, message)) { Stop("room_input_queue_limit"); return; }
                }
                catch (InvalidProtocolBufferException) { Stop("invalid_udp_envelope"); return; }
            }
        }

        internal void Pump()
        {
            if (Volatile.Read(ref admitted) == 0 || Lifetime.IsCancellationRequested) return;
            lock (gate)
            {
                long now = Stopwatch.GetTimestamp();
                try
                {
                    channel.Retry(NowMillis(), retryPackets);
                    foreach (var item in retryPackets) SendTransmission(item);
                }
                catch (InvalidDataException error) { Stop(error.Message); return; }
                if ((now - lastAckSent) >= Stopwatch.Frequency * .05) SendAckLocked();
            }
        }

        private void SendAckLocked()
        {
            var packet = channel.Send(Array.Empty<byte>(), DatagramProtocol.FlagAckOnly, NowMillis());
            lastAckSent = Stopwatch.GetTimestamp(); host.Send(this, packet, RuntimeSendReason.AckOnly, RuntimeAppClass.Other);
        }

        private bool SendTransmission(DatagramTransmission transmission)
            => host.Send(this, transmission.Bytes, transmission.Reason switch {
                DatagramTransmissionReason.RetryRto => RuntimeSendReason.RetryRto,
                DatagramTransmissionReason.RetryFast => RuntimeSendReason.RetryFast,
                _ => RuntimeSendReason.FirstReliable }, (RuntimeAppClass)transmission.AppTag);

        private void ObserveReliableBacklog()
        {
            peakPendingDatagrams = Math.Max(peakPendingDatagrams, channel.PendingCount);
            peakBufferedDatagrams = Math.Max(peakBufferedDatagrams, channel.BufferedCount);
            peakPendingPayloadBytes = Math.Max(peakPendingPayloadBytes, channel.PendingPayloadBytes);
            peakBufferedPayloadBytes = Math.Max(peakBufferedPayloadBytes, channel.BufferedPayloadBytes);
        }

        private static long NowMillis() => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);

        public void Stop(string reason)
        {
            if (Interlocked.Exchange(ref stopped, 1) != 0) return;
            if (reason != "disconnected" && reason != "udp_host_stopped" && reason != "replaced_session" &&
                reason != "admission_rejected" && reason != "connection_id_collision")
            {
                int pending, buffered, rtt, rto; long retries;
                lock (gate) { pending=channel.PendingCount; buffered=channel.BufferedCount;
                    rtt=channel.SmoothedRttMillis; rto=channel.RetryTimeoutMillis; retries=channel.Retransmissions; }
                host.logger.LogWarning("udp_peer_closed room={RoomId} peer={Peer} connection={ConnectionId} reason={Reason} pending={Pending} buffered={Buffered} rtt_ms={Rtt} rto_ms={Rto} retries={Retries}",
                    Room.Spec.RoomId, Id, ConnectionId, reason, pending, buffered, rtt, rto, retries);
            }
            CloseReason ??= reason; Lifetime.Cancel(); outbound.Writer.TryComplete(); host.Remove(this);
        }
    }
}
