using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed class WifiSignalGraphic : MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            for(int ring=0;ring<3;ring++)
            {
                float radius=9+ring*10;
                for(int segment=0;segment<20;segment++)
                {
                    float a=(48+84*segment/20f)*Mathf.Deg2Rad, b=(48+84*(segment+1)/20f)*Mathf.Deg2Rad;
                    Quad(mesh,new Vector2(Mathf.Cos(a)*(radius-2),Mathf.Sin(a)*(radius-2)-15),
                        new Vector2(Mathf.Cos(a)*(radius+2),Mathf.Sin(a)*(radius+2)-15),
                        new Vector2(Mathf.Cos(b)*(radius+2),Mathf.Sin(b)*(radius+2)-15),
                        new Vector2(Mathf.Cos(b)*(radius-2),Mathf.Sin(b)*(radius-2)-15));
                }
            }
            Quad(mesh,new Vector2(-2,-17),new Vector2(-2,-13),new Vector2(2,-13),new Vector2(2,-17));
        }
        private void Quad(VertexHelper mesh,Vector2 a,Vector2 b,Vector2 c,Vector2 d)
        {
            int first=mesh.currentVertCount;
            mesh.AddVert(a,color,Vector2.zero); mesh.AddVert(b,color,Vector2.zero);
            mesh.AddVert(c,color,Vector2.zero); mesh.AddVert(d,color,Vector2.zero);
            mesh.AddTriangle(first,first+1,first+2); mesh.AddTriangle(first,first+2,first+3);
        }
    }
}
