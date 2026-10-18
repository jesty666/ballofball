using System;

namespace Ball.Domain
{
    public sealed partial class MatchSimulation
    {
        // An encounter is local to the bot, not a map-wide pull toward every
        // connected player. Team IDs come from the authoritative roster.
        private const float HumanSupportEncounterGap = 24;
        private const float HumanSupportActionGap = 5;
        public const float HumanSupportReturnMass = 180;

        private int NearestHumanTeammate(int owner, int largest, float maximumGap)
        {
            Body main=Bodies[largest]; int nearestId=-1; float nearest=float.MaxValue;
            for(int id=0;id<Bodies.Length;id++)
            {
                Body other=Bodies[id];
                if(!other.Active||other.Owner==owner||!humanControlled[other.Owner]||
                    Config.ExternalTeamId(owner)<=0||Config.ExternalTeamId(other.Owner)!=Config.ExternalTeamId(owner)) continue;
                if(Config.AIDifficulty!=BotDifficulty.Legacy&&botMainBodies[other.Owner]!=id)continue;
                float gap=Math.Max(0,(other.Position-main.Position).Length-other.Radius-main.Radius);
                if(gap<=maximumGap&&gap<nearest) {nearest=gap;nearestId=id;}
            }
            return nearestId;
        }

        private bool SupportNearbyHuman(int owner, int largest)
        {
            if (Config.Mode != GameMode.Teams || Config.ExternalTeamId(owner) <= 0) return false;
            Body main = Bodies[largest];
            if(Config.HumanSupportGrowthCycle)
            {
                if(aiSupportPhases[owner]==BotSupportPhase.Deliver&&main.Mass<=32)
                    aiSupportPhases[owner]=BotSupportPhase.Grow;
                // Use the largest cell, rather than aggregate mass: sixteen
                // exhausted little cells must first grow/merge before returning.
                if(aiSupportPhases[owner]==BotSupportPhase.Grow)
                {
                    if(main.Mass<HumanSupportReturnMass) return false;
                    aiSupportPhases[owner]=BotSupportPhase.Deliver;
                }
            }
            int receiverId = -1;
            float nearest = float.MaxValue;
            int pinned=botPlans!=null&&botPlans[owner].Goal==BotGoal.Deliver?botPlans[owner].Partner:-1;
            bool keepRecipient=pinned>=0&&pinned<Config.Players&&humanControlled[pinned]&&Allied(owner,pinned)&&botMainBodies[pinned]>=0;
            for (int id = 0; id < Bodies.Length; id++)
            {
                Body candidate = Bodies[id];
                if (!candidate.Active || candidate.Owner == owner || !humanControlled[candidate.Owner] ||
                    Config.ExternalTeamId(candidate.Owner) != Config.ExternalTeamId(owner)) continue;
                if(Config.AIDifficulty!=BotDifficulty.Legacy&&(botMainBodies[candidate.Owner]!=id||(keepRecipient&&candidate.Owner!=pinned)))continue;
                float gap = Math.Max(0, (candidate.Position - main.Position).Length - candidate.Radius - main.Radius);
                bool returning=Config.HumanSupportGrowthCycle&&aiSupportPhases[owner]==BotSupportPhase.Deliver;
                if ((!returning&&gap > HumanSupportEncounterGap) || gap >= nearest) continue;
                receiverId = id; nearest = gap;
            }
            if (receiverId < 0) return false;
            if(Config.HumanSupportGrowthCycle)
            {
                if(main.Mass<=32) {aiSupportPhases[owner]=BotSupportPhase.Grow;return false;}
                aiSupportPhases[owner]=BotSupportPhase.Deliver;
            }

            Body receiver = Bodies[receiverId];
            V2 target = Clamp(receiver.Position + receiver.Velocity * .1f, receiver.Radius * .5f);
            V2 outward = (main.Position - target).Normalized;
            if (outward.LengthSquared < .001f) outward = new V2(1, 0);
            // Stay outside the receiver while ejecting, especially when a
            // large donor would otherwise swallow the human's small children.
            // Once all our cells are edible, move the group into the human.
            bool edible = fragmentCounts[owner] > 1 && SpawnProtectionRemaining(owner) <= 0 &&
                SpawnProtectionRemaining(receiver.Owner) <= 0;
            for (int id = owner * 16; id < (owner + 1) * 16 && edible; id++)
                if (Bodies[id].Active && receiver.Mass <= Bodies[id].Mass * 1.35f) edible = false;
            V2 station = edible ? target : target + outward * (main.Radius + receiver.Radius + 1);
            if(Config.AIDifficulty!=BotDifficulty.Legacy)station=Clamp(station,main.Radius+.5f);
            directions[owner] = SupportSteering(owner,main,station);
            aiIntents[owner] = BotIntent.Support;
            if (nearest > HumanSupportActionGap || Elapsed < aiActionAt[owner]) return true;

            // Aim all action axes at the recipient rather than firing a set
            // of parallel spores from separated cells. Restore staging input
            // after the action so feeding does not push the donor forward.
            directions[owner] = SupportDirection(owner, target);
            UpdateMovementTargets();
            if (CanDonateSplit(owner, receiverId, target))
            {
                int count = ActiveFragmentCount(owner);
                Split(owner, directions[owner], .5f);
                if (ActiveFragmentCount(owner) > count)
                {
                    AISplitActions++;
                    aiActionAt[owner] = Elapsed + .12f;
                }
            }
            else if (CanDonateFeed(owner, target))
            {
                int version = FoodVersion;
                Feed(owner, directions[owner], true);
                if (FoodVersion != version)
                {
                    AISupportFeeds++;
                    aiActionAt[owner] = Elapsed + .12f;
                }
            }
            directions[owner] = SupportSteering(owner,main,station);
            return true;
        }

        private V2 SupportDirection(int owner, V2 target)
        {
            V2 center = CalculateMovementTarget(owner, new V2());
            float reach = CalculateMovementTarget(owner, new V2(1, 0)).X - center.X;
            V2 input = (target - center) / Math.Max(.01f, reach);
            return input.LengthSquared > 1 ? input.Normalized : input;
        }

        private bool CanDonateSplit(int owner, int receiverId, V2 target)
        {
            if (FreeSlot(owner) < 0 || SpawnProtectionRemaining(owner) > 0 ||
                SpawnProtectionRemaining(Bodies[receiverId].Owner) > 0) return false;
            bool eligible = false;
            for (int id = owner * 16; id < (owner + 1) * 16; id++)
            {
                Body donor = Bodies[id];
                if (!donor.Active || donor.Mass <= 36 || !HasActionMotion(donor)) continue;
                float mass = donor.Mass * .5f;
                if (Bodies[receiverId].Mass <= mass * 1.35f ||
                    !SafeCorridor(owner, donor.Position, target, mass, IngestionRules.Radius(mass), -1)) return false;
                eligible = true;
            }
            return eligible;
        }

        private bool CanDonateFeed(int owner, V2 target)
        {
            if (Elapsed < feedAt[owner] || FreePelletSlot() < 0) return false;
            bool eligible = false;
            for (int id = owner * 16; id < (owner + 1) * 16; id++)
            {
                Body donor = Bodies[id];
                if (!donor.Active || donor.Mass <= 32 || !HasActionMotion(donor)) continue;
                V2 axis = FeedAxis(id, directions[owner], true);
                V2 birth = donor.Position + axis * IngestionRules.Radius(donor.Mass - 14);
                // A global Feed command emits from every eligible fragment;
                // reject the whole pulse if any path would feed an opponent.
                if (!SafeCorridor(owner, birth, target, 14, IngestionRules.Radius(14), -1)) return false;
                eligible = true;
            }
            return eligible;
        }
    }
}
