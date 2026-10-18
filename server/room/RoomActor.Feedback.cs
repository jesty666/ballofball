using Ball.Domain;
using Ball.Network.V1;

namespace Ball.RoomServer;

public sealed partial class RoomActor
{
    public const int MaxFeedbackNotices = 32;
    private int[]? feedbackSpawns, feedbackDeadlines;
    private SpawnProtection[] feedbackProtections = [];
    private bool feedbackProtectionDirty;
    private readonly Dictionary<(int Eater, int Victim), IngestionNotice> feedbackPairs = new();

    private void RefreshFeedbackProtections()
    {
        if (feedbackSpawns is null)
        {
            feedbackSpawns = new int[simulation.Config.Players];
            feedbackDeadlines = new int[simulation.Config.Players];
        }
        bool changed = false;
        for (int owner = 0; owner < feedbackSpawns.Length; owner++)
        {
            int deadline = simulation.PlayerMass[owner] > 0 && simulation.SpawnProtectionRemaining(owner) > 0
                ? simulation.SpawnProtectionUntilTick(owner) : 0;
            int spawn = deadline > 0 ? simulation.SpawnVersions[owner] : 0;
            if (deadline != feedbackDeadlines![owner] || spawn != feedbackSpawns[owner]) changed = true;
            feedbackDeadlines![owner] = deadline; feedbackSpawns[owner] = spawn;
        }
        if (!changed) return;
        var protections = new List<SpawnProtection>();
        for (int owner = 0; owner < feedbackSpawns.Length; owner++)
            if (feedbackDeadlines![owner] > 0)
                protections.Add(new SpawnProtection { OwnerSlot = (uint)owner, SpawnVersion = (uint)feedbackSpawns[owner],
                    UntilTick = (uint)feedbackDeadlines[owner] });
        feedbackProtections = protections.ToArray(); feedbackProtectionDirty = true;
    }

    private void SendFeedback(Session session, bool initial, IEnumerable<IngestionNotice> notices, SocialNotice? social = null)
    {
        var feedback = new MatchFeedback { Sequence = ++session.FeedbackSequence, Initial = initial };
        if(session.Peer.SupportsSpectatorCounts)
        {
            feedback.SpectatorCount = CountSpectators();
            session.FeedbackSpectators = feedback.SpectatorCount;
        }
        feedback.Ingestions.Add(notices); feedback.Protections.Add(feedbackProtections);
        if (social is not null) feedback.Social.Add(social);
        // Reliable normal lane: never consume/replace latest-state physics or
        // bypass baseline fragments, and never delay priority input results.
        Send(session, Make(session, e => e.Feedback = feedback));
    }

    private void SendInitialFeedback(Session session)
    {
        if (!session.Peer.SupportsMatchFeedback) return;
        RefreshFeedbackProtections();
        SendFeedback(session, true, Array.Empty<IngestionNotice>());
    }

    // A fresh transport ticket after a short disconnect must not spam the target.
    private readonly Dictionary<(string Viewer, string Target), long> socialWatchCooldown = new();
    private void PublishSocialArrival(Session arrival)
    {
        string? targetId;
        SocialNoticeKind kind;
        string name;
        int admissionIndex = -1;
        if (arrival.Claims.Role == "watch")
        {
            targetId = arrival.Claims.WatchAccountId;
            kind = SocialNoticeKind.Watching;
            name = arrival.Claims.DisplayName ?? "球友";
        }
        else
        {
            admissionIndex = latePlayers.FindLastIndex(player => player.AccountId == arrival.Claims.AccountId);
            if (admissionIndex < 0 || latePlayers[admissionIndex].JoinAnnounced) return;
            var admission = latePlayers[admissionIndex];
            targetId = admission.TargetAccountId; kind = SocialNoticeKind.Joined; name = admission.Nickname;
            // Mark even if the target is temporarily disconnected; never deliver
            // an old arrival when they later reconnect or the server restarts.
            latePlayers[admissionIndex] = admission with { JoinAnnounced = true }; admissionDirty = true;
        }
        if (targetId is null || targetId == arrival.Claims.AccountId || ActiveMember(targetId) is not { } target) return;
        var receiver = sessions.Values.FirstOrDefault(session => session.Claims.Role == "player" &&
            session.Claims.AccountId == targetId && session.Peer.SupportsMatchFeedback && session.Peer.SupportsSocialNotices &&
            !session.Peer.Lifetime.IsCancellationRequested);
        if (receiver is null) return;
        long now = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        if (kind == SocialNoticeKind.Watching)
        {
            var key = (arrival.Claims.AccountId, targetId);
            if (socialWatchCooldown.TryGetValue(key, out var until) && now < until) return;
            foreach (var expired in socialWatchCooldown.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray())
                socialWatchCooldown.Remove(expired);
            if (socialWatchCooldown.Count >= 1024) return;
            socialWatchCooldown[key] = now + 30_000;
        }
        RefreshFeedbackProtections();
        SendFeedback(receiver, false, Array.Empty<IngestionNotice>(), new SocialNotice { Kind = kind,
            ActorName = name, TargetSlot = (uint)target.PlayerSlot, EventTick = (uint)simulation.Tick });
    }

    private string FeedbackName(int owner) => sceneSpecification.Members.FirstOrDefault(m => m.PlayerSlot == owner)?.Nickname
        ?? "球友" + (owner + 1);

    private uint CountSpectators() => (uint)sessions.Values.Count(session => session.Claims.Role == "watch" &&
        session.HasCommittedBaseline && !session.Peer.Lifetime.IsCancellationRequested && WatchTarget(session.Claims, out _));

    private void PublishMatchFeedback()
    {
        bool subscribed = false;
        foreach (var candidate in sessions.Values)
            if (candidate.Peer.SupportsMatchFeedback) { subscribed = true; break; }
        if (!subscribed) return;
        RefreshFeedbackProtections(); feedbackPairs.Clear();
        foreach (var ingestion in simulation.LastIngestions)
        {
            if (!ingestion.EnemyEliminated) continue;
            var pair = (ingestion.Eater, ingestion.Victim);
            if (feedbackPairs.TryGetValue(pair, out var notice)) notice.Bodies++;
            else feedbackPairs.Add(pair, new IngestionNotice { EaterSlot = (uint)pair.Eater, VictimSlot = (uint)pair.Victim,
                EaterName = FeedbackName(pair.Eater), VictimName = FeedbackName(pair.Victim), Bodies = 1, EventTick = (uint)ingestion.Tick });
        }
        uint spectators = CountSpectators();
        // A replacement can leave the room total unchanged while its new
        // session still holds the pre-commit count from its initial feedback.
        bool spectatorsChanged = sessions.Values.Any(session => session.Peer.SupportsSpectatorCounts &&
            session.FeedbackSpectators != spectators);
        if (!feedbackProtectionDirty && feedbackPairs.Count == 0 && !spectatorsChanged) return;
        // Chunk pathological simultaneous collisions rather than permitting an
        // unbounded record or losing the physics stream's transport budget.
        var notices = feedbackPairs.Values.ToArray();
        for (int offset = 0; offset < Math.Max(1, notices.Length); offset += MaxFeedbackNotices)
        {
            var chunk = notices.Skip(offset).Take(MaxFeedbackNotices).ToArray();
            foreach (var session in sessions.Values)
                if (session.Peer.SupportsMatchFeedback && !session.Peer.Lifetime.IsCancellationRequested &&
                    (feedbackProtectionDirty || chunk.Length > 0 || session.Peer.SupportsSpectatorCounts && session.FeedbackSpectators != spectators))
                    SendFeedback(session, false, chunk);
        }
        feedbackProtectionDirty = false;
    }
}
