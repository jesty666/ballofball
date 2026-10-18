using System.Diagnostics;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;

namespace Ball.Soak;

internal sealed class SoakParticipant : IDisposable
{
    private readonly PrivateHost host;
    private readonly RoomSpec spec;
    private readonly Evidence evidence;
    private readonly bool dense;
    private readonly SoakConfiguration configuration;
    private readonly Func<double> clock;
    private readonly CancellationToken cancellation;
    private readonly Queue<(uint Sequence, bool Stop, double SubmittedAt)> controlKinds = new();
    private Task? connecting;
    private CancellationTokenSource? connectTimeout;
    private uint previousGeneration, previousAction, lastActionResult, lastControlResult;
    private double connectionDeadline, nextInput, lastStopProcessed, recoveryStarted, stallStarted, stallUntil;
    private uint stallTick, stallBaseline;
    private uint observedAuthorityTick, reconnectAuthorityTick;
    private long authorityObservation, recoveryCheckedObservation, stallCheckedObservation;
    private double authorityReceivedAt, reconnectFreshnessAfter;
    private bool disposed, recovering, awaitingFreshness, longStall, completedInitialJoin, initialDenseSplit;
    private string? recoveryStage;
    private int actionOpportunity = -1;
    private double finalStopAfter = double.PositiveInfinity;
    public uint FinalStopSequence { get; private set; }
    private long lastReceived, lastSent, lastProbeCount;
    public readonly int Slot;
    public RoomConnection Connection { get; private set; } = new();
    public readonly SoakStatistics Statistics = new();
    public SoakStatistics Window { get; private set; } = new();
    public bool Connected => !disposed && Connection.IsConnected;
    public bool Ready => !disposed && completedInitialJoin && Connection.Scene.Ready && connecting is null && !recovering && !Stalled && !awaitingFreshness;
    public bool Reconnecting => recovering;
    public bool Stalled => clock() < stallUntil;
    public bool HasPlannedRecovery => recovering || awaitingFreshness || Stalled;
    public bool Joined => completedInitialJoin;
    public bool Failed { get; private set; }
    public long SessionOrdinal { get; private set; }
    public double LastRecoveryDuration { get; private set; }

    public SoakParticipant(int slot, PrivateHost host, RoomSpec spec, Evidence evidence, SoakConfiguration configuration,
        Func<double> clock, CancellationToken cancellation)
    { Slot = slot; this.host = host; this.spec = spec; this.evidence = evidence; this.configuration = configuration;
        dense = configuration.Dense; this.clock = clock; this.cancellation = cancellation; }

    public void StartConnection()
    {
        AccountPayload(); Connection.Dispose();
        Connection = new RoomConnection { IndependentControls = true, CompactDeltas = true, TimedDatagrams = true,
            OwnedPrediction = configuration.NormalPayload, ActionBirths = configuration.NormalPayload,
            PackedOwnedPhysics = configuration.RequestOwnedPacking };
        previousAction = lastActionResult = lastControlResult = 0; controlKinds.Clear(); lastReceived = lastSent = lastProbeCount = 0;
        SessionOrdinal++;
        Connection.InputSubmitted += frame => {
            if (frame.InputSeq != previousAction + 1 || frame.InputSeq != frame.SplitActionSeq) Fail("split_submission_sequence");
            previousAction = frame.InputSeq;
            Statistics.SplitSubmitted++; Window.SplitSubmitted++;
            evidence.Event("split_submitted", new { slot = Slot, session = SessionOrdinal, inputSeq = frame.InputSeq, splitSeq = frame.SplitActionSeq });
        };
        Connection.InputProcessed += result => {
            if (result.InputSeq != lastActionResult + 1 || result.InputSeq != result.SplitActionSeq) Fail("split_result_sequence");
            lastActionResult = result.InputSeq;
            if (result.Result == "processed") {
                Statistics.SplitProcessed++; Window.SplitProcessed++;
                Statistics.SplitTiming.Observe(Connection.LastInputResultLatencyMillis * 1000);
                Window.SplitTiming.Observe(Connection.LastInputResultLatencyMillis * 1000);
            } else { Statistics.SplitRejected++; Window.SplitRejected++; Fail("split_rejected:" + result.Result); }
            evidence.Event("split_processed", new { slot = Slot, session = SessionOrdinal, sequence = result.InputSeq,
                result = result.Result, appliedTick = result.AppliedTick });
        };
        Connection.ControlSubmitted += frame => {
            Statistics.ControlSubmitted++; Window.ControlSubmitted++;
            if (frame.CameraView != null) { Statistics.CameraControls++; Window.CameraControls++; }
            bool stop = frame.Steering == SteeringIntent.Stop && !frame.FeedHeld;
            controlKinds.Enqueue((frame.ControlSeq, stop, clock())); while (controlKinds.Count > 128) controlKinds.Dequeue();
            if (stop) {
                Statistics.StopSubmitted++; Window.StopSubmitted++;
                if (clock() >= finalStopAfter && FinalStopSequence == 0)
                    evidence.Event("final_stop_submitted", new { slot = Slot, session = SessionOrdinal, controlSequence = frame.ControlSeq });
            }
            if (frame.FeedHeld) { Statistics.FeedSubmitted++; Window.FeedSubmitted++; }
        };
        Connection.ControlProcessed += result => {
            if (result.ControlSeq <= lastControlResult) Fail("control_result_sequence");
            lastControlResult = result.ControlSeq;
            bool stop = false; double submittedAt = -1;
            while (controlKinds.TryPeek(out var value) && value.Sequence <= result.ControlSeq) {
                controlKinds.Dequeue(); if (value.Sequence == result.ControlSeq) { stop = value.Stop; submittedAt = value.SubmittedAt; }
            }
            if (result.Result != "processed") { Statistics.ControlRejected++; Window.ControlRejected++; Fail("control_rejected:" + result.Result); return; }
            Statistics.ControlProcessed++; Window.ControlProcessed++;
            if (stop) {
                lastStopProcessed = clock(); Statistics.StopProcessed++; Window.StopProcessed++;
                if (submittedAt >= finalStopAfter && FinalStopSequence == 0) {
                    FinalStopSequence = result.ControlSeq;
                    evidence.Event("final_stop_processed", new { slot = Slot, session = SessionOrdinal, controlSequence = FinalStopSequence,
                        appliedTick = result.AppliedTick, result = result.Result });
                }
            }
            if (!Connection.LastControlTimingAvailable) { Statistics.MissingControlTimings++; Window.MissingControlTimings++; return; }
            RecordControlTiming(Statistics); RecordControlTiming(Window);
        };
        Connection.ProtocolError += code => Fail("protocol:" + code);
        connectTimeout?.Dispose(); connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        connectTimeout.CancelAfter(TimeSpan.FromSeconds(10)); connectionDeadline = clock() + 12;
        connecting = Connection.ConnectAsync($"udp://127.0.0.1:{host.UdpPort}", host.Ticket(spec, Slot), spec.RoomId, spec.RoomGeneration, connectTimeout.Token);
    }

    public void Pump(uint authorityTick)
    {
        if (Failed) return;
        double now = clock();
        if (Stalled) return;
        if (recovering && now - recoveryStarted > 5) { Fail("reconnect_over_5_seconds"); return; }
        if (awaitingFreshness && now - stallUntil > 5) { Fail("stall_freshness_timeout"); return; }
        if (connecting is { IsCompleted: true }) {
            try { connecting.GetAwaiter().GetResult(); connecting = null; connectTimeout?.Dispose(); connectTimeout = null; }
            catch (Exception error) { Fail("connect:" + error.GetType().Name); return; }
        }
        if ((!completedInitialJoin || recoveryStage == "connecting") && !Connection.Scene.Ready && now > connectionDeadline)
        { Fail("baseline_timeout"); return; }
        Connection.Pump(); AccountPayload();
        if (Connection.Failure is not null) { Fail("connection:" + Connection.Failure); return; }
        if (!Connection.Scene.Ready || connecting is not null) return;
        if (!Connection.UsesUdp || !Connection.IndependentControlsEnabled) { Fail("production_udp_control_negotiation"); return; }
        if (configuration.NormalPayload && (!Connection.OwnedPredictionEnabled || !Connection.ActionBirthsEnabled ||
            Connection.Scene.OwnedState == null || !Connection.Scene.ActionBirthsEnabled))
        { Fail("normal_owned_action_payload_negotiation"); return; }
        if ((configuration.NormalPayload && configuration.OwnedPacking == "on" && !Connection.PackedOwnedPhysicsEnabled) ||
            (!configuration.RequestOwnedPacking && Connection.PackedOwnedPhysicsEnabled) ||
            Connection.PackedOwnedPhysicsEnabled != Connection.Scene.PackedOwnedPhysicsEnabled)
        { Fail("owned_physics_packing_negotiation"); return; }
        if (!completedInitialJoin || recoveryStage == "connecting") {
            if (previousGeneration != 0 && Connection.Scene.SessionGeneration <= previousGeneration) { Fail("reconnect_generation"); return; }
            if (Connection.LastSubmittedInputSequence != 0 || Connection.LastAcknowledgedInputSequence != 0) { Fail("fresh_session_replayed_split"); return; }
            completedInitialJoin = true;
            if (recoveryStage == "connecting") {
                recoveryStage = "freshness"; reconnectFreshnessAfter = now;
                recoveryCheckedObservation = authorityObservation;
            }
        }
        if (recovering && recoveryStage == "draining") {
            if (now - recoveryStarted > 10) { Fail("reconnect_drain_timeout"); return; }
            if (lastStopProcessed >= recoveryStarted && Connection.InFlightInputCount == 0 && Connection.PendingSplitActionCount == 0 && previousAction == lastActionResult) {
                previousGeneration = Connection.Scene.SessionGeneration; recoveryStage = "connecting"; StartConnection(); return;
            }
        }
        if (recovering && recoveryStage == "freshness" && authorityObservation > recoveryCheckedObservation &&
            authorityReceivedAt >= reconnectFreshnessAfter)
        {
            recoveryCheckedObservation = authorityObservation;
            if (observedAuthorityTick > reconnectAuthorityTick && !Connection.Resynchronizing && ObservedLag() <= 8)
            {
                recovering = false; recoveryStage = null; LastRecoveryDuration = now - recoveryStarted;
                Statistics.Recoveries++; Window.Recoveries++;
                evidence.Event("reconnect_complete", new { slot = Slot, oldGeneration = previousGeneration,
                    newGeneration = Connection.Scene.SessionGeneration, seconds = LastRecoveryDuration, sinceRecoveryStartSeconds = LastRecoveryDuration,
                    serverSampleTick = observedAuthorityTick, serverSampleReceivedAtSeconds = authorityReceivedAt,
                    serverSampleOrdinal = authorityObservation, sceneTick = Connection.Scene.ServerTick, observedLagTicks = ObservedLag(), session = SessionOrdinal });
            }
        }
        if (awaitingFreshness && now >= stallUntil) {
            if (authorityObservation > stallCheckedObservation && authorityReceivedAt >= stallUntil)
            {
                stallCheckedObservation = authorityObservation;
                if (observedAuthorityTick > stallTick && !Connection.Resynchronizing && ObservedLag() <= 8 &&
                    (!longStall || Connection.Scene.BaselineId > stallBaseline)) {
                    awaitingFreshness = false;
                    evidence.Event("stall_recovered", new { slot = Slot, longStall, seconds = now - stallUntil,
                        sinceRecoveryStartSeconds = now - stallUntil, serverSampleTick = observedAuthorityTick,
                        serverSampleReceivedAtSeconds = authorityReceivedAt, serverSampleOrdinal = authorityObservation,
                        sceneTick = Connection.Scene.ServerTick, observedLagTicks = ObservedLag(),
                        baselineBefore = stallBaseline, baselineAfter = Connection.Scene.BaselineId });
                }
            }
        }
        if (Connection.RoundTripSampleCount != lastProbeCount && Connection.HasRoundTripSample) {
            lastProbeCount = Connection.RoundTripSampleCount;
            Statistics.RoomRoundTrip.Observe(Connection.RoundTripMillis * 1000); Window.RoomRoundTrip.Observe(Connection.RoundTripMillis * 1000);
        }
    }

    public void Drive(double seconds, bool stopAll = false)
    {
        if (Failed || Stalled || connecting is not null || !Connection.Scene.Ready || clock() < nextInput) return;
        nextInput = clock() + .04;
        double cycle = seconds % 12;
        bool stop = stopAll || recovering || cycle >= 4 && cycle < 4.2;
        int quarter = (int)(seconds / 3) % 4;
        V2 direction = stop ? new V2() : quarter switch { 0 => new V2(1, 0), 1 => new V2(0, 1), 2 => new V2(-1, 0), _ => new V2(0, -1) };
        bool feed = configuration.MixedActions && !stop && (cycle >= 2 && cycle < 2.5 || cycle >= 8 && cycle < 8.5);
        bool split = false;
        if (!stop && seconds >= 0) {
            if (dense && !initialDenseSplit && seconds >= .6) { split = true; initialDenseSplit = true; }
            else if (configuration.MixedActions && (!dense || initialDenseSplit && seconds >= 3)) {
                int opportunity = (int)Math.Floor((seconds + (dense ? 1 : 5)) / 6);
                if (opportunity > actionOpportunity) { split = opportunity > 0; actionOpportunity = opportunity; }
            }
        }
        if (split) { Statistics.SplitRequested++; Window.SplitRequested++; }
        if (configuration.NormalPayload) ReportSteadyCamera();
        Connection.Submit(new PlayerCommand { Direction = direction, Split = split, SplitRatio = .5f, Feed = feed,
            CenteredFeed = stop, TargetRelativeFeed = true });
    }

    // Canonical-body steady-state projection of WorldRenderer's bounds and
    // zoom formula. It carries normal AOI metadata, not a simulated Unity render
    // loop, smoothed radius, camera easing or actual device aspect discovery.
    private void ReportSteadyCamera()
    {
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        foreach (var body in Connection.Scene.Bodies)
            if (body.Active && body.Owner == Slot) {
                float radius = (int)(MathF.Sqrt(body.Mass * .165f + .6f) * 50f) * .01f;
                minX = Math.Min(minX, body.Position.X - radius); minY = Math.Min(minY, body.Position.Y - radius);
                maxX = Math.Max(maxX, body.Position.X + radius); maxY = Math.Max(maxY, body.Position.Y + radius);
            }
        if (!float.IsFinite(minX)) return;
        float aspect = configuration.CameraAspect;
        float extent = Math.Max((maxY - minY) * .5f, (maxX - minX) * .5f / aspect);
        float halfY = Math.Max(16, Math.Min(extent * Math.Max(8 / MathF.Sqrt(Math.Max(extent, .0001f)), 1.5f), 100));
        halfY = Math.Max(halfY, extent);
        float x = (minX + maxX) * .5f, y = (minY + maxY) * .5f;
        Connection.SetCameraView(x - halfY * aspect, y - halfY, x + halfY * aspect, y + halfY);
    }
    private void RecordControlTiming(SoakStatistics target)
    {
        target.ControlTiming.Observe(Connection.LastControlResultLatencyMillis * 1000);
        target.ControlSendQueue.Observe(Connection.LastControlSendQueueMillis * 1000);
        target.ControlReceiveQueue.Observe(Connection.LastControlReceiveQueueMillis * 1000);
        target.ControlAuthority.Observe(Connection.LastControlQueueMillis * 1000);
        target.ControlMailbox.Observe(Connection.LastControlMailboxMillis * 1000);
    }
    public void BeginFinalStop()
    {
        finalStopAfter = clock(); FinalStopSequence = 0; nextInput = 0;
        evidence.Event("final_stop_begin", new { slot = Slot, session = SessionOrdinal,
            afterControlSequence = Connection.LastSubmittedControlSequence });
    }
    public void BeginReconnect()
    {
        if (Failed || HasPlannedRecovery || !Ready) return;
        recovering = true; recoveryStage = "draining"; recoveryStarted = clock(); nextInput = 0;
        reconnectAuthorityTick = observedAuthorityTick; recoveryCheckedObservation = authorityObservation;
        evidence.Event("reconnect_begin", new { slot = Slot, generation = Connection.Scene.SessionGeneration });
    }
    public void BeginStall(double seconds)
    {
        if (Failed || HasPlannedRecovery || !Ready) return;
        stallStarted = clock(); stallUntil = stallStarted + seconds; stallTick = Connection.Scene.ServerTick;
        stallCheckedObservation = authorityObservation;
        stallBaseline = Connection.Scene.BaselineId; longStall = seconds >= 3; awaitingFreshness = true;
        if (longStall) { Statistics.LongStalls++; Window.LongStalls++; } else { Statistics.ShortStalls++; Window.ShortStalls++; }
        evidence.Event("stall_begin", new { slot = Slot, durationSeconds = seconds, baseline = stallBaseline, tick = stallTick,
            scope = "This client pauses both Pump and Submit; background socket continues; other clients keep running" });
    }
    private void AccountPayload()
    {
        long received = Connection.ReceivedBytes, sent = Connection.SentBytes;
        long receivedDelta = Math.Max(0, received - lastReceived), sentDelta = Math.Max(0, sent - lastSent);
        Statistics.PayloadReceivedBytes += receivedDelta; Window.PayloadReceivedBytes += receivedDelta;
        Statistics.PayloadSentBytes += sentDelta; Window.PayloadSentBytes += sentDelta;
        lastReceived = received; lastSent = sent;
    }
    // Called only for a newly completed private-host runtime HTTP response,
    // never for repeated 5ms Pump calls or a reused phase-boundary snapshot.
    public void ObserveAuthority(uint tick)
    { observedAuthorityTick = tick; authorityReceivedAt = clock(); authorityObservation++; }
    private uint ObservedLag() => observedAuthorityTick >= Connection.Scene.ServerTick ? observedAuthorityTick - Connection.Scene.ServerTick : 0;
    private void Fail(string reason)
    { if (Failed) return; Failed = true; evidence.Fail("slot=" + Slot + " " + reason); }
    public object Sample(uint authorityTick)
    {
        var scene = Connection.Scene;
        if (scene.Ready && authorityTick >= scene.ServerTick) {
            Statistics.Freshness.Observe(authorityTick - scene.ServerTick); Window.Freshness.Observe(authorityTick - scene.ServerTick);
        }
        int bodies = 0, food = 0, feed = 0, viruses = 0, owned = 0;
        if (scene.Ready) {
            foreach (var body in scene.Bodies) if (body.Active) { bodies++; if (body.Owner == Slot) owned++; }
            for (int index = 0; index < scene.Pellets.Length; index++) if (scene.Pellets[index].Active) { if (index < scene.Config.FoodCount) food++; else feed++; }
            foreach (bool active in scene.VirusActive) if (active) viruses++;
        }
        return new { slot = Slot, session = SessionOrdinal, sessionGeneration = scene.SessionGeneration,
            mode = scene.Config?.Mode.ToString().ToLowerInvariant(), playersCount = scene.Config?.Players ?? 0,
            ownTeam = scene.Config == null ? 0 : scene.Config.ExternalTeamId(Slot),
            ready = Ready, connected = Connected, reconnecting = Reconnecting, stalled = Stalled,
            plannedRecovery = HasPlannedRecovery, baseline = scene.BaselineId, state = scene.StateId, tick = scene.ServerTick,
            lagTicks = authorityTick >= scene.ServerTick ? authorityTick - scene.ServerTick : 0,
            view = new { bodies, food, feed, viruses, total = bodies + food + feed + viruses, ownedBodies = owned },
            inFlightSplits = Connection.InFlightInputCount, pendingSplits = Connection.PendingSplitActionCount,
            lastSubmittedControlSequence = Connection.LastSubmittedControlSequence, lastAcknowledgedControlSequence = Connection.LastAcknowledgedControlSequence,
            lastSubmittedSplitSequence = Connection.LastSubmittedInputSequence, lastAcknowledgedSplitSequence = Connection.LastAcknowledgedInputSequence,
            controlSubmitted = Statistics.ControlSubmitted, controlProcessed = Statistics.ControlProcessed, controlRejected = Statistics.ControlRejected,
            splitRequested = Statistics.SplitRequested, splitSubmitted = Statistics.SplitSubmitted, splitProcessed = Statistics.SplitProcessed, splitRejected = Statistics.SplitRejected,
            stopSubmitted = Statistics.StopSubmitted, stopProcessed = Statistics.StopProcessed, feedSubmitted = Statistics.FeedSubmitted,
            payloadReceivedBytes = Statistics.PayloadReceivedBytes, payloadSentBytes = Statistics.PayloadSentBytes,
            cameraControls = Statistics.CameraControls, independentControls = Connection.IndependentControlsEnabled,
            ownedPrediction = Connection.OwnedPredictionEnabled, actionBirths = Connection.ActionBirthsEnabled,
            packedOwnedPhysicsRequested = configuration.RequestOwnedPacking,
            packedOwnedPhysics = Connection.PackedOwnedPhysicsEnabled,
            packedOwnedPhysicsScene = scene.PackedOwnedPhysicsEnabled,
            ownedPhysicsPresent = scene.OwnedState != null, actionJournalPresent = scene.ActionBirthsEnabled,
            finalStopSequence = FinalStopSequence, failure = Failed };
    }
    public object CloseWindow() { var snapshot = Window.Snapshot(); Window = new SoakStatistics(); return new { slot = Slot, metrics = snapshot }; }
    public void Dispose() { disposed = true; AccountPayload(); connectTimeout?.Cancel(); connectTimeout?.Dispose(); Connection.Dispose(); }
}
