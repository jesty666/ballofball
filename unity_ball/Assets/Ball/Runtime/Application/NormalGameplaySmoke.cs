#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Explicit opt-in driver. Only account-storage isolation is injected into
    // the application; routing, defaults, matching, input and sockets are real.
    public sealed partial class NormalGameplaySmoke : MonoBehaviour
    {
        private const string EditorRequest = "Ball.NormalGameplaySmoke.Requested";
        private static MemoryBusinessSessionStore isolatedStore;
        public static bool Requested
        {
            get
            {
                if (Flag("-ballNormalGameplaySmoke")) return true;
#if UNITY_EDITOR
                return UnityEditor.SessionState.GetBool(EditorRequest, false);
#else
                return false;
#endif
            }
        }
        public static bool Actions { get { return Flag("-ballNormalGameplayActions"); } }
        public static bool RequirePacking { get { return Flag("-ballNormalGameplayRequirePacking"); } }
        public static IBusinessSessionStore SessionStore
        {
            get
            {
                if (!Requested) throw new InvalidOperationException("normal_smoke_not_requested");
                return isolatedStore ?? (isolatedStore = new MemoryBusinessSessionStore());
            }
        }
        [Serializable] private sealed class Report
        {
            public bool passed, restoredWithoutPassword, refreshRotated, requestOwnedMovement, requestActionBirths,
                requestIndependent, negotiatedOwnedMovement, negotiatedActionBirths, negotiatedIndependent, usesUdp, feedStopsAtBoundary,
                ownedMovementActive, ownedActionActive, matched, cleanupCompleted, requestPackedOwnedPhysics, negotiatedPackedOwnedPhysics, negotiatedMatchFeedback;
            public string runId, platform, endpoint, roomId, requestId, stage, failure, performanceReport, populationFooter;
            public string scope = "Real application startup, UI registration, component restart and automatic session refresh, home free matchmaking, normal UI touch handlers and UDP. Isolated in-memory test-account storage; no profile switches/direct room fixture. Component restart is not cold OS/Keychain restore. No performance or touch-to-photon claim.";
            public uint roomGeneration, firstTick, lastTick, lastControl, processedControl, submittedSplit, processedSplit;
            public int players, humanMembers, expectedHumanMembers, controls, movingControls, stopControls, heldFeedControls,
                releasedFeedControls, splitBirths, feedBirths, receipts, unityErrors;
            public float authoritativeDisplacement;
            public long claimedVisuals;
        }
        private BallApplication app;
        private RoomConnection connection;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly HashSet<ulong> observedReceipts = new HashSet<ulong>(4096);
        private readonly Report report = new Report();
        private string output, username, accountId, originalRoom;
        private HoldButton heldFeed;
        private bool completed;
        private float deadline;
        private int previousSleepTimeout;
        private bool sleepOverrideActive;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (!Requested) return;
            Application.runInBackground = true;
            new GameObject("NormalGameplaySmoke").AddComponent<NormalGameplaySmoke>();
        }
#if UNITY_EDITOR
        [UnityEditor.MenuItem("Ball/Verify Normal Online Gameplay")]
        public static void RunInEditor()
        {
            if (UnityEditor.EditorApplication.isPlaying) throw new InvalidOperationException("Start this check outside Play mode so startup isolation applies before Awake");
            UnityEditor.SessionState.SetBool(EditorRequest, true);
            UnityEditor.EditorApplication.isPlaying = true;
        }
#endif
        private async void Start()
        {
            if (!Requested) return;
            previousSleepTimeout = Screen.sleepTimeout;
            Screen.sleepTimeout = SleepTimeout.NeverSleep; sleepOverrideActive = true;
            try
            {
                report.runId = Guid.NewGuid().ToString("N"); report.platform = Application.platform.ToString();
                string defaultOutput = Application.platform==RuntimePlatform.Android
                    ? Path.Combine(Application.persistentDataPath,"NormalGameplaySmoke-"+report.runId)
                    : Path.Combine(Application.dataPath,"../NormalGameplaySmoke-"+report.runId);
                output = Path.GetFullPath(Argument("-ballNormalGameplayOutput") ?? defaultOutput);
                deadline = Time.realtimeSinceStartup + 120;
                Application.logMessageReceived += CountError;
                Directory.CreateDirectory(output);
                foreach (string incompatible in new[] { "-ballNetworkProfile", "-ballNetworkSmoke", "-ballFinalResultSmoke", "-ballBenchmark" })
                    Check(!Flag(incompatible), "normal_conflicting_driver");
                await Wait(() => (app=FindObjectOfType<BallApplication>()) != null, "startup_application");
                var canPersist = typeof(BallApplication).GetProperty("CanPersistNetworkPreferences", BindingFlags.Instance|BindingFlags.NonPublic);
                Check(canPersist != null && !(bool)canPersist.GetValue(app), "normal_preference_isolation_missing");
                Check(Field<bool>("networkPersistenceEnabled"), "normal_restore_path_disabled");
                await Wait(() => app.Route==AppRoute.Home && Field<bool>("startupSessionChecked") && !Field<bool>("restoringSavedSession"), "initial_home");
                Check(!Field<BusinessClient>("business").LoggedIn, "normal_isolated_store_not_empty");
                report.endpoint = Field<string>("businessEndpoint");
                Check(report.endpoint==DevelopmentServer.Endpoint, "normal_default_endpoint_changed");
                await Click("账号"); await Click("注册账号");
                await Wait(() => Find<InputField>("Username")!=null, "register_fields");
                Check(Find<InputField>("Username").text=="", "normal_auth_used_saved_username");
                Check(Find<InputField>("ServerEndpoint").text==report.endpoint, "normal_auth_default_endpoint_changed");
                username = "normal_" + report.runId.Substring(0,18);
                string password = "Normal_"+Guid.NewGuid().ToString("N");
                Find<InputField>("Username").text = username;
                Find<InputField>("Password").text = password;
                await Click("注册并登录");
                await Wait(() => Field<BusinessClient>("business")!=null && Field<BusinessClient>("business").LoggedIn &&
                    Field<bool>("networkLobbyVisible") && !Field<bool>("networkOperation"), "registered_lobby");
                var firstBusiness = Field<BusinessClient>("business");
                Check(firstBusiness.Session.account.username==username && firstBusiness.Endpoint==report.endpoint &&
                    firstBusiness.SessionPersistenceAvailable, "normal_registration_scope_invalid");
                accountId = firstBusiness.Session.account.id;
                string oldRefresh = firstBusiness.Session.refreshToken;
                password = null;
                await Click("返回"); await Wait(HomeAccountMatches, "registered_home");
                await Screenshot("01-registered-home.png");

                // Recreate the actual application, including Awake/Splash/
                // RestoreSavedLogin. The isolated store survives; no client,
                // route, connection, password or restored Session is assigned.
                GameObject old = app.gameObject; Destroy(old);
                await Wait(() => old==null, "old_application_destroyed");
                app = new GameObject("BallApplication").AddComponent<BallApplication>();
                await Wait(() => app.Route==AppRoute.Home && Field<bool>("startupSessionChecked") && !Field<bool>("restoringSavedSession") &&
                    Field<BusinessClient>("business")!=null && Field<BusinessClient>("business").LoggedIn, "automatic_restored_home");
                var restored = Field<BusinessClient>("business");
                report.restoredWithoutPassword = !ReferenceEquals(firstBusiness,restored) && restored.Session.account.id==accountId && HomeAccountMatches();
                report.refreshRotated = restored.Session.refreshToken!=oldRefresh;
                oldRefresh = null;
                Check(report.restoredWithoutPassword && report.refreshRotated, "normal_saved_login_not_restored");
                await Screenshot("02-restored-home.png");
                await OptionalBarrier();

                await Click("开始游戏");
                await Wait(() => app.Route==AppRoute.Gameplay && Field<RoomConnection>("roomConnection")!=null &&
                    Field<RoomConnection>("roomConnection").Scene.Ready, "normal_free_matched_gameplay");
                connection = Field<RoomConnection>("roomConnection");
                RoomDto room = Field<RoomDto>("activeRoom");
                Check(app.Match==null && room!=null && room.matched && room.mode=="free" && room.capacity==MatchConfig.MaxFreePlayers &&
                    !string.IsNullOrEmpty(room.requestId), "normal_start_bypassed_business_match");
                report.roomId = originalRoom = room.id; report.roomGeneration = room.generation; report.requestId = room.requestId;
                report.matched = room.matched; report.players = connection.Scene.Config.Players;
                Check(connection.Scene.Config.Duration==720,"normal_match_duration_not_twelve_minutes");
                report.expectedHumanMembers = IntArgument("-ballNormalGameplayExpectHumans",1);
                report.humanMembers = room.members==null?0:room.members.Length;
                Check(report.players==MatchConfig.MaxFreePlayers && room.members!=null && report.humanMembers>=report.expectedHumanMembers && Array.Exists(room.members,
                    member => member.accountId==accountId && member.playerSlot==connection.Scene.ControlledSlot), "normal_match_roster_invalid");
                report.requestOwnedMovement = connection.OwnedPrediction; report.requestActionBirths = connection.ActionBirths;
                report.requestIndependent = connection.IndependentControls; report.usesUdp = connection.UsesUdp;
                report.negotiatedOwnedMovement = connection.OwnedPredictionEnabled; report.negotiatedActionBirths = connection.ActionBirthsEnabled;
                report.negotiatedIndependent = connection.IndependentControlsEnabled;
                report.requestPackedOwnedPhysics = connection.PackedOwnedPhysics;
                report.negotiatedPackedOwnedPhysics = connection.PackedOwnedPhysicsEnabled;
                if (RequirePacking)
                    Check(report.requestPackedOwnedPhysics && report.negotiatedPackedOwnedPhysics && connection.Scene.PackedOwnedPhysicsEnabled,
                        "normal_packed_owned_physics_not_negotiated");
                Check(report.requestOwnedMovement && report.requestActionBirths && report.requestIndependent && report.negotiatedOwnedMovement &&
                    report.negotiatedActionBirths && report.negotiatedIndependent && report.usesUdp && connection.Scene.OwnedState!=null,
                    "normal_factory_capability_or_udp_missing");
                connection.ControlSubmitted += ObserveControl; connection.SplitSubmitted += ObserveSplit;
                connection.SceneCommitted += ObserveScene;
                report.firstTick = connection.Scene.ServerTick;
                await Wait(() => connection.Scene.Feedback.Initialized,"normal_match_feedback_negotiated");
                report.negotiatedMatchFeedback=connection.Scene.Feedback.Initialized;
                report.feedStopsAtBoundary=connection.Scene.Config.FeedStopsAtBoundary&&connection.Scene.OwnedState.FeedStopsAtBoundary;
                if(Flag("-ballFeedStopRequired"))Check(report.feedStopsAtBoundary,"normal_feed_stop_rule_not_negotiated");
                await Wait(() => Owned.Active && Owned.ActionPredictionActive, "normal_prediction_active");
                await Wait(() => Find<Text>("MatchPopulation")!=null&&Find<Text>("MatchPopulation").text==
                    "真人 "+connection.Scene.HumanPlayerCount+(connection.Scene.Feedback.SpectatorCount>0?"\n观战人数: "+connection.Scene.Feedback.SpectatorCount:""),"normal_authoritative_population_footer");
                report.populationFooter=Find<Text>("MatchPopulation").text;
                report.ownedMovementActive = Owned.Active; report.ownedActionActive = Owned.ActionPredictionActive;
                V2 begin = OwnerCenter();
                Steer(new V2(1,0));
                await Wait(() => report.movingControls>0 && (OwnerCenter()-begin).Length>.1f, "normal_ui_move_applied");
                report.authoritativeDisplacement = (OwnerCenter()-begin).Length;
                Tap("分裂", -9102);
                await Wait(() => report.submittedSplit>0 && report.splitBirths>0 && report.processedSplit>=report.submittedSplit, "normal_ui_split_receipt");
                heldFeed = Find<Button>("吐球").GetComponent<HoldButton>();
                heldFeed.OnPointerDown(ButtonPointer(heldFeed,-9103));
                await Wait(() => report.heldFeedControls>0 && report.feedBirths>0, "normal_ui_feed_receipt");
                heldFeed.OnPointerUp(ButtonPointer(heldFeed,-9103)); heldFeed = null;
                await Wait(() => report.releasedFeedControls>0, "normal_ui_feed_release");
                Steer(new V2(0,1)); await Delay(.4f);
                Steer(new V2(-1,0)); await Delay(.4f);
                int stops = report.stopControls; Steer(new V2());
                await Wait(() => report.stopControls>stops, "normal_ui_center_stop_submitted");
                uint stopSequence = report.lastControl;
                await Wait(() => report.processedControl>=stopSequence && connection.Scene.OwnedState.Direction.LengthSquared==0, "normal_ui_center_stop_executed");
                await Wait(() => Owned.ClaimedActionVisuals>0, "normal_action_visual_claim");
                try
                {
                    if (Actions)
                        await CaptureNormalActions(room);
                }
                finally
                {
                    // Keep diagnostic counters even when coverage rejects the
                    // capture. The original exception still propagates.
                    if (app!=null && connection!=null && connection.IsConnected && connection.Scene.Ready)
                    {
                        report.claimedVisuals = Owned.ClaimedActionVisuals;
                        report.lastTick = connection.Scene.ServerTick;
                    }
                }
                Check(report.lastTick>report.firstTick && connection.Failure==null && report.unityErrors==0, "normal_match_runtime_error");
                await Screenshot("03-normal-gameplay.png");
                await ExitGameplay();
                Check(Field<RoomConnection>("roomConnection")==null && app.Match==null, "normal_exit_left_connection");
                await Click("退出账号");
                await Wait(() => !Field<BusinessClient>("business").LoggedIn, "normal_logout");
                report.cleanupCompleted = true; report.passed = true; report.stage = "complete";
            }
            catch (Exception error)
            {
                // No raw HTTP errors, UI text, account identifiers, passwords
                // or JWTs enter the report or logs.
                report.failure = error is SmokeFailure ? error.Message : error.GetType().Name;
            }
            finally
            {
                RestoreSleepTimeout();
                await CleanupOwnedAccount();
                completed = true; Application.logMessageReceived -= CountError;
                try { Directory.CreateDirectory(output); File.WriteAllText(Path.Combine(output,"result.json"),JsonUtility.ToJson(report,true)); }
                catch { report.passed = false; }
                if (report.passed) Debug.Log("BALL_NORMAL_GAMEPLAY_SMOKE PASS report="+Path.Combine(output,"result.json"));
                else Debug.LogError("BALL_NORMAL_GAMEPLAY_SMOKE FAIL stage="+report.stage+" reason="+(report.failure??"report_write_failed"));
                Finish(report.passed);
            }
        }
        private NetworkOwnedPrediction Owned { get { return Field<NetworkPrediction>("networkPrediction").Owned; } }
        private async Task CleanupOwnedAccount()
        {
            if (actionCapture!=null) actionCapture.StopAfterDriverFailure();
            try
            {
                if (heldFeed!=null) heldFeed.OnPointerUp(Pointer(-9103,Vector2.zero));
                var client = app==null?null:Field<BusinessClient>("business");
                if (client!=null && client.LoggedIn && client.Session.account.username==username &&
                    (accountId==null || client.Session.account.id==accountId))
                {
                    using (var cleanup = new CancellationTokenSource(8000))
                    {
                        string pending = Field<string>("matchingId");
                        if (!string.IsNullOrEmpty(pending)) await client.CancelMatch(pending,cleanup.Token);
                        var me = await client.Me(cleanup.Token);
                        if (me.room!=null) await client.Leave(me.room.id,cleanup.Token);
                        await client.Logout(cleanup.Token);
                    }
                    report.cleanupCompleted = true;
                }
            }
            catch { report.cleanupCompleted = false; report.passed = false; }
            if (connection!=null) { connection.ControlSubmitted-=ObserveControl; connection.SplitSubmitted-=ObserveSplit; connection.SceneCommitted-=ObserveScene; }
            if (app!=null) { Destroy(app.gameObject); app=null; }
            if (isolatedStore!=null && !string.IsNullOrEmpty(report.endpoint)) isolatedStore.Delete(report.endpoint);
        }
        private void ObserveControl(ControlFrame frame)
        {
            if (actionCapture!=null) actionCapture.ObserveControl(frame);
            report.controls++; report.lastControl = frame.ControlSeq;
            if (frame.Steering==SteeringIntent.SetDirection && (frame.DirectionX!=0 || frame.DirectionY!=0)) report.movingControls++;
            if (frame.Steering==SteeringIntent.Stop) report.stopControls++;
            if (frame.FeedHeld) report.heldFeedControls++; else if (frame.FeedStreamSeq>0) report.releasedFeedControls++;
        }
        private void ObserveSplit(SplitFrame frame) { report.submittedSplit = frame.ActionSeq; }
        private void ObserveScene(ReplicatedScene scene,double arrival)
        {
            report.processedControl = scene.ProcessedOwnedControlSequence; report.processedSplit = scene.ProcessedOwnedSplitSequence;
            for (int i=0; i<scene.ActionBirthReceiptCount; i++)
            {
                ActionBirthReceiptSummary receipt;
                if (!scene.TryGetActionBirthReceipt(i,out receipt) ||
                    !observedReceipts.Add(((ulong)scene.SessionGeneration<<32)|receipt.ReceiptSeq)) continue;
                if (actionCapture!=null) actionCapture.ObserveReceipt(scene,receipt);
                report.receipts++;
                if (receipt.Disposition!=ActionDisposition.Executed) continue;
                if (receipt.Kind==ActionBirthKind.Split) report.splitBirths+=receipt.BirthCount;
                else if (receipt.Kind==ActionBirthKind.Feed) report.feedBirths+=receipt.BirthCount;
            }
        }
        private V2 OwnerCenter()
        {
            V2 total = new V2(); int count = 0;
            foreach (var body in connection.Scene.Bodies) if (body.Active && body.Owner==connection.Scene.ControlledSlot) { total+=body.Position; count++; }
            Check(count>0,"normal_owner_dead_before_actions"); return total*(1f/count);
        }
        private void Steer(V2 direction)
        {
            var stick = Find<VirtualStick>("StickArea"); Check(stick!=null && stick.Ring!=null,"normal_ui_stick_missing");
            Vector2 center = RectTransformUtility.WorldToScreenPoint(null,stick.Ring.position);
            Check(center.x<Screen.width*.5f,"normal_ui_stick_outside_touch_area");
            var pointer = Pointer(-9101,center); stick.OnPointerDown(pointer);
            Vector3 target = stick.Ring.TransformPoint(new Vector3(direction.X,direction.Y,0)*stick.Ring.rect.width*.5625f);
            pointer.position = RectTransformUtility.WorldToScreenPoint(null,target); stick.OnDrag(pointer); stick.OnPointerUp(pointer);
        }
        private static PointerEventData Pointer(int id,Vector2 position)
        { Check(EventSystem.current!=null,"normal_event_system_missing"); return new PointerEventData(EventSystem.current) { pointerId=id,position=position }; }
        private static PointerEventData ButtonPointer(HoldButton hold,int id)
        {
            var data=Pointer(id,RectTransformUtility.WorldToScreenPoint(null,hold.transform.position));
            var hits=new System.Collections.Generic.List<RaycastResult>();
            EventSystem.current.RaycastAll(data,hits);
            Check(hits.Count>0&&ExecuteEvents.GetEventHandler<IPointerClickHandler>(hits[0].gameObject)==hold.gameObject,"normal_button_raw_target_missing");
            data.pointerCurrentRaycast=hits[0];
            return data;
        }
        private static void Tap(string name,int id)
        { var hold=Find<Button>(name).GetComponent<HoldButton>(); var data=ButtonPointer(hold,id); hold.OnPointerDown(data); hold.OnPointerUp(data);hold.OnPointerClick(data); }
        private async Task ExitGameplay()
        { await Click("设置"); await Click("退出游戏"); await Click("ExitCurrentGame"); await Wait(() => Field<bool>("networkLobbyVisible") && !Field<bool>("networkOperation"),"normal_left_match"); }
        private async Task OptionalBarrier()
        {
            string barrier = Argument("-ballNormalGameplayBarrier"); if (string.IsNullOrEmpty(barrier)) return;
            Directory.CreateDirectory(barrier);
            File.WriteAllText(Path.Combine(barrier,"ready-"+report.runId+".json"),"{\"runId\":\""+report.runId+"\",\"restored\":true}");
            await Wait(() => File.Exists(Path.Combine(barrier,"go")),"normal_external_match_barrier");
        }
        private async Task Screenshot(string name)
        {
            string path=Path.Combine(output,name);
            if (Application.platform==RuntimePlatform.Android)
            {
                bool finished=false; Exception failure=null;
                StartCoroutine(CaptureAndroidFrame(path,error => { failure=error; finished=true; }));
                await Wait(() => finished,"screenshot_render_"+name);
                Check(failure==null,"normal_screenshot_capture_failed");
            }
            else ScreenCapture.CaptureScreenshot(path);
            await Wait(() => File.Exists(path)&&new FileInfo(path).Length>0,"screenshot_"+name);
        }
        private System.Collections.IEnumerator CaptureAndroidFrame(string path,Action<Exception> complete)
        {
            // Capture the completed screen, including the Home overlay where
            // no gameplay camera exists. Runs outside the measurement window.
            yield return new WaitForEndOfFrame();
            Texture2D pixels=null; Exception failure=null;
            try
            {
                pixels=ScreenCapture.CaptureScreenshotAsTexture();
                if (pixels==null) throw new InvalidOperationException("missing_screen_capture");
                File.WriteAllBytes(path,pixels.EncodeToPNG());
            }
            catch (Exception error) { failure=error; }
            finally { if (pixels!=null) Destroy(pixels); }
            complete(failure);
        }
        private bool HomeAccountMatches()
        { Text label=Find<Text>("HomeAccount"); return label!=null&&label.text==username; }
        private T Field<T>(string name)
        { var field=typeof(BallApplication).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic); Check(field!=null,"normal_observation_missing_"+name); return (T)field.GetValue(app); }
        private static T Find<T>(string name) where T:Component
        { foreach (var value in FindObjectsOfType<T>()) if(value.name==name&&value.gameObject.activeInHierarchy) return value; return null; }
        private async Task Click(string name)
        {
            Button button=null;
            await Wait(() => {
                foreach (var candidate in FindObjectsOfType<Button>())
                    if (candidate.gameObject.activeInHierarchy && candidate.isActiveAndEnabled && candidate.IsInteractable() &&
                        (candidate.name==name || Array.Exists(candidate.GetComponentsInChildren<Text>(), label => label.text==name)))
                    { button=candidate; return true; }
                return false;
            },"ui_"+name);
            button.onClick.Invoke(); await Task.Yield();
        }
        private async Task Wait(Func<bool> condition,string stage)
        {
            report.stage=stage;
            float stageDeadline=Math.Min(deadline,Time.realtimeSinceStartup+25);
            while (!condition())
            {
                lifetime.Token.ThrowIfCancellationRequested();
                Check(Time.realtimeSinceStartup<stageDeadline,"normal_timeout_"+stage);
                if (connection!=null) Check(connection.Failure==null,"normal_connection_failed");
                await Task.Delay(20,lifetime.Token);
            }
        }
        private async Task Delay(float seconds)
        { float target=Time.realtimeSinceStartup+seconds; await Wait(() => Time.realtimeSinceStartup>=target,"normal_action_interval"); }
        private void CountError(string message,string stack,LogType type)
        { if(type==LogType.Error||type==LogType.Exception||type==LogType.Assert) report.unityErrors++; }
        private static string Argument(string name)
        {
            var args=Environment.GetCommandLineArgs(); for(int i=0;i+1<args.Length;i++) if(args[i]==name) return args[i+1];
            if (Application.platform!=RuntimePlatform.Android) return null;
            using (var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var intent=activity.Call<AndroidJavaObject>("getIntent"))
                return intent.Call<string>("getStringExtra",name.TrimStart('-'));
        }
        private static bool Flag(string name)
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(),name)>=0) return true;
            if (Application.platform!=RuntimePlatform.Android) return false;
            using (var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var intent=activity.Call<AndroidJavaObject>("getIntent"))
                return intent.Call<bool>("getBooleanExtra",name.TrimStart('-'),false);
        }
        private static int IntArgument(string name,int fallback)
        { int value; return int.TryParse(Argument(name),out value)&&value>=1&&value<=MatchConfig.MaxFreePlayers?value:fallback; }
        private sealed class SmokeFailure : Exception { public SmokeFailure(string message):base(message){} }
        private static void Check(bool value,string code) { if(!value)throw new SmokeFailure(code); }
        private static void Finish(bool passed)
        {
#if UNITY_EDITOR
            UnityEditor.SessionState.EraseBool(EditorRequest);
            if (Application.isEditor) { UnityEditor.EditorApplication.isPlaying=false; if(Application.isBatchMode)UnityEditor.EditorApplication.Exit(passed?0:1); return; }
#endif
            Application.Quit(passed?0:1);
        }
        private void RestoreSleepTimeout()
        { if(sleepOverrideActive) { Screen.sleepTimeout=previousSleepTimeout; sleepOverrideActive=false; } }
        private void OnDestroy() { RestoreSleepTimeout(); if(!completed)lifetime.Cancel(); }
    }
}
#endif
