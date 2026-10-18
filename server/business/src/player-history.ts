import { createHash } from 'node:crypto';
import { ApiError } from './auth.js';
import type { Account } from './auth.js';
import type { Database } from './database.js';
import { EconomyService } from './economy.js';
import { RankService, ensureRankSchema } from './player-rank.js';
import { ensureLeaderboardSchema, persistLeaderboard, type FinalLeaderboard } from './match-leaderboard.js';

export type HistorySource = 'matchmaking' | 'custom' | 'unknown';
export type HistorySpecification = {
  roomId: string; roomGeneration: number; requestId: string; mode: 'free' | 'teams'; players: number;
  members: { accountId: string; playerSlot: number; nickname: string }[];
  source?: HistorySource; startedAtUnixMs?: number | null; roomName?: string; allowSpectators?: boolean;
};

// Supplied only by the authenticated room host. Departures preserve the rank
// and mass at departure; they do not claim the later final room standing.
export type AuthoritativePlayerResult = {
  schemaVersion: 1; roomId: string; roomGeneration: number; requestId: string; mode: 'free' | 'teams';
  accountId: string; playerSlot: number; nickname: string; outcome: 'left' | 'finished';
  rank: number; rankScope: 'player' | 'team'; finalMass: number;
  bodyIngestions: number | null; playerEliminations: number | null; aliveTicks: number | null;
  aliveSeconds: number | null; elapsedSeconds: number; startedAtUnixMs: number | null; tick: number;
  endedAtUnixMs: number | null; statisticsScope: 'authoritative_player_bodies_and_alive_ticks_v1' | 'legacy_unknown';
};

export type PlayerHistoryEntry = AuthoritativePlayerResult & {
  id: string; source: HistorySource; roomName: string | null;
};

export async function ensureHistorySchema(database: Database) {
  await ensureRankSchema(database);
  await ensureLeaderboardSchema(database);
  await database.query(`CREATE TABLE IF NOT EXISTS history_matches (
    room_id text NOT NULL, room_generation bigint NOT NULL, request_id text NOT NULL,
    payload_sha256 text NOT NULL, spec_json text NOT NULL,
    PRIMARY KEY(room_id,room_generation,request_id)
  )`);
  await database.query(`CREATE TABLE IF NOT EXISTS player_match_results (
    result_id text PRIMARY KEY,
    room_id text NOT NULL, room_generation bigint NOT NULL, request_id text NOT NULL,
    account_id text NOT NULL REFERENCES accounts(id), player_slot integer NOT NULL,
    ended_at bigint, recorded_at bigint NOT NULL,
    payload_sha256 text NOT NULL, result_json text NOT NULL,
    UNIQUE(room_id,room_generation,request_id,account_id)
  )`);
  await database.query(`CREATE INDEX IF NOT EXISTS player_match_results_account_time_idx
    ON player_match_results(account_id,ended_at DESC,result_id DESC)`);
  await database.query(`CREATE TABLE IF NOT EXISTS history_participant_rosters (
    room_id text NOT NULL,room_generation bigint NOT NULL,request_id text NOT NULL,participants_json text NOT NULL,
    PRIMARY KEY(room_id,room_generation,request_id))`);
}

const finite = (value: unknown, minimum: number, maximum: number): value is number =>
  typeof value === 'number' && Number.isFinite(value) && value >= minimum && value <= maximum;
const integer = (value: unknown, minimum: number, maximum = Number.MAX_SAFE_INTEGER): value is number =>
  finite(value, minimum, maximum) && Number.isSafeInteger(value);
const text = (value: unknown, maximum: number): value is string =>
  typeof value === 'string' && value.length > 0 && value.length <= maximum;

export class HistoryService {
  constructor(private database: Database, private now: () => number = Date.now) {}

  // Persisted before host provisioning. Sources survive removal of the live
  // lobby row, so a later outbox scan does not infer a source from room names.
  async registerMatch(spec: HistorySpecification): Promise<HistorySpecification> {
    const normalized = this.normalizeSpecification(spec);
    const json = JSON.stringify(normalized), digest = createHash('sha256').update(json).digest('hex');
    await this.database.transaction(async database => {
      const inserted = await database.query<{ room_id: string }>(`INSERT INTO history_matches
        (room_id,room_generation,request_id,payload_sha256,spec_json) VALUES($1,$2,$3,$4,$5)
        ON CONFLICT(room_id,room_generation,request_id) DO NOTHING RETURNING room_id`,
      [spec.roomId, spec.roomGeneration, spec.requestId, digest, json]);
      if (!inserted.rows.length) {
        const existing = (await database.query<{ payload_sha256: string; spec_json: string }>(`SELECT payload_sha256,spec_json FROM history_matches
          WHERE room_id=$1 AND room_generation=$2 AND request_id=$3`, [spec.roomId, spec.roomGeneration, spec.requestId])).rows[0];
        if (!existing) throw new ApiError(409, 'history_match_conflict');
        if (existing.payload_sha256 !== digest) {
          const prior = JSON.parse(existing.spec_json) as HistorySpecification;
          // A previous schema omitted this immutable host permission. Upgrade
          // only when the original identity/roster/source are byte-for-byte equal.
          const withoutPermission = JSON.stringify({ ...normalized, allowSpectators: undefined });
          if (prior.allowSpectators !== undefined || normalized.allowSpectators === undefined || withoutPermission !== existing.spec_json)
            throw new ApiError(409, 'history_match_conflict');
          const upgraded = await database.query(`UPDATE history_matches SET payload_sha256=$4,spec_json=$5
            WHERE room_id=$1 AND room_generation=$2 AND request_id=$3 AND payload_sha256=$6 RETURNING room_id`,
            [spec.roomId,spec.roomGeneration,spec.requestId,digest,json,existing.payload_sha256]);
          if (!upgraded.rows.length) throw new ApiError(409, 'history_match_conflict');
        }
      }
    });
    return normalized;
  }

  async lookup(roomId: string, roomGeneration: number, requestId: string): Promise<HistorySpecification | null> {
    if (!text(roomId, 256) || !text(requestId, 256) || !integer(roomGeneration, 1, 0xffffffff))
      throw new ApiError(400, 'invalid_history_identity');
    const row = (await this.database.query<{ spec_json: string }>(`SELECT spec_json FROM history_matches
      WHERE room_id=$1 AND room_generation=$2 AND request_id=$3`, [roomId, roomGeneration, requestId])).rows[0];
    return row ? JSON.parse(row.spec_json) as HistorySpecification : null;
  }

  async registerParticipants(spec: HistorySpecification, members: HistorySpecification['members']) {
    // The original provisioning identity stays immutable. The authenticated
    // host appends later identities separately; departed players keep their own
    // frozen results even when their former AI seat is subsequently reused.
    const initial=new Map(spec.members.map(member=>[member.accountId,member]));
    if(!Array.isArray(members) || members.length<initial.size || members.length>2048 ||
        members.some(member=>!member || !text(member.accountId,128) || !text(member.nickname,32) ||
          !integer(member.playerSlot,0,spec.players-1)) || new Set(members.map(member=>member.accountId)).size!==members.length ||
        spec.mode!=='free' && members.length!==initial.size ||
        spec.members.some(member=>!members.some(value=>value.accountId===member.accountId &&
          value.playerSlot===member.playerSlot && value.nickname===member.nickname))) throw new ApiError(400,'invalid_host_participants');
    const normalized=[...spec.members,...members.filter(member=>!initial.has(member.accountId))]
      .map(member=>({accountId:member.accountId,playerSlot:member.playerSlot,nickname:member.nickname}));
    await this.database.transaction(async database=>{
      const accounts=await database.query<{id:string}>('SELECT id FROM accounts WHERE id=ANY($1)',[normalized.map(member=>member.accountId)]);
      if(accounts.rows.length!==normalized.length)throw new ApiError(400,'invalid_host_participants');
      const prior=(await database.query<{participants_json:string}>(`SELECT participants_json FROM history_participant_rosters
        WHERE room_id=$1 AND room_generation=$2 AND request_id=$3`,[spec.roomId,spec.roomGeneration,spec.requestId])).rows[0];
      if(prior) {
        const saved=JSON.parse(prior.participants_json) as HistorySpecification['members'];
        if(JSON.stringify(saved.slice(0,Math.min(saved.length,normalized.length)))!==
            JSON.stringify(normalized.slice(0,Math.min(saved.length,normalized.length))))throw new ApiError(409,'history_participants_conflict');
        if(saved.length>=normalized.length)return;
      }
      await database.query(`INSERT INTO history_participant_rosters(room_id,room_generation,request_id,participants_json)
        VALUES($1,$2,$3,$4) ON CONFLICT(room_id,room_generation,request_id) DO UPDATE SET participants_json=excluded.participants_json`,
        [spec.roomId,spec.roomGeneration,spec.requestId,JSON.stringify(normalized)]);
    });
  }
  private async participants(spec: HistorySpecification): Promise<HistorySpecification['members']> {
    const row=(await this.database.query<{participants_json:string}>(`SELECT participants_json FROM history_participant_rosters
      WHERE room_id=$1 AND room_generation=$2 AND request_id=$3`,[spec.roomId,spec.roomGeneration,spec.requestId])).rows[0];
    return row?JSON.parse(row.participants_json) as HistorySpecification['members']:spec.members;
  }

  async record(spec: HistorySpecification, result: AuthoritativePlayerResult): Promise<PlayerHistoryEntry> {
    const registered = await this.lookup(spec.roomId, spec.roomGeneration, spec.requestId);
    const authority=registered ?? spec;
    const entry = this.normalize({...authority,members:await this.participants(authority)}, result);
    const json = JSON.stringify(entry), digest = createHash('sha256').update(json).digest('hex');
    await this.database.transaction(async database => {
      const inserted = await database.query<{ result_id: string }>(`INSERT INTO player_match_results
        (result_id,room_id,room_generation,request_id,account_id,player_slot,ended_at,recorded_at,payload_sha256,result_json)
        VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)
        ON CONFLICT(room_id,room_generation,request_id,account_id) DO NOTHING RETURNING result_id`,
      [entry.id, entry.roomId, entry.roomGeneration, entry.requestId, entry.accountId, entry.playerSlot,
        entry.endedAtUnixMs, this.now(), digest, json]);
      if (!inserted.rows.length) {
        const existing = (await database.query<{ payload_sha256: string }>(`SELECT payload_sha256 FROM player_match_results
          WHERE room_id=$1 AND room_generation=$2 AND request_id=$3 AND account_id=$4`,
        [entry.roomId, entry.roomGeneration, entry.requestId, entry.accountId])).rows[0];
        if (!existing || existing.payload_sha256 !== digest) throw new ApiError(409, 'history_result_conflict');
      }
      await new RankService(this.database, this.now).award(entry, database);
      await new EconomyService(this.database, this.now).awardMatch(entry, database);
    });
    return entry;
  }

  async recordLeaderboard(spec: HistorySpecification, board: FinalLeaderboard, finalSeats?: HistorySpecification['members']): Promise<FinalLeaderboard> {
    const registered = await this.lookup(spec.roomId, spec.roomGeneration, spec.requestId);
    const authority=registered ?? this.normalizeSpecification(spec);
    const participants=await this.participants(authority);
    if(finalSeats!==undefined && (!Array.isArray(finalSeats)||finalSeats.length>authority.players||
        new Set(finalSeats.map(member=>member?.accountId)).size!==finalSeats.length||
        new Set(finalSeats.map(member=>member?.playerSlot)).size!==finalSeats.length||
        finalSeats.some(member=>!member||!integer(member.playerSlot,0,authority.players-1)||!text(member.nickname,32)||
          !participants.some(admitted=>admitted.accountId===member.accountId)||authority.mode!=='free'&&
          !participants.some(admitted=>admitted.accountId===member.accountId&&admitted.playerSlot===member.playerSlot&&admitted.nickname===member.nickname))))
      throw new ApiError(400,'invalid_host_final_seats');
    const seats=new Map((finalSeats??participants).map(member=>[member.playerSlot,member]));
    return persistLeaderboard(this.database,{...authority,members:[...seats.values()]},board,this.now());
  }

  async leaderboard(requester: Account | string, roomId: string, roomGeneration: number, requestId: string) {
    const spec = await this.lookup(roomId, roomGeneration, requestId);
    if (!spec) throw new ApiError(404, 'history_match_not_found');
    const requesterId = typeof requester === 'string' ? requester : requester.id;
    if (!(await this.participants(spec)).some(member => member.accountId === requesterId) && spec.allowSpectators !== true)
      throw new ApiError(403, 'leaderboard_forbidden');
    const row = (await this.database.query<{ board_json: string }>(`SELECT board_json FROM match_final_leaderboards
      WHERE room_id=$1 AND room_generation=$2 AND request_id=$3`, [roomId,roomGeneration,requestId])).rows[0];
    if (row) return { state: 'ready' as const, board: JSON.parse(row.board_json) as FinalLeaderboard };
    const ended = (await this.database.query(`SELECT result_id FROM player_match_results WHERE room_id=$1
      AND room_generation=$2 AND request_id=$3 AND result_json::jsonb->>'outcome'='finished' LIMIT 1`,
      [roomId,roomGeneration,requestId])).rows.length > 0;
    return { state: ended ? 'unavailable' as const : 'pending' as const, board: null };
  }

  async profile(requester: Account | string, targetId: string) {
    return this.database.transaction(async database => {
      const account = await this.authorize(database, requester, targetId);
      // Return one aggregate row instead of loading a player's entire history
      // into the business process. Detailed rows remain bounded by pagination.
      const totals = (await database.query<{
        matches: number; completed: number; departed: number; wins: number; best_rank: number | null;
        largest_mass: number | null; body_ingestions: number; eliminations: number; alive_seconds: number;
        known_bodies: number; known_alive: number;
      }>(`SELECT COUNT(*)::integer AS matches,
        (COUNT(*) FILTER(WHERE value->>'outcome'='finished'))::integer AS completed,
        (COUNT(*) FILTER(WHERE value->>'outcome'='left'))::integer AS departed,
        (COUNT(*) FILTER(WHERE value->>'outcome'='finished' AND (value->>'rank')::integer=1))::integer AS wins,
        MIN((value->>'rank')::integer) FILTER(WHERE value->>'outcome'='finished') AS best_rank,
        MAX((value->>'finalMass')::double precision) AS largest_mass,
        COALESCE(SUM((value->>'bodyIngestions')::double precision),0) AS body_ingestions,
        COALESCE(SUM((value->>'playerEliminations')::double precision),0) AS eliminations,
        COALESCE(SUM((value->>'aliveSeconds')::double precision),0) AS alive_seconds,
        (COUNT(*) FILTER(WHERE value->>'bodyIngestions' IS NOT NULL))::integer AS known_bodies,
        (COUNT(*) FILTER(WHERE value->>'aliveSeconds' IS NOT NULL))::integer AS known_alive
        FROM (SELECT result_json::jsonb AS value FROM player_match_results WHERE account_id=$1) records`, [targetId])).rows[0];
      const friends = (await database.query<{ count: number }>(`SELECT
        COUNT(DISTINCT CASE WHEN requester_id=$1 THEN addressee_id ELSE requester_id END)::integer AS count FROM friendships
        WHERE status='accepted' AND (requester_id=$1 OR addressee_id=$1)`, [targetId])).rows[0].count;
      return { accountId: account.id, username: account.username, nickname: account.nickname, friends,
        officialRank: null, rank: await new RankService(this.database, this.now).get(targetId, database), followers: null, likes: null,
        statistics: { scope: 'recorded_authoritative_matches_only', recordedMatches: totals.matches,
          completedMatches: totals.completed, departedMatches: totals.departed, wins: totals.wins,
          bestCompletedRank: totals.best_rank, largestFinalMass: totals.largest_mass,
          bodyIngestions: totals.known_bodies === totals.matches ? totals.body_ingestions : null,
          playerEliminations: totals.known_bodies === totals.matches ? totals.eliminations : null,
          aliveSeconds: totals.known_alive === totals.matches ? totals.alive_seconds : null,
          knownBodyIngestionMatches: totals.known_bodies, knownAliveTimeMatches: totals.known_alive } };
    });
  }

  async history(requester: Account | string, targetId: string, offset = 0, limit = 20) {
    if (!integer(offset, 0, 1_000_000) || !integer(limit, 1, 100)) throw new ApiError(400, 'invalid_pagination');
    return this.database.transaction(async database => {
      await this.authorize(database, requester, targetId);
      const total = (await database.query<{ count: number }>(
        'SELECT COUNT(*)::integer AS count FROM player_match_results WHERE account_id=$1', [targetId])).rows[0].count;
      const result = await database.query<{ result_json: string }>(`SELECT result_json FROM player_match_results
        WHERE account_id=$1 ORDER BY COALESCE(ended_at,recorded_at) DESC,result_id DESC OFFSET $2 LIMIT $3`, [targetId, offset, limit]);
      return { accountId: targetId, total, offset, limit,
        records: result.rows.map(row => JSON.parse(row.result_json) as PlayerHistoryEntry) };
    });
  }

  private async authorize(database: Database, requester: Account | string, targetId: string) {
    const requesterId = typeof requester === 'string' ? requester : requester.id;
    if (!text(requesterId, 256) || !text(targetId, 256)) throw new ApiError(400, 'invalid_account');
    if (requesterId !== targetId) {
      const accepted = await database.query<{ id: string }>(`SELECT id FROM friendships WHERE status='accepted'
        AND ((requester_id=$1 AND addressee_id=$2) OR (requester_id=$2 AND addressee_id=$1)) LIMIT 1`, [requesterId, targetId]);
      if (!accepted.rows.length) {
        // The social migration is initialized before history by the app. Pure
        // history consumers may not have installed it, so check catalog first.
        const installed = (await database.query<{ exists: boolean }>(`SELECT EXISTS(SELECT 1 FROM information_schema.tables
          WHERE table_name='player_social_edges') AS exists`)).rows[0].exists;
        const followed = installed ? await database.query(`SELECT actor_id FROM player_social_edges WHERE kind='follow'
          AND ((actor_id=$1 AND target_id=$2) OR (actor_id=$2 AND target_id=$1)) LIMIT 1`, [requesterId, targetId]) : { rows: [] };
        if (!followed.rows.length) throw new ApiError(403, 'profile_forbidden');
      }
    }
    const account = (await database.query<Account>('SELECT id,username,nickname FROM accounts WHERE id=$1', [targetId])).rows[0];
    if (!account) throw new ApiError(404, 'account_not_found');
    return account;
  }

  private normalize(spec: HistorySpecification, result: AuthoritativePlayerResult): PlayerHistoryEntry {
    const member = spec.members?.find(value => value.accountId === result.accountId);
    const known = result.statisticsScope === 'authoritative_player_bodies_and_alive_ticks_v1';
    if (!text(spec.roomId, 256) || !text(spec.requestId, 256) || !integer(spec.roomGeneration, 1, 0xffffffff) ||
      !integer(spec.players, 1, 64) || !['free', 'teams'].includes(spec.mode) || result.schemaVersion !== 1 ||
      result.roomId !== spec.roomId || result.roomGeneration !== spec.roomGeneration || result.requestId !== spec.requestId ||
      result.mode !== spec.mode || !member || !text(member.accountId, 256) || !text(member.nickname, 32) ||
      result.playerSlot !== member.playerSlot || !integer(result.playerSlot, 0, spec.players - 1) || result.nickname !== member.nickname ||
      !['left', 'finished'].includes(result.outcome) || result.rankScope !== (spec.mode === 'teams' ? 'team' : 'player') ||
      !integer(result.rank, 1, spec.players) || !finite(result.finalMass, 0, 480000) ||
      !finite(result.elapsedSeconds, 0, 86400) || (result.endedAtUnixMs !== null && !integer(result.endedAtUnixMs, 1)) ||
      !integer(result.tick, 0) ||
      (result.startedAtUnixMs !== null && (!integer(result.startedAtUnixMs, 1) ||
        (result.endedAtUnixMs !== null && result.startedAtUnixMs > result.endedAtUnixMs))) ||
      !['authoritative_player_bodies_and_alive_ticks_v1', 'legacy_unknown'].includes(result.statisticsScope) ||
      (known ? !integer(result.bodyIngestions, 0) || !integer(result.playerEliminations, 0, result.bodyIngestions ?? 0) ||
        !integer(result.aliveTicks, 0, result.tick) || !finite(result.aliveSeconds, 0, result.elapsedSeconds + .041) ||
        Math.abs((result.aliveTicks ?? 0) * .04 - (result.aliveSeconds ?? 0)) > .001
        : result.bodyIngestions !== null || result.playerEliminations !== null || result.aliveTicks !== null || result.aliveSeconds !== null) ||
      (spec.source !== undefined && !['matchmaking', 'custom', 'unknown'].includes(spec.source)) ||
      (spec.startedAtUnixMs != null && (!integer(spec.startedAtUnixMs, 1) ||
        (result.endedAtUnixMs !== null && spec.startedAtUnixMs > result.endedAtUnixMs))) ||
      (spec.roomName !== undefined && (typeof spec.roomName !== 'string' || spec.roomName.length > 128)))
      throw new ApiError(400, 'invalid_history_result');
    const id = createHash('sha256').update(JSON.stringify([
      spec.roomId, spec.roomGeneration, spec.requestId, member.accountId])).digest('hex');
    return { schemaVersion: 1, id, roomId: spec.roomId, roomGeneration: spec.roomGeneration, requestId: spec.requestId,
      mode: spec.mode, accountId: member.accountId, playerSlot: member.playerSlot, nickname: member.nickname,
      source: spec.source ?? 'unknown', roomName: spec.roomName ?? null, startedAtUnixMs: result.startedAtUnixMs,
      outcome: result.outcome, rank: result.rank, rankScope: result.rankScope, finalMass: result.finalMass,
      bodyIngestions: result.bodyIngestions, playerEliminations: result.playerEliminations, aliveTicks: result.aliveTicks,
      aliveSeconds: result.aliveSeconds, elapsedSeconds: result.elapsedSeconds, tick: result.tick,
      endedAtUnixMs: result.endedAtUnixMs, statisticsScope: result.statisticsScope };
  }

  private normalizeSpecification(spec: HistorySpecification): HistorySpecification {
    if (!text(spec.roomId, 256) || !text(spec.requestId, 256) || !integer(spec.roomGeneration, 1, 0xffffffff) ||
      !integer(spec.players, 1, 64) || !['free', 'teams'].includes(spec.mode) || !Array.isArray(spec.members) ||
      spec.members.length > spec.players || spec.members.some(member => !text(member.accountId, 256) ||
        !text(member.nickname, 32) || !integer(member.playerSlot, 0, spec.players - 1)) ||
      new Set(spec.members.map(member => member.accountId)).size !== spec.members.length ||
      new Set(spec.members.map(member => member.playerSlot)).size !== spec.members.length ||
      (spec.source !== undefined && !['matchmaking', 'custom', 'unknown'].includes(spec.source)) ||
      (spec.startedAtUnixMs != null && !integer(spec.startedAtUnixMs, 1)) ||
      (spec.roomName !== undefined && (typeof spec.roomName !== 'string' || spec.roomName.length > 128)) ||
      (spec.allowSpectators !== undefined && typeof spec.allowSpectators !== 'boolean'))
      throw new ApiError(400, 'invalid_history_specification');
    return { roomId: spec.roomId, roomGeneration: spec.roomGeneration, requestId: spec.requestId, mode: spec.mode,
      players: spec.players, members: [...spec.members].sort((a, b) => a.playerSlot - b.playerSlot)
        .map(member => ({ accountId: member.accountId, playerSlot: member.playerSlot, nickname: member.nickname })),
      source: spec.source ?? 'unknown', startedAtUnixMs: spec.startedAtUnixMs ?? null, roomName: spec.roomName ?? undefined,
      ...(spec.allowSpectators === undefined ? {} : { allowSpectators: spec.allowSpectators }) };
  }
}
