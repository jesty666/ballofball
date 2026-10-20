using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ball.RoomServer;

public sealed record MemberSpec(string AccountId, int PlayerSlot, string Nickname);
public sealed record RoomSpec(string RequestId, string RoomId, uint RoomGeneration, string Mode,
    int Players, int FoodCount, float PlayerStartMass, MemberSpec[] Members, bool AllowSpectators = true,
    int Seed = 1973, int DurationSeconds = 900,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int AiDifficulty = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] uint ViewCoe = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int InteractionSchedule = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int DecayPolicy = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int VirusCapacityPolicy = 0);
public sealed record AdmissionClaims(string RoomId, uint RoomGeneration, string AccountId,
    int PlayerSlot, string Role, long ExpiresAt, string TicketId, string? WatchAccountId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] uint AdmissionEpoch = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? DisplayName = null);

public sealed class Admission(string secret)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly byte[] key = Encoding.UTF8.GetBytes(secret);

    public sealed record FriendLocationClaims(string Scope, string RoomId, uint RoomGeneration, string RequestId,
        string AccountId, long IssuedAt, long ExpiresAt, string[] Accounts);

    public FriendLocationClaims VerifyFriendLocations(string token)
    {
        if (token.Length > 8192) throw new InvalidDataException("Friend grant too large");
        var parts = token.Split('.');
        if (parts.Length != 2 || !CryptographicOperations.FixedTimeEquals(Decode(parts[1]),
            HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(parts[0]))))
            throw new InvalidDataException("Invalid friend grant");
        var value = JsonSerializer.Deserialize<FriendLocationClaims>(Decode(parts[0]), Json)
            ?? throw new InvalidDataException("Invalid friend grant");
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (value.Scope != "friend_locations" || value.ExpiresAt <= now || value.ExpiresAt > now + 60 ||
            value.IssuedAt <= 0 || value.IssuedAt > (now + 1) * 1000 ||
            string.IsNullOrEmpty(value.RoomId) || string.IsNullOrEmpty(value.RequestId) || string.IsNullOrEmpty(value.AccountId) ||
            value.Accounts is null || value.Accounts.Length > 63 ||
            value.Accounts.Any(id => string.IsNullOrEmpty(id) || id.Length > 128 || id == value.AccountId) ||
            value.Accounts.Distinct(StringComparer.Ordinal).Count() != value.Accounts.Length)
            throw new InvalidDataException("Invalid friend grant claims");
        return value;
    }

    public AdmissionClaims Verify(string ticket)
    {
        if (ticket.Length > 4096) throw new InvalidDataException("Ticket too large");
        var parts = ticket.Split('.');
        if (parts.Length != 2) throw new InvalidDataException("Invalid ticket");
        var payload = Decode(parts[0]);
        var signature = Decode(parts[1]);
        var expected = HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(parts[0]));
        if (!CryptographicOperations.FixedTimeEquals(signature, expected)) throw new InvalidDataException("Invalid ticket");
        var claims = JsonSerializer.Deserialize<AdmissionClaims>(payload, Json) ?? throw new InvalidDataException("Invalid ticket");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (claims.ExpiresAt <= now || claims.ExpiresAt > now + 60 || string.IsNullOrWhiteSpace(claims.AccountId) ||
            string.IsNullOrWhiteSpace(claims.TicketId) || claims.TicketId.Length > 128 ||
            claims.Role is not ("player" or "watch") || claims.DisplayName is { Length: > 64 } ||
            claims.Role == "watch" && claims.AdmissionEpoch != 0 ||
            (claims.Role == "watch" ? string.IsNullOrWhiteSpace(claims.WatchAccountId) || claims.WatchAccountId.Length > 128 :
                claims.WatchAccountId is not null)) throw new InvalidDataException("Invalid ticket claims");
        return claims;
    }

    private static byte[] Decode(string text)
    {
        text = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '='));
    }
}
