using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using SceneDelta = Ball.Network.V1.SceneDelta;

internal static class ReplicationOrderChecks
{
    private static void Check(bool condition, string reason)
    { if (!condition) throw new InvalidOperationException(reason); }

    // Independent reference for the pre-cache sorting/dictionary algorithm.
    private static SceneDelta ReferenceDelta(ViewSnapshot previous, ViewSnapshot current,
        MatchSimulation simulation, bool compact)
    {
        var result = new SceneDelta { BaseStateId = 1, StateId = 2, View = current.View, StateSha256 = current.Hash };
        foreach (var entity in current.Entities.Values.OrderBy(entity => entity.EntityId))
        {
            if (!previous.Entities.TryGetValue(entity.EntityId, out var old)) result.Upserts.Add(entity);
            else if (!entity.Equals(old))
            {
                var motion = compact ? EntityMotionCodec.Create(old, entity) : null;
                if (motion != null && motion.CalculateSize() < entity.CalculateSize()) result.Motions.Add(motion);
                else result.Upserts.Add(entity);
            }
        }
        foreach (var old in previous.Entities.Values.OrderBy(entity => entity.EntityId))
        {
            if (current.Entities.ContainsKey(old.EntityId)) continue;
            int slot = (int)(old.EntityId & uint.MaxValue) - 1;
            bool alive = old.Kind switch {
                EntityKind.Body => simulation.Bodies[slot].Active && simulation.Bodies[slot].Generation == old.LifeGeneration,
                EntityKind.Food or EntityKind.Feed => simulation.Pellets[slot].Active && simulation.Pellets[slot].LifeGeneration == old.LifeGeneration,
                EntityKind.Virus => simulation.VirusActive[slot] && simulation.VirusGenerations[slot] == old.LifeGeneration,
                _ => false
            };
            result.Removals.Add(new EntityRemoval { EntityId = old.EntityId, LifeGeneration = old.LifeGeneration, Hidden = alive });
        }
        for (int i = 0; i < current.Players.Length; i++)
            if (!current.Players[i].Equals(previous.Players[i])) result.Players.Add(current.Players[i]);
        return result;
    }

    public static void Run()
    {
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, players: 50, foodCount: 2850,
            playerStartMass: 1000, uniformStartMass: true));
        var spec = new RoomSpec("ORDER", "ORDER", 1, "free", 50, 2850, 1000,
            Enumerable.Range(0, 50).Select(slot => new MemberSpec("order-" + slot, slot, "Player " + slot)).ToArray());
        for (int slot = 0; slot < 50; slot++) simulation.SetHumanControlled(slot, true);
        var previousWorld = SceneReplication.CaptureWorld(simulation, spec);
        var previous = Enumerable.Range(0, 50).Select(slot => SceneReplication.Capture(previousWorld, slot, null)).ToArray();
        var commands = new PlayerCommand[50];
        for (int tick = 1; tick <= 12; tick++)
        {
            for (int slot = 0; slot < 50; slot++) commands[slot] = new PlayerCommand {
                Direction = new V2((float)Math.Cos(slot + tick * .05), (float)Math.Sin(slot + tick * .05)),
                Feed = true, Split = tick == 2 || tick == 6 || tick == 10, SplitRatio = .5f
            };
            simulation.Step(commands);
        }
        var world = SceneReplication.CaptureWorld(simulation, spec);
        var current = Enumerable.Range(0, 50).Select(slot => SceneReplication.Capture(world, slot, previous[slot].View)).ToArray();
        var subsets = current.Select(view => view with {
            Entities = view.Entities.Where(pair => pair.Key % 3 != 0).Reverse().ToDictionary(pair => pair.Key, pair => pair.Value)
        }).ToArray();
        // Construct independent snapshots: a record copy shares its cached order.
        for (int slot = 0; slot < 50; slot++) subsets[slot] = new ViewSnapshot(current[slot].Tick,
            current[slot].ObservedSlot, subsets[slot].Entities, current[slot].Players, current[slot].View, current[slot].Hash);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int cases = 0;
        foreach (bool compact in new[] { false, true })
        {
            for (int slot = 0; slot < 50; slot++)
            {
                var pairs = new[] { (previous[slot], current[slot]), (current[slot], subsets[slot]),
                    (subsets[slot], current[slot]), (current[slot], current[slot]) };
                foreach (var (basis, next) in pairs)
                {
                    var reference = ReferenceDelta(basis, next, simulation, compact).ToByteArray();
                    var actual = SceneReplication.Delta(basis, next, simulation, 1, 2, compact).ToByteArray();
                    Check(reference.AsSpan().SequenceEqual(actual), "Sorted merge changed encoded delta");
                    digest.AppendData(actual); cases++;
                }
                var empty = new ViewSnapshot(world.Tick, (uint)slot, new(), current[slot].Players,
                    current[slot].View, current[slot].Hash);
                foreach (var (basis, next) in new[] { (empty, current[slot]), (current[slot], empty), (empty, empty) })
                {
                    Check(ReferenceDelta(basis, next, simulation, compact).ToByteArray().AsSpan().SequenceEqual(
                        SceneReplication.Delta(basis, next, simulation, 1, 2, compact).ToByteArray()), "Empty merge boundary failed");
                    cases++;
                }
            }
        }
        // Worst-case full AOI, same immutable records for both measured paths.
        var fullView = new ViewRect { MaxX = 250 * 1024, MaxY = 250 * 1024 };
        for (int slot = 0; slot < 50; slot++)
        {
            previousWorld.Views[slot] = fullView; world.Views[slot] = fullView;
            previous[slot] = SceneReplication.Capture(previousWorld, slot, null);
            current[slot] = SceneReplication.Capture(world, slot, null);
        }
        object Measure(bool reference)
        {
            const int count = 1000;
            SceneDelta One(int index) => reference ? ReferenceDelta(previous[index % 50], current[index % 50], simulation, true) :
                SceneReplication.Delta(previous[index % 50], current[index % 50], simulation, 1, 2, true);
            for (int i = 0; i < 100; i++) _ = One(i).CalculateSize();
            var timings = new double[count];
            long before = GC.GetAllocatedBytesForCurrentThread(), started = Stopwatch.GetTimestamp(), bytes = 0;
            for (int i = 0; i < count; i++)
            {
                long stamp = Stopwatch.GetTimestamp(); bytes += One(i).CalculateSize();
                timings[i] = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Array.Sort(timings);
            return new { reference, count, encodedBytes = bytes, allocatedBytes = allocated,
                bytesPerDelta = (double)allocated / count, elapsedMillis = elapsed, p95Millis = timings[949] };
        }
        Console.WriteLine("REPLICATION_ORDER_CHECKS PASS cases=" + cases + " fixture_sha256=" +
            Convert.ToHexString(digest.GetHashAndReset()));
        Console.WriteLine("REPLICATION_ORDER_BENCH " + JsonSerializer.Serialize(new {
            mode = spec.Mode, players = simulation.Config.Players, entities = world.Entities.Length, legacy = Measure(true), current = Measure(false),
            scope = "Same 50 pre-captured full-AOI snapshot pairs repeated1000 times; delta construction and CalculateSize only. Excludes capture, protobuf serialization, sockets, client presentation and Android."
        }));
    }
}
