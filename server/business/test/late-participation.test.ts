import test from 'node:test';
import assert from 'node:assert/strict';
import { ApiError,type Account } from '../src/auth.js';
import { openDatabase,type Database } from '../src/database.js';
import { Lobby,type RoomHost,type RoomParticipants,type LatePlayer } from '../src/lobby.js';
import { createApp } from '../src/app.js';

class Host implements RoomHost {
  specifications=new Map<string,any>();states=new Map<string,RoomParticipants>();calls=0;loseReply=false;
  gate?:Promise<void>;
  async prepare(){return {bootEpoch:'1',nonce:'1'};}
  async provision(value:object){const spec=value as any;this.specifications.set(spec.roomId,spec);
    this.states.set(spec.roomId,{roomId:spec.roomId,roomGeneration:spec.roomGeneration,requestId:spec.requestId,phase:'playing',
      currentMembers:[...spec.members],latePlayers:[],retiredAccounts:[],aiSeats:spec.players-spec.members.length});}
  async exists(id:string,generation:number,request:string){const spec=this.specifications.get(id);return spec?.roomGeneration===generation&&spec.requestId===request;}
  async reconcileOrFence(id:string,generation:number,request:string):Promise<'existing'|'fenced'>{return await this.exists(id,generation,request)?'existing':'fenced';}
  async health(){return true;}
  async participants(id:string){return structuredClone(this.states.get(id)!);}
  async joinLate(id:string,generation:number,accountId:string,nickname:string,target:string):Promise<LatePlayer>{
    this.calls++;await this.gate;
    const state=this.states.get(id)!,spec=this.specifications.get(id);
    const prior=state.latePlayers.filter(member=>member.accountId===accountId).at(-1);if(prior&&state.currentMembers.some(member=>member.accountId===accountId))return prior;
    if(spec.mode==='teams')throw new ApiError(409,'team_match_join_not_allowed');
    if(!state.currentMembers.some(member=>member.accountId===target))throw new ApiError(409,'match_target_unavailable');
    if(state.aiSeats<=10)throw new ApiError(409,'room_full');
    let slot=0;while(state.currentMembers.some(member=>member.playerSlot===slot))slot++;
    const previouslyKnown=prior!==undefined||spec.members.some((member:any)=>member.accountId===accountId);
    const member={accountId,nickname,playerSlot:slot,joinedTick:3,admissionEpoch:previouslyKnown?(prior?.admissionEpoch??0)+1:0};
    state.retiredAccounts=state.retiredAccounts.filter(value=>value!==accountId);
    state.currentMembers.push(member);state.latePlayers.push(member);state.aiSeats--;
    if(this.loseReply){this.loseReply=false;throw new ApiError(503,'room_host_unavailable');}return member;
  }
  async retire(id:string,accountId:string){const state=this.states.get(id)!;state.currentMembers=state.currentMembers.filter(member=>member.accountId!==accountId);state.retiredAccounts.push(accountId);state.aiSeats++;}
  async remove(id:string){this.states.delete(id);this.specifications.delete(id);}
}
const key='late-participation-test-at-least-32-bytes';
const account=(id:string):Account=>({id,username:id,nickname:id});
async function insert(database:Database,value:Account){await database.query('INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$2,$3,$4,$5)',[value.id,value.username,value.nickname,'unused-fixture',1000]);}
async function start(lobby:Lobby,owner:Account,mode:'free'|'teams'='free'){const room=lobby.create(owner,mode,'对局');lobby.ready(owner,room.id,true);await lobby.start(owner,room.id);return lobby.get(room.id);}

test('late join persists intent, reserves uncertain acquisition, retries idempotently and cold restore discovers host-committed identities',async()=>{
  const database=await openDatabase(undefined,'memory://'),host=new Host();
  try{
    const owner=account('owner'),late=account('late');await insert(database,owner);await insert(database,late);
    const lobby=new Lobby(host,key,'ws://localhost',()=>1000,'',database);await lobby.restore();
    const room=await start(lobby,owner);await lobby.flush();host.loseReply=true;
    await assert.rejects(lobby.joinGame(late,owner.id,'西瓜'),/room_host_unavailable/);
    assert.throws(()=>lobby.create(late,'free','第二席位'),/join_in_progress/);
    assert.equal((await database.query('SELECT * FROM lobby_late_join_intents')).rows.length,1);
    assert.equal(lobby.current(late).room,null);
    const restored=new Lobby(host,key,'ws://localhost',()=>1000,'',database);await restored.restore();await restored.flush();
    const current=restored.current(late).room!;
    assert.equal(current.id,room.id);assert.equal(current.members.find(member=>member.accountId===late.id)?.nickname,'西瓜');
    assert.equal((await database.query('SELECT * FROM lobby_late_join_intents')).rows.length,0);
    assert.equal((await restored.joinGame(late,owner.id,'不同名字')).members.length,2);
    assert.equal(host.states.get(room.id)!.latePlayers.length,1);
    assert.equal(restored.ticket(late,room.id,'player').playerSlot,1);
    assert.throws(()=>restored.ticket(account('viewer'),room.id,'watch','missing'),/match_target_unavailable/);
    const ticket=restored.ticket(account('viewer'),room.id,'watch',late.id);
    assert.equal(JSON.parse(Buffer.from(ticket.ticket.split('.')[0],'base64url').toString()).watchAccountId,late.id);
  }finally{await database.close();}
});

test('join and last member departure serialize against the same room, without deleting a newly acquired seat',async()=>{
  const host=new Host(),lobby=new Lobby(host,key,'ws://localhost'),owner=account('owner'),late=account('late');
  const room=await start(lobby,owner);
  let release!:()=>void;host.gate=new Promise<void>(resolve=>release=resolve);
  const joining=lobby.joinGame(late,owner.id,'糖果');await new Promise(resolve=>setTimeout(resolve,5));
  const leaving=lobby.leave(owner,room.id);release();await Promise.all([joining,leaving]);
  assert.equal(lobby.get(room.id).members.length,1);assert.equal(lobby.current(late).room?.id,room.id);
  assert.ok(host.states.has(room.id));assert.equal(lobby.current(owner).room,null);
});

test('profile actions and HTTP join enforce free-only running matches, pinned watch tickets, full rejection and 12-minute provision',async()=>{
  const database=await openDatabase(undefined,'memory://'),host=new Host();
  const {app,lobby}=await createApp({database,roomHost:host,ticketKey:key,publicRoomUrl:'ws://localhost',maintenance:false,logger:false});
  const register=async(username:string)=>{
    const reply=await app.inject({method:'POST',url:'/v1/auth/register',payload:{username,nickname:username,password:'correct-password'}});
    assert.equal(reply.statusCode,200);const logged=await app.inject({method:'POST',url:'/v1/auth/login',payload:{username,password:'correct-password'}});assert.equal(logged.statusCode,200);const session=logged.json();return {account:session.account as Account,headers:{authorization:`Bearer ${session.accessToken}`}};
  };
  try{
    const owner=await register('late_owner'),viewer=await register('late_viewer'),other=await register('late_other');
    const room=await start(lobby,owner.account);await lobby.flush();
    const profile=(await app.inject({method:'GET',url:`/v1/social/players/${owner.account.id}/profile`,headers:viewer.headers})).json();
    assert.equal(profile.game.canJoin,true);assert.equal(profile.game.canWatch,true);
    assert.equal(host.specifications.get(room.id).players,50);assert.equal(host.specifications.get(room.id).durationSeconds,720);
    assert.equal(Math.abs(room.expiresAt-Date.now()-720000)<3000,true);
    const watch=await app.inject({method:'POST',url:`/v1/rooms/${room.id}/ticket`,headers:viewer.headers,payload:{role:'watch',targetAccountId:owner.account.id}});
    assert.equal(watch.statusCode,200);assert.equal(watch.json().watchAccountId,owner.account.id);
    const joined=await app.inject({method:'POST',url:`/v1/players/${owner.account.id}/join-game`,headers:viewer.headers,payload:{nickname:'地球'}});
    assert.equal(joined.statusCode,200);assert.equal(joined.json().members.find((member:any)=>member.accountId===viewer.account.id).nickname,'地球');
    host.states.get(room.id)!.aiSeats=10;
    const full=await app.inject({method:'POST',url:`/v1/players/${owner.account.id}/join-game`,headers:other.headers,payload:{nickname:'火星'}});
    assert.equal(full.statusCode,409);assert.equal(full.json().code,'room_full');
    assert.equal(lobby.current(other.account).room,null);
    const teams=await start(lobby,other.account,'teams');await lobby.flush();
    const teamProfile=(await app.inject({method:'GET',url:`/v1/social/players/${other.account.id}/profile`,headers:viewer.headers})).json();
    assert.equal(teamProfile.game.canJoin,false);assert.equal(teamProfile.game.canWatch,true);
    assert.equal(host.specifications.get(teams.id).durationSeconds,720);
  }finally{await app.close();}
});


test('explicit free departure can watch and rejoin, and a business restart recovers the latest admission epoch',async()=>{
  const database=await openDatabase(undefined,'memory://'),host=new Host();
  try{
    const owner=account('return_owner'),late=account('return_late');await insert(database,owner);await insert(database,late);
    const lobby=new Lobby(host,key,'ws://localhost',()=>1000,'',database);await lobby.restore();
    const room=await start(lobby,owner);await lobby.joinGame(late,owner.id,'旧名');
    const old=JSON.parse(Buffer.from(lobby.ticket(late,room.id,'player').ticket.split('.')[0],'base64url').toString());
    assert.equal(old.admissionEpoch,0);await lobby.leave(late,room.id);
    assert.equal(lobby.gameActivity(late,owner.id).canWatch,true);
    await lobby.joinGame(late,owner.id,'新名');
    const claims=JSON.parse(Buffer.from(lobby.ticket(late,room.id,'player').ticket.split('.')[0],'base64url').toString());
    assert.equal(claims.admissionEpoch,1);assert.equal(claims.displayName,late.username);
    assert.equal(lobby.get(room.id).members.filter(member=>member.accountId===late.id).length,1);
    await lobby.flush();const restored=new Lobby(host,key,'ws://localhost',()=>1000,'',database);await restored.restore();
    assert.equal(JSON.parse(Buffer.from(restored.ticket(late,room.id,'player').ticket.split('.')[0],'base64url').toString()).admissionEpoch,1);
    await restored.leave(late,room.id);await restored.joinGame(late,owner.id,'第三次');
    assert.equal(JSON.parse(Buffer.from(restored.ticket(late,room.id,'player').ticket.split('.')[0],'base64url').toString()).admissionEpoch,2);
  }finally{await database.close();}
});
