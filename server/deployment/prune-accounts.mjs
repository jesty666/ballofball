// Run in a one-shot business image with BOTH services stopped, after a verified
// cold backup. Mount this file at /app/deployment/prune-accounts.mjs. No tokens,
// password hashes, account IDs or raw rows are printed.
import { openDatabase } from '../dist/database.js';
import { pruneAccounts, pruningKeepers } from '../dist/account-pruning.js';
import { mkdir, readFile, readdir, rename, stat, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
const [mode,directory,roomsDirectory,archiveDirectory,...usernames]=process.argv.slice(2);
if(!['--plan','--apply'].includes(mode)||!directory||!roomsDirectory||!archiveDirectory||!usernames.length)
  throw new Error('Usage: --plan|--apply database-directory room-directory backup-archive-directory keep-usernames...');
const database=await openDatabase(undefined,resolve(directory));
try{
  const keep=await pruningKeepers(database,usernames),ids=new Set(keep.map(row=>row.id));
  const files=[],roomIds=new Set();
  const accountIds=value=>{
    const result=[];
    const visit=item=>{
      if(!item||typeof item!=='object')return;
      for(const [key,value]of Object.entries(item)){
        if(key==='accountId'&&typeof value==='string'&&value)result.push(value);
        else if(value&&typeof value==='object')visit(value);
      }
    };visit(value);return result;
  };
  const scan=async(base,relative='')=>{
    for(const entry of await readdir(base,{withFileTypes:true})){
      const local=join(relative,entry.name),path=join(base,entry.name);
      if(entry.isDirectory()){await scan(path,local);continue;}
      if(!entry.isFile()||!entry.name.endsWith('.json'))continue;
      const value=JSON.parse(await readFile(path,'utf8')),accounts=accountIds(value);
      if(accounts.some(id=>!ids.has(id))){files.push({path,relative:local});if(value.spec?.roomId)roomIds.add(value.spec.roomId);}
    }
  };
  await scan(resolve(roomsDirectory));
  if(mode==='--plan'){
    const count=Number((await database.query('SELECT count(*) AS count FROM accounts')).rows[0].count);
    console.log(JSON.stringify({beforeAccounts:count,keptUsernames:usernames,accountsToRemove:count-ids.size,roomFilesToArchive:files.length}));
  }else{
    const archive=resolve(archiveDirectory);await mkdir(archive,{recursive:true,mode:0o700});
    // Move stale authority/outbox files first; if any I/O fails, restore them
    // and leave the database transaction untouched. A full cold backup exists.
    const moved=[];let committed=false;
    try{
      for(const item of files){const destination=join(archive,item.relative);await mkdir(resolve(destination,'..'),{recursive:true,mode:0o700});
        try{await stat(destination);throw new Error('Archive path already exists');}catch(error){if(error.code!=='ENOENT')throw error;}
        await rename(item.path,destination);moved.push({...item,destination});}
      const result=await pruneAccounts(database,usernames,[...roomIds]);
      committed=true;
      result.archivedRoomFiles=files.length;
      await writeFile(join(archive,'prune-result.json'),JSON.stringify(result,null,2)+'\n',{mode:0o600});
      console.log(JSON.stringify(result));
    }catch(error){if(!committed)for(const item of moved.reverse())await rename(item.destination,item.path);throw error;}
  }
}finally{await database.close();}
