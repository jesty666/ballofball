import test from 'node:test';
import assert from 'node:assert/strict';
import { openDatabase } from '../src/database.js';
import { createApp } from '../src/app.js';
import { HistoryService, ensureHistorySchema, type AuthoritativePlayerResult } from '../src/player-history.js';
import { SporeService, ensureSporeSchema } from '../src/spores.js';
import { SPORES } from '../src/spore-catalog.js';
import { ALL_SPORES } from '../src/spore-library.js';
import type { RoomHost } from '../src/lobby.js';

test('spore tasks use immutable finished matchmaking history, grant permanently and persist loadouts',async()=>{
  const db=await openDatabase(undefined,'memory://');
  try {
    await ensureHistorySchema(db);await ensureSporeSchema(db);await ensureSporeSchema(db);
    await db.query("INSERT INTO accounts VALUES('spore','spore','孢子','unused',1)");
    const service=new SporeService(db),history=new HistoryService(db);
    assert.equal(SPORES.length,71);assert.equal(new Set(SPORES.map(s=>s.resource)).size,71);
    assert.equal(SPORES[0].resource,'bz_sf1054');assert.equal(SPORES[47].resource,'bz_sf8');
    assert.equal(SPORES[48].resource,'bz_sf6');assert.equal(SPORES[70].resource,'bz_jnh');
    let data=await service.collection('spore');assert.equal(data.ownedCount,5);assert.equal(data.equippedId,0);
    await assert.rejects(service.equip('spore',5),/spore_locked/);
    assert.equal((await service.equip('spore',4)).equippedId,4);
    const record=async(id:string,mode:'free'|'teams',source:'custom'|'matchmaking',outcome:'left'|'finished',bodies:number)=>{
      const spec={roomId:id,roomGeneration:1,requestId:id,mode,players:mode==='free'?50:40,source,members:[{accountId:'spore',nickname:'孢子',playerSlot:0}]};
      await history.registerMatch(spec);
      const result:AuthoritativePlayerResult={schemaVersion:1,roomId:id,roomGeneration:1,requestId:id,mode,accountId:'spore',nickname:'孢子',playerSlot:0,
        outcome,rank:1,rankScope:mode==='free'?'player':'team',finalMass:400,bodyIngestions:bodies,playerEliminations:1,
        aliveTicks:18000,aliveSeconds:720,elapsedSeconds:720,startedAtUnixMs:1000,endedAtUnixMs:721000,tick:18000,
        statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1'};
      await history.record(spec,result);await history.record(spec,result);
    };
    await record('custom','free','custom','finished',6000);await record('left','teams','matchmaking','left',6000);
    data=await service.collection('spore');assert.equal(data.ownedCount,5,'Custom/left results awarded tasks');
    await record('first','free','matchmaking','finished',10);
    data=await service.collection('spore');assert.equal(data.items[5].progress,10);assert.equal(data.items[5].owned,true);
    assert.equal(data.items.find(s=>s.metric==='matches')!.progress,1,'Duplicate result counted twice');
    assert.equal(data.items.find(s=>s.metric==='teams')!.progress,0);
    assert.equal((await service.equip('spore',5)).equippedId,5);
    await record('team','teams','matchmaking','finished',20);
    data=await service.collection('spore');assert.equal(data.items[6].progress,30);assert.equal(data.items[6].owned,true);
    assert.equal(data.items[48].owned,true,'New two-match task did not count existing qualifying history');
    assert.equal(data.items.find(s=>s.metric==='teams')!.owned,true);
    assert.equal(data.items.find(s=>s.metric==='teamWins')!.owned,true);
    const fresh=new SporeService(db);assert.equal((await fresh.collection('spore')).equippedId,5);
    // Grant ownership remains durable if historical data is archived later.
    await db.query("DELETE FROM player_match_results WHERE account_id='spore'");
    data=await fresh.collection('spore');assert.equal(data.items[6].owned,true);assert.equal(data.equippedId,5);
    assert.equal((await fresh.loadouts(['spore','absent'])).get('spore'),5);
    await assert.rejects(async()=>service.equip('spore',ALL_SPORES.length),/invalid_spore/);
  } finally {await db.close();}
});

test('expanding the original 48-spore schema preserves grants and loadouts and permits only valid new IDs',async()=>{
  const db=await openDatabase(undefined,'memory://');
  try {
    await ensureHistorySchema(db);
    await db.query("INSERT INTO accounts VALUES('legacy_spore','legacy_spore','旧收藏','unused',1)");
    await db.query(`CREATE TABLE player_spore_grants(account_id text NOT NULL REFERENCES accounts(id),
      spore_id integer NOT NULL CHECK(spore_id BETWEEN 5 AND 47),granted_at bigint NOT NULL,PRIMARY KEY(account_id,spore_id))`);
    await db.query(`CREATE TABLE player_spore_loadouts(account_id text PRIMARY KEY REFERENCES accounts(id),
      spore_id integer NOT NULL CHECK(spore_id BETWEEN 0 AND 47))`);
    await db.query("INSERT INTO player_spore_grants VALUES('legacy_spore',47,123)");
    await db.query("INSERT INTO player_spore_loadouts VALUES('legacy_spore',47)");
    await ensureSporeSchema(db);await ensureSporeSchema(db);
    const service=new SporeService(db);let data=await service.collection('legacy_spore');
    assert.equal(data.total,71);assert.equal(data.equippedId,47);assert.equal(data.items[47].owned,true);
    assert.equal(Number((await db.query<{granted_at:string}>('SELECT granted_at FROM player_spore_grants WHERE spore_id=47')).rows[0].granted_at),123);
    await assert.rejects(service.equip('legacy_spore',70),/spore_locked/);
    await db.query("INSERT INTO player_spore_grants VALUES('legacy_spore',70,456)");
    data=await service.equip('legacy_spore',70);assert.equal(data.equippedId,70);assert.equal(data.items[70].owned,true);
    assert.equal((await service.loadouts(['legacy_spore'])).get('legacy_spore'),70);
    await assert.rejects(db.query(`INSERT INTO player_spore_grants VALUES('legacy_spore',${ALL_SPORES.length},789)`),/check constraint/);
    await assert.rejects(db.query(`UPDATE player_spore_loadouts SET spore_id=${ALL_SPORES.length} WHERE account_id='legacy_spore'`),/check constraint/);
    await assert.rejects(db.query("INSERT INTO player_spore_grants VALUES('legacy_spore',4,789)"),/check constraint/);
    await ensureSporeSchema(db);assert.equal((await service.collection('legacy_spore')).equippedId,70);
  }finally{await db.close();}
});

class Host implements RoomHost {
  async prepare(){return {bootEpoch:'1',nonce:'1'};}async provision(){}async retire(){}async remove(){}
  async health(){return true;}async exists(){return false;}async reconcileOrFence():Promise<'fenced'>{return 'fenced';}
}
test('spore HTTP requires auth, rejects forged rewards and locked equipment, isolates accounts',async()=>{
  const db=await openDatabase(undefined,'memory://');const {app,auth}=await createApp({database:db,roomHost:new Host(),maintenance:false,logger:false,
    ticketKey:'spore-http-test-key-with-32-characters',publicRoomUrl:'ws://localhost'});
  try {
    await auth.register('spore_http','孢子','password-test-123');const session=await auth.login('spore_http','password-test-123');
    await auth.register('spore_other','其他','password-test-123');const other=await auth.login('spore_other','password-test-123');
    const headers={authorization:`Bearer ${session.accessToken}`};
    assert.equal((await app.inject({method:'GET',url:'/v1/spores'})).statusCode,401);
    assert.equal((await app.inject({method:'POST',url:'/v1/spores/equip',headers,payload:{id:5}})).statusCode,409);
    assert.equal((await app.inject({method:'POST',url:'/v1/spores/equip',headers,payload:{id:5,progress:6000}})).statusCode,409);
    assert.equal((await app.inject({method:'POST',url:'/v1/spores/equip',headers,payload:{id:-1}})).statusCode,400);
    assert.equal((await app.inject({method:'POST',url:'/v1/spores/equip',headers,payload:{id:70}})).statusCode,409,'New catalog ID must reach server ownership checks');
    assert.equal((await app.inject({method:'POST',url:'/v1/spores/equip',headers,payload:{id:ALL_SPORES.length}})).statusCode,400);
    const equipped=await app.inject({method:'POST',url:'/v1/spores/equip',headers,payload:{id:4}});
    assert.equal(equipped.statusCode,200);assert.equal(equipped.json().equippedId,4);
    const independent=await app.inject({method:'GET',url:'/v1/spores',headers:{authorization:`Bearer ${other.accessToken}`}});
    assert.equal(independent.json().equippedId,0);assert.equal(independent.json().ownedCount,5);
    const otherHeaders={authorization:`Bearer ${other.accessToken}`};
    await app.inject({method:'POST',url:'/v1/spores/equip',headers:otherHeaders,payload:{id:3}});
    const created=await app.inject({method:'POST',url:'/v1/rooms',headers,payload:{mode:'free',name:'孢子房间',allowSpectators:false}});
    assert.equal(created.statusCode,200);const room=created.json();
    const join=await app.inject({method:'POST',url:`/v1/rooms/${room.id}/join`,headers:otherHeaders,payload:{team:0}});assert.equal(join.statusCode,200);
    for(const requester of [headers,otherHeaders]) {
      const social=await app.inject({method:'GET',url:`/v1/rooms/${room.id}/social`,headers:requester});
      assert.equal(social.statusCode,200);assert.deepEqual(social.json().sporeSlots.map((s:{id:number})=>s.id).sort(),[3,4],
        'Room cosmetics excluded the requesting account');
      assert.deepEqual(social.json().mutualSlots,[],'Cosmetics altered mutual friend filtering');
    }
  }finally{await app.close();}
});
