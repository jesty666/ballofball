import test from 'node:test';
import assert from 'node:assert/strict';
import { openDatabase } from '../src/database.js';
import { ensureHistorySchema, HistoryService } from '../src/player-history.js';
import type { AuthoritativePlayerResult, HistorySpecification } from '../src/player-history.js';
import type { CreationPermit, RoomHost } from '../src/lobby.js';
import { Lobby } from '../src/lobby.js';
import type { Account } from '../src/auth.js';
import { HistoryReconciler, HistoryRoomHost } from '../src/history-room-host.js';
import type { HistoryReader, HostHistorySnapshot } from '../src/history-room-host.js';

const spec: HistorySpecification = { roomId: 'DECORATED', roomGeneration: 1, requestId: 'decorated-start', mode: 'free',
  players: 1, members: [{ accountId: 'player', playerSlot: 0, nickname: '历史' }] };
const result: AuthoritativePlayerResult = { schemaVersion: 1, roomId: spec.roomId, roomGeneration: 1,
  requestId: spec.requestId, mode: 'free', accountId: 'player', playerSlot: 0, nickname: '历史', outcome: 'left',
  rank: 1, rankScope: 'player', finalMass: 88, bodyIngestions: 0, playerEliminations: 0,
  aliveTicks: 25, aliveSeconds: 1, elapsedSeconds: 1, startedAtUnixMs: 1000, endedAtUnixMs: 2000, tick: 25,
  statisticsScope: 'authoritative_player_bodies_and_alive_ticks_v1' };

class Host implements RoomHost, HistoryReader {
  wire: object[] = [];
  published = false;
  removed = false;
  pageOffsets: number[] = [];
  failSnapshotReads = false;
  retiredAccounts = new Set<string>();
  snapshot: HostHistorySnapshot = { schemaVersion: 1, spec, startedAtUnixMs: 1000, results: [result] };
  async prepare(value: object) { this.wire.push(value); return { bootEpoch: '1', nonce: '1' }; }
  async provision(value: object, _permit: CreationPermit) {
    this.wire.push(value);
    const actual = value as HistorySpecification;
    this.snapshot = { ...this.snapshot, spec: actual, results: [{ ...result,
      roomId: actual.roomId, roomGeneration: actual.roomGeneration, requestId: actual.requestId,
      mode: actual.mode, nickname: actual.members[0].nickname }] };
  }
  async retire(_roomId: string, accountId: string) { this.published = true; this.retiredAccounts.add(accountId); }
  async remove() { this.published = true; this.removed = true; }
  async exists() { return !this.removed; }
  async reconcileOrFence(): Promise<'existing' | 'fenced'> { return this.removed ? 'fenced' : 'existing'; }
  async health() { return true; }
  async historyPage(offset: number, limit: number) {
    this.pageOffsets.push(offset);
    const rooms = this.published ? [this.snapshot] : [];
    return { total: rooms.length, offset, limit, rooms: rooms.slice(offset, offset + limit) };
  }
  async historySnapshot() {
    if (this.failSnapshotReads) throw new Error('history_snapshot_temporarily_unavailable');
    return this.published ? this.snapshot : null;
  }
}

async function database() {
  const database = await openDatabase(undefined, 'memory://');
  await ensureHistorySchema(database);
  await database.query("INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES('player','player','历史','unused',1)");
  return database;
}

test('room decorator persists metadata first and sends the unchanged authority specification', async () => {
  const db = await database();
  try {
    const history = new HistoryService(db), inner = new Host();
    const host = new HistoryRoomHost(inner, history, () => ({ source: 'custom', name: '自建房' }));
    const permit = await host.prepare(spec);
    assert.equal((await history.lookup(spec.roomId, 1, spec.requestId))?.source, 'custom');
    await host.provision(spec, permit);
    assert.deepEqual(inner.wire, [spec, spec]);
    assert.equal(Object.hasOwn(inner.wire[0], 'source'), false);
    await host.retire(spec.roomId, 'player');
    assert.equal((await history.history('player', 'player')).records[0].source, 'custom');
    await host.remove(spec.roomId, 1);
    assert.equal(inner.removed, true);
    const restoredBusiness = new HistoryService(db);
    await new HistoryReconciler(restoredBusiness, inner).pollPage();
    const records = await restoredBusiness.history('player', 'player');
    assert.equal(records.total, 1);
    assert.equal(records.records[0].roomName, '自建房');
  } finally { await db.close(); }
});

test('failed database harvest leaves the durable host result and retries the same page', async () => {
  const db = await database();
  class FlakyHistory extends HistoryService {
    failNext = true;
    override async record(spec: HistorySpecification, result: AuthoritativePlayerResult) {
      if (this.failNext) { this.failNext = false; throw new Error('temporary_result_database_failure'); }
      return super.record(spec, result);
    }
  }
  try {
    const history = new FlakyHistory(db), inner = new Host(); inner.published = true;
    const reconciler = new HistoryReconciler(history, inner);
    await assert.rejects(reconciler.pollPage(), /temporary_result_database_failure/);
    assert.equal(inner.snapshot.results.length, 1);
    await reconciler.pollPage(); await reconciler.pollPage();
    assert.deepEqual(inner.pageOffsets, [0, 0, 0]);
    const records = await history.history('player', 'player');
    assert.equal(records.total, 1);
    assert.equal(records.records[0].source, 'unknown');
    assert.equal(records.records[0].roomName, null);
  } finally { await db.close(); }
});

test('retirement persistence errors can recover after room removal without losing the original source', async () => {
  const db = await database();
  class FlakyHistory extends HistoryService {
    failNext = true;
    override async record(spec: HistorySpecification, result: AuthoritativePlayerResult) {
      if (this.failNext) { this.failNext = false; throw new Error('database_offline'); }
      return super.record(spec, result);
    }
  }
  try {
    const history = new FlakyHistory(db), inner = new Host();
    const host = new HistoryRoomHost(inner, history, () => ({ source: 'matchmaking', name: '组队匹配' }));
    await host.prepare(spec);
    await host.retire(spec.roomId, 'player');
    assert.equal(host.reconciler.lastSyncError, 'database_offline');
    assert.equal(inner.published, true);
    await host.remove(spec.roomId, 1);
    await host.reconciler.pollPage();
    const records = await history.history('player', 'player');
    assert.equal(records.total, 1);
    assert.equal(records.records[0].source, 'matchmaking');
    assert.equal(records.records[0].endedAtUnixMs, 2000);
  } finally { await db.close(); }
});

test('real Lobby leave releases membership after authority commits even when post-commit history HTTP or result writes fail', async () => {
  for (const failure of ['http', 'database'] as const) {
    const db = await database();
    class HistoryWithUnavailableResults extends HistoryService {
      resultsUnavailable = false;
      override async record(spec: HistorySpecification, result: AuthoritativePlayerResult) {
        if (this.resultsUnavailable) throw new Error('result_database_temporarily_unavailable');
        return super.record(spec, result);
      }
    }
    try {
      const history = new HistoryWithUnavailableResults(db), inner = new Host();
      let lobby: Lobby;
      const host = new HistoryRoomHost(inner, history, id => ({ source: 'custom', name: lobby.get(id).name }));
      lobby = new Lobby(host, 'history-lobby-key-with-at-least-32-bytes', 'ws://localhost', Date.now, '', db);
      await lobby.restore();
      const account: Account = { id: 'player', username: 'player', nickname: '历史' };
      const room = lobby.create(account, 'free', '真实退局集成');
      lobby.ready(account, room.id, true); await lobby.start(account, room.id);
      if (failure === 'http') inner.failSnapshotReads = true;
      else history.resultsUnavailable = true;
      await lobby.leave(account, room.id);
      await lobby.flush();
      assert.equal(inner.retiredAccounts.has(account.id), true);
      assert.equal(inner.removed, true);
      assert.equal(lobby.current(account).room, null, 'Business /me must not claim an authority-retired member can resume');
      assert.equal(lobby.current(account).match, null);
      assert.equal(lobby.list().length, 0);
      assert.equal((await db.query('SELECT id FROM lobby_rooms')).rows.length, 0);
      assert.match(host.reconciler.lastSyncError ?? '', /temporarily_unavailable/);
      assert.equal((await history.history(account, account.id)).total, 0);
      assert.equal(inner.snapshot.results.length, 1, 'History failure must not consume the authority outbox');
      inner.failSnapshotReads = false; history.resultsUnavailable = false;
      await host.reconciler.pollPage(); await host.reconciler.pollPage();
      assert.equal(host.reconciler.lastSyncError, null);
      const records = await history.history(account, account.id);
      assert.equal(records.total, 1);
      assert.equal(records.records[0].source, 'custom');
      assert.equal(records.records[0].roomName, '真实退局集成');
      const restored = new Lobby(host, 'history-lobby-key-with-at-least-32-bytes', 'ws://localhost', Date.now, '', db);
      await restored.restore();
      assert.equal(restored.current(account).room, null);
    } finally { await db.close(); }
  }
});

test('existing-room recovery persists business source before the first outbox poll', async () => {
  for (const recovery of ['exists', 'reconcile'] as const) {
    const db = await database();
    try {
      const history = new HistoryService(db), inner = new Host(); inner.published = true;
      const host = new HistoryRoomHost(inner, history, () => ({ source: 'matchmaking', name: '恢复的匹配' }));
      if (recovery === 'exists') assert.equal(await host.exists(spec.roomId, 1, spec.requestId, spec), true);
      else assert.equal(await host.reconcileOrFence(spec.roomId, 1, spec.requestId, spec), 'existing');
      await host.reconciler.pollPage();
      const records = await history.history('player', 'player');
      assert.equal(records.records[0].source, 'matchmaking');
      assert.equal(records.records[0].roomName, '恢复的匹配');
    } finally { await db.close(); }
  }
});
