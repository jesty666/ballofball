namespace Ball.Domain
{
    /// <summary>
    /// Local team defaults are policy; the resolved roster is stored in
    /// MatchConfig so official/network team IDs can be supplied explicitly.
    /// </summary>
    public static class TeamRules
    {
        // Current product capacity. The larger historical roster is available
        // only to an explicitly identified existing match/checkpoint.
        public const int TeamCount = 8;
        public const int LegacyTeamCount = 10;
        public const int MaxMembersPerTeam = 5;

        public static int[] CreateBalancedRoster(int playerCount, bool allowLegacyTeamCapacity = false)
        {
            int teamLimit = allowLegacyTeamCapacity ? LegacyTeamCount : TeamCount;
            if (playerCount < 1 || playerCount > teamLimit * MaxMembersPerTeam)
                throw new System.ArgumentOutOfRangeException("playerCount");
            var roster = new int[playerCount];
            // qcore reserves teamid 0 for a player without a team. Network
            // team IDs therefore start at one; MatchConfig still normalizes
            // them to local slots for ranking and presentation.
            for (int owner = 0; owner < playerCount; owner++)
                roster[owner] = (owner / MaxMembersPerTeam) % teamLimit + 1;
            return roster;
        }

        public static bool Friendly(int firstTeam, int secondTeam)
        { return firstTeam == secondTeam; }

        public static bool CanConsume(GameMode mode, int receiverTeamId, int consumedTeamId, int consumedFragments = 1)
        {
            // Player::render checks the external Player + 0x14 teamid before
            // submitting a candidate. Zero means no team, so equal zero IDs
            // keep the normal enemy ingestion path. A positive matching team
            // ID may be consumed while the target has more than one ball;
            // the final ball is protected.
            if (mode != GameMode.Teams || receiverTeamId == 0 || receiverTeamId != consumedTeamId) return true;
            return consumedFragments > 1;
        }

        public static int Rank(float[] teamMass, int team)
        {
            int rank = 1;
            for (int i = 0; i < teamMass.Length; i++) if (teamMass[i] > teamMass[team]) rank++;
            return rank;
        }

        public static int Winner(float[] teamMass)
        {
            int winner = 0;
            for (int i = 1; i < teamMass.Length; i++) if (teamMass[i] > teamMass[winner]) winner = i;
            return winner;
        }
    }
}
