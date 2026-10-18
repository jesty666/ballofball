using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed class MatchMicrophoneGraphic:MaskableGraphic
    {
        private float progress;
        public float Progress{get{return progress;}set{if(Mathf.Abs(value-progress)>.005f){progress=value;SetVerticesDirty();}}}
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();Rect(mesh,-5,2,10,9);Disk(mesh,new Vector2(0,11),5);Disk(mesh,new Vector2(0,2),5);
            Arc(mesh,9,180,360,2);Rect(mesh,-10,2,2,5);Rect(mesh,8,2,2,5);
            Rect(mesh,-1,-12,2,5);Rect(mesh,-6,-14,12,2);
            if(progress>0)Arc(mesh,22,90,90+360*Mathf.Clamp01(progress),2.5f,0);
        }
        private void Disk(VertexHelper mesh,Vector2 center,float radius)
        {
            for(int i=0;i<20;i++){float a=i*Mathf.PI/10,b=(i+1)*Mathf.PI/10;
                Quad(mesh,center,center+new Vector2(Mathf.Cos(a),Mathf.Sin(a))*radius,center+new Vector2(Mathf.Cos(b),Mathf.Sin(b))*radius,center);}
        }
        private void Arc(VertexHelper mesh,float radius,float first,float last,float thickness,float y=2)
        {
            int steps=Mathf.Max(1,Mathf.CeilToInt((last-first)/8));
            for(int i=0;i<steps;i++)
            {
                float a=Mathf.Lerp(first,last,i/(float)steps)*Mathf.Deg2Rad,b=Mathf.Lerp(first,last,(i+1)/(float)steps)*Mathf.Deg2Rad;
                var x=new Vector2(Mathf.Cos(a),Mathf.Sin(a));var z=new Vector2(Mathf.Cos(b),Mathf.Sin(b));var offset=new Vector2(0,y);
                Quad(mesh,offset+x*(radius-thickness/2),offset+x*(radius+thickness/2),offset+z*(radius+thickness/2),offset+z*(radius-thickness/2));
            }
        }
        private void Rect(VertexHelper mesh,float x,float y,float w,float h){Quad(mesh,new Vector2(x,y),new Vector2(x+w,y),new Vector2(x+w,y+h),new Vector2(x,y+h));}
        private void Quad(VertexHelper mesh,Vector2 a,Vector2 b,Vector2 c,Vector2 d)
        {
            int first=mesh.currentVertCount;mesh.AddVert(a,color,Vector2.zero);mesh.AddVert(b,color,Vector2.zero);mesh.AddVert(c,color,Vector2.zero);mesh.AddVert(d,color,Vector2.zero);
            mesh.AddTriangle(first,first+1,first+2);mesh.AddTriangle(first,first+2,first+3);
        }
    }
}
