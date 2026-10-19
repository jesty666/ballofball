using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Ball.Runtime
{
    [Serializable] public sealed class AccountDto { public int avatarSkinId; public string id, username, nickname; }
    [Serializable] public sealed class SessionDto { public AccountDto account; public string accessToken, refreshToken; public long accessExpiresAt, refreshExpiresAt; }
    [Serializable] public sealed class RoomMemberDto { public int avatarSkinId; public string accountId, nickname; public int team, playerSlot; public bool ready; }
    [Serializable] public sealed class RoomDto
    {
        public string id, name, mode, hostId, state, requestId;
        public uint generation, version;
        public int capacity;
        public bool allowSpectators;
        public bool matched;
        public RoomMemberDto[] members;
    }
    [Serializable] public sealed class RoomsDto { public RoomDto[] rooms; }
    [Serializable] public sealed class OnlinePlayerDto { public int avatarSkinId; public string accountId, nickname, status, roomId; }
    [Serializable] public sealed class OnlineDto { public int total, offset; public long asOf, presenceVersion; public OnlinePlayerDto[] players; }
    [Serializable] public sealed class FriendDto { public int avatarSkinId; public string relationId, accountId, username, nickname, status, roomId; }
    [Serializable] public sealed class FriendRequestDto { public string id, accountId, username, nickname; public long createdAt; }
    [Serializable] public sealed class FriendsDto { public FriendDto[] friends; public FriendRequestDto[] incoming, outgoing; }
    [Serializable] public sealed class RoomInviteDto
    {
        public string id, roomId, inviterId, inviterUsername, inviterNickname, inviteeId, inviteeUsername, inviteeNickname, status;
        public uint roomGeneration; public int team; public long createdAt, expiresAt;
    }
    [Serializable] public sealed class RoomInvitesDto { public RoomInviteDto[] invites; }
    [Serializable] public sealed class AcceptedRoomInviteDto { public RoomInviteDto invite; public RoomDto room; }
    [Serializable] public sealed class MatchDto : MatchProgressDto { }
    [Serializable] public sealed class MeDto { public AccountDto account; public RoomDto room; public MatchDto match; public PartyDto party; }
    [Serializable] public sealed class PresenceDto { public int expiresIn; }
    [Serializable] public sealed class TicketDto { public string roomId, role, ticket, endpoint, udpEndpoint,watchAccountId; public uint roomGeneration, protocolVersion; public int playerSlot; public long expiresAt; }
    [Serializable] internal sealed class ApiErrorDto { public string code; }
    public sealed class BusinessException : Exception
    {
        public readonly long Status;
        public BusinessException(string code, long status = 0) : base(code) { Status = status; }
    }

    // UnityWebRequest creation/abort and completion stay on the Unity main thread.
    public sealed class BusinessClient : IDisposable
    {
        [Serializable] private sealed class Credentials { public string username, password; }
        [Serializable] private sealed class Registration { public string username, nickname, password; }
        [Serializable] private sealed class RefreshBody { public string refreshToken; }
        [Serializable] private sealed class ModeBody { public string mode; }
        [Serializable] private sealed class RoomBody { public string mode, name; public bool allowSpectators; }
        [Serializable] private sealed class ReadyBody { public bool ready; public int team; }
        [Serializable] private sealed class TeamBody { public int team; }
        [Serializable] private sealed class RoleBody { public string role; }
        [Serializable] private sealed class WatchRoleBody { public string role,targetAccountId; }
        [Serializable] private sealed class FriendRequestBody { public string username; }
        [Serializable] private sealed class InviteBody { public string inviteeAccountId; public int team; }
        [Serializable] private sealed class PartyInviteBody { public string inviteeAccountId; }
        [Serializable] private sealed class AvatarBody { public int skinId; }
        [Serializable] private sealed class NicknameBody { public string nickname; }
        [Serializable] private sealed class ModeNicknameBody { public string mode,nickname; }
        [Serializable] private sealed class RoomNicknameBody { public string mode,name,nickname; public bool allowSpectators; }
        [Serializable] private sealed class TeamNicknameBody { public int team; public string nickname; }
        [Serializable] private sealed class MessageBody { public string content; }
        [Serializable] private sealed class SocialBody { public bool enabled; }
        [Serializable] private sealed class FollowersReadBody { public string[] eventIds; }
        private readonly MonoBehaviour runner;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly SemaphoreSlim refreshGate = new SemaphoreSlim(1, 1);
        private readonly HashSet<Action> pending = new HashSet<Action>();
        private readonly IBusinessSessionStore sessionStore;
        private readonly BusinessMutationGuard mutations = new BusinessMutationGuard();
        private Task<bool> restoreTask;
        private int sessionGeneration;
        public string Endpoint { get; private set; }
        public SessionDto Session { get; private set; }
        public bool LoggedIn { get { return Session != null; } }
        public bool SessionPersistenceAvailable { get; private set; }
        public bool NeedsMutationReconciliation { get { return mutations.NeedsReconciliation; } }

        public BusinessClient(MonoBehaviour runner, string endpoint, IBusinessSessionStore sessionStore = null)
        {
            this.runner = runner;
            string normalized;
            if (!ServerEndpointPolicy.TryNormalize(endpoint, out normalized))
                throw new BusinessException("invalid_endpoint");
            Endpoint = normalized;
            this.sessionStore = sessionStore;
        }
        public async Task Login(string username, string password, CancellationToken token)
        {
            int generation = ++sessionGeneration;
            mutations.Reset();
            Session = null;
            var next = await Raw<SessionDto>("POST", "/v1/auth/login", new Credentials { username = username, password = password }, null, token);
            CheckSessionGeneration(generation, token);
            ValidateSession(next); Session = next; SaveSession(next);
        }
        public async Task Register(string username, string nickname, string password, CancellationToken token)
        {
            int generation = ++sessionGeneration;
            mutations.Reset();
            await Raw<MeDto>("POST", "/v1/auth/register", new Registration { username = username, nickname = nickname, password = password }, null, token);
            CheckSessionGeneration(generation, token);
            await Login(username, password, token);
        }
        public async Task Logout(CancellationToken token)
        {
            string access = Session == null ? null : Session.accessToken;
            ++sessionGeneration; mutations.Reset(); Session = null; DeleteSavedSession();
            if (access != null) await Raw<MeDto>("POST", "/v1/auth/logout", null, access, token);
        }
        public Task<bool> RestoreSavedSession(CancellationToken token)
        {
            if (LoggedIn) return Task.FromResult(true);
            if (restoreTask != null && !restoreTask.IsCompleted) return restoreTask;
            return restoreTask = RestoreSession(token);
        }
        private async Task<bool> RestoreSession(CancellationToken token)
        {
            int generation = ++sessionGeneration;
            mutations.Reset();
            await refreshGate.WaitAsync(token);
            try
            {
                CheckSessionGeneration(generation, token);
                SavedBusinessSession saved;
                if (sessionStore == null || !sessionStore.TryLoad(Endpoint, out saved)) return false;
                if (saved == null || string.IsNullOrEmpty(saved.refreshToken) ||
                    saved.refreshExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                { DeleteSavedSession(); return false; }
                var next = await Raw<SessionDto>("POST", "/v1/auth/refresh",
                    new RefreshBody { refreshToken = saved.refreshToken }, null, token);
                CheckSessionGeneration(generation, token);
                ValidateSession(next); Session = next; SaveSession(next); return true;
            }
            catch (BusinessException error)
            {
                if (error.Status == 401 && generation == sessionGeneration)
                { Session = null; DeleteSavedSession(); return false; }
                throw;
            }
            finally { refreshGate.Release(); }
        }
        private void CheckSessionGeneration(int generation, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (generation != sessionGeneration || lifetime.IsCancellationRequested) throw new OperationCanceledException();
        }
        private void SaveSession(SessionDto session)
        {
            SessionPersistenceAvailable = false;
            if (sessionStore == null) return;
            try { sessionStore.Save(Endpoint, new SavedBusinessSession
                { refreshToken = session.refreshToken, refreshExpiresAt = session.refreshExpiresAt }); SessionPersistenceAvailable = true; }
            catch (Exception) { /* Secure storage failure must not invalidate a successful live login. */ }
        }
        private void DeleteSavedSession()
        {
            SessionPersistenceAvailable = false;
            if (sessionStore == null) return;
            try { sessionStore.Delete(Endpoint); } catch (Exception) { }
        }
        public Task<MeDto> Me(CancellationToken token) { return Auth<MeDto>("GET", "/v1/me", null, token); }
        public Task<PresenceDto> Heartbeat(CancellationToken token) { return Auth<PresenceDto>("POST", "/v1/presence/heartbeat", null, token); }
        public Task<RoomsDto> Rooms(CancellationToken token) { return Auth<RoomsDto>("GET", "/v1/rooms", null, token); }
        public Task<RoomDto> Room(string id, CancellationToken token) { return Auth<RoomDto>("GET", RoomPath(id), null, token); }
        public Task<RoomDto> Create(string mode, string name, bool spectators, CancellationToken token)
        { return Auth<RoomDto>("POST", "/v1/rooms", new RoomBody { mode = mode, name = name, allowSpectators = spectators }, token); }
        public Task<RoomDto> Create(string mode,string name,bool spectators,string nickname,CancellationToken token)
        { return string.IsNullOrWhiteSpace(nickname)?Create(mode,name,spectators,token):Auth<RoomDto>("POST","/v1/rooms",new RoomNicknameBody {mode=mode,name=name,allowSpectators=spectators,nickname=nickname.Trim()},token); }
        public Task<RoomDto> Join(string id, int team, CancellationToken token)
        { return Auth<RoomDto>("POST", RoomPath(id) + "/join", new TeamBody { team = team }, token); }
        public Task<RoomDto> Join(string id,int team,string nickname,CancellationToken token)
        { return string.IsNullOrWhiteSpace(nickname)?Join(id,team,token):Auth<RoomDto>("POST",RoomPath(id)+"/join",new TeamNicknameBody {team=team,nickname=nickname.Trim()},token); }
        public Task<RoomDto> Ready(string id, bool ready, int team, CancellationToken token)
        { return Auth<RoomDto>("POST", RoomPath(id) + "/ready", new ReadyBody { ready = ready, team = team }, token); }
        public Task<RoomDto> Start(string id, CancellationToken token) { return Auth<RoomDto>("POST", RoomPath(id) + "/start", null, token); }
        public Task Leave(string id, CancellationToken token) { return AuthNoContent("POST", RoomPath(id) + "/leave", null, token); }
        public Task<TicketDto> Ticket(string id, string role, CancellationToken token)
        { return Auth<TicketDto>("POST", RoomPath(id) + "/ticket", new RoleBody { role = role }, token); }
        public Task<TicketDto> Ticket(string id,string role,string targetAccountId,CancellationToken token)
        { return string.IsNullOrEmpty(targetAccountId)?Ticket(id,role,token):Auth<TicketDto>("POST",RoomPath(id)+"/ticket",new WatchRoleBody {role=role,targetAccountId=targetAccountId},token); }
        public Task<RoomDto> JoinGame(string accountId,string nickname,CancellationToken token)
        { return Auth<RoomDto>("POST","/v1/players/"+Uri.EscapeDataString(accountId)+"/join-game",new NicknameBody {nickname=nickname},token); }
        public Task<MatchDto> Match(string mode, CancellationToken token)
        { return Auth<MatchDto>("POST", "/v1/matches", new ModeBody { mode = mode }, token); }
        public Task<MatchDto> Match(string mode,string nickname,CancellationToken token)
        { return string.IsNullOrWhiteSpace(nickname)?Match(mode,token):Auth<MatchDto>("POST","/v1/matches",new ModeNicknameBody {mode=mode,nickname=nickname.Trim()},token); }
        public Task<MatchDto> MatchStatus(string id, CancellationToken token)
        { return Auth<MatchDto>("GET", "/v1/matches/" + Uri.EscapeDataString(id), null, token); }
        public Task<MatchDto> CancelMatch(string id, CancellationToken token)
        { return Auth<MatchDto>("POST", "/v1/matches/" + Uri.EscapeDataString(id) + "/cancel", null, token); }
        public Task<OnlineDto> Online(int offset, string search, CancellationToken token)
        { return Auth<OnlineDto>("GET", "/v1/online?offset=" + offset + "&limit=20&search=" + Uri.EscapeDataString(search ?? ""), null, token); }
        public Task<SpectatingDto> Spectating(string mode,int offset,CancellationToken token)
        {return Auth<SpectatingDto>("GET","/v1/spectating?mode="+Uri.EscapeDataString(mode)+"&offset="+Math.Max(0,offset)+"&limit=4",null,token);}
        public Task<FriendsDto> Friends(CancellationToken token) { return Auth<FriendsDto>("GET", "/v1/friends", null, token); }
        public Task<RoomInvitesDto> RoomInvites(CancellationToken token) { return Auth<RoomInvitesDto>("GET", "/v1/room-invites", null, token); }
        public Task<CurrentPartyDto> Party(CancellationToken token) { return Auth<CurrentPartyDto>("GET", "/v1/party", null, token); }
        public Task<PartyDto> CreateParty(CancellationToken token) { return Auth<PartyDto>("POST", "/v1/party", null, token); }
        public Task<PartyDto> CreateParty(string nickname,CancellationToken token)
        { return string.IsNullOrWhiteSpace(nickname)?CreateParty(token):Auth<PartyDto>("POST","/v1/party",new NicknameBody {nickname=nickname.Trim()},token); }
        public Task<PartyDto> UpdatePartyNickname(string nickname,CancellationToken token)
        { return Auth<PartyDto>("POST","/v1/party/nickname",new NicknameBody {nickname=nickname.Trim()},token); }
        public Task<CurrentPartyDto> LeaveParty(CancellationToken token) { return Auth<CurrentPartyDto>("POST", "/v1/party/leave", null, token); }
        public Task<PartyDto> KickPartyMember(string accountId,CancellationToken token)
        { return Auth<PartyDto>("POST","/v1/party/members/"+Uri.EscapeDataString(accountId)+"/kick",null,token); }
        public Task<MatchDto> MatchParty(CancellationToken token) { return Auth<MatchDto>("POST", "/v1/party/match", null, token); }
        public Task<MatchDto> MatchParty(string nickname,CancellationToken token)
        { return string.IsNullOrWhiteSpace(nickname)?MatchParty(token):Auth<MatchDto>("POST","/v1/party/match",new NicknameBody {nickname=nickname.Trim()},token); }
        public Task<PartyInviteDto> InvitePartyFriend(string accountId,CancellationToken token)
        { return Auth<PartyInviteDto>("POST","/v1/party/invites",new PartyInviteBody {inviteeAccountId=accountId},token); }
        public Task<PartyInvitesDto> PartyInvites(CancellationToken token) { return Auth<PartyInvitesDto>("GET","/v1/party-invites",null,token); }
        public Task<PartyInvitesDto> OutgoingPartyInvites(CancellationToken token)
        { return Auth<PartyInvitesDto>("GET","/v1/party-invites?direction=outgoing",null,token); }
        public Task<AcceptedPartyInviteDto> AcceptPartyInvite(string id,CancellationToken token)
        { return Auth<AcceptedPartyInviteDto>("POST","/v1/party-invites/"+Uri.EscapeDataString(id)+"/accept",null,token); }
        public Task<AcceptedPartyInviteDto> AcceptPartyInvite(string id,string nickname,CancellationToken token)
        { return string.IsNullOrWhiteSpace(nickname)?AcceptPartyInvite(id,token):Auth<AcceptedPartyInviteDto>("POST","/v1/party-invites/"+Uri.EscapeDataString(id)+"/accept",new NicknameBody {nickname=nickname.Trim()},token); }
        public Task RejectPartyInvite(string id,CancellationToken token)
        { return AuthNoContent("POST","/v1/party-invites/"+Uri.EscapeDataString(id)+"/reject",null,token); }
        public Task<GuestMessagesDto> ProfileMessages(string owner,int offset,CancellationToken token)
        {return Auth<GuestMessagesDto>("GET","/v1/players/"+Uri.EscapeDataString(owner)+"/messages?offset="+offset+"&limit=6",null,token);}
        public Task<MessageResultDto> PostProfileMessage(string owner,string content,CancellationToken token)
        {return Auth<MessageResultDto>("POST","/v1/players/"+Uri.EscapeDataString(owner)+"/messages",new MessageBody{content=content},token);}
        public Task<MessageResultDto> LikeProfileMessage(string owner,string id,bool enabled,CancellationToken token)
        {return Auth<MessageResultDto>("POST","/v1/players/"+Uri.EscapeDataString(owner)+"/messages/"+Uri.EscapeDataString(id)+"/like",new SocialBody{enabled=enabled},token);}
        public Task<MessageResultDto> DeleteProfileMessage(string owner,string id,CancellationToken token)
        {return Auth<MessageResultDto>("DELETE","/v1/players/"+Uri.EscapeDataString(owner)+"/messages/"+Uri.EscapeDataString(id),null,token);}
        public Task<ProfileDto> Profile(string accountId,CancellationToken token)
        { return Auth<ProfileDto>("GET","/v1/players/"+Uri.EscapeDataString(accountId)+"/profile",null,token); }
        public Task<ProfileDto> SocialProfile(string accountId,CancellationToken token)
        { return Auth<ProfileDto>("GET","/v1/social/players/"+Uri.EscapeDataString(accountId)+"/profile",null,token); }
        public Task<ProfileDto> SaveAvatar(int skinId,CancellationToken token)
        { return Auth<ProfileDto>("POST","/v1/me/avatar",new AvatarBody {skinId=skinId},token); }
        public Task<CommunityOverviewDto> Overview(CancellationToken token) { return Auth<CommunityOverviewDto>("GET","/v1/social/overview",null,token); }
        public Task<GlobalRankingsDto> Rankings(int offset,CancellationToken token)
        { return Auth<GlobalRankingsDto>("GET","/v1/rankings?offset="+Math.Max(0,offset)+"&limit=10",null,token); }
        public Task<SocialRelationsDto> SocialRelations(int followingOffset,int followersOffset,CancellationToken token)
        { return Auth<SocialRelationsDto>("GET","/v1/social/relations?limit=7&followingOffset="+followingOffset+"&followersOffset="+followersOffset,null,token); }
        public Task<SocialSearchDto> SocialSearch(string query,int offset,CancellationToken token)
        { return Auth<SocialSearchDto>("GET","/v1/social/search?query="+Uri.EscapeDataString(query)+"&offset="+offset+"&limit=6",null,token); }
        public Task<FollowerAckDto> AcknowledgeFollowers(string[] eventIds,CancellationToken token)
        { return Auth<FollowerAckDto>("POST","/v1/social/followers/read",new FollowersReadBody {eventIds=eventIds},token); }
        public Task<PartyCandidatesDto> InviteCandidates(string filter,int offset,CancellationToken token)
        { return Auth<PartyCandidatesDto>("GET","/v1/social/invite-candidates?filter="+filter+"&offset="+offset+"&limit=7",null,token); }
        public Task<RoomSocialDto> RoomSocial(string id,CancellationToken token) { return Auth<RoomSocialDto>("GET",RoomPath(id)+"/social",null,token); }
        public Task<WalletDto> Wallet(CancellationToken token){return Auth<WalletDto>("GET","/v1/wallet",null,token);}
        public Task<WalletDto> AcknowledgeSeason(string id,CancellationToken token){return Auth<WalletDto>("POST","/v1/wallet/season-rewards/"+Uri.EscapeDataString(id)+"/ack",new object(),token);}
        public Task<SporeCollectionDto> PurchaseSpore(int id,CancellationToken token){return Auth<SporeCollectionDto>("POST","/v1/spores/purchase",new SporeEquipBody {id=id},token);}
        public Task<SporeCollectionDto> RedeemSpore(int id,CancellationToken token){return Auth<SporeCollectionDto>("POST","/v1/spores/redeem",new SporeEquipBody {id=id},token);}
        public Task<SporeCollectionDto> Spores(SporeViewDto view,CancellationToken token)
        {return Auth<SporeCollectionDto>("GET","/v1/spores?offset="+view.offset+"&limit="+view.limit+"&filter="+Uri.EscapeDataString(view.filter)+
            "&query="+Uri.EscapeDataString(view.query??"")+"&category="+Uri.EscapeDataString(view.category??"all")+"&sort="+Uri.EscapeDataString(view.sort??"default"),null,token);}
        public Task<SporeCollectionDto> Spores(CancellationToken token) {return Auth<SporeCollectionDto>("GET","/v1/spores",null,token);}
        [Serializable] private sealed class SporeEquipBody {public int id;}
        public Task<SporeCollectionDto> EquipSpore(int id,CancellationToken token) {return Auth<SporeCollectionDto>("POST","/v1/spores/equip",new SporeEquipBody {id=id},token);}
        public Task<FinalResultDto> FinalResult(RoomDto room,CancellationToken token)
        { return Auth<FinalResultDto>("GET",RoomPath(room.id)+"/final?generation="+room.generation+"&requestId="+Uri.EscapeDataString(room.requestId??""),null,token); }
        public Task<ProfileHistoryDto> History(string accountId,int offset,CancellationToken token)
        { return Auth<ProfileHistoryDto>("GET","/v1/players/"+Uri.EscapeDataString(accountId)+"/history?offset="+offset+"&limit=6",null,token); }
        public Task<ProfileDto> Follow(string accountId,bool enabled,CancellationToken token)
        { return Auth<ProfileDto>("POST","/v1/players/"+Uri.EscapeDataString(accountId)+"/follow",new SocialBody {enabled=enabled},token); }
        public Task<ProfileDto> Like(string accountId,bool enabled,CancellationToken token)
        { return Auth<ProfileDto>("POST","/v1/players/"+Uri.EscapeDataString(accountId)+"/like",new SocialBody {enabled=enabled},token); }
        public Task<RoomInviteDto> InviteFriend(string roomId, string accountId, int team, CancellationToken token)
        { return Auth<RoomInviteDto>("POST", RoomPath(roomId) + "/invites", new InviteBody { inviteeAccountId = accountId, team = team }, token); }
        public Task<AcceptedRoomInviteDto> AcceptRoomInvite(string id, CancellationToken token)
        { return Auth<AcceptedRoomInviteDto>("POST", "/v1/room-invites/" + Uri.EscapeDataString(id) + "/accept", null, token); }
        public Task<AcceptedRoomInviteDto> AcceptRoomInvite(string id,string nickname,CancellationToken token)
        { return string.IsNullOrWhiteSpace(nickname)?AcceptRoomInvite(id,token):Auth<AcceptedRoomInviteDto>("POST","/v1/room-invites/"+Uri.EscapeDataString(id)+"/accept",new NicknameBody {nickname=nickname.Trim()},token); }
        public Task RejectRoomInvite(string id, CancellationToken token)
        { return AuthNoContent("POST", "/v1/room-invites/" + Uri.EscapeDataString(id) + "/reject", null, token); }
        public Task<FriendRequestDto> AddFriend(string username, CancellationToken token)
        { return Auth<FriendRequestDto>("POST", "/v1/friends/requests", new FriendRequestBody { username = username }, token); }
        public Task<FriendDto> AcceptFriend(string requestId, CancellationToken token)
        { return Auth<FriendDto>("POST", "/v1/friends/requests/" + Uri.EscapeDataString(requestId) + "/accept", null, token); }
        public Task RejectFriend(string requestId, CancellationToken token)
        { return AuthNoContent("POST", "/v1/friends/requests/" + Uri.EscapeDataString(requestId) + "/reject", null, token); }
        public Task RemoveFriend(string accountId, CancellationToken token)
        { return AuthNoContent("DELETE", "/v1/friends/" + Uri.EscapeDataString(accountId), null, token); }
        private static string RoomPath(string id) { return "/v1/rooms/" + Uri.EscapeDataString(id); }

        private async Task Refresh(string previousAccess, CancellationToken token)
        {
            int generation = sessionGeneration;
            await refreshGate.WaitAsync(token);
            try
            {
                CheckSessionGeneration(generation, token);
                if (Session == null) throw new BusinessException("login_required", 401);
                if (Session.accessToken != previousAccess) return;
                var next = await Raw<SessionDto>("POST", "/v1/auth/refresh", new RefreshBody { refreshToken = Session.refreshToken }, null, token);
                CheckSessionGeneration(generation, token);
                ValidateSession(next);
                Session = next; SaveSession(next);
            }
            catch (BusinessException error) { if (error.Status == 401 && generation == sessionGeneration)
                { Session = null; DeleteSavedSession(); } throw; }
            finally { refreshGate.Release(); }
        }
        private async Task<T> Auth<T>(string method, string path, object body, CancellationToken token) where T : class
        {
            if (Session == null) throw new BusinessException("login_required", 401);
            token.ThrowIfCancellationRequested();
            int generation = sessionGeneration;
            bool mutation = BusinessMutationGuard.Protects(method, path);
            long revision = mutation ? mutations.Begin() : 0;
            long readRevision = method == "GET" && path == "/v1/me" ? mutations.ReadRevision : 0;
            try
            {
                T result = await AuthRequest<T>(method, path, body, token, generation);
                if (mutation) ValidateMutationResult(result);
                if (path == "/v1/me" && method == "GET")
                {
                    var me = result as MeDto;
                    if (me == null || me.account == null || string.IsNullOrEmpty(me.account.id))
                        throw new BusinessException("invalid_response");
                    mutations.ConfirmRead(readRevision);
                }
                if (mutation) mutations.Complete(revision);
                return result;
            }
            catch (Exception error)
            {
                if (mutation && generation == sessionGeneration) mutations.Complete(revision, error);
                throw;
            }
        }
        private async Task<T> AuthRequest<T>(string method, string path, object body, CancellationToken token, int generation) where T : class
        {
            string access = Session.accessToken;
            try
            {
                T result = await Raw<T>(method, path, body, access, token);
                if (generation != sessionGeneration) throw new OperationCanceledException();
                return result;
            }
            catch (BusinessException error) when (error.Status == 401)
            {
                await Refresh(access, token);
                if (generation != sessionGeneration || Session == null) throw new OperationCanceledException();
                T result = await Raw<T>(method, path, body, Session.accessToken, token);
                if (generation != sessionGeneration) throw new OperationCanceledException();
                return result;
            }
        }
        private async Task AuthNoContent(string method, string path, object body, CancellationToken token)
        {
            await Auth<object>(method, path, body, token);
        }
        private static void ValidateMutationResult<T>(T result) where T : class
        {
            if (typeof(T) == typeof(object)) return; // Successful 204 (leave).
            var room = result as RoomDto;
            var match = result as MatchDto;
            var accepted = result as AcceptedRoomInviteDto;
            var me = result as MeDto;
            var party = result as PartyDto;
            var partyAccepted = result as AcceptedPartyInviteDto;
            if (result == null || (room != null && string.IsNullOrEmpty(room.id)) ||
                (match != null && string.IsNullOrEmpty(match.id)) ||
                (accepted != null && (accepted.room == null || string.IsNullOrEmpty(accepted.room.id))) ||
                (me != null && (me.account == null || string.IsNullOrEmpty(me.account.id))) ||
                (party != null && !ValidParty(party)) ||
                (partyAccepted != null && (!ValidParty(partyAccepted.party) || partyAccepted.invite == null || string.IsNullOrEmpty(partyAccepted.invite.id))))
                throw new BusinessException("invalid_response");
        }
        private static bool ValidParty(PartyDto party)
        {
            return party!=null&&!string.IsNullOrEmpty(party.id)&&!string.IsNullOrEmpty(party.leaderId)&&
                party.aiDifficulty>=0&&party.aiDifficulty<=3&&
                party.capacity==5&&party.members!=null&&party.members.Length>=1&&party.members.Length<=5&&
                Array.TrueForAll(party.members,member=>member!=null&&!string.IsNullOrEmpty(member.accountId))&&
                Array.Exists(party.members,member=>member.accountId==party.leaderId);
        }
        private static void ValidateSession(SessionDto session)
        {
            if (session == null || session.account == null || string.IsNullOrEmpty(session.account.id) ||
                string.IsNullOrEmpty(session.accessToken) || string.IsNullOrEmpty(session.refreshToken))
                throw new BusinessException("invalid_response");
        }
        private Task<T> Raw<T>(string method, string path, object body, string access, CancellationToken token) where T : class
        {
            var result = new TaskCompletionSource<T>();
            if (lifetime.IsCancellationRequested || token.IsCancellationRequested) { result.TrySetCanceled(); return result.Task; }
            Action cancel = () => result.TrySetCanceled();
            pending.Add(cancel);
            try { runner.StartCoroutine(Request(method, path, body, access, token, result, cancel)); }
            catch (Exception error) { pending.Remove(cancel); result.TrySetException(error); }
            return result.Task;
        }
        private IEnumerator Request<T>(string method, string path, object body, string access,
            CancellationToken token, TaskCompletionSource<T> completion, Action cancel) where T : class
        {
            UnityWebRequest request = null;
            UnityWebRequestAsyncOperation operation = null;
            try
            {
                request = new UnityWebRequest(Endpoint + path, method);
                request.downloadHandler = new DownloadHandlerBuffer(); request.timeout = 8;
                if (body != null || method == "POST")
                {
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body == null ? "{}" : JsonUtility.ToJson(body)));
                    request.SetRequestHeader("Content-Type", "application/json");
                }
                if (access != null) request.SetRequestHeader("Authorization", "Bearer " + access);
                operation = request.SendWebRequest();
            }
            catch (Exception error)
            { request?.Dispose(); pending.Remove(cancel); completion.TrySetException(error); }
            if (operation == null) yield break;
            try
            {
                while (!operation.isDone)
                {
                    if (token.IsCancellationRequested || lifetime.IsCancellationRequested)
                    { request.Abort(); completion.TrySetCanceled(); yield break; }
                    yield return null;
                }
                if (token.IsCancellationRequested || lifetime.IsCancellationRequested)
                { completion.TrySetCanceled(); yield break; }
                try
                {
                    if (request.result != UnityWebRequest.Result.Success)
                    {
                        string code = "connection_failed";
                        if (request.responseCode > 0)
                        {
                            ApiErrorDto error = null;
                            try { error = JsonUtility.FromJson<ApiErrorDto>(request.downloadHandler.text); } catch (ArgumentException) { }
                            code = error == null || string.IsNullOrEmpty(error.code) ? "request_failed" : error.code;
                        }
                        throw new BusinessException(code, request.responseCode);
                    }
                    var data = request.downloadHandler.data;
                    if (data != null && data.Length > 2 * 1024 * 1024) throw new BusinessException("response_too_large");
                    completion.TrySetResult(request.responseCode == 204 ? null : NormalizeResponse(JsonUtility.FromJson<T>(request.downloadHandler.text)));
                }
                catch (Exception error) { completion.TrySetException(error); }
            }
            finally { request.Dispose(); pending.Remove(cancel); }
        }
        // JsonUtility can materialize a serializable object for a JSON null.
        // Optional server identities are absent unless their id is present.
        private static T NormalizeResponse<T>(T result) where T : class
        {
            var me=result as MeDto;
            if(me!=null)
            {
                if(me.room!=null&&string.IsNullOrEmpty(me.room.id)) me.room=null;
                if(me.match!=null&&string.IsNullOrEmpty(me.match.id)) me.match=null;
                if(me.party!=null&&string.IsNullOrEmpty(me.party.id)) me.party=null;
                NormalizeParty(me.party);
            }
            var current=result as CurrentPartyDto;
            if(current!=null)
            {
                if(current.party!=null&&string.IsNullOrEmpty(current.party.id)) current.party=null;
                NormalizeParty(current.party);
            }
            NormalizeParty(result as PartyDto);
            var accepted=result as AcceptedPartyInviteDto;
            if(accepted!=null) NormalizeParty(accepted.party);
            var final=result as FinalResultDto;
            if(final!=null&&final.board!=null&&string.IsNullOrEmpty(final.board.roomId)) final.board=null;
            return result;
        }
        private static void NormalizeParty(PartyDto party)
        {
            if(party==null)return;
            if(party.aiDifficulty==0)party.aiDifficulty=2;
            if(party.match!=null&&string.IsNullOrEmpty(party.match.id)) party.match=null;
        }
        public void Dispose()
        {
            if (lifetime.IsCancellationRequested) return;
            ++sessionGeneration; mutations.Reset(); lifetime.Cancel(); Session = null;
            foreach (var cancel in new List<Action>(pending)) cancel();
            pending.Clear();
        }
    }
}
