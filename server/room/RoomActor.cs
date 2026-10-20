using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading.Channels;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;

namespace Ball.RoomServer;

public sealed partial class RoomActor : IAsyncDisposable
{
    private const int MaxBaselineBytes = 2 * 1024 * 1024;
    private const int BaselineChunkBytes = 64 * 1024;
    public const int MaxActionBirthReceipts = 64;
    public const int MaxActionBirthStateBytes = 64 * 1024;
    private sealed record BirthReceiptEntry(ActionBirthReceipt Receipt, long CreatedAt);
    public const int MaxUncommittedStates = 8;
    public const int MaxLatestUncommittedStates = 64;
    public const int MaxUncommittedDeltaBytes = 1024 * 1024;
    private sealed record PendingView(uint StateId, ViewSnapshot Snapshot, long SentAt, int Bytes);
    private abstract record Work;
    private sealed record Attach(IRoomPeer Peer, AdmissionClaims Claims, TaskCompletionSource<bool> Result, CancellationToken Cancellation) : Work;
    private sealed class AdmissionReservation(Attach request, uint generation, long? originalDetachedAt)
    {
        public readonly Attach Request = request;
        public readonly uint Generation = generation;
        public long? OriginalDetachedAt = originalDetachedAt;
        public bool ActivationIntent;
    }
    private sealed record AdmissionPersisted(AdmissionReservation Reservation, bool Activation, Exception? Error) : Work;
    private sealed record RetirementPersisted(TaskCompletionSource<bool> Result, Exception? Error) : Work;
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
        public long LastControlActivity;
        public uint LastControlSeq;
        // Published only after a selected command was attempted by an advancing
        // Domain step. Receive/queue/cancel/expiry watermarks above are separate.
        public uint ExecutedControlSeq, ExecutedSplitSeq;
        public uint FeedStreamSeq, NextEmissionOrdinal, BirthReceiptTip;
        public bool FeedStreamHeld, BirthWindowClosed;
        public readonly FeedClickGate ClickGate=new();
        public long FirstClickHost,FirstClickClient;public bool ClickClockStarted;
        public readonly Queue<BirthReceiptEntry> BirthReceipts = new();
        public bool HasControl;
        public ReceivedControl? PendingControl;
        public ViewRect? CameraView;
        public string[] FriendAccounts = [];
        public long FriendGrantIssuedAt, FriendGrantExpiresAt, LastBaselineLog;
        public uint LastHeartbeatTick;
        public uint FeedbackSequence;
        public uint? FeedbackSpectators;
        public string VoiceToken=string.Empty;
        public readonly Queue<ReceivedInput> Inputs = new();
        public readonly Queue<ReceivedSplit> Splits = new();
        public readonly Dictionary<uint, InputResult> Results = new();
        public PlayerCommand HeldCommand;
        public bool Ready, HasCommittedBaseline;
        public bool OwnedCodecCompatible = true;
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
    private readonly SeparatedInputInbox controls = new();
    private readonly Dictionary<string, uint> generations = new();
    private readonly Dictionary<string, long> usedTickets = new();
    private readonly Dictionary<string, long> disconnected = new();
    private readonly HashSet<string> retired = new();
    private readonly HashSet<TaskCompletionSource<bool>> pendingPersistenceResults = new();
    private readonly Dictionary<string, AdmissionReservation> pendingAdmissions = new(StringComparer.Ordinal);
    private readonly MatchSimulation simulation;
    private readonly RoomReplayAudit? replayAudit;
    private readonly SimulationInputIdentity[]? replayIdentities;
    private readonly RoomRuntimeMetrics runtimeMetrics = new();
    private readonly SceneCaptureWorkspace sceneCaptureWorkspace = new();
    private readonly SceneCanonicalEncoding sceneCanonicalEncoding = new();
    private readonly PlayerCommand[] commands;
    private readonly SimulationActionSource[] actionSources;
    private readonly List<ReceivedInput> supersededInputs = new(8);
    private readonly List<(Session Session, ReceivedInput Received, string Result)> inputResults = new();
    private readonly List<(Session Session, ReceivedControl Received)> controlResults = new();
    private readonly List<(Session Session, uint ControlSeq, uint SplitSeq, ViewRect? CameraView)> selectedExecutions = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task loop;
    private readonly ILogger logger;
    private readonly RoomCheckpointStore? checkpointStore;
    private readonly TimeProvider timeProvider;
    private readonly RoomPlayerHistoryLedger playerHistory;
    private bool historyDirty;
    private long nextHistoryWriteAtUnixMs;
    private string? historyPersistenceError;
    private long legacyAdmissionReadyAtUnixMs;
    private uint legacyGenerationFloor;
    private bool admissionDirty;
    private uint baselineCounter;
    private WorldSnapshot? worldSnapshot;
    private int tick, connected;
    private int lastCheckpointTick = -1;
    private int peakUncommittedStates, peakUncommittedBytes;
    private long latestStatesSent, latestStatesRetired;
    private long inputResultsSent, processedInputs, supersededInputCount, rejectedInputs;
    private long splitActions, feedActions;
    private long maxInputMailboxMicros, maxInputQueueMicros, maxInputSimulationMicros;
    private bool ended;
    private string? actorFailure;
    private bool authorityMetricsDisabled;
    public bool IsFaulted => Volatile.Read(ref actorFailure) is not null;
    public RoomSpec Spec { get; }
    public int CurrentTick => Volatile.Read(ref tick);
    public object RuntimeMetrics => runtimeMetrics.Snapshot(Spec);
    public object Status => new { Faulted=IsFaulted, AuthorityMetricsAvailable=!authorityMetricsDisabled, Spec.RoomId, Spec.RoomGeneration, Spec.RequestId, Spec, Tick = Volatile.Read(ref tick), Connected = Volatile.Read(ref connected),
        MaxUncommittedStates, MaxLatestUncommittedStates, MaxUncommittedDeltaBytes, PeakUncommittedStates = Volatile.Read(ref peakUncommittedStates),
        PeakUncommittedBytes = Volatile.Read(ref peakUncommittedBytes), LatestStatesSent = Interlocked.Read(ref latestStatesSent),
        LatestStatesRetired = Interlocked.Read(ref latestStatesRetired),
        InputResultsSent = Interlocked.Read(ref inputResultsSent), ProcessedInputs = Interlocked.Read(ref processedInputs),
        SupersededInputs = Interlocked.Read(ref supersededInputCount), RejectedInputs = Interlocked.Read(ref rejectedInputs),
        SplitActions = Interlocked.Read(ref splitActions), FeedActions = Interlocked.Read(ref feedActions),
        MaxInputMailboxMicros = Interlocked.Read(ref maxInputMailboxMicros), MaxInputQueueMicros = Interlocked.Read(ref maxInputQueueMicros),
        MaxInputSimulationMicros = Interlocked.Read(ref maxInputSimulationMicros), HistoryPersistenceError = historyPersistenceError };
    public static bool DeltaRequiresBaseline(Envelope envelope) => envelope.CalculateSize() > Peer.MaxEnvelopeBytes;

    public RoomActor(RoomSpec spec, ILogger logger, RoomCheckpointStore? checkpointStore = null,
        MatchSimulationCheckpoint? checkpoint = null, RoomAdmissionCheckpoint? admission = null, TimeProvider? timeProvider = null,
        RoomReplayAudit? replayAudit = null, Admission? locationAdmission = null)
    {
        this.locationAdmission = locationAdmission;
        Spec = spec; this.logger = logger; this.checkpointStore = checkpointStore; this.timeProvider = timeProvider ?? TimeProvider.System;
        if(checkpoint is not null&&(checkpoint.AIDifficulty??0)!=spec.AiDifficulty)
            throw new ArgumentException("Checkpoint AI difficulty differs from room specification");
        if (checkpoint is not null && ((checkpoint.InteractionSchedule ?? 0) != spec.InteractionSchedule ||
            (checkpoint.DecayPolicy ?? 0) != spec.DecayPolicy ||
            (checkpoint.VirusCapacityPolicy ?? 0) != spec.VirusCapacityPolicy))
            throw new ArgumentException("Checkpoint physics policies differ from room specification");
        if (string.IsNullOrWhiteSpace(spec.RequestId) || spec.RequestId.Length > 128 ||
            string.IsNullOrWhiteSpace(spec.RoomId) || spec.RoomId.Length > 64 || spec.RoomGeneration == 0 ||
            spec.Mode is not ("free" or "teams") || spec.FoodCount is < 0 or > 10000 || spec.Members is null || spec.Members.Length > spec.Players ||
            spec.Members.Any(member => string.IsNullOrWhiteSpace(member.AccountId) || member.AccountId.Length > 128 ||
                string.IsNullOrWhiteSpace(member.Nickname) || member.Nickname.Length > 32 || member.PlayerSlot < 0 || member.PlayerSlot >= spec.Players) ||
            spec.Members.Select(member => member.AccountId).Distinct().Count() != spec.Members.Length ||
            spec.Members.Select(member => member.PlayerSlot).Distinct().Count() != spec.Members.Length ||
            !float.IsFinite(spec.PlayerStartMass) || spec.AiDifficulty is < 0 or > 3 || (spec.Mode!="teams"&&spec.AiDifficulty!=0)) throw new ArgumentException("Invalid room specification");
        simulation = new MatchSimulation(new MatchConfig(spec.Mode == "teams" ? GameMode.Teams : GameMode.Free,
            seed: spec.Seed, duration: spec.DurationSeconds, players: spec.Players, foodCount: spec.FoodCount, playerStartMass: spec.PlayerStartMass, uniformStartMass: true,
            allowLegacyTeamCapacity: checkpoint is not null,
            feedStopsAtBoundary: checkpoint is null || checkpoint.FeedStopsAtBoundary==true,
            humanTeammateSupport: checkpoint is null || checkpoint.HumanTeammateSupport==true,
            humanSupportGrowthCycle: checkpoint is null || checkpoint.HumanSupportGrowthCycle==true,
            independentBotTeams: checkpoint is null || checkpoint.IndependentBotTeams==true,
            minimumViruses: checkpoint is null ? (spec.Mode=="teams"?18:14) : checkpoint.MinimumViruses??8,
            aiDifficulty: (BotDifficulty)(checkpoint is null ? spec.AiDifficulty : checkpoint.AIDifficulty??0),
            // Checkpoints written before the dynamic-feed flag existed are
            // fixed-capacity snapshots. Only an explicit true opts into the
            // new pool-growth policy; a new room still uses it by default.
            dynamicFeedExpansion: checkpoint is null || checkpoint.DynamicFeedExpansion == true,
            interactions: (InteractionSchedule)spec.InteractionSchedule,
            decay: (DecayPolicy)spec.DecayPolicy,
            virusCapacity: (VirusCapacityPolicy)spec.VirusCapacityPolicy));
        this.replayAudit = replayAudit;
        replayIdentities = replayAudit is null ? null : new SimulationInputIdentity[simulation.Config.Players];
        for (int slot = 0; slot < spec.Players; slot++) simulation.SetHumanControlled(slot, false);
        foreach (var member in spec.Members) simulation.SetHumanControlled(member.PlayerSlot, true);
        InitializeLatePlayers(checkpoint, admission);
        var durableHistory = checkpointStore?.PlayerHistory.Read(spec.RoomId, spec.RoomGeneration, spec.RequestId);
        playerHistory = new RoomPlayerHistoryLedger(spec,
            checkpoint is null ? this.timeProvider.GetUtcNow().ToUnixTimeMilliseconds() : null, admission?.History, durableHistory,
            AdmittedMembers());
        commands = new PlayerCommand[spec.Players];
        actionSources = new SimulationActionSource[spec.Players];
        if (checkpoint is not null)
        {
            simulation.RestoreCheckpoint(checkpoint);
            ended = simulation.Phase == MatchPhase.Finished;
            tick = simulation.Tick;
            RestoreAdmission(checkpoint, admission);
            // Upgrade v1 immediately, including its fixed quarantine deadline.
            // Every later successful admission also waits for this metadata in
            // its own atomic simulation/admission checkpoint.
            if (admission is null && checkpointStore is not null)
            {
                checkpointStore.Enqueue(Spec, CaptureCheckpointForPersistence(), CaptureAdmission());
                lastCheckpointTick = simulation.Tick;
            }
        }
        runtimeMetrics.Initialize(simulation);
        foreach (var result in playerHistory.Snapshot().Results.Where(value => value.Outcome == "left"))
        { if (AdmissionEpoch(result.AccountId) > 0 && !retired.Contains(result.AccountId)) continue;
          retired.Add(result.AccountId); if (MemberForSlot(result.PlayerSlot)?.AccountId == result.AccountId)
            simulation.SetHumanControlled(result.PlayerSlot, false); }
        RefreshHistorySeats();
        if (simulation.Phase == MatchPhase.Finished)
        {
            long? endedAt = durableHistory?.Leaderboard?.EndedAtUnixMs ??
                durableHistory?.Results.FirstOrDefault(result => result.Outcome == "finished")?.EndedAtUnixMs;
            // Legacy finished checkpoints have authoritative final state, but
            // their original wall-clock end time cannot be reconstructed.
            playerHistory.CompleteAll(simulation, "finished", endedAt);
            playerHistory.FreezeFinalLeaderboard(simulation, endedAt);
        }
        historyDirty = true;
        TryPersistPlayerHistory();
        // A restarted actor gets a fresh replay epoch even when its durable
        // room generation is unchanged and its checkpoint rolls back a tick.
        replayAudit?.Attach(simulation, (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue));
        diagnosticFirstTick = simulation.Tick;
        logger.LogInformation("room_started room={RoomId} generation={Generation} mode={Mode} capacity={Capacity} restored={Restored} tick={Tick}",
            Spec.RoomId, Spec.RoomGeneration, Spec.Mode, Spec.Players, checkpoint is not null, simulation.Tick);
        loop = RunAsync();
    }

    public async Task<bool> AttachAsync(IRoomPeer peer, AdmissionClaims claims, CancellationToken cancellation)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await mailbox.Writer.WriteAsync(new Attach(peer, claims, result, cancellation), cancellation);
        return await result.Task.WaitAsync(cancellation);
    }

    public bool Receive(Guid peerId, Envelope message)
    {
        if (message.PayloadCase == Envelope.PayloadOneofCase.Control)
        { controls.Publish(peerId, message); return true; }
        return mailbox.Writer.TryWrite(new Incoming(peerId, message, Stopwatch.GetTimestamp()));
    }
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
                long loopStarted = Stopwatch.GetTimestamp(), mailboxStarted = loopStarted;
                int beforeTick = simulation.Tick;
                DrainControls();
                // Work is bounded even when producers keep refilling the mailbox.
                int workBudget = 256;
                while (workBudget-- > 0 && mailbox.Reader.TryRead(out var work))
                {
                    switch (work)
                    {
                        case Attach attach: AttachNow(attach); break;
                        case LateJoin join: LateJoinNow(join); break;
                        case VoiceAuthorize voice:
                            try{VoiceAuthority(voice.Token,voice.Upload);voice.Result.TrySetResult(true);}
                            catch(VoiceRequestException error){voice.Result.TrySetException(error);}break;
                        case VoiceUpload upload: UploadVoiceNow(upload);break;
                        case VoiceFloorChange floor: VoiceFloorNow(floor);break;
                        case WatchChatWork chat: WatchChatNow(chat);break;
                        case VoiceRead voiceRead: ReadVoiceNow(voiceRead);break;
                        case ReadParticipants read: read.Result.TrySetResult(Participation()); break;
                        case LateRosterPersisted roster: RosterPersistenceFinished(roster); break;
                        case AdmissionPersisted persisted:
                            AdmissionPersistenceFinished(persisted);
                            break;
                        case RetirementPersisted retirement:
                            pendingPersistenceResults.Remove(retirement.Result);
                            if (retirement.Error is not null) retirement.Result.TrySetException(retirement.Error);
                            else
                            {
                                TryPersistPlayerHistory();
                                if (historyDirty) retirement.Result.TrySetException(new IOException("Player history persistence pending"));
                                else retirement.Result.TrySetResult(true);
                            }
                            break;
                        case Incoming incoming:
                            if (sessions.TryGetValue(incoming.PeerId, out var session)) Handle(session, incoming.Message, incoming.EnqueuedAt);
                            break;
                        case Detach detach: Remove(detach.PeerId); break;
                        case Retire retire:
                            var member = MemberForAccount(retire.AccountId);
                            if (member is null) { retire.Result.TrySetResult(false); break; }
                            try
                            {
                                playerHistory.CompleteMember(simulation, retire.AccountId,
                                    simulation.Phase == MatchPhase.Finished ? "finished" : "left", timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
                                if (participantVersion <= Volatile.Read(ref durableParticipantVersion))
                                {
                                    checkpointStore?.PlayerHistory.Save(playerHistory.Snapshot());
                                    historyDirty = false; historyPersistenceError = null;
                                }
                                else historyDirty = true;
                            }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                            { historyDirty = true; historyPersistenceError = error.Message;
                                nextHistoryWriteAtUnixMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds() + 1000;
                                retire.Result.TrySetException(error); break; }
                            if (retired.Add(retire.AccountId) && MemberForSlot(member.PlayerSlot)?.AccountId == retire.AccountId)
                            {
                                simulation.SetHumanControlled(member.PlayerSlot, false);
                                // Retirement changes the player roster without advancing
                                // physics. A same-tick spectator must not reuse the old
                                // human flag from an already captured world snapshot.
                                worldSnapshot = null;
                            }
                            RefreshHistorySeats();
                            foreach (var peerId in sessions.Where(pair => pair.Value.Claims.AccountId == retire.AccountId).Select(pair => pair.Key).ToArray())
                                Remove(peerId);
                            PersistRetirement(retire.Result); break;
                    }
                }
                foreach (var session in sessions.Values.ToArray()) if (session.Peer.Lifetime.IsCancellationRequested) Remove(session.Peer.Id);
                ScheduleRosterPersistence();
                // Include controls received while the bounded mailbox batch was
                // being handled. An old action can never replace this state.
                DrainControls();
                runtimeMetrics.Mailbox.Observe(Stopwatch.GetElapsedTime(mailboxStarted).TotalMicroseconds);
                if (admissionDirty && checkpointStore is not null)
                {
                    checkpointStore.Enqueue(Spec, CaptureCheckpointForPersistence(), CaptureAdmission());
                    admissionDirty = false;
                }
                PruneVoice(timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
                Step();
                if (simulation.Phase == MatchPhase.Finished && !ended)
                {
                    long endedAt = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
                    playerHistory.CompleteAll(simulation, "finished", endedAt);
                    playerHistory.FreezeFinalLeaderboard(simulation, endedAt);
                    historyDirty = true;
                }
                if (historyDirty && timeProvider.GetUtcNow().ToUnixTimeMilliseconds() >= nextHistoryWriteAtUnixMs)
                    TryPersistPlayerHistory();
                if (checkpointStore is not null && simulation.Tick != lastCheckpointTick &&
                    (simulation.Tick % 25 == 0 || simulation.Phase == MatchPhase.Finished))
                {
                    checkpointStore.Enqueue(Spec, CaptureCheckpointForPersistence(), CaptureAdmission());
                    lastCheckpointTick = simulation.Tick;
                }
                long publishStarted = Stopwatch.GetTimestamp();
                using (new RuntimeMetricScope(runtimeMetrics.Publish))
                    foreach (var session in sessions.Values.ToArray()) Publish(session);
                ObserveDiagnosticPublish(Stopwatch.GetElapsedTime(publishStarted).TotalMilliseconds);
                if (simulation.Phase == MatchPhase.Finished && !ended)
                {
                    ended = true;ClearVoice();
                    foreach (var session in sessions.Values) Send(session, Make(session, envelope => envelope.Ended = new RoomEnded { Reason = "duration" }));
                }
                PublishSpectating();
                Volatile.Write(ref tick, simulation.Tick); Volatile.Write(ref connected, sessions.Count);
                var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
                foreach (var ticket in usedTickets.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray()) usedTickets.Remove(ticket);
                runtimeMetrics.CompleteLoop(loopStarted, beforeTick != simulation.Tick);
                LogRuntimeLoop(loopStarted);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            Volatile.Write(ref actorFailure,error.GetType().Name);
            logger.LogError(error, "Room actor stopped: {RoomId}", Spec.RoomId);
        }
        finally
        {
            mailbox.Writer.TryComplete();
            while (mailbox.Reader.TryRead(out var remaining))
            {
                if (remaining is VoiceAuthorize auth) auth.Result.TrySetException(new IOException("room_stopped"));
                if (remaining is VoiceUpload upload) upload.Result.TrySetException(new IOException("room_stopped"));
                if (remaining is WatchChatWork chat) chat.Result.TrySetException(new IOException("room_stopped"));
                if (remaining is VoiceRead voice) voice.Result.TrySetException(new IOException("room_stopped"));
                if (remaining is VoiceFloorChange floor) floor.Result.TrySetException(new IOException("room_stopped"));
                if (remaining is Attach attach) attach.Result.TrySetResult(false);
                if (remaining is Retire retire) retire.Result.TrySetResult(false);
                if (remaining is LateJoin join) join.Result.TrySetException(new IOException("room_stopped"));
                if (remaining is ReadParticipants read) read.Result.TrySetException(new IOException("room_stopped"));
            }
            ClearVoice();
            foreach (var session in sessions.Values) session.Peer.Stop("room_stopped");
            foreach (var peerId in sessions.Keys) controls.Remove(peerId);
            foreach (var result in pendingPersistenceResults) result.TrySetResult(false);
            pendingPersistenceResults.Clear();
            FailLateJoinWaiters();
        }
    }

    private static double Age(long stamp) => Stopwatch.GetElapsedTime(stamp).TotalSeconds;

    private void RestoreAdmission(MatchSimulationCheckpoint checkpoint, RoomAdmissionCheckpoint? admission)
    {
        if (admission is null)
        {
            // Known v1 actors process at most 256 mailbox items per advancing
            // tick. Even if every item was an attach for one account, its old
            // generation cannot exceed this bound. Never wrap at uint.MaxValue.
            // This is a version-specific migration bound, not a random epoch.
            if (checkpoint.Tick < 0) throw new ArgumentException("Invalid legacy checkpoint tick");
            ulong bound = ((ulong)checkpoint.Tick + 1) * 256;
            legacyGenerationFloor = bound >= uint.MaxValue ? uint.MaxValue : (uint)bound;
            legacyAdmissionReadyAtUnixMs = checked(timeProvider.GetUtcNow().ToUnixTimeMilliseconds() + 60_000);
            // The v1 constructor enabled all assigned human seats. Only Retire
            // disabled an assigned seat; disconnect and AI/Step never changed it.
            foreach (var member in Spec.Members)
                if (!checkpoint.HumanControlled[member.PlayerSlot]) retired.Add(member.AccountId);
            return;
        }
        if (admission.Version != 1 || admission.Generations is null || admission.UsedTickets is null || admission.PendingAdmissions is null ||
            admission.LastDetachedAtUnixMs is null || admission.RetiredAccounts is null ||
            admission.Generations.Count > 256 + AdmittedMembers().Length || admission.UsedTickets.Count > 4096 ||
            admission.LastDetachedAtUnixMs.Count > AdmittedMembers().Length || admission.RetiredAccounts.Length > AdmittedMembers().Length ||
            admission.PendingAdmissions.Count > 256 + AdmittedMembers().Length ||
            admission.LegacyAdmissionReadyAtUnixMs < 0)
            throw new ArgumentException("Invalid admission checkpoint");
        bool Account(string account) => !string.IsNullOrWhiteSpace(account) && account.Length <= 128;
        bool Member(string account) => MemberForAccount(account) is not null;
        foreach (var pair in admission.Generations)
        {
            if (!Account(pair.Key) || pair.Value == 0) throw new ArgumentException("Invalid session generation checkpoint");
            generations.Add(pair.Key, pair.Value);
        }
        foreach (var pair in admission.PendingAdmissions)
            if (!Account(pair.Key) || !generations.TryGetValue(pair.Key, out var generation) || generation != pair.Value)
                throw new ArgumentException("Invalid pending admission checkpoint");
        long now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        foreach (var pair in admission.UsedTickets)
        {
            if (!Account(pair.Key) || pair.Value <= 0) throw new ArgumentException("Invalid used ticket checkpoint");
            if (pair.Value > now) usedTickets.Add(pair.Key, pair.Value);
        }
        foreach (var pair in admission.LastDetachedAtUnixMs)
        {
            if (!Member(pair.Key) || pair.Value <= 0) throw new ArgumentException("Invalid detached seat checkpoint");
            disconnected.Add(pair.Key, pair.Value);
        }
        foreach (var account in admission.RetiredAccounts)
        {
            if (!Member(account) || !retired.Add(account)) throw new ArgumentException("Invalid retired account checkpoint");
            var member = MemberForAccount(account)!;
            if (MemberForSlot(member.PlayerSlot)?.AccountId == account) simulation.SetHumanControlled(member.PlayerSlot, false);
        }
        legacyAdmissionReadyAtUnixMs = admission.LegacyAdmissionReadyAtUnixMs;
        legacyGenerationFloor = admission.LegacyGenerationFloor;
    }

    private RoomAdmissionCheckpoint CaptureAdmission()
    {
        long now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var detached = new Dictionary<string, long>(disconnected, StringComparer.Ordinal);
        var pending = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var pair in pendingAdmissions)
        {
            var reservation = pair.Value;
            if (reservation.ActivationIntent) detached.Remove(pair.Key);
            else
            {
                pending[pair.Key] = reservation.Generation;
                if (reservation.OriginalDetachedAt is long stamp) detached[pair.Key] = stamp;
            }
        }
        return new RoomAdmissionCheckpoint
        {
            Generations = new Dictionary<string, uint>(generations, StringComparer.Ordinal),
            UsedTickets = usedTickets.Where(pair => pair.Value > now).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            LastDetachedAtUnixMs = detached, PendingAdmissions = pending,
            RetiredAccounts = retired.ToArray(), LegacyAdmissionReadyAtUnixMs = legacyAdmissionReadyAtUnixMs,
            LegacyGenerationFloor = legacyGenerationFloor, History = playerHistory.CaptureCheckpoint(), LatePlayers = latePlayers.ToArray()
        };
    }

    private MatchSimulationCheckpoint CaptureCheckpointForPersistence()
    {
        using var scope = new RuntimeMetricScope(runtimeMetrics.CheckpointCapture);
        var checkpoint = simulation.CaptureCheckpoint();
        runtimeMetrics.Captured(checkpoint.Tick, checkpoint.RandomOperations.Length);
        return checkpoint;
    }

    private async Task PersistAdmission()
    {
        long version = participantVersion;
        if (checkpointStore is not null)
            await checkpointStore.EnqueueDurableAsync(Spec, CaptureCheckpointForPersistence(), CaptureAdmission()).ConfigureAwait(false);
        MarkParticipantsDurable(version);
    }

    private void PersistRetirement(TaskCompletionSource<bool> result)
    {
        if (checkpointStore is null) { result.TrySetResult(true); return; }
        pendingPersistenceResults.Add(result);
        _ = DeliverPersistence(PersistAdmission(), error => new RetirementPersisted(result, error), result);
    }

    private async Task DeliverPersistence(Task persistence, Func<Exception?, Work> completion, TaskCompletionSource<bool> result)
    {
        Exception? failure = null;
        try { await persistence.ConfigureAwait(false); }
        catch (Exception error) { failure = error is IOException ? error : new IOException("Room admission persistence failed", error); }
        try { await mailbox.Writer.WriteAsync(completion(failure), lifetime.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is OperationCanceledException or ChannelClosedException or ObjectDisposedException)
        { result.TrySetResult(false); }
    }

    private WorldSnapshot CurrentWorldSnapshot()
    {
        if (worldSnapshot is null || worldSnapshot.Tick != (uint)simulation.Tick)
        {
            using var scope = new RuntimeMetricScope(runtimeMetrics.WorldCapture);
            worldSnapshot = SceneReplication.CaptureWorld(simulation, sceneSpecification);
            sceneCanonicalEncoding.Prepare(worldSnapshot);
        }
        return worldSnapshot;
    }

    private ViewSnapshot CaptureView(Session session, ViewRect? priorView)
    {
        var world = CurrentWorldSnapshot();
        OwnedPredictionState? owned = null;
        if (OwnedPredictionEnabled(session))
        {
            OwnedSimulationState state;
            using (new RuntimeMetricScope(runtimeMetrics.OwnedCapture))
                state = simulation.CaptureOwnedState(session.Claims.PlayerSlot);
            if (state.Tick != world.Tick || state.AuthoritativeTick != world.Tick || state.Owner != session.Claims.PlayerSlot)
                throw new InvalidDataException("Owner physics image does not match its scene snapshot");
            byte[] physics;
            using (new RuntimeMetricScope(runtimeMetrics.OwnedEncode))
                physics = OwnedSimulationStateCodec.Encode(state);
            if (physics.Length == 0 || physics.Length > OwnedSimulationStateCodec.MaxEncodedBytes)
                throw new InvalidDataException("Owner physics image exceeds its negotiated bound");
            owned = new OwnedPredictionState { Physics = ByteString.CopyFrom(physics),
                ProcessedControlSeq = session.ExecutedControlSeq, ProcessedSplitSeq = session.ExecutedSplitSeq };
            if (session.Peer.SupportsEnemyBodyIngestions)
                owned.EnemyBodyIngestions = (uint)simulation.GetEnemyBodyIngestions(session.Claims.PlayerSlot);
            if (ActionBirthsEnabled(session)) owned.ActionBirths = CaptureActionBirthState(session);
        }
        var camera = session.CameraView;
        if (camera is null && session.Claims.Role == "watch")
            camera = sessions.Values.FirstOrDefault(s => s.Claims.Role == "player" &&
                s.Claims.AccountId == session.Claims.WatchAccountId)?.CameraView;
        ViewSnapshot view;
        using (new RuntimeMetricScope(runtimeMetrics.ViewProjectionHash))
            view = SceneReplication.CapturePreparedWithTeamLocations(world, session.Observed, priorView, owned, camera,
                sceneCaptureWorkspace, sceneCanonicalEncoding, session.Peer.SupportsTeamLocations);
        session.Peer.RuntimeMetrics?.View(view.Tick, view.OrderedEntities);
        return view;
    }

    private bool OwnedPredictionEnabled(IRoomPeer peer, AdmissionClaims claims, int observed) =>
        peer.SupportsOwnedPrediction && peer.SupportsIndependentControls &&
        claims.Role == "player" && observed == claims.PlayerSlot &&
        (peer.SupportsPhysicsPolicies || simulation.Config.Interactions == InteractionSchedule.LegacyGlobal &&
            simulation.Config.Decay == DecayPolicy.Legacy);

    private bool ActionBirthsEnabled(Session session) => session.Peer.SupportsActionBirths &&
        OwnedPredictionEnabled(session);

    private bool OwnedPredictionEnabled(Session session) => session.OwnedCodecCompatible &&
        OwnedPredictionEnabled(session.Peer, session.Claims, session.Observed);

    private void PrepareOwnedPhysics(Session session, OwnedPredictionState? owned)
    {
        if (owned is null || !session.Peer.SupportsPackedOwnedPhysics) return;
        // Baseline/Delta constructors already detach this outgoing record.
        // Retained snapshots and their canonical hashes always keep raw bytes.
        using var scope = new RuntimeMetricScope(runtimeMetrics.OwnedPacking);
        var packed = OwnedPhysicsPacking.TryPack(owned.Physics);
        if (packed is null) return;
        owned.PackedPhysics = packed;
        owned.Physics = ByteString.Empty;
    }

    private ActionBirthState CaptureActionBirthState(Session session)
    {
        var result = new ActionBirthState { SpawnVersion = (uint)simulation.SpawnVersions[session.Claims.PlayerSlot],
            FeedStreamSeq = session.FeedStreamSeq, FeedHeld = session.FeedStreamHeld,
            NextEmissionOrdinal = session.NextEmissionOrdinal, ReceiptTip = session.BirthReceiptTip,
            ReceiptFloor = session.BirthReceipts.TryPeek(out var first) ? first.Receipt.ReceiptSeq : session.BirthReceiptTip + 1 };
        foreach (var entry in session.BirthReceipts) result.Receipts.Add(entry.Receipt.Clone());
        return result;
    }

    private void FailActionBirthWindow(Session session)
    {
        if (session.BirthWindowClosed) return;
        session.BirthWindowClosed = true; session.FeedStreamHeld = false;
        Error(session, "action_birth_window"); session.Peer.Stop("action_birth_window");
    }

    private bool CheckActionBirthWindow(Session session)
    {
        if (!ActionBirthsEnabled(session)) return true;
        if (session.BirthWindowClosed) return false;
        if (session.BirthReceipts.TryPeek(out var oldest) && Age(oldest.CreatedAt) > 2)
        { FailActionBirthWindow(session); return false; }
        return true;
    }

    private bool SelectFeedStream(Session session, ControlFrame frame)
    {
        if (!ActionBirthsEnabled(session)) return true;
        uint stream = frame.FeedStreamSeq;
        // The latest-value inbox has already removed duplicate/older control
        // sequences. A skipped release is represented by a newer stream, not
        // by reopening the old identity. Gaps from coalescing are legitimate.
        if (stream == uint.MaxValue || stream < session.FeedStreamSeq ||
            (stream == 0 && (frame.FeedHeld || session.FeedStreamSeq != 0)) ||
            (frame.FeedHeld && stream == session.FeedStreamSeq && !session.FeedStreamHeld))
        { Error(session, "invalid_feed_stream"); session.Peer.Stop("invalid_feed_stream"); return false; }
        if (stream > session.FeedStreamSeq)
        { session.FeedStreamSeq = stream; session.NextEmissionOrdinal = 1; }
        session.FeedStreamHeld = frame.FeedHeld;
        return true;
    }

    private void AppendActionBirthReceipt(Session session, ActionBirthReceipt receipt)
    {
        if (!ActionBirthsEnabled(session) || session.BirthWindowClosed) return;
        if (session.BirthReceiptTip >= uint.MaxValue - 1 || session.BirthReceipts.Count >= MaxActionBirthReceipts)
        { FailActionBirthWindow(session); return; }
        receipt.ReceiptSeq = ++session.BirthReceiptTip;
        session.BirthReceipts.Enqueue(new BirthReceiptEntry(receipt, Stopwatch.GetTimestamp()));
        if (CaptureActionBirthState(session).CalculateSize() > MaxActionBirthStateBytes) FailActionBirthWindow(session);
    }

    private void CollectActionBirths(Session session)
    {
        if (!ActionBirthsEnabled(session) || session.BirthWindowClosed) return;
        var trace = simulation.CaptureActionTrace(session.Claims.PlayerSlot);
        if (trace.Tick != simulation.Tick) throw new InvalidDataException("Action trace does not match post-step physics");
        for (int n = 0; n < trace.AttemptCount; n++)
        {
            var attempt = trace.Attempt(n);
            // Clicks are authority-only births, never claimed as a held stream
            // or a predicted split. Their reliable InputResult resolves once.
            if(attempt.Kind==SimulationBirthKind.FeedClick)continue;
            if (attempt.Source.SessionGeneration != session.Generation) throw new InvalidDataException("Action trace belongs to a different session");
            bool feed = attempt.Kind == SimulationBirthKind.Feed;
            if (feed && !attempt.FeedPulseOpened) continue;
            var receipt = new ActionBirthReceipt { AppliedTick = (uint)attempt.AppliedTick,
                SpawnVersion = (uint)attempt.SpawnVersion, Kind = feed ? ActionBirthKind.Feed : ActionBirthKind.Split,
                SplitActionSeq = feed ? 0 : attempt.Source.SplitActionSequence,
                FeedStreamSeq = feed ? attempt.Source.FeedStreamSequence : 0,
                EmissionOrdinal = feed ? attempt.Source.FeedEmissionOrdinal : 0,
                Disposition = attempt.BirthCount == 0 ? ActionDisposition.NoBirth : ActionDisposition.Executed,
                ActionClockMillis = checked((ulong)attempt.ActionClockMilliseconds) };
            for (int i = 0; i < attempt.BirthCount; i++)
            {
                var birth = trace.Birth(attempt.FirstBirthIndex + i);
                receipt.Births.Add(new ActionBirthMapping { ParentSlot = (uint)birth.ParentAbsoluteSlot,
                    ParentLifeGeneration = (uint)birth.ParentLifeGeneration,
                    ChildEntityId = ((feed ? 2UL : 1UL) << 32) | (uint)(birth.ChildAbsoluteSlot + 1),
                    ChildLifeGeneration = (uint)birth.ChildLifeGeneration, PostStepAlive = birth.PostStepAlive });
            }
            if (feed)
            {
                if (receipt.FeedStreamSeq != session.FeedStreamSeq || receipt.EmissionOrdinal != session.NextEmissionOrdinal ||
                    session.NextEmissionOrdinal >= uint.MaxValue - 1)
                { FailActionBirthWindow(session); return; }
                session.NextEmissionOrdinal++;
            }
            AppendActionBirthReceipt(session, receipt);
        }
    }

    private byte[] Serialize(IMessage message)
    {
        using var scope = new RuntimeMetricScope(runtimeMetrics.ProtobufSerialize);
        return message.ToByteArray();
    }

    private static RuntimeAppClass AppClass(Envelope envelope) => envelope.PayloadCase switch
    {
        Envelope.PayloadOneofCase.Baseline or Envelope.PayloadOneofCase.BaselineBegin or Envelope.PayloadOneofCase.BaselineChunk => RuntimeAppClass.Baseline,
        Envelope.PayloadOneofCase.Delta => RuntimeAppClass.Delta, Envelope.PayloadOneofCase.InputResult => RuntimeAppClass.InputResult,
        Envelope.PayloadOneofCase.ControlResult => RuntimeAppClass.ControlResult, Envelope.PayloadOneofCase.Heartbeat => RuntimeAppClass.Heartbeat,
        Envelope.PayloadOneofCase.Ended => RuntimeAppClass.Ended, Envelope.PayloadOneofCase.Error => RuntimeAppClass.Error, _ => RuntimeAppClass.Other
    };

    private void AttachNow(Attach request)
    {
        var claims = request.Claims;
        bool member = ActiveMember(claims.AccountId)?.PlayerSlot == claims.PlayerSlot && AdmissionEpoch(claims.AccountId) == claims.AdmissionEpoch;
        long nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        long? detachedAt = pendingAdmissions.TryGetValue(claims.AccountId, out var previousReservation)
            ? previousReservation.OriginalDetachedAt : disconnected.TryGetValue(claims.AccountId, out var since) ? since : null;
        // Disconnecting does not relinquish an assigned seat. Business still
        // issues fresh authenticated tickets for this unfinished match; only
        // explicit retirement or match completion revokes that membership.
        if (request.Cancellation.IsCancellationRequested || request.Peer.Lifetime.IsCancellationRequested || ended ||
            (simulation.Config.VirusCapacity == VirusCapacityPolicy.ExpandBlocks64V1 && !request.Peer.SupportsVirusCapacityV1) ||
            claims.RoomId != Spec.RoomId || claims.RoomGeneration != Spec.RoomGeneration ||
            nowMs < legacyAdmissionReadyAtUnixMs || claims.ExpiresAt <= nowMs / 1000 || usedTickets.ContainsKey(claims.TicketId) ||
            (claims.Role == "player" && (!member || retired.Contains(claims.AccountId))) ||
            (claims.Role == "watch" && (!Spec.AllowSpectators || claims.PlayerSlot != -1 ||
                !WatchTarget(claims, out _) || ActiveMember(claims.AccountId) is not null)) ||
            usedTickets.Count >= 4096 || (generations.Count >= 256 && !generations.ContainsKey(claims.AccountId) &&
                !(claims.Role == "player" && member)))
        { request.Result.TrySetResult(false); return; }
        var existing = sessions.Values.FirstOrDefault(session => session.Claims.AccountId == claims.AccountId);
        int watchers = sessions.Values.Count(session => session.Claims.Role == "watch");
        if ((existing is null && sessions.Count >= Spec.Players + 16) ||
            (claims.Role == "watch" && watchers >= 16 && existing?.Claims.Role != "watch"))
        { request.Result.TrySetResult(false); return; }
        uint previousGeneration = generations.GetValueOrDefault(claims.AccountId, legacyGenerationFloor);
        if (previousGeneration == uint.MaxValue ||
            (request.Peer.SupportsActionBirths && OwnedPredictionEnabled(request.Peer, claims, claims.PlayerSlot) &&
                previousGeneration == uint.MaxValue - 1))
        { request.Result.TrySetResult(false); return; }
        usedTickets.Add(claims.TicketId, claims.ExpiresAt);
        uint generation = previousGeneration + 1;
        generations[claims.AccountId] = generation;
        var reservation = new AdmissionReservation(request, generation, detachedAt);
        pendingAdmissions[claims.AccountId] = reservation;
        if (checkpointStore is null) { BeginActivation(reservation); return; }
        pendingPersistenceResults.Add(request.Result);
        _ = DeliverPersistence(PersistAdmission(), error => new AdmissionPersisted(reservation, false, error), request.Result);
    }

    private bool ReservationIsValid(AdmissionReservation reservation)
    {
        var request = reservation.Request;
        var claims = request.Claims;
        // A slower earlier reservation must never replace a later generation.
        // Cancellation or IO failure also cannot close the still-live old peer.
        if (request.Cancellation.IsCancellationRequested || request.Peer.Lifetime.IsCancellationRequested || ended ||
            (simulation.Config.VirusCapacity == VirusCapacityPolicy.ExpandBlocks64V1 && !request.Peer.SupportsVirusCapacityV1) ||
            generations.GetValueOrDefault(claims.AccountId) != reservation.Generation ||
            claims.ExpiresAt <= timeProvider.GetUtcNow().ToUnixTimeSeconds() ||
            (claims.Role == "player" && (ActiveMember(claims.AccountId)?.PlayerSlot != claims.PlayerSlot || AdmissionEpoch(claims.AccountId) != claims.AdmissionEpoch)))
            return false;
        var existing = sessions.Values.FirstOrDefault(session => session.Claims.AccountId == claims.AccountId);
        int watchers = sessions.Values.Count(session => session.Claims.Role == "watch");
        if ((existing is null && sessions.Count >= Spec.Players + 16) ||
            (claims.Role == "watch" && watchers >= 16 && existing?.Claims.Role != "watch"))
            return false;
        return true;
    }

    private void AdmissionPersistenceFinished(AdmissionPersisted persisted)
    {
        var reservation = persisted.Reservation;
        var request = reservation.Request;
        if (persisted.Error is not null)
        {
            RejectReservation(reservation); request.Result.TrySetException(persisted.Error); return;
        }
        if (!ReservationIsValid(reservation))
        { RejectReservation(reservation); request.Result.TrySetResult(false); return; }
        if (!persisted.Activation) { BeginActivation(reservation); return; }
        CompleteAttach(reservation);
    }

    private void BeginActivation(AdmissionReservation reservation)
    {
        if (!ReservationIsValid(reservation))
        { RejectReservation(reservation); reservation.Request.Result.TrySetResult(false); return; }
        // Phase one consumed the ticket and reserved a generation while keeping
        // the original detach stamp. Only a still-valid reservation now
        // starts a durable active intent. A crash after this second write but
        // before its ACK has the usual unknown-outcome connection semantics.
        reservation.ActivationIntent = true;
        disconnected.Remove(reservation.Request.Claims.AccountId);
        if (checkpointStore is null) { CompleteAttach(reservation); return; }
        _ = DeliverPersistence(PersistAdmission(), error => new AdmissionPersisted(reservation, true, error), reservation.Request.Result);
    }

    private void RejectReservation(AdmissionReservation reservation)
    {
        var request = reservation.Request;
        pendingPersistenceResults.Remove(request.Result);
        if (!pendingAdmissions.TryGetValue(request.Claims.AccountId, out var current) || !ReferenceEquals(current, reservation)) return;
        pendingAdmissions.Remove(request.Claims.AccountId);
        if (reservation.OriginalDetachedAt is long since) disconnected[request.Claims.AccountId] = since;
        admissionDirty = true;
    }

    private void CompleteAttach(AdmissionReservation reservation)
    {
        var request = reservation.Request; var claims = request.Claims;
        pendingPersistenceResults.Remove(request.Result);
        pendingAdmissions.Remove(claims.AccountId);
        disconnected.Remove(claims.AccountId);
        var existing = sessions.Values.FirstOrDefault(session => session.Claims.AccountId == claims.AccountId);
        if (existing is not null) { existing.Peer.Stop("replaced_session"); Remove(existing.Peer.Id, false); }
        if (claims.Role == "watch" && !WatchTarget(claims, out _))
        { request.Peer.Stop("watch_target_unavailable"); request.Result.TrySetResult(false); return; }
        var attached = new Session(request.Peer, claims, reservation.Generation,
            claims.Role == "player" ? claims.PlayerSlot : ActiveMember(claims.WatchAccountId!)!.PlayerSlot);
        // Freeze before the first baseline: a later raw control may clear the
        // native scalar, but cannot change this session's owner-image contract.
        attached.OwnedCodecCompatible = claims.Role != "player" || request.Peer.SupportsNativeSteering ||
            simulation.GetNativePowerRaw(claims.PlayerSlot) < 0;
        sessions.Add(request.Peer.Id, attached);
        request.Peer.RuntimeMetrics?.SetIdentity(Spec.RoomId, Spec.RoomGeneration, attached.Generation, claims.Role, claims.PlayerSlot);
        controls.Register(request.Peer, Spec.RoomId, Spec.RoomGeneration, attached.Generation, claims.Role == "player", simulation.Config.WorldSize);
        request.Peer.MarkAdmitted();
        logger.LogInformation("room_peer_attached room={RoomId} generation={Generation} peer={Peer} session={Session} role={Role} slot={Slot}",
            Spec.RoomId, Spec.RoomGeneration, attached.Peer.Id, attached.Generation, claims.Role, attached.Observed);
        BeginBaseline(attached); SendInitialFeedback(attached); InitializeVoice(attached); PublishSocialArrival(attached); request.Result.TrySetResult(true);
    }

    private void Remove(Guid peerId, bool detached = true)
    {
        if (!sessions.Remove(peerId, out var session)) return;
        RevokeVoice(session);controls.Remove(peerId);
        if (detached && session.Claims.Role == "player")
        {
            long stamp = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            disconnected[session.Claims.AccountId] = stamp;
            if (pendingAdmissions.TryGetValue(session.Claims.AccountId, out var pending) && pending.OriginalDetachedAt is null)
                pending.OriginalDetachedAt = stamp;
            admissionDirty = true;
        }
        logger.LogInformation("room_peer_left room={RoomId} generation={Generation} peer={Peer} session={Session} role={Role} slot={Slot} reason={Reason} ack_tick={AckTick} authority_tick={Tick} pending_scene_bytes={PendingBytes}",
            Spec.RoomId, Spec.RoomGeneration, peerId, session.Generation, session.Claims.Role, session.Observed,
            session.Peer.CloseReason ?? "disconnected", session.Acknowledged?.Tick, simulation.Tick, session.PendingBytes);
        session.Peer.Stop("disconnected");
    }

    private Envelope Make(Session session, Action<Envelope> fill)
    {
        var envelope = new Envelope { ProtocolVersion = 1, RoomId = Spec.RoomId, RoomGeneration = Spec.RoomGeneration,
            SessionGeneration = session.Generation, SubscriptionGeneration = session.Subscription,
            BaselineId = session.BaselineId, ServerTick = (uint)simulation.Tick };
        fill(envelope); return envelope;
    }

    private bool Send(Session session, Envelope envelope, bool priority = false)
    {
        var bytes = Serialize(envelope);
        if (bytes.Length > session.Peer.MaxPayloadBytes)
        {
            if (envelope.PayloadCase is Envelope.PayloadOneofCase.Delta or Envelope.PayloadOneofCase.Baseline)
            { BeginBaselineWithReason(session, "scene_too_large"); return false; }
            session.Peer.Stop("output_limit"); return false;
        }
        bool accepted = priority ? session.Peer.SendPriority(bytes, AppClass(envelope)) : session.Peer.Send(bytes, AppClass(envelope));
        if (envelope.Baseline is not null) runtimeMetrics.ScenePayloadSubmissions.ObserveBaseline(envelope.Baseline, accepted);
        else if (envelope.Delta is not null) runtimeMetrics.ScenePayloadSubmissions.ObserveDelta(envelope.Delta, accepted);
        if (!accepted) session.Peer.Stop("output_limit");
        return accepted;
    }

    private void Error(Session session, string code) => Send(session,
        Make(session, envelope => envelope.Error = new ProtocolError { Code = code }));

    private void Handle(Session session, Envelope envelope, long enqueuedAt)
    {
        if (envelope.ProtocolVersion != 1 || envelope.RoomId != Spec.RoomId || envelope.RoomGeneration != Spec.RoomGeneration ||
            envelope.SessionGeneration != session.Generation) { session.Peer.Stop("wrong_session"); return; }
        // Player commands address the authenticated session's seat, not snapshot
        // entities. A replacement baseline must not invalidate in-flight actions.
        if (envelope.PayloadCase is Envelope.PayloadOneofCase.Input or Envelope.PayloadOneofCase.Split && envelope.SubscriptionGeneration == session.Subscription &&
            envelope.BaselineId != 0 && envelope.BaselineId <= session.BaselineId)
        {
            session.LastActivity = Stopwatch.GetTimestamp();
            if (envelope.PayloadCase == Envelope.PayloadOneofCase.Split) ReceiveSplit(session, envelope.Split, enqueuedAt);
            else ReceiveInput(session, envelope.Input, enqueuedAt);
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
                if (!envelope.Committed.StateSha256.Equals(pending.Snapshot.Hash)) { Error(session, "hash_mismatch"); BeginBaselineWithReason(session, "hash_mismatch"); return; }
                while (session.Pending.TryPeek(out var covered) && covered.StateId <= pending.StateId)
                { session.Pending.Dequeue(); session.PendingBytes -= covered.Bytes; }
                session.Acknowledged = pending.Snapshot;
                session.AcknowledgedStateId = envelope.Committed.StateId;
                // A transport/InputResult ACK is insufficient. Retire only the
                // contiguous journal covered by this exact canonical commit.
                if (pending.Snapshot.OwnedPrediction?.ActionBirths is { } committedBirths)
                    while (session.BirthReceipts.TryPeek(out var receipt) && receipt.Receipt.ReceiptSeq <= committedBirths.ReceiptTip)
                        session.BirthReceipts.Dequeue();
                session.Ready = session.HasCommittedBaseline = true;
                session.Peer.RuntimeMetrics?.SceneState(true, false);
                break;
            case Envelope.PayloadOneofCase.Input:
                ReceiveInput(session, envelope.Input, enqueuedAt); break;
            case Envelope.PayloadOneofCase.Split:
                ReceiveSplit(session, envelope.Split, enqueuedAt); break;
            case Envelope.PayloadOneofCase.Resync:
                if (Age(session.LastBaseline) < .2) { Error(session, "resync_rate"); return; }
                BeginBaselineWithReason(session, "client_resync"); break;
            case Envelope.PayloadOneofCase.Watch:
                if (session.Claims.Role != "watch") { Error(session, "watch_only"); return; }
                if (!WatchTarget(session.Claims, out int pinned) || envelope.Watch.PlayerSlot != pinned)
                { Error(session, "watch_target_locked"); return; }
                if (Age(session.LastBaseline) < .2) { Error(session, "watch_rate"); return; }
                session.Observed = (int)envelope.Watch.PlayerSlot; session.Subscription++;
                BeginBaselineWithReason(session, "watch_subscription"); break;
            case Envelope.PayloadOneofCase.FriendLocationGrant:
                AcceptFriendLocationGrant(session, envelope.FriendLocationGrant.Authorization); break;
            case Envelope.PayloadOneofCase.Heartbeat:
                if (!envelope.Heartbeat.Reply) Send(session, Make(session, reply => reply.Heartbeat = new Heartbeat
                    { ProbeId = envelope.Heartbeat.ProbeId, Reply = true }));
                break;
            default: Error(session, "unexpected_message"); break;
        }
    }

    private void ReceiveInput(Session session, InputFrame input, long enqueuedAt)
    {
        if (session.Peer.SupportsIndependentControls) { session.Peer.Stop("input_mode_mismatch"); return; }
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

    private void DrainControls()
    {
        foreach (var session in sessions.Values)
        {
            // Reliable initial Committed and an independent datagram can arrive
            // in either order. Retain the one bounded latest slot until commit;
            // its original ingress timestamp still bounds the control lease.
            if (!session.HasCommittedBaseline && !ended) continue;
            if (!controls.Take(session.Peer.Id, out var received)) continue;
            received = received with { AcceptedAt = Stopwatch.GetTimestamp() };
            session.LastActivity = received.EnqueuedAt;
            session.LastControlSeq = received.Frame.ControlSeq;
            if (!session.HasCommittedBaseline || ended)
            {
                SendControlResult(session, new ControlResult { ControlSeq = received.Frame.ControlSeq, Result = "resync_rejected",
                    MailboxMicros = InputTickScheduler.ElapsedMicros(received.EnqueuedAt, received.AcceptedAt) });
                continue;
            }
            if (session.Claims.Role == "watch")
            {
                session.CameraView = received.Frame.CameraView?.Clone();
                continue; // Camera metadata never becomes player input or changes the pinned target.
            }
            session.LastControlActivity = received.EnqueuedAt;
            session.HasControl = true;
            session.PendingControl = received;
        }
    }

    private void ReceiveSplit(Session session, SplitFrame split, long enqueuedAt)
    {
        if (!session.Peer.SupportsIndependentControls) { session.Peer.Stop("input_mode_mismatch"); return; }
        if (session.Claims.Role != "player") { Error(session, "spectator_input"); return; }
        if(split.FeedClick&&!session.Peer.SupportsFeedClicks||!split.FeedClick&&(split.ClickMilliseconds!=0||split.CenteredFeed||split.TargetRelativeFeed)||split.ClickMilliseconds>(ulong)long.MaxValue)
        {session.Peer.Stop("invalid_feed_click");return;}
        if (split.ActionSeq == 0 || split.ActionSeq == uint.MaxValue ||
            !NativeInputCodec.TryDecodeActionDirection(split, out _) ||
            (split.CapturedDirection is not null && !session.Peer.SupportsNativeSteering))
        { session.Peer.Stop("invalid_input"); return; }
        if (split.ActionSeq <= session.LastInputSeq)
        {
            if (session.Results.TryGetValue(split.ActionSeq, out var previous)) SendInputResult(session, previous);
            return;
        }
        if (split.ActionSeq != session.LastInputSeq + 1) { Error(session, "input_gap"); return; }
        if (session.Splits.Count >= 32) { session.Peer.Stop("input_queue_limit"); return; }
        session.LastInputSeq = session.AcceptedSplitSeq = split.ActionSeq;
        long acceptedAt = Stopwatch.GetTimestamp();
        var received = new ReceivedSplit(split.Clone(), acceptedAt, InputTickScheduler.ElapsedMicros(enqueuedAt, acceptedAt), enqueuedAt);
        if (!session.HasCommittedBaseline || ended)
        {
            session.LastSplitSeq = split.ActionSeq;
            RecordResult(session, SplitResult(received, "resync_rejected"));
            return;
        }
        session.Splits.Enqueue(received);
    }

    private static InputResult SplitResult(ReceivedSplit received, string reason) => new()
    {
        InputSeq = received.Frame.ActionSeq, SplitActionSeq = received.Frame.FeedClick?0:received.Frame.ActionSeq, Result = reason,
        QueueMicros = InputTickScheduler.ElapsedMicros(received.EnqueuedAt, Stopwatch.GetTimestamp()), MailboxMicros = received.MailboxMicros
    };

    private void Step()
    {
        // A paused/restored or finished Domain cannot consume an attempt.
        // Keep the bounded latest control/action queues intact until a real
        // simulation step can run; normal lease/arrival expiry is checked on
        // resume. Selecting first would lose a split and leave its held
        // control permanently ahead of the executed snapshot watermark.
        if (simulation.Phase != MatchPhase.Playing) return;
        long selectionStarted = Stopwatch.GetTimestamp();
        Array.Clear(commands);
        Array.Clear(actionSources);
        inputResults.Clear();
        controlResults.Clear();
        selectedExecutions.Clear();
        long performedSplits = 0;
        foreach (var session in sessions.Values)
        {
            if (session.Claims.Role != "player") continue;
            if (!CheckActionBirthWindow(session)) continue;
            if (session.Peer.SupportsIndependentControls)
            {
                uint selectedControlSeq = 0, selectedSplitSeq = 0;
                ViewRect? selectedCameraView = null;
                if (!session.HasCommittedBaseline)
                {
                    session.HeldCommand = new PlayerCommand(); session.HasControl = false;
                    session.FeedStreamHeld = false;
                    session.PendingControl = null; CancelInputs(session, "resync_rejected"); continue;
                }
                if (!session.HasControl || Age(session.LastControlActivity) >= 3)
                {
                    // Losing the unreliable control stream releases movement
                    // and feed, but does not cancel a fresh reliable action.
                    session.HeldCommand = new PlayerCommand(); session.HasControl = false;
                    session.FeedStreamHeld = false;
                    if (session.PendingControl is { } expiredControl)
                        SendControlResult(session, new ControlResult { ControlSeq = expiredControl.Frame.ControlSeq, Result = "input_expired",
                            QueueMicros = InputTickScheduler.ElapsedMicros(expiredControl.AcceptedAt, Stopwatch.GetTimestamp()),
                            MailboxMicros = InputTickScheduler.ElapsedMicros(expiredControl.EnqueuedAt, expiredControl.AcceptedAt) });
                    session.PendingControl = null;
                }
                else if (session.PendingControl is { } control)
                {
                    var frame = control.Frame;
                    if (!SelectFeedStream(session, frame))
                    { session.PendingControl = null; session.HeldCommand = new PlayerCommand(); session.HasControl = false; continue; }
                    if (!NativeInputCodec.TryDecodeControl(frame, out var selectedCommand))
                        throw new InvalidDataException("Admitted control lost its validated steering sample");
                    selectedCommand.FastHeldFeed = frame.FeedHeld && session.Peer.SupportsHeldFeed80;
                    selectedCommand.SplitRatio = .5f;
                    session.HeldCommand = selectedCommand;
                    controlResults.Add((session, control)); session.PendingControl = null;
                    selectedControlSeq = frame.ControlSeq;
                    selectedCameraView = frame.CameraView;
                }
                var command = session.HeldCommand;
                while (session.Splits.TryPeek(out var pendingSplit) && Age(pendingSplit.ArrivedAt) >= 3)
                {
                    session.Splits.Dequeue(); session.LastSplitSeq = pendingSplit.Frame.ActionSeq;
                    RecordResult(session, SplitResult(pendingSplit, "input_expired"));
                }
                if (session.Splits.TryDequeue(out var split))
                {
                    if (!NativeInputCodec.TryDecodeActionDirection(split.Frame, out var capturedDirection))
                        throw new InvalidDataException("Admitted action lost its validated direction snapshot");
                    string disposition="processed";
                    if(split.Frame.FeedClick) {
                        long clientMs=(long)split.Frame.ClickMilliseconds,hostMs=(long)(Stopwatch.GetTimestamp()*(1000.0/Stopwatch.Frequency));
                        if(!session.ClickClockStarted){session.FirstClickHost=hostMs;session.FirstClickClient=clientMs;session.ClickClockStarted=true;}
                        // Preserve captured timing through jitter/batching, bounded by
                        // host elapsed time so a client cannot mint a future clock.
                        bool clockValid=clientMs>=session.FirstClickClient&&clientMs-session.FirstClickClient<=hostMs-session.FirstClickHost+250;
                        if(clockValid&&session.ClickGate.TrySelect(clientMs)){
                            command.Feed=false;command.FeedClick=true;command.FeedClickMilliseconds=clientMs;
                            command.FeedClickDirection=capturedDirection;
                            command.CenteredFeed=split.Frame.CenteredFeed;command.TargetRelativeFeed=split.Frame.TargetRelativeFeed;
                        }else disposition="click_rate";
                    }else {
                        command.Split=command.HasSplitDirection=true;command.SplitDirection=capturedDirection;performedSplits++;
                    }
                    session.LastSplitSeq=selectedSplitSeq=split.Frame.ActionSeq;
                    inputResults.Add((session,new ReceivedInput(new InputFrame {InputSeq=split.Frame.ActionSeq,
                        SplitActionSeq=split.Frame.FeedClick?0:split.Frame.ActionSeq},split.EnqueuedAt,split.MailboxMicros),disposition));
                }
                commands[session.Claims.PlayerSlot] = command;
                if (ActionBirthsEnabled(session)||command.FeedClick)
                    actionSources[session.Claims.PlayerSlot] = new SimulationActionSource(session.Generation, command.Split?selectedSplitSeq:0,
                        session.FeedStreamHeld ? session.FeedStreamSeq : 0, session.FeedStreamHeld ? session.NextEmissionOrdinal : 0);
                if (selectedControlSeq != 0 || selectedSplitSeq != 0)
                    selectedExecutions.Add((session, selectedControlSeq, selectedSplitSeq, selectedCameraView));
                continue;
            }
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
                if (session.HeldCommand.Split) performedSplits++;
                session.LastSplitSeq = Math.Max(session.LastSplitSeq, input.SplitActionSeq);
                inputResults.Add((session, received, "processed"));
            }
            commands[session.Claims.PlayerSlot] = session.HeldCommand;
            session.HeldCommand.Split = false;
        }
        runtimeMetrics.InputSelection.Observe(Stopwatch.GetElapsedTime(selectionStarted).TotalMicroseconds);
        int beforeTick = simulation.Tick;
        if (replayIdentities is not null)
        {
            Array.Clear(replayIdentities);
            foreach (var session in sessions.Values)
                if (session.Claims.Role == "player")
                {
                    int slot = session.Claims.PlayerSlot;
                    replayIdentities[slot] = new SimulationInputIdentity(session.Generation,
                        session.HasControl ? session.LastControlSeq : 0, commands[slot].Split||commands[slot].FeedClick ? session.LastSplitSeq : 0);
                }
        }
        // These calls stay on the actor thread with its private selected
        // batch and no await. Audit failure cannot step authority twice.
        replayAudit?.Begin(commands, replayIdentities);
        long simulationStarted = Stopwatch.GetTimestamp();
        simulation.Step(commands, actionSources);
        uint simulationMicros = InputTickScheduler.ElapsedMicros(simulationStarted, Stopwatch.GetTimestamp());
        ObserveDiagnosticSimulation(simulationMicros / 1000d);
        replayAudit?.Complete();
        if (simulation.Tick != beforeTick)
        {
            foreach (var (session, controlSeq, splitSeq, cameraView) in selectedExecutions)
            {
                session.ExecutedControlSeq = Math.Max(session.ExecutedControlSeq, controlSeq);
                session.ExecutedSplitSeq = Math.Max(session.ExecutedSplitSeq, splitSeq);
                if (controlSeq != 0) session.CameraView = cameraView?.Clone();
            }
            foreach (var session in sessions.Values)
                if (ActionBirthsEnabled(session) && !session.BirthWindowClosed) CollectActionBirths(session);
            runtimeMetrics.Simulation.Observe(simulationMicros);
            ObserveAuthorityMetrics();
            PublishMatchFeedback();
        }
        long resultsStarted = Stopwatch.GetTimestamp();
        foreach (var (session, received) in controlResults)
        {
            if (received.Frame.FeedHeld) Interlocked.Increment(ref feedActions);
            SendControlResult(session, new ControlResult { ControlSeq = received.Frame.ControlSeq, AppliedTick = (uint)simulation.Tick,
                Result = "processed", QueueMicros = InputTickScheduler.ElapsedMicros(received.AcceptedAt, Stopwatch.GetTimestamp()),
                MailboxMicros = InputTickScheduler.ElapsedMicros(received.EnqueuedAt, received.AcceptedAt), SimulationMicros = simulationMicros });
        }
        foreach (var (session, received, disposition) in inputResults)
        {
            var input = received.Frame;
            var result = new InputResult { InputSeq = input.InputSeq, SplitActionSeq = input.SplitActionSeq,
                AppliedTick = disposition == "processed" ? (uint)simulation.Tick : 0, Result = disposition,
                QueueMicros = InputTickScheduler.QueueMicros(received, Stopwatch.GetTimestamp()),
                MailboxMicros = received.MailboxMicros, SimulationMicros = simulationMicros,
                FeedClickBorn=disposition=="processed"&&commands[session.Claims.PlayerSlot].FeedClick&&simulation.CaptureActionTrace(session.Claims.PlayerSlot).BirthCount>0 };
            if (disposition == "processed")
            {
                Interlocked.Increment(ref processedInputs);
                if (input.FeedHeld||commands[session.Claims.PlayerSlot].FeedClick) Interlocked.Increment(ref feedActions);
            }
            else if (disposition == "superseded") Interlocked.Increment(ref supersededInputCount);
            UpdateMaximum(ref maxInputQueueMicros, result.QueueMicros);
            UpdateMaximum(ref maxInputMailboxMicros, result.MailboxMicros);
            UpdateMaximum(ref maxInputSimulationMicros, result.SimulationMicros);
            RecordResult(session, result);
        }
        Interlocked.Add(ref splitActions, performedSplits);
        inputResults.Clear();
        supersededInputs.Clear();
        controlResults.Clear();
        selectedExecutions.Clear();
        runtimeMetrics.InputResults.Observe(Stopwatch.GetElapsedTime(resultsStarted).TotalMicroseconds);
    }

    private void BeginBaseline(Session session) => BeginBaselineWithReason(session, "initial");

    private void BeginBaselineWithReason(Session session, string reason)
    {
        diagnosticBaselines++;
        if (session.LastBaselineLog == 0 || Age(session.LastBaselineLog) >= 5)
        {
            session.LastBaselineLog = Stopwatch.GetTimestamp();
            logger.LogInformation("room_baseline room={RoomId} peer={Peer} reason={Reason} tick={Tick} ack_tick={AckTick} pending_states={PendingStates} pending_bytes={PendingBytes}",
                Spec.RoomId, session.Peer.Id, reason, simulation.Tick, session.Acknowledged?.Tick, session.Pending.Count, session.PendingBytes);
        }
        if (!CheckActionBirthWindow(session)) return;
        if (!session.HasCommittedBaseline)
        {
            CancelInputs(session, "resync_rejected");
            session.HeldCommand = new PlayerCommand();
        }
        session.BaselineId = ++baselineCounter; session.Ready = false;
        session.Peer.RuntimeMetrics?.SceneState(session.HasCommittedBaseline, true);
        controls.Baseline(session.Peer.Id, session.BaselineId, session.Subscription);
        session.Acknowledged = null; session.AcknowledgedStateId = 0;
        session.Pending.Clear(); session.PendingBytes = 0;
        var snapshot = CaptureView(session, null);
        uint stateId = ++session.NextStateId;
        session.LastBaseline = Stopwatch.GetTimestamp();
        SceneBaseline baseline;
        using (new RuntimeMetricScope(runtimeMetrics.BaselineBuild))
            baseline = SceneReplication.Baseline(snapshot, simulation,
                session.Claims.Role == "player" ? session.Claims.PlayerSlot : -1, stateId, Spec.ViewCoe);
        baseline.IndependentControls = session.Peer.SupportsIndependentControls;
        baseline.SpectatorCamera = session.Peer.SupportsSpectatorCamera && session.Peer.SupportsIndependentControls;
        baseline.FriendLocations = session.Peer.SupportsFriendLocations;
        baseline.Friends.Add(CaptureFriendLocations(session));
        baseline.FeedClicks=session.Peer.SupportsFeedClicks&&session.Peer.SupportsIndependentControls;
        baseline.HeldFeed80=session.Peer.SupportsHeldFeed80&&session.Peer.SupportsIndependentControls;
        baseline.NativeSteering=session.Peer.SupportsNativeSteering&&session.Peer.SupportsIndependentControls;
        baseline.PackedOwnedPhysics = baseline.OwnedPrediction is not null && session.Peer.SupportsPackedOwnedPhysics;
        PrepareOwnedPhysics(session, baseline.OwnedPrediction);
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
        var payload = Serialize(baseline);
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
        bool fullyAccepted = Send(session, Make(session, envelope => envelope.BaselineBegin = new BaselineBegin
        {
            StateId = baseline.StateId, ChunkCount = (uint)chunkCount, TotalBytes = (uint)payload.Length,
            PayloadSha256 = ByteString.CopyFrom(digest)
        }));
        for (int index = 0; index < chunkCount; index++)
        {
            int offset = index * chunkBytes;
            int count = Math.Min(chunkBytes, payload.Length - offset);
            fullyAccepted &= Send(session, Make(session, envelope => envelope.BaselineChunk = new BaselineChunk
            {
                StateId = baseline.StateId, Index = (uint)index,
                Payload = ByteString.CopyFrom(payload, offset, count)
            }));
        }
        runtimeMetrics.ScenePayloadSubmissions.ObserveBaseline(baseline, fullyAccepted);
    }

    private void CancelInputs(Session session, string reason)
    {
        while (session.Splits.TryDequeue(out var split)) RecordResult(session, SplitResult(split, reason));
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
        // Non-executed terminal attempts also resolve provisional split keys,
        // but never advance processed_split_seq or pretend to have a child.
        if (ActionBirthsEnabled(session) && result.SplitActionSeq != 0 && result.Result != "processed" &&
            !session.Results.ContainsKey(result.InputSeq))
            AppendActionBirthReceipt(session, new ActionBirthReceipt { Kind = ActionBirthKind.Split,
                SpawnVersion = (uint)simulation.SpawnVersions[session.Claims.PlayerSlot], SplitActionSeq = result.SplitActionSeq,
                Disposition = result.Result == "input_expired" ? ActionDisposition.Expired :
                    result.Result == "resync_rejected" ? ActionDisposition.Rejected : ActionDisposition.Cancelled });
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

    private void SendControlResult(Session session, ControlResult result) =>
        Send(session, Make(session, envelope => envelope.ControlResult = result),
            priority: session.HasCommittedBaseline && session.PriorityResultsAllowed);

    private void ObserveAuthorityMetrics()
    {
        if(authorityMetricsDisabled)return;
        try { runtimeMetrics.ObserveAuthority(simulation); }
        catch(Exception error) when(error is not OutOfMemoryException)
        {
            authorityMetricsDisabled=true;
            logger.LogError(error,"Authority metrics disabled; room continues: {RoomId}",Spec.RoomId);
        }
    }

    private void Publish(Session session)
    {
        if (session.Claims.Role == "watch" && !WatchTarget(session.Claims, out _))
        { session.Peer.Stop("watch_target_unavailable"); return; }
        if (!CheckActionBirthWindow(session) || session.Peer.Lifetime.IsCancellationRequested) return;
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
            BeginBaselineWithReason(session, "state_ack_lag");
            return;
        }
        if (session.Peer.SupportsLatestState)
        {
            PublishLatest(session);
            return;
        }
        if (session.Sent is null || !session.Ready || session.Pending.Count >= MaxUncommittedStates ||
            session.PendingBytes >= MaxUncommittedDeltaBytes || simulation.Tick == session.Sent.Tick) return;
        var current = CaptureView(session, session.Sent.View);
        uint nextStateId = session.NextStateId + 1;
        // WebSocket preserves order. Chain from the last sent state while
        // retaining a bounded window until its canonical hashes are committed.
        Ball.Network.V1.SceneDelta delta;
        using (new RuntimeMetricScope(runtimeMetrics.DeltaBuild))
            delta = SceneReplication.Delta(session.Sent, current, simulation,
                session.SentStateId, nextStateId, session.Peer.SupportsCompactDeltas, Spec.ViewCoe);
        delta.Friends.Add(CaptureFriendLocations(session));
        PrepareOwnedPhysics(session, delta.OwnedPrediction);
        var deltaEnvelope = Make(session, envelope => envelope.Delta = delta);
        // A large AOI change must recover through the bounded baseline path instead of
        // reaching Peer.Send and being mistaken for a broken connection.
        if (DeltaRequiresBaseline(deltaEnvelope))
        {
            BeginBaselineWithReason(session, "large_aoi_delta");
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
        var current = CaptureView(session, session.Sent?.View);
        uint nextStateId = session.NextStateId + 1;
        Ball.Network.V1.SceneDelta delta;
        using (new RuntimeMetricScope(runtimeMetrics.DeltaBuild))
            delta = SceneReplication.Delta(session.Acknowledged, current, simulation,
                session.AcknowledgedStateId, nextStateId, session.Peer.SupportsCompactDeltas, Spec.ViewCoe);
        delta.Friends.Add(CaptureFriendLocations(session));
        PrepareOwnedPhysics(session, delta.OwnedPrediction);
        var envelope = Make(session, message => message.Delta = delta);
        int bytes = envelope.CalculateSize();
        if (bytes > session.Peer.MaxLatestPayloadBytes || bytes > MaxUncommittedDeltaBytes)
        { BeginBaselineWithReason(session, "large_latest_delta"); return; }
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
        bool accepted = session.Peer.SendLatest(Serialize(envelope), RuntimeAppClass.Delta);
        runtimeMetrics.ScenePayloadSubmissions.ObserveDelta(delta, accepted);
        if (!accepted) { session.Peer.Stop("output_limit"); return; }
        Interlocked.Increment(ref latestStatesSent);
    }

    // False means stop without a final checkpoint, including crash/recovery
    // fixtures. Only the registry's explicit DELETE path finalizes players.
    public Task StopAsync(bool persist) => StopCoreAsync(persist, false);
    internal Task StopForDeletionAsync() => StopCoreAsync(false, true);

    private async Task StopCoreAsync(bool persist, bool finalizeForDeletion)
    {
        lifetime.Cancel();
        try
        {
            await loop.ConfigureAwait(false);
            if ((persist || finalizeForDeletion) && participantVersion > Volatile.Read(ref durableParticipantVersion))
                await PersistAdmission().ConfigureAwait(false);
            if (finalizeForDeletion)
            {
                playerHistory.CompleteAll(simulation, simulation.Phase == MatchPhase.Finished ? "finished" : "left",
                    timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
                try { checkpointStore?.PlayerHistory.Save(playerHistory.Snapshot()); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { throw new RoomPlayerHistoryPersistenceException(error); }
            }
            if (persist && checkpointStore is not null)
            {
                checkpointStore.Enqueue(Spec, CaptureCheckpointForPersistence(), CaptureAdmission());
                await checkpointStore.FlushAsync().ConfigureAwait(false);
            }
        }
        finally { replayAudit?.Dispose(); lifetime.Dispose(); }
    }

    public async ValueTask DisposeAsync() => await StopAsync(true).ConfigureAwait(false);

    private void TryPersistPlayerHistory()
    {
        if (participantVersion > Volatile.Read(ref durableParticipantVersion)) { historyDirty = true; return; }
        try
        {
            checkpointStore?.PlayerHistory.Save(playerHistory.Snapshot());
            historyDirty = false; historyPersistenceError = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            historyDirty = true; historyPersistenceError = error.Message;
            nextHistoryWriteAtUnixMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds() + 1000;
            logger.LogWarning(error, "Player history pending durable retry: {RoomId}", Spec.RoomId);
        }
    }

    internal void FlushPlayerHistoryAfterStop()
    {
        if (!loop.IsCompleted) throw new InvalidOperationException("Actor has not stopped");
        checkpointStore?.PlayerHistory.Save(playerHistory.Snapshot());
    }
}
