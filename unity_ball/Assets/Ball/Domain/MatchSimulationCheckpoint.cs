using System;
using System.Collections.Generic;

namespace Ball.Domain
{
    // A checkpoint contains simulation state only. Room transport/session
    // windows are owned by the room host and are deliberately kept separate.
    [Serializable]
    public sealed class MatchSimulationCheckpoint
    {
        public int Tick, FoodVersion, StaticFoodVersion, Phase;
        public float Peak;
        public int Generation, WorldEntityGeneration;
        public Body[] Bodies;
        public Pellet[] Pellets;
        public V2[] Viruses, VirusPrevious, VirusVelocity;
        public float[] VirusMass;
        public bool[] VirusActive;
        public int[] VirusGenerations;
        public float[] PlayerMass, TeamMass;
        public V2[] TeamCenters;
        public int[] AuthoritativeBallCounts, SpawnVersions;
        public V2[] Directions, Centers, MovementTargets;
        public bool[] HumanControlled, AuthoritativeBallCountKnown, AuthoritativeHydrating;
        public float[] RespawnAt, ProtectionUntil, FeedAt;
        public int[] FragmentCounts, CollisionFragmentCounts;
        public byte[] RandomOperations;
        public MatchResultCheckpoint Result;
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
                Centers = (V2[])centers.Clone(), MovementTargets = (V2[])movementTargets.Clone(),
                HumanControlled = (bool[])humanControlled.Clone(),
                AuthoritativeBallCountKnown = (bool[])authoritativeBallCountKnown.Clone(),
                AuthoritativeHydrating = (bool[])authoritativeHydrating.Clone(),
                RespawnAt = (float[])respawnAt.Clone(), ProtectionUntil = (float[])protectionUntil.Clone(),
                FeedAt = (float[])feedAt.Clone(), FragmentCounts = (int[])fragmentCounts.Clone(),
                CollisionFragmentCounts = (int[])collisionFragmentCounts.Clone(),
                RandomOperations = randomOperations.ToArray(), Result = MatchResultCheckpoint.From(Result)
            };
        }

        public void RestoreCheckpoint(MatchSimulationCheckpoint checkpoint)
        {
            if (checkpoint == null) throw new ArgumentNullException("checkpoint");
            CheckLength(checkpoint.Bodies, Bodies.Length, "Bodies");
            CheckLength(checkpoint.Pellets, Pellets.Length, "Pellets");
            CheckLength(checkpoint.Viruses, Viruses.Length, "Viruses");
            CheckLength(checkpoint.VirusPrevious, VirusPrevious.Length, "VirusPrevious");
            CheckLength(checkpoint.VirusVelocity, VirusVelocity.Length, "VirusVelocity");
            CheckLength(checkpoint.VirusMass, VirusMass.Length, "VirusMass");
            CheckLength(checkpoint.VirusActive, VirusActive.Length, "VirusActive");
            CheckLength(checkpoint.VirusGenerations, VirusGenerations.Length, "VirusGenerations");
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
            if (checkpoint.RandomOperations == null) throw new ArgumentException("RandomOperations is required", "checkpoint");

            Array.Copy(checkpoint.Bodies, Bodies, Bodies.Length); Array.Copy(checkpoint.Pellets, Pellets, Pellets.Length);
            Array.Copy(checkpoint.Viruses, Viruses, Viruses.Length); Array.Copy(checkpoint.VirusPrevious, VirusPrevious, VirusPrevious.Length);
            Array.Copy(checkpoint.VirusVelocity, VirusVelocity, VirusVelocity.Length); Array.Copy(checkpoint.VirusMass, VirusMass, VirusMass.Length);
            Array.Copy(checkpoint.VirusActive, VirusActive, VirusActive.Length); Array.Copy(checkpoint.VirusGenerations, VirusGenerations, VirusGenerations.Length);
            Array.Copy(checkpoint.PlayerMass, PlayerMass, PlayerMass.Length); Array.Copy(checkpoint.TeamMass, TeamMass, TeamMass.Length);
            Array.Copy(checkpoint.TeamCenters, TeamCenters, TeamCenters.Length); Array.Copy(checkpoint.AuthoritativeBallCounts, AuthoritativeBallCounts, AuthoritativeBallCounts.Length);
            Array.Copy(checkpoint.SpawnVersions, SpawnVersions, SpawnVersions.Length); Array.Copy(checkpoint.Directions, directions, directions.Length);
            Array.Copy(checkpoint.Centers, centers, centers.Length); Array.Copy(checkpoint.MovementTargets, movementTargets, movementTargets.Length);
            Array.Copy(checkpoint.HumanControlled, humanControlled, humanControlled.Length);
            Array.Copy(checkpoint.AuthoritativeBallCountKnown, authoritativeBallCountKnown, authoritativeBallCountKnown.Length);
            Array.Copy(checkpoint.AuthoritativeHydrating, authoritativeHydrating, authoritativeHydrating.Length);
            Array.Copy(checkpoint.RespawnAt, respawnAt, respawnAt.Length); Array.Copy(checkpoint.ProtectionUntil, protectionUntil, protectionUntil.Length);
            Array.Copy(checkpoint.FeedAt, feedAt, feedAt.Length); Array.Copy(checkpoint.FragmentCounts, fragmentCounts, fragmentCounts.Length);
            Array.Copy(checkpoint.CollisionFragmentCounts, collisionFragmentCounts, collisionFragmentCounts.Length);
            Tick = checkpoint.Tick; FoodVersion = checkpoint.FoodVersion; StaticFoodVersion = checkpoint.StaticFoodVersion;
            Phase = (MatchPhase)checkpoint.Phase; peak = checkpoint.Peak; generation = checkpoint.Generation;
            worldEntityGeneration = checkpoint.WorldEntityGeneration; Result = checkpoint.Result?.Create();
            RestoreRandomOperations(checkpoint.RandomOperations);
            RebuildFoodGrid(); UpdateMass();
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
