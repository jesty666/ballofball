import test from 'node:test';
import assert from 'node:assert/strict';
import { createApp } from '../src/app.js';
import { openDatabase } from '../src/database.js';
import type { RoomHost } from '../src/lobby.js';
import type { Account } from '../src/auth.js';
import type { HistoryService } from '../src/player-history.js';

class Host implements RoomHost {
  async prepare() { return {bootEpoch:'1',nonce:'1'}; }
  async provision() {} async retire() {} async remove() {} async health() { return true; }
  async exists() { return false; } async reconcileOrFence():Promise<'fenced'> { return 'fenced'; }
}
async function recordedMatch(history:HistoryService,id:string,owner:Account,others:Account[]=[],ended=Date.now()) {
  const members=[owner,...others].map((value,index)=>({accountId:value.id,nickname:value.nickname,playerSlot:index}));
  const spec={roomId:id,roomGeneration:1,requestId:'request-'+id,mode:'free' as const,players:60,members,source:'matchmaking' as const};
  await history.registerMatch(spec);
  return history.record(spec,{schemaVersion:1,roomId:id,roomGeneration:1,requestId:spec.requestId,mode:'free',accountId:owner.id,
    nickname:owner.nickname,playerSlot:0,outcome:'finished',rank:1,rankScope:'player',finalMass:100,
    bodyIngestions:0,playerEliminations:0,aliveTicks:25,aliveSeconds:1,elapsedSeconds:1,
    startedAtUnixMs:ended-1000,tick:25,endedAtUnixMs:ended,statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1'});
}

test('community HTTP: public summaries, directional follower notices, follow-back, room mutual slots and access withdrawal',async()=>{
  const database=await openDatabase(undefined,'memory://');
  const {app,auth,history}=await createApp({database,roomHost:new Host(),maintenance:false,logger:false,
    ticketKey:'community-http-key-with-at-least-32-characters',publicRoomUrl:'ws://localhost'});
  try {
    const sessions=[];
    for(const username of ['community_0','community_1','community_2','community_3']) {
      await auth.register(username,'玩家'+username.slice(-1),'test-password-123');
      sessions.push(await auth.login(username,'test-password-123'));
    }
    const [a,b,c,d]=sessions;
    const call=async(who:typeof a,method:'GET'|'POST',url:string,payload?:object)=>{
      const response=await app.inject({method,url,payload,headers:{authorization:`Bearer ${who.accessToken}`}});
      return {status:response.statusCode,body:response.statusCode===204?null:response.json()};
    };
    const following=(who:typeof a,target:typeof a,enabled:boolean)=>call(who,'POST',`/v1/players/${target.account.id}/follow`,{enabled});
    const relations=(who:typeof a)=>call(who,'GET','/v1/social/relations?followingOffset=0&followersOffset=0&limit=7');

    for(let index=0;index<5;index++) await recordedMatch(history,'rank-earned-'+index,b.account);
    const search=await call(a,'GET','/v1/social/search?query=COMMUNITY_1&offset=0&limit=1');
    assert.equal(search.status,200);assert.equal(search.body.total,1);assert.equal(search.body.players.length,1);
    assert.equal(search.body.offset,0);assert.equal(search.body.limit,1);
    const found=search.body.players[0];
    assert.equal(found.accountId,b.account.id);assert.equal(found.rankLabel,'白银 · 2星');
    assert.equal(found.isFollowing,false);assert.equal(found.followsYou,false);assert.equal(found.mutual,false);
    assert.equal(found.canInvite,false);assert.equal(found.eventId,null);
    assert.equal((await call(a,'GET',`/v1/players/${b.account.id}/profile`)).status,403);
    assert.equal((await call(a,'GET',`/v1/players/${b.account.id}/history`)).status,403);
    const summary=await call(a,'GET',`/v1/social/players/${b.account.id}/profile`);
    assert.equal(summary.status,200);assert.equal(summary.body.isSummaryOnly,true);assert.equal(summary.body.statistics,null);
    assert.equal(summary.body.rank.label,'白银 · 2星');assert.equal(summary.body.unreadFollowers,0);
    assert.equal((await call(a,'GET','/v1/social/players/does-not-exist/profile')).status,404);

    const follow=await following(a,b,true);assert.equal(follow.status,200);
    assert.equal(follow.body.isFollowing,true);assert.equal(follow.body.isMutual,false);assert.equal(follow.body.isSummaryOnly??false,false);
    assert.equal(follow.body.rank.label,'白银 · 2星');assert.equal(follow.body.statistics.recordedMatches,5);
    assert.equal((await following(a,b,true)).status,200);
    assert.equal((await call(b,'GET','/v1/social/overview')).body.unreadFollowers,1);
    const fans=await relations(b),fan=fans.body.followers.find((value:any)=>value.accountId===a.account.id);
    assert.equal(fans.status,200);assert.equal(fans.body.followersCount,1);assert.equal(fans.body.followingCount,0);
    assert.equal(fans.body.followersOffset,0);assert.equal(fans.body.followingOffset,0);assert.equal(fans.body.limit,7);
    assert.equal(fan.isNew,true);assert.equal(typeof fan.eventId,'string');assert.ok(fan.eventId.length>0);
    assert.equal(fan.followsYou,true);assert.equal(fan.isFollowing,false);assert.equal(fan.mutual,false);
    await following(c,b,true);
    const ack=await call(b,'POST','/v1/social/followers/read',{eventIds:[fan.eventId]});
    assert.equal(ack.status,200);assert.deepEqual(ack.body,{acknowledged:1,unreadFollowers:1});
    assert.equal((await call(c,'POST','/v1/social/followers/read',{eventIds:[fan.eventId]})).body.acknowledged,0);
    assert.equal((await call(b,'POST','/v1/social/followers/read',{eventIds:[fan.eventId]})).body.unreadFollowers,1);
    const reciprocal=await following(b,a,true);assert.equal(reciprocal.status,200);
    assert.equal(reciprocal.body.isMutual,true);
    assert.equal((await call(a,'GET','/v1/social/overview')).body.unreadFollowers,1);
    const mutuals=await relations(a);assert.equal(mutuals.body.following[0].mutual,true);
    assert.equal(mutuals.body.followers[0].mutual,true);
    assert.equal((await database.query('SELECT id FROM friendships')).rows.length,0,'new follows must not manufacture old friend requests');
    const beforeRoom=await call(a,'GET','/v1/social/invite-candidates?filter=friends&offset=0&limit=1');
    assert.equal(beforeRoom.status,200);assert.equal(beforeRoom.body.total,1);assert.equal(beforeRoom.body.offset,0);assert.equal(beforeRoom.body.limit,1);
    assert.equal(beforeRoom.body.players[0].accountId,b.account.id);assert.equal(beforeRoom.body.players[0].rankLabel,'白银 · 2星');
    assert.equal(beforeRoom.body.players[0].canInvite,true);

    const room=await call(a,'POST','/v1/rooms',{mode:'teams',name:'互关标记测试',allowSpectators:false});
    assert.equal(room.status,200);
    const joined=await call(b,'POST',`/v1/rooms/${room.body.id}/join`,{team:1});assert.equal(joined.status,200);
    await call(c,'POST',`/v1/rooms/${room.body.id}/join`,{team:2});
    const bSlot=joined.body.members.find((value:any)=>value.accountId===b.account.id).playerSlot;
    const aSlot=joined.body.members.find((value:any)=>value.accountId===a.account.id).playerSlot;
    const socialRoom=await call(a,'GET',`/v1/rooms/${room.body.id}/social`);
    assert.equal(socialRoom.status,200);assert.equal(socialRoom.body.roomGeneration,room.body.generation);
    assert.deepEqual(socialRoom.body.mutualSlots,[bSlot]);
    assert.deepEqual((await call(b,'GET',`/v1/rooms/${room.body.id}/social`)).body.mutualSlots,[aSlot]);
    assert.deepEqual((await call(c,'GET',`/v1/rooms/${room.body.id}/social`)).body.mutualSlots,[]);
    assert.equal((await call(d,'GET',`/v1/rooms/${room.body.id}/social`)).status,403);
    const busy=await call(a,'GET','/v1/social/invite-candidates?filter=friends&offset=0&limit=1');
    assert.equal(busy.body.players[0].canInvite,false,'an existing room member is unavailable for another invitation');

    assert.equal((await following(b,a,false)).status,200);
    assert.deepEqual((await call(a,'GET',`/v1/rooms/${room.body.id}/social`)).body.mutualSlots,[]);
    const lastUnfollow=await following(a,b,false);
    assert.equal(lastUnfollow.status,200,'committed unfollow must not be reported as privacy failure');
    assert.equal(lastUnfollow.body.isSummaryOnly,true);assert.equal(lastUnfollow.body.statistics,null);
    assert.equal(lastUnfollow.body.isFollowing,false);assert.equal(lastUnfollow.body.isMutual,false);
    assert.equal((await call(a,'GET',`/v1/players/${b.account.id}/profile`)).status,403);
    assert.equal((await call(a,'GET',`/v1/players/${b.account.id}/history`)).status,403);
    const liked=await call(a,'POST',`/v1/players/${b.account.id}/like`,{enabled:true});
    assert.equal(liked.status,200);assert.equal(liked.body.isSummaryOnly,true);assert.equal(liked.body.likes,1);
    assert.equal((await call(a,'GET',`/v1/players/${b.account.id}/history`)).status,403,'a like does not grant private history access');
    const gone=await call(a,'GET','/v1/social/invite-candidates?filter=friends&offset=0&limit=7');
    assert.equal(gone.body.total,0);assert.deepEqual(gone.body.players,[]);
  } finally {await app.close();}
});

test('community HTTP: invitation pages expose only real recent or mutual players with earned ranks',async()=>{
  const database=await openDatabase(undefined,'memory://');
  const {app,auth,history}=await createApp({database,roomHost:new Host(),maintenance:false,logger:false,
    ticketKey:'community-http-key-with-at-least-32-characters',publicRoomUrl:'ws://localhost'});
  try {
    const sessions=[];
    for(const username of ['candidate_0','candidate_1','candidate_2','candidate_3']) {
      await auth.register(username,username,'test-password-123');sessions.push(await auth.login(username,'test-password-123'));
    }
    const [a,b,c,d]=sessions;
    const call=async(who:typeof a,method:'GET'|'POST',url:string,payload?:object)=>{
      const response=await app.inject({method,url,payload,headers:{authorization:`Bearer ${who.accessToken}`}});
      return {status:response.statusCode,body:response.statusCode===204?null:response.json()};
    };
    const now=Date.now();
    for(let index=0;index<5;index++) await recordedMatch(history,'candidate-rank-'+index,b.account,[],now);
    await recordedMatch(history,'actual-shared-match',a.account,[b.account,c.account],now+1);
    await history.registerMatch({roomId:'unplayed-shared',roomGeneration:1,requestId:'unplayed',mode:'free',players:60,
      source:'matchmaking',members:[{accountId:a.account.id,nickname:a.account.nickname,playerSlot:0},{accountId:d.account.id,nickname:d.account.nickname,playerSlot:1}]});
    await call(a,'POST',`/v1/players/${b.account.id}/follow`,{enabled:true});
    await call(b,'POST',`/v1/players/${a.account.id}/follow`,{enabled:true});
    await call(c,'POST','/v1/presence/heartbeat');
    const first=await call(a,'GET','/v1/social/invite-candidates?filter=recent&offset=0&limit=1');
    const second=await call(a,'GET','/v1/social/invite-candidates?filter=recent&offset=1&limit=1');
    assert.equal(first.status,200);assert.equal(second.status,200);
    for(const page of [first.body,second.body]) {assert.equal(page.total,2);assert.equal(page.players.length,1);assert.equal(page.limit,1);assert.equal(page.players[0].isRecent,true);assert.equal(page.players[0].canInvite,true);}
    assert.equal(first.body.offset,0);assert.equal(second.body.offset,1);
    assert.notEqual(first.body.players[0].accountId,second.body.players[0].accountId);
    const players=[...first.body.players,...second.body.players],ranked=players.find((value:any)=>value.accountId===b.account.id);
    assert.equal(ranked.rankLabel,'白银 · 2星');assert.equal(ranked.mutual,true);assert.equal(ranked.source,'both');
    const stranger=players.find((value:any)=>value.accountId===c.account.id);assert.equal(stranger.mutual,false);assert.equal(stranger.source,'recent');
    assert.equal(players.some((value:any)=>value.accountId===d.account.id),false);
    const friends=await call(a,'GET','/v1/social/invite-candidates?filter=friends&offset=0&limit=7');
    assert.equal(friends.body.total,1);assert.equal(friends.body.players[0].accountId,b.account.id);
    const empty=await call(a,'GET','/v1/social/invite-candidates?filter=all&offset=2&limit=1');
    assert.equal(empty.body.total,2);assert.deepEqual(empty.body.players,[]);
    assert.equal((await call(a,'GET','/v1/social/invite-candidates?filter=nearby')).status,400);
    assert.equal((await call(a,'GET','/v1/social/relations?limit=51')).status,400);
    assert.equal((await call(a,'POST','/v1/social/followers/read',{eventIds:Array(101).fill('event')})).status,400);
  } finally {await app.close();}
});
