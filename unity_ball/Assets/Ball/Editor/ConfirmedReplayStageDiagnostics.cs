#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Globalization;
using System.Text;
using Ball.Domain;

namespace Ball.Editor
{
    // A diagnostic copy of first-frame phase dispatch, never a gameplay path.
    // Its result must equal the unmodified real Step's own full state hash on
    // that same runtime before any intermediate evidence is accepted.
    internal static class ConfirmedReplayStageDiagnostics
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        public static void Write(SimulationBaseline baseline, SimulationFrame frame, byte[] realStepHash, string directory)
        {
            if (frame.BeforeTick != baseline.Tick) throw new InvalidDataException("Phase diagnostics require the first baseline frame");
            var sim = baseline.Restore(); var commands = new PlayerCommand[frame.PlayerCount];
            for (int owner = 0; owner < commands.Length; owner++)
            {
                bool human = frame.HumanControlled(owner); sim.SetHumanControlled(owner, human);
                if (frame.ControlDirectionReset(owner)) { sim.SetHumanControlled(owner, !human); sim.SetHumanControlled(owner, human); }
                commands[owner] = frame.Command(owner);
            }
            var states = new Dictionary<string, byte[]>();
            Action<string> capture = name => states.Add(name, SimulationBaseline.Capture(sim, baseline.Epoch, baseline.BaselineId).Encode());
            typeof(MatchSimulation).GetProperty("Tick").GetSetMethod(true).Invoke(sim, new object[] { frame.AfterTick });
            Invoke(sim, "RecordAliveTick");
            for (int i = 0; i < sim.Bodies.Length; i++) if (sim.Bodies[i].Active) sim.Bodies[i].Previous = sim.Bodies[i].Position;
            var directions = (V2[])typeof(MatchSimulation).GetField("directions", Private).GetValue(sim);
            for (int owner = 0; owner < commands.Length; owner++) if (sim.IsHumanControlled(owner))
            {
                var input = commands[owner];
                if (input.Direction.LengthSquared > .000001f) directions[owner] = input.Direction.LengthSquared > 1 ? input.Direction.Normalized : input.Direction;
                else if (!input.KeepLastDirection) directions[owner] = new V2();
            }
            Invoke(sim, "UpdateMovementTargets");
            long actionMilliseconds = frame.BeforeTick * 40L;
            for (int owner = 0; owner < commands.Length; owner++) if (sim.IsHumanControlled(owner))
            {
                var input = commands[owner];
                if (input.Split)
                {
                    Invoke(sim, "SplitWithHistoricalTarget", owner, input.HasSplitDirection ? input.SplitDirection : directions[owner],
                        input.SplitRatio, input.HasSplitDirection, actionMilliseconds);
                    Invoke(sim, "UpdateMass"); Invoke(sim, "UpdateMovementTargets");
                }
                if (input.Feed) Invoke(sim, "Feed", owner, directions[owner], input.CenteredFeed || input.TargetRelativeFeed, actionMilliseconds);
            }
            capture("10-pre-ai");
            Invoke(sim, "UpdateAI"); capture("20-post-ai");
            Invoke(sim, "UpdateMass"); Invoke(sim, "UpdateMovementTargets");
            Invoke(sim, "MoveSpores"); capture("30-post-spores");
            Invoke(sim, "MoveViruses"); Invoke(sim, "FeedViruses"); capture("40-pre-body-move");
            Invoke(sim, "MoveBodies"); capture("50-post-body-move");
            Invoke(sim, "ResolveInteractions"); capture("60-post-interactions");
            Invoke(sim, "ReplenishWorld"); Invoke(sim, "UpdateRespawns"); Invoke(sim, "UpdateMass");
            var peak = typeof(MatchSimulation).GetField("peak", Private); peak.SetValue(sim, Math.Max((float)peak.GetValue(sim), sim.PlayerMass[0]));
            if (sim.Remaining <= .00001f) Invoke(sim, "Finish");
            using (var hasher = new ReplayStateHasher())
            {
                byte[] final = hasher.Hash(sim);
                if (!Equal(final, realStepHash)) throw new InvalidDataException("Diagnostic phase dispatch differs from real Step; do not use its intermediate evidence");
            }
            capture("70-final-validated");
            Directory.CreateDirectory(directory);
            foreach (var state in states) File.WriteAllBytes(Path.Combine(directory, state.Key + ".baseline.bin"), state.Value);
            File.WriteAllText(Path.Combine(directory, "validated-against-real-step.txt"), BitConverter.ToString(realStepHash).Replace("-", ""));
        }
        public static void WriteScalarProbe(string path)
        {
            float mass = 500f;
            float radius = IngestionRules.Radius(mass);
            float direct = (radius + 7) * 5;
            V2 vectorDirect = new V2(1, 0) * ((radius + 7) * 5);
            float forcedSingleAdd = RoundSingle(radius + 7) * 5;
            float wideIntermediate = (float)(((double)radius + 7) * 5);
            var text = new StringBuilder(); text.Append("{\n");
            AddScalar(text, "mass", mass); AddScalar(text, "radius", radius);
            AddScalar(text, "radiusPlus7Stored", radius + 7); AddScalar(text, "directExpression", direct);
            AddScalar(text, "vectorExpressionX", vectorDirect.X); AddScalar(text, "forcedSingleAddThenMultiply", forcedSingleAdd);
            AddScalar(text, "explicitDoubleIntermediate", wideIntermediate, true); text.Append("}\n");
            path = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, text.ToString());
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float RoundSingle(float value)
        { return BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(value)); }
        private static void AddScalar(StringBuilder text, string name, float value, bool last = false)
        {
            text.Append("  \"" + name + "\": {\"value\":" + value.ToString("R", CultureInfo.InvariantCulture) +
                ",\"bits\":\"0x" + BitConverter.SingleToInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture) + "\"}" + (last ? "\n" : ",\n"));
        }
        private static void Invoke(MatchSimulation sim, string name, params object[] arguments)
        {
            var method = typeof(MatchSimulation).GetMethod(name, Private);
            if (method == null) throw new MissingMethodException(typeof(MatchSimulation).FullName, name);
            method.Invoke(sim, arguments);
        }
        private static bool Equal(byte[] a, byte[] b)
        { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }
    }
}
