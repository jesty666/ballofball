import test from 'node:test';
import assert from 'node:assert/strict';
import { openDatabase } from '../src/database.js';
import { ensureHistorySchema, HistoryService } from '../src/player-history.js';
import type { HistorySpecification } from '../src/player-history.js';
import type { FinalLeaderboard } from '../src/match-leaderboard.js';
import { HistoryReconciler } from '../src/history-room-host.js';
const spec:HistorySpecification={roomId:'FINAL',roomGeneration:1,requestId:'final-start',mode:'free',players:3,
  source:'matchmaking',members:[{accountId:'player',playerSlot:0,nickname:'玩家'}]};
const board:FinalLeaderboard={schemaVersion:1,roomId:'FINAL',roomGeneration:1,requestId:'final-start',mode:'free',
  phase:'finished',tick:22500,elapsedSeconds:900,endedAtUnixMs:901000,rankScope:'player',teams:[],
  rows:[0,1,2].map(playerSlot=>({accountId:playerSlot===0?'player':null,playerSlot,nickname:playerSlot===0?'玩家':`球友${playerSlot+1}`,
    teamId:0,isAi:playerSlot!==0,rank:playerSlot+1,finalMass:300-playerSlot*100,bodyIngestions:0,playerEliminations:0,
    aliveTicks:22500,aliveSeconds:900,statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1'}))};
async function database(){const db=await openDatabase(undefined,'memory://');await ensureHistorySchema(db);
  for(const id of ['player','stranger'])await db.query(`INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$1,$1,'unused',1)`,[id]);return db;}

test('final board is independent, complete, immutable and scoped to immutable admission permission',async()=>{
  const db=await database();try{const history=new HistoryService(db);await history.registerMatch(spec);
    assert.deepEqual(await history.leaderboard('player','FINAL',1,'final-start'),{state:'pending',board:null});
    await assert.rejects(history.leaderboard('stranger','FINAL',1,'final-start'),/leaderboard_forbidden/);
    await history.recordLeaderboard(spec,board);await history.recordLeaderboard(spec,{...board,rows:[...board.rows].reverse()});
    const restored=new HistoryService(db);const result=await restored.leaderboard('player','FINAL',1,'final-start');
    assert.equal(result.state,'ready');assert.equal(result.board?.rows.length,3);
    assert.equal((await history.history('player','player')).total,0,'Final AI-inclusive board must not manufacture personal finished results');
    await assert.rejects(history.recordLeaderboard(spec,{...board,endedAtUnixMs:901001}),/final_leaderboard_conflict/);
    for(const rows of [board.rows.slice(0,2),[board.rows[0],board.rows[0],board.rows[2]],board.rows.map(row=>({...row,rank:1})),
      board.rows.map(row=>({...row,accountId:'stranger'}))])await assert.rejects(history.recordLeaderboard(spec,{...board,rows}),/invalid_final_leaderboard/);
    const publicSpec={...spec,roomId:'PUBLIC',requestId:'public-start',allowSpectators:true};
    await history.registerMatch(publicSpec);await history.recordLeaderboard(publicSpec,{...board,roomId:'PUBLIC',requestId:'public-start'});
    assert.equal((await history.leaderboard('stranger','PUBLIC',1,'public-start')).state,'ready');
  }finally{await db.close();}
});
test('host outbox scan reconciles board without substituting early departures and retries safely',async()=>{
  const db=await database();try{const history=new HistoryService(db);await history.registerMatch(spec);
    const snapshot={schemaVersion:1 as const,spec,startedAtUnixMs:1000,leaderboard:board,results:[]};
    const reader={async historyPage(offset:number,limit:number){return{total:1,offset,limit,rooms:[snapshot]};},async historySnapshot(){return snapshot;}};
    const reconciler=new HistoryReconciler(history,reader);await reconciler.pollPage();await reconciler.syncRoom('FINAL',1,'final-start');
    assert.equal((await history.leaderboard('player','FINAL',1,'final-start')).board?.rows[2].isAi,true);
    const wrong={...snapshot,leaderboard:{...board,rows:board.rows.slice(0,2)}};
    await assert.rejects(new HistoryReconciler(history,{...reader,async historySnapshot(){return wrong;}}).syncRoom('FINAL',1,'final-start'),/invalid_final_leaderboard/);
  }finally{await db.close();}
});

test('old match metadata gains only explicit immutable spectator evidence; source cannot be guessed',async()=>{
  const db=await database();try{const history=new HistoryService(db);await history.registerMatch(spec);
    await history.registerMatch({...spec,allowSpectators:false});
    assert.equal((await history.lookup('FINAL',1,'final-start'))?.allowSpectators,false);
    await assert.rejects(history.registerMatch({...spec,allowSpectators:true}),/history_match_conflict/);
    const unknown={...spec,roomId:'OLD',requestId:'old',source:'unknown' as const};
    await history.registerMatch(unknown);
    await assert.rejects(history.registerMatch({...unknown,allowSpectators:true,source:'matchmaking'}),/history_match_conflict/);
    assert.equal((await history.lookup('OLD',1,'old'))?.source,'unknown');
  }finally{await db.close();}
});

test('HTTP final board enforces login and original room permission, returns explicit nullable-stat flags',async()=>{
  const {createApp}=await import('../src/app.js');const {AuthService}=await import('../src/auth.js');
  const db=await openDatabase(undefined,'memory://');
  const host={async prepare(){return{bootEpoch:'1',nonce:'1'};},async provision(){},async retire(){},async remove(){},
    async health(){return true;},async exists(){return false;},async reconcileOrFence(){return'fenced' as const;}};
  const {app}=await createApp({database:db,roomHost:host,ticketKey:'test-final-board-only-key-with-32-chars',publicRoomUrl:'ws://localhost',maintenance:false,logger:false});
  try{const auth=new AuthService(db);const player=await auth.register('finalplayer','玩家','correct-password');
    const stranger=await auth.register('finalstranger','其他玩家','correct-password');
    const playerSession=await auth.login('finalplayer','correct-password'),strangerSession=await auth.login('finalstranger','correct-password');
    const history=new HistoryService(db);const privateSpec={...spec,members:[{accountId:player.id,playerSlot:0,nickname:'玩家'}],allowSpectators:false};
    await history.registerMatch(privateSpec);
    const legacyBoard={...board,endedAtUnixMs:null,rows:board.rows.map(row=>({...row,accountId:row.playerSlot===0?player.id:null,
      bodyIngestions:null,playerEliminations:null,aliveTicks:null,aliveSeconds:null,statisticsScope:'legacy_unknown' as const}))};
    await history.recordLeaderboard(privateSpec,legacyBoard);
    const url='/v1/rooms/FINAL/final?generation=1&requestId=final-start';
    assert.equal((await app.inject({method:'GET',url})).statusCode,401);
    assert.equal((await app.inject({method:'GET',url,headers:{authorization:`Bearer ${strangerSession.accessToken}`}})).statusCode,403);
    const response=await app.inject({method:'GET',url,headers:{authorization:`Bearer ${playerSession.accessToken}`}});
    assert.equal(response.statusCode,200);const data=response.json();assert.equal(data.state,'ready');
    assert.equal(data.board.rows.length,3);assert.equal(data.board.hasEndedAt,false);assert.equal(data.board.rows[0].hasAliveSeconds,false);
    assert.equal(data.board.rows[0].hasBodyIngestions,false);assert.equal(data.rank.label,'青铜');
    assert.equal(data.rank.points,0,'A final board alone cannot manufacture a human completion award');
    assert.equal((await app.inject({method:'GET',url:'/v1/rooms/FINAL/final?generation=0&requestId=final-start',headers:{authorization:`Bearer ${playerSession.accessToken}`}})).statusCode,400);
  }finally{await app.close();}
});

test('returned free players use host final seats while personal departures remain frozen and awards cannot repeat',async()=>{
  const db=await database();try{
    const history=new HistoryService(db);await history.registerMatch(spec);
    const replacement={accountId:'stranger',playerSlot:0,nickname:'新玩家'};
    await history.registerParticipants(spec,[...spec.members,replacement]);
    const left={schemaVersion:1 as const,roomId:spec.roomId,roomGeneration:1,requestId:spec.requestId,mode:'free' as const,
      accountId:'player',playerSlot:0,nickname:'玩家',outcome:'left' as const,rank:1,rankScope:'player' as const,finalMass:100,
      bodyIngestions:0,playerEliminations:0,aliveTicks:25,aliveSeconds:1,elapsedSeconds:1,startedAtUnixMs:1000,endedAtUnixMs:2000,tick:25,
      statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1' as const};
    const first=await history.record(spec,left);
    const finalSeats=[replacement,{accountId:'player',playerSlot:1,nickname:'再次加入'}];
    const returned={...board,rows:board.rows.map(row=>row.playerSlot===0?{...row,accountId:'stranger',nickname:'新玩家',isAi:false}:
      row.playerSlot===1?{...row,accountId:'player',nickname:'再次加入',isAi:false}:row)};
    await assert.rejects(history.recordLeaderboard(spec,returned),/invalid_final_leaderboard/);
    await assert.rejects(history.recordLeaderboard(spec,returned,[{...replacement,accountId:'unknown'},finalSeats[1]]),/invalid_host_final_seats/);
    const snapshot={schemaVersion:1 as const,spec,participants:[...spec.members,replacement],finalSeats,leaderboard:returned,results:[left],startedAtUnixMs:1000};
    const reader={async historyPage(offset:number,limit:number){return{total:1,offset,limit,rooms:[snapshot]};},async historySnapshot(){return snapshot;}};
    await new HistoryReconciler(history,reader).syncRoom(spec.roomId,1,spec.requestId);
    assert.equal((await history.leaderboard('player',spec.roomId,1,spec.requestId)).board?.rows[1].nickname,'再次加入');
    const records=await history.history('player','player');assert.equal(records.total,1);assert.deepEqual(records.records[0],first);
    assert.equal((await db.query('SELECT * FROM player_rank_awards')).rows.length,0);
  }finally{await db.close();}
});
