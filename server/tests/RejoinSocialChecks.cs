using System.Collections.Concurrent;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

internal static class RejoinSocialChecks
{
    private static void Check(bool value,string code){if(!value)throw new InvalidOperationException(code);}
    private sealed class Peer(bool social=true):IRoomPeer,IDisposable
    {
        public readonly ConcurrentQueue<Envelope> Messages=new();
        public Guid Id{get;}=Guid.NewGuid();public CancellationTokenSource Lifetime{get;}=new();
        public string? CloseReason{get;private set;}public int MaxPayloadBytes=>IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes=>MaxPayloadBytes;public bool SupportsLatestState=>true;public bool SupportsCompactDeltas=>true;
        public bool SupportsMatchFeedback=>true;public bool SupportsSocialNotices=>social;
        public bool Send(byte[] bytes){Messages.Enqueue(Envelope.Parser.ParseFrom(bytes));return true;}
        public bool SendLatest(byte[] bytes)=>Send(bytes);
        public void Stop(string reason){CloseReason??=reason;try{Lifetime.Cancel();}catch(ObjectDisposedException){}}
        public void Dispose()=>Lifetime.Dispose();
        public int SocialCount=>Messages.Sum(message=>message.Feedback?.Social.Count??0);
        public async Task<Envelope> Feedback(int count)
        {
            var until=DateTime.UtcNow.AddSeconds(4);
            while(DateTime.UtcNow<until){var all=Messages.Where(message=>message.Feedback?.Social.Count>0).ToArray();if(all.Length>=count)return all[count-1];await Task.Delay(5);}
            throw new TimeoutException("social feedback missing "+CloseReason);
        }
    }
    private static AdmissionClaims Claims(RoomSpec spec,string account,int slot,string role="player",string? target=null,uint epoch=0)=>
        new(spec.RoomId,1,account,slot,role,DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30,Guid.NewGuid().ToString("N"),target,epoch,"观看者");
    public static async Task Run()
    {
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        string dir=Path.Combine(Path.GetTempPath(),"ball-rejoin-social-"+Guid.NewGuid().ToString("N"));
        var spec=new RoomSpec("social-request","SOCIAL-REJOIN",1,"free",14,0,100,
            [new("target",0,"目标"),new("returner",1,"旧名字"),new("legacy",2,"旧客户端")],DurationSeconds:720);
        var sim=new MatchSimulation(new MatchConfig(GameMode.Free,players:14,foodCount:0,duration:720,uniformStartMass:true));
        var cp=sim.CaptureCheckpoint();cp.Tick=100;Array.Clear(cp.VirusActive);
        for(int slot=0;slot<14;slot++)
        {
            cp.HumanControlled[slot]=slot<3;
            cp.Bodies[slot*16].Position=cp.Bodies[slot*16].Previous=new V2(20+slot%5*45,20+slot/5*65);
            cp.Bodies[slot*16].Velocity=cp.Bodies[slot*16].LastVelocity=cp.Bodies[slot*16].Impulse=default;
            cp.Bodies[slot*16].Mass=slot==1?10:slot==3?20:300+slot;cp.PlayerMass[slot]=cp.Bodies[slot*16].Mass;
        }
        try
        {
            await using var store=new RoomCheckpointStore(dir);
            var actor=new RoomActor(spec,logs.CreateLogger("social"),store,cp,new RoomAdmissionCheckpoint());
            using var target=new Peer();using var legacy=new Peer(false);
            Check(await actor.AttachAsync(target,Claims(spec,"target",0),CancellationToken.None),"target_attach");
            Check(await actor.AttachAsync(legacy,Claims(spec,"legacy",2),CancellationToken.None),"legacy_attach");
            using var watcher=new Peer();
            Check(await actor.AttachAsync(watcher,Claims(spec,"viewer",-1,"watch","target"),CancellationToken.None),"watch_attach");
            var watch=await target.Feedback(1);
            Check(watch.Feedback.Social.Single().Kind==SocialNoticeKind.Watching&&watch.Feedback.Social[0].ActorName=="观看者","watch_name_kind");
            Check(watcher.SocialCount==0&&legacy.SocialCount==0,"watch_notice_leaked_to_others");
            using var resumedWatcher=new Peer();
            Check(await actor.AttachAsync(resumedWatcher,Claims(spec,"viewer",-1,"watch","target"),CancellationToken.None),"watch_resume");
            await Task.Delay(80);Check(target.SocialCount==1,"watch_resume_spammed_notice");
            using var legacyWatcher=new Peer();
            Check(await actor.AttachAsync(legacyWatcher,Claims(spec,"legacy-viewer",-1,"watch","legacy"),CancellationToken.None),"legacy_watch_attach");
            await Task.Delay(50);Check(legacy.SocialCount==0,"unnegotiated_social_sent");
            var unusedOld=Claims(spec,"returner",1);
            await actor.RetireAsync("returner",CancellationToken.None);
            var left=store.PlayerHistory.Read(spec.RoomId,1,spec.RequestId)!.Results.Single(result=>result.AccountId=="returner");
            var replacement=await actor.AdmitLatePlayerAsync("new-player","西瓜","target",CancellationToken.None);
            Check(replacement.PlayerSlot==1,"old_seat_not_reused");
            Check(target.SocialCount==1,"reserved_but_unattached_join_announced");
            using var replacementPeer=new Peer();
            Check(await actor.AttachAsync(replacementPeer,Claims(spec,"new-player",1),CancellationToken.None),"new_join_attach");
            Check((await target.Feedback(2)).Feedback.Social.Single().Kind==SocialNoticeKind.Joined,"join_notice_missing");
            using var replacementRetry=new Peer();
            Check(await actor.AttachAsync(replacementRetry,Claims(spec,"new-player",1),CancellationToken.None),"join_reconnect");
            await Task.Delay(80);Check(target.SocialCount==2,"join_reconnect_spammed_notice");
            var returning=await actor.AdmitLatePlayerAsync("returner","新名字","target",CancellationToken.None);
            Check(returning.PlayerSlot!=1&&returning.AdmissionEpoch==1,"returner_did_not_get_new_stint");
            Check((await actor.AdmitLatePlayerAsync("returner","新名字","missing",CancellationToken.None))==returning,"return_retry_allocated_twice");
            using var stale=new Peer();Check(!await actor.AttachAsync(stale,unusedOld,CancellationToken.None),"old_unused_ticket_admitted");
            using var staleSameSlot=new Peer();Check(!await actor.AttachAsync(staleSameSlot,Claims(spec,"returner",returning.PlayerSlot),CancellationToken.None),"old_epoch_new_slot_admitted");
            using var returnPeer=new Peer();
            Check(await actor.AttachAsync(returnPeer,Claims(spec,"returner",returning.PlayerSlot,epoch:1),CancellationToken.None),"returner_attach");
            await target.Feedback(3);
            var roster=await actor.ParticipantsAsync(CancellationToken.None);
            Check(roster.AiSeats==10&&roster.CurrentMembers.Length==4&&roster.CurrentMembers.Count(member=>member.AccountId=="returner")==1&&
                roster.CurrentMembers.Any(member=>member.AccountId=="new-player"&&member.PlayerSlot==1),"return_roster_duplicated_or_other_player_lost");
            var state=new MatchFeedbackState();
            foreach(var message in target.Messages.Where(message=>message.Feedback is not null))state.Apply(message.Feedback,message.ServerTick,14);
            Check(state.TryDequeueSocial(out var first)&&first.Kind==SocialNoticeKind.Watching&&state.TryDequeueSocial(out var second)&&second.Kind==SocialNoticeKind.Joined,"social_read_model");
            await actor.DisposeAsync();
            var saved=store.LoadAll().Single();
            await using var restored=new RoomActor(spec,logs.CreateLogger("restore"),store,saved.Checkpoint,saved.Admission);
            roster=await restored.ParticipantsAsync(CancellationToken.None);
            Check(roster.CurrentMembers.Count(member=>member.AccountId=="returner")==1&&roster.AiSeats==10&&
                saved.Checkpoint.HumanControlled[returning.PlayerSlot],"restart_retired_returner_or_lost_epoch");
            Check(store.PlayerHistory.Read(spec.RoomId,1,spec.RequestId)!.Results.Single(result=>result.AccountId=="returner")==left,"return_rewrote_frozen_history");
            using var restoredPeer=new Peer();
            Check(await restored.AttachAsync(restoredPeer,Claims(spec,"returner",returning.PlayerSlot,epoch:1),CancellationToken.None),"restart_return_attach");
        }
        finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
        Console.WriteLine("REJOIN_SOCIAL_CHECKS PASS explicit_leave_rejoin_reallocated_slot epoch_stale_ticket durable_restart immutable_departure reserve10 targeted_watch_join legacy_negotiation reconnect_no_spam");
    }
}
