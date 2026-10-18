import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { openDatabase, type Database } from '../src/database.js';
import { ensurePlayerSocialSchema, PlayerSocialService, assertPartyInviteEligible, migrateLegacyFriendships } from '../src/player-social.js';
import { FriendService } from '../src/friends.js';
import { HistoryService, ensureHistorySchema } from '../src/player-history.js';
import { Lobby, type RoomHost } from '../src/lobby.js';
import { PartyService } from '../src/parties.js';
import { InviteService } from '../src/invites.js';

const a={id:'a',username:'alpha',nickname:'玩家甲'},b={id:'b',username:'bravo',nickname:'玩家乙'},c={id:'c',username:'charlie',nickname:'玩家丙'};
async function seed(db:Database) {
  for (const value of [a,b,c]) await db.query('INSERT INTO accounts VALUES($1,$2,$3,$1,0)',[value.id,value.username,value.nickname]);
}
async function recentMatch(db:Database,id:string,endedAt:number,others=[b.id]) {
  await ensureHistorySchema(db);
  const service=new HistoryService(db,()=>endedAt),members=[a.id,...others].map((id,index)=>({accountId:id,nickname:id,playerSlot:index}));
  const spec={roomId:id,roomGeneration:1,requestId:'request-'+id,mode:'free' as const,players:60,members,source:'matchmaking' as const};
  await service.registerMatch(spec);
  await service.record(spec,{schemaVersion:1,roomId:id,roomGeneration:1,requestId:spec.requestId,mode:'free',accountId:a.id,
    nickname:a.id,playerSlot:0,outcome:'finished',rank:1,rankScope:'player',finalMass:100,bodyIngestions:0,playerEliminations:0,
    aliveTicks:25,aliveSeconds:1,elapsedSeconds:1,startedAtUnixMs:endedAt-1000,tick:25,endedAtUnixMs:endedAt,
    statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1'});
}

test('direct follows are directional, idempotent, reversible, and create only one unread follower event',async()=>{
  const db=await openDatabase(undefined,'memory://');
  try {
    await seed(db);await ensurePlayerSocialSchema(db);
    const social=new PlayerSocialService(db,()=>1000);
    assert.equal((await social.counts(b.id,a.id)).isMutual,false);
    await social.follow(a,b.id,true);await social.follow(a,b.id,true);
    assert.equal((await social.counts(b.id)).unreadFollowers,1);
    assert.equal((await social.counts(b.id,a.id)).unreadFollowers,0,'only self can inspect unread notices');
    assert.equal((await social.counts(a.id,b.id)).isFollowedBy,true);
    assert.equal((await social.list(b,'followers')).accounts[0].isNew,true);
    await social.follow(b,a.id,true);
    assert.equal((await social.counts(b.id,a.id)).isMutual,true);
    await social.follow(a,b.id,false);
    assert.equal((await social.counts(b.id)).unreadFollowers,0);
    assert.equal((await social.counts(b.id,a.id)).isMutual,false);
    await social.follow(a,b.id,true);
    assert.equal((await social.counts(b.id)).unreadFollowers,1);
    assert.equal((await db.query('SELECT id FROM player_follower_notifications')).rows.length,2,'one active event per follower, not an unbounded action log');
    await social.like(a,c.id,true);await social.like(a,c.id,true);
    assert.equal((await social.counts(c.id)).likes,1);await social.like(a,c.id,false);assert.equal((await social.counts(c.id)).likes,0);
    await assert.rejects(social.follow(a,a.id,true),/invalid_social_action/);
    await assert.rejects(social.follow(a,'missing',true),/account_not_found/);
    await social.setSignature(a,'  一起玩球  ');assert.equal((await social.counts(a.id)).signature,'一起玩球');
    await assert.rejects(social.setSignature(a,'x'.repeat(81)),/invalid_signature/);
  } finally {await db.close();}
});

test('acknowledging the displayed follower IDs survives restart and cannot clear a newer follow event',async()=>{
  const directory=await mkdtemp(join(tmpdir(),'ball-social-'));
  let db=await openDatabase(undefined,directory);
  try {
    await seed(db);await ensurePlayerSocialSchema(db);
    let social=new PlayerSocialService(db,()=>1000);
    await social.follow(a,b.id,true);
    const old=(await social.list(b,'followers')).accounts[0].eventId!;
    await social.follow(c,b.id,true);
    assert.deepEqual(await social.acknowledgeFollowers(b,[old]),{acknowledged:1,unreadFollowers:1});
    assert.equal((await social.acknowledgeFollowers(a,[old])).acknowledged,0,'cannot acknowledge another inbox');
    await db.close();db=await openDatabase(undefined,directory);await ensurePlayerSocialSchema(db);
    social=new PlayerSocialService(db,()=>2000);
    assert.equal((await social.counts(b.id)).unreadFollowers,1);
    await social.follow(a,b.id,false);await social.follow(a,b.id,true);
    assert.equal((await social.counts(b.id)).unreadFollowers,2);
    assert.equal((await social.acknowledgeFollowers(b,[old])).unreadFollowers,2,'stale acknowledgement cannot consume a refollow');
    const page=await social.list(b,'followers');
    assert.equal(page.accounts.filter(value=>value.isNew).length,2);
    await social.acknowledgeFollowers(b,page.accounts.map(value=>value.eventId!));
    assert.equal((await social.counts(b.id)).unreadFollowers,0);
    await assert.rejects(social.acknowledgeFollowers(b,Array(101).fill(old)),/invalid_follower_ack/);
  } finally {await db.close();await rm(directory,{recursive:true,force:true});}
});

test('legacy friends migrate once; new legacy accepts synchronize mutual follows; removal leaves no ghost follow',async()=>{
  const db=await openDatabase(undefined,'memory://');
  try {
    await seed(db);await db.query("INSERT INTO friendships VALUES('legacy','a','b','accepted',1,1)");
    await ensurePlayerSocialSchema(db);const social=new PlayerSocialService(db,()=>1000);
    assert.equal((await social.counts(b.id,a.id)).isMutual,true);
    assert.equal((await social.counts(b.id)).unreadFollowers,0,'old friends do not become new follower alerts');
    await social.follow(a,b.id,false);
    await db.transaction(scoped=>migrateLegacyFriendships(scoped));
    await ensurePlayerSocialSchema(db);
    assert.equal((await social.counts(b.id,a.id)).isFollowing,false,'cancellation must not be undone by startup or invite checks');
    await assert.rejects(db.transaction(scoped=>assertPartyInviteEligible(scoped,a.id,b.id,1000)),/party_friend_required/);
    const friends=new FriendService(db,()=>1000);
    const request=await friends.request(a,c.username);await friends.accept(c,request.id);
    assert.equal((await social.counts(c.id,a.id)).isMutual,true);
    assert.equal((await social.counts(c.id)).unreadFollowers,1);
    await friends.remove(a,c.id);
    assert.equal((await social.counts(c.id,a.id)).isMutual,false);
    assert.equal((await social.counts(c.id)).followers,0);assert.equal((await social.counts(a.id)).followers,1);
    assert.equal((await social.counts(c.id)).unreadFollowers,0);
  } finally {await db.close();}
});

test('search and relation pagination are bounded, literal wildcard safe, and never mix pending requests into followers',async()=>{
  const db=await openDatabase(undefined,'memory://');
  try {
    await seed(db);await ensurePlayerSocialSchema(db);const social=new PlayerSocialService(db,()=>1000);
    await new FriendService(db).request(a,c.username);
    assert.equal((await social.list(c,'followers')).total,0);
    const nickname=await social.search(a,'玩家',0,1);
    assert.equal(nickname.total,2);assert.equal(nickname.accounts.length,1);
    assert.equal((await social.search(a,'BRAVO')).accounts[0].accountId,b.id);
    assert.equal((await social.search(a,'%')).total,0);
    assert.equal((await social.search(a,"_' OR true --")).total,0);
    await social.follow(a,b.id,true);await social.follow(a,c.id,true);
    const first=await social.list(a,'following',0,1),second=await social.list(a,'following',1,1);
    assert.equal(first.total,2);assert.notEqual(first.accounts[0].accountId,second.accounts[0].accountId);
    await assert.rejects(social.list(a,'followers',0,51),/invalid_pagination/);
    await assert.rejects(social.search(a,'  '),/invalid_search/);
  } finally {await db.close();}
});

test('party invitation accepts mutuals or actual recent opponents, not one-way followers or unplayed roster claims',async()=>{
  const db=await openDatabase(undefined,'memory://'),now=10*86400000;
  try {
    await seed(db);await ensurePlayerSocialSchema(db);await ensureHistorySchema(db);
    const social=new PlayerSocialService(db,()=>now);
    await social.follow(a,c.id,true);
    await assert.rejects(db.transaction(scoped=>assertPartyInviteEligible(scoped,a.id,c.id,now)),/party_friend_required/);
    const history=new HistoryService(db,()=>now);
    await history.registerMatch({roomId:'not-played',roomGeneration:1,requestId:'not-played',mode:'free',players:60,
      members:[{accountId:a.id,nickname:a.id,playerSlot:0},{accountId:c.id,nickname:c.id,playerSlot:1}],source:'matchmaking'});
    assert.equal((await social.inviteCandidates(a)).total,0,'registered but never played is not a recent opponent');
    await recentMatch(db,'played',now-1000);
    await db.transaction(scoped=>assertPartyInviteEligible(scoped,a.id,b.id,now));
    let candidates=await social.inviteCandidates(a);
    assert.equal(candidates.total,1);assert.equal(candidates.accounts[0].source,'recent');assert.equal(candidates.accounts[0].eligible,true);
    assert.equal((await social.inviteCandidates(a,'friends')).total,0);
    await social.follow(b,a.id,true);await social.follow(a,b.id,true);
    candidates=await social.inviteCandidates(a,'friends');
    assert.equal(candidates.total,1);assert.equal(candidates.accounts[0].source,'both');
    assert.equal((await social.inviteCandidates(a,'recent')).total,1);
    assert.equal((await new PlayerSocialService(db,()=>now+8*86400000).inviteCandidates(a,'recent')).total,0);
    // The earliest contact falls outside the last 20 played matches even if still inside 7 days.
    for(let index=0;index<20;index++) await recentMatch(db,'later-'+index,now+index,[c.id]);
    await social.follow(a,b.id,false);
    assert.equal((await new PlayerSocialService(db,()=>now+21).inviteCandidates(a,'recent')).accounts.some(value=>value.accountId===b.id),false);
    await assert.rejects(db.transaction(scoped=>assertPartyInviteEligible(scoped,a.id,b.id,now+21)),/party_friend_required/);
  } finally {await db.close();}
});


test('party service rechecks direct mutual eligibility when accepting and supports recent opponents without legacy friend rows',async()=>{
  const db=await openDatabase(undefined,'memory://'),now=10*86400000;
  const host:RoomHost={prepare:async()=>({bootEpoch:'1',nonce:'1'}),provision:async()=>{},remove:async()=>{},retire:async()=>{},
    health:async()=>true,exists:async()=>false,reconcileOrFence:async()=> 'fenced'};
  const lobby=new Lobby(host,'social-party-test-key-at-least-32-characters','ws://localhost',()=>now,'',db);
  try {
    await seed(db);await lobby.restore();
    const party=new PartyService(db,lobby,()=>now);await party.create(a);
    const social=new PlayerSocialService(db,()=>now);
    await social.follow(a,b.id,true);await social.follow(b,a.id,true);
    lobby.touch(a);lobby.touch(b);lobby.touch(c);
    const invite=await party.invite(a,b.id);
    await social.follow(b,a.id,false);
    await assert.rejects(party.accept(b,invite.id),/party_friend_required/);
    assert.equal((await party.current(a))?.members.length,1);
    await recentMatch(db,'recent-party',now-1000,[c.id]);
    const recentInvite=await party.invite(a,c.id);
    const accepted=await party.accept(c,recentInvite.id);
    assert.equal(accepted.party.members.length,2);
    assert.equal((await db.query('SELECT id FROM friendships')).rows.length,0);
    assert.equal(lobby.list().length,0,'inviting a recent opponent never creates a custom room');
  } finally {await lobby.flush();await db.close();}
});


test('custom-room invitation supports direct mutual follows and rechecks unfollowed invitations without admitting recent strangers',async()=>{
  const db=await openDatabase(undefined,'memory://'),now=10*86400000;
  try {
    await seed(db);await ensurePlayerSocialSchema(db);
    const social=new PlayerSocialService(db,()=>now),invites=new InviteService(db,()=>now);
    await social.follow(a,b.id,true);
    await assert.rejects(invites.create(a,'custom-room',1,b.id,1),/invite_requires_friend/);
    await social.follow(b,a.id,true);
    const invitation=await invites.create(a,'custom-room',1,b.id,1);
    await social.follow(b,a.id,false);
    let joined=false;
    await assert.rejects(invites.accept(b,invitation.id,()=>{joined=true;return {};}),/invite_requires_friend/);
    assert.equal(joined,false);
    await recentMatch(db,'recent-only',now-1000,[c.id]);
    await assert.rejects(invites.create(a,'custom-room',1,c.id,1),/invite_requires_friend/);
    await social.follow(b,a.id,true);
    const accepted=await invites.accept(b,invitation.id,()=>({id:'custom-room'}));
    assert.equal(accepted.invite.status,'accepted');
  } finally {await db.close();}
});
