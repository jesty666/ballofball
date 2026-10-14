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
import { tmpdir } from 'node:os';
import { openDatabase } from '../src/database.js';
import { createApp } from '../src/app.js';
import { HttpRoomHost } from '../src/lobby.js';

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

test('Real C# room process: canonical baselines/deltas, inputs, actions, watch, rejoin and HTTP admission', { timeout: 30000 }, async () => {
  const number = await port(), base = `http://127.0.0.1:${number}`, wsBase = `ws://127.0.0.1:${number}`;
  const internalKey = randomBytes(32).toString('hex'), ticketKey = randomBytes(32).toString('hex');
  const checkpointDir = await mkdtemp(resolve(tmpdir(), 'ball-room-test-'));
  const roomDll = resolve(globalThis.process.env.BALL_ROOM_SERVER_DLL ?? '../room/bin/Release/net10.0/Ball.RoomServer.dll');
  const dotnet = resolve('../../tools/dotnet/dotnet.exe');
  const process: ChildProcess = spawn(dotnet, [roomDll, '--urls', base], { env: { ...globalThis.process.env,
    BALL_INTERNAL_KEY: internalKey, BALL_TICKET_KEY: ticketKey, BALL_UDP_PORT: '0', BALL_CHECKPOINT_DIR: checkpointDir }, stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true });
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
    const provision = async (specification: object) => fetch(`${base}/internal/rooms`, { method: 'POST', headers: {
      'content-type': 'application/json', 'x-ball-internal-key': internalKey }, body: JSON.stringify(specification) });
    const specification = { requestId: randomUUID(), roomId: 'REALTEST', roomGeneration: 1, mode: 'free',
      players: 2, foodCount: 20, playerStartMass: 1000, allowSpectators: true,
      members: [{ accountId: 'player-a', playerSlot: 0, nickname: '指南针' }, { accountId: 'player-b', playerSlot: 1, nickname: '西红柿' }] };
    assert.equal((await provision(specification)).status, 200);
    assert.equal((await provision(specification)).status, 200);
    assert.equal((await provision({ ...specification, players: 3 })).status, 409);
    const claims = (accountId: string, playerSlot: number, role = 'player') => ({ roomId: 'REALTEST', roomGeneration: 1,
      accountId, playerSlot, role, expiresAt: Math.floor(Date.now() / 1000) + 30, ticketId: randomUUID() });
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
    assert.ok([...b.entities.values()].some(entity => entity.kind === 2));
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
    const switched = await watch.wait(message => message.baseline?.observedSlot === 1);
    assert.equal(switched.subscriptionGeneration, 2); assert.equal(switched.baseline.controlledSlot, -1);
    const rejoined = new Client(); clients.push(rejoined);
    const oldGeneration = b.header.sessionGeneration;
    await rejoined.connect(`${wsBase}/rooms/REALTEST`, claims('player-b', 1), ticketKey);
    assert.equal(rejoined.header.sessionGeneration, oldGeneration + 1);
    await delay(100); assert.notEqual(b.socket.readyState, WebSocket.OPEN);
    rejoined.messages = []; rejoined.autoAck = false;
    await rejoined.wait(message => message.delta);
    const recovered = await rejoined.wait(message => message.baseline, 2500);
    assert.ok(recovered.baselineId > switched.baselineId); rejoined.autoAck = true;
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

    business = await createApp({ database: await openDatabase(undefined, 'memory://'), roomHost: new HttpRoomHost(base, internalKey),
      ticketKey, publicRoomUrl: wsBase, maintenance: false, logger: false });
    const credentials = { username: 'real_http_user', nickname: '指南针', password: 'correct-password' };
    assert.equal((await business.app.inject({ method: 'POST', url: '/v1/auth/register', payload: credentials })).statusCode, 200);
    const logged = (await business.app.inject({ method: 'POST', url: '/v1/auth/login', payload: credentials })).json();
    const headers = { authorization: `Bearer ${logged.accessToken}` };
    const room = (await business.app.inject({ method: 'POST', url: '/v1/rooms', headers, payload: { mode: 'teams', name: '实际开局' } })).json();
    await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/ready`, headers, payload: { ready: true } });
    assert.equal((await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/start`, headers })).json().state, 'running');
    const issued = (await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/ticket`, headers, payload: { role: 'player' } })).json();
    const real = new Client(); clients.push(real);
    await real.connectSigned(issued.endpoint, issued.ticket, issued.roomId, issued.roomGeneration);
    assert.equal(real.players.get(0).nickname, '指南针'); assert.equal(real.players.size, 50);
    const csharpTicket = (await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/ticket`, headers, payload: { role: 'player' } })).json();
    const csharp = spawn(dotnet, [resolve(globalThis.process.env.BALL_CLIENT_SMOKE_DLL ?? '../client-smoke/bin/Release/net10.0/Ball.ClientSmoke.dll'), csharpTicket.endpoint,
      csharpTicket.ticket, csharpTicket.roomId, String(csharpTicket.roomGeneration)], { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    let smokeOutput = ''; csharp.stdout!.on('data', bytes => { smokeOutput += bytes; }); csharp.stderr!.on('data', bytes => { smokeOutput += bytes; });
    const [smokeExit] = await once(csharp, 'exit');
    assert.equal(smokeExit, 0, smokeOutput); assert.match(smokeOutput, /CSHARP_ROOM_CLIENT PASS/);
    const leaving = await business.app.inject({ method: 'POST', url: `/v1/rooms/${room.id}/leave`, headers });
    assert.equal(leaving.statusCode, 204);
  } finally {
    clients.forEach(client => client.close());
    if (business) await business.app.close();
    const exited = process.exitCode !== null ? Promise.resolve() : once(process, 'exit');
    process.kill(); await exited;
    await rm(checkpointDir, { recursive: true, force: true });
  }
});
