using System;

namespace Ball.Domain
{
    public sealed partial class MatchSimulation
    {
        // Authority-only seat replacement, performed between simulation steps.
        // A newly admitted person starts a new life rather than inheriting the
        // evicted AI's mass, fragment topology, cooldown or match statistics.
        public void ReplaceAiParticipant(int owner)
        {
            if (owner < 0 || owner >= Config.Players) throw new ArgumentOutOfRangeException("owner");
            if (Phase != MatchPhase.Playing || humanControlled[owner])
                throw new InvalidOperationException("Only an AI seat in a playing match can be replaced");
            int start = owner * MatchConfig.MaxFragments;
            for (int slot = start; slot < start + MatchConfig.MaxFragments; slot++) Bodies[slot].Active = false;
            feedAt[owner] = 0; aiActionAt[owner] = 0;
            playerBodyIngestions[owner] = playerEliminations[owner] = playerAliveTicks[owner] = enemyBodyIngestions[owner] = 0;
            SetHumanControlled(owner, true);
            SpawnPlayer(owner);
            UpdateMass();
            movementTargets[owner] = centers[owner];
        }
    }
}
