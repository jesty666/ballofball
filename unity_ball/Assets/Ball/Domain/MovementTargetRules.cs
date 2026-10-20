using System;

namespace Ball.Domain
{
    // Shared target geometry for simulation and directional presentation.
    public static class MovementTargetRules
    {
        public static V2 FromBounds(float left,float right,float bottom,float top,V2 direction)
        {
            if(left==float.MaxValue)return new V2(125,125);
            float extent=Math.Max((right-left)*.375f,(top-bottom)*.5f);
            float factor=Math.Max(8/(float)Math.Sqrt(extent),1.5f);
            float view=Math.Max(10,Math.Min(100,extent*factor))*1.1f;
            return new V2((left+right)*.5f,(bottom+top)*.5f)+direction*view;
        }
    }
}
