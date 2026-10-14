using System;
using UnityEngine;

namespace Ball.Runtime
{
    // Android's foreground Wi-Fi mode is scoped to a connected match.
    internal sealed class AndroidNetworkLatency : IDisposable
    {
        private bool active;
        public int Mode { get; private set; }
#if UNITY_ANDROID && !UNITY_EDITOR
        private AndroidJavaObject wifiLock;
#endif
        public bool IsHeld
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return wifiLock != null && wifiLock.Call<bool>("isHeld");
#else
                return false;
#endif
            }
        }

        public void SetActive(bool value)
        {
            if (active == value) return;
            active = value;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!value) { Release(); return; }
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var context = activity.Call<AndroidJavaObject>("getApplicationContext"))
                using (var manager = context.Call<AndroidJavaObject>("getSystemService", "wifi"))
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                using (var wifiManager = new AndroidJavaClass("android.net.wifi.WifiManager"))
                {
                    if (manager == null) return;
                    Mode = wifiManager.GetStatic<int>(version.GetStatic<int>("SDK_INT") >= 29 ?
                        "WIFI_MODE_FULL_LOW_LATENCY" : "WIFI_MODE_FULL_HIGH_PERF");
                    wifiLock = manager.Call<AndroidJavaObject>("createWifiLock", Mode, "CellGarden:NetworkMatch");
                    wifiLock.Call("setReferenceCounted", false);
                    wifiLock.Call("acquire");
                }
                if (Debug.isDebugBuild) Debug.Log("BALL_WIFI_LATENCY acquired mode=" + Mode);
            }
            catch (AndroidJavaException error)
            {
                Release();
                Debug.LogWarning("BALL_WIFI_LATENCY unavailable: " + error.Message);
            }
#endif
        }

        private void Release()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (wifiLock == null) return;
            try { if (wifiLock.Call<bool>("isHeld")) wifiLock.Call("release"); }
            catch (AndroidJavaException error) { Debug.LogWarning("BALL_WIFI_LATENCY release: " + error.Message); }
            finally { wifiLock.Dispose(); wifiLock = null; }
            if (Debug.isDebugBuild) Debug.Log("BALL_WIFI_LATENCY released");
#endif
        }

        public void Dispose() { active = false; Release(); }
    }
}
