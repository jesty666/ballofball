import test from 'node:test';
import assert from 'node:assert/strict';
import { openDatabase } from '../src/database.js';
import type { Account } from '../src/auth.js';
import { Lobby, type RoomHost } from '../src/lobby.js';
import { PartyService, ensurePartySchema, PARTY_INVITE_COOLDOWN_MS } from '../src/parties.js';
import { PlayerSocialService } from '../src/player-social.js';
import { RankService } from '../src/player-rank.js';
import { createApp } from '../src/app.js';

const key = 'community-delivery-test-key-at-least-32-characters';
class Host implements RoomHost {
  specs: any[] = []; rooms = new Map<string, any>();
  async prepare() { return {bootEpoch:'1',nonce:'1'}; }
  async provision(spec: any) { this.specs.push(structuredClone(spec)); this.rooms.set(spec.roomId,spec); }
  async exists(id: string, generation: number, requestId: string) {
    const row=this.rooms.get(id); return row?.roomGeneration===generation && row.requestId===requestId;
  }
  async reconcileOrFence(id: string, generation: number, requestId: string): Promise<'existing'|'fenced'> {
    return await this.exists(id,generation,requestId) ? 'existing' : 'fenced';
  }
  async retire() {} async remove(id: string) { this.rooms.delete(id); } async health() { return true; }
}
async function fixture(count = 8) {
  const database=await openDatabase(undefined,'memory://'),host=new Host(); let clock=10000;
  await ensurePartySchema(database);
  const accounts: Account[]=Array.from({length:count},(_,index)=>({id:`delivery-${index}`,username:`delivery_${index}`,nickname:`账号${index}`}));
  for (const a of accounts) await database.query('INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$2,$3,$4,1)',
    [a.id,a.username,a.nickname,'unused-fixture-hash']);
  const now=()=>clock,lobby=new Lobby(host,key,'ws://localhost',now,'',database);await lobby.restore();
  for (const account of accounts) lobby.touch(account);
  const parties=new PartyService(database,lobby,now);
  await parties.create(accounts[0]); // Also initializes the genuine social tables.
  const social=new PlayerSocialService(database,now);
  const mutual=async(a:Account,b:Account)=>{await social.follow(a,b.id,true);await social.follow(b,a.id,true);lobby.touch(a);lobby.touch(b);};
  return {database,host,accounts,lobby,parties,social,now,time:(value:number)=>{clock=value;},mutual};
}

test('party invitations resend after five seconds, remain idempotent inside the window and survive a service restart',async()=>{
  const f=await fixture(),[leader,target,outsider]=f.accounts;
  const advance=(value:number)=>{f.time(value);for(const account of f.accounts)f.lobby.touch(account);};
  try {
    await f.mutual(leader,target);
    const first=await f.parties.invite(leader,target.id);
    assert.equal(first.resendAvailableAt,first.createdAt+PARTY_INVITE_COOLDOWN_MS);
    assert.equal(first.updatedAt,first.createdAt);assert.equal(first.inviterRankLabel,'青铜');
    const retries=await Promise.all(Array.from({length:8},()=>f.parties.invite(leader,target.id)));
    for(const retry of retries)assert.deepEqual(retry,first);
    advance(first.createdAt+4999);assert.deepEqual(await f.parties.invite(leader,target.id),first);
    advance(first.createdAt+5000);const resend=await f.parties.invite(leader,target.id);
    assert.equal(resend.id,first.id);assert.equal(resend.updatedAt,first.updatedAt+5000);
    assert.equal(resend.createdAt,resend.updatedAt);assert.equal(resend.expiresAt,resend.createdAt+120000);
    assert.deepEqual(await f.parties.invitations(target),[resend]);
    assert.deepEqual(await f.parties.invitations(leader,'outgoing'),[resend]);
    assert.deepEqual(await f.parties.invitations(outsider),[]);
    const restarted=new PartyService(f.database,f.lobby,f.now);
    assert.deepEqual(await restarted.invite(leader,target.id),resend);
    assert.equal(Number((await f.database.query<{count:string}>('SELECT count(*) AS count FROM party_invites')).rows[0].count),1);
    await f.parties.reject(target,resend.id);
    await assert.rejects(f.parties.reject(target,resend.id),/party_invite_expired/);
    await assert.rejects(f.parties.accept(target,resend.id),/party_invite_expired/);
    await assert.rejects(f.parties.invite(leader,target.id),/party_invite_cooldown/);
    advance(resend.resendAvailableAt);const fresh=await f.parties.invite(leader,target.id);
    assert.notEqual(fresh.id,resend.id);assert.equal((await f.parties.invitations(target)).length,1);
    await assert.rejects(f.parties.accept(target,resend.id),/party_invite_expired/);
    await assert.rejects(f.parties.accept(outsider,fresh.id),/party_invite_forbidden/);
    await f.social.follow(target,leader.id,false);
    advance(fresh.resendAvailableAt);f.lobby.touch(target);await assert.rejects(f.parties.invite(leader,target.id),/party_friend_required/);
    await f.social.follow(target,leader.id,true);
    advance(fresh.expiresAt);await assert.rejects(f.parties.accept(target,fresh.id),/party_invite_expired/);
    assert.equal((await f.parties.invitations(target)).length,0);
    f.lobby.touch(target);const afterExpiry=await f.parties.invite(leader,target.id);assert.notEqual(afterExpiry.id,fresh.id);
    // Filling all real seats cannot be bypassed by resending an old pending invite.
    for(const member of f.accounts.slice(3,7)) {
      await f.mutual(leader,member);const invitation=await f.parties.invite(leader,member.id);await f.parties.accept(member,invitation.id);
    }
    advance(afterExpiry.resendAvailableAt);await assert.rejects(f.parties.invite(leader,target.id),/party_full/);
    await assert.rejects(f.parties.accept(target,afterExpiry.id),/party_full/);
  } finally {await f.lobby.flush();await f.database.close();}
});

test('custom room and solo queue labels persist through restart without changing account or presence names',async()=>{
  const f=await fixture(),[a,b]=f.accounts;
  try {
    const room=f.lobby.create(a,'teams','自建房',true,'  本轮甲  ');
    f.lobby.join(b,room.id,1,'本轮乙');await f.lobby.flush();
    assert.deepEqual(f.lobby.get(room.id).members.map(m=>m.nickname),['本轮甲','本轮乙']);
    assert.equal(a.nickname,'账号0');assert.equal(b.nickname,'账号1');
    assert.equal(f.lobby.online(0,20,'账号').players.some(p=>p.nickname==='账号0'),true);
    const recovered=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database);await recovered.restore();
    assert.deepEqual(recovered.get(room.id).members.map(m=>m.nickname),['本轮甲','本轮乙']);
    recovered.ready(a,room.id,true);recovered.ready(b,room.id,true);await recovered.start(a,room.id);await recovered.flush();
    assert.deepEqual(f.host.specs[0].members.map((m:any)=>m.nickname),['本轮甲','本轮乙']);
    await f.database.query('UPDATE accounts SET nickname=$1 WHERE id=$2',['后来改的账号昵称',a.id]);
    const running=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database);await running.restore();
    assert.equal(running.get(room.id).members[0].nickname,'本轮甲','fixed authority roster wins over later profile edits');
    await running.leave(a,room.id);await running.leave(b,room.id);await running.flush();
    const queued=running.match(a,'free','独立自由昵称');await running.flush();
    assert.equal(queued.members?.[0].nickname,'账号0');assert.equal(queued.members?.[0].roundNickname,'独立自由昵称');
    const restored=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database);await restored.restore();
    assert.equal(restored.current(a).match?.members?.[0].roundNickname,'独立自由昵称');
    assert.equal(restored.current(a).match?.members?.[0].nickname,'后来改的账号昵称','profile comes from trusted account, label from queue snapshot');
    f.time(f.now()+30000);restored.touch(a);await restored.maintain();
    assert.equal(f.host.specs.at(-1).members[0].nickname,'独立自由昵称');
    assert.equal(a.username,'delivery_0');assert.equal(a.nickname,'账号0');
    assert.throws(()=>restored.create(f.accounts[7],'free','无效昵称',true,'  '),/invalid_round_nickname/);
    assert.throws(()=>restored.match(f.accounts[7],'free','x\ny'),/invalid_round_nickname/);
  } finally {await f.lobby.flush();await f.database.close();}
});

test('new nickname limits cover room, match and party writes while old room and queue labels still recover',async()=>{
  const f=await fixture(),[a,b]=f.accounts;
  const allowed='甲'.repeat(14),tooLong='甲'.repeat(15),legacy='旧'.repeat(24);
  try {
    const room=f.lobby.create(a,'free','长度验证',true,allowed);await f.lobby.flush();
    assert.equal(f.lobby.get(room.id).members[0].nickname,allowed);
    assert.throws(()=>f.lobby.create(b,'free','拒绝超长',true,tooLong),/invalid_round_nickname/);
    assert.throws(()=>f.lobby.join(b,room.id,0,tooLong),/invalid_round_nickname/);
    assert.throws(()=>f.lobby.match(b,'free',tooLong),/invalid_round_nickname/);
    await assert.rejects(f.parties.nickname(a,tooLong),/invalid_round_nickname/);
    assert.equal((await f.parties.current(a))?.members[0].roundNickname,'账号0');

    // Genuine old-format persisted data, not newly accepted over-limit input.
    await f.database.query('UPDATE lobby_members SET round_nickname=$1 WHERE room_id=$2 AND account_id=$3',[legacy,room.id,a.id]);
    const queued=f.lobby.match(b,'free',allowed);await f.lobby.flush();
    await f.database.query('UPDATE match_attempts SET group_members=$1 WHERE id=$2',[
      JSON.stringify([{...b,roundNickname:legacy}]),queued.id]);
    const restored=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database);await restored.restore();
    assert.equal(restored.get(room.id).members[0].nickname,legacy);
    assert.equal(restored.current(b).match?.members?.[0].roundNickname,legacy);
    f.time(f.now()+30000);restored.touch(b);await restored.maintain();await restored.flush();
    assert.equal(f.host.specs.at(-1).members[0].nickname,legacy,'queued labels must retain their identity through authority assignment');
  } finally {await f.lobby.flush();await f.database.close();}
});

test('each team member owns an idle round nickname and the complete immutable roster survives queue recovery',async()=>{
  const f=await fixture(),[leader,member]=f.accounts;
  try {
    await f.parties.create(leader,'队长本轮名');await f.parties.create(member,'原单人名');await f.mutual(leader,member);
    const invite=await f.parties.invite(leader,member.id);
    f.time(invite.resendAvailableAt);const refreshed=await f.parties.invite(leader,member.id);
    assert.equal(refreshed.id,invite.id);assert.ok(refreshed.updatedAt>invite.updatedAt);
    const accepted=await f.parties.accept(member,invite.id,'成员本轮名');
    assert.equal(accepted.party.members.length,2);
    const duplicate=await f.parties.accept(member,invite.id,'重试不改昵称');
    assert.equal(duplicate.party.members.length,2);assert.equal(duplicate.party.members[1].roundNickname,'成员本轮名');
    await assert.rejects(f.parties.reject(member,invite.id),/party_invite_expired/);
    await f.parties.nickname(member,'成员更新名');
    const attempt=await f.parties.match(leader,'队长匹配名');
    assert.deepEqual(attempt.members?.map(m=>[m.username,m.nickname,m.roundNickname]),[
      ['delivery_0','账号0','队长匹配名'],['delivery_1','账号1','成员更新名']]);
    await assert.rejects(f.parties.nickname(member,'不能改队列'),/party_busy/);
    assert.equal((await f.parties.match(leader,'重试不可重写固定队列')).id,attempt.id);
    assert.equal(attempt.members?.[0].roundNickname,'队长匹配名');
    await f.lobby.flush();const restored=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database);await restored.restore();
    const service=new PartyService(f.database,restored,f.now);restored.touch(leader);restored.touch(member);
    assert.deepEqual((await service.current(member))?.members.map(m=>m.roundNickname),['队长匹配名','成员更新名']);
    f.time(f.now()+30000);restored.touch(leader);restored.touch(member);await restored.maintain();
    assert.deepEqual(f.host.specs[0].members.map((m:any)=>m.nickname),['队长匹配名','成员更新名']);
    assert.equal((await f.database.query<Account>('SELECT id,username,nickname FROM accounts WHERE id=$1',[member.id])).rows[0].nickname,'账号1');
    assert.equal(member.nickname,'账号1');
  } finally {await f.lobby.flush();await f.database.close();}
});

test('global ranking pages use real cumulative awards with stable ties, public identifiers and bounded pagination',async()=>{
  const f=await fixture(4),ranks=new RankService(f.database);
  try {
    for(const a of f.accounts.slice(0,2))for(let i=0;i<5;i++)await ranks.award({roomId:`RANK-${a.id}-${i}`,roomGeneration:1,
      requestId:`request-${i}`,accountId:a.id,mode:'free',source:'matchmaking',outcome:'finished',rank:1});
    await ranks.award({roomId:'RANK-LOW',roomGeneration:1,requestId:'low',accountId:f.accounts[2].id,
      mode:'free',source:'matchmaking',outcome:'finished',rank:60});
    const first=await ranks.leaderboard(0,2),second=await ranks.leaderboard(2,2);
    assert.equal(first.total,4);assert.equal(first.limit,2);assert.deepEqual(first.players.map(p=>p.accountId),['delivery-0','delivery-1']);
    assert.deepEqual(first.players.map(p=>[p.position,p.rankPoints,p.rankLabel]),[[1,5,'白银 · 2星'],[2,5,'白银 · 2星']]);
    assert.deepEqual(second.players.map(p=>[p.position,p.rankPoints,p.rankLabel]),[[3,1,'青铜 · 1星'],[4,0,'青铜']]);
    assert.equal((await ranks.leaderboard(100,10)).players.length,0);
    assert.equal(new Set([...first.players,...second.players].map(p=>p.accountId)).size,4);
    for(const player of [...first.players,...second.players])assert.deepEqual(Object.keys(player).sort(),
      ['position','accountId','username','nickname','rankPoints','rankLabel','rank'].sort());
    for(const [offset,limit] of [[-1,1],[0,0],[0,21],[1.5,10],[1000001,10]])await assert.rejects(ranks.leaderboard(offset,limit),/invalid_rank_pagination/);
  } finally {await f.lobby.flush();await f.database.close();}
});

test('HTTP contracts retain bodyless party calls while nickname, invitation metadata and ranking profiles work',async()=>{
  const database=await openDatabase(undefined,'memory://'),host=new Host();
  const {app,auth,social}=await createApp({database,roomHost:host,ticketKey:key,publicRoomUrl:'ws://localhost',maintenance:false,logger:false});
  try {
    const sessions=[];
    for(const name of ['delivery_http_a','delivery_http_b','delivery_http_c']) {
      await auth.register(name,'账号'+name.slice(-1),'fixture-password-123');sessions.push(await auth.login(name,'fixture-password-123'));
    }
    const [a,b,c]=sessions;
    const call=async(who:typeof a,method:'GET'|'POST',url:string,payload?:object)=>{
      const response=await app.inject({method,url,payload,headers:{authorization:`Bearer ${who.accessToken}`}});
      return {status:response.statusCode,body:response.statusCode===204?null:response.json()};
    };
    assert.equal((await app.inject({method:'GET',url:'/v1/rankings'})).statusCode,401);
    assert.equal((await call(a,'GET','/v1/rankings?limit=21')).status,400);
    assert.equal((await call(a,'POST','/v1/party')).status,200,'old bodyless caller remains valid');
    assert.equal((await call(b,'POST','/v1/party',{nickname:'成员开局名'})).status,200);
    await social.follow(a.account,b.account.id,true);await social.follow(b.account,a.account.id,true);
    const sent=await call(a,'POST','/v1/party/invites',{inviteeAccountId:b.account.id});
    assert.equal(sent.status,200);assert.equal(sent.body.resendAvailableAt,sent.body.createdAt+5000);
    assert.equal(sent.body.inviterRankLabel,'青铜');
    assert.equal((await call(a,'GET','/v1/party-invites?direction=outgoing')).body.invites[0].id,sent.body.id);
    assert.equal((await call(b,'GET','/v1/party-invites')).body.invites[0].id,sent.body.id);
    assert.equal((await call(c,'GET','/v1/party-invites?direction=outgoing')).body.invites.length,0);
    const accepted=await call(b,'POST',`/v1/party-invites/${sent.body.id}/accept`,{nickname:'受邀成员名'});
    assert.equal(accepted.status,200);assert.equal(accepted.body.party.members.find((m:any)=>m.accountId===b.account.id).roundNickname,'受邀成员名');
    assert.equal((await call(b,'POST','/v1/party/nickname',{nickname:'成员编辑名'})).status,200);
    const team=await call(a,'POST','/v1/party/match');assert.equal(team.status,200,'legacy bodyless match stays valid');
    assert.equal((await call(b,'POST','/v1/party/nickname',{nickname:'队列禁改'})).status,409);
    await call(a,'POST',`/v1/matches/${team.body.id}/cancel`);
    const room=await call(a,'POST','/v1/rooms',{mode:'teams',name:'测试自建',nickname:'房主本轮名'});
    assert.equal(room.status,200);assert.equal(room.body.members[0].nickname,'房主本轮名');
    const joined=await call(b,'POST',`/v1/rooms/${room.body.id}/join`,{team:1,nickname:'入房本轮名'});
    assert.equal(joined.status,200);assert.equal(joined.body.members.find((m:any)=>m.accountId===b.account.id).nickname,'入房本轮名');
    const me=await call(a,'GET','/v1/me');assert.equal(me.body.account.nickname,'账号a');assert.equal(me.body.account.username,'delivery_http_a');
    const board=await call(c,'GET','/v1/rankings?offset=0&limit=2');assert.equal(board.status,200);assert.equal(board.body.total,3);
    const target=board.body.players.find((p:any)=>p.accountId!==c.account.id);
    const profile=await call(c,'GET',`/v1/social/players/${target.accountId}/profile`);
    assert.equal(profile.status,200);assert.equal(profile.body.accountId,target.accountId);assert.equal(profile.body.isSummaryOnly,true);
    assert.equal((await call(c,'GET',`/v1/players/${target.accountId}/history`)).status,403);
    await social.follow(a.account,c.account.id,true);await social.follow(c.account,a.account.id,true);
    const roomInvite=await call(a,'POST',`/v1/rooms/${room.body.id}/invites`,{inviteeAccountId:c.account.id,team:2});
    assert.equal(roomInvite.status,200);
    assert.equal((await call(c,'POST',`/v1/room-invites/${roomInvite.body.id}/accept`,{nickname:'  '})).status,400);
    const invited=await call(c,'POST',`/v1/room-invites/${roomInvite.body.id}/accept`,{nickname:'邀请入房本轮名'});
    assert.equal(invited.status,200);assert.equal(invited.body.room.members.find((m:any)=>m.accountId===c.account.id).nickname,'邀请入房本轮名');
    await call(c,'POST',`/v1/rooms/${room.body.id}/leave`);
    assert.equal((await call(c,'POST','/v1/matches',{mode:'free',nickname:'  '})).status,400);
    const free=await call(c,'POST','/v1/matches',{mode:'free',nickname:'自由本轮名'});
    assert.equal(free.status,200);assert.equal(free.body.members[0].roundNickname,'自由本轮名');
  } finally {await app.close();}
});
