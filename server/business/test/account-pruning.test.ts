import test from 'node:test';
import assert from 'node:assert/strict';
import { openDatabase } from '../src/database.js';
import { ensurePartySchema } from '../src/parties.js';
import { ensureHistorySchema } from '../src/player-history.js';
import { ensurePlayerSocialSchema } from '../src/player-social.js';
import { ensureSporeSchema } from '../src/spores.js';
import { pruneAccounts } from '../src/account-pruning.js';

async function fixture(){
  const db=await openDatabase(undefined,'memory://');await ensurePartySchema(db);await ensureHistorySchema(db);
  await ensurePlayerSocialSchema(db);await ensureSporeSchema(db);
  for(const [id,username]of [['a','bob123123'],['b','bob321321'],['x','test_x'],['y','test_y']]){
    await db.query('INSERT INTO accounts(id,username,nickname,password_hash,created_at)VALUES($1,$2,$2,$3,1)',[id,username,'private-hash-'+id]);
    await db.query('INSERT INTO sessions(id,account_id,access_hash,refresh_hash,access_expires,refresh_expires)VALUES($1,$1,$2,$3,999,999)',[id,'access-'+id,'refresh-'+id]);
    await db.query('INSERT INTO player_spore_grants(account_id,spore_id,granted_at)VALUES($1,5,1)',[id]);
    await db.query('INSERT INTO player_spore_loadouts(account_id,spore_id)VALUES($1,5)',[id]);
    await db.query('INSERT INTO player_rank_awards(award_id,account_id,room_id,room_generation,request_id,points,rules_version,recorded_at)VALUES($1,$1,$1,1,$1,100,1,1)',[id]);
    await db.query('INSERT INTO player_social(account_id,signature)VALUES($1,$2)',[id,'signature-'+id]);
  }
  await db.query("INSERT INTO player_social_edges(actor_id,target_id,kind,created_at)VALUES('a','b','follow',1),('b','a','follow',1),('x','a','follow',1)");
  await db.query("INSERT INTO friendships VALUES('kept','a','b','accepted',1,1),('removed','a','x','accepted',1,1)");
  await db.query("INSERT INTO player_social_friend_migrations VALUES('kept'),('removed')");
  for(const [id,host]of [['KEPT','a'],['MIXED','a'],['TEST','x']]){
    await db.query(`INSERT INTO lobby_rooms(id,generation,version,name,mode,host_id,state,allow_spectators,request_id,created_at,expires_at)
      VALUES($1,1,1,$1,'free',$2,'waiting',true,$1,1,0)`,[id,host]);
    await db.query('INSERT INTO lobby_members VALUES($1,$2,0,true,0,NULL)',[id,host]);
  }
  await db.query("INSERT INTO lobby_members VALUES('MIXED','x',0,true,1,NULL)");
  await db.query("INSERT INTO parties VALUES('P','a',1,1,1)");
  await db.query("INSERT INTO party_members(party_id,account_id,joined_at)VALUES('P','a',1),('P','x',1)");
  await db.query(`INSERT INTO match_attempts(id,account_id,mode,state,version,created_at,party_id,group_members)
    VALUES('queue','a','teams','queued',1,1,'P',$1)`,[JSON.stringify([{id:'a'},{id:'x'}])]);
  for(const [room,accounts]of [['KEPT-HISTORY',['a','x']],['TEST-HISTORY',['x']]] as const){
    await db.query('INSERT INTO history_matches VALUES($1,1,$1,$1,$2)',[room,JSON.stringify({members:accounts.map(accountId=>({accountId}))})]);
    await db.query('INSERT INTO history_participant_rosters VALUES($1,1,$1,$2)',[room,JSON.stringify(accounts.map(accountId=>({accountId})))]);
  }
  // Optional/future account feature must also be removed through its real FK.
  await db.query('CREATE TABLE future_account_data(account_id text REFERENCES accounts(id),value text)');
  await db.query("INSERT INTO future_account_data VALUES('a','keep'),('x','remove')");
  return db;
}
test('offline pruning keeps both exact accounts and preserves their credentials, sessions, ranks and spores',async()=>{
  const db=await fixture();try{
    const result=await pruneAccounts(db,['bob123123','bob321321']);
    assert.equal(result.beforeAccounts,4);assert.equal(result.afterAccounts,2);assert.equal(result.deletedAccounts,2);
    assert.equal(result.personalDataPreserved,true);assert.deepEqual(result.keptUsernames,['bob123123','bob321321']);
    for(const table of ['accounts','sessions','player_rank_awards','player_spore_grants','player_spore_loadouts','player_social'])
      assert.equal((await db.query(`SELECT count(*)::int AS count FROM ${table}`)).rows[0].count,2);
    assert.deepEqual((await db.query('SELECT id FROM lobby_rooms ORDER BY id')).rows,[{id:'KEPT'}]);
    assert.equal((await db.query('SELECT count(*)::int AS count FROM parties')).rows[0].count,0);
    assert.equal((await db.query('SELECT count(*)::int AS count FROM match_attempts')).rows[0].count,0);
    assert.deepEqual((await db.query('SELECT id FROM friendships')).rows,[{id:'kept'}]);
    assert.deepEqual((await db.query('SELECT relation_id FROM player_social_friend_migrations')).rows,[{relation_id:'kept'}]);
    assert.equal((await db.query('SELECT count(*)::int AS count FROM player_social_edges')).rows[0].count,2);
    assert.deepEqual((await db.query('SELECT room_id FROM history_matches')).rows,[{room_id:'KEPT-HISTORY'}]);
    assert.deepEqual((await db.query('SELECT account_id FROM future_account_data')).rows,[{account_id:'a'}]);
    const again=await pruneAccounts(db,['bob123123','bob321321']);assert.equal(again.deletedAccounts,0);
  }finally{await db.close();}
});
test('missing keep-account rolls back, while archived mixed authorities cannot reappear from lobby state',async()=>{
  const db=await fixture();try{
    await assert.rejects(pruneAccounts(db,['bob123123','missing_user']),/does not exist/);
    assert.equal((await db.query('SELECT count(*)::int AS count FROM accounts')).rows[0].count,4);
    await pruneAccounts(db,['bob123123','bob321321'],['KEPT']);
    assert.equal((await db.query('SELECT count(*)::int AS count FROM lobby_rooms')).rows[0].count,0);
  }finally{await db.close();}
});
