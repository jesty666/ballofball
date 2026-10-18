using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

internal static class CheckpointRuntimeMetricsChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static async Task Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ball-checkpoint-metrics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await CheckSlowWriter(Path.Combine(directory, "slow"));
            await CheckFailureAndDelete(Path.Combine(directory, "failure"));
            await CheckDeleteRecreate(Path.Combine(directory, "recreate"), 1);
            await CheckDeleteRecreate(Path.Combine(directory, "new-generation"), 2);
            Console.WriteLine("CHECKPOINT_RUNTIME_METRICS_CHECKS PASS no_sample_null slow_io_actor_advances coalesced_pending persisted_tick_bytes failure_recovery delete_cleanup same_and_new_generation_recreate");
        }
        finally { Directory.Delete(directory, true); }
    }
    private static JsonElement Metrics(RoomCheckpointStore store) => JsonSerializer.SerializeToElement(store.RuntimeMetrics, Json);
    private static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
    private static RoomSpec Spec(string id) => new(id, id, 1, "free", 1, 12, 1000, [new("player", 0, "Player")], false, 4364);
    private static string FileFor(string directory, string id) => Path.Combine(directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))).ToLowerInvariant() + ".json");

    private static async Task CheckSlowWriter(string directory)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool first = true;
        await using var store = new RoomCheckpointStore(directory, async (_, token) =>
        {
            if (!first) return;
            first = false; entered.SetResult(); await release.Task.WaitAsync(token);
        });
        var empty = Metrics(store);
        Check(empty.GetProperty("timings").GetProperty("serialize").GetProperty("samples").GetInt64() == 0 &&
            empty.GetProperty("timings").GetProperty("serialize").GetProperty("p99UpperBound").ValueKind == JsonValueKind.Null,
            "An unobserved checkpoint duration was reported as zero latency");
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Error));
        var spec = Spec("METRICS-SLOW");
        var actor = new RoomActor(spec, logs.CreateLogger("slow-checkpoint-metrics"), store);
        bool stopped = false;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var elapsed = Stopwatch.StartNew();
            while ((actor.CurrentTick < 75 || Metrics(store).GetProperty("rooms").EnumerateArray().Single().GetProperty("lastEnqueuedTick").GetInt32() < 75) &&
                elapsed.Elapsed.TotalSeconds < 5) await Task.Delay(5);
            Check(actor.CurrentTick >= 75, "A delayed checkpoint writer blocked authority ticks");
            var waiting = Metrics(store);
            Check(waiting.GetProperty("inFlight").GetInt32() == 1 && waiting.GetProperty("pendingRooms").GetInt32() == 1 &&
                waiting.GetProperty("coalescedPending").GetInt64() > 0, "The slow writer's bounded coalescing was not measured");
            var room = waiting.GetProperty("rooms").EnumerateArray().Single();
            Check(room.GetProperty("lastEnqueuedTick").GetInt32() >= 75 &&
                room.GetProperty("lastPersistedCapturedTick").ValueKind == JsonValueKind.Null &&
                room.GetProperty("lastPersistedCaptureAgeMillis").ValueKind == JsonValueKind.Null,
                "Enqueued state was mislabeled as successfully persisted");
            release.SetResult();
            stopped = true; await actor.StopAsync(true);
            var complete = Metrics(store);
            room = complete.GetProperty("rooms").EnumerateArray().Single();
            int persisted = room.GetProperty("lastPersistedCapturedTick").GetInt32();
            var saved = store.LoadAll().Single();
            long fileBytes = new FileInfo(FileFor(directory, spec.RoomId)).Length;
            Check(persisted == actor.CurrentTick && saved.Checkpoint.Tick == persisted &&
                room.GetProperty("lastWrittenUtf8Bytes").GetInt64() == fileBytes && fileBytes > 0,
                "Checkpoint completion tick or byte count disagrees with the actual file");
            Check(complete.GetProperty("successfulWrites").GetInt64() >= 2 &&
                complete.GetProperty("failedWrites").GetInt64() == 0 && complete.GetProperty("unknownWrittenByteSamples").GetInt64() == 0,
                "Successful persistence observations were lost");
        }
        finally
        {
            release.TrySetResult();
            if (!stopped) await actor.StopAsync(true);
        }
    }

    private static async Task CheckFailureAndDelete(string directory)
    {
        bool fail = true;
        await using var store = new RoomCheckpointStore(directory, (_, _) => fail ? Task.FromException(new IOException("fixture write failure")) : Task.CompletedTask);
        var spec = Spec("METRICS-FAILURE");
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 12, playerStartMass: 1000, uniformStartMass: true));
        try
        {
            await store.EnqueueDurableAsync(spec, simulation.CaptureCheckpoint(), new RoomAdmissionCheckpoint());
            throw new InvalidOperationException("A failed fixture write was acknowledged as durable");
        }
        catch (IOException) { }
        var failed = Metrics(store);
        Check(failed.GetProperty("failedWrites").GetInt64() == 1 && failed.GetProperty("successfulWrites").GetInt64() == 0 &&
            failed.GetProperty("knownFailedRooms").GetInt32() == 1, "A failed write was omitted or counted as success");
        fail = false;
        simulation.Step([new PlayerCommand()]);
        await store.EnqueueDurableAsync(spec, simulation.CaptureCheckpoint(), new RoomAdmissionCheckpoint());
        var recovered = Metrics(store);
        Check(recovered.GetProperty("successfulWrites").GetInt64() == 1 && recovered.GetProperty("knownFailedRooms").GetInt32() == 0 &&
            recovered.GetProperty("rooms").EnumerateArray().Single().GetProperty("lastPersistedCapturedTick").GetInt32() == 1,
            "Recovered persistence did not publish its own captured tick");
        string file = FileFor(directory, spec.RoomId);
        File.Delete(file); Directory.CreateDirectory(file);
        try { store.Delete(spec.RoomId); throw new InvalidOperationException("A blocked checkpoint delete succeeded"); }
        catch (IOException) { }
        var blocked = Metrics(store);
        Check(blocked.GetProperty("failedDeletes").GetInt64() == 1 && blocked.GetProperty("rooms").GetArrayLength() == 1,
            "A failed delete erased the room's persistence observations");
        Directory.Delete(file); store.Delete(spec.RoomId);
        var deleted = Metrics(store);
        Check(deleted.GetProperty("successfulDeletes").GetInt64() == 1 && deleted.GetProperty("rooms").GetArrayLength() == 0 &&
            deleted.GetProperty("knownFailedRooms").GetInt32() == 0,
            "A successful delete retained active-room metric state");
        Check(deleted.GetProperty("retainedRevisionKeys").GetInt32() == 1 && deleted.GetProperty("retainedDeletedKeys").GetInt32() == 1,
            "Observability silently removed the existing deletion fencing state");
    }

    private static async Task CheckDeleteRecreate(string directory, uint generation)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWriter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool first = true;
        await using var store = new RoomCheckpointStore(directory, async (_, token) =>
        {
            if (!first) return;
            first = false; entered.SetResult(); await releaseWriter.Task.WaitAsync(token);
        });
        var spec = Spec("METRICS-RECREATE");
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 12, playerStartMass: 1000, uniformStartMass: true));
        store.Enqueue(spec, simulation.CaptureCheckpoint(), new RoomAdmissionCheckpoint());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var ioGate = typeof(RoomCheckpointStore).GetField("ioGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(store)!;
        var owned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var unlock = new ManualResetEventSlim();
        var hold = Task.Run(() => { lock (ioGate) { owned.SetResult(); if (!unlock.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("Fixture IO gate was not released"); } });
        await owned.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Task? deletion = null;
        try
        {
            deletion = Task.Run(() => store.Delete(spec.RoomId));
            var clock = Stopwatch.StartNew();
            while (Metrics(store).GetProperty("retainedDeletedKeys").GetInt32() == 0 && clock.Elapsed.TotalSeconds < 3) await Task.Delay(5);
            Check(Metrics(store).GetProperty("retainedDeletedKeys").GetInt32() == 1, "Delete fixture did not enter its state fence");
            simulation.Step([new PlayerCommand()]);
            var replacement = spec with { RoomGeneration = generation };
            var durable = store.EnqueueDurableAsync(replacement, simulation.CaptureCheckpoint(), new RoomAdmissionCheckpoint());
            unlock.Set(); await hold; await deletion;
            var pending = Metrics(store).GetProperty("rooms").EnumerateArray().Single();
            Check(pending.GetProperty("roomGeneration").GetUInt32() == generation && pending.GetProperty("lastEnqueuedTick").GetInt32() == 1 &&
                pending.GetProperty("lastPersistedCapturedTick").ValueKind == JsonValueKind.Null,
                "Delete removed a concurrently recreated room's observation");
            releaseWriter.SetResult(); await durable.WaitAsync(TimeSpan.FromSeconds(3)); await store.FlushAsync();
            var saved = store.LoadAll().Single();
            var complete = Metrics(store).GetProperty("rooms").EnumerateArray().Single();
            Check(saved.Checkpoint.Tick == 1 && saved.Spec.RoomGeneration == generation &&
                complete.GetProperty("lastPersistedCapturedTick").GetInt32() == 1 && complete.GetProperty("successfulWrites").GetInt64() == 1,
                "An old write's observation crossed the delete/recreate fence");
        }
        finally
        {
            unlock.Set(); releaseWriter.TrySetResult(); await hold;
            if (deletion is not null) await deletion;
        }
    }
}
