import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile, mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { AVATAR_SKIN_IDS } from '../src/avatar-catalog.js';
import { ensurePlayerSocialSchema, PlayerSocialService } from '../src/player-social.js';
import { openDatabase } from '../src/database.js';
import { createApp } from '../src/app.js';
import { FriendService } from '../src/friends.js';
import type { RoomHost } from '../src/lobby.js';
class Host implements RoomHost {
  async prepare(){return {bootEpoch:'1',nonce:'1'};}
  async provision(){} async retire(){} async remove(){} async health(){return true;}
  async exists(){return false;} async reconcileOrFence():Promise<'fenced'>{return 'fenced';}
}
test('avatar IDs match every shipped atlas skin including noncontiguous texture IDs',async()=>{
  const catalog=JSON.parse(await readFile(new URL('../../../unity_ball/Assets/Ball/Runtime/Resources/Art/NameSkins/catalog.json',import.meta.url),'utf8'));
  assert.deepEqual([...AVATAR_SKIN_IDS],[0,...catalog.skins.map((skin:{id:number})=>skin.id+1)]);assert.equal(AVATAR_SKIN_IDS.length,317);
});
test('avatar migration preserves signature and writes survive restart without affecting another account',async()=>{
  const dir=await mkdtemp(join(tmpdir(),'ball-avatar-'));let db=await openDatabase(undefined,dir);
  const a={id:'a',username:'avatar_a',nickname:'头像A'},b={id:'b',username:'avatar_b',nickname:'头像B'};
  try{
    for(const account of [a,b])await db.query('INSERT INTO accounts VALUES($1,$2,$3,$1,0)',[account.id,account.username,account.nickname]);
    await db.query("CREATE TABLE player_social(account_id text PRIMARY KEY REFERENCES accounts(id),signature text NOT NULL DEFAULT '')");
    await db.query("INSERT INTO player_social VALUES('a','旧签名')");await ensurePlayerSocialSchema(db);let social=new PlayerSocialService(db);
    assert.equal((await social.counts(a.id)).avatarSkinId,0);const skin=AVATAR_SKIN_IDS.at(-1)!;await social.setAvatar(a,skin);
    assert.equal((await social.counts(a.id)).signature,'旧签名');await social.setSignature(a,'新签名');assert.equal((await social.counts(a.id)).avatarSkinId,skin);
    await assert.rejects(social.setAvatar(a,-1),/invalid_avatar/);await assert.rejects(social.setAvatar(a,100000),/invalid_avatar/);
    await db.close();db=await openDatabase(undefined,dir);await ensurePlayerSocialSchema(db);social=new PlayerSocialService(db);
    assert.equal((await social.counts(a.id)).avatarSkinId,skin);assert.equal((await social.counts(b.id)).avatarSkinId,0);
    assert.deepEqual((await social.withAvatars([{accountId:b.id},{accountId:a.id}])).map(row=>row.avatarSkinId),[0,skin]);
  }finally{await db.close();await rm(dir,{recursive:true,force:true});}
});
test('avatar HTTP is self-only and visible through login, profiles, follows, friends, ranks, online and candidates',async()=>{
  const database=await openDatabase(undefined,'memory://');
  const {app,auth}=await createApp({database,roomHost:new Host(),maintenance:false,logger:false,ticketKey:'avatar-test-key-with-at-least-32-bytes',publicRoomUrl:'ws://localhost'});
  try{
    await auth.register('avatar_http_a','甲','correct-password');await auth.register('avatar_http_b','乙','correct-password');
    const a=await auth.login('avatar_http_a','correct-password'),b=await auth.login('avatar_http_b','correct-password');
    const call=async(who:typeof a,method:'GET'|'POST',url:string,payload?:object)=>{
      const response=await app.inject({method,url,payload,headers:{authorization:`Bearer ${who.accessToken}`}});return {status:response.statusCode,body:response.statusCode===204?null:response.json()};};
    const skin=AVATAR_SKIN_IDS[1];assert.equal((await call(a,'POST','/v1/me/avatar',{skinId:skin})).body.avatarSkinId,skin);
    assert.equal((await call(b,'GET',`/v1/social/players/${a.account.id}/profile`)).body.avatarSkinId,skin);
    assert.equal((await call(b,'GET','/v1/me')).body.account.avatarSkinId,0);
    for(const payload of [{skinId:-1},{skinId:999999},{skinId:1.5}])assert.equal((await call(a,'POST','/v1/me/avatar',payload)).status,400);
    assert.equal((await call(a,'POST','/v1/me/avatar',{skinId:skin,accountId:b.account.id})).status,200);
    assert.equal((await call(b,'GET','/v1/me')).body.account.avatarSkinId,0);
    assert.equal((await app.inject({method:'POST',url:'/v1/me/avatar',payload:{skinId:skin}})).statusCode,401);
    const logged=await app.inject({method:'POST',url:'/v1/auth/login',payload:{username:a.account.username,password:'correct-password'}});assert.equal(logged.json().account.avatarSkinId,skin);
    assert.equal((await call(b,'GET','/v1/social/search?query=avatar_http_a')).body.players[0].avatarSkinId,skin);
    await call(b,'POST',`/v1/players/${a.account.id}/follow`,{enabled:true});await call(a,'POST',`/v1/players/${b.account.id}/follow`,{enabled:true});
    assert.equal((await call(b,'GET','/v1/social/relations')).body.following[0].avatarSkinId,skin);
    const friends=new FriendService(database);const request=await friends.request(b.account,a.account.username);await friends.accept(a.account,request.id);
    assert.equal((await call(b,'GET','/v1/friends')).body.friends[0].avatarSkinId,skin);
    assert.equal((await call(b,'GET','/v1/online')).body.players.find((player:any)=>player.accountId===a.account.id).avatarSkinId,skin);
    assert.equal((await call(b,'GET','/v1/rankings')).body.players.find((player:any)=>player.accountId===a.account.id).avatarSkinId,skin);
    assert.equal((await call(b,'GET','/v1/social/invite-candidates?filter=friends')).body.players[0].avatarSkinId,skin);
  }finally{await app.close();}
});
