using System.Net.WebSockets;
using System.Threading.Channels;

namespace Ball.RoomServer;

public sealed class Peer(WebSocket socket) : IRoomPeer
{
    public const int MaxEnvelopeBytes = IRoomPeer.MaxEnvelopeBytes;
    private const int MaxQueuedBytes = 4 * 1024 * 1024;
    private readonly Channel<byte[]> outgoing = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(128)
        { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly Channel<byte[]> priority = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(32)
        { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly SemaphoreSlim sendSignal = new(0);
    private readonly object sendGate = new();
    private int queuedBytes;
    private int stopped;
    public Guid Id { get; } = Guid.NewGuid();
    public CancellationTokenSource Lifetime { get; } = new();
    public string? CloseReason { get; private set; }
    public int MaxPayloadBytes => MaxEnvelopeBytes;
    public bool SupportsLatestState => false;
    public bool SupportsCompactDeltas { get; set; }
    public int MaxLatestPayloadBytes => MaxEnvelopeBytes;

    public bool Send(byte[] bytes)
        => Enqueue(outgoing.Writer, bytes);

    public bool SendPriority(byte[] bytes)
        => Enqueue(priority.Writer, bytes);

    private bool Enqueue(ChannelWriter<byte[]> writer, byte[] bytes)
    {
        lock (sendGate)
        {
            if (stopped != 0 || Lifetime.IsCancellationRequested || bytes.Length > MaxEnvelopeBytes) return false;
            if (queuedBytes + bytes.Length > MaxQueuedBytes || !writer.TryWrite(bytes))
            { Stop("send_queue_limit"); return false; }
            queuedBytes += bytes.Length;
            sendSignal.Release();
            return true;
        }
    }

    public bool SendLatest(byte[] bytes) => Send(bytes);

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
                byte[]? bytes;
                lock (sendGate)
                {
                    if (priorityBurst < 8 && priority.Reader.TryRead(out bytes)) priorityBurst++;
                    else if (outgoing.Reader.TryRead(out bytes)) priorityBurst = 0;
                    else if (priority.Reader.TryRead(out bytes)) priorityBurst = 1;
                    else continue;
                }
                if (bytes is null) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try { await socket.SendAsync(bytes, WebSocketMessageType.Binary, true, timeout.Token); }
                finally { lock (sendGate) queuedBytes -= bytes.Length; }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException)
        { Stop("send_failed"); }
        finally
        {
            lock (sendGate)
            {
                Stop("send_loop_ended");
                while (outgoing.Reader.TryRead(out var bytes)) queuedBytes -= bytes.Length;
                while (priority.Reader.TryRead(out var bytes)) queuedBytes -= bytes.Length;
                sendSignal.Dispose();
            }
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
            if (result.EndOfMessage) return buffer.ToArray();
        }
    }
}
