using System.Collections.Concurrent;
using System.Diagnostics;
using Ball.Domain;
using Ball.Network.V1;
using Google.Protobuf;

namespace Ball.RoomServer;

public sealed record RuntimeHistogramSnapshot(string Unit, long Samples, double Sum, double? Minimum, double? Maximum,
    double? Mean, double? P50UpperBound, double? P95UpperBound, double? P99UpperBound, double[] UpperBounds,
    long[] BucketCounts, long Overflow, long InvalidSamples, long? Over12ms, long? Over20ms, long? Over40ms);

// Fixed storage, nearest-rank bucket upper bounds, never an exact percentile.
public sealed class RuntimeHistogram
{
    private readonly object gate = new();
    private readonly string unit;
    private readonly double[] bounds;
    private readonly long[] counts;
    private long samples, overflow, invalid, over12, over20, over40;
    private double sum, minimum = double.PositiveInfinity, maximum;
    public RuntimeHistogram(string unit = "microseconds", double[]? upperBounds = null)
    {
        this.unit = unit;
        bounds = (double[])(upperBounds ?? [50,100,250,500,1000,2000,4000,8000,12000,16000,20000,24000,32000,40000,60000,80000,160000,320000,1000000]).Clone();
        if (bounds.Length == 0 || bounds.Where((v, i) => !double.IsFinite(v) || v < 0 || (i > 0 && v <= bounds[i-1])).Any())
            throw new ArgumentException("Histogram bounds must be finite, nonnegative and increasing");
        counts = new long[bounds.Length];
    }
    public void Observe(double value)
    {
        lock (gate)
        {
            if (!double.IsFinite(value) || value < 0) { invalid++; return; }
            samples++; sum += value; minimum = Math.Min(minimum, value); maximum = Math.Max(maximum, value);
            int index = Array.BinarySearch(bounds, value); if (index < 0) index = ~index;
            if (index == bounds.Length) overflow++; else counts[index]++;
            if (value > 12000) over12++; if (value > 20000) over20++; if (value > 40000) over40++;
        }
    }
    public RuntimeHistogramSnapshot Snapshot()
    {
        lock (gate)
        {
            double? Percentile(double p)
            {
                if (samples == 0) return null;
                long target = (long)Math.Ceiling(samples * p), cumulative = 0;
                for (int i = 0; i < counts.Length; i++) if ((cumulative += counts[i]) >= target) return bounds[i];
                return maximum; // Overflow has no finite bucket bound; exact max is a valid upper bound.
            }
            bool micros = unit == "microseconds";
            return new(unit, samples, sum, samples == 0 ? null : minimum, samples == 0 ? null : maximum,
                samples == 0 ? null : sum / samples, Percentile(.5), Percentile(.95), Percentile(.99),
                (double[])bounds.Clone(), (long[])counts.Clone(), overflow, invalid,
                micros ? over12 : null, micros ? over20 : null, micros ? over40 : null);
        }
    }
}

public readonly struct RuntimeMetricScope(RuntimeHistogram histogram) : IDisposable
{
    private readonly long started = Stopwatch.GetTimestamp();
    public void Dispose() => histogram.Observe(Stopwatch.GetElapsedTime(started).TotalMicroseconds);
}

public sealed record RuntimeEntityCounts(int Bodies, int Food, int Feed, int Viruses, int PlayersWithBodies = 0)
{
    public int Total { get; init; } = Bodies + Food + Feed + Viruses;
    public static readonly RuntimeEntityCounts Empty = new(0, 0, 0, 0);
    public RuntimeEntityCounts Peak(RuntimeEntityCounts next) => new(Math.Max(Bodies, next.Bodies), Math.Max(Food, next.Food),
        Math.Max(Feed, next.Feed), Math.Max(Viruses, next.Viruses), Math.Max(PlayersWithBodies, next.PlayersWithBodies))
        { Total = Math.Max(Total, next.Total) };
}

internal sealed class RoomRuntimeMetrics
{
    internal readonly RuntimeHistogram ActorWork = new(), TickInterval = new(), Simulation = new(), Mailbox = new(),
        InputSelection = new(), InputResults = new(), CheckpointCapture = new(), Publish = new(), WorldCapture = new(),
        ViewProjectionHash = new(), DeltaBuild = new(), BaselineBuild = new(), ProtobufSerialize = new(),
        OwnedCapture = new(), OwnedEncode = new(), OwnedPacking = new();
    internal readonly RuntimeScenePayloadMetrics ScenePayloadSubmissions = new();
    private readonly RuntimeHistogram bodyCount = new("entities", [0,50,100,200,300,400,500,600,700,720,750,799,800,1024]);
    private readonly object gate = new();
    private RuntimeEntityCounts current = RuntimeEntityCounts.Empty, peak = RuntimeEntityCounts.Empty;
    private int[] owners = [], previousBodies = [], previousPellets = [], previousViruses = [];
    private readonly long[] transitions = new long[8];
    private long samples, loops, advancedTicks, lastCompleted, lastStart, lastAuthorityStamp, captures;
    private int sampleTick, captureTick, randomLength, peakRandomLength;
    private string phase = "initializing";
    private readonly List<Coverage> coverage = [new(400), new(600), new(720), new(800)];
    private sealed class Coverage(int threshold)
    {
        public int AtLeastBodies = threshold;
        public long Ticks, CurrentConsecutiveTicks, LongestConsecutiveTicks;
        public double WallMillis, CurrentConsecutiveWallMillis, LongestConsecutiveWallMillis;
        public void Observe(int bodies, double elapsed)
        {
            if (bodies < AtLeastBodies) { CurrentConsecutiveTicks = 0; CurrentConsecutiveWallMillis = 0; return; }
            Ticks++;
            if (CurrentConsecutiveTicks > 0) { WallMillis += elapsed; CurrentConsecutiveWallMillis += elapsed; }
            CurrentConsecutiveTicks++;
            LongestConsecutiveTicks = Math.Max(LongestConsecutiveTicks, CurrentConsecutiveTicks);
            LongestConsecutiveWallMillis = Math.Max(LongestConsecutiveWallMillis, CurrentConsecutiveWallMillis);
        }
        public object Snapshot() => new { AtLeastBodies, Ticks, WallMillis, CurrentConsecutiveTicks, CurrentConsecutiveWallMillis,
            LongestConsecutiveTicks, LongestConsecutiveWallMillis };
    }
    public void Initialize(MatchSimulation simulation)
    {
        foreach (int threshold in new[] { simulation.Config.Players * 8, simulation.Config.Players * 16 })
            if (!coverage.Any(item => item.AtLeastBodies == threshold)) coverage.Add(new Coverage(threshold));
        coverage.Sort((left, right) => left.AtLeastBodies.CompareTo(right.AtLeastBodies));
        previousBodies = Enumerable.Repeat(-1, simulation.Bodies.Length).ToArray();
        previousPellets = Enumerable.Repeat(-1, simulation.Pellets.Length).ToArray();
        previousViruses = Enumerable.Repeat(-1, simulation.Viruses.Length).ToArray();
        owners = new int[simulation.Config.Players];
        ObserveAuthority(simulation, true);
    }
    public void ObserveAuthority(MatchSimulation simulation, bool initializing = false)
    {
        int bodies = 0, food = 0, feed = 0, viruses = 0;
        void Transition(int previous, int next, int bornIndex)
        {
            if (initializing || previous == next) return;
            if (previous >= 0) transitions[bornIndex + 1]++;
            if (next >= 0) transitions[bornIndex]++;
        }
        lock (gate)
        {
            // Feed pools grow at runtime. New slots have no previous life;
            // preserve existing generations and mark only added slots absent.
            GrowHistory(ref previousBodies, simulation.Bodies.Length);
            GrowHistory(ref previousPellets, simulation.Pellets.Length);
            GrowHistory(ref previousViruses, simulation.Viruses.Length);
            Array.Clear(owners);
            for (int i = 0; i < simulation.Bodies.Length; i++)
            {
                ref var body = ref simulation.Bodies[i]; int next = body.Active ? body.Generation : -1;
                Transition(previousBodies[i], next, 0); previousBodies[i] = next;
                if (body.Active) { bodies++; owners[body.Owner]++; }
            }
            for (int i = 0; i < simulation.Pellets.Length; i++)
            {
                ref var pellet = ref simulation.Pellets[i]; int next = pellet.Active ? pellet.LifeGeneration : -1;
                bool isFood = i < simulation.Config.FoodCount;
                Transition(previousPellets[i], next, isFood ? 2 : 4); previousPellets[i] = next;
                if (pellet.Active) { if (isFood) food++; else feed++; }
            }
            for (int i = 0; i < simulation.Viruses.Length; i++)
            {
                int next = simulation.VirusActive[i] ? simulation.VirusGenerations[i] : -1;
                Transition(previousViruses[i], next, 6); previousViruses[i] = next;
                if (next >= 0) viruses++;
            }
            int aliveOwners = 0; foreach (int count in owners) if (count > 0) aliveOwners++;
            current = new(bodies, food, feed, viruses, aliveOwners); peak = peak.Peak(current);
            sampleTick = simulation.Tick; phase = simulation.Phase.ToString();
            if (initializing) return;
            long now = Stopwatch.GetTimestamp();
            double elapsed = lastAuthorityStamp == 0 ? 0 : Stopwatch.GetElapsedTime(lastAuthorityStamp, now).TotalMilliseconds;
            foreach (var item in coverage) item.Observe(bodies, elapsed);
            lastAuthorityStamp = now; samples++; bodyCount.Observe(bodies);
        }
    }
    private static void GrowHistory(ref int[] history, int required)
    {
        if(history.Length>=required)return;
        int previous=history.Length;Array.Resize(ref history,required);
        Array.Fill(history,-1,previous,required-previous);
    }
    public void CompleteLoop(long started, bool advanced)
    {
        lock (gate)
        {
            loops++; lastCompleted = Stopwatch.GetTimestamp();
            if (!advanced) return;
            advancedTicks++;
            ActorWork.Observe(Stopwatch.GetElapsedTime(started, lastCompleted).TotalMicroseconds);
            if (lastStart != 0) TickInterval.Observe(Stopwatch.GetElapsedTime(lastStart, started).TotalMicroseconds);
            lastStart = started;
        }
    }
    public void Captured(int tick, int length)
    { lock (gate) { captures++; captureTick = tick; randomLength = length; peakRandomLength = Math.Max(peakRandomLength, length); } }
    public object Snapshot(RoomSpec spec)
    {
        lock (gate) return new { spec.RoomId, spec.RoomGeneration, SampleTick = sampleTick, Phase = phase, CompletedLoops = loops,
            AdvancedTicks = advancedTicks, LastCompletedLoopAgeMillis = lastCompleted == 0 ? (double?)null : Stopwatch.GetElapsedTime(lastCompleted).TotalMilliseconds,
            Timings = new { ActorWork = ActorWork.Snapshot(), TickInterval = TickInterval.Snapshot(), Simulation = Simulation.Snapshot(),
                Mailbox = Mailbox.Snapshot(), InputSelection = InputSelection.Snapshot(), InputResults = InputResults.Snapshot(),
                CheckpointCapture = CheckpointCapture.Snapshot(), Publish = Publish.Snapshot(), WorldCapture = WorldCapture.Snapshot(),
                ViewProjectionHash = ViewProjectionHash.Snapshot(), DeltaBuild = DeltaBuild.Snapshot(), BaselineBuild = BaselineBuild.Snapshot(), ProtobufSerialize = ProtobufSerialize.Snapshot(),
                OwnedCapture = OwnedCapture.Snapshot(), OwnedEncode = OwnedEncode.Snapshot(), OwnedPacking = OwnedPacking.Snapshot() },
            TimingScope = "actorWork includes the complete advancing loop excluding timer wait; publish/mailbox inclusive; worldCapture/viewProjectionHash/deltaBuild/baselineBuild/protobufSerialize/checkpointCapture/ownedCapture/ownedEncode/ownedPacking are nested operation samples, not additive tick stages; ownedCapture is CaptureOwnedState only; ownedEncode is OwnedSimulationStateCodec.Encode only, excluding ByteString copy and action journal construction; ownedPacking covers actual TryPack only, not raw fallback when not negotiated; simulation covers every advancing Step",
            ScenePayloadSubmissions = ScenePayloadSubmissions.Snapshot(),
            Authority = new { Samples = samples, Current = current, Peak = peak, PerOwnerBodies = (int[])owners.Clone(), BodyCount = bodyCount.Snapshot(),
                Coverage = coverage.Select(item => item.Snapshot()).ToArray(),
                CoverageScope = "postStep samples; wall time only between consecutive qualifying samples; crossings are not extrapolated",
                Transitions = new { BodyBorn = transitions[0], BodyRemoved = transitions[1], FoodBorn = transitions[2], FoodRemoved = transitions[3],
                    FeedBorn = transitions[4], FeedRemoved = transitions[5], VirusBorn = transitions[6], VirusRemoved = transitions[7] },
                TransitionScope = "authority postStep slot/life transitions, excludes initial seed; same-tick birth/death absent at both samples is not observable; not summed AOI appearances" },
            CheckpointCapture = new { Captures = captures, LastTick = captures == 0 ? (int?)null : captureTick,
                LastRandomOperationsLength = captures == 0 ? (int?)null : randomLength, PeakRandomOperationsLength = captures == 0 ? (int?)null : peakRandomLength } };
    }
}

// Mutually exclusive encoded-field partitions of one logical scene protobuf.
// Payload lengths are supplementary: do not add them to their encoded fields.
internal readonly record struct RuntimeScenePayloadBytes(long SceneMessageBytes, long PhysicsPayloadBytes,
    long PhysicsFieldBytes, long ActionJournalPayloadBytes, long ActionJournalFieldBytes, long OtherProtobufBytes,
    long RawPhysicsPayloadBytes, long PackedPhysicsPayloadBytes, long RawEquivalentPhysicsBytes, long PackedMessages)
{
    public static RuntimeScenePayloadBytes Measure(IMessage scene, OwnedPredictionState? owned)
    {
        int sceneBytes = scene.CalculateSize();
        int rawPhysicsPayload = owned?.Physics.Length ?? 0;
        int packedPhysicsPayload = owned?.PackedPhysics.Length ?? 0;
        int physicsPayload = rawPhysicsPayload + packedPhysicsPayload;
        int physicsField = rawPhysicsPayload == 0 ? 0 :
            CodedOutputStream.ComputeTagSize(OwnedPredictionState.PhysicsFieldNumber) + CodedOutputStream.ComputeBytesSize(owned!.Physics);
        if (packedPhysicsPayload > 0)
            physicsField += CodedOutputStream.ComputeTagSize(OwnedPredictionState.PackedPhysicsFieldNumber) +
                CodedOutputStream.ComputeBytesSize(owned!.PackedPhysics);
        // Auxiliary raw-equivalent length is not a byte partition or a wire
        // measurement. Only valid server-generated packed records have a
        // meaningful declared length; this meter does not replace validation.
        int rawEquivalent = rawPhysicsPayload;
        if (packedPhysicsPayload >= 3 && owned!.PackedPhysics[0] is 1 or 2)
        {
            int declared = owned.PackedPhysics[1] | owned.PackedPhysics[2] << 8;
            if (declared >= 1 && declared <= OwnedSimulationStateCodec.MaxEncodedBytes && packedPhysicsPayload < declared)
                rawEquivalent += declared;
        }
        int journalPayload = owned?.ActionBirths?.CalculateSize() ?? 0;
        int journalField = owned?.ActionBirths is null ? 0 :
            CodedOutputStream.ComputeTagSize(OwnedPredictionState.ActionBirthsFieldNumber) + CodedOutputStream.ComputeLengthSize(journalPayload) + journalPayload;
        return new(sceneBytes, physicsPayload, physicsField, journalPayload, journalField,
            sceneBytes - physicsField - journalField, rawPhysicsPayload, packedPhysicsPayload, rawEquivalent,
            packedPhysicsPayload > 0 ? 1 : 0);
    }
}

internal sealed class RuntimeScenePayloadMetrics
{
    private readonly object gate = new();
    private readonly Totals[] baseline = [new(), new(), new()], delta = [new(), new(), new()];
    private sealed class Totals
    {
        private long messages, sceneBytes, physicsPayload, physicsField, journalPayload, journalField, other,
            rawPhysicsPayload, packedPhysicsPayload, rawEquivalent, packedMessages;
        public void Add(RuntimeScenePayloadBytes value)
        {
            messages++; sceneBytes += value.SceneMessageBytes; physicsPayload += value.PhysicsPayloadBytes;
            physicsField += value.PhysicsFieldBytes; journalPayload += value.ActionJournalPayloadBytes;
            journalField += value.ActionJournalFieldBytes; other += value.OtherProtobufBytes;
            rawPhysicsPayload += value.RawPhysicsPayloadBytes; packedPhysicsPayload += value.PackedPhysicsPayloadBytes;
            rawEquivalent += value.RawEquivalentPhysicsBytes; packedMessages += value.PackedMessages;
        }
        public object Snapshot() => new { Messages = messages, SceneMessageBytes = sceneBytes,
            PhysicsPayloadBytes = physicsPayload, PhysicsFieldBytes = physicsField, ActionJournalPayloadBytes = journalPayload,
            ActionJournalFieldBytes = journalField, OtherProtobufBytes = other, RawPhysicsPayloadBytes = rawPhysicsPayload,
            PackedPhysicsPayloadBytes = packedPhysicsPayload, RawEquivalentPhysicsBytes = rawEquivalent, PackedMessages = packedMessages };
    }
    public void ObserveBaseline(SceneBaseline scene, bool accepted) => Observe(baseline,
        RuntimeScenePayloadBytes.Measure(scene, scene.OwnedPrediction), accepted);
    public void ObserveDelta(Ball.Network.V1.SceneDelta scene, bool accepted) => Observe(delta,
        RuntimeScenePayloadBytes.Measure(scene, scene.OwnedPrediction), accepted);
    private void Observe(Totals[] values, RuntimeScenePayloadBytes bytes, bool accepted)
    {
        lock (gate) { values[0].Add(bytes); values[accepted ? 1 : 2].Add(bytes); }
    }
    public object Snapshot()
    {
        lock (gate) return new {
            Scope = "logical scene protobuf on first application handoff to IRoomPeer; attempted includes accepted and notFullyAccepted; accepted means every peer Send/SendLatest returned true, not socket completion or delivery; fragmented baseline counted once and accepted only if begin and every chunk were accepted; transport retries, envelope/chunk/UDP/IP framing excluded",
            Partition = "sceneMessageBytes = physicsFieldBytes + actionJournalFieldBytes + otherProtobufBytes; physicsPayloadBytes sums actual raw and packed payload lengths; physicsFieldBytes sums both encoded fields including own tag and length; other includes enclosing owned framing, ACKs, entities and all remaining scene fields; payload lengths are supplementary subsets, not additive partitions",
            RawEquivalentScope = "auxiliary raw length, not actual wire bytes: rawPhysicsPayloadBytes plus packed header[1..2] little-endian declared length only for a known tag1/2, bounded, actually shorter server-generated record; malformed header contributes no guessed raw length; this meter does not decompress or validate record contents; outgoing raw and packed are normally mutually exclusive",
            Baseline = new { Attempted = baseline[0].Snapshot(), Accepted = baseline[1].Snapshot(), NotFullyAccepted = baseline[2].Snapshot() },
            Delta = new { Attempted = delta[0].Snapshot(), Accepted = delta[1].Snapshot(), NotFullyAccepted = delta[2].Snapshot() }
        };
    }
}

public enum RuntimeAppClass : uint { Other, Baseline, Delta, InputResult, ControlResult, Heartbeat, Ended, Error, Hello }
public enum RuntimeSendReason { FirstReliable, RetryRto, RetryFast, LatestState, AckOnly, HandshakeAck, WebSocket }

// Complete one-second monotonic windows. A window is steady only if the entire
// interval is after first commit and outside every baseline interval.
internal sealed class RuntimeBandwidth
{
    private static readonly double[] Bounds = [0,256,512,1024,2048,4096,8192,16384,32768,49152,65536,98304,131072,262144,524288,1048576,4194304,16777216];
    private readonly RuntimeHistogram all = new("bytes_per_second", Bounds), steady = new("bytes_per_second", Bounds), baseline = new("bytes_per_second", Bounds);
    private long windowStart, bytes, baselineBytes, windows, over65536, closedAt;
    private bool committed, inBaseline = true, eligible, closed;
    public void Initialize(long now) { windowStart = now; }
    public void SceneState(bool firstCommitted, bool baselineInProgress, long now)
    {
        Roll(now); committed = firstCommitted; inBaseline = baselineInProgress;
        eligible &= committed && !inBaseline;
    }
    public void Add(int count, RuntimeAppClass appClass, long now)
    {
        Roll(now); bytes += count;
        if (appClass == RuntimeAppClass.Baseline) { baselineBytes += count; eligible = false; }
    }
    public void Roll(long now)
    {
        if (closed) return;
        while (now - windowStart >= Stopwatch.Frequency)
        {
            all.Observe(bytes); baseline.Observe(baselineBytes);
            if (eligible) { steady.Observe(bytes); if (bytes > 65536) over65536++; }
            windows++; windowStart += Stopwatch.Frequency; bytes = baselineBytes = 0;
            eligible = committed && !inBaseline;
        }
    }
    public void Close(long now) { Roll(now); closed = true; closedAt = now; }
    public object Snapshot(long now)
    {
        if (closed) now = closedAt;
        Roll(now);
        return new { Scope = "completed UDP datagram bytes; OS acceptance; no IP/UDP or link headers; all/baseline include every full window including zero; baseline is only baseline-class bytes per window; steady excludes any interval before first commit or overlapping a baseline",
            WindowSeconds = 1, CompleteWindows = windows, PartialWindowBytes = bytes, PartialWindowBaselineBytes = baselineBytes,
            PartialWindowMillis = Math.Min(1000, Math.Max(0, (now - windowStart) * 1000.0 / Stopwatch.Frequency)),
            All = all.Snapshot(), Steady = steady.Snapshot(), Baseline = baseline.Snapshot(), Over65536SteadyWindows = over65536 };
    }
}

internal sealed class RuntimeTransportTotals
{
    private readonly object gate = new();
    private readonly long[] queued = new long[2], completed = new long[2], failed = new long[2], rejected = new long[2], abandoned = new long[2];
    private readonly long[,] reasons = new long[7,2], classes = new long[9,2];
    private long rxPackets, rxBytes, rxDecodeRejected, rxUnknownConnection, rxEndpointMismatch, handshakeQueueRejected;
    public void Rx(int bytes) { lock (gate) { rxPackets++; rxBytes += bytes; } }
    public void RejectedRx(string reason)
    { lock (gate) { switch (reason) { case "decode": rxDecodeRejected++; break; case "unknown": rxUnknownConnection++; break; case "endpoint": rxEndpointMismatch++; break; case "handshake_queue": handshakeQueueRejected++; break; } } }
    public void Tx(string stage, int bytes, RuntimeSendReason reason, RuntimeAppClass appClass)
    {
        lock (gate)
        {
            var target = stage switch { "queued" => queued, "completed" => completed, "failed" => failed, "rejected" => rejected, _ => abandoned };
            target[0]++; target[1] += bytes;
            if (stage == "completed") { reasons[(int)reason,0]++; reasons[(int)reason,1] += bytes; classes[(int)appClass,0]++; classes[(int)appClass,1] += bytes; }
        }
    }
    public object Snapshot(bool applicationMessages = false)
    {
        lock (gate)
        {
        if (applicationMessages) return new {
            Scope = "WebSocket application messages/payload accepted by SendAsync, not frames, TCP/IP packets or retransmissions",
            TxQueuedMessages = queued[0], TxQueuedPayloadBytes = queued[1], TxSocketCompletedMessages = completed[0], TxSocketCompletedPayloadBytes = completed[1],
            TxSocketFailedMessages = failed[0], TxSocketFailedPayloadBytes = failed[1], TxQueueRejectedMessages = rejected[0], TxQueueRejectedPayloadBytes = rejected[1],
            TxAbandonedMessages = abandoned[0], TxAbandonedPayloadBytes = abandoned[1],
            CompletedByReason = Enum.GetValues<RuntimeSendReason>().Select(kind => new { Kind = kind.ToString(), Messages = reasons[(int)kind,0], PayloadBytes = reasons[(int)kind,1] }).ToArray(),
            CompletedByAppClass = Enum.GetValues<RuntimeAppClass>().Select(kind => new { Kind = kind.ToString(), Messages = classes[(int)kind,0], PayloadBytes = classes[(int)kind,1] }).ToArray() };
        return new { Scope = "UDP socket completed datagrams include protocol headers, fragment headers and checksum; excludes IP/UDP/link headers; OS acceptance is not delivery",
            RxDatagrams = rxPackets, RxDatagramBytes = rxBytes, RxDecodeRejected = rxDecodeRejected,
            RxUnknownConnection = rxUnknownConnection, RxEndpointMismatch = rxEndpointMismatch, HandshakeQueueRejected = handshakeQueueRejected,
            TxQueuedDatagrams = queued[0], TxQueuedDatagramBytes = queued[1], TxSocketCompletedDatagrams = completed[0], TxSocketCompletedDatagramBytes = completed[1],
            TxSocketFailedDatagrams = failed[0], TxSocketFailedDatagramBytes = failed[1], TxQueueRejectedDatagrams = rejected[0], TxQueueRejectedDatagramBytes = rejected[1],
            TxAbandonedDatagrams = abandoned[0], TxAbandonedDatagramBytes = abandoned[1],
            CompletedByReason = Enum.GetValues<RuntimeSendReason>().Select(kind => new { Kind = kind.ToString(), Packets = reasons[(int)kind,0], Bytes = reasons[(int)kind,1] }).ToArray(),
            CompletedByAppClass = Enum.GetValues<RuntimeAppClass>().Select(kind => new { Kind = kind.ToString(), Packets = classes[(int)kind,0], Bytes = classes[(int)kind,1] }).ToArray() };
        }
    }
}

public sealed class RuntimePeerMetrics
{
    private readonly object gate = new();
    private readonly RuntimeTransportRegistry registry;
    private readonly RuntimeTransportTotals totals = new();
    private readonly RuntimeBandwidth bandwidth = new();
    private readonly string transport, addressFamily;
    private string? roomId, role;
    private uint roomGeneration, sessionGeneration, viewTick;
    private int playerSlot = -1, outstandingPackets, outstandingBytes, peakPackets, peakBytes, sendInFlight;
    private long oldestQueuedAt, appRxMessages, appRxBytes, appAcceptedMessages, appAcceptedBytes;
    private readonly long[] appAcceptedByClass = new long[9];
    private bool firstCommitted, baselineInProgress = true, closed;
    private RuntimeEntityCounts view = RuntimeEntityCounts.Empty, peakView = RuntimeEntityCounts.Empty;
    private Func<object>? reliableSnapshot;
    public Guid PeerId { get; }
    public RuntimePeerMetrics(RuntimeTransportRegistry registry, Guid id, string transport, string addressFamily)
    {
        this.registry = registry; PeerId = id; this.transport = transport; this.addressFamily = addressFamily;
        bandwidth.Initialize(Stopwatch.GetTimestamp()); registry.Register(this);
    }
    public void SetIdentity(string room, uint generation, uint session, string peerRole, int slot)
    { lock (gate) { roomId = room; roomGeneration = generation; sessionGeneration = session; role = peerRole; playerSlot = slot; } }
    public void SceneState(bool committed, bool baseline)
    { lock (gate) { firstCommitted = committed; baselineInProgress = baseline; bandwidth.SceneState(committed, baseline, Stopwatch.GetTimestamp()); } }
    public void View(uint tick, IEnumerable<Ball.Network.V1.Entity> entities)
    {
        int bodies = 0, food = 0, feed = 0, viruses = 0; ulong owners = 0;
        foreach (var entity in entities) switch (entity.Kind) { case Ball.Network.V1.EntityKind.Body: bodies++; if (entity.OwnerSlot < 64) owners |= 1ul << (int)entity.OwnerSlot; break; case Ball.Network.V1.EntityKind.Food: food++; break;
            case Ball.Network.V1.EntityKind.Feed: feed++; break; case Ball.Network.V1.EntityKind.Virus: viruses++; break; }
        lock (gate) { viewTick = tick; view = new(bodies, food, feed, viruses, System.Numerics.BitOperations.PopCount(owners)); peakView = peakView.Peak(view); }
    }
    public void AppReceived(int bytes) { lock (gate) { appRxMessages++; appRxBytes += bytes; } }
    public void AppAccepted(int bytes, RuntimeAppClass kind) { lock (gate) { appAcceptedMessages++; appAcceptedBytes += bytes; appAcceptedByClass[(int)kind] += bytes; } }
    public void ReceivedDatagram(int bytes) { totals.Rx(bytes); }
    public void QueueRejected(int bytes, RuntimeSendReason reason, RuntimeAppClass kind)
    { totals.Tx("rejected", bytes, reason, kind); registry.Tx("rejected", bytes, reason, kind, transport); }
    public void Queued(int bytes, RuntimeSendReason reason, RuntimeAppClass kind, long enqueuedAt)
    {
        lock (gate)
        {
            outstandingPackets++; outstandingBytes += bytes; peakPackets = Math.Max(peakPackets,outstandingPackets); peakBytes = Math.Max(peakBytes,outstandingBytes);
            if (oldestQueuedAt == 0) oldestQueuedAt = enqueuedAt;
        }
        totals.Tx("queued",bytes,reason,kind); registry.Tx("queued",bytes,reason,kind,transport);
    }
    public void SendStarted() { lock (gate) sendInFlight = 1; }
    public void Removed(int bytes, RuntimeSendReason reason, RuntimeAppClass kind, string disposition)
    {
        lock (gate)
        {
            outstandingPackets--; outstandingBytes -= bytes; sendInFlight = 0;
            if (outstandingPackets == 0) oldestQueuedAt = 0;
            if (disposition == "completed" && transport == "udp") bandwidth.Add(bytes,kind,Stopwatch.GetTimestamp());
        }
        totals.Tx(disposition,bytes,reason,kind); registry.Tx(disposition,bytes,reason,kind,transport);
    }
    public void Reliable(Func<object> snapshot) => reliableSnapshot = snapshot;
    public object Snapshot()
    {
        // Transport gate must precede this metrics gate, matching Send's lock
        // order. Never call back into transport while holding the metrics gate.
        var reliable = reliableSnapshot?.Invoke();
        lock (gate) return new { PeerId, RoomId = roomId, RoomGeneration = roomGeneration, SessionGeneration = sessionGeneration,
            Role = role, PlayerSlot = playerSlot, Transport = transport, AddressFamily = addressFamily, FirstCommitted = firstCommitted,
            BaselineInProgress = baselineInProgress, Closed = closed, View = new { SampleTick = viewTick, Current = view, Peak = peakView },
            Counters = new { AppReceivedMessages = appRxMessages, AppReceivedPayloadBytes = appRxBytes, AppAcceptedMessages = appAcceptedMessages,
                AppAcceptedPayloadBytes = appAcceptedBytes, AppAcceptedBytesByClass = Enum.GetValues<RuntimeAppClass>().Select(kind => new { Kind = kind.ToString(), Bytes = appAcceptedByClass[(int)kind] }).ToArray(), Socket = totals.Snapshot(transport == "ws") },
            Backlog = new { OutstandingMessagesOrDatagrams = outstandingPackets, OutstandingBytes = outstandingBytes, SendInFlight = sendInFlight,
                PeakOutstandingMessagesOrDatagrams = peakPackets, PeakOutstandingBytes = peakBytes,
                BusySinceMillis = oldestQueuedAt == 0 ? (double?)null : Stopwatch.GetElapsedTime(oldestQueuedAt).TotalMilliseconds,
                Scope = "outstanding includes currently sending; bytes are encoded datagrams for UDP, application payload for WS; busySince is busy-period age, not exact head age", Reliable = reliable },
            Bandwidth = transport == "udp" ? bandwidth.Snapshot(Stopwatch.GetTimestamp()) : null };
    }
    public void Close()
    {
        lock (gate) { if (closed) return; closed = true; bandwidth.Close(Stopwatch.GetTimestamp()); }
        registry.Close(this);
    }
}

public sealed class RuntimeTransportRegistry
{
    private const int ClosedCapacity = 256;
    private readonly ConcurrentDictionary<Guid,RuntimePeerMetrics> peers = new();
    private readonly object gate = new();
    private readonly Queue<object> closed = new();
    private long dropped;
    internal readonly RuntimeTransportTotals UdpTotals = new();
    private readonly RuntimeTransportTotals webSocketTotals = new();
    internal void Register(RuntimePeerMetrics peer) { lock (gate) peers[peer.PeerId] = peer; }
    internal void Tx(string stage, int bytes, RuntimeSendReason reason, RuntimeAppClass appClass, string transport)
        => (transport == "udp" ? UdpTotals : webSocketTotals).Tx(stage,bytes,reason,appClass);
    internal void Close(RuntimePeerMetrics peer)
    {
        var snapshot = peer.Snapshot();
        lock (gate) { peers.TryRemove(peer.PeerId, out _); if (closed.Count == ClosedCapacity) { closed.Dequeue(); dropped++; } closed.Enqueue(snapshot); }
    }
    public object Snapshot()
    {
        RuntimePeerMetrics[] active; object[] archived; long droppedCount;
        lock (gate) { active = peers.Values.ToArray(); archived = closed.ToArray(); droppedCount = dropped; }
        return new { Totals = new { Udp = UdpTotals.Snapshot(), WebSocket = webSocketTotals.Snapshot(true),
                WebSocketScope = "application payload completed by WebSocket.SendAsync; not TCP/IP packets or retransmissions" },
            ActivePeers = active.Select(peer => peer.Snapshot()).ToArray(), ClosedPeers = archived, ClosedPeerCapacity = ClosedCapacity, ClosedPeersDropped = droppedCount,
            SnapshotScope = "identity membership captured once; per-peer, lifetime totals and room metrics use local monotonic samples, not one cross-thread transaction" };
    }
    public static object ProcessSnapshot()
    {
        using var process = Process.GetCurrentProcess(); var memory = GC.GetGCMemoryInfo();
        return new { CpuMillis = process.TotalProcessorTime.TotalMilliseconds, AllocatedBytes = GC.GetTotalAllocatedBytes(),
            WorkingSetBytes = process.WorkingSet64, ManagedHeapBytes = memory.HeapSizeBytes,
            GcCollections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) },
            Scope = "entire room host process, cumulative CPU/allocation; heap and working set are gauges, not UDP-exclusive" };
    }
}
