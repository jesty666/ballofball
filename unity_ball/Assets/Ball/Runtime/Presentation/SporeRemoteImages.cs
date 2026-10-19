using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Ball.Runtime
{
    internal static class SporeRemoteImages
    {
        private static Sprite bundledKingMatcha;
        internal static Sprite BundledKingMatcha
        {
            get
            {
                if(bundledKingMatcha!=null)return bundledKingMatcha;
                var source=Resources.Load<Texture2D>("Art/Spores/spore_matcha_moose");
                if(source==null)return null;
                // This bundled source is a neutral lighting plate. Rebuild its
                // matcha body colour once, retaining the bright speculars and
                // alpha. UI sprites and the world atlas share this same result.
                var pixels=source.GetPixels32();
                for(int i=0;i<pixels.Length;i++)
                {
                    Color original=pixels[i];
                    float light=original.r*.2126f+original.g*.7152f+original.b*.0722f;
                    float highlight=Mathf.Pow(Mathf.Clamp01((light-.72f)/.28f),4)*.95f;
                    Color matcha=new Color(original.r*.62f,original.g*.83f,original.b*.04f,original.a);
                    pixels[i]=Color.Lerp(matcha,original,highlight);
                }
                var texture=new Texture2D(source.width,source.height,TextureFormat.RGBA32,false);
                texture.name="KingMatchaSpore";texture.wrapMode=TextureWrapMode.Clamp;texture.filterMode=FilterMode.Bilinear;
                texture.SetPixels32(pixels);texture.Apply(false,false);
                bundledKingMatcha=Sprite.Create(texture,new Rect(0,0,texture.width,texture.height),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect);
                return bundledKingMatcha;
            }
        }
        private sealed class Entry {public Texture2D texture;public Sprite sprite;public long stamp;}
        private static readonly Dictionary<int,Entry> icons=new Dictionary<int,Entry>();
        private static long clock;
        internal static Sprite Icon(int id)
        {
            if(!SporeResourceFiles.IsReady(id))return null;
            if(icons.TryGetValue(id,out var hit)){hit.stamp=++clock;return hit.sprite;}
            Texture2D texture=null;
            try {
                texture=new Texture2D(2,2,TextureFormat.RGBA32,false);texture.name="RemoteSpore"+id;
                if(!texture.LoadImage(SporeResourceFiles.ReadImage(id),true))throw new IOException("spore_image");
                texture.wrapMode=TextureWrapMode.Clamp;texture.filterMode=FilterMode.Bilinear;
                var sprite=Sprite.Create(texture,new Rect(0,0,texture.width,texture.height),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect);
                if(icons.Count>=64){int oldest=-1;long stamp=long.MaxValue;foreach(var p in icons)if(p.Value.stamp<stamp){oldest=p.Key;stamp=p.Value.stamp;}
                    var old=icons[oldest];UnityEngine.Object.Destroy(old.sprite);UnityEngine.Object.Destroy(old.texture);icons.Remove(oldest);}
                icons[id]=new Entry {texture=texture,sprite=sprite,stamp=++clock};return sprite;
            }catch(Exception){SporeResourceFiles.Invalidate(id);if(texture!=null)UnityEngine.Object.Destroy(texture);return null;}
        }
    }

    // Only visible world skins occupy this 4 MiB atlas, never all 6,000+ images.
    // Entries used in the current frame are pinned until the mesh commits.
    internal sealed class SporeWorldAtlas:IDisposable
    {
        internal readonly Texture2D Texture=new Texture2D(1024,1024,TextureFormat.RGBA32,false);
        private readonly int[] keys=new int[64];private readonly long[] stamps=new long[64];private readonly bool[] pinned=new bool[64];
        private long clock;private bool dirty;
        internal SporeWorldAtlas(){for(int i=0;i<64;i++)keys[i]=-1;Texture.name="VisibleSporeAtlas";Texture.wrapMode=TextureWrapMode.Clamp;Texture.filterMode=FilterMode.Bilinear;}
        internal void Begin(){Array.Clear(pinned,0,pinned.Length);}
        internal bool Region(int id,out Rect uv)
        {
            uv=default;if(id!=SporeCatalog.KingMatchaMooseId&&!SporeResourceFiles.IsReady(id))return false;
            int slot=Array.IndexOf(keys,id);
            if(slot<0) {
                long oldest=long.MaxValue;
                for(int i=0;i<64;i++)if(!pinned[i]&&(keys[i]<0||stamps[i]<oldest)){slot=i;oldest=stamps[i];if(keys[i]<0)break;}
                if(slot<0)return false;
                Texture2D image=null;
                try {
                    if(id==SporeCatalog.KingMatchaMooseId)image=SporeRemoteImages.BundledKingMatcha.texture;
                    else {
                        image=new Texture2D(2,2,TextureFormat.RGBA32,false);
                        if(!image.LoadImage(SporeResourceFiles.ReadImage(id),false))throw new IOException("spore_image");
                    }
                    var source=image.GetPixels32();var pixels=new Color32[128*128];int w=image.width,h=image.height;
                    for(int y=0;y<128;y++)for(int x=0;x<128;x++)pixels[y*128+x]=source[(y*h/128)*w+x*w/128];
                    Texture.SetPixels32(slot%8*128,slot/8*128,128,128,pixels);dirty=true;keys[slot]=id;
                }catch(Exception){SporeResourceFiles.Invalidate(id);return false;}finally{if(image!=null&&id!=SporeCatalog.KingMatchaMooseId)UnityEngine.Object.Destroy(image);}
            }
            stamps[slot]=++clock;pinned[slot]=true;
            uv=new Rect((slot%8*128+.5f)/1024,(slot/8*128+.5f)/1024,127f/1024,127f/1024);return true;
        }
        internal void Commit(){if(dirty){Texture.Apply(false,false);dirty=false;}}
        public void Dispose(){UnityEngine.Object.Destroy(Texture);}
    }
}
