import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { openDatabase } from '../src/database.js';
import { Lobby, RoomHost } from '../src/lobby.js';
import { ApiError } from '../src/auth.js';
import type { Account } from '../src/auth.js';

class FakeHost implements RoomHost {
  provisions: object[] = [];
  rooms = new Map<string, object>();
  private sequence = 0;
  async prepare() { return { bootEpoch: '1', nonce: String(++this.sequence) }; }
  async reconcileOrFence(id: string, generation: number, requestId: string, specification?: object): Promise<'existing' | 'fenced'> {
    return await this.exists(id, generation, requestId, specification) ? 'existing' : 'fenced';
  }
  async provision(spec: object) {
    const identity = spec as { roomId: string }, current = this.rooms.get(identity.roomId);
    if (current && JSON.stringify(current) !== JSON.stringify(spec)) throw new ApiError(409, 'room_conflict');
    this.provisions.push(spec); this.rooms.set(identity.roomId, spec);
  }
  async remove(id: string) { this.rooms.delete(id); }
  async retire() {}
  async health() { return true; }
  async exists(id: string, generation: number, requestId: string, specification?: object) {
    const spec = this.rooms.get(id) as { roomGeneration: number; requestId: string } | undefined;
    if (spec?.roomGeneration !== generation || spec.requestId !== requestId) return false;
    if (specification && JSON.stringify(spec) !== JSON.stringify(specification)) throw new ApiError(409, 'room_conflict');
    return true;
  }
}

const key = 'test-only-key-with-at-least-32-characters';
const firstAccount: Account = { id: 'restore-a', username: 'restorea', nickname: '第一位' };
const secondAccount: Account = { id: 'restore-b', username: 'restoreb', nickname: '第二位' };
async function databaseWithAccounts() {
  const database = await openDatabase(undefined, 'memory://');
  for (const account of [firstAccount, secondAccount]) await database.query(
    'INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$2,$3,$4,$5)',
    [account.id, account.username, account.nickname, 'unused', 1]);
  return database;
}
async function startedRoom(lobby: Lobby) {
  await lobby.restore();
  const room = lobby.create(firstAccount, 'free', '重启回归');
  lobby.join(secondAccount, room.id, 0);
  lobby.ready(firstAccount, room.id, true); lobby.ready(secondAccount, room.id, true);
  await lobby.start(firstAccount, room.id);
  await lobby.leave(secondAccount, room.id); await lobby.flush();
  return room.id;
}

test('Lobby restores rooms and match attempts while presence starts offline', async () => {
  const path = await mkdtemp(join(tmpdir(), 'ball-lobby-persistence-'));
  const key = 'test-only-key-with-at-least-32-characters';
  let database = await openDatabase(undefined, path);
  const account: Account = { id: 'persist-a', username: 'persista', nickname: '指南针' };
  const queued: Account = { id: 'persist-b', username: 'persistb', nickname: '西红柿' };
  await database.query('INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$2,$3,$4,$5)',
    [account.id, account.username, account.nickname, 'test', 1]);
  await database.query('INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$2,$3,$4,$5)',
    [queued.id, queued.username, queued.nickname, 'test', 1]);
  try {
    const firstHost = new FakeHost();
    const first = new Lobby(firstHost, key, 'ws://localhost', Date.now, '', database);
    await first.restore();
    const room = first.create(account, 'teams', '持久房间');
    first.ready(account, room.id, true);
    await first.start(account, room.id);
    assert.equal((firstHost.provisions[0] as { interactionSchedule: number }).interactionSchedule, 1);
    assert.equal((firstHost.provisions[0] as { decayPolicy: number }).decayPolicy, 1);
    assert.equal((firstHost.provisions[0] as { virusCapacityPolicy: number }).virusCapacityPolicy, 1);
    first.touch(queued);
    const attempt = first.match(queued, 'free');
    await first.flush();

    const secondHost = firstHost;
    const second = new Lobby(secondHost, key, 'ws://localhost', Date.now, '', database);
    await second.restore();
    assert.equal(second.get(room.id).state, 'running');
    assert.equal(second.get(room.id).members[0].nickname, '指南针');
    assert.equal(secondHost.provisions.length, 1);
    assert.equal(second.matchStatus(queued, attempt.id).state, 'queued');
    assert.equal(second.online(0, 25, '').total, 0);
    await second.flush();
  } finally {
    await database.close();
    await rm(path, { recursive: true, force: true });
  }
});

test('Running room restoration keeps the immutable admission roster after a member leaves', async () => {
  const database = await databaseWithAccounts(), host = new FakeHost();
  try {
    const first = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    const id = await startedRoom(first);
    const second = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    await second.restore();
    assert.equal(second.get(id).state, 'running');
    assert.deepEqual(second.get(id).members.map(member => member.accountId), [firstAccount.id]);
    assert.equal(host.provisions.length, 1, 'Restore must not call a creating provision endpoint');
    const persisted = (await database.query<{ provision_spec: string }>('SELECT provision_spec FROM lobby_rooms WHERE id=$1', [id])).rows[0];
    assert.deepEqual(JSON.parse(persisted.provision_spec), host.provisions[0], 'Restore changed the room host admission specification');
    assert.equal(second.ticket(firstAccount, id, 'player').playerSlot, 0);
    assert.throws(() => second.ticket(secondAccount, id, 'player'), /not_room_member/);
    assert.equal(second.current(secondAccount).room, null);
  } finally { await database.close(); }
});

test('Legacy running room rows retain an existing room with the exact provision identity', async () => {
  const database = await databaseWithAccounts(), host = new FakeHost();
  try {
    const first = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    const id = await startedRoom(first);
    await database.query('UPDATE lobby_rooms SET provision_spec=NULL WHERE id=$1', [id]);
    const second = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    await second.restore();
    assert.equal(second.get(id).state, 'running');
    assert.equal(host.provisions.length, 1, 'Legacy restore must not replace the original host roster');
    assert.equal(second.ticket(firstAccount, id, 'player').playerSlot, 0);
  } finally { await database.close(); }
});

test('Restoring an unmarked physics specification preserves its original identity', async () => {
  const database = await databaseWithAccounts(), host = new FakeHost();
  try {
    const first = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    const id = await startedRoom(first);
    const original = { ...host.rooms.get(id) } as Record<string, unknown>;
    delete original.interactionSchedule; delete original.decayPolicy; delete original.virusCapacityPolicy;
    host.rooms.set(id, original);
    await database.query('UPDATE lobby_rooms SET provision_spec=$1 WHERE id=$2', [JSON.stringify(original), id]);
    const restored = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    await restored.restore(); await restored.flush();
    assert.equal(restored.get(id).state, 'running');
    assert.equal(host.provisions.length, 1);
    const persisted = (await database.query<{ provision_spec: string }>(
      'SELECT provision_spec FROM lobby_rooms WHERE id=$1', [id])).rows[0];
    assert.deepEqual(JSON.parse(persisted.provision_spec), original);
  } finally { await database.close(); }
});

test('Running room rows finish and release seats when the exact host identity is absent, with or without a stored start roster', async () => {
  for (const roster of ['stored', 'legacy'] as const) for (const mismatch of ['missing', 'generation', 'requestId'] as const) {
    const database = await databaseWithAccounts(), host = new FakeHost();
    try {
      const first = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
      const id = await startedRoom(first);
      if (roster === 'legacy') await database.query('UPDATE lobby_rooms SET provision_spec=NULL WHERE id=$1', [id]);
      if (mismatch === 'missing') host.rooms.delete(id);
      else host.rooms.set(id, { ...host.rooms.get(id), [mismatch === 'generation' ? 'roomGeneration' : 'requestId']:
        mismatch === 'generation' ? (host.rooms.get(id) as { roomGeneration: number }).roomGeneration + 1 : 'different-provision' });
      const second = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
      await second.restore(); await second.flush();
      assert.equal(second.get(id).state, 'finished', mismatch);
      assert.equal(second.current(firstAccount).room, null, mismatch);
      assert.equal(second.current(secondAccount).room, null, mismatch);
      assert.throws(() => second.ticket(firstAccount, id, 'player'), /room_not_running/);
      assert.equal(second.create(firstAccount, 'free', '新房间').state, 'waiting');
      assert.equal((await database.query<{ state: string }>('SELECT state FROM lobby_rooms WHERE id=$1', [id])).rows[0].state, 'finished');
      assert.equal(host.provisions.length, 1, 'Missing original roster must not provision a replacement match');
    } finally { await database.close(); }
  }
});

test('A conflicting persisted provision fails restoration instead of relabeling a live room as waiting', async () => {
  const database = await databaseWithAccounts(), host = new FakeHost();
  try {
    const first = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    const id = await startedRoom(first);
    await database.query('UPDATE lobby_rooms SET provision_spec=$1 WHERE id=$2',
      [JSON.stringify({ ...host.rooms.get(id), playerStartMass: 999 }), id]);
    const second = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    await assert.rejects(second.restore(), /room_conflict/);
    assert.equal((await database.query<{ state: string }>('SELECT state FROM lobby_rooms WHERE id=$1', [id])).rows[0].state, 'running');
  } finally { await database.close(); }
});

test('Restoration never creates a tick-zero room if the checked host room disappears', async () => {
  class DisappearingHost extends FakeHost {
    async exists(id: string, generation: number, requestId: string, specification?: object) {
      const existing = await super.exists(id, generation, requestId, specification);
      this.rooms.delete(id);
      return existing;
    }
  }
  const database = await databaseWithAccounts(), host = new DisappearingHost();
  try {
    const first = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    const id = await startedRoom(first);
    const second = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    await second.restore();
    assert.equal(host.rooms.has(id), false);
    assert.equal(host.provisions.length, 1, 'Read-only restore recreated a removed host room');
  } finally { await database.close(); }
});

test('Opening an existing database adds the nullable provision specification column', async () => {
  const path = await mkdtemp(join(tmpdir(), 'ball-lobby-schema-'));
  let database = await openDatabase(undefined, path);
  try {
    await database.query('ALTER TABLE lobby_rooms DROP COLUMN provision_spec');
    await database.close();
    database = await openDatabase(undefined, path);
    const result = await database.query<{ column_name: string }>(`SELECT column_name FROM information_schema.columns
      WHERE table_name='lobby_rooms' AND column_name='provision_spec'`);
    assert.equal(result.rows.length, 1);
  } finally { await database.close(); await rm(path, { recursive: true, force: true }); }
});

test('Starting crash window restores an existing authority as running with its original roster and deadline', async () => {
  const database = await databaseWithAccounts(), host = new FakeHost();
  try {
    const first = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    const id = await startedRoom(first);
    const before = (await database.query<{ expires_at: string; provision_spec: string }>(
      'SELECT expires_at,provision_spec FROM lobby_rooms WHERE id=$1', [id])).rows[0];
    await database.query("UPDATE lobby_rooms SET state='starting' WHERE id=$1", [id]);
    const restored = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    await restored.restore(); await restored.flush();
    assert.equal(restored.get(id).state, 'running');
    assert.equal(restored.ticket(firstAccount, id, 'player').playerSlot, 0);
    assert.throws(() => restored.ticket(secondAccount, id, 'player'), /not_room_member/);
    const after = (await database.query<{ expires_at: string; provision_spec: string }>(
      'SELECT expires_at,provision_spec FROM lobby_rooms WHERE id=$1', [id])).rows[0];
    assert.equal(Number(after.expires_at), Number(before.expires_at), 'Restore extended an already persisted start deadline');
    assert.equal(after.provision_spec, before.provision_spec);
    assert.equal(host.provisions.length, 1, 'Starting restore created or reset the authority');
  } finally { await database.close(); }
});

test('Legacy starting rows verify identity without provisioning and receive a bounded deadline', async () => {
  const database = await databaseWithAccounts(), host = new FakeHost();
  try {
    const first = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    const id = await startedRoom(first);
    await database.query("UPDATE lobby_rooms SET state='starting',provision_spec=NULL,expires_at=0 WHERE id=$1", [id]);
    const now = Date.now(), restored = new Lobby(host, key, 'ws://localhost', () => now, '', database);
    await restored.restore(); await restored.flush();
    assert.equal(restored.get(id).state, 'running'); assert.equal(host.provisions.length, 1);
    const after = (await database.query<{ expires_at: string }>('SELECT expires_at FROM lobby_rooms WHERE id=$1', [id])).rows[0];
    assert.equal(Number(after.expires_at), now + 900000);
  } finally { await database.close(); }
});

test('A confirmed missing starting authority becomes waiting and can be explicitly started later', async () => {
  const database = await databaseWithAccounts(), host = new FakeHost();
  try {
    const first = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    const id = await startedRoom(first);
    await database.query("UPDATE lobby_rooms SET state='starting' WHERE id=$1", [id]); host.rooms.delete(id);
    const restored = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    await restored.restore(); await restored.flush();
    assert.equal(restored.get(id).state, 'waiting'); assert.equal(host.provisions.length, 1);
    const row = (await database.query<{ provision_spec: string | null; expires_at: string }>(
      'SELECT provision_spec,expires_at FROM lobby_rooms WHERE id=$1', [id])).rows[0];
    assert.equal(row.provision_spec, null); assert.equal(Number(row.expires_at), 0);
    restored.join(secondAccount, id, 0); restored.ready(secondAccount, id, true);
    await restored.start(firstAccount, id); await restored.flush();
    assert.equal(restored.get(id).state, 'running'); assert.equal(host.provisions.length, 2);
  } finally { await database.close(); }
});

test('Starting restore explicitly rejects mismatched stored identity or admission roster', async () => {
  for (const mismatch of ['identity', 'roster'] as const) {
    const database = await databaseWithAccounts(), host = new FakeHost();
    try {
      const first = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
      const id = await startedRoom(first);
      const spec = host.provisions[0] as Record<string, unknown>;
      await database.query("UPDATE lobby_rooms SET state='starting',provision_spec=$1 WHERE id=$2",
        [JSON.stringify({ ...spec, ...(mismatch === 'identity' ? { requestId: 'wrong-request' } : { members: [] }) }), id]);
      const restored = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
      await assert.rejects(restored.restore(), /room_conflict/);
      assert.equal(host.provisions.length, 1);
    } finally { await database.close(); }
  }
});

test('A starting host disappearing after the status read is never recreated by restore', async () => {
  class DisappearingStartingHost extends FakeHost {
    async exists(id: string, generation: number, requestId: string, specification?: object) {
      const exists = await super.exists(id, generation, requestId, specification); this.rooms.delete(id); return exists;
    }
  }
  const database = await databaseWithAccounts(), host = new DisappearingStartingHost();
  try {
    const first = new Lobby(host, key, 'ws://localhost', Date.now, '', database);
    const id = await startedRoom(first);
    await database.query("UPDATE lobby_rooms SET state='starting' WHERE id=$1", [id]);
    const restored = new Lobby(host, key, 'ws://localhost', Date.now, '', database); await restored.restore(); await restored.flush();
    assert.equal(restored.get(id).state, 'running'); assert.equal(host.rooms.has(id), false);
    assert.equal(host.provisions.length, 1, 'A status/read race silently created a tick-zero authority');
  } finally { await database.close(); }
});
