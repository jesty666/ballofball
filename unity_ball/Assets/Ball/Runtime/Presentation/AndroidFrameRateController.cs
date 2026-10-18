#if UNITY_ANDROID && !UNITY_EDITOR
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ball.Runtime
{
    // Unity owns frame pacing. The Surface hint opts games into Android 15+
    // high refresh. Only request a particular physical mode when the highest
    // mode cannot evenly present the target (for example 120 FPS on 144 Hz).
    internal sealed class AndroidFrameRateController : MonoBehaviour
    {
        private static AndroidFrameRateController instance;
        private static int requestVersion;
        private int target,attempt,width,height;
        private float due;
        private float nextRefreshCheck;
        private double lastRefreshHz;
        private bool pending;
        private static readonly float[] RetryTimes={0,.5f,1.5f,3f};
        public static void Request(int value)
        {
            if(instance==null)
            {
                var owner=new GameObject("AndroidFrameRateController");
                DontDestroyOnLoad(owner);instance=owner.AddComponent<AndroidFrameRateController>();
            }
            instance.target=value;instance.Schedule();
        }
        private void Schedule()
        {
            Interlocked.Increment(ref requestVersion);attempt=0;due=Time.realtimeSinceStartup;pending=true;
            width=Screen.width;height=Screen.height;
            lastRefreshHz=Screen.currentResolution.refreshRateRatio.value;nextRefreshCheck=Time.realtimeSinceStartup+1;
        }
        private void OnApplicationFocus(bool focused) {if(focused&&target>0) Schedule();}
        private void OnApplicationPause(bool paused) {if(!paused&&target>0) Schedule();}
        private void Update()
        {
            if(target<=0) return;
            if(width!=Screen.width||height!=Screen.height) Schedule();
            if(Time.realtimeSinceStartup>=nextRefreshCheck)
            {
                nextRefreshCheck=Time.realtimeSinceStartup+1;double hz=Screen.currentResolution.refreshRateRatio.value;
                if(System.Math.Abs(hz-lastRefreshHz)>.5)Schedule();
            }
            if(!pending||Time.realtimeSinceStartup<due) return;
            // Reapply after Surface creation/mode negotiation as well as on
            // selection. This is a bounded lifecycle retry, never a per-frame JNI call.
            QualitySettings.vSyncCount=0;OnDemandRendering.renderFrameInterval=1;
            Application.targetFrameRate=target;
            HintSurface(target,Volatile.Read(ref requestVersion),attempt==0);
            attempt++;
            if(attempt>=RetryTimes.Length) pending=false;
            else due=Time.realtimeSinceStartup+RetryTimes[attempt]-RetryTimes[attempt-1];
        }
        private static void HintSurface(int fps,int version,bool resetWindowPreference)
        {
            bool log=Debug.isDebugBuild;
            try
            {
                using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    if(activity==null) return;
                    activity.Call("runOnUiThread",new AndroidJavaRunnable(()=>
                    {
                        if(version!=Volatile.Read(ref requestVersion)) return;
                        try
                        {
                            using(var currentPlayer=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                            using(var currentActivity=currentPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                            {
                                if(currentActivity==null) return;
                                using(var window=currentActivity.Call<AndroidJavaObject>("getWindow"))
                                {
                                    if(window==null) return;
                                    using(var attributes=window.Call<AndroidJavaObject>("getAttributes"))
                                    using(var decor=window.Call<AndroidJavaObject>("getDecorView"))
                                    using(var surfaceClass=new AndroidJavaClass("android.view.SurfaceView"))
                                    using(var groupClass=new AndroidJavaClass("android.view.ViewGroup"))
                                    using(var osVersion=new AndroidJavaClass("android.os.Build$VERSION"))
                                    {
                                        // Clear stale preferences on selection/resume; reapply
                                        // only a required compatible mode during bounded retries.
                                        int requestedMode=RequiredDisplayMode(currentActivity,fps);
                                        bool updateWindow=resetWindowPreference||requestedMode!=0;
                                        if(updateWindow)
                                        {
                                            attributes.Set("preferredDisplayModeId",requestedMode);
                                            attributes.Set("preferredRefreshRate",requestedMode==0?0f:(float)fps);window.Call("setAttributes",attributes);
                                        }
                                        int visited=0;
                                        bool applied=osVersion.GetStatic<int>("SDK_INT")>=30&&
                                            ApplyToSurface(decor,surfaceClass,groupClass,fps,0,ref visited);
                                        if(log) Debug.Log("BALL_FRAME_RATE target="+fps+" surface_hint="+applied+" requested_mode="+
                                            (updateWindow?requestedMode.ToString():"retained"));
                                    }
                                }
                            }
                        }
                        catch(AndroidJavaException error) {Debug.LogWarning("BALL_FRAME_RATE surface_hint_unavailable "+error.Message);}
                    }));
                }
            }
            catch(AndroidJavaException error) {Debug.LogWarning("BALL_FRAME_RATE activity_unavailable "+error.Message);}
        }
        private static int RequiredDisplayMode(AndroidJavaObject activity,int fps)
        {
            using(var manager=activity.Call<AndroidJavaObject>("getWindowManager"))
            using(var display=manager.Call<AndroidJavaObject>("getDefaultDisplay"))
            using(var current=display.Call<AndroidJavaObject>("getMode"))
            {
                int width=current.Call<int>("getPhysicalWidth"),height=current.Call<int>("getPhysicalHeight");
                float highest=0,compatible=float.MaxValue;int selected=0;
                var modes=display.Call<AndroidJavaObject[]>("getSupportedModes");
                foreach(var mode in modes) using(mode)
                {
                    if(mode.Call<int>("getPhysicalWidth")!=width||mode.Call<int>("getPhysicalHeight")!=height) continue;
                    float hz=mode.Call<float>("getRefreshRate");highest=Mathf.Max(highest,hz);
                    if(EvenCadence(hz,fps)&&hz<compatible) {compatible=hz;selected=mode.Call<int>("getModeId");}
                }
                // Keep free negotiation when the highest same-resolution mode
                // presents the target evenly. Otherwise prefer an actual compatible
                // mode (e.g. 120 Hz for 120 FPS on a 144 Hz panel). Zero also
                // leaves unsupported targets to Android; never invent a mode.
                return EvenCadence(highest,fps)?0:selected;
            }
        }
        private static bool EvenCadence(float hz,int fps)
        {
            float multiple=hz/fps;
            return multiple>=.99f&&Mathf.Abs(multiple-Mathf.Round(multiple))<.01f;
        }
        private static bool ApplyToSurface(AndroidJavaObject view,AndroidJavaClass surfaceClass,
            AndroidJavaClass groupClass,int fps,int depth,ref int visited)
        {
            if(view==null||depth>12||++visited>128) return false;
            if(AndroidJNI.IsInstanceOf(view.GetRawObject(),surfaceClass.GetRawClass()))
            {
                using(var holder=view.Call<AndroidJavaObject>("getHolder"))
                using(var surface=holder.Call<AndroidJavaObject>("getSurface"))
                {
                    if(surface==null||!surface.Call<bool>("isValid")) return false;
                    // DEFAULT compatibility is for interactive games; FIXED_SOURCE
                    // describes video cadence and AT_LEAST is intended for UI views.
                    // High-refresh selections may require a non-seamless switch.
                    // Only permit that for an explicit 120/144 selection, in the
                    // bounded lifecycle retry; do not flip modes every frame.
                    using(var version=new AndroidJavaClass("android.os.Build$VERSION"))
                    {
                        if(fps>=120&&version.GetStatic<int>("SDK_INT")>=31)surface.Call("setFrameRate",(float)fps,0,1);
                        else surface.Call("setFrameRate",(float)fps,0);
                    }
                    return true;
                }
            }
            if(!AndroidJNI.IsInstanceOf(view.GetRawObject(),groupClass.GetRawClass())) return false;
            int count=view.Call<int>("getChildCount");
            for(int index=0;index<count;index++)
                using(var child=view.Call<AndroidJavaObject>("getChildAt",index))
                    if(ApplyToSurface(child,surfaceClass,groupClass,fps,depth+1,ref visited)) return true;
            return false;
        }
        private void OnDestroy()
        {if(instance==this) {Interlocked.Increment(ref requestVersion);instance=null;}}
    }
}
#endif
