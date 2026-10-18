using System;
using System.Collections.Generic;

namespace Ball.Domain
{
    public interface ISpawnProtectionReadModel
    {
        float SpawnProtectionRemaining(int owner);
    }

    // Observational results of actual different-owner body removals. This is
    // not an input, RNG source or inferred mass delta, and is not replayed on
    // recovery. The host fans it out independently of each player's AOI.
    public readonly struct SimulationIngestion
    {
        public readonly int Tick, Eater, Victim;
        // Capture at removal time: another collision or a later respawn must
        // not turn an ordinary fragment into a kill announcement.
        public readonly bool EnemyEliminated;
        public SimulationIngestion(int tick, int eater, int victim, bool enemyEliminated)
        { Tick = tick; Eater = eater; Victim = victim; EnemyEliminated = enemyEliminated; }
    }

    public sealed partial class MatchSimulation : ISpawnProtectionReadModel
    {
        public const int RespawnProtectionTicks = 75; // Product rule: 3 s at 25 Hz.
        // Product rules are explicit: retain old native rebound/respawn
        // recordings and identify stopped-feed matches on the wire.
        public const string ReplayRulesVersion = "ball-domain-network-3-respawn3-feedstop";
        public const string LegacyRespawnRulesVersion = "ball-domain-network-3-respawn3";
        public const string FeedStopSimulationVersion = "ball-domain-network-3-feedstop";
        public static string WireSimulationVersion(MatchConfig config)
        { return config.FeedStopsAtBoundary ? FeedStopSimulationVersion : SimulationVersion; }
        private readonly List<SimulationIngestion> ingestions = new List<SimulationIngestion>(16);
        public IReadOnlyList<SimulationIngestion> LastIngestions { get { return ingestions; } }

        public int SpawnProtectionUntilTick(int owner)
        {
            if (owner < 0 || owner >= Config.Players) throw new ArgumentOutOfRangeException("owner");
            // Stored deadlines remain compatible with existing checkpoints.
            return (int)Math.Round(protectionUntil[owner] / MatchConfig.Step, MidpointRounding.AwayFromZero);
        }
        public float SpawnProtectionRemaining(int owner)
        { return Math.Max(0, SpawnProtectionUntilTick(owner) - Tick) * MatchConfig.Step; }
    }
}
