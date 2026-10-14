using System;

namespace Ball.Domain
{
    public enum SceneDeltaKind
    {
        AddPlayer,
        AddBall,
        RemoveBall,
        MoveBall,
        AddFeed,
        AddWheel,
        Score
    }

    /// <summary>
    /// Transport-neutral scene update boundary. Network/replay adapters can
    /// decode official Msg* messages here without writing simulation arrays.
    /// </summary>
    public struct SceneDelta
    {
        public readonly SceneDeltaKind Kind;
        public readonly int UserId, BallId, TeamId, BallCount, X, Y;
        public readonly float Score;

        public SceneDelta(SceneDeltaKind kind, int userId, int ballId, int teamId, int x, int y, float score)
            : this(kind, userId, ballId, teamId, -1, x, y, score) { }

        public SceneDelta(SceneDeltaKind kind, int userId, int ballId, int teamId, int ballCount, int x, int y, float score)
        {
            if (userId < -1 || ballId < -1 || teamId < -1 || ballCount < -1 || ballCount > MatchConfig.MaxFragments || score < 0) throw new ArgumentOutOfRangeException();
            Kind = kind; UserId = userId; BallId = ballId; TeamId = teamId; BallCount = ballCount; X = x; Y = y; Score = score;
        }

        public static SceneDelta AddPlayer(int id, int teamId, int x, int y, float score)
        { return AddPlayer(id, -1, teamId, x, y, score); }
        public static SceneDelta AddPlayer(int id, int ballCount, int teamId, int x, int y, float score)
        { return new SceneDelta(SceneDeltaKind.AddPlayer, id, -1, teamId, ballCount, x, y, score); }
        public static SceneDelta AddBall(int userId, int ballId, int x, int y, float score)
        { return new SceneDelta(SceneDeltaKind.AddBall, userId, ballId, -1, x, y, score); }
        public static SceneDelta MoveBall(int userId, int ballId, int x, int y)
        { return new SceneDelta(SceneDeltaKind.MoveBall, userId, ballId, -1, x, y, 0); }
        public static SceneDelta RemoveBall(int userId, int ballId)
        { return new SceneDelta(SceneDeltaKind.RemoveBall, userId, ballId, -1, 0, 0, 0); }
        public static SceneDelta AddFeed(int userId, int x, int y, float score)
        { return new SceneDelta(SceneDeltaKind.AddFeed, userId, -1, -1, x, y, score); }
        public static SceneDelta AddWheel(int wheelId, int x, int y, float score)
        { return new SceneDelta(SceneDeltaKind.AddWheel, wheelId, -1, -1, x, y, score); }
        public static SceneDelta SetScore(int userId, int ballId, float score)
        { return new SceneDelta(SceneDeltaKind.Score, userId, ballId, -1, 0, 0, score); }
        // Official ExternDllManager.SetScore carries only (ballid, score).
        public static SceneDelta SetScore(int ballId, float score)
        { return new SceneDelta(SceneDeltaKind.Score, -1, ballId, -1, 0, 0, score); }
    }
}
