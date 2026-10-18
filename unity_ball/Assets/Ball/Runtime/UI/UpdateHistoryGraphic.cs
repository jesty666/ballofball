using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed class UpdateHistoryGraphic:MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();float scale=Mathf.Min(rectTransform.rect.width,rectTransform.rect.height)/40f;
            void Line(float ax,float ay,float bx,float by)
            {
                var a=new Vector2(ax,ay)*scale;var b=new Vector2(bx,by)*scale;
                var d=b-a;var n=new Vector2(-d.y,d.x).normalized*1.15f*scale;int at=mesh.currentVertCount;
                mesh.AddVert(a-n,color,Vector2.zero);mesh.AddVert(a+n,color,Vector2.zero);mesh.AddVert(b+n,color,Vector2.zero);mesh.AddVert(b-n,color,Vector2.zero);
                mesh.AddTriangle(at,at+1,at+2);mesh.AddTriangle(at,at+2,at+3);
            }
            Line(-13,-16,-13,16);Line(-13,16,5,16);Line(5,16,13,8);Line(13,8,13,-16);Line(13,-16,-13,-16);
            Line(5,16,5,8);Line(5,8,13,8);
            Line(-7,7,-4,7);Line(0,7,2,7);Line(-7,0,7,0);Line(-7,-7,7,-7);
        }
    }
}
