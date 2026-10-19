using System.Net;
using System.Net.Http.Json;
using Ball.RoomServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
internal static partial class MatchVoiceChecks
{
    public static async Task RunChat()
    {
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Error));var clock=new Clock();
        await using var registry=new RoomRegistry(logs,timeProvider:clock);
        var spec=new RoomSpec("chat-request","CHAT-ROOM",1,"free",2,0,50,[new("a",0,"甲"),new("b",1,"乙")],DurationSeconds:720);
        var actor=registry.Provision(spec);
        using var a=new Peer();using var b=new Peer();using var watcher=new Peer();using var resumed=new Peer();
        foreach(var (peer,id,slot,role,target) in new[]{(a,"a",0,"player",(string?)null),(b,"b",1,"player",null),(watcher,"w",-1,"watch","a")})
        {peer.Actor=actor;Check(await actor.AttachAsync(peer,Claims(spec,id,slot,role,target) with{DisplayName="观众"},default),"chat_attach");}
        await Until(()=>a.Messages.Any(m=>m.VoiceSession!=null)&&b.Messages.Any(m=>m.VoiceSession!=null)&&watcher.Messages.Any(m=>m.VoiceSession!=null));
        long cursor=(await actor.WatchChatAsync(a.Token,null,null,null,default)).Cursor;
        string idempotency=Guid.NewGuid().ToString("N");
        var sent=await actor.WatchChatAsync(watcher.Token,"加油！",idempotency,null,default);
        Check((await actor.WatchChatAsync(a.Token,null,null,cursor,default)).Messages.Single().Text=="加油！","target_did_not_receive_chat");
        Check((await actor.WatchChatAsync(b.Token,null,null,0,default)).Messages.Length==0,"message_leaked_to_other_player");
        Check((await actor.WatchChatAsync(a.Token,null,null,null,default)).Messages.Length==0,"new_poll_replayed_backlog");
        Check((await actor.WatchChatAsync(watcher.Token,"加油！",idempotency,null,default)).Cursor==sent.Cursor,"duplicate_post_created_message");
        await Error(()=>actor.WatchChatAsync(watcher.Token,"刷屏",Guid.NewGuid().ToString("N"),null,default),429,"message_cooldown");
        await Error(()=>actor.WatchChatAsync(a.Token,"伪造",Guid.NewGuid().ToString("N"),null,default),403,"chat_spectator_only");
        await Error(()=>actor.WatchChatAsync(watcher.Token,null,null,0,default),403,"chat_player_only");
        await Error(()=>actor.WatchChatAsync(new string('f',64),null,null,0,default),401,"voice_session_expired");
        clock.Advance(5001);
        await Error(()=>actor.WatchChatAsync(watcher.Token,"a\nb",Guid.NewGuid().ToString("N"),null,default),400,"invalid_message");
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Services.AddSingleton(registry);
        await using(var app=builder.Build())
        {
            app.MapRoomChat();await app.StartAsync();using var http=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};
            http.DefaultRequestHeaders.Authorization=new("Bearer",watcher.Token);
            using var response=await http.PostAsJsonAsync("/rooms/CHAT-ROOM/chat",new{text="HTTP留言",requestId=Guid.NewGuid().ToString("N")});
            Check(response.IsSuccessStatusCode,"http_chat_send_failed");
            http.DefaultRequestHeaders.Authorization=new("Bearer",a.Token);
            var reply=await http.GetFromJsonAsync<WatchChatReply>("/rooms/CHAT-ROOM/chat?after="+sent.Cursor);
            Check(reply!.Messages.Single().Text=="HTTP留言","http_chat_read_failed");
            http.DefaultRequestHeaders.Authorization=null;Check((await http.GetAsync("/rooms/CHAT-ROOM/chat")).StatusCode==HttpStatusCode.Unauthorized,"anonymous_chat_allowed");
            await app.StopAsync();
        }
        resumed.Actor=actor;Check(await actor.AttachAsync(resumed,Claims(spec,"a",0),default),"chat_resume");
        await Until(()=>resumed.Messages.Any(m=>m.VoiceSession!=null));
        Check((await actor.WatchChatAsync(resumed.Token,null,null,0,default)).Messages.Length==0,"reconnect_replayed_old_messages");
        clock.Advance(30001);Check((await actor.WatchChatAsync(b.Token,null,null,0,default)).Messages.Length==0,"expired_chat_visible");
        Console.WriteLine("WATCH_CHAT_CHECKS PASSED");
    }
}
