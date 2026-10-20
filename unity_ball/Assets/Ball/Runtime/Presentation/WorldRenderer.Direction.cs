using Ball.Domain;
using UnityEngine;

namespace Ball.Runtime
{
    public sealed partial class WorldRenderer
    {
        private Mesh directionMesh;
        private int directionOwner=-1;
        private V2 controlDirection;
        private V2[] movementAxes;
        private Quaternion[] movementRotations;
        private int[] movementGenerations,movementSpawns;
        private bool[] movementNearTarget;
        public int VisibleMovementIndicators{get;private set;}

        public void SetMovementIndicator(int owner,V2 direction)
        {
            if(float.IsNaN(direction.X)||float.IsInfinity(direction.X)||float.IsNaN(direction.Y)||float.IsInfinity(direction.Y))direction=new V2();
            V2 next=direction.LengthSquared>1?direction.Normalized:direction;
            if(owner!=directionOwner||owner<0||next.LengthSquared<=.000001f)
            {
                directionMesh?.Clear();VisibleMovementIndicators=0;
                if(movementAxes!=null)System.Array.Clear(movementAxes,0,movementAxes.Length);
                if(movementRotations!=null)System.Array.Clear(movementRotations,0,movementRotations.Length);
            }
            // Preserve the stick magnitude and the explicit visibility policy.
            directionOwner=owner;controlDirection=next;
        }
        private V2 StableMovementAxis(int slot,V2 toward)
        {
            Body body=presentedBodies[slot];
            bool fresh=Quaternion.Dot(movementRotations[slot],movementRotations[slot])<.000001f||movementGenerations[slot]!=body.Generation||movementSpawns[slot]!=presentedSpawnVersions[slot];
            if(!threeDimensional)
            {
                // The ordinary source arrow follows NetVelocity, including
                // inertia and launch motion. CreateArrow starts at identity.
                Quaternion rotation=fresh?Quaternion.identity:movementRotations[slot];
                if(body.Velocity.LengthSquared>.001f)
                    rotation=Quaternion.Lerp(rotation,
                        Quaternion.FromToRotation(Vector3.right,new Vector3(body.Velocity.X,body.Velocity.Y,0)),
                        ControlSettings.ArrowRotatePercent);
                movementRotations[slot]=rotation;
                Vector3 forward=rotation*Vector3.right;
                V2 velocityAxis=new V2(forward.x,forward.y);
                movementAxes[slot]=velocityAxis;movementNearTarget[slot]=false;
                movementGenerations[slot]=body.Generation;movementSpawns[slot]=presentedSpawnVersions[slot];
                return velocityAxis;
            }
            float distance=toward.Length;
            float nearThreshold=fresh||!movementNearTarget[slot] ? .05f : .10f;
            bool near=distance<nearThreshold;
            V2 desired;
            if(near)
                desired=!fresh?movementAxes[slot]:body.LastVelocity.LengthSquared>.000001f?body.LastVelocity.Normalized:controlDirection.Normalized;
            else desired=toward.Normalized;
            V2 axis=desired;
            if(!fresh)
            {
                float from=Mathf.Atan2(movementAxes[slot].Y,movementAxes[slot].X)*Mathf.Rad2Deg;
                float to=Mathf.Atan2(desired.Y,desired.X)*Mathf.Rad2Deg;
                float dt=Mathf.Max(0,Time.unscaledDeltaTime),ratio=ControlSettings.ArrowRotateRatio;
                float step=Mathf.DeltaAngle(from,to)*(1-Mathf.Exp(-dt*ratio));
                float angle=from+Mathf.Clamp(step,-540*ratio/10*dt,540*ratio/10*dt);
                float radians=angle*Mathf.Deg2Rad;axis=new V2(Mathf.Cos(radians),Mathf.Sin(radians));
            }
            movementRotations[slot]=Quaternion.Euler(0,0,Mathf.Atan2(axis.Y,axis.X)*Mathf.Rad2Deg);
            movementAxes[slot]=axis;movementNearTarget[slot]=near;
            movementGenerations[slot]=body.Generation;movementSpawns[slot]=presentedSpawnVersions[slot];
            return axis;
        }
        private void RenderMovementIndicators(int observed)
        {
            Clear();VisibleMovementIndicators=0;
            if(movementAxes==null||movementAxes.Length!=presentedBodies.Length||movementRotations==null)
            {
                movementAxes=new V2[presentedBodies.Length];movementGenerations=new int[presentedBodies.Length];
                movementRotations=new Quaternion[presentedBodies.Length];
                movementSpawns=new int[presentedBodies.Length];movementNearTarget=new bool[presentedBodies.Length];
            }
            if(observed==directionOwner&&controlDirection.LengthSquared>.000001f)
            {
                float left=float.MaxValue,right=float.MinValue,bottom=float.MaxValue,top=float.MinValue;
                bool alive=false;
                for(int i=observed*16;i<(observed+1)*16;i++)if(presentedBodies[i].Active)
                {
                    V2 p=positions[i];float r=presentedBodies[i].Radius;alive=true;
                    left=Mathf.Min(left,p.X-r);right=Mathf.Max(right,p.X+r);bottom=Mathf.Min(bottom,p.Y-r);top=Mathf.Max(top,p.Y+r);
                }
                if(alive)
                {
                    // The 3D presentation retains its shared physical target.
                    // Ordinary 2D instead reads each body's current velocity.
                    V2 target=threeDimensional?MovementTargetRules.FromBounds(left,right,bottom,top,controlDirection):new V2();
                    float pixelsPerUnit=Mathf.Max(1,Camera.pixelHeight)/Mathf.Max(.001f,2*Camera.orthographicSize);
                    float screenScale=Mathf.Max(1,Camera.pixelHeight)/720f;
                    for(int i=observed*16;i<(observed+1)*16;i++)if(drawnBodies[i])
                    {
                        V2 point=positions[i],toward=target-point;float radius=radii[i],diameter=radius*2*pixelsPerUnit;
                        if(diameter<10*screenScale)continue;
                        V2 axis=StableMovementAxis(i,toward),side;
                        if(threeDimensional)side=new V2(-axis.Y,axis.X);
                        else
                        {
                            // Project both rotated local axes independently: a full
                            // quaternion can shorten or mirror the XY outline.
                            Vector3 up=movementRotations[i]*Vector3.up;side=new V2(up.x,up.y);
                        }
                        // Keep arrow length proportional to the rendered body. The old
                        // 34px ceiling made arrows shrink visually on large balls.
                        float length=Mathf.Max(diameter*.18f,7*screenScale)/pixelsPerUnit;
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
