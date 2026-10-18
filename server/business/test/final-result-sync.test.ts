import test from 'node:test';
import assert from 'node:assert/strict';
import { ApiError,AuthService } from '../src/auth.js';
import { createApp } from '../src/app.js';
import { openDatabase } from '../src/database.js';
import { HistoryService,ensureHistorySchema } from '../src/player-history.js';
import type { AuthoritativePlayerResult,HistorySpecification } from '../src/player-history.js';
import { HistoryReconciler,RoomHistoryUnavailableError } from '../src/history-room-host.js';
import type { HostHistorySnapshot } from '../src/history-room-host.js';
import { RankService } from '../src/player-rank.js';

function deferred(){let resolve!:()=>void;const promise=new Promise<void>(done=>{resolve=done;});return{promise,resolve};}
function fixture(accountId:string,friendId?:string):HostHistorySnapshot{
  const spec:HistorySpecification={roomId:'DIRECT-FINAL',roomGeneration:1,requestId:'direct-final-start',mode:'free',players:1,
    members:[{accountId,playerSlot:0,nickname:'玩家'}],source:'matchmaking',allowSpectators:false};
  const result:AuthoritativePlayerResult={schemaVersion:1,roomId:spec.roomId,roomGeneration:1,requestId:spec.requestId,mode:'free',
    accountId,playerSlot:0,nickname:'玩家',outcome:'finished',rank:1,rankScope:'player',finalMass:500,bodyIngestions:0,playerEliminations:0,
    aliveTicks:22500,aliveSeconds:900,elapsedSeconds:900,startedAtUnixMs:Date.now()-900000,endedAtUnixMs:Date.now(),tick:22500,
    statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1'};
  const snapshot:HostHistorySnapshot={schemaVersion:1,spec,startedAtUnixMs:Date.now()-900000,results:[result],leaderboard:{schemaVersion:1,roomId:spec.roomId,roomGeneration:1,
    requestId:spec.requestId,mode:'free',phase:'finished',tick:22500,elapsedSeconds:900,endedAtUnixMs:Date.now(),rankScope:'player',teams:[],
    rows:[{accountId,playerSlot:0,nickname:'玩家',teamId:0,isAi:false,rank:1,finalMass:500,bodyIngestions:0,playerEliminations:0,
      aliveTicks:22500,aliveSeconds:900,statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1'}]}};
  if(friendId){
    spec.players=2;spec.members.push({accountId:friendId,playerSlot:1,nickname:'队友'});
    snapshot.results.push({...result,accountId:friendId,playerSlot:1,nickname:'队友',rank:2,finalMass:100});
    snapshot.leaderboard!.rows.push({...snapshot.leaderboard!.rows[0],accountId:friendId,playerSlot:1,nickname:'队友',rank:2,finalMass:100});
  }
  return snapshot;
}

test('final HTTP authorizes before host I/O, synchronizes one exact room immediately and returns completed rank awards',async()=>{
  const db=await openDatabase(undefined,'memory://');let reads=0,unavailable=false,malformed=false;let snapshot:HostHistorySnapshot;
  const host={async prepare(){return{bootEpoch:'1',nonce:'1'};},async provision(){},async remove(){},async retire(){},async exists(){return false;},
    async reconcileOrFence(){return'fenced' as const;},async health(){return true;},async historyPage(offset:number,limit:number){throw new Error('Final HTTP must not scan unrelated pages');},
    async historySnapshot(){reads++;if(unavailable)throw new ApiError(503,'room_history_unavailable');await new Promise(done=>setTimeout(done,35));
      return malformed?{...snapshot,leaderboard:{...snapshot.leaderboard!,phase:'playing'}} as unknown as HostHistorySnapshot:snapshot;}};
  const {app}=await createApp({database:db,roomHost:host,ticketKey:'final-targeted-sync-key-with-at-least-32-bytes',publicRoomUrl:'ws://localhost',maintenance:false,logger:false});
  try{const auth=new AuthService(db),player=await auth.register('directplayer','玩家','correct-password');
    await auth.register('directstranger','其他人','correct-password');
    const session=await auth.login('directplayer','correct-password'),stranger=await auth.login('directstranger','correct-password');
    const friend=await auth.register('directfriend','队友','correct-password');
    snapshot=fixture(player.id,friend.id);await new HistoryService(db).registerMatch(snapshot.spec);
    const url='/v1/rooms/DIRECT-FINAL/final?generation=1&requestId=direct-final-start';
    const request=(token:string)=>app.inject({method:'GET',url,headers:{authorization:`Bearer ${token}`}});
    assert.equal((await request(stranger.accessToken)).statusCode,403);assert.equal(reads,0,'Unauthorized request touched authority');
    unavailable=true;const missing=await request(session.accessToken);assert.equal(missing.statusCode,503);
    assert.equal(missing.json().code,'room_history_unavailable','No durable board may masquerade as successful fallback');
    unavailable=false;reads=0;
    const replies=await Promise.all([request(session.accessToken),request(session.accessToken),request(session.accessToken)]);
    assert.equal(reads,1,'Simultaneous readers did not share an in-flight room synchronization');
    for(const reply of replies){assert.equal(reply.statusCode,200,reply.body);assert.equal(reply.json().state,'ready');assert.equal(reply.json().rank.points,1);assert.equal(reply.json().rankChange.starsAwarded,1);assert.equal(reply.json().rankChange.before.points,0);assert.equal(reply.json().rankChange.after.points,1);assert.equal(reply.json().board.rows[0].isFollowing,false);}
    assert.equal((await new HistoryService(db).history(player.id,player.id)).total,1);
    const beforeFollow=(await request(session.accessToken)).json().board.rows.find((row:any)=>row.accountId===friend.id);
    assert.equal(beforeFollow.isFollowing,false);
    assert.equal((await app.inject({method:'POST',url:`/v1/players/${friend.id}/follow`,headers:{authorization:`Bearer ${session.accessToken}`},payload:{enabled:true}})).statusCode,200);
    const afterFollow=(await request(session.accessToken)).json().board.rows.find((row:any)=>row.accountId===friend.id);
    assert.equal(afterFollow.isFollowing,true);
    assert.equal((await request(session.accessToken)).json().rankChange.starsAwarded,1,'Reading/following must not award twice');
    unavailable=true;const cached=await request(session.accessToken);assert.equal(cached.statusCode,200);assert.equal(cached.json().rank.points,1);
    unavailable=false;malformed=true;const invalid=await request(session.accessToken);
    assert.equal(invalid.statusCode,400);assert.equal(invalid.json().code,'invalid_final_leaderboard','Invalid host evidence was silently hidden by a cached board');
  }finally{await app.close();}
});

test('direct room synchronization joins a background harvest until personal records and awards complete',async()=>{
  const db=await openDatabase(undefined,'memory://');await ensureHistorySchema(db);
  await db.query("INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES('player','player','玩家','unused',1)");
  await new RankService(db).get('player');
  const snapshot=fixture('player'),waiting=deferred(),release=deferred();let directReads=0;
  class SlowHistory extends HistoryService{override async record(spec:HistorySpecification,result:AuthoritativePlayerResult){waiting.resolve();await release.promise;return super.record(spec,result);}}
  try{const history=new SlowHistory(db);await history.registerMatch(snapshot.spec);
    const reconciler=new HistoryReconciler(history,{async historyPage(offset,limit){return{total:1,offset,limit,rooms:[snapshot]};},
      async historySnapshot(){directReads++;return snapshot;}});
    const background=reconciler.pollPage();await waiting.promise;
    assert.equal((await history.leaderboard('player','DIRECT-FINAL',1,'direct-final-start')).state,'ready');
    assert.equal((await new RankService(db).get('player')).points,0,'Fixture must exercise the board-before-award interval');
    let completed=false;const direct=reconciler.syncRoom('DIRECT-FINAL',1,'direct-final-start').then(value=>{completed=true;return value;});
    await new Promise(done=>setTimeout(done,10));assert.equal(completed,false);assert.equal(directReads,0);
    release.resolve();await Promise.all([background,direct]);assert.equal((await new RankService(db).get('player')).points,1);
  }finally{release.resolve();await db.close();}
});

test('availability fallback never classifies database or malformed payload errors as a transport outage',async()=>{
  const db=await openDatabase(undefined,'memory://');await ensureHistorySchema(db);
  await db.query("INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES('player','player','玩家','unused',1)");
  await new RankService(db).get('player');
  const snapshot=fixture('player');
  class FailingHistory extends HistoryService{override async record(){throw new Error('result_database_failure');}}
  try{const history=new FailingHistory(db);await history.registerMatch(snapshot.spec);
    const reader={async historyPage(offset:number,limit:number){return{total:1,offset,limit,rooms:[snapshot]};},async historySnapshot(){return snapshot;}};
    const reconciler=new HistoryReconciler(history,reader);
    await assert.rejects(reconciler.syncRoom('DIRECT-FINAL',1,'direct-final-start'),error=>error instanceof Error&&error.message==='result_database_failure'&&!(error instanceof RoomHistoryUnavailableError));
    await assert.rejects(new HistoryReconciler(history,{...reader,async historySnapshot(){throw new ApiError(503,'room_history_unavailable');}})
      .syncRoom('DIRECT-FINAL',1,'direct-final-start'),error=>error instanceof RoomHistoryUnavailableError);
    // A failed flight is removed; it cannot permanently poison subsequent retries.
    const restored=new HistoryReconciler(new HistoryService(db),reader);await restored.syncRoom('DIRECT-FINAL',1,'direct-final-start');
    assert.equal((await new RankService(db).get('player')).points,1);
  }finally{await db.close();}
});
