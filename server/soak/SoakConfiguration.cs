using System.Text.Json;

namespace Ball.Soak;

internal sealed record SoakConfiguration(string Scenario, string HostDll, string Dotnet, string Output,
    int Clients, int Rounds, int RoundSeconds, float StartMass, string Mode, int Players,
    string Payload, string Workload, float CameraAspect, string OwnedPacking)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { IncludeFields = true, WriteIndented = false };
    public bool Dense => Scenario == "dense-capacity";
    public bool NormalPayload => Payload == "normal";
    public bool RequestOwnedPacking => NormalPayload && OwnedPacking != "off";
    public bool MixedActions => Workload == "mixed";
    public int ProductionPlayers => Mode == "teams" ? 40 : 50;
    public const int RulesVersion = 2;
    public const int DurationSeconds = 720;
    public int MaximumBodies => Players * 16;
    public int SeedBodies => Players * 8;
    public bool FullSoakRequested => !Dense && Players == ProductionPlayers && Clients == Players &&
        NormalPayload && MixedActions && Rounds == 3 && RoundSeconds == 600;
    public string Scope => Dense ? "synthetic_dense_capacity_pilot" : !MixedActions ? "ordinary_movement_pressure" :
        !NormalPayload ? "ordinary_legacy_payload_comparison" : Players != ProductionPlayers ? "ordinary_legacy_capacity" :
        FullSoakRequested ? "three_round_30_minute_host_soak" : "ordinary_short_pilot";

    public static SoakConfiguration Parse(string[] arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < arguments.Length; index += 2)
        {
            if (!arguments[index].StartsWith("--", StringComparison.Ordinal) || index + 1 == arguments.Length ||
                !values.TryAdd(arguments[index], arguments[index + 1]))
                throw new ArgumentException("Use unique --option value pairs");
        }
        string[] supported = ["--scenario", "--host-dll", "--dotnet", "--output", "--clients", "--rounds", "--round-seconds", "--start-mass",
            "--mode", "--players", "--payload", "--workload", "--camera-aspect", "--owned-packing"];
        if (values.Keys.Any(key => !supported.Contains(key))) throw new ArgumentException("Unknown soak option");
        string Get(string key, string fallback) => values.GetValueOrDefault(key, fallback);
        string scenario = Get("--scenario", "ordinary");
        if (scenario is not ("ordinary" or "dense-capacity")) throw new ArgumentException("Unknown soak scenario");
        string mode = Get("--mode", "free"), payload = Get("--payload", "normal"), workload = Get("--workload", "mixed");
        string packing = Get("--owned-packing", payload == "normal" ? "on" : "off");
        if (packing is not ("on" or "off" or "auto") || (payload == "legacy" && packing != "off"))
            throw new ArgumentException("Use --owned-packing on|off|auto (legacy payload requires off)");
        if (mode is not ("free" or "teams") || payload is not ("normal" or "legacy") || workload is not ("mixed" or "movement"))
            throw new ArgumentException("Use --mode free|teams, --payload normal|legacy, --workload mixed|movement");
        int players = int.Parse(Get("--players", mode == "teams" ? "40" : "50"));
        if (mode == "teams" ? players != 40 : players != 50)
            throw new ArgumentException("Production capacity is free=50, teams=40 (8x5)");
        float aspect = float.Parse(Get("--camera-aspect", (2712f / 1220f).ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
        if (!float.IsFinite(aspect) || aspect < .25f || aspect > 8) throw new ArgumentOutOfRangeException("--camera-aspect");
        if (!values.ContainsKey("--host-dll")) throw new ArgumentException("--host-dll must explicitly identify the private host artifact");
        string host = Path.GetFullPath(values["--host-dll"]);
        string output = Path.GetFullPath(Get("--output", "work/room-soak-" + DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffZ")));
        string dotnet = Get("--dotnet", Environment.GetEnvironmentVariable("BALL_DOTNET") ??
            Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        int clients = int.Parse(Get("--clients", players.ToString())), rounds = int.Parse(Get("--rounds", scenario == "ordinary" ? "3" : "1"));
        int seconds = int.Parse(Get("--round-seconds", scenario == "ordinary" ? "600" : "60"));
        float mass = float.Parse(Get("--start-mass", scenario == "ordinary" ? "100" : "8192"), System.Globalization.CultureInfo.InvariantCulture);
        if (!File.Exists(host)) throw new FileNotFoundException("Build the explicitly selected private host first", host);
        if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Output already exists; evidence is never overwritten");
        if (clients < 2 || clients > players || rounds < 1 || rounds > 3 || seconds < 10 || seconds > 600 ||
            !float.IsFinite(mass) || mass < 1 || mass > 30000)
            throw new ArgumentOutOfRangeException(nameof(arguments));
        if (scenario == "dense-capacity" && (clients != players || rounds != 1 || seconds > 120 || mass != 8192))
            throw new ArgumentException("Dense pilot requires every selected seat, one 10..120 second round, and the fixed 8192 native seed mass");
        return new(scenario, host, dotnet, output, clients, rounds, seconds, mass, mode, players, payload, workload, aspect, packing);
    }
}
