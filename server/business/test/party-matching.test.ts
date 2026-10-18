import { RankService } from '../src/player-rank.js';
import test from 'node:test';
import assert from 'node:assert/strict';
import { openDatabase } from '../src/database.js';
import type { Database } from '../src/database.js';
import { Lobby, RoomHost } from '../src/lobby.js';
import { PartyService, ensurePartySchema } from '../src/parties.js';
import { Account, ApiError } from '../src/auth.js';

class Host implements RoomHost {
  specs: any[] = []; rooms = new Map<string, any>(); gate?: Promise<void>;
  async prepare() { return {bootEpoch:'1',nonce:'1'}; }
  async provision(spec: any) { await this.gate; this.specs.push(spec); this.rooms.set(spec.roomId, spec); }
  async reconcileOrFence(id: string, generation: number, requestId: string): Promise<'existing'|'fenced'> {
    return await this.exists(id,generation,requestId) ? 'existing' : 'fenced';
  }
  async exists(id: string, generation: number, requestId: string) { const spec=this.rooms.get(id); return spec?.roomGeneration===generation&&spec.requestId===requestId; }
  async retire() {} async health() { return true; } async remove(id: string) { this.rooms.delete(id); }
}
const key='party-focused-test-key-with-at-least-32-characters';
async function fixture(count=8) {
  const database=await openDatabase(undefined,'memory://'), host=new Host(); let now=10000;
  await ensurePartySchema(database);
  const accounts: Account[]=Array.from({length:count},(_,index)=>({id:`party-account-${index}`,username:`partyuser${index}`,nickname:`玩家${index}`}));
  for (const account of accounts) await database.query('INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$2,$3,$4,1)',
    [account.id,account.username,account.nickname,'unused']);
  const lobby=new Lobby(host,key,'ws://localhost',()=>now,'',database); await lobby.restore();
  for (const account of accounts) lobby.touch(account);
  const parties=new PartyService(database,lobby,()=>now);
  return {database,host,accounts,lobby,parties,time:(value:number)=>{now=value;},now:()=>now};
}
async function friends(database: Database,first: Account,second: Account) {
  await database.query(`INSERT INTO friendships(id,requester_id,addressee_id,status,created_at,updated_at) VALUES($1,$2,$3,'accepted',1,1)`,
    [`${first.id}-${second.id}`,first.id,second.id]);
}
function searchFor(f: Awaited<ReturnType<typeof fixture>>,milliseconds:number) {
  f.time(f.now()+milliseconds);for(const account of f.accounts)f.lobby.touch(account);
}
async function group(f: Awaited<ReturnType<typeof fixture>>, accounts: Account[]) {
  const party=await f.parties.create(accounts[0]);
  for (const member of accounts.slice(1)) { await friends(f.database,accounts[0],member); const invite=await f.parties.invite(accounts[0],member.id); await f.parties.accept(member,invite.id); }
  return party.id;
}

async function rank(f: Awaited<ReturnType<typeof fixture>>,account: Account,points:number,version=2) {
  const ranks=new RankService(f.database);await ranks.get(account.id);
  const value=version===1?61:points;
  await f.database.query('UPDATE player_rank_seasons SET points=$2,peak_points=GREATEST(peak_points,$2) WHERE account_id=$1',[account.id,value]);
}

test('AI derives from highest member rank, ignores former manual choice, freezes queues and re-evaluates next match',async()=>{
  const f=await fixture(3);const [captain,member]=f.accounts;
  try {
    const id=await group(f,[captain,member]);
    await f.database.query('UPDATE parties SET ai_difficulty=3 WHERE id=$1',[id]);
    assert.equal((await f.parties.current(captain))?.aiDifficulty,1,'stored manual choice must not override ranks');
    for(const [points,level] of [[24,1],[25,2],[43,2],[60,2],[61,3],[79,3]]) {
      await rank(f,member,points);assert.equal((await f.parties.current(captain))?.aiDifficulty,level);
    }
    const queued=await f.parties.match(captain);assert.equal(queued.aiDifficulty,3);
    await rank(f,member,0);
    assert.equal((await f.parties.current(member))?.aiDifficulty,3,'queued level must stay frozen');
    assert.equal(f.lobby.matchStatus(captain,queued.id).aiDifficulty,3);
    await f.lobby.flush();
    assert.equal((await f.database.query<{ai_difficulty:number}>('SELECT ai_difficulty FROM match_attempts WHERE id=$1',[queued.id])).rows[0].ai_difficulty,3);
    const restarted=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database);await restarted.restore();
    for(const account of f.accounts)restarted.touch(account);
    const parties=new PartyService(f.database,restarted,f.now);
    assert.equal(restarted.current(member).match?.aiDifficulty,3);
    assert.equal((await parties.current(member))?.aiDifficulty,3);
    await parties.cancel(captain);assert.equal((await parties.current(captain))?.aiDifficulty,1);
    await parties.leave(captain);const promoted=(await parties.current(member))!;
    assert.equal(promoted.leaderId,member.id);assert.equal(promoted.aiDifficulty,1);
    await rank(f,member,45);assert.equal((await parties.match(member)).aiDifficulty,2);
    await restarted.flush();
  } finally {await f.lobby.flush();await f.database.close();}
});

test('Team queues count and match humans only within rank-derived difficulty',async()=>{
  const f=await fixture(6);
  try {
    const levels=[1,1,2,2,3,3],points=[0,24,25,60,61,79];const attempts=[];
    for(let i=0;i<f.accounts.length;i++) {
      await rank(f,f.accounts[i],points[i]);const party=await f.parties.create(f.accounts[i]);
      assert.equal(party.aiDifficulty,levels[i]);attempts.push(await f.parties.match(f.accounts[i]));
    }
    for(const attempt of attempts)assert.equal(attempt.queuedPlayers,2);
    searchFor(f,9999);await f.lobby.maintain();assert.equal(f.host.specs.length,0);
    searchFor(f,1);await f.lobby.maintain();assert.equal(f.host.specs.length,3);
    for(const spec of f.host.specs) {
      assert.equal(spec.members.length,2);assert.equal(spec.players,40);
      const indices=spec.members.map((m:any)=>f.accounts.findIndex(a=>a.id===m.accountId));
      assert.ok(indices.every((i:number)=>levels[i]===spec.aiDifficulty));
    }
    await f.lobby.flush();const restart=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database);await restart.restore();
    for(const spec of f.host.specs)assert.equal(restart.get(spec.roomId).aiDifficulty,spec.aiDifficulty);
    await restart.flush();
  } finally {await f.lobby.flush();await f.database.close();}
});

test('Other rank pools do not bypass the 20-second solo AI fallback',async()=>{
  const f=await fixture(3);
  try {
    for(let i=0;i<3;i++) {
      await rank(f,f.accounts[i],[0,25,61][i]);await f.parties.create(f.accounts[i]);await f.parties.match(f.accounts[i]);
    }
    searchFor(f,19999);await f.lobby.maintain();assert.equal(f.host.specs.length,0);
    searchFor(f,1);await f.lobby.maintain();assert.equal(f.host.specs.length,3);
    assert.deepEqual(f.host.specs.map(spec=>spec.aiDifficulty).sort(),[1,2,3]);
    assert.ok(f.host.specs.every(spec=>spec.members.length===1));
  } finally {await f.lobby.flush();await f.database.close();}
});

test('Custom team start uses the highest human rank and preserves the resulting room on restore',async()=>{
  const f=await fixture(2);const [host,guest]=f.accounts;
  try {
    await rank(f,guest,70);
    const room=f.lobby.create(host,'teams','Rank custom room');f.lobby.join(guest,room.id,2);
    f.lobby.ready(host,room.id,true);f.lobby.ready(guest,room.id,true);
    await f.lobby.start(host,room.id);assert.equal(f.host.specs[0].aiDifficulty,3);
    await rank(f,guest,0);await f.lobby.flush();
    const restored=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database);await restored.restore();
    assert.equal(restored.get(room.id).aiDifficulty,3,'running room strength changed after rank update');
    await restored.flush();
  } finally {await f.lobby.flush();await f.database.close();}
});

test('Persistent party invites only friends, owns five seats, never creates a custom room, and enforces leader authority',async()=>{
  const f=await fixture(); const [leader,member,outsider]=f.accounts;
  try {
    const party=await f.parties.create(leader); assert.equal(party.state,'idle'); assert.equal(party.capacity,5); assert.equal(f.lobby.list().length,0);
    await assert.rejects(f.parties.invite(leader,member.id),/party_friend_required/);
    await friends(f.database,leader,member); const invite=await f.parties.invite(leader,member.id);
    await assert.rejects(f.parties.accept(outsider,invite.id),/party_invite_forbidden/);
    const accepted=await f.parties.accept(member,invite.id); assert.equal(accepted.party.members.length,2);
    assert.equal((await f.parties.accept(member,invite.id)).party.members.length,2,'retry must not duplicate member');
    await assert.rejects(f.parties.match(member),/party_leader_only/);
    await assert.rejects(f.parties.invite(member,outsider.id),/party_leader_only/);
    assert.equal(f.lobby.list().length,0);
    const match=await f.parties.match(leader);
    assert.equal(match.hasPopulation,true); assert.equal(match.queuedPlayers,2); assert.equal(match.targetPlayers,40); assert.equal(match.matchedPlayers,0);
    assert.equal(f.lobby.current(member).match?.id,match.id); assert.equal((await f.parties.current(member))?.state,'matching');
    await assert.rejects(f.parties.leave(member),/party_busy/);
    await assert.rejects(f.parties.cancel(member),/party_leader_only/);
    await assert.rejects(f.parties.invite(leader,outsider.id),/party_busy/);
    assert.throws(()=>f.lobby.create(member,'free','绕过队列'),/already_matching/);
    assert.equal((await f.parties.cancel(leader,match.id)).state,'cancelled');
    assert.equal(f.lobby.current(member).match,null); assert.equal((await f.parties.current(member))?.state,'idle');
    const [row]=(await f.database.query<{count:string}>('SELECT count(*) AS count FROM match_attempts')).rows;
    assert.equal(Number(row.count),1,'whole party is one durable lifecycle');
    await f.parties.leave(leader); const remaining=await f.parties.current(member); assert.equal(remaining?.leaderId,member.id);
    assert.equal(remaining?.members.length,1);
  } finally { await f.lobby.flush(); await f.database.close(); }
});

test('Eight full parties match atomically into eight distinct five-player teams; overflow stays a real queue',async()=>{
  const f=await fixture(41);
  try {
    const attempts=[];
    for (let index=0;index<8;index++) { const members=f.accounts.slice(index*5,index*5+5); await group(f,members); attempts.push(await f.parties.match(members[0])); }
    const overflow=await f.parties.match(f.accounts[40]);
    assert.equal(overflow.queuedPlayers,41); assert.equal(overflow.targetPlayers,40);
    searchFor(f,15000);
    await f.lobby.maintain();
    assert.equal(f.host.specs.length,1); const spec=f.host.specs[0]; assert.equal(spec.players,40); assert.equal(spec.members.length,40);
    const room=f.lobby.get(spec.roomId); assert.equal(room.matched,true); assert.equal(room.capacity,40);
    assert.equal(new Set(room.members.map(member=>member.playerSlot)).size,40);
    for (let index=0;index<8;index++) {
      assert.equal(attempts[index].state,'assigned'); assert.equal(attempts[index].matchedPlayers,40);
      const own=room.members.filter(member=>f.accounts.slice(index*5,index*5+5).some(account=>account.id===member.accountId));
      assert.equal(own.length,5); assert.equal(new Set(own.map(member=>member.team)).size,1); assert.equal(own[0].team,index+1);
    }
    assert.equal(overflow.state,'queued'); assert.equal(overflow.queuedPlayers,1); assert.equal(overflow.matchedPlayers,0);
    searchFor(f,15000); await f.lobby.maintain();
    assert.equal(overflow.state,'assigned'); assert.equal(f.host.specs[1].members.length,1); assert.equal(overflow.matchedPlayers,1);
    assert.equal((await f.parties.current(f.accounts[1]))?.state,'playing');
    await assert.rejects(f.parties.leave(f.accounts[1]),/party_busy/);
  } finally { await f.lobby.flush(); await f.database.close(); }
});

test('Recovered queued parties cancel durably and drop offline idle members without manufacturing presence',async()=>{
  const f=await fixture(); const members=f.accounts.slice(0,3);
  try {
    await group(f,members); const attempt=await f.parties.match(members[0]); await f.lobby.flush();
    const recovered=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database); await recovered.restore(); await recovered.flush();
    const service=new PartyService(f.database,recovered,f.now);
    const current=await service.current(members[2]);
    assert.deepEqual(current?.members.map(member=>member.id),[members[2].id]);assert.equal(current?.leaderId,members[2].id);
    assert.equal(recovered.current(members[2]).match,null);
    assert.equal(recovered.presenceOf(members[0].id).status,'offline','system cancellation cannot revive the old captain');
    await recovered.maintain(); assert.equal(f.host.specs.length,0,'restart must not pretend party leader is online');
    assert.equal((await f.database.query<{state:string}>('SELECT state FROM match_attempts WHERE id=$1',[attempt.id])).rows[0].state,'cancelled');
    const again=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database); await again.restore(); await again.flush();
    for (const member of members) assert.equal(again.current(member).match,null);
    assert.equal((await new PartyService(f.database,again,f.now).current(members[2]))?.state,'idle');
    const custom=again.create(members[0],'teams','自建房'); await again.flush(); assert.equal(custom.matched,false);
    const customRestart=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database); await customRestart.restore();
    assert.equal(customRestart.get(custom.id).matched,false);
  } finally { await f.database.close(); }
});

test('Assignment cannot split a party when cancel races the creating host POST; member status is shared',async()=>{
  const f=await fixture(); const members=f.accounts.slice(0,2); let release!:()=>void;
  try {
    await group(f,members); const attempt=await f.parties.match(members[0]);
    searchFor(f,30000);f.host.gate=new Promise<void>(resolve=>{release=resolve;}); const maintenance=f.lobby.maintain();
    for(let poll=0;attempt.state!=='assigning'&&poll<50;poll++) await new Promise(resolve=>setTimeout(resolve,2));
    assert.equal(attempt.state,'assigning'); assert.equal((await f.parties.cancel(members[0])).state,'assigning');
    await assert.rejects(f.parties.leave(members[1]),/party_busy/); release(); await maintenance;
    assert.equal(attempt.state,'assigned'); assert.equal(f.lobby.matchStatus(members[1],attempt.id).id,attempt.id);
    assert.equal(f.host.specs[0].members.length,2); assert.equal(new Set(f.lobby.get(attempt.roomId!).members.map(member=>member.team)).size,1);
    await f.lobby.leave(members[0],attempt.roomId!); assert.equal((await f.parties.current(members[0]))?.state,'playing','remaining member keeps original party locked');
    await assert.rejects(f.parties.match(members[0]),/party_busy/);
    await f.lobby.leave(members[1],attempt.roomId!); assert.equal((await f.parties.current(members[1]))?.state,'idle');
    const requeued=await f.parties.match(members[0]); assert.notEqual(requeued.id,attempt.id); assert.equal(requeued.queuedPlayers,2);
  } finally { release?.(); await f.lobby.flush(); await f.database.close(); }
});

test('Whole-party timeout, invitation expiry/capacity and leader change are durable and bounded',async()=>{
  const f=await fixture();
  try {
    await group(f,f.accounts.slice(0,5));
    await assert.rejects(f.parties.invite(f.accounts[0],f.accounts[5].id),/party_full/);
    const attempt=await f.parties.match(f.accounts[0]); searchFor(f,120001); await f.lobby.maintain();
    assert.equal(attempt.state,'expired'); for(const member of f.accounts.slice(0,5)) assert.equal(f.lobby.current(member).match,null);
    await f.parties.leave(f.accounts[4]); await friends(f.database,f.accounts[0],f.accounts[5]);
    f.lobby.touch(f.accounts[5]);
    const invite=await f.parties.invite(f.accounts[0],f.accounts[5].id); searchFor(f,120001);
    await assert.rejects(f.parties.accept(f.accounts[5],invite.id),/party_invite_expired/);
    assert.equal((await f.parties.invitations(f.accounts[5])).length,0);
    await f.parties.leave(f.accounts[0]); assert.equal((await f.parties.current(f.accounts[1]))?.leaderId,f.accounts[1].id);
    f.time(f.now()+86400001); assert.equal(await f.parties.current(f.accounts[1]),null,'idle party retention must reclaim SQL rows');
    assert.equal(Number((await f.database.query<{count:string}>('SELECT count(*) AS count FROM party_invites')).rows[0].count),0);
  } finally { await f.lobby.flush(); await f.database.close(); }
});

test('A failed roster SQL commit returns service failure, does not poison the gate, and cannot falsely add a member',async()=>{
  const f=await fixture(); let fail=false;
  const wrapped: Database={query:(sql,params)=>f.database.query(sql,params),close:()=>f.database.close(),transaction:work=>f.database.transaction(database=>work({
    ...database,query:(sql,params)=>{if(fail&&sql.startsWith('INSERT INTO party_members')){fail=false;return Promise.reject(new Error('private database failure'));}return database.query(sql,params);}
  }))};
  const parties=new PartyService(wrapped,f.lobby,f.now);
  try {
    await parties.create(f.accounts[0]); await friends(f.database,f.accounts[0],f.accounts[1]);
    const invite=await parties.invite(f.accounts[0],f.accounts[1].id); fail=true;
    await assert.rejects(parties.accept(f.accounts[1],invite.id),error=>error instanceof ApiError&&error.status===503&&error.code==='party_persistence_unavailable');
    assert.equal(await parties.current(f.accounts[1]),null); assert.equal((await parties.current(f.accounts[0]))?.members.length,1);
    assert.equal((await parties.accept(f.accounts[1],invite.id)).party.members.length,2);
  } finally { await f.lobby.flush(); await f.database.close(); }
});

test('An idle solo party can accept a friend invite atomically; a real group or matching solo is never silently dissolved',async()=>{
  const f=await fixture(); const [leader,solo,groupLeader,groupMember,busy]=f.accounts;
  try {
    await f.parties.create(leader); const old=await f.parties.create(solo); await friends(f.database,leader,solo);
    const invite=await f.parties.invite(leader,solo.id); const accepted=await f.parties.accept(solo,invite.id);
    assert.equal(accepted.party.members.length,2); assert.notEqual(accepted.party.id,old.id);
    assert.equal((await f.database.query('SELECT id FROM parties WHERE id=$1',[old.id])).rows.length,0);
    assert.equal((await f.parties.current(solo))?.id,accepted.party.id);
    await group(f,[groupLeader,groupMember]); await friends(f.database,leader,groupLeader);
    await assert.rejects(f.parties.invite(leader,groupLeader.id),/already_in_party/);
    assert.equal((await f.parties.current(groupMember))?.members.length,2);
    await f.parties.create(busy); await friends(f.database,leader,busy);
    const pending=await f.parties.invite(leader,busy.id); await f.parties.match(busy);
    await assert.rejects(f.parties.accept(busy,pending.id),/already_matching/);
    assert.equal((await f.parties.current(busy))?.members.length,1); assert.equal((await f.parties.current(leader))?.members.length,2);
  } finally { await f.lobby.flush(); await f.database.close(); }
});

test('Party terminal intent vetoes an older member queue even when the leader has a newer solo terminal row',async()=>{
  const f=await fixture(); const [leader,member]=f.accounts;
  try {
    await group(f,[leader,member]);
    await f.database.query(`INSERT INTO match_attempts(id,account_id,mode,state,version,created_at) VALUES('stale-member',$1,'free','queued',1,1)`,[member.id]);
    const whole=await f.parties.match(leader); await f.parties.cancel(leader,whole.id);
    f.time(f.now()+1); const latest=f.lobby.match(leader,'free'); f.lobby.cancel(leader,latest.id); await f.lobby.flush();
    const restored=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database); await restored.restore(); await restored.flush();
    assert.equal(restored.current(member).match,null); assert.equal(restored.matchStatus(member,'stale-member').state,'expired');
    assert.equal(restored.current(leader).match,null);
  } finally { await f.database.close(); }
});

test('A matched party restores the same authority and same team without creating another room, and keeps its lock until everybody leaves',async()=>{
  const f=await fixture(); const members=f.accounts.slice(0,3);
  try {
    await group(f,members); const attempt=await f.parties.match(members[0]); searchFor(f,30000);await f.lobby.maintain();
    await f.lobby.leave(members[0],attempt.roomId!); await f.lobby.flush();
    const recovered=new Lobby(f.host,key,'ws://localhost',f.now,'',f.database); await recovered.restore(); await recovered.flush();
    const service=new PartyService(f.database,recovered,f.now), party=await service.current(members[0]);
    assert.equal(party?.state,'playing'); assert.equal(party?.match?.id,attempt.id); assert.equal(party?.members.length,3);
    assert.equal(recovered.current(members[0]).match,null); assert.equal(recovered.current(members[1]).match?.id,attempt.id);
    assert.equal(recovered.get(attempt.roomId!).matched,true); assert.equal(f.host.specs.length,1);
    await assert.rejects(service.leave(members[0]),/party_busy/);
    assert.equal(new Set(recovered.get(attempt.roomId!).members.map(member=>member.team)).size,1);
    for(const member of members.slice(1)) await recovered.leave(member,attempt.roomId!);
    await recovered.flush(); assert.equal((await service.current(members[0]))?.state,'idle');
  } finally { await f.database.close(); }
});

test('A failed group cancellation cannot be followed by a successful roster mutation until its durable write recovers',async()=>{
  const f=await fixture(); const members=f.accounts.slice(0,2); let fail=false;
  const database: Database={query:(sql,params)=>fail&&sql.startsWith('INSERT INTO match_attempts')?Promise.reject(new Error('disk write fail')):f.database.query(sql,params),
    transaction:work=>f.database.transaction(work),close:()=>f.database.close()};
  const lobby=new Lobby(f.host,key,'ws://localhost',f.now,'',database); await lobby.restore();
  const parties=new PartyService(database,lobby,f.now);
  try {
    await parties.create(members[0]); await friends(f.database,members[0],members[1]);
    lobby.touch(members[0]);
    lobby.touch(members[1]);
    await parties.accept(members[1],(await parties.invite(members[0],members[1].id)).id);
    const attempt=await parties.match(members[0]); fail=true;
    await assert.rejects(parties.cancel(members[0],attempt.id),/lobby_persistence_unavailable/);
    await assert.rejects(parties.leave(members[1]),/lobby_persistence_unavailable/);
    assert.equal(Number((await f.database.query<{count:string}>('SELECT count(*) AS count FROM party_members')).rows[0].count),2);
    fail=false; await lobby.flush(); await parties.leave(members[1]);
    assert.equal((await parties.current(members[0]))?.members.length,1);
    assert.equal((await f.database.query<{state:string}>('SELECT state FROM match_attempts WHERE id=$1',[attempt.id])).rows[0].state,'cancelled');
  } finally { fail=false; await lobby.flush(); await f.database.close(); }
});
