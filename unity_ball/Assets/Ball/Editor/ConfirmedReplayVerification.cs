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
    // Explicit editor command only. No initialization hook or normal app work.
    // Expected bytes are recorded by .NET; this verifier never regenerates them.
    public static class ConfirmedReplayVerification
    {
        [Serializable]
        private sealed class Manifest
        {
            public int fixtureVersion = 0, physicsRevision = 0, aiStateRevision = 0, baselineTick = 0, finalTick = 0, frameCount = 0;
            public uint epoch = 0, baselineId = 0;
            public int humanSplitFrames = 0, humanFeedFrames = 0, humanBirths = 0, emittedPellets = 0, humanOffOnTransitions = 0, sameFrameControlResets = 0, aiSplitActions = 0;
            public string producer = "", simulationVersion = "", baselineFile = "", framesFile = "";
            public string baselineSha256 = "", framesSha256 = "", baselinePhysicsHash = "", finalPhysicsHash = "";
        }
        [Serializable]
        private sealed class VerificationReport
        {
            public bool passed, isEditor, isMono;
            public string diagnosticStatePath = "";
            public string scope = ".NET to Unity Editor Mono only; Android IL2CPP and native full-Q20 are unverified";
            public string fixtureDirectory = "", producer = "", runtime = "", unityVersion = "", stage = "", error = "";
            public string baselineSha256 = "", framesSha256 = "", finalPhysicsHash = "", expectedAfterHash = "", observedConfirmedHash = "";
            public int verifiedFrames, baselineTick, confirmedTick, firstDivergentTick = -1;
            public double elapsedMilliseconds;
        }
        [MenuItem("Ball/Verify/Confirmed Replay (.NET fixture)")]
        public static void RunFromMenu()
        {
            string folder = EditorUtility.OpenFolderPanel("Select .NET confirmed replay fixture", "", "");
            if (string.IsNullOrEmpty(folder)) return;
            Verify(folder, Path.Combine(folder, "unity-mono-report.json"));
        }
        // -executeMethod Ball.Editor.ConfirmedReplayVerification.Run
        // -ballConfirmedReplayFixture <dir> -ballConfirmedReplayReport <json>
        public static void Run()
        {
            try
            {
                string folder = Argument("-ballConfirmedReplayFixture");
                if (string.IsNullOrEmpty(folder)) throw new ArgumentException("-ballConfirmedReplayFixture is required");
                string report = Argument("-ballConfirmedReplayReport");
                Verify(folder, string.IsNullOrEmpty(report) ? Path.Combine(folder, "unity-mono-report.json") : report);
            }
            catch
            {
                if (Application.isBatchMode) EditorApplication.Exit(1);
                throw;
            }
        }
        public static void RunArithmeticProbe()
        {
            try
            {
                string path = Argument("-ballConfirmedArithmeticReport");
                if (string.IsNullOrEmpty(path)) throw new ArgumentException("-ballConfirmedArithmeticReport is required");
                ConfirmedReplayStageDiagnostics.WriteScalarProbe(path);
                Debug.Log("CONFIRMED_REPLAY_ARITHMETIC_PROBE path=" + Path.GetFullPath(path));
            }
            catch { if (Application.isBatchMode) EditorApplication.Exit(1); throw; }
        }
        public static void Verify(string fixtureDirectory, string reportPath)
        {
            var report = new VerificationReport {
                fixtureDirectory = Path.GetFullPath(fixtureDirectory), isEditor = Application.isEditor,
                isMono = Type.GetType("Mono.Runtime") != null, unityVersion = Application.unityVersion,
                runtime = RuntimeInformation.FrameworkDescription, stage = "manifest"
            };
            var timer = Stopwatch.StartNew();
            try
            {
                Require(report.isEditor && report.isMono, "This verification requires Unity Editor Mono");
                string manifestPath = Path.Combine(report.fixtureDirectory, "manifest.json");
                Require(new FileInfo(manifestPath).Length <= 1024 * 1024, "Fixture manifest exceeds byte limit");
                var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(manifestPath));
                Require(manifest != null && manifest.fixtureVersion == 1 && manifest.producer.StartsWith(".NET ", StringComparison.Ordinal), "Expected fixture must come from .NET export");
                report.producer = manifest.producer; report.baselineTick = manifest.baselineTick;
                Require(manifest.frameCount >= 600 && manifest.frameCount <= 10000 && manifest.finalTick == manifest.baselineTick + manifest.frameCount,
                    "Fixture must contain at least 600 contiguous frames");
                Require(manifest.physicsRevision == MatchSimulation.PhysicsRevision && manifest.aiStateRevision == MatchSimulation.AIStateRevision &&
                    manifest.simulationVersion == MatchSimulation.SimulationVersion, "Fixture physics/configuration revision differs from this Unity build");
                Require(manifest.humanBirths > 0 && manifest.emittedPellets > 0 && manifest.humanSplitFrames > 0 && manifest.humanFeedFrames > 0 &&
                    manifest.humanOffOnTransitions >= 2 && manifest.sameFrameControlResets > 0 && manifest.aiSplitActions > 0,
                    "Fixture lacks actual human split/feed, ownership transitions, or AI actions");
                Require(manifest.baselineFile == "baseline.bin" && manifest.framesFile == "frames.bin", "Unknown fixture filenames");
                byte[] baselineBytes = ReadBounded(Path.Combine(report.fixtureDirectory, manifest.baselineFile), 16 * 1024 * 1024);
                byte[] framesBytes = ReadBounded(Path.Combine(report.fixtureDirectory, manifest.framesFile), 128 * 1024 * 1024);
                report.baselineSha256 = HexDigest(baselineBytes); report.framesSha256 = HexDigest(framesBytes);
                Require(Equal(report.baselineSha256, manifest.baselineSha256) && Equal(report.framesSha256, manifest.framesSha256), "Expected fixture file SHA256 mismatch");
                report.stage = "baseline"; report.firstDivergentTick = manifest.baselineTick;
                var baseline = SimulationBaseline.Decode(baselineBytes);
                Require(baseline.Epoch == manifest.epoch && baseline.BaselineId == manifest.baselineId && baseline.Tick == manifest.baselineTick &&
                    Equal(Hex(baseline.PhysicsHash), manifest.baselinePhysicsHash), "Expected baseline identity/hash mismatch");
                using (var replay = new ConfirmedSimulationReplay(manifest.epoch))
                using (var stream = new MemoryStream(framesBytes, false))
                using (var reader = new BinaryReader(stream))
                {
                    Require(replay.InstallBaseline(baseline), "Unity Mono could not install the .NET baseline");
                    Require(reader.ReadInt32() == 0x31525443 && reader.ReadInt32() == 1 && reader.ReadInt32() == manifest.frameCount, "Invalid recorded frame archive");
                    report.confirmedTick = replay.ConfirmedTick;
                    for (int index = 0; index < manifest.frameCount; index++)
                    {
                        report.stage = "frame"; report.firstDivergentTick = manifest.baselineTick + index + 1;
                        int size = reader.ReadInt32(); Require(size > 0 && size <= 8192, "Frame length exceeds limit");
                        byte[] bytes = reader.ReadBytes(size); Require(bytes.Length == size, "Truncated recorded frame");
                        var frame = SimulationFrame.Decode(bytes);
                        Require(frame.BeforeTick == report.firstDivergentTick - 1 && frame.AfterTick == report.firstDivergentTick,
                            "Recorded frame archive has a gap or duplicate");
                        report.expectedAfterHash = Hex(frame.AfterHash);
                        var result = replay.Receive(frame);
                        report.confirmedTick = replay.ConfirmedTick; report.observedConfirmedHash = Hex(replay.PhysicsHash);
                        if (result.Disposition != SimulationReplayDisposition.Applied || result.AppliedFrames != 1 || replay.ConfirmedTick != frame.AfterTick)
                        {
                            // This separate copy is diagnostic only. It never
                            // repairs the failing verified replay or expected.
                            try { report.diagnosticStatePath = DumpFailureState(baseline, framesBytes, index, reportPath); }
                            catch (Exception diagnosticError) { Debug.LogError("CONFIRMED_REPLAY_DIAGNOSTIC_DUMP_FAILED " + diagnosticError); }
                        }
                        Require(result.Disposition == SimulationReplayDisposition.Applied && result.AppliedFrames == 1 && replay.ConfirmedTick == frame.AfterTick,
                            "First divergent tick " + frame.AfterTick + ": " + result.Disposition + ", expectedAfter=" + report.expectedAfterHash +
                            ", confirmedTick=" + replay.ConfirmedTick + ", confirmedHash=" + report.observedConfirmedHash);
                        Require(Equal(report.observedConfirmedHash, report.expectedAfterHash), "Applied frame full physics hash differs from .NET");
                        report.verifiedFrames++;
                    }
                    report.stage = "final";
                    Require(stream.Position == stream.Length && replay.ConfirmedTick == manifest.finalTick &&
                        Equal(Hex(replay.PhysicsHash), manifest.finalPhysicsHash), "Recorded final physics hash or archive length mismatch");
                    report.finalPhysicsHash = Hex(replay.PhysicsHash);
                }
                report.passed = true; report.firstDivergentTick = -1; report.stage = "complete";
                report.elapsedMilliseconds = timer.Elapsed.TotalMilliseconds; WriteReport(reportPath, report);
                Debug.Log("UNITY_MONO_CONFIRMED_REPLAY PASS frames=" + report.verifiedFrames + " finalTick=" + report.confirmedTick +
                    " hash=" + report.finalPhysicsHash + " report=" + Path.GetFullPath(reportPath));
            }
            catch (Exception error)
            {
                report.error = error.ToString(); report.elapsedMilliseconds = timer.Elapsed.TotalMilliseconds;
                WriteReport(reportPath, report);
                Debug.LogError("UNITY_MONO_CONFIRMED_REPLAY FAIL firstTick=" + report.firstDivergentTick + " stage=" + report.stage + " " + error);
                throw;
            }
        }
        private static string DumpFailureState(SimulationBaseline baseline, byte[] archive, int failureIndex, string reportPath)
        {
            var candidate = baseline.Restore();
            SimulationFrame firstFrame = null;
            using (var reader = new BinaryReader(new MemoryStream(archive, false)))
            {
                Require(reader.ReadInt32() == 0x31525443 && reader.ReadInt32() == 1, "Diagnostic archive header changed");
                int count = reader.ReadInt32(); Require(failureIndex >= 0 && failureIndex < count, "Diagnostic frame is outside archive");
                for (int index = 0; index <= failureIndex; index++)
                {
                    int size = reader.ReadInt32(); Require(size > 0 && size <= 8192, "Diagnostic frame size is invalid");
                    var frame = SimulationFrame.Decode(reader.ReadBytes(size));
                    if (index == 0) firstFrame = frame;
                    var commands = new PlayerCommand[frame.PlayerCount];
                    for (int owner = 0; owner < commands.Length; owner++)
                    {
                        bool human = frame.HumanControlled(owner);
                        candidate.SetHumanControlled(owner, human);
                        if (frame.ControlDirectionReset(owner))
                        { candidate.SetHumanControlled(owner, !human); candidate.SetHumanControlled(owner, human); }
                        commands[owner] = frame.Command(owner);
                    }
                    candidate.Step(commands);
                }
            }
            string directory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath)), "mono-divergence");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "actual.tick" + candidate.Tick.ToString("D6") + ".baseline.bin");
            var state = SimulationBaseline.Capture(candidate, baseline.Epoch, baseline.BaselineId);
            File.WriteAllBytes(path, state.Encode());
            if (failureIndex == 0) ConfirmedReplayStageDiagnostics.Write(baseline, firstFrame, state.PhysicsHash, Path.Combine(directory, "stages"));
            Debug.Log("CONFIRMED_REPLAY_DIAGNOSTIC_STATE tick=" + candidate.Tick + " fullPhysicsHash=" + Hex(state.PhysicsHash) + " path=" + path);
            return path;
        }
        private static void WriteReport(string path, VerificationReport report)
        {
            path = Path.GetFullPath(path); string parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            File.WriteAllText(path, JsonUtility.ToJson(report, true));
        }
        private static string Argument(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == key) return args[i + 1];
            return null;
        }
        private static byte[] ReadBounded(string path, int maximum)
        {
            long length = new FileInfo(path).Length;
            Require(length > 0 && length <= maximum, "Recorded fixture exceeds byte limit: " + Path.GetFileName(path));
            return File.ReadAllBytes(path);
        }
        private static string HexDigest(byte[] bytes) { using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes)); }
        private static string Hex(byte[] bytes) { return bytes == null ? "" : BitConverter.ToString(bytes).Replace("-", ""); }
        private static bool Equal(string left, string right) { return string.Equals(left, right, StringComparison.OrdinalIgnoreCase); }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
    }
}
