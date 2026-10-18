using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

internal static class TeamCompassChecks
{
    private static void Check(bool value,string reason)
    {if(!value)throw new InvalidOperationException("Team compass: "+reason);}
    private static Envelope Wire(RoomSpec spec,uint tick)=>new() {ProtocolVersion=1,RoomId=spec.RoomId,RoomGeneration=1,
        SessionGeneration=1,SubscriptionGeneration=1,BaselineId=1,ServerTick=tick};
    private static MatchSimulation World(GameMode mode=GameMode.Teams)
    {
        var sim=new MatchSimulation(new MatchConfig(mode,players:6,foodCount:0,uniformStartMass:true,
            teamIds:mode==GameMode.Teams?new[]{1,1,1,1,1,2}:null));
        Array.Clear(sim.Bodies);Array.Clear(sim.Pellets);Array.Clear(sim.VirusActive);
        V2[] positions=[new(125,125),new(10,125),new(240,125),new(125,10),new(125,240),new(230,230)];
        for(int owner=0;owner<6;owner++)
        {
            sim.SetHumanControlled(owner,true);
            for(int fragment=0;fragment<(owner is >0 and <5?16:1);fragment++)
                sim.Bodies[owner*16+fragment]=new Body {Active=true,Owner=owner,ExternalId=owner*16+fragment,
                    Generation=owner*16+fragment+1,Mass=fragment==0?100:40,Position=positions[owner],Previous=positions[owner],MergeAt=1000};
        }
        return sim;
    }
    public static void Run()
    {
        var sim=World();var spec=new RoomSpec("COMPASS","COMPASS",1,"teams",6,0,100,
            Enumerable.Range(0,6).Select(i=>new MemberSpec("compass-"+i,i,"队友"+i)).ToArray());
        var scene=new ReplicatedScene();var world=SceneReplication.CaptureWorld(sim,spec);
        var first=SceneReplication.Capture(world,0,null);
        Check(first.OrderedEntities.Length==5,"Outside AOI sent whole fragment groups instead of four ally anchors");
        Check(first.OrderedEntities.All(e=>e.Kind==EntityKind.Body&&e.OwnerSlot<5),"Enemy position leaked outside AOI");
        Check(first.OrderedEntities.Select(e=>e.OwnerSlot).Order().SequenceEqual(new uint[]{0,1,2,3,4}),"An offscreen teammate is missing");
        var initial=Wire(spec,world.Tick);initial.Baseline=SceneReplication.Baseline(first,sim,0,1);scene.Apply(Envelope.Parser.ParseFrom(initial.ToByteArray()));
        Check(scene.Bodies.Count(b=>b.Active)==5&&scene.Bodies[16].Position.X==10,"Canonical baseline did not reach the actual client decoder");
        ViewSnapshot previous=first;uint state=1;int motions=0;
        for(int tick=0;tick<20;tick++)
        {
            // A distant teammate moves while remaining outside camera AOI.
            sim.Bodies[16].Position+=new V2(.25f,.125f);sim.Step(new PlayerCommand[6]);
            world=SceneReplication.CaptureWorld(sim,spec);var next=SceneReplication.Capture(world,0,previous.View);
            var envelope=Wire(spec,world.Tick);envelope.Delta=SceneReplication.Delta(previous,next,sim,state,++state,true);
            motions+=envelope.Delta.Motions.Count;scene.Apply(Envelope.Parser.ParseFrom(envelope.ToByteArray()));
            Check(Math.Abs(scene.Bodies[16].Position.X-sim.Bodies[16].Position.X)<.002f,"Offscreen position became stale");previous=next;
        }
        Check(motions>0,"Compact moving anchor path was not exercised");
        sim.Bodies[17].Mass=200;world=SceneReplication.CaptureWorld(sim,spec);
        var switched=SceneReplication.Capture(world,0,previous.View);var swap=Wire(spec,world.Tick);
        swap.Delta=SceneReplication.Delta(previous,switched,sim,state,++state,true);scene.Apply(Envelope.Parser.ParseFrom(swap.ToByteArray()));
        Check(!scene.Bodies[16].Active&&scene.Bodies[17].Active,"Largest-cell switch left a stale offscreen anchor");
        previous=switched;
        for(int id=16;id<32;id++)sim.Bodies[id].Active=false;
        world=SceneReplication.CaptureWorld(sim,spec);var dead=SceneReplication.Capture(world,0,previous.View);var removed=Wire(spec,world.Tick);
        removed.Delta=SceneReplication.Delta(previous,dead,sim,state,++state,true);scene.Apply(Envelope.Parser.ParseFrom(removed.ToByteArray()));
        Check(!scene.Bodies.Any(b=>b.Active&&b.Owner==1),"Dead teammate retained an arrow position");
        var spectator=SceneReplication.Capture(world,5,null);
        Check(spectator.OrderedEntities.All(e=>e.OwnerSlot==5),"Observed enemy team received another team's offscreen positions");
        var free=World(GameMode.Free);var freeWorld=SceneReplication.CaptureWorld(free,spec);
        Check(SceneReplication.Capture(freeWorld,0,null).OrderedEntities.Length==1,"Free mode received offscreen compass bodies");
        TeamCompassStabilityChecks.Run();
        Console.WriteLine("TEAM_COMPASS_CHECKS PASS four_bounded_anchors no_outside_enemy free_excluded spectator_team_scope canonical_client_baseline compact_motion largest_switch death_removal");
    }
}
