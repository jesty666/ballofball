using System;
using Ball.Domain;

namespace Ball.Network
{
    // A presentation-only server-time history. Canonical state and ACK timing
    // stay in ReplicatedScene; packet arrival never restarts motion playback.
    public sealed class NetworkPresentation
    {
        public const int SnapshotCapacity = 16;
        public const double BaseBufferSeconds = .08;
        public const double MaxBufferSeconds = .16;
        public const double MaxExtrapolationSeconds = .06;
        public const double MaxOwnedLeadSeconds = .04;
        private const float TeleportDistance = 4f;
        private struct Pose
        {
            public V2 Position, Velocity;
            public uint Epoch, LifeGeneration;
            public float Mass;
            public int Color, Owner, SpawnVersion;
            public double BornAt;
            public bool Active;
        }
        public struct FeedPresentationSample
        {
            public V2 Position;
            public float Mass;
            public int Color, LifeGeneration, ProducerSlot;
            public uint Epoch;
        }
        public struct BodyPresentationSample
        {
            public ulong VisualIdentity;
            public V2 Position, Velocity;
            public float Mass;
            public int Owner, SpawnVersion, LifeGeneration;
            public uint Epoch;
            public double BornAt;
        }
        private struct Slot
        {
            public V2 Anchor, Correction;
            public double BornAt;
            public uint Generation, Epoch;
            public int SpawnVersion;
            public bool Active;
        }
        private sealed class Snapshot
        {
            public double Time;
            public Pose[] Poses;
        }
        private struct LatestMotion
        {
            public V2 NetPosition, Current;
            public uint Epoch;
        }
        private readonly Snapshot[] snapshots = new Snapshot[SnapshotCapacity];
        private Snapshot feedPast, feedFuture;
        private double feedSelectionTime = double.NaN;
        private uint feedSelectionState;
        private Snapshot ownedBodyPast, ownedBodyFuture;
        private double ownedBodySelectionTime = double.NaN;
        private uint ownedBodySelectionState;
        private Slot[] slots;
        private LatestMotion[] latestMotions;
        private V2[] recoveryOrigins;
        private uint[] recoveryEpochs;
        private readonly V2[] ownedCorrections = new V2[16];
        private readonly V2[] ownedRecoveryOrigins = new V2[16];
        private readonly uint[] ownedRecoveryEpochs = new uint[16];
        private readonly uint[] ownedCorrectionEpochs = new uint[16];
        private V2[] bodyCorrections, bodyRecoveryOrigins;
        private uint[] bodyCorrectionEpochs, bodyRecoveryEpochs;
        private V2[] feedCorrections = Array.Empty<V2>(), feedRecoveryOrigins = Array.Empty<V2>();
        private uint[] feedCorrectionEpochs = Array.Empty<uint>(), feedRecoveryEpochs = Array.Empty<uint>();
        private int start, count, bodyCount, feedCount, virusCount;
        private string roomId;
        private uint roomGeneration, sessionGeneration, subscriptionGeneration, baselineId, stateId;
        private uint epochSerial;
        private int observedSlot, controlledSlot;
        private double lastArrival, lastAdvance, jitter, desiredBuffer = BaseBufferSeconds;
        private bool initialized, presented;

        public bool UseLatestOrdinary2D { get; }
        public NetworkPresentation() : this(false) { }
        public NetworkPresentation(bool useLatestOrdinary2D)
        { UseLatestOrdinary2D = useLatestOrdinary2D; }

        public double RenderServerTimeSeconds { get; private set; }
        public double EstimatedServerTimeSeconds { get; private set; }
        public double LatestServerTimeSeconds { get; private set; }
        public double BufferDelaySeconds { get; private set; } = BaseBufferSeconds;
        // Move the playhead along the recorded trajectory, rather than adding
        // a latest-velocity vector to an older pose. Keep at least half of the
        // initial buffer: owned motion must still absorb packet jitter.
        public double OwnLeadSeconds { get { return MaxOwnedLeadSeconds; } }
        public double OwnedRenderServerTimeSeconds { get { return RenderServerTimeSeconds + OwnLeadSeconds; } }
        public double ExtrapolationSeconds { get { return UseLatestOrdinary2D
            ? Math.Max(0, RenderServerTimeSeconds - LatestServerTimeSeconds)
            : Math.Min(MaxExtrapolationSeconds, Math.Max(0, RenderServerTimeSeconds - LatestServerTimeSeconds)); } }
        public double RenderClockRate { get; private set; } = 1;
        public int BufferedSnapshotCount { get { return count; } }
        public long RecoveryCorrections { get; private set; }
        public long TeleportResets { get; private set; }

        public void Reset()
        {
            initialized = presented = false; start = count = 0; stateId = 0;
            jitter = 0; desiredBuffer = BufferDelaySeconds = BaseBufferSeconds;
            RenderServerTimeSeconds = EstimatedServerTimeSeconds = LatestServerTimeSeconds = 0;
            RenderClockRate = 1; RecoveryCorrections = TeleportResets = 0;
            if (slots != null) Array.Clear(slots, 0, slots.Length);
            if (latestMotions != null) Array.Clear(latestMotions, 0, latestMotions.Length);
            Array.Clear(ownedCorrections, 0, ownedCorrections.Length);
            Array.Clear(ownedCorrectionEpochs, 0, ownedCorrectionEpochs.Length);
            if (bodyCorrections != null) Array.Clear(bodyCorrections, 0, bodyCorrections.Length);
            if (bodyCorrectionEpochs != null) Array.Clear(bodyCorrectionEpochs, 0, bodyCorrectionEpochs.Length);
            Array.Clear(feedCorrections, 0, feedCorrections.Length);
            Array.Clear(feedCorrectionEpochs, 0, feedCorrectionEpochs.Length);
            feedPast = feedFuture = null; feedSelectionTime = double.NaN;
            ownedBodyPast = ownedBodyFuture = null; ownedBodySelectionTime = double.NaN;
        }

        // Called for every verified commit, including multiple commits in one
        // Pump. Otherwise a hidden/re-entered entity could reuse its old epoch.
        public void Capture(ReplicatedScene scene, double localArrivalSeconds)
        {
            if (scene == null || !scene.Ready || !Finite(localArrivalSeconds)) return;
            int feeds = scene.Pellets.Length - scene.Config.FoodCount;
            if (SameScope(scene) && feeds >= feedCount && scene.Viruses.Length >= virusCount &&
                (UseLatestOrdinary2D || scene.Config.VirusCapacity == VirusCapacityPolicy.ExpandBlocks64V1))
            {
                if (feeds > feedCount) GrowFeedStorage(feeds);
                if (scene.Viruses.Length > virusCount) GrowVirusStorage(scene.Viruses.Length);
            }
            if (!SameIdentity(scene))
            {
                Reset(); EnsureStorage(scene.Bodies.Length, scene.Pellets.Length - scene.Config.FoodCount, scene.Viruses.Length);
                roomId = scene.RoomId; roomGeneration = scene.RoomGeneration;
                sessionGeneration = scene.SessionGeneration; subscriptionGeneration = scene.SubscriptionGeneration;
                baselineId = scene.BaselineId; observedSlot = scene.ObservedSlot; controlledSlot = scene.ControlledSlot;
            }
            if (initialized && scene.StateId <= stateId) return;
            double serverTime = scene.ServerTick * .04;
            if (initialized && serverTime < LatestServerTimeSeconds) return;
            bool recover = initialized && RenderServerTimeSeconds > LatestServerTimeSeconds + .000001;
            bool recoverOwned = initialized && controlledSlot >= 0 && OwnedRenderServerTimeSeconds > LatestServerTimeSeconds + .000001;
            if (recover)
                for (int i = 0; i < slots.Length; i++)
                {
                    if (UsesLatestMotion(i)) continue;
                    if (i >= bodyCount && i < bodyCount + feedCount) continue;
                    recoveryEpochs[i] = slots[i].Active ? slots[i].Epoch : 0;
                    if (slots[i].Active) recoveryOrigins[i] = Sample(i) + slots[i].Correction;
                }
            if (recover && !UseLatestOrdinary2D)
                for (int n = 0; n < feedCount; n++)
                {
                    Pose pose; V2 point;
                    bool visible = RawFeedSample(n, out pose, out point);
                    feedRecoveryEpochs[n] = visible ? pose.Epoch : 0;
                    if (visible) feedRecoveryOrigins[n] = point + (feedCorrectionEpochs[n] == pose.Epoch ? feedCorrections[n] : new V2());
                }
            if (recoverOwned)
                for (int n = 0; n < 16; n++)
                {
                    int i = controlledSlot * 16 + n;
                    Pose pose; V2 point;
                    bool visible = RawBodySample(i, true, out pose, out point);
                    ownedRecoveryEpochs[n] = visible ? pose.Epoch : 0;
                    if (visible) ownedRecoveryOrigins[n] = point + (ownedCorrectionEpochs[n] == pose.Epoch ? ownedCorrections[n] : new V2());
                }
            if (recover)
                for (int i = 0; i < bodyCount; i++)
                {
                    if (UsesLatestMotion(i)) continue;
                    Pose pose; V2 point;
                    bool visible = RawBodySample(i, false, out pose, out point);
                    bodyRecoveryEpochs[i] = visible ? pose.Epoch : 0;
                    if (visible) bodyRecoveryOrigins[i] = point + (bodyCorrectionEpochs[i] == pose.Epoch ? bodyCorrections[i] : new V2());
                }
            if (!initialized)
            {
                initialized = true; lastAdvance = localArrivalSeconds;
                EstimatedServerTimeSeconds = serverTime;
                RenderServerTimeSeconds = serverTime - BaseBufferSeconds;
            }
            else
            {
                // Compare arrival spacing with server spacing: both skipped
                // ticks and a slow server are different from network jitter.
                double spacingError = Math.Abs((localArrivalSeconds - lastArrival) - (serverTime - LatestServerTimeSeconds));
                jitter += .1 * (Math.Min(.2, spacingError) - jitter);
                desiredBuffer = Clamp(BaseBufferSeconds + 2 * jitter, BaseBufferSeconds, MaxBufferSeconds);
                // A baseline and several queued deltas can arrive before the
                // first draw. Start at the latest verified time in that batch
                // rather than spending seconds slewing from a stale baseline.
                if (!presented)
                {
                    EstimatedServerTimeSeconds = serverTime;
                    RenderServerTimeSeconds = serverTime - BufferDelaySeconds;
                    lastAdvance = localArrivalSeconds;
                }
            }
            var previousSnapshot = count == 0 ? null : snapshots[(start + count - 1) % SnapshotCapacity];
            double previousTime = LatestServerTimeSeconds;
            lastArrival = localArrivalSeconds; LatestServerTimeSeconds = serverTime; stateId = scene.StateId;
            int target;
            if (count != 0 && snapshots[(start + count - 1) % SnapshotCapacity].Time == serverTime)
                target = (start + count - 1) % SnapshotCapacity;
            else if (count < SnapshotCapacity) target = (start + count++) % SnapshotCapacity;
            else { target = start; start = (start + 1) % SnapshotCapacity; }
            var snapshot = snapshots[target]; snapshot.Time = serverTime;
            for (int i = 0; i < bodyCount; i++)
            {
                var body = scene.Bodies[i];
                int spawn = body.Owner >= 0 && body.Owner < scene.SpawnVersions.Length ? scene.SpawnVersions[body.Owner] : 0;
                CapturePose(snapshot, previousSnapshot, previousTime, i, body.Position, body.Velocity, body.Active, (uint)body.Generation, spawn, serverTime, body.Mass, 0, body.Owner);
            }
            for (int i = 0; i < feedCount; i++)
            {
                var feed = scene.Pellets[scene.Config.FoodCount + i];
                // Main FixedScene advances feeds once with the full 40ms dt.
                // Their velocity is already in world units per second. The
                // old half-speed conversion belonged to the double qcore path.
                CapturePose(snapshot, previousSnapshot, previousTime, bodyCount + i, feed.Position, feed.Velocity, feed.Active, (uint)feed.LifeGeneration, 0, serverTime, feed.Mass, feed.Color,
                    scene.FeedProducerSlots[i]);
            }
            for (int i = 0; i < virusCount; i++)
                CapturePose(snapshot, previousSnapshot, previousTime, bodyCount + feedCount + i, scene.Viruses[i], scene.VirusVelocity[i],
                    scene.VirusActive[i], scene.VirusLifeGeneration(i), 0, serverTime);
            // Cosmetic centers follow the selected remote presentation mode.
            // They have no velocity field and are never physics bodies.
            for (int owner = 0; owner < bodyCount / 16; owner++)
            {
                V2 position;
                bool active = scene.TryGetCompassLocation(owner, out position);
                CapturePose(snapshot, previousSnapshot, previousTime, bodyCount + feedCount + virusCount + owner,
                    position, default, active, (uint)scene.SpawnVersions[owner], scene.SpawnVersions[owner], serverTime);
            }
            if (recover)
                for (int i = 0; i < slots.Length; i++)
                {
                    if (UsesLatestMotion(i)) continue;
                    if (i >= bodyCount && i < bodyCount + feedCount) continue;
                    var slot = slots[i];
                    if (!slot.Active || slot.Epoch != recoveryEpochs[i]) continue;
                    V2 error = recoveryOrigins[i] - Sample(i);
                    if (error.LengthSquared > TeleportDistance * TeleportDistance)
                    {
                        // A real relocation must not drag across the arena.
                        // Its new anchor also excludes all retained old poses.
                        slot.Epoch = NextEpoch(); slot.Anchor = snapshot.Poses[i].Position; slot.BornAt = serverTime;
                        slot.Correction = new V2(); slots[i] = slot;
                        var pose = snapshot.Poses[i]; pose.Epoch = slot.Epoch; pose.BornAt = serverTime; snapshot.Poses[i] = pose;
                        TeleportResets++;
                    }
                    else
                    {
                        slot.Correction = error; slots[i] = slot;
                        if (error.LengthSquared > .00000001f) RecoveryCorrections++;
                    }
                }
            if (recover && !UseLatestOrdinary2D)
                for (int n = 0; n < feedCount; n++)
                {
                    Pose pose; V2 point;
                    if (feedRecoveryEpochs[n] == 0 || !RawFeedSample(n, out pose, out point) || pose.Epoch != feedRecoveryEpochs[n]) continue;
                    V2 error = feedRecoveryOrigins[n] - point;
                    feedCorrectionEpochs[n] = pose.Epoch;
                    feedCorrections[n] = error.LengthSquared <= TeleportDistance * TeleportDistance ? error : new V2();
                    if (feedCorrections[n].LengthSquared > .00000001f) RecoveryCorrections++;
                }
            if (recoverOwned)
                for (int n = 0; n < 16; n++)
                {
                    int i = controlledSlot * 16 + n;
                    Pose pose; V2 point;
                    if (ownedRecoveryEpochs[n] == 0 || !RawBodySample(i, true, out pose, out point) || pose.Epoch != ownedRecoveryEpochs[n]) continue;
                    V2 error = ownedRecoveryOrigins[n] - point;
                    // An actual relocation already starts an epoch above.
                    // Do not retain a screen-sized correction across it.
                    ownedCorrections[n] = error.LengthSquared <= TeleportDistance * TeleportDistance ? error : new V2();
                    ownedCorrectionEpochs[n] = pose.Epoch;
                    if (ownedCorrections[n].LengthSquared > .00000001f) RecoveryCorrections++;
                }
            if (recover)
                for (int i = 0; i < bodyCount; i++)
                {
                    if (UsesLatestMotion(i)) continue;
                    Pose pose; V2 point;
                    if (bodyRecoveryEpochs[i] == 0 || !RawBodySample(i, false, out pose, out point) || pose.Epoch != bodyRecoveryEpochs[i]) continue;
                    V2 error = bodyRecoveryOrigins[i] - point;
                    bodyCorrections[i] = error.LengthSquared <= TeleportDistance * TeleportDistance ? error : new V2();
                    bodyCorrectionEpochs[i] = pose.Epoch;
                    if (bodyCorrections[i].LengthSquared > .00000001f) RecoveryCorrections++;
                }
        }

        public void Advance(double localNowSeconds)
        {
            if (!initialized || !Finite(localNowSeconds) || localNowSeconds <= lastAdvance) return;
            double elapsed = localNowSeconds - lastAdvance; lastAdvance = localNowSeconds;
            // Keep time advancing during a lost-packet run. Only pose
            // extrapolation is capped; recovery cannot leave the clock seconds behind.
            EstimatedServerTimeSeconds += elapsed;
            double estimateTarget = LatestServerTimeSeconds + Math.Max(0, localNowSeconds - lastArrival);
            EstimatedServerTimeSeconds += Clamp(estimateTarget - EstimatedServerTimeSeconds, -.02 * elapsed, .02 * elapsed);
            double bufferRate = desiredBuffer > BufferDelaySeconds ? .04 : .005;
            BufferDelaySeconds += Clamp(desiredBuffer - BufferDelaySeconds, -bufferRate * elapsed, bufferRate * elapsed);
            double error = EstimatedServerTimeSeconds - BufferDelaySeconds - (RenderServerTimeSeconds + elapsed);
            RenderClockRate = 1 + Clamp(Math.Abs(error) < .001 ? 0 : error * 4, -.1, .1);
            RenderServerTimeSeconds += elapsed * RenderClockRate;
            if (UseLatestOrdinary2D) AdvanceLatestMotions(elapsed);
            for (int i = 0; i < slots.Length; i++)
            {
                if (UsesLatestMotion(i)) continue;
                if (i >= bodyCount && i < bodyCount + feedCount) continue;
                var slot = slots[i];
                if (!slot.Active || slot.Correction.LengthSquared == 0) continue;
                var latest = snapshots[(start + count - 1) % SnapshotCapacity].Poses[i];
                // At most a quarter of motion speed (with a small stationary
                // floor) is used to settle a late-packet position error.
                float distance = slot.Correction.Length;
                float step = (float)(elapsed * Math.Max(.25, latest.Velocity.Length * .25));
                slot.Correction = step >= distance ? new V2() : slot.Correction * ((distance - step) / distance);
                slots[i] = slot;
            }
            if (!UseLatestOrdinary2D) for (int n = 0; n < feedCount; n++)
            {
                if (feedCorrections[n].LengthSquared == 0) continue;
                Pose pose; V2 point;
                if (!RawFeedSample(n, out pose, out point) || pose.Epoch != feedCorrectionEpochs[n]) continue;
                float distance = feedCorrections[n].Length;
                float step = (float)(elapsed * Math.Max(.25, pose.Velocity.Length * .25));
                feedCorrections[n] = step >= distance ? new V2() : feedCorrections[n] * ((distance - step) / distance);
            }
            if (controlledSlot >= 0)
                for (int n = 0; n < 16; n++)
                {
                    int i = controlledSlot * 16 + n;
                    if (ownedCorrections[n].LengthSquared == 0) continue;
                    Pose pose; V2 point;
                    if (!RawBodySample(i, true, out pose, out point) || pose.Epoch != ownedCorrectionEpochs[n]) continue;
                    float speed = pose.Velocity.Length;
                    float distance = ownedCorrections[n].Length;
                    float step = (float)(elapsed * Math.Max(.25, speed * .25));
                    ownedCorrections[n] = step >= distance ? new V2() : ownedCorrections[n] * ((distance - step) / distance);
                }
            for (int i = 0; i < bodyCount; i++)
            {
                if (UsesLatestMotion(i)) continue;
                if (bodyCorrections[i].LengthSquared == 0) continue;
                Pose pose; V2 point;
                if (!RawBodySample(i, false, out pose, out point) || pose.Epoch != bodyCorrectionEpochs[i]) continue;
                float distance = bodyCorrections[i].Length;
                float step = (float)(elapsed * Math.Max(.25, pose.Velocity.Length * .25));
                bodyCorrections[i] = step >= distance ? new V2() : bodyCorrections[i] * ((distance - step) / distance);
            }
        }

        // Observe the latest remote score without declaring a rendered frame
        // or moving either presentation playhead during a batch of commits.
        public bool TryCommittedBodySample(int index,out BodyPresentationSample sample)
        {
            sample=new BodyPresentationSample();
            if(!initialized||index<0||index>=bodyCount||!UsesLatestMotion(index))return false;
            var pose=snapshots[(start+count-1)%SnapshotCapacity].Poses[index];
            if(!pose.Active)return false;
            sample=new BodyPresentationSample { Mass=pose.Mass,Owner=pose.Owner,SpawnVersion=pose.SpawnVersion,
                LifeGeneration=(int)pose.LifeGeneration,Epoch=pose.Epoch,BornAt=pose.BornAt,
                Position=pose.Position,Velocity=pose.Velocity };
            return true;
        }

        public bool TryBodySample(int index, bool useOwnedTime, out BodyPresentationSample sample)
        {
            sample = new BodyPresentationSample();
            if (!initialized || index < 0 || index >= bodyCount) return false;
            presented = true;
            useOwnedTime = useOwnedTime && controlledSlot >= 0 && index / 16 == controlledSlot;
            Pose pose; V2 position;
            if (!RawBodySample(index, useOwnedTime, out pose, out position)) return false;
            V2 correction = useOwnedTime
                ? (ownedCorrectionEpochs[index % 16] == pose.Epoch ? ownedCorrections[index % 16] : new V2())
                : (!UsesLatestMotion(index) && bodyCorrectionEpochs[index] == pose.Epoch ? bodyCorrections[index] : new V2());
            sample = new BodyPresentationSample { Position = Bound(position + correction), Velocity = pose.Velocity,
                Mass = pose.Mass, Owner = pose.Owner, SpawnVersion = pose.SpawnVersion,
                LifeGeneration = (int)pose.LifeGeneration, Epoch = pose.Epoch, BornAt = pose.BornAt };
            return true;
        }
        // The renderer supplies its actual last submitted position when a
        // same-life owned prediction falls back to buffered authority.
        public bool BridgeOwnedFromRendered(int index, int lifeGeneration, V2 renderedPosition)
        {
            if (!initialized || index < controlledSlot * 16 || index >= (controlledSlot + 1) * 16 ||
                !Finite(renderedPosition.X) || !Finite(renderedPosition.Y)) return false;
            Pose pose; V2 position;
            if (!RawBodySample(index, true, out pose, out position) || pose.LifeGeneration != lifeGeneration) return false;
            V2 error = renderedPosition - position;
            if (error.LengthSquared > TeleportDistance * TeleportDistance) return false;
            ownedCorrections[index % 16] = error; ownedCorrectionEpochs[index % 16] = pose.Epoch;
            return true;
        }

        private bool RawBodySample(int index, bool owned, out Pose pose, out V2 position)
        {
            if (UsesLatestMotion(index)) return TryLatestSample(index, out pose, out position);
            double time = owned ? OwnedRenderServerTimeSeconds : RenderServerTimeSeconds;
            Snapshot past, future;
            if (owned)
            {
                if (ownedBodySelectionState != stateId || ownedBodySelectionTime != time)
                {
                    ownedBodySelectionState = stateId; ownedBodySelectionTime = time;
                    ownedBodyPast = ownedBodyFuture = null;
                    for (int n = 0; n < count; n++)
                    {
                        var candidate = snapshots[(start + n) % SnapshotCapacity];
                        if (candidate.Time <= time) ownedBodyPast = candidate;
                        else { ownedBodyFuture = candidate; break; }
                    }
                }
                past = ownedBodyPast; future = ownedBodyFuture;
            }
            else { SelectFeedSnapshots(); past = feedPast; future = feedFuture; }
            pose = new Pose(); position = new V2();
            if (past == null || !past.Poses[index].Active) return false;
            pose = past.Poses[index]; position = pose.Position;
            if (future != null)
            {
                var next = future.Poses[index];
                if (next.Active && next.Epoch == pose.Epoch && next.LifeGeneration == pose.LifeGeneration)
                {
                    float alpha = (float)((time - past.Time) / (future.Time - past.Time));
                    position += (next.Position - position) * alpha;
                    return true;
                }
            }
            position = Bound(position + pose.Velocity * (float)Math.Min(MaxExtrapolationSeconds, Math.Max(0, time - past.Time)));
            return true;
        }

        public V2 BodyPosition(int index, Body authority)
        {
            return Position(index, authority.Position, authority.Active, (uint)authority.Generation);
        }
        public V2 OwnedBodyPosition(int index, Body authority)
        {
            if (!initialized || controlledSlot < 0 || index / 16 != controlledSlot ||
                index < 0 || index >= bodyCount || !authority.Active || !slots[index].Active ||
                slots[index].Generation != (uint)authority.Generation) return BodyPosition(index, authority);
            presented = true;
            return Bound(Sample(index, OwnedRenderServerTimeSeconds) + ownedCorrections[index % 16]);
        }

        public uint BodyEpoch(int index)
        {
            return initialized && index >= 0 && index < bodyCount && slots[index].Active ? slots[index].Epoch : 0;
        }
        public bool TryFeedSample(int dynamicFeedIndex, out FeedPresentationSample sample)
        {
            sample = new FeedPresentationSample();
            if (!initialized || dynamicFeedIndex < 0 || dynamicFeedIndex >= feedCount) return false;
            presented = true;
            Pose pose; V2 point;
            if (!RawFeedSample(dynamicFeedIndex, out pose, out point)) return false;
            sample = new FeedPresentationSample { Position = Bound(point + (!UseLatestOrdinary2D && feedCorrectionEpochs[dynamicFeedIndex] == pose.Epoch ?
                feedCorrections[dynamicFeedIndex] : new V2())), Mass = pose.Mass, Color = pose.Color,
                LifeGeneration = (int)pose.LifeGeneration, Epoch = pose.Epoch, ProducerSlot = pose.Owner };
            return true;
        }
        public bool BridgeFeedFromRendered(int dynamicFeedIndex,int lifeGeneration,V2 renderedPosition)
        {
            if(!initialized || dynamicFeedIndex<0 || dynamicFeedIndex>=feedCount ||
                !Finite(renderedPosition.X) || !Finite(renderedPosition.Y)) return false;
            Pose pose; V2 point;
            if(!RawFeedSample(dynamicFeedIndex,out pose,out point) || pose.LifeGeneration!=lifeGeneration) return false;
            V2 error=renderedPosition-point;
            if(error.LengthSquared>TeleportDistance*TeleportDistance) return false;
            if(UseLatestOrdinary2D)
            {
                var motion=latestMotions[bodyCount+dynamicFeedIndex];
                motion.Current=renderedPosition;latestMotions[bodyCount+dynamicFeedIndex]=motion;
                return true;
            }
            feedCorrections[dynamicFeedIndex]=error; feedCorrectionEpochs[dynamicFeedIndex]=pose.Epoch;
            return true;
        }
        private bool RawFeedSample(int dynamicFeedIndex, out Pose pose, out V2 position)
        {
            pose = new Pose(); position = new V2();
            int index = bodyCount + dynamicFeedIndex;
            if (UseLatestOrdinary2D) return TryLatestSample(index, out pose, out position);
            SelectFeedSnapshots();
            var past = feedPast; var future = feedFuture;
            // First observation is the earliest confirmed birth time. A feed
            // included in the initial baseline follows this same explicit rule.
            if (past == null || !past.Poses[index].Active) return false;
            pose = past.Poses[index]; position = pose.Position;
            if (future != null)
            {
                var next = future.Poses[index];
                if (next.Active && next.Epoch == pose.Epoch && next.LifeGeneration == pose.LifeGeneration)
                {
                    float alpha = (float)((RenderServerTimeSeconds - past.Time) / (future.Time - past.Time));
                    position += (next.Position - position) * alpha;
                    return true;
                }
            }
            // An inactive/different-life future pose is a discrete death or
            // replacement boundary, never an interpolation target. The old
            // life remains visible only in its confirmed historical interval.
            position = Bound(position + pose.Velocity * (float)Math.Min(MaxExtrapolationSeconds,
                Math.Max(0, RenderServerTimeSeconds - past.Time)));
            return true;
        }
        private void SelectFeedSnapshots()
        {
            // Every dynamic feed slot uses the same frame bracket.
            // A commit changes stateId before post-capture recovery samples;
            // advancing the clock changes the other key. Reset clears refs.
            if (feedSelectionState == stateId && feedSelectionTime == RenderServerTimeSeconds) return;
            feedSelectionState = stateId; feedSelectionTime = RenderServerTimeSeconds;
            feedPast = feedFuture = null;
            for (int n = 0; n < count; n++)
            {
                var candidate = snapshots[(start + n) % SnapshotCapacity];
                if (candidate.Time <= RenderServerTimeSeconds) feedPast = candidate;
                else { feedFuture = candidate; break; }
            }
        }
        public V2 VirusPosition(int index, V2 authority, uint lifeGeneration, bool active)
        {
            return Position(bodyCount + feedCount + index, authority, active, lifeGeneration);
        }
        public bool TryTeamLocation(int owner, out V2 position)
        {
            position = default;
            if (!initialized || owner < 0 || owner >= bodyCount / 16) return false;
            int index = bodyCount + feedCount + virusCount + owner;
            if (!slots[index].Active) return false;
            presented = true;
            if (UseLatestOrdinary2D)
            {
                Pose pose;
                return TryLatestSample(index, out pose, out position);
            }
            position = Bound(Sample(index) + slots[index].Correction);
            return true;
        }
        private V2 Position(int index, V2 authority, bool active, uint generation)
        {
            if (!initialized || index < 0 || index >= slots.Length || !active || !slots[index].Active || slots[index].Generation != generation)
                return authority;
            presented = true;
            if (UsesLatestMotion(index))
            {
                Pose pose; V2 position;
                return TryLatestSample(index, out pose, out position) ? position : authority;
            }
            return Bound(Sample(index) + slots[index].Correction);
        }
        private bool UsesLatestMotion(int index)
        { return UseLatestOrdinary2D && (index >= bodyCount || controlledSlot < 0 || index / 16 != controlledSlot); }
        private bool TryLatestSample(int index, out Pose pose, out V2 position)
        {
            pose = snapshots[(start + count - 1) % SnapshotCapacity].Poses[index];
            position = new V2();
            if (!pose.Active || latestMotions[index].Epoch != pose.Epoch) return false;
            position = Bound(latestMotions[index].Current);
            return true;
        }
        private void AdvanceLatestMotions(double elapsed)
        {
            var latest = snapshots[(start + count - 1) % SnapshotCapacity];
            float delta = (float)elapsed;
            for (int i = 0; i < latestMotions.Length; i++)
            {
                if (!UsesLatestMotion(i)) continue;
                Pose pose = latest.Poses[i];
                var motion = latestMotions[i];
                if (!pose.Active || motion.Epoch != pose.Epoch) continue;
                // Ordinary ControlBase.NetMoveing advances NetPosition, then
                // follows it once per rendered frame. The official latest-state
                // path keeps advancing during a quiet packet interval; the
                // historical buffered path retains the separate 60ms policy.
                double flight = elapsed;
                motion.NetPosition = Bound(motion.NetPosition + pose.Velocity * (float)flight);
                V2 error = motion.NetPosition - motion.Current;
                float distanceSquared = error.LengthSquared;
                if (distanceSquared < .00003f) motion.Current = motion.NetPosition;
                else
                {
                    float rate = distanceSquared < 16 ? 10 : distanceSquared < 64 ? 20 : distanceSquared < 144 ? 30 : 50;
                    motion.Current += error * (float)Clamp(delta * rate, 0, 1);
                }
                latestMotions[i] = motion;
            }
        }
        private V2 Sample(int index) { return Sample(index, RenderServerTimeSeconds); }
        private V2 Sample(int index, double renderTime)
        {
            var slot = slots[index];
            if (renderTime <= slot.BornAt) return slot.Anchor;
            Pose previous = new Pose(); double previousTime = 0; bool found = false;
            for (int i = 0; i < count; i++)
            {
                var snapshot = snapshots[(start + i) % SnapshotCapacity];
                var pose = snapshot.Poses[index];
                if (!pose.Active || pose.Epoch != slot.Epoch) continue;
                if (snapshot.Time >= renderTime)
                {
                    if (!found) return pose.Position;
                    double span = snapshot.Time - previousTime;
                    float alpha = span <= 0 ? 1 : (float)((renderTime - previousTime) / span);
                    return previous.Position + (pose.Position - previous.Position) * alpha;
                }
                previous = pose; previousTime = snapshot.Time; found = true;
            }
            if (!found) return slot.Anchor;
            return Bound(previous.Position + previous.Velocity * (float)Math.Min(MaxExtrapolationSeconds,
                Math.Max(0, renderTime - previousTime)));
        }
        private void CapturePose(Snapshot snapshot, Snapshot previousSnapshot, double previousTime, int index,
            V2 position, V2 velocity, bool active, uint generation, int spawnVersion, double time, float mass = 0, int color = 0, int owner = 0)
        {
            var slot = slots[index];
            bool newEpoch = active && (!slot.Active || slot.Generation != generation || slot.SpawnVersion != spawnVersion);
            if (active && !newEpoch && previousSnapshot != null)
            {
                var previous = previousSnapshot.Poses[index];
                double allowance = TeleportDistance + Math.Max(0, time - previousTime) * Math.Max(previous.Velocity.Length, velocity.Length);
                if ((position - previous.Position).LengthSquared > allowance * allowance)
                { newEpoch = true; TeleportResets++; }
            }
            if (newEpoch)
            {
                slot.Epoch = NextEpoch(); slot.Anchor = position; slot.BornAt = time; slot.Correction = new V2();
            }
            if (!active) slot.Correction = new V2();
            slot.Active = active; slot.Generation = generation; slot.SpawnVersion = spawnVersion; slots[index] = slot;
            snapshot.Poses[index] = new Pose { Position = position, Velocity = velocity, Active = active, Epoch = slot.Epoch,
                LifeGeneration = generation, Mass = mass, Color = color, Owner = owner, SpawnVersion = spawnVersion, BornAt = slot.BornAt };
            if (UsesLatestMotion(index))
            {
                var motion = latestMotions[index];
                if (!active) motion = new LatestMotion();
                else
                {
                    if (motion.Epoch != slot.Epoch) motion.Current = position;
                    motion.NetPosition = position; motion.Epoch = slot.Epoch;
                }
                latestMotions[index] = motion;
            }
        }
        private bool SameIdentity(ReplicatedScene scene)
        { return SameScope(scene) && feedCount == scene.Pellets.Length - scene.Config.FoodCount && virusCount == scene.Viruses.Length; }
        private bool SameScope(ReplicatedScene scene)
        {
            return initialized && roomId == scene.RoomId && roomGeneration == scene.RoomGeneration &&
                sessionGeneration == scene.SessionGeneration && subscriptionGeneration == scene.SubscriptionGeneration &&
                baselineId == scene.BaselineId && observedSlot == scene.ObservedSlot && controlledSlot == scene.ControlledSlot &&
                bodyCount == scene.Bodies.Length;
        }
        private void GrowFeedStorage(int feeds)
        {
            int added = feeds - feedCount, tailStart = bodyCount + feedCount;
            // Viruses and cosmetic centers follow feed slots in every snapshot.
            // Move that tail together so growing one feed cannot reset any life.
            InsertStorageSlots(tailStart, added);
            Array.Resize(ref feedCorrections, feeds);
            Array.Resize(ref feedRecoveryOrigins, feeds);
            Array.Resize(ref feedCorrectionEpochs, feeds);
            Array.Resize(ref feedRecoveryEpochs, feeds);
            feedCount = feeds;
        }
        private void GrowVirusStorage(int viruses)
        {
            // Cosmetic centers follow the virus range in every saved frame.
            InsertStorageSlots(bodyCount + feedCount + virusCount, viruses - virusCount);
            virusCount = viruses;
        }
        private void InsertStorageSlots(int tailStart, int added)
        {
            InsertStorageSlots(ref slots, tailStart, added);
            if (latestMotions != null) InsertStorageSlots(ref latestMotions, tailStart, added);
            InsertStorageSlots(ref recoveryOrigins, tailStart, added);
            InsertStorageSlots(ref recoveryEpochs, tailStart, added);
            for (int i = 0; i < snapshots.Length; i++)
                InsertStorageSlots(ref snapshots[i].Poses, tailStart, added);
        }
        private static void InsertStorageSlots<T>(ref T[] values, int tailStart, int added)
        {
            int tailLength = values.Length - tailStart;
            Array.Resize(ref values, values.Length + added);
            Array.Copy(values, tailStart, values, tailStart + added, tailLength);
            Array.Clear(values, tailStart, added);
        }
        private void EnsureStorage(int bodies, int feeds, int viruses)
        {
            bodyCount = bodies; feedCount = Math.Max(0, feeds); virusCount = viruses;
            if (bodyCorrections == null || bodyCorrections.Length != bodies)
            {
                bodyCorrections = new V2[bodies]; bodyRecoveryOrigins = new V2[bodies];
                bodyCorrectionEpochs = new uint[bodies]; bodyRecoveryEpochs = new uint[bodies];
            }
            if (feedCorrections.Length != feedCount)
            {
                feedCorrections = new V2[feedCount]; feedRecoveryOrigins = new V2[feedCount];
                feedCorrectionEpochs = new uint[feedCount]; feedRecoveryEpochs = new uint[feedCount];
            }
            int total = bodies + feedCount + viruses + bodies / 16;
            if (slots != null && slots.Length == total) return;
            slots = new Slot[total]; recoveryOrigins = new V2[total]; recoveryEpochs = new uint[total];
            if (UseLatestOrdinary2D) latestMotions = new LatestMotion[total];
            for (int i = 0; i < snapshots.Length; i++) snapshots[i] = new Snapshot { Poses = new Pose[total] };
        }
        private static V2 Bound(V2 point) { return new V2(Math.Max(0, Math.Min(250, point.X)), Math.Max(0, Math.Min(250, point.Y))); }
        private uint NextEpoch() { unchecked { epochSerial++; if (epochSerial == 0) epochSerial++; } return epochSerial; }
        private static double Clamp(double value, double min, double max) { return Math.Max(min, Math.Min(max, value)); }
        private static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
    }
}
