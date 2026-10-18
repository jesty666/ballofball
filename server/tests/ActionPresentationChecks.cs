using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// Action windows are deliberately included. Steady-state-only movement
// statistics cannot detect a lead being removed by a no-op split request.
internal static class ActionPresentationChecks
{
    private static void Check(bool value, string reason)
    { if (!value) throw new InvalidOperationException(reason); }

    public static void Run()
    {
        foreach (int fps in new[] { 30, 60, 90 })
        {
            NoOpActions(fps);
            foreach (string action in new[] { "center_stop", "turn_90", "turn_180", "feed_held" })
                MotionAction(fps, action);
        }
        SplitMergeAndCamera(); OwnedLateRecovery();
        Console.WriteLine("ACTION_PRESENTATION_CHECKS PASS real_domain no_op_split centered_stop direction_90_180 held_feed split_merge_birth camera late_owned_recovery");
    }

    private static void NoOpActions(int fps)
    {
        var plain = Trace(fps, 10, t => new PlayerCommand { Direction = new V2(1, 0) });
        var split = Trace(fps, 10, t => new PlayerCommand { Direction = new V2(1, 0), Split = t >= 2 && t < 3 });
        float newDifference = 0, oldDifference = 0;
        for (int i = 0; i < plain.Frames.Count; i++)
        {
            newDifference = Math.Max(newDifference, (plain.Frames[i].Position - split.Frames[i].Position).Length);
            oldDifference = Math.Max(oldDifference, (plain.Frames[i].OldPosition - split.Frames[i].OldPosition).Length);
        }
        Check(plain.PeakBodies == 1 && split.PeakBodies == 1, "Insufficient-mass split unexpectedly changed authority");
        Check(newDifference < .00001, "Rejected/no-op split changed final owned movement");
        Check(oldDifference > .1, "Fixture failed to reproduce the old action-triggered lead removal");
        Console.WriteLine($"ACTION_NO_OP_SPLIT fps={fps} previousPositionDifference={oldDifference:F5} newPositionDifference={newDifference:F5} samples={plain.Frames.Count}");
    }

    private static void MotionAction(int fps, string action)
    {
        var trace = Trace(fps, 400, t =>
        {
            V2 direction = t < 2 ? new V2(1, 0) : action switch
            {
                "center_stop" => new V2(), "turn_90" => new V2(0, 1),
                "turn_180" => new V2(-1, 0), _ => new V2(1, 0)
            };
            return new PlayerCommand { Direction = direction, CenteredFeed = action == "center_stop" && t >= 2,
                Feed = action == "feed_held" && t >= 2 && t < 3, TargetRelativeFeed = true };
        });
        // Same-life motion is constrained by the actual server trajectory.
        // Neither command changes nor action flags can add another velocity.
        Check(trace.MaxSpeed <= trace.MaxAuthoritySegmentSpeed * 1.101f + .03f,
            $"{action}/{fps}fps added speed beyond native motion and the bounded render clock");
        Check(trace.MaxPathError < .002, $"{action}/{fps}fps deviated from the native trajectory");
        Check(trace.PeakBodies == 1, "Single-body action fixture unexpectedly split");
        if (action == "feed_held") Check(trace.FeedBirths > 0, "Held-feed fixture did not execute real feeds");
        if (action == "center_stop")
        {
            Check(trace.Frames[^1].Position.X <= trace.MaximumAuthorityX + .002,
                "Stopping overshot the authoritative endpoint and required a rewind");
            Check(Math.Abs(trace.Frames[^1].Position.X - trace.FinalAuthority.X) < .01,
                "Centered stop did not settle at the authoritative endpoint");
        }
        Console.WriteLine($"ACTION_TRACE {action} fps={fps} newPeakSpeed={trace.MaxSpeed:F4} nativePeakSegmentSpeed={trace.MaxAuthoritySegmentSpeed:F4} oldPeakAcceleration={trace.OldMaxAcceleration:F4} newPeakAcceleration={trace.MaxAcceleration:F4} maxPathError={trace.MaxPathError:F6} feedBirths={trace.FeedBirths}");
    }

    private sealed record Frame(V2 Position, V2 OldPosition);
    private sealed class Result
    {
        public readonly List<Frame> Frames = new();
        public float MaxSpeed, MaxAuthoritySegmentSpeed, MaxAcceleration, OldMaxAcceleration, MaxPathError, MaximumAuthorityX;
        public V2 FinalAuthority;
        public int PeakBodies, FeedBirths;
    }

    private static Result Trace(int fps, float mass, Func<double, PlayerCommand> command)
    {
        var fixture = new Fixture(mass); var presentation = new NetworkPresentation();
        var prediction = new NetworkPrediction(); var oldPrediction = new NetworkPrediction();
        var result = new Result(); var history = new List<(double Time, V2 Position)>();
        uint oldGeneration = 0; V2 last = new(), oldLast = new(), velocity = new(), oldVelocity = new();
        int tick = 1;
        for (int frame = 0; frame <= fps * 6; frame++)
        {
            double now = frame / (double)fps;
            while (tick * .04 <= now + .00000001)
            {
                var input = command(tick * .04);
                prediction.SetCommand(input); oldPrediction.SetCommand(input);
                fixture.Step(input);
                presentation.Capture(fixture.Scene, tick * .04);
                oldPrediction.OnAuthoritativeState(fixture.Scene.StateId);
                var body = fixture.Scene.Bodies[0];
                if (history.Count > 0)
                    result.MaxAuthoritySegmentSpeed = Math.Max(result.MaxAuthoritySegmentSpeed,
                        (body.Position - history[^1].Position).Length / .04f);
                history.Add((tick * .04, body.Position));
                result.PeakBodies = Math.Max(result.PeakBodies, fixture.Scene.Bodies.Count(b => b.Active));
                result.MaximumAuthorityX = Math.Max(result.MaximumAuthorityX, body.Position.X);
                result.FeedBirths = fixture.FeedBirths;
                tick++;
            }
            if (!fixture.Scene.Ready) continue;
            presentation.Advance(now);
            var authority = fixture.Scene.Bodies[0];
            V2 position = NetworkPrediction.BufferedPresentationPosition(0, authority, presentation, prediction);
            V2 oldPosition = presentation.BodyPosition(0, authority) + oldPrediction.DisplayOffset(authority,
                (float)Math.Min(.1, presentation.EstimatedServerTimeSeconds - presentation.RenderServerTimeSeconds), 1f / fps,
                oldGeneration != (uint)authority.Generation);
            oldGeneration = (uint)authority.Generation;
            if (now > .5 && result.Frames.Count > 1)
            {
                V2 nextVelocity = (position - last) * fps, nextOldVelocity = (oldPosition - oldLast) * fps;
                result.MaxSpeed = Math.Max(result.MaxSpeed, nextVelocity.Length);
                if (now > 1.8 && now < 3.3)
                {
                    result.MaxAcceleration = Math.Max(result.MaxAcceleration, (nextVelocity - velocity).Length * fps);
                    result.OldMaxAcceleration = Math.Max(result.OldMaxAcceleration, (nextOldVelocity - oldVelocity).Length * fps);
                }
                velocity = nextVelocity; oldVelocity = nextOldVelocity;
            }
            if (now > .5)
            {
                double sampleTime = presentation.OwnedRenderServerTimeSeconds;
                for (int i = 1; i < history.Count; i++)
                    if (history[i].Time >= sampleTime)
                    {
                        float alpha = (float)((sampleTime - history[i - 1].Time) / (history[i].Time - history[i - 1].Time));
                        V2 expected = history[i - 1].Position + (history[i].Position - history[i - 1].Position) * alpha;
                        result.MaxPathError = Math.Max(result.MaxPathError, (position - expected).Length);
                        break;
                    }
            }
            result.Frames.Add(new(position, oldPosition)); last = position; oldLast = oldPosition;
        }
        result.FinalAuthority = fixture.Scene.Bodies[0].Position;
        return result;
    }

    private static void SplitMergeAndCamera()
    {
        var fixture = new Fixture(800); var presentation = new NetworkPresentation(); var prediction = new NetworkPrediction();
        V2 camera = new(100, 100), cameraVelocity = new(); float previousTargetX = 100;
        float peakRawJump = 0, peakCameraJump = 0; int peakBodies = 1, priorBodies = 1, births = 0, merges = 0;
        int[] generations = new int[16];
        // Native main protection for the mass-400 children lasts about
        // 57.6 seconds after this split. The old 45-second fixture could
        // only observe a merge under the former shortened clock.
        for (int frame = 0; frame <= 60 * 90; frame++)
        {
            double now = frame / 60d;
            while ((fixture.Simulation.Tick + 1) * .04 <= now + .00000001)
            {
                double time = (fixture.Simulation.Tick + 1) * .04;
                var input = new PlayerCommand { Direction = time < 2.04 ? new V2(1, 0) : new V2(),
                    Split = Math.Abs(time - 2) < .001, CenteredFeed = time >= 2.04 };
                fixture.Step(input); presentation.Capture(fixture.Scene, time);
                int count = fixture.Scene.Bodies.Count(b => b.Active);
                if (count > priorBodies) births += count - priorBodies;
                if (count < priorBodies) merges += priorBodies - count;
                peakBodies = Math.Max(peakBodies, count); priorBodies = count;
            }
            if (!fixture.Scene.Ready) continue;
            presentation.Advance(now);
            float minX = float.MaxValue, maxX = float.MinValue;
            for (int n = 0; n < 16; n++)
            {
                var body = fixture.Scene.Bodies[n];
                if (!body.Active) { generations[n] = 0; continue; }
                V2 point = NetworkPrediction.BufferedPresentationPosition(n, body, presentation, prediction);
                if (generations[n] != body.Generation && presentation.OwnedRenderServerTimeSeconds <= fixture.Scene.ServerTick * .04)
                    Check((point - body.Position).Length < .001, "A new split life inherited an old forward lead");
                generations[n] = body.Generation;
                minX = Math.Min(minX, point.X - body.Radius); maxX = Math.Max(maxX, point.X + body.Radius);
            }
            V2 target = new((minX + maxX) / 2, 100);
            V2 next = NetworkPresentation.SmoothCamera(camera, target, ref cameraVelocity, 1f / 60);
            if (now > 1.5 && now < 3)
            {
                peakRawJump = Math.Max(peakRawJump, Math.Abs(target.X - previousTargetX));
                peakCameraJump = Math.Max(peakCameraJump, Math.Abs(next.X - camera.X));
            }
            camera = next; previousTargetX = target.X;
        }
        Check(peakBodies == 2 && births == 1 && merges >= 1 && priorBodies == 1,
            $"Real split/merge fixture missed a lifecycle: peak={peakBodies} births={births} merges={merges} final={priorBodies}");
        Check(peakRawJump > .5 && peakCameraJump < peakRawJump * .5,
            "Camera retained the immediate enclosing-rectangle jump at a real split");
        Console.WriteLine($"ACTION_CAMERA realSplitBirths={births} realMerges={merges} rawPeakFrameJump={peakRawJump:F5} followedPeakFrameJump={peakCameraJump:F5}");
    }

    private static void OwnedLateRecovery()
    {
        var fixture = new Fixture(100); var presentation = new NetworkPresentation(); var prediction = new NetworkPrediction();
        for (int tick = 1; tick <= 20; tick++)
        {
            fixture.Step(new PlayerCommand { Direction = new V2(1, 0) });
            presentation.Capture(fixture.Scene, tick * .04); presentation.Advance(tick * .04);
            _ = NetworkPrediction.BufferedPresentationPosition(0, fixture.Scene.Bodies[0], presentation, prediction);
        }
        presentation.Advance(.89);
        var before = NetworkPrediction.BufferedPresentationPosition(0, fixture.Scene.Bodies[0], presentation, prediction);
        // The owned playhead is ahead of the latest pose while the remote
        // playhead is not necessarily ahead. Recover each lane independently.
        fixture.Step(new PlayerCommand { Direction = new V2(0, 1) });
        presentation.Capture(fixture.Scene, .89);
        var after = NetworkPrediction.BufferedPresentationPosition(0, fixture.Scene.Bodies[0], presentation, prediction);
        Check((after - before).Length < .0001, "A late owned turn snapped because only the remote clock recovered");
    }

    private sealed class Fixture
    {
        public readonly MatchSimulation Simulation;
        public readonly ReplicatedScene Scene = new();
        public int FeedBirths;
        private readonly RoomSpec spec;
        private ViewSnapshot? previous;
        private uint state;
        private readonly HashSet<int> seenFeeds = new();
        public Fixture(float mass)
        {
            Simulation = new(new MatchConfig(GameMode.Free, players: 1, foodCount: 0, playerStartMass: mass, uniformStartMass: true));
            Simulation.Bodies[0].Position = Simulation.Bodies[0].Previous = new V2(100, 100);
            spec = new("ACTION-PRESENTATION", "ACTION-PRESENTATION", 1, "free", 1, 0, mass,
                [new("action", 0, "action")]);
        }
        public void Step(PlayerCommand command)
        {
            Array.Clear(Simulation.VirusActive); Simulation.Step(command);
            foreach (var feed in Simulation.Pellets)
                if (feed.Active && seenFeeds.Add(feed.LifeGeneration)) FeedBirths++;
            var current = SceneReplication.Capture(Simulation, spec, 0, previous?.View);
            uint next = ++state;
            var message = new Envelope { ProtocolVersion = 1, RoomId = spec.RoomId, RoomGeneration = 1,
                SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1, ServerTick = current.Tick };
            if (previous == null) message.Baseline = SceneReplication.Baseline(current, Simulation, 0, next);
            else message.Delta = SceneReplication.Delta(previous, current, Simulation, next - 1, next);
            Scene.Apply(Envelope.Parser.ParseFrom(message.ToByteArray())); previous = current;
        }
    }
}
