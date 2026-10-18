#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using UnityEngine;

namespace Ball.Runtime
{
    // Opt in only. Uses a new in-memory account on a literal private/loopback
    // QA endpoint. Android waits for actual OS pause/resume; desktop may invoke
    // the same application callbacks, explicitly labelled as a simulation.
    [DefaultExecutionOrder(10000)]
    public sealed class BackgroundMatchSmoke : MonoBehaviour
    {
        [Serializable] private sealed class Configuration
        {
            public string endpoint,outputDirectory;
            public bool simulatePause,expectTimeout,quit=true;
            public float pauseSeconds=20,minimumPauseSeconds=16,timeoutSeconds=260;
        }
        [Serializable] private sealed class Report
        {
            public bool passed,cleanupPassed,ready,actualAndroidLifecycle,simulatedLifecycle,expectedTimeout;
            public string stage="setup",failure,platform,endpoint,roomId,transport;
            public string nativeServiceScope="Native request acceptance only; real OS service/wake-lock evidence must be captured separately with adb dumpsys.";
            public bool sameReference,sameSession,sameRoom,sameSlot,workerStopped,nativeRequestStopped;
            public bool workerActiveAtPauseCallback,nativeRequestAcceptedAtPauseCallback;
            public bool workerActiveAtResumeCallback,screenSleepTimeoutRestored;
            public long backgroundIterationsAtPauseCallback,backgroundIterationsAtResumeCallback,backgroundIterationsAfterHandoff;
            public double backgroundPumpAgeAtPauseCallbackMillis,backgroundPumpAgeAtResumeCallbackMillis,backgroundPumpAgeAfterHandoffMillis;
            public int backgroundThreadIdAtPauseCallback,backgroundThreadIdAtResumeCallback,backgroundThreadIdAfterHandoff;
            public uint sessionBefore,sessionAfter,tickBefore,tickAfter;
            public int slotBefore,slotAfter,pauseCallbacks,resumeCallbacks;
            public int feedsAtPause,feedsAfter,splitsAtPause,splitsAfter,absorptionsAtPause,absorptionsAfter;
            public int actionControlsAfterPause,splitActionsAfterPause,pendingSplitsAfter;
            public double backgroundSeconds;
            public string retainedConnectionFailure;
            public string[] checks;
        }
        private Configuration config;
        private readonly Report report=new Report();
        private readonly List<string> checks=new List<string>();
        private readonly CancellationTokenSource lifetime=new CancellationTokenSource();
        private BallApplication app;
        private BusinessClient client;
        private RoomConnection kept;
        private RoomConnection restoredMonitoring;
        private RoomDto room;
        private GameplayAudio audio;
        private double deadline,pauseAt,resumeAt;
        private bool outputReady,armed,sawPause,sawResume,finished;
        private int runtimeErrors;
        private int originalSleepTimeout;
        private bool sleepTimeoutChanged;
        private static double Now { get { return System.Diagnostics.Stopwatch.GetTimestamp()/(double)System.Diagnostics.Stopwatch.Frequency; } }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            Configuration settings=null;
            string[] args=Environment.GetCommandLineArgs();int index=Array.IndexOf(args,"-ballBackgroundSmoke");
            if(index>=0)
            {
                if(index+1>=args.Length) throw new InvalidOperationException("Background smoke configuration path required");
                var source=new FileInfo(Path.GetFullPath(args[index+1]));
                if(source.Length>16384) throw new InvalidOperationException("Background smoke configuration too large");
                settings=JsonUtility.FromJson<Configuration>(File.ReadAllText(source.FullName));
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
            using(var intent=activity.Call<AndroidJavaObject>("getIntent"))
            {
                if(intent.Call<bool>("getBooleanExtra","ballBackgroundSmoke",false))
                    settings=new Configuration {
                        endpoint=intent.Call<string>("getStringExtra","ballBackgroundEndpoint"),
                        outputDirectory=intent.Call<string>("getStringExtra","ballBackgroundOutput"),
                        expectTimeout=intent.Call<bool>("getBooleanExtra","ballBackgroundExpectTimeout",false),
                        simulatePause=false,quit=false
                    };
            }
#endif
            if(settings==null) return;
            if(string.IsNullOrWhiteSpace(settings.outputDirectory))
                settings.outputDirectory=Path.Combine(Application.persistentDataPath,"BackgroundMatchSmoke");
            if(Application.platform==RuntimePlatform.Android&&settings.simulatePause)
                throw new InvalidOperationException("Android background smoke requires real OS lifecycle events");
            var fixture=new GameObject("BackgroundMatchSmoke").AddComponent<BackgroundMatchSmoke>();
            fixture.config=settings;
            if(Application.platform!=RuntimePlatform.Android&&settings.simulatePause) Application.runInBackground=true;
        }
        private static void Require(bool condition,string code)
        { if(!condition) throw new InvalidOperationException(code); }
        private T Field<T>(string name)
        {
            var field=typeof(BallApplication).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic);
            Require(field!=null,"missing_application_field_"+name);return (T)field.GetValue(app);
        }
        private void Set(string name,object value)
        { typeof(BallApplication).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).SetValue(app,value); }
        private object Invoke(string name,params object[] args)
        {
            try{return typeof(BallApplication).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(app,args);}
            catch(TargetInvocationException error){throw error.InnerException??error;}
        }
        private async Task Wait(Func<bool> condition,string code,double seconds=35)
        {
            double stop=Math.Min(deadline,Now+seconds);
            while(!condition())
            {
                if(Now>=stop) throw new TimeoutException(code);
                await Task.Delay(25,lifetime.Token);
            }
        }
        private static void RequirePrivateEndpoint(string value,params string[] schemes)
        {
            Uri uri;Require(Uri.TryCreate(value,UriKind.Absolute,out uri)&&
                Array.IndexOf(schemes,uri.Scheme)>=0&&string.IsNullOrEmpty(uri.UserInfo),"QA_private_endpoint_required");
            if(string.Equals(uri.DnsSafeHost,"localhost",StringComparison.OrdinalIgnoreCase)) return;
            IPAddress address;Require(IPAddress.TryParse(uri.DnsSafeHost,out address),"QA_literal_private_address_required");
            if(address.IsIPv4MappedToIPv6) address=address.MapToIPv4();
            if(IPAddress.IsLoopback(address)) return;
            byte[] bytes=address.GetAddressBytes();
            bool local=bytes.Length==4 ? bytes[0]==10||bytes[0]==192&&bytes[1]==168||bytes[0]==172&&bytes[1]>=16&&bytes[1]<=31 :
                (bytes[0]&0xfe)==0xfc||address.IsIPv6LinkLocal;
            Require(local,"production_or_public_endpoint_refused");
        }
        private bool NativeRequested()
        {
            var native=Field<AndroidMatchBackground>("androidMatchBackground");
            return (bool)typeof(AndroidMatchBackground).GetField("started",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(native);
        }
        private void OnApplicationPause(bool paused)
        {
            if(!armed||finished) return;
            // No scene/presentation/Unity APIs are read while the background
            // worker owns state. These counters/flags are ordinary managed data.
            if(paused&&!sawPause)
            {
                sawPause=true;pauseAt=Now;report.pauseCallbacks++;
                report.feedsAtPause=audio.PlayedFeeds;report.splitsAtPause=audio.PlayedSplits;
                report.absorptionsAtPause=audio.PlayedAbsorptions;
                report.workerActiveAtPauseCallback=kept.IsBackgroundMaintenanceActive;
                report.nativeRequestAcceptedAtPauseCallback=NativeRequested();
                report.backgroundIterationsAtPauseCallback=kept.BackgroundMaintenanceIterations;
                report.backgroundPumpAgeAtPauseCallbackMillis=kept.BackgroundPumpAgeMillis;
                report.backgroundThreadIdAtPauseCallback=kept.BackgroundThreadId;
                WriteAtomicLifecycle("paused.json",true,report.workerActiveAtPauseCallback,
                    report.nativeRequestAcceptedAtPauseCallback,report.backgroundIterationsAtPauseCallback,
                    report.backgroundPumpAgeAtPauseCallbackMillis,report.backgroundThreadIdAtPauseCallback);
            }
            else if(!paused&&sawPause&&!sawResume)
            {
                // Callback order is not guaranteed. Capture only independent
                // diagnostic properties here; Scene belongs to the worker until
                // the application has completed its foreground handoff.
                sawResume=true;resumeAt=Now;report.resumeCallbacks++;
                report.workerActiveAtResumeCallback=kept.IsBackgroundMaintenanceActive;
                report.backgroundIterationsAtResumeCallback=kept.BackgroundMaintenanceIterations;
                report.backgroundPumpAgeAtResumeCallbackMillis=kept.BackgroundPumpAgeMillis;
                report.backgroundThreadIdAtResumeCallback=kept.BackgroundThreadId;
                WriteAtomicLifecycle("returning.json",false,report.workerActiveAtResumeCallback,
                    NativeRequested(),report.backgroundIterationsAtResumeCallback,
                    report.backgroundPumpAgeAtResumeCallbackMillis,report.backgroundThreadIdAtResumeCallback);
            }
        }
        private void WriteAtomicLifecycle(string file,bool paused,bool worker,bool native,long iterations,double age,int thread)
        {
            if(!outputReady)return;
            // Deliberately ordinary managed I/O/formatting, not JsonUtility or
            // any other Unity API while the game is entering/leaving pause.
            File.WriteAllText(Path.Combine(config.outputDirectory,file),
                "{\"paused\":"+(paused?"true":"false")+",\"workerActiveAtCallback\":"+(worker?"true":"false")+
                ",\"nativeRequestAcceptedAtCallback\":"+(native?"true":"false")+
                ",\"backgroundMaintenanceIterations\":"+iterations.ToString(CultureInfo.InvariantCulture)+
                ",\"backgroundPumpAgeMillis\":"+age.ToString("R",CultureInfo.InvariantCulture)+
                ",\"backgroundThreadId\":"+thread.ToString(CultureInfo.InvariantCulture)+"}");
        }
        private void SubmittedControl(ControlFrame frame)
        {
            if(sawPause&&(frame.FeedHeld||frame.DirectionX!=0||frame.DirectionY!=0))
                Interlocked.Increment(ref report.actionControlsAfterPause);
        }
        private void SubmittedSplit(SplitFrame frame)
        { if(sawPause)Interlocked.Increment(ref report.splitActionsAfterPause); }
        private void RuntimeLog(string message,string trace,LogType type)
        { if(type==LogType.Exception||type==LogType.Assert) Interlocked.Increment(ref runtimeErrors); }
        private void Write(string file)
        { report.checks=checks.ToArray();File.WriteAllText(Path.Combine(config.outputDirectory,file),JsonUtility.ToJson(report,true)); }

        private async void Start()
        {
            report.platform=Application.platform.ToString();report.actualAndroidLifecycle=Application.platform==RuntimePlatform.Android;
            report.simulatedLifecycle=config.simulatePause;report.expectedTimeout=config.expectTimeout;
            deadline=Now+Math.Max(60,Math.Min(300,config.timeoutSeconds));
            Application.logMessageReceived+=RuntimeLog;
            try
            {
                // Fixture only: keep readiness from being interrupted by the
                // device's normal display timeout. Never wake or unlock it.
                originalSleepTimeout=Screen.sleepTimeout;Screen.sleepTimeout=SleepTimeout.NeverSleep;sleepTimeoutChanged=true;
                RequirePrivateEndpoint(config.endpoint,"http");report.endpoint=config.endpoint;
                config.outputDirectory=Path.GetFullPath(config.outputDirectory);
                Require(!Directory.Exists(config.outputDirectory)||Directory.GetFileSystemEntries(config.outputDirectory).Length==0,
                    "refuse_existing_background_smoke_evidence");
                Directory.CreateDirectory(config.outputDirectory);outputReady=true;
                await Task.Delay(1700,lifetime.Token);app=FindObjectOfType<BallApplication>();
                Require(app!=null&&!Field<bool>("networkPersistenceEnabled"),"isolated_application_flag_required");
                Invoke("DisposeCommunityNotifications");app.ShowHome();
                Field<BusinessClient>("business")?.Dispose();
                Field<CancellationTokenSource>("networkLifetime")?.Cancel();Set("networkLifetime",new CancellationTokenSource());
                client=new BusinessClient(this,config.endpoint,new MemoryBusinessSessionStore());
                Set("business",client);Set("businessEndpoint",client.Endpoint);
                await client.Register("bg_"+Guid.NewGuid().ToString("N").Substring(0,16),"后台保活验证",Guid.NewGuid().ToString("N"),lifetime.Token);
                room=await client.Create("free","独立后台保活验证",true,"后台临时球",lifetime.Token);
                room=await client.Ready(room.id,true,0,lifetime.Token);room=await client.Start(room.id,lifetime.Token);
                var ticket=await client.Ticket(room.id,"player",lifetime.Token);
                RequirePrivateEndpoint(ticket.endpoint,"ws");
                if(!string.IsNullOrEmpty(ticket.udpEndpoint))RequirePrivateEndpoint(ticket.udpEndpoint,"udp");
                Set("activeRoom",room);await (Task)Invoke("EnterNetworkRoom",false);
                await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")?.Scene.Ready==true,"live_private_room_not_ready");
                kept=Field<RoomConnection>("roomConnection");audio=Field<GameplayAudio>("gameplayAudio");
                kept.ControlSubmitted+=SubmittedControl;kept.SplitSubmitted+=SubmittedSplit;
                app.ProfileInput.SetProfileCommand(new PlayerCommand {Direction=new V2(1,0),Feed=true});
                await Task.Delay(600,lifetime.Token);
                report.sessionBefore=kept.Scene.SessionGeneration;report.slotBefore=kept.Scene.ControlledSlot;
                report.tickBefore=kept.Scene.ServerTick;report.roomId=kept.Scene.RoomId;
                report.transport=kept.UsesUdp?"udp":"websocket";
                checks.Add("random_MemoryStore_account_custom_free_room_private_business_and_transport_only");
                armed=true;report.ready=true;report.stage="awaiting_OS_background";Write("ready.json");
                Debug.Log("BALL_BACKGROUND_SMOKE_READY "+config.outputDirectory);
                if(config.simulatePause)
                {
                    Invoke("OnApplicationPause",true);OnApplicationPause(true);
                    await Task.Delay((int)(Math.Max(1,Math.Min(140,config.pauseSeconds))*1000),lifetime.Token);
                    Invoke("OnApplicationPause",false);OnApplicationPause(false);
                }
                await Wait(()=>sawPause,"OS_pause_not_observed",config.timeoutSeconds);
                await Wait(()=>sawResume,"OS_resume_not_observed",config.timeoutSeconds);
                report.backgroundSeconds=resumeAt-pauseAt;
                Require(report.backgroundSeconds>=config.minimumPauseSeconds,"background_window_too_short");
                report.stage="verifying_return";
                await Wait(()=>!Field<bool>("applicationPaused")&&!Field<bool>("reconnecting")&&
                    Field<RoomConnection>("backgroundConnection")==null&&Field<RoomConnection>("roomConnection")?.Scene.Ready==true,
                    "foreground_connection_not_ready",40);
                var restored=Field<RoomConnection>("roomConnection");
                if(!ReferenceEquals(kept,restored))
                {
                    restoredMonitoring=restored;
                    restored.ControlSubmitted+=SubmittedControl;restored.SplitSubmitted+=SubmittedSplit;
                }
                Require(!restored.IsBackgroundMaintenanceActive,"worker_still_owns_foreground_scene");
                report.sameReference=ReferenceEquals(kept,restored);report.sameSession=restored.Scene.SessionGeneration==report.sessionBefore;
                report.sameRoom=restored.Scene.RoomId==report.roomId&&restored.Scene.RoomGeneration==room.generation;
                report.sameSlot=restored.Scene.ControlledSlot==report.slotBefore;
                report.sessionAfter=restored.Scene.SessionGeneration;report.tickAfter=restored.Scene.ServerTick;report.slotAfter=restored.Scene.ControlledSlot;
                report.workerStopped=!kept.IsBackgroundMaintenanceActive&&!restored.IsBackgroundMaintenanceActive;
                report.backgroundIterationsAfterHandoff=kept.BackgroundMaintenanceIterations;
                report.backgroundPumpAgeAfterHandoffMillis=kept.BackgroundPumpAgeMillis;
                report.backgroundThreadIdAfterHandoff=kept.BackgroundThreadId;
                report.nativeRequestStopped=!NativeRequested();report.retainedConnectionFailure=kept.Failure;
                report.feedsAfter=audio.PlayedFeeds;report.splitsAfter=audio.PlayedSplits;report.absorptionsAfter=audio.PlayedAbsorptions;
                report.pendingSplitsAfter=restored.PendingSplitActionCount;
                Require(report.sameRoom&&report.sameSlot&&report.workerStopped&&report.nativeRequestStopped,"room_slot_or_handoff_changed");
                if(config.expectTimeout)
                    Require(!report.sameReference&&!report.sameSession&&kept.Failure=="background_maintenance_timeout","timeout_did_not_use_fresh_session");
                else Require(report.sameReference&&report.sameSession&&kept.Failure==null,"short_background_reconnected_or_failed");
                Require(report.tickAfter>report.tickBefore+Math.Max(1,(int)(report.backgroundSeconds*25*.6)),"authority_did_not_advance_during_background");
                Require(report.feedsAfter==report.feedsAtPause&&report.splitsAfter==report.splitsAtPause&&
                    report.absorptionsAfter==report.absorptionsAtPause,"background_or_resume_replayed_audio");
                Require(report.actionControlsAfterPause==0&&report.splitActionsAfterPause==0&&report.pendingSplitsAfter==0,"held_or_queued_actions_replayed");
                await Task.Delay(450,lifetime.Token);
                Require(audio.PlayedFeeds==report.feedsAfter&&audio.PlayedSplits==report.splitsAfter&&
                    report.actionControlsAfterPause==0&&report.splitActionsAfterPause==0,"delayed_action_or_feed_split_audio_replay");
                var membership=await client.Me(lifetime.Token);
                Require(membership.room?.id==room.id,"unfinished_membership_lost");
                Require(runtimeErrors==0,"Unity_runtime_exception_or_assert");
                checks.Add(config.expectTimeout?"bounded_timeout_fresh_session_same_room_and_slot":"short_pause_same_connection_and_session_across_15s_authority_timeout");
                checks.Add("authority_tick_advanced_worker_stopped_native_request_released_no_held_actions_or_audio_backlog");
                checks.Add(report.actualAndroidLifecycle?"real_Android_OnApplicationPause_HOME_return":"desktop_reflective_OnApplicationPause_hooks_only_not_an_OS_or_native_service_test");
                report.passed=true;report.stage="complete";
            }
            catch(Exception error){report.failure=error.GetType().Name+": "+error.Message;}
            finally
            {
                armed=false;report.cleanupPassed=true;
                try
                {
                    if(sleepTimeoutChanged){Screen.sleepTimeout=originalSleepTimeout;report.screenSleepTimeoutRestored=Screen.sleepTimeout==originalSleepTimeout;}
                }
                catch(Exception error){report.cleanupPassed=false;report.failure=(report.failure??"")+" sleep-timeout restore: "+error.GetType().Name;}
                if(kept!=null){kept.ControlSubmitted-=SubmittedControl;kept.SplitSubmitted-=SubmittedSplit;}
                if(restoredMonitoring!=null){restoredMonitoring.ControlSubmitted-=SubmittedControl;restoredMonitoring.SplitSubmitted-=SubmittedSplit;}
                try
                {
                    if(app!=null){app.ProfileInput.ReleaseProfileControl();Set("business",null);app.ShowHome();}
                    if(client!=null&&client.LoggedIn)
                    {
                        if(room!=null)await client.Leave(room.id,CancellationToken.None);
                        await client.Logout(CancellationToken.None);
                    }
                }
                catch(Exception error){report.cleanupPassed=false;report.failure=(report.failure??"")+" cleanup: "+error.GetType().Name+": "+error.Message;}
                client?.Dispose();report.passed=report.passed&&report.cleanupPassed;finished=true;
                Application.logMessageReceived-=RuntimeLog;
                if(outputReady)Write("report.json");
                Debug.Log("BALL_BACKGROUND_SMOKE "+(report.passed?"PASS":"FAIL")+" stage="+report.stage);
                if(config.quit)Application.Quit(report.passed?0:1);
            }
        }
    }
}
#endif
