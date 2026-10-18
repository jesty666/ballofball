using System.Diagnostics;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using Ball.Domain;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

internal static class CheckpointScalingProbe
{
    public static void Run(string output)
    {
        output = Path.GetFullPath(output);
        if (File.Exists(output)) throw new IOException("Use a fresh checkpoint probe output path");
        var config = new MatchConfig(GameMode.Free, seed: 4364, players: 50, foodCount: 2850,
            playerStartMass: 16000, uniformStartMass: true);
        var simulation = new MatchSimulation(config);
        for (int owner = 0; owner < config.Players; owner++) simulation.SetHumanControlled(owner, true);
        var commands = new PlayerCommand[config.Players];
        var spec = new RoomSpec("CHECKPOINT-SCALING", "CHECKPOINT-SCALING", 1, "free", 50, 2850, 16000,
            Enumerable.Range(0, 50).Select(owner => new MemberSpec("probe-" + owner, owner, "Probe " + owner)).ToArray(), false, 4364);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { IncludeFields = true, IgnoreReadOnlyProperties = true };
        var points = new List<object>();
        var elapsed = Stopwatch.StartNew();
        int peakBodies = 0, peakFeeds = 0;
        // Warm the exact clone/encoding methods, without advancing the world.
        JsonSerializer.SerializeToUtf8Bytes(simulation.CaptureCheckpoint(), json);
        foreach (int targetTick in new[] { 0, 1500, 7500, 15000, 22500 })
        {
            while (simulation.Tick < targetTick)
            {
                int tick = simulation.Tick;
                for (int owner = 0; owner < commands.Length; owner++)
                {
                    double angle = owner * .37 + tick * .002;
                    var direction = new V2((float)Math.Cos(angle), (float)Math.Sin(angle));
                    bool split = (tick + owner * 17) % 50 == 0;
                    commands[owner] = new PlayerCommand { Direction = direction, Split = split,
                        HasSplitDirection = split, SplitDirection = direction, SplitRatio = .5f,
                        Feed = tick % 150 < 75, TargetRelativeFeed = true };
                }
                simulation.Step(commands);
                peakBodies = Math.Max(peakBodies, simulation.Bodies.Count(body => body.Active));
                peakFeeds = Math.Max(peakFeeds, simulation.Pellets.Skip(config.FoodCount).Count(pellet => pellet.Active));
                if (simulation.Phase == MatchPhase.Finished && simulation.Tick < targetTick)
                    throw new InvalidOperationException("The probe ended before its requested normal-duration tick");
            }
            var captureTimes = new double[9]; var encodeTimes = new double[9];
            var captureAllocations = new long[9]; var encodeAllocations = new long[9];
            MatchSimulationCheckpoint checkpoint = null!;
            byte[] encoded = [];
            for (int sample = 0; sample < captureTimes.Length; sample++)
            {
                long allocated = GC.GetAllocatedBytesForCurrentThread(), started = Stopwatch.GetTimestamp();
                checkpoint = simulation.CaptureCheckpoint();
                captureTimes[sample] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                captureAllocations[sample] = GC.GetAllocatedBytesForCurrentThread() - allocated;
                allocated = GC.GetAllocatedBytesForCurrentThread(); started = Stopwatch.GetTimestamp();
                encoded = JsonSerializer.SerializeToUtf8Bytes(checkpoint, json);
                encodeTimes[sample] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                encodeAllocations[sample] = GC.GetAllocatedBytesForCurrentThread() - allocated;
            }
            var original = GlobalState(simulation, spec);
            var restoreTimes = new double[3];
            for (int sample = 0; sample < restoreTimes.Length; sample++)
            {
                var restored = new MatchSimulation(config);
                long started = Stopwatch.GetTimestamp();
                restored.RestoreCheckpoint(checkpoint);
                restoreTimes[sample] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (original != GlobalState(restored, spec)) throw new InvalidOperationException("Checkpoint global canonical restore mismatch");
            }
            points.Add(new {
                tick = simulation.Tick, simulatedSeconds = simulation.Elapsed, randomOperations = checkpoint.RandomOperations.Length,
                checkpointUtf8Bytes = encoded.Length,
                capture = Summary(captureTimes, captureAllocations), serializeUtf8 = Summary(encodeTimes, encodeAllocations),
                restore = Summary(restoreTimes, null), globalCanonicalSha256 = original,
                authorityBodies = simulation.Bodies.Count(body => body.Active),
                authorityFeeds = simulation.Pellets.Skip(config.FoodCount).Count(pellet => pellet.Active)
            });
            Console.WriteLine($"CHECKPOINT_SCALING_PROGRESS tick={simulation.Tick} operations={checkpoint.RandomOperations.Length} bytes={encoded.Length} elapsed_seconds={elapsed.Elapsed.TotalSeconds:F1}");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, JsonSerializer.Serialize(new {
            completed = true, mode = spec.Mode, players = config.Players, foodCapacity = 2850, startMass = 16000, stepMillis = 40,
            finalTick = simulation.Tick, phase = simulation.Phase.ToString(), elapsedWallSeconds = elapsed.Elapsed.TotalSeconds,
            runtime = new { framework = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
                processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(), processors = Environment.ProcessorCount,
                tieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ?? "runtime default",
                domainSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(MatchSimulation).Assembly.Location))).ToLowerInvariant() },
            peakPostStepBodies = peakBodies, peakPostStepFeeds = peakFeeds, points,
            scope = "Accelerated Domain-only normal 900-second match; actual checkpoint clones and UTF8 serialization, 9 samples per checkpoint; fresh-instance random-stream restore 3 samples. No sockets, disk IO, Unity frames or real-time capacity claim. The whole-world public canonical hash is checked after every restore."
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("CHECKPOINT_SCALING_PROBE PASS report=" + output);
    }

    private static object Summary(double[] millis, long[]? allocations)
    {
        Array.Sort(millis);
        if (allocations is not null) Array.Sort(allocations);
        return new { samples = millis.Length, minimumMillis = millis[0], medianMillis = millis[(millis.Length - 1) / 2],
            maximumMillis = millis[^1], allocatedBytesMedian = allocations is null ? (long?)null : allocations[(allocations.Length - 1) / 2] };
    }
    private static string GlobalState(MatchSimulation simulation, RoomSpec spec)
    {
        var world = SceneReplication.CaptureWorld(simulation, spec);
        var canonical = new CanonicalState { ServerTick = world.Tick, View = new ViewRect { MaxX = 250 * 1024, MaxY = 250 * 1024 } };
        canonical.Entities.Add(world.Entities.Select(entity => entity.Record).OrderBy(entity => entity.EntityId));
        canonical.Players.Add(world.Players);
        return Convert.ToHexString(SHA256.HashData(canonical.ToByteArray())).ToLowerInvariant();
    }
}
