using System.Diagnostics;

namespace Ball.RoomServer;

// Observation only: metrics never decide persistence success or failure.
internal sealed class CheckpointRuntimeMetrics
{
    private sealed class Progress(uint generation, long firstRevision)
    {
        public uint Generation = generation;
        public long LatestRevision = firstRevision, MinimumPersistedRevision = firstRevision, PersistedRevision;
        public int EnqueuedTick;
        public int? RandomOperations;
        public long EnqueuedAt;
        public int? PersistedTick;
        public long PersistedEnqueuedAt, CompletedAt;
        public long? WrittenBytes;
        public long Writes, Failures;
    }
    private readonly object gate = new();
    private readonly Dictionary<string, Progress> rooms = new(StringComparer.Ordinal);
    private readonly RuntimeHistogram serialize = new(), writeReplace = new(), ioGateWait = new();
    private long enqueued, coalesced, attempts, successes, failures, deletes, deleteFailures;
    private long writtenBytes, maxWrittenBytes, unknownWrittenBytes;

    public void Enqueued(RoomCheckpointEnvelope envelope, long revision, long stamp, bool replaced)
    {
        lock (gate)
        {
            enqueued++; if (replaced) coalesced++;
            if (!rooms.TryGetValue(envelope.Spec.RoomId, out var progress) || progress.Generation != envelope.Spec.RoomGeneration)
                rooms[envelope.Spec.RoomId] = progress = new Progress(envelope.Spec.RoomGeneration, revision);
            progress.LatestRevision = revision;
            progress.EnqueuedTick = envelope.Checkpoint.Tick;
            progress.EnqueuedAt = stamp;
            progress.RandomOperations = envelope.Checkpoint.RandomOperations?.Length;
        }
    }
    public void Attempt() { lock (gate) attempts++; }
    public void Serialize(double micros) { lock (gate) serialize.Observe(micros); }
    public void WriteReplace(double micros) { lock (gate) writeReplace.Observe(micros); }
    public void IoGateWait(double micros) { lock (gate) ioGateWait.Observe(micros); }
    public void Succeeded(RoomCheckpointEnvelope envelope, long revision, long enqueuedAt, long? bytes)
    {
        lock (gate)
        {
            successes++;
            if (bytes is long measured) { writtenBytes += measured; maxWrittenBytes = Math.Max(maxWrittenBytes, measured); }
            else unknownWrittenBytes++;
            // Delete may finish between the completed write and this observer.
            // Never resurrect a room's observation after successful removal.
            if (!rooms.TryGetValue(envelope.Spec.RoomId, out var progress) || progress.Generation != envelope.Spec.RoomGeneration ||
                revision < progress.MinimumPersistedRevision) return;
            progress.PersistedRevision = revision;
            progress.PersistedTick = envelope.Checkpoint.Tick;
            progress.PersistedEnqueuedAt = enqueuedAt;
            progress.CompletedAt = Stopwatch.GetTimestamp();
            progress.WrittenBytes = bytes;
            progress.Writes++;
        }
    }
    public void Failed(RoomCheckpointEnvelope envelope, long revision)
    {
        lock (gate)
        {
            failures++;
            if (rooms.TryGetValue(envelope.Spec.RoomId, out var progress) && progress.Generation == envelope.Spec.RoomGeneration &&
                revision >= progress.MinimumPersistedRevision)
                progress.Failures++;
        }
    }
    public void Deleted(string roomId, long throughRevision)
    {
        lock (gate)
        {
            deletes++;
            if (!rooms.TryGetValue(roomId, out var progress)) return;
            if (progress.LatestRevision <= throughRevision) { rooms.Remove(roomId); return; }
            // A concurrent enqueue may already represent a recreated room.
            // Delete only invalidates observations belonging to its own fence.
            progress.MinimumPersistedRevision = Math.Max(progress.MinimumPersistedRevision, throughRevision + 1);
            progress.PersistedTick = null; progress.PersistedEnqueuedAt = progress.CompletedAt = 0;
            progress.WrittenBytes = null; progress.Writes = progress.Failures = 0;
        }
    }
    public void DeleteFailed() { lock (gate) deleteFailures++; }

    public object Snapshot(int pendingRooms, int inFlight, int waiterCount, int knownFailedRooms, int revisionKeys, int deletedKeys)
    {
        lock (gate)
        {
            double? Age(long stamp) => stamp == 0 ? null : Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
            return new {
                scope = "single checkpoint store; completed atomic replacement, not power-loss durability; persisted age starts at enqueue after the actor capture",
                enqueued, coalescedPending = coalesced, writeAttempts = attempts, successfulWrites = successes, failedWrites = failures,
                successfulDeletes = deletes, failedDeletes = deleteFailures,
                writtenUtf8Bytes = writtenBytes, maximumWrittenUtf8Bytes = successes > unknownWrittenBytes ? (long?)maxWrittenBytes : null,
                unknownWrittenByteSamples = unknownWrittenBytes,
                pendingRooms, inFlight, waiterCount, knownFailedRooms, retainedRevisionKeys = revisionKeys, retainedDeletedKeys = deletedKeys,
                timings = new { serialize = serialize.Snapshot(), writeReplace = writeReplace.Snapshot(), ioGateWait = ioGateWait.Snapshot() },
                rooms = rooms.Select(pair => new {
                    roomId = pair.Key, roomGeneration = pair.Value.Generation,
                    lastEnqueuedTick = pair.Value.EnqueuedTick, lastEnqueuedAgeMillis = Age(pair.Value.EnqueuedAt),
                    lastRandomOperationsLength = pair.Value.RandomOperations,
                    lastPersistedCapturedTick = pair.Value.PersistedTick,
                    lastPersistedCaptureAgeMillis = Age(pair.Value.PersistedEnqueuedAt),
                    lastWriteCompletedAgeMillis = Age(pair.Value.CompletedAt), lastWrittenUtf8Bytes = pair.Value.WrittenBytes,
                    successfulWrites = pair.Value.Writes, failedWrites = pair.Value.Failures
                }).ToArray()
            };
        }
    }
}
