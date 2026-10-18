using System.Text.Json;
using Ball.Domain;
using Ball.Training;

// A local stdio environment, deliberately independent of accounts, transport and room hosts.
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
var ids = new IdentitySource();
Arena[] arenas = [];
int nextSeed = 1000, episodeTicks = 3000, decisionTicks = 10;
string mode = "model";
while (Console.ReadLine() is { } line)
{
    try
    {
        using var document = JsonDocument.Parse(line);
        var request = document.RootElement;
        switch (request.GetProperty("op").GetString())
        {
            case "reset":
                int count = request.TryGetProperty("arenas", out var n) ? n.GetInt32() : 4;
                nextSeed = request.TryGetProperty("seed", out var seed) ? seed.GetInt32() : 1000;
                int seconds = request.TryGetProperty("seconds", out var secondsNode) ? secondsNode.GetInt32() : 120;
                decisionTicks = request.TryGetProperty("decisionTicks", out var dt) ? dt.GetInt32() : 10;
                mode = request.TryGetProperty("mode", out var m) ? m.GetString()! : "model";
                if (count < 1 || count > 16 || seconds < 1 || seconds > 720 || decisionTicks < 1 || decisionTicks > 25 ||
                    !new[] { "model", "scripted", "production" }.Contains(mode)) throw new ArgumentException("invalid reset");
                episodeTicks = seconds * 25;
                ids = new IdentitySource();
                arenas = Enumerable.Range(0, count).Select(i => new Arena(i, nextSeed++, i % 8, episodeTicks, mode, ids)).ToArray();
                Reply(arenas.SelectMany(a => a.Decisions(0)).ToArray(), [], [], new { observationSize = 64, actions = 6,
                    rules = MatchSimulation.ReplayRulesVersion, difficulty = "High", players = 40, teams = 8,
                    initialScore = 50, food = 3400, viruses = 18, duration = 720, decisionTicks, mode });
                break;
            case "step":
                var actions = new Dictionary<int, int>();
                if (request.TryGetProperty("actions", out var inputs))
                    foreach (var input in inputs.EnumerateArray())
                    {
                        int action = input[1].GetInt32();
                        if (action < 0 || action >= 6 || !actions.TryAdd(input[0].GetInt32(), action))
                            throw new ArgumentException("invalid or duplicated action");
                    }
                var decisions = new List<AgentFrame>(); var terminals = new List<AgentFrame>(); var episodes = new List<object>();
                foreach (var arena in arenas)
                {
                    if (arena.Done)
                    {
                        arena.Reset(nextSeed++, (arena.Team + 1) % 8);
                        decisions.AddRange(arena.Decisions(0));
                    }
                    else arena.Advance(decisionTicks, actions, decisions, terminals, episodes);
                }
                Reply(decisions, terminals, episodes, null);
                break;
            case "selftest":
                Reply([], [], [], SelfTests.Run());
                break;
            case "close":
                Console.WriteLine("{\"ok\":true}"); return;
            default: throw new ArgumentException("unknown operation");
        }
    }
    catch (Exception e)
    {
        Console.Error.WriteLine(e);
        Console.WriteLine(JsonSerializer.Serialize(new { error = e.Message }, json));
    }
}
void Reply(IEnumerable<AgentFrame> decisions, IEnumerable<AgentFrame> terminals, IEnumerable<object> episodes, object? metadata)
    => Console.WriteLine(JsonSerializer.Serialize(new { decisions, terminals, episodes, metadata }, json));
