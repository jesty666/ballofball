using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

// Delays raw TCP bytes in order, including the real WebSocket framing and handshake.
sealed class WeakNetworkProxy(int upstreamPort) : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource lifetime = new();
    private readonly ConcurrentBag<TcpClient> sockets = new();
    private readonly ConcurrentBag<Task> sessions = new();
    private readonly Stopwatch clock = new();
    private Task? accept;
    private long forwardedUp, forwardedDown, heldUp, heldDown, peakQueuedBytes;
    public int Port { get; private set; }
    public object Measurements => new {
        forwardedUpBytes = Interlocked.Read(ref forwardedUp), forwardedDownBytes = Interlocked.Read(ref forwardedDown),
        heldUpChunks = Interlocked.Read(ref heldUp), heldDownChunks = Interlocked.Read(ref heldDown),
        peakQueuedBytes = Interlocked.Read(ref peakQueuedBytes),
        baseDelayMillisPerDirection = 40, jitterMillis = 60,
        uplinkHoldStartSeconds = 6, uplinkHoldEndSeconds = 6.8,
        downlinkHoldStartSeconds = 12, downlinkHoldEndSeconds = 13.6,
        scope = "Ordered raw TCP delay and temporary forwarding stalls; not UDP packet loss."
    };
    public void Start()
    {
        listener.Start(); Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        accept = AcceptAsync();
    }
    public void BeginImpairment() => clock.Restart();
    private async Task AcceptAsync()
    {
        try {
            while (!lifetime.IsCancellationRequested) {
                var downstream = await listener.AcceptTcpClientAsync(lifetime.Token);
                sockets.Add(downstream); sessions.Add(RelayAsync(downstream));
            }
        } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
          catch (SocketException) when (lifetime.IsCancellationRequested) { }
    }
    private async Task RelayAsync(TcpClient downstream)
    {
        using (downstream)
        using (var upstream = new TcpClient())
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token)) {
            sockets.Add(upstream);
            try {
                await upstream.ConnectAsync(IPAddress.Loopback, upstreamPort, linked.Token);
                downstream.NoDelay = upstream.NoDelay = true;
                var up = ForwardAsync(downstream.GetStream(), upstream.GetStream(), true, linked.Token);
                var down = ForwardAsync(upstream.GetStream(), downstream.GetStream(), false, linked.Token);
                await Task.WhenAny(up, down); linked.Cancel();
                await Task.WhenAll(up, down);
            } catch (Exception error) when (error is OperationCanceledException or IOException or SocketException or ObjectDisposedException) { }
        }
    }
    private async Task ForwardAsync(NetworkStream source, NetworkStream target, bool up, CancellationToken cancellation)
    {
        var queue = Channel.CreateUnbounded<(byte[] Bytes, double Due)>();
        long queued = 0;
        async Task ReadAsync() {
            double lastDue = 0;
            int chunkIndex = 0;
            try {
                var buffer = new byte[8192];
                while (true) {
                    int count = await source.ReadAsync(buffer, cancellation);
                    if (count == 0) break;
                    double now = clock.Elapsed.TotalMilliseconds;
                    double due = now + (clock.IsRunning ? 40 + (chunkIndex++ * 37 % 61) : 0);
                    double start = up ? 6000 : 12000, end = up ? 6800 : 13600;
                    if (clock.IsRunning && now >= start && now < end) {
                        due = Math.Max(due, end);
                        if (up) Interlocked.Increment(ref heldUp); else Interlocked.Increment(ref heldDown);
                    }
                    lastDue = Math.Max(lastDue, due);
                    long bytes = Interlocked.Add(ref queued, count);
                    if (bytes > 8 * 1024 * 1024) throw new IOException("Proxy queue overflow");
                    long peak;
                    do { peak = Interlocked.Read(ref peakQueuedBytes); }
                    while (bytes > peak && Interlocked.CompareExchange(ref peakQueuedBytes, bytes, peak) != peak);
                    await queue.Writer.WriteAsync((buffer.AsSpan(0, count).ToArray(), lastDue), cancellation);
                }
            } finally { queue.Writer.TryComplete(); }
        }
        async Task WriteAsync() {
            await foreach (var chunk in queue.Reader.ReadAllAsync(cancellation)) {
                double delay = chunk.Due - clock.Elapsed.TotalMilliseconds;
                if (delay > 0) await Task.Delay(TimeSpan.FromMilliseconds(delay), cancellation);
                await target.WriteAsync(chunk.Bytes, cancellation);
                Interlocked.Add(ref queued, -chunk.Bytes.Length);
                if (up) Interlocked.Add(ref forwardedUp, chunk.Bytes.Length);
                else Interlocked.Add(ref forwardedDown, chunk.Bytes.Length);
            }
        }
        await Task.WhenAll(ReadAsync(), WriteAsync());
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); listener.Stop();
        foreach (var socket in sockets) socket.Dispose();
        if (accept != null) await accept;
        await Task.WhenAll(sessions.ToArray()); lifetime.Dispose();
    }
}
