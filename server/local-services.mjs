import { spawn, spawnSync } from 'node:child_process';
import { chmodSync, closeSync, existsSync, mkdirSync, openSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs';
import { randomBytes } from 'node:crypto';
import { networkInterfaces } from 'node:os';
import { isIP } from 'node:net';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';
import { writePublishedDevelopmentEndpoint } from './published-endpoints.mjs';

const serverRoot = dirname(fileURLToPath(import.meta.url));
const dataRoot = resolve(serverRoot, 'data');
const statePath = resolve(dataRoot, 'local-processes.json');
const lockPath = resolve(dataRoot, 'local-services.lock');
const [operation, ...args] = process.argv.slice(2);
const help = `Usage: ./server/start-local.sh [--lan | --ipv6] [--public-host IP] [--bind-host IP] [--udp-bind-host IP]
       [--business-port 7080] [--room-port 7081] [--udp-port 7082]
       ./server/stop-local.sh
Default: local computer only. --lan uses the active network IPv4.
--ipv6 selects a non-temporary global IPv6 on the default interface.
HTTP/WS listen on ::; UDP binds that IPv6 so replies keep the advertised source address.
Supply IPv6 literals without brackets; endpoint URLs add brackets automatically.`;

function endpoint(scheme, host, port) {
  return `${scheme}://${isIP(host) === 6 ? `[${host}]` : host}:${port}`;
}
function healthHost(config) {
  return config.bindHost === '::' ? '::1' : config.bindHost === '0.0.0.0' ? '127.0.0.1' : config.bindHost;
}
function globalIpv6Host() {
  const route = spawnSync('/sbin/route', ['-n', 'get', '-inet6', 'default'], { encoding: 'utf8' });
  const preferred = route.stdout?.match(/interface:\s*(\S+)/)?.[1];
  if (!preferred) throw new Error('No default IPv6 interface. Supply --public-host <global IPv6> --bind-host ::.');
  const result = spawnSync('/sbin/ifconfig', [preferred], { encoding: 'utf8' });
  const usable = result.stdout.split('\n').filter(line => !/\b(?:temporary|deprecated|tentative)\b/.test(line))
    .map(line => ({ line, address: line.match(/\binet6\s+([0-9a-f:]+)/i)?.[1] }))
    .filter(value => value.address && isIP(value.address) === 6 && /^[23][0-9a-f]{3}:/i.test(value.address));
  // macOS may also expose a DHCPv6 address. Prefer its stable SLAAC address
  // so the endpoint stays the same when a DHCP lease is renewed.
  const stable = usable.filter(value => /\bautoconf\b/.test(value.line) && /\bsecured\b/.test(value.line));
  const candidates = (stable.length === 1 ? stable : usable).map(value => value.address);
  if (candidates.length !== 1) throw new Error('Cannot choose one stable global IPv6. Supply --public-host <IPv6> --bind-host ::.');
  return candidates[0];
}

function atomicJson(path, value) {
  const temporary = `${path}.${process.pid}.tmp`;
  writeFileSync(temporary, `${JSON.stringify(value, null, 2)}\n`, { mode: 0o600 });
  renameSync(temporary, path);
  chmodSync(path, 0o600);
}
function alive(pid) {
  if (!Number.isSafeInteger(pid) || pid < 2) return false;
  try { process.kill(pid, 0); return true; } catch { return false; }
}
function identity(pid) {
  const result = spawnSync('ps', ['-p', String(pid), '-o', 'lstart=', '-o', 'command='], { encoding: 'utf8' });
  return result.status === 0 ? result.stdout.trim() : '';
}
function recordedProcesses() {
  return existsSync(statePath) ? JSON.parse(readFileSync(statePath, 'utf8')) : undefined;
}
function managedAlive(service) {
  if (!alive(service.pid)) return false;
  const current = identity(service.pid);
  if (current !== service.identity) throw new Error(`Recorded PID ${service.pid} belongs to another process; left it untouched.`);
  return true;
}
function lanHost() {
  const interfaces = networkInterfaces();
  const route = spawnSync('/sbin/route', ['-n', 'get', 'default'], { encoding: 'utf8' });
  const preferred = route.stdout?.match(/interface:\s*(\S+)/)?.[1];
  const candidates = Object.entries(interfaces).flatMap(([name, addresses]) =>
    (addresses ?? []).filter(address => address.family === 'IPv4' && !address.internal)
      .map(address => ({ name, address: address.address })));
  const preferredAddress = candidates.find(candidate => candidate.name === preferred);
  if (preferredAddress) return preferredAddress.address;
  if (candidates.length === 1) return candidates[0].address;
  throw new Error('Cannot choose the LAN IPv4. Supply --public-host <Mac IPv4> --bind-host 0.0.0.0.');
}
function configuration() {
  const config = { businessPort: 7080, roomPort: 7081, udpPort: 7082, publicHost: '127.0.0.1', bindHost: '127.0.0.1' };
  const names = { '--business-port': 'businessPort', '--room-port': 'roomPort', '--udp-port': 'udpPort',
    '--public-host': 'publicHost', '--bind-host': 'bindHost', '--udp-bind-host': 'udpBindHost' };
  for (let index = 0; index < args.length; index++) {
    const argument = args[index];
    if (argument === '--lan') { config.publicHost = lanHost(); config.bindHost = '0.0.0.0'; continue; }
    if (argument === '--ipv6') { config.publicHost = globalIpv6Host(); config.bindHost = '::'; continue; }
    if (!names[argument] || !args[index + 1]) throw new Error(`Invalid argument: ${argument}\n${help}`);
    const key = names[argument];
    config[key] = key.endsWith('Port') ? Number(args[++index]) : args[++index].replace(/^\[([^\]]+)\]$/, '$1');
  }
  for (const value of [config.businessPort, config.roomPort, config.udpPort]) {
    if (!Number.isInteger(value) || value < 1 || value > 65535) throw new Error('Ports must be integers from 1 to 65535.');
  }
  // Wildcard IPv6 UDP replies may choose a temporary interface address. A
  // connected client filters that source because it dialled publicHost.
  config.udpBindHost ??= isIP(config.publicHost) === 6 && config.bindHost === '::'
    ? config.publicHost : config.bindHost;
  for (const value of [config.publicHost, config.bindHost, config.udpBindHost]) {
    if (!isIP(value)) throw new Error('Use an IPv4 or IPv6 address for public and bind hosts.');
  }
  if (config.publicHost === '0.0.0.0' || config.publicHost === '::') throw new Error('--public-host must be a reachable address, not a wildcard.');
  if (['127.0.0.1', '::1'].includes(config.bindHost) && config.publicHost !== config.bindHost)
    throw new Error('A public endpoint requires --bind-host 0.0.0.0, ::, or that interface address.');
  if (isIP(config.publicHost) === 6 && isIP(config.bindHost) !== 6)
    throw new Error('An IPv6 endpoint requires --bind-host :: or an IPv6 interface address.');
  if (isIP(config.publicHost) === 6 && isIP(config.udpBindHost) !== 6)
    throw new Error('An IPv6 UDP endpoint requires an IPv6 --udp-bind-host.');
  return config;
}
function ensureAvailable(config) {
  for (const [protocol, port] of [['TCP', config.businessPort], ['TCP', config.roomPort], ['UDP', config.udpPort]]) {
    const result = spawnSync('/usr/sbin/lsof', ['-nP', `-i${protocol}:${port}`, ...(protocol === 'TCP' ? ['-sTCP:LISTEN'] : []), '-t'], { encoding: 'utf8' });
    if (result.error) throw new Error('lsof is required to check service ports.');
    if (result.status === 0 && result.stdout.trim()) throw new Error(`${protocol} port ${port} is occupied; stop the previous services first.`);
    if (result.status !== 0 && result.status !== 1) throw new Error('Could not check service ports with lsof.');
  }
}
function localSecrets() {
  const configPath = resolve(dataRoot, 'local-config.json');
  if (!existsSync(configPath)) atomicJson(configPath, { internalKey: randomBytes(32).toString('base64'), ticketKey: randomBytes(32).toString('base64') });
  chmodSync(configPath, 0o600);
  const config = JSON.parse(readFileSync(configPath, 'utf8'));
  if (typeof config.internalKey !== 'string' || Buffer.byteLength(config.internalKey) < 32 ||
      typeof config.ticketKey !== 'string' || Buffer.byteLength(config.ticketKey) < 32)
    throw new Error('Invalid local-config.json; restore it or move it aside to generate fresh local keys.');
  return config;
}
function launch(name, command, arguments_, cwd, env) {
  const stdout = openSync(resolve(dataRoot, `${name}.stdout.log`), 'a', 0o600);
  const stderr = openSync(resolve(dataRoot, `${name}.stderr.log`), 'a', 0o600);
  const child = spawn(command, arguments_, { cwd, env, detached: true, stdio: ['ignore', stdout, stderr] });
  closeSync(stdout); closeSync(stderr);
  return new Promise((resolveLaunch, reject) => {
    child.once('error', reject);
    child.once('spawn', () => {
      child.unref();
      resolveLaunch({ pid: child.pid, identity: identity(child.pid), command, arguments: arguments_ });
    });
  });
}
async function terminate(service) {
  if (!managedAlive(service)) return;
  process.kill(service.pid, 'SIGTERM');
  for (let attempt = 0; attempt < 100; attempt++) {
    await delay(100);
    if (!alive(service.pid)) return;
  }
  if (managedAlive(service)) process.kill(service.pid, 'SIGKILL');
}
function printEndpoints(config) {
  console.log(`Business API: ${endpoint('http', config.publicHost, config.businessPort)}`);
  console.log(`Room WS: ${endpoint('ws', config.publicHost, config.roomPort)}`);
  console.log(`Room UDP: ${endpoint('udp', config.publicHost, config.udpPort)}`);
  console.log(`Logs and process state: ${dataRoot}`);
}
function writeDevelopmentEndpoint(config) {
  const resources = resolve(serverRoot, '../unity_ball/Assets/Ball/Runtime/Resources');
  mkdirSync(resources, { recursive: true });
  writePublishedDevelopmentEndpoint(dataRoot, resolve(resources, 'DevelopmentServer.json'),
    endpoint('http', config.publicHost, config.businessPort), !process.env.DATABASE_URL);
}
async function start() {
  const config = configuration();
  const previous = recordedProcesses();
  if (previous) {
    if (previous.services) {
      const running = Object.values(previous.services).map(service => managedAlive(service));
      if (running.some(Boolean)) {
        const sameConfig = Object.entries(config).every(([name, value]) => previous[name] === value);
        const localHost = healthHost(config);
        let healthy = false;
        if (running.length === 2 && running.every(Boolean) && sameConfig) {
          try {
            const health = await fetch(`${endpoint('http', localHost, config.businessPort)}/health`, {
              signal: AbortSignal.timeout(2000),
            }).then(response => response.json());
            healthy = health.roomHostReady === true;
          } catch { }
        }
        if (healthy) {
          writeDevelopmentEndpoint(config);
          console.log('Local ball services are already ready.');
          printEndpoints(config);
          return;
        }
        throw new Error('Local services are already running. Run ./server/stop-local.sh before changing their configuration.');
      }
    }
    if (!previous.services && [previous.roomPid, previous.businessPid].some(alive))
      throw new Error('Legacy local services are still running. Stop them before starting Mac services.');
    rmSync(statePath);
  }
  ensureAvailable(config);
  const secrets = localSecrets();
  const localHost = healthHost(config);
  const env = { ...process.env, BALL_INTERNAL_KEY: secrets.internalKey, BALL_TICKET_KEY: secrets.ticketKey,
    BALL_ROOM_HOST_URL: endpoint('http', localHost, config.roomPort), BALL_PUBLIC_ROOM_URL: endpoint('ws', config.publicHost, config.roomPort),
    BALL_PUBLIC_UDP_URL: endpoint('udp', config.publicHost, config.udpPort), BALL_UDP_PORT: String(config.udpPort),
    BALL_DATABASE_DIR: resolve(dataRoot, 'business'), BALL_CHECKPOINT_DIR: resolve(dataRoot, 'room-checkpoints'),
    PORT: String(config.businessPort), BALL_BIND_HOST: config.bindHost, BALL_UDP_BIND_HOST: config.udpBindHost };
  const services = {};
  try {
    services.room = await launch('room', process.env.BALL_DOTNET, [resolve(serverRoot, 'room/bin/Release/net10.0/Ball.RoomServer.dll'),
      '--urls', endpoint('http', config.bindHost, config.roomPort)], serverRoot, env);
    // Restore may reconcile/fence saved starting operations immediately. The
    // host must finish acquiring its boot owner and loading checkpoints first.
    let hostReady = false;
    for (let attempt = 0; attempt < 150; attempt++) {
      if (!alive(services.room.pid)) throw new Error('Room service exited before readiness.');
      try {
        const response = await fetch(`${endpoint('http', localHost, config.roomPort)}/health`, {
          signal: AbortSignal.timeout(1000),
        });
        const health = response.ok ? await response.json() : null;
        if (health?.status === 'ok' && health.protocolVersion === 1) { hostReady = true; break; }
      } catch { }
      await delay(100);
    }
    if (!hostReady) throw new Error('Room service readiness timed out before business restore.');
    services.business = await launch('business', process.execPath, [resolve(serverRoot, 'business/dist/main.js')], resolve(serverRoot, 'business'), env);
    atomicJson(statePath, { ...config, businessUrl: endpoint('http', config.publicHost, config.businessPort), services });
    let ready = false;
    for (let attempt = 0; attempt < 150; attempt++) {
      if (!Object.values(services).every(service => alive(service.pid))) throw new Error('A local service exited; inspect server/data logs.');
      try {
        const [business, room] = await Promise.all([
          fetch(`${endpoint('http', localHost, config.businessPort)}/health`, { signal: AbortSignal.timeout(1000) }).then(response => response.json()),
          fetch(`${endpoint('http', localHost, config.roomPort)}/health`, { signal: AbortSignal.timeout(1000) }).then(response => response.json()),
        ]);
        const udpOwner = spawnSync('/usr/sbin/lsof', ['-nP', `-iUDP:${config.udpPort}`, '-t'], { encoding: 'utf8' });
        if (business.roomHostReady === true && room.udpPort === config.udpPort &&
            udpOwner.stdout.trim().split('\n').includes(String(services.room.pid))) { ready = true; break; }
      } catch { }
      await delay(100);
    }
    if (!ready) throw new Error('Local services failed readiness checks; inspect server/data logs.');
    // Capture identities after runtime startup, then keep them for PID-reuse protection.
    for (const service of Object.values(services)) service.identity = identity(service.pid);
    atomicJson(statePath, { ...config, businessUrl: endpoint('http', config.publicHost, config.businessPort), services });
    writeDevelopmentEndpoint(config);
    console.log('Local ball services are ready.');
    printEndpoints(config);
  } catch (error) {
    for (const service of Object.values(services)) await terminate(service);
    rmSync(statePath, { force: true });
    throw error;
  }
}
async function stop() {
  if (args.length) throw new Error(help);
  const state = recordedProcesses();
  if (!state) { console.log('No recorded local services.'); return; }
  if (!state.services) throw new Error('Legacy process state found; use the original stop command for those services.');
  // Validate both identities before stopping either service.
  Object.values(state.services).forEach(managedAlive);
  for (const name of ['business', 'room']) if (state.services[name]) await terminate(state.services[name]);
  rmSync(statePath);
  console.log('Local ball services stopped.');
}

if (args.includes('--help') || operation === '--help') { console.log(help); process.exit(0); }
mkdirSync(dataRoot, { recursive: true, mode: 0o700 });
chmodSync(dataRoot, 0o700);
let locked = false;
try {
  mkdirSync(lockPath, { mode: 0o700 }); locked = true;
  writeFileSync(resolve(lockPath, 'pid'), String(process.pid), { mode: 0o600 });
} catch (error) {
  if (error.code !== 'EEXIST') throw error;
  const lockPid = Number(readFileSync(resolve(lockPath, 'pid'), 'utf8'));
  if (alive(lockPid)) throw new Error('Another local service command is running. Try again after it completes.');
  rmSync(lockPath, { recursive: true });
  mkdirSync(lockPath, { mode: 0o700 }); locked = true;
  writeFileSync(resolve(lockPath, 'pid'), String(process.pid), { mode: 0o600 });
}
try {
  if (operation === 'start') await start();
  else if (operation === 'stop') await stop();
  else throw new Error(help);
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
} finally {
  if (locked) rmSync(lockPath, { recursive: true, force: true });
}
