using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// The fixed-buffer copy is an alternative to the immutable allocating API.
// These checks compare actual records, then measure .NET allocations only;
// they do not claim an Android/Mono allocation result or a native-game oracle.
public static class SimulationActionTraceCopyChecks
{
    private static readonly V2 Right = new(1, 0);
    private static long copyAllocated, immutableAllocated, predictionStartupAllocated;
    private static readonly long[] predictionWindows = new long[3];
    private static int comparedAttempts, comparedBirths;
    private sealed record Saved(SimulationActionTrace Immutable, SimulationActionAttempt[] Attempts, SimulationBirth[] Births,
        int AttemptCount, int BirthCount);

    public static void Run()
    {
        comparedAttempts = comparedBirths = 0;
        var world = World();
        Step(world, split: true, feed: true, splitSeq: 71, ordinal: 4);
        var seed = world.CaptureActionTrace(0);
        Check(seed.AttemptCount == 2 && seed.BirthCount == 3 && seed.SplitAttempted && seed.FeedPulseOpened,
            "Actual mixed split/feed fixture did not produce two attempts/three births");
        Saved saved = Compare(world, 0, seed.Attempt(0), seed.Birth(0));
        InvalidDestinations(world, saved);
        CallerIsolation(world, saved);
        StaleAndNoAction(world, saved);
        EmptyAndCooldown(seed);
        SameFrameDead(seed);
        OwnedKernel(seed);
        MeasureCopy(seed);
        MeasurePrediction();
        Console.WriteLine("SIMULATION_ACTION_TRACE_COPY_CHECKS PASS attempts=" + comparedAttempts + " births=" + comparedBirths +
            " copy_calls=100000 copy_allocated=" + copyAllocated + " immutable_api_allocated=" + immutableAllocated +
            " predictor_replay_steps=5 predictor_startup_calls=10000 predictor_startup_allocated=" + predictionStartupAllocated +
            " predictor_steady_calls_per_window=10000 predictor_steady_allocated=[" + string.Join(",", predictionWindows) + "]" +
            " scope=dotnet_only_no_service_no_unity immutable_contrast_is_a_different_API");
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static MatchSimulation World(float mass = 1000, bool enemyEats = false)
    {
        var sim = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4417, duration: 120,
            players: 2, foodCount: 0, playerStartMass: mass, uniformStartMass: true));
        for (int owner = 0; owner < 2; owner++) sim.SetHumanControlled(owner, true);
        var state = sim.CaptureCheckpoint(); state.Tick = 100; state.Generation = state.WorldEntityGeneration = 100;
        Array.Clear(state.VirusActive); state.Directions[0] = Right;
        for (int owner = 0; owner < 2; owner++)
        {
            var body = state.Bodies[owner * 16]; body.Generation = 10 + owner;
            body.Position = body.Previous = owner == 0 ? new V2(125, 125) : new V2(enemyEats ? 132 : 220, enemyEats ? 125 : 220);
            body.Velocity = body.LastVelocity = owner == 0 ? new V2(7, 0) : default;
            body.Impulse = body.Steering = default; body.MergeAt = 1000;
            if (owner == 1 && enemyEats) body.Mass = 20000;
            state.Bodies[owner * 16] = body;
        }
        sim.RestoreCheckpoint(state); return sim;
    }
    private static void Step(MatchSimulation sim, bool split, bool feed, uint splitSeq = 0, uint ordinal = 0)
    {
        sim.Step(new[] { new PlayerCommand { Direction = Right, Split = split, Feed = feed }, new PlayerCommand() },
            new[] { new SimulationActionSource(9, splitSeq, feed ? 17u : 0u, ordinal), new SimulationActionSource() });
    }
    private static Saved Compare(MatchSimulation world, int owner, SimulationActionAttempt sentinelA, SimulationBirth sentinelB)
    {
        var expected = world.CaptureActionTrace(owner);
        var a = new SimulationActionAttempt[SimulationActionTrace.MaxAttempts + 3];
        var b = new SimulationBirth[SimulationActionTrace.MaxBirths + 3];
        Array.Fill(a, sentinelA); Array.Fill(b, sentinelB);
        world.CopyActionTrace(owner, a, b, out int ac, out int bc);
        Check(ac == expected.AttemptCount && bc == expected.BirthCount, "Copy counts disagree with immutable capture");
        for (int i = 0; i < ac; i++) { Same(a[i], expected.Attempt(i)); comparedAttempts++; }
        for (int i = 0; i < bc; i++) { Same(b[i], expected.Birth(i)); comparedBirths++; }
        for (int i = ac; i < a.Length; i++) Same(a[i], sentinelA);
        for (int i = bc; i < b.Length; i++) Same(b[i], sentinelB);
        return new Saved(expected, a, b, ac, bc);
    }
    private static void Same(SimulationActionSource a, SimulationActionSource b)
    {
        Check(a.SessionGeneration == b.SessionGeneration && a.SplitActionSequence == b.SplitActionSequence &&
            a.FeedStreamSequence == b.FeedStreamSequence && a.FeedEmissionOrdinal == b.FeedEmissionOrdinal, "Source field mismatch");
    }
    private static void Same(SimulationActionAttempt a, SimulationActionAttempt b)
    {
        Check(a.Kind == b.Kind && a.Owner == b.Owner && a.SpawnVersion == b.SpawnVersion && a.AppliedTick == b.AppliedTick &&
            a.ActionClockMilliseconds == b.ActionClockMilliseconds && a.FirstBirthIndex == b.FirstBirthIndex && a.BirthCount == b.BirthCount &&
            a.FeedPulseOpened == b.FeedPulseOpened && a.SplitAttempted == b.SplitAttempted, "Attempt field mismatch"); Same(a.Source, b.Source);
    }
    private static void Same(SimulationBirth a, SimulationBirth b)
    {
        Check(a.Kind == b.Kind && a.Owner == b.Owner && a.SpawnVersion == b.SpawnVersion && a.AppliedTick == b.AppliedTick &&
            a.ActionClockMilliseconds == b.ActionClockMilliseconds && a.AttemptIndex == b.AttemptIndex &&
            a.ParentAbsoluteSlot == b.ParentAbsoluteSlot && a.ParentLifeGeneration == b.ParentLifeGeneration &&
            a.ChildAbsoluteSlot == b.ChildAbsoluteSlot && a.ChildLifeGeneration == b.ChildLifeGeneration && a.PostStepAlive == b.PostStepAlive,
            "Birth field mismatch: " + BirthDetails(a) + " vs " + BirthDetails(b)); Same(a.Source, b.Source);
    }
    private static string BirthDetails(SimulationBirth b) => b.Kind + " owner=" + b.Owner + " spawn=" + b.SpawnVersion +
        " tick=" + b.AppliedTick + " clock=" + b.ActionClockMilliseconds + " attempt=" + b.AttemptIndex +
        " parent=" + b.ParentAbsoluteSlot + ":" + b.ParentLifeGeneration + " child=" + b.ChildAbsoluteSlot + ":" + b.ChildLifeGeneration + " alive=" + b.PostStepAlive;
    private static void SavedUnchanged(Saved saved)
    {
        Check(saved.Immutable.AttemptCount == saved.AttemptCount && saved.Immutable.BirthCount == saved.BirthCount, "Saved immutable counts changed");
        for (int i = 0; i < saved.AttemptCount; i++) Same(saved.Attempts[i], saved.Immutable.Attempt(i));
        for (int i = 0; i < saved.BirthCount; i++) Same(saved.Births[i], saved.Immutable.Birth(i));
    }
    private static void InvalidDestinations(MatchSimulation world, Saved saved)
    {
        var a = (SimulationActionAttempt[])saved.Attempts.Clone(); var b = (SimulationBirth[])saved.Births.Clone();
        void Invalid(int owner, SimulationActionAttempt[]? attempts, SimulationBirth[]? births)
        {
            var beforeA = attempts is null ? null : (SimulationActionAttempt[])attempts.Clone();
            var beforeB = births is null ? null : (SimulationBirth[])births.Clone();
            int ac = -71, bc = -72; bool rejected = false;
            try { world.CopyActionTrace(owner, attempts!, births!, out ac, out bc); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected && ac == -71 && bc == -72, "Invalid copy wrote output counts before rejecting");
            if (attempts is not null) for (int i = 0; i < attempts.Length; i++) Same(attempts[i], beforeA![i]);
            if (births is not null) for (int i = 0; i < births.Length; i++) Same(births[i], beforeB![i]);
            var now = world.CaptureActionTrace(0);
            for (int i = 0; i < saved.AttemptCount; i++) Same(now.Attempt(i), saved.Immutable.Attempt(i));
            for (int i = 0; i < saved.BirthCount; i++) Same(now.Birth(i), saved.Immutable.Birth(i));
        }
        Invalid(-1, a, b); Invalid(world.Config.Players, a, b); Invalid(0, null, b); Invalid(0, a, null);
        var shortA = new SimulationActionAttempt[SimulationActionTrace.MaxAttempts - 1]; Array.Fill(shortA, a[0]);
        var shortB = new SimulationBirth[SimulationActionTrace.MaxBirths - 1]; Array.Fill(shortB, b[0]);
        Invalid(0, shortA, b); Invalid(0, a, shortB); Invalid(-1, shortA, shortB);
    }
    private static void CallerIsolation(MatchSimulation world, Saved saved)
    {
        var a = (SimulationActionAttempt[])saved.Attempts.Clone(); var b = (SimulationBirth[])saved.Births.Clone();
        world.CopyActionTrace(0, a, b, out _, out _); a[0] = default; b[0] = default;
        world.CopyActionTrace(0, a, b, out int ac, out int bc);
        Check(ac == saved.AttemptCount && bc == saved.BirthCount, "Caller array mutation changed Domain counts");
        for (int i = 0; i < ac; i++) Same(a[i], saved.Immutable.Attempt(i));
        for (int i = 0; i < bc; i++) Same(b[i], saved.Immutable.Birth(i));
        SavedUnchanged(saved);
    }
    private static void StaleAndNoAction(MatchSimulation world, Saved saved)
    {
        var a = new SimulationActionAttempt[SimulationActionTrace.MaxAttempts]; var b = new SimulationBirth[SimulationActionTrace.MaxBirths];
        Array.Fill(a, saved.Immutable.Attempt(0)); Array.Fill(b, saved.Immutable.Birth(0));
        void Empty(MatchSimulation sim, int owner)
        {
            sim.CopyActionTrace(owner, a, b, out int ac, out int bc);
            Check(ac == 0 && bc == 0, "Stale/unscoped/ordinary trace leaked prior counts");
            // Unused cells intentionally remain old. A consumer must use the
            // returned counts rather than treating fixed capacity as record count.
            foreach (var item in a) Same(item, saved.Immutable.Attempt(0));
            foreach (var item in b) Same(item, saved.Immutable.Birth(0));
        }
        Empty(world, 1); Empty(World(), 0);
        var sameTick = world.CaptureCheckpoint(); world.RestoreCheckpoint(sameTick); Empty(world, 0); SavedUnchanged(saved);
        Step(world, false, false); Empty(world, 0); SavedUnchanged(saved);
        world.Step(new[] { new PlayerCommand(), new PlayerCommand() }); Empty(world, 0); SavedUnchanged(saved);
    }
    private static void EmptyAndCooldown(SimulationActionTrace seed)
    {
        var world = World(32); Step(world, true, true, 1, 1);
        var zero = Compare(world, 0, seed.Attempt(0), seed.Birth(0));
        Check(zero.AttemptCount == 2 && zero.BirthCount == 0 && zero.Immutable.SplitAttempted && zero.Immutable.FeedPulseOpened,
            "Mass-blocked split/feed must retain empty attempt/open-pulse receipts");
        Step(world, false, true, ordinal: 2);
        var closed = Compare(world, 0, seed.Attempt(0), seed.Birth(0));
        Check(closed.AttemptCount == 1 && closed.BirthCount == 0 && !closed.Immutable.FeedPulseOpened,
            "Cooldown-blocked feed was mistaken for an open pulse");
    }
    private static void SameFrameDead(SimulationActionTrace seed)
    {
        var world = World(enemyEats: true); Step(world, false, true, ordinal: 1);
        var dead = Compare(world, 0, seed.Attempt(0), seed.Birth(0));
        Check(dead.AttemptCount == 1 && dead.BirthCount == 1 && dead.Immutable.FeedPulseOpened &&
            !dead.Immutable.Birth(0).PostStepAlive && !world.Pellets[dead.Immutable.Birth(0).ChildAbsoluteSlot].Active,
            "Actual same-frame consumed feed lost its dead birth record");
    }
    private static void OwnedKernel(SimulationActionTrace seed)
    {
        var world = World(); var owned = new OwnedPredictionSimulation(); owned.Install(world.CaptureOwnedState(0));
        Check(owned.Step(new PlayerCommand { Direction = Right, Split = true, Feed = true }, 101, new SimulationActionSource(9, 71, 17, 4)),
            "Owned real mixed action step refused");
        var trace = owned.CaptureActionTrace(); var a = new SimulationActionAttempt[SimulationActionTrace.MaxAttempts];
        var b = new SimulationBirth[SimulationActionTrace.MaxBirths];
        owned.CopyActionTrace(a, b, out int ac, out int bc);
        Check(ac == 2 && bc == 3 && ac == trace.AttemptCount && bc == trace.BirthCount, "Owned copy counts differ from immutable capture");
        for (int i = 0; i < ac; i++) Same(a[i], trace.Attempt(i));
        for (int i = 0; i < bc; i++) Same(b[i], trace.Birth(i));
        Step(world, true, true, 71, 4); var authority = world.CaptureActionTrace(0);
        for (int i = 0; i < ac; i++) Same(a[i], authority.Attempt(i));
        for (int i = 0; i < bc; i++)
        {
            var expected = authority.Birth(i);
            if (b[i].Kind == SimulationBirthKind.Split) Same(b[i], expected);
            else
            {
                // The local owned kernel deliberately skips world consumption:
                // a just-fed pellet may already be eaten in the authority Step.
                // Both APIs must copy their own actual PostStepAlive value.
                Check(b[i].Owner == expected.Owner && b[i].SpawnVersion == expected.SpawnVersion &&
                    b[i].AppliedTick == expected.AppliedTick && b[i].ActionClockMilliseconds == expected.ActionClockMilliseconds &&
                    b[i].AttemptIndex == expected.AttemptIndex && b[i].ParentAbsoluteSlot == expected.ParentAbsoluteSlot &&
                    b[i].ParentLifeGeneration == expected.ParentLifeGeneration && b[i].ChildAbsoluteSlot == expected.ChildAbsoluteSlot &&
                    b[i].ChildLifeGeneration == expected.ChildLifeGeneration, "Owned birth identity differs from matching action");
                Same(b[i].Source, expected.Source);
            }
        }
        var savedA = (SimulationActionAttempt[])a.Clone(); var savedB = (SimulationBirth[])b.Clone();
        Check(owned.Step(new PlayerCommand { Direction = Right, Feed = true }, 102, new SimulationActionSource(9, 0, 17, 5)), "Owned cooldown step refused");
        var state = owned.Capture(); owned.Install(state);
        owned.CopyActionTrace(a, b, out ac, out bc); Check(ac == 0 && bc == 0, "Owned install retained stale trace");
        for (int i = 0; i < trace.AttemptCount; i++) Same(savedA[i], trace.Attempt(i));
        for (int i = 0; i < trace.BirthCount; i++) Same(savedB[i], trace.Birth(i));
        bool rejected = false; Array.Fill(a, seed.Attempt(0)); Array.Fill(b, seed.Birth(0));
        try { owned.CopyActionTrace(a, new SimulationBirth[SimulationActionTrace.MaxBirths - 1], out _, out _); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "Owned wrapper accepted an undersized birth buffer");
        foreach (var item in a) Same(item, seed.Attempt(0));
    }
    private static void MeasureCopy(SimulationActionTrace seed)
    {
        var world = World(); Step(world, true, true, 71, 4);
        var a = new SimulationActionAttempt[SimulationActionTrace.MaxAttempts]; var b = new SimulationBirth[SimulationActionTrace.MaxBirths];
        for (int i = 0; i < 2000; i++) world.CopyActionTrace(0, a, b, out _, out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100000; i++) world.CopyActionTrace(0, a, b, out _, out _);
        copyAllocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(copyAllocated == 0, "Warmed fixed-buffer CopyActionTrace allocated " + copyAllocated + " bytes");
        // Allocation contrast only: immutable snapshots promise independent
        // ownership and have a different API/contract. This is not same-API RED.
        world.Step(new[] { new PlayerCommand(), new PlayerCommand() });
        for (int i = 0; i < 2000; i++) GC.KeepAlive(world.CaptureActionTrace(0));
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100000; i++) GC.KeepAlive(world.CaptureActionTrace(0));
        immutableAllocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(immutableAllocated > 0, "Immutable allocation contrast unexpectedly allocated no snapshots");
    }
    private static void MeasurePrediction()
    {
        var world = World(); var spec = new RoomSpec("TRACE-COPY", "TRACE-COPY", 1, "free", 2, 0, 1000,
            new[] { new MemberSpec("one", 0, "One"), new MemberSpec("two", 1, "Two") }, true, 4417);
        var physics = world.CaptureOwnedState(0);
        var owned = new OwnedPredictionState { Physics = ByteString.CopyFrom(physics.Encode()),
            ActionBirths = new ActionBirthState { SpawnVersion = (uint)physics.SpawnVersion, ReceiptFloor = 1 } };
        var view = SceneReplication.Capture(world, spec, 0, null, owned);
        var message = new Envelope { ProtocolVersion = 1, RoomId = spec.RoomId, RoomGeneration = 1, SessionGeneration = 9,
            SubscriptionGeneration = 1, BaselineId = 1, ServerTick = (uint)world.Tick, Baseline = SceneReplication.Baseline(view, world, 0, 1) };
        message.Baseline.IndependentControls = true;
        var scene = new ReplicatedScene(); scene.Apply(Envelope.Parser.ParseFrom(message.ToByteArray()));
        var predictor = new NetworkOwnedPrediction(); predictor.Capture(scene, 100, 0);
        for (int i = 0; i <= 5; i++) predictor.Advance(100 + i * .04);
        Check(predictor.ActionPredictionActive && Math.Ceiling(predictor.LeadSeconds / .04 - 1e-8) == 5,
            "Real predictor fixture did not run the action-enabled five-step path");
        byte[] canonical = scene.OwnedState.Encode();
        for (int i = 0; i < 2000; i++) predictor.Advance(100.20);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) predictor.Advance(100.20);
        predictionStartupAllocated = GC.GetAllocatedBytesForCurrentThread() - before;
        // Record the first fixed measurement window even when runtime/startup
        // allocation occurs. An earlier real run observed 6192 bytes here; its
        // cause is unknown. Do not discard or retry until a zero is selected.
        for (int i = 0; i < 18000; i++) predictor.Advance(100.20);
        for (int window = 0; window < predictionWindows.Length; window++)
        {
            before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++) predictor.Advance(100.20);
            predictionWindows[window] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Console.WriteLine("SIMULATION_ACTION_TRACE_COPY_ALLOCATION_WINDOWS startup_warmup=2000 startup_calls=10000 startup_bytes=" +
            predictionStartupAllocated + " additional_warmup=18000 steady_calls_each=10000 steady_bytes=[" +
            string.Join(",", predictionWindows) + "] scope=current_dotnet_process cause_of_initial_allocation=unknown");
        foreach (long allocated in predictionWindows)
            Check(allocated == 0, "Steady real action-enabled five-step Advance allocated " + allocated + " bytes; all windows were retained above");
        bool hasBody = predictor.TryBodySample(0, out var body);
        Check(predictor.ActionPredictionActive && Math.Ceiling(predictor.LeadSeconds / .04 - 1e-8) == 5 &&
            hasBody && body.Active && predictor.PredictedActionFeedCount == 0,
            "Warmed prediction bypassed actual replay or leaked unused birth cells");
        var reference = new OwnedPredictionSimulation(); reference.Install(physics);
        for (int i = 1; i <= 5; i++) Check(reference.Step(new PlayerCommand { Direction = Right }, physics.Tick + i), "Reference shared step refused");
        Check((body.Position - reference.GetBody(0).Position).Length < .001f &&
            canonical.SequenceEqual(scene.OwnedState.Encode()), "Real predictor/copy replay lost movement or mutated canonical physics");
    }
}
