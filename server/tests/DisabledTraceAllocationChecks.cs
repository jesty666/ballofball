using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Ball.Domain;

// The feed is actually emitted on every replay. This is not the blocked/no-birth path.
public static class DisabledTraceAllocationChecks
{
    private static readonly FieldInfo Budget = typeof(MatchSimulation).GetField("debugTraceBudget", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo Kernel = typeof(OwnedPredictionSimulation).GetField("kernel", BindingFlags.Instance | BindingFlags.NonPublic)!;
    public static void Run()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            VerifyEnabledTranscript();
            long disabled = MeasureOwnedFeed(false), exhausted = MeasureOwnedFeed(true);
            Console.WriteLine($"DISABLED_TRACE_ALLOC owned_actual_feed_copy_trace disabled={disabled}B exhausted_callback={exhausted}B iterations=2000");
            Check(disabled == 0 && exhausted == 0, "Disabled or exhausted trace formatted strings during actual owned feed replay");
            Console.WriteLine("DISABLED_TRACE_ALLOCATION_CHECKS PASS actual_feed 2000_reinstalls caller_owned_trace identical_physics enabled_transcript domain_budget_128 exhausted_callback");
        }
        finally { CultureInfo.CurrentCulture = original; }
    }
    private static MatchSimulation MovingSimulation()
    {
        var sim = new MatchSimulation(new MatchConfig(GameMode.Free, seed:443, players:1, foodCount:0, playerStartMass:1000, uniformStartMass:true));
        sim.SetHumanControlled(0, true);
        var cp = sim.CaptureCheckpoint(); cp.Tick = 100; Array.Clear(cp.VirusActive);
        cp.Bodies[0].Position = cp.Bodies[0].Previous = new V2(125, 125);
        cp.Bodies[0].Velocity = cp.Bodies[0].LastVelocity = new V2(7, 0);
        sim.RestoreCheckpoint(cp);
        return sim;
    }
    private static long MeasureOwnedFeed(bool exhaustedCallback)
    {
        var sim = MovingSimulation(); var baseline = sim.CaptureOwnedState(0);
        var predictor = new OwnedPredictionSimulation(); predictor.Install(baseline);
        var kernel = (MatchSimulation)Kernel.GetValue(predictor)!;
        int callbacks = 0;
        if (exhaustedCallback) { kernel.DebugTrace = _ => callbacks++; Budget.SetValue(kernel, 0); }
        var command = new PlayerCommand { Direction = new V2(1, 0), Feed = true };
        var source = new SimulationActionSource(8, 0, 1, 1);
        var attempts = new SimulationActionAttempt[SimulationActionTrace.MaxAttempts];
        var births = new SimulationBirth[SimulationActionTrace.MaxBirths];
        for (int i=0; i<200; i++) Replay();
        byte[] expected = predictor.Capture().Encode();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i=0; i<2000; i++) Replay();
        long allocated = GC.GetAllocatedBytesForCurrentThread()-before;
        Check(callbacks == 0, "An exhausted non-null callback received a trace");
        Check(expected.AsSpan().SequenceEqual(predictor.Capture().Encode()), "Repeated feed replay changed physical output");
        return allocated;

        void Replay()
        {
            predictor.Install(baseline);
            Check(predictor.Step(command, 101, source), "Actual owned feed replay did not advance");
            predictor.CopyActionTrace(attempts, births, out int attemptCount, out int birthCount);
            Check(attemptCount == 1 && birthCount == 1 && attempts[0].FeedPulseOpened && births[0].PostStepAlive,
                "Allocation probe did not emit one real scoped feed");
        }
    }
    private static void VerifyEnabledTranscript()
    {
        var enabled = MovingSimulation(); var disabled = MovingSimulation();
        var logs = new List<string>(); enabled.DebugTrace = logs.Add;
        var commands = new[]{ new PlayerCommand { Direction = new V2(1, 0), Feed = true } };
        for (int i=0; i<160; i++) { enabled.Step(commands); disabled.Step(commands); }
        Console.WriteLine("DISABLED_TRACE_TRANSCRIPT " + string.Join(" | ", logs.GetRange(0, 3)) + " count=" + logs.Count);
        Check(logs.Count == 128 && (int)Budget.GetValue(enabled)! == 0, "Existing Domain trace budget changed");
        Check(logs[0] == "BALL_SIM step tick=101 dir=1,0 centered=0 split=0 feed=1", "Step trace format/order changed");
        Check(logs[1] == "BALL_SIM feed tick=101 body=0 targetRelative=0 pos=125,125 target=147.422,125 axis=1,0", "Feed trace format/order changed");
        Check(logs[2] == "BALL_SIM step tick=102 dir=1,0 centered=0 split=0 feed=1", "Following step trace order changed");
        Check(enabled.CaptureOwnedState(0).Encode().AsSpan().SequenceEqual(disabled.CaptureOwnedState(0).Encode()),
            "Debug tracing changed physical state");
        int count = logs.Count; enabled.Step(commands);
        Check(logs.Count == count, "Exhausted Domain budget emitted another log");
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
