using UnityEngine;

namespace Ball.Runtime
{
    public static class AppearanceSettings
    {
        private static readonly int[] SupportedFrameRates={30,60,90,120};
        private static readonly string[] SupportedFrameRateLabels={"低\n30 FPS","高\n60 FPS","超高\n90 FPS","极限\n120 FPS"};
        public static int TargetFrameRate
        {
            get
            {
                int value=PlayerPrefs.GetInt("appearance.frameRate",60);
                for(int i=0;i<SupportedFrameRates.Length;i++) if(SupportedFrameRates[i]==value) return value;
                return 60;
            }
            set
            {
                int resolved=60;
                for(int i=0;i<SupportedFrameRates.Length;i++) if(SupportedFrameRates[i]==value) { resolved=value; break; }
                PlayerPrefs.SetInt("appearance.frameRate",resolved); ApplyFrameRate(); PlayerPrefs.Save();
            }
        }
        public static int FrameRateIndex
        {
            get { int value=TargetFrameRate; for(int i=0;i<SupportedFrameRates.Length;i++) if(SupportedFrameRates[i]==value) return i; return 1; }
        }
        public static int[] FrameRateValues { get { return (int[])SupportedFrameRates.Clone(); } }
        public static string[] FrameRateLabels { get { return (string[])SupportedFrameRateLabels.Clone(); } }
        public static int FrameRateForIndex(int index)
        {
            if(index<0||index>=SupportedFrameRates.Length) return 60;
            return SupportedFrameRates[index];
        }
        public static void ApplyFrameRate()
        {
            Application.targetFrameRate=TargetFrameRate;
            QualitySettings.vSyncCount=0;
#if UNITY_ANDROID && !UNITY_EDITOR
            RequestDisplayMode(TargetFrameRate);
#endif
        }
#if UNITY_ANDROID && !UNITY_EDITOR
        private static void RequestDisplayMode(int target)
        {
            bool logRequest=Debug.isDebugBuild;
            using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                activity.Call("runOnUiThread",new AndroidJavaRunnable(()=>
                {
                    try
                    {
                        using(var currentPlayer=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                        using(var currentActivity=currentPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                        using(var window=currentActivity.Call<AndroidJavaObject>("getWindow"))
                        using(var manager=currentActivity.Call<AndroidJavaObject>("getWindowManager"))
                        using(var display=manager.Call<AndroidJavaObject>("getDefaultDisplay"))
                        using(var currentMode=display.Call<AndroidJavaObject>("getMode"))
                        using(var attributes=window.Call<AndroidJavaObject>("getAttributes"))
                        {
                            int width=currentMode.Call<int>("getPhysicalWidth"),height=currentMode.Call<int>("getPhysicalHeight");
                            int selected=currentMode.Call<int>("getModeId"); float bestScore=float.MaxValue,bestRate=0;
                            var modes=display.Call<AndroidJavaObject[]>("getSupportedModes");
                            foreach(var mode in modes) using(mode)
                            {
                                if(mode.Call<int>("getPhysicalWidth")!=width||mode.Call<int>("getPhysicalHeight")!=height) continue;
                                float rate=mode.Call<float>("getRefreshRate");
                                // Prefer an integer multiple for evenly paced mobile frames.
                                float multiple=rate/target,rounded=Mathf.Round(multiple);
                                float score=rounded>=1&&Mathf.Abs(multiple-rounded)<.02f?rate-target:1000+Mathf.Abs(rate-target);
                                if(score<bestScore) { bestScore=score; bestRate=rate; selected=mode.Call<int>("getModeId"); }
                            }
                            attributes.Set("preferredDisplayModeId",selected);
                            window.Call("setAttributes",attributes);
                            if(logRequest) Debug.Log("BALL_FRAME_RATE target="+target+" requested_display_hz="+bestRate);
                        }
                    }
                    catch(AndroidJavaException error) { Debug.LogWarning("Display mode request unavailable: "+error.Message); }
                }));
        }
#endif
        public static bool SmoothRespawn
        {
            get { return PlayerPrefs.GetInt("camera.smoothRespawn",0)==1; }
            set { PlayerPrefs.SetInt("camera.smoothRespawn",value?1:0); PlayerPrefs.Save(); }
        }
        public static int AntiAliasing
        {
            get { int value=PlayerPrefs.GetInt("appearance.msaa",4); return value==2||value==4||value==8?value:0; }
            set { PlayerPrefs.SetInt("appearance.msaa",value); QualitySettings.antiAliasing=value; PlayerPrefs.Save(); }
        }
        public static bool ThreeDimensional
        {
            get { return PlayerPrefs.GetInt("appearance.3d",0)==1; }
            set { PlayerPrefs.SetInt("appearance.3d",value?1:0); PlayerPrefs.Save(); }
        }
    }
}
