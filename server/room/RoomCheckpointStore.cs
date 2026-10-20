using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Ball.Domain;

namespace Ball.RoomServer;

// Simulation and admission authority share one atomically replaced envelope.
// Transport windows are excluded: restored clients get fresh sessions/baselines.
public sealed class RoomCheckpointEnvelope
{
    public int FormatVersion { get; set; } = RoomCheckpointStore.CurrentFormatVersion;
    public long CapturedAtUnixMs { get; set; }
    public RoomSpec Spec { get; set; } = null!;
    public MatchSimulationCheckpoint Checkpoint { get; set; } = null!;
    public RoomAdmissionCheckpoint? Admission { get; set; }
}

public sealed class RoomCheckpointStore : IAsyncDisposable
{
    public const int CurrentFormatVersion = 4;
    private sealed record PendingWrite(RoomCheckpointEnvelope Envelope, long Revision, long EnqueuedAt);
    private sealed record Waiter(long Revision, TaskCompletionSource<bool> Completion);
    private readonly string directory;
    private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web)
    { IncludeFields = true, IgnoreReadOnlyProperties = true, WriteIndented = false };
    private readonly Dictionary<string, PendingWrite> pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> revisions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Waiter>> waiters = new(StringComparer.Ordinal);
    private readonly HashSet<string> deleted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Exception> writeFailures = new(StringComparer.Ordinal);
    private readonly CheckpointRuntimeMetrics runtimeMetrics = new();
    // Enqueue/flush never acquire ioGate: disk IO cannot hold the actor thread.
    private readonly object stateGate = new(), ioGate = new();
    private readonly SemaphoreSlim signal = new(0);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Func<RoomCheckpointEnvelope, CancellationToken, Task>? beforeWrite;
    private readonly Task writer;
    private int writing;
    private bool disposed;
    public RoomPlayerHistoryStore PlayerHistory { get; }

    public object RuntimeMetrics
    {
        get
        {
            int pendingRooms, inFlight, waiterCount, failedRooms, revisionKeys, deletedKeys;
            lock (stateGate)
            {
                pendingRooms = pending.Count; inFlight = writing;
                waiterCount = waiters.Values.Sum(items => items.Count);
                failedRooms = writeFailures.Count; revisionKeys = revisions.Count; deletedKeys = deleted.Count;
            }
            return runtimeMetrics.Snapshot(pendingRooms, inFlight, waiterCount, failedRooms, revisionKeys, deletedKeys);
        }
    }

    public RoomCheckpointStore(string directory, Func<RoomCheckpointEnvelope, CancellationToken, Task>? beforeWrite = null)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Checkpoint directory is required", nameof(directory));
        this.directory = Path.GetFullPath(directory); this.beforeWrite = beforeWrite;
        PlayerHistory = new RoomPlayerHistoryStore(Path.Combine(this.directory, "player-history"));
        Directory.CreateDirectory(this.directory); writer = WriteLoopAsync();
    }

    public IReadOnlyList<RoomCheckpointEnvelope> LoadAll()
    {
        var result = new List<RoomCheckpointEnvelope>();
        lock (ioGate)
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var envelope = JsonSerializer.Deserialize<RoomCheckpointEnvelope>(File.ReadAllText(path), json);
                    if (envelope is null || envelope.FormatVersion is not (1 or 2 or 3 or CurrentFormatVersion) ||
                        envelope.Spec is null || envelope.Checkpoint is null || string.IsNullOrWhiteSpace(envelope.Spec.RoomId) ||
                        !ValidCapacityState(envelope.Spec, envelope.Checkpoint) || !ValidFormat(envelope) ||
                        !ValidNativeState(envelope.Checkpoint)) continue;
                    result.Add(envelope);
                }
                catch (JsonException) { }
                catch (IOException) { }
                catch (ArgumentException) { }
            }
        }
        return result;
    }

    public void Enqueue(RoomSpec spec, MatchSimulationCheckpoint checkpoint, RoomAdmissionCheckpoint? admission = null)
        => EnqueueCore(spec, checkpoint, admission, null);

    public Task EnqueueDurableAsync(RoomSpec spec, MatchSimulationCheckpoint checkpoint, RoomAdmissionCheckpoint admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EnqueueCore(spec, checkpoint, admission, completion); return completion.Task;
    }

    private void EnqueueCore(RoomSpec spec, MatchSimulationCheckpoint checkpoint, RoomAdmissionCheckpoint? admission,
        TaskCompletionSource<bool>? completion)
    {
        ArgumentNullException.ThrowIfNull(spec); ArgumentNullException.ThrowIfNull(checkpoint);
        if(!ValidCapacityState(spec,checkpoint))throw new ArgumentException("Checkpoint virus capacity differs from room specification",nameof(checkpoint));
        if(!ValidNativeState(checkpoint))throw new ArgumentException("Invalid checkpoint native steering",nameof(checkpoint));
        var envelope = new RoomCheckpointEnvelope
        {
            // The explicit capacity version prevents restoring a V1 world as
            // a legacy 64-slot room, including simulation-only checkpoints.
            FormatVersion = spec.VirusCapacityPolicy == (int)VirusCapacityPolicy.ExpandBlocks64V1 ? CurrentFormatVersion :
                checkpoint.NativePowerRaw is not null ? 3 : admission is null ? 1 : 2,
            CapturedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Spec = spec, Checkpoint = checkpoint, Admission = admission
        };
        long enqueuedAt = Stopwatch.GetTimestamp();
        lock (stateGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            deleted.Remove(spec.RoomId);
            long revision = revisions.GetValueOrDefault(spec.RoomId) + 1;
            bool replaced = pending.ContainsKey(spec.RoomId);
            revisions[spec.RoomId] = revision; pending[spec.RoomId] = new PendingWrite(envelope, revision, enqueuedAt);
            runtimeMetrics.Enqueued(envelope, revision, enqueuedAt, replaced);
            if (completion is not null)
            {
                if (!waiters.TryGetValue(spec.RoomId, out var roomWaiters)) waiters[spec.RoomId] = roomWaiters = [];
                roomWaiters.Add(new Waiter(revision, completion));
            }
        }
        signal.Release();
    }
    private static bool ValidCapacityState(RoomSpec spec, MatchSimulationCheckpoint checkpoint)
    {
        if(spec.VirusCapacityPolicy is < 0 or > 1 || (checkpoint.VirusCapacityPolicy??0)!=spec.VirusCapacityPolicy)return false;
        VirusCapacityRules.ValidateCheckpoint(checkpoint);
        return true;
    }

    private static bool ValidFormat(RoomCheckpointEnvelope envelope)
    {
        bool native=envelope.Checkpoint.NativePowerRaw is not null;
        bool expanded=envelope.Spec.VirusCapacityPolicy==(int)VirusCapacityPolicy.ExpandBlocks64V1;
        return envelope.FormatVersion switch
        {
            1 => !expanded&&!native,
            2 => !expanded&&!native&&envelope.Admission is not null,
            3 => !expanded&&native,
            CurrentFormatVersion => expanded&&envelope.Checkpoint.VirusCapacityPolicy==(int)VirusCapacityPolicy.ExpandBlocks64V1,
            _ => false
        };
    }

    private static bool ValidNativeState(MatchSimulationCheckpoint checkpoint)
    {
        if(checkpoint.NativePowerRaw is null)return true;
        if(checkpoint.Directions is null||checkpoint.HumanControlled is null||
            checkpoint.NativePowerRaw.Length!=checkpoint.Directions.Length||
            checkpoint.NativePowerRaw.Length!=checkpoint.HumanControlled.Length)return false;
        bool present=false;
        for(int owner=0;owner<checkpoint.NativePowerRaw.Length;owner++)
        {
            int power=checkpoint.NativePowerRaw[owner];
            if(!NativeSteeringRules.IsValidPowerRaw(power)||(!checkpoint.HumanControlled[owner]&&power>=0))return false;
            present|=power>=0;
        }
        return present;
    }

    public void Delete(string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId)) return;
        long throughRevision;
        lock (stateGate)
        {
            throughRevision = revisions.GetValueOrDefault(roomId);
            pending.Remove(roomId); deleted.Add(roomId);
            CompleteWaiters(roomId, long.MaxValue, new IOException("Room checkpoint was removed"));
        }
        lock (ioGate)
        {
            var path = PathFor(roomId);
            try
            {
                if (Directory.Exists(path)) throw new IOException("Checkpoint path is a directory");
                File.Delete(path);
                lock (stateGate) writeFailures.Remove(roomId);
                runtimeMetrics.Deleted(roomId, throughRevision);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                lock (stateGate) writeFailures[roomId] = error;
                runtimeMetrics.DeleteFailed();
                throw new IOException("Checkpoint deletion failed for room " + roomId, error);
            }
        }
    }

    public async Task FlushAsync(CancellationToken cancellation = default)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            lock (stateGate)
            {
                if (writer.IsFaulted) throw new IOException("Checkpoint writer stopped", writer.Exception);
                if (pending.Count == 0 && writing == 0)
                {
                    var failed = writeFailures.FirstOrDefault();
                    if (failed.Value is not null) throw new IOException("Checkpoint write failed for room " + failed.Key, failed.Value);
                    return;
                }
            }
            await Task.Delay(5, cancellation).ConfigureAwait(false);
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            while (await signal.WaitAsync(Timeout.Infinite, lifetime.Token).ConfigureAwait(false))
            {
                while (true)
                {
                    PendingWrite next;
                    lock (stateGate)
                    {
                        if (pending.Count == 0) break;
                        var first = pending.First(); next = first.Value; pending.Remove(first.Key); writing++;
                    }
                    Exception? failure = null;
                    runtimeMetrics.Attempt();
                    try
                    {
                        if (beforeWrite is not null) await beforeWrite(next.Envelope, lifetime.Token).ConfigureAwait(false);
                        Write(next);
                    }
                    catch (Exception error) { failure = error; runtimeMetrics.Failed(next.Envelope, next.Revision); }
                    finally
                    {
                        lock (stateGate)
                        {
                            string roomId = next.Envelope.Spec.RoomId;
                            if (!deleted.Contains(roomId))
                            {
                                if (failure is null) writeFailures.Remove(roomId);
                                else writeFailures[roomId] = failure;
                            }
                            CompleteWaiters(roomId, next.Revision, failure); writing--;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            lock (stateGate)
                foreach (var roomId in waiters.Keys.ToArray())
                    CompleteWaiters(roomId, long.MaxValue, new IOException("Checkpoint writer stopped before persistence"));
        }
    }

    private void CompleteWaiters(string roomId, long throughRevision, Exception? failure)
    {
        if (!waiters.TryGetValue(roomId, out var roomWaiters)) return;
        for (int i = roomWaiters.Count - 1; i >= 0; i--)
        {
            var waiter = roomWaiters[i];
            if (waiter.Revision > throughRevision) continue;
            if (failure is null) waiter.Completion.TrySetResult(true);
            else waiter.Completion.TrySetException(new IOException("Checkpoint admission persistence failed", failure));
            roomWaiters.RemoveAt(i);
        }
        if (roomWaiters.Count == 0) waiters.Remove(roomId);
    }

    private void Write(PendingWrite next)
    {
        var envelope = next.Envelope;
        long waitingAt = Stopwatch.GetTimestamp();
        lock (ioGate)
        {
            runtimeMetrics.IoGateWait(Stopwatch.GetElapsedTime(waitingAt).TotalMilliseconds * 1000);
            lock (stateGate)
                if (deleted.Contains(envelope.Spec.RoomId)) throw new IOException("Room checkpoint was removed");
            var path = PathFor(envelope.Spec.RoomId);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            long? bytes;
            try
            {
                string serialized;
                long serializeAt = Stopwatch.GetTimestamp();
                try { serialized = JsonSerializer.Serialize(envelope, json); }
                finally { runtimeMetrics.Serialize(Stopwatch.GetElapsedTime(serializeAt).TotalMilliseconds * 1000); }
                long writeAt = Stopwatch.GetTimestamp();
                try
                {
                    File.WriteAllText(temporary, serialized, new UTF8Encoding(false));
                    if (File.Exists(path)) File.Replace(temporary, path, null);
                    else File.Move(temporary, path);
                }
                finally { runtimeMetrics.WriteReplace(Stopwatch.GetElapsedTime(writeAt).TotalMilliseconds * 1000); }
                // Observation failure cannot turn an already successful atomic
                // replacement into a failed persistence operation.
                try { bytes = new FileInfo(path).Length; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { bytes = null; }
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
            }
            // Linearize successful observation with deletion under the existing
            // IO gate, without changing what counts as persistence success.
            runtimeMetrics.Succeeded(envelope, next.Revision, next.EnqueuedAt, bytes);
        }
    }

    private string PathFor(string roomId)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(roomId))).ToLowerInvariant();
        return Path.Combine(directory, digest + ".json");
    }

    public async ValueTask DisposeAsync()
    {
        try { await FlushAsync().ConfigureAwait(false); }
        finally
        {
            lock (stateGate) disposed = true;
            lifetime.Cancel(); signal.Release();
            try { await writer.ConfigureAwait(false); }
            finally { signal.Dispose(); lifetime.Dispose(); }
        }
    }
}
