using System;

namespace Ball.Domain
{
    public sealed partial class MatchSimulation
    {
        private void ValidateDifficultyCheckpoint(MatchSimulationCheckpoint c)
        {
            if((c.AIDifficulty??0)!=(int)Config.AIDifficulty)throw new ArgumentException("Checkpoint AI difficulty differs from configuration");
            if(Config.AIDifficulty==BotDifficulty.Legacy)
            {
                if(c.BotPlans!=null||c.BotTeamPlans!=null||c.AIFoodGoals!=0||c.AIRecoveries!=0||c.AIHarvests!=0||c.AITeamTransfers!=0)
                    throw new ArgumentException("Legacy AI checkpoint contains new policy state");
                return;
            }
            CheckLength(c.BotPlans,Config.Players,"BotPlans");CheckLength(c.BotTeamPlans,Config.TeamCount*2,"BotTeamPlans");
            double latest=c.Tick*(double)MatchConfig.Step+30.2;
            int targetLimit=Math.Max(Bodies.Length,Math.Max(c.Pellets.Length,c.Viruses.Length));
            foreach(var plan in c.BotPlans)
            {
                if(plan.Goal<BotGoal.None||plan.Goal>BotGoal.Escape||plan.Target< -1||plan.Target>=targetLimit||
                    plan.TargetGeneration<0||plan.TargetGeneration>Math.Max(c.Generation,c.WorldEntityGeneration)||
                    plan.Partner< -1||plan.Partner>=Config.Players||(plan.TurnSign!= -1&&plan.TurnSign!=1)||
                    !BotVector(plan.Destination,true)||!BotVector(plan.ProgressPosition,true)||!BotVector(plan.EscapeDirection,false)||
                    !BotTime(plan.Until,latest)||!BotTime(plan.ProgressAt,latest)||!BotTime(plan.EscapeUntil,latest)||!BotTime(plan.NextCooperateAt,latest)||
                    (plan.Goal==BotGoal.Pursue&&(plan.Target<0||plan.Target>=Bodies.Length||plan.TargetGeneration==0))||
                    (plan.Goal==BotGoal.Harvest&&(plan.Target<0||plan.Target>=c.Viruses.Length||plan.TargetGeneration==0)))
                    throw new ArgumentException("Invalid persistent AI plan");
            }
            for(int pair=0;pair<c.BotTeamPlans.Length;pair++)
            {
                var plan=c.BotTeamPlans[pair];
                if(plan.Leader< -1||plan.Leader>=Config.Players||plan.Harvester< -1||plan.Harvester>=Config.Players||
                    (plan.Leader>=0&&DifficultyPair(plan.Leader)!=pair)||(plan.Harvester>=0&&DifficultyPair(plan.Harvester)!=pair)||
                    plan.Focus< -1||plan.Focus>=Bodies.Length||plan.FocusGeneration<0||plan.FocusGeneration>c.Generation||
                    plan.Virus< -1||plan.Virus>=c.Viruses.Length||plan.VirusGeneration<0||plan.VirusGeneration>c.WorldEntityGeneration||
                    !BotTime(plan.LeaderUntil,latest)||!BotTime(plan.HarvestUntil,latest)||!BotTime(plan.NextHarvestAt,latest))
                    throw new ArgumentException("Invalid persistent AI pair tactic");
            }
            long maximum=(long)c.Tick*Config.Players;
            if(c.AIFoodGoals<0||c.AIRecoveries<0||c.AIHarvests<0||c.AITeamTransfers<0||
                c.AIFoodGoals>maximum||c.AIRecoveries>maximum||c.AIHarvests>maximum||c.AITeamTransfers>maximum)
                throw new ArgumentException("Invalid AI evaluation counters");
        }
        private bool BotVector(V2 value,bool position)
        {
            if(float.IsNaN(value.X)||float.IsNaN(value.Y)||float.IsInfinity(value.X)||float.IsInfinity(value.Y))return false;
            return position?value.X>=0&&value.Y>=0&&value.X<=Config.WorldSize&&value.Y<=Config.WorldSize:
                Math.Abs(value.X)<=1.001f&&Math.Abs(value.Y)<=1.001f;
        }
        private static bool BotTime(float value,double latest)
        {return !float.IsNaN(value)&&!float.IsInfinity(value)&&value>=0&&value<=latest;}
    }
}
