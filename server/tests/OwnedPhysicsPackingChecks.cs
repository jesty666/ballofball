using Ball.Domain;
using Ball.Network.V1;
using Google.Protobuf;

// Transport-only lossless checks. Neither physics values nor the original
// OwnedSimulationState codec/hash/version are changed by this component.
public static class OwnedPhysicsPackingChecks
{
    private static int assertions;
    public static void Run()
    {
        assertions = 0;
        GoldenVectors(); EntropyAndBounds(); RealOwnedStates(); InvalidAndAtomic(); NoGainAllocation();
        Console.WriteLine("OWNED_PHYSICS_PACKING_CHECKS PASS assertions=" + assertions +
            " exact_bytes real_split_feed_full16 free60_teams40 canonical_invalid atomic original_domain_validation no_gain_zero_alloc scope=dotnet_component_only");
    }
    private static void GoldenVectors()
    {
        Expect(new byte[10], new byte[] { 1, 10, 0, 137 });
        Expect(new byte[129], new byte[] { 1, 129, 0, 255, 128 });
        Expect(new byte[] { 1, 2, 0, 0, 0, 0, 0, 0, 0, 0 }, new byte[] { 1, 10, 0, 1, 1, 2, 135 });
        Expect(new byte[] { 1, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 4, 0, 0, 0 },
            new byte[] { 2, 16, 0, 17, 1, 2, 17, 3, 4 });
        Check(OwnedPhysicsPacking.TryPack(ByteString.CopyFrom(new byte[3])) == null, "Packing emitted a header larger than raw");
        Check(OwnedPhysicsPacking.TryPack(ByteString.CopyFrom(Enumerable.Repeat((byte)255, 512).ToArray())) == null,
            "Dense incompressible input did not retain raw fallback");
    }
    private static void Expect(byte[] raw, byte[] expected)
    {
        ByteString? packed = OwnedPhysicsPacking.TryPack(ByteString.CopyFrom(raw));
        Check(packed != null && expected.SequenceEqual(packed.Span.ToArray()), "Published packing golden bytes differ (including tie choice)");
        Check(raw.SequenceEqual(OwnedPhysicsPacking.Unpack(packed!)), "Golden packed bytes failed exact expansion");
    }
    private static void EntropyAndBounds()
    {
        foreach (int size in new[] { 1, 7, 8, 9, 10, 127, 128, 129, 255, 256, 1024, 16383, 16384 })
        foreach (int pattern in new[] { 0, 1, 2, 3 })
        {
            var raw = new byte[size]; uint rng = 0x43912457;
            for (int i = 0; i < size; i++)
            {
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                raw[i] = pattern switch { 0 => (byte)0, 1 => (byte)(i % 2), 2 => (byte)255, _ => (byte)rng };
            }
            ByteString source = ByteString.CopyFrom(raw);
            ByteString? packed = OwnedPhysicsPacking.TryPack(source);
            Check(source.Span.SequenceEqual(raw), "Packing changed raw source storage");
            if (packed == null) continue;
            Check(packed.Length < raw.Length && packed.Length < OwnedPhysicsPacking.MaxExpandedBytes, "Packing expanded or escaped the wire bound");
            byte[] expanded = OwnedPhysicsPacking.Unpack(packed);
            Check(raw.SequenceEqual(expanded), "Packing changed arbitrary raw bytes");
            expanded[0] ^= 255;
            Check(raw.SequenceEqual(OwnedPhysicsPacking.Unpack(packed)), "Expansion leaked mutable storage between calls");
        }
        bool nullEncode = false;
        try { OwnedPhysicsPacking.TryPack(null!); } catch (ArgumentNullException) { nullEncode = true; }
        Check(nullEncode, "Null raw source was accepted");
        foreach (ByteString invalid in new[] { ByteString.Empty, ByteString.CopyFrom(new byte[16385]) })
        {
            bool rejected = false; try { OwnedPhysicsPacking.TryPack(invalid); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Invalid source byte bound was accepted");
        }
    }
    private static void RealOwnedStates()
    {
        foreach (GameMode mode in new[] { GameMode.Free, GameMode.Teams })
        foreach (int fragments in new[] { 1, 2, 16 })
        {
            OwnedSimulationState authority = AuthorityFixture(mode, fragments);
            Roundtrip(authority);
            var local = new OwnedPredictionSimulation(); local.Install(authority);
            Check(local.Step(new PlayerCommand { Direction = new V2(1, 0), Feed = true }, local.Tick + 1), "Real feed fixture did not advance");
            OwnedSimulationState feed = local.Capture();
            Check(feed.PredictedFeedCount == fragments, "Real local Feed did not create one physical feed per fragment");
            Roundtrip(feed);
        }
    }
    private static void Roundtrip(OwnedSimulationState state)
    {
        byte[] raw = state.Encode(); ByteString? packed = OwnedPhysicsPacking.TryPack(ByteString.CopyFrom(raw));
        Check(packed != null, "Sparse real owned fixture unexpectedly had no packing gain");
        byte[] expanded = OwnedPhysicsPacking.Unpack(packed!);
        Check(raw.SequenceEqual(expanded) && raw.SequenceEqual(OwnedSimulationStateCodec.Decode(expanded).Encode()),
            "Real v3/codec1 state lost exact IEEE/body/team/feed bytes");
        var kernel = new OwnedPredictionSimulation(); kernel.Install(OwnedSimulationStateCodec.Decode(expanded));
        Check(raw.SequenceEqual(kernel.Capture().Encode()), "Lossless image did not install with identical complete physics state");
    }
    private static OwnedSimulationState AuthorityFixture(GameMode mode, int fragments)
    {
        int players = mode == GameMode.Teams ? 40 : 60;
        var source = new MatchSimulation(new MatchConfig(mode, seed: 4417, duration: 120, players: players,
            foodCount: 0, playerStartMass: 12000, uniformStartMass: true));
        for (int p = 0; p < players; p++) source.SetHumanControlled(p, true);
        var checkpoint = source.CaptureCheckpoint(); checkpoint.Tick = 100;
        checkpoint.Generation = checkpoint.WorldEntityGeneration = 1000;
        Array.Clear(checkpoint.VirusActive);
        for (int p = 0; p < players; p++)
        {
            checkpoint.RespawnAt[p] = p == 0 ? -1 : 1000;
            checkpoint.ProtectionUntil[p] = checkpoint.FeedAt[p] = 0;
            for (int slot = p * 16; slot < (p + 1) * 16; slot++)
            {
                var body = checkpoint.Bodies[slot]; body.Active = slot == 0;
                if (body.Active)
                {
                    body.Position = body.Previous = new V2(125, 125); body.Velocity = body.LastVelocity = new V2(7, -0f);
                    body.Impulse = body.Steering = default; body.MergeAt = 1000;
                }
                checkpoint.Bodies[slot] = body;
            }
        }
        checkpoint.Directions[0] = new V2(1, -0f); source.RestoreCheckpoint(checkpoint);
        var commands = new PlayerCommand[players];
        for (int count = 1; count < fragments; count *= 2)
        { commands[0] = new PlayerCommand { Direction = new V2(1, 0), Split = true }; source.Step(commands); }
        var result = source.CaptureOwnedState(0);
        Check(result.FragmentCount == fragments && result.Tick == result.AuthoritativeTick, "Authority fixture did not REALLY split to requested fragments");
        return result;
    }
    private static void InvalidAndAtomic()
    {
        var original = AuthorityFixture(GameMode.Free, 2); var kernel = new OwnedPredictionSimulation(); kernel.Install(original);
        byte[] before = kernel.Capture().Encode();
        foreach (ByteString? invalid in InvalidPackets())
        {
            bool rejected = false;
            try { var state = OwnedSimulationStateCodec.Decode(OwnedPhysicsPacking.Unpack(invalid!)); kernel.Install(state); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected && before.SequenceEqual(kernel.Capture().Encode()), "Malformed packed candidate mutated installed state");
        }
        // Valid compressed framing is not authority: all previous original
        // semantic checks still execute before installation/scene commit.
        foreach (int offset in new[] { 0, 4, 8, 12, 20, 40, 44, 96, 111, 124 })
        {
            byte[] corrupt = original.Encode();
            if (offset == 96) corrupt[offset] = 2;
            else if (offset == 40 || offset == 44 || offset == 124) BitConverter.GetBytes(float.NaN).CopyTo(corrupt, offset);
            else BitConverter.GetBytes(-1).CopyTo(corrupt, offset);
            ByteString? packed = OwnedPhysicsPacking.TryPack(ByteString.CopyFrom(corrupt));
            Check(packed != null, "Invalid semantic fixture did not pack");
            bool rejected = false;
            try { kernel.Install(OwnedSimulationStateCodec.Decode(OwnedPhysicsPacking.Unpack(packed!))); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected && before.SequenceEqual(kernel.Capture().Encode()), "Packing bypassed original finite/version/layout rejection");
        }
    }
    public static IEnumerable<ByteString?> InvalidPackets()
    {
        yield return null; yield return ByteString.Empty; yield return ByteString.CopyFrom(new byte[16384]);
        foreach (byte[] bytes in new[] {
            new byte[] { 1, 10 }, new byte[] { 0, 10, 0, 137 }, new byte[] { 255, 10, 0, 137 },
            new byte[] { 1, 0, 0, 128 }, new byte[] { 1, 1, 64, 128 }, new byte[] { 1, 4, 0, 131 },
            new byte[] { 1, 10, 0, 9, 1 }, new byte[] { 1, 10, 0, 138 },
            new byte[] { 1, 10, 0, 0, 0, 136 }, new byte[] { 1, 10, 0, 128, 136 },
            new byte[] { 1, 32, 0, 0, 1, 0, 2, 157 },
            new byte[] { 2, 9, 0, 0, 2, 1 }, new byte[] { 2, 16, 0, 1, 0, 0 },
            new byte[] { 2, 16, 0, 255, 1 }, new byte[] { 1, 10, 0 }, new byte[] { 1, 10, 0, 137, 0 } })
            yield return ByteString.CopyFrom(bytes);
    }
    private static void NoGainAllocation()
    {
        var dense = ByteString.CopyFrom(Enumerable.Repeat((byte)255, 256).ToArray());
        for (int i = 0; i < 256; i++) OwnedPhysicsPacking.TryPack(dense);
        long before = GC.GetAllocatedBytesForCurrentThread(); int gains = 0;
        for (int i = 0; i < 10000; i++) if (OwnedPhysicsPacking.TryPack(dense) != null) gains++;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(gains == 0 && bytes == 0, "No-gain measurement allocated per call or emitted an expanded payload");
        Console.WriteLine("OWNED_PHYSICS_PACKING_NO_GAIN calls=10000 bytes=" + bytes + " scope=warmed_dotnet_component_not_player_fps");
    }
    private static void Check(bool value, string message) { assertions++; if (!value) throw new InvalidOperationException(message); }
}
