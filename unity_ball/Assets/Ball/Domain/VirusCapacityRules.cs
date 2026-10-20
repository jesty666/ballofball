using System;

namespace Ball.Domain
{
    public static class VirusCapacityRules
    {
        public static int GetCapacityLimit(VirusCapacityPolicy policy)
        {
            if(policy==VirusCapacityPolicy.Legacy64)return MatchSimulation.LegacyVirusCapacity;
            if(policy==VirusCapacityPolicy.ExpandBlocks64V1)return MatchSimulation.MaxNetworkVirusSlots;
            throw new ArgumentOutOfRangeException(nameof(policy));
        }
        public static bool IsValidCapacity(VirusCapacityPolicy policy,int capacity)
        {
            if(policy==VirusCapacityPolicy.Legacy64)return capacity==MatchSimulation.LegacyVirusCapacity;
            return policy==VirusCapacityPolicy.ExpandBlocks64V1&&capacity>=MatchSimulation.LegacyVirusCapacity&&
                capacity<=MatchSimulation.MaxNetworkVirusSlots&&
                (capacity%MatchSimulation.VirusCapacityBlockSize==0||capacity==MatchSimulation.MaxNetworkVirusSlots);
        }
        public static int ValidateCheckpoint(MatchSimulationCheckpoint checkpoint)
        {
            if(checkpoint==null)throw new ArgumentNullException(nameof(checkpoint));
            if(checkpoint.WorldEntityGeneration<0)
                throw new ArgumentException("Invalid checkpoint world generation",nameof(checkpoint));
            var policy=(VirusCapacityPolicy)(checkpoint.VirusCapacityPolicy??0);
            if(checkpoint.Viruses==null||!IsValidCapacity(policy,checkpoint.Viruses.Length))
                throw new ArgumentException("Invalid checkpoint virus capacity policy or length",nameof(checkpoint));
            int count=checkpoint.Viruses.Length;
            if(checkpoint.VirusPrevious==null||checkpoint.VirusPrevious.Length!=count||
                checkpoint.VirusVelocity==null||checkpoint.VirusVelocity.Length!=count||
                checkpoint.VirusMass==null||checkpoint.VirusMass.Length!=count||
                checkpoint.VirusActive==null||checkpoint.VirusActive.Length!=count||
                checkpoint.VirusGenerations==null||checkpoint.VirusGenerations.Length!=count)
                throw new ArgumentException("Checkpoint virus arrays have different lengths",nameof(checkpoint));
            for(int slot=0;slot<count;slot++)
            {
                float mass=checkpoint.VirusMass[slot];
                int life=checkpoint.VirusGenerations[slot];
                if(!Finite(checkpoint.Viruses[slot])||!Finite(checkpoint.VirusPrevious[slot])||!Finite(checkpoint.VirusVelocity[slot])||
                    float.IsNaN(mass)||float.IsInfinity(mass)||mass<0||mass>30000||
                    life<0||life>checkpoint.WorldEntityGeneration||
                    (checkpoint.VirusActive[slot]&&(mass<=0||life==0)))
                    throw new ArgumentException("Invalid checkpoint virus value or life",nameof(checkpoint));
                if(!checkpoint.VirusActive[slot])continue;
                for(int prior=0;prior<slot;prior++)
                    if(checkpoint.VirusActive[prior]&&checkpoint.VirusGenerations[prior]==life)
                        throw new ArgumentException("Duplicate checkpoint virus life",nameof(checkpoint));
            }
            return count;
        }
        private static bool Finite(V2 value)
        {return !float.IsNaN(value.X)&&!float.IsInfinity(value.X)&&!float.IsNaN(value.Y)&&!float.IsInfinity(value.Y);}
    }
}
