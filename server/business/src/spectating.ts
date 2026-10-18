import { ApiError } from './auth.js';
import type { Lobby, Mode, RoomHost, RoomSpectatingSnapshot } from './lobby.js';

/** Short shared authority cache; each request rechecks current public membership.
 * No presence inference, persisted counts or test/demo players in production. */
export class SpectatingService {
  private cached?: { at:number; rooms:RoomSpectatingSnapshot[] };
  private pending?: Promise<RoomSpectatingSnapshot[]>;
  constructor(private lobby:Lobby,private host:RoomHost,private now=Date.now) {}
  private async authority():Promise<RoomSpectatingSnapshot[]> {
    if(this.cached && this.now()-this.cached.at<2000)return this.cached.rooms;
    if(this.pending)return this.pending;
    const pending=(async()=>{
      if(!this.host.spectating)throw new ApiError(503,'spectating_unavailable');
      let rooms:RoomSpectatingSnapshot[];
      try { rooms=await this.host.spectating(); } catch { throw new ApiError(503,'spectating_unavailable'); }
      if(!Array.isArray(rooms)||rooms.length>256||rooms.some(room=>!room||
          typeof room.roomId!=='string'||!Number.isInteger(room.roomGeneration)||room.roomGeneration<1||
          typeof room.requestId!=='string'||!['free','teams'].includes(room.mode)||!Array.isArray(room.players)||room.players.length>64||
          room.players.some(player=>!player||typeof player.accountId!=='string'||typeof player.nickname!=='string'||
            !Number.isInteger(player.playerSlot)||player.playerSlot<0||player.playerSlot>=64||
            !Number.isInteger(player.spectatorCount)||player.spectatorCount<0||player.spectatorCount>16)))
        throw new ApiError(503,'spectating_unavailable');
      this.cached={at:this.now(),rooms};return rooms;
    })();
    this.pending=pending;
    try{return await pending;}finally{if(this.pending===pending)this.pending=undefined;}
  }
  async list(selfId:string,mode:'all'|Mode='all',offset=0,limit=4) {
    const rooms=await this.authority();
    const byRoom=new Map(rooms.map(room=>[room.roomId,{room,players:new Map(room.players.map(player=>[player.accountId,player]))}]));
    const candidates=this.lobby.spectatingCandidates(selfId,mode);
    const players=candidates.flatMap(candidate=>{
      const live=byRoom.get(candidate.roomId);
      if(!live||live.room.roomGeneration!==candidate.roomGeneration||live.room.requestId!==candidate.requestId||live.room.mode!==candidate.mode)return [];
      const player=live.players.get(candidate.accountId);
      if(player?.playerSlot!==candidate.playerSlot)return [];
      return player?[{accountId:candidate.accountId,username:candidate.username,nickname:candidate.nickname,
        roundNickname:player.nickname,roomId:candidate.roomId,mode:candidate.mode,spectatorCount:player.spectatorCount}]:[];
    }).sort((a,b)=>b.spectatorCount-a.spectatorCount||a.accountId.localeCompare(b.accountId));
    const start=offset>=players.length?0:offset;
    return {mode,offset:start,limit,total:players.length,asOf:this.cached!.at,players:players.slice(start,start+limit)};
  }
}
