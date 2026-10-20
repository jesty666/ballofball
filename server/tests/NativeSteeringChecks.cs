using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ball.Domain;
using Ball.RoomServer;

public static class NativeSteeringChecks
{
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };
    private static readonly (InteractionSchedule Interactions, DecayPolicy Decay)[] Policies = {
        (InteractionSchedule.LegacyGlobal, DecayPolicy.Legacy),
        (InteractionSchedule.MainPerBallV1, DecayPolicy.Legacy),
        (InteractionSchedule.LegacyGlobal, DecayPolicy.SporeFloor30),
        (InteractionSchedule.MainPerBallV1, DecayPolicy.SporeFloor30)
    };
    private static readonly PlayerCommand Keep = new() { KeepLastDirection = true };

    public static void Run()
    {
        using var golden = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "native-steering-golden.json")));
        CheckDecoder(golden.RootElement);
        CheckCommandRejection();
        CheckNativeMotion(golden.RootElement.GetProperty("motion"));
        CheckOwnedParity();
        CheckCheckpointAndBaseline();
        CheckOwnedCodec();
        CheckFrameCodecAndReplay();
        CheckSteeringLifetime();
        CheckRoomPersistence().GetAwaiter().GetResult();
        Console.WriteLine("NATIVE_STEERING_CHECKS PASS native_oracle_pairs=36461 two_fragment_native_ticks=16 four_policy_owned_parity " +
            "atomic_commands checkpoint_hash_trailer owned_codec4 frame4 replay_power_reset lifecycle room_formats1_2_3");
    }

    private static PlayerCommand Native(int way, int power) => new() {
        HasNativeSteering = true, NativeWay = way, NativePower = power, Direction = NativeSteeringRules.DecodeDirection(way, power)
    };
    private static MatchConfig Config(InteractionSchedule interactions = InteractionSchedule.LegacyGlobal,
        DecayPolicy decay = DecayPolicy.Legacy, bool stops = true) =>
        new(GameMode.Free, seed: 1973, players: 2, foodCount: 0, playerStartMass: 100, uniformStartMass: true,
            minimumViruses: 0, dynamicFeedExpansion: false, feedStopsAtBoundary: stops, interactions: interactions, decay: decay);
    private static MatchSimulation World(MatchConfig? config = null)
    {
        var simulation = new MatchSimulation(config ?? Config());
        for (int owner = 0; owner < simulation.Config.Players; owner++) simulation.SetHumanControlled(owner, true);
        return simulation;
    }
    private static void Step(MatchSimulation simulation, PlayerCommand command) => simulation.Step(new[] { command, Keep });

    private static void CheckDecoder(JsonElement golden)
    {
        using var bytes = new MemoryStream(); using var writer = new BinaryWriter(bytes);
        int pairs = 0;
        for (int way = 0; way <= 360; way++) for (int power = 0; power <= 100; power++)
        {
            Check(NativeSteeringRules.IsValidPair(way, power), "Legal native pair rejected");
            V2 direction = NativeSteeringRules.DecodeDirection(way, power);
            writer.Write(NativeSteeringRules.GetPowerRaw(power));
            writer.Write(checked((int)(direction.X * 1048576f)));
            writer.Write(checked((int)(direction.Y * 1048576f)));
            NativeSteeringRules.ValidateCommand(Native(way, power)); pairs++;
        }
        writer.Flush();
        Check(pairs == golden.GetProperty("pairs").GetInt32() &&
            Convert.ToHexString(SHA256.HashData(bytes.ToArray())).Equals(golden.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase),
            "All-pair managed decode differs from independent original ARM64 memory reads");
        foreach (var row in golden.GetProperty("wire_cases").EnumerateArray())
        {
            V2 value = NativeSteeringRules.DecodeDirection(row.GetProperty("way").GetInt32(), row.GetProperty("power").GetInt32());
            Check(Bits(value, Vector(row, "move_vec_raw")), "Frozen native decoder case changed");
        }
        Check(NativeSteeringRules.GetPowerRaw(100) == 1048500 && Bits(NativeSteeringRules.DecodeDirection(360, 100), new V2()),
            "Way360 must preserve independent power and an exact zero vector");
        Check(NativeSteeringRules.DecodeDirection(30, 1).Y * 1048576f == -5243, "Negative products lost arithmetic-shift floor");
        foreach (var pair in new[] { (-1, 0), (361, 0), (0, -1), (0, 101), (65535, 65535) })
        {
            Check(!NativeSteeringRules.IsValidPair(pair.Item1, pair.Item2), "Malformed native pair accepted");
            Reject<ArgumentOutOfRangeException>(() => NativeSteeringRules.DecodeDirection(pair.Item1, pair.Item2), "Malformed pair decoded");
        }
        foreach (int power in new[] { -2, 1, 1048501, int.MaxValue })
            Check(!NativeSteeringRules.IsValidPowerRaw(power), "Noncanonical scalar power accepted");
        Check(NativeSteeringRules.IsValidPowerRaw(-1) && NativeSteeringRules.IsValidPowerRaw(0), "Absent or stopped scalar rejected");
    }

    private static void CheckCommandRejection()
    {
        var simulation = World(); Step(simulation, Native(329, 1));
        var invalid = new List<PlayerCommand>();
        var changed = Native(30, 1); changed.Direction.Y = MathF.BitIncrement(changed.Direction.Y); invalid.Add(changed);
        changed = Native(360, 100); changed.KeepLastDirection = true; invalid.Add(changed);
        invalid.Add(new PlayerCommand { NativeWay = 30 });
        invalid.Add(new PlayerCommand { NativePower = 1 });
        changed = Native(0, 1); changed.NativePower = 101; invalid.Add(changed);
        foreach (var command in invalid)
        {
            byte[] before = Hash(simulation);
            Reject<ArgumentException>(() => simulation.Step(new[] { Native(0, 100), command }), "Invalid second selected command accepted");
            Check(before.SequenceEqual(Hash(simulation)), "Invalid batch partially advanced authority");
            Reject<ArgumentException>(() => simulation.Step(command), "Invalid local command accepted");
            Check(before.SequenceEqual(Hash(simulation)), "Invalid local command partially advanced authority");
            var predictor = new OwnedPredictionSimulation(); predictor.Install(simulation.CaptureOwnedState(0));
            byte[] ownedBefore = predictor.Capture().Encode();
            Reject<ArgumentException>(() => predictor.Step(command, predictor.Tick + 1), "Invalid owned command accepted");
            Check(ownedBefore.SequenceEqual(predictor.Capture().Encode()), "Invalid owned command mutated prediction");
        }
        Step(simulation, Native(30, 1));
        Check(Bits(simulation.CaptureOwnedState(0).Direction, NativeSteeringRules.DecodeDirection(30, 1)), "Native power1 was normalized or suppressed");
        Step(simulation, Keep);
        Check(simulation.GetNativePowerRaw(0) == 10485, "KEEP discarded native scalar");
        Step(simulation, new PlayerCommand { Direction = new V2(.25f, .5f) });
        Check(simulation.GetNativePowerRaw(0) == -1, "Raw SET retained native scalar");
        Step(simulation, Native(360, 100)); Step(simulation, new PlayerCommand());
        Check(simulation.GetNativePowerRaw(0) == -1 && Bits(simulation.CaptureOwnedState(0).Direction, new V2()), "STOP did not clear both fields");
    }

    private static MatchSimulation TwoFragments(MatchConfig config, JsonElement? initial = null)
    {
        var simulation = World(config); var checkpoint = simulation.CaptureCheckpoint();
        for (int slot = 0; slot < checkpoint.Bodies.Length; slot++) checkpoint.Bodies[slot].Active = false;
        var positions = new[] { new V2(119, 125), new V2(131, 125), new V2(200, 200) };
        if (initial.HasValue) positions = initial.Value.GetProperty("balls").EnumerateArray().Select(b => Vector(b, "position_raw")).ToArray();
        for (int index = 0; index < 3; index++)
        {
            int owner = index == 2 ? 1 : 0, slot = index == 2 ? 16 : index;
            checkpoint.Bodies[slot] = new Body { Active = true, Owner = owner, ExternalId = index == 1 ? 10 : owner + 1,
                Mass = index == 2 ? 100 : 50, Position = positions[index], Previous = positions[index], MergeAt = 60,
                Generation = ++checkpoint.Generation, OrderKey = config.Interactions == InteractionSchedule.MainPerBallV1 ? (ulong)index + 1 : 0 };
        }
        checkpoint.NextBallOrderKey = config.Interactions == InteractionSchedule.MainPerBallV1 ? 1ul << 32 : 0;
        checkpoint.PlayerMass[0] = checkpoint.PlayerMass[1] = 100;
        checkpoint.FragmentCounts[0] = checkpoint.CollisionFragmentCounts[0] = 2;
        checkpoint.FragmentCounts[1] = checkpoint.CollisionFragmentCounts[1] = 1;
        checkpoint.Centers[0] = checkpoint.MovementTargets[0] = new V2(125, 125);
        checkpoint.Centers[1] = checkpoint.MovementTargets[1] = new V2(200, 200);
        simulation.RestoreCheckpoint(checkpoint); return simulation;
    }

    private static void CheckNativeMotion(JsonElement motion)
    {
        float nativeEnd = 0, stoppedEnd = 0;
        foreach (var row in motion.GetProperty("cases").EnumerateArray())
        {
            var simulation = TwoFragments(Config(), row.GetProperty("initial"));
            var input = row.GetProperty("input"); var command = Native(input.GetProperty("way").GetInt32(), input.GetProperty("power").GetInt32());
            float maxPosition = 0, maxVelocity = 0;
            foreach (var tick in row.GetProperty("ticks").EnumerateArray())
            {
                Step(simulation, tick.GetProperty("tick").GetInt32() == 1 ? command : Keep);
                foreach (var body in tick.GetProperty("balls").EnumerateArray().Where(b => b.GetProperty("id").GetInt32() != 2))
                {
                    Body actual = simulation.Bodies[body.GetProperty("id").GetInt32() == 1 ? 0 : 1];
                    maxPosition = Math.Max(maxPosition, (actual.Position - Vector(body, "position_raw")).Length);
                    maxVelocity = Math.Max(maxVelocity, (actual.Velocity - Vector(body, "velocity_raw")).Length);
                }
            }
            // Domain integrates singles; the oracle executes the original Q20 instructions.
            Check(maxPosition < .0005f && maxVelocity < .0011f, $"Two-fragment native motion differs: {row.GetProperty("name")} pos={maxPosition:G6} velocity={maxVelocity:G6}");
            if (command.NativePower == 100) nativeEnd = simulation.Bodies[0].Position.X; else stoppedEnd = simulation.Bodies[0].Position.X;
            Console.WriteLine($"NATIVE_STEERING_MOTION case={row.GetProperty("name")} position_error={maxPosition:G6} velocity_error={maxVelocity:G6}");
        }
        Check(nativeEnd - stoppedEnd > .7f, "Way360 positive power collapsed into STOP convergence");
    }

    private static void CheckOwnedParity()
    {
        foreach (var policy in Policies)
        {
            var authority = TwoFragments(Config(policy.Interactions, policy.Decay));
            Step(authority, Native(360, 100));
            var predictor = new OwnedPredictionSimulation(); predictor.Install(OwnedSimulationState.Decode(authority.CaptureOwnedState(0).Encode()));
            var commands = new[] { Keep, Keep, Native(329, 1), Keep, new PlayerCommand(), Native(30, 100),
                new PlayerCommand { Direction = new V2(.27f, .13f) }, Native(360, 100), Keep, Keep };
            foreach (var command in commands)
            {
                Step(authority, command); Check(predictor.Step(command, predictor.Tick + 1), "Native owned next step rejected");
                Check(Physical(authority.CaptureOwnedState(0)).SequenceEqual(Physical(predictor.Capture())), "Native full/owned physics diverged for " + policy);
            }
            predictor.Install(authority.CaptureOwnedState(1));
            Check(predictor.Capture().NativePowerRaw == -1, "Owned kernel reuse leaked another owner's native scalar");
        }
    }

    private static void CheckCheckpointAndBaseline()
    {
        foreach (var policy in Policies)
        {
            var simulation = TwoFragments(Config(policy.Interactions, policy.Decay)); Step(simulation, Native(360, 100));
            var checkpoint = JsonSerializer.Deserialize<MatchSimulationCheckpoint>(JsonSerializer.Serialize(simulation.CaptureCheckpoint(), Json), Json)!;
            var restored = World(simulation.Config); restored.RestoreCheckpoint(checkpoint);
            Check(Hash(simulation).SequenceEqual(Hash(restored)) && Hash(simulation).SequenceEqual(Hash(simulation.Config, checkpoint)), "Checkpoint omitted native scalar from hash");
            var baseline = SimulationBaseline.Capture(simulation, 5, 1); var bytes = baseline.Encode();
            var decoded = SimulationBaseline.Decode(bytes);
            Check(bytes.SequenceEqual(decoded.Encode()) && Hash(decoded.Restore()).SequenceEqual(Hash(simulation)), "Baseline lost native scalar");
            for (int tick = 0; tick < 5; tick++) { Step(simulation, Keep); Step(restored, Keep); }
            Check(Hash(simulation).SequenceEqual(Hash(restored)), "Native checkpoint continuation differs");
            var omitted = simulation.CaptureCheckpoint(); omitted.NativePowerRaw = null;
            Check(!Hash(simulation).SequenceEqual(Hash(simulation.Config, omitted)), "Hash ignored independent power at vector zero");
            restored.RestoreCheckpoint(omitted); Check(restored.GetNativePowerRaw(0) == -1, "Old missing scalar did not reset reused state");
            var raw = World(simulation.Config); var legacyJson = JsonSerializer.SerializeToNode(raw.CaptureCheckpoint(), Json)!.AsObject(); legacyJson.Remove("NativePowerRaw");
            restored.RestoreCheckpoint(legacyJson.Deserialize<MatchSimulationCheckpoint>(Json)!);
            Check(Hash(raw).SequenceEqual(Hash(restored)), "Missing old checkpoint field changed historical raw bytes");
            var mutations = new Action<MatchSimulationCheckpoint>[] {
                c => c.NativePowerRaw = new[] { 1048500 }, c => c.NativePowerRaw![0] = -2,
                c => c.NativePowerRaw![0] = 1, c => c.NativePowerRaw![0] = 1048501,
                c => c.NativePowerRaw = new[] { -1, -1 }, c => c.HumanControlled[0] = false
            };
            foreach (var mutate in mutations)
            {
                var invalid = simulation.CaptureCheckpoint(); mutate(invalid); byte[] before = Hash(restored);
                Reject<ArgumentException>(() => restored.RestoreCheckpoint(invalid), "Malformed native checkpoint accepted");
                Check(before.SequenceEqual(Hash(restored)), "Malformed native checkpoint partially installed");
            }
            // The baseline stores its digest before state; the native trailer is last.
            const int trailerLength = 20; int trailer = bytes.Length - trailerLength;
            Check(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(trailer)) == 0x3154534e, "Native baseline trailer layout changed");
            foreach (int offset in new[] { 0, 4, 8, 12 })
            {
                byte[] invalid = (byte[])bytes.Clone(); BinaryPrimitives.WriteInt32LittleEndian(invalid.AsSpan(trailer + offset), int.MaxValue);
                Reject<InvalidDataException>(() => SimulationBaseline.Decode(invalid), "Malformed native baseline trailer accepted");
            }
            Reject<InvalidDataException>(() => SimulationBaseline.Decode(bytes[..^1]), "Truncated native baseline accepted");
            Reject<InvalidDataException>(() => SimulationBaseline.Decode(bytes.Concat(new byte[] { 0 }).ToArray()), "Trailing native baseline byte accepted");
        }
    }

    private static void CheckOwnedCodec()
    {
        foreach (var policy in Policies)
        {
            var simulation = World(Config(policy.Interactions, policy.Decay)); Step(simulation, Native(360, 100));
            byte[] bytes = simulation.CaptureOwnedState(0).Encode();
            Check(BitConverter.ToInt32(bytes, 4) == 4, "Native owned image did not select codec4");
            var decoded = OwnedSimulationState.Decode(bytes);
            Check(decoded.NativePowerRaw == 1048500 && bytes.SequenceEqual(decoded.Encode()), "Codec4 scalar did not roundtrip");
            foreach (int value in new[] { -1, -2, 1, 1048501 })
            {
                byte[] invalid = (byte[])bytes.Clone(); BinaryPrimitives.WriteInt32LittleEndian(invalid.AsSpan(invalid.Length - 4), value);
                Reject<InvalidDataException>(() => OwnedSimulationState.Decode(invalid), "Noncanonical codec4 scalar accepted");
            }
            Reject<InvalidDataException>(() => OwnedSimulationState.Decode(bytes[..^1]), "Truncated codec4 accepted");
            Reject<InvalidDataException>(() => OwnedSimulationState.Decode(bytes.Concat(new byte[] { 0 }).ToArray()), "Trailing codec4 bytes accepted");
            Step(simulation, new PlayerCommand()); byte[] raw = simulation.CaptureOwnedState(0).Encode();
            int expected = policy == Policies[0] ? 2 : 3;
            Check(BitConverter.ToInt32(raw, 4) == expected && OwnedSimulationState.Decode(raw).NativePowerRaw == -1, "Raw owned codec compatibility changed");
        }
        Check(BitConverter.ToInt32(World(Config(stops: false)).CaptureOwnedState(0).Encode(), 4) == 1, "Raw codec1 changed");
    }

    private static void CheckFrameCodecAndReplay()
    {
        var simulation = World(); using var recorder = new SimulationFrameRecorder(simulation, 7, 1);
        using var replay = new ConfirmedSimulationReplay(7); Check(replay.InstallBaseline(recorder.CaptureBaseline()), "Native replay baseline rejected");
        var native = recorder.Step(new[] { Native(360, 100), Keep });
        byte[] frameBytes = native.Encode();
        Check(BitConverter.ToInt32(frameBytes, 4) == 4, "Native selected command did not select frame4");
        var decoded = SimulationFrame.Decode(frameBytes);
        Check(frameBytes.SequenceEqual(decoded.Encode()) && decoded.Command(0).HasNativeSteering && decoded.Command(0).NativeWay == 360,
            "Frame4 lost the native pair");
        Check(replay.Receive(decoded).Disposition == SimulationReplayDisposition.Applied, "Native frame replay failed");
        simulation.SetHumanControlled(0, false); simulation.SetHumanControlled(0, true);
        var reset = recorder.Step(new[] { Keep, Keep });
        Check(reset.ControlDirectionReset(0), "Recorder missed zero-vector power reset between steps");
        Check(replay.Receive(SimulationFrame.Decode(reset.Encode())).Disposition == SimulationReplayDisposition.Applied &&
            replay.PhysicsHash.SequenceEqual(Hash(simulation)), "Recorded scalar reset did not replay exactly");
        foreach (var command in new[] { Native(329, 1), Keep, new PlayerCommand(), Native(30, 100) })
        {
            var frame = recorder.Step(new[] { command, Keep });
            Check(replay.Receive(SimulationFrame.Decode(frame.Encode())).Disposition == SimulationReplayDisposition.Applied, "Native replay continuation failed");
        }
        int tail = frameBytes.Length - 10;
        foreach (int offset in new[] { 1, 5 })
        {
            byte[] invalid = (byte[])frameBytes.Clone(); BinaryPrimitives.WriteInt32LittleEndian(invalid.AsSpan(tail + offset), int.MaxValue);
            Reject<InvalidDataException>(() => SimulationFrame.Decode(invalid), "Malformed frame4 pair accepted");
        }
        byte[] emptyNative = frameBytes[..tail].Concat(new byte[2]).ToArray();
        Reject<InvalidDataException>(() => SimulationFrame.Decode(emptyNative), "Frame4 with no native command accepted");
        Reject<InvalidDataException>(() => SimulationFrame.Decode(frameBytes[..^1]), "Truncated frame4 accepted");
        Reject<InvalidDataException>(() => SimulationFrame.Decode(frameBytes.Concat(new byte[] { 0 }).ToArray()), "Trailing frame4 bytes accepted");
        for (int format = 1; format <= 3; format++)
        {
            var command = new PlayerCommand { Direction = new V2(.3f, .2f), FeedClick = format == 2, FastHeldFeed = format == 3,
                FeedClickDirection = format == 2 ? new V2(.25f, -.5f) : new V2(), FeedClickMilliseconds = format == 2 ? 1234 : 0 };
            var raw = new SimulationFrame(3, 1, 0, new[] { command }, new[] { true }, new SimulationInputIdentity[1], new byte[32], new byte[32], new byte[32]);
            Check(raw.Encode().SequenceEqual(FrozenRawFrame(raw, format)), "Legacy raw frame bytes changed for format" + format);
            Check(!SimulationFrame.Decode(raw.Encode()).Command(0).HasNativeSteering, "Legacy frame acquired native metadata");
        }
    }

    private static void CheckSteeringLifetime()
    {
        var simulation = World(); Step(simulation, Native(360, 100));
        var dead = simulation.CaptureCheckpoint();
        for (int slot = 0; slot < 16; slot++) dead.Bodies[slot].Active = false;
        dead.PlayerMass[0] = 0; dead.FragmentCounts[0] = dead.CollisionFragmentCounts[0] = 0; dead.RespawnAt[0] = -1;
        simulation.RestoreCheckpoint(dead); int spawn = simulation.SpawnVersions[0];
        for (int tick = 0; tick < 80; tick++) Step(simulation, Keep);
        Check(simulation.SpawnVersions[0] > spawn && simulation.GetNativePowerRaw(0) == 1048500, "Death/respawn lost historical retained steering");
        simulation.SetHumanControlled(0, false);
        Check(simulation.GetNativePowerRaw(0) == -1, "Human-to-AI transition retained native power");
        Step(simulation, Keep); Check(simulation.GetNativePowerRaw(0) == -1, "AI acquired a native override");
        simulation.SetHumanControlled(0, true); Check(simulation.GetNativePowerRaw(0) == -1, "AI-to-human transition retained power");
        var training = new MatchSimulation(TrainingCampRules.CreateConfiguration()); training.Step(Native(360, 100));
        training.ResetTrainingScore(); training.ClearTrainingFragments();
        Check(training.GetNativePowerRaw(0) == 1048500, "Training score/fragment controls changed retained movement");
    }

    private static async Task CheckRoomPersistence()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ball-native-steering-" + Guid.NewGuid().ToString("N"));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { IncludeFields = true, IgnoreReadOnlyProperties = true };
        try
        {
            await using var store = new RoomCheckpointStore(directory);
            var raw = World(); var native = World(); Step(native, Native(360, 100));
            RoomSpec Spec(string id) => new(id, id, 1, "free", 2, 0, 100, []);
            store.Enqueue(Spec("RAW1"), raw.CaptureCheckpoint());
            store.Enqueue(Spec("RAW2"), raw.CaptureCheckpoint(), new RoomAdmissionCheckpoint());
            store.Enqueue(Spec("NATIVE3"), native.CaptureCheckpoint(), new RoomAdmissionCheckpoint());
            store.Enqueue(Spec("NATIVE-SIM3"), native.CaptureCheckpoint());
            await store.FlushAsync();
            var loaded = store.LoadAll().ToDictionary(e => e.Spec.RoomId);
            Check(loaded.Count == 4 && loaded["RAW1"].FormatVersion == 1 && loaded["RAW2"].FormatVersion == 2 &&
                loaded["NATIVE3"].FormatVersion == 3 && loaded["NATIVE-SIM3"].FormatVersion == 3, "Room checkpoint envelope version selection changed");
            var restored = World(); restored.RestoreCheckpoint(loaded["NATIVE3"].Checkpoint);
            Check(Hash(restored).SequenceEqual(Hash(native)), "Room checkpoint lost native movement");
            var invalid = native.CaptureCheckpoint(); invalid.NativePowerRaw![0] = 1;
            Reject<ArgumentException>(() => store.Enqueue(Spec("INVALID"), invalid), "Room queued malformed native state");
            foreach (int version in new[] { 1, 2, 3 })
            {
                var envelope = new RoomCheckpointEnvelope { FormatVersion = version, Spec = Spec("BAD" + version), Checkpoint = native.CaptureCheckpoint(), Admission = new RoomAdmissionCheckpoint() };
                if (version == 3) envelope.Checkpoint.NativePowerRaw = new[] { -1, -1 };
                File.WriteAllText(Path.Combine(directory, "bad" + version + ".json"), JsonSerializer.Serialize(envelope, options));
            }
            Check(store.LoadAll().Count == 4, "Room loaded downgraded or noncanonical native envelope");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static byte[] FrozenRawFrame(SimulationFrame frame, int format)
    {
        using var stream = new MemoryStream(124 + 40 * frame.PlayerCount); using var w = new BinaryWriter(stream);
        w.Write(0x31465243u); w.Write(format); w.Write(frame.Epoch); w.Write(frame.BaselineId); w.Write(frame.BeforeTick); w.Write(frame.AfterTick);
        w.Write(frame.ConfigurationFingerprint); w.Write(frame.BeforeHash); w.Write(frame.AfterHash); w.Write(frame.PlayerCount);
        for (int owner = 0; owner < frame.PlayerCount; owner++)
        {
            var c = frame.Command(owner); Write(w, c.Direction); w.Write(c.Split); w.Write(c.Feed); w.Write(c.HasSplitDirection); Write(w, c.SplitDirection);
            w.Write(c.KeepLastDirection); w.Write(c.CenteredFeed); w.Write(c.TargetRelativeFeed); w.Write(c.SplitRatio);
            if (format >= 2) { w.Write(c.FeedClick); Write(w, c.FeedClickDirection); w.Write(c.FeedClickMilliseconds); }
            if (format >= 3) w.Write(c.FastHeldFeed);
            w.Write(frame.HumanControlled(owner)); w.Write(frame.ControlDirectionReset(owner)); var id = frame.InputIdentity(owner);
            w.Write(id.SessionGeneration); w.Write(id.ControlSequence); w.Write(id.ActionSequence);
        }
        w.Flush(); return format == 1 ? stream.GetBuffer() : stream.ToArray();
    }
    private static byte[] Physical(OwnedSimulationState state)
    {
        using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
        w.Write(state.Tick); w.Write(state.SpawnVersion); w.Write(state.FragmentCount); w.Write(state.CollisionFragmentCount);
        w.Write(state.NativePowerRaw); w.Write(state.PlayerMass); w.Write(state.FeedAt); w.Write(state.RespawnAt); w.Write(state.ProtectionUntil);
        Write(w, state.Direction); Write(w, state.Center); Write(w, state.MovementTarget); w.Write(state.NextBallOrderKey);
        foreach (var body in state.CopyBodies())
        {
            w.Write(body.Active); w.Write(body.Owner); w.Write(body.ExternalId); w.Write(body.Generation); w.Write(body.OrderKey); w.Write(body.Mass); w.Write(body.MergeAt);
            Write(w, body.Position); Write(w, body.Previous); Write(w, body.Impulse); Write(w, body.Velocity); Write(w, body.LastVelocity); Write(w, body.Steering);
        }
        w.Flush(); return stream.ToArray();
    }
    private static void Write(BinaryWriter writer, V2 value) { writer.Write(value.X); writer.Write(value.Y); }
    private static V2 Vector(JsonElement row, string field) => new(row.GetProperty(field)[0].GetInt64() / 1048576f, row.GetProperty(field)[1].GetInt64() / 1048576f);
    private static bool Bits(V2 a, V2 b) => BitConverter.SingleToInt32Bits(a.X) == BitConverter.SingleToInt32Bits(b.X) && BitConverter.SingleToInt32Bits(a.Y) == BitConverter.SingleToInt32Bits(b.Y);
    private static byte[] Hash(MatchSimulation simulation) { using var hasher = new ReplayStateHasher(); return hasher.Hash(simulation); }
    private static byte[] Hash(MatchConfig config, MatchSimulationCheckpoint checkpoint) { using var hasher = new ReplayStateHasher(); return hasher.Hash(config, checkpoint); }
    private static void Reject<T>(Action action, string reason) where T : Exception { try { action(); } catch (T) { return; } throw new InvalidOperationException(reason); }
    private static void Check(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
}
