#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.IO;
using System.Globalization;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using Unity.Profiling;

namespace Ball.Runtime
{
    [DefaultExecutionOrder(-100)]
    public sealed class NetworkApplicationProfile : MonoBehaviour
    {
        [Serializable] private sealed class Configuration {
            public TicketDto admission; public bool wifiLowLatency = true; public int udpTrafficClass;
            public bool compactDeltas = true; public bool timedDatagrams = true; public bool gapReports;
            public bool smoothPresentation = true;
            public bool ownedMovementPrediction = true;
            public bool ownedActionPrediction;
            public bool manualPlay;
            public bool traceFeeds;
            public string scenario; public int peerOwnerSlot = -1; public int targetFrameRate;
            public float warmupSeconds = 5, measurementSeconds = 30;
        }
        [Serializable] private sealed class ManualReady {
            public bool manualPlay,connected,usesUdp,ownedMovementPrediction,ownedActionPrediction;
            public string route,roomId;
            public int controlledSlot;
            public int interactionSchedule,decayPolicy;
            public uint serverTick;
        }
        [Serializable] private sealed class Distribution {
            public double p50, p95, p99, maximum;
            public static Distribution From(double[] data, int count) {
                Array.Sort(data,0,count);
                return new Distribution { p50=data[(count-1)/2],p95=data[(int)((count-1)*.95)],
                    p99=data[(int)((count-1)*.99)],maximum=data[count-1] };
            }
        }
        [Serializable] private sealed class Report {
            public bool passed;
            public string failure,failureType,failureStage,failureMessage,failureStack,device,graphicsApi,scope,roomId,scenario;
            public string inputResultScope,controlResultScope,timingScope;
            public int targetFrameRate,controlledSlot,peerOwnerSlot,peerVisibleFrames,peerMotionCommits,requestedSplitActions;
            public long submittedInputs,processedInputs,rejectedInputs;
            public bool independentControls;
            public bool ownedMovementPrediction;
            public bool ownedActionPrediction;
            public long claimedActionVisuals;
            public bool packedOwnedPhysics;
            public int interactionSchedule,decayPolicy;
            public int ownedMovementPredictionFrames;
            public long submittedControls,processedControls,rejectedControls;
            public int controlSamples;
            public long missingControlTimingSamples,controlTimingCapacityDrops;
            public Distribution controlResultMillis,controlSendQueueMillis,controlReceiveQueueMillis,controlAuthorityMillis;
            public int width,height,samples,peakVisibleBodies,peakVisibleFeeds,peakSkinnedBodies,gcCollections;
            public double measuredSeconds,framesPerSecond,managedAllocatedBytesPerFrameMean;
            public bool gcRecorderValid;
            public bool smoothPresentation;
            public MotionStatistics ownMotion,peerMotion;
            public Distribution presentationDelayMillis,ownLeadMillis;
            public string actionTraceFile;
            public int actionTraceFrames,actionTraceRows,actionTraceDroppedFrames;
            public int requestedSplitsAtFragmentLimit,requestedSplitsBelowMassThreshold,submittedFeedInputs,submittedStopInputs;
            public int observedOwnBirths,observedOwnRemovals;
            public string feedTraceFile;
            public int feedTraceFrames,feedTraceRows,feedTraceDroppedRows;
            public string[] actionPhasesVisited;
            public long receivedBytes,sentBytes,receivedEnvelopes,sentEnvelopes;
            public bool usesUdp;
            public bool wifiLockHeld;
            public int wifiLockMode;
            public int udpTrafficClass;
            public long udpRetransmissions,udpReceivedFragments;
            public long udpFastRetransmissions;
            public long latestStatesReceived,latestStatesCompacted,skippedStates,baselineCommits;
            public long compactEntityUpdates;
            public bool compactDeltas;
            public int sceneCommits;
            public int udpRtoMillis;
            public int udpSmoothedRttMillis;
            public long udpEchoSamples;
            public bool udpTimingEnabled;
            public bool udpGapReportsEnabled;
            public long udpExplicitGapRequests;
            public uint firstTick,lastTick,firstState,lastState;
            public Distribution frameIntervalMillis,pumpMillis,renderSubmitMillis,applicationUpdateMillis;
            public Distribution sceneCommitGapMillis,sceneQueueMillis,stateSilenceMillis;
            public int inputSamples;
            public Distribution inputResultMillis,inputSendQueueMillis,inputReceiveQueueMillis,inputMailboxMillis,inputAuthorityMillis,inputSimulationMillis;
        }
        [Serializable] private sealed class MotionStatistics {
            public int samples,accelerationSamples,frozenMovingFrames;
            public double maxFrameDisplacement;
            public Distribution speedRatio,acceleration;
        }
        private sealed class MotionCapture {
            private readonly double[] ratios=new double[4096],accelerations=new double[4096];
            private int samples,accelerationSamples,frozen,bodyId,bodyGeneration;
            private uint previousEpoch;
            private double maximumDisplacement,previousTime,lastUnstable;
            private Ball.Domain.V2 previousPosition,previousVelocity,previousAuthorityVelocity;
            private bool continuous,hasVelocity,hasAuthority;

            public void Sample(BallApplication app,int owner,double now,bool eligible)
            {
                Ball.Domain.Body body; Ball.Domain.V2 position;
                if(!app.TryProfileBodyPosition(owner,out body,out position)||!(body.Velocity.Length>.1f)) {
                    continuous=hasVelocity=hasAuthority=false; lastUnstable=now; return;
                }
                uint epoch=app.ProfileBodyPresentationEpoch(body.ExternalId);
                bool sameTracked=hasAuthority&&body.ExternalId==bodyId&&body.Generation==bodyGeneration&&epoch==previousEpoch;
                if(!sameTracked) { lastUnstable=now; continuous=hasVelocity=false; }
                else {
                    float speed=body.Velocity.Length,previousSpeed=previousAuthorityVelocity.Length;
                    double directionDot=(body.Velocity.X*previousAuthorityVelocity.X+body.Velocity.Y*previousAuthorityVelocity.Y)/(speed*previousSpeed);
                    if(directionDot<.98||Math.Abs(speed-previousSpeed)>Math.Max(.1,previousSpeed*.1)) {
                        lastUnstable=now; continuous=hasVelocity=false;
                    }
                }
                // Track each body's authoritative turns even while the local
                // scenario phase is excluded: the peer has its own clock.
                previousAuthorityVelocity=body.Velocity; hasAuthority=true;
                bodyId=body.ExternalId; bodyGeneration=body.Generation; previousEpoch=epoch;
                if(!eligible||now-lastUnstable<.6) { continuous=hasVelocity=false; return; }
                double delta=now-previousTime;
                bool sameLife=continuous&&sameTracked;
                if(sameLife&&delta>0&&delta<=.1&&samples<ratios.Length) {
                    var velocity=(position-previousPosition)/(float)delta;
                    double displacement=(position-previousPosition).Length;
                    double ratio=velocity.Length/body.Velocity.Length;
                    if(!double.IsNaN(ratio)&&!double.IsInfinity(ratio)) {
                        ratios[samples++]=ratio;
                        maximumDisplacement=Math.Max(maximumDisplacement,displacement);
                        if(ratio<.05) frozen++;
                        if(hasVelocity&&accelerationSamples<accelerations.Length)
                            accelerations[accelerationSamples++]=(velocity-previousVelocity).Length/delta;
                        previousVelocity=velocity; hasVelocity=true;
                    } else hasVelocity=false;
                } else hasVelocity=false;
                previousPosition=position; previousTime=now;
                continuous=true;
            }
            public MotionStatistics Report()
            {
                return new MotionStatistics { samples=samples,accelerationSamples=accelerationSamples,
                    frozenMovingFrames=frozen,maxFrameDisplacement=maximumDisplacement,
                    speedRatio=samples>0?Distribution.From(ratios,samples):null,
                    acceleration=accelerationSamples>0?Distribution.From(accelerations,accelerationSamples):null };
            }
        }
        private readonly double[] frames=new double[4096],pump=new double[4096],render=new double[4096],update=new double[4096];
        private readonly double[] sceneGaps=new double[4096],sceneQueues=new double[4096],stateSilences=new double[4096];
        private readonly double[] presentationDelays=new double[4096],ownLeads=new double[4096];
        private readonly MotionCapture ownMotion=new MotionCapture(),peerMotion=new MotionCapture();
        private readonly double[] inputResults=new double[4096],inputSendQueues=new double[4096],inputReceiveQueues=new double[4096],
            inputMailboxes=new double[4096],inputAuthorities=new double[4096],inputSimulations=new double[4096];
        private int inputSamples;
        private Ball.Network.RoomConnection profiledConnection;
        private BallApplication app;
        private ProfilerRecorder allocations;
        private int samples,peakBodies,peakFeeds,peakSkinned,firstGc,splitStage,errors,ownedMovementPredictionFrames;
        private bool running,measuring;
        private double started,measuredAt,lastFrame,allocated;
        private long firstReceived,firstSent,firstReceivedEnvelopes,firstSentEnvelopes;
        private uint firstTick,firstState;
        private uint previousState,previousBaseline;
        private double lastCommit;
        private int sceneCommits;
        private string folder;
        private int originalFrameRate;private bool frameRateOverridden;
        private Configuration configuration;
        private int peerVisibleFrames,peerMotionCommits,requestedSplitActions,previousMovementPhase = -1;
        private long submittedInputs,processedInputs,rejectedInputs;
        private long submittedControls,processedControls,rejectedControls;
        private int controlSamples;
        private long missingControlTimingSamples,controlTimingCapacityDrops;
        private readonly double[] controlResults=new double[4096],controlSendQueues=new double[4096],
            controlReceiveQueues=new double[4096],controlAuthorities=new double[4096];
        private Ball.Domain.V2 previousPeerCenter;
        private bool previousPeerVisible;
        private uint previousPeerState;
        private double movementStarted = -1;
        private int previousSleepTimeout;
        private bool sleepOverrideActive;
        private bool desktopProfile;
        private bool manualSession;
        private string configurationPath;
        private string manualReadyPath;
        private bool androidManualIntent;
        private readonly List<string> actionPhases=new List<string>();
        private int actionPhase=-1,actionEventFlags,actionTraceFrameCount,actionTraceBodyCount,actionTraceDroppedFrames;
        private int requestedSplitsAtFragmentLimit,requestedSplitsBelowMassThreshold,submittedFeedInputs,submittedStopInputs;
        private int observedOwnBirths,observedOwnRemovals,previousOwnCount=-1;
        private uint actionPreviousState;
        private double nextActionSplit;
        private RawFrame[] actionFrames;
        private RawBody[] actionBodies;
        private FeedFrameCapture feedCapture;
        private static readonly string[] ActionPhaseNames={"straight","split_spam","feed_to_mass_limit","invalid_split_spam",
            "center_stop","turn_90","turn_180","feed_held","straight_end"};
        private static readonly string[] SplitPhaseNames={"straight","split_births","coast"};
        private struct RawFrame {
            public double now,elapsed,measured,delta;
            public int phase,events,splitSerial,firstBody,bodyCount,ownCount,peerCount,largestOwn,largestPeer;
            public uint tick,state,baseline;
            public float commandX,commandY,cameraX,cameraY,cameraSize,cameraAspect;
            public int sceneViewMinX,sceneViewMinY,sceneViewMaxX,sceneViewMaxY;
            public bool centered,feed,sceneReady;
            public double bufferMillis,ownLeadMillis;
        }
        private struct RawBody {
            public int owner,id,life,renderLife,renderSpawn;
            public uint epoch,renderEpoch;
            public ulong visualIdentity;
            public bool active,rendered;
            public Ball.Domain.V2 authority,velocity,position;
            public float mass,radius,renderMass,renderRadius;
            public double renderTime,renderBornAt;
        }

        private static string ArgumentValue(string flag)
        {
            string[] args=Environment.GetCommandLineArgs(); int index=Array.IndexOf(args,flag);
            return index>=0&&index+1<args.Length&&!args[index+1].StartsWith("-")?args[index+1]:null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(Application.platform!=RuntimePlatform.Android) {
                if(Array.IndexOf(Environment.GetCommandLineArgs(),"-ballNetworkProfile")>=0)
                    new GameObject("NetworkApplicationProfile").AddComponent<NetworkApplicationProfile>();
                return;
            }
            using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
            using(var intent=activity.Call<AndroidJavaObject>("getIntent"))
                if(intent.Call<bool>("getBooleanExtra","ballNetworkProfile",false))
                    new GameObject("NetworkApplicationProfile").AddComponent<NetworkApplicationProfile>();
        }
        private async void Start()
        {
            folder=Application.persistentDataPath;
            desktopProfile=Application.platform!=RuntimePlatform.Android;
            if(desktopProfile) {
                Application.runInBackground=true;
                string output=ArgumentValue("-ballNetworkProfileOutput");
                if(!string.IsNullOrEmpty(output)) folder=Path.GetFullPath(output);
                configurationPath=ArgumentValue("-ballNetworkProfile");
            }
            Directory.CreateDirectory(folder);
            Application.logMessageReceived+=CountErrors;
            previousSleepTimeout=Screen.sleepTimeout;
            Screen.sleepTimeout=SleepTimeout.NeverSleep; sleepOverrideActive=true;
            string stage="configuration";
            try {
                if(!desktopProfile) {
                    using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                    using(var intent=activity.Call<AndroidJavaObject>("getIntent")) {
                        androidManualIntent=intent.Call<bool>("getBooleanExtra","ballManualPlay",false);
                        if(androidManualIntent) using(var files=activity.Call<AndroidJavaObject>("getFilesDir")) {
                            string privateFolder=files.Call<string>("getAbsolutePath");
                            configurationPath=Path.Combine(privateFolder,"network-manual-config.json");
                            manualReadyPath=Path.Combine(privateFolder,"network-manual-ready.json");
                            File.Delete(manualReadyPath);
                        }
                    }
                }
                if(manualReadyPath==null) manualReadyPath=Path.Combine(folder,"network-manual-ready.json");
                await Task.Delay(1800); app=FindObjectOfType<BallApplication>();
                string path=configurationPath??Path.Combine(folder,"network-profile-config.json");
                configuration=new Configuration();
                JsonUtility.FromJsonOverwrite(File.ReadAllText(path),configuration);
                File.Delete(path);
                // Older fixtures omit these fields. Keep their 5s warmup and
                // 30s sample window even on serializers that zero new fields.
                if(configuration!=null) {
                    if(configuration.warmupSeconds<=0) configuration.warmupSeconds=5;
                    if(configuration.measurementSeconds<=0) configuration.measurementSeconds=30;
                    if(string.IsNullOrEmpty(configuration.scenario)) configuration.peerOwnerSlot=-1;
                }
                if(configuration==null||configuration.admission==null||
                    (!desktopProfile&&configuration.manualPlay!=androidManualIntent)||
                    configuration.warmupSeconds<0||configuration.warmupSeconds>30||
                    configuration.measurementSeconds<5||configuration.measurementSeconds>30)
                    throw new InvalidDataException("Invalid profile configuration");
                if(configuration.targetFrameRate!=0)
                {
                    if(Array.IndexOf(AppearanceSettings.FrameRateValues,configuration.targetFrameRate)<0)throw new InvalidDataException("Invalid profile frame rate");
                    originalFrameRate=AppearanceSettings.TargetFrameRate;frameRateOverridden=true;AppearanceSettings.TargetFrameRate=configuration.targetFrameRate;
                }
                app.SetProfileWifiLatency(configuration.wifiLowLatency);
                app.SetProfileTrafficClass(configuration.udpTrafficClass);
                app.SetProfileCompactDeltas(configuration.compactDeltas);
                app.SetProfileTimedDatagrams(configuration.timedDatagrams);
                app.SetProfileGapReports(configuration.gapReports);
                app.SetProfileSmoothPresentation(configuration.smoothPresentation);
                app.SetProfileOwnedMovementPrediction(configuration.ownedMovementPrediction);
                app.SetProfileOwnedActionPrediction(configuration.ownedActionPrediction);
                if(!configuration.manualPlay&&(configuration.scenario=="dual-actions"||configuration.scenario=="split-flight")) {
                    // Record values without formatting or file I/O during the
                    // sample. At most 32 selected-owner slots are retained per
                    // frame, including inactive slots to close life histories.
                    int capacity=Math.Min(8192,(int)Math.Ceiling((configuration.warmupSeconds+configuration.measurementSeconds+5)*120));
                    actionFrames=new RawFrame[capacity]; actionBodies=new RawBody[capacity*32];
                }
                stage="room_connection";
                app.ProfileInput.SetProfileCommand(new Ball.Domain.PlayerCommand { TargetRelativeFeed=true });
                await app.EnterProfileRoom(configuration.admission);
                if(configuration.manualPlay) {
                    var connection=app.ProfileConnection;
                    if(connection==null||!connection.IsConnected||!connection.Scene.Ready||app.Route!=AppRoute.Gameplay)
                        throw new InvalidOperationException("manual_room_not_connected");
                    app.ProfileInput.ReleaseProfileControl();
                    manualSession=true;
                    File.WriteAllText(manualReadyPath,JsonUtility.ToJson(new ManualReady {
                        manualPlay=true,route=app.Route.ToString(),roomId=connection.Scene.RoomId,
                        connected=connection.IsConnected,usesUdp=connection.UsesUdp,
                        ownedMovementPrediction=connection.OwnedPredictionEnabled,ownedActionPrediction=connection.ActionBirthsEnabled,
                        controlledSlot=connection.Scene.ControlledSlot,serverTick=connection.Scene.ServerTick,
                        interactionSchedule=(int)connection.Scene.Config.Interactions,decayPolicy=(int)connection.Scene.Config.Decay
                    },true));
                    Debug.Log("BALL_NETWORK_PROFILE MANUAL_READY");
                    return;
                }
                stage="sampling_setup";
                if(configuration.traceFeeds) feedCapture=new FeedFrameCapture();
                profiledConnection=app.ProfileConnection;
                profiledConnection.InputProcessed+=CaptureInputTiming;
                profiledConnection.InputSubmitted+=CaptureInputSubmission;
                profiledConnection.ControlProcessed+=CaptureControlTiming;
                profiledConnection.ControlSubmitted+=CaptureControlSubmission;
                allocations=ProfilerRecorder.StartNew(ProfilerCategory.Memory,"GC Allocated In Frame",1);
                started=Time.realtimeSinceStartupAsDouble; running=true;
            } catch(Exception error) {
                RestoreSleepTimeout();
                // Never serialize the admission/configuration. Redact opaque
                // tokens from exception text before saving diagnostic detail.
                string safeMessage=error.Message??string.Empty;
                if(configuration?.admission!=null&&!string.IsNullOrEmpty(configuration.admission.ticket))
                    safeMessage=safeMessage.Replace(configuration.admission.ticket,"<redacted>");
                safeMessage=System.Text.RegularExpressions.Regex.Replace(safeMessage,@"[A-Za-z0-9_-]{20,}","<redacted>");
                if(safeMessage.Length>512) safeMessage=safeMessage.Substring(0,512);
                var report=new Report { failure="profile_start_failed",failureType=error.GetType().Name,
                    failureStage=stage,failureMessage=safeMessage,failureStack=error.StackTrace??string.Empty };
                File.WriteAllText(Path.Combine(folder,"network-profile-report.json"),JsonUtility.ToJson(report,true));
                Debug.LogError("BALL_NETWORK_PROFILE FAILED profile_start_failed stage="+stage+" type="+report.failureType+
                    " message="+safeMessage+"\n"+report.failureStack); Application.Quit(1);
            }
        }
        private void Update()
        {
            if(manualSession) {
                if(app==null||app.Route!=AppRoute.Gameplay) {
                    ReleaseManualSession();
                    Destroy(gameObject);
                }
                return;
            }
            if(!running) return;
            double seconds=Time.realtimeSinceStartupAsDouble-started;
            try {
            if(configuration.scenario=="feed-flight") {
                var direction=seconds<configuration.warmupSeconds+10?new Ball.Domain.V2(1,0):
                    seconds<configuration.warmupSeconds+20?new Ball.Domain.V2(0,1):new Ball.Domain.V2(-1,0);
                app.ProfileInput.SetTouchDirection(direction,false);
                app.ProfileInput.FeedHeld=seconds>=configuration.warmupSeconds;
                return;
            }
            if(configuration.scenario=="dual-actions") { DriveDualActions(seconds); return; }
            if(configuration.scenario=="split-flight") { DriveSplitFlight(seconds); return; }
            if(configuration.scenario=="dual-movement"||configuration.scenario=="dual-jitter") { DriveDualMovement(seconds); return; }
            app.ProfileInput.SetTouchDirection(new Ball.Domain.V2((float)Math.Cos(seconds*.11),(float)Math.Sin(seconds*.11)),false);
            int stage=Math.Min(4,(int)seconds);
            if(stage>splitStage) { splitStage=stage; requestedSplitActions++; app.ProfileInput.QueueProfileSplit(); }
            app.ProfileInput.FeedHeld=seconds>=5;
            } finally {
                var source=app.ProfileInput;
                source.SetProfileCommand(new Ball.Domain.PlayerCommand { Direction=source.TouchDirection,
                    CenteredFeed=source.TouchCentered,TargetRelativeFeed=source.TargetRelativeFeed,
                    KeepLastDirection=source.KeepLastDirection,Feed=source.FeedHeld });
            }
        }
        private void DriveSplitFlight(double seconds)
        {
            actionEventFlags=0; app.ProfileInput.FeedHeld=false;
            if(seconds<configuration.warmupSeconds) {
                var scene=app.ProfileConnection.Scene; Ball.Domain.V2 center=new Ball.Domain.V2(); float mass=0;
                foreach(var body in scene.Bodies) if(body.Active&&body.Owner==scene.ControlledSlot) { center+=body.Position*body.Mass; mass+=body.Mass; }
                if(mass>0) center/=mass;
                var target=new Ball.Domain.V2(125,125)-center;
                app.ProfileInput.SetTouchDirection(target.Length>4?target.Normalized:new Ball.Domain.V2(),target.Length<=4);
                return;
            }
            double t=seconds-configuration.warmupSeconds;
            int phase=t<2?0:requestedSplitActions<4?1:2;
            if(phase!=actionPhase) { actionPhase=phase; actionEventFlags|=1; actionPhases.Add(SplitPhaseNames[phase]); }
            app.ProfileInput.SetTouchDirection(new Ball.Domain.V2(1,0),false);
            if(requestedSplitActions<4&&t>=2+requestedSplitActions*3) {
                requestedSplitActions++; actionEventFlags|=2; app.ProfileInput.QueueProfileSplit();
            }
        }
        private void DriveDualActions(double seconds)
        {
            actionEventFlags=0;
            if(seconds<configuration.warmupSeconds) {
                var scene=app.ProfileConnection.Scene;
                Ball.Domain.V2 center=new Ball.Domain.V2(); float mass=0;
                foreach(var body in scene.Bodies) if(body.Active&&body.Owner==scene.ControlledSlot) {
                    center+=body.Position*body.Mass; mass+=body.Mass;
                }
                if(mass>0) center/=mass;
                var target=new Ball.Domain.V2(125,125)-center;
                app.ProfileInput.SetTouchDirection(target.Length>4?target.Normalized:new Ball.Domain.V2(),target.Length<=4);
                app.ProfileInput.FeedHeld=false;
                return;
            }
            double t=seconds-configuration.warmupSeconds;
            int phase=t<2?0:t<4?1:t<8?2:t<12?3:t<15?4:t<19?5:t<23?6:t<27?7:8;
            if(phase!=actionPhase) { actionPhase=phase; actionEventFlags|=1; actionPhases.Add(ActionPhaseNames[phase]); }
            var direction=phase==4?new Ball.Domain.V2():phase==5?new Ball.Domain.V2(0,1):
                phase==6?new Ball.Domain.V2(0,-1):new Ball.Domain.V2(1,0);
            app.ProfileInput.SetTouchDirection(direction,phase==4);
            app.ProfileInput.FeedHeld=phase==2||phase==7;
            if((phase==1||phase==3)&&t>=nextActionSplit) {
                nextActionSplit=t+(phase==1?.8:.16); requestedSplitActions++; actionEventFlags|=2;
                var scene=app.ProfileConnection.Scene; int count=0; bool massEligible=false;
                foreach(var body in scene.Bodies) if(body.Active&&body.Owner==scene.ControlledSlot) {
                    count++; if(body.Mass>36) massEligible=true;
                }
                if(count>=16) requestedSplitsAtFragmentLimit++;
                if(!massEligible) requestedSplitsBelowMassThreshold++;
                // These are observations, never a client-side rejection. All
                // requested actions still enter the authoritative input path.
                app.ProfileInput.QueueProfileSplit();
            }
        }
        private void DriveDualMovement(double seconds)
        {
            var scene=app.ProfileConnection.Scene;
            Ball.Domain.V2 center=new Ball.Domain.V2(); float mass=0;
            foreach(var body in scene.Bodies) if(body.Active&&body.Owner==scene.ControlledSlot) {
                center+=body.Position*body.Mass; mass+=body.Mass;
            }
            if(mass>0) center/=mass;
            var rendezvous=new Ball.Domain.V2(125,125)-center;
            if(movementStarted<0&&(seconds<configuration.warmupSeconds||rendezvous.Length>4)) {
                app.ProfileInput.SetTouchDirection(rendezvous.Length>4?rendezvous.Normalized:new Ball.Domain.V2(),rendezvous.Length<=4);
                app.ProfileInput.FeedHeld=false;
                return;
            }
            if(movementStarted<0) movementStarted=seconds;
            if(configuration.scenario=="dual-jitter") {
                int steadyPhase=(int)((seconds-movementStarted)/12);
                app.ProfileInput.SetTouchDirection(new Ball.Domain.V2(steadyPhase%2==0?1:-1,0),false);
                app.ProfileInput.FeedHeld=false;
                return;
            }
            int phase=(int)((seconds-movementStarted)%12)/2;
            var direction=phase==0||phase==4?new Ball.Domain.V2(1,0):
                phase==2?new Ball.Domain.V2(-1,0):phase==3?new Ball.Domain.V2(0,1):new Ball.Domain.V2();
            app.ProfileInput.SetTouchDirection(direction,phase==1||phase==5);
            app.ProfileInput.FeedHeld=phase==4;
            if(phase!=previousMovementPhase) {
                previousMovementPhase=phase;
                if(phase==3) { requestedSplitActions++; app.ProfileInput.QueueProfileSplit(); }
            }
        }
        private void LateUpdate()
        {
            if(!running) return;
            var connection=app.ProfileConnection;
            if(connection==null||connection.Failure!=null)
            {
                string reason=connection==null?"profile_connection_lost":connection.Failure;
                Finish(string.IsNullOrEmpty(reason)?"profile_connection_lost":reason);
                return;
            }
            double now=Time.realtimeSinceStartupAsDouble;
            if(feedCapture!=null) feedCapture.Sample(app,now-started,
                configuration.scenario=="feed-flight"?(int)Math.Max(-1,Math.Floor((now-started-configuration.warmupSeconds)/10)):actionPhase);
            if(configuration.scenario=="dual-actions"||configuration.scenario=="split-flight") CaptureActionFrame(now,connection);
            if(now-started<configuration.warmupSeconds) return;
            if(!measuring) {
                measuring=true; measuredAt=lastFrame=now; firstGc=GC.CollectionCount(0);
                firstReceived=connection.ReceivedBytes; firstSent=connection.SentBytes;
                firstReceivedEnvelopes=connection.ReceivedEnvelopes; firstSentEnvelopes=connection.SentEnvelopes;
                firstTick=connection.Scene.ServerTick; firstState=connection.Scene.StateId;
                previousState=firstState; previousBaseline=connection.Scene.BaselineId; lastCommit=now;
                return;
            }
            if(samples==frames.Length) { Finish("profile_sample_capacity"); return; }
            frames[samples]=(now-lastFrame)*1000; lastFrame=now;
            stateSilences[samples]=connection.StateSilenceMillis;
            if(connection.Scene.StateId!=previousState || connection.Scene.BaselineId!=previousBaseline) {
                if(connection.Scene.BaselineId==previousBaseline && sceneCommits<sceneGaps.Length) {
                    sceneGaps[sceneCommits]=(now-lastCommit)*1000;
                    sceneQueues[sceneCommits]=connection.LastSceneQueueMillis; sceneCommits++;
                }
                previousState=connection.Scene.StateId; previousBaseline=connection.Scene.BaselineId; lastCommit=now;
            }
            pump[samples]=app.NetworkPumpMillis; render[samples]=app.NetworkRenderMillis; update[samples]=app.NetworkUpdateMillis;
            presentationDelays[samples]=app.ProfilePresentationDelayMillis;
            ownLeads[samples]=app.ProfileOwnLeadMillis;
            if(app.ProfileOwnedPredictionActive) ownedMovementPredictionFrames++;
            bool motionEligible=configuration.scenario=="dual-jitter"&&movementStarted>=0&&
                (now-started-movementStarted)%12>.6;
            ownMotion.Sample(app,connection.Scene.ControlledSlot,now,motionEligible);
            peerMotion.Sample(app,configuration.peerOwnerSlot,now,motionEligible);
            if(allocations.Valid) allocated+=allocations.LastValue;
            samples++;
            int bodies=0,feeds=0;
            int peerBodies=0; Ball.Domain.V2 peerCenter=new Ball.Domain.V2(); float peerMass=0;
            foreach(var body in connection.Scene.Bodies) if(body.Active) {
                bodies++;
                if(configuration.peerOwnerSlot>=0&&body.Owner==configuration.peerOwnerSlot) {
                    peerBodies++; peerCenter+=body.Position*body.Mass; peerMass+=body.Mass;
                }
            }
            if(peerBodies>0) {
                peerVisibleFrames++; peerCenter/=peerMass;
                if(previousPeerVisible&&connection.Scene.StateId!=previousPeerState&&
                    (peerCenter-previousPeerCenter).LengthSquared>.000001f) peerMotionCommits++;
                previousPeerCenter=peerCenter;
            }
            previousPeerVisible=peerBodies>0; previousPeerState=connection.Scene.StateId;
            for(int i=connection.Scene.Config.FoodCount;i<connection.Scene.Pellets.Length;i++) if(connection.Scene.Pellets[i].Active) feeds++;
            peakBodies=Math.Max(peakBodies,bodies); peakFeeds=Math.Max(peakFeeds,feeds);
            peakSkinned=Math.Max(peakSkinned,app.ProfileVisibleSkinBodies);
            if(now-measuredAt>=configuration.measurementSeconds) Finish(errors==0?null:"runtime_errors");
        }
        private async void Finish(string failure)
        {
            running=false;
            RestoreSleepTimeout();
            var connection=app.ProfileConnection;
            double duration=Time.realtimeSinceStartupAsDouble-measuredAt;
            if(failure==null&&(rejectedInputs!=0||rejectedControls!=0)) failure="command_rejected";
            var report=new Report {
                targetFrameRate=configuration.targetFrameRate,passed=failure==null&&samples>0&&rejectedInputs==0&&rejectedControls==0,failure=failure,device=SystemInfo.deviceModel,
                roomId=configuration.admission.roomId,scenario=configuration.scenario,
                controlledSlot=connection?.Scene.ControlledSlot??-1,peerOwnerSlot=configuration.peerOwnerSlot,
                peerVisibleFrames=peerVisibleFrames,peerMotionCommits=peerMotionCommits,requestedSplitActions=requestedSplitActions,
                submittedInputs=submittedInputs,processedInputs=processedInputs,rejectedInputs=rejectedInputs,
                independentControls=connection!=null&&connection.IndependentControlsEnabled,
                submittedControls=submittedControls,processedControls=processedControls,rejectedControls=rejectedControls,
                controlSamples=controlSamples,missingControlTimingSamples=missingControlTimingSamples,
                controlTimingCapacityDrops=controlTimingCapacityDrops,
                inputResultScope=connection!=null&&connection.IndependentControlsEnabled?"reliable_split_actions_only":"legacy_combined_movement_feed_split",
                controlResultScope="independent_latest_held_state; sequence gaps do not acknowledge FIFO splits",
                timingScope="Application execution confirmation, including local queues and authority processing; not link RTT. Distributions are absent without timing samples. Control/input counters and timings include warmup; frame statistics use only the measurement window.",
                graphicsApi=SystemInfo.graphicsDeviceType.ToString(),width=Screen.width,height=Screen.height,
                samples=samples,measuredSeconds=duration,framesPerSecond=samples/duration,
                peakVisibleBodies=peakBodies,peakVisibleFeeds=peakFeeds,peakSkinnedBodies=peakSkinned,gcCollections=GC.CollectionCount(0)-firstGc,
                gcRecorderValid=allocations.Valid,managedAllocatedBytesPerFrameMean=samples>0?allocated/samples:0,
                smoothPresentation=configuration.smoothPresentation,
                actionTraceFile=configuration.scenario=="dual-actions"||configuration.scenario=="split-flight"?"network-profile-actions.csv":null,
                actionTraceFrames=actionTraceFrameCount,actionTraceRows=actionTraceBodyCount,actionTraceDroppedFrames=actionTraceDroppedFrames,
                requestedSplitsAtFragmentLimit=requestedSplitsAtFragmentLimit,requestedSplitsBelowMassThreshold=requestedSplitsBelowMassThreshold,
                submittedFeedInputs=submittedFeedInputs,submittedStopInputs=submittedStopInputs,
                observedOwnBirths=observedOwnBirths,observedOwnRemovals=observedOwnRemovals,actionPhasesVisited=actionPhases.ToArray(),
                feedTraceFile=feedCapture==null?null:"network-profile-feeds.csv",
                feedTraceFrames=feedCapture?.Frames??0,feedTraceRows=feedCapture?.Count??0,feedTraceDroppedRows=feedCapture?.Dropped??0,
                ownMotion=ownMotion.Report(),peerMotion=peerMotion.Report(),
                firstTick=firstTick,lastTick=connection?.Scene.ServerTick??0,firstState=firstState,lastState=connection?.Scene.StateId??0,
                receivedBytes=(connection?.ReceivedBytes??0)-firstReceived,sentBytes=(connection?.SentBytes??0)-firstSent,
                receivedEnvelopes=(connection?.ReceivedEnvelopes??0)-firstReceivedEnvelopes,sentEnvelopes=(connection?.SentEnvelopes??0)-firstSentEnvelopes,
                usesUdp=connection?.UsesUdp??false,udpRetransmissions=connection?.UdpRetransmissions??0,udpReceivedFragments=connection?.UdpReceivedFragments??0,
                ownedMovementPrediction=connection?.OwnedPredictionEnabled??false,ownedMovementPredictionFrames=ownedMovementPredictionFrames,
                ownedActionPrediction=connection?.ActionBirthsEnabled??false,claimedActionVisuals=app.ProfileClaimedActionVisuals,
                packedOwnedPhysics=connection?.PackedOwnedPhysicsEnabled??false,
                interactionSchedule=(int)(connection?.Scene.Config?.Interactions??Ball.Domain.InteractionSchedule.LegacyGlobal),
                decayPolicy=(int)(connection?.Scene.Config?.Decay??Ball.Domain.DecayPolicy.Legacy),
                wifiLockHeld=app.NetworkWifiLockHeld,wifiLockMode=app.NetworkWifiLockMode,
                udpTrafficClass=connection?.UdpTrafficClass??0,
                udpFastRetransmissions=connection?.UdpFastRetransmissions??0,udpRtoMillis=connection?.UdpRetryTimeoutMillis??0,
                udpSmoothedRttMillis=connection?.UdpSmoothedRttMillis??0,udpEchoSamples=connection?.UdpEchoRoundTripSamples??0,
                udpTimingEnabled=connection?.UdpTimingEnabled??false,
                udpGapReportsEnabled=connection?.UdpGapReportsEnabled??false,udpExplicitGapRequests=connection?.UdpExplicitGapRequests??0,
                latestStatesReceived=connection?.LatestStatesReceived??0,latestStatesCompacted=connection?.LatestStatesCompacted??0,
                skippedStates=connection?.Scene.SkippedStates??0,
                compactEntityUpdates=connection?.CompactEntityUpdates??0,compactDeltas=connection?.CompactDeltas??false,
                baselineCommits=connection?.BaselineCommits??0,sceneCommits=sceneCommits,
                inputSamples=inputSamples,
                scope=(desktopProfile?"macOS development player":"Android IL2CPP development player")+", actual room client and application render path. Transport addresses come from the admission fixture. Peer visibility counts authoritative AOI bodies. ownMotion/peerMotion are historical steady-state metrics only: dual-jitter excludes 0.6s after turns, pauses over 100ms and body life changes. dual-actions and split-flight retain every LateUpdate in raw CSV, including warmup, action frames and inactive selected-owner slots. Authority life/epoch and actual rendered life/epoch/mass are separate. The rendered flag records visible submitted geometry; delayed bodies may still be inactive in the latest authority or not yet visible before verified epoch birth. render_born_at comes from the first verified epoch observation for canonical AOI bodies, or the local shared-kernel action execution clock for predicted births; it is not universally a server-confirmed birth timestamp. No action-window or slow-frame exclusion is applied to raw traces. Action eligibility counters describe the client's last observed mass/count, not authoritative action results. Frame intervals include pacing; renderSubmitMillis excludes GPU execution. GC counter validity is explicit."
            };
            if(samples>0) { report.frameIntervalMillis=Distribution.From(frames,samples); report.pumpMillis=Distribution.From(pump,samples);
                report.renderSubmitMillis=Distribution.From(render,samples); report.applicationUpdateMillis=Distribution.From(update,samples);
                report.stateSilenceMillis=Distribution.From(stateSilences,samples);
                report.presentationDelayMillis=Distribution.From(presentationDelays,samples);
                report.ownLeadMillis=Distribution.From(ownLeads,samples); }
            if(sceneCommits>0) { report.sceneCommitGapMillis=Distribution.From(sceneGaps,sceneCommits);
                report.sceneQueueMillis=Distribution.From(sceneQueues,sceneCommits); }
            if(inputSamples>0) { report.inputResultMillis=Distribution.From(inputResults,inputSamples);
                report.inputSendQueueMillis=Distribution.From(inputSendQueues,inputSamples);
                report.inputReceiveQueueMillis=Distribution.From(inputReceiveQueues,inputSamples);
                report.inputMailboxMillis=Distribution.From(inputMailboxes,inputSamples);
                report.inputAuthorityMillis=Distribution.From(inputAuthorities,inputSamples);
                report.inputSimulationMillis=Distribution.From(inputSimulations,inputSamples); }
            if(controlSamples>0) { report.controlResultMillis=Distribution.From(controlResults,controlSamples);
                report.controlSendQueueMillis=Distribution.From(controlSendQueues,controlSamples);
                report.controlReceiveQueueMillis=Distribution.From(controlReceiveQueues,controlSamples);
                report.controlAuthorityMillis=Distribution.From(controlAuthorities,controlSamples); }
            if(profiledConnection!=null) { profiledConnection.ControlProcessed-=CaptureControlTiming;
                profiledConnection.ControlSubmitted-=CaptureControlSubmission; }
            if(profiledConnection!=null) profiledConnection.InputProcessed-=CaptureInputTiming;
            if(profiledConnection!=null) profiledConnection.InputSubmitted-=CaptureInputSubmission;
            allocations.Dispose();
            if(configuration.scenario=="dual-actions"||configuration.scenario=="split-flight") WriteActionTrace();
            if(feedCapture!=null) feedCapture.Write(Path.Combine(folder,"network-profile-feeds.csv"));
            File.WriteAllText(Path.Combine(folder,"network-profile-report.json"),JsonUtility.ToJson(report,true));
            Capture();
            Debug.Log("BALL_NETWORK_PROFILE "+(report.passed?"PASSED":"FAILED")+" samples="+samples+" peak_bodies="+peakBodies);
            await Task.Delay(800);
            if(desktopProfile) Application.Quit(report.passed?0:1); else app.ShowHome();
        }
        private void CountErrors(string message,string stack,LogType type)
        { if(type==LogType.Error||type==LogType.Exception) errors++; }
        private void CaptureActionFrame(double now,Ball.Network.RoomConnection connection)
        {
            if(actionFrames==null||actionTraceFrameCount>=actionFrames.Length) { actionTraceDroppedFrames++; return; }
            var scene=connection.Scene;
            var camera=app.ProfileCamera; var cameraPosition=camera.transform.position;
            var sceneView=scene.View;
            var input=app.ProfileInput.ProfileCommand;
            var frame=new RawFrame { now=now,elapsed=now-started,measured=now-started-configuration.warmupSeconds,
                delta=actionTraceFrameCount==0?0:now-actionFrames[actionTraceFrameCount-1].now,
                phase=actionPhase,events=actionEventFlags,splitSerial=requestedSplitActions,firstBody=actionTraceBodyCount,
                tick=scene.ServerTick,state=scene.StateId,baseline=scene.BaselineId,
                commandX=input.Direction.X,commandY=input.Direction.Y,centered=input.CenteredFeed,feed=input.Feed,
                cameraX=cameraPosition.x,cameraY=cameraPosition.y,cameraSize=camera.orthographicSize,cameraAspect=camera.aspect,
                sceneReady=scene.Ready,sceneViewMinX=sceneView==null?0:sceneView.MinX,sceneViewMinY=sceneView==null?0:sceneView.MinY,
                sceneViewMaxX=sceneView==null?0:sceneView.MaxX,sceneViewMaxY=sceneView==null?0:sceneView.MaxY,
                bufferMillis=app.ProfilePresentationDelayMillis,ownLeadMillis=app.ProfileOwnLeadMillis,
                largestOwn=-1,largestPeer=-1 };
            float ownLargest=0,peerLargest=0;
            for(int index=0;index<scene.Bodies.Length;index++) {
                int owner=index/16;
                if(owner!=scene.ControlledSlot&&owner!=configuration.peerOwnerSlot) continue;
                var body=scene.Bodies[index]; Ball.Network.NetworkPresentation.BodyPresentationSample visual; float visualRadius;
                bool rendered=app.TryProfileBodyVisual(index,out visual,out visualRadius);
                actionBodies[actionTraceBodyCount++]=new RawBody { owner=owner,id=index,life=body.Generation,
                    epoch=app.ProfileBodyPresentationEpoch(index),active=body.Active,rendered=rendered,
                    authority=body.Position,velocity=body.Velocity,position=visual.Position,mass=body.Mass,radius=body.Active?body.Radius:0,
                    renderLife=rendered?visual.LifeGeneration:0,renderEpoch=rendered?visual.Epoch:0,
                    renderSpawn=rendered?visual.SpawnVersion:0,renderMass=rendered?visual.Mass:0,renderRadius=visualRadius,
                    renderTime=app.ProfileBodyRenderTime(owner),renderBornAt=rendered?visual.BornAt:-1 };
                actionBodies[actionTraceBodyCount-1].visualIdentity=visual.VisualIdentity;
                if(!body.Active) continue;
                if(owner==scene.ControlledSlot) { frame.ownCount++; if(body.Mass>ownLargest) { ownLargest=body.Mass; frame.largestOwn=index; } }
                else { frame.peerCount++; if(body.Mass>peerLargest) { peerLargest=body.Mass; frame.largestPeer=index; } }
            }
            frame.bodyCount=actionTraceBodyCount-frame.firstBody;
            actionFrames[actionTraceFrameCount++]=frame;
            if(scene.StateId!=actionPreviousState) {
                if(previousOwnCount>=0) {
                    if(frame.ownCount>previousOwnCount) observedOwnBirths+=frame.ownCount-previousOwnCount;
                    else observedOwnRemovals+=previousOwnCount-frame.ownCount;
                }
                previousOwnCount=frame.ownCount; actionPreviousState=scene.StateId;
            }
        }
        private void WriteActionTrace()
        {
            using(var writer=new StreamWriter(Path.Combine(folder,"network-profile-actions.csv"),false,new System.Text.UTF8Encoding(false),65536)) {
                writer.WriteLine("frame,elapsed_seconds,measurement_seconds,delta_seconds,phase,event_flags_1_phase_enter_2_split_request,split_request_serial,command_x,command_y,centered,feed,server_tick,state,baseline,own_count,peer_count,largest_own_slot,largest_peer_slot,owner,body_slot,life,presentation_epoch,active,rendered,authority_x,authority_y,authority_vx,authority_vy,mass,radius,render_x,render_y,camera_x,camera_y,camera_size,buffer_ms,own_lead_ms,render_life,render_epoch,render_mass,render_radius,render_spawn_version,render_time_seconds,render_born_at,visual_identity,camera_aspect,scene_view_min_x,scene_view_min_y,scene_view_max_x,scene_view_max_y,scene_ready");
                for(int index=0;index<actionTraceFrameCount;index++) {
                    var frame=actionFrames[index];
                    for(int n=frame.firstBody;n<frame.firstBody+frame.bodyCount;n++) {
                        var body=actionBodies[n];
                        writer.Write(index); Csv(writer,frame.elapsed); Csv(writer,frame.measured); Csv(writer,frame.delta);
                        Csv(writer,frame.phase<0?"warmup":configuration.scenario=="split-flight"?SplitPhaseNames[frame.phase]:ActionPhaseNames[frame.phase]); Csv(writer,frame.events); Csv(writer,frame.splitSerial);
                        Csv(writer,frame.commandX); Csv(writer,frame.commandY); Csv(writer,frame.centered?1:0); Csv(writer,frame.feed?1:0);
                        Csv(writer,frame.tick); Csv(writer,frame.state); Csv(writer,frame.baseline); Csv(writer,frame.ownCount); Csv(writer,frame.peerCount);
                        Csv(writer,frame.largestOwn); Csv(writer,frame.largestPeer); Csv(writer,body.owner); Csv(writer,body.id);
                        Csv(writer,body.life); Csv(writer,body.epoch); Csv(writer,body.active?1:0); Csv(writer,body.rendered?1:0);
                        Csv(writer,body.authority.X); Csv(writer,body.authority.Y); Csv(writer,body.velocity.X); Csv(writer,body.velocity.Y);
                        Csv(writer,body.mass); Csv(writer,body.radius); Csv(writer,body.position.X); Csv(writer,body.position.Y);
                        Csv(writer,frame.cameraX); Csv(writer,frame.cameraY); Csv(writer,frame.cameraSize);
                        Csv(writer,frame.bufferMillis); Csv(writer,frame.ownLeadMillis);
                        Csv(writer,body.renderLife); Csv(writer,body.renderEpoch); Csv(writer,body.renderMass); Csv(writer,body.renderRadius);
                        Csv(writer,body.renderSpawn); Csv(writer,body.renderTime); Csv(writer,body.renderBornAt); Csv(writer,body.visualIdentity.ToString(CultureInfo.InvariantCulture));
                        Csv(writer,frame.cameraAspect); Csv(writer,frame.sceneViewMinX); Csv(writer,frame.sceneViewMinY);
                        Csv(writer,frame.sceneViewMaxX); Csv(writer,frame.sceneViewMaxY); Csv(writer,frame.sceneReady?1:0); writer.WriteLine();
                    }
                }
            }
        }
        private static void Csv(TextWriter writer,double value) { writer.Write(','); writer.Write(value.ToString("R",CultureInfo.InvariantCulture)); }
        private static void Csv(TextWriter writer,string value) { writer.Write(','); writer.Write(value); }
        private void CaptureInputTiming(Ball.Network.V1.InputResult result)
        {
            if(!running) return;
            if(result.Result=="processed") processedInputs++;
            else if(result.Result!="superseded") rejectedInputs++;
            if(!running||result.Result!="processed"||inputSamples==inputResults.Length) return;
            var connection=profiledConnection;
            inputResults[inputSamples]=connection.LastInputResultLatencyMillis;
            inputSendQueues[inputSamples]=connection.LastInputSendQueueMillis;
            inputReceiveQueues[inputSamples]=connection.LastInputReceiveQueueMillis;
            inputMailboxes[inputSamples]=connection.LastInputMailboxMillis;
            inputAuthorities[inputSamples]=connection.LastInputQueueMillis;
            inputSimulations[inputSamples]=connection.LastInputSimulationMillis;
            inputSamples++;
        }
        private void CaptureInputSubmission(Ball.Network.V1.InputFrame input)
        { if(running) { submittedInputs++; if(input.FeedHeld) submittedFeedInputs++;
                if(input.CenteredFeed&&input.DirectionX==0&&input.DirectionY==0) submittedStopInputs++; } }
        private void CaptureControlSubmission(Ball.Network.V1.ControlFrame control)
        {
            if(!running) return;
            submittedControls++;
            if(control.FeedHeld) submittedFeedInputs++;
            if(control.Steering==Ball.Network.V1.SteeringIntent.Stop) submittedStopInputs++;
        }
        private void CaptureControlTiming(Ball.Network.V1.ControlResult result)
        {
            if(!running) return;
            if(result.Result=="processed") processedControls++;
            else if(result.Result!="superseded") rejectedControls++;
            if(result.Result!="processed") return;
            if(!profiledConnection.LastControlTimingAvailable) { missingControlTimingSamples++; return; }
            if(controlSamples==controlResults.Length) { controlTimingCapacityDrops++; return; }
            controlResults[controlSamples]=profiledConnection.LastControlResultLatencyMillis;
            controlSendQueues[controlSamples]=profiledConnection.LastControlSendQueueMillis;
            controlReceiveQueues[controlSamples]=profiledConnection.LastControlReceiveQueueMillis;
            controlAuthorities[controlSamples]=profiledConnection.LastControlQueueMillis; controlSamples++;
        }
        private void RestoreSleepTimeout()
        { if(sleepOverrideActive) { Screen.sleepTimeout=previousSleepTimeout; sleepOverrideActive=false; }
          if(frameRateOverridden){AppearanceSettings.TargetFrameRate=originalFrameRate;frameRateOverridden=false;} }
        private void ReleaseManualSession()
        {
            if(!manualSession) return;
            manualSession=false;
            if(app!=null) app.ProfileInput.ReleaseProfileControl();
            RestoreSleepTimeout();
        }
        private void OnDestroy() { ReleaseManualSession(); RestoreSleepTimeout(); Application.logMessageReceived-=CountErrors; allocations.Dispose();
            if(profiledConnection!=null) { profiledConnection.ControlProcessed-=CaptureControlTiming;
                profiledConnection.ControlSubmitted-=CaptureControlSubmission; }
            if(profiledConnection!=null) { profiledConnection.InputProcessed-=CaptureInputTiming;
                profiledConnection.InputSubmitted-=CaptureInputSubmission; } }

        private void Capture()
        {
            var canvas=GameObject.Find("ApplicationUI").GetComponent<Canvas>();
            var cameraObject=new GameObject("NetworkProfileCapture",typeof(Camera));
            var camera=cameraObject.GetComponent<Camera>(); camera.CopyFrom(app.ProfileCamera); camera.enabled=false;
            camera.transform.SetPositionAndRotation(app.ProfileCamera.transform.position,app.ProfileCamera.transform.rotation);
            var target=RenderTexture.GetTemporary(Screen.width,Screen.height,24);
            var previous=RenderTexture.active;
            var pixels=new Texture2D(Screen.width,Screen.height,TextureFormat.RGB24,false);
            var mode=canvas.renderMode; var oldCamera=canvas.worldCamera; float oldPlane=canvas.planeDistance;
            try {
                canvas.renderMode=RenderMode.ScreenSpaceCamera; canvas.worldCamera=camera; canvas.planeDistance=5;
                camera.targetTexture=target; Canvas.ForceUpdateCanvases(); camera.Render();
                RenderTexture.active=target; pixels.ReadPixels(new Rect(0,0,target.width,target.height),0,0); pixels.Apply();
                File.WriteAllBytes(Path.Combine(folder,"network-profile.png"),pixels.EncodeToPNG());
            } finally {
                canvas.renderMode=mode; canvas.worldCamera=oldCamera; canvas.planeDistance=oldPlane;
                RenderTexture.active=previous; camera.targetTexture=null; RenderTexture.ReleaseTemporary(target);
                Destroy(pixels); Destroy(cameraObject);
            }
        }
    }
}
#endif
