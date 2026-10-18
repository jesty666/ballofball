import { RankService } from '../src/player-rank.js';
import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash, createHmac, randomBytes, randomUUID } from 'node:crypto';
import { spawn, ChildProcess } from 'node:child_process';
import { once } from 'node:events';
import { resolve } from 'node:path';
import { createServer } from 'node:net';
import protobuf from 'protobufjs';
import WebSocket from 'ws';
import { setTimeout as delay } from 'node:timers/promises';
import { mkdtemp, rm } from 'node:fs/promises';
import { homedir, tmpdir } from 'node:os';
import { existsSync } from 'node:fs';
import { openDatabase } from '../src/database.js';
import { createApp } from '../src/app.js';
import { HttpRoomHost, Lobby } from '../src/lobby.js';

const root = await protobuf.load(resolve('../protocol/room.proto'));
const Envelope = root.lookupType('ball.network.v1.Envelope'), Canonical = root.lookupType('ball.network.v1.CanonicalState');
function canonicalValues(value: any): any {
  if (Array.isArray(value)) return value.map(canonicalValues);
  if (value && typeof value === 'object' && !Buffer.isBuffer(value)) return Object.fromEntries(Object.entries(value)
    .filter(([, entry]) => entry !== 0 && entry !== false && entry !== '' && entry !== null &&
      !(Array.isArray(entry) && entry.length === 0) && !(Buffer.isBuffer(entry) && entry.length === 0))
    .map(([key, entry]) => [key, canonicalValues(entry)]));
  return value;
}
const port = async () => {
  const server = createServer(); server.listen(0, '127.0.0.1'); await once(server, 'listening');
  const address = server.address(); const number = typeof address === 'object' && address ? address.port : 0;
  await new Promise<void>(resolveClose => server.close(() => resolveClose())); return number;
};

class Client {
  socket!: WebSocket;
  header: any;
  messages: any[] = [];
  entities = new Map<number, any>();
  players = new Map<number, any>();
  stateId = 0;
  errors: Error[] = [];
  autoAck = true;
  ackDelayMillis = 0;
  compactDeltas = true;
  motionCount = 0;

  async connect(endpoint: string, ticket: object, ticketKey: string) {
    const payload = Buffer.from(JSON.stringify(ticket)).toString('base64url');
    const signed = `${payload}.${createHmac('sha256', ticketKey).update(payload).digest('base64url')}`;
    await this.connectSigned(endpoint, signed, (ticket as any).roomId, (ticket as any).roomGeneration);
  }
  async connectSigned(endpoint: string, ticket: string, roomId: string, roomGeneration: number) {
    this.socket = new WebSocket(endpoint); this.socket.on('error', error => this.errors.push(error));
    this.socket.on('message', bytes => {
      try {
        const message = Envelope.toObject(Envelope.decode(bytes as Buffer), { longs: Number, bytes: Buffer, defaults: true });
        if (message.baseline) {
          this.header = message; this.stateId = (message.baseline as any).stateId;
          this.entities = new Map((message.baseline as any).entities.map((entity: any) => [entity.entityId, entity]));
          this.players = new Map((message.baseline as any).players.map((player: any) => [player.slot, player]));
          this.verifyAndAck(message, (message.baseline as any).view, (message.baseline as any).stateSha256);
        } else if (message.delta) {
          const delta = message.delta as any;
          assert.equal(delta.baseStateId, this.stateId, 'Delta base mismatch');
          this.header = message;
          delta.removals.forEach((entity: any) => this.entities.delete(entity.entityId));
          delta.upserts.forEach((entity: any) => this.entities.set(entity.entityId, entity));
          delta.motions.forEach((motion: any) => {
            this.motionCount++;
            const basis = this.entities.get(motion.entityId);
            assert.ok(basis && basis.lifeGeneration === motion.lifeGeneration, 'Motion lifetime mismatch');
            this.entities.set(motion.entityId, { ...basis, x: basis.x + motion.deltaX, y: basis.y + motion.deltaY,
              velocityX: basis.velocityX + motion.deltaVelocityX, velocityY: basis.velocityY + motion.deltaVelocityY,
              mass: motion.mass, mergeTick: motion.mergeTick });
          });
          delta.players.forEach((player: any) => this.players.set(player.slot, player));
          this.stateId = delta.stateId; this.verifyAndAck(message, delta.view, delta.stateSha256);
        } else if (message.heartbeat && !(message.heartbeat as any).reply && this.header) {
          this.send({ heartbeat: { probeId: (message.heartbeat as any).probeId, reply: true } });
        }
        this.messages.push(message);
      } catch (error) { this.errors.push(error as Error); }
    });
    await once(this.socket, 'open');
    this.socket.send(Envelope.encode(Envelope.create({ protocolVersion: 1, roomId, roomGeneration, hello: { ticket, compactDeltas: this.compactDeltas } })).finish());
    await this.wait(message => message.baseline, 5000);
  }
  verifyAndAck(message: any, view: any, expected: Buffer) {
    const observedSlot = message.baseline?.observedSlot ?? this.observedSlot;
    this.observedSlot = observedSlot;
    const canonical = Canonical.create(canonicalValues({ serverTick: message.serverTick, observedSlot,
      entities: [...this.entities.values()].sort((a, b) => a.entityId - b.entityId),
      players: [...this.players.values()].sort((a, b) => a.slot - b.slot), view }));
    const hash = createHash('sha256').update(Canonical.encode(canonical).finish()).digest();
    assert.deepEqual(hash, expected, 'Canonical state hash mismatch');
    if (this.autoAck) {
      const socket = this.socket;
      const bytes = Envelope.encode(Envelope.create({ protocolVersion: 1, roomId: message.roomId,
        roomGeneration: message.roomGeneration, sessionGeneration: message.sessionGeneration,
        subscriptionGeneration: message.subscriptionGeneration, baselineId: message.baselineId,
        committed: { stateId: this.stateId, stateSha256: hash } })).finish();
      if (this.ackDelayMillis) void delay(this.ackDelayMillis).then(() => {
        if (socket.readyState === WebSocket.OPEN) socket.send(bytes);
      });
      else socket.send(bytes);
    }
  }
  observedSlot = 0;
  send(payload: object, overrides: object = {}) {
    const message = { protocolVersion: 1, roomId: this.header.roomId, roomGeneration: this.header.roomGeneration,
      sessionGeneration: this.header.sessionGeneration, subscriptionGeneration: this.header.subscriptionGeneration,
      baselineId: this.header.baselineId, ...payload, ...overrides };
    this.socket.send(Envelope.encode(Envelope.create(message)).finish());
  }
  async wait(predicate: (message: any) => boolean, timeout = 3000) {
    const until = Date.now() + timeout;
    while (Date.now() < until) {
      if (this.errors.length) throw this.errors[0];
      const index = this.messages.findIndex(predicate);
      if (index >= 0) return this.messages.splice(index, 1)[0];
      await delay(10);
    }
    throw new Error('Timed out waiting for room message');
  }
  close() { this.socket?.terminate(); }
}

test('Real C# room process: canonical baselines/deltas, inputs, actions, watch, rejoin and HTTP admission', { timeout: 60000 }, async () => {
  const number = await port(), base = `http://127.0.0.1:${number}`, wsBase = `ws://127.0.0.1:${number}`;
  const internalKey = randomBytes(32).toString('hex'), ticketKey = randomBytes(32).toString('hex');
  const checkpointDir = await mkdtemp(resolve(tmpdir(), 'ball-room-test-'));
  const roomDll = resolve(globalThis.process.env.BALL_ROOM_SERVER_DLL ?? '../room/bin/Release/net10.0/Ball.RoomServer.dll');
  const localDotnet = resolve('../../tools/dotnet', globalThis.process.platform === 'win32' ? 'dotnet.exe' : 'dotnet');
  const userDotnet = resolve(homedir(), '.dotnet', globalThis.process.platform === 'win32' ? 'dotnet.exe' : 'dotnet');
  const dotnet = globalThis.process.env.BALL_DOTNET ??
    (existsSync(localDotnet) ? localDotnet : existsSync(userDotnet) ? userDotnet : 'dotnet');
  const process: ChildProcess = spawn(dotnet, [roomDll, '--urls', base], { env: { ...globalThis.process.env,
    BALL_INTERNAL_KEY: internalKey, BALL_TICKET_KEY: ticketKey, BALL_UDP_PORT: '0', BALL_BIND_HOST: '127.0.0.1',
    BALL_CHECKPOINT_DIR: checkpointDir }, stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true });
  let logs = ''; process.stdout!.on('data', chunk => { logs += chunk; }); process.stderr!.on('data', chunk => { logs += chunk; });
  const clients: Client[] = [];
  let business: Awaited<ReturnType<typeof createApp>> | undefined;
  try {
    let ready = false;
    for (let i = 0; i < 100; i++) {
      if (process.exitCode !== null) throw new Error('Room process exited: ' + logs);
      try { if ((await fetch(`${base}/health`)).ok) { ready = true; break; } } catch {}
      await delay(50);
    }
    assert.ok(ready, logs);
    assert.equal((await fetch(`${base}/internal/rooms`)).status, 401);
    assert.equal((await fetch(`${base}/internal/udp-metrics`)).status, 401);
    const retryMetrics = await fetch(`${base}/internal/udp-metrics`, {
      headers: { 'x-ball-internal-key': internalKey } });
    assert.equal(retryMetrics.status, 200);
    const actualRetryMetrics = await retryMetrics.json() as any;
    assert.equal(actualRetryMetrics.retryPumpMillis, 10);
    assert.ok(actualRetryMetrics.processCpuMillis >= 0 && actualRetryMetrics.processAllocatedBytes >= 0);
    const provision = async (specification: object) => {
      const prepared = await fetch(`${base}/internal/rooms/prepare`, { method: 'POST', headers: {
        'content-type': 'application/json', 'x-ball-internal-key': internalKey }, body: JSON.stringify(specification) });
      if (!prepared.ok) return prepared;
      const { permit } = await prepared.json() as any;
      return fetch(`${base}/internal/rooms`, { method: 'POST', headers: {
        'content-type': 'application/json', 'x-ball-internal-key': internalKey }, body: JSON.stringify({ spec: specification, permit }) });
    };
    const specification = { requestId: randomUUID(), roomId: 'REALTEST', roomGeneration: 1, mode: 'free',
      players: 2, foodCount: 20, playerStartMass: 1000, allowSpectators: true,
      members: [{ accountId: 'player-a', playerSlot: 0, nickname: '指南针' }, { accountId: 'player-b', playerSlot: 1, nickname: '西红柿' }] };
    assert.equal((await provision(specification)).status, 200);
    assert.equal((await provision(specification)).status, 200);
    assert.equal((await provision({ ...specification, players: 3 })).status, 409);
    const claims = (accountId: string, playerSlot: number, role = 'player') => ({ roomId: 'REALTEST', roomGeneration: 1,
      accountId, playerSlot, role, watchAccountId:role==='watch'?'player-a':undefined, expiresAt: Math.floor(Date.now() / 1000) + 30, ticketId: randomUUID() });
    const a = new Client(), b = new Client(); clients.push(a, b);
    b.compactDeltas = false;
    await a.connect(`${wsBase}/rooms/REALTEST`, claims('player-a', 0), ticketKey);
    await b.connect(`${wsBase}/rooms/REALTEST`, claims('player-b', 1), ticketKey);
    await a.wait(message => message.delta); await b.wait(message => message.delta);
    b.send({ input: { inputSeq: 1, steering: 1, directionX: 32767, directionY: 0 } });
    const result = await b.wait(message => message.inputResult?.inputSeq === 1);
    assert.equal(result.inputResult.result, 'processed'); assert.ok(result.inputResult.appliedTick > 0);
    b.send({ input: { inputSeq: 2, steering: 2, splitActionSeq: 1, feedHeld: true, targetRelativeFeed: true } });
    await b.wait(message => message.inputResult?.inputSeq === 2);
    await b.wait(message => message.delta && [...b.entities.values()].filter(entity => entity.kind === 0 && entity.ownerSlot === 1).length === 2);
    // Socket callbacks can advance the live map beyond the split frame before
    // this polling continuation runs; a newborn can consume feed on a later
    // tick. Require a committed feed birth, rather than its continued presence
    // in the newest map. Held feed also retries on its 120ms gameplay cooldown.
    await b.wait(message => message.delta?.upserts.some((entity: any) => entity.kind === 2));
    b.send({ input: { inputSeq: 2, steering: 2, splitActionSeq: 1 } });
    const duplicate = await b.wait(message => message.inputResult?.inputSeq === 2);
    assert.equal(duplicate.inputResult.splitActionSeq, 1);
    b.send({ input: { inputSeq: 3, steering: 0, splitActionSeq: 1 } });
    await b.wait(message => message.inputResult?.inputSeq === 3);
    await delay(120);
    assert.equal([...b.entities.values()].filter(entity => entity.kind === 0 && entity.ownerSlot === 1).length, 2);
    assert.equal(b.motionCount, 0, 'Legacy peer received compact entity updates');
    const watch = new Client(); clients.push(watch);
    await watch.connect(`${wsBase}/rooms/REALTEST`, claims('watcher', -1, 'watch'), ticketKey);
    watch.send({ input: { inputSeq: 1, steering: 0 } });
    assert.equal((await watch.wait(message => message.error?.code === 'spectator_input')).error.code, 'spectator_input');
    await delay(220); watch.send({ watch: { playerSlot: 1, requestId: 1 } });
    assert.equal((await watch.wait(message=>message.error?.code==='watch_target_locked')).error.code,'watch_target_locked');
    assert.equal(watch.observedSlot,0);
    const rejoined = new Client(); clients.push(rejoined);
    const oldGeneration = b.header.sessionGeneration;
    await rejoined.connect(`${wsBase}/rooms/REALTEST`, claims('player-b', 1), ticketKey);
    assert.equal(rejoined.header.sessionGeneration, oldGeneration + 1);
    await delay(100); assert.notEqual(b.socket.readyState, WebSocket.OPEN);
    const priorRejoinedBaseline=rejoined.header.baselineId;
    rejoined.messages = []; rejoined.autoAck = false;
    await rejoined.wait(message => message.delta);
    const recovered = await rejoined.wait(message => message.baseline, 2500);
    assert.ok(recovered.baselineId > priorRejoinedBaseline); rejoined.autoAck = true;
    rejoined.send({ committed: { stateId: rejoined.stateId, stateSha256: recovered.baseline.stateSha256 } });
    // Established session inputs remain authoritative while its view is replaced.
    a.send({ input: { inputSeq: 1, steering: 1, directionX: 32767 } });
    await a.wait(message => message.inputResult?.inputSeq === 1);
    await a.wait(message => message.delta && message.delta.motions.length > 0);
    assert.ok(a.motionCount > 0, 'Negotiated peer did not receive compact updates');
    a.messages = []; a.autoAck = false;
    await a.wait(message => message.delta);
    const previousBaseline = a.header.baselineId;
    const replaced = await a.wait(message => message.baseline, 2500);
    a.send({ input: { inputSeq: 2, steering: 1, directionX: 32767, splitActionSeq: 1, feedHeld: true } },
      { baselineId: previousBaseline });
    const inFlightInput = await a.wait(message => message.inputResult?.inputSeq === 2);
    assert.equal(inFlightInput.inputResult.result, 'processed');
    assert.ok(inFlightInput.inputResult.appliedTick > replaced.serverTick);
    a.send({ input: { inputSeq: 2, steering: 1, directionX: 32767, splitActionSeq: 1 } },
      { baselineId: previousBaseline });
    assert.deepEqual((await a.wait(message => message.inputResult?.inputSeq === 2)).inputResult, inFlightInput.inputResult);
    a.send({ input: { inputSeq: 3, steering: 0, splitActionSeq: 1 } });
    assert.equal((await a.wait(message => message.inputResult?.inputSeq === 3)).inputResult.result, 'processed');
    a.autoAck = true;
    a.send({ committed: { stateId: a.stateId, stateSha256: replaced.baseline.stateSha256 } });
    await a.wait(message => message.delta);
    a.send({ input: { inputSeq: 4, steering: 1, directionX: 32767, splitActionSeq: 1 } });
    assert.equal((await a.wait(message => message.inputResult?.inputSeq === 4)).inputResult.result, 'processed');
    await delay(120);
    assert.equal([...a.entities.values()].filter(entity => entity.kind === 0 && entity.ownerSlot === 0).length, 2,
      'In-flight split was lost or duplicated after rebaseline');
    a.send({ input: { inputSeq: 5, steering: 1, directionX: -32767, splitActionSeq: 2 } });
    assert.equal((await a.wait(message => message.inputResult?.inputSeq === 5)).inputResult.result, 'processed');
    await a.wait(message => message.delta && [...a.entities.values()].filter(entity => entity.kind === 0 && entity.ownerSlot === 0).length === 4);
    for (const client of clients) assert.equal(client.errors.length, 0);

    const delayed = new Client(); clients.push(delayed); delayed.ackDelayMillis = 160;
    await delayed.connect(`${wsBase}/rooms/REALTEST`, claims('delayed-watch', -1, 'watch'), ticketKey);
    await delayed.wait(message => message.delta); delayed.messages = [];
    const observedAt = performance.now(); await delay(1200);
    const delayedStates = delayed.messages.filter(message => message.delta).length;
    console.log(`ROOM_DELAYED_ACK_OBSERVATION ack_delay_ms=160 elapsed_ms=${(performance.now() - observedAt).toFixed(1)} states=${delayedStates}`);
    assert.ok(delayedStates >= 22, `Delayed ACK throttled scene updates: ${delayedStates} in 1.2s`);
    assert.equal(delayed.errors.length, 0);
    delayed.close();

    const windowed = new Client(); clients.push(windowed); windowed.autoAck = false;
    await windowed.connect(`${wsBase}/rooms/REALTEST`, claims('window-watch', -1, 'watch'), ticketKey);
    windowed.send({ committed: { stateId: windowed.stateId, stateSha256: windowed.header.baseline.stateSha256 } });
    windowed.messages = []; await delay(500);
    const withheld = windowed.messages.filter(message => message.delta);
    assert.equal(withheld.length, 8, 'Uncommitted state window must fill and stop at 8');
    const last = withheld.at(-1)!;
    windowed.send({ committed: { stateId: last.delta.stateId, stateSha256: last.delta.stateSha256 } });
    const resumed = await windowed.wait(message => message.delta?.baseStateId === last.delta.stateId);
    windowed.send({ committed: { stateId: withheld[0].delta.stateId, stateSha256: withheld[0].delta.stateSha256 } });
    await delay(80);
    assert.equal(windowed.messages.some(message => message.error?.code === 'unknown_state_ack'), false,
      'Late cumulative ACK was rejected');
    windowed.send({ committed: { stateId: resumed.delta.stateId, stateSha256: Buffer.alloc(32) } });
    await windowed.wait(message => message.error?.code === 'hash_mismatch');
    const replacedWindow = await windowed.wait(message => message.baseline?.stateId > resumed.delta.stateId);
    windowed.autoAck = true;
    windowed.send({ committed: { stateId: replacedWindow.baseline.stateId, stateSha256: replacedWindow.baseline.stateSha256 } });
    await windowed.wait(message => message.delta && message.baselineId === replacedWindow.baselineId);
    assert.equal(windowed.errors.length, 0);
    console.log('ROOM_STATE_WINDOW_CHECKS PASS capped_states=8 cumulative_ack late_ack bad_hash_rebaseline chain_recovery');

    const businessDatabase = await openDatabase(undefined, 'memory://');
    const httpRoomHost = new HttpRoomHost(base, internalKey);
    business = await createApp({ database: businessDatabase, roomHost: httpRoomHost,
      ticketKey, publicRoomUrl: wsBase, maintenance: false, logger: false });
    const credentials = { username: 'real_http_user', nickname: '指南针', password: 'correct-password' };
    assert.equal((await business.app.inject({ method: 'POST', url: '/v1/auth/register', payload: credentials })).statusCode, 200);
    const logged = (await business.app.inject({ method: 'POST', url: '/v1/auth/login', payload: credentials })).json();
    const headers = { authorization: `Bearer ${logged.accessToken}` };
    const room = (await business.app.inject({ method: 'POST', url: '/v1/rooms', headers, payload: { mode: 'teams', name: '实际开局' } })).json();
    const guestCredentials = { username: 'restore_guest', nickname: '退房玩家', password: 'correct-password' };
    assert.equal((await business.app.inject({ method: 'POST', url: '/v1/auth/register', payload: guestCredentials })).statusCode, 200);
    const guest = (await business.app.inject({ method: 'POST', url: '/v1/auth/login', payload: guestCredentials })).json();
    const guestHeaders = { authorization: `Bearer ${guest.accessToken}` };
    assert.equal((await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/join`, headers: guestHeaders, payload: { team: 1 } })).statusCode, 200);
    await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/ready`, headers: guestHeaders, payload: { ready: true } });
    await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/ready`, headers, payload: { ready: true } });
    assert.equal((await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/start`, headers })).json().state, 'running');
    const issued = (await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/ticket`, headers, payload: { role: 'player' } })).json();
    const real = new Client(); clients.push(real);
    await real.connectSigned(issued.endpoint, issued.ticket, issued.roomId, issued.roomGeneration);
    assert.equal(real.players.get(0).nickname, '指南针'); assert.equal(real.players.size, 40);
    const csharpTicket = (await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/ticket`, headers, payload: { role: 'player' } })).json();
    const csharp = spawn(dotnet, [resolve(globalThis.process.env.BALL_CLIENT_SMOKE_DLL ?? '../client-smoke/bin/Release/net10.0/Ball.ClientSmoke.dll'), csharpTicket.endpoint,
      csharpTicket.ticket, csharpTicket.roomId, String(csharpTicket.roomGeneration)], { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    let smokeOutput = ''; csharp.stdout!.on('data', bytes => { smokeOutput += bytes; }); csharp.stderr!.on('data', bytes => { smokeOutput += bytes; });
    const [smokeExit] = await once(csharp, 'exit');
    assert.equal(smokeExit, 0, smokeOutput); assert.match(smokeOutput, /CSHARP_ROOM_CLIENT PASS/);
    assert.equal((await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/leave`, headers: guestHeaders })).statusCode, 204);
    const restored = new Lobby(httpRoomHost, ticketKey, wsBase, Date.now, '', businessDatabase);
    await restored.restore();
    assert.equal(restored.get(room.id).state, 'running');
    assert.equal(restored.get(room.id).members.length, 1);
    const restoredProvision = (await businessDatabase.query<{ request_id: string }>('SELECT request_id FROM lobby_rooms WHERE id=$1', [room.id])).rows[0];
    assert.equal(await httpRoomHost.exists(room.id, issued.roomGeneration, restoredProvision.request_id), true);
    assert.equal(await httpRoomHost.exists(room.id, issued.roomGeneration + 1, restoredProvision.request_id), false);
    assert.equal(await httpRoomHost.exists(room.id, issued.roomGeneration, 'other-request'), false);
    const restoredTicket = restored.ticket(logged.account, room.id, 'player');
    const restoredClient = new Client(); clients.push(restoredClient);
    await restoredClient.connectSigned(restoredTicket.endpoint, restoredTicket.ticket, restoredTicket.roomId, restoredTicket.roomGeneration);
    assert.equal(restoredClient.players.get(0).nickname, '指南针');
    // Old databases lack the frozen roster but may still have the authoritative
    // room alive. They must preserve that room without sending a partial spec.
    await businessDatabase.query('UPDATE lobby_rooms SET provision_spec=NULL WHERE id=$1', [room.id]);
    const legacyRestored = new Lobby(httpRoomHost, ticketKey, wsBase, Date.now, '', businessDatabase);
    await legacyRestored.restore();
    assert.equal(legacyRestored.get(room.id).state, 'running');
    console.log('ROOM_BUSINESS_RESTORE_CHECKS PASS immutable_roster legacy_live exact_provision_identity');
    const leaving = await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/leave`, headers });
    assert.equal(leaving.statusCode, 204);

    // Exercise automatic rank assignment through the real C# provisioner,
    // canonical scene and shared game client. These accounts/database and the
    // room process are isolated fixtures, never production users.
    const aiHeaders=[headers,guestHeaders],attempts:any[]=[];
    for(const account of [logged.account,guest.account]) {
      await new RankService(businessDatabase).get(account.id);
      await businessDatabase.query('UPDATE player_rank_seasons SET points=61,peak_points=61 WHERE account_id=$1',[account.id]);
    }
    for(const auth of aiHeaders) {
      const party=(await business.app.inject({method:'POST',url:'/v1/party',headers:auth})).json();
      assert.equal(party.aiDifficulty,3);
      const changed=await business.app.inject({method:'POST',url:'/v1/party/ai-difficulty',headers:auth,
        payload:{aiDifficulty:3,expectedVersion:party.version}});
      assert.equal(changed.statusCode,409);assert.equal(changed.json().code,'ai_difficulty_automatic');
      const queued=await business.app.inject({method:'POST',url:'/v1/party/match',headers:auth});
      assert.equal(queued.statusCode,200);assert.equal(queued.json().aiDifficulty,3);attempts.push(queued.json());
    }
    let assigned:any;const assignmentDeadline=Date.now()+15000;
    while(Date.now()<assignmentDeadline) {
      for(const auth of aiHeaders)await business.app.inject({method:'POST',url:'/v1/presence/heartbeat',headers:auth});
      await business.lobby.maintain();
      assigned=(await business.app.inject({method:'GET',url:`/v1/matches/${attempts[0].id}`,headers})).json();
      if(assigned.state==='assigned')break;
      assert.equal(assigned.state,'queued');await delay(150);
    }
    assert.equal(assigned.state,'assigned');assert.equal(assigned.aiDifficulty,3);
    const aiRoomId=assigned.roomId;
    const authority=(await (await fetch(`${base}/internal/rooms`,{headers:{'x-ball-internal-key':internalKey}})).json() as any[])
      .find(value=>value.roomId===aiRoomId);
    assert.equal(authority.spec.aiDifficulty,3);assert.equal(authority.spec.players,40);
    const aiTicket=(await business.app.inject({method:'POST',url:`/v1/rooms/${aiRoomId}/ticket`,headers,payload:{role:'player'}})).json();
    const aiClient=new Client();clients.push(aiClient);
    await aiClient.connectSigned(aiTicket.endpoint,aiTicket.ticket,aiTicket.roomId,aiTicket.roomGeneration);
    await aiClient.wait(message=>message.delta);assert.equal(aiClient.players.size,40);assert.equal(aiClient.errors.length,0);
    aiClient.send({input:{inputSeq:1,steering:1,directionX:32767}});
    assert.equal((await aiClient.wait(message=>message.inputResult?.inputSeq===1)).inputResult.result,'processed');
    const aiCsharpTicket=(await business.app.inject({method:'POST',url:`/v1/rooms/${aiRoomId}/ticket`,headers:guestHeaders,payload:{role:'player'}})).json();
    const aiCsharp=spawn(dotnet,[resolve(globalThis.process.env.BALL_CLIENT_SMOKE_DLL??'../client-smoke/bin/Release/net10.0/Ball.ClientSmoke.dll'),
      aiCsharpTicket.endpoint,aiCsharpTicket.ticket,aiCsharpTicket.roomId,String(aiCsharpTicket.roomGeneration)],
      {windowsHide:true,stdio:['ignore','pipe','pipe']});
    let aiSmokeOutput='';aiCsharp.stdout!.on('data',bytes=>{aiSmokeOutput+=bytes;});aiCsharp.stderr!.on('data',bytes=>{aiSmokeOutput+=bytes;});
    const [aiSmokeExit]=await once(aiCsharp,'exit');assert.equal(aiSmokeExit,0,aiSmokeOutput);
    assert.match(aiSmokeOutput,/CSHARP_ROOM_CLIENT PASS/);
    console.log('TEAM_AI_REAL_SERVICE_CHECKS PASS rank_king_auto_high manual_override_rejected real10s_match room_spec3 canonical40 shared_client_input');
  } finally {
    clients.forEach(client => client.close());
    if (business) await business.app.close();
    const exited = process.exitCode !== null ? Promise.resolve() : once(process, 'exit');
    process.kill(); await exited;
    await rm(checkpointDir, { recursive: true, force: true });
  }
});
