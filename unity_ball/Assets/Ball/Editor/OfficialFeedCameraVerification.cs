using System;
using System.Collections.Generic;
using System.IO;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.Runtime;
using UnityEngine;

namespace Ball.Editor
{
    public static class OfficialFeedCameraVerification
    {
        [Serializable] private sealed class Fixture { public int format,stepMillis;public Scenario[] scenarios; }
        [Serializable] private sealed class Scenario { public string id;public int fragmentCount;public Frame[] frames; }
        [Serializable] private sealed class Frame
        {
            public string file;public double localTimeSeconds;public uint authorityTick;
            public Submission submit;public Birth[] births;public Death[] deaths;public float authorityMass;
        }
        [Serializable] private sealed class Submission { public bool hasControl;public double localTimeSeconds;public Control control; }
        [Serializable] private sealed class Control
        {
            public uint controlSeq,feedStreamSeq;public int steering,directionX,directionY;
            public bool feedHeld,centeredFeed,targetRelativeFeed;
            public ControlFrame ToWire() { return new ControlFrame { ControlSeq=controlSeq,Steering=(SteeringIntent)steering,
                DirectionX=directionX,DirectionY=directionY,FeedHeld=feedHeld,FeedStreamSeq=feedStreamSeq,
                CenteredFeed=centeredFeed,TargetRelativeFeed=targetRelativeFeed }; }
        }
        [Serializable] private sealed class Birth { public int slot,lifeGeneration; }
        [Serializable] private sealed class Death { public int slot,lifeGeneration; }
        [Serializable] private sealed class Report
        {
            public bool passed;public int checks;public string error="";public Trial[] trials;
            public string comparison="Actual Full Domain feed birth, natural re-ingestion, serialized authority, action prediction and renderer. Official ordinary camera is independently evaluated from presented positions and direct target display radii, without an additional radius filter. This does not measure the official device's live network, ZoomScale configuration or server scheduling, or establish a jitter defect.";
        }
        [Serializable] private sealed class Trial
        {
            public string scenario;public int fps,frames,authorityBirths,authorityDeaths,previewFrames,confirmedFrames,previewIdentities,claimedPreviewIdentities,unclaimedPreviewIdentities;
            public bool jitteredArrival;public long claimedVisuals;
            public float maxCenterDifferencePixels,maxZoomDifference,maxCenterStepPixels,finalZoomDifference;
            public EventRow[] events;
        }
        [Serializable] private sealed class EventRow
        { public double time;public uint authorityTick;public float mass,cameraX,cameraY,cameraSize,officialX,officialY,officialSize;public int predictedFeeds; }
        private static Report report;
        private static void Check(bool value,string reason)
        { report.checks++;if(!value)throw new InvalidOperationException(reason); }

        public static void RunIfRequested()
        {
            string[] args=Environment.GetCommandLineArgs();
            for(int i=0;i+1<args.Length;i++)if(args[i]=="-officialFeedCameraFixture")
            {Run(Path.GetFullPath(args[i+1]));return;}
        }

        private static void Run(string directory)
        {
            report=new Report();var trials=new List<Trial>();
            string[] keys={"appearance.3d","camera.smoothRespawn","appearance.mergeAnimationOffset"};
            var saved=new int?[keys.Length];
            for(int i=0;i<keys.Length;i++)saved[i]=PlayerPrefs.HasKey(keys[i])?PlayerPrefs.GetInt(keys[i]):(int?)null;
            try
            {
                AppearanceSettings.ThreeDimensional=false;AppearanceSettings.SmoothRespawn=false;AppearanceSettings.MergeAnimationOffset=0;
                var fixture=JsonUtility.FromJson<Fixture>(File.ReadAllText(Path.Combine(directory,"feed-camera-fixtures.json")));
                Check(fixture.format==1&&fixture.stepMillis==40&&fixture.scenarios.Length==2,"Unsupported feed camera fixture");
                foreach(var scenario in fixture.scenarios)
                foreach(int fps in new[]{30,60,120,144})
                foreach(bool jitter in new[]{false,true})
                {
                    var trial=new Trial{scenario=scenario.id,fps=fps,jitteredArrival=jitter};trials.Add(trial);
                    Verify(directory,scenario,fps,jitter,trial);
                }
                foreach(var trial in trials)
                    Check(trial.maxCenterDifferencePixels<.002f&&trial.maxZoomDifference<.0001f,
                        "Ordinary camera differs from direct official target radii: "+trial.scenario+" fps="+trial.fps+
                        " varied_arrival="+trial.jitteredArrival+" center_pixels="+trial.maxCenterDifferencePixels+
                        " zoom="+trial.maxZoomDifference);
                report.passed=true;
                Debug.Log("OFFICIAL_FEED_CAMERA PASS checks="+report.checks+" trials="+trials.Count+
                    " real_birth_natural_return authority_owned_claim renderer direct_official_target_radii");
            }
            catch(Exception error) {report.error=error.ToString();throw;}
            finally
            {
                report.trials=trials.ToArray();
                for(int i=0;i<keys.Length;i++)
                {if(saved[i].HasValue)PlayerPrefs.SetInt(keys[i],saved[i].Value);else PlayerPrefs.DeleteKey(keys[i]);}
                PlayerPrefs.Save();
                File.WriteAllText(Path.Combine(directory,"feed-camera-comparison.json"),JsonUtility.ToJson(report,true));
            }
        }

        private static void Verify(string directory,Scenario scenario,int fps,bool jitter,Trial trial)
        {
            var events=new List<EventRow>();
            var scene=new ReplicatedScene {AllowPhysicsPolicies=true,AllowVirusCapacityV1=true,AllowNativeSteering=true};
            var presentation=new NetworkPresentation(true);var prediction=new NetworkPrediction();
            var envelopes=new Envelope[scenario.frames.Length];
            for(int i=0;i<envelopes.Length;i++)envelopes[i]=Envelope.Parser.ParseFrom(File.ReadAllBytes(Path.Combine(directory,scenario.frames[i].file)));
            double origin=scenario.frames[0].localTimeSeconds;
            double Arrival(int index) {return scenario.frames[index].localTimeSeconds+(index==0?0:jitter ? .04+(index%2)*.01 : 0);}
            int nextWire=0,nextSubmit=0;float officialSize=0,previousMass=-1;bool initialized=false;
            Vector3 previousCenter=default;var previews=new HashSet<ulong>();var claims=new HashSet<ulong>();
            var actualBirths=new Dictionary<ulong,int>();var confirmedBirths=new HashSet<ulong>();
            using(var renderer=new WorldRenderer())
            {
                renderer.Camera.aspect=16f/9f;
                double duration=Arrival(envelopes.Length-1)-origin+.20;
                for(int frame=0;frame<=Math.Ceiling(duration*fps);frame++)
                {
                    double now=origin+frame/(double)fps;float delta=1f/fps;
                    while(nextSubmit<scenario.frames.Length)
                    {
                        Submission submit=scenario.frames[nextSubmit].submit;
                        if(submit!=null&&submit.hasControl&&submit.localTimeSeconds>now+1e-9)break;
                        if(submit!=null&&submit.hasControl)
                        {Check(submit.control!=null,"Feed fixture omitted control");prediction.Owned.Submit(submit.control.ToWire(),submit.localTimeSeconds);}
                        nextSubmit++;
                    }
                    bool eventFrame=false;
                    while(nextWire<envelopes.Length&&Arrival(nextWire)<=now+1e-9)
                    {
                        Frame source=scenario.frames[nextWire];scene.Apply(envelopes[nextWire]);
                        Check(scene.OwnedState!=null&&scene.ActionBirthsEnabled,"Feed fixture omitted real owned/action state");
                        Check(scene.ServerTick==source.authorityTick&&Mathf.Abs(scene.OwnedState.PlayerMass-source.authorityMass)<.002f,
                            "Applied feed authority tick/mass differs from its fixture");
                        if(source.births!=null)foreach(var birth in source.births)
                        {
                            Check(birth.slot>=0&&birth.slot<scene.Pellets.Length&&scene.Pellets[birth.slot].Active&&
                                scene.Pellets[birth.slot].LifeGeneration==birth.lifeGeneration,"Real feed birth was not installed");
                            actualBirths.Add((2ul<<32)|(uint)(birth.slot+1),birth.lifeGeneration);
                        }
                        if(source.deaths!=null)foreach(var death in source.deaths)
                            Check(death.slot>=0&&death.slot<scene.Pellets.Length&&!scene.Pellets[death.slot].Active&&
                                scene.Pellets[death.slot].LifeGeneration==death.lifeGeneration,"Natural feed death was not installed");
                        presentation.Capture(scene,Arrival(nextWire));prediction.OnAuthoritativeState(scene.StateId);
                        prediction.Owned.Capture(scene,Arrival(nextWire),jitter ? .08 : 0);
                        int born=source.births==null?0:source.births.Length,dead=source.deaths==null?0:source.deaths.Length;
                        trial.authorityBirths+=born;trial.authorityDeaths+=dead;eventFrame|=born!=0||dead!=0;
                        nextWire++;
                    }
                    if(!scene.Ready)continue;
                    presentation.Advance(now);prediction.Owned.Advance(now);
                    renderer.RenderAtGameTime(scene,1,delta,0,prediction,presentation,(float)(now-origin));
                    float minX=float.PositiveInfinity,minY=float.PositiveInfinity,maxX=float.NegativeInfinity,maxY=float.NegativeInfinity,mass=0;
                    int bodies=0;
                    for(int slot=0;slot<16;slot++)
                    {
                        NetworkPresentation.BodyPresentationSample sample;float visibleRadius;
                        if(!renderer.TryGetBodyVisual(slot,out sample,out visibleRadius))continue;
                        bodies++;mass+=sample.Mass;float radius=BodyVisualState.DisplayRadius(sample.Mass);
                        minX=Mathf.Min(minX,sample.Position.X-radius);maxX=Mathf.Max(maxX,sample.Position.X+radius);
                        minY=Mathf.Min(minY,sample.Position.Y-radius);maxY=Mathf.Max(maxY,sample.Position.Y+radius);
                        Body predicted;
                        Check(prediction.Owned.TryBodySample(slot,out predicted),"Actual owned body sample disappeared");
                        Check(Mathf.Abs(predicted.Mass-sample.Mass)<.00001f&&(predicted.Position-sample.Position).Length<.00001f,
                            "Renderer departed from the owned feed/re-ingestion sample");
                    }
                    Check(bodies==scenario.fragmentCount,"Feed changed the rendered fragment topology");
                    Vector3 target=new Vector3((minX+maxX)*.5f,(minY+maxY)*.5f,-10);
                    float extent=Mathf.Max((maxY-minY)*.5f,(maxX-minX)*.5f/renderer.Camera.aspect)*scene.ViewScale;
                    float targetSize=Mathf.Min(extent*Mathf.Max(8/Mathf.Sqrt(extent),1.5f),100);
                    if(!initialized)officialSize=targetSize;
                    else if(Mathf.Abs(targetSize-officialSize)>.01f)officialSize=Mathf.Lerp(officialSize,targetSize,Mathf.Clamp01(delta*5));
                    Vector3 actual=renderer.Camera.transform.position;float size=renderer.Camera.orthographicSize;
                    float pixelsPerUnit=720/(2*size);
                    trial.maxCenterDifferencePixels=Mathf.Max(trial.maxCenterDifferencePixels,Vector3.Distance(actual,target)*pixelsPerUnit);
                    trial.maxZoomDifference=Mathf.Max(trial.maxZoomDifference,Mathf.Abs(size-officialSize));
                    trial.finalZoomDifference=Mathf.Abs(size-officialSize);
                    if(initialized)trial.maxCenterStepPixels=Mathf.Max(trial.maxCenterStepPixels,Vector3.Distance(actual,previousCenter)*pixelsPerUnit);
                    if(scenario.fragmentCount==1)Check(Vector3.Distance(actual,target)<.0001f,"Single-cell camera delayed the presented center");
                    Check(!float.IsNaN(size)&&size>0&&size<=100.001f,"Invalid ordinary camera extent during feed");
                    bool sawPreview=false,sawConfirmed=false;
                    for(int n=0;n<prediction.Owned.PredictedActionFeedCount;n++)
                    {
                        var feed=prediction.Owned.ActionFeedSample(n);
                        Check(feed.VisualIdentity!=0,"Feed presentation lost scoped visual identity");
                        if(feed.EntityId==0){previews.Add(feed.VisualIdentity);sawPreview=true;}
                        else
                        {
                            sawConfirmed=true;if(previews.Contains(feed.VisualIdentity))claims.Add(feed.VisualIdentity);
                            int bornLife;
                            Check(actualBirths.TryGetValue(feed.EntityId,out bornLife)&&bornLife==feed.LifeGeneration,
                                "Confirmed feed has no matching real authority birth");
                            confirmedBirths.Add(feed.EntityId);
                            int slot=(int)(feed.EntityId&0xffffffff)-1;int life;V2 rendered;
                            Check(renderer.TryGetFeedPosition(slot,out life,out rendered)&&life==feed.LifeGeneration&&
                                (rendered-feed.Position).Length<.0001f,"Claimed feed moved away from its selected sample");
                        }
                    }
                    if(sawPreview)trial.previewFrames++;if(sawConfirmed)trial.confirmedFrames++;
                    if(eventFrame||Mathf.Abs(mass-previousMass)>.001f)
                        events.Add(new EventRow{time=now,authorityTick=scene.ServerTick,mass=mass,cameraX=actual.x,cameraY=actual.y,
                            cameraSize=size,officialX=target.x,officialY=target.y,officialSize=officialSize,predictedFeeds=prediction.Owned.PredictedActionFeedCount});
                    previousMass=mass;previousCenter=actual;initialized=true;trial.frames++;
                }
                trial.previewIdentities=previews.Count;trial.claimedPreviewIdentities=claims.Count;
                trial.unclaimedPreviewIdentities=previews.Count-claims.Count;
                trial.claimedVisuals=prediction.Owned.ClaimedActionVisuals;trial.events=events.ToArray();
                Check(nextWire==envelopes.Length,"Did not consume the full serialized feed chain");
                Check(trial.authorityBirths==scenario.fragmentCount&&trial.authorityDeaths==scenario.fragmentCount,
                    "Missing actual feed births or natural ingestion deaths");
                Check(confirmedBirths.Count==actualBirths.Count,"Real feed birth never appeared in confirmed flight");
                if(jitter)Check(previews.Count>=claims.Count&&claims.Count==scenario.fragmentCount&&trial.previewFrames>0,
                    "Delayed feed preview did not retain identity through authority claim: "+scenario.id+" fps="+fps+
                    " previews="+previews.Count+" claims="+claims.Count);
                Check(prediction.Owned.PredictedActionFeedCount==0,"Consumed feed retained a predicted visual");
                Check(trial.confirmedFrames>0,"Feed fixture bypassed confirmed flight");
            }
        }
    }
}
