using Ball.Domain;
using Ball.RoomServer;
using Ball.Network.V1;

internal static class NativeClockWireChecks
{
    internal static void Run()
    {
        // Frozen SetScore -> ResetTogetherTime original ARM64 outputs.
        // Ordinary coefficient=1 and previous action clock=0ms. Float division
        // of these stored second values used to publish one tick too late.
        var cases = new (int Mass, int DeadlineMs, uint FirstTick)[] {
            (46,20200,505), (281,48400,1210), (777,80160,2004),
            (843,83480,2087), (870,84800,2120), (1348,105480,2637),
            (1552,113160,2829), (2028,129320,3233)
        };
        foreach (var expected in cases)
        {
            var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, players:1,
                foodCount:0, playerStartMass:expected.Mass*2, uniformStartMass:true));
            Array.Clear(simulation.VirusActive);
            simulation.Bodies[0].Velocity = simulation.Bodies[0].LastVelocity = new V2(3,0);
            simulation.Step(new PlayerCommand { Direction=new V2(1,0), Split=true, SplitRatio=.5f });
            var spec = new RoomSpec("NATIVE-CLOCK", "NATIVE-CLOCK", 1, "free", 1, 0, expected.Mass*2,
                new[] {new MemberSpec("p0",0,"clock")});
            var records = SceneReplication.CaptureWorld(simulation,spec).Entities
                .Where(entity=>entity.Record.Kind==EntityKind.Body).Select(entity=>entity.Record).ToArray();
            if (records.Length!=2 || simulation.Bodies.Take(2).Any(body=>
                Math.Round(body.MergeAt*1000d)!=expected.DeadlineMs) ||
                records.Any(entity=>entity.MergeTick!=expected.FirstTick))
                throw new InvalidOperationException("Native merge eligibility changed in wire projection, mass="+expected.Mass);
        }
        Console.WriteLine("NATIVE_CLOCK_WIRE_CHECKS PASS original_mass_deadlines integer_ms_ready_tick cases="+cases.Length);
    }
}
