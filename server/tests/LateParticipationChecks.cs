using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Ball.Domain;
using Ball.Network.V1;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

internal static class LateParticipationChecks
{
    private static void Check(bool value,string reason) { if(!value)throw new InvalidOperationException(reason); }
    private static async Task Reject(Func<Task> action,string code)
    { try { await action();throw new Exception("Expected rejection: "+code); }catch(InvalidOperationException error){Check(error.Message==code,error.Message);} }

    public static async Task Run()
    {
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        string directory=Path.Combine(Path.GetTempPath(),"ball-late-join-"+Guid.NewGuid().ToString("N"));
        var spec=new RoomSpec("late-request","LATE-JOIN",1,"free",50,0,100,
            Enumerable.Range(0,10).Select(slot=>new MemberSpec("original-"+slot,slot,"原玩家"+slot)).ToArray(),DurationSeconds:720);
        var simulation=new MatchSimulation(new MatchConfig(GameMode.Free,players:50,foodCount:0,duration:720,uniformStartMass:true));
        for(int owner=0;owner<50;owner++)simulation.SetHumanControlled(owner,owner<10);
        var checkpoint=simulation.CaptureCheckpoint();checkpoint.Tick=100;Array.Clear(checkpoint.VirusActive);
        for(int owner=0;owner<50;owner++)
        {
            var body=checkpoint.Bodies[owner*16];body.Position=body.Previous=new V2(15+(owner%10)*23,15+(owner/10)*43);
            body.Velocity=body.LastVelocity=body.Impulse=body.Steering=default;
            body.Mass=owner==10?10:owner==11?15:100+owner;
            checkpoint.Bodies[owner*16]=body;checkpoint.PlayerMass[owner]=body.Mass;
        }
        var fragment=checkpoint.Bodies[10*16];fragment.Mass=10;fragment.Generation=++checkpoint.Generation;fragment.MergeAt=10000;
        checkpoint.Bodies[10*16+1]=fragment;
        checkpoint.FragmentCounts[10]=2;checkpoint.PlayerMass[10]=20;
        checkpoint.PlayerAliveTicks![11]=80;checkpoint.PlayerBodyIngestions![11]=7;checkpoint.PlayerEliminations![11]=3;
        try
        {
            await using var store=new RoomCheckpointStore(directory);
            var actor=new RoomActor(spec,logs.CreateLogger("late"),store,checkpoint,new RoomAdmissionCheckpoint());
            var first=await actor.AdmitLatePlayerAsync("new-first","草莓","original-1",CancellationToken.None);
            Check(first.PlayerSlot==11,"Replacement selected the smallest fragment rather than smallest total AI mass");
            var snapshot=store.LoadAll().Single();
            Check(snapshot.Admission!.LatePlayers.Single()==first,"Join acknowledged before roster reached durable storage");
            Check(snapshot.Checkpoint.PlayerAliveTicks![11]==0&&snapshot.Checkpoint.PlayerBodyIngestions![11]==0&&
                snapshot.Checkpoint.PlayerEliminations![11]==0&&snapshot.Checkpoint.PlayerMass[11]==100,
                "New player inherited AI mass or match counters");
            Check(snapshot.Checkpoint.HumanControlled[11],"AI replacement did not acquire human authority");
            Check((await actor.AdmitLatePlayerAsync("new-first","草莓","gone-target",CancellationToken.None))==first,
                "Lost reply retry required a still-active target or acquired a second slot");
            var rest=await Task.WhenAll(Enumerable.Range(0,29).Select(index=>actor.AdmitLatePlayerAsync("new-"+index,
                "球友"+index,"original-1",CancellationToken.None)));
            var state=await actor.ParticipantsAsync(CancellationToken.None);
            Check(state.CurrentMembers.Length==40&&state.AiSeats==10&&state.LatePlayers.Length==30&&
                rest.Select(value=>value.PlayerSlot).Distinct().Count()==29,"Concurrent joins did not preserve ten AI seats");
            await Reject(async()=>await actor.AdmitLatePlayerAsync("full","满员","original-1",CancellationToken.None),"room_full");
            Check(state.CurrentMembers.Any(member=>member.AccountId=="original-9"),"Unconnected assigned human was evicted");

            using var watcher=new Peer();
            var claims=new AdmissionClaims(spec.RoomId,1,"watcher",-1,"watch",DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30,"watch-1","new-first");
            Check(await actor.AttachAsync(watcher,claims,CancellationToken.None),"Pinned spectator admission failed");
            var baseline=await watcher.Wait(message=>message.Baseline is not null);
            Check(baseline.Baseline.ObservedSlot==first.PlayerSlot&&baseline.Baseline.ControlledSlot==-1,
                "Initial spectator baseline was not pinned to selected account");
            actor.Receive(watcher.Id,new Envelope {ProtocolVersion=1,RoomId=spec.RoomId,RoomGeneration=1,
                SessionGeneration=baseline.SessionGeneration,SubscriptionGeneration=baseline.SubscriptionGeneration,
                BaselineId=baseline.BaselineId,Watch=new WatchTarget {PlayerSlot=0,RequestId=1}});
            Check((await watcher.Wait(message=>message.Error?.Code=="watch_target_locked")).Error.Code=="watch_target_locked",
                "Spectator could switch to another account");
            await actor.RetireAsync("new-first",CancellationToken.None);
            var clock=Stopwatch.StartNew();while(watcher.CloseReason is null&&clock.Elapsed.TotalSeconds<3)await Task.Delay(5);
            Check(watcher.CloseReason=="watch_target_unavailable","Spectator continued after selected account left");
            var departed=store.PlayerHistory.Read(spec.RoomId,1,spec.RequestId)!.Results.Single(value=>value.AccountId=="new-first");
            var replacement=await actor.AdmitLatePlayerAsync("replacement","西瓜","original-1",CancellationToken.None);
            Check(replacement.PlayerSlot==first.PlayerSlot,"Retired AI seat was not available for later replacement");
            await actor.RetireAsync("new-first",CancellationToken.None);
            Check((await actor.ParticipantsAsync(CancellationToken.None)).CurrentMembers.Any(member=>member.AccountId=="replacement"),
                "Retry of old departure retired its seat's new occupant");
            await actor.DisposeAsync();
            snapshot=store.LoadAll().Single();
            await using var restored=new RoomActor(spec,logs.CreateLogger("restored"),store,snapshot.Checkpoint,snapshot.Admission);
            state=await restored.ParticipantsAsync(CancellationToken.None);
            Check(state.CurrentMembers.Length==40&&state.CurrentMembers.Any(member=>member.AccountId=="replacement")&&state.AiSeats==10,
                "Restart lost admitted identities or minimum AI seats");
            Check(store.PlayerHistory.Read(spec.RoomId,1,spec.RequestId)!.Results.Single(value=>value.AccountId=="new-first")==departed,
                "Seat reuse or restart rewrote frozen departed history");
            using var latePeer=new Peer();
            Check(await restored.AttachAsync(latePeer,new AdmissionClaims(spec.RoomId,1,"replacement",replacement.PlayerSlot,"player",
                DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30,"late-player"),CancellationToken.None),"Late participant could not reconnect after restart");
            var lateBaseline=await latePeer.Wait(message=>message.Baseline is not null);
            Check(lateBaseline.Baseline.Players.Any(player=>player.Slot==replacement.PlayerSlot&&player.Nickname=="西瓜"),
                "Effective scene roster retained evicted AI's identity");
        }
        finally { if(Directory.Exists(directory))Directory.Delete(directory,true); }
        await CheckWriteFailure(logs);
        var teams=spec with {RoomId="TEAMS-LATE",RequestId="teams-late",Mode="teams",Players=40,Members=[spec.Members[0]]};
        await using(var actor=new RoomActor(teams,logs.CreateLogger("teams")))
            await Reject(async()=>await actor.AdmitLatePlayerAsync("new","不可加入","original-0",CancellationToken.None),"team_match_join_not_allowed");
        Console.WriteLine("LATE_PARTICIPATION_CHECKS PASS lowest_total_mass 30_concurrent_joins reserve10 assigned_offline_protected idempotent_reply durable_roster reset_mass_statistics pinned_watch reject_switch target_left old_departure_retry restart_identity history io_retry team_reject");
    }

    private static async Task CheckWriteFailure(ILoggerFactory logs)
    {
        string directory=Path.Combine(Path.GetTempPath(),"ball-late-io-"+Guid.NewGuid().ToString("N"));
        var spec=new RoomSpec("io","LATE-IO",1,"free",12,0,100,[new MemberSpec("target",0,"目标")]);
        try
        {
            await using var store=new RoomCheckpointStore(directory);
            string path=Path.Combine(directory,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(spec.RoomId))).ToLowerInvariant()+".json");
            Directory.CreateDirectory(path);
            await using var actor=new RoomActor(spec,logs.CreateLogger("io"),store);
            bool failed=false;try{await actor.AdmitLatePlayerAsync("retry","重试","target",CancellationToken.None);}catch(IOException){failed=true;}
            Check(failed,"Join was acknowledged while its atomic checkpoint could not be written");
            Check((await actor.ParticipantsAsync(CancellationToken.None)).LatePlayers.Length==0,"Uncommitted participant leaked through business roster");
            Directory.Delete(path);
            var retry=await actor.AdmitLatePlayerAsync("retry","重试","target",CancellationToken.None);
            Check((await actor.ParticipantsAsync(CancellationToken.None)).LatePlayers.Single()==retry,"Idempotent retry did not commit reserved seat after IO recovery");
        }
        finally {if(Directory.Exists(directory))Directory.Delete(directory,true);}
    }
    private sealed class Peer : IRoomPeer,IDisposable
    {
        private readonly ConcurrentQueue<Envelope> queue=new();
        public Guid Id {get;}=Guid.NewGuid();public CancellationTokenSource Lifetime {get;}=new();
        public string? CloseReason {get;private set;}public int MaxPayloadBytes=>IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes=>MaxPayloadBytes;public bool SupportsLatestState=>true;public bool SupportsCompactDeltas=>true;
        public bool Send(byte[] bytes){queue.Enqueue(Envelope.Parser.ParseFrom(bytes));return true;}
        public bool SendLatest(byte[] bytes)=>Send(bytes);
        public void Stop(string reason){CloseReason??=reason;try{Lifetime.Cancel();}catch(ObjectDisposedException){}}
        public async Task<Envelope> Wait(Func<Envelope,bool> predicate)
        {var clock=Stopwatch.StartNew();while(clock.Elapsed.TotalSeconds<4){while(queue.TryDequeue(out var message))if(predicate(message))return message;await Task.Delay(2);}throw new TimeoutException("Missing late participation response: "+CloseReason);}
        public void Dispose()=>Lifetime.Dispose();
    }
}
