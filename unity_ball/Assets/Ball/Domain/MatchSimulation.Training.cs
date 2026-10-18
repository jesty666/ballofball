using System;

namespace Ball.Domain
{
    public static class TrainingCampRules
    {
        public const float StartingScore=1500;
        public static MatchConfig CreateConfiguration()
        {return new MatchConfig(GameMode.Practice,players:1,duration:float.MaxValue,playerStartMass:StartingScore,uniformStartMass:true);}
    }

    public sealed partial class MatchSimulation
    {
        private void RequireSoloPractice()
        {
            if(Config.Mode!=GameMode.Practice||Config.Players!=1||!humanControlled[0]||Phase==MatchPhase.Finished)
                throw new InvalidOperationException("Training controls require an active solo local practice world");
        }
        public void ResetTrainingScore()
        {
            RequireSoloPractice();int count=0;
            for(int i=0;i<MatchConfig.MaxFragments;i++)if(Bodies[i].Active)count++;
            if(count==0){SpawnPlayer(0);count=1;}
            float share=TrainingCampRules.StartingScore/count;
            for(int i=0;i<MatchConfig.MaxFragments;i++)if(Bodies[i].Active)Bodies[i].Mass=share;
            feedAt[0]=0;UpdateMass();UpdateMovementTargets();
        }
        public void ClearTrainingFragments()
        {
            RequireSoloPractice();int keep=-1;float total=0;
            for(int i=0;i<MatchConfig.MaxFragments;i++)if(Bodies[i].Active)
            {total+=Bodies[i].Mass;if(keep<0||Bodies[i].Mass>Bodies[keep].Mass)keep=i;}
            if(keep<0){SpawnPlayer(0);}
            else
            {
                for(int i=0;i<MatchConfig.MaxFragments;i++)if(i!=keep)Bodies[i].Active=false;
                // Keep the ordinary single-cell score limit used by ingestion.
                Bodies[keep].Mass=Math.Min(30000,total);
            }
            feedAt[0]=0;UpdateMass();UpdateMovementTargets();
        }
    }
}
