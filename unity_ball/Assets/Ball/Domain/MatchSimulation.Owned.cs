using System;
using System.Collections.Generic;
using System.IO;

namespace Ball.Domain
{
    public sealed partial class MatchSimulation
    {
        private int ownedPredictionOwner = -1, ownedAuthoritativeTick;
        public OwnedSimulationState CaptureOwnedState(int owner)
        {
            if (owner < 0 || owner >= Config.Players) throw new ArgumentOutOfRangeException("owner");
            if (ownedPredictionOwner >= 0 && owner != ownedPredictionOwner) throw new InvalidOperationException("Single-owner kernel cannot capture another player");
            var copy = new Body[MatchConfig.MaxFragments]; Array.Copy(Bodies,owner*MatchConfig.MaxFragments,copy,0,copy.Length);
            var localFeeds = new List<Pellet>();
            if (ownedPredictionOwner >= 0)
                for(int i=0;i<Pellets.Length;i++) if(Pellets[i].Active) localFeeds.Add(Pellets[i]);
            // An authoritative Pellet has no owner field. Do not infer which
            // world feeds belong to this player or import them as predictions.
            var teams = new int[Config.Players]; for(int i=0;i<teams.Length;i++) teams[i]=Config.ExternalTeamId(i);
            return new OwnedSimulationState(Tick,ownedPredictionOwner<0?Tick:ownedAuthoritativeTick,owner,Config.Players,SpawnVersions[owner],Config.Mode,Phase,
                Config.Duration,directions[owner],centers[owner],movementTargets[owner],respawnAt[owner],protectionUntil[owner],feedAt[owner],PlayerMass[owner],
                AuthoritativeBallCounts[owner],fragmentCounts[owner],collisionFragmentCounts[owner],humanControlled[owner],authoritativeBallCountKnown[owner],authoritativeHydrating[owner],
                generation,worldEntityGeneration,FoodVersion,copy,localFeeds.ToArray(),teams,Config.FeedStopsAtBoundary,
                Config.Interactions,Config.Decay,Config.Interactions==InteractionSchedule.MainPerBallV1?nextBallOrderKey:1,nativePowerRaw[owner]);
        }
        internal static MatchSimulation CreateOwnedKernel(OwnedSimulationState state)
        {
            var config=state.CreateKernelConfig(); var candidate=new MatchSimulation(config);
            candidate.InstallOwnedState(state);
            return candidate;
        }
        internal void InstallOwnedState(OwnedSimulationState state)
        {
            // State construction/decode and same-config checks have completed.
            // All copy lengths are private immutable constants; no validation
            // or allocation occurs after mutating a reusable kernel.
            Array.Clear(Bodies,0,Bodies.Length); Array.Clear(Pellets,0,Pellets.Length);
            Array.Clear(VirusActive,0,VirusActive.Length); Array.Clear(humanControlled,0,humanControlled.Length);
            Array.Clear(directions,0,directions.Length); Array.Clear(respawnAt,0,respawnAt.Length);
            for(int i=0;i<nativePowerRaw.Length;i++)nativePowerRaw[i]=NativeSteeringRules.RawPowerAbsent;
            Array.Clear(protectionUntil,0,protectionUntil.Length); Array.Clear(feedAt,0,feedAt.Length);
            for(int i=0;i<FeedProducerSlots.Length;i++)FeedProducerSlots[i]=-1;
            Array.Clear(AuthoritativeBallCounts,0,AuthoritativeBallCounts.Length);
            Array.Clear(authoritativeBallCountKnown,0,authoritativeBallCountKnown.Length);
            Array.Clear(authoritativeHydrating,0,authoritativeHydrating.Length); Array.Clear(SpawnVersions,0,SpawnVersions.Length);
            Array.Clear(collisionFragmentCounts,0,collisionFragmentCounts.Length);
            int owner=state.Owner;
            state.CopyBodiesTo(Bodies,owner*MatchConfig.MaxFragments); state.CopyFeedsTo(Pellets);
            Tick=state.Tick; Phase=state.Phase; Result=null;
            SpawnVersions[owner]=state.SpawnVersion; directions[owner]=state.Direction;
            nativePowerRaw[owner]=state.NativePowerRaw;
            respawnAt[owner]=state.RespawnAt; protectionUntil[owner]=state.ProtectionUntil; feedAt[owner]=state.FeedAt;
            humanControlled[owner]=state.HumanControlled; AuthoritativeBallCounts[owner]=state.AuthoritativeBallCount;
            authoritativeBallCountKnown[owner]=state.AuthoritativeBallCountKnown; authoritativeHydrating[owner]=state.AuthoritativeHydrating;
            generation=state.Generation; worldEntityGeneration=state.WorldEntityGeneration; FoodVersion=state.FoodVersion;
            nextBallOrderKey=state.NextBallOrderKey;
            UpdateMass(); centers[owner]=state.Center; movementTargets[owner]=state.MovementTarget;
            PlayerMass[owner]=state.PlayerMass; collisionFragmentCounts[owner]=state.CollisionFragmentCount;
            ownedPredictionOwner=owner; ownedAuthoritativeTick=state.AuthoritativeTick;
            birthStepComplete=false; birthSourcesPrepared=false;
        }
        internal bool StepOwned(PlayerCommand command,int expectedTick)
        { return StepOwned(command,expectedTick,new SimulationActionSource()); }
        internal bool StepOwned(PlayerCommand command,int expectedTick,SimulationActionSource source)
        {
            if(ownedPredictionOwner<0) throw new InvalidOperationException("Not an owned prediction kernel");
            if(expectedTick!=Tick+1) throw new ArgumentException("Owned prediction requires the next exact 40ms tick","expectedTick");
            SimulationStateCodec.ValidateCommand(command);
            int owner=ownedPredictionOwner;
            bool empty=source.SessionGeneration==0;
            if((empty&&(source.SplitActionSequence!=0||source.FeedStreamSequence!=0||source.FeedEmissionOrdinal!=0)) ||
                (!empty&&(!humanControlled[owner]||source.SessionGeneration==uint.MaxValue||source.SplitActionSequence==uint.MaxValue||
                    source.FeedStreamSequence==uint.MaxValue||source.FeedEmissionOrdinal==uint.MaxValue||
                    (command.Split?source.SplitActionSequence==0:source.SplitActionSequence!=0)||
                    (command.Feed&&(source.FeedStreamSequence==0||source.FeedEmissionOrdinal==0))||
                    (source.FeedStreamSequence==0&&source.FeedEmissionOrdinal!=0))))
                throw new ArgumentException("Invalid scoped action source","source");
            // All public inputs are valid before touching a previous trace.
            if(!empty)
            {
                if(birthSources==null) birthSources=new SimulationActionSource[Config.Players];
                Array.Clear(birthSources,0,birthSources.Length); birthSources[owner]=source;
            }
            birthSourcesPrepared=!empty;
            BeginBirthStep();
            try
            {
            if(Phase!=MatchPhase.Playing || !humanControlled[owner] || authoritativeHydrating[owner] || fragmentCounts[owner]==0 ||
                expectedTick-ownedAuthoritativeTick>OwnedSimulationState.MaxLeadSteps || Remaining<=.00001f)
            { CompleteBirthStep(); return false; }
            int feeds=0; for(int i=0;i<Pellets.Length;i++) if(Pellets[i].Active) feeds++;
            if((command.Feed||command.FeedClick) && feeds+fragmentCounts[owner]>OwnedSimulationState.MaxPredictedFeeds)
            { CompleteBirthStep(); return false; }
            Tick=expectedTick;
            for(int i=owner*16;i<(owner+1)*16;i++) if(Bodies[i].Active) Bodies[i].Previous=Bodies[i].Position;
            ApplySteering(owner,command);
            UpdateMovementTargets();
            long actionMilliseconds=(Tick-1L)*40L;
            if(command.Split)
            {
                SplitWithHistoricalTarget(owner,command.HasSplitDirection?command.SplitDirection:directions[owner],command.SplitRatio,
                    command.HasSplitDirection,actionMilliseconds);
                UpdateMass(); UpdateMovementTargets();
            }
            if(command.FeedClick) ExecuteFeedPulseKind(owner,command.FeedClickDirection,command.CenteredFeed||command.TargetRelativeFeed,actionMilliseconds,SimulationBirthKind.FeedClick);
            else if(command.Feed) FeedWithInterval(owner,directions[owner],command.CenteredFeed||command.TargetRelativeFeed,actionMilliseconds,command.FastHeldFeed?MatchConfig.HeldFeedMilliseconds:MatchConfig.LegacyHeldFeedMilliseconds);
            // Share the selected movement/self-merge schedule without AI,
            // food, enemy/virus ingestion, world replenishment or respawn.
            UpdateMass(); UpdateMovementTargets(); MoveSpores();
            if(Config.Interactions==InteractionSchedule.MainPerBallV1)
            {
                MoveMainPlayerBodies(owner,false);ApplyMainPlayerDecay(owner);
            }
            else MoveBodies();
            UpdateMass(); collisionFragmentCounts[owner]=authoritativeBallCountKnown[owner]?AuthoritativeBallCounts[owner]:fragmentCounts[owner];
            CompleteBirthStep();
            return true;
            }
            finally { birthSourcesPrepared=false; }
        }
    }

    // An optional short-horizon local hypothesis. Birth counters are local
    // provisional ordering only: never match them to authoritative entities.
    public sealed class OwnedPredictionSimulation
    {
        private MatchSimulation kernel;
        public int Tick { get { RequireInstalled(); return kernel.Tick; } }
        public int Owner { get { RequireInstalled(); return kernel.ownedOwnerForRead(); } }
        public int PredictedFeedCount { get { RequireInstalled(); return kernel.ownedFeedCountForRead(); } }
        public int PredictedFeedCapacity { get { RequireInstalled(); return kernel.Pellets.Length; } }
        public Body GetBody(int localSlot) { return BodyAt(localSlot); }
        public Body BodyAt(int localSlot)
        {
            RequireInstalled(); if(localSlot<0||localSlot>=16) throw new ArgumentOutOfRangeException("localSlot");
            return kernel.Bodies[Owner*16+localSlot];
        }
        public Pellet PredictedFeedAt(int localSlot)
        {
            RequireInstalled(); if(localSlot<0) throw new ArgumentOutOfRangeException("localSlot");
            int active=0;
            for(int slot=0;slot<kernel.Pellets.Length;slot++)
                if(kernel.Pellets[slot].Active&&active++==localSlot) return kernel.Pellets[slot];
            throw new ArgumentOutOfRangeException("localSlot");
        }
        // Physical slot from this rewind's SimulationBirth.ChildAbsoluteSlot.
        // Inactive slots are returned too; callers must inspect Active/life.
        public Pellet FeedAtSlot(int physicalSlot)
        {
            RequireInstalled(); if(physicalSlot<0||physicalSlot>=kernel.Pellets.Length) throw new ArgumentOutOfRangeException("physicalSlot");
            return kernel.Pellets[physicalSlot];
        }
        public void Install(OwnedSimulationState state)
        {
            if(state==null) throw new ArgumentNullException("state");
            // No live state changes until the full candidate is constructed.
            if(kernel!=null && state.MatchesConfig(kernel.Config)) { kernel.InstallOwnedState(state); return; }
            var candidate=MatchSimulation.CreateOwnedKernel(state); kernel=candidate;
        }
        public bool Step(PlayerCommand command,int expectedTick) { RequireInstalled(); return kernel.StepOwned(command,expectedTick); }
        public bool Step(PlayerCommand command,int expectedTick,SimulationActionSource source)
        { RequireInstalled(); return kernel.StepOwned(command,expectedTick,source); }
        public SimulationActionTrace CaptureActionTrace() { RequireInstalled(); return kernel.CaptureActionTrace(Owner); }
        public void CopyActionTrace(SimulationActionAttempt[] attempts, SimulationBirth[] births,
            out int attemptCount, out int birthCount)
        { RequireInstalled(); kernel.CopyActionTrace(Owner, attempts, births, out attemptCount, out birthCount); }
        public OwnedSimulationState Capture() { RequireInstalled(); return kernel.CaptureOwnedState(Owner); }
        private void RequireInstalled() { if(kernel==null) throw new InvalidOperationException("An authoritative owned baseline is required"); }
    }
    public sealed partial class MatchSimulation
    {
        internal int ownedOwnerForRead() { return ownedPredictionOwner; }
        internal int ownedFeedCountForRead() { int count=0; for(int i=0;i<Pellets.Length;i++) if(Pellets[i].Active) count++; return count; }
    }
}
