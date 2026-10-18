using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Ball.Runtime
{
    public sealed class SporeAssetProgress
    {public string message,detail;public long done,total;public bool known;}
    internal static class SporeResourceFiles
    {
        internal const string PointerUrl="https://api.gitcode.com/api/v5/repos/qq_40677486/balls/raw/updates/spores.json?ref=main";
        private static string root;
        private static readonly HashSet<string> ready=new HashSet<string>();
        private static readonly HashSet<int> checkedImages=new HashSet<int>();
        internal static void Configure(string directory){root=directory;Directory.CreateDirectory(root);ready.Clear();checkedImages.Clear();}
        internal static bool IsReady(int id)
        {
            var m=SporeCatalog.Manifest;
            return root!=null&&id>=71&&id<m.total&&ready.Contains(m.packs[m.items[id-71].pack].sha256);
        }
        internal static void Invalidate(int id)
        {
            var m=SporeCatalog.Manifest;if(id<71||id>=m.total)return;var pack=m.packs[m.items[id-71].pack];ready.Remove(pack.sha256);
            foreach(var item in m.items)if(item.pack==pack.id)checkedImages.Remove(item.id);
            // A failed lazy read must survive process restarts and trigger repair.
            try{File.Delete(Path.Combine(DirectoryFor(pack),"complete"));}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        private static string DirectoryFor(SporeResourcePack p){return Path.Combine(root,"pack-"+p.sha256);}
        internal static string ImagePath(int id)
        {var m=SporeCatalog.Manifest;return Path.Combine(DirectoryFor(m.packs[m.items[id-71].pack]),id+".png");}
        internal static byte[] ReadImage(int id)
        {
            if(!IsReady(id))throw new IOException("resource_not_ready");
            try {
                var item=SporeCatalog.Manifest.items[id-71];var path=ImagePath(id);
                if(new FileInfo(path).Length!=item.bytes)throw new IOException("resource_image_size");
                var bytes=File.ReadAllBytes(path);
                if(!checkedImages.Contains(id)){if(Hash(bytes)!=item.sha256)throw new IOException("resource_image_integrity");checkedImages.Add(id);}
                return bytes;
            }catch{Invalidate(id);throw;}
        }
        internal static string Hash(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        private static bool Matches(string file,long bytes,string sha,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();if(!File.Exists(file)||new FileInfo(file).Length!=bytes)return false;
            using(var stream=File.OpenRead(file))using(var hash=SHA256.Create()) {
                byte[] buffer=new byte[65536];int count;
                while((count=stream.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();hash.TransformBlock(buffer,0,count,buffer,0);}
                hash.TransformFinalBlock(Array.Empty<byte>(),0,0);
                return BitConverter.ToString(hash.Hash).Replace("-","").Equals(sha,StringComparison.OrdinalIgnoreCase);
            }
        }
        private static void Report(IProgress<SporeAssetProgress> progress,string message,long done,long total,string detail="")
        {progress?.Report(new SporeAssetProgress {message=message,detail=detail,done=done,total=total,known=total>0});}
        private static bool Installed(SporeResourcePack p,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();string folder=DirectoryFor(p),marker=Path.Combine(folder,"complete");
            try{return Directory.Exists(folder)&&File.Exists(marker)&&new FileInfo(marker).Length==64&&File.ReadAllText(marker)==p.sha256;}
            catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
        }
        internal static bool VerifyPack(SporeResourceManifest m,SporeResourcePack p,CancellationToken token,Action<int> checkedItem=null)
        {
            string folder=DirectoryFor(p),marker=Path.Combine(folder,"complete");
            if(!File.Exists(marker)||File.ReadAllText(marker)!=p.sha256)return false;
            int n=0;
            foreach(var item in m.items)if(item.pack==p.id){
                if(!Matches(Path.Combine(folder,item.id+".png"),item.bytes,item.sha256,token))return false;
                if((++n)%24==0)checkedItem?.Invoke(n);
            }
            return true;
        }
        internal static void Install(SporeResourceManifest m,SporeResourcePack p,string archive,CancellationToken token,Action<int,int> progress=null)
        {
            string staging=Path.Combine(root,".install-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(staging);
            var expected=m.items.Where(s=>s.pack==p.id).ToDictionary(s=>s.id+".png");
            try {
                if(!Matches(archive,p.bytes,p.sha256,token))throw new IOException("resource_pack_integrity");
                using(var file=File.OpenRead(archive))using(var zip=new ZipArchive(file,ZipArchiveMode.Read,false)) {
                    if(zip.Entries.Count!=expected.Count)throw new IOException("resource_entry_count");
                    var seen=new HashSet<string>();int count=0;
                    foreach(var entry in zip.Entries) {
                        token.ThrowIfCancellationRequested();
                        if(!expected.TryGetValue(entry.FullName,out var item)||!seen.Add(entry.FullName)||entry.Length!=item.bytes||
                            entry.FullName!=Path.GetFileName(entry.FullName))throw new IOException("resource_entry_path");
                        var bytes=new byte[item.bytes];using(var stream=entry.Open()) {
                            int offset=0,n;while(offset<bytes.Length&&(n=stream.Read(bytes,offset,Math.Min(65536,bytes.Length-offset)))>0){token.ThrowIfCancellationRequested();offset+=n;}
                            if(offset!=bytes.Length||stream.ReadByte()!=-1)throw new IOException("resource_entry_length");
                        }
                        if(Hash(bytes)!=item.sha256||bytes.Length<24||bytes[0]!=137||bytes[1]!=80||bytes[2]!=78||bytes[3]!=71||
                            BigEndian(bytes,16)!=item.width||BigEndian(bytes,20)!=item.height)throw new IOException("resource_image_integrity");
                        File.WriteAllBytes(Path.Combine(staging,entry.FullName),bytes);
                        if((++count)%16==0)progress?.Invoke(count,expected.Count);
                    }
                }
                token.ThrowIfCancellationRequested();File.WriteAllText(Path.Combine(staging,"complete"),p.sha256);
                string destination=DirectoryFor(p),retired=null;
                if(Directory.Exists(destination)){retired=Path.Combine(root,".retired-"+Guid.NewGuid().ToString("N"));Directory.Move(destination,retired);}
                try{Directory.Move(staging,destination);}catch{if(retired!=null&&!Directory.Exists(destination))Directory.Move(retired,destination);throw;}
                if(retired!=null)Directory.Delete(retired,true);
            }finally{if(Directory.Exists(staging))Directory.Delete(staging,true);}
        }
        private static int BigEndian(byte[] b,int i){return (b[i]<<24)|(b[i+1]<<16)|(b[i+2]<<8)|b[i+3];}
        private static async Task<byte[]> Json(string url,int maximum,CancellationToken token,int timeout=6)
        {
            for(int redirect=0;redirect<=5;redirect++)using(var request=UnityWebRequest.Get(url)) {
                request.timeout=timeout;request.redirectLimit=0;request.SendWebRequest();
                try {
                    while(!request.isDone){token.ThrowIfCancellationRequested();if(request.downloadedBytes>(ulong)maximum)throw new IOException("resource_json_size");await Task.Delay(50,token);}
                    token.ThrowIfCancellationRequested();
                    if(request.responseCode>=300&&request.responseCode<=308) {
                        if(redirect==5||!Uri.TryCreate(new Uri(url),request.GetResponseHeader("Location"),out var next)||next.Scheme!="https"||next.UserInfo!=""||next.Fragment!="")throw new IOException("resource_redirect");
                        url=next.AbsoluteUri;continue;
                    }
                    if(request.result!=UnityWebRequest.Result.Success||request.responseCode!=200)throw new IOException("resource_manifest_network");
                    if(request.downloadHandler.data.Length>maximum)throw new IOException("resource_json_size");return request.downloadHandler.data;
                }finally{if(!request.isDone)request.Abort();}
            }
            throw new IOException("resource_redirect");
        }
        private static bool Newer(string a,string b)
        {
            var aa=a.Split('-');var bb=b.Split('-');int date=string.CompareOrdinal(aa[1],bb[1]);
            return date>0||date==0&&int.Parse(aa[2].Substring(1))>int.Parse(bb[2].Substring(1));
        }
        private static SporeResourceManifest LocalDescriptor()
        {
            var current=SporeCatalog.BundledManifest;string cached=Path.Combine(root,"catalog.json");
            try {if(File.Exists(cached)){var m=JsonUtility.FromJson<SporeResourceManifest>(File.ReadAllText(cached));m.Validate(current);if(Newer(m.catalogVersion,current.catalogVersion))current=m;}}
            catch(Exception){/* A broken descriptor never replaces the bundled known-good identities. */}
            return current;
        }
        internal static async Task<SporeResourceManifest> Descriptor(CancellationToken token)
        {
            var current=LocalDescriptor();string cached=Path.Combine(root,"catalog.json");
            try {
                var bytes=await Json(PointerUrl,8192,token);
                var p=JsonUtility.FromJson<SporeResourcePointer>(System.Text.Encoding.UTF8.GetString(bytes));
                if(p.schemaVersion!=1||p.type!="spore-resources"||!SporeResourceManifest.Hash(p.sha256)||p.catalogBytes<1||p.catalogBytes>8*1048576||
                    !System.Text.RegularExpressions.Regex.IsMatch(p.catalogVersion??"",@"^spores-\d{8}-v\d+$")||
                    p.catalogUrl!="https://gitcode.com/qq_40677486/balls/releases/download/"+p.catalogVersion+"/spores.json")throw new IOException("resource_pointer");
                if(Newer(p.catalogVersion,current.catalogVersion)) {
                    bytes=await Json(p.catalogUrl,(int)p.catalogBytes,token,30);
                    if(bytes.Length!=p.catalogBytes||Hash(bytes)!=p.sha256)throw new IOException("resource_catalog_integrity");
                    var next=JsonUtility.FromJson<SporeResourceManifest>(System.Text.Encoding.UTF8.GetString(bytes));next.Validate(current);
                    if(next.catalogVersion!=p.catalogVersion||next.total!=p.total)throw new IOException("resource_catalog_identity");current=next;
                    string part=cached+".part";File.WriteAllBytes(part,bytes);if(File.Exists(cached))File.Delete(cached);File.Move(part,cached);
                }
            }catch(OperationCanceledException){throw;}catch(Exception){/* Complete local resources can start offline. */}
            return current;
        }
        private static async Task Download(SporeResourcePack pack,string file,Action<long> progress,CancellationToken token)
        {
            if(await Task.Run(()=>Matches(file,pack.bytes,pack.sha256,token),token)){progress(pack.bytes);return;}
            if(File.Exists(file))File.Delete(file);string partial=file+".part",url=pack.url;
            try {
                for(int redirect=0;redirect<=5;redirect++) {
                    if(File.Exists(partial))File.Delete(partial);
                    using(var request=new UnityWebRequest(url,UnityWebRequest.kHttpVerbGET)) {
                        request.downloadHandler=new DownloadHandlerFile(partial){removeFileOnAbort=true};request.timeout=600;request.redirectLimit=0;request.SendWebRequest();
                        try {
                            while(!request.isDone){token.ThrowIfCancellationRequested();if(request.downloadedBytes>(ulong)pack.bytes)throw new IOException("resource_oversize");progress((long)request.downloadedBytes);await Task.Delay(80,token);}
                            token.ThrowIfCancellationRequested();
                            if(request.responseCode>=300&&request.responseCode<=308) {
                                if(redirect==5||!Uri.TryCreate(new Uri(url),request.GetResponseHeader("Location"),out var next)||next.Scheme!="https"||next.UserInfo!=""||next.Fragment!="")throw new IOException("resource_redirect");
                                url=next.AbsoluteUri;continue;
                            }
                            if(request.result!=UnityWebRequest.Result.Success||request.responseCode!=200)throw new IOException("resource_network");
                        }finally{if(!request.isDone)request.Abort();}
                    }
                    if(!await Task.Run(()=>Matches(partial,pack.bytes,pack.sha256,token),token))throw new IOException("resource_integrity");
                    File.Move(partial,file);progress(pack.bytes);return;
                }
                throw new IOException("resource_redirect");
            }finally{if(File.Exists(partial))File.Delete(partial);}
        }
        internal static async Task Prepare(IProgress<SporeAssetProgress> progress,CancellationToken token,bool fullVerification=false)
        {
            Report(progress,"检查孢子资源",0,0,"已下载资源会保存在本机");
            // The complete marker was committed only after archive + per-image SHA
            // verification. Reuse existing v1 markers, without a migration sweep.
            var local=LocalDescriptor();
            if(!fullVerification&&await Task.Run(()=>local.packs.All(p=>Installed(p,token)),token)) {
                token.ThrowIfCancellationRequested();SporeCatalog.ApplyRemote(local);foreach(var pack in local.packs)ready.Add(pack.sha256);
                long bytes=local.packs.Sum(p=>p.bytes);Report(progress,"资源准备完成",bytes,bytes,"本地收藏已就绪");return;
            }
            var descriptor=await Descriptor(token);SporeCatalog.ApplyRemote(descriptor);
            var missing=new List<SporeResourcePack>();long total=descriptor.packs.Sum(p=>p.bytes),verified=0;int checkedCount=0;
            foreach(var pack in descriptor.packs) {
                int start=checkedCount;bool valid=await Task.Run(()=>fullVerification?
                    VerifyPack(descriptor,pack,token,n=>Report(progress,"校验本地孢子",start+n,descriptor.items.Length)):Installed(pack,token),token);
                checkedCount+=descriptor.items.Count(i=>i.pack==pack.id);
                if(valid){ready.Add(pack.sha256);verified+=pack.bytes;}else{ready.Remove(pack.sha256);missing.Add(pack);}
                if(fullVerification)Report(progress,"校验本地孢子",checkedCount,descriptor.items.Length);
            }
            foreach(var pack in missing) {
                long before=verified;string archive=Path.Combine(root,pack.sha256+".zip");
                await Download(pack,archive,bytes=>Report(progress,"下载孢子资源",before+bytes,total,
                    ((before+bytes)/1048576f).ToString("F1")+" / "+(total/1048576f).ToString("F1")+" MB · "+(pack.id+1)+" / "+descriptor.packs.Length+" 包"),token);
                await Task.Run(()=>Install(descriptor,pack,archive,token,(n,count)=>Report(progress,"整理孢子收藏",n,count,"正在校验并安装第 "+(pack.id+1)+" 包")),token);
                ready.Add(pack.sha256);verified+=pack.bytes;File.Delete(archive);
            }
            Report(progress,"资源准备完成",total,total,descriptor.total+" 款孢子已就绪");
        }
    }
}
