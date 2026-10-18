using System.Reflection;
using System.Text.Json;
using Ball.Domain;
using Ball.RoomServer;

namespace Ball.Soak;

// Parser and metric-shape checks only. No host process, sockets, simulation
// stepping or capacity acceptance occurs through this explicit selector.
internal static class SoakConfigurationChecks
{
    public static void Run()
    {
        int assertions = 0;
        void Check(bool condition, string message) { assertions++; if (!condition) throw new InvalidOperationException(message); }
        string host = Path.GetTempFileName();
        string output = Path.Combine(Path.GetTempPath(), "ball-soak-config-check-" + Guid.NewGuid().ToString("N"));
        SoakConfiguration Parse(params string[] extra) => SoakConfiguration.Parse(["--host-dll", host, "--output", output, .. extra]);
        void Reject(params string[] extra) {
            try { Parse(extra); } catch (Exception error) when (error is ArgumentException or IOException) { assertions++; return; }
            throw new InvalidOperationException("Invalid soak configuration was accepted");
        }
        try {
            var free = Parse();
            Check(free.OwnedPacking == "on" && free.RequestOwnedPacking, "Default normal packing was not requested");
            Check(!Parse("--owned-packing", "off").RequestOwnedPacking && Parse("--owned-packing", "auto").RequestOwnedPacking,
                "Packing opt-out or backward-compatible auto changed");
            Reject("--owned-packing", "invalid"); Reject("--payload", "legacy", "--owned-packing", "on");
            Check(free.Mode == "free" && free.Players == 50 && free.Clients == 50 && free.MaximumBodies == 800 && free.SeedBodies == 400,
                "Default free capacity is not fifty real clients");
            Check(free.NormalPayload && free.MixedActions && free.FullSoakRequested && free.CameraAspect > 2.2f, "Default production payload/workload changed");
            var teams = Parse("--mode", "teams");
            Check(teams.Players == 40 && teams.Clients == 40 && teams.MaximumBodies == 640 && teams.SeedBodies == 320 && teams.FullSoakRequested,
                "Teams are not exactly eight teams of five");
            var legacy = Parse("--players", "50", "--payload", "legacy");
            Check(legacy.Players == 50 && legacy.Clients == 50 && !legacy.NormalPayload && !legacy.FullSoakRequested,
                "Explicit old fifty-seat payload must not qualify production full capacity");
            var partial = Parse("--clients", "2", "--rounds", "1", "--round-seconds", "30");
            Check(partial.Players == 50 && partial.Clients == 2 && !partial.FullSoakRequested, "Partial pilot silently shrank room capacity");
            var movement = Parse("--workload", "movement");
            Check(!movement.MixedActions && !movement.FullSoakRequested && movement.Scope == "ordinary_movement_pressure", "Movement pressure mislabeled as mixed qualification");
            var dense = Parse("--mode", "teams", "--scenario", "dense-capacity", "--workload", "movement");
            Check(dense.Dense && dense.MaximumBodies == 640 && dense.RoundSeconds == 60 && dense.StartMass == 8192, "Dense teams target is not real max fragments");
            foreach (string[] bad in new[] {
                new[] { "--mode", "other" }, new[] { "--players", "40" },new[] { "--players", "60" }, new[] { "--mode", "teams", "--players", "50" },
                new[] { "--clients", "51" }, new[] { "--mode", "teams", "--clients", "41" },
                new[] { "--payload", "other" }, new[] { "--workload", "other" }, new[] { "--camera-aspect", "NaN" },
                new[] { "--camera-aspect", "0" }, new[] { "--scenario", "dense-capacity", "--clients", "49" },
                new[] { "--scenario", "dense-capacity", "--rounds", "2" }, new[] { "--scenario", "dense-capacity", "--start-mass", "9000" },
                new[] { "--scenario", "dense-capacity", "--round-seconds", "121" }, new[] { "--mode", "free", "--mode", "teams" },
                new[] { "--unexpected", "true" } }) Reject(bad);
            Check(!Directory.Exists(output), "Pure configuration parse created output state");

            Type metricType = typeof(RoomActor).Assembly.GetType("Ball.RoomServer.RoomRuntimeMetrics")!;
            foreach (var config in new[] { free, teams, legacy }) {
                object metrics = Activator.CreateInstance(metricType, nonPublic: true)!;
                var simulation = new MatchSimulation(new MatchConfig(config.Mode == "teams" ? GameMode.Teams : GameMode.Free,
                    players: config.Players, foodCount: 0));
                metricType.GetMethod("Initialize")!.Invoke(metrics, [simulation]);
                var spec = new RoomSpec("config-check", "CONFIG-CHECK", 1, config.Mode, config.Players, 0, 100, []);
                object snapshot = metricType.GetMethod("Snapshot")!.Invoke(metrics, [spec])!;
                var json = JsonSerializer.SerializeToElement(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                int[] thresholds = json.GetProperty("authority").GetProperty("coverage").EnumerateArray()
                    .Select(item => item.GetProperty("atLeastBodies").GetInt32()).ToArray();
                int[] expected = new[] { 400, 600, 720, 800, config.SeedBodies, config.MaximumBodies }.Distinct().Order().ToArray();
                Check(thresholds.SequenceEqual(expected), "Dynamic body thresholds lost/duplicated a historical threshold");
                Check(json.GetProperty("authority").GetProperty("coverage").EnumerateArray().All(item =>
                    item.GetProperty("ticks").GetInt64() == 0 && item.GetProperty("wallMillis").GetDouble() == 0),
                    "Initialize fabricated coverage duration");
            }
        } finally { File.Delete(host); }
        Console.WriteLine("SOAK_CONFIGURATION_CHECKS PASS assertions=" + assertions + " scope=parser_and_dynamic_thresholds_only_no_capacity_run");
    }
}
