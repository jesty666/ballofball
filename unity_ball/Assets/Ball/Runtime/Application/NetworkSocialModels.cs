using System;

namespace Ball.Runtime
{
    [Serializable] public class MatchProgressDto
    {
        public string id, accountId, mode, state, roomId, partyId;
        public uint version;
        public long createdAtUnixMs;
        public float elapsedSeconds;
        public int queuedPlayers, matchedPlayers, targetPlayers;
        public bool hasPopulation;
    }
    [Serializable] public sealed class PartyMemberDto { public string accountId, username, nickname, roundNickname; public bool isLeader; }
    [Serializable] public sealed class PartyDto
    {
        public string id, leaderId, state; public int version, capacity, aiDifficulty;
        public PartyMemberDto[] members; public MatchDto match;
    }
    [Serializable] public sealed class CurrentPartyDto { public PartyDto party; }
    [Serializable] public sealed class PartyInviteDto
    {
        public string id, partyId, inviterId, inviterUsername, inviterNickname, inviterRankLabel, inviteeId, status;
        public long createdAt, updatedAt, expiresAt, resendAvailableAt;
    }
    [Serializable] public sealed class PartyInvitesDto { public PartyInviteDto[] invites; }
    [Serializable] public sealed class AcceptedPartyInviteDto { public PartyDto party; public PartyInviteDto invite; }
    [Serializable] public sealed class ProfileStatisticsDto
    {
        public string scope;
        public int recordedMatches, completedMatches, departedMatches, wins, bestCompletedRank;
        public int bodyIngestions, playerEliminations;
        public float largestFinalMass, aliveSeconds;
        public bool hasBestCompletedRank, hasLargestFinalMass, hasBodyIngestions, hasPlayerEliminations, hasAliveSeconds;
    }
    [Serializable] public sealed class HistoryEntryDto
    {
        public string id, resultId, roomId, nickname, mode, source, outcome, rankScope;
        public int rank, bodyIngestions, playerEliminations;
        public float finalMass, aliveSeconds, elapsedSeconds;
        public long endedAtUnixMs;
        public bool hasEndedAt, hasRank, hasFinalMass, hasBodyIngestions, hasPlayerEliminations, hasAliveSeconds;
    }
    [Serializable] public sealed class ProfileHistoryDto
    {
        public string accountId; public int offset, limit, total; public HistoryEntryDto[] records;
    }
    [Serializable] public sealed class PlayerGameDto
    { public string status,roomId,mode,targetAccountId;public bool canJoin,canWatch; }
    [Serializable] public sealed class ProfileDto
    { public int avatarSkinId;
        public string accountId, username, nickname, signature;
        public int following, followers, likes;
        public bool isFollowing, isLiked, isSelf, isFollowedBy, isMutual,isSummaryOnly;
        public int unreadFollowers;
        public RankDto rank;
        public PlayerGameDto game;
        public ProfileStatisticsDto statistics;
        public ProfileHistoryDto history;
    }
}
