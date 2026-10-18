import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { openDatabase } from '../src/database.js';
import { HistoryService, ensureHistorySchema } from '../src/player-history.js';
import type { AuthoritativePlayerResult, HistorySpecification } from '../src/player-history.js';
import type { Database } from '../src/database.js';

const spec: HistorySpecification = { roomId: 'HISTORY', roomGeneration: 1, requestId: 'start-history', mode: 'free',
  players: 3, source: 'custom', roomName: '一起玩', members: [
    { accountId: 'first', playerSlot: 0, nickname: '第一位' }, { accountId: 'friend', playerSlot: 1, nickname: '好友' }] };
const result: AuthoritativePlayerResult = { schemaVersion: 1, roomId: spec.roomId, roomGeneration: 1,
  requestId: spec.requestId, mode: 'free', accountId: 'first', playerSlot: 0, nickname: '第一位', outcome: 'finished',
  rank: 1, rankScope: 'player', finalMass: 1234, bodyIngestions: 7, playerEliminations: 2, aliveTicks: 22000,
  aliveSeconds: 880, elapsedSeconds: 900, startedAtUnixMs: 1000, endedAtUnixMs: 901000, tick: 22500,
  statisticsScope: 'authoritative_player_bodies_and_alive_ticks_v1' };

async function initialize(database: Database) {
  await ensureHistorySchema(database);
  await ensureHistorySchema(database);
  for (const id of ['first', 'friend', 'stranger']) await database.query(`INSERT INTO accounts
    (id,username,nickname,password_hash,created_at) VALUES($1,$1,$1,'unused',1) ON CONFLICT DO NOTHING`, [id]);
}

test('late participant history is append-only, frozen departures survive reused slots, and final board uses the latest seat identity',async()=>{
  const database=await openDatabase(undefined,'memory://');
  try{
    await initialize(database);const history=new HistoryService(database);
    const original=await history.registerMatch({...spec,allowSpectators:false});
    const departure={...result,outcome:'left' as const};await history.record(original,departure);
    const late={accountId:'stranger',playerSlot:0,nickname:'西瓜'};
    await history.registerParticipants(original,[...original.members,late]);
    // Older outbox images may arrive after a newer one; they cannot erase identities.
    await history.registerParticipants(original,original.members);
    assert.equal((await history.lookup(spec.roomId,1,spec.requestId))!.members.length,2,'Initial provisioning specification was rewritten');
    await history.record(original,{...result,...late,finalMass:200,bodyIngestions:0,playerEliminations:0,aliveTicks:100,aliveSeconds:4});
    assert.equal((await history.history('stranger','stranger')).records[0].nickname,'西瓜');
    assert.equal((await history.history('first','first')).records[0].outcome,'left');
    await assert.rejects(history.registerParticipants(original,[...original.members,{...late,nickname:'篡改'}]),/history_participants_conflict/);
    await assert.rejects(history.registerParticipants(original,[late]),/invalid_host_participants/);
    const board={schemaVersion:1 as const,roomId:spec.roomId,roomGeneration:1,requestId:spec.requestId,mode:'free' as const,
      phase:'finished' as const,tick:18000,elapsedSeconds:720,endedAtUnixMs:721000,rankScope:'player' as const,teams:[],
      rows:[{...late,teamId:0,isAi:false,rank:1,finalMass:200},
        {...spec.members[1],teamId:0,isAi:false,rank:2,finalMass:100},
        {accountId:null,playerSlot:2,nickname:'球友3',teamId:0,isAi:true,rank:3,finalMass:50}].map(row=>({...row,
          bodyIngestions:0,playerEliminations:0,aliveTicks:100,aliveSeconds:4,statisticsScope:'authoritative_player_bodies_and_alive_ticks_v1' as const}))};
    await history.recordLeaderboard(original,board);
    assert.equal((await history.leaderboard('stranger',spec.roomId,1,spec.requestId)).board!.rows[0].accountId,'stranger');
    await assert.rejects(history.leaderboard('unknown',spec.roomId,1,spec.requestId),/leaderboard_forbidden/);
    assert.equal((await history.history('first','first')).records[0].finalMass,departure.finalMass);
  }finally{await database.close();}
});

test('authoritative results are durable, immutable and exactly once after business restart', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'ball-player-history-'));
  let database = await openDatabase(undefined, directory);
  try {
    await initialize(database);
    const first = new HistoryService(database, () => 902000);
    const entry = await first.record(spec, result);
    assert.equal((await first.record(spec, { ...result })).id, entry.id);
    await assert.rejects(first.record(spec, { ...result, finalMass: 2 }), /history_result_conflict/);
    await database.close(); database = await openDatabase(undefined, directory);
    await ensureHistorySchema(database);
    const restored = new HistoryService(database);
    assert.equal((await restored.record(spec, result)).id, entry.id);
    const history = await restored.history('first', 'first');
    assert.equal(history.total, 1);
    assert.equal(history.records[0].source, 'custom');
    assert.equal(history.records[0].nickname, '第一位');
    assert.equal(history.records[0].finalMass, 1234);
    assert.equal(history.records[0].bodyIngestions, 7);
    assert.equal(history.records[0].playerEliminations, 2);
    assert.equal(history.records[0].aliveSeconds, 880);
    assert.equal(history.records[0].startedAtUnixMs, 1000);
    const profile = await restored.profile('first', 'first');
    assert.equal(profile.statistics.recordedMatches, 1);
    assert.equal(profile.statistics.wins, 1);
    assert.equal(profile.statistics.bodyIngestions, 7);
    assert.equal(profile.officialRank, null);
  } finally { await database.close(); await rm(directory, { recursive: true, force: true }); }
});

test('only self and accepted friends may read a profile or match details; revocation is immediate', async () => {
  const database = await openDatabase(undefined, 'memory://');
  try {
    await initialize(database);
    const history = new HistoryService(database);
    await history.record(spec, result);
    await assert.rejects(history.profile('stranger', 'first'), /profile_forbidden/);
    await assert.rejects(history.history('friend', 'first'), /profile_forbidden/);
    await database.query(`INSERT INTO friendships(id,requester_id,addressee_id,status,created_at,updated_at)
      VALUES('friendship','first','friend','pending',1,1)`);
    await assert.rejects(history.profile('friend', 'first'), /profile_forbidden/);
    await database.query("UPDATE friendships SET status='accepted' WHERE id='friendship'");
    assert.equal((await history.profile('friend', 'first')).friends, 1);
    assert.equal((await history.history('friend', 'first')).records.length, 1);
    await database.query("DELETE FROM friendships WHERE id='friendship'");
    await assert.rejects(history.history('friend', 'first'), /profile_forbidden/);
    assert.equal((await history.history('first', 'first')).records.length, 1);
  } finally { await database.close(); }
});

test('legacy coverage and dates remain null rather than manufacturing zero statistics or recovery timestamps', async () => {
  const database = await openDatabase(undefined, 'memory://');
  try {
    await initialize(database);
    const history = new HistoryService(database, () => 999000);
    await history.record(spec, result);
    const legacy = { ...result, roomGeneration: 2, requestId: 'legacy-start', outcome: 'left' as const,
      rank: 2, bodyIngestions: null, playerEliminations: null, aliveTicks: null, aliveSeconds: null,
      startedAtUnixMs: null, endedAtUnixMs: null, statisticsScope: 'legacy_unknown' as const };
    await history.record({ ...spec, source: undefined, roomGeneration: 2, requestId: legacy.requestId }, legacy);
    const records = await history.history('first', 'first', 0, 1);
    assert.equal(records.total, 2); assert.equal(records.records.length, 1);
    assert.equal(records.records[0].endedAtUnixMs, null);
    assert.equal(records.records[0].startedAtUnixMs, null);
    assert.equal(records.records[0].source, 'unknown');
    assert.equal(records.records[0].bodyIngestions, null);
    const profile = await history.profile('first', 'first');
    assert.equal(profile.statistics.recordedMatches, 2);
    assert.equal(profile.statistics.completedMatches, 1);
    assert.equal(profile.statistics.departedMatches, 1);
    assert.equal(profile.statistics.bodyIngestions, null);
    assert.equal(profile.statistics.playerEliminations, null);
    assert.equal(profile.statistics.knownBodyIngestionMatches, 1);
    await assert.rejects(history.history('first', 'first', 0, 101), /invalid_pagination/);
    await assert.rejects(history.history('first', 'first', -1, 10), /invalid_pagination/);
  } finally { await database.close(); }
});

test('record rejects forged roster, identity, rank and statistics while preserving prior records', async () => {
  const database = await openDatabase(undefined, 'memory://');
  try {
    await initialize(database);
    const history = new HistoryService(database);
    for (const patch of [{ nickname: '伪造' }, { playerSlot: 2 }, { accountId: 'stranger' }, { rank: 0 },
      { roomGeneration: 2 }, { mode: 'teams' }, { aliveTicks: 22501 }, { finalMass: NaN },
      { bodyIngestions: null }, { playerEliminations: 8 }, { aliveSeconds: 123 }, { endedAtUnixMs: -1 }])
      await assert.rejects(history.record(spec, { ...result, ...patch } as AuthoritativePlayerResult), /invalid_history_result/);
    assert.equal((await history.history('first', 'first')).total, 0);
    await history.record({ ...spec, source: 'matchmaking' }, result);
    assert.equal((await history.history('first', 'first')).records[0].source, 'matchmaking');
  } finally { await database.close(); }
});

test('registered match metadata survives restart and live-room deletion for host outbox reconciliation', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'ball-history-index-'));
  let database = await openDatabase(undefined, directory);
  try {
    await initialize(database);
    let history = new HistoryService(database);
    await history.registerMatch(spec);
    await history.registerMatch({ ...spec, members: [...spec.members].reverse() });
    await assert.rejects(history.registerMatch({ ...spec, source: 'matchmaking' }), /history_match_conflict/);
    await assert.rejects(history.registerMatch({ ...spec, members: [] }), /history_match_conflict/);
    await database.close(); database = await openDatabase(undefined, directory);
    await ensureHistorySchema(database); history = new HistoryService(database);
    assert.equal((await history.lookup(spec.roomId, 1, spec.requestId))?.source, 'custom');
    assert.equal(await history.lookup(spec.roomId, 2, spec.requestId), null);
    // The actual host knows no source/name; use the durable start index.
    const { source: _source, roomName: _name, ...hostSpec } = spec;
    await history.record(hostSpec, result);
    await history.record(hostSpec, result);
    const records = await history.history('first', 'first');
    assert.equal(records.total, 1);
    assert.equal(records.records[0].source, 'custom');
    assert.equal(records.records[0].roomName, '一起玩');
  } finally { await database.close(); await rm(directory, { recursive: true, force: true }); }
});
