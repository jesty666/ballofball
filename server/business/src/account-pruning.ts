// Offline maintenance only. No HTTP route exposes this operation.
import { createHash } from 'node:crypto';
import type { Database } from './database.js';

const identifier = (value:string) => {
  if(!/^[a-z_][a-z0-9_]*$/.test(value))throw new Error('Unexpected database identifier');
  return '"'+value+'"';
};
export async function pruningKeepers(database:Database,usernames:string[]) {
  if(usernames.length<1||new Set(usernames).size!==usernames.length||usernames.some(name=>!name||name.length>64))
    throw new Error('Invalid keep-account list');
  const rows=(await database.query<{id:string;username:string}>(
    'SELECT id,username FROM accounts WHERE username=ANY($1::text[]) ORDER BY username',[usernames])).rows;
  if(rows.length!==usernames.length)throw new Error('A requested keep-account does not exist; nothing was removed');
  return rows;
}
export async function pruneAccounts(database:Database,usernames:string[],archivedRoomIds:string[]=[]) {
  return database.transaction(async db=>{
    const keep=await pruningKeepers(db,usernames),ids=keep.map(row=>row.id);
    const allTables=new Set((await db.query<{table_name:string}>(
      "SELECT table_name FROM information_schema.tables WHERE table_schema='public' AND table_type='BASE TABLE'")).rows.map(row=>row.table_name));
    const beforeCount=Number((await db.query<{count:string}>('SELECT count(*) AS count FROM accounts')).rows[0].count);
    const personal=['accounts','sessions','player_social','player_spore_grants','player_spore_loadouts','player_rank_awards','player_match_results'];
    const preserved=async()=>{
      const result:Record<string,{rows:number;sha256:string}>={};
      for(const table of personal)if(allTables.has(table)){
        const column=table==='accounts'?'id':'account_id';
        const rows=(await db.query(`SELECT * FROM ${identifier(table)} WHERE ${identifier(column)}=ANY($1::text[])`,[ids])).rows.map(row=>JSON.stringify(row)).sort();
        result[table]={rows:rows.length,sha256:createHash('sha256').update(JSON.stringify(rows)).digest('hex')};
      }
      return result;
    };
    const before=await preserved();const removed:Record<string,number>={};
    const del=async(table:string,where:string,params:unknown[]=[])=>{
      if(!allTables.has(table))return;
      const rows=(await db.query(`DELETE FROM ${identifier(table)} WHERE ${where} RETURNING 1`,params)).rows;
      removed[table]=(removed[table]??0)+rows.length;
    };
    const rooms=(await db.query<{id:string}>(`SELECT r.id FROM lobby_rooms r WHERE
      NOT(r.host_id=ANY($1::text[])) OR r.id=ANY($2::text[]) OR EXISTS
      (SELECT 1 FROM lobby_members m WHERE m.room_id=r.id AND NOT(m.account_id=ANY($1::text[])))`,[ids,archivedRoomIds])).rows.map(row=>row.id);
    const parties=allTables.has('parties')?(await db.query<{id:string}>(`SELECT p.id FROM parties p WHERE
      NOT(p.leader_id=ANY($1::text[])) OR EXISTS
      (SELECT 1 FROM party_members m WHERE m.party_id=p.id AND NOT(m.account_id=ANY($1::text[])))`,[ids])).rows.map(row=>row.id):[];
    await del('room_invites','room_id=ANY($1::text[])',[rooms]);
    await del('lobby_late_join_intents','room_id=ANY($1::text[]) OR NOT(target_id=ANY($2::text[]))',[rooms,ids]);
    await del('match_attempts',`room_id=ANY($1::text[]) OR party_id=ANY($2::text[]) OR EXISTS
      (SELECT 1 FROM jsonb_array_elements(COALESCE(group_members,'[]')::jsonb) member WHERE NOT((member->>'id')=ANY($3::text[])))`,[rooms,parties,ids]);
    await del('lobby_rooms','id=ANY($1::text[])',[rooms]);
    await del('parties','id=ANY($1::text[])',[parties]);
    // Discover all direct account foreign keys, including optional features.
    // Do not disable referential integrity or guess cascades on future tables.
    const references=(await db.query<{table_name:string;column_name:string}>(`SELECT k.table_name,k.column_name
      FROM information_schema.table_constraints t
      JOIN information_schema.key_column_usage k ON k.constraint_name=t.constraint_name AND k.constraint_schema=t.constraint_schema
      JOIN information_schema.constraint_column_usage c ON c.constraint_name=t.constraint_name AND c.constraint_schema=t.constraint_schema
      WHERE t.constraint_type='FOREIGN KEY' AND t.table_schema='public' AND c.table_name='accounts' AND c.column_name='id'
      ORDER BY k.table_name,k.column_name`)).rows;
    const columns=new Map<string,string[]>();
    for(const row of references)columns.set(row.table_name,[...(columns.get(row.table_name)??[]),row.column_name]);
    for(const [table,names]of columns)await del(table,names.map(name=>`NOT(${identifier(name)}=ANY($1::text[]))`).join(' OR '),[ids]);
    await del('accounts','NOT(id=ANY($1::text[]))',[ids]);
    await del('player_social_friend_migrations','NOT EXISTS(SELECT 1 FROM friendships f WHERE f.id=relation_id)');
    if(allTables.has('history_matches')){
      await del('history_matches',`NOT EXISTS(SELECT 1 FROM player_match_results r WHERE r.room_id=history_matches.room_id AND
        r.room_generation=history_matches.room_generation AND r.request_id=history_matches.request_id) AND NOT EXISTS
        (SELECT 1 FROM jsonb_array_elements(spec_json::jsonb->'members') m WHERE (m->>'accountId')=ANY($1::text[])) AND NOT EXISTS
        (SELECT 1 FROM history_participant_rosters p, jsonb_array_elements(p.participants_json::jsonb) m WHERE
        p.room_id=history_matches.room_id AND p.room_generation=history_matches.room_generation AND p.request_id=history_matches.request_id AND (m->>'accountId')=ANY($1::text[]))`,[ids]);
      for(const table of ['history_participant_rosters','match_final_leaderboards'])await del(table,`NOT EXISTS
        (SELECT 1 FROM history_matches h WHERE h.room_id=${identifier(table)}.room_id AND h.room_generation=${identifier(table)}.room_generation AND h.request_id=${identifier(table)}.request_id)`);
    }
    const after=await preserved();
    if(JSON.stringify(before)!==JSON.stringify(after))throw new Error('Protected personal data changed; transaction rolled back');
    const remaining=(await db.query<{username:string}>('SELECT username FROM accounts ORDER BY username')).rows.map(row=>row.username);
    if(JSON.stringify(remaining)!==JSON.stringify([...usernames].sort()))throw new Error('Unexpected remaining accounts; transaction rolled back');
    return{beforeAccounts:beforeCount,afterAccounts:remaining.length,deletedAccounts:beforeCount-remaining.length,
      keptUsernames:remaining,personalDataPreserved:true,preserved:after,removed,removedRooms:rooms.length};
  });
}
