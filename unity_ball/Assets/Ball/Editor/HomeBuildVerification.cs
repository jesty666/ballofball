using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Ball.Editor
{
    public static class HomeBuildVerification
    {
        public static void BuildPlayers()
        {
            BuildEnvironment.ConfigureDesktop();
            Check(BuildEnvironment.DesktopPath(),BuildEnvironment.DesktopTarget);
            BuildEnvironment.ConfigureAndroid();
            Check("Builds/Android/CellGarden.apk",BuildTarget.Android);
        }
        private static void Check(string path,BuildTarget target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var report=BuildPipeline.BuildPlayer(EditorBuildSettings.scenes,path,target,BuildOptions.Development);
            if(report.summary.result!=BuildResult.Succeeded) throw new Exception("Home build failed: "+target);
            Debug.Log("BALL_HOME_BUILD PASSED target="+target);
        }
    }
}
