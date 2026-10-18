#!/usr/bin/env node
// Isolated loopback API and in-memory database. Never uses production accounts.
import {mkdirSync,writeFileSync,openSync,closeSync} from 'node:fs';
import {resolve,join} from 'node:path';import {spawn} from 'node:child_process';
import {openDatabase} from '../server/business/src/database.ts';
import {createApp} from '../server/business/src/app.ts';
import {EconomyService,seasonAt} from '../server/business/src/economy.ts';
import {RankService,describeRank} from '../server/business/src/player-rank.ts';
import {ALL_SPORES} from '../server/business/src/spore-library.ts';
class Host {async prepare(){return{bootEpoch:'1',nonce:'1'};}async provision(){}async retire(){}async remove(){}async exists(){return false;}async health(){return true;}async reconcileOrFence(){return'fenced';}}
const output=resolve(process.argv[2]||'work/remote-spores-20261017/live');mkdirSync(output,{recursive:true});
const db=await openDatabase(undefined,'memory://');
const {app,auth,history}=await createApp({database:db,roomHost:new Host(),ticketKey:'resource-smoke-loopback-32-char-key',publicRoomUrl:'ws://127.0.0.1',maintenance:false,logger:false});
try {
 const account=await auth.register('resource_fixture','孢子收藏家','fixture-only-local-123');
 const economy=new EconomyService(db),ranks=new RankService(db);await economy.wallet(account.id);
 await db.transaction(async tx=>{await economy.current(account.id,tx);await economy.change(account.id,'test-credit',10000,'test',{},tx);});
 await db.query('UPDATE player_rank_seasons SET points=24,peak_points=24 WHERE account_id=$1',[account.id]);
 const ended=Date.now();for(let i=0;i<5;i++){
  const id='local-fixture-'+i,spec={roomId:id,roomGeneration:1,requestId:id,mode:'free',players:50,source:'matchmaking',members:[{accountId:account.id,nickname:'孢子收藏家',playerSlot:0}]};
  await history.record(spec,{schemaVersion:1,roomId:id,roomGeneration:1,requestId:id,mode:'free',accountId:account.id,playerSlot:0,nickname:'孢子收藏家',outcome:'finished',rank:i===0?1:50,rankScope:'player',finalMass:400,bodyIngestions:0,playerEliminations:0,aliveTicks:18000,aliveSeconds:720,elapsedSeconds:720,startedAtUnixMs:ended-720000,endedAtUnixMs:ended,tick:18000,statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1'});
 }
 const current=seasonAt(ended),prior=seasonAt(current.startsAt-1);
 await db.transaction(async tx=>{
  await economy.current(account.id,tx);await economy.change(account.id,'season-fixture',8000,'season',{seasonId:prior.id,rank:describeRank(65)},tx);
  await tx.query('INSERT INTO player_rank_seasons(account_id,season_id,starts_at,ends_at,points,peak_points,settled_at,reward) VALUES($1,$2,$3,$4,65,65,$5,8000)',[account.id,prior.id,prior.startsAt,prior.endsAt,ended]);
 });
 const fixture={purchaseId:ALL_SPORES.find(s=>s.resource==='bz_sf3973').id,achievementId:ALL_SPORES.find(s=>s.achievementMetric==='matches'&&s.achievementTarget===5).id,
  rankChange:await ranks.matchChange(account.id,'local-fixture-0',1,'local-fixture-0'),currencyReward:await economy.matchReward(account.id,'local-fixture-0',1,'local-fixture-0')};
 const fixturePath=join(output,'fixture.json');writeFileSync(fixturePath,JSON.stringify(fixture));
 const address=await app.listen({port:0,host:'127.0.0.1'}),log=openSync(join(output,'player.log'),'w');
 const binary=resolve('unity_ball/Builds/NetworkMac/CellGarden.app/Contents/MacOS/Cell Garden');
 const child=spawn(binary,['-screen-width','1600','-screen-height','900','-screen-fullscreen','0','-ballSporeResourceSmoke',output,'-ballSporeResourceApi',address,'-ballSporeFinal',fixturePath,'-logFile',join(output,'unity.log')],{stdio:['ignore',log,log]});
 const timer=setTimeout(()=>child.kill('SIGTERM'),20*60*1000);
 const code=await new Promise((yes,no)=>{child.on('exit',yes);child.on('error',no);});clearTimeout(timer);closeSync(log);
 if(code!==0)throw new Error('Resource Unity smoke failed: '+code+' (see '+output+'/unity.log)');
 console.log('Remote resources, loopback shop, cached start and damaged-pack repair PASS. Evidence: '+output);
}finally{await app.close();}
