using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

// Transport packing must not create a second physics/canonical representation.
// The deterministic part uses real Domain snapshots, not a codec model. The
// live part connects the actual client to actual actors over loopback UDP/WS.
public static class OwnedPackingIntegrationChecks
{
    public static async Task RunPhysicsPolicies()
    {
        await CheckRoomPolicyPersistence();
        foreach (var interactions in new[] { InteractionSchedule.LegacyGlobal, InteractionSchedule.MainPerBallV1 })
        foreach (var decay in new[] { DecayPolicy.Legacy, DecayPolicy.SporeFloor30 })
        {
            var model = new Model(interactions, decay);
            var message = model.Baseline(model.Capture());
            var valid = new ReplicatedScene { AllowPhysicsPolicies = true };
            valid.Apply(message);
            Check(valid.Config.Interactions == interactions && valid.Config.Decay == decay,
                "Actual baseline lost independent physics policies");
            foreach (var mutate in new Action<Envelope>[] {
                e => e.Baseline.InteractionSchedule = 2,
                e => e.Baseline.DecayPolicy = 2,
                e => e.Baseline.InteractionSchedule ^= 1,
                e => e.Baseline.DecayPolicy ^= 1 })
            {
                var candidate = message.Clone(); mutate(candidate);
                Reject(valid, message, candidate, "duplicate baseline policy mutation");
                Reject(new ReplicatedScene { AllowPhysicsPolicies = true }, message, candidate,
                    "initial baseline policy/owned mismatch");
            }
            bool legacy = interactions == InteractionSchedule.LegacyGlobal && decay == DecayPolicy.Legacy;
            if (!legacy) Reject(new ReplicatedScene(), message, message, "unnegotiated codec3");
            foreach (bool udp in new[] { false, true })
            {
                await using var fixture = await ConnectionFixture.Create(udp, true, interactions, decay);
                foreach (bool capable in new[] { false, true })
                {
                    using var client = await fixture.Connect(true, capable);
                    bool owned = legacy || capable;
                    Check(client.OwnedPredictionEnabled == owned && client.ActionBirthsEnabled == owned &&
                        client.PackedOwnedPhysicsEnabled == owned && client.EnemyBodyIngestionsEnabled == owned,
                        "Policy gate failed to disable every owned extension");
                    Check(client.Scene.Config.Interactions == interactions && client.Scene.Config.Decay == decay,
                        "Transport baseline lost room physics policies");
                    if (owned)
                    {
                        Check(client.Scene.OwnedState.Interactions == interactions && client.Scene.OwnedState.Decay == decay,
                            "Owned codec disagrees with room policies");
                        await fixture.Exercise(client, true);
                    }
                    else
                    {
                        uint tick = client.Scene.ServerTick;
                        client.Submit(new PlayerCommand { Direction = new V2(1, 0) });
                        await fixture.Until(client, () => client.Scene.ServerTick > tick &&
                            client.Scene.Bodies.Any(b => b.Active && b.Owner == 0 && b.Velocity.LengthSquared >= 1),
                            "legacy peer authority fallback movement");
                    }
                }
            }
        }
        Console.WriteLine("PHYSICS_POLICY_NETWORK_CHECKS PASS policy_matrix=4 real_udp_ws old_new_peers owned_births_packing_enemy_gate malformed_atomic");
    }

    private static async Task CheckRoomPolicyPersistence()
    {
        var legacy = new RoomSpec("legacy-policies", "legacy-policies", 1, "free", 1, 0, 1000, []);
        string json = JsonSerializer.Serialize(legacy);
        Check(!json.Contains("InteractionSchedule") && !json.Contains("DecayPolicy"), "Default policies changed legacy specification identity");
        using var logs = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Error));
        foreach (int interactions in new[] { 0, 1 }) foreach (int decay in new[] { 0, 1 })
        {
            string directory = Path.Combine(Path.GetTempPath(), "ball-policy-restore-" + Guid.NewGuid().ToString("N"));
            try
            {
                var spec = legacy with { RoomId = Guid.NewGuid().ToString("N"), InteractionSchedule = interactions, DecayPolicy = decay };
                await using (var store = new RoomCheckpointStore(directory))
                {
                    await using (var registry = new RoomRegistry(logs, store))
                    {
                        registry.Provision(spec);
                        foreach (var conflict in new[] { spec with { InteractionSchedule = 1 - interactions }, spec with { DecayPolicy = 1 - decay } })
                        {
                            bool rejected = false;
                            try { registry.Prepare(conflict); } catch (InvalidOperationException) { rejected = true; }
                            Check(rejected, "Provisioned room accepted a policy change under the same identity");
                        }
                    }
                    var saved = store.LoadAll().Single();
                    Check(JsonSerializer.Serialize(saved.Spec) == JsonSerializer.Serialize(spec) && (saved.Checkpoint.InteractionSchedule ?? 0) == interactions &&
                        (saved.Checkpoint.DecayPolicy ?? 0) == decay, "Room checkpoint lost its frozen policies");
                    bool mismatchRejected = false;
                    try { await using var invalid = new RoomActor(spec with { DecayPolicy = 1 - decay },
                        logs.CreateLogger("policy-mismatch"), checkpoint: saved.Checkpoint); }
                    catch (ArgumentException) { mismatchRejected = true; }
                    Check(mismatchRejected, "Room accepted checkpoint policies different from its specification");
                }
                await using var restoredStore = new RoomCheckpointStore(directory);
                await using var restored = new RoomRegistry(logs, restoredStore);
                Check(restored.Find(spec.RoomId)?.Spec.InteractionSchedule == interactions &&
                    restored.Find(spec.RoomId)?.Spec.DecayPolicy == decay, "Restart did not restore the frozen room policies");
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }
    }

    public static async Task Run()
    {
        CheckSceneEquivalenceAndAtomicRejection();
        await CheckConnection(udp: true, requestPacking: true);
        await CheckConnection(udp: true, requestPacking: false);
        await CheckConnection(udp: false, requestPacking: true);
        await CheckConnection(udp: false, requestPacking: false);
        await CheckConnection(udp: false, requestPacking: true, serverPacking: false);
        Console.WriteLine("OWNED_PACKING_INTEGRATION_CHECKS PASS real_domain_baseline_compact_delta exact_all_physics_bytes " +
            "same_canonical_hash malformed_unknown_unnegotiated_both_fields_hash_flag_atomic real_udp_ws " +
            "packing_on_off_server_fallback real_split_feed chunked_baseline reconnect_new_session");
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException("Owned packing integration: " + message); }

    private sealed class Model
    {
        public readonly MatchSimulation Simulation;
        public readonly RoomSpec Spec;
        public Model(InteractionSchedule interactions = InteractionSchedule.LegacyGlobal, DecayPolicy decay = DecayPolicy.Legacy)
        {
            const int seed = 4477;
            Simulation = new MatchSimulation(new MatchConfig(GameMode.Free, seed: seed, duration: 120,
                players: 1, foodCount: 0, playerStartMass: 1000, uniformStartMass: true, interactions: interactions, decay: decay));
            Simulation.SetHumanControlled(0, true);
            var cp = Simulation.CaptureCheckpoint(); cp.Tick = 100; Array.Clear(cp.VirusActive);
            cp.Bodies[0].Position = cp.Bodies[0].Previous = new V2(125, 125);
            cp.Bodies[0].Velocity = cp.Bodies[0].LastVelocity = new V2(7, 0);
            Simulation.RestoreCheckpoint(cp);
            Spec = new RoomSpec("PACKING-SCENE", "PACKING-SCENE", 1, "free", 1, 0, 1000,
                [new MemberSpec("packing-owner", 0, "Owner")], false, seed);
        }
        public ViewSnapshot Capture(uint control = 0, uint split = 0) => SceneReplication.Capture(Simulation, Spec, 0, null,
            new OwnedPredictionState { Physics = ByteString.CopyFrom(Simulation.CaptureOwnedState(0).Encode()),
                ProcessedControlSeq = control, ProcessedSplitSeq = split });
        public Envelope Baseline(ViewSnapshot view, uint state = 1, uint baseline = 1)
        {
            var e = Wrap(view.Tick, baseline); e.Baseline = SceneReplication.Baseline(view, Simulation, 0, state);
            e.Baseline.IndependentControls = true; return e;
        }
        public Envelope Delta(ViewSnapshot before, ViewSnapshot after, uint baseState, uint state)
        { var e = Wrap(after.Tick); e.Delta = SceneReplication.Delta(before, after, Simulation, baseState, state, compact: true); return e; }
        private Envelope Wrap(uint tick, uint baseline = 1) => new() { ProtocolVersion = 1, RoomId = Spec.RoomId,
            RoomGeneration = 1, SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = baseline, ServerTick = tick };
        public void Step(bool split, bool feed)
        { Simulation.Step([new PlayerCommand { Direction = new V2(1, 0), Split = split, Feed = feed }]); }
    }

    private static OwnedPredictionState Owned(Envelope e) => e.Baseline?.OwnedPrediction ?? e.Delta!.OwnedPrediction;
    private static ByteString Hash(Envelope e) => e.Baseline?.StateSha256 ?? e.Delta!.StateSha256;
    private static Envelope Packed(Envelope source)
    {
        var result = source.Clone(); var owned = Owned(result);
        var packed = OwnedPhysicsPacking.TryPack(owned.Physics);
        Check(packed is not null && packed.Length < owned.Physics.Length, "Real owner fixture did not actually pack");
        owned.PackedPhysics = packed; owned.Physics = ByteString.Empty;
        if (result.Baseline is not null) result.Baseline.PackedOwnedPhysics = true;
        return result;
    }
    private static ReplicatedScene Scene(bool packing) => new() { AllowLatestState = true, AllowPackedOwnedPhysics = packing };
    private static void EqualScenes(ReplicatedScene raw, ReplicatedScene packed, Envelope rawMessage, Envelope packedMessage)
    {
        Check(raw.OwnedState.Encode().SequenceEqual(packed.OwnedState.Encode()), "Expanded physics differs byte for byte");
        Check(raw.OwnedState.Encode().AsSpan().SequenceEqual(Owned(rawMessage).Physics.Span), "Read model did not retain the full Domain image");
        Check(raw.CreateAcknowledgment(rawMessage).Committed.StateSha256.Equals(Hash(rawMessage)) &&
            packed.CreateAcknowledgment(packedMessage).Committed.StateSha256.Equals(Hash(rawMessage)) &&
            Hash(rawMessage).Equals(Hash(packedMessage)), "Packing changed the canonical identity or committed hash");
        Check(raw.ProcessedOwnedControlSequence == packed.ProcessedOwnedControlSequence &&
            raw.ProcessedOwnedSplitSequence == packed.ProcessedOwnedSplitSequence, "Packing changed the execution watermark");
    }
    private static byte[] Fingerprint(ReplicatedScene scene, Envelope identity)
    {
        using var bytes = new MemoryStream(); using var w = new BinaryWriter(bytes);
        w.Write(scene.Ready); w.Write(scene.StateId); w.Write(scene.ServerTick); w.Write(scene.PackedOwnedPhysicsEnabled);
        w.Write(scene.RoomId ?? ""); w.Write(scene.SessionGeneration); w.Write(scene.SubscriptionGeneration); w.Write(scene.BaselineId);
        w.Write(scene.ProcessedOwnedControlSequence); w.Write(scene.ProcessedOwnedSplitSequence);
        if (!scene.Ready) return bytes.ToArray();
        w.Write(scene.CreateAcknowledgment(identity).ToByteArray()); w.Write(scene.OwnedState.Encode());
        w.Write(scene.View.ToByteArray());
        foreach (var body in scene.Bodies) { w.Write(body.Active); w.Write(body.Owner); w.Write(body.Generation);
            w.Write(body.Position.X); w.Write(body.Position.Y); w.Write(body.Previous.X); w.Write(body.Previous.Y);
            w.Write(body.Velocity.X); w.Write(body.Velocity.Y); w.Write(body.Mass); }
        foreach (var pellet in scene.Pellets) { w.Write(pellet.Active); w.Write(pellet.LifeGeneration); w.Write(pellet.Mass);
            w.Write(pellet.Position.X); w.Write(pellet.Position.Y); }
        for (int i = 0; i < scene.Viruses.Length; i++) { w.Write(scene.VirusActive[i]); w.Write(scene.Viruses[i].X); w.Write(scene.Viruses[i].Y); w.Write(scene.VirusMass[i]); }
        foreach (var mass in scene.PlayerMass) w.Write(mass);
        foreach (var spawn in scene.SpawnVersions) w.Write(spawn);
        foreach (var name in scene.Names) w.Write(name ?? "");
        return bytes.ToArray();
    }
    private static void Reject(ReplicatedScene scene, Envelope stable, Envelope candidate, string label)
    {
        var before = Fingerprint(scene, stable); bool rejected = false;
        try { scene.Apply(Envelope.Parser.ParseFrom(candidate.ToByteArray())); }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { rejected = true; }
        Check(rejected, label + " accepted");
        Check(before.SequenceEqual(Fingerprint(scene, stable)), label + " partially mutated committed physics/canonical/capability state");
    }
    private static void CheckSceneEquivalenceAndAtomicRejection()
    {
        var f = new Model(); var first = f.Capture(); var rawBaseline = f.Baseline(first); var packedBaseline = Packed(rawBaseline);
        var rawScene = Scene(false); var packedScene = Scene(true);
        rawScene.Apply(rawBaseline); packedScene.Apply(packedBaseline);
        EqualScenes(rawScene, packedScene, rawBaseline, packedBaseline);
        Check(packedScene.PackedOwnedPhysicsEnabled && !rawScene.PackedOwnedPhysicsEnabled, "Initial packing flag not negotiated exactly");

        f.Step(split: true, feed: true); var second = f.Capture(1, 1);
        Check(f.Simulation.CaptureOwnedState(0).FragmentCount > 1, "Real Domain split fixture did not create a child");
        var rawDelta = f.Delta(first, second, 1, 2); var packedDelta = Packed(rawDelta);
        rawScene.Apply(rawDelta); packedScene.Apply(packedDelta); EqualScenes(rawScene, packedScene, rawDelta, packedDelta);
        f.Step(split: false, feed: true); var third = f.Capture(2, 1);
        var nextRaw = f.Delta(second, third, 2, 3); var nextPacked = Packed(nextRaw);

        var cases = new List<(string Name, Action<Envelope> Mutate)>
        {
            ("unknown packing algorithm", e => { var p = Owned(e).PackedPhysics.ToByteArray(); p[0] = 255; Owned(e).PackedPhysics = ByteString.CopyFrom(p); }),
            ("truncated packed image", e => Owned(e).PackedPhysics = ByteString.CopyFrom(Owned(e).PackedPhysics.Span[..^1])),
            ("trailing packed image", e => Owned(e).PackedPhysics = ByteString.CopyFrom(Owned(e).PackedPhysics.ToByteArray().Concat(new byte[] { 1 }).ToArray())),
            ("over-limit expansion header", e => { var p = Owned(e).PackedPhysics.ToByteArray(); p[1] = 1; p[2] = 0x40; Owned(e).PackedPhysics = ByteString.CopyFrom(p); }),
            ("raw and packed fields", e => Owned(e).Physics = Owned(nextRaw).Physics),
            ("missing both fields", e => Owned(e).PackedPhysics = ByteString.Empty),
            ("expanded invalid physics image", e => { var raw = Owned(nextRaw).Physics.ToByteArray(); raw[0] ^= 1;
                Owned(e).PackedPhysics = OwnedPhysicsPacking.TryPack(ByteString.CopyFrom(raw))!; }),
            ("unknown owned field", e => Owned(e).MergeFrom(new byte[] { 0xa0, 0x06, 0x01 })),
            ("bad canonical hash", e => e.Delta.StateSha256 = ByteString.CopyFrom(new byte[32]))
        };
        foreach (var test in cases)
        {
            var fresh = Scene(true); fresh.Apply(packedBaseline); fresh.Apply(packedDelta);
            var candidate = nextPacked.Clone(); test.Mutate(candidate); Reject(fresh, packedDelta, candidate, test.Name);
            fresh.Apply(nextPacked); EqualScenesAfter(rawDelta, nextRaw, rawBaseline, fresh, nextPacked);
        }
        // A negotiated packed session may fall back to raw on any individual
        // frame. Packing is an absolute optional encoding, never a new basis.
        packedScene.Apply(nextRaw); rawScene.Apply(nextRaw); EqualScenes(rawScene, packedScene, nextRaw, nextRaw);
        Check(packedScene.PackedOwnedPhysicsEnabled, "Per-message raw fallback disabled a negotiated capability");
        Check(first.OwnedPrediction!.Physics.Equals(Owned(rawBaseline).Physics) && first.OwnedPrediction.PackedPhysics.IsEmpty,
            "Outgoing transport packing mutated retained raw canonical snapshots");

        var empty = Scene(false); Reject(empty, rawBaseline, packedBaseline, "unrequested packed baseline");
        var falseFlag = packedBaseline.Clone(); falseFlag.Baseline.PackedOwnedPhysics = false;
        Reject(Scene(true), rawBaseline, falseFlag, "packed baseline without negotiation flag");
        var unsolicited = Scene(true); unsolicited.Apply(rawBaseline);
        Reject(unsolicited, rawBaseline, packedDelta, "packed delta in raw-only session");
        var turnedOn = f.Baseline(third, 3, 2); turnedOn = Packed(turnedOn);
        Reject(unsolicited, rawBaseline, turnedOn, "packing flag false to true inside session");
        var turnedOff = f.Baseline(third, 4, 2);
        Reject(packedScene, nextRaw, turnedOff, "packing flag true to false inside session");
        Console.WriteLine($"OWNED_PACKING_SCENE raw_bytes={Owned(rawBaseline).Physics.Length} packed_bytes={Owned(packedBaseline).PackedPhysics.Length} malformed_atomic={cases.Count + 5}");
    }
    private static void EqualScenesAfter(Envelope second, Envelope third, Envelope first, ReplicatedScene packed, Envelope packedMessage)
    { var reference = Scene(false); reference.Apply(first); reference.Apply(second); reference.Apply(third); EqualScenes(reference, packed, third, packedMessage); }

    private static async Task CheckConnection(bool udp, bool requestPacking, bool serverPacking = true)
    {
        await using var f = await ConnectionFixture.Create(udp, serverPacking);
        using var client = await f.Connect(requestPacking);
        bool enabled = requestPacking && serverPacking;
        Check(client.UsesUdp == udp && client.IndependentControlsEnabled && client.OwnedPredictionEnabled && client.ActionBirthsEnabled &&
            client.PackedOwnedPhysicsEnabled == enabled && client.Scene.PackedOwnedPhysicsEnabled == enabled, "Actual connection capability mismatch");
        uint initialSession = client.Scene.SessionGeneration;
        await f.Exercise(client, enabled, staggeredActions: udp && !requestPacking);
        if (!udp && enabled) Check(f.Observer.ChunkedBaselines > 0, "WS fixture did not exercise actual chunked packed baseline assembly");
        client.Dispose();
        using var replacement = await f.Connect(requestPacking);
        Check(replacement.Scene.SessionGeneration > initialSession && replacement.PackedOwnedPhysicsEnabled == enabled,
            "Reconnect reused an old scope or lost packing negotiation");
        uint initialTick = replacement.Scene.ServerTick;
        replacement.Submit(new PlayerCommand { Direction = new V2(0, 1) });
        await f.Until(replacement, () => replacement.Scene.ServerTick > initialTick && replacement.Scene.ProcessedOwnedControlSequence > 0,
            "reconnected owner control and delta");
        f.VerifyCurrentWire(replacement, enabled);
        Console.WriteLine($"OWNED_PACKING_CONNECTION transport={(udp ? "udp" : "ws")} requested={requestPacking} server={serverPacking} enabled={enabled} reconnect=true chunked={f.Observer.ChunkedBaselines}");
    }

    private sealed class WireObserver
    {
        private sealed record Assembly(Envelope Header, BaselineBegin Begin, Dictionary<uint, ByteString> Parts);
        private readonly Dictionary<(uint Session, uint Baseline, uint State), Assembly> assemblies = new();
        public readonly ConcurrentQueue<Envelope> Scenes = new();
        public int ChunkedBaselines;
        // Confined to one transport receive thread (or one actor for WS).
        public void Add(Envelope message)
        {
            if (message.Baseline is not null || message.Delta is not null) { Scenes.Enqueue(message); return; }
            if (message.BaselineBegin is not null)
            {
                var begin = message.BaselineBegin;
                assemblies[(message.SessionGeneration, message.BaselineId, begin.StateId)] = new(message, begin, new()); return;
            }
            if (message.BaselineChunk is null) return;
            var chunk = message.BaselineChunk; var key = (message.SessionGeneration, message.BaselineId, chunk.StateId);
            Check(assemblies.TryGetValue(key, out var assembly), "Observed baseline chunk without begin");
            assembly!.Parts[chunk.Index] = chunk.Payload;
            if (assembly.Parts.Count != assembly.Begin.ChunkCount) return;
            using var bytes = new MemoryStream();
            for (uint i = 0; i < assembly.Begin.ChunkCount; i++) bytes.Write(assembly.Parts[i].Span);
            var payload = bytes.ToArray();
            Check(payload.Length == assembly.Begin.TotalBytes && ByteString.CopyFrom(SHA256.HashData(payload)).Equals(assembly.Begin.PayloadSha256),
                "Observed chunk baseline failed its actual wire digest");
            var completed = assembly.Header.Clone(); completed.Baseline = SceneBaseline.Parser.ParseFrom(payload);
            Scenes.Enqueue(completed); assemblies.Remove(key); Interlocked.Increment(ref ChunkedBaselines);
        }
    }

    private sealed class ConnectionFixture : IAsyncDisposable
    {
        private readonly ILoggerFactory logs = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Error));
        private readonly CancellationTokenSource stop = new(TimeSpan.FromSeconds(30));
        private readonly string directory = Path.Combine(Path.GetTempPath(), "ball-packed-integration-" + Guid.NewGuid().ToString("N"));
        private readonly string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        private readonly ConcurrentQueue<Exception> errors = new();
        private readonly bool udp, serverPacking;
        private readonly InteractionSchedule interactions;
        private readonly DecayPolicy decay;
        private RoomCheckpointStore store = null!;
        private RoomRegistry registry = null!;
        private UdpRoomHost? udpHost;
        private UdpRelay? relay;
        private WebApplication? web;
        private string endpoint = "";
        public readonly WireObserver Observer = new();
        public readonly string Room = "PACKED-" + Guid.NewGuid().ToString("N");
        private ConnectionFixture(bool udp, bool serverPacking, InteractionSchedule interactions, DecayPolicy decay)
        { this.udp = udp; this.serverPacking = serverPacking; this.interactions = interactions; this.decay = decay; }
        public static async Task<ConnectionFixture> Create(bool udp, bool serverPacking,
            InteractionSchedule interactions = InteractionSchedule.LegacyGlobal, DecayPolicy decay = DecayPolicy.Legacy)
        {
            var f = new ConnectionFixture(udp, serverPacking, interactions, decay);
            try
            {
                f.store = new RoomCheckpointStore(f.directory); f.registry = new RoomRegistry(f.logs, f.store);
                // The WS roster alone exceeds its initial 512-byte handoff
                // budget, so the chunk assertion cannot disappear merely
                // because the physics packer becomes more effective.
                int seats = udp ? 1 : 16;
                var members = Enumerable.Range(0, seats).Select(i => new MemberSpec(
                    i == 0 ? "packing-player" : "packing-seat-" + i, i, new string((char)('A' + i), 32))).ToArray();
                f.registry.Provision(new RoomSpec(f.Room, f.Room, 1, "free", seats, 0, 1000,
                    members, false, 4364, InteractionSchedule: (int)interactions, DecayPolicy: (int)decay));
                if (udp)
                {
                    Check(serverPacking, "UDP fixture uses actual host capability negotiation, not a server override");
                    f.udpHost = new UdpRoomHost(0, f.registry, new Admission(f.key), f.logs.CreateLogger("packed-udp"));
                    f.relay = new UdpRelay(f.udpHost.Port, f.Observer);
                    f.endpoint = "udp://127.0.0.1:" + f.relay.Port;
                }
                else
                {
                    var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
                    builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
                    f.web = builder.Build(); f.web.UseWebSockets();
                    f.web.Run(f.ServeWebSocket); await f.web.StartAsync(f.stop.Token);
                    f.endpoint = new UriBuilder(f.web.Urls.Single()) { Scheme = "ws", Path = "/packed" }.Uri.AbsoluteUri;
                }
                return f;
            }
            catch { await f.DisposeAsync(); throw; }
        }
        public async Task<RoomConnection> Connect(bool packing, bool physicsPolicies = true)
        {
            var client = new RoomConnection { IndependentControls = true, OwnedPrediction = true, ActionBirths = true,
                PackedOwnedPhysics = packing, PhysicsPolicies = physicsPolicies };
            try
            {
                await client.ConnectAsync(endpoint, Ticket(), Room, 1, stop.Token);
                await Until(client, () => client.Scene.Ready && client.BaselineCommits > 0, "initial scene commit");
                if (physicsPolicies || interactions == InteractionSchedule.LegacyGlobal && decay == DecayPolicy.Legacy)
                    VerifyCurrentWire(client, packing && serverPacking);
                else Check(client.Scene.OwnedState is null && !client.ActionBirthsEnabled && !client.PackedOwnedPhysicsEnabled &&
                    !client.EnemyBodyIngestionsEnabled, "Old peer received new-policy owned extensions");
                return client;
            }
            catch { client.Dispose(); throw; }
        }
        private string Ticket()
        {
            static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string payload = B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { roomId = Room, roomGeneration = 1,
                accountId = "packing-player", playerSlot = 0, role = "player", expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30,
                ticketId = Guid.NewGuid().ToString("N") })));
            return payload + "." + B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(payload)));
        }
        private async Task ServeWebSocket(Microsoft.AspNetCore.Http.HttpContext context)
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var peer = new Peer(socket); var send = peer.RunSendAsync();
            var actor = registry.Find(Room)!;
            try
            {
                var bytes = await peer.ReceiveAsync(stop.Token); Check(bytes is not null, "Missing real WS hello");
                var hello = Envelope.Parser.ParseFrom(bytes!);
                Check(hello.Hello is not null && hello.RoomId == Room && hello.RoomGeneration == 1, "Invalid actual WS hello");
                peer.SupportsCompactDeltas = hello.Hello!.CompactDeltas; peer.SupportsIndependentControls = hello.Hello.IndependentControls;
                peer.SupportsOwnedPrediction = hello.Hello.OwnedPrediction; peer.SupportsActionBirths = hello.Hello.ActionBirths;
                peer.SupportsPhysicsPolicies = hello.Hello.PhysicsPolicies;
                peer.SupportsEnemyBodyIngestions = hello.Hello.EnemyBodyIngestions && hello.Hello.OwnedPrediction && hello.Hello.IndependentControls;
                peer.SupportsPackedOwnedPhysics = serverPacking && hello.Hello.PackedOwnedPhysics && hello.Hello.OwnedPrediction && hello.Hello.IndependentControls;
                var observed = new ObservedPeer(peer, Observer);
                Check(await actor.AttachAsync(observed, new Admission(key).Verify(hello.Hello.Ticket), stop.Token), "Actual WS actor rejected admission");
                while (!peer.Lifetime.IsCancellationRequested)
                {
                    bytes = await peer.ReceiveAsync(stop.Token); if (bytes is null) break;
                    Check(actor.Receive(peer.Id, Envelope.Parser.ParseFrom(bytes)), "Actual WS actor rejected ingress queue");
                }
            }
            catch (Exception error) when (error is OperationCanceledException or WebSocketException or ObjectDisposedException) { }
            catch (Exception error) { errors.Enqueue(error); }
            finally { actor.Leave(peer.Id); peer.Stop("fixture_complete"); await send; peer.Lifetime.Dispose(); }
        }
        public async Task Exercise(RoomConnection client, bool packed, bool staggeredActions = false)
        {
            uint before = client.Scene.ServerTick;
            client.Submit(new PlayerCommand { Direction = new V2(1, 0) });
            await Until(client, () => client.Scene.ServerTick > before && client.Scene.ProcessedOwnedControlSequence > 0 &&
                client.Scene.Bodies.Any(body => body.Active && body.Owner == 0 && body.Velocity.LengthSquared >= 1),
                "real movement before velocity-gated actions");
            before = client.Scene.ServerTick;
            bool splitBorn = false, feedBorn = false;
            int maxRetainedReceipts = 0;
            void CaptureBirths(ReplicatedScene scene, double arrival)
            {
                maxRetainedReceipts = Math.Max(maxRetainedReceipts, scene.ActionBirthReceiptCount);
                for (int i = 0; i < scene.ActionBirthReceiptCount; i++)
                    if (scene.TryGetActionBirthReceipt(i, out var value))
                    { splitBorn |= value.Kind == ActionBirthKind.Split && value.BirthCount > 0; feedBorn |= value.Kind == ActionBirthKind.Feed && value.BirthCount > 0; }
            }
            // Independent lanes can execute on different ticks. A committed
            // receipt is then retired before the other birth reaches a scene.
            client.SceneCommitted += CaptureBirths;
            try
            {
                if (staggeredActions)
                {
                    client.Submit(new PlayerCommand { Direction = new V2(1, 0), Split = true });
                    await Until(client, () => splitBorn && client.Scene.ActionBirthReceiptCount == 0,
                        "committed split receipt retired before later feed");
                    client.Submit(new PlayerCommand { Direction = new V2(1, 0), Feed = true });
                }
                else client.Submit(new PlayerCommand { Direction = new V2(1, 0), Split = true, Feed = true });
                await Until(client, () => client.Scene.ServerTick > before && client.Scene.ProcessedOwnedControlSequence > 0 &&
                    client.Scene.ProcessedOwnedSplitSequence > 0 && splitBorn && feedBorn, "real control/split/feed receipts in post-step state");
            }
            finally { client.SceneCommitted -= CaptureBirths; }
            Check(client.Scene.OwnedState.FragmentCount > 1, "Real network split did not create fragments");
            Check(splitBorn && feedBorn, "Actual actor did not report real split and feed births");
            Check(!staggeredActions || maxRetainedReceipts == 1, "Staggered actions did not exercise separate receipt lifetimes");
            Console.WriteLine($"OWNED_PACKING_ACTIONS transport={(udp ? "udp" : "ws")} split_born={splitBorn} feed_born={feedBorn} " +
                $"max_retained_receipts={maxRetainedReceipts} staggered={staggeredActions}");
            VerifyCurrentWire(client, packed);
            var messages = Observer.Scenes.Where(e => e.SessionGeneration == client.Scene.SessionGeneration).ToArray();
            Check(messages.Any(e => e.Baseline is not null && e.Baseline.PackedOwnedPhysics == packed), "Actual baseline flag missing");
            Check(messages.Any(e => e.Delta is not null && (!Owned(e).PackedPhysics.IsEmpty) == packed), "Actual packed/raw delta not observed");
            client.Submit(new PlayerCommand());
        }
        public void VerifyCurrentWire(RoomConnection client, bool packing)
        {
            var e = Observer.Scenes.LastOrDefault(e => e.SessionGeneration == client.Scene.SessionGeneration &&
                (e.Baseline?.StateId ?? e.Delta?.StateId) == client.Scene.StateId);
            Check(e is not null, "Client committed a scene absent from the observed actual transport");
            var owned = Owned(e!);
            Check(packing == !owned.PackedPhysics.IsEmpty && (packing ? owned.Physics.IsEmpty : !owned.Physics.IsEmpty),
                "Actual scene did not carry the expected exclusive raw/packed field");
            byte[] wireBytes = packing ? OwnedPhysicsPacking.Unpack(owned.PackedPhysics) : owned.Physics.ToByteArray();
            Check(wireBytes.SequenceEqual(client.Scene.OwnedState.Encode()), "Actual wire-to-client expanded physics differs");
            Check(client.Scene.CreateAcknowledgment(e!).Committed.StateSha256.Equals(Hash(e!)), "Actual wire canonical hash was not committed exactly");
        }
        public async Task Until(RoomConnection client, Func<bool> done, string label)
        {
            var watch = Stopwatch.StartNew();
            while (!done())
            {
                client.Pump(); Check(client.Failure is null, label + ": " + client.Failure);
                if (errors.TryDequeue(out var error)) throw error;
                relay?.ThrowIfFaulted();
                if (watch.Elapsed > TimeSpan.FromSeconds(6))
                {
                    var receipts = Observer.Scenes.Where(e => e.SessionGeneration == client.Scene.SessionGeneration)
                        .SelectMany(e => Owned(e)?.ActionBirths?.Receipts ?? Enumerable.Empty<ActionBirthReceipt>())
                        .GroupBy(r => r.ReceiptSeq).Select(g => g.First());
                    throw new TimeoutException("Owned packing: " + label +
                        $" transport={(udp ? "udp" : "ws")} tick={client.Scene.ServerTick} control={client.Scene.ProcessedOwnedControlSequence}" +
                        $" split={client.Scene.ProcessedOwnedSplitSequence} current_receipts={client.Scene.ActionBirthReceiptCount} observed=" +
                        string.Join(",", receipts.Select(r => $"{r.ReceiptSeq}:{r.Kind}:{r.Disposition}:{r.Births.Count}@{r.AppliedTick}")));
                }
                await Task.Delay(2, stop.Token);
            }
            Check(client.Failure is null, label + ": " + client.Failure);
        }
        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            if (relay is not null) await relay.DisposeAsync();
            if (udpHost is not null) await udpHost.DisposeAsync();
            if (web is not null) { await web.StopAsync(); await web.DisposeAsync(); }
            if (registry is not null) await registry.DisposeAsync();
            if (store is not null) await store.DisposeAsync();
            logs.Dispose(); stop.Dispose();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private sealed class ObservedPeer(Peer peer, WireObserver observer) : IRoomPeer
    {
        private bool initialBaselineComplete;
        private uint chunkCount;
        public Guid Id => peer.Id;
        public CancellationTokenSource Lifetime => peer.Lifetime;
        public string? CloseReason => peer.CloseReason;
        // Only the initial handoff has a deliberately small budget. Afterwards
        // the actual WS peer's ordinary full envelope limit is restored.
        public int MaxPayloadBytes => initialBaselineComplete ? peer.MaxPayloadBytes : 512;
        public int MaxLatestPayloadBytes => peer.MaxLatestPayloadBytes;
        public bool SupportsLatestState => peer.SupportsLatestState;
        public bool SupportsCompactDeltas => peer.SupportsCompactDeltas;
        public bool SupportsIndependentControls => peer.SupportsIndependentControls;
        public bool SupportsOwnedPrediction => peer.SupportsOwnedPrediction;
        public bool SupportsPhysicsPolicies => peer.SupportsPhysicsPolicies;
        public bool SupportsEnemyBodyIngestions => peer.SupportsEnemyBodyIngestions;
        public bool SupportsActionBirths => peer.SupportsActionBirths;
        public bool SupportsPackedOwnedPhysics => peer.SupportsPackedOwnedPhysics;
        public RuntimePeerMetrics? RuntimeMetrics => peer.RuntimeMetrics;
        public bool Send(byte[] bytes)
        {
            var e = Envelope.Parser.ParseFrom(bytes); observer.Add(e);
            if (e.Baseline is not null) initialBaselineComplete = true;
            if (e.BaselineBegin is not null) chunkCount = e.BaselineBegin.ChunkCount;
            if (e.BaselineChunk is not null && e.BaselineChunk.Index + 1 == chunkCount) initialBaselineComplete = true;
            return peer.Send(bytes);
        }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public bool SendPriority(byte[] bytes) => peer.SendPriority(bytes);
        public void Stop(string reason) => peer.Stop(reason);
    }

    private sealed class UdpRelay : IAsyncDisposable
    {
        private readonly UdpClient front = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly UdpClient back = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly CancellationTokenSource stop = new();
        private readonly Task upstream, downstream;
        private readonly WireObserver observer;
        private readonly Dictionary<uint, DatagramReliableChannel> reliable = new();
        private readonly Dictionary<uint, DatagramLatestChannel> latest = new();
        private IPEndPoint? client;
        public int Port => ((IPEndPoint)front.Client.LocalEndPoint!).Port;
        public UdpRelay(int serverPort, WireObserver observer)
        { this.observer = observer; back.Connect(IPAddress.Loopback, serverPort); upstream = Up(); downstream = Down(); }
        private async Task Up()
        {
            try { while (!stop.IsCancellationRequested) {
                UdpReceiveResult p;
                try { p = await front.ReceiveAsync(stop.Token); }
                // Windows reports ICMP from the disposed client's endpoint on
                // the relay's next receive, including during reconnect tests.
                catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset) { continue; }
                Volatile.Write(ref client, p.RemoteEndPoint); await back.SendAsync(p.Buffer, stop.Token); } }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
        }
        private async Task Down()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var p = await back.ReceiveAsync(stop.Token);
                    if (DatagramProtocol.TryDecode(p.Buffer, out var packet))
                    {
                        var delivered = new List<byte[]>();
                        if ((packet.Flags & DatagramProtocol.FlagUnreliable) != 0)
                        {
                            if (!latest.TryGetValue(packet.ConnectionId, out var lane)) latest.Add(packet.ConnectionId, lane = new(packet.ConnectionId));
                            lane.Receive(packet, delivered);
                        }
                        else if ((packet.Flags & DatagramProtocol.FlagReliable) != 0)
                        {
                            if (!reliable.TryGetValue(packet.ConnectionId, out var lane)) reliable.Add(packet.ConnectionId, lane = new(packet.ConnectionId));
                            lane.Receive(packet, delivered);
                        }
                        foreach (var bytes in delivered) if (bytes.Length > 0) observer.Add(Envelope.Parser.ParseFrom(bytes));
                    }
                    var target = Volatile.Read(ref client); if (target is not null) await front.SendAsync(p.Buffer, target, stop.Token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
        }
        public void ThrowIfFaulted() { if (upstream.IsFaulted) upstream.GetAwaiter().GetResult(); if (downstream.IsFaulted) downstream.GetAwaiter().GetResult(); }
        public async ValueTask DisposeAsync()
        { stop.Cancel(); front.Dispose(); back.Dispose(); try { await Task.WhenAll(upstream, downstream); } finally { stop.Dispose(); } }
    }
}
