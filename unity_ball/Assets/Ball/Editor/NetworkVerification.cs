using System;
using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Ball.Editor
{
    public static class NetworkVerification
    {
        public static void BuildWindows()
        {
            Verify(); PlayerSettings.insecureHttpOption=InsecureHttpOption.DevelopmentOnly;
            Directory.CreateDirectory("Builds/NetworkWindows");
            var report=BuildPipeline.BuildPlayer(EditorBuildSettings.scenes,"Builds/NetworkWindows/CellGarden.exe",
                BuildTarget.StandaloneWindows64,BuildOptions.Development);
            if(report.summary.result!=UnityEditor.Build.Reporting.BuildResult.Succeeded) throw new Exception("Network player build failed");
            Debug.Log("BALL_NETWORK_WINDOWS_BUILD PASSED");
        }
        public static void BuildAndroid()
        {
            Verify(); PlayerSettings.insecureHttpOption=InsecureHttpOption.DevelopmentOnly;
            PlayerSettings.Android.forceInternetPermission=true;
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android,ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures=AndroidArchitecture.ARM64;
            string tools=Path.GetFullPath(Path.Combine(Application.dataPath,"../../tools/android"));
            UnityEditor.Android.AndroidExternalToolsSettings.sdkRootPath=Path.Combine(tools,"SDK");
            UnityEditor.Android.AndroidExternalToolsSettings.ndkRootPath=Path.Combine(tools,"android-ndk-r23b");
            UnityEditor.Android.AndroidExternalToolsSettings.jdkRootPath=Path.Combine(tools,"JDK");
            EditorUserBuildSettings.buildAppBundle=false;
            Directory.CreateDirectory("Builds/Android");
            var report=BuildPipeline.BuildPlayer(EditorBuildSettings.scenes,"Builds/Android/CellGardenNetwork.apk",
                BuildTarget.Android,BuildOptions.Development);
            if(report.summary.result!=UnityEditor.Build.Reporting.BuildResult.Succeeded) throw new Exception("Network Android build failed");
            Debug.Log("BALL_NETWORK_ANDROID_BUILD PASSED bytes="+report.summary.totalSize);
        }
        public static void Verify()
        {
            float oneTick = NetworkInterpolation.SmoothSpan(MatchConfig.Step, 1, false);
            float burst = NetworkInterpolation.SmoothSpan(MatchConfig.Step, 8, false);
            float recovered = NetworkInterpolation.SmoothSpan(burst, 1, false);
            if(Mathf.Abs(oneTick-MatchConfig.Step)>.00001f || burst>MatchConfig.Step*NetworkInterpolation.MaxTicks ||
                burst<=MatchConfig.Step || recovered>=burst || recovered<MatchConfig.Step)
                throw new Exception("Network interpolation bounds failed");
            if(NetworkInterpolation.SmoothSpan(.3f, 8, true)!=MatchConfig.Step)
                throw new Exception("Network interpolation reset failed");
            Debug.Log("BALL_NETWORK_INTERPOLATION PASSED one_tick="+oneTick+" burst="+burst+" recovered="+recovered);
            var entity = new Entity { EntityId = (1ul << 32) | 1, LifeGeneration = 1, X = 102400, Y = 102400, Mass = 102400 };
            var player = new PlayerView { Nickname = "指南针", Mass = 102400, SpawnVersion = 1 };
            var view = new ViewRect { MaxX = 256000, MaxY = 256000 };
            var canonical = new CanonicalState { ServerTick = 10, View = view };
            canonical.Entities.Add(entity); canonical.Players.Add(player);
            ByteString hash;
            using(var sha=SHA256.Create()) hash=ByteString.CopyFrom(sha.ComputeHash(canonical.ToByteArray()));
            var envelope = new Envelope { ProtocolVersion = 1, RoomId = "UNITYVERIFY", RoomGeneration = 1, SessionGeneration = 1,
                SubscriptionGeneration = 1, BaselineId = 1, ServerTick = 10,
                Baseline = new SceneBaseline { StateId = 1, PlayersCount = 1, Mode = "free", DurationTicks = 22500,
                    WorldSize = 256000, StepMillis = 40, CoordinateScale = 1024, MassScale = 1024,
                    SimulationVersion = "ball-domain-network-1", View = view, StateSha256 = hash } };
            envelope.Baseline.Entities.Add(entity); envelope.Baseline.Players.Add(player);
            var parsed=Envelope.Parser.ParseFrom(envelope.ToByteArray());
            var scene=new ReplicatedScene(); var committed=scene.Apply(parsed);
            if(committed.Committed.StateId!=1||scene.Names[0]!="指南针"||scene.Bodies[0].Position.X!=100)
                throw new Exception("Unity protobuf/read-model mismatch");
            var bad=parsed.Clone(); bad.BaselineId=2; bad.Baseline.StateSha256=ByteString.CopyFrom(new byte[32]);
            try { scene.Apply(bad); throw new Exception("Bad Unity baseline committed"); }
            catch(InvalidOperationException error) when(error.Message=="Scene hash mismatch") { }
            if(scene.BaselineId!=1||scene.Bodies[0].Position.X!=100) throw new Exception("Bad baseline partially mutated Unity model");
            Debug.Log("BALL_NETWORK_UNITY_SERIALIZATION PASSED");
            VerifySceneReuse(parsed);
            VerifyPresentationMotion(parsed);
            VerifyNetworkPrediction();
        }

        private static void VerifyNetworkPrediction()
        {
            var prediction=new NetworkPrediction();
            var body=new Body { Active=true, Mass=64, Position=new V2(10,10), Velocity=new V2(4,0) };
            prediction.OnAuthoritativeState(1);
            prediction.SetCommand(new PlayerCommand { Direction=new V2(1,0) });
            prediction.Advance(.05f);
            V2 offset=prediction.Offset(body);
            if(offset.X<=0||offset.Y!=0||offset.X>.75f||prediction.Age<=0)
                throw new Exception("Network prediction did not advance within bounds");
            body.Mass=1;
            if(Math.Abs(prediction.Offset(body).X-.20f)>.00001f)
                throw new Exception("Prediction did not follow authoritative velocity");
            prediction.OnAuthoritativeState(2);
            if(prediction.Age!=0||prediction.StateId!=2) throw new Exception("Network prediction did not reset on authority");
            prediction.SetCommand(new PlayerCommand { Direction=new V2(1,0), Feed=true });
            prediction.Advance(.05f);
            if(prediction.Offset(body).LengthSquared!=0) throw new Exception("Network prediction moved during feed action");
            Debug.Log("BALL_NETWORK_PREDICTION PASSED max_age="+NetworkPrediction.MaxAge.ToString("0.###"));
        }

        private static void VerifyPresentationMotion(Envelope sample)
        {
            var scene=new ReplicatedScene(); scene.Apply(sample);
            var record=sample.Baseline.Entities[0].Clone();
            var player=sample.Baseline.Players[0]; var view=sample.Baseline.View;
            for(uint state=2;state<=4;state++)
            {
                if(state==3) scene.BeginPresentationFrame(.25f);
                record.X=(int)(100+state*4)*1024;
                var update=sample.Clone(); update.ServerTick=state+9;
                update.Delta=new Ball.Network.V1.SceneDelta { BaseStateId=state-1,StateId=state,View=view,
                    StateSha256=ReferenceHash(update.ServerTick,view,player,record) };
                update.Delta.Upserts.Add(record); scene.Apply(update);
            }
            scene.EndPresentationFrame();
            if(scene.Bodies[0].Previous.X!=102 || scene.Bodies[0].Position.X!=116)
                throw new Exception("Unity presentation burst continuity failed");
            var hidden=sample.Clone(); hidden.ServerTick=14;
            hidden.Delta=new Ball.Network.V1.SceneDelta { BaseStateId=4,StateId=5,View=view,
                StateSha256=ReferenceHash(14,view,player) };
            hidden.Delta.Removals.Add(new EntityRemoval { EntityId=record.EntityId,LifeGeneration=record.LifeGeneration,Hidden=true });
            scene.Apply(hidden);
            record.X=200*1024;
            var reentry=sample.Clone(); reentry.ServerTick=15;
            reentry.Delta=new Ball.Network.V1.SceneDelta { BaseStateId=5,StateId=6,View=view,
                StateSha256=ReferenceHash(15,view,player,record) };
            reentry.Delta.Upserts.Add(record); scene.Apply(reentry);
            if(scene.Bodies[0].Previous.X!=200 || scene.Bodies[0].Position.X!=200)
                throw new Exception("Unity dynamic AOI reentry failed");
            Debug.Log("BALL_NETWORK_PRESENTATION PASSED burst_continuity dynamic_reentry");
        }

        private static ByteString ReferenceHash(uint tick, ViewRect view, PlayerView player, params Entity[] records)
        {
            var state=new CanonicalState { ServerTick=tick, View=view };
            state.Entities.Add(records); state.Players.Add(player);
            using(var sha=SHA256.Create()) return ByteString.CopyFrom(sha.ComputeHash(state.ToByteArray()));
        }

        private static void VerifySceneReuse(Envelope sample)
        {
            var baseline=sample.Clone(); baseline.Baseline.FoodCapacity=400;
            var records=new Entity[401]; records[0]=baseline.Baseline.Entities[0];
            for(int i=1;i<records.Length;i++)
                records[i]=new Entity { EntityId=(2ul<<32)|(uint)i, Kind=EntityKind.Food, LifeGeneration=1,
                    X=20000+i, Y=30000+i, Mass=1024, Color=(uint)(i%6) };
            var player=baseline.Baseline.Players[0]; var view=baseline.Baseline.View;
            baseline.Baseline.Entities.Clear(); baseline.Baseline.Entities.Add(records);
            baseline.Baseline.StateSha256=ReferenceHash(10,view,player,records);
            var scene=new ReplicatedScene(); scene.Apply(baseline);
            var smaller=sample.Clone(); smaller.ServerTick=11;
            smaller.Delta=new Ball.Network.V1.SceneDelta { BaseStateId=1, StateId=2, View=view,
                StateSha256=ReferenceHash(11,view,player,records[0],records[1]) };
            for(int i=2;i<records.Length;i++)
                smaller.Delta.Removals.Add(new EntityRemoval { EntityId=records[i].EntityId, LifeGeneration=1, Hidden=true });
            scene.Apply(smaller);
            if(scene.StateId!=2||!scene.Pellets[0].Active||scene.Pellets[1].Active)
                throw new Exception("Unity reused hash buffer failed after scene shrank");
            int version=scene.StaticFoodVersion;
            var hidden=smaller.Clone(); hidden.ServerTick=12;
            hidden.Delta=new Ball.Network.V1.SceneDelta { BaseStateId=2, StateId=3, View=view,
                StateSha256=ReferenceHash(12,view,player,records[0]) };
            hidden.Delta.Removals.Add(new EntityRemoval { EntityId=records[1].EntityId, LifeGeneration=1, Hidden=true });
            scene.Apply(hidden);
            if(scene.Pellets[0].Active||scene.StaticFoodVersion<=version) throw new Exception("Unity food exit failed");
            version=scene.StaticFoodVersion;
            var reentry=hidden.Clone(); reentry.ServerTick=13;
            reentry.Delta=new Ball.Network.V1.SceneDelta { BaseStateId=3, StateId=4, View=view,
                StateSha256=ReferenceHash(13,view,player,records[0],records[1]) };
            reentry.Delta.Upserts.Add(records[1]);
            var bad=reentry.Clone(); bad.Delta.StateSha256=ByteString.CopyFrom(new byte[32]);
            try { scene.Apply(bad); throw new Exception("Bad Unity delta committed"); }
            catch(InvalidOperationException error) when(error.Message=="Scene hash mismatch") { }
            if(scene.StateId!=3||scene.Pellets[0].Active||scene.StaticFoodVersion!=version)
                throw new Exception("Bad Unity delta partially mutated scene");
            scene.Apply(reentry);
            if(scene.StateId!=4||!scene.Pellets[0].Active||scene.StaticFoodVersion<=version)
                throw new Exception("Unity staging recovery or food reentry failed");
            Debug.Log("BALL_NETWORK_UNITY_REUSE PASSED large_to_small_hash food_reentry rejected_delta_recovery");
        }
    }
}
