using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;

namespace Ball.RoomServer;

public sealed class RoomPlayerHistoryPersistenceException(Exception inner)
    : IOException("Room player results are not yet durable", inner);

public sealed record RoomPlayerResult(int SchemaVersion, string RoomId, uint RoomGeneration, string RequestId, string Mode,
    string AccountId, int PlayerSlot, string Nickname, string Outcome, int Rank, string RankScope, float FinalMass,
    int? BodyIngestions, int? PlayerEliminations, int? AliveTicks, double? AliveSeconds, double ElapsedSeconds,
    long? StartedAtUnixMs, long? EndedAtUnixMs, int Tick, string StatisticsScope);

public sealed record RoomLeaderboardRow(string? AccountId, int PlayerSlot, string Nickname, int TeamId, bool IsAi,
    int Rank, float FinalMass, int? BodyIngestions, int? PlayerEliminations, int? AliveTicks, double? AliveSeconds, string StatisticsScope);
public sealed record RoomLeaderboardTeam(int TeamId, int Rank, float FinalMass);
public sealed record RoomFinalLeaderboard(int SchemaVersion, string RoomId, uint RoomGeneration, string RequestId, string Mode,
    string Phase, int Tick, double ElapsedSeconds, long? EndedAtUnixMs, string RankScope, RoomLeaderboardRow[] Rows, RoomLeaderboardTeam[] Teams);

public sealed class RoomHistoryCheckpoint
{
    public int Version { get; set; } = 1;
    public long? StartedAtUnixMs { get; set; }
    public RoomPlayerResult[] Results { get; set; } = [];
    public RoomFinalLeaderboard? Leaderboard { get; set; }
    public MemberSpec[]? Participants { get; set; }
}

public sealed record RoomHistorySnapshot(int SchemaVersion, RoomSpec Spec, long? StartedAtUnixMs, RoomPlayerResult[] Results,
    RoomFinalLeaderboard? Leaderboard = null, MemberSpec[]? Participants = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] MemberSpec[]? FinalSeats = null);

// Actor-owned, bounded to the immutable admission roster. A member is frozen
// at their first departure or normal end, even if their old seat later runs AI.
public sealed class RoomPlayerHistoryLedger
{
    private readonly RoomSpec spec;
    private readonly Dictionary<string, MemberSpec> participants = new(StringComparer.Ordinal);
    private readonly Dictionary<int, MemberSpec> seatMembers = new();
    private readonly HashSet<string> returnedAccounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RoomPlayerResult> results = new(StringComparer.Ordinal);
    public long? StartedAtUnixMs { get; }
    private RoomFinalLeaderboard? leaderboard;

    public RoomPlayerHistoryLedger(RoomSpec spec, long? startedAtUnixMs, RoomHistoryCheckpoint? checkpoint = null,
        RoomHistorySnapshot? durable = null, MemberSpec[]? admittedMembers = null)
    {
        this.spec = spec;
        foreach (var member in spec.Members) AddParticipant(member);
        foreach (var member in admittedMembers ?? []) AddParticipant(member);
        foreach (var member in (checkpoint?.Participants ?? []).Concat(durable?.Participants ?? []))
            if (!participants.TryGetValue(member.AccountId, out var known) || known != member)
                throw new ArgumentException("Player history participant is not an admitted identity");
        if (checkpoint is not null && (checkpoint.Version != 1 || checkpoint.Results is null || checkpoint.Results.Length > participants.Count))
            throw new ArgumentException("Invalid player history checkpoint");
        StartedAtUnixMs = durable?.StartedAtUnixMs ?? checkpoint?.StartedAtUnixMs ?? startedAtUnixMs;
        foreach (var value in checkpoint?.Results ?? []) AddRestored(value);
        // The outbox may be newer than the room checkpoint if the process
        // stopped after flushing a result but before checkpointing retirement.
        foreach (var value in durable?.Results ?? []) AddRestored(value);
        leaderboard = durable?.Leaderboard ?? checkpoint?.Leaderboard;
        if (leaderboard is not null && (leaderboard.SchemaVersion != 1 || leaderboard.Phase != "finished" ||
            leaderboard.RoomId != spec.RoomId || leaderboard.RoomGeneration != spec.RoomGeneration ||
            leaderboard.RequestId != spec.RequestId || leaderboard.Mode != spec.Mode || leaderboard.Rows.Length != spec.Players))
            throw new ArgumentException("Invalid final leaderboard checkpoint");
    }

    private void AddRestored(RoomPlayerResult value)
    {
        if (value.RoomId != spec.RoomId || value.RoomGeneration != spec.RoomGeneration || value.RequestId != spec.RequestId ||
            value.Mode != spec.Mode || !participants.TryGetValue(value.AccountId, out var member) ||
            member.PlayerSlot != value.PlayerSlot || member.Nickname != value.Nickname ||
            value.Outcome is not ("left" or "finished") || value.SchemaVersion != 1)
            throw new ArgumentException("Player history identity mismatch");
        if (results.TryGetValue(value.AccountId, out var previous) && previous != value)
            throw new ArgumentException("Conflicting player history checkpoint");
        results[value.AccountId] = value;
    }

    public RoomPlayerResult CompleteMember(MatchSimulation simulation, string accountId, string outcome, long? nowUnixMs)
    {
        if (results.TryGetValue(accountId, out var result)) return result;
        if (outcome is not ("left" or "finished")) throw new ArgumentException("Invalid player outcome", nameof(outcome));
        var member = participants.GetValueOrDefault(accountId)
            ?? throw new ArgumentException("Account is not an admitted member", nameof(accountId));
        var statistics = simulation.GetPlayerMatchStatistics(member.PlayerSlot);
        result = new RoomPlayerResult(1, spec.RoomId, spec.RoomGeneration, spec.RequestId, spec.Mode,
            member.AccountId, member.PlayerSlot, member.Nickname, outcome,
            simulation.TeamRank(member.PlayerSlot), spec.Mode == "teams" ? "team" : "player", simulation.PlayerMass[member.PlayerSlot],
            statistics.BodyIngestions, statistics.PlayerEliminations, statistics.AliveTicks,
            statistics.AliveTicks is int alive ? alive * Math.Round((double)MatchConfig.Step, 6) : null, simulation.Elapsed,
            StartedAtUnixMs, nowUnixMs, simulation.Tick,
            statistics.Complete ? "authoritative_player_bodies_and_alive_ticks_v1" : "legacy_unknown");
        results.Add(accountId, result); return result;
    }

    public void CompleteAll(MatchSimulation simulation, string outcome, long? nowUnixMs)
    { foreach (var member in participants.Values) CompleteMember(simulation, member.AccountId, outcome, nowUnixMs); }

    public void AddParticipant(MemberSpec member)
    {
        if (member is null || string.IsNullOrWhiteSpace(member.AccountId) || member.AccountId.Length > 128 ||
            string.IsNullOrWhiteSpace(member.Nickname) || member.Nickname.Length > 32 || member.PlayerSlot < 0 || member.PlayerSlot >= spec.Players)
            throw new ArgumentException("Invalid player history participant");
        if (participants.TryGetValue(member.AccountId, out var prior))
        { if (prior != member) throw new ArgumentException("Conflicting player history participant"); return; }
        if (participants.Count >= 2048) throw new InvalidOperationException("Room participant history limit");
        participants.Add(member.AccountId, member); seatMembers[member.PlayerSlot] = member;
    }

    public void SetCurrentSeats(IEnumerable<MemberSpec> members, IEnumerable<string>? returning = null)
    {
        returnedAccounts.Clear();foreach (var id in returning ?? []) returnedAccounts.Add(id);
        seatMembers.Clear();
        foreach (var member in members)
        {
            if (!participants.ContainsKey(member.AccountId) || !seatMembers.TryAdd(member.PlayerSlot, member))
                throw new ArgumentException("Invalid current participant seats");
        }
    }

    // This is deliberately independent of frozen personal departures. Their old
    // seat may continue under AI, and the final board must show that final state.
    public RoomFinalLeaderboard FreezeFinalLeaderboard(MatchSimulation simulation, long? endedAtUnixMs)
    {
        if (simulation.Phase != MatchPhase.Finished) throw new InvalidOperationException("Match has not finished");
        if (leaderboard is not null) return leaderboard;
        var members = seatMembers;
        var rows = new RoomLeaderboardRow[spec.Players];
        for (int slot = 0; slot < rows.Length; slot++)
        {
            members.TryGetValue(slot, out var member);
            var statistics = simulation.GetPlayerMatchStatistics(slot);
            bool departed = member is not null && results.TryGetValue(member.AccountId, out var result) && result.Outcome == "left";
            rows[slot] = new RoomLeaderboardRow(member?.AccountId, slot, member?.Nickname ?? "球友" + (slot + 1),
                simulation.Config.ExternalTeamId(slot), member is null || departed && (!returnedAccounts.Contains(member!.AccountId) || !simulation.IsHumanControlled(slot)), simulation.TeamRank(slot), simulation.PlayerMass[slot],
                statistics.BodyIngestions, statistics.PlayerEliminations, statistics.AliveTicks,
                statistics.AliveTicks is int alive ? alive * Math.Round((double)MatchConfig.Step, 6) : null,
                statistics.Complete ? "authoritative_player_bodies_and_alive_ticks_v1" : "legacy_unknown");
        }
        var teams = spec.Mode == "teams" ? rows.GroupBy(row => row.TeamId)
            .Select(group => new RoomLeaderboardTeam(group.Key, group.First().Rank,
                simulation.TeamMass[simulation.Config.TeamId(group.First().PlayerSlot)]))
            .OrderBy(team => team.Rank).ThenBy(team => team.TeamId).ToArray() : [];
        leaderboard = new RoomFinalLeaderboard(1, spec.RoomId, spec.RoomGeneration, spec.RequestId, spec.Mode, "finished",
            simulation.Tick, simulation.Elapsed, endedAtUnixMs, spec.Mode == "teams" ? "team" : "player",
            rows.OrderBy(row => row.Rank).ThenByDescending(row => row.FinalMass).ThenBy(row => row.PlayerSlot).ToArray(), teams);
        return leaderboard;
    }

    public RoomHistoryCheckpoint CaptureCheckpoint() => new() { StartedAtUnixMs = StartedAtUnixMs,
        Results = results.Values.OrderBy(value => value.PlayerSlot).ToArray(), Leaderboard = leaderboard,
        Participants = participants.Values.ToArray() };
    public RoomHistorySnapshot Snapshot() => new(1, spec, StartedAtUnixMs,
        results.Values.OrderBy(value => value.PlayerSlot).ToArray(), leaderboard, participants.Values.ToArray(),
        leaderboard is null ? null : seatMembers.Values.OrderBy(member => member.PlayerSlot).ToArray());
}

// Independent durable outbox. RoomCheckpointStore.Delete only removes its room
// checkpoint, so completed results remain available for Node reconciliation.
public sealed class RoomPlayerHistoryStore
{
    private readonly string directory;
    private readonly object gate = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public RoomPlayerHistoryStore(string directory)
    { this.directory = Path.GetFullPath(directory); Directory.CreateDirectory(this.directory); }

    private string PathFor(string roomId, uint generation, string requestId)
        => Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new object[] { roomId, generation, requestId })))).ToLowerInvariant() + ".json");

    public RoomHistorySnapshot? Read(string roomId, uint generation, string requestId)
    {
        lock (gate)
        {
            string path = PathFor(roomId, generation, requestId);
            if (!File.Exists(path)) return null;
            var snapshot = JsonSerializer.Deserialize<RoomHistorySnapshot>(File.ReadAllBytes(path), Json)
                ?? throw new IOException("Invalid room result outbox");
            if (snapshot.SchemaVersion != 1 || snapshot.Spec.RoomId != roomId || snapshot.Spec.RoomGeneration != generation ||
                snapshot.Spec.RequestId != requestId) throw new IOException("Room result outbox identity mismatch");
            return snapshot;
        }
    }

    public object List(int offset = 0, int limit = 50)
    {
        if (offset < 0 || limit < 1 || limit > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        lock (gate)
        {
            var files = Directory.GetFiles(directory, "*.json").OrderBy(path => path, StringComparer.Ordinal).ToArray();
            var rooms = files.Skip(offset).Take(limit).Select(path =>
                JsonSerializer.Deserialize<RoomHistorySnapshot>(File.ReadAllBytes(path), Json)
                    ?? throw new IOException("Invalid room result outbox")).ToArray();
            return new { total = files.Length, offset, limit, rooms };
        }
    }

    public void Save(RoomHistorySnapshot snapshot)
    {
        lock (gate)
        {
            var existing = Read(snapshot.Spec.RoomId, snapshot.Spec.RoomGeneration, snapshot.Spec.RequestId);
            if (existing is not null && JsonSerializer.Serialize(existing.Spec, Json) != JsonSerializer.Serialize(snapshot.Spec, Json))
                throw new IOException("Room result specification conflict");
            var merged = new Dictionary<string, RoomPlayerResult>(StringComparer.Ordinal);
            foreach (var value in existing?.Results ?? []) merged.Add(value.AccountId, value);
            foreach (var value in snapshot.Results)
            {
                if (merged.TryGetValue(value.AccountId, out var previous) && previous != value)
                    throw new IOException("Frozen room result conflict");
                merged[value.AccountId] = value;
            }
            if (existing?.Leaderboard is not null && snapshot.Leaderboard is not null &&
                JsonSerializer.Serialize(existing.Leaderboard, Json) != JsonSerializer.Serialize(snapshot.Leaderboard, Json))
                throw new IOException("Frozen final leaderboard conflict");
            snapshot = snapshot with { Leaderboard = existing?.Leaderboard ?? snapshot.Leaderboard,
                FinalSeats = existing?.Leaderboard is not null ? existing.FinalSeats : snapshot.FinalSeats,
                StartedAtUnixMs = existing?.StartedAtUnixMs ?? snapshot.StartedAtUnixMs,
                Results = merged.Values.OrderBy(value => value.PlayerSlot).ToArray() };
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, Json);
            if (existing is not null && bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(existing, Json))) return;
            string path = PathFor(snapshot.Spec.RoomId, snapshot.Spec.RoomGeneration, snapshot.Spec.RequestId);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                { stream.Write(bytes); stream.Flush(true); }
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
