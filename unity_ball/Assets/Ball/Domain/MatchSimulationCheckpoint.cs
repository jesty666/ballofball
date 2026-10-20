using System;
using System.Collections.Generic;
using System.IO;

namespace Ball.Domain
{
    // A checkpoint contains simulation state only. Room transport/session
    // windows are owned by the room host and are deliberately kept separate.
    [Serializable]
    public sealed class MatchSimulationCheckpoint
    {
        // Deadlines cannot be migrated from an old snapshot: it contains no
        // split/merge history from which to recover their original meaning.
        public int PhysicsRevision;
        public int? InteractionSchedule, DecayPolicy;
        public int? VirusCapacityPolicy;
        public ulong NextBallOrderKey;
        public bool? FeedStopsAtBoundary;
        public bool? DynamicFeedExpansion;
        public bool? HumanTeammateSupport;
        public bool? HumanSupportGrowthCycle;
        public bool? IndependentBotTeams;
        public int? MinimumViruses;
        public int? AIDifficulty;
        public BotPlan[] BotPlans;
        public BotTeamPlan[] BotTeamPlans;
        public int AIFoodGoals,AIRecoveries,AIHarvests,AITeamTransfers;
        public int Tick, FoodVersion, StaticFoodVersion, Phase;
        public float Peak;
        public int Generation, WorldEntityGeneration;
        public Body[] Bodies;
        public Pellet[] Pellets;
        public int[] FeedProducerSlots;
        public V2[] Viruses, VirusPrevious, VirusVelocity;
        public float[] VirusMass;
        public bool[] VirusActive;
        public int[] VirusGenerations;
        public float[] PlayerMass, TeamMass;
        public V2[] TeamCenters;
        public int[] AuthoritativeBallCounts, SpawnVersions;
        public V2[] Directions, Centers, MovementTargets;
        public int[] NativePowerRaw;
        public bool[] HumanControlled, AuthoritativeBallCountKnown, AuthoritativeHydrating;
        public float[] RespawnAt, ProtectionUntil, FeedAt;
        public int[] FragmentCounts, CollisionFragmentCounts;
        // AI perception keeps target hysteresis and action cooldowns between
        // ticks. A resumable snapshot must not silently restart those decisions.
        public int AIStateRevision;
        public int[] AITargets, AITargetGenerations;
        public float[] AIActionAt;
        public BotIntent[] AIIntents;
        public BotSupportPhase[] AISupportPhases;
        public int AISplitActions, AISupportFeeds;
        public byte[] RandomOperations;
        public MatchResultCheckpoint Result;
        // Optional for old checkpoints. Missing coverage remains unknown for
        // the entire restored match instead of treating missing history as 0.
        public int[] PlayerBodyIngestions, PlayerEliminations, PlayerAliveTicks;
        public bool? PlayerStatisticsComplete;
        // Optional nonphysics metadata. JSON room recovery preserves it; the
        // diagnostic binary replay codec intentionally keeps its old format
        // and restores this counter from zero rather than historical audio.
        public int[] EnemyBodyIngestions;
    }

    [Serializable]
    public sealed class MatchResultCheckpoint
    {
        public GameMode Mode;
        public float Score, TeamScore, PeakMass, Elapsed;
        public int Rank, WinnerTeam;
        public bool Abandoned;

        public static MatchResultCheckpoint From(MatchResult result)
        {
            return result == null ? null : new MatchResultCheckpoint {
                Mode = result.Mode, Score = result.Score, TeamScore = result.TeamScore,
                PeakMass = result.PeakMass, Elapsed = result.Elapsed, Rank = result.Rank,
                WinnerTeam = result.WinnerTeam, Abandoned = result.Abandoned
            };
        }

        public MatchResult Create()
        {
            return new MatchResult(Mode, Score, TeamScore, PeakMass, Elapsed, Rank, WinnerTeam, Abandoned);
        }
    }

    public sealed partial class MatchSimulation
    {
        public const int PhysicsRevision = 3;
        public const int AIStateRevision = 1;
        public const string SimulationVersion = "ball-domain-network-3";

        // System.Random does not expose its internal state. Recording the exact
        // operation stream lets a restore replay the same state without relying
        // on runtime-private implementation details.
        private Random random;
        private readonly List<byte> randomOperations = new List<byte>();

        private double NextRandomDouble()
        {
            randomOperations.Add(0);
            return random.NextDouble();
        }

        private int NextRandomInt(int maxValue)
        {
            if (maxValue != 6) throw new InvalidOperationException("Checkpoint random stream only supports the domain's fixed color range");
            randomOperations.Add(1);
            return random.Next(maxValue);
        }

        public MatchSimulationCheckpoint CaptureCheckpoint()
        {
            return new MatchSimulationCheckpoint {
                PhysicsRevision = MatchSimulation.PhysicsRevision,
                InteractionSchedule = Config.Interactions==InteractionSchedule.LegacyGlobal?(int?)null:(int)Config.Interactions,
                DecayPolicy = Config.Decay==DecayPolicy.Legacy?(int?)null:(int)Config.Decay,
                VirusCapacityPolicy = Config.VirusCapacity==Ball.Domain.VirusCapacityPolicy.Legacy64?(int?)null:(int)Config.VirusCapacity,
                NextBallOrderKey = Config.Interactions==InteractionSchedule.MainPerBallV1?nextBallOrderKey:0,
                FeedStopsAtBoundary = Config.FeedStopsAtBoundary,
                DynamicFeedExpansion = Config.DynamicFeedExpansion,
                HumanTeammateSupport = Config.HumanTeammateSupport,
                HumanSupportGrowthCycle = Config.HumanSupportGrowthCycle,
                IndependentBotTeams = Config.IndependentBotTeams, MinimumViruses = Config.MinimumViruses,
                Tick = Tick, FoodVersion = FoodVersion, StaticFoodVersion = StaticFoodVersion,
                Phase = (int)Phase, Peak = peak, Generation = generation,
                WorldEntityGeneration = worldEntityGeneration,
                Bodies = (Body[])Bodies.Clone(), Pellets = (Pellet[])Pellets.Clone(),
                Viruses = (V2[])Viruses.Clone(), VirusPrevious = (V2[])VirusPrevious.Clone(),
                VirusVelocity = (V2[])VirusVelocity.Clone(), VirusMass = (float[])VirusMass.Clone(),
                VirusActive = (bool[])VirusActive.Clone(), VirusGenerations = (int[])VirusGenerations.Clone(),
                PlayerMass = (float[])PlayerMass.Clone(), TeamMass = (float[])TeamMass.Clone(),
                TeamCenters = (V2[])TeamCenters.Clone(),
                AuthoritativeBallCounts = (int[])AuthoritativeBallCounts.Clone(),
                SpawnVersions = (int[])SpawnVersions.Clone(), Directions = (V2[])directions.Clone(),
                NativePowerRaw = SimulationStateCodec.HasNativePower(nativePowerRaw)?(int[])nativePowerRaw.Clone():null,
                Centers = (V2[])centers.Clone(), MovementTargets = (V2[])movementTargets.Clone(),
                HumanControlled = (bool[])humanControlled.Clone(),
                AuthoritativeBallCountKnown = (bool[])authoritativeBallCountKnown.Clone(),
                AuthoritativeHydrating = (bool[])authoritativeHydrating.Clone(),
                RespawnAt = (float[])respawnAt.Clone(), ProtectionUntil = (float[])protectionUntil.Clone(),
                FeedAt = (float[])feedAt.Clone(), FragmentCounts = (int[])fragmentCounts.Clone(),
                CollisionFragmentCounts = (int[])collisionFragmentCounts.Clone(),
                AIStateRevision = MatchSimulation.AIStateRevision,
                AITargets = (int[])aiTargets.Clone(), AITargetGenerations = (int[])aiTargetGenerations.Clone(),
                AIActionAt = (float[])aiActionAt.Clone(), AIIntents = (BotIntent[])aiIntents.Clone(),
                AISupportPhases = Config.HumanSupportGrowthCycle ? (BotSupportPhase[])aiSupportPhases.Clone() : null,
                AIDifficulty=Config.AIDifficulty==BotDifficulty.Legacy?(int?)null:(int)Config.AIDifficulty,
                BotPlans=botPlans==null?null:(BotPlan[])botPlans.Clone(),
                BotTeamPlans=botTeamPlans==null?null:(BotTeamPlan[])botTeamPlans.Clone(),
                AIFoodGoals=AIFoodGoals,AIRecoveries=AIRecoveries,AIHarvests=AIHarvests,AITeamTransfers=AITeamTransfers,
                AISplitActions = AISplitActions, AISupportFeeds = AISupportFeeds,
                RandomOperations = randomOperations.ToArray(), Result = MatchResultCheckpoint.From(Result),
                PlayerBodyIngestions = (int[])playerBodyIngestions.Clone(), PlayerEliminations = (int[])playerEliminations.Clone(),
                PlayerAliveTicks = (int[])playerAliveTicks.Clone(), PlayerStatisticsComplete = playerStatisticsComplete,
                EnemyBodyIngestions = (int[])enemyBodyIngestions.Clone(), FeedProducerSlots=(int[])FeedProducerSlots.Clone()
            };
        }

        public void RestoreCheckpoint(MatchSimulationCheckpoint checkpoint)
        {
            if(checkpoint!=null&&((checkpoint.InteractionSchedule??0)!=(int)Config.Interactions||
                (checkpoint.DecayPolicy??0)!=(int)Config.Decay||
                (checkpoint.VirusCapacityPolicy??0)!=(int)Config.VirusCapacity))
                throw new ArgumentException("Checkpoint physics policies differ from configuration",nameof(checkpoint));
            if(checkpoint!=null&&((checkpoint.IndependentBotTeams==true)!=Config.IndependentBotTeams||
                (checkpoint.MinimumViruses??8)!=Config.MinimumViruses))
                throw new ArgumentException("Checkpoint bot/virus rules differ from configuration",nameof(checkpoint));
            if(checkpoint!=null&&(checkpoint.HumanSupportGrowthCycle==true)!=Config.HumanSupportGrowthCycle)
                throw new ArgumentException("Checkpoint support growth cycle differs from configuration",nameof(checkpoint));
            if(checkpoint!=null&&checkpoint.DynamicFeedExpansion.HasValue&&checkpoint.DynamicFeedExpansion.Value!=Config.DynamicFeedExpansion)
                throw new ArgumentException("Checkpoint feed storage policy differs from configuration",nameof(checkpoint));
            if(checkpoint!=null&&checkpoint.HumanTeammateSupport.HasValue&&checkpoint.HumanTeammateSupport.Value!=Config.HumanTeammateSupport)
                throw new ArgumentException("Checkpoint human support rule differs from configuration",nameof(checkpoint));
            if(checkpoint!=null&&checkpoint.FeedStopsAtBoundary.HasValue&&checkpoint.FeedStopsAtBoundary.Value!=Config.FeedStopsAtBoundary)
                throw new ArgumentException("Checkpoint feed boundary rule differs from configuration",nameof(checkpoint));
            if (checkpoint == null) throw new ArgumentNullException("checkpoint");
            VirusCapacityRules.ValidateCheckpoint(checkpoint);
            try
            {
                if(checkpoint.NativePowerRaw!=null&&!SimulationStateCodec.ValidateNativePower(checkpoint.NativePowerRaw,Config.Players,checkpoint.HumanControlled))
                    throw new InvalidDataException("Noncanonical all-raw native steering state");
            }
            catch(InvalidDataException e) { throw new ArgumentException("Invalid checkpoint native steering",nameof(checkpoint),e); }
            bool legacyFinished = checkpoint.PhysicsRevision >= 0 && checkpoint.PhysicsRevision < PhysicsRevision &&
                checkpoint.Phase == (int)MatchPhase.Finished;
            if (checkpoint.PhysicsRevision != PhysicsRevision && !legacyFinished)
                throw new ArgumentException("Checkpoint physics revision is incompatible with the native scene clock rules", "checkpoint");
            CheckLength(checkpoint.Bodies, Bodies.Length, "Bodies");
            if(Config.Interactions==InteractionSchedule.MainPerBallV1)
            {
                try { SimulationStateCodec.ValidateBallOrder(checkpoint.Bodies,checkpoint.NextBallOrderKey); }
                catch(InvalidDataException e) { throw new ArgumentException("Invalid checkpoint ball order",nameof(checkpoint),e); }
            }
            if (checkpoint.Pellets == null || checkpoint.Pellets.Length < Config.FoodCount)
                throw new ArgumentException("Pellets length does not include static food", "checkpoint");
            int dynamicCapacity=checkpoint.Pellets.Length-Config.FoodCount;
            if(dynamicCapacity>MaxNetworkDynamicFeedSlots||(!Config.DynamicFeedExpansion&&dynamicCapacity>LegacyDynamicFeedCapacity))
                throw new ArgumentException("Checkpoint dynamic feed capacity exceeds its policy",nameof(checkpoint));
            CheckLength(checkpoint.PlayerMass, PlayerMass.Length, "PlayerMass");
            CheckLength(checkpoint.TeamMass, TeamMass.Length, "TeamMass");
            CheckLength(checkpoint.TeamCenters, TeamCenters.Length, "TeamCenters");
            CheckLength(checkpoint.AuthoritativeBallCounts, AuthoritativeBallCounts.Length, "AuthoritativeBallCounts");
            CheckLength(checkpoint.SpawnVersions, SpawnVersions.Length, "SpawnVersions");
            CheckLength(checkpoint.Directions, directions.Length, "Directions");
            CheckLength(checkpoint.Centers, centers.Length, "Centers");
            CheckLength(checkpoint.MovementTargets, movementTargets.Length, "MovementTargets");
            CheckLength(checkpoint.HumanControlled, humanControlled.Length, "HumanControlled");
            CheckLength(checkpoint.AuthoritativeBallCountKnown, authoritativeBallCountKnown.Length, "AuthoritativeBallCountKnown");
            CheckLength(checkpoint.AuthoritativeHydrating, authoritativeHydrating.Length, "AuthoritativeHydrating");
            CheckLength(checkpoint.RespawnAt, respawnAt.Length, "RespawnAt");
            CheckLength(checkpoint.ProtectionUntil, protectionUntil.Length, "ProtectionUntil");
            CheckLength(checkpoint.FeedAt, feedAt.Length, "FeedAt");
            CheckLength(checkpoint.FragmentCounts, fragmentCounts.Length, "FragmentCounts");
            CheckLength(checkpoint.CollisionFragmentCounts, collisionFragmentCounts.Length, "CollisionFragmentCounts");
            bool legacyFinishedAI = ValidateAIState(checkpoint);
            if (checkpoint.RandomOperations == null) throw new ArgumentException("RandomOperations is required", "checkpoint");
            // Reject an invalid stream before any simulation arrays or AI
            // state are replaced. RestoreRandomOperations executes it only
            // after this validation has succeeded.
            for (int i = 0; i < checkpoint.RandomOperations.Length; i++)
                if (checkpoint.RandomOperations[i] > 1)
                    throw new ArgumentException("Unknown random operation", "checkpoint");
            bool hasStatistics = checkpoint.PlayerBodyIngestions != null && checkpoint.PlayerEliminations != null && checkpoint.PlayerAliveTicks != null;
            if (checkpoint.PlayerStatisticsComplete == true && !hasStatistics)
                throw new ArgumentException("Complete player statistics are missing", "checkpoint");
            if (checkpoint.PlayerBodyIngestions != null || checkpoint.PlayerEliminations != null || checkpoint.PlayerAliveTicks != null)
            {
                CheckLength(checkpoint.PlayerBodyIngestions, Config.Players, "PlayerBodyIngestions");
                CheckLength(checkpoint.PlayerEliminations, Config.Players, "PlayerEliminations");
                CheckLength(checkpoint.PlayerAliveTicks, Config.Players, "PlayerAliveTicks");
                for (int owner = 0; owner < Config.Players; owner++)
                    if (checkpoint.PlayerBodyIngestions[owner] < 0 || checkpoint.PlayerEliminations[owner] < 0 ||
                        checkpoint.PlayerEliminations[owner] > checkpoint.PlayerBodyIngestions[owner] ||
                        checkpoint.PlayerAliveTicks[owner] < 0 || checkpoint.PlayerAliveTicks[owner] > checkpoint.Tick)
                        throw new ArgumentException("Invalid player statistics", "checkpoint");
            }

            if (checkpoint.EnemyBodyIngestions != null)
            {
                CheckLength(checkpoint.EnemyBodyIngestions, Config.Players, "EnemyBodyIngestions");
                for (int owner = 0; owner < Config.Players; owner++)
                    if (checkpoint.EnemyBodyIngestions[owner] < 0)
                        throw new ArgumentException("Invalid enemy ingestion counter", "checkpoint");
            }

            if(checkpoint.FeedProducerSlots!=null) {
                if (checkpoint.FeedProducerSlots.Length != checkpoint.Pellets.Length - Config.FoodCount)
                    throw new ArgumentException("FeedProducerSlots length does not match checkpoint pellets", "checkpoint");
                foreach(int owner in checkpoint.FeedProducerSlots)if(owner< -1||owner>=Config.Players)
                    throw new ArgumentException("Invalid feed producer", "checkpoint");
            }
            // All candidate validation precedes allocation/installation. Exact
            // lengths, including inactive history, are part of the physics hash.
            var restoredPellets=(Pellet[])checkpoint.Pellets.Clone();
            var restoredProducers=new int[dynamicCapacity];
            var restoredViruses=(V2[])checkpoint.Viruses.Clone();
            var restoredPrevious=(V2[])checkpoint.VirusPrevious.Clone();
            var restoredVelocity=(V2[])checkpoint.VirusVelocity.Clone();
            var restoredMass=(float[])checkpoint.VirusMass.Clone();
            var restoredActive=(bool[])checkpoint.VirusActive.Clone();
            var restoredGenerations=(int[])checkpoint.VirusGenerations.Clone();
            Pellets=restoredPellets;FeedProducerSlots=restoredProducers;
            Viruses=restoredViruses;VirusPrevious=restoredPrevious;VirusVelocity=restoredVelocity;
            VirusMass=restoredMass;VirusActive=restoredActive;VirusGenerations=restoredGenerations;
            foodGrid.EnsureCapacity(Pellets.Length);EnsureVirusScratchCapacity();
            for(int i=0;i<FeedProducerSlots.Length;i++)FeedProducerSlots[i]=-1;
            if(checkpoint.FeedProducerSlots!=null)Array.Copy(checkpoint.FeedProducerSlots, FeedProducerSlots, checkpoint.FeedProducerSlots.Length);
            Array.Copy(checkpoint.Bodies, Bodies, Bodies.Length);
            nextBallOrderKey=Config.Interactions==InteractionSchedule.MainPerBallV1?checkpoint.NextBallOrderKey:1;
            if(Config.Interactions==InteractionSchedule.LegacyGlobal)
                for(int i=0;i<Bodies.Length;i++)Bodies[i].OrderKey=0;
            Array.Copy(checkpoint.PlayerMass, PlayerMass, PlayerMass.Length); Array.Copy(checkpoint.TeamMass, TeamMass, TeamMass.Length);
            Array.Copy(checkpoint.TeamCenters, TeamCenters, TeamCenters.Length); Array.Copy(checkpoint.AuthoritativeBallCounts, AuthoritativeBallCounts, AuthoritativeBallCounts.Length);
            Array.Copy(checkpoint.SpawnVersions, SpawnVersions, SpawnVersions.Length); Array.Copy(checkpoint.Directions, directions, directions.Length);
            for(int owner=0;owner<nativePowerRaw.Length;owner++)
                nativePowerRaw[owner]=checkpoint.NativePowerRaw==null?NativeSteeringRules.RawPowerAbsent:checkpoint.NativePowerRaw[owner];
            Array.Copy(checkpoint.Centers, centers, centers.Length); Array.Copy(checkpoint.MovementTargets, movementTargets, movementTargets.Length);
            Array.Copy(checkpoint.HumanControlled, humanControlled, humanControlled.Length);
            Array.Copy(checkpoint.AuthoritativeBallCountKnown, authoritativeBallCountKnown, authoritativeBallCountKnown.Length);
            Array.Copy(checkpoint.AuthoritativeHydrating, authoritativeHydrating, authoritativeHydrating.Length);
            Array.Copy(checkpoint.RespawnAt, respawnAt, respawnAt.Length); Array.Copy(checkpoint.ProtectionUntil, protectionUntil, protectionUntil.Length);
            Array.Copy(checkpoint.FeedAt, feedAt, feedAt.Length); Array.Copy(checkpoint.FragmentCounts, fragmentCounts, fragmentCounts.Length);
            Array.Copy(checkpoint.CollisionFragmentCounts, collisionFragmentCounts, collisionFragmentCounts.Length);
            if (legacyFinishedAI)
            {
                // Completed pre-AI snapshots remain readable, but can never
                // resume simulation. Their missing historical AI counters are
                // unavailable rather than a reason to reject player history.
                for (int i = 0; i < aiTargets.Length; i++) aiTargets[i] = -1;
                Array.Clear(aiTargetGenerations, 0, aiTargetGenerations.Length);
                Array.Clear(aiActionAt, 0, aiActionAt.Length);
                Array.Clear(aiIntents, 0, aiIntents.Length);
                AISplitActions = AISupportFeeds = 0;
            }
            else
            {
                Array.Copy(checkpoint.AITargets, aiTargets, aiTargets.Length);
                Array.Copy(checkpoint.AITargetGenerations, aiTargetGenerations, aiTargetGenerations.Length);
                Array.Copy(checkpoint.AIActionAt, aiActionAt, aiActionAt.Length);
                Array.Copy(checkpoint.AIIntents, aiIntents, aiIntents.Length);
                AISplitActions = checkpoint.AISplitActions; AISupportFeeds = checkpoint.AISupportFeeds;
            }
            Tick = checkpoint.Tick; FoodVersion = checkpoint.FoodVersion; StaticFoodVersion = checkpoint.StaticFoodVersion;
            // Restored checkpoints can replace static food contents without
            // changing the version number. Force the cached MainPerBallV1
            // ordering to rebuild from the restored object IDs.
            mainStaticPelletVersion=-1; mainStaticPelletCount=0;
            Array.Clear(aiSupportPhases, 0, aiSupportPhases.Length);
            if(Config.HumanSupportGrowthCycle) Array.Copy(checkpoint.AISupportPhases, aiSupportPhases, aiSupportPhases.Length);
            if(botPlans!=null)
            {
                Array.Copy(checkpoint.BotPlans,botPlans,botPlans.Length);Array.Copy(checkpoint.BotTeamPlans,botTeamPlans,botTeamPlans.Length);
                AIFoodGoals=checkpoint.AIFoodGoals;AIRecoveries=checkpoint.AIRecoveries;AIHarvests=checkpoint.AIHarvests;AITeamTransfers=checkpoint.AITeamTransfers;
            }
            Phase = (MatchPhase)checkpoint.Phase; peak = checkpoint.Peak; generation = checkpoint.Generation;
            worldEntityGeneration = checkpoint.WorldEntityGeneration; Result = checkpoint.Result?.Create();
            ingestions.Clear(); // Recovery is not a new live ingestion.
            Array.Clear(enemyBodyIngestions, 0, enemyBodyIngestions.Length);
            if (checkpoint.EnemyBodyIngestions != null)
                Array.Copy(checkpoint.EnemyBodyIngestions, enemyBodyIngestions, Config.Players);
            Array.Clear(playerBodyIngestions, 0, playerBodyIngestions.Length);
            Array.Clear(playerEliminations, 0, playerEliminations.Length);
            Array.Clear(playerAliveTicks, 0, playerAliveTicks.Length);
            playerStatisticsComplete = hasStatistics && checkpoint.PlayerStatisticsComplete == true;
            if (hasStatistics)
            {
                Array.Copy(checkpoint.PlayerBodyIngestions, playerBodyIngestions, Config.Players);
                Array.Copy(checkpoint.PlayerEliminations, playerEliminations, Config.Players);
                Array.Copy(checkpoint.PlayerAliveTicks, playerAliveTicks, Config.Players);
            }
            RestoreRandomOperations(checkpoint.RandomOperations);
            RebuildFoodGrid(); UpdateMass();
        }

        private bool ValidateAIState(MatchSimulationCheckpoint checkpoint)
        {
            ValidateDifficultyCheckpoint(checkpoint);
            if(Config.HumanSupportGrowthCycle)
            {
                CheckLength(checkpoint.AISupportPhases, aiSupportPhases.Length, "AISupportPhases");
                foreach(var phase in checkpoint.AISupportPhases)
                    if(phase<BotSupportPhase.None||phase>BotSupportPhase.Grow)
                        throw new ArgumentException("Invalid AI support phase",nameof(checkpoint));
            }
            bool allMissing = checkpoint.AITargets == null && checkpoint.AITargetGenerations == null &&
                checkpoint.AIActionAt == null && checkpoint.AIIntents == null;
            if (checkpoint.AIStateRevision == 0 && allMissing && checkpoint.AISplitActions == 0 &&
                checkpoint.AISupportFeeds == 0 && checkpoint.Phase == (int)MatchPhase.Finished) return true;
            if (checkpoint.AIStateRevision != AIStateRevision)
                throw new ArgumentException("Checkpoint AI state revision is missing or incompatible", "checkpoint");
            CheckLength(checkpoint.AITargets, aiTargets.Length, "AITargets");
            CheckLength(checkpoint.AITargetGenerations, aiTargetGenerations.Length, "AITargetGenerations");
            CheckLength(checkpoint.AIActionAt, aiActionAt.Length, "AIActionAt");
            CheckLength(checkpoint.AIIntents, aiIntents.Length, "AIIntents");
            for (int i = 0; i < aiTargets.Length; i++)
            {
                int target = checkpoint.AITargets[i], targetGeneration = checkpoint.AITargetGenerations[i];
                // Stale targets/generations are intentional: Perceive only
                // gives its hysteresis bonus when the current life matches.
                if (target < -1 || target >= Bodies.Length || targetGeneration < 0 ||
                    targetGeneration > checkpoint.Generation || (target >= 0 && targetGeneration == 0))
                    throw new ArgumentException("Invalid AI target identity", "checkpoint");
            }
            // Free-mode attacks use the longer 5.2s cooldown. Valid live checkpoints
            // must remain restorable immediately after an AI split.
            double latestActionAt = checkpoint.Tick * (double)MatchConfig.Step +
                (Config.Mode == GameMode.Free ? 5.2001 : 3.0001);
            for (int owner = 0; owner < aiActionAt.Length; owner++)
            {
                float actionAt = checkpoint.AIActionAt[owner];
                if (float.IsNaN(actionAt) || float.IsInfinity(actionAt) || actionAt < 0 || actionAt > latestActionAt ||
                    checkpoint.AIIntents[owner] < BotIntent.Grow || checkpoint.AIIntents[owner] > BotIntent.SplitAttack)
                    throw new ArgumentException("Invalid AI action state", "checkpoint");
            }
            long maximumActions = (long)checkpoint.Tick * Config.Players;
            if (checkpoint.AISplitActions < 0 || checkpoint.AISupportFeeds < 0 ||
                (long)checkpoint.AISplitActions + checkpoint.AISupportFeeds > maximumActions)
                throw new ArgumentException("Invalid AI action counters", "checkpoint");
            return false;
        }

        private void RestoreRandomOperations(byte[] operations)
        {
            random = new Random(Config.Seed); randomOperations.Clear();
            for (int i = 0; i < operations.Length; i++)
            {
                byte operation = operations[i];
                if (operation == 0) random.NextDouble();
                else if (operation == 1) random.Next(6);
                else throw new ArgumentException("Unknown random operation", "operations");
                randomOperations.Add(operation);
            }
        }

        private static void CheckLength<T>(T[] value, int expected, string name)
        {
            if (value == null || value.Length != expected) throw new ArgumentException(name + " length does not match the simulation", "checkpoint");
        }
    }
}
