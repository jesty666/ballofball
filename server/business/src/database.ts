import { PGlite } from '@electric-sql/pglite';
import pg from 'pg';
import { mkdir } from 'node:fs/promises';

export interface Database {
  readonly inTransaction?: boolean;
  query<T extends Record<string, unknown> = Record<string, unknown>>(sql: string, params?: unknown[]): Promise<{ rows: T[] }>;
  transaction<T>(work: (database: Database) => Promise<T>): Promise<T>;
  close(): Promise<void>;
}

export async function openDatabase(url: string | undefined, directory: string): Promise<Database> {
  let database: Database;
  if (url) {
    const pool = new pg.Pool({ connectionString: url, max: 8 });
    database = {
      query: async (sql, params) => pool.query(sql, params),
      transaction: async work => {
        const connection = await pool.connect();
        try {
          await connection.query('BEGIN');
          const scoped: Database = { inTransaction:true,query: async (sql, params) => connection.query(sql, params),
            transaction: () => { throw new Error('Nested transactions are not supported'); }, close: async () => {} };
          const result = await work(scoped); await connection.query('COMMIT'); return result;
        } catch (error) { await connection.query('ROLLBACK'); throw error; }
        finally { connection.release(); }
      },
      close: async () => pool.end(),
    };
  } else {
    if (directory !== 'memory://') await mkdir(directory, { recursive: true });
    const embedded = new PGlite(directory);
    database = {
      query: async (sql, params) => embedded.query(sql, params),
      transaction: async work => embedded.transaction(async tx => work({inTransaction:true,
        query: async (sql, params) => tx.query(sql, params),
        transaction: () => { throw new Error('Nested transactions are not supported'); }, close: async () => {},
      })),
      close: async () => embedded.close(),
    };
  }
  await database.query(`CREATE TABLE IF NOT EXISTS accounts (
    id text PRIMARY KEY, username text NOT NULL UNIQUE, nickname text NOT NULL,
    password_hash text NOT NULL, created_at bigint NOT NULL
  )`);
  await database.query(`CREATE TABLE IF NOT EXISTS sessions (
    id text PRIMARY KEY, account_id text NOT NULL REFERENCES accounts(id),
    access_hash text NOT NULL UNIQUE, refresh_hash text NOT NULL UNIQUE,
    access_expires bigint NOT NULL, refresh_expires bigint NOT NULL
  )`);
  await database.query(`CREATE TABLE IF NOT EXISTS friendships (
    id text PRIMARY KEY, requester_id text NOT NULL REFERENCES accounts(id),
    addressee_id text NOT NULL REFERENCES accounts(id), status text NOT NULL,
    created_at bigint NOT NULL, updated_at bigint NOT NULL,
    UNIQUE(requester_id, addressee_id),
    CHECK(requester_id <> addressee_id),
    CHECK(status IN ('pending', 'accepted', 'rejected'))
  )`);
  await database.query(`CREATE INDEX IF NOT EXISTS friendships_requester_idx ON friendships(requester_id, status)`);
  await database.query(`CREATE INDEX IF NOT EXISTS friendships_addressee_idx ON friendships(addressee_id, status)`);
  await database.query(`CREATE TABLE IF NOT EXISTS room_invites (
    id text PRIMARY KEY, room_id text NOT NULL, room_generation bigint NOT NULL,
    inviter_id text NOT NULL REFERENCES accounts(id), invitee_id text NOT NULL REFERENCES accounts(id),
    team integer NOT NULL, status text NOT NULL, created_at bigint NOT NULL,
    expires_at bigint NOT NULL, updated_at bigint NOT NULL,
    CHECK(inviter_id <> invitee_id), CHECK(team BETWEEN 1 AND 10),
    CHECK(status IN ('pending', 'accepted', 'rejected', 'expired'))
  )`);
  await database.query(`CREATE INDEX IF NOT EXISTS room_invites_invitee_idx ON room_invites(invitee_id, status, created_at)`);
  await database.query(`CREATE INDEX IF NOT EXISTS room_invites_room_idx ON room_invites(room_id, status, created_at)`);
  await database.query(`CREATE TABLE IF NOT EXISTS lobby_rooms (
    id text PRIMARY KEY, generation bigint NOT NULL, version bigint NOT NULL,
    name text NOT NULL, mode text NOT NULL, host_id text NOT NULL REFERENCES accounts(id),
    state text NOT NULL, allow_spectators boolean NOT NULL, request_id text NOT NULL,
    created_at bigint NOT NULL, expires_at bigint NOT NULL,
    CHECK(mode IN ('free', 'teams')),
    CHECK(state IN ('waiting', 'starting', 'running', 'finished', 'closed'))
  )`);
  await database.query(`CREATE INDEX IF NOT EXISTS lobby_rooms_state_idx ON lobby_rooms(state, created_at)`);
  await database.query(`ALTER TABLE lobby_rooms ADD COLUMN IF NOT EXISTS creation_permit TEXT`);
  await database.query('ALTER TABLE lobby_rooms ADD COLUMN IF NOT EXISTS provision_spec text');
  await database.query(`CREATE TABLE IF NOT EXISTS lobby_members (
    room_id text NOT NULL REFERENCES lobby_rooms(id) ON DELETE CASCADE,
    account_id text NOT NULL REFERENCES accounts(id), team integer NOT NULL,
    ready boolean NOT NULL, player_slot integer NOT NULL,
    PRIMARY KEY(room_id, account_id), UNIQUE(room_id, player_slot)
  )`);
  await database.query(`CREATE INDEX IF NOT EXISTS lobby_members_account_idx ON lobby_members(account_id, room_id)`);
  await database.query(`CREATE TABLE IF NOT EXISTS match_attempts (
    id text PRIMARY KEY, account_id text NOT NULL REFERENCES accounts(id), mode text NOT NULL,
    state text NOT NULL, version bigint NOT NULL, room_id text, created_at bigint NOT NULL,
    CHECK(mode IN ('free', 'teams')),
    CHECK(state IN ('queued', 'assigning', 'assigned', 'cancelled', 'expired'))
  )`);
  await database.query(`CREATE INDEX IF NOT EXISTS match_attempts_account_idx ON match_attempts(account_id, created_at)`);
  return database;
}
