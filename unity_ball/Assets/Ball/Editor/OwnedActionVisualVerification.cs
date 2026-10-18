using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.Runtime;
using Google.Protobuf;
using UnityEditor;
using UnityEngine;

namespace Ball.Editor
{
    // Explicit verification only. .NET exports real scene envelopes; this
    // command reads the actual Runtime WorldRenderer's samples and geometry.
    public static class OwnedActionVisualVerification
    {
        [Serializable] private sealed class FileRecord { public string file="",sha256=""; public double arrival=0; public int tick=0,stateId=0; }
        [Serializable] private sealed class Scenario
        {
            public string name="",note=""; public bool split=false;
            public int owner=0,provisionalSlot=0,canonicalSlot=0,canonicalLife=0,expectedProvisionalMass=0,expectedConfirmedMass=0;
            public FileRecord baseline=null,claim=null,release=null,resume=null;
        }
        [Serializable] private sealed class Fixture
        {
            public int fixtureVersion=0,physicsRevision=0; public string simulationVersion="",producer="",scope="";
            public Scenario[] cases=null;
        }
        [Serializable] private sealed class Manifest
        { public int fixtureVersion=0,physicsRevision=0; public string fixtureFile="",fixtureSha256="",producer="",simulationVersion=""; }
        [Serializable] private sealed class Observation
        {
            public string scenario="",stage="",visualIdentity="";
            public double time=0; public int slot=0,life=0,meshFeedComponents=0;
            public bool owned=false; public float x=0,y=0,radius=0,mass=0;
        }
        [Serializable] private sealed class Report
        {
            public bool passed=false,isMono=false,isEditor=false;
            public string scope="Real Unity WorldRenderer Mono: split slot/life claim radius migration; canonical feed suppression; stale fallback and resume bridges. Not Android IL2CPP or a live network test.";
            public string fixture="",fixtureSha256="",runtime="",unityVersion="",stage="",error="";
            public int scenarios=0,renderFrames=0,canonicalChecks=0,feedProximityChecks=0;
            public float maximumClaimJump=0,maximumStaleJump=0,maximumResumeJump=0,maximumRadiusTransition=0;
            public Observation[] observations=null;
        }

        // -executeMethod Ball.Editor.OwnedActionVisualVerification.Run
        // -ownedActionVisualFixture <fixture.json> -ownedActionVisualReport <report.json>
        public static void Run()
        {
            string fixture=Argument("-ownedActionVisualFixture");
            if(string.IsNullOrEmpty(fixture)) fixture=Path.GetFullPath(Path.Combine(Application.dataPath,"../../work/owned-action-visual-20261016/fixture/fixture.json"));
            string report=Argument("-ownedActionVisualReport");
            if(string.IsNullOrEmpty(report)) report=Path.Combine(Path.GetDirectoryName(fixture),"unity-mono-report.json");
            try { Verify(fixture,report); }
            catch { if(Application.isBatchMode) EditorApplication.Exit(1); throw; }
        }

        public static void Verify(string fixturePath,string reportPath)
        {
            var report=new Report { fixture=Path.GetFullPath(fixturePath),runtime=RuntimeInformation.FrameworkDescription,
                unityVersion=Application.unityVersion,isMono=Type.GetType("Mono.Runtime")!=null,isEditor=Application.isEditor,stage="manifest" };
            var observations=new List<Observation>(); bool old3D=AppearanceSettings.ThreeDimensional;
            try
            {
                Require(report.isMono&&report.isEditor,"Run this verification in Unity Editor Mono");
                string directory=Path.GetDirectoryName(report.fixture);
                var manifest=JsonUtility.FromJson<Manifest>(File.ReadAllText(Path.Combine(directory,"manifest.json")));
                byte[] bytes=Read(report.fixture,1024*1024);report.fixtureSha256=Hash(bytes);
                Require(manifest!=null&&manifest.fixtureVersion==1&&manifest.fixtureFile=="fixture.json"&&
                    Equal(manifest.fixtureSha256,report.fixtureSha256)&&manifest.producer.StartsWith(".NET ",StringComparison.Ordinal),"Invalid .NET fixture provenance/hash");
                var fixture=JsonUtility.FromJson<Fixture>(System.Text.Encoding.UTF8.GetString(bytes));
                Require(fixture!=null&&fixture.fixtureVersion==1&&fixture.physicsRevision==MatchSimulation.PhysicsRevision&&
                    fixture.simulationVersion==MatchSimulation.SimulationVersion&&fixture.producer==manifest.producer&&fixture.cases!=null&&fixture.cases.Length==2,
                    "Fixture configuration/count differs from current source");
                AppearanceSettings.ThreeDimensional=false;
                foreach(var scenario in fixture.cases) VerifyScenario(directory,scenario,report,observations);
                report.passed=true;report.stage="complete";report.observations=observations.ToArray();Write(reportPath,report);
                Debug.Log("UNITY_MONO_OWNED_ACTION_VISUAL PASS scenarios="+report.scenarios+" render_frames="+report.renderFrames+
                    " canonical_checks="+report.canonicalChecks+" report="+Path.GetFullPath(reportPath));
            }
            catch(Exception error)
            {
                report.error=error.ToString();report.observations=observations.ToArray();Write(reportPath,report);
                Debug.LogError("UNITY_MONO_OWNED_ACTION_VISUAL FAIL stage="+report.stage+" "+error);throw;
            }
            finally { AppearanceSettings.ThreeDimensional=old3D; }
        }

        private static void VerifyScenario(string directory,Scenario scenario,Report report,List<Observation> observations)
        {
            Require(scenario!=null&&scenario.owner==0&&scenario.canonicalLife>0,"Invalid action visual scenario");
            report.stage=scenario.name+":setup";
            var scene=new ReplicatedScene();Envelope current=Load(directory,scenario.baseline);scene.Apply(current);
            var prediction=new NetworkPrediction();var presentation=new NetworkPresentation();
            presentation.Capture(scene,scenario.baseline.arrival);prediction.Owned.Capture(scene,scenario.baseline.arrival,.08);
            prediction.Owned.Submit(new ControlFrame {ControlSeq=1,Steering=SteeringIntent.SetDirection,DirectionX=32767,
                FeedHeld=!scenario.split,FeedStreamSeq=scenario.split?0u:1u},100.001);
            if(scenario.split) prediction.Owned.Submit(new SplitFrame {ActionSeq=1,DirectionX=32767},100.001);
            var target=new RenderTexture(1280,720,24);target.Create();WorldRenderer renderer=null;
            NetworkPresentation.BodyPresentationSample provisional=default,previousBody=default;
            float provisionalRadius=0,previousRadius=0;V2 previousFeed=default;int previousFeedLife=0;
            bool haveBody=false,haveFeed=false,sawProvisional=false,sawClaim=false,sawFallback=false,sawResume=false;
            try
            {
                renderer=new WorldRenderer();renderer.Camera.targetTexture=target;
                var times=new List<double>();for(int frame=1;frame<=24;frame++)times.Add(100+frame*.016);
                times.Add(100.416);times.Add(100.448);times.Add(100.464);
                double previousTime=100;
                foreach(double now in times)
                {
                    float delta=(float)(now-previousTime);previousTime=now;
                    string stage=now<100.048-.000001?"provisional":now<100.080-.000001?"claimed":
                        now<100.416-.000001?"confirmed":now<100.448-.000001?"fallback":"resumed";
                    if(Math.Abs(now-100.048)<.000001){current=Load(directory,scenario.claim);scene.Apply(current);presentation.Capture(scene,scenario.claim.arrival);prediction.Owned.Capture(scene,scenario.claim.arrival,.08);}
                    if(Math.Abs(now-100.064)<.000001) prediction.Owned.Submit(new ControlFrame {ControlSeq=2,Steering=SteeringIntent.SetDirection,DirectionX=32767,FeedStreamSeq=scenario.split?0u:1u},100.049);
                    if(Math.Abs(now-100.080)<.000001){current=Load(directory,scenario.release);scene.Apply(current);presentation.Capture(scene,scenario.release.arrival);prediction.Owned.Capture(scene,scenario.release.arrival,.08);}
                    if(Math.Abs(now-100.448)<.000001){current=Load(directory,scenario.resume);scene.Apply(current);presentation.Capture(scene,scenario.resume.arrival);prediction.Owned.Capture(scene,scenario.resume.arrival,.08);}
                    report.stage=scenario.name+":"+stage+":"+now.ToString("F3");
                    string canonical=CanonicalHash(scene,current);
                    presentation.Advance(now);prediction.Owned.Advance(now);
                    renderer.Render(scene,1,delta,0,prediction,presentation);
                    Require(CanonicalHash(scene,current)==canonical,"Actual renderer/prediction mutated committed canonical state");report.canonicalChecks++;report.renderFrames++;
                    if(scenario.split)
                    {
                        int slot=stage=="provisional"?scenario.provisionalSlot:scenario.canonicalSlot;
                        NetworkPresentation.BodyPresentationSample sample;float radius;
                        Require(renderer.TryGetBodyVisual(slot,out sample,out radius),"Real renderer did not draw expected owned child at slot "+slot);
                        if(stage=="provisional") {provisional=sample;provisionalRadius=radius;sawProvisional=true;Require(sample.Mass==scenario.expectedProvisionalMass&&sample.VisualIdentity!=0,"Missing actual provisional visual identity/mass");}
                        else
                        {
                            Require(sawProvisional&&sample.VisualIdentity==provisional.VisualIdentity&&sample.VisualIdentity!=0,"Visual identity changed during canonical slot/life claim or fallback");
                            Require(sample.LifeGeneration==scenario.canonicalLife&&sample.LifeGeneration!=provisional.LifeGeneration&&sample.Mass==scenario.expectedConfirmedMass,
                                "Fixture did not force a different canonical life and mass");
                            V2 ignored;Require(!renderer.TryGetBodyPosition(scenario.provisionalSlot,out ignored),"Provisional and canonical child rendered twice");
                            if(!sawClaim)
                            {
                                float jump=(sample.Position-provisional.Position).Length;report.maximumClaimJump=Math.Max(report.maximumClaimJump,jump);
                                Require(jump<=provisional.Velocity.Length*delta+.15f,"Claim reset child position instead of continuing its visible trajectory");
                                Require(Math.Abs(radius-provisionalRadius)<.15f&&BodyVisualState.DisplayRadius(sample.Mass)-radius>.5f,
                                    "Radius animation reset on different canonical slot/life instead of migrating by stable identity");sawClaim=true;
                            }
                            if(stage=="fallback"||Math.Abs(now-100.448)<.000001)
                            {
                                Require(haveBody,"Missing previous actual body sample");float jump=(sample.Position-previousBody.Position).Length;
                                float radial=Math.Abs(radius-previousRadius);report.maximumRadiusTransition=Math.Max(report.maximumRadiusTransition,radial);
                                Require(jump<.003f&&radial<.25f,"Actual renderer lost same-life body position/radius across owned/buffer mode switch");
                                if(stage=="fallback"){Require(!prediction.Owned.Active,"Stale fixture did not enter real fallback");sawFallback=true;report.maximumStaleJump=Math.Max(report.maximumStaleJump,jump);}
                                else {Require(prediction.Owned.Active,"Resume fixture did not reactivate owned rendering");sawResume=true;report.maximumResumeJump=Math.Max(report.maximumResumeJump,jump);}
                            }
                        }
                        previousBody=sample;previousRadius=radius;haveBody=true;
                        observations.Add(new Observation{scenario=scenario.name,stage=stage,time=now,slot=slot,life=sample.LifeGeneration,
                            visualIdentity=sample.VisualIdentity.ToString(),owned=prediction.Owned.Active,x=sample.Position.X,y=sample.Position.Y,radius=radius,mass=sample.Mass});
                    }
                    else
                    {
                        var mesh=GameObject.Find("WorldPresentation/SporeBatch").GetComponent<MeshFilter>().sharedMesh;
                        int components=MeshComponents(mesh);
                        Require(components==1,"Actual SporeBatch contains duplicated or missing feed geometry: "+components);
                        if(stage=="provisional"){Require(prediction.Owned.PredictedActionFeedCount==1,"No real provisional feed hypothesis");sawProvisional=true;}
                        else
                        {
                            int life;V2 point;Require(renderer.TryGetFeedPosition(scenario.canonicalSlot,out life,out point)&&life==scenario.canonicalLife,"Actual canonical feed was not drawn at claimed slot/life");
                            if(stage=="fallback"||Math.Abs(now-100.448)<.000001)
                            {
                                Require(haveFeed&&previousFeedLife==life,"Feed bridge reused a different life");float jump=(point-previousFeed).Length;
                                Require(jump<.003f,"Real renderer feed bridge jumped across owned/buffer mode switch");
                                if(stage=="fallback"){Require(!prediction.Owned.ActionPredictionActive,"Feed stale fixture did not disable action lane");sawFallback=true;report.maximumStaleJump=Math.Max(report.maximumStaleJump,jump);}
                                else {Require(prediction.Owned.ActionPredictionActive,"Feed resume did not reactivate action lane");sawResume=true;report.maximumResumeJump=Math.Max(report.maximumResumeJump,jump);}
                            }
                            if(stage=="claimed")sawClaim=true;
                            previousFeed=point;previousFeedLife=life;haveFeed=true;
                            observations.Add(new Observation{scenario=scenario.name,stage=stage,time=now,slot=scenario.canonicalSlot,life=life,
                                owned=prediction.Owned.ActionPredictionActive,x=point.X,y=point.Y,meshFeedComponents=components});
                        }
                    }
                }
                Require(sawProvisional&&sawClaim&&sawFallback&&sawResume,"Action fixture omitted a real handover stage");
                if(!scenario.split) VerifyFeedProximity(renderer,scene,prediction,presentation,current,report);
                report.scenarios++;
            }
            finally {if(renderer!=null)renderer.Dispose();target.Release();UnityEngine.Object.DestroyImmediate(target);}
        }

        private static void VerifyFeedProximity(WorldRenderer renderer,ReplicatedScene scene,NetworkPrediction prediction,
            NetworkPresentation presentation,Envelope current,Report report)
        {
            // Synthetic overlapping feed presentation samples exercise the
            // actual predicted renderer. Do not mutate authoritative physics.
            Require(prediction.Owned.ActionPredictionActive&&prediction.Owned.PredictedActionFeedCount==1,"Missing predicted feed proximity fixture");
            var field=typeof(NetworkOwnedPrediction).GetField("actionFeedSamples",BindingFlags.Instance|BindingFlags.NonPublic);
            var samples=(NetworkOwnedPrediction.PredictedFeedSample[])field.GetValue(prediction.Owned);
            var saved=samples[0];NetworkPresentation.BodyPresentationSample body;float radius;
            Require(renderer.TryGetBodyVisual(0,out body,out radius),"Missing proximity fixture mother");
            string canonical=CanonicalHash(scene,current);
            try
            {
                foreach(float offset in new[]{radius*.8f,radius*.4f,0f,-radius*.4f})
                {
                    var sample=saved;sample.Position=body.Position+new V2(offset,0);samples[0]=sample;
                    renderer.Render(scene,1,0,0,prediction,presentation);
                    var mesh=GameObject.Find("WorldPresentation/SporeBatch").GetComponent<MeshFilter>().sharedMesh;
                    Require(MeshComponents(mesh)==1,"Feed proximity duplicated/removed spore geometry");
                    V2 drawn=new V2(mesh.bounds.center.x,mesh.bounds.center.y);
                    Require((drawn-sample.Position).Length<.00005f,"Approaching mother pushes predicted feed position away");
                    Require(CanonicalHash(scene,current)==canonical,"Feed proximity rendering changed authority");
                    report.feedProximityChecks++;
                }
            }
            finally{samples[0]=saved;}
        }

        // Count actual disconnected triangle components: duplicate overlapping
        // discs have distinct vertex indices and therefore count twice.
        private static int MeshComponents(Mesh mesh)
        {
            int[] triangles=mesh.triangles;int[] roots=new int[mesh.vertexCount];bool[] used=new bool[roots.Length];
            for(int i=0;i<roots.Length;i++)roots[i]=i;
            for(int i=0;i<triangles.Length;i+=3)
            {int a=triangles[i],b=triangles[i+1],c=triangles[i+2];used[a]=used[b]=used[c]=true;roots[Find(roots,b)]=Find(roots,a);roots[Find(roots,c)]=Find(roots,a);}
            var components=new HashSet<int>();for(int i=0;i<roots.Length;i++)if(used[i])components.Add(Find(roots,i));return components.Count;
        }
        private static int Find(int[] roots,int i){while(roots[i]!=i){roots[i]=roots[roots[i]];i=roots[i];}return i;}
        private static Envelope Load(string directory,FileRecord record)
        {
            Require(record!=null&&!string.IsNullOrEmpty(record.file)&&Path.GetFileName(record.file)==record.file,"Unsafe fixture file name");
            byte[] bytes=Read(Path.Combine(directory,record.file),1024*1024);Require(Equal(Hash(bytes),record.sha256),"Envelope fixture SHA256 mismatch");
            var envelope=Envelope.Parser.ParseFrom(bytes);Require(envelope.ServerTick==record.tick,"Envelope tick differs from manifest");return envelope;
        }
        private static string CanonicalHash(ReplicatedScene scene,Envelope source)
        {
            using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))
            {
                writer.Write(scene.CreateAcknowledgment(source).ToByteArray());writer.Write(scene.OwnedState.Encode());
                foreach(var b in scene.Bodies){writer.Write(b.Active);writer.Write(b.Owner);writer.Write(b.Generation);writer.Write(b.Mass);writer.Write(b.MergeAt);Vec(writer,b.Position);Vec(writer,b.Previous);Vec(writer,b.Velocity);Vec(writer,b.LastVelocity);Vec(writer,b.Impulse);Vec(writer,b.Steering);}
                foreach(var p in scene.Pellets){writer.Write(p.Active);writer.Write(p.LifeGeneration);writer.Write(p.Mass);writer.Write(p.Color);writer.Write(p.SpawnTick);Vec(writer,p.Position);Vec(writer,p.Previous);Vec(writer,p.Velocity);}
                writer.Write(scene.ActionBirths.ToByteArray());writer.Flush();return Hash(stream.ToArray());
            }
        }
        private static void Vec(BinaryWriter writer,V2 value){writer.Write(value.X);writer.Write(value.Y);}
        private static byte[] Read(string path,int maximum){long n=new FileInfo(path).Length;Require(n>0&&n<=maximum,"Fixture byte bound exceeded");return File.ReadAllBytes(path);}
        private static string Hash(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        private static bool Equal(string a,string b){return string.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        private static void Require(bool value,string reason){if(!value)throw new InvalidDataException(reason);}
        private static string Argument(string name){var args=Environment.GetCommandLineArgs();for(int i=0;i+1<args.Length;i++)if(args[i]==name)return args[i+1];return null;}
        private static void Write(string path,Report report){path=Path.GetFullPath(path);Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllText(path,JsonUtility.ToJson(report,true));}
    }
}
