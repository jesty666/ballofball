using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using System.Security.Cryptography;
using System.Text.Json;
using SceneDelta = Ball.Network.V1.SceneDelta;

internal static class CompactDeltaChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    private static ViewSnapshot View(uint tick, Entity[] entities, PlayerView[] players)
    {
        var rect = new ViewRect { MaxX = 250 * 1024, MaxY = 250 * 1024 };
        var canonical = new CanonicalState { ServerTick = tick, View = rect };
        canonical.Entities.Add(entities.OrderBy(record => record.EntityId)); canonical.Players.Add(players.OrderBy(record => record.Slot));
        return new ViewSnapshot(tick, 0, entities.ToDictionary(record => record.EntityId), players, rect,
            ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray())));
    }

    private static Envelope Wrap(uint tick, uint state, SceneDelta delta) => new() {
        ProtocolVersion = 1, RoomId = "COMPACT", RoomGeneration = 1, SessionGeneration = 1,
        SubscriptionGeneration = 1, BaselineId = 1, ServerTick = tick, Delta = delta
    };

    public static void Run()
    {
        var sim = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 1));
        var roster = new[] { new PlayerView { Nickname = "compact", SpawnVersion = 1 } };
        var basis = new[] {
            new Entity { EntityId = (1ul << 32) | 1, LifeGeneration = 1, X = 100000, Y = 130000,
                VelocityX = 500, VelocityY = -900, Mass = 100 * 1024, Color = 3, MergeTick = 700 },
            new Entity { EntityId = (2ul << 32) | 2, LifeGeneration = 2, Kind = EntityKind.Feed,
                X = 120000, Y = 80000, VelocityX = -400, VelocityY = 300, Mass = 12 * 1024, Color = 2 }
        };
        var first = View(1, basis, roster);
        var initial = Wrap(1, 1, new SceneDelta()); initial.ClearPayload();
        initial.Baseline = SceneReplication.Baseline(first, sim, 0, 1);
        var scene = new ReplicatedScene { AllowLatestState = true };
        scene.Apply(initial);
        var moved = basis.Select(entity => entity.Clone()).ToArray();
        foreach (var entity in moved) { entity.X += 15; entity.Y -= 31; }
        moved[0].Mass -= 1024;
        var second = View(2, moved, roster);
        var compact = SceneReplication.Delta(first, second, sim, 1, 2, true);
        Check(compact.Upserts.Count == 0 && compact.Motions.Count == 2, "Eligible motion used full entity");
        // Exercise the patch's explicit reset semantics independent of which
        // encoding the sender selects as smaller for this particular reset.
        foreach (var entity in moved) { entity.VelocityX = entity.VelocityY = 0; entity.MergeTick = 0; }
        second = View(2, moved, roster); compact.StateSha256 = second.Hash; compact.Motions.Clear();
        for (int i = 0; i < moved.Length; i++) compact.Motions.Add(EntityMotionCodec.Create(basis[i], moved[i])!);
        scene.Apply(Wrap(2, 2, compact));
        Check(scene.Bodies[0].Position.X == moved[0].X / 1024f && scene.Bodies[0].Velocity.LengthSquared == 0 &&
            scene.Bodies[0].MergeAt == 0 && scene.Pellets[1].Position.Y == moved[1].Y / 1024f,
            "Motion zero/absolute fields did not reconstruct");

        // Lost state3 and uncommitted state2: reconstruct from retained state1.
        var latestRecords = basis.Select(entity => entity.Clone()).ToArray();
        latestRecords[0].X += 300; latestRecords[1].Y += 400;
        var latest = View(4, latestRecords, roster);
        var relative = SceneReplication.Delta(first, latest, sim, 1, 4, true);
        var good = Wrap(4, 4, relative);
        void Reject(Envelope invalid, string reason)
        {
            uint before = scene.StateId; float x = scene.Bodies[0].Position.X;
            try { scene.Apply(invalid); throw new Exception("Invalid compact candidate accepted"); }
            catch (InvalidOperationException error) when (error.Message == reason) { }
            Check(scene.StateId == before && scene.Bodies[0].Position.X == x, "Rejected motion changed committed state");
        }
        var badLife = good.Clone(); badLife.Delta.Motions[0].LifeGeneration++;
        Reject(badLife, "Invalid entity motion base");
        var missing = good.Clone(); missing.Delta.Motions[0].EntityId = (1ul << 32) | 2;
        Reject(missing, "Invalid entity motion base");
        var duplicate = good.Clone(); duplicate.Delta.Motions.Add(duplicate.Delta.Motions[0].Clone());
        Reject(duplicate, "Invalid entity motion base");
        var conflicting = good.Clone(); conflicting.Delta.Upserts.Add(latestRecords[0].Clone());
        Reject(conflicting, "Invalid entity motion base");
        var removed = good.Clone(); removed.Delta.Removals.Add(new EntityRemoval { EntityId = basis[0].EntityId, LifeGeneration = 1 });
        Reject(removed, "Invalid entity motion base");
        var overflow = good.Clone(); overflow.Delta.Motions[0].DeltaX = int.MaxValue;
        Reject(overflow, "Entity motion overflow");
        var badMass = good.Clone(); badMass.Delta.Motions[0].Mass = 0;
        Reject(badMass, "Invalid entity record");
        var badHash = good.Clone(); badHash.Delta.StateSha256 = ByteString.CopyFrom(new byte[32]);
        Reject(badHash, "Scene hash mismatch");
        scene.Apply(good);
        Check(scene.Bodies[0].Position.X == latestRecords[0].X / 1024f && scene.SkippedStates == 1,
            "Compact motion was applied against most recent arrival instead of retained base");
        Check(basis[0].X == 100000 && moved[0].X == 100015, "Source or retained base mutated");
        good.Delta.Motions[0].Mass = 0;
        var unchanged = Wrap(5, 5, SceneReplication.Delta(latest, View(5, latestRecords, roster), sim, 4, 5, true));
        scene.Apply(unchanged);
        var recolored = latestRecords.Select(entity => entity.Clone()).ToArray(); recolored[0].Color = 0;
        var full = SceneReplication.Delta(latest, View(6, recolored, roster), sim, 4, 6, true);
        Check(full.Upserts.Count == 1 && full.Motions.Count == 0, "Color change lost full entity update");
        recolored[0].LifeGeneration++;
        Check(SceneReplication.Delta(latest, View(7, recolored, roster), sim, 4, 7, true).Upserts.Count == 1,
            "Life replacement was compacted");
        var extreme = basis[0].Clone(); extreme.VelocityX = int.MaxValue;
        var opposite = extreme.Clone(); opposite.VelocityX = int.MinValue;
        Check(EntityMotionCodec.Create(extreme, opposite) == null, "Overflowing motion delta did not fall back");
        Check(SceneReplication.Delta(first, second, sim, 1, 2).Motions.Count == 0, "Unnegotiated peer got motions");
        Console.WriteLine("COMPACT_DELTA_CHECKS PASS retained_base lost_state zeros absolute_mass lifetime duplicate conflict overflow hash_atomic source_isolation full_fallback legacy");
        Benchmark();
    }

    private static void Benchmark()
    {
        var sim = new MatchSimulation(new MatchConfig(GameMode.Free, players: 50, foodCount: 2850, playerStartMass: 1000));
        var members = Enumerable.Range(0, 50).Select(i => new MemberSpec("compact-" + i, i, "Player " + i)).ToArray();
        var spec = new RoomSpec("COMPACT", "COMPACT", 1, "free", 50, 2850, 1000, members);
        for (int i = 0; i < 50; i++) sim.SetHumanControlled(i, true);
        var commands = new PlayerCommand[50];
        var previous = SceneReplication.CaptureWorld(sim, spec);
        var fullScene = new ReplicatedScene[50]; var compactScene = new ReplicatedScene[50];
        var views = new ViewSnapshot[50];
        for (int slot = 0; slot < 50; slot++)
        {
            views[slot] = SceneReplication.Capture(previous, slot, null);
            var envelope = Wrap(0, 1, new SceneDelta()); envelope.ServerTick = 0; envelope.ClearPayload();
            envelope.Baseline = SceneReplication.Baseline(views[slot], sim, slot, 1);
            fullScene[slot] = new ReplicatedScene(); compactScene[slot] = new ReplicatedScene();
            fullScene[slot].Apply(envelope); compactScene[slot].Apply(envelope);
        }
        long fullBytes = 0, compactBytes = 0, motions = 0; int samples = 0;
        using var inputHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (uint tick = 1; tick <= 80; tick++)
        {
            for (int slot = 0; slot < 50; slot++) commands[slot] = new PlayerCommand {
                Direction = new V2((float)Math.Cos(tick * .02 + slot), (float)Math.Sin(tick * .02 + slot)),
                Feed = true, Split = tick == 2 || tick == 10 || tick == 20 || tick == 30 };
            sim.Step(commands);
            var world = SceneReplication.CaptureWorld(sim, spec);
            for (int slot = 0; slot < 50; slot++)
            {
                var current = SceneReplication.Capture(world, slot, views[slot].View);
                var legacy = Wrap(tick, tick + 1, SceneReplication.Delta(views[slot], current, sim, tick, tick + 1));
                var compact = Wrap(tick, tick + 1, SceneReplication.Delta(views[slot], current, sim, tick, tick + 1, true));
                byte[] bytes = legacy.ToByteArray(), compressed = compact.ToByteArray();
                inputHash.AppendData(bytes); fullBytes += bytes.Length; compactBytes += compressed.Length;
                motions += compact.Delta.Motions.Count; samples++;
                var a = fullScene[slot].Apply(Envelope.Parser.ParseFrom(bytes));
                var b = compactScene[slot].Apply(Envelope.Parser.ParseFrom(compressed));
                Check(a.Committed.StateSha256.Equals(b.Committed.StateSha256) && b.Committed.StateSha256.Equals(current.Hash),
                    "Full and compact scene hashes differ");
                views[slot] = current;
            }
        }
        Check(motions > 0 && compactBytes < fullBytes, "Compact fixture did not reduce payload");
        Console.WriteLine("COMPACT_DELTA_BENCH " + JsonSerializer.Serialize(new { passed = true, mode = spec.Mode, players = sim.Config.Players, samples, motions,
            fullBytes, compactBytes, savedPercent = (1 - (double)compactBytes / fullBytes) * 100,
            fixtureSha256 = Convert.ToHexString(inputHash.GetHashAndReset()),
            scope = "Same 80 authoritative ticks x50 views, actual encoded envelopes and independent full/compact clients, exact canonical hash equivalence; excludes transport headers, reliability retransmissions and CPU/allocation measurement."
        }));
    }
}
