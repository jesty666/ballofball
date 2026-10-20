using System.Reflection;
using Ball.Domain;

// Original main Scene::UpdateFeedWheel outputs are preserved under
// work/2026-10-20-feel-parity/followup-main-flow/replay_main_wheel_flow.json.
internal static class MainWheelInteractionChecks
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static int checks;
    private static void Check(bool value,string reason)
    {checks++;if(!value)throw new InvalidOperationException("Main wheel interactions: "+reason);}
    private static void Near(float actual,float expected,string reason,float tolerance=.0003f)
        =>Check(Math.Abs(actual-expected)<=tolerance,$"{reason}: {actual} != {expected}");
    private static void Invoke(MatchSimulation simulation,string method,params object[] arguments)
        =>typeof(MatchSimulation).GetMethod(method,Private)!.Invoke(simulation,arguments);
    private static MatchSimulation Empty(InteractionSchedule schedule=InteractionSchedule.MainPerBallV1)
    {
        var simulation=new MatchSimulation(new MatchConfig(GameMode.Free,players:1,foodCount:1,
            minimumViruses:0,uniformStartMass:true,dynamicFeedExpansion:true,interactions:schedule));
        Array.Clear(simulation.Bodies);Array.Clear(simulation.Pellets);Array.Clear(simulation.VirusActive);
        typeof(MatchSimulation).GetField("worldEntityGeneration",Private)!.SetValue(simulation,10000);
        return simulation;
    }
    private static void Wheel(MatchSimulation simulation,int slot,int id,float mass=200,float x=100.1f,float y=100.1f)
    {
        simulation.VirusActive[slot]=true;simulation.VirusGenerations[slot]=id;
        simulation.VirusMass[slot]=mass;simulation.Viruses[slot]=simulation.VirusPrevious[slot]=new V2(x,y);
        simulation.VirusVelocity[slot]=new V2();
    }
    private static void Feed(MatchSimulation simulation,int slot,int id,float mass=14,float x=100.1f,float y=100.1f,float vx=0,float vy=0)
    {
        int index=simulation.Config.FoodCount+slot;
        simulation.Pellets[index]=new Pellet{Active=true,LifeGeneration=id,Mass=mass,
            Position=new V2(x,y),Previous=new V2(x,y),Velocity=new V2(vx,vy),SpawnTick=-1};
    }
    private static void Advance(MatchSimulation simulation)
    {
        if(simulation.Config.Interactions==InteractionSchedule.MainPerBallV1)Invoke(simulation,"AdvanceMainWorldProjectiles");
        else{Invoke(simulation,"MoveSpores");Invoke(simulation,"MoveViruses");Invoke(simulation,"FeedViruses");}
    }
    private static int Count(MatchSimulation simulation)=>simulation.VirusActive.Count(active=>active);
    private static int Child(MatchSimulation simulation,int parent=0)
        =>Enumerable.Range(0,simulation.VirusActive.Length).Single(slot=>slot!=parent&&simulation.VirusActive[slot]);
    public static void Run()
    {
        checks=0;
        CheckImmediateBreak();CheckWheelAndFeedOrdering();CheckCandidateSnapshot();CheckCells();CheckNewborn();
        CheckNewbornPlayerInteraction();CheckIndependentState();CheckExpandedFeedPool();CheckPublicStep();
        Console.WriteLine($"MAIN_WHEEL_INTERACTION_CHECKS PASS checks={checks} native_cases=10 wheel_feed_ids cell_order prescreen immediate_break newborn_hold next_tick legacy");
    }
    private static void CheckImmediateBreak()
    {
        foreach(InteractionSchedule schedule in new[]{InteractionSchedule.LegacyGlobal,InteractionSchedule.MainPerBallV1})
        {
            var simulation=Empty(schedule);Wheel(simulation,0,1);
            Feed(simulation,0,10,vx:1);Feed(simulation,1,11,vy:1);Advance(simulation);
            bool main=schedule==InteractionSchedule.MainPerBallV1;
            Check(Count(simulation)==(main?2:3),"Immediate-break fix changed legacy or main birth count");
            Check(simulation.VirusMass[0]==(main?121:57),"Mother mass did not follow the native immediate-break boundary");
            if(!main)continue;
            int child=Child(simulation);
            Check(simulation.VirusMass[child]==107,"Native first child score differs");
            Near(simulation.VirusVelocity[0].Y,9.287351608276367f,"Second feed did not set final mother impulse");
            Near(simulation.VirusVelocity[child].X,32.04245853424072f,"Child lost first feed direction or moved in its birth tick");
            Near(simulation.Viruses[child].X,102.2549877166748f,"Child birth position differs from native output");
            Check(simulation.VirusVelocity[0].X==0&&simulation.VirusVelocity[child].Y==0,"Feed axes were combined");
            Check(!simulation.Pellets[1].Active&&!simulation.Pellets[2].Active,"Accepted feeds were not consumed exactly once");
        }
    }
    private static void CheckWheelAndFeedOrdering()
    {
        for(int swap=0;swap<2;swap++)
        {
            var simulation=Empty();int first=swap,second=1-swap;
            Wheel(simulation,first,10,100);Wheel(simulation,second,20,100);Feed(simulation,0,7,vx:1);Advance(simulation);
            Check(simulation.VirusMass[first]==114&&simulation.VirusMass[second]==100,"Two wheels competed by slot rather than stable ID");
            Near(simulation.VirusVelocity[first].X,9.222155570983887f,"Winner impulse differs from native");
            Check(simulation.VirusVelocity[second].LengthSquared==0,"Losing wheel inherited a consumed feed impulse");
            simulation=Empty();Wheel(simulation,0,1,100);
            Feed(simulation,first,10,vx:1);Feed(simulation,second,11,vy:1);Advance(simulation);
            Check(simulation.VirusMass[0]==128&&simulation.VirusVelocity[0].X==0,"Feed stable ID order changed mass or last impulse");
            Near(simulation.VirusVelocity[0].Y,9.35073947906494f,"Higher-ID feed did not supply last impulse");
        }
    }
    private static void CheckCandidateSnapshot()
    {
        var simulation=Empty();Wheel(simulation,0,1);
        Feed(simulation,0,10,vx:1);Feed(simulation,1,11,160,vy:1);Advance(simulation);
        Check(simulation.VirusMass[0]==107&&Count(simulation)==2,"A rejected candidate was rechecked after growth");
        Check(simulation.Pellets[2].Active,"Initial mass gate did not protect rejected feed");
        simulation=Empty();Wheel(simulation,0,1);
        Feed(simulation,0,10,vx:1);Feed(simulation,1,11,x:102.4f,vy:1);Advance(simulation);
        Check(simulation.VirusMass[0]==121&&!simulation.Pellets[2].Active,
            "A prescreened feed was rejected again after immediate split shrank the mother");
        Check(!IngestionRules.CanEat(107,new V2(100.1f,100.1f),14,new V2(102.4f,100.1346f)),
            "Radius-shrink fixture does not cross the strict geometry boundary");
    }
    private static void CheckCells()
    {
        for(int swap=0;swap<2;swap++)
        {
            var simulation=Empty();Wheel(simulation,0,1);
            Feed(simulation,swap,99,x:99.8f,y:99.8f,vx:1);
            Feed(simulation,1-swap,2,x:100.2f,y:100.2f,vy:1);Advance(simulation);
            int child=Child(simulation);
            Check(simulation.VirusMass[0]==121&&simulation.VirusMass[child]==107,"Cross-cell accepted feeds changed split allocation");
            Check(simulation.VirusVelocity[child].X>0&&simulation.VirusVelocity[child].Y==0&&
                simulation.VirusVelocity[0].X==0&&simulation.VirusVelocity[0].Y>0,"Feed ID or physical slot overrode native row-major cell order");
        }
    }
    private static void CheckNewborn()
    {
        var simulation=Empty();Wheel(simulation,0,1);
        Feed(simulation,0,10,vx:1);Feed(simulation,1,11,x:104);Advance(simulation);
        int child=Child(simulation);
        Check(simulation.VirusMass[child]==107&&simulation.Pellets[2].Active,"Newborn wheel consumed a feed in the old entry snapshot");
        Check(simulation.Viruses[child].X==simulation.VirusPrevious[child].X&&
            simulation.Viruses[child].Y==simulation.VirusPrevious[child].Y,"Newborn wheel moved during its birth tick");
        Near(simulation.VirusVelocity[child].X,32.04245853424072f,"Newborn velocity was damped in birth tick");
        Advance(simulation);
        Check(!simulation.Pellets[2].Active&&simulation.VirusMass[child]==121,"Newborn wheel failed to consume on the next tick");
        Near(simulation.Viruses[child].X,103.36365509033203f,"Newborn first flight step differs from native");
        Check(simulation.VirusVelocity[child].LengthSquared==0,"A stationary accepted feed did not replace wheel velocity with zero");
    }
    private static void CheckNewbornPlayerInteraction()
    {
        var simulation=Empty();Wheel(simulation,0,1);
        Feed(simulation,0,10,vx:1);Advance(simulation);int child=Child(simulation);
        simulation.Bodies[0]=new Body{Active=true,Owner=0,Generation=1,OrderKey=1,Mass=300,
            Position=simulation.Viruses[child],Previous=simulation.Viruses[child]};
        Invoke(simulation,"PrepareMainInteractionGrids");Invoke(simulation,"ResolveMainGridIngestion",0);
        Check(!simulation.VirusActive[child],"A newborn wheel was hidden from the later player interaction phase");
    }
    private static void CheckIndependentState()
    {
        var simulation=Empty();Wheel(simulation,0,1,100);Feed(simulation,0,10,vx:1);
        simulation.Pellets[0]=new Pellet{Active=true,LifeGeneration=99,Mass=1,Position=new V2(100.1f,100.1f)};
        simulation.Bodies[0]=new Body{Active=true,Owner=0,OrderKey=25,Generation=7,Mass=50,
            Position=new V2(40,50),Previous=new V2(39,50),Velocity=new V2(2,3),Steering=new V2(.2f,.3f),MergeAt=123};
        ulong counter=(ulong)typeof(MatchSimulation).GetField("nextBallOrderKey",Private)!.GetValue(simulation)!;
        Advance(simulation);
        Body body=simulation.Bodies[0];
        Check(body.OrderKey==25&&body.Generation==7&&body.Mass==50&&body.MergeAt==123&&
            body.Position.X==40&&body.Previous.X==39&&body.Velocity.Y==3&&body.Steering.Y==.3f,
            "World projectile stage altered player control or ball ordering state");
        Check((ulong)typeof(MatchSimulation).GetField("nextBallOrderKey",Private)!.GetValue(simulation)! ==counter,
            "Wheel birth consumed the independent ball key counter");
        Check(simulation.Pellets[0].Active&&simulation.StaticFoodVersion==0,"Wheel stage consumed static food");
    }
    private static void CheckExpandedFeedPool()
    {
        var simulation=Empty();Invoke(simulation,"EnsureDynamicFeedCapacity",1500);Wheel(simulation,0,1,100);
        Feed(simulation,1499,10,vx:1);Advance(simulation);
        Check(simulation.VirusMass[0]==114&&!simulation.Pellets[1500].Active,"Expanded feed capacity was omitted from sorted grid or candidate scratch");
    }
    private static void CheckPublicStep()
    {
        var simulation=Empty();Wheel(simulation,0,1);
        Feed(simulation,0,10,vx:1);Feed(simulation,1,11,vy:1);simulation.Step(new PlayerCommand());
        Check(simulation.VirusMass[0]==121&&Count(simulation)==2,"Public MainPerBallV1 step did not call the native wheel schedule");
    }
}
