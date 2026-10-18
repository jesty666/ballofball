import test from 'node:test';
import assert from 'node:assert/strict';
import { ApiError, type Account } from '../src/auth.js';
import { openDatabase } from '../src/database.js';
import { Lobby, type RoomHost } from '../src/lobby.js';

type Spec = { requestId: string; roomId: string; roomGeneration: number; mode: string; players: number;
  durationSeconds: number; foodCount: number; playerStartMass: number; members: { accountId: string; playerSlot: number; nickname: string }[] };
class Host implements RoomHost {
  provisions: Spec[] = [];
  async completion() { return 'finished' as const; }
  rooms = new Map<string, Spec>();
  async prepare() { return { bootEpoch: '1', nonce: String(this.provisions.length+1) }; }
  async provision(value: object) { const spec=value as Spec; this.provisions.push(spec); this.rooms.set(spec.roomId,spec); }
  async exists(id: string, generation: number, requestId: string, expected?: object) {
    const spec=this.rooms.get(id);
    return spec?.roomGeneration===generation && spec.requestId===requestId && (!expected || JSON.stringify(spec)===JSON.stringify(expected));
  }
  async reconcileOrFence(id: string,generation: number,requestId: string,expected?: object): Promise<'existing'|'fenced'> {
    return await this.exists(id,generation,requestId,expected) ? 'existing' : 'fenced';
  }
  async health() { return true; }
  async remove(id: string) { this.rooms.delete(id); }
  async retire() {}
}
const key='room-capacity-test-key-at-least-32-bytes';
const accounts=(count: number): Account[]=>Array.from({length:count},(_,index)=>({id:'capacity-'+index,username:'capacity_'+index,nickname:'容量'+index}));

test('free room fills slots 0..49, rejects the 51st, and starts an exact 50-seat authority',async()=>{
  const host=new Host(),lobby=new Lobby(host,key,'ws://localhost'), members=accounts(51);
  const room=lobby.create(members[0],'free','自由50');
  for(let index=1;index<50;index++)lobby.join(members[index],room.id,0);
  assert.equal(lobby.get(room.id).capacity,50);
  assert.deepEqual(lobby.get(room.id).members.map(member=>member.playerSlot),Array.from({length:50},(_,index)=>index));
  assert.throws(()=>lobby.join(members[50],room.id,0),/room_full/);
  for(const account of members.slice(0,50))lobby.ready(account,room.id,true);
  await lobby.start(members[0],room.id);
  assert.equal(host.provisions[0].durationSeconds,720);assert.equal(host.provisions[0].mode,'free');assert.equal(host.provisions[0].players,50);assert.equal(host.provisions[0].members.length,50);
  assert.equal(host.provisions[0].foodCount,3000);
  assert.equal(host.provisions[0].playerStartMass,50);
});

test('teams preserve five-member invitations and eight team slots, rejecting team nine and member 41',async()=>{
  const host=new Host(),lobby=new Lobby(host,key,'ws://localhost'),members=accounts(42);
  const room=lobby.create(members[0],'teams','八队');
  assert.throws(()=>lobby.assertCanInvite(members[0],room.id,9),/invalid_team/);
  assert.throws(()=>lobby.join(members[1],room.id,9),/invalid_team/);
  for(let index=1;index<5;index++)lobby.join(members[index],room.id,1);
  assert.throws(()=>lobby.assertCanInvite(members[0],room.id,1),/team_full/);
  assert.throws(()=>lobby.join(members[5],room.id,1),/team_full/);
  for(let index=5;index<40;index++)lobby.join(members[index],room.id,Math.floor(index/5)+1);
  const full=lobby.get(room.id);
  assert.equal(full.capacity,40);assert.equal(full.members.length,40);
  assert.deepEqual([...new Set(full.members.map(member=>member.team))],[1,2,3,4,5,6,7,8]);
  assert.throws(()=>lobby.join(members[40],room.id,8),/room_full/);
  for(const account of members.slice(0,40))lobby.ready(account,room.id,true);
  await lobby.start(members[0],room.id);
  assert.equal(host.provisions[0].players,40);assert.equal(host.provisions[0].members.length,40);
  assert.equal(host.provisions[0].foodCount,3400);
  assert.equal(host.provisions[0].playerStartMass,50);
});

for(const [mode,capacity] of [['free',50],['teams',40]] as const)test(`${mode} matching caps one assignment at ${capacity} without losing the next queued player`,async()=>{
  let now=100000;const host=new Host(),lobby=new Lobby(host,key,'ws://localhost',()=>now),members=accounts(capacity+1);
  const attempts=members.map(account=>{lobby.touch(account);return lobby.match(account,mode);});
  now+=15000;members.forEach(account=>lobby.touch(account));
  await lobby.maintain();
  assert.equal(host.provisions.length,1);assert.equal(host.provisions[0].players,capacity);assert.equal(host.provisions[0].members.length,capacity);
  assert.equal(host.provisions[0].foodCount,mode==='teams'?3400:3000);
  assert.equal(host.provisions[0].playerStartMass,50);
  assert.equal(lobby.matchStatus(members[capacity],attempts[capacity].id).state,'queued');
  const room=lobby.get(attempts[0].roomId!);
  assert.equal(room.capacity,capacity);assert.equal(new Set(room.members.map(member=>member.playerSlot)).size,capacity);
  if(mode==='teams')for(let team=1;team<=8;team++)assert.equal(room.members.filter(member=>member.team===team).length,5);
});

test('legacy running 50-seat spec survives business restore while an oversized waiting roster is retained and explicitly blocked',async()=>{
  const database=await openDatabase(undefined,'memory://'),host=new Host(),members=accounts(50),now=100000;
  try{
    for(const account of members)await database.query('INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$2,$3,$4,$5)',
      [account.id,account.username,account.nickname,'fixture-unused',now]);
    for(const state of ['running','waiting'] as const){
      const id='LEGACY-'+state,requestId='legacy-'+state;
      const spec={requestId,roomId:id,roomGeneration:1,mode:'teams',players:50,foodCount:2850,playerStartMass:100,
        members:members.map((account,index)=>({accountId:account.id,playerSlot:index,nickname:account.nickname})),allowSpectators:true};
      if(state==='running')host.rooms.set(id,spec);
      await database.query(`INSERT INTO lobby_rooms(id,generation,version,name,mode,host_id,state,allow_spectators,request_id,created_at,expires_at,provision_spec)
        VALUES($1,1,1,$1,'teams',$2,$3,true,$4,$5,$6,$7)`,[id,members[0].id,state,requestId,now,state==='running'?now+900000:0,state==='running'?JSON.stringify(spec):null]);
      for(let index=0;index<50;index++)await database.query('INSERT INTO lobby_members(room_id,account_id,team,ready,player_slot) VALUES($1,$2,$3,true,$4)',
        [id,members[index].id,Math.floor(index/5)+1,index]);
    }
    // Restore the cases independently: two live memberships for one account
    // are correctly rejected by the existing crash-recovery invariant.
    const savedWaiting=await database.query('SELECT * FROM lobby_rooms WHERE id=$1',['LEGACY-waiting']);
    await database.query('DELETE FROM lobby_rooms WHERE id=$1',['LEGACY-waiting']);
    const running=new Lobby(host,key,'ws://localhost',()=>now,'',database);await running.restore();
    assert.equal(running.get('LEGACY-running').capacity,50);assert.equal(running.get('LEGACY-running').members.length,50);
    assert.equal(host.provisions.length,0);
    await database.query('DELETE FROM lobby_rooms WHERE id=$1',['LEGACY-running']);
    assert.equal(savedWaiting.rows.length,1);
    await database.query(`INSERT INTO lobby_rooms(id,generation,version,name,mode,host_id,state,allow_spectators,request_id,created_at,expires_at)
      VALUES('LEGACY-waiting',1,1,'旧等待房','teams',$1,'waiting',true,'legacy-waiting',$2,0)`,[members[0].id,now]);
    for(let index=0;index<50;index++)await database.query('INSERT INTO lobby_members(room_id,account_id,team,ready,player_slot) VALUES($1,$2,$3,true,$4)',
      ['LEGACY-waiting',members[index].id,Math.floor(index/5)+1,index]);
    const waiting=new Lobby(host,key,'ws://localhost',()=>now,'',database);await waiting.restore();
    await assert.rejects(waiting.start(members[0],'LEGACY-waiting'),error=>error instanceof ApiError && error.status===409 && error.code==='room_capacity_migration_required');
    assert.equal(waiting.get('LEGACY-waiting').members.length,50);assert.equal(waiting.get('LEGACY-waiting').state,'waiting');
    assert.equal((await database.query('SELECT * FROM lobby_members WHERE room_id=$1',['LEGACY-waiting'])).rows.length,50);
    assert.equal(host.provisions.length,0);
  }finally{await database.close();}
});

test('leaving an assigned free match clears resumable /me state, preserves history, and permits a new team room and later matching generation',async()=>{
  let now=100000;
  const host=new Host(),lobby=new Lobby(host,key,'ws://localhost',()=>now),members=accounts(3);
  const first=lobby.match(members[0],'free'),second=lobby.match(members[1],'free');
  now+=15000;members.forEach(account=>lobby.touch(account));
  await lobby.maintain();
  const oldId=first.roomId!;
  assert.equal(lobby.current(members[0]).match?.id,first.id);
  await lobby.leave(members[0],oldId);
  assert.equal(lobby.get(oldId).state,'running','Another member keeps the old authority alive');
  assert.equal(lobby.current(members[0]).room,null);assert.equal(lobby.current(members[0]).match,null);
  assert.equal(lobby.matchStatus(members[0],first.id).state,'assigned','Historical status was destroyed by leaving');
  const team=lobby.create(members[0],'teams','接着组队');
  assert.equal(lobby.current(members[0]).room?.id,team.id);assert.equal(lobby.current(members[0]).match,null);
  lobby.assertCanInvite(members[0],team.id,1);lobby.join(members[2],team.id,1);
  lobby.ready(members[0],team.id,true);lobby.ready(members[2],team.id,true);await lobby.start(members[0],team.id);
  assert.equal(host.provisions.at(-1)?.mode,'teams');assert.equal(host.provisions.at(-1)?.players,40);
  await lobby.leave(members[0],team.id);await lobby.leave(members[2],team.id);
  now+=900001;
  const newer=lobby.match(members[0],'free');
  // Expiring/cleaning old rooms may not erase a newly queued attempt.
  await lobby.maintain();
  assert.equal(lobby.current(members[0]).match?.id,newer.id);
  assert.equal(lobby.current(members[1]).match,null);
  assert.equal(lobby.matchStatus(members[1],second.id).state,'assigned');
});
