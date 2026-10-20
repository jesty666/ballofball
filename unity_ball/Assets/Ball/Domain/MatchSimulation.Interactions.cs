using System;
using System.Collections.Generic;

namespace Ball.Domain
{
    public sealed partial class MatchSimulation
    {
        internal const ulong FirstLocalBallOrderKey=1UL<<32;
        private struct MainBallLife
        {
            public int Slot,Generation;
            public ulong Key;
        }
        private MainBallLife[] mainMovementOrder,mainSiblingOrder,mainEnemyOrder;
        private int[] mainPlayerOrder,mainPelletOrder,mainVirusOrder,mainEligibleViruses;
        private int[] mainWheelGenerations,mainWheelFeedCandidates;
        private float[] mainMinimumBodyMass;
        private SpatialGrid mainVirusGrid;
        private IComparer<int> mainPelletComparer,mainVirusComparer;
        private int mainStaticPelletVersion=-1,mainStaticPelletCount;
        private bool mainFoodChanged,mainStaticFoodChanged;

        private void InitializeMainInteractions()
        {
            if(Config.Interactions!=InteractionSchedule.MainPerBallV1)return;
            // External IDs occupy the low 32-bit key range, including future deltas.
            nextBallOrderKey=FirstLocalBallOrderKey;
            mainMovementOrder=new MainBallLife[MatchConfig.MaxFragments];
            mainSiblingOrder=new MainBallLife[MatchConfig.MaxFragments];
            mainEnemyOrder=new MainBallLife[MatchConfig.MaxFragments];
            mainPlayerOrder=new int[Config.Players];
            mainMinimumBodyMass=new float[Config.Players];
            for(int owner=0;owner<Config.Players;owner++)
            {
                int insert=owner;
                while(insert>0&&Config.PlayerIds[mainPlayerOrder[insert-1]]>Config.PlayerIds[owner])
                {mainPlayerOrder[insert]=mainPlayerOrder[insert-1];insert--;}
                mainPlayerOrder[insert]=owner;
            }
            mainPelletOrder=new int[Pellets.Length];
            mainVirusOrder=new int[Viruses.Length];mainEligibleViruses=new int[Viruses.Length];
            mainWheelGenerations=new int[Viruses.Length];
            mainWheelFeedCandidates=new int[Pellets.Length];
            mainVirusGrid=new SpatialGrid(Viruses.Length,Config.WorldSize);
            mainPelletComparer=new MainEntityComparer(this,false);
            mainVirusComparer=new MainEntityComparer(this,true);
        }
        private ulong AllocateBallOrderKey(int externalId=-1)
        {
            if(Config.Interactions!=InteractionSchedule.MainPerBallV1)return 0;
            if(externalId>=0)
            {
                ulong key=(uint)externalId+1UL;
                nextBallOrderKey=Math.Max(nextBallOrderKey,key+1);
                return key;
            }
            if(nextBallOrderKey==ulong.MaxValue)throw new InvalidOperationException("Ball ordering key space exhausted");
            return nextBallOrderKey++;
        }
        private bool CanImportBallOrderKey(int externalId,int replacingSlot)
        {
            if(Config.Interactions!=InteractionSchedule.MainPerBallV1)return true;
            if(externalId<0)return false;
            ulong key=(uint)externalId+1UL;
            for(int slot=0;slot<Bodies.Length;slot++)
                if(slot!=replacingSlot&&Bodies[slot].Active&&Bodies[slot].OrderKey==key)return false;
            return true;
        }
        private int CaptureMainBallSnapshot(int owner,MainBallLife[] snapshot)
        {
            int count=0,start=owner*MatchConfig.MaxFragments;
            for(int slot=start;slot<start+MatchConfig.MaxFragments;slot++)if(Bodies[slot].Active)
            {
                Body body=Bodies[slot];
                if(body.OrderKey==0)throw new InvalidOperationException("An active main-schedule body has no ordering key");
                var life=new MainBallLife{Slot=slot,Generation=body.Generation,Key=body.OrderKey};
                int insert=count++;
                while(insert>0&&snapshot[insert-1].Key>life.Key)
                {snapshot[insert]=snapshot[insert-1];insert--;}
                snapshot[insert]=life;
            }
            return count;
        }
        private bool IsMainSnapshotLive(MainBallLife life)
        {
            Body body=Bodies[life.Slot];
            return body.Active&&body.Generation==life.Generation&&body.OrderKey==life.Key;
        }
        private void MoveMainBodies(bool resolveWorldInteractions)
        {
            if(resolveWorldInteractions)PrepareMainInteractionGrids();
            for(int order=0;order<mainPlayerOrder.Length;order++)
                MoveMainPlayerBodies(mainPlayerOrder[order],resolveWorldInteractions);
            // This is the project's explicit decay policy. Its formula and
            // cadence are versioned independently of per-ball interaction.
            for(int order=0;order<mainPlayerOrder.Length;order++)ApplyMainPlayerDecay(mainPlayerOrder[order]);
            for(int owner=0;owner<Config.Players;owner++)
                collisionFragmentCounts[owner]=authoritativeBallCountKnown[owner]
                    ?AuthoritativeBallCounts[owner]:ActiveFragmentCount(owner);
            if(resolveWorldInteractions)
            {
                if(mainFoodChanged)FoodVersion++;
                if(mainStaticFoodChanged)StaticFoodVersion++;
            }
        }
        private void MoveMainPlayerBodies(int owner,bool resolveWorldInteractions)
        {
            int count=CaptureMainBallSnapshot(owner,mainMovementOrder);
            for(int index=0;index<count;index++)
            {
                MainBallLife life=mainMovementOrder[index];
                if(!IsMainSnapshotLive(life))continue;
                if(IsTrainingTarget(owner))
                {
                    if(resolveWorldInteractions)ResolveMainCrossOwnerIngestion(life.Slot);
                    continue;
                }
                MoveBodyHalfStep(life.Slot);
                MoveBodyHalfStep(life.Slot);
                if(resolveWorldInteractions)
                {
                    ResolveMainGridIngestion(life.Slot);
                    ResolveMainCrossOwnerIngestion(life.Slot);
                }
            }
        }
        private void ApplyMainPlayerDecay(int owner)
        {
            if(IsTrainingTarget(owner)||Tick%25!=0)return;
            float ownerMass=0;
            int start=owner*MatchConfig.MaxFragments;
            for(int slot=start;slot<start+MatchConfig.MaxFragments;slot++)
                if(Bodies[slot].Active)ownerMass+=Bodies[slot].Mass;
            int count=CaptureMainBallSnapshot(owner,mainMovementOrder);
            for(int index=0;index<count;index++)ApplyBodyDecay(mainMovementOrder[index].Slot,ownerMass);
        }
        private sealed class MainEntityComparer:IComparer<int>
        {
            private readonly MatchSimulation simulation;
            private readonly bool viruses;
            public MainEntityComparer(MatchSimulation simulation,bool viruses)
            {this.simulation=simulation;this.viruses=viruses;}
            public int Compare(int left,int right)
            {
                if(!viruses)
                {
                    int categoryLeft=left<simulation.Config.FoodCount?0:1;
                    int categoryRight=right<simulation.Config.FoodCount?0:1;
                    if(categoryLeft!=categoryRight)return categoryLeft.CompareTo(categoryRight);
                }
                int leftId=viruses?simulation.VirusGenerations[left]:simulation.Pellets[left].LifeGeneration;
                int rightId=viruses?simulation.VirusGenerations[right]:simulation.Pellets[right].LifeGeneration;
                ulong leftKey=leftId!=0?(uint)leftId:uint.MaxValue+1UL+(uint)left;
                ulong rightKey=rightId!=0?(uint)rightId:uint.MaxValue+1UL+(uint)right;
                int comparison=leftKey.CompareTo(rightKey);
                return comparison!=0?comparison:left.CompareTo(right);
            }
        }
        private void PrepareMainInteractionGrids()
        {
            EnsureVirusScratchCapacity();
            for(int owner=0;owner<Config.Players;owner++)mainMinimumBodyMass[owner]=float.MaxValue;
            for(int slot=0;slot<Bodies.Length;slot++)
                if(Bodies[slot].Active)LowerMainMinimumBodyMass(Bodies[slot].Owner,Bodies[slot].Mass);
            if(mainPelletOrder.Length<Pellets.Length)Array.Resize(ref mainPelletOrder,Pellets.Length);
            // Static food does not move. Re-sorting all 2,850–3,400 beans on
            // every 40 ms tick was the main mobile cost of the new interaction
            // schedule and could trigger a visible frame drop in training.
            if(mainStaticPelletVersion!=StaticFoodVersion)
            {
                mainStaticPelletCount=0;
                int staticLimit=Math.Min(Config.FoodCount,Pellets.Length);
                for(int slot=0;slot<staticLimit;slot++)if(Pellets[slot].Active)
                    mainPelletOrder[mainStaticPelletCount++]=slot;
                Array.Sort(mainPelletOrder,0,mainStaticPelletCount,mainPelletComparer);
                mainStaticPelletVersion=StaticFoodVersion;
            }
            int count=mainStaticPelletCount;
            for(int slot=Config.FoodCount;slot<Pellets.Length;slot++)if(Pellets[slot].Active)
                mainPelletOrder[count++]=slot;
            int dynamicCount=count-mainStaticPelletCount;
            if(dynamicCount>1)Array.Sort(mainPelletOrder,mainStaticPelletCount,dynamicCount,mainPelletComparer);
            foodGrid.Clear();
            for(int index=count-1;index>=0;index--)
            {int slot=mainPelletOrder[index];foodGrid.Insert(slot,Pellets[slot].Position);}
            count=0;
            for(int slot=0;slot<Viruses.Length;slot++)if(VirusActive[slot])mainVirusOrder[count++]=slot;
            Array.Sort(mainVirusOrder,0,count,mainVirusComparer);
            mainVirusGrid.Clear();
            for(int index=count-1;index>=0;index--)
            {int slot=mainVirusOrder[index];mainVirusGrid.Insert(slot,Viruses[slot]);}
            mainFoodChanged=mainStaticFoodChanged=false;
        }
        private void LowerMainMinimumBodyMass(int owner,float mass)
        {
            if(Config.Interactions==InteractionSchedule.MainPerBallV1)
                mainMinimumBodyMass[owner]=Math.Min(mainMinimumBodyMass[owner],mass);
        }
        private void AdvanceMainWorldProjectiles()
        {
            EnsureVirusScratchCapacity();
            MoveSpores();
            if(mainWheelFeedCandidates.Length<Pellets.Length)Array.Resize(ref mainWheelFeedCandidates,Pellets.Length);
            int count=0;
            for(int slot=Config.FoodCount;slot<Pellets.Length;slot++)
                if(Pellets[slot].Active)mainWheelFeedCandidates[count++]=slot;
            // Keep the cached static order intact. This array is only the
            // per-tick dynamic projectile order; reusing mainPelletOrder here
            // would overwrite its static prefix and insert duplicate slots in
            // the next grid build, creating an intrusive-list self-cycle.
            Array.Sort(mainWheelFeedCandidates,0,count,mainPelletComparer);
            foodGrid.Clear();
            for(int index=count-1;index>=0;index--)
            {int slot=mainWheelFeedCandidates[index];foodGrid.Insert(slot,Pellets[slot].Position);}
            count=0;
            for(int slot=0;slot<Viruses.Length;slot++)if(VirusActive[slot])mainVirusOrder[count++]=slot;
            Array.Sort(mainVirusOrder,0,count,mainVirusComparer);
            for(int index=0;index<count;index++)mainWheelGenerations[index]=VirusGenerations[mainVirusOrder[index]];
            // The scene captures its wheel list before any feed can create a
            // child. A newborn joins player ingestion later, and flies next tick.
            for(int index=0;index<count;index++)
            {
                int slot=mainVirusOrder[index];
                if(!VirusActive[slot]||VirusGenerations[slot]!=mainWheelGenerations[index])continue;
                MoveMainWheel(slot);
                ResolveMainWheelFeeds(slot);
            }
        }
        private void MoveMainWheel(int slot)
        {
            VirusPrevious[slot]=Viruses[slot];VirusVelocity[slot]*=OfficialProjectileDamping;
            V2 next=Viruses[slot]+VirusVelocity[slot]*OfficialProjectileDt;
            float margin=IngestionRules.Radius(VirusMass[slot])*.5f;
            V2 bounded=Clamp(next,margin);
            if(next.X!=bounded.X)VirusVelocity[slot].X*=-.1f;
            if(next.Y!=bounded.Y)VirusVelocity[slot].Y*=-.1f;
            Viruses[slot]=bounded;
            if(!HasNativeMagnitude(VirusVelocity[slot]))VirusVelocity[slot]=new V2();
        }
        private void ResolveMainWheelFeeds(int wheel)
        {
            float mass=VirusMass[wheel],radius=IngestionRules.Radius(mass);
            V2 position=Viruses[wheel];
            int x0=foodGrid.Cell(position.X-radius),x1=foodGrid.Cell(position.X+radius);
            int y0=foodGrid.Cell(position.Y-radius),y1=foodGrid.Cell(position.Y+radius);
            int count=0;
            // Main Scene::UpdateFeedWheel collects all candidates before its
            // first SetScore/Break. Later growth or shrink cannot rescreen them.
            for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)
                for(int slot=foodGrid.First(x,y);slot>=0;slot=foodGrid.Next(slot))
                    if(Pellets[slot].Active&&IngestionRules.CanEat(mass,position,Pellets[slot].Mass,Pellets[slot].Position))
                        mainWheelFeedCandidates[count++]=slot;
            for(int index=0;index<count;index++)
            {
                int slot=mainWheelFeedCandidates[index];
                if(!Pellets[slot].Active)continue;
                V2 axis=Pellets[slot].Velocity.Normalized;
                float massAfterFeed=Math.Min(30000,VirusMass[wheel]+Pellets[slot].Mass);
                int childSlot=massAfterFeed>200&&Config.VirusCapacity==VirusCapacityPolicy.ExpandBlocks64V1?FreeVirusSlot():-1;
                VirusMass[wheel]=massAfterFeed;
                Pellets[slot].Active=false;FoodVersion++;
                if(childSlot>=0)BreakWheelIntoSlot(wheel,axis,childSlot);
                else if(VirusMass[wheel]>200)BreakWheel(wheel,axis);
                else VirusVelocity[wheel]=axis*(IngestionRules.Radius(VirusMass[wheel])+7);
            }
        }
        private void ResolveMainGridIngestion(int receiver)
        {
            Body body=Bodies[receiver];float radius=body.Radius;
            int x0=foodGrid.Cell(body.Position.X-radius),x1=foodGrid.Cell(body.Position.X+radius);
            int y0=foodGrid.Cell(body.Position.Y-radius),y1=foodGrid.Cell(body.Position.Y+radius);
            for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)
            {
                for(int slot=foodGrid.First(x,y);slot>=0;slot=foodGrid.Next(slot))
                {
                    body=Bodies[receiver];
                    if(!Pellets[slot].Active||!IngestionRules.CanEat(body.Mass,body.Position,Pellets[slot].Mass,Pellets[slot].Position))continue;
                    // Authority keeps strict eligibility and project scoring;
                    // the native client's cached-rectangle removal is omitted.
                    Bodies[receiver].Mass=Math.Min(30000,body.Mass+Pellets[slot].Mass);
                    Pellets[slot].Active=false;mainFoodChanged=true;
                    if(slot<Config.FoodCount)mainStaticFoodChanged=true;
                }
                body=Bodies[receiver];int eligible=0;
                for(int slot=mainVirusGrid.First(x,y);slot>=0;slot=mainVirusGrid.Next(slot))
                    if(VirusActive[slot]&&IngestionRules.CanEat(body.Mass,body.Position,VirusMass[slot],Viruses[slot]))
                        mainEligibleViruses[eligible++]=slot;
                // All eligibility in this cell precedes any score/burst update.
                for(int index=0;index<eligible;index++)
                {
                    int slot=mainEligibleViruses[index];
                    if(!VirusActive[slot])continue;
                    Bodies[receiver].Mass=Math.Min(30000,Bodies[receiver].Mass+VirusMass[slot]);
                    VirusActive[slot]=false;BurstVirus(receiver);
                }
            }
        }
        private void ResolveMainCrossOwnerIngestion(int receiver)
        {
            for(int order=0;order<mainPlayerOrder.Length;order++)
            {
                int owner=mainPlayerOrder[order];
                if(owner==Bodies[receiver].Owner)continue;
                Body candidate=Bodies[receiver];
                // Cached minima remain lower bounds after growth/removal. Bursts
                // lower them before a later receiver can query the owner.
                if(candidate.Mass<=mainMinimumBodyMass[owner])continue;
                int count=CaptureMainBallSnapshot(owner,mainEnemyOrder);
                for(int index=0;index<count;index++)
                {
                    MainBallLife life=mainEnemyOrder[index];
                    if(!IsMainSnapshotLive(life))continue;
                    Body current=Bodies[receiver],target=Bodies[life.Slot];
                    if(!IsCrossOwnerPair(current,target)||authoritativeHydrating[current.Owner]||authoritativeHydrating[target.Owner]||
                        Elapsed<protectionUntil[current.Owner]||Elapsed<protectionUntil[target.Owner])continue;
                    if(!IngestionRules.CanEat(current.Mass,current.Position,target.Mass,target.Position))continue;
                    int remaining=ActiveFragmentCount(target.Owner);
                    if(!TeamRules.CanConsume(Config.Mode,Config.ExternalTeamId(current.Owner),Config.ExternalTeamId(target.Owner),remaining))continue;
                    ConsumeCrossOwnerBody(receiver,life.Slot);
                    collisionFragmentCounts[target.Owner]=remaining-1;
                }
            }
        }
        private void ConsumeCrossOwnerBody(int receiver,int consumed)
        {
            Bodies[receiver].Mass=Math.Min(30000,Bodies[receiver].Mass+Bodies[consumed].Mass);
            Bodies[consumed].Active=false;
            RecordPlayerIngestion(Bodies[receiver].Owner,Bodies[consumed].Owner);
            AdjustAuthoritativeBallCount(Bodies[consumed].Owner,-1);
        }
    }
}
