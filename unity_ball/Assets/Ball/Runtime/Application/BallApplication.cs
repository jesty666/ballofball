using System;
using System.Threading;
using System.Threading.Tasks;
using Ball.Domain;
using Ball.Network;
using UnityEngine;
using UnityEngine.Events;

namespace Ball.Runtime
{
    public enum AppRoute { Splash, Home, ModeSelect, Gameplay, Result }
    public sealed partial class BallApplication : MonoBehaviour
    {
        public AppRoute Route { get; private set; }
        public MatchSimulation Match { get; private set; }
        public MatchResult LastResult { get; private set; }
        private ScreenUI ui;
        private WorldRenderer worldRenderer;
        private GameplayAudio gameplayAudio;
        private readonly GameInput input = new GameInput();
        private readonly NetworkPrediction networkPrediction = new NetworkPrediction();
        private NetworkPresentation networkPresentation = new NetworkPresentation(true);
        private RoomConnection presentationConnection;
        private bool networkSmoothPresentation = true;
        private bool networkOwnedMovementPrediction = true;
        private bool networkOwnedActionPrediction = true;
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
        private string businessEndpoint="http://127.0.0.1:7080";
        private RoomDto activeRoom;
        private bool networkSpectator;
        private const double NetworkControlLeaseHeartbeatSeconds=1.0;
        private float networkHeartbeat;
        private double lastNetworkCommandSentAt=-1;
        private PlayerCommand lastNetworkCommand;
        private bool hasLastNetworkCommand;
        private string networkError;
        private int networkPageGeneration;
        private bool networkRoomVisible, networkLobbyVisible, networkFriendsVisible, networkInvitesVisible,
            networkOperation, roomPollRunning, presenceRunning, reconnecting;
        private bool networkReconnectOnResume;
        private bool networkRelationsAuthPending, networkFriendsReturnHome=true;
        private bool startupSessionChecked, networkPersistenceEnabled=true, restoringSavedSession;
        private string pendingHomeNetworkMode;
        private bool homeProbeRunning;
        private float nextHomeProbe;
        private string networkWatchAccountId;
        private uint networkSuspendVersion;
        private float nextRoomPoll, nextLobbyPoll, nextSocialPoll, nextPresence, sceneArrivedAt, interpolationSpan=MatchConfig.Step;
        private uint displayedState, displayedTick, displayedBaseline, displayedSubscription;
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
        internal void SetProfileSmoothPresentation(bool enabled) { networkSmoothPresentation = enabled; }
        internal void SetProfileOwnedMovementPrediction(bool enabled) { networkOwnedMovementPrediction = enabled; }
        internal void SetProfileOwnedActionPrediction(bool enabled) { networkOwnedActionPrediction = enabled; }
        internal double ProfilePresentationDelayMillis { get { return networkSmoothPresentation ? networkPresentation.BufferDelaySeconds*1000 : interpolationSpan*1000; } }
        internal bool ProfileOwnedPredictionActive { get { return networkPrediction.Owned.Active; } }
        internal bool ProfileOwnedActionPredictionActive { get { return networkPrediction.Owned.ActionPredictionActive; } }
        internal long ProfileClaimedActionVisuals { get { return networkPrediction.Owned.ClaimedActionVisuals; } }
        internal double ProfileOwnLeadMillis { get { return networkSmoothPresentation ?
            (networkPrediction.Owned.Active ? networkPrediction.Owned.LeadSeconds : networkPresentation.OwnLeadSeconds)*1000 : networkPrediction.Age*1000; } }
        internal uint ProfileBodyPresentationEpoch(int bodyIndex) { return !networkSmoothPresentation ? 0 :
            networkPrediction.Owned.ControlsSlot(bodyIndex) ? networkPrediction.Owned.PresentationEpoch : networkPresentation.BodyEpoch(bodyIndex); }
        internal bool TryProfileBodyPositionByIndex(int index,out V2 position)
        { position=new V2(); return worldRenderer!=null&&worldRenderer.TryGetBodyPosition(index,out position); }
        internal bool TryProfileBodyVisual(int index,out NetworkPresentation.BodyPresentationSample sample,out float radius)
        { sample=new NetworkPresentation.BodyPresentationSample(); radius=0; return worldRenderer!=null&&worldRenderer.TryGetBodyVisual(index,out sample,out radius); }
        internal double ProfileBodyRenderTime(int owner)
        { return !networkSmoothPresentation?-1:owner==roomConnection.Scene.ControlledSlot?
            (networkPrediction.Owned.Active?networkPrediction.Owned.RenderServerTimeSeconds:networkPresentation.OwnedRenderServerTimeSeconds):networkPresentation.RenderServerTimeSeconds; }
        internal bool TryProfileFeedVisual(int index,out int life,out V2 position)
        { position=new V2(); life=0; return worldRenderer!=null&&worldRenderer.TryGetFeedPosition(index,out life,out position); }
        internal bool TryProfileBodyPosition(int owner, out Body body, out V2 position)
        {
            body = new Body(); position = new V2();
            if (roomConnection == null || worldRenderer == null || !roomConnection.Scene.Ready) return false;
            int chosen=-1;
            for(int i=0;i<roomConnection.Scene.Bodies.Length;i++) {
                var candidate=roomConnection.Scene.Bodies[i];
                if(candidate.Active && candidate.Owner==owner && (chosen<0 || candidate.Mass>body.Mass)) { chosen=i; body=candidate; }
            }
            NetworkPresentation.BodyPresentationSample visual; float radius;
            if(chosen<0||!worldRenderer.TryGetBodyVisual(chosen,out visual,out radius)||visual.LifeGeneration!=body.Generation) return false;
            position=visual.Position; return true;
        }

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
                roomConnection=connection; nextRoomSocialPoll=0; networkPrediction.Reset(); BindNetworkPresentation(connection); PlayerIdentity.SetNetworkNames(connection.Scene.Names);
                Route=AppRoute.Gameplay; networkSpectator=false; clock.Reset(); ResetNetworkCommandCadence(); hudTime=0;
                displayedState=displayedTick=displayedBaseline=displayedSubscription=0;
                ui.NetworkGameplay(input,PrepareNetworkSettings,ShowHome,false,null);
                ui.UpdateHud(connection.Scene,1/Mathf.Max(.001f,Time.smoothDeltaTime));
                worldRenderer=new WorldRenderer(); worldRenderer.CullFood=!fullFood;
            } catch { connection?.Dispose(); throw; }
        }
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        { if(FindObjectOfType<BallApplication>()==null) new GameObject("BallApplication").AddComponent<BallApplication>(); }
        private void Awake()
        {
            input.SplitAvailable=HasControlledBall;
            businessEndpoint=DevelopmentServer.Endpoint;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Android can keep a visible multi-window player updating while it
            // has no input focus. Real background still triggers OnApplicationPause
            // and uses the bounded maintenance service.
            Application.runInBackground=true;
#endif
            AppearanceSettings.ApplyFrameRate();
            QualitySettings.antiAliasing=AppearanceSettings.AntiAliasing;
            QualitySettings.globalTextureMipmapLimit=0;
            Input.multiTouchEnabled=true;
            Screen.orientation=ScreenOrientation.LandscapeLeft;
            Screen.autorotateToPortrait=false; Screen.autorotateToPortraitUpsideDown=false;
            Screen.autorotateToLandscapeLeft=true; Screen.autorotateToLandscapeRight=true;
            ui=new ScreenUI(); gameplayAudio=new GameplayAudio();matchVoice=new MatchVoice(ui);matchChat=new MatchChat(ui);ui.BindSpectatorChat(matchChat.Send);ui.BindMatchVoice(matchVoice.Click); Route=AppRoute.Splash; ui.Splash();
            gameObject.AddComponent<AppUpdateController>().Configure(ui,()=>Route==AppRoute.Home&&ui.HomeVisible&&!ui.HasModal&&
                !networkOperation&&!restoringSavedSession&&pendingHomeNetworkMode==null&&!applicationPaused&&applicationFocused);
            if(Debug.isDebugBuild)
            {
                var arguments=Environment.GetCommandLineArgs();
                networkPersistenceEnabled=Array.IndexOf(arguments,"-ballNetworkSmoke")<0&&Array.IndexOf(arguments,"-ballBackgroundSmoke")<0&&Array.IndexOf(arguments,"-ballFinalResultSmoke")<0&&Array.IndexOf(arguments,"-ballFrameRateSmoke")<0&&
                    Array.IndexOf(arguments,"--home-layout-smoke")<0&&Array.IndexOf(arguments,"--app-update-smoke")<0&&Array.IndexOf(arguments,"--relations-layout-smoke")<0&&Array.IndexOf(arguments,"-ballSettingsSmoke")<0&&
                    Array.IndexOf(arguments,"-ballNetworkProfile")<0&&Array.IndexOf(arguments,"-ballSessionSmoke")<0&&
                    Array.IndexOf(arguments,"-ballBusinessRecoverySmoke")<0&&Array.IndexOf(arguments,"-ballCommunityReconnectSmoke")<0&&Array.IndexOf(arguments,"-ballTeamThemeSmoke")<0&&Array.IndexOf(arguments,"-ballGameplayAudioSmoke")<0&&Array.IndexOf(arguments,"-ballSporeHouseSmoke")<0&&Array.IndexOf(arguments,"-ballSporeResourceSmoke")<0&&Array.IndexOf(arguments,"-ballGameplayDisplaySmoke")<0&&Array.IndexOf(arguments,"-ballTrainingCampSmoke")<0;
                benchmark=Array.IndexOf(arguments,"-ballBenchmark")>=0;
                fullFood=Array.IndexOf(arguments,"-ballFullFood")>=0;
                if(benchmark) Application.runInBackground=true;
            }
            if(Debug.isDebugBuild && Application.platform==RuntimePlatform.Android)
            {
                using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                using(var intent=activity.Call<AndroidJavaObject>("getIntent"))
                {
                    benchmark=intent.Call<bool>("getBooleanExtra","ballBenchmark",false); fullFood=intent.Call<bool>("getBooleanExtra","ballFullFood",false);
                    networkPersistenceEnabled=!intent.Call<bool>("getBooleanExtra","ballBackgroundSmoke",false)&&!intent.Call<bool>("getBooleanExtra","ballNetworkSmoke",false)&&!intent.Call<bool>("getBooleanExtra","ballFrameRateSmoke",false)&&
                        !intent.Call<bool>("getBooleanExtra","ballNetworkProfile",false)&&!intent.Call<bool>("getBooleanExtra","ballSessionSmoke",false);
                }
            }
            ConfigurePersistedServerEndpoint();
        }

        private async Task<RoomConnection> ConnectTicketAsync(TicketDto ticket, CancellationToken cancellation)
        {
            int generation = networkPageGeneration;
            var client = business;
            string roomId = ticket.roomId, role = ticket.role, watchAccountId = ticket.watchAccountId;
            return await RoomConnector.ConnectAsync(ToConnectionTicket(ticket), async token =>
            {
                if (!NetworkCurrent(generation) || client != business) throw new OperationCanceledException();
                if (client == null) throw new BusinessException("fallback_ticket_unavailable");
                var replacement = await client.Ticket(roomId, role, watchAccountId, token);
                if (!NetworkCurrent(generation) || client != business) throw new OperationCanceledException();
                return ToConnectionTicket(replacement);
            }, udp => new RoomConnection {
                UdpTrafficClass = udp ? networkUdpTrafficClass : 0,
                CompactDeltas = networkCompactDeltas,
                OwnedPrediction = networkOwnedMovementPrediction,
                ActionBirths = networkOwnedMovementPrediction && networkOwnedActionPrediction,
                TimedDatagrams = udp && networkTimedDatagrams,
                GapReports = udp && networkGapReports
            }, cancellation);
        }
        private static RoomConnectionTicket ToConnectionTicket(TicketDto ticket)
        { return new RoomConnectionTicket { Endpoint=ticket.endpoint, UdpEndpoint=ticket.udpEndpoint,
            Ticket=ticket.ticket, RoomId=ticket.roomId, RoomGeneration=ticket.roomGeneration }; }
        private static double NetworkNowSeconds { get { return System.Diagnostics.Stopwatch.GetTimestamp()/(double)System.Diagnostics.Stopwatch.Frequency; } }
        private bool HasControlledBall()
        {
            Body[] bodies;
            int owner;
            if(roomConnection!=null)
            {
                if(!roomConnection.Scene.Ready)return false;
                bodies=roomConnection.Scene.Bodies;owner=roomConnection.Scene.ControlledSlot;
            }
            else
            {
                bodies=Match==null?null:Match.Bodies;owner=0;
            }
            if(bodies==null||owner<0)return false;
            for(int i=0;i<bodies.Length;i++)
                if(bodies[i].Active&&bodies[i].Owner==owner)return true;
            return false;
        }
        private void BindNetworkPresentation(RoomConnection connection)
        {
            input.SplitAvailable=HasControlledBall;
            bool changed=!ReferenceEquals(presentationConnection,connection);
            if(presentationConnection!=null)
            {
                presentationConnection.SceneCommitted-=CaptureNetworkScene;
                presentationConnection.ControlSubmitted-=CapturePredictionControl;
                presentationConnection.SplitSubmitted-=CapturePredictionSplit;
                presentationConnection.InputProcessed-=CaptureFeedClickResult;
            }
            input.FeedClicksEnabled=connection==null||connection.FeedClicksEnabled;
            if(changed)input.BeginFeedClickSession();
            input.UseSubmittedSteeringForSplits=connection!=null&&connection.IndependentControlsEnabled;
            input.NativeSteeringEnabled=connection==null||connection.NativeSteeringEnabled;
            if(changed)input.SetSubmittedSteering(new PlayerCommand());
            presentationConnection=connection; networkPresentation.Reset(); networkPrediction.Owned.Reset();
            input.FastHeldFeed=connection==null||connection.HeldFeed80Enabled;
            networkPrediction.Owned.HeldFeed80=connection!=null&&connection.HeldFeed80Enabled;
            if(connection==null) return;
            connection.SceneCommitted+=CaptureNetworkScene;
            connection.ControlSubmitted+=CapturePredictionControl;
            connection.SplitSubmitted+=CapturePredictionSplit;
            connection.InputProcessed+=CaptureFeedClickResult;
            if(connection.Scene.Ready) CaptureNetworkScene(connection.Scene,
                connection.LastSceneArrivalSeconds>0 ? connection.LastSceneArrivalSeconds : NetworkNowSeconds);
        }
        private void CaptureFeedClickResult(Ball.Network.V1.InputResult result)
        {if(result.FeedClickBorn&&Route==AppRoute.Gameplay&&!applicationPaused&&applicationFocused)gameplayAudio.ConfirmFeedClick();}
        private void CapturePredictionControl(Ball.Network.V1.ControlFrame control)
        {
            if(!NativeInputCodec.TryDecodeControl(control,out PlayerCommand command))return;
            input.SetSubmittedSteering(command);
            networkPrediction.Owned.Submit(control, NetworkNowSeconds);
        }
        private void CapturePredictionSplit(Ball.Network.V1.SplitFrame split)
        { networkPrediction.Owned.Submit(split, NetworkNowSeconds); }
        private void CaptureNetworkScene(ReplicatedScene scene, double arrivedAt)
        {
            if(roomConnection!=null&&ReferenceEquals(scene,roomConnection.Scene)) gameplayAudio?.ObserveNetwork(scene);
            if(networkSmoothPresentation && roomConnection!=null && ReferenceEquals(scene,roomConnection.Scene))
            {
                bool ordinary2D=!AppearanceSettings.ThreeDimensional;
                if(networkPresentation.UseLatestOrdinary2D!=ordinary2D)
                    networkPresentation=new NetworkPresentation(ordinary2D);
                networkPresentation.Capture(scene,arrivedAt);
                worldRenderer?.CaptureNetworkBodyVisuals(scene,networkPresentation,Time.time);
                networkPrediction.Owned.Capture(scene,arrivedAt,roomConnection.HasRoundTripSample ? roomConnection.RoundTripMillis/1000.0 : 0);
            }
        }
        public void ShowHome()
        {
            networkRelationsAuthPending=false;
            spectatingAuthPending=false;
            networkTeamFlow=false;
            pendingHomeNetworkMode=null;
            NewNetworkPage(); ReleaseMatch(); Route=AppRoute.Home;
            ui.Home(ShowModes,()=> { if(business!=null&&business.LoggedIn) RestoreNetworkSession(); else ShowNetworkAuth(false); },
                mode=>StartMatch(new MatchConfig(mode,duration:mode==GameMode.Practice?900:720,players:mode==GameMode.Teams?TeamRules.TeamCount*TeamRules.MaxMembersPerTeam:MatchConfig.MaxFreePlayers,playerStartMass:Debug.isDebugBuild?1000:100,interactions:InteractionSchedule.MainPerBallV1,decay:DecayPolicy.SporeFloor30,virusCapacity:VirusCapacityPolicy.ExpandBlocks64V1)),ShowNetworkFriends,
                business!=null&&business.LoggedIn ? business.Session.account.username : null,
                ()=> { if(business!=null&&business.LoggedIn) ShowOwnNetworkProfile(); else ShowNetworkAuth(false); },
                ()=>StartHomeNetworkMatch(GameMode.Free),StartHomeNetworkMatch,ShowNetworkFans,StartTrainingCamp);
            ui.BindHomeRankings(OpenNetworkRankings);
            ui.BindHomeSpectating(OpenNetworkSpectating);
            ui.BindHomeSpores(OpenSporeHouse);ui.BindHomeWallet(OpenStarBeanWallet);RefreshEquippedSpore();
            ApplyHomeCommunity();
            nextHomeProbe=0;
            if(restoringSavedSession) ui.HomeNetworkStatus("正在自动登录…");
        }

        private void StartHomeNetworkMatch(GameMode mode)
        {
            if(restoringSavedSession) { ui.HomeNetworkStatus("正在恢复账号，请稍候…"); return; }
            pendingHomeNetworkMode=mode==GameMode.Teams?"teams":"free";
            if(business!=null&&business.LoggedIn) RestoreNetworkSession();
            else ShowNetworkAuth(false);
        }

        private async void RestoreSavedLogin()
        {
            ShowHome();
            if(!networkPersistenceEnabled) return;
            int generation=networkPageGeneration;
            restoringSavedSession=true; ui.HomeNetworkStatus("正在自动登录…");
            BusinessClient client=null;
            try
            {
                client=new BusinessClient(this,businessEndpoint,ApplicationSessionStore());
                business?.Dispose(); business=client;
                networkLifetime?.Cancel(); networkLifetime=new CancellationTokenSource();
                bool restored=await client.RestoreSavedSession(networkLifetime.Token);
                restoringSavedSession=false;
                if(client!=business||!NetworkCurrent(generation)) return;
                if(restored) { ShowHome(); await OfferUnfinishedNetworkMatch(client); }
                else { ui.HomeNetworkStatus(endpointStartupNotice ?? "登录一次后，下次自动登录"); }
            }
            catch(OperationCanceledException) { restoringSavedSession=false; }
            catch(Exception)
            {
                restoringSavedSession=false;
                if(client==business&&NetworkCurrent(generation)) ui.HomeNetworkStatus("暂时无法自动登录，可在账号中重试");
            }
        }

        private int NewNetworkPage()
        { networkRoomVisible=false; networkLobbyVisible=false; networkFriendsVisible=false; networkInvitesVisible=false; networkPartyVisible=false; networkPartyInvitesVisible=false; networkRankingsVisible=false; networkSpectatingVisible=false; networkOperation=false; return ++networkPageGeneration; }
        private bool NetworkCurrent(int generation)
        { return generation==networkPageGeneration && this!=null; }

        public void ShowNetworkAuth(bool register)
        {
            NewNetworkPage(); ReleaseMatch(); Route=AppRoute.Home;
            ui.NetworkAuth(businessEndpoint,register,(next)=>ShowNetworkAuth(next),
                (endpoint,username,nickname,password)=>SubmitNetworkAuth(register,endpoint,username,nickname,password),CancelNetworkAuth);
        }
        private void CancelNetworkAuth()
        {
            pendingHomeNetworkMode=null;
            if(networkRelationsAuthPending) { networkRelationsAuthPending=false; OpenNetworkFriends(); }
            else ShowHome();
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
            if(register&&string.IsNullOrWhiteSpace(nickname))
            {
                // Account names allow32 ASCII characters, while the server's
                // display nickname permits24. Keep the full login name.
                nickname=username.Trim();
                if(nickname.Length>24) nickname=nickname.Substring(0,24);
            }
            int generation=networkPageGeneration; networkOperation=true;
            try
            {
                networkError=null; ui.NetworkBusy(true,"正在连接服务器…");
                business?.Dispose(); business=new BusinessClient(this,endpoint,ApplicationSessionStore());
                bool endpointChanged=businessEndpoint!=business.Endpoint;
                businessEndpoint=business.Endpoint;
                if(endpointChanged) { nextHomeProbe=0; ui.ResetHomeServerProbe(); }
                networkLifetime?.Cancel(); networkLifetime=new CancellationTokenSource();
                if(register) await business.Register(username,nickname,password,networkLifetime.Token);
                else await business.Login(username,password,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                SaveNetworkLoginPreferences(username);
                RestoreNetworkSession();
            }
            catch(Exception error)
            {
                if(!NetworkCurrent(generation)) return;
                networkError=error.Message; networkOperation=false;
                if(register&&error is BusinessException registerError&&registerError.Message=="username_taken")
                {
                    if(CanPersistNetworkPreferences) { PlayerPrefs.SetString("network.username",username.Trim()); PlayerPrefs.Save(); }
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
            var client=business;
            try
            {
                var me=await client.Me(networkLifetime.Token);
                if(!NetworkCurrent(generation)||business!=client) return;
                string requestedMode=pendingHomeNetworkMode; pendingHomeNetworkMode=null;
                bool showRelations=networkRelationsAuthPending; networkRelationsAuthPending=false;
                bool showSpectating=spectatingAuthPending;spectatingAuthPending=false;
                networkTeamFlow=(me.room!=null&&me.room.matched&&me.party!=null)||(me.match!=null&&!string.IsNullOrEmpty(me.match.partyId));
                if(me.room!=null&&!string.IsNullOrEmpty(me.room.id)) { activeRoom=me.room; ShowNetworkRoom(); }
                else if(me.match!=null&&!string.IsNullOrEmpty(me.match.id)&&(me.match.state=="queued"||me.match.state=="assigning"||me.match.state=="assigned")) await FollowNetworkMatch(me.match);
                else if(showRelations) OpenNetworkFriends();
                else if(showSpectating) ShowNetworkSpectating();
                else if(requestedMode=="teams") ShowNetworkTeamEntry();
                else if(requestedMode!=null) StartNetworkMatch("free");
                else ShowNetworkLobby(false);
            }
            catch(Exception error)
            {
                if(!NetworkCurrent(generation)||business!=client) return;
                if(error is BusinessException authError&&authError.Status==401) { ShowNetworkAuth(false); ui.NetworkMessage("请重新登录"); }
                else ui.NetworkStateRetry("暂时无法读取服务器状态，请稍后重新确认。",RestoreNetworkSession,ShowHome);
            }
        }

        private async Task<bool> RecoverNetworkMutation(Exception error,int generation)
        {
            if(!NetworkCurrent(generation)) return true;
            if(error is BusinessException authError&&authError.Status==401)
            { ShowNetworkAuth(false); ui.NetworkMessage("会话已失效，请重新登录"); return true; }
            if(!BusinessMutationGuard.NeedsReconciliationFor(error)&&!business.NeedsMutationReconciliation) return false;
            // The original mutation is never repeated. Page changes also stop
            // background room/match polling from racing this account-state read.
            pendingHomeNetworkMode=null;
            await ReadNetworkMutationState();
            return true;
        }
        private async void RetryNetworkMutationState() { await ReadNetworkMutationState(); }
        private async Task ReadNetworkMutationState()
        {
            int generation=NewNetworkPage(); var client=business; networkOperation=true;
            ui.NetworkNotice("确认服务器状态","正在确认刚才的操作结果…",ShowHome);
            try
            {
                var me=await client.Me(networkLifetime.Token);
                if(!NetworkCurrent(generation)||business!=client) return;
                networkOperation=false; networkError=null;
                activeRoom=me.room; matchingId=null;
                if(me.room!=null&&!string.IsNullOrEmpty(me.room.id)) ShowNetworkRoom();
                else if(me.match!=null&&!string.IsNullOrEmpty(me.match.id)&&
                    (me.match.state=="queued"||me.match.state=="assigning"||me.match.state=="assigned")) await FollowNetworkMatch(me.match);
                else if(me.party!=null) ShowNetworkTeamEntry();
                else { ShowNetworkLobby(false); ui.NetworkMessage("已读取当前状态：你目前没有进行中的房间或匹配。"); }
            }
            catch(Exception failure)
            {
                if(!NetworkCurrent(generation)||business!=client) return;
                networkOperation=false;
                if(failure is BusinessException authError&&authError.Status==401) { ShowNetworkAuth(false); ui.NetworkMessage("请重新登录"); }
                else ui.NetworkStateRetry("服务器暂时没有响应，刚才的操作结果仍待确认。",RetryNetworkMutationState,ShowHome);
            }
        }

        private void ShowNetworkLobby(bool onlineTab)
        {
            if(business==null||!business.LoggedIn) { ShowNetworkAuth(false); return; }
            NewNetworkPage(); ReleaseMatch(); Route=AppRoute.Home; networkLobbyVisible=true; networkLobbyOnline=onlineTab; networkOffset=0;
            nextLobbyPoll=Time.realtimeSinceStartup+5;
            ui.NetworkLobby(business.Session.account,onlineTab,tab=>ShowNetworkLobby(tab),
                ShowNetworkCreate,()=>RefreshNetworkLobby(false),LogoutNetwork,ShowHome);
            RefreshNetworkLobby();
        }

        private bool networkTeamFlow;
        private void ShowNetworkTeamEntry() { OpenNetworkParty(); }
        private void BackFromNetworkInvites()
        { if(networkTeamFlow) ShowNetworkTeamEntry(); else ShowNetworkLobby(false); }

        private async void RefreshNetworkLobby(bool quiet=false)
        {
            if(business==null||!business.LoggedIn) return;
            if(networkOperation) return;
            int generation=networkPageGeneration; networkOperation=true;
            try
            {
                if(!quiet) ui.NetworkBusy(true,"刷新联机大厅…");
                if(networkLobbyOnline) { var online=await business.Online(networkOffset,"",networkLifetime.Token); if(!NetworkCurrent(generation)) return; ui.NetworkOnline(online,networkOffset,offset=>{networkOffset=offset;RefreshNetworkLobby();},WatchOnlinePlayer,ShowOnlinePlayerProfile); }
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
        { networkFriendsReturnHome=true; OpenNetworkFriends(); }
        private void BackFromNetworkFriends()
        { if(networkFriendsReturnHome) ShowHome(); else ShowNetworkLobby(false); }
        private void BeginRelationsAuth()
        { networkRelationsAuthPending=true; ShowNetworkAuth(false); }
        private void OpenNetworkFriends() { OpenSocialRelations(networkSocialTab); }
        private void ShowNetworkInvites()
        {
            if(business==null||!business.LoggedIn) { ShowNetworkAuth(false); return; }
            NewNetworkPage(); ReleaseMatch(); Route=AppRoute.Home; networkInvitesVisible=true; nextSocialPoll=Time.realtimeSinceStartup+5;
            ui.NetworkInvites(null,business.Session.account.id,AcceptNetworkInvite,RejectNetworkInvite,RefreshNetworkInvites,BackFromNetworkInvites);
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
                ui.NetworkInvites(invites,business.Session.account.id,AcceptNetworkInvite,RejectNetworkInvite,RefreshNetworkInvites,BackFromNetworkInvites);
                networkOperation=false; if(!quiet) ui.NetworkBusy(false); nextSocialPoll=Time.realtimeSinceStartup+5;
            }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; if(!quiet) ui.NetworkBusy(false,"邀请读取失败："+error.Message); else nextSocialPoll=Time.realtimeSinceStartup+5; } }
        }
        private void ShowNetworkInviteFriends() { OpenPartyCandidateDrawer(true); }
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
                ui.NetworkBusy(true,"加入队伍…"); var accepted=await business.AcceptRoomInvite(invite.id,PlayerIdentity.PlayerName,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return; activeRoom=accepted.room; networkOperation=false; ShowNetworkRoom();
            }
            catch(Exception error) { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"接受邀请失败："+error.Message); } }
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
        private void RefreshNetworkFriends(bool quiet) { RefreshSocialRelations(); }
        private async void AddNetworkFriend(string username)
        {
            if(business==null||!business.LoggedIn) { BeginRelationsAuth(); return; }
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
            try { ui.NetworkBusy(true,"删除好友…"); await business.RemoveFriend(friend.accountId,networkLifetime.Token); if(NetworkCurrent(generation)) { networkOperation=false; OpenNetworkFriends(); } }
            catch(Exception error) { if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"删除失败："+error.Message); } }
        }
        private void ShowNetworkFriendDetail(FriendDto friend)
        { if(friend!=null) OpenNetworkProfile(friend.accountId,OpenNetworkFriends); }
        private async void JoinNetworkFriend(FriendDto friend)
        {
            if(string.IsNullOrEmpty(friend.roomId)) { ui.NetworkMessage("好友当前没有可加入的房间"); return; }
            int generation=NewNetworkPage();
            try
            {
                var room=await business.Room(friend.roomId,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                if(room.state!="waiting") { JoinSelectedGame(friend.accountId); return; }
                activeRoom=room; JoinNetworkRoom(room);
            }
            catch(Exception error) { if(NetworkCurrent(generation)) ui.NetworkMessage("加入好友房间失败："+error.Message); }
        }
        private void WatchNetworkFriend(FriendDto friend)
        { if(friend!=null)WatchSelectedGame(friend.accountId); }
        private void ShowNetworkCreate() { NewNetworkPage(); ui.NetworkCreate(CreateNetworkRoom,()=>ShowNetworkLobby(false)); }
        private async void CreateNetworkRoom(string mode,string name,bool spectators)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { ui.NetworkBusy(true,"正在创建房间…"); var room=await business.Create(mode,name,spectators,PlayerIdentity.PlayerName,networkLifetime.Token); if(!NetworkCurrent(generation)) return; activeRoom=room; ShowNetworkRoom(); }
            catch(Exception error) { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"创建失败："+error.Message); } }
        }
        private async void JoinNetworkRoom(RoomDto room)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            int team=0;
            if(room.mode=="teams") for(int candidate=1;candidate<=TeamRules.TeamCount;candidate++)
                if(Array.FindAll(room.members??new RoomMemberDto[0],member=>member.team==candidate).Length<TeamRules.MaxMembersPerTeam) { team=candidate; break; }
            try { ui.NetworkBusy(true,"正在加入房间…"); var joined=await business.Join(room.id,team,PlayerIdentity.PlayerName,networkLifetime.Token); if(!NetworkCurrent(generation)) return; activeRoom=joined; ShowNetworkRoom(); }
            catch(Exception error) { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"加入失败："+error.Message); } }
        }
        private async void StartNetworkMatch(string mode)
        {
            if(mode=="teams") { StartHomeNetworkMatch(GameMode.Teams); return; }
            if(networkOperation) return; int generation=NewNetworkPage(); networkOperation=true;
            try
            {
                ui.NetworkMatching(null,()=>{});
                var attempt=await business.Match(mode,PlayerIdentity.PlayerName,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return;
                await FollowNetworkMatch(attempt);
            }
            catch(Exception error) { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) { ShowNetworkLobby(false); ui.NetworkMessage("匹配失败："+error.Message); } }
        }
        private async Task FollowNetworkMatch(MatchDto attempt)
        {
            int generation=NewNetworkPage(); matchingId=attempt.id; cancellingMatch=false;
            ui.NetworkMatching(attempt,!string.IsNullOrEmpty(attempt.partyId)&&attempt.accountId!=business.Session.account.id?(UnityEngine.Events.UnityAction)null:CancelNetworkMatch);
            networkTeamFlow=!string.IsNullOrEmpty(attempt.partyId);
            try
            {
                while(NetworkCurrent(generation))
                {
                    ui.UpdateNetworkMatching(attempt);
                    if(cancellingMatch) { await Task.Delay(50,networkLifetime.Token); continue; }
                    if(attempt.state=="assigned"&&!string.IsNullOrEmpty(attempt.roomId))
                    {
                        var room=await business.Room(attempt.roomId,networkLifetime.Token);
                        if(!NetworkCurrent(generation)) return;
                        activeRoom=room; matchingId=null; await EnterNetworkRoom(false); return;
                    }
                    if(attempt.state=="cancelled"||attempt.state=="expired")
                    { matchingId=null; if(networkTeamFlow) ShowNetworkTeamEntry(); else ShowNetworkLobby(false); ui.NetworkMessage(attempt.state=="cancelled"?"已取消匹配":"匹配超时"); return; }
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
            catch(Exception error) { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) ui.NetworkMessage("取消失败："+error.Message); }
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
            catch(Exception error)
            {
                if(!NetworkCurrent(generation)) return;
                if(error is BusinessException authError&&authError.Status==401) { ShowNetworkAuth(false); ui.NetworkMessage("请重新登录"); }
                else ui.NetworkStateRetry("暂时无法刷新房间，请重新确认服务器状态。",RetryNetworkMutationState,ShowHome);
            }
        }
        private async void SetNetworkReady(bool ready,int team)
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try { ui.NetworkBusy(true); var room=await business.Ready(activeRoom.id,ready,team,networkLifetime.Token); if(!NetworkCurrent(generation)) return; activeRoom=room; ShowNetworkRoom(); }
            catch(Exception error) { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"准备失败："+error.Message); } }
        }
        private async void StartNetworkRoom()
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            try
            {
                ui.NetworkBusy(true,"正在创建对局…"); var room=await business.Start(activeRoom.id,networkLifetime.Token);
                if(!NetworkCurrent(generation)) return; activeRoom=room; if(room.state=="running") await EnterNetworkRoom(false); else ShowNetworkRoom();
            }
            catch(Exception error) { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"开局失败："+error.Message); } }
        }
        private async void LeaveNetworkRoom()
        {
            if(networkOperation) return; int generation=networkPageGeneration; networkOperation=true;
            var room=activeRoom;
            try
            {
                ui.NetworkBusy(true,"正在退出房间…");
                if(room!=null)
                    try { await business.Leave(room.id,networkLifetime.Token); }
                    catch(BusinessException error) when(error.Message=="room_not_found"&&(error.Status==404||error.Status==410))
                    { /* Expired/collected room: the requested departure is already complete. */ }
                if(!NetworkCurrent(generation)) return;
                bool partyReturn=networkTeamFlow&&room!=null&&room.matched;
                activeRoom=null;if(partyReturn)ShowNetworkTeamEntry();else ShowNetworkLobby(false);
            }
            catch(Exception error) { if(await RecoverNetworkMutation(error,generation)) return; if(NetworkCurrent(generation)) { networkOperation=false; ui.NetworkBusy(false,"退出房间失败："+error.Message); } }
        }
        private Task EnterNetworkRoom(bool spectator) => EnterNetworkRoomForTarget(spectator,null);
        private async Task EnterNetworkRoomForTarget(bool spectator,string targetAccountId)
        {
            if(activeRoom==null) throw new BusinessException("room_missing");
            int generation=NewNetworkPage();
            // Retire the previous spectator transport before changing roles;
            // a ticket request can span several rendered frames.
            ReleaseMatch();
            networkSpectator=spectator;
            if(spectator&&!string.IsNullOrEmpty(targetAccountId))networkWatchAccountId=targetAccountId;
            if(!spectator)networkWatchAccountId=null;
            ui.NetworkNotice(spectator?"进入观战":"进入对局","正在同步场景…",LeaveNetworkGameplay);
            RoomConnection connection=null;
            try
            {
                var ticket=await business.Ticket(activeRoom.id,spectator?"watch":"player",spectator?networkWatchAccountId:null,networkLifetime.Token);
                if(!NetworkCurrent(generation)) { connection?.Dispose(); return; }
                if(spectator)networkWatchAccountId=ticket.watchAccountId;
                connection=await ConnectTicketAsync(ticket,networkLifetime.Token);
                double deadline=NetworkRecoveryNow+8;
                while(!connection.Scene.Ready)
                {
                    if(!NetworkCurrent(generation)) { connection.Dispose(); return; }
                    if(applicationPaused) { await Task.Delay(100,networkLifetime.Token); continue; }
                    connection.Pump();
                    if(connection.Failure!=null) throw new BusinessException(connection.Failure);
                    if(NetworkRecoveryNow>=deadline) throw new BusinessException("baseline_timeout");
                    if(!connection.Scene.Ready) await Task.Delay(10,networkLifetime.Token);
                }
                if(!NetworkCurrent(generation)) { connection.Dispose(); return; }
                roomConnection=connection; nextRoomSocialPoll=0; networkPrediction.Reset(); BindNetworkPresentation(connection); connection.ProtocolError+=OnNetworkProtocolError; connection.MatchEnded+=OnNetworkEnded;
                PlayerIdentity.SetNetworkNames(connection.Scene.Names);
                Route=AppRoute.Gameplay; clock.Reset(); ResetNetworkCommandCadence(); hudTime=0;
                displayedState=0; displayedTick=0; displayedBaseline=0; displayedSubscription=0;
                ui.NetworkGameplay(input,PrepareNetworkSettings,LeaveNetworkGameplay,spectator,null,JoinSpectatedGame,spectator&&activeRoom.mode=="free");
                ui.UpdateHud(connection.Scene,1/Mathf.Max(.001f,Time.smoothDeltaTime));
                worldRenderer=new WorldRenderer(); worldRenderer.CullFood=!fullFood;
            }
            catch(Exception error)
            {
                connection?.Dispose();
                if(NetworkCurrent(generation)) ShowNetworkRecoveryFailure(NetworkRecoveryMessage(error));
            }
        }
        private async void WatchNetworkRoom(RoomDto room)
        { networkWatchAccountId=null;activeRoom=room;await EnterNetworkRoom(true); }
        private void WatchOnlinePlayer(OnlinePlayerDto player)
        { if(player!=null)WatchSelectedGame(player.accountId); }
        private void OnNetworkProtocolError(string error)
        {
            networkError=error;
            if(Route==AppRoute.Gameplay)ui.NetworkHudMessage("同步暂时异常，正在恢复…",ScreenUI.NetworkHudSource.Synchronization);
        }
        private void OnNetworkEnded(string reason)
        { if(Route==AppRoute.Gameplay&&reason=="duration") ShowNetworkFinalResult(reason); }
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
        private void PrepareNetworkSettings()
        {
            // Keep steering latched while cancelling actions under the modal.
            input.CancelActions();
        }
        private void ClearNetworkInput()
        { input.Clear(); worldRenderer?.SetMovementIndicator(-1,new V2());networkPrediction.SetCommand(new PlayerCommand()); roomConnection?.Submit(new PlayerCommand()); ResetNetworkCommandCadence(); }
        private void ResetNetworkCommandCadence()
        {
            networkHeartbeat=0;lastNetworkCommandSentAt=-1;
            lastNetworkCommand=default(PlayerCommand);hasLastNetworkCommand=false;
        }
        private static int QuantizeDirection(float value)
        { return Mathf.Clamp(Mathf.RoundToInt(value*32767f),-32767,32767); }
        private static bool SameDirection(V2 a,V2 b)
        { return QuantizeDirection(a.X)==QuantizeDirection(b.X)&&QuantizeDirection(a.Y)==QuantizeDirection(b.Y); }
        private bool NetworkDirectionChanged(PlayerCommand command)
        {
            if(!hasLastNetworkCommand||command.HasNativeSteering!=lastNetworkCommand.HasNativeSteering)return true;
            return (command.HasNativeSteering
                ? command.NativeWay!=lastNetworkCommand.NativeWay||command.NativePower!=lastNetworkCommand.NativePower
                : !SameDirection(command.Direction,lastNetworkCommand.Direction))||
                command.KeepLastDirection!=lastNetworkCommand.KeepLastDirection;
        }
        private void SubmitNetworkCommandIfChanged(PlayerCommand command,bool force=false)
        {
            double now=Time.realtimeSinceStartupAsDouble;
            bool directionChanged=NetworkDirectionChanged(command);
            bool stateChanged=!hasLastNetworkCommand||command.Feed!=lastNetworkCommand.Feed||
                command.CenteredFeed!=lastNetworkCommand.CenteredFeed||
                command.TargetRelativeFeed!=lastNetworkCommand.TargetRelativeFeed||
                command.FastHeldFeed!=lastNetworkCommand.FastHeldFeed||command.SplitRatio!=lastNetworkCommand.SplitRatio;
            bool changed=!hasLastNetworkCommand||directionChanged||stateChanged||command.Split||command.FeedClick;
            bool leaseHeartbeat=lastNetworkCommandSentAt<0||
                now-lastNetworkCommandSentAt>=NetworkControlLeaseHeartbeatSeconds;
            if(!force&&!changed&&!leaseHeartbeat)return;
            networkPrediction.SetCommand(command);
            roomConnection.Submit(command);
            command.Split=false;command.FeedClick=false;
            lastNetworkCommand=command;hasLastNetworkCommand=true;lastNetworkCommandSentAt=now;
        }

        private PlayerCommand WithSubmittedMovement(PlayerCommand command)
        {
            // Action and held-state edges must not send a newer joystick sample
            // before the movement clock admits it.
            command.Direction=lastNetworkCommand.Direction;
            command.KeepLastDirection=lastNetworkCommand.KeepLastDirection;
            command.HasNativeSteering=lastNetworkCommand.HasNativeSteering;
            command.NativeWay=lastNetworkCommand.NativeWay;command.NativePower=lastNetworkCommand.NativePower;
            if(!command.FeedClick)
            {
                command.CenteredFeed=lastNetworkCommand.CenteredFeed;
                command.TargetRelativeFeed=lastNetworkCommand.TargetRelativeFeed;
            }
            return command;
        }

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
            var client=business;int generation=networkPageGeneration;presenceRunning=true;
            try
            {
                await client.Heartbeat(networkLifetime.Token);
                if(client==business&&NetworkCurrent(generation))ui.ClearNetworkHudMessage(ScreenUI.NetworkHudSource.Presence);
            }
            catch(Exception)
            {
                if(client==business&&NetworkCurrent(generation)&&Route==AppRoute.Gameplay&&!reconnecting)
                    ui.NetworkHudMessage("大厅连接暂时波动",ScreenUI.NetworkHudSource.Presence);
            }
            finally { presenceRunning=false; }
        }
        private async void ReconnectNetworkRoom()
        {
            if(reconnecting||activeRoom==null) return;
            reconnecting=true; int generation=networkPageGeneration;
            bool spectator=networkSpectator;
            matchVoice?.Reset();matchChat?.Reset();
            ClearNetworkInput(); roomConnection?.Dispose(); roomConnection=null;
            ui.NetworkHudMessage("连接中断，正在重连…",ScreenUI.NetworkHudSource.Recovery,true);
            double deadline=NetworkRecoveryNow+30;
            try
            {
                while(NetworkCurrent(generation)&&NetworkRecoveryNow<deadline)
                {
                    if(applicationPaused) { await Task.Delay(100,networkLifetime.Token); continue; }
                    RoomConnection replacement=null;
                    try
                    {
                        await Task.Delay(1000,networkLifetime.Token);
                        if(applicationPaused) continue;
                        var ticket=await business.Ticket(activeRoom.id,spectator?"watch":"player",spectator?networkWatchAccountId:null,networkLifetime.Token);
                        if(!NetworkCurrent(generation)) return;
                        replacement=await ConnectTicketAsync(ticket,networkLifetime.Token);
                        double baselineDeadline=NetworkRecoveryNow+8;
                        while(!replacement.Scene.Ready&&!applicationPaused&&NetworkCurrent(generation)&&NetworkRecoveryNow<baselineDeadline)
                        { replacement.Pump(); if(replacement.Failure!=null) throw new BusinessException(replacement.Failure); await Task.Delay(10,networkLifetime.Token); }
                        if(!NetworkCurrent(generation)) return;
                        if(applicationPaused) continue;
                        if(!replacement.Scene.Ready) throw new BusinessException("baseline_timeout");
                        roomConnection=replacement; replacement=null; BindNetworkPresentation(roomConnection);
                        roomConnection.ProtocolError+=OnNetworkProtocolError; roomConnection.MatchEnded+=OnNetworkEnded;
                        input.Clear(); ResetNetworkCommandCadence(); displayedState=0; networkPrediction.Reset(); networkReconnectOnResume=false;
                        ui.ClearNetworkHudMessage(ScreenUI.NetworkHudSource.Presence);
                        ui.ClearNetworkHudMessage(ScreenUI.NetworkHudSource.Synchronization);
                        ui.NetworkHudMessage("连接已恢复",ScreenUI.NetworkHudSource.Recovery); return;
                    }
                    catch(BusinessException error) when(error.Status==404||error.Message=="room_not_running")
                    {
                        if(!NetworkCurrent(generation)) return;
                        // A finished authority can retire the socket before its final
                        // reliable notification arrives. Only a verified board proves
                        // completion; permission failures never stand in for a result.
                        if(await TryRestoreNetworkFinalResult(generation)) return;
                        if(error.Message=="room_not_running")
                        { ui.NetworkHudMessage("正在确认本局结算…",ScreenUI.NetworkHudSource.Recovery,true);continue; }
                        if(NetworkCurrent(generation)) ShowNetworkRecoveryFailure(NetworkRecoveryMessage(error));
                        return;
                    }
                    catch(BusinessException error) when(error.Message=="match_target_unavailable" || error.Message=="watch_target_unavailable")
                    { if(NetworkCurrent(generation))ShowNetworkRecoveryFailure("观战的玩家已离开本局，请返回主页。");return; }
                    catch(BusinessException error) when(error.Status==401||error.Status==403)
                    { if(NetworkCurrent(generation)) ShowNetworkRecoveryFailure(NetworkRecoveryMessage(error)); return; }
                    catch(Exception) { if(NetworkCurrent(generation)) ui.NetworkHudMessage("正在重新连接服务器…",ScreenUI.NetworkHudSource.Recovery,true); }
                    finally { replacement?.Dispose(); }
                }
                if(NetworkCurrent(generation)) ShowNetworkRecoveryFailure("重连暂未成功，可以重试，或返回主页稍后继续上局。");
            }
            finally { reconnecting=false; }
        }
        public void ShowModes()
        { NewNetworkPage(); ReleaseMatch(); Route=AppRoute.ModeSelect; ui.Modes(mode=>StartMatch(new MatchConfig(mode,duration:mode==GameMode.Practice?900:720,players:mode==GameMode.Teams?TeamRules.TeamCount*TeamRules.MaxMembersPerTeam:MatchConfig.MaxFreePlayers,playerStartMass:Debug.isDebugBuild?1000:100,interactions:InteractionSchedule.MainPerBallV1,decay:DecayPolicy.SporeFloor30,virusCapacity:VirusCapacityPolicy.ExpandBlocks64V1)),ShowHome); }
        public void StartMatch(MatchConfig config) {StartLocalMatch(config,false);}
        private void StartLocalMatch(MatchConfig config,bool training)
        {
            NewNetworkPage(); ReleaseMatch();input.BeginFeedClickSession();trainingCamp=training;Match=new MatchSimulation(config); if(Debug.isDebugBuild) Match.DebugTrace=message=>Debug.Log(message); worldRenderer=new WorldRenderer();
            gameplayAudio?.ObserveLocal(Match);
            worldRenderer.CullFood=!fullFood;
            if(Debug.isDebugBuild) Debug.Log("BALL_CONFIG mode="+config.Mode+" players="+config.Players+" teams="+config.TeamCount+" food_culling="+worldRenderer.CullFood+" benchmark="+benchmark);
            Route=AppRoute.Gameplay; clock.Reset(); hudTime=0; nextAILog=10;
            if(trainingCamp)ui.TrainingGameplay(input,TogglePause,ResetTrainingScore,ClearTrainingFragments,AddTrainingBall,ShowHome);
            else ui.Gameplay(input,TogglePause);
            worldRenderer.RenderAtGameTime(Match,1,1,Time.time); ui.UpdateHud(Match,60,0);
        }
        public void StartSceneMatch(GameMode mode, SceneRoster roster)
        {
            if (roster == null) throw new ArgumentNullException("roster");
            StartMatch(new MatchConfig(mode, sceneRoster: roster, interactions:InteractionSchedule.MainPerBallV1,decay:DecayPolicy.SporeFloor30,virusCapacity:VirusCapacityPolicy.ExpandBlocks64V1));
        }
        public void TogglePause()
        {
            if(Match==null||Route!=AppRoute.Gameplay) return;
            if(Match.Phase==MatchPhase.Paused&&ui.HasSettings) return;
            bool paused=Match.Phase!=MatchPhase.Paused; Match.SetPaused(paused); input.Clear(); clock.Reset();
            worldRenderer?.SetMovementIndicator(-1,new V2());
            ui.Pause(paused,TogglePause,()=> { if(trainingCamp){ShowHome();return;}Match.Finish(true);ShowResult(); });
        }
        public void ShowResult()
        {
            if(Match==null||Match.Result==null) return;
            LastResult=Match.Result; ReleaseMatch(); Route=AppRoute.Result; ui.Result(LastResult,ShowHome);
        }
        private void FixedUpdate()
        {
            if(Route!=AppRoute.Gameplay||applicationPaused||networkSpectator||ui==null||
                roomConnection==null||!roomConnection.IsConnected||!roomConnection.Scene.Ready||roomConnection.Failure!=null)return;
            PlayerCommand command=ui.HasSettings?input.SteeringOnlyCommand():input.CurrentCommand();
            if(networkHeartbeat>ControlSettings.JoystickResponseInterval)
            {
                bool submittedAction=false;
                if(!roomConnection.IndependentControlsEnabled&&!ui.HasSettings)
                {
                    PlayerCommand action;
                    while(input.TryConsumeAction(out action))
                    {
                        // Legacy input has one direction for steering and split.
                        // Admit both from this fixed-step sample together.
                        action.Direction=command.Direction;action.KeepLastDirection=command.KeepLastDirection;
                        action.CenteredFeed=command.CenteredFeed;action.TargetRelativeFeed=command.TargetRelativeFeed;
                        action.Feed=command.Feed;action.FastHeldFeed=command.FastHeldFeed;action.SplitRatio=command.SplitRatio;
                        action.HasSplitDirection=false;action.SplitDirection=new V2();
                        SubmitNetworkCommandIfChanged(action);submittedAction=true;
                    }
                }
                if(submittedAction)networkHeartbeat=0;
                else if(NetworkDirectionChanged(command))
                {
                    SubmitNetworkCommandIfChanged(command);
                    networkHeartbeat=0;
                }
            }
            // GameCoreCenter.SendMove checks before advancing; unchanged
            // steering retains credit for the next changed sample.
            networkHeartbeat+=Time.fixedDeltaTime;
        }
        private void Update()
        {
            androidNetworkLatency.SetActive(networkWifiLatencyEnabled && Route == AppRoute.Gameplay &&
                roomConnection != null && roomConnection.IsConnected && !applicationPaused && applicationFocused);
            ui.UpdateSafeArea();
            ui.TickNetworkHudMessage(Time.unscaledDeltaTime);
            ui.TickIngestionBanners(Time.unscaledDeltaTime);
            float now=Time.realtimeSinceStartup;
            if(homeProbeRunning&&(applicationPaused||!applicationFocused||!ui.HomeVisible||homeProbeActiveEndpoint!=businessEndpoint))
                CancelHomeServerProbe();
            TickCommunityNotifications(now);
            if(!TrainingCampActive&&!applicationPaused&&business!=null&&business.LoggedIn)
            {
                if(!communityRefreshRunning&&now>=nextCommunityPoll) { nextCommunityPoll=now+5; RefreshCommunity(); }
                if(Route==AppRoute.Gameplay&&!roomSocialRunning&&now>=nextRoomSocialPoll) { nextRoomSocialPoll=now+5; RefreshRoomSocial(); }
                if(!presenceRunning&&now>=nextPresence) { nextPresence=now+5; RefreshNetworkPresence(); }
                if(networkRoomVisible&&!roomPollRunning&&!networkOperation&&now>=nextRoomPoll)
                { nextRoomPoll=now+1; PollNetworkRoom(); }
                if(networkLobbyVisible&&!networkOperation&&now>=nextLobbyPoll)
                { nextLobbyPoll=now+5; RefreshNetworkLobby(true); }
                if(networkSpectatingVisible&&!spectatingLoading&&!networkOperation&&now>=nextSpectatingPoll)RefreshNetworkSpectating();
                if(networkPartyVisible&&!networkOperation&&!partyRefreshRunning&&now>=nextPartyPoll) { nextPartyPoll=now+1; RefreshNetworkParty(); }
                if(networkPartyInvitesVisible&&!networkOperation&&now>=nextSocialPoll) { nextSocialPoll=now+5; RefreshPartyInvites(); }
                if((networkFriendsVisible||networkInvitesVisible)&&!networkOperation&&now>=nextSocialPoll)
                { nextSocialPoll=now+5; if(networkFriendsVisible) RefreshNetworkFriends(true); else RefreshNetworkInvites(true); }
            }
            if(Route==AppRoute.Splash) { splashTime+=Time.unscaledDeltaTime;ui.UpdateLaunch(splashTime); if(splashTime>=1.2f&&!startupSessionChecked&&startupAssetsComplete) { startupSessionChecked=true; if(benchmark) StartMatch(new MatchConfig(GameMode.Free,playerStartMass:16000,interactions:InteractionSchedule.MainPerBallV1,decay:DecayPolicy.SporeFloor30,virusCapacity:VirusCapacityPolicy.ExpandBlocks64V1)); else RestoreSavedLogin(); } return; }
            if(Route!=AppRoute.Gameplay)
            {
                if(networkPersistenceEnabled&&!applicationPaused&&applicationFocused&&ui.HomeVisible&&!homeProbeRunning&&now>=nextHomeProbe)
                { nextHomeProbe=now+5; ProbeHomeServer(); }
                if(Input.GetKeyDown(KeyCode.Escape)&&!ui.CloseTopModal()&&Route==AppRoute.Home)
                    ui.ConfirmExitGame(()=>Application.Quit());
                return;
            }
            if(roomConnection!=null)
            {
                if(applicationPaused) return;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                long networkStarted=System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                roomConnection.Pump(networkSmoothPresentation ? (float?)null : Mathf.Clamp01((now-sceneArrivedAt)/interpolationSpan),
                    networkSpectator ? null : networkPrediction);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                NetworkPumpMillis=(System.Diagnostics.Stopwatch.GetTimestamp()-networkStarted)*1000.0/System.Diagnostics.Stopwatch.Frequency;
#endif
                if(roomConnection==null) return;
                if(roomConnection.Failure!=null) { ui.NetworkLatency(0,false,false); if(!applicationPaused) ReconnectNetworkRoom(); return; }
                var scene=roomConnection.Scene;
                if(!scene.Ready) return;
                matchVoice?.Tick(roomConnection,applicationFocused&&!applicationPaused);
                matchChat?.Tick(roomConnection,applicationFocused&&!applicationPaused);
                ui.ObserveMatchFeedback(scene);
                if(scene.Remaining<=0) { OnNetworkEnded("duration");return; }
                if(displayedState!=scene.StateId||displayedBaseline!=scene.BaselineId||displayedSubscription!=scene.SubscriptionGeneration)
                {
                    bool reset=displayedState==0||displayedBaseline!=scene.BaselineId||displayedSubscription!=scene.SubscriptionGeneration;
                    if(reset) networkPrediction.Reset(false);
                    // The server tick gap is authoritative, but packet arrival is
                    // allowed to jitter. Smooth the display window so a delayed
                    // delta does not make the next movement snap or stall.
                    interpolationSpan = NetworkInterpolation.SmoothSpan(
                        interpolationSpan, scene.ServerTick-displayedTick, reset);
                    networkPrediction.OnAuthoritativeState(scene.StateId);
                    sceneArrivedAt=now; displayedState=scene.StateId; displayedTick=scene.ServerTick;
                    displayedBaseline=scene.BaselineId; displayedSubscription=scene.SubscriptionGeneration;
                    PlayerIdentity.SetNetworkNames(scene.Names);
                    ui.ClearNetworkHudMessage(ScreenUI.NetworkHudSource.Synchronization);
                }
                if(applicationPaused) return;
                if(Input.GetKeyDown(KeyCode.Escape)) { if(!ui.CloseTopModal()) ui.ConfirmExitGame(LeaveNetworkGameplay); }
                // Settings only capture input; the live match and transport keep running.
                // Retain steering while suppressing split/feed under the settings modal.
                if(input.ConsumeImmediateStopRequest())
                {
                    PlayerCommand stop=input.SteeringOnlyCommand();
                    if(!ui.HasSettings&&hasLastNetworkCommand)
                    { stop.Feed=lastNetworkCommand.Feed;stop.FastHeldFeed=lastNetworkCommand.FastHeldFeed; }
                    networkHeartbeat=0;
                    SubmitNetworkCommandIfChanged(stop,true);
                }
                if(ui.HasSettings)
                {
                    SubmitNetworkCommandIfChanged(WithSubmittedMovement(input.SteeringOnlyCommand()));
                }
                else
                {
                    input.FastHeldFeed=roomConnection.HeldFeed80Enabled;input.FeedClicksEnabled=roomConnection.FeedClicksEnabled;input.Poll();
                    SubmitNetworkCommandIfChanged(WithSubmittedMovement(input.CurrentCommand()));
                    PlayerCommand action;
                    while(roomConnection.IndependentControlsEnabled&&input.TryConsumeAction(out action))
                    {
                        action=WithSubmittedMovement(action);
                        action.Feed=lastNetworkCommand.Feed;action.FastHeldFeed=lastNetworkCommand.FastHeldFeed;
                        roomConnection.SubmitAction(action);
                    }
                }
                stopwatch.Restart();
                if(networkSmoothPresentation)
                {
                    double networkNow=NetworkNowSeconds;
                    networkPresentation.Advance(networkNow);
                    networkPrediction.Owned.Enabled=networkPrediction.Enabled;
                    networkPrediction.Owned.Advance(networkNow);
                }
                worldRenderer.SetMovementIndicator(networkSpectator||ui.HasSettings?-1:scene.ControlledSlot,input.PresentationDirection);
                worldRenderer.RenderAtGameTime(scene,Mathf.Clamp01((now-sceneArrivedAt)/interpolationSpan),Time.unscaledDeltaTime,scene.ObservedSlot,
                    networkSpectator ? null : networkPrediction,networkSmoothPresentation ? networkPresentation : null,Time.time);
                ui.UpdateTeammateDirections(scene,worldRenderer,scene.ObservedSlot);
                // Rendering may smooth/lead both the camera center and zoom.
                // Send that actual final view on the next independent control,
                // rather than feeding the server's previous Scene.View back.
                var renderedCamera = worldRenderer.Camera;
                if(renderedCamera != null && renderedCamera.orthographic)
                {
                    var cameraCenter = renderedCamera.transform.position;
                    float halfHeight = renderedCamera.orthographicSize;
                    float halfWidth = halfHeight * renderedCamera.aspect;
                    roomConnection.SetCameraView(cameraCenter.x-halfWidth,cameraCenter.y-halfHeight,
                        cameraCenter.x+halfWidth,cameraCenter.y+halfHeight);
                }
                else roomConnection.SetCameraView(float.NaN,float.NaN,float.NaN,float.NaN);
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
                if(hudTime>=.2f) {
                    hudTime=0; ui.UpdateHud(scene,1/Mathf.Max(.001f,Time.smoothDeltaTime));
                    ui.NetworkLatency(roomConnection.RoundTripMillis,roomConnection.HasRoundTripSample,true,roomConnection.RoundTripSampleCount>0);
                }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                NetworkUpdateMillis=(System.Diagnostics.Stopwatch.GetTimestamp()-networkStarted)*1000.0/System.Diagnostics.Stopwatch.Frequency;
#endif
                return;
            }
            if(Match==null) { if(Input.GetKeyDown(KeyCode.Escape)) ui.CloseTopModal(); return; }
            if(Input.GetKeyDown(KeyCode.Escape))
            {
                if(!ui.CloseTopModal())
                {
                    UnityAction exitAction=trainingCamp?(UnityAction)ShowHome:(UnityAction)(()=>{Match.Finish(true);ShowResult();});
                    ui.ConfirmExitGame(exitAction);
                }
            }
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
                StepLocalWithAudio(command); clock.ConsumeStep(); steps++;
            }
            stopwatch.Stop(); float simulationMs=(float)stopwatch.Elapsed.TotalMilliseconds; if(steps>0) measuredMs=simulationMs/steps;
            if(Match.Phase==MatchPhase.Finished) { ShowResult(); return; }
            stopwatch.Restart();worldRenderer.SetMovementIndicator(0,input.PresentationDirection); worldRenderer.RenderAtGameTime(Match,clock.Alpha,Time.unscaledDeltaTime,Time.time); stopwatch.Stop();
            ui.UpdateTeammateDirections(Match,worldRenderer,0);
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
        private MatchVoice matchVoice;
        private MatchChat matchChat;
        private void OnApplicationFocus(bool focused)
        {
            applicationFocused = focused;
            if(!focused) CancelHomeServerProbe();
            else { nextHomeProbe=0; if(ui!=null&&ui.HomeVisible)ui.ResetHomeServerProbe(); }
            if(!focused){matchVoice?.Suspend();matchChat?.Suspend();}
            if (!focused) androidNetworkLatency.SetActive(false);
            // Losing input focus in Android visible multi-window is not a
            // background transition. Do not pause the simulation, clear the
            // steering lane or dispose UDP; OnApplicationPause handles real
            // background/stop transitions. Focus regain only refreshes probes.
            else
            {
                if(!applicationPaused&&networkReconnectOnResume&&Route==AppRoute.Gameplay&&activeRoom!=null&&!reconnecting)
                { networkReconnectOnResume=false; ReconnectNetworkRoom(); }
            }
        }
        private void OnApplicationPause(bool paused)
        {
            if(paused)resourceDownload?.Cancel();
            TrackRecoveryPause(paused);
            applicationPaused=paused;
            if(paused) CancelHomeServerProbe();
            else { nextHomeProbe=0; if(ui!=null&&ui.HomeVisible)ui.ResetHomeServerProbe(); }
            if(paused){matchVoice?.Suspend();matchChat?.Suspend();}
            SetCommunityNotificationsPaused(paused);
            if (paused) androidNetworkLatency.SetActive(false);
            if(paused) PauseNetworkMatch();
            else
            {
                ResetNetworkCommandCadence(); nextPresence=0;
                ResumeNetworkMatch();
            }
            if(paused&&Match!=null&&Match.Phase==MatchPhase.Playing) TogglePause();
        }
        private void SuspendNetworkConnection()
        {
            matchVoice?.Reset();matchChat?.Reset();
            StopBackgroundMatch();
            ClearNetworkInput();
            if(trainingCamp||Route!=AppRoute.Gameplay||activeRoom==null) return;
            networkSuspendVersion++;
            networkReconnectOnResume=true;
            roomConnection?.Dispose(); roomConnection=null;
            if(Debug.isDebugBuild) Debug.Log("BALL_NETWORK_SUSPENDED version="+networkSuspendVersion);
        }
        private void ReleaseMatch()
        { matchVoice?.Reset();matchChat?.Reset();StopBackgroundMatch();gameplayAudio?.Reset(); androidNetworkLatency.SetActive(false); input.Clear(); ResetNetworkCommandCadence(); networkPrediction.Reset(); BindNetworkPresentation(null); networkReconnectOnResume=false; roomConnection?.Dispose(); roomConnection=null; PlayerIdentity.SetNetworkNames(null); if(worldRenderer!=null) worldRenderer.Dispose(); worldRenderer=null; Match=null; trainingCamp=false; clock.Reset(); }
        private void OnDestroy() { CancelHomeServerProbe();resourceRun++;resourceDownload?.Cancel();resourceDownload?.Dispose();DisposeCommunityNotifications(); ReleaseMatch(); matchVoice?.Dispose();matchChat?.Dispose();gameplayAudio?.Dispose(); roomConnection?.Dispose(); business?.Dispose(); networkLifetime?.Cancel(); if(ui!=null) ui.Dispose(); }
    }
}
