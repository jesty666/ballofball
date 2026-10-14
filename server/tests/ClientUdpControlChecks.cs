using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Ball.Network;

internal static class ClientUdpControlChecks
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool condition, string reason)
    { if (!condition) throw new InvalidOperationException(reason); }

    public static async Task Run()
    {
        await CheckBurstAndDuplicate();
        await CheckGapDoesNotBlockReceive();
        await CheckExplicitGapDoesNotBlockReceive();
        await CheckCancelWhileBlocked();
        Console.WriteLine("CLIENT_UDP_CONTROL_CHECKS PASS bounded_ack_burst latest_cumulative_ack duplicate_reack idle_wake fast_gap_receive_progress explicit_gap_receive_progress cancel_blocked_worker");
    }

    private static async Task CheckBurstAndDuplicate()
    {
        using var fixture = new Fixture();
        await fixture.SendLock.WaitAsync();
        fixture.Start();
        for (int i = 0; i < 96; i++) await fixture.SendReliable();
        await fixture.WaitForAck(95);
        fixture.SendLock.Release();
        var ack = await fixture.Receive();
        Check(ack.Flags == (DatagramProtocol.FlagAckOnly | DatagramProtocol.FlagAckValid) && ack.Acknowledgement == 95,
            "Burst ACK did not report the current cumulative receive window");
        using (var quiet = new CancellationTokenSource(120))
        {
            try { await fixture.Server.ReceiveAsync(quiet.Token); throw new InvalidOperationException("ACK burst queued redundant sends behind the lock"); }
            catch (OperationCanceledException) when (quiet.IsCancellationRequested) { }
        }
        // A lost ACK must still be recoverable when the server retries a duplicate.
        await fixture.SendReliable(duplicate: true);
        Check((await fixture.Receive()).Acknowledgement == 95, "Duplicate reliable packet did not trigger a fresh ACK");
        await fixture.SendReliable();
        Check((await fixture.Receive()).Acknowledgement == 96, "Idle control worker lost its wake");
        await fixture.Stop();
    }

    private static async Task CheckGapDoesNotBlockReceive()
    {
        using var fixture = new Fixture();
        await fixture.SendLock.WaitAsync();
        fixture.Start();
        var remote = new DatagramReliableChannel(Fixture.ConnectionId);
        byte[][] outbound;
        lock (fixture.Gate)
            outbound = Enumerable.Range(0, 4).Select(i => fixture.Channel.Send([(byte)i], DatagramProtocol.FlagReliable, fixture.Now)).ToArray();
        // Confirm three later packets while losing sequence zero to expose a fast retry.
        for (int i = 1; i < 4; i++) remote.Receive(Decode(outbound[i]));
        await fixture.Send(remote.Send([], DatagramProtocol.FlagAckOnly, fixture.Now));
        await fixture.SendReliable();
        await fixture.WaitForAck(0);
        fixture.SendLock.Release();
        bool recovered = false, acknowledged = false;
        for (int i = 0; i < 2; i++)
        {
            var packet = await fixture.Receive();
            acknowledged |= (packet.Flags & DatagramProtocol.FlagAckOnly) != 0 && packet.Acknowledgement == 0;
            if ((packet.Flags & DatagramProtocol.FlagReliable) != 0)
            {
                Check(packet.Sequence == 0, "Fast gap retried a confirmed tail");
                var delivered = remote.Receive(packet);
                Check(delivered.Count == 4 && delivered.Select(value => value[0]).SequenceEqual(new byte[] { 0, 1, 2, 3 }),
                    "Fast gap retry changed ordered delivery");
                recovered = true;
            }
        }
        Check(recovered && acknowledged, "Control worker omitted the ACK or the fast retry");
        Check(fixture.Channel.FastRetransmissions == 1, "Fast retry was duplicated");
        await fixture.Stop();
    }

    private static async Task CheckCancelWhileBlocked()
    {
        using var fixture = new Fixture();
        await fixture.SendLock.WaitAsync();
        fixture.Start();
        await fixture.SendReliable();
        await fixture.WaitForAck(0);
        await fixture.Stop();
        fixture.SendLock.Release();
    }

    private static async Task CheckExplicitGapDoesNotBlockReceive()
    {
        using var fixture = new Fixture();
        fixture.Channel.EnableGapReports();
        await fixture.SendLock.WaitAsync();
        fixture.Start();
        var remote = new DatagramReliableChannel(Fixture.ConnectionId, gapReports: true);
        byte[][] outbound;
        lock (fixture.Gate)
            outbound = Enumerable.Range(0, 2).Select(i => fixture.Channel.Send([(byte)i], DatagramProtocol.FlagReliable, fixture.Now)).ToArray();
        remote.Receive(Decode(outbound[1]));
        await fixture.Send(remote.Send([], DatagramProtocol.FlagAckOnly, fixture.Now));
        // Receipt of a separate inbound packet must continue while sending the
        // requested retry is blocked, just like the existing ACK worker path.
        await fixture.SendReliable();
        await fixture.WaitForAck(0);
        fixture.SendLock.Release();
        bool recovered = false, acknowledged = false;
        for (int i = 0; i < 2; i++)
        {
            var packet = await fixture.Receive();
            if ((packet.Flags & DatagramProtocol.FlagAckOnly) != 0) acknowledged = packet.Acknowledgement == 0;
            if ((packet.Flags & DatagramProtocol.FlagReliable) != 0)
            {
                Check(packet.Sequence == 0 && remote.Receive(packet).Count == 2, "Explicit gap did not recover the ordered head");
                recovered = true;
            }
        }
        Check(recovered && acknowledged && fixture.Channel.ExplicitGapRequests == 1,
            "Explicit gap blocked receive progress or omitted control work");
        await fixture.Stop();
    }

    private static DatagramPacket Decode(byte[] bytes)
    {
        Check(DatagramProtocol.TryDecode(bytes, out var packet), "Fixture packet failed CRC");
        return packet;
    }

    private sealed class Fixture : IDisposable
    {
        public const uint ConnectionId = 0x7144;
        public readonly UdpClient Server = new(new IPEndPoint(IPAddress.Loopback, 0));
        public readonly RoomConnection Connection = new();
        public readonly DatagramReliableChannel Channel = new(ConnectionId);
        public readonly SemaphoreSlim SendLock;
        public readonly object Gate;
        private readonly UdpClient client = new(AddressFamily.InterNetwork);
        private readonly DatagramReliableChannel remote = new(ConnectionId);
        private byte[]? lastReliable;
        private Task receive = Task.CompletedTask, control = Task.CompletedTask;
        private IPEndPoint ClientEndpoint => (IPEndPoint)client.Client.LocalEndPoint!;
        public long Now => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);

        public Fixture()
        {
            client.Connect((IPEndPoint)Server.Client.LocalEndPoint!);
            typeof(RoomConnection).GetField("udpSocket", Private)!.SetValue(Connection, client);
            typeof(RoomConnection).GetField("udpTransport", Private)!.SetValue(Connection, true);
            typeof(RoomConnection).GetField("udpConnectionId", Private)!.SetValue(Connection, ConnectionId);
            typeof(RoomConnection).GetField("udpChannel", Private)!.SetValue(Connection, Channel);
            SendLock = (SemaphoreSlim)typeof(RoomConnection).GetField("sendLock", Private)!.GetValue(Connection)!;
            Gate = typeof(RoomConnection).GetField("udpGate", Private)!.GetValue(Connection)!;
        }

        public void Start()
        {
            receive = (Task)typeof(RoomConnection).GetMethod("ReceiveLoopAsync", Private)!.Invoke(Connection, null)!;
            control = (Task)typeof(RoomConnection).GetMethod("RetryUdpLoopAsync", Private)!.Invoke(Connection, null)!;
        }

        public async Task Send(byte[] bytes) => await Server.SendAsync(bytes, ClientEndpoint);
        public Task SendReliable(bool duplicate = false)
        {
            if (!duplicate) lastReliable = remote.Send([], DatagramProtocol.FlagReliable, Now);
            return Send(lastReliable!);
        }
        public async Task<DatagramPacket> Receive()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            return Decode((await Server.ReceiveAsync(timeout.Token)).Buffer);
        }
        public async Task WaitForAck(ushort expected)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(2))
            {
                lock (Gate)
                {
                    var ack = Decode(Channel.Send([], DatagramProtocol.FlagAckOnly, Now));
                    if ((ack.Flags & DatagramProtocol.FlagAckValid) != 0 && ack.Acknowledgement == expected) return;
                }
                await Task.Delay(1);
            }
            throw new InvalidOperationException("Client receive loop stopped behind the send lock before ACK " + expected);
        }
        public async Task Stop()
        {
            Connection.Dispose();
            await Task.WhenAll(receive, control).WaitAsync(TimeSpan.FromSeconds(2));
            Check(Connection.Failure == null, "Fixture reported unexpected connection failure: " + Connection.Failure);
        }
        public void Dispose() { Connection.Dispose(); Server.Dispose(); }
    }
}
