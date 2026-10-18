using System.Security.Cryptography;
using System.Text;
using Ball.Domain;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

public static class RoomCheckpointChecks
{
    public static async Task Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ball-room-checkpoint-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
            var spec = new RoomSpec("ROOM-CHECKPOINT", "ROOM-CHECKPOINT", 1, "free", 1, 12, 1000,
                [new MemberSpec("checkpoint-player", 0, "指南针")], false, 4242);
            var store = new RoomCheckpointStore(directory);
            var first = new RoomRegistry(logs, store);
            var room = first.Provision(spec);
            await Task.Delay(180);
            await store.FlushAsync();
            Check(room.CurrentTick > 0, "Room did not advance before persistence");
            await first.DisposeAsync();
            // Disposal drains the actor and persists its final tick. Reading
            // before disposal raced that final step on the slower Linux host.
            int beforeTick = room.CurrentTick;
            var saved = store.LoadAll().Single();
            Check(saved.Checkpoint.Tick == beforeTick, "Final stopped tick was not persisted");
            var stoppedSimulation = (MatchSimulation)typeof(RoomActor).GetField("simulation",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(room)!;
            var expected = new MatchSimulation(stoppedSimulation.Config);expected.RestoreCheckpoint(saved.Checkpoint);
            Check(SimulationBaseline.Capture(expected,1,1).Encode().SequenceEqual(SimulationBaseline.Capture(stoppedSimulation,1,1).Encode()),
                "Persisted checkpoint differs from stopped simulation");
            await store.DisposeAsync();

            var restoredStore = new RoomCheckpointStore(directory);
            var restoredRegistry = new RoomRegistry(logs, restoredStore);
            var restored = restoredRegistry.Find(spec.RoomId);
            Check(restored is not null, "Room checkpoint was not loaded");
            await restoredRegistry.DisposeAsync();
            // A restored actor starts its timer immediately. Compare its full
            // state after the same number of authoritative steps, rather than
            // assuming that constructor/JIT/IO takes less than forty ms.
            int afterTick=restored!.CurrentTick;
            Check(afterTick>=beforeTick,"Restored room lost authoritative ticks");
            for(int tick=beforeTick;tick<afterTick;tick++)expected.Step(new PlayerCommand[spec.Players]);
            var actual=new MatchSimulation(stoppedSimulation.Config);actual.RestoreCheckpoint(restoredStore.LoadAll().Single().Checkpoint);
            Check(SimulationBaseline.Capture(expected,1,1).Encode().SequenceEqual(SimulationBaseline.Capture(actual,1,1).Encode()),
                "Restored simulation differs from checkpoint plus elapsed authoritative steps");
            await restoredStore.DisposeAsync();
            Console.WriteLine("ROOM_CHECKPOINT_CHECKS PASS tick=" + beforeTick);

            await CheckDrainAndWriteRecovery(directory);
            await CheckFailedDispose(directory);
            await CheckFinishedCheckpoint(directory, logs);
        }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
            catch (IOException) { }
        }
    }

    private static async Task CheckFinishedCheckpoint(string directory, ILoggerFactory logs)
    {
        var spec = new RoomSpec("FINISHED", "FINISHED", 1, "free", 1, 0, 1000, []);
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 0,
            playerStartMass: 1000, uniformStartMass: true));
        var checkpoint = simulation.CaptureCheckpoint();
        checkpoint.Tick = 22500;
        checkpoint.Phase = (int)MatchPhase.Finished;
        await using var store = new RoomCheckpointStore(Path.Combine(directory, "finished"));
        await using var actor = new RoomActor(spec, logs.CreateLogger("finished-checkpoint"), store, checkpoint);
        var timeout = DateTime.UtcNow.AddSeconds(2);
        while (store.LoadAll().Count == 0 && DateTime.UtcNow < timeout) await Task.Delay(5);
        await store.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2));
        var first = store.LoadAll().Single();
        await Task.Delay(240);
        await store.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2));
        var later = store.LoadAll().Single();
        Check(actor.CurrentTick == 22500 && first.CapturedAtUnixMs == later.CapturedAtUnixMs,
            "Finished room repeatedly captured and wrote the same stopped simulation tick");
        Console.WriteLine("ROOM_CHECKPOINT_FINISHED_CHECKS PASS ended_tick_saved_once");
    }

    private static async Task CheckDrainAndWriteRecovery(string directory)
    {
        var spec = new RoomSpec("DRAIN", "DRAIN", 1, "free", 1, 0, 1000, []);
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 0));
        await using var store = new RoomCheckpointStore(Path.Combine(directory, "drain"));
        for (int i = 0; i < 100; i++)
        {
            simulation.Step([new PlayerCommand()]);
            store.Enqueue(spec, simulation.CaptureCheckpoint());
            await store.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Check(store.LoadAll().Single().Checkpoint.Tick == simulation.Tick,
                "Flush completed before the final queued checkpoint reached disk");
        }

        var badSpec = spec with { RoomId = "WRITE-FAILURE", RequestId = "WRITE-FAILURE" };
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(badSpec.RoomId))).ToLowerInvariant();
        var blockedPath = Path.Combine(directory, "drain", digest + ".json");
        Directory.CreateDirectory(blockedPath);
        store.Enqueue(badSpec, simulation.CaptureCheckpoint());
        bool failureReported = false;
        try { await store.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (IOException) { failureReported = true; }
        Check(failureReported, "Failed checkpoint write did not surface from FlushAsync");
        Directory.Delete(blockedPath);
        simulation.Step([new PlayerCommand()]);
        store.Enqueue(badSpec, simulation.CaptureCheckpoint());
        await store.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Check(store.LoadAll().Single(envelope => envelope.Spec.RoomId == badSpec.RoomId).Checkpoint.Tick == simulation.Tick,
            "Checkpoint writer did not recover after a temporary disk error");
        Console.WriteLine("ROOM_CHECKPOINT_DRAIN_CHECKS PASS final_write_wait io_failure_reported writer_recovers");
    }

    private static async Task CheckFailedDispose(string directory)
    {
        var spec = new RoomSpec("DISPOSE-FAILURE", "DISPOSE-FAILURE", 1, "free", 1, 0, 1000, []);
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 0));
        var failedDirectory = Path.Combine(directory, "failed-dispose");
        var store = new RoomCheckpointStore(failedDirectory);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(spec.RoomId))).ToLowerInvariant();
        Directory.CreateDirectory(Path.Combine(failedDirectory, digest + ".json"));
        store.Enqueue(spec, simulation.CaptureCheckpoint());
        bool failureReported = false;
        try { await store.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (IOException) { failureReported = true; }
        Check(failureReported, "Disposal did not report its failed checkpoint write");
        Console.WriteLine("ROOM_CHECKPOINT_DISPOSE_CHECKS PASS io_failure_exits_without_hanging");
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
