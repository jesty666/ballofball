using System;
using UnityEngine;

namespace Ball.Runtime
{
    public static class SporeCatalog
    {
        // Existing remote ID 6152 is reserved for the rank reward. Keep the
        // image bundled so the reward is usable without downloading a pack.
        public const int KingMatchaMooseId=6152;
        [Serializable] public sealed class Item
        {
            public int id,target,rarity,price; public string name,resource,metric,task,category;
            public float u,v,width,height;
            public Rect UV { get { return new Rect(u,v,width,height); } }
        }
        [Serializable] private sealed class Data { public Item[] items; }
        public static Item[] Items {get;private set;}
        public static readonly SporeResourceManifest BundledManifest;
        public static SporeResourceManifest Manifest {get;private set;}
        public static readonly Texture2D Atlas;
        private static readonly Sprite[] sprites;
        private static Item[] builtin;
        static SporeCatalog()
        {
            var json=Resources.Load<TextAsset>("Art/Spores/catalog");
            if(json==null)throw new InvalidOperationException("Spore catalog missing");
            Items=JsonUtility.FromJson<Data>(json.text).items;Atlas=Resources.Load<Texture2D>("Art/Spores/atlas");
            if(Items==null||Items.Length<48||Items.Length!=71||Atlas==null)throw new InvalidOperationException("Spore assets incomplete");
            sprites=new Sprite[Items.Length];builtin=Items;
            for(int i=0;i<Items.Length;i++)if(Items[i].id!=i)throw new InvalidOperationException("Unstable spore identity");
            var remote=Resources.Load<TextAsset>("Art/Spores/remote-catalog");
            BundledManifest=JsonUtility.FromJson<SporeResourceManifest>(remote.text);BundledManifest.Validate(BundledManifest);
            ApplyRemote(BundledManifest);
        }
        public static void ApplyRemote(SporeResourceManifest manifest)
        {
            manifest.Validate(BundledManifest);Manifest=manifest;var items=new Item[manifest.total];Array.Copy(builtin,items,builtin.Length);
            foreach(var s in manifest.items)items[s.id]=new Item {id=s.id,name=s.name,resource=s.resource,category=s.category,rarity=s.rarity,price=s.price,
                metric=s.metric,target=s.target,task=s.task,width=1,height=1};
            Items=items;
        }
        public static bool ResourceReady(int id){return id==KingMatchaMooseId||id>=0&&id<71||id>=71&&id<Items.Length&&SporeResourceFiles.IsReady(id);}
        public static int ValidId(int id) {return id>=0&&id<Items.Length?id:0;}
        public static Sprite Icon(int id)
        {
            id=ValidId(id);
            if(id==KingMatchaMooseId)return SporeRemoteImages.BundledKingMatcha;
            if(id>=71)return SporeRemoteImages.Icon(id)??Icon(0);if(sprites[id]!=null)return sprites[id];
            var r=Items[id].UV;
            return sprites[id]=Sprite.Create(Atlas,new Rect(r.x*Atlas.width,r.y*Atlas.height,r.width*Atlas.width,r.height*Atlas.height),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect);
        }
    }
    public static class SporeAppearance
    {
        private static readonly int[] slots=new int[64];
        public static int EquippedId {get;private set;}
        static SporeAppearance(){ResetRoom();}
        public static void SetEquipped(int id){EquippedId=SporeCatalog.ValidId(id);}
        public static void ResetRoom(){for(int i=0;i<slots.Length;i++)slots[i]=-1;}
        public static void SetRoom(SporeSlotDto[] values)
        {
            ResetRoom();if(values==null)return;
            foreach(var value in values)if(value!=null&&value.slot>=0&&value.slot<slots.Length)slots[value.slot]=SporeCatalog.ValidId(value.id);
        }
        public static int ForOwner(int owner,int controlled)
        {return owner<0?0:owner<slots.Length&&slots[owner]>=0?slots[owner]:owner==controlled?EquippedId:owner%5;}
    }
}
