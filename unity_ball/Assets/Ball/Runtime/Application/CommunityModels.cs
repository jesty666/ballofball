using System;

namespace Ball.Runtime
{
    [Serializable] public sealed class SpectatingPlayerDto
    {
        public string accountId,username,nickname,roundNickname,roomId,mode,rankLabel;
        public int spectatorCount,avatarSkinId;
    }
    [Serializable] public sealed class SpectatingDto
    {
        public string mode;public int offset,limit,total;public long asOf;
        public SpectatingPlayerDto[] players;
    }
    [Serializable] public sealed class RankDto
    {
        public long points,stars,nextTierPoints;
        public int tierIndex,rulesVersion,division,starSlots,supergodStage;
        public string tier,label,icon,seasonId;
    }
    [Serializable] public sealed class SocialPlayerDto
    { public int avatarSkinId;
        public string accountId,username,nickname,status,roomId,rankLabel,eventId,source;
        public int following,followers;
        public long createdAt,recentAt;
        public long lastActiveAt,returnedAt,latestMatchAt;
        public int latestMatchRank;
        public long inviteRetryAt;
        public bool isFollowing,followsYou,mutual,isNew,isFriend,isRecent,canInvite,invited;
    }
    [Serializable] public sealed class SocialRelationsDto
    {
        public SocialPlayerDto[] following,followers;
        public int followingCount,followersCount,unreadFollowers,followingOffset,followersOffset,limit;
        public long asOf;
    }
    [Serializable] public sealed class SocialSearchDto { public SocialPlayerDto[] players; public int total,offset,limit; }
    [Serializable] public sealed class PartyCandidatesDto { public SocialPlayerDto[] players; public int total,offset,limit; }
    [Serializable] public sealed class FinalLeaderboardRowDto
    {
        public string accountId,nickname,statisticsScope;
        public int playerSlot,teamId,rank,bodyIngestions,playerEliminations,aliveTicks;
        public float finalMass,aliveSeconds;
        public bool isAi,hasBodyIngestions,hasPlayerEliminations,hasAliveSeconds,isFollowing;
    }
    [Serializable] public sealed class FinalLeaderboardTeamDto { public int teamId,rank; public float finalMass; }
    [Serializable] public sealed class FinalLeaderboardDto
    {
        public int schemaVersion,tick; public uint roomGeneration;
        public string roomId,requestId,mode,phase,rankScope;
        public float elapsedSeconds; public long endedAtUnixMs; public bool hasEndedAt;
        public FinalLeaderboardRowDto[] rows; public FinalLeaderboardTeamDto[] teams;
    }
    [Serializable] public sealed class RankChangeDto { public bool known,promoted;public int starsAwarded;public RankDto before,after; }
    [Serializable] public sealed class FinalResultDto { public string state; public FinalLeaderboardDto board; public RankDto rank; public RankChangeDto rankChange;public CurrencyRewardDto currencyReward; }
    [Serializable] public sealed class CurrencyRewardDto {public string currency;public long amount;}
    [Serializable] public sealed class SeasonDto {public string id,label;public long startsAt,endsAt;}
    [Serializable] public sealed class SeasonRewardDto {public string seasonId;public long amount,settledAt;public RankDto rank;}
    [Serializable] public sealed class WalletDto {public string currency;public long balance;public RankDto rank;public SeasonDto season;public SeasonRewardDto[] seasonRewards;}
    [Serializable] public sealed class FollowerAckDto { public int acknowledged,unreadFollowers; }
    [Serializable] public sealed class CommunityOverviewDto { public int avatarSkinId; public int following,followers,likes,unreadFollowers; public RankDto rank;public WalletDto wallet; }
    [Serializable] public sealed class RoomSocialDto { public uint roomGeneration; public string friendLocationGrant; public int[] mutualSlots; public SporeSlotDto[] sporeSlots; }
    [Serializable] public sealed class GlobalRankingPlayerDto
    { public int avatarSkinId;
        public int position;public long rankPoints;
        public string accountId,username,nickname,rankLabel;
        public RankDto rank;
    }
    [Serializable] public sealed class GlobalRankingsDto
    {
        public int offset,limit,total;
        public GlobalRankingPlayerDto[] players;
    }
}
