using Ball.Domain;

namespace Ball.Training;

internal sealed class IdentitySource
{
    int agent, group;
    public int Agent() => checked(++agent);
    public int Group() => checked(++group);
}

internal sealed record AgentFrame(int Id, int Group, float[] Obs, bool[] Mask, float Reward, float GroupReward, bool Interrupted = false);

internal sealed class Arena
{
    public MatchSimulation Sim { get; private set; } = null!;
    public int Team { get; private set; }
    public bool Done { get; private set; }
    public int Seed { get; private set; }
    readonly int index, limit;
    readonly string mode;
    readonly IdentitySource identities;
    readonly int[] agentIds = new int[5], versions = new int[5];
    readonly bool[] wasAlive = new bool[5];
    readonly TacticalController[] controllers = new TacticalController[5];
    readonly PlayerCommand[] commands = new PlayerCommand[40];
    readonly int[] selected = new int[5];
    int groupId, deaths, kills, transfers, feeds, splits, reversals, changes, birthCount;
    float rewardTotal, birthMass;
    readonly int[] actionCounts = new int[6];
    readonly V2[] lastDirections = new V2[5];
    readonly int[] lastBody = new int[5], lastGeneration = new int[5];
    public Arena(int index, int seed, int team, int limit, string mode, IdentitySource identities)
    { this.index = index; this.limit = limit; this.mode = mode; this.identities = identities; Reset(seed, team); }

    public void Reset(int seed, int team)
    {
        Seed = seed; Team = team; groupId = identities.Group(); Done = false;
        Sim = NewSimulation(seed);
        // All five slots are external controllers. Leaving rule bots in this team would
        // trigger the human-helper policy and give the learner an unfair source of mass.
        for (int owner = 0; owner < 40; owner++) Sim.SetHumanControlled(owner, mode != "production" && owner / 5 == team);
        for (int role = 0; role < 5; role++)
        {
            controllers[role] = new TacticalController(Sim, team * 5 + role, role, seed);
            agentIds[role] = identities.Agent(); versions[role] = Sim.SpawnVersions[team * 5 + role];
            wasAlive[role] = true; lastDirections[role] = new V2(); selected[role] = 0; lastBody[role] = -1;
        }
        deaths = kills = transfers = feeds = splits = reversals = changes = birthCount = 0;
        rewardTotal = birthMass = 0; Array.Clear(actionCounts); Array.Clear(commands);
    }
    public static MatchSimulation NewSimulation(int seed) => new(new MatchConfig(GameMode.Teams, seed: seed,
        duration: 720, players: 40, foodCount: 3400, playerStartMass: 50, uniformStartMass: true,
        minimumViruses: 18, aiDifficulty: BotDifficulty.High));

    public IEnumerable<AgentFrame> Decisions(float reward)
    {
        for (int role = 0; role < 5; role++)
            if (Sim.PlayerMass[Team * 5 + role] > 0) yield return Frame(role, 0, reward);
    }
    AgentFrame Frame(int role, float reward, float groupReward, bool interrupted = false)
    {
        var perception = controllers[role].Observe();
        return new(agentIds[role], groupId, perception.Observation, perception.Mask, reward, groupReward, interrupted);
    }

    public void Advance(int ticks, Dictionary<int, int> actions, List<AgentFrame> decisions, List<AgentFrame> terminals, List<object> episodes)
    {
        float before = Sim.TeamMass[Team], granted = 0;
        var individual = new float[5]; var terminated = new bool[5];
        var ended = new List<(int role, AgentFrame frame)>();
        int previousKills = kills;
        for (int role = 0; role < 5; role++)
        {
            var controller = controllers[role]; var p = controller.Observe();
            int action = mode == "model" ? (actions.TryGetValue(agentIds[role], out var a) ? a :
                Sim.PlayerMass[Team * 5 + role] <= 0 ? 0 : throw new ArgumentException("missing live-agent action")) : controller.ScriptedAction(p);
            if (p.Mask[action]) throw new ArgumentException($"masked action {action} for {agentIds[role]}");
            if (action != selected[role]) { changes++; individual[role] -= .0005f; }
            selected[role] = action; actionCounts[action]++;
            controller.Select(action);
        }
        for (int tick = 0; tick < ticks && Sim.Tick < limit && Sim.Phase == MatchPhase.Playing; tick++)
        {
            if (mode != "production") for (int role = 0; role < 5; role++)
            {
                int owner = Team * 5 + role;
                var command = controllers[role].Command(); commands[owner] = command;
                if (command.Feed) feeds++; if (command.Split) splits++;
            }
            Sim.Step(commands);
            foreach (var ingestion in Sim.LastIngestions)
            {
                if (ingestion.EnemyEliminated && Sim.Config.TeamId(ingestion.Eater) == Team) kills++;
                if (ingestion.Eater != ingestion.Victim && Sim.Config.TeamId(ingestion.Eater) == Team &&
                    Sim.Config.TeamId(ingestion.Victim) == Team) transfers++;
            }
            for (int role = 0; role < 5; role++)
            {
                int owner = Team * 5 + role; bool alive = Sim.PlayerMass[owner] > 0;
                bool newLife = versions[role] != Sim.SpawnVersions[owner];
                if (wasAlive[role] && (!alive || newLife))
                {
                    // Capture death observation at the event, before a later respawn moves it.
                    ended.Add((role, Frame(role, 0, 0))); deaths++; individual[role] -= .05f; terminated[role] = true;
                }
                if (newLife)
                {
                    granted += Sim.Config.PlayerStartMass; birthMass += Sim.Config.PlayerStartMass; birthCount++;
                    versions[role] = Sim.SpawnVersions[owner]; agentIds[role] = identities.Agent();
                    controllers[role] = new TacticalController(Sim, owner, role, Seed);
                    lastDirections[role] = new V2(); lastBody[role] = -1;
                }
                int main = -1;
                for (int id = owner * 16; id < (owner + 1) * 16; id++) if (Sim.Bodies[id].Active &&
                    (main < 0 || Sim.Bodies[id].Mass > Sim.Bodies[main].Mass)) main = id;
                if (main >= 0)
                {
                    var body = Sim.Bodies[main]; var velocity = body.Velocity;
                    // Compare physical motion for every policy, including the production baseline.
                    if (main == lastBody[role] && body.Generation == lastGeneration[role] &&
                        velocity.LengthSquared > .04f && lastDirections[role].LengthSquared > .04f &&
                        Dot(velocity.Normalized, lastDirections[role].Normalized) < -.5f)
                    { reversals++; individual[role] -= .002f; }
                    lastBody[role] = main; lastGeneration[role] = body.Generation; lastDirections[role] = velocity;
                }
                else lastBody[role] = -1;
                wasAlive[role] = alive;
            }
        }
        // Spawning 50 score is not progress. Teammate transfers and splitting have no bonus.
        float groupReward = (Sim.TeamMass[Team] - before - granted) / 500f + (kills - previousKills) * .1f;
        rewardTotal += groupReward;
        Done = Sim.Tick >= limit || Sim.Phase != MatchPhase.Playing;
        foreach (var old in ended)
        {
            terminals.Add(old.frame with { Reward = individual[old.role], GroupReward = groupReward });
        }
        if (Done)
        {
            for (int role = 0; role < 5; role++) if (wasAlive[role])
                terminals.Add(Frame(role, terminated[role] ? 0 : individual[role], groupReward, Sim.Phase == MatchPhase.Playing));
            episodes.Add(new { arena = index, seed = Seed, team = Team, seconds = Sim.Elapsed, mode,
                teamMass = Sim.TeamMass[Team], netGrowth = Sim.TeamMass[Team] - 250 - birthMass,
                rank = Sim.TeamRank(Team * 5), deaths, enemyEliminations = kills, friendlyFragments = transfers,
                feedCommands = feeds, splitCommands = splits, directionReversals = reversals, actionChanges = changes,
                actionCounts = (int[])actionCounts.Clone(), reward = rewardTotal, respawns = birthCount,
                foodActive = Sim.Pellets.Take(3400).Count(p => p.Active), viruses = Sim.VirusActive.Count(v => v),
                truncated = Sim.Phase == MatchPhase.Playing });
        }
        else for (int role = 0; role < 5; role++) if (wasAlive[role])
            decisions.Add(Frame(role, terminated[role] ? 0 : individual[role], terminated[role] ? 0 : groupReward));
    }
    static float Dot(V2 a, V2 b) => a.X * b.X + a.Y * b.Y;
}
