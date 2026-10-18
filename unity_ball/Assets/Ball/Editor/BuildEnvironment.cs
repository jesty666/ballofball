using System;
using System.IO;
using UnityEditor;
using UnityEditor.Android;
using UnityEngine;

namespace Ball.Editor
{
    public static class BuildEnvironment
    {
        public static BuildTarget DesktopTarget => Application.platform == RuntimePlatform.OSXEditor
            ? BuildTarget.StandaloneOSX : Application.platform == RuntimePlatform.WindowsEditor
            ? BuildTarget.StandaloneWindows64 : BuildTarget.StandaloneLinux64;

        public static string DesktopPath(bool network = false)
        {
            string platform = DesktopTarget == BuildTarget.StandaloneOSX ? "Mac"
                : DesktopTarget == BuildTarget.StandaloneWindows64 ? "Windows" : "Linux";
            string name = DesktopTarget == BuildTarget.StandaloneOSX ? "CellGarden.app"
                : DesktopTarget == BuildTarget.StandaloneWindows64 ? "CellGarden.exe" : "CellGarden";
            return Path.Combine("Builds", (network ? "Network" : "") + platform, name);
        }

        public static void ConfigureDesktop()
        {
#if UNITY_EDITOR_OSX
            UnityEditor.OSXStandalone.UserBuildSettings.architecture = UnityEditor.Build.OSArchitecture.ARM64;
#endif
            PlayerSettings.insecureHttpOption = InsecureHttpOption.DevelopmentOnly;
        }

        [MenuItem("Ball/Configure Development Environment")]
        public static void ConfigureAndroid()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string embedded = BuildPipeline.GetPlaybackEngineDirectory(BuildTarget.Android, BuildOptions.None);
            string defaultSdk = Application.platform == RuntimePlatform.OSXEditor
                ? Path.Combine(home, "Library/Android/sdk") : Application.platform == RuntimePlatform.WindowsEditor
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android/Sdk")
                : Path.Combine(home, "Android/Sdk");
            string sdk = Select("Android SDK", "BALL_ANDROID_SDK", Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
                Environment.GetEnvironmentVariable("ANDROID_HOME"), defaultSdk, AndroidExternalToolsSettings.sdkRootPath);
            string ndk = Select("Android NDK", "BALL_ANDROID_NDK", Path.Combine(embedded, "NDK"), AndroidExternalToolsSettings.ndkRootPath);
            string jdk = Select("Java JDK", "BALL_ANDROID_JDK", Path.Combine(embedded, "OpenJDK"), AndroidExternalToolsSettings.jdkRootPath);
            if (!Directory.Exists(Path.Combine(sdk, "platform-tools")))
                throw new InvalidOperationException("Android SDK is missing platform-tools: " + sdk);
            if (!File.Exists(Path.Combine(ndk, "source.properties")))
                throw new InvalidOperationException("Android NDK is incomplete: " + ndk);
            string java = Path.Combine(jdk, "bin", Application.platform == RuntimePlatform.WindowsEditor ? "java.exe" : "java");
            if (!File.Exists(java)) throw new InvalidOperationException("Java JDK is incomplete: " + jdk);
            AndroidExternalToolsSettings.sdkRootPath = sdk;
            AndroidExternalToolsSettings.ndkRootPath = ndk;
            AndroidExternalToolsSettings.jdkRootPath = jdk;
            PlayerSettings.Android.forceInternetPermission = true;
            PlayerSettings.insecureHttpOption = InsecureHttpOption.DevelopmentOnly;
            PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.optimizedFramePacing=true;
            Debug.Log("BALL_ANDROID_PACING optimized="+PlayerSettings.Android.optimizedFramePacing);
            ConfigureDesktop();
            Debug.Log("BALL_BUILD_ENVIRONMENT sdk=" + sdk + " ndk=" + ndk + " jdk=" + jdk);
        }

        private static string Select(string label, string variable, params string[] candidates)
        {
            string configured = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(configured))
            {
                if (!Directory.Exists(configured)) throw new InvalidOperationException(variable + " does not exist: " + configured);
                return Path.GetFullPath(configured);
            }
            foreach (string candidate in candidates)
                if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate)) return Path.GetFullPath(candidate);
            throw new InvalidOperationException(label + " not found. Install Android Build Support with NDK/OpenJDK in Unity Hub, or set " + variable + ".");
        }

        public static void VerifyProject()
        {
            ProjectTools.Prepare();
            ConfigureAndroid();
            ProjectTools.Verify();
            NetworkVerification.Verify();
            AssetDatabase.SaveAssets();
            Debug.Log("BALL_MAC_SETUP PASSED");
        }
    }
}
