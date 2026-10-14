using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;

namespace Ball.RoomServer;

// Room transport state is intentionally excluded. A restored room starts with
// fresh sessions and baselines, while the authoritative simulation continues
// from the last atomically written checkpoint.
public sealed class RoomCheckpointEnvelope
{
    public int FormatVersion { get; set; } = RoomCheckpointStore.CurrentFormatVersion;
    public long CapturedAtUnixMs { get; set; }
    public RoomSpec Spec { get; set; } = null!;
    public MatchSimulationCheckpoint Checkpoint { get; set; } = null!;
}

public sealed class RoomCheckpointStore : IAsyncDisposable
{
    public const int CurrentFormatVersion = 1;
    private readonly string directory;
    private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web)
    {
        IncludeFields = true,
        IgnoreReadOnlyProperties = true,
        WriteIndented = false
    };
    private readonly ConcurrentDictionary<string, RoomCheckpointEnvelope> pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> deleted = new(StringComparer.Ordinal);
    private readonly object fileGate = new();
    private readonly SemaphoreSlim signal = new(0);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task writer;

    public RoomCheckpointStore(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Checkpoint directory is required", nameof(directory));
        this.directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(this.directory);
        writer = WriteLoopAsync();
    }

    public IReadOnlyList<RoomCheckpointEnvelope> LoadAll()
    {
        var result = new List<RoomCheckpointEnvelope>();
        lock (fileGate)
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var envelope = JsonSerializer.Deserialize<RoomCheckpointEnvelope>(File.ReadAllText(path), json);
                    if (envelope is null || envelope.FormatVersion != CurrentFormatVersion ||
                        envelope.Spec is null || envelope.Checkpoint is null || string.IsNullOrWhiteSpace(envelope.Spec.RoomId))
                        continue;
                    result.Add(envelope);
                }
                catch (JsonException) { }
                catch (IOException) { }
            }
        }
        return result;
    }

    public void Enqueue(RoomSpec spec, MatchSimulationCheckpoint checkpoint)
    {
        if (spec is null) throw new ArgumentNullException(nameof(spec));
        if (checkpoint is null) throw new ArgumentNullException(nameof(checkpoint));
        lock (fileGate) deleted.Remove(spec.RoomId);
        pending[spec.RoomId] = new RoomCheckpointEnvelope
        {
            FormatVersion = CurrentFormatVersion,
            CapturedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Spec = spec,
            Checkpoint = checkpoint
        };
        signal.Release();
    }

    public void Delete(string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId)) return;
        pending.TryRemove(roomId, out _);
        lock (fileGate)
        {
            deleted.Add(roomId);
            var path = PathFor(roomId);
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
        }
    }

    public async Task FlushAsync(CancellationToken cancellation = default)
    {
        while (!pending.IsEmpty || Volatile.Read(ref writing) != 0)
            await Task.Delay(5, cancellation).ConfigureAwait(false);
    }

    private int writing;

    private async Task WriteLoopAsync()
    {
        try
        {
            while (await signal.WaitAsync(Timeout.Infinite, lifetime.Token).ConfigureAwait(false))
            {
                while (pending.TryRemove(pending.Keys.FirstOrDefault() ?? string.Empty, out var envelope))
                {
                    Interlocked.Increment(ref writing);
                    try { Write(envelope); }
                    finally { Interlocked.Decrement(ref writing); }
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private void Write(RoomCheckpointEnvelope envelope)
    {
        lock (fileGate)
        {
            if (deleted.Contains(envelope.Spec.RoomId)) return;
            var path = PathFor(envelope.Spec.RoomId);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(envelope, json), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
            }
        }
    }

    private string PathFor(string roomId)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(roomId))).ToLowerInvariant();
        return Path.Combine(directory, digest + ".json");
    }

    public async ValueTask DisposeAsync()
    {
        await FlushAsync().ConfigureAwait(false);
        lifetime.Cancel();
        signal.Release();
        await writer.ConfigureAwait(false);
        signal.Dispose(); lifetime.Dispose();
    }
}
