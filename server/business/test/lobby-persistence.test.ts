import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { openDatabase } from '../src/database.js';
import { Lobby, RoomHost } from '../src/lobby.js';
import type { Account } from '../src/auth.js';

class FakeHost implements RoomHost {
  provisions: object[] = [];
  async provision(spec: object) { this.provisions.push(spec); }
  async remove() {}
  async retire() {}
  async health() { return true; }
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
    first.touch(queued);
    const attempt = first.match(queued, 'free');
    await first.flush();

    const secondHost = new FakeHost();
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
