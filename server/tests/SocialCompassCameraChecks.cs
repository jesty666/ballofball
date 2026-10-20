using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class SocialCompassCameraChecks
{
    private const string Key="social-compass-camera-test-key-at-least-32";
    private static void Check(bool ok,string reason) { if(!ok)throw new InvalidOperationException("Social compass/camera: "+reason); }
    private sealed class Peer : IRoomPeer
    {
        public Guid Id {get;}=Guid.NewGuid();
        public CancellationTokenSource Lifetime {get;}=new();
        public string? CloseReason {get;private set;}
        public int MaxPayloadBytes=>256*1024;public int MaxLatestPayloadBytes=>256*1024;
        public bool SupportsLatestState=>false; public bool SupportsCompactDeltas=>true;
        public bool SupportsIndependentControls=>true; public bool SupportsFriendLocations=>true;
        public bool SupportsSpectatorCamera=>true;
        public readonly ConcurrentQueue<Envelope> Output=new();
        public bool Send(byte[] bytes){Output.Enqueue(Envelope.Parser.ParseFrom(bytes));return true;}
        public bool SendLatest(byte[] bytes)=>Send(bytes);
        public void Stop(string reason){CloseReason??=reason;Lifetime.Cancel();}
    }
    private sealed class Client(RoomActor actor, Peer peer)
    {
        public readonly ReplicatedScene Scene=new(){AllowFriendLocations=true,AllowSpectatorCamera=true};
        public readonly List<string> Errors=[];
        public void Pump()
        {
            while(peer.Output.TryDequeue(out var wire))
            {
                if(wire.PayloadCase is Envelope.PayloadOneofCase.Baseline or Envelope.PayloadOneofCase.Delta)
                    actor.Receive(peer.Id,Scene.Apply(wire));
                else if(wire.Error is not null)Errors.Add(wire.Error.Code);
            }
        }
        public Envelope Wrap(Action<Envelope> fill)
        {
            var e=new Envelope{ProtocolVersion=1,RoomId=Scene.RoomId,RoomGeneration=Scene.RoomGeneration,
                SessionGeneration=Scene.SessionGeneration,SubscriptionGeneration=Scene.SubscriptionGeneration,BaselineId=Scene.BaselineId};
            fill(e);return e;
        }
    }
    private static MatchSimulation Fixture()
    {
        var sim=new MatchSimulation(new MatchConfig(GameMode.Free,players:3,foodCount:1,playerStartMass:100,uniformStartMass:true));
        Array.Clear(sim.Bodies);Array.Clear(sim.VirusActive);
        for(int owner=0;owner<3;owner++)
        {
            sim.SetHumanControlled(owner,true);var point=owner==0?new V2(50,50):owner==1?new V2(220,220):new V2(190,190);
            sim.Bodies[owner*16]=new Body{Active=true,Owner=owner,ExternalId=owner*16,Generation=owner+1,Mass=100,
                Position=point,Previous=point,MergeAt=1000};
        }
        sim.Pellets[0]=new Pellet{Active=true,Position=new V2(225,125),Mass=1,LifeGeneration=1};
        sim.Step(new PlayerCommand[3]);return sim;
    }
    private static string Grant(RoomSpec spec,string account,string[] friends,long issued=0,long expires=0)
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var data=new{scope="friend_locations",roomId=spec.RoomId,roomGeneration=spec.RoomGeneration,requestId=spec.RequestId,
            accountId=account,issuedAt=issued==0?now:issued,expiresAt=expires==0?now/1000+30:expires,accounts=friends};
        string payload=Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(data)).TrimEnd('=').Replace('+','-').Replace('/','_');
        string sig=Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Key),Encoding.ASCII.GetBytes(payload))).TrimEnd('=').Replace('+','-').Replace('/','_');
        return payload+"."+sig;
    }
    public static async Task Run()
    {
        var sim=Fixture();var spec=new RoomSpec("social-camera-request","SOCIAL-CAMERA",1,"free",3,1,100,
            [new("self",0,"自己"),new("friend",1,"朋友"),new("enemy",2,"路人")],DurationSeconds:720);
        using var logs=LoggerFactory.Create(_=>{});
        await using var room=new RoomActor(spec,logs.CreateLogger("check"),checkpoint:sim.CaptureCheckpoint(),admission:new(),locationAdmission:new Admission(Key));
        var ownPeer=new Peer();var watchPeer=new Peer();var own=new Client(room,ownPeer);var watch=new Client(room,watchPeer);
        long expiry=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30;
        Check(await room.AttachAsync(ownPeer,new(spec.RoomId,1,"self",0,"player",expiry,"own-ticket"),CancellationToken.None),"player attach");
        Check(await room.AttachAsync(watchPeer,new(spec.RoomId,1,"viewer",-1,"watch",expiry,"watch-ticket","self"),CancellationToken.None),"watch attach");
        async Task Until(Func<bool> predicate)
        {
            long end=Environment.TickCount64+5000;
            do{own.Pump();watch.Pump();if(predicate())return;await Task.Delay(10);}while(Environment.TickCount64<end);
            throw new InvalidOperationException("Social compass/camera timeout");
        }
        await Until(()=>own.Scene.Ready&&watch.Scene.Ready);
        Check(!watch.Scene.Pellets[0].Active,"fixture food already inside small default AOI");
        room.Receive(watchPeer.Id,watch.Wrap(e=>e.Control=new ControlFrame{ControlSeq=1,CameraView=new(){MinX=0,MinY=0,MaxX=250*1024,MaxY=250*1024}}));
        await Until(()=>watch.Scene.Pellets[0].Active);
        Check(!own.Scene.Pellets[0].Active,"watch camera changed the player's AOI");
        Check(watch.Scene.ObservedSlot==0&&watch.Scene.ControlledSlot==-1,"watch camera changed pinned target/control");
        room.Receive(ownPeer.Id,own.Wrap(e=>e.FriendLocationGrant=new(){Authorization=Grant(spec,"self",["friend"])}));
        await Until(()=>own.Scene.TryGetFriendLocation(1,out _));
        Check(!own.Scene.TryGetFriendLocation(2,out _)&&!watch.Scene.TryGetFriendLocation(1,out _),"nonmutual/spectator position leaked");
        Check(!own.Scene.Bodies[16].Active,"friend marker injected a non-AOI physics body");
        var interpolation=new NetworkPresentation();interpolation.Capture(own.Scene,0);interpolation.Advance(.1);
        Check(interpolation.TryTeamLocation(1,out var displayed)&&displayed.X>200,"friend center absent from shared presentation playhead");
        room.Receive(ownPeer.Id,own.Wrap(e=>e.FriendLocationGrant=new(){Authorization=Grant(spec,"enemy",["enemy"])}));
        await Until(()=>own.Errors.Contains("invalid_friend_location_grant"));
        Check(!own.Scene.TryGetFriendLocation(2,out _),"wrong-account grant leaked position");
        room.Receive(ownPeer.Id,own.Wrap(e=>e.FriendLocationGrant=new(){Authorization=Grant(spec,"self",[],DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+1)}));
        await Until(()=>!own.Scene.TryGetFriendLocation(1,out _));
        room.Receive(ownPeer.Id,own.Wrap(e=>e.FriendLocationGrant=new(){Authorization=Grant(spec,"self",["friend"],1,DateTimeOffset.UtcNow.ToUnixTimeSeconds()-1)}));
        await Until(()=>own.Errors.Count>=2);
        Check(!own.Scene.TryGetFriendLocation(1,out _),"expired grant restored marker");
        room.Receive(watchPeer.Id,watch.Wrap(e=>e.Control=new ControlFrame{ControlSeq=2,FeedHeld=true,CameraView=new(){MaxX=250*1024,MaxY=250*1024}}));
        await Until(()=>watchPeer.CloseReason is not null);
        Check(watchPeer.CloseReason=="spectator_input","watcher gameplay command not rejected");
        ClientValidation(sim,spec);
        ExportVisualFixtures(sim,spec);
        await UdpWatchView(logs);
        Console.WriteLine("SOCIAL_COMPASS_CAMERA PASS real_actor watch_aoi_expands player_aoi_unchanged pinned_watch no_actions mutual_only signed_grant wrong_account expired revoke no_fake_bodies shared_playhead metadata_atomic old_client_fallback");
    }
    private static async Task UdpWatchView(ILoggerFactory logs)
    {
        await using var registry=new RoomRegistry(logs);
        var spec=new RoomSpec("udp-watch-request","UDP-WATCH",1,"free",3,1,50,[new("watched",0,"目标")],DurationSeconds:720);
        registry.Provision(new RoomCreationRequest(spec,registry.Prepare(spec)));
        await using var host=new UdpRoomHost(0,registry,new Admission(Key),logs.CreateLogger("udp"),bindAddress:IPAddress.Loopback);
        string Ticket(string account)
        {
            var claims=new AdmissionClaims(spec.RoomId,1,account,-1,"watch",DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30,Guid.NewGuid().ToString("N"),"watched");
            string payload=Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(claims,new JsonSerializerOptions(JsonSerializerDefaults.Web))).TrimEnd('=').Replace('+','-').Replace('/','_');
            return payload+"."+Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Key),Encoding.ASCII.GetBytes(payload))).TrimEnd('=').Replace('+','-').Replace('/','_');
        }
        foreach(bool modern in new[]{true,false})
        {
            using var client=new RoomConnection{SpectatorCamera=modern};
            await client.ConnectAsync($"udp://127.0.0.1:{host.Port}/rooms/{spec.RoomId}",Ticket(modern?"modern-viewer":"old-viewer"),spec.RoomId,1,CancellationToken.None);
            long until=Environment.TickCount64+5000;
            while(!client.Scene.Ready&&Environment.TickCount64<until){client.Pump();await Task.Delay(5);}
            Check(client.Scene.Ready&&client.Scene.SpectatorCameraEnabled==modern,"UDP watcher capability/commit");
            client.SetCameraView(0,0,250,250);
            until=Environment.TickCount64+(modern?3000:400);
            bool full=false;
            while(Environment.TickCount64<until)
            {
                client.Pump();Check(client.IsConnected,"UDP watcher disconnected while reporting camera: "+client.Failure);
                full=client.Scene.View.MinX==0&&client.Scene.View.MinY==0&&client.Scene.View.MaxX==250*1024&&client.Scene.View.MaxY==250*1024;
                if(modern&&full)break;await Task.Delay(5);
            }
            Check(full==modern,"UDP watch-camera reporting/fallback mismatch");
            Check(client.Scene.ControlledSlot==-1&&client.Scene.ObservedSlot==0,"UDP watcher acquired player control");
        }
    }
    private static void ExportVisualFixtures(MatchSimulation sim,RoomSpec spec)
    {
        string folder=Path.GetFullPath("work/social-camera-20261020/fixtures");Directory.CreateDirectory(folder);
        Envelope Wire(SceneBaseline b)=>new(){ProtocolVersion=1,RoomId=spec.RoomId,RoomGeneration=1,SessionGeneration=1,
            SubscriptionGeneration=1,BaselineId=1,ServerTick=(uint)sim.Tick,Baseline=b};
        var own=SceneReplication.Baseline(SceneReplication.Capture(sim,spec,0,null),sim,0,1);
        own.FriendLocations=true;own.Friends.Add(new PlayerLocation{Slot=1,X=220*1024,Y=220*1024,SpawnVersion=(uint)sim.SpawnVersions[1]});
        File.WriteAllBytes(Path.Combine(folder,"friend.bin"),Wire(own).ToByteArray());
        sim.Bodies[0].Mass=20000;sim.Bodies[0].Position=sim.Bodies[0].Previous=new V2(125,125);sim.Pellets[0].Position=new V2(215,125);sim.Step(new PlayerCommand[3]);
        var rect=new ViewRect{MaxX=250*1024,MaxY=250*1024};
        var watched=SceneReplication.Baseline(SceneReplication.Capture(sim,spec,0,null,cameraView:rect),sim,-1,1);
        watched.SpectatorCamera=true;
        var old=SceneReplication.Capture(sim,spec,0,null);
        Check(!old.OrderedEntities.Any(e=>e.Kind==EntityKind.Food)&&watched.Entities.Any(e=>e.Kind==EntityKind.Food),"large watcher fixture did not reproduce old AOI clipping");
        File.WriteAllBytes(Path.Combine(folder,"watch.bin"),Wire(watched).ToByteArray());
    }
    private static void ClientValidation(MatchSimulation sim,RoomSpec spec)
    {
        var view=SceneReplication.Capture(SceneReplication.CaptureWorld(sim,spec),0,null);var baseline=SceneReplication.Baseline(view,sim,0,1);
        baseline.FriendLocations=true;baseline.Friends.Add(new PlayerLocation{Slot=1,X=220*1024,Y=220*1024,SpawnVersion=(uint)sim.SpawnVersions[1]});
        Envelope Wire(SceneBaseline b)=>new(){ProtocolVersion=1,RoomId=spec.RoomId,RoomGeneration=1,SessionGeneration=1,
            SubscriptionGeneration=1,BaselineId=1,ServerTick=(uint)sim.Tick,Baseline=b};
        var scene=new ReplicatedScene{AllowFriendLocations=true};scene.Apply(Wire(baseline));
        baseline.Friends[0].X=0;Check(scene.TryGetFriendLocation(1,out var p)&&p.X==220,"retained mutable friend packet");
        foreach(string mode in new[]{"duplicate","bounds","unknown","self","capability"})
        {
            var invalid=baseline.Clone();invalid.StateId=2;invalid.Friends[0].X=220*1024;
            if(mode=="duplicate")invalid.Friends.Add(invalid.Friends[0].Clone());
            if(mode=="bounds")invalid.Friends[0].X=-1;
            if(mode=="unknown")invalid.Friends[0]=PlayerLocation.Parser.ParseFrom(invalid.Friends[0].ToByteArray().Concat(new byte[]{0x78,1}).ToArray());
            if(mode=="self")invalid.Friends[0].Slot=0;
            if(mode=="capability")invalid.FriendLocations=false;
            bool rejected=false;try{scene.Apply(Wire(invalid));}catch(InvalidOperationException){rejected=true;}
            Check(rejected&&scene.StateId==1&&scene.TryGetFriendLocation(1,out p)&&p.X==220,"invalid metadata partially published: "+mode);
        }
        var legacy=SceneReplication.Baseline(view,sim,0,1);new ReplicatedScene().Apply(Wire(legacy));
    }
}
