using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

if (args.Contains("--official-feel-checks"))
{
    var failures = new List<string>();
    async Task CheckAsync(string name, Func<Task> check)
    {
        try { await check(); }
        catch (Exception error)
        {
            failures.Add(name);
            Console.Error.WriteLine("OFFICIAL_FEEL_CHECK FAIL " + name + " " + error);
        }
    }
    Task CheckSync(string name, Action check) => CheckAsync(name, () => { check(); return Task.CompletedTask; });
    await CheckSync(nameof(MainProjectileOracleChecks), MainProjectileOracleChecks.Run);
    await CheckSync(nameof(MainIngestionOracleChecks), MainIngestionOracleChecks.Run);
    await CheckSync(nameof(MainSelfMergeOracleChecks), MainSelfMergeOracleChecks.Run);
    await CheckSync(nameof(MainInteractionChecks), MainInteractionChecks.Run);
    await CheckSync(nameof(MainWheelInteractionChecks), MainWheelInteractionChecks.Run);
    await CheckSync(nameof(VirusCapacityChecks), VirusCapacityChecks.Run);
    await CheckAsync(nameof(VirusCapacityNetworkChecks), VirusCapacityNetworkChecks.Run);
    await CheckSync(nameof(PhysicsPolicyChecks), PhysicsPolicyChecks.Run);
    await CheckSync(nameof(NativeSteeringChecks), NativeSteeringChecks.Run);
    await CheckAsync(nameof(NativeSteeringNetworkChecks), NativeSteeringNetworkChecks.Run);
    await CheckSync(nameof(NativeClockWireChecks), NativeClockWireChecks.Run);
    await CheckSync(nameof(NativeFeedPulseChecks), NativeFeedPulseChecks.Run);
    await CheckSync(nameof(SeparatedSplitDirectionChecks), SeparatedSplitDirectionChecks.Run);
    await CheckAsync(nameof(ActionOnlyClientChecks), ActionOnlyClientChecks.Run);
    await CheckAsync(nameof(SeparatedClientControlChecks), SeparatedClientControlChecks.Run);
    await CheckAsync(nameof(FeedClickChecks), FeedClickChecks.Run);
    await CheckAsync(nameof(HeldFeedCadenceChecks), HeldFeedCadenceChecks.Run);
    await CheckAsync(nameof(OwnedPredictionChecks), OwnedPredictionChecks.Run);
    await CheckSync(nameof(OwnedActionPredictionChecks), OwnedActionPredictionChecks.Run);
    await CheckAsync(nameof(OwnedActionRecoveryChecks), OwnedActionRecoveryChecks.Run);
    await CheckSync(nameof(OwnedPresentationBridgeChecks), OwnedPresentationBridgeChecks.Run);
    await CheckSync(nameof(OfficialLatestPresentationChecks), OfficialLatestPresentationChecks.Run);
    await CheckSync(nameof(PresentationJitterChecks), PresentationJitterChecks.Run);
    await CheckSync(nameof(ActionPresentationChecks), ActionPresentationChecks.Run);
    await CheckSync(nameof(FeedPresentationChecks), FeedPresentationChecks.Run);
    await CheckSync(nameof(CheckpointChecks), CheckpointChecks.Run);
    if (failures.Count != 0)
        throw new InvalidOperationException("Official feel checks failed: " + string.Join(", ", failures));
    Console.WriteLine("OFFICIAL_FEEL_DOMAIN_CHECKS PASS native_oracles input_actions prediction presentation legacy_checkpoint");
    return;
}

if (args.Contains("--social-compass-camera")) { await SocialCompassCameraChecks.Run(); return; }
if (args.Contains("--main-interactions")) { MainInteractionChecks.Run(); return; }
if (args.Contains("--main-wheel-interactions")) { MainWheelInteractionChecks.Run(); return; }
if (args.Contains("--physics-policies")) { PhysicsPolicyChecks.Run(); return; }
if (args.Contains("--native-steering")) { NativeSteeringChecks.Run(); return; }
if (args.Contains("--native-steering-network")) { await NativeSteeringNetworkChecks.Run(); return; }
if (args.Contains("--physics-policy-network")) { await OwnedPackingIntegrationChecks.RunPhysicsPolicies(); return; }
if (args.Contains("--training-camp")) { TrainingCampChecks.Run(); return; }
if (args.Contains("--view-coefficient")) { ViewCoefficientChecks.Run(args.ElementAtOrDefault(Array.IndexOf(args,"--view-coefficient")+1)??"work/official-camera-20261020"); return; }
if (args.Contains("--feed-camera-fixture")) { FeedCameraFixtureChecks.Run(args.ElementAtOrDefault(Array.IndexOf(args,"--feed-camera-fixture")+1)??"work/official-feed-camera-20261020"); return; }
if (args.Contains("--free-beginner-bots")) { FreeBeginnerBotChecks.Run(); return; }
if (args.Contains("--split-ball-order")) { SplitBallOrderChecks.Run(); return; }
if (args.Contains("--home-server-latency")) { await HomeServerLatencyChecks.Run(); return; }
if (args.Contains("--server-udp-probe")) {
    string endpoint=args.ElementAtOrDefault(Array.IndexOf(args,"--server-udp-probe")+1)??throw new ArgumentException("UDP endpoint required");
    for(int i=0;i<3;i++)Console.WriteLine($"SERVER_UDP_PROBE rtt_ms={await ServerLatencyProbe.MeasureAsync(endpoint,CancellationToken.None):F2}");
    return;
}
if (args.Contains("--held-feed-cadence")) { await HeldFeedCadenceChecks.Run(); return; }
if (args.Contains("--feed-click")) { await FeedClickChecks.Run(); return; }
if (args.Contains("--team-ai-difficulty")) { TeamAIDifficultyChecks.Run(); return; }
if (args.Contains("--team-ai-evaluate")) { TeamAIEvaluation.Run(args.ElementAtOrDefault(Array.IndexOf(args,"--team-ai-evaluate")+1)??"work/team-ai-evaluation.json"); return; }

if (args.Contains("--watch-chat")) { await MatchVoiceChecks.RunChat(); return; }
if (args.Contains("--match-voice")) { await MatchVoiceChecks.Run(); return; }
if (args.Contains("--udp-allocation")) { DatagramAllocationChecks.Run(); return; }
if (args.Contains("--room-final-leaderboard")) { await RoomFinalLeaderboardChecks.Run(); return; }
if (args.Contains("--latest-allocation")) { LatestAllocationChecks.Run(); return; }
if (args.Contains("--latest-state")) { LatestStateChecks.Run(); return; }
if (args.Contains("--input-resync")) { await InputResyncChecks.Run(); return; }
if (args.Contains("--input-control-backlog")) { await InputControlBacklogChecks.Run(); return; }
if (args.Contains("--separated-client-control")) { await SeparatedClientControlChecks.Run(); return; }
if (args.Contains("--action-only-client")) { await ActionOnlyClientChecks.Run(); return; }
if (args.Contains("--separated-split-direction")) { SeparatedSplitDirectionChecks.Run(); return; }
if (args.Contains("--separated-split-direction-repro")) { SeparatedSplitDirectionChecks.RunLegacyRepro(); return; }
if (args.Contains("--split-legacy-fingerprint")) { SeparatedSplitDirectionChecks.RunLegacyFingerprint(); return; }
if (args.Contains("--retry-pump")) { RetryPumpChecks.Run(); return; }
if (args.Contains("--replication-order")) { ReplicationOrderChecks.Run(); return; }
if (args.Contains("--gameplay-replication")) { GameplayReplicationChecks.Run(); return; }
if (args.Contains("--feed-boundary")) { FeedBoundaryChecks.Run(); return; }
if (args.Contains("--spore-producer")) { SporeProducerChecks.Run(); return; }
if (args.Contains("--scene-capture-allocation")) { SceneCaptureAllocationChecks.Run(); return; }
if (args.Contains("--scene-canonical-encoding")) { SpatialIndexQueryChecks.Run(); SceneCanonicalEncodingChecks.Run(); return; }
if (args.Contains("--client-fragment-send")) { await ClientFragmentSendChecks.Run(); return; }
if (args.Contains("--peer-send-scheduling")) { await PeerSendSchedulingChecks.Run(); return; }
if (args.Contains("--client-udp-control")) { await ClientUdpControlChecks.Run(); return; }
if (args.Contains("--udp-timing")) { UdpTimingChecks.Run(); return; }
if (args.Contains("--udp-gap-report")) { await UdpGapReportChecks.Run(); return; }
if (args.Contains("--input-timing")) { await InputSchedulingChecks.Run(); await InputTimingChecks.Run(); return; }
if (args.Contains("--checkpoint")) { CheckpointChecks.Run(); return; }
if (args.Contains("--food-grid-recovery")) { FoodGridRecoveryChecks.Run(); return; }
if (args.Contains("--main-ingestion")) { MainIngestionOracleChecks.Run(); return; }
if (args.Contains("--main-selfmerge")) { MainSelfMergeOracleChecks.Run(); return; }
if (args.Contains("--main-projectile")) { MainProjectileOracleChecks.Run(); return; }
if (args.Contains("--confirmed-frame-replay")) { ConfirmedFrameReplayChecks.Run(); return; }
if (args.Contains("--room-confirmed-replay")) { await RoomConfirmedReplayChecks.Run(); return; }
if (args.Contains("--native-clock-wire")) { NativeClockWireChecks.Run(); return; }
if (args.Contains("--owned-prediction")) { await OwnedPredictionChecks.Run(); return; }
if (args.Contains("--owned-decoder-allocation")) { OwnedDecoderAllocationChecks.Run(); return; }
if (args.Contains("--enemy-ingestion")) { await EnemyIngestionChecks.Run(); return; }
if (args.Contains("--match-feedback")) { await MatchFeedbackChecks.Run(); return; }
if (args.Contains("--human-teammate-support")) { HumanTeammateSupportChecks.Run(); return; }
if (args.Contains("--team-world-policy")) { TeamWorldPolicyChecks.Run(); return; }
if (args.Contains("--team-compass")) { TeamCompassChecks.Run(); return; }
if (args.Contains("--owned-state-wire")) { await OwnedStateWireChecks.Run(); return; }
if (args.Contains("--owned-physics-packing")) { OwnedPhysicsPackingChecks.Run(); return; }
if (args.Contains("--owned-packing-integration")) { await OwnedPackingIntegrationChecks.Run(); return; }
if (args.Contains("--scene-payload-metrics")) { await ScenePayloadMetricsChecks.Run(); return; }
if (args.Contains("--owned-topology")) { OwnedTopologyChecks.Run(); return; }
if (args.Contains("--owned-clock-recovery")) { OwnedClockRecoveryChecks.Run(); return; }
if (args.Contains("--owned-presentation-bridge")) { OwnedPresentationBridgeChecks.Run(); return; }
if (args.Contains("--owned-merge-prediction")) { OwnedMergePredictionChecks.Run(); return; }
if (args.Contains("--action-birth-wire")) { await ActionBirthWireChecks.Run(); return; }
if (args.Contains("--action-birth-client")) { await ActionBirthClientChecks.Run(); return; }
if (args.Contains("--dynamic-feed-capacity")) { DynamicFeedCapacityChecks.Run(); return; }
if (args.Contains("--prediction-birth-ledger")) { PredictionBirthLedgerChecks.Run(); return; }
if (args.Contains("--prediction-birth-ledger-reuse")) { PredictionBirthLedgerReuseChecks.Run(); return; }
if (args.Contains("--simulation-action-trace-copy")) { SimulationActionTraceCopyChecks.Run(); return; }
if (args.Contains("--native-feed-pulse")) { NativeFeedPulseChecks.Run(); return; }
if (args.Contains("--disabled-trace-allocation")) { DisabledTraceAllocationChecks.Run(); return; }
if (args.Contains("--server-endpoint-policy")) { ServerEndpointPolicyChecks.Run(); return; }
if (args.Contains("--owned-action-prediction")) { OwnedActionPredictionChecks.Run(); return; }
if (args.Contains("--confirmed-feed-owner-death")) { ConfirmedFeedOwnerDeathChecks.Run(); return; }
if (args.Contains("--owned-action-recovery")) { await OwnedActionRecoveryChecks.Run(); return; }
if (args.Contains("--owned-action-birth-clock")) { OwnedActionBirthClockChecks.Run(); return; }
if (args.Contains("--camera-view-client")) { await CameraViewClientChecks.Run(); return; }
if (args.Contains("--camera-view-aoi")) { await CameraViewAoiChecks.Run(); return; }
if (args.Contains("--checkpoint-scaling")) { CheckpointScalingProbe.Run(args.ElementAtOrDefault(Array.IndexOf(args, "--checkpoint-scaling") + 1) ?? "work/checkpoint-scaling.json"); return; }
if (args.Contains("--checkpoint-runtime-metrics")) { await CheckpointRuntimeMetricsChecks.Run(); return; }
if (args.Contains("--room-metrics-growth")) { await RoomRuntimeMetricsChecks.RunGrowth(); return; }
if (args.Contains("--room-runtime-metrics")) { await RoomRuntimeMetricsChecks.Run(); return; }
if (args.Contains("--rejoin-social")) { await RejoinSocialChecks.Run(); return; }
if (args.Contains("--late-participation")) { await LateParticipationChecks.Run(); return; }
if (args.Contains("--room-population-departure")) { await RoomPopulationDepartureChecks.Run(); return; }
if (args.Contains("--room-capacity")) { await RoomCapacityChecks.Run(); return; }
if (args.Contains("--room-checkpoint")) { await RoomCheckpointChecks.Run(); return; }
if (args.Contains("--room-admission")) { await RoomAdmissionChecks.Run(); return; }
if (args.Contains("--room-operation-fence")) { await RoomOperationFenceChecks.Run(); return; }
if (args.Contains("--room-admission-recovery")) { await RoomAdmissionRecoveryChecks.Run(); return; }
if (args.Contains("--room-long-resume")) { await RoomAdmissionRecoveryChecks.RunLongResume(); return; }
if (args.Contains("--background-maintenance")) { await BackgroundMaintenanceChecks.Run(); return; }
if (args.Contains("--client-recovery")) { await ClientRecoveryChecks.Run(); return; }
if (args.Contains("--prediction-continuity")) { PredictionContinuityChecks.Run(); return; }
if (args.Contains("--presentation-jitter")) { PresentationJitterChecks.Run(); return; }
if (args.Contains("--official-latest-presentation")) { OfficialLatestPresentationChecks.Run(); return; }
if (args.Contains("--virus-capacity")) { VirusCapacityChecks.Run(); return; }
if (args.Contains("--virus-capacity-network")) { await VirusCapacityNetworkChecks.Run(); return; }
if (args.Contains("--action-presentation")) { ActionPresentationChecks.Run(); return; }
if (args.Contains("--feed-presentation")) { FeedPresentationChecks.Run(); return; }
if (args.Contains("--split-presentation-repro")) { SplitPresentationReproChecks.Run(); return; }
if (args.Contains("--split-presentation")) { SplitPresentationChecks.Run(); return; }
if (args.Contains("--room-latency")) { await RoomLatencyChecks.Run(); return; }
if (args.Contains("--udp-handshake")) { await UdpHandshakeChecks.Run(); return; }
if (args.Contains("--udp-ipv6")) { await UdpIpv6Checks.Run(); return; }
if (args.Contains("--client-ipv6")) { await ClientIpv6Checks.Run(); return; }

static void Check(bool condition, string message)
{ if (!condition) throw new InvalidOperationException(message); }
HumanTeammateSupportChecks.Run();
TeamAIDifficultyChecks.Run();
TeamWorldPolicyChecks.Run();
TeamCompassChecks.Run();
await SocialCompassCameraChecks.Run();
var datagramPayload = new byte[] { 1, 2, 3, 5, 8, 13 };
var datagramBytes = DatagramProtocol.Encode(0x10203040, 3, 65535, 42, 0x80000001, datagramPayload);
Check(DatagramProtocol.TryDecode(datagramBytes, out var datagram) && datagram.ConnectionId == 0x10203040 &&
    datagram.Sequence == 65535 && datagram.Acknowledgement == 42 && datagram.AcknowledgementBits == 0x80000001 &&
    datagram.Payload.SequenceEqual(datagramPayload), "Datagram round trip failed");
datagramBytes[datagramBytes.Length - 2] ^= 0x40;
Check(!DatagramProtocol.TryDecode(datagramBytes, out _), "Datagram checksum corruption was accepted");
var receiveWindow = new DatagramAckWindow();
receiveWindow.Observe(65534); receiveWindow.Observe(65535); receiveWindow.Observe(0);
receiveWindow.Observe(65534); // Duplicate/late packets must not move the head.
Check(receiveWindow.Latest == 0 && DatagramAckWindow.IsAcknowledged(65535, receiveWindow.Latest, receiveWindow.Mask) &&
    DatagramAckWindow.IsAcknowledged(65534, receiveWindow.Latest, receiveWindow.Mask), "Datagram ACK wrap failed");
Console.WriteLine("DATAGRAM_PROTOCOL_CHECKS PASS round_trip checksum_wrap cumulative_ack");
DatagramReliabilityChecks.Run();
UdpTimingChecks.Run();
await UdpGapReportChecks.Run();
RetryPumpChecks.Run();
LatestStateChecks.Run();
CompactDeltaChecks.Run();
ReplicationOrderChecks.Run();
SceneCaptureAllocationChecks.Run();
SpatialIndexQueryChecks.Run();
SceneCanonicalEncodingChecks.Run();
await ClientFragmentSendChecks.Run();
await ClientUdpControlChecks.Run();
await PeerSendSchedulingChecks.Run();
await InputSchedulingChecks.Run();
await InputControlBacklogChecks.Run();
SeparatedSplitDirectionChecks.Run();
NativeSteeringChecks.Run();
await NativeSteeringNetworkChecks.Run();
await SeparatedClientControlChecks.Run();
await ActionOnlyClientChecks.Run();
await InputTimingChecks.Run();
await InputResyncChecks.Run();
await RoomAdmissionChecks.Run();
await RoomAdmissionRecoveryChecks.Run();
await RoomOperationFenceChecks.Run();
await ClientRecoveryChecks.Run();
await BackgroundMaintenanceChecks.Run();
PredictionContinuityChecks.Run();
await OwnedPredictionChecks.Run();
OwnedDecoderAllocationChecks.Run();
await OwnedStateWireChecks.Run();
OwnedPhysicsPackingChecks.Run();
await OwnedPackingIntegrationChecks.Run();
await ScenePayloadMetricsChecks.Run();
OwnedTopologyChecks.Run();
OwnedClockRecoveryChecks.Run();
OwnedPresentationBridgeChecks.Run();
OwnedMergePredictionChecks.Run();
await ActionBirthWireChecks.Run();
await ActionBirthClientChecks.Run();
DynamicFeedCapacityChecks.Run();
PredictionBirthLedgerChecks.Run();
PredictionBirthLedgerReuseChecks.Run();
SimulationActionTraceCopyChecks.Run();
NativeFeedPulseChecks.Run();
DisabledTraceAllocationChecks.Run();
ServerEndpointPolicyChecks.Run();
OwnedActionPredictionChecks.Run();
ConfirmedFeedOwnerDeathChecks.Run();
await OwnedActionRecoveryChecks.Run();
OwnedActionBirthClockChecks.Run();
await CameraViewClientChecks.Run();
await CameraViewAoiChecks.Run();
PresentationJitterChecks.Run();
OfficialLatestPresentationChecks.Run();
VirusCapacityChecks.Run();
await VirusCapacityNetworkChecks.Run();
ActionPresentationChecks.Run();
FeedPresentationChecks.Run();
SplitPresentationChecks.Run();
await RoomLatencyChecks.Run();
await UdpHandshakeChecks.Run();
await UdpIpv6Checks.Run();
await ClientIpv6Checks.Run();
await RoomCheckpointChecks.Run();
await CheckpointRuntimeMetricsChecks.Run();
await RoomRuntimeMetricsChecks.Run();
await RoomCapacityChecks.Run();
await LateParticipationChecks.Run();
await RejoinSocialChecks.Run();
await MatchVoiceChecks.Run();
await RoomPlayerHistoryChecks.Run();
await EnemyIngestionChecks.Run();
await MatchFeedbackChecks.Run();
await RoomFinalLeaderboardChecks.Run();
UdpTraceChecks.Run();

static string SignRoomTicket(string key, string roomId, uint generation, string accountId, int slot)
{
    var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
    {
        roomId, roomGeneration = generation, accountId, playerSlot = slot, role = "player",
        expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, ticketId = Guid.NewGuid().ToString("N")
    }))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    var signature = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(payload)))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    return payload + "." + signature;
}

var udpLogs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
var udpRegistry = new RoomRegistry(udpLogs);
var udpKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var udpRoom = udpRegistry.Provision(new RoomSpec("UDP-TEST", "UDP-TEST", 1, "free", 1, 0, 100,
    [new MemberSpec("udp-player", 0, "UDP玩家")]));
await using (var udpHost = new UdpRoomHost(0, udpRegistry, new Admission(udpKey), udpLogs.CreateLogger("udp-test")))
using (var udpClient = new UdpClient(AddressFamily.InterNetwork))
{
    udpClient.Client.ReceiveTimeout = 2000;
    uint connectionId = 0x13572468;
    var hello = new Envelope { ProtocolVersion = 1, RoomId = udpRoom.Spec.RoomId, RoomGeneration = udpRoom.Spec.RoomGeneration,
        Hello = new RoomHello { Ticket = SignRoomTicket(udpKey, udpRoom.Spec.RoomId, udpRoom.Spec.RoomGeneration, "udp-player", 0) } };
    var handshake = DatagramProtocol.Encode(connectionId, DatagramProtocol.FlagReliable | DatagramProtocol.FlagHandshake,
        0, 0, 0, hello.ToByteArray());
    await udpClient.SendAsync(handshake, handshake.Length, new IPEndPoint(IPAddress.Loopback, udpHost.Port));
    bool gotAck = false, gotBaseline = false;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    while (!timeout.IsCancellationRequested && (!gotAck || !gotBaseline))
    {
        UdpReceiveResult received;
        try { received = await udpClient.ReceiveAsync(timeout.Token); }
        catch (OperationCanceledException) { break; }
        if (!DatagramProtocol.TryDecode(received.Buffer, out var packet) || packet.ConnectionId != connectionId) continue;
        gotAck |= (packet.Flags & DatagramProtocol.FlagHandshakeAck) != 0;
        if (packet.Payload.Length != 0)
        {
            try
            {
                var message = Envelope.Parser.ParseFrom(packet.Payload);
                gotBaseline |= message.PayloadCase is Envelope.PayloadOneofCase.Baseline or Envelope.PayloadOneofCase.BaselineBegin;
            }
            catch (InvalidProtocolBufferException) { }
        }
    }
    Check(gotAck && gotBaseline, "UDP room handshake did not produce ack and baseline");

    using (var networkClient = new Ball.Network.RoomConnection())
    {
        string clientTicket = SignRoomTicket(udpKey, udpRoom.Spec.RoomId, udpRoom.Spec.RoomGeneration, "udp-player", 0);
        await networkClient.ConnectAsync($"udp://127.0.0.1:{udpHost.Port}", clientTicket, udpRoom.Spec.RoomId,
            udpRoom.Spec.RoomGeneration, CancellationToken.None);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (!networkClient.Scene.Ready && DateTime.UtcNow < deadline)
        { networkClient.Pump(); await Task.Delay(10); }
        Check(networkClient.Scene.Ready && networkClient.Scene.ControlledSlot == 0, "UDP client did not assemble baseline");
        Check(networkClient.IndependentControlsEnabled, "UDP client did not negotiate independent controls");
        var processedControls = new HashSet<uint>();
        uint movementControl = 0;
        networkClient.ControlSubmitted += control => { if (movementControl == 0 && control.Steering == SteeringIntent.SetDirection &&
            control.DirectionX == 32767 && control.DirectionY == 0 && !control.FeedHeld) movementControl = control.ControlSeq; };
        networkClient.ControlProcessed += result => { if (result.Result == "processed") processedControls.Add(result.ControlSeq); };
        networkClient.Submit(new PlayerCommand { Direction = new V2(1, 0) });
        for (int i = 0; i < 40; i++) { networkClient.Pump(); await Task.Delay(10); }
        Check(movementControl > 0 && processedControls.Contains(movementControl) &&
            networkClient.LastAcknowledgedControlSequence >= movementControl,
            "UDP client movement control was not processed");
        Check(networkClient.LastSubmittedInputSequence == 0 && networkClient.LastAcknowledgedInputSequence == 0,
            "UDP movement control entered the reliable split sequence");
        networkClient.Dispose();
    }
}
await udpRegistry.DisposeAsync();
udpLogs.Dispose();
Console.WriteLine("UDP_ROOM_TRANSPORT_CHECKS PASS ticket_binding handshake_ack baseline client_baseline input");
await DatagramReliabilityChecks.RunSocketAsync();
static MatchSimulation Isolated()
{
    var sim = new MatchSimulation(new MatchConfig(GameMode.Free, players: 3, foodCount: 0, playerStartMass: 400, uniformStartMass: true));
    Array.Clear(sim.VirusActive);
    for (int owner = 0; owner < 3; owner++)
    {
        sim.SetHumanControlled(owner, true);
        var p = new V2(40 + owner * 70, 100);
        sim.Bodies[owner * 16].Position = sim.Bodies[owner * 16].Previous = p;
    }
    return sim;
}
var sim = Isolated();
Check(sim.PlayerMass.All(mass => Math.Abs(mass - 400) < .001f), "Room start mass was applied only to owner 0");
var localDebug = new MatchSimulation(new MatchConfig(GameMode.Free, players: 3, foodCount: 0, playerStartMass: 400));
Check(localDebug.PlayerMass[0] == 400 && localDebug.PlayerMass[1] == 100 && localDebug.PlayerMass[2] == 100,
    "Uniform room mass leaked into offline debug spawning");
var inputs = new PlayerCommand[3];
inputs[0].Direction = new V2(1, 0); inputs[1].Direction = new V2(0, 1);
for (int i = 0; i < 25; i++) sim.Step(inputs);
Check(sim.Bodies[0].Position.X > 40, "Player0 did not move right");
Check(sim.Bodies[16].Position.Y > 100 && sim.Bodies[16].Position.X == 110, "Player1 command was overwritten by AI or Player0");
Check(sim.Bodies[32].Position.X == 180 && sim.Bodies[32].Position.Y == 100, "Idle human was moved by AI");
var y = sim.Bodies[16].Position.Y;
inputs[1] = new PlayerCommand { KeepLastDirection = true }; sim.Step(inputs);
Check(sim.Bodies[16].Position.Y > y, "Keep direction did not preserve movement");
inputs[1] = new PlayerCommand { Split = true, Feed = true, KeepLastDirection = true, SplitRatio = .5f };
sim.Step(inputs);
Check(sim.Bodies[17].Active && !sim.Bodies[1].Active && !sim.Bodies[33].Active, "Split affected wrong player");
// Both fragments must emit. Main collision traversal may consume one of
// those feeds again in this very tick; an active-only count tests immunity
// that the original instructions do not provide.
Check(sim.Pellets.Count(p => p.SpawnTick == sim.Tick && p.LifeGeneration > 0 && p.Color == 1) == 2,
    "Same-tick split/feed did not emit from both new fragments");
int before = sim.Tick; inputs[2].Direction = new V2(float.NaN, 0);
try { sim.Step(inputs); throw new InvalidOperationException("Invalid batch accepted"); }
catch (ArgumentOutOfRangeException) { }
Check(sim.Tick == before, "Invalid batch partly advanced simulation");
var legacy = new MatchSimulation(new MatchConfig(GameMode.Free, players: 50));
var batch = new MatchSimulation(new MatchConfig(GameMode.Free, players: 50));
var commands = new PlayerCommand[50];
for (int i = 0; i < 2000; i++)
{
    var command = new PlayerCommand { Direction = new V2((float)Math.Cos(i * .007), (float)Math.Sin(i * .007)),
        Split = i % 100 == 0, Feed = i % 4 == 0, TargetRelativeFeed = true };
    legacy.Step(command); commands[0] = command; batch.Step(commands);
    for (int id = 0; id < legacy.Bodies.Length; id++)
        Check(legacy.Bodies[id].Equals(batch.Bodies[id]), "Legacy/batch body divergence at tick " + i);
    for (int id = 0; id < legacy.Pellets.Length; id++)
        Check(legacy.Pellets[id].Equals(batch.Pellets[id]), "Legacy/batch pellet divergence at tick " + i);
}
Console.WriteLine("DOMAIN_CHECKS PASS independent_players keep_direction split_feed invalid_batch legacy_equivalence_ticks=2000");

static ByteString StateHash(uint tick, Entity[] entities, PlayerView[] players, ViewRect view)
{
    var canonical = new CanonicalState { ServerTick = tick, ObservedSlot = 0, View = view };
    canonical.Entities.Add(entities.OrderBy(entity => entity.EntityId)); canonical.Players.Add(players.OrderBy(player => player.Slot));
    return ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray()));
}
var bodyRecord = new Entity { EntityId = (1ul << 32) | 1, LifeGeneration = 1, X = 100 * 1024, Y = 100 * 1024, Mass = 100 * 1024 };
var playerRecord = new PlayerView { Nickname = "指南针", Mass = 100 * 1024, SpawnVersion = 1 };
var rect = new ViewRect { MaxX = 250 * 1024, MaxY = 250 * 1024 };
var baseline = new Envelope { ProtocolVersion = 1, RoomId = "TEST", RoomGeneration = 1, SessionGeneration = 1,
    SubscriptionGeneration = 1, BaselineId = 1, ServerTick = 10,
    Baseline = new SceneBaseline { StateId = 1, PlayersCount = 1, Mode = "free", DurationTicks = 22500,
        WorldSize = 250 * 1024, StepMillis = 40, CoordinateScale = 1024, MassScale = 1024,
        SimulationVersion = MatchSimulation.SimulationVersion, View = rect, StateSha256 = StateHash(10, [bodyRecord], [playerRecord], rect) } };
baseline.Baseline.Entities.Add(bodyRecord); baseline.Baseline.Players.Add(playerRecord);
var scene = new ReplicatedScene();
var oldPhysicsBaseline = baseline.Clone(); oldPhysicsBaseline.Baseline.SimulationVersion = "ball-domain-network-1";
try { scene.Apply(oldPhysicsBaseline); throw new InvalidOperationException("Old physics baseline accepted"); }
catch (InvalidOperationException error) when (error.Message == "Unsupported baseline configuration") { }
Check(!scene.Ready, "An incompatible simulation version partially initialized the scene");
Check(scene.Apply(baseline).Committed.StateId == 1 && scene.Bodies[0].Position.X == 100 && scene.Names[0] == "指南针", "Baseline projection failed");
var invalid = new Envelope { ProtocolVersion = 1, RoomId = "TEST", RoomGeneration = 1, SessionGeneration = 1,
    SubscriptionGeneration = 1, BaselineId = 1, ServerTick = 11,
    Delta = new Ball.Network.V1.SceneDelta { BaseStateId = 1, StateId = 2, View = rect, StateSha256 = ByteString.CopyFrom(new byte[32]) } };
var moved = bodyRecord.Clone(); moved.X += 1024; invalid.Delta.Upserts.Add(moved);
try { scene.Apply(invalid); throw new InvalidOperationException("Bad hash accepted"); }
catch (InvalidOperationException error) when (error.Message == "Scene hash mismatch") { }
Check(scene.StateId == 1 && scene.Bodies[0].Position.X == 100, "Bad delta partially committed");
invalid.Delta.StateSha256 = StateHash(11, [moved], [playerRecord], rect);
scene.Apply(invalid);
Check(scene.StateId == 2 && scene.Bodies[0].Position.X == 101 && scene.Bodies[0].Previous.X == 100, "Delta interpolation state failed");
try { scene.Apply(baseline.Clone()); throw new InvalidOperationException("Old baseline accepted"); }
catch (InvalidOperationException error) when (error.Message == "Stale baseline state") { }
Check(scene.StateId == 2, "Old baseline changed state");
Console.WriteLine("CLIENT_SCENE_CHECKS PASS baseline delta canonical_hash atomic_bad_hash interpolation");
SceneLoadChecks.Run();
GameplayReplicationChecks.Run();
FeedBoundaryChecks.Run();
SporeProducerChecks.Run();
MainIngestionOracleChecks.Run();
MainSelfMergeOracleChecks.Run();
MainProjectileOracleChecks.Run();
FoodGridRecoveryChecks.Run();
ConfirmedFrameReplayChecks.Run();
await RoomConfirmedReplayChecks.Run();
NativeClockWireChecks.Run();

var largeBaseline = new SceneBaseline { StateId = 7, PlayersCount = 1, Mode = "free", DurationTicks = 22500,
    WorldSize = 250 * 1024, StepMillis = 40, CoordinateScale = 1024, MassScale = 1024,
    SimulationVersion = MatchSimulation.SimulationVersion, View = rect };
largeBaseline.Players.Add(playerRecord);
for (uint slot = 1; slot <= 9000; slot++) largeBaseline.Entities.Add(new Entity {
    EntityId = (1ul << 32) | slot, LifeGeneration = 1, Kind = EntityKind.Body, OwnerSlot = 0,
    X = (int)(slot % 250) * 1024, Y = (int)(slot / 250) * 1024, Mass = 100 * 1024,
    VelocityX = (int)slot, VelocityY = -(int)slot, MergeTick = slot });
var largePayload = largeBaseline.ToByteArray();
Check(largePayload.Length > 256 * 1024 && largePayload.Length <= 2 * 1024 * 1024, "Chunk fixture is outside target size");
using (var chunkConnection = new RoomConnection())
{
    var accept = typeof(RoomConnection).GetMethod("AcceptBaselineChunk", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Baseline chunk assembler missing");
    int chunkSize = 64 * 1024, chunks = (largePayload.Length + chunkSize - 1) / chunkSize;
    var digest = SHA256.HashData(largePayload);
    var begin = new Envelope { ProtocolVersion = 1, RoomId = "CHUNK", RoomGeneration = 1,
        SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 7,
        ServerTick = 10, BaselineBegin = new BaselineBegin { StateId = 7, ChunkCount = (uint)chunks,
            TotalBytes = (uint)largePayload.Length, PayloadSha256 = ByteString.CopyFrom(digest) } };
    Check(accept.Invoke(chunkConnection, new object[] { begin }) == null, "Chunk begin completed early");
    Envelope? rebuilt = null;
    for (int index = 0; index < chunks; index++)
    {
        int offset = index * chunkSize, count = Math.Min(chunkSize, largePayload.Length - offset);
        var chunk = new Envelope { ProtocolVersion = 1, RoomId = "CHUNK", RoomGeneration = 1,
            SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 7, ServerTick = 10,
            BaselineChunk = new BaselineChunk { StateId = 7, Index = (uint)index,
                Payload = ByteString.CopyFrom(largePayload, offset, count) } };
        rebuilt = accept.Invoke(chunkConnection, new object[] { chunk }) as Envelope;
        if (index + 1 < chunks) Check(rebuilt == null, "Chunk assembler completed before final chunk");
    }
    Check(rebuilt != null && rebuilt.PayloadCase == Envelope.PayloadOneofCase.Baseline &&
        rebuilt.Baseline.StateId == largeBaseline.StateId && rebuilt.Baseline.Entities.Count == largeBaseline.Entities.Count,
        "Chunk assembler did not rebuild the complete baseline");
}
using (var mismatchConnection = new RoomConnection())
{
    var accept = typeof(RoomConnection).GetMethod("AcceptBaselineChunk", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Baseline chunk assembler missing");
    int chunkSize = 64 * 1024, chunks = (largePayload.Length + chunkSize - 1) / chunkSize;
    var digest = SHA256.HashData(largePayload);
    var begin = new Envelope { ProtocolVersion = 1, RoomId = "CHUNK", RoomGeneration = 1,
        SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 7,
        ServerTick = 10, BaselineBegin = new BaselineBegin { StateId = 7, ChunkCount = (uint)chunks,
            TotalBytes = (uint)(largePayload.Length - 1), PayloadSha256 = ByteString.CopyFrom(digest) } };
    Check(accept.Invoke(mismatchConnection, new object[] { begin }) == null, "Mismatched chunk header completed early");
    bool rejected = false;
    try
    {
        for (int index = 0; index < chunks; index++)
        {
            int offset = index * chunkSize, count = Math.Min(chunkSize, largePayload.Length - offset);
            var chunk = new Envelope { ProtocolVersion = 1, RoomId = "CHUNK", RoomGeneration = 1,
                SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 7, ServerTick = 10,
                BaselineChunk = new BaselineChunk { StateId = 7, Index = (uint)index,
                    Payload = ByteString.CopyFrom(largePayload, offset, count) } };
            accept.Invoke(mismatchConnection, new object[] { chunk });
        }
    }
    catch (TargetInvocationException error) when (error.InnerException is InvalidDataException)
    { rejected = true; }
    Check(rejected, "Chunk assembler accepted a byte-count mismatch");
}
Console.WriteLine("BASELINE_CHUNK_CHECKS PASS bytes=" + largePayload.Length + " chunks=" +
    ((largePayload.Length + 64 * 1024 - 1) / (64 * 1024)));

var smallDeltaEnvelope = new Envelope { ProtocolVersion = 1, RoomId = "BUDGET", RoomGeneration = 1,
    SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1,
    Delta = new Ball.Network.V1.SceneDelta { BaseStateId = 1, StateId = 2 } };
var oversizedDeltaEnvelope = smallDeltaEnvelope.Clone();
for (uint slot = 1; slot <= 9000; slot++) oversizedDeltaEnvelope.Delta.Upserts.Add(new Entity {
    EntityId = (1ul << 32) | slot, LifeGeneration = 1, Kind = EntityKind.Body, OwnerSlot = 0,
    X = (int)(slot % 250) * 1024, Y = (int)(slot / 250) * 1024, Mass = 100 * 1024,
    VelocityX = (int)slot, VelocityY = -(int)slot, MergeTick = slot });
Check(!RoomActor.DeltaRequiresBaseline(smallDeltaEnvelope), "Small delta incorrectly exceeded envelope budget");
Check(RoomActor.DeltaRequiresBaseline(oversizedDeltaEnvelope), "Oversized delta was not routed to baseline fallback");
Console.WriteLine("DELTA_BUDGET_CHECKS PASS small_bytes=" + smallDeltaEnvelope.CalculateSize() +
    " oversized_bytes=" + oversizedDeltaEnvelope.CalculateSize());

var replicationSim = new MatchSimulation(new MatchConfig(GameMode.Free, players: 2, foodCount: 30, playerStartMass: 400));
var replicationSpec = new RoomSpec("CACHE", "CACHE", 1, "free", 2, 30, 400,
    [new MemberSpec("cache-a", 0, "指南针"), new MemberSpec("cache-b", 1, "西红柿")]);
var cachedWorld = SceneReplication.CaptureWorld(replicationSim, replicationSpec);
var cachedViewA = SceneReplication.Capture(cachedWorld, 0, null);
var cachedViewB = SceneReplication.Capture(cachedWorld, 1, null);
var freshViewA = SceneReplication.Capture(replicationSim, replicationSpec, 0, null);
var freshViewB = SceneReplication.Capture(replicationSim, replicationSpec, 1, null);
Check(cachedViewA.Hash.Equals(freshViewA.Hash) && cachedViewA.Entities.Count == freshViewA.Entities.Count,
    "Cached world snapshot changed observed slot 0 projection");
Check(cachedViewB.Hash.Equals(freshViewB.Hash) && cachedViewB.Entities.Count == freshViewB.Entities.Count,
    "Cached world snapshot changed observed slot 1 projection");
static HashSet<ulong> LinearVisible(WorldSnapshot world, int observed, ViewRect view)
{
    var ids = new HashSet<ulong>();
    foreach (var item in world.Entities)
        if ((item.Record.Kind == EntityKind.Body && item.Record.OwnerSlot == observed) ||
            (item.MaxX >= view.MinX && item.MaxY >= view.MinY && item.MinX <= view.MaxX && item.MinY <= view.MaxY))
            ids.Add(item.Record.EntityId);
    return ids;
}
Check(LinearVisible(cachedWorld, 0, cachedViewA.View).SetEquals(cachedViewA.Entities.Keys),
    "Spatial index changed observed slot 0 AOI");
Check(LinearVisible(cachedWorld, 1, cachedViewB.View).SetEquals(cachedViewB.Entities.Keys),
    "Spatial index changed observed slot 1 AOI");
Console.WriteLine("WORLD_SNAPSHOT_CHECKS PASS tick=" + cachedWorld.Tick + " entities=" + cachedWorld.Entities.Length + " players=" + cachedWorld.Players.Length);
Console.WriteLine("WORLD_AOI_GRID_CHECKS PASS slots=2 exact_entity_sets=true");

var benchmarkSim = new MatchSimulation(new MatchConfig(GameMode.Free, players: 50, foodCount: 2850, playerStartMass: 400));
var benchmarkMembers = Enumerable.Range(0, 50).Select(slot => new MemberSpec("bench-" + slot, slot, "玩家" + slot)).ToArray();
var benchmarkSpec = new RoomSpec("BENCH", "BENCH", 1, "free", 50, 2850, 400, benchmarkMembers);
var freshTimer = Stopwatch.StartNew();
for (int pass = 0; pass < 8; pass++) for (int slot = 0; slot < 50; slot++) _ = SceneReplication.Capture(benchmarkSim, benchmarkSpec, slot, null);
freshTimer.Stop();
var sharedWorld = SceneReplication.CaptureWorld(benchmarkSim, benchmarkSpec);
var sharedTimer = Stopwatch.StartNew();
for (int pass = 0; pass < 8; pass++) for (int slot = 0; slot < 50; slot++) _ = SceneReplication.Capture(sharedWorld, slot, null);
sharedTimer.Stop();
Console.WriteLine("WORLD_SNAPSHOT_BENCH PASS fresh_ms=" + freshTimer.Elapsed.TotalMilliseconds.ToString("F2") +
    " shared_ms=" + sharedTimer.Elapsed.TotalMilliseconds.ToString("F2") + " entities=" + sharedWorld.Entities.Length);
