using UnityEngine;
using UnityEngine.UI;
namespace Ball.Runtime
{
    public sealed class RewardHaloGraphic:MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();float radius=Mathf.Min(rectTransform.rect.width,rectTransform.rect.height)*.5f;
            for(int i=0;i<48;i++) {
                float a=i*Mathf.PI/24,b=(i+1)*Mathf.PI/24;int start=mesh.currentVertCount;
                var c=new Color(1,.82f,.35f,(i%3==0?.15f:.04f)*color.a);
                mesh.AddVert(Vector2.zero,c,Vector2.zero);mesh.AddVert(new Vector2(Mathf.Cos(a),Mathf.Sin(a))*radius,c,Vector2.zero);
                mesh.AddVert(new Vector2(Mathf.Cos(b),Mathf.Sin(b))*radius,c,Vector2.zero);mesh.AddTriangle(start,start+1,start+2);
            }
            for(int i=0;i<64;i++) {
                float a=i*Mathf.PI/32,b=(i+1)*Mathf.PI/32;int start=mesh.currentVertCount;var c=new Color(.9f,.7f,.24f,.32f*color.a);
                mesh.AddVert(new Vector2(Mathf.Cos(a),Mathf.Sin(a))*radius*.63f,c,Vector2.zero);mesh.AddVert(new Vector2(Mathf.Cos(b),Mathf.Sin(b))*radius*.63f,c,Vector2.zero);
                mesh.AddVert(new Vector2(Mathf.Cos(b),Mathf.Sin(b))*radius*.64f,c,Vector2.zero);mesh.AddVert(new Vector2(Mathf.Cos(a),Mathf.Sin(a))*radius*.64f,c,Vector2.zero);
                mesh.AddTriangle(start,start+1,start+2);mesh.AddTriangle(start,start+2,start+3);
            }
        }
    }
}
