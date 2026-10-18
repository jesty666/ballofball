using System;
using UnityEngine;

namespace Ball.Runtime
{
    // This only protects the process/CPU for a short network handoff. The
    // caller still owns the exclusive background network pump and its deadline.
    internal sealed class AndroidMatchBackground : IDisposable
    {
        public const float MaximumSeconds = 120;
        private bool started;

        public bool TryStart(float seconds)
        {
            if (float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds <= 0) return false;
            if (started) return true; // Never renew an existing background lease.
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var bridge = new AndroidJavaClass("org.cellgarden.offline.background.MatchBackgroundService"))
                {
                    if (activity == null) return false;
                    long milliseconds = Math.Max(1, (long)(Math.Min(seconds, MaximumSeconds) * 1000));
                    started = bridge.CallStatic<bool>("start", activity, milliseconds);
                }
            }
            catch (Exception error)
            {
                started = false;
                if (Debug.isDebugBuild) Debug.LogWarning("BALL_BACKGROUND unavailable: " + error.GetType().Name);
            }
            return started;
#else
            started = true;
            return true;
#endif
        }

        public void Stop()
        {
            if (!started) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var bridge = new AndroidJavaClass("org.cellgarden.offline.background.MatchBackgroundService"))
                {
                    if (activity != null) bridge.CallStatic("stop", activity);
                }
            }
            catch (Exception error)
            {
                // Native timeout/stopWithTask also releases the finite lease.
                if (Debug.isDebugBuild) Debug.LogWarning("BALL_BACKGROUND stop: " + error.GetType().Name);
            }
#endif
            started = false;
        }

        public void Dispose() { Stop(); }
    }
}
