import test from 'node:test';
import assert from 'node:assert/strict';
import { openDatabase } from '../src/database.js';
import { ensureGuestbookSchema,GuestbookService } from '../src/guestbook.js';
const a={id:'a',username:'alpha',nickname:'甲'},b={id:'b',username:'bravo',nickname:'乙'},c={id:'c',username:'charlie',nickname:'丙'};
test('guestbook permissions, durable cooldown, duplicate likes, pagination and cascade deletion',async()=>{
  const db=await openDatabase(undefined,'memory://');let now=10000;
  try{
    for(const actor of [a,b,c])await db.query('INSERT INTO accounts VALUES($1,$2,$3,$1,0)',[actor.id,actor.username,actor.nickname]);
    await ensureGuestbookSchema(db);const service=new GuestbookService(db,()=>now);
    await service.post(a,b.id,'  一起玩球吧  ');
    let page=await service.list(c,b.id);assert.equal(page.messages[0].content,'一起玩球吧');assert.equal(page.messages[0].canDelete,false);
    const id=page.messages[0].id as string;
    assert.equal((await service.list(a,b.id)).messages[0].canDelete,true);assert.equal((await service.list(b,b.id)).messages[0].canDelete,true);
    await assert.rejects(service.remove(c,b.id,id),/message_delete_forbidden/);
    await service.like(c,b.id,id,true);await service.like(c,b.id,id,true);
    page=await service.list(c,b.id);assert.equal(page.messages[0].likes,1);assert.equal(page.messages[0].isLiked,true);
    await assert.rejects(service.like(c,c.id,id,true),/message_not_found/);
    await service.like(c,b.id,id,false);assert.equal((await service.list(c,b.id)).messages[0].likes,0);
    await service.remove(b,b.id,id);
    // Deleting a message cannot reset its sender's rate limit.
    await assert.rejects(service.post(a,b.id,'刷屏'),/message_cooldown/);
    now+=5000;await service.post(a,b.id,'第二条');
    await assert.rejects(service.post(c,b.id,'\n'),/invalid_message/);await assert.rejects(service.post(c,b.id,'x'.repeat(121)),/invalid_message/);
    await assert.rejects(service.post(c,'missing','你好'),/account_not_found/);
    for(let i=0;i<7;i++){now+=5000;await service.post(a,b.id,'消息'+i);}
    page=await service.list(c,b.id,6,6);assert.equal(page.total,8);assert.equal(page.messages.length,2);
    const first=(await service.list(a,b.id)).messages[0].id as string;await service.like(c,b.id,first,true);await service.remove(a,b.id,first);
    assert.equal((await db.query('SELECT * FROM profile_message_likes WHERE message_id=$1',[first])).rows.length,0);
    now+=5000;
    const attempts=await Promise.allSettled([service.post(a,b.id,'并发1'),service.post(a,b.id,'并发2')]);
    assert.equal(attempts.filter(r=>r.status==='fulfilled').length,1);
  }finally{await db.close();}
});

test('guestbook HTTP authentication and owner/author authorization',async()=>{
  const {createApp}=await import('../src/app.js');
  const database=await openDatabase(undefined,'memory://');
  const host={async prepare(){return {bootEpoch:'1',nonce:'1'};},async provision(){},async retire(){},async remove(){},async health(){return true;},async exists(){return false;},async reconcileOrFence(){return 'fenced' as const;}};
  const {app,auth}=await createApp({database,roomHost:host,maintenance:false,logger:false,ticketKey:'guestbook-http-at-least-32-characters',publicRoomUrl:'ws://localhost'});
  try{
    const users=[];for(const name of ['guestbook_a','guestbook_b','guestbook_c']){await auth.register(name,name,'test-password-123');users.push(await auth.login(name,'test-password-123'));}
    const [author,owner,stranger]=users,url='/v1/players/'+owner.account.id+'/messages';
    const call=(who:typeof author,method:'GET'|'POST'|'DELETE',path:string,payload?:object)=>app.inject({method,url:path,payload,headers:{authorization:'Bearer '+who.accessToken}});
    assert.equal((await app.inject({method:'GET',url})).statusCode,401);
    assert.equal((await call(author,'POST',url,{content:'你好呀'})).statusCode,200);
    assert.equal((await call(author,'POST',url,{content:'太快了'})).statusCode,429);
    const entry=(await call(stranger,'GET',url)).json().messages[0];
    assert.equal(entry.canDelete,false);assert.equal(entry.authorId,author.account.id);
    assert.equal((await call(stranger,'POST',url+'/'+entry.id+'/like',{enabled:true})).statusCode,200);
    assert.equal((await call(stranger,'DELETE',url+'/'+entry.id)).statusCode,403);
    assert.equal((await call(owner,'DELETE',url+'/'+entry.id)).statusCode,200);
    assert.equal((await call(author,'GET',url)).json().total,0);
    assert.equal((await call(author,'GET',url+'?limit=999')).statusCode,400);
  }finally{await app.close();}
});
