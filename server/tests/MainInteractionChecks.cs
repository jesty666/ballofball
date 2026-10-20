using System.Diagnostics;
using System.Reflection;
using Ball.Domain;

internal static class MainInteractionChecks
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private const ulong FirstLocalKey=1UL<<32;
    private static int checks;
    private static void Check(bool value,string reason)
    {checks++;if(!value)throw new InvalidOperationException("Main interactions: "+reason);}
    private static T Field<T>(MatchSimulation simulation,string name)
        =>(T)typeof(MatchSimulation).GetField(name,Private)!.GetValue(simulation)!;
    private static object? Invoke(MatchSimulation simulation,string name,params object[] arguments)
        =>typeof(MatchSimulation).GetMethod(name,Private)!.Invoke(simulation,arguments);
    private static void Tick(MatchSimulation simulation,int tick)
        =>typeof(MatchSimulation).GetProperty("Tick")!.SetValue(simulation,tick);
    private static void Counter(MatchSimulation simulation,ulong value)
        =>typeof(MatchSimulation).GetField("nextBallOrderKey",Private)!.SetValue(simulation,value);
    private static Body Cell(int owner,int id,float mass,float x=100,float y=100,int generation=1)
        =>new(){Active=true,Owner=owner,ExternalId=id,OrderKey=(uint)id+1UL,Mass=mass,
            Position=new V2(x,y),Previous=new V2(x,y),Generation=generation};
    private static MatchSimulation Empty(int players=2,int foodCount=0,
        InteractionSchedule schedule=InteractionSchedule.MainPerBallV1,DecayPolicy decay=DecayPolicy.Legacy,
        GameMode mode=GameMode.Free,int[]? teams=null)
    {
        var simulation=new MatchSimulation(new MatchConfig(mode,players:players,foodCount:foodCount,minimumViruses:0,
            uniformStartMass:true,interactions:schedule,decay:decay,teamIds:teams));
        Array.Clear(simulation.Bodies);Array.Clear(simulation.Pellets);Array.Clear(simulation.VirusActive);
        Array.Clear(Field<float[]>(simulation,"protectionUntil"));
        for(int owner=0;owner<simulation.Config.Players;owner++)
        {simulation.SetHumanControlled(owner,true);Field<V2[]>(simulation,"movementTargets")[owner]=new V2(100,100);}
        typeof(MatchSimulation).GetField("generation",Private)!.SetValue(simulation,10000);
        Counter(simulation,FirstLocalKey+10001);Tick(simulation,1);return simulation;
    }
    private static void Owner(MatchSimulation simulation,int owner=0)
    {
        Invoke(simulation,"UpdateMass");Invoke(simulation,"PrepareMainInteractionGrids");
        Invoke(simulation,"MoveMainPlayerBodies",owner,true);
    }
    private static void Virus(MatchSimulation simulation,int slot,int id,float mass,float x,float y)
    {
        simulation.VirusActive[slot]=true;simulation.VirusGenerations[slot]=id;simulation.VirusMass[slot]=mass;
        simulation.Viruses[slot]=simulation.VirusPrevious[slot]=new V2(x,y);
    }
    public static void Run()
    {
        checks=0;
        CheckPlayerSchedule();CheckEnemyChains();CheckSelfOrderingAndLife();CheckGridOrdering();
        CheckVirusBatchesAndBirths();CheckTeamLastBall();CheckSplitAndKeys();CheckSceneDeltaKeyReservation();CheckDecay();CheckTraining();
        CheckFullRoomCost();
        Console.WriteLine($"MAIN_INTERACTION_CHECKS PASS checks={checks} player_ids ordered_life_snapshots current_receiver no_rescan food_authority cell_order virus_prescreen newborn_hold self_order split_keys training decay_policies full_room");
    }
    private static void CheckPlayerSchedule()
    {
        foreach(InteractionSchedule schedule in new[]{InteractionSchedule.LegacyGlobal,InteractionSchedule.MainPerBallV1})
        {
            var simulation=Empty(schedule:schedule);
            simulation.Bodies[0]=Cell(0,1,200);simulation.Bodies[16]=Cell(1,2,100,101.5f);
            simulation.Bodies[16].Velocity=new V2(50,0);
            simulation.Step(new[]{new PlayerCommand(),new PlayerCommand{Direction=new V2(1,0)}});
            bool main=schedule==InteractionSchedule.MainPerBallV1;
            Check(simulation.Bodies[16].Active!=main&&simulation.Bodies[0].Mass==(main?300:200),
                "Earlier main player did not consume the next player's unmoved ball, or legacy scheduling changed");
            if(main)Check(simulation.Bodies[16].Position.X==101.5f,"An already consumed body still moved later in this tick");
        }
        // Owners 0/1 deliberately oppose their external player ordering.
        var roster=new SceneRoster(new[]{new PlayerRecord(20,1,0,101,100,100),new PlayerRecord(10,1,0,100,100,200)},
            new[]{new BallRecord(2,20,101,100,100),new BallRecord(1,10,100,100,200)});
        var imported=new MatchSimulation(new MatchConfig(GameMode.Free,sceneRoster:roster,foodCount:0,minimumViruses:0,
            interactions:InteractionSchedule.MainPerBallV1));
        Array.Clear(Field<float[]>(imported,"protectionUntil"));imported.SetHumanControlled(1,true);
        imported.Bodies[0].Position=new V2(101.5f,100);imported.Bodies[0].Velocity=new V2(50,0);
        imported.Step(new[]{new PlayerCommand{Direction=new V2(1,0)},new PlayerCommand()});
        Check(!imported.Bodies[0].Active&&imported.Bodies[16].Mass==300,"Physical owner order replaced external PlayerIds order");
    }
    private static void CheckEnemyChains()
    {
        for(int swap=0;swap<2;swap++)for(int chain=0;chain<2;chain++)
        {
            var simulation=Empty();simulation.Bodies[0]=Cell(0,1,200);
            int first=swap==0?16:17,second=swap==0?17:16;
            simulation.Bodies[first]=Cell(1,2,chain==0?160:140,100.1f,100.1f,900);
            simulation.Bodies[second]=Cell(1,3,chain==0?140:160,100.1f,100.1f,2);
            Owner(simulation);
            Check(simulation.Bodies[0].Mass==(chain==0?340:500)&&simulation.Bodies[first].Active==(chain==0)&&!simulation.Bodies[second].Active,
                "Enemy chain changed with slots, followed Generation, or rescanned an earlier rejected ID");
            Check(simulation.GetEnemyBodyIngestions(0)==(chain==0?1:2),"Successful body consumption did not record exactly one event");
        }
        var currentSmall=Empty();currentSmall.Bodies[0]=Cell(0,1,100);currentSmall.Bodies[16]=Cell(1,2,200);
        Owner(currentSmall);
        Check(currentSmall.Bodies[0].Active&&currentSmall.Bodies[16].Mass==200,"Current receiver pass reverse-consumed itself through a future large ball");
        var owners=Empty(players:3);owners.Bodies[0]=Cell(0,1,200);owners.Bodies[16]=Cell(1,2,140);owners.Bodies[32]=Cell(2,3,240);
        Owner(owners);
        Check(owners.Bodies[0].Mass==580&&!owners.Bodies[16].Active&&!owners.Bodies[32].Active,
            "Owner-level mass filtering used receiver mass from before an earlier owner's consumption");
    }
    private static void CheckSelfOrderingAndLife()
    {
        var equal=Empty(players:1);equal.Bodies[0]=Cell(0,10,100,generation:1);equal.Bodies[1]=Cell(0,1,100,generation:900);
        Tick(equal,25);Invoke(equal,"MoveMainPlayerBodies",0,false);
        Check(!equal.Bodies[0].Active&&equal.Bodies[1].Mass==200,"Equal self merge used slot or Generation instead of ball key");
        var siblings=Empty(players:1);siblings.Bodies[0]=Cell(0,1,100);
        siblings.Bodies[1]=Cell(0,20,50,generation:2);siblings.Bodies[2]=Cell(0,10,50,generation:900);
        Tick(siblings,25);Invoke(siblings,"OwnSeparation",0);
        Check(siblings.Bodies[0].Mass==150&&siblings.Bodies[1].Active&&!siblings.Bodies[2].Active,
            "Sibling ID order or live merge renewal differs from the native self-merge prefix");
        Check(Math.Round(siblings.Bodies[0].MergeAt*1000d)==20317,"Ordered self merge changed receiver renewal");
        Array snapshot=Field<Array>(siblings,"mainMovementOrder");
        Invoke(siblings,"CaptureMainBallSnapshot",0,snapshot);
        object captured=snapshot.GetValue(0)!;
        Check((bool)Invoke(siblings,"IsMainSnapshotLive",captured)!,"Fresh movement snapshot is not live");
        siblings.Bodies[0].Generation++;
        Check(!(bool)Invoke(siblings,"IsMainSnapshotLive",captured)!,"Reused slot with the same key impersonated the previous snapshot life");
        siblings.Bodies[0].Generation--;siblings.Bodies[0].OrderKey++;
        Check(!(bool)Invoke(siblings,"IsMainSnapshotLive",captured)!,"Changed key impersonated the old snapshot life");
    }
    private static void CheckGridOrdering()
    {
        var category=Empty(players:1,foodCount:1);category.Bodies[0]=Cell(0,1,18);
        category.Pellets[0]=new Pellet{Active=true,Mass=1,Position=new V2(100.1f,100.1f),LifeGeneration=99};
        category.Pellets[1]=new Pellet{Active=true,Mass=14,Position=new V2(100.1f,100.1f),LifeGeneration=1};
        Owner(category);
        Check(category.Bodies[0].Mass==33&&!category.Pellets[1].Active,"Food did not precede feed inside the same cell");
        var cells=Empty(players:1,foodCount:1);cells.Bodies[0]=Cell(0,1,18);
        cells.Pellets[0]=new Pellet{Active=true,Mass=1,Position=new V2(100.1f,100.1f),LifeGeneration=2};
        cells.Pellets[1]=new Pellet{Active=true,Mass=14,Position=new V2(99.9f,99.9f),LifeGeneration=99};
        Owner(cells);
        Check(cells.Bodies[0].Mass==19&&cells.Pellets[1].Active,"Category or ID order overrode row-major cell order or rescanned an earlier cell");
        var authority=Empty(foodCount:1);authority.Bodies[0]=Cell(0,1,200);authority.Bodies[16]=Cell(1,2,160,100.1f,100.1f);
        authority.Pellets[0]=new Pellet{Active=true,Mass=1,Position=new V2(100.1f,100.1f),LifeGeneration=7};
        authority.Pellets[1]=new Pellet{Active=true,Mass=14,Position=new V2(100.1f,100.1f),LifeGeneration=8};
        Owner(authority);
        Check(authority.Bodies[0].Mass==375&&!authority.Bodies[16].Active,"Project authoritative food/feed scoring did not feed the later enemy mass gate");
        var strict=Empty(players:1,foodCount:1);strict.Bodies[0]=Cell(0,1,200);strict.Bodies[0].Velocity=new V2(50,0);
        strict.Pellets[0]=new Pellet{Active=true,Mass=1,Position=new V2(98,100),LifeGeneration=7};Owner(strict);
        Check(strict.Pellets[0].Active&&strict.Bodies[0].Mass==200,"Native cached-rectangle removal leaked into authoritative strict food eligibility");
        var tooSmall=Empty(players:1);tooSmall.Bodies[0]=Cell(0,1,10);
        tooSmall.Pellets[0]=new Pellet{Active=true,Mass=14,Position=new V2(100.1f,100.1f),LifeGeneration=7};Owner(tooSmall);
        Check(tooSmall.Pellets[0].Active&&tooSmall.Bodies[0].Mass==10,"Strict feed mass gate was bypassed");
        var dynamicIds=Empty(players:1);dynamicIds.Bodies[0]=Cell(0,1,100);
        dynamicIds.Pellets[0]=new Pellet{Active=true,Mass=14,Position=new V2(100.1f,100.1f),LifeGeneration=20};
        dynamicIds.Pellets[1]=new Pellet{Active=true,Mass=80,Position=new V2(100.1f,100.1f),LifeGeneration=10};
        Owner(dynamicIds);
        Check(dynamicIds.Bodies[0].Mass==114&&!dynamicIds.Pellets[0].Active&&dynamicIds.Pellets[1].Active,
            "Dynamic feeds were ordered by physical slot instead of stable BallID");
        var restoredOrder=Empty(players:1,foodCount:2);restoredOrder.Bodies[0]=Cell(0,1,100);
        restoredOrder.Pellets[0]=new Pellet{Active=true,Mass=80,Position=new V2(100.1f,100.1f),LifeGeneration=10};
        restoredOrder.Pellets[1]=new Pellet{Active=true,Mass=14,Position=new V2(100.1f,100.1f),LifeGeneration=20};
        Invoke(restoredOrder,"UpdateMass");Invoke(restoredOrder,"PrepareMainInteractionGrids");
        var reordered=restoredOrder.CaptureCheckpoint();
        reordered.Pellets[0]=new Pellet{Active=true,Mass=14,Position=new V2(100.1f,100.1f),LifeGeneration=20};
        reordered.Pellets[1]=new Pellet{Active=true,Mass=80,Position=new V2(100.1f,100.1f),LifeGeneration=10};
        restoredOrder.RestoreCheckpoint(reordered);Owner(restoredOrder);
        Check(restoredOrder.Bodies[0].Mass==114&&!restoredOrder.Pellets[0].Active&&restoredOrder.Pellets[1].Active,
            "Checkpoint restore reused stale static-food slot ordering");
        for(int swap=0;swap<2;swap++)
        {
            var ids=Empty(players:1,foodCount:2);ids.Bodies[0]=Cell(0,1,200);
            ids.Pellets[swap]=new Pellet{Active=true,Mass=160,Position=new V2(100.1f,100.1f),LifeGeneration=2};
            ids.Pellets[1-swap]=new Pellet{Active=true,Mass=140,Position=new V2(100.1f,100.1f),LifeGeneration=3};Owner(ids);
            Check(ids.Bodies[0].Mass==340&&ids.Pellets[swap].Active&&!ids.Pellets[1-swap].Active,
                "Within-category stable entity IDs did not override physical pellet slots");
        }
    }
    private static void FillOwn(MatchSimulation simulation,float x=100)
    {
        simulation.Bodies[0]=Cell(0,1,200,x);
        for(int slot=1;slot<16;slot++)simulation.Bodies[slot]=Cell(0,100+slot,10,180+(slot-1)%5*10,180+(slot-1)/5*10,slot+1);
        Field<V2[]>(simulation,"movementTargets")[0]=new V2(x,100);
    }
    private static void CheckVirusBatchesAndBirths()
    {
        for(int swap=0;swap<2;swap++)for(int cross=0;cross<2;cross++)
        {
            var simulation=Empty(players:1);FillOwn(simulation,cross==0?100:102.2f);
            Virus(simulation,swap,7,100,cross==0?100.1f:103,100);
            Virus(simulation,1-swap,8,10,cross==0?103:105.1f,100);
            Owner(simulation);
            Check(simulation.Bodies[0].Mass==(cross==0?300:310)&&!simulation.VirusActive[swap]&&simulation.VirusActive[1-swap]==(cross==0),
                "Virus candidates were not prescreened per cell in stable ID order");
        }
        var chain=Empty();FillOwn(chain);chain.Bodies[16]=Cell(1,2,220,100.1f,100.1f);Virus(chain,0,7,100,100.1f,100.1f);
        Owner(chain);Check(chain.Bodies[0].Mass==520&&!chain.Bodies[16].Active,"Enemy ingestion ran before this receiver's virus score gain");
        var birth=Empty(players:1);birth.Bodies[0]=Cell(0,1,200);Virus(birth,0,7,100,100.1f,100.1f);Owner(birth);
        var children=birth.Bodies.Where(body=>body.Active&&body.ExternalId<0).ToArray();
        Check(children.Length==9&&birth.Bodies[0].Mass==30,"Virus birth fixture did not produce native ordinary 9-child burst");
        foreach(Body child in children)
        {
            Check(child.Mass==30&&child.Position.X==child.Previous.X&&child.Position.Y==child.Previous.Y,
                "A newborn virus fragment moved in the player's entry snapshot");
            Check(Math.Abs(child.Velocity.Length-(56+8*child.Radius))<.0001f&&child.OrderKey!=0,
                "A newborn virus fragment was damped or born without a key");
        }
        Check(birth.Bodies.Where(body=>body.Active).Select(body=>body.OrderKey).Distinct().Count()==10,"Burst reused an existing live ball key");
        var reused=Empty(players:1);reused.Bodies[0]=Cell(0,1,200);reused.Bodies[1]=Cell(0,2,50,generation:2);
        Virus(reused,0,7,100,100.1f,100.1f);Owner(reused);
        Body replacement=reused.Bodies[1];
        Check(replacement.Active&&replacement.ExternalId<0&&replacement.Generation!=2&&replacement.Mass==35,
            "Self merge did not free and reuse the captured sibling slot during the virus burst");
        Check(replacement.Position.X==replacement.Previous.X&&replacement.Position.Y==replacement.Previous.Y&&
            Math.Abs(replacement.Velocity.Length-(56+8*replacement.Radius))<.0001f,
            "A reused slot's newborn life impersonated and moved as its deleted snapshot predecessor");
        var lowered=Empty();lowered.Bodies[0]=Cell(0,1,200);lowered.Bodies[16]=Cell(1,2,100);
        Virus(lowered,0,7,100,100.1f,100.1f);Invoke(lowered,"UpdateMass");Invoke(lowered,"MoveMainBodies",true);
        Check(!lowered.Bodies[0].Active&&lowered.Bodies[16].Mass==400&&lowered.Bodies.Count(body=>body.Active)==1,
            "A burst did not lower its owner's cached mass bound before the next player consumed its newborns");
    }
    private static void CheckTeamLastBall()
    {
        var simulation=Empty(players:3,mode:GameMode.Teams,teams:new[]{1,1,2});simulation.Bodies[0]=Cell(0,1,1000);
        simulation.Bodies[16]=Cell(1,2,100,100.1f,100.1f);simulation.Bodies[17]=Cell(1,3,100,100.1f,100.1f);
        Owner(simulation);
        Check(!simulation.Bodies[16].Active&&simulation.Bodies[17].Active&&simulation.Bodies[0].Mass==1100,
            "Current live same-team fragment count did not preserve the final ball");
        Check(simulation.GetEnemyBodyIngestions(0)==0&&simulation.GetPlayerMatchStatistics(0).BodyIngestions==1,
            "Friendly transfer emitted an enemy consumption or duplicated statistics");
        var zeros=Empty(players:3,mode:GameMode.Teams,teams:new[]{0,0,1});zeros.Bodies[0]=Cell(0,1,1000);zeros.Bodies[16]=Cell(1,2,100);
        Owner(zeros);Check(!zeros.Bodies[16].Active&&zeros.GetEnemyBodyIngestions(0)==1,"Zero team ID acquired positive-team final-ball protection");
    }
    private static void CheckSplitAndKeys()
    {
        foreach(InteractionSchedule schedule in new[]{InteractionSchedule.LegacyGlobal,InteractionSchedule.MainPerBallV1})
        {
            var simulation=Empty(players:1,schedule:schedule);
            for(int slot=0;slot<15;slot++)
            {
                simulation.Bodies[slot]=Cell(0,100+slot,1000,30+slot*10,125,slot+20);simulation.Bodies[slot].MergeAt=1000;
                simulation.Bodies[slot].Velocity=simulation.Bodies[slot].LastVelocity=new V2(1,0);
                if(schedule==InteractionSchedule.LegacyGlobal)simulation.Bodies[slot].OrderKey=0;
            }
            simulation.Bodies[14].ExternalId=1;
            if(schedule==InteractionSchedule.MainPerBallV1)simulation.Bodies[14].OrderKey=2;
            Field<V2[]>(simulation,"directions")[0]=new V2(1,0);
            Invoke(simulation,"UpdateMass");Invoke(simulation,"Split",0,new V2(1,0),.5f);
            bool main=schedule==InteractionSchedule.MainPerBallV1;
            Check(simulation.Bodies[main?14:0].Mass==500&&simulation.Bodies[main?0:14].Mass==1000,
                $"Split cap priority did not use {schedule} ordering: slot0={simulation.Bodies[0].Mass} slot14={simulation.Bodies[14].Mass}");
            Check(simulation.Bodies[15].OrderKey==(main?FirstLocalKey+10001:0),"Split child key assignment does not match schedule policy");
        }
        var imported=new MatchSimulation(new MatchConfig(GameMode.Free,players:1,foodCount:0,minimumViruses:0,
            sceneRoster:new SceneRoster(new[]{new PlayerRecord(7,1,0,100,100,200)},new[]{new BallRecord(int.MaxValue,7,100,100,200)}),
            interactions:InteractionSchedule.MainPerBallV1));
        Check(imported.Bodies[0].OrderKey==2147483648UL&&Field<ulong>(imported,"nextBallOrderKey")>2147483648UL,
            "Imported unsigned ID mapping or next-unused counter is incorrect");
        Counter(imported,ulong.MaxValue);bool exhausted=false;
        try{Invoke(imported,"AllocateBallOrderKey",-1);}catch(TargetInvocationException error)when(error.InnerException is InvalidOperationException){exhausted=true;}
        Check(exhausted&&Field<ulong>(imported,"nextBallOrderKey")==ulong.MaxValue,"Ordering key overflow wrapped or advanced the counter");
        var collision=Empty(players:1);collision.Bodies[0]=Cell(0,1,100);collision.Bodies[0].ExternalId=-1;collision.Bodies[0].OrderKey=10;
        Check(!(bool)Invoke(collision,"CanImportBallOrderKey",9,1)!,"An imported native ID collided with a different live local key");
    }
    private static void CheckSceneDeltaKeyReservation()
    {
        foreach(int externalId in new[]{1,0,int.MaxValue})
        {
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Free,players:2,foodCount:0,minimumViruses:0,
                interactions:InteractionSchedule.MainPerBallV1));
            int user=simulation.Config.PlayerIds[0];ulong otherKey=simulation.Bodies[16].OrderKey;
            Check(simulation.Bodies[0].OrderKey>=FirstLocalKey&&otherKey>=FirstLocalKey&&simulation.Bodies[0].OrderKey!=otherKey,
                "Fallback balls did not reserve future external IDs");
            Check(simulation.ApplySceneDelta(SceneDelta.AddBall(user,externalId,100,100,120)),
                "A legitimate imported ID collided with another player's unidentified fallback");
            Check(simulation.Bodies[0].ExternalId==externalId&&simulation.Bodies[0].OrderKey==(uint)externalId+1UL&&
                simulation.Bodies[16].OrderKey==otherKey&&simulation.Bodies.Count(body=>body.Active)==2,
                "AddBall failed to bind the placeholder with a stable external key");
            Check(simulation.ApplySceneDelta(SceneDelta.MoveBall(user,externalId,120,130))&&simulation.Bodies[0].Position.X==120&&
                simulation.Bodies[0].Position.Y==130,"Imported ball could not be moved by its real ID");
            Check(simulation.ApplySceneDelta(SceneDelta.SetScore(user,externalId,240))&&simulation.Bodies[0].Mass==240,
                "Imported ball could not receive its authoritative score");
            Check(simulation.ApplySceneDelta(SceneDelta.RemoveBall(user,externalId))&&!simulation.Bodies[0].Active,
                "Imported ball could not be removed by its real ID");
            Check((ulong)Invoke(simulation,"AllocateBallOrderKey",-1)!>=FirstLocalKey&&
                Field<ulong>(simulation,"nextBallOrderKey")>otherKey,"External imports moved the local counter into their reserved range");
        }
    }
    private static void CheckDecay()
    {
        foreach(InteractionSchedule schedule in new[]{InteractionSchedule.LegacyGlobal,InteractionSchedule.MainPerBallV1})
        foreach(DecayPolicy decay in new[]{DecayPolicy.Legacy,DecayPolicy.SporeFloor30})
        {
            var simulation=Empty(players:1,schedule:schedule,decay:decay);simulation.Bodies[0]=Cell(0,1,30);
            Tick(simulation,25);Invoke(simulation,"UpdateMass");Invoke(simulation,"MoveBodies");
            float expected=decay==DecayPolicy.Legacy?30*(1-.0023f):30;
            Check(BitConverter.SingleToInt32Bits(simulation.Bodies[0].Mass)==BitConverter.SingleToInt32Bits(expected),
                "Decay policy was inferred from interaction schedule or legacy multiplication changed precision");
        }
    }
    private static void CheckTraining()
    {
        var simulation=new MatchSimulation(TrainingCampRules.CreateConfiguration());
        Array.Clear(simulation.Pellets);Array.Clear(simulation.VirusActive);Array.Clear(Field<float[]>(simulation,"protectionUntil"));
        Check(simulation.Config.Interactions==InteractionSchedule.MainPerBallV1&&simulation.Config.Decay==DecayPolicy.SporeFloor30,
            "Training configuration did not explicitly enable both policies");
        Check(simulation.AddTrainingBall(),"Training target birth failed");
        Body target=simulation.Bodies[16];simulation.Bodies[0].Mass=100;
        simulation.Bodies[0].Position=simulation.Bodies[0].Previous=target.Position;simulation.Step(new PlayerCommand());
        Check(!simulation.Bodies[0].Active&&simulation.Bodies[16].Active&&simulation.Bodies[16].Mass==700,
            "Static target lost its ability to consume a smaller learner");
        Check(simulation.Bodies[16].Position.X==target.Position.X&&simulation.Bodies[16].Position.Y==target.Position.Y,
            "Training target moved during static interaction");
        var growth=new MatchSimulation(TrainingCampRules.CreateConfiguration());Array.Clear(growth.Pellets);Array.Clear(growth.VirusActive);
        Array.Clear(Field<float[]>(growth,"protectionUntil"));Check(growth.AddTrainingBall(),"Second training target birth failed");
        growth.Bodies[0].Position=growth.Bodies[16].Position;growth.Step(new PlayerCommand());
        Check(!growth.Bodies[16].Active&&growth.PlayerMass[0]==2100,"Learner lost ordinary consumption of the 600-point static target");
    }
    private static void CheckFullRoomCost()
    {
        var simulation=Empty(players:50,foodCount:3000);
        for(int slot=0;slot<simulation.Bodies.Length;slot++)
        {
            simulation.Bodies[slot]=Cell(slot/16,slot+1,10,4+slot%32*7.5f,4+slot/32*9f,slot+1);
            simulation.Bodies[slot].MergeAt=1000;
        }
        for(int slot=0;slot<simulation.Config.FoodCount;slot++)
            simulation.Pellets[slot]=new Pellet{Active=true,Mass=1,LifeGeneration=100000+slot,
                Position=new V2(2+slot%100*2.45f,2+slot/100*8.2f)};
        var commands=new PlayerCommand[50];
        const int warmupTicks=60,measuredTicks=100;
        for(int tick=0;tick<warmupTicks;tick++)simulation.Step(commands);
        var samples=new double[measuredTicks];var timer=Stopwatch.StartNew();
        long allocated=GC.GetAllocatedBytesForCurrentThread();
        for(int tick=0;tick<measuredTicks;tick++)
        {double start=timer.Elapsed.TotalMilliseconds;simulation.Step(commands);samples[tick]=timer.Elapsed.TotalMilliseconds-start;}
        timer.Stop();allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;Array.Sort(samples);
        Check(simulation.Bodies.Count(body=>body.Active)==800,"Full-room fixture lost a life during the movement benchmark");
        Console.WriteLine($"MAIN_INTERACTION_COST players=50 fragments=800 food_capacity=3000 warmup={warmupTicks} ticks={measuredTicks} average_ms={timer.Elapsed.TotalMilliseconds/measuredTicks:F3} p95_ms={samples[94]:F3} worst_ms={samples[99]:F3} allocated_bytes={allocated}");
    }
}
