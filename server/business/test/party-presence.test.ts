import test from 'node:test';
import assert from 'node:assert/strict';
import { openDatabase, type Database } from '../src/database.js';
import type { Account } from '../src/auth.js';
import { Lobby, type RoomHost } from '../src/lobby.js';
import { PartyService, ensurePartySchema } from '../src/parties.js';
import { PlayerSocialService } from '../src/player-social.js';
import { createApp } from '../src/app.js';

const key='party-presence-key-with-at-least-32-characters';
class Host implements RoomHost {
  async prepare() {return {bootEpoch:'1',nonce:'1'};}
  async provision() {} async retire() {} async remove() {} async health() {return true;}
  async exists() {return false;} async reconcileOrFence():Promise<'fenced'> {return 'fenced';}
}
async function fixture() {
  const database=await openDatabase(undefined,'memory://');await ensurePartySchema(database);let clock=10000;
  const accounts:Account[]=Array.from({length:3},(_,i)=>({id:'presence-'+i,username:'presence_'+i,nickname:'玩家'+i}));
  for(const a of accounts)await database.query('INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$2,$3,$4,1)',[a.id,a.username,a.nickname,'fixture']);
  const now=()=>clock,lobby=new Lobby(new Host(),key,'ws://localhost',now,'',database);await lobby.restore();
  const parties=new PartyService(database,lobby,now);await parties.create(accounts[0]);
  const social=new PlayerSocialService(database,now);
  await social.follow(accounts[0],accounts[1].id,true);await social.follow(accounts[1],accounts[0].id,true);
  return {database,lobby,parties,accounts,now,time:(value:number)=>{clock=value;}};
}

test('party send and resend reject missing/expired/logout presence without consuming a notification or cooldown',async()=>{
  const f=await fixture(),[leader,target]=f.accounts;
  try {
    await assert.rejects(f.parties.invite(leader,target.id),/party_invitee_offline/);
    assert.equal((await f.parties.invitations(target)).length,0);
    f.lobby.touch(target);f.time(24999);
    const first=await f.parties.invite(leader,target.id);assert.equal(first.createdAt,24999);
    f.time(25000);assert.equal(f.lobby.presenceOf(target.id).status,'offline');
    await assert.rejects(f.parties.invite(leader,target.id),/party_invitee_offline/);
    f.time(30000);f.lobby.touch(target);
    const refreshed=await f.parties.invite(leader,target.id);assert.equal(refreshed.id,first.id);assert.equal(refreshed.createdAt,30000);
    f.lobby.offline(target);
    await assert.rejects(f.parties.invite(leader,target.id),/party_invitee_offline/);
    assert.equal((await f.parties.invitations(target))[0].updatedAt,30000);
    f.lobby.touch(target);assert.deepEqual(await f.parties.invite(leader,target.id),refreshed,'a rejected offline attempt does not extend the cooldown');
    f.lobby.offline(leader);
    await assert.rejects(f.parties.accept(target,refreshed.id),/party_invite_expired/,'an offline captain cannot leave a stale joinable party');
    assert.equal(await f.parties.current(target),null);
  } finally {await f.lobby.flush();await f.database.close();}
});

test('current membership drives presence, including another party member entering and leaving the queue',async()=>{
  const f=await fixture(),[leader,target]=f.accounts;
  try {
    f.lobby.touch(leader);f.lobby.touch(target);
    const custom=f.lobby.create(target,'free','自建房');
    assert.equal(f.lobby.presenceOf(target.id).status,'room');
    await assert.rejects(f.parties.invite(leader,target.id),/party_invitee_not_in_lobby/);
    f.lobby.ready(target,custom.id,true);await f.lobby.start(target,custom.id);
    assert.equal(f.lobby.presenceOf(target.id).status,'playing');
    await assert.rejects(f.parties.invite(leader,target.id),/party_invitee_not_in_lobby/);
    await f.lobby.leave(target,custom.id);assert.equal(f.lobby.presenceOf(target.id).status,'lobby');
    const invitation=await f.parties.invite(leader,target.id);await f.parties.accept(target,invitation.id);
    const attempt=await f.parties.match(leader);
    assert.equal(f.lobby.presenceOf(target.id).status,'matching','target never heartbeats after leader enqueues the group');
    assert.equal(f.lobby.online(0,10,'').players.find(p=>p.accountId===target.id)?.status,'matching');
    await f.parties.cancel(leader,attempt.id);
    assert.equal(f.lobby.presenceOf(target.id).status,'lobby');
    assert.equal(f.lobby.online(0,10,'').players.find(p=>p.accountId===target.id)?.status,'lobby');
  } finally {await f.lobby.flush();await f.database.close();}
});

test('captain kicks are authorized and idempotent; idle offline members and their queued admission are removed durably',async()=>{
  const f=await fixture(),[leader,target,outsider]=f.accounts;
  try {
    f.lobby.touch(leader);f.lobby.touch(target);
    const invite=await f.parties.invite(leader,target.id);await f.parties.accept(target,invite.id);
    await assert.rejects(f.parties.kick(target,leader.id),/party_leader_only/);
    await assert.rejects(f.parties.kick(leader,leader.id),/cannot_kick_self/);
    const kicked=await f.parties.kick(leader,target.id);
    assert.deepEqual(kicked.members.map(member=>member.id),[leader.id]);
    assert.equal((await f.parties.kick(leader,target.id)).version,kicked.version,'retry does not mutate another roster seat');
    assert.equal(await f.parties.current(target),null);
    await assert.rejects(f.parties.accept(target,invite.id),/party_invite_expired/);
    assert.equal(await f.parties.current(outsider),null);
    f.time(f.now()+5000);f.lobby.touch(target);
    const again=await f.parties.invite(leader,target.id);await f.parties.accept(target,again.id);
    const attempt=await f.parties.match(leader);f.lobby.offline(target);
    const cleaned=await f.parties.current(leader);
    assert.equal(cleaned?.state,'idle');assert.deepEqual(cleaned?.members.map(member=>member.id),[leader.id]);
    assert.equal(f.lobby.current(target).match,null);assert.equal(f.lobby.matchStatus(leader,attempt.id).state,'cancelled');
    assert.equal((await f.database.query<{state:string}>('SELECT state FROM match_attempts WHERE id=$1',[attempt.id])).rows[0].state,'cancelled');
    assert.equal(Number((await f.database.query<{count:string}>('SELECT count(*) AS count FROM party_members')).rows[0].count),1);
  } finally {await f.lobby.flush();await f.database.close();}
});

test('expired captain transfers an idle party; assignment never treats an offline party follower as a human participant',async()=>{
  const f=await fixture(),[leader,target]=f.accounts;
  try {
    f.lobby.touch(leader);f.lobby.touch(target);
    await f.parties.accept(target,(await f.parties.invite(leader,target.id)).id);
    const attempt=await f.parties.match(leader);
    f.time(f.now()+20001);f.lobby.touch(target);
    await f.lobby.maintain();assert.equal(f.lobby.matchStatus(target,attempt.id).state,'cancelled');
    assert.equal(f.lobby.list().length,0);
    const current=await f.parties.current(target);
    assert.equal(current?.leaderId,target.id);assert.deepEqual(current?.members.map(member=>member.id),[target.id]);
    assert.equal(f.lobby.presenceOf(leader.id).status,'offline');
  } finally {await f.lobby.flush();await f.database.close();}
});

test('offline live-match members retain their room and reconnect seat; captain cannot kick during play',async()=>{
  const f=await fixture(),[leader,target]=f.accounts;
  try {
    f.lobby.touch(leader);f.lobby.touch(target);
    await f.parties.accept(target,(await f.parties.invite(leader,target.id)).id);
    const attempt=await f.parties.match(leader);f.time(f.now()+20000);f.lobby.touch(leader);f.lobby.touch(target);
    await f.lobby.maintain();assert.equal(attempt.state,'assigned');
    f.lobby.offline(target);const playing=await f.parties.current(leader);
    assert.equal(playing?.state,'playing');assert.equal(playing?.members.length,2);
    assert.equal(f.lobby.current(target).room?.id,attempt.roomId);
    await assert.rejects(f.parties.kick(leader,target.id),/party_busy/);
    await f.lobby.leave(leader,attempt.roomId!);await f.lobby.leave(target,attempt.roomId!);f.lobby.offline(target);
    assert.deepEqual((await f.parties.current(leader))?.members.map(member=>member.id),[leader.id]);
  } finally {await f.lobby.flush();await f.database.close();}
});

test('presence expiring during SQL or after an invite write rolls back sends and refreshes atomically',async()=>{
  const f=await fixture(),[leader,target]=f.accounts;
  let expireAfter:(sql:string)=>boolean=()=>false;
  const wrapped:Database={query:(sql,params)=>f.database.query(sql,params),close:()=>f.database.close(),
    transaction:work=>f.database.transaction(scoped=>work({...scoped,
      query:async <T extends Record<string,unknown>>(sql:string,params?:unknown[])=>{
        const value=await scoped.query<T>(sql,params);
        if(expireAfter(sql)){expireAfter=()=>false;f.time(f.now()+15000);}
        return value;
      }}))};
  const service=new PartyService(wrapped,f.lobby,f.now);
  try {
    f.lobby.touch(target);expireAfter=sql=>sql.startsWith('SELECT count(*) AS count FROM party_invites WHERE invitee_id');
    await assert.rejects(service.invite(leader,target.id),/party_invitee_offline/);
    assert.equal(Number((await f.database.query<{count:string}>('SELECT count(*) AS count FROM party_invites')).rows[0].count),0);
    f.lobby.touch(target);expireAfter=sql=>sql.startsWith('INSERT INTO party_invites');
    await assert.rejects(service.invite(leader,target.id),/party_invitee_offline/);
    assert.equal(Number((await f.database.query<{count:string}>('SELECT count(*) AS count FROM party_invites')).rows[0].count),0,'post-write presence failure rolls back the inserted row');
    f.lobby.touch(target);const first=await service.invite(leader,target.id);
    f.time(f.now()+5000);expireAfter=sql=>sql.startsWith('UPDATE party_invites SET created_at=');
    await assert.rejects(service.invite(leader,target.id),/party_invitee_offline/);
    assert.equal((await service.invitations(target))[0].updatedAt,first.updatedAt,'a failed refresh does not emit a new notification version');
    f.lobby.touch(target);const retried=await service.invite(leader,target.id);
    assert.equal(retried.id,first.id);assert.ok(retried.updatedAt>first.updatedAt);
  } finally {expireAfter=()=>false;await f.lobby.flush();await f.database.close();}
});

test('HTTP candidates keep offline friends visible but disabled; forged sends and stale pending resends are rejected',async()=>{
  const database=await openDatabase(undefined,'memory://');
  const {app,auth,social,lobby}=await createApp({database,roomHost:new Host(),ticketKey:key,publicRoomUrl:'ws://localhost',maintenance:false,logger:false});
  try {
    const sessions=[];
    for(const name of ['presence_http_a','presence_http_b']) {
      await auth.register(name,name,'fixture-password-123');sessions.push(await auth.login(name,'fixture-password-123'));
    }
    const [a,b]=sessions;
    await social.follow(a.account,b.account.id,true);await social.follow(b.account,a.account.id,true);
    const call=async(who:typeof a,method:'GET'|'POST',url:string,payload?:object)=>{
      const response=await app.inject({method,url,payload,headers:{authorization:`Bearer ${who.accessToken}`}});
      return {status:response.statusCode,body:response.statusCode===204?null:response.json()};
    };
    await call(a,'POST','/v1/party');
    const candidate=async()=>{const page=await call(a,'GET','/v1/social/invite-candidates?filter=friends');return page.body.players[0];};
    assert.equal((await candidate()).status,'offline');assert.equal((await candidate()).canInvite,false);
    const denied=await call(a,'POST','/v1/party/invites',{inviteeAccountId:b.account.id});
    assert.equal(denied.status,409);assert.equal(denied.body.code,'party_invitee_offline');
    await call(b,'POST','/v1/presence/heartbeat');assert.equal((await candidate()).canInvite,true);
    const sent=await call(a,'POST','/v1/party/invites',{inviteeAccountId:b.account.id});assert.equal(sent.status,200);
    lobby.offline(b.account);
    assert.equal((await candidate()).canInvite,false);
    assert.equal((await call(a,'POST','/v1/party/invites',{inviteeAccountId:b.account.id})).body.code,'party_invitee_offline');
    await call(b,'POST','/v1/presence/heartbeat');
    const room=await call(b,'POST','/v1/rooms',{mode:'free',name:'忙碌房间'});
    assert.equal((await candidate()).status,'room');assert.equal((await candidate()).canInvite,false);
    assert.equal((await call(a,'POST','/v1/party/invites',{inviteeAccountId:b.account.id})).body.code,'party_invitee_not_in_lobby');
    await call(b,'POST',`/v1/rooms/${room.body.id}/leave`);
    const queued=await call(b,'POST','/v1/matches',{mode:'free'});
    assert.equal((await candidate()).status,'matching');assert.equal((await candidate()).canInvite,false);
    assert.equal((await call(a,'POST','/v1/party/invites',{inviteeAccountId:b.account.id})).body.code,'party_invitee_not_in_lobby');
    await call(b,'POST',`/v1/matches/${queued.body.id}/cancel`);
    assert.equal((await candidate()).status,'lobby');assert.equal((await candidate()).canInvite,true);
    assert.equal((await call(a,'POST','/v1/party/invites',{inviteeAccountId:b.account.id})).body.updatedAt,sent.body.updatedAt,'the valid retry still obeys the original five-second window');
    await call(b,'POST',`/v1/party-invites/${sent.body.id}/accept`);
    assert.equal((await call(b,'POST',`/v1/party/members/${a.account.id}/kick`)).status,403);
    const kicked=await call(a,'POST',`/v1/party/members/${b.account.id}/kick`);
    assert.equal(kicked.status,200);assert.equal(kicked.body.members.length,1);
    assert.equal((await call(b,'GET','/v1/me')).body.party,null);
  } finally {await app.close();}
});
