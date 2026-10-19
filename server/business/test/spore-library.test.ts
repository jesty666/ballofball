import test from 'node:test';import assert from 'node:assert/strict';
import {openDatabase} from '../src/database.js';import {ensureHistorySchema,HistoryService,type AuthoritativePlayerResult} from '../src/player-history.js';
import {SporeService,ensureSporeSchema} from '../src/spores.js';import {SPORES} from '../src/spore-catalog.js';
import {ALL_SPORES} from '../src/spore-library.js';import {SPORE_PRICES} from '../src/spore-shop.js';import {EconomyService} from '../src/economy.js';
import {createApp} from '../src/app.js';import type {RoomHost} from '../src/lobby.js';
async function fixture(){const db=await openDatabase(undefined,'memory://');await ensureHistorySchema(db);await ensureSporeSchema(db);await db.query("INSERT INTO accounts VALUES('p','library_player','玩家','unused',1)");return db;}
test('all original IDs remain stable and remote shop has unique non-mask identities and exactly sixty achievement alternatives',()=>{
 assert.equal(ALL_SPORES.length,6265);assert.equal(SPORES.length,71);
 assert.deepEqual(ALL_SPORES.slice(0,71),SPORES);assert.equal(new Set(ALL_SPORES.map(s=>s.resource)).size,ALL_SPORES.length);
 assert.equal(ALL_SPORES.filter(s=>s.achievementTarget).length,60);
 for(let i=0;i<ALL_SPORES.length;i++){assert.equal(ALL_SPORES[i].id,i);assert.ok(!ALL_SPORES[i].resource.endsWith('_mask'));
  if(i>=71)assert.ok([600,1200,2400,4800,8000].includes(SPORE_PRICES[i]));}
});
test('large collection is paged, stable, searchable by name/resource, filterable and keeps the old 71-item contract',async()=>{
 const db=await fixture(),service=new SporeService(db);try{
  assert.equal((await service.collection('p')).total,71);
  const first=await service.page('p',{filter:'shop',limit:12}),second=await service.page('p',{filter:'shop',offset:12,limit:12});
  assert.equal(first.total,6265);assert.equal(first.filteredTotal,6212);assert.equal(first.items.length,12);assert.equal(second.items.length,12);
  assert.equal(new Set([...first.items,...second.items].map(s=>s.id)).size,24);
  assert.ok(first.items.every(s=>s.price>0));assert.equal((await service.page('p',{filter:'owned'})).filteredTotal,5);
  const latest=await service.page('p',{sort:'newest'});assert.equal(latest.items[0].id,6264);
  const search=await service.page('p',{query:ALL_SPORES[6264].resource});assert.ok(search.items.some(s=>s.id===6264));
  const exact=await service.page('p',{query:'6264'});assert.ok(exact.items.some(s=>s.id===6264));
  const rose=await service.page('p',{category:'rose',sort:'priceAsc'});assert.ok(rose.items.every(s=>s.category==='rose'));
  assert.deepEqual(rose.items.map(s=>s.price),rose.items.map(s=>s.price).sort((a,b)=>a-b));
  const achievement=await service.page('p',{filter:'achievements'});assert.equal(achievement.filteredTotal,60);assert.ok(achievement.items.every(s=>s.achievementTarget>0));
  for(const bad of [{limit:49},{offset:-1},{filter:'unsafe'},{query:'x'.repeat(65)},{sort:'injected'},{category:'arbitrary'}])
   await assert.rejects(async()=>service.page('p',bad as any),/invalid_spore_view/);
  assert.equal((await service.page('p',{offset:99999})).items.length>0,true,'Out-of-range paging should settle on the last real page');
 }finally{await db.close();}
});
test('remote purchases are durable and idempotent; loadouts accept the new IDs while legacy clients remain bounded',async()=>{
 const db=await fixture(),service=new SporeService(db),economy=new EconomyService(db);try{
  await economy.wallet('p');const id=ALL_SPORES.length-1,price=SPORE_PRICES[id];
  await db.transaction(async tx=>{await economy.current('p',tx);await economy.change('p','fixture',price,'test',{},tx);});
  await Promise.all([service.purchase('p',id),service.purchase('p',id)]);assert.equal((await economy.wallet('p')).balance,0);
  await service.equip('p',id);assert.equal((await new SporeService(db).loadouts(['p'])).get('p'),id);
  const owned=await service.page('p',{filter:'owned',query:ALL_SPORES[id].resource});assert.equal(owned.items[0].owned,true);assert.equal(owned.equippedId,id);
  assert.equal((await service.collection('p')).items.length,71);assert.equal((await service.collection('p')).equippedId,id);
  assert.equal((await db.query("SELECT * FROM player_currency_ledger WHERE reason='spore_purchase'")).rows.length,1);
 }finally{await db.close();}
});
test('King matcha moose is granted at King rank and cannot be bought through its legacy shop ID',async()=>{
 const db=await fixture(),service=new SporeService(db);try{
  const locked=await service.page('p',{filter:'shop',query:'抹茶狍子',category:'forest'}),item=locked.items.find(s=>s.id===6152)!;
  assert.equal(item.name,'抹茶狍子');assert.equal(item.price,0);assert.equal(item.owned,false);
  assert.equal((await service.page('p',{filter:'shop',query:'6152',category:'snow'})).filteredTotal,0);
  await assert.rejects(async()=>service.purchase('p',6152),/spore_not_for_sale/);
  await assert.rejects(async()=>service.equip('p',6152),/spore_locked/);
  await db.query("UPDATE player_rank_seasons SET points=61,peak_points=61 WHERE account_id='p'");
  const unlocked=await service.page('p',{filter:'shop',query:'6152'});
  assert.equal(unlocked.items.find(s=>s.id===6152)?.owned,true);
  assert.equal(unlocked.items.find(s=>s.id===6152)?.progress,1);
  await service.equip('p',6152);assert.equal((await service.loadouts(['p'])).get('p'),6152);
 }finally{await db.close();}
});
test('achievement redemption checks only finished authoritative history, never debits beans and cannot grant twice',async()=>{
 const db=await fixture(),now=Date.now()+1000,service=new SporeService(db,()=>now),history=new HistoryService(db,()=>now);try{
  const reward=ALL_SPORES.find(s=>s.achievementMetric==='matches'&&s.achievementTarget===5)!;
  await assert.rejects(service.redeem('p',reward.id),/spore_achievement_incomplete/);
  for(let i=0;i<5;i++){
   const id='achieve-'+i,spec={roomId:id,roomGeneration:1,requestId:id,mode:'free' as const,players:50,source:'matchmaking' as const,members:[{accountId:'p',nickname:'玩家',playerSlot:0}]};
   const r:AuthoritativePlayerResult={schemaVersion:1,roomId:id,roomGeneration:1,requestId:id,mode:'free',accountId:'p',playerSlot:0,nickname:'玩家',outcome:'finished',
    rank:50,rankScope:'player',finalMass:50,bodyIngestions:0,playerEliminations:0,aliveTicks:18000,aliveSeconds:720,elapsedSeconds:720,
    startedAtUnixMs:now-720000,endedAtUnixMs:now,tick:18000,statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1'};
   if(i===0){await history.record({...spec,requestId:'custom',source:'custom'},{...r,requestId:'custom'});await assert.rejects(service.redeem('p',reward.id),/spore_achievement_incomplete/);}
   await history.record(spec,r);await history.record(spec,r);
  }
  const before=(await new EconomyService(db,()=>now).wallet('p')).balance;
  const eligible=await service.page('p',{filter:'achievements',query:reward.resource});assert.equal(eligible.items.find(s=>s.id===reward.id)?.canRedeem,true);
  await Promise.all([service.redeem('p',reward.id),service.redeem('p',reward.id),service.purchase('p',reward.id)]);
  assert.equal((await new EconomyService(db,()=>now).wallet('p')).balance,before);
  assert.equal((await db.query('SELECT * FROM player_spore_grants WHERE account_id=$1 AND spore_id=$2',['p',reward.id])).rows.length,1);
  await service.equip('p',reward.id);assert.equal((await service.loadouts(['p'])).get('p'),reward.id);
  await assert.rejects(async()=>service.redeem('p',4),/spore_no_achievement/);
 }finally{await db.close();}
});
class Host implements RoomHost {async prepare(){return{bootEpoch:'1',nonce:'1'};}async provision(){}async retire(){}async remove(){}async exists(){return false;}async health(){return true;}async reconcileOrFence():Promise<'fenced'>{return'fenced';}}
test('HTTP pages and achievement redemption authenticate, reject forged counters and cap response size',async()=>{
 const db=await openDatabase(undefined,'memory://');const {app,auth}=await createApp({database:db,roomHost:new Host(),ticketKey:'spore-library-http-key-with-32-characters',publicRoomUrl:'ws://localhost',maintenance:false,logger:false});
 try {
  await auth.register('library_http','商店','password-test-123');const session=await auth.login('library_http','password-test-123'),headers={authorization:`Bearer ${session.accessToken}`};
  assert.equal((await app.inject({method:'GET',url:'/v1/spores?filter=shop&limit=12'})).statusCode,401);
  const page=await app.inject({method:'GET',url:'/v1/spores?filter=shop&limit=12',headers});assert.equal(page.statusCode,200,page.body);assert.equal(page.json().total,6265);assert.equal(page.json().items.length,12);assert.ok(page.body.length<16000);
  assert.equal((await app.inject({method:'GET',url:'/v1/spores?limit=9999',headers})).statusCode,400);
  const id=ALL_SPORES.find(s=>s.achievementTarget)!.id;
  assert.equal((await app.inject({method:'POST',url:'/v1/spores/redeem',headers,payload:{id,progress:999999}})).statusCode,400);
  assert.equal((await app.inject({method:'POST',url:'/v1/spores/redeem',headers,payload:{id}})).statusCode,409);
  assert.equal((await app.inject({method:'GET',url:'/v1/spores',headers})).json().total,71);
 }finally{await app.close();}
});
