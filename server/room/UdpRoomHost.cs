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
    private readonly ConcurrentDictionary<uint, UdpPeer> peers = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task receiveLoop;
    private readonly Task retryLoop;
    public const int DefaultRetryPumpMillis = 10;
    public int RetryPumpMillis { get; }
    private long retryPumps, retryPeerVisits, retryPumpTicks, retryPumpOverruns;
    private readonly long startedAt = Stopwatch.GetTimestamp();
    private readonly double startedCpuMillis = ReadCpuMillis();
    private readonly long startedAllocated = GC.GetTotalAllocatedBytes();
    private int stopped;
    private long recoverableSocketErrors;
    private readonly UdpTraceBuffer? trace;

    public UdpRoomHost(int port, RoomRegistry registry, Admission admission, ILogger logger, UdpTraceBuffer? trace = null,
        int retryPumpMillis = DefaultRetryPumpMillis)
    {
        if (retryPumpMillis < 5 || retryPumpMillis > 50) throw new ArgumentOutOfRangeException(nameof(retryPumpMillis));
        RetryPumpMillis = retryPumpMillis;
        this.registry = registry; this.admission = admission; this.logger = logger;
        this.trace = trace;
        socket = new UdpClient(new IPEndPoint(IPAddress.Any, port));
        Port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
        receiveLoop = ReceiveLoopAsync(); retryLoop = RetryLoopAsync();
    }

    public int Port { get; }
    public long RecoverableSocketErrors => Interlocked.Read(ref recoverableSocketErrors);
    public object RetryMetrics => new { retryPumpMillis = RetryPumpMillis,
        pumps = Interlocked.Read(ref retryPumps), peerVisits = Interlocked.Read(ref retryPeerVisits),
        pumpWorkMillis = Interlocked.Read(ref retryPumpTicks) * 1000.0 / Stopwatch.Frequency,
        pumpOverruns = Interlocked.Read(ref retryPumpOverruns),
        elapsedSeconds = Stopwatch.GetElapsedTime(startedAt).TotalSeconds,
        processCpuMillis = ReadCpuMillis() - startedCpuMillis,
        processAllocatedBytes = GC.GetTotalAllocatedBytes() - startedAllocated };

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
                if (!DatagramProtocol.TryDecode(datagram.Buffer, out var packet) || packet.ConnectionId == 0) continue;
                if ((packet.Flags & DatagramProtocol.FlagHandshake) != 0)
                {
                    await AcceptHandshakeAsync(datagram.RemoteEndPoint, packet).ConfigureAwait(false);
                    continue;
                }
                if (!peers.TryGetValue(packet.ConnectionId, out var peer) || !peer.Matches(datagram.RemoteEndPoint)) continue;
                trace?.Record("received", datagram.RemoteEndPoint, datagram.Buffer);
                peer.Receive(packet);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { logger.LogError(error, "UDP room host stopped receiving"); }
    }

    private async Task AcceptHandshakeAsync(IPEndPoint remote, DatagramPacket packet)
    {
        if ((packet.Flags & DatagramProtocol.FlagReliable) == 0 || packet.Sequence != 0 ||
            (packet.Flags & (DatagramProtocol.FlagFragment | DatagramProtocol.FlagAckOnly |
                DatagramProtocol.FlagHandshakeAck | DatagramProtocol.FlagClose)) != 0) return;
        if (peers.TryGetValue(packet.ConnectionId, out var existing))
        {
            if (existing.Matches(remote)) existing.SendHandshakeAck();
            return;
        }
        if (peers.Count >= MaxPeers) return;
        Envelope hello;
        try { hello = Envelope.Parser.ParseFrom(packet.Payload); }
        catch (InvalidProtocolBufferException) { return; }
        if (hello.ProtocolVersion != 1 || hello.PayloadCase != Envelope.PayloadOneofCase.Hello) return;
        var room = registry.Find(hello.RoomId);
        if (room is null || hello.RoomGeneration != room.Spec.RoomGeneration) return;
        AdmissionClaims claims;
        try { claims = admission.Verify(hello.Hello.Ticket); }
        catch (Exception error) when (error is InvalidDataException or FormatException or System.Text.Json.JsonException) { return; }
        if (claims.RoomId != hello.RoomId || claims.RoomGeneration != hello.RoomGeneration) return;
        var peer = new UdpPeer(this, room, packet.ConnectionId, remote, hello.Hello.LatestState, hello.Hello.CompactDeltas, hello.Hello.TimedDatagrams, hello.Hello.GapReports);
        peer.ObserveHandshake(packet);
        if (!peers.TryAdd(packet.ConnectionId, peer)) { peer.Stop("connection_id_collision"); return; }
        if (!await room.AttachAsync(peer, claims, lifetime.Token).ConfigureAwait(false))
        { Remove(peer); return; }
        peer.SendHandshakeAck();
    }

    internal bool Send(UdpPeer peer, byte[] bytes)
    {
        if (lifetime.IsCancellationRequested) return false;
        return peer.Enqueue(bytes);
    }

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
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        lifetime.Cancel(); socket.Dispose();
        var active = peers.Values.ToArray();
        foreach (var peer in active) peer.Stop("udp_host_stopped");
        try { await Task.WhenAll(new[] { receiveLoop, retryLoop }.Concat(active.Select(peer => peer.SendCompletion))).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        lifetime.Dispose();
    }

    public sealed class UdpPeer : IRoomPeer
    {
        private readonly UdpRoomHost host;
        private readonly object gate = new();
        private readonly DatagramReliableChannel channel;
        private readonly DatagramLatestChannel latestChannel;
        private readonly List<byte[]> delivered = new();
        private readonly List<byte[]> sendPackets = new();
        private readonly List<byte[]> retryPackets = new();
        private readonly Channel<byte[]> outbound = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(2048)
            { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
        private readonly object outboundGate = new();
        private readonly Task sendLoop;
        private int queuedBytes;
        private const int MaxQueuedBytes = 4 * 1024 * 1024;
        private long lastAckSent;
        private int stopped;
        public UdpPeer(UdpRoomHost host, RoomActor room, uint connectionId, IPEndPoint remote, bool latestState = false, bool compactDeltas = false, bool timedDatagrams = false, bool gapReports = false)
        { this.host = host; Room = room; ConnectionId = connectionId; Remote = remote;
            SupportsLatestState = latestState;
            SupportsCompactDeltas = compactDeltas;
            channel = new DatagramReliableChannel(connectionId, timed: timedDatagrams, gapReports: gapReports); latestChannel = new DatagramLatestChannel(connectionId);
            sendLoop = SendLoopAsync(); }
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes => DatagramReliableChannel.MaxMessageBytes;
        public bool SupportsLatestState { get; }
        public bool SupportsCompactDeltas { get; }
        public int MaxLatestPayloadBytes => DatagramReliableChannel.MaxMessageBytes;
        public RoomActor Room { get; }
        public uint ConnectionId { get; }
        public IPEndPoint Remote { get; }
        internal Task SendCompletion => sendLoop;

        public bool Matches(IPEndPoint endpoint) => endpoint.Address.Equals(Remote.Address) && endpoint.Port == Remote.Port;
        public void ObserveHandshake(DatagramPacket packet) { lock (gate) channel.Receive(packet, NowMillis()); }

        internal bool Enqueue(byte[] bytes)
        {
            if (bytes is null || bytes.Length == 0 || Lifetime.IsCancellationRequested || host.lifetime.IsCancellationRequested) return false;
            bool accepted;
            lock (outboundGate)
            {
                accepted = queuedBytes + bytes.Length <= MaxQueuedBytes && outbound.Writer.TryWrite(bytes);
                if (accepted) queuedBytes += bytes.Length;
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
                    while (outbound.Reader.TryRead(out var bytes))
                    {
                        try
                        {
                            await host.socket.SendAsync(bytes, bytes.Length, Remote).ConfigureAwait(false);
                            host.trace?.Record("send_completed", Remote, bytes);
                        }
                        catch (Exception error) when (error is SocketException or ObjectDisposedException)
                        {
                            host.trace?.Record("send_failed", Remote, bytes);
                            if (!Lifetime.IsCancellationRequested && !host.lifetime.IsCancellationRequested) Stop("udp_send_failed");
                            return;
                        }
                        finally { lock (outboundGate) queuedBytes -= bytes.Length; }
                    }
            }
            catch (OperationCanceledException) when (Lifetime.IsCancellationRequested || host.lifetime.IsCancellationRequested) { }
            finally
            {
                outbound.Writer.TryComplete();
                lock (outboundGate) while (outbound.Reader.TryRead(out var bytes)) queuedBytes -= bytes.Length;
            }
        }

        public bool Send(byte[] bytes)
        {
            if (bytes is null || bytes.Length > MaxPayloadBytes || Lifetime.IsCancellationRequested) return false;
            lock (gate)
            {
                try
                {
                    channel.SendMessage(bytes, NowMillis(), sendPackets);
                    lastAckSent = Stopwatch.GetTimestamp();
                    foreach (var packet in sendPackets) if (!host.Send(this, packet)) return false;
                    return true;
                }
                catch (InvalidDataException error) { Stop(error.Message); return false; }
            }
        }

        public bool SendLatest(byte[] bytes)
        {
            if (bytes is null || bytes.Length > MaxLatestPayloadBytes || Lifetime.IsCancellationRequested) return false;
            lock (gate)
            {
                try
                {
                    latestChannel.SendMessage(bytes, sendPackets);
                    foreach (var packet in sendPackets) if (!host.Send(this, packet)) return false;
                    return true;
                }
                catch (InvalidDataException error) { Stop(error.Message); return false; }
            }
        }

        public void SendHandshakeAck()
        {
            lock (gate)
            {
                var packet = channel.Send(channel.GapReportsEnabled ? DatagramGapReport.Capability() : Array.Empty<byte>(), DatagramProtocol.FlagHandshakeAck, NowMillis());
                lastAckSent = Stopwatch.GetTimestamp(); host.Send(this, packet);
            }
        }

        internal void Receive(DatagramPacket packet)
        {
            try
            {
                lock (gate)
                {
                    long now = NowMillis();
                    channel.Receive(packet, delivered, now);
                    if (channel.HasFastRetries)
                    {
                        channel.Retry(now, retryPackets);
                        foreach (var bytes in retryPackets) host.Send(this, bytes);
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
                    if (!Room.Receive(Id, message)) { Stop("room_input_queue_limit"); return; }
                }
                catch (InvalidProtocolBufferException) { Stop("invalid_udp_envelope"); return; }
            }
        }

        internal void Pump()
        {
            lock (gate)
            {
                long now = Stopwatch.GetTimestamp();
                try
                {
                    channel.Retry(NowMillis(), retryPackets);
                    foreach (var bytes in retryPackets) host.Send(this, bytes);
                }
                catch (InvalidDataException error) { Stop(error.Message); return; }
                if ((now - lastAckSent) >= Stopwatch.Frequency * .05) SendAckLocked();
            }
        }

        private void SendAckLocked()
        {
            var packet = channel.Send(Array.Empty<byte>(), DatagramProtocol.FlagAckOnly, NowMillis());
            lastAckSent = Stopwatch.GetTimestamp(); host.Send(this, packet);
        }

        private static long NowMillis() => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);

        public void Stop(string reason)
        {
            if (Interlocked.Exchange(ref stopped, 1) != 0) return;
            if (reason != "disconnected" && reason != "udp_host_stopped" && reason != "replaced_session")
                host.logger.LogWarning("UDP peer closed: {ConnectionId} {Reason} pending={Pending}", ConnectionId, reason, channel.PendingCount);
            CloseReason ??= reason; Lifetime.Cancel(); outbound.Writer.TryComplete(); host.Remove(this);
        }
    }
}
