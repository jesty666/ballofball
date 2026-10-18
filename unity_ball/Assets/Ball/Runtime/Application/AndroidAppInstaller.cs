using System.IO;
using UnityEngine;

namespace Ball.Runtime
{
    internal static class AndroidAppInstaller
    {
        internal static int InstalledCode
        {
            get {
#if UNITY_ANDROID && !UNITY_EDITOR
                using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                using(var installer=new AndroidJavaClass("org.cellgarden.offline.update.AppInstaller"))
                    return installer.CallStatic<int>("versionCode",activity);
#else
                return 0;
#endif
            }
        }
        internal static string CacheDirectory
        {
            get {
#if UNITY_ANDROID && !UNITY_EDITOR
                using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                using(var installer=new AndroidJavaClass("org.cellgarden.offline.update.AppInstaller"))
                    return installer.CallStatic<string>("cacheDirectory",activity);
#else
                return Path.Combine(Application.temporaryCachePath,"ball-updates");
#endif
            }
        }
        internal static string Install(string file,int expectedCode)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
            using(var installer=new AndroidJavaClass("org.cellgarden.offline.update.AppInstaller"))
                return installer.CallStatic<string>("install",activity,file,expectedCode);
#else
            return "unsupported";
#endif
        }
    }
}
