using System.Net;
using Ball.Network;
using Ball.RoomServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static partial class MatchVoiceChecks
{
    private static async Task TeamChannels()
    {
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Error));var clock=new Clock();
        await using var registry=new RoomRegistry(logs,timeProvider:clock);
        int[] slots=[0,1,2,3,4,5,6,7,8,9,10,11,15,16,20,21,25,26,30,31,35,36];
        var members=slots.Select(slot=>new MemberSpec("p"+slot,slot,"队员"+slot)).ToArray();
        var spec=new RoomSpec("team-voice","TEAM-VOICE",1,"teams",40,0,50,members,DurationSeconds:720);
        var actor=registry.Provision(spec);var peers=new Dictionary<int,Peer>();
        using var watchA=new Peer(floor:true);using var watchB=new Peer(floor:true);
        using var lateWatch=new Peer(floor:true);using var replacement=new Peer(floor:true);
        try
        {
            foreach(var member in members)
            {
                var peer=new Peer(floor:member.PlayerSlot!=9){Actor=actor};peers.Add(member.PlayerSlot,peer);
                Check(await actor.AttachAsync(peer,Claims(spec,member.AccountId,member.PlayerSlot),default),"team_voice_attach");
            }
            foreach(var (peer,account,target) in new[]{(watchA,"watch-a","p0"),(watchB,"watch-b","p5")})
            {peer.Actor=actor;Check(await actor.AttachAsync(peer,Claims(spec,account,-1,"watch",target),default),"team_watch_attach");}
            await Until(()=>peers.Values.All(p=>p.Messages.Any(m=>m.VoiceSession!=null))&&watchA.Messages.Any(m=>m.VoiceFloor!=null)&&watchB.Messages.Any(m=>m.VoiceFloor!=null));
            Check(!watchA.Messages.First(m=>m.VoiceSession!=null).VoiceSession.CanSpeak,"team_spectator_can_speak");
            string leaseA=Guid.NewGuid().ToString("N");await actor.ChangeVoiceFloorAsync(peers[0].Token,leaseA,false,default);
            await Until(()=>watchA.Messages.Last(m=>m.VoiceFloor!=null).VoiceFloor.Busy);
            Check(!peers[5].Messages.Last(m=>m.VoiceFloor!=null).VoiceFloor.Busy&&!watchB.Messages.Last(m=>m.VoiceFloor!=null).VoiceFloor.Busy,"team_a_disabled_team_b");
            Check(watchB.Messages.All(m=>m.VoiceFloor==null||m.VoiceFloor.SpeakerName==""),"other_team_speaker_identity_leaked");
            await Error(()=>actor.ChangeVoiceFloorAsync(peers[1].Token,Guid.NewGuid().ToString("N"),false,default),409,"voice_busy");
            await Error(()=>actor.ChangeVoiceFloorAsync(watchA.Token,Guid.NewGuid().ToString("N"),false,default),403,"voice_spectator_read_only");
            int[] leaders=[0,5,10,15,20,25,30,35];var leases=new Dictionary<int,string>{{0,leaseA}};
            foreach(int slot in leaders.Skip(1))leases.Add(slot,Guid.NewGuid().ToString("N"));
            await Task.WhenAll(leaders.Skip(1).Select(slot=>actor.ChangeVoiceFloorAsync(peers[slot].Token,leases[slot],false,default)));
            // A release on another team's connection must not release A.
            await actor.ChangeVoiceFloorAsync(peers[5].Token,leaseA,true,default);
            await Error(()=>actor.ChangeVoiceFloorAsync(peers[1].Token,Guid.NewGuid().ToString("N"),false,default),409,"voice_busy");
            foreach(int slot in leaders)
            {
                var floor=peers[slot].Messages.Last(m=>m.VoiceFloor!=null).VoiceFloor;
                Check(floor.Busy&&floor.SpeakerSlot==slot,"eight_teams_do_not_have_independent_floors");
            }
            var clip=VoiceCodec.Encode(Tone(16000,1,5),1,16000);
            var receipts=await Task.WhenAll(leaders.Select(slot=>actor.UploadVoiceAsync(peers[slot].Token,Guid.NewGuid().ToString("N"),clip,default,leases[slot])));
            await Until(()=>peers[4].Messages.Any(m=>m.VoiceNotice!=null)&&watchA.Messages.Any(m=>m.VoiceNotice!=null)&&watchB.Messages.Any(m=>m.VoiceNotice!=null));
            foreach(int slot in slots)
            {
                var messages=peers[slot].Messages.Where(m=>m.VoiceNotice!=null).ToArray();int leader=slot/5*5;
                Check(messages.Length==(slot==leader?0:1),"team_voice_missing_member_or_cross_team_echo");
                if(messages.Length>0)Check(messages[0].VoiceNotice.ClipId==receipts[Array.IndexOf(leaders,leader)].ClipId&&messages[0].VoiceNotice.SpeakerSlot==leader,"team_wrong_voice_channel");
            }
            Check(watchA.Messages.Single(m=>m.VoiceNotice!=null).VoiceNotice.ClipId==receipts[0].ClipId&&
                watchB.Messages.Single(m=>m.VoiceNotice!=null).VoiceNotice.ClipId==receipts[1].ClipId,"pinned_spectator_hears_wrong_team");
            Check((await actor.ReadVoiceAsync(peers[4].Token,receipts[0].ClipId,default)).Bytes.SequenceEqual(clip),"fourth_teammate_cannot_read");
            Check((await actor.ReadVoiceAsync(watchA.Token,receipts[0].ClipId,default)).Bytes.SequenceEqual(clip),"pinned_team_spectator_cannot_read");
            await Error(()=>actor.ReadVoiceAsync(peers[5].Token,receipts[0].ClipId,default),403,"voice_not_in_audience");
            await Error(()=>actor.ReadVoiceAsync(watchB.Token,receipts[0].ClipId,default),403,"voice_not_in_audience");
            await Error(()=>actor.UploadVoiceAsync(watchA.Token,Guid.NewGuid().ToString("N"),clip,default),403,"voice_spectator_read_only");
            lateWatch.Actor=actor;Check(await actor.AttachAsync(lateWatch,Claims(spec,"late-watch",-1,"watch","p0"),default),"late_team_watch_attach");
            await Until(()=>lateWatch.Messages.Any(m=>m.VoiceSession!=null));
            await Error(()=>actor.ReadVoiceAsync(lateWatch.Token,receipts[0].ClipId,default),403,"voice_not_in_audience");
            replacement.Actor=actor;Check(await actor.AttachAsync(replacement,Claims(spec,"p1",1),default),"team_voice_reconnect");
            await Until(()=>replacement.Messages.Any(m=>m.VoiceSession!=null));
            await Error(()=>actor.ReadVoiceAsync(peers[1].Token,receipts[0].ClipId,default),401,"voice_session_expired");
            await Error(()=>actor.ReadVoiceAsync(replacement.Token,receipts[0].ClipId,default),403,"voice_not_in_audience");
            // Real HTTP GET authorization, even when another team knows a clip ID.
            var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Services.AddSingleton(registry);
            await using(var app=builder.Build())
            {
                app.MapRoomVoice();await app.StartAsync();using var http=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};
                foreach(var (token,allowed) in new[]{(peers[2].Token,true),(watchA.Token,true),(peers[6].Token,false),(watchB.Token,false)})
                {
                    using var get=new HttpRequestMessage(HttpMethod.Get,"/rooms/TEAM-VOICE/voice/"+receipts[0].ClipId);get.Headers.Authorization=new("Bearer",token);
                    using var response=await http.SendAsync(get);
                    Check(response.StatusCode==(allowed?HttpStatusCode.OK:HttpStatusCode.Forbidden),"http_team_voice_scope");
                    if(allowed)Check((await response.Content.ReadAsByteArrayAsync()).SequenceEqual(clip),"http_team_voice_payload");
                }
                await app.StopAsync();
            }
            clock.Advance(6501);
            string nextB=Guid.NewGuid().ToString("N");await actor.ChangeVoiceFloorAsync(peers[5].Token,nextB,false,default);
            await Error(()=>actor.UploadVoiceAsync(peers[9].Token,Guid.NewGuid().ToString("N"),clip,default),409,"voice_busy");
            await actor.ChangeVoiceFloorAsync(peers[5].Token,nextB,true,default);
            var shortClip=VoiceCodec.Encode(Tone(16000,1,.2),1,16000);
            ulong aRevision=watchA.Messages.Last(m=>m.VoiceFloor!=null).VoiceFloor.Revision;
            for(int n=0;n<8;n++)
            {
                int slot=5+n%5;string lease=Guid.NewGuid().ToString("N");
                if(slot!=9)await actor.ChangeVoiceFloorAsync(peers[slot].Token,lease,false,default);
                await actor.UploadVoiceAsync(peers[slot].Token,Guid.NewGuid().ToString("N"),shortClip,default,slot==9?"":lease);
                clock.Advance(1701);
            }
            Check((await actor.ReadVoiceAsync(peers[2].Token,receipts[0].ClipId,default)).Bytes.SequenceEqual(clip),"another_team_evicted_private_clip");
            Check(watchA.Messages.Last(m=>m.VoiceFloor!=null).VoiceFloor.Revision==aRevision&&watchA.Messages.Count(m=>m.VoiceNotice!=null)==1,"other_team_changed_floor_or_voice_queue");
            Console.WriteLine("MATCH_TEAM_VOICE PASS eight_independent_floors simultaneous_eight_uploads all_four_teammates legacy_voice_client scoped_pinned_spectators no_cross_team_metadata real_HTTP_403 immutable_audience reconnect_no_replay per_channel_cache_eviction");
        }
        finally{foreach(var peer in peers.Values)peer.Dispose();}
    }
}
