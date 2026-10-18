using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Points right in local space; only this graphic rotates, never its label.
    public sealed class TeamDirectionGraphic : MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            mesh.AddVert(new Vector2(15,0),color,Vector2.zero);
            mesh.AddVert(new Vector2(-11,11),color,Vector2.zero);
            mesh.AddVert(new Vector2(-6,0),color,Vector2.zero);
            mesh.AddVert(new Vector2(-11,-11),color,Vector2.zero);
            mesh.AddTriangle(0,1,2);mesh.AddTriangle(0,2,3);
        }
    }
}
