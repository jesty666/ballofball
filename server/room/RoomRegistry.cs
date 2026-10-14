using System.Collections.Concurrent;
using System.Text.Json;

namespace Ball.RoomServer;

public sealed class RoomRegistry : IAsyncDisposable
{
    private readonly ILoggerFactory logs;
    private readonly ConcurrentDictionary<string, RoomActor> rooms = new();
    private readonly object provisionLock = new();
    private readonly bool ownsStore;
    private readonly RoomCheckpointStore checkpoints;

    public RoomRegistry(ILoggerFactory logs, RoomCheckpointStore? suppliedStore = null)
    {
        this.logs = logs;
        ownsStore = suppliedStore is null;
        checkpoints = suppliedStore ??
            new RoomCheckpointStore(Path.Combine(Path.GetTempPath(), "ball-room-checkpoints-" + Guid.NewGuid().ToString("N")));
        foreach (var envelope in checkpoints.LoadAll())
        {
            try
            {
                var room = new RoomActor(envelope.Spec, logs.CreateLogger<RoomActor>(), checkpoints, envelope.Checkpoint);
                rooms[envelope.Spec.RoomId] = room;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or JsonException)
            {
                logs.CreateLogger<RoomRegistry>().LogWarning(error, "Ignoring invalid room checkpoint");
            }
        }
    }
    public RoomActor? Find(string id) => rooms.GetValueOrDefault(id);
    public object[] Status() => rooms.Values.Select(room => room.Status).ToArray();

    public RoomActor Provision(RoomSpec spec)
    {
        lock (provisionLock)
        {
            if (rooms.TryGetValue(spec.RoomId, out var existing))
            {
                if (JsonSerializer.Serialize(existing.Spec) != JsonSerializer.Serialize(spec)) throw new InvalidOperationException("Room already exists with different specification");
                return existing;
            }
            if (rooms.Count >= 8) throw new InvalidOperationException("Room host is at capacity");
            var room = new RoomActor(spec, logs.CreateLogger<RoomActor>(), checkpoints);
            rooms[spec.RoomId] = room; return room;
        }
    }

    public async Task<bool> RemoveAsync(string id, uint generation)
    {
        RoomActor? removed;
        lock (provisionLock)
        {
            if (!rooms.TryGetValue(id, out var room) || room.Spec.RoomGeneration != generation) return false;
            if (!rooms.TryRemove(id, out removed)) return false;
        }
        await removed.StopAsync(false); checkpoints.Delete(id); return true;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var room in rooms.Values) await room.DisposeAsync();
        rooms.Clear();
        await checkpoints.FlushAsync();
        if (ownsStore) await checkpoints.DisposeAsync();
    }
}
