import { ApiError } from './auth.js';
import type { HostHistorySnapshot } from './history-room-host.js';

export type RoomCompletion = 'finished' | 'pending';
// The business wall clock is only a prompt to ask the authority. Its fixed
// simulation ticks can legitimately finish later after provisioning or a stall.
export function completionFromHistory(snapshot: HostHistorySnapshot | null, roomId: string,
  generation: number, requestId: string): RoomCompletion {
  if (!snapshot) return 'pending';
  if (snapshot.schemaVersion !== 1 || snapshot.spec?.roomId !== roomId || snapshot.spec.roomGeneration !== generation ||
    snapshot.spec.requestId !== requestId || !Array.isArray(snapshot.results)) throw new ApiError(503,'invalid_host_history_identity');
  const board = snapshot.leaderboard;
  if (board) {
    if (board.schemaVersion !== 1 || board.roomId !== roomId || board.roomGeneration !== generation || board.requestId !== requestId ||
      board.mode !== snapshot.spec.mode || board.phase !== 'finished' || !Array.isArray(board.rows) ||
      board.rows.length !== snapshot.spec.players) throw new ApiError(503,'invalid_host_final_leaderboard');
    return 'finished';
  }
  // Before final boards existed, only natural Finished produced a "finished"
  // human result. New hosts explicitly serialize leaderboard:null while playing.
  if (!Object.hasOwn(snapshot,'leaderboard') && snapshot.results.some(result=>result.outcome==='finished' &&
    result.schemaVersion===1 && result.roomId===roomId && result.roomGeneration===generation && result.requestId===requestId &&
    snapshot.spec.members.some(member=>member.accountId===result.accountId && member.playerSlot===result.playerSlot && member.nickname===result.nickname))) return 'finished';
  return 'pending';
}
