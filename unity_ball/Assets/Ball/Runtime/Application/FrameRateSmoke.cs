#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using Debug=UnityEngine.Debug;

namespace Ball.Runtime
{
    // Explicit device measurement fixture. Requested settings are recorded as
    // requests, never used as evidence that the requested FPS was achieved.
    public sealed class FrameRateSmoke : MonoBehaviour
    {
        [Serializable] private sealed class Statistics
        {
            public string state;
            public int samples;
            public double meanMs,p50Ms,p95Ms,minMs,maxMs;
        }
        [Serializable] private sealed class AndroidMode
        { public int id,width,height; public float refreshHz; }
        [Serializable] private sealed class DisplaySnapshot
        {
            public string androidState,androidError;
            public int screenWidth,screenHeight,resolutionWidth,resolutionHeight,applicationTargetFrameRate,vSyncCount;
            public uint unityRefreshNumerator,unityRefreshDenominator;
            public double unityRefreshHz,effectiveRenderFrameRate;
            public int renderFrameInterval;
            public float androidDisplayRefreshHz;
            public AndroidMode androidCurrentMode;
            public AndroidMode[] androidSupportedModes;
        }
        [Serializable] private sealed class PhaseResult
        {
            public int phase,target,updateFrames,renderedFrames;
            public long phaseStartedUnixMs,samplingStartedUnixMs,samplingEndedUnixMs;
            public double elapsedSeconds,samplingSeconds,updateFps,renderedCounterFps,unscaledDeltaFps;
            public bool remainedOnHome;
            public string frameTimingError;
            public Statistics stopwatchIntervals,unscaledDeltaIntervals,renderedCounterIntervals,cpuFrameTimings,gpuFrameTimings;
            public DisplaySnapshot startDisplay,endDisplay;
        }
        [Serializable] private sealed class PhaseStatus
        {
            public int phase,phaseCount,target;
            public string measurementState;
            public long phaseStartedUnixMs,measurementStartedUnixMs,updatedUnixMs;
            public double elapsedSeconds,warmupSeconds=2,sampleSeconds=4;
        }
        [Serializable] private sealed class Report
        {
            public int schemaVersion=1;
            public bool passed;
            public string completionMeaning="passed means collection completed without exceptions; targetFrameRate is a request, not a measured FPS assertion";
            public string renderedCounterMeaning="Unity renderedFrameCount observed from Update; external compositor presentation must be measured independently";
            public string platform,deviceModel,graphicsDevice,unityVersion,error;
            public int originalTargetFrameRate,restoredTargetFrameRate;
            public bool frameRateRestored;
            public long stopwatchFrequency;
            public double elapsedSeconds;
            public int[] targets;
            public PhaseResult[] phases;
        }
        private static readonly int[] Targets={60,120,144,120,60,144};
        private readonly List<PhaseResult> phases=new List<PhaseResult>();
        private readonly List<double> realIntervals=new List<double>(2048),unscaledIntervals=new List<double>(2048),renderIntervals=new List<double>(2048);
        private readonly List<double> cpuTimings=new List<double>(2048),gpuTimings=new List<double>(2048);
        private readonly FrameTiming[] timingBuffer=new FrameTiming[1];
        private BallApplication app;
        private ScreenUI ui;
        private bool timingUnavailable;
        private string timingError;
        private PhaseResult current;
        private string folder;
        private long fixtureStart,phaseStart,sampleStart,lastUpdate,lastRendered;
        private ulong lastTimingTimestamp;
        private int phaseIndex,originalTarget,startRenderedCounter,lastRenderedCounter;
        private bool settingsSaved,running,sampling,completed,restoreDone;
        private static double Seconds(long ticks) { return ticks/(double)Stopwatch.Frequency; }
        private static long NowMs { get {return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();} }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(!Debug.isDebugBuild) return;
            bool enabled=Array.IndexOf(Environment.GetCommandLineArgs(),"-ballFrameRateSmoke")>=0;
            if(Application.platform==RuntimePlatform.Android)
                using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                using(var intent=activity.Call<AndroidJavaObject>("getIntent"))
                    enabled=intent.Call<bool>("getBooleanExtra","ballFrameRateSmoke",false);
            if(enabled) {Application.runInBackground=true;new GameObject("FrameRateSmoke").AddComponent<FrameRateSmoke>();}
        }
        private async void Start()
        {
            fixtureStart=Stopwatch.GetTimestamp();
            try {
                folder=Path.Combine(Application.persistentDataPath,"FrameRateSmoke");Directory.CreateDirectory(folder);
                foreach(string name in new[]{"report.json","phase.json"}) {string path=Path.Combine(folder,name);if(File.Exists(path)) File.Delete(path);}
                _=Watchdog();
                await Task.Delay(1800);app=FindObjectOfType<BallApplication>();
                if(app==null) throw new Exception("BallApplication missing");
                var persistence=typeof(BallApplication).GetField("networkPersistenceEnabled",BindingFlags.Instance|BindingFlags.NonPublic);
                if(persistence==null||(bool)persistence.GetValue(app)) throw new Exception("Frame-rate fixture must disable session persistence");
                ui=(ScreenUI)typeof(BallApplication).GetField("ui",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(app);
                originalTarget=AppearanceSettings.TargetFrameRate;settingsSaved=true;
                app.ShowHome();phaseIndex=0;running=true;BeginPhase();
            } catch(Exception error) {Finish(error);}
        }
        private async Task Watchdog()
        {
            await Task.Delay(90000);
            if(!completed) Finish(new Exception("90-second frame-rate collection deadline exceeded"));
        }
        private void BeginPhase()
        {
            AppearanceSettings.TargetFrameRate=Targets[phaseIndex];
            realIntervals.Clear();unscaledIntervals.Clear();renderIntervals.Clear();cpuTimings.Clear();gpuTimings.Clear();
            lastTimingTimestamp=0;sampling=false;phaseStart=Stopwatch.GetTimestamp();
            current=new PhaseResult {phase=phaseIndex+1,target=Targets[phaseIndex],phaseStartedUnixMs=NowMs,remainedOnHome=true,startDisplay=SnapshotDisplay()};
            SavePhase("warmup");
            Debug.Log("BALL_FRAME_RATE_SMOKE phase="+current.phase+" target="+current.target+" state=warmup");
        }
        private void Update()
        {
            if(!running||completed) return;
            try {
                long now=Stopwatch.GetTimestamp();
                if(Seconds(now-fixtureStart)>90) throw new Exception("90-second frame-rate collection deadline exceeded");
                if(app.Route!=AppRoute.Home||ui==null||!ui.HomeVisible||ui.HasSettings) current.remainedOnHome=false;
                if(!sampling) {
                    if(Seconds(now-phaseStart)<2) return;
                    // Persist state before the sample clock starts so file I/O
                    // does not contaminate the first measured frame interval.
                    current.samplingStartedUnixMs=NowMs;SavePhase("sample");
                    now=Stopwatch.GetTimestamp();sampleStart=lastUpdate=lastRendered=now;
                    startRenderedCounter=lastRenderedCounter=Time.renderedFrameCount;
                    sampling=true;return;
                }
                double realMs=Seconds(now-lastUpdate)*1000;lastUpdate=now;
                if(realMs>0&&!double.IsInfinity(realMs)&&!double.IsNaN(realMs)) realIntervals.Add(realMs);
                double unscaledMs=Time.unscaledDeltaTime*1000;
                if(unscaledMs>0&&!double.IsInfinity(unscaledMs)&&!double.IsNaN(unscaledMs)) unscaledIntervals.Add(unscaledMs);
                int rendered=Time.renderedFrameCount,delta=rendered-lastRenderedCounter;
                if(delta>0) {
                    double interval=Seconds(now-lastRendered)*1000/delta;
                    for(int index=0;index<Math.Min(delta,256);index++) renderIntervals.Add(interval);
                    lastRendered=now;lastRenderedCounter=rendered;
                }
                current.updateFrames++;
                CaptureTiming();
                if(Seconds(now-sampleStart)<4) return;
                current.samplingEndedUnixMs=NowMs;current.samplingSeconds=Seconds(now-sampleStart);
                current.elapsedSeconds=Seconds(now-phaseStart);current.renderedFrames=rendered-startRenderedCounter;
                current.updateFps=current.updateFrames/current.samplingSeconds;current.renderedCounterFps=current.renderedFrames/current.samplingSeconds;
                current.stopwatchIntervals=Summarize(realIntervals);current.unscaledDeltaIntervals=Summarize(unscaledIntervals);
                current.renderedCounterIntervals=Summarize(renderIntervals);current.cpuFrameTimings=Summarize(cpuTimings);current.gpuFrameTimings=Summarize(gpuTimings);
                current.unscaledDeltaFps=current.unscaledDeltaIntervals.meanMs>0?1000/current.unscaledDeltaIntervals.meanMs:0;
                current.frameTimingError=timingError;current.endDisplay=SnapshotDisplay();phases.Add(current);SavePhase("complete");SaveReport(null,false);
                Debug.Log("BALL_FRAME_RATE_SMOKE phase="+current.phase+" target="+current.target+" actual_update_fps="+current.updateFps.ToString("F2")+
                    " rendered_counter_fps="+current.renderedCounterFps.ToString("F2")+" frame_p95_ms="+current.stopwatchIntervals.p95Ms.ToString("F2"));
                phaseIndex++;if(phaseIndex>=Targets.Length) Finish(null);else BeginPhase();
            } catch(Exception error) {Finish(error);}
        }
        private void LateUpdate()
        {
            if(!running||!sampling||completed||timingUnavailable) return;
            try {FrameTimingManager.CaptureFrameTimings();}
            catch(Exception error) {timingUnavailable=true;timingError=error.GetType().Name+": "+error.Message;}
        }
        private void CaptureTiming()
        {
            if(timingUnavailable) return;
            try {
                uint received=FrameTimingManager.GetLatestTimings(1,timingBuffer);
                if(received==0) return;
                var value=timingBuffer[0];
                if(value.frameStartTimestamp!=0&&value.frameStartTimestamp==lastTimingTimestamp) return;
                lastTimingTimestamp=value.frameStartTimestamp;
                if(value.cpuFrameTime>0&&!double.IsInfinity(value.cpuFrameTime)&&!double.IsNaN(value.cpuFrameTime)) cpuTimings.Add(value.cpuFrameTime);
                if(value.gpuFrameTime>0&&!double.IsInfinity(value.gpuFrameTime)&&!double.IsNaN(value.gpuFrameTime)) gpuTimings.Add(value.gpuFrameTime);
            }catch(Exception error) {timingUnavailable=true;timingError=error.GetType().Name+": "+error.Message;}
        }
        private static Statistics Summarize(List<double> samples)
        {
            if(samples.Count==0) return new Statistics {state="unknown",samples=0};
            var values=samples.ToArray();Array.Sort(values);double sum=0;foreach(double value in values) sum+=value;
            return new Statistics {state="measured",samples=values.Length,meanMs=sum/values.Length,minMs=values[0],maxMs=values[values.Length-1],
                p50Ms=values[(int)Math.Floor((values.Length-1)*.50)],p95Ms=values[(int)Math.Floor((values.Length-1)*.95)]};
        }
        private static AndroidMode ReadMode(AndroidJavaObject mode)
        {return new AndroidMode {id=mode.Call<int>("getModeId"),width=mode.Call<int>("getPhysicalWidth"),height=mode.Call<int>("getPhysicalHeight"),refreshHz=mode.Call<float>("getRefreshRate")};}
        private static DisplaySnapshot SnapshotDisplay()
        {
            var resolution=Screen.currentResolution;
            var result=new DisplaySnapshot {screenWidth=Screen.width,screenHeight=Screen.height,resolutionWidth=resolution.width,resolutionHeight=resolution.height,
                unityRefreshNumerator=resolution.refreshRateRatio.numerator,unityRefreshDenominator=resolution.refreshRateRatio.denominator,
                unityRefreshHz=resolution.refreshRateRatio.value,applicationTargetFrameRate=Application.targetFrameRate,vSyncCount=QualitySettings.vSyncCount,
                renderFrameInterval=OnDemandRendering.renderFrameInterval,effectiveRenderFrameRate=OnDemandRendering.effectiveRenderFrameRate,androidState="not_android"};
            if(Application.platform!=RuntimePlatform.Android) return result;
            try {
                // JNI display queries are deliberately restricted to each phase's
                // initial/final snapshots, outside the measured sample loop.
                using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                using(var manager=activity.Call<AndroidJavaObject>("getWindowManager"))
                using(var display=manager.Call<AndroidJavaObject>("getDefaultDisplay"))
                using(var mode=display.Call<AndroidJavaObject>("getMode")) {
                    result.androidCurrentMode=ReadMode(mode);result.androidDisplayRefreshHz=display.Call<float>("getRefreshRate");
                    var modes=display.Call<AndroidJavaObject[]>("getSupportedModes");var supported=new List<AndroidMode>();
                    foreach(var supportedMode in modes) using(supportedMode) supported.Add(ReadMode(supportedMode));
                    result.androidSupportedModes=supported.ToArray();result.androidState="measured";
                }
            } catch(Exception error) {result.androidState="unknown";result.androidError=error.GetType().Name+": "+error.Message;}
            return result;
        }
        private void SavePhase(string state)
        {
            WriteJson("phase.json",new PhaseStatus {phase=current.phase,phaseCount=Targets.Length,target=current.target,measurementState=state,
                phaseStartedUnixMs=current.phaseStartedUnixMs,measurementStartedUnixMs=current.samplingStartedUnixMs,updatedUnixMs=NowMs,
                elapsedSeconds=Seconds(Stopwatch.GetTimestamp()-fixtureStart)});
        }
        private void SaveReport(Exception error,bool passed)
        {
            WriteJson("report.json",new Report {passed=passed,error=error==null?null:error.GetType().Name+": "+error.Message,
                platform=Application.platform.ToString(),deviceModel=SystemInfo.deviceModel,graphicsDevice=SystemInfo.graphicsDeviceName,unityVersion=Application.unityVersion,
                originalTargetFrameRate=originalTarget,restoredTargetFrameRate=restoreDone?AppearanceSettings.TargetFrameRate:0,
                frameRateRestored=restoreDone,stopwatchFrequency=Stopwatch.Frequency,
                elapsedSeconds=Seconds(Stopwatch.GetTimestamp()-fixtureStart),targets=Targets,phases=phases.ToArray()});
        }
        private void WriteJson(string name,object value)
        {
            string path=Path.Combine(folder,name),temporary=path+".tmp";
            File.WriteAllText(temporary,JsonUtility.ToJson(value,true));if(File.Exists(path)) File.Delete(path);File.Move(temporary,path);
        }
        private void Restore()
        {
            if(!settingsSaved||restoreDone) return;restoreDone=true;AppearanceSettings.TargetFrameRate=originalTarget;
        }
        private void Finish(Exception error)
        {
            if(completed) return;completed=true;running=false;
            try {Restore();if(app!=null) app.ShowHome();if(current!=null) SavePhase(error==null?"finished":"failed");SaveReport(error,error==null&&phases.Count==Targets.Length);}
            catch(Exception failure) {Debug.LogError("BALL_FRAME_RATE_SMOKE artifact/restore failure "+failure.Message);error=error??failure;}
            if(error==null) Debug.Log("BALL_FRAME_RATE_SMOKE COLLECTED phases="+phases.Count+" report="+folder+" (requested FPS is not an achievement assertion)");
            else Debug.LogError("BALL_FRAME_RATE_SMOKE FAILED "+error);
            if(Application.platform!=RuntimePlatform.Android) Application.Quit(error==null?0:1);
        }
        private void OnDestroy() {Restore();}
    }
}
#endif
