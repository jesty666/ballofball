using System;

namespace Ball.Domain
{
    public sealed partial class MatchSimulation
    {
        private BotPlan[] botPlans;
        private BotTeamPlan[] botTeamPlans;
        private int[] botMainBodies;
        public int AIFoodGoals {get;private set;}
        public int AIRecoveries {get;private set;}
        public int AIHarvests {get;private set;}
        public int AITeamTransfers {get;private set;}
        public BotGoal GoalForBot(int owner) {return botPlans==null?BotGoal.None:botPlans[owner].Goal;}

        private void InitializeDifficultyAI()
        {
            if(Config.AIDifficulty==BotDifficulty.Legacy)return;
            botPlans=new BotPlan[Config.Players];botMainBodies=new int[Config.Players];
            botTeamPlans=new BotTeamPlan[Config.TeamCount*2];
            for(int owner=0;owner<botPlans.Length;owner++)ResetDifficultyAI(owner);
            for(int team=0;team<botTeamPlans.Length;team++)botTeamPlans[team]=new BotTeamPlan {
                Leader=-1,Focus=-1,Harvester=-1,Virus=-1};
        }
        private void ResetDifficultyAI(int owner)
        {
            if(botPlans==null)return;
            botPlans[owner]=new BotPlan {Target=-1,Partner=-1,TurnSign=(owner&1)==0?1:-1,
                ProgressAt=Elapsed,ProgressPosition=Bodies[owner*16].Position};
        }
        private void UpdateDifficultyAI()
        {
            for(int owner=0;owner<botMainBodies.Length;owner++)botMainBodies[owner]=-1;
            for(int id=0;id<Bodies.Length;id++)if(Bodies[id].Active)
            {
                int owner=Bodies[id].Owner,previous=botMainBodies[owner];
                if(previous<0||Bodies[id].Mass>Bodies[previous].Mass)botMainBodies[owner]=id;
            }
            for(int team=0;team<aiLeaders.Length;team++){aiLeaders[team]=-1;aiTeamTargets[team]=-1;}
            if(Config.AIDifficulty==BotDifficulty.High)
            {
                if(Tick==1||Tick%5==0)PlanTeamTactics();
                for(int pair=0;pair<botTeamPlans.Length;pair++)
                {
                    var tactic=botTeamPlans[pair];int team=pair/2;
                    int leader=tactic.Leader>=0?botMainBodies[tactic.Leader]:-1;
                    if(leader>=0&&(aiLeaders[team]<0||Bodies[leader].Mass>Bodies[aiLeaders[team]].Mass))aiLeaders[team]=leader;
                    if(aiTeamTargets[team]<0)aiTeamTargets[team]=tactic.Focus;
                }
            }
            for(int owner=0;owner<Config.Players;owner++)
                if(!humanControlled[owner]&&(Tick==1||owner%5==Tick%5))PlanDifficultyBot(owner);
        }
        private bool LiveEnemy(int owner,int target,int life)
        {return target>=0&&target<Bodies.Length&&Bodies[target].Active&&Bodies[target].Generation==life&&!Allied(owner,Bodies[target].Owner);}

        private void PlanDifficultyBot(int owner)
        {
            int largest=botMainBodies[owner];
            if(largest<0){directions[owner]=new V2();aiIntents[owner]=BotIntent.Grow;ResetDifficultyAI(owner);return;}
            Body main=Bodies[largest];BotPlan plan=botPlans[owner];
            V2 danger=new V2(),strongest=new V2();float strength=0;int prey=-1;bool merge=fragmentCounts[owner]>1;
            for(int id=owner*16;id<(owner+1)*16;id++)
            {
                if(!Bodies[id].Active){aiTargets[id]=-1;continue;}
                V2 fragmentDanger;int seen=Perceive(id,out fragmentDanger);
                aiTargets[id]=seen;if(seen>=0)aiTargetGenerations[id]=Bodies[seen].Generation;
                danger+=fragmentDanger;
                if(fragmentDanger.LengthSquared>strength){strength=fragmentDanger.LengthSquared;strongest=fragmentDanger;}
                if(id==largest)prey=seen;
                if(Bodies[id].MergeAt>Elapsed+.4f)merge=false;
            }
            if(strength>.001f)
            {
                V2 away=(danger.LengthSquared>.001f?danger:strongest).Normalized;
                plan.Goal=BotGoal.Retreat;plan.Target=-1;plan.Until=Elapsed+.5f;
                plan.Destination=Clamp(main.Position+away*25,main.Radius+2);
                SetBotHeading(owner,main,ref plan,away,BotIntent.Retreat);botPlans[owner]=plan;return;
            }
            if(plan.Goal==BotGoal.Retreat&&Elapsed<plan.Until)
            {
                SetBotHeading(owner,main,ref plan,plan.Destination-main.Position,BotIntent.Retreat);botPlans[owner]=plan;return;
            }
            bool high=Config.AIDifficulty==BotDifficulty.High,humanTeam=DifficultyTeamHasHuman(owner);
            // All strengths obey the product rule for human teams. They farm
            // and deliver; pair tactics are exclusive to all-bot high teams.
            if(humanTeam&&aiSupportPhases[owner]==BotSupportPhase.None)aiSupportPhases[owner]=BotSupportPhase.Deliver;
            if(humanTeam&&Config.HumanTeammateSupport&&SupportNearbyHuman(owner,largest))
            {
                plan.Goal=BotGoal.Deliver;plan.Partner=NearestHumanTeammate(owner,largest,float.MaxValue);
                if(plan.Partner>=0)plan.Partner=Bodies[plan.Partner].Owner;
                plan.Until=Elapsed+1;plan.ProgressPosition=centers[owner];plan.ProgressAt=Elapsed;
                botPlans[owner]=plan;return;
            }
            if(high&&!humanTeam&&PlanCooperativeAction(owner,largest,ref plan)){botPlans[owner]=plan;return;}
            if(merge)
            {
                directions[owner]=new V2();aiIntents[owner]=BotIntent.Regroup;
                plan.Goal=BotGoal.Merge;plan.ProgressAt=Elapsed;plan.ProgressPosition=centers[owner];botPlans[owner]=plan;return;
            }
            // A live prey target survives small score changes and food appearing
            // nearby. Bound pursuit time so an unreachable fast target cannot
            // pull a heavy bot around the map indefinitely.
            if(Config.AIDifficulty!=BotDifficulty.Low&&!humanTeam&&(!high||DifficultyPair(owner)>=0))
            {
                bool held=plan.Goal==BotGoal.Pursue&&Elapsed<plan.Until&&LiveEnemy(owner,plan.Target,plan.TargetGeneration)&&
                    main.Mass>Bodies[plan.Target].Mass*1.3f&&(Bodies[plan.Target].Position-main.Position).Length<40+main.Radius;
                if(held)prey=plan.Target;
                else if(plan.Goal==BotGoal.Pursue&&Elapsed>=plan.Until)prey=-1;
                if(prey>=0&&(Bodies[prey].Position-main.Position).Length<28+main.Radius)
                {
                    if(!held){plan.Until=Elapsed+3;plan.ProgressPosition=centers[owner];plan.ProgressAt=Elapsed;}
                    plan.Goal=BotGoal.Pursue;plan.Target=prey;plan.TargetGeneration=Bodies[prey].Generation;
                    V2 target=Bodies[prey].Position+Bodies[prey].Velocity*.35f;
                    // Approach from different sides only at a distance; close
                    // split/ingestion aim remains at the actual predicted prey.
                    if(high&&(target-main.Position).Length>main.Radius+Bodies[prey].Radius+10)
                    {
                        V2 axis=(target-main.Position).Normalized;
                        target+=new V2(-axis.Y,axis.X)*(((owner%3)-1)*4);
                    }
                    plan.Destination=Clamp(target,main.Radius*.5f);
                    SetBotHeading(owner,main,ref plan,plan.Destination-main.Position,BotIntent.Pursue);
                    if(Elapsed>=aiActionAt[owner])
                    {
                        UpdateMovementTargets();
                        if(SafeSplit(owner,largest,prey))
                        {Split(owner,directions[owner],.5f);AISplitActions++;aiActionAt[owner]=Elapsed+(high?1.5f:3);aiIntents[owner]=BotIntent.SplitAttack;}
                    }
                    botPlans[owner]=plan;return;
                }
            }
            int excluded=-1;
            if(aiSupportPhases[owner]==BotSupportPhase.Grow)
            {
                if(humanTeam)excluded=NearestHumanTeammate(owner,largest,float.MaxValue);
                else if(high)
                {
                    int pair=DifficultyPair(owner),leader=pair>=0?botTeamPlans[pair].Leader:DifficultyRoverRecipient(owner,plan.Partner);
                    if(leader>=0&&leader!=owner)excluded=botMainBodies[leader];
                }
            }
            bool forage=plan.Goal==BotGoal.Forage||plan.Goal==BotGoal.Wander;
            if(!forage||Elapsed>=plan.Until||(plan.Destination-main.Position).Length<2.5f)
                ChooseBotForage(owner,main,excluded,ref plan);
            V2 desired=plan.Destination-main.Position;
            if(excluded>=0)
            {
                Body receiver=Bodies[excluded];float gap=main.Radius+receiver.Radius+12;
                V2 away=main.Position-receiver.Position;
                if(away.Length<gap)desired=away.LengthSquared>.001f?away:OwnerWanderAxis(owner);
            }
            SetBotHeading(owner,main,ref plan,desired,BotIntent.Grow);botPlans[owner]=plan;
        }

        private V2 OwnerWanderAxis(int owner)
        {
            double phase=owner*2.399963+Config.Seed*.001+Math.Floor(Elapsed/6)*.83;
            return new V2((float)Math.Cos(phase),(float)Math.Sin(phase));
        }
        private void ChooseBotForage(int owner,Body main,int excluded,ref BotPlan plan)
        {
            if(Config.AIDifficulty==BotDifficulty.High&&!DifficultyTeamHasHuman(owner))
            {
                int pair=DifficultyPair(owner),leader=pair>=0?botTeamPlans[pair].Leader:-1;
                if(leader>=0&&leader!=owner&&botMainBodies[leader]>=0&&(main.Position-centers[leader]).Length>45)
                {
                    plan.Goal=BotGoal.Wander;plan.Target=-1;plan.Partner=leader;plan.Until=Elapsed+3;
                    plan.Destination=Clamp(centers[leader]+OwnerWanderAxis(owner)*10,main.Radius+3);return;
                }
            }
            float best=-1;V2 target=new V2();
            int x0=foodGrid.Cell(main.Position.X-28),x1=foodGrid.Cell(main.Position.X+28);
            int y0=foodGrid.Cell(main.Position.Y-28),y1=foodGrid.Cell(main.Position.Y+28);
            for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)
            {
                V2 sum=new V2();int count=0;
                for(int p=foodGrid.First(x,y);p>=0;p=foodGrid.Next(p))
                {
                    Pellet food=Pellets[p];if(!food.Active)continue;
                    if(p>=Config.FoodCount&&FeedProducerSlots[p-Config.FoodCount]==owner)continue;
                    if(excluded>=0&&(food.Position-Bodies[excluded].Position).Length<main.Radius+Bodies[excluded].Radius+12)continue;
                    if((food.Position-main.Position).LengthSquared>28*28)continue;
                    sum+=food.Position;count++;
                }
                if(count==0)continue;
                V2 center=sum/count;float distance=(center-main.Position).Length;
                if(distance<2)continue;
                float score=count/(8+distance);
                // Dense patches, with a small stable owner preference, spread
                // allies without changing targets for each individual bean.
                score*=1+.12f*Dot((center-main.Position).Normalized,OwnerWanderAxis(owner));
                if(score>best){best=score;target=center;}
            }
            plan.Goal=best>=0?BotGoal.Forage:BotGoal.Wander;
            plan.Destination=Clamp(best>=0?target:main.Position+OwnerWanderAxis(owner)*24,main.Radius+3);
            if((plan.Destination-main.Position).Length<3)
                plan.Destination=Clamp(main.Position+(new V2(Config.WorldSize*.5f,Config.WorldSize*.5f)-main.Position).Normalized*20,main.Radius+3);
            plan.Target=-1;plan.Partner=-1;plan.Until=Elapsed+3.2f;AIFoodGoals++;
        }
        private void SetBotHeading(int owner,Body main,ref BotPlan plan,V2 desired,BotIntent intent,int allowedVirus=-1)
        {
            if((centers[owner]-plan.ProgressPosition).Length>.7f)
            {plan.ProgressPosition=centers[owner];plan.ProgressAt=Elapsed;}
            if(plan.EscapeUntil>Elapsed&&intent!=BotIntent.Retreat)desired=plan.EscapeDirection;
            else if(intent!=BotIntent.Retreat&&desired.Length>3&&Elapsed-plan.ProgressAt>1.8f)
            {
                V2 axis=desired.Normalized;plan.TurnSign=-plan.TurnSign;
                plan.EscapeDirection=new V2(-axis.Y,axis.X)*plan.TurnSign;
                plan.EscapeUntil=Elapsed+1;plan.ProgressAt=Elapsed;plan.ProgressPosition=centers[owner];
                plan.Until=Math.Min(plan.Until,Elapsed+1);desired=plan.EscapeDirection;AIRecoveries++;
            }
            directions[owner]=DifficultyHeading(owner,main,desired,plan.TurnSign,allowedVirus);aiIntents[owner]=intent;
        }
        private V2 DifficultyHeading(int owner,Body main,V2 desired,int turnSign,int allowedVirus)
        {
            V2 heading=desired.Normalized;float margin=main.Radius+3;
            if(main.Position.X<margin&&heading.X<0)heading.X=0;
            if(main.Position.X>Config.WorldSize-margin&&heading.X>0)heading.X=0;
            if(main.Position.Y<margin&&heading.Y<0)heading.Y=0;
            if(main.Position.Y>Config.WorldSize-margin&&heading.Y>0)heading.Y=0;
            if(heading.LengthSquared<.001f&&desired.LengthSquared>.001f)
                heading=(new V2(Config.WorldSize*.5f,Config.WorldSize*.5f)-main.Position).Normalized;
            for(int v=0;v<Viruses.Length;v++)if(v!=allowedVirus&&VirusActive[v]&&main.Mass>VirusMass[v]*1.3f)
            {
                V2 away=main.Position-Viruses[v];float clearance=main.Radius+IngestionRules.Radius(VirusMass[v])+3;
                if(Dot(away,heading)>=0||SegmentDistanceSquared(Viruses[v],main.Position,main.Position+heading*8)>clearance*clearance)continue;
                V2 normal=away.LengthSquared>.001f?away.Normalized:OwnerWanderAxis(owner);
                heading=(new V2(-normal.Y,normal.X)*turnSign+normal*.35f).Normalized;
            }
            return heading.Normalized;
        }
    }
}
