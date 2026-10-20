using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ball.Domain;

public static class PhysicsPolicyChecks
{
    private static readonly JsonSerializerOptions CheckpointJson = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };
    private static readonly (InteractionSchedule Interactions, DecayPolicy Decay)[] Policies = {
        (InteractionSchedule.LegacyGlobal, DecayPolicy.Legacy),
        (InteractionSchedule.MainPerBallV1, DecayPolicy.Legacy),
        (InteractionSchedule.LegacyGlobal, DecayPolicy.SporeFloor30),
        (InteractionSchedule.MainPerBallV1, DecayPolicy.SporeFloor30)
    };

    public static void Run()
    {
        CheckConfiguration();
        CheckCheckpointPolicies();
        CheckCheckpointOrderValidation();
        CheckLegacyOwnedBytes();
        CheckOwnedPolicies();
        CheckOwnedAuthorityParity();
        CheckOwnedWireRejection();
        CheckReplayPoliciesAndOrderHash();
        CheckTrainingReplay();
        Console.WriteLine("PHYSICS_POLICY_CHECKS PASS legacy_defaults independent_fingerprints checkpoint_policy_atomicity " +
            "live_order_identity inactive_history next_counter codec1_2_frozen_bytes codec3_roundtrip malformed_tail " +
            "owned_config_closure four_policy_full_owned_parity replay_policy_suffixes full_order_hash training_flag_stationary_target");
    }

    private static MatchConfig Config(InteractionSchedule interactions = InteractionSchedule.LegacyGlobal,
        DecayPolicy decay = DecayPolicy.Legacy, bool stops = true) =>
        new(GameMode.Free, seed: 1973, players: 2, foodCount: 0, playerStartMass: 250, uniformStartMass: true,
            feedStopsAtBoundary: stops, minimumViruses: 0, dynamicFeedExpansion: false, interactions: interactions, decay: decay);

    private static MatchSimulation World(MatchConfig config, bool split = false)
    {
        var simulation = new MatchSimulation(config);
        for (int owner = 0; owner < config.Players; owner++) simulation.SetHumanControlled(owner, true);
        if (split)
        {
            var commands = new PlayerCommand[config.Players];
            commands[0] = new PlayerCommand { Direction = new V2(1, 0) };
            simulation.Step(commands);
            commands[0] = new PlayerCommand { Direction = new V2(1, 0), Split = true, SplitRatio = .5f };
            simulation.Step(commands);
            Check(simulation.CaptureOwnedState(0).FragmentCount == 2, "Order fixture did not create two real owned balls");
        }
        return simulation;
    }

    private static void CheckConfiguration()
    {
        var defaults = new MatchConfig(GameMode.Free, seed: 1973, players: 2, foodCount: 0, playerStartMass: 250,
            uniformStartMass: true, minimumViruses: 0, dynamicFeedExpansion: false);
        Check(defaults.Interactions == InteractionSchedule.LegacyGlobal && defaults.Decay == DecayPolicy.Legacy,
            "Unmarked configurations no longer select historical physics");
        Check(Fingerprint(defaults).SequenceEqual(Fingerprint(Config())), "Explicit legacy policies changed default configuration bytes");
        foreach (int invalid in new[] { -1, 2, int.MaxValue })
        {
            Reject<ArgumentOutOfRangeException>(() => Config((InteractionSchedule)invalid), "Unknown interaction policy accepted");
            Reject<ArgumentOutOfRangeException>(() => Config(decay: (DecayPolicy)invalid), "Unknown decay policy accepted");
        }
        var fingerprints = Policies.Select(p => Convert.ToHexString(Fingerprint(Config(p.Interactions, p.Decay)))).ToArray();
        Check(fingerprints.Distinct().Count() == 4, "Interaction and decay policies are not independent configuration inputs");
        foreach (bool stops in new[] { false, true })
            Check(Fingerprint(Config(stops: stops)).SequenceEqual(SimulationStateCodec.Digest(FrozenLegacyConfiguration(stops))),
                "Legacy replay configuration changed its published field order or rule tag");
    }

    private static void CheckCheckpointPolicies()
    {
        var legacy = World(Config());
        JsonObject oldJson = JsonSerializer.SerializeToNode(legacy.CaptureCheckpoint(), CheckpointJson)!.AsObject();
        oldJson.Remove("InteractionSchedule"); oldJson.Remove("DecayPolicy"); oldJson.Remove("NextBallOrderKey");
        var unmarked = oldJson.Deserialize<MatchSimulationCheckpoint>(CheckpointJson)!;
        Check(unmarked.InteractionSchedule is null && unmarked.DecayPolicy is null && unmarked.NextBallOrderKey == 0,
            "Missing checkpoint fields did not retain legacy defaults");
        var restored = World(Config()); restored.RestoreCheckpoint(unmarked);
        Check(Hash(legacy).SequenceEqual(Hash(restored)), "An unmarked historical checkpoint changed physics");
        Check(restored.CaptureOwnedState(0).NextBallOrderKey == 1 && restored.Bodies.All(body => body.OrderKey == 0),
            "Historical checkpoint did not reconstruct canonical legacy owned order state");

        foreach (var sourcePolicy in Policies)
        {
            var sourceConfig = Config(sourcePolicy.Interactions, sourcePolicy.Decay);
            var source = World(sourceConfig);
            var checkpoint = source.CaptureCheckpoint();
            Check((checkpoint.InteractionSchedule ?? 0) == (int)sourcePolicy.Interactions &&
                (checkpoint.DecayPolicy ?? 0) == (int)sourcePolicy.Decay, "Checkpoint omitted its selected physics policies");
            var copy = JsonSerializer.Deserialize<MatchSimulationCheckpoint>(JsonSerializer.Serialize(checkpoint, CheckpointJson), CheckpointJson)!;
            var matching = World(sourceConfig); matching.RestoreCheckpoint(copy);
            Check(Hash(source).SequenceEqual(Hash(matching)), "Checkpoint policy roundtrip changed physics");
            foreach (var targetPolicy in Policies.Where(p => p != sourcePolicy))
            {
                var target = World(Config(targetPolicy.Interactions, targetPolicy.Decay));
                byte[] before = Hash(target);
                Reject<ArgumentException>(() => target.RestoreCheckpoint(copy), "Mismatched checkpoint physics policy accepted");
                Check(before.SequenceEqual(Hash(target)), "Policy rejection partially replaced the live simulation");
            }
        }
        foreach (var policy in Policies.Skip(1))
        {
            var target = World(Config(policy.Interactions, policy.Decay));
            Reject<ArgumentException>(() => target.RestoreCheckpoint(unmarked), "Unmarked checkpoint was relabeled as new-policy physics");
        }
        foreach (string field in new[] { "InteractionSchedule", "DecayPolicy" })
        {
            var invalid = legacy.CaptureCheckpoint();
            if (field == "InteractionSchedule") invalid.InteractionSchedule = 2; else invalid.DecayPolicy = 2;
            Reject<ArgumentException>(() => restored.RestoreCheckpoint(invalid), "Unknown checkpoint policy accepted: " + field);
        }
    }

    private static void CheckCheckpointOrderValidation()
    {
        var config = Config(InteractionSchedule.MainPerBallV1);
        var source = World(config, split: true);
        var checkpoint = source.CaptureCheckpoint();
        int[] active = Enumerable.Range(0, checkpoint.Bodies.Length).Where(i => checkpoint.Bodies[i].Active).ToArray();
        int inactive = Array.FindIndex(checkpoint.Bodies, body => !body.Active);
        Check(active.Length >= 2 && inactive >= 0 && checkpoint.NextBallOrderKey > checkpoint.Bodies.Max(body => body.OrderKey),
            "Order validation fixture lacks real live keys or a fresh allocation counter");
        var target = World(config);
        byte[] before = Hash(target);
        var mutations = new (string Name, Action<MatchSimulationCheckpoint> Mutate)[] {
            ("zero live key", c => c.Bodies[active[0]].OrderKey = 0),
            ("duplicate live key", c => c.Bodies[active[1]].OrderKey = c.Bodies[active[0]].OrderKey),
            ("zero next key", c => c.NextBallOrderKey = 0),
            ("counter in external range", c => {
                for (int slot = 0; slot < c.Bodies.Length; slot++) c.Bodies[slot].OrderKey = c.Bodies[slot].Active ? (ulong)slot + 1 : 0;
                c.NextBallOrderKey = 1ul << 31;
            }),
            ("counter equal to live key", c => c.NextBallOrderKey = c.Bodies.Max(body => body.OrderKey)),
            ("inactive key reaches counter", c => c.Bodies[inactive].OrderKey = c.NextBallOrderKey)
        };
        foreach (var mutation in mutations)
        {
            var invalid = source.CaptureCheckpoint(); mutation.Mutate(invalid);
            Reject<ArgumentException>(() => target.RestoreCheckpoint(invalid), "Invalid checkpoint order accepted: " + mutation.Name);
            Check(before.SequenceEqual(Hash(target)), "Invalid order checkpoint mutated a live simulation: " + mutation.Name);
        }
        var historical = source.CaptureCheckpoint();
        historical.Bodies[inactive].OrderKey = historical.Bodies[active[0]].OrderKey;
        target.RestoreCheckpoint(historical);
        Check(target.Bodies[inactive].OrderKey == target.Bodies[active[0]].OrderKey,
            "Inactive historical keys were incorrectly required to be unique");
        var external = source.CaptureCheckpoint();
        for (int slot = 0; slot < external.Bodies.Length; slot++) external.Bodies[slot].OrderKey = external.Bodies[slot].Active ? (ulong)slot + 1 : 0;
        external.NextBallOrderKey = 1ul << 32;
        target.RestoreCheckpoint(external);
        Check(target.CaptureCheckpoint().NextBallOrderKey == 1ul << 32,
            "External-only order keys cannot preserve the first local allocation key");
    }

    private static void CheckLegacyOwnedBytes()
    {
        foreach (bool stops in new[] { false, true })
        {
            var state = World(Config(stops: stops), split: true).CaptureOwnedState(0);
            byte[] frozen = FrozenLegacyOwned(state), encoded = OwnedSimulationStateCodec.Encode(state);
            Check(encoded.SequenceEqual(frozen), "Legacy owned encoder changed codec " + (stops ? 2 : 1) + " bytes");
            var decoded = OwnedSimulationStateCodec.Decode(frozen);
            Check(decoded.FeedStopsAtBoundary == stops && decoded.Interactions == InteractionSchedule.LegacyGlobal &&
                decoded.Decay == DecayPolicy.Legacy && decoded.NextBallOrderKey == 1 && decoded.CopyBodies().All(body => body.OrderKey == 0),
                "Historical owned bytes acquired new physics semantics");
            Check(frozen.SequenceEqual(decoded.Encode()), "Historical owned bytes were silently upgraded on re-encoding");
            var predictor = new OwnedPredictionSimulation(); predictor.Install(decoded);
            Check(predictor.Capture().Encode().SequenceEqual(frozen), "Historical owned install did not retain the selected rules");
            if (stops)
            {
                var noncanonical = (byte[])frozen.Clone(); noncanonical[^1] = 0;
                Reject<InvalidDataException>(() => OwnedSimulationStateCodec.Decode(noncanonical), "Codec2 accepted a false boundary-rule marker");
            }
        }
    }

    private static void CheckOwnedPolicies()
    {
        var matches = typeof(OwnedSimulationState).GetMethod("MatchesConfig", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var predictor = new OwnedPredictionSimulation();
        foreach (bool stops in new[] { false, true })
        foreach (var policy in Policies)
        {
            var config = Config(policy.Interactions, policy.Decay, stops);
            var state = World(config, split: true).CaptureOwnedState(0);
            byte[] bytes = state.Encode();
            int expectedCodec = policy == Policies[0] ? stops ? 2 : 1 : 3;
            Check(BitConverter.ToInt32(bytes, 4) == expectedCodec, "Owned encoder selected an incompatible codec version");
            var decoded = OwnedSimulationStateCodec.Decode(bytes);
            Check(bytes.SequenceEqual(decoded.Encode()) && decoded.Interactions == policy.Interactions && decoded.Decay == policy.Decay &&
                decoded.FeedStopsAtBoundary == stops && decoded.NextBallOrderKey == state.NextBallOrderKey &&
                decoded.CopyBodies().Select(body => body.OrderKey).SequenceEqual(state.CopyBodies().Select(body => body.OrderKey)),
                "Owned policy or life order failed its complete byte roundtrip");
            foreach (var other in Policies)
                Check((matches.Invoke(decoded, new object[] { Config(other.Interactions, other.Decay, stops) }) is true) == (other == policy),
                    "Owned MatchesConfig omitted a physics policy");
            Check(matches.Invoke(decoded, new object[] { Config(policy.Interactions, policy.Decay, !stops) }) is false,
                "Owned MatchesConfig omitted the feed-boundary rule");
            predictor.Install(decoded);
            var installed = predictor.Capture();
            Check(installed.Interactions == policy.Interactions && installed.Decay == policy.Decay && installed.FeedStopsAtBoundary == stops,
                "Owned install reused a kernel with different physics policies");
        }
    }

    private static void CheckOwnedAuthorityParity()
    {
        foreach (var policy in Policies)
        {
            var config = new MatchConfig(GameMode.Free, seed: 1973, duration: 120, players: 1, foodCount: 0,
                minimumViruses: 0, playerStartMass: 250, uniformStartMass: true, dynamicFeedExpansion: false,
                interactions: policy.Interactions, decay: policy.Decay);
            var authority = World(config);
            for (int tick = 0; tick < 23; tick++) authority.Step(new PlayerCommand { Direction = new V2(1, 0) });
            var predictor = new OwnedPredictionSimulation();
            predictor.Install(OwnedSimulationStateCodec.Decode(authority.CaptureOwnedState(0).Encode()));
            float beforeDecay = 0;
            for (int step = 0; step < 8; step++)
            {
                var command = new PlayerCommand {
                    Direction = step < 3 ? new V2(1, 0) : new V2(.7f, .3f), Split = step == 0,
                    Feed = step == 3 || step == 6, TargetRelativeFeed = true, SplitRatio = .5f
                };
                authority.Step(command);
                Check(predictor.Step(command, predictor.Tick + 1), "Policy-specific owned kernel refused its bounded next step");
                var expected = authority.CaptureOwnedState(0); var actual = predictor.Capture();
                Check(OwnedPhysicsProjection(expected).SequenceEqual(OwnedPhysicsProjection(actual)),
                    "Full/owned physics differ for " + policy + " at tick " + authority.Tick);
                if (authority.Tick == 24) beforeDecay = expected.PlayerMass;
                if (authority.Tick == 25) Check(expected.PlayerMass < beforeDecay, "Full/owned fixture did not cross a real decay boundary");
            }
            Check(authority.CaptureOwnedState(0).FragmentCount == 2 && predictor.PredictedFeedCount > 0,
                "Full/owned policy matrix did not exercise real split and feed births");
        }
    }

    private static void CheckOwnedWireRejection()
    {
        var state = World(Config(InteractionSchedule.MainPerBallV1, DecayPolicy.SporeFloor30), split: true).CaptureOwnedState(0);
        byte[] bytes = state.Encode();
        const int tailSize = 3 + MatchConfig.MaxFragments * sizeof(ulong) + sizeof(ulong);
        int tail = bytes.Length - tailSize, keyStart = tail + 3;
        int[] active = Enumerable.Range(0, 16).Where(i => state.BodyAt(i).Active).ToArray();
        int inactive = Enumerable.Range(0, 16).First(i => !state.BodyAt(i).Active);
        var malformed = new List<(string Name, byte[] Bytes)> {
            ("partial header", bytes[..7]), ("trailing bytes", bytes.Concat(new byte[] { 0 }).ToArray()),
            ("empty image", Array.Empty<byte>())
        };
        void Corrupt(string name, int offset, byte[] value)
        { var altered = (byte[])bytes.Clone(); value.CopyTo(altered, offset); malformed.Add((name, altered)); }
        Corrupt("unknown codec", 4, BitConverter.GetBytes(4));
        Corrupt("invalid boundary bool", tail, new byte[] { 2 });
        Corrupt("unknown interaction tag", tail + 1, new byte[] { 2 });
        Corrupt("unknown decay tag", tail + 2, new byte[] { 2 });
        Corrupt("noncanonical legacy codec3", tail + 1, new byte[] { 0, 0 });
        Corrupt("zero active order key", keyStart + active[0] * sizeof(ulong), BitConverter.GetBytes(0ul));
        Corrupt("duplicate active order key", keyStart + active[1] * sizeof(ulong), BitConverter.GetBytes(state.BodyAt(active[0]).OrderKey));
        Corrupt("zero counter", bytes.Length - sizeof(ulong), BitConverter.GetBytes(0ul));
        var externalCounter = (byte[])bytes.Clone();
        for (int slot = 0; slot < state.CopyBodies().Length; slot++)
            BitConverter.GetBytes(state.BodyAt(slot).Active ? (ulong)slot + 1 : 0).CopyTo(externalCounter, keyStart + slot * sizeof(ulong));
        BitConverter.GetBytes(1ul << 31).CopyTo(externalCounter, externalCounter.Length - sizeof(ulong));
        malformed.Add(("counter in external range", externalCounter));
        Corrupt("counter equals live key", bytes.Length - sizeof(ulong), BitConverter.GetBytes(state.CopyBodies().Max(body => body.OrderKey)));
        Corrupt("inactive key reaches counter", keyStart + inactive * sizeof(ulong), BitConverter.GetBytes(state.NextBallOrderKey));
        for (int length = tail; length < bytes.Length; length++) malformed.Add(("truncated policy tail " + length, bytes[..length]));

        var predictor = new OwnedPredictionSimulation(); predictor.Install(state);
        byte[] before = predictor.Capture().Encode();
        foreach (var invalid in malformed)
        {
            Check(!OwnedSimulationStateCodec.TryDecode(invalid.Bytes, out var rejected) && rejected is null,
                "TryDecode accepted malformed owned image: " + invalid.Name);
            Reject<InvalidDataException>(() => predictor.Install(OwnedSimulationStateCodec.Decode(invalid.Bytes)),
                "Decode accepted malformed owned image: " + invalid.Name);
            Check(before.SequenceEqual(predictor.Capture().Encode()), "Rejected owned bytes changed the installed prediction");
        }
        var history = (byte[])bytes.Clone();
        BitConverter.GetBytes(state.BodyAt(active[0]).OrderKey).CopyTo(history, keyStart + inactive * sizeof(ulong));
        Check(OwnedSimulationStateCodec.Decode(history).BodyAt(inactive).OrderKey == state.BodyAt(active[0]).OrderKey,
            "Owned decoder rejected a duplicate inactive historical key");
        var decayOnly = World(Config(decay: DecayPolicy.SporeFloor30)).CaptureOwnedState(0).Encode();
        int decayKeys = decayOnly.Length - tailSize + 3;
        BitConverter.GetBytes(1ul).CopyTo(decayOnly, decayKeys);
        Reject<InvalidDataException>(() => OwnedSimulationStateCodec.Decode(decayOnly), "Decay-only image accepted an interaction order key");
        decayOnly = World(Config(decay: DecayPolicy.SporeFloor30)).CaptureOwnedState(0).Encode();
        BitConverter.GetBytes(2ul).CopyTo(decayOnly, decayOnly.Length - sizeof(ulong));
        Reject<InvalidDataException>(() => OwnedSimulationStateCodec.Decode(decayOnly), "Decay-only image accepted a noncanonical order counter");
    }

    private static void CheckReplayPoliciesAndOrderHash()
    {
        foreach (bool stops in new[] { false, true })
        foreach (var policy in Policies)
        {
            var config = Config(policy.Interactions, policy.Decay, stops);
            var source = World(config, split: true);
            var baseline = SimulationBaseline.Capture(source, 73, 1);
            byte[] bytes = baseline.Encode();
            string suffix = (policy.Interactions == InteractionSchedule.MainPerBallV1 ? "-interactions1" : "") +
                (policy.Decay == DecayPolicy.SporeFloor30 ? "-decayfloor1" : "");
            Check(ReadReplayRules(bytes).EndsWith("-viruses0" + suffix, StringComparison.Ordinal), "Replay rule tags lost their canonical suffix order");
            var decoded = SimulationBaseline.Decode(bytes); var restored = decoded.Restore();
            Check(bytes.SequenceEqual(decoded.Encode()) && restored.Config.Interactions == policy.Interactions && restored.Config.Decay == policy.Decay &&
                restored.Config.FeedStopsAtBoundary == stops, "Replay baseline lost its selected physics policies");
            Check(Hash(source).SequenceEqual(Hash(restored)) && Hash(source).SequenceEqual(Hash(config, source.CaptureCheckpoint())),
                "Live, checkpoint and replay baseline hashes do not cover the same policy state");
            Check(source.Bodies.Select(body => body.OrderKey).SequenceEqual(restored.Bodies.Select(body => body.OrderKey)),
                "Replay baseline lost a ball life order key");
            for (int tick = 0; tick < 8; tick++)
            {
                var commands = new[] { new PlayerCommand { Direction = new V2(.4f, .2f), Feed = tick % 2 == 0 }, new PlayerCommand() };
                source.Step(commands); restored.Step(commands);
                Check(Hash(source).SequenceEqual(Hash(restored)), "Replay continuation diverged after policy restoration");
            }
        }
        var newConfig = Config(InteractionSchedule.MainPerBallV1);
        var ordered = World(newConfig, split: true); byte[] original = Hash(ordered);
        var swap = ordered.CaptureCheckpoint();
        int[] active = Enumerable.Range(0, swap.Bodies.Length).Where(i => swap.Bodies[i].Active).ToArray();
        (swap.Bodies[active[0]].OrderKey, swap.Bodies[active[1]].OrderKey) = (swap.Bodies[active[1]].OrderKey, swap.Bodies[active[0]].OrderKey);
        Check(!original.SequenceEqual(Hash(newConfig, swap)), "Replay hash omitted live ball order keys");
        var history = ordered.CaptureCheckpoint();
        history.Bodies[Array.FindIndex(history.Bodies, body => !body.Active)].OrderKey = history.Bodies[active[0]].OrderKey;
        Check(!original.SequenceEqual(Hash(newConfig, history)), "Replay hash omitted inactive historical order keys");
        var next = ordered.CaptureCheckpoint(); next.NextBallOrderKey++;
        Check(!original.SequenceEqual(Hash(newConfig, next)), "Replay hash omitted the next order allocation counter");
        var legacy = World(Config()); var ignored = legacy.CaptureCheckpoint();
        ignored.Bodies[0].OrderKey = 99; ignored.NextBallOrderKey = 100;
        Check(Hash(legacy).SequenceEqual(Hash(legacy.Config, ignored)), "Unversioned order metadata changed historical replay bytes");
    }

    private static void CheckTrainingReplay()
    {
        foreach (var policy in new[] { Policies[0], Policies[3] })
        {
            var config = new MatchConfig(GameMode.Practice, players: 6, foodCount: 0, minimumViruses: 0, duration: 900,
                playerStartMass: 1500, uniformStartMass: true, dynamicFeedExpansion: false, trainingTargets: true,
                interactions: policy.Interactions, decay: policy.Decay);
            var source = new MatchSimulation(config);
            Check(source.AddTrainingBall(), "Training replay fixture did not create a real stationary target");
            int slot = Array.FindIndex(source.Bodies, body => body.Active && body.Owner > 0);
            Body target = source.Bodies[slot];
            var baseline = SimulationBaseline.Capture(source, 74, 1);
            string suffix = policy == Policies[0] ? "-trainingtargets1" : "-trainingtargets1-interactions1-decayfloor1";
            Check(ReadReplayRules(baseline.Encode()).EndsWith("-viruses0" + suffix, StringComparison.Ordinal),
                "Training tag is not outside historical tags and inside the physics-policy suffixes");
            var restored = SimulationBaseline.Decode(baseline.Encode()).Restore();
            Check(restored.Config.TrainingTargets && restored.Config.Mode == GameMode.Practice && restored.Config.Players == 6,
                "Replay baseline dropped the training-target contract");
            for (int tick = 0; tick < 30; tick++)
            {
                source.Step(new PlayerCommand()); restored.Step(new PlayerCommand());
                Body actual = restored.Bodies[slot];
                Check(actual.Active && actual.Position.X == target.Position.X && actual.Position.Y == target.Position.Y && actual.Mass == target.Mass,
                    "Restored training target moved, ran AI or decayed");
                Check(Hash(source).SequenceEqual(Hash(restored)), "Training replay continuation changed physics");
            }
        }
    }

    private static string ReadReplayRules(byte[] baseline)
    {
        using var reader = new BinaryReader(new MemoryStream(baseline, writable: false), Encoding.UTF8);
        for (int field = 0; field < 6; field++) reader.ReadInt32();
        return Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
    }

    // Frozen pre-policy schemas independently pin the two compatibility boundaries.
    private static byte[] FrozenLegacyConfiguration(bool stops)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        writer.Write(1); writer.Write(3); writer.Write(1);
        byte[] rules = Encoding.UTF8.GetBytes((stops ? "ball-domain-network-3-respawn3-feedstop" : "ball-domain-network-3-respawn3") + "-viruses0");
        writer.Write(rules.Length); writer.Write(rules); writer.Write(.04f);
        writer.Write(0); writer.Write(2); writer.Write(0); writer.Write(1973);
        writer.Write(900f); writer.Write(250f); writer.Write(250f); writer.Write(true); writer.Write(0);
        for (int player = 0; player < 2; player++) { writer.Write(player); writer.Write(player); writer.Write(0); }
        writer.Write(false); writer.Flush(); return stream.ToArray();
    }

    private static byte[] FrozenLegacyOwned(OwnedSimulationState state)
    {
        using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
        w.Write(0x314e574fu); w.Write(state.FeedStopsAtBoundary ? 2 : 1); w.Write(3);
        w.Write(state.Tick); w.Write(state.AuthoritativeTick); w.Write(state.Owner); w.Write(state.PlayerCount); w.Write(state.SpawnVersion);
        w.Write((int)state.Mode); w.Write((int)state.Phase); w.Write(state.Duration);
        WriteVector(w, state.Direction); WriteVector(w, state.Center); WriteVector(w, state.MovementTarget);
        w.Write(state.RespawnAt); w.Write(state.ProtectionUntil); w.Write(state.FeedAt); w.Write(state.PlayerMass);
        w.Write(state.AuthoritativeBallCount); w.Write(state.FragmentCount); w.Write(state.CollisionFragmentCount);
        w.Write(state.HumanControlled); w.Write(state.AuthoritativeBallCountKnown); w.Write(state.AuthoritativeHydrating);
        w.Write(state.Generation); w.Write(state.WorldEntityGeneration); w.Write(state.FoodVersion); w.Write(16);
        foreach (Body body in state.CopyBodies()) WriteBody(w, body);
        w.Write(state.PredictedFeedCount);
        foreach (Pellet pellet in state.CopyPredictedFeeds())
        {
            WriteVector(w, pellet.Position); WriteVector(w, pellet.Previous); WriteVector(w, pellet.Velocity);
            w.Write(pellet.Mass); w.Write(pellet.Active); w.Write(pellet.Color); w.Write(pellet.SpawnTick); w.Write(pellet.LifeGeneration);
        }
        w.Write(state.PlayerCount); for (int owner = 0; owner < state.PlayerCount; owner++) w.Write(0);
        if (state.FeedStopsAtBoundary) w.Write(true);
        w.Flush(); return stream.ToArray();
    }

    private static byte[] OwnedPhysicsProjection(OwnedSimulationState state)
    {
        using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
        w.Write(state.Tick); w.Write(state.Owner); w.Write(state.SpawnVersion); w.Write(state.FragmentCount); w.Write(state.CollisionFragmentCount);
        w.Write(state.PlayerMass); w.Write(state.FeedAt); w.Write(state.RespawnAt); w.Write(state.ProtectionUntil);
        WriteVector(w, state.Direction); WriteVector(w, state.Center); WriteVector(w, state.MovementTarget);
        w.Write((int)state.Interactions); w.Write((int)state.Decay); w.Write(state.NextBallOrderKey);
        foreach (Body body in state.CopyBodies()) { WriteBody(w, body); w.Write(body.OrderKey); }
        w.Flush(); return stream.ToArray();
    }

    private static void WriteBody(BinaryWriter w, Body body)
    {
        w.Write(body.Active); w.Write(body.Owner); w.Write(body.ExternalId); w.Write(body.Mass); w.Write(body.MergeAt);
        WriteVector(w, body.Position); WriteVector(w, body.Previous); WriteVector(w, body.Impulse);
        WriteVector(w, body.Velocity); WriteVector(w, body.LastVelocity); WriteVector(w, body.Steering); w.Write(body.Generation);
    }

    private static void WriteVector(BinaryWriter writer, V2 value) { writer.Write(value.X); writer.Write(value.Y); }
    private static byte[] Fingerprint(MatchConfig config) => SimulationStateCodec.ConfigurationFingerprint(config);
    private static byte[] Hash(MatchSimulation simulation) { using var hasher = new ReplayStateHasher(); return hasher.Hash(simulation); }
    private static byte[] Hash(MatchConfig config, MatchSimulationCheckpoint checkpoint) { using var hasher = new ReplayStateHasher(); return hasher.Hash(config, checkpoint); }
    private static void Reject<TException>(Action action, string reason) where TException : Exception
    { try { action(); } catch (TException) { return; } throw new InvalidOperationException(reason); }
    private static void Check(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
}
