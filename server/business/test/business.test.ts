import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createApp } from '../src/app.js';
import { openDatabase } from '../src/database.js';
import { AuthService } from '../src/auth.js';
import { Lobby, RoomHost } from '../src/lobby.js';

class FakeRoomHost implements RoomHost {
  provisions: object[] = [];
  async completion() { return 'finished' as const; }
  async prepare() { return { bootEpoch: '1', nonce: String(this.provisions.length + 1) }; }
  async reconcileOrFence(): Promise<'existing' | 'fenced'> { return 'fenced'; }
  async provision(spec: object) { this.provisions.push(spec); }
  async remove() {}
  async retire() {}
  async health() { return true; }
  async exists() { return false; }
}
const key = 'test-only-key-with-at-least-32-characters';

test('HTTP accounts, rooms, presence, permissions, refresh rotation and matching', async () => {
  const host = new FakeRoomHost(), database = await openDatabase(undefined, 'memory://');
  const { app, lobby } = await createApp({ database, roomHost: host, ticketKey: key, publicRoomUrl: 'ws://localhost:7081',
    publicUdpUrl: 'udp://localhost:7082', maintenance: false, logger: false });
  try {
    const request = async (method: 'GET' | 'POST', url: string, payload?: object, token?: string) => {
      const reply = await app.inject({ method, url, payload, headers: token ? { authorization: `Bearer ${token}` } : {} });
      return { status: reply.statusCode, body: reply.statusCode === 204 ? null : reply.json() };
    };
    const credentials = (index: number) => ({ username: `tester${index}`, nickname: `球友${index}`, password: 'correct-password' });
    const network = await request('GET', '/v1/network');
    assert.deepEqual(network, { status: 200, body: { udpEndpoint: 'udp://localhost:7082', probeVersion: 1 } });
    assert.equal(host.provisions.length, 0, 'Transport discovery must not create a room');
    assert.equal((await request('GET', '/v1/me')).status, 401);
    assert.equal((await request('POST', '/v1/auth/register', { ...credentials(0), nickname: '  ' })).status, 400);
    const sessions = [];
    for (let i = 0; i < 3; i++) {
      assert.equal((await request('POST', '/v1/auth/register', credentials(i))).status, 200);
      const session = await request('POST', '/v1/auth/login', credentials(i)); assert.equal(session.status, 200); sessions.push(session.body);
    }
    assert.equal((await request('POST', '/v1/auth/register', credentials(0))).status, 409);
    assert.equal((await request('POST', '/v1/auth/login', { username: 'tester0', password: 'wrong-password' })).status, 401);
    const first = sessions[0], second = sessions[1], spectator = sessions[2];
    const created = await request('POST', '/v1/rooms', { mode: 'teams', name: '团战测试' }, first.accessToken);
    assert.equal(created.status, 200); const id = created.body.id;
    assert.equal((await request('POST', `/v1/rooms/${id}/join`, { team: 2 }, second.accessToken)).status, 200);
    assert.equal((await request('POST', `/v1/rooms/${id}/start`, {}, second.accessToken)).status, 403);
    assert.equal((await request('POST', `/v1/rooms/${id}/start`, {}, first.accessToken)).status, 409);
    await request('POST', `/v1/rooms/${id}/ready`, { ready: true }, first.accessToken);
    await request('POST', `/v1/rooms/${id}/ready`, { ready: true }, second.accessToken);
    const started = await request('POST', `/v1/rooms/${id}/start`, {}, first.accessToken);
    assert.equal(started.body.state, 'running'); assert.equal(host.provisions.length, 1);
    await request('POST', `/v1/rooms/${id}/start`, {}, first.accessToken); assert.equal(host.provisions.length, 1);
    assert.equal((await request('POST', `/v1/rooms/${id}/ticket`, { role: 'player' }, spectator.accessToken)).status, 403);
    const ticket = await request('POST', `/v1/rooms/${id}/ticket`, { role: 'watch' }, spectator.accessToken);
    assert.equal(ticket.status, 200);
    assert.equal(ticket.body.udpEndpoint, `udp://localhost:7082/rooms/${id}`);
    assert.equal(ticket.body.endpoint, `ws://localhost:7081/rooms/${id}`);
    const playerTicket = await request('POST', `/v1/rooms/${id}/ticket`, { role: 'player' }, first.accessToken);
    assert.equal(playerTicket.status, 200);
    assert.equal(playerTicket.body.udpEndpoint, ticket.body.udpEndpoint);
    assert.notEqual(playerTicket.body.ticket, ticket.body.ticket);
    const claims = JSON.parse(Buffer.from(ticket.body.ticket.split('.')[0], 'base64url').toString());
    assert.equal(claims.role, 'watch'); assert.equal(claims.playerSlot, -1);
    const online = await request('GET', '/v1/online?limit=2&offset=0', undefined, first.accessToken);
    assert.equal(online.body.total, 3); assert.equal(online.body.players.length, 2);
    const attempt = await request('POST', '/v1/matches', { mode: 'free' }, spectator.accessToken);
    assert.equal(attempt.body.state, 'queued');
    const cancelled = await request('POST', `/v1/matches/${attempt.body.id}/cancel`, {}, spectator.accessToken);
    assert.equal(cancelled.body.state, 'cancelled');
    await lobby.maintain(); assert.equal(lobby.matchStatus(spectator.account, attempt.body.id).state, 'cancelled');
    assert.equal((await request('GET', `/v1/matches/${attempt.body.id}`, undefined, second.accessToken)).status, 404);
    const refreshed = await request('POST', '/v1/auth/refresh', { refreshToken: first.refreshToken });
    assert.equal(refreshed.status, 200);
    assert.equal((await request('POST', '/v1/auth/refresh', { refreshToken: first.refreshToken })).status, 401);
    assert.equal((await request('GET', '/v1/me', undefined, first.accessToken)).status, 401);
    assert.equal((await request('POST', '/v1/auth/logout', {}, refreshed.body.accessToken)).status, 204);
    assert.equal((await request('GET', '/v1/me', undefined, refreshed.body.accessToken)).status, 401);
  } finally { await app.close(); }
});

test('PostgreSQL-compatible account persistence and concurrent refresh single winner', async () => {
  const path = await mkdtemp(join(tmpdir(), 'ball-db-'));
  try {
    let database = await openDatabase(undefined, path), auth = new AuthService(database);
    const account = await auth.register('persistent', '指南针', 'correct-password');
    await database.close(); database = await openDatabase(undefined, path); auth = new AuthService(database);
    const session = await auth.login('persistent', 'correct-password'); assert.equal(session.account.id, account.id);
    const results = await Promise.allSettled([auth.refresh(session.refreshToken), auth.refresh(session.refreshToken)]);
    assert.equal(results.filter(result => result.status === 'fulfilled').length, 1);
    await database.close();
  } finally { await rm(path, { recursive: true, force: true }); }
});

test('8 teams x5 seats and matching cancellation/assignment arbitration', async () => {
  const host = new FakeRoomHost(), lobby = new Lobby(host, key, 'ws://localhost');
  const accounts = Array.from({ length: 41 }, (_, i) => ({ id: `account${i}`, username: `user${i}`, nickname: `球友${i}` }));
  const room = lobby.create(accounts[0], 'teams', '席位边界');
  for (let i = 1; i < 40; i++) lobby.join(accounts[i], room.id, Math.floor(i / 5) + 1);
  assert.equal(lobby.get(room.id).members.length, 40);
  assert.throws(() => lobby.join(accounts[40], room.id, 8), /room_full/);
  let queueNow=Date.now();const host2 = new FakeRoomHost(), lobby2 = new Lobby(host2, key, 'ws://localhost',()=>queueNow);
  accounts.slice(0, 3).forEach(account => lobby2.touch(account));
  const cancelled = lobby2.match(accounts[0], 'free'); lobby2.cancel(accounts[0], cancelled.id);
  const a = lobby2.match(accounts[1], 'free'), b = lobby2.match(accounts[2], 'free');
  queueNow+=15000;accounts.slice(0,3).forEach(account=>lobby2.touch(account));
  const processing = lobby2.maintain();
  assert.equal(lobby2.cancel(accounts[1], a.id).state, 'assigning');
  await processing;
  assert.equal(lobby2.matchStatus(accounts[1], a.id).state, 'assigned');
  assert.equal(lobby2.matchStatus(accounts[2], b.id).state, 'assigned');
  assert.equal(lobby2.matchStatus(accounts[0], cancelled.id).state, 'cancelled');
  assert.equal(host2.provisions.length, 1);
});

test('Finished room cleanup and stale leave preserve newer membership', async () => {
  const account = { id: 'returning-player', username: 'returning', nickname: '指南针' };
  for (const oldOperation of ['cleanup', 'leave'] as const) {
    let clock = 1000000;
    const host = new FakeRoomHost(), lobby = new Lobby(host, key, 'ws://localhost', () => clock);
    const old = lobby.create(account, 'free', '上一局');
    lobby.ready(account, old.id, true); await lobby.start(account, old.id);
    clock += 900001; await lobby.maintain();
    assert.equal(lobby.get(old.id).state, 'finished');
    assert.equal(lobby.current(account).room, null);
    const next = lobby.create(account, 'teams', '下一局');
    if (oldOperation === 'cleanup') { clock += 60001; lobby.touch(account); await lobby.maintain(); }
    else await lobby.leave(account, old.id);
    assert.equal(lobby.current(account).room?.id, next.id, `Old ${oldOperation} deleted new membership`);
    assert.throws(() => lobby.create(account, 'free', '重复建房'), /already_in_room/);
    assert.throws(() => lobby.match(account, 'free'), /already_in_room/);
    const online = lobby.online(0, 25, '').players.find(player => player.accountId === account.id);
    assert.equal(online?.roomId, next.id); assert.equal(online?.status, 'room');
    assert.equal(lobby.get(next.id).members.length, 1);
  }
});

test('Friend requests persist, enforce direction, and expose live room status', async () => {
  const host = new FakeRoomHost(), database = await openDatabase(undefined, 'memory://');
  const { app } = await createApp({ database, roomHost: host, ticketKey: key, publicRoomUrl: 'ws://localhost:7081', maintenance: false, logger: false });
  try {
    const request = async (method: 'GET' | 'POST' | 'DELETE', url: string, payload?: object, token?: string) => {
      const reply = await app.inject({ method, url, payload, headers: token ? { authorization: `Bearer ${token}` } : {} });
      return { status: reply.statusCode, body: reply.statusCode === 204 ? null : reply.json() };
    };
    const make = async (index: number) => (await request('POST', '/v1/auth/login', { username: `friend${index}`, password: 'correct-password' })).body;
    for (let i = 0; i < 3; i++) await request('POST', '/v1/auth/register', { username: `friend${i}`, nickname: `好友${i}`, password: 'correct-password' });
    const a = await make(0), b = await make(1), c = await make(2);
    const sent = await request('POST', '/v1/friends/requests', { username: 'FRIEND1' }, a.accessToken);
    assert.equal(sent.status, 200); assert.equal(sent.body.nickname, '好友1');
    const pending = await request('GET', '/v1/friends', undefined, b.accessToken);
    assert.equal(pending.body.incoming.length, 1); assert.equal(pending.body.friends.length, 0);
    assert.equal((await request('POST', `/v1/friends/requests/${pending.body.incoming[0].id}/accept`, {}, b.accessToken)).status, 200);
    const accepted = await request('GET', '/v1/friends', undefined, a.accessToken);
    assert.equal(accepted.body.friends.length, 1); assert.equal(accepted.body.friends[0].accountId, b.account.id);
    assert.equal((await request('POST', '/v1/friends/requests', { username: 'friend1' }, a.accessToken)).status, 409);
    assert.equal((await request('POST', '/v1/friends/requests', { username: 'friend0' }, c.accessToken)).status, 200);
    const incoming = await request('GET', '/v1/friends', undefined, a.accessToken);
    assert.equal(incoming.body.incoming[0].username, 'friend2');
    assert.equal((await request('POST', `/v1/friends/requests/${incoming.body.incoming[0].id}/reject`, {}, a.accessToken)).status, 204);
    assert.equal((await request('DELETE', `/v1/friends/${b.account.id}`, undefined, a.accessToken)).status, 204);
    assert.equal((await request('GET', '/v1/friends', undefined, a.accessToken)).body.friends.length, 0);
  } finally { await app.close(); }
});

test('Team room invites require friends, enforce a single pending invite, and join atomically', async () => {
  const host = new FakeRoomHost(), database = await openDatabase(undefined, 'memory://');
  const { app } = await createApp({ database, roomHost: host, ticketKey: key, publicRoomUrl: 'ws://localhost:7081', maintenance: false, logger: false });
  try {
    const request = async (method: 'GET' | 'POST', url: string, payload?: object, token?: string) => {
      const reply = await app.inject({ method, url, payload, headers: token ? { authorization: `Bearer ${token}` } : {} });
      return { status: reply.statusCode, body: reply.statusCode === 204 ? null : reply.json() };
    };
    const credentials = (index: number) => ({ username: `invite${index}`, nickname: `邀请${index}`, password: 'correct-password' });
    for (let i = 0; i < 3; i++) await request('POST', '/v1/auth/register', credentials(i));
    const login = async (index: number) => (await request('POST', '/v1/auth/login', credentials(index))).body;
    const a = await login(0), b = await login(1), c = await login(2);
    assert.equal((await request('POST', '/v1/friends/requests', { username: 'invite1' }, a.accessToken)).status, 200);
    const bFriends = await request('GET', '/v1/friends', undefined, b.accessToken);
    assert.equal((await request('POST', `/v1/friends/requests/${bFriends.body.incoming[0].id}/accept`, {}, b.accessToken)).status, 200);
    const room = await request('POST', '/v1/rooms', { mode: 'teams', name: '邀请测试' }, a.accessToken);
    assert.equal(room.status, 200);
    const denied = await request('POST', `/v1/rooms/${room.body.id}/invites`, { inviteeAccountId: c.account.id, team: 1 }, a.accessToken);
    assert.equal(denied.status, 403); assert.equal(denied.body.code, 'invite_requires_friend');
    const sent = await request('POST', `/v1/rooms/${room.body.id}/invites`, { inviteeAccountId: b.account.id, team: 1 }, a.accessToken);
    assert.equal(sent.status, 200); assert.equal(sent.body.status, 'pending');
    const duplicate = await request('POST', `/v1/rooms/${room.body.id}/invites`, { inviteeAccountId: b.account.id, team: 1 }, a.accessToken);
    assert.equal(duplicate.status, 409); assert.equal(duplicate.body.code, 'room_invite_exists');
    const inbox = await request('GET', '/v1/room-invites', undefined, b.accessToken);
    assert.equal(inbox.body.invites.length, 1); assert.equal(inbox.body.invites[0].roomId, room.body.id);
    const accepted = await request('POST', `/v1/room-invites/${sent.body.id}/accept`, {}, b.accessToken);
    assert.equal(accepted.status, 200); assert.equal(accepted.body.room.members.length, 2);
    assert.equal(accepted.body.room.members.find((member: any) => member.accountId === b.account.id).team, 1);
    assert.equal((await request('GET', '/v1/room-invites', undefined, b.accessToken)).body.invites[0].status, 'accepted');
    assert.equal(accepted.body.room.capacity, 40);
    assert.equal((await request('POST', `/v1/rooms/${room.body.id}/join`, { team: 9 }, c.accessToken)).status, 400);
    assert.equal((await request('POST', `/v1/rooms/${room.body.id}/invites`, { inviteeAccountId: c.account.id, team: 9 }, a.accessToken)).status, 400);
    assert.equal((await request('POST', `/v1/rooms/${room.body.id}/ready`, { ready: true, team: 9 }, a.accessToken)).status, 400);
    assert.equal((await request('POST', `/v1/rooms/${room.body.id}/start`, {}, a.accessToken)).status, 409);
    await request('POST', `/v1/rooms/${room.body.id}/ready`, { ready: true }, a.accessToken);
    await request('POST', `/v1/rooms/${room.body.id}/ready`, { ready: true }, b.accessToken);
    const started = await request('POST', `/v1/rooms/${room.body.id}/start`, {}, a.accessToken);
    assert.equal(started.status, 200); assert.equal(started.body.state, 'running');
    const specification = host.provisions[0] as { mode: string; players: number; members: { accountId: string; playerSlot: number }[] };
    assert.equal(specification.mode, 'teams'); assert.equal(specification.players, 40);
    assert.deepEqual(specification.members.map(member => member.accountId), [a.account.id, b.account.id]);
    assert.deepEqual(specification.members.map(member => member.playerSlot), [0, 1]);

  } finally { await app.close(); }
});
