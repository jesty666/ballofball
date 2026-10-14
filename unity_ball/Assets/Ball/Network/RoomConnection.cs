using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Ball.Domain;
using Ball.Network.V1;
using Google.Protobuf;

namespace Ball.Network
{
    public sealed class RoomConnection : IDisposable
    {
        private const int MaxEnvelope = 256 * 1024;
        private const int MaxBaselineBytes = 2 * 1024 * 1024;
        private const int BaselineAssemblyTimeoutSeconds = 5;
        private readonly ClientWebSocket socket = new ClientWebSocket();
        private UdpClient udpSocket;
        private readonly object udpGate = new object();
        private DatagramReliableChannel udpChannel;
        private DatagramLatestChannel udpLatestChannel;
        private readonly List<ArraySegment<byte>> udpLatestDelivered = new List<ArraySegment<byte>>();
        private readonly List<ArraySegment<byte>> udpDelivered = new List<ArraySegment<byte>>();
        private readonly List<byte[]> udpSendPackets = new List<byte[]>();
        private readonly List<byte[]> udpRetryPackets = new List<byte[]>();
        private Task udpRetry;
        private readonly SemaphoreSlim udpRetryWake = new SemaphoreSlim(0, 1);
        private bool udpAckPending;
        public long UdpRetransmissions { get { lock (udpGate) return udpChannel == null ? 0 : udpChannel.Retransmissions; } }
        public long UdpReceivedFragments { get { lock (udpGate) return udpChannel == null ? 0 : udpChannel.ReceivedFragments; } }
        public long UdpFastRetransmissions { get { lock (udpGate) return udpChannel == null ? 0 : udpChannel.FastRetransmissions; } }
        public int UdpRetryTimeoutMillis { get { lock (udpGate) return udpChannel == null ? 0 : udpChannel.RetryTimeoutMillis; } }
        public int UdpSmoothedRttMillis { get { lock (udpGate) return udpChannel == null ? 0 : udpChannel.SmoothedRttMillis; } }
        public long UdpEchoRoundTripSamples { get { lock (udpGate) return udpChannel == null ? 0 : udpChannel.EchoRoundTripSamples; } }
        public bool UdpTimingEnabled { get { lock (udpGate) return udpChannel != null && udpChannel.TimingEnabled; } }
        public bool UsesUdp { get { return udpTransport; } }
        public int UdpTrafficClass { get; set; }
        public bool CompactDeltas { get; set; } = true;
        public bool TimedDatagrams { get; set; }
        public bool GapReports { get; set; }
        public bool UdpGapReportsEnabled { get { lock (udpGate) return udpChannel != null && udpChannel.GapReportsEnabled; } }
        public long UdpExplicitGapRequests { get { lock (udpGate) return udpChannel == null ? 0 : udpChannel.ExplicitGapRequests; } }
        public long CompactEntityUpdates { get; private set; }
        private long latestStatesReceived;
        public long LatestStatesReceived { get { return Interlocked.Read(ref latestStatesReceived); } }
        private long latestStatesCompacted;
        public long LatestStatesCompacted { get { return Interlocked.Read(ref latestStatesCompacted); } }
        private uint udpConnectionId;
        private bool udpTransport;
        private TaskCompletionSource<bool> udpHandshake;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
        private struct Outgoing { public byte[] Bytes; public SentInput Timing; }
        private readonly ConcurrentQueue<Outgoing> outgoing = new ConcurrentQueue<Outgoing>();
        private readonly SemaphoreSlim outgoingSignal = new SemaphoreSlim(0);
        private const int MaxOutgoingMessages = 32;
        private const int MaxOutgoingBytes = 512 * 1024;
        private sealed class Received
        {
            public Envelope Message;
            public int Bytes;
            public long ArrivedAt;
        }
        // Scene traffic is received continuously. Reusing the small wrapper
        // keeps the main-thread Pump from promoting one object per packet.
        private readonly ConcurrentBag<Received> receivedPool = new ConcurrentBag<Received>();
        private readonly ConcurrentQueue<Received> incoming = new ConcurrentQueue<Received>();
        // A reliable/control message encountered while compacting a latest-state
        // burst is kept ahead of the following scene delta. This preserves the
        // control stream order without forcing the renderer through stale states.
        private readonly Queue<Received> deferredIncoming = new Queue<Received>();
        private Task receiver;
        private Task sender;
        private int queuedBytes;
        private int queuedOutgoingBytes;
        private int queuedOutgoingMessages;
        private long receivedBytes, sentBytes, receivedEnvelopes, sentEnvelopes;
        public long ReceivedBytes { get { return Interlocked.Read(ref receivedBytes); } }
        public long SentBytes { get { return Interlocked.Read(ref sentBytes); } }
        public long ReceivedEnvelopes { get { return Interlocked.Read(ref receivedEnvelopes); } }
        public long SentEnvelopes { get { return Interlocked.Read(ref sentEnvelopes); } }
        private uint inputSequence, splitSequence;
        private const int MaxInFlightInputs = 6;
        private const int MaxPendingSplitActions = 32;
        private sealed class SentInput { public uint Sequence; public long SentAt, SendStartedAt; }
        private struct PendingSplit { public PlayerCommand Command; public ulong Revision; }
        private readonly Queue<SentInput> inFlightInputs = new Queue<SentInput>(MaxInFlightInputs);
        private readonly Queue<PendingSplit> pendingSplits = new Queue<PendingSplit>();
        private PlayerCommand latestCommand;
        private bool hasLatestCommand, latestNeedsSend;
        private ulong commandRevision;
        private uint lastInputResultSequence;
        private volatile string failure;
        private int disposed;
        private uint baselineChunkState;
        private uint baselineChunkCount;
        private uint baselineChunkReceived;
        private int baselineChunkBytes;
        private int baselineChunkTotalBytes;
        private byte[] baselineChunkHash;
        private byte[][] baselineChunks;
        private Envelope baselineChunkHeader;
        private long baselineChunkStartedAt;
        public ReplicatedScene Scene { get; private set; } = new ReplicatedScene();
        public string Failure { get { return failure; } }
        public bool IsConnected { get { return (udpTransport ? udpSocket != null : socket.State == WebSocketState.Open) && failure == null; } }
        public bool Resynchronizing { get; private set; }
        public uint LastSubmittedInputSequence { get { return inputSequence; } }
        public uint LastAcknowledgedInputSequence { get { return lastInputResultSequence; } }
        public int InFlightInputCount { get { return inFlightInputs.Count; } }
        public int PendingSplitActionCount { get { return pendingSplits.Count; } }
        public double LastInputResultLatencyMillis { get; private set; }
        public double LastInputQueueMillis { get; private set; }
        public double LastInputMailboxMillis { get; private set; }
        public double LastInputSimulationMillis { get; private set; }
        public double LastInputSendQueueMillis { get; private set; }
        public double LastInputReceiveQueueMillis { get; private set; }
        public long BaselineCommits { get; private set; }
        private long lastStateCommittedAt;
        public double LastSceneQueueMillis { get; private set; }
        public double StateSilenceMillis { get { return lastStateCommittedAt == 0 ? 0 :
            (Stopwatch.GetTimestamp() - lastStateCommittedAt) * 1000.0 / Stopwatch.Frequency; } }
        public event Action<InputResult> InputProcessed;
        public event Action<InputFrame> InputSubmitted;
        public event Action<string> ProtocolError;
        public event Action<string> MatchEnded;

        public async Task ConnectAsync(string endpoint, string ticket, string roomId, uint roomGeneration, CancellationToken cancellation)
        {
            var endpointUri = new Uri(endpoint);
            if (endpointUri.Scheme == "udp")
            {
                await ConnectUdpAsync(endpointUri, ticket, roomId, roomGeneration, cancellation).ConfigureAwait(false);
                sender = SendLoopAsync(); return;
            }
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellation))
            {
                linked.CancelAfter(TimeSpan.FromSeconds(5));
                await socket.ConnectAsync(new Uri(endpoint), linked.Token).ConfigureAwait(false);
                await SendAsync(new Envelope { ProtocolVersion = 1, RoomId = roomId, RoomGeneration = roomGeneration,
                    Hello = new RoomHello { Ticket = ticket, CompactDeltas = CompactDeltas } }, linked.Token).ConfigureAwait(false);
            }
            sender = SendLoopAsync();
            receiver = ReceiveLoopAsync();
        }

        private async Task ConnectUdpAsync(Uri endpoint, string ticket, string roomId, uint roomGeneration, CancellationToken cancellation)
        {
            if (endpoint.Port <= 0 || string.IsNullOrEmpty(endpoint.Host)) throw new InvalidDataException("Invalid UDP endpoint");
            udpSocket = new UdpClient(AddressFamily.InterNetwork);
            if (UdpTrafficClass < 0 || UdpTrafficClass > 255) throw new ArgumentOutOfRangeException(nameof(UdpTrafficClass));
            if (UdpTrafficClass != 0) udpSocket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.TypeOfService, UdpTrafficClass);
            udpSocket.Connect(endpoint.Host, endpoint.Port);
            var random = new byte[4]; using (var generator = RandomNumberGenerator.Create()) generator.GetBytes(random);
            udpConnectionId = BitConverter.ToUInt32(random, 0); if (udpConnectionId == 0) udpConnectionId = 1;
            udpTransport = true; udpChannel = new DatagramReliableChannel(udpConnectionId);
            udpLatestChannel = new DatagramLatestChannel(udpConnectionId); Scene.AllowLatestState = true;
            udpHandshake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            receiver = ReceiveLoopAsync();
            udpRetry = RetryUdpLoopAsync();
            var hello = new Envelope { ProtocolVersion = 1, RoomId = roomId, RoomGeneration = roomGeneration,
                Hello = new RoomHello { Ticket = ticket, LatestState = true, CompactDeltas = CompactDeltas, TimedDatagrams = TimedDatagrams, GapReports = GapReports } };
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellation))
            {
                linked.CancelAfter(TimeSpan.FromSeconds(5));
                await SendDatagramAsync(hello.ToByteArray(), DatagramProtocol.FlagReliable | DatagramProtocol.FlagHandshake).ConfigureAwait(false);
                var completed = await Task.WhenAny(udpHandshake.Task, Task.Delay(TimeSpan.FromSeconds(5), linked.Token)).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                if (completed != udpHandshake.Task || !udpHandshake.Task.Result) throw new TimeoutException("UDP handshake timeout");
            }
        }

        private async Task SendLoopAsync()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    await outgoingSignal.WaitAsync(lifetime.Token).ConfigureAwait(false);
                    while (outgoing.TryDequeue(out var next))
                    {
                        Interlocked.Decrement(ref queuedOutgoingMessages);
                        Interlocked.Add(ref queuedOutgoingBytes, -next.Bytes.Length);
                        await SendQueuedBytesAsync(next.Bytes, lifetime.Token, next.Timing).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception error) when (error is WebSocketException || error is OperationCanceledException ||
                error is ObjectDisposedException || error is SocketException || error is InvalidDataException)
            { if (!lifetime.IsCancellationRequested) failure = error.Message; }
        }

        private async Task ReceiveLoopAsync()
        {
            if (udpTransport) { await ReceiveUdpLoopAsync().ConfigureAwait(false); return; }
            try
            {
                var bytes = new byte[8192];
                using (var stream = new MemoryStream(8192))
                {
                    while (!lifetime.IsCancellationRequested)
                    {
                        stream.SetLength(0);
                        WebSocketReceiveResult result;
                        do
                        {
                            result = await socket.ReceiveAsync(new ArraySegment<byte>(bytes), lifetime.Token).ConfigureAwait(false);
                            if (result.MessageType == WebSocketMessageType.Close) { failure = result.CloseStatusDescription ?? "connection_closed"; return; }
                            if (result.MessageType != WebSocketMessageType.Binary || stream.Length + result.Count > MaxEnvelope)
                                throw new InvalidDataException("Invalid room envelope");
                            stream.Write(bytes, 0, result.Count);
                        } while (!result.EndOfMessage);
                        int payloadLength = (int)stream.Length;
                        var message = Envelope.Parser.ParseFrom(stream.GetBuffer(),0,payloadLength);
                        Interlocked.Add(ref receivedBytes, payloadLength);
                        Interlocked.Increment(ref receivedEnvelopes);
                        if (Interlocked.Add(ref queuedBytes, payloadLength) > 4 * 1024 * 1024) throw new InvalidDataException("Receive queue limit");
                        EnqueueReceived(message, payloadLength);
                    }
                }
            }
            catch (Exception error) when (error is OperationCanceledException || error is WebSocketException ||
                error is InvalidDataException || error is InvalidProtocolBufferException || error is ObjectDisposedException)
            { if (!lifetime.IsCancellationRequested) failure = error.Message; }
        }

        private async Task ReceiveUdpLoopAsync()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    var received = await udpSocket.ReceiveAsync().ConfigureAwait(false);
                    if (!DatagramProtocol.TryDecodeBorrowed(received.Buffer, out var header, out var borrowed) || header.ConnectionId != udpConnectionId) continue;
                    if ((header.Flags & DatagramProtocol.FlagUnreliable) != 0)
                    {
                        udpLatestChannel.ReceiveBorrowed(header, borrowed, udpLatestDelivered);
                        foreach (var payload in udpLatestDelivered)
                        {
                            var message = Envelope.Parser.ParseFrom(payload.Array, payload.Offset, payload.Count);
                            if (message.PayloadCase != Envelope.PayloadOneofCase.Delta)
                                throw new InvalidDataException("Invalid latest-state envelope");
                            Interlocked.Increment(ref latestStatesReceived);
                            Interlocked.Add(ref receivedBytes, payload.Count); Interlocked.Increment(ref receivedEnvelopes);
                            if (Interlocked.Add(ref queuedBytes, payload.Count) > 4 * 1024 * 1024)
                                throw new InvalidDataException("Receive queue limit");
                            EnqueueReceived(message, payload.Count);
                        }
                        continue;
                    }
                    var packet = DatagramPacket.Borrowed(header.ConnectionId, header.Flags, header.Sequence,
                        header.Acknowledgement, header.AcknowledgementBits, borrowed,
                        header.HasTiming, header.TransmitToken, header.EchoToken);
                    if ((packet.Flags & DatagramProtocol.FlagHandshakeAck) != 0 ||
                        ((packet.Flags & DatagramProtocol.FlagAckValid) != 0 && packet.Acknowledgement < DatagramReliableChannel.MaxWindow))
                        udpHandshake?.TrySetResult(true);
                    lock (udpGate)
                    {
                        if (TimedDatagrams && packet.HasTiming) udpChannel.EnableTiming();
                        if (GapReports && (packet.Flags & DatagramProtocol.FlagHandshakeAck) != 0 && DatagramGapReport.IsCapability(packet.PayloadSpan))
                            udpChannel.EnableGapReports();
                        udpChannel.ReceiveBorrowed(packet, udpDelivered, UdpNowMillis());
                        if ((packet.Flags & DatagramProtocol.FlagReliable) != 0) udpAckPending = true;
                    }
                    SignalUdpRetryWake();
                    foreach (var payload in udpDelivered)
                    {
                        if (payload.Count == 0) continue;
                        var message = Envelope.Parser.ParseFrom(payload.Array, payload.Offset, payload.Count);
                        int payloadLength = payload.Count;
                        Interlocked.Add(ref receivedBytes, payloadLength); Interlocked.Increment(ref receivedEnvelopes);
                        if (Interlocked.Add(ref queuedBytes, payloadLength) > 4 * 1024 * 1024) throw new InvalidDataException("Receive queue limit");
                        EnqueueReceived(message, payloadLength);
                    }
                }
            }
            catch (Exception error) when (error is OperationCanceledException || error is SocketException ||
                error is ObjectDisposedException || error is InvalidDataException || error is InvalidProtocolBufferException)
            { if (!lifetime.IsCancellationRequested) failure = error.Message; }
        }

        // Pump is called by the Unity main thread; receiver never mutates the read model.
        public void Pump(float? presentationAlpha = null)
        {
            if (baselineChunks != null && HasBaselineChunkTimedOut())
            {
                ResetBaselineChunks();
                failure = "baseline_chunk_timeout";
                ProtocolError?.Invoke(failure);
                Dispose();
                return;
            }
            int budget = 64;
            bool presentationStarted = false;
            Envelope latestAcknowledgment = null;
            Envelope latestAcknowledgmentSource = null;
            Received received;
            while (budget-- > 0 && TryDequeueForPump(out received))
            {
                try
                {
                    Envelope message = received.Message;
                    Interlocked.Add(ref queuedBytes, -received.Bytes);
                    if (message.PayloadCase == Envelope.PayloadOneofCase.BaselineBegin || message.PayloadCase == Envelope.PayloadOneofCase.BaselineChunk)
                    {
                        var completed = AcceptBaselineChunk(message);
                        if (completed != null) message = completed;
                        else continue;
                    }
                    if (message.PayloadCase == Envelope.PayloadOneofCase.Baseline || message.PayloadCase == Envelope.PayloadOneofCase.Delta)
                    {
                        if (Resynchronizing && message.PayloadCase == Envelope.PayloadOneofCase.Delta) continue;
                        if (presentationAlpha.HasValue && !presentationStarted)
                        {
                            Scene.BeginPresentationFrame(presentationAlpha.Value);
                            presentationStarted = true;
                        }
                        uint previousState = Scene.StateId, previousBaseline = Scene.BaselineId;
                        Scene.Apply(message, false);
                        if (Scene.StateId != previousState || Scene.BaselineId != previousBaseline)
                        {
                            lastStateCommittedAt = Stopwatch.GetTimestamp();
                            LastSceneQueueMillis = received.ArrivedAt == 0 ? 0 :
                                (lastStateCommittedAt - received.ArrivedAt) * 1000.0 / Stopwatch.Frequency;
                            if (message.PayloadCase == Envelope.PayloadOneofCase.Baseline) BaselineCommits++;
                            else CompactEntityUpdates += message.Delta.Motions.Count;
                        }
                        if (Scene.IsCurrentState(message)) latestAcknowledgmentSource = message;
                        if (message.PayloadCase == Envelope.PayloadOneofCase.Baseline) Resynchronizing = false;
                    }
                    else if (Scene.Ready && message.SessionGeneration == Scene.SessionGeneration && message.RoomGeneration == Scene.RoomGeneration &&
                        message.RoomId == Scene.RoomId)
                    {
                        if (message.PayloadCase == Envelope.PayloadOneofCase.Heartbeat && !message.Heartbeat.Reply)
                            QueueSend(Wrap(envelope => envelope.Heartbeat = new Heartbeat { ProbeId = message.Heartbeat.ProbeId, Reply = true }));
                        else if (message.PayloadCase == Envelope.PayloadOneofCase.InputResult) AcceptInputResult(message.InputResult, received.ArrivedAt);
                        else if (message.PayloadCase == Envelope.PayloadOneofCase.Error) ProtocolError?.Invoke(message.Error.Code);
                        else if (message.PayloadCase == Envelope.PayloadOneofCase.Ended) MatchEnded?.Invoke(message.Ended.Reason);
                    }
                }
                catch (InvalidOperationException error)
                {
                    ProtocolError?.Invoke(error.Message);
                    if (!Scene.Ready) { failure = error.Message; Dispose(); return; }
                    if (!Resynchronizing)
                    {
                        Resynchronizing = true;
                        QueueSend(Wrap(envelope => envelope.Resync = new ResyncRequest { Reason = "invalid_state" }));
                    }
                }
                catch (InvalidDataException error)
                {
                    ResetBaselineChunks();
                    failure = error.Message;
                    ProtocolError?.Invoke(error.Message);
                    Dispose();
                    return;
                }
                finally { ReturnReceived(received); }
            }
            if (presentationStarted) Scene.EndPresentationFrame();
            if (latestAcknowledgmentSource != null)
                latestAcknowledgment = Scene.CreateAcknowledgment(latestAcknowledgmentSource);
            if (latestAcknowledgment != null) QueueSend(latestAcknowledgment);
            FlushInputs();
        }

        private bool TryDequeueForPump(out Received received)
        {
            if (deferredIncoming.Count != 0)
            {
                received = deferredIncoming.Dequeue();
                return true;
            }
            if (!incoming.TryDequeue(out received)) return false;
            if (!Scene.AllowLatestState || received.Message.PayloadCase != Envelope.PayloadOneofCase.Delta)
                return true;

            // UDP latest-state packets are independently based on retained
            // snapshots. Collapse only a contiguous scene burst; stopping at a
            // control packet keeps input results and heartbeats ordered.
            Received newest = received;
            for (int i = 0; i < 31 && incoming.TryDequeue(out var next); i++)
            {
                if (next.Message.PayloadCase != Envelope.PayloadOneofCase.Delta)
                {
                    deferredIncoming.Enqueue(next);
                    break;
                }
                if (next.Message.Delta.StateId > newest.Message.Delta.StateId)
                {
                    Interlocked.Add(ref queuedBytes, -newest.Bytes);
                    Interlocked.Increment(ref latestStatesCompacted);
                    ReturnReceived(newest);
                    newest = next;
                }
                else
                {
                    Interlocked.Add(ref queuedBytes, -next.Bytes);
                    Interlocked.Increment(ref latestStatesCompacted);
                    ReturnReceived(next);
                }
            }
            received = newest;
            return true;
        }

        private void EnqueueReceived(Envelope message, int bytes)
        {
            var received = receivedPool.TryTake(out var pooled) ? pooled : new Received();
            received.Message = message;
            received.Bytes = bytes;
            received.ArrivedAt = Stopwatch.GetTimestamp();
            incoming.Enqueue(received);
        }

        private void ReturnReceived(Received received)
        {
            if (received == null) return;
            received.Message = null;
            received.Bytes = 0;
            received.ArrivedAt = 0;
            // Keep the pool bounded so a disconnected client cannot retain a
            // large number of packet wrappers after a burst.
            if (receivedPool.Count < 256) receivedPool.Add(received);
        }

        private void AcceptInputResult(InputResult result, long arrivedAt)
        {
            if (result.InputSeq <= lastInputResultSequence) return;
            if (result.InputSeq != lastInputResultSequence + 1 || inFlightInputs.Count == 0 ||
                inFlightInputs.Peek().Sequence != result.InputSeq)
                throw new InvalidDataException("Invalid input result sequence");
            var sent = inFlightInputs.Dequeue();
            lastInputResultSequence = result.InputSeq;
            long now = Stopwatch.GetTimestamp(), sendStarted = Interlocked.Read(ref sent.SendStartedAt);
            LastInputResultLatencyMillis = (now - sent.SentAt) * 1000.0 / Stopwatch.Frequency;
            LastInputQueueMillis = result.QueueMicros / 1000.0;
            LastInputMailboxMillis = result.MailboxMicros / 1000.0;
            LastInputSimulationMillis = result.SimulationMicros / 1000.0;
            LastInputSendQueueMillis = sendStarted == 0 ? 0 : Math.Max(0, sendStarted - sent.SentAt) * 1000.0 / Stopwatch.Frequency;
            LastInputReceiveQueueMillis = arrivedAt == 0 ? 0 : Math.Max(0, now - arrivedAt) * 1000.0 / Stopwatch.Frequency;
            InputProcessed?.Invoke(result);
        }

        private bool HasBaselineChunkTimedOut()
        {
            return baselineChunkStartedAt != 0 &&
                (Stopwatch.GetTimestamp() - baselineChunkStartedAt) >
                (long)BaselineAssemblyTimeoutSeconds * Stopwatch.Frequency;
        }

        private void ResetBaselineChunks()
        {
            baselineChunkState = 0;
            baselineChunkCount = 0;
            baselineChunkReceived = 0;
            baselineChunkBytes = 0;
            baselineChunkTotalBytes = 0;
            baselineChunkHash = null;
            baselineChunks = null;
            baselineChunkHeader = null;
            baselineChunkStartedAt = 0;
        }

        private Envelope AcceptBaselineChunk(Envelope message)
        {
            if (message.PayloadCase == Envelope.PayloadOneofCase.BaselineBegin)
            {
                var begin = message.BaselineBegin;
                if (begin.StateId == 0 || begin.ChunkCount == 0 || begin.ChunkCount > 4096 || begin.TotalBytes == 0 ||
                    begin.TotalBytes > MaxBaselineBytes || begin.PayloadSha256.Length != 32)
                    throw new InvalidDataException("Invalid baseline chunk header");
                baselineChunkState = begin.StateId; baselineChunkCount = begin.ChunkCount; baselineChunkReceived = 0;
                baselineChunkBytes = 0; baselineChunkTotalBytes = (int)begin.TotalBytes;
                baselineChunkHash = begin.PayloadSha256.ToByteArray();
                baselineChunks = new byte[(int)begin.ChunkCount][]; baselineChunkHeader = message.Clone();
                baselineChunkStartedAt = Stopwatch.GetTimestamp();
                return null;
            }
            if (baselineChunks == null || message.BaselineChunk.StateId != baselineChunkState ||
                message.BaselineChunk.Index >= baselineChunkCount || baselineChunks[(int)message.BaselineChunk.Index] != null)
                throw new InvalidDataException("Invalid baseline chunk");
            var payload = message.BaselineChunk.Payload.ToByteArray();
            if (payload.Length == 0 || payload.Length > 64 * 1024 || baselineChunkBytes + payload.Length > MaxBaselineBytes)
                throw new InvalidDataException("Invalid baseline chunk size");
            baselineChunks[(int)message.BaselineChunk.Index] = payload; baselineChunkReceived++; baselineChunkBytes += payload.Length;
            if (baselineChunkReceived != baselineChunkCount) return null;
            if (baselineChunkBytes != baselineChunkTotalBytes)
                throw new InvalidDataException("Baseline chunk byte count mismatch");
            using (var sha = SHA256.Create())
            {
                using (var stream = new MemoryStream(baselineChunkBytes))
                {
                    for (uint i = 0; i < baselineChunkCount; i++) stream.Write(baselineChunks[i], 0, baselineChunks[i].Length);
                    var bytes = stream.ToArray();
                    if (!sha.ComputeHash(bytes).SequenceEqual(baselineChunkHash)) throw new InvalidDataException("Baseline chunk hash mismatch");
                    var baseline = SceneBaseline.Parser.ParseFrom(bytes);
                    var completed = baselineChunkHeader.Clone(); completed.ClearPayload(); completed.Baseline = baseline;
                    ResetBaselineChunks();
                    return completed;
                }
            }
        }

        public void Submit(PlayerCommand command)
        {
            if (!Scene.Ready || Scene.ControlledSlot < 0 || !IsConnected) return;
            // A KeepDirection sample must also preserve a preceding unsent steering change.
            if (command.KeepLastDirection && command.Direction.LengthSquared <= .000001f && hasLatestCommand)
            { command.Direction = latestCommand.Direction; command.KeepLastDirection = latestCommand.KeepLastDirection; }
            latestCommand = command; latestCommand.Split = false;
            hasLatestCommand = latestNeedsSend = true; commandRevision++;
            if (command.Split)
            {
                if (pendingSplits.Count >= MaxPendingSplitActions) { failure = "split_queue_limit"; Dispose(); return; }
                pendingSplits.Enqueue(new PendingSplit { Command = command, Revision = commandRevision });
            }
            FlushInputs();
        }

        private void FlushInputs()
        {
            if (!Scene.Ready || Resynchronizing || Scene.ControlledSlot < 0 || !IsConnected) return;
            while (inFlightInputs.Count < MaxInFlightInputs && (pendingSplits.Count != 0 || latestNeedsSend))
            {
                PlayerCommand command;
                if (pendingSplits.Count != 0)
                {
                    var split = pendingSplits.Dequeue(); command = split.Command;
                    if (split.Revision == commandRevision) latestNeedsSend = false;
                }
                else { command = latestCommand; latestNeedsSend = false; }
                SendInput(command);
                if (!IsConnected) return;
            }
        }

        private void SendInput(PlayerCommand command)
        {
            if (inputSequence >= uint.MaxValue - 1 || splitSequence >= uint.MaxValue - 1) { failure = "input_sequence_limit"; return; }
            var direction = command.Direction;
            if (direction.LengthSquared > 1) direction = direction.Normalized;
            var input = new InputFrame { InputSeq = ++inputSequence, Steering = direction.LengthSquared > .000001f ?
                SteeringIntent.SetDirection : command.KeepLastDirection ? SteeringIntent.KeepDirection : SteeringIntent.Stop,
                DirectionX = (int)Math.Round(direction.X * 32767), DirectionY = (int)Math.Round(direction.Y * 32767),
                FeedHeld = command.Feed, CenteredFeed = command.CenteredFeed, TargetRelativeFeed = command.TargetRelativeFeed,
                SplitActionSeq = command.Split ? ++splitSequence : splitSequence };
            var timing = new SentInput { Sequence = inputSequence, SentAt = Stopwatch.GetTimestamp() };
            inFlightInputs.Enqueue(timing);
            QueueSend(Wrap(envelope => envelope.Input = input), timing);
            InputSubmitted?.Invoke(input);
        }
        public void Watch(int slot, uint requestId)
        {
            if (!Scene.Ready || Scene.ControlledSlot >= 0 || slot < 0 || slot >= Scene.Config.Players) return;
            QueueSend(Wrap(envelope => envelope.Watch = new WatchTarget { PlayerSlot = (uint)slot, RequestId = requestId }));
        }
        private Envelope Wrap(Action<Envelope> fill)
        {
            var message = new Envelope { ProtocolVersion = 1, RoomId = Scene.RoomId, RoomGeneration = Scene.RoomGeneration,
                SessionGeneration = Scene.SessionGeneration, SubscriptionGeneration = Scene.SubscriptionGeneration, BaselineId = Scene.BaselineId };
            fill(message); return message;
        }
        private void QueueSend(Envelope message, SentInput timing = null)
        {
            if (lifetime.IsCancellationRequested) return;
            var payload = message.ToByteArray();
            int messages = Interlocked.Increment(ref queuedOutgoingMessages);
            int bytes = Interlocked.Add(ref queuedOutgoingBytes, payload.Length);
            if (messages > MaxOutgoingMessages || bytes > MaxOutgoingBytes)
            {
                Interlocked.Decrement(ref queuedOutgoingMessages);
                Interlocked.Add(ref queuedOutgoingBytes, -payload.Length);
                failure = "send_queue_limit"; Dispose(); return;
            }
            outgoing.Enqueue(new Outgoing { Bytes = payload, Timing = timing });
            try { outgoingSignal.Release(); }
            catch (ObjectDisposedException) { failure = "send_queue_closed"; Dispose(); }
        }

        private Task SendBytesAsync(byte[] payload, CancellationToken cancellation)
            => SendQueuedBytesAsync(payload, cancellation, null);

        private async Task SendQueuedBytesAsync(byte[] payload, CancellationToken cancellation, SentInput timing)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellation))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                await sendLock.WaitAsync(timeout.Token).ConfigureAwait(false);
                try {
                    if (timing != null) Interlocked.Exchange(ref timing.SendStartedAt, Stopwatch.GetTimestamp());
                    if (udpTransport) await SendDatagramAsync(payload, DatagramProtocol.FlagReliable).ConfigureAwait(false);
                    else await socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Binary, true, timeout.Token).ConfigureAwait(false);
                    Interlocked.Add(ref sentBytes, payload.Length); Interlocked.Increment(ref sentEnvelopes);
                }
                finally { sendLock.Release(); }
            }
        }

        private async Task SendAsync(Envelope message, CancellationToken cancellation)
        {
            await SendBytesAsync(message.ToByteArray(), cancellation).ConfigureAwait(false);
        }

        private async Task SendDatagramAsync(byte[] payload, byte flags)
        {
            if (flags != DatagramProtocol.FlagReliable)
            {
                byte[] packet;
                lock (udpGate) packet = udpChannel.Send(payload, flags, UdpNowMillis());
                if ((flags & DatagramProtocol.FlagReliable) != 0) SignalUdpRetryWake();
                await udpSocket.SendAsync(packet, packet.Length).ConfigureAwait(false);
                return;
            }
            lock (udpGate) udpChannel.SendMessage(payload, UdpNowMillis(), udpSendPackets);
            SignalUdpRetryWake();
            foreach (var packet in udpSendPackets) await udpSocket.SendAsync(packet, packet.Length).ConfigureAwait(false);
        }

        private static long UdpNowMillis() { return (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency); }
        private async Task FlushUdpControlAsync()
        {
            await sendLock.WaitAsync(lifetime.Token).ConfigureAwait(false);
            try
            {
                byte[] ack = null;
                lock (udpGate)
                {
                    // One worker snapshots the latest ACK after acquiring the
                    // send lock; receive bursts retain only one pending flag.
                    if (udpAckPending)
                    {
                        ack = udpChannel.Send(Array.Empty<byte>(), DatagramProtocol.FlagAckOnly, UdpNowMillis());
                        udpAckPending = false;
                    }
                    udpChannel.Retry(UdpNowMillis(), udpRetryPackets);
                }
                if (ack != null) await udpSocket.SendAsync(ack, ack.Length).ConfigureAwait(false);
                foreach (var packet in udpRetryPackets) await udpSocket.SendAsync(packet, packet.Length).ConfigureAwait(false);
            }
            finally { sendLock.Release(); }
        }
        private async Task RetryUdpLoopAsync()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    int waitMillis;
                    lock (udpGate) waitMillis = udpAckPending ? 0 : udpChannel.GetRetryWaitMillis(UdpNowMillis());
                    if (waitMillis < 0)
                    {
                        await udpRetryWake.WaitAsync(lifetime.Token).ConfigureAwait(false);
                        continue;
                    }
                    if (waitMillis > 0)
                    {
                        if (await udpRetryWake.WaitAsync(waitMillis, lifetime.Token).ConfigureAwait(false))
                            continue;
                    }
                    await FlushUdpControlAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is OperationCanceledException || error is SocketException || error is ObjectDisposedException || error is InvalidDataException)
            {
                if (!lifetime.IsCancellationRequested) { failure = error.Message; udpHandshake?.TrySetResult(false); Dispose(); }
            }
        }

        private void SignalUdpRetryWake()
        {
            try { udpRetryWake.Release(); }
            catch (SemaphoreFullException) { }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lifetime.Cancel();
            SignalUdpRetryWake();
            try { outgoingSignal.Release(); } catch (ObjectDisposedException) { }
            udpSocket?.Dispose(); socket.Abort(); socket.Dispose();
        }
    }
}
