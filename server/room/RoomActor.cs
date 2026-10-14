using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading.Channels;
using Ball.Domain;
using Ball.Network.V1;
using Google.Protobuf;

namespace Ball.RoomServer;

public sealed class RoomActor : IAsyncDisposable
{
    private const int MaxBaselineBytes = 2 * 1024 * 1024;
    private const int BaselineChunkBytes = 64 * 1024;
    public const int MaxUncommittedStates = 8;
    public const int MaxLatestUncommittedStates = 64;
    public const int MaxUncommittedDeltaBytes = 1024 * 1024;
    private sealed record PendingView(uint StateId, ViewSnapshot Snapshot, long SentAt, int Bytes);
    private abstract record Work;
    private sealed record Attach(IRoomPeer Peer, AdmissionClaims Claims, TaskCompletionSource<bool> Result) : Work;
    private sealed record Incoming(Guid PeerId, Envelope Message, long EnqueuedAt) : Work;
    private sealed record Detach(Guid PeerId) : Work;
    private sealed record Retire(string AccountId, TaskCompletionSource<bool> Result) : Work;
    private sealed class Session(IRoomPeer peer, AdmissionClaims claims, uint generation, int observed)
    {
        public readonly IRoomPeer Peer = peer;
        public readonly AdmissionClaims Claims = claims;
        public readonly uint Generation = generation;
        public uint Subscription = 1, BaselineId, NextStateId, AcknowledgedStateId, LastInputSeq, LastSplitSeq, AcceptedSplitSeq;
        public int Observed = observed;
        public long LastActivity = Stopwatch.GetTimestamp(), LastBaseline;
        public uint LastHeartbeatTick;
        public readonly Queue<ReceivedInput> Inputs = new();
        public readonly Dictionary<uint, InputResult> Results = new();
        public PlayerCommand HeldCommand;
        public bool Ready, HasCommittedBaseline;
        // A client that sent before its first commit keeps one FIFO result
        // lane for the entire session, including its initial rejections.
        public bool PriorityResultsAllowed = true;
        public ViewSnapshot? Acknowledged, Sent;
        public uint SentStateId;
        public readonly Queue<PendingView> Pending = new();
        public int PendingBytes;
    }

    private readonly Channel<Work> mailbox = Channel.CreateBounded<Work>(new BoundedChannelOptions(256)
        { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
    private readonly Dictionary<Guid, Session> sessions = new();
    private readonly Dictionary<string, uint> generations = new();
    private readonly Dictionary<string, long> usedTickets = new();
    private readonly Dictionary<string, long> disconnected = new();
    private readonly HashSet<string> retired = new();
    private readonly MatchSimulation simulation;
    private readonly PlayerCommand[] commands;
    private readonly List<ReceivedInput> supersededInputs = new(8);
    private readonly List<(Session Session, ReceivedInput Received, string Result)> inputResults = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task loop;
    private readonly ILogger logger;
    private readonly RoomCheckpointStore? checkpointStore;
    private uint baselineCounter;
    private WorldSnapshot? worldSnapshot;
    private int tick, connected;
    private int peakUncommittedStates, peakUncommittedBytes;
    private long latestStatesSent, latestStatesRetired;
    private long inputResultsSent, processedInputs, supersededInputCount, rejectedInputs;
    private long splitActions, feedActions;
    private long maxInputMailboxMicros, maxInputQueueMicros, maxInputSimulationMicros;
    private bool ended;
    public RoomSpec Spec { get; }
    public int CurrentTick => Volatile.Read(ref tick);
    public object Status => new { Spec.RoomId, Spec.RoomGeneration, Tick = Volatile.Read(ref tick), Connected = Volatile.Read(ref connected),
        MaxUncommittedStates, MaxLatestUncommittedStates, MaxUncommittedDeltaBytes, PeakUncommittedStates = Volatile.Read(ref peakUncommittedStates),
        PeakUncommittedBytes = Volatile.Read(ref peakUncommittedBytes), LatestStatesSent = Interlocked.Read(ref latestStatesSent),
        LatestStatesRetired = Interlocked.Read(ref latestStatesRetired),
        InputResultsSent = Interlocked.Read(ref inputResultsSent), ProcessedInputs = Interlocked.Read(ref processedInputs),
        SupersededInputs = Interlocked.Read(ref supersededInputCount), RejectedInputs = Interlocked.Read(ref rejectedInputs),
        SplitActions = Interlocked.Read(ref splitActions), FeedActions = Interlocked.Read(ref feedActions),
        MaxInputMailboxMicros = Interlocked.Read(ref maxInputMailboxMicros), MaxInputQueueMicros = Interlocked.Read(ref maxInputQueueMicros),
        MaxInputSimulationMicros = Interlocked.Read(ref maxInputSimulationMicros) };
    public static bool DeltaRequiresBaseline(Envelope envelope) => envelope.CalculateSize() > Peer.MaxEnvelopeBytes;

    public RoomActor(RoomSpec spec, ILogger logger, RoomCheckpointStore? checkpointStore = null,
        MatchSimulationCheckpoint? checkpoint = null)
    {
        Spec = spec; this.logger = logger; this.checkpointStore = checkpointStore;
        if (string.IsNullOrWhiteSpace(spec.RequestId) || spec.RequestId.Length > 128 ||
            string.IsNullOrWhiteSpace(spec.RoomId) || spec.RoomId.Length > 64 || spec.RoomGeneration == 0 ||
            spec.Mode is not ("free" or "teams") || spec.Members is null || spec.Members.Length > spec.Players ||
            spec.Members.Any(member => string.IsNullOrWhiteSpace(member.AccountId) || member.AccountId.Length > 128 ||
                string.IsNullOrWhiteSpace(member.Nickname) || member.Nickname.Length > 32 || member.PlayerSlot < 0 || member.PlayerSlot >= spec.Players) ||
            spec.Members.Select(member => member.AccountId).Distinct().Count() != spec.Members.Length ||
            spec.Members.Select(member => member.PlayerSlot).Distinct().Count() != spec.Members.Length ||
            !float.IsFinite(spec.PlayerStartMass)) throw new ArgumentException("Invalid room specification");
        simulation = new MatchSimulation(new MatchConfig(spec.Mode == "teams" ? GameMode.Teams : GameMode.Free,
            seed: spec.Seed, players: spec.Players, foodCount: spec.FoodCount, playerStartMass: spec.PlayerStartMass, uniformStartMass: true));
        for (int slot = 0; slot < spec.Players; slot++) simulation.SetHumanControlled(slot, false);
        foreach (var member in spec.Members) simulation.SetHumanControlled(member.PlayerSlot, true);
        commands = new PlayerCommand[spec.Players];
        if (checkpoint is not null)
        {
            simulation.RestoreCheckpoint(checkpoint);
            ended = simulation.Phase == MatchPhase.Finished;
            tick = simulation.Tick;
        }
        loop = RunAsync();
    }

    public async Task<bool> AttachAsync(IRoomPeer peer, AdmissionClaims claims, CancellationToken cancellation)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await mailbox.Writer.WriteAsync(new Attach(peer, claims, result), cancellation);
        return await result.Task.WaitAsync(cancellation);
    }

    public bool Receive(Guid peerId, Envelope message) => mailbox.Writer.TryWrite(new Incoming(peerId, message, Stopwatch.GetTimestamp()));
    public void Leave(Guid peerId) => mailbox.Writer.TryWrite(new Detach(peerId));
    public async Task<bool> RetireAsync(string accountId, CancellationToken cancellation)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await mailbox.Writer.WriteAsync(new Retire(accountId, result), cancellation);
        return await result.Task.WaitAsync(cancellation);
    }

    private async Task RunAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(40));
            while (await timer.WaitForNextTickAsync(lifetime.Token))
            {
                // Work is bounded even when producers keep refilling the mailbox.
                int workBudget = 256;
                while (workBudget-- > 0 && mailbox.Reader.TryRead(out var work))
                {
                    switch (work)
                    {
                        case Attach attach: AttachNow(attach); break;
                        case Incoming incoming:
                            if (sessions.TryGetValue(incoming.PeerId, out var session)) Handle(session, incoming.Message, incoming.EnqueuedAt);
                            break;
                        case Detach detach: Remove(detach.PeerId); break;
                        case Retire retire:
                            var member = Spec.Members.FirstOrDefault(item => item.AccountId == retire.AccountId);
                            if (member is null) { retire.Result.TrySetResult(false); break; }
                            retired.Add(retire.AccountId); simulation.SetHumanControlled(member.PlayerSlot, false);
                            foreach (var peerId in sessions.Where(pair => pair.Value.Claims.AccountId == retire.AccountId).Select(pair => pair.Key).ToArray())
                                Remove(peerId);
                            retire.Result.TrySetResult(true); break;
                    }
                }
                foreach (var session in sessions.Values.ToArray()) if (session.Peer.Lifetime.IsCancellationRequested) Remove(session.Peer.Id);
                Step();
                if (checkpointStore is not null && (simulation.Tick % 25 == 0 || simulation.Phase == MatchPhase.Finished))
                    checkpointStore.Enqueue(Spec, simulation.CaptureCheckpoint());
                foreach (var session in sessions.Values.ToArray()) Publish(session);
                if (simulation.Phase == MatchPhase.Finished && !ended)
                {
                    ended = true;
                    foreach (var session in sessions.Values) Send(session, Make(session, envelope => envelope.Ended = new RoomEnded { Reason = "duration" }));
                }
                Volatile.Write(ref tick, simulation.Tick); Volatile.Write(ref connected, sessions.Count);
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                foreach (var ticket in usedTickets.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray()) usedTickets.Remove(ticket);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogError(error, "Room actor stopped: {RoomId}", Spec.RoomId);
        }
        finally
        {
            mailbox.Writer.TryComplete();
            while (mailbox.Reader.TryRead(out var remaining))
            {
                if (remaining is Attach attach) attach.Result.TrySetResult(false);
                if (remaining is Retire retire) retire.Result.TrySetResult(false);
            }
            foreach (var session in sessions.Values) session.Peer.Stop("room_stopped");
        }
    }

    private static double Age(long stamp) => Stopwatch.GetElapsedTime(stamp).TotalSeconds;

    private WorldSnapshot CurrentWorldSnapshot()
    {
        if (worldSnapshot is null || worldSnapshot.Tick != (uint)simulation.Tick)
            worldSnapshot = SceneReplication.CaptureWorld(simulation, Spec);
        return worldSnapshot;
    }

    private void AttachNow(Attach request)
    {
        var claims = request.Claims;
        bool member = Spec.Members.Any(item => item.AccountId == claims.AccountId && item.PlayerSlot == claims.PlayerSlot);
        bool expiredSeat = disconnected.TryGetValue(claims.AccountId, out var since) && Age(since) > 30;
        if (request.Peer.Lifetime.IsCancellationRequested || ended ||
            claims.RoomId != Spec.RoomId || claims.RoomGeneration != Spec.RoomGeneration ||
            claims.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() || usedTickets.ContainsKey(claims.TicketId) ||
            (claims.Role == "player" && (!member || expiredSeat || retired.Contains(claims.AccountId))) ||
            (claims.Role == "watch" && (!Spec.AllowSpectators || claims.PlayerSlot != -1)) ||
            usedTickets.Count >= 4096 || generations.Count >= 256)
        { request.Result.TrySetResult(false); return; }
        var existing = sessions.Values.FirstOrDefault(session => session.Claims.AccountId == claims.AccountId);
        int watchers = sessions.Values.Count(session => session.Claims.Role == "watch");
        if ((existing is null && sessions.Count >= Spec.Players + 16) ||
            (claims.Role == "watch" && watchers >= 16 && existing?.Claims.Role != "watch"))
        { request.Result.TrySetResult(false); return; }
        if (existing is not null) { existing.Peer.Stop("replaced_session"); Remove(existing.Peer.Id); }
        usedTickets.Add(claims.TicketId, claims.ExpiresAt);
        uint generation = generations.GetValueOrDefault(claims.AccountId) + 1;
        generations[claims.AccountId] = generation; disconnected.Remove(claims.AccountId);
        var attached = new Session(request.Peer, claims, generation, claims.Role == "player" ? claims.PlayerSlot : 0);
        sessions.Add(request.Peer.Id, attached);
        BeginBaseline(attached); request.Result.TrySetResult(true);
    }

    private void Remove(Guid peerId)
    {
        if (!sessions.Remove(peerId, out var session)) return;
        if (session.Claims.Role == "player") disconnected[session.Claims.AccountId] = Stopwatch.GetTimestamp();
        session.Peer.Stop("disconnected");
    }

    private Envelope Make(Session session, Action<Envelope> fill)
    {
        var envelope = new Envelope { ProtocolVersion = 1, RoomId = Spec.RoomId, RoomGeneration = Spec.RoomGeneration,
            SessionGeneration = session.Generation, SubscriptionGeneration = session.Subscription,
            BaselineId = session.BaselineId, ServerTick = (uint)simulation.Tick };
        fill(envelope); return envelope;
    }

    private void Send(Session session, Envelope envelope, bool priority = false)
    {
        var bytes = envelope.ToByteArray();
        if (bytes.Length > session.Peer.MaxPayloadBytes)
        {
            if (envelope.PayloadCase is Envelope.PayloadOneofCase.Delta or Envelope.PayloadOneofCase.Baseline)
            { BeginBaseline(session); return; }
            session.Peer.Stop("output_limit"); return;
        }
        if (!(priority ? session.Peer.SendPriority(bytes) : session.Peer.Send(bytes))) session.Peer.Stop("output_limit");
    }

    private void Error(Session session, string code) => Send(session,
        Make(session, envelope => envelope.Error = new ProtocolError { Code = code }));

    private void Handle(Session session, Envelope envelope, long enqueuedAt)
    {
        if (envelope.ProtocolVersion != 1 || envelope.RoomId != Spec.RoomId || envelope.RoomGeneration != Spec.RoomGeneration ||
            envelope.SessionGeneration != session.Generation) { session.Peer.Stop("wrong_session"); return; }
        // Player commands address the authenticated session's seat, not snapshot
        // entities. A replacement baseline must not invalidate in-flight actions.
        if (envelope.PayloadCase == Envelope.PayloadOneofCase.Input && envelope.SubscriptionGeneration == session.Subscription &&
            envelope.BaselineId != 0 && envelope.BaselineId <= session.BaselineId)
        {
            session.LastActivity = Stopwatch.GetTimestamp();
            ReceiveInput(session, envelope.Input, enqueuedAt);
            return;
        }
        // Late packets from the same socket's superseded subscription have no effect.
        if (envelope.SubscriptionGeneration != session.Subscription || envelope.BaselineId != session.BaselineId) return;
        session.LastActivity = Stopwatch.GetTimestamp();
        switch (envelope.PayloadCase)
        {
            case Envelope.PayloadOneofCase.Committed:
                if (envelope.Committed.StateId > 0 && envelope.Committed.StateId <= session.AcknowledgedStateId) return;
                var pending = session.Pending.FirstOrDefault(item => item.StateId == envelope.Committed.StateId);
                if (pending is null)
                {
                    // A delayed commit for an evicted lossy snapshot has no
                    // authority to advance the confirmed base.
                    if (session.Peer.SupportsLatestState && envelope.Committed.StateId <= session.SentStateId) return;
                    Error(session, "unknown_state_ack");
                    return;
                }
                if (!envelope.Committed.StateSha256.Equals(pending.Snapshot.Hash)) { Error(session, "hash_mismatch"); BeginBaseline(session); return; }
                while (session.Pending.TryPeek(out var covered) && covered.StateId <= pending.StateId)
                { session.Pending.Dequeue(); session.PendingBytes -= covered.Bytes; }
                session.Acknowledged = pending.Snapshot;
                session.AcknowledgedStateId = envelope.Committed.StateId;
                session.Ready = session.HasCommittedBaseline = true;
                break;
            case Envelope.PayloadOneofCase.Input:
                ReceiveInput(session, envelope.Input, enqueuedAt); break;
            case Envelope.PayloadOneofCase.Resync:
                if (Age(session.LastBaseline) < .2) { Error(session, "resync_rate"); return; }
                BeginBaseline(session); break;
            case Envelope.PayloadOneofCase.Watch:
                if (session.Claims.Role != "watch") { Error(session, "watch_only"); return; }
                if (envelope.Watch.PlayerSlot >= Spec.Players) { Error(session, "missing_target"); return; }
                if (Age(session.LastBaseline) < .2) { Error(session, "watch_rate"); return; }
                session.Observed = (int)envelope.Watch.PlayerSlot; session.Subscription++;
                BeginBaseline(session); break;
            case Envelope.PayloadOneofCase.Heartbeat:
                if (!envelope.Heartbeat.Reply) Send(session, Make(session, reply => reply.Heartbeat = new Heartbeat
                    { ProbeId = envelope.Heartbeat.ProbeId, Reply = true }));
                break;
            default: Error(session, "unexpected_message"); break;
        }
    }

    private void ReceiveInput(Session session, InputFrame input, long enqueuedAt)
    {
        if (session.Claims.Role != "player") { Error(session, "spectator_input"); return; }
        if (ended) { Error(session, "baseline_not_ready"); return; }
        if (input.InputSeq == 0 || input.InputSeq == uint.MaxValue || input.SplitActionSeq == uint.MaxValue ||
            input.Steering is not (SteeringIntent.Stop or SteeringIntent.SetDirection or SteeringIntent.KeepDirection) ||
            input.DirectionX < -32767 || input.DirectionX > 32767 || input.DirectionY < -32767 || input.DirectionY > 32767 ||
            (input.Steering != SteeringIntent.SetDirection && (input.DirectionX != 0 || input.DirectionY != 0)))
        { session.Peer.Stop("invalid_input"); return; }
        if (input.InputSeq <= session.LastInputSeq)
        {
            if (session.Results.TryGetValue(input.InputSeq, out var result)) SendInputResult(session, result);
            return;
        }
        if (input.InputSeq != session.LastInputSeq + 1) { Error(session, "input_gap"); return; }
        if (session.Inputs.Count >= 8) { session.Peer.Stop("input_queue_limit"); return; }
        if (input.SplitActionSeq != 0 && input.SplitActionSeq != session.AcceptedSplitSeq && input.SplitActionSeq != session.AcceptedSplitSeq + 1)
        { session.Peer.Stop("split_sequence"); return; }
        session.AcceptedSplitSeq = Math.Max(session.AcceptedSplitSeq, input.SplitActionSeq);
        session.LastInputSeq = input.InputSeq;
        if (!session.HasCommittedBaseline)
        {
            session.LastSplitSeq = session.AcceptedSplitSeq;
            RecordResult(session, new InputResult { InputSeq = input.InputSeq, SplitActionSeq = input.SplitActionSeq, Result = "resync_rejected",
                MailboxMicros = InputTickScheduler.ElapsedMicros(enqueuedAt, Stopwatch.GetTimestamp()) });
            return;
        }
        long acceptedAt = Stopwatch.GetTimestamp();
        session.Inputs.Enqueue(new ReceivedInput(input.Clone(), acceptedAt, InputTickScheduler.ElapsedMicros(enqueuedAt, acceptedAt)));
    }

    private void Step()
    {
        Array.Clear(commands);
        inputResults.Clear();
        foreach (var session in sessions.Values)
        {
            if (session.Claims.Role != "player") continue;
            if (!session.HasCommittedBaseline || Age(session.LastActivity) >= 3) { session.HeldCommand = new PlayerCommand(); CancelInputs(session, "input_expired"); continue; }
            if (InputTickScheduler.Take(session.Inputs, session.LastSplitSeq, supersededInputs, out var received))
            {
                foreach (var skipped in supersededInputs) inputResults.Add((session, skipped, "superseded"));
                var input = received.Frame;
                session.HeldCommand = new PlayerCommand { Direction = input.Steering == SteeringIntent.SetDirection ?
                    new V2(input.DirectionX / 32767f, input.DirectionY / 32767f) : new V2(),
                    KeepLastDirection = input.Steering == SteeringIntent.KeepDirection, Feed = input.FeedHeld,
                    CenteredFeed = input.CenteredFeed, TargetRelativeFeed = input.TargetRelativeFeed, SplitRatio = .5f,
                    Split = input.SplitActionSeq > session.LastSplitSeq };
                session.LastSplitSeq = Math.Max(session.LastSplitSeq, input.SplitActionSeq);
                inputResults.Add((session, received, "processed"));
            }
            commands[session.Claims.PlayerSlot] = session.HeldCommand;
            session.HeldCommand.Split = false;
        }
        long simulationStarted = Stopwatch.GetTimestamp();
        simulation.Step(commands);
        uint simulationMicros = InputTickScheduler.ElapsedMicros(simulationStarted, Stopwatch.GetTimestamp());
        foreach (var (session, received, disposition) in inputResults)
        {
            var input = received.Frame;
            var result = new InputResult { InputSeq = input.InputSeq, SplitActionSeq = input.SplitActionSeq,
                AppliedTick = disposition == "processed" ? (uint)simulation.Tick : 0, Result = disposition,
                QueueMicros = InputTickScheduler.QueueMicros(received, Stopwatch.GetTimestamp()),
                MailboxMicros = received.MailboxMicros, SimulationMicros = simulationMicros };
            if (disposition == "processed")
            {
                Interlocked.Increment(ref processedInputs);
                if (input.SplitActionSeq != 0) Interlocked.Increment(ref splitActions);
                if (input.FeedHeld) Interlocked.Increment(ref feedActions);
            }
            else if (disposition == "superseded") Interlocked.Increment(ref supersededInputCount);
            UpdateMaximum(ref maxInputQueueMicros, result.QueueMicros);
            UpdateMaximum(ref maxInputMailboxMicros, result.MailboxMicros);
            UpdateMaximum(ref maxInputSimulationMicros, result.SimulationMicros);
            RecordResult(session, result);
        }
        inputResults.Clear();
        supersededInputs.Clear();
    }

    private void BeginBaseline(Session session)
    {
        if (!session.HasCommittedBaseline)
        {
            CancelInputs(session, "resync_rejected");
            session.HeldCommand = new PlayerCommand();
        }
        session.BaselineId = ++baselineCounter; session.Ready = false;
        session.Acknowledged = null; session.AcknowledgedStateId = 0;
        session.Pending.Clear(); session.PendingBytes = 0;
        var snapshot = SceneReplication.Capture(CurrentWorldSnapshot(), session.Observed, null);
        uint stateId = ++session.NextStateId;
        session.LastBaseline = Stopwatch.GetTimestamp();
        var baseline = SceneReplication.Baseline(snapshot, simulation,
            session.Claims.Role == "player" ? session.Claims.PlayerSlot : -1, stateId);
        TrackPending(session, snapshot, stateId, baseline.CalculateSize());
        SendBaseline(session, baseline);
    }

    private void TrackPending(Session session, ViewSnapshot snapshot, uint stateId, int bytes)
    {
        session.Sent = snapshot; session.SentStateId = stateId;
        session.Pending.Enqueue(new PendingView(stateId, snapshot, Stopwatch.GetTimestamp(), bytes));
        session.PendingBytes += bytes;
        peakUncommittedStates = Math.Max(peakUncommittedStates, session.Pending.Count);
        peakUncommittedBytes = Math.Max(peakUncommittedBytes, session.PendingBytes);
    }

    private void SendBaseline(Session session, SceneBaseline baseline)
    {
        var payload = baseline.ToByteArray();
        if (payload.Length == 0 || payload.Length > MaxBaselineBytes)
        {
            session.Peer.Stop("baseline_too_large");
            return;
        }
        var direct = Make(session, envelope => envelope.Baseline = baseline);
        if (direct.CalculateSize() <= session.Peer.MaxPayloadBytes)
        {
            Send(session, direct);
            return;
        }
        int chunkBytes = Math.Min(BaselineChunkBytes, Math.Max(256, session.Peer.MaxPayloadBytes - 128));
        int chunkCount = (payload.Length + chunkBytes - 1) / chunkBytes;
        var digest = SHA256.HashData(payload);
        Send(session, Make(session, envelope => envelope.BaselineBegin = new BaselineBegin
        {
            StateId = baseline.StateId, ChunkCount = (uint)chunkCount, TotalBytes = (uint)payload.Length,
            PayloadSha256 = ByteString.CopyFrom(digest)
        }));
        for (int index = 0; index < chunkCount; index++)
        {
            int offset = index * chunkBytes;
            int count = Math.Min(chunkBytes, payload.Length - offset);
            Send(session, Make(session, envelope => envelope.BaselineChunk = new BaselineChunk
            {
                StateId = baseline.StateId, Index = (uint)index,
                Payload = ByteString.CopyFrom(payload, offset, count)
            }));
        }
    }

    private void CancelInputs(Session session, string reason)
    {
        while (session.Inputs.TryDequeue(out var received))
        {
            var input = received.Frame;
            var result = new InputResult { InputSeq = input.InputSeq, SplitActionSeq = input.SplitActionSeq, Result = reason,
                QueueMicros = InputTickScheduler.QueueMicros(received, Stopwatch.GetTimestamp()), MailboxMicros = received.MailboxMicros };
            RecordResult(session, result);
        }
        session.LastSplitSeq = session.AcceptedSplitSeq;
    }

    private void RecordResult(Session session, InputResult result)
    {
        Interlocked.Increment(ref inputResultsSent);
        if (result.Result != "processed" && result.Result != "superseded") Interlocked.Increment(ref rejectedInputs);
        if (!session.HasCommittedBaseline) session.PriorityResultsAllowed = false;
        session.Results[result.InputSeq] = result;
        if (session.Results.Count > 128) session.Results.Remove(session.Results.Keys.Min());
        SendInputResult(session, result);
    }

    private static void UpdateMaximum(ref long target, long value)
    {
        while (true)
        {
            long current = Interlocked.Read(ref target);
            if (value <= current || Interlocked.CompareExchange(ref target, value, current) == current) return;
        }
    }

    private void SendInputResult(Session session, InputResult result) =>
        Send(session, Make(session, envelope => envelope.InputResult = result),
            priority: session.HasCommittedBaseline && session.PriorityResultsAllowed);

    private void Publish(Session session)
    {
        if (Age(session.LastActivity) > 15 || (!session.Ready && Age(session.LastBaseline) > 5))
        { session.Peer.Stop("peer_timeout"); return; }
        if ((uint)simulation.Tick - session.LastHeartbeatTick >= 75)
        {
            session.LastHeartbeatTick = (uint)simulation.Tick;
            Send(session, Make(session, envelope => envelope.Heartbeat = new Heartbeat { ProbeId = (uint)simulation.Tick }));
        }
        if (session.Ready && session.Acknowledged is not null &&
            (session.Peer.SupportsLatestState ? simulation.Tick - session.Acknowledged.Tick > 50 :
                session.Pending.TryPeek(out var oldest) && Age(oldest.SentAt) > 1))
        {
            BeginBaseline(session);
            return;
        }
        if (session.Peer.SupportsLatestState)
        {
            PublishLatest(session);
            return;
        }
        if (session.Sent is null || !session.Ready || session.Pending.Count >= MaxUncommittedStates ||
            session.PendingBytes >= MaxUncommittedDeltaBytes || simulation.Tick == session.Sent.Tick) return;
        var current = SceneReplication.Capture(CurrentWorldSnapshot(), session.Observed, session.Sent.View);
        uint nextStateId = session.NextStateId + 1;
        // WebSocket preserves order. Chain from the last sent state while
        // retaining a bounded window until its canonical hashes are committed.
        var delta = SceneReplication.Delta(session.Sent, current, simulation,
            session.SentStateId, nextStateId, session.Peer.SupportsCompactDeltas);
        var deltaEnvelope = Make(session, envelope => envelope.Delta = delta);
        // A large AOI change must recover through the bounded baseline path instead of
        // reaching Peer.Send and being mistaken for a broken connection.
        if (DeltaRequiresBaseline(deltaEnvelope))
        {
            BeginBaseline(session);
            return;
        }
        int bytes = deltaEnvelope.CalculateSize();
        if (session.PendingBytes + bytes > MaxUncommittedDeltaBytes) return;
        session.NextStateId = nextStateId;
        TrackPending(session, current, nextStateId, bytes);
        Send(session, deltaEnvelope);
    }

    private void PublishLatest(Session session)
    {
        if (!session.Ready || session.Acknowledged is null || session.Sent?.Tick == simulation.Tick) return;
        var current = SceneReplication.Capture(CurrentWorldSnapshot(), session.Observed, session.Sent?.View);
        uint nextStateId = session.NextStateId + 1;
        var delta = SceneReplication.Delta(session.Acknowledged, current, simulation,
            session.AcknowledgedStateId, nextStateId, session.Peer.SupportsCompactDeltas);
        var envelope = Make(session, message => message.Delta = delta);
        int bytes = envelope.CalculateSize();
        if (bytes > session.Peer.MaxLatestPayloadBytes || bytes > MaxUncommittedDeltaBytes)
        { BeginBaseline(session); return; }
        // Only confirmed snapshots become delta bases. Missing intermediate
        // states never prevent a later packet from reconstructing the scene.
        while (session.Pending.TryPeek(out var oldest) && (session.Pending.Count >= MaxLatestUncommittedStates ||
            session.PendingBytes + bytes > MaxUncommittedDeltaBytes))
        {
            session.Pending.Dequeue(); session.PendingBytes -= oldest.Bytes;
            Interlocked.Increment(ref latestStatesRetired);
        }
        session.NextStateId = nextStateId;
        TrackPending(session, current, nextStateId, bytes);
        if (!session.Peer.SendLatest(envelope.ToByteArray())) { session.Peer.Stop("output_limit"); return; }
        Interlocked.Increment(ref latestStatesSent);
    }

    public async Task StopAsync(bool persist)
    {
        lifetime.Cancel(); await loop.ConfigureAwait(false);
        if (persist && checkpointStore is not null)
        {
            checkpointStore.Enqueue(Spec, simulation.CaptureCheckpoint());
            await checkpointStore.FlushAsync().ConfigureAwait(false);
        }
        lifetime.Dispose();
    }

    public async ValueTask DisposeAsync() => await StopAsync(true).ConfigureAwait(false);
}
