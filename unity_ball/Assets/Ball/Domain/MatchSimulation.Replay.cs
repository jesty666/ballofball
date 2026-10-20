using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Ball.Domain
{
    public sealed partial class MatchSimulation
    {
        internal bool[] ReplayHumanMask() { return (bool[])humanControlled.Clone(); }
        internal void ReplayHumanMask(bool[] mask, bool[] controlResets)
        {
            for (int i = 0; i < mask.Length; i++)
            { SetHumanControlled(i, mask[i]); if (controlResets[i]) ClearSteering(i); }
        }
        internal void ReplayCopyDirections(V2[] destination,int[] powers)
        { Array.Copy(directions,destination,directions.Length);Array.Copy(nativePowerRaw,powers,nativePowerRaw.Length); }
        internal void ReplayDetectControlResets(V2[] previous,int[] powers,bool[] resets)
        {
            for (int i = 0; i < previous.Length; i++)
            {
                if (BitConverter.SingleToInt32Bits(directions[i].X) == BitConverter.SingleToInt32Bits(previous[i].X) &&
                    BitConverter.SingleToInt32Bits(directions[i].Y) == BitConverter.SingleToInt32Bits(previous[i].Y)&&nativePowerRaw[i]==powers[i]) continue;
                if (BitConverter.SingleToInt32Bits(directions[i].X) != 0 || BitConverter.SingleToInt32Bits(directions[i].Y) != 0||nativePowerRaw[i]!=NativeSteeringRules.RawPowerAbsent)
                    throw new InvalidOperationException("Out-of-step steering mutation requires a new baseline");
                // SetHumanControlled can toggle twice between fixed steps. The
                // final mask alone cannot preserve its steering-clear effect.
                resets[i] = true;
            }
        }
        internal void WriteReplayState(BinaryWriter w, ReplayRandomDigest randomDigest)
        {
            w.Write(MatchSimulation.PhysicsRevision);
            w.Write(Tick);
            w.Write(FoodVersion);
            w.Write(StaticFoodVersion);
            w.Write((int)Phase);
            w.Write(peak);
            w.Write(generation);
            w.Write(worldEntityGeneration);
            SimulationStateCodec.WriteBodies(w, Bodies);
            SimulationStateCodec.WritePellets(w, Pellets);
            SimulationStateCodec.WriteVectors(w, Viruses);
            SimulationStateCodec.WriteVectors(w, VirusPrevious);
            SimulationStateCodec.WriteVectors(w, VirusVelocity);
            SimulationStateCodec.WriteFloats(w, VirusMass);
            SimulationStateCodec.WriteBools(w, VirusActive);
            SimulationStateCodec.WriteInts(w, VirusGenerations);
            SimulationStateCodec.WriteFloats(w, PlayerMass);
            SimulationStateCodec.WriteFloats(w, TeamMass);
            SimulationStateCodec.WriteVectors(w, TeamCenters);
            SimulationStateCodec.WriteInts(w, AuthoritativeBallCounts);
            SimulationStateCodec.WriteInts(w, SpawnVersions);
            SimulationStateCodec.WriteVectors(w, directions);
            SimulationStateCodec.WriteVectors(w, centers);
            SimulationStateCodec.WriteVectors(w, movementTargets);
            SimulationStateCodec.WriteBools(w, humanControlled);
            SimulationStateCodec.WriteBools(w, authoritativeBallCountKnown);
            SimulationStateCodec.WriteBools(w, authoritativeHydrating);
            SimulationStateCodec.WriteFloats(w, respawnAt);
            SimulationStateCodec.WriteFloats(w, protectionUntil);
            SimulationStateCodec.WriteFloats(w, feedAt);
            SimulationStateCodec.WriteInts(w, fragmentCounts);
            SimulationStateCodec.WriteInts(w, collisionFragmentCounts);
            w.Write(AIStateRevision); SimulationStateCodec.WriteInts(w, aiTargets); SimulationStateCodec.WriteInts(w, aiTargetGenerations);
            SimulationStateCodec.WriteFloats(w, aiActionAt); w.Write(aiIntents.Length);
            foreach (BotIntent intent in aiIntents) w.Write((int)intent);
            w.Write(AISplitActions); w.Write(AISupportFeeds);
            if(Config.HumanSupportGrowthCycle)
            {
                w.Write(aiSupportPhases.Length);
                foreach(var phase in aiSupportPhases) w.Write((int)phase);
            }
            if(Config.AIDifficulty!=BotDifficulty.Legacy)
                SimulationStateCodec.WriteBotPlans(w,botPlans,botTeamPlans,AIFoodGoals,AIRecoveries,AIHarvests,AITeamTransfers);
            if (randomDigest == null)
            {
                if (randomOperations.Count > SimulationStateCodec.MaxRandomOperations) throw new InvalidDataException("Replay random history limit");
                w.Write(randomOperations.Count); foreach (byte op in randomOperations) w.Write(op);
            }
            else randomDigest.Write(w, random, randomOperations);
            SimulationStateCodec.WriteResult(w, Result);
            SimulationStateCodec.WriteInts(w, playerBodyIngestions); SimulationStateCodec.WriteInts(w, playerEliminations);
            SimulationStateCodec.WriteInts(w, playerAliveTicks); w.Write((byte)(playerStatisticsComplete ? 2 : 1));
            if(Config.Interactions==InteractionSchedule.MainPerBallV1)SimulationStateCodec.WriteBallOrder(w,Bodies,nextBallOrderKey);
            SimulationStateCodec.WriteNativePower(w,nativePowerRaw,Config.Players,humanControlled);
        }
    }

    // Only a fixed 1024-operation tail is rehashed per physics state. Complete
    // RNG blocks form a versioned SHA256 chain; count+chain+tail represents the
    // full seed/operation history without scanning it again every frame.
    internal sealed class ReplayRandomDigest : IDisposable
    {
        private const int Block = 1024;
        private readonly SHA256 sha = SHA256.Create();
        private readonly byte[] block = new byte[32 + Block];
        private byte[] chain = new byte[32];
        private object identity;
        private int consumed;
        public void Write(BinaryWriter w, object randomIdentity, IList<byte> operations)
        {
            if (!ReferenceEquals(identity, randomIdentity) || operations.Count < consumed)
            { identity = randomIdentity; consumed = 0; Array.Clear(chain, 0, chain.Length); }
            if (operations.Count > SimulationStateCodec.MaxRandomOperations) throw new InvalidDataException("Replay random history limit");
            while (operations.Count - consumed >= Block)
            {
                Buffer.BlockCopy(chain, 0, block, 0, 32);
                for (int i = 0; i < Block; i++) block[32 + i] = operations[consumed + i];
                chain = sha.ComputeHash(block); consumed += Block;
            }
            w.Write(operations.Count); w.Write(chain); w.Write(operations.Count - consumed);
            for (int i = consumed; i < operations.Count; i++) w.Write(operations[i]);
        }
        public void Dispose() { sha.Dispose(); }
    }

    // Bound, reusable stream: hashing never constructs a checkpoint or a
    // whole-world byte array. Output digest/selected frame arrays remain small.
    public sealed class ReplayStateHasher : IDisposable
    {
        private readonly BufferedHashStream stream = new BufferedHashStream();
        private readonly BinaryWriter writer;
        private readonly ReplayRandomDigest random = new ReplayRandomDigest();
        public ReplayStateHasher() { writer = new BinaryWriter(stream, Encoding.UTF8, true); }
        public byte[] Hash(MatchSimulation simulation)
        {
            if (simulation == null) throw new ArgumentNullException("simulation");
            try
            {
                writer.Write(0x31485343); // CSH1 canonical physics hash schema.
                SimulationStateCodec.WriteConfiguration(writer, simulation.Config);
                simulation.WriteReplayState(writer, random); writer.Flush();
                return stream.Finish();
            }
            catch { stream.Reset(); throw; }
        }
        public byte[] Hash(MatchConfig config, MatchSimulationCheckpoint checkpoint)
        {
            if (config == null || checkpoint == null) throw new ArgumentNullException("checkpoint");
            if((checkpoint.InteractionSchedule??0)!=(int)config.Interactions||(checkpoint.DecayPolicy??0)!=(int)config.Decay||
                (checkpoint.VirusCapacityPolicy??0)!=(int)config.VirusCapacity)
                throw new ArgumentException("Checkpoint physics policies differ from configuration","checkpoint");
            VirusCapacityRules.ValidateCheckpoint(checkpoint);
            try
            {
                writer.Write(0x31485343);
                SimulationStateCodec.WriteConfiguration(writer, config);
                // Checkpoint arrays are caller-owned/mutable. Only live
                // simulation RNG histories qualify for the append-only cache.
                using (var checkpointRandom = new ReplayRandomDigest())
                    SimulationStateCodec.WriteCheckpointState(writer, checkpoint, checkpointRandom);
                writer.Flush();
                return stream.Finish();
            }
            catch { stream.Reset(); throw; }
        }
        public void Dispose() { writer.Dispose(); stream.Dispose(); random.Dispose(); }
        private sealed class BufferedHashStream : Stream
        {
            private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            private readonly byte[] buffer = new byte[8192]; private int count;
            private void FlushBlock() { if (count != 0) { hash.AppendData(buffer, 0, count); count = 0; } }
            public byte[] Finish() { FlushBlock(); return hash.GetHashAndReset(); }
            public void Reset() { count = 0; hash.GetHashAndReset(); }
            public override void Write(byte[] bytes, int offset, int length)
            {
                while (length > 0)
                { int take = Math.Min(length, buffer.Length - count); Buffer.BlockCopy(bytes, offset, buffer, count, take);
                    count += take; offset += take; length -= take; if (count == buffer.Length) FlushBlock(); }
            }
            public override void Write(ReadOnlySpan<byte> bytes)
            {
                while (bytes.Length > 0)
                { int take = Math.Min(bytes.Length, buffer.Length - count); bytes.Slice(0, take).CopyTo(buffer.AsSpan(count));
                    count += take; bytes = bytes.Slice(take); if (count == buffer.Length) FlushBlock(); }
            }
            public override void WriteByte(byte value) { buffer[count++] = value; if (count == buffer.Length) FlushBlock(); }
            public override void Flush() { FlushBlock(); }
            public override bool CanRead { get { return false; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return true; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override int Read(byte[] b, int o, int n) { throw new NotSupportedException(); }
            public override long Seek(long n, SeekOrigin o) { throw new NotSupportedException(); }
            public override void SetLength(long n) { throw new NotSupportedException(); }
            protected override void Dispose(bool disposing) { if (disposing) hash.Dispose(); base.Dispose(disposing); }
        }
    }

    public enum SimulationReplayDisposition
    { Applied, BufferedGap, Duplicate, Stale, WrongIdentity, IncompatibleConfiguration, LimitExceeded, HashMismatch, BaselineRequired }
    public struct SimulationReplayResult
    {
        public readonly SimulationReplayDisposition Disposition;
        public readonly int AppliedFrames;
        public SimulationReplayResult(SimulationReplayDisposition disposition, int applied = 0)
        { Disposition = disposition; AppliedFrames = applied; }
    }

    // In-memory confirmed shadow. No Unity, transport, authority mutation or
    // speculative inputs. AI executes the existing custom C# stage from saved
    // state; each actual complete physics hash must match before advancing ACK.
    public sealed class ConfirmedSimulationReplay : IDisposable
    {
        private readonly uint expectedEpoch;
        private readonly int maxPendingFrames, maxPendingBytes, maxRecoveryFrames;
        private readonly SortedDictionary<int, SimulationFrame> pending = new SortedDictionary<int, SimulationFrame>();
        private readonly List<SimulationFrame> recoveryFrames = new List<SimulationFrame>();
        private readonly Dictionary<int, byte[]> recent = new Dictionary<int, byte[]>();
        private readonly Queue<int> recentOrder = new Queue<int>();
        private SimulationBaseline recoveryBaseline;
        private ReplayStateHasher hasher;
        private byte[] configuration, currentHash, originalBaselineHash;
        private int pendingBytes;
        public MatchSimulation Simulation { get; private set; }
        public uint Epoch { get { return expectedEpoch; } }
        public uint BaselineId { get; private set; }
        public int ConfirmedTick { get; private set; }
        public bool NeedsBaseline { get; private set; }
        public int PendingFrames { get { return pending.Count; } }
        public int PendingBytes { get { return pendingBytes; } }
        public byte[] PhysicsHash { get { return currentHash == null ? null : (byte[])currentHash.Clone(); } }
        public int MissingFromTick { get { return pending.Count == 0 ? 0 : ConfirmedTick + 1; } }
        public int MissingThroughTick
        {
            get { if (pending.Count == 0) return 0; foreach (int tick in pending.Keys) return tick - 1; return 0; }
        }
        public ConfirmedSimulationReplay(uint epoch, int maxPendingFrames = 64, int maxPendingBytes = 1024 * 1024, int maxRecoveryFrames = 250)
        {
            if (epoch == 0 || maxPendingFrames < 1 || maxPendingBytes < 1 || maxRecoveryFrames < 1)
                throw new ArgumentException("Invalid replay limits");
            expectedEpoch = epoch; this.maxPendingFrames = maxPendingFrames; this.maxPendingBytes = maxPendingBytes;
            this.maxRecoveryFrames = maxRecoveryFrames;
        }
        public bool InstallBaseline(SimulationBaseline baseline)
        {
            if (baseline == null || baseline.Epoch != expectedEpoch || baseline.BaselineId < BaselineId) return false;
            if (configuration != null && (baseline.Tick < ConfirmedTick || !SimulationStateCodec.Same(configuration, baseline.ConfigurationValue))) return false;
            if (configuration != null && baseline.BaselineId == BaselineId)
            {
                if (!SimulationStateCodec.Same(originalBaselineHash, baseline.HashValue))
                    throw new InvalidDataException("Conflicting replay baseline");
                return false;
            }
            // No state/cursor/queues change until complete candidate validation.
            var candidate = baseline.Restore();
            var candidateHasher = new ReplayStateHasher();
            byte[] candidateHash;
            try { candidateHash = candidateHasher.Hash(candidate); }
            catch { candidateHasher.Dispose(); throw; }
            if (!SimulationStateCodec.Same(candidateHash, baseline.HashValue))
            { candidateHasher.Dispose(); throw new InvalidDataException("Invalid restored replay baseline"); }
            if (hasher != null) hasher.Dispose();
            Simulation = candidate; hasher = candidateHasher; BaselineId = baseline.BaselineId; ConfirmedTick = candidate.Tick;
            configuration = baseline.ConfigurationValue; currentHash = candidateHash; originalBaselineHash = baseline.HashValue;
            recoveryBaseline = baseline; recoveryFrames.Clear(); recent.Clear(); recentOrder.Clear(); ClearPending(); NeedsBaseline = false;
            return true;
        }
        public bool InstallBaseline(byte[] encoded)
        {
            // Decode itself restores/validates a disposable candidate. This
            // extra baseline-only pass prioritizes atomicity over zero copying.
            return InstallBaseline(SimulationBaseline.Decode(encoded));
        }
        public SimulationReplayResult Receive(SimulationFrame frame)
        {
            if (frame == null || frame.Epoch != expectedEpoch || frame.BaselineId != BaselineId)
                return Result(SimulationReplayDisposition.WrongIdentity);
            if (Simulation == null || NeedsBaseline) return Result(SimulationReplayDisposition.BaselineRequired);
            if (!SimulationStateCodec.Same(configuration, frame.ConfigurationValue) || frame.PlayerCount != Simulation.Config.Players)
                return Result(SimulationReplayDisposition.IncompatibleConfiguration);
            if (frame.AfterTick <= ConfirmedTick)
            {
                byte[] known;
                if (!recent.TryGetValue(frame.AfterTick, out known)) return Result(SimulationReplayDisposition.Stale);
                if (!SimulationStateCodec.Same(known, frame.FingerprintValue)) return Fail(SimulationReplayDisposition.HashMismatch);
                return Result(SimulationReplayDisposition.Duplicate);
            }
            SimulationFrame previous;
            if (pending.TryGetValue(frame.AfterTick, out previous))
            {
                if (!SimulationStateCodec.Same(previous.FingerprintValue, frame.FingerprintValue)) return Fail(SimulationReplayDisposition.HashMismatch);
                return Result(SimulationReplayDisposition.Duplicate);
            }
            if (frame.BeforeTick > ConfirmedTick)
            {
                if ((long)frame.AfterTick - ConfirmedTick > maxPendingFrames + 1L || pending.Count >= maxPendingFrames ||
                    (long)pendingBytes + frame.EncodedLength > maxPendingBytes) return Fail(SimulationReplayDisposition.LimitExceeded);
                pending.Add(frame.AfterTick, frame); pendingBytes += frame.EncodedLength;
                return Result(SimulationReplayDisposition.BufferedGap);
            }
            int applied = 0;
            while (frame != null)
            {
                if (!Advance(frame)) return new SimulationReplayResult(SimulationReplayDisposition.HashMismatch, applied);
                applied++;
                if (pending.TryGetValue(ConfirmedTick + 1, out frame))
                { pending.Remove(ConfirmedTick + 1); pendingBytes -= frame.EncodedLength; }
                else frame = null;
            }
            return new SimulationReplayResult(SimulationReplayDisposition.Applied, applied);
        }
        private bool Advance(SimulationFrame frame)
        {
            if (frame.BeforeTick != ConfirmedTick) throw new InvalidOperationException("Replay must remain contiguous");
            try
            {
                Simulation.ReplayHumanMask(frame.HumanValue, frame.ControlResetValue);
                if (!SimulationStateCodec.Same(hasher.Hash(Simulation), frame.BeforeValue)) throw new InvalidDataException("Replay pre-step hash mismatch");
                Simulation.Step(frame.CommandsValue);
                byte[] after = hasher.Hash(Simulation);
                if (Simulation.Tick != frame.AfterTick || !SimulationStateCodec.Same(after, frame.AfterValue))
                    throw new InvalidDataException("Replay post-step hash mismatch");
                ConfirmedTick = frame.AfterTick; currentHash = after; recoveryFrames.Add(frame);
                recent.Add(frame.AfterTick, frame.FingerprintValue); recentOrder.Enqueue(frame.AfterTick);
                while (recentOrder.Count > maxRecoveryFrames) recent.Remove(recentOrder.Dequeue());
                // Rotate only from a state whose post-hash has just matched.
                // Keep the previous anchor until the new capture is complete.
                if (recoveryFrames.Count >= maxRecoveryFrames)
                { var next = SimulationBaseline.Capture(Simulation, expectedEpoch, BaselineId); recoveryBaseline = next; recoveryFrames.Clear(); }
                return true;
            }
            catch (Exception e) when (e is InvalidDataException || e is ArgumentException || e is InvalidOperationException)
            {
                Fail(SimulationReplayDisposition.HashMismatch);
                try { RecoverConfirmedPrefix(); }
                catch
                {
                    // A broken recovery anchor is fatal for this shadow. Do
                    // not expose the unverified advanced world to consumers.
                    if (hasher != null) hasher.Dispose(); hasher = null; Simulation = null;
                }
                return false;
            }
        }
        private void RecoverConfirmedPrefix()
        {
            var candidate = recoveryBaseline.Restore(); var candidateHasher = new ReplayStateHasher();
            try
            {
                foreach (var frame in recoveryFrames)
                {
                    candidate.ReplayHumanMask(frame.HumanValue, frame.ControlResetValue);
                    if (!SimulationStateCodec.Same(candidateHasher.Hash(candidate), frame.BeforeValue)) throw new InvalidDataException("Recovery prefix pre-hash mismatch");
                    candidate.Step(frame.CommandsValue);
                    if (!SimulationStateCodec.Same(candidateHasher.Hash(candidate), frame.AfterValue)) throw new InvalidDataException("Recovery prefix post-hash mismatch");
                }
            }
            catch { candidateHasher.Dispose(); throw; }
            hasher.Dispose(); Simulation = candidate; hasher = candidateHasher;
        }
        private SimulationReplayResult Fail(SimulationReplayDisposition reason) { ClearPending(); NeedsBaseline = true; return Result(reason); }
        private void ClearPending() { pending.Clear(); pendingBytes = 0; }
        private static SimulationReplayResult Result(SimulationReplayDisposition disposition) { return new SimulationReplayResult(disposition); }
        public void Dispose() { if (hasher != null) hasher.Dispose(); }
    }
}

