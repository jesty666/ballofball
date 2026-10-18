using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Reflection;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

public static class RoomOperationFenceChecks
{
    private sealed class Clock : TimeProvider
    {
        private long timestamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => timestamp;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(1700000000000);
        public void Advance(TimeSpan elapsed) => timestamp += (long)elapsed.TotalMilliseconds;
    }

    private static RoomSpec Spec(string id, uint generation = 1, string? request = null) =>
        new(request ?? id, id, generation, "free", 1, 0, 100, [new MemberSpec("fence-player", 0, "Fence")]);

    public static async Task Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ball-operation-fence-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
            await CheckRevocationAndSpecification(Path.Combine(directory, "identity"), logs);
            await CheckBoundsAndMonotonicExpiry(Path.Combine(directory, "bounds"), logs);
            await CheckBootAndExclusiveOwner(Path.Combine(directory, "boot"), logs);
            await CheckClosingRetry(Path.Combine(directory, "closing"), logs);
            await CheckCleanupDoesNotBlockLookup(Path.Combine(directory, "io-lock"), logs);
            Console.WriteLine("ROOM_OPERATION_FENCE_CHECKS PASS positive_permit_required revoked_unknown_expired_rejected full_spec_bound bounded_128 monotonic_30s boot_epoch_fences_preboot exclusive_directory closing_delete_retry slow_delete_does_not_block_udp_lookup");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static async Task CheckRevocationAndSpecification(string directory, ILoggerFactory logs)
    {
        using var permits = new RoomCreationPermitStore(Path.Combine(directory, "creation-operations"));
        await using var checkpoints = new RoomCheckpointStore(directory);
        await using var registry = new RoomRegistry(logs, checkpoints, suppliedPermits: permits);
        var spec = Spec("FENCE");
        Reject<RoomOperationFencedException>(() => registry.Provision(new RoomCreationRequest(spec, null)), "Unpermitted creation succeeded");
        var permit = registry.Prepare(spec);
        Check(registry.Prepare(spec) == permit && registry.PendingCreationPermits == 1, "Prepare retry duplicated a grant");
        Reject<InvalidOperationException>(() => registry.Prepare(spec with { Members = [] }), "Prepare weakened the fixed roster");
        Reject<InvalidOperationException>(() => registry.Provision(new RoomCreationRequest(spec with { Members = [] }, permit)), "Permit accepted another roster");
        var fenced = registry.ReconcileOrFence(new RoomReconcileRequest(spec.RoomId, spec.RoomGeneration, spec.RequestId, spec));
        Check(Outcome(fenced) == "fenced", "Absent reconciliation did not fence");
        Reject<RoomOperationFencedException>(() => registry.Provision(new RoomCreationRequest(spec, permit)), "Revoked old POST created a room");
        var next = registry.Prepare(spec);
        Check(next.Nonce != permit.Nonce, "Revoked nonce was reused");
        var actor = registry.Provision(new RoomCreationRequest(spec, next));
        Check(ReferenceEquals(actor, registry.Provision(new RoomCreationRequest(spec, next))), "Idempotent replay recreated an authority");
        Check(Outcome(registry.ReconcileOrFence(new RoomReconcileRequest(spec.RoomId, 1, spec.RequestId, spec))) == "existing", "Existing authority was fenced");
        Reject<InvalidOperationException>(() => registry.ReconcileOrFence(new RoomReconcileRequest(spec.RoomId, 1, "different", spec)), "Reconcile weakened identity");
        Reject<InvalidOperationException>(() => registry.ReconcileOrFence(new RoomReconcileRequest(spec.RoomId, 1, spec.RequestId, spec with { Members = [] })), "Reconcile weakened roster");
        await registry.RemoveAsync(spec.RoomId, 1);
        Reject<RoomOperationFencedException>(() => registry.Provision(new RoomCreationRequest(spec, next)), "Removed authority was recreated by a replay");
    }

    private static async Task CheckBoundsAndMonotonicExpiry(string directory, ILoggerFactory logs)
    {
        var clock = new Clock();
        using var permits = new RoomCreationPermitStore(Path.Combine(directory, "creation-operations"), clock);
        await using var checkpoints = new RoomCheckpointStore(directory);
        await using var registry = new RoomRegistry(logs, checkpoints, clock, permits);
        var first = registry.Prepare(Spec("P0"));
        for (var index = 1; index < RoomCreationPermitStore.Capacity; index++) registry.Prepare(Spec("P" + index));
        Reject<RoomCreationCapacityException>(() => registry.Prepare(Spec("OVER")), "Grant count exceeded its bound");
        Check(registry.PendingCreationPermits == 128, "Wrong grant bound");
        clock.Advance(TimeSpan.FromMilliseconds(29999));
        Check(registry.PendingCreationPermits == 128, "Grant expired too early");
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Check(registry.PendingCreationPermits == 0, "Expired grants were not reclaimed");
        // Wall time never changed. Expiry must use monotonic elapsed time.
        Reject<RoomOperationFencedException>(() => registry.Provision(new RoomCreationRequest(Spec("P0"), first)), "Expired grant created a room after collection");
        var next = registry.Prepare(Spec("P0"));
        Check(next.Nonce != first.Nonce, "Expired nonce was reused");
        Reject<RoomOperationFencedException>(() => registry.Provision(new RoomCreationRequest(Spec("P0"), first)), "A fresh grant revived an old POST nonce");
        registry.ReconcileOrFence(new RoomReconcileRequest("P0", 1, "P0", Spec("P0")));
        Reject<RoomOperationFencedException>(() => registry.Provision(new RoomCreationRequest(Spec("P0"), next)), "Reconcile failed to revoke current same-identity grants");
    }

    private static async Task CheckBootAndExclusiveOwner(string directory, ILoggerFactory logs)
    {
        var operationPath = Path.Combine(directory, "creation-operations");
        RoomCreationPermit old;
        using (var permits = new RoomCreationPermitStore(operationPath))
        {
            Reject<IOException>(() => new RoomCreationPermitStore(operationPath).Dispose(), "Two hosts owned the same operation directory");
            await using var checkpoints = new RoomCheckpointStore(directory);
            await using var registry = new RoomRegistry(logs, checkpoints, suppliedPermits: permits);
            old = registry.Prepare(Spec("REBOOT"));
            registry.ReconcileOrFence(new RoomReconcileRequest("REBOOT", 1, "REBOOT", Spec("REBOOT")));
        }
        using (var permits = new RoomCreationPermitStore(operationPath))
        {
            await using var checkpoints = new RoomCheckpointStore(directory);
            await using var registry = new RoomRegistry(logs, checkpoints, suppliedPermits: permits);
            var next = registry.Prepare(Spec("REBOOT"));
            Check(next.BootEpoch != old.BootEpoch, "Host reboot reused an epoch");
            Check(next.Nonce == old.Nonce, "Fixture did not exercise serial reuse under a distinct epoch");
            Reject<RoomOperationFencedException>(() => registry.Provision(new RoomCreationRequest(Spec("REBOOT"), old)), "Preboot POST survived host restart");
        }
        File.Delete(Path.Combine(operationPath, "boot.json"));
        Reject<IOException>(() => new RoomCreationPermitStore(operationPath).Dispose(), "Missing initialized boot state was silently reset");
    }

    private static async Task CheckClosingRetry(string directory, ILoggerFactory logs)
    {
        using var permits = new RoomCreationPermitStore(Path.Combine(directory, "creation-operations"));
        await using var checkpoints = new RoomCheckpointStore(directory);
        await using var registry = new RoomRegistry(logs, checkpoints, suppliedPermits: permits);
        var spec = Spec("CLOSING");
        var permit = registry.Prepare(spec); registry.Provision(new RoomCreationRequest(spec, permit));
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(spec.RoomId))).ToLowerInvariant();
        var blocked = Path.Combine(directory, digest + ".json"); Directory.CreateDirectory(blocked);
        await RejectAsync<IOException>(() => registry.RemoveAsync(spec.RoomId, 1), "Delete failure was hidden");
        Check(registry.Find(spec.RoomId) is null && registry.Status().Length == 0, "Closing room accepted admission");
        Reject<RoomClosingException>(() => registry.Prepare(Spec(spec.RoomId, 2, "next")), "New authority entered before old checkpoint deletion");
        await RejectAsync<IOException>(() => registry.RemoveAsync(spec.RoomId, 1), "Failed deletion became false/not-found on retry");
        Directory.Delete(blocked);
        Check(await registry.RemoveAsync(spec.RoomId, 1), "Retry did not complete old identity cleanup");
        var next = Spec(spec.RoomId, 2, "next");
        registry.Provision(new RoomCreationRequest(next, registry.Prepare(next)));
        Reject<InvalidOperationException>(() => registry.Provision(new RoomCreationRequest(spec, permit)), "Old POST replaced the next identity");
    }

    private static async Task CheckCleanupDoesNotBlockLookup(string directory, ILoggerFactory logs)
    {
        using var permits = new RoomCreationPermitStore(Path.Combine(directory, "creation-operations"));
        await using var checkpoints = new RoomCheckpointStore(directory);
        await using var registry = new RoomRegistry(logs, checkpoints, suppliedPermits: permits);
        registry.Provision(Spec("KEEP-LIVE")); registry.Provision(Spec("DELETE-SLOW"));
        object Field(string name) => typeof(RoomCheckpointStore).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(checkpoints)!;
        var ioGate = Field("ioGate"); var stateGate = Field("stateGate");
        var deleted = (HashSet<string>)Field("deleted");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var concurrentRegistered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disk = Task.Run(() => { lock (ioGate) { entered.SetResult(); release.Task.GetAwaiter().GetResult(); } });
        await entered.Task;
        Task<bool>? first = null, concurrent = null;
        bool responsive = false, concurrentJoined = false, firstRemoved = false, concurrentRemoved = false;
        try
        {
            // Task.Run also lets the pre-fix implementation reach its blocking
            // Delete without blocking this test coordinator's own thread.
            first = Task.Run(() => registry.RemoveAsync("DELETE-SLOW", 1));
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (true)
            {
                bool waitingForDisk; lock (stateGate) waitingForDisk = deleted.Contains("DELETE-SLOW");
                if (waitingForDisk) break;
                Check(DateTime.UtcNow < deadline, "Cleanup did not reach its controlled disk wait"); await Task.Delay(5);
            }
            concurrent = Task.Run(async () =>
            {
                var operation = registry.RemoveAsync("DELETE-SLOW", 1);
                concurrentRegistered.SetResult();
                return await operation;
            });
            var lookup = Task.Run(() => registry.Find("KEEP-LIVE"));
            responsive = await Task.WhenAny(lookup, Task.Delay(1000)) == lookup && await lookup is not null;
            // Scheduling Task.Run alone does not prove the second DELETE has
            // entered RemoveAsync. Keep disk blocked until it has registered
            // its pending operation; otherwise a busy pool can run it only
            // after deletion completes and legitimately return not-found.
            concurrentJoined = await Task.WhenAny(concurrentRegistered.Task, Task.Delay(1000)) == concurrentRegistered.Task;
        }
        finally
        {
            release.SetResult(); await disk;
            if (first is not null) firstRemoved = await first;
            if (concurrent is not null) concurrentRemoved = await concurrent;
        }
        Check(responsive, "A slow checkpoint deletion blocked the registry lock used by UDP Find");
        Check(concurrentJoined, "Concurrent cleanup did not enter while deletion was pending");
        Check(firstRemoved && concurrentRemoved, "Concurrent cleanup did not share the pending deletion result");
    }

    private static string? Outcome(object result) => JsonSerializer.SerializeToElement(result).GetProperty("outcome").GetString();
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Reject<T>(Action operation, string message) where T : Exception
    { try { operation(); } catch (T) { return; } throw new InvalidOperationException(message); }
    private static async Task RejectAsync<T>(Func<Task<bool>> operation, string message) where T : Exception
    { try { await operation(); } catch (T) { return; } throw new InvalidOperationException(message); }
}
