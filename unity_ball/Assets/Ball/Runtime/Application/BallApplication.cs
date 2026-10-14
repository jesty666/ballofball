using System;
using System.Threading;
using System.Threading.Tasks;
using Ball.Domain;
using Ball.Network;
using UnityEngine;

namespace Ball.Runtime
{
    public enum AppRoute { Splash, Home, ModeSelect, Gameplay, Result }
    public sealed class BallApplication : MonoBehaviour
    {
        public AppRoute Route { get; private set; }
        public MatchSimulation Match { get; private set; }
        public MatchResult LastResult { get; private set; }
        private ScreenUI ui;
        private WorldRenderer worldRenderer;
        private readonly GameInput input = new GameInput();
        private readonly NetworkPrediction networkPrediction = new NetworkPrediction();
        private readonly AndroidNetworkLatency androidNetworkLatency = new AndroidNetworkLatency();
        private bool networkWifiLatencyEnabled = true;
        private bool applicationFocused = true;
        private int networkUdpTrafficClass;
        private bool networkCompactDeltas = true;
        // LAN Wi-Fi can have short RTT spikes that exceed the initial UDP RTO.
        // The timed header lets the reliable channel measure those samples and
        // adapt before a burst of false retransmissions blocks the input lane.
        private bool networkTimedDatagrams = true;
        private bool networkGapReports;
        private float splashTime, hudTime, measuredMs;
        private readonly MatchClock clock = new MatchClock();
        private bool applicationPaused;
        private readonly System.Diagnostics.Stopwatch stopwatch = new System.Diagnostics.Stopwatch();
        private readonly FrameMetrics metrics=new FrameMetrics();
        private bool benchmark;
        private BusinessClient business;
        private RoomConnection roomConnection;
        private CancellationTokenSource networkLifetime;
        private string businessEndpoint="http://192.168.110.24:7080";
        private RoomDto activeRoom;
        private bool networkSpectator;
        private float networkHeartbeat;
        private string networkError;
        private int networkPageGeneration;
        private bool networkRoomVisible, networkLobbyVisible, networkFriendsVisible, networkInvitesVisible,
            networkOperation, roomPollRunning, presenceRunning, reconnecting;
        private bool networkReconnectOnResume;
        private int reconnectObservedTarget=-1;
        private uint networkSuspendVersion;
        private float nextRoomPoll, nextLobbyPoll, nextSocialPoll, nextPresence, sceneArrivedAt, interpolationSpan=MatchConfig.Step;
        private uint displayedState, displayedTick, displayedBaseline, displayedSubscription, watchRequest;
        private int desiredWatchTarget=-1;
        private float nextWatchTime;
        private string matchingId;
        private bool cancellingMatch;
        private bool fullFood;
        private float benchmarkTime;
        private float nextAILog;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal double NetworkPumpMillis { get; private set; }
        internal double NetworkRenderMillis { get; private set; }
        internal double NetworkUpdateMillis { get; private set; }
        internal RoomConnection ProfileConnection { get { return roomConnection; } }
        internal GameInput ProfileInput { get { return input; } }
        internal Camera ProfileCamera { get { return worldRenderer.Camera; } }
        internal int ProfileVisibleSkinBodies { get { return worldRenderer.VisibleSkinBodies; } }
        internal bool NetworkWifiLockHeld { get { return androidNetworkLatency.IsHeld; } }
        internal int NetworkWifiLockMode { get { return androidNetworkLatency.Mode; } }
        internal void SetProfileWifiLatency(bool enabled) { networkWifiLatencyEnabled = enabled; }
        internal void SetProfileTrafficClass(int value) { networkUdpTrafficClass = value; }
        internal void SetProfileCompactDeltas(bool enabled) { networkCompactDeltas = enabled; }
        internal void SetProfileTimedDatagrams(bool enabled) { networkTimedDatagrams = enabled; }
        internal void SetProfileGapReports(bool enabled) { networkGapReports = enabled; }

        internal async Task EnterProfileRoom(TicketDto ticket)
        {
            NewNetworkPage(); ReleaseMatch();
            RoomConnection connection = null;
            try {
                connection = await ConnectTicketAsync(ticket, CancellationToken.None);
                float deadline = Time.realtimeSinceStartup + 8;
                while (!connection.Scene.Ready) {
                    connection.Pump();
                    if (connection.Failure != null) throw new InvalidOperationException("profile_connection_failed");
                    if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("profile_baseline_timeout");
                    await Task.Delay(10);
                }
                roomConnection=connection; networkPrediction.Reset(); PlayerIdentity.SetNetworkNames(connection.Scene.Names);
                Route=AppRoute.Gameplay; networkSpectator=false; clock.Reset(); networkHeartbeat=hudTime=0;
                displayedState=displayedTick=displayedBaseline=displayedSubscription=0;
                ui.NetworkGameplay(input,ClearNetworkInput,ShowHome,false,SwitchWatchTarget);
                worldRenderer=new WorldRenderer(); worldRenderer.CullFood=!fullFood;
            } catch { connection?.Dispose(); throw; }
        }
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        { if(FindObjectOfType<BallApplication>()==null) new GameObject("BallApplication").AddComponent<BallApplication>(); }
        private void Awake()
        {
            AppearanceSettings.ApplyFrameRate();
            QualitySettings.antiAliasing=AppearanceSettings.AntiAliasing;
            QualitySettings.globalTextureMipmapLimit=0;
            Input.multiTouchEnabled=true;
            Screen.orientation=ScreenOrientation.LandscapeLeft;
            Screen.autorotateToPortrait=false; Screen.autorotateToPortraitUpsideDown=false;
            Screen.autorotateToLandscapeLeft=true; Screen.autorotateToLandscapeRight=true;
            ui=new ScreenUI(); Route=AppRoute.Splash; ui.Splash();
            if(Debug.isDebugBuild)
            {
                var arguments=Environment.GetCommandLineArgs();
                benchmark=Array.IndexOf(arguments,"-ballBenchmark")>=0;
                fullFood=Array.IndexOf(arguments,"-ballFullFood")>=0;
                if(benchmark) Application.runInBackground=true;
            }
            if(Debug.isDebugBuild && Application.platform==RuntimePlatform.Android)
            {
                using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                using(var intent=activity.Call<AndroidJavaObject>("getIntent"))
                { benchmark=intent.Call<bool>("getBooleanExtra","ballBenchmark",false); fullFood=intent.Call<bool>("getBooleanExtra","ballFullFood",false); }
            }
        }

        private async Task<RoomConnection> ConnectTicketAsync(TicketDto ticket, CancellationToken cancellation)
        {
            if (!string.IsNullOrEmpty(ticket.udpEndpoint))
            {
                var udp = new RoomConnection { UdpTrafficClass = networkUdpTrafficClass, CompactDeltas = networkCompactDeltas, TimedDatagrams = networkTimedDatagrams, GapReports = networkGapReports };
                try
                {
                    await udp.ConnectAsync(ticket.udpEndpoint, ticket.ticket, ticket.roomId, ticket.roomGeneration, cancellation);
                    return udp;
                }
                catch
                { udp.Dispose(); }
            }
            var reliable = new RoomConnection { CompactDeltas = networkCompactDeltas };
            await reliable.ConnectAsync(ticket.endpoint, ticket.ticket, ticket.roomId, ticket.roomGeneration, cancellation);
            return reliable;
        }
        public void ShowHome()
        { NewNetworkPage(); ReleaseMatch(); Route=AppRoute.Home; ui.Home(ShowModes,()=> { if(business!=null&&business.LoggedIn) RestoreNetworkSession(); else ShowNetworkAuth(false); },mode=>StartMatch(new MatchConfig(mode,players:mode==GameMode.Teams?50:40,playerStartMass:Debug.isDebugBuild?1000:100))); }

        private int NewNetworkPage()
        { networkRoomVisible=false; networkLobbyVisible=false; networkFriendsVisible=false; networkInvitesVisible=false; networkOperation=false; return ++networkPageGeneration; }
        private bool NetworkCurrent(int generation)
        { return generation==networkPageGeneration && this!=null; }

        public void ShowNetworkAuth(bool register)
        {
            NewNetworkPage(); ReleaseMatch(); Route=AppRoute.Home;
            ui.NetworkAuth(businessEndpoint,register,(next)=>ShowNetworkAuth(next),
                (endpoint,username,nickname,password)=>SubmitNetworkAuth(register,endpoint,username,nickname,password),ShowHome);
        }

        private static bool ValidNetworkUsername(string value)
        {
            if(string.IsNullOrWhiteSpace(value)||value.Length<3||value.Length>32) return false;
            foreach(char c in value)
                if(!((c>='A'&&c<='Z')||(c>='a'&&c<='z')||(c>='0'&&c<='9')||c=='_')) return false;
            return true;
        }

        private async void SubmitNetworkAuth(bool register,string endpoint,string username,string nickname,string password)
        {
            if(networkOperation) return;
            if(!ValidNetworkUsername(username)) { ui.NetworkMessage("账号需为 3-32 位字母、数字或下划线"); return; }
            if(string.IsNullOrEmpty(password)||password.Length<8||password.Length>128) { ui.NetworkMessage("密码需为 8-128 位"); return; }
            // Registration no longer asks for a second nickname field; the account name is the initial display name.
            if(register&&string.IsNullOrWhiteSpace(nickname)) nickname=username.Trim();
            int generation=networkPageGeneration; networkOperation=true;
            try
            {
                networkError=null; ui.NetworkBusy(true,"正在连接服务器…");
                business?.Dispose(); business=new BusinessClient(this,endpoint); businessEndpoint=business.Endpoint;
                networkLifetime?.Cancel(); networkLifetime=new CancellationTokenSource();
                if(register) await business.Register(username,nickname,password,networkLifetime.Token);
                else await business.Login(username,password,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                PlayerPrefs.SetString("network.username",username); PlayerPrefs.Save();
                RestoreNetworkSession();
            }
            catch(Exception error)
            {
                if(!NetworkCurrent(generation)) return;
                networkError=error.Message; networkOperation=false;
                if(register&&error is BusinessException registerError&&registerError.Message=="username_taken")
                {
                    PlayerPrefs.SetString("network.username",username.Trim()); PlayerPrefs.Save();
                    ShowNetworkAuth(false);
                    ui.NetworkMessage("该账号已注册，请直接登录");
                    return;
                }
                ui.NetworkBusy(false,"登录失败："+NetworkAuthError(error));
            }
        }

        private static string NetworkAuthError(Exception error)
        {
            string code=error==null?"":error.Message;
            switch(code)
            {
                case "invalid_credentials": return "账号或密码错误";
                case "invalid_request": return "账号或密码格式不正确";
                case "invalid_endpoint": return "服务器地址格式不正确";
                case "connection_failed": return "无法连接服务器";
                case "username_taken": return "该账号已注册，请直接登录";
                default: return string.IsNullOrEmpty(code)?"未知错误":code;
            }
        }

        private async void RestoreNetworkSession()
        {
            int generation=NewNetworkPage();
            try
            {
                var me=await business.Me(networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                if(me.room!=null&&!string.IsNullOrEmpty(me.room.id)) { activeRoom=me.room; ShowNetworkRoom(); }
                else if(me.match!=null&&!string.IsNullOrEmpty(me.match.id)&&(me.match.state=="queued"||me.match.state=="assigning")) await FollowNetworkMatch(me.match);
                else ShowNetworkLobby(false);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { ShowNetworkAuth(false); ui.NetworkMessage("会话读取失败："+error.Message); } }
        }

        private void ShowNetworkLobby(bool onlineTab)
        {
            if(business==null||!business.LoggedIn) { ShowNetworkAuth(false); return; }
            NewNetworkPage(); ReleaseMatch(); Route=AppRoute.Home; networkLobbyVisible=true; networkLobbyOnline=onlineTab; networkOffset=0;
            nextLobbyPoll=Time.realtimeSinceStartup+5;
            ui.NetworkLobby(business.Session.account,onlineTab,tab=>ShowNetworkLobby(tab),StartNetworkMatch,
                ShowNetworkCreate,()=>RefreshNetworkLobby(false),ShowNetworkFriends,ShowNetworkInvites,LogoutNetwork,ShowHome);
            RefreshNetworkLobby();
        }

        private async void RefreshNetworkLobby(bool quiet=false)
        {
            if(business==null||!business.LoggedIn) return;
            if(networkOperation) return;
            int generation=networkPageGeneration; networkOperation=true;
            try
            {
                if(!quiet) ui.NetworkBusy(true,"刷新联机大厅…");
                if(networkLobbyOnline) { var online=await business.Online(networkOffset,"",networkLifetime.Token); if(!NetworkCurrent(generation)) return; ui.NetworkOnline(online,networkOffset,offset=>{networkOffset=offset;RefreshNetworkLobby();},WatchOnlinePlayer); }
                else { var rooms=await business.Rooms(networkLifetime.Token); if(!NetworkCurrent(generation)) return; ui.NetworkRooms(rooms,JoinNetworkRoom,WatchNetworkRoom); }
                networkOperation=false;
                if(!quiet) ui.NetworkBusy(false);
                nextLobbyPoll=Time.realtimeSinceStartup+5;
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; if(!quiet) ui.NetworkBusy(false,"刷新失败："+error.Message); else nextLobbyPoll=Time.realtimeSinceStartup+5; } }
        }
        private bool networkLobbyOnline;
        private int networkOffset;
        private void ShowNetworkFriends()
        {
            if(business==null||!business.LoggedIn) { ShowNetworkAuth(false); return; }
            NewNetworkPage(); ReleaseMatch(); Route=AppRoute.Home; networkFriendsVisible=true; nextSocialPoll=Time.realtimeSinceStartup+5;
            ui.NetworkFriends(null,AddNetworkFriend,ShowNetworkFriendDetail,WatchNetworkFriend,JoinNetworkFriend,AcceptNetworkFriend,RejectNetworkFriend,RemoveNetworkFriend,RefreshNetworkFriends,()=>ShowNetworkLobby(false));
            RefreshNetworkFriends();
        }
        private void ShowNetworkInvites()
        {
            if(business==null||!business.LoggedIn) { ShowNetworkAuth(false); return; }
            NewNetworkPage(); ReleaseMatch(); Route=AppRoute.Home; networkInvitesVisible=true; nextSocialPoll=Time.realtimeSinceStartup+5;
            ui.NetworkInvites(null,business.Session.account.id,AcceptNetworkInvite,RejectNetworkInvite,RefreshNetworkInvites,()=>ShowNetworkLobby(false));
            RefreshNetworkInvites();
        }
        private void RefreshNetworkInvites() { RefreshNetworkInvites(false); }
        private async void RefreshNetworkInvites(bool quiet)
        {
            if(business==null||!business.LoggedIn||networkOperation) return;
            int generation=networkPageGeneration; networkOperation=true;
            try
            {
                if(!quiet) ui.NetworkBusy(true,"读取组队邀请…"); var invites=await business.RoomInvites(networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                ui.NetworkInvites(invites,business.Session.account.id,AcceptNetworkInvite,RejectNetworkInvite,RefreshNetworkInvites,()=>ShowNetworkLobby(false));
                networkOperation=false; if(!quiet) ui.NetworkBusy(false); nextSocialPoll=Time.realtimeSinceStartup+5;
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; if(!quiet) ui.NetworkBusy(false,"邀请读取失败："+error.Message); else nextSocialPoll=Time.realtimeSinceStartup+5; } }
        }
        private void ShowNetworkInviteFriends()
        {
            if(activeRoom==null||activeRoom.mode!="teams"||activeRoom.state!="waiting") { ui.NetworkMessage("只有等待中的团战房间可以邀请好友"); return; }
            NewNetworkPage(); Route=AppRoute.Home;
            ui.NetworkInviteFriends(null,SendNetworkInvite,RefreshNetworkInviteFriends,ShowNetworkRoom);
            RefreshNetworkInviteFriends();
        }
        private async void RefreshNetworkInviteFriends()
        {
            if(business==null||!business.LoggedIn||networkOperation) return;
            int generation=networkPageGeneration; networkOperation=true;
            try
            {
                ui.NetworkBusy(true,"读取可邀请好友…"); var friends=await business.Friends(networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                ui.NetworkInviteFriends(friends,SendNetworkInvite,RefreshNetworkInviteFriends,ShowNetworkRoom);
                networkOperation=false; ui.NetworkBusy(false);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"好友读取失败："+error.Message); } }
        }
        private async void SendNetworkInvite(FriendDto friend)
        {
            if(networkOperation||activeRoom==null) return;
            var members=activeRoom.members??new RoomMemberDto[0]; var self=Array.Find(members,value=>value.accountId==business.Session.account.id);
            int team=self==null?1:self.team; int generation=networkPageGeneration; networkOperation=true;
            try
            {
                ui.NetworkBusy(true,"发送组队邀请…"); await business.InviteFriend(activeRoom.id,friend.accountId,team,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return; networkOperation=false; ui.NetworkBusy(false,"已邀请 "+friend.nickname);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"邀请失败："+error.Message); } }
        }
        private async void AcceptNetworkInvite(RoomInviteDto invite)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try
            {
                ui.NetworkBusy(true,"加入队伍…"); var accepted=await business.AcceptRoomInvite(invite.id,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return; activeRoom=accepted.room; networkOperation=false; ShowNetworkRoom();
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"接受邀请失败："+error.Message); } }
        }
        private async void RejectNetworkInvite(RoomInviteDto invite)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try
            {
                ui.NetworkBusy(true,"处理邀请…"); await business.RejectRoomInvite(invite.id,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return; networkOperation=false; RefreshNetworkInvites();
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"拒绝邀请失败："+error.Message); } }
        }
        private void RefreshNetworkFriends() { RefreshNetworkFriends(false); }
        private async void RefreshNetworkFriends(bool quiet)
        {
            if(business==null||!business.LoggedIn||networkOperation) return;
            int generation=networkPageGeneration; networkOperation=true;
            try
            {
                if(!quiet) ui.NetworkBusy(true,"读取好友列表…");
                var friends=await business.Friends(networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                ui.NetworkFriends(friends,AddNetworkFriend,ShowNetworkFriendDetail,WatchNetworkFriend,JoinNetworkFriend,AcceptNetworkFriend,RejectNetworkFriend,RemoveNetworkFriend,RefreshNetworkFriends,()=>ShowNetworkLobby(false));
                networkOperation=false; if(!quiet) ui.NetworkBusy(false); nextSocialPoll=Time.realtimeSinceStartup+5;
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; if(!quiet) ui.NetworkBusy(false,"好友列表读取失败："+error.Message); else nextSocialPoll=Time.realtimeSinceStartup+5; } }
        }
        private async void AddNetworkFriend(string username)
        {
            if(networkOperation||string.IsNullOrWhiteSpace(username)) return;
            int generation=networkPageGeneration; networkOperation=true;
            try { ui.NetworkBusy(true,"发送好友请求…"); await business.AddFriend(username,networkLifetime.Token); if(NetworkCurrent(generation)) { networkOperation=false; RefreshNetworkFriends(); } }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"添加失败："+error.Message); } }
        }
        private async void AcceptNetworkFriend(FriendRequestDto request)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { ui.NetworkBusy(true,"接受好友请求…"); await business.AcceptFriend(request.id,networkLifetime.Token); if(NetworkCurrent(generation)) { networkOperation=false; RefreshNetworkFriends(); } }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"接受失败："+error.Message); } }
        }
        private async void RejectNetworkFriend(FriendRequestDto request)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { ui.NetworkBusy(true,"处理好友请求…"); await business.RejectFriend(request.id,networkLifetime.Token); if(NetworkCurrent(generation)) { networkOperation=false; RefreshNetworkFriends(); } }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"拒绝失败："+error.Message); } }
        }
        private async void RemoveNetworkFriend(FriendDto friend)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { ui.NetworkBusy(true,"删除好友…"); await business.RemoveFriend(friend.accountId,networkLifetime.Token); if(NetworkCurrent(generation)) { networkOperation=false; RefreshNetworkFriends(); } }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"删除失败："+error.Message); } }
        }
        private void ShowNetworkFriendDetail(FriendDto friend)
        {
            if(!NetworkCurrent(networkPageGeneration)) return;
            networkFriendsVisible=false;
            ui.NetworkFriendDetail(friend,WatchNetworkFriend,JoinNetworkFriend,RemoveNetworkFriend,RefreshNetworkFriends);
        }
        private async void JoinNetworkFriend(FriendDto friend)
        {
            if(string.IsNullOrEmpty(friend.roomId)) { ui.NetworkMessage("好友当前没有可加入的房间"); return; }
            int generation=NewNetworkPage();
            try
            {
                var room=await business.Room(friend.roomId,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                if(room.state!="waiting") { WatchNetworkFriend(friend); return; }
                activeRoom=room; JoinNetworkRoom(room);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) ui.NetworkMessage("加入好友房间失败："+error.Message); }
        }
        private async void WatchNetworkFriend(FriendDto friend)
        {
            if(string.IsNullOrEmpty(friend.roomId)) { ui.NetworkMessage("好友当前没有可观战的对局"); return; }
            int generation=NewNetworkPage();
            try
            {
                var room=await business.Room(friend.roomId,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                activeRoom=room; await EnterNetworkRoom(true);
                var member=Array.Find(room.members??new RoomMemberDto[0],value=>value.accountId==friend.accountId);
                if(member!=null&&roomConnection!=null&&networkSpectator) ScheduleWatchTarget(member.playerSlot);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) ui.NetworkMessage("进入观战失败："+error.Message); }
        }
        private void ShowNetworkCreate() { NewNetworkPage(); ui.NetworkCreate(CreateNetworkRoom,()=>ShowNetworkLobby(false)); }
        private async void CreateNetworkRoom(string mode,string name,bool spectators)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { ui.NetworkBusy(true,"正在创建房间…"); var room=await business.Create(mode,name,spectators,networkLifetime.Token); if(!NetworkCurrent(generation)) return; activeRoom=room; ShowNetworkRoom(); }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"创建失败："+error.Message); } }
        }
        private async void JoinNetworkRoom(RoomDto room)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            int team=0;
            if(room.mode=="teams") for(int candidate=1;candidate<=10;candidate++)
                if(Array.FindAll(room.members??new RoomMemberDto[0],member=>member.team==candidate).Length<5) { team=candidate; break; }
            try { ui.NetworkBusy(true,"正在加入房间…"); var joined=await business.Join(room.id,team,networkLifetime.Token); if(!NetworkCurrent(generation)) return; activeRoom=joined; ShowNetworkRoom(); }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"加入失败："+error.Message); } }
        }
        private async void StartNetworkMatch(string mode)
        {
            if(networkOperation) return; int generation=NewNetworkPage(); networkOperation=true;
            try
            {
                ui.NetworkNotice("匹配中","正在寻找对局…",()=>{});
                var attempt=await business.Match(mode,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                await FollowNetworkMatch(attempt);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { ShowNetworkLobby(false); ui.NetworkMessage("匹配失败："+error.Message); } }
        }
        private async Task FollowNetworkMatch(MatchDto attempt)
        {
            int generation=NewNetworkPage(); matchingId=attempt.id; cancellingMatch=false;
            ui.NetworkNotice("匹配中","正在寻找对局…",CancelNetworkMatch);
            try
            {
                while(NetworkCurrent(generation))
                {
                    if(attempt.state=="assigned"&&!string.IsNullOrEmpty(attempt.roomId))
                    {
                        var room=await business.Room(attempt.roomId,networkLifetime.Token);
                        if(!NetworkCurrent(generation)) return;
                        activeRoom=room; matchingId=null; await EnterNetworkRoom(false); return;
                    }
                    if(attempt.state=="cancelled"||attempt.state=="expired")
                    { matchingId=null; ShowNetworkLobby(false); ui.NetworkMessage(attempt.state=="cancelled"?"已取消匹配":"匹配超时"); return; }
                    await Task.Delay(500,networkLifetime.Token);
                    attempt=await business.MatchStatus(attempt.id,networkLifetime.Token);
                }
            }
            catch(Exception error)
            { if(NetworkCurrent(generation)) ui.NetworkNotice("匹配连接中断",error.Message,RestoreNetworkSession); }
        }
        private async void CancelNetworkMatch()
        {
            if(matchingId==null||cancellingMatch) return;
            int generation=networkPageGeneration; cancellingMatch=true;
            try
            {
                var attempt=await business.CancelMatch(matchingId,networkLifetime.Token);
                if(NetworkCurrent(generation)) ui.NetworkMessage(attempt.state=="cancelled"?"已取消匹配":"已分配对局，正在进入…");
            }
            catch(Exception error) { if(NetworkCurrent(generation)) ui.NetworkMessage("取消失败："+error.Message); }
            finally { if(NetworkCurrent(generation)) cancellingMatch=false; }
        }
        private async void ShowNetworkRoom()
        {
            int generation=NewNetworkPage(); Route=AppRoute.Home;
            try
            {
                var room=await business.Room(activeRoom.id,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                activeRoom=room;
                networkRoomVisible=true; nextRoomPoll=Time.realtimeSinceStartup+1;
                if(room.state=="running") { await EnterNetworkRoom(false); return; }
                ui.NetworkRoom(room,business.Session.account.id,SetNetworkReady,StartNetworkRoom,ShowNetworkInviteFriends,LeaveNetworkRoom);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) ui.NetworkMessage("房间读取失败："+error.Message); }
        }
        private async void SetNetworkReady(bool ready,int team)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { ui.NetworkBusy(true); var room=await business.Ready(activeRoom.id,ready,team,networkLifetime.Token); if(!NetworkCurrent(generation)) return; activeRoom=room; ShowNetworkRoom(); }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"准备失败："+error.Message); } }
        }
        private async void StartNetworkRoom()
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try
            {
                ui.NetworkBusy(true,"正在创建对局…"); var room=await business.Start(activeRoom.id,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return; activeRoom=room; await EnterNetworkRoom(false);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"开局失败："+error.Message); } }
        }
        private async void LeaveNetworkRoom()
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { ui.NetworkBusy(true,"正在退出房间…"); await business.Leave(activeRoom.id,networkLifetime.Token); if(!NetworkCurrent(generation)) return; activeRoom=null; ShowNetworkLobby(false); }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"退出房间失败："+error.Message); } }
        }
        private async Task EnterNetworkRoom(bool spectator)
        {
            if(activeRoom==null) throw new BusinessException("room_missing");
            int generation=NewNetworkPage();
            networkSpectator=spectator;
            ui.NetworkNotice(spectator?"进入观战":"进入对局","正在同步场景…",LeaveNetworkGameplay);
            RoomConnection connection=null;
            try
            {
                var ticket=await business.Ticket(activeRoom.id,spectator?"watch":"player",networkLifetime.Token);
                if(!NetworkCurrent(generation)) { connection?.Dispose(); return; }
                ReleaseMatch();
                connection=await ConnectTicketAsync(ticket,networkLifetime.Token);
                float deadline=Time.realtimeSinceStartup+8;
                while(!connection.Scene.Ready)
                {
                    if(!NetworkCurrent(generation)) { connection.Dispose(); return; }
                    connection.Pump();
                    if(connection.Failure!=null) throw new BusinessException(connection.Failure);
                    if(Time.realtimeSinceStartup>=deadline) throw new BusinessException("baseline_timeout");
                    if(!connection.Scene.Ready) await Task.Delay(10,networkLifetime.Token);
                }
                if(!NetworkCurrent(generation)) { connection.Dispose(); return; }
                roomConnection=connection; networkPrediction.Reset(); connection.ProtocolError+=OnNetworkProtocolError; connection.MatchEnded+=OnNetworkEnded;
                PlayerIdentity.SetNetworkNames(connection.Scene.Names);
                Route=AppRoute.Gameplay; clock.Reset(); networkHeartbeat=0; hudTime=0;
                displayedState=0; displayedTick=0; displayedBaseline=0; displayedSubscription=0;
                ui.NetworkGameplay(input,ClearNetworkInput,LeaveNetworkGameplay,spectator,SwitchWatchTarget);
                worldRenderer=new WorldRenderer(); worldRenderer.CullFood=!fullFood;
            }
            catch(Exception error)
            {
                connection?.Dispose();
                if(NetworkCurrent(generation)) ui.NetworkNotice("连接失败",error.Message,LeaveNetworkGameplay);
            }
        }
        private async void WatchNetworkRoom(RoomDto room)
        { activeRoom=room; await EnterNetworkRoom(true); }
        private async void WatchOnlinePlayer(OnlinePlayerDto player)
        {
            int generation=NewNetworkPage();
            if(!string.IsNullOrEmpty(player.roomId)) try
            {
                var room=await business.Room(player.roomId,networkLifetime.Token); if(!NetworkCurrent(generation)) return;
                activeRoom=room; await EnterNetworkRoom(true);
                var member=Array.Find(room.members??new RoomMemberDto[0],value=>value.accountId==player.accountId);
                if(member!=null&&roomConnection!=null&&networkSpectator&&roomConnection.Scene.RoomId==room.id)
                    ScheduleWatchTarget(member.playerSlot);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) ui.NetworkMessage("观战失败："+error.Message); }
        }
        private void SwitchWatchTarget(int direction)
        {
            if(roomConnection==null||!roomConnection.Scene.Ready) return;
            var scene=roomConnection.Scene;
            int current=desiredWatchTarget>=0?desiredWatchTarget:scene.ObservedSlot;
            for(int step=1;step<=scene.Config.Players;step++)
            {
                int target=(current+direction*step+scene.Config.Players)%scene.Config.Players;
                if(scene.PlayerMass[target]>0) { ScheduleWatchTarget(target); return; }
            }
        }
        private void ScheduleWatchTarget(int slot)
        { desiredWatchTarget=slot; nextWatchTime=Mathf.Max(nextWatchTime,Time.realtimeSinceStartup+.25f); }
        private void OnNetworkProtocolError(string error) { networkError=error; if(Route==AppRoute.Gameplay) ui.NetworkHudMessage("同步异常："+error); }
        private void OnNetworkEnded(string reason)
        { if(Route==AppRoute.Gameplay) { NewNetworkPage(); ReleaseMatch(); Route=AppRoute.Result; ui.NetworkNotice("对局结束",reason,LeaveNetworkGameplay); } }
        private void LogoutNetwork()
        { if(!networkOperation) _=LogoutNetworkAsync(); }
        private async Task LogoutNetworkAsync()
        {
            int generation=networkPageGeneration; networkOperation=true; ui.NetworkBusy(true,"正在退出账号…");
            var client=business;
            try { if(client!=null) await client.Logout(networkLifetime.Token); }
            catch(Exception error) { if(NetworkCurrent(generation)) networkError=error.Message; }
            finally { if(NetworkCurrent(generation)) { activeRoom=null; ShowHome(); } }
        }
        private void LeaveNetworkGameplay()
        { NewNetworkPage(); ReleaseMatch(); if(networkSpectator||activeRoom==null) { activeRoom=null; ShowNetworkLobby(false); } else LeaveNetworkRoom(); }
        private void ClearNetworkInput()
        { input.Clear(); networkPrediction.Reset(); roomConnection?.Submit(new PlayerCommand()); }

        private async void PollNetworkRoom()
        {
            int generation=networkPageGeneration; roomPollRunning=true;
            try
            {
                var room=await business.Room(activeRoom.id,networkLifetime.Token);
                if(!NetworkCurrent(generation)||networkOperation) return;
                bool changed=room.version!=activeRoom.version; activeRoom=room;
                if(room.state=="running") await EnterNetworkRoom(false);
                else if(changed) ui.NetworkRoom(room,business.Session.account.id,SetNetworkReady,StartNetworkRoom,ShowNetworkInviteFriends,LeaveNetworkRoom);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) ui.NetworkMessage("房间同步失败："+error.Message); }
            finally { roomPollRunning=false; }
        }
        private async void RefreshNetworkPresence()
        {
            var client=business; presenceRunning=true;
            try { await client.Heartbeat(networkLifetime.Token); }
            catch(Exception error) { if(client==business&&Route==AppRoute.Gameplay) ui.NetworkHudMessage("大厅连接异常："+error.Message); }
            finally { presenceRunning=false; }
        }
        private async void ReconnectNetworkRoom()
        {
            if(reconnecting||activeRoom==null) return;
            reconnecting=true; int generation=networkPageGeneration;
            bool spectator=networkSpectator;
            int observed=reconnectObservedTarget;
            if(observed<0&&roomConnection!=null&&roomConnection.Scene.Ready) observed=roomConnection.Scene.ObservedSlot;
            reconnectObservedTarget=-1;
            ClearNetworkInput(); roomConnection?.Dispose(); roomConnection=null;
            ui.NetworkHudMessage("连接中断，正在重连…");
            float deadline=Time.realtimeSinceStartup+30;
            try
            {
                while(NetworkCurrent(generation)&&Time.realtimeSinceStartup<deadline)
                {
                    if(applicationPaused) { await Task.Delay(100,networkLifetime.Token); continue; }
                    RoomConnection replacement=null;
                    try
                    {
                        await Task.Delay(1000,networkLifetime.Token);
                        if(applicationPaused) continue;
                        var ticket=await business.Ticket(activeRoom.id,spectator?"watch":"player",networkLifetime.Token);
                        if(!NetworkCurrent(generation)) return;
                        replacement=await ConnectTicketAsync(ticket,networkLifetime.Token);
                        float baselineDeadline=Time.realtimeSinceStartup+8;
                        while(!replacement.Scene.Ready&&!applicationPaused&&NetworkCurrent(generation)&&Time.realtimeSinceStartup<baselineDeadline)
                        { replacement.Pump(); if(replacement.Failure!=null) throw new BusinessException(replacement.Failure); await Task.Delay(10,networkLifetime.Token); }
                        if(!NetworkCurrent(generation)) return;
                        if(applicationPaused) continue;
                        if(!replacement.Scene.Ready) throw new BusinessException("baseline_timeout");
                        roomConnection=replacement; replacement=null;
                        roomConnection.ProtocolError+=OnNetworkProtocolError; roomConnection.MatchEnded+=OnNetworkEnded;
                        if(spectator) ScheduleWatchTarget(observed);
                        input.Clear(); networkHeartbeat=0; displayedState=0; networkPrediction.Reset(); networkReconnectOnResume=false;
                        ui.NetworkHudMessage("连接已恢复"); return;
                    }
                    catch(BusinessException error) when(error.Status==401||error.Status==403||error.Status==404||error.Message=="room_not_running")
                    { if(NetworkCurrent(generation)) ui.NetworkNotice("无法恢复对局",error.Message,LeaveNetworkGameplay); return; }
                    catch(Exception error) { if(NetworkCurrent(generation)) ui.NetworkHudMessage("正在重连："+error.Message); }
                    finally { replacement?.Dispose(); }
                }
                if(NetworkCurrent(generation)) ui.NetworkNotice("连接中断","重连超时",LeaveNetworkGameplay);
            }
            finally { reconnecting=false; }
        }
        public void ShowModes()
        { NewNetworkPage(); ReleaseMatch(); Route=AppRoute.ModeSelect; ui.Modes(mode=>StartMatch(new MatchConfig(mode,players:mode==GameMode.Teams?50:40,playerStartMass:Debug.isDebugBuild?1000:100)),ShowHome); }
        public void StartMatch(MatchConfig config)
        {
            NewNetworkPage(); ReleaseMatch(); Match=new MatchSimulation(config); if(Debug.isDebugBuild) Match.DebugTrace=message=>Debug.Log(message); worldRenderer=new WorldRenderer();
            worldRenderer.CullFood=!fullFood;
            if(Debug.isDebugBuild) Debug.Log("BALL_CONFIG mode="+config.Mode+" players="+config.Players+" teams="+config.TeamCount+" food_culling="+worldRenderer.CullFood+" benchmark="+benchmark);
            Route=AppRoute.Gameplay; clock.Reset(); hudTime=0; nextAILog=10; ui.Gameplay(input,TogglePause);
            worldRenderer.Render(Match,1,1); ui.UpdateHud(Match,60,0);
        }
        public void StartSceneMatch(GameMode mode, SceneRoster roster)
        {
            if (roster == null) throw new ArgumentNullException("roster");
            StartMatch(new MatchConfig(mode, sceneRoster: roster));
        }
        public void TogglePause()
        {
            if(Match==null||Route!=AppRoute.Gameplay) return;
            if(Match.Phase==MatchPhase.Paused&&ui.HasSettings) return;
            bool paused=Match.Phase!=MatchPhase.Paused; Match.SetPaused(paused); input.Clear(); clock.Reset();
            ui.Pause(paused,TogglePause,()=> { Match.Finish(true); ShowResult(); });
        }
        public void ShowResult()
        {
            if(Match==null||Match.Result==null) return;
            LastResult=Match.Result; ReleaseMatch(); Route=AppRoute.Result; ui.Result(LastResult,ShowHome);
        }
        private void Update()
        {
            androidNetworkLatency.SetActive(networkWifiLatencyEnabled && Route == AppRoute.Gameplay &&
                roomConnection != null && roomConnection.IsConnected && !applicationPaused && applicationFocused);
            ui.UpdateSafeArea();
            float now=Time.realtimeSinceStartup;
            if(!applicationPaused&&business!=null&&business.LoggedIn)
            {
                if(!presenceRunning&&now>=nextPresence) { nextPresence=now+5; RefreshNetworkPresence(); }
                if(networkRoomVisible&&!roomPollRunning&&!networkOperation&&now>=nextRoomPoll)
                { nextRoomPoll=now+1; PollNetworkRoom(); }
                if(networkLobbyVisible&&!networkOperation&&now>=nextLobbyPoll)
                { nextLobbyPoll=now+5; RefreshNetworkLobby(true); }
                if((networkFriendsVisible||networkInvitesVisible)&&!networkOperation&&now>=nextSocialPoll)
                { nextSocialPoll=now+5; if(networkFriendsVisible) RefreshNetworkFriends(true); else RefreshNetworkInvites(true); }
            }
            if(Route==AppRoute.Splash) { splashTime+=Time.unscaledDeltaTime; if(splashTime>=1.2f) { if(benchmark) StartMatch(new MatchConfig(GameMode.Free,playerStartMass:16000)); else ShowHome(); } return; }
            if(Route!=AppRoute.Gameplay)
            {
                if(Input.GetKeyDown(KeyCode.Escape)) ui.CloseTopModal();
                return;
            }
            if(roomConnection!=null)
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                long networkStarted=System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                roomConnection.Pump(Mathf.Clamp01((now-sceneArrivedAt)/interpolationSpan));
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                NetworkPumpMillis=(System.Diagnostics.Stopwatch.GetTimestamp()-networkStarted)*1000.0/System.Diagnostics.Stopwatch.Frequency;
#endif
                if(roomConnection==null) return;
                if(roomConnection.Failure!=null) { if(!applicationPaused) ReconnectNetworkRoom(); return; }
                var scene=roomConnection.Scene;
                if(!scene.Ready) return;
                if(displayedState!=scene.StateId||displayedBaseline!=scene.BaselineId||displayedSubscription!=scene.SubscriptionGeneration)
                {
                    bool reset=displayedState==0||displayedBaseline!=scene.BaselineId||displayedSubscription!=scene.SubscriptionGeneration;
                    if(reset) nextWatchTime=Mathf.Max(nextWatchTime,now+.25f);
                    // The server tick gap is authoritative, but packet arrival is
                    // allowed to jitter. Smooth the display window so a delayed
                    // delta does not make the next movement snap or stall.
                    interpolationSpan = NetworkInterpolation.SmoothSpan(
                        interpolationSpan, scene.ServerTick-displayedTick, reset);
                    networkPrediction.OnAuthoritativeState(scene.StateId);
                    sceneArrivedAt=now; displayedState=scene.StateId; displayedTick=scene.ServerTick;
                    displayedBaseline=scene.BaselineId; displayedSubscription=scene.SubscriptionGeneration;
                    PlayerIdentity.SetNetworkNames(scene.Names);
                }
                if(desiredWatchTarget>=0&&now>=nextWatchTime&&!roomConnection.Resynchronizing)
                { roomConnection.Watch(desiredWatchTarget,++watchRequest); desiredWatchTarget=-1; nextWatchTime=now+.25f; }
                if(applicationPaused) return;
                if(Input.GetKeyDown(KeyCode.Escape)) { if(!ui.CloseTopModal()) ui.OpenNetworkSettings(ClearNetworkInput); }
                if(ui.HasSettings) networkHeartbeat=0;
                else
                {
                    input.Poll(); networkHeartbeat+=Time.unscaledDeltaTime;
                    if(networkHeartbeat>=MatchConfig.Step)
                    {
                        networkHeartbeat%=MatchConfig.Step;
                        PlayerCommand command=input.Consume(worldRenderer.Camera,worldRenderer.PlayerCenter);
                        networkPrediction.SetCommand(command); roomConnection.Submit(command);
                    }
                }
                stopwatch.Restart();
                worldRenderer.Render(scene,Mathf.Clamp01((now-sceneArrivedAt)/interpolationSpan),Time.unscaledDeltaTime,scene.ObservedSlot,networkPrediction);
                stopwatch.Stop();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                NetworkRenderMillis=stopwatch.Elapsed.TotalMilliseconds;
#endif
                // Keep network frames in the same bounded diagnostics stream as
                // local frames. The authoritative simulation runs on the room
                // host, so its client-side simulation cost is zero here; render
                // CPU and GC remain directly measurable on Android.
                if(Debug.isDebugBuild)
                    metrics.Add(Time.unscaledDeltaTime,0,(float)stopwatch.Elapsed.TotalMilliseconds,
                        (int)scene.ServerTick,worldRenderer.ActiveBodies,worldRenderer.FoodMeshRebuilds);
                hudTime+=Time.unscaledDeltaTime;
                if(hudTime>=.2f) { hudTime=0; ui.UpdateHud(scene,1/Mathf.Max(.001f,Time.smoothDeltaTime)); }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                NetworkUpdateMillis=(System.Diagnostics.Stopwatch.GetTimestamp()-networkStarted)*1000.0/System.Diagnostics.Stopwatch.Frequency;
#endif
                return;
            }
            if(Match==null) return;
            if(Input.GetKeyDown(KeyCode.Escape))
            { if(!ui.CloseTopModal()) TogglePause(); }
            if(Match.Phase!=MatchPhase.Playing||applicationPaused) return;
            input.Poll(); clock.Add(Time.unscaledDeltaTime);
            stopwatch.Restart(); int steps=0;
            while(clock.CanStep() && Match.Phase==MatchPhase.Playing && steps<6)
            {
                var command=input.Consume(worldRenderer.Camera,worldRenderer.PlayerCenter);
                if(benchmark)
                {
                    if(Match.Tick%250==0)
                    {
                        int active=0; for(int i=0;i<16;i++) if(Match.Bodies[i].Active) { Match.Bodies[i].Mass=Mathf.Max(Match.Bodies[i].Mass,1000); active++; }
                        Debug.Log("BALL_STRESS_PLAYER fragments="+active+" mass="+Match.PlayerMass[0]);
                    }
                    command=new PlayerCommand { Direction=new V2(Mathf.Cos(Match.Tick*.007f),Mathf.Sin(Match.Tick*.007f)),Split=Match.Tick%10==0,Feed=Match.Tick>40 };
                }
                Match.Step(command); clock.ConsumeStep(); steps++;
            }
            stopwatch.Stop(); float simulationMs=(float)stopwatch.Elapsed.TotalMilliseconds; if(steps>0) measuredMs=simulationMs/steps;
            if(Match.Phase==MatchPhase.Finished) { ShowResult(); return; }
            stopwatch.Restart(); worldRenderer.Render(Match,clock.Alpha,Time.unscaledDeltaTime); stopwatch.Stop();
            if(Debug.isDebugBuild) metrics.Add(Time.unscaledDeltaTime,simulationMs,(float)stopwatch.Elapsed.TotalMilliseconds,Match.Tick,worldRenderer.ActiveBodies,worldRenderer.FoodMeshRebuilds);
            if(benchmark&&Application.platform!=RuntimePlatform.Android)
            {
                benchmarkTime+=Time.unscaledDeltaTime;
                if(benchmarkTime>=30) { Debug.Log("BALL_DESKTOP_BENCHMARK FINISHED"); Application.Quit(); }
            }
            hudTime+=Time.unscaledDeltaTime;
            if(hudTime>=.2f) { hudTime=0; ui.UpdateHud(Match,1/Mathf.Max(.001f,Time.smoothDeltaTime),measuredMs); }
            if(Debug.isDebugBuild&&Match.Elapsed>=nextAILog)
            {
                nextAILog=Match.Elapsed+10;
                Debug.Log("BALL_AI tick="+Match.Tick+" splits="+Match.AISplitActions+" support_feeds="+Match.AISupportFeeds);
            }
        }
        private void OnApplicationFocus(bool focused)
        {
            applicationFocused = focused;
            if (!focused) androidNetworkLatency.SetActive(false);
            if(!focused && Match!=null && Match.Phase==MatchPhase.Playing) TogglePause();
            if(!focused) ClearNetworkInput();
            else
            {
                input.Clear();
                if(!applicationPaused&&networkReconnectOnResume&&Route==AppRoute.Gameplay&&activeRoom!=null&&!reconnecting)
                { networkReconnectOnResume=false; ReconnectNetworkRoom(); }
            }
        }
        private void OnApplicationPause(bool paused)
        {
            applicationPaused=paused;
            if (paused) androidNetworkLatency.SetActive(false);
            if(paused) SuspendNetworkConnection();
            else
            {
                networkHeartbeat=0; nextPresence=0;
                if(networkReconnectOnResume&&Route==AppRoute.Gameplay&&activeRoom!=null&&!reconnecting)
                { networkReconnectOnResume=false; ReconnectNetworkRoom(); }
            }
            if(paused&&Match!=null&&Match.Phase==MatchPhase.Playing) TogglePause();
        }
        private void SuspendNetworkConnection()
        {
            ClearNetworkInput();
            if(Route!=AppRoute.Gameplay||activeRoom==null) return;
            networkSuspendVersion++;
            if(networkSpectator&&roomConnection!=null&&roomConnection.Scene.Ready) reconnectObservedTarget=roomConnection.Scene.ObservedSlot;
            networkReconnectOnResume=true;
            roomConnection?.Dispose(); roomConnection=null;
            if(Debug.isDebugBuild) Debug.Log("BALL_NETWORK_SUSPENDED version="+networkSuspendVersion);
        }
        private void ReleaseMatch()
        { androidNetworkLatency.SetActive(false); input.Clear(); networkPrediction.Reset(); desiredWatchTarget=-1; networkReconnectOnResume=false; reconnectObservedTarget=-1; roomConnection?.Dispose(); roomConnection=null; PlayerIdentity.SetNetworkNames(null); if(worldRenderer!=null) worldRenderer.Dispose(); worldRenderer=null; Match=null; clock.Reset(); }
        private void OnDestroy() { ReleaseMatch(); roomConnection?.Dispose(); business?.Dispose(); networkLifetime?.Cancel(); if(ui!=null) ui.Dispose(); }
    }
}
