using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;

internal static class PresentationJitterChecks
{
    private static void Check(bool condition, string reason)
    { if (!condition) throw new InvalidOperationException(reason); }
    private static void Near(float actual, float expected, float tolerance, string reason)
    { Check(Math.Abs(actual - expected) <= tolerance, reason + $" actual={actual:F6} expected={expected:F6}"); }

    public static void Run()
    {
        foreach (int fps in new[] { 30, 60, 90 })
        {
            CompareTrace(fps, "alternating_60_20", tick => tick % 2 == 0 ? .02 : 0);
            CompareTrace(fps, "jitter_burst", tick => (tick % 12) switch { 4 => .045, 5 => .025, _ => 0 });
        }
        Epochs(); ClockAndRecovery(); ConnectedTeleport(); InitialBurst(); StopAndDirection(); BoundedStorage();
        Console.WriteLine("PRESENTATION_JITTER_CHECKS PASS server_time_buffer epochs_aoi_birth_feed_virus spawn_baseline_watch recovery_stop_direction bounded_storage");
    }

    private static void CompareTrace(int fps, string label, Func<int, double> jitter)
    {
        var fixture = new Fixture(); var presentation = new NetworkPresentation();
        var old = new ArrivalAnimation(); var prediction = new NetworkPrediction();
        prediction.SetCommand(new PlayerCommand { Direction = new V2(1, 0) });
        int tick = 1, samples = 0, oldFrozen = 0, newFrozen = 0, ownedFrozen = 0;
        double oldSquared = 0, newSquared = 0, ownedSquared = 0, previousNow = 0;
        float oldPrevious = 0, newPrevious = 0, ownedPrevious = 0, newMaxSpeed = 0, ownedMaxSpeed = 0;
        for (int frame = 0; frame <= fps * 8; frame++)
        {
            double now = frame / (double)fps;
            while (tick * .04 + jitter(tick) <= now)
            {
                double arrival = tick * .04 + jitter(tick);
                var entity = Body(10 + tick * .16f, velocityX: 4);
                fixture.Apply((uint)tick, entity);
                presentation.Capture(fixture.Scene, arrival);
                prediction.OnAuthoritativeState(fixture.Scene.StateId);
                old.Capture(tick, entity.X / 1024f, now);
                tick++;
            }
            if (!fixture.Scene.Ready) continue;
            presentation.Advance(now);
            float newer = presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X;
            float owned = NetworkPrediction.BufferedPresentationPosition(0,fixture.Scene.Bodies[0],presentation,prediction).X;
            float older = old.Position(now);
            Check(presentation.RenderClockRate >= .899999 && presentation.RenderClockRate <= 1.100001,
                "Render clock exceeded its ten percent slew bound");
            Check(presentation.BufferDelaySeconds >= .08 && presentation.BufferDelaySeconds <= .16,
                "Adaptive buffer escaped its bounds");
            if (now > 1 && previousNow > 0)
            {
                float newSpeed = (float)((newer - newPrevious) / (now - previousNow));
                float ownedSpeed = (float)((owned - ownedPrevious) / (now - previousNow));
                float oldSpeed = (float)((older - oldPrevious) / (now - previousNow));
                Check(newSpeed > -.001f, "Straight motion moved backward after a packet arrived");
                oldSquared += (oldSpeed - 4) * (oldSpeed - 4); newSquared += (newSpeed - 4) * (newSpeed - 4);
                ownedSquared += (ownedSpeed - 4) * (ownedSpeed - 4);
                if (oldSpeed < .1) oldFrozen++; if (newSpeed < .1) newFrozen++;
                if (ownedSpeed < .1) ownedFrozen++;
                newMaxSpeed = Math.Max(newMaxSpeed, newSpeed); ownedMaxSpeed = Math.Max(ownedMaxSpeed, ownedSpeed); samples++;
            }
            oldPrevious = older; newPrevious = newer; ownedPrevious = owned; previousNow = now;
        }
        double oldRms = Math.Sqrt(oldSquared / samples), newRms = Math.Sqrt(newSquared / samples);
        Check(newFrozen == 0, "Buffered straight motion froze inside the jitter envelope");
        Check(newRms < .3 && newRms < oldRms * .55,
            $"Buffer failed to remove arrival-speed pulses ({label}/{fps}fps old={oldRms} new={newRms})");
        Check(newMaxSpeed < 4.45, "Jitter produced a catch-up speed spike");
        double ownedRms = Math.Sqrt(ownedSquared / samples);
        Check(ownedFrozen == 0 && ownedRms < .3 && ownedMaxSpeed < 4.45,
            "Final owned display (timeline plus real prediction lead) retained packet-speed pulses");
        Console.WriteLine($"PRESENTATION_TRACE {label} fps={fps} oldSpeedRms={oldRms:F4} newSpeedRms={newRms:F4} ownedSpeedRms={ownedRms:F4} oldFrozen={oldFrozen} newFrozen={newFrozen} ownedFrozen={ownedFrozen} newMaxSpeed={newMaxSpeed:F4} ownedMaxSpeed={ownedMaxSpeed:F4}");
    }

    private static void ConnectedTeleport()
    {
        var fixture = new Fixture(); var presentation = new NetworkPresentation();
        fixture.Apply(1, Body(10, velocityX: 120)); presentation.Capture(fixture.Scene, .04);
        presentation.Advance(.08);
        uint firstEpoch = presentation.BodyEpoch(0);
        fixture.Apply(2, Body(14.8f, velocityX: 120)); presentation.Capture(fixture.Scene, .08);
        Check(presentation.TeleportResets == 0 && presentation.BodyEpoch(0) == firstEpoch,
            "Legitimate high-speed fragment motion was mistaken for a teleport");
        presentation.Advance(.12);
        fixture.Apply(3, Body(150, velocityX: 4)); presentation.Capture(fixture.Scene, .12);
        Near(presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X, 150, .0001f,
            "Connected same-life teleport interpolated across the arena");
        Check(presentation.TeleportResets == 1 && presentation.BodyEpoch(0) != firstEpoch,
            "Connected relocation failed to start an explicit epoch");
    }

    private static void InitialBurst()
    {
        var fixture = new Fixture(); var presentation = new NetworkPresentation();
        for (uint tick = 1; tick <= 12; tick++)
        {
            fixture.Apply(tick, Body(10 + tick * .16f, velocityX: 4));
            presentation.Capture(fixture.Scene, 1);
        }
        presentation.Advance(1);
        Near((float)presentation.EstimatedServerTimeSeconds, .48f, .00001f,
            "Initial queued deltas left the clock anchored to a stale baseline");
        Near(presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X, 11.6f, .001f,
            "Initial burst started farther behind than the configured buffer");
        double time = presentation.RenderServerTimeSeconds;
        fixture.Apply(13, Body(12.08f, velocityX: 4)); presentation.Capture(fixture.Scene, 1.04);
        Check(presentation.RenderServerTimeSeconds == time, "A packet jumped an already displayed timeline");
    }

    private static void Epochs()
    {
        var fixture = new Fixture(); var presentation = new NetworkPresentation();
        var body = Body(10, velocityX: 4); var feed = Dynamic(EntityKind.Feed, 20, 1); var virus = Dynamic(EntityKind.Virus, 30, 1);
        fixture.Apply(1, body, feed, virus); presentation.Capture(fixture.Scene, 1);
        uint originalEpoch = presentation.BodyEpoch(0);
        presentation.Advance(1.04);
        // All three disappear and re-enter in the same rendered frame. Each
        // verified commit must be captured, not only the last Scene in Pump.
        fixture.Apply(2); presentation.Capture(fixture.Scene, 1.04);
        body = Body(100, velocityX: 4); feed = Dynamic(EntityKind.Feed, 110, 1); virus = Dynamic(EntityKind.Virus, 120, 1);
        fixture.Apply(3, body, feed, virus); presentation.Capture(fixture.Scene, 1.04);
        Check(presentation.BodyEpoch(0) != originalEpoch, "Same-generation AOI re-entry reused its presentation epoch");
        Near(presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X, 100, .0001f, "AOI re-entry inherited the old body trajectory");
        Check(!presentation.TryFeedSample(0,out _), "AOI re-entry appeared before its new playback birth");
        Near(presentation.VirusPosition(0, fixture.Scene.Viruses[0], 1, true).X, 120, .0001f, "AOI re-entry inherited the old virus trajectory");
        // New epoch anchors stay fixed while later authority advances ahead
        // of the delayed clock. Following 'latest' here causes a later rewind.
        body.X += 164; feed.X += 164; virus.X += 164;
        fixture.Apply(4, body, feed, virus); presentation.Capture(fixture.Scene, 1.04);
        Near(presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X, 100, .0001f, "New-life anchor drifted before its birth time");
        Check(!presentation.TryFeedSample(0,out _), "Future feed epoch appeared while later authority advanced");
        Near(presentation.VirusPosition(0, fixture.Scene.Viruses[0], 1, true).X, 120, .0001f, "Virus birth anchor drifted");
        for (int i = 1; i <= 12; i++)
        {
            presentation.Advance(1.04 + i * .01);
            Check(presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X >= 99.9999f, "Clock crossing a birth rewound the new entity");
        }
        body = Body(160, 2, 4); feed = Dynamic(EntityKind.Feed, 170, 2); virus = Dynamic(EntityKind.Virus, 180, 2);
        fixture.Apply(5, body, feed, virus); presentation.Capture(fixture.Scene, 1.16);
        Near(presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X, 160, .0001f, "Replacement body reused an old epoch");
        Check(presentation.TryFeedSample(0,out var previousFeed)&&previousFeed.LifeGeneration==1&&previousFeed.Position.X<120,
            "Future replacement feed changed the older playback life");
        Near(presentation.VirusPosition(0, fixture.Scene.Viruses[0], 2, true).X, 180, .0001f, "Replacement virus reused an old epoch");
        fixture.SpawnVersion++;
        body = Body(200, 2); fixture.Apply(6, body); presentation.Capture(fixture.Scene, 1.2);
        Near(presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X, 200, .0001f, "Player respawn retained presentation history");
        uint priorBaselineEpoch = presentation.BodyEpoch(0);
        fixture.Rebaseline(7, Body(80)); presentation.Capture(fixture.Scene, 1.24);
        Check(presentation.BodyEpoch(0) != priorBaselineEpoch, "Baseline reset reused an epoch and retained prediction lead");
        Check(presentation.BufferedSnapshotCount == 1, "New baseline did not discard old timeline");
        Near(presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X, 80, .0001f, "New baseline inherited an old display offset");
        fixture.ControlledSlot = -1; fixture.SubscriptionGeneration++;
        fixture.Rebaseline(8, Body(50)); presentation.Capture(fixture.Scene, 1.28);
        Check(presentation.BufferedSnapshotCount == 1, "Watch subscription did not reset the timeline");
        Near(presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X, 50, .0001f, "Spectating inherited the previous subscription");
        presentation.Reset(); Check(presentation.BufferedSnapshotCount == 0, "Explicit lifecycle reset retained snapshots");
    }

    private static void ClockAndRecovery()
    {
        var fixture = new Fixture(); var presentation = new NetworkPresentation();
        for (uint tick = 1; tick <= 20; tick++)
        {
            fixture.Apply(tick, Body(10 + tick * .16f, velocityX: 4));
            presentation.Capture(fixture.Scene, tick * .04); presentation.Advance(tick * .04);
        }
        double lastRender = presentation.RenderServerTimeSeconds;
        float extrapolated = 0;
        for (int frame = 1; frame <= 90; frame++)
        {
            presentation.Advance(.8 + frame / 60d);
            Check(presentation.RenderServerTimeSeconds > lastRender, "Lost packets stopped the server-time clock");
            lastRender = presentation.RenderServerTimeSeconds;
            extrapolated = presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X;
        }
        Near(extrapolated, fixture.Scene.Bodies[0].Position.X + .24f, .0001f, "Pose extrapolation exceeded 60ms");
        Check(presentation.OwnLeadSeconds >= 0 && presentation.OwnLeadSeconds <= .1, "Own lead escaped its bound during silence");
        double estimatedBefore = presentation.EstimatedServerTimeSeconds;
        fixture.Apply(58, Body(15, velocityX: 4)); presentation.Capture(fixture.Scene, 2.32);
        Near(presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X, extrapolated, .0001f, "Small recovery error snapped on capture");
        Check(presentation.EstimatedServerTimeSeconds == estimatedBefore, "Receiving a recovery packet jumped estimated time");
        float previous = extrapolated;
        for (int frame = 1; frame <= 12; frame++)
        {
            presentation.Advance(2.3 + frame / 60d);
            float current = presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X;
            Check(current >= previous - .0001 && current - previous < .09f, "Small recovery error caused a rewind or catch-up burst");
            previous = current;
        }
        Check(presentation.RecoveryCorrections > 0, "Fixture did not exercise a late-packet correction");
        presentation.Advance(3);
        fixture.Apply(76, Body(150, velocityX: 4)); presentation.Capture(fixture.Scene, 3.04);
        Near(presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X, 150, .0001f, "Large relocation interpolated through old arena positions");
        Check(presentation.TeleportResets == 1, "Large recovery relocation did not explicitly reset its epoch");
    }

    private static void StopAndDirection()
    {
        var fixture = new Fixture(); var presentation = new NetworkPresentation();
        float previous = 0, peak = 0; int tick = 1; bool sawStop = false, sawReverse = false;
        for (int frame = 0; frame < 240; frame++)
        {
            double now = frame / 60d;
            while (tick * .04 + (tick % 2 == 0 ? .02 : 0) <= now)
            {
                double t = tick * .04;
                float position = t <= 1 ? 10 + (float)t * 4 : t < 2 ? 14 : 14 - (float)(t - 2) * 4;
                float velocity = t < 1 ? 4 : t < 2 ? 0 : -4;
                fixture.Apply((uint)tick, Body(position, velocityX: velocity));
                presentation.Capture(fixture.Scene, t + (tick % 2 == 0 ? .02 : 0)); tick++;
            }
            if (!fixture.Scene.Ready) continue;
            presentation.Advance(now);
            float displayed = presentation.BodyPosition(0, fixture.Scene.Bodies[0]).X;
            if (now > .5)
            {
                Check(Math.Abs(displayed - previous) < .075, "Stop/direction change caused a position jump");
                if (now > 1.4 && now < 1.9) { Near(displayed, 14, .001f, "Stopped authority kept drifting"); sawStop = true; }
                if (now > 2.4) { Check(displayed < previous, "Reverse input failed to reverse presentation"); sawReverse = true; }
            }
            peak = Math.Max(peak, displayed); previous = displayed;
        }
        Check(sawStop && sawReverse && peak <= 14.001, "Stop/reverse fixture lacked its expected phases");
    }

    private static void BoundedStorage()
    {
        var fixture = new Fixture(); var presentation = new NetworkPresentation();
        long allocated = 0;
        for (uint tick = 1; tick <= 100; tick++)
        {
            fixture.Apply(tick, Body(10 + tick * .16f, velocityX: 4));
            var authority = fixture.Scene.Bodies[0]; V2 position = authority.Position, previous = authority.Previous;
            long before = GC.GetAllocatedBytesForCurrentThread();
            presentation.Capture(fixture.Scene, tick * .04); presentation.Advance(tick * .04);
            _ = presentation.BodyPosition(0, authority);
            if (tick > 32) allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            Check(presentation.BufferedSnapshotCount <= 16, "Presentation retained unbounded snapshots");
            Near(fixture.Scene.Bodies[0].Position.X, position.X, 0, "Presentation changed authority");
            Near(fixture.Scene.Bodies[0].Previous.X, previous.X, 0, "Presentation changed legacy history");
        }
        Check(presentation.BufferedSnapshotCount == 16 && allocated == 0,
            $"Warmed presentation history allocated per commit/frame: {allocated}");
    }

    // Previous production algorithm: capture the currently drawn point,
    // restart a tick-gap animation at the frame that observes each packet.
    private sealed class ArrivalAnimation
    {
        private int tick; private float from, to; private double arrived; private float span = .04f;
        public void Capture(int nextTick, float position, double now)
        {
            from = tick == 0 ? position : Position(now); to = position;
            span = NetworkInterpolation.SmoothSpan(span, tick == 0 ? 1 : (uint)(nextTick - tick), tick == 0);
            tick = nextTick; arrived = now;
        }
        public float Position(double now) => from + (to - from) * (float)Math.Clamp((now - arrived) / span, 0, 1);
    }

    private static Entity Body(float x, uint life = 1, float velocityX = 0) => new()
    { EntityId = (1ul << 32) | 1, Kind = EntityKind.Body, LifeGeneration = life,
        X = (int)Math.Round(x * 1024), Y = 10 * 1024, VelocityX = (int)(velocityX * 1024), Mass = 100 * 1024 };
    private static Entity Dynamic(EntityKind kind, float x, uint life) => new()
    { EntityId = ((kind == EntityKind.Virus ? 3ul : 2ul) << 32) | 1, Kind = kind, LifeGeneration = life,
        X = (int)Math.Round(x * 1024), Y = 10 * 1024, VelocityX = 4 * 1024, Mass = 100 * 1024 };
    private sealed class Fixture
    {
        public readonly ReplicatedScene Scene = new() { AllowLatestState = true };
        public uint SpawnVersion = 1, SubscriptionGeneration = 1;
        public int ControlledSlot = 0;
        private uint state, baseline = 1;
        private Entity[] previous = [];
        public void Rebaseline(uint tick, params Entity[] entities) { baseline++; Apply(tick, entities, true); }
        public void Apply(uint tick, params Entity[] entities) => Apply(tick, entities, false);
        private void Apply(uint tick, Entity[] entities, bool rebaseline)
        {
            var player = new PlayerView { Nickname = "presentation", SpawnVersion = SpawnVersion };
            var view = new ViewRect { MaxX = 250 * 1024, MaxY = 250 * 1024 };
            var canonical = new CanonicalState { ServerTick = tick, View = view };
            canonical.Entities.Add(entities.OrderBy(value => value.EntityId)); canonical.Players.Add(player);
            var hash = ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray()));
            var message = new Envelope { ProtocolVersion = 1, RoomId = "PRESENTATION", RoomGeneration = 1,
                SessionGeneration = 1, SubscriptionGeneration = SubscriptionGeneration, BaselineId = baseline, ServerTick = tick };
            if (state == 0 || rebaseline)
            {
                message.Baseline = new SceneBaseline { StateId = ++state, PlayersCount = 1, ControlledSlot = ControlledSlot,
                    Mode = "free", DurationTicks = 22500, WorldSize = 250 * 1024, StepMillis = 40, CoordinateScale = 1024,
                    MassScale = 1024, SimulationVersion = MatchSimulation.SimulationVersion, View = view, StateSha256 = hash };
                message.Baseline.Entities.Add(entities); message.Baseline.Players.Add(player);
            }
            else
            {
                var delta = new Ball.Network.V1.SceneDelta { StateId = state + 1, BaseStateId = state++, View = view, StateSha256 = hash };
                delta.Upserts.Add(entities); delta.Players.Add(player);
                foreach (var entity in previous)
                    if (!entities.Any(value => value.EntityId == entity.EntityId))
                        delta.Removals.Add(new EntityRemoval { EntityId = entity.EntityId, LifeGeneration = entity.LifeGeneration });
                message.Delta = delta;
            }
            Scene.Apply(message); previous = entities.Select(value => value.Clone()).ToArray();
        }
    }
}
