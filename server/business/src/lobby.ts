import { createHmac, randomUUID, randomBytes } from 'node:crypto';
import { Account, ApiError } from './auth.js';
import type { Database } from './database.js';
import { ensurePartySchema } from './parties.js';
import { completionFromHistory, type RoomCompletion } from './room-completion.js';
import { persistedRoundNickname, roundNickname } from './round-nickname.js';
import { aiDifficulty, teamAiDifficulty, type AiDifficulty } from './ai-difficulty.js';

export type Mode = 'free' | 'teams';
export const FREE_PLAYER_CAPACITY = 50;
export const MATCH_DURATION_SECONDS = 12 * 60;
export const TEAM_COUNT = 8;
export const TEAM_MEMBER_CAPACITY = 5;
export const TEAM_PLAYER_CAPACITY = TEAM_COUNT * TEAM_MEMBER_CAPACITY;
const playerCapacity = (mode: Mode) => mode === 'teams' ? TEAM_PLAYER_CAPACITY : FREE_PLAYER_CAPACITY;
type Member = { account: Account; roundNickname: string; team: number; ready: boolean; slot: number; admissionEpoch?: number };
type MatchMember = Account & {roundNickname?: string};
type RoomSpecification = { requestId: string; roomId: string; roomGeneration: number; mode: Mode; players: number;
  foodCount: number; playerStartMass: number; members: { accountId: string; playerSlot: number; nickname: string }[];
  allowSpectators: boolean; durationSeconds?: number; aiDifficulty?: AiDifficulty;
  interactionSchedule?: number; decayPolicy?: number; virusCapacityPolicy?: number };
type Room = { id: string; generation: number; version: number; name: string; mode: Mode; hostId: string;
  state: 'waiting' | 'starting' | 'running' | 'finished' | 'closed'; members: Map<string, Member>;
  allowSpectators: boolean; requestId: string; createdAt: number; expiresAt: number; provisionSpec?: RoomSpecification;
  creationPermit?: CreationPermit; matched?: boolean; aiDifficulty?: AiDifficulty };
export type CreationPermit = { bootEpoch: string; nonce: string };
export type MatchAttempt = { id: string; accountId: string; mode: Mode; state: 'queued' | 'assigning' | 'assigned' | 'cancelled' | 'expired';
  version: number; roomId?: string; createdAt: number; partyId?: string; members?: MatchMember[]; aiDifficulty?: AiDifficulty };
export const MatchSearchRules = Object.freeze({ minimumSeconds: 10, aiFallbackSeconds: 20, attemptTimeoutSeconds: 120 });
export type MatchSearchPolicy = Readonly<{ minimumSeconds: number; aiFallbackSeconds: number; attemptTimeoutSeconds: number }>;
export type MatchProgress = MatchAttempt & { createdAtUnixMs: number; elapsedSeconds: number; queuedPlayers: number;
  targetPlayers: number; matchedPlayers: number; hasPopulation: true; memberAccountIds: string[] };
type Presence = { account: Account; expiresAt: number; status: string; roomId?: string };
type RoomRow = { id: string; generation: string | number; version: string | number; name: string; mode: Mode; host_id: string;
  state: Room['state']; allow_spectators: boolean; request_id: string; created_at: string | number; expires_at: string | number;
  provision_spec: string | null; creation_permit: string | null; matched?: boolean | null; ai_difficulty?: number };
type MemberRow = { room_id: string; account_id: string; team: number; ready: boolean; player_slot: number; round_nickname?: string|null };
type AttemptRow = { id: string; account_id: string; mode: Mode; state: MatchAttempt['state']; version: string | number;
  room_id: string | null; created_at: string | number; party_id?: string | null; group_members?: string | null; ai_difficulty?: number };
type PersistenceSlot = { revision: number; persistedRevision: number; attemptedRevision: number;
  attempts: number; failed: boolean; write: () => Promise<void> };
export type LatePlayer = { accountId: string; playerSlot: number; nickname: string; joinedTick: number; admissionEpoch?: number };
export type RoomParticipants = { roomId: string; roomGeneration: number; requestId: string; phase: string;
  currentMembers: RoomSpecification['members']; latePlayers: LatePlayer[]; retiredAccounts: string[]; aiSeats: number };
export type RoomSpectatingSnapshot = { roomId:string;roomGeneration:number;requestId:string;mode:Mode;
  players:{accountId:string;playerSlot:number;nickname:string;spectatorCount:number}[] };
type JoinIntent = { account: Account; roomId: string; nickname: string; targetId: string };
export interface RoomHost {
  spectating?(): Promise<RoomSpectatingSnapshot[]>;
  participants?(roomId: string, generation: number): Promise<RoomParticipants>;
  joinLate?(roomId: string, generation: number, accountId: string, nickname: string, targetAccountId: string): Promise<LatePlayer>;
  completion?(roomId: string, generation: number, requestId: string): Promise<RoomCompletion>;
  prepare(specification: object): Promise<CreationPermit>;
  provision(specification: object, permit: CreationPermit): Promise<void>;
  reconcileOrFence(roomId: string, generation: number, requestId: string, specification?: object): Promise<'existing' | 'fenced'>;
  remove(roomId: string, generation: number): Promise<void>;
  retire(roomId: string, accountId: string): Promise<void>;
  health(): Promise<boolean>;
  exists(roomId: string, generation: number, requestId: string, specification?: object): Promise<boolean>;
}

function equalValue(first: unknown, second: unknown): boolean {
  if (Array.isArray(first)) return Array.isArray(second) && first.length === second.length &&
    first.every((value, index) => equalValue(value, second[index]));
  if (first !== null && typeof first === 'object') {
    if (second === null || typeof second !== 'object' || Array.isArray(second)) return false;
    const expected = first as Record<string, unknown>, current = second as Record<string, unknown>;
    return Object.keys(expected).length === Object.keys(current).length &&
      Object.keys(expected).every(key => equalValue(expected[key], current[key]));
  }
  return first === second;
}

export class HttpRoomHost implements RoomHost {
  constructor(private url: string, private key: string) {}
  async spectating(): Promise<RoomSpectatingSnapshot[]> {
    const reply=await fetch(`${this.url}/internal/spectating`, {
      headers:{'x-ball-internal-key':this.key},signal:AbortSignal.timeout(5000)});
    if(!reply.ok)throw new ApiError(503,'spectating_unavailable');
    return await reply.json() as RoomSpectatingSnapshot[];
  }
  async participants(roomId: string, generation: number): Promise<RoomParticipants> {
    const reply = await fetch(`${this.url}/internal/rooms/${encodeURIComponent(roomId)}/${generation}/participants`, {
      headers: { 'x-ball-internal-key': this.key }, signal: AbortSignal.timeout(5000) });
    if (!reply.ok) throw new ApiError(reply.status === 404 ? 409 : 503, reply.status === 404 ? 'room_not_running' : 'room_host_unavailable');
    return await reply.json() as RoomParticipants;
  }
  async joinLate(roomId: string, generation: number, accountId: string, nickname: string, targetAccountId: string): Promise<LatePlayer> {
    const reply = await fetch(`${this.url}/internal/rooms/${encodeURIComponent(roomId)}/${generation}/participants`, {
      method: 'POST', headers: { 'content-type': 'application/json', 'x-ball-internal-key': this.key },
      body: JSON.stringify({ accountId, nickname, targetAccountId }), signal: AbortSignal.timeout(8000) });
    if (!reply.ok) {
      const error = await reply.json().catch(() => ({})) as { code?: string };
      const allowed = ['room_full','room_not_running','team_match_join_not_allowed','room_membership_retired','match_target_unavailable','room_participant_limit'];
      throw new ApiError(reply.status === 404 || reply.status === 409 ? 409 : 503,
        reply.status === 404 ? 'room_not_running' : allowed.includes(error.code ?? '') ? error.code! : 'room_host_unavailable');
    }
    return await reply.json() as LatePlayer;
  }
  async historyPage(offset: number, limit: number): Promise<import('./history-room-host.js').HostHistoryPage> {
    const reply = await fetch(`${this.url}/internal/room-history?offset=${offset}&limit=${limit}`, {
      headers: { 'x-ball-internal-key': this.key }, signal: AbortSignal.timeout(5000) });
    if (!reply.ok) throw new ApiError(503, 'room_history_unavailable');
    return await reply.json() as import('./history-room-host.js').HostHistoryPage;
  }
  async historySnapshot(roomId: string, generation: number, requestId: string): Promise<import('./history-room-host.js').HostHistorySnapshot | null> {
    const reply = await fetch(`${this.url}/internal/room-history/${encodeURIComponent(roomId)}/${generation}?requestId=${encodeURIComponent(requestId)}`, {
      headers: { 'x-ball-internal-key': this.key }, signal: AbortSignal.timeout(5000) });
    if (reply.status === 404) return null;
    if (!reply.ok) throw new ApiError(503, 'room_history_unavailable');
    return await reply.json() as import('./history-room-host.js').HostHistorySnapshot;
  }
  async completion(roomId: string, generation: number, requestId: string): Promise<RoomCompletion> {
    return completionFromHistory(await this.historySnapshot(roomId,generation,requestId),roomId,generation,requestId);
  }
  async prepare(specification: object): Promise<CreationPermit> {
    const reply = await fetch(`${this.url}/internal/rooms/prepare`, { method: 'POST', headers: { 'content-type': 'application/json',
      'x-ball-internal-key': this.key }, body: JSON.stringify(specification), signal: AbortSignal.timeout(5000) });
    if (!reply.ok) throw new ApiError(reply.status === 409 ? 409 : 503, reply.status === 409 ? 'room_conflict' : 'room_host_unavailable');
    const result = await reply.json() as { permit?: CreationPermit };
    if (!result.permit || typeof result.permit.bootEpoch !== 'string' || typeof result.permit.nonce !== 'string' ||
        !/^\d{1,20}$/.test(result.permit.bootEpoch) || !/^\d{1,20}$/.test(result.permit.nonce))
      throw new ApiError(503, 'room_host_unavailable');
    return result.permit;
  }
  async provision(specification: object, permit: CreationPermit) {
    const reply = await fetch(`${this.url}/internal/rooms`, { method: 'POST', headers: { 'content-type': 'application/json',
      'x-ball-internal-key': this.key }, body: JSON.stringify({ spec: specification, permit }), signal: AbortSignal.timeout(5000) });
    if (!reply.ok) throw new ApiError(reply.status === 409 ? 409 : 503,
      reply.status === 409 ? 'room_conflict' : 'room_host_unavailable');
  }
  async reconcileOrFence(roomId: string, generation: number, requestId: string, specification?: object): Promise<'existing' | 'fenced'> {
    const reply = await fetch(`${this.url}/internal/rooms/reconcile-or-fence`, { method: 'POST', headers: { 'content-type': 'application/json',
      'x-ball-internal-key': this.key }, body: JSON.stringify({ roomId, roomGeneration: generation, requestId, spec: specification }),
      signal: AbortSignal.timeout(5000) });
    if (!reply.ok) throw new ApiError(reply.status === 409 ? 409 : 503, reply.status === 409 ? 'room_conflict' : 'room_host_unavailable');
    const result = await reply.json() as { outcome?: string };
    if (result.outcome !== 'existing' && result.outcome !== 'fenced') throw new ApiError(503, 'room_host_unavailable');
    return result.outcome;
  }
  async exists(roomId: string, generation: number, requestId: string, specification?: object) {
    const reply = await fetch(`${this.url}/internal/rooms`, { headers: { 'x-ball-internal-key': this.key },
      signal: AbortSignal.timeout(5000) });
    if (!reply.ok) throw new ApiError(503, 'room_host_unavailable');
    const rooms = await reply.json() as { roomId: string; roomGeneration: number; requestId: string; spec: Record<string, unknown>; faulted?:boolean }[];
    const room = rooms.find(room => room.roomId === roomId && room.roomGeneration === generation && room.requestId === requestId);
    if (!room) return false;
    if (room.faulted) throw new ApiError(503, 'room_host_unavailable');
    if (specification) {
      // C# supplies default fields (for example Seed) that older Node specs
      // omit. Compare every persisted field, including the complete roster.
      const expected = specification as Record<string, unknown>;
      if (!room.spec || !Object.keys(expected).every(key => equalValue(expected[key], room.spec[key])))
        throw new ApiError(409, 'room_conflict');
    }
    return true;
  }
  async remove(roomId: string, generation: number) {
    const reply = await fetch(`${this.url}/internal/rooms/${encodeURIComponent(roomId)}/${generation}`, { method: 'DELETE',
      headers: { 'x-ball-internal-key': this.key }, signal: AbortSignal.timeout(5000) });
    if (!reply.ok && reply.status !== 404) throw new ApiError(503, 'room_host_unavailable');
  }
  async health() {
    try { return (await fetch(`${this.url}/health`, { signal: AbortSignal.timeout(2000) })).ok; }
    catch { return false; }
  }
  async retire(roomId: string, accountId: string) {
    const reply = await fetch(`${this.url}/internal/rooms/${encodeURIComponent(roomId)}/retire`, { method: 'POST',
      headers: { 'content-type': 'application/json', 'x-ball-internal-key': this.key }, body: JSON.stringify({ accountId }),
      signal: AbortSignal.timeout(5000) });
    if (!reply.ok) throw new ApiError(503, 'room_host_unavailable');
  }
}

export class Lobby {
  private rooms = new Map<string, Room>();
  private membership = new Map<string, string>();
  private attempts = new Map<string, MatchAttempt>();
  private currentAttempt = new Map<string, string>();
  private latestAttemptCreatedAt = new Map<string, number>();
  private presence = new Map<string, Presence>();
  private presenceVersion = 0;
  private maintenanceRunning = false;
  private completionChecks = new Map<string, number>();
  private restored = false;
  private persistenceRevision = 0;
  private pendingPersistence = new Map<string, PersistenceSlot>();
  private persistencePass?: Promise<void>;
  private startsInFlight = new Map<string, Promise<void>>();
  private roomMutations = new Map<string, Promise<unknown>>();
  private joinIntents = new Map<string, JoinIntent>();
  private joining = new Map<string, Promise<ReturnType<Lobby['get']>>>();
  private partyReservations = new Set<string>();
  private schemaReady?: Promise<void>;
  constructor(private host: RoomHost, private ticketKey: string, private publicRoomUrl: string,
    private now: () => number = Date.now, private publicUdpUrl = '', private database?: Database,
    private searchRules: MatchSearchPolicy = MatchSearchRules) {
    const {minimumSeconds:min, aiFallbackSeconds:fallback, attemptTimeoutSeconds:timeout}=searchRules;
    if (![min,fallback,timeout].every(Number.isFinite) || min<0 || fallback<min || timeout<=fallback)
      throw new Error('invalid_match_search_policy');
  }

  async restore() {
    if (this.restored || !this.database) { this.restored = true; return; }
    await this.ensureSchema();
    const rooms = await this.database.query<RoomRow>(`SELECT id,generation,version,name,mode,host_id,state,
      allow_spectators,request_id,created_at,expires_at,provision_spec,creation_permit,matched,ai_difficulty FROM lobby_rooms WHERE state IN ('waiting','starting','running')
      ORDER BY created_at ASC`);
    const members = await this.database.query<MemberRow>(
      'SELECT room_id,account_id,team,ready,player_slot,round_nickname FROM lobby_members ORDER BY room_id,player_slot');
    // Match the maintenance retention window before loading historical status.
    // Only one terminal watermark per account is needed to veto an older queue;
    // do not load every cancelled request or its account on each restart.
    await this.database.query(`DELETE FROM match_attempts WHERE created_at<$1
      AND state IN ('queued','assigned','cancelled','expired')`, [this.now() - 3600000]);
    const attempts = await this.database.query<AttemptRow>(
      `SELECT id,account_id,mode,state,version,room_id,created_at,party_id,group_members,ai_difficulty FROM match_attempts
       WHERE state IN ('queued','assigning','assigned')
       UNION ALL
       SELECT id,account_id,mode,state,version,room_id,created_at,party_id,group_members,ai_difficulty FROM match_attempts WHERE id IN
         (SELECT id FROM (SELECT DISTINCT ON (participant_id) a.id,a.created_at,participant_id
          FROM match_attempts a CROSS JOIN LATERAL
            (SELECT a.account_id AS participant_id UNION
             SELECT value->>'id' AS participant_id FROM jsonb_array_elements(COALESCE(a.group_members,'[]')::jsonb)) participants
          WHERE a.state IN ('cancelled','expired') ORDER BY participant_id,a.created_at DESC) latest_terminal)
       ORDER BY created_at ASC`);
    const latestAttempts = new Map<string, AttemptRow>();
    const ambiguousAttempts = new Set<string>();
    for (const row of attempts.rows) {
      for (const id of this.rowAccountIds(row)) {
      const previous = latestAttempts.get(id), created = Number(row.created_at);
      this.latestAttemptCreatedAt.set(id, Math.max(created, this.latestAttemptCreatedAt.get(id) ?? -1));
      // Legacy equal-millisecond records have no explicit generation. Prefer a
      // terminal cancellation. Multiple equally recent active requests have no
      // recoverable order, so expire them instead of choosing by UUID/row order.
      if (!previous || created > Number(previous.created_at)) {
        latestAttempts.set(id, row); ambiguousAttempts.delete(id);
      } else if (created === Number(previous.created_at)) {
        if (['cancelled', 'expired'].includes(row.state)) latestAttempts.set(id, row);
        else if (!['cancelled', 'expired'].includes(previous.state)) ambiguousAttempts.add(id);
      }
      }
    }
    const accountIds = [...new Set([...rooms.rows.map(row => row.host_id), ...members.rows.map(row => row.account_id),
      ...attempts.rows.filter(row => row.state !== 'cancelled' && row.state !== 'expired').flatMap(row => this.rowAccountIds(row))])];
    const accounts = accountIds.length ? await this.database.query<Account>(
      'SELECT id,username,nickname FROM accounts WHERE id = ANY($1)', [accountIds]) : { rows: [] as Account[] };
    const byAccount = new Map(accounts.rows.map(account => [account.id, account]));
    const memberRows = new Map<string, MemberRow[]>();
    const missingStarts = new Set<string>();
    for (const member of members.rows) {
      const list = memberRows.get(member.room_id) ?? [];
      list.push(member); memberRows.set(member.room_id, list);
    }
    for (const row of rooms.rows) {
      const host = byAccount.get(row.host_id), rows = memberRows.get(row.id) ?? [];
      if (!host || !rows.length) { this.scheduleRoomDelete(row.id); continue; }
      const room: Room = { id: row.id, generation: Number(row.generation), version: Number(row.version), name: row.name,
        mode: row.mode, hostId: row.host_id, state: row.state,
        members: new Map(), allowSpectators: row.allow_spectators, requestId: row.request_id,
        createdAt: Number(row.created_at), expiresAt: Number(row.expires_at),
        provisionSpec: row.provision_spec ? JSON.parse(row.provision_spec) as RoomSpecification : undefined,
        creationPermit: row.creation_permit ? JSON.parse(row.creation_permit) as CreationPermit : undefined,
        matched: row.matched ?? undefined, aiDifficulty: aiDifficulty(row.ai_difficulty) };
      for (const member of rows) {
        const account = byAccount.get(member.account_id);
        if (!account) continue;
        const fixedLabel = room.provisionSpec?.members.find(value => value.accountId === account.id)?.nickname;
        room.members.set(account.id, { account: {...account}, roundNickname: fixedLabel ?? persistedRoundNickname(member.round_nickname ?? undefined, account.nickname),
          team: member.team, ready: member.ready, slot: member.player_slot });
        if (!this.membership.has(account.id)) this.membership.set(account.id, room.id);
      }
      if (!room.members.size) { this.scheduleRoomDelete(room.id); continue; }
      this.rooms.set(room.id, room);
      if (room.state === 'running' || room.state === 'starting') {
        if (room.provisionSpec && (room.provisionSpec.roomId !== room.id || room.provisionSpec.roomGeneration !== room.generation ||
          room.provisionSpec.requestId !== room.requestId)) throw new ApiError(409, 'room_conflict');
        // Starting recovery either finds the same authority or atomically
        // revokes its positive creation grants. It never sends a creating POST.
        const starting = room.state === 'starting';
        const exists = starting && room.provisionSpec
          ? await this.host.reconcileOrFence(room.id, room.generation, room.requestId, room.provisionSpec) === 'existing'
          : await this.host.exists(room.id, room.generation, room.requestId, room.provisionSpec);
        if (starting) {
          // Provision may have succeeded before the business process died.
          // Its durable roster is still authoritative; never relabel an
          // existing simulation as an editable waiting room or provision it again.
          room.state = exists ? 'running' : 'waiting'; room.version++;
          room.expiresAt = exists ? room.expiresAt || this.now() + (room.provisionSpec?.durationSeconds ?? 900)*1000 : 0;
          if (!exists) {
            if (!room.provisionSpec) await this.host.reconcileOrFence(room.id, room.generation, room.requestId);
            room.provisionSpec = undefined; room.creationPermit = undefined; missingStarts.add(room.id);
          }
          this.scheduleRoom(room);
        } else if (!exists) {
          // The host loads authoritative checkpoints before reporting ready.
          // A missing identity means the match has not survived; a start roster
          // cannot recreate its simulation progress, so release the seats.
          room.state = 'finished'; room.version++; room.expiresAt = this.now();
          for (const member of room.members.values()) this.releaseMembership(member.account.id, room.id);
          this.scheduleRoom(room);
        }
        if (exists && room.state === 'running' && this.host.participants) await this.restoreHostParticipants(room);
      }
    }
    // Each key is durable independently. A crash may leave a starting room
    // beside the older queued images of its matching attempts. Since this
    // restart confirmed no authority, discard a shell only when a durable
    // attempt link proves it came from matching. An unlinked old queue also
    // fits a later manually created room: retain that waiting membership and
    // expire the conflicting queue instead of guessing the user's intent.
    for (const id of missingStarts) {
      const room = this.rooms.get(id)!;
      if (attempts.rows.some(attempt => ['queued', 'assigning'].includes(attempt.state) &&
          room.members.has(attempt.account_id) && attempt.room_id === room.id)) {
        this.rooms.delete(id); this.scheduleRoomDelete(id);
      }
    }
    this.reconcileRestoredMembership();
    for (const row of attempts.rows) {
      if (row.state === 'cancelled' || row.state === 'expired') continue;
      const ids = this.rowAccountIds(row);
      if (ids.some(id => !byAccount.has(id))) { this.scheduleAttemptDelete(row.id); continue; }
      const attempt: MatchAttempt = { id: row.id, accountId: row.account_id, mode: row.mode, state: row.state,
        version: Number(row.version), roomId: row.room_id ?? undefined, createdAt: Number(row.created_at),
        partyId: row.party_id ?? undefined, members: this.restoreMatchMembers(row, byAccount), aiDifficulty: aiDifficulty(row.ai_difficulty) };
      if (ids.some(id => latestAttempts.get(id)?.id !== row.id || ambiguousAttempts.has(id))) {
        attempt.state = 'expired'; attempt.roomId = undefined; attempt.version++; this.scheduleAttempt(attempt);
        this.attempts.set(attempt.id, attempt); continue;
      }
      if (attempt.state === 'queued') {
        const owned = this.rooms.get(this.membership.get(attempt.accountId) ?? '');
        if (owned) {
          if (ids.every(id => owned.members.has(id)) && attempt.createdAt <= owned.createdAt && (owned.state === 'running' || owned.state === 'starting')) {
            attempt.state = owned.state === 'running' ? 'assigned' : 'assigning'; attempt.roomId = owned.id;
          } else { attempt.state = 'expired'; attempt.roomId = undefined; }
          attempt.version++; this.scheduleAttempt(attempt);
        }
      }
      if (attempt.state === 'assigning' || attempt.state === 'assigned') {
        // New attempts persist their room link before provision. The membership
        // fallback handles older assigning records written without that link.
        const linked = this.rooms.get(attempt.roomId ??
          (attempt.state === 'assigning' ? this.membership.get(attempt.accountId) : undefined) ?? '');
        if (linked && (linked.state === 'running' || linked.state === 'starting' || linked.state === 'waiting')) {
          const state = linked.state === 'running' ? 'assigned' : 'assigning';
          if (attempt.state !== state || attempt.roomId !== linked.id) {
            attempt.state = state; attempt.roomId = linked.id; attempt.version++; this.scheduleAttempt(attempt);
          }
        } else {
          attempt.state = row.state === 'assigned' || linked?.state === 'finished' ? 'expired' : 'queued';
          attempt.roomId = undefined; attempt.version++; this.scheduleAttempt(attempt);
        }
      }
      if (attempt.state === 'queued' && ids.some(id => this.membership.has(id))) {
        attempt.state = 'expired'; attempt.version++; this.scheduleAttempt(attempt);
      }
      this.attempts.set(attempt.id, attempt);
      if (attempt.state !== 'expired' && attempt.state !== 'cancelled') for (const id of ids) this.currentAttempt.set(id, attempt.id);
    }
    for (const room of this.rooms.values()) if (room.state === 'waiting') this.releaseUnstartedMatch(room);
    const intents = await this.database.query<{account_id:string;room_id:string;nickname:string;target_id:string}>(
      'SELECT account_id,room_id,nickname,target_id FROM lobby_late_join_intents');
    for (const row of intents.rows) {
      const account = (await this.database.query<Account>('SELECT id,username,nickname FROM accounts WHERE id=$1',[row.account_id])).rows[0];
      if (account && this.rooms.get(row.room_id)?.state === 'running') this.joinIntents.set(account.id,
        {account,roomId:row.room_id,nickname:row.nickname,targetId:row.target_id});
      else await this.database.query('DELETE FROM lobby_late_join_intents WHERE account_id=$1',[row.account_id]);
    }
    await this.retryJoinIntents();
    this.restored = true;
  }

  private async restoreHostParticipants(room: Room) {
    const state = await this.host.participants!(room.id,room.generation);
    if (state.roomId!==room.id || state.roomGeneration!==room.generation || state.requestId!==room.requestId ||
        !Array.isArray(state.currentMembers) || state.currentMembers.length>(room.provisionSpec?.players ?? playerCapacity(room.mode)) ||
        new Set(state.currentMembers.map(member=>member.accountId)).size!==state.currentMembers.length ||
        new Set(state.currentMembers.map(member=>member.playerSlot)).size!==state.currentMembers.length)
      throw new ApiError(503,'invalid_host_participants');
    for (const id of room.members.keys()) this.releaseMembership(id,room.id);
    room.members.clear();
    for (const member of state.currentMembers) {
      if (!Number.isInteger(member.playerSlot) || member.playerSlot<0 || member.playerSlot>=(room.provisionSpec?.players ?? playerCapacity(room.mode)) ||
          !member.nickname || member.nickname.length>32) throw new ApiError(503,'invalid_host_participants');
      const account = (await this.database!.query<Account>('SELECT id,username,nickname FROM accounts WHERE id=$1',[member.accountId])).rows[0];
      if (!account) throw new ApiError(503,'invalid_host_participants');
      const latest=state.latePlayers?.filter(player=>player.accountId===account.id).at(-1);
      const admissionEpoch=latest?.admissionEpoch ?? 0;
      if(!Number.isSafeInteger(admissionEpoch)||admissionEpoch<0||admissionEpoch>0xffffffff)throw new ApiError(503,'invalid_host_participants');
      room.members.set(account.id,{account,roundNickname:member.nickname,slot:member.playerSlot,ready:true,admissionEpoch,
        team:room.mode==='teams'?Math.floor(member.playerSlot/TEAM_MEMBER_CAPACITY)+1:0});
    }
    if (room.members.size && !room.members.has(room.hostId)) room.hostId=room.members.keys().next().value!;
    room.version++;this.scheduleRoom(room);
  }

  private async mutateRoom<T>(roomId: string, work: () => Promise<T>): Promise<T> {
    const previous=this.roomMutations.get(roomId);
    const operation=(previous ? previous.catch(()=>undefined) : Promise.resolve()).then(work);
    this.roomMutations.set(roomId,operation);
    try { return await operation; }
    finally { if(this.roomMutations.get(roomId)===operation)this.roomMutations.delete(roomId); }
  }

  gameActivity(requester: Account, targetId: string) {
    const room=this.rooms.get(this.membership.get(targetId) ?? '');
    const playing=room?.state==='running';
    return { status:playing?'playing':this.presenceOf(targetId).status,roomId:playing?room.id:null,
      mode:playing?room.mode:null,canJoin:playing && room.mode==='free' && requester.id!==targetId,
      canWatch:playing && room.allowSpectators && !room.members.has(requester.id),
      targetAccountId:targetId };
  }

  async joinGame(account: Account, targetId: string, nickname?: string) {
    const pending=this.joinIntents.get(account.id);
    const roomId=pending?.roomId ?? this.membership.get(targetId);
    if (!roomId) throw new ApiError(409,'match_target_unavailable');
    if (pending && pending.targetId!==targetId) throw new ApiError(409,'join_in_progress');
    const existing=this.joining.get(account.id);if(existing)return existing;
    const room=this.requiredRoom(roomId);
    if (room.members.has(account.id) && this.membership.get(account.id)===room.id) {
      await this.flush(); await this.clearJoinIntent(account.id);return this.view(room);
    }
    if (!pending) {this.ensureFree(account.id);if(this.joinIntents.size>=256)throw new ApiError(503,'lobby_capacity');}
    if (room.state!=='running') throw new ApiError(409,'room_not_running');
    if (room.mode!=='free') throw new ApiError(409,'team_match_join_not_allowed');
    if (!this.host.joinLate) throw new ApiError(503,'room_host_unavailable');
    const intent=pending ?? {account:{...account},roomId,nickname:roundNickname(nickname,account.nickname),targetId};
    this.joinIntents.set(account.id,intent);
    const operation=this.mutateRoom(roomId,async()=>{
      try {
        // Persist the user's intent before a host request can acquire a seat.
        // Recovery replays the same account idempotently, including lost replies.
        if(this.database)await this.ensureSchema();
        if(this.database)await this.database.query(`INSERT INTO lobby_late_join_intents(account_id,room_id,nickname,target_id)
          VALUES($1,$2,$3,$4) ON CONFLICT(account_id) DO NOTHING`,[account.id,roomId,intent.nickname,intent.targetId]);
        if(this.rooms.get(roomId)!==room || room.state!=='running')throw new ApiError(409,'room_not_running');
        const seat=await this.host.joinLate!(room.id,room.generation,account.id,intent.nickname,intent.targetId);
        if (seat.accountId!==account.id || seat.nickname!==intent.nickname || !Number.isInteger(seat.playerSlot) ||
            seat.playerSlot<0 || seat.playerSlot>=(room.provisionSpec?.players ?? FREE_PLAYER_CAPACITY) ||
            [...room.members.values()].some(member=>member.slot===seat.playerSlot && member.account.id!==account.id))
          throw new ApiError(503,'invalid_host_participant');
        if(!Number.isSafeInteger(seat.admissionEpoch ?? 0)||(seat.admissionEpoch ?? 0)<0||(seat.admissionEpoch ?? 0)>0xffffffff)
          throw new ApiError(503,'invalid_host_participant');
        room.members.set(account.id,{account:{...account},roundNickname:seat.nickname,slot:seat.playerSlot,team:0,ready:true,admissionEpoch:seat.admissionEpoch ?? 0});
        this.membership.set(account.id,room.id);room.version++;this.touch(account);this.scheduleRoom(room);
        await this.flush();await this.clearJoinIntent(account.id);return this.view(room);
      } catch(error) {
        // Only a definitive rejection releases an unconfirmed reservation.
        if(error instanceof ApiError && error.status<500)await this.clearJoinIntent(account.id);
        throw error;
      }
    });
    this.joining.set(account.id,operation);
    try{return await operation;}finally{if(this.joining.get(account.id)===operation)this.joining.delete(account.id);}
  }
  private async clearJoinIntent(accountId: string) {
    if(this.database)await this.database.query('DELETE FROM lobby_late_join_intents WHERE account_id=$1',[accountId]);
    this.joinIntents.delete(accountId);
  }
  private async retryJoinIntents() {
    for(const intent of [...this.joinIntents.values()]) {
      if(this.joining.has(intent.account.id))continue;
      if(!this.rooms.has(intent.roomId)){await this.clearJoinIntent(intent.account.id);continue;}
      try{await this.joinGame(intent.account,intent.targetId,intent.nickname);}catch { /* Keep ambiguous acquisitions reserved for the next pass. */ }
    }
  }

  private reconcileRestoredMembership() {
    const byAccount = new Map<string, Room[]>();
    for (const room of this.rooms.values()) if (room.state !== 'finished' && room.state !== 'closed')
      for (const accountId of room.members.keys()) {
      const rooms = byAccount.get(accountId) ?? []; rooms.push(room); byAccount.set(accountId, rooms);
    }
    for (const [accountId, rooms] of byAccount) {
      if (rooms.length < 2) continue;
      const authoritative = rooms.filter(room => room.state === 'running' || room.state === 'starting');
      if (authoritative.length !== 1) throw new ApiError(409, 'room_membership_conflict');
      const winner = authoritative[0];
      for (const room of rooms) if (room !== winner) {
        if (room.state !== 'waiting') throw new ApiError(409, 'room_membership_conflict');
        room.members.delete(accountId); room.version++;
        if (!room.members.size) { this.rooms.delete(room.id); this.scheduleRoomDelete(room.id); }
        else {
          if (room.hostId === accountId) room.hostId = room.members.keys().next().value!;
          this.scheduleRoom(room);
        }
      }
    }
    this.membership.clear();
    for (const room of this.rooms.values()) if (room.state !== 'finished' && room.state !== 'closed')
      for (const accountId of room.members.keys()) this.membership.set(accountId, room.id);
  }

  async flush() {
    // This is a barrier for every dirty key at entry, not for mutations added
    // later. A newer snapshot of the same key also covers its older revision.
    const targets = [...this.pendingPersistence.values()].map(slot =>
      ({ slot, revision: slot.revision, attempts: slot.attempts }));
    while (targets.some(target => target.slot.persistedRevision < target.revision)) {
      await this.startPersistencePass();
      const remaining = targets.filter(target => target.slot.persistedRevision < target.revision);
      if (remaining.some(target => target.slot.attemptedRevision >= target.revision && target.slot.attempts > target.attempts))
        throw new ApiError(503, 'lobby_persistence_unavailable');
      // A concurrent flush may have joined a pass whose key list was already
      // captured. Give those as-yet-unattempted target revisions their own pass.
    }
  }
  persistenceStatus() {
    return { ready: ![...this.pendingPersistence.values()].some(slot => slot.failed), dirtyCount: this.pendingPersistence.size };
  }

  private schedulePersistence(key: string, write: () => Promise<void>) {
    const revision = ++this.persistenceRevision, current = this.pendingPersistence.get(key);
    if (current) { current.revision = revision; current.write = write; }
    else this.pendingPersistence.set(key, { revision, write, persistedRevision: 0, attemptedRevision: 0, attempts: 0, failed: false });
    void this.startPersistencePass();
  }

  private startPersistencePass(): Promise<void> {
    if (this.persistencePass) return this.persistencePass;
    const pass = this.writePersistencePass();
    this.persistencePass = pass;
    void pass.then(() => { if (this.persistencePass === pass) this.persistencePass = undefined; });
    return pass;
  }

  private async writePersistencePass() {
    // Attempt each current key once. Failed writes stay dirty for the next
    // flush/maintenance pass, without a hot retry loop or a poisoned tail.
    for (const key of [...this.pendingPersistence.keys()]) {
      const slot = this.pendingPersistence.get(key);
      if (!slot) continue;
      const revision = slot.revision, write = slot.write;
      try {
        await write();
        slot.persistedRevision = revision; slot.failed = false;
        if (slot.revision === revision) this.pendingPersistence.delete(key);
      } catch { slot.failed = true; /* flush reports a stable service error; retain the latest snapshot. */ }
      finally { slot.attemptedRevision = revision; slot.attempts++; }
    }
  }

  touch(account: Account) {
    const state = this.presenceState(account.id);
    this.presence.set(account.id, { account, expiresAt: this.now() + 15000, ...state }); this.presenceVersion++;
  }
  offline(account: Account) { this.presence.delete(account.id); this.presenceVersion++; }
  online(offset: number, limit: number, search: string) {
    this.expirePresence();
    const all = [...this.presence.values()].filter(entry => entry.account.nickname.includes(search))
      .sort((a, b) => a.account.nickname.localeCompare(b.account.nickname) || a.account.id.localeCompare(b.account.id));
    return { asOf: this.now(), presenceVersion: this.presenceVersion, total: all.length, offset,
      players: all.slice(offset, offset + limit).map(entry => ({ accountId: entry.account.id, nickname: entry.account.nickname,
        ...this.presenceState(entry.account.id) })) };
  }
  presenceOf(accountId: string) {
    this.expirePresence();
    const entry = this.presence.get(accountId);
    return entry ? this.presenceState(accountId) : { status: 'offline', roomId: undefined };
  }
  private presenceState(accountId: string) {
    // Membership/queue admission can change another party member's state
    // without their next heartbeat. Never trust a cached lobby status here.
    const roomId = this.membership.get(accountId), room = roomId ? this.rooms.get(roomId) : undefined;
    const attempt = this.attempts.get(this.currentAttempt.get(accountId) ?? '');
    const status = room?.state === 'running' ? 'playing' : room ? 'room' :
      attempt && (attempt.state === 'queued' || attempt.state === 'assigning') ? 'matching' : 'lobby';
    return {status,roomId};
  }

  create(account: Account, mode: Mode, name: string, allowSpectators = true, nickname?: string) {
    if (!name.trim()) throw new ApiError(400, 'invalid_room_name');
    const label = roundNickname(nickname, account.nickname);
    this.ensureFree(account.id);
    if (this.rooms.size >= 256) throw new ApiError(503, 'lobby_capacity');
    const room: Room = { id: randomBytes(4).toString('hex').toUpperCase(), generation: 1, version: 1, name, mode,
      hostId: account.id, state: 'waiting', members: new Map(), allowSpectators, requestId: randomUUID(),
      createdAt: this.now(), expiresAt: 0, matched: false };
    room.members.set(account.id, { account: {...account}, roundNickname: label, team: mode === 'teams' ? 1 : 0, ready: false, slot: 0 });
    this.rooms.set(room.id, room); this.membership.set(account.id, room.id); this.touch(account); this.scheduleRoom(room);
    return this.view(room);
  }
  list() { return [...this.rooms.values()].filter(room => room.state === 'waiting' || room.state === 'running').map(room => this.view(room)); }
  spectatingCandidates(selfId: string, mode: 'all'|Mode) {
    return [...this.rooms.values()].filter(room=>room.state==='running' && room.allowSpectators &&
      room.expiresAt>this.now() && (mode==='all'||room.mode===mode)).flatMap(room=>[...room.members.values()]
      .filter(member=>member.account.id!==selfId && this.membership.get(member.account.id)===room.id)
      .map(member=>({accountId:member.account.id,username:member.account.username,nickname:member.account.nickname,
        roomId:room.id,roomGeneration:room.generation,requestId:room.requestId,mode:room.mode,playerSlot:member.slot})));
  }
  get(roomId: string) { return this.view(this.requiredRoom(roomId)); }
  current(account: Account) {
    const roomId = this.membership.get(account.id);
    const attempt = this.attempts.get(this.currentAttempt.get(account.id) ?? '');
    const assignedRoom = attempt?.roomId ? this.rooms.get(attempt.roomId) : undefined;
    // Assignment history outlives participation. Only a still-owned live
    // assignment can resume a match; leaving or finishing must not send /me
    // back to an old room. Historical lookup by attempt id remains available.
    const resumable = attempt && (attempt.state === 'queued' || attempt.state === 'assigning' ||
      attempt.state === 'assigned' && roomId === attempt.roomId && assignedRoom?.members.has(account.id) &&
      (assignedRoom.state === 'running' || assignedRoom.state === 'starting'));
    return { room: roomId ? this.get(roomId) : null,
      match: resumable ? this.progress(attempt) : null };
  }
  join(account: Account, roomId: string, team: number, nickname?: string) {
    const label = roundNickname(nickname, account.nickname);
    const room = this.requiredRoom(roomId);
    if (room.members.has(account.id) && this.membership.get(account.id) === roomId) return this.view(room);
    this.assertCanJoin(account, roomId, team);
    const slot = this.allocateSlot(room, team);
    room.members.set(account.id, { account: {...account}, roundNickname: label, team, slot, ready: false });
    this.membership.set(account.id, room.id); room.version++; this.touch(account); this.scheduleRoom(room); return this.view(room);
  }
  assertCanJoin(account: Account, roomId: string, team: number) {
    const room = this.requiredRoom(roomId);
    this.ensureFree(account.id);
    if (room.state !== 'waiting') throw new ApiError(409, 'room_not_waiting');
    if (room.members.size >= playerCapacity(room.mode)) throw new ApiError(409, 'room_full');
    this.checkTeam(room, team);
    return this.view(room);
  }
  assertCanInvite(account: Account, roomId: string, team: number) {
    const room = this.requiredRoom(roomId);
    this.requiredMember(room, account.id);
    if (room.mode !== 'teams' || room.state !== 'waiting') throw new ApiError(409, 'room_not_waiting');
    this.checkTeam(room, team);
    return this.view(room);
  }
  ready(account: Account, roomId: string, ready: boolean, team?: number) {
    const room = this.requiredRoom(roomId), member = this.requiredMember(room, account.id);
    if (room.state !== 'waiting') throw new ApiError(409, 'room_not_waiting');
    if (team !== undefined && team !== member.team) {
      this.checkTeam(room, team); member.slot = this.allocateSlot(room, team); member.team = team;
    }
    member.ready = ready; room.version++; this.scheduleRoom(room); return this.view(room);
  }
  async leave(account: Account, roomId: string) {
    return this.mutateRoom(roomId,()=>this.leaveNow(account,roomId));
  }
  private async leaveNow(account: Account, roomId: string) {
    const room = this.requiredRoom(roomId);
    if (!room.members.has(account.id)) return;
    if([...this.joinIntents.values()].some(intent=>intent.roomId===roomId&&!room.members.has(intent.account.id)))throw new ApiError(409,'join_in_progress');
    if (room.state === 'starting') throw new ApiError(409, 'room_starting');
    if (room.state === 'running') await this.host.retire(room.id, account.id);
    room.members.delete(account.id); this.releaseMembership(account.id, room.id); room.version++;
    if (!room.members.size) { room.state = 'closed'; await this.host.remove(room.id, room.generation); this.rooms.delete(room.id); this.scheduleRoomDelete(room.id); }
    else { if (room.hostId === account.id) room.hostId = room.members.keys().next().value!; this.scheduleRoom(room); }
    this.touch(account);
  }
  async start(account: Account, roomId: string) {
    const room = this.requiredRoom(roomId);
    if (room.hostId !== account.id) throw new ApiError(403, 'host_only');
    let operation = this.startsInFlight.get(roomId);
    if (!operation) {
      operation = this.startRoom(room);
      this.startsInFlight.set(roomId, operation);
    }
    try { await operation; return this.view(room); }
    finally { if (this.startsInFlight.get(roomId) === operation) this.startsInFlight.delete(roomId); }
  }

  private async reconcileStarting(room: Room) {
    // A timed-out POST may already have created the authority. An unavailable
    // reconciliation keeps the fixed roster locked as starting.
    let outcome: 'existing' | 'fenced';
    try { outcome = await this.host.reconcileOrFence(room.id, room.generation, room.requestId, room.provisionSpec); }
    catch (error) { throw error instanceof ApiError ? error : new ApiError(503, 'room_host_unavailable'); }
    // Only an atomic positive-permit revocation can unlock waiting. A plain
    // missing GET would allow an old creating POST to arrive afterwards.
    if (outcome === 'fenced') {
      room.state = 'waiting'; room.provisionSpec = undefined; room.creationPermit = undefined; room.expiresAt = 0;
      room.version++; this.scheduleRoom(room); await this.flush(); throw new ApiError(503, 'room_start_fenced');
    }
    room.state = 'running'; room.version++;
    room.expiresAt = room.expiresAt || this.now() + (room.provisionSpec?.durationSeconds ?? 900)*1000;
    this.scheduleRoom(room);
    for (const member of room.members.values()) this.touch(member.account);
  }

  private async startRoom(room: Room) {
    if (room.state === 'running') return;
    if (room.state === 'starting') {
      await this.reconcileStarting(room);
      await this.flush();
      return; // Reconciliation never issues another creating POST.
    }
    if (room.state !== 'waiting') throw new ApiError(409, 'room_starting');
    const capacity = playerCapacity(room.mode);
    if (room.members.size > capacity || [...room.members.values()].some(member => member.slot < 0 || member.slot >= capacity ||
      room.mode === 'teams' && (member.team < 1 || member.team > TEAM_COUNT)))
      throw new ApiError(409, 'room_capacity_migration_required');
    if ([...room.members.values()].some(member => !member.ready)) throw new ApiError(409, 'members_not_ready');
    if (room.generation >= 0xffffffff) throw new ApiError(503, 'room_generation_exhausted');
    room.generation++; room.requestId = randomUUID(); room.creationPermit = undefined;
    room.provisionSpec = this.hostSpecification(room);
    room.state = 'starting'; room.expiresAt = this.now() + MATCH_DURATION_SECONDS*1000; room.version++; this.scheduleRoom(room);
    let provisionAttempted = false;
    try {
      if(room.mode==='teams'&&room.matched!==true) {
        // The roster is already locked as starting before awaiting rank data.
        // Matched rooms retain the queue's frozen pool; custom team rooms use
        // their highest-ranked human member when explicitly started.
        if(this.database)await this.ensureSchema();
        room.aiDifficulty=this.database?await teamAiDifficulty(this.database,[...room.members.keys()]):1;
        room.provisionSpec=this.hostSpecification(room);this.scheduleRoom(room);
      }
      // Do not let the host create an authority while disk still says waiting.
      await this.flush();
      room.creationPermit = await this.host.prepare(room.provisionSpec);
      this.scheduleRoom(room); await this.flush();
      provisionAttempted = true;
      await this.host.provision(room.provisionSpec, room.creationPermit);
      room.state = 'running'; room.version++;
      this.scheduleRoom(room);
      for (const member of room.members.values()) this.touch(member.account);
    } catch (error) {
      if (!provisionAttempted || error instanceof ApiError && error.status >= 400 && error.status < 500) {
        room.state = 'waiting'; room.provisionSpec = undefined; room.creationPermit = undefined;
        room.expiresAt = 0; room.version++; this.scheduleRoom(room);
        throw error;
      }
      await this.reconcileStarting(room);
    }
  }
  ticket(account: Account, roomId: string, role: 'player' | 'watch', targetAccountId?: string) {
    const room = this.requiredRoom(roomId);
    if (room.state !== 'running') throw new ApiError(409, 'room_not_running');
    const member = room.members.get(account.id);
    if (role === 'player' && !member) throw new ApiError(403, 'not_room_member');
    if (role === 'watch' && (!room.allowSpectators || member)) throw new ApiError(403, 'spectate_not_allowed');
    // Older clients omit the target: pin them to one current member as well.
    const watchAccountId=role==='watch' ? targetAccountId ?? room.members.keys().next().value : undefined;
    if (role==='watch' && (!watchAccountId || !room.members.has(watchAccountId))) throw new ApiError(409,'match_target_unavailable');
    const expiresAt = Math.floor(this.now() / 1000) + 30;
    const payload = Buffer.from(JSON.stringify({ roomId: room.id, roomGeneration: room.generation, accountId: account.id,
      playerSlot: role === 'player' ? member!.slot : -1, role, expiresAt, ticketId: randomUUID(), watchAccountId, displayName: account.username,
      admissionEpoch: role === 'player' ? member!.admissionEpoch ?? 0 : 0 })).toString('base64url');
    const ticket = `${payload}.${createHmac('sha256', this.ticketKey).update(payload).digest('base64url')}`;
    return { roomId: room.id, roomGeneration: room.generation, protocolVersion: 1, role,
      playerSlot: role === 'player' ? member!.slot : -1, expiresAt, ticket, watchAccountId,
      endpoint: `${this.publicRoomUrl}/rooms/${room.id}`,
      udpEndpoint: this.publicUdpUrl ? `${this.publicUdpUrl}/rooms/${room.id}` : undefined };
  }

  match(account: Account, mode: Mode, nickname?: string) {
    const label = roundNickname(nickname, account.nickname);
    const prior = this.attempts.get(this.currentAttempt.get(account.id) ?? '');
    if (prior && (prior.state === 'queued' || prior.state === 'assigning')) return this.progress(prior);
    return this.enqueueMatch(account, mode, [{...account,roundNickname:label}]);
  }
  matchParty(account: Account, partyId: string, members: MatchMember[], difficulty?: AiDifficulty) {
    const prior = this.attempts.get(this.currentAttempt.get(account.id) ?? '');
    if (prior?.partyId === partyId && (prior.state === 'queued' || prior.state === 'assigning')) return this.progress(prior);
    if (!members.length || members.length > TEAM_MEMBER_CAPACITY || members[0].id !== account.id ||
        new Set(members.map(member => member.id)).size !== members.length) throw new ApiError(400, 'invalid_party_roster');
    return this.enqueueMatch(account, 'teams', members, partyId, aiDifficulty(difficulty));
  }
  private enqueueMatch(account: Account, mode: Mode, members: MatchMember[], partyId?: string, difficulty?: AiDifficulty) {
    for (const member of members) this.ensureFree(member.id);
    if (this.attempts.size >= 4096) throw new ApiError(503, 'match_capacity');
    const createdAt = Math.max(this.now(), ...members.map(member => (this.latestAttemptCreatedAt.get(member.id) ?? -1) + 1));
    const attempt: MatchAttempt = { id: randomUUID(), accountId: account.id, mode, state: 'queued', version: 1, createdAt,
      partyId, aiDifficulty: aiDifficulty(difficulty), members: members.map(member => ({ ...member, roundNickname: roundNickname(undefined, member.roundNickname ?? member.nickname) })) };
    this.attempts.set(attempt.id, attempt);
    for (const member of members) { this.latestAttemptCreatedAt.set(member.id, createdAt); this.currentAttempt.set(member.id, attempt.id); }
    this.touch(account); this.scheduleAttempt(attempt); return this.progress(attempt);
  }
  matchStatus(account: Account, id: string) {
    const attempt = this.attempts.get(id);
    if (!attempt || !this.attemptIds(attempt).includes(account.id)) throw new ApiError(404, 'match_not_found');
    return this.progress(attempt);
  }
  cancel(account: Account, id: string, renewPresence = true) {
    const attempt = this.matchStatus(account, id);
    if (attempt.partyId && attempt.accountId !== account.id) throw new ApiError(403, 'party_leader_only');
    if (attempt.state === 'queued') { attempt.state = 'cancelled'; attempt.version++; if (renewPresence) this.touch(account); this.scheduleAttempt(attempt); }
    return attempt;
  }

  assertAvailable(accountIds: string[]) { for (const id of accountIds) this.ensureFree(id); }
  async withPartyReservation<T>(accountIds: string[], work: () => Promise<T>): Promise<T> {
    this.assertAvailable(accountIds);
    for (const id of accountIds) this.partyReservations.add(id);
    try { return await work(); }
    finally { for (const id of accountIds) this.partyReservations.delete(id); }
  }
  private attemptIds(attempt: MatchAttempt) { return attempt.members?.map(member => member.id) ?? [attempt.accountId]; }
  private rowAccountIds(row: AttemptRow): string[] {
    if (!row.party_id && !row.group_members) return [row.account_id];
    let value: unknown;
    try { value = JSON.parse(row.group_members ?? 'null'); } catch { throw new ApiError(409, 'invalid_party_roster'); }
    if (!Array.isArray(value) || !value.length || value.length > (row.party_id ? TEAM_MEMBER_CAPACITY : 1) ||
        value.some(member => !member || typeof member.id !== 'string') || value[0].id !== row.account_id ||
        new Set(value.map(member => member.id)).size !== value.length) throw new ApiError(409, 'invalid_party_roster');
    return value.map(member => member.id);
  }
  private restoreMatchMembers(row: AttemptRow, accounts: Map<string, Account>): MatchMember[] | undefined {
    if (!row.group_members) return undefined; // Legacy solo queue has no nickname snapshot.
    const values = JSON.parse(row.group_members) as {id: string; nickname?: string; roundNickname?: string}[];
    return this.rowAccountIds(row).map((id, index) => {
      const account = accounts.get(id)!;
      return {...account, roundNickname: persistedRoundNickname(values[index].roundNickname ?? values[index].nickname, account.nickname)};
    });
  }
  private progress(attempt: MatchAttempt): MatchProgress {
    // Preserve the historical live-reference API while computing population at
    // serialization/read time. Counts describe registered humans, never bots.
    if (!Object.hasOwn(attempt, 'hasPopulation')) Object.defineProperties(attempt, {
      hasPopulation: { enumerable: true, value: true },
      createdAtUnixMs: { enumerable: true, get: () => attempt.createdAt },
      elapsedSeconds: { enumerable: true, get: () => Math.max(0, (this.now() - attempt.createdAt) / 1000) },
      memberAccountIds: { enumerable: true, get: () => this.attemptIds(attempt) },
      targetPlayers: { enumerable: true, get: () => playerCapacity(attempt.mode) },
      queuedPlayers: { enumerable: true, get: () => [...this.attempts.values()].filter(other => other.mode === attempt.mode &&
        (attempt.mode !== 'teams' || aiDifficulty(other.aiDifficulty) === aiDifficulty(attempt.aiDifficulty)) &&
        (other.state === 'queued' || other.state === 'assigning')).reduce((sum, other) => sum + this.attemptIds(other).length, 0) },
      matchedPlayers: { enumerable: true, get: () => attempt.roomId ? this.rooms.get(attempt.roomId)?.provisionSpec?.members.length ?? 0 : 0 },
    });
    return attempt as MatchProgress;
  }

  async maintain() {
    if (this.maintenanceRunning) return;
    this.maintenanceRunning = true;
    try {
      if(this.joinIntents.size)await this.retryJoinIntents();
      this.expirePresence();
      const now = this.now();
      let unconfirmed: unknown;
      for (const id of this.completionChecks.keys()) if (!this.rooms.has(id)) this.completionChecks.delete(id);
      for (const attempt of this.attempts.values()) {
        if (attempt.partyId && attempt.state === 'queued' && this.attemptIds(attempt).some(id => !this.presence.has(id))) {
          // Never carry a departed party member into a newly provisioned game.
          // The party service removes their durable idle-party seat on refresh.
          attempt.state = 'cancelled'; attempt.version++; this.scheduleAttempt(attempt);
        }
        if (attempt.state === 'queued' && now - attempt.createdAt > this.searchRules.attemptTimeoutSeconds * 1000) { attempt.state = 'expired'; attempt.version++; this.scheduleAttempt(attempt); }
        if (['cancelled', 'expired', 'assigned'].includes(attempt.state) && now - attempt.createdAt > 3600000) {
          this.attempts.delete(attempt.id); this.scheduleAttemptDelete(attempt.id);
        }
      }
      for (const [accountId, id] of this.currentAttempt) if (!this.attempts.has(id)) this.currentAttempt.delete(accountId);
      const retainedAccounts = new Set([...this.attempts.values()].flatMap(attempt => this.attemptIds(attempt)));
      for (const [accountId, createdAt] of this.latestAttemptCreatedAt)
        if (now - createdAt > 3600000 && !retainedAccounts.has(accountId)) this.latestAttemptCreatedAt.delete(accountId);
      for (const room of this.rooms.values()) {
        if(this.roomMutations.has(room.id))continue;
        if (room.state === 'starting' && !this.startsInFlight.has(room.id)) {
          try {
            await this.start(this.requiredMember(room, room.hostId).account, room.id);
            this.completeMatchedAssignment(room);
          } catch (error) { unconfirmed ??= error; continue; }
        }
        if (room.state === 'running' && room.expiresAt <= now && (this.completionChecks.get(room.id) ?? 0) <= now) {
          // Wall time never ends an authoritative simulation. Startup latency or
          // a slow host can still be playing at the nominal match deadline.
          // Missing evidence, HTTP failure and unsupported legacy adapters retain
          // the live room/membership and are retried at a bounded five second rate.
          this.completionChecks.set(room.id,now+5000);
          try {
            await this.mutateRoom(room.id,async()=>{
            const completion = this.host.completion ? await this.host.completion(room.id,room.generation,room.requestId) : 'pending';
            if (completion !== 'finished' || this.rooms.get(room.id) !== room || room.state !== 'running') return;
            await this.host.remove(room.id, room.generation);
            if (this.rooms.get(room.id) !== room) return;
            room.state = 'finished'; room.expiresAt = this.now(); room.version++; this.scheduleRoom(room);
            this.completionChecks.delete(room.id);
            for (const member of room.members.values()) this.releaseMembership(member.account.id, room.id);
            });
          } catch (error) { unconfirmed ??= error; continue; }
        }
        if ((room.state === 'finished' && now - room.expiresAt > 60000) || (room.state === 'waiting' && now - room.createdAt > 3600000)) {
          for (const member of room.members.values()) this.releaseMembership(member.account.id, room.id);
          this.rooms.delete(room.id); this.scheduleRoomDelete(room.id);
        }
      }
      for (const [mode, difficulty] of [['free', 2], ['teams', 1], ['teams', 2], ['teams', 3]] as const) {
        this.expirePresence();
        const candidates = [...this.attempts.values()].filter(attempt => attempt.mode === mode && attempt.state === 'queued' &&
          (mode !== 'teams' || aiDifficulty(attempt.aiDifficulty) === difficulty) &&
          this.presence.has(attempt.accountId) && this.attemptIds(attempt).every(id => (!attempt.partyId || this.presence.has(id)) && !this.membership.has(id) && !this.partyReservations.has(id)));
        const waiting: MatchAttempt[] = [], teamSizes = Array<number>(TEAM_COUNT).fill(0), assignedTeams = new Map<string, number>();
        let count = 0;
        for (const attempt of candidates) {
          const size = this.attemptIds(attempt).length;
          if (count + size > playerCapacity(mode)) continue;
          if (mode === 'teams') {
            // Whole groups share one team; choose the least occupied fitting
            // team so ordinary solo matching also distributes across 8 teams.
            const team = teamSizes.map((occupied, index) => ({ occupied, index })).filter(item => item.occupied + size <= TEAM_MEMBER_CAPACITY)
              .sort((a, b) => a.occupied - b.occupied || a.index - b.index)[0]?.index;
            if (team === undefined) continue;
            teamSizes[team] += size; assignedTeams.set(attempt.id, team + 1);
          }
          waiting.push(attempt); count += size;
        }
        if (!waiting.length) continue;
        const oldest = Math.min(...waiting.map(attempt => attempt.createdAt));
        const age = now - oldest;
        const humanOpponent = mode === 'teams' ? teamSizes.filter(size => size > 0).length >= 2 : count >= 2;
        if (age < this.searchRules.minimumSeconds * 1000 ||
            (!humanOpponent && age < this.searchRules.aiFallbackSeconds * 1000)) continue;
        // Commit assignment before the first await; a concurrent cancel returns assigning/assigned.
        for (const attempt of waiting) { attempt.state = 'assigning'; attempt.version++; }
        const accounts = waiting.flatMap(attempt => attempt.members ?? [this.presence.get(attempt.accountId)!.account]);
        const room: Room = { id: randomBytes(4).toString('hex').toUpperCase(), generation: 1, version: 1, name: mode === 'teams' ? '团战匹配' : '自由匹配',
          mode, hostId: accounts[0].id, state: 'waiting', members: new Map(), allowSpectators: true, requestId: randomUUID(),
          createdAt: Math.max(now, ...waiting.map(attempt => attempt.createdAt)), expiresAt: 0, matched: true, aiDifficulty: difficulty };
        for (const attempt of waiting) for (const account of attempt.members ?? [this.presence.get(attempt.accountId)!.account as MatchMember]) {
          const team = mode === 'teams' ? assignedTeams.get(attempt.id)! : 0;
          room.members.set(account.id, { account: {...account}, roundNickname: persistedRoundNickname(account.roundNickname, account.nickname),
            team, slot: this.allocateSlot(room, team), ready: true });
          this.membership.set(account.id, room.id);
        }
        this.rooms.set(room.id, room); this.scheduleRoom(room);
        for (const attempt of waiting) { attempt.roomId = room.id; this.scheduleAttempt(attempt); }
        try {
          await this.start(accounts[0], room.id);
          this.completeMatchedAssignment(room);
        } catch (error) {
          if (room.state === 'starting') unconfirmed ??= error;
          else this.releaseUnstartedMatch(room);
        }
      }
      if (unconfirmed) throw unconfirmed;
    } finally {
      try { await this.flush(); }
      finally { this.maintenanceRunning = false; }
    }
  }

  private completeMatchedAssignment(room: Room) {
    if (room.state !== 'running') return;
    for (const attempt of this.attempts.values()) if (attempt.state === 'assigning' && attempt.roomId === room.id) {
      attempt.state = 'assigned'; attempt.version++; this.scheduleAttempt(attempt);
    }
  }

  private releaseUnstartedMatch(room: Room) {
    if (room.state !== 'waiting') return;
    const related = [...this.attempts.values()].filter(attempt => attempt.state === 'assigning' && attempt.roomId === room.id);
    if (!related.length) return;
    this.rooms.delete(room.id); this.scheduleRoomDelete(room.id);
    for (const member of room.members.values()) this.releaseMembership(member.account.id, room.id);
    for (const attempt of related) {
      attempt.state = 'queued'; attempt.roomId = undefined; attempt.version++; this.scheduleAttempt(attempt);
    }
  }

  private expirePresence() {
    for (const [id, entry] of this.presence) if (entry.expiresAt <= this.now()) { this.presence.delete(id); this.presenceVersion++; }
  }

  private scheduleRoom(room: Room) {
    if (!this.database) return;
    const snapshot = { id: room.id, generation: room.generation, version: room.version, name: room.name, mode: room.mode,
      hostId: room.hostId, state: room.state, allowSpectators: room.allowSpectators, requestId: room.requestId,
      createdAt: room.createdAt, expiresAt: room.expiresAt, matched: room.matched ?? null, aiDifficulty: aiDifficulty(room.aiDifficulty),
      provisionSpec: room.provisionSpec ? JSON.stringify(room.provisionSpec) : null,
      creationPermit: room.creationPermit ? JSON.stringify(room.creationPermit) : null,
      members: [...room.members.values()].map(member => ({ accountId: member.account.id, team: member.team,
        ready: member.ready, playerSlot: member.slot, roundNickname: member.roundNickname })) };
    this.schedulePersistence('room:' + snapshot.id, async () => {
      await this.ensureSchema();
      await this.database!.transaction(async database => {
        await database.query(`INSERT INTO lobby_rooms(id,generation,version,name,mode,host_id,state,allow_spectators,request_id,created_at,expires_at,provision_spec,creation_permit,matched,ai_difficulty)
          VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15)
          ON CONFLICT(id) DO UPDATE SET generation=excluded.generation,version=excluded.version,name=excluded.name,
          mode=excluded.mode,host_id=excluded.host_id,state=excluded.state,allow_spectators=excluded.allow_spectators,
          request_id=excluded.request_id,created_at=excluded.created_at,expires_at=excluded.expires_at,provision_spec=excluded.provision_spec,
          creation_permit=excluded.creation_permit,matched=excluded.matched,ai_difficulty=excluded.ai_difficulty`,
          [snapshot.id, snapshot.generation, snapshot.version, snapshot.name, snapshot.mode, snapshot.hostId, snapshot.state,
            snapshot.allowSpectators, snapshot.requestId, snapshot.createdAt, snapshot.expiresAt, snapshot.provisionSpec, snapshot.creationPermit,snapshot.matched,snapshot.aiDifficulty]);
        await database.query('DELETE FROM lobby_members WHERE room_id=$1', [snapshot.id]);
        for (const member of snapshot.members) await database.query(
          'INSERT INTO lobby_members(room_id,account_id,team,ready,player_slot,round_nickname) VALUES($1,$2,$3,$4,$5,$6)',
          [snapshot.id, member.accountId, member.team, member.ready, member.playerSlot,member.roundNickname]);
      });
    });
  }

  private scheduleRoomDelete(roomId: string) {
    if (!this.database) return;
    this.schedulePersistence('room:' + roomId, async () => { await this.database!.query('DELETE FROM lobby_rooms WHERE id=$1', [roomId]); });
  }

  private scheduleAttempt(attempt: MatchAttempt) {
    if (!this.database) return;
    const snapshot = { id: attempt.id, accountId: attempt.accountId, mode: attempt.mode, state: attempt.state,
      version: attempt.version, roomId: attempt.roomId, createdAt: attempt.createdAt, partyId: attempt.partyId, aiDifficulty: aiDifficulty(attempt.aiDifficulty),
      members: attempt.members ? JSON.stringify(attempt.members) : null };
    this.schedulePersistence('attempt:' + snapshot.id, async () => {
      await this.ensureSchema();
      await this.database!.query(`INSERT INTO match_attempts(id,account_id,mode,state,version,room_id,created_at,party_id,group_members,ai_difficulty)
      VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)
      ON CONFLICT(id) DO UPDATE SET account_id=excluded.account_id,mode=excluded.mode,state=excluded.state,
      version=excluded.version,room_id=excluded.room_id,created_at=excluded.created_at,party_id=excluded.party_id,group_members=excluded.group_members,ai_difficulty=excluded.ai_difficulty`,
      [snapshot.id, snapshot.accountId, snapshot.mode, snapshot.state, snapshot.version, snapshot.roomId ?? null, snapshot.createdAt,
        snapshot.partyId ?? null,snapshot.members,snapshot.aiDifficulty]); });
  }

  private async ensureSchema() {
    if (!this.database) return;
    if (!this.schemaReady) this.schemaReady = (async()=>{
      await ensurePartySchema(this.database!);
      await this.database!.query(`CREATE TABLE IF NOT EXISTS lobby_late_join_intents (
        account_id text PRIMARY KEY REFERENCES accounts(id),room_id text NOT NULL,
        nickname text NOT NULL,target_id text NOT NULL)`);
    })().catch(error => { this.schemaReady = undefined; throw error; });
    await this.schemaReady;
  }

  private scheduleAttemptDelete(id: string) {
    if (!this.database) return;
    this.schedulePersistence('attempt:' + id, async () => { await this.database!.query('DELETE FROM match_attempts WHERE id=$1', [id]); });
  }

  private hostSpecification(room: Room): RoomSpecification {
    return { requestId: room.requestId, roomId: room.id, roomGeneration: room.generation,
      mode: room.mode, players: playerCapacity(room.mode), foodCount: room.mode === 'teams' ? 3400 : 3000, playerStartMass: 50,
      durationSeconds: MATCH_DURATION_SECONDS, ...(room.mode === 'teams' ? {aiDifficulty: aiDifficulty(room.aiDifficulty)} : {}),
      interactionSchedule: 1, decayPolicy: 1, virusCapacityPolicy: 1,
      members: [...room.members.values()].map(member => ({ accountId: member.account.id, playerSlot: member.slot,
        nickname: member.roundNickname })), allowSpectators: room.allowSpectators };
  }

  private releaseMembership(accountId: string, roomId: string) {
    // A retained finished room must not clear membership acquired in a later room.
    if (this.membership.get(accountId) === roomId) this.membership.delete(accountId);
  }
  private ensureFree(accountId: string) {
    if(this.joinIntents.has(accountId))throw new ApiError(409,'join_in_progress');
    if (this.partyReservations.has(accountId)) throw new ApiError(409, 'party_busy');
    if (this.membership.has(accountId)) throw new ApiError(409, 'already_in_room');
    const attempt = this.attempts.get(this.currentAttempt.get(accountId) ?? '');
    if (attempt?.state === 'queued' || attempt?.state === 'assigning') throw new ApiError(409, 'already_matching');
  }
  private requiredRoom(id: string) {
    const room = this.rooms.get(id); if (!room) throw new ApiError(404, 'room_not_found'); return room;
  }
  private requiredMember(room: Room, id: string) {
    const member = room.members.get(id); if (!member) throw new ApiError(403, 'not_room_member'); return member;
  }
  private checkTeam(room: Room, team: number) {
    if (room.mode === 'free') { if (team !== 0) throw new ApiError(400, 'invalid_team'); return; }
    if (!Number.isInteger(team) || team < 1 || team > TEAM_COUNT) throw new ApiError(400, 'invalid_team');
    if ([...room.members.values()].filter(member => member.team === team).length >= TEAM_MEMBER_CAPACITY) throw new ApiError(409, 'team_full');
  }
  private allocateSlot(room: Room, team: number) {
    const used = new Set([...room.members.values()].map(member => member.slot));
    const first = room.mode === 'teams' ? (team - 1) * TEAM_MEMBER_CAPACITY : 0,
      last = room.mode === 'teams' ? first + TEAM_MEMBER_CAPACITY : FREE_PLAYER_CAPACITY;
    for (let slot = first; slot < last; slot++) if (!used.has(slot)) return slot;
    throw new ApiError(409, 'team_full');
  }
  private view(room: Room) {
    return { id: room.id, generation: room.generation, version: room.version, name: room.name, mode: room.mode,
      hostId: room.hostId, state: room.state, allowSpectators: room.allowSpectators, expiresAt: room.expiresAt, requestId: room.requestId,
      matched: room.matched ?? null, aiDifficulty: room.mode === 'teams' ? aiDifficulty(room.aiDifficulty) : 0,
      capacity: room.state !== 'waiting' && room.provisionSpec ? room.provisionSpec.players : playerCapacity(room.mode),
      members: [...room.members.values()].map(member => ({ accountId: member.account.id, nickname: member.roundNickname,
        team: member.team, playerSlot: member.slot, ready: member.ready })) };
  }
}
