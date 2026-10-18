using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class TeamCompassStabilityChecks
{
    private static void Check(bool value,string reason)
    {if(!value)throw new InvalidOperationException("Team compass stability: "+reason);}
    private static RoomSpec Spec()=>new("stable-compass","STABLE-COMPASS",1,"teams",6,0,100,
        Enumerable.Range(0,6).Select(i=>new MemberSpec("stable-"+i,i,"队友"+i)).ToArray(),DurationSeconds:720);
    private static MatchSimulation World()
    {
        var sim=new MatchSimulation(new MatchConfig(GameMode.Teams,players:6,foodCount:0,duration:720,uniformStartMass:true));
        Array.Clear(sim.Bodies);Array.Clear(sim.Pellets);Array.Clear(sim.VirusActive);
        for(int owner=0;owner<6;owner++)
        {
            sim.SetHumanControlled(owner,true);
            Place(sim,owner,0,owner==0?new(125,125):new(20+owner*4,220),100);
        }
        return sim;
    }
    private static void Place(MatchSimulation sim,int owner,int fragment,V2 position,float mass)
    {
        int id=owner*16+fragment;sim.Bodies[id]=new Body {Active=true,Owner=owner,ExternalId=id,Generation=id+1,
            Position=position,Previous=position,Mass=mass,MergeAt=1000};
    }
    private static Envelope Wire(RoomSpec spec,ViewSnapshot view,uint state,MatchSimulation sim,ViewSnapshot? previous=null,uint subscription=1)
    {
        var e=new Envelope {ProtocolVersion=1,RoomId=spec.RoomId,RoomGeneration=1,SessionGeneration=1,
            SubscriptionGeneration=subscription,BaselineId=1,ServerTick=view.Tick};
        if(previous is null)e.Baseline=SceneReplication.Baseline(view,sim,(int)view.ObservedSlot,state);
        else e.Delta=SceneReplication.Delta(previous,view,sim,state-1,state,true);
        return Envelope.Parser.ParseFrom(e.ToByteArray());
    }
    public static void Run()
    {
        WholePlayerAndValidation();InterpolatedMotion();ActorCapabilities().GetAwaiter().GetResult();UdpCapabilities().GetAwaiter().GetResult();
        Console.WriteLine("TEAM_COMPASS_STABILITY_CHECKS PASS whole_player_union mass_leader_switch_no_flip four_teammates_only legacy_bytes " +
            "private_enemy_rejected nested_unknown_rejected immutable_copy atomic_failure 600_frames_jitter_buffer death_respawn_subscription_reset actor_cached_canonical_negotiation");
    }
    private static void WholePlayerAndValidation()
    {
        var sim=World();var spec=Spec();
        Place(sim,1,0,new(5,240),100);Place(sim,1,1,new(245,240),100.001f);
        var world=SceneReplication.CaptureWorld(sim,spec);
        var legacy=SceneReplication.Capture(world,0,null);
        var view=SceneReplication.CaptureWithTeamLocations(world,0,null);
        Check(legacy.Players.All(p=>p.TeamLocation is null)&&!SceneReplication.Baseline(legacy,sim,0,1).TeamLocations,"Legacy client received new canonical fields");
        Check(view.Players.Count(p=>p.TeamLocation is not null)==5&&view.Players[5].TeamLocation is null,"Team-scoped player metadata leaked or missing");
        var scene=new ReplicatedScene {AllowTeamLocations=true};var initial=Wire(spec,view,1,sim);scene.Apply(initial);
        Check(scene.TryGetTeamLocation(1,out var point)&&Math.Abs(point.X-125)<.002f&&Math.Abs(point.Y-240)<.002f,"Whole-player center ignored a non-AOI fragment");
        initial.Baseline.Players[1].TeamLocation.X=0;
        Check(scene.TryGetTeamLocation(1,out var copy)&&copy.X==point.X,"Mutable packet retained by committed scene");
        var before=point;var previous=view;
        for(uint state=2;state<42;state++)
        {
            sim.Bodies[16].Mass=state%2==0?100.001f:100;sim.Bodies[17].Mass=state%2==0?100:100.001f;
            world=SceneReplication.CaptureWorld(sim,spec);view=SceneReplication.CaptureWithTeamLocations(world,0,previous.View);
            scene.Apply(Wire(spec,view,state,sim,previous));
            Check(scene.TryGetTeamLocation(1,out point)&&(point-before).Length<.002f,"Nearly equal masses made player center jump between cells");previous=view;
        }
        foreach(int observed in new[]{0,5})
        {
            var scoped=SceneReplication.CaptureWithTeamLocations(world,observed,null);
            Check(scoped.Players.All(p=>p.TeamLocation is null||p.TeamId==scoped.Players[observed].TeamId),"Spectator observed another team's private location");
        }
        foreach(string invalid in new[]{"unnegotiated","enemy","bounds","unknown","capability"})
        {
            var candidate=Wire(spec,view,42,sim,null,2);
            if(invalid=="unnegotiated")candidate.Baseline.TeamLocations=false;
            if(invalid=="enemy")candidate.Baseline.Players[5].TeamLocation=new TeamLocation {X=10,Y=10};
            if(invalid=="bounds")candidate.Baseline.Players[1].TeamLocation.X=-1;
            if(invalid=="unknown")candidate.Baseline.Players[1].TeamLocation=TeamLocation.Parser.ParseFrom(
                candidate.Baseline.Players[1].TeamLocation.ToByteArray().Concat(new byte[]{0x78,1}).ToArray());
            if(invalid=="capability")
            {
                candidate.Baseline.TeamLocations=false;
                foreach(var player in candidate.Baseline.Players)player.TeamLocation=null;
            }
            bool rejected=false;try{scene.Apply(candidate);}catch(InvalidOperationException){rejected=true;}
            Check(rejected&&scene.StateId==41&&scene.TryGetTeamLocation(1,out point)&&(point-before).Length<.002f,"Invalid "+invalid+" partially changed committed compass");
        }
        bool unsolicited=false;try{new ReplicatedScene().Apply(Wire(spec,view,1,sim));}catch(InvalidOperationException){unsolicited=true;}
        Check(unsolicited,"Client accepted locations it did not request");
        var free=new MatchSimulation(new MatchConfig(GameMode.Free,players:6,foodCount:0));
        Check(SceneReplication.CaptureWithTeamLocations(SceneReplication.CaptureWorld(free,spec),0,null).Players.All(p=>p.TeamLocation is null),"Free mode published compass metadata");
    }
    private static void InterpolatedMotion()
    {
        var sim=World();var spec=Spec();Place(sim,1,0,new(20,220),100);
        var first=SceneReplication.CaptureWithTeamLocations(SceneReplication.CaptureWorld(sim,spec),0,null);
        var scene=new ReplicatedScene {AllowTeamLocations=true};scene.Apply(Wire(spec,first,1,sim));
        string folder=Path.GetFullPath("work/team-compass-stability-20261016/wire-motion");Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder,"0000.bin"),Wire(spec,first,1,sim).ToByteArray());
        var presentation=new NetworkPresentation();presentation.Capture(scene,0);
        var events=new Queue<(double At,Envelope Wire)>();var previous=first;
        for(uint tick=1;tick<=125;tick++)
        {
            sim.Step(new PlayerCommand[6]);Place(sim,1,0,new(20+tick*.2f,220),100);
            var next=SceneReplication.CaptureWithTeamLocations(SceneReplication.CaptureWorld(sim,spec),0,previous.View);
            double jitter=new[]{0,.025,.005,.02,.01}[(int)tick%5];
            var wire=Wire(spec,next,tick+1,sim,previous);
            File.WriteAllBytes(Path.Combine(folder,tick.ToString("D4")+".bin"),wire.ToByteArray());
            events.Enqueue((tick*.04+jitter,wire));previous=next;
        }
        V2 prior=new(20,220);float maximumStep=0;int movingFrames=0,rawSteps=0;
        for(int frame=1;frame<=600;frame++)
        {
            double now=frame/120d;
            while(events.TryPeek(out var e)&&e.At<=now)
            {
                events.Dequeue();scene.Apply(e.Wire);presentation.Capture(scene,e.At);rawSteps++;
            }
            presentation.Advance(now);
            Check(presentation.TryTeamLocation(1,out var point),"Continuous live ally disappeared between snapshots");
            float distance=(point-prior).Length;maximumStep=Math.Max(maximumStep,distance);
            if(distance>.00001f)movingFrames++;
            Check(point.X>=prior.X-.002f&&distance<.075f&&Math.Abs(point.Y-220)<.002f,"25Hz update or packet jitter stepped/flickered the 120Hz player center");prior=point;
        }
        Check(movingFrames>540&&rawSteps>120,"Motion regression did not exercise buffered interpolation");
        sim.Bodies[16].Active=false;var dead=SceneReplication.CaptureWithTeamLocations(SceneReplication.CaptureWorld(sim,spec),0,previous.View);
        scene.Apply(Wire(spec,dead,127,sim,previous));presentation.Capture(scene,5.04);
        Check(!scene.TryGetTeamLocation(1,out _)&&!presentation.TryTeamLocation(1,out _),"Dead teammate location lingered");
        sim.SpawnVersions[1]++;Place(sim,1,0,new(230,15),100);
        var respawn=SceneReplication.CaptureWithTeamLocations(SceneReplication.CaptureWorld(sim,spec),0,dead.View);
        scene.Apply(Wire(spec,respawn,128,sim,dead));presentation.Capture(scene,5.08);
        Check(presentation.TryTeamLocation(1,out var born)&&(born-new V2(230,15)).Length<.002f,"Respawn interpolated across an old life");
        var changed=SceneReplication.CaptureWithTeamLocations(SceneReplication.CaptureWorld(sim,spec),5,null);
        var nextScene=new ReplicatedScene {AllowTeamLocations=true};nextScene.Apply(Wire(spec,changed,1,sim,null,2));presentation.Capture(nextScene,5.12);
        Check(!presentation.TryTeamLocation(1,out _)&&presentation.TryTeamLocation(5,out _),"Watch/subscription reset retained previous team's positions");
        Console.WriteLine($"TEAM_COMPASS_INTERPOLATION samples=600 moving_frames={movingFrames} raw_updates={rawSteps} max_world_step={maximumStep:F6}");
    }
    private sealed class TestPeer(bool enabled):IRoomPeer,IDisposable
    {
        public Guid Id{get;}=Guid.NewGuid();public CancellationTokenSource Lifetime{get;}=new();
        public string? CloseReason{get;private set;}public int MaxPayloadBytes=>IRoomPeer.MaxEnvelopeBytes;
        public bool SupportsLatestState=>false;public bool SupportsCompactDeltas=>true;
        public bool SupportsTeamLocations=>enabled;public int MaxLatestPayloadBytes=>MaxPayloadBytes;
        public RoomActor Actor=null!;public readonly ConcurrentQueue<Envelope> Messages=new();
        public readonly ReplicatedScene Scene=new(){AllowTeamLocations=enabled};public Exception? Error;
        public bool Send(byte[] bytes)
        {
            var e=Envelope.Parser.ParseFrom(bytes);Messages.Enqueue(e);
            try{if(e.Baseline is not null||e.Delta is not null){Scene.Apply(e);Actor.Receive(Id,Scene.CreateAcknowledgment(e));}}
            catch(Exception error){Error=error;return false;}return true;
        }
        public bool SendLatest(byte[] bytes)=>Send(bytes);
        public void Stop(string reason){CloseReason=reason;Lifetime.Cancel();}
        public void Dispose()=>Lifetime.Dispose();
    }
    private static async Task ActorCapabilities()
    {
        var spec=Spec();var simulation=World();
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Error));
        using var modern=new TestPeer(true);using var legacy=new TestPeer(false);using var enemyWatch=new TestPeer(true);
        await using var actor=new RoomActor(spec,logs.CreateLogger("stable-compass"),checkpoint:simulation.CaptureCheckpoint(),admission:new RoomAdmissionCheckpoint());
        foreach(var item in new[]{(modern,"modern","stable-0"),(legacy,"legacy","stable-0"),(enemyWatch,"watch","stable-5")})
        {
            item.Item1.Actor=actor;
            var claims=new AdmissionClaims(spec.RoomId,1,item.Item2,-1,"watch",DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60,Guid.NewGuid().ToString("N"),item.Item3);
            Check(await actor.AttachAsync(item.Item1,claims,CancellationToken.None),"Could not attach capability test peer");
        }
        DateTime end=DateTime.UtcNow.AddSeconds(3);
        while((modern.Scene.StateId<4||legacy.Scene.StateId<4||enemyWatch.Scene.StateId<4)&&DateTime.UtcNow<end)await Task.Delay(10);
        foreach(var peer in new[]{modern,legacy,enemyWatch})Check(peer.Scene.StateId>=4&&peer.Error is null,"Actor prepared canonical/delta rejected: "+peer.Error);
        Check(modern.Messages.First(e=>e.Baseline is not null).Baseline.TeamLocations&&modern.Scene.TryGetTeamLocation(1,out _),"Modern actor peer did not receive player locations");
        Check(!legacy.Messages.First(e=>e.Baseline is not null).Baseline.TeamLocations&&legacy.Messages.All(e=>
            (e.Baseline?.Players??e.Delta?.Players)?.All(p=>p.TeamLocation is null)??true),"Actor sent new metadata to legacy peer");
        Check(!enemyWatch.Scene.TryGetTeamLocation(1,out _)&&enemyWatch.Scene.TryGetTeamLocation(5,out _),"Cached canonical team roster reused across opponent subscriptions");
    }
    private static async Task UdpCapabilities()
    {
        string path=Path.Combine(Path.GetTempPath(),"ball-compass-udp-"+Guid.NewGuid().ToString("N"));
        try
        {
            using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Error));
            await using var store=new RoomCheckpointStore(path);
            await using var registry=new RoomRegistry(logs,store);var spec=Spec();registry.Provision(spec);
            string key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await using var host=new UdpRoomHost(0,registry,new Admission(key),logs.CreateLogger("compass-udp"));
            foreach(bool enabled in new[]{true,false})
            {
                static string B64(byte[] b)=>Convert.ToBase64String(b).TrimEnd('=').Replace('+','-').Replace('/','_');
                int slot=enabled?0:1;
                string payload=B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {roomId=spec.RoomId,roomGeneration=1,
                    accountId="stable-"+slot,playerSlot=slot,role="player",expiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60,ticketId=Guid.NewGuid().ToString("N")})));
                string ticket=payload+"."+B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),Encoding.ASCII.GetBytes(payload)));
                using var client=new RoomConnection {TeamLocations=enabled};using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await client.ConnectAsync("udp://127.0.0.1:"+host.Port,ticket,spec.RoomId,1,timeout.Token);
                while(!timeout.IsCancellationRequested&&client.Scene.StateId<4)
                {
                    client.Pump();if(client.Failure is not null)throw new InvalidOperationException(client.Failure);
                    await Task.Delay(5);
                }
                Check(client.Scene.StateId>=4&&client.Scene.TeamLocationsEnabled==enabled,"Real UDP handshake did not negotiate requested capability");
                Check(client.Scene.TryGetTeamLocation(slot,out _)==enabled&&!client.Scene.TryGetTeamLocation(5,out _),"Real UDP stream lost team scope or sent legacy locations");
                Console.WriteLine("TEAM_COMPASS_UDP PASS requested="+enabled+" committed_states="+client.Scene.StateId);
            }
        }
        finally{if(Directory.Exists(path))Directory.Delete(path,true);}
    }
}
