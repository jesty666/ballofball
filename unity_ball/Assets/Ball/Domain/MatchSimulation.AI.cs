using System;

namespace Ball.Domain
{
    public enum BotIntent { Grow, Pursue, Retreat, Regroup, Support, SplitAttack }
    public enum BotSupportPhase { None, Deliver, Grow }

    public sealed partial class MatchSimulation
    {
        private SpatialGrid aiGrid;
        private int[] aiTargets, aiTargetGenerations, aiLeaders, aiTeamTargets;
        private float[] aiActionAt;
        private BotIntent[] aiIntents;
        private BotSupportPhase[] aiSupportPhases;
        private bool[] aiTeamHasHumans;
        private float aiLargestRadius;
        public int AISplitActions { get; private set; }
        public int AISupportFeeds { get; private set; }
        public BotIntent IntentForBot(int owner) { return aiIntents[owner]; }

        private void InitializeAI()
        {
            aiGrid = new SpatialGrid(Bodies.Length, Config.WorldSize, 20);
            aiTargets = new int[Bodies.Length]; aiTargetGenerations = new int[Bodies.Length];
            aiLeaders = new int[Config.TeamCount]; aiTeamTargets = new int[Config.TeamCount];
            aiActionAt = new float[Config.Players]; aiIntents = new BotIntent[Config.Players];
            aiSupportPhases = new BotSupportPhase[Config.Players];
            aiTeamHasHumans = new bool[Config.TeamCount];
            for (int i = 0; i < aiTargets.Length; i++) aiTargets[i] = -1;
            InitializeDifficultyAI();
        }

        private bool Allied(int first, int second)
        {
            return first == second || (Config.Mode == GameMode.Teams && Config.ExternalTeamId(first) > 0 &&
                TeamRules.Friendly(Config.ExternalTeamId(first), Config.ExternalTeamId(second)));
        }

        private void UpdateAI()
        {
            // Reconstruct this derived index at its query boundary. Food may
            // have respawned after last tick's collision index was built, and
            // human commands may have emitted new feeds in this very tick.
            // Checkpoint restore rebuilds it too: both paths must query the
            // same active positions, not stale buckets from the prior frame.
            RebuildFoodGrid();
            // Snapshot perception before actions. Planning is staggered over five
            // ticks; every bot still refreshes at 5 Hz without a single heavy frame.
            UpdateMass(); aiGrid.Clear(); aiLargestRadius = 0;
            for (int i = 0; i < Bodies.Length; i++) if (Bodies[i].Active)
            {
                aiGrid.Insert(i, Bodies[i].Position);
                aiLargestRadius = Math.Max(aiLargestRadius, Bodies[i].Radius);
            }
            if(Config.AIDifficulty!=BotDifficulty.Legacy) {UpdateDifficultyAI();return;}
            for (int team = 0; team < aiLeaders.Length; team++) { aiLeaders[team] = -1; aiTeamTargets[team] = -1; }
            if (Config.Mode == GameMode.Teams)
            {
                Array.Clear(aiTeamHasHumans,0,aiTeamHasHumans.Length);
                for(int owner=0;owner<Config.Players;owner++)
                    if(humanControlled[owner]&&Config.ExternalTeamId(owner)>0)aiTeamHasHumans[Team(owner)]=true;
                for (int i = 0; i < Bodies.Length; i++) if (Bodies[i].Active && Config.ExternalTeamId(Bodies[i].Owner) > 0)
                {
                    int team = Team(Bodies[i].Owner), leader = aiLeaders[team];
                    // Pure bot teams farm and fight independently. Do not run
                    // the old leader-pooling/feeding policy without a human.
                    if(Config.IndependentBotTeams&&!aiTeamHasHumans[team])continue;
                    if (leader < 0 || Bodies[i].Mass > Bodies[leader].Mass) aiLeaders[team] = i;
                }
                for (int team = 0; team < aiLeaders.Length; team++) if (aiLeaders[team] >= 0)
                {
                    V2 danger; aiTeamTargets[team] = Perceive(aiLeaders[team], out danger);
                    if(aiTeamTargets[team]<0) aiTeamTargets[team]=TeamFocus(aiLeaders[team]);
                }
            }
            for (int owner = 0; owner < Config.Players; owner++)
                if (!humanControlled[owner] && (Tick == 1 || owner % 5 == Tick % 5)) PlanBot(owner);
        }

        private int Perceive(int id, out V2 danger)
        {
            Body self = Bodies[id]; danger = new V2(); int best = -1; float bestScore = 0;
            float sight = Math.Max(55, self.Radius + aiLargestRadius + 30);
            bool relaxedFreeAI=Config.Mode==GameMode.Free;
            bool freePursuit=relaxedFreeAI&&FreeBotPursuitWindow(self.Owner)&&SpawnProtectionRemaining(self.Owner)<=0;
            if(relaxedFreeAI)sight=Math.Max(48,sight*.82f);
            int x0 = aiGrid.Cell(self.Position.X - sight), x1 = aiGrid.Cell(self.Position.X + sight);
            int y0 = aiGrid.Cell(self.Position.Y - sight), y1 = aiGrid.Cell(self.Position.Y + sight);
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            for (int j = aiGrid.First(x, y); j >= 0; j = aiGrid.Next(j))
            {
                Body other = Bodies[j]; if (!other.Active || Allied(self.Owner, other.Owner)) continue;
                V2 delta = other.Position + other.Velocity * .35f - self.Position;
                float distance = delta.Length;
                if (distance > sight) continue;
                float gap = Math.Max(0, distance - self.Radius - other.Radius);
                float eatMargin=relaxedFreeAI ? 1.4f : 1.3f;
                bool canEat = other.Mass > self.Mass * eatMargin;
                bool splitThreat = other.Mass * .5f > self.Mass * eatMargin && fragmentCounts[other.Owner] < 16;
                float dangerRange = (splitThreat ? 26 : 12)*(relaxedFreeAI ? .84f : 1f);
                if (canEat && gap < dangerRange)
                {
                    V2 away = delta.LengthSquared > .0001f ? delta * -1f / Math.Max(.01f, distance) : new V2(1, 0);
                    danger += away * (1 + (dangerRange - gap) / dangerRange * 3);
                }
                // Only a few rotating free bots may pursue a nearby human,
                // for a bounded clock window. Everyone else keeps clearance.
                bool retained=j==aiTargets[id]&&other.Generation==aiTargetGenerations[id];
                bool freePrey=freePursuit&&humanControlled[other.Owner]&&self.Mass>other.Mass*1.55f&&
                    SpawnProtectionRemaining(other.Owner)<=0&&
                    Math.Max(0,(other.Position-self.Position).Length-self.Radius-other.Radius)<(retained?20:12);
                if (relaxedFreeAI && humanControlled[other.Owner] && self.Mass > other.Mass * 1.55f && gap < 14 && !freePrey)
                {
                    V2 away = delta.LengthSquared > .0001f ? delta * -1f / Math.Max(.01f, distance) : new V2(1, 0);
                    danger += away * (1 + (14 - gap) / 14 * 1.5f);
                }
                if (self.Mass <= other.Mass * (relaxedFreeAI ? 1.55f : 1.3f)) continue;
                if (relaxedFreeAI && !freePrey) continue;
                // Smaller prey outrun big balls. Value nearby intercepts, not an
                // endless straight chase of a faster target far across the map.
                float score = other.Mass / (8 + gap * gap);
                if (j == aiTargets[id] && other.Generation == aiTargetGenerations[id]) score *= relaxedFreeAI ? 1.14f : 1.3f;
                if (Config.Mode == GameMode.Teams && j == aiTeamTargets[Team(self.Owner)]) score *= 1.2f;
                if (score > bestScore) { bestScore = score; best = j; }
            }
            return best;
        }

        private int TeamFocus(int leader)
        {
            Body main=Bodies[leader]; float reserve=main.Mass; int best=-1; float score=float.MaxValue;
            for(int owner=0;owner<Config.Players;owner++) if(owner!=main.Owner&&Allied(main.Owner,owner)&&
                (centers[owner]-main.Position).LengthSquared<1600)
                reserve+=Math.Max(0,PlayerMass[owner]-150)*.35f;
            int x0=aiGrid.Cell(main.Position.X-40),x1=aiGrid.Cell(main.Position.X+40);
            int y0=aiGrid.Cell(main.Position.Y-40),y1=aiGrid.Cell(main.Position.Y+40);
            for(int y=y0;y<=y1;y++) for(int x=x0;x<=x1;x++)
            for(int j=aiGrid.First(x,y);j>=0;j=aiGrid.Next(j))
            {
                Body enemy=Bodies[j]; if(!enemy.Active||Allied(main.Owner,enemy.Owner)||reserve<=enemy.Mass*1.45f) continue;
                float distance=(enemy.Position-main.Position).LengthSquared;
                if(distance<1600&&distance<score) { score=distance; best=j; }
            }
            return best;
        }

        private void PlanBot(int owner)
        {
            int start = owner * 16, largest = -1, attackTarget = -1;
            V2 groupDanger = new V2(), strongestDanger = new V2();
            float dangerStrength = 0;
            bool regroup = fragmentCounts[owner] >= 6;
            BotIntent intent = BotIntent.Grow;
            int leader = Config.Mode == GameMode.Teams ? aiLeaders[Team(owner)] : -1;
            // Every fragment contributes perception, but one owner chooses one
            // command. A small threatened child must not lose to a big feeder.
            for (int id = start; id < start + 16; id++)
            {
                if (!Bodies[id].Active) { aiTargets[id] = -1; continue; }
                Body b = Bodies[id]; V2 danger; int target = Perceive(id, out danger);
                aiTargets[id] = target;
                if (target >= 0) aiTargetGenerations[id] = Bodies[target].Generation;
                groupDanger += danger;
                if (danger.LengthSquared > dangerStrength)
                {
                    dangerStrength = danger.LengthSquared; strongestDanger = danger;
                }
                if (b.MergeAt <= Elapsed + 1) regroup = true;
                if (largest < 0 || b.Mass > Bodies[largest].Mass) { largest = id; attackTarget = target; }
            }
            if (largest < 0) { directions[owner] = new V2(); aiIntents[owner] = BotIntent.Grow; return; }
            Body main = Bodies[largest];
            V2 offerHeading;
            if(TryFreeBotOffer(owner,largest,out offerHeading))
            {
                directions[owner]=AvoidHazards(main,offerHeading);
                aiIntents[owner]=BotIntent.Pursue;
                return;
            }
            // This product policy precedes pursuit, pooling with an AI leader
            // and ordinary regrouping. Human owners still use their inputs.
            if (Config.HumanTeammateSupport && SupportNearbyHuman(owner, largest)) return;
            bool growingForHuman=Config.HumanSupportGrowthCycle&&aiSupportPhases[owner]==BotSupportPhase.Grow;
            int farmingReceiver=growingForHuman?NearestHumanTeammate(owner,largest,float.MaxValue):-1;
            bool farmingEscape=farmingReceiver>=0&&(main.Position-Bodies[farmingReceiver].Position).Length<
                main.Radius+Bodies[farmingReceiver].Radius+10;
            // Farming bots retain threat avoidance and prey pursuit, but must
            // not be pulled back by ordinary leader pooling/regrouping.
            if(growingForHuman) leader=-1;
            bool threatened = dangerStrength > .001f;
            V2 desired;
            if (threatened)
            {
                desired = (groupDanger.LengthSquared > .001f ? groupDanger : strongestDanger).Normalized;
                intent = BotIntent.Retreat;
                if (leader >= 0 && Bodies[leader].Owner != owner)
                {
                    V2 refuge = (Bodies[leader].Position - centers[owner]).Normalized;
                    if (Dot(refuge, desired) > 0) desired = (desired * 2 + refuge).Normalized;
                }
            }
            else if (fragmentCounts[owner] > 1 && regroup && !farmingEscape)
            {
                desired = new V2(); intent = BotIntent.Regroup;
            }
            else if (Config.Mode == GameMode.Free && attackTarget >= 0)
            {
                // Free bots deliberately turn late and use a weaker pursuit
                // vector so beginners can read and intercept their path.
                desired=(Bodies[attackTarget].Position+Bodies[attackTarget].Velocity*.05f-main.Position).Normalized*.38f;
                intent=BotIntent.Pursue;
            }
            else if (Config.Mode != GameMode.Free && attackTarget >= 0 &&
                (Bodies[attackTarget].Position - main.Position).Length < 28 + main.Radius)
            {
                desired = (Bodies[attackTarget].Position + Bodies[attackTarget].Velocity * (Config.Mode==GameMode.Free ? .22f : .5f) - main.Position).Normalized;
                intent = BotIntent.Pursue;
            }
            else
            {
                desired = Config.Mode==GameMode.Free ? FreeBotWander(owner,main) : FoodDirection(largest,farmingReceiver);
                int sharedFocus=Config.Mode==GameMode.Teams?aiTeamTargets[Team(owner)]:-1;
                if(leader==largest&&sharedFocus>=0&&Bodies[sharedFocus].Mass*1.3f>=main.Mass)
                {
                    Body enemy=Bodies[sharedFocus];
                    V2 away=(main.Position-enemy.Position).Normalized;
                    V2 staging=enemy.Position+away*(enemy.Radius+main.Radius+15);
                    V2 delta=staging-main.Position;
                    desired=delta.Length>2?delta.Normalized:new V2();
                    intent=BotIntent.Support;
                }
                if (leader >= 0 && Bodies[leader].Owner != owner)
                {
                    Body lead = Bodies[leader]; V2 toLeader = lead.Position - main.Position;
                    int focus = aiTeamTargets[Team(owner)];
                    if (focus >= 0 && lead.Mass >= main.Mass * .95f && main.Mass > 150)
                    {
                        V2 back = (lead.Position - Bodies[focus].Position).Normalized;
                        V2 station = lead.Position + back * (lead.Radius + main.Radius + 3);
                        desired = (station - main.Position).Normalized;
                        intent = BotIntent.Support;
                    }
                    else if (toLeader.Length > 40 + lead.Radius)
                    { desired = toLeader.Normalized; intent = BotIntent.Regroup; }
                }
            }
            // Center only for a local merge; returning to a teammate still moves.
            V2 freeHeading=Config.Mode==GameMode.Free ? FreeBotMistake(owner,desired) : desired;
            directions[owner] = intent==BotIntent.Regroup && fragmentCounts[owner]>1 && regroup && !threatened
                ? new V2() : AvoidHazards(main, freeHeading);
            aiIntents[owner] = intent;
            if (largest < 0 || threatened || Elapsed < aiActionAt[owner]) return;
            UpdateMovementTargets();
            if (Config.Mode != GameMode.Free && attackTarget >= 0 && SafeSplit(owner, largest, attackTarget))
            {
                Split(owner, directions[owner], .5f); AISplitActions++;
                aiActionAt[owner] = Elapsed + (Config.Mode==GameMode.Free ? 5.2f : 3f); aiIntents[owner] = BotIntent.SplitAttack;
            }
            else if (leader >= 0 && Bodies[leader].Owner != owner && SafeSupport(owner, largest, leader))
            {
                V2 axis = (Bodies[leader].Position + Bodies[leader].Velocity * .2f - Bodies[largest].Position).Normalized;
                Feed(owner, axis); AISupportFeeds++; aiActionAt[owner] = Elapsed + .8f;
                aiIntents[owner] = BotIntent.Support;
            }
        }

        // Free-mode opponents occasionally fumble their steering. The phase is
        // derived from the authoritative clock and owner, so replay/checkpoint
        // behavior stays deterministic without adding serialized AI state.
        private V2 FreeBotMistake(int owner,V2 desired)
        {
            if(desired.LengthSquared<.001f)return desired;
            double phase=(Elapsed+owner*4.17+(Config.Seed&1023)*.013)%31.0;
            if(phase>=2.4)return desired;
            float angle=((owner+(int)(Elapsed/31))&1)==0?1.0f:-1.0f;
            float cosine=(float)Math.Cos(angle),sine=(float)Math.Sin(angle);
            return new V2(desired.X*cosine-desired.Y*sine,desired.X*sine+desired.Y*cosine);
        }

        private V2 FreeBotWander(int owner,Body body)
        {
            // Deterministic long arcs make free bots look alive without
            // creating a tactical target or repeatedly crossing a beginner.
            double phase=owner*2.399963+(Config.Seed&1023)*.017+Math.Floor(Elapsed/9f)*.73;
            V2 heading=new V2((float)Math.Cos(phase),(float)Math.Sin(phase));
            if(body.Position.X<18)heading+=new V2(1,0);
            if(body.Position.X>Config.WorldSize-18)heading+=new V2(-1,0);
            if(body.Position.Y<18)heading+=new V2(0,1);
            if(body.Position.Y>Config.WorldSize-18)heading+=new V2(0,-1);
            return heading.Normalized;
        }

        private bool FreeBotPursuitWindow(int owner)
        {
            // One seat rotates every 36 seconds with a short three-second
            // turn. Free mode should leave beginners readable space.
            // Clock/seed/roster derivation needs no new checkpoint fields.
            int window=(int)(Elapsed/36f),first=(int)(((uint)Config.Seed+(uint)window*17u)%(uint)Config.Players);
            float phase=Elapsed-window*36f;int role=0;
            for(int offset=0;offset<Config.Players&&role<1;offset++)
            {
                int candidate=(first+offset)%Config.Players;
                if(humanControlled[candidate])continue;
                float start=4+role*3;
                if(candidate==owner)return phase>=start&&phase<start+3;
                role++;
            }
            return false;
        }

        // One bot per short round window may deliberately approach a nearby
        // human who can eat it. This is a rare, readable blunder, not a global
        // behavior shared by every bot or a free-mode rule change.
        private bool TryFreeBotOffer(int owner,int largest,out V2 heading)
        {
            heading=new V2();
            if(Config.Mode!=GameMode.Free)return false;
            int window=(int)(Elapsed/45f),first=(int)(((uint)Config.Seed+(uint)window*17u)%((uint)Config.Players));
            int selected=-1;
            for(int offset=0;offset<Config.Players;offset++)
            {
                int candidate=(first+offset)%Config.Players;
                if(!humanControlled[candidate]&&fragmentCounts[candidate]>0){selected=candidate;break;}
            }
            if(owner!=selected||Elapsed-window*45f>=4.5f)return false;
            Body main=Bodies[largest];int target=-1;float nearest=float.MaxValue;
            for(int id=0;id<Bodies.Length;id++)
            {
                Body human=Bodies[id];
                if(!human.Active||!humanControlled[human.Owner]||human.Mass<=main.Mass*1.4f||
                    SpawnProtectionRemaining(human.Owner)>0)continue;
                float gap=Math.Max(0,(human.Position-main.Position).Length-human.Radius-main.Radius);
                float range=Math.Max(42,main.Radius+human.Radius+24);
                if(gap<=range&&gap<nearest){nearest=gap;target=id;}
            }
            if(target<0)return false;
            Body prey=Bodies[target];
            heading=(prey.Position+prey.Velocity*.18f-main.Position).Normalized;
            return heading.LengthSquared>.001f;
        }

        private V2 FoodDirection(int id,int farmingReceiver=-1)
        {
            Body b = Bodies[id]; float best = float.MaxValue; V2 target = b.Position;
            int x0 = foodGrid.Cell(b.Position.X - 20), x1 = foodGrid.Cell(b.Position.X + 20);
            int y0 = foodGrid.Cell(b.Position.Y - 20), y1 = foodGrid.Cell(b.Position.Y + 20);
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            for (int p = foodGrid.First(x, y); p >= 0; p = foodGrid.Next(p))
            {
                if (!Pellets[p].Active) continue;
                if(farmingReceiver>=0)
                {
                    Body human=Bodies[farmingReceiver];
                    float clearance=human.Radius+b.Radius+10;
                    if((Pellets[p].Position-human.Position).LengthSquared<clearance*clearance||
                        (p>=Config.FoodCount&&FeedProducerSlots[p-Config.FoodCount]==b.Owner)) continue;
                }
                V2 delta = Pellets[p].Position - b.Position;
                float score = delta.LengthSquared / Math.Max(1, Pellets[p].Mass);
                if (score < best) { best = score; target = Pellets[p].Position; }
            }
            if(farmingReceiver>=0)
            {
                Body human=Bodies[farmingReceiver]; V2 away=b.Position-human.Position;
                if(away.Length<human.Radius+b.Radius+10)
                {
                    if(away.LengthSquared<.001f) away=new V2(1,0);
                    return away.Normalized;
                }
            }
            if (best < float.MaxValue) return (target - b.Position).Normalized;
            double phase = b.Owner * 2.399963 + Math.Floor(Elapsed / 8) * .9;
            return new V2((float)Math.Cos(phase), (float)Math.Sin(phase));
        }

        private V2 AvoidHazards(Body b, V2 desired)
        {
            V2 correction = new V2(); float margin = b.Radius + 5;
            if (b.Position.X < margin) correction.X += 2;
            if (b.Position.X > Config.WorldSize - margin) correction.X -= 2;
            if (b.Position.Y < margin) correction.Y += 2;
            if (b.Position.Y > Config.WorldSize - margin) correction.Y -= 2;
            for (int v = 0; v < Viruses.Length; v++) if (VirusActive[v] && b.Mass > VirusMass[v] * 1.3f)
            {
                V2 away = b.Position - Viruses[v]; float distance = away.Length;
                float clearance = b.Radius + IngestionRules.Radius(VirusMass[v]) + 5;
                if (distance < clearance && Dot(away, desired) < 0)
                {
                    V2 normal = away.Normalized; if (normal.LengthSquared < .001f) normal = new V2(1, 0);
                    V2 tangent = new V2(-normal.Y, normal.X);
                    if (Dot(tangent, desired) < 0) tangent *= -1;
                    correction += normal * 2 + tangent;
                }
            }
            return (desired + correction).Normalized;
        }

        private bool SafeSplit(int owner, int attacker, int target)
        {
            if (fragmentCounts[owner] > 4 || FreeSlot(owner) < 0) return false;
            Body b = Bodies[attacker], prey = Bodies[target]; float childMass = b.Mass * .5f;
            if (childMass <= prey.Mass * 1.45f || b.MergeAt > Elapsed || b.Velocity.LengthSquared < .001f) return false;
            float childRadius = IngestionRules.Radius(childMass);
            V2 axis = ActionAxis(attacker), predicted = prey.Position + prey.Velocity * .3f;
            V2 offset = predicted - b.Position; float distance = offset.Length;
            // The launch decays by .9 per 20 ms integration; sum its native
            // ballistic travel, rather than assuming a fixed long split range.
            float launchTravel = (childRadius + 7) * 5 * .18f;
            float reach = childRadius + launchTravel + childRadius - prey.Radius * .3f;
            if (distance < b.Radius - prey.Radius * .3f + 1 || distance > reach * .9f || Dot(axis, offset.Normalized) < .96f) return false;
            for (int id = owner * 16; id < (owner + 1) * 16; id++) if (Bodies[id].Active && Bodies[id].Mass > 36)
            {
                Body fragment = Bodies[id]; float mass = fragment.Mass * .5f;
                float radius = IngestionRules.Radius(mass); V2 heading = ActionAxis(id);
                if (heading.LengthSquared < .001f || fragment.MergeAt > Elapsed) return false;
                V2 end = fragment.Position + heading * (radius + (radius + 7) * 5 * .18f);
                if (!SafeCorridor(owner, fragment.Position, end, mass, radius, target)) return false;
            }
            return true;
        }

        private bool SafeSupport(int owner, int id, int leader)
        {
            if (fragmentCounts[owner] != 1 || Elapsed < feedAt[owner] || FreePelletSlot() < 0) return false;
            Body donor = Bodies[id], receiver = Bodies[leader];
            if (donor.Mass < 150 || receiver.Mass < donor.Mass * .95f || aiTeamTargets[Team(owner)] < 0) return false;
            V2 predicted = receiver.Position + receiver.Velocity * .2f;
            float distance = (predicted - donor.Position).Length;
            if (distance > donor.Radius + receiver.Radius + 7 || distance < donor.Radius + receiver.Radius) return false;
            V2 birth = donor.Position + (predicted - donor.Position).Normalized * IngestionRules.Radius(donor.Mass - 14);
            return SafeCorridor(owner, birth, predicted, donor.Mass - 14, IngestionRules.Radius(14), -1);
        }

        private bool SafeCorridor(int owner, V2 from, V2 to, float mass, float radius, int ignoredPrey)
        {
            if (to.X < radius || to.Y < radius || to.X > Config.WorldSize - radius || to.Y > Config.WorldSize - radius) return false;
            for (int v = 0; v < Viruses.Length; v++) if (VirusActive[v] &&
                SegmentDistanceSquared(Viruses[v], from, to) < Square(radius + IngestionRules.Radius(VirusMass[v]) + 1)) return false;
            for (int j = 0; j < Bodies.Length; j++) if (Bodies[j].Active && j != ignoredPrey && !Allied(owner, Bodies[j].Owner))
            {
                Body enemy = Bodies[j];
                if (enemy.Mass > mass * 1.3f && SegmentDistanceSquared(enemy.Position + enemy.Velocity * .3f, from, to) < Square(enemy.Radius + radius + 9)) return false;
                if (mass > 14 && radius <= 1 && SegmentDistanceSquared(enemy.Position, from, to) < Square(enemy.Radius + 1)) return false;
            }
            return true;
        }
        private static float Dot(V2 a, V2 b) { return a.X * b.X + a.Y * b.Y; }
        private static float Square(float n) { return n * n; }
        private static float SegmentDistanceSquared(V2 point, V2 from, V2 to)
        {
            V2 segment = to - from;
            float t = segment.LengthSquared > .0001f ? Math.Max(0, Math.Min(1, Dot(point - from, segment) / segment.LengthSquared)) : 0;
            return (point - (from + segment * t)).LengthSquared;
        }
    }
}
