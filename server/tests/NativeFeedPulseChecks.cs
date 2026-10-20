using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using Ball.Domain;

// Original main Player::Feed 0xab6c8 -> BallPlayer::Feed 0xb3eb4 was
// executed from raw SHA9296df84...5160e at scene milliseconds
// 1000,1000,1040,1080,1120. Each call creates one14-mass spore.
// This checks the physical pulse separately from our retained120ms held policy.
public static class NativeFeedPulseChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    public static void Run()
    {
        OriginalRepeatedPulse();
        AttemptTraceAndBounds();
        NoBirth();
        HeldBeforeSourceFixture();
        Console.WriteLine("NATIVE_FEED_PULSE_CHECKS PASS original_main_same_clock_mass_count cooldown_sentinel_untouched " +
            "one_attempt_per_pulse immutable_trace two_attempt_32_birth_bounds nobirth legacy_held_exact_physics_owned_trace");
    }

    private static MatchSimulation Scene(float mass, int fragments = 1, int respawnProtectionSeconds = 3)
    {
        // These frozen pulse/held fixtures predate expandable feed storage;
        // the capacity case intentionally fills the legacy fixed pool.
        var sim = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 15101973, duration: 120,
            players: 1, foodCount: 0, playerStartMass: mass, uniformStartMass: true, respawnProtectionSeconds: respawnProtectionSeconds,
            feedStopsAtBoundary:respawnProtectionSeconds!=2,minimumViruses:8,dynamicFeedExpansion:false));
        sim.SetHumanControlled(0, true);
        var cp = sim.CaptureCheckpoint(); cp.Tick = 26; Array.Clear(cp.Bodies); Array.Clear(cp.Pellets); Array.Clear(cp.VirusActive);
        for (int i = 0; i < fragments; i++) cp.Bodies[i] = new Body { Active = true, Owner = 0, Mass = mass,
            Position = new V2(125 + i * .05f, 125), Previous = new V2(125 + i * .05f, 125), Velocity = new V2(1, 0),
            LastVelocity = new V2(1, 0), Steering = new V2(1, 0), Generation = i + 1, MergeAt = 1000 };
        cp.Generation = fragments; cp.FeedAt[0] = 777.123f; sim.RestoreCheckpoint(cp); return sim;
    }
    private static object? Call(MatchSimulation sim, string name, params object?[] args)
    {
        var method = typeof(MatchSimulation).GetMethod(name, Private);
        Check(method is not null, "Required native pulse boundary missing: " + name);
        try { return method!.Invoke(sim, args); }
        catch (TargetInvocationException e) when (e.InnerException is not null) { ExceptionDispatchInfo.Capture(e.InnerException).Throw(); throw; }
    }
    private static void Core(MatchSimulation sim, long millis = 1000) => Call(sim, "ExecuteFeedPulse", 0, new V2(1, 0), false, (long?)millis);
    private static void TraceBegin(MatchSimulation sim, uint ordinal = 1)
    {
        typeof(MatchSimulation).GetField("birthSources", Private)!.SetValue(sim, new[] { new SimulationActionSource(7, 0, 3, ordinal) });
        typeof(MatchSimulation).GetField("birthSourcesPrepared", Private)!.SetValue(sim, true);
        Call(sim, "BeginBirthStep");
    }
    private static SimulationActionTrace TraceEnd(MatchSimulation sim)
    { Call(sim, "CompleteBirthStep"); return sim.CaptureActionTrace(0); }
    private static int CooldownBits(MatchSimulation sim) => BitConverter.SingleToInt32Bits(sim.CaptureOwnedState(0).FeedAt);
    private static void OriginalRepeatedPulse()
    {
        var sim = Scene(400); int cooldown = CooldownBits(sim);
        long[] clocks = [1000, 1000, 1040, 1080, 1120]; int[] nativeMass = [386, 372, 358, 344, 330];
        SimulationActionTrace? prior = null;
        for (int i = 0; i < clocks.Length; i++)
        {
            TraceBegin(sim, (uint)i + 1); Core(sim, clocks[i]); var trace = TraceEnd(sim);
            Check(sim.Bodies[0].Mass == nativeMass[i] && sim.Pellets.Count(p => p.Active) == i + 1,
                "Original same-clock/per40ms pulse mass/count counterexample regressed");
            Check(CooldownBits(sim) == cooldown, "Physical pulse read or rewrote the held cooldown sentinel");
            Check(trace.AttemptCount == 1 && trace.BirthCount == 1 && trace.FeedPulseOpened &&
                trace.Attempt(0).ActionClockMilliseconds == clocks[i] && trace.Attempt(0).Source.FeedEmissionOrdinal == i + 1 &&
                trace.Birth(0).PostStepAlive && sim.Pellets[trace.Birth(0).ChildAbsoluteSlot].Mass == 14,
                "Physical pulse did not produce exactly one scoped attempt and real birth");
            if (prior is not null) Check(prior.AttemptCount == 1 && prior.BirthCount == 1 && prior.Birth(0).PostStepAlive,
                "A later pulse mutated the previously captured trace");
            prior = trace;
        }
        var held = Scene(400); TraceBegin(held);
        Call(held, "Feed", 0, new V2(1, 0), false, (long?)1000);
        var blocked = TraceEnd(held);
        Check(held.Bodies[0].Mass == 400 && !held.Pellets.Any(p => p.Active) && blocked.AttemptCount == 1 &&
            !blocked.FeedPulseOpened && blocked.BirthCount == 0 && CooldownBits(held) == cooldown,
            "Compatibility held adapter bypassed or changed its existing blocked-attempt contract");
    }
    private static void AttemptTraceAndBounds()
    {
        var sim = Scene(400, 16); TraceBegin(sim);
        Core(sim); Core(sim); var trace = TraceEnd(sim);
        Check(trace.AttemptCount == 2 && trace.BirthCount == 32 && trace.Attempt(0).BirthCount == 16 &&
            trace.Attempt(1).BirthCount == 16 && trace.CopyBirths().All(b => b.PostStepAlive),
            "Native pulse split-group trace did not stay within the explicit2-attempt/32-birth bounds");
        using var hasher = new ReplayStateHasher(); byte[] before = hasher.Hash(sim);
        bool bounded = false;
        try { Core(sim); } catch (InvalidOperationException e) when (e.Message.Contains("attempt bound")) { bounded = true; }
        Check(bounded && before.SequenceEqual(hasher.Hash(sim)) && sim.Pellets.Count(p => p.Active) == 32,
            "Over-bound private pulse partially mutated the physical world");
    }
    private static void NoBirth()
    {
        foreach (int kind in new[] { 0, 1, 2 })
        {
            var sim = Scene(kind == 0 ? 32 : 400);
            if (kind == 1) { sim.Bodies[0].Velocity = default; sim.Bodies[0].LastVelocity = default; }
            if (kind == 2) for (int i = 0; i < sim.Pellets.Length; i++) sim.Pellets[i] = new Pellet { Active = true,
                Mass = 14, LifeGeneration = i + 1, Position = new V2(20, 20), Previous = new V2(20, 20) };
            int count = sim.Pellets.Count(p => p.Active), cooldown = CooldownBits(sim); float mass = sim.Bodies[0].Mass;
            TraceBegin(sim); Core(sim); var trace = TraceEnd(sim);
            Check(trace.AttemptCount == 1 && trace.FeedPulseOpened && trace.BirthCount == 0 &&
                sim.Bodies[0].Mass == mass && sim.Pellets.Count(p => p.Active) == count && CooldownBits(sim) == cooldown,
                "Native invalid-mass/motion/capacity pulse fabricated birth, mass loss or a held deadline");
        }
    }

    // Retain the saved before source's explicit 2-second/eight-virus rule identity when
    // comparing Fixtures/native-feed-held-v3-before.json. The actual recorded
    // rows and complete physics/owned hashes are never rewritten/normalized.
    public static string[] CaptureHeldTrace()
    {
        var rows = new List<string>();
        foreach (float mass in new[] { 30f, 400f, 1380f })
        {
            var sim = Scene(mass, respawnProtectionSeconds: 2); var cp = sim.CaptureCheckpoint(); cp.FeedAt[0] = 0; sim.RestoreCheckpoint(cp);
            var owned = new OwnedPredictionSimulation(); using var hasher = new ReplayStateHasher();
            uint ordinal = 1, split = 0, predictedOrdinal = 1;
            for (int frame = 0; frame < 160; frame++)
            {
                if (frame % 8 == 0) { owned.Install(sim.CaptureOwnedState(0)); predictedOrdinal = ordinal; }
                var command = new PlayerCommand { Direction = frame % 40 is >= 17 and < 23 ? default :
                    frame % 40 < 17 ? new V2(1, 0) : new V2(0, 1),
                    Feed = frame % 47 is < 40, Split = frame is 8 or 40 or 95, SplitRatio = .5f,
                    CenteredFeed = frame is >= 48 and < 55, TargetRelativeFeed = frame is >= 120 and < 127 };
                if (command.Split) split++;
                var input = new SimulationActionSource(7, command.Split ? split : 0, 3, ordinal);
                sim.Step([command], [input]); var trace = sim.CaptureActionTrace(0);
                Check(owned.Step(command, sim.Tick, new SimulationActionSource(7, command.Split ? split : 0, 3, predictedOrdinal)),
                    "Before/after held fixture exceeded actual owned step bounds");
                var predicted = owned.CaptureActionTrace();
                rows.Add(string.Join('|', mass.ToString(System.Globalization.CultureInfo.InvariantCulture), frame, sim.Tick,
                    Convert.ToHexString(hasher.Hash(sim)), Digest(sim.CaptureOwnedState(0).Encode()), Digest(owned.Capture().Encode()),
                    TraceDigest(trace), TraceDigest(predicted), CooldownBits(sim)));
                if (trace.FeedPulseOpened) ordinal++;
                if (predicted.FeedPulseOpened) predictedOrdinal++;
            }
        }
        return rows.ToArray();
    }
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string TraceDigest(SimulationActionTrace trace)
    {
        using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
        w.Write(trace.Tick); w.Write(trace.Owner); w.Write(trace.AttemptCount); w.Write(trace.BirthCount);
        for (int i = 0; i < trace.AttemptCount; i++)
        {
            var a = trace.Attempt(i); w.Write((int)a.Kind); w.Write(a.Owner); w.Write(a.SpawnVersion); w.Write(a.AppliedTick);
            w.Write(a.ActionClockMilliseconds); Source(w, a.Source); w.Write(a.FirstBirthIndex); w.Write(a.BirthCount); w.Write(a.FeedPulseOpened);
        }
        for (int i = 0; i < trace.BirthCount; i++)
        {
            var b = trace.Birth(i); w.Write((int)b.Kind); w.Write(b.Owner); w.Write(b.SpawnVersion); w.Write(b.AppliedTick);
            w.Write(b.ActionClockMilliseconds); Source(w, b.Source); w.Write(b.AttemptIndex); w.Write(b.ParentAbsoluteSlot);
            w.Write(b.ParentLifeGeneration); w.Write(b.ChildAbsoluteSlot); w.Write(b.ChildLifeGeneration); w.Write(b.PostStepAlive);
        }
        return Digest(stream.ToArray());
    }
    private static void Source(BinaryWriter w, SimulationActionSource source)
    { w.Write(source.SessionGeneration); w.Write(source.SplitActionSequence); w.Write(source.FeedStreamSequence); w.Write(source.FeedEmissionOrdinal); }
    private static void HeldBeforeSourceFixture()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "native-feed-held-v3-before.json");
        using var expected = JsonDocument.Parse(File.ReadAllText(path));
        var before = expected.RootElement.GetProperty("rows").EnumerateArray().Select(v => v.GetString()).ToArray();
        string[] after = CaptureHeldTrace();
        Check(before.Length == 480 && before.SequenceEqual(after),
            "Held legacy full physics/owned binary/complete action trace differs from actual saved pre-refactor Domain");
    }
}
