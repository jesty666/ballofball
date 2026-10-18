namespace Ball.RoomServer;

// Durable admission authority; no socket, ACK, input, or baseline is restored.
public sealed class RoomAdmissionCheckpoint
{
    public int Version { get; set; } = 1;
    public Dictionary<string, uint> Generations { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> UsedTickets { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> LastDetachedAtUnixMs { get; set; } = new(StringComparer.Ordinal);
    // Reservations consume a ticket/generation, but retain the old seat lease.
    // The actor never restores the corresponding socket or queued work.
    public Dictionary<string, uint> PendingAdmissions { get; set; } = new(StringComparer.Ordinal);
    public string[] RetiredAccounts { get; set; } = [];
    public long LegacyAdmissionReadyAtUnixMs { get; set; }
    public uint LegacyGenerationFloor { get; set; }
    public RoomHistoryCheckpoint? History { get; set; }
    public RoomLatePlayer[] LatePlayers { get; set; } = [];
}

public sealed record RoomLatePlayer(string AccountId, int PlayerSlot, string Nickname, int JoinedTick,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] uint AdmissionEpoch = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? TargetAccountId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool JoinAnnounced = false);
