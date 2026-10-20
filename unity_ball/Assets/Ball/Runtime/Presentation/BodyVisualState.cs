using UnityEngine;

namespace Ball.Runtime
{
    // Ordinary 2D DrawCircle response recovered from the loaded game's IL.
    // Simulation radius and mass remain authoritative for all rules.
    public struct BodyVisualState
    {
        public float Radius { get; private set; }
        private const float AnimationDuration=1.7f;
        private float score, target, elapsed, coefficient, deadline;
        private ulong generation;
        private bool initialized, animating, absoluteDeadline;

        public static float DisplayRadius(float mass)
        { return (int)(Mathf.Sqrt(mass*.165f+.6f)*50f)*.01f; }

        public float Advance(int identity,float mass,float delta)
        { return Advance((ulong)(uint)identity,mass,delta,0); }

        public float Advance(ulong identity,float mass,float delta)
        { return Advance(identity,mass,delta,0); }

        public float Advance(int identity,float mass,float delta,float minimumAnimatedChange)
        { return Advance((ulong)(uint)identity,mass,delta,minimumAnimatedChange); }

        public float Advance(ulong identity,float mass,float delta,float minimumAnimatedChange)
        { return AdvanceCore(identity,mass,delta,minimumAnimatedChange,false,0); }

        public float AdvanceAt(ulong identity,float mass,float gameTime,float minimumAnimatedChange)
        { return AdvanceCore(identity,mass,0,minimumAnimatedChange,true,gameTime); }

        public void ReceiveAt(ulong identity,float mass,float gameTime,float minimumAnimatedChange)
        { ReceiveCore(identity,mass,minimumAnimatedChange,true,gameTime); }

        private bool ReceiveCore(ulong identity,float mass,float minimumAnimatedChange,bool useGameTime,float gameTime)
        {
            if(!initialized||generation!=identity)
            {
                initialized=true; generation=identity; score=mass;
                target=Radius=DisplayRadius(mass); elapsed=0; animating=false;
                absoluteDeadline=false;
                return false;
            }
            if(score!=mass)
            {
                score=mass; target=DisplayRadius(mass); elapsed=0;
                absoluteDeadline=useGameTime;
                if(useGameTime)deadline=gameTime+AnimationDuration;
                animating=Mathf.Abs(Radius-target)>Mathf.Max(0,minimumAnimatedChange);
                if(!animating) { Radius=target; return false; }
                coefficient=.588f+AppearanceSettings.MergeAnimationOffset*.001f;
            }
            return animating;
        }

        private float AdvanceCore(ulong identity,float mass,float delta,float minimumAnimatedChange,bool useGameTime,float gameTime)
        {
            bool retargeted=!initialized||generation!=identity||score!=mass;
            if(!ReceiveCore(identity,mass,minimumAnimatedChange,useGameTime,gameTime))return Radius;
            // SetRadius starts its deadline at the current game clock. Every
            // later score change restarts it, including equal quantized radii.
            float remaining;
            if(useGameTime)
            {
                if(!absoluteDeadline) { deadline=gameTime+(AnimationDuration-elapsed); absoluteDeadline=true; }
                if(deadline<gameTime) { animating=false; return Radius; }
                remaining=deadline-gameTime;
                elapsed=AnimationDuration-remaining;
            }
            else
            {
                absoluteDeadline=false;
                if(!retargeted)elapsed+=Mathf.Max(0,delta);
                if(elapsed>AnimationDuration) { animating=false; return Radius; }
                remaining=AnimationDuration-elapsed;
            }
            float progress=Mathf.Clamp01(1-remaining*coefficient);
            Radius+=(target-Radius)*progress;
            return Radius;
        }
    }
}
