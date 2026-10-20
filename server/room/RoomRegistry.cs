using System.Collections.Concurrent;
using System.Text.Json;
using Ball.Domain;

namespace Ball.RoomServer;

public sealed class RoomRegistry : IAsyncDisposable
{
    private readonly ILoggerFactory logs;
    private readonly Admission? locationAdmission;
    private readonly ConcurrentDictionary<string, RoomActor> rooms = new();
    private readonly object provisionLock = new();
    private readonly bool ownsStore;
    private readonly RoomCheckpointStore checkpoints;
    private readonly RoomCreationPermitStore permits;
    private readonly bool ownsPermits;
    private readonly TimeProvider clock;
    private sealed record Closing(RoomActor Actor, Task Stop) { public Task? Cleanup { get; set; } }
    private readonly Dictionary<string, Closing> closing = new(StringComparer.Ordinal);

    public RoomRegistry(ILoggerFactory logs, RoomCheckpointStore? suppliedStore = null,
        TimeProvider? timeProvider = null, RoomCreationPermitStore? suppliedPermits = null, Admission? locationAdmission = null)
    {
        this.logs = logs; this.locationAdmission = locationAdmission;
        ownsStore = suppliedStore is null;
        checkpoints = suppliedStore ??
            new RoomCheckpointStore(Path.Combine(Path.GetTempPath(), "ball-room-checkpoints-" + Guid.NewGuid().ToString("N")));
        clock = timeProvider ?? TimeProvider.System;
        ownsPermits = suppliedPermits is null;
        permits = suppliedPermits ?? new RoomCreationPermitStore(
            Path.Combine(Path.GetTempPath(), "ball-room-operations-" + Guid.NewGuid().ToString("N")), clock);
        foreach (var envelope in checkpoints.LoadAll())
        {
            try
            {
                var room = new RoomActor(envelope.Spec, logs.CreateLogger<RoomActor>(), checkpoints, envelope.Checkpoint,
                    envelope.Admission, clock, locationAdmission: locationAdmission);
                rooms[envelope.Spec.RoomId] = room;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or JsonException or IOException or UnauthorizedAccessException)
            {
                logs.CreateLogger<RoomRegistry>().LogWarning(error, "Ignoring invalid room checkpoint");
            }
        }
    }
    public RoomActor? Find(string id) { lock (provisionLock) return closing.ContainsKey(id) ? null : rooms.GetValueOrDefault(id); }
    public bool Healthy
    {get {lock(provisionLock)return rooms.Values.All(room=>closing.ContainsKey(room.Spec.RoomId)||!room.IsFaulted);}}
    public object[] Status() { lock (provisionLock) return rooms.Values.Where(room => !closing.ContainsKey(room.Spec.RoomId)).Select(room => room.Status).ToArray(); }
    public object[] RuntimeMetrics()
    {
        RoomActor[] active;
        lock (provisionLock) active = rooms.Values.Where(room => !closing.ContainsKey(room.Spec.RoomId)).ToArray();
        return active.Select(room => room.RuntimeMetrics).ToArray();
    }
    public int PendingCreationPermits => permits.PendingCount;
    public RoomSpectatingSnapshot[] Spectating()
    {
        lock(provisionLock) return rooms.Values.Where(room=>!closing.ContainsKey(room.Spec.RoomId)&&!room.IsFaulted)
            .Select(room=>room.Spectating).OfType<RoomSpectatingSnapshot>().Where(room=>room.Players.Length>0).ToArray();
    }

    private static RoomSpec Snapshot(RoomSpec spec)
    {
        if (spec is null || string.IsNullOrWhiteSpace(spec.RequestId) || spec.RequestId.Length > 128 ||
            string.IsNullOrWhiteSpace(spec.RoomId) || spec.RoomId.Length > 64 || spec.RoomGeneration == 0 ||
            spec.Mode is not ("free" or "teams") || (spec.Mode == "free" && spec.Players > MatchConfig.MaxFreePlayers) ||
            spec.DurationSeconds is < 1 or > 3600 || spec.FoodCount is < 0 or > 10000 || spec.Members is null || spec.Members.Length > spec.Players ||
            spec.Members.Any(member => member is null || string.IsNullOrWhiteSpace(member.AccountId) || member.AccountId.Length > 128 ||
                string.IsNullOrWhiteSpace(member.Nickname) || member.Nickname.Length > 32 || member.PlayerSlot < 0 || member.PlayerSlot >= spec.Players) ||
            spec.Members.Select(member => member.AccountId).Distinct().Count() != spec.Members.Length ||
            spec.Members.Select(member => member.PlayerSlot).Distinct().Count() != spec.Members.Length || !float.IsFinite(spec.PlayerStartMass))
            throw new ArgumentException("Invalid room specification");
        _ = new MatchConfig(spec.Mode == "teams" ? GameMode.Teams : GameMode.Free, seed: spec.Seed,
            duration: spec.DurationSeconds, players: spec.Players, foodCount: spec.FoodCount, playerStartMass: spec.PlayerStartMass, uniformStartMass: true,
            interactions: (InteractionSchedule)spec.InteractionSchedule, decay: (DecayPolicy)spec.DecayPolicy,
            virusCapacity: (VirusCapacityPolicy)spec.VirusCapacityPolicy);
        return spec with { Members = spec.Members.ToArray() };
    }

    public RoomCreationPermit Prepare(RoomSpec specification)
    {
        var spec = Snapshot(specification);
        lock (provisionLock)
        {
            if (closing.ContainsKey(spec.RoomId)) throw new RoomClosingException();
            if (rooms.TryGetValue(spec.RoomId, out var existing) &&
                RoomCreationPermitStore.Canonical(existing.Spec) != RoomCreationPermitStore.Canonical(spec))
                throw new InvalidOperationException("Room already exists with different specification");
            return permits.Prepare(spec);
        }
    }

    public object ReconcileOrFence(RoomReconcileRequest expected)
    {
        if (string.IsNullOrWhiteSpace(expected.RoomId) || expected.RoomId.Length > 64 || expected.RoomGeneration == 0 ||
            string.IsNullOrWhiteSpace(expected.RequestId) || expected.RequestId.Length > 128) throw new ArgumentException("Invalid room operation identity");
        if (expected.Spec is not null && !RoomCreationPermitStore.Identity(expected.Spec, expected.RoomId, expected.RoomGeneration, expected.RequestId))
            throw new InvalidOperationException("Room operation identity conflict");
        lock (provisionLock)
        {
            if (closing.ContainsKey(expected.RoomId)) throw new RoomClosingException();
            if (rooms.TryGetValue(expected.RoomId, out var existing))
            {
                if (!RoomCreationPermitStore.Identity(existing.Spec, expected.RoomId, expected.RoomGeneration, expected.RequestId) ||
                    expected.Spec is null || RoomCreationPermitStore.Canonical(existing.Spec) != RoomCreationPermitStore.Canonical(expected.Spec))
                    throw new InvalidOperationException("Room operation specification conflict");
                permits.Fence(expected);
                return new { outcome = "existing", room = existing.Status };
            }
            permits.Fence(expected);
            return new { outcome = "fenced" };
        }
    }

    public RoomActor Provision(RoomSpec spec)
        => Provision(new RoomCreationRequest(spec, Prepare(spec))); // Trusted in-process test/fixture convenience only.

    public RoomActor Provision(RoomCreationRequest request)
    {
        var spec = Snapshot(request.Spec);
        lock (provisionLock)
        {
            if (closing.ContainsKey(spec.RoomId)) throw new RoomClosingException();
            if (rooms.TryGetValue(spec.RoomId, out var existing))
            {
                if (RoomCreationPermitStore.Canonical(existing.Spec) != RoomCreationPermitStore.Canonical(spec)) throw new InvalidOperationException("Room already exists with different specification");
                permits.Fence(new RoomReconcileRequest(spec.RoomId, spec.RoomGeneration, spec.RequestId, spec));
                return existing;
            }
            if (rooms.Count >= 8) throw new InvalidOperationException("Room host is at capacity");
            permits.Consume(spec, request.Permit);
            var room = new RoomActor(spec, logs.CreateLogger<RoomActor>(), checkpoints, timeProvider: clock, locationAdmission: locationAdmission);
            rooms[spec.RoomId] = room; return room;
        }
    }

    public async Task<bool> RemoveAsync(string id, uint generation)
    {
        Closing removal;
        Task cleanup;
        lock (provisionLock)
        {
            if (closing.TryGetValue(id, out var current))
            {
                if (current.Actor.Spec.RoomGeneration != generation) return false;
                removal = current;
            }
            else
            {
                if (!rooms.TryGetValue(id, out var room) || room.Spec.RoomGeneration != generation) return false;
                permits.Fence(new RoomReconcileRequest(id, generation, room.Spec.RequestId, room.Spec));
                removal = new Closing(room, room.StopForDeletionAsync()); closing.Add(id, removal);
            }
            // Every concurrent old DELETE shares one cleanup operation. The
            // filesystem wait never owns the global registry/UDP lookup lock.
            cleanup = removal.Cleanup ??= Task.Run(async () =>
            {
                try { await removal.Stop.ConfigureAwait(false); }
                catch (RoomPlayerHistoryPersistenceException) { removal.Actor.FlushPlayerHistoryAfterStop(); }
                checkpoints.Delete(id);
                lock (provisionLock)
                {
                    if (closing.TryGetValue(id, out var current) && ReferenceEquals(current, removal))
                    { closing.Remove(id); rooms.TryRemove(id, out _); }
                }
            });
        }
        try { await cleanup.ConfigureAwait(false); return true; }
        catch
        {
            lock (provisionLock)
                if (closing.TryGetValue(id, out var current) && ReferenceEquals(current, removal) &&
                    ReferenceEquals(current.Cleanup, cleanup)) current.Cleanup = null;
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            foreach (var room in rooms.Values)
            {
                Task? cleanup;
                lock (provisionLock) cleanup = closing.TryGetValue(room.Spec.RoomId, out var removal) ? removal.Cleanup ?? removal.Stop : null;
                if (cleanup is not null) await cleanup.ConfigureAwait(false);
                else await room.DisposeAsync();
            }
            rooms.Clear();
            await checkpoints.FlushAsync();
        }
        finally
        {
            try { if (ownsStore) await checkpoints.DisposeAsync(); }
            finally { if (ownsPermits) permits.Dispose(); }
        }
    }
}
