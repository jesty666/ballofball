using System;
using System.Collections.Generic;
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
                VerifyMultiFragmentFeedRadius();
                VerifyRenderer();
                VerifyRendererClock();
                VerifyOwnedClockMigration();
                VerifyLatestNetworkRenderer();
                VerifyBatchedNetworkScores();
                Debug.Log("OFFICIAL_BODY_VISUAL_VERIFICATION PASS fixed_deadline coefficient_offset retarget threshold multi_fragment_feed_radius immediate_removal camera_independence absolute_game_clock low_fps skipped_render owned_clock_migration batched_score_events intermediate_snap score_event_lifecycle");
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

        private static void VerifyMultiFragmentFeedRadius()
        {
            var single=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,minimumViruses:0,playerStartMass:4000));
            var singleRenderer=new WorldRenderer();
            try
            {
                singleRenderer.RenderAtGameTime(single,1,1f/60,0);
                float singleBefore=BodyVisualState.DisplayRadius(single.Bodies[0].Mass);
                float singleTarget=BodyVisualState.DisplayRadius(single.Bodies[0].Mass-14);
                float singleThreshold=singleRenderer.Camera.orthographicSize*.00125f;
                Check(Mathf.Abs(singleBefore-singleTarget)<singleThreshold,
                    "Single-fragment feed fixture must remain below the ordinary snap threshold");
                single.Bodies[0].Mass-=14;
                singleRenderer.RenderAtGameTime(single,1,1f/60,.04f);
                NetworkPresentation.BodyPresentationSample sample;float radius;
                Check(singleRenderer.TryGetBodyVisual(0,out sample,out radius),"Single-fragment feed body missing");
                Near(radius,singleTarget,"Single-fragment subpixel feed must retain the ordinary snap behavior");
            }
            finally { singleRenderer.Dispose(); }

            var split=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,minimumViruses:0,playerStartMass:8000));
            split.Step(new PlayerCommand{Direction=new V2(1,0)});
            split.Step(new PlayerCommand{Direction=new V2(1,0),Split=true});
            Check(split.Bodies[0].Active&&split.Bodies[1].Active&&
                Mathf.Abs(split.Bodies[0].Mass-4000)<.001f&&Mathf.Abs(split.Bodies[1].Mass-4000)<.001f,
                "Double-fragment fixture must use the actual split path");
            var splitRenderer=new WorldRenderer();
            try
            {
                NetworkPresentation.BodyPresentationSample sample;float radius;
                splitRenderer.RenderAtGameTime(split,1,1f/60,0);
                float before=BodyVisualState.DisplayRadius(split.Bodies[0].Mass);
                float target=BodyVisualState.DisplayRadius(split.Bodies[0].Mass-14);
                float threshold=splitRenderer.Camera.orthographicSize*.00125f;
                Check(Mathf.Abs(before-target)<threshold&&Mathf.Abs(before-target)>threshold*.5f,
                    "Double-fragment feed fixture must cross the aggregate snap budget");
                split.Bodies[0].Mass-=14;split.Bodies[1].Mass-=14;
                splitRenderer.RenderAtGameTime(split,1,1f/60,.04f);
                Check(splitRenderer.TryGetBodyVisual(0,out sample,out radius),"First split feed body missing");
                Near(radius,before,"First fragment feed must animate when two subpixel changes would otherwise accumulate");
                Check(splitRenderer.TryGetBodyVisual(1,out sample,out radius),"Second split feed body missing");
                Near(radius,before,"Second fragment feed must animate when two subpixel changes would otherwise accumulate");
            }
            finally { splitRenderer.Dispose(); }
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

        private static void VerifyBatchedNetworkScores()
        {
            AppearanceSettings.MergeAnimationOffset=0;
            var failures=new List<string>();
            var rows=new List<CommitFixtureRow>();
            int checks=0;
            float maxError=0;
            void Record(float actual,float expected,float now,string reason)
            {
                float error=Mathf.Abs(actual-expected);
                maxError=Mathf.Max(maxError,error);
                checks++;
                rows.Add(new CommitFixtureRow{name=reason,gameTime=now,expected=expected,actual=actual,
                    error=error,passed=error<.00003f});
                if(error>=.00003f)
                    failures.Add(reason+": "+actual.ToString("R")+" expected "+expected.ToString("R"));
            }
            void Draw(NetworkScoreFixture fixture,float now,string reason,float golden=float.NaN)
            {
                float expected=fixture.Reference.Draw(now);
                if(!float.IsNaN(golden))Near(expected,golden,"Official score-event reference: "+reason);
                Record(fixture.Draw(now),expected,now,reason);
            }
            void StartGrowth(NetworkScoreFixture fixture)
            {
                fixture.Commit(1000,0);Draw(fixture,0,"Initial committed radius",6.43f);
                fixture.Commit(4000,0);Draw(fixture,0,"Initial animation frame",6.432568f);
                Draw(fixture,.2f,"Initial animation at .2s",7.189825f);
            }

            using(var fixture=new NetworkScoreFixture())
            {
                StartGrowth(fixture);
                fixture.Commit(4000,.4f);fixture.Commit(4000,.4f);
                Draw(fixture,.4f,"Equal scores must not restart the deadline",8.523362f);
            }
            using(var fixture=new NetworkScoreFixture())
            {
                StartGrowth(fixture);
                fixture.Commit(4014,.4f);fixture.Commit(4000,.4f);
                Draw(fixture,.4f,"A transient score change must survive a return to the rendered score",7.192089f);
                Draw(fixture,.6f,"A score batch must interpolate only once per draw");
            }
            using(var fixture=new NetworkScoreFixture())
            {
                StartGrowth(fixture);
                fixture.Commit(4001,.4f);fixture.Commit(4000,.4f);
                Draw(fixture,.4f,"Changed scores with equal quantized radii must still restart",7.192089f);
            }
            using(var fixture=new NetworkScoreFixture())
            {
                fixture.Commit(1000,0);Draw(fixture,0,"Intermediate-snap initial radius",6.43f);
                fixture.Commit(1004,.2f);fixture.Commit(4000,.2f);
                Draw(fixture,.2f,"An intermediate subpixel snap must precede the later animation",6.442564f);
            }
            using(var fixture=new NetworkScoreFixture())
            {
                StartGrowth(fixture);
                fixture.Commit(4014,.4f);fixture.Commit(50,.4f,life:2);
                Draw(fixture,.4f,"A new life must discard the previous life's score batch");
                fixture.Commit(50,.6f,life:2);
                Draw(fixture,.6f,"A repeated new-life score must remain settled");
            }
            using(var fixture=new NetworkScoreFixture())
            {
                StartGrowth(fixture);
                fixture.Commit(4014,.4f);fixture.Commit(0,.4f);fixture.Commit(100,.4f);
                Draw(fixture,.4f,"Same-life AOI reentry must discard the removed body's score batch");
            }
            using(var fixture=new NetworkScoreFixture())
            {
                StartGrowth(fixture);
                fixture.Commit(4014,.4f);fixture.Commit(1000,.4f,spawn:2);
                Draw(fixture,.4f,"A new spawn must discard scores from the previous spawn");
            }
            using(var fixture=new NetworkScoreFixture())
            {
                StartGrowth(fixture);
                fixture.Commit(4014,.4f,arrival:100);fixture.Commit(4000,.4f,arrival:100.01);
                Draw(fixture,2.2f,"Skipped rendering must expire the receive-time deadline",7.189825f);
                Draw(fixture,2.4f,"An expired received animation must remain stopped",7.189825f);
            }
            using(var fixture=new NetworkScoreFixture())
            {
                fixture.Commit(1000,0,arrival:100);
                fixture.Commit(1004,.25f,arrival:100.01);fixture.Commit(4000,.25f,arrival:100.02);
                Record(fixture.RenderTime,fixture.FirstBatchRenderTime,.25f,
                    "Score receipt must keep the first-batch playhead at the latest commit");
                Draw(fixture,.25f,"First-batch receipts must defer interpolation until the first draw",6.442564f);
            }
            using(var fixture=new NetworkScoreFixture())
            {
                StartGrowth(fixture);
                uint oldEpoch=fixture.Epoch;
                fixture.ReplacePresentation(.4f,100);
                Record(fixture.Epoch,oldEpoch,.4f,"The replacement fixture must reuse the same numeric epoch");
                Draw(fixture,.4f,"A different presentation instance must reset the old visual state",12.85f);
            }
            using(var fixture=new NetworkScoreFixture())
            {
                StartGrowth(fixture);
                uint oldEpoch=fixture.Epoch;
                fixture.ResetPresentation(.4f,100);
                Record(fixture.Epoch!=oldEpoch?1:0,1,.4f,"Resetting one presentation must issue a fresh epoch");
                Draw(fixture,.4f,"A reset presentation must reset the old visual state",12.85f);
            }
            using(var fixture=new NetworkScoreFixture())
            {
                StartGrowth(fixture);
                try
                {
                    AppearanceSettings.MergeAnimationOffset=-10;
                    fixture.Commit(4014,.4f);fixture.Commit(4000,.4f);
                    AppearanceSettings.MergeAnimationOffset=10;
                    Draw(fixture,.4f,"Rendering must retain the coefficient captured by the score receipt");
                }
                finally { AppearanceSettings.MergeAnimationOffset=0; }
            }
            {
                var scene=new ReplicatedScene();
                var presentation=new NetworkPresentation(true);
                var renderer=new WorldRenderer();
                var view=new ViewRect{MaxX=250*1024,MaxY=250*1024};
                var players=new[]{new PlayerView{Slot=0,Nickname="Owner",SpawnVersion=1},
                    new PlayerView{Slot=1,Nickname="Remote",SpawnVersion=1}};
                void Baseline(uint id,uint tick,int mass,float gameTime,double arrival)
                {
                    var body=new Entity{EntityId=(1ul<<32)|1,Kind=EntityKind.Body,OwnerSlot=0,
                        LifeGeneration=1,X=100*1024,Y=100*1024,Mass=(uint)(mass*1024)};
                    var canonical=new CanonicalState{ServerTick=tick,View=view};
                    canonical.Entities.Add(body);canonical.Players.Add(players);
                    ByteString hash;
                    using(var sha=System.Security.Cryptography.SHA256.Create())hash=ByteString.CopyFrom(sha.ComputeHash(canonical.ToByteArray()));
                    var baseline=new SceneBaseline{StateId=id,PlayersCount=2,ControlledSlot=0,Mode="free",
                        DurationTicks=22500,WorldSize=250*1024,StepMillis=40,CoordinateScale=1024,MassScale=1024,
                        SimulationVersion=MatchSimulation.SimulationVersion,View=view,StateSha256=hash};
                    baseline.Entities.Add(body);baseline.Players.Add(players);
                    scene.Apply(new Envelope{ProtocolVersion=1,RoomId="RADIUS-CONTROLLED-FALLBACK",RoomGeneration=1,
                        SessionGeneration=1,SubscriptionGeneration=1,BaselineId=id,ServerTick=tick,Baseline=baseline});
                    presentation.Capture(scene,arrival);
                    NetworkScoreFixture.Receive(renderer,scene,presentation,gameTime);
                }
                try
                {
                    renderer.Camera.aspect=16f/9f;
                    Baseline(1,25,1000,0,0);presentation.Advance(.12);
                    renderer.RenderAtGameTime(scene,1,1f/60,0,null,presentation,.12f);
                    NetworkPresentation.BodyPresentationSample sample;float radius;
                    Check(renderer.TryGetBodyVisual(0,out sample,out radius),"Controlled source body missing");
                    Record(sample.Epoch!=0?1:0,1,.12f,"The controlled source must start with a buffered nonzero epoch");
                    Record(radius,6.43f,.12f,"The controlled source must start at its ordinary radius");

                    Baseline(2,100,4000,.4f,.4);
                    Record((float)presentation.OwnedRenderServerTimeSeconds,3.96f,.4f,
                        "A replacement baseline must begin ahead of the controlled playhead");
                    Record(presentation.TryBodySample(0,true,out sample)?1:0,0,.4f,
                        "The controlled bracket must be unavailable before the replacement baseline time");
                    renderer.RenderAtGameTime(scene,1,1f/60,0,null,presentation,.4f);
                    Check(renderer.TryGetBodyVisual(0,out sample,out radius)&&sample.Mass==4000&&sample.LifeGeneration==1&&sample.SpawnVersion==1,
                        "Controlled fallback did not use the replacement baseline body");
                    Record(sample.Epoch,0,.4f,"The controlled replacement must use the authoritative zero-epoch fallback");
                    Record(radius,12.85f,.4f,"A controlled zero-epoch fallback must reset the previous buffered visual state");
                }
                finally { renderer.Dispose(); }
            }
            var report=new CommitFixtureReport{passed=failures.Count==0,pipelinePresent=NetworkScoreFixture.PipelinePresent,
                checks=checks,failures=failures.Count,maxError=maxError,rows=rows.ToArray()};
            string[] args=Environment.GetCommandLineArgs();
            int outputAt=Array.IndexOf(args,"-officialBodyCommitReport");
            string path=outputAt>=0&&outputAt+1<args.Length?Path.GetFullPath(args[outputAt+1]):
                Path.GetFullPath(Path.Combine(Application.dataPath,"../../work/2026-10-20-feel-parity/e043-score-events/body-commit-report.json"));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path,JsonUtility.ToJson(report,true));
            Debug.Log("OFFICIAL_BODY_VISUAL_SCORE_EVENTS checks="+checks+" failures="+failures.Count);
            Check(failures.Count==0,"Batched network score events: "+string.Join("; ",failures));
        }

        private sealed class NetworkScoreFixture : IDisposable
        {
            private static readonly MethodInfo capture=typeof(WorldRenderer).GetMethod("CaptureNetworkBodyVisuals",
                BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,
                new[]{typeof(ReplicatedScene),typeof(NetworkPresentation),typeof(float)},null);
            public static bool PipelinePresent { get { return capture!=null; } }
            private readonly ReplicatedScene scene=new ReplicatedScene();
            private NetworkPresentation presentation=new NetworkPresentation(true);
            private readonly WorldRenderer renderer=new WorldRenderer();
            private readonly ViewRect view=new ViewRect{MaxX=250*1024,MaxY=250*1024};
            private uint state,remoteLife=1,remoteSpawn=1;
            private bool remoteActive;
            public OfficialRadiusReference Reference;
            public uint Epoch { get { return presentation.BodyEpoch(16); } }
            public float RenderTime { get { return (float)presentation.RenderServerTimeSeconds; } }
            public float FirstBatchRenderTime { get { return (float)(presentation.LatestServerTimeSeconds-presentation.BufferDelaySeconds); } }

            public NetworkScoreFixture()
            { renderer.Camera.aspect=16f/9f; }

            public void Commit(int mass,float gameTime,uint life=1,uint spawn=1,double arrival=double.NaN)
            {
                var players=new[]{new PlayerView{Slot=0,Nickname="Owner",SpawnVersion=1},
                    new PlayerView{Slot=1,Nickname="Remote",SpawnVersion=spawn}};
                Entity BodyEntity(int slot,int bodyMass,uint generation) => new Entity
                { EntityId=(1ul<<32)|(uint)(slot+1),Kind=EntityKind.Body,OwnerSlot=(uint)(slot/16),
                    LifeGeneration=generation,X=100*1024,Y=100*1024,Mass=(uint)(bodyMass*1024) };
                var entities=mass>0?new[]{BodyEntity(0,1000,1),BodyEntity(16,mass,life)}:new[]{BodyEntity(0,1000,1)};
                var canonical=new CanonicalState{ServerTick=state+1,View=view};
                canonical.Entities.Add(entities);canonical.Players.Add(players);
                ByteString hash;
                using(var sha=System.Security.Cryptography.SHA256.Create())hash=ByteString.CopyFrom(sha.ComputeHash(canonical.ToByteArray()));
                var message=new Envelope{ProtocolVersion=1,RoomId="RADIUS-SCORE-EVENTS",RoomGeneration=1,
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
                    if(mass==0&&remoteActive)
                        message.Delta.Removals.Add(new EntityRemoval{EntityId=(1ul<<32)|17,LifeGeneration=remoteLife});
                }
                scene.Apply(message);Capture(gameTime,double.IsNaN(arrival)?state*.04:arrival);
                if(mass<=0||!remoteActive||remoteLife!=life||remoteSpawn!=spawn)Reference=default;
                if(mass>0)Reference.SetScore(mass,gameTime,renderer.Camera.orthographicSize*.00125f);
                remoteActive=mass>0;remoteLife=life;remoteSpawn=spawn;
            }

            private void Capture(float gameTime,double arrival)
            {
                presentation.Capture(scene,arrival);
                Receive(renderer,scene,presentation,gameTime);
            }

            public static void Receive(WorldRenderer target,ReplicatedScene scene,NetworkPresentation presentation,float gameTime)
            {
                // The optional hook keeps this fixture runnable against the
                // render-only implementation for a genuine numeric red run.
                if(capture!=null)capture.Invoke(target,new object[]{scene,presentation,gameTime});
            }

            public void ReplacePresentation(float gameTime,double arrival)
            {
                presentation=new NetworkPresentation(true);
                Reference=default;Capture(gameTime,arrival);
                Reference.SetScore(scene.Bodies[16].Mass,gameTime,renderer.Camera.orthographicSize*.00125f);
            }

            public void ResetPresentation(float gameTime,double arrival)
            {
                presentation.Reset();
                Reference=default;Capture(gameTime,arrival);
                Reference.SetScore(scene.Bodies[16].Mass,gameTime,renderer.Camera.orthographicSize*.00125f);
            }

            public float Draw(float gameTime)
            {
                renderer.RenderAtGameTime(scene,1,1f/60,0,null,presentation,gameTime);
                NetworkPresentation.BodyPresentationSample sample;float radius;
                Check(renderer.TryGetBodyVisual(16,out sample,out radius),"Committed score-event body missing");
                Check(sample.Mass==scene.Bodies[16].Mass&&sample.LifeGeneration==remoteLife&&sample.SpawnVersion==remoteSpawn,
                    "Score-event fixture did not sample the latest committed body");
                return radius;
            }

            public void Dispose() { renderer.Dispose(); }
        }

        // DrawCircle SetScore/SetRadius side effects and ASettingRadius are
        // deliberately separate: score commits never advance interpolation.
        private struct OfficialRadiusReference
        {
            private float score,radius,target,deadline,coefficient;
            private bool initialized,animating;

            public void SetScore(float nextScore,float gameTime,float scaleSize)
            {
                float nextRadius=(int)(Mathf.Sqrt(nextScore*.165f+.6f)*50f)*.01f;
                if(!initialized)
                { initialized=true;score=nextScore;radius=target=nextRadius;return; }
                if(score==nextScore)return;
                score=nextScore;target=nextRadius;
                animating=Mathf.Abs(radius-target)>scaleSize;
                if(animating)
                { deadline=gameTime+1.7f;coefficient=.588f+AppearanceSettings.MergeAnimationOffset*.001f; }
                else { deadline=0;radius=target; }
            }

            public float Draw(float gameTime)
            {
                if(!animating)return radius;
                if(deadline<gameTime) { animating=false;return radius; }
                float progress=Mathf.Clamp01(1-(deadline-gameTime)*coefficient);
                radius+=(target-radius)*progress;
                return radius;
            }
        }

        [Serializable] private sealed class CurveFixture
        { public float[] steps,expected,actual; }
        [Serializable] private sealed class CommitFixtureReport
        { public bool passed,pipelinePresent;public int checks,failures;public float maxError;public CommitFixtureRow[] rows; }
        [Serializable] private sealed class CommitFixtureRow
        { public string name;public float gameTime,expected,actual,error;public bool passed; }
    }
}
