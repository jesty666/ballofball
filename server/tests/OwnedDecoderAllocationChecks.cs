using System.Reflection;
using Ball.Domain;

// Functional ownership/format checks only. Allocation measurements live in a
// separate fixed-window old/new harness; no performance claim comes from Run.
public static class OwnedDecoderAllocationChecks
{
    private static int assertions;
    public static void Run()
    {
        assertions = 0;
        foreach (var item in new[] { (GameMode.Free, 60), (GameMode.Teams, 40), (GameMode.Free, 2), (GameMode.Practice, 6) })
        foreach (bool feeds in new[] { false, true })
        {
            var state = Fixture(item.Item1, item.Item2, feeds);
            RoundtripAndIsolation(state);
            DefensiveConstructor(state);
            InvalidAndAtomic(state);
        }
        foreach (bool feeds in new[] { false, true })
        {
            var state = Fixture(GameMode.Teams, 40, feeds, true);
            RoundtripAndIsolation(state); DefensiveConstructor(state); InvalidAndAtomic(state);
        }
        Console.WriteLine("OWNED_DECODER_ALLOCATION_CHECKS PASS assertions=" + assertions +
            " fixtures=10 free60_teams40_custom_teams_and_small real_local_feeds roundtrip_alias_invalid_atomic scope=functional_only_no_allocation_claim");
    }

    public static OwnedSimulationState Fixture(GameMode mode, int players, bool feeds, bool customTeams = false)
    {
        int[]? roster = customTeams ? Enumerable.Range(0,players).Select(i => i / TeamRules.MaxMembersPerTeam * 17 + 3).ToArray() : null;
        var source = new MatchSimulation(new MatchConfig(mode, seed: 4417, duration: 120, players: players,
            foodCount: 0, playerStartMass: 400, uniformStartMass: true, teamIds: roster));
        source.SetHumanControlled(0, true);
        var checkpoint = source.CaptureCheckpoint(); checkpoint.Tick = 100;
        checkpoint.Generation = checkpoint.WorldEntityGeneration = 100;
        Array.Clear(checkpoint.VirusActive);
        var body = checkpoint.Bodies[0]; body.Position = body.Previous = new V2(125,125);
        body.Velocity = body.LastVelocity = new V2(7,-0f); body.Impulse = body.Steering = default; body.MergeAt = 1000;
        checkpoint.Bodies[0] = body; checkpoint.Directions[0] = new V2(1,0);
        source.RestoreCheckpoint(checkpoint);
        var state = source.CaptureOwnedState(0);
        if (!feeds) return state;
        var prediction = new OwnedPredictionSimulation(); prediction.Install(state);
        Check(prediction.Step(new PlayerCommand { Direction = new V2(1,0), Split = true, Feed = true }, state.Tick + 1),
            "Real local action fixture refused its next tick");
        state = prediction.Capture();
        Check(state.FragmentCount == 2 && state.PredictedFeedCount == 2, "Fixture did not produce actual split/feed physics");
        return state;
    }
    private static void Check(bool value, string message)
    { assertions++; if (!value) throw new InvalidOperationException(message); }

    private static void RoundtripAndIsolation(OwnedSimulationState state)
    {
        byte[] expected = state.Encode(), input = (byte[])expected.Clone();
        var decoded = OwnedSimulationStateCodec.Decode(input);
        Check(expected.SequenceEqual(decoded.Encode()), "Decode/Encode altered complete canonical owned bytes");
        Check(OwnedSimulationStateCodec.TryDecode(expected, out var tried) && expected.SequenceEqual(tried.Encode()), "TryDecode changed accepted bytes");
        Array.Fill(input, (byte)0xcc);
        Check(expected.SequenceEqual(decoded.Encode()), "Decoded state retained a mutable input byte buffer");
        var bodies = decoded.CopyBodies(); bodies[0].Mass = float.NaN; bodies[0].Position = new V2(-999, -999);
        var feeds = decoded.CopyPredictedFeeds();
        if (feeds.Length != 0) feeds[0].Mass = float.PositiveInfinity;
        Body value = decoded.GetBody(0); value.Mass = -1;
        if (decoded.PredictedFeedCount != 0) { Pellet pellet = decoded.PredictedFeedAt(0); pellet.Active = false; }
        Check(expected.SequenceEqual(decoded.Encode()), "Public array/struct getter exposed decoded storage");
        for (int i = 0; i < 4; i++)
        {
            var next = OwnedSimulationStateCodec.Decode(expected);
            var nextBodies = next.CopyBodies(); nextBodies[0] = default;
            Check(expected.SequenceEqual(next.Encode()) && expected.SequenceEqual(decoded.Encode()), "Repeated Decode reused or leaked a previous state's arrays");
        }
        var originalKernel = new OwnedPredictionSimulation(); var decodedKernel = new OwnedPredictionSimulation();
        originalKernel.Install(state); decodedKernel.Install(decoded);
        for (int i = 1; i <= 5; i++)
        {
            var command = new PlayerCommand { Direction = i <= 2 ? new V2(0,1) : i <= 4 ? default : new V2(-1,0) };
            bool originalStep = originalKernel.Step(command, originalKernel.Tick + 1), decodedStep = decodedKernel.Step(command, decodedKernel.Tick + 1);
            Check(originalStep == decodedStep && originalKernel.Capture().Encode().SequenceEqual(decodedKernel.Capture().Encode()),
                "Repeated Install/real movement or stop differs after Decode");
        }
        Check(expected.SequenceEqual(decoded.Encode()) && expected.SequenceEqual(state.Encode()), "Kernel Install/Step mutated a retained immutable baseline");
    }

    private static void DefensiveConstructor(OwnedSimulationState state)
    {
        var bodies = state.CopyBodies(); var feeds = state.CopyPredictedFeeds();
        int[] teams = (int[])((int[])typeof(OwnedSimulationState).GetField("teams",BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!).Clone();
        var constructor = typeof(OwnedSimulationState).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single(value => value.IsAssembly);
        // Invoke the existing internal Capture-caller contract, not the new
        // private decoder-only constructor. Supplied arrays remain caller-owned.
        var made = (OwnedSimulationState)constructor.Invoke(new object[] { state.Tick, state.AuthoritativeTick, state.Owner,
            state.PlayerCount, state.SpawnVersion, state.Mode, state.Phase, state.Duration, state.Direction, state.Center, state.MovementTarget,
            state.RespawnAt, state.ProtectionUntil, state.FeedAt, state.PlayerMass, state.AuthoritativeBallCount, state.FragmentCount,
            state.CollisionFragmentCount, state.HumanControlled, state.AuthoritativeBallCountKnown, state.AuthoritativeHydrating,
            state.Generation, state.WorldEntityGeneration, state.FoodVersion, bodies, feeds, teams, state.FeedStopsAtBoundary });
        byte[] before = made.Encode();
        Check(before.SequenceEqual(state.Encode()), "Existing internal constructor field/byte contract changed");
        bodies[0].Mass = float.NaN; Array.Fill(teams, -1); if (feeds.Length != 0) feeds[0].Mass = -1;
        Check(before.SequenceEqual(made.Encode()), "Existing internal constructor stopped defensively copying input arrays");
    }

    private static void InvalidAndAtomic(OwnedSimulationState state)
    {
        byte[] bytes = state.Encode(); var kernel = new OwnedPredictionSimulation(); kernel.Install(state);
        byte[] before = kernel.Capture().Encode();
        foreach (byte[] invalid in InvalidFixtures(bytes))
        {
            Check(!OwnedSimulationStateCodec.TryDecode(invalid, out var rejected) && rejected is null, "Malformed owned bytes accepted");
            bool failed = false;
            try { kernel.Install(OwnedSimulationStateCodec.Decode(invalid)); }
            catch (InvalidDataException) { failed = true; }
            Check(failed && before.SequenceEqual(kernel.Capture().Encode()), "Rejected Decode/Install changed the live kernel");
        }
    }
    public static IEnumerable<byte[]> InvalidFixtures(byte[] bytes)
    {
        yield return Array.Empty<byte>(); yield return bytes[..7]; yield return bytes[..^1];
        yield return bytes.Concat(new byte[] { 0 }).ToArray(); yield return new byte[OwnedSimulationStateCodec.MaxEncodedBytes + 1];
        foreach (var mutation in new (int Offset, byte[] Bytes)[] {
            (0, BitConverter.GetBytes(0)), (4, BitConverter.GetBytes(OwnedSimulationState.CodecVersion + 1)),
            (8, BitConverter.GetBytes(MatchSimulation.PhysicsRevision + 1)), (12, BitConverter.GetBytes(-1)),
            (20, BitConverter.GetBytes(-1)), (24, BitConverter.GetBytes(65)), (40, BitConverter.GetBytes(float.NaN)),
            (44, BitConverter.GetBytes(float.PositiveInfinity)), (52, BitConverter.GetBytes(float.NegativeInfinity)),
            (80, BitConverter.GetBytes(float.NaN)), (96, new byte[] { 2 }),
            (111, BitConverter.GetBytes(17)), (124, BitConverter.GetBytes(float.NaN)) })
        {
            var invalid = (byte[])bytes.Clone(); mutation.Bytes.CopyTo(invalid, mutation.Offset); yield return invalid;
        }
        // n=128 is legal only when sufficient complete feed records follow;
        // a malformed length must not let the decoder adopt a partial array.
        int feedCountOffset = 115 + 16 * 69;
        var feeds = (byte[])bytes.Clone(); BitConverter.GetBytes(129).CopyTo(feeds, feedCountOffset); yield return feeds;
        int players = BitConverter.ToInt32(bytes,24), teamCountOffset = bytes.Length - players * 4 - 4;
        var teams = (byte[])bytes.Clone(); BitConverter.GetBytes(players + 1).CopyTo(teams,teamCountOffset); yield return teams;
    }
}
