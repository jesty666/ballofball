using System;
using System.Collections.Generic;

namespace Ball.Domain
{
    public enum GameMode { Free, Teams, Practice }
    public enum MatchPhase { Playing, Paused, Finished }

    public sealed class MatchConfig
    {
        public readonly GameMode Mode;
        public readonly int Players, FoodCount, Seed;
        public readonly int TeamCount;
        public readonly SceneRoster SceneRoster;
        public readonly int[] PlayerIds;
        private readonly int[] externalTeamIds;
        private readonly int[] teamIds;
        public readonly float Duration, WorldSize, PlayerStartMass;
        public readonly bool UniformStartMass;
        public const float Step = .04f;
        public const int MaxFragments = 16;
        public MatchConfig(GameMode mode, int seed = 1973, float duration = 900, int players = 40, int foodCount = 2850, float playerStartMass = 100, int[] teamIds = null, SceneRoster sceneRoster = null, bool uniformStartMass = false)
        {
            if (sceneRoster != null) players = sceneRoster.Players.Length;
            if (duration <= 0 || players < 1 || players > 64 || (mode == GameMode.Teams && (players < 2 || players > TeamRules.TeamCount * TeamRules.MaxMembersPerTeam)) || foodCount < 0 || foodCount > 10000 || playerStartMass < 1 || playerStartMass > 30000)
                throw new ArgumentOutOfRangeException();
            Mode = mode; Seed = seed; Duration = duration;
            Players = mode == GameMode.Practice ? Math.Min(players, 6) : players;
            SceneRoster = sceneRoster;
            if (sceneRoster != null && sceneRoster.Players.Length != Players) throw new ArgumentException("Scene roster exceeds the practice player limit", "sceneRoster");
            if (sceneRoster != null && teamIds == null) teamIds = sceneRoster.ExternalTeamIds();
            PlayerIds = new int[Players];
            for (int i = 0; i < Players; i++) PlayerIds[i] = sceneRoster == null ? i : sceneRoster.Players[i].Id;
            externalTeamIds = mode == GameMode.Teams ? (teamIds == null ? TeamRules.CreateBalancedRoster(Players) : (int[])teamIds.Clone()) : null;
            this.teamIds = BuildTeamIds(mode, Players, teamIds);
            TeamCount = mode == GameMode.Teams ? DistinctTeamCount(this.teamIds) : 0;
            FoodCount = foodCount; WorldSize = 250; PlayerStartMass = playerStartMass;
            UniformStartMass = uniformStartMass;
        }

        public int TeamId(int owner) { return Mode == GameMode.Teams ? teamIds[owner] : owner; }

        // This is the unmodified teamid supplied by the scene/network. Rules
        // that mirror qcore must use this value rather than TeamId(), which is
        // only a compact local slot used by aggregates and UI.
        public int ExternalTeamId(int owner) { return Mode == GameMode.Teams ? externalTeamIds[owner] : 0; }

        public bool MatchesExternalTeam(int owner, int externalId)
        { return Mode != GameMode.Teams || (owner >= 0 && owner < Players && externalTeamIds[owner] == externalId); }

        private static int[] BuildTeamIds(GameMode mode, int players, int[] configured)
        {
            if (mode != GameMode.Teams) return null;
            if (configured == null)
            {
                // The default external roster uses positive official IDs;
                // local aggregate slots remain compact and zero-based.
                var defaults = new int[players];
                for (int i = 0; i < players; i++) defaults[i] = (i / TeamRules.MaxMembersPerTeam) % TeamRules.TeamCount;
                return defaults;
            }
            if (configured.Length != players) throw new ArgumentException("Team roster must match the player count", "teamIds");
            var copy = new int[configured.Length];
            var externalToSlot = new Dictionary<int,int>();
            for (int i = 0; i < configured.Length; i++)
            {
                int externalId = configured[i];
                if (externalId < 0) throw new ArgumentOutOfRangeException("teamIds");
                int slot;
                if (!externalToSlot.TryGetValue(externalId, out slot))
                {
                    slot = externalToSlot.Count;
                    if (slot >= TeamRules.TeamCount) throw new ArgumentException("A team match supports at most ten distinct teams", "teamIds");
                    externalToSlot.Add(externalId, slot);
                }
                copy[i] = slot;
            }
            if (externalToSlot.Count < 2) throw new ArgumentException("A team match needs at least two teams", "teamIds");
            var memberCounts = new int[externalToSlot.Count];
            for (int i = 0; i < copy.Length; i++)
            {
                int count = ++memberCounts[copy[i]];
                if (count > TeamRules.MaxMembersPerTeam)
                    throw new ArgumentException("A team may contain at most five players", "teamIds");
            }
            return copy;
        }
        private static int DistinctTeamCount(int[] ids)
        {
            int count = 0;
            for (int i = 0; i < ids.Length; i++) if (ids[i] >= count) count = ids[i] + 1;
            return count;
        }
    }

    public struct V2
    {
        public float X, Y;
        public V2(float x, float y) { X = x; Y = y; }
        public float LengthSquared { get { return X * X + Y * Y; } }
        public float Length { get { return (float)Math.Sqrt(LengthSquared); } }
        public V2 Normalized { get { float n = Length; return n > .0001f ? this / n : new V2(); } }
        public static V2 operator +(V2 a, V2 b) { return new V2(a.X + b.X, a.Y + b.Y); }
        public static V2 operator -(V2 a, V2 b) { return new V2(a.X - b.X, a.Y - b.Y); }
        public static V2 operator *(V2 a, float n) { return new V2(a.X * n, a.Y * n); }
        public static V2 operator /(V2 a, float n) { return new V2(a.X / n, a.Y / n); }
    }
    public struct PlayerCommand
    {
        public V2 Direction;
        public bool Split, Feed;
        // The official wheel keeps the last steering target after the pointer
        // is released. Keep this separate from Direction so a lost/late touch
        // sample cannot turn a release into a hard stop.
        public bool KeepLastDirection;
        // The touch layer can explicitly report that the wheel is in its
        // centered band. This is also kept separate from target-relative
        // intent because centering is the stop gesture for movement.
        public bool CenteredFeed;
        // Nullable/target-relative feed intent is separate from CenteredFeed.
        // Touch feeds keep this true for the complete drag, matching the
        // native target-point calculation; no UI cutoff was recovered.
        public bool TargetRelativeFeed;
        // Native Break receives a split ratio from the scene command. The
        // regular button sends 0.5; keeping it on the command also lets the
        // team/server path reproduce other official break variants.
        public float SplitRatio;
    }
    public struct Body
    {
        public bool Active;
        public int Owner;
        public int ExternalId;
        public float Mass, MergeAt;
        // Steering is the native BallMove [0x40] vector copied by
        // SetPowerByPos when a fragment is constructed.
        public V2 Position, Previous, Impulse, Velocity, LastVelocity, Steering;
        public int Generation;
        public float Radius { get { return IngestionRules.Radius(Mass); } }
    }
    public struct Pellet
    {
        public V2 Position, Previous, Velocity;
        public float Mass;
        public bool Active;
        public int Color;
        // A feed is added after the command boundary. Keep its birth tick so
        // the current fixed-step collision pass cannot consume it immediately.
        public int SpawnTick;
        public int LifeGeneration;
    }
    public sealed class MatchResult
    {
        public readonly GameMode Mode;
        public readonly float Score, TeamScore, PeakMass, Elapsed;
        public readonly int Rank, WinnerTeam;
        public readonly bool Abandoned;
        public MatchResult(GameMode mode, float score, float teamScore, float peak, float elapsed, int rank, int winner, bool abandoned)
        { Mode = mode; Score = score; TeamScore = teamScore; PeakMass = peak; Elapsed = elapsed; Rank = rank; WinnerTeam = winner; Abandoned = abandoned; }
    }
}
