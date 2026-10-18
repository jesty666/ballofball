import type { CreationPermit, RoomHost } from './lobby.js';
import { ApiError } from './auth.js';
import { HistoryService } from './player-history.js';
import type { FinalLeaderboard } from './match-leaderboard.js';
import { completionFromHistory, type RoomCompletion } from './room-completion.js';
import type { AuthoritativePlayerResult, HistorySource, HistorySpecification } from './player-history.js';

export type HostHistorySnapshot = { schemaVersion: 1; spec: HistorySpecification;
  startedAtUnixMs: number | null; results: AuthoritativePlayerResult[]; leaderboard?: FinalLeaderboard | null;
  participants?: HistorySpecification['members'] | null; finalSeats?: HistorySpecification['members'] | null };
export type HostHistoryPage = { total: number; offset: number; limit: number; rooms: HostHistorySnapshot[] };
export interface HistoryReader {
  historyPage(offset: number, limit: number): Promise<HostHistoryPage>;
  historySnapshot(roomId: string, generation: number, requestId: string): Promise<HostHistorySnapshot | null>;
}

// Only transport availability may use a previously committed board. Invalid
// identities, malformed payloads and database/award errors must remain visible.
export class RoomHistoryUnavailableError extends ApiError {
  constructor(cause: unknown) { super(503,'room_history_unavailable'); this.cause=cause; }
}
function isHistoryTransportUnavailable(error: unknown): boolean {
  return error instanceof ApiError && error.status===503 && ['room_history_unavailable','room_host_unavailable'].includes(error.code) ||
    error instanceof TypeError && error.message==='fetch failed' ||
    error instanceof Error && ['AbortError','TimeoutError'].includes(error.name);
}

export class HistoryReconciler {
  private offset = 0;
  private pending?: Promise<{ processed: number; nextOffset: number; total: number }>;
  private lastError: string | null = null;
  private roomsInFlight = new Map<string, Promise<number>>();
  get lastSyncError(): string | null { return this.lastError; }
  constructor(private history: HistoryService, private reader: HistoryReader) {}

  private async harvest(snapshot: HostHistorySnapshot): Promise<number> {
    if (snapshot.schemaVersion !== 1 || !Array.isArray(snapshot.results)) throw new Error('invalid_host_history');
    let spec = await this.history.lookup(snapshot.spec.roomId, snapshot.spec.roomGeneration, snapshot.spec.requestId);
    if (!spec) {
      // A pre-feature room has no business source evidence. Persist that fact
      // explicitly instead of classifying it by a name such as "match".
      spec = await this.history.registerMatch({ ...snapshot.spec, source: 'unknown' });
    }
    if (snapshot.participants) await this.history.registerParticipants(spec,snapshot.participants);
    if (snapshot.leaderboard) await this.history.recordLeaderboard(spec, snapshot.leaderboard, snapshot.finalSeats ?? undefined);
    for (const result of snapshot.results) await this.history.record(spec, result);
    return snapshot.results.length;
  }

  private roomIdentity(roomId: string, generation: number, requestId: string) {
    return JSON.stringify([roomId,generation,requestId]);
  }

  private shareRoom(roomId: string, generation: number, requestId: string, work: () => Promise<number>): Promise<number> {
    const key=this.roomIdentity(roomId,generation,requestId), existing=this.roomsInFlight.get(key);
    if(existing) return existing;
    // No TTL cache or permanent per-match memory. Only current operations are
    // shared, and their count is bounded independently of persisted history.
    if(this.roomsInFlight.size>=256) return Promise.reject(new ApiError(503,'history_sync_busy'));
    const pending=work().then(processed=>{this.lastError=null;return processed;})
      .catch(error=>{this.lastError=error instanceof Error?error.message:String(error);throw error;})
      .finally(()=>{if(this.roomsInFlight.get(key)===pending)this.roomsInFlight.delete(key);});
    this.roomsInFlight.set(key,pending);return pending;
  }

  syncRoom(roomId: string, generation: number, requestId: string): Promise<number> {
    return this.shareRoom(roomId,generation,requestId,async()=>{
      let snapshot: HostHistorySnapshot | null;
      try { snapshot=await this.reader.historySnapshot(roomId,generation,requestId); }
      catch(error) { if(isHistoryTransportUnavailable(error)) throw new RoomHistoryUnavailableError(error);throw error; }
      if(snapshot&&(snapshot.spec.roomId!==roomId||snapshot.spec.roomGeneration!==generation||snapshot.spec.requestId!==requestId))
        throw new Error('invalid_host_history_identity');
      return snapshot?this.harvest(snapshot):0;
    });
  }

  pollPage(): Promise<{ processed: number; nextOffset: number; total: number }> {
    if (this.pending) return this.pending;
    const poll = async () => {
      const page = await this.reader.historyPage(this.offset, 50);
      if (!Number.isSafeInteger(page.total) || page.total < 0 || !Array.isArray(page.rooms) || page.rooms.length > 50 ||
          page.offset !== this.offset || page.rooms.length === 0 && this.offset < page.total)
        throw new Error('invalid_host_history_page');
      let processed = 0;
      for (const room of page.rooms) processed += await this.shareRoom(room.spec.roomId,room.spec.roomGeneration,
        room.spec.requestId,()=>this.harvest(room));
      const next = this.offset + page.rooms.length;
      this.offset = next >= page.total ? 0 : next;
      return { processed, nextOffset: this.offset, total: page.total };
    };
    this.pending = poll().then(result => { this.lastError = null; return result; })
      .catch(error => { this.lastError = error instanceof Error ? error.message : String(error); throw error; })
      .finally(() => { this.pending = undefined; });
    return this.pending;
  }
}

export class HistoryRoomHost implements RoomHost {
  participants(roomId: string,generation: number) {
    if(!this.inner.participants)throw new ApiError(503,'room_host_unavailable');
    return this.inner.participants(roomId,generation);
  }
  joinLate(roomId: string,generation: number,accountId: string,nickname: string,targetAccountId: string) {
    if(!this.inner.joinLate)throw new ApiError(503,'room_host_unavailable');
    return this.inner.joinLate(roomId,generation,accountId,nickname,targetAccountId);
  }
  readonly reconciler: HistoryReconciler;
  private known = new Map<string, HistorySpecification>();
  private reader: HistoryReader;
  constructor(private inner: RoomHost, private history: HistoryService,
    private metadata: (roomId: string) => { source: HistorySource; name?: string }, reader?: HistoryReader) {
    const transport = reader ?? inner as RoomHost & HistoryReader;
    if (typeof transport.historyPage !== 'function' || typeof transport.historySnapshot !== 'function')
      throw new Error('history_reader_required');
    this.reader = transport;
    this.reconciler = new HistoryReconciler(history, transport);
  }

  private async register(specification: object) {
    const spec = specification as HistorySpecification, metadata = this.metadata(spec.roomId);
    const registered = await this.history.registerMatch({ ...spec, source: metadata.source, roomName: metadata.name });
    this.known.set(spec.roomId, registered);
  }

  async completion(roomId: string, generation: number, requestId: string): Promise<RoomCompletion> {
    return this.inner.completion ? this.inner.completion(roomId,generation,requestId) :
      completionFromHistory(await this.reader.historySnapshot(roomId,generation,requestId),roomId,generation,requestId);
  }
  async prepare(specification: object): Promise<CreationPermit> {
    await this.register(specification);
    return this.inner.prepare(specification);
  }
  async provision(specification: object, permit: CreationPermit): Promise<void> {
    await this.register(specification);
    await this.inner.provision(specification, permit);
  }
  async retire(roomId: string, accountId: string): Promise<void> {
    await this.inner.retire(roomId, accountId);
    const known = this.known.get(roomId);
    await this.harvestAfterCommit(() => known
      ? this.reconciler.syncRoom(roomId, known.roomGeneration, known.requestId) : this.reconciler.pollPage());
  }
  async remove(roomId: string, generation: number): Promise<void> {
    await this.inner.remove(roomId, generation);
    const known = this.known.get(roomId);
    if (known?.roomGeneration === generation) {
      await this.harvestAfterCommit(() => this.reconciler.syncRoom(roomId, generation, known.requestId));
      this.known.delete(roomId);
    } else await this.harvestAfterCommit(() => this.reconciler.pollPage());
  }
  private async harvestAfterCommit(work: () => Promise<unknown>) {
    try { await work(); }
    catch { /* Authority already committed. lastSyncError remains observable; the durable outbox is retried by polling. */ }
  }
  async exists(roomId: string, generation: number, requestId: string, specification?: object): Promise<boolean> {
    const exists = await this.inner.exists(roomId, generation, requestId, specification);
    if (exists && specification) await this.register(specification);
    return exists;
  }
  async reconcileOrFence(roomId: string, generation: number, requestId: string, specification?: object): Promise<'existing' | 'fenced'> {
    const outcome = await this.inner.reconcileOrFence(roomId, generation, requestId, specification);
    if (outcome === 'existing' && specification) await this.register(specification);
    else if (outcome === 'fenced') this.known.delete(roomId);
    return outcome;
  }
  health(): Promise<boolean> { return this.inner.health(); }
}
