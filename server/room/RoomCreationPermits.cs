using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Ball.RoomServer;

public sealed record RoomCreationPermit(string BootEpoch, string Nonce);
public sealed record RoomCreationRequest(RoomSpec Spec, RoomCreationPermit? Permit);
public sealed record RoomReconcileRequest(string RoomId, uint RoomGeneration, string RequestId, RoomSpec? Spec = null);
public sealed class RoomOperationFencedException() : InvalidOperationException("Creation operation is fenced");
public sealed class RoomCreationCapacityException() : InvalidOperationException("Creation permit capacity reached");
public sealed class RoomClosingException() : InvalidOperationException("Room cleanup is still pending");

// Positive grants are deliberately ephemeral. Unknown grants never create a
// room, so revocation/expiry can remove entries immediately. A durable new boot
// epoch before readiness invalidates ALL grants from any previous process.
public sealed class RoomCreationPermitStore : IDisposable
{
    public const int Capacity = 128;
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);
    private sealed record BootState(int FormatVersion, ulong Epoch);
    private sealed record Grant(RoomCreationPermit Permit, string RoomId, uint Generation, string RequestId,
        string Specification, long IssuedAt);
    private readonly FileStream owner;
    private readonly TimeProvider clock;
    private readonly object gate = new();
    private readonly Dictionary<string, Grant> grants = new(StringComparer.Ordinal);
    private ulong sequence;
    private bool disposed;
    public string BootEpoch { get; }

    public RoomCreationPermitStore(string directory, TimeProvider? timeProvider = null)
    {
        clock = timeProvider ?? TimeProvider.System;
        Directory.CreateDirectory(directory);
        var full = Path.GetFullPath(directory);
        owner = new FileStream(Path.Combine(full, "owner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var path = Path.Combine(full, "boot.json");
            ulong previous = 0;
            if (File.Exists(path))
            {
                var saved = JsonSerializer.Deserialize<BootState>(File.ReadAllText(path));
                if (saved is null || saved.FormatVersion != 1 || saved.Epoch == 0) throw new IOException("Invalid creation boot state");
                previous = saved.Epoch;
            }
            else if (owner.Length != 0) throw new IOException("Creation boot state is missing");
            var next = checked(previous + 1);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new BootState(1, next)));
                    stream.Write(bytes); stream.Flush(true);
                }
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            owner.Position = 0; owner.WriteByte(1); owner.Flush(true);
            BootEpoch = next.ToString(CultureInfo.InvariantCulture);
        }
        catch { owner.Dispose(); throw; }
    }

    internal static string Canonical(RoomSpec spec) => JsonSerializer.Serialize(spec);
    internal static bool Identity(RoomSpec spec, string id, uint generation, string requestId) =>
        spec.RoomId == id && spec.RoomGeneration == generation && spec.RequestId == requestId;

    public int PendingCount { get { lock (gate) { ObjectDisposedException.ThrowIf(disposed, this); Cleanup(); return grants.Count; } } }

    internal RoomCreationPermit Prepare(RoomSpec spec)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Cleanup();
            var canonical = Canonical(spec);
            var existing = grants.Values.FirstOrDefault(item => item.RoomId == spec.RoomId &&
                item.Generation == spec.RoomGeneration && item.RequestId == spec.RequestId);
            if (existing is not null)
            {
                if (existing.Specification != canonical) throw new InvalidOperationException("Operation specification conflict");
                return existing.Permit;
            }
            if (grants.Count >= Capacity || sequence == ulong.MaxValue) throw new RoomCreationCapacityException();
            var permit = new RoomCreationPermit(BootEpoch, (++sequence).ToString(CultureInfo.InvariantCulture));
            grants.Add(permit.Nonce, new Grant(permit, spec.RoomId, spec.RoomGeneration, spec.RequestId, canonical, clock.GetTimestamp()));
            return permit;
        }
    }

    internal void Consume(RoomSpec spec, RoomCreationPermit? permit)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Cleanup();
            if (permit is null || permit.BootEpoch != BootEpoch || !grants.TryGetValue(permit.Nonce, out var grant))
                throw new RoomOperationFencedException();
            if (grant.Specification != Canonical(spec)) throw new InvalidOperationException("Operation specification conflict");
            grants.Remove(permit.Nonce);
        }
    }

    internal void Fence(RoomReconcileRequest expected)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Cleanup();
            var matching = grants.Values.Where(item => item.RoomId == expected.RoomId &&
                item.Generation == expected.RoomGeneration && item.RequestId == expected.RequestId).ToArray();
            if (matching.Any(item => expected.Spec is null || item.Specification != Canonical(expected.Spec)))
                throw new InvalidOperationException("Operation specification conflict");
            foreach (var item in matching) grants.Remove(item.Permit.Nonce);
        }
    }

    private void Cleanup()
    {
        var now = clock.GetTimestamp();
        foreach (var item in grants.Values.Where(item => clock.GetElapsedTime(item.IssuedAt, now) >= Lifetime).ToArray())
            grants.Remove(item.Permit.Nonce);
    }

    public void Dispose() { lock (gate) { if (disposed) return; disposed = true; grants.Clear(); owner.Dispose(); } }
}
