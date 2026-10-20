using System;

namespace Ball.Domain
{
    public static class TrainingCampRules
    {
        public const float StartingScore=1500;
        public const float TargetScore=600;
        public static MatchConfig CreateConfiguration(VirusCapacityPolicy virusCapacity=VirusCapacityPolicy.Legacy64)
        {return new MatchConfig(GameMode.Practice,players:6,duration:float.MaxValue,playerStartMass:StartingScore,uniformStartMass:true,trainingTargets:true,
            interactions:InteractionSchedule.MainPerBallV1,decay:DecayPolicy.SporeFloor30,virusCapacity:virusCapacity);}
    }

    public sealed partial class MatchSimulation
    {
        private void RequireSoloPractice()
        {
            if(Config.Mode!=GameMode.Practice||(!Config.TrainingTargets&&Config.Players!=1)||!humanControlled[0]||Phase==MatchPhase.Finished)
                throw new InvalidOperationException("Training controls require an active solo local practice world");
        }
        // Target slots are rendered and ingested as real different-owner
        // bodies. They have no AI, movement, automatic respawn or growth.
        private bool IsTrainingTarget(int owner)=>Config.TrainingTargets&&owner>0;
        public bool AddTrainingBall()
        {
            RequireSoloPractice();
            if(!Config.TrainingTargets)throw new InvalidOperationException("Training target slots unavailable");
            int slot=-1,anchor=-1;
            for(int i=MatchConfig.MaxFragments;i<Bodies.Length;i++)if(!Bodies[i].Active){slot=i;break;}
            for(int i=0;i<MatchConfig.MaxFragments;i++)if(Bodies[i].Active&&(anchor<0||Bodies[i].Mass>Bodies[anchor].Mass))anchor=i;
            if(slot<0||anchor<0)return false;
            float radius=IngestionRules.Radius(TrainingCampRules.TargetScore);
            V2 position=new V2();bool found=false;
            for(int attempt=0;attempt<96&&!found;attempt++)
            {
                double angle=(attempt+Tick)*2.399963229728653;
                float distance=Bodies[anchor].Radius+radius+3+(attempt/12)*3;
                position=Clamp(Bodies[anchor].Position+new V2((float)Math.Cos(angle),(float)Math.Sin(angle))*distance,radius);
                found=true;
                for(int i=0;i<Bodies.Length;i++)if(Bodies[i].Active&&
                    (Bodies[i].Position-position).Length<Bodies[i].Radius+radius+1){found=false;break;}
            }
            if(!found)return false;
            int owner=slot/MatchConfig.MaxFragments;
            Bodies[slot]=new Body{Active=true,Owner=owner,ExternalId=-1,Mass=TrainingCampRules.TargetScore,
                Position=position,Previous=position,Generation=++generation,OrderKey=AllocateBallOrderKey()};
            UpdateMass();return true;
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
