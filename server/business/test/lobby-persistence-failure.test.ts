import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import type { Database } from '../src/database.js';
import { openDatabase } from '../src/database.js';
import { createApp } from '../src/app.js';
import { ApiError, type Account } from '../src/auth.js';
import { Lobby, type RoomHost } from '../src/lobby.js';

const key = 'persistence-failure-fixture-at-least-32-bytes';
const first: Account = { id: 'failure-a', username: 'failure_a', nickname: '第一位' };
const second: Account = { id: 'failure-b', username: 'failure_b', nickname: '第二位' };
class Host implements RoomHost {
  rooms = new Map<string, object>();
  private sequence = 0;
  async prepare() { return { bootEpoch: '1', nonce: String(++this.sequence) }; }
  async reconcileOrFence(id: string): Promise<'existing' | 'fenced'> { return await this.exists(id) ? 'existing' : 'fenced'; }
  async provision(spec: object) { this.rooms.set((spec as { roomId: string }).roomId, spec); }
  async remove(id: string) { this.rooms.delete(id); }
  async retire() {}
  async health() { return true; }
  async exists(id: string) { return this.rooms.has(id); }
}
function gate() {
  let entered!: () => void, release!: () => void;
  return { entered: new Promise<void>(resolve => { entered = resolve; }),
    waiting: new Promise<void>(resolve => { release = resolve; }), signal: () => entered(), release: () => release() };
}
type Write = { key: string; operation: 'save' | 'delete'; sql: string; params: unknown[] };
class FaultDatabase implements Database {
  failures = new Set<string>();
  failAllRoomSaves = false;
  writes: Write[] = [];
  block?: ReturnType<typeof gate>;
  closed = false;
  constructor(readonly backing: Database) {}
  private async before(sql: string, params: unknown[] = []) {
    const operation = /^INSERT INTO (lobby_rooms|match_attempts)/.test(sql) ? 'save' :
      /^DELETE FROM (lobby_rooms|match_attempts)/.test(sql) ? 'delete' : undefined;
    const type = /^(?:INSERT INTO|DELETE FROM) lobby_rooms/.test(sql) ? 'room' : 'attempt';
    if (!operation) return;
    const write = { key: type + ':' + params[0], operation, sql, params: [...params] } as Write;
    this.writes.push(write);
    if (this.block) { const block = this.block; this.block = undefined; block.signal(); await block.waiting; }
    if (this.failures.has(write.key + ':' + operation) || this.failAllRoomSaves && type === 'room' && operation === 'save')
      throw new Error('private-database-failure-detail');
  }
  query<T extends Record<string, unknown> = Record<string, unknown>>(sql: string, params?: unknown[]) {
    return this.scoped(this.backing).query<T>(sql, params);
  }
  private scoped(database: Database): Database {
    return { query: async <T extends Record<string, unknown>>(sql: string, params?: unknown[]) => {
      await this.before(sql, params); return database.query<T>(sql, params);
    }, transaction: () => { throw new Error('Nested fixture transaction'); }, close: async () => {} };
  }
  transaction<T>(work: (database: Database) => Promise<T>) { return this.backing.transaction(scoped => work(this.scoped(scoped))); }
  async close() { this.closed = true; await this.backing.close(); }
}
async function createDatabase(directory = 'memory://') {
  const database = new FaultDatabase(await openDatabase(undefined, directory));
  for (const account of [first, second]) await database.query(
    'INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$2,$3,$4,$5)',
    [account.id, account.username, account.nickname, 'fixture-unused', 1]);
  return database;
}
const unavailable = (error: unknown) => error instanceof ApiError && error.status === 503 && error.code === 'lobby_persistence_unavailable';
// These fixtures isolate persistence/fencing under the old short free queue.
// Production 15/30-second policy has independent fake-clock boundary tests.
const lobby = (database: Database, host = new Host(), now = Date.now) => new Lobby(host, key, 'ws://fixture', now, '', database,
  {minimumSeconds:0,aiFallbackSeconds:2,attemptTimeoutSeconds:30});

test('Failed room save is reported, retained and retried into restartable state', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'ball-lobby-failure-restart-'));
  const database = await createDatabase(directory), host = new Host(), firstLobby = lobby(database, host);
  try {
    await firstLobby.restore(); database.failAllRoomSaves = true;
    const room = firstLobby.create(first, 'free', '失败保存');
    await assert.rejects(firstLobby.flush(), unavailable);
    assert.equal(firstLobby.get(room.id).state, 'waiting', 'Failure must not pretend to roll back in-memory mutation');
    assert.equal((await database.backing.query('SELECT id FROM lobby_rooms')).rows.length, 0);
    assert.deepEqual(firstLobby.persistenceStatus(), { ready: false, dirtyCount: 1 });
    database.failAllRoomSaves = false; await firstLobby.flush();
    assert.deepEqual(firstLobby.persistenceStatus(), { ready: true, dirtyCount: 0 });
    await database.close();
    const reopened = new FaultDatabase(await openDatabase(undefined, directory));
    try {
      const restarted = lobby(reopened, host); await restarted.restore();
      assert.equal(restarted.current(first).room?.id, room.id);
      assert.equal(restarted.get(room.id).members[0].nickname, first.nickname);
    } finally { await reopened.close(); }
  } finally { if (!database.closed) await database.close(); await rm(directory, { recursive: true, force: true }); }
});

test('Unrelated successful attempt does not clear a failed room; latest attempt revision recovers', async () => {
  const database = await createDatabase(), firstLobby = lobby(database);
  try {
    const room = firstLobby.create(first, 'free', '故障隔离');
    database.failures.add('room:' + room.id + ':save');
    await assert.rejects(firstLobby.flush(), unavailable);
    const attempt = firstLobby.match(second, 'free');
    await assert.rejects(firstLobby.flush(), unavailable);
    assert.equal((await database.backing.query('SELECT id FROM match_attempts WHERE id=$1', [attempt.id])).rows.length, 1);
    assert.equal(firstLobby.persistenceStatus().ready, false);
    database.failures.clear(); await firstLobby.flush();
    database.failures.add('attempt:' + attempt.id + ':save');
    firstLobby.cancel(second, attempt.id); await assert.rejects(firstLobby.flush(), unavailable);
    assert.equal((await database.backing.query<{ state: string }>('SELECT state FROM match_attempts WHERE id=$1', [attempt.id])).rows[0].state, 'queued');
    database.failures.clear(); await firstLobby.flush();
    const restarted = lobby(database); await restarted.restore();
    assert.equal(restarted.current(second).match, null, 'A cancelled attempt revived after restart');
  } finally { await database.close(); }
});

test('Failed room and attempt deletes remain dirty until recovery', async () => {
  const database = await createDatabase(); let now = 1_000_000;
  const firstLobby = lobby(database, new Host(), () => now);
  try {
    const room = firstLobby.create(first, 'free', '失败删除'); await firstLobby.flush();
    database.failures.add('room:' + room.id + ':delete');
    await firstLobby.leave(first, room.id); await assert.rejects(firstLobby.flush(), unavailable);
    assert.equal((await database.backing.query('SELECT id FROM lobby_rooms WHERE id=$1', [room.id])).rows.length, 1);
    database.failures.clear(); await firstLobby.flush();
    const restarted = lobby(database); await restarted.restore();
    assert.equal(restarted.current(first).room, null, 'Deleted room revived after recovery');
    const attempt = firstLobby.match(second, 'free'); firstLobby.cancel(second, attempt.id); await firstLobby.flush();
    database.failures.add('attempt:' + attempt.id + ':delete'); now += 3_600_001;
    await assert.rejects(firstLobby.maintain(), unavailable);
    assert.equal((await database.backing.query('SELECT id FROM match_attempts WHERE id=$1', [attempt.id])).rows.length, 1);
    database.failures.clear(); await firstLobby.flush();
    assert.equal((await database.backing.query('SELECT id FROM match_attempts WHERE id=$1', [attempt.id])).rows.length, 0);
  } finally { await database.close(); }
});

test('Concurrent flush watermarks persist latest immutable snapshot and keys joining an active pass', async () => {
  const database = await createDatabase(), firstLobby = lobby(database);
  try {
    const block = gate(); database.block = block;
    const room = firstLobby.create(first, 'free', '并发水位'); await block.entered;
    const olderFlush = firstLobby.flush();
    firstLobby.ready(first, room.id, true);
    const attempt = firstLobby.match(second, 'free');
    const newerFlush = firstLobby.flush();
    assert.deepEqual(firstLobby.persistenceStatus(), { ready: true, dirtyCount: 2 }, 'Fresh pending writes made health fail');
    block.release(); await Promise.all([olderFlush, newerFlush]);
    const writes = database.writes.filter(write => write.key === 'room:' + room.id);
    assert.deepEqual(writes.map(write => write.params[2]), [1, 2], 'An in-flight captured snapshot mutated in place');
    assert.equal((await database.backing.query<{ ready: boolean }>('SELECT ready FROM lobby_members WHERE room_id=$1', [room.id])).rows[0].ready, true);
    assert.equal((await database.backing.query('SELECT id FROM match_attempts WHERE id=$1', [attempt.id])).rows.length, 1);
    assert.equal(firstLobby.persistenceStatus().dirtyCount, 0);
  } finally { await database.close(); }
});

test('A queued delete supersedes an in-flight save without resurrecting the room', async () => {
  const database = await createDatabase(), firstLobby = lobby(database);
  try {
    const block = gate(); database.block = block;
    const room = firstLobby.create(first, 'free', '保存后删除'); await block.entered;
    const saving = firstLobby.flush(); await firstLobby.leave(first, room.id);
    const deleting = firstLobby.flush(); block.release(); await Promise.all([saving, deleting]);
    assert.deepEqual(database.writes.filter(write => write.key === 'room:' + room.id).map(write => write.operation), ['save', 'delete']);
    assert.equal((await database.backing.query('SELECT id FROM lobby_rooms WHERE id=$1', [room.id])).rows.length, 0);
    const restarted = lobby(database); await restarted.restore(); assert.equal(restarted.current(first).room, null);
  } finally { await database.close(); }
});

test('HTTP returns stable 503, health degrades only after failure and close still releases database', async () => {
  const database = await createDatabase();
  const application = await createApp({ database, roomHost: new Host(), ticketKey: key, publicRoomUrl: 'ws://fixture', maintenance: false, logger: false });
  try {
    await application.auth.register('persistence_http', '持久化HTTP', 'fixture-password');
    const session = await application.auth.login('persistence_http', 'fixture-password');
    database.failAllRoomSaves = true;
    const response = await application.app.inject({ method: 'POST', url: '/v1/rooms', headers: { authorization: 'Bearer ' + session.accessToken },
      payload: { mode: 'free', name: 'HTTP失败保存', allowSpectators: true } });
    assert.equal(response.statusCode, 503); assert.deepEqual(response.json(), { code: 'lobby_persistence_unavailable' });
    const health = await application.app.inject({ url: '/health' });
    assert.equal(health.statusCode, 503); assert.equal(health.json().lobbyPersistenceReady, false);
    assert.equal(health.json().lobbyPersistenceDirtyCount, 1); assert.ok(!health.body.includes('private-database'));
    database.failAllRoomSaves = false; await application.lobby.flush();
    const healthy = await application.app.inject({ url: '/health' });
    assert.equal(healthy.statusCode, 200); assert.equal(healthy.json().lobbyPersistenceReady, true);
    const room = application.lobby.current(session.account).room!;
    database.failAllRoomSaves = true; application.lobby.ready(session.account, room.id, true);
    await assert.rejects(application.app.close(), unavailable); assert.equal(database.closed, true);
  } finally { if (!database.closed) await application.app.close(); }
});

test('Startup refuses readiness if restoration corrections cannot be persisted', async () => {
  const database = await createDatabase(), host = new Host(), firstLobby = lobby(database, host);
  try {
    const room = firstLobby.create(first, 'free', '启动恢复失败'); firstLobby.ready(first, room.id, true);
    await firstLobby.start(first, room.id); await firstLobby.flush(); host.rooms.clear();
    database.failAllRoomSaves = true;
    await assert.rejects(createApp({ database, roomHost: host, ticketKey: key, publicRoomUrl: 'ws://fixture', maintenance: false, logger: false }), unavailable);
  } finally { await database.close(); }
});

test('Starting must be durable before the authority is provisioned and database failure remains retryable', async () => {
  const database = await createDatabase();
  class OrderedHost extends Host {
    calls = 0;
    async provision(spec: object) {
      this.calls++;
      const row = (await database.backing.query<{ state: string; provision_spec: string; expires_at: number; creation_permit: string }>(
        'SELECT state,provision_spec,expires_at,creation_permit FROM lobby_rooms WHERE id=$1', [(spec as { roomId: string }).roomId])).rows[0];
      assert.equal(row?.state, 'starting'); assert.deepEqual(JSON.parse(row.provision_spec), spec);
      assert.ok(JSON.parse(row.creation_permit).nonce, 'Creating POST ran before its positive permit was durable');
      assert.ok(Number(row.expires_at) > Date.now()); await super.provision(spec);
    }
  }
  const host = new OrderedHost(), firstLobby = lobby(database, host);
  try {
    const room = firstLobby.create(first, 'free', '先持久后开局'); firstLobby.ready(first, room.id, true); await firstLobby.flush();
    database.failAllRoomSaves = true;
    await assert.rejects(firstLobby.start(first, room.id), unavailable);
    assert.equal(host.calls, 0, 'Authority was created despite a failed starting barrier');
    assert.equal(firstLobby.get(room.id).state, 'waiting', 'Database error left an unretryable in-memory starting room');
    database.failAllRoomSaves = false;
    await firstLobby.start(first, room.id); await firstLobby.flush();
    assert.equal(host.calls, 1); assert.equal(firstLobby.get(room.id).state, 'running');
  } finally { await database.close(); }
});

test('A failed permit persistence barrier never sends the creating POST and remains explicitly retryable', async () => {
  const database = await createDatabase();
  class PreparedHost extends Host {
    posts = 0; breakSave = true;
    async prepare() { const permit = await super.prepare(); if (this.breakSave) database.failAllRoomSaves = true; return permit; }
    async provision(spec: object) { this.posts++; await super.provision(spec); }
  }
  const host = new PreparedHost(), original = lobby(database, host);
  try {
    const room = original.create(first, 'free', '许可先持久'); original.ready(first, room.id, true);
    await assert.rejects(original.start(first, room.id), unavailable);
    assert.equal(host.posts, 0); assert.equal(original.get(room.id).state, 'waiting');
    database.failAllRoomSaves = false; host.breakSave = false;
    await original.start(first, room.id); await original.flush(); assert.equal(host.posts, 1);
  } finally { await database.close(); }
});

test('A provision that creates then times out reconciles read-only instead of reopening an editable room', async () => {
  const database = await createDatabase();
  class CreateThenThrowHost extends Host {
    calls = 0;
    async provision(spec: object) { this.calls++; await super.provision(spec); throw new ApiError(503, 'room_host_unavailable'); }
  }
  const host = new CreateThenThrowHost(), firstLobby = lobby(database, host);
  try {
    const room = firstLobby.create(first, 'free', '已创建但响应丢失'); firstLobby.ready(first, room.id, true);
    assert.equal((await firstLobby.start(first, room.id)).state, 'running'); await firstLobby.flush();
    assert.throws(() => firstLobby.join(second, room.id, 0), /room_not_waiting/);
    assert.equal((await firstLobby.start(first, room.id)).state, 'running'); assert.equal(host.calls, 1);
    const restarted = lobby(database, host); await restarted.restore(); assert.equal(restarted.get(room.id).state, 'running');
  } finally { await database.close(); }
});

test('An uncertain provision keeps starting and retries status only until the host can be identified', async () => {
  const database = await createDatabase();
  class UncertainHost extends Host {
    calls = 0; unreachable = true;
    async provision(spec: object) { this.calls++; await super.provision(spec); throw new ApiError(503, 'room_host_unavailable'); }
    async exists(id: string) { if (this.unreachable) throw new ApiError(503, 'room_host_unavailable'); return super.exists(id); }
  }
  const host = new UncertainHost(), firstLobby = lobby(database, host);
  try {
    const room = firstLobby.create(first, 'free', '状态暂不可达'); firstLobby.ready(first, room.id, true);
    await assert.rejects(firstLobby.start(first, room.id), /room_host_unavailable/);
    assert.equal(firstLobby.get(room.id).state, 'starting');
    assert.throws(() => firstLobby.join(second, room.id, 0), /room_not_waiting/);
    await assert.rejects(firstLobby.start(first, room.id), /room_host_unavailable/);
    assert.equal(host.calls, 1, 'Unknown status retried a possibly completed provision');
    host.unreachable = false;
    assert.equal((await firstLobby.start(first, room.id)).state, 'running'); await firstLobby.flush();
    assert.equal(host.calls, 1);
  } finally { await database.close(); }
});

test('Concurrent starts share one operation and cannot reconcile an in-flight provision as missing', async () => {
  const database = await createDatabase(), block = gate();
  class HeldProvisionHost extends Host {
    calls = 0; reads = 0;
    async provision(spec: object) { this.calls++; block.signal(); await block.waiting; await super.provision(spec); }
    async exists(id: string) { this.reads++; return super.exists(id); }
  }
  const host = new HeldProvisionHost(), firstLobby = lobby(database, host);
  try {
    const room = firstLobby.create(first, 'free', '并发开局'); firstLobby.ready(first, room.id, true);
    const starting = firstLobby.start(first, room.id); await block.entered;
    const concurrent = firstLobby.start(first, room.id); block.release();
    const states = await Promise.all([starting, concurrent]); await firstLobby.flush();
    assert.deepEqual(states.map(room => room.state), ['running', 'running']);
    assert.equal(host.calls, 1); assert.equal(host.reads, 0);
  } finally { await database.close(); }
});

test('A fenced timed-out provision unlocks waiting and only a new explicit start rotates the operation', async () => {
  const database = await createDatabase();
  class LateProvisionHost extends Host {
    calls = 0; submitted?: object; fail = true;
    async provision(spec: object) {
      this.calls++; this.submitted = spec;
      if (this.fail) throw new ApiError(503, 'room_host_unavailable'); await super.provision(spec);
    }
  }
  const host = new LateProvisionHost(), firstLobby = lobby(database, host);
  try {
    const room = firstLobby.create(first, 'free', '旧POST可能尚在排队'); firstLobby.ready(first, room.id, true);
    await assert.rejects(firstLobby.start(first, room.id), /room_start_fenced/);
    assert.equal(firstLobby.get(room.id).state, 'waiting'); assert.equal(host.calls, 1);
    const previous = host.submitted as { roomGeneration: number; requestId: string };
    firstLobby.join(second, room.id, 0); firstLobby.ready(second, room.id, true); host.fail = false;
    assert.equal((await firstLobby.start(first, room.id)).state, 'running'); await firstLobby.flush();
    const next = host.submitted as { roomGeneration: number; requestId: string };
    assert.equal(host.calls, 2); assert.ok(next.roomGeneration > previous.roomGeneration); assert.notEqual(next.requestId, previous.requestId);
  } finally { await database.close(); }
});

test('Unknown matching keeps durable linked assigning attempts, and cancellation cannot turn it back into queued', async () => {
  const database = await createDatabase();
  class MatchingHost extends Host {
    calls = 0; visible = false; submitted?: object;
    async provision(spec: object) {
      this.calls++; this.submitted = spec;
      const attempts = await database.backing.query<{ state: string; room_id: string }>(
        'SELECT state,room_id FROM match_attempts ORDER BY account_id');
      assert.equal(attempts.rows.length, 2);
      assert.ok(attempts.rows.every(attempt => attempt.state === 'assigning' && attempt.room_id === (spec as { roomId: string }).roomId));
      await super.provision(spec); throw new ApiError(503, 'room_host_unavailable');
    }
    async exists(id: string) { return this.visible && super.exists(id); }
    async reconcileOrFence(id: string): Promise<'existing' | 'fenced'> {
      if (!this.visible) throw new ApiError(503, 'room_host_unavailable'); return super.reconcileOrFence(id);
    }
  }
  const host = new MatchingHost(), firstLobby = lobby(database, host);
  try {
    firstLobby.touch(first); firstLobby.touch(second);
    const a = firstLobby.match(first, 'free'), b = firstLobby.match(second, 'free');
    await assert.rejects(firstLobby.maintain(), /room_host_unavailable/);
    assert.equal(a.state, 'assigning'); assert.equal(b.state, 'assigning'); assert.ok(a.roomId);
    assert.equal(firstLobby.get(a.roomId!).state, 'starting');
    assert.equal(firstLobby.cancel(first, a.id).state, 'assigning');
    await assert.rejects(firstLobby.maintain(), /room_host_unavailable/); assert.equal(host.calls, 1);
    host.visible = true; await firstLobby.maintain();
    assert.equal(a.state, 'assigned'); assert.equal(b.state, 'assigned'); assert.equal(host.calls, 1);
  } finally { await database.close(); }
});

test('Restored linked assigning attempts follow a recovered running room without allocating a second authority', async () => {
  const database = await createDatabase();
  class RecoverableHost extends Host {
    calls = 0; visible = false;
    async provision(spec: object) { this.calls++; await super.provision(spec); throw new ApiError(503, 'room_host_unavailable'); }
    async exists(id: string) { return this.visible && super.exists(id); }
    async reconcileOrFence(id: string): Promise<'existing' | 'fenced'> {
      if (!this.visible) throw new ApiError(503, 'room_host_unavailable'); return super.reconcileOrFence(id);
    }
  }
  const host = new RecoverableHost(), original = lobby(database, host);
  try {
    original.touch(first); original.touch(second);
    const a = original.match(first, 'free'), b = original.match(second, 'free');
    await assert.rejects(original.maintain(), /room_host_unavailable/); host.visible = true;
    const restored = lobby(database, host); await restored.restore(); await restored.flush();
    assert.equal(restored.matchStatus(first, a.id).state, 'assigned');
    assert.equal(restored.matchStatus(second, b.id).state, 'assigned');
    assert.equal(restored.current(first).room?.state, 'running');
    restored.touch(first); restored.touch(second); await restored.maintain(); assert.equal(host.calls, 1);
  } finally { await database.close(); }
});

test('After restart confirms a missing starting match, released attempts may cancel before any new assignment', async () => {
  const database = await createDatabase(); let now = 1_000_000;
  class MissingHost extends Host {
    calls = 0; reject = true; unreachable = true;
    async provision(spec: object) { this.calls++; if (this.reject) throw new ApiError(503, 'room_host_unavailable'); await super.provision(spec); }
    async reconcileOrFence(id: string): Promise<'existing' | 'fenced'> {
      if (this.unreachable) throw new ApiError(503, 'room_host_unavailable'); return super.reconcileOrFence(id);
    }
  }
  const host = new MissingHost(), original = lobby(database, host, () => now);
  try {
    original.touch(first); original.touch(second);
    const a = original.match(first, 'free'), b = original.match(second, 'free');
    await assert.rejects(original.maintain(), /room_host_unavailable/); const oldId = a.roomId; host.unreachable = false;
    const restored = lobby(database, host, () => now); await restored.restore(); await restored.flush();
    assert.equal(restored.matchStatus(first, a.id).state, 'queued');
    assert.equal(restored.current(first).room, null); assert.equal(restored.matchStatus(first, a.id).roomId, undefined);
    assert.throws(() => restored.get(oldId!), /room_not_found/);
    restored.cancel(first, a.id); restored.touch(first); restored.touch(second); now += 6000; host.reject = false;
    await restored.maintain();
    assert.equal(restored.matchStatus(first, a.id).state, 'cancelled');
    assert.equal(restored.matchStatus(second, b.id).state, 'assigned');
    assert.ok(!restored.current(second).room!.members.some(member => member.accountId === first.id));
  } finally { await database.close(); }
});

async function partialMatchingFixture(authoritySurvived = false) {
  const database = await createDatabase(), host = new Host(), clock = { now: 1_000_000 };
  const original = lobby(database, host, () => clock.now);
  original.touch(first); original.touch(second);
  const a = original.match(first, 'free'), b = original.match(second, 'free');
  await original.maintain();
  const roomId = original.current(first).room!.id;
  // Crash image: the room key committed its starting image, while both
  // independently written attempt keys still hold their earlier queued image.
  await database.query("UPDATE lobby_rooms SET state='starting' WHERE id=$1", [roomId]);
  await database.query("UPDATE match_attempts SET state='queued',room_id=NULL,version=1");
  if (!authoritySurvived) host.rooms.delete(roomId);
  return { database, host, clock, a, b, roomId };
}

test('Partial key commits cannot keep an old waiting membership while allocating the same queued players again', async () => {
  const { database, host, clock, a, roomId } = await partialMatchingFixture();
  try {
    const restored = lobby(database, host, () => clock.now); await restored.restore(); await restored.flush();
    assert.equal(restored.current(first).room!.id, roomId);
    assert.equal(restored.matchStatus(first, a.id).state, 'expired');
    assert.equal(restored.get(roomId).state, 'waiting');
    restored.touch(first); restored.touch(second); await restored.maintain();
    assert.equal(restored.list().length, 1);
    assert.equal(restored.list()[0].state, 'waiting'); assert.equal(host.rooms.size, 0);
    // With no durable matching link the user can explicitly leave the retained
    // room and start a new generation; recovery must not make that decision.
    await restored.leave(first, roomId); await restored.leave(second, roomId);
    clock.now++;restored.match(first, 'free'); restored.match(second, 'free'); await restored.maintain();
    assert.equal(restored.list().length, 1); assert.equal(restored.list()[0].state, 'running');
    assert.notEqual(restored.list()[0].id, roomId);
  } finally { await database.close(); }
});

test('A newer cancelled attempt prevents an older partial-commit queue from reviving after restart', async () => {
  const { database, host, clock, a, roomId } = await partialMatchingFixture();
  try {
    await database.query(`INSERT INTO match_attempts(id,account_id,mode,state,version,room_id,created_at)
      VALUES($1,$2,'free','cancelled',2,NULL,$3)`, ['newer-cancelled', first.id, clock.now + 1]);
    const restored = lobby(database, host, () => clock.now); await restored.restore(); await restored.flush();
    assert.equal(restored.current(first).room!.id, roomId); assert.equal(restored.current(first).match, null);
    assert.equal((await database.query<{ state: string }>('SELECT state FROM match_attempts WHERE id=$1', [a.id])).rows[0].state, 'expired');
    restored.touch(first); restored.touch(second); clock.now += 6000; await restored.maintain();
    assert.equal(restored.list().length, 1); assert.equal(restored.list()[0].state, 'waiting'); assert.equal(host.rooms.size, 0);
  } finally { await database.close(); }
});

test('A newer queue cannot allocate over retained waiting membership or revive a cancelled generation', async () => {
  const { database, host, clock, a, roomId } = await partialMatchingFixture();
  try {
    await database.query(`INSERT INTO match_attempts(id,account_id,mode,state,version,room_id,created_at)
      VALUES($1,$2,'free','queued',1,NULL,$3)`, ['newer-queued', first.id, clock.now + 1]);
    const restored = lobby(database, host, () => clock.now); await restored.restore(); await restored.flush();
    assert.equal(restored.current(first).room!.id, roomId); assert.equal(restored.current(first).match, null);
    assert.equal(restored.matchStatus(first, 'newer-queued').state, 'expired');
    assert.equal(restored.matchStatus(first, 'newer-queued').roomId, undefined);
    restored.touch(first); restored.touch(second); clock.now += 6000; await restored.maintain();
    assert.equal(restored.matchStatus(first, a.id).state, 'expired');
    assert.equal(restored.list().length, 1); assert.equal(host.rooms.size, 0);
    await restored.leave(first, roomId);
    const next = restored.match(first, 'free'); assert.notEqual(next.id, 'newer-queued');
    assert.equal(restored.cancel(first, next.id).state, 'cancelled');
  } finally { await database.close(); }
});

test('A surviving authority absorbs its older queued crash image without another provision', async () => {
  const { database, host, clock, a, roomId } = await partialMatchingFixture(true);
  try {
    const restored = lobby(database, host, () => clock.now); await restored.restore(); await restored.flush();
    assert.equal(restored.current(first).room!.id, roomId); assert.equal(restored.matchStatus(first, a.id).state, 'assigned');
    restored.touch(first); restored.touch(second); await restored.maintain();
    assert.equal(host.rooms.size, 1); assert.equal(restored.list().length, 1);
  } finally { await database.close(); }
});

test('A restored authoritative membership wins over a stale waiting duplicate without provisioning', async () => {
  const { database, host, clock, roomId } = await partialMatchingFixture(true);
  try {
    await database.query(`INSERT INTO lobby_rooms(id,generation,version,name,mode,host_id,state,allow_spectators,request_id,created_at,expires_at,provision_spec)
      SELECT 'STALE-WAITING',generation,version,name,mode,host_id,'waiting',allow_spectators,'stale-request',created_at-1,0,NULL
      FROM lobby_rooms WHERE id=$1`, [roomId]);
    await database.query(`INSERT INTO lobby_members(room_id,account_id,team,ready,player_slot)
      SELECT 'STALE-WAITING',account_id,team,ready,player_slot FROM lobby_members WHERE room_id=$1`, [roomId]);
    const restored = lobby(database, host, () => clock.now); await restored.restore(); await restored.flush();
    assert.equal(restored.current(first).room!.id, roomId); assert.equal(restored.list().length, 1);
    assert.equal((await database.query("SELECT id FROM lobby_rooms WHERE id='STALE-WAITING'")).rows.length, 0);
    assert.equal(host.rooms.size, 1);
  } finally { await database.close(); }
});

test('A missing prior running room does not conflict with a surviving authoritative membership', async () => {
  const { database, host, clock, roomId } = await partialMatchingFixture(true);
  try {
    await database.query(`INSERT INTO lobby_rooms(id,generation,version,name,mode,host_id,state,allow_spectators,request_id,created_at,expires_at,provision_spec)
      SELECT 'MISSING-PRIOR',generation,version,name,mode,host_id,'running',allow_spectators,'prior-request',created_at-1,expires_at,NULL
      FROM lobby_rooms WHERE id=$1`, [roomId]);
    await database.query(`INSERT INTO lobby_members(room_id,account_id,team,ready,player_slot)
      SELECT 'MISSING-PRIOR',account_id,team,ready,player_slot FROM lobby_members WHERE room_id=$1`, [roomId]);
    const restored = lobby(database, host, () => clock.now); await restored.restore(); await restored.flush();
    assert.equal(restored.get('MISSING-PRIOR').state, 'finished');
    assert.equal(restored.current(first).room!.id, roomId); assert.equal(restored.current(second).room!.id, roomId);
    assert.equal(restored.list().length, 1); assert.equal(host.rooms.size, 1);
  } finally { await database.close(); }
});

test('Two surviving authorities for the same member fail restoration instead of choosing an owner', async () => {
  const { database, host, clock, roomId } = await partialMatchingFixture(true);
  try {
    await database.query(`INSERT INTO lobby_rooms(id,generation,version,name,mode,host_id,state,allow_spectators,request_id,created_at,expires_at,provision_spec)
      SELECT 'OTHER-LIVE',generation,version,name,mode,host_id,'running',allow_spectators,'other-request',created_at+1,expires_at,NULL
      FROM lobby_rooms WHERE id=$1`, [roomId]);
    await database.query(`INSERT INTO lobby_members(room_id,account_id,team,ready,player_slot)
      SELECT 'OTHER-LIVE',account_id,team,ready,player_slot FROM lobby_members WHERE room_id=$1`, [roomId]);
    host.rooms.set('OTHER-LIVE', {});
    await assert.rejects(lobby(database, host, () => clock.now).restore(), (error: unknown) =>
      error instanceof ApiError && error.status === 409 && error.code === 'room_membership_conflict');
    assert.equal(host.rooms.size, 2);
  } finally { await database.close(); }
});

test('An unlinked old queue never proves that a manually created starting room is disposable', async () => {
  const database = await createDatabase(), host = new Host(), clock = { now: 1_000_000 };
  try {
    const original = lobby(database, host, () => clock.now), old = original.match(first, 'free');
    original.cancel(first, old.id); clock.now++;
    const room = original.create(first, 'free', '用户手动房间'); original.ready(first, room.id, true);
    await original.start(first, room.id); await original.flush();
    await database.query("UPDATE lobby_rooms SET state='starting' WHERE id=$1", [room.id]);
    await database.query("UPDATE match_attempts SET state='queued',room_id=NULL,version=1 WHERE id=$1", [old.id]);
    host.rooms.delete(room.id);
    const restored = lobby(database, host, () => clock.now); await restored.restore(); await restored.flush();
    assert.equal(restored.current(first).room!.id, room.id); assert.equal(restored.get(room.id).state, 'waiting');
    assert.equal(restored.matchStatus(first, old.id).state, 'expired');
    restored.touch(first); clock.now += 6000; await restored.maintain();
    assert.equal(restored.list().length, 1); assert.equal(host.rooms.size, 0);
  } finally { await database.close(); }
});

test('A legacy equal-timestamp cancellation vetoes an active queue regardless of UUID order', async () => {
  const database = await createDatabase(), now = 1_000_000;
  try {
    const original = lobby(database, new Host(), () => now), queued = original.match(first, 'free'); await original.flush();
    await database.query(`INSERT INTO match_attempts(id,account_id,mode,state,version,room_id,created_at)
      VALUES('000-cancelled',$1,'free','cancelled',2,NULL,$2)`, [first.id, now]);
    const restored = lobby(database, new Host(), () => now); await restored.restore(); await restored.flush();
    assert.equal(restored.current(first).match, null); assert.equal(restored.matchStatus(first, queued.id).state, 'expired');
    restored.touch(first); await restored.maintain(); assert.equal(restored.list().length, 0);
  } finally { await database.close(); }
});

test('Ambiguous legacy active generations with the same timestamp are expired instead of arbitrarily resumed', async () => {
  const database = await createDatabase(), now = 1_000_000;
  try {
    const original = lobby(database, new Host(), () => now), queued = original.match(first, 'free'); await original.flush();
    await database.query(`INSERT INTO match_attempts(id,account_id,mode,state,version,room_id,created_at)
      VALUES('another-active',$1,'free','queued',1,NULL,$2)`, [first.id, now]);
    const restored = lobby(database, new Host(), () => now); await restored.restore(); await restored.flush();
    assert.equal(restored.current(first).match, null);
    assert.equal(restored.matchStatus(first, queued.id).state, 'expired');
    assert.equal(restored.matchStatus(first, 'another-active').state, 'expired');
    restored.touch(first); await restored.maintain(); assert.equal(restored.list().length, 0);
  } finally { await database.close(); }
});

test('Restore bounds terminal history and account loading to the existing retention contract', async () => {
  const database = await createDatabase(), now = 10_000_000;
  try {
    const original = lobby(database, new Host(), () => now); original.match(first, 'free'); await original.flush();
    await database.query(`INSERT INTO match_attempts(id,account_id,mode,state,version,room_id,created_at)
      SELECT 'recent-'||n,$1,'free','cancelled',2,NULL,$2-n FROM generate_series(1,100) n`, [second.id, now]);
    for (const state of ['queued', 'assigned', 'cancelled', 'expired']) await database.query(
      `INSERT INTO match_attempts(id,account_id,mode,state,version,room_id,created_at) VALUES($1,$2,'free',$3,1,NULL,$4)`,
      ['old-' + state, second.id, state, now - 3600001]);
    let loadedRows = -1, loadedAccounts: unknown[] = [];
    const tracked: Database = { query: async <T extends Record<string, unknown>>(sql: string, params?: unknown[]) => {
      const reply = await database.query<T>(sql, params);
      if (sql.includes('latest_terminal')) loadedRows = reply.rows.length;
      if (sql.startsWith('SELECT id,username,nickname FROM accounts')) loadedAccounts = params?.[0] as unknown[];
      return reply;
    }, transaction: work => database.transaction(work), close: () => database.close() };
    const restored = lobby(tracked, new Host(), () => now); await restored.restore(); await restored.flush();
    assert.equal(loadedRows, 2, 'Every terminal row was loaded instead of its latest account watermark');
    assert.deepEqual(loadedAccounts, [first.id], 'Terminal-only account history unnecessarily loaded account profiles');
    assert.equal((await database.query("SELECT id FROM match_attempts WHERE id LIKE 'old-%'")).rows.length, 0);
    assert.equal((await database.query("SELECT id FROM match_attempts WHERE id LIKE 'recent-%'")).rows.length, 100,
      'Skipping terminal-only account profiles must not delete their unexpired history');
    assert.ok(restored.current(first).match);
  } finally { await database.close(); }
});

test('New matching generations created in the same millisecond remain ordered across restart', async () => {
  const database = await createDatabase(), host = new Host(), now = 1_000_000;
  try {
    const original = lobby(database, host, () => now), older = original.match(first, 'free');
    original.cancel(first, older.id); const newer = original.match(first, 'free'); await original.flush();
    assert.ok(newer.createdAt > older.createdAt);
    const restored = lobby(database, host, () => now); await restored.restore();
    assert.equal(restored.current(first).match!.id, newer.id);
  } finally { await database.close(); }
});

test('Maintenance releases expired generation watermarks and dangling current attempt references', async () => {
  const database = await createDatabase(), clock = { now: 10_000_000 };
  try {
    const original = lobby(database, new Host(), () => clock.now), queued = original.match(first, 'free');
    original.cancel(first, queued.id); await original.flush();
    const restored = lobby(database, new Host(), () => clock.now); await restored.restore();
    // Restored terminal-only metadata is deliberately not an active attempt.
    const inspect = (value: Lobby) => value as unknown as {
      latestAttemptCreatedAt: Map<string, number>; currentAttempt: Map<string, string> };
    assert.equal(inspect(restored).latestAttemptCreatedAt.size, 1);
    assert.equal(restored.current(first).match, null);
    clock.now += 3600001;
    await original.maintain(); await restored.maintain();
    assert.equal(inspect(original).latestAttemptCreatedAt.size, 0);
    assert.equal(inspect(original).currentAttempt.size, 0);
    assert.equal(inspect(restored).latestAttemptCreatedAt.size, 0);
  } finally { await database.close(); }
});
