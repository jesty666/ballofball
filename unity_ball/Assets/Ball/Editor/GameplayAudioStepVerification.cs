using System;
using System.IO;
using Ball.Domain;
using UnityEngine;

namespace Ball.Editor
{
    // An entry-point differential, not a second implementation of gameplay.
    // The unscoped world uses the original local Step(command) entry; the
    // scoped world uses the exact owner-zero batch/source shape used by App.
    public static class GameplayAudioStepVerification
    {
        [Serializable] private sealed class CaseReport
        {
            public string name, finalPhysicsHash;
            public int seed, frames, splitBirths, feedBirths, splitNoBirth, feedNoBirth;
            public int movementCommands, stopCommands, turnCommands, capRejections;
            public int binaryComparisons, hashComparisons, enemyCounterComparisons;
        }
        [Serializable] private sealed class Report
        {
            public bool passed;
            public string unityVersion, simulationVersion, error;
            public int checks, totalFrames;
            public CaseReport[] cases;
            public string scope = "Unity Editor real MatchSimulation single-command versus action-scoped batch entry. " +
                "Every frame compares the complete SimulationStateCodec baseline bytes and ReplayStateHasher digest; " +
                "enemy-ingestion metadata is compared separately because it deliberately is not a physics codec field. " +
                "No network, audio-device, touch-latency or capacity acceptance; no PlayerPrefs or Unity Random writes.";
        }
        private static Report report;
        private static void Check(bool value, string message)
        { report.checks++; if (!value) throw new InvalidOperationException(message); }
        private static bool Equal(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
        private static string Hex(byte[] bytes)
        { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }

        private static MatchSimulation World(GameMode mode, int seed, float mass, bool capped)
        {
            var sim = new MatchSimulation(new MatchConfig(mode, seed: seed, duration: 180, players: 4,
                foodCount: mass < 36 ? 0 : 32, playerStartMass: mass, uniformStartMass: true,
                teamIds: mode == GameMode.Teams ? new[] { 1, 1, 2, 2 } : null));
            sim.SetHumanControlled(0, true);
            var cp = sim.CaptureCheckpoint();
            Array.Clear(cp.VirusActive, 0, cp.VirusActive.Length);
            for (int slot = 0; slot < MatchConfig.MaxFragments; slot++) cp.Bodies[slot] = new Body();
            int count = capped ? MatchConfig.MaxFragments : 1;
            for (int i = 0; i < count; i++)
            {
                var point = new V2(110 + i % 4 * 4, 110 + i / 4 * 4);
                cp.Bodies[i] = new Body { Active = true, Owner = 0, ExternalId = -1,
                    Mass = capped ? 1000 : mass, Position = point, Previous = point,
                    Velocity = new V2(1, 0), LastVelocity = new V2(1, 0), Steering = new V2(1, 0),
                    Generation = ++cp.Generation, MergeAt = 1000 };
            }
            // The other three owners remain real AI. Separate starting points
            // make the initial successful and rejected action checks explicit;
            // all later world interactions/RNG/AI are left enabled in both worlds.
            V2[] otherStarts = { new V2(20, 20), new V2(225, 225), new V2(20, 225) };
            for (int owner = 1; owner < sim.Config.Players; owner++)
            {
                int slot = owner * MatchConfig.MaxFragments;
                var body = cp.Bodies[slot]; body.Position = body.Previous = otherStarts[owner - 1];
                body.Mass = 100; cp.Bodies[slot] = body;
            }
            cp.FeedAt[0] = 0; cp.ProtectionUntil[0] = 0;
            sim.RestoreCheckpoint(cp);
            return sim;
        }

        private static PlayerCommand Command(int frame)
        {
            int phase = frame % 80;
            V2 direction = phase < 20 ? new V2(1, 0) : phase < 30 ? new V2() :
                phase < 50 ? new V2(0, 1) : phase < 60 ? new V2(-1, 0) : new V2(0, -1);
            return new PlayerCommand { Direction = direction,
                Split = frame == 0 || frame % 17 == 8 || phase == 25,
                Feed = frame % 31 < 22, SplitRatio = frame % 3 == 0 ? .5f : .25f,
                HasSplitDirection = frame % 17 == 8, SplitDirection = new V2(-1, 0),
                KeepLastDirection = phase == 29, CenteredFeed = phase >= 20 && phase < 29,
                TargetRelativeFeed = phase >= 60 && phase < 68 };
        }

        private static CaseReport RunCase(GameMode mode, int seed, float mass, bool capped)
        {
            var result = new CaseReport { name = mode.ToString().ToLowerInvariant() + "-" + seed +
                (capped ? "-cap16" : mass < 36 ? "-low-mass" : "-mixed"), seed = seed };
            var plain = World(mode, seed, mass, capped);
            var scoped = World(mode, seed, mass, capped);
            var commands = new PlayerCommand[scoped.Config.Players];
            var sources = new SimulationActionSource[scoped.Config.Players];
            var attempts = new SimulationActionAttempt[SimulationActionTrace.MaxAttempts];
            var births = new SimulationBirth[SimulationActionTrace.MaxBirths];
            using (var plainHasher = new ReplayStateHasher())
            using (var scopedHasher = new ReplayStateHasher())
            {
                Check(Equal(SimulationBaseline.Capture(plain, 1, 1).Encode(),
                    SimulationBaseline.Capture(scoped, 1, 1).Encode()), result.name + " initial worlds differ");
                for (int frame = 0; frame < 320; frame++)
                {
                    PlayerCommand command = Command(frame); uint step = (uint)scoped.Tick + 1;
                    commands[0] = command;
                    sources[0] = new SimulationActionSource(1, command.Split ? step : 0,
                        command.Feed ? 1u : 0, command.Feed ? step : 0);
                    plain.Step(command); scoped.Step(commands, sources);
                    string where = result.name + " frame=" + frame;
                    byte[] a = SimulationBaseline.Capture(plain, 1, 1).Encode();
                    byte[] b = SimulationBaseline.Capture(scoped, 1, 1).Encode();
                    Check(Equal(a, b), where + " full physics codec bytes differ"); result.binaryComparisons++;
                    byte[] hash = plainHasher.Hash(plain);
                    Check(Equal(hash, scopedHasher.Hash(scoped)), where + " full physics digest differs"); result.hashComparisons++;
                    result.finalPhysicsHash = Hex(hash);
                    for (int owner = 0; owner < plain.Config.Players; owner++)
                    {
                        Check(plain.GetEnemyBodyIngestions(owner) == scoped.GetEnemyBodyIngestions(owner),
                            where + " enemy audio metadata differs owner=" + owner);
                        result.enemyCounterComparisons++;
                    }
                    int ac, bc; scoped.CopyActionTrace(0, attempts, births, out ac, out bc);
                    for (int i = 0; i < ac; i++)
                    {
                        if (attempts[i].Kind == SimulationBirthKind.Split)
                        { result.splitBirths += attempts[i].BirthCount; if (attempts[i].BirthCount == 0) result.splitNoBirth++; }
                        else
                        { result.feedBirths += attempts[i].BirthCount; if (attempts[i].BirthCount == 0) result.feedNoBirth++; }
                    }
                    if (frame == 0)
                    {
                        Check(ac == 2 && attempts[0].Kind == SimulationBirthKind.Split &&
                            attempts[1].Kind == SimulationBirthKind.Feed, where + " did not run both requested actions");
                        if (capped)
                        { Check(attempts[0].BirthCount == 0, where + " cap16 did not reject split"); result.capRejections++; }
                        else if (mass < 36)
                            Check(bc == 0, where + " low-mass split/feed unexpectedly produced a birth");
                        else
                            Check(attempts[0].BirthCount > 0 && attempts[1].BirthCount > 0,
                                where + " successful split/feed fixture did not exercise real births");
                    }
                    var ordinaryTrace = plain.CaptureActionTrace(0);
                    Check(ordinaryTrace.AttemptCount == 0 && ordinaryTrace.BirthCount == 0,
                        where + " unscoped entry unexpectedly created attributed births");
                    if (command.Direction.LengthSquared > 0) result.movementCommands++; else result.stopCommands++;
                    if (frame % 80 == 30 || frame % 80 == 50 || frame % 80 == 60) result.turnCommands++;
                    Check(plain.Tick == frame + 1 && scoped.Tick == plain.Tick && plain.Phase == MatchPhase.Playing,
                        where + " stopped advancing real gameplay");
                    result.frames++; report.totalFrames++;
                }
            }
            Check(result.movementCommands > 0 && result.stopCommands > 0 && result.turnCommands > 0,
                result.name + " missed movement/stop/turn coverage");
            return result;
        }

        // -executeMethod Ball.Editor.GameplayAudioStepVerification.Verify
        // Optional: -gameplayAudioStepReport /absolute/new-report.json
        public static void Verify()
        {
            report = new Report { unityVersion = Application.unityVersion,
                simulationVersion = MatchSimulation.SimulationVersion, cases = new CaseReport[4] };
            string path = null; string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-gameplayAudioStepReport");
            if (index >= 0 && index + 1 < args.Length) path = Path.GetFullPath(args[index + 1]);
            try
            {
                report.cases[0] = RunCase(GameMode.Free, 1973, 400, false);
                report.cases[1] = RunCase(GameMode.Free, 4364, 30, false);
                report.cases[2] = RunCase(GameMode.Teams, 1973, 16000, true);
                report.cases[3] = RunCase(GameMode.Teams, 4364, 1380, false);
                report.passed = true;
                Debug.Log("GAMEPLAY_AUDIO_STEP_VERIFY PASS frames=" + report.totalFrames + " checks=" + report.checks);
            }
            catch (Exception error) { report.error = error.ToString(); Debug.LogError("GAMEPLAY_AUDIO_STEP_VERIFY FAIL " + error); throw; }
            finally
            {
                if (!string.IsNullOrEmpty(path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    using (var writer = new StreamWriter(file)) writer.Write(JsonUtility.ToJson(report, true));
                }
            }
        }
    }
}
