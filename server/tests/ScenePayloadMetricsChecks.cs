using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Ball.Domain;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using SceneDelta = Ball.Network.V1.SceneDelta;

// Application handoff accounting, deliberately distinct from the existing
// socket-completion tests. The actor's first Send is held at a barrier, so the
// same real actor can be stepped/published without a timer racing assertions.
public static class ScenePayloadMetricsChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly record struct Parts(long Total, long PhysicsPayload, long PhysicsField,
        long JournalPayload, long JournalField, long Other, long RawPhysicsPayload = 0,
        long PackedPhysicsPayload = 0, long RawEquivalent = 0, long PackedMessages = 0);
    private readonly record struct WireField(int Number, int Offset, int Length, int PayloadOffset, int PayloadLength);

    public static async Task Run()
    {
        CheckPartitions();
        CheckPackedPartitions();
        await CheckActor(latest: false, owned: true);
        await CheckActor(latest: true, owned: true);
        await CheckActor(latest: true, owned: false);
        await CheckFragmentedBaseline(reject: false);
        await CheckFragmentedBaseline(reject: true);
        Console.WriteLine("SCENE_PAYLOAD_METRICS_CHECKS PASS exact_serialized_nested_partitions unknown_fields " +
            "varint_boundaries raw_packed_field_union auxiliary_raw_equivalent malformed_header_not_guessed " +
            "legacy_empty_action_presence accepted_rejected real_actor_fifo_latest " +
            "fragmented_baseline_once partial_reject_not_completed owned_capture_encode_separate");
    }

    private static void CheckPackedPartitions()
    {
        // Known complete zero encodings exercise both production tags and the
        // 127/128 protobuf payload-length boundary. This meter is not a codec:
        // malformed records still count actual bytes, never invented raw size.
        byte[] MaskZeros(int rawLength)
        {
            var packed = new byte[3 + (rawLength + 7) / 8];
            packed[0] = 2; packed[1] = (byte)rawLength; packed[2] = (byte)(rawLength >> 8);
            return packed;
        }
        byte[] MaximumZeros() => new byte[] { 1, 0, 64 }.Concat(Enumerable.Repeat((byte)255, 128)).ToArray();
        var cases = new (byte[] Packed, int RawEquivalent)[] {
            ([], 0), ([1, 127, 0, 254], 127), ([1, 128, 0, 255], 128),
            (MaskZeros(128), 128), (MaskZeros(992), 992), (MaskZeros(1000), 1000),
            (MaximumZeros(), 16384), ([1, 128], 0), ([9, 128, 0, 255], 0),
            ([1, 0, 0, 255], 0), ([1, 1, 64, 255], 0), ([1, 4, 0, 131], 0)
        };
        foreach (var item in cases)
        foreach (bool rawAlsoPresent in new[] { false, true })
        {
            // The production wire validator forbids both fields; retaining an
            // arithmetic test here ensures the meter never silently drops an
            // actually serialized field or tries to replace that validator.
            int rawBytes = rawAlsoPresent ? 7 : 0;
            var owned = new OwnedPredictionState { Physics = ByteString.CopyFrom(new byte[rawBytes]),
                PackedPhysics = ByteString.CopyFrom(item.Packed), ActionBirths = Journal(false) };
            owned = OwnedPredictionState.Parser.ParseFrom(owned.ToByteArray().Concat(new byte[] { 0xa2, 0x06, 0x02, 0x21, 0x22 }).ToArray());
            var baseline = new SceneBaseline { StateId = 1, OwnedPrediction = owned };
            baseline = SceneBaseline.Parser.ParseFrom(baseline.ToByteArray().Concat(new byte[] { 0x98, 0x06, 0x01 }).ToArray());
            var delta = new SceneDelta { StateId = 2, BaseStateId = 1, OwnedPrediction = owned.Clone() };
            var meter = Internal("RuntimeScenePayloadMetrics");
            Call(meter, "ObserveBaseline", baseline, true); Call(meter, "ObserveDelta", delta, false);
            var snapshot = JsonValue(Call(meter, "Snapshot")!);
            var baselineExpected = Reference(baseline);
            Check(baselineExpected.RawEquivalent == rawBytes + item.RawEquivalent,
                "reference packed-header fixture has wrong declared-length expectation");
            Verify(snapshot.GetProperty("baseline").GetProperty("attempted"), baselineExpected, 1);
            Verify(snapshot.GetProperty("baseline").GetProperty("accepted"), baselineExpected, 1);
            Verify(snapshot.GetProperty("delta").GetProperty("notFullyAccepted"), Reference(delta), 1);
            Check(snapshot.GetProperty("rawEquivalentScope").GetString()!.Contains("not actual wire bytes"),
                "raw-equivalent length was mislabeled as wire bytes");
        }
    }

    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException("Scene payload metrics: " + message); }
    private static JsonElement JsonValue(object value) => JsonSerializer.SerializeToElement(value, Json);
    private static object Internal(string name) => Activator.CreateInstance(
        typeof(RuntimeHistogram).Assembly.GetType("Ball.RoomServer." + name)!, nonPublic: true)!;
    private static object? Call(object target, string name, params object?[] args)
    {
        try { return target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(target, args); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }
    private static object Field(object value, string name) => value.GetType().GetField(name,
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(value)!;

    private static void CheckPartitions()
    {
        // Actual serialized bytes are parsed independently of CalculateSize /
        // Compute*Size used in the production meter. Unknown fields remain in
        // Other; an explicitly present empty child still has a tag and length.
        foreach (int length in new[] { -1, 0, 1, 127, 128, 16384 })
        foreach (bool journal in new[] { false, true })
        {
            var owned = length < 0 ? null : new OwnedPredictionState {
                Physics = ByteString.CopyFrom(new byte[length]), ProcessedControlSeq = 128,
                ActionBirths = journal ? Journal(length == 0) : null };
            var baseline = new SceneBaseline { StateId = 128, Mode = "free", OwnedPrediction = owned };
            var delta = new SceneDelta { BaseStateId = 127, StateId = 128, OwnedPrediction = owned?.Clone() };
            // Unknown parent varint and child bytes fields are valid protobuf,
            // and must not accidentally be assigned to physics or receipts.
            baseline = SceneBaseline.Parser.ParseFrom(baseline.ToByteArray().Concat(new byte[] { 0x98, 0x06, 0x01 }).ToArray());
            if (baseline.OwnedPrediction is not null)
                baseline.OwnedPrediction = OwnedPredictionState.Parser.ParseFrom(
                    baseline.OwnedPrediction.ToByteArray().Concat(new byte[] { 0xa2, 0x06, 0x02, 0x21, 0x22 }).ToArray());
            var meter = Internal("RuntimeScenePayloadMetrics");
            var before = JsonValue(Call(meter, "Snapshot")!);
            Call(meter, "ObserveBaseline", baseline, true);
            Call(meter, "ObserveDelta", delta, false);
            var result = JsonValue(Call(meter, "Snapshot")!);
            Verify(result.GetProperty("baseline").GetProperty("attempted"), Reference(baseline), 1);
            Verify(result.GetProperty("baseline").GetProperty("accepted"), Reference(baseline), 1);
            VerifyZero(result.GetProperty("baseline").GetProperty("notFullyAccepted"));
            Verify(result.GetProperty("delta").GetProperty("attempted"), Reference(delta), 1);
            Verify(result.GetProperty("delta").GetProperty("notFullyAccepted"), Reference(delta), 1);
            VerifyZero(result.GetProperty("delta").GetProperty("accepted"));
            VerifyZero(before.GetProperty("baseline").GetProperty("attempted"));
            Check(result.GetProperty("scope").GetString()!.Contains("not socket completion"), "handoff scope omitted socket distinction");
        }
    }

    private static ActionBirthState Journal(bool empty)
    {
        if (empty) return new ActionBirthState();
        var state = new ActionBirthState { SpawnVersion = 2, ReceiptFloor = 1, ReceiptTip = 2,
            FeedStreamSeq = 128, FeedHeld = true, NextEmissionOrdinal = 2 };
        var first = new ActionBirthReceipt { ReceiptSeq = 1, AppliedTick = 127,
            SpawnVersion = 2, SplitActionSeq = 128, ActionClockMillis = 5080 };
        first.Births.Add(new ActionBirthMapping { ParentSlot = 0, ParentLifeGeneration = 127,
            ChildEntityId = (1UL << 32) | 2, ChildLifeGeneration = 128, PostStepAlive = true });
        state.Receipts.Add(first);
        state.Receipts.Add(new ActionBirthReceipt { ReceiptSeq = 2, SpawnVersion = 2,
            Kind = ActionBirthKind.Feed, FeedStreamSeq = 128, EmissionOrdinal = 1,
            AppliedTick = 128, Disposition = ActionDisposition.NoBirth, ActionClockMillis = 5120 });
        return state;
    }

    private static Parts Reference(IMessage scene)
    {
        byte[] bytes = scene.ToByteArray();
        int ownedNumber = scene is SceneBaseline ? SceneBaseline.OwnedPredictionFieldNumber : SceneDelta.OwnedPredictionFieldNumber;
        var owned = Fields(bytes).SingleOrDefault(field => field.Number == ownedNumber);
        if (owned.Length == 0) return new(bytes.Length, 0, 0, 0, 0, bytes.Length);
        var nested = Fields(bytes.AsSpan(owned.PayloadOffset, owned.PayloadLength).ToArray());
        var physics = nested.SingleOrDefault(field => field.Number == OwnedPredictionState.PhysicsFieldNumber);
        var packed = nested.SingleOrDefault(field => field.Number == OwnedPredictionState.PackedPhysicsFieldNumber);
        var journal = nested.SingleOrDefault(field => field.Number == OwnedPredictionState.ActionBirthsFieldNumber);
        int equivalent = physics.PayloadLength;
        if (packed.PayloadLength >= 3)
        {
            int at = owned.PayloadOffset + packed.PayloadOffset;
            int declared = bytes[at + 1] + 256 * bytes[at + 2];
            if ((bytes[at] == 1 || bytes[at] == 2) && declared is >= 1 and <= 16384 && packed.PayloadLength < declared)
                equivalent += declared;
        }
        return new(bytes.Length, physics.PayloadLength + packed.PayloadLength, physics.Length + packed.Length,
            journal.PayloadLength, journal.Length, bytes.Length - physics.Length - packed.Length - journal.Length,
            physics.PayloadLength, packed.PayloadLength, equivalent, packed.PayloadLength > 0 ? 1 : 0);
    }

    private static List<WireField> Fields(byte[] bytes)
    {
        var result = new List<WireField>(); int cursor = 0;
        ulong Varint()
        {
            ulong value = 0;
            for (int shift = 0; shift < 70; shift += 7)
            {
                Check(cursor < bytes.Length, "reference truncated varint");
                byte item = bytes[cursor++]; value |= (ulong)(item & 127) << shift;
                if (item < 128) return value;
            }
            throw new InvalidOperationException("Reference oversized varint");
        }
        while (cursor < bytes.Length)
        {
            int start = cursor; ulong tag = Varint(); int payloadAt = cursor, payloadLength = 0;
            switch (tag & 7)
            {
                case 0: Varint(); break;
                case 1: cursor += 8; break;
                case 2: payloadLength = checked((int)Varint()); payloadAt = cursor; cursor += payloadLength; break;
                case 5: cursor += 4; break;
                default: throw new InvalidOperationException("Reference unexpected wire kind");
            }
            Check(cursor <= bytes.Length, "reference truncated field");
            result.Add(new((int)(tag >> 3), start, cursor - start, payloadAt, payloadLength));
        }
        return result;
    }

    private static void Verify(JsonElement actual, Parts expected, int count)
    {
        Check(actual.GetProperty("messages").GetInt64() == count &&
            actual.GetProperty("sceneMessageBytes").GetInt64() == expected.Total * count &&
            actual.GetProperty("physicsPayloadBytes").GetInt64() == expected.PhysicsPayload * count &&
            actual.GetProperty("physicsFieldBytes").GetInt64() == expected.PhysicsField * count &&
            actual.GetProperty("actionJournalPayloadBytes").GetInt64() == expected.JournalPayload * count &&
            actual.GetProperty("actionJournalFieldBytes").GetInt64() == expected.JournalField * count &&
            actual.GetProperty("otherProtobufBytes").GetInt64() == expected.Other * count &&
            actual.GetProperty("rawPhysicsPayloadBytes").GetInt64() == expected.RawPhysicsPayload * count &&
            actual.GetProperty("packedPhysicsPayloadBytes").GetInt64() == expected.PackedPhysicsPayload * count &&
            actual.GetProperty("rawEquivalentPhysicsBytes").GetInt64() == expected.RawEquivalent * count &&
            actual.GetProperty("packedMessages").GetInt64() == expected.PackedMessages * count,
            "serialized field-byte partition mismatch");
        Check(actual.GetProperty("sceneMessageBytes").GetInt64() == actual.GetProperty("physicsFieldBytes").GetInt64() +
            actual.GetProperty("actionJournalFieldBytes").GetInt64() + actual.GetProperty("otherProtobufBytes").GetInt64(),
            "mutually exclusive encoded partition did not conserve scene bytes");
    }
    private static void VerifyZero(JsonElement value) => Verify(value, new Parts(), 0);

    private static async Task CheckActor(bool latest, bool owned)
    {
        await using var fixture = await Fixture.Create(latest, owned, IRoomPeer.MaxEnvelopeBytes);
        var initial = fixture.Peer.History.Single(message => message.Baseline is not null);
        var baseline = initial.Baseline.Clone();
        var initialMetrics = fixture.Metrics();
        VerifyZero(initialMetrics.GetProperty("scenePayloadSubmissions").GetProperty("baseline").GetProperty("attempted"));
        long captureCount = initialMetrics.GetProperty("timings").GetProperty("ownedCapture").GetProperty("samples").GetInt64();
        Check(captureCount == (owned ? 1 : 0) && initialMetrics.GetProperty("timings").GetProperty("ownedEncode").GetProperty("samples").GetInt64() == captureCount,
            "initial owner capture/encode omission or sample count incorrect");
        Check(initialMetrics.GetProperty("timings").GetProperty("ownedPacking").GetProperty("samples").GetInt64() == 0,
            "unnegotiated peer fabricated an actual packing operation sample");
        fixture.Call("SendBaseline", fixture.Session, baseline);
        var afterBaseline = fixture.Metrics().GetProperty("scenePayloadSubmissions");
        Verify(afterBaseline.GetProperty("baseline").GetProperty("accepted"), Reference(baseline), 1);
        fixture.Commit(initial);
        fixture.Call("Step"); fixture.Call("Publish", fixture.Session);
        var delta = fixture.Peer.History.Last(message => message.Delta is not null).Delta;
        var afterDelta = fixture.Metrics();
        Verify(afterDelta.GetProperty("scenePayloadSubmissions").GetProperty("delta").GetProperty("accepted"), Reference(delta), 1);
        Check(fixture.Peer.LatestCalls == (latest ? 1 : 0), "fixture missed actual FIFO/latest handoff path");
        Check(afterDelta.GetProperty("timings").GetProperty("ownedCapture").GetProperty("samples").GetInt64() == (owned ? 2 : 0) &&
            afterDelta.GetProperty("timings").GetProperty("ownedEncode").GetProperty("samples").GetInt64() == (owned ? 2 : 0),
            "separate owner operation samples did not follow actual captures");
        if (!owned) Check(delta.OwnedPrediction is null && Reference(delta).Other == delta.ToByteArray().Length,
            "legacy omitted image was fabricated or assigned owner bytes");
    }

    private static async Task CheckFragmentedBaseline(bool reject)
    {
        await using var fixture = await Fixture.Create(latest: true, owned: true, maxPayload: 512);
        var view = (ViewSnapshot)fixture.Call("CaptureView", fixture.Session, null)!;
        var simulation = (MatchSimulation)Field(fixture.Actor, "simulation");
        var baseline = SceneReplication.Baseline(view, simulation, 0, 123);
        baseline.IndependentControls = true;
        int before = fixture.Peer.History.Count;
        fixture.Peer.RejectNextChunk = reject;
        fixture.Call("SendBaseline", fixture.Session, baseline);
        var messages = fixture.Peer.History.Skip(before).ToArray();
        Check(messages.Count(message => message.BaselineBegin is not null) == 1 &&
            messages.Count(message => message.BaselineChunk is not null) > 1,
            "baseline fixture did not exercise application chunking");
        var reconstructed = messages.Where(message => message.BaselineChunk is not null)
            .SelectMany(message => message.BaselineChunk.Payload.ToByteArray()).ToArray();
        Check(reconstructed.SequenceEqual(baseline.ToByteArray()), "instrumentation changed application chunk bytes/order");
        var metrics = fixture.Metrics().GetProperty("scenePayloadSubmissions").GetProperty("baseline");
        Verify(metrics.GetProperty("attempted"), Reference(baseline), 1);
        Verify(metrics.GetProperty(reject ? "notFullyAccepted" : "accepted"), Reference(baseline), 1);
        VerifyZero(metrics.GetProperty(reject ? "accepted" : "notFullyAccepted"));
        Check((fixture.Peer.CloseReason == "output_limit") == reject, "partial handoff rejection changed peer stop semantics");
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ILoggerFactory logs;
        private readonly Task<bool> attachment;
        public RoomActor Actor { get; }
        public BarrierPeer Peer { get; }
        public object Session { get; }
        private Fixture(ILoggerFactory logs, RoomActor actor, BarrierPeer peer, Task<bool> attachment)
        {
            this.logs = logs; Actor = actor; Peer = peer; this.attachment = attachment;
            var sessions = (IDictionary)Field(actor, "sessions"); Session = sessions[peer.Id]!;
        }
        public static async Task<Fixture> Create(bool latest, bool owned, int maxPayload)
        {
            var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Error));
            var peer = new BarrierPeer(latest, owned, maxPayload);
            string id = "PAYLOAD-METRICS-" + Guid.NewGuid().ToString("N");
            var actor = new RoomActor(new RoomSpec(id, id, 1, "free", 1, 0, 400,
                [new MemberSpec("metrics-owner", 0, "Owner")], false, 4242), logs.CreateLogger("payload-metrics"));
            var claims = new AdmissionClaims(id, 1, "metrics-owner", 0, "player",
                DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, Guid.NewGuid().ToString("N"));
            var attachment = actor.AttachAsync(peer, claims, CancellationToken.None);
            try
            {
                var arrived = await Task.WhenAny(peer.Entered.Task, attachment).WaitAsync(TimeSpan.FromSeconds(5));
                if (arrived == attachment && !await attachment) throw new InvalidOperationException("Payload fixture admission rejected");
                await peer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                return new Fixture(logs, actor, peer, attachment);
            }
            catch { peer.Release.Set(); await actor.DisposeAsync(); peer.Dispose(); logs.Dispose(); throw; }
        }
        public object? Call(string name, params object?[] args) => ScenePayloadMetricsChecks.Call(Actor, name, args);
        public JsonElement Metrics() => JsonValue(ScenePayloadMetricsChecks.Call(Field(Actor, "runtimeMetrics"), "Snapshot", Actor.Spec)!);
        public void Commit(Envelope initial)
        {
            var message = initial.Clone(); message.Committed = new StateCommitted {
                StateId = initial.Baseline.StateId, StateSha256 = initial.Baseline.StateSha256 };
            Call("Handle", Session, message, Stopwatch.GetTimestamp());
            Check((bool)Field(Session, "HasCommittedBaseline"), "actor rejected actual initial scene commit");
        }
        public async ValueTask DisposeAsync()
        {
            var stopping = Actor.DisposeAsync().AsTask(); Peer.Release.Set();
            try { await stopping.WaitAsync(TimeSpan.FromSeconds(5)); await attachment.WaitAsync(TimeSpan.FromSeconds(5)); }
            finally { Peer.Dispose(); logs.Dispose(); }
        }
    }

    private sealed class BarrierPeer(bool latest, bool owned, int maxPayload) : IRoomPeer, IDisposable
    {
        private int blocked;
        public readonly ConcurrentQueue<Envelope> History = new();
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim Release = new();
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public bool RejectNextChunk;
        public int LatestCalls;
        public int MaxPayloadBytes => maxPayload;
        public int MaxLatestPayloadBytes => maxPayload;
        public bool SupportsLatestState => latest;
        public bool SupportsCompactDeltas => true;
        public bool SupportsIndependentControls => true;
        public bool SupportsOwnedPrediction => owned;
        public bool SupportsActionBirths => owned;
        public bool Send(byte[] bytes)
        {
            var message = Envelope.Parser.ParseFrom(bytes); History.Enqueue(message);
            if ((message.Baseline is not null || message.BaselineBegin is not null) &&
                Interlocked.CompareExchange(ref blocked, 1, 0) == 0)
            {
                Entered.TrySetResult(); Check(Release.Wait(TimeSpan.FromSeconds(30)), "actor barrier release timed out");
            }
            if (RejectNextChunk && message.BaselineChunk is not null) { RejectNextChunk = false; return false; }
            return !Lifetime.IsCancellationRequested;
        }
        public bool SendLatest(byte[] bytes) { LatestCalls++; return Send(bytes); }
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
        public void Dispose() { Release.Set(); Release.Dispose(); Lifetime.Dispose(); }
    }
}
