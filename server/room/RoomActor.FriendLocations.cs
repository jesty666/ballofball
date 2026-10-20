using Ball.Domain;
using Ball.Network.V1;

namespace Ball.RoomServer;

public sealed partial class RoomActor
{
    private readonly Admission? locationAdmission;

    private void AcceptFriendLocationGrant(Session session, string token)
    {
        if (!session.Peer.SupportsFriendLocations || session.Claims.Role != "player" || Spec.Mode != "free" || locationAdmission is null)
        { Error(session, "friend_locations_unavailable"); return; }
        try
        {
            var grant = locationAdmission.VerifyFriendLocations(token);
            if (grant.RoomId != Spec.RoomId || grant.RoomGeneration != Spec.RoomGeneration || grant.RequestId != Spec.RequestId ||
                grant.AccountId != session.Claims.AccountId) throw new InvalidDataException("Wrong friend grant scope");
            if (grant.IssuedAt < session.FriendGrantIssuedAt) return;
            session.FriendAccounts = grant.Accounts;
            session.FriendGrantIssuedAt = grant.IssuedAt;
            session.FriendGrantExpiresAt = grant.ExpiresAt;
        }
        catch (Exception error) when (error is InvalidDataException or FormatException or System.Text.Json.JsonException)
        { Error(session, "invalid_friend_location_grant"); }
    }

    private IEnumerable<PlayerLocation> CaptureFriendLocations(Session session)
    {
        if (!session.Peer.SupportsFriendLocations || session.Claims.Role != "player" || Spec.Mode != "free" ||
            session.FriendGrantExpiresAt <= timeProvider.GetUtcNow().ToUnixTimeSeconds()) yield break;
        foreach (string account in session.FriendAccounts)
        {
            var member = ActiveMember(account);
            if (member is null || !simulation.IsHumanControlled(member.PlayerSlot)) continue;
            int owner = member.PlayerSlot;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int id = owner * 16; id < (owner + 1) * 16; id++)
            {
                var body = simulation.Bodies[id]; if (!body.Active) continue;
                float radius = body.Radius;
                minX = Math.Min(minX, body.Position.X - radius); maxX = Math.Max(maxX, body.Position.X + radius);
                minY = Math.Min(minY, body.Position.Y - radius); maxY = Math.Max(maxY, body.Position.Y + radius);
            }
            if (minX == float.MaxValue) continue;
            yield return new PlayerLocation { Slot = (uint)owner, SpawnVersion = (uint)simulation.SpawnVersions[owner],
                X = (int)Math.Round(Math.Clamp((minX + maxX) * .5f, 0, simulation.Config.WorldSize) * SceneReplication.Scale),
                Y = (int)Math.Round(Math.Clamp((minY + maxY) * .5f, 0, simulation.Config.WorldSize) * SceneReplication.Scale) };
        }
    }
}
