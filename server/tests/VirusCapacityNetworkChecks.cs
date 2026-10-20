using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

public static class VirusCapacityNetworkChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { IncludeFields = true, IgnoreReadOnlyProperties = true };

    public static async Task Run()
    {
        CheckWireContract();
        CheckReplicatedScene();
        await CheckCheckpointEnvelopes();
        await CheckAdmissionAtomicity();
        foreach (bool udp in new[] { true, false })
        {
            await CheckTransportAdmission(udp);
            await CheckSparseTransport(udp);
            await CheckTransportPolicyRejection(udp);
            await using var legacy = await Fixture.Create(udp, VirusCapacityPolicy.Legacy64);
            using var client = await legacy.Connect(capable: true, independent: false);
            Check(!client.VirusCapacityV1Enabled && client.Scene.Config.VirusCapacity == VirusCapacityPolicy.Legacy64,
                "New client relabeled a legacy room");
        }
        Console.WriteLine("VIRUS_CAPACITY_NETWORK_CHECKS PASS hello23_baseline30 independent_negotiation " +
            "pre_admission_player_spectator_rejection unused_ticket_generation sparse65_129_10000 " +
            "candidate_atomicity session_policy_fixed presentation_growth hidden_reenter_new_life " +
            "envelopes1_2_3_4 strict_six_arrays real_udp_ws_sparse_aoi_motion legacy_default_omission");
    }

    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    private static void Reject<T>(Action action, string message) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException(message);
    }

    private static RoomSpec Spec(string id, VirusCapacityPolicy policy) =>
        new(id, id, 1, "free", 1, 0, 50, [new MemberSpec("capacity-owner", 0, "Capacity")],
            true, 4721, VirusCapacityPolicy: (int)policy);

    private static MatchSimulation Source(VirusCapacityPolicy policy)
    {
        var result = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4721, players: 1,
            foodCount: 0, playerStartMass: 50, uniformStartMass: true, minimumViruses: 0, virusCapacity: policy));
        result.SetHumanControlled(0, true);
        return result;
    }

    private static void Resize(MatchSimulationCheckpoint cp, int capacity)
    {
        Array.Resize(ref cp.Viruses, capacity); Array.Resize(ref cp.VirusPrevious, capacity);
        Array.Resize(ref cp.VirusVelocity, capacity); Array.Resize(ref cp.VirusMass, capacity);
        Array.Resize(ref cp.VirusActive, capacity); Array.Resize(ref cp.VirusGenerations, capacity);
    }

    private static void CheckWireContract()
    {
        Check(RoomHello.Descriptor.FindFieldByName("virus_capacity_v1").FieldNumber == 23 &&
            SceneBaseline.Descriptor.FindFieldByName("virus_capacity_policy").FieldNumber == 30,
            "Capacity negotiation changed the assigned protobuf fields");
        Check(new RoomHello().ToByteArray().Length == 0 && new SceneBaseline().ToByteArray().Length == 0,
            "Legacy protobuf defaults emitted new bytes");
        string unmarked = JsonSerializer.Serialize(Spec("legacy", VirusCapacityPolicy.Legacy64));
        Check(!unmarked.Contains("VirusCapacityPolicy", StringComparison.Ordinal), "Legacy permit identity gained a default field");
        string marked = JsonSerializer.Serialize(Spec("v1", VirusCapacityPolicy.ExpandBlocks64V1));
        Check(marked.Contains("\"VirusCapacityPolicy\":1", StringComparison.Ordinal), "V1 permit identity omitted capacity policy");
    }

    private static Entity Virus(uint slot, uint life = 1, float x = 125) => new()
    {
        EntityId = (3ul << 32) | slot, Kind = EntityKind.Virus, LifeGeneration = life,
        X = (int)(x * 1024), Y = 125 * 1024, Mass = 107 * 1024
    };

    private static PlayerView Player() => new() { Slot = 0, Nickname = "Capacity", SpawnVersion = 1, Mass = 50 * 1024 };
    private static ViewRect View() => new() { MaxX = 250 * 1024, MaxY = 250 * 1024 };

    private static ByteString Hash(uint tick, IEnumerable<Entity> entities)
    {
        var canonical = new CanonicalState { ServerTick = tick, ObservedSlot = 0, View = View() };
        canonical.Entities.Add(entities.OrderBy(e => e.EntityId)); canonical.Players.Add(Player());
        return ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray()));
    }

    private static Envelope Wrap(uint tick = 100, uint baseline = 1) => new()
    {
        ProtocolVersion = 1, RoomId = "CAPACITY", RoomGeneration = 1, SessionGeneration = 1,
        SubscriptionGeneration = 1, BaselineId = baseline, ServerTick = tick
    };

    private static Envelope Baseline(uint policy, params Entity[] entities)
    {
        var envelope = Wrap();
        envelope.Baseline = new SceneBaseline { StateId = 1, ObservedSlot = 0, ControlledSlot = -1,
            PlayersCount = 1, Mode = "free", DurationTicks = 22500, WorldSize = 250 * 1024,
            StepMillis = 40, CoordinateScale = 1024, MassScale = 1024,
            SimulationVersion = MatchSimulation.FeedStopSimulationVersion,
            View = View(), StateSha256 = Hash(100, entities), VirusCapacityPolicy = policy };
        envelope.Baseline.Entities.Add(entities); envelope.Baseline.Players.Add(Player());
        return envelope;
    }

    private static Envelope Delta(uint state, IEnumerable<Entity> all, Entity[]? upserts = null, EntityRemoval[]? removals = null)
    {
        uint tick = 99 + state;
        var envelope = Wrap(tick);
        envelope.Delta = new Ball.Network.V1.SceneDelta { BaseStateId = state - 1, StateId = state, View = View(), StateSha256 = Hash(tick, all) };
        if (upserts is not null) envelope.Delta.Upserts.Add(upserts);
        if (removals is not null) envelope.Delta.Removals.Add(removals);
        return envelope;
    }

    private sealed class SceneImage
    {
        private readonly ReplicatedScene scene;
        private readonly MatchConfig config;
        private readonly object[] arrays;
        private readonly uint state, tick;
        private readonly ByteString hash;
        private readonly V2[] positions;
        private readonly bool[] active;
        public SceneImage(ReplicatedScene scene)
        {
            this.scene = scene; config = scene.Config; state = scene.StateId; tick = scene.ServerTick;
            arrays = [scene.Viruses, scene.VirusPrevious, scene.VirusVelocity, scene.VirusMass, scene.VirusActive];
            positions = (V2[])scene.Viruses.Clone(); active = (bool[])scene.VirusActive.Clone();
            hash = (ByteString)typeof(ReplicatedScene).GetField("stateHash", Private)!.GetValue(scene)!;
        }
        public void Unchanged(string label)
        {
            object[] current = [scene.Viruses, scene.VirusPrevious, scene.VirusVelocity, scene.VirusMass, scene.VirusActive];
            Check(ReferenceEquals(config, scene.Config) && state == scene.StateId && tick == scene.ServerTick &&
                arrays.Zip(current).All(p => ReferenceEquals(p.First, p.Second)) &&
                positions.SequenceEqual(scene.Viruses) && active.SequenceEqual(scene.VirusActive) &&
                hash.Equals(typeof(ReplicatedScene).GetField("stateHash", Private)!.GetValue(scene)),
                "Rejected candidate mutated live scene: " + label);
        }
    }

    private static void CheckReplicatedScene()
    {
        var unsupported = new ReplicatedScene();
        Reject<InvalidOperationException>(() => unsupported.Apply(Baseline(1, Virus(1))), "Unnegotiated spectator accepted V1");
        Check(!unsupported.Ready && unsupported.Viruses is null, "Unnegotiated first baseline allocated live storage");
        var scene = new ReplicatedScene { AllowVirusCapacityV1 = true };
        var initial = Baseline(1, Virus(64)); scene.Apply(initial);
        var before = new SceneImage(scene);
        var badHash = Delta(2, [Virus(64), Virus(65)], [Virus(65)]); badHash.Delta.StateSha256 = ByteString.Empty;
        Reject<InvalidOperationException>(() => scene.Apply(badHash), "Invalid high-slot hash accepted"); before.Unchanged("hash before growth");
        foreach (var invalid in new[] { Virus(10001), Virus(0), Virus(65, 0) })
        {
            var message = Delta(2, [Virus(64), invalid], [invalid]);
            Reject<InvalidOperationException>(() => scene.Apply(message), "Invalid virus ID/life accepted"); before.Unchanged("ID/life");
        }
        foreach (uint policy in new uint[] { 0, 2, uint.MaxValue })
        {
            var message = Baseline(policy, Virus(64)); message.BaselineId = 2;
            Reject<InvalidOperationException>(() => scene.Apply(message), "Mid-session capacity policy accepted"); before.Unchanged("policy");
        }
        var wrongType = Virus(65); wrongType.EntityId = (2ul << 32) | 65;
        Reject<InvalidOperationException>(() => scene.Apply(Delta(2, [Virus(64), wrongType], [wrongType])), "Mismatched virus entity type accepted");
        before.Unchanged("entity type");

        scene.BeginPresentationFrame(.5f);
        var firstMove = Virus(64, x: 126); var firstBirth = Virus(65, 2, 130);
        var grown = Delta(2, [firstMove, firstBirth], [firstMove, firstBirth]);
        Check(scene.Apply(grown).Committed.StateSha256.Equals(grown.Delta.StateSha256), "65-slot canonical ACK differs");
        scene.EndPresentationFrame();
        Check(scene.Viruses.Length == 128 && scene.VirusActive[64] && scene.VirusLifeGeneration(64) == 2 &&
            scene.VirusPrevious[63].X == 125 && scene.VirusPrevious[64].X == 130, "First block growth lost old presentation or new life");
        var high = Virus(129, 3, 140); var last = Virus(10000, 4, 150);
        var sparse = Delta(3, [firstMove, firstBirth, high, last], [high, last]); scene.Apply(sparse);
        Check(scene.Viruses.Length == MatchSimulation.MaxNetworkVirusSlots && scene.VirusActive.Count(v => v) == 4 &&
            scene.VirusActive[128] && scene.VirusActive[9999], "Sparse high-slot delta was interpreted as visible count");
        var hidden = Delta(4, [firstMove, high, last], removals: [new EntityRemoval { EntityId = firstBirth.EntityId,
            LifeGeneration = firstBirth.LifeGeneration, Hidden = true }]); scene.Apply(hidden);
        var reenter = Virus(65, 5, 160);
        scene.BeginPresentationFrame(.5f);
        scene.Apply(Delta(5, [firstMove, reenter, high, last], [reenter])); scene.EndPresentationFrame();
        Check(scene.VirusActive[64] && scene.VirusLifeGeneration(64) == 5 && scene.VirusPrevious[64].X == 160,
            "Hidden/reentered virus retained an old life's presentation history");
        var sparseBaseline = new ReplicatedScene { AllowVirusCapacityV1 = true };
        sparseBaseline.Apply(Baseline(1, Virus(10000)));
        Check(sparseBaseline.Viruses.Length == 10000 && sparseBaseline.VirusActive.Count(v => v) == 1,
            "Sparse high-slot first baseline failed");

        var legacy = new ReplicatedScene { AllowVirusCapacityV1 = true }; legacy.Apply(Baseline(0, Virus(64)));
        var old = new SceneImage(legacy);
        Reject<InvalidOperationException>(() => legacy.Apply(Delta(2, [Virus(64), Virus(65)], [Virus(65)])), "Legacy scene accepted slot 65");
        old.Unchanged("legacy high slot");
    }

    private static async Task CheckCheckpointEnvelopes()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ball-capacity-envelope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await using var store = new RoomCheckpointStore(directory);
            var expected = new Dictionary<string, int>();
            foreach (var policy in new[] { VirusCapacityPolicy.Legacy64, VirusCapacityPolicy.ExpandBlocks64V1 })
            foreach (bool native in new[] { false, true }) foreach (bool admission in new[] { false, true })
            {
                string id = $"{(int)policy}-{native}-{admission}";
                var cp = Source(policy).CaptureCheckpoint();
                if (policy == VirusCapacityPolicy.ExpandBlocks64V1) Resize(cp, 128);
                if (native) cp.NativePowerRaw = [1048500];
                store.Enqueue(Spec(id, policy), cp, admission ? new RoomAdmissionCheckpoint() : null);
                expected[id] = policy == VirusCapacityPolicy.ExpandBlocks64V1 ? 4 : native ? 3 : admission ? 2 : 1;
            }
            await store.FlushAsync();
            var loaded = store.LoadAll();
            Check(loaded.Count == expected.Count && loaded.All(e => e.FormatVersion == expected[e.Spec.RoomId]),
                "Checkpoint writer changed historical envelopes or omitted V1 envelope 4");
            var v1 = loaded.First(e => e.Spec.RoomId == "1-False-False");
            var v1native = loaded.First(e => e.Spec.RoomId == "1-True-False");
            int invalidIndex = 0;
            void Invalid(Action<JsonObject> mutate, string label, RoomCheckpointEnvelope? basis = null)
            {
                var node = JsonSerializer.SerializeToNode(basis ?? v1, Json)!.AsObject(); mutate(node);
                File.WriteAllText(Path.Combine(directory, "invalid-" + invalidIndex++ + ".json"), node.ToJsonString());
                Check(store.LoadAll().Count == expected.Count, "Checkpoint loader accepted " + label);
            }
            foreach (int version in new[] { 1, 2, 3 })
            {
                Invalid(n => n["formatVersion"] = version, "downgraded V1 format " + version);
                Invalid(n => n["formatVersion"] = version, "downgraded native V1 format " + version, v1native);
            }
            Invalid(n => n["checkpoint"]!.AsObject().Remove("virusCapacityPolicy"), "unmarked V1 checkpoint");
            Invalid(n => n["spec"]!["virusCapacityPolicy"] = 0, "spec/checkpoint mismatch");
            Invalid(n => n["checkpoint"]!["virusCapacityPolicy"] = 2, "unknown checkpoint policy");
            Invalid(n => n["spec"]!["virusCapacityPolicy"] = 2, "unknown specification policy");
            Invalid(n => { n["spec"]!["virusCapacityPolicy"] = 2; n["checkpoint"]!["virusCapacityPolicy"] = 2; }, "matching unknown policies");
            foreach (string field in new[] { "viruses", "virusPrevious", "virusVelocity", "virusMass", "virusActive", "virusGenerations" })
            {
                Invalid(n => n["checkpoint"]![field]!.AsArray().RemoveAt(0), "mismatched " + field);
                Invalid(n => n["checkpoint"]![field] = null, "null " + field);
            }
            foreach (var envelope in loaded.Where(e => e.Spec.VirusCapacityPolicy == 0))
                Invalid(n => n["formatVersion"] = 4, "legacy state marked format 4", envelope);
            var rawLegacy = loaded.First(e => e.Spec.RoomId == "0-False-False");
            var nativeLegacy = loaded.First(e => e.Spec.RoomId == "0-True-False");
            Invalid(n => n["formatVersion"] = 2, "format 2 without admission", rawLegacy);
            Invalid(n => n["formatVersion"] = 3, "format 3 without native state", rawLegacy);
            Invalid(n => n["formatVersion"] = 1, "format 1 with native state", nativeLegacy);
            var bad = Source(VirusCapacityPolicy.ExpandBlocks64V1).CaptureCheckpoint(); Resize(bad, 65);
            Reject<ArgumentException>(() => store.Enqueue(Spec("bad", VirusCapacityPolicy.ExpandBlocks64V1), bad), "Writer accepted non-block capacity");
            bad = Source(VirusCapacityPolicy.ExpandBlocks64V1).CaptureCheckpoint(); Resize(bad, 10001);
            Reject<ArgumentException>(() => store.Enqueue(Spec("large", VirusCapacityPolicy.ExpandBlocks64V1), bad), "Writer accepted capacity beyond network bound");
            bad = Source(VirusCapacityPolicy.ExpandBlocks64V1).CaptureCheckpoint();
            Reject<ArgumentException>(() => store.Enqueue(Spec("mismatch", VirusCapacityPolicy.Legacy64), bad), "Writer accepted policy mismatch");
            Console.WriteLine($"VIRUS_CAPACITY_ENVELOPES PASS valid={expected.Count} malformed={invalidIndex} formats1_2_3_4");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class ProbePeer(bool capable) : IRoomPeer, IDisposable
    {
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes => 256 * 1024;
        public int MaxLatestPayloadBytes => 256 * 1024;
        public bool SupportsLatestState => false;
        public bool SupportsCompactDeltas => false;
        public bool SupportsVirusCapacityV1 => capable;
        public bool Admitted { get; private set; }
        public readonly ConcurrentQueue<Envelope> Messages = new();
        public void MarkAdmitted() => Admitted = true;
        public bool Send(byte[] bytes) { Messages.Enqueue(Envelope.Parser.ParseFrom(bytes)); return true; }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason = reason; Lifetime.Cancel(); }
        public void Dispose() => Lifetime.Dispose();
    }

    private static AdmissionClaims Claims(string room, string ticket, bool watch = false) =>
        new(room, 1, watch ? "capacity-watcher" : "capacity-owner", watch ? -1 : 0, watch ? "watch" : "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60, ticket, watch ? "capacity-owner" : null);

    private static int Count(RoomActor actor, string field) => ((IDictionary)typeof(RoomActor).GetField(field, Private)!.GetValue(actor)!).Count;

    private static async Task CheckAdmissionAtomicity()
    {
        using var logs = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Error));
        var cp = Source(VirusCapacityPolicy.ExpandBlocks64V1).CaptureCheckpoint(); cp.Phase = (int)MatchPhase.Paused;
        var admitted = new List<ProbePeer>();
        try
        {
            await using var actor = new RoomActor(Spec("CAP-ADMISSION", VirusCapacityPolicy.ExpandBlocks64V1),
                logs.CreateLogger("capacity-admission"), checkpoint: cp, admission: new RoomAdmissionCheckpoint());
            foreach (bool watch in new[] { false, true })
            {
                var claims = Claims(actor.Spec.RoomId, watch ? "watch-ticket" : "player-ticket", watch);
                using var old = new ProbePeer(false); int tickets = Count(actor, "usedTickets"), generations = Count(actor, "generations");
                Check(!await actor.AttachAsync(old, claims, CancellationToken.None) && !old.Admitted && old.Messages.IsEmpty &&
                    Count(actor, "usedTickets") == tickets && Count(actor, "generations") == generations && Count(actor, "pendingAdmissions") == 0,
                    "Unsupported peer consumed admission/ticket/generation before first baseline");
                var current = new ProbePeer(true); admitted.Add(current);
                Check(await actor.AttachAsync(current, claims, CancellationToken.None) && current.Admitted,
                    "Rejected legacy peer consumed a reusable signed admission ticket");
                var baseline = current.Messages.First(m => m.Baseline is not null);
                Check(baseline.SessionGeneration == 1 && baseline.Baseline.VirusCapacityPolicy == 1 &&
                    !baseline.Baseline.IndependentControls, "Capacity negotiation depends on controls or consumed a generation");
            }
        }
        finally { foreach (var peer in admitted) peer.Dispose(); }
    }

    private static async Task CheckTransportAdmission(bool udp)
    {
        await using var f = await Fixture.Create(udp, VirusCapacityPolicy.ExpandBlocks64V1);
        string player = f.Ticket(false); await f.RejectConnection(player);
        using var owner = await f.Connect(ticket: player);
        Check(owner.Scene.SessionGeneration == 1 && owner.VirusCapacityV1Enabled && owner.Scene.Viruses.Length == 64,
            "First 64-slot V1 room did not negotiate before admission");
        string watch = f.Ticket(true); await f.RejectConnection(watch);
        using var spectator = await f.Connect(watch: true, ticket: watch, independent: false);
        Check(spectator.Scene.SessionGeneration == 1 && spectator.VirusCapacityV1Enabled && spectator.Scene.ControlledSlot == -1 &&
            !spectator.IndependentControlsEnabled, "Spectator capacity capability was tied to independent controls");
        Console.WriteLine($"VIRUS_CAPACITY_ADMISSION PASS transport={f.Transport} initial_storage64 rejected_old_player_watch unused_ticket_generation");
    }

    private static async Task CheckSparseTransport(bool udp)
    {
        await using var f = await Fixture.Create(udp, VirusCapacityPolicy.ExpandBlocks64V1, sparse: true);
        using var owner = await f.Connect();
        using var spectator = await f.Connect(watch: true);
        Check(spectator.Scene.Viruses.Length == 64 && spectator.Scene.VirusActive.All(v => !v), "Off-screen high slots leaked into first AOI");
        spectator.SetCameraView(180, 180, 225, 225);
        await f.Until(spectator, () => spectator.Scene.Viruses.Length == 10000 && spectator.Scene.VirusActive[64] &&
            spectator.Scene.VirusActive[128] && spectator.Scene.VirusActive[9999], "sparse high-slot AOI delta");
        uint life = spectator.Scene.VirusLifeGeneration(9999), state = spectator.Scene.StateId;
        float x = spectator.Scene.Viruses[9999].X;
        await f.Until(spectator, () => spectator.Scene.StateId > state && spectator.Scene.Viruses[9999].X > x, "high-slot authority motion");
        spectator.SetCameraView(120, 120, 130, 130);
        await f.Until(spectator, () => !spectator.Scene.VirusActive[9999], "high-slot hidden AOI removal");
        Check(spectator.Scene.Viruses.Length == 10000, "AOI hiding shrank retained client slot storage");
        spectator.SetCameraView(180, 180, 225, 225);
        await f.Until(spectator, () => spectator.Scene.VirusActive[9999], "high-slot AOI reentry");
        Check(spectator.Scene.VirusLifeGeneration(9999) == life && spectator.Scene.Config.VirusCapacity == VirusCapacityPolicy.ExpandBlocks64V1,
            "AOI reentry changed authoritative life or capacity policy");
        Console.WriteLine($"VIRUS_CAPACITY_SPARSE PASS transport={f.Transport} delta_growth64_to10000 visible65_129_10000 motion_hide_reenter");
    }

    private static async Task CheckTransportPolicyRejection(bool udp)
    {
        await using var f = await Fixture.Create(udp, VirusCapacityPolicy.ExpandBlocks64V1);
        foreach (uint policy in new uint[] { 0, 2 })
        {
            using var client = await f.Connect();
            var before = new SceneImage(client.Scene);
            var invalid = Baseline(policy, Virus(10000));
            invalid.RoomId = f.Room; invalid.SessionGeneration = client.Scene.SessionGeneration;
            invalid.SubscriptionGeneration = client.Scene.SubscriptionGeneration;
            invalid.BaselineId = client.Scene.BaselineId + 1;
            invalid.Baseline.IndependentControls = client.IndependentControlsEnabled;
            invalid.Baseline.NativeSteering = client.NativeSteeringEnabled;
            f.Inject(client, invalid);
            var timer = Stopwatch.StartNew();
            while (client.Failure is null)
            {
                client.Pump();
                if (timer.Elapsed > TimeSpan.FromSeconds(3)) throw new TimeoutException(f.Transport + " accepted capacity policy switch");
                await Task.Delay(2);
            }
            before.Unchanged(f.Transport + " pump policy rejection");
            Check(client.VirusCapacityV1Enabled, "Failed capability negotiation changed the committed client policy");
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ILoggerFactory logs = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Error));
        private readonly CancellationTokenSource stop = new(TimeSpan.FromSeconds(30));
        private readonly string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        private readonly ConcurrentQueue<Exception> errors = new();
        private readonly ConcurrentQueue<Peer> peers = new();
        private RoomRegistry registry = null!;
        private UdpRoomHost? host;
        private WebApplication? web;
        private string endpoint = "";
        public readonly string Room = "CAPACITY-" + Guid.NewGuid().ToString("N");
        public RoomActor Actor = null!;
        public string Transport => host is null ? "WS" : "UDP";

        public static async Task<Fixture> Create(bool udp, VirusCapacityPolicy policy, bool sparse = false)
        {
            var f = new Fixture();
            try
            {
                var cp = Source(policy).CaptureCheckpoint(); cp.Tick = 100;
                cp.Bodies[0].Position = cp.Bodies[0].Previous = new V2(125, 125);
                cp.Bodies[0].Velocity = cp.Bodies[0].LastVelocity = default;
                cp.Phase = (int)(sparse ? MatchPhase.Playing : MatchPhase.Paused);
                if (sparse)
                {
                    Resize(cp, 10000); int generation = cp.WorldEntityGeneration;
                    foreach (int slot in new[] { 64, 128, 9999 })
                    {
                        cp.VirusActive[slot] = true; cp.VirusMass[slot] = 107; cp.VirusGenerations[slot] = ++generation;
                        cp.Viruses[slot] = cp.VirusPrevious[slot] = new V2(200 + generation % 3, 200);
                        cp.VirusVelocity[slot] = new V2(5, 0);
                    }
                    cp.WorldEntityGeneration = generation;
                }
                f.Actor = new RoomActor(Spec(f.Room, policy), f.logs.CreateLogger("capacity-actor"),
                    checkpoint: cp, admission: new RoomAdmissionCheckpoint());
                f.registry = new RoomRegistry(f.logs);
                var rooms = (ConcurrentDictionary<string, RoomActor>)typeof(RoomRegistry).GetField("rooms", Private)!.GetValue(f.registry)!;
                Check(rooms.TryAdd(f.Room, f.Actor), "Capacity fixture registry insertion failed");
                if (udp)
                {
                    f.host = new UdpRoomHost(0, f.registry, new Admission(f.key), f.logs.CreateLogger("capacity-udp"), bindAddress: IPAddress.Loopback);
                    f.endpoint = "udp://127.0.0.1:" + f.host.Port;
                }
                else
                {
                    var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
                    builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
                    f.web = builder.Build(); f.web.UseWebSockets(); f.web.Run(f.ServeWebSocket);
                    await f.web.StartAsync(f.stop.Token);
                    f.endpoint = new UriBuilder(f.web.Urls.Single()) { Scheme = "ws", Path = "/capacity" }.Uri.AbsoluteUri;
                }
                return f;
            }
            catch { await f.DisposeAsync(); throw; }
        }

        public string Ticket(bool watch)
        {
            static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string payload = B64(JsonSerializer.SerializeToUtf8Bytes(Claims(Room, Guid.NewGuid().ToString("N"), watch), Json));
            return payload + "." + B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(payload)));
        }

        public async Task<RoomConnection> Connect(bool capable = true, bool watch = false, string? ticket = null, bool independent = true)
        {
            var client = new RoomConnection { VirusCapacityV1 = capable, IndependentControls = independent,
                NativeSteering = false, OwnedPrediction = false, RoomVoice = false, SocialNotices = false };
            try
            {
                await client.ConnectAsync(endpoint, ticket ?? Ticket(watch), Room, 1, stop.Token);
                await Until(client, () => client.Scene.Ready && client.BaselineCommits > 0, "first baseline");
                return client;
            }
            catch { client.Dispose(); throw; }
        }

        public async Task RejectConnection(string ticket)
        {
            int used = Count(Actor, "usedTickets"), generations = Count(Actor, "generations");
            using var client = new RoomConnection { VirusCapacityV1 = false, RoomVoice = false };
            using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
            try
            {
                await client.ConnectAsync(endpoint, ticket, Room, 1, deadline.Token);
                var timer = Stopwatch.StartNew();
                while (timer.Elapsed < TimeSpan.FromMilliseconds(700) && client.Failure is null)
                { client.Pump(); await Task.Delay(2, stop.Token); }
            }
            catch (Exception e) when (e is OperationCanceledException or TimeoutException or WebSocketException or IOException) { }
            Check(!client.Scene.Ready && Count(Actor, "usedTickets") == used && Count(Actor, "generations") == generations,
                Transport + " legacy handshake received state or consumed admission authority");
        }

        public void Inject(RoomConnection client, Envelope message)
        {
            var sessions = (IDictionary)typeof(RoomActor).GetField("sessions", Private)!.GetValue(Actor)!;
            var session = sessions.Values.Cast<object>().Single(value =>
                (uint)value.GetType().GetField("Generation")!.GetValue(value)! == client.Scene.SessionGeneration);
            var peer = (IRoomPeer)session.GetType().GetField("Peer")!.GetValue(session)!;
            Check(peer.Send(message.ToByteArray()), "Failed to inject malformed capacity message over " + Transport);
        }

        private async Task ServeWebSocket(Microsoft.AspNetCore.Http.HttpContext context)
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var peer = new Peer(socket); peers.Enqueue(peer); var sending = peer.RunSendAsync();
            try
            {
                byte[]? bytes = await peer.ReceiveAsync(stop.Token); Check(bytes is not null, "Missing capacity WS hello");
                var hello = Envelope.Parser.ParseFrom(bytes!);
                Check(hello.Hello is not null && hello.RoomId == Room && hello.RoomGeneration == 1, "Invalid capacity WS hello");
                var h = hello.Hello!;
                peer.SupportsCompactDeltas = h.CompactDeltas; peer.SupportsIndependentControls = h.IndependentControls;
                peer.SupportsPhysicsPolicies = h.PhysicsPolicies; peer.SupportsVirusCapacityV1 = h.VirusCapacityV1;
                peer.SupportsSpectatorCamera = h.SpectatorCamera && h.IndependentControls;
                if (!await Actor.AttachAsync(peer, new Admission(key).Verify(h.Ticket), stop.Token)) return;
                while (!peer.Lifetime.IsCancellationRequested)
                {
                    bytes = await peer.ReceiveAsync(stop.Token); if (bytes is null) break;
                    Check(Actor.Receive(peer.Id, Envelope.Parser.ParseFrom(bytes)), "Capacity WS ingress queue full");
                }
            }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException or ObjectDisposedException) { }
            catch (Exception e) { errors.Enqueue(e); }
            finally { Actor.Leave(peer.Id); peer.Stop("fixture_complete"); await sending; }
        }

        public async Task Until(RoomConnection client, Func<bool> done, string label)
        {
            var timer = Stopwatch.StartNew();
            while (!done())
            {
                client.Pump(); Check(client.Failure is null, Transport + " " + label + ": " + client.Failure);
                var sender = (Task?)typeof(RoomConnection).GetField("sender", Private)!.GetValue(client);
                if (sender is { IsFaulted: true }) throw new InvalidOperationException(Transport + " client sender failed during " + label, sender.Exception);
                if (errors.TryDequeue(out var error)) throw error;
                Check(!Actor.IsFaulted, Transport + " actor fault during " + label);
                if (timer.Elapsed > TimeSpan.FromSeconds(6)) throw new TimeoutException("Capacity " + Transport + ": " + label);
                await Task.Delay(2, stop.Token);
            }
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel(); foreach (var peer in peers) peer.Stop("fixture_complete");
            if (host is not null) await host.DisposeAsync();
            if (web is not null) { await web.StopAsync(); await web.DisposeAsync(); }
            if (registry is not null) await registry.DisposeAsync(); else if (Actor is not null) await Actor.DisposeAsync();
            foreach (var peer in peers) peer.Lifetime.Dispose(); logs.Dispose(); stop.Dispose();
        }
    }
}
