import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { once } from 'node:events';
import { HttpRoomHost } from '../src/lobby.js';
import { ApiError } from '../src/auth.js';
test('faulted authority is unavailable, never mistaken for a missing room that releases seats',async()=>{
  let rooms:object[]=[{roomId:'fault-room',roomGeneration:1,requestId:'fault-request',spec:{},faulted:false}];
  const server=createServer((_request,response)=>{response.setHeader('Content-Type','application/json');response.end(JSON.stringify(rooms));});
  server.listen(0,'127.0.0.1');await once(server,'listening');
  try{
    const address=server.address() as {port:number};const host=new HttpRoomHost('http://127.0.0.1:'+address.port,'test-only-key');
    assert.equal(await host.exists('fault-room',1,'fault-request'),true);
    rooms=[{roomId:'fault-room',roomGeneration:1,requestId:'fault-request',spec:{},faulted:true}];
    await assert.rejects(host.exists('fault-room',1,'fault-request'),e=>e instanceof ApiError&&e.status===503);
    rooms=[{roomId:'fault-room',roomGeneration:1,requestId:'fault-request',spec:{}}];
    assert.equal(await host.exists('fault-room',1,'fault-request'),true);
    rooms=[];assert.equal(await host.exists('fault-room',1,'fault-request'),false);
  }finally{server.closeAllConnections();await new Promise<void>((resolve,reject)=>server.close(e=>e?reject(e):resolve()));}
});
