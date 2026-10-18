using System;

namespace Ball.Domain
{
    public readonly struct PlayerMatchStatistics
    {
        public PlayerMatchStatistics(bool complete, int bodies, int eliminations, int aliveTicks)
        { Complete = complete; BodyIngestions = complete ? (int?)bodies : null;
            PlayerEliminations = complete ? (int?)eliminations : null; AliveTicks = complete ? (int?)aliveTicks : null; }
        public bool Complete { get; }
        public int? BodyIngestions { get; }
        public int? PlayerEliminations { get; }
        public int? AliveTicks { get; }
    }

    public sealed partial class MatchSimulation
    {
        private int[] playerBodyIngestions, playerEliminations, playerAliveTicks;
        // Audio/event metadata, independent of the historical all-owner statistics.
        private int[] enemyBodyIngestions;
        private bool playerStatisticsComplete = true;

        private void InitializePlayerStatistics()
        {
            playerBodyIngestions = new int[Config.Players];
            enemyBodyIngestions = new int[Config.Players];
            playerEliminations = new int[Config.Players];
            playerAliveTicks = new int[Config.Players];
        }

        public PlayerMatchStatistics GetPlayerMatchStatistics(int owner)
        {
            if (owner < 0 || owner >= Config.Players) throw new ArgumentOutOfRangeException("owner");
            return new PlayerMatchStatistics(playerStatisticsComplete, playerBodyIngestions[owner],
                playerEliminations[owner], playerAliveTicks[owner]);
        }

        public int GetEnemyBodyIngestions(int owner)
        {
            if (owner < 0 || owner >= Config.Players) throw new ArgumentOutOfRangeException("owner");
            return enemyBodyIngestions[owner];
        }

        // A tick belongs to a player's alive duration when they had an active
        // body at its beginning. Respawn waiting is excluded; all lives sum.
        private void RecordAliveTick()
        {
            for (int owner = 0; owner < Config.Players; owner++)
                if (ActiveFragmentCount(owner) > 0) playerAliveTicks[owner]++;
        }

        // Called only after a successful different-owner body removal. Food,
        // feed, viruses and own merges are excluded. A last-body removal is
        // one elimination even if the victim respawns later in the match.
        private void RecordPlayerIngestion(int receiver, int consumed)
        {
            if (receiver == consumed) return;
            playerBodyIngestions[receiver]++;
            int receiverTeam = Config.ExternalTeamId(receiver);
            bool teammate = Config.Mode == GameMode.Teams && receiverTeam > 0 &&
                receiverTeam == Config.ExternalTeamId(consumed);
            bool eliminated = ActiveFragmentCount(consumed) == 0;
            ingestions.Add(new SimulationIngestion(Tick, receiver, consumed, eliminated && !teammate));
            if (!teammate) enemyBodyIngestions[receiver]++;
            if (eliminated) playerEliminations[receiver]++;
        }
    }
}
