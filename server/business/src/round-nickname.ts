import { ApiError } from './auth.js';

export const ROUND_NICKNAME_LIMIT = 14;

// Already persisted room/queue labels are immutable match identities. Read the
// former 24-unit limit without rewriting them during recovery or assignment.
export function persistedRoundNickname(value: unknown, fallback: string): string {
  if (value === undefined) return fallback;
  if (typeof value !== 'string') throw new ApiError(400, 'invalid_round_nickname');
  const label = value.trim();
  if (!label.length || label.length > 24 || /[\u0000-\u001f\u007f]/.test(label))
    throw new ApiError(400, 'invalid_round_nickname');
  return label;
}

// New match labels are independent of the full login/profile account name.
// Old clients that omit a label get a bounded default, never a failed login.
export function roundNickname(value: unknown, fallback: string): string {
  if (value === undefined) {
    let label = fallback.trim();
    if (label.length > ROUND_NICKNAME_LIMIT) {
      let end = ROUND_NICKNAME_LIMIT;
      const last = label.charCodeAt(end - 1), next = label.charCodeAt(end);
      if (last >= 0xd800 && last <= 0xdbff && next >= 0xdc00 && next <= 0xdfff) end--;
      label = label.slice(0, end);
    }
    value = label || '你';
  }
  if (typeof value !== 'string') throw new ApiError(400, 'invalid_round_nickname');
  const label = value.trim();
  if (!label.length || label.length > ROUND_NICKNAME_LIMIT || /[\u0000-\u001f\u007f]/.test(label))
    throw new ApiError(400, 'invalid_round_nickname');
  return label;
}
