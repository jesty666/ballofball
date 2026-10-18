using Ball.Domain;

internal static class TrainingCampChecks
{
    private static void Check(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
    private static int Fragments(MatchSimulation sim)=>sim.Bodies.Count(b=>b.Active);
    public static void Run()
    {
        var sim=new MatchSimulation(TrainingCampRules.CreateConfiguration());
        Check(sim.Config.Mode==GameMode.Practice&&sim.Config.Players==1&&sim.IsHumanControlled(0)&&sim.PlayerMass[0]==1500,"Training is not solo practice with 1500 points");
        sim.Bodies[0].Velocity=sim.Bodies[0].LastVelocity=new V2(1,0);
        sim.Step(new PlayerCommand{Direction=new V2(1,0),Split=true});
        Check(Fragments(sim)==2,"Training cannot split normally");
        sim.Step(new[]{new PlayerCommand{Direction=new V2(1,0),Feed=true}},new[]{new SimulationActionSource(1,0,1,1)});
        Check(sim.CaptureActionTrace(0).BirthCount>0,"Training cannot feed normally");
        sim.ResetTrainingScore();Check(Fragments(sim)==2&&Math.Abs(sim.PlayerMass[0]-1500)<.01f,"Reset did not preserve count and restore total1500");
        Check(sim.Bodies.Where(b=>b.Active).All(b=>b.Mass==750),"Reset score is not distributed across current cells");
        sim.Bodies[1].Mass=250;sim.ClearTrainingFragments();
        Check(Fragments(sim)==1&&sim.PlayerMass[0]==1000,"Clear did not collect fragments while preserving total");
        sim.SetPaused(true);sim.ResetTrainingScore();Check(sim.PlayerMass[0]==1500&&sim.Phase==MatchPhase.Paused,"Paused reset failed");sim.SetPaused(false);
        for(int tick=0;tick<100;tick++)sim.Step(new PlayerCommand());
        Check(sim.Config.Players==1&&sim.AISplitActions==0&&sim.Remaining>1000000&&sim.Phase==MatchPhase.Playing,"Training spawned AI or acquired a short match timer");
        foreach(var mode in new[]{GameMode.Free,GameMode.Teams})
        {
            var online=new MatchSimulation(new MatchConfig(mode,players:mode==GameMode.Teams?2:1));
            float mass=online.PlayerMass[0];bool reset=false,clear=false;
            try{online.ResetTrainingScore();}catch(InvalidOperationException){reset=true;}
            try{online.ClearTrainingFragments();}catch(InvalidOperationException){clear=true;}
            Check(reset&&clear&&online.PlayerMass[0]==mass,"Training controls accepted a competitive world");
        }
        Array.Clear(sim.Bodies);sim.ResetTrainingScore();Check(Fragments(sim)==1&&sim.PlayerMass[0]==1500,"Empty training world cannot recover");
        Console.WriteLine("TRAINING_CAMP_CHECKS PASS solo1500 split_feed reset_preserves_count clear_preserves_total paused_reset no_ai no_short_timer competitive_guard empty_recovery");
    }
}
