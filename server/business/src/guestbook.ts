import { randomUUID } from 'node:crypto';
import { ApiError, type Account } from './auth.js';
import type { Database } from './database.js';

export async function ensureGuestbookSchema(db: Database) {
  await db.query(`CREATE TABLE IF NOT EXISTS profile_messages (
    id text PRIMARY KEY, owner_id text NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    author_id text NOT NULL REFERENCES accounts(id) ON DELETE CASCADE, content text NOT NULL, created_at bigint NOT NULL
  )`);
  await db.query('CREATE INDEX IF NOT EXISTS profile_messages_owner_idx ON profile_messages(owner_id,created_at DESC,id)');
  await db.query('CREATE INDEX IF NOT EXISTS profile_messages_author_idx ON profile_messages(author_id,created_at DESC)');
  await db.query('CREATE TABLE IF NOT EXISTS profile_message_send_times (account_id text PRIMARY KEY REFERENCES accounts(id) ON DELETE CASCADE, sent_at bigint NOT NULL)');
  await db.query(`CREATE TABLE IF NOT EXISTS profile_message_likes (
    message_id text NOT NULL REFERENCES profile_messages(id) ON DELETE CASCADE,
    account_id text NOT NULL REFERENCES accounts(id) ON DELETE CASCADE, PRIMARY KEY(message_id,account_id)
  )`);
}
export class GuestbookService {
  constructor(private db: Database, private now=Date.now) {}
  async list(actor: Account, owner: string, offset=0, limit=6) {
    if (!(await this.db.query('SELECT id FROM accounts WHERE id=$1',[owner])).rows.length) throw new ApiError(404,'account_not_found');
    const total=Number((await this.db.query('SELECT count(*) AS count FROM profile_messages WHERE owner_id=$1',[owner])).rows[0].count);
    const rows=(await this.db.query(`SELECT m.*,a.username,a.nickname,
      (SELECT count(*) FROM profile_message_likes l WHERE l.message_id=m.id) AS likes,
      EXISTS(SELECT 1 FROM profile_message_likes l WHERE l.message_id=m.id AND l.account_id=$2) AS liked
      FROM profile_messages m JOIN accounts a ON a.id=m.author_id WHERE m.owner_id=$1
      ORDER BY m.created_at DESC,m.id DESC LIMIT $3 OFFSET $4`,[owner,actor.id,limit,offset])).rows;
    return {total,offset,limit,messages:rows.map(r=>({id:r.id,authorId:r.author_id,authorName:r.nickname,username:r.username,
      content:r.content,createdAt:Number(r.created_at),likes:Number(r.likes),isLiked:r.liked,
      canDelete:actor.id===r.author_id||actor.id===r.owner_id}))};
  }
  async post(actor: Account, owner: string, text: string) {
    const content=text.trim();
    if(!content||[...content].length>120||/[\u0000-\u001f\u007f]/u.test(content))throw new ApiError(400,'invalid_message');
    await this.db.transaction(async db=>{
      // Lock the sender so concurrent requests cannot bypass the persisted cooldown.
      await db.query('SELECT id FROM accounts WHERE id=$1 FOR UPDATE',[actor.id]);
      if(!(await db.query('SELECT id FROM accounts WHERE id=$1',[owner])).rows.length)throw new ApiError(404,'account_not_found');
      const last=(await db.query('SELECT sent_at AS last FROM profile_message_send_times WHERE account_id=$1',[actor.id])).rows[0]?.last;
      if(last!=null&&this.now()-Number(last)<5000)throw new ApiError(429,'message_cooldown');
      await db.query('INSERT INTO profile_messages VALUES($1,$2,$3,$4,$5)',[randomUUID(),owner,actor.id,content,this.now()]);
      await db.query('INSERT INTO profile_message_send_times VALUES($1,$2) ON CONFLICT(account_id) DO UPDATE SET sent_at=excluded.sent_at',[actor.id,this.now()]);
    });
  }
  async like(actor: Account, owner: string, id: string, enabled: boolean) {
    await this.db.transaction(async db=>{
      if(!(await db.query('SELECT id FROM profile_messages WHERE id=$1 AND owner_id=$2 FOR UPDATE',[id,owner])).rows.length)
        throw new ApiError(404,'message_not_found');
      if(enabled)await db.query('INSERT INTO profile_message_likes VALUES($1,$2) ON CONFLICT DO NOTHING',[id,actor.id]);
      else await db.query('DELETE FROM profile_message_likes WHERE message_id=$1 AND account_id=$2',[id,actor.id]);
    });
  }
  async remove(actor: Account, owner: string, id: string) {
    const result=await this.db.query('DELETE FROM profile_messages WHERE id=$1 AND owner_id=$2 AND (author_id=$3 OR owner_id=$3) RETURNING id',[id,owner,actor.id]);
    if(!result.rows.length)throw new ApiError(403,'message_delete_forbidden');
  }
}
