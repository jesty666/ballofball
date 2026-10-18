using Ball.Domain;
using UnityEngine;

namespace Ball.Runtime
{
    public sealed partial class WorldRenderer
    {
        private readonly Mesh protectionMesh;
        public int VisibleProtectedBodies { get; private set; }

        private void RenderSpawnProtection(IMatchReadModel simulation,int bodyCount,Vector3 view,float halfX,float halfY)
        {
            Clear();VisibleProtectedBodies=0;
            var protection=simulation as ISpawnProtectionReadModel;
            if(protection!=null)
                for(int n=0;n<bodyCount;n++)
                {
                    int i=order[n];Body body=presentedBodies[i];V2 p=positions[i];float r=radii[i];
                    if(Mathf.Abs(p.X-view.x)>halfX+r||Mathf.Abs(p.Y-view.y)>halfY+r) continue;
                    if(presentedSpawnVersions[i]!=simulation.SpawnVersions[body.Owner]) continue;
                    float remaining=protection.SpawnProtectionRemaining(body.Owner);
                    if(remaining<=0) continue;
                    float fade=Mathf.Clamp01(remaining/.35f),pulse=.78f+.16f*Mathf.Sin(Time.unscaledTime*6f);
                    drawZ=bodyDepths[i]-.002f;
                    ProtectionRing(p,r*1.035f,r*(1.075f+.012f*Mathf.Sin(Time.unscaledTime*4f)),
                        new Color(.55f,.95f,1f,pulse*fade));
                    ProtectionRing(p,r*1.12f,r*1.137f,new Color(.72f,.98f,1f,.28f*fade));
                    VisibleProtectedBodies++;
                }
            Commit(protectionMesh);
        }
        private void ProtectionRing(V2 p,float inner,float outer,Color color)
        {
            int start=vertices.Count;
            for(int i=0;i<=64;i++)
            {
                Vector2 unit=circle[i*2];
                vertices.Add(new Vector3(p.X+unit.x*inner,p.Y+unit.y*inner,drawZ));
                vertices.Add(new Vector3(p.X+unit.x*outer,p.Y+unit.y*outer,drawZ));
                colors.Add(color);colors.Add(color);uvs.Add(Vector2.zero);uvs.Add(Vector2.zero);
                if(i==64) continue;
                int v=start+i*2;
                triangles.Add(v);triangles.Add(v+1);triangles.Add(v+3);
                triangles.Add(v);triangles.Add(v+3);triangles.Add(v+2);
            }
        }
    }
}
