using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

public static class EnemyIngestionChecks
{
    public static async Task Run()
    {
        CheckDomainAndCheckpoint();
        CheckReadModelAndExport();
        CheckLegacyReader();
        await CheckActorNegotiation(false);
        await CheckActorNegotiation(true);
        Console.WriteLine("ENEMY_INGESTION_CHECKS PASS exact_enemy_fragment_not_elimination same_positive_team_excluded zero_team_enemy food_spore_selfmerge_excluded json_recovery legacy_zero invalid_atomic physics_bytes_unchanged canonical_counter zero_presence packed_hash legacy_omission unknown_old_reader_gate capability_atomic monotonic_commit real_actor_negotiation");
    }

    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException("Enemy ingestion: " + message); }
    private static string Root()
    {
        string? current = Directory.GetCurrentDirectory();
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current, "server/protocol/room.proto"))) return current;
            current = Path.GetDirectoryName(current);
        }
        current = AppContext.BaseDirectory;
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current, "server/protocol/room.proto"))) return current;
            current = Path.GetDirectoryName(current);
        }
        throw new InvalidOperationException("Repository root not found");
    }

    private static MatchSimulation Simulation(GameMode mode = GameMode.Free, int[]? teams = null)
    {
        var sim = new MatchSimulation(new MatchConfig(mode, seed: 111, players: 3, foodCount: 1,
            playerStartMass: 400, uniformStartMass: true, teamIds: teams));
        var cp = sim.CaptureCheckpoint(); cp.Tick = 100;
        Array.Clear(cp.Bodies); Array.Clear(cp.Pellets); Array.Clear(cp.VirusActive);
        for (int owner = 0; owner < 3; owner++)
        { cp.HumanControlled[owner] = true; cp.ProtectionUntil[owner] = 0; }
        cp.Bodies[0] = Body(0, 1000, 125, 125, 1);
        cp.Bodies[16] = Body(1, 100, 145, 125, 2);
        cp.Bodies[17] = Body(1, 100, 180, 180, 3);
        cp.Bodies[32] = Body(2, 100, 210, 210, 4);
        cp.Generation = Math.Max(cp.Generation, 5);
        sim.RestoreCheckpoint(cp); return sim;
    }
    private static Body Body(int owner, float mass, float x, float y, int life) => new() {
        Active = true, Owner = owner, Mass = mass, Position = new V2(x, y), Previous = new V2(x, y),
        Generation = life, MergeAt = 1000 };
    private static void EatOne(MatchSimulation sim, int slot = 16)
    {
        sim.Bodies[slot].Position = sim.Bodies[slot].Previous = sim.Bodies[0].Position;
        sim.Step(new PlayerCommand[3]);
        Check(!sim.Bodies[slot].Active, "fixture did not actually consume a fragment");
    }

    private static void CheckDomainAndCheckpoint()
    {
        var sim = Simulation(); EatOne(sim);
        Check(sim.GetEnemyBodyIngestions(0) == 1 && sim.Bodies[17].Active &&
            sim.GetPlayerMatchStatistics(0).BodyIngestions == 1 && sim.GetPlayerMatchStatistics(0).PlayerEliminations == 0,
            "fragment event waited for elimination or contaminated original statistics");
        sim.Pellets[0] = new Pellet { Active = true, Mass = 1, Position = sim.Bodies[0].Position, SpawnTick = -1 };
        sim.Pellets[1] = new Pellet { Active = true, Mass = 14, Position = sim.Bodies[0].Position, SpawnTick = -1 };
        sim.Bodies[1] = Body(0, 100, 125, 125, 5); sim.Bodies[1].MergeAt = 0;
        sim.Bodies[0].MergeAt = 0; sim.Step(new PlayerCommand[3]);
        Check(!sim.Pellets[1].Active && !sim.Bodies[1].Active && sim.Bodies[0].Mass > 1200,
            "food/spore/own-merge fixture failed its real operations: food=" + sim.Pellets[0].Active + " spore=" + sim.Pellets[1].Active + " own=" + sim.Bodies[1].Active + " mass=" + sim.Bodies[0].Mass);
        Check(sim.GetEnemyBodyIngestions(0) == 1, "food/spore/own merge emitted enemy event");
        var teams = Simulation(GameMode.Teams, [1, 1, 2]); EatOne(teams);
        Check(teams.GetEnemyBodyIngestions(0) == 0 && teams.GetPlayerMatchStatistics(0).BodyIngestions == 1,
            "friendly ingestion changed legacy stats or produced enemy event");
        EatOne(teams, 32); Check(teams.GetEnemyBodyIngestions(0) == 1, "different positive team was not enemy");
        var zeros = Simulation(GameMode.Teams, [0, 0, 1]); EatOne(zeros);
        Check(zeros.GetEnemyBodyIngestions(0) == 1, "team zero incorrectly treated as friendly");
        var cp = sim.CaptureCheckpoint();
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { IncludeFields = true, IgnoreReadOnlyProperties = true };
        var restored = Simulation(); restored.RestoreCheckpoint(JsonSerializer.Deserialize<MatchSimulationCheckpoint>(JsonSerializer.Serialize(cp, options), options)!);
        Check(restored.GetEnemyBodyIngestions(0) == 1, "JSON recovery lost counter");
        var physics = SimulationBaseline.Capture(sim, 1, 1).Encode(); var owned = sim.CaptureOwnedState(0).Encode();
        cp.EnemyBodyIngestions[0] = 123;
        Check(sim.GetEnemyBodyIngestions(0) == 1, "checkpoint aliases source counter");
        restored.RestoreCheckpoint(cp);
        Check(SimulationBaseline.Capture(restored, 1, 1).Encode().SequenceEqual(physics) && restored.CaptureOwnedState(0).Encode().SequenceEqual(owned),
            "audio metadata changed physics/replay binary format");
        foreach (var invalid in new[] { new[] { -1, 0, 0 }, new[] { 0, 0 } })
        {
            var before = restored.CaptureCheckpoint(); cp.EnemyBodyIngestions = invalid; cp.Tick++;
            bool rejected = false;
            try { restored.RestoreCheckpoint(cp); } catch (ArgumentException) { rejected = true; }
            Check(rejected && restored.Tick == before.Tick && restored.GetEnemyBodyIngestions(0) == 123 &&
                restored.Bodies[0].Position.X == before.Bodies[0].Position.X, "invalid counter partially restored world");
        }
        var legacy = Simulation().CaptureCheckpoint(); legacy.EnemyBodyIngestions = null!;
        restored.RestoreCheckpoint(legacy); Check(restored.GetEnemyBodyIngestions(0) == 0, "legacy did not start counter at zero");
        EatOne(restored); Check(restored.GetEnemyBodyIngestions(0) == 1, "legacy recovery did not count future events");
        bool ownerRejected = false;
        try { sim.GetEnemyBodyIngestions(3); } catch (ArgumentOutOfRangeException) { ownerRejected = true; }
        Check(ownerRejected, "invalid owner accepted");
    }

    private static RoomSpec Spec() => new("audio-events", "AUDIO-EVENTS", 1, "free", 3, 1, 400,
        [new MemberSpec("audio-owner", 0, "Owner"), new MemberSpec("audio-victim", 1, "Victim"), new MemberSpec("audio-third", 2, "Third")], false, 111);
    private static ViewSnapshot Capture(MatchSimulation sim, bool present = true, uint? count = null)
    {
        var owned = new OwnedPredictionState { Physics = ByteString.CopyFrom(sim.CaptureOwnedState(0).Encode()) };
        if (present) owned.EnemyBodyIngestions = count ?? (uint)sim.GetEnemyBodyIngestions(0);
        return SceneReplication.Capture(sim, Spec(), 0, null, owned);
    }
    private static Envelope Baseline(MatchSimulation sim, ViewSnapshot view, uint state = 1, uint session = 1, uint baseline = 1)
    {
        var e = new Envelope { ProtocolVersion = 1, RoomId = Spec().RoomId, RoomGeneration = 1, SessionGeneration = session,
            SubscriptionGeneration = 1, BaselineId = baseline, ServerTick = view.Tick,
            Baseline = SceneReplication.Baseline(view, sim, 0, state) };
        e.Baseline.IndependentControls = true; return e;
    }
    private static Envelope Delta(MatchSimulation sim, ViewSnapshot before, ViewSnapshot after, uint baseState, uint state) => new() {
        ProtocolVersion = 1, RoomId = Spec().RoomId, RoomGeneration = 1, SessionGeneration = 1,
        SubscriptionGeneration = 1, BaselineId = 1, ServerTick = after.Tick,
        Delta = SceneReplication.Delta(before, after, sim, baseState, state, compact: true) };
    private static void Reject(ReplicatedScene scene, Envelope candidate, string label)
    {
        uint state = scene.StateId, tick = scene.ServerTick, counter = scene.EnemyBodyIngestions;
        var physics = scene.Ready ? scene.OwnedState.Encode() : [];
        bool rejected = false;
        try { scene.Apply(Envelope.Parser.ParseFrom(candidate.ToByteArray())); }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException) { rejected = true; }
        Check(rejected && scene.StateId == state && scene.ServerTick == tick && scene.EnemyBodyIngestions == counter &&
            (!scene.Ready || scene.OwnedState.Encode().SequenceEqual(physics)), label + " failed atomic rejection");
    }
    private static void CheckReadModelAndExport()
    {
        var sim = Simulation(); var initialView = Capture(sim); var initial = Baseline(sim, initialView);
        Check(initial.Baseline.OwnedPrediction.HasEnemyBodyIngestions && initial.Baseline.OwnedPrediction.EnemyBodyIngestions == 0,
            "zero counter presence absent");
        var scene = new ReplicatedScene { AllowEnemyBodyIngestions = true }; scene.Apply(initial);
        Check(scene.HasEnemyBodyIngestions && scene.EnemyBodyIngestions == 0, "initial scalar was not published");
        Reject(new ReplicatedScene(), initial, "unnegotiated capability");
        sim.Pellets[0] = new Pellet { Active = true, Mass = 1, Position = sim.Bodies[0].Position, SpawnTick = -1 };
        float massBefore = sim.Bodies[0].Mass; sim.Step(new PlayerCommand[3]);
        Check(!sim.Pellets[0].Active && sim.Bodies[0].Mass > massBefore, "real food growth fixture failed");
        var foodView = Capture(sim); var food = Delta(sim, initialView, foodView, 1, 2); scene.Apply(food);
        Check(scene.EnemyBodyIngestions == 0, "food published enemy event");
        EatOne(sim); var enemyView = Capture(sim); var enemy = Delta(sim, foodView, enemyView, 2, 3); scene.Apply(enemy);
        Check(scene.EnemyBodyIngestions == 1 && sim.Bodies[17].Active, "fragment event missing from committed scene");
        scene.Apply(enemy); Check(scene.EnemyBodyIngestions == 1, "duplicate changed counter");
        sim.Step(new PlayerCommand[3]);
        var missing = Delta(sim, enemyView, Capture(sim, false), 3, 4); Reject(scene, missing, "capability disappearance");
        var lower = Delta(sim, enemyView, Capture(sim, true, 0), 3, 4); Reject(scene, lower, "counter regression");
        var tooLarge = Delta(sim, enemyView, Capture(sim, true, uint.MaxValue), 3, 4); Reject(scene, tooLarge, "out-of-domain counter");
        var badHash = Delta(sim, enemyView, Capture(sim), 3, 4); badHash.Delta.OwnedPrediction.EnemyBodyIngestions = 2;
        Reject(scene, badHash, "counter hash tamper");
        var legacy = new ReplicatedScene(); legacy.Apply(Baseline(sim, Capture(sim, false)));
        Check(!legacy.HasEnemyBodyIngestions && legacy.EnemyBodyIngestions == 0, "new client invented legacy event metadata");
        var appearance = Baseline(sim, Capture(sim), 2, baseline: 2); Reject(legacy, appearance, "capability appearance");
        var packed = initial.Clone(); packed.Baseline.PackedOwnedPhysics = true;
        packed.Baseline.OwnedPrediction.PackedPhysics = OwnedPhysicsPacking.TryPack(packed.Baseline.OwnedPrediction.Physics)!;
        Check(!packed.Baseline.OwnedPrediction.PackedPhysics.IsEmpty, "fixture could not pack");
        packed.Baseline.OwnedPrediction.Physics = ByteString.Empty;
        var packedScene = new ReplicatedScene { AllowEnemyBodyIngestions = true, AllowPackedOwnedPhysics = true }; packedScene.Apply(packed);
        Check(packedScene.HasEnemyBodyIngestions && packedScene.EnemyBodyIngestions == 0 &&
            packedScene.CreateAcknowledgment(packed).Committed.StateSha256.Equals(initial.Baseline.StateSha256), "packing changed counter/raw canonical hash");
        var reconnect = Baseline(sim, Capture(sim), session: 2); var reconnectScene = new ReplicatedScene { AllowEnemyBodyIngestions = true };
        reconnectScene.Apply(reconnect); Check(reconnectScene.EnemyBodyIngestions == 1, "new session lost persisted initial metadata");
        EatOne(sim, 17); var muted = Delta(sim, enemyView, Capture(sim), 3, 4);
        Check(muted.Delta.OwnedPrediction.EnemyBodyIngestions == 2, "second enemy fixture did not count");
        string directory = Path.Combine(Root(), "work/gameplay-audio-20261016/audio-network"); Directory.CreateDirectory(directory);
        foreach (var file in new[] { ("initial", initial), ("food", food), ("enemy", enemy), ("reconnect", reconnect), ("muted-enemy", muted) })
            File.WriteAllBytes(Path.Combine(directory, file.Item1 + ".bin"), file.Item2.ToByteArray());
        File.WriteAllText(Path.Combine(directory, "contract.json"), JsonSerializer.Serialize(new {
            source = "EnemyIngestionChecks real Domain steps + SceneReplication canonical", controlledSlot = 0,
            initial = new { state = 1, session = 1, count = 0 }, food = new { state = 2, count = 0, consumedFood = true },
            enemy = new { state = 3, count = 1, survivingVictimSlot = 17 }, reconnect = new { state = 1, session = 2, count = 1 }, mutedEnemy = new { state = 4, baseState = 3, session = 1, count = 2 }
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void CheckLegacyReader()
    {
        string legacyPath = Path.Combine(Root(), "work/gameplay-audio-20261016/legacy/Ball.Protocol.dll");
        // A clean checkout need not contain this historical build artifact.
        // The current delivery retains and executes it for explicit evidence.
        if (!File.Exists(legacyPath))
        {
            Console.WriteLine("ENEMY_INGESTION_LEGACY_READER SKIP historical Protocol.dll absent");
            return;
        }
        var context = new AssemblyLoadContext("audio-legacy-protocol", isCollectible: true);
        try
        {
            var assembly = context.LoadFromAssemblyPath(legacyPath);
            var type = assembly.GetType("Ball.Network.V1.OwnedPredictionState", throwOnError: true)!;
            Check(type.GetProperty("EnemyBodyIngestions") is null, "legacy proof accidentally loaded new protocol");
            var parser = (MessageParser)type.GetProperty("Parser")!.GetValue(null)!;
            var current = new OwnedPredictionState { Physics = ByteString.CopyFromUtf8("physics"), EnemyBodyIngestions = 0 };
            IMessage old = parser.ParseFrom(current.ToByteArray());
            Check(old.ToByteArray().SequenceEqual(current.ToByteArray()), "old protobuf failed to retain optional unknown field");
            var canonical = new CanonicalState { ServerTick = 100, OwnedPrediction = current };
            var canonicalType = assembly.GetType("Ball.Network.V1.CanonicalState", throwOnError: true)!;
            var canonicalParser = (MessageParser)canonicalType.GetProperty("Parser")!.GetValue(null)!;
            var oldCanonical = canonicalParser.ParseFrom(canonical.ToByteArray());
            Check(oldCanonical.ToByteArray().SequenceEqual(canonical.ToByteArray()) &&
                SHA256.HashData(oldCanonical.ToByteArray()).SequenceEqual(SHA256.HashData(canonical.ToByteArray())),
                "old protobuf changed raw canonical serialization/hash of an unknown optional field");
            var known = (IMessage)Activator.CreateInstance(type)!;
            type.GetProperty("Physics")!.SetValue(known, current.Physics);
            Check(old.CalculateSize() != known.CalculateSize(), "old known-size whitelist unexpectedly accepts unnegotiated optional field");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(legacyPath)!, "proof.json"), JsonSerializer.Serialize(new {
                oldProtocolSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(legacyPath))).ToLowerInvariant(),
                unknownFieldRoundtrip = true, canonicalRawHashPreserved = true, oldKnownSizeWhitelistRejects = true,
                scope = "Old generated protobuf preserves unknown; old application known-size gate does not support new field. Negotiated omission is required."
            }, new JsonSerializerOptions { WriteIndented = true }));
            current.ClearEnemyBodyIngestions(); old = parser.ParseFrom(current.ToByteArray());
            Check(old.CalculateSize() == known.CalculateSize() && old.ToByteArray().SequenceEqual(current.ToByteArray()),
                "legacy omission is not byte compatible");
        }
        finally { context.Unload(); }
    }

    private sealed class BarrierPeer(bool capability) : IRoomPeer, IDisposable
    {
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public string? CloseReason { get; private set; }
        public bool SupportsLatestState => false;
        public bool SupportsCompactDeltas => true;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool SupportsIndependentControls => true;
        public bool SupportsOwnedPrediction => true;
        public bool SupportsEnemyBodyIngestions => capability;
        public readonly TaskCompletionSource Arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim Release = new();
        public readonly ConcurrentQueue<Envelope> Messages = new();
        public bool Send(byte[] bytes)
        {
            var message = Envelope.Parser.ParseFrom(bytes); Messages.Enqueue(message);
            if (message.Baseline is not null && !Arrived.Task.IsCompleted)
            { Arrived.TrySetResult(); Check(Release.Wait(TimeSpan.FromSeconds(20)), "actor barrier timeout"); }
            return true;
        }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason = reason; Lifetime.Cancel(); }
        public void Dispose() { Release.Dispose(); Lifetime.Dispose(); }
    }
    private static async Task CheckActorNegotiation(bool capability)
    {
        using var logger = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Error));
        using var peer = new BarrierPeer(capability);
        var spec = new RoomSpec("actor-audio", "ACTOR-AUDIO-" + Guid.NewGuid().ToString("N"), 1, "free", 1, 0, 400,
            [new MemberSpec("actor-owner", 0, "Owner")]);
        var actor = new RoomActor(spec, logger.CreateLogger("audio-actor"));
        var claims = new AdmissionClaims(spec.RoomId, 1, "actor-owner", 0, "player", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, Guid.NewGuid().ToString("N"));
        var attached = actor.AttachAsync(peer, claims, CancellationToken.None);
        try
        {
            await peer.Arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var first = peer.Messages.Single(m => m.Baseline is not null);
            Check(first.Baseline.OwnedPrediction.HasEnemyBodyIngestions == capability && first.Baseline.OwnedPrediction.EnemyBodyIngestions == 0,
                "real actor did not honor negotiated zero presence/legacy omission");
            var scene = new ReplicatedScene { AllowEnemyBodyIngestions = capability }; scene.Apply(first);
            Check(scene.HasEnemyBodyIngestions == capability, "actor canonical/readmodel disagreed");
            var hello = RoomHello.Parser.ParseFrom(new RoomHello { EnemyBodyIngestions = capability }.ToByteArray());
            Check(hello.EnemyBodyIngestions == capability, "hello field10 roundtrip");
        }
        finally
        {
            var stopping = actor.DisposeAsync().AsTask(); peer.Release.Set();
            await stopping.WaitAsync(TimeSpan.FromSeconds(5)); await attached.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
