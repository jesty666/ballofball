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
            Check("Builds/Windows/CellGarden.exe",BuildTarget.StandaloneWindows64);
            string tools=Path.GetFullPath(Path.Combine(Application.dataPath,"../../tools/android"));
            UnityEditor.Android.AndroidExternalToolsSettings.sdkRootPath=Path.Combine(tools,"SDK");
            UnityEditor.Android.AndroidExternalToolsSettings.ndkRootPath=Path.Combine(tools,"android-ndk-r23b");
            UnityEditor.Android.AndroidExternalToolsSettings.jdkRootPath=Path.Combine(tools,"JDK");
            Check("Builds/Android/CellGarden.apk",BuildTarget.Android);
        }
        private static void Check(string path,BuildTarget target)
        {
            var report=BuildPipeline.BuildPlayer(EditorBuildSettings.scenes,path,target,BuildOptions.Development);
            if(report.summary.result!=BuildResult.Succeeded) throw new Exception("Home build failed: "+target);
            Debug.Log("BALL_HOME_BUILD PASSED target="+target);
        }
    }
}
