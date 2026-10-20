using System;
using System.IO;
using System.Reflection;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.Runtime;
using Google.Protobuf;
using UnityEditor;
using UnityEngine;

namespace Ball.Editor
{
    public static class OfficialBodyVisualVerification
    {
        private static void Check(bool value,string reason)
        { if(!value)throw new InvalidOperationException(reason); }
        private static void Near(float actual,float expected,string reason)
        { Check(Mathf.Abs(actual-expected)<.00003f,reason+": "+actual+" expected "+expected); }

        public static void Run()
        {
            const string preference="appearance.mergeAnimationOffset";
            bool hadPreference=PlayerPrefs.HasKey(preference);
            int savedPreference=PlayerPrefs.GetInt(preference);
            bool savedThreeDimensional=AppearanceSettings.ThreeDimensional;
            try
            {
                AppearanceSettings.ThreeDimensional=false;
                PlayerPrefs.DeleteKey(preference);
                Check(AppearanceSettings.MergeAnimationOffset==0,"Fresh animation setting must be zero");
                VerifyGoldenCurves();
                VerifyRetargetAndThreshold();
                VerifyRenderer();
                VerifyRendererClock();
                VerifyOwnedClockMigration();
                VerifyLatestNetworkRenderer();
                Debug.Log("OFFICIAL_BODY_VISUAL_VERIFICATION PASS fixed_deadline coefficient_offset retarget threshold immediate_removal camera_independence absolute_game_clock low_fps skipped_render owned_clock_migration");
            }
            catch(Exception error)
            {
                Debug.LogException(error);
                if(Application.isBatchMode)EditorApplication.Exit(1);
                throw;
            }
            finally
            {
                if(hadPreference)PlayerPrefs.SetInt(preference,savedPreference);
                else PlayerPrefs.DeleteKey(preference);
                AppearanceSettings.ThreeDimensional=savedThreeDimensional;
                PlayerPrefs.Save();
            }
        }

        private static void VerifyGoldenCurves()
        {
            // DrawCircle IL: ASetRadius 1.7 deadline; ASettingRadius adds
            // (target-current)*Clamp01(1-remaining*(.588+setting*.001)).
            // These hand-derived checkpoints use radii 6.43 -> 12.85 and
            // absolute animation times 0, .1, .2, .4, .7 and 1.3 seconds.
            float[] steps={0,.1f,.1f,.2f,.3f,.6f};
            float[] expected={6.432568f,6.812480f,7.524907f,8.779499f,10.456546f,12.287060f};
            AppearanceSettings.MergeAnimationOffset=0;
            var state=new BodyVisualState();
            Near(state.Advance(1,1000,0),6.43f,"Quantized ordinary radius");
            var samples=new float[steps.Length];
            for(int i=0;i<steps.Length;i++)
            {
                samples[i]=state.Advance(1,4000,steps[i]);
                Near(samples[i],expected[i],"Ordinary radius checkpoint "+i);
            }
            var fixture=new CurveFixture{steps=steps,expected=expected,actual=samples};
            string[] args=Environment.GetCommandLineArgs();
            int outputAt=Array.IndexOf(args,"-officialBodyVisualReport");
            string path=outputAt>=0&&outputAt+1<args.Length?Path.GetFullPath(args[outputAt+1]):
                Path.GetFullPath(Path.Combine(Application.dataPath,"../../work/official-feel-20261020/body-radius-curve.json"));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path,JsonUtility.ToJson(fixture,true));

            // The setting adjusts the captured coefficient, not the deadline.
            AppearanceSettings.MergeAnimationOffset=-10;
            state=new BodyVisualState();state.Advance(1,1000,0);
            Near(state.Advance(1,4000,0),6.541708f,"Negative coefficient offset at retarget");
            Near(state.Advance(1,4000,.1f),7.016092f,"Negative coefficient offset at .1s");
            AppearanceSettings.MergeAnimationOffset=10;
            state=new BodyVisualState();state.Advance(1,1000,0);
            Near(state.Advance(1,4000,0),6.43f,"Positive coefficient offset initial clamp");
            Near(state.Advance(1,4000,.1f),6.707344f,"Positive coefficient offset at .1s");
            AppearanceSettings.MergeAnimationOffset=0;
            state=new BodyVisualState();state.Advance(1,1000,0);state.Advance(1,4000,0);state.Advance(1,4000,.1f);
            AppearanceSettings.MergeAnimationOffset=10;
            Near(state.Advance(1,4000,.1f),7.524907f,"An active animation must retain its captured coefficient");
            float beforeDeadline=state.Advance(1,4000,1.6f);
            Near(beforeDeadline,7.524907f,"An expired animation must stop without a synthetic final snap");
        }

        private static void VerifyRetargetAndThreshold()
        {
            AppearanceSettings.MergeAnimationOffset=0;
            var state=new BodyVisualState();state.Advance(1,1000,0);
            float[] masses={1500,2000,3000,4000};
            float[] expected={6.430576f,6.431640f,6.433519f,6.436086f};
            for(int i=0;i<masses.Length;i++)
                Near(state.Advance(1,masses[i],1f/60),expected[i],"Continuous score changes must restart the deadline "+i);

            state=new BodyVisualState();state.Advance(1,1000,0);state.Advance(1,4000,0);state.Advance(1,4000,.1f);
            Near(state.Advance(1,4001,.1f),6.814895f,"Equal quantized target radii must still restart on a score change");

            state=new BodyVisualState();state.Advance(1,1000,0,.025f);
            Near(state.Advance(1,1004,0,.025f),6.44f,"Subpixel radius change must be immediate");
            Near(state.Advance(1,1016,0,.025f),6.440016f,"A larger radius change must animate");
            Near(state.Advance(2,50,0,.025f),BodyVisualState.DisplayRadius(50),"A new life must not inherit radius animation");
        }

        private static void VerifyRenderer()
        {
            AppearanceSettings.MergeAnimationOffset=0;
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Practice,players:2,foodCount:0,minimumViruses:0));
            Array.Clear(simulation.Bodies,0,simulation.Bodies.Length);
            simulation.Bodies[0]=new Body{Active=true,Owner=0,Generation=1,Mass=1000,Position=new V2(100,100),Previous=new V2(100,100)};
            simulation.Bodies[16]=new Body{Active=true,Owner=1,Generation=1,Mass=1000,Position=new V2(100,100),Previous=new V2(100,100)};
            var renderer=new WorldRenderer();
            try
            {
                renderer.Camera.aspect=16f/9f;
                renderer.Render(simulation,1,1f/60);
                NetworkPresentation.BodyPresentationSample sample;float radius;
                Check(renderer.TryGetBodyVisual(0,out sample,out radius),"Initial source body missing");
                Near(radius,6.43f,"Renderer initial radius");
                simulation.Bodies[0].Mass=1004;
                renderer.Render(simulation,1,1f/60);
                Check(renderer.TryGetBodyVisual(0,out sample,out radius),"Small-change source missing");
                Near(radius,6.44f,"Renderer must supply the current camera-size animation threshold");

                simulation.Bodies[0].Mass=2004;
                simulation.Bodies[16].Active=false;
                renderer.Render(simulation,1,1f/60);
                V2 position;
                Check(renderer.ActiveBodies==1&&!renderer.TryGetBodyPosition(16,out position),"Ordinary consumed bodies must disappear on the presented removal frame");
                Check(renderer.TryGetBodyVisual(0,out sample,out radius)&&radius>6.44f&&radius<6.442f,"The receiver must retain a continuous radius at ingestion");
                simulation.Bodies[0].Position+=new V2(.5f,.25f);
                simulation.Bodies[0].Previous=simulation.Bodies[0].Position;
                renderer.Render(simulation,1,1f/60);
                Near(renderer.Camera.transform.position.x,100.5f,"Radius animation must not damp camera translation");
                Near(renderer.Camera.transform.position.y,100.25f,"Radius animation must not damp camera translation");
            }
            finally{renderer.Dispose();}
        }

        private static MatchSimulation RadiusWorld()
        {
            var world=new MatchSimulation(new MatchConfig(GameMode.Practice,players:2,foodCount:0,minimumViruses:0));
            Array.Clear(world.Bodies,0,world.Bodies.Length);
            world.Bodies[0]=new Body{Active=true,Owner=0,Generation=1,Mass=1000,Position=new V2(100,100),Previous=new V2(100,100)};
            return world;
        }

        private static void VerifyRendererClock()
        {
            AppearanceSettings.MergeAnimationOffset=0;
            var world=RadiusWorld();
            var renderer=new WorldRenderer();
            float Draw(float now,float motionDelta=.02f)
            {
                renderer.RenderAtGameTime(world,1,motionDelta,now);
                NetworkPresentation.BodyPresentationSample sample;float radius;
                Check(renderer.TryGetBodyVisual(0,out sample,out radius),"Clock fixture body missing");
                return radius;
            }
            void Reset()
            {
                renderer.Dispose();renderer=new WorldRenderer();
                world.Bodies[0].Mass=1000;Draw(0);
                world.Bodies[0].Mass=4000;
            }
            try
            {
                Reset();
                float[] times={0,.2f,.4f,.6f,.8f,1,1.2f,1.4f,1.6f,1.8f};
                float[] expected={6.432568f,7.189825f,8.523362f,10.051531f,11.369050f,
                    12.240441f,12.670790f,12.818388f,12.848142f,12.848142f};
                for(int i=0;i<times.Length;i++)
                    Near(Draw(times[i],.2f),expected[i],"Actual 5 FPS renderer must retain the source game-clock deadline "+i);

                Reset();Draw(0);
                Near(Draw(.2f),7.189825f,"Animation clock must advance independently of bounded motion delta");
                // DrawCircle interpolates once per rendered frame even when
                // the game clock is unchanged; its remaining time stays fixed.
                Near(Draw(.2f),7.857726f,"An unchanged clock must reuse the same interpolation progress");

                Reset();Draw(0);Near(Draw(.1f),6.812480f,"Skipped-render initial point");
                Near(Draw(1.3f,.01f),11.429976f,"Time without rendering must still count toward the deadline");

                Reset();Draw(0);Near(Draw(.2f),7.189825f,"Deadline initial point");
                Near(Draw(1.8f,.01f),7.189825f,"A missed deadline must stop without an extra interpolation or snap");
                Near(Draw(5,.01f),7.189825f,"Expired animation must remain stopped");
                world.Bodies[0].Mass=4001;
                Near(Draw(5),7.192089f,"A new score must start a fresh deadline despite an equal quantized target");
                Check(Draw(6.6f)>12,"Retarget must use its new absolute deadline");

                renderer.Dispose();renderer=new WorldRenderer();world.Bodies[0].Mass=1000;renderer.Render(world,1,0);
                world.Bodies[0].Mass=4000;renderer.Render(world,1,0);renderer.Render(world,1,.2f);
                NetworkPresentation.BodyPresentationSample legacySample;float legacyRadius;
                Check(renderer.TryGetBodyVisual(0,out legacySample,out legacyRadius),"Synthetic-clock body missing");
                Near(legacyRadius,7.189825f,"Existing Render API must preserve the full synthetic animation delta");
            }
            finally{renderer.Dispose();}
        }

        private static void VerifyOwnedClockMigration()
        {
            AppearanceSettings.MergeAnimationOffset=0;
            var world=RadiusWorld();var prediction=new NetworkPrediction();var presentation=new NetworkPresentation();
            var owned=prediction.Owned;
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
            // Inject presented owned samples to isolate renderer migration from
            // receipt matching, which has its own network/authority checks.
            typeof(NetworkOwnedPrediction).GetField("authority",fields).SetValue(owned,world.CaptureOwnedState(0));
            typeof(NetworkOwnedPrediction).GetField("sampling",fields).SetValue(owned,true);
            typeof(NetworkOwnedPrediction).GetField("actionsEnabled",fields).SetValue(owned,true);
            var samples=(Body[])typeof(NetworkOwnedPrediction).GetField("samples",fields).GetValue(owned);
            var identities=(ulong[])typeof(NetworkOwnedPrediction).GetField("sampleBodyIdentities",fields).GetValue(owned);
            samples[0]=world.Bodies[0];identities[0]=0x123456789ul;
            var renderer=new WorldRenderer();
            float Draw(int slot,float now)
            {
                renderer.RenderAtGameTime(world,1,.02f,0,prediction,presentation,now);
                NetworkPresentation.BodyPresentationSample sample;float radius;
                Check(renderer.TryGetBodyVisual(slot,out sample,out radius)&&sample.VisualIdentity==0x123456789ul,
                    "Owned clock fixture lost its stable visual identity");
                return radius;
            }
            try
            {
                Draw(0,0);samples[0].Mass=4000;Draw(0,0);
                Near(Draw(0,.2f),7.189825f,"Owned animation clock initial point");
                samples[3]=samples[0];samples[3].Generation=77;samples[0]=default;
                identities[3]=identities[0];identities[0]=0;
                Near(Draw(3,.6f),9.188999f,"Canonical slot/life migration must retain the animation clock and current radius");
                V2 ignored;
                Check(!renderer.TryGetBodyPosition(0,out ignored),"Owned clock migration rendered the old slot twice");
                Near(Draw(3,1.8f),9.188999f,"Owned migration must retain the original absolute deadline");
            }
            finally{renderer.Dispose();}
        }

        private static void VerifyLatestNetworkRenderer()
        {
            var scene=new ReplicatedScene();
            var presentation=new NetworkPresentation(true);
            var renderer=new WorldRenderer();
            uint state=0;
            var view=new ViewRect{MaxX=250*1024,MaxY=250*1024};
            var players=new[]{new PlayerView{Slot=0,Nickname="Owner",SpawnVersion=1},
                new PlayerView{Slot=1,Nickname="Remote",SpawnVersion=1}};
            Entity BodyEntity(int slot,int mass) => new Entity{EntityId=(1ul<<32)|(uint)(slot+1),
                Kind=EntityKind.Body,OwnerSlot=(uint)(slot/16),LifeGeneration=1,
                X=100*1024,Y=100*1024,Mass=(uint)(mass*1024)};
            void Apply(int remoteMass)
            {
                var entities=remoteMass>0?new[]{BodyEntity(0,1000),BodyEntity(16,remoteMass)}:new[]{BodyEntity(0,1000)};
                var canonical=new CanonicalState{ServerTick=state+1,View=view};
                canonical.Entities.Add(entities);canonical.Players.Add(players);
                ByteString hash;
                using(var sha=System.Security.Cryptography.SHA256.Create())hash=ByteString.CopyFrom(sha.ComputeHash(canonical.ToByteArray()));
                var message=new Envelope{ProtocolVersion=1,RoomId="RADIUS-LIFECYCLE",RoomGeneration=1,
                    SessionGeneration=1,SubscriptionGeneration=1,BaselineId=1,ServerTick=state+1};
                if(state==0)
                {
                    message.Baseline=new SceneBaseline{StateId=++state,PlayersCount=2,ControlledSlot=0,Mode="free",
                        DurationTicks=22500,WorldSize=250*1024,StepMillis=40,CoordinateScale=1024,MassScale=1024,
                        SimulationVersion=MatchSimulation.SimulationVersion,View=view,StateSha256=hash};
                    message.Baseline.Entities.Add(entities);message.Baseline.Players.Add(players);
                }
                else
                {
                    message.Delta=new Ball.Network.V1.SceneDelta{BaseStateId=state,StateId=++state,View=view,StateSha256=hash};
                    message.Delta.Upserts.Add(entities);message.Delta.Players.Add(players);
                    if(remoteMass==0)message.Delta.Removals.Add(new EntityRemoval{EntityId=(1ul<<32)|17,LifeGeneration=1});
                }
                scene.Apply(message);presentation.Capture(scene,state*.04);
                renderer.Render(scene,1,1f/60,0,null,presentation);
            }
            try
            {
                NetworkPresentation.BodyPresentationSample sample;float radius;
                Apply(1000);
                Check(renderer.TryGetBodyVisual(16,out sample,out radius),"Latest renderer remote birth missing");
                Apply(4000);
                Check(renderer.TryGetBodyVisual(16,out sample,out radius)&&sample.Mass==4000&&radius<6.44f,
                    "Latest renderer must use confirmed mass with continuous visible radius");
                Apply(0);
                Check(!renderer.TryGetBodyVisual(16,out sample,out radius),"Latest renderer delayed a confirmed removal");
                Apply(100);
                Check(renderer.TryGetBodyVisual(16,out sample,out radius),"Same-generation AOI reentry missing");
                Near(radius,BodyVisualState.DisplayRadius(100),"AOI reentry inherited the previous visible radius");
            }
            finally{renderer.Dispose();}
        }

        [Serializable] private sealed class CurveFixture
        { public float[] steps,expected,actual; }
    }
}
