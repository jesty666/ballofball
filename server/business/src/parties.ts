import { randomUUID } from 'node:crypto';
import { Account, ApiError } from './auth.js';
import type { Database } from './database.js';
import type { Lobby, MatchProgress } from './lobby.js';
import { assertPartyInviteEligible, ensurePlayerSocialSchema } from './player-social.js';
import { roundNickname } from './round-nickname.js';
import { RankService, ensureRankSchema } from './player-rank.js';
import { aiDifficulty, teamAiDifficulty, type AiDifficulty } from './ai-difficulty.js';

export const PARTY_CAPACITY = 5;
export const PARTY_INVITE_COOLDOWN_MS = 5000;
const schemas = new WeakMap<Database, Promise<void>>();
/** Additive migration: legacy room source stays unknown, never inferred from its name. */
export function ensurePartySchema(database: Database): Promise<void> {
  const existing = schemas.get(database); if (existing) return existing;
  const promise = (async () => {
    await database.query('ALTER TABLE lobby_rooms ADD COLUMN IF NOT EXISTS matched boolean');
    await database.query('ALTER TABLE match_attempts ADD COLUMN IF NOT EXISTS party_id text');
    await database.query('ALTER TABLE match_attempts ADD COLUMN IF NOT EXISTS group_members text');
    await database.query('ALTER TABLE match_attempts ADD COLUMN IF NOT EXISTS ai_difficulty integer NOT NULL DEFAULT 2');
    await database.query('ALTER TABLE lobby_rooms ADD COLUMN IF NOT EXISTS ai_difficulty integer NOT NULL DEFAULT 2');
    await database.query('ALTER TABLE lobby_members ADD COLUMN IF NOT EXISTS round_nickname text');
    await database.query(`CREATE TABLE IF NOT EXISTS parties (
      id text PRIMARY KEY, leader_id text NOT NULL REFERENCES accounts(id), version bigint NOT NULL,
      created_at bigint NOT NULL, updated_at bigint NOT NULL)`);
    await database.query('ALTER TABLE parties ADD COLUMN IF NOT EXISTS ai_difficulty integer NOT NULL DEFAULT 2');
    await database.query(`CREATE TABLE IF NOT EXISTS party_members (
      party_id text NOT NULL REFERENCES parties(id) ON DELETE CASCADE,
      account_id text NOT NULL UNIQUE REFERENCES accounts(id), joined_at bigint NOT NULL,
      PRIMARY KEY(party_id,account_id))`);
    await database.query('ALTER TABLE party_members ADD COLUMN IF NOT EXISTS round_nickname text');
    await database.query(`CREATE TABLE IF NOT EXISTS party_invites (
      id text PRIMARY KEY, party_id text NOT NULL REFERENCES parties(id) ON DELETE CASCADE,
      inviter_id text NOT NULL REFERENCES accounts(id), invitee_id text NOT NULL REFERENCES accounts(id),
      status text NOT NULL CHECK(status IN ('pending','accepted','rejected','expired')),
      created_at bigint NOT NULL, expires_at bigint NOT NULL, updated_at bigint NOT NULL,
      CHECK(inviter_id<>invitee_id))`);
    await database.query('CREATE INDEX IF NOT EXISTS party_invites_inbox_idx ON party_invites(invitee_id,status,created_at)');
    await database.query('CREATE INDEX IF NOT EXISTS party_invites_party_idx ON party_invites(party_id,created_at)');
    await ensureRankSchema(database);
  })().catch(error => { schemas.delete(database); throw error; });
  schemas.set(database, promise); return promise;
}

type PartyRow = { id: string; leader_id: string; version: number | string; created_at: number | string; updated_at: number | string; ai_difficulty?: number };
type InviteRow = { id: string; party_id: string; inviter_id: string; invitee_id: string;
  status: 'pending'|'accepted'|'rejected'|'expired'; created_at: number|string; expires_at: number|string; updated_at: number|string };
type PartyMember = Account & {roundNickname: string};
export type PartyView = { id: string; leaderId: string; version: number; capacity: number; aiDifficulty: AiDifficulty;
  state: 'idle'|'matching'|'playing'|'busy'; members: (PartyMember & {accountId: string; isLeader: boolean})[];
  match: MatchProgress|null };
export type PartyInviteView = { id: string; partyId: string; inviterId: string; inviteeId: string;
  inviterNickname: string; inviterUsername: string; inviterRankLabel: string; status: InviteRow['status'];
  createdAt: number; updatedAt: number; resendAvailableAt: number; expiresAt: number };

/** One business process owns Lobby. A serial gate spans SQL and synchronous
 * Lobby admission; the roster is durable SQL, not an in-memory party cache. */
export class PartyService {
  private tail: Promise<unknown> = Promise.resolve();
  private lastCleanup = -Infinity;
  constructor(private database: Database, private lobby: Lobby, private now: () => number = Date.now) {}

  private run<T>(work: () => Promise<T>): Promise<T> {
    const operation = this.tail.then(async () => {
      try {
        await ensurePartySchema(this.database);
        await ensurePlayerSocialSchema(this.database);
        // A failed cancellation cannot be followed by a durable roster change
        // while disk still contains its old queued roster.
        await this.lobby.flush(); await this.cleanup(); return await work();
      }
      catch (error) { throw error instanceof ApiError ? error : new ApiError(503, 'party_persistence_unavailable'); }
    });
    this.tail = operation.catch(() => {}); return operation;
  }
  current(account: Account): Promise<PartyView|null> {
    return this.run(async () => {
      const found = await this.forAccount(this.database, account.id), party = found ? await this.pruneOffline(found, account.id) : null;
      return party ? this.view(this.database, party) : null;
    });
  }
  create(account: Account, nickname?: string): Promise<PartyView> {
    return this.run(async () => {
      const label = roundNickname(nickname, account.nickname);
      const found = await this.forAccount(this.database, account.id), current = found ? await this.pruneOffline(found, account.id) : null;
      if (current) {
        if (nickname !== undefined) await this.updateNickname(this.database, current, account, label);
        return this.view(this.database, current);
      }
      return this.lobby.withPartyReservation([account.id], () => this.database.transaction(async database => {
        if (Number((await database.query<{count: string}>('SELECT count(*) AS count FROM parties')).rows[0].count) >= 1024)
          throw new ApiError(503, 'party_capacity');
        const party: PartyRow = { id: randomUUID(), leader_id: account.id, version: 1, created_at: this.now(), updated_at: this.now() };
        await database.query('INSERT INTO parties(id,leader_id,version,created_at,updated_at) VALUES($1,$2,$3,$4,$4)',
          [party.id, account.id, 1, this.now()]);
        await database.query('INSERT INTO party_members(party_id,account_id,joined_at,round_nickname) VALUES($1,$2,$3,$4)', [party.id, account.id, this.now(), label]);
        return this.view(database, party);
      }));
    });
  }
  invite(account: Account, inviteeAccountId: string): Promise<PartyInviteView> {
    return this.run(async () => {
      const party = await this.requiredParty(account), members = await this.members(this.database, party.id);
      this.leader(account, party); this.assertIdle(members, party.id);
      if (account.id === inviteeAccountId) throw new ApiError(400, 'cannot_invite_self');
      if (members.length >= PARTY_CAPACITY) throw new ApiError(409, 'party_full');
      this.assertInviteeInLobby(inviteeAccountId);
      return this.lobby.withPartyReservation([...members.map(member => member.id), inviteeAccountId], () => this.database.transaction(async database => {
        await this.assertFriends(database, account.id, inviteeAccountId);
        await this.replaceableSolo(database, inviteeAccountId);
        this.assertInviteeInLobby(inviteeAccountId);
        const prior = (await database.query<InviteRow>(`SELECT * FROM party_invites WHERE party_id=$1 AND invitee_id=$2 ORDER BY created_at DESC,id DESC LIMIT 1`,
          [party.id, inviteeAccountId])).rows[0];
        const now = this.now();
        if (prior && now < Number(prior.created_at) + PARTY_INVITE_COOLDOWN_MS) {
          if (prior.status === 'pending' && Number(prior.expires_at) > now) return this.sendInviteView(database, prior);
          throw new ApiError(429, 'party_invite_cooldown');
        }
        if (prior?.status === 'pending' && Number(prior.expires_at) > now) {
          // Refresh the same bounded pending row. The timestamp is its public
          // notification revision; retries inside the cooldown do not bump it.
          this.assertInviteeInLobby(inviteeAccountId);
          await database.query('UPDATE party_invites SET created_at=$1,updated_at=$1,expires_at=$2 WHERE id=$3',
            [now,now+120000,prior.id]);
          prior.created_at = prior.updated_at = now; prior.expires_at = now + 120000;
          return this.sendInviteView(database, prior);
        }
        if (prior?.status === 'pending') await database.query("UPDATE party_invites SET status='expired',updated_at=$1 WHERE id=$2", [now,prior.id]);
        const count = Number((await database.query<{count: string}>('SELECT count(*) AS count FROM party_invites WHERE party_id=$1', [party.id])).rows[0].count);
        const inbox = Number((await database.query<{count: string}>(`SELECT count(*) AS count FROM party_invites WHERE invitee_id=$1 AND status='pending'`, [inviteeAccountId])).rows[0].count);
        if (count >= 64 || inbox >= 32) throw new ApiError(429, 'party_invite_capacity');
        this.assertInviteeInLobby(inviteeAccountId);
        const row: InviteRow = { id: randomUUID(), party_id: party.id, inviter_id: account.id, invitee_id: inviteeAccountId,
          status: 'pending', created_at: now, updated_at: now, expires_at: now + 120000 };
        await database.query(`INSERT INTO party_invites(id,party_id,inviter_id,invitee_id,status,created_at,expires_at,updated_at)
          VALUES($1,$2,$3,$4,'pending',$5,$6,$5)`, [row.id,party.id,account.id,inviteeAccountId,row.created_at,row.expires_at]);
        return this.sendInviteView(database, row);
      }));
    });
  }
  invitations(account: Account, direction: 'incoming'|'outgoing' = 'incoming'): Promise<PartyInviteView[]> {
    return this.run(async () => {
      if (direction !== 'incoming' && direction !== 'outgoing') throw new ApiError(400,'invalid_invite_direction');
      const column = direction === 'outgoing' ? 'inviter_id' : 'invitee_id';
      const rows = (await this.database.query<InviteRow>(`SELECT * FROM party_invites WHERE ${column}=$1 AND status='pending' AND expires_at>$2
        ORDER BY created_at DESC,id DESC LIMIT 32`, [account.id, this.now()])).rows;
      return Promise.all(rows.map(row => this.inviteView(this.database, row)));
    });
  }
  accept(account: Account, inviteId: string, nickname?: string): Promise<{party: PartyView; invite: PartyInviteView}> {
    return this.run(async () => {
      const label = roundNickname(nickname, account.nickname);
      const invite = await this.requiredInvite(account, inviteId), party = (await this.database.query<PartyRow>('SELECT * FROM parties WHERE id=$1', [invite.party_id])).rows[0];
      if (!party) throw new ApiError(404, 'party_not_found');
      if (!await this.pruneOffline(party, account.id)) throw new ApiError(409, 'party_invite_expired');
      if (invite.status === 'accepted' && (await this.forAccount(this.database, account.id))?.id === party.id)
        return { party: await this.view(this.database, party), invite: await this.inviteView(this.database, invite) };
      this.pending(invite);
      const members = await this.members(this.database, party.id); this.assertIdle(members, party.id);
      return this.lobby.withPartyReservation([...members.map(member => member.id), account.id], () => this.database.transaction(async database => {
        if (party.leader_id !== invite.inviter_id) throw new ApiError(409, 'party_invite_expired');
        const previous = await this.replaceableSolo(database, account.id);
        await this.assertFriends(database, invite.inviter_id, account.id);
        if ((await this.members(database, party.id)).length >= PARTY_CAPACITY) throw new ApiError(409, 'party_full');
        if (previous) await database.query('DELETE FROM parties WHERE id=$1', [previous.id]);
        await database.query('INSERT INTO party_members(party_id,account_id,joined_at,round_nickname) VALUES($1,$2,$3,$4)', [party.id,account.id,this.now(),label]);
        await this.changed(database, party);
        await database.query(`UPDATE party_invites SET status='accepted',updated_at=$1 WHERE id=$2`, [this.now(), invite.id]);
        invite.status = 'accepted'; invite.updated_at = this.now();
        return { party: await this.view(database, party), invite: await this.inviteView(database, invite) };
      }));
    });
  }
  reject(account: Account, inviteId: string): Promise<void> {
    return this.run(async () => {
      const invite = await this.requiredInvite(account, inviteId); this.pending(invite);
      await this.database.query(`UPDATE party_invites SET status='rejected',updated_at=$1 WHERE id=$2`, [this.now(),invite.id]);
    });
  }
  leave(account: Account): Promise<PartyView|null> {
    return this.run(async () => {
      const found = await this.forAccount(this.database, account.id), party = found ? await this.pruneOffline(found, account.id) : null; if (!party) return null;
      const members = await this.members(this.database, party.id); this.assertIdle(members, party.id);
      return this.lobby.withPartyReservation(members.map(member => member.id), () => this.database.transaction(async database => {
        await database.query('DELETE FROM party_members WHERE party_id=$1 AND account_id=$2', [party.id,account.id]);
        const remaining = await this.members(database, party.id);
        if (!remaining.length) { await database.query('DELETE FROM parties WHERE id=$1', [party.id]); return null; }
        if (party.leader_id === account.id) {
          party.leader_id = remaining[0].id;
          await database.query(`UPDATE party_invites SET status='expired',updated_at=$1 WHERE party_id=$2 AND status='pending'`, [this.now(),party.id]);
        }
        await this.changed(database, party); return this.view(database, party);
      }));
    });
  }
  kick(account: Account, targetId: string): Promise<PartyView> {
    return this.run(async () => {
      const party = await this.requiredParty(account), members = await this.members(this.database, party.id);
      this.leader(account, party); this.assertIdle(members, party.id);
      if (targetId === account.id) throw new ApiError(400, 'cannot_kick_self');
      // Repeating an acknowledged/ambiguous kick cannot remove a different seat.
      if (!members.some(member => member.id === targetId)) return this.view(this.database, party);
      return this.lobby.withPartyReservation(members.map(member => member.id), () => this.database.transaction(async database => {
        await database.query('DELETE FROM party_members WHERE party_id=$1 AND account_id=$2', [party.id,targetId]);
        await database.query("UPDATE party_invites SET status='expired',updated_at=$1 WHERE party_id=$2 AND invitee_id=$3 AND status='pending'", [this.now(),party.id,targetId]);
        await this.changed(database, party); return this.view(database, party);
      }));
    });
  }
  match(account: Account, nickname?: string): Promise<MatchProgress> {
    return this.run(async () => {
      const label = roundNickname(nickname, account.nickname);
      const found = await this.forAccount(this.database, account.id);
      let party = found ? await this.pruneOffline(found, account.id) : null;
      // Solo team matchmaking still owns a real, persistent one-person party.
      if (!party) {
        this.lobby.assertAvailable([account.id]);
        const count = Number((await this.database.query<{count:string}>('SELECT count(*) AS count FROM parties')).rows[0].count);
        if (count >= 1024) throw new ApiError(503, 'party_capacity');
        party = await this.lobby.withPartyReservation([account.id], () => this.database.transaction(async database => {
          const row: PartyRow = {id:randomUUID(),leader_id:account.id,version:1,created_at:this.now(),updated_at:this.now()};
          await database.query('INSERT INTO parties(id,leader_id,version,created_at,updated_at) VALUES($1,$2,1,$3,$3)', [row.id,account.id,this.now()]);
          await database.query('INSERT INTO party_members(party_id,account_id,joined_at,round_nickname) VALUES($1,$2,$3,$4)', [row.id,account.id,this.now(),label]); return row;
        }));
      }
      this.leader(account, party);
      const view = await this.view(this.database, party);
      if (view.state === 'matching' && view.match) { await this.lobby.flush(); return view.match; }
      if (view.state !== 'idle') throw new ApiError(409, 'party_busy');
      if (nickname !== undefined) await this.updateNickname(this.database, party, account, label);
      const members = await this.members(this.database, party.id);
      const ordered = [members.find(member => member.id === party!.leader_id)!, ...members.filter(member => member.id !== party!.leader_id)];
      const difficulty=await teamAiDifficulty(this.database,ordered.map(member=>member.id));
      await this.database.query('UPDATE parties SET ai_difficulty=$1 WHERE id=$2',[difficulty,party.id]);
      party.ai_difficulty=difficulty;
      const attempt = this.lobby.matchParty(account, party.id, ordered, difficulty);
      await this.lobby.flush(); return attempt;
    });
  }
  nickname(account: Account, nickname: string): Promise<PartyView> {
    return this.run(async () => {
      const label = roundNickname(nickname, account.nickname), party = await this.requiredParty(account);
      await this.updateNickname(this.database, party, account, label);
      return this.view(this.database, party);
    });
  }
  cancel(account: Account, attemptId?: string): Promise<MatchProgress> {
    return this.run(async () => {
      const party = await this.requiredParty(account); this.leader(account, party);
      const match = attemptId ? this.lobby.matchStatus(account, attemptId) : (await this.view(this.database, party)).match;
      if (match?.partyId !== party.id) throw new ApiError(404, 'match_not_found');
      if (!match || attemptId && match.id !== attemptId) throw new ApiError(404, 'match_not_found');
      const result = this.lobby.cancel(account, match.id); await this.lobby.flush(); return result;
    });
  }

  private async forAccount(database: Database, id: string) {
    return (await database.query<PartyRow>('SELECT p.* FROM parties p JOIN party_members m ON m.party_id=p.id WHERE m.account_id=$1', [id])).rows[0];
  }
  private async requiredParty(account: Account) {
    const found = await this.forAccount(this.database, account.id), party = found ? await this.pruneOffline(found, account.id) : null;
    if (!party) throw new ApiError(404, 'party_not_found'); return party;
  }
  private async pruneOffline(party: PartyRow, requesterId: string): Promise<PartyRow|null> {
    const members = await this.members(this.database, party.id), states = members.map(member => this.lobby.current(member));
    // Running/assigning membership belongs to the live room and its reconnect
    // policy. Lobby presence expiry must never evict a player from a match.
    if (states.some(state => state.room || state.match?.state === 'assigning' || state.match?.state === 'assigned')) return party;
    const offline = members.filter(member => member.id !== requesterId && this.lobby.presenceOf(member.id).status === 'offline');
    if (!offline.length) return party;
    const queued = states.map(state => state.match).find(match => match?.partyId === party.id && match.state === 'queued');
    if (queued) {
      const leader = members.find(member => member.id === party.leader_id)!;
      this.lobby.cancel(leader, queued.id, false); await this.lobby.flush();
    }
    return this.lobby.withPartyReservation(members.map(member => member.id), () => this.database.transaction(async database => {
      const gone = offline.filter(member => this.lobby.presenceOf(member.id).status === 'offline');
      if (!gone.length) return party;
      const ids = gone.map(member => member.id);
      await database.query('DELETE FROM party_members WHERE party_id=$1 AND account_id=ANY($2::text[])', [party.id,ids]);
      const remaining = await this.members(database, party.id);
      if (!remaining.length) { await database.query('DELETE FROM parties WHERE id=$1', [party.id]); return null; }
      if (ids.includes(party.leader_id)) {
        party.leader_id = remaining[0].id;
        await database.query("UPDATE party_invites SET status='expired',updated_at=$1 WHERE party_id=$2 AND status='pending'", [this.now(),party.id]);
      }
      await this.changed(database, party); return party;
    }));
  }
  private async replaceableSolo(database: Database, accountId: string) {
    const party = await this.forAccount(database, accountId); if (!party) return undefined;
    const members = await this.members(database, party.id);
    if (members.length !== 1 || party.leader_id !== accountId) throw new ApiError(409, 'already_in_party');
    this.assertIdle(members, party.id); return party;
  }
  private async members(database: Database, id: string): Promise<PartyMember[]> {
    return (await database.query<PartyMember>(`SELECT a.id,a.username,a.nickname,COALESCE(m.round_nickname,a.nickname) AS "roundNickname" FROM accounts a JOIN party_members m ON m.account_id=a.id
      WHERE m.party_id=$1 ORDER BY m.joined_at,a.id`, [id])).rows;
  }
  private async updateNickname(database: Database, party: PartyRow, account: Account, label: string) {
    const members = await this.members(database, party.id);
    this.assertIdle(members, party.id);
    await this.lobby.withPartyReservation(members.map(member => member.id), () => database.transaction(async tx => {
      await tx.query('UPDATE party_members SET round_nickname=$1 WHERE party_id=$2 AND account_id=$3', [label,party.id,account.id]);
      await this.changed(tx, party);
    }));
  }
  private leader(account: Account, party: PartyRow) { if (party.leader_id !== account.id) throw new ApiError(403, 'party_leader_only'); }
  private assertIdle(members: Account[], partyId: string) {
    if (members.some(member => { const current = this.lobby.current(member); return current.room || current.match &&
      (current.match.state === 'queued' || current.match.state === 'assigning' || current.match.partyId === partyId); }))
      throw new ApiError(409, 'party_busy');
  }
  private async view(database: Database, party: PartyRow): Promise<PartyView> {
    const members = await this.members(database, party.id), states = members.map(member => this.lobby.current(member));
    const ownMatch = states.map(state => state.match).find(match => match?.partyId === party.id) ?? null;
    const state: PartyView['state'] = ownMatch && (ownMatch.state === 'queued' || ownMatch.state === 'assigning') ? 'matching' :
      ownMatch?.state === 'assigned' && states.some(state => state.room?.id === ownMatch.roomId) ? 'playing' :
      states.some(state => state.room || state.match) ? 'busy' : 'idle';
    const difficulty=ownMatch?aiDifficulty(ownMatch.aiDifficulty):await teamAiDifficulty(database,members.map(member=>member.id));
    return {id:party.id,leaderId:party.leader_id,version:Number(party.version),capacity:PARTY_CAPACITY,aiDifficulty:difficulty,state,
      members:members.map(member => ({...member,accountId:member.id,isLeader:member.id===party.leader_id})),match:ownMatch};
  }
  private async changed(database: Database, party: PartyRow) {
    party.version = Number(party.version) + 1;
    await database.query('UPDATE parties SET leader_id=$1,version=$2,updated_at=$3 WHERE id=$4', [party.leader_id,party.version,this.now(),party.id]);
  }
  private async assertFriends(database: Database, first: string, second: string) {
    await assertPartyInviteEligible(database, first, second, this.now());
  }
  private async requiredInvite(account: Account, id: string) {
    const row = (await this.database.query<InviteRow>('SELECT * FROM party_invites WHERE id=$1', [id])).rows[0];
    if (!row) throw new ApiError(404, 'party_invite_not_found');
    if (row.invitee_id !== account.id) throw new ApiError(403, 'party_invite_forbidden'); return row;
  }
  private pending(invite: InviteRow) {
    if (invite.status !== 'pending' || Number(invite.expires_at) <= this.now()) throw new ApiError(409, 'party_invite_expired');
  }
  private assertInviteeInLobby(accountId: string) {
    const presence = this.lobby.presenceOf(accountId);
    if (presence.status === 'offline') throw new ApiError(409, 'party_invitee_offline');
    if (presence.status !== 'lobby') throw new ApiError(409, 'party_invitee_not_in_lobby');
  }
  private async sendInviteView(database: Database, row: InviteRow) {
    const view = await this.inviteView(database, row);
    // SQL/relationship reads can outlive a presence lease. A final failure
    // rolls back a new send/refresh, without consuming the five-second window.
    this.assertInviteeInLobby(row.invitee_id);
    return view;
  }
  private async inviteView(database: Database, row: InviteRow): Promise<PartyInviteView> {
    const inviter = (await database.query<Account>('SELECT id,username,nickname FROM accounts WHERE id=$1', [row.inviter_id])).rows[0];
    return {id:row.id,partyId:row.party_id,inviterId:row.inviter_id,inviteeId:row.invitee_id,
      inviterNickname:inviter?.nickname??'',inviterUsername:inviter?.username??'',inviterRankLabel:(await new RankService(this.database).get(row.inviter_id,database)).label,
      status:row.status,createdAt:Number(row.created_at),updatedAt:Number(row.updated_at),
      resendAvailableAt:Number(row.created_at)+PARTY_INVITE_COOLDOWN_MS,expiresAt:Number(row.expires_at)};
  }
  private async cleanup() {
    if (this.now() - this.lastCleanup < 60000) return;
    const now = this.now();
    await this.database.query(`UPDATE party_invites SET status='expired',updated_at=$1 WHERE status='pending' AND expires_at<=$1`, [now]);
    await this.database.query('DELETE FROM party_invites WHERE updated_at<$1 AND status<>\'pending\'', [now-3600000]);
    const stale = (await this.database.query<PartyRow>('SELECT * FROM parties WHERE updated_at<$1 LIMIT 1024', [now-86400000])).rows;
    for (const party of stale) {
      const members = await this.members(this.database, party.id);
      if (members.every(member => !this.lobby.current(member).room && !this.lobby.current(member).match)) {
        try { await this.lobby.withPartyReservation(members.map(member => member.id), () =>
          this.database.query('DELETE FROM parties WHERE id=$1', [party.id])); }
        catch (error) { if (!(error instanceof ApiError && error.status === 409)) throw error; }
      }
    }
    this.lastCleanup = now;
  }
}
