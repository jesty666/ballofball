using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed class TelevisionGraphic:MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();float scale=Mathf.Min(rectTransform.rect.width,rectTransform.rect.height)/40f;
            void Line(float ax,float ay,float bx,float by,float width=2.4f)
            {
                var a=new Vector2(ax,ay)*scale;var b=new Vector2(bx,by)*scale;
                var delta=b-a;var n=new Vector2(-delta.y,delta.x).normalized*width*scale*.5f;
                int i=mesh.currentVertCount;
                mesh.AddVert(a-n,color,Vector2.zero);mesh.AddVert(a+n,color,Vector2.zero);
                mesh.AddVert(b+n,color,Vector2.zero);mesh.AddVert(b-n,color,Vector2.zero);
                mesh.AddTriangle(i,i+1,i+2);mesh.AddTriangle(i,i+2,i+3);
            }
            Line(-16,-10,-16,11);Line(-16,11,16,11);Line(16,11,16,-10);Line(16,-10,-16,-10);
            Line(-7,18,0,11);Line(0,11,7,18);Line(-6,-15,6,-15);Line(0,-10,0,-15);
            Line(-11,-5,-11,6,1.6f);Line(-11,6,8,6,1.6f);Line(8,6,8,-5,1.6f);Line(8,-5,-11,-5,1.6f);
            Line(12,4,12,2);Line(12,-2,12,-4);
        }
    }
}
