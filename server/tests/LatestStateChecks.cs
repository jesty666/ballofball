using System.Security.Cryptography;
using System.Buffers.Binary;
using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;

static class LatestStateChecks
{
    private static void Check(bool value, string reason)
    { if (!value) throw new InvalidOperationException(reason); }
    private static DatagramPacket Decode(byte[] bytes)
    { Check(DatagramProtocol.TryDecode(bytes, out var packet), "Invalid latest packet"); return packet; }

    public static void Run()
    {
        VerifyBorrowed();
        VerifyLongSmallMessageStream();
        var sender = new DatagramLatestChannel(55, 65534);
        var receiver = new DatagramLatestChannel(55);
        var reliable = new DatagramReliableChannel(55);
        var packets = new List<byte[]>(); var delivered = new List<byte[]>();
        byte[] large = Enumerable.Range(0, 6000).Select(i => (byte)i).ToArray();
        sender.SendMessage(large, packets);
        var missing = packets.ToArray();
        for (int i = missing.Length - 1; i > 0; i--) receiver.Receive(Decode(missing[i]), delivered);
        Check(delivered.Count == 0, "Incomplete latest message exposed");
        sender.SendMessage(large, packets);
        foreach (var packet in packets.AsEnumerable().Reverse()) receiver.Receive(Decode(packet), delivered);
        Check(delivered.Single().SequenceEqual(large), "Reordered latest fragments not reconstructed");
        receiver.Receive(Decode(missing[0]), delivered);
        Check(delivered.Count == 0, "Older assembly replaced completed state");
        var next = sender.Send([7]);
        receiver.Receive(Decode(next), delivered);
        Check(delivered.Single().Single() == 7, "Latest sequence wrap failed");
        receiver.Receive(Decode(next), delivered);
        Check(delivered.Count == 0, "Latest duplicate exposed");
        reliable.Receive(Decode(next), delivered);
        Check(delivered.Count == 0 && reliable.BufferedCount == 0, "Latest consumed reliable sequence");
        var reliableSender = new DatagramReliableChannel(55);
        var first = reliableSender.Send([1], DatagramProtocol.FlagReliable, 0);
        var second = reliableSender.Send([2], DatagramProtocol.FlagReliable, 0);
        reliable.Receive(Decode(second), delivered);
        Check(delivered.Count == 0, "Reliable fixture did not have a gap");
        receiver.Receive(Decode(sender.Send([8])), delivered);
        Check(delivered.Single().Single() == 8, "Reliable gap blocked latest lane");
        reliable.Receive(Decode(first), delivered);
        Check(delivered.Count == 2, "Latest disrupted reliable recovery");
        var wrongConnection = new DatagramLatestChannel(56);
        receiver.Receive(Decode(wrongConnection.Send([9])), delivered);
        Check(delivered.Count == 0, "Foreign connection entered latest lane");
        var boundedSender = new DatagramLatestChannel(55);
        var boundedReceiver = new DatagramLatestChannel(55);
        byte[][]? expired = null;
        for (int i = 0; i < 12; i++)
        {
            boundedSender.SendMessage(large, packets);
            if (i == 0) expired = packets.ToArray();
            boundedReceiver.Receive(Decode(packets[0]), delivered);
        }
        foreach (var packet in expired!.Skip(1)) boundedReceiver.Receive(Decode(packet), delivered);
        Check(delivered.Count == 0, "Expired incomplete assembly was resurrected");
        foreach (var packet in packets.Skip(1)) boundedReceiver.Receive(Decode(packet), delivered);
        Check(delivered.Single().SequenceEqual(large), "Pruning removed current incomplete assembly");
        byte[] invalidFragment = new byte[9];
        BinaryPrimitives.WriteInt32BigEndian(invalidFragment.AsSpan(0, 4), DatagramReliableChannel.MaxMessageBytes + 1);
        try
        {
            receiver.Receive(Decode(DatagramProtocol.Encode(55, DatagramProtocol.FlagUnreliable | DatagramProtocol.FlagFragment,
                20, 0, 0, invalidFragment)), delivered);
            throw new Exception("Oversized latest assembly accepted");
        }
        catch (InvalidDataException e) when (e.Message == "udp_latest_fragment_bounds") { }

        var view = new ViewRect { MaxX = 250 * 1024, MaxY = 250 * 1024 };
        var entity = new Entity { EntityId = (1ul << 32) | 1, LifeGeneration = 1, Mass = 100 * 1024, X = 10 * 1024 };
        var player = new PlayerView { Nickname = "latest", Mass = entity.Mass, SpawnVersion = 1 };
        ByteString Hash(uint tick, Entity body)
        {
            var state = new CanonicalState { ServerTick = tick, View = view };
            state.Entities.Add(body); state.Players.Add(player);
            return ByteString.CopyFrom(SHA256.HashData(state.ToByteArray()));
        }
        var baseline = new Envelope { ProtocolVersion = 1, RoomId = "LATEST", RoomGeneration = 1, SessionGeneration = 1,
            SubscriptionGeneration = 1, BaselineId = 1, ServerTick = 10,
            Baseline = new SceneBaseline { StateId = 1, PlayersCount = 1, Mode = "free", DurationTicks = 22500,
                WorldSize = 250 * 1024, StepMillis = 40, CoordinateScale = 1024, MassScale = 1024,
                SimulationVersion = Ball.Domain.MatchSimulation.SimulationVersion, View = view, StateSha256 = Hash(10, entity) } };
        baseline.Baseline.Entities.Add(entity); baseline.Baseline.Players.Add(player);
        var scene = new ReplicatedScene { AllowLatestState = true };
        scene.Apply(baseline);
        Envelope Delta(uint id, uint baseId, int x)
        {
            var body = entity.Clone(); body.X = x * 1024;
            var result = baseline.Clone(); result.ClearPayload(); result.ServerTick = 10 + id;
            result.Delta = new SceneDelta { StateId = id, BaseStateId = baseId, View = view,
                StateSha256 = Hash(result.ServerTick, body) };
            result.Delta.Upserts.Add(body); return result;
        }
        scene.Apply(Delta(3, 1, 30)); // State 2 lost.
        scene.Apply(Delta(4, 1, 40)); // Commit 3 is still in flight; base remains 1.
        Check(scene.StateId == 4 && scene.Bodies[0].Position.X == 40 && scene.SkippedStates == 1,
            "Acknowledged-base latest reconstruction failed");
        Check(scene.Apply(Delta(3, 1, 30)) == null && scene.StateId == 4, "Reordered old scene changed authority");
        var bad = Delta(5, 3, 50); bad.Delta.StateSha256 = ByteString.CopyFrom(new byte[32]);
        try { scene.Apply(bad); throw new Exception("Bad latest hash accepted"); }
        catch (InvalidOperationException e) when (e.Message == "Scene hash mismatch") { }
        Check(scene.StateId == 4 && scene.Bodies[0].Position.X == 40, "Bad latest delta partly committed");
        scene.Apply(Delta(6, 3, 60));
        Check(scene.Bodies[0].Position.X == 60, "Bad delta corrupted retained base");
        for (uint i = 7; i < 80; i++) scene.Apply(Delta(i, i - 1, (int)i));
        try { scene.Apply(Delta(80, 1, 80)); throw new Exception("Evicted base accepted"); }
        catch (InvalidOperationException e) when (e.Message == "Delta base gap") { }
        Envelope Unchanged(uint id, uint baseId, int x)
        {
            var result = Delta(id, baseId, x); result.Delta.Upserts.Clear(); return result;
        }
        // Equal protobuf values must still retain distinct pooled record identities.
        for (uint i = 80; i < 160; i++)
        {
            var equal = i % 3 == 0 ? Delta(i, i - 1, 79) : Unchanged(i, i - 1, 79);
            equal.Delta.Players.Add(player.Clone()); scene.Apply(equal);
        }
        scene.Apply(Unchanged(160, 100, 79));
        scene.Apply(Delta(161, 160, 161));
        scene.Apply(Unchanged(162, 160, 79));
        Check(scene.Bodies[0].Position.X == 79, "Reused records corrupted shared historical base");
        var replacement = baseline.Clone(); replacement.BaselineId = 2; replacement.ServerTick = 200;
        replacement.Baseline.StateSha256 = Hash(200, entity);
        scene.Apply(replacement);
        Check(scene.StateId == 1 && scene.Bodies[0].Position.X == 10, "Replacement baseline retained old projection");
        Check(scene.Apply(Delta(163, 162, 163)) == null, "Old baseline delta crossed replacement");
        var forgotten = Unchanged(164, 160, 79); forgotten.BaselineId = 2; forgotten.ServerTick = 201;
        try { scene.Apply(forgotten); throw new Exception("Previous baseline history survived replacement"); }
        catch (InvalidOperationException e) when (e.Message == "Delta base gap") { }
        var observed = replacement.Clone(); observed.SubscriptionGeneration = 2; observed.BaselineId = 3;
        observed.ServerTick = 202; observed.Baseline.StateSha256 = Hash(202, entity);
        scene.Apply(observed);
        replacement.BaselineId = 100;
        Check(scene.Apply(replacement) == null && scene.SubscriptionGeneration == 2,
            "Old subscription crossed observation replacement");
        Console.WriteLine("LATEST_STATE_CHECKS PASS independent_lane missing_fragment reordered_fragment sequence_wrap stale_duplicate foreign_connection bounded_assembly ack_relative_base skipped_state atomic_hash bounded_history shared_pool baseline_isolation subscription_isolation");
    }

    private static void VerifyLongSmallMessageStream()
    {
        var sender = new DatagramLatestChannel(91);
        var receiver = new DatagramLatestChannel(91);
        var packets = new List<byte[]>();
        var delivered = new List<byte[]>();
        byte[] large = Enumerable.Range(0, 2500).Select(i => (byte)i).ToArray();
        sender.SendMessage(large, packets);
        foreach (var packet in packets) receiver.Receive(Decode(packet), delivered);
        Check(delivered.Single().SequenceEqual(large), "Initial fragmented state missing");
        // A quiet AOI can emit small states for more than half a sequence
        // cycle before dense gameplay requires fragmentation again.
        for (int i = 0; i < 33000; i++)
        {
            receiver.Receive(Decode(sender.Send([7])), delivered);
            Check(delivered.Count == 1, "Small state lost during long latest stream");
        }
        sender.SendMessage(large, packets);
        foreach (var packet in packets.AsEnumerable().Reverse()) receiver.Receive(Decode(packet), delivered);
        Check(delivered.Count == 1 && delivered[0].SequenceEqual(large),
            "Fragmented state rejected after half-cycle of small states");
        // Advancing through a complete ushort cycle must also keep a later
        // incomplete message eligible without reviving the old assembly.
        for (int i = 0; i < 33000; i++) receiver.Receive(Decode(sender.Send([8])), delivered);
        sender.SendMessage(large, packets);
        foreach (var packet in packets) receiver.Receive(Decode(packet), delivered);
        Check(delivered.Count == 1 && delivered[0].SequenceEqual(large),
            "Fragmented state rejected after sequence wrap and small states");
        Console.WriteLine("LATEST_LONG_STREAM_CHECKS PASS small_to_fragment half_cycle full_wrap");
    }

    private static void VerifyBorrowed()
    {
        var sender = new DatagramLatestChannel(81, 65534);
        var receiver = new DatagramLatestChannel(81);
        var ownedReceiver = new DatagramLatestChannel(81);
        var segments = new List<ArraySegment<byte>>(); var owned = new List<byte[]>();
        var packets = new List<byte[]>();
        byte[]? retained = null;
        foreach (int size in new[] { 20000, 1300, 25000, 3, 2400, 1300 })
        {
            var content = Enumerable.Range(0, size).Select(i => (byte)(i + size)).ToArray();
            sender.SendMessage(content, packets);
            foreach (var bytes in packets.AsEnumerable().Reverse())
            {
                Check(DatagramProtocol.TryDecodeBorrowed(bytes, out var header, out var payload), "Borrowed decode rejected valid packet");
                Check(header.Payload.Length == 0 && ReferenceEquals(payload.Array, bytes) && payload.Offset == 20,
                    "Borrowed decode copied or misidentified payload");
                receiver.ReceiveBorrowed(header, payload, segments);
                ownedReceiver.Receive(Decode(bytes), owned);
            }
            Check(segments.Single().Count == size && segments.Single().AsSpan().SequenceEqual(content),
                "Borrowed reassembly exposed capacity/tail or corrupted resized message");
            Check(owned.Single().SequenceEqual(content), "Owned compatibility delivery corrupted");
            retained ??= owned.Single();
        }
        Check(retained!.AsSpan().SequenceEqual(Enumerable.Range(0, 20000).Select(i => (byte)(i + 20000)).ToArray()),
            "Owned payload mutated after later pooled deliveries");
        var damaged = packets[0].ToArray(); damaged[^1] ^= 1;
        Check(!DatagramProtocol.TryDecodeBorrowed(damaged, out _, out _), "Borrowed CRC corruption accepted");
        Envelope? retainedMessage = null;
        for (int i = 0; i < 5; i++)
        {
            var envelope = new Envelope { RoomId = new string((char)('a' + i), 2000),
                Delta = new SceneDelta { StateId = (uint)i + 1, StateSha256 = ByteString.CopyFrom(new byte[] { (byte)i }) } };
            sender.SendMessage(envelope.ToByteArray(), packets);
            foreach (var bytes in packets)
            {
                Check(DatagramProtocol.TryDecodeBorrowed(bytes, out var header, out var payload), "Envelope borrowed decode failed");
                receiver.ReceiveBorrowed(header, payload, segments);
            }
            var complete = segments.Single();
            var parsed = Envelope.Parser.ParseFrom(complete.Array!, complete.Offset, complete.Count);
            retainedMessage ??= parsed;
        }
        Check(retainedMessage!.RoomId == new string('a', 2000) && retainedMessage.Delta.StateId == 1 &&
            retainedMessage.Delta.StateSha256[0] == 0, "Pooled receive buffer mutated queued protobuf message");
        var poolReceiver = new DatagramLatestChannel(81);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var assemblyField = typeof(DatagramLatestChannel).GetField("assemblies", flags)!;
        var poolField = typeof(DatagramLatestChannel).GetField("assemblyPool", flags)!;
        var deliveryField = typeof(DatagramLatestChannel).GetField("deliveredAssembly", flags)!;
        for (int i = 0; i < 40; i++)
        {
            sender.SendMessage(new byte[6000 + i * 200], packets);
            var fixture = i % 10 == 0 ? packets : packets.Take(1);
            foreach (var bytes in fixture)
            {
                Check(DatagramProtocol.TryDecodeBorrowed(bytes, out var header, out var payload), "Pool fixture decode failed");
                poolReceiver.ReceiveBorrowed(header, payload, segments);
                int active = ((System.Collections.ICollection)assemblyField.GetValue(poolReceiver)!).Count;
                int pooled = ((System.Collections.ICollection)poolField.GetValue(poolReceiver)!).Count;
                int held = deliveryField.GetValue(poolReceiver) == null ? 0 : 1;
                Check(active <= 8 && active + pooled + held <= 9, "Latest assembly pool exceeded connection bound");
            }
        }
        Console.WriteLine("LATEST_BORROWED_CHECKS PASS borrowed_offset resized_capacity exact_length wrap owned_lifetime protobuf_lifetime bounded_pool crc");
    }
}
