#!/usr/bin/env node
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { copyFileSync, existsSync, mkdirSync, readFileSync, readdirSync, statSync, writeFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { parseArgs } from 'node:util';
import { curlRequest, uploadRequest } from './lib/gitcode-http.mjs';

const root=resolve(dirname(fileURLToPath(import.meta.url)),'..');
const configuration=JSON.parse(readFileSync(join(root,'release/gitcode.json'),'utf8'));
export const digest=path=>createHash('sha256').update(readFileSync(path)).digest('hex');
const encodePath=path=>path.split('/').map(encodeURIComponent).join('/');
export function assetUrl(repository,tag,name){return `https://gitcode.com/${encodePath(repository)}/releases/download/${encodeURIComponent(tag)}/${encodeURIComponent(name)}`;}

function run(tool,args){
 const result=spawnSync(tool,args,{encoding:'utf8',timeout:180000,env:javaEnvironment()});
 if(result.error||result.status!==0)throw new Error(`${basename(tool)} 执行失败，请检查本机工具和 APK`);
 return result.stdout;
}
function javaEnvironment(){
 const env={...process.env};
 if(!env.JAVA_HOME){
  const version=readFileSync(join(root,'unity_ball/ProjectSettings/ProjectVersion.txt'),'utf8').match(/^m_EditorVersion:\s*(\S+)/m)?.[1];
  const jdk=`/Applications/Unity/Hub/Editor/${version}/PlaybackEngines/AndroidPlayer/OpenJDK`;
  if(existsSync(jdk))env.JAVA_HOME=jdk;
 }
 return env;
}
function androidTool(name){
 if(process.env[name.toUpperCase()])return process.env[name.toUpperCase()];
 for(const sdk of [process.env.ANDROID_HOME,process.env.ANDROID_SDK_ROOT,join(homedir(),'Library/Android/sdk'),join(homedir(),'Android/Sdk')]){
  if(!sdk||!existsSync(join(sdk,'build-tools')))continue;
  for(const version of readdirSync(join(sdk,'build-tools')).sort((a,b)=>b.localeCompare(a,'en',{numeric:true}))){
   const file=join(sdk,'build-tools',version,name);if(existsSync(file))return file;
  }
 }
 return name;
}
export function apkIdentity(badging){
 const line=badging.split(/\r?\n/).find(line=>line.startsWith('package: '))||'';
 const field=name=>line.match(new RegExp(`(?:^| )${name}='([^']*)'`))?.[1];
 const version=field('versionName'),code=field('versionCode');
 if(field('name')!==configuration.packageId||/^application-debuggable(?:\s|$)/m.test(badging))throw new Error('只能发布 org.cellgarden.offline 正式 APK');
 if(!/^[0-9]+\.[0-9]+\.[0-9]+$/.test(version||'')||!(/^[1-9]\d*$/.test(code||''))||!Number.isSafeInteger(Number(code)))throw new Error('APK 版本无效');
 return {version,versionCode:Number(code)};
}
export function makeManifest(identity,notes,file,options={}){
 if(notes.version!==identity.version||!Array.isArray(notes.notes)||!notes.notes.length||notes.notes.length>40||notes.notes.some(n=>typeof n!=='string'||!n.trim())||notes.notes.join('').length>12000)
  throw new Error('发布说明的 version 必须与 APK 相同，notes 需要有效的更新内容');
 if(notes.title!==undefined&&(typeof notes.title!=='string'||!notes.title.trim()||notes.title.length>120))throw new Error('更新标题无效');
 if(!Number.isInteger(identity.versionCode)||identity.versionCode<1||identity.versionCode>2147483647||file.size<1024||file.size>512*1048576||!/^[a-f0-9]{64}$/.test(file.sha256))
  throw new Error('APK 版本号、体积或摘要无效');
 const minimum=Number(options.minimum??notes.minSupportedVersionCode??0);
 if(!Number.isInteger(minimum)||minimum<0||minimum>identity.versionCode)throw new Error('最低支持版本号必须在 0 与当前 versionCode 之间');
 const force=options.force||notes.forceUpdate===true,enabled=!options.disabled&&notes.enabled!==false;
 return {schemaVersion:1,enabled,platform:'android',packageId:configuration.packageId,version:identity.version,versionCode:identity.versionCode,
  minSupportedVersionCode:minimum,forceUpdate:force,title:notes.title||`球 ${identity.version}`,
  notes:notes.notes,apkUrl:assetUrl(configuration.repository,`v${identity.version}`,basename(file.path)),apkSize:file.size,sha256:file.sha256,
  publishedAt:options.publishedAt||new Date().toISOString()};
}
export function createApi(token,request=curlRequest){
 return (path,{method='GET',body,allow404=false}={})=>{
  const url=new URL(`https://api.gitcode.com/api/v5/repos/${configuration.repository}${path}`);url.searchParams.set('access_token',token);
  const response=request({url:url.href,method,headers:{'Content-Type':'application/json'},body});
  if(allow404&&response.status===404)return null;
  if(response.status<200||response.status>=300)throw new Error(`GitCode ${method} ${path.split('?')[0]} 失败（HTTP ${response.status}）`);
  try{return JSON.parse(response.text);}catch{throw new Error('GitCode API 返回了无效 JSON');}
 };
}
export function readRemoteManifest(content){
 if(content===null)return null;
 if(content.encoding!=='base64'||typeof content.content!=='string'||!content.sha)throw new Error('远端更新 JSON 格式无效');
 try{return JSON.parse(Buffer.from(content.content,'base64').toString('utf8'));}catch{throw new Error('远端更新 JSON 无法解析，请先人工检查');}
}
export function assertPublication(current,manifest){
 if(current&&(current.packageId!==manifest.packageId||!Number.isInteger(current.versionCode)))throw new Error('远端更新清单标识无效');
 if(current&&(current.versionCode>manifest.versionCode||current.versionCode===manifest.versionCode&&current.sha256!==manifest.sha256))
  throw new Error('拒绝回退版本或覆盖同 versionCode 的不同 APK；请提高版本号重新构建');
}
function publicDownload(url,path,maximum){
 const quote=value=>'"'+String(value).replaceAll('\\','\\\\').replaceAll('"','\\"')+'"';
 const config=`url = ${quote(url)}\noutput = ${quote(path)}\n`;
 const result=spawnSync('curl',['--disable','--config','-','--silent','--show-error','--location','--proto','=https','--proto-redir','=https',
  '--connect-timeout','20','--max-time','1200','--max-filesize',String(maximum),'--write-out','%{http_code}'],{input:config,encoding:'utf8',timeout:1210000});
 if(result.error||result.status!==0||result.stdout!=='200')throw new Error('公开下载验证失败，请检查 GitCode 附件和网络后重试；更新 JSON 尚未激活');
}
export function publish({api,manifest,files,directory,configOnly=false,request=curlRequest,download=publicDownload,report=console.log}){
 const manifestPath='/contents/'+encodePath(configuration.manifestPath);
 const oldContent=api(manifestPath+'?ref='+encodeURIComponent(configuration.branch),{allow404:true});
 const current=readRemoteManifest(oldContent);assertPublication(current,manifest);
 if(current?.versionCode===manifest.versionCode)manifest.publishedAt=current.publishedAt||manifest.publishedAt;
 const lookup='/releases/tags/'+encodeURIComponent('v'+manifest.version);
 let release=api(lookup,{allow404:true});
 const verify=file=>{
  const target=join(directory,'remote-'+basename(file.path));download(assetUrl(configuration.repository,'v'+manifest.version,basename(file.path)),target,file.size);
  if(statSync(target).size!==file.size||digest(target)!==file.sha256)throw new Error('远端同名附件内容不一致，不能覆盖同版本；请提高版本号');
 };
 // Resolve all known conflicts before creating or uploading anything.
 if(release&&!Array.isArray(release.assets))throw new Error('GitCode 附件列表无效');
 for(const file of files)if(release?.assets.some(a=>a.name===basename(file.path)))verify(file);
 if(configOnly&&(!release||files.some(file=>!release.assets.some(a=>a.name===basename(file.path)))))throw new Error('仅配置模式需要已经上传完整的同一版本 APK');
 if(!release){
  const branch=api('/branches/'+encodeURIComponent(configuration.branch),{allow404:true});
  if(!branch){
   const content=api('/contents/');
   if(!Array.isArray(content)||content.length)throw new Error('目标分支不存在且仓库非空，请检查 release/gitcode.json');
   api('/contents/README.md',{method:'POST',body:{branch:configuration.branch,message:'Initialize 球 release distribution',content:Buffer.from(
    '# 球\n\n球球大作战 AI 自制精简版的 Android 版本发布仓库。\n\n安装包见 Releases。游戏通过 updates/android.json 检查版本、展示更新内容并下载更新。\n仓库不包含账号、密钥或服务器数据。\n').toString('base64')}});
  }
  report('[gitcode] 创建发布版本…');
  api('/releases',{method:'POST',body:{tag_name:'v'+manifest.version,target_commitish:configuration.branch,name:manifest.title,
   body:manifest.notes.map(n=>'- '+n).join('\n'),release_status:'pre'}});
  release=api(lookup);
 }
 const verified=new Set();
 for(const file of files){
  if(!release.assets.some(a=>a.name===basename(file.path))){
   report(`[gitcode] 上传 ${basename(file.path)}（${(file.size/1048576).toFixed(1)} MB）…`);
   const upload=api('/releases/'+encodeURIComponent('v'+manifest.version)+'/upload_url?file_name='+encodeURIComponent(basename(file.path)));
   const result=request(uploadRequest(upload,file.path));if(result.status<200||result.status>=300)throw new Error('附件上传失败；更新 JSON 尚未激活，可用相同命令重试');
  }else verified.add(basename(file.path));
 }
 release=api(lookup);
 if(!Array.isArray(release.assets)||files.some(file=>!release.assets.some(a=>a.name===basename(file.path))))throw new Error('GitCode 未确认全部附件；更新 JSON 尚未激活');
 for(const file of files)if(!verified.has(basename(file.path))){report('[gitcode] 校验公开下载文件…');verify(file);}
 if(release.release_status!=='latest'){
  release=api('/releases/'+encodeURIComponent('v'+manifest.version),{method:'PATCH',body:{name:release.name||manifest.title,body:release.body||manifest.notes.map(n=>'- '+n).join('\n'),release_status:'latest'}});
  if(release.release_status!=='latest')throw new Error('GitCode 未确认最新版本状态；更新 JSON 尚未激活');
 }
 const content=JSON.stringify(manifest,null,2)+'\n';
 if(JSON.stringify(current)!==JSON.stringify(manifest)){
  report('[gitcode] 激活 updates/android.json…');
  api(manifestPath,{method:oldContent?'PUT':'POST',body:{branch:configuration.branch,message:`Publish Android ${manifest.version} (${manifest.versionCode})`,
   content:Buffer.from(content).toString('base64'),...(oldContent?{sha:oldContent.sha}:{})}});
 }
 const confirmed=readRemoteManifest(api(manifestPath+'?ref='+encodeURIComponent(configuration.branch)));
 if(JSON.stringify(confirmed)!==JSON.stringify(manifest))throw new Error('更新 JSON 写入结果不一致，请检查仓库');
 return manifest;
}
export function main(){
 const {values}=parseArgs({options:{apk:{type:'string'},'notes-file':{type:'string'},'dry-run':{type:'boolean'},'config-only':{type:'boolean'},
  'force-update':{type:'boolean'},'min-supported-code':{type:'string'},disabled:{type:'boolean'},help:{type:'boolean',short:'h'}}});
 if(values.help){console.log('用法：node scripts/publish-gitcode-release.mjs --apk <正式 APK> [--dry-run]\n'+
  '默认读取 release/android-notes.json 和 .env.gitcode；上传签名 APK + SHA256，验证公开下载后更新 GitCode updates/android.json。\n'+
  '--notes-file 指定更新说明 JSON；--force-update 强制更新；--min-supported-code 指定最低可用 versionCode；--disabled 暂停推荐更新。\n'+
  '--config-only 只调整已发布同一 APK 的更新配置；同一版本不同文件、回退版本和错误签名均会拒绝。');return;}
 const env=join(root,'.env.gitcode');if(existsSync(env))process.loadEnvFile(env);
 const apk=values.apk?resolve(values.apk):resolve(root,process.env.GITCODE_APK_PATH||'unity_ball/Builds/Android/CellGardenNetwork.apk');
 if(!apk.endsWith('.apk')||!statSync(apk).isFile())throw new Error('请指定有效的正式 APK');
 const badging=run(androidTool('aapt'),['dump','badging',apk]),identity=apkIdentity(badging);
 const directory=join(root,'work/gitcode-release','v'+identity.version);mkdirSync(directory,{recursive:true});
 const path=join(directory,`ball-v${identity.version}-android.apk`);copyFileSync(apk,path);
 const copiedIdentity=apkIdentity(run(androidTool('aapt'),['dump','badging',path]));
 if(JSON.stringify(copiedIdentity)!==JSON.stringify(identity))throw new Error('APK 在准备发布时发生变化，请等待构建完成后重试');
 const signature=run(androidTool('apksigner'),['verify','--print-certs',path]);
 const signers=[...signature.matchAll(/certificate SHA-256 digest: ([a-f0-9]+)/g)].map(m=>m[1]);
 if(signers.length!==1||signers[0]!==configuration.signerSha256)throw new Error('APK 签名不是球的原正式签名，拒绝发布');
 const file={path,size:statSync(path).size,sha256:digest(path)};
 writeFileSync(path+'.sha256',file.sha256+'  '+basename(path)+'\n');
 const checksum={path:path+'.sha256',size:statSync(path+'.sha256').size,sha256:digest(path+'.sha256')};
 const notes=JSON.parse(readFileSync(resolve(values['notes-file']||join(root,'release/android-notes.json')),'utf8'));
 const manifest=makeManifest(identity,notes,file,{force:values['force-update'],minimum:values['min-supported-code'],disabled:values.disabled});
 const save=()=>writeFileSync(join(directory,'android.json'),JSON.stringify(manifest,null,2)+'\n');save();
 console.log(`球 v${identity.version} / versionCode ${identity.versionCode}\n仓库：${configuration.repository}\nAPK：${(file.size/1048576).toFixed(1)} MB\n更新内容：\n${notes.notes.map(n=>'- '+n).join('\n')}`);
 if(values['dry-run']){console.log(`预览完成，未联网。更新配置：${join(directory,'android.json')}`);return;}
 const token=process.env.GITCODE_TOKEN?.trim();if(!token||/[\r\n\0]/.test(token))throw new Error('请在已忽略的 .env.gitcode 中配置 GITCODE_TOKEN');
 publish({api:createApi(token),manifest,files:[file,checksum],directory,configOnly:values['config-only']});save();
 // Confirm that clients without a token can read the activated pointer as well.
 const publicUrl=`https://api.gitcode.com/api/v5/repos/${configuration.repository}/raw/${encodePath(configuration.manifestPath)}?ref=${configuration.branch}&t=${Date.now()}`;
 const publicFile=join(directory,'public-android.json');publicDownload(publicUrl,publicFile,65536);
 if(JSON.stringify(JSON.parse(readFileSync(publicFile,'utf8')))!==JSON.stringify(manifest))throw new Error('匿名更新地址尚未返回新清单，请稍后核对');
 console.log(`发布完成。\n更新 JSON：${publicUrl.split('&t=')[0]}\nAPK：${manifest.apkUrl}`);
}
if(process.argv[1]&&import.meta.url===pathToFileURL(resolve(process.argv[1])).href){try{main();}catch(error){console.error('[gitcode] '+error.message);process.exitCode=1;}}
