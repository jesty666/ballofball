using System.Net;
using System.Text.Json;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static partial class MatchVoiceChecks
{
    private static async Task Floor()
    {
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Error));var clock=new Clock();
        await using var registry=new RoomRegistry(logs,timeProvider:clock);
        var spec=new RoomSpec("voice-floor","VOICE-FLOOR",1,"free",3,0,300,[new("a",0,"苹果"),new("b",1,"伞"),new("c",2,"旧客户端")],DurationSeconds:720);
        var actor=registry.Provision(spec);using var first=new Peer(floor:true);using var second=new Peer(floor:true);using var legacy=new Peer();using var watch=new Peer(floor:true);
        foreach(var (peer,account,slot,role,target) in new[]{(first,"a",0,"player",(string?)null),(second,"b",1,"player",null),(legacy,"c",2,"player",null),(watch,"viewer",-1,"watch","a")})
        {peer.Actor=actor;Check(await actor.AttachAsync(peer,Claims(spec,account,slot,role,target),default),"floor_attach");}
        await Until(()=>first.Messages.Any(m=>m.VoiceFloor!=null)&&second.Messages.Any(m=>m.VoiceFloor!=null)&&watch.Messages.Any(m=>m.VoiceFloor!=null));
        Check(!legacy.Messages.Any(m=>m.VoiceFloor!=null)&&!legacy.Messages.First(m=>m.VoiceSession!=null).VoiceSession.FloorControl,"floor_legacy_wire_changed");
        string idA=Guid.NewGuid().ToString("N"),idB=Guid.NewGuid().ToString("N");
        var attempts=new[]{actor.ChangeVoiceFloorAsync(first.Token,idA,false,default),actor.ChangeVoiceFloorAsync(second.Token,idB,false,default)};
        try{await Task.WhenAll(attempts);}catch(VoiceRequestException){}
        Check(attempts.Count(t=>t.IsCompletedSuccessfully)==1&&attempts.Count(t=>t.Exception?.InnerException is VoiceRequestException{Status:409})==1,"simultaneous_owners");
        bool firstWon=attempts[0].IsCompletedSuccessfully;var owner=firstWon?first:second;var other=firstWon?second:first;string id=firstWon?idA:idB;
        var clip=VoiceCodec.Encode(Tone(16000,1,1),1,16000);int ownerSlot=firstWon?0:1;
        await Until(()=>other.Messages.Last(m=>m.VoiceFloor!=null).VoiceFloor.Busy);
        var state=new RoomVoiceState();state.Configure(other.Messages.First(m=>m.VoiceSession!=null).VoiceSession);
        var busy=other.Messages.Last(m=>m.VoiceFloor!=null).VoiceFloor;state.ApplyFloor(busy,3);
        Check(state.FloorBusy&&state.FloorSpeakerSlot==ownerSlot&&!state.FloorPlayback,"floor_client_not_busy");
        var bad=busy.Clone();bad.RemainingMillis=15001;Invalid(()=>state.ApplyFloor(bad,3));
        state.ApplyFloor(busy,3);Check(state.FloorRevision==busy.Revision,"duplicate_floor_mutation");
        await Error(()=>actor.ChangeVoiceFloorAsync(watch.Token,Guid.NewGuid().ToString("N"),false,default),403,"voice_spectator_read_only");
        await Error(()=>actor.UploadVoiceAsync(legacy.Token,Guid.NewGuid().ToString("N"),clip,default),409,"voice_busy");
        await Error(()=>actor.UploadVoiceAsync(other.Token,Guid.NewGuid().ToString("N"),clip,default),409,"voice_floor_lost");
        clock.Advance(1100);var retry=await actor.ChangeVoiceFloorAsync(owner.Token,id,false,default);
        Check(retry.RemainingMillis==13900,"retry_renewed_floor");
        await actor.ChangeVoiceFloorAsync(other.Token,id,true,default);
        await Error(()=>actor.ChangeVoiceFloorAsync(other.Token,Guid.NewGuid().ToString("N"),false,default),409,"voice_busy");
        string cancelled=Guid.NewGuid().ToString("N");await actor.ChangeVoiceFloorAsync(other.Token,cancelled,true,default);
        await Error(()=>actor.ChangeVoiceFloorAsync(other.Token,cancelled,false,default),409,"voice_floor_cancelled");
        await Error(()=>actor.UploadVoiceAsync(owner.Token,Guid.NewGuid().ToString("N"),clip,default,"wrong"),409,"voice_floor_lost");
        var receipt=await actor.UploadVoiceAsync(owner.Token,Guid.NewGuid().ToString("N"),clip,default,id);
        await Until(()=>other.Messages.Last(m=>m.VoiceFloor!=null).VoiceFloor.Playback);
        Check((await actor.ReadVoiceAsync(other.Token,receipt.ClipId,default)).Bytes.SequenceEqual(clip),"floor_payload");
        await actor.ChangeVoiceFloorAsync(owner.Token,id,true,default);
        await Error(()=>actor.ChangeVoiceFloorAsync(other.Token,Guid.NewGuid().ToString("N"),false,default),409,"voice_busy");
        clock.Advance(2501);id=Guid.NewGuid().ToString("N");await actor.ChangeVoiceFloorAsync(other.Token,id,false,default);
        actor.Leave(other.Id);await Until(()=>watch.Messages.Last(m=>m.VoiceFloor!=null).VoiceFloor.Busy==false);
        await Error(()=>actor.AuthorizeVoiceAsync(other.Token,true,default),401,"voice_session_expired");
        clock.Advance(5001);id=Guid.NewGuid().ToString("N");await actor.ChangeVoiceFloorAsync(owner.Token,id,false,default);
        clock.Advance(15001);var expired=await actor.ChangeVoiceFloorAsync(owner.Token,Guid.NewGuid().ToString("N"),false,default);
        Check(expired.RemainingMillis==15000,"lease_did_not_expire");
        // HTTP lifecycle uses the same actor arbitration, never client-only disabling.
        await actor.ChangeVoiceFloorAsync(owner.Token,expired.LeaseId,true,default);
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Services.AddSingleton(registry);
        await using var app=builder.Build();app.MapRoomVoice();await app.StartAsync();using var client=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};
        async Task<HttpResponseMessage> Change(string method,string token,string requestId)
        {
            using var req=new HttpRequestMessage(new HttpMethod(method),"/rooms/VOICE-FLOOR/voice/floor");req.Headers.Authorization=new("Bearer",token);req.Headers.Add("X-Ball-Voice-Id",requestId);return await client.SendAsync(req);
        }
        id=Guid.NewGuid().ToString("N");using(var response=await Change("POST",owner.Token,id))Check(response.IsSuccessStatusCode,"http_floor_claim");
        using(var response=await Change("POST",legacy.Token,Guid.NewGuid().ToString("N")))Check((int)response.StatusCode==400,"http_legacy_claim");
        using(var response=await Change("DELETE",owner.Token,id))Check(response.IsSuccessStatusCode,"http_floor_release");
        await app.StopAsync();
        Console.WriteLine("MATCH_VOICE_FLOOR PASS simultaneous_single_winner legacy_session_wire_omission legacy_upload_busy strict_client_state retry_no_renew nonowner_cannot_release cancel_before_claim upload_requires_lease playback_serialized disconnect_release expiry15s real_HTTP_lifecycle");
    }
}
