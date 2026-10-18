import test from 'node:test';
import assert from 'node:assert/strict';
import { copyFileSync,mkdtempSync,readFileSync,rmSync,writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { basename,join } from 'node:path';
import { apkIdentity,makeManifest,assertPublication,publish,digest,createApi } from '../publish-gitcode-release.mjs';
import { uploadRequest,curlRequest } from './gitcode-http.mjs';

const identity={version:'1.0.25',versionCode:28};
const notes={version:'1.0.25',notes:['更新内容'],title:'球 1.0.25'};
test('APK identity rejects debug and other applications',()=>{
 const packageLine="package: name='org.cellgarden.offline' versionCode='28' versionName='1.0.25'\n";
 assert.deepEqual(apkIdentity(packageLine),identity);
 assert.throws(()=>apkIdentity(packageLine+'application-debuggable\n'));
 assert.throws(()=>apkIdentity(packageLine.replace('org.cellgarden.offline','com.orange.rocoassistant')));
});
test('manifest binds APK version, size, digest and scoped release URL',()=>{
 const manifest=makeManifest(identity,notes,{path:'/tmp/ball-v1.0.25-android.apk',size:2048,sha256:'a'.repeat(64)});
 assert.equal(manifest.versionCode,28);assert.equal(manifest.forceUpdate,false);assert.equal(manifest.minSupportedVersionCode,0);
 assert.equal(manifest.apkUrl,'https://gitcode.com/qq_40677486/balls/releases/download/v1.0.25/ball-v1.0.25-android.apk');
 assert.throws(()=>makeManifest(identity,{...notes,version:'1.0.24'},{path:'a',size:2048,sha256:'a'.repeat(64)}));
 assert.throws(()=>makeManifest(identity,notes,{path:'a',size:2048,sha256:'a'.repeat(64)},{minimum:29}));
});
test('same-code different content and downgrades cannot activate',()=>{
 const manifest={packageId:'org.cellgarden.offline',versionCode:28,sha256:'x'};
 assert.doesNotThrow(()=>assertPublication({...manifest},manifest));
 assert.throws(()=>assertPublication({...manifest,versionCode:29},manifest));
 assert.throws(()=>assertPublication({...manifest,sha256:'y'},manifest));
});
test('token stays in curl stdin and never reaches upload authentication headers',()=>{
 let captured;
 const api=createApi('private-token',input=>{captured=input;return {status:200,text:'{}'};});api('/releases');
 assert.ok(captured.url.endsWith('access_token=private-token'));
 let args,input;
 curlRequest(captured,(tool,a,o)=>{args=a;input=o.input;return {status:0,stdout:'{}\n200'};});
 assert.ok(!args.join(' ').includes('private-token'));assert.ok(input.includes('private-token'));
 assert.throws(()=>uploadRequest({url:'https://uploads.example/a',headers:{Authorization:'secret','Content-Type':'apk'}},'/tmp/a'));
 assert.throws(()=>uploadRequest({url:'http://uploads.example/a',headers:{'Content-Type':'apk'}},'/tmp/a'));
});
function fixture(){
 const directory=mkdtempSync(join(tmpdir(),'ball-gitcode-test-'));
 const apk=join(directory,'ball-v1.0.25-android.apk');writeFileSync(apk,Buffer.alloc(2048,31));writeFileSync(apk+'.sha256',digest(apk)+'\n');
 const files=[apk,apk+'.sha256'].map(path=>({path,size:readFileSync(path).length,sha256:digest(path)}));
 const manifest=makeManifest(identity,notes,files[0],{publishedAt:'2026-10-17T00:00:00Z'});
 const state={release:null,pointer:null,writes:[],uploads:[],downloads:[],failChecksum:false,failDownload:false,empty:false};
 const api=(path,{method='GET',body}={})=>{
  if(path.startsWith('/contents/updates/android.json')){
   if(method==='GET')return state.pointer;
   assert.equal(state.downloads.length>=2,true,'pointer must follow public attachment verification');
   state.writes.push('pointer');state.pointer={encoding:'base64',sha:'pointer-sha',content:body.content};return {};
  }
  if(path.startsWith('/releases/tags/'))return state.release;
  if(path==='/branches/main')return state.empty?null:{commit:{sha:'main-sha'}};
  if(path==='/contents/')return [];
  if(path==='/contents/README.md'){state.writes.push('readme');return {};}
  if(path==='/releases'&&method==='POST'){state.writes.push('release');state.release={tag_name:'v1.0.25',assets:[],release_status:'pre'};return state.release;}
  if(path.startsWith('/releases/v1.0.25/upload_url'))return {url:'https://uploads.example/'+encodeURIComponent(new URL('https://example.test'+path).searchParams.get('file_name')),headers:{'Content-Type':'application/octet-stream'}};
  if(path==='/releases/v1.0.25'&&method==='PATCH'){state.writes.push('promote');state.release.release_status=body.release_status;return state.release;}
  throw new Error('Unexpected API '+method+' '+path);
 };
 const request=input=>{
  const name=basename(input.file);if(state.failChecksum&&name.endsWith('.sha256'))return {status:503};
  state.uploads.push(name);state.release.assets.push({name});return {status:200};
 };
 const download=(url,target)=>{
  if(state.failDownload)throw new Error('Public download unavailable');
  const name=decodeURIComponent(new URL(url).pathname.split('/').pop());state.downloads.push(name);
  copyFileSync(files.find(file=>basename(file.path)===name).path,target);
 };
 return {state,options:{api,manifest,files,directory,request,download,report:()=>{}},clean:()=>rmSync(directory,{recursive:true,force:true})};
}
test('first release initializes an empty repo, verifies both files, then activates JSON',()=>{
 const f=fixture();try{
  f.state.empty=true;publish(f.options);
  assert.deepEqual(f.state.writes,['readme','release','promote','pointer']);assert.equal(f.state.uploads.length,2);
  assert.equal(JSON.parse(Buffer.from(f.state.pointer.content,'base64')).versionCode,28);
 }finally{f.clean();}
});
test('partial upload leaves JSON untouched and same command safely resumes',()=>{
 const f=fixture();try{
  f.state.failChecksum=true;assert.throws(()=>publish(f.options));assert.equal(f.state.pointer,null);
  f.state.failChecksum=false;publish(f.options);assert.equal(f.state.uploads.length,2);assert.equal(f.state.writes.at(-1),'pointer');
 }finally{f.clean();}
});
test('missing public download never activates JSON',()=>{
 const f=fixture();try{f.state.failDownload=true;assert.throws(()=>publish(f.options));assert.equal(f.state.pointer,null);}finally{f.clean();}
});
test('same version retry is idempotent; config-only can change force flag',()=>{
 const f=fixture();try{
  publish(f.options);const writes=f.state.writes.length;publish(f.options);assert.equal(f.state.uploads.length,2);assert.equal(f.state.writes.length,writes);
  f.options.manifest={...f.options.manifest,forceUpdate:true};publish({...f.options,configOnly:true});
  assert.equal(JSON.parse(Buffer.from(f.state.pointer.content,'base64')).forceUpdate,true);assert.equal(f.state.uploads.length,2);
 }finally{f.clean();}
});
