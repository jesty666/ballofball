import test from 'node:test';
import assert from 'node:assert/strict';
import { createApp } from '../src/app.js';
import { openDatabase } from '../src/database.js';
import type { RoomHost } from '../src/lobby.js';

class Host implements RoomHost {
  async prepare() { return { bootEpoch: '1', nonce: '1' }; }
  async provision() {} async remove() {} async retire() {} async health() { return true; }
  async exists() { return false; } async reconcileOrFence(): Promise<'fenced'> { return 'fenced'; }
}

test('HTTP party matching is independent of custom rooms; friend profile/history has explicit known flags', async () => {
  const database = await openDatabase(undefined, 'memory://');
  const { app, auth, history } = await createApp({ database, roomHost: new Host(), maintenance: false, logger: false,
    ticketKey: 'party-http-test-key-at-least-32-characters', publicRoomUrl: 'ws://localhost' });
  try {
    const sessions = [];
    for (const username of ['partyhttp_a', 'partyhttp_b', 'partyhttp_c']) {
      await auth.register(username, username, 'test-password-123');
      sessions.push(await auth.login(username, 'test-password-123'));
    }
    const [a, b, c] = sessions;
    const call = async (who: typeof a, method: 'GET'|'POST', url: string, payload?: object) => {
      const result = await app.inject({ method, url, payload, headers: { authorization: `Bearer ${who.accessToken}` } });
      return { status: result.statusCode, body: result.statusCode === 204 ? null : result.json() };
    };
    await database.query("INSERT INTO friendships VALUES('http-friend',$1,$2,'accepted',0,0)", [a.account.id, b.account.id]);
    assert.equal((await call(c, 'GET', `/v1/players/${a.account.id}/profile`)).status, 403);
    await call(a, 'POST', '/v1/party'); await call(b, 'POST', '/v1/party');
    const invitation = await call(a, 'POST', '/v1/party/invites', { inviteeAccountId: b.account.id });
    assert.equal(invitation.status, 200);
    const accepted = await call(b, 'POST', `/v1/party-invites/${invitation.body.id}/accept`);
    assert.equal(accepted.body.party.members.length, 2);
    const current = await call(a, 'GET', '/v1/me');
    assert.equal(current.body.room, null);
    assert.equal(current.body.party.members.length, 2);
    assert.equal(current.body.party.aiDifficulty,1);
    assert.equal((await call(b,'POST','/v1/party/ai-difficulty',{aiDifficulty:1})).status,409);
    assert.equal((await call(a,'POST','/v1/party/ai-difficulty',{aiDifficulty:0})).status,400);
    assert.equal((await call(a,'POST','/v1/party/ai-difficulty',{aiDifficulty:'hard'})).status,400);
    assert.equal((await app.inject({method:'POST',url:'/v1/party/ai-difficulty',payload:{aiDifficulty:3}})).statusCode,401);
    const selected=await call(a,'POST','/v1/party/ai-difficulty',{aiDifficulty:3,expectedVersion:current.body.party.version});
    assert.equal(selected.status,409);assert.equal(selected.body.code,'ai_difficulty_automatic');
    assert.equal((await call(b,'GET','/v1/party')).body.party.aiDifficulty,1);
    await database.query('UPDATE player_rank_seasons SET points=61,peak_points=61 WHERE account_id=$1',[b.account.id]);
    assert.equal((await call(b,'GET','/v1/party')).body.party.aiDifficulty,3);
    const match = await call(a, 'POST', '/v1/party/match');
    assert.equal(match.body.state, 'queued'); assert.equal(match.body.queuedPlayers, 2); assert.equal(match.body.hasPopulation, true);
    assert.equal(match.body.aiDifficulty,3);
    assert.equal((await call(a,'POST','/v1/party/ai-difficulty',{aiDifficulty:1})).status,409);
    const memberMe = await call(b, 'GET', '/v1/me');
    assert.equal(memberMe.body.match.id, match.body.id);
    assert.equal((await call(b, 'POST', `/v1/matches/${match.body.id}/cancel`)).status, 403);
    assert.equal((await call(a, 'POST', `/v1/matches/${match.body.id}/cancel`)).body.state, 'cancelled');
    const forged=await call(a,'POST','/v1/matches',{mode:'teams',aiDifficulty:1,rankPoints:0});
    assert.equal(forged.status,200);assert.equal(forged.body.aiDifficulty,3,'client downgraded authoritative rank pool');
    await call(a,'POST',`/v1/matches/${forged.body.id}/cancel`);
    assert.equal((await call(a, 'POST', '/v1/rooms', { mode: 'free', name: '独立自建房' })).body.matched, false);
    const spec = { roomId: 'HISTORY-HTTP', roomGeneration: 1, requestId: 'http-result', mode: 'free' as const, players: 60,
      members: [{ accountId: a.account.id, playerSlot: 0, nickname: a.account.nickname }], source: 'matchmaking' as const };
    await history.registerMatch(spec);
    await history.record(spec, { schemaVersion: 1, ...spec, accountId: a.account.id, playerSlot: 0, nickname: a.account.nickname,
      outcome: 'left', rank: 4, rankScope: 'player', finalMass: 0, bodyIngestions: 0, playerEliminations: 0,
      aliveTicks: 25, aliveSeconds: 1, elapsedSeconds: 2, tick: 50, startedAtUnixMs: 1000, endedAtUnixMs: 3000,
      statisticsScope: 'authoritative_player_bodies_and_alive_ticks_v1' });
    const records = await call(b, 'GET', `/v1/players/${a.account.id}/history?offset=0&limit=6`);
    assert.equal(records.body.total, 1); assert.equal(records.body.records[0].hasFinalMass, true);
    assert.equal(records.body.records[0].hasBodyIngestions, true); assert.equal(records.body.records[0].source, 'matchmaking');
    assert.equal((await call(b, 'POST', `/v1/players/${a.account.id}/like`, { enabled: true })).body.likes, 1);
    assert.equal((await call(b, 'POST', `/v1/players/${a.account.id}/follow`, { enabled: true })).body.followers, 1);
    const profile = await call(a, 'GET', `/v1/players/${a.account.id}/profile`);
    assert.equal(profile.body.isSelf, true); assert.equal(profile.body.statistics.hasBestCompletedRank, false);
    assert.equal(profile.body.statistics.hasLargestFinalMass, true); assert.equal(profile.body.statistics.largestFinalMass, 0);
    assert.equal(profile.body.statistics.recordedMatches, 1);
    assert.equal((await call(c, 'GET', `/v1/players/${a.account.id}/history`)).status, 403);
  } finally { await app.close(); }
});
