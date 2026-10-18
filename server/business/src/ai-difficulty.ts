import { ApiError } from './auth.js';
import type { Database } from './database.js';
import { RankRules, RankService, type PlayerRank } from './player-rank.js';

export type AiDifficulty = 1 | 2 | 3;
// Only for reading previously frozen metadata; new matchmaking derives rank.
const LEGACY_DEFAULT_AI_DIFFICULTY: AiDifficulty = 2;

export function aiDifficulty(value: unknown): AiDifficulty {
  if (value === undefined || value === null) return LEGACY_DEFAULT_AI_DIFFICULTY;
  if (value !== 1 && value !== 2 && value !== 3) throw new ApiError(400, 'invalid_ai_difficulty');
  return value;
}

export function aiDifficultyForRank(rank: PlayerRank): AiDifficulty {
  return rank.points>=RankRules.kingAt?3:rank.points>=RankRules.diamondAt?2:1;
}

export async function teamAiDifficulty(database: Database, accountIds: string[]): Promise<AiDifficulty> {
  return aiDifficultyForRank(await new RankService(database).highest(accountIds));
}
