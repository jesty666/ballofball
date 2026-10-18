import test from 'node:test';
import assert from 'node:assert/strict';
import type { Account } from '../src/auth.js';
import { ApiError } from '../src/auth.js';
import { Lobby, type RoomHost } from '../src/lobby.js';
import { completionFromHistory } from '../src/room-completion.js';
import { HistoryRoomHost } from '../src/history-room-host.js';
import { HistoryService,ensureHistorySchema } from '../src/player-history.js';
import { openDatabase } from '../src/database.js';
import type { HostHistorySnapshot } from '../src/history-room-host.js';

class SlowHost implements RoomHost {
  state:'finished'|'pending'='pending';unavailable=false;completionCalls=0;removals=0;retirements=0;
  async prepare(){return{bootEpoch:'1',nonce:'1'};}async provision(){}
  async reconcileOrFence(){return'existing' as const;}async exists(){return true;}async health(){return true;}
  async remove(){this.removals++;}async retire(){this.retirements++;}
  async completion(){this.completionCalls++;if(this.unavailable)throw new ApiError(503,'host_temporary_failure');return this.state;}
}
const account:Account={id:'slow-player',username:'slowplayer',nickname:'迟到结算'};
const key='completion-test-at-least-32-characters-key';
async function start(host:RoomHost,clock:{now:number}){const lobby=new Lobby(host,key,'ws://localhost',()=>clock.now);
  const room=lobby.create(account,'free','晚结束的权威');lobby.ready(account,room.id,true);await lobby.start(account,room.id);return{lobby,room};}

test('nominal deadline cannot delete a still-playing authority; completion is read-only and bounded, then cleanup starts at actual finish',async()=>{
  const clock={now:1000000},host=new SlowHost(),{lobby,room}=await start(host,clock);
  clock.now+=900001;await lobby.maintain();
  assert.equal(host.completionCalls,1);assert.equal(host.removals,0);assert.equal(lobby.get(room.id).state,'running');
  assert.equal(lobby.current(account).room?.id,room.id);assert.throws(()=>lobby.create(account,'teams','不能同时加入'),/already_in_room/);
  for(let i=0;i<10;i++){clock.now+=100;await lobby.maintain();}assert.equal(host.completionCalls,1,'Peek ran every 250ms instead of being bounded');
  // Even a delay longer than the old finished-room retention cannot erase the live match.
  clock.now+=70000;await lobby.maintain();assert.equal(host.removals,0);assert.equal(lobby.get(room.id).state,'running');
  host.state='finished';clock.now+=5000;await lobby.maintain();
  assert.equal(host.removals,1);assert.equal(lobby.get(room.id).state,'finished');assert.equal(lobby.get(room.id).expiresAt,clock.now);
  assert.equal(lobby.current(account).room,null);const next=lobby.create(account,'teams','正常开始下一局');
  clock.now+=59000;await lobby.maintain();assert.equal(lobby.get(room.id).state,'finished');
  clock.now+=1001;await lobby.maintain();assert.throws(()=>lobby.get(room.id),/room_not_found/);
  assert.equal(lobby.current(account).room?.id,next.id,'Old cleanup removed a new membership');
});

test('unreachable authority retains membership and retries, while explicit player leave is allowed during running',async()=>{
  const clock={now:1000000},host=new SlowHost(),{lobby,room}=await start(host,clock);
  host.unavailable=true;clock.now+=900001;await assert.rejects(lobby.maintain(),/host_temporary_failure/);
  assert.equal(lobby.current(account).room?.id,room.id);assert.equal(host.removals,0);
  clock.now+=5000;host.unavailable=false;await lobby.maintain();assert.equal(lobby.get(room.id).state,'running');
  await lobby.leave(account,room.id);assert.equal(host.retirements,1);assert.equal(host.removals,1);
  assert.equal(lobby.current(account).room,null);
});

test('host adapter without an authority completion capability conservatively retains a running room',async()=>{
  const clock={now:1000000},inner=new SlowHost();
  const host:RoomHost={prepare:inner.prepare.bind(inner),provision:inner.provision.bind(inner),remove:inner.remove.bind(inner),
    retire:inner.retire.bind(inner),health:inner.health.bind(inner),exists:inner.exists.bind(inner),reconcileOrFence:inner.reconcileOrFence.bind(inner)};
  const {lobby,room}=await start(host,clock);clock.now+=900001;await lobby.maintain();
  assert.equal(inner.removals,0);assert.equal(lobby.get(room.id).state,'running');
});

test('completion evidence is bound to original identity and only a durable final board or genuine legacy finished result ends a room',async()=>{
  const spec={roomId:'SLOW',roomGeneration:1,requestId:'slow-start',mode:'free' as const,players:1,members:[{accountId:account.id,playerSlot:0,nickname:account.nickname}]};
  const base:HostHistorySnapshot={schemaVersion:1,spec,startedAtUnixMs:1000,results:[],leaderboard:null};
  assert.equal(completionFromHistory(null,'SLOW',1,'slow-start'),'pending');assert.equal(completionFromHistory(base,'SLOW',1,'slow-start'),'pending');
  assert.throws(()=>completionFromHistory(base,'SLOW',2,'slow-start'),/invalid_host_history_identity/);
  const board={schemaVersion:1 as const,roomId:'SLOW',roomGeneration:1,requestId:'slow-start',mode:'free' as const,phase:'finished' as const,tick:22500,
    elapsedSeconds:900,endedAtUnixMs:901000,rankScope:'player' as const,teams:[],rows:[{accountId:account.id,playerSlot:0,nickname:account.nickname,
      teamId:0,isAi:false,rank:1,finalMass:400,bodyIngestions:0,playerEliminations:0,aliveTicks:22500,aliveSeconds:900,
      statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1' as const}]};
  assert.equal(completionFromHistory({...base,leaderboard:board},'SLOW',1,'slow-start'),'finished');
  const finished={schemaVersion:1 as const,roomId:'SLOW',roomGeneration:1,requestId:'slow-start',mode:'free' as const,
    accountId:account.id,playerSlot:0,nickname:account.nickname,outcome:'finished' as const,rank:1,rankScope:'player' as const,
    finalMass:400,bodyIngestions:null,playerEliminations:null,aliveTicks:null,aliveSeconds:null,elapsedSeconds:900,
    startedAtUnixMs:null,tick:22500,endedAtUnixMs:null,statisticsScope:'legacy_unknown' as const};
  const {leaderboard:_absent,...legacy}=base;
  assert.equal(completionFromHistory({...legacy,results:[finished]},'SLOW',1,'slow-start'),'finished');
  assert.equal(completionFromHistory({...legacy,results:[{...finished,outcome:'left'}]},'SLOW',1,'slow-start'),'pending');
  assert.equal(completionFromHistory({...base,results:[finished]},'SLOW',1,'slow-start'),'pending','New explicit null board is still pending');
  assert.throws(()=>completionFromHistory({...base,leaderboard:{...board,roomGeneration:2}},'SLOW',1,'slow-start'),/invalid_host_final_leaderboard/);
  const db=await openDatabase(undefined,'memory://');await ensureHistorySchema(db);
  try{let snapshot=base;const inner=new SlowHost();
    // Exercise the decorator's reader fallback without invoking retirement or deletion.
    const host:RoomHost={prepare:inner.prepare.bind(inner),provision:inner.provision.bind(inner),remove:inner.remove.bind(inner),
      retire:inner.retire.bind(inner),health:inner.health.bind(inner),exists:inner.exists.bind(inner),reconcileOrFence:inner.reconcileOrFence.bind(inner)};
    const decorated=new HistoryRoomHost(host,new HistoryService(db),()=>({source:'unknown'}),{
      async historyPage(offset,limit){return{total:1,offset,limit,rooms:[snapshot]};},async historySnapshot(){return snapshot;}});
    assert.equal(await decorated.completion('SLOW',1,'slow-start'),'pending');snapshot={...base,leaderboard:board};
    assert.equal(await decorated.completion('SLOW',1,'slow-start'),'finished');assert.equal(inner.removals,0);
  }finally{await db.close();}
});

test('business restart after its nominal deadline preserves a surviving delayed authority and original completion identity',async()=>{
  const db=await openDatabase(undefined,'memory://');const host=new SlowHost(),clock={now:1000000};
  try{await db.query("INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$2,$3,'unused',1)",[account.id,account.username,account.nickname]);
    const first=new Lobby(host,key,'ws://localhost',()=>clock.now,'',db);await first.restore();
    const room=first.create(account,'free','重启后等待权威结束');first.ready(account,room.id,true);await first.start(account,room.id);await first.flush();
    const original=first.get(room.id);clock.now+=970000;
    const restored=new Lobby(host,key,'ws://localhost',()=>clock.now,'',db);await restored.restore();await restored.maintain();
    assert.equal(restored.get(room.id).state,'running');assert.equal(restored.current(account).room?.id,room.id);assert.equal(host.removals,0);
    assert.equal(restored.get(room.id).requestId,original.requestId);assert.equal(restored.get(room.id).generation,original.generation);
    host.state='finished';clock.now+=5000;await restored.maintain();await restored.flush();
    assert.equal(host.removals,1);assert.equal(restored.get(room.id).state,'finished');
    assert.equal((await db.query<{state:string}>('SELECT state FROM lobby_rooms WHERE id=$1',[room.id])).rows[0].state,'finished');
  }finally{await db.close();}
});
