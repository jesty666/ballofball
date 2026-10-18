import test from 'node:test';
import assert from 'node:assert/strict';
import { Lobby, MatchSearchRules, type Mode, type RoomHost } from '../src/lobby.js';
import type { Account } from '../src/auth.js';

class Host implements RoomHost {
  specs: any[]=[]; rooms=new Map<string,any>();
  async prepare(){return{bootEpoch:'1',nonce:'search'};}
  async provision(spec:any){this.specs.push(spec);this.rooms.set(spec.roomId,spec);}
  async exists(id:string){return this.rooms.has(id);}
  async reconcileOrFence(id:string):Promise<'existing'|'fenced'>{return this.rooms.has(id)?'existing':'fenced';}
  async health(){return true;}async retire(){}async remove(id:string){this.rooms.delete(id);}
}
function fixture(){
  let now=100000;const host=new Host(),lobby=new Lobby(host,'search-policy-key-at-least-32-characters','ws://localhost',()=>now);
  const accounts:Account[]=Array.from({length:10},(_,i)=>({id:`search-${i}`,username:`search_${i}`,nickname:`玩家${i}`}));
  const at=(elapsed:number,online=true)=>{now=100000+elapsed;if(online)for(const account of accounts)lobby.touch(account);};at(0);
  return{host,lobby,accounts,at};
}
for(const mode of ['free','teams'] as const){
  test(`${mode} always searches 10 seconds before assigning two human opponents`,async()=>{
    const f=fixture(),[a,b]=f.accounts;const first=f.lobby.match(a,mode),second=f.lobby.match(b,mode);
    for(const elapsed of [0,2000,9999]){f.at(elapsed);await f.lobby.maintain();assert.equal(first.state,'queued');assert.equal(f.host.specs.length,0);}
    f.at(10000);await f.lobby.maintain();assert.equal(first.state,'assigned');assert.equal(second.roomId,first.roomId);
    assert.equal(f.host.specs[0].members.length,2);assert.equal(f.host.specs[0].players,mode==='free'?50:40);
    if(mode==='teams')assert.equal(new Set(f.host.specs[0].members.map((m:any)=>Math.floor(m.playerSlot/5))).size,2);
  });
  test(`${mode} one human waits until 20 seconds then AI fills the remaining slots`,async()=>{
    const f=fixture(),a=f.accounts[0],attempt=f.lobby.match(a,mode);
    for(const elapsed of [9999,10000,19999]){f.at(elapsed);await f.lobby.maintain();assert.equal(attempt.state,'queued');}
    f.at(20000);await f.lobby.maintain();assert.equal(attempt.state,'assigned');assert.equal(f.host.specs.length,1);
    assert.equal(f.host.specs[0].members.length,1);assert.equal(f.host.specs[0].players,mode==='free'?50:40);
    assert.equal(attempt.matchedPlayers,1,'AI must not inflate the real-human matching counter');
  });
}
test('one five-person party is one side; it cannot count its teammates as human opponents',async()=>{
  const f=fixture(),attempt=f.lobby.matchParty(f.accounts[0],'ONE-SIDE',f.accounts.slice(0,5));
  f.at(10000);await f.lobby.maintain();assert.equal(attempt.state,'queued');assert.equal(attempt.queuedPlayers,5);
  f.at(19999);await f.lobby.maintain();assert.equal(attempt.state,'queued');
  f.at(20000);await f.lobby.maintain();assert.equal(attempt.state,'assigned');
  assert.equal(f.host.specs[0].members.length,5);assert.equal(new Set(f.host.specs[0].members.map((m:any)=>Math.floor(m.playerSlot/5))).size,1);
});
test('an opponent arriving during the 10–20 second window joins immediately without splitting either party',async()=>{
  const f=fixture(),attempt=f.lobby.matchParty(f.accounts[0],'SIDE-A',f.accounts.slice(0,5));
  f.at(15000);await f.lobby.maintain();assert.equal(attempt.state,'queued');
  const enemy=f.lobby.matchParty(f.accounts[5],'SIDE-B',f.accounts.slice(5,8));await f.lobby.maintain();
  assert.equal(attempt.state,'assigned');assert.equal(enemy.roomId,attempt.roomId);
  assert.equal(f.host.specs[0].members.length,8);assert.equal(new Set(f.host.specs[0].members.map((m:any)=>Math.floor(m.playerSlot/5))).size,2);
});
test('cancel remains queued before assignment and offline users never get a phantom AI match',async()=>{
  const f=fixture(),attempt=f.lobby.match(f.accounts[0],'free');f.at(9999);f.lobby.cancel(f.accounts[0],attempt.id);
  f.at(20001);await f.lobby.maintain();assert.equal(attempt.state,'cancelled');assert.equal(f.host.specs.length,0);
  const g=fixture(),offline=g.lobby.match(g.accounts[0],'free');g.at(20001,false);await g.lobby.maintain();
  assert.equal(offline.state,'queued');assert.equal(g.host.specs.length,0);
  g.at(21000);await g.lobby.maintain();assert.equal(offline.state,'assigned','The fallback cannot lose the queue to the former 30-second timeout');
  const h=fixture(),expired=h.lobby.match(h.accounts[0],'free');h.at(120001,false);await h.lobby.maintain();assert.equal(expired.state,'expired');
  assert.deepEqual(MatchSearchRules,{minimumSeconds:10,aiFallbackSeconds:20,attemptTimeoutSeconds:120});
});
