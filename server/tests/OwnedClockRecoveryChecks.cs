using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// Clock rates and topology transitions are exercised without Unity's wall
// clock. All trajectories still come from the real shared owned physics.
public static class OwnedClockRecoveryChecks
{
    public static void Run()
    {
        var failures = new List<Exception>();
        void Case(string name, Action action)
        {
            try { action(); }
            catch (Exception error) { failures.Add(new Exception(name + ": " + error.Message, error)); }
        }
        Case("44ms_authority_10ms_render", () => SlowAuthority(.010));
        Case("44ms_authority_16ms_render", () => SlowAuthority(.016));
        Case("no_capture_future_merge_entry", FutureMergeEntry);
        Case("no_capture_fence_exit_and_reentry", FenceExitAndReentry);
        if (failures.Count != 0) throw new AggregateException("Owned clock/recovery regression", failures);
        Console.WriteLine("OWNED_CLOCK_RECOVERY_CHECKS PASS slow_authority_44ms render_10_16ms bounded_lead late_turn silence_resume native_merge_continuity counterfactual_correction");
    }

    private static MatchSimulation World(float mass = 100)
    {
        var source = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4417, duration: 120,
            players: 1, foodCount: 0, playerStartMass: mass, uniformStartMass: true));
        source.SetHumanControlled(0, true);
        var checkpoint = source.CaptureCheckpoint(); checkpoint.Tick = 100;
        var body = checkpoint.Bodies[0];
        body.Position = body.Previous = new V2(125, 125);
        body.Velocity = body.LastVelocity = new V2(7, 0);
        body.Impulse = body.Steering = new V2(); body.MergeAt = 1000;
        checkpoint.Bodies[0] = body;
        checkpoint.Directions[0] = new V2(1, 0);
        Array.Clear(checkpoint.VirusActive);
        source.RestoreCheckpoint(checkpoint);
        return source;
    }

    private static ReplicatedScene Scene(MatchSimulation source, string id)
    {
        var spec = new RoomSpec(id, id, 1, "free", 1, 0, source.Config.PlayerStartMass,
            [new MemberSpec("clock-player", 0, "Clock")], true, 4417);
        var owned = new OwnedPredictionState { Physics = ByteString.CopyFrom(source.CaptureOwnedState(0).Encode()) };
        var view = SceneReplication.Capture(source, spec, 0, null, owned);
        var envelope = new Envelope { ProtocolVersion = 1, RoomId = id, RoomGeneration = 1, SessionGeneration = 1,
            SubscriptionGeneration = 1, BaselineId = 1, ServerTick = (uint)source.Tick,
            Baseline = SceneReplication.Baseline(view, source, 0, 1) };
        envelope.Baseline.IndependentControls = true;
        var scene = new ReplicatedScene(); scene.Apply(envelope);
        return scene;
    }

    private static void SlowAuthority(double renderStep)
    {
        var source = World(); var prediction = new NetworkOwnedPrediction();
        const double start = 100, spacing = .044;
        const int snapshots = 320;
        double nextCapture = start, lastCapture = start, maxLead = 0, totalLead = 0;
        int captures = 0, measured = 0, capped = 0;
        var command = new[] { new PlayerCommand { Direction = new V2(1, 0) } };
        for (double now = start; now <= start + snapshots * spacing; now += renderStep)
        {
            while (captures < snapshots && nextCapture <= now + 1e-8)
            {
                if (captures != 0) source.Step(command);
                prediction.Capture(Scene(source, "CLOCK-SLOW"), nextCapture, .08);
                lastCapture = nextCapture; nextCapture = start + ++captures * spacing;
            }
            prediction.Advance(now);
            Check(prediction.TryBodySample(0, out var sample) && sample.Active, "Continuous slow authority lost owned sampling");
            if (captures >= 100)
            {
                maxLead = Math.Max(maxLead, prediction.LeadSeconds); totalLead += prediction.LeadSeconds; measured++;
                if (prediction.LeadSeconds >= NetworkOwnedPrediction.MaxLeadSeconds - .000001) capped++;
            }
        }
        double mean = totalLead / measured;
        Console.WriteLine("OWNED_CLOCK_SAMPLE render_ms=" + (renderStep * 1000).ToString("0") +
            " snapshots=" + captures + " lead_mean_ms=" + (mean * 1000).ToString("0.000") +
            " lead_max_ms=" + (maxLead * 1000).ToString("0.000") + " capped_frames=" + capped);
        Check(mean < .12 && maxLead < .18 && capped == 0,
            "Clock accumulated drift into the fixed prediction cap instead of following authority rate");

        // No new scene: even a turn submitted after the six-tick horizon's
        // nominal local timestamp must affect the latest bounded hypothesis.
        prediction.Advance(lastCapture + .25);
        Check(prediction.TryBodySample(0, out var beforeTurn), "Live bounded gap lost owned sample");
        prediction.Submit(new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection, DirectionY = 32767 }, lastCapture + .27);
        prediction.Advance(lastCapture + .28);
        Check(prediction.TryBodySample(0, out var afterTurn) && afterTurn.Velocity.Y > beforeTurn.Velocity.Y + .1f,
            "No new scene left a late turn unresponsive at the bounded horizon");
        prediction.Advance(lastCapture + .321);
        Check(!prediction.Active && !prediction.TryBodySample(0, out _), "Silence beyond320ms did not disable sampling");
        for (int i = 0; i < 8; i++) source.Step(command);
        prediction.Capture(Scene(source, "CLOCK-SLOW"), lastCapture + .352, .08);
        prediction.Advance(lastCapture + .352);
        Check(prediction.TryBodySample(0, out var resumed) && resumed.Generation == source.Bodies[0].Generation &&
            (resumed.Position - source.Bodies[0].Position).Length < 2,
            "Recovery retained an unbounded old prediction or extrapolated across silence");
        // The renderer's fallback-to-owned seam cannot be established by this
        // class alone: it has no callback carrying the actually drawn fallback
        // pose. This assertion only bounds recovery relative to authority.
    }

    private static void FutureMergeEntry()
    {
        var source = World(4000); var checkpoint = source.CaptureCheckpoint();
        var first = checkpoint.Bodies[0]; first.Generation = 1; first.MergeAt = 4.24f;
        first.Velocity = first.LastVelocity = new V2(14, 0);
        var second = first; second.Mass = 100; second.Generation = 2; second.Position = second.Previous = new V2(125.2f, 125);
        checkpoint.Bodies[0] = first; checkpoint.Bodies[1] = second; checkpoint.Generation = 2;
        source.RestoreCheckpoint(checkpoint);
        var baseline = source.CaptureOwnedState(0); var kernel = new OwnedPredictionSimulation(); kernel.Install(baseline);
        for (int step = 1; step <= 5; step++) Check(kernel.Step(new PlayerCommand { Direction = new V2(1, 0) }, 100 + step), "Fixture step refused");
        Check(kernel.GetBody(1).Active, "Future-merge fixture merged before its sixth step");
        Check(kernel.Step(new PlayerCommand { Direction = new V2(1, 0) }, 106) && !kernel.GetBody(1).Active,
            "Future-merge fixture failed to merge on its sixth step");
        var prediction = new NetworkOwnedPrediction(); prediction.Capture(Scene(source, "CLOCK-MERGE"), 100, 0);
        Body previous = default; bool havePrevious = false; float maxJump = 0;
        for (int frame = 0; frame <= 18; frame++)
        {
            prediction.Advance(100 + frame * .016);
            int steps=(int)Math.Ceiling((prediction.RenderServerTimeSeconds-baseline.Tick*.04)/.04-1e-8);
            var expected=new OwnedPredictionSimulation(); expected.Install(baseline);
            for(int step=1;step<=steps;step++) expected.Step(new PlayerCommand { Direction=new V2(1,0) },100+step);
            Check(prediction.TryBodySample(0, out var body) &&
                prediction.TryBodySample(1,out _) == expected.GetBody(1).Active,
                "Future merge display did not follow the real shared physics topology");
            Check(body.Generation == baseline.GetBody(0).Generation && body.Mass == expected.GetBody(0).Mass,
                "Future merge did not retain the receiver life and native-derived mass");
            if (havePrevious) maxJump = Math.Max(maxJump, (body.Position - previous.Position).Length);
            previous = body; havePrevious = true;
        }
        Console.WriteLine("OWNED_TOPOLOGY_TRANSITION_SAMPLE max_jump=" + maxJump.ToString("0.000000"));
        Check(maxJump < .45f, "Crossing the future-merge fence jumped back to an old authority pose without a new Capture");
    }

    private static void FenceExitAndReentry()
    {
        var source = World(400); var checkpoint = source.CaptureCheckpoint();
        var first = checkpoint.Bodies[0]; first.Generation = 1; first.MergeAt = 0;
        first.Velocity = first.LastVelocity = new V2(10, 0);
        var second = first; second.Mass = 100; second.Generation = 2;
        second.Position = second.Previous = new V2(129.63f, 125);
        second.Velocity = second.LastVelocity = new V2();
        checkpoint.Bodies[0] = first; checkpoint.Bodies[1] = second; checkpoint.Generation = 2;
        source.RestoreCheckpoint(checkpoint);
        var baseline = source.CaptureOwnedState(0);
        var right = new OwnedPredictionSimulation(); right.Install(baseline);
        for (int step = 1; step <= 5; step++) right.Step(new PlayerCommand { Direction = new V2(1, 0) }, 100 + step);
        Check(right.GetBody(1).Active, "Fence-exit fixture merged before the selected last step");
        var up = new OwnedPredictionSimulation(); up.Install(right.Capture());
        right.Step(new PlayerCommand { Direction = new V2(1, 0) }, 106);
        up.Step(new PlayerCommand { Direction = new V2(0, 1) }, 106);
        Check(!right.GetBody(1).Active && up.GetBody(1).Active,
            "A real last-step turn must change future topology to exercise both fence directions");

        var prediction = new NetworkOwnedPrediction(); prediction.Capture(Scene(source, "CLOCK-FENCE-EXIT"), 100, 0);
        for (int frame = 0; frame <= 13; frame++) prediction.Advance(100 + frame * .016);
        Check(prediction.TryBodySample(0, out var fenced) && !prediction.TryBodySample(1,out _), "Native predicted merge did not remove the known sibling");
        prediction.Submit(new ControlFrame { ControlSeq = 1, Steering = SteeringIntent.SetDirection, DirectionY = 32767 }, 100.209);
        prediction.Advance(100.224);
        Check(prediction.TryBodySample(0, out var exited) && prediction.TryBodySample(1, out _), "Changed local hypothesis did not restore the known sibling");
        float exitJump = (exited.Position - fenced.Position).Length;
        prediction.Submit(new ControlFrame { ControlSeq = 2, Steering = SteeringIntent.SetDirection, DirectionX = 32767 }, 100.225);
        prediction.Advance(100.240);
        Check(prediction.TryBodySample(0, out var reentered) && !prediction.TryBodySample(1, out _), "Native self-merge hypothesis failed to reapply");
        float reentryJump = (reentered.Position - exited.Position).Length;
        Check(exited.Mass == first.Mass && reentered.Generation == first.Generation &&
            exited.Generation == first.Generation && reentered.Mass == right.GetBody(0).Mass,
            "Self-merge correction changed receiver life or ignored shared physics mass");
        Console.WriteLine("OWNED_TOPOLOGY_BIDIRECTIONAL_SAMPLE exit_jump=" + exitJump.ToString("0.000000") +
            " reentry_jump=" + reentryJump.ToString("0.000000"));
        Check(exitJump < .45f && reentryJump < .45f,
            "Control-induced fence exit/reentry jumped without a new authority Capture");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
