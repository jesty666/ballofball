import test from 'node:test';
import assert from 'node:assert/strict';
import { ApiError,type Account } from '../src/auth.js';
import { Lobby,type RoomHost,type RoomSpectatingSnapshot } from '../src/lobby.js';
import { SpectatingService } from '../src/spectating.js';
import { createApp } from '../src/app.js';
import { openDatabase } from '../src/database.js';

class Host implements RoomHost {
  snapshots:RoomSpectatingSnapshot[]=[];calls=0;fail=false;
  async prepare(){return {bootEpoch:'1',nonce:'1'};}
  async provision(spec:any){this.snapshots.push({roomId:spec.roomId,roomGeneration:spec.roomGeneration,requestId:spec.requestId,
    mode:spec.mode,players:spec.members.map((member:any)=>({...member,spectatorCount:0}))});}
  async spectating(){this.calls++;await new Promise(resolve=>setTimeout(resolve,10));if(this.fail)throw new Error('fixture-host-offline');return structuredClone(this.snapshots);}
  async health(){return true;}async exists(){return false;}async remove(){}async retire(){}
  async reconcileOrFence():Promise<'fenced'>{return 'fenced';}
}
const key='spectating-fixture-authentication-key-32-bytes';
const account=(id:string):Account=>({id,username:'user_'+id,nickname:'资料_'+id});
async function room(lobby:Lobby,players:Account[],mode:'free'|'teams'='free',allow=true){
  const created=lobby.create(players[0],mode,'推荐观战',allow,'本轮_'+players[0].id.slice(0,8));
  for(const p of players.slice(1))lobby.join(p,created.id,mode==='teams'?1:0,'本轮_'+p.id.slice(0,8));
  for(const p of players)lobby.ready(p,created.id,true);
  await lobby.start(players[0],created.id);return created.id;
}

test('spectating intersects live authority with public current members, mode, self and target counts; batches wrap',async()=>{
  let now=100000;const host=new Host(),lobby=new Lobby(host,key,'ws://localhost',()=>now);
  const free=Array.from({length:7},(_,i)=>account('f'+i)),team=[account('t0'),account('t1')];
  const freeId=await room(lobby,free),teamId=await room(lobby,team,'teams');
  await room(lobby,[account('private')],'free',false);
  lobby.create(account('waiting'),'free','等待房间');
  const freeSnap=host.snapshots.find(s=>s.roomId===freeId)!;
  freeSnap.players[1].spectatorCount=4;freeSnap.players[2].spectatorCount=2;
  freeSnap.players=freeSnap.players.filter(p=>p.accountId!=='f6'); // retained membership, disconnected transport
  freeSnap.players.push({accountId:'bot',playerSlot:49,nickname:'人机',spectatorCount:0});
  const service=new SpectatingService(lobby,host,()=>now);
  const first=await service.list('f0');
  assert.equal(first.total,7);assert.equal(first.players.length,4);
  assert.deepEqual(first.players.slice(0,2).map(p=>[p.accountId,p.spectatorCount]),[['f1',4],['f2',2]]);
  assert.equal(first.players[0].username,'user_f1');assert.equal(first.players[0].roundNickname,'本轮_f1');
  assert.ok(!first.players.some(p=>['f0','f6','private','waiting','bot'].includes(p.accountId)));
  assert.equal((await service.list('f0','teams')).total,2);
  assert.ok((await service.list('f0','teams')).players.every(p=>p.roomId===teamId));
  const last=await service.list('f0','all',4,4);assert.equal(last.players.length,3);
  assert.equal(new Set([...first.players,...last.players].map(p=>p.accountId)).size,7);
  assert.equal((await service.list('f0','all',999)).offset,0);
  const asOther=await service.list('t0');assert.ok(!asOther.players.some(p=>p.accountId==='t0'));
  assert.equal(host.calls,1,'one global cache must not cache viewer-specific results');
  await lobby.leave(free[1],freeId);
  assert.ok(!(await service.list('f0')).players.some(p=>p.accountId==='f1'),'cached authority resurrected departed business member');
  now+=2100;host.snapshots.find(s=>s.roomId===freeId)!.roomGeneration++;
  const fresh=await service.list('f0');assert.equal(fresh.total,2,'old generation leaked into new business membership');
  now+=2100;host.snapshots.find(s=>s.roomId===teamId)!.requestId='wrong-request';
  assert.equal((await service.list('f0')).total,0,'request identity was ignored');
});

test('spectating shares concurrent refresh and fails visibly on unavailable or malformed authority',async()=>{
  let now=100000;const host=new Host(),lobby=new Lobby(host,key,'ws://localhost',()=>now);
  await room(lobby,[account('player')]);const service=new SpectatingService(lobby,host,()=>now);
  const results=await Promise.all(Array.from({length:12},()=>service.list('observer')));
  assert.equal(host.calls,1);assert.ok(results.every(r=>r.total===1));
  now+=2100;host.fail=true;
  await assert.rejects(service.list('observer'),e=>e instanceof ApiError&&e.status===503&&e.code==='spectating_unavailable');
  host.fail=false;host.snapshots[0].players[0].spectatorCount=17;
  await assert.rejects(service.list('observer'),/spectating_unavailable/);
  host.snapshots[0].players[0].spectatorCount=0;
  assert.equal((await service.list('observer')).total,1,'failure poisoned future refresh');
});

test('HTTP spectating enforces authentication/filter bounds, returns live avatars and public profiles without private history',async()=>{
  const database=await openDatabase(undefined,'memory://'),host=new Host();
  const {app,auth,lobby,social}=await createApp({database,roomHost:host,ticketKey:key,publicRoomUrl:'ws://localhost',maintenance:false,logger:false});
  try{
    const target=await auth.register('spectate_target','资料名字','fixture-password'),viewer=await auth.register('spectate_viewer','观众','fixture-password');
    const session=await auth.login(viewer.username,'fixture-password'),headers={authorization:'Bearer '+session.accessToken};
    await social.setAvatar(target,1);await room(lobby,[target]);
    assert.equal((await app.inject({method:'GET',url:'/v1/spectating'})).statusCode,401);
    for(const query of ['mode=invalid','offset=-1','limit=99'])assert.equal((await app.inject({method:'GET',url:'/v1/spectating?'+query,headers})).statusCode,400);
    const reply=await app.inject({method:'GET',url:'/v1/spectating?mode=free&limit=4',headers});assert.equal(reply.statusCode,200);
    assert.equal(reply.headers['cache-control'],'no-store');const data=reply.json();assert.equal(data.total,1);
    assert.equal(data.players[0].accountId,target.id);assert.equal(data.players[0].username,target.username);
    assert.equal(data.players[0].roundNickname,'本轮_'+target.id.slice(0,8));
    assert.equal(data.players[0].avatarSkinId,1);assert.equal(data.players[0].spectatorCount,0);assert.ok(data.players[0].rankLabel);
    assert.equal(data.players[0].requestId,undefined);
    const profile=await app.inject({method:'GET',url:`/v1/social/players/${target.id}/profile`,headers});assert.equal(profile.statusCode,200);
    assert.equal(profile.json().isSummaryOnly,true);assert.equal(profile.json().game.canWatch,true);
    assert.equal((await app.inject({method:'GET',url:`/v1/players/${target.id}/history`,headers})).statusCode,403);
    assert.equal((await app.inject({method:'GET',url:'/v1/spectating?mode=teams',headers})).json().total,0);
  }finally{await app.close();}
});
