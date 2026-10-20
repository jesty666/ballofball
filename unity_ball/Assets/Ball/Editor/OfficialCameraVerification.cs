using System;
using System.IO;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.Runtime;
using UnityEditor;
using UnityEngine;

namespace Ball.Editor
{
    // Consumes server/tests --view-coefficient envelopes, then exercises the
    // actual network read model, presentation samples and Runtime renderer.
    public static class OfficialCameraVerification
    {
        private static void Check(bool value,string reason)
        { if(!value)throw new InvalidOperationException(reason); }

        public static void Run()
        {
            try
            {
                GameplayRegression.VerifyCameraOnly();
                VerifyOrdinaryZoomFrames();
                VerifyNetworkView(FixtureDirectory());
                VerifyFeedJitter(FixtureDirectory());
                Debug.Log("OFFICIAL_CAMERA_VERIFICATION PASS direct_sample_center mass_pulse_radius_filter coefficient_wire pre_nonlinear_scale capped_smooth_zoom");
            }
            catch(Exception error)
            {
                Debug.LogException(error);
                if(Application.isBatchMode)EditorApplication.Exit(1);
                throw;
            }
        }

        [Serializable] private sealed class ZoomFrameReport
        {
            public bool passed;
            public int checks;
            public float maxOrdinaryError,maxLegacy3DError;
            public ZoomFrameRow[] frames;
            public string source="CameraFollow.Update2D method 0x0250: strict .01 gate and Mathf.Lerp; BOBGameData.UpdateTime method 0x0213: Clamp01(Time.deltaTime*5). Ordinary 2D uses the full render delta; 3D retains this project's historical bounded delta.";
        }
        [Serializable] private sealed class ZoomFrameRow
        { public bool threeDimensional,expanding;public float delta,before,target,actual,expected,error; }

        public static void VerifyOrdinaryZoomFrames()
        {
            var report=new ZoomFrameReport();
            var rows=new System.Collections.Generic.List<ZoomFrameRow>();
            string[] keys={"appearance.3d","camera.smoothRespawn"};
            var saved=new int?[keys.Length];
            for(int i=0;i<keys.Length;i++)saved[i]=PlayerPrefs.HasKey(keys[i])?PlayerPrefs.GetInt(keys[i]):(int?)null;
            try
            {
                AppearanceSettings.SmoothRespawn=false;
                foreach(bool threeDimensional in new[]{false,true})
                foreach(bool expanding in new[]{false,true})
                foreach(float delta in new[]{-.02f,0f,1f/144f,1f/60f,.1f,.12f,.2f,.32f})
                {
                    AppearanceSettings.ThreeDimensional=threeDimensional;
                    var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,minimumViruses:0));
                    Array.Clear(sim.Bodies,0,sim.Bodies.Length);
                    sim.Bodies[0]=new Body{Active=true,Owner=0,Generation=1,Mass=900,Position=new V2(125,125),Previous=new V2(125,125)};
                    sim.Bodies[1]=new Body{Active=true,Owner=0,Generation=2,Mass=25,
                        Position=new V2(125,expanding?142:158),Previous=new V2(125,expanding?142:158)};
                    using(var renderer=new WorldRenderer())
                    {
                        renderer.Camera.aspect=16f/9f;renderer.Render(sim,1,1f/60f);
                        float before=renderer.Camera.orthographicSize;
                        sim.Bodies[1].Position=sim.Bodies[1].Previous=new V2(125,expanding?158:142);
                        float bottom=125-BodyVisualState.DisplayRadius(900);
                        float top=sim.Bodies[1].Position.Y+BodyVisualState.DisplayRadius(25);
                        float extent=(top-bottom)*.5f;
                        float target=Mathf.Min(extent*Mathf.Max(8/Mathf.Sqrt(extent),1.5f),100);
                        float coefficient=Mathf.Clamp01((threeDimensional?Mathf.Clamp(delta,0,.1f):Mathf.Max(0,delta))*5);
                        float expected=Mathf.Lerp(before,target,coefficient);
                        renderer.Render(sim,1,delta);
                        var row=new ZoomFrameRow{threeDimensional=threeDimensional,expanding=expanding,
                            delta=delta,before=before,target=target,expected=expected,actual=renderer.Camera.orthographicSize};
                        row.error=Mathf.Abs(row.actual-row.expected);rows.Add(row);report.checks++;
                        if(threeDimensional)report.maxLegacy3DError=Mathf.Max(report.maxLegacy3DError,row.error);
                        else report.maxOrdinaryError=Mathf.Max(report.maxOrdinaryError,row.error);
                        Check(Mathf.Abs(renderer.Camera.transform.position.y-(top+bottom)*.5f)<.0001f,
                            "Zoom frame test delayed the enclosing view center");report.checks++;
                        renderer.Camera.orthographicSize=target+.005f;
                        renderer.Render(sim,1,.2f);
                        Check(Mathf.Abs(renderer.Camera.orthographicSize-(target+.005f))<.00001f,
                            "Ordinary camera lost the official .01 zoom gate");report.checks++;
                    }
                }
                report.frames=rows.ToArray();
                report.passed=report.maxOrdinaryError<.0001f&&report.maxLegacy3DError<.0001f;
                Check(report.passed,"Ordinary zoom differs from full render delta: max_error="+report.maxOrdinaryError);
                Debug.Log("OFFICIAL_CAMERA_FRAME_DELTA PASS checks="+report.checks+" ordinary_full_delta legacy_3d_bounded strict_zoom_gate");
            }
            finally
            {
                report.frames=rows.ToArray();
                for(int i=0;i<keys.Length;i++)
                {if(saved[i].HasValue)PlayerPrefs.SetInt(keys[i],saved[i].Value);else PlayerPrefs.DeleteKey(keys[i]);}
                PlayerPrefs.Save();
                string directory=FixtureDirectory();Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory,"camera-frame-delta.json"),JsonUtility.ToJson(report,true));
            }
        }

        [Serializable] private sealed class FeedJitterMetrics
        { public float splitPeakCenterStepPixels,singlePeakBackgroundStepPixels;public bool stabilized;public FeedJitterRate[] rates; }
        [Serializable] private sealed class FeedJitterRate
        { public int fps;public float splitPeakCenterStepPixels,singlePeakBackgroundStepPixels; }
        private static void VerifyFeedJitter(string directory)
        {
            var metrics=new FeedJitterMetrics();
            var rates=new System.Collections.Generic.List<FeedJitterRate>();
            bool saved=AppearanceSettings.SmoothRespawn;AppearanceSettings.SmoothRespawn=false;
            try
            {
                foreach(int fps in new[]{30,60,120,144})
                {
                var rate=new FeedJitterRate{fps=fps};rates.Add(rate);
                foreach(int count in new[]{1,2})
                {
                    var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,minimumViruses:0));
                    Array.Clear(sim.Bodies,0,sim.Bodies.Length);
                    for(int i=0;i<count;i++)sim.Bodies[i]=new Body{Active=true,Owner=0,Generation=i+1,Mass=600,Position=new V2(115+i*20,115+i*20),Previous=new V2(115+i*20,115+i*20)};
                    var renderer=new WorldRenderer();
                    try
                    {
                        renderer.Camera.aspect=16f/9f;float dt=1f/fps;
                        renderer.Render(sim,1,dt);
                        for(int n=0;n<fps;n++)renderer.Render(sim,1,dt);
                        Vector3 prior=renderer.Camera.transform.position;
                        float priorScale=renderer.Camera.orthographicSize;
                        for(int n=0;n<fps*4;n++)
                        {
                            // Stationary cells, 14-point feed/re-ingestion
                            // pulses. Any camera translation is mass-induced.
                            sim.Bodies[0].Mass=((n*20/fps)&1)==0?586:600;
                            renderer.Render(sim,1,dt);
                            Vector3 current=renderer.Camera.transform.position;float scale=renderer.Camera.orthographicSize;
                            float step=Vector3.Distance(current,prior)*900/(2*scale);
                            if(count==2)rate.splitPeakCenterStepPixels=Mathf.Max(rate.splitPeakCenterStepPixels,step);
                            else rate.singlePeakBackgroundStepPixels=Mathf.Max(rate.singlePeakBackgroundStepPixels,20*Mathf.Abs(1/scale-1/priorScale)*450);
                            prior=current;priorScale=scale;
                        }
                        sim.Bodies[0].Mass=600;for(int n=0;n<fps*2;n++)renderer.Render(sim,1,dt);
                        Vector3 before=renderer.Camera.transform.position;
                        for(int i=0;i<count;i++){sim.Bodies[i].Position+=new V2(.3f,.2f);sim.Bodies[i].Previous=sim.Bodies[i].Position;}
                        renderer.Render(sim,1,dt);
                        Check(Vector3.Distance(renderer.Camera.transform.position,before+new Vector3(.3f,.2f,0))<.0001f,"Feed stabilization added translation lag");
                    }
                    finally{renderer.Dispose();}
                }
                Check(rate.splitPeakCenterStepPixels*fps/60<.15f,"Feed pulses still cause subpixel center jumps");
                Check(rate.singlePeakBackgroundStepPixels*fps/60<.10f,"Feed/re-ingestion still pulses the background scale");
                if(fps==60){metrics.splitPeakCenterStepPixels=rate.splitPeakCenterStepPixels;metrics.singlePeakBackgroundStepPixels=rate.singlePeakBackgroundStepPixels;}
                }
                metrics.rates=rates.ToArray();
                Directory.CreateDirectory(directory);
                metrics.stabilized=true;
                File.WriteAllText(Path.Combine(directory,"feed-camera-fixed.json"),JsonUtility.ToJson(metrics,true));
                Debug.Log("FEED_CAMERA_JITTER "+JsonUtility.ToJson(metrics));
            }
            finally{AppearanceSettings.SmoothRespawn=saved;}
        }

        private static string FixtureDirectory()
        {
            string[] args=Environment.GetCommandLineArgs();
            for(int i=0;i+1<args.Length;i++)if(args[i]=="-officialCameraFixture")return Path.GetFullPath(args[i+1]);
            return Path.GetFullPath(Path.Combine(Application.dataPath,"../../work/official-camera-20261020"));
        }

        private static void VerifyNetworkView(string directory)
        {
            bool smoothRespawn=AppearanceSettings.SmoothRespawn;
            AppearanceSettings.SmoothRespawn=false;
            var scene=new ReplicatedScene();
            var presentation=new NetworkPresentation();
            var renderer=new WorldRenderer();
            var reference=new WorldRenderer();
            const float dt=1f/60f;
            try
            {
                renderer.Camera.aspect=reference.Camera.aspect=16f/9f;
                void Load(string name)
                {
                    scene.Apply(Envelope.Parser.ParseFrom(File.ReadAllBytes(Path.Combine(directory,name+".pb"))));
                    // Each accepted sample starts at its exact server pose.
                    // The renderer must not add a second camera-only position filter.
                    presentation.Reset();presentation.Capture(scene,0);
                    // Let the playback clock cross the initial birth timestamp.
                    // These fixtures are stationary, so their sampled poses stay exact.
                    presentation.Advance(.12);
                }
                void Draw(int frames=1)
                {
                    for(int n=0;n<frames;n++)renderer.Render(scene,1,dt,0,null,presentation);
                }

                Load("default");Draw();
                Load("moved");Draw();
                NetworkPresentation.BodyPresentationSample sample;float radius;
                Check(renderer.TryGetBodyVisual(0,out sample,out radius),"Missing owned rendered sample");
                Vector3 center=renderer.Camera.transform.position;
                Check(Mathf.Abs(center.x-sample.Position.X)<.0001f&&Mathf.Abs(center.y-sample.Position.Y)<.0001f,
                    "Online camera lagged behind the presented single-ball center");

                float previousSize=renderer.Camera.orthographicSize;
                Load("grown");Draw();
                Check(renderer.TryGetBodyVisual(0,out sample,out radius),"Growth sample disappeared");
                // Prime a second renderer with the same score but no old scale
                // animation. Equal camera states must respond identically.
                reference.Render(scene,1,dt,0,null,presentation);
                reference.Camera.orthographicSize=previousSize;
                reference.Render(scene,1,dt,0,null,presentation);
                NetworkPresentation.BodyPresentationSample referenceSample;float referenceRadius;
                Check(reference.TryGetBodyVisual(0,out referenceSample,out referenceRadius)&&referenceRadius-radius>1,
                    "Radius fixture did not preserve different visible scale histories");
                Check(Mathf.Abs(renderer.Camera.orthographicSize-reference.Camera.orthographicSize)<.0001f,
                    "Visible radius animation changed ordinary camera framing");

                Draw(240);float ordinary=renderer.Camera.orthographicSize;
                Load("half");Draw(240);float half=renderer.Camera.orthographicSize;
                Load("double");Draw(240);float doubled=renderer.Camera.orthographicSize;
                // In this score range the official 8/sqrt branch is active.
                // Scaling after that response would produce 0.5x/2x instead.
                Check(Mathf.Abs(half/ordinary-1/Mathf.Sqrt(2))<.002f&&Mathf.Abs(doubled/ordinary-Mathf.Sqrt(2))<.002f,
                    "Server coefficient was absent or applied after the nonlinear camera response");
                Load("reset");Draw(240);
                Check(Mathf.Abs(renderer.Camera.orthographicSize-ordinary)<.025f,
                    "Default coefficient did not restore the original view");

                Load("wide");Draw();
                Check(renderer.Camera.orthographicSize<100,
                    "A wide split bypassed the ordinary smooth zoom with a containment snap");
                Check(Mathf.Abs(renderer.Camera.transform.position.y-125)<.0001f,
                    "Split camera used animated scale instead of target view radii");
                Draw(360);
                Check(renderer.Camera.orthographicSize<=100.001f&&renderer.Camera.orthographicSize>99.9f,
                    "Containment correction overrode the official 100-unit camera cap");
            }
            finally
            {
                renderer.Dispose();reference.Dispose();
                AppearanceSettings.SmoothRespawn=smoothRespawn;
            }
        }
    }
}
