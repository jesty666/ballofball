import { createServer } from 'node:http';
import { createHash } from 'node:crypto';
import { spawn } from 'node:child_process';
import { mkdirSync,openSync,writeFileSync } from 'node:fs';
import { resolve,join } from 'node:path';
const root=resolve(import.meta.dirname,'..'),folder=resolve(process.argv[2]||join(root,'work/gitcode-update-20261017/visual'));
mkdirSync(folder,{recursive:true});
const bytes=Buffer.alloc(1024*1024,43),sha256=createHash('sha256').update(bytes).digest('hex');
let base,flaky=0;const requests=[];
const server=createServer((req,res)=>{
 const url=new URL(req.url,base);const scenario=url.searchParams.get('case')||'good';requests.push({path:url.pathname,scenario});
 if(url.pathname==='/manifest'){
  if(scenario==='html'){res.writeHead(200,{'Content-Type':'text/html'});res.end('<html>not an update manifest</html>');return;}
  if(scenario==='flaky'&&flaky++===0){res.writeHead(503);res.end();return;}
  const data={schemaVersion:1,enabled:scenario!=='disabled',platform:'android',packageId:'org.cellgarden.offline',version:'1.0.26',versionCode:scenario==='current'?28:29,
   minSupportedVersionCode:scenario==='mandatory'?29:0,forceUpdate:false,title:'球 1.0.26',notes:Array.from({length:12},(_,i)=>`${i+1}. 优化联机体验与界面交互，完善更新下载和失败重试。`),
   apkUrl:scenario==='invalid'?'https://untrusted.example/update.apk':`${base}/apk?case=${scenario}`,apkSize:bytes.length,sha256:scenario==='corrupt'?'b'.repeat(64):sha256};
  res.writeHead(200,{'Content-Type':'application/json'});res.end(JSON.stringify(data));return;
 }
 if(url.pathname==='/apk'){
  if(scenario==='redirect'){res.writeHead(302,{'Location':'http://untrusted.example/blocked.apk'});res.end();return;}
  res.writeHead(200,{'Content-Type':'application/vnd.android.package-archive','Content-Length':bytes.length});let offset=0;
  const timer=setInterval(()=>{
   if(scenario==='truncated'&&offset>=65536){res.destroy();return;}
   const end=Math.min(bytes.length,offset+32768);res.write(bytes.subarray(offset,end));offset=end;if(offset===bytes.length){clearInterval(timer);res.end();}
  },70);res.on('close',()=>clearInterval(timer));return;
 }
 res.writeHead(404);res.end();
});
await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));base=`http://127.0.0.1:${server.address().port}`;
const binary=join(root,'unity_ball/Builds/NetworkMac/CellGarden.app/Contents/MacOS/Cell Garden');
const child=spawn(binary,['--app-update-smoke','--app-update-endpoint',base,'--app-update-output',folder,'-screen-fullscreen','0','-screen-width','1600','-screen-height','900','-logFile',join(folder,'player.log')],
 {stdio:['ignore',openSync(join(folder,'startup.log'),'w'),openSync(join(folder,'stderr.log'),'w')]});
const deadline=setTimeout(()=>child.kill('SIGTERM'),180000);
const code=await new Promise(resolve=>child.on('exit',resolve));clearTimeout(deadline);server.closeAllConnections();server.close();
writeFileSync(join(folder,'http-requests.json'),JSON.stringify(requests,null,2)+'\n');console.log(JSON.stringify({exitCode:code,requests:requests.length,folder}));process.exitCode=code===0?0:1;
