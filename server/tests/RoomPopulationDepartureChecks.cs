using System.Collections.Concurrent;
using System.Diagnostics;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class RoomPopulationDepartureChecks
{
    private static void Check(bool value,string message)
    { if(!value)throw new InvalidOperationException(message); }

    public static async Task Run()
    {
        using var logs=LoggerFactory.Create(builder=>builder.SetMinimumLevel(LogLevel.Error));
        await CheckLiveLateDeparture(logs);
        // Holding the tick also covers multiple roster operations handled in
        // one mailbox batch, without relying on scheduler timing to hit it.
        var spec=new RoomSpec("population","POPULATION",1,"free",12,0,50,
            [new("friend",0,"好友"),new("visitor",1,"加入的朋友")]);
        var simulation=new MatchSimulation(new MatchConfig(GameMode.Free,players:12,foodCount:0,
            playerStartMass:50,uniformStartMass:true));
        for(int i=0;i<12;i++)simulation.SetHumanControlled(i,i<2);
        simulation.SetPaused(true);
        await using var actor=new RoomActor(spec,logs.CreateLogger("population"),
            checkpoint:simulation.CaptureCheckpoint(),admission:new RoomAdmissionCheckpoint());
        using var originalWatcher=new WatchPeer();
        var original=await Watch(actor,spec,originalWatcher,"existing-watch");
        Check(Count(original)==2,"Initial two-human roster incorrect");
        Check(await actor.RetireAsync("visitor",CancellationToken.None),"Explicit departure failed");
        using var returningWatcher=new WatchPeer();
        var returned=await Watch(actor,spec,returningWatcher,"visitor");
        Check(Count(returned)==1,"Departed human remains in a fresh spectator baseline");
        var scene=new ReplicatedScene();scene.Apply(Envelope.Parser.ParseFrom(returned.ToByteArray()));
        Check(scene.HumanPlayerCount==1,"Client spectator population retained the departed human");
        Check((await actor.ParticipantsAsync(CancellationToken.None)).CurrentMembers.Length==1,
            "Participant roster differs from displayed population");
        Check(await actor.RetireAsync("visitor",CancellationToken.None),"Departure retry failed");
        using var retryWatcher=new WatchPeer();
        Check(Count(await Watch(actor,spec,retryWatcher,"retry-watch"))==1,"Retirement retry changed population");
        Console.WriteLine("ROOM_POPULATION_DEPARTURE PASS 1_to_2_to_1 late_join rejoin same_tick fresh_spectator client_count disconnect_retains_seat idempotent_leave");
    }
    private static async Task CheckLiveLateDeparture(ILoggerFactory logs)
    {
        var spec=new RoomSpec("population-live","POPULATION-LIVE",1,"free",12,0,50,[new("friend",0,"好友")]);
        await using var actor=new RoomActor(spec,logs.CreateLogger("population-live"));
        using var first=new WatchPeer();
        Check(Count(await Watch(actor,spec,first,"first-watch"))==1,"Initial room should have one human");
        var joined=await actor.AdmitLatePlayerAsync("visitor","加入的朋友","friend",CancellationToken.None);
        using var player=new WatchPeer();
        Check(await actor.AttachAsync(player,new AdmissionClaims(spec.RoomId,1,"visitor",joined.PlayerSlot,"player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60,"visitor-player"),CancellationToken.None),"Late player attach failed");
        Check(Count(await player.WaitBaseline())==2,"Late join did not increase population");
        actor.Leave(player.Id);
        using var disconnected=new WatchPeer();
        Check(Count(await Watch(actor,spec,disconnected,"disconnect-watch"))==2,"Transport disconnect removed a resumable human");
        await actor.RetireAsync("visitor",CancellationToken.None);
        using var departed=new WatchPeer();
        var baseline=await Watch(actor,spec,departed,"visitor");
        Check(Count(baseline)==1,"Explicit departure did not reduce spectator population");
        var scene=new ReplicatedScene();scene.Apply(Envelope.Parser.ParseFrom(baseline.ToByteArray()));
        Check(scene.HumanPlayerCount==1,"Fresh spectator client still displays two humans");
        await actor.AdmitLatePlayerAsync("visitor","再次加入","friend",CancellationToken.None);
        using var rejoined=new WatchPeer();
        Check(Count(await Watch(actor,spec,rejoined,"rejoin-watch"))==2,"Rejoining did not restore one human seat");
        await actor.RetireAsync("visitor",CancellationToken.None);
        using var final=new WatchPeer();
        Check(Count(await Watch(actor,spec,final,"final-watch"))==1,"Second departure left a ghost human");
    }
    private static int Count(Envelope envelope)=>envelope.Baseline.Players.Count(player=>!player.Bot);
    private static async Task<Envelope> Watch(RoomActor actor,RoomSpec spec,WatchPeer peer,string account)
    {
        Check(await actor.AttachAsync(peer,new AdmissionClaims(spec.RoomId,1,account,-1,"watch",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60,Guid.NewGuid().ToString("N"),"friend"),CancellationToken.None),
            "Spectator attach failed");
        return await peer.WaitBaseline();
    }
    private sealed class WatchPeer:IRoomPeer,IDisposable
    {
        private readonly ConcurrentQueue<Envelope> queue=new();
        public Guid Id {get;}=Guid.NewGuid();
        public CancellationTokenSource Lifetime {get;}=new();
        public int MaxPayloadBytes=>IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes=>MaxPayloadBytes;
        public bool SupportsLatestState=>true;
        public bool SupportsCompactDeltas=>true;
        public string? CloseReason {get;private set;}
        public bool Send(byte[] bytes){queue.Enqueue(Envelope.Parser.ParseFrom(bytes));return true;}
        public bool SendLatest(byte[] bytes)=>Send(bytes);
        public void Stop(string reason){CloseReason=reason;try{Lifetime.Cancel();}catch(ObjectDisposedException){}}
        public async Task<Envelope> WaitBaseline()
        {
            var clock=Stopwatch.StartNew();
            while(clock.Elapsed.TotalSeconds<4)
            {while(queue.TryDequeue(out var message))if(message.Baseline is not null)return message;await Task.Delay(2);}
            throw new TimeoutException("Missing spectator baseline");
        }
        public void Dispose()=>Lifetime.Dispose();
    }
}
