import { randomUUID } from 'node:crypto';
import { ApiError, type Account } from './auth.js';
import type { Database } from './database.js';
import { validAvatarSkinId } from './avatar-catalog.js';

const schemas = new WeakMap<Database, Promise<void>>();
export function ensurePlayerSocialSchema(database: Database): Promise<void> {
  const existing = schemas.get(database); if (existing) return existing;
  const pending = (async () => {
    await database.query(`CREATE TABLE IF NOT EXISTS player_social (
      account_id text PRIMARY KEY REFERENCES accounts(id), signature text NOT NULL DEFAULT ''
    )`);
    await database.query('ALTER TABLE player_social ADD COLUMN IF NOT EXISTS avatar_skin_id integer NOT NULL DEFAULT 0');
    await database.query(`CREATE TABLE IF NOT EXISTS player_social_edges (
      actor_id text NOT NULL REFERENCES accounts(id), target_id text NOT NULL REFERENCES accounts(id),
      kind text NOT NULL CHECK(kind IN ('follow','like')), created_at bigint NOT NULL,
      PRIMARY KEY(actor_id,target_id,kind), CHECK(actor_id<>target_id)
    )`);
    await database.query('ALTER TABLE player_social_edges ADD COLUMN IF NOT EXISTS notification_id text');
    await database.query('CREATE INDEX IF NOT EXISTS player_social_edges_target_idx ON player_social_edges(target_id,kind)');
    await database.query(`CREATE TABLE IF NOT EXISTS player_follower_notifications (
      id text PRIMARY KEY, actor_id text NOT NULL REFERENCES accounts(id),
      recipient_id text NOT NULL REFERENCES accounts(id), created_at bigint NOT NULL, read_at bigint,
      CHECK(actor_id<>recipient_id)
    )`);
    await database.query(`CREATE INDEX IF NOT EXISTS player_follower_notifications_inbox_idx
      ON player_follower_notifications(recipient_id,read_at,created_at)`);
    // A durable per-relation marker prevents an old accepted friendship from
    // resurrecting edges after the player deliberately unfollows someone.
    await database.query(`CREATE TABLE IF NOT EXISTS player_social_friend_migrations (relation_id text PRIMARY KEY)`);
    await database.transaction(async scoped => { await migrateLegacyFriendships(scoped); });
  })().catch(error => { schemas.delete(database); throw error; });
  schemas.set(database, pending); return pending;
}

/** Called inside the caller's transaction; the marker is committed with both edges. */
export async function migrateLegacyFriendships(database: Database, pair?: [string,string?]) {
  const rows = (await database.query<{id:string;requester_id:string;addressee_id:string;created_at:number|string}>(`
    SELECT f.id,f.requester_id,f.addressee_id,f.created_at FROM friendships f
    WHERE f.status='accepted' AND NOT EXISTS(SELECT 1 FROM player_social_friend_migrations m WHERE m.relation_id=f.id)
    ${pair ? pair[1] ? 'AND ((f.requester_id=$1 AND f.addressee_id=$2) OR (f.requester_id=$2 AND f.addressee_id=$1))' : 'AND (f.requester_id=$1 OR f.addressee_id=$1)' : ''}`,
  pair)).rows;
  for (const relation of rows) {
    const inserted = await database.query(`INSERT INTO player_social_friend_migrations(relation_id) VALUES($1)
      ON CONFLICT DO NOTHING RETURNING relation_id`, [relation.id]);
    if (!inserted.rows.length) continue;
    await database.query(`INSERT INTO player_social_edges(actor_id,target_id,kind,created_at)
      VALUES($1,$2,'follow',$3),($2,$1,'follow',$3) ON CONFLICT DO NOTHING`,
    [relation.requester_id,relation.addressee_id,Number(relation.created_at)]);
  }
}

/** New legacy accepts are explicit actions, unlike the silent one-time migration. */
export async function acceptLegacyFriendship(database: Database, first: string, second: string, relationId: string, now: number) {
  await writeFollow(database, first, second, true, now);
  await writeFollow(database, second, first, true, now);
  await database.query(`INSERT INTO player_social_friend_migrations(relation_id) VALUES($1) ON CONFLICT DO NOTHING`, [relationId]);
}

export async function writeFollow(database: Database, actor: string, target: string, enabled: boolean, now: number) {
  if (enabled) {
    const notificationId = randomUUID();
    const added = await database.query(`INSERT INTO player_social_edges(actor_id,target_id,kind,created_at,notification_id)
      VALUES($1,$2,'follow',$3,$4) ON CONFLICT DO NOTHING RETURNING actor_id`, [actor,target,now,notificationId]);
    if (added.rows.length) await database.query(`INSERT INTO player_follower_notifications(id,actor_id,recipient_id,created_at)
      VALUES($1,$2,$3,$4)`, [notificationId,actor,target,now]);
  } else {
    const removed = await database.query<{notification_id:string|null}>(`DELETE FROM player_social_edges
      WHERE actor_id=$1 AND target_id=$2 AND kind='follow' RETURNING notification_id`, [actor,target]);
    // Only active follower events are useful. Repeated follow/unfollow cycles
    // therefore do not create an unbounded notification history.
    for (const row of removed.rows) if (row.notification_id) await database.query(
      'DELETE FROM player_follower_notifications WHERE id=$1', [row.notification_id]);
  }
}

const pagination = (offset: number, limit: number) => {
  if (!Number.isSafeInteger(offset) || offset < 0 || offset > 10000 || !Number.isSafeInteger(limit) || limit < 1 || limit > 50)
    throw new ApiError(400, 'invalid_pagination');
};
const accountId = (value: string) => {
  if (typeof value !== 'string' || !value.length || value.length > 256) throw new ApiError(400, 'invalid_account');
};

export type SocialAccountView = {
  accountId: string; username: string; nickname: string; isFollowing: boolean; isFollowedBy: boolean; isMutual: boolean;
  isNew: boolean; eventId: string|null; createdAt: number; following: number; followers: number;
  source: 'mutual'|'recent'|'both'|'search'|'following'|'followers'; recentAt: number|null; eligible: boolean;
};

/** Recent contacts require an authoritative result proving the requester played,
 * then use the registered immutable roster, never a client-provided opponent ID. */
export async function recentPlayerContacts(database: Database, requesterId: string, now: number): Promise<Map<string,number>> {
  const exists = (await database.query<{name:string|null}>("SELECT to_regclass('history_matches')::text AS name")).rows[0]?.name;
  if (!exists) return new Map();
  const rows = (await database.query<{account_id:string;recent_at:number|string}>(`WITH recent_matches AS (
    SELECT h.spec_json::jsonb AS spec, MAX(r.ended_at) AS played_at
    FROM history_matches h JOIN player_match_results r ON r.room_id=h.room_id
      AND r.room_generation=h.room_generation AND r.request_id=h.request_id AND r.account_id=$1
    WHERE r.ended_at>=$2 AND r.ended_at<=$3
    GROUP BY h.room_id,h.room_generation,h.request_id,h.spec_json
    ORDER BY played_at DESC,h.room_id,h.room_generation,h.request_id LIMIT 20
  ) SELECT member->>'accountId' AS account_id,MAX(played_at) AS recent_at
    FROM recent_matches CROSS JOIN LATERAL jsonb_array_elements(spec->'members') member
    WHERE member->>'accountId'<>$1 GROUP BY member->>'accountId'`, [requesterId,now-7*86400000,now])).rows;
  return new Map(rows.map(row => [row.account_id,Number(row.recent_at)]));
}

export async function areMutualFollowers(database: Database, first: string, second: string) {
  await migrateLegacyFriendships(database,[first,second]);
  return (await database.query(`SELECT 1 FROM player_social_edges a JOIN player_social_edges b
    ON b.actor_id=a.target_id AND b.target_id=a.actor_id AND b.kind='follow'
    WHERE a.actor_id=$1 AND a.target_id=$2 AND a.kind='follow'`, [first,second])).rows.length > 0;
}

export async function assertPartyInviteEligible(database: Database, first: string, second: string, now: number) {
  if (!await areMutualFollowers(database, first, second) && !(await recentPlayerContacts(database,first,now)).has(second))
    throw new ApiError(403, 'party_friend_required');
}

// Follows and likes are explicit, idempotent user actions, independent of the old request protocol.
export class PlayerSocialService {
  constructor(private database: Database, private now: () => number = Date.now) {}

  async counts(targetId: string, requesterId = targetId) {
    accountId(targetId); accountId(requesterId);
    const result = await this.database.query<{following:number;followers:number;likes:number;is_following:boolean;
      is_followed_by:boolean;is_liked:boolean;signature:string;unread_followers:number;avatar_skin_id:number}>(`
      SELECT
        (SELECT COUNT(*)::integer FROM player_social_edges WHERE actor_id=$1 AND kind='follow') AS following,
        (SELECT COUNT(*)::integer FROM player_social_edges WHERE target_id=$1 AND kind='follow') AS followers,
        (SELECT COUNT(*)::integer FROM player_social_edges WHERE target_id=$1 AND kind='like') AS likes,
        EXISTS(SELECT 1 FROM player_social_edges WHERE actor_id=$2 AND target_id=$1 AND kind='follow') AS is_following,
        EXISTS(SELECT 1 FROM player_social_edges WHERE actor_id=$1 AND target_id=$2 AND kind='follow') AS is_followed_by,
        EXISTS(SELECT 1 FROM player_social_edges WHERE actor_id=$2 AND target_id=$1 AND kind='like') AS is_liked,
        COALESCE((SELECT signature FROM player_social WHERE account_id=$1),'') AS signature,
        COALESCE((SELECT avatar_skin_id FROM player_social WHERE account_id=$1),0) AS avatar_skin_id,
        (SELECT COUNT(*)::integer FROM player_follower_notifications n JOIN player_social_edges e
          ON e.notification_id=n.id AND e.kind='follow' WHERE n.recipient_id=$1 AND n.read_at IS NULL) AS unread_followers`, [targetId,requesterId]);
    const value = result.rows[0];
    return { following:value.following,followers:value.followers,likes:value.likes,signature:value.signature,avatarSkinId:value.avatar_skin_id,
      isFollowing:value.is_following,isFollowedBy:value.is_followed_by,isMutual:value.is_following && value.is_followed_by,
      isLiked:value.is_liked,isSelf:requesterId===targetId,unreadFollowers:requesterId===targetId ? value.unread_followers : 0 };
  }

  async setAvatar(requester: Account, skinId: number) {
    if (!validAvatarSkinId(skinId)) throw new ApiError(400, 'invalid_avatar');
    await this.database.query(`INSERT INTO player_social(account_id,avatar_skin_id) VALUES($1,$2)
      ON CONFLICT(account_id) DO UPDATE SET avatar_skin_id=EXCLUDED.avatar_skin_id`, [requester.id,skinId]);
  }
  async withAvatars<T extends {accountId:string}>(players: T[]): Promise<(T & {avatarSkinId:number})[]> {
    if (!players.length) return [];
    const rows=(await this.database.query<{account_id:string;avatar_skin_id:number}>(
      'SELECT account_id,avatar_skin_id FROM player_social WHERE account_id=ANY($1)',[players.map(p=>p.accountId)])).rows;
    const ids=new Map(rows.map(r=>[r.account_id,r.avatar_skin_id]));
    return players.map(player=>({...player,avatarSkinId:ids.get(player.accountId)??0}));
  }
  async avatar(accountId: string): Promise<number> {
    return (await this.withAvatars([{accountId}]))[0].avatarSkinId;
  }

  async follow(requester: Account, targetId: string, enabled: boolean) { return this.change(requester,targetId,'follow',enabled); }
  async like(requester: Account, targetId: string, enabled: boolean) { return this.change(requester,targetId,'like',enabled); }
  async setSignature(requester: Account, value: string) {
    if (typeof value !== 'string' || value.trim().length > 80 || /[\x00-\x1f\x7f]/.test(value)) throw new ApiError(400, 'invalid_signature');
    await this.database.query(`INSERT INTO player_social(account_id,signature) VALUES($1,$2)
      ON CONFLICT(account_id) DO UPDATE SET signature=EXCLUDED.signature`, [requester.id,value.trim()]);
    return this.counts(requester.id);
  }

  async search(requester: Account, query: string, offset=0, limit=20) {
    pagination(offset,limit);
    if (typeof query !== 'string' || !query.trim().length || query.trim().length > 80) throw new ApiError(400,'invalid_search');
    const normalized=query.trim().toLowerCase(), escaped=normalized.replace(/[\\%_]/g,'\\$&');
    return this.database.transaction(async database => {
      const condition="a.id<>$1 AND (LOWER(a.id)=$2 OR LOWER(a.username) LIKE $3 ESCAPE E'\\\\' OR LOWER(a.nickname) LIKE $3 ESCAPE E'\\\\')";
      const args=[requester.id,normalized,'%'+escaped+'%'];
      const total=(await database.query<{count:number}>(`SELECT COUNT(*)::integer AS count FROM accounts a WHERE ${condition}`,args)).rows[0].count;
      const rows=(await database.query<Account>(`SELECT a.id,a.username,a.nickname FROM accounts a WHERE ${condition}
        ORDER BY CASE WHEN LOWER(a.id)=$2 OR LOWER(a.username)=$2 THEN 0 ELSE 1 END,a.username,a.id OFFSET $4 LIMIT $5`,[...args,offset,limit])).rows;
      return {total,offset,limit,accounts:await this.views(database,requester,rows,'search')};
    });
  }

  async list(requester: Account, kind:'following'|'followers', offset=0, limit=20) {
    pagination(offset,limit);
    if (kind!=='following' && kind!=='followers') throw new ApiError(400,'invalid_social_list');
    return this.database.transaction(async database => {
      const direction=kind==='following' ? 'e.actor_id=$1' : 'e.target_id=$1';
      const other=kind==='following' ? 'e.target_id' : 'e.actor_id';
      const total=(await database.query<{count:number}>(`SELECT COUNT(*)::integer AS count FROM player_social_edges e
        WHERE ${direction} AND e.kind='follow'`,[requester.id])).rows[0].count;
      const rows=(await database.query<Account>(`SELECT a.id,a.username,a.nickname FROM player_social_edges e JOIN accounts a ON a.id=${other}
        WHERE ${direction} AND e.kind='follow' ORDER BY e.created_at DESC,a.id OFFSET $2 LIMIT $3`,[requester.id,offset,limit])).rows;
      const accounts=await this.views(database,requester,rows,kind);
      const unread=(await database.query<{count:number}>(`SELECT COUNT(*)::integer AS count FROM player_follower_notifications n
        JOIN player_social_edges e ON e.notification_id=n.id AND e.kind='follow' WHERE n.recipient_id=$1 AND n.read_at IS NULL`,[requester.id])).rows[0].count;
      return {total,offset,limit,unreadFollowers:unread,accounts};
    });
  }

  async acknowledgeFollowers(requester: Account, eventIds: string[]) {
    if (!Array.isArray(eventIds) || eventIds.length>100 || eventIds.some(id=>typeof id!=='string'||id.length<1||id.length>256))
      throw new ApiError(400,'invalid_follower_ack');
    const ids=[...new Set(eventIds)];
    const updated=ids.length ? await this.database.query(`UPDATE player_follower_notifications SET read_at=$1
      WHERE recipient_id=$2 AND id=ANY($3) AND read_at IS NULL RETURNING id`,[this.now(),requester.id,ids]) : {rows:[]};
    return {acknowledged:updated.rows.length,unreadFollowers:(await this.counts(requester.id)).unreadFollowers};
  }

  async inviteCandidates(requester: Account, filter:'all'|'friends'|'recent'='all',offset=0,limit=20) {
    pagination(offset,limit);
    if (!['all','friends','recent'].includes(filter)) throw new ApiError(400,'invalid_invite_filter');
    return this.database.transaction(async database => {
      await migrateLegacyFriendships(database,[requester.id]);
      const recent=await recentPlayerContacts(database,requester.id,this.now());
      const recentIds=[...recent.keys()];
      const mutual=`EXISTS(SELECT 1 FROM player_social_edges x JOIN player_social_edges y ON y.actor_id=x.target_id
        AND y.target_id=x.actor_id AND y.kind='follow' WHERE x.actor_id=$1 AND x.target_id=a.id AND x.kind='follow')`;
      const condition=`a.id<>$1 AND ($2::text[] IS NOT NULL) AND ${filter==='friends' ? mutual : filter==='recent' ? 'a.id=ANY($2)' : `(a.id=ANY($2) OR ${mutual})`}`;
      const total=(await database.query<{count:number}>(`SELECT COUNT(*)::integer AS count FROM accounts a WHERE ${condition}`,
        [requester.id,recentIds])).rows[0].count;
      // The bounded roster-derived array supplies the recent ordering, while
      // mutual-friend pagination stays in SQL rather than loading every friend.
      const rows=(await database.query<Account>(`SELECT a.id,a.username,a.nickname FROM accounts a WHERE ${condition}
        ORDER BY COALESCE((SELECT value::bigint FROM jsonb_each_text($3::jsonb) WHERE key=a.id),0) DESC,a.username,a.id
        OFFSET $4 LIMIT $5`,[requester.id,recentIds,JSON.stringify(Object.fromEntries(recent)),offset,limit])).rows;
      const accounts=await this.views(database,requester,rows,'mutual',recent);
      return {total,offset,limit,accounts};
    });
  }

  private async views(database: Database, requester: Account, accounts: Account[], source: SocialAccountView['source'], recent=new Map<string,number>()): Promise<SocialAccountView[]> {
    if (!accounts.length) return [];
    const ids=accounts.map(row=>row.id);
    const relations=(await database.query<{id:string;following:number;followers:number;is_following:boolean;is_followed_by:boolean;
      event_id:string|null;is_new:boolean;created_at:number|string|null}>(`SELECT a.id,
      (SELECT COUNT(*)::integer FROM player_social_edges WHERE actor_id=a.id AND kind='follow') AS following,
      (SELECT COUNT(*)::integer FROM player_social_edges WHERE target_id=a.id AND kind='follow') AS followers,
      EXISTS(SELECT 1 FROM player_social_edges WHERE actor_id=$1 AND target_id=a.id AND kind='follow') AS is_following,
      EXISTS(SELECT 1 FROM player_social_edges WHERE actor_id=a.id AND target_id=$1 AND kind='follow') AS is_followed_by,
      n.id AS event_id,COALESCE(n.read_at IS NULL AND n.id IS NOT NULL,false) AS is_new,
      COALESCE(e.created_at,(SELECT created_at FROM player_social_edges WHERE actor_id=$1 AND target_id=a.id AND kind='follow')) AS created_at
      FROM accounts a LEFT JOIN player_social_edges e ON e.actor_id=a.id AND e.target_id=$1 AND e.kind='follow'
      LEFT JOIN player_follower_notifications n ON n.id=e.notification_id WHERE a.id=ANY($2)`,[requester.id,ids])).rows;
    const byId=new Map(relations.map(row=>[row.id,row]));
    return accounts.map(account=>{
      const row=byId.get(account.id)!,isMutual=row.is_following&&row.is_followed_by,recentAt=recent.get(account.id)??null;
      return {accountId:account.id,username:account.username,nickname:account.nickname,
        isFollowing:row.is_following,isFollowedBy:row.is_followed_by,isMutual,isNew:row.is_new,eventId:row.event_id,
        createdAt:Number(row.created_at??0),following:row.following,followers:row.followers,
        source:recentAt!==null ? (isMutual?'both':'recent') : source,recentAt,eligible:isMutual||recentAt!==null};
    });
  }

  private async change(requester: Account,targetId: string,kind:'follow'|'like',enabled:boolean) {
    accountId(targetId);
    if (typeof enabled!=='boolean' || targetId===requester.id) throw new ApiError(400,'invalid_social_action');
    await this.database.transaction(async database=>{
      if (!(await database.query('SELECT id FROM accounts WHERE id=$1',[targetId])).rows.length) throw new ApiError(404,'account_not_found');
      if (kind==='follow') await writeFollow(database,requester.id,targetId,enabled,this.now());
      else if (enabled) await database.query(`INSERT INTO player_social_edges(actor_id,target_id,kind,created_at)
        VALUES($1,$2,'like',$3) ON CONFLICT DO NOTHING`,[requester.id,targetId,this.now()]);
      else await database.query("DELETE FROM player_social_edges WHERE actor_id=$1 AND target_id=$2 AND kind='like'",[requester.id,targetId]);
    });
    return this.counts(targetId,requester.id);
  }
}
