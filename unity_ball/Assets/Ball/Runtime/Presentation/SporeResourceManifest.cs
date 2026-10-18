using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Ball.Runtime
{
    [Serializable] public sealed class SporeResourcePointer
    {
        public int schemaVersion,total;public long catalogBytes;public string type,catalogVersion,catalogUrl,sha256;
    }
    [Serializable] public sealed class SporeResourcePack
    {public int id;public long bytes;public string file,sha256,url;}
    [Serializable] public sealed class RemoteSporeItem
    {
        public int id,pack,bytes,width,height,rarity,price,target,achievementTarget;
        public string name,resource,sha256,category,metric,task,achievementMetric,achievementTask;
        public bool featured;
    }
    [Serializable] public sealed class SporeResourceManifest
    {
        public int schemaVersion,baseCount,total;public string catalogVersion,baseIdentity;
        public SporeResourcePack[] packs;public RemoteSporeItem[] items;
        public void Validate(SporeResourceManifest baseline)
        {
            if(schemaVersion!=1||baseCount!=71||!Regex.IsMatch(catalogVersion??"",@"^spores-\d{8}-v\d+$")||
                baseIdentity!=baseline.baseIdentity||total<baseline.total||total>20000||items==null||items.Length!=total-71||
                packs==null||packs.Length<1||packs.Length>64)throw new InvalidDataException("resource_manifest");
            long bytes=0;var ids=new HashSet<string>();
            for(int i=0;i<packs.Length;i++) {
                var p=packs[i];
                if(p==null||p.id!=i||!Regex.IsMatch(p.file??"",@"^spores-\d{2}\.zip$")||p.bytes<1||p.bytes>16*1024*1024||
                    !Hash(p.sha256)||p.url!="https://gitcode.com/qq_40677486/balls/releases/download/"+catalogVersion+"/"+p.file)
                    throw new InvalidDataException("resource_pack");
                bytes+=p.bytes;
            }
            if(bytes>512L*1024*1024)throw new InvalidDataException("resource_budget");
            for(int i=0;i<items.Length;i++) {
                var item=items[i];
                if(item==null||item.id!=71+i||item.pack<0||item.pack>=packs.Length||item.bytes<32||item.bytes>512*1024||
                    !Hash(item.sha256)||!Regex.IsMatch(item.resource??"",@"^bz_[A-Za-z0-9_]+$")||!ids.Add(item.resource)||
                    string.IsNullOrEmpty(item.name)||item.name.Length>48||
                    (item.width!=128&&item.width!=256)||(item.height!=128&&item.height!=256))throw new InvalidDataException("resource_item");
                if(i<baseline.items.Length&&(item.resource!=baseline.items[i].resource||item.sha256!=baseline.items[i].sha256))
                    throw new InvalidDataException("resource_identity_changed");
            }
        }
        internal static bool Hash(string s){return Regex.IsMatch(s??"",@"^[a-f0-9]{64}$");}
    }
}
