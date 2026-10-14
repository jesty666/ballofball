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
    [Serializable] public sealed class AccountDto { public string id, username, nickname; }
    [Serializable] public sealed class SessionDto { public AccountDto account; public string accessToken, refreshToken; public long accessExpiresAt, refreshExpiresAt; }
    [Serializable] public sealed class RoomMemberDto { public string accountId, nickname; public int team, playerSlot; public bool ready; }
    [Serializable] public sealed class RoomDto
    {
        public string id, name, mode, hostId, state;
        public uint generation, version;
        public int capacity;
        public bool allowSpectators;
        public RoomMemberDto[] members;
    }
    [Serializable] public sealed class RoomsDto { public RoomDto[] rooms; }
    [Serializable] public sealed class OnlinePlayerDto { public string accountId, nickname, status, roomId; }
    [Serializable] public sealed class OnlineDto { public int total, offset; public long asOf, presenceVersion; public OnlinePlayerDto[] players; }
    [Serializable] public sealed class FriendDto { public string relationId, accountId, username, nickname, status, roomId; }
    [Serializable] public sealed class FriendRequestDto { public string id, accountId, username, nickname; public long createdAt; }
    [Serializable] public sealed class FriendsDto { public FriendDto[] friends; public FriendRequestDto[] incoming, outgoing; }
    [Serializable] public sealed class RoomInviteDto
    {
        public string id, roomId, inviterId, inviterUsername, inviterNickname, inviteeId, inviteeUsername, inviteeNickname, status;
        public uint roomGeneration; public int team; public long createdAt, expiresAt;
    }
    [Serializable] public sealed class RoomInvitesDto { public RoomInviteDto[] invites; }
    [Serializable] public sealed class AcceptedRoomInviteDto { public RoomInviteDto invite; public RoomDto room; }
    [Serializable] public sealed class MatchDto { public string id, mode, state, roomId; public uint version; }
    [Serializable] public sealed class MeDto { public AccountDto account; public RoomDto room; public MatchDto match; }
    [Serializable] public sealed class PresenceDto { public int expiresIn; }
    [Serializable] public sealed class TicketDto { public string roomId, role, ticket, endpoint, udpEndpoint; public uint roomGeneration, protocolVersion; public int playerSlot; public long expiresAt; }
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
        [Serializable] private sealed class FriendRequestBody { public string username; }
        [Serializable] private sealed class InviteBody { public string inviteeAccountId; public int team; }
        private readonly MonoBehaviour runner;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly SemaphoreSlim refreshGate = new SemaphoreSlim(1, 1);
        private readonly HashSet<Action> pending = new HashSet<Action>();
        private int sessionGeneration;
        public string Endpoint { get; private set; }
        public SessionDto Session { get; private set; }
        public bool LoggedIn { get { return Session != null; } }

        public BusinessClient(MonoBehaviour runner, string endpoint)
        {
            this.runner = runner;
            Uri uri;
            if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
                !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new BusinessException("invalid_endpoint");
            Endpoint = endpoint.Trim().TrimEnd('/');
        }
        public async Task Login(string username, string password, CancellationToken token)
        {
            int generation = ++sessionGeneration;
            Session = null;
            var next = await Raw<SessionDto>("POST", "/v1/auth/login", new Credentials { username = username, password = password }, null, token);
            if (generation != sessionGeneration || lifetime.IsCancellationRequested) throw new OperationCanceledException();
            ValidateSession(next); Session = next;
        }
        public async Task Register(string username, string nickname, string password, CancellationToken token)
        {
            int generation = ++sessionGeneration;
            await Raw<MeDto>("POST", "/v1/auth/register", new Registration { username = username, nickname = nickname, password = password }, null, token);
            if (generation != sessionGeneration || lifetime.IsCancellationRequested) throw new OperationCanceledException();
            await Login(username, password, token);
        }
        public async Task Logout(CancellationToken token)
        {
            string access = Session == null ? null : Session.accessToken;
            ++sessionGeneration; Session = null;
            if (access != null) await Raw<MeDto>("POST", "/v1/auth/logout", null, access, token);
        }
        public Task<MeDto> Me(CancellationToken token) { return Auth<MeDto>("GET", "/v1/me", null, token); }
        public Task<PresenceDto> Heartbeat(CancellationToken token) { return Auth<PresenceDto>("POST", "/v1/presence/heartbeat", null, token); }
        public Task<RoomsDto> Rooms(CancellationToken token) { return Auth<RoomsDto>("GET", "/v1/rooms", null, token); }
        public Task<RoomDto> Room(string id, CancellationToken token) { return Auth<RoomDto>("GET", RoomPath(id), null, token); }
        public Task<RoomDto> Create(string mode, string name, bool spectators, CancellationToken token)
        { return Auth<RoomDto>("POST", "/v1/rooms", new RoomBody { mode = mode, name = name, allowSpectators = spectators }, token); }
        public Task<RoomDto> Join(string id, int team, CancellationToken token)
        { return Auth<RoomDto>("POST", RoomPath(id) + "/join", new TeamBody { team = team }, token); }
        public Task<RoomDto> Ready(string id, bool ready, int team, CancellationToken token)
        { return Auth<RoomDto>("POST", RoomPath(id) + "/ready", new ReadyBody { ready = ready, team = team }, token); }
        public Task<RoomDto> Start(string id, CancellationToken token) { return Auth<RoomDto>("POST", RoomPath(id) + "/start", null, token); }
        public Task<MeDto> Leave(string id, CancellationToken token) { return Auth<MeDto>("POST", RoomPath(id) + "/leave", null, token); }
        public Task<TicketDto> Ticket(string id, string role, CancellationToken token)
        { return Auth<TicketDto>("POST", RoomPath(id) + "/ticket", new RoleBody { role = role }, token); }
        public Task<MatchDto> Match(string mode, CancellationToken token)
        { return Auth<MatchDto>("POST", "/v1/matches", new ModeBody { mode = mode }, token); }
        public Task<MatchDto> MatchStatus(string id, CancellationToken token)
        { return Auth<MatchDto>("GET", "/v1/matches/" + Uri.EscapeDataString(id), null, token); }
        public Task<MatchDto> CancelMatch(string id, CancellationToken token)
        { return Auth<MatchDto>("POST", "/v1/matches/" + Uri.EscapeDataString(id) + "/cancel", null, token); }
        public Task<OnlineDto> Online(int offset, string search, CancellationToken token)
        { return Auth<OnlineDto>("GET", "/v1/online?offset=" + offset + "&limit=20&search=" + Uri.EscapeDataString(search ?? ""), null, token); }
        public Task<FriendsDto> Friends(CancellationToken token) { return Auth<FriendsDto>("GET", "/v1/friends", null, token); }
        public Task<RoomInvitesDto> RoomInvites(CancellationToken token) { return Auth<RoomInvitesDto>("GET", "/v1/room-invites", null, token); }
        public Task<RoomInviteDto> InviteFriend(string roomId, string accountId, int team, CancellationToken token)
        { return Auth<RoomInviteDto>("POST", RoomPath(roomId) + "/invites", new InviteBody { inviteeAccountId = accountId, team = team }, token); }
        public Task<AcceptedRoomInviteDto> AcceptRoomInvite(string id, CancellationToken token)
        { return Auth<AcceptedRoomInviteDto>("POST", "/v1/room-invites/" + Uri.EscapeDataString(id) + "/accept", null, token); }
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
                if (generation != sessionGeneration || lifetime.IsCancellationRequested) throw new OperationCanceledException();
                if (Session == null) throw new BusinessException("login_required", 401);
                if (Session.accessToken != previousAccess) return;
                var next = await Raw<SessionDto>("POST", "/v1/auth/refresh", new RefreshBody { refreshToken = Session.refreshToken }, null, token);
                if (generation != sessionGeneration || lifetime.IsCancellationRequested) throw new OperationCanceledException();
                ValidateSession(next);
                Session = next;
            }
            catch (BusinessException error) { if (error.Status == 401 && generation == sessionGeneration) Session = null; throw; }
            finally { refreshGate.Release(); }
        }
        private async Task<T> Auth<T>(string method, string path, object body, CancellationToken token) where T : class
        {
            if (Session == null) throw new BusinessException("login_required", 401);
            int generation = sessionGeneration;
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
            if (Session == null) throw new BusinessException("login_required", 401);
            int generation = sessionGeneration;
            string access = Session.accessToken;
            try { await Raw<object>(method, path, body, access, token); }
            catch (BusinessException error) when (error.Status == 401)
            {
                await Refresh(access, token);
                if (generation != sessionGeneration || Session == null) throw new OperationCanceledException();
                await Raw<object>(method, path, body, Session.accessToken, token);
            }
            if (generation != sessionGeneration) throw new OperationCanceledException();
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
                    completion.TrySetResult(request.responseCode == 204 ? null : JsonUtility.FromJson<T>(request.downloadHandler.text));
                }
                catch (Exception error) { completion.TrySetException(error); }
            }
            finally { request.Dispose(); pending.Remove(cancel); }
        }
        public void Dispose()
        {
            if (lifetime.IsCancellationRequested) return;
            ++sessionGeneration; lifetime.Cancel(); Session = null;
            foreach (var cancel in new List<Action>(pending)) cancel();
            pending.Clear();
        }
    }
}
