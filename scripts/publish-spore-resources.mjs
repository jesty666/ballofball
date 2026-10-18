#!/usr/bin/env node
import {createHash} from 'node:crypto';
import {readFileSync,writeFileSync,mkdirSync,statSync,existsSync} from 'node:fs';
import {resolve,join,dirname,basename} from 'node:path';
import {fileURLToPath,pathToFileURL} from 'node:url';
import {spawnSync} from 'node:child_process';
import {parseArgs} from 'node:util';
import {createApi,assetUrl,digest,readRemoteManifest} from './publish-gitcode-release.mjs';
import {curlRequest,uploadRequest} from './lib/gitcode-http.mjs';
const root=resolve(dirname(fileURLToPath(import.meta.url)),'..');
const repo='qq_40677486/balls';
export function validateResources(directory){
 const manifest=JSON.parse(readFileSync(join(directory,'spores.json'),'utf8'));
 if(manifest.schemaVersion!==1||!/^spores-\d{8}-v\d+$/.test(manifest.catalogVersion)||manifest.baseCount!==71||manifest.items.length+71!==manifest.total||
   !Array.isArray(manifest.packs)||manifest.packs.length<1||manifest.packs.length>64)throw new Error('孢子资源清单无效');
 const files=[];
 for(let i=0;i<manifest.packs.length;i++){
  const p=manifest.packs[i];if(p.id!==i||!/^spores-\d{2}\.zip$/.test(p.file)||p.bytes<1||p.bytes>16*1048576||!/^[a-f0-9]{64}$/.test(p.sha256)||
    p.url!==assetUrl(repo,manifest.catalogVersion,p.file))throw new Error('资源包描述无效');
  const path=join(directory,p.file);if(statSync(path).size!==p.bytes||digest(path)!==p.sha256)throw new Error('本地资源包校验失败');
  files.push({path,size:p.bytes,sha256:p.sha256});
 }
 for(let i=0;i<manifest.items.length;i++)if(manifest.items[i].id!==71+i||!manifest.packs[manifest.items[i].pack])throw new Error('资源编号不连续');
 const path=join(directory,'spores.json');files.push({path,size:statSync(path).size,sha256:digest(path)});
 return {manifest,files};
}
export function publicFetch(url,file,max){
 const quote=v=>'"'+String(v).replaceAll('\\','\\\\').replaceAll('"','\\"')+'"';
 const cfg=`url = ${quote(url)}\noutput = ${quote(file)}\n`;
 const r=spawnSync('curl',['--disable','--config','-','--silent','--show-error','--location','--proto','=https','--proto-redir','=https',
  '--connect-timeout','20','--max-time','300','--max-filesize',String(max),'--write-out','%{http_code}'],{input:cfg,encoding:'utf8',timeout:310000});
 if(r.error||r.status!==0||r.stdout!=='200')throw new Error('资源公开下载校验失败，可安全重试同一版本');
}
export function publishResources({api,manifest,files,directory,download=publicFetch,request=curlRequest,report=console.log}){
 const tag=manifest.catalogVersion,path='/contents/updates/spores.json',old=api(path+'?ref=main',{allow404:true}),current=readRemoteManifest(old);
 if(current){
  if(!/^spores-\d{8}-v\d+$/.test(current.catalogVersion)||current.type!=='spore-resources')throw new Error('现有资源清单无效，拒绝覆盖');
  const version=s=>s.match(/^spores-(\d{8})-v(\d+)$/).slice(1).map(Number),a=version(tag),b=version(current.catalogVersion);
  if(a[0]<b[0]||a[0]===b[0]&&a[1]<b[1]||manifest.total<current.total)throw new Error('拒绝降级资源库');
  const catalog=files.find(f=>basename(f.path)==='spores.json');
  if(tag===current.catalogVersion&&(catalog.sha256!==current.sha256||catalog.size!==current.catalogBytes))throw new Error('同版本资源清单内容不同，拒绝覆盖');
 }
 const lookup='/releases/tags/'+encodeURIComponent(tag);let release=api(lookup,{allow404:true});
 const verify=f=>{
  const target=join(directory,'verify-'+basename(f.path));download(assetUrl(repo,tag,basename(f.path)),target,f.size);
  if(statSync(target).size!==f.size||digest(target)!==f.sha256)throw new Error('远端同名资源内容不一致，拒绝覆盖；请使用新的资源版本');
 };
 if(release&&!Array.isArray(release.assets))throw new Error('资源附件列表无效');
 for(const f of files)if(release?.assets.some(a=>a.name===basename(f.path)))verify(f);
 if(!release){api('/releases',{method:'POST',body:{tag_name:tag,target_commitish:'main',name:'球 · 孢子资源库 '+tag,
  body:`${manifest.total}款静态孢子，内置71款，远程${manifest.items.length}款。下载后按SHA-256校验，非应用安装包。`,release_status:'pre'}});release=api(lookup);}
 for(const f of files){
  if(release.assets.some(a=>a.name===basename(f.path)))continue;
  report(`[spores] 上传 ${basename(f.path)} (${(f.size/1048576).toFixed(1)} MB)`);
  const upload=api('/releases/'+encodeURIComponent(tag)+'/upload_url?file_name='+encodeURIComponent(basename(f.path)));
  const result=request(uploadRequest(upload,f.path));if(result.status<200||result.status>=300)throw new Error('资源上传未确认；清单未激活，可重试');
  report('[spores] 校验匿名下载…');verify(f);
 }
 release=api(lookup);if(files.some(f=>!release.assets.some(a=>a.name===basename(f.path))))throw new Error('远端未确认全部资源，清单未激活');
 // Never touch Android's update pointer or the repository's latest APK status.
 const catalog=files.find(f=>basename(f.path)==='spores.json');
 const pointer={schemaVersion:1,type:'spore-resources',catalogVersion:tag,total:manifest.total,
   catalogUrl:assetUrl(repo,tag,'spores.json'),catalogBytes:catalog.size,sha256:catalog.sha256};
 const body=JSON.stringify(pointer)+'\n';
 if(JSON.stringify(current)!==JSON.stringify(pointer))api(path,{method:old?'PUT':'POST',body:{branch:'main',message:'Publish spore resources '+tag,
   content:Buffer.from(body).toString('base64'),...(old?{sha:old.sha}:{})}});
 const result=readRemoteManifest(api(path+'?ref=main'));if(JSON.stringify(result)!==JSON.stringify(pointer))throw new Error('公开资源清单确认失败');
 return result;
}
function main(){
 const {values}=parseArgs({options:{directory:{type:'string'},'dry-run':{type:'boolean'}}});
 const directory=resolve(values.directory||join(root,'work/remote-spores-20261017/packs-v2'));
 const {manifest,files}=validateResources(directory);console.log(`${manifest.catalogVersion}: ${manifest.items.length}款远程孢子，${files.length-1}个资源包`);
 if(values['dry-run'])return;
 if(existsSync(join(root,'.env.gitcode')))process.loadEnvFile(join(root,'.env.gitcode'));
 const token=process.env.GITCODE_TOKEN?.trim();if(!token||/[\r\n\0]/.test(token))throw new Error('GitCode凭据不可用');
 const pointer=publishResources({api:createApi(token),manifest,files,directory});
 const file=join(directory,'public-spores.json');publicFetch(`https://api.gitcode.com/api/v5/repos/${repo}/raw/updates/spores.json?ref=main&t=${Date.now()}`,file,8*1048576);
 if(JSON.stringify(JSON.parse(readFileSync(file,'utf8')))!==JSON.stringify(pointer))throw new Error('匿名资源清单尚未一致，请重试核对');
 console.log('资源库上传并校验完成。');
}
if(process.argv[1]&&import.meta.url===pathToFileURL(resolve(process.argv[1])).href){try{main();}catch(e){console.error('[spores] '+e.message);process.exitCode=1;}}
