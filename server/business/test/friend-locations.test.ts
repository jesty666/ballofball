import test from 'node:test';
import assert from 'node:assert/strict';
import {createHmac} from 'node:crypto';
import {createApp} from '../src/app.js';
import {openDatabase} from '../src/database.js';
import type {RoomHost} from '../src/lobby.js';
class Host implements RoomHost {
 async prepare(){return {bootEpoch:'1',nonce:'1'};} async provision(){} async retire(){} async remove(){}
 async health(){return true;} async exists(){return false;} async reconcileOrFence():Promise<'fenced'>{return 'fenced';}
}
test('free-room location grants are signed, mutual-only, room-bound, revoked after unfollow; watchers get no grant',async()=>{
 const key='friend-location-business-test-key-at-least-32';
 const db=await openDatabase(undefined,'memory://');
 const {app,auth}=await createApp({database:db,roomHost:new Host(),maintenance:false,logger:false,ticketKey:key,publicRoomUrl:'ws://localhost'});
 try {
  const sessions=[];
  for(const name of ['marker_self','marker_friend','marker_oneway','marker_watcher']){
   await auth.register(name,name,'test-password-123');sessions.push(await auth.login(name,'test-password-123'));
  }
  const [self,friend,oneway,watcher]=sessions;
  const call=async(who:typeof self,method:'GET'|'POST',url:string,payload?:object)=>{
   const reply=await app.inject({method,url,payload,headers:{authorization:`Bearer ${who.accessToken}`}});
   assert.ok(reply.statusCode<300,reply.body);return reply.json();
  };
  for(const [a,b] of [[self,friend],[friend,self],[self,oneway]])await call(a,'POST',`/v1/players/${b.account.id}/follow`,{enabled:true});
  const created=await call(self,'POST','/v1/rooms',{mode:'free',name:'好友方向',allowSpectators:true});
  for(const who of [friend,oneway])await call(who,'POST',`/v1/rooms/${created.id}/join`,{team:0});
  assert.equal((await call(self,'GET',`/v1/rooms/${created.id}/social`)).friendLocationGrant,undefined);
  for(const who of [self,friend,oneway])await call(who,'POST',`/v1/rooms/${created.id}/ready`,{ready:true});
  const room=await call(self,'POST',`/v1/rooms/${created.id}/start`);
  const social=await call(self,'GET',`/v1/rooms/${created.id}/social`);
  const [payload,sig]=social.friendLocationGrant.split('.');
  assert.equal(sig,createHmac('sha256',key).update(payload).digest('base64url'));
  const grant=JSON.parse(Buffer.from(payload,'base64url').toString());
  assert.deepEqual(grant.accounts,[friend.account.id]);assert.equal(grant.scope,'friend_locations');
  assert.equal(grant.accountId,self.account.id);assert.equal(grant.roomId,room.id);
  assert.equal(grant.roomGeneration,room.generation);assert.equal(grant.requestId,room.requestId);
  assert.ok(grant.expiresAt*1000>Date.now()&&grant.expiresAt*1000<=Date.now()+31000);
  assert.equal((await call(watcher,'GET',`/v1/rooms/${created.id}/social`)).friendLocationGrant,undefined);
  await call(friend,'POST',`/v1/players/${self.account.id}/follow`,{enabled:false});
  const revoked=await call(self,'GET',`/v1/rooms/${created.id}/social`);
  assert.deepEqual(JSON.parse(Buffer.from(revoked.friendLocationGrant.split('.')[0],'base64url').toString()).accounts,[]);
 } finally {await app.close();}
});
