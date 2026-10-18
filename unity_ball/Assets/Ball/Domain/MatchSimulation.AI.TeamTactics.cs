using System;

namespace Ball.Domain
{
    public sealed partial class MatchSimulation
    {
        private bool DifficultyTeamHasHuman(int owner)
        {
            if(Config.ExternalTeamId(owner)<=0)return false;
            for(int other=0;other<Config.Players;other++)if(humanControlled[other]&&Allied(owner,other))return true;
            return false;
        }
        // Stable roster slots form pairs (0,1), (2,3), plus a roaming fifth.
        // Death/respawn never reorders them or switches their partners.
        private int DifficultyPair(int owner)
        {
            if(Config.ExternalTeamId(owner)<=0)return -1;
            int ordinal=0;for(int other=0;other<owner;other++)if(Team(other)==Team(owner))ordinal++;
            return ordinal<4?Team(owner)*2+ordinal/2:-1;
        }
        private int DifficultyRoverRecipient(int owner,int previous=-1)
        {
            if(previous>=0&&previous<Config.Players&&previous!=owner&&botMainBodies[previous]>=0&&Allied(owner,previous))return previous;
            int best=-1;float score=float.MaxValue;
            for(int pair=Team(owner)*2;pair<Team(owner)*2+2;pair++)
            {
                int leader=botTeamPlans[pair].Leader;if(leader<0||leader==owner||botMainBodies[leader]<0)continue;
                float value=Bodies[botMainBodies[leader]].Mass+(centers[leader]-centers[owner]).Length*.7f;
                if(value<score){score=value;best=leader;}
            }
            return best;
        }
        private void PlanTeamTactics()
        {
            for(int pair=0;pair<botTeamPlans.Length;pair++)
            {
                int team=pair/2;BotTeamPlan plan=botTeamPlans[pair];int candidate=-1;bool human=false;
                for(int owner=0;owner<Config.Players;owner++)
                {
                    int id=botMainBodies[owner];if(id<0||Team(owner)!=team||DifficultyPair(owner)!=pair||DifficultyTeamHasHuman(owner))continue;
                    bool isHuman=humanControlled[owner];
                    if(candidate<0||(isHuman&&!human)||(isHuman==human&&Bodies[id].Mass>Bodies[botMainBodies[candidate]].Mass))
                    {candidate=owner;human=isHuman;}
                }
                bool oldLive=plan.Leader>=0&&plan.Leader<Config.Players&&botMainBodies[plan.Leader]>=0&&Team(plan.Leader)==team;
                if(!oldLive||candidate>=0&&candidate!=plan.Leader&&
                    (humanControlled[candidate]&&!humanControlled[plan.Leader]||Elapsed>=plan.LeaderUntil&&
                     Bodies[botMainBodies[candidate]].Mass>Bodies[botMainBodies[plan.Leader]].Mass*1.5f))
                {plan.Leader=candidate;plan.LeaderUntil=Elapsed+3;}
                if(candidate<0){plan=new BotTeamPlan {Leader=-1,Focus=-1,Harvester=-1,Virus=-1};botTeamPlans[pair]=plan;continue;}
                if(plan.Leader<0){botTeamPlans[pair]=plan;continue;}
                int leader=botMainBodies[plan.Leader];
                int focus=FindTeamAttackFocus(leader,plan.Focus,plan.FocusGeneration);
                plan.Focus=focus;plan.FocusGeneration=focus>=0?Bodies[focus].Generation:0;
                bool harvestLive=plan.Harvester>=0&&plan.Harvester<Config.Players&&botMainBodies[plan.Harvester]>=0&&
                    Elapsed<plan.HarvestUntil&&
                    (LiveTacticVirus(plan)||fragmentCounts[plan.Harvester]>1);
                if(!harvestLive)
                {
                    if(plan.Harvester>=0)plan.NextHarvestAt=Elapsed+4;
                    plan.Harvester=-1;plan.Virus=-1;plan.VirusGeneration=0;
                    // A distant potential target is not an engagement. Requiring
                    // an empty 45-unit perception area starved harvesting in a
                    // populated match. The farmer's route still checks enemies.
                    bool engaged=focus>=0&&(Bodies[focus].Position-Bodies[leader].Position).Length<
                        Bodies[focus].Radius+Bodies[leader].Radius+16;
                    if(!engaged&&Elapsed>=plan.NextHarvestAt)ChooseTeamHarvest(leader,ref plan);
                }
                botTeamPlans[pair]=plan;
            }
        }
        private bool LiveTacticVirus(BotTeamPlan plan)
        {return plan.Virus>=0&&plan.Virus<Viruses.Length&&VirusActive[plan.Virus]&&VirusGenerations[plan.Virus]==plan.VirusGeneration;}

        private int FindTeamAttackFocus(int leader,int previous,int life)
        {
            Body main=Bodies[leader];float reserve=main.Mass;int best=-1;float bestScore=0;
            for(int owner=0;owner<Config.Players;owner++)if(owner!=main.Owner&&Allied(owner,main.Owner)&&
                (DifficultyPair(owner)==DifficultyPair(main.Owner)||DifficultyPair(owner)<0)&&botMainBodies[owner]>=0&&
                (centers[owner]-main.Position).Length<35)
                reserve+=Math.Max(0,PlayerMass[owner]-32)*.65f;
            int x0=aiGrid.Cell(main.Position.X-45),x1=aiGrid.Cell(main.Position.X+45);
            int y0=aiGrid.Cell(main.Position.Y-45),y1=aiGrid.Cell(main.Position.Y+45);
            for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)
            for(int id=aiGrid.First(x,y);id>=0;id=aiGrid.Next(id))
            {
                Body enemy=Bodies[id];if(!enemy.Active||Allied(main.Owner,enemy.Owner)||reserve<=enemy.Mass*1.45f||
                    SpawnProtectionRemaining(enemy.Owner)>0)continue;
                float distance=(enemy.Position-main.Position).LengthSquared;if(distance>45*45)continue;
                float score=enemy.Mass/(25+distance);
                if(id==previous&&enemy.Generation==life)score*=1.6f;
                if(score>bestScore){bestScore=score;best=id;}
            }
            return best;
        }
        private void ChooseTeamHarvest(int leader,ref BotTeamPlan plan)
        {
            Body receiver=Bodies[leader];float best=float.MaxValue;
            for(int owner=0;owner<Config.Players;owner++)
            {
                int id=botMainBodies[owner];
                if(owner==receiver.Owner||humanControlled[owner]||id<0||!Allied(owner,receiver.Owner)||DifficultyPair(owner)!=DifficultyPair(receiver.Owner)||fragmentCounts[owner]!=1||
                    Elapsed<botPlans[owner].NextCooperateAt||aiSupportPhases[owner]==BotSupportPhase.Grow)continue;
                Body farmer=Bodies[id];if(farmer.Mass<150||farmer.Mass>900||receiver.Mass<farmer.Mass*.8f||
                    (receiver.Position-farmer.Position).Length>35)continue;
                for(int v=0;v<Viruses.Length;v++)if(VirusActive[v]&&farmer.Mass>VirusMass[v]*1.4f)
                {
                    float distance=(Viruses[v]-farmer.Position).Length;
                    if(distance>26||distance>=best||!SafeHarvestRoute(owner,farmer,Viruses[v],v))continue;
                    // The receiving ally must have room to collect the small
                    // burst cells without entering the spike itself.
                    if(receiver.Mass<=Math.Min(50,(farmer.Mass+VirusMass[v])/10)*1.5f)continue;
                    best=distance;plan.Harvester=owner;plan.Virus=v;plan.VirusGeneration=VirusGenerations[v];
                    plan.HarvestUntil=Elapsed+9;
                }
            }
        }
        private bool SafeHarvestRoute(int owner,Body farmer,V2 destination,int ignoredVirus)
        {
            if(destination.X<farmer.Radius+2||destination.Y<farmer.Radius+2||
                destination.X>Config.WorldSize-farmer.Radius-2||destination.Y>Config.WorldSize-farmer.Radius-2)return false;
            for(int v=0;v<Viruses.Length;v++)if(v!=ignoredVirus&&VirusActive[v]&&
                SegmentDistanceSquared(Viruses[v],farmer.Position,destination)<Square(farmer.Radius+IngestionRules.Radius(VirusMass[v])+2))return false;
            // Use a local safety margin for the vulnerable post-burst cells.
            for(int id=0;id<Bodies.Length;id++)if(Bodies[id].Active&&!Allied(owner,Bodies[id].Owner)&&Bodies[id].Mass>50*1.3f&&
                (Bodies[id].Position-destination).Length<Bodies[id].Radius+farmer.Radius+28)return false;
            return true;
        }

        private bool PlanCooperativeAction(int owner,int largest,ref BotPlan plan)
        {
            int pair=DifficultyPair(owner);Body main=Bodies[largest];
            if(aiSupportPhases[owner]==BotSupportPhase.Grow)
            {
                if(main.Mass<HumanSupportReturnMass)return false;
                aiSupportPhases[owner]=BotSupportPhase.None;
            }
            if(pair<0)
            {
                if(main.Mass<HumanSupportReturnMass){aiSupportPhases[owner]=BotSupportPhase.Grow;return false;}
                int recipient=DifficultyRoverRecipient(owner,plan.Goal==BotGoal.Deliver?plan.Partner:-1);
                if(recipient<0)return false;
                if(plan.Goal!=BotGoal.Deliver||plan.Partner!=recipient||Elapsed>=plan.Until)plan.Until=Elapsed+20;
                plan.Goal=BotGoal.Deliver;plan.Partner=recipient;
                return DonateToTeammate(owner,largest,botMainBodies[recipient],ref plan);
            }
            BotTeamPlan team=botTeamPlans[pair];
            int leader=team.Leader>=0?botMainBodies[team.Leader]:-1;
            if(leader<0)return false;
            if(plan.Goal==BotGoal.Harvest&&fragmentCounts[owner]>1&&
                (plan.Target<0||!VirusActive[plan.Target]||VirusGenerations[plan.Target]!=plan.TargetGeneration))
            {
                AIHarvests++;plan.Goal=BotGoal.Deliver;plan.Partner=team.Leader;plan.Until=Elapsed+5;
            }
            if(plan.Goal==BotGoal.Deliver&&plan.Partner>=0&&plan.Partner!=owner&&Elapsed<plan.Until)
            {
                int recipient=botMainBodies[plan.Partner];
                if(recipient>=0&&Allied(owner,plan.Partner)&&DonateToTeammate(owner,largest,recipient,ref plan))return true;
            }
            if(team.Harvester==owner&&LiveTacticVirus(team)&&Elapsed<team.HarvestUntil)
            {
                V2 virus=Viruses[team.Virus];
                if(!SafeHarvestRoute(owner,main,virus,team.Virus))return false;
                if(plan.Goal!=BotGoal.Harvest||plan.Target!=team.Virus||plan.TargetGeneration!=team.VirusGeneration)
                {plan.ProgressPosition=centers[owner];plan.ProgressAt=Elapsed;}
                plan.Goal=BotGoal.Harvest;plan.Target=team.Virus;plan.TargetGeneration=team.VirusGeneration;
                plan.Partner=team.Leader;plan.Destination=virus;plan.Until=team.HarvestUntil;
                SetBotHeading(owner,main,ref plan,virus-main.Position,BotIntent.Grow,team.Virus);return true;
            }
            if(team.Leader==owner&&team.Harvester>=0&&botMainBodies[team.Harvester]>=0)
            {
                V2 destination;
                if(fragmentCounts[team.Harvester]>1)destination=centers[team.Harvester];
                else if(LiveTacticVirus(team))
                {
                    V2 away=(main.Position-Viruses[team.Virus]).Normalized;
                    if(away.LengthSquared<.001f)away=OwnerWanderAxis(owner);
                    destination=Viruses[team.Virus]+away*(main.Radius+IngestionRules.Radius(VirusMass[team.Virus])+4);
                }
                else return false;
                destination=Clamp(destination,main.Radius+.5f);
                plan.Goal=BotGoal.CoverHarvest;plan.Partner=team.Harvester;plan.Destination=destination;plan.Until=team.HarvestUntil;
                if((destination-main.Position).Length<1.5f){directions[owner]=new V2();aiIntents[owner]=BotIntent.Support;}
                else SetBotHeading(owner,main,ref plan,destination-main.Position,BotIntent.Support);
                return true;
            }
            if(team.Leader!=owner&&team.Focus>=0&&LiveEnemy(owner,team.Focus,team.FocusGeneration)&&
                Bodies[leader].Mass<Bodies[team.Focus].Mass*2.2f&&main.Mass>55&&Elapsed>=plan.NextCooperateAt&&
                (main.Position-Bodies[leader].Position).Length<main.Radius+Bodies[leader].Radius+20)
            {
                plan.Goal=BotGoal.Deliver;plan.Partner=team.Leader;plan.Until=Elapsed+3;
                return DonateToTeammate(owner,largest,leader,ref plan);
            }
            if(team.Leader==owner&&team.Focus>=0&&LiveEnemy(owner,team.Focus,team.FocusGeneration)&&main.Mass<Bodies[team.Focus].Mass*1.35f)
            {
                Body enemy=Bodies[team.Focus];V2 away=(main.Position-enemy.Position).Normalized;
                if(away.LengthSquared<.001f)away=OwnerWanderAxis(owner);
                plan.Goal=BotGoal.Deliver;plan.Partner=-1;plan.Until=Elapsed+1;
                V2 station=enemy.Position+away*(main.Radius+enemy.Radius+12);
                plan.Destination=Clamp(station,main.Radius+2);
                if((plan.Destination-main.Position).Length<1){directions[owner]=new V2();aiIntents[owner]=BotIntent.Support;}
                else SetBotHeading(owner,main,ref plan,plan.Destination-main.Position,BotIntent.Support);
                return true;
            }
            return false;
        }
        private bool DonateToTeammate(int owner,int largest,int recipient,ref BotPlan plan)
        {
            Body main=Bodies[largest],receiver=Bodies[recipient];
            if(main.Mass<=32)
            {
                aiSupportPhases[owner]=BotSupportPhase.Grow;plan.NextCooperateAt=Elapsed+8;
                plan.Goal=BotGoal.None;return false;
            }
            V2 target=receiver.Position+receiver.Velocity*.1f;
            V2 away=(main.Position-target).Normalized;if(away.LengthSquared<.001f)away=OwnerWanderAxis(owner);
            bool edible=fragmentCounts[owner]>1&&SpawnProtectionRemaining(owner)<=0&&SpawnProtectionRemaining(receiver.Owner)<=0;
            for(int id=owner*16;id<(owner+1)*16&&edible;id++)if(Bodies[id].Active&&receiver.Mass<=Bodies[id].Mass*1.35f)edible=false;
            V2 station=edible?target:target+away*(main.Radius+receiver.Radius+1);
            station=Clamp(station,main.Radius+.5f);
            plan.Destination=station;directions[owner]=SupportSteering(owner,main,station);aiIntents[owner]=BotIntent.Support;
            float gap=Math.Max(0,(target-main.Position).Length-main.Radius-receiver.Radius);
            if(gap>5||Elapsed<aiActionAt[owner])return true;
            directions[owner]=SupportDirection(owner,target);UpdateMovementTargets();
            if(CanDonateSplit(owner,recipient,target))
            {
                int before=ActiveFragmentCount(owner);Split(owner,directions[owner],.5f);
                if(ActiveFragmentCount(owner)>before){AISplitActions++;AITeamTransfers++;aiActionAt[owner]=Elapsed+.16f;}
            }
            else if(CanDonateFeed(owner,target))
            {
                int before=FoodVersion;Feed(owner,directions[owner],true);
                if(FoodVersion!=before){AISupportFeeds++;AITeamTransfers++;aiActionAt[owner]=Elapsed+.16f;}
            }
            directions[owner]=SupportSteering(owner,main,station);return true;
        }
        private V2 SupportSteering(int owner,Body main,V2 station)
        {
            V2 input=SupportDirection(owner,station);
            if(Config.AIDifficulty!=BotDifficulty.Legacy)
            {
                if((station-CalculateMovementTarget(owner,new V2())).Length<.7f)return new V2();
                return DifficultyHeading(owner,main,input,botPlans[owner].TurnSign,-1)*Math.Min(1,input.Length);
            }
            return Config.HumanSupportGrowthCycle?AvoidHazards(main,input):input;
        }
    }
}
