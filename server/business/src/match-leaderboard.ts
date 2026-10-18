import { createHash } from 'node:crypto';
import { ApiError } from './auth.js';
import type { Database } from './database.js';
import type { HistorySpecification } from './player-history.js';
export type FinalLeaderboardRow = { accountId: string | null; playerSlot: number; nickname: string; teamId: number;
  isAi: boolean; rank: number; finalMass: number; bodyIngestions: number | null; playerEliminations: number | null;
  aliveTicks: number | null; aliveSeconds: number | null;
  statisticsScope: 'authoritative_player_bodies_and_alive_ticks_v1' | 'legacy_unknown' };
export type FinalLeaderboard = { schemaVersion: 1; roomId: string; roomGeneration: number; requestId: string;
  mode: 'free' | 'teams'; phase: 'finished'; tick: number; elapsedSeconds: number; endedAtUnixMs: number | null;
  rankScope: 'player' | 'team'; rows: FinalLeaderboardRow[]; teams: { teamId: number; rank: number; finalMass: number }[] };
const finite = (x: unknown, min: number, max: number): x is number => typeof x === 'number' && Number.isFinite(x) && x >= min && x <= max;
const integer = (x: unknown, min = 0, max = Number.MAX_SAFE_INTEGER): x is number => finite(x,min,max) && Number.isSafeInteger(x);
export async function ensureLeaderboardSchema(database: Database) {
  await database.query(`CREATE TABLE IF NOT EXISTS match_final_leaderboards (
    room_id text NOT NULL,room_generation bigint NOT NULL,request_id text NOT NULL,
    payload_sha256 text NOT NULL,board_json text NOT NULL,recorded_at bigint NOT NULL,
    PRIMARY KEY(room_id,room_generation,request_id)
  )`);
}
export function normalizeLeaderboard(spec: HistorySpecification, value: FinalLeaderboard): FinalLeaderboard {
  const invalid = () => { throw new ApiError(400, 'invalid_final_leaderboard'); };
  if (!value || value.schemaVersion !== 1 || value.roomId !== spec.roomId || value.roomGeneration !== spec.roomGeneration ||
    value.requestId !== spec.requestId || value.mode !== spec.mode || value.phase !== 'finished' ||
    value.rankScope !== (spec.mode === 'teams' ? 'team' : 'player') || !integer(value.tick,1,2_160_000) ||
    !finite(value.elapsedSeconds,0,86400) || Math.abs(value.tick * .04 - value.elapsedSeconds) > .01 ||
    (value.endedAtUnixMs !== null && !integer(value.endedAtUnixMs,1)) ||
    !Array.isArray(value.rows) || value.rows.length !== spec.players || !Array.isArray(value.teams)) invalid();
  const members = new Map(spec.members.map(member => [member.playerSlot,member]));
  const seen = new Set<number>();
  const rows: FinalLeaderboardRow[] = [];
  for (const row of value.rows) {
    const member = members.get(row.playerSlot), known = row.statisticsScope === 'authoritative_player_bodies_and_alive_ticks_v1';
    if (!integer(row.playerSlot,0,spec.players-1) || seen.has(row.playerSlot) || typeof row.isAi !== 'boolean' ||
      row.accountId !== (member?.accountId ?? null) || row.nickname !== (member?.nickname ?? `球友${row.playerSlot+1}`) ||
      (!member && !row.isAi) || row.teamId !== (spec.mode === 'teams' ? Math.floor(row.playerSlot/5)+1 : 0) ||
      !integer(row.rank,1,spec.mode === 'teams' ? Math.ceil(spec.players/5) : spec.players) || !finite(row.finalMass,0,480000) ||
      !['authoritative_player_bodies_and_alive_ticks_v1','legacy_unknown'].includes(row.statisticsScope) ||
      (known ? !integer(row.bodyIngestions) || !integer(row.playerEliminations,0,row.bodyIngestions ?? 0) ||
        !integer(row.aliveTicks,0,value.tick) || !finite(row.aliveSeconds,0,value.elapsedSeconds+.041) ||
        Math.abs((row.aliveTicks ?? 0)*.04-(row.aliveSeconds ?? 0))>.001 : row.bodyIngestions !== null ||
        row.playerEliminations !== null || row.aliveTicks !== null || row.aliveSeconds !== null)) invalid();
    seen.add(row.playerSlot);
    rows.push({ accountId: row.accountId,playerSlot:row.playerSlot,nickname:row.nickname,teamId:row.teamId,isAi:row.isAi,
      rank:row.rank,finalMass:row.finalMass,bodyIngestions:row.bodyIngestions,playerEliminations:row.playerEliminations,
      aliveTicks:row.aliveTicks,aliveSeconds:row.aliveSeconds,statisticsScope:row.statisticsScope });
  }
  const sums = new Map<number,number>();
  for (const row of rows) sums.set(row.teamId,(sums.get(row.teamId) ?? 0)+row.finalMass);
  const teams = spec.mode === 'teams' ? [...sums].map(([teamId, finalMass]) => {
    const actual = value.teams.find(team=>team.teamId===teamId);
    // The host sums float32 fragment masses in simulation order. Adding the
    // rounded player totals in JS has a slightly different rounding path.
    if (!actual || !integer(actual.rank,1,sums.size) || !finite(actual.finalMass,0,2_400_000) ||
      Math.abs(actual.finalMass-finalMass)>Math.max(.05,finalMass*1e-5)) invalid();
    return {teamId,finalMass:actual!.finalMass,rank:actual!.rank};
  }).sort((a,b)=>a.rank-b.rank||a.teamId-b.teamId) : [];
  if (value.teams.length !== teams.length) invalid();
  for (const team of teams) if (team.rank !== 1+teams.filter(other=>other.finalMass>team.finalMass).length) invalid();
  for (const row of rows) {
    const rank = spec.mode === 'teams' ? teams.find(team=>team.teamId===row.teamId)!.rank :
      1+rows.filter(other=>other.finalMass>row.finalMass).length;
    if (row.rank !== rank) invalid();
  }
  return { schemaVersion:1,roomId:spec.roomId,roomGeneration:spec.roomGeneration,requestId:spec.requestId,mode:spec.mode,
    phase:'finished',tick:value.tick,elapsedSeconds:value.elapsedSeconds,endedAtUnixMs:value.endedAtUnixMs,rankScope:value.rankScope,
    rows:rows.sort((a,b)=>a.rank-b.rank||b.finalMass-a.finalMass||a.playerSlot-b.playerSlot),teams };
}
export async function persistLeaderboard(database: Database, spec: HistorySpecification, board: FinalLeaderboard, now: number) {
  const normalized = normalizeLeaderboard(spec,board), json = JSON.stringify(normalized);
  const digest = createHash('sha256').update(json).digest('hex');
  await database.transaction(async transaction => {
    const inserted = await transaction.query(`INSERT INTO match_final_leaderboards
      (room_id,room_generation,request_id,payload_sha256,board_json,recorded_at) VALUES($1,$2,$3,$4,$5,$6)
      ON CONFLICT(room_id,room_generation,request_id) DO NOTHING RETURNING room_id`,
    [spec.roomId,spec.roomGeneration,spec.requestId,digest,json,now]);
    if (!inserted.rows.length) {
      const row = (await transaction.query<{ payload_sha256:string }>(`SELECT payload_sha256 FROM match_final_leaderboards
        WHERE room_id=$1 AND room_generation=$2 AND request_id=$3`,[spec.roomId,spec.roomGeneration,spec.requestId])).rows[0];
      if (!row || row.payload_sha256!==digest) throw new ApiError(409,'final_leaderboard_conflict');
    }
  });
  return normalized;
}
