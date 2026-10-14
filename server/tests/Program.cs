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

if (args.Contains("--udp-allocation")) { DatagramAllocationChecks.Run(); return; }
if (args.Contains("--latest-allocation")) { LatestAllocationChecks.Run(); return; }
if (args.Contains("--input-resync")) { await InputResyncChecks.Run(); return; }
if (args.Contains("--retry-pump")) { RetryPumpChecks.Run(); return; }
if (args.Contains("--replication-order")) { ReplicationOrderChecks.Run(); return; }
if (args.Contains("--client-fragment-send")) { await ClientFragmentSendChecks.Run(); return; }
if (args.Contains("--peer-send-scheduling")) { await PeerSendSchedulingChecks.Run(); return; }
if (args.Contains("--client-udp-control")) { await ClientUdpControlChecks.Run(); return; }
if (args.Contains("--udp-timing")) { UdpTimingChecks.Run(); return; }
if (args.Contains("--udp-gap-report")) { await UdpGapReportChecks.Run(); return; }
if (args.Contains("--input-timing")) { await InputSchedulingChecks.Run(); await InputTimingChecks.Run(); return; }
if (args.Contains("--checkpoint")) { CheckpointChecks.Run(); return; }
if (args.Contains("--room-checkpoint")) { await RoomCheckpointChecks.Run(); return; }

static void Check(bool condition, string message)
{ if (!condition) throw new InvalidOperationException(message); }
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
await ClientFragmentSendChecks.Run();
await ClientUdpControlChecks.Run();
await PeerSendSchedulingChecks.Run();
await InputSchedulingChecks.Run();
await InputTimingChecks.Run();
await InputResyncChecks.Run();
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
        networkClient.Submit(new PlayerCommand { Direction = new V2(1, 0) });
        for (int i = 0; i < 40; i++) { networkClient.Pump(); await Task.Delay(10); }
        Check(networkClient.LastSubmittedInputSequence == 1, "UDP client input was not submitted");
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
Check(sim.Pellets.Count(p => p.Active) == 2, "Same-tick split/feed did not feed both new fragments");
int before = sim.Tick; inputs[2].Direction = new V2(float.NaN, 0);
try { sim.Step(inputs); throw new InvalidOperationException("Invalid batch accepted"); }
catch (ArgumentOutOfRangeException) { }
Check(sim.Tick == before, "Invalid batch partly advanced simulation");
var legacy = new MatchSimulation(new MatchConfig(GameMode.Teams, players: 50));
var batch = new MatchSimulation(new MatchConfig(GameMode.Teams, players: 50));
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
        SimulationVersion = "ball-domain-network-1", View = rect, StateSha256 = StateHash(10, [bodyRecord], [playerRecord], rect) } };
baseline.Baseline.Entities.Add(bodyRecord); baseline.Baseline.Players.Add(playerRecord);
var scene = new ReplicatedScene();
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

var largeBaseline = new SceneBaseline { StateId = 7, PlayersCount = 1, Mode = "free", DurationTicks = 22500,
    WorldSize = 250 * 1024, StepMillis = 40, CoordinateScale = 1024, MassScale = 1024,
    SimulationVersion = "ball-domain-network-1", View = rect };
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

var benchmarkSim = new MatchSimulation(new MatchConfig(GameMode.Teams, players: 50, foodCount: 2850, playerStartMass: 400));
var benchmarkMembers = Enumerable.Range(0, 50).Select(slot => new MemberSpec("bench-" + slot, slot, "玩家" + slot)).ToArray();
var benchmarkSpec = new RoomSpec("BENCH", "BENCH", 1, "teams", 50, 2850, 400, benchmarkMembers);
var freshTimer = Stopwatch.StartNew();
for (int pass = 0; pass < 8; pass++) for (int slot = 0; slot < 50; slot++) _ = SceneReplication.Capture(benchmarkSim, benchmarkSpec, slot, null);
freshTimer.Stop();
var sharedWorld = SceneReplication.CaptureWorld(benchmarkSim, benchmarkSpec);
var sharedTimer = Stopwatch.StartNew();
for (int pass = 0; pass < 8; pass++) for (int slot = 0; slot < 50; slot++) _ = SceneReplication.Capture(sharedWorld, slot, null);
sharedTimer.Stop();
Console.WriteLine("WORLD_SNAPSHOT_BENCH PASS fresh_ms=" + freshTimer.Elapsed.TotalMilliseconds.ToString("F2") +
    " shared_ms=" + sharedTimer.Elapsed.TotalMilliseconds.ToString("F2") + " entities=" + sharedWorld.Entities.Length);
