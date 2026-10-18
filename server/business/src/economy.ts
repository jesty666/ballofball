import { ApiError } from './auth.js';
import type { Database } from './database.js';
import { describeRank, legacyStarSql, migrateV2Points } from './rank-policy.js';

export const CURRENCY_NAME='星豆';
const OFFSET=8*3600000;
export function seasonAt(now:number) {
  const d=new Date(now+OFFSET),year=d.getUTCFullYear(),month=d.getUTCMonth()-(d.getUTCDate()<15?1:0);
  const start=Date.UTC(year,month,15)-OFFSET,end=Date.UTC(year,month+1,15)-OFFSET;
  const date=new Date(start+OFFSET),id=date.toISOString().slice(0,7);
  return {id,startsAt:start,endsAt:end,label:`${date.getUTCFullYear()}年${date.getUTCMonth()+1}月赛季`};
}
export function seasonReward(points:number) {
  const r=describeRank(points);
  return [500,800,1300,2000,3500,5500,8000,12000][r.tierIndex]+(r.supergodStage?2000*(r.supergodStage-1)+Math.min(r.stars,1000)*10:0);
}
export type SeasonRankRow={account_id:string;season_id:string;starts_at:number|string;ends_at:number|string;
  points:number|string;peak_points:number|string;settled_at:number|string|null};
export type RewardResult={roomId:string;roomGeneration:number;requestId:string;accountId:string;mode:string;source:string;
  outcome:string;rank:number;endedAtUnixMs?:number|null};
export const matchKey=(r:RewardResult)=>JSON.stringify([r.roomId,r.roomGeneration,r.requestId,r.accountId]);

export async function ensureEconomySchema(db:Database) {
  await db.query(`CREATE TABLE IF NOT EXISTS game_economy_policy(name text PRIMARY KEY,activated_at bigint NOT NULL)`);
  await db.query(`CREATE TABLE IF NOT EXISTS player_wallets(account_id text PRIMARY KEY REFERENCES accounts(id),
    balance bigint NOT NULL DEFAULT 0 CHECK(balance BETWEEN 0 AND 9007199254740991))`);
  await db.query(`CREATE TABLE IF NOT EXISTS player_currency_ledger(entry_id text PRIMARY KEY,account_id text NOT NULL REFERENCES accounts(id),
    delta bigint NOT NULL CHECK(delta<>0),balance_after bigint NOT NULL CHECK(balance_after>=0),reason text NOT NULL,
    details_json text NOT NULL,recorded_at bigint NOT NULL)`);
  await db.query('CREATE INDEX IF NOT EXISTS currency_account_idx ON player_currency_ledger(account_id,recorded_at DESC)');
  await db.query(`CREATE TABLE IF NOT EXISTS player_rank_seasons(account_id text NOT NULL REFERENCES accounts(id),season_id text NOT NULL,
    starts_at bigint NOT NULL,ends_at bigint NOT NULL,points bigint NOT NULL CHECK(points>=0),peak_points bigint NOT NULL CHECK(peak_points>=points),
    settled_at bigint,reward integer,acknowledged_at bigint,PRIMARY KEY(account_id,season_id))`);
  await db.query('CREATE INDEX IF NOT EXISTS rank_season_current_idx ON player_rank_seasons(season_id,points DESC,account_id)');
  await db.query(`CREATE TABLE IF NOT EXISTS match_rank_settlements(match_key text PRIMARY KEY,account_id text NOT NULL REFERENCES accounts(id),
    season_id text NOT NULL,stars_awarded integer NOT NULL,before_json text NOT NULL,after_json text NOT NULL)`);
  await db.query('ALTER TABLE player_rank_awards ADD COLUMN IF NOT EXISTS season_id text');
  await db.query('ALTER TABLE player_rank_awards ALTER COLUMN before_points TYPE bigint');
  await db.query('ALTER TABLE player_rank_awards ALTER COLUMN after_points TYPE bigint');
}

export class EconomyService {
  constructor(private database:Database,private now:()=>number=Date.now) {}
  async initialize(database=this.database):Promise<void> {
    if(database===this.database&&!database.inTransaction)return database.transaction(db=>this.initialize(db));
    if((await database.query("SELECT name FROM game_economy_policy WHERE name='rank_seasons_v3'")).rows.length)return;
    const season=seasonAt(this.now());
    const inserted=await database.query(`INSERT INTO game_economy_policy(name,activated_at) VALUES('rank_seasons_v3',$1)
      ON CONFLICT DO NOTHING RETURNING name`,[this.now()]);
    if(!inserted.rows.length)return;
    const rows=(await database.query<{id:string;points:string}>(`SELECT a.id,${legacyStarSql('r')} AS points FROM accounts a
      LEFT JOIN player_rank_awards r ON r.account_id=a.id GROUP BY a.id ORDER BY a.id`)).rows;
    for(const row of rows) {
      const points=migrateV2Points(Number(row.points));
      await database.query(`INSERT INTO player_rank_seasons(account_id,season_id,starts_at,ends_at,points,peak_points)
        VALUES($1,$2,$3,$4,$5,$5) ON CONFLICT DO NOTHING`,[row.id,season.id,season.startsAt,season.endsAt,points]);
    }
  }
  async current(accountId:string,database:Database):Promise<SeasonRankRow> {
    await this.initialize(database);
    // All rank/wallet/purchase operations use this account lock in the same order.
    if(!(await database.query('SELECT id FROM accounts WHERE id=$1 FOR UPDATE',[accountId])).rows.length)
      throw new ApiError(404,'account_not_found');
    const now=this.now(),season=seasonAt(now);
    const pending=(await database.query<SeasonRankRow>(`SELECT * FROM player_rank_seasons WHERE account_id=$1
      AND ends_at<=$2 AND settled_at IS NULL ORDER BY starts_at`,[accountId,now])).rows;
    for(const row of pending) {
      const reward=seasonReward(Number(row.peak_points));
      await this.change(accountId,`season:${row.season_id}:${accountId}`,reward,'season',
        {seasonId:row.season_id,rank:describeRank(Number(row.peak_points))},database);
      await database.query(`UPDATE player_rank_seasons SET settled_at=$3,reward=$4 WHERE account_id=$1 AND season_id=$2`,
        [accountId,row.season_id,now,reward]);
    }
    await database.query(`INSERT INTO player_rank_seasons(account_id,season_id,starts_at,ends_at,points,peak_points)
      VALUES($1,$2,$3,$4,0,0) ON CONFLICT DO NOTHING`,[accountId,season.id,season.startsAt,season.endsAt]);
    return (await database.query<SeasonRankRow>('SELECT * FROM player_rank_seasons WHERE account_id=$1 AND season_id=$2',[accountId,season.id])).rows[0];
  }
  // Caller holds the account row lock. Ledger keys and balances commit together.
  async change(accountId:string,id:string,delta:number,reason:string,details:object,db:Database) {
    const prior=(await db.query<{delta:string}>('SELECT delta FROM player_currency_ledger WHERE entry_id=$1',[id])).rows[0];
    if(prior)return false;
    if(!Number.isSafeInteger(delta)||delta===0)throw new Error('invalid_currency_delta');
    await db.query('INSERT INTO player_wallets(account_id,balance) VALUES($1,0) ON CONFLICT DO NOTHING',[accountId]);
    const updated=(await db.query<{balance:string}>(`UPDATE player_wallets SET balance=balance+$2
      WHERE account_id=$1 AND balance+$2 BETWEEN 0 AND 9007199254740991 RETURNING balance`,[accountId,delta])).rows[0];
    if(!updated)throw new ApiError(409,'insufficient_star_beans');
    await db.query(`INSERT INTO player_currency_ledger(entry_id,account_id,delta,balance_after,reason,details_json,recorded_at)
      VALUES($1,$2,$3,$4,$5,$6,$7)`,[id,accountId,delta,Number(updated.balance),reason,JSON.stringify(details),this.now()]);
    return true;
  }
  async wallet(accountId:string,database=this.database):Promise<{
    currency:string;balance:number;rank:ReturnType<typeof describeRank>;season:ReturnType<typeof seasonAt>;seasonRewards:{seasonId:string;amount:number;rank:ReturnType<typeof describeRank>;settledAt:number}[];
  }> {
    if(database===this.database&&!database.inTransaction)return database.transaction(db=>this.wallet(accountId,db));
    const rankRow=await this.current(accountId,database);
    const balance=(await database.query<{balance:string}>('SELECT balance FROM player_wallets WHERE account_id=$1',[accountId])).rows[0];
    const pending=(await database.query<{season_id:string;reward:number;peak_points:string;settled_at:string}>(`SELECT season_id,reward,peak_points,settled_at
      FROM player_rank_seasons WHERE account_id=$1 AND settled_at IS NOT NULL AND acknowledged_at IS NULL ORDER BY starts_at DESC LIMIT 24`,[accountId])).rows;
    return {currency:CURRENCY_NAME,balance:Number(balance?.balance??0),rank:{...describeRank(Number(rankRow.points)),seasonId:rankRow.season_id},season:seasonAt(this.now()),seasonRewards:pending.map(row=>({
      seasonId:row.season_id,amount:row.reward,rank:describeRank(Number(row.peak_points)),settledAt:Number(row.settled_at)}))};
  }
  async acknowledge(accountId:string,seasonId:string) {
    if(!/^\d{4}-\d{2}$/.test(seasonId))throw new ApiError(400,'invalid_season');
    return this.database.transaction(async db=>{
      await this.current(accountId,db);
      await db.query(`UPDATE player_rank_seasons SET acknowledged_at=$3 WHERE account_id=$1 AND season_id=$2 AND settled_at IS NOT NULL
        AND acknowledged_at IS NULL`,[accountId,seasonId,this.now()]);
      return this.wallet(accountId,db);
    });
  }
  async awardMatch(result:RewardResult,db:Database) {
    if(result.outcome!=='finished'||result.source!=='matchmaking'||!['free','teams'].includes(result.mode))return 0;
    const policy=(await db.query<{activated_at:string}>("SELECT activated_at FROM game_economy_policy WHERE name='rank_seasons_v3'")).rows[0];
    // No retroactive currency farming from a historical outbox replay.
    if(!result.endedAtUnixMs||result.endedAtUnixMs<Number(policy?.activated_at??this.now()))return 0;
    await this.current(result.accountId,db);
    const bonuses=result.mode==='teams'?[100,70,40,40]:[100,70,70,40,40,40,40,40,40,40];
    const amount=60+(bonuses[result.rank-1]??0);
    return await this.change(result.accountId,'match:'+matchKey(result),amount,'match',
      {roomId:result.roomId,roomGeneration:result.roomGeneration,requestId:result.requestId,rank:result.rank,mode:result.mode},db)?amount:0;
  }
  async matchReward(accountId:string,roomId:string,roomGeneration:number,requestId:string) {
    const row=(await this.database.query<{delta:string}>(`SELECT delta FROM player_currency_ledger WHERE entry_id=$1 AND account_id=$2`,
      ['match:'+matchKey({accountId,roomId,roomGeneration,requestId} as RewardResult),accountId])).rows[0];
    return {currency:CURRENCY_NAME,amount:Number(row?.delta??0)};
  }
  async reconcileClosedSeason(accountId:string,seasonId:string,db:Database) {
    const row=(await db.query<SeasonRankRow & {reward:number|null}>('SELECT * FROM player_rank_seasons WHERE account_id=$1 AND season_id=$2',[accountId,seasonId])).rows[0];
    if(!row||Number(row.ends_at)>this.now())return;
    if(row.settled_at===null){await this.current(accountId,db);return;}
    const total=seasonReward(Number(row.peak_points)),extra=total-(row.reward??0);
    if(extra<=0)return;
    await this.change(accountId,`season-adjust:${seasonId}:${accountId}:${row.peak_points}`,extra,'season_adjustment',
      {seasonId,rank:describeRank(Number(row.peak_points))},db);
    await db.query('UPDATE player_rank_seasons SET reward=$3,acknowledged_at=NULL WHERE account_id=$1 AND season_id=$2',[accountId,seasonId,total]);
  }
  async rolloverAll() {
    await this.initialize();
    const rows=(await this.database.query<{account_id:string}>(`SELECT DISTINCT account_id FROM player_rank_seasons
      WHERE ends_at<=$1 AND settled_at IS NULL ORDER BY account_id`,[this.now()])).rows;
    for(const row of rows)await this.database.transaction(db=>this.current(row.account_id,db));
  }
}
