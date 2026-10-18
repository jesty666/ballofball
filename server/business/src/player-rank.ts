import { createHash } from 'node:crypto';
import { ApiError } from './auth.js';
import type { Database } from './database.js';
import { describeRank, describeRankV2, RankRules, rankPromoted, type PlayerRank } from './rank-policy.js';
import { EconomyService, ensureEconomySchema, matchKey, seasonAt, type RewardResult } from './economy.js';
export { describeRank, RankRules, type PlayerRank } from './rank-policy.js';
export type RankedPlayer={position:number;accountId:string;username:string;nickname:string;rankPoints:number;rankLabel:string;rank:PlayerRank};
export async function ensureRankSchema(database: Database) {
  await database.query(`CREATE TABLE IF NOT EXISTS player_rank_awards (
    award_id text PRIMARY KEY, account_id text NOT NULL REFERENCES accounts(id),
    room_id text NOT NULL, room_generation bigint NOT NULL, request_id text NOT NULL,
    points integer NOT NULL CHECK(points>0), rules_version integer NOT NULL, recorded_at bigint NOT NULL,
    UNIQUE(room_id,room_generation,request_id,account_id)
  )`);
  await database.query('CREATE INDEX IF NOT EXISTS player_rank_awards_account_idx ON player_rank_awards(account_id)');
  await database.query('ALTER TABLE player_rank_awards ADD COLUMN IF NOT EXISTS before_points integer');
  await database.query('ALTER TABLE player_rank_awards ADD COLUMN IF NOT EXISTS after_points integer');
  await ensureEconomySchema(database);
}

export class RankService {
  private economy:EconomyService;
  constructor(private database:Database,private now:()=>number=Date.now) {this.economy=new EconomyService(database,now);}
  async get(accountId:string,database=this.database):Promise<PlayerRank> {
    if(database===this.database&&!database.inTransaction)return database.transaction(db=>this.get(accountId,db));
    const row=await this.economy.current(accountId,database);
    return {...describeRank(Number(row.points)),seasonId:row.season_id};
  }
  async highest(accountIds:string[],database=this.database):Promise<PlayerRank> {
    const ids=[...new Set(accountIds)].sort();
    if(!ids.length)throw new ApiError(503,'rank_unavailable');
    if(database===this.database&&!database.inTransaction)return database.transaction(db=>this.highest(ids,db));
    const found=(await database.query('SELECT id FROM accounts WHERE id=ANY($1::text[])',[ids])).rows;
    if(found.length!==ids.length)throw new ApiError(503,'rank_unavailable');
    const ranks=[];for(const id of ids)ranks.push(await this.get(id,database));
    return ranks.reduce((a,b)=>a.points>=b.points?a:b);
  }
  async matchChange(accountId:string,roomId:string,generation:number,requestId:string) {
    const saved=(await this.database.query<{stars_awarded:number;before_json:string;after_json:string}>(
      'SELECT * FROM match_rank_settlements WHERE match_key=$1 AND account_id=$2',
      [matchKey({accountId,roomId,roomGeneration:generation,requestId} as RewardResult),accountId])).rows[0];
    if(saved) {
      const before=JSON.parse(saved.before_json) as PlayerRank,after=JSON.parse(saved.after_json) as PlayerRank;
      return {known:true,starsAwarded:saved.stars_awarded,before,after,promoted:rankPromoted(before,after)};
    }
    const old=(await this.database.query<{points:number;rules_version:number;before_points:number|null;after_points:number|null}>(
      `SELECT points,rules_version,before_points,after_points FROM player_rank_awards
       WHERE account_id=$1 AND room_id=$2 AND room_generation=$3 AND request_id=$4`,[accountId,roomId,generation,requestId])).rows[0];
    if(old?.rules_version===2&&old.before_points!==null&&old.after_points!==null) {
      const before=describeRankV2(old.before_points),after=describeRankV2(old.after_points);
      return {known:true,starsAwarded:old.points,before,after,promoted:rankPromoted(before,after)};
    }
    return {known:false,starsAwarded:0,before:null,after:await this.get(accountId),promoted:false};
  }
  async leaderboard(offset=0,limit=20):Promise<{offset:number;limit:number;total:number;players:RankedPlayer[]}> {
    if(!Number.isSafeInteger(offset)||offset<0||offset>1000000||!Number.isSafeInteger(limit)||limit<1||limit>20)
      throw new ApiError(400,'invalid_rank_pagination');
    await this.economy.rolloverAll();
    return this.database.transaction(async db=>{
      const season=seasonAt(this.now()),count=(await db.query<{count:string}>('SELECT count(*) AS count FROM accounts')).rows[0];
      const rows=(await db.query<{id:string;username:string;nickname:string;points:string}>(`SELECT a.id,a.username,a.nickname,COALESCE(s.points,0) AS points
        FROM accounts a LEFT JOIN player_rank_seasons s ON s.account_id=a.id AND s.season_id=$1
        ORDER BY points DESC,a.id ASC OFFSET $2 LIMIT $3`,[season.id,offset,limit])).rows;
      return {offset,limit,total:Number(count.count),players:rows.map((row,i)=>{
        const rank={...describeRank(Number(row.points)),seasonId:season.id};
        return {position:offset+i+1,accountId:row.id,username:row.username,nickname:row.nickname,rankPoints:rank.points,rankLabel:rank.label,rank};
      })};
    });
  }
  // Called in the authority-result transaction. Results ending before a reset
  // cannot advance the new season; their history and wallet credit remain durable.
  async award(result:RewardResult,database=this.database):Promise<number> {
    if(database===this.database&&!database.inTransaction)return database.transaction(db=>this.award(result,db));
    if(result.source!=='matchmaking'||result.outcome!=='finished')return 0;
    const limits=result.mode==='free'?RankRules.freeThrough:result.mode==='teams'?RankRules.teamsThrough:null;
    if(!limits||!Number.isSafeInteger(result.rank)||result.rank<1)return 0;
    let before=await this.get(result.accountId,database);const key=matchKey(result);
    if((await database.query('SELECT match_key FROM match_rank_settlements WHERE match_key=$1',[key])).rows.length)return 0;
    if((await database.query(`SELECT award_id FROM player_rank_awards WHERE account_id=$1 AND room_id=$2 AND room_generation=$3 AND request_id=$4`,
      [result.accountId,result.roomId,result.roomGeneration,result.requestId])).rows.length)return 0;
    const policy=(await database.query<{activated_at:string}>("SELECT activated_at FROM game_economy_policy WHERE name='rank_seasons_v3'")).rows[0];
    if(result.endedAtUnixMs===null || result.endedAtUnixMs!==undefined&&result.endedAtUnixMs<Number(policy.activated_at))return 0;
    if(result.endedAtUnixMs!==undefined&&result.endedAtUnixMs!==null&&seasonAt(result.endedAtUnixMs).id!==before.seasonId) {
      const season=seasonAt(result.endedAtUnixMs);
      if(season.startsAt>this.now())return 0;
      await database.query(`INSERT INTO player_rank_seasons(account_id,season_id,starts_at,ends_at,points,peak_points)
        VALUES($1,$2,$3,$4,0,0) ON CONFLICT DO NOTHING`,[result.accountId,season.id,season.startsAt,season.endsAt]);
      const old=(await database.query<{points:string}>('SELECT points FROM player_rank_seasons WHERE account_id=$1 AND season_id=$2',[result.accountId,season.id])).rows[0];
      before={...describeRank(Number(old.points)),seasonId:season.id};
    }
    const points=result.rank<=limits[before.tierIndex]?1:0;
    const after={...describeRank(before.points+points),seasonId:before.seasonId};
    if(points) {
      const id=createHash('sha256').update(key).digest('hex');
      await database.query(`INSERT INTO player_rank_awards(award_id,account_id,room_id,room_generation,request_id,points,rules_version,recorded_at,before_points,after_points,season_id)
        VALUES($1,$2,$3,$4,$5,$6,3,$7,$8,$9,$10)`,[id,result.accountId,result.roomId,result.roomGeneration,result.requestId,points,this.now(),before.points,after.points,before.seasonId]);
      await database.query(`UPDATE player_rank_seasons SET points=$3,peak_points=GREATEST(peak_points,$3) WHERE account_id=$1 AND season_id=$2`,
        [result.accountId,before.seasonId,after.points]);
    }
    await database.query(`INSERT INTO match_rank_settlements(match_key,account_id,season_id,stars_awarded,before_json,after_json)
      VALUES($1,$2,$3,$4,$5,$6)`,[key,result.accountId,before.seasonId,points,JSON.stringify(before),JSON.stringify(after)]);
    await this.economy.reconcileClosedSeason(result.accountId,before.seasonId!,database);
    return points;
  }
  // v1/v2 migration is a single snapshot; never replay old history into a new season.
  async backfillRecordedResults() {await this.economy.initialize();return 0;}
}
