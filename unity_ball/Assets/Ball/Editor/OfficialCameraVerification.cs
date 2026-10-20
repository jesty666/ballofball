using System;
using System.IO;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.Runtime;
using Google.Protobuf;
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
                VerifyViewScaleFrames();
                VerifyNetworkView(FixtureDirectory());
                Debug.Log("OFFICIAL_CAMERA_VERIFICATION PASS direct_sample_center target_view_radius coefficient_wire pre_nonlinear_scale capped_smooth_zoom");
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

        private static string FixtureDirectory()
        {
            string[] args=Environment.GetCommandLineArgs();
            for(int i=0;i+1<args.Length;i++)if(args[i]=="-officialCameraFixture")return Path.GetFullPath(args[i+1]);
            return Path.GetFullPath(Path.Combine(Application.dataPath,"../../work/official-camera-20261020"));
        }

        [Serializable] private sealed class ViewScaleReport
        {
            public bool passed;
            public int checks,failures;
            public float maxError;
            public ViewScaleRow[] frames;
            public string source="GameCoreCenter.GetPlayerView IL_059e..05ec: Lerp(current,target,full delta), then half extent * current before CameraFollow nonlinear response and delta*5 zoom. Initial/ordinary Relife current=1; owner/rebaseline alone do not reset. Lifecycle mutations below exercise the read model, not a server respawn packet.";
        }
        [Serializable] private sealed class ViewScaleRow
        {
            public string scenario;
            public bool threeDimensional;
            public float delta,targetScale,expectedCurrentScale,before,actual,expected,error;
        }

        public static void VerifyViewScaleFrames()
        {
            var report=new ViewScaleReport();
            var rows=new System.Collections.Generic.List<ViewScaleRow>();
            string[] keys={"appearance.3d","camera.smoothRespawn"};
            var saved=new int?[keys.Length];
            for(int i=0;i<keys.Length;i++)saved[i]=PlayerPrefs.HasKey(keys[i])?PlayerPrefs.GetInt(keys[i]):(int?)null;
            Envelope original=Envelope.Parser.ParseFrom(File.ReadAllBytes(Path.Combine(FixtureDirectory(),"default.pb")));
            float Size(float extent,float scale)
            { float value=extent*scale;return Mathf.Min(value*Mathf.Max(8f/Mathf.Sqrt(value),1.5f),100f); }
            float Zoom(float before,float target,float delta,bool threeDimensional)
            {
                float frame=threeDimensional?Mathf.Clamp(delta,0,.1f):Mathf.Max(0,delta);
                return Mathf.Abs(target-before)>.01f?Mathf.Lerp(before,target,Mathf.Clamp01(frame*5f)):before;
            }
            void Record(string scenario,WorldRenderer renderer,float delta,float target,float current,float before,float expected)
            {
                float error=Mathf.Abs(renderer.Camera.orthographicSize-expected);
                rows.Add(new ViewScaleRow{scenario=scenario,threeDimensional=AppearanceSettings.ThreeDimensional,
                    delta=delta,targetScale=target,expectedCurrentScale=current,before=before,
                    actual=renderer.Camera.orthographicSize,expected=expected,error=error});
                report.checks++;report.maxError=Mathf.Max(report.maxError,error);
                if(error>.0001f)report.failures++;
            }
            try
            {
                AppearanceSettings.SmoothRespawn=false;
                foreach(bool threeDimensional in new[]{false,true})
                foreach(float delta in new[]{-.02f,0f,1f/144f,1f/60f,.1f,.12f,.32f,1.2f})
                {
                    AppearanceSettings.ThreeDimensional=threeDimensional;
                    var scene=new ReplicatedScene();scene.Apply(original.Clone());
                    using(var renderer=new WorldRenderer())
                    {
                        renderer.Camera.aspect=16f/9f;renderer.Render(scene,1,1f/60f);
                        float current=1f,expected=renderer.Camera.orthographicSize;
                        float extent=BodyVisualState.DisplayRadius(scene.Bodies[0].Mass);
                        uint baseline=original.BaselineId;
                        foreach(uint coefficient in new uint[]{200,50,0,150})
                        {
                            var update=original.Clone();update.BaselineId=++baseline;update.Baseline.ViewCoe=coefficient;
                            scene.Apply(update);
                            Check(scene.ViewCoe==coefficient,"View-scale fixture failed to publish its target");
                            for(int frame=0;frame<4;frame++)
                            {
                                current=Mathf.Lerp(current,scene.ViewScale,Mathf.Max(0,delta));
                                float before=expected;
                                expected=Zoom(before,Size(extent,threeDimensional?scene.ViewScale:current),delta,threeDimensional);
                                renderer.Render(scene,1,delta);
                                Record("rebaseline_"+coefficient+"_frame_"+frame,renderer,delta,scene.ViewScale,current,before,expected);
                            }
                        }
                    }
                }

                AppearanceSettings.ThreeDimensional=false;
                var lifecycle=new ReplicatedScene();lifecycle.Apply(original.Clone());
                using(var renderer=new WorldRenderer())
                {
                    renderer.Camera.aspect=16f/9f;renderer.Render(lifecycle,1,.12f);
                    float extent=BodyVisualState.DisplayRadius(lifecycle.Bodies[0].Mass),current=1f;
                    var update=original.Clone();update.BaselineId++;update.Baseline.ViewCoe=200;lifecycle.Apply(update);
                    current=Mathf.Lerp(current,2,.12f);
                    float before=renderer.Camera.orthographicSize;
                    renderer.Render(lifecycle,1,.12f);
                    Record("lifecycle_prime",renderer,.12f,2,current,before,Zoom(before,Size(extent,current),.12f,false));
                    Body body=lifecycle.Bodies[0];lifecycle.Bodies[0]=new Body();
                    before=renderer.Camera.orthographicSize;renderer.Render(lifecycle,1,.32f);
                    Record("no_live_body",renderer,.32f,2,current,before,before);
                    lifecycle.Bodies[0]=body;current=Mathf.Lerp(current,2,.12f);
                    renderer.Render(lifecycle,1,.12f);
                    Record("same_life_return",renderer,.12f,2,current,before,Size(extent,current));
                    lifecycle.SpawnVersions[0]++;current=Mathf.Lerp(1,2,.12f);
                    before=renderer.Camera.orthographicSize;renderer.Render(lifecycle,1,.12f);
                    Record("actual_spawn_version",renderer,.12f,2,current,before,Size(extent,current));
                    AppearanceSettings.ThreeDimensional=true;current=Mathf.Lerp(current,2,.32f);
                    before=renderer.Camera.orthographicSize;renderer.Render(lifecycle,1,.32f);
                    Record("legacy_3d_target",renderer,.32f,2,current,before,Zoom(before,Size(extent,2),.32f,true));
                    AppearanceSettings.ThreeDimensional=false;current=Mathf.Lerp(current,2,.12f);
                    before=renderer.Camera.orthographicSize;renderer.Render(lifecycle,1,.12f);
                    Record("return_to_2d",renderer,.12f,2,current,before,Zoom(before,Size(extent,current),.12f,false));
                }

                var owners=original.Clone();owners.Baseline.PlayersCount=2;owners.Baseline.ViewCoe=200;
                Check(owners.Baseline.Entities.Count==1&&owners.Baseline.Entities[0].Kind==EntityKind.Body,
                    "Owner fixture requires exactly one initial body");
                var secondPlayer=owners.Baseline.Players[0].Clone();secondPlayer.Slot=1;secondPlayer.SpawnVersion=7;
                owners.Baseline.Players.Add(secondPlayer);
                var secondBody=owners.Baseline.Entities[0].Clone();
                secondBody.EntityId=(secondBody.EntityId&0xFFFFFFFF00000000UL)|17UL;secondBody.OwnerSlot=1;
                owners.Baseline.Entities.Add(secondBody);
                var canonical=new CanonicalState{ServerTick=owners.ServerTick,ObservedSlot=owners.Baseline.ObservedSlot,
                    View=owners.Baseline.View,OwnedPrediction=owners.Baseline.OwnedPrediction};
                canonical.Entities.Add(owners.Baseline.Entities);canonical.Players.Add(owners.Baseline.Players);
                using(var hash=System.Security.Cryptography.SHA256.Create())
                    owners.Baseline.StateSha256=ByteString.CopyFrom(hash.ComputeHash(canonical.ToByteArray()));
                File.WriteAllBytes(Path.Combine(FixtureDirectory(),"viewscale-owners.pb"),owners.ToByteArray());
                var ownerScene=new ReplicatedScene();ownerScene.Apply(owners);
                using(var renderer=new WorldRenderer())
                {
                    renderer.Camera.aspect=16f/9f;
                    float extent=BodyVisualState.DisplayRadius(ownerScene.Bodies[0].Mass),current=Mathf.Lerp(1,2,.12f);
                    renderer.Render(ownerScene,1,.12f,0);
                    Record("initial_nondefault_target",renderer,.12f,2,current,20,Size(extent,current));
                    float before=renderer.Camera.orthographicSize;renderer.Render(ownerScene,1,0,1);
                    Record("owner_switch_preserves_scale",renderer,0,2,current,before,Size(extent,current));
                    before=renderer.Camera.orthographicSize;renderer.Render(ownerScene,1,0,0);
                    Record("owner_switch_back_before_gap",renderer,0,2,current,before,Size(extent,current));
                    Body delayedBody=ownerScene.Bodies[16];ownerScene.Bodies[16]=new Body();
                    before=renderer.Camera.orthographicSize;renderer.Render(ownerScene,1,0,1);
                    Record("owner_switch_to_empty",renderer,0,2,current,before,before);
                    ownerScene.Bodies[16]=delayedBody;renderer.Render(ownerScene,1,0,1);
                    Record("owner_delayed_live",renderer,0,2,current,before,Size(extent,current));
                    ownerScene.SpawnVersions[1]++;
                    before=renderer.Camera.orthographicSize;renderer.Render(ownerScene,1,0,1);
                    Record("same_owner_spawn_resets_scale",renderer,0,2,1,before,Size(extent,1));
                    before=renderer.Camera.orthographicSize;renderer.Render(ownerScene,1,0,0);
                    Record("owner_switch_back_preserves_scale",renderer,0,2,1,before,Size(extent,1));
                }
                report.passed=report.failures==0;
                Check(report.passed,"View-scale trajectory differs from official interpolation: failures="+report.failures+" max_error="+report.maxError);
                Debug.Log("OFFICIAL_CAMERA_VIEW_SCALE PASS checks="+report.checks+" full_delta pre_nonlinear_scale rebaseline no_body respawn legacy_3d");
            }
            finally
            {
                report.frames=rows.ToArray();
                for(int i=0;i<keys.Length;i++)
                {if(saved[i].HasValue)PlayerPrefs.SetInt(keys[i],saved[i].Value);else PlayerPrefs.DeleteKey(keys[i]);}
                PlayerPrefs.Save();
                File.WriteAllText(Path.Combine(FixtureDirectory(),"camera-viewscale-frames.json"),JsonUtility.ToJson(report,true));
            }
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
                Load("half");Draw(600);float half=renderer.Camera.orthographicSize;
                Load("double");Draw(600);float doubled=renderer.Camera.orthographicSize;
                // In this score range the official 8/sqrt branch is active.
                // Scaling after that response would produce 0.5x/2x instead.
                Check(Mathf.Abs(half/ordinary-1/Mathf.Sqrt(2))<.002f&&Mathf.Abs(doubled/ordinary-Mathf.Sqrt(2))<.002f,
                    "Server coefficient was absent or applied after the nonlinear camera response");
                Load("reset");Draw(600);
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
