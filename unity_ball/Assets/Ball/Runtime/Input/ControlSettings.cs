using UnityEngine;

namespace Ball.Runtime
{
    public static class ControlSettings
    {
        // The reference-resolution wheel is 140px. CanvasScaler expands it
        // on wide phones, so the old 200px default made both the knob and
        // touch travel visibly larger than the official control.
        private static readonly float[] Sizes={140,118,100};
        private static readonly Vector2[] Positions={new Vector2(.14f,.21f),new Vector2(.91f,.20f),new Vector2(.81f,.15f)};
        public static float Size(int control) { return Mathf.Clamp(PlayerPrefs.GetFloat("controls.size."+control,Sizes[control]),control==0?100:60,control==0?260:200); }
        public static Vector2 Position(int control) { return new Vector2(PlayerPrefs.GetFloat("controls.x."+control,Positions[control].x),PlayerPrefs.GetFloat("controls.y."+control,Positions[control].y)); }
        public static bool FixedStick { get { return PlayerPrefs.GetInt("controls.fixed",0)==1; } set { PlayerPrefs.SetInt("controls.fixed",value?1:0); PlayerPrefs.Save(); } }
        public static void Set(int control,float size,Vector2 position)
        {
            PlayerPrefs.SetFloat("controls.size."+control,Mathf.Clamp(size,control==0?100:60,control==0?260:200));
            PlayerPrefs.SetFloat("controls.x."+control,Mathf.Clamp(position.x,control==0?.08f:.55f,control==0?.42f:.94f));
            PlayerPrefs.SetFloat("controls.y."+control,Mathf.Clamp(position.y,.08f,.65f)); PlayerPrefs.Save();
        }
        public static void Reset()
        { for(int i=0;i<3;i++) Set(i,Sizes[i],Positions[i]); FixedStick=false; }
    }
}
