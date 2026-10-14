using System;
using System.Collections.Generic;

namespace Ball.Domain
{
    /// <summary>
    /// Pure data boundary matching the managed scene bridge. It is created from
    /// a snapshot/import step and never owns Unity objects or simulation arrays.
    /// </summary>
    public sealed class SceneRoster
    {
        public readonly PlayerRecord[] Players;
        public readonly BallRecord[] Balls;

        public SceneRoster(PlayerRecord[] players, BallRecord[] balls)
        {
            if (players == null) throw new ArgumentNullException("players");
            if (balls == null) throw new ArgumentNullException("balls");
            Players = (PlayerRecord[])players.Clone();
            Balls = (BallRecord[])balls.Clone();
            Validate();
        }

        public int[] ExternalTeamIds()
        {
            var ids = new int[Players.Length];
            for (int i = 0; i < Players.Length; i++) ids[i] = Players[i].TeamId;
            return ids;
        }

        public int OwnerForPlayerId(int playerId)
        {
            for (int i = 0; i < Players.Length; i++) if (Players[i].Id == playerId) return i;
            return -1;
        }

        private void Validate()
        {
            var playerIds = new HashSet<int>();
            for (int i = 0; i < Players.Length; i++)
            {
                PlayerRecord player = Players[i];
                if (player.Id < 0 || !playerIds.Add(player.Id)) throw new ArgumentException("Player IDs must be unique", "players");
                if (player.BallCount < 0 || player.BallCount > MatchConfig.MaxFragments || player.TeamId < 0 || player.Score < 0) throw new ArgumentOutOfRangeException("players");
            }
            var ballIds = new HashSet<int>();
            var ballCounts = new int[Players.Length];
            for (int i = 0; i < Balls.Length; i++)
            {
                BallRecord ball = Balls[i];
                if (ball.Id < 0 || !ballIds.Add(ball.Id)) throw new ArgumentException("Ball IDs must be unique", "balls");
                if (ball.UserId < 0 || ball.Score < 0) throw new ArgumentOutOfRangeException("balls");
                int owner = OwnerForPlayerId(ball.UserId);
                if (owner < 0) throw new ArgumentException("Every ball must reference a player", "balls");
                ballCounts[owner]++;
            }
            for (int i = 0; i < Players.Length; i++) if (ballCounts[i] != Players[i].BallCount)
                throw new ArgumentException("Player ball count does not match the scene balls", "balls");
        }
    }

    public struct PlayerRecord
    {
        public readonly int Id, BallCount, TeamId, X, Y, Score;
        public PlayerRecord(int id, int ballCount, int teamId, int x, int y, int score)
        { Id = id; BallCount = ballCount; TeamId = teamId; X = x; Y = y; Score = score; }
    }

    public struct BallRecord
    {
        public readonly int Id, UserId, X, Y, Score;
        public BallRecord(int id, int userId, int x, int y, int score)
        { Id = id; UserId = userId; X = x; Y = y; Score = score; }
    }
}
