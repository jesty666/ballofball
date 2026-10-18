import test from 'node:test';
import assert from 'node:assert/strict';
import { spawn, type ChildProcess } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { once } from 'node:events';
import { existsSync } from 'node:fs';
import { mkdtemp, rm } from 'node:fs/promises';
import { createServer as createHttpServer } from 'node:http';
import { createServer } from 'node:net';
import { homedir, tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

// A real old POST is retained outside the killed business process. No host
// implementation is mocked: it is forwarded to an isolated C# registry only
// after a real replacement business process has completed recovery.
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(done => { resolve = done; });
  return { promise, resolve };
}
async function unusedPort() {
  const server = createServer(); server.listen(0, '127.0.0.1'); await once(server, 'listening');
  const address = server.address(); assert.ok(address && typeof address === 'object');
  const port = address.port; await new Promise<void>(done => server.close(() => done())); return port;
}
async function stop(child: ChildProcess, signal: NodeJS.Signals = 'SIGTERM') {
  if (child.exitCode !== null || child.signalCode !== null) return;
  const exited = once(child, 'exit'); child.kill(signal);
  const timeout = setTimeout(() => { if (child.exitCode === null && child.signalCode === null) child.kill('SIGKILL'); }, 4000);
  try { await exited; } finally { clearTimeout(timeout); }
}
async function ready(base: string, child: ChildProcess, logs: () => string) {
  for (let count = 0; count < 150; count++) {
    if (child.exitCode !== null || child.signalCode !== null) throw new Error('Isolated fixture exited: ' + logs());
    try { if ((await fetch(base + '/health', { signal: AbortSignal.timeout(500) })).ok) return; } catch {}
    await delay(40);
  }
  throw new Error('Isolated fixture did not become ready: ' + logs());
}

for (const restartHost of [false, true]) test(
  `A queued old POST cannot create after business recovery fences it${restartHost ? ' and the host also restarts' : ''}`,
  { timeout: 45000 }, async () => {
    const directory = await mkdtemp(join(tmpdir(), 'ball-operation-fence-'));
    const internalKey = randomBytes(32).toString('hex'), ticketKey = randomBytes(32).toString('hex');
    const roomPort = await unusedPort(), businessPort = await unusedPort();
    const roomUrl = `http://127.0.0.1:${roomPort}`, businessUrl = `http://127.0.0.1:${businessPort}`;
    const localDotnet = resolve('../../tools/dotnet', process.platform === 'win32' ? 'dotnet.exe' : 'dotnet');
    const userDotnet = resolve(homedir(), '.dotnet', process.platform === 'win32' ? 'dotnet.exe' : 'dotnet');
    const dotnet = process.env.BALL_DOTNET ?? (existsSync(localDotnet) ? localDotnet : existsSync(userDotnet) ? userDotnet : 'dotnet');
    const roomDll = resolve(process.env.BALL_ROOM_SERVER_DLL ?? '../room/bin/Release/net10.0/Ball.RoomServer.dll');
    assert.ok(existsSync(roomDll), 'Build the isolated room fixture DLL before this integration test');
    let log = '', roomChild: ChildProcess | undefined, businessChild: ChildProcess | undefined;
    const children: ChildProcess[] = [];
    const watch = (child: ChildProcess) => {
      children.push(child); child.stdout!.on('data', chunk => { log += chunk; }); child.stderr!.on('data', chunk => { log += chunk; });
      return child;
    };
    const startRoom = async () => {
      roomChild = watch(spawn(dotnet, [roomDll, '--urls', roomUrl], { env: { ...process.env,
        BALL_INTERNAL_KEY: internalKey, BALL_TICKET_KEY: ticketKey, BALL_UDP_PORT: '0', BALL_BIND_HOST: '127.0.0.1',
        BALL_CHECKPOINT_DIR: join(directory, 'checkpoints') }, stdio: ['ignore', 'pipe', 'pipe'] }));
      await ready(roomUrl, roomChild, () => log);
    };
    const queued = deferred<Record<string, any>>(), release = deferred<void>();
    const lateResult = deferred<{ status: number; body: string }>();
    let held = false;
    const proxy = createHttpServer(async (request, response) => {
      try {
        const chunks: Buffer[] = []; for await (const part of request) chunks.push(Buffer.from(part));
        const body = Buffer.concat(chunks).toString('utf8');
        const old = request.method === 'POST' && request.url === '/internal/rooms' && !held;
        if (old) { held = true; queued.resolve(JSON.parse(body)); await release.promise; }
        const upstream = await fetch(roomUrl + request.url, { method: request.method,
          headers: { 'content-type': 'application/json', 'x-ball-internal-key': internalKey },
          body: body || undefined, signal: AbortSignal.timeout(5000) });
        const result = await upstream.text();
        if (old) lateResult.resolve({ status: upstream.status, body: result });
        if (!response.destroyed) { response.writeHead(upstream.status, { 'content-type': 'application/json' }); response.end(result); }
      } catch (error) { if (!response.destroyed) { response.writeHead(502); response.end(); } }
    });
    proxy.listen(0, '127.0.0.1'); await once(proxy, 'listening');
    const proxyAddress = proxy.address(); assert.ok(proxyAddress && typeof proxyAddress === 'object');
    const startBusiness = async () => {
      businessChild = watch(spawn(process.execPath, ['--import', 'tsx', 'src/main.ts'], { cwd: process.cwd(),
        env: { ...process.env, DATABASE_URL: '', BALL_INTERNAL_KEY: internalKey, BALL_TICKET_KEY: ticketKey,
          BALL_DATABASE_DIR: join(directory, 'business'), BALL_ROOM_HOST_URL: `http://127.0.0.1:${proxyAddress.port}`,
          BALL_PUBLIC_ROOM_URL: roomUrl.replace('http:', 'ws:'), BALL_BIND_HOST: '127.0.0.1', PORT: String(businessPort) },
        stdio: ['ignore', 'pipe', 'pipe'] }));
      await ready(businessUrl, businessChild, () => log);
    };
    const api = async (path: string, body?: object, token?: string) => {
      const reply = await fetch(businessUrl + path, { method: body === undefined ? 'GET' : 'POST',
        headers: { 'content-type': 'application/json', ...(token ? { authorization: 'Bearer ' + token } : {}) },
        body: body === undefined ? undefined : JSON.stringify(body), signal: AbortSignal.timeout(5000) });
      const value = await reply.json() as any; assert.equal(reply.status, 200, path + ': ' + JSON.stringify(value)); return value;
    };
    try {
      await startRoom(); await startBusiness();
      const suffix = randomBytes(5).toString('hex'), sessions = [];
      for (let index = 0; index < 2; index++) {
        const credentials = { username: `fence_${suffix}_${index}`, password: randomBytes(20).toString('hex') };
        await api('/v1/auth/register', { ...credentials, nickname: 'Fence fixture ' + index });
        sessions.push(await api('/v1/auth/login', credentials));
      }
      const room = await api('/v1/rooms', { name: '迟到POST隔离回归', mode: 'free', allowSpectators: true }, sessions[0].accessToken);
      await api(`/v1/rooms/${room.id}/ready`, { ready: true }, sessions[0].accessToken);
      // The first process dies with a durable starting row and an unresolved
      // creating request. The proxy has already captured the complete POST.
      const pending = api(`/v1/rooms/${room.id}/start`, {}, sessions[0].accessToken).catch(() => undefined);
      const oldRequest = await queued.promise, oldSpec = oldRequest.spec ?? oldRequest;
      await stop(businessChild!, 'SIGKILL'); await pending;
      await startBusiness();
      const recovered = await api('/v1/me', undefined, sessions[0].accessToken);
      assert.equal(recovered.room.state, 'waiting', 'Confirmed fenced operation should unlock the waiting room');
      await api(`/v1/rooms/${room.id}/join`, { team: 0 }, sessions[1].accessToken);
      if (restartHost) { await stop(roomChild!); await startRoom(); }
      release.resolve();
      const late = await Promise.race([lateResult.promise, delay(6000).then(() => { throw new Error('Old POST did not finish'); })]);
      assert.equal(late.status, 409, 'The old queued creating POST became a live tick-zero authority after recovery unlocked its roster');
      assert.equal(JSON.parse(late.body).code, 'operation_fenced');
      const hostReply = await fetch(roomUrl + '/internal/rooms', { headers: { 'x-ball-internal-key': internalKey } });
      assert.equal((await hostReply.json() as any[]).length, 0, 'The fenced identity still created a room');
      await api(`/v1/rooms/${room.id}/ready`, { ready: true }, sessions[1].accessToken);
      const fresh = await api(`/v1/rooms/${room.id}/start`, {}, sessions[0].accessToken);
      assert.equal(fresh.state, 'running'); assert.equal(fresh.members.length, 2);
      const live = await fetch(roomUrl + '/internal/rooms', { headers: { 'x-ball-internal-key': internalKey } });
      const current = (await live.json() as any[]).find(value => value.roomId === room.id);
      assert.ok(current); assert.notEqual(current.requestId, oldSpec.requestId, 'Explicit retry reused the fenced operation identity');
      assert.ok(current.roomGeneration > oldSpec.roomGeneration, 'Explicit retry left old tickets valid for the new operation');
      assert.equal(current.spec.members.length, 2);
    } finally {
      release.resolve();
      for (const child of children.reverse()) await stop(child);
      proxy.closeAllConnections(); await new Promise<void>(done => proxy.close(() => done()));
      await rm(directory, { recursive: true, force: true });
    }
  });
