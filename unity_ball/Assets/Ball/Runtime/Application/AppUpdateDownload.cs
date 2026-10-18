using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace Ball.Runtime
{
    internal static class AppUpdateDownload
    {
        internal static async Task<bool> Matches(string file,AppUpdateManifest manifest,CancellationToken cancellation)
        {
            return await Task.Run(()=> {
                cancellation.ThrowIfCancellationRequested();
                if(!File.Exists(file)||new FileInfo(file).Length!=manifest.apkSize)return false;
                using(var source=File.OpenRead(file))using(var hash=SHA256.Create())
                {
                    byte[] buffer=new byte[65536];int count;
                    while((count=source.Read(buffer,0,buffer.Length))>0)
                    {cancellation.ThrowIfCancellationRequested();hash.TransformBlock(buffer,0,count,buffer,0);}
                    hash.TransformFinalBlock(Array.Empty<byte>(),0,0);
                    return BitConverter.ToString(hash.Hash).Replace("-","").Equals(manifest.sha256,StringComparison.OrdinalIgnoreCase);
                }
            },cancellation);
        }

        internal static async Task<string> Fetch(AppUpdateManifest manifest,string directory,Action<long> progress,
            CancellationToken cancellation,bool allowLoopback=false)
        {
            manifest.Validate(allowLoopback);Directory.CreateDirectory(directory);
            string file=Path.Combine(directory,"ball-update-"+manifest.versionCode+".apk"),partial=file+".part";
            if(await Matches(file,manifest,cancellation)){progress?.Invoke(manifest.apkSize);return file;}
            foreach(string old in Directory.GetFiles(directory,"ball-update-*"))File.Delete(old);
            string url=manifest.apkUrl;
            try
            {
                for(int redirect=0;redirect<=5;redirect++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if(File.Exists(partial))File.Delete(partial);
                    using(var request=new UnityWebRequest(url,UnityWebRequest.kHttpVerbGET))
                    {
                        request.downloadHandler=new DownloadHandlerFile(partial){removeFileOnAbort=true};
                        request.timeout=600;request.redirectLimit=0;
                        request.SendWebRequest();
                        try
                        {
                            while(!request.isDone)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                if(request.downloadedBytes>(ulong)manifest.apkSize)throw new IOException("update_oversize");
                                progress?.Invoke((long)request.downloadedBytes);await Task.Delay(80,cancellation);
                            }
                            cancellation.ThrowIfCancellationRequested();
                            if(request.responseCode==301||request.responseCode==302||request.responseCode==303||request.responseCode==307||request.responseCode==308)
                            {
                                if(redirect==5||!Uri.TryCreate(new Uri(url),request.GetResponseHeader("Location"),out var next)||
                                    next.UserInfo!=""||next.Fragment!=""||
                                    !(next.Scheme=="https"||allowLoopback&&next.Scheme=="http"&&next.Host=="127.0.0.1"))
                                    throw new IOException("update_redirect");
                                url=next.AbsoluteUri;continue;
                            }
                            if(request.result!=UnityWebRequest.Result.Success||request.responseCode!=200)throw new IOException("update_network");
                        }
                        finally{if(!request.isDone)request.Abort();}
                    }
                    progress?.Invoke(new FileInfo(partial).Length);
                    if(!await Matches(partial,manifest,cancellation))throw new IOException("update_integrity");
                    File.Move(partial,file);return file;
                }
                throw new IOException("update_redirect");
            }
            finally{if(File.Exists(partial))File.Delete(partial);}
        }
    }
}
