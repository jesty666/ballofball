#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using Unity.Profiling;

namespace Ball.Runtime
{
    [DefaultExecutionOrder(-100)]
    public sealed class NetworkApplicationProfile : MonoBehaviour
    {
        [Serializable] private sealed class Configuration { public TicketDto admission; public bool wifiLowLatency = true; public int udpTrafficClass; public bool compactDeltas = true; public bool timedDatagrams = true; public bool gapReports; }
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
            public string failure,device,graphicsApi,scope;
            public int width,height,samples,peakVisibleBodies,peakVisibleFeeds,peakSkinnedBodies,gcCollections;
            public double measuredSeconds,framesPerSecond,managedAllocatedBytesPerFrameMean;
            public bool gcRecorderValid;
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
        private readonly double[] frames=new double[4096],pump=new double[4096],render=new double[4096],update=new double[4096];
        private readonly double[] sceneGaps=new double[4096],sceneQueues=new double[4096],stateSilences=new double[4096];
        private readonly double[] inputResults=new double[4096],inputSendQueues=new double[4096],inputReceiveQueues=new double[4096],
            inputMailboxes=new double[4096],inputAuthorities=new double[4096],inputSimulations=new double[4096];
        private int inputSamples;
        private Ball.Network.RoomConnection profiledConnection;
        private BallApplication app;
        private ProfilerRecorder allocations;
        private int samples,peakBodies,peakFeeds,peakSkinned,firstGc,splitStage,errors;
        private bool running,measuring;
        private double started,measuredAt,lastFrame,allocated;
        private long firstReceived,firstSent,firstReceivedEnvelopes,firstSentEnvelopes;
        private uint firstTick,firstState;
        private uint previousState,previousBaseline;
        private double lastCommit;
        private int sceneCommits;
        private string folder;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(Application.platform!=RuntimePlatform.Android) return;
            using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
            using(var intent=activity.Call<AndroidJavaObject>("getIntent"))
                if(intent.Call<bool>("getBooleanExtra","ballNetworkProfile",false))
                    new GameObject("NetworkApplicationProfile").AddComponent<NetworkApplicationProfile>();
        }
        private async void Start()
        {
            folder=Application.persistentDataPath;
            Application.logMessageReceived+=CountErrors;
            try {
                await Task.Delay(1800); app=FindObjectOfType<BallApplication>();
                string path=Path.Combine(folder,"network-profile-config.json");
                var configuration=JsonUtility.FromJson<Configuration>(File.ReadAllText(path));
                File.Delete(path);
                app.SetProfileWifiLatency(configuration.wifiLowLatency);
                app.SetProfileTrafficClass(configuration.udpTrafficClass);
                app.SetProfileCompactDeltas(configuration.compactDeltas);
                app.SetProfileTimedDatagrams(configuration.timedDatagrams);
                app.SetProfileGapReports(configuration.gapReports);
                await app.EnterProfileRoom(configuration.admission);
                profiledConnection=app.ProfileConnection;
                profiledConnection.InputProcessed+=CaptureInputTiming;
                allocations=ProfilerRecorder.StartNew(ProfilerCategory.Memory,"GC Allocated In Frame",1);
                started=Time.realtimeSinceStartupAsDouble; running=true;
            } catch {
                File.WriteAllText(Path.Combine(folder,"network-profile-report.json"),JsonUtility.ToJson(new Report { failure="profile_start_failed" },true));
                Debug.LogError("BALL_NETWORK_PROFILE FAILED profile_start_failed"); Application.Quit(1);
            }
        }
        private void Update()
        {
            if(!running) return;
            double seconds=Time.realtimeSinceStartupAsDouble-started;
            app.ProfileInput.SetTouchDirection(new Ball.Domain.V2((float)Math.Cos(seconds*.11),(float)Math.Sin(seconds*.11)),false);
            int stage=Math.Min(4,(int)seconds);
            if(stage>splitStage) { splitStage=stage; app.ProfileInput.QueueSplit(); }
            app.ProfileInput.FeedHeld=seconds>=5;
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
            if(now-started<5) return;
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
            if(allocations.Valid) allocated+=allocations.LastValue;
            samples++;
            int bodies=0,feeds=0;
            foreach(var body in connection.Scene.Bodies) if(body.Active) bodies++;
            for(int i=connection.Scene.Config.FoodCount;i<connection.Scene.Pellets.Length;i++) if(connection.Scene.Pellets[i].Active) feeds++;
            peakBodies=Math.Max(peakBodies,bodies); peakFeeds=Math.Max(peakFeeds,feeds);
            peakSkinned=Math.Max(peakSkinned,app.ProfileVisibleSkinBodies);
            if(now-measuredAt>=30) Finish(errors==0?null:"runtime_errors");
        }
        private async void Finish(string failure)
        {
            running=false;
            var connection=app.ProfileConnection;
            double duration=Time.realtimeSinceStartupAsDouble-measuredAt;
            var report=new Report {
                passed=failure==null&&samples>0,failure=failure,device=SystemInfo.deviceModel,
                graphicsApi=SystemInfo.graphicsDeviceType.ToString(),width=Screen.width,height=Screen.height,
                samples=samples,measuredSeconds=duration,framesPerSecond=samples/duration,
                peakVisibleBodies=peakBodies,peakVisibleFeeds=peakFeeds,peakSkinnedBodies=peakSkinned,gcCollections=GC.CollectionCount(0)-firstGc,
                gcRecorderValid=allocations.Valid,managedAllocatedBytesPerFrameMean=samples>0?allocated/samples:0,
                firstTick=firstTick,lastTick=connection?.Scene.ServerTick??0,firstState=firstState,lastState=connection?.Scene.StateId??0,
                receivedBytes=(connection?.ReceivedBytes??0)-firstReceived,sentBytes=(connection?.SentBytes??0)-firstSent,
                receivedEnvelopes=(connection?.ReceivedEnvelopes??0)-firstReceivedEnvelopes,sentEnvelopes=(connection?.SentEnvelopes??0)-firstSentEnvelopes,
                usesUdp=connection?.UsesUdp??false,udpRetransmissions=connection?.UdpRetransmissions??0,udpReceivedFragments=connection?.UdpReceivedFragments??0,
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
                scope="Android IL2CPP development player, actual room client and application render path. UDP uses LAN; WebSocket uses ADB reverse. Frame intervals include pacing; renderSubmitMillis excludes GPU execution. GC counter validity is explicit."
            };
            if(samples>0) { report.frameIntervalMillis=Distribution.From(frames,samples); report.pumpMillis=Distribution.From(pump,samples);
                report.renderSubmitMillis=Distribution.From(render,samples); report.applicationUpdateMillis=Distribution.From(update,samples);
                report.stateSilenceMillis=Distribution.From(stateSilences,samples); }
            if(sceneCommits>0) { report.sceneCommitGapMillis=Distribution.From(sceneGaps,sceneCommits);
                report.sceneQueueMillis=Distribution.From(sceneQueues,sceneCommits); }
            if(inputSamples>0) { report.inputResultMillis=Distribution.From(inputResults,inputSamples);
                report.inputSendQueueMillis=Distribution.From(inputSendQueues,inputSamples);
                report.inputReceiveQueueMillis=Distribution.From(inputReceiveQueues,inputSamples);
                report.inputMailboxMillis=Distribution.From(inputMailboxes,inputSamples);
                report.inputAuthorityMillis=Distribution.From(inputAuthorities,inputSamples);
                report.inputSimulationMillis=Distribution.From(inputSimulations,inputSamples); }
            if(profiledConnection!=null) profiledConnection.InputProcessed-=CaptureInputTiming;
            allocations.Dispose();
            File.WriteAllText(Path.Combine(folder,"network-profile-report.json"),JsonUtility.ToJson(report,true));
            Capture();
            Debug.Log("BALL_NETWORK_PROFILE "+(report.passed?"PASSED":"FAILED")+" samples="+samples+" peak_bodies="+peakBodies);
            await Task.Delay(800); app.ShowHome();
        }
        private void CountErrors(string message,string stack,LogType type)
        { if(type==LogType.Error||type==LogType.Exception) errors++; }
        private void CaptureInputTiming(Ball.Network.V1.InputResult result)
        {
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
        private void OnDestroy() { Application.logMessageReceived-=CountErrors; allocations.Dispose();
            if(profiledConnection!=null) profiledConnection.InputProcessed-=CaptureInputTiming; }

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
