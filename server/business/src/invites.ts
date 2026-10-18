import { randomUUID } from 'node:crypto';
import { Account, ApiError } from './auth.js';
import type { Database } from './database.js';
import { areMutualFollowers, ensurePlayerSocialSchema } from './player-social.js';

export type InviteStatus = 'pending' | 'accepted' | 'rejected' | 'expired';
type InviteRow = { id: string; room_id: string; room_generation: string | number; inviter_id: string; invitee_id: string;
  inviter_username: string; inviter_nickname: string; invitee_username: string; invitee_nickname: string;
  team: number; status: InviteStatus; created_at: string | number; expires_at: string | number };

export type RoomInviteView = { id: string; roomId: string; roomGeneration: number; inviterId: string; inviterUsername: string;
  inviterNickname: string; inviteeId: string; inviteeUsername: string; inviteeNickname: string; team: number;
  status: InviteStatus; createdAt: number; expiresAt: number };

export class InviteService {
  constructor(private database: Database, private now: () => number = Date.now) {}

  async areFriends(first: string, second: string) {
    await ensurePlayerSocialSchema(this.database);
    return this.database.transaction(database => areMutualFollowers(database, first, second));
  }

  async create(inviter: Account, roomId: string, roomGeneration: number, inviteeId: string, team: number) {
    if (inviter.id === inviteeId) throw new ApiError(400, 'cannot_invite_self');
    if (!Number.isInteger(team) || team < 1 || team > 10) throw new ApiError(400, 'invalid_team');
    if (!(await this.areFriends(inviter.id, inviteeId))) throw new ApiError(403, 'invite_requires_friend');
    const target = (await this.database.query<{ id: string; username: string; nickname: string }>(
      'SELECT id,username,nickname FROM accounts WHERE id=$1', [inviteeId])).rows[0];
    if (!target) throw new ApiError(404, 'account_not_found');
    const timestamp = this.now();
    await this.expire(timestamp);
    const duplicate = (await this.database.query<{ id: string }>(`SELECT id FROM room_invites
      WHERE room_id=$1 AND room_generation=$2 AND invitee_id=$3 AND status='pending' AND expires_at>$4 LIMIT 1`,
      [roomId, roomGeneration, inviteeId, timestamp])).rows[0];
    if (duplicate) throw new ApiError(409, 'room_invite_exists');
    const id = randomUUID(), expiresAt = timestamp + 120000;
    await this.database.query(`INSERT INTO room_invites(id,room_id,room_generation,inviter_id,invitee_id,team,status,created_at,expires_at,updated_at)
      VALUES($1,$2,$3,$4,$5,$6,'pending',$7,$8,$7)`, [id, roomId, roomGeneration, inviter.id, inviteeId, team, timestamp, expiresAt]);
    return { id, roomId, roomGeneration, inviterId: inviter.id, inviterUsername: inviter.username, inviterNickname: inviter.nickname,
      inviteeId: target.id, inviteeUsername: target.username, inviteeNickname: target.nickname, team,
      status: 'pending' as const, createdAt: timestamp, expiresAt };
  }

  async list(account: Account) {
    await this.expire(this.now());
    const result = await this.database.query<InviteRow>(`SELECT i.id,i.room_id,i.room_generation,i.inviter_id,i.invitee_id,
      a.username AS inviter_username,a.nickname AS inviter_nickname,b.username AS invitee_username,b.nickname AS invitee_nickname,
      i.team,i.status,i.created_at,i.expires_at FROM room_invites i
      JOIN accounts a ON a.id=i.inviter_id JOIN accounts b ON b.id=i.invitee_id
      WHERE i.inviter_id=$1 OR i.invitee_id=$1 ORDER BY i.created_at DESC LIMIT 100`, [account.id]);
    return result.rows.map(row => this.view(row));
  }

  async consume(account: Account, id: string, accept: boolean) {
    await this.expire(this.now());
    const row = (await this.database.query<InviteRow>(`SELECT i.id,i.room_id,i.room_generation,i.inviter_id,i.invitee_id,
      a.username AS inviter_username,a.nickname AS inviter_nickname,b.username AS invitee_username,b.nickname AS invitee_nickname,
      i.team,i.status,i.created_at,i.expires_at FROM room_invites i
      JOIN accounts a ON a.id=i.inviter_id JOIN accounts b ON b.id=i.invitee_id
      WHERE i.id=$1`, [id])).rows[0];
    if (!row || row.invitee_id !== account.id) throw new ApiError(404, 'room_invite_not_found');
    if (row.status !== 'pending' || Number(row.expires_at) <= this.now()) throw new ApiError(409, 'room_invite_expired');
    if (accept && !await this.areFriends(row.inviter_id, account.id)) throw new ApiError(403, 'invite_requires_friend');
    const status: InviteStatus = accept ? 'accepted' : 'rejected';
    const changed = await this.database.query<InviteRow>(`UPDATE room_invites SET status=$1,updated_at=$2
      WHERE id=$3 AND status='pending' AND expires_at>$2 RETURNING id,room_id,room_generation,inviter_id,invitee_id,
      $4::text AS inviter_username,$5::text AS inviter_nickname,$6::text AS invitee_username,$7::text AS invitee_nickname,
      team,status,created_at,expires_at`, [status, this.now(), id, row.inviter_username, row.inviter_nickname, row.invitee_username, row.invitee_nickname]);
    if (!changed.rows[0]) throw new ApiError(409, 'room_invite_expired');
    return this.view(changed.rows[0]);
  }

  async accept(account: Account, id: string, join: (roomId: string, team: number) => object) {
    await this.expire(this.now());
    const row = await this.pending(account, id);
    if (!await this.areFriends(row.inviter_id, account.id)) throw new ApiError(403, 'invite_requires_friend');
    const joined = join(row.room_id, row.team);
    const changed = await this.database.query<InviteRow>(`UPDATE room_invites SET status='accepted',updated_at=$1
      WHERE id=$2 AND status='pending' AND expires_at>$1 RETURNING id,room_id,room_generation,inviter_id,invitee_id,
      $3::text AS inviter_username,$4::text AS inviter_nickname,$5::text AS invitee_username,$6::text AS invitee_nickname,
      team,status,created_at,expires_at`, [this.now(), id, row.inviter_username, row.inviter_nickname, row.invitee_username, row.invitee_nickname]);
    if (!changed.rows[0]) throw new ApiError(409, 'room_invite_expired');
    return { invite: this.view(changed.rows[0]), room: joined };
  }

  private async pending(account: Account, id: string) {
    const row = (await this.database.query<InviteRow>(`SELECT i.id,i.room_id,i.room_generation,i.inviter_id,i.invitee_id,
      a.username AS inviter_username,a.nickname AS inviter_nickname,b.username AS invitee_username,b.nickname AS invitee_nickname,
      i.team,i.status,i.created_at,i.expires_at FROM room_invites i
      JOIN accounts a ON a.id=i.inviter_id JOIN accounts b ON b.id=i.invitee_id WHERE i.id=$1`, [id])).rows[0];
    if (!row || row.invitee_id !== account.id) throw new ApiError(404, 'room_invite_not_found');
    if (row.status !== 'pending' || Number(row.expires_at) <= this.now()) throw new ApiError(409, 'room_invite_expired');
    return row;
  }

  private async expire(now: number) {
    await this.database.query(`UPDATE room_invites SET status='expired',updated_at=$1 WHERE status='pending' AND expires_at<=$1`, [now]);
  }

  private view(row: InviteRow): RoomInviteView {
    return { id: row.id, roomId: row.room_id, roomGeneration: Number(row.room_generation), inviterId: row.inviter_id,
      inviterUsername: row.inviter_username, inviterNickname: row.inviter_nickname, inviteeId: row.invitee_id,
      inviteeUsername: row.invitee_username, inviteeNickname: row.invitee_nickname, team: row.team, status: row.status,
      createdAt: Number(row.created_at), expiresAt: Number(row.expires_at) };
  }
}
