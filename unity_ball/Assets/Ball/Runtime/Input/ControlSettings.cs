using UnityEngine;
using UnityEngine.EventSystems;

namespace Ball.Runtime
{
    public static class ControlSettings
    {
        // The reference-resolution wheel is 140px. CanvasScaler expands it
        // on wide phones, so the old 200px default made both the knob and
        // touch travel visibly larger than the official control.
        private static readonly float[] Sizes={140,118,100};
        private static readonly Vector2[] Positions={new Vector2(.14f,.21f),new Vector2(.91f,.20f),new Vector2(.81f,.15f)};
        public static float MinimumSize(int control) { return control==0?100:60; }
        public static float MaximumSize(int control) { return control==0?300:240; }
        public static float Size(int control) { return Mathf.Clamp(PlayerPrefs.GetFloat("controls.size."+control,Sizes[control]),MinimumSize(control),MaximumSize(control)); }
        public static Vector2 Position(int control) { return new Vector2(PlayerPrefs.GetFloat("controls.x."+control,Positions[control].x),PlayerPrefs.GetFloat("controls.y."+control,Positions[control].y)); }
        public static bool FixedStick { get { return PlayerPrefs.GetInt("controls.fixed",0)==1; } set { PlayerPrefs.SetInt("controls.fixed",value?1:0); PlayerPrefs.Save(); } }
        public static bool SplitOnRelease
        {
            get { return PlayerPrefs.GetInt("controls.splitOnRelease",0)==1; }
            set { PlayerPrefs.SetInt("controls.splitOnRelease",value?1:0); PlayerPrefs.Save(); }
        }
        // Official LocalDataManager stores both input sliders as percentages.
        private const string PercentageSettingsVersionKey="controls.percentageSettingsVersion";
        private static bool percentageSettingsMigrated;
        private static void EnsurePercentageSettingsMigrated()
        {
            if(percentageSettingsMigrated)return;
            int version=PlayerPrefs.GetInt(PercentageSettingsVersionKey,0);
            if(version<1)
            {
                MigrateLegacyPercentage("controls.joystickSensitivity");
                MigrateLegacyPercentage("controls.joystickResponseSpeed");
                version=1;
            }
            if(version<2)
            {
                MigrateSensitivityToOfficialRange();
                MigrateResponseToOfficialRange();
                PlayerPrefs.SetInt(PercentageSettingsVersionKey,2); PlayerPrefs.Save();
            }
            percentageSettingsMigrated=true;
        }
        private static void MigrateLegacyPercentage(string key)
        {
            if(!PlayerPrefs.HasKey(key))return;
            int oldValue=PlayerPrefs.GetInt(key,50);
            if(oldValue>=1&&oldValue<=5)PlayerPrefs.SetInt(key,(oldValue-1)*25);
            else PlayerPrefs.SetInt(key,Mathf.Clamp(oldValue,0,100));
        }
        private static void MigrateSensitivityToOfficialRange()
        {
            const string key="controls.joystickSensitivity";
            if(!PlayerPrefs.HasKey(key))return;
            float oldPercent=Mathf.Clamp(PlayerPrefs.GetInt(key,50),0,100)*.01f;
            float oldThresholdPixels=Mathf.Lerp(80f,0f,oldPercent);
            int officialPercent=Mathf.Clamp(Mathf.RoundToInt(Mathf.InverseLerp(40f,1f,oldThresholdPixels)*100f),0,100);
            PlayerPrefs.SetInt(key,officialPercent);
        }
        private static void MigrateResponseToOfficialRange()
        {
            const string key="controls.joystickResponseSpeed";
            if(!PlayerPrefs.HasKey(key))return;
            float oldPercent=Mathf.Clamp(PlayerPrefs.GetInt(key,50),0,100)*.01f;
            float oldInterval=Mathf.Lerp(.06f,.02f,oldPercent);
            int officialPercent=Mathf.Clamp(Mathf.RoundToInt(Mathf.InverseLerp(.08f,.01f,oldInterval)*100f),0,100);
            PlayerPrefs.SetInt(key,officialPercent);
        }
        public static int JoystickSensitivity
        {
            get { EnsurePercentageSettingsMigrated(); return Mathf.Clamp(PlayerPrefs.GetInt("controls.joystickSensitivity",0),0,100); }
            set { EnsurePercentageSettingsMigrated(); PlayerPrefs.SetInt("controls.joystickSensitivity",Mathf.Clamp(value,0,100)); PlayerPrefs.Save(); ApplyJoystickDragThreshold(); }
        }
        public static int JoystickResponseSpeed
        {
            get { EnsurePercentageSettingsMigrated(); return Mathf.Clamp(PlayerPrefs.GetInt("controls.joystickResponseSpeed",0),0,100); }
            set { EnsurePercentageSettingsMigrated(); PlayerPrefs.SetInt("controls.joystickResponseSpeed",Mathf.Clamp(value,0,100)); PlayerPrefs.Save(); }
        }
        // Official GameCoreCenter.RefreshSendOffset maps 0..100% onto
        // 80ms..GameConfig.JostickOffset (10ms in the recovered config).
        public static float JoystickResponseInterval
        {
            get { return Mathf.Lerp(.08f,.01f,JoystickResponseSpeed/100f); }
        }
        // SendMove checks `timeoffset > SendOffset` once per FixedUpdate and
        // increments timeoffset after the check, so the observable cadence is
        // rounded up to the next fixed step (strictly past the target).
        public static float JoystickResponseCadence
        {
            get
            {
                float fixedStep=Mathf.Max(.0001f,Time.fixedDeltaTime);
                return (Mathf.Floor(JoystickResponseInterval/fixedStep)+1f)*fixedStep;
            }
        }
        public static int ArrowTurnSpeed
        {
            get { return Mathf.Clamp(PlayerPrefs.GetInt("controls.arrowTurnSpeed",3),1,5); }
            set { PlayerPrefs.SetInt("controls.arrowTurnSpeed",Mathf.Clamp(value,1,5)); PlayerPrefs.Save(); }
        }
        // Official GameSettingSystemPanel maps its slider to UICamera's global
        // touchDragThreshold in screen pixels, not to a normalized stick radius.
        public static float JoystickDragThresholdPixels
        {
            get { return Mathf.Lerp(40f,1f,JoystickSensitivity/100f); }
        }
        public static void ApplyJoystickDragThreshold()
        {
            EventSystem events=EventSystem.current;
            if(events!=null)events.pixelDragThreshold=Mathf.RoundToInt(JoystickDragThresholdPixels);
        }
        public static float ArrowRotateRatio
        {
            // Official BallArrow.rotateRatioDefault is 10. The settings
            // slider changes that ratio directly rather than converting it
            // to an angular velocity.
            get { return Mathf.Lerp(5f,15f,(ArrowTurnSpeed-1)/4f); }
        }
        private static float MaximumY(int control) { return control==0?.65f:1f; }
        public static Vector2 ConstrainPosition(int control,float size,Vector2 position,Vector2 surfaceSize)
        {
            float half=size*.5f,width=Mathf.Max(1,surfaceSize.x),height=Mathf.Max(1,surfaceSize.y);
            float minX=Mathf.Max(control==0?.08f:.55f,half/width),maxX=Mathf.Min(control==0?.42f:.94f,1-half/width);
            // Action buttons can reach the safe-area edge. Their radius is
            // the only top inset; the joystick keeps its existing region.
            return new Vector2(Mathf.Clamp(position.x,minX,maxX),
                Mathf.Clamp(position.y,Mathf.Max(.08f,half/height),Mathf.Min(MaximumY(control),1-half/height)));
        }
        public static void Set(int control,float size,Vector2 position)
        {
            PlayerPrefs.SetFloat("controls.size."+control,Mathf.Clamp(size,MinimumSize(control),MaximumSize(control)));
            PlayerPrefs.SetFloat("controls.x."+control,Mathf.Clamp(position.x,control==0?.08f:.55f,control==0?.42f:.94f));
            PlayerPrefs.SetFloat("controls.y."+control,Mathf.Clamp(position.y,.08f,MaximumY(control))); PlayerPrefs.Save();
        }
        public static void Reset()
        { for(int i=0;i<3;i++) Set(i,Sizes[i],Positions[i]); FixedStick=false; SplitOnRelease=false; JoystickSensitivity=0; JoystickResponseSpeed=0; ArrowTurnSpeed=3; AppearanceSettings.MergeAnimationOffset=-10; }
    }
}
