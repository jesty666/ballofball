using UnityEngine;

namespace Ball.Runtime
{
    // Suppress small score-pulse changes in framing, independently of the
    // much longer visible ball-size animation. Positions remain unfiltered.
    internal struct CameraViewRadiusState
    {
        private bool initialized;
        private int owner,spawn;
        private ulong identity;
        private float radius,lastTarget;
        public float Advance(int currentOwner,int currentSpawn,ulong currentIdentity,float mass,float delta,bool reset)
        {
            float next=BodyVisualState.DisplayRadius(mass);
            // Birth/topology changes and large growth get their full framing
            // immediately. A feed can remove up to14 of a33-point ball,
            // roughly a23% radius change, so it remains within this band.
            if(!initialized||reset||owner!=currentOwner||spawn!=currentSpawn||identity!=currentIdentity||
                Mathf.Abs(next-lastTarget)>Mathf.Max(.12f,lastTarget*.25f)||delta<=0)
            {initialized=true;radius=next;}
            else
            {
                float blend=1-Mathf.Exp(-delta/.10f);
                radius=Mathf.Lerp(radius,next,blend);
                if(Mathf.Abs(radius-next)<.00001f)radius=next;
            }
            owner=currentOwner;spawn=currentSpawn;identity=currentIdentity;lastTarget=next;
            return radius;
        }
    }
}
