import { createHmac, randomUUID, randomBytes } from 'node:crypto';
import { Account, ApiError } from './auth.js';
import type { Database } from './database.js';

export type Mode = 'free' | 'teams';
type Member = { account: Account; team: number; ready: boolean; slot: number };
type Room = { id: string; generation: number; version: number; name: string; mode: Mode; hostId: string;
  state: 'waiting' | 'starting' | 'running' | 'finished' | 'closed'; members: Map<string, Member>;
  allowSpectators: boolean; requestId: string; createdAt: number; expiresAt: number };
type MatchAttempt = { id: string; accountId: string; mode: Mode; state: 'queued' | 'assigning' | 'assigned' | 'cancelled' | 'expired';
  version: number; roomId?: string; createdAt: number };
type Presence = { account: Account; expiresAt: number; status: string; roomId?: string };
type RoomRow = { id: string; generation: string | number; version: string | number; name: string; mode: Mode; host_id: string;
  state: Room['state']; allow_spectators: boolean; request_id: string; created_at: string | number; expires_at: string | number };
type MemberRow = { room_id: string; account_id: string; team: number; ready: boolean; player_slot: number };
type AttemptRow = { id: string; account_id: string; mode: Mode; state: MatchAttempt['state']; version: string | number;
  room_id: string | null; created_at: string | number };
export interface RoomHost {
  provision(specification: object): Promise<void>;
  remove(roomId: string, generation: number): Promise<void>;
  retire(roomId: string, accountId: string): Promise<void>;
  health(): Promise<boolean>;
}

export class HttpRoomHost implements RoomHost {
  constructor(private url: string, private key: string) {}
  async provision(specification: object) {
    const reply = await fetch(`${this.url}/internal/rooms`, { method: 'POST', headers: { 'content-type': 'application/json',
      'x-ball-internal-key': this.key }, body: JSON.stringify(specification), signal: AbortSignal.timeout(5000) });
    if (!reply.ok) throw new ApiError(503, 'room_host_unavailable');
  }
  async remove(roomId: string, generation: number) {
    const reply = await fetch(`${this.url}/internal/rooms/${encodeURIComponent(roomId)}/${generation}`, { method: 'DELETE',
      headers: { 'x-ball-internal-key': this.key }, signal: AbortSignal.timeout(5000) });
    if (!reply.ok && reply.status !== 404) throw new ApiError(503, 'room_host_unavailable');
  }
  async health() {
    try { return (await fetch(`${this.url}/health`, { signal: AbortSignal.timeout(2000) })).ok; }
    catch { return false; }
  }
  async retire(roomId: string, accountId: string) {
    const reply = await fetch(`${this.url}/internal/rooms/${encodeURIComponent(roomId)}/retire`, { method: 'POST',
      headers: { 'content-type': 'application/json', 'x-ball-internal-key': this.key }, body: JSON.stringify({ accountId }),
      signal: AbortSignal.timeout(5000) });
    if (!reply.ok) throw new ApiError(503, 'room_host_unavailable');
  }
}

export class Lobby {
  private rooms = new Map<string, Room>();
  private membership = new Map<string, string>();
  private attempts = new Map<string, MatchAttempt>();
  private currentAttempt = new Map<string, string>();
  private presence = new Map<string, Presence>();
  private presenceVersion = 0;
  private maintenanceRunning = false;
  private restored = false;
  private persistenceTail: Promise<void> = Promise.resolve();
  constructor(private host: RoomHost, private ticketKey: string, private publicRoomUrl: string,
    private now: () => number = Date.now, private publicUdpUrl = '', private database?: Database) {}

  async restore() {
    if (this.restored || !this.database) { this.restored = true; return; }
    const rooms = await this.database.query<RoomRow>(`SELECT id,generation,version,name,mode,host_id,state,
      allow_spectators,request_id,created_at,expires_at FROM lobby_rooms WHERE state IN ('waiting','starting','running')
      ORDER BY created_at ASC`);
    const members = await this.database.query<MemberRow>(
      'SELECT room_id,account_id,team,ready,player_slot FROM lobby_members ORDER BY room_id,player_slot');
    const attempts = await this.database.query<AttemptRow>(
      `SELECT id,account_id,mode,state,version,room_id,created_at FROM match_attempts
       WHERE state IN ('queued','assigning','assigned') ORDER BY created_at ASC`);
    const accountIds = [...new Set([...rooms.rows.map(row => row.host_id), ...members.rows.map(row => row.account_id),
      ...attempts.rows.map(row => row.account_id)])];
    const accounts = accountIds.length ? await this.database.query<Account>(
      'SELECT id,username,nickname FROM accounts WHERE id = ANY($1)', [accountIds]) : { rows: [] as Account[] };
    const byAccount = new Map(accounts.rows.map(account => [account.id, account]));
    const memberRows = new Map<string, MemberRow[]>();
    for (const member of members.rows) {
      const list = memberRows.get(member.room_id) ?? [];
      list.push(member); memberRows.set(member.room_id, list);
    }
    for (const row of rooms.rows) {
      const host = byAccount.get(row.host_id), rows = memberRows.get(row.id) ?? [];
      if (!host || !rows.length) { this.scheduleRoomDelete(row.id); continue; }
      const room: Room = { id: row.id, generation: Number(row.generation), version: Number(row.version), name: row.name,
        mode: row.mode, hostId: row.host_id, state: row.state === 'starting' ? 'waiting' : row.state,
        members: new Map(), allowSpectators: row.allow_spectators, requestId: row.request_id,
        createdAt: Number(row.created_at), expiresAt: Number(row.expires_at) };
      for (const member of rows) {
        const account = byAccount.get(member.account_id);
        if (!account) continue;
        room.members.set(account.id, { account, team: member.team, ready: member.ready, slot: member.player_slot });
        if (!this.membership.has(account.id)) this.membership.set(account.id, room.id);
      }
      if (!room.members.size) { this.scheduleRoomDelete(room.id); continue; }
      this.rooms.set(room.id, room);
      if (room.state === 'running') {
        try { await this.host.provision(this.hostSpecification(room)); }
        catch { room.state = 'waiting'; room.version++; this.scheduleRoom(room); }
      } else if (room.state !== row.state) this.scheduleRoom(room);
    }
    for (const row of attempts.rows) {
      if (!byAccount.has(row.account_id)) { this.scheduleAttemptDelete(row.id); continue; }
      const state = row.state === 'assigning' ? 'queued' : row.state;
      const attempt: MatchAttempt = { id: row.id, accountId: row.account_id, mode: row.mode, state,
        version: Number(row.version), roomId: row.room_id ?? undefined, createdAt: Number(row.created_at) };
      this.attempts.set(attempt.id, attempt);
      const current = this.currentAttempt.get(attempt.accountId);
      if (!current || (this.attempts.get(current)?.createdAt ?? 0) <= attempt.createdAt) this.currentAttempt.set(attempt.accountId, attempt.id);
    }
    this.restored = true;
  }

  async flush() { await this.persistenceTail; }

  touch(account: Account) {
    const roomId = this.membership.get(account.id), room = roomId ? this.rooms.get(roomId) : undefined;
    const attempt = this.attempts.get(this.currentAttempt.get(account.id) ?? '');
    const status = room?.state === 'running' ? 'playing' : room ? 'room' : attempt?.state === 'queued' ? 'matching' : 'lobby';
    this.presence.set(account.id, { account, expiresAt: this.now() + 15000, status, roomId }); this.presenceVersion++;
  }
  offline(account: Account) { this.presence.delete(account.id); this.presenceVersion++; }
  online(offset: number, limit: number, search: string) {
    this.expirePresence();
    const all = [...this.presence.values()].filter(entry => entry.account.nickname.includes(search))
      .sort((a, b) => a.account.nickname.localeCompare(b.account.nickname) || a.account.id.localeCompare(b.account.id));
    return { asOf: this.now(), presenceVersion: this.presenceVersion, total: all.length, offset,
      players: all.slice(offset, offset + limit).map(entry => ({ accountId: entry.account.id, nickname: entry.account.nickname,
        status: entry.status, roomId: entry.roomId })) };
  }
  presenceOf(accountId: string) {
    this.expirePresence();
    const entry = this.presence.get(accountId);
    return entry ? { status: entry.status, roomId: entry.roomId } : { status: 'offline', roomId: undefined };
  }

  create(account: Account, mode: Mode, name: string, allowSpectators = true) {
    if (!name.trim()) throw new ApiError(400, 'invalid_room_name');
    this.ensureFree(account.id);
    if (this.rooms.size >= 256) throw new ApiError(503, 'lobby_capacity');
    const room: Room = { id: randomBytes(4).toString('hex').toUpperCase(), generation: 1, version: 1, name, mode,
      hostId: account.id, state: 'waiting', members: new Map(), allowSpectators, requestId: randomUUID(),
      createdAt: this.now(), expiresAt: 0 };
    room.members.set(account.id, { account, team: mode === 'teams' ? 1 : 0, ready: false, slot: 0 });
    this.rooms.set(room.id, room); this.membership.set(account.id, room.id); this.touch(account); this.scheduleRoom(room);
    return this.view(room);
  }
  list() { return [...this.rooms.values()].filter(room => room.state === 'waiting' || room.state === 'running').map(room => this.view(room)); }
  get(roomId: string) { return this.view(this.requiredRoom(roomId)); }
  current(account: Account) {
    const roomId = this.membership.get(account.id);
    return { room: roomId ? this.get(roomId) : null,
      match: this.attempts.get(this.currentAttempt.get(account.id) ?? '') ?? null };
  }
  join(account: Account, roomId: string, team: number) {
    const room = this.requiredRoom(roomId);
    if (room.members.has(account.id) && this.membership.get(account.id) === roomId) return this.view(room);
    this.assertCanJoin(account, roomId, team);
    const slot = this.allocateSlot(room, team);
    room.members.set(account.id, { account, team, slot, ready: false });
    this.membership.set(account.id, room.id); room.version++; this.touch(account); this.scheduleRoom(room); return this.view(room);
  }
  assertCanJoin(account: Account, roomId: string, team: number) {
    const room = this.requiredRoom(roomId);
    this.ensureFree(account.id);
    if (room.state !== 'waiting') throw new ApiError(409, 'room_not_waiting');
    if (room.members.size >= (room.mode === 'teams' ? 50 : 40)) throw new ApiError(409, 'room_full');
    this.checkTeam(room, team);
    return this.view(room);
  }
  assertCanInvite(account: Account, roomId: string, team: number) {
    const room = this.requiredRoom(roomId);
    this.requiredMember(room, account.id);
    if (room.mode !== 'teams' || room.state !== 'waiting') throw new ApiError(409, 'room_not_waiting');
    this.checkTeam(room, team);
    return this.view(room);
  }
  ready(account: Account, roomId: string, ready: boolean, team?: number) {
    const room = this.requiredRoom(roomId), member = this.requiredMember(room, account.id);
    if (room.state !== 'waiting') throw new ApiError(409, 'room_not_waiting');
    if (team !== undefined && team !== member.team) {
      this.checkTeam(room, team); member.slot = this.allocateSlot(room, team); member.team = team;
    }
    member.ready = ready; room.version++; this.scheduleRoom(room); return this.view(room);
  }
  async leave(account: Account, roomId: string) {
    const room = this.requiredRoom(roomId);
    if (!room.members.has(account.id)) return;
    if (room.state === 'starting') throw new ApiError(409, 'room_starting');
    if (room.state === 'running') await this.host.retire(room.id, account.id);
    room.members.delete(account.id); this.releaseMembership(account.id, room.id); room.version++;
    if (!room.members.size) { room.state = 'closed'; await this.host.remove(room.id, room.generation); this.rooms.delete(room.id); this.scheduleRoomDelete(room.id); }
    else { if (room.hostId === account.id) room.hostId = room.members.keys().next().value!; this.scheduleRoom(room); }
    this.touch(account);
  }
  async start(account: Account, roomId: string) {
    const room = this.requiredRoom(roomId);
    if (room.hostId !== account.id) throw new ApiError(403, 'host_only');
    if (room.state === 'running') return this.view(room);
    if (room.state !== 'waiting') throw new ApiError(409, 'room_starting');
    if ([...room.members.values()].some(member => !member.ready)) throw new ApiError(409, 'members_not_ready');
    room.state = 'starting'; room.version++; this.scheduleRoom(room);
    try {
      await this.host.provision(this.hostSpecification(room));
      room.state = 'running'; room.expiresAt = this.now() + 900000; room.version++;
      this.scheduleRoom(room);
      for (const member of room.members.values()) this.touch(member.account);
      return this.view(room);
    } catch (error) { room.state = 'waiting'; room.version++; this.scheduleRoom(room); throw error; }
  }
  ticket(account: Account, roomId: string, role: 'player' | 'watch') {
    const room = this.requiredRoom(roomId);
    if (room.state !== 'running') throw new ApiError(409, 'room_not_running');
    const member = room.members.get(account.id);
    if (role === 'player' && !member) throw new ApiError(403, 'not_room_member');
    if (role === 'watch' && (!room.allowSpectators || member)) throw new ApiError(403, 'spectate_not_allowed');
    const expiresAt = Math.floor(this.now() / 1000) + 30;
    const payload = Buffer.from(JSON.stringify({ roomId: room.id, roomGeneration: room.generation, accountId: account.id,
      playerSlot: role === 'player' ? member!.slot : -1, role, expiresAt, ticketId: randomUUID() })).toString('base64url');
    const ticket = `${payload}.${createHmac('sha256', this.ticketKey).update(payload).digest('base64url')}`;
    return { roomId: room.id, roomGeneration: room.generation, protocolVersion: 1, role,
      playerSlot: role === 'player' ? member!.slot : -1, expiresAt, ticket,
      endpoint: `${this.publicRoomUrl}/rooms/${room.id}`,
      udpEndpoint: this.publicUdpUrl ? `${this.publicUdpUrl}/rooms/${room.id}` : undefined };
  }

  match(account: Account, mode: Mode) {
    const prior = this.attempts.get(this.currentAttempt.get(account.id) ?? '');
    if (prior && (prior.state === 'queued' || prior.state === 'assigning')) return prior;
    this.ensureFree(account.id);
    if (this.attempts.size >= 4096) throw new ApiError(503, 'match_capacity');
    const attempt: MatchAttempt = { id: randomUUID(), accountId: account.id, mode, state: 'queued', version: 1, createdAt: this.now() };
    this.attempts.set(attempt.id, attempt); this.currentAttempt.set(account.id, attempt.id); this.touch(account); this.scheduleAttempt(attempt); return attempt;
  }
  matchStatus(account: Account, id: string) {
    const attempt = this.attempts.get(id);
    if (!attempt || attempt.accountId !== account.id) throw new ApiError(404, 'match_not_found');
    return attempt;
  }
  cancel(account: Account, id: string) {
    const attempt = this.matchStatus(account, id);
    if (attempt.state === 'queued') { attempt.state = 'cancelled'; attempt.version++; this.touch(account); this.scheduleAttempt(attempt); }
    return attempt;
  }

  async maintain() {
    if (this.maintenanceRunning) return;
    this.maintenanceRunning = true;
    try {
      this.expirePresence();
      const now = this.now();
      for (const attempt of this.attempts.values()) {
        if (attempt.state === 'queued' && now - attempt.createdAt > 30000) { attempt.state = 'expired'; attempt.version++; this.scheduleAttempt(attempt); }
        if (['cancelled', 'expired', 'assigned'].includes(attempt.state) && now - attempt.createdAt > 3600000) {
          this.attempts.delete(attempt.id); this.scheduleAttemptDelete(attempt.id);
        }
      }
      for (const room of this.rooms.values()) {
        if (room.state === 'running' && room.expiresAt <= now) {
          await this.host.remove(room.id, room.generation); room.state = 'finished'; room.version++; this.scheduleRoom(room);
          for (const member of room.members.values()) this.releaseMembership(member.account.id, room.id);
        }
        if ((room.state === 'finished' && now - room.expiresAt > 60000) || (room.state === 'waiting' && now - room.createdAt > 3600000)) {
          for (const member of room.members.values()) this.releaseMembership(member.account.id, room.id);
          this.rooms.delete(room.id); this.scheduleRoomDelete(room.id);
        }
      }
      for (const mode of ['free', 'teams'] as const) {
        const waiting = [...this.attempts.values()].filter(attempt => attempt.mode === mode && attempt.state === 'queued' &&
          this.presence.has(attempt.accountId)).slice(0, mode === 'teams' ? 50 : 40);
        if (!waiting.length || (waiting.length < 2 && now - waiting[0].createdAt < 5000)) continue;
        // Commit assignment before the first await; a concurrent cancel returns assigning/assigned.
        for (const attempt of waiting) { attempt.state = 'assigning'; attempt.version++; }
        const accounts = waiting.map(attempt => this.presence.get(attempt.accountId)!.account);
        const room: Room = { id: randomBytes(4).toString('hex').toUpperCase(), generation: 1, version: 1, name: mode === 'teams' ? '团战匹配' : '自由匹配',
          mode, hostId: accounts[0].id, state: 'waiting', members: new Map(), allowSpectators: true, requestId: randomUUID(), createdAt: now, expiresAt: 0 };
        accounts.forEach((account, index) => { const team = mode === 'teams' ? index % 10 + 1 : 0;
          room.members.set(account.id, { account, team, slot: mode === 'teams' ? (team - 1) * 5 + Math.floor(index / 10) : index, ready: true });
          this.membership.set(account.id, room.id); });
        this.rooms.set(room.id, room); this.scheduleRoom(room);
        try {
          await this.start(accounts[0], room.id);
          for (const attempt of waiting) { attempt.state = 'assigned'; attempt.roomId = room.id; attempt.version++; this.scheduleAttempt(attempt); }
        } catch {
          this.rooms.delete(room.id); this.scheduleRoomDelete(room.id);
          for (const attempt of waiting) { this.releaseMembership(attempt.accountId, room.id); attempt.state = 'queued'; attempt.version++; this.scheduleAttempt(attempt); }
        }
      }
    } finally { this.maintenanceRunning = false; }
  }

  private expirePresence() {
    for (const [id, entry] of this.presence) if (entry.expiresAt <= this.now()) { this.presence.delete(id); this.presenceVersion++; }
  }

  private scheduleRoom(room: Room) {
    if (!this.database) return;
    const snapshot = { id: room.id, generation: room.generation, version: room.version, name: room.name, mode: room.mode,
      hostId: room.hostId, state: room.state, allowSpectators: room.allowSpectators, requestId: room.requestId,
      createdAt: room.createdAt, expiresAt: room.expiresAt,
      members: [...room.members.values()].map(member => ({ accountId: member.account.id, team: member.team,
        ready: member.ready, playerSlot: member.slot })) };
    this.persistenceTail = this.persistenceTail.then(async () => {
      await this.database!.transaction(async database => {
        await database.query(`INSERT INTO lobby_rooms(id,generation,version,name,mode,host_id,state,allow_spectators,request_id,created_at,expires_at)
          VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)
          ON CONFLICT(id) DO UPDATE SET generation=excluded.generation,version=excluded.version,name=excluded.name,
          mode=excluded.mode,host_id=excluded.host_id,state=excluded.state,allow_spectators=excluded.allow_spectators,
          request_id=excluded.request_id,created_at=excluded.created_at,expires_at=excluded.expires_at`,
          [snapshot.id, snapshot.generation, snapshot.version, snapshot.name, snapshot.mode, snapshot.hostId, snapshot.state,
            snapshot.allowSpectators, snapshot.requestId, snapshot.createdAt, snapshot.expiresAt]);
        await database.query('DELETE FROM lobby_members WHERE room_id=$1', [snapshot.id]);
        for (const member of snapshot.members) await database.query(
          'INSERT INTO lobby_members(room_id,account_id,team,ready,player_slot) VALUES($1,$2,$3,$4,$5)',
          [snapshot.id, member.accountId, member.team, member.ready, member.playerSlot]);
      });
    }).catch(() => undefined);
  }

  private scheduleRoomDelete(roomId: string) {
    if (!this.database) return;
    this.persistenceTail = this.persistenceTail.then(async () => { await this.database!.query('DELETE FROM lobby_rooms WHERE id=$1', [roomId]); }).catch(() => undefined);
  }

  private scheduleAttempt(attempt: MatchAttempt) {
    if (!this.database) return;
    const snapshot = { ...attempt };
    this.persistenceTail = this.persistenceTail.then(async () => { await this.database!.query(`INSERT INTO match_attempts(id,account_id,mode,state,version,room_id,created_at)
      VALUES($1,$2,$3,$4,$5,$6,$7)
      ON CONFLICT(id) DO UPDATE SET account_id=excluded.account_id,mode=excluded.mode,state=excluded.state,
      version=excluded.version,room_id=excluded.room_id,created_at=excluded.created_at`,
      [snapshot.id, snapshot.accountId, snapshot.mode, snapshot.state, snapshot.version, snapshot.roomId ?? null, snapshot.createdAt]); }).catch(() => undefined);
  }

  private scheduleAttemptDelete(id: string) {
    if (!this.database) return;
    this.persistenceTail = this.persistenceTail.then(async () => { await this.database!.query('DELETE FROM match_attempts WHERE id=$1', [id]); }).catch(() => undefined);
  }

  private hostSpecification(room: Room) {
    return { requestId: room.requestId, roomId: room.id, roomGeneration: room.generation,
      mode: room.mode, players: room.mode === 'teams' ? 50 : 40, foodCount: 2850, playerStartMass: 100,
      members: [...room.members.values()].map(member => ({ accountId: member.account.id, playerSlot: member.slot,
        nickname: member.account.nickname })), allowSpectators: room.allowSpectators };
  }

  private releaseMembership(accountId: string, roomId: string) {
    // A retained finished room must not clear membership acquired in a later room.
    if (this.membership.get(accountId) === roomId) this.membership.delete(accountId);
  }
  private ensureFree(accountId: string) {
    if (this.membership.has(accountId)) throw new ApiError(409, 'already_in_room');
    const attempt = this.attempts.get(this.currentAttempt.get(accountId) ?? '');
    if (attempt?.state === 'queued' || attempt?.state === 'assigning') throw new ApiError(409, 'already_matching');
  }
  private requiredRoom(id: string) {
    const room = this.rooms.get(id); if (!room) throw new ApiError(404, 'room_not_found'); return room;
  }
  private requiredMember(room: Room, id: string) {
    const member = room.members.get(id); if (!member) throw new ApiError(403, 'not_room_member'); return member;
  }
  private checkTeam(room: Room, team: number) {
    if (room.mode === 'free') { if (team !== 0) throw new ApiError(400, 'invalid_team'); return; }
    if (!Number.isInteger(team) || team < 1 || team > 10) throw new ApiError(400, 'invalid_team');
    if ([...room.members.values()].filter(member => member.team === team).length >= 5) throw new ApiError(409, 'team_full');
  }
  private allocateSlot(room: Room, team: number) {
    const used = new Set([...room.members.values()].map(member => member.slot));
    const first = room.mode === 'teams' ? (team - 1) * 5 : 0, last = room.mode === 'teams' ? first + 5 : 40;
    for (let slot = first; slot < last; slot++) if (!used.has(slot)) return slot;
    throw new ApiError(409, 'team_full');
  }
  private view(room: Room) {
    return { id: room.id, generation: room.generation, version: room.version, name: room.name, mode: room.mode,
      hostId: room.hostId, state: room.state, allowSpectators: room.allowSpectators, expiresAt: room.expiresAt,
      capacity: room.mode === 'teams' ? 50 : 40,
      members: [...room.members.values()].map(member => ({ accountId: member.account.id, nickname: member.account.nickname,
        team: member.team, playerSlot: member.slot, ready: member.ready })) };
  }
}
