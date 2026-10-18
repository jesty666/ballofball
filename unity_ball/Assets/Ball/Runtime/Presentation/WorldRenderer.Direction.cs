using Ball.Domain;
using UnityEngine;

namespace Ball.Runtime
{
    public sealed partial class WorldRenderer
    {
        private Mesh directionMesh;
        private int directionOwner=-1;
        private V2 controlDirection;
        private V2 targetControlDirection;
        private bool directionSmoothing;
        public int VisibleMovementIndicators{get;private set;}

        public void SetMovementIndicator(int owner,V2 direction)
        {
            if(float.IsNaN(direction.X)||float.IsInfinity(direction.X)||float.IsNaN(direction.Y)||float.IsInfinity(direction.Y))direction=new V2();
            V2 next=direction.LengthSquared>1?direction.Normalized:direction;
            if(owner<0||next.LengthSquared<=.000001f)
            {directionMesh?.Clear();VisibleMovementIndicators=0;controlDirection=new V2();targetControlDirection=new V2();directionSmoothing=false;}
            if(owner!=directionOwner||controlDirection.LengthSquared<=.000001f)
            {controlDirection=next;directionSmoothing=false;}
            else directionSmoothing=true;
            directionOwner=owner;targetControlDirection=next;
        }
        private void RenderMovementIndicators(int observed)
        {
            Clear();VisibleMovementIndicators=0;
            if(directionSmoothing&&targetControlDirection.LengthSquared>.000001f&&controlDirection.LengthSquared>.000001f)
            {
                float from=Mathf.Atan2(controlDirection.Y,controlDirection.X)*Mathf.Rad2Deg;
                float to=Mathf.Atan2(targetControlDirection.Y,targetControlDirection.X)*Mathf.Rad2Deg;
                // BallArrow uses a per-frame rotate ratio (default 10), not
                // a fixed degrees-per-second speed.
                float blend=Mathf.Clamp01(Time.unscaledDeltaTime*ControlSettings.ArrowRotateRatio);
                float angle=Mathf.LerpAngle(from,to,blend);
                float radians=angle*Mathf.Deg2Rad;
                controlDirection=new V2(Mathf.Cos(radians),Mathf.Sin(radians));
                if(Mathf.Abs(Mathf.DeltaAngle(angle,to))<.1f){controlDirection=targetControlDirection;directionSmoothing=false;}
            }
            if(observed==directionOwner&&controlDirection.LengthSquared>.000001f)
            {
                float left=float.MaxValue,right=float.MinValue,bottom=float.MaxValue,top=float.MinValue;
                bool alive=false;
                for(int i=observed*16;i<(observed+1)*16;i++)if(presentedBodies[i].Active)
                {
                    V2 p=positions[i];float r=radii[i];alive=true;
                    left=Mathf.Min(left,p.X-r);right=Mathf.Max(right,p.X+r);bottom=Mathf.Min(bottom,p.Y-r);top=Mathf.Max(top,p.Y+r);
                }
                if(alive)
                {
                    // Match the shared target of the stick, using the same
                    // presented cells as the camera instead of delayed packets.
                    float extent=Mathf.Max((right-left)*.375f,(top-bottom)*.5f);
                    float view=Mathf.Clamp(extent*Mathf.Max(8/Mathf.Sqrt(Mathf.Max(extent,.001f)),1.5f),10,100);
                    V2 target=new V2((left+right)*.5f,(bottom+top)*.5f)+controlDirection*view;
                    float pixelsPerUnit=Mathf.Max(1,Camera.pixelHeight)/Mathf.Max(.001f,2*Camera.orthographicSize);
                    float screenScale=Mathf.Max(1,Camera.pixelHeight)/720f;
                    for(int i=observed*16;i<(observed+1)*16;i++)if(drawnBodies[i])
                    {
                        V2 point=positions[i],toward=target-point;float radius=radii[i],diameter=radius*2*pixelsPerUnit;
                        if(diameter<10*screenScale||toward.LengthSquared<.01f)continue;
                        V2 axis=toward.Normalized,side=new V2(-axis.Y,axis.X);
                        float length=Mathf.Clamp(diameter*.18f,7*screenScale,34*screenScale)/pixelsPerUnit;
                        float gap=3*screenScale/pixelsPerUnit;
                        V2 start=point+axis*(radius+gap),tip=start+axis*length;
                        // A broad curved tail follows the round silhouette;
                        // keep one shared mesh rather than a sprite per cell.
                        int at=vertices.Count;float z=bodyDepths[i]-.0015f;
                        vertices.Add(new Vector3(tip.X,tip.Y,z));colors.Add(new Color(.43f,.51f,.79f));uvs.Add(Vector2.zero);
                        const int curveSegments=12;
                        for(int q=0;q<=curveSegments;q++)
                        {
                            float t=q/(float)curveSegments;
                            V2 tail=start+side*((1-2*t)*length*.95f)+axis*(4*t*(1-t)*length*.34f);
                            vertices.Add(new Vector3(tail.X,tail.Y,z));colors.Add(new Color(.32f,.39f,.63f));uvs.Add(Vector2.zero);
                            if(q>0){triangles.Add(at);triangles.Add(at+q);triangles.Add(at+q+1);}
                        }
                        VisibleMovementIndicators++;
                    }
                }
            }
            Commit(directionMesh);
        }
    }
}
