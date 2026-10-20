import Fastify, { FastifyRequest } from 'fastify';
import { createHmac } from 'node:crypto';
import { Account, ApiError, AuthService } from './auth.js';
import type { Database } from './database.js';
import { Lobby, Mode, RoomHost, TEAM_COUNT } from './lobby.js';
import { FriendService } from './friends.js';
import { InviteService } from './invites.js';
import { PartyService, ensurePartySchema } from './parties.js';
import { HistoryService, ensureHistorySchema } from './player-history.js';
import { PlayerSocialService, ensurePlayerSocialSchema } from './player-social.js';
import { PlayerActivityService, ensurePlayerActivitySchema } from './player-activity.js';
import { HistoryRoomHost, RoomHistoryUnavailableError, type HistoryReader } from './history-room-host.js';
import { RankService } from './player-rank.js';
import { EconomyService } from './economy.js';
import type { SocialAccountView } from './player-social.js';
import { SporeService, ensureSporeSchema } from './spores.js';
import { ALL_SPORES } from './spore-library.js';
import type { SporeView } from './spore-library.js';
import { AVATAR_SKIN_IDS } from './avatar-catalog.js';
import { SpectatingService } from './spectating.js';
import { ROUND_NICKNAME_LIMIT } from './round-nickname.js';
import { GuestbookService, ensureGuestbookSchema } from './guestbook.js';

type Config = { database: Database; roomHost: RoomHost; ticketKey: string; publicRoomUrl: string; publicUdpUrl?: string; maintenance?: boolean; logger?: boolean };
const string = (maxLength: number, minLength = 1) => ({ type: 'string', minLength, maxLength });
const object = (properties: object, required: string[]) => ({ type: 'object', additionalProperties: false, properties, required });
const modeSchema = { type: 'string', enum: ['free', 'teams'] };
// Older party/invitation calls intentionally have no body. Validate the new
// optional body here so those callers keep working without a dummy JSON object.
const optionalNickname = (body: unknown): string | undefined => {
  if (body === undefined) return undefined;
  if (body === null || typeof body !== 'object' || Array.isArray(body) ||
      Object.keys(body).some(key => key !== 'nickname')) throw new ApiError(400, 'invalid_request');
  const value = (body as {nickname?: unknown}).nickname;
  if (value !== undefined && (typeof value !== 'string' || value.length < 1 || value.length > ROUND_NICKNAME_LIMIT))
    throw new ApiError(400, 'invalid_request');
  return value as string | undefined;
};

export async function createApp(config: Config) {
  const app = Fastify({ bodyLimit: 16 * 1024, logger: config.logger === false ? false : { redact: ['req.headers.authorization', 'password', 'refreshToken', 'ticket'] },
    requestTimeout: 10000 });
  await ensureGuestbookSchema(config.database);
  const guestbook=new GuestbookService(config.database);
  await ensurePartySchema(config.database);
  await ensurePlayerSocialSchema(config.database);
  await ensureHistorySchema(config.database);
  await ensurePlayerActivitySchema(config.database);
  await ensureSporeSchema(config.database);
  const spores = new SporeService(config.database);
  const economy = new EconomyService(config.database);
  await economy.initialize();
  await economy.rolloverAll();
  const ranks = new RankService(config.database);
  await ranks.backfillRecordedResults();
  const history = new HistoryService(config.database);
  const social = new PlayerSocialService(config.database);
  const activity = new PlayerActivityService(config.database);
  let lobby: Lobby;
  const readableHost = config.roomHost as RoomHost & Partial<HistoryReader>;
  const trackedHost = typeof readableHost.historyPage === 'function' && typeof readableHost.historySnapshot === 'function'
    ? new HistoryRoomHost(config.roomHost, history, id => {
      try { const room = lobby.get(id); return { source: room.matched === true ? 'matchmaking' : room.matched === false ? 'custom' : 'unknown', name: room.name }; }
      catch { return { source: 'unknown' }; }
    }, readableHost as RoomHost & HistoryReader) : null;
  const auth = new AuthService(config.database);
  lobby = new Lobby(trackedHost ?? config.roomHost, config.ticketKey, config.publicRoomUrl,
    Date.now, config.publicUdpUrl ?? '', config.database);
  await lobby.restore();
  await lobby.flush();
  const spectating = new SpectatingService(lobby,config.roomHost);
  const parties = new PartyService(config.database, lobby);
  const durable = async <T>(value: T) => { await lobby.flush(); return value; };
  const friends = new FriendService(config.database);
  const invites = new InviteService(config.database);
  const authenticated = new WeakMap<FastifyRequest, Account>();
  const rates = new Map<string, { count: number; expires: number }>();
  const bearer = (request: FastifyRequest) => request.headers.authorization?.match(/^Bearer ([A-Za-z0-9_-]{1,256})$/)?.[1];
  const recordActivity = async (request: FastifyRequest, actor: Account, force = false) => {
    // Cosmetic activity must not turn an otherwise valid match recovery into
    // a login failure. A failed write stays uncached and retries next request.
    try { await activity.touch(actor.id,force); }
    catch { request.log.warn('Player activity timestamp could not be saved'); }
  };
  const authorize = async (request: FastifyRequest) => {
    const account = await auth.authenticate(bearer(request)); authenticated.set(request, account); lobby.touch(account);
    await recordActivity(request,account);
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
  // Public transport discovery only. HTTP elapsed time is never a UDP RTT sample.
  app.get('/v1/network', async () => ({ udpEndpoint: config.publicUdpUrl ?? '', probeVersion: 1 }));
  app.get('/health', async (_request, reply) => {
    const persistence = lobby.persistenceStatus();
    return reply.code(persistence.ready ? 200 : 503).send({ status: persistence.ready ? 'ok' : 'degraded',
      roomHostReady: await config.roomHost.health(), protocolVersion: 1,
      playerHistorySyncReady: trackedHost ? trackedHost.reconciler.lastSyncError === null : null,
      lobbyPersistenceReady: persistence.ready, lobbyPersistenceDirtyCount: persistence.dirtyCount });
  });
  const registerSchema = object({ username: { ...string(32, 3), pattern: '^[A-Za-z0-9_]+$' }, nickname: string(24), password: string(128, 8) },
    ['username', 'nickname', 'password']);
  app.post<{ Body: { username: string; nickname: string; password: string } }>('/v1/auth/register', { schema: { body: registerSchema } },
    async request => ({ account: await auth.register(request.body.username, request.body.nickname.trim(), request.body.password) }));
  app.post<{ Body: { username: string; password: string } }>('/v1/auth/login', { schema: { body: object({ username: string(32, 3), password: string(128, 8) }, ['username', 'password']) } },
    async request => {
      const session = await auth.login(request.body.username, request.body.password); lobby.touch(session.account); await recordActivity(request,session.account); return {...session,account:{...session.account,avatarSkinId:await social.avatar(session.account.id)}};
    });
  app.post<{ Body: { refreshToken: string } }>('/v1/auth/refresh', { schema: { body: object({ refreshToken: string(256) }, ['refreshToken']) } },
    async request => {
      const session = await auth.refresh(request.body.refreshToken); lobby.touch(session.account); await recordActivity(request,session.account); return {...session,account:{...session.account,avatarSkinId:await social.avatar(session.account.id)}};
    });
  app.post('/v1/auth/logout', { preHandler: authorize }, async (request, reply) => {
    await auth.logout(bearer(request)!); lobby.offline(account(request)); await recordActivity(request,account(request),true); return reply.code(204).send();
  });
  app.get('/v1/me', { preHandler: authorize }, async request => {
    const actor = account(request), party = await parties.current(actor);
    return {account:{...actor,avatarSkinId:await social.avatar(actor.id)},...lobby.current(actor),party};
  });
  app.post('/v1/presence/heartbeat', { preHandler: authorize }, async () => ({ expiresIn: 15 }));
  app.get<{Querystring:{mode?:'all'|Mode;offset?:number;limit?:number}}>('/v1/spectating', {preHandler:authorize,
    schema:{querystring:object({mode:{type:'string',enum:['all','free','teams']},
      offset:{type:'integer',minimum:0,maximum:100000},limit:{type:'integer',minimum:1,maximum:8}},[])}},
    async (request,reply)=>{
      const data=await spectating.list(account(request).id,request.query.mode??'all',request.query.offset??0,request.query.limit??4);
      const players=await social.withAvatars(await Promise.all(data.players.map(async player=>
        ({...player,rankLabel:(await ranks.get(player.accountId)).label}))));
      return reply.header('Cache-Control','no-store').send({...data,players});
    });
  app.get<{Querystring:{offset?:number;limit?:number}}>('/v1/rankings', {preHandler:authorize,
    schema:{querystring:object({offset:{type:'integer',minimum:0,maximum:1000000},limit:{type:'integer',minimum:1,maximum:20}},[])}},
    async request => { const data=await ranks.leaderboard(request.query.offset ?? 0,request.query.limit ?? 20); return {...data,players:await social.withAvatars(data.players)}; });
  app.get<{ Querystring: { offset?: number; limit?: number; search?: string } }>('/v1/online', { preHandler: authorize,
    schema: { querystring: object({ offset: { type: 'integer', minimum: 0, maximum: 100000 }, limit: { type: 'integer', minimum: 1, maximum: 100 }, search: string(24, 0) }, []) } },
    async request => { const data=lobby.online(request.query.offset ?? 0, request.query.limit ?? 25, request.query.search ?? '');return {...data,players:await social.withAvatars(data.players)}; });
  app.get('/v1/friends', { preHandler: authorize }, async request => {
    const data = await friends.list(account(request));
    return { friends: await social.withAvatars(data.friends.map(friend => ({ ...friend, ...lobby.presenceOf(friend.accountId) }))), incoming: data.incoming, outgoing: data.outgoing };
  });
  app.post<{ Body: { username: string } }>('/v1/friends/requests', { preHandler: authorize,
    schema: { body: object({ username: string(32, 3) }, ['username']) } },
    async request => friends.request(account(request), request.body.username));
  const relationParams = { params: object({ id: string(64) }, ['id']) };
  const socialPlayer = async (value: SocialAccountView) => {
    const presence = lobby.presenceOf(value.accountId);
    return { ...value, ...presence, avatarSkinId:await social.avatar(value.accountId), followsYou: value.isFollowedBy, mutual: value.isMutual,
      isFriend: value.isMutual, isRecent: value.recentAt !== null, rankLabel: (await ranks.get(value.accountId)).label,
      canInvite: value.eligible && presence.status === 'lobby', invited: false };
  };
  const paginationSchema = { offset: { type: 'integer', minimum: 0, maximum: 10000 }, limit: { type: 'integer', minimum: 1, maximum: 50 } };
  app.get('/v1/social/overview', { preHandler: authorize }, async request => ({ ...await social.counts(account(request).id), rank: await ranks.get(account(request).id),wallet:await economy.wallet(account(request).id) }));
  app.get<{ Querystring: { followingOffset?: number; followersOffset?: number; limit?: number } }>('/v1/social/relations', { preHandler: authorize,
    schema: { querystring: object({ followingOffset: paginationSchema.offset, followersOffset: paginationSchema.offset, limit: paginationSchema.limit }, []) } },
    async request => {
      const limit = request.query.limit ?? 7;
      const following = await social.list(account(request), 'following', request.query.followingOffset ?? 0, limit);
      const followers = await social.list(account(request), 'followers', request.query.followersOffset ?? 0, limit);
      const asOf=Date.now(), players=await activity.withActivity([...following.accounts,...followers.accounts],asOf);
      return { asOf, following: await Promise.all(players.slice(0,following.accounts.length).map(socialPlayer)),
        followers: await Promise.all(players.slice(following.accounts.length).map(socialPlayer)),
        followingCount: following.total, followersCount: followers.total, unreadFollowers: followers.unreadFollowers,
        followingOffset: following.offset, followersOffset: followers.offset, limit };
    });
  app.get<{ Querystring: { query: string; offset?: number; limit?: number } }>('/v1/social/search', { preHandler: authorize,
    schema: { querystring: object({ query: string(80), ...paginationSchema }, ['query']) } },
    async request => { const data = await social.search(account(request), request.query.query, request.query.offset ?? 0, request.query.limit ?? 6);
      return { total: data.total, offset: data.offset, limit: data.limit, players: await Promise.all(data.accounts.map(socialPlayer)) }; });
  app.post<{ Body: { eventIds: string[] } }>('/v1/social/followers/read', { preHandler: authorize,
    schema: { body: object({ eventIds: { type: 'array', maxItems: 100, items: string(256) } }, ['eventIds']) } },
    async request => social.acknowledgeFollowers(account(request), request.body.eventIds));
  app.get<{ Querystring: { filter?: 'all'|'friends'|'recent'; offset?: number; limit?: number } }>('/v1/social/invite-candidates', { preHandler: authorize,
    schema: { querystring: object({ filter: { type: 'string', enum: ['all','friends','recent'] }, ...paginationSchema }, []) } },
    async request => { const data = await social.inviteCandidates(account(request), request.query.filter ?? 'all', request.query.offset ?? 0, request.query.limit ?? 7);
      return { total: data.total, offset: data.offset, limit: data.limit, players: await Promise.all(data.accounts.map(socialPlayer)) }; });
  app.get('/v1/party', { preHandler: authorize }, async request => ({ party: await parties.current(account(request)) }));
  app.post('/v1/party', { preHandler: authorize }, async request => parties.create(account(request), optionalNickname(request.body)));
  app.post('/v1/party/leave', { preHandler: authorize }, async request => ({ party: await parties.leave(account(request)) }));
  app.post<{Params:{id:string}}>('/v1/party/members/:id/kick', {preHandler:authorize,schema:relationParams},
    async request => parties.kick(account(request),request.params.id));
  app.post('/v1/party/match', { preHandler: authorize }, async request => durable(await parties.match(account(request), optionalNickname(request.body))));
  app.post<{Body:{nickname:string}}>('/v1/party/nickname', {preHandler:authorize,
    schema:{body:object({nickname:string(ROUND_NICKNAME_LIMIT)},['nickname'])}},async request => parties.nickname(account(request),request.body.nickname));
  app.post<{Body:{aiDifficulty:number;expectedVersion?:number}}>('/v1/party/ai-difficulty', {preHandler:authorize,
    schema:{body:object({aiDifficulty:{type:'integer',minimum:1,maximum:3},expectedVersion:{type:'integer',minimum:1,maximum:2147483647}},['aiDifficulty'])}},
    async () => { throw new ApiError(409,'ai_difficulty_automatic'); });
  app.post<{ Body: { inviteeAccountId: string } }>('/v1/party/invites', { preHandler: authorize,
    schema: { body: object({ inviteeAccountId: string(64) }, ['inviteeAccountId']) } },
    async request => parties.invite(account(request), request.body.inviteeAccountId));
  app.get<{Querystring:{direction?:'incoming'|'outgoing'}}>('/v1/party-invites', { preHandler: authorize,
    schema:{querystring:object({direction:{type:'string',enum:['incoming','outgoing']}},[])} },
    async request => ({ invites: await parties.invitations(account(request),request.query.direction ?? 'incoming') }));
  app.post<{ Params: { id: string } }>('/v1/party-invites/:id/accept', { preHandler: authorize, schema: relationParams },
    async request => parties.accept(account(request), request.params.id, optionalNickname(request.body)));
  app.post<{ Params: { id: string } }>('/v1/party-invites/:id/reject', { preHandler: authorize, schema: relationParams },
    async (request, reply) => { await parties.reject(account(request), request.params.id); return reply.code(204).send(); });
  const withKnown = <T extends Record<string, unknown>>(value: T) => ({ ...value,
    hasRank: value.rank != null, hasFinalMass: value.finalMass != null, hasEndedAt: value.endedAtUnixMs != null,
    hasBestCompletedRank: value.bestCompletedRank != null, hasLargestFinalMass: value.largestFinalMass != null,
    hasBodyIngestions: value.bodyIngestions != null, hasPlayerEliminations: value.playerEliminations != null, hasAliveSeconds: value.aliveSeconds != null });
  const profile = async (requester: Account, targetId: string) => {
    const data = await history.profile(requester, targetId);
    return { ...data, ...await social.counts(targetId, requester.id), game:lobby.gameActivity(requester,targetId), statistics: withKnown(data.statistics) };
  };
  const socialProfile = async (requester: Account, targetId: string) => {
    try { return await profile(requester, targetId); }
    catch (error) {
      if (!(error instanceof ApiError) || error.status !== 403 || error.code !== 'profile_forbidden') throw error;
      const target = (await config.database.query<Account>('SELECT id,username,nickname FROM accounts WHERE id=$1', [targetId])).rows[0];
      if (!target) throw new ApiError(404, 'account_not_found');
      return { accountId: target.id, username: target.username, nickname: target.nickname,
        ...await social.counts(targetId, requester.id), game:lobby.gameActivity(requester,targetId), rank: await ranks.get(targetId), isSummaryOnly: true, statistics: null };
    }
  };
  app.get<{ Params: { id: string } }>('/v1/social/players/:id/profile', { preHandler: authorize, schema: relationParams },
    async request => socialProfile(account(request), request.params.id));
  const messageParams={params:object({id:string(64),messageId:string(64)},['id','messageId'])};
  app.get<{Params:{id:string};Querystring:{offset?:number;limit?:number}}>('/v1/players/:id/messages',{
    preHandler:authorize,schema:{...relationParams,querystring:object({offset:{type:'integer',minimum:0,maximum:1000000},limit:{type:'integer',minimum:1,maximum:20}},[])}},
    request=>guestbook.list(account(request),request.params.id,request.query.offset??0,request.query.limit??6));
  app.post<{Params:{id:string};Body:{content:string}}>('/v1/players/:id/messages',{
    preHandler:authorize,schema:{...relationParams,body:object({content:string(240)},['content'])}},async request=>{
      await guestbook.post(account(request),request.params.id,request.body.content);return {ok:true};});
  app.post<{Params:{id:string;messageId:string};Body:{enabled:boolean}}>('/v1/players/:id/messages/:messageId/like',{
    preHandler:authorize,schema:{...messageParams,body:object({enabled:{type:'boolean'}},['enabled'])}},async request=>{
      await guestbook.like(account(request),request.params.id,request.params.messageId,request.body.enabled);return {ok:true};});
  app.delete<{Params:{id:string;messageId:string}}>('/v1/players/:id/messages/:messageId',{
    preHandler:authorize,schema:messageParams},async request=>{
      await guestbook.remove(account(request),request.params.id,request.params.messageId);return {ok:true};});
  app.get<{ Params: { id: string } }>('/v1/players/:id/profile', { preHandler: authorize, schema: relationParams },
    async request => profile(account(request), request.params.id));
  app.post<{ Params:{id:string};Body:{nickname?:string} }>('/v1/players/:id/join-game',{preHandler:authorize,
    schema:{...relationParams,body:object({nickname:string(ROUND_NICKNAME_LIMIT)},[])}},async request=>
      durable(await lobby.joinGame(account(request),request.params.id,request.body.nickname)));
  app.get<{ Params: { id: string }; Querystring: { offset?: number; limit?: number } }>('/v1/players/:id/history', { preHandler: authorize,
    schema: { ...relationParams, querystring: object({ offset: { type: 'integer', minimum: 0, maximum: 1000000 }, limit: { type: 'integer', minimum: 1, maximum: 100 } }, []) } },
    async request => { const data = await history.history(account(request), request.params.id, request.query.offset ?? 0, request.query.limit ?? 20);
      return { ...data, records: data.records.map(withKnown) }; });
  for (const action of ['follow', 'like'] as const) {
    app.post<{ Params: { id: string }; Body: { enabled: boolean } }>(`/v1/players/:id/${action}`, { preHandler: authorize,
      schema: { ...relationParams, body: object({ enabled: { type: 'boolean' } }, ['enabled']) } },
      async request => { await social[action](account(request), request.params.id, request.body.enabled); return socialProfile(account(request), request.params.id); });
  }
  app.post<{Body:{skinId:number}}>('/v1/me/avatar',{preHandler:authorize,
    schema:{body:object({skinId:{type:'integer',enum:AVATAR_SKIN_IDS}},['skinId'])}},
    async request=>{await social.setAvatar(account(request),request.body.skinId);return profile(account(request),account(request).id);});
  app.post<{ Body: { signature: string } }>('/v1/me/signature', { preHandler: authorize,
    schema: { body: object({ signature: string(80, 0) }, ['signature']) } },
    async request => { await social.setSignature(account(request), request.body.signature); return profile(account(request), account(request).id); });
  app.post<{ Params: { id: string } }>('/v1/friends/requests/:id/accept', { preHandler: authorize, schema: relationParams },
    async request => friends.accept(account(request), request.params.id));
  app.post<{ Params: { id: string } }>('/v1/friends/requests/:id/reject', { preHandler: authorize, schema: relationParams },
    async (request, reply) => { await friends.reject(account(request), request.params.id); return reply.code(204).send(); });
  app.delete<{ Params: { id: string } }>('/v1/friends/:id', { preHandler: authorize, schema: relationParams },
    async (request, reply) => { await friends.remove(account(request), request.params.id); return reply.code(204).send(); });
  app.get('/v1/rooms', { preHandler: authorize }, async () => ({ rooms: lobby.list() }));
  app.post<{ Body: { mode: Mode; name: string; allowSpectators?: boolean; nickname?:string } }>('/v1/rooms', { preHandler: authorize,
    schema: { body: object({ mode: modeSchema, name: string(32), allowSpectators: { type: 'boolean' },nickname:string(ROUND_NICKNAME_LIMIT) }, ['mode', 'name']) } },
    async request => durable(lobby.create(account(request), request.body.mode, request.body.name.trim(), request.body.allowSpectators,request.body.nickname)));
  const roomParams = { params: object({ id: string(64) }, ['id']) };
  app.get<{ Params: { id: string }; Querystring: { generation: number; requestId: string } }>('/v1/rooms/:id/final', { preHandler: authorize,
    schema: { ...roomParams, querystring: object({ generation: { type: 'integer', minimum: 1, maximum: 4294967295 }, requestId: string(128) }, ['generation','requestId']) } },
    async request => {
      const self=account(request), {id}=request.params, {generation,requestId}=request.query;
      // Validate the immutable room permission before any authority read or
      // shared operation. A guessed identity must never trigger host I/O.
      let data=await history.leaderboard(self,id,generation,requestId);
      if(trackedHost) {
        try { await trackedHost.reconciler.syncRoom(id,generation,requestId); }
        catch(error) {
          if(!(error instanceof RoomHistoryUnavailableError)) throw error;
          data=await history.leaderboard(self,id,generation,requestId);
          if(data.state!=='ready') throw error;
          request.log.warn({roomId:id,generation},'Final board served from durable history while authority is unavailable');
        }
        // Await includes all personal records and rank awards, rather than
        // returning in the interval after the board alone was committed.
        data=await history.leaderboard(self,id,generation,requestId);
      }
      const ids=data.board?.rows.flatMap(row=>row.accountId?[row.accountId]:[])??[];
      const following=new Set(ids.length ? (await config.database.query<{target_id:string}>(
        `SELECT target_id FROM player_social_edges WHERE actor_id=$1 AND kind='follow' AND target_id=ANY($2)`,[self.id,ids])).rows.map(row=>row.target_id) : []);
      return { ...data, rank: await ranks.get(self.id),
        rankChange: data.state==='ready' ? await ranks.matchChange(self.id,id,generation,requestId) : null,
        currencyReward:data.state==='ready'?await economy.matchReward(self.id,id,generation,requestId):null,
        board: data.board ? { ...data.board, hasEndedAt: data.board.endedAtUnixMs !== null,
        rows: data.board.rows.map(row=>({...withKnown(row),isFollowing:row.accountId!==null&&following.has(row.accountId)})) } : null }; });
  app.get<{ Params: { id: string } }>('/v1/rooms/:id/social', { preHandler: authorize, schema: roomParams }, async request => {
    const room = lobby.get(request.params.id), self = account(request);
    if (!room.allowSpectators && !room.members.some(member => member.accountId === self.id)) throw new ApiError(403, 'room_social_forbidden');
    const ids = room.members.map(member => member.accountId).filter(id => id !== self.id);
    const rows = ids.length ? await config.database.query<{ account_id: string }>(`SELECT a.target_id AS account_id
      FROM player_social_edges a JOIN player_social_edges b ON b.actor_id=a.target_id AND b.target_id=a.actor_id AND b.kind='follow'
      WHERE a.actor_id=$1 AND a.kind='follow' AND a.target_id=ANY($2)`, [self.id, ids]) : { rows: [] };
    const mutual = new Set(rows.rows.map(row => row.account_id));
    const loadouts=await spores.loadouts(room.members.map(member=>member.accountId));
    let friendLocationGrant: string | undefined;
    if (room.mode === 'free' && room.state === 'running' && room.members.some(member => member.accountId === self.id)) {
      const issuedAt = Date.now();
      const payload = Buffer.from(JSON.stringify({scope:'friend_locations',roomId:room.id,roomGeneration:room.generation,
        requestId:room.requestId,accountId:self.id,issuedAt,expiresAt:Math.floor(issuedAt/1000)+30,
        accounts:[...mutual].sort()})).toString('base64url');
      friendLocationGrant = payload+'.'+createHmac('sha256',config.ticketKey).update(payload).digest('base64url');
    }
    return { roomGeneration: room.generation, friendLocationGrant, mutualSlots: room.members.filter(member => mutual.has(member.accountId)).map(member => member.playerSlot),
      sporeSlots:room.members.map(member=>({slot:member.playerSlot,id:loadouts.get(member.accountId)??0})) };
  });
  app.get('/v1/wallet',{preHandler:authorize},request=>economy.wallet(account(request).id));
  app.post<{Params:{id:string}}>('/v1/wallet/season-rewards/:id/ack',{preHandler:authorize},
    request=>economy.acknowledge(account(request).id,request.params.id));
  app.post<{Body:{id:number}}>('/v1/spores/purchase',{preHandler:authorize},request=>{
    if(!request.body||typeof request.body!=='object'||Array.isArray(request.body)||Object.keys(request.body).some(k=>k!=='id'))
      throw new ApiError(400,'invalid_request');
    return spores.purchase(account(request).id,request.body.id);
  });
  app.get<{Querystring:Partial<SporeView>}>('/v1/spores', { preHandler: authorize,
    schema:{querystring:object({offset:{type:'integer',minimum:0,maximum:100000},limit:{type:'integer',minimum:1,maximum:48},
      filter:{type:'string',enum:['shop','owned','locked','achievements']},query:{type:'string',maxLength:64},category:{type:'string'},sort:{type:'string'}},[])} },
    request => Object.keys(request.query).length?spores.page(account(request).id,request.query):spores.collection(account(request).id));
  app.post<{Body:{id:number}}>('/v1/spores/redeem',{preHandler:authorize},request=>{
    if(!request.body||typeof request.body!=='object'||Array.isArray(request.body)||Object.keys(request.body).some(k=>k!=='id'))throw new ApiError(400,'invalid_request');
    return spores.redeem(account(request).id,request.body.id);
  });
  app.post<{Body:{id:number}}>('/v1/spores/equip', {preHandler:authorize,
    schema:{body:object({id:{type:'integer',minimum:0,maximum:ALL_SPORES.length-1}},['id'])}},
    request=>spores.equip(account(request).id,request.body.id));
  app.get('/v1/room-invites', { preHandler: authorize }, async request => ({ invites: await invites.list(account(request)) }));
  const inviteBody = { ...roomParams, body: object({ inviteeAccountId: string(64), team: { type: 'integer', minimum: 1, maximum: TEAM_COUNT } }, ['inviteeAccountId', 'team']) };
  app.post<{ Params: { id: string }; Body: { inviteeAccountId: string; team: number } }>('/v1/rooms/:id/invites', { preHandler: authorize,
    schema: inviteBody }, async request => {
      const room = lobby.assertCanInvite(account(request), request.params.id, request.body.team);
      return invites.create(account(request), room.id, room.generation, request.body.inviteeAccountId, request.body.team);
    });
  app.post<{ Params: { id: string } }>('/v1/room-invites/:id/accept', { preHandler: authorize, schema: relationParams },
    async request => { const nickname=optionalNickname(request.body); return durable(await invites.accept(account(request), request.params.id, (roomId, team) => {
      lobby.assertCanJoin(account(request), roomId, team);
      return lobby.join(account(request), roomId, team,nickname);
    })); });
  app.post<{ Params: { id: string } }>('/v1/room-invites/:id/reject', { preHandler: authorize, schema: relationParams },
    async (request, reply) => { await invites.consume(account(request), request.params.id, false); return reply.code(204).send(); });
  app.get<{ Params: { id: string } }>('/v1/rooms/:id', { preHandler: authorize, schema: roomParams },
    async request => lobby.get(request.params.id));
  app.post<{ Params: { id: string }; Body: { team: number; nickname?:string } }>('/v1/rooms/:id/join', { preHandler: authorize,
    schema: { ...roomParams, body: object({ team: { type: 'integer', minimum: 0, maximum: TEAM_COUNT },nickname:string(ROUND_NICKNAME_LIMIT) }, ['team']) } },
    async request => durable(lobby.join(account(request), request.params.id, request.body.team,request.body.nickname)));
  app.post<{ Params: { id: string }; Body: { ready: boolean; team?: number } }>('/v1/rooms/:id/ready', { preHandler: authorize,
    schema: { ...roomParams, body: object({ ready: { type: 'boolean' }, team: { type: 'integer', minimum: 0, maximum: TEAM_COUNT } }, ['ready']) } },
    async request => durable(lobby.ready(account(request), request.params.id, request.body.ready, request.body.team)));
  app.post<{ Params: { id: string } }>('/v1/rooms/:id/start', { preHandler: authorize, schema: roomParams },
    async request => durable(await lobby.start(account(request), request.params.id)));
  app.post<{ Params: { id: string } }>('/v1/rooms/:id/leave', { preHandler: authorize, schema: roomParams },
    async (request, reply) => { await lobby.leave(account(request), request.params.id); await lobby.flush(); return reply.code(204).send(); });
  app.post<{ Params: { id: string }; Body: { role: 'player' | 'watch'; targetAccountId?:string } }>('/v1/rooms/:id/ticket', { preHandler: authorize,
    schema: { ...roomParams, body: object({ role: { type: 'string', enum: ['player', 'watch'] },targetAccountId:string(128) }, ['role']) } },
    async request => lobby.ticket(account(request), request.params.id, request.body.role,request.body.targetAccountId));
  app.post<{ Body: { mode: Mode; nickname?:string } }>('/v1/matches', { preHandler: authorize, schema: { body: object({ mode: modeSchema,nickname:string(ROUND_NICKNAME_LIMIT) }, ['mode']) } },
    async request => durable(request.body.mode === 'teams' ? await parties.match(account(request),request.body.nickname) : lobby.match(account(request), request.body.mode,request.body.nickname)));
  app.get<{ Params: { id: string } }>('/v1/matches/:id', { preHandler: authorize, schema: roomParams },
    async request => lobby.matchStatus(account(request), request.params.id));
  app.post<{ Params: { id: string } }>('/v1/matches/:id/cancel', { preHandler: authorize, schema: roomParams },
    async request => durable(lobby.cancel(account(request), request.params.id)));
  let seasonSync:Promise<unknown>|undefined;
  const rollSeasons=()=>{if(!seasonSync)seasonSync=economy.rolloverAll().catch(error=>app.log.error(error,'Season settlement failed'))
    .finally(()=>{seasonSync=undefined;});};
  const seasonTimer=config.maintenance!==false?setInterval(rollSeasons,10000):undefined;
  let historyTimer: NodeJS.Timeout | undefined;
  let historySync: Promise<unknown> | undefined;
  const syncHistory = () => {
    if (!trackedHost || historySync) return;
    historySync = trackedHost.reconciler.pollPage().catch(error => app.log.error(error, 'Player history reconciliation failed'))
      .finally(() => { historySync = undefined; });
  };
  if (config.maintenance !== false && trackedHost) { syncHistory(); historyTimer = setInterval(syncHistory, 5000); }
  let timer: NodeJS.Timeout | undefined;
  if (config.maintenance !== false) timer = setInterval(() => { lobby.maintain().catch(error => app.log.error(error, 'Lobby maintenance failed')); }, 250);
  app.addHook('onClose', async () => {
    if (timer) clearInterval(timer);
    if (historyTimer) clearInterval(historyTimer);
    if(seasonTimer)clearInterval(seasonTimer);
    await seasonSync;
    try { await historySync; await lobby.flush(); }
    finally { await config.database.close(); }
  });
  return { app, lobby, auth, parties, history, social };
}
