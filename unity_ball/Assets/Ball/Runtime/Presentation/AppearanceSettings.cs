using UnityEngine;

namespace Ball.Runtime
{
    public static class AppearanceSettings
    {
        private static bool personalTeamSkin=PlayerPrefs.GetInt("appearance.personalTeamSkin",0)==1;
        public static bool ShowPersonalTeamSkin
        {
            get { return personalTeamSkin; }
            set { personalTeamSkin=value; PlayerPrefs.SetInt("appearance.personalTeamSkin",value?1:0); PlayerPrefs.Save(); }
        }
        private static readonly int[] SupportedFrameRates={60,120,144};
        private static readonly string[] SupportedFrameRateLabels={"60 FPS","120 FPS","144 FPS"};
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
            get { int value=TargetFrameRate; for(int i=0;i<SupportedFrameRates.Length;i++) if(SupportedFrameRates[i]==value) return i; return 0; }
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
            int target=TargetFrameRate;
            // Retired 30/90 selections and invalid saved values migrate once;
            // preserve supported choices when installing an update.
            if(PlayerPrefs.HasKey("appearance.frameRate")&&PlayerPrefs.GetInt("appearance.frameRate")!=target)
            { PlayerPrefs.SetInt("appearance.frameRate",target); PlayerPrefs.Save(); }
            QualitySettings.vSyncCount=0;
            UnityEngine.Rendering.OnDemandRendering.renderFrameInterval=1;
            Application.targetFrameRate=target;
#if UNITY_ANDROID && !UNITY_EDITOR
            AndroidFrameRateController.Request(target);
#endif
        }
        public static bool ShowPerformance
        {
            get { return PlayerPrefs.GetInt("appearance.showPerformance",0)==1; }
            set { PlayerPrefs.SetInt("appearance.showPerformance",value?1:0);PlayerPrefs.Save(); }
        }
        // Official merge-animation control is a signed slider from -10 to 10.
        // It offsets the response coefficient, with a fixed 1.7-second deadline.
        public const int MinimumMergeAnimationOffset=-10;
        public const int MaximumMergeAnimationOffset=10;
        public const int DefaultMergeAnimationOffset=0;
        public static int MergeAnimationOffset
        {
            get { return Mathf.Clamp(PlayerPrefs.GetInt("appearance.mergeAnimationOffset",DefaultMergeAnimationOffset),MinimumMergeAnimationOffset,MaximumMergeAnimationOffset); }
            set { PlayerPrefs.SetInt("appearance.mergeAnimationOffset",Mathf.Clamp(value,MinimumMergeAnimationOffset,MaximumMergeAnimationOffset)); PlayerPrefs.Save(); }
        }
        public static bool SmoothRespawn
        {
            get { return PlayerPrefs.GetInt("camera.smoothRespawn",0)==1; }
            set { PlayerPrefs.SetInt("camera.smoothRespawn",value?1:0); PlayerPrefs.Save(); }
        }
        public static bool ShowIngestionBanners
        {
            get { return PlayerPrefs.GetInt("appearance.ingestionBanners",1)==1; }
            set { PlayerPrefs.SetInt("appearance.ingestionBanners",value?1:0); PlayerPrefs.Save(); }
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
