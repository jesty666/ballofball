using Ball.RoomServer;

namespace Ball.Soak;

internal sealed class SoakStatistics
{
    public long ControlSubmitted, ControlProcessed, ControlRejected, MissingControlTimings;
    public long SplitRequested, SplitSubmitted, SplitProcessed, SplitRejected;
    public long StopSubmitted, StopProcessed, FeedSubmitted;
    public long CameraControls;
    public long PayloadReceivedBytes, PayloadSentBytes, Recoveries, ShortStalls, LongStalls;
    public readonly RuntimeHistogram ControlTiming = new(), SplitTiming = new(), RoomRoundTrip = new();
    public readonly RuntimeHistogram ControlSendQueue = new(), ControlReceiveQueue = new(), ControlAuthority = new(), ControlMailbox = new();
    public readonly RuntimeHistogram Freshness = new("ticks", [0, 1, 2, 4, 8, 16, 32, 64, 128]);
    public object Snapshot() => new {
        ControlSubmitted, ControlProcessed, ControlRejected, MissingControlTimings,
        SplitRequested, SplitSubmitted, SplitProcessed, SplitRejected,
        StopSubmitted, StopProcessed, FeedSubmitted, CameraControls, PayloadReceivedBytes, PayloadSentBytes, Recoveries, ShortStalls, LongStalls,
        controlExecutionMicros = ControlTiming.Snapshot(), splitExecutionMicros = SplitTiming.Snapshot(),
        controlSendQueueMicros = ControlSendQueue.Snapshot(), controlReceiveQueueMicros = ControlReceiveQueue.Snapshot(),
        controlAuthorityMicros = ControlAuthority.Snapshot(), controlMailboxMicros = ControlMailbox.Snapshot(),
        roomProbeRoundTripMicros = RoomRoundTrip.Snapshot(), freshnessTicks = Freshness.Snapshot(),
        scope = "Controls are latest held state, split results are a separate strict FIFO; application execution timing is not link RTT. Room-probe RTT has its own histogram. Counters include all planned recovery windows; freshness is sampled at 1Hz plus explicit phase boundaries." };
}

internal sealed class Evidence : IDisposable
{
    private readonly StreamWriter samples, events;
    private long eventSequence, sampleSequence;
    public readonly List<string> Failures = [];
    public long FailureCount { get; private set; }
    public Evidence(string output)
    {
        samples = new(new FileStream(Path.Combine(output, "samples.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        events = new(new FileStream(Path.Combine(output, "events.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
    }
    public void Event(string kind, object detail)
    {
        events.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { schemaVersion = 1, sequence = ++eventSequence,
            utc = DateTimeOffset.UtcNow, kind, detail }, SoakConfiguration.Json)); events.Flush();
    }
    public void Sample(object value)
    { samples.WriteLine(System.Text.Json.JsonSerializer.Serialize(value, SoakConfiguration.Json)); samples.Flush(); sampleSequence++; }
    public long Samples => sampleSequence;
    public void Fail(string reason)
    {
        FailureCount++;
        if (Failures.Count < 64) { Failures.Add(reason); Event("failure", new { reason }); }
        else if (FailureCount == 65) Event("failure_events_truncated", new { retained = 64, scope = "Additional failures are counted, not retained or emitted repeatedly" });
    }
    public void Dispose() { samples.Dispose(); events.Dispose(); }
}
