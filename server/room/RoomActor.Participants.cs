using Ball.Domain;

namespace Ball.RoomServer;

public sealed record RoomParticipationSnapshot(string RoomId, uint RoomGeneration, string RequestId, string Phase,
    MemberSpec[] CurrentMembers, RoomLatePlayer[] LatePlayers, string[] RetiredAccounts, int AiSeats);
public sealed record RoomLateJoinRequest(string AccountId, string Nickname, string TargetAccountId);

public sealed partial class RoomActor
{
    public const int MinimumLateJoinAiSeats = 10;
    private const int MaxHistoricalParticipants = 2048;
    private sealed record LateJoin(string AccountId, string Nickname, string TargetAccountId,
        TaskCompletionSource<RoomLatePlayer> Result) : Work;
    private sealed record ReadParticipants(TaskCompletionSource<RoomParticipationSnapshot> Result) : Work;
    private sealed record LateRosterPersisted(long Version, Exception? Error) : Work;
    private readonly List<RoomLatePlayer> latePlayers = new();
    private readonly Dictionary<string, List<TaskCompletionSource<RoomLatePlayer>>> lateJoinWaiters = new(StringComparer.Ordinal);
    private long participantVersion, durableParticipantVersion, nextRosterRetryAtUnixMs;
    private bool rosterPersistenceInFlight;
    private RoomSpec sceneSpecification = null!;

    // Immutable first admission identities are retained for result/reward history.
    private MemberSpec[] AdmittedMembers() => Spec.Members.Concat(latePlayers.Select(player =>
        new MemberSpec(player.AccountId, player.PlayerSlot, player.Nickname))).DistinctBy(member => member.AccountId).ToArray();
    private RoomLatePlayer? LatestAdmission(string accountId) => latePlayers.LastOrDefault(player => player.AccountId == accountId);
    private uint AdmissionEpoch(string accountId) => LatestAdmission(accountId)?.AdmissionEpoch ?? 0;
    private MemberSpec? MemberForAccount(string accountId) => LatestAdmission(accountId) is { } late
        ? new(late.AccountId, late.PlayerSlot, late.Nickname) : Spec.Members.FirstOrDefault(member => member.AccountId == accountId);
    private MemberSpec? MemberForSlot(int slot) => latePlayers.LastOrDefault(player => player.PlayerSlot == slot) is { } late
        ? new MemberSpec(late.AccountId, late.PlayerSlot, late.Nickname) : Spec.Members.FirstOrDefault(member => member.PlayerSlot == slot);
    private MemberSpec[] CurrentSeatMembers() => Spec.Members.Concat(latePlayers.Select(player =>
        new MemberSpec(player.AccountId, player.PlayerSlot, player.Nickname))).GroupBy(member => member.PlayerSlot)
        .Select(group => group.Last()).Where(member => MemberForAccount(member.AccountId) == member).ToArray();
    private MemberSpec? ActiveMember(string accountId)
    {
        var member = MemberForAccount(accountId);
        return member is not null && !retired.Contains(accountId) && MemberForSlot(member.PlayerSlot)?.AccountId == accountId ? member : null;
    }
    private bool ReplaceableAi(int slot) => !simulation.IsHumanControlled(slot) &&
        (MemberForSlot(slot) is not { } member || ActiveMember(member.AccountId)?.PlayerSlot != slot);
    private void RefreshHistorySeats() => playerHistory.SetCurrentSeats(CurrentSeatMembers(),
        latePlayers.Where(player => player.AdmissionEpoch > 0 && !retired.Contains(player.AccountId)).Select(player => player.AccountId));
    private bool WatchTarget(AdmissionClaims claims, out int slot)
    {
        var target = claims.WatchAccountId is null ? null : ActiveMember(claims.WatchAccountId);
        slot = target?.PlayerSlot ?? -1;
        return claims.Role == "watch" && target is not null;
    }

    private void InitializeLatePlayers(MatchSimulationCheckpoint? checkpoint, RoomAdmissionCheckpoint? admission)
    {
        var saved = admission?.LatePlayers ?? [];
        if (saved.Length + Spec.Members.Length > MaxHistoricalParticipants || saved.Length > 0 &&
            (checkpoint is null || Spec.Mode != "free")) throw new ArgumentException("Invalid late participant checkpoint");
        var departed = new HashSet<string>(admission?.RetiredAccounts ?? [], StringComparer.Ordinal);
        var left = new HashSet<string>((admission?.History?.Results ?? []).Where(result => result.Outcome == "left").Select(result => result.AccountId), StringComparer.Ordinal);
        foreach (var player in saved)
        {
            var prior = player is null ? null : MemberForAccount(player.AccountId);
            if (player is null || string.IsNullOrWhiteSpace(player.AccountId) || player.AccountId.Length > 128 ||
                string.IsNullOrWhiteSpace(player.Nickname) || player.Nickname.Length > 32 ||
                player.PlayerSlot < 0 || player.PlayerSlot >= Spec.Players || player.JoinedTick < 0 ||
                player.JoinedTick > checkpoint!.Tick || player.TargetAccountId is { Length: > 128 } ||
                (prior is null ? player.AdmissionEpoch != 0 :
                    AdmissionEpoch(player.AccountId) == uint.MaxValue || player.AdmissionEpoch != AdmissionEpoch(player.AccountId) + 1 || !left.Contains(player.AccountId)))
                throw new ArgumentException("Invalid late participant identity");
            latePlayers.Add(player);
        }
        foreach (var account in AdmittedMembers())
        {
            var current = MemberForAccount(account.AccountId)!;
            if (!departed.Contains(account.AccountId) && MemberForSlot(current.PlayerSlot)?.AccountId != account.AccountId)
                throw new ArgumentException("Conflicting active late participant seat");
        }
        participantVersion = durableParticipantVersion = latePlayers.Count;
        RefreshSceneRoster();
    }

    private void RefreshSceneRoster()
    {
        sceneSpecification = Spec with { Members = CurrentSeatMembers().OrderBy(member => member.PlayerSlot).ToArray() };
        worldSnapshot = null;
    }

    public async Task<RoomLatePlayer> AdmitLatePlayerAsync(string accountId, string nickname, string targetAccountId,
        CancellationToken cancellation)
    {
        var result = new TaskCompletionSource<RoomLatePlayer>(TaskCreationOptions.RunContinuationsAsynchronously);
        await mailbox.Writer.WriteAsync(new LateJoin(accountId, nickname, targetAccountId, result), cancellation);
        return await result.Task.WaitAsync(cancellation);
    }
    public async Task<RoomParticipationSnapshot> ParticipantsAsync(CancellationToken cancellation)
    {
        var result = new TaskCompletionSource<RoomParticipationSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        await mailbox.Writer.WriteAsync(new ReadParticipants(result), cancellation);
        return await result.Task.WaitAsync(cancellation);
    }
    private RoomParticipationSnapshot Participation()
    {
        // Unacknowledged writes reserve capacity but do not become a public
        // business membership until an atomic checkpoint contains the roster.
        int committed = checked((int)Volatile.Read(ref durableParticipantVersion));
        var admitted = Spec.Members.Concat(latePlayers.Take(committed).Select(player =>
            new MemberSpec(player.AccountId, player.PlayerSlot, player.Nickname))).ToArray();
        var currentAccounts = admitted.GroupBy(member => member.AccountId).ToDictionary(group => group.Key, group => group.Last());
        var confirmed = admitted.GroupBy(member => member.PlayerSlot).Select(group => group.Last())
            .Where(member => !retired.Contains(member.AccountId) && currentAccounts[member.AccountId] == member).ToArray();
        return new(Spec.RoomId, Spec.RoomGeneration, Spec.RequestId, simulation.Phase.ToString().ToLowerInvariant(),
            confirmed, latePlayers.Take(committed).ToArray(), retired.ToArray(),
            Enumerable.Range(0, Spec.Players).Count(ReplaceableAi));
    }
    private void LateJoinNow(LateJoin request)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.AccountId) || request.AccountId.Length > 128 ||
                string.IsNullOrWhiteSpace(request.Nickname) || request.Nickname.Length > 32 ||
                string.IsNullOrWhiteSpace(request.TargetAccountId) || request.TargetAccountId.Length > 128)
                throw new ArgumentException("invalid_participant");
            if (ended || simulation.Phase != MatchPhase.Playing) throw new InvalidOperationException("room_not_running");
            if (Spec.Mode != "free") throw new InvalidOperationException("team_match_join_not_allowed");
            var entry = LatestAdmission(request.AccountId);
            bool returning = retired.Contains(request.AccountId);
            if (entry is null && ActiveMember(request.AccountId) is { } existing)
            { request.Result.TrySetResult(new(existing.AccountId, existing.PlayerSlot, existing.Nickname, 0)); return; }
            if (entry is null || returning)
            {
                if (ActiveMember(request.TargetAccountId) is null) throw new InvalidOperationException("match_target_unavailable");
                var candidates = Enumerable.Range(0, Spec.Players).Where(ReplaceableAi).ToArray();
                if (candidates.Length <= MinimumLateJoinAiSeats) throw new InvalidOperationException("room_full");
                if (Spec.Members.Length + latePlayers.Count >= MaxHistoricalParticipants)
                    throw new InvalidOperationException("room_participant_limit");
                int slot = candidates.OrderBy(owner => simulation.PlayerMass[owner]).ThenBy(owner => owner).First();
                simulation.ReplaceAiParticipant(slot);
                commands[slot] = new PlayerCommand(); actionSources[slot] = default;
                uint epoch = MemberForAccount(request.AccountId) is null ? 0 : checked(AdmissionEpoch(request.AccountId) + 1);
                entry = new RoomLatePlayer(request.AccountId, slot, request.Nickname, simulation.Tick, epoch, request.TargetAccountId);
                retired.Remove(request.AccountId); disconnected.Remove(request.AccountId);
                latePlayers.Add(entry); participantVersion++;
                if (!returning) playerHistory.AddParticipant(new(entry.AccountId, entry.PlayerSlot, entry.Nickname));
                // Returning does not rewrite the immutable first departure or award twice.
                RefreshHistorySeats();
                historyDirty = true; admissionDirty = true;
                RefreshSceneRoster();
                replayAudit?.RebaseAfterAuthorityChange();
            }
            int version = latePlayers.FindLastIndex(player => player.AccountId == request.AccountId) + 1;
            if (version <= Volatile.Read(ref durableParticipantVersion)) { request.Result.TrySetResult(entry); return; }
            if (!lateJoinWaiters.TryGetValue(request.AccountId, out var waiters))
                lateJoinWaiters.Add(request.AccountId, waiters = new());
            waiters.Add(request.Result); nextRosterRetryAtUnixMs = 0;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        { request.Result.TrySetException(error); }
    }
    private void ScheduleRosterPersistence()
    {
        if (participantVersion <= Volatile.Read(ref durableParticipantVersion) || rosterPersistenceInFlight ||
            timeProvider.GetUtcNow().ToUnixTimeMilliseconds() < nextRosterRetryAtUnixMs) return;
        rosterPersistenceInFlight = true;
        long version = participantVersion;
        _ = DeliverRosterPersistence(PersistAdmission(), version);
    }
    private async Task DeliverRosterPersistence(Task persistence, long version)
    {
        Exception? failure = null;
        try { await persistence.ConfigureAwait(false); }
        catch (Exception error) { failure = error; }
        try { await mailbox.Writer.WriteAsync(new LateRosterPersisted(version, failure), lifetime.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is OperationCanceledException or System.Threading.Channels.ChannelClosedException or ObjectDisposedException) { }
    }
    private void RosterPersistenceFinished(LateRosterPersisted completion)
    {
        rosterPersistenceInFlight = false;
        long durable = Volatile.Read(ref durableParticipantVersion);
        foreach (var pair in lateJoinWaiters.ToArray())
        {
            int version = latePlayers.FindLastIndex(player => player.AccountId == pair.Key) + 1;
            if (version > durable && version > completion.Version) continue;
            foreach (var waiter in pair.Value)
            {
                if (version <= durable) waiter.TrySetResult(latePlayers[version - 1]);
                else waiter.TrySetException(new IOException("participant_persistence_unavailable", completion.Error));
            }
            lateJoinWaiters.Remove(pair.Key);
        }
        if (completion.Error is not null) nextRosterRetryAtUnixMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds() + 1000;
        historyDirty = true;
    }
    private void MarkParticipantsDurable(long version)
    {
        long current;
        do { current = Volatile.Read(ref durableParticipantVersion); if (current >= version) return; }
        while (Interlocked.CompareExchange(ref durableParticipantVersion, version, current) != current);
    }
    private void FailLateJoinWaiters()
    {
        foreach (var waiter in lateJoinWaiters.Values.SelectMany(values => values))
            waiter.TrySetException(new IOException("room_stopped"));
        lateJoinWaiters.Clear();
    }
}
