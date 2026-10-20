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
        // The authority sends a room heartbeat every 75 ticks (3 seconds),
        // including idle players and spectators. Transport ACKs alone do not
        // prove that the room actor is still serving this session.
        public const int RoomHeartbeatTimeoutSeconds = 15;
        // Only one owner may mutate the replicated scene and input ledger.
        // Android can pause Unity's Update while managed transport threads run.
        private readonly object stateGate = new object();
        private readonly object backgroundLifecycleGate = new object();
        private CancellationTokenSource backgroundCancellation;
        private Task backgroundWorker;
        private Thread backgroundThread, receiverThread, senderThread, udpRetryThread;
        private long backgroundDeadlineAt, backgroundStartedAt;
        private uint backgroundStartedTick;
        private long backgroundIterations, backgroundLastPumpAt;
        public long BackgroundMaintenanceIterations { get { return Interlocked.Read(ref backgroundIterations); } }
        public double BackgroundPumpAgeMillis { get { long stamp = Interlocked.Read(ref backgroundLastPumpAt); return stamp == 0 ? 0 :
            Math.Max(0, Stopwatch.GetTimestamp() - stamp) * 1000.0 / Stopwatch.Frequency; } }
        public int BackgroundThreadId { get { return backgroundThread == null ? 0 : backgroundThread.ManagedThreadId; } }
        private const int MaxBackgroundResumePumpPasses = 8;
        private const double BackgroundResumeBudgetMillis = 50;
        private volatile bool backgroundMaintenance;
        private bool backgroundPumping, pendingBackgroundScene;
        private string pendingBackgroundProtocolError, pendingBackgroundEnded;
        public bool IsBackgroundMaintenanceActive { get { return backgroundMaintenance; } }
        private readonly ClientWebSocket socket = new ClientWebSocket();
        private UdpClient udpSocket;
        private readonly object udpGate = new object();
        private DatagramReliableChannel udpChannel;
        private DatagramLatestChannel udpLatestChannel;
        private DatagramLatestChannel udpControlChannel;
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
        // Presentation can retain each validated state, including visibility
        // changes inside a receive burst. This never delays transport ACKs.
        public event Action<ReplicatedScene, double> SceneCommitted;
        public double LastSceneArrivalSeconds { get; private set; }
        public int UdpTrafficClass { get; set; }
        public bool CompactDeltas { get; set; } = true;
        public bool TimedDatagrams { get; set; }
        public bool GapReports { get; set; }
        public bool IndependentControls { get; set; } = true;
        public bool IndependentControlsEnabled { get; private set; }
        public bool NativeSteering { get; set; } = true;
        public bool NativeSteeringEnabled { get; private set; }
        public bool VirusCapacityV1 { get; set; } = true;
        public bool VirusCapacityV1Enabled { get; private set; }
        public bool HeldFeed80 {get;set;}=true;
        public bool HeldFeed80Enabled {get;private set;}
        public bool FeedClicks {get;set;}=true;
        public bool FeedClicksEnabled {get;private set;}
        // Enable explicitly while owned action identity and camera recovery
        // are being validated. The current shipping path stays authoritative.
        public bool OwnedPrediction { get; set; }
        public bool PhysicsPolicies { get; set; } = true;
        public bool OwnedPredictionEnabled { get; private set; }
        public bool ActionBirths { get; set; }
        public bool ActionBirthsEnabled { get; private set; }
        public bool EnemyBodyIngestions { get; set; } = true;
        public bool MatchFeedback { get; set; } = true;
        public bool SpectatorCounts { get; set; } = true;
        public bool TeamLocations { get; set; } = true;
        public bool FriendLocations { get; set; } = true;
        public bool SpectatorCamera { get; set; } = true;
        private long nextSpectatorCameraAt;

        public bool SocialNotices { get; set; } = true;
        public bool RoomVoice { get; set; } = true;
        public bool VoiceFloorControl { get; set; } = true;
        public RoomVoiceState Voice { get; } = new RoomVoiceState();
        public string VoiceHttpEndpoint { get; internal set; }
        public bool EnemyBodyIngestionsEnabled { get; private set; }
        public bool PackedOwnedPhysics { get; set; } = true;
        public bool PackedOwnedPhysicsEnabled { get; private set; }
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
        private struct Outgoing { public byte[] Bytes; public SentInput Timing; public bool OpensControls; }
        private readonly ConcurrentQueue<Outgoing> outgoing = new ConcurrentQueue<Outgoing>();
        private readonly object controlSendGate = new object();
        private Outgoing? outgoingControl;
        private bool hasCameraView;
        private int cameraMinX, cameraMinY, cameraMaxX, cameraMaxY;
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
        private uint controlSequence, acknowledgedControlSequence;
        private uint feedStreamSequence;
        private bool queuedFeedHeld;
        private uint feedStreamStartedControlSequence;
        private int initialCommitSent;
        private bool inputCapabilityKnown;
        private long lastControlQueuedAt;
        private ControlFrame latestControl;
        private readonly Dictionary<uint,SentInput> controlTimings = new Dictionary<uint,SentInput>();
        private readonly Queue<uint> controlTimingOrder = new Queue<uint>();
        private const int MaxInFlightInputs = 6;
        private const int MaxPendingSplitActions = 32;
        private sealed class SentInput { public uint Sequence; public long SentAt, SendStartedAt; }
        private sealed class RoundTripProbe
        {
            public uint Id, RoomGeneration, SessionGeneration;
            public string RoomId;
            public readonly SentInput Timing = new SentInput();
        }
        private static int roundTripProbeSequence;
        private const int RoundTripProbeIntervalMillis = 1000;
        public const int RoundTripSampleTimeoutMillis = 5000;
        private RoundTripProbe roundTripProbe;
        private long nextRoundTripProbeAt, lastRoundTripReplyAt;
        private double roundTripMillis;
        // This is an application heartbeat round trip, including the room's
        // mailbox dispatch. It excludes the local send lock and UI Pump wait;
        // UDP transport SRTT remains available separately for diagnostics.
        public double RoundTripMillis { get { return HasRoundTripSample ? roundTripMillis : 0; } }
        public bool HasRoundTripSample { get { return IsConnected && !lifetime.IsCancellationRequested &&
            lastRoundTripReplyAt != 0 && RoundTripSampleAgeMillis <= RoundTripSampleTimeoutMillis; } }
        public double RoundTripSampleAgeMillis { get { return lastRoundTripReplyAt == 0 ? 0 :
            Math.Max(0, Stopwatch.GetTimestamp() - lastRoundTripReplyAt) * 1000.0 / Stopwatch.Frequency; } }
        public long RoundTripSampleCount { get; private set; }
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
        public bool IsConnected { get { return Volatile.Read(ref disposed) == 0 && (udpTransport ? udpSocket != null : socket.State == WebSocketState.Open) && failure == null; } }
        public bool Resynchronizing { get; private set; }
        public uint LastSubmittedInputSequence { get { return inputSequence; } }
        public uint LastAcknowledgedInputSequence { get { return lastInputResultSequence; } }
        public int InFlightInputCount { get { return inFlightInputs.Count; } }
        public int PendingSplitActionCount { get { return pendingSplits.Count; } }
        public uint LastSubmittedControlSequence { get { return controlSequence; } }
        public uint LastSubmittedFeedStreamSequence { get { return feedStreamSequence; } }
        public uint LastAcknowledgedControlSequence { get { return acknowledgedControlSequence; } }
        public double LastControlResultLatencyMillis { get; private set; }
        public double LastControlQueueMillis { get; private set; }
        public double LastControlSendQueueMillis { get; private set; }
        public double LastControlReceiveQueueMillis { get; private set; }
        public double LastControlMailboxMillis { get; private set; }
        public double LastControlSimulationMillis { get; private set; }
        public bool LastControlTimingAvailable { get; private set; }
        public event Action<ControlFrame> ControlSubmitted;
        public event Action<ControlResult> ControlProcessed;
        public double LastInputResultLatencyMillis { get; private set; }
        public double LastInputQueueMillis { get; private set; }
        public double LastInputMailboxMillis { get; private set; }
        public double LastInputSimulationMillis { get; private set; }
        public double LastInputSendQueueMillis { get; private set; }
        public double LastInputReceiveQueueMillis { get; private set; }
        public long BaselineCommits { get; private set; }
        private long lastStateCommittedAt;
        private long lastRoomActivityAt;
        private bool matchEnded;
        public double LastSceneQueueMillis { get; private set; }
        public double StateSilenceMillis { get { return lastStateCommittedAt == 0 ? 0 :
            (Stopwatch.GetTimestamp() - lastStateCommittedAt) * 1000.0 / Stopwatch.Frequency; } }
        public event Action<InputResult> InputProcessed;
        public event Action<InputFrame> InputSubmitted;
        public event Action<SplitFrame> SplitSubmitted;
        public event Action<string> ProtocolError;
        public event Action<string> MatchEnded;

        public async Task ConnectAsync(string endpoint, string ticket, string roomId, uint roomGeneration, CancellationToken cancellation)
        {
            Scene.AllowPackedOwnedPhysics = PackedOwnedPhysics && OwnedPrediction && IndependentControls;
            Scene.AllowPhysicsPolicies = PhysicsPolicies;
            Scene.AllowNativeSteering = NativeSteering && IndependentControls;
            Scene.AllowVirusCapacityV1 = VirusCapacityV1;
            Scene.AllowEnemyBodyIngestions = EnemyBodyIngestions && OwnedPrediction && IndependentControls;
            Scene.AllowTeamLocations = TeamLocations;
            Scene.AllowFriendLocations = FriendLocations;
            Scene.AllowSpectatorCamera = SpectatorCamera && IndependentControls;
            var endpointUri = new Uri(endpoint);
            if (endpointUri.Scheme == "udp")
            {
                await ConnectUdpAsync(endpointUri, ticket, roomId, roomGeneration, cancellation).ConfigureAwait(false);
                sender = SendLoopAsync(); return;
            }
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellation))
            {
                linked.CancelAfter(TimeSpan.FromSeconds(5));
                // Unity's Mono WebSocket implementation builds its default
                // Host from IdnHost, dropping the required IPv6 brackets.
                if (endpointUri.HostNameType == UriHostNameType.IPv6)
                    socket.Options.SetRequestHeader("Host", endpointUri.Authority);
                await socket.ConnectAsync(endpointUri, linked.Token).ConfigureAwait(false);
                await SendAsync(new Envelope { ProtocolVersion = 1, RoomId = roomId, RoomGeneration = roomGeneration,
                    Hello = new RoomHello { Ticket = ticket, CompactDeltas = CompactDeltas, IndependentControls = IndependentControls, FeedClicks=FeedClicks&&IndependentControls,HeldFeed80=HeldFeed80&&IndependentControls, MatchFeedback = MatchFeedback, TeamLocations = TeamLocations, FriendLocations = FriendLocations, SpectatorCamera = SpectatorCamera && IndependentControls, SocialNotices = MatchFeedback && SocialNotices, SpectatorCounts = MatchFeedback && SpectatorCounts, RoomVoice = RoomVoice, VoiceFloorControl=RoomVoice&&VoiceFloorControl,
                        OwnedPrediction = OwnedPrediction && IndependentControls,
                        PhysicsPolicies = PhysicsPolicies, NativeSteering = NativeSteering && IndependentControls, VirusCapacityV1 = VirusCapacityV1,
                        ActionBirths = ActionBirths && OwnedPrediction && IndependentControls,
                        EnemyBodyIngestions = EnemyBodyIngestions && OwnedPrediction && IndependentControls,
                        PackedOwnedPhysics = PackedOwnedPhysics && OwnedPrediction && IndependentControls } }, linked.Token).ConfigureAwait(false);
            }
            sender = SendLoopAsync();
            receiver = ReceiveLoopAsync();
        }

        private async Task ConnectUdpAsync(Uri endpoint, string ticket, string roomId, uint roomGeneration, CancellationToken cancellation)
        {
            if (endpoint.Port <= 0 || string.IsNullOrEmpty(endpoint.Host)) throw new InvalidDataException("Invalid UDP endpoint");
            if (UdpTrafficClass < 0 || UdpTrafficClass > 255) throw new ArgumentOutOfRangeException(nameof(UdpTrafficClass));
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellation))
            {
                linked.CancelAfter(TimeSpan.FromSeconds(5));
                // DnsSafeHost strips IPv6 URL brackets. Preserve the OS's DNS
                // address order and only try another family before sending a
                // hello: after that, admission may have consumed the ticket.
                IPAddress[] addresses = await ResolveUdpAddressesAsync(endpoint.DnsSafeHost, linked.Token).ConfigureAwait(false);
                SocketException lastConnectError = null;
                foreach (IPAddress resolvedAddress in addresses)
                {
                    linked.Token.ThrowIfCancellationRequested();
                    IPAddress address = resolvedAddress.IsIPv4MappedToIPv6 ? resolvedAddress.MapToIPv4() : resolvedAddress;
                    if (address.AddressFamily != AddressFamily.InterNetwork && address.AddressFamily != AddressFamily.InterNetworkV6) continue;
                    UdpClient candidate = null;
                    try
                    {
                        candidate = new UdpClient(address.AddressFamily);
                        // IPv4 TOS is not the IPv6 traffic-class socket option.
                        if (UdpTrafficClass != 0 && address.AddressFamily == AddressFamily.InterNetwork)
                            candidate.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.TypeOfService, UdpTrafficClass);
                        candidate.Connect(address, endpoint.Port);
                        candidate.Client.SendTimeout = 2000;
                        udpSocket = candidate;
                        break;
                    }
                    catch (SocketException error) { candidate?.Dispose(); lastConnectError = error; }
                    catch { candidate?.Dispose(); throw; }
                }
                if (udpSocket == null) throw lastConnectError ?? new SocketException((int)SocketError.AddressFamilyNotSupported);
                var random = new byte[4]; using (var generator = RandomNumberGenerator.Create()) generator.GetBytes(random);
                udpConnectionId = BitConverter.ToUInt32(random, 0); if (udpConnectionId == 0) udpConnectionId = 1;
                udpTransport = true; udpChannel = new DatagramReliableChannel(udpConnectionId);
                udpLatestChannel = new DatagramLatestChannel(udpConnectionId); Scene.AllowLatestState = true;
                udpControlChannel = new DatagramLatestChannel(udpConnectionId);
                udpHandshake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                receiver = ReceiveLoopAsync();
                udpRetry = RetryUdpLoopAsync();
                var hello = new Envelope { ProtocolVersion = 1, RoomId = roomId, RoomGeneration = roomGeneration,
                    Hello = new RoomHello { Ticket = ticket, LatestState = true, CompactDeltas = CompactDeltas, TimedDatagrams = TimedDatagrams, GapReports = GapReports, IndependentControls = IndependentControls, FeedClicks=FeedClicks&&IndependentControls,HeldFeed80=HeldFeed80&&IndependentControls, MatchFeedback = MatchFeedback, TeamLocations = TeamLocations, FriendLocations = FriendLocations, SpectatorCamera = SpectatorCamera && IndependentControls, SocialNotices = MatchFeedback && SocialNotices, SpectatorCounts = MatchFeedback && SpectatorCounts, RoomVoice = RoomVoice, VoiceFloorControl=RoomVoice&&VoiceFloorControl,
                        OwnedPrediction = OwnedPrediction && IndependentControls,
                        PhysicsPolicies = PhysicsPolicies, NativeSteering = NativeSteering && IndependentControls, VirusCapacityV1 = VirusCapacityV1,
                        ActionBirths = ActionBirths && OwnedPrediction && IndependentControls,
                        EnemyBodyIngestions = EnemyBodyIngestions && OwnedPrediction && IndependentControls,
                        PackedOwnedPhysics = PackedOwnedPhysics && OwnedPrediction && IndependentControls } };
                await SendDatagramAsync(hello.ToByteArray(), DatagramProtocol.FlagReliable | DatagramProtocol.FlagHandshake).ConfigureAwait(false);
                var completed = await Task.WhenAny(udpHandshake.Task, Task.Delay(TimeSpan.FromSeconds(5), linked.Token)).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                if (completed != udpHandshake.Task || !udpHandshake.Task.Result) throw new TimeoutException("UDP handshake timeout");
            }
        }

        private static async Task<IPAddress[]> ResolveUdpAddressesAsync(string host, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (IPAddress.TryParse(host, out IPAddress literal)) return new[] { literal };
            Task<IPAddress[]> resolving = Dns.GetHostAddressesAsync(host);
            Task completed = await Task.WhenAny(resolving, Task.Delay(TimeSpan.FromSeconds(5), cancellation)).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (completed != resolving) throw new TimeoutException("UDP DNS lookup timeout");
            return await resolving.ConfigureAwait(false);
        }

        private Task SendLoopAsync()
        {
            if (udpTransport) return StartDedicatedThread("Ball UDP TX", SendUdpLoop, out senderThread);
            return SendWebSocketLoopAsync();
        }
        private async Task SendWebSocketLoopAsync()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    await outgoingSignal.WaitAsync(lifetime.Token).ConfigureAwait(false);
                    while (TryTakeOutgoing(out var next, out bool control))
                    {
                        if (control) await SendQueuedControlAsync(next).ConfigureAwait(false);
                        else
                        {
                            Interlocked.Decrement(ref queuedOutgoingMessages);
                            Interlocked.Add(ref queuedOutgoingBytes, -next.Bytes.Length);
                            await SendQueuedBytesAsync(next.Bytes, lifetime.Token, next.Timing).ConfigureAwait(false);
                            if (next.OpensControls) Volatile.Write(ref initialCommitSent, 1);
                        }
                    }
                }
            }
            catch (Exception error) when (error is WebSocketException || error is OperationCanceledException ||
                error is ObjectDisposedException || error is SocketException || error is InvalidDataException)
            { if (!lifetime.IsCancellationRequested) failure = error.Message; }
        }

        private Task ReceiveLoopAsync()
        {
            if (udpTransport) return StartDedicatedThread("Ball UDP RX", ReceiveUdpLoop, out receiverThread);
            return ReceiveWebSocketLoopAsync();
        }
        private async Task ReceiveWebSocketLoopAsync()
        {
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

        private void ReceiveUdpLoop()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    IPEndPoint remote = null;
                    var bytes = udpSocket.Receive(ref remote);
                    if (!DatagramProtocol.TryDecodeBorrowed(bytes, out var header, out var borrowed) || header.ConnectionId != udpConnectionId) continue;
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

        // Main-thread handoff. No Unity or presentation callback is ever made by
        // the short-lived background owner, even when Update continues on a desktop.
        public void Pump(float? presentationAlpha = null, NetworkPrediction prediction = null)
        {
            lock (stateGate)
            {
                // Retain the handoff barrier even if the worker has already
                // timed out or been disposed. End must join it explicitly.
                if (backgroundWorker != null) return;
                DispatchBackgroundCallbacks();
                if (disposed != 0) return;
                PumpCore(presentationAlpha, prediction);
            }
        }

        private void PumpCore(float? presentationAlpha = null, NetworkPrediction prediction = null)
        {
            if (baselineChunks != null && HasBaselineChunkTimedOut())
            {
                ResetBaselineChunks();
                failure = "baseline_chunk_timeout";
                NotifyProtocolError(failure);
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
                            Scene.BeginPresentationFrame(presentationAlpha.Value, prediction);
                            presentationStarted = true;
                        }
                        uint previousState = Scene.StateId, previousBaseline = Scene.BaselineId,
                            previousSubscription = Scene.SubscriptionGeneration;
                        // Negotiate before Apply: a rejected capability must
                        // never leave half of a scene committed to the client.
                        if (message.PayloadCase == Envelope.PayloadOneofCase.Baseline)
                        {
                            bool controls = message.Baseline.IndependentControls;
                            uint virusPolicy = message.Baseline.VirusCapacityPolicy;
                            if (virusPolicy > 1 || virusPolicy == 1 && !VirusCapacityV1 ||
                                inputCapabilityKnown && (virusPolicy == 1) != VirusCapacityV1Enabled)
                                throw new InvalidDataException("Virus capacity policy changed or was not negotiated");
                            if(message.Baseline.NativeSteering&&(!NativeSteering||!controls)||inputCapabilityKnown&&message.Baseline.NativeSteering!=NativeSteeringEnabled)
                                throw new InvalidDataException("Native steering capability changed");
                            if(message.Baseline.HeldFeed80&&(!HeldFeed80||!controls)||inputCapabilityKnown&&message.Baseline.HeldFeed80!=HeldFeed80Enabled)throw new InvalidDataException("Held feed capability changed");
                            if(message.Baseline.FeedClicks&&(!FeedClicks||!controls)||inputCapabilityKnown&&message.Baseline.FeedClicks!=FeedClicksEnabled)throw new InvalidDataException("Feed click capability changed");
                            bool owned = message.Baseline.OwnedPrediction != null;
                            if (owned && !PhysicsPolicies &&
                                (message.Baseline.InteractionSchedule != 0 || message.Baseline.DecayPolicy != 0))
                                throw new InvalidDataException("Unnegotiated physics policies");
                            bool births = owned && message.Baseline.OwnedPrediction.ActionBirths != null;
                            bool packing = message.Baseline.PackedOwnedPhysics;
                            bool enemyIngestions = owned && message.Baseline.OwnedPrediction.HasEnemyBodyIngestions;
                            if ((controls && !IndependentControls) || (inputCapabilityKnown && controls != IndependentControlsEnabled) ||
                                (owned && (!OwnedPrediction || !controls)) ||
                                (inputCapabilityKnown && owned != OwnedPredictionEnabled) ||
                                (births && (!ActionBirths || !owned || !controls)) ||
                                (inputCapabilityKnown && births != ActionBirthsEnabled) ||
                                (packing && (!PackedOwnedPhysics || !owned || !controls)) ||
                                (inputCapabilityKnown && packing != PackedOwnedPhysicsEnabled) ||
                                (enemyIngestions && (!EnemyBodyIngestions || !owned || !controls)) ||
                                (inputCapabilityKnown && enemyIngestions != EnemyBodyIngestionsEnabled))
                                throw new InvalidDataException("Input capability changed inside a session");
                        }
                        var ownedCandidate = message.PayloadCase == Envelope.PayloadOneofCase.Baseline
                            ? message.Baseline.OwnedPrediction : message.Delta.OwnedPrediction;
                        if (ownedCandidate != null && (ownedCandidate.ProcessedControlSeq > controlSequence ||
                            ownedCandidate.ProcessedSplitSeq > inputSequence))
                            throw new InvalidDataException("Owned state confirms an unsubmitted input");
                        if (ownedCandidate != null && ownedCandidate.ActionBirths != null)
                        {
                            var births = ownedCandidate.ActionBirths;
                            if (births.FeedStreamSeq > feedStreamSequence)
                                throw new InvalidDataException("Action birth state confirms an unsubmitted feed stream");
                            foreach (var receipt in births.Receipts)
                                if (receipt.SplitActionSeq > inputSequence || receipt.FeedStreamSeq > feedStreamSequence)
                                    throw new InvalidDataException("Action birth receipt confirms an unsubmitted action");
                        }
                        Scene.Apply(message, false);
                        if (message.PayloadCase == Envelope.PayloadOneofCase.Baseline)
                        {
                            bool enabled = message.Baseline.IndependentControls;
                            if ((enabled && !IndependentControls) || (inputCapabilityKnown && enabled != IndependentControlsEnabled))
                                throw new InvalidDataException("Input capability changed inside a session");
                            IndependentControlsEnabled = enabled; NativeSteeringEnabled=message.Baseline.NativeSteering; FeedClicksEnabled=message.Baseline.FeedClicks;HeldFeed80Enabled=message.Baseline.HeldFeed80; inputCapabilityKnown = true;
                            VirusCapacityV1Enabled = message.Baseline.VirusCapacityPolicy == 1;
                            OwnedPredictionEnabled = message.Baseline.OwnedPrediction != null;
                            ActionBirthsEnabled = message.Baseline.OwnedPrediction != null && message.Baseline.OwnedPrediction.ActionBirths != null;
                            PackedOwnedPhysicsEnabled = message.Baseline.PackedOwnedPhysics;
                            EnemyBodyIngestionsEnabled = message.Baseline.OwnedPrediction != null &&
                                message.Baseline.OwnedPrediction.HasEnemyBodyIngestions;
                        }
                        var committedBirths=Scene.VerifiedActionBirths;
                        if(ActionBirthsEnabled && committedBirths!=null && !committedBirths.FeedHeld &&
                            committedBirths.FeedStreamSeq!=0 && committedBirths.FeedStreamSeq==feedStreamSequence &&
                            queuedFeedHeld && feedStreamStartedControlSequence!=0 &&
                            Scene.ProcessedOwnedControlSequence>=feedStreamStartedControlSequence)
                        {
                            // The server selected this stream and closed it
                            // (e.g. its three-second control lease expired).
                            // A continued hold resumes on a fresh identity.
                            queuedFeedHeld=false; latestNeedsSend=hasLatestCommand;
                        }
                        if (Scene.StateId != previousState || Scene.BaselineId != previousBaseline ||
                            Scene.SubscriptionGeneration != previousSubscription)
                        {
                            lastStateCommittedAt = Stopwatch.GetTimestamp();
                            LastSceneQueueMillis = received.ArrivedAt == 0 ? 0 :
                                (lastStateCommittedAt - received.ArrivedAt) * 1000.0 / Stopwatch.Frequency;
                            if (message.PayloadCase == Envelope.PayloadOneofCase.Baseline) BaselineCommits++;
                            else CompactEntityUpdates += message.Delta.Motions.Count;
                            LastSceneArrivalSeconds = (received.ArrivedAt == 0 ? lastStateCommittedAt : received.ArrivedAt) /
                                (double)Stopwatch.Frequency;
                            NotifySceneCommitted();
                        }
                        if (Scene.IsCurrentState(message))
                        {
                            latestAcknowledgmentSource = message;
                            lastRoomActivityAt = received.ArrivedAt == 0 ? Stopwatch.GetTimestamp() : received.ArrivedAt;
                        }
                        if (message.PayloadCase == Envelope.PayloadOneofCase.Baseline) Resynchronizing = false;
                    }
                    else if (Scene.Ready && message.SessionGeneration == Scene.SessionGeneration && message.RoomGeneration == Scene.RoomGeneration &&
                        message.RoomId == Scene.RoomId)
                    {
                        if (message.PayloadCase == Envelope.PayloadOneofCase.VoiceSession)
                        {
                            if(!RoomVoice)throw new InvalidDataException("Unnegotiated voice session");
                            Voice.Configure(message.VoiceSession);
                        }
                        else if(message.PayloadCase==Envelope.PayloadOneofCase.VoiceFloor)
                        {
                            if(!RoomVoice||!VoiceFloorControl)throw new InvalidDataException("Unnegotiated voice floor");
                            Voice.ApplyFloor(message.VoiceFloor,Scene.Config.Players,received.ArrivedAt);
                        }
                        else if(message.PayloadCase==Envelope.PayloadOneofCase.VoiceNotice)
                        {
                            if(!RoomVoice)throw new InvalidDataException("Unnegotiated voice notice");
                            Voice.Enqueue(message.VoiceNotice,message.ServerTick,Scene.Config.Players,received.ArrivedAt);
                        }
                        else if (message.PayloadCase == Envelope.PayloadOneofCase.Feedback)
                        {
                            if(!MatchFeedback || !SocialNotices && message.Feedback.Social.Count > 0 || !SpectatorCounts && message.Feedback.HasSpectatorCount) throw new InvalidDataException("Unnegotiated match feedback");
                            Scene.Feedback.Apply(message.Feedback,message.ServerTick,Scene.Config.Players);
                        }
                        else if (message.PayloadCase == Envelope.PayloadOneofCase.Heartbeat)
                        {
                            if (!message.Heartbeat.Reply)
                                QueueSend(Wrap(envelope => envelope.Heartbeat = new Heartbeat { ProbeId = message.Heartbeat.ProbeId, Reply = true }));
                            else AcceptRoundTripReply(message, received.ArrivedAt);
                        }
                        else if (message.PayloadCase == Envelope.PayloadOneofCase.InputResult) AcceptInputResult(message.InputResult, received.ArrivedAt);
                        else if (message.PayloadCase == Envelope.PayloadOneofCase.ControlResult) AcceptControlResult(message.ControlResult, received.ArrivedAt);
                        else if (message.PayloadCase == Envelope.PayloadOneofCase.Error)
                        {
                            NotifyProtocolError(message.Error.Code);
                            if (message.Error.Code == "action_birth_window")
                            { failure = message.Error.Code; Dispose(); return; }
                        }
                        else if (message.PayloadCase == Envelope.PayloadOneofCase.Ended)
                        {
                            if (!matchEnded)
                            {
                                matchEnded = true;
                                if (backgroundPumping) pendingBackgroundEnded = message.Ended.Reason ?? "";
                                else MatchEnded?.Invoke(message.Ended.Reason);
                            }
                        }
                        lastRoomActivityAt = received.ArrivedAt == 0 ? Stopwatch.GetTimestamp() : received.ArrivedAt;
                    }
                }
                catch (InvalidOperationException error)
                {
                    NotifyProtocolError(error.Message);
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
                    NotifyProtocolError(error.Message);
                    Dispose();
                    return;
                }
                finally { ReturnReceived(received); }
            }
            if (presentationStarted) Scene.EndPresentationFrame();
            if (latestAcknowledgmentSource != null)
                latestAcknowledgment = Scene.CreateAcknowledgment(latestAcknowledgmentSource);
            if (latestAcknowledgment != null) QueueSend(latestAcknowledgment);
            if (Scene.Ready && !matchEnded && !lifetime.IsCancellationRequested && lastRoomActivityAt != 0 &&
                Stopwatch.GetTimestamp() - lastRoomActivityAt >= (long)RoomHeartbeatTimeoutSeconds * Stopwatch.Frequency)
            {
                failure = "room_heartbeat_timeout";
                Dispose();
                return;
            }
            // StartBackgroundMaintenance replaces intent with Stop and drops
            // waiting splits before ownership changes. Keep flushing that one
            // neutral intent if a legacy FIFO window was full at the handoff;
            // retrying it cannot perform a feed/split or restore steering.
            FlushInputs();
            UpdateRoundTripProbe();
        }

        /// <summary>
        /// Transfer the live scene/ACK/heartbeat owner away from Unity Update.
        /// This is bounded best effort, not a guarantee that Android keeps the
        /// process alive. The caller must hold its platform background lease.
        /// </summary>
        public bool StartBackgroundMaintenance(double maxSeconds = 120)
        {
            long startedAt = Stopwatch.GetTimestamp();
            if (double.IsNaN(maxSeconds) || double.IsInfinity(maxSeconds) || maxSeconds <= 0 || maxSeconds > 120)
                throw new ArgumentOutOfRangeException(nameof(maxSeconds));
            lock (backgroundLifecycleGate)
            {
                lock (stateGate) if (backgroundMaintenance) return IsConnected;
                EndBackgroundMaintenanceCore();
                lock (stateGate)
                {
                    if (disposed != 0 || !Scene.Ready || !IsConnected || matchEnded) return false;
                    // A pause cancels local action intent. Already written FIFO
                    // actions retain their identities and result validation;
                    // waiting, unsent splits are deliberately discarded.
                    pendingSplits.Clear();
                    latestCommand = new PlayerCommand();
                    hasLatestCommand = latestNeedsSend = true;
                    FlushInputs();
                    hasLatestCommand = false;
                    DrainBackgroundNotices();
                    if (disposed != 0 || !IsConnected) return false;
                    var cancellation = new CancellationTokenSource();
                    backgroundCancellation = cancellation;
                    backgroundMaintenance = true;
                    backgroundStartedAt = startedAt;
                    backgroundStartedTick = Scene.ServerTick;
                    Interlocked.Exchange(ref backgroundIterations, 0);
                    Interlocked.Exchange(ref backgroundLastPumpAt, startedAt);
                    backgroundDeadlineAt = startedAt + (long)(maxSeconds * Stopwatch.Frequency);
                    long deadline = backgroundDeadlineAt;
                    try
                    {
                        backgroundWorker = StartDedicatedThread("Ball Match BG",
                            () => MaintainBackground(deadline, cancellation.Token), out backgroundThread);
                        return true;
                    }
                    catch (Exception)
                    {
                        backgroundThread = null; backgroundWorker = null;
                        backgroundCancellation = null; backgroundMaintenance = false;
                        cancellation.Dispose(); Dispose(); return false;
                    }
                }
            }
        }

        /// <summary>
        /// Synchronously return scene ownership to the caller. Call before any
        /// presentation/audio/prediction reads. Pump dispatches the latest scene
        /// and at most one terminal/error notification on the caller's thread.
        /// </summary>
        public bool EndBackgroundMaintenance()
        {
            lock (backgroundLifecycleGate) return EndBackgroundMaintenanceCore();
        }

        private bool EndBackgroundMaintenanceCore()
        {
            Task worker;
            Thread thread;
            CancellationTokenSource cancellation;
            lock (stateGate)
            {
                worker = backgroundWorker;
                thread = backgroundThread;
                cancellation = backgroundCancellation;
                if (worker == null && cancellation == null) return IsConnected && failure == null && Scene.Ready;
                // Android can freeze the entire process. In that case the
                // worker has had no chance to enforce its deadline before the
                // resume callback cancels it. Never retain that expired lease.
                if (disposed == 0 && Stopwatch.GetTimestamp() >= backgroundDeadlineAt)
                {
                    if (failure == null) failure = "background_maintenance_timeout";
                    Dispose();
                }
                backgroundMaintenance = false;
                cancellation?.Cancel();
                // Keep backgroundWorker non-null as the ownership barrier until
                // after Join and the final bounded drain. Concurrent Update or
                // input calls cannot sneak into this handoff interval.
            }
            // Never wait while holding stateGate: the worker needs that lock to
            // complete an in-progress packet and observe cancellation.
            // A dedicated native thread does not need Unity's suspended
            // ThreadPool to finish its cancellation or complete a Task await.
            if (thread != null && thread != Thread.CurrentThread) thread.Join();
            else if (thread == null && worker != null) worker.GetAwaiter().GetResult();
            bool retained;
            lock (stateGate)
            {
                if (disposed == 0 && failure == null)
                {
                    backgroundPumping = true;
                    try
                    {
                        // The last receive burst may have arrived after the
                        // worker's final 20ms turn. Commit it silently before
                        // priming audio/presentation on the caller's thread.
                        // Never wait for new traffic or drain an unbounded flood.
                        long until = Stopwatch.GetTimestamp() +
                            (long)(BackgroundResumeBudgetMillis * Stopwatch.Frequency / 1000);
                        int passes = MaxBackgroundResumePumpPasses;
                        while (disposed == 0 && failure == null && HasQueuedIncoming() &&
                            passes-- > 0 && Stopwatch.GetTimestamp() < until)
                            PumpCore();
                        if (disposed == 0 && failure == null && HasQueuedIncoming())
                        { failure = "background_resume_backlog"; Dispose(); }
                    }
                    catch (Exception)
                    {
                        if (disposed == 0) { failure = "background_resume_failed"; Dispose(); }
                    }
                    finally { backgroundPumping = false; }
                }
                if (disposed == 0 && failure == null && !matchEnded && backgroundStartedAt != 0)
                {
                    double elapsed = Math.Max(0, Stopwatch.GetTimestamp() - backgroundStartedAt) / (double)Stopwatch.Frequency;
                    double advanced = Scene.ServerTick >= backgroundStartedTick ?
                        (Scene.ServerTick - backgroundStartedTick) * (double)MatchConfig.Step : 0;
                    // Queued datagrams can be read only after an OS/runtime
                    // freeze and look freshly received. Tick progress prevents
                    // those stale packets from falsely renewing room health.
                    if (elapsed >= RoomHeartbeatTimeoutSeconds && advanced + 5 < elapsed)
                    { failure = "background_scene_stale"; Dispose(); }
                }
                DrainBackgroundNotices();
                hasLatestCommand = latestNeedsSend = false;
                backgroundWorker = null;
                backgroundThread = null;
                backgroundCancellation = null;
                backgroundDeadlineAt = backgroundStartedAt = 0;
                retained = IsConnected && failure == null && Scene.Ready;
            }
            cancellation?.Dispose();
            return retained;
        }

        private bool HasQueuedIncoming()
        { return deferredIncoming.Count != 0 || !incoming.IsEmpty; }

        private void MaintainBackground(long deadline, CancellationToken cancellation)
        {
            try
            {
                while (!cancellation.IsCancellationRequested)
                {
                    lock (stateGate)
                    {
                        if (!backgroundMaintenance || disposed != 0) return;
                        if (Stopwatch.GetTimestamp() >= deadline)
                        {
                            failure = "background_maintenance_timeout";
                            Dispose();
                            return;
                        }
                        Interlocked.Increment(ref backgroundIterations);
                        Interlocked.Exchange(ref backgroundLastPumpAt, Stopwatch.GetTimestamp());
                        backgroundPumping = true;
                        try { PumpCore(); }
                        finally { backgroundPumping = false; DrainBackgroundNotices(); }
                        if (failure != null) { Dispose(); return; }
                    }
                    if (cancellation.WaitHandle.WaitOne(20)) return;
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception)
            {
                // An unexpected worker error cannot escape as an unobserved
                // task exception or leave a half-owned scene for the renderer.
                lock (stateGate)
                {
                    if (disposed == 0) { failure = "background_maintenance_failed"; Dispose(); }
                }
            }
        }

        private void NotifySceneCommitted()
        {
            if (backgroundPumping) pendingBackgroundScene = true;
            else SceneCommitted?.Invoke(Scene, LastSceneArrivalSeconds);
        }
        private void NotifyProtocolError(string reason)
        {
            if (backgroundPumping) pendingBackgroundProtocolError = reason;
            else ProtocolError?.Invoke(reason);
        }
        private void DrainBackgroundNotices()
        {
            while (Scene.Feedback.TryDequeue(out _)) { }
            while (Scene.Feedback.TryDequeueSocial(out _)) { }
            Voice.DiscardNotices();
        }
        private void DispatchBackgroundCallbacks()
        {
            bool changed = pendingBackgroundScene;
            string error = pendingBackgroundProtocolError, ended = pendingBackgroundEnded;
            pendingBackgroundScene = false;
            pendingBackgroundProtocolError = pendingBackgroundEnded = null;
            if (changed && Scene.Ready) SceneCommitted?.Invoke(Scene, LastSceneArrivalSeconds);
            if (error != null) ProtocolError?.Invoke(error);
            if (ended != null) MatchEnded?.Invoke(ended);
        }

        private void UpdateRoundTripProbe()
        {
            long now = Stopwatch.GetTimestamp();
            if (lastRoundTripReplyAt != 0 &&
                (now - lastRoundTripReplyAt) * 1000.0 / Stopwatch.Frequency > RoundTripSampleTimeoutMillis)
            { lastRoundTripReplyAt = 0; roundTripMillis = 0; }
            if (!Scene.Ready || Resynchronizing || matchEnded || !IsConnected || lifetime.IsCancellationRequested) return;
            if (roundTripProbe != null)
            {
                long sentAt = Interlocked.Read(ref roundTripProbe.Timing.SendStartedAt);
                // A queued but not yet sent probe keeps its slot: a blocked
                // sender must never accumulate periodic telemetry messages.
                if (sentAt == 0 || (now - sentAt) * 1000.0 / Stopwatch.Frequency < RoundTripSampleTimeoutMillis) return;
                roundTripProbe = null;
            }
            if (now < nextRoundTripProbeAt) return;
            uint id = unchecked((uint)Interlocked.Increment(ref roundTripProbeSequence));
            if (id == 0) id = unchecked((uint)Interlocked.Increment(ref roundTripProbeSequence));
            var probe = new RoundTripProbe { Id = id, RoomId = Scene.RoomId,
                RoomGeneration = Scene.RoomGeneration, SessionGeneration = Scene.SessionGeneration };
            roundTripProbe = probe;
            nextRoundTripProbeAt = now + (long)RoundTripProbeIntervalMillis * Stopwatch.Frequency / 1000;
            QueueSend(Wrap(envelope => envelope.Heartbeat = new Heartbeat { ProbeId = id }), probe.Timing);
        }

        private void AcceptRoundTripReply(Envelope message, long arrivedAt)
        {
            var probe = roundTripProbe;
            if (probe == null || message.Heartbeat.ProbeId != probe.Id || message.RoomId != probe.RoomId ||
                message.RoomGeneration != probe.RoomGeneration || message.SessionGeneration != probe.SessionGeneration) return;
            long sentAt = Interlocked.Read(ref probe.Timing.SendStartedAt);
            if (sentAt == 0 || arrivedAt < sentAt) return;
            double sample = (arrivedAt - sentAt) * 1000.0 / Stopwatch.Frequency;
            roundTripProbe = null;
            // A late echo cannot turn an unresponsive connection green, and
            // samples are not aged from the later UI processing time.
            if (sample > RoundTripSampleTimeoutMillis ||
                (Stopwatch.GetTimestamp() - arrivedAt) * 1000.0 / Stopwatch.Frequency > RoundTripSampleTimeoutMillis) return;
            bool previousExpired = lastRoundTripReplyAt == 0 ||
                (arrivedAt - lastRoundTripReplyAt) * 1000.0 / Stopwatch.Frequency > RoundTripSampleTimeoutMillis;
            roundTripMillis = previousExpired ? sample : roundTripMillis + (sample - roundTripMillis) * .2;
            lastRoundTripReplyAt = arrivedAt;
            RoundTripSampleCount++;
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
            if (!backgroundPumping) InputProcessed?.Invoke(result);
        }

        private void AcceptControlResult(ControlResult result,long arrivedAt)
        {
            if (!IndependentControlsEnabled || result.ControlSeq == 0 || result.ControlSeq > controlSequence)
                throw new InvalidDataException("Invalid control result sequence");
            if (result.ControlSeq <= acknowledgedControlSequence) return;
            acknowledgedControlSequence = result.ControlSeq;
            LastControlTimingAvailable = controlTimings.TryGetValue(result.ControlSeq,out var sent);
            if (LastControlTimingAvailable)
            {
                long now=Stopwatch.GetTimestamp(), started=Interlocked.Read(ref sent.SendStartedAt);
                if (started == 0) throw new InvalidDataException("Control result for an unsent sample");
                LastControlResultLatencyMillis=Math.Max(0,now-sent.SentAt)*1000.0/Stopwatch.Frequency;
                LastControlQueueMillis=result.QueueMicros/1000.0;
                LastControlMailboxMillis=result.MailboxMicros/1000.0;
                LastControlSimulationMillis=result.SimulationMicros/1000.0;
                LastControlSendQueueMillis=Math.Max(0,started-sent.SentAt)*1000.0/Stopwatch.Frequency;
                LastControlReceiveQueueMillis=arrivedAt==0?0:Math.Max(0,now-arrivedAt)*1000.0/Stopwatch.Frequency;
            }
            while(controlTimingOrder.Count>0&&controlTimingOrder.Peek()<=acknowledgedControlSequence)
                controlTimings.Remove(controlTimingOrder.Dequeue());
            if (!backgroundPumping) ControlProcessed?.Invoke(result);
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
            lock (stateGate)
            {
                if (backgroundWorker != null || disposed != 0) return;
                SubmitCore(command);
            }
        }
        public void SubmitAction(PlayerCommand command)
        {
            lock(stateGate)
            {
                if(backgroundWorker!=null||disposed!=0)return;
                if(!IndependentControlsEnabled) { SubmitCore(command);return; }
                if(!Scene.Ready||Scene.ControlledSlot<0||!IsConnected)return;
                if(!FeedClicksEnabled)command.FeedClick=false;
                ValidateOutgoingCommand(command);
                EnqueueActions(command);
                FlushInputs();
            }
        }
        private void SubmitCore(PlayerCommand command)
        {
            if (!Scene.Ready || Scene.ControlledSlot < 0 || !IsConnected) return;
            if(!FeedClicksEnabled)command.FeedClick=false;
            ValidateOutgoingCommand(command);
            // A KeepDirection sample must also preserve a preceding unsent steering change.
            if (!command.HasNativeSteering && command.KeepLastDirection && command.Direction.LengthSquared <= .000001f && hasLatestCommand)
            {
                command.Direction = latestCommand.Direction; command.KeepLastDirection = latestCommand.KeepLastDirection;
                command.HasNativeSteering=latestCommand.HasNativeSteering;
                command.NativeWay=latestCommand.NativeWay;command.NativePower=latestCommand.NativePower;
            }
            if (IndependentControlsEnabled) command.KeepLastDirection=false;
            latestCommand = command; latestCommand.Split = false;latestCommand.FeedClick=false;latestCommand.FeedClickMilliseconds=0;latestCommand.FeedClickDirection=new V2();
            hasLatestCommand = latestNeedsSend = true; commandRevision++;
            EnqueueActions(command);
            FlushInputs();
        }
        private void ValidateOutgoingCommand(PlayerCommand command)
        {
            if(command.HasNativeSteering)
            {
                if(!NativeSteeringEnabled)throw new ArgumentException("Unnegotiated native steering",nameof(command));
                NativeSteeringRules.ValidateCommand(command);
            }
            if(!NativeSteeringEnabled)return;
            if(command.Split)ValidateCapturedActionDirection(command.HasSplitDirection?command.SplitDirection:command.Direction);
            if(command.FeedClick)ValidateCapturedActionDirection(command.FeedClickDirection);
        }
        private static void ValidateCapturedActionDirection(V2 direction)
        {
            if(!IsFinite(direction.X)||!IsFinite(direction.Y)||direction.X < -1f||direction.X > 1f||direction.Y < -1f||direction.Y > 1f)
                throw new ArgumentException("Invalid captured action direction",nameof(direction));
        }
        private void EnqueueActions(PlayerCommand command)
        {
            if (command.Split||command.FeedClick&&FeedClicksEnabled)
            {
                if (pendingSplits.Count+(command.Split&&command.FeedClick&&FeedClicksEnabled?2:1)>MaxPendingSplitActions) { failure = "split_queue_limit"; Dispose(); return; }
                if(command.Split&&command.FeedClick&&FeedClicksEnabled){var divide=command;divide.FeedClick=false;pendingSplits.Enqueue(new PendingSplit {Command=divide,Revision=commandRevision});command.Split=false;}
                pendingSplits.Enqueue(new PendingSplit { Command = command, Revision = commandRevision });
            }
        }

        // Report the final rendered orthographic camera, never the server's
        // previous AOI rectangle. Updating this view creates no input/action
        // sequence and does not affect local prediction or control intent.
        public void SetCameraView(float minX, float minY, float maxX, float maxY)
        {
            lock (stateGate)
            {
                if (backgroundWorker != null || disposed != 0) return;
                SetCameraViewCore(minX, minY, maxX, maxY);
            }
        }
        private void SetCameraViewCore(float minX, float minY, float maxX, float maxY)
        {
            bool valid = false;
            int left = 0, bottom = 0, right = 0, top = 0;
            if (Scene.Ready && IsFinite(minX) && IsFinite(minY) && IsFinite(maxX) && IsFinite(maxY) &&
                minX < maxX && minY < maxY)
            {
                const double world = 250, scale = 1024;
                // Clamp before integer conversion so arbitrarily large finite
                // camera coordinates cannot overflow. Floor/ceil conservatively
                // contain the complete camera intersection at subpixel edges.
                left = (int)Math.Floor(Math.Max(0, Math.Min(world, minX)) * scale);
                bottom = (int)Math.Floor(Math.Max(0, Math.Min(world, minY)) * scale);
                right = (int)Math.Ceiling(Math.Max(0, Math.Min(world, maxX)) * scale);
                top = (int)Math.Ceiling(Math.Max(0, Math.Min(world, maxY)) * scale);
                valid = left < right && bottom < top;
            }
            // This runs at the render rate. Retain scalars and allocate the
            // detached protobuf only when a new control actually uses it.
            lock (controlSendGate)
            {
                hasCameraView = valid;
                cameraMinX = left; cameraMinY = bottom; cameraMaxX = right; cameraMaxY = top;
            }
        }

        private static bool IsFinite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }

        private ViewRect CopyCameraView()
        {
            lock (controlSendGate) return !hasCameraView ? null : new ViewRect {
                MinX = cameraMinX, MinY = cameraMinY, MaxX = cameraMaxX, MaxY = cameraMaxY };
        }

        public void SetFriendLocationGrant(string authorization)
        {
            lock (stateGate)
            {
                if (backgroundWorker != null || disposed != 0 || !Scene.Ready || !Scene.FriendLocationsEnabled ||
                    Scene.ControlledSlot < 0 || !IsConnected || string.IsNullOrEmpty(authorization) || authorization.Length > 8192) return;
                QueueSend(Wrap(e => e.FriendLocationGrant = new FriendLocationGrant { Authorization = authorization }));
            }
        }

        private void FlushSpectatorCamera()
        {
            if (!Scene.Ready || !Scene.SpectatorCameraEnabled || !IndependentControlsEnabled || !IsConnected ||
                Resynchronizing || Volatile.Read(ref initialCommitSent) == 0) return;
            long now = Stopwatch.GetTimestamp();
            if (now < nextSpectatorCameraAt) return;
            var view = CopyCameraView();
            if (view == null) return;
            if (controlSequence >= uint.MaxValue - 1) { failure = "control_sequence_limit"; Dispose(); return; }
            nextSpectatorCameraAt = now + Stopwatch.Frequency / 10;
            QueueControl(new ControlFrame { ControlSeq = ++controlSequence, CameraView = view }, null);
        }

        private void FlushInputs()
        {
            if (Scene.ControlledSlot < 0) { FlushSpectatorCamera(); return; }
            if (!Scene.Ready || (Resynchronizing && !IndependentControlsEnabled) || Scene.ControlledSlot < 0 || !IsConnected) return;
            if (IndependentControlsEnabled)
            {
                // SceneCommitted callbacks can submit before Pump queues the
                // first acknowledgment. Keep gameplay intent local until that
                // commit has actually been written. UDP can still reorder the
                // two lanes; the authority keeps one latest precommit control.
                if (Volatile.Read(ref initialCommitSent) == 0) return;
                // Controls never wait for the FIFO action-result window. The
                // outgoing slot coalesces samples while the writer is busy.
                if (latestNeedsSend)
                {
                    if(controlSequence>=uint.MaxValue-1) { failure="control_sequence_limit"; Dispose(); return; }
                    var direction=latestCommand.Direction;
                    bool native=latestCommand.HasNativeSteering;
                    if(!native&&direction.LengthSquared>1) direction=direction.Normalized;
                    if (ActionBirthsEnabled && latestCommand.Feed && !queuedFeedHeld)
                    {
                        if (feedStreamSequence >= uint.MaxValue-1) { failure="feed_stream_sequence_limit"; Dispose(); return; }
                        feedStreamSequence++;
                        feedStreamStartedControlSequence=controlSequence+1;
                    }
                    queuedFeedHeld=latestCommand.Feed;
                    latestControl=new ControlFrame { ControlSeq=++controlSequence,
                        Steering=native||direction.LengthSquared>.000001f?SteeringIntent.SetDirection:SteeringIntent.Stop,
                        NativeSteering=native?new NativeSteering {Way=(uint)latestCommand.NativeWay,Power=(uint)latestCommand.NativePower}:null,
                        DirectionX=native?0:(int)(direction.X*32767f),DirectionY=native?0:(int)(direction.Y*32767f),
                        FeedHeld=latestCommand.Feed,CenteredFeed=latestCommand.CenteredFeed,TargetRelativeFeed=latestCommand.TargetRelativeFeed,
                        FeedStreamSeq=ActionBirthsEnabled?feedStreamSequence:0,CameraView=CopyCameraView() };
                    var timing=new SentInput { Sequence=controlSequence,SentAt=Stopwatch.GetTimestamp() };
                    controlTimings.Add(controlSequence,timing); controlTimingOrder.Enqueue(controlSequence);
                    while(controlTimingOrder.Count>128) controlTimings.Remove(controlTimingOrder.Dequeue());
                    QueueControl(latestControl,timing); latestNeedsSend=false;
                    if (!backgroundPumping) ControlSubmitted?.Invoke(latestControl.Clone());
                }
                else if(latestControl!=null&&acknowledgedControlSequence<latestControl.ControlSeq&&
                    controlTimings.TryGetValue(latestControl.ControlSeq,out var retry)&&
                    Stopwatch.GetTimestamp()-retry.SentAt<Stopwatch.Frequency&&
                    Stopwatch.GetTimestamp()-lastControlQueuedAt>=Stopwatch.Frequency*.08)
                    QueueControl(latestControl,retry);
                while(inFlightInputs.Count<MaxInFlightInputs&&pendingSplits.Count!=0)
                { SendSplit(pendingSplits.Dequeue().Command); if(!IsConnected) return; }
                return;
            }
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
                DirectionX = (int)(direction.X * 32767f), DirectionY = (int)(direction.Y * 32767f),
                FeedHeld = command.Feed, CenteredFeed = command.CenteredFeed, TargetRelativeFeed = command.TargetRelativeFeed,
                SplitActionSeq = command.Split ? ++splitSequence : splitSequence };
            var timing = new SentInput { Sequence = inputSequence, SentAt = Stopwatch.GetTimestamp() };
            inFlightInputs.Enqueue(timing);
            QueueSend(Wrap(envelope => envelope.Input = input), timing);
            if (!backgroundPumping) InputSubmitted?.Invoke(input);
        }
        private void SendSplit(PlayerCommand command)
        {
            if(inputSequence>=uint.MaxValue-1) { failure="input_sequence_limit"; Dispose(); return; }
            var direction=command.FeedClick?command.FeedClickDirection:
                command.HasSplitDirection?command.SplitDirection:command.Direction;
            if(NativeSteeringEnabled)ValidateCapturedActionDirection(direction);
            if(!NativeSteeringEnabled&&direction.LengthSquared>1) direction=direction.Normalized;
            uint sequence=++inputSequence; splitSequence=sequence;
            var split=new SplitFrame { ActionSeq=sequence,DirectionX=NativeSteeringEnabled?0:(int)(direction.X*32767f),DirectionY=NativeSteeringEnabled?0:(int)(direction.Y*32767f),
                CapturedDirection=NativeSteeringEnabled?new CapturedDirection {X=direction.X,Y=direction.Y}:null,
                FeedClick=command.FeedClick,ClickMilliseconds=command.FeedClick?(ulong)command.FeedClickMilliseconds:0,CenteredFeed=command.FeedClick&&command.CenteredFeed,TargetRelativeFeed=command.FeedClick&&command.TargetRelativeFeed };
            var timing=new SentInput { Sequence=sequence,SentAt=Stopwatch.GetTimestamp() }; inFlightInputs.Enqueue(timing);
            QueueSend(Wrap(envelope=>envelope.Split=split),timing);
            if (!backgroundPumping&&!split.FeedClick) SplitSubmitted?.Invoke(split.Clone());
            // This diagnostic event represents the actual FIFO split event;
            // continuous controls have their own events and sequence space.
            if (!backgroundPumping) InputSubmitted?.Invoke(new InputFrame { InputSeq=sequence,SplitActionSeq=split.FeedClick?0:sequence,
                Steering=direction.LengthSquared>.000001f?SteeringIntent.SetDirection:SteeringIntent.Stop,
                DirectionX=(int)(direction.X*32767f),DirectionY=(int)(direction.Y*32767f) });
        }
        public void Watch(int slot, uint requestId)
        {
            lock (stateGate)
            {
                if (backgroundWorker != null || disposed != 0 || !Scene.Ready || Scene.ControlledSlot >= 0 ||
                    slot < 0 || slot >= Scene.Config.Players) return;
                QueueSend(Wrap(envelope => envelope.Watch = new WatchTarget { PlayerSlot = (uint)slot, RequestId = requestId }));
            }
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
            outgoing.Enqueue(new Outgoing { Bytes = payload, Timing = timing,
                OpensControls = message.PayloadCase == Envelope.PayloadOneofCase.Committed });
            try { outgoingSignal.Release(); }
            catch (ObjectDisposedException) { failure = "send_queue_closed"; Dispose(); }
        }

        private void QueueControl(ControlFrame frame,SentInput timing)
        {
            if(lifetime.IsCancellationRequested) return;
            var queued = frame.Clone();
            var bytes=Wrap(envelope=>envelope.Control=queued).ToByteArray();
            if(bytes.Length>512) { failure="control_payload_limit"; Dispose(); return; }
            bool wake;
            lock(controlSendGate)
            {
                wake=!outgoingControl.HasValue;
                outgoingControl=new Outgoing { Bytes=bytes,Timing=timing };
            }
            lastControlQueuedAt=Stopwatch.GetTimestamp();
            if(wake) try { outgoingSignal.Release(); }
                catch(ObjectDisposedException) { failure="send_queue_closed"; Dispose(); }
        }

        private bool TryTakeOutgoing(out Outgoing next,out bool control)
        {
            lock(controlSendGate)
            {
                if(outgoingControl.HasValue)
                { next=outgoingControl.Value; outgoingControl=null; control=true; return true; }
            }
            control=false; return outgoing.TryDequeue(out next);
        }

        private async Task SendQueuedControlAsync(Outgoing next)
        {
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                await sendLock.WaitAsync(timeout.Token).ConfigureAwait(false);
                try
                {
                    if (next.Timing != null) Interlocked.CompareExchange(ref next.Timing.SendStartedAt,Stopwatch.GetTimestamp(),0);
                    if(udpTransport)
                    {
                        byte[] packet;
                        lock(udpGate) packet=udpControlChannel.Send(next.Bytes);
                        await udpSocket.SendAsync(packet,packet.Length).ConfigureAwait(false);
                    }
                    else await socket.SendAsync(new ArraySegment<byte>(next.Bytes),WebSocketMessageType.Binary,true,timeout.Token).ConfigureAwait(false);
                    Interlocked.Add(ref sentBytes,next.Bytes.Length); Interlocked.Increment(ref sentEnvelopes);
                }
                finally { sendLock.Release(); }
            }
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
        // Unity suspends its managed ThreadPool when the Android player
        // pauses. ConfigureAwait(false) does not bypass that pool, including
        // socket completions and Task.Delay timers. Keep UDP's complete IO
        // pipeline synchronous on dedicated threads from the initial connect;
        // switching only at pause could strand an async writer holding sendLock.
        private Task StartDedicatedThread(string name, Action action, out Thread thread)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception)
                { if (!lifetime.IsCancellationRequested) failure = "transport_worker_failed"; }
                finally { completion.TrySetResult(true); }
            }) { IsBackground = true, Name = name };
            try { thread.Start(); }
            catch
            {
                failure = "transport_worker_unavailable";
                completion.TrySetResult(true);
                throw;
            }
            return completion.Task;
        }

        private void SendUdpLoop()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    outgoingSignal.Wait(lifetime.Token);
                    while (!lifetime.IsCancellationRequested && TryTakeOutgoing(out var next, out bool control))
                    {
                        if (!control)
                        {
                            Interlocked.Decrement(ref queuedOutgoingMessages);
                            Interlocked.Add(ref queuedOutgoingBytes, -next.Bytes.Length);
                        }
                        SendUdpQueued(next, control);
                        if (next.OpensControls) Volatile.Write(ref initialCommitSent, 1);
                    }
                }
            }
            catch (Exception error) when (error is OperationCanceledException || error is ObjectDisposedException ||
                error is SocketException || error is InvalidDataException)
            { if (!lifetime.IsCancellationRequested) failure = error.Message; }
        }

        private void SendUdpQueued(Outgoing next, bool control)
        {
            if (!sendLock.Wait(2000, lifetime.Token)) throw new InvalidDataException("send_lock_timeout");
            try
            {
                if (next.Timing != null) Interlocked.CompareExchange(ref next.Timing.SendStartedAt, Stopwatch.GetTimestamp(), 0);
                if (control)
                {
                    byte[] packet;
                    lock (udpGate) packet = udpControlChannel.Send(next.Bytes);
                    udpSocket.Send(packet, packet.Length);
                }
                else
                {
                    lock (udpGate) udpChannel.SendMessage(next.Bytes, UdpNowMillis(), udpSendPackets);
                    SignalUdpRetryWake();
                    foreach (var packet in udpSendPackets) udpSocket.Send(packet, packet.Length);
                }
                Interlocked.Add(ref sentBytes, next.Bytes.Length); Interlocked.Increment(ref sentEnvelopes);
            }
            finally { sendLock.Release(); }
        }

        private Task RetryUdpLoopAsync()
        { return StartDedicatedThread("Ball UDP ACK", RetryUdpLoop, out udpRetryThread); }

        private void RetryUdpLoop()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    int waitMillis;
                    lock (udpGate) waitMillis = udpAckPending ? 0 : udpChannel.GetRetryWaitMillis(UdpNowMillis());
                    if (waitMillis < 0)
                    { udpRetryWake.Wait(lifetime.Token); continue; }
                    if (waitMillis > 0 && udpRetryWake.Wait(waitMillis, lifetime.Token)) continue;
                    FlushUdpControl();
                }
            }
            catch (Exception error) when (error is OperationCanceledException || error is SocketException ||
                error is ObjectDisposedException || error is InvalidDataException)
            {
                if (!lifetime.IsCancellationRequested) { failure = error.Message; udpHandshake?.TrySetResult(false); }
            }
        }

        private void FlushUdpControl()
        {
            sendLock.Wait(lifetime.Token);
            try
            {
                byte[] ack = null;
                lock (udpGate)
                {
                    if (udpAckPending)
                    {
                        ack = udpChannel.Send(Array.Empty<byte>(), DatagramProtocol.FlagAckOnly, UdpNowMillis());
                        udpAckPending = false;
                    }
                    udpChannel.Retry(UdpNowMillis(), udpRetryPackets);
                }
                if (ack != null) udpSocket.Send(ack, ack.Length);
                foreach (var packet in udpRetryPackets) udpSocket.Send(packet, packet.Length);
            }
            finally { sendLock.Release(); }
        }

        private void SignalUdpRetryWake()
        {
            try { udpRetryWake.Release(); }
            catch (SemaphoreFullException) { }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            lock (stateGate)
            {
                if (Interlocked.Exchange(ref disposed, 1) != 0) return;
                backgroundMaintenance = false;
                backgroundCancellation?.Cancel();
                roundTripProbe = null; lastRoundTripReplyAt = 0; roundTripMillis = 0; RoundTripSampleCount = 0;
                lifetime.Cancel();
                lock(controlSendGate) outgoingControl=null;
                SignalUdpRetryWake();
                try { outgoingSignal.Release(); } catch (ObjectDisposedException) { }
                udpSocket?.Dispose(); socket.Abort(); socket.Dispose();
            }
            // IO workers use no stateGate and socket disposal wakes blocking
            // Receive immediately. Never join ourselves, or a scene owner while
            // an outer Pump call still holds its stateGate recursively.
            JoinStoppedThread(receiverThread);
            JoinStoppedThread(senderThread);
            JoinStoppedThread(udpRetryThread);
            if (!Monitor.IsEntered(stateGate)) JoinStoppedThread(backgroundThread);
            lock(stateGate) Voice.Reset();
        }

        private static void JoinStoppedThread(Thread thread)
        {
            if (thread == null || thread == Thread.CurrentThread || !thread.IsAlive) return;
            thread.Join(500);
        }
    }
}
