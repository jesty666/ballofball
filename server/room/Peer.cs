using System.Net.WebSockets;
using System.Threading.Channels;

namespace Ball.RoomServer;

public sealed class Peer : IRoomPeer
{
    private readonly WebSocket socket;
    private readonly record struct Outgoing(byte[] Bytes, RuntimeAppClass Kind);
    public const int MaxEnvelopeBytes = IRoomPeer.MaxEnvelopeBytes;
    private const int MaxQueuedBytes = 4 * 1024 * 1024;
    private readonly Channel<Outgoing> outgoing = Channel.CreateBounded<Outgoing>(new BoundedChannelOptions(128)
        { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly Channel<Outgoing> priority = Channel.CreateBounded<Outgoing>(new BoundedChannelOptions(32)
        { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly SemaphoreSlim sendSignal = new(0);
    private readonly object sendGate = new();
    private int queuedBytes;
    private int stopped;
    public Guid Id { get; } = Guid.NewGuid();
    public RuntimePeerMetrics RuntimeMetrics { get; }
    public Peer(WebSocket socket, RuntimeTransportRegistry? runtimeRegistry = null)
    { this.socket = socket; RuntimeMetrics = new(runtimeRegistry ?? new RuntimeTransportRegistry(), Id, "ws", "not_observed"); }
    public CancellationTokenSource Lifetime { get; } = new();
    public string? CloseReason { get; private set; }
    public int MaxPayloadBytes => MaxEnvelopeBytes;
    public bool SupportsLatestState => false;
    public bool SupportsCompactDeltas { get; set; }
    public bool SupportsIndependentControls { get; set; }
    public bool SupportsOwnedPrediction { get; set; }
    public bool SupportsPhysicsPolicies { get; set; }
    public bool SupportsNativeSteering { get; set; }
    public bool SupportsVirusCapacityV1 { get; set; }
    public bool SupportsActionBirths { get; set; }
    public bool SupportsPackedOwnedPhysics { get; set; }
    public bool SupportsEnemyBodyIngestions { get; set; }
    public bool SupportsMatchFeedback { get; set; }
    public bool SupportsTeamLocations { get; set; }
    public bool SupportsFriendLocations { get; set; }
    public bool SupportsSpectatorCamera { get; set; }
    public bool SupportsSocialNotices { get; set; }
    public bool SupportsRoomVoice { get; set; }
    public bool SupportsVoiceFloor { get; set; }
    public bool SupportsSpectatorCounts { get; set; }
    public bool SupportsFeedClicks {get;set;}
    public bool SupportsHeldFeed80 {get;set;}
    public int MaxLatestPayloadBytes => MaxEnvelopeBytes;

    public bool Send(byte[] bytes)
        => Send(bytes, RuntimeAppClass.Other);
    public bool Send(byte[] bytes, RuntimeAppClass kind) => Enqueue(outgoing.Writer, bytes, kind);

    public bool SendPriority(byte[] bytes)
        => SendPriority(bytes, RuntimeAppClass.Other);
    public bool SendPriority(byte[] bytes, RuntimeAppClass kind) => Enqueue(priority.Writer, bytes, kind);

    private bool Enqueue(ChannelWriter<Outgoing> writer, byte[] bytes, RuntimeAppClass kind)
    {
        lock (sendGate)
        {
            if (stopped != 0 || Lifetime.IsCancellationRequested || bytes.Length > MaxEnvelopeBytes) return false;
            if (queuedBytes + bytes.Length > MaxQueuedBytes || !writer.TryWrite(new Outgoing(bytes, kind)))
            { RuntimeMetrics.QueueRejected(bytes.Length, RuntimeSendReason.WebSocket, kind); Stop("send_queue_limit"); return false; }
            queuedBytes += bytes.Length;
            RuntimeMetrics.Queued(bytes.Length, RuntimeSendReason.WebSocket, kind, System.Diagnostics.Stopwatch.GetTimestamp());
            RuntimeMetrics.AppAccepted(bytes.Length, kind);
            sendSignal.Release();
            return true;
        }
    }

    public bool SendLatest(byte[] bytes) => Send(bytes);
    public bool SendLatest(byte[] bytes, RuntimeAppClass kind) => Send(bytes, kind);

    public void Stop(string reason)
    {
        lock (sendGate)
        {
            if (stopped != 0) return;
            stopped = 1;
            CloseReason ??= reason;
            Lifetime.Cancel(); outgoing.Writer.TryComplete(); priority.Writer.TryComplete();
        }
    }

    public async Task RunSendAsync()
    {
        try
        {
            int priorityBurst = 0;
            while (!Lifetime.IsCancellationRequested)
            {
                lock (sendGate)
                    if (outgoing.Reader.Count == 0 && priority.Reader.Count == 0) priorityBurst = 0;
                await sendSignal.WaitAsync(Lifetime.Token);
                Outgoing next;
                lock (sendGate)
                {
                    if (priorityBurst < 8 && priority.Reader.TryRead(out next)) priorityBurst++;
                    else if (outgoing.Reader.TryRead(out next)) priorityBurst = 0;
                    else if (priority.Reader.TryRead(out next)) priorityBurst = 1;
                    else continue;
                }
                var bytes = next.Bytes;
                RuntimeMetrics.SendStarted(); bool completed = false;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try { await socket.SendAsync(bytes, WebSocketMessageType.Binary, true, timeout.Token); completed = true; }
                finally { lock (sendGate) { queuedBytes -= bytes.Length;
                    RuntimeMetrics.Removed(bytes.Length, RuntimeSendReason.WebSocket, next.Kind, completed ? "completed" : "failed"); } }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException)
        { Stop("send_failed"); }
        finally
        {
            lock (sendGate)
            {
                Stop("send_loop_ended");
                while (outgoing.Reader.TryRead(out var next)) { queuedBytes -= next.Bytes.Length; RuntimeMetrics.Removed(next.Bytes.Length, RuntimeSendReason.WebSocket, next.Kind, "abandoned"); }
                while (priority.Reader.TryRead(out var next)) { queuedBytes -= next.Bytes.Length; RuntimeMetrics.Removed(next.Bytes.Length, RuntimeSendReason.WebSocket, next.Kind, "abandoned"); }
                sendSignal.Dispose();
            }
            RuntimeMetrics.Close();
        }
    }

    public async Task<byte[]?> ReceiveAsync(CancellationToken cancellation)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, Lifetime.Token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var result = await socket.ReceiveAsync(chunk, linked.Token);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            if (result.MessageType != WebSocketMessageType.Binary) throw new InvalidDataException("Binary protocol required");
            if (buffer.Length + result.Count > MaxEnvelopeBytes) throw new InvalidDataException("Envelope too large");
            buffer.Write(chunk, 0, result.Count);
            if (result.EndOfMessage) { RuntimeMetrics.AppReceived((int)buffer.Length); return buffer.ToArray(); }
        }
    }
}
