using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Ball.Domain;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Ball.Editor
{
    // Explicit command only: expected trajectories are exported by .NET's full
    // authoritative simulation. Unity runs only the owned kernel under test.
    public static class OwnedMovementVerification
    {
        private const float MaximumEpsilon = .001f;
        [Serializable]
        private sealed class Manifest
        {
            public int fixtureVersion = 0, physicsRevision = 0, scenarioCount = 0, chunkCount = 0, frameCount = 0;
            public string producer = "", fixtureFile = "", fixtureSha256 = "", simulationVersion = "";
            public float positionVelocityEpsilon = 0, massMergeEpsilon = 0;
            public bool generationAndActiveExact = false;
        }
        [Serializable]
        private sealed class Fixture
        {
            public int fixtureVersion = 0, physicsRevision = 0;
            public string producer = "", simulationVersion = "", scope = "";
            public float epsilon = 0;
            public Scenario[] scenarios = null;
        }
        [Serializable]
        private sealed class Scenario
        {
            public string name = "";
            public float initialMass = 0;
            public int owner = 0, players = 0, confirmedFragments = 0;
            public Chunk[] chunks = null;
        }
        [Serializable]
        private sealed class Chunk
        {
            public int baseTick = 0;
            public string baselineFile = "", baselineSha256 = "";
            public Frame[] frames = null;
        }
        [Serializable]
        private sealed class Frame
        {
            public int tick = 0, directionX = 0, directionY = 0;
            public ExpectedBody[] bodies = null;
        }
        [Serializable]
        private sealed class ExpectedBody
        {
            public bool active = false;
            public int generation = 0, owner = 0, externalId = 0;
            public float mass = 0, mergeAt = 0, x = 0, y = 0, vx = 0, vy = 0;
        }
        [Serializable]
        private sealed class Report
        {
            public bool passed = false, isEditor = false, isMono = false;
            public string scope = ".NET full-authority fixture vs Unity Editor Mono owned movement; 8-step corrections; no whole-world bit hash, Android IL2CPP or action-birth guarantee";
            public string fixturePath = "", fixtureSha256 = "", producer = "", runtime = "", unityVersion = "", scenario = "", stage = "", error = "";
            public int scenarios = 0, chunks = 0, frames = 0, bodiesCompared = 0, firstDivergentTick = -1, firstDivergentSlot = -1;
            public double positionEpsilon = MaximumEpsilon, velocityEpsilon = MaximumEpsilon, massEpsilon = MaximumEpsilon, mergeEpsilon = MaximumEpsilon;
            public double maximumPositionError = 0, maximumVelocityError = 0, maximumMassError = 0, maximumMergeError = 0, elapsedMilliseconds = 0;
        }

        // -executeMethod Ball.Editor.OwnedMovementVerification.Run
        // -ownedMovementFixture <fixture.json> -ownedMovementReport <report.json>
        // Environment fallback: BALL_OWNED_MOVEMENT_FIXTURE / ..._REPORT.
        public static void Run()
        {
            string path = Argument("-ownedMovementFixture");
            if (string.IsNullOrEmpty(path)) path = Environment.GetEnvironmentVariable("BALL_OWNED_MOVEMENT_FIXTURE");
            if (string.IsNullOrEmpty(path)) path = Path.GetFullPath(Path.Combine(Application.dataPath,
                "../../work/owned-movement-cross-runtime-20261016/fixture.json"));
            string report = Argument("-ownedMovementReport");
            if (string.IsNullOrEmpty(report)) report = Environment.GetEnvironmentVariable("BALL_OWNED_MOVEMENT_REPORT");
            if (string.IsNullOrEmpty(report)) report = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), "unity-mono-report.json");
            try { Verify(path, report); }
            catch { if (Application.isBatchMode) EditorApplication.Exit(1); throw; }
        }

        public static void Verify(string fixturePath, string reportPath)
        {
            var report = new Report { fixturePath = Path.GetFullPath(fixturePath), isEditor = Application.isEditor,
                isMono = Type.GetType("Mono.Runtime") != null, runtime = RuntimeInformation.FrameworkDescription,
                unityVersion = Application.unityVersion, stage = "manifest" };
            var timer = Stopwatch.StartNew();
            try
            {
                Require(report.isEditor && report.isMono, "This command must run in Unity Editor Mono");
                string directory = Path.GetDirectoryName(report.fixturePath);
                var manifest = JsonUtility.FromJson<Manifest>(ReadText(Path.Combine(directory, "manifest.json"), 1024 * 1024));
                Require(manifest != null && manifest.fixtureVersion == 1 && manifest.producer.StartsWith(".NET ", StringComparison.Ordinal),
                    "Expected data must be exported by .NET full authority");
                Require(manifest.fixtureFile == "fixture.json" && Path.GetFileName(report.fixturePath) == manifest.fixtureFile &&
                    manifest.physicsRevision == MatchSimulation.PhysicsRevision && manifest.simulationVersion == MatchSimulation.SimulationVersion,
                    "Fixture identity/revision differs from the current kernel");
                Require(manifest.positionVelocityEpsilon > 0 && manifest.positionVelocityEpsilon <= MaximumEpsilon &&
                    manifest.massMergeEpsilon > 0 && manifest.massMergeEpsilon <= MaximumEpsilon && manifest.generationAndActiveExact,
                    "Fixture cannot relax the 0.001 scalar error or exact lifetime checks");
                byte[] bytes = ReadBounded(report.fixturePath, 16 * 1024 * 1024);
                report.fixtureSha256 = Hash(bytes);
                Require(Equal(report.fixtureSha256, manifest.fixtureSha256), "Recorded trajectory SHA256 mismatch");
                var fixture = JsonUtility.FromJson<Fixture>(System.Text.Encoding.UTF8.GetString(bytes));
                Require(fixture != null && fixture.fixtureVersion == 1 && fixture.physicsRevision == MatchSimulation.PhysicsRevision &&
                    fixture.simulationVersion == MatchSimulation.SimulationVersion && fixture.producer == manifest.producer &&
                    fixture.epsilon > 0 && fixture.epsilon <= MaximumEpsilon && fixture.scenarios != null && fixture.scenarios.Length == 3,
                    "Invalid owned trajectory fixture");
                report.producer = fixture.producer;
                bool small = false, large = false, confirmedSplit = false;
                foreach (var scenario in fixture.scenarios)
                {
                    report.scenario = scenario.name; report.stage = "scenario";
                    Require(scenario.players > 0 && scenario.players <= 60 && scenario.owner >= 0 && scenario.owner < scenario.players &&
                        scenario.chunks != null && scenario.chunks.Length == 20 && (scenario.confirmedFragments == 1 || scenario.confirmedFragments == 2),
                        "Scenario must have 20 independent bounded chunks and confirmed topology");
                    small |= scenario.confirmedFragments == 1 && scenario.initialMass == 50;
                    large |= scenario.confirmedFragments == 1 && scenario.initialMass == 4000;
                    confirmedSplit |= scenario.confirmedFragments == 2;
                    int expectedBase = -1, scenarioFrames = 0; bool sawStop = false, sawTurn = false, sawDecayBoundary = false;
                    var prediction = new OwnedPredictionSimulation();
                    foreach (var chunk in scenario.chunks)
                    {
                        report.stage = "baseline"; report.firstDivergentTick = chunk.baseTick; report.firstDivergentSlot = -1;
                        Require(expectedBase < 0 || chunk.baseTick == expectedBase, "Trajectory chunks are not continuous");
                        Require(chunk.frames != null && chunk.frames.Length == 8 && SafeBaselineName(chunk.baselineFile), "Invalid short-horizon baseline chunk");
                        byte[] baseline = ReadBounded(Path.Combine(directory, chunk.baselineFile), OwnedSimulationStateCodec.MaxEncodedBytes);
                        Require(Equal(Hash(baseline), chunk.baselineSha256), "Recorded owned baseline SHA256 mismatch");
                        var state = OwnedSimulationStateCodec.Decode(baseline);
                        Require(state.Tick == chunk.baseTick && state.AuthoritativeTick == state.Tick && state.Owner == scenario.owner &&
                            state.PlayerCount == scenario.players && state.FragmentCount == scenario.confirmedFragments && state.PredictedFeedCount == 0,
                            "Recorded .NET baseline identity/topology mismatch");
                        prediction.Install(state);
                        foreach (var frame in chunk.frames)
                        {
                            report.stage = "frame"; report.firstDivergentTick = frame.tick;
                            Require(frame.tick == prediction.Tick + 1 && frame.bodies != null && frame.bodies.Length == 16 &&
                                frame.directionX >= -32767 && frame.directionX <= 32767 && frame.directionY >= -32767 && frame.directionY <= 32767,
                                "Invalid/non-contiguous recorded quantized command");
                            sawStop |= frame.directionX == 0 && frame.directionY == 0;
                            sawTurn |= frame.directionY != 0;
                            sawDecayBoundary |= frame.tick % 25 == 0;
                            var command = new PlayerCommand { Direction = new V2(frame.directionX / 32767f, frame.directionY / 32767f) };
                            Require(prediction.Step(command, frame.tick), "Mono refused a valid bounded owned tick");
                            for (int local = 0; local < 16; local++)
                            {
                                report.firstDivergentSlot = local;
                                Body actual = prediction.GetBody(local); ExpectedBody expected = frame.bodies[local];
                                Require(expected != null && actual.Active == expected.active && actual.Generation == expected.generation &&
                                    actual.Owner == expected.owner && actual.ExternalId == expected.externalId,
                                    "Owner/slot/lifetime differs from .NET at tick " + frame.tick + " slot " + local);
                                report.maximumPositionError = Math.Max(report.maximumPositionError, CompareVector(actual.Position, expected.x, expected.y,
                                    manifest.positionVelocityEpsilon, "position", frame.tick, local));
                                report.maximumVelocityError = Math.Max(report.maximumVelocityError, CompareVector(actual.Velocity, expected.vx, expected.vy,
                                    manifest.positionVelocityEpsilon, "velocity", frame.tick, local));
                                report.maximumMassError = Math.Max(report.maximumMassError, Compare(actual.Mass, expected.mass,
                                    manifest.massMergeEpsilon, "mass", frame.tick, local));
                                report.maximumMergeError = Math.Max(report.maximumMergeError, Compare(actual.MergeAt, expected.mergeAt,
                                    manifest.massMergeEpsilon, "merge deadline", frame.tick, local));
                                report.bodiesCompared++;
                            }
                            report.frames++; scenarioFrames++;
                        }
                        expectedBase = prediction.Tick; report.chunks++;
                    }
                    Require(scenarioFrames == 160 && sawStop && sawTurn && sawDecayBoundary, "Trajectory omitted stop/turn/decay coverage");
                    report.scenarios++;
                }
                Require(small && large && confirmedSplit && report.frames == 480 && report.chunks == manifest.chunkCount &&
                    report.scenarios == manifest.scenarioCount && report.frames == manifest.frameCount, "Recorded coverage/count mismatch");
                report.passed = true; report.stage = "complete"; report.firstDivergentTick = report.firstDivergentSlot = -1;
                report.elapsedMilliseconds = timer.Elapsed.TotalMilliseconds; WriteReport(reportPath, report);
                Debug.Log("UNITY_MONO_OWNED_MOVEMENT PASS frames=" + report.frames + " chunks=" + report.chunks +
                    " epsilon=" + MaximumEpsilon + " max_position_error=" + report.maximumPositionError +
                    " max_velocity_error=" + report.maximumVelocityError + " report=" + Path.GetFullPath(reportPath));
            }
            catch (Exception error)
            {
                report.error = error.ToString(); report.elapsedMilliseconds = timer.Elapsed.TotalMilliseconds; WriteReport(reportPath, report);
                Debug.LogError("UNITY_MONO_OWNED_MOVEMENT FAIL scenario=" + report.scenario + " tick=" + report.firstDivergentTick +
                    " slot=" + report.firstDivergentSlot + " " + error);
                throw;
            }
        }

        private static double CompareVector(V2 actual, float x, float y, float epsilon, string field, int tick, int slot)
        {
            double dx = Compare(actual.X, x, epsilon, field + ".x", tick, slot);
            double dy = Compare(actual.Y, y, epsilon, field + ".y", tick, slot);
            double distance = Math.Sqrt(dx * dx + dy * dy);
            Require(distance <= epsilon, "Vector " + field + " error " + distance + " exceeds " + epsilon + " tick " + tick + " slot " + slot);
            return distance;
        }
        private static double Compare(float actual, float expected, float epsilon, string field, int tick, int slot)
        {
            Require(Finite(actual) && Finite(expected), "Nonfinite recorded/observed " + field);
            double error = Math.Abs((double)actual - expected);
            Require(error <= epsilon, field + " error " + error + " exceeds " + epsilon + " at tick " + tick + " slot " + slot +
                "; expected=" + expected.ToString("R") + " observed=" + actual.ToString("R"));
            return error;
        }
        private static bool SafeBaselineName(string value)
        {
            if (string.IsNullOrEmpty(value) || !value.StartsWith("baselines/", StringComparison.Ordinal) || value.Contains("..") || value.Contains("\\")) return false;
            for (int i = 10; i < value.Length; i++)
            {
                char c = value[i]; if (!char.IsLetterOrDigit(c) && c != '_' && c != '.' && c != '-') return false;
            }
            return value.EndsWith(".bin", StringComparison.Ordinal);
        }
        private static byte[] ReadBounded(string path, int maximum)
        {
            long length = new FileInfo(path).Length;
            Require(length > 0 && length <= maximum, "Fixture file exceeds byte bound: " + Path.GetFileName(path));
            return File.ReadAllBytes(path);
        }
        private static string ReadText(string path, int maximum) { return System.Text.Encoding.UTF8.GetString(ReadBounded(path, maximum)); }
        private static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        private static string Hash(byte[] value) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(value)).Replace("-", "").ToLowerInvariant(); }
        private static bool Equal(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        private static void Require(bool condition, string reason) { if (!condition) throw new InvalidDataException(reason); }
        private static string Argument(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == name) return args[i + 1];
            return null;
        }
        private static void WriteReport(string path, Report report)
        {
            path = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, JsonUtility.ToJson(report, true));
        }
    }
}
