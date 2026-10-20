using System.Diagnostics;

namespace Ball.RoomServer;

public sealed partial class RoomActor
{
    private long diagnosticWindow = Stopwatch.GetTimestamp(), lastSlowLog;
    private int diagnosticFirstTick, diagnosticLoops, diagnosticSlowLoops, diagnosticBaselines;
    private double diagnosticWorkMillis, diagnosticMaxWorkMillis, diagnosticSimulationMillis, diagnosticPublishMillis,
        diagnosticMaxSimulation, diagnosticMaxPublish;
    private void ObserveDiagnosticSimulation(double ms)
    { diagnosticSimulationMillis += ms; diagnosticMaxSimulation = Math.Max(diagnosticMaxSimulation, ms); }
    private void ObserveDiagnosticPublish(double ms)
    { diagnosticPublishMillis += ms; diagnosticMaxPublish = Math.Max(diagnosticMaxPublish, ms); }

    private void LogRuntimeLoop(long started)
    {
        double work = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        diagnosticLoops++; diagnosticWorkMillis += work;
        diagnosticMaxWorkMillis = Math.Max(diagnosticMaxWorkMillis, work);
        if (work > 40) diagnosticSlowLoops++;
        long now = Stopwatch.GetTimestamp();
        if (work >= 80 && (lastSlowLog == 0 || Stopwatch.GetElapsedTime(lastSlowLog, now).TotalSeconds >= 10))
        {
            lastSlowLog = now;
            logger.LogWarning("room_slow_loop room={RoomId} generation={Generation} tick={Tick} work_ms={WorkMs:F2} sessions={Sessions}",
                Spec.RoomId, Spec.RoomGeneration, simulation.Tick, work, sessions.Count);
        }
        double seconds = Stopwatch.GetElapsedTime(diagnosticWindow, now).TotalSeconds;
        if (seconds < 30) return;
        logger.LogInformation("room_runtime room={RoomId} generation={Generation} tick={Tick} phase={Phase} window_s={WindowSeconds:F1} tick_hz={TickHz:F2} players={Players} watchers={Watchers} work_mean_ms={WorkMean:F2} work_max_ms={WorkMax:F2} loops_over_40ms={SlowLoops} simulation_mean_ms={SimulationMean:F2} simulation_max_ms={SimulationMax:F2} publish_mean_ms={PublishMean:F2} publish_max_ms={PublishMax:F2} baselines={Baselines} pending_scene_bytes={PendingBytes} bodies={Bodies} feed_pool_slots={FeedSlots} checkpoint_tick={CheckpointTick}",
            Spec.RoomId, Spec.RoomGeneration, simulation.Tick, simulation.Phase, seconds, (simulation.Tick - diagnosticFirstTick) / seconds,
            sessions.Values.Count(s => s.Claims.Role == "player"), sessions.Values.Count(s => s.Claims.Role == "watch"),
            diagnosticWorkMillis / diagnosticLoops, diagnosticMaxWorkMillis, diagnosticSlowLoops, diagnosticSimulationMillis / diagnosticLoops, diagnosticMaxSimulation,
            diagnosticPublishMillis / diagnosticLoops, diagnosticMaxPublish, diagnosticBaselines,
            sessions.Values.Sum(s => (long)s.PendingBytes), simulation.Bodies.Count(b => b.Active),
            simulation.Pellets.Length - simulation.Config.FoodCount, lastCheckpointTick);
        diagnosticWindow = now; diagnosticFirstTick = simulation.Tick;
        diagnosticLoops = diagnosticSlowLoops = diagnosticBaselines = 0;
        diagnosticWorkMillis = diagnosticMaxWorkMillis = diagnosticSimulationMillis = diagnosticPublishMillis =
            diagnosticMaxSimulation = diagnosticMaxPublish = 0;
    }
}
