import test from 'node:test';
import assert from 'node:assert/strict';
import { openDatabase } from '../src/database.js';
import { ensureHistorySchema, HistoryService, type AuthoritativePlayerResult } from '../src/player-history.js';
import { EconomyService, seasonAt, seasonReward } from '../src/economy.js';
import { RankService } from '../src/player-rank.js';
import { SporeService, ensureSporeSchema } from '../src/spores.js';
import { SPORE_PRICES } from '../src/spore-shop.js';
import { ALL_SPORES } from '../src/spore-library.js';
import { createApp } from '../src/app.js';
import type { RoomHost } from '../src/lobby.js';

const NOW=Date.UTC(2026,9,17,4),RESET=Date.UTC(2026,10,14,16);
async function setup(){const db=await openDatabase(undefined,'memory://');await ensureHistorySchema(db);await ensureSporeSchema(db);
  await db.query("INSERT INTO accounts VALUES('p','player','玩家','unused',1)");return db;}
const result=(id:string,endedAt=NOW,mode:'free'|'teams'='free',rank=1):AuthoritativePlayerResult=>({
  schemaVersion:1,roomId:id,roomGeneration:1,requestId:id,mode,accountId:'p',playerSlot:0,nickname:'玩家',outcome:'finished',rank,rankScope:mode==='teams'?'team':'player',
  finalMass:100,bodyIngestions:0,playerEliminations:0,aliveTicks:18000,aliveSeconds:720,elapsedSeconds:720,
  startedAtUnixMs:endedAt-720000,endedAtUnixMs:endedAt,tick:18000,statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1'});
const spec=(id:string,source:'matchmaking'|'custom'|'unknown'='matchmaking',mode:'free'|'teams'='free')=>({roomId:id,roomGeneration:1,requestId:id,mode,
  players:mode==='teams'?40:50,source,members:[{accountId:'p',playerSlot:0,nickname:'玩家'}]});

test('monthly boundary is exactly Beijing day 15 at 00:00 including year and leap-year transitions',()=>{
  assert.equal(seasonAt(RESET-1).id,'2026-10');assert.equal(seasonAt(RESET).id,'2026-11');
  assert.equal(seasonAt(Date.UTC(2027,0,14,15,59,59)).id,'2026-12');assert.equal(seasonAt(Date.UTC(2027,0,14,16)).id,'2027-01');
  assert.equal(seasonAt(Date.UTC(2028,1,29)).endsAt,Date.UTC(2028,2,14,16));
  for(const [points,reward] of [[0,500],[3,800],[7,1300],[15,2000],[25,3500],[43,5500],[61,8000],[79,12000]])assert.equal(seasonReward(points),reward);
  assert.ok(seasonReward(980)>seasonReward(180));
});
test('finished ranked matches grant 60 to 160 exactly once; conflict rollback, old outboxes, custom and departures never pay',async()=>{
  const db=await setup(),economy=new EconomyService(db,()=>NOW),history=new HistoryService(db,()=>NOW);
  try {
    await economy.initialize();
    for(const [id,mode,rank,amount] of [['first','free',1,160],['tenth','free',10,100],['last','free',50,60],['team','teams',2,130]] as const){
      const row=result(id,NOW,mode,rank);await Promise.all([history.record(spec(id,'matchmaking',mode),row),history.record(spec(id,'matchmaking',mode),row)]);
      assert.equal((await economy.matchReward('p',id,1,id)).amount,amount);
    }
    assert.equal((await economy.wallet('p')).balance,450);
    await assert.rejects(history.record(spec('first'),{...result('first'),rank:2}),/history_result_conflict/);
    assert.equal((await economy.wallet('p')).balance,450);
    for(const [id,source,outcome,ended] of [['custom','custom','finished',NOW],['left','matchmaking','left',NOW],['old','matchmaking','finished',NOW-1],['unknown','unknown','finished',NOW]] as const)
      await history.record(spec(id,source),{...result(id,ended),outcome});
    assert.equal((await economy.wallet('p')).balance,450);
    assert.equal((await db.query("SELECT * FROM player_currency_ledger WHERE reason='match'")).rows.length,4);
    assert.equal((await new EconomyService(db,()=>NOW).wallet('p')).balance,450);
  }finally{await db.close();}
});
test('season rewards use peak rank, credit offline accounts once, reset only rank, retain ownership and acknowledgements',async()=>{
  const db=await setup();let now=NOW;const economy=new EconomyService(db,()=>now),ranks=new RankService(db,()=>now);
  try {
    await economy.wallet('p');
    await db.query("UPDATE player_rank_seasons SET points=43,peak_points=61 WHERE account_id='p'");
    await db.query("INSERT INTO player_spore_grants VALUES('p',8,1)");await db.query("INSERT INTO player_spore_loadouts VALUES('p',8)");
    now=RESET-1;assert.equal((await ranks.get('p')).points,43);assert.equal((await economy.wallet('p')).balance,0);
    now=RESET;await Promise.all([economy.rolloverAll(),economy.rolloverAll(),economy.wallet('p')]);
    assert.equal((await ranks.get('p')).points,0);assert.equal((await ranks.get('p')).label,'青铜');
    let wallet=await economy.wallet('p');assert.equal(wallet.balance,8000);assert.equal(wallet.seasonRewards.length,1);assert.equal(wallet.seasonRewards[0].rank.tier,'王者');
    assert.equal((await new EconomyService(db,()=>now).wallet('p')).balance,8000);
    await economy.acknowledge('p','2026-10');wallet=await economy.wallet('p');assert.equal(wallet.balance,8000);assert.equal(wallet.seasonRewards.length,0);
    assert.equal((await db.query('SELECT spore_id FROM player_spore_loadouts')).rows[0].spore_id,8);
    // An offline account does not fabricate free rewards for seasons never entered.
    now=Date.UTC(2027,1,16);await economy.rolloverAll();wallet=await economy.wallet('p');assert.equal(wallet.balance,8500);assert.equal(wallet.seasonRewards.length,1);
    assert.equal((await db.query("SELECT * FROM player_currency_ledger WHERE reason='season'")).rows.length,2);
  }finally{await db.close();}
});
test('shop charges only server prices, concurrent retries debit once, insufficient funds roll back, equipment persists',async()=>{
  const db=await setup(),economy=new EconomyService(db),spores=new SporeService(db);
  try {
    assert.equal(Object.keys(SPORE_PRICES).length,ALL_SPORES.length-53);let collection=await spores.collection('p');assert.equal(collection.items.filter(x=>x.acquisition==='task').length,48);
    assert.equal(collection.items.filter(x=>x.acquisition==='free').length,5);assert.equal(collection.items[8].owned,false);
    await assert.rejects(spores.purchase('p',8),/insufficient_star_beans/);assert.equal((await economy.wallet('p')).balance,0);
    assert.equal((await db.query('SELECT * FROM player_currency_ledger')).rows.length,0);
    await db.transaction(async scoped=>{await economy.current('p',scoped);await economy.change('p','fixture',2000,'test',{},scoped);});
    const purchased=await Promise.all([spores.purchase('p',8),spores.purchase('p',8),spores.purchase('p',8)]);
    for(const p of purchased)assert.equal(p.items[8].owned,true);
    assert.equal((await economy.wallet('p')).balance,1200);
    assert.equal((await db.query("SELECT * FROM player_currency_ledger WHERE reason='spore_purchase'")).rows.length,1);
    collection=await spores.equip('p',8);assert.equal(collection.equippedId,8);
    const outcomes=await Promise.allSettled([spores.purchase('p',11),spores.purchase('p',35)]);
    assert.equal(outcomes.filter(r=>r.status==='fulfilled').length,1);assert.equal((await economy.wallet('p')).balance,0);
    assert.equal((await new SporeService(db).collection('p')).equippedId,8);
    await assert.rejects(async()=>spores.purchase('p',4),/spore_not_for_sale/);await assert.rejects(async()=>spores.purchase('p',ALL_SPORES.length),/spore_not_for_sale/);
    await assert.rejects(async()=>spores.purchase('p','8' as unknown as number),/spore_not_for_sale/);
  }finally{await db.close();}
});
test('moving earned task spores into the shop preserves uncollected achievements and existing equipped grants',async()=>{
  const db=await openDatabase(undefined,'memory://');await ensureHistorySchema(db);
  try {
    await db.query("INSERT INTO accounts VALUES('p','player','玩家','unused',1)");
    const history=new HistoryService(db,()=>NOW);await history.record(spec('old'),{...result('old'),bodyIngestions:6000});
    await ensureSporeSchema(db);const spores=new SporeService(db);let collection=await spores.collection('p');
    assert.equal(collection.items[8].owned,true);assert.equal(collection.items[14].owned,true);
    await spores.equip('p',14);await ensureSporeSchema(db);collection=await spores.collection('p');assert.equal(collection.equippedId,14);
    assert.equal((await spores.purchase('p',14)).wallet.balance,160);
    assert.equal((await db.query("SELECT * FROM player_currency_ledger WHERE reason='spore_purchase'")).rows.length,0);
  }finally{await db.close();}
});
class Host implements RoomHost {async prepare(){return {bootEpoch:'1',nonce:'1'};}async provision(){}async retire(){}async remove(){}
  async health(){return true;}async exists(){return false;}async reconcileOrFence():Promise<'fenced'>{return 'fenced';}}
test('wallet and purchase HTTP authenticate accounts, reject forged prices/rewards and do not reveal another wallet',async()=>{
  const db=await openDatabase(undefined,'memory://');const {app,auth}=await createApp({database:db,roomHost:new Host(),maintenance:false,logger:false,
    ticketKey:'economy-test-key-at-least-32-characters',publicRoomUrl:'ws://localhost'});
  try {
    await auth.register('currency_user','星豆','password-test-123');const session=await auth.login('currency_user','password-test-123');
    const headers={authorization:`Bearer ${session.accessToken}`};
    assert.equal((await app.inject({method:'GET',url:'/v1/wallet'})).statusCode,401);
    for(const payload of [{id:8,price:0},{id:8,accountId:'victim'},{id:8,reward:9999},{id:'8'},{id:0},{id:ALL_SPORES.length}])
      assert.equal((await app.inject({method:'POST',url:'/v1/spores/purchase',headers,payload})).statusCode,400);
    assert.equal((await app.inject({method:'POST',url:'/v1/spores/purchase',headers,payload:{id:8}})).statusCode,409);
    const wallet=(await app.inject({method:'GET',url:'/v1/wallet',headers})).json();assert.equal(wallet.balance,0);
    assert.equal((await app.inject({method:'GET',url:'/v1/social/overview',headers})).json().wallet.balance,0);
    assert.equal((await app.inject({method:'POST',url:'/v1/wallet/season-rewards/2026-10/ack',headers,payload:{}})).statusCode,200);
    assert.equal((await app.inject({method:'POST',url:'/v1/wallet/season-rewards/not-a-season/ack',headers,payload:{}})).statusCode,400);
  }finally{await app.close();}
});

test('a delayed final before the reset advances only its original season and tops up a paid season prize once',async()=>{
  const db=await setup();let now=NOW;const ranks=new RankService(db,()=>now),economy=new EconomyService(db,()=>now),history=new HistoryService(db,()=>now);
  try {
    await ranks.get('p');await db.query("UPDATE player_rank_seasons SET points=78,peak_points=78 WHERE account_id='p'");
    now=RESET;await economy.rolloverAll();assert.equal((await economy.wallet('p')).balance,8000);
    const r=result('delayed',RESET-1);await history.record(spec('delayed'),r);await history.record(spec('delayed'),r);
    assert.equal((await ranks.get('p')).points,0);
    const change=await ranks.matchChange('p','delayed',1,'delayed');assert.equal(change.after.points,79);assert.equal(change.after.seasonId,'2026-10');
    const wallet=await economy.wallet('p');assert.equal(wallet.balance,12160);assert.equal(wallet.seasonRewards[0].amount,12000);
    assert.equal((await db.query("SELECT * FROM player_currency_ledger WHERE reason='season_adjustment'")).rows.length,1);
  }finally{await db.close();}
});

test('wallet, purchased equipment and seasonal state survive closing and reopening the on-disk database',async()=>{
  const {mkdtemp,rm}=await import('node:fs/promises');const {tmpdir}=await import('node:os');const {join}=await import('node:path');
  const directory=await mkdtemp(join(tmpdir(),'ball-economy-durable-'));let db=await openDatabase(undefined,directory);
  try {
    await ensureHistorySchema(db);await ensureSporeSchema(db);await db.query("INSERT INTO accounts VALUES('p','durable','存档','unused',1)");
    let economy=new EconomyService(db,()=>NOW);await economy.wallet('p');
    await db.transaction(async tx=>{await economy.current('p',tx);await economy.change('p','fixture',1000,'test',{},tx);});
    await new SporeService(db,()=>NOW).purchase('p',8);await new SporeService(db,()=>NOW).equip('p',8);
    await new HistoryService(db,()=>NOW).record(spec('durable'),result('durable'));
    assert.equal((await economy.wallet('p')).balance,360);await db.close();
    db=await openDatabase(undefined,directory);await ensureHistorySchema(db);await ensureSporeSchema(db);
    economy=new EconomyService(db,()=>RESET);await economy.rolloverAll();await economy.rolloverAll();
    assert.equal((await economy.wallet('p')).balance,860);assert.equal((await new RankService(db,()=>RESET).get('p')).points,0);
    const collection=await new SporeService(db,()=>RESET).collection('p');assert.equal(collection.equippedId,8);assert.equal(collection.items[8].owned,true);
    assert.equal((await db.query('SELECT * FROM player_currency_ledger')).rows.length,4);
  }finally{await db.close();await rm(directory,{recursive:true,force:true});}
});
