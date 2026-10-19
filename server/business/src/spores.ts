import { ApiError } from './auth.js';
import type { Database } from './database.js';
import { SPORES } from './spore-catalog.js';
import { ALL_SPORES,SPORE_CATEGORIES,type SporeView,type SporeDefinition } from './spore-library.js';
import { SPORE_PRICES } from './spore-shop.js';
import { EconomyService } from './economy.js';
import { RankService } from './player-rank.js';

const KING_MATCHA_MOOSE_ID=6152;

export async function ensureSporeSchema(database: Database) {
  await database.query(`CREATE TABLE IF NOT EXISTS player_spore_grants (
    account_id text NOT NULL REFERENCES accounts(id),spore_id integer NOT NULL CHECK(spore_id BETWEEN 5 AND 47),
    granted_at bigint NOT NULL,PRIMARY KEY(account_id,spore_id))`);
  await database.query(`CREATE TABLE IF NOT EXISTS player_spore_loadouts (
    account_id text PRIMARY KEY REFERENCES accounts(id),spore_id integer NOT NULL CHECK(spore_id BETWEEN 0 AND 47))`);
  // Catalog IDs are append-only. Widen both old checks atomically without
  // rebuilding inventories, granting rewards or changing equipped IDs.
  await database.transaction(async db => {
    await db.query('ALTER TABLE player_spore_grants DROP CONSTRAINT IF EXISTS player_spore_grants_spore_id_check');
    await db.query(`ALTER TABLE player_spore_grants ADD CONSTRAINT player_spore_grants_spore_id_check CHECK(spore_id BETWEEN 5 AND ${ALL_SPORES.length-1})`);
    await db.query('ALTER TABLE player_spore_loadouts DROP CONSTRAINT IF EXISTS player_spore_loadouts_spore_id_check');
    await db.query(`ALTER TABLE player_spore_loadouts ADD CONSTRAINT player_spore_loadouts_spore_id_check CHECK(spore_id BETWEEN 0 AND ${ALL_SPORES.length-1})`);
  });
  await new SporeService(database).preserveShopTasks();
}

export class SporeService {
  constructor(private database: Database, private now: () => number = Date.now) {}

  async preserveShopTasks() {
    await this.database.transaction(async db=>{
      if((await db.query("SELECT name FROM game_economy_policy WHERE name='spore_shop_v1'")).rows.length)return;
      const marker=await db.query("INSERT INTO game_economy_policy(name,activated_at) VALUES('spore_shop_v1',$1) ON CONFLICT DO NOTHING RETURNING name",[this.now()]);
      if(!marker.rows.length)return;
      const ids=(await db.query<{id:string}>('SELECT id FROM accounts ORDER BY id')).rows;
      for(const row of ids)await this.read(row.id,db,true);
    });
  }

  private async read(accountId: string, database: Database,legacyShopTasks=false,view?:SporeView) {
    const wallet=await new EconomyService(this.database,this.now).wallet(accountId,database);
    const rank=await new RankService(this.database,this.now).get(accountId,database);
    // One aggregate over immutable, deduplicated, authenticated room results.
    // No client-supplied task counters; custom/unfinished/legacy unknown sources
    // cannot farm these rewards. Existing qualifying history counts on upgrade.
    const stats = (await database.query<Record<string, number>>(`SELECT
      COUNT(*)::double precision AS matches,
      COUNT(*) FILTER(WHERE j->>'mode'='teams')::double precision AS teams,
      COUNT(*) FILTER(WHERE j->>'mode'='free' AND j->>'rank'='1')::double precision AS "freeWins",
      COUNT(*) FILTER(WHERE j->>'mode'='teams' AND j->>'rank'='1')::double precision AS "teamWins",
      COALESCE(SUM(CASE WHEN j->>'statisticsScope'='authoritative_player_bodies_and_alive_ticks_v1'
        THEN COALESCE((j->>'bodyIngestions')::bigint,0) ELSE 0 END),0)::double precision AS ingestions,
      COALESCE(SUM(CASE WHEN j->>'statisticsScope'='authoritative_player_bodies_and_alive_ticks_v1'
        THEN COALESCE((j->>'playerEliminations')::bigint,0) ELSE 0 END),0)::double precision AS eliminations,
      COALESCE(SUM(CASE WHEN j->>'statisticsScope'='authoritative_player_bodies_and_alive_ticks_v1'
        THEN COALESCE((j->>'aliveSeconds')::double precision,0) ELSE 0 END),0)::double precision AS "aliveSeconds"
      FROM (SELECT result_json::jsonb AS j FROM player_match_results WHERE account_id=$1) r
      WHERE j->>'source'='matchmaking' AND j->>'outcome'='finished'`, [accountId])).rows[0];
    stats.rankKing=rank.tierIndex>=6?1:0;
    const eligible:number[] = SPORES.filter(s => s.id >= 5 && (legacyShopTasks || !SPORE_PRICES[s.id]) && (stats[s.metric] ?? 0) >= s.target).map(s => s.id);
    if(rank.tierIndex>=6)eligible.push(KING_MATCHA_MOOSE_ID);
    if (eligible.length) await database.query(`INSERT INTO player_spore_grants(account_id,spore_id,granted_at)
      SELECT $1,unnest($2::integer[]),$3 ON CONFLICT DO NOTHING`, [accountId,eligible,this.now()]);
    const owned = new Set((await database.query<{spore_id:number}>(
      'SELECT spore_id FROM player_spore_grants WHERE account_id=$1',[accountId])).rows.map(r=>r.spore_id));
    const equipped = (await database.query<{spore_id:number}>(
      'SELECT spore_id FROM player_spore_loadouts WHERE account_id=$1',[accountId])).rows[0]?.spore_id ?? 0;
    const universe:readonly SporeDefinition[]=view?ALL_SPORES:SPORES;
    let matching:readonly SporeDefinition[]=universe;
    if(view) {
      const query=view.query.trim().toLowerCase();
      matching=universe.filter(s=>{
        const has=s.id<5||owned.has(s.id),price=s.id===KING_MATCHA_MOOSE_ID?0:SPORE_PRICES[s.id]??0;
        const name=s.id===KING_MATCHA_MOOSE_ID?'抹茶狍子':s.name,category=s.id===KING_MATCHA_MOOSE_ID?'forest':s.category??'classic';
        return (view.filter==='owned'?has:view.filter==='locked'?!has:view.filter==='achievements'?!!s.achievementTarget:price>0||s.id===KING_MATCHA_MOOSE_ID)&&
          (view.category==='all'||category===view.category)&&
          (!query||name.toLowerCase().includes(query)||s.resource.toLowerCase().includes(query)||String(s.id)===query);
      });
      matching=[...matching].sort((a,b)=>view.sort==='priceAsc'?(SPORE_PRICES[a.id]??0)-(SPORE_PRICES[b.id]??0)||a.id-b.id:
        view.sort==='priceDesc'?(SPORE_PRICES[b.id]??0)-(SPORE_PRICES[a.id]??0)||a.id-b.id:
        view.sort==='newest'?b.id-a.id:Number(!!b.featured)-Number(!!a.featured)||a.id-b.id);
    }
    const filteredTotal=matching.length,offset=view?Math.min(view.offset,Math.max(0,Math.ceil(filteredTotal/view.limit)-1)*view.limit):0;
    const items=(view?matching.slice(offset,offset+view.limit):matching).map(s=>({
      ...s,name:s.id===KING_MATCHA_MOOSE_ID?'抹茶狍子':s.name,target:s.id===KING_MATCHA_MOOSE_ID?1:s.target,
      metric:s.id===KING_MATCHA_MOOSE_ID?'rankKing':s.metric,price:s.id===KING_MATCHA_MOOSE_ID?0:SPORE_PRICES[s.id]??0,
      category:s.id===KING_MATCHA_MOOSE_ID?'forest':s.category??'classic',rarity:s.id===KING_MATCHA_MOOSE_ID?4:s.rarity??0,
      acquisition:s.id<5?'free':s.id===KING_MATCHA_MOOSE_ID?'task':SPORE_PRICES[s.id]?'shop':'task',
      task:s.id===KING_MATCHA_MOOSE_ID?'达到王者段位后解锁':SPORE_PRICES[s.id]?`星豆兑换 · ${SPORE_PRICES[s.id]} 星豆`:s.task,owned:s.id<5||owned.has(s.id),
      progress:s.id===KING_MATCHA_MOOSE_ID?stats.rankKing:s.id<5?0:Math.min(s.target,Math.max(0,Math.floor(stats[s.metric]??0))),
      achievementProgress:s.achievementMetric?Math.min(s.achievementTarget??0,Math.max(0,Math.floor(stats[s.achievementMetric]??0))):0,
      canRedeem:!!s.achievementMetric&&(stats[s.achievementMetric]??0)>=(s.achievementTarget??Infinity),
    }));
    return {wallet,equippedId:equipped,ownedCount:universe.filter(s=>s.id<5||owned.has(s.id)).length,total:universe.length,items,
      filteredTotal,offset,limit:view?.limit??universe.length,filter:view?.filter??'legacy',query:view?.query??'',category:view?.category??'all',sort:view?.sort??'default',
      shopCount:universe.filter(s=>!!SPORE_PRICES[s.id]).length,achievementCount:universe.filter(s=>!!(s as SporeDefinition).achievementTarget).length,
      progressScope:'completed_matchmaking_authoritative_results',
      progressNote:'匹配对局赚取星豆；部分孢子还可达成成就免费兑换。收藏与星豆永久保留。'};
  }

  page(accountId:string,input:Partial<SporeView>) {
    const view:SporeView={offset:input.offset??0,limit:input.limit??12,filter:input.filter??'shop',query:input.query??'',category:input.category??'all',sort:input.sort??'default'};
    if(!Number.isSafeInteger(view.offset)||view.offset<0||view.offset>100000||!Number.isSafeInteger(view.limit)||view.limit<1||view.limit>48||
      !['shop','owned','locked','achievements'].includes(view.filter)||typeof view.query!=='string'||view.query.length>64||
      !(SPORE_CATEGORIES as readonly string[]).includes(view.category)||!['default','newest','priceAsc','priceDesc'].includes(view.sort))
      throw new ApiError(400,'invalid_spore_view');
    return this.database.transaction(db=>this.read(accountId,db,false,view));
  }

  collection(accountId: string) { return this.database.transaction(db => this.read(accountId,db)); }

  equip(accountId: string, id: number) {
    if (!Number.isSafeInteger(id)||id<0||id>=ALL_SPORES.length) throw new ApiError(400,'invalid_spore');
    return this.database.transaction(async db => {
      const collection=await this.read(accountId,db);
      const owned=id<5||(await db.query('SELECT spore_id FROM player_spore_grants WHERE account_id=$1 AND spore_id=$2',[accountId,id])).rows.length>0;
      if (!owned) throw new ApiError(409,'spore_locked');
      await db.query(`INSERT INTO player_spore_loadouts(account_id,spore_id) VALUES($1,$2)
        ON CONFLICT(account_id) DO UPDATE SET spore_id=EXCLUDED.spore_id`,[accountId,id]);
      return {...collection,equippedId:id};
    });
  }


  purchase(accountId:string,id:number) {
    if(!Number.isSafeInteger(id)||id===KING_MATCHA_MOOSE_ID||!SPORE_PRICES[id])throw new ApiError(400,'spore_not_for_sale');
    return this.database.transaction(async db=>{
      const collection=await this.read(accountId,db);
      // Permanent ownership is the idempotency key: retries after a lost HTTP
      // reply return the confirmed collection without another debit.
      if(id<5||(await db.query('SELECT spore_id FROM player_spore_grants WHERE account_id=$1 AND spore_id=$2',[accountId,id])).rows.length)return collection;
      const amount=SPORE_PRICES[id];
      await new EconomyService(this.database,this.now).change(accountId,`spore:${accountId}:${id}`,-amount,'spore_purchase',{id,price:amount},db);
      await db.query('INSERT INTO player_spore_grants(account_id,spore_id,granted_at) VALUES($1,$2,$3)',[accountId,id,this.now()]);
      return this.read(accountId,db);
    });
  }

  redeem(accountId:string,id:number) {
    if(!Number.isSafeInteger(id)||id<0||id>=ALL_SPORES.length||!ALL_SPORES[id].achievementTarget)throw new ApiError(400,'spore_no_achievement');
    return this.database.transaction(async db=>{
      await this.read(accountId,db);
      if((await db.query('SELECT spore_id FROM player_spore_grants WHERE account_id=$1 AND spore_id=$2',[accountId,id])).rows.length)
        return this.read(accountId,db);
      const item=ALL_SPORES[id];
      const data=await this.read(accountId,db,false,{offset:0,limit:48,filter:'achievements',query:item.resource,category:'all',sort:'default'});
      if(!data.items.find(s=>s.id===id)?.canRedeem)throw new ApiError(409,'spore_achievement_incomplete');
      await db.query('INSERT INTO player_spore_grants(account_id,spore_id,granted_at) VALUES($1,$2,$3)',[accountId,id,this.now()]);
      return this.read(accountId,db);
    });
  }
  async loadouts(ids: string[]) {
    if (!ids.length) return new Map<string,number>();
    const rows=await this.database.query<{account_id:string;spore_id:number}>(
      'SELECT account_id,spore_id FROM player_spore_loadouts WHERE account_id=ANY($1)',[ids]);
    return new Map(rows.rows.map(row=>[row.account_id,row.spore_id]));
  }
}
