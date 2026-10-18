using System.Reflection;
using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using SceneDelta = Ball.Network.V1.SceneDelta;

// Functional equivalence and allocation-structure checks, not a CPU/FPS
// benchmark. The independent reference retains the original eager dictionary,
// per-call CanonicalState and an independent dictionary delta construction. It hashes
// generated ToByteArray bytes rather than the production pooled writer.
public static class SceneCaptureAllocationChecks
{
    private static int assertions, captures;
    private static readonly PropertyInfo IndexMaterialized = typeof(ViewSnapshot).GetProperty(
        "HasMaterializedEntityIndex", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly PropertyInfo WorkspaceClear = typeof(SceneCaptureWorkspace).GetProperty(
        "IsClear", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly PropertyInfo OwnedProperty = typeof(ViewSnapshot).GetProperty(nameof(ViewSnapshot.OwnedPrediction))!;
    private static readonly PropertyInfo OrderedProperty = typeof(ViewSnapshot).GetProperty(nameof(ViewSnapshot.OrderedEntities))!;

    public static void Run()
    {
        assertions = captures = 0;
        foreach (GameMode mode in new[] { GameMode.Free, GameMode.Teams }) CheckMode(mode);
        CheckLegacyConstructorAndWith(); CheckWorkspaceIsolationAndFailure(); CheckPublicWorldOrderingAndDuplicates();
        Console.WriteLine("SCENE_CAPTURE_ALLOCATION_CHECKS PASS assertions=" + assertions + " captures=" + captures +
            " independent_eager_reference exact_canonical_baseline_compact_delta full_partial_empty owned_births_raw_packed " +
            "same_tick_owner_watermark_camera large_small_large lazy_index with_cache_reset record_equality_hashset workspace_cleanup_isolation " +
            "unsorted_public_world visible_duplicate_rejected invisible_duplicate_unchanged scope=functional_structure_not_cpu_or_allocation_rate");
    }
    private static void Check(bool value, string reason)
    { assertions++; if (!value) throw new InvalidOperationException("Scene capture allocation: " + reason); }
    private static bool Materialized(ViewSnapshot snapshot) => (bool)IndexMaterialized.GetValue(snapshot)!;
    private static void Clear(SceneCaptureWorkspace workspace) => Check((bool)WorkspaceClear.GetValue(workspace)!, "Workspace retained a message reference or lease");
    private static ViewRect Full() => new() { MaxX = 250 * 1024, MaxY = 250 * 1024 };
    private static ViewRect Small() => new() { MinX = 110 * 1024, MinY = 110 * 1024, MaxX = 120 * 1024, MaxY = 120 * 1024 };

    private sealed class Fixture
    {
        public readonly MatchSimulation Simulation;
        public readonly RoomSpec Spec;
        public Fixture(GameMode mode, int seed = 4477)
        {
            int players = mode == GameMode.Teams ? 40 : 60;
            Simulation = new MatchSimulation(new MatchConfig(mode, seed: seed, duration: 120,
                players: players, foodCount: 2850, playerStartMass: 4000, uniformStartMass: true));
            for (int owner = 0; owner < players; owner++) Simulation.SetHumanControlled(owner, true);
            var cp = Simulation.CaptureCheckpoint(); cp.Tick = 100; Array.Clear(cp.VirusActive);
            for (int owner = 0; owner < players; owner++)
            {
                var body = cp.Bodies[owner * 16];
                body.Position = body.Previous = owner == 0 ? new V2(25, 125) : new V2(200 + owner % 5 * 4, 200 + owner / 5 % 5 * 4);
                body.Velocity = body.LastVelocity = owner == 0 ? new V2(7, -0f) : default;
                body.Impulse = body.Steering = default; body.MergeAt = 1000;
                cp.Bodies[owner * 16] = body; cp.ProtectionUntil[owner] = cp.FeedAt[owner] = 0;
            }
            Simulation.RestoreCheckpoint(cp);
            // Actual shared Domain actions provide full fragment and journal
            // fields; expected geometry/bytes are never hardcoded in the test.
            for (uint step = 1; step <= 4; step++)
            {
                var commands = new PlayerCommand[players]; var sources = new SimulationActionSource[players];
                commands[0] = new PlayerCommand { Direction = new V2(1, 0), Split = true, Feed = step == 4 };
                sources[0] = new SimulationActionSource(17, step, step == 4 ? 1u : 0u, step == 4 ? 1u : 0u);
                Simulation.Step(commands, sources);
            }
            Check(Simulation.CaptureOwnedState(0).FragmentCount == 16, "Fixture did not actually split into sixteen fragments");
            var trace = Simulation.CaptureActionTrace(0);
            Check(trace.SplitAttempted && trace.FeedPulseOpened && trace.BirthCount > 0, "Fixture lacks actual split/feed action trace");
            Spec = new RoomSpec("CAPTURE-" + mode + "-" + seed, "CAPTURE", 1,
                mode == GameMode.Teams ? "teams" : "free", players, 2850, 4000,
                Enumerable.Range(0, players).Select(slot => new MemberSpec("capture-" + slot, slot, "Owner " + slot)).ToArray(), false, seed);
        }
        public OwnedPredictionState Owned(int owner, uint control)
        {
            var physics = Simulation.CaptureOwnedState(owner);
            return new OwnedPredictionState { Physics = ByteString.CopyFrom(physics.Encode()),
                ProcessedControlSeq = control, ProcessedSplitSeq = owner == 0 ? 4u : 0u, ActionBirths = Journal(owner) };
        }
        private ActionBirthState Journal(int owner)
        {
            var trace = Simulation.CaptureActionTrace(owner);
            var journal = new ActionBirthState { SpawnVersion = (uint)Simulation.SpawnVersions[owner], ReceiptFloor = 1,
                FeedStreamSeq = owner == 0 ? 1u : 0u, FeedHeld = owner == 0, NextEmissionOrdinal = owner == 0 ? 2u : 0u };
            for (int i = 0; i < trace.AttemptCount; i++)
            {
                var attempt = trace.Attempt(i); bool split = attempt.Kind == SimulationBirthKind.Split;
                if (!split && !attempt.FeedPulseOpened) continue;
                var receipt = new ActionBirthReceipt { ReceiptSeq = ++journal.ReceiptTip,
                    Kind = split ? ActionBirthKind.Split : ActionBirthKind.Feed,
                    Disposition = attempt.BirthCount == 0 ? ActionDisposition.NoBirth : ActionDisposition.Executed,
                    AppliedTick = (uint)attempt.AppliedTick, SpawnVersion = (uint)attempt.SpawnVersion,
                    ActionClockMillis = (ulong)attempt.ActionClockMilliseconds,
                    SplitActionSeq = split ? attempt.Source.SplitActionSequence : 0,
                    FeedStreamSeq = split ? 0 : attempt.Source.FeedStreamSequence,
                    EmissionOrdinal = split ? 0 : attempt.Source.FeedEmissionOrdinal };
                for (int n = 0; n < attempt.BirthCount; n++)
                {
                    var birth = trace.Birth(attempt.FirstBirthIndex + n);
                    receipt.Births.Add(new ActionBirthMapping { ParentSlot = (uint)birth.ParentAbsoluteSlot,
                        ParentLifeGeneration = (uint)birth.ParentLifeGeneration,
                        ChildEntityId = ((split ? 1UL : 2UL) << 32) | (uint)(birth.ChildAbsoluteSlot + 1),
                        ChildLifeGeneration = (uint)birth.ChildLifeGeneration, PostStepAlive = birth.PostStepAlive });
                }
                journal.Receipts.Add(receipt);
                if (!split) journal.NextEmissionOrdinal = Math.Max(journal.NextEmissionOrdinal, receipt.EmissionOrdinal + 1);
            }
            return journal;
        }
    }

    private static void CheckMode(GameMode mode)
    {
        var fixture = new Fixture(mode); var sim = fixture.Simulation;
        var workspace = new SceneCaptureWorkspace(); var world = SceneReplication.CaptureWorld(sim, fixture.Spec);
        foreach (int owner in new[] { 0, sim.Config.Players / 2, sim.Config.Players - 1 })
        foreach (bool useOwned in new[] { false, true })
        {
            ViewSnapshot? priorReference = null, priorCurrent = null;
            int large = 0, small = 0;
            // Reuse one workspace at the same tick across different owners,
            // control watermarks, camera reports, and large/small capacities.
            for (int phase = 0; phase < 3; phase++)
            {
                world.Views[owner] = phase == 1 ? Small() : Full();
                var camera = phase == 1 ? new ViewRect { MinX = 108 * 1024, MinY = 105 * 1024, MaxX = 124 * 1024, MaxY = 120 * 1024 } : null;
                var incoming = useOwned ? fixture.Owned(owner, (uint)(100 + owner + phase)) : null;
                var reference = ReferenceCapture(world, owner, priorReference?.View, incoming, camera);
                var current = SceneReplication.Capture(world, owner, priorCurrent?.View, incoming, camera, workspace);
                EqualSnapshot(reference, current); Clear(workspace);
                if (phase == 0) large = current.OrderedEntities.Length;
                if (phase == 1) small = current.OrderedEntities.Length;
                if (phase == 2) Check(current.OrderedEntities.Length == large && small < large, "large-small-large fixture did not exercise capacity reuse");
                foreach (bool compact in new[] { false, true })
                {
                    byte[] expectedBaseline = ReferenceBaseline(reference, sim, owner, (uint)(phase + 1)).ToByteArray();
                    byte[] actualBaseline = SceneReplication.Baseline(current, sim, owner, (uint)(phase + 1)).ToByteArray();
                    Check(expectedBaseline.SequenceEqual(actualBaseline), "Baseline raw protobuf bytes changed");
                    if (priorReference is not null)
                    {
                        byte[] expectedDelta = ReferenceDelta(priorReference, reference, sim, compact).ToByteArray();
                        byte[] actualDelta = SceneReplication.Delta(priorCurrent!, current, sim, 1, 2, compact).ToByteArray();
                        Check(expectedDelta.SequenceEqual(actualDelta), "Compact/ordinary delta raw protobuf bytes changed");
                    }
                }
                var baseline = SceneReplication.Baseline(current, sim, owner, 1);
                byte[] retained = SnapshotBytes(current);
                if (useOwned)
                {
                    var packed = OwnedPhysicsPacking.TryPack(baseline.OwnedPrediction.Physics);
                    Check(packed is not null, "Owned transport fixture did not pack");
                    baseline.OwnedPrediction.PackedPhysics = packed;
                    baseline.OwnedPrediction.Physics = ByteString.Empty;
                    Check(OwnedPhysicsPacking.Unpack(packed!).AsSpan().SequenceEqual(current.OwnedPrediction!.Physics.Span), "Outgoing pack changed raw snapshot physics");
                    var input = incoming!; input.ProcessedControlSeq++; input.ActionBirths.Receipts.Clear();
                    Check(retained.SequenceEqual(SnapshotBytes(current)), "Caller input/outgoing clone mutated retained snapshot");
                }
                Check(!Materialized(current), "Capture/hash/baseline/delta/packing eagerly built a dictionary");
                Check(reference.Entities.Keys.Order().SequenceEqual(current.Entities.Keys.Order()), "Lazy lookup differs from original dictionary");
                Check(Materialized(current), "Public lookup did not materialize its dictionary");
                Check(retained.SequenceEqual(SnapshotBytes(current)), "Dictionary materialization changed canonical/owned bytes");
                priorReference = reference; priorCurrent = current;
            }
        }
        CheckEvolution(fixture, workspace);
        // A genuine empty Domain image: all actors/food/viruses inactive, no
        // Step/respawn speculation. Both null-view and last-view fallbacks run.
        var checkpoint = sim.CaptureCheckpoint();
        for (int i = 0; i < checkpoint.Bodies.Length; i++) checkpoint.Bodies[i].Active = false;
        for (int i = 0; i < checkpoint.Pellets.Length; i++) checkpoint.Pellets[i].Active = false;
        Array.Clear(checkpoint.VirusActive); sim.RestoreCheckpoint(checkpoint);
        var empty = SceneReplication.CaptureWorld(sim, fixture.Spec);
        Check(empty.Entities.Length == 0, "Empty image fixture is not empty");
        foreach (ViewRect? last in new ViewRect?[] { null, Small() })
        {
            var reference = ReferenceCapture(empty, 0, last, null, null);
            var current = SceneReplication.Capture(empty, 0, last, null, null, workspace);
            EqualSnapshot(reference, current); Clear(workspace);
            Check(!Materialized(current) && current.OrderedEntities.Length == 0 && current.Entities.Count == 0, "Empty lazy index differs");
        }
    }

    private static void CheckEvolution(Fixture fixture, SceneCaptureWorkspace workspace)
    {
        var sim = fixture.Simulation;
        var world = SceneReplication.CaptureWorld(sim, fixture.Spec); world.Views[0] = Full();
        var priorReference = ReferenceCapture(world, 0, null, fixture.Owned(0, 500), null);
        var priorCurrent = SceneReplication.Capture(world, 0, null, fixture.Owned(0, 500), null, workspace);
        int motions = 0, upserts = 0;
        for (int step = 0; step < 10; step++)
        {
            var commands = new PlayerCommand[sim.Config.Players];
            var sources = new SimulationActionSource[sim.Config.Players];
            commands[0] = new PlayerCommand { Direction = step < 4 ? new V2(0, 1) : step < 7 ? new V2(-1, 0) : default, Feed = true };
            sources[0] = new SimulationActionSource(17, 0, 1, (uint)(2 + step));
            sim.Step(commands, sources);
            world = SceneReplication.CaptureWorld(sim, fixture.Spec); world.Views[0] = Full();
            var reference = ReferenceCapture(world, 0, null, fixture.Owned(0, (uint)(501 + step)), null);
            var current = SceneReplication.Capture(world, 0, null, fixture.Owned(0, (uint)(501 + step)), null, workspace);
            EqualSnapshot(reference, current); Clear(workspace);
            foreach (bool compact in new[] { false, true })
            {
                var expected = ReferenceDelta(priorReference, reference, sim, compact);
                var actual = SceneReplication.Delta(priorCurrent, current, sim, 1, 2, compact);
                Check(expected.ToByteArray().SequenceEqual(actual.ToByteArray()), "Real moving/feed compact delta bytes changed");
                if (compact) motions += actual.Motions.Count;
                else upserts += actual.Upserts.Count;
            }
            Check(!Materialized(current), "Moving delta materialized a current-view dictionary");
            priorReference = reference; priorCurrent = current;
        }
        Check(motions > 0 && upserts > 0, "Evolution did not actually exercise motion and ordinary upsert paths");
    }

    private static void EqualSnapshot(ViewSnapshot expected, ViewSnapshot actual)
    {
        captures++;
        Check(!Materialized(actual), "Capture eagerly created its entity dictionary");
        Check(expected.Tick == actual.Tick && expected.ObservedSlot == actual.ObservedSlot && expected.View.Equals(actual.View), "Capture identity/view changed");
        Check(expected.Hash.Equals(actual.Hash) && SnapshotBytes(expected).SequenceEqual(SnapshotBytes(actual)), "Canonical generated bytes or SHA changed");
        Check(expected.OrderedEntities.Select(e => e.EntityId).SequenceEqual(actual.OrderedEntities.Select(e => e.EntityId)), "Canonical entity order changed");
        Check(expected.OwnedPrediction?.ToByteString().Equals(actual.OwnedPrediction?.ToByteString()) ?? actual.OwnedPrediction is null,
            "Owned exact raw bytes, journal or watermark changed");
    }
    private static byte[] SnapshotBytes(ViewSnapshot view)
    {
        var canonical = new CanonicalState { ServerTick = view.Tick, ObservedSlot = view.ObservedSlot, View = view.View, OwnedPrediction = view.OwnedPrediction };
        canonical.Entities.Add(view.OrderedEntities); canonical.Players.Add(view.Players); return canonical.ToByteArray();
    }

    private static ViewSnapshot ReferenceCapture(WorldSnapshot world, int owner, ViewRect? last,
        OwnedPredictionState? ownedInput, ViewRect? camera)
    {
        // Independent eager algorithm: fresh cloned owned record,
        // fresh view, eager dictionary + ordered array and fresh canonical.
        var owned = ownedInput?.Clone();
        var view = world.Views[owner]?.Clone() ?? last?.Clone() ?? Full();
        if (camera is not null)
        {
            int edge = (int)(world.WorldSize * 1024), padding = SceneReplication.CameraPrefetchWorldUnits * 1024;
            view.MinX = Math.Max(0, Math.Min(view.MinX, camera.MinX - padding));
            view.MinY = Math.Max(0, Math.Min(view.MinY, camera.MinY - padding));
            view.MaxX = Math.Min(edge, Math.Max(view.MaxX, camera.MaxX + padding));
            view.MaxY = Math.Min(edge, Math.Max(view.MaxY, camera.MaxY + padding));
        }
        // Full linear filtering is independent of the reusable spatial query.
        var anchors=new HashSet<ulong>();
        bool hasTeamAnchors=typeof(WorldSnapshot).GetProperty("TeamAnchors",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(world) is not null;
        if(hasTeamAnchors&&world.Players[owner].TeamId>0)
            foreach(var group in world.Entities.Where(item=>item.Record.Kind==EntityKind.Body&&item.Record.OwnerSlot!=owner&&
                world.Players[item.Record.OwnerSlot].TeamId==world.Players[owner].TeamId).GroupBy(item=>item.Record.OwnerSlot))
                anchors.Add(group.OrderByDescending(item=>item.Record.Mass).ThenBy(item=>item.Record.EntityId).First().Record.EntityId);
        var ordered = world.Entities.Where(item => anchors.Contains(item.Record.EntityId)||(item.MaxX >= view.MinX && item.MaxY >= view.MinY &&
            item.MinX <= view.MaxX && item.MinY <= view.MaxY)).Select(item => item.Record).ToArray();
        var dictionary = new Dictionary<ulong, Entity>(ordered.Length);
        foreach (var entity in ordered) dictionary.Add(entity.EntityId, entity);
        var canonical = new CanonicalState { ServerTick = world.Tick, ObservedSlot = (uint)owner, View = view, OwnedPrediction = owned };
        canonical.Entities.Add(ordered); canonical.Players.Add(world.Players);
        var snapshot = new ViewSnapshot(world.Tick, (uint)owner, dictionary, world.Players, view,
            ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray())));
        // Tests are a separate assembly. Populate the original internal-init
        // member on this fresh reference only, without widening production API.
        OwnedProperty.SetValue(snapshot, owned);
        OrderedProperty.SetValue(snapshot, ordered);
        return snapshot;
    }
    private static SceneBaseline ReferenceBaseline(ViewSnapshot view, MatchSimulation sim, int owner, uint state)
    {
        var baseline = new SceneBaseline { StateId = state, ObservedSlot = view.ObservedSlot, ControlledSlot = owner,
            PlayersCount = (uint)sim.Config.Players, Mode = sim.Config.Mode == GameMode.Teams ? "teams" : "free",
            DurationTicks = (uint)Math.Ceiling(sim.Config.Duration / MatchConfig.Step), WorldSize = (uint)(sim.Config.WorldSize * 1024),
            FoodCapacity = (uint)sim.Config.FoodCount, StepMillis = 40, CoordinateScale = 1024, MassScale = 1024,
            SimulationVersion = SceneReplication.SimulationVersion, View = view.View, StateSha256 = view.Hash, OwnedPrediction = view.OwnedPrediction?.Clone() };
        baseline.Entities.Add(view.OrderedEntities); baseline.Players.Add(view.Players); return baseline;
    }
    private static SceneDelta ReferenceDelta(ViewSnapshot previous, ViewSnapshot current, MatchSimulation simulation, bool compact)
    {
        var result = new SceneDelta { BaseStateId = 1, StateId = 2, View = current.View, StateSha256 = current.Hash, OwnedPrediction = current.OwnedPrediction?.Clone() };
        foreach (var entity in current.Entities.Values.OrderBy(e => e.EntityId))
        {
            if (!previous.Entities.TryGetValue(entity.EntityId, out var old)) result.Upserts.Add(entity);
            else if (!entity.Equals(old))
            {
                var motion = compact ? EntityMotionCodec.Create(old, entity) : null;
                if (motion is not null && motion.CalculateSize() < entity.CalculateSize()) result.Motions.Add(motion);
                else result.Upserts.Add(entity);
            }
        }
        foreach (var old in previous.Entities.Values.OrderBy(e => e.EntityId))
        {
            if (current.Entities.ContainsKey(old.EntityId)) continue;
            int slot = (int)(old.EntityId & uint.MaxValue) - 1;
            bool alive = old.Kind switch { EntityKind.Body => simulation.Bodies[slot].Active && simulation.Bodies[slot].Generation == old.LifeGeneration,
                EntityKind.Food or EntityKind.Feed => simulation.Pellets[slot].Active && simulation.Pellets[slot].LifeGeneration == old.LifeGeneration,
                EntityKind.Virus => simulation.VirusActive[slot] && simulation.VirusGenerations[slot] == old.LifeGeneration, _ => false };
            result.Removals.Add(new EntityRemoval { EntityId = old.EntityId, LifeGeneration = old.LifeGeneration, Hidden = alive });
        }
        for (int i = 0; i < current.Players.Length; i++) if (!current.Players[i].Equals(previous.Players[i])) result.Players.Add(current.Players[i]);
        return result;
    }

    private static void CheckLegacyConstructorAndWith()
    {
        var fixture = new Fixture(GameMode.Free); var world = SceneReplication.CaptureWorld(fixture.Simulation, fixture.Spec);
        world.Views[0] = Full();
        var first = SceneReplication.Capture(world, 0, null); var firstOrder = first.OrderedEntities;
        var replacement = firstOrder.Where((_, i) => i % 3 != 0).Reverse().ToDictionary(e => e.EntityId);
        var copy = first with { Entities = replacement };
        Check(ReferenceEquals(copy.Entities, replacement), "with Entities changed caller dictionary ownership");
        Check(copy.OrderedEntities.Select(e => e.EntityId).SequenceEqual(replacement.Keys.Order()), "with Entities retained the old ordered cache");
        Check(ReferenceEquals(first.OrderedEntities, firstOrder) && firstOrder.Length > copy.OrderedEntities.Length && !Materialized(first),
            "with Entities changed original snapshot/cold index");
        var legacy = new ViewSnapshot(first.Tick, first.ObservedSlot, replacement, first.Players, first.View, first.Hash);
        var (tick, observed, entities, players, view, hash) = legacy;
        Check(tick == first.Tick && observed == first.ObservedSlot && ReferenceEquals(entities, replacement) &&
            ReferenceEquals(players, first.Players) && ReferenceEquals(view, first.View) && ReferenceEquals(hash, first.Hash), "Legacy constructor/deconstruction changed");
        var same = legacy with { Hash = first.Hash };
        Check(ReferenceEquals(same.Entities, replacement), "Unrelated with initializer changed the legacy dictionary");

        var coldClone = first with { };
        Check(!Materialized(first) && !Materialized(coldClone), "Cold with clone eagerly built an index");
        int coldHash = first.GetHashCode();
        Check(first == coldClone && coldHash == coldClone.GetHashCode(), "Cold clone equality/hash differ");
        var set = new HashSet<ViewSnapshot> { first };
        var firstDictionary = first.Entities;
        Check(ReferenceEquals(firstDictionary, coldClone.Entities) && first == coldClone &&
            first.GetHashCode() == coldHash && coldClone.GetHashCode() == coldHash && set.Contains(coldClone),
            "First-side lookup changed clone identity/hash or HashSet membership");
        var otherCold = SceneReplication.Capture(world, 0, null); var otherClone = otherCold with { };
        Check(!Materialized(otherCold) && !Materialized(otherClone), "Second cold clone fixture is not cold");
        var cloneDictionary = otherClone.Entities;
        Check(ReferenceEquals(cloneDictionary, otherCold.Entities) && otherCold == otherClone &&
            otherCold.GetHashCode() == otherClone.GetHashCode(), "Clone-first lookup created separate dictionary identities");
        var sameDictionary = first with { Entities = firstDictionary };
        var differentDictionary = first with { Entities = new Dictionary<ulong, Entity>(firstDictionary) };
        Check(sameDictionary == first && sameDictionary.GetHashCode() == coldHash && set.Contains(sameDictionary),
            "Reassigning the same dictionary changed record identity");
        Check(differentDictionary != first && !set.Contains(differentDictionary), "A replacement dictionary lost reference identity");

        var sharedA = new ViewSnapshot(first.Tick, first.ObservedSlot, replacement, first.Players, first.View, first.Hash);
        var sharedB = new ViewSnapshot(first.Tick, first.ObservedSlot, replacement, first.Players, first.View.Clone(), ByteString.CopyFrom(first.Hash.Span));
        _ = sharedA.OrderedEntities;
        Check(sharedA == sharedB && sharedA.GetHashCode() == sharedB.GetHashCode(),
            "Same public dictionary differs after only one ordered cache is populated");
        _ = sharedB.OrderedEntities;
        Check(sharedA == sharedB && sharedA.GetHashCode() == sharedB.GetHashCode(), "Ordered cache array identity entered equality");
        Check((sharedA with { Players = (PlayerView[])sharedA.Players.Clone() }) != sharedA,
            "Player array reference identity changed");
        var ownedA = sharedA with { }; var ownedB = sharedB with { };
        var owned = fixture.Owned(0, 9); OwnedProperty.SetValue(ownedA, owned); OwnedProperty.SetValue(ownedB, owned.Clone());
        Check(ownedA == ownedB && ownedA.GetHashCode() == ownedB.GetHashCode(), "Owned protobuf value equality changed");
        ownedB.OwnedPrediction!.ProcessedControlSeq++;
        Check(ownedA != ownedB, "Owned protobuf difference was ignored by record equality");
    }

    private static void CheckWorkspaceIsolationAndFailure()
    {
        var a = new Fixture(GameMode.Free, 4478); var b = new Fixture(GameMode.Teams, 4479);
        var aw = SceneReplication.CaptureWorld(a.Simulation, a.Spec); var bw = SceneReplication.CaptureWorld(b.Simulation, b.Spec);
        var ac = new SceneCaptureWorkspace(); var bc = new SceneCaptureWorkspace();
        aw.Views[0] = Full(); bw.Views[0] = Small();
        var stable = SceneReplication.Capture(aw, 0, null, a.Owned(0, 7), null, ac); byte[] before = SnapshotBytes(stable);
        for (int i = 0; i < 4; i++)
        {
            var other = SceneReplication.Capture(bw, 0, null, b.Owned(0, (uint)(20 + i)), Full(), bc);
            EqualSnapshot(ReferenceCapture(bw, 0, null, b.Owned(0, (uint)(20 + i)), Full()), other);
            Clear(ac); Clear(bc);
            Check(before.SequenceEqual(SnapshotBytes(stable)), "Other actor workspace or later capture mutated retained canonical state");
        }
        // A malformed caller-supplied player reaches the canonical Add/Write
        // stage. Whichever protobuf guard rejects it, finally must clear all
        // previously staged objects and release the workspace for the next use.
        var poison = (PlayerView[])aw.Players.Clone(); poison[0] = null!;
        bool rejected = false;
        try { SceneReplication.Capture(aw with { Players = poison }, 0, null, a.Owned(0, 100), null, ac); }
        catch (Exception error) when (error is ArgumentException or NullReferenceException) { rejected = true; }
        Check(rejected, "Invalid canonical player fixture did not fail"); Clear(ac);
        var recovered = SceneReplication.Capture(aw, 0, null, a.Owned(0, 101), null, ac);
        EqualSnapshot(ReferenceCapture(aw, 0, null, a.Owned(0, 101), null), recovered); Clear(ac);
        Check(before.SequenceEqual(SnapshotBytes(stable)), "Failed capture altered an earlier retained snapshot");
    }

    private static void CheckPublicWorldOrderingAndDuplicates()
    {
        var fixture = new Fixture(GameMode.Free, 4480);
        var world = SceneReplication.CaptureWorld(fixture.Simulation, fixture.Spec);
        world.Views[0] = Full(); var workspace = new SceneCaptureWorkspace();
        var selected = world.Entities.Take(4).Reverse().ToArray();
        Check(selected.Length == 4 && selected[0].Record.EntityId > selected[^1].Record.EntityId,
            "Unsorted fixture did not actually reverse unique identities");
        WorldSnapshot Image(WorldEntity[] items) => world with { Entities = items,
            Index = WorldSpatialIndex.Build(items, fixture.Simulation.Config.Players, world.WorldSize, SceneReplication.Scale) };
        var unsorted = Image(selected);
        var expected = ReferenceCapture(unsorted, 0, null, fixture.Owned(0, 1), null);
        var actual = SceneReplication.Capture(unsorted, 0, null, fixture.Owned(0, 1), null, workspace);
        EqualSnapshot(expected, actual); Clear(workspace);
        Check(actual.OrderedEntities.Select(e => e.EntityId).SequenceEqual(selected.Select(e => e.Record.EntityId)),
            "Legal hand-built world order was silently sorted");
        Check(ReferenceBaseline(expected, fixture.Simulation, 0, 1).ToByteArray().SequenceEqual(
            SceneReplication.Baseline(actual, fixture.Simulation, 0, 1).ToByteArray()), "Unsorted legacy baseline bytes changed");
        byte[] retained = SnapshotBytes(actual);
        var duplicate = Image(selected.Concat(new[] { selected[1] }).ToArray());
        bool oldRejected = false, currentRejected = false;
        try { ReferenceCapture(duplicate, 0, null, null, null); } catch (ArgumentException) { oldRejected = true; }
        try { SceneReplication.Capture(duplicate, 0, null, null, null, workspace); } catch (ArgumentException) { currentRejected = true; }
        Check(oldRejected && currentRejected, "Visible duplicate was not rejected as by Dictionary.Add"); Clear(workspace);
        var record = selected[1].Record;
        // The duplicated record still exists in the world and index, but its
        // AABB is outside this view. Original Add only saw visible entities.
        var hidden = new WorldEntity(record, 1000 * 1024, 1000 * 1024, 1001 * 1024, 1001 * 1024);
        var hiddenDuplicate = Image(selected.Concat(new[] { hidden, hidden }).ToArray());
        var hiddenExpected = ReferenceCapture(hiddenDuplicate, 0, null, null, null);
        var hiddenActual = SceneReplication.Capture(hiddenDuplicate, 0, null, null, null, workspace);
        EqualSnapshot(hiddenExpected, hiddenActual); Clear(workspace);
        Check(hiddenActual.OrderedEntities.Length == selected.Length, "Invisible duplicates escaped AOI filtering");
        Check(retained.SequenceEqual(SnapshotBytes(actual)), "Rejected capture changed a prior unsorted snapshot");
        var recovered = SceneReplication.Capture(unsorted, 0, null, fixture.Owned(0, 2), null, workspace);
        EqualSnapshot(ReferenceCapture(unsorted, 0, null, fixture.Owned(0, 2), null), recovered); Clear(workspace);
    }
}
