using UnityEngine;

namespace Ball.Runtime
{
    // Ordinary DrawCircle response recovered in the Godot reference.
    // Simulation radius and mass remain authoritative for all rules.
    public struct BodyVisualState
    {
        public float Radius { get; private set; }
        private float score, target, elapsed;
        private ulong generation;
        private bool initialized, animating;

        public static float DisplayRadius(float mass)
        { return (int)(Mathf.Sqrt(mass*.165f+.6f)*50f)*.01f; }

        public float Advance(int identity,float mass,float delta)
        { return Advance((ulong)(uint)identity,mass,delta); }

        public float Advance(ulong identity,float mass,float delta)
        {
            float next=DisplayRadius(mass);
            if(!initialized||generation!=identity)
            {
                initialized=true; generation=identity; score=mass;
                target=Radius=next; elapsed=0; animating=false;
                return Radius;
            }
            if(score!=mass)
            { score=mass; target=next; elapsed=0; animating=Radius!=target; }
            if(!animating||delta<=0) return Radius;
            float duration=1.7f*(1f-AppearanceSettings.MergeAnimationOffset*.05f);
            elapsed=Mathf.Min(duration,elapsed+delta);
            float progress=Mathf.Clamp01(1-(duration-elapsed)/Mathf.Max(.001f,duration));
            Radius+=(target-Radius)*progress;
            if(elapsed>=duration) { Radius=target; animating=false; }
            return Radius;
        }
    }
}
