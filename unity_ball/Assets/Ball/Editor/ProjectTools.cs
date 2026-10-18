using System;
using System.Diagnostics;
using System.IO;
using Ball.Domain;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Ball.Editor
{
    public static class ProjectTools
    {
        [MenuItem("Ball/Prepare Project")]
        public static void Prepare()
        {
            Directory.CreateDirectory("Assets/Ball/Scenes");
            var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            EditorSceneManager.SaveScene(scene,"Assets/Ball/Scenes/Bootstrap.unity");
            EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene("Assets/Ball/Scenes/Bootstrap.unity",true)};
            PlayerSettings.companyName="CellGarden"; PlayerSettings.productName="Cell Garden";
            PlayerSettings.defaultScreenWidth=1280; PlayerSettings.defaultScreenHeight=720;
            PlayerSettings.defaultIsNativeResolution=false; PlayerSettings.fullScreenMode=FullScreenMode.Windowed;
            PlayerSettings.defaultInterfaceOrientation=UIOrientation.LandscapeLeft;
            PlayerSettings.allowedAutorotateToPortrait=false;
            PlayerSettings.allowedAutorotateToPortraitUpsideDown=false;
            PlayerSettings.allowedAutorotateToLandscapeLeft=true;
            PlayerSettings.allowedAutorotateToLandscapeRight=true;
            PlayerSettings.Android.minSdkVersion=AndroidSdkVersions.AndroidApiLevel25;
            PlayerSettings.Android.targetSdkVersion=AndroidSdkVersions.AndroidApiLevelAuto;
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android,ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures=AndroidArchitecture.ARM64;
            PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android,"org.cellgarden.offline");
            PlayerSettings.Android.targetSdkVersion=AndroidSdkVersions.AndroidApiLevel35;
            LaunchBuildConfiguration.Apply();
            AssetDatabase.SaveAssets();
        }
        private static void Assert(bool value,string message) { if(!value) throw new Exception(message); }
        [MenuItem("Ball/Verify Domain")]
        public static void Verify()
        {
            foreach(GameMode mode in Enum.GetValues(typeof(GameMode)))
            {
                var config=new MatchConfig(mode);
                var a=new MatchSimulation(config); var b=new MatchSimulation(config);
                Stopwatch watch=Stopwatch.StartNew(); long samples=0; double maxMs=0;
                for(int tick=0;tick<22500;tick++)
                {
                    PlayerCommand command=new PlayerCommand { Direction=new V2((float)Math.Cos(tick*.007),(float)Math.Sin(tick*.007)),Split=tick%100==0,Feed=tick%4==0 };
                    long before=watch.ElapsedTicks; a.Step(command); long after=watch.ElapsedTicks;
                    double ms=(after-before)*1000.0/Stopwatch.Frequency; maxMs=Math.Max(maxMs,ms); samples+=after-before;
                    b.Step(command);
                    for(int i=0;i<a.Bodies.Length;i++)
                    {
                        Body body=a.Bodies[i]; Assert(body.Active==b.Bodies[i].Active&&body.Mass==b.Bodies[i].Mass&&body.Position.X==b.Bodies[i].Position.X&&body.Position.Y==b.Bodies[i].Position.Y,"Seed replay diverged");
                        if(body.Active) Assert(body.Mass>0&&!float.IsNaN(body.Mass)&&!float.IsInfinity(body.Mass)&&!float.IsNaN(body.Position.X)&&!float.IsNaN(body.Position.Y)&&body.Position.X>=0&&body.Position.X<=250&&body.Position.Y>=0&&body.Position.Y<=250,"Invalid body");
                    }
                }
                Assert(a.Phase==MatchPhase.Finished&&a.Remaining==0&&a.Result!=null,"15 minute match did not finish");
                float score=a.PlayerMass[0]; a.Step(new PlayerCommand()); Assert(a.PlayerMass[0]==score,"Finished match mutated");
                UnityEngine.Debug.Log("BALL_VERIFY mode="+mode+" ticks="+a.Tick+" mean_ms="+(samples*1000.0/Stopwatch.Frequency/22500).ToString("F3")+" max_ms="+maxMs.ToString("F3")+" ai_splits="+a.AISplitActions+" ai_support_feeds="+a.AISupportFeeds);
            }
            var paused=new MatchSimulation(new MatchConfig(GameMode.Free)); paused.SetPaused(true); paused.Step(new PlayerCommand()); Assert(paused.Tick==0,"Paused match advanced");
            paused.SetPaused(false); paused.Step(new PlayerCommand()); Assert(paused.Tick==1,"Resume failed");
            paused.Finish(true); Assert(paused.Result.Abandoned,"Abandon flag missing");
            VerifyFragmentStress(40);
            VerifyFragmentStress(60);
            GameplayRegression.Verify();
            UnityEngine.Debug.Log("BALL_VERIFY PASSED");
        }
        private static void VerifyFragmentStress(int players)
        {
            var simulation=new MatchSimulation(new MatchConfig(players<=TeamRules.TeamCount*TeamRules.MaxMembersPerTeam?GameMode.Teams:GameMode.Free,players:players));
            for(int owner=0;owner<players;owner++) for(int fragment=0;fragment<16;fragment++)
            {
                int id=owner*16+fragment;
                V2 position=players==40?new V2(10+(id%25)*9,10+(id/25)*9):new V2(8+(id%32)*7.5f,8+(id/32)*7.8f);
                simulation.Bodies[id]=new Body { Active=true,Owner=owner,Mass=64,Position=position,Previous=position,MergeAt=1000 };
            }
            double[] times=new double[1500]; Stopwatch watch=new Stopwatch(); int peakCount=0;
            for(int tick=0;tick<times.Length;tick++)
            {
                watch.Restart(); simulation.Step(new PlayerCommand { Direction=new V2(1,0),Feed=true }); watch.Stop();
                times[tick]=watch.Elapsed.TotalMilliseconds;
                int count=0; foreach(Body body in simulation.Bodies) if(body.Active) count++;
                peakCount=Math.Max(peakCount,count);
                Assert(count<=players*16,"Fragment capacity exceeded");
            }
            Array.Sort(times);
            Assert(peakCount==players*16,"Stress scenario did not exercise full fragment population");
            UnityEngine.Debug.Log("BALL_STRESS bodies="+peakCount+" p50_ms="+times[750].ToString("F3")+" p95_ms="+times[1425].ToString("F3")+" p99_ms="+times[1485].ToString("F3")+" max_ms="+times[1499].ToString("F3"));
        }
        [MenuItem("Ball/Build/This Computer")]
        public static void Build()
        {
            Prepare(); Verify(); BuildEnvironment.ConfigureDesktop();
            string path=BuildEnvironment.DesktopPath(); Directory.CreateDirectory(Path.GetDirectoryName(path));
            var report=BuildPipeline.BuildPlayer(EditorBuildSettings.scenes,path,BuildEnvironment.DesktopTarget,BuildOptions.Development);
            if(report.summary.result!=UnityEditor.Build.Reporting.BuildResult.Succeeded) throw new Exception("Player build failed");
            UnityEngine.Debug.Log("BALL_DESKTOP_BUILD PASSED target="+BuildEnvironment.DesktopTarget+" path="+path);
        }
        [MenuItem("Ball/Build/Android APK")]
        public static void BuildAndroid()
        {
            Prepare(); Verify();
            BuildEnvironment.ConfigureAndroid();
            EditorUserBuildSettings.buildAppBundle=false;
            Directory.CreateDirectory("Builds/Android");
            var report=BuildPipeline.BuildPlayer(EditorBuildSettings.scenes,"Builds/Android/CellGarden.apk",BuildTarget.Android,BuildOptions.Development);
            if(report.summary.result!=UnityEditor.Build.Reporting.BuildResult.Succeeded) throw new Exception("Android build failed");
            UnityEngine.Debug.Log("BALL_ANDROID_BUILD PASSED bytes="+report.summary.totalSize);
        }
    }
}
