import test from 'node:test';import assert from 'node:assert/strict';
import {mkdtempSync,writeFileSync,readFileSync,copyFileSync,rmSync} from 'node:fs';import {tmpdir} from 'node:os';import {join,basename} from 'node:path';
import {digest} from './publish-gitcode-release.mjs';import {publishResources} from './publish-spore-resources.mjs';
function fixture(){
 const dir=mkdtempSync(join(tmpdir(),'ball-resource-publish-'));const path=join(dir,'spores-00.zip');writeFileSync(path,'a verified resource');
 const manifest={schemaVersion:1,catalogVersion:'spores-20261017-v1',total:72,items:[{id:71}],packs:[{id:0,file:'spores-00.zip'}]};
 const cat=join(dir,'spores.json');writeFileSync(cat,JSON.stringify(manifest)+'\n');
 const files=[path,cat].map(path=>({path,size:readFileSync(path).length,sha256:digest(path)}));
 let release=null,pointer=null;const remote=new Map(),writes=[];
 const api=(path,options={})=>{
  writes.push([path,options.method||'GET']);
  if(path.startsWith('/releases/tags/'))return release;
  if(path==='/releases'&&options.method==='POST'){release={assets:[],release_status:'pre'};return release;}
  if(path.includes('/upload_url'))return {url:'https://upload.example/'+decodeURIComponent(path.split('file_name=')[1]),headers:{'Content-Type':'application/octet-stream'}};
  if(path.startsWith('/contents/updates/spores.json')){
   if(options.method==='POST'||options.method==='PUT'){pointer=JSON.parse(Buffer.from(options.body.content,'base64').toString());return {};}
   return pointer?{sha:'pointer-sha',encoding:'base64',content:Buffer.from(JSON.stringify(pointer)).toString('base64')}:null;
  }
  throw new Error('Unexpected mutation '+path);
 };
 const request=upload=>{const name=basename(upload.file);remote.set(name,readFileSync(upload.file));release.assets.push({name});return {status:200};};
 const download=(url,path)=>{writeFileSync(path,remote.get(basename(new URL(url).pathname)));};
 return {dir,manifest,files,api,request,download,writes,remote};
}
test('resource release uploads verified immutable packs then publishes a small pointer; retry never reuploads or changes Android latest',()=>{
 const f=fixture();try{const args={api:f.api,manifest:f.manifest,files:f.files,directory:f.dir,request:f.request,download:f.download,report:()=>{}};
  const p=publishResources(args);assert.equal(p.total,72);assert.equal(p.catalogBytes,readFileSync(f.files[1].path).length);
  assert.ok(f.writes.every(([p,m])=>!p.includes('android.json')&&m!=='PATCH'));
  const count=f.remote.size;assert.deepEqual(publishResources(args),p);assert.equal(f.remote.size,count);
 }finally{rmSync(f.dir,{recursive:true,force:true});}
});
test('same resource tag with changed local bytes fails before activating another pointer',()=>{
 const f=fixture();try{const args={api:f.api,manifest:f.manifest,files:f.files,directory:f.dir,request:f.request,download:f.download,report:()=>{}};publishResources(args);
  writeFileSync(f.files[0].path,'changed resource bytes');f.files[0].size=readFileSync(f.files[0].path).length;f.files[0].sha256=digest(f.files[0].path);
  assert.throws(()=>publishResources(args),/拒绝覆盖/);
 }finally{rmSync(f.dir,{recursive:true,force:true});}
});
test('older resource version or changed same-version manifest fails before uploading anything',()=>{
 const f=fixture();try{
  const args={api:f.api,manifest:f.manifest,files:f.files,directory:f.dir,request:f.request,download:f.download,report:()=>{}};
  publishResources(args);let start=f.writes.length;f.manifest.catalogVersion='spores-20261016-v9';
  assert.throws(()=>publishResources(args),/降级/);assert.ok(f.writes.slice(start).every(([,m])=>m==='GET'));
  f.manifest.catalogVersion='spores-20261017-v1';writeFileSync(f.files[1].path,'changed manifest');f.files[1].size=16;f.files[1].sha256=digest(f.files[1].path);start=f.writes.length;
  assert.throws(()=>publishResources(args),/同版本/);assert.ok(f.writes.slice(start).every(([,m])=>m==='GET'));
 }finally{rmSync(f.dir,{recursive:true,force:true});}
});
