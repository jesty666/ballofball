using Ball.Domain;

// A real tick3 replenishment used to leave the running AI grid empty, while
// restoring the exact same full state rebuilt food0 at its new position.
// Tick4 then diverged despite matching hashes at the tick3 checkpoint.
public static class FoodGridRecoveryChecks
{
    private const int Bot=4;
    private static MatchConfig Configuration()
        =>new MatchConfig(GameMode.Free,seed:3,players:5,foodCount:1,uniformStartMass:true);

    public static void Run()
    {
        CheckReplenishmentRecovery();
        CheckHumanFeedBeforeAI();
        Console.WriteLine("FOOD_GRID_RECOVERY PASS tick3_respawn_tick4_AI checkpoint baseline confirmed_frames=240 same_tick_human_feed");
    }

    private static MatchSimulation Prepare(V2? botPosition)
    {
        var simulation=new MatchSimulation(Configuration());
        Array.Clear(simulation.VirusActive);
        for(int owner=0;owner<5;owner++)simulation.SetHumanControlled(owner,botPosition is null||owner!=Bot);
        var positions=new[]{simulation.Pellets[0].Position,new V2(20,20),new V2(230,20),new V2(20,230),botPosition??new V2(230,230)};
        for(int owner=0;owner<5;owner++)
        {
            int id=owner*MatchConfig.MaxFragments;var body=simulation.Bodies[id];
            body.Position=body.Previous=positions[owner];body.Velocity=body.LastVelocity=new V2();body.MergeAt=1000;
            simulation.Bodies[id]=body;
        }
        return simulation;
    }

    private static void CheckReplenishmentRecovery()
    {
        var commands=new PlayerCommand[5];
        // Predict the ordinary deterministic respawn without changing source
        // state/RNG or injecting a food position after the checkpoint.
        var warm=Prepare(null);
        warm.Step(commands);
        Check(!warm.Pellets[0].Active,"Food fixture did not consume food0 on tick1");
        warm.Step(commands);warm.Step(commands);
        V2 respawn=warm.Pellets[0].Position;
        Check(warm.Pellets[0].Active&&respawn.X>30&&respawn.X<220&&respawn.Y>30&&respawn.Y<220,
            "Deterministic respawn fixture no longer lies in the isolated interior");

        var source=Prepare(respawn-new V2(10,0));
        for(int i=0;i<3;i++)source.Step(commands);
        Check(source.Tick==3&&source.Pellets[0].Active&&(source.Pellets[0].Position-respawn).LengthSquared==0,
            "Source did not execute the real tick3 food respawn");
        var checkpointReference=new MatchSimulation(Configuration());
        checkpointReference.RestoreCheckpoint(source.CaptureCheckpoint());
        var baseline=SimulationBaseline.Capture(source,73,1);
        var baselineReference=baseline.Restore();
        using var sourceHash=new ReplayStateHasher();
        using var checkpointHash=new ReplayStateHasher();
        using var baselineHash=new ReplayStateHasher();
        byte[] boundary=sourceHash.Hash(source);
        Check(boundary.SequenceEqual(checkpointHash.Hash(checkpointReference))&&boundary.SequenceEqual(baselineHash.Hash(baselineReference)),
            "Full physics hashes differ at the tick3 recovery boundary");
        using var recorder=new SimulationFrameRecorder(source,73,1);
        using var replay=new ConfirmedSimulationReplay(73,maxRecoveryFrames:31);
        replay.InstallBaseline(baseline);
        for(int step=0;step<240;step++)
        {
            var frame=recorder.Step(commands);
            checkpointReference.Step(commands);baselineReference.Step(commands);
            byte[] expected=sourceHash.Hash(source);
            Check(expected.SequenceEqual(checkpointHash.Hash(checkpointReference)),
                $"Continuous/checkpoint recovery diverged at tick {source.Tick} after tick3 replenishment");
            Check(expected.SequenceEqual(baselineHash.Hash(baselineReference)),
                $"Continuous/confirmed baseline recovery diverged at tick {source.Tick}");
            var applied=replay.Receive(frame);
            Check(applied.Disposition==SimulationReplayDisposition.Applied&&applied.AppliedFrames==1&&
                replay.ConfirmedTick==source.Tick&&expected.SequenceEqual(replay.PhysicsHash),
                $"Confirmed frame failed after food-grid recovery at tick {source.Tick}: {applied.Disposition}");
            if(step==0)
            {
                V2 direction=source.CaptureCheckpoint().Directions[Bot];
                Check(direction.X>.99f&&Math.Abs(direction.Y)<.02f,
                    "Tick4 bot did not select the replenished food before moving");
            }
        }
    }

    private static void CheckHumanFeedBeforeAI()
    {
        var simulation=new MatchSimulation(new MatchConfig(GameMode.Free,seed:3,players:2,foodCount:0,uniformStartMass:true));
        Array.Clear(simulation.VirusActive);
        for(int owner=0;owner<2;owner++)
        {
            int id=owner*MatchConfig.MaxFragments;var body=simulation.Bodies[id];
            body.Position=body.Previous=new V2(100+owner*12,100);body.Velocity=body.LastVelocity=new V2(1,0);
            body.MergeAt=1000;simulation.Bodies[id]=body;
        }
        simulation.Step(new[]{new PlayerCommand{Direction=new V2(1,0),Feed=true},new PlayerCommand()});
        Check(simulation.Pellets.Any(p=>p.Active&&p.SpawnTick==1),"Human-feed fixture did not keep its new spore alive");
        V2 direction=simulation.CaptureCheckpoint().Directions[1];
        Check(direction.X<-.999f&&Math.Abs(direction.Y)<.0001f,
            "AI queried a stale grid before the human's same-tick feed was inserted");
    }
    private static void Check(bool condition,string message)
    {if(!condition)throw new InvalidOperationException(message);}
}
