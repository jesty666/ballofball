using System;
using System.Collections.Generic;
using Ball.Domain;
using Ball.Network.V1;

namespace Ball.Network
{
    public sealed partial class NetworkOwnedPrediction
    {
        private struct SplitSample { public uint Sequence; public double Time; public V2 Direction; }
        private sealed class ActionVisual
        {
            public V2 Position, Velocity, Correction;
            public double BornAt;
            public double LastUsed;
            public bool Displayed, WasProvisional, ClaimCounted;
        }
        private struct ConfirmedFeed { public ulong Identity, Entity; public int Life; public Pellet Physics; }
        public struct PredictedFeedSample
        {
            public ulong VisualIdentity, EntityId;
            public int LifeGeneration, Color;
            public V2 Position;
            public float Mass;
        }
        private readonly PredictionBirthLedger birthLedger = new PredictionBirthLedger();
        private readonly List<SplitSample> splits = new List<SplitSample>(32);
        private readonly Dictionary<ulong, ActionVisual> actionVisuals = new Dictionary<ulong, ActionVisual>();
        private readonly Dictionary<ulong, ConfirmedFeed> confirmedFeeds = new Dictionary<ulong, ConfirmedFeed>();
        private readonly List<ulong> expiredFeedIdentities = new List<ulong>();
        private readonly HashSet<ulong> retainedActionIdentities=new HashSet<ulong>();
        private readonly List<ulong> expiredVisualIdentities=new List<ulong>();
        private readonly ulong[] replayBodyIdentities = new ulong[16], sampleBodyIdentities = new ulong[16];
        private readonly int[] replayBodyLives = new int[16];
        private readonly SimulationActionAttempt[] replayAttempts = new SimulationActionAttempt[SimulationActionTrace.MaxAttempts];
        private readonly SimulationBirth[] replayBirths = new SimulationBirth[SimulationActionTrace.MaxBirths];
        private ulong[] replayFeedIdentities = Array.Empty<ulong>();
        private int[] replayFeedLives = Array.Empty<int>();
        private PredictedFeedSample[] actionFeedSamples = Array.Empty<PredictedFeedSample>();
        private PlayerCommand verifiedControl;
        private ActionBirthState actionState;
        private bool actionsEnabled;
        private uint actionSpawn, replayFeedStream, replayEmissionOrdinal;
        private uint lastSubmittedSplitSequence;
        private int replaySplitIndex, actionFeedCount;
        private double lastActionPrune;
        public bool ActionPredictionActive { get { return Active && actionsEnabled; } }
        public int PredictedActionFeedCount { get { return ActionPredictionActive ? actionFeedCount : 0; } }
        public int PendingSplitCount { get { return splits.Count; } }
        public long ClaimedActionVisuals { get; private set; }

        private void ResetActions()
        {
            actionsEnabled = false; actionState = null; verifiedControl = new PlayerCommand();
            actionSpawn = replayFeedStream = replayEmissionOrdinal = 0;
            lastSubmittedSplitSequence=0;
            splits.Clear(); actionVisuals.Clear(); confirmedFeeds.Clear(); actionFeedCount = 0;
            Array.Clear(replayBodyIdentities, 0, 16); Array.Clear(sampleBodyIdentities, 0, 16);
            birthLedger.Reset(0);
            ClaimedActionVisuals=0;
            lastActionPrune=0;
        }
        public void Submit(SplitFrame frame, double localSeconds)
        {
            if (!actionsEnabled || frame == null || frame.ActionSeq == 0 || !Finite(localSeconds)) return;
            if(frame.ActionSeq<=lastSubmittedSplitSequence || birthLedger.TryGetSplitAttempt(frame.ActionSeq,out var completed) && completed.IsTerminal) return;
            if (splits.Count != 0 && frame.ActionSeq <= splits[splits.Count - 1].Sequence) return;
            if (splits.Count >= 32) throw new InvalidOperationException("Owned split prediction window exceeded");
            if(!NativeInputCodec.TryDecodeActionDirection(frame,out V2 direction)) return;
            if(frame.CapturedDirection==null&&direction.LengthSquared>1)direction=direction.Normalized;
            lastSubmittedSplitSequence=frame.ActionSeq;
            splits.Add(new SplitSample { Sequence = frame.ActionSeq, Time = localSeconds, Direction = direction });
        }
        private void CaptureActions(ReplicatedScene scene)
        {
            ActionBirthState journal = scene.VerifiedActionBirths;
            if (journal == null)
            { actionsEnabled = false; actionState = null; actionFeedCount = 0; return; }
            uint spawn = (uint)authority.SpawnVersion;
            if (!actionsEnabled || actionSpawn != spawn)
            {
                birthLedger.Reset(spawn); actionVisuals.Clear(); confirmedFeeds.Clear();
                actionFeedCount = 0; actionSpawn = spawn;
                // A new spawn never replays an action issued for the old life.
                if (actionsEnabled) splits.Clear();
            }
            actionsEnabled = true;
            // Claim receipts before assigning identities to newly confirmed
            // cells: a canonical slot is not a provisional birth identity.
            birthLedger.Apply(journal);
            foreach (var sample in controls)
                if (sample.Sequence <= controlWatermark) verifiedControl = sample.Command;
            splits.RemoveAll(sample => birthLedger.TryGetAttempt(ActionBirthKind.Split, sample.Sequence, 0, 0, out var status) && status.IsTerminal);
            for(int index=scene.Config.FoodCount;index<scene.Pellets.Length;index++)
            {
                Pellet pellet=scene.Pellets[index]; ulong entity=(2ul<<32)|(uint)(index+1);
                if(!pellet.Active || !birthLedger.TryGetCanonical(entity,(uint)pellet.LifeGeneration,out ulong identity) ||
                    !birthLedger.TryGetIdentity(identity,out var claim) || claim.IsTerminal) continue;
                // AOI admission can happen after the cumulative receipt was
                // first seen. Reattach by exact entity+life on every commit.
                confirmedFeeds[identity]=new ConfirmedFeed { Identity=identity,Entity=entity,Life=pellet.LifeGeneration,Physics=pellet };
            }
            // A receipt describes its birth frame, not the current life. An
            // absent/dead/reused entity cannot be resurrected by an old receipt.
            expiredFeedIdentities.Clear();
            foreach (var entry in confirmedFeeds)
            {
                var feed = entry.Value; int index = (int)(uint)feed.Entity - 1;
                if ((uint)index >= (uint)scene.Pellets.Length)
                { expiredFeedIdentities.Add(entry.Key); continue; }
                Pellet current = scene.Pellets[index];
                if (!current.Active || current.LifeGeneration != feed.Life) expiredFeedIdentities.Add(entry.Key);
            }
            foreach (ulong identity in expiredFeedIdentities) confirmedFeeds.Remove(identity);
            // Replacing dictionary values while enumerating is not portable
            // across the .NET and Unity Mono collection implementations.
            expiredFeedIdentities.Clear();
            foreach (var entry in confirmedFeeds) expiredFeedIdentities.Add(entry.Key);
            foreach (ulong identity in expiredFeedIdentities)
            {
                var feed = confirmedFeeds[identity]; feed.Physics=scene.Pellets[(int)(uint)feed.Entity-1]; confirmedFeeds[identity]=feed;
            }
            actionState = journal;
        }
        private PlayerCommand InitialReplayCommand()
        {
            var command = authority.NativePowerRaw>=0
                ? new PlayerCommand {KeepLastDirection=true}
                : new PlayerCommand {Direction=authority.Direction};
            if (actionsEnabled)
            { command.Feed=actionState.FeedHeld;command.FastHeldFeed=HeldFeed80; command.CenteredFeed=verifiedControl.CenteredFeed; command.TargetRelativeFeed=verifiedControl.TargetRelativeFeed; }
            return command;
        }
        private void BeginActionReplay()
        {
            if (!actionsEnabled) return;
            EnsureActionFeedStorage(simulation.PredictedFeedCapacity);
            replaySplitIndex=0; replayFeedStream=actionState.FeedStreamSeq; replayEmissionOrdinal=actionState.NextEmissionOrdinal;
            Array.Clear(replayFeedIdentities,0,replayFeedIdentities.Length); Array.Clear(replayFeedLives,0,replayFeedLives.Length);
            for (int slot=0;slot<16;slot++)
            {
                Body body=authority.GetBody(slot); replayBodyLives[slot]=body.Generation;
                replayBodyIdentities[slot]=body.Active ? birthLedger.GetOrCreateCanonical(BodyEntityId(authority.Owner*16+slot),(uint)body.Generation) : 0;
            }
        }
        private void SelectReplayFeedStream(uint stream)
        {
            if (!actionsEnabled || stream==replayFeedStream) return;
            if (stream<replayFeedStream) return;
            replayFeedStream=stream; replayEmissionOrdinal=stream==0?0u:1u;
        }
        private SimulationActionSource PrepareReplayAction(ref PlayerCommand command,double commandTime)
        {
            if (!actionsEnabled) return new SimulationActionSource();
            uint split=0;
            if (replaySplitIndex<splits.Count && splits[replaySplitIndex].Time<=commandTime)
            {
                var pending=splits[replaySplitIndex++]; split=pending.Sequence;
                command.Split=command.HasSplitDirection=true; command.SplitDirection=pending.Direction; command.SplitRatio=.5f;
            }
            // Release controls keep their stream identity but do not emit.
            uint stream=command.Feed?replayFeedStream:0;
            if(stream!=0 && stream<=actionState.FeedStreamSeq && !actionState.FeedHeld) stream=0;
            if (stream==0) command.Feed=false;
            return new SimulationActionSource(sessionGeneration,split,stream,stream==0?0:replayEmissionOrdinal);
        }
        private void CaptureReplayBirths()
        {
            EnsureActionFeedStorage(simulation.PredictedFeedCapacity);
            simulation.CopyActionTrace(replayAttempts,replayBirths,out int attemptCount,out int birthCount);
            for (int n=0;n<birthCount;n++)
            {
                SimulationBirth birth=replayBirths[n]; int parent=birth.ParentAbsoluteSlot-authority.Owner*16;
                if (parent<0 || parent>=16 || replayBodyLives[parent]!=birth.ParentLifeGeneration)
                    throw new InvalidOperationException("Predicted birth has no scoped parent identity");
                if(replayBodyIdentities[parent]==0) continue;
                ulong identity=birth.Kind==SimulationBirthKind.Split
                    ? birthLedger.PredictSplit(birth.Source.SplitActionSequence,replayBodyIdentities[parent])
                    : birthLedger.PredictFeed(birth.Source.FeedStreamSequence,birth.Source.FeedEmissionOrdinal,replayBodyIdentities[parent]);
                if(identity!=0) Visual(identity,birth.ActionClockMilliseconds/1000.0);
                if (birth.Kind==SimulationBirthKind.Split)
                { int slot=birth.ChildAbsoluteSlot-authority.Owner*16; replayBodyIdentities[slot]=identity; replayBodyLives[slot]=birth.ChildLifeGeneration; }
                else
                { replayFeedIdentities[birth.ChildAbsoluteSlot]=identity; replayFeedLives[birth.ChildAbsoluteSlot]=birth.ChildLifeGeneration; }
            }
            bool feedPulseOpened=false;
            for(int n=0;n<attemptCount;n++) if(replayAttempts[n].FeedPulseOpened) feedPulseOpened=true;
            if (feedPulseOpened)
            {
                if (replayEmissionOrdinal>=uint.MaxValue-1) throw new InvalidOperationException("Predicted emission sequence exceeded");
                replayEmissionOrdinal++;
            }
        }
        private bool ReplayBodyVisible(int slot,Body body)
        {
            if (!body.Active || replayBodyIdentities[slot]==0 || body.Generation!=replayBodyLives[slot]) return false;
            return !birthLedger.TryGetIdentity(replayBodyIdentities[slot],out var identity) || !identity.IsTerminal;
        }
        private ActionVisual Visual(ulong identity,double bornAt)
        {
            if (!actionVisuals.TryGetValue(identity,out var visual))
            {
                if (actionVisuals.Count>=4096) throw new InvalidOperationException("Owned visual identity window exceeded");
                bool provisional=birthLedger.TryGetIdentity(identity,out var initial) && !initial.IsClaimed;
                actionVisuals.Add(identity,visual=new ActionVisual { BornAt=bornAt,WasProvisional=provisional });
            }
            if(visual.WasProvisional && !visual.ClaimCounted && birthLedger.TryGetIdentity(identity,out var claim) && claim.IsClaimed)
            { visual.ClaimCounted=true; ClaimedActionVisuals++; }
            visual.LastUsed=renderTime;
            return visual;
        }
        private Body SampleActionBody(int slot,Body body,V2 position,V2 velocity,double elapsed,bool wasSampling)
        {
            ulong identity=body.Active?replayBodyIdentities[slot]:0; sampleBodyIdentities[slot]=identity;
            if (identity==0) return body;
            var visual=Visual(identity,authority.Tick*.04);
            body.Position=SmoothAction(visual,position,velocity,elapsed,wasSampling); body.Previous=body.Position; body.Velocity=velocity;
            return body;
        }
        private V2 SmoothAction(ActionVisual visual,V2 position,V2 velocity,double elapsed,bool wasSampling)
        {
            if (reconcile && wasSampling && visual.Displayed)
            {
                V2 error=visual.Position+visual.Velocity*(float)elapsed-position;
                visual.Correction=error.LengthSquared<=16?error:new V2();
            }
            else if (!wasSampling || !visual.Displayed) visual.Correction=new V2();
            float distance=visual.Correction.Length,settle=(float)(elapsed*Math.Max(.5,velocity.Length*.25));
            visual.Correction=settle>=distance?new V2():visual.Correction*((distance-settle)/distance);
            visual.Position=position+visual.Correction; visual.Velocity=velocity; visual.Displayed=true;
            return visual.Position;
        }
        private void SampleActionFeeds(int steps,float alpha,int confirmedSteps,float confirmedAlpha,double elapsed,bool wasSampling)
        {
            EnsureActionFeedStorage(simulation.PredictedFeedCapacity + confirmedFeeds.Count);
            actionFeedCount=0;
            for (int slot=0;slot<simulation.PredictedFeedCapacity;slot++)
            {
                Pellet feed=simulation.FeedAtSlot(slot); ulong identity=replayFeedIdentities[slot];
                if (!feed.Active || identity==0 || feed.LifeGeneration!=replayFeedLives[slot] ||
                    birthLedger.TryGetIdentity(identity,out var claim) && claim.IsTerminal) continue;
                V2 position=feed.Previous+(feed.Position-feed.Previous)*alpha;
                AppendFeed(identity,0,feed.LifeGeneration,feed,position,elapsed,wasSampling);
            }
            foreach (var pair in confirmedFeeds)
            {
                ConfirmedFeed confirmed=pair.Value; Pellet feed=confirmed.Physics;
                for (int n=0;n<confirmedSteps;n++) feed=MatchSimulation.StepProjectile(feed,authority.FeedStopsAtBoundary);
                V2 position=confirmedSteps==0?feed.Position:feed.Previous+(feed.Position-feed.Previous)*confirmedAlpha;
                AppendFeed(confirmed.Identity,confirmed.Entity,confirmed.Life,feed,position,elapsed,wasSampling);
            }
            PruneActionHistory();
        }
        private void PruneActionHistory()
        {
            if(renderTime-lastActionPrune<.5 && birthLedger.EntryCount<3000) return;
            lastActionPrune=renderTime;
            retainedActionIdentities.Clear(); expiredVisualIdentities.Clear();
            for(int n=0;n<16;n++) if(sampleBodyIdentities[n]!=0) retainedActionIdentities.Add(sampleBodyIdentities[n]);
            for(int n=0;n<16;n++)
            {
                Body body=authority.GetBody(n);
                if(body.Active && birthLedger.TryGetCanonical(BodyEntityId(authority.Owner*16+n),(uint)body.Generation,out ulong identity))
                    retainedActionIdentities.Add(identity);
            }
            for(int n=0;n<actionFeedCount;n++) retainedActionIdentities.Add(actionFeedSamples[n].VisualIdentity);
            foreach(var pair in actionVisuals)
            {
                if(renderTime-pair.Value.LastUsed<=2) retainedActionIdentities.Add(pair.Key);
                else expiredVisualIdentities.Add(pair.Key);
            }
            foreach(ulong identity in expiredVisualIdentities) actionVisuals.Remove(identity);
            birthLedger.Prune(actionState.ReceiptFloor,retainedActionIdentities);
        }
        private void AppendFeed(ulong identity,ulong entity,int life,Pellet feed,V2 position,double elapsed,bool wasSampling)
        {
            if (actionFeedCount>=actionFeedSamples.Length) throw new InvalidOperationException("Owned feed presentation capacity exceeded");
            var visual=Visual(identity,authority.Tick*.04);
            actionFeedSamples[actionFeedCount++]=new PredictedFeedSample { VisualIdentity=identity,EntityId=entity,
                LifeGeneration=life,Position=SmoothAction(visual,position,feed.Velocity,elapsed,wasSampling),Mass=feed.Mass,Color=feed.Color };
        }
        private void EnsureActionFeedStorage(int requested)
        {
            if (requested < 1) requested = 1;
            int capacity = replayFeedIdentities.Length;
            if (capacity < requested)
            {
                capacity = Math.Max(128, capacity);
                while (capacity < requested)
                {
                    int next = capacity < 1024 ? capacity * 2 : capacity + Math.Max(128, capacity / 2);
                    if (next <= capacity) { capacity = requested; break; }
                    capacity = next;
                }
                Array.Resize(ref replayFeedIdentities, capacity);
                Array.Resize(ref replayFeedLives, capacity);
            }
            if (actionFeedSamples.Length < requested)
            {
                int sampleCapacity = Math.Max(actionFeedSamples.Length, 128);
                while (sampleCapacity < requested)
                {
                    int next = sampleCapacity < 1024 ? sampleCapacity * 2 : sampleCapacity + Math.Max(128, sampleCapacity / 2);
                    if (next <= sampleCapacity) { sampleCapacity = requested; break; }
                    sampleCapacity = next;
                }
                Array.Resize(ref actionFeedSamples, sampleCapacity);
            }
        }
        public PredictedFeedSample ActionFeedSample(int index)
        { if (!ActionPredictionActive || index<0 || index>=actionFeedCount) throw new ArgumentOutOfRangeException("index"); return actionFeedSamples[index]; }
        public bool SuppressesBufferedFeed(int absolutePelletSlot,int life)
        {
            return ActionPredictionActive && birthLedger.TryGetCanonical((2ul<<32)|(uint)(absolutePelletSlot+1),(uint)life,out _);
        }
        public ulong BodyVisualIdentity(int absoluteSlot)
        { return ActionPredictionActive && ControlsSlot(absoluteSlot)?sampleBodyIdentities[absoluteSlot-authority.Owner*16]:0; }
        public ulong CanonicalBodyVisualIdentity(int absoluteSlot,int life)
        { return actionsEnabled && birthLedger.TryGetCanonical(BodyEntityId(absoluteSlot),(uint)life,out ulong identity)?identity:0; }
        public bool BridgeActionFeedFromRendered(ulong identity,int life,V2 renderedPosition)
        {
            if(!ActionPredictionActive || !Finite(renderedPosition.X) || !Finite(renderedPosition.Y)) return false;
            for(int n=0;n<actionFeedCount;n++)
            {
                var sample=actionFeedSamples[n]; if(sample.VisualIdentity!=identity || sample.LifeGeneration!=life) continue;
                V2 error=renderedPosition-sample.Position;
                if(error.LengthSquared>16 || !actionVisuals.TryGetValue(identity,out var visual) || (visual.Correction+error).LengthSquared>16) return false;
                visual.Correction+=error; visual.Position=renderedPosition;
                sample.Position=renderedPosition; actionFeedSamples[n]=sample; return true;
            }
            return false;
        }
        private double ActionBodyBirthTime(int slot)
        { return sampleBodyIdentities[slot]!=0 && actionVisuals.TryGetValue(sampleBodyIdentities[slot],out var visual)?visual.BornAt:-1; }
        private static ulong BodyEntityId(int absoluteSlot) { return (1ul<<32)|(uint)(absoluteSlot+1); }
    }
}
