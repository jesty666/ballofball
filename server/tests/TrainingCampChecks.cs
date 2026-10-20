using Ball.Domain;

internal static class TrainingCampChecks
{
    private static void Check(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
    private static int Fragments(MatchSimulation sim)=>sim.Bodies.Count(b=>b.Active&&b.Owner==0);
    public static void Run()
    {
        var sim=new MatchSimulation(TrainingCampRules.CreateConfiguration());
        Check(sim.Config.Mode==GameMode.Practice&&sim.Config.TrainingTargets&&sim.IsHumanControlled(0)&&sim.PlayerMass[0]==1500,"Training is not solo practice with 1500 points");
        sim.Bodies[0].Velocity=sim.Bodies[0].LastVelocity=new V2(1,0);
        sim.Step(new PlayerCommand{Direction=new V2(1,0),Split=true});
        Check(Fragments(sim)==2,"Training cannot split normally");
        var commands=new PlayerCommand[sim.Config.Players];var sources=new SimulationActionSource[sim.Config.Players];
        commands[0]=new PlayerCommand{Direction=new V2(1,0),Feed=true};sources[0]=new SimulationActionSource(1,0,1,1);sim.Step(commands,sources);
        Check(sim.CaptureActionTrace(0).BirthCount>0,"Training cannot feed normally");
        sim.ResetTrainingScore();Check(Fragments(sim)==2&&Math.Abs(sim.PlayerMass[0]-1500)<.01f,"Reset did not preserve count and restore total1500");
        Check(sim.Bodies.Where(b=>b.Active).All(b=>b.Mass==750),"Reset score is not distributed across current cells");
        sim.Bodies[1].Mass=250;sim.ClearTrainingFragments();
        Check(Fragments(sim)==1&&sim.PlayerMass[0]==1000,"Clear did not collect fragments while preserving total");
        sim.SetPaused(true);sim.ResetTrainingScore();Check(sim.PlayerMass[0]==1500&&sim.Phase==MatchPhase.Paused,"Paused reset failed");sim.SetPaused(false);
        for(int tick=0;tick<100;tick++)sim.Step(new PlayerCommand());
        Check(sim.Config.TrainingTargets&&sim.AISplitActions==0&&sim.Remaining>1000000&&sim.Phase==MatchPhase.Playing,"Training spawned AI or acquired a short match timer");
        foreach(var mode in new[]{GameMode.Free,GameMode.Teams})
        {
            var online=new MatchSimulation(new MatchConfig(mode,players:mode==GameMode.Teams?2:1));
            float mass=online.PlayerMass[0];bool reset=false,clear=false,add=false;
            try{online.ResetTrainingScore();}catch(InvalidOperationException){reset=true;}
            try{online.ClearTrainingFragments();}catch(InvalidOperationException){clear=true;}
            try{online.AddTrainingBall();}catch(InvalidOperationException){add=true;}
            Check(reset&&clear&&add&&online.PlayerMass[0]==mass,"Training controls accepted a competitive world");
        }
        var targetWorld=new MatchSimulation(new MatchConfig(GameMode.Practice,players:6,foodCount:0,minimumViruses:0,duration:float.MaxValue,playerStartMass:1500,uniformStartMass:true,trainingTargets:true));
        Array.Clear(targetWorld.Pellets);Array.Clear(targetWorld.VirusActive);
        Check(targetWorld.Bodies.Count(b=>b.Active)==1,"Targets spawned before a click");
        for(int i=0;i<3;i++)Check(targetWorld.AddTrainingBall(),"Cannot add training target");
        var targetSlots=Enumerable.Range(16,targetWorld.Bodies.Length-16).Where(i=>targetWorld.Bodies[i].Active).ToArray();
        Check(targetSlots.Length==3&&targetSlots.All(i=>targetWorld.Bodies[i].Mass==600),"Target score/count wrong");
        var positions=targetSlots.Select(i=>targetWorld.Bodies[i].Position).ToArray();
        for(int i=0;i<60;i++)targetWorld.Step(new PlayerCommand());
        Check(targetSlots.Select((slot,i)=>targetWorld.Bodies[slot].Active&&targetWorld.Bodies[slot].Mass==600&&targetWorld.Bodies[slot].Position.X==positions[i].X&&targetWorld.Bodies[slot].Position.Y==positions[i].Y).All(v=>v),"Targets moved, merged, decayed or ran AI");
        targetWorld.ResetTrainingScore();targetWorld.ClearTrainingFragments();
        Check(targetSlots.All(i=>targetWorld.Bodies[i].Active&&targetWorld.Bodies[i].Mass==600),"Local training controls modified targets");
        int eaten=targetSlots[0];targetWorld.Bodies[0].Position=targetWorld.Bodies[0].Previous=targetWorld.Bodies[eaten].Position;
        targetWorld.Step(new PlayerCommand());
        Check(!targetWorld.Bodies[eaten].Active&&Math.Abs(targetWorld.PlayerMass[0]-2100)<.01,"Target cannot be eaten for exactly 600 points");
        for(int i=0;i<100;i++)targetWorld.Step(new PlayerCommand());
        Check(!targetWorld.Bodies[eaten].Active,"Eaten target automatically respawned");
        Check(targetWorld.AddTrainingBall(),"Eaten target slot cannot be reused");
        var smallWorld=new MatchSimulation(TrainingCampRules.CreateConfiguration());Array.Clear(smallWorld.Pellets);Array.Clear(smallWorld.VirusActive);smallWorld.AddTrainingBall();
        smallWorld.Bodies[0].Mass=100;smallWorld.Bodies[0].Position=smallWorld.Bodies[16].Position;
        for(int i=0;i<60;i++)smallWorld.Step(new PlayerCommand());
        Check(!smallWorld.Bodies[0].Active&&smallWorld.Bodies[16].Active&&smallWorld.Bodies[16].Mass>690,"Larger training target cannot eat the learner");
        var equalWorld=new MatchSimulation(new MatchConfig(GameMode.Practice,players:6,foodCount:0,minimumViruses:0,duration:float.MaxValue,playerStartMass:600,uniformStartMass:true,trainingTargets:true));
        equalWorld.AddTrainingBall();equalWorld.Bodies[0].Position=equalWorld.Bodies[16].Position;
        for(int i=0;i<60;i++)equalWorld.Step(new PlayerCommand());
        Check(equalWorld.Bodies[0].Active&&equalWorld.Bodies[16].Active,"Equal-size training balls ignore normal mass gate");
        Console.WriteLine("TRAINING_TARGETS PASS repeated600 stationary no_AI no_growth no_merge reset_clear_isolated real_ingestion600 no_auto_respawn reuse target_eats_smaller_learner equal_mass_gate");
        Array.Clear(sim.Bodies);sim.ResetTrainingScore();Check(Fragments(sim)==1&&sim.PlayerMass[0]==1500,"Empty training world cannot recover");
        Console.WriteLine("TRAINING_CAMP_CHECKS PASS solo1500 split_feed reset_preserves_count clear_preserves_total paused_reset no_ai no_short_timer competitive_guard empty_recovery");
    }
}
