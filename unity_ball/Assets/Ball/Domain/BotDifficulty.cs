using System;

namespace Ball.Domain
{
    // Zero retains the exact policy of existing rooms/checkpoints/replays.
    public enum BotDifficulty { Legacy=0, Low=1, Medium=2, High=3 }
    public enum BotGoal { None, Forage, Wander, Pursue, Retreat, Merge, Deliver, Harvest, CoverHarvest, Escape }

    [Serializable]
    public struct BotPlan
    {
        public BotGoal Goal;
        public int Target, TargetGeneration, Partner, TurnSign;
        public V2 Destination, ProgressPosition, EscapeDirection;
        public float Until, ProgressAt, EscapeUntil, NextCooperateAt;
    }

    [Serializable]
    public struct BotTeamPlan
    {
        public int Leader, Focus, FocusGeneration, Harvester, Virus, VirusGeneration;
        public float LeaderUntil, HarvestUntil, NextHarvestAt;
    }
}
