using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // A resolution-independent golden bean and star seal, drawn in our UI style.
    public sealed class StarBeanGraphic:MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();float scale=Mathf.Min(rectTransform.rect.width,rectTransform.rect.height)/48f;
            Color Tint(Color c){return new Color(c.r*color.r,c.g*color.g,c.b*color.b,c.a*color.a);}
            void Polygon(Vector2[] points,Color c)
            {
                int first=mesh.currentVertCount;Vector2 center=Vector2.zero;foreach(var p in points)center+=p;center/=points.Length;
                mesh.AddVert(center*scale,Tint(c),Vector2.zero);
                foreach(var p in points)mesh.AddVert(p*scale,Tint(c),Vector2.zero);
                for(int i=0;i<points.Length;i++)mesh.AddTriangle(first,first+1+i,first+1+(i+1)%points.Length);
            }
            void Bean(float size,Vector2 offset,Color c)
            {
                var points=new Vector2[48];
                for(int i=0;i<points.Length;i++){float a=i*Mathf.PI*2/points.Length;
                    points[i]=offset+new Vector2(Mathf.Cos(a)*(1-.13f*Mathf.Sin(a)),Mathf.Sin(a)*.86f)*size;}
                Polygon(points,c);
            }
            Bean(21,new Vector2(0,-2),new Color(.64f,.40f,.10f));
            Bean(19,new Vector2(0,-.7f),new Color(1,.73f,.22f));
            Bean(16.5f,new Vector2(-1,1),new Color(1,.84f,.39f));
            Polygon(new[]{new Vector2(3,16),new Vector2(7,23),new Vector2(20,24),new Vector2(17,17),new Vector2(10,14)},new Color(.34f,.65f,.23f));
            var star=new Vector2[10];
            for(int i=0;i<10;i++){float a=Mathf.PI*.5f+i*Mathf.PI/5;star[i]=new Vector2(Mathf.Cos(a),Mathf.Sin(a))*(i%2==0?10.5f:4.8f)+new Vector2(-1,-1);}
            Polygon(star,new Color(.99f,.98f,.78f));
        }
    }
}
