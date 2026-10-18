using Ball.Domain;

namespace Ball.RoomServer;

public enum ConfirmedFrameRangeStatus { Available, WrongIdentity, MissingPrefix, InvalidRange }
public sealed record ConfirmedFrameRange(ConfirmedFrameRangeStatus Status, IReadOnlyList<SimulationFrame> Frames, int NextTick);

// Stores encoded commands/hashes only, never full checkpoints or RNG histories.
// Byte accounting is exact encoded payload bytes, plus bounded per-entry overhead.
// The caller remains the single room actor; no background mutation is supported.
public sealed class ConfirmedFrameLog
{
    private sealed record Entry(int Tick, byte[] Encoded, byte[] Hash);
    private readonly Queue<Entry> frames = new();
    private readonly int maxFrames, maxBytes;
    private byte[]? configuration;
    public uint Epoch { get; }
    public uint BaselineId { get; }
    public int LastTick { get; private set; }
    public int Count => frames.Count;
    public int RetainedBytes { get; private set; }
    public int FirstTick => frames.Count == 0 ? LastTick + 1 : frames.Peek().Tick;
    public ConfirmedFrameLog(uint epoch, uint baselineId, int baselineTick, int maxFrames = 250, int maxBytes = 8 * 1024 * 1024)
    {
        if (epoch == 0 || baselineId == 0 || baselineTick < 0 || baselineTick == int.MaxValue || maxFrames < 1 || maxBytes < 1)
            throw new ArgumentException("Invalid confirmed-frame log bounds");
        Epoch = epoch; BaselineId = baselineId; LastTick = baselineTick; this.maxFrames = maxFrames; this.maxBytes = maxBytes;
    }
    public bool Append(SimulationFrame frame)
    {
        if (frame.Epoch != Epoch || frame.BaselineId != BaselineId) throw new InvalidOperationException("Wrong confirmed-frame log identity");
        byte[] encoded = frame.Encode();
        if (encoded.Length > maxBytes) return false;
        byte[] fingerprint = SimulationStateCodec.Digest(encoded);
        if (frame.AfterTick <= LastTick)
        {
            foreach (var existing in frames) if (existing.Tick == frame.AfterTick)
            {
                if (!existing.Hash.SequenceEqual(fingerprint)) throw new InvalidOperationException("Conflicting confirmed-frame duplicate");
                return true;
            }
            throw new InvalidOperationException("Confirmed-frame prefix is no longer retained");
        }
        if (frame.BeforeTick != LastTick) throw new InvalidOperationException("Confirmed-frame append gap");
        byte[] config = frame.ConfigurationFingerprint;
        if (configuration is not null && !configuration.SequenceEqual(config)) throw new InvalidOperationException("Confirmed-frame configuration changed");
        configuration ??= config;
        while (frames.Count >= maxFrames || (long)RetainedBytes + encoded.Length > maxBytes)
        { RetainedBytes -= frames.Dequeue().Encoded.Length; }
        frames.Enqueue(new Entry(frame.AfterTick, encoded, fingerprint)); RetainedBytes += encoded.Length; LastTick = frame.AfterTick;
        return true;
    }
    public ConfirmedFrameRange Read(uint epoch, uint baselineId, int fromTick, int maxCount = 64, int maxEncodedBytes = 256 * 1024)
    {
        if (epoch != Epoch || baselineId != BaselineId) return new(ConfirmedFrameRangeStatus.WrongIdentity, Array.Empty<SimulationFrame>(), fromTick);
        if (fromTick < 1 || maxCount < 1 || maxCount > 4096 || maxEncodedBytes < 1 || fromTick > LastTick + 1)
            return new(ConfirmedFrameRangeStatus.InvalidRange, Array.Empty<SimulationFrame>(), fromTick);
        maxCount = Math.Min(maxCount, maxFrames);
        if (fromTick < FirstTick) return new(ConfirmedFrameRangeStatus.MissingPrefix, Array.Empty<SimulationFrame>(), fromTick);
        var selected = new List<SimulationFrame>(); int bytes = 0, next = fromTick;
        foreach (var frame in frames)
        {
            if (frame.Tick < fromTick) continue;
            if (selected.Count == maxCount || (long)bytes + frame.Encoded.Length > maxEncodedBytes) break;
            selected.Add(SimulationFrame.Decode(frame.Encoded)); bytes += frame.Encoded.Length; next = frame.Tick + 1;
        }
        if (selected.Count == 0 && fromTick <= LastTick) return new(ConfirmedFrameRangeStatus.InvalidRange, selected, next);
        return new(ConfirmedFrameRangeStatus.Available, selected.AsReadOnly(), next);
    }
}
