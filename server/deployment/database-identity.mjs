// Offline verification only: pass a stopped database or a disposable cold copy.
// Emit counts/digests, never account records, password hashes or session tokens.
import { createHash } from 'node:crypto';
import { openDatabase } from '../dist/database.js';
const directory=process.argv[2];
if(!directory)throw new Error('An explicitly isolated database path is required');
const database=await openDatabase(undefined,directory);
try {
  const tables=(await database.query("SELECT table_name FROM information_schema.tables WHERE table_schema='public' AND table_type='BASE TABLE' ORDER BY table_name")).rows;
  const identity={};
  for(const {table_name:name} of tables) {
    if(!/^[a-z_][a-z0-9_]*$/.test(name))throw new Error('Unexpected table identifier');
    const rows=(await database.query(`SELECT * FROM "${name}"`)).rows
      .map(row=>JSON.stringify(row)).sort();
    identity[name]={rows:rows.length,sha256:createHash('sha256').update(JSON.stringify(rows)).digest('hex')};
  }
  process.stdout.write(JSON.stringify(identity)+'\n');
} finally { await database.close(); }
