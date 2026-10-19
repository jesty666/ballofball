#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Ball.Domain;
using UnityEngine;

namespace Ball.Runtime
{
    // Explicit opt-in fixture for real frame pacing, independent of room AI.
    public sealed class CameraContinuitySmoke : MonoBehaviour
    {
        [Serializable] private sealed class Frame
        {
            public float time,delta,size,centerY;
            public int stage;
        }
        [Serializable] private sealed class Report
        {
            public bool passed;
            public string failure,device;
            public float peakExpansionPerSecond,finalSize;
            public int samples;
            public List<Frame> frames=new List<Frame>(1600);
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            bool enabled=Array.IndexOf(Environment.GetCommandLineArgs(),"-ballCameraSmoke")>=0;
            if(Application.platform==RuntimePlatform.Android)
                using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                using(var intent=activity.Call<AndroidJavaObject>("getIntent"))
                    enabled=intent.Call<bool>("getBooleanExtra","ballCameraSmoke",false);
            if(enabled) new GameObject("CameraContinuitySmoke").AddComponent<CameraContinuitySmoke>();
        }
        private IEnumerator Start()
        {
            yield return new WaitForSecondsRealtime(2);
            var app=FindObjectOfType<BallApplication>();
            if(app!=null) app.enabled=false;
            var ui=GameObject.Find("ApplicationUI"); if(ui!=null) ui.SetActive(false);
            Application.runInBackground=true;
            var report=new Report {device=SystemInfo.deviceModel};
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:2850));
            Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
            Body large=sim.Bodies[0]; large.Mass=900; large.Generation=1;
            Body small=large; small.Mass=25; small.Generation=2;
            var renderer=new WorldRenderer();
            large.Position=large.Previous=new V2(125,125);
            small.Position=small.Previous=new V2(125,142);
            sim.Bodies[0]=large; sim.Bodies[1]=small;
            renderer.Render(sim,1,0);
            string folder=Path.Combine(Application.persistentDataPath,"CameraSmoke");
            Directory.CreateDirectory(folder);
            double started=Time.realtimeSinceStartupAsDouble;
            float previous=0;
            bool captured=false;
            while(true)
            {
                float elapsed=(float)(Time.realtimeSinceStartupAsDouble-started);
                if(elapsed>=10) break;
                float delta=Time.unscaledDeltaTime;
                int stage=elapsed<6?0:elapsed<8?1:2;
                float time=Mathf.Min(elapsed,6), before=Mathf.Floor(time/.04f)*.04f, after=before+.04f;
                float alpha=(time-before)/.04f;
                if(stage!=0) { before=after=6; alpha=1; }
                large.Previous=new V2(125,125+before*3); large.Position=new V2(125,125+after*3);
                small.Previous=new V2(125,142+before*10); small.Position=new V2(125,142+after*10);
                small.Active=stage<2; sim.Bodies[0]=large; sim.Bodies[1]=small;
                renderer.Render(sim,alpha,delta);
                float size=renderer.Camera.orthographicSize;
                if(stage==0 && previous>0)
                {
                    float speed=(size-previous)/Mathf.Max(.0001f,delta);
                    report.peakExpansionPerSecond=Mathf.Max(report.peakExpansionPerSecond,speed);
                    if(speed<-.02f||speed>12) report.failure="expansion_discontinuity";
                }
                for(int i=0;i<(small.Active?2:1);i++)
                {
                    Body body=sim.Bodies[i]; V2 point=body.Previous+(body.Position-body.Previous)*alpha;
                    float radius=BodyVisualState.DisplayRadius(body.Mass);
                    if(Mathf.Abs(point.Y-renderer.Camera.transform.position.y)+radius>size+.001f)
                        report.failure="owned_fragment_clipped";
                }
                report.frames.Add(new Frame {time=elapsed,delta=delta,size=size,centerY=renderer.Camera.transform.position.y,stage=stage});
                previous=size;
                if(!captured && elapsed>=5.5f)
                {
                    captured=true;
                    ScreenCapture.CaptureScreenshot("CameraSmoke/expanded.png");
                }
                yield return null;
            }
            float radiusTarget=BodyVisualState.DisplayRadius(large.Mass);
            float target=Mathf.Min(radiusTarget*Mathf.Max(8/Mathf.Sqrt(radiusTarget),1.5f),100);
            report.finalSize=renderer.Camera.orthographicSize;
            if(Mathf.Abs(report.finalSize-target)>.03f) report.failure="contraction_did_not_converge";
            report.samples=report.frames.Count; report.passed=report.failure==null;
            File.WriteAllText(Path.Combine(folder,"report.json"),JsonUtility.ToJson(report,true));
            Debug.Log("BALL_CAMERA_DEVICE "+(report.passed?"PASSED":"FAILED")+" frames="+report.samples+" peak_speed="+report.peakExpansionPerSecond+" failure="+report.failure);
            renderer.Dispose();
            Application.Quit(report.passed?0:1);
        }
    }
}
#endif
