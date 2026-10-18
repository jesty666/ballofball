using System;

namespace Ball.Runtime
{
    // A failed response does not prove that the server rejected a membership
    // change. Only a subsequent /me read may unlock another such request.
    public sealed class BusinessMutationGuard
    {
        private long nextRevision, inFlight, unresolved;
        public bool NeedsReconciliation { get { return unresolved != 0; } }
        public long ReadRevision { get { return unresolved; } }

        public static bool Protects(string method, string path)
        {
            if (method != "POST") return false;
            if (path == "/v1/rooms" || path == "/v1/matches") return true;
            if(path.StartsWith("/v1/players/",StringComparison.Ordinal)&&path.EndsWith("/join-game",StringComparison.Ordinal))return true;
            if (path == "/v1/party" || path == "/v1/party/leave" || path == "/v1/party/match" || path == "/v1/party/ai-difficulty") return true;
            if(path.StartsWith("/v1/party/members/",StringComparison.Ordinal)&&path.EndsWith("/kick",StringComparison.Ordinal))return true;
            if (path.StartsWith("/v1/party-invites/", StringComparison.Ordinal) && path.EndsWith("/accept", StringComparison.Ordinal)) return true;
            if (path.StartsWith("/v1/rooms/", StringComparison.Ordinal))
                return path.EndsWith("/join", StringComparison.Ordinal) || path.EndsWith("/ready", StringComparison.Ordinal) ||
                    path.EndsWith("/start", StringComparison.Ordinal) || path.EndsWith("/leave", StringComparison.Ordinal);
            return (path.StartsWith("/v1/matches/", StringComparison.Ordinal) && path.EndsWith("/cancel", StringComparison.Ordinal)) ||
                (path.StartsWith("/v1/room-invites/", StringComparison.Ordinal) && path.EndsWith("/accept", StringComparison.Ordinal));
        }

        public long Begin()
        {
            if (unresolved != 0) throw new BusinessException("operation_needs_reconciliation", 409);
            if (inFlight != 0) throw new BusinessException("operation_in_progress", 409);
            return inFlight = checked(++nextRevision);
        }

        public void Complete(long revision, Exception failure = null)
        {
            if (inFlight != revision || revision == 0) return;
            inFlight = 0;
            if (failure != null && IsUncertain(failure)) unresolved = revision;
        }

        public void ConfirmRead(long revision)
        {
            // An older in-flight GET must not clear a later failed POST.
            if (revision != 0 && unresolved == revision) unresolved = 0;
        }

        public void Reset() { inFlight = unresolved = 0; }

        private static bool IsUncertain(Exception error)
        {
            var business = error as BusinessException;
            return business == null || business.Status == 0 || business.Status >= 500;
        }

        public static bool NeedsReconciliationFor(Exception error)
        {
            if (error == null) return false;
            return IsUncertain(error) || error.Message == "operation_needs_reconciliation" ||
                error.Message == "already_in_room" || error.Message == "already_matching" || error.Message == "room_starting";
        }
    }
}
