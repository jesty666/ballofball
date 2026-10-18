using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// The actor-only encoding cache is intentionally internal. Public captures keep
// their original mutable-input semantics; reflection exercises the real actor
// entry without exposing a new public "immutable world" promise to callers.
internal static class SceneCanonicalEncodingChecks
{
    private static readonly Type EncodingType = typeof(SceneReplication).Assembly.GetType("Ball.RoomServer.SceneCanonicalEncoding", true)!;
    private static readonly MethodInfo PrepareMethod = EncodingType.GetMethod("Prepare", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo CaptureMethod = typeof(SceneReplication).GetMethod("CapturePrepared", BindingFlags.Static | BindingFlags.NonPublic)!;
    private static int checks, captures, actualBirths;
    private static object Encoder() => Activator.CreateInstance(EncodingType, true)!;
    private static void Check(bool value, string message)
    { checks++; if (!value) throw new InvalidOperationException("Canonical world encoding: " + message); }
    private static object? Invoke(MethodInfo method, object? target, params object?[] arguments)
    {
        try { return method.Invoke(target, arguments); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }
    private static void Prepare(object encoder, WorldSnapshot world) => Invoke(PrepareMethod, encoder, world);
    private static ViewSnapshot Fast(object encoder, SceneCaptureWorkspace workspace, WorldSnapshot world, int owner,
        ViewRect? last = null, OwnedPredictionState? owned = null, ViewRect? camera = null)
        => (ViewSnapshot)Invoke(CaptureMethod, null, world, owner, last, owned, camera, workspace, encoder)!;
    private static ViewRect Full() => new() { MaxX = 250 * 1024, MaxY = 250 * 1024 };
    private static ViewRect Small() => new() { MinX = 116 * 1024, MinY = 112 * 1024, MaxX = 124 * 1024, MaxY = 120 * 1024 };
    private static byte[] Canonical(ViewSnapshot view)
    {
        var message = new CanonicalState { ServerTick = view.Tick, ObservedSlot = view.ObservedSlot,
            View = view.View, OwnedPrediction = view.OwnedPrediction };
        message.Entities.Add(view.OrderedEntities); message.Players.Add(view.Players);
        return message.ToByteArray();
    }
    private static void Equal(ViewSnapshot expected, ViewSnapshot actual)
    {
        captures++;
        byte[] generated = Canonical(actual);
        Check(expected.Hash.Equals(actual.Hash) && actual.Hash.Span.SequenceEqual(SHA256.HashData(generated)),
            "Prepared SHA differs from independent generated CanonicalState bytes");
        Check(Canonical(expected).AsSpan().SequenceEqual(generated), "Projected records/view/owned bytes changed");
    }
    private static ActionBirthState Journal(MatchSimulation simulation, int owner)
    {
        var trace = simulation.CaptureActionTrace(owner);
        var state = new ActionBirthState { SpawnVersion = (uint)simulation.SpawnVersions[owner], ReceiptFloor = 1,
            FeedStreamSeq = 1, FeedHeld = true, NextEmissionOrdinal = (uint)simulation.Tick + 2 };
        for (int i = 0; i < trace.AttemptCount; i++)
        {
            var attempt = trace.Attempt(i); bool split = attempt.Kind == SimulationBirthKind.Split;
            if (!split && !attempt.FeedPulseOpened) continue;
            var receipt = new ActionBirthReceipt { ReceiptSeq = ++state.ReceiptTip,
                Kind = split ? ActionBirthKind.Split : ActionBirthKind.Feed,
                Disposition = attempt.BirthCount == 0 ? ActionDisposition.NoBirth : ActionDisposition.Executed,
                AppliedTick = (uint)attempt.AppliedTick, SpawnVersion = (uint)attempt.SpawnVersion,
                ActionClockMillis = (ulong)attempt.ActionClockMilliseconds,
                SplitActionSeq = split ? attempt.Source.SplitActionSequence : 0,
                FeedStreamSeq = split ? 0 : attempt.Source.FeedStreamSequence,
                EmissionOrdinal = split ? 0 : attempt.Source.FeedEmissionOrdinal };
            for (int n = 0; n < attempt.BirthCount; n++)
            {
                var birth = trace.Birth(attempt.FirstBirthIndex + n); actualBirths++;
                receipt.Births.Add(new ActionBirthMapping { ParentSlot = (uint)birth.ParentAbsoluteSlot,
                    ParentLifeGeneration = (uint)birth.ParentLifeGeneration,
                    ChildEntityId = ((split ? 1UL : 2UL) << 32) | (uint)(birth.ChildAbsoluteSlot + 1),
                    ChildLifeGeneration = (uint)birth.ChildLifeGeneration, PostStepAlive = birth.PostStepAlive });
            }
            state.Receipts.Add(receipt);
        }
        return state;
    }
    public static void Run()
    {
        checks = captures = actualBirths = 0;
        foreach (GameMode mode in new[] { GameMode.Free, GameMode.Teams }) Evolution(mode);
        Boundaries(); IsolationAndMutablePublicInputs();
        Check(actualBirths > 0, "Real Domain journal fixture produced no births");
        Console.WriteLine($"SCENE_CANONICAL_ENCODING_CHECKS PASS checks={checks} captures={captures} actual_journal_births={actualBirths} " +
            "generated_canonical_sha baseline_delta_bytes owned_journal_counter camera_empty_full tick_slot_varints nested_unknowns " +
            "same_tick_sessions cross_world_cache retained_snapshot public_mutable_inputs error_recovery scope=functional_not_capacity");
    }
    private static void Evolution(GameMode mode)
    {
        int players = mode == GameMode.Free ? 60 : 40;
        var simulation = new MatchSimulation(new MatchConfig(mode, players: players, foodCount: 2850,
            playerStartMass: 1380, uniformStartMass: true));
        var spec = new RoomSpec("ENCODE", "ENCODE", 1, mode == GameMode.Free ? "free" : "teams", players, 2850, 1380,
            Enumerable.Range(0, players).Select(i => new MemberSpec("encode-" + i, i, "球友🐸 " + i)).ToArray());
        var commands = new PlayerCommand[players]; var sources = new SimulationActionSource[players];
        for (int i = 0; i < players; i++) simulation.SetHumanControlled(i, true);
        object encoder = Encoder(); var workspace = new SceneCaptureWorkspace();
        var previous = new Dictionary<(int Owner, int Area, bool Owned), (ViewSnapshot Reference, ViewSnapshot Actual)>();
        ViewSnapshot? retained = null; byte[]? retainedBytes = null;
        for (int frame = 0; frame < 48; frame++)
        {
            for (int owner = 0; owner < players; owner++)
            {
                commands[owner] = new PlayerCommand { Direction = frame % 17 == 0 ? new V2() :
                    new V2((float)Math.Cos(owner + frame * .2), (float)Math.Sin(owner - frame * .1)),
                    Split = frame % 11 == 2, Feed = frame % 20 < 8, SplitRatio = .5f };
                sources[owner] = new SimulationActionSource(1, commands[owner].Split ? (uint)frame + 1 : 0, 1, (uint)frame + 1);
            }
            simulation.Step(commands, sources);
            var world = SceneReplication.CaptureWorld(simulation, spec);
            Prepare(encoder, world);
            foreach (int owner in new[] { 0, players / 2, players - 1 })
            foreach (int area in new[] { 0, 1, 2 })
            foreach (bool useOwned in new[] { false, true })
            {
                world.Views[owner] = area == 0 ? Full() : area == 1 ? Small() : null;
                ViewRect? camera = area == 2 ? Full() : null;
                OwnedPredictionState? owned = useOwned ? new OwnedPredictionState {
                    Physics = ByteString.CopyFrom(simulation.CaptureOwnedState(owner).Encode()),
                    ProcessedControlSeq = (uint)(frame * 3 + area + 1), ProcessedSplitSeq = (uint)frame,
                    ActionBirths = Journal(simulation, owner), EnemyBodyIngestions = (uint)simulation.GetEnemyBodyIngestions(owner) } : null;
                if (owned is not null && frame % 2 != 0) owned.ClearEnemyBodyIngestions();
                var expected = SceneReplication.Capture(world, owner, Small(), owned, camera);
                var current = Fast(encoder, workspace, world, owner, Small(), owned, camera);
                Equal(expected, current);
                Check(SceneReplication.Baseline(expected, simulation, owner, 1).ToByteArray().AsSpan().SequenceEqual(
                    SceneReplication.Baseline(current, simulation, owner, 1).ToByteArray()), "Baseline wire bytes changed");
                foreach (bool compact in new[] { false, true })
                {
                    var key = (owner, area, useOwned);
                    if (!previous.TryGetValue(key, out var prior)) prior = (expected, current);
                    Check(SceneReplication.Delta(prior.Reference, expected, simulation, 1, 2, compact).ToByteArray().AsSpan().SequenceEqual(
                        SceneReplication.Delta(prior.Actual, current, simulation, 1, 2, compact).ToByteArray()), "Moving delta wire bytes changed");
                }
                previous[(owner, area, useOwned)] = (expected, current);
                if (owned is not null)
                {
                    byte[] stable = Canonical(current);
                    owned.ProcessedControlSeq++; owned.ActionBirths.Receipts.Clear(); owned.EnemyBodyIngestions++;
                    Check(stable.AsSpan().SequenceEqual(Canonical(current)), "Input mutation escaped the owned clone");
                }
                if (retained is not null) Check(retainedBytes!.AsSpan().SequenceEqual(Canonical(retained)), "Later frame/cache reuse mutated an earlier view");
                retained = current; retainedBytes = Canonical(current);
            }
        }
    }
    private static void Boundaries()
    {
        object encoder = Encoder(); var workspace = new SceneCaptureWorkspace();
        foreach (uint tick in new uint[] { 0, 1, 127, 128, 16383, 16384, 2097151, 2097152, uint.MaxValue })
        foreach (bool empty in new[] { false, true })
        {
            var record = Entity.Parser.ParseFrom(new Entity { EntityId = (1UL << 32) | 1, LifeGeneration = 1,
                X = -128, Y = 16384, Mass = 128 }.ToByteArray().Concat(new byte[] { 0xa0, 0x06, 0x7b }).ToArray());
            var records = empty ? Array.Empty<WorldEntity>() : new[] { new WorldEntity(record, 0, 0, 250 * 1024, 250 * 1024) };
            var player = PlayerView.Parser.ParseFrom(new PlayerView { Slot = 1, Nickname = "中文🍓\0" }.ToByteArray()
                .Concat(new byte[] { 0xa0, 0x06, 0x7b }).ToArray());
            var views = Enumerable.Repeat<ViewRect?>(new ViewRect(), 300).ToArray();
            var world = new WorldSnapshot(tick, 250, records, empty ? [] : [player], views,
                WorldSpatialIndex.Build(records, 300, 250, SceneReplication.Scale));
            Prepare(encoder, world);
            foreach (int owner in new[] { 0, 1, 127, 128, 255, 299 })
            foreach (bool hasOwned in new[] { false, true })
            {
                var owned = hasOwned ? OwnedPredictionState.Parser.ParseFrom(new OwnedPredictionState {
                    Physics = ByteString.CopyFrom(new byte[] { 0, 128, 255 }), EnemyBodyIngestions = 0 }.ToByteArray()
                    .Concat(new byte[] { 0xa0, 0x06, 0x7b }).ToArray()) : null;
                Equal(SceneReplication.Capture(world, owner, null, owned), Fast(encoder, workspace, world, owner, null, owned));
            }
        }
    }
    private static void IsolationAndMutablePublicInputs()
    {
        var record = new Entity { EntityId = 1UL << 32 | 1, LifeGeneration = 1, Mass = 1 };
        var records = new[] { new WorldEntity(record, 0, 0, 100, 100) };
        var world = new WorldSnapshot(1, 250, records, [new PlayerView { Nickname = "原名" }], [Full()],
            WorldSpatialIndex.Build(records, 1, 250, SceneReplication.Scale));
        object encoder = Encoder(); var workspace = new SceneCaptureWorkspace(); Prepare(encoder, world);
        var retained = Fast(encoder, workspace, world, 0); byte[] original = Canonical(retained);
        var other = world with { Tick = 2 };
        bool rejected = false;
        try { Fast(encoder, workspace, other, 0); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "An unprepared different world used stale bytes");
        Prepare(encoder, other); Equal(SceneReplication.Capture(other, 0, null), Fast(encoder, workspace, other, 0));
        Check(original.AsSpan().SequenceEqual(Canonical(retained)), "Another world preparation mutated a retained view");
        // This is deliberately the public mutable-input API, never actor-owned
        // cached input. An existing workspace must still observe every mutation.
        record.Mass = 999; world.Players[0].Nickname = "新名字";
        var fresh = SceneReplication.Capture(world, 0, null);
        var reused = SceneReplication.Capture(world, 0, null, null, null, workspace);
        Equal(fresh, reused);
        Check(reused.OrderedEntities[0].Mass == 999 && reused.Players[0].Nickname == "新名字", "Public input mutation was cached");
        rejected = false;
        try { Fast(encoder, workspace, other, 0, camera: new ViewRect { MinX = 1, MaxX = 0 }); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "Prepared capture skipped camera validation");
    }
}
