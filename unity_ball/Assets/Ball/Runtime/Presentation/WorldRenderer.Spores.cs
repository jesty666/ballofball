using Ball.Domain;
using Ball.Network;
using UnityEngine;

namespace Ball.Runtime
{
    public sealed partial class WorldRenderer
    {
        private int FeedSporeSkin(IMatchReadModel scene,int index,int life,int presentedProducer=-1)
        {
            // The interpolated pellet can outlive its authoritative slot after
            // ingestion/reuse. Its producer belongs to that presented life.
            var network=scene as ReplicatedScene;
            if(network!=null&&presentedProducer>=0)
                return SporeAppearance.ForOwner(presentedProducer,network.ControlledSlot);
            if(scene.Pellets[index].LifeGeneration!=life)return 0;
            int owner=-1;var local=scene as MatchSimulation;
            if(network!=null)owner=network.FeedProducerSlots[index-scene.Config.FoodCount];
            else if(local!=null)owner=local.FeedProducerSlots[index-scene.Config.FoodCount];
            return SporeAppearance.ForOwner(owner,network==null?0:network.ControlledSlot);
        }
        private readonly System.Collections.Generic.List<int>[] sporeTriangles={new System.Collections.Generic.List<int>(4096),new System.Collections.Generic.List<int>(4096)};
        private SporeWorldAtlas worldSporeAtlas;
        private Material remoteSporeMaterial;
        private void BeginSporeBatch(){foreach(var list in sporeTriangles)list.Clear();worldSporeAtlas?.Begin();}
        private void DrawSpore(V2 position,float radius,int id)
        {
            id=SporeCatalog.ValidId(id);Rect uv;bool remote=false;
            if(id>=71&&SporeResourceFiles.IsReady(id)) {
                if(worldSporeAtlas==null){worldSporeAtlas=new SporeWorldAtlas();remoteSporeMaterial=new Material(Shader.Find("Ball/Textured"));remoteSporeMaterial.mainTexture=worldSporeAtlas.Texture;
                    sporeMaterials[1]=remoteSporeMaterial;root.transform.Find("SporeBatch").GetComponent<MeshRenderer>().sharedMaterials=sporeMaterials;}
                remote=worldSporeAtlas.Region(id,out uv);if(!remote)uv=SporeCatalog.Items[0].UV;
            }else uv=SporeCatalog.Items[id<71?id:0].UV;
            int first=uvs.Count,start=triangles.Count;SpriteQuad(position,radius,Color.white);
            for(int i=first;i<uvs.Count;i++){var local=uvs[i];uvs[i]=new Vector2(uv.x+local.x*uv.width,uv.y+local.y*uv.height);}
            var indices=sporeTriangles[remote?1:0];for(int i=start;i<triangles.Count;i++)indices.Add(triangles[i]);
            triangles.RemoveRange(start,triangles.Count-start);
        }
        private void CommitSpores()
        {
            worldSporeAtlas?.Commit();sporeMesh.Clear();sporeMesh.SetVertices(vertices);sporeMesh.SetColors(colors);sporeMesh.SetUVs(0,uvs);sporeMesh.subMeshCount=2;
            for(int i=0;i<2;i++)sporeMesh.SetTriangles(sporeTriangles[i],i,false);sporeMesh.RecalculateBounds();
        }
    }
}
