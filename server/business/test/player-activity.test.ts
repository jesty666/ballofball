import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { openDatabase, type Database } from '../src/database.js';
import { PlayerActivityService, ensurePlayerActivitySchema, LONG_ABSENCE_MS } from '../src/player-activity.js';
import { ensureHistorySchema, HistoryService, type AuthoritativePlayerResult } from '../src/player-history.js';
import { createApp } from '../src/app.js';
import type { RoomHost } from '../src/lobby.js';

const start=1_780_000_000_000;
async function prepare(db:Database) {
  for (const id of ['a','b','c']) await db.query('INSERT INTO accounts VALUES($1,$2,$3,$4,0)',[id,'player_'+id,'球友'+id,'fixture-only']);
  await ensureHistorySchema(db);await ensurePlayerActivitySchema(db);
}
const row = async (db:Database,id='a')=>(await db.query<{last_active_at:number;returned_at:number|null}>(
  'SELECT last_active_at,returned_at FROM player_activity WHERE account_id=$1',[id])).rows[0];

test('activity writes are coalesced, monotonic and flushed at explicit logout without inventing old visits',async()=>{
  const db=await openDatabase(undefined,'memory://');
  try {
    await prepare(db);let now=start,writes=0;
    const counted:Database={...db,query:async(sql,args)=>{
      if(sql.startsWith('INSERT INTO player_activity'))writes++;
      return db.query(sql,args);
    }};
    const service=new PlayerActivityService(counted,()=>now);
    const unknown=await service.withActivity([{accountId:'a'}]);
    assert.equal(unknown[0].lastActiveAt,0);assert.equal(unknown[0].returnedAt,0);
    await Promise.all(Array.from({length:12},()=>service.touch('a')));
    assert.equal(writes,1);assert.equal(Number((await row(db)).last_active_at),start);
    now+=29_999;await service.touch('a');assert.equal(writes,1);
    await service.touch('a',true);assert.equal(writes,2);assert.equal(Number((await row(db)).last_active_at),now);
    now=start-1000;await service.touch('a',true);
    assert.equal(Number((await row(db)).last_active_at),start+29_999,'a backwards clock must not move last activity backwards');
    assert.equal((await row(db)).returned_at,null,'first visit and clock changes do not claim a comeback');
    now=start+30_000;await new PlayerActivityService(db,()=>now).touch('a');
    assert.equal(Number((await row(db)).last_active_at),start+29_999,'SQL also coalesces after a process restart');
  } finally {await db.close();}
});

test('thirty-day comeback and last visit survive cold restart; first-time users never get a comeback',async()=>{
  const folder=await mkdtemp(join(tmpdir(),'ball-activity-'));let db=await openDatabase(undefined,folder),now=start;
  try {
    await prepare(db);let service=new PlayerActivityService(db,()=>now);
    await service.touch('a');await service.touch('b');
    await db.close();db=await openDatabase(undefined,folder);await ensurePlayerActivitySchema(db);
    service=new PlayerActivityService(db,()=>now);
    now=start+LONG_ABSENCE_MS-1;await service.touch('a');assert.equal((await row(db)).returned_at,null);
    now++;await service.touch('b');await service.touch('c');
    assert.equal(Number((await row(db,'b')).returned_at),now);assert.equal((await row(db,'c')).returned_at,null);
    const returnedAt=now;now+=31_000;await service.touch('b');
    assert.equal(Number((await row(db,'b')).returned_at),returnedAt,'ordinary polling must not reset the comeback');
    await db.close();db=await openDatabase(undefined,folder);await ensurePlayerActivitySchema(db);
    const result=await new PlayerActivityService(db,()=>now).withActivity([{accountId:'b',nickname:'球友b'}]);
    assert.equal(result[0].lastActiveAt,now);assert.equal(result[0].returnedAt,returnedAt);assert.equal(result[0].nickname,'球友b');
  } finally {await db.close();await rm(folder,{recursive:true,force:true});}
});

async function record(db:Database,roomId:string,at:number|null,rank:number,outcome:'left'|'finished'='finished') {
  const history=new HistoryService(db,()=>start+100_000),spec={roomId,roomGeneration:1,requestId:'req-'+roomId,
    mode:'free' as const,players:50,source:'matchmaking' as const,members:[{accountId:'b',nickname:'球友b',playerSlot:0}]};
  await history.registerMatch(spec);
  const result:AuthoritativePlayerResult={schemaVersion:1,roomId,roomGeneration:1,requestId:spec.requestId,mode:'free',
    accountId:'b',nickname:'球友b',playerSlot:0,outcome,rank,rankScope:'player',finalMass:50,bodyIngestions:0,playerEliminations:0,
    aliveTicks:25,aliveSeconds:1,elapsedSeconds:1,startedAtUnixMs:at===null?null:at-1000,tick:25,endedAtUnixMs:at,
    statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1'};
  await history.record(spec,result);
}

test('one bounded page batch exposes only latest finished placement and real activity, excluding exits and unknown/future dates',async()=>{
  const db=await openDatabase(undefined,'memory://');
  try {
    await prepare(db);
    await record(db,'old',start,17);await record(db,'new',start+1000,3);
    await record(db,'departure',start+2000,1,'left');await record(db,'unknown',null,2);
    await record(db,'future',start+20_000,9);
    const service=new PlayerActivityService(db,()=>start+3000);await service.touch('b');
    const rows=await service.withActivity([{accountId:'b',mutual:true},{accountId:'c',mutual:false},{accountId:'b',mutual:false}]);
    assert.equal(rows.length,3);assert.equal(rows[0].latestMatchAt,start+1000);assert.equal(rows[0].latestMatchRank,3);
    assert.equal(rows[0].lastActiveAt,start+3000);assert.equal(rows[0].mutual,true);assert.equal(rows[2].mutual,false);
    assert.equal(rows[1].latestMatchAt,0);assert.equal(rows[1].latestMatchRank,0);assert.equal(rows[1].lastActiveAt,0);
    assert.deepEqual(Object.keys(rows[0]).sort(),['accountId','mutual','lastActiveAt','returnedAt','latestMatchAt','latestMatchRank'].sort());
  } finally {await db.close();}
});

test('real authenticated routes persist presence and return activity/asOf on the social page; nickname writes accept fourteen only',async()=>{
  const db=await openDatabase(undefined,'memory://');
  const host:RoomHost={prepare:async()=>({bootEpoch:'fixture',nonce:'fixture'}),provision:async()=>{},exists:async()=>false,
    reconcileOrFence:async()=> 'fenced',retire:async()=>{},remove:async()=>{},health:async()=>true};
  const {app}=await createApp({database:db,roomHost:host,ticketKey:'activity-fixture-key-at-least-32-characters',
    publicRoomUrl:'ws://127.0.0.1:1',maintenance:false,logger:false});
  const request=async(method:'GET'|'POST',url:string,payload?:object,token?:string)=>app.inject({method,url,payload,
    headers:token?{authorization:'Bearer '+token}:{}});
  try {
    const sessions=[];
    for (const username of ['activity_a','activity_b']) {
      const credentials={username,password:'fixture-password-123',nickname:username};
      assert.equal((await request('POST','/v1/auth/register',credentials)).statusCode,200);
      const login=await request('POST','/v1/auth/login',credentials);assert.equal(login.statusCode,200);sessions.push(login.json());
    }
    const [a,b]=sessions;
    assert.ok(Number((await row(db,b.account.id)).last_active_at)>0);
    await request('POST',`/v1/players/${b.account.id}/follow`,{enabled:true},a.accessToken);
    const offlineAt=Date.now()-30*60_000;
    await db.query('UPDATE player_activity SET last_active_at=$1 WHERE account_id=$2',[offlineAt,b.account.id]);
    await request('POST','/v1/auth/logout',{},b.accessToken);
    assert.ok(Number((await row(db,b.account.id)).last_active_at)>offlineAt,'logout flushes the final genuine visit');
    const relations=await request('GET','/v1/social/relations',undefined,a.accessToken);assert.equal(relations.statusCode,200);
    const data=relations.json();assert.ok(data.asOf<=Date.now()&&data.asOf>=Date.now()-10_000);
    assert.equal(data.following.length,1);assert.equal(data.following[0].accountId,b.account.id);
    assert.equal(data.following[0].status,'offline');assert.ok(data.following[0].lastActiveAt>offlineAt);
    assert.equal(data.following[0].latestMatchAt,0);assert.equal(data.following[0].returnedAt,0);
    assert.equal((await request('POST','/v1/party',{nickname:'甲'.repeat(14)},a.accessToken)).statusCode,200);
    assert.equal((await request('POST','/v1/party/nickname',{nickname:'乙'.repeat(15)},a.accessToken)).statusCode,400);
    const refreshed=await request('POST','/v1/auth/refresh',{refreshToken:a.refreshToken});assert.equal(refreshed.statusCode,200);
    assert.equal((await request('POST','/v1/presence/heartbeat',{},refreshed.json().accessToken)).statusCode,200);
    assert.equal((await request('GET','/v1/social/relations')).statusCode,401);
  } finally {await app.close();}
});
