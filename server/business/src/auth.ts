import { randomBytes, randomUUID, createHash } from 'node:crypto';
import { hash, verify } from '@node-rs/argon2';
import type { Database } from './database.js';

export class ApiError extends Error {
  constructor(public status: number, public code: string) { super(code); }
}
export type Account = { id: string; username: string; nickname: string };
type AccountRow = Account & { password_hash: string };
export const tokenHash = (token: string) => createHash('sha256').update(token).digest('hex');
const seconds = () => Math.floor(Date.now() / 1000);

export class AuthService {
  constructor(private database: Database) {}

  async register(username: string, nickname: string, password: string): Promise<Account> {
    if (!nickname.trim()) throw new ApiError(400, 'invalid_nickname');
    username = username.toLowerCase();
    const account = { id: randomUUID(), username, nickname };
    const passwordHash = await hash(password, { memoryCost: 19456, timeCost: 2, parallelism: 1 });
    try {
      await this.database.query('INSERT INTO accounts(id,username,nickname,password_hash,created_at) VALUES($1,$2,$3,$4,$5)',
        [account.id, username, nickname, passwordHash, seconds()]);
    } catch (error) {
      if ((error as { code?: string }).code === '23505') throw new ApiError(409, 'username_taken');
      throw error;
    }
    return account;
  }

  async login(username: string, password: string) {
    const { rows } = await this.database.query<AccountRow>('SELECT id,username,nickname,password_hash FROM accounts WHERE username=$1', [username.toLowerCase()]);
    const row = rows[0];
    if (!row || !await verify(row.password_hash, password)) throw new ApiError(401, 'invalid_credentials');
    const account: Account = { id: row.id, username: row.username, nickname: row.nickname };
    return { account, ...await this.createSession(account.id, this.database) };
  }

  async refresh(refreshToken: string) {
    return this.database.transaction(async database => {
      // DELETE RETURNING makes rotation single-use under concurrent refresh.
      const { rows } = await database.query<{ account_id: string }>(
        'DELETE FROM sessions WHERE refresh_hash=$1 AND refresh_expires>$2 RETURNING account_id', [tokenHash(refreshToken), seconds()]);
      if (!rows[0]) throw new ApiError(401, 'invalid_refresh');
      const account = (await database.query<Account>('SELECT id,username,nickname FROM accounts WHERE id=$1', [rows[0].account_id])).rows[0];
      return { account, ...await this.createSession(account.id, database) };
    });
  }

  async authenticate(token: string | undefined): Promise<Account> {
    if (!token || token.length > 256) throw new ApiError(401, 'unauthorized');
    const { rows } = await this.database.query<Account>(`SELECT a.id,a.username,a.nickname FROM accounts a JOIN sessions s ON s.account_id=a.id
      WHERE s.access_hash=$1 AND s.access_expires>$2`, [tokenHash(token), seconds()]);
    if (!rows[0]) throw new ApiError(401, 'unauthorized');
    return rows[0];
  }

  async logout(accessToken: string) {
    await this.database.query('DELETE FROM sessions WHERE access_hash=$1', [tokenHash(accessToken)]);
  }

  private async createSession(accountId: string, database: Database) {
    const accessToken = randomBytes(32).toString('base64url'), refreshToken = randomBytes(48).toString('base64url');
    const accessExpiresAt = seconds() + 900, refreshExpiresAt = seconds() + 30 * 86400;
    await database.query('INSERT INTO sessions VALUES($1,$2,$3,$4,$5,$6)',
      [randomUUID(), accountId, tokenHash(accessToken), tokenHash(refreshToken), accessExpiresAt, refreshExpiresAt]);
    return { accessToken, refreshToken, accessExpiresAt, refreshExpiresAt };
  }
}
