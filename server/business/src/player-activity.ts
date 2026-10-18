import type { Database } from './database.js';

export const ACTIVITY_WRITE_INTERVAL_MS = 30_000;
export const LONG_ABSENCE_MS = 30 * 86_400_000;

export async function ensurePlayerActivitySchema(database: Database) {
  // A new table deliberately leaves old accounts unknown. Account creation,
  // session expiry and deployment time are not evidence of their last visit.
  await database.query(`CREATE TABLE IF NOT EXISTS player_activity (
    account_id text PRIMARY KEY REFERENCES accounts(id) ON DELETE CASCADE,
    last_active_at bigint NOT NULL, returned_at bigint
  )`);
}

export type PlayerActivityView = {
  lastActiveAt: number; returnedAt: number; latestMatchAt: number; latestMatchRank: number;
};

export class PlayerActivityService {
  private lastWritten = new Map<string, number>();
  private pending = new Map<string, Promise<void>>();
  constructor(private database: Database, private now: () => number = Date.now) {}

  async touch(accountId: string, force = false): Promise<void> {
    const pending = this.pending.get(accountId);
    if (pending) await pending;
    const now = this.now(), previous = this.lastWritten.get(accountId);
    if (!force && previous !== undefined && now - previous < ACTIVITY_WRITE_INTERVAL_MS) return;
    const write = this.persist(accountId, now, force);
    this.pending.set(accountId, write);
    try {
      await write;
      // This is only a bounded write-coalescing cache, never the source of
      // displayed timestamps. SQL also coalesces writes across restarts.
      if (this.lastWritten.size >= 8192 && !this.lastWritten.has(accountId))
        this.lastWritten.delete(this.lastWritten.keys().next().value!);
      this.lastWritten.set(accountId, now);
    } finally {
      if (this.pending.get(accountId) === write) this.pending.delete(accountId);
    }
  }

  private async persist(accountId: string, now: number, force: boolean) {
    await this.database.query(`INSERT INTO player_activity(account_id,last_active_at) VALUES($1,$2)
      ON CONFLICT(account_id) DO UPDATE SET
        returned_at=CASE WHEN EXCLUDED.last_active_at-player_activity.last_active_at >= $3
          THEN EXCLUDED.last_active_at ELSE player_activity.returned_at END,
        last_active_at=EXCLUDED.last_active_at
      WHERE EXCLUDED.last_active_at>player_activity.last_active_at
        AND ($4::boolean OR EXCLUDED.last_active_at-player_activity.last_active_at >= $5)`,
    [accountId,now,LONG_ABSENCE_MS,force,ACTIVITY_WRITE_INTERVAL_MS]);
  }

  async withActivity<T extends {accountId: string}>(players: T[], asOf = this.now()): Promise<(T & PlayerActivityView)[]> {
    if (!players.length) return [];
    // One bounded batch for the displayed page; the existing account/time
    // index picks each latest *finished* authority result. Departures and
    // unknown dates cannot masquerade as a recent placement.
    const rows = (await this.database.query<{account_id:string;last_active_at:string|number|null;
      returned_at:string|number|null;latest_match_at:string|number|null;latest_match_rank:number|null}>(`
      SELECT ids.account_id,p.last_active_at,p.returned_at,r.ended_at AS latest_match_at,
        (r.result_json::jsonb->>'rank')::integer AS latest_match_rank
      FROM unnest($1::text[]) AS ids(account_id)
      LEFT JOIN player_activity p ON p.account_id=ids.account_id
      LEFT JOIN LATERAL (
        SELECT ended_at,result_json FROM player_match_results
        WHERE account_id=ids.account_id AND ended_at IS NOT NULL AND ended_at<=$2
          AND result_json::jsonb->>'outcome'='finished'
        ORDER BY ended_at DESC,result_id DESC LIMIT 1
      ) r ON true`, [[...new Set(players.map(player=>player.accountId))],asOf])).rows;
    const byId = new Map(rows.map(row=>[row.account_id,row]));
    return players.map(player=>{
      const row=byId.get(player.accountId);
      return {...player,lastActiveAt:Number(row?.last_active_at??0),returnedAt:Number(row?.returned_at??0),
        latestMatchAt:Number(row?.latest_match_at??0),latestMatchRank:Number(row?.latest_match_rank??0)};
    });
  }
}
