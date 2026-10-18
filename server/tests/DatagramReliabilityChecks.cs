using System.Net;
using System.Buffers.Binary;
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

internal static class DatagramReliabilityChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static DatagramPacket Decode(byte[] bytes)
    { Check(DatagramProtocol.TryDecode(bytes, out var packet), "Reliability fixture packet invalid"); return packet; }
    private static byte[] Ack(DatagramReliableChannel channel) => channel.Send([], DatagramProtocol.FlagAckOnly, 0);

    public static void Run()
    {
        var sender = new DatagramReliableChannel(1); var receiver = new DatagramReliableChannel(1);
        var packets = Enumerable.Range(0, 70).Select(i => sender.Send([(byte)i], DatagramProtocol.FlagReliable, 0)).ToArray();
        // An uninitialized ACK must not retire reliable sequence zero.
        sender.Receive(Decode(Ack(receiver))); Check(sender.PendingCount == 70, "Empty ACK discarded sequence zero");
        for (int i = 69; i >= 1; i--) Check(receiver.Receive(Decode(packets[i])).Count == 0, "Gap delivered out of order");
        sender.Receive(Decode(Ack(receiver)));
        Check(sender.PendingCount == 39 && receiver.BufferedCount == 69, "Forward selective ACK mismatch");
        var retry = sender.Retry(150);
        Check(retry.Count == 39, "Selective ACK did not suppress confirmed retries");
        var deliveries = new List<byte[]>();
        foreach (var packet in retry) deliveries.AddRange(receiver.Receive(Decode(packet)));
        Check(deliveries.Count == 70 && deliveries.Select(p => (int)p[0]).SequenceEqual(Enumerable.Range(0, 70)), "Long gap recovery lost or duplicated payloads");
        sender.Receive(Decode(Ack(receiver))); Check(sender.PendingCount == 0, "Cumulative ACK left old packets pending");
        Check(receiver.Receive(Decode(packets[0])).Count == 0, "Duplicate action delivered twice");

        sender = new DatagramReliableChannel(2, 65530, 65530); receiver = new DatagramReliableChannel(2, 65530, 65530);
        for (int i = 0; i < 65550; i++)
        {
            for (int control = 0; control < 2; control++) receiver.Receive(Decode(Ack(sender)));
            var packet = sender.Send([(byte)i], DatagramProtocol.FlagReliable, i);
            Check(receiver.Receive(Decode(packet)).Count == 1, "Reliable delivery failed at wrap");
            Check(receiver.Receive(Decode(packet)).Count == 0, "Duplicate survived wrap");
            sender.Receive(Decode(Ack(receiver)));
            Check(sender.PendingCount == 0, "ACK-only consumed reliable sequence");
        }
        var stalled = new DatagramReliableChannel(3);
        stalled.Send([1], DatagramProtocol.FlagReliable, 0);
        for (int i = 1; i < DatagramReliableChannel.MaxAttempts; i++) stalled.Retry(i * DatagramReliableChannel.MaximumRetryMillis);
        try { stalled.Retry(DatagramReliableChannel.MaxAttempts * DatagramReliableChannel.MaximumRetryMillis); throw new InvalidOperationException("Retry limit absent"); }
        catch (InvalidDataException error) when (error.Message == "udp_retransmit_limit") { }
        var bounded = new DatagramReliableChannel(4);
        for (int i = 0; i < DatagramReliableChannel.MaxWindow; i++) bounded.Send([1], DatagramProtocol.FlagReliable, 0);
        try { bounded.Send([1], DatagramProtocol.FlagReliable, 0); throw new InvalidOperationException("Send window unbounded"); }
        catch (InvalidDataException error) when (error.Message == "udp_send_window_limit") { }
        bounded.Receive(new DatagramPacket(4, DatagramProtocol.FlagAckValid, 0, 4095, 0, []));
        Check(bounded.PendingCount == 0, "Full-window cumulative ACK left pending data");
        var window = new DatagramAckWindow(); window.Observe(0); window.Observe(32);
        Check(DatagramAckWindow.IsAcknowledged(0, window.Latest, window.Mask), "Exactly 32 step ACK lost oldest bit");
        sender = new DatagramReliableChannel(5); receiver = new DatagramReliableChannel(5);
        var message = Enumerable.Range(0, DatagramReliableChannel.MaxMessageBytes).Select(i => (byte)i).ToArray();
        packets = sender.SendMessage(message, 0).ToArray(); deliveries.Clear();
        for (int i = packets.Length - 1; i >= 1; i--) deliveries.AddRange(receiver.Receive(Decode(packets[i])));
        Check(deliveries.Count == 0, "Partial fragmented message delivered");
        deliveries.AddRange(receiver.Receive(Decode(packets[0])));
        Check(deliveries.Count == 1 && deliveries[0].SequenceEqual(message) && packets.All(p => p.Length <= 1221), "Fragmented message reconstruction mismatch");
        sender.Receive(Decode(Ack(receiver))); Check(sender.PendingCount == 0, "Fragment ACK did not release window");
        FragmentChecks();
        RetryPolicyChecks();
        CollectorAndGapChecks();
        Console.WriteLine("UDP_RELIABILITY_CHECKS PASS gap70 selective_ack cumulative_ack duplicate_once wrap65550 ack_only retry_limit window_limit fragments256KiB missing_fragment malformed_fragment");
    }

    private static void CollectorAndGapChecks()
    {
        for (int seed = 0; seed < 8; seed++)
        {
            const ushort start = 65520;
            const int count = 96;
            var sender = new DatagramReliableChannel(77, start);
            var receiver = new DatagramReliableChannel(77, 0, start);
            var packets = Enumerable.Range(0, count).Select(i => sender.Send([(byte)i], DatagramProtocol.FlagReliable, 0)).ToArray();
            var pending = new HashSet<int>(Enumerable.Range(0, count));
            var reports = new int[count];
            var delivered = new List<byte[]>(); var retries = new List<byte[]>();
            var output = new List<int>(); var random = new Random(seed);
            var order = Enumerable.Range(0, count).OrderBy(_ => random.Next()).ToArray();
            foreach (int index in order)
            {
                receiver.Receive(Decode(packets[index]), delivered);
                output.AddRange(delivered.Select(p => (int)p[0]));
                var ack = Decode(Ack(receiver));
                var newlyConfirmed = pending.Where(i => {
                    ushort seq = unchecked((ushort)(start + i));
                    int behind = unchecked((short)(ack.Acknowledgement - seq));
                    int ahead = unchecked((ushort)(seq - ack.Acknowledgement - 1));
                    return behind >= 0 || (ahead < 32 && (ack.AcknowledgementBits & (1u << ahead)) != 0);
                }).ToArray();
                pending.ExceptWith(newlyConfirmed);
                foreach (int missing in pending) reports[missing] += newlyConfirmed.Count(i => i > missing);
                var expectedRetries = pending.Where(i => reports[i] >= 3).OrderBy(i => i).ToArray();
                sender.Receive(ack, delivered);
                Check(delivered.Count == 0 && sender.PendingCount == pending.Count, "Reusable ACK collector retained old deliveries");
                sender.Retry(0, retries);
                var actualRetries = retries.Select(bytes => (int)unchecked((ushort)(Decode(bytes).Sequence - start))).OrderBy(i => i).ToArray();
                Check(actualRetries.SequenceEqual(expectedRetries), "Bitmap gap accounting differs from fresh later ACK reference");
                foreach (int retried in expectedRetries) reports[retried] = 0;
                sender.Receive(ack, delivered); sender.Retry(0, retries);
                Check(retries.Count == 0, "Duplicate ACK promoted a reused retry collector");
            }
            Check(output.SequenceEqual(Enumerable.Range(0, count)) && sender.PendingCount == 0, "Collector reorder/wrap delivered wrong stream");
        }
        var idle = new DatagramReliableChannel(78);
        var empty = new List<byte[]>();
        var noAck = new DatagramPacket(78, DatagramProtocol.FlagAckOnly, 0, 0, 0, []);
        for (int i = 0; i < 100; i++) { idle.Receive(noAck, empty); idle.Retry(0, empty); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) { idle.Receive(noAck, empty); idle.Retry(0, empty); }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(allocated == 0, "Idle shared UDP collector path allocated containers");
        Console.WriteLine("UDP_COLLECTOR_GAP_CHECKS PASS shuffled96x8 wrap selective_bitmap reference_gap_counts repeated_ack empty_collectors idle_allocated_bytes=" + allocated);
    }

    private static void RetryPolicyChecks()
    {
        using var native = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures/official-retry-policy.json")));
        Check(native.RootElement.GetProperty("status").GetString() == "PASS", "Native retry policy fixture failed");
        Check(native.RootElement.GetProperty("source_sha256").GetString() == "9296df84e00317fcdd953aa1c08c3e4eca8779ce66f2f5d123c62d3cb4a5160e",
            "Native retry policy fixture source identity changed");
        foreach (var series in native.RootElement.GetProperty("rtt_sequences").EnumerateArray())
        {
            var sender = new DatagramReliableChannel(10); var receiver = new DatagramReliableChannel(10);
            long now = 0;
            foreach (var row in series.EnumerateArray())
            {
                int sample = row.GetProperty("sample_ms").GetInt32();
                if (sample < 0) continue;
                var packet = sender.Send([1], DatagramProtocol.FlagReliable, now);
                receiver.Receive(Decode(packet));
                sender.Receive(Decode(Ack(receiver)), now + sample);
                Check(sender.RetryTimeoutMillis == row.GetProperty("rto_ms").GetInt32() &&
                    sender.SmoothedRttMillis == row.GetProperty("smoothed_ms").GetInt32() &&
                    sender.RttVarianceMillis == row.GetProperty("variance_ms").GetInt32(), "RTT estimator differs from original ARM64 replay");
                now += sample + 1;
            }
        }
        var channel = new DatagramReliableChannel(11); var peer = new DatagramReliableChannel(11);
        var packets = Enumerable.Range(0, 5).Select(i => channel.Send([(byte)i], DatagramProtocol.FlagReliable, 0)).ToArray();
        for (int i = 1; i <= 2; i++) { peer.Receive(Decode(packets[i])); channel.Receive(Decode(Ack(peer)), 10); }
        Check(!channel.HasFastRetries && channel.Retry(10).Count == 0, "Two later packets prematurely forced gap retry");
        peer.Receive(Decode(packets[3])); var acknowledgement = Decode(Ack(peer)); channel.Receive(acknowledgement, 10);
        Check(channel.HasFastRetries, "Three fresh later confirmations did not expose the gap");
        var retransmits = channel.Retry(10);
        Check(retransmits.Count == 1 && Decode(retransmits[0]).Sequence == 0 && channel.FastRetransmissions == 1,
            "Gap retransmission included unrelated unconfirmed tail");
        for (int i = 0; i < 20; i++) channel.Receive(acknowledgement, 11 + i);
        Check(!channel.HasFastRetries && channel.Retry(29).Count == 0, "Duplicate ACK repeated fast retransmission");
        int oldRto = channel.RetryTimeoutMillis;
        Check(peer.Receive(Decode(retransmits[0])).Count == 4, "Fast gap recovery did not preserve ordered payloads");
        channel.Receive(Decode(Ack(peer)), 80);
        Check(channel.RetryTimeoutMillis == oldRto, "Retransmitted ACK contaminated RTT estimate");
        channel.Receive(new DatagramPacket(11, DatagramProtocol.FlagAckValid, 0, 1000, uint.MaxValue, []), 81);
        Check(channel.PendingCount == 1, "ACK beyond last sent sequence retired unsent data");

        var retry = new DatagramReliableChannel(12);
        retry.Send([1], DatagramProtocol.FlagReliable, 0);
        Check(retry.GetRetryWaitMillis(0) == 100 && retry.GetRetryWaitMillis(99) == 1 &&
            retry.GetRetryWaitMillis(100) == 0, "Dynamic retry deadline did not expose the next due packet");
        long due = 100; int delay = 100;
        for (int i = 0; i < 5; i++)
        {
            Check(retry.Retry(due - 1).Count == 0 && retry.Retry(due).Count == 1, "Adaptive retry deadline incorrect");
            Check(retry.GetRetryWaitMillis(due) == delay + 50, "Dynamic retry deadline did not follow additive backoff");
            delay = Math.Min(500, delay + 50); due += delay;
        }
        Console.WriteLine("UDP_RETRY_POLICY_CHECKS PASS original_arm64_rtt_sequences fast_gap duplicate_ack_suppression karn_sample additive_backoff future_ack_ignored");
    }

    private static void FragmentChecks()
    {
        var sender = new DatagramReliableChannel(6, 65534, 65534);
        var receiver = new DatagramReliableChannel(6, 65534, 65534);
        var message = Enumerable.Range(0, 4097).Select(i => (byte)(i * 31)).ToArray();
        var fragments = sender.SendMessage(message, 0);
        // The missing middle packet crosses sequence wrap; a later message must wait too.
        var after = sender.SendMessage([9, 8], 0)[0];
        var delivered = new List<byte[]>();
        for (int i = fragments.Count - 1; i >= 0; i--)
        {
            if (i == 2) continue;
            delivered.AddRange(receiver.Receive(Decode(fragments[i])));
            Check(receiver.Receive(Decode(fragments[i])).Count == 0, "Duplicate fragment delivered a message");
        }
        delivered.AddRange(receiver.Receive(Decode(after)));
        Check(delivered.Count == 0, "Missing fragment released partial or subsequent message");
        sender.Receive(Decode(Ack(receiver)));
        var retries = sender.Retry(DatagramReliableChannel.RetryMillis);
        Check(retries.Count == 1, "Missing fragment selectively retried more than once");
        delivered.AddRange(receiver.Receive(Decode(retries[0])));
        Check(delivered.Count == 2 && delivered[0].SequenceEqual(message) && delivered[1].SequenceEqual(new byte[] { 9, 8 }),
            "Fragment recovery corrupted ordered messages at wrap");
        sender.Receive(Decode(Ack(receiver)));
        Check(sender.PendingCount == 0 && receiver.ReceivedFragments == fragments.Count, "Duplicate fragments counted as fresh");
        int before = sender.PendingCount;
        try { sender.SendMessage(new byte[DatagramReliableChannel.MaxMessageBytes + 1], 0); throw new InvalidOperationException("Oversize message accepted"); }
        catch (InvalidDataException error) when (error.Message == "udp_message_limit") { }
        Check(sender.PendingCount == before, "Rejected message partially entered send window");

        byte[] Fragment(int total, int offset)
        {
            var bytes = new byte[9];
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(0, 4), total);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4, 4), offset);
            return bytes;
        }
        void Reject(string expected, params (byte flags, byte[] payload)[] parts)
        {
            var target = new DatagramReliableChannel(7); ushort sequence = 0;
            try
            {
                foreach (var part in parts)
                    Check(target.Receive(new DatagramPacket(7, (byte)(DatagramProtocol.FlagReliable | part.flags), sequence++, 0, 0, part.payload)).Count == 0,
                        "Invalid fragment delivered bytes");
                throw new InvalidOperationException("Invalid fragment was accepted: " + expected);
            }
            catch (InvalidDataException error) when (error.Message == expected) { }
        }
        byte flag = DatagramProtocol.FlagFragment;
        Reject("udp_fragment_header", (flag, new byte[8]));
        Reject("udp_fragment_bounds", (flag, Fragment(DatagramReliableChannel.MaxMessageBytes + 1, 0)));
        Reject("udp_fragment_bounds", (flag, Fragment(4097, -1)));
        Reject("udp_fragment_bounds", (flag, Fragment(4097, 4097)));
        Reject("udp_fragment_start", (flag, Fragment(4097, 1)));
        Reject("udp_fragment_order", (flag, Fragment(4097, 0)), (flag, Fragment(4098, 1)));
        Reject("udp_fragment_order", (flag, Fragment(4097, 0)), (flag, Fragment(4097, 2)));
        Reject("udp_fragment_interleaved", (flag, Fragment(4097, 0)), (0, new byte[] { 1 }));
    }

    private sealed class LossProxy : IAsyncDisposable
    {
        private readonly UdpClient front = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly UdpClient back = new(AddressFamily.InterNetwork);
        private readonly CancellationTokenSource lifetime = new();
        private readonly Task upstream, downstream;
        private IPEndPoint? client;
        private int drops, duplicates, reordered;
        private int fragments;
        private byte[]? previousServerPacket;
        public int Drops => Volatile.Read(ref drops);
        public int Duplicates => Volatile.Read(ref duplicates);
        public int Reordered => Volatile.Read(ref reordered);
        public int Fragments => Volatile.Read(ref fragments);
        public int Port => ((IPEndPoint)front.Client.LocalEndPoint!).Port;
        public LossProxy(int target)
        {
            back.Connect(IPAddress.Loopback, target);
            upstream = ForwardAsync(true); downstream = ForwardAsync(false);
        }
        private async Task ForwardAsync(bool toServer)
        {
            var firstAttempts = new HashSet<(uint, ushort)>(); bool droppedHandshakeAck = false;
            byte[]? held = null;
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    UdpReceiveResult data;
                    try { data = await (toServer ? front : back).ReceiveAsync(lifetime.Token); }
                    catch (SocketException error) when (!lifetime.IsCancellationRequested &&
                        error.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionRefused)
                    { continue; }
                    if (toServer) client = data.RemoteEndPoint;
                    var packet = Decode(data.Buffer);
                    bool first = (packet.Flags & DatagramProtocol.FlagReliable) != 0 && firstAttempts.Add((packet.ConnectionId, packet.Sequence));
                    if (!toServer && first && packet.Payload.Length != 0)
                    {
                        previousServerPacket ??= data.Buffer;
                        if ((packet.Flags & DatagramProtocol.FlagFragment) != 0) Interlocked.Increment(ref fragments);
                    }
                    if ((first && packet.Sequence % 7 == 0) || (!toServer && !droppedHandshakeAck &&
                        (packet.Flags & DatagramProtocol.FlagHandshakeAck) != 0))
                    { droppedHandshakeAck |= (packet.Flags & DatagramProtocol.FlagHandshakeAck) != 0; Interlocked.Increment(ref drops); continue; }
                    if (first && packet.Sequence % 5 == 0 && held == null)
                    { held = data.Buffer; Interlocked.Increment(ref reordered); continue; }
                    await SendAsync(toServer, data.Buffer);
                    if (first && packet.Sequence % 3 == 0) { await SendAsync(toServer, data.Buffer); Interlocked.Increment(ref duplicates); }
                    if (held != null) { await SendAsync(toServer, held); held = null; }
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (lifetime.IsCancellationRequested) { }
            catch (SocketException error) when (lifetime.IsCancellationRequested &&
                error.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionRefused or SocketError.OperationAborted or SocketError.Interrupted) { }
        }
        private async Task SendAsync(bool toServer, byte[] bytes)
        {
            if (toServer) await back.SendAsync(bytes, lifetime.Token);
            else if (client != null) await front.SendAsync(bytes, client, lifetime.Token);
        }
        public async Task ReplayPreviousServerPacket()
        {
            Check(previousServerPacket != null, "No old connection packet captured");
            for (int i = 0; i < 4; i++) await SendAsync(false, previousServerPacket!);
        }
        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel(); front.Dispose(); back.Dispose();
            await Task.WhenAll(upstream, downstream); lifetime.Dispose();
        }
    }

    public static async Task RunSocketAsync()
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        await using var registry = new RoomRegistry(logs);
        var room = registry.Provision(new RoomSpec("UDP-LOSS", "UDP-LOSS", 1, "free", 1, 0, 1000, [new("loss-player", 0, "指南针")]));
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string Ticket(string roomId, string accountId)
        {
            var claims = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
                roomId, roomGeneration = 1, accountId, playerSlot = 0, role = "player",
                expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, ticketId = Guid.NewGuid().ToString("N")
            }))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var signature = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(claims)))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return claims + "." + signature;
        }
        await using var host = new UdpRoomHost(0, registry, new Admission(key), logs.CreateLogger("udp-loss"));
        await using var proxy = new LossProxy(host.Port);
        using var connection = new RoomConnection();
        var errors = new List<string>(); var results = new List<InputResult>();
        var controlResults = new List<ControlResult>();
        var splitInputs = new Dictionary<uint, uint>();
        uint lastSubmittedSplit = 0;
        uint stopControlSequence = 0;
        connection.InputSubmitted += input => {
            if (input.SplitActionSeq > lastSubmittedSplit)
            { splitInputs.Add(input.InputSeq, input.SplitActionSeq); lastSubmittedSplit = input.SplitActionSeq; }
        };
        connection.ProtocolError += errors.Add; connection.InputProcessed += result => results.Add(result.Clone());
        connection.ControlSubmitted += control => { if (stopControlSequence == 0 && control.Steering == SteeringIntent.Stop &&
            !control.FeedHeld) stopControlSequence = control.ControlSeq; };
        connection.ControlProcessed += result => controlResults.Add(result.Clone());
        await connection.ConnectAsync($"udp://127.0.0.1:{proxy.Port}", Ticket(room.Spec.RoomId, "loss-player"), room.Spec.RoomId, 1, CancellationToken.None);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!connection.Scene.Ready && clock.Elapsed.TotalSeconds < 4)
        { connection.Pump(); await Task.Delay(10); }
        Check(connection.Scene.Ready && connection.Failure == null, "Lossy UDP baseline not ready: " + connection.Failure);
        Check(connection.IndependentControlsEnabled, "Lossy UDP did not negotiate independent controls");
        // Complete baseline commit before submitting actions.
        for (int i = 0; i < 40; i++) { connection.Pump(); await Task.Delay(10); }
        for (int i = 0; i < 30; i++)
        {
            connection.Submit(new PlayerCommand { Direction = new V2(.2f, .1f), Split = i == 4 || i == 15,
                Feed = i >= 5 && i < 24, TargetRelativeFeed = true });
            connection.Pump(); await Task.Delay(40);
        }
        connection.Submit(new PlayerCommand());
        clock.Restart();
        while ((connection.InFlightInputCount != 0 || connection.PendingSplitActionCount != 0 || results.Count < 2 ||
                stopControlSequence == 0 || !controlResults.Any(result => result.ControlSeq == stopControlSequence && result.Result == "processed")) && clock.Elapsed.TotalSeconds < 5)
        { connection.Pump(); await Task.Delay(10); }
        Check(connection.Failure == null && errors.Count == 0, "Lossy UDP protocol failure: " + connection.Failure + "/" + string.Join(',', errors));
        Check(connection.LastAcknowledgedInputSequence == connection.LastSubmittedInputSequence && results.Count == connection.LastSubmittedInputSequence,
            "Lossy UDP left unconfirmed inputs");
        Check(results.Count == 2 && results.All(result => result.Result == "processed") && splitInputs.Count == 2 &&
            splitInputs.All(split => results.Any(result => result.InputSeq == split.Key && result.SplitActionSeq == split.Value && result.Result == "processed")),
            "Split actions not processed");
        Check(stopControlSequence > 0 && controlResults.Any(result => result.ControlSeq == stopControlSequence && result.Result == "processed" && result.AppliedTick > 0) &&
            connection.LastAcknowledgedControlSequence >= stopControlSequence,
            "Final Stop/feed release did not receive its own authority execution confirmation");
        Check(controlResults.All(result => result.Result == "processed"), "Lossy UDP rejected a continuous control");
        Check(connection.LastSubmittedInputSequence == 2 && connection.LastAcknowledgedInputSequence == 2,
            "Continuous controls entered the reliable split sequence");
        Check(results.Select(result => result.InputSeq).Distinct().Count() == results.Count, "Input action acknowledged twice");
        Check(proxy.Drops > 0 && proxy.Duplicates > 0 && proxy.Reordered > 0 && connection.UdpRetransmissions > 0,
            "Loss proxy did not exercise recovery");
        Console.WriteLine($"UDP_LOSS_SOCKET_CHECKS PASS processed_splits={results.Count} processed_controls={controlResults.Count} stop_control_seq={stopControlSequence} split_actions=2 drops={proxy.Drops} duplicates={proxy.Duplicates} reordered={proxy.Reordered} client_retries={connection.UdpRetransmissions}");
        uint oldSession = connection.Scene.SessionGeneration;
        connection.Dispose();
        using var replacement = new RoomConnection();
        await replacement.ConnectAsync($"udp://127.0.0.1:{proxy.Port}", Ticket(room.Spec.RoomId, "loss-player"), room.Spec.RoomId, 1, CancellationToken.None);
        clock.Restart();
        while (!replacement.Scene.Ready && clock.Elapsed.TotalSeconds < 4)
        { replacement.Pump(); await Task.Delay(10); }
        Check(replacement.Scene.Ready && replacement.Scene.SessionGeneration > oldSession, "UDP reconnect did not replace session");
        await proxy.ReplayPreviousServerPacket();
        for (int i = 0; i < 30; i++) { replacement.Pump(); await Task.Delay(10); }
        Check(replacement.Failure == null && replacement.LastAcknowledgedInputSequence == 0 &&
            replacement.LastSubmittedInputSequence == 0 && replacement.LastSubmittedControlSequence == 0 &&
            replacement.LastAcknowledgedControlSequence == 0, "Old UDP connection replay contaminated replacement");
        Console.WriteLine("UDP_RECONNECT_CHECKS PASS new_ticket session_increment stale_datagram_ignored no_action_replay");

        var chunkRoom = registry.Provision(new RoomSpec("UDP-CHUNKS", "UDP-CHUNKS", 1, "free", 1, 2850, 16000, [new("chunk-player", 0, "指南针")]));
        await using var chunkProxy = new LossProxy(host.Port);
        using var chunkClient = new RoomConnection();
        await chunkClient.ConnectAsync($"udp://127.0.0.1:{chunkProxy.Port}", Ticket(chunkRoom.Spec.RoomId, "chunk-player"), chunkRoom.Spec.RoomId, 1, CancellationToken.None);
        clock.Restart();
        while (!chunkClient.Scene.Ready && clock.Elapsed.TotalSeconds < 4)
        { chunkClient.Pump(); await Task.Delay(10); }
        Check(chunkClient.Scene.Ready && chunkClient.Failure == null && chunkProxy.Fragments > 2 && chunkClient.Scene.Pellets.Count(p => p.Active) > 100,
            "Real lossy UDP chunk baseline failed: " + chunkClient.Failure);
        Console.WriteLine($"UDP_LOSS_BASELINE_CHECKS PASS fragments={chunkProxy.Fragments} visible_food={chunkClient.Scene.Pellets.Count(p => p.Active)} hash_validated drops={chunkProxy.Drops}");

        var abruptRoom = registry.Provision(new RoomSpec("UDP-ABRUPT", "UDP-ABRUPT", 1, "free", 1, 2850, 16000, [new("abrupt-player", 0, "番茄")]));
        using (var abrupt = new RoomConnection())
        {
            await abrupt.ConnectAsync($"udp://127.0.0.1:{host.Port}", Ticket(abruptRoom.Spec.RoomId, "abrupt-player"), abruptRoom.Spec.RoomId, 1, CancellationToken.None);
            // Drop the socket while baseline packets/retries are still addressed to it.
        }
        uint liveTick = replacement.Scene.ServerTick;
        using (var malformed = new UdpClient(AddressFamily.InterNetwork))
        {
            var hello = new Envelope { ProtocolVersion = 1, RoomId = abruptRoom.Spec.RoomId, RoomGeneration = 1,
                Hello = new RoomHello { Ticket = Ticket(abruptRoom.Spec.RoomId, "abrupt-player") } };
            var packet = DatagramProtocol.Encode(998, DatagramProtocol.FlagReliable | DatagramProtocol.FlagHandshake | DatagramProtocol.FlagFragment,
                0, 0, 0, hello.ToByteArray());
            await malformed.SendAsync(packet, new IPEndPoint(IPAddress.Loopback, host.Port));
        }
        var replacementControls = new HashSet<uint>();
        uint survivorControlSequence = 0;
        replacement.ControlSubmitted += control => { if (survivorControlSequence == 0 && control.Steering == SteeringIntent.SetDirection &&
            control.DirectionX == 32767 && control.DirectionY == 0 && !control.FeedHeld) survivorControlSequence = control.ControlSeq; };
        replacement.ControlProcessed += result => { if (result.Result == "processed") replacementControls.Add(result.ControlSeq); };
        replacement.Submit(new PlayerCommand { Direction = new V2(1, 0) });
        clock.Restart();
        while (clock.Elapsed.TotalSeconds < 2)
        { replacement.Pump(); await Task.Delay(10); }
        Check(replacement.Failure == null && replacement.Scene.ServerTick > liveTick && survivorControlSequence > 0 &&
            replacementControls.Contains(survivorControlSequence) && replacement.LastAcknowledgedControlSequence >= survivorControlSequence &&
            replacement.LastSubmittedInputSequence == 0 && replacement.LastAcknowledgedInputSequence == 0,
            "Abrupt UDP endpoint closure stopped reception for another player");
        Console.WriteLine($"UDP_ENDPOINT_ISOLATION_CHECKS PASS survivor_input_processed malformed_handshake_ignored recovered_socket_errors={host.RecoverableSocketErrors}");
    }
}
