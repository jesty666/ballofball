import Fastify, { FastifyRequest } from 'fastify';
import { Account, ApiError, AuthService } from './auth.js';
import type { Database } from './database.js';
import { Lobby, Mode, RoomHost } from './lobby.js';
import { FriendService } from './friends.js';
import { InviteService } from './invites.js';

type Config = { database: Database; roomHost: RoomHost; ticketKey: string; publicRoomUrl: string; publicUdpUrl?: string; maintenance?: boolean; logger?: boolean };
const string = (maxLength: number, minLength = 1) => ({ type: 'string', minLength, maxLength });
const object = (properties: object, required: string[]) => ({ type: 'object', additionalProperties: false, properties, required });
const modeSchema = { type: 'string', enum: ['free', 'teams'] };

export async function createApp(config: Config) {
  const app = Fastify({ bodyLimit: 16 * 1024, logger: config.logger === false ? false : { redact: ['req.headers.authorization', 'password', 'refreshToken', 'ticket'] },
    requestTimeout: 10000 });
  const auth = new AuthService(config.database), lobby = new Lobby(config.roomHost, config.ticketKey, config.publicRoomUrl,
    Date.now, config.publicUdpUrl ?? '', config.database);
  await lobby.restore();
  const durable = async <T>(value: T) => { await lobby.flush(); return value; };
  const friends = new FriendService(config.database);
  const invites = new InviteService(config.database);
  const authenticated = new WeakMap<FastifyRequest, Account>();
  const rates = new Map<string, { count: number; expires: number }>();
  const bearer = (request: FastifyRequest) => request.headers.authorization?.match(/^Bearer ([A-Za-z0-9_-]{1,256})$/)?.[1];
  const authorize = async (request: FastifyRequest) => {
    const account = await auth.authenticate(bearer(request)); authenticated.set(request, account); lobby.touch(account);
  };
  const account = (request: FastifyRequest) => authenticated.get(request)!;
  app.setErrorHandler((error, request, reply) => {
    if (error instanceof ApiError) return reply.code(error.status).send({ code: error.code });
    if ((error as { validation?: unknown }).validation) return reply.code(400).send({ code: 'invalid_request' });
    request.log.error({ err: error }, 'Request failed'); return reply.code(500).send({ code: 'internal_error' });
  });
  app.addHook('onRequest', async (request, reply) => {
    const now = Date.now();
    if (rates.size > 4096) for (const [key, value] of rates) if (value.expires <= now) rates.delete(key);
    const authRoute = request.url.startsWith('/v1/auth/');
    const key = `${request.ip}:${authRoute ? 'auth' : 'api'}`;
    let rate = rates.get(key);
    if (!rate || rate.expires <= now) {
      if (rates.size >= 8192) return reply.code(503).send({ code: 'rate_table_full' });
      rate = { count: 0, expires: now + 60000 }; rates.set(key, rate);
    }
    rate.count++;
    if (rate.count > (authRoute ? 30 : 600)) return reply.code(429).send({ code: 'rate_limited' });
  });
  app.get('/health', async () => ({ status: 'ok', roomHostReady: await config.roomHost.health(), protocolVersion: 1 }));
  const registerSchema = object({ username: { ...string(32, 3), pattern: '^[A-Za-z0-9_]+$' }, nickname: string(24), password: string(128, 8) },
    ['username', 'nickname', 'password']);
  app.post<{ Body: { username: string; nickname: string; password: string } }>('/v1/auth/register', { schema: { body: registerSchema } },
    async request => ({ account: await auth.register(request.body.username, request.body.nickname.trim(), request.body.password) }));
  app.post<{ Body: { username: string; password: string } }>('/v1/auth/login', { schema: { body: object({ username: string(32, 3), password: string(128, 8) }, ['username', 'password']) } },
    async request => {
      const session = await auth.login(request.body.username, request.body.password); lobby.touch(session.account); return session;
    });
  app.post<{ Body: { refreshToken: string } }>('/v1/auth/refresh', { schema: { body: object({ refreshToken: string(256) }, ['refreshToken']) } },
    async request => {
      const session = await auth.refresh(request.body.refreshToken); lobby.touch(session.account); return session;
    });
  app.post('/v1/auth/logout', { preHandler: authorize }, async (request, reply) => {
    await auth.logout(bearer(request)!); lobby.offline(account(request)); return reply.code(204).send();
  });
  app.get('/v1/me', { preHandler: authorize }, async request => ({ account: account(request), ...lobby.current(account(request)) }));
  app.post('/v1/presence/heartbeat', { preHandler: authorize }, async () => ({ expiresIn: 15 }));
  app.get<{ Querystring: { offset?: number; limit?: number; search?: string } }>('/v1/online', { preHandler: authorize,
    schema: { querystring: object({ offset: { type: 'integer', minimum: 0, maximum: 100000 }, limit: { type: 'integer', minimum: 1, maximum: 100 }, search: string(24, 0) }, []) } },
    async request => lobby.online(request.query.offset ?? 0, request.query.limit ?? 25, request.query.search ?? ''));
  app.get('/v1/friends', { preHandler: authorize }, async request => {
    const data = await friends.list(account(request));
    return { friends: data.friends.map(friend => ({ ...friend, ...lobby.presenceOf(friend.accountId) })), incoming: data.incoming, outgoing: data.outgoing };
  });
  app.post<{ Body: { username: string } }>('/v1/friends/requests', { preHandler: authorize,
    schema: { body: object({ username: string(32, 3) }, ['username']) } },
    async request => friends.request(account(request), request.body.username));
  const relationParams = { params: object({ id: string(64) }, ['id']) };
  app.post<{ Params: { id: string } }>('/v1/friends/requests/:id/accept', { preHandler: authorize, schema: relationParams },
    async request => friends.accept(account(request), request.params.id));
  app.post<{ Params: { id: string } }>('/v1/friends/requests/:id/reject', { preHandler: authorize, schema: relationParams },
    async (request, reply) => { await friends.reject(account(request), request.params.id); return reply.code(204).send(); });
  app.delete<{ Params: { id: string } }>('/v1/friends/:id', { preHandler: authorize, schema: relationParams },
    async (request, reply) => { await friends.remove(account(request), request.params.id); return reply.code(204).send(); });
  app.get('/v1/rooms', { preHandler: authorize }, async () => ({ rooms: lobby.list() }));
  app.post<{ Body: { mode: Mode; name: string; allowSpectators?: boolean } }>('/v1/rooms', { preHandler: authorize,
    schema: { body: object({ mode: modeSchema, name: string(32), allowSpectators: { type: 'boolean' } }, ['mode', 'name']) } },
    async request => durable(lobby.create(account(request), request.body.mode, request.body.name.trim(), request.body.allowSpectators)));
  const roomParams = { params: object({ id: string(64) }, ['id']) };
  app.get('/v1/room-invites', { preHandler: authorize }, async request => ({ invites: await invites.list(account(request)) }));
  const inviteBody = { ...roomParams, body: object({ inviteeAccountId: string(64), team: { type: 'integer', minimum: 1, maximum: 10 } }, ['inviteeAccountId', 'team']) };
  app.post<{ Params: { id: string }; Body: { inviteeAccountId: string; team: number } }>('/v1/rooms/:id/invites', { preHandler: authorize,
    schema: inviteBody }, async request => {
      const room = lobby.assertCanInvite(account(request), request.params.id, request.body.team);
      return invites.create(account(request), room.id, room.generation, request.body.inviteeAccountId, request.body.team);
    });
  app.post<{ Params: { id: string } }>('/v1/room-invites/:id/accept', { preHandler: authorize, schema: relationParams },
    async request => durable(await invites.accept(account(request), request.params.id, (roomId, team) => {
      lobby.assertCanJoin(account(request), roomId, team);
      return lobby.join(account(request), roomId, team);
    })));
  app.post<{ Params: { id: string } }>('/v1/room-invites/:id/reject', { preHandler: authorize, schema: relationParams },
    async (request, reply) => { await invites.consume(account(request), request.params.id, false); return reply.code(204).send(); });
  app.get<{ Params: { id: string } }>('/v1/rooms/:id', { preHandler: authorize, schema: roomParams },
    async request => lobby.get(request.params.id));
  app.post<{ Params: { id: string }; Body: { team: number } }>('/v1/rooms/:id/join', { preHandler: authorize,
    schema: { ...roomParams, body: object({ team: { type: 'integer', minimum: 0, maximum: 10 } }, ['team']) } },
    async request => durable(lobby.join(account(request), request.params.id, request.body.team)));
  app.post<{ Params: { id: string }; Body: { ready: boolean; team?: number } }>('/v1/rooms/:id/ready', { preHandler: authorize,
    schema: { ...roomParams, body: object({ ready: { type: 'boolean' }, team: { type: 'integer', minimum: 0, maximum: 10 } }, ['ready']) } },
    async request => durable(lobby.ready(account(request), request.params.id, request.body.ready, request.body.team)));
  app.post<{ Params: { id: string } }>('/v1/rooms/:id/start', { preHandler: authorize, schema: roomParams },
    async request => durable(await lobby.start(account(request), request.params.id)));
  app.post<{ Params: { id: string } }>('/v1/rooms/:id/leave', { preHandler: authorize, schema: roomParams },
    async (request, reply) => { await lobby.leave(account(request), request.params.id); await lobby.flush(); return reply.code(204).send(); });
  app.post<{ Params: { id: string }; Body: { role: 'player' | 'watch' } }>('/v1/rooms/:id/ticket', { preHandler: authorize,
    schema: { ...roomParams, body: object({ role: { type: 'string', enum: ['player', 'watch'] } }, ['role']) } },
    async request => lobby.ticket(account(request), request.params.id, request.body.role));
  app.post<{ Body: { mode: Mode } }>('/v1/matches', { preHandler: authorize, schema: { body: object({ mode: modeSchema }, ['mode']) } },
    async request => durable(lobby.match(account(request), request.body.mode)));
  app.get<{ Params: { id: string } }>('/v1/matches/:id', { preHandler: authorize, schema: roomParams },
    async request => lobby.matchStatus(account(request), request.params.id));
  app.post<{ Params: { id: string } }>('/v1/matches/:id/cancel', { preHandler: authorize, schema: roomParams },
    async request => durable(lobby.cancel(account(request), request.params.id)));
  let timer: NodeJS.Timeout | undefined;
  if (config.maintenance !== false) timer = setInterval(() => { lobby.maintain().catch(error => app.log.error(error, 'Lobby maintenance failed')); }, 250);
  app.addHook('onClose', async () => { if (timer) clearInterval(timer); await lobby.flush(); await config.database.close(); });
  return { app, lobby, auth };
}
