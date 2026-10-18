using System.Collections.Concurrent;
using System.Diagnostics;
using Ball.Domain;
using Ball.Network.V1;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

// A real RoomActor selects/coalesces/leases inputs. This fixture only observes
// the opt-in audit and public peer results; it never steps a second authority.
public static class RoomConfirmedReplayChecks
{
    public static async Task Run()
    {
        CheckAuditRotationAndFailure();
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        using var audit = new RoomReplayAudit(maxFrames: 256);
        using var peer = new ReplayPeer();
        await using var actor = new RoomActor(new RoomSpec("CONFIRMED-ACTOR", "CONFIRMED-ACTOR", 1, "free", 3, 16, 4000,
            [new MemberSpec("confirmed-human", 0, "Replay")], false, 4242), logs.CreateLogger("confirmed-actor"), replayAudit: audit);
        peer.Actor = actor;
        Check(await actor.AttachAsync(peer, new AdmissionClaims(actor.Spec.RoomId, actor.Spec.RoomGeneration, "confirmed-human", 0, "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, "confirmed-replay-ticket"), CancellationToken.None), "Actor attach failed");
        var baseline = await peer.WaitFor(value => value.Baseline is not null);
        Envelope Wrap() => new() { ProtocolVersion = 1, RoomId = actor.Spec.RoomId, RoomGeneration = actor.Spec.RoomGeneration,
            SessionGeneration = baseline.SessionGeneration, SubscriptionGeneration = baseline.SubscriptionGeneration, BaselineId = baseline.BaselineId };
        await Until(() => actor.CurrentTick > baseline.ServerTick + 1, "baseline commit");
        var move = Wrap(); move.Control = new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection, DirectionX = 32767, FeedHeld = true };
        Check(actor.Receive(peer.Id, move), "Initial latest control was not received");
        var movementResult = await peer.WaitFor(value => value.ControlResult?.ControlSeq == 1);
        Check(movementResult.ControlResult.Result == "processed", "Initial movement was not selected");
        var movementFrame = FindFrame(audit, (int)movementResult.ControlResult.AppliedTick);
        Check(movementFrame.Command(0).Direction.X == 1 && movementFrame.Command(0).Feed && movementFrame.HumanControlled(0), "Audit did not record actual held movement/feed");
        Check(movementFrame.InputIdentity(0).ControlSequence == 1 && movementFrame.InputIdentity(0).SessionGeneration == baseline.SessionGeneration,
            "Actual selected movement identity was lost");
        for (uint sequence = 2; sequence <= 2000; sequence++)
        {
            var stop = Wrap(); stop.Control = new ControlFrame { ControlSeq = sequence, Steering = SteeringIntent.Stop };
            Check(actor.Receive(peer.Id, stop), "Coalesced stop was not received");
        }
        var split = Wrap(); split.Split = new SplitFrame { ActionSeq = 1, DirectionY = 32767 };
        Check(actor.Receive(peer.Id, split), "Reliable split was not received");
        var stopped = await peer.WaitFor(value => value.ControlResult?.ControlSeq == 2000);
        var applied = await peer.WaitFor(value => value.InputResult?.InputSeq == 1);
        Check(stopped.ControlResult.Result == "processed" && applied.InputResult.Result == "processed", "Actual coalesced stop/split failed");
        var splitFrame = FindFrame(audit, (int)applied.InputResult.AppliedTick);
        var selected = splitFrame.Command(0);
        Check(selected.Split && selected.HasSplitDirection && selected.SplitDirection.Y == 1 && selected.Direction.LengthSquared == 0 && !selected.Feed,
            "Ingress action revived released movement/feed in recorded selected frame");
        Check(splitFrame.InputIdentity(0).ActionSequence == 1 && splitFrame.InputIdentity(0).ControlSequence == 2000,
            "Selected action and held control identities were not recorded together");
        Check(actor.Receive(peer.Id, split.Clone()), "Repeated split was not received");
        var repeated = await peer.WaitFor(value => value.InputResult?.InputSeq == 1);
        Check(repeated.InputResult.Equals(applied.InputResult), "Duplicate action changed its authority result");

        // Start a fresh held control, then keep the connection alive without
        // refreshing its independent control lease. A fresh split still runs.
        var held = Wrap(); held.Control = new ControlFrame { ControlSeq = 2001, Steering = SteeringIntent.SetDirection, DirectionX = 32767, FeedHeld = true };
        Check(actor.Receive(peer.Id, held), "Held control was not received");
        await peer.WaitFor(value => value.ControlResult?.ControlSeq == 2001);
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 3.15)
        {
            var heartbeat = Wrap(); heartbeat.Heartbeat = new Heartbeat { ProbeId = 7 };
            Check(actor.Receive(peer.Id, heartbeat), "Keep-alive was not received");
            await Task.Delay(75);
        }
        var leaseAction = Wrap(); leaseAction.Split = new SplitFrame { ActionSeq = 2, DirectionX = -32767 };
        Check(actor.Receive(peer.Id, leaseAction), "Post-lease fresh action was not received");
        var leased = await peer.WaitFor(value => value.InputResult?.InputSeq == 2);
        Check(leased.InputResult.Result == "processed", "Fresh action failed after held lease expiry");
        var leaseFrame = FindFrame(audit, (int)leased.InputResult.AppliedTick);
        Check(leaseFrame.Command(0).Split && leaseFrame.Command(0).Direction.LengthSquared == 0 && !leaseFrame.Command(0).Feed,
            "Audit did not reflect control lease release");
        int retiredAt = actor.CurrentTick;
        Check(await actor.RetireAsync("confirmed-human", CancellationToken.None), "Authority did not retire human");
        await Until(() => actor.CurrentTick >= retiredAt + 8, "retired player AI frames");
        var trace = audit.TraceCapture() ?? throw new InvalidOperationException("Audit trace unavailable: " + audit.Snapshot.Failure);
        var snapshot = audit.Snapshot;
        Check(!snapshot.Failed && snapshot.VerifiedFrames > 80 && snapshot.SourceTick == snapshot.ConfirmedTick,
            "True actor audit did not continuously verify complete physics: " + snapshot.Failure);
        var all = Enumerable.Range(0, trace.FrameCount).Select(trace.Frame).ToArray();
        Check(all.Count(value => value.Command(0).Split && value.InputIdentity(0).ActionSequence == 1) == 1,
            "Duplicate ingress action entered confirmed replay more than once");
        Check(all.Any(value => value.AfterTick > retiredAt && !value.HumanControlled(0)), "Retired human never entered recorded AI mask");
        Check(all.All(value => !value.HumanControlled(1) && !value.HumanControlled(2)), "Bots were not preserved in actual actor trace");
        using var replay = new ConfirmedSimulationReplay(trace.Epoch);
        Check(replay.InstallBaseline(trace.EncodeBaseline()), "Trace baseline did not restore");
        for (int i = 0; i < trace.FrameCount; i++)
            Check(replay.Receive(SimulationFrame.Decode(trace.EncodeFrame(i))).Disposition == SimulationReplayDisposition.Applied, "Captured actor trace failed offline continuous replay");
        Check(replay.ConfirmedTick == trace.ConfirmedTick, "Captured actor trace ACK mismatch");
        byte[] owned = trace.EncodeBaseline(); owned[0] ^= 1;
        Check(SimulationBaseline.Decode(trace.EncodeBaseline()).Tick == trace.BaselineTick, "Trace baseline leaked mutable storage");
        Console.WriteLine($"ROOM_CONFIRMED_REPLAY_CHECKS PASS actual_actor_selected_frames={snapshot.VerifiedFrames} coalesced2000 split_exact_once applied_tick_identity held_lease_release retired_to_AI complete_trace_replay no_client_transport");
    }
    private static void CheckAuditRotationAndFailure()
    {
        var source = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 541, players: 3, foodCount: 16));
        using var audit = new RoomReplayAudit(maxFrames: 2, maxBytes: 8192);
        audit.Attach(source, 45);
        var commands = new PlayerCommand[3];
        for (int i = 0; i < 8; i++) { audit.Begin(commands); source.Step(commands); audit.Complete(); }
        var trace = audit.TraceCapture() ?? throw new InvalidOperationException("Rotating audit trace unavailable");
        Check(!audit.Snapshot.Failed && audit.Snapshot.VerifiedFrames == 8 && trace.FrameCount <= 2 && trace.BaselineTick >= 6,
            "Audit did not rotate a complete bounded trace");
        using var replay = new ConfirmedSimulationReplay(trace.Epoch);
        replay.InstallBaseline(trace.EncodeBaseline());
        for (int i = 0; i < trace.FrameCount; i++)
            Check(replay.Receive(trace.Frame(i)).Disposition == SimulationReplayDisposition.Applied, "Rotated audit trace omitted a prefix");
        Check(replay.ConfirmedTick == 8, "Rotated trace did not end at authority tick");
        source.Config.PlayerIds[0] = 99;
        audit.Begin(commands); // Deliberate invalid audit configuration must not throw into authority.
        source.Step(commands); audit.Complete();
        Check(source.Tick == 9 && audit.Snapshot.Failed && audit.TraceCapture() is null, "Audit failure stopped or retried authoritative stepping");
        Console.WriteLine("ROOM_REPLAY_AUDIT_BOUNDS PASS complete_prefix_rotation diagnostic_failure_isolated no_second_authority_step");
    }
    private static SimulationFrame FindFrame(RoomReplayAudit audit, int tick)
    {
        var trace = audit.TraceCapture() ?? throw new InvalidOperationException("Trace unavailable: " + audit.Snapshot.Failure);
        for (int i = 0; i < trace.FrameCount; i++) { var frame = trace.Frame(i); if (frame.AfterTick == tick) return frame; }
        throw new InvalidOperationException("Selected result tick missing from trace: " + tick);
    }
    private static async Task Until(Func<bool> condition, string context)
    {
        var timer = Stopwatch.StartNew();
        while (!condition()) { Check(timer.Elapsed.TotalSeconds < 4, "Actor replay timed out: " + context); await Task.Delay(2); }
    }
    private static void Check(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
    private sealed class ReplayPeer : IRoomPeer, IDisposable
    {
        private readonly ConcurrentQueue<Envelope> messages = new();
        public RoomActor Actor = null!;
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool SupportsLatestState => false;
        public bool SupportsCompactDeltas => false;
        public bool SupportsIndependentControls => true;
        public string? CloseReason { get; private set; }
        public bool Send(byte[] bytes)
        {
            var message = Envelope.Parser.ParseFrom(bytes);
            messages.Enqueue(message);
            if (message.Baseline is not null || message.Delta is not null)
                Check(Actor.Receive(Id, new Envelope { ProtocolVersion = 1, RoomId = message.RoomId,
                    RoomGeneration = message.RoomGeneration, SessionGeneration = message.SessionGeneration,
                    SubscriptionGeneration = message.SubscriptionGeneration, BaselineId = message.BaselineId,
                    Committed = new StateCommitted { StateId = message.Baseline?.StateId ?? message.Delta.StateId,
                        StateSha256 = message.Baseline?.StateSha256 ?? message.Delta.StateSha256 } }), "Peer commit mailbox full");
            return true;
        }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
        public async Task<Envelope> WaitFor(Func<Envelope, bool> predicate)
        {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed.TotalSeconds < 4)
            {
                while (messages.TryDequeue(out var message)) if (predicate(message)) return message;
                await Task.Delay(2);
            }
            throw new TimeoutException("Actor replay peer response missing: " + CloseReason);
        }
        public void Dispose() { Lifetime.Dispose(); }
    }
}
