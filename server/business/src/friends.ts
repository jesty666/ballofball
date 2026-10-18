import { randomUUID } from 'node:crypto';
import { Account, ApiError } from './auth.js';
import type { Database } from './database.js';
import { acceptLegacyFriendship, ensurePlayerSocialSchema, writeFollow } from './player-social.js';

export type FriendRelation = {
  id: string;
  requesterId: string;
  addresseeId: string;
  status: 'pending' | 'accepted' | 'rejected';
  createdAt: number;
};

type RelationRow = {
  id: string;
  requester_id: string;
  addressee_id: string;
  status: FriendRelation['status'];
  created_at: string | number;
};

export type FriendRequestView = {
  id: string;
  accountId: string;
  username: string;
  nickname: string;
  createdAt: number;
};

export type FriendView = {
  relationId: string;
  accountId: string;
  username: string;
  nickname: string;
};

export class FriendService {
  constructor(private database: Database, private now: () => number = Date.now) {}

  async list(account: Account) {
    const relations = await this.database.query<RelationRow>(`SELECT id,requester_id,addressee_id,status,created_at
      FROM friendships WHERE (requester_id=$1 OR addressee_id=$1) AND status IN ('accepted','pending')
      ORDER BY created_at DESC`, [account.id]);
    const ids = [...new Set(relations.rows.flatMap(row => [row.requester_id, row.addressee_id]).filter(id => id !== account.id))];
    const accounts = ids.length ? await this.database.query<Account>(
      `SELECT id,username,nickname FROM accounts WHERE id = ANY($1)`, [ids]) : { rows: [] };
    const byId = new Map(accounts.rows.map(value => [value.id, value]));
    const friends: FriendView[] = [], incoming: FriendRequestView[] = [], outgoing: FriendRequestView[] = [];
    for (const row of relations.rows) {
      const otherId = row.requester_id === account.id ? row.addressee_id : row.requester_id;
      const other = byId.get(otherId);
      if (!other) continue;
      if (row.status === 'accepted') friends.push({ relationId: row.id, accountId: other.id, username: other.username, nickname: other.nickname });
      else {
        const view = { id: row.id, accountId: other.id, username: other.username, nickname: other.nickname,
          createdAt: Number(row.created_at) };
        (row.addressee_id === account.id ? incoming : outgoing).push(view);
      }
    }
    return { friends, incoming, outgoing };
  }

  async request(account: Account, username: string) {
    const normalized = username.trim().toLowerCase();
    const target = (await this.database.query<Account>(
      'SELECT id,username,nickname FROM accounts WHERE username=$1', [normalized])).rows[0];
    if (!target) throw new ApiError(404, 'account_not_found');
    if (target.id === account.id) throw new ApiError(400, 'cannot_add_self');
    const existing = (await this.database.query<RelationRow>(`SELECT id,requester_id,addressee_id,status,created_at
      FROM friendships WHERE (requester_id=$1 AND addressee_id=$2) OR (requester_id=$2 AND addressee_id=$1)
      ORDER BY created_at DESC LIMIT 1`, [account.id, target.id])).rows[0];
    if (existing?.status === 'accepted') throw new ApiError(409, 'already_friends');
    if (existing?.status === 'pending') throw new ApiError(409, 'friend_request_exists');
    const timestamp = this.now(), id = existing?.id ?? randomUUID();
    if (existing) await this.database.query(`UPDATE friendships SET requester_id=$1,addressee_id=$2,status='pending',updated_at=$3 WHERE id=$4`,
      [account.id, target.id, timestamp, id]);
    else await this.database.query(`INSERT INTO friendships(id,requester_id,addressee_id,status,created_at,updated_at)
      VALUES($1,$2,$3,'pending',$4,$4)`, [id, account.id, target.id, timestamp]);
    return { id, accountId: target.id, username: target.username, nickname: target.nickname, createdAt: timestamp };
  }

  async accept(account: Account, relationId: string) {
    await ensurePlayerSocialSchema(this.database);
    return this.database.transaction(async database => {
      const relation = await this.requiredPending(relationId, database);
      if (relation.addressee_id !== account.id) throw new ApiError(403, 'friend_request_forbidden');
      const accepted = await database.query(`UPDATE friendships SET status='accepted',updated_at=$1
        WHERE id=$2 AND status='pending' RETURNING id`, [this.now(), relationId]);
      if (!accepted.rows.length) throw new ApiError(404, 'friend_request_not_found');
      await acceptLegacyFriendship(database, relation.requester_id, relation.addressee_id, relation.id, this.now());
      return { relationId, accountId: relation.requester_id };
    });
  }

  async reject(account: Account, relationId: string) {
    const relation = await this.requiredPending(relationId);
    if (relation.addressee_id !== account.id) throw new ApiError(403, 'friend_request_forbidden');
    await this.database.query(`UPDATE friendships SET status='rejected',updated_at=$1 WHERE id=$2`, [this.now(), relationId]);
  }

  async remove(account: Account, otherId: string) {
    await ensurePlayerSocialSchema(this.database);
    await this.database.transaction(async database => {
      const result = await database.query<{ id: string }>(`DELETE FROM friendships
        WHERE status='accepted' AND ((requester_id=$1 AND addressee_id=$2) OR (requester_id=$2 AND addressee_id=$1)) RETURNING id`,
        [account.id, otherId]);
      if (!result.rows[0]) throw new ApiError(404, 'friend_not_found');
      await writeFollow(database, account.id, otherId, false, this.now());
      await writeFollow(database, otherId, account.id, false, this.now());
    });
  }

  private async requiredPending(id: string, database = this.database) {
    const relation = (await database.query<RelationRow>(
      `SELECT id,requester_id,addressee_id,status,created_at FROM friendships WHERE id=$1`, [id])).rows[0];
    if (!relation || relation.status !== 'pending') throw new ApiError(404, 'friend_request_not_found');
    return relation;
  }
}
