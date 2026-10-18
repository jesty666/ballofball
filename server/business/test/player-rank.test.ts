import test from 'node:test';
import assert from 'node:assert/strict';
import { openDatabase } from '../src/database.js';
import { ensureHistorySchema, HistoryService, type AuthoritativePlayerResult, type HistorySpecification } from '../src/player-history.js';
import { describeRank, RankService } from '../src/player-rank.js';
import { RANK_NODES, describeRankV2, migrateV2Points } from '../src/rank-policy.js';
import { EconomyService } from '../src/economy.js';

const NOW=Date.UTC(2026,9,17,4);
const spec:HistorySpecification={roomId:'RANK',roomGeneration:1,requestId:'rank-start',mode:'free',players:50,
  source:'matchmaking',members:[{accountId:'player',playerSlot:0,nickname:'玩家'}]};
const result:AuthoritativePlayerResult={schemaVersion:1,roomId:'RANK',roomGeneration:1,requestId:'rank-start',mode:'free',
  accountId:'player',playerSlot:0,nickname:'玩家',outcome:'finished',rank:1,rankScope:'player',finalMass:1000,
  bodyIngestions:1,playerEliminations:1,aliveTicks:18000,aliveSeconds:720,elapsedSeconds:720,
  startedAtUnixMs:NOW-720000,endedAtUnixMs:NOW,tick:18000,statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1'};
async function database(){const db=await openDatabase(undefined,'memory://');await ensureHistorySchema(db);
  await db.query("INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES('player','player','玩家','unused',1)");return db;}

test('package nodes use 2/3/3/4/5 stars with a visible full-star state before promotion',()=>{
  for(let i=0;i<RANK_NODES.length-1;i++) {
    const [base,tier,division,slots]=RANK_NODES[i],next=RANK_NODES[i+1][0];
    assert.equal(next-base,slots+1);
    for(let stars=0;stars<=slots;stars++) {
      const rank=describeRank(base+stars);assert.equal(rank.tierIndex,tier);assert.equal(rank.division,division);
      assert.equal(rank.starSlots,slots);assert.equal(rank.stars,stars);assert.equal(rank.nextTierPoints,next);
    }
    assert.equal(describeRank(next).stars,0);
  }
  assert.equal(describeRank(2).label,'青铜 · 2星');assert.equal(describeRank(3).label,'白银');
  assert.equal(describeRank(7).label,'黄金I');assert.equal(describeRank(11).label,'黄金II');
  assert.equal(describeRank(73).label,'王者III');assert.throws(()=>describeRank(-1),/invalid_rank_points/);
});
test('supergod stages keep 100 stars then progress to next stage; stage ten is uncapped text',()=>{
  for(const [progress,stage,stars] of [[0,1,0],[1,1,1],[10,1,10],[100,1,100],[101,2,1],[900,9,100],[901,10,1],[1000,10,100],[1001,10,101],[12345678901,10,12345678001]]) {
    const r=describeRank(79+progress);assert.equal(r.supergodStage,stage);assert.equal(r.stars,stars);assert.equal(r.starSlots,0);
    assert.equal(r.label,`超神${stage}段 ${stars}星`);assert.equal(r.icon,'supergod');
  }
});
test('authoritative results award once atomically; departed/custom and old results cannot farm current stars',async()=>{
  const db=await database();try {
    const history=new HistoryService(db,()=>NOW),ranks=new RankService(db,()=>NOW);
    await history.record(spec,result);await history.record(spec,result);
    assert.equal((await ranks.get('player')).points,1);
    await assert.rejects(history.record(spec,{...result,rank:11}),/history_result_conflict/);
    for(const [id,source,outcome,ended,earned] of [['completed','matchmaking','finished',NOW,1],['left','matchmaking','left',NOW,0],
      ['custom','custom','finished',NOW,0],['unknown','unknown','finished',NOW,0],['old','matchmaking','finished',1000000,0]] as const){
      const before=(await ranks.get('player')).points;
      await history.record({...spec,requestId:id,source},{...result,requestId:id,outcome,endedAtUnixMs:ended,startedAtUnixMs:Math.max(0,ended-720000)});
      assert.equal((await ranks.get('player')).points,before+earned);
    }
    assert.equal(await ranks.backfillRecordedResults(),0);
    assert.equal((await ranks.get('player')).points,2);
  }finally{await db.close();}
});
test('advanced placement limits retain one star and team AI major-rank boundaries',async()=>{
  const db=await database(),ranks=new RankService(db,()=>NOW);
  try {
    await ranks.get('player');
    for(const [base,free,team] of [[25,25,4],[43,10,3],[61,3,2],[79,1,1]] as const) {
      await db.query("UPDATE player_rank_seasons SET points=$1,peak_points=GREATEST(peak_points,$1) WHERE account_id='player'",[base]);
      for(const [mode,through] of [['free',free],['teams',team]] as const) {
        const row={roomId:`${mode}-${base}`,roomGeneration:1,requestId:'advance',accountId:'player',mode,source:'matchmaking',outcome:'finished'};
        assert.equal(await ranks.award({...row,requestId:'no',rank:through+1}),0);
        assert.equal(await ranks.award({...row,rank:through}),1);assert.equal(await ranks.award({...row,rank:through}),0);
      }
      assert.equal((await ranks.get('player')).points,base+2);
    }
  }finally{await db.close();}
});
test('v1/v2 migration preserves major rank and old immutable reward snapshots without replaying history',async()=>{
  const db=await database();try {
    for(const [id,points,version] of [['v1',600,1],['v2',94,2],['god',1200,2]] as const) {
      await db.query('INSERT INTO accounts VALUES($1,$1,$1,\'unused\',1)',[id]);
      await db.query(`INSERT INTO player_rank_awards(award_id,account_id,room_id,room_generation,request_id,points,rules_version,recorded_at,before_points,after_points)
        VALUES($1,$1,$1,1,$1,$2::integer,$3,1,$4,$2::integer)`,[id,points,version,points-1]);
    }
    const ranks=new RankService(db,()=>NOW);await new EconomyService(db,()=>NOW).initialize();
    assert.equal((await ranks.get('v1')).tier,'王者');assert.equal((await ranks.get('v2')).tier,'王者');assert.equal((await ranks.get('god')).points,1184);
    const old=await ranks.matchChange('v2','v2',1,'v2');assert.deepEqual(old.after,describeRankV2(94));assert.equal(old.starsAwarded,94);
    assert.equal((await ranks.matchChange('v1','v1',1,'v1')).known,false);
    for(let point=0;point<300;point++)assert.equal(describeRank(migrateV2Points(point)).tierIndex,describeRankV2(point).tierIndex);
    assert.equal((await db.query('SELECT points FROM player_rank_awards WHERE account_id=\'v1\'')).rows[0].points,600);
    await ranks.backfillRecordedResults();assert.equal((await ranks.get('v2')).points,migrateV2Points(94));
  }finally{await db.close();}
});
test('per-match before/after and zero-star settlements remain immutable after later wins and a reset',async()=>{
  const db=await database();let now=NOW;const ranks=new RankService(db,()=>now),history=new HistoryService(db,()=>now);
  try {
    await ranks.get('player');
    await db.query("UPDATE player_rank_seasons SET points=24,peak_points=24 WHERE account_id='player'");
    await history.record(spec,result);
    const first=await ranks.matchChange('player','RANK',1,'rank-start');assert.equal(first.before?.points,24);assert.equal(first.after.points,25);assert.equal(first.promoted,true);
    await history.record({...spec,requestId:'zero'},{...result,requestId:'zero',rank:50});
    const zero=await ranks.matchChange('player','RANK',1,'zero');assert.equal(zero.starsAwarded,0);assert.equal(zero.after.points,25);
    await history.record({...spec,requestId:'later'},{...result,requestId:'later'});
    now=Date.UTC(2026,10,14,16);assert.equal((await ranks.get('player')).points,0);
    assert.deepEqual(await ranks.matchChange('player','RANK',1,'rank-start'),first);assert.deepEqual(await ranks.matchChange('player','RANK',1,'zero'),zero);
  }finally{await db.close();}
});
