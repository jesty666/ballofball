using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Ball.Network;

// Isolated test fixture: impairment applies to reliable datagrams in both directions.
sealed class DatagramLossProxy : IAsyncDisposable
{
    private readonly UdpClient front = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly UdpClient back = new(AddressFamily.InterNetwork);
    private readonly CancellationTokenSource lifetime = new();
    private readonly ConcurrentDictionary<int, Task> delayedSends = new();
    private readonly Task upstream, downstream;
    private readonly bool harsh;
    private IPEndPoint? client;
    private long drops, duplicates, delayed, burstDrops, ackDrops;
    private int delayId;
    public long Drops => Interlocked.Read(ref drops);
    public long Duplicates => Interlocked.Read(ref duplicates);
    public long Delayed => Interlocked.Read(ref delayed);
    public long BurstDrops => Interlocked.Read(ref burstDrops);
    public long AckDrops => Interlocked.Read(ref ackDrops);
    public string? Failure { get; private set; }
    public int Port => ((IPEndPoint)front.Client.LocalEndPoint!).Port;
    public DatagramLossProxy(int port, bool harsh = false)
    {
        this.harsh = harsh;
        back.Connect(IPAddress.Loopback, port);
        upstream = ForwardAsync(true); downstream = ForwardAsync(false);
    }
    private async Task ForwardAsync(bool toServer)
    {
        int reliable = 0, controls = 0;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                UdpReceiveResult result;
                try { result = await (toServer ? front : back).ReceiveAsync(lifetime.Token); }
                catch (SocketException error) when (!lifetime.IsCancellationRequested &&
                    error.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionRefused)
                { continue; }
                if (toServer) client = result.RemoteEndPoint;
                if (!DatagramProtocol.TryDecode(result.Buffer, out var packet)) throw new InvalidDataException("Invalid fixture datagram");
                bool impair = (packet.Flags & (DatagramProtocol.FlagReliable | DatagramProtocol.FlagUnreliable)) != 0;
                if (impair) reliable++;
                bool burst = harsh && impair && reliable % 97 >= 80 && reliable % 97 < 86;
                bool lostAck = harsh && (packet.Flags & DatagramProtocol.FlagAckOnly) != 0 && ++controls % 19 == 0;
                if ((impair && reliable % 17 == 0) || burst || lostAck)
                {
                    Interlocked.Increment(ref drops);
                    if (burst) Interlocked.Increment(ref burstDrops);
                    if (lostAck) Interlocked.Increment(ref ackDrops);
                    continue;
                }
                bool duplicate = impair && reliable % 13 == 0;
                int delay = harsh ? 60 + (impair && reliable % 11 == 0 ? 160 : 0) : impair && reliable % 11 == 0 ? 20 : 0;
                if (delay != 0)
                {
                    if (delayedSends.Count >= 256) throw new InvalidDataException("UDP fixture delayed queue limit");
                    Interlocked.Increment(ref delayed);
                    int id = Interlocked.Increment(ref delayId);
                    var destination = client;
                    var task = DelaySendAsync(toServer, result.Buffer, destination, delay, duplicate);
                    delayedSends.TryAdd(id, task);
                    _ = task.ContinueWith(_ => delayedSends.TryRemove(id, out var removed), TaskScheduler.Default);
                    continue;
                }
                await SendAsync(toServer, result.Buffer, client);
                if (duplicate)
                { await SendAsync(toServer, result.Buffer, client); Interlocked.Increment(ref duplicates); }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException or InvalidDataException)
        { if (!lifetime.IsCancellationRequested) Failure = error.Message; }
    }
    private async Task DelaySendAsync(bool toServer, byte[] bytes, IPEndPoint? destination, int delay, bool duplicate)
    {
        try
        {
            await Task.Delay(delay, lifetime.Token); await SendAsync(toServer, bytes, destination);
            if (duplicate) { await SendAsync(toServer, bytes, destination); Interlocked.Increment(ref duplicates); }
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException)
        { if (!lifetime.IsCancellationRequested) Failure = error.Message; }
    }
    private async Task SendAsync(bool toServer, byte[] bytes, IPEndPoint? destination)
    {
        if (toServer) await back.SendAsync(bytes, lifetime.Token);
        else if (destination != null) await front.SendAsync(bytes, destination, lifetime.Token);
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); front.Dispose(); back.Dispose();
        await Task.WhenAll(upstream, downstream);
        await Task.WhenAll(delayedSends.Values.ToArray());
        lifetime.Dispose();
    }
}
