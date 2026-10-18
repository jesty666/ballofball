using Ball.Domain;

namespace Ball.RoomServer;

public sealed record RoomReplayAuditSnapshot(bool Attached, bool Failed, uint Epoch, uint BaselineId,
    int BaselineTick, int SourceTick, int ConfirmedTick, int RetainedFrames, int RetainedBytes,
    long VerifiedFrames, string? PhysicsHash, string? Failure);

// Copies are made under the diagnostic lock. No authoritative or shadow world
// escapes to a caller, and mutating returned bytes cannot poison the trace.
public sealed class RoomReplayTrace
{
    private readonly byte[] baseline;
    private readonly byte[][] frames;
    public uint Epoch { get; }
    public uint BaselineId { get; }
    public int BaselineTick { get; }
    public int ConfirmedTick { get; }
    public int FrameCount => frames.Length;
    internal RoomReplayTrace(SimulationBaseline baseline, IReadOnlyList<SimulationFrame> frames, int confirmedTick)
    {
        this.baseline = baseline.Encode(); Epoch = baseline.Epoch; BaselineId = baseline.BaselineId;
        BaselineTick = baseline.Tick; ConfirmedTick = confirmedTick;
        this.frames = frames.Select(value => value.Encode()).ToArray();
    }
    public byte[] EncodeBaseline() => (byte[])baseline.Clone();
    public byte[] EncodeFrame(int index) => (byte[])frames[index].Clone();
    public SimulationFrame Frame(int index) => SimulationFrame.Decode(frames[index]);
}

// Explicit opt-in only. The authoritative actor must call Begin/Step/Complete
// synchronously with its private selected batch, not with ingress envelopes.
// Diagnostics exceptions disable this audit and are never thrown into the actor.
public sealed class RoomReplayAudit : IDisposable
{
    private readonly object gate = new();
    private readonly int maxFrames, maxBytes;
    private MatchSimulation? source;
    private SimulationFrameRecorder? recorder;
    private ConfirmedFrameLog? log;
    private ConfirmedSimulationReplay? shadow;
    private SimulationBaseline? baseline;
    private SimulationFrameRecorder.Pending? pending;
    private RoomReplayAuditSnapshot snapshot = new(false, false, 0, 0, 0, 0, 0, 0, 0, 0, null, null);
    private long verifiedFrames;
    private bool disposed;
    public RoomReplayAudit(int maxFrames = 250, int maxBytes = 8 * 1024 * 1024)
    {
        if (maxFrames < 1 || maxFrames > 4096 || maxBytes < 8192 || maxBytes > 64 * 1024 * 1024)
            throw new ArgumentException("Invalid room replay audit bounds");
        this.maxFrames = maxFrames; this.maxBytes = maxBytes;
    }
    public RoomReplayAuditSnapshot Snapshot { get { lock (gate) return snapshot; } }
    public void Attach(MatchSimulation simulation, uint epoch)
    {
        lock (gate)
        {
            try
            {
                if (disposed || source is not null || snapshot.Failed) throw new InvalidOperationException("Audit can attach only once");
                source = simulation ?? throw new ArgumentNullException(nameof(simulation));
                recorder = new SimulationFrameRecorder(source, epoch, 1);
                baseline = recorder.CaptureBaseline();
                shadow = new ConfirmedSimulationReplay(epoch);
                if (!shadow.InstallBaseline(baseline)) throw new InvalidOperationException("Audit baseline was not installed");
                log = new ConfirmedFrameLog(epoch, 1, source.Tick, maxFrames, maxBytes);
                Publish();
            }
            catch (Exception error) { Disable(error); }
        }
    }
    public void Begin(PlayerCommand[] selectedCommands, SimulationInputIdentity[]? identities = null)
    {
        lock (gate)
        {
            if (disposed || snapshot.Failed || recorder is null || source!.Phase != MatchPhase.Playing) return;
            try
            {
                if (pending is not null) throw new InvalidOperationException("Previous audit frame is incomplete");
                // Keep a complete bounded trace: rotate its baseline before an
                // append would evict any prefix needed by TraceCapture.
                int nextBytes = checked(124 + 40 * source.Config.Players);
                if (log!.Count >= maxFrames || (long)log.RetainedBytes + nextBytes > maxBytes) RotateBaseline();
                pending = recorder.Begin(selectedCommands, identities);
            }
            catch (Exception error) { Disable(error); }
        }
    }
    public void Complete()
    {
        lock (gate)
        {
            if (disposed || snapshot.Failed || pending is null) return;
            try
            {
                var selection = pending; pending = null;
                var frame = recorder!.Complete(selection);
                if (!log!.Append(frame)) throw new InvalidOperationException("Selected frame exceeded audit byte limit");
                var result = shadow!.Receive(frame);
                if (result.Disposition != SimulationReplayDisposition.Applied || result.AppliedFrames != 1 || shadow.ConfirmedTick != source!.Tick)
                    throw new InvalidOperationException("Actor selected frame failed complete physics replay: " + result.Disposition);
                verifiedFrames++; Publish();
            }
            catch (Exception error) { Disable(error); }
        }
    }
    public RoomReplayTrace? TraceCapture()
    {
        lock (gate)
        {
            if (disposed || snapshot.Failed || baseline is null || log is null || shadow is null) return null;
            try
            {
                var range = log.Read(baseline.Epoch, baseline.BaselineId, baseline.Tick + 1, maxFrames, maxBytes);
                if (range.Status != ConfirmedFrameRangeStatus.Available || range.NextTick != shadow.ConfirmedTick + 1)
                    throw new InvalidOperationException("Audit trace no longer contains its complete prefix");
                return new RoomReplayTrace(baseline, range.Frames, shadow.ConfirmedTick);
            }
            catch (Exception error) { Disable(error); return null; }
        }
    }
    private void RotateBaseline()
    {
        if (baseline!.BaselineId == uint.MaxValue) throw new InvalidOperationException("Audit baseline epoch is exhausted");
        uint nextId = baseline.BaselineId + 1;
        recorder!.ChangeBaseline(nextId);
        var next = recorder.CaptureBaseline();
        if (!shadow!.InstallBaseline(next)) throw new InvalidOperationException("Audit rotated baseline was rejected");
        var nextLog = new ConfirmedFrameLog(next.Epoch, next.BaselineId, next.Tick, maxFrames, maxBytes);
        baseline = next; log = nextLog;
    }
    public void RebaseAfterAuthorityChange()
    {
        lock (gate)
        {
            if (disposed || snapshot.Failed || recorder is null) return;
            try
            {
                if (pending is not null) throw new InvalidOperationException("External authority event interrupted an audit frame");
                RotateBaseline(); Publish();
            }
            catch (Exception error) { Disable(error); }
        }
    }
    private void Publish()
    {
        snapshot = new(true, false, baseline!.Epoch, baseline.BaselineId, baseline.Tick, source!.Tick, shadow!.ConfirmedTick,
            log!.Count, log.RetainedBytes, verifiedFrames, Convert.ToHexString(shadow.PhysicsHash), null);
    }
    private void Disable(Exception error)
    {
        pending = null;
        snapshot = snapshot with { Failed = true, SourceTick = source?.Tick ?? snapshot.SourceTick,
            Failure = error.GetType().Name + ": " + error.Message };
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true; pending = null; recorder?.Dispose(); shadow?.Dispose();
        }
    }
}
