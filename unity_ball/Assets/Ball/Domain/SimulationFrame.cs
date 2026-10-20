using System;
using System.IO;

namespace Ball.Domain
{
    // Phase-one self-hosted C# replay contract. AI plans again from its complete
    // saved state at the same Step stage; this is not native Q20 synchronization.
    public struct SimulationInputIdentity
    {
        public uint SessionGeneration, ControlSequence, ActionSequence;
        public SimulationInputIdentity(uint session, uint control, uint action)
        { SessionGeneration = session; ControlSequence = control; ActionSequence = action; }
    }

    public sealed class SimulationFrame
    {
        public readonly uint Epoch, BaselineId;
        public readonly int BeforeTick, AfterTick;
        internal readonly PlayerCommand[] CommandsValue;
        internal readonly bool[] HumanValue, ControlResetValue;
        internal readonly SimulationInputIdentity[] IdentitiesValue;
        internal readonly byte[] ConfigurationValue, BeforeValue, AfterValue;
        private byte[] encoded, fingerprint;
        public int PlayerCount { get { return CommandsValue.Length; } }
        public byte[] ConfigurationFingerprint { get { return (byte[])ConfigurationValue.Clone(); } }
        public byte[] BeforeHash { get { return (byte[])BeforeValue.Clone(); } }
        public byte[] AfterHash { get { return (byte[])AfterValue.Clone(); } }
        public PlayerCommand Command(int owner) { return CommandsValue[owner]; }
        public bool HumanControlled(int owner) { return HumanValue[owner]; }
        public bool ControlDirectionReset(int owner) { return ControlResetValue[owner]; }
        public SimulationInputIdentity InputIdentity(int owner) { return IdentitiesValue[owner]; }
        public int EncodedLength { get { return EncodedValue.Length; } }
        internal byte[] EncodedValue { get { return encoded ?? (encoded = SimulationStateCodec.EncodeFrame(this)); } }
        internal byte[] FingerprintValue { get { return fingerprint ?? (fingerprint = SimulationStateCodec.Digest(EncodedValue)); } }

        public SimulationFrame(uint epoch, uint baselineId, int beforeTick, PlayerCommand[] commands, bool[] humans,
            SimulationInputIdentity[] identities, byte[] configuration, byte[] beforeHash, byte[] afterHash, bool[] controlResets = null)
            : this(epoch, baselineId, beforeTick, commands, humans, identities, configuration, beforeHash, afterHash, false, controlResets) { }

        internal SimulationFrame(uint epoch, uint baselineId, int beforeTick, PlayerCommand[] commands, bool[] humans,
            SimulationInputIdentity[] identities, byte[] configuration, byte[] beforeHash, byte[] afterHash, bool ownedSelection, bool[] controlResets = null)
        {
            if (epoch == 0 || baselineId == 0 || beforeTick < 0 || beforeTick == int.MaxValue)
                throw new ArgumentException("Invalid confirmed-frame identity");
            if (commands == null || commands.Length < 1 || commands.Length > 64 || humans == null || humans.Length != commands.Length ||
                identities == null || identities.Length != commands.Length)
                throw new ArgumentException("One command, human flag and input identity per player is required");
            SimulationStateCodec.RequireDigest(configuration); SimulationStateCodec.RequireDigest(beforeHash); SimulationStateCodec.RequireDigest(afterHash);
            for (int i = 0; i < commands.Length; i++) SimulationStateCodec.ValidateCommand(commands[i]);
            if (controlResets != null && controlResets.Length != commands.Length) throw new ArgumentException("Control reset length mismatch");
            Epoch = epoch; BaselineId = baselineId; BeforeTick = beforeTick; AfterTick = beforeTick + 1;
            CommandsValue = ownedSelection ? commands : (PlayerCommand[])commands.Clone();
            HumanValue = ownedSelection ? humans : (bool[])humans.Clone();
            ControlResetValue = controlResets == null ? new bool[commands.Length] : ownedSelection ? controlResets : (bool[])controlResets.Clone();
            IdentitiesValue = ownedSelection ? identities : (SimulationInputIdentity[])identities.Clone();
            ConfigurationValue = (byte[])configuration.Clone(); BeforeValue = (byte[])beforeHash.Clone(); AfterValue = (byte[])afterHash.Clone();
        }

        public byte[] Encode() { return (byte[])EncodedValue.Clone(); }
        public static SimulationFrame Decode(byte[] bytes) { return SimulationStateCodec.DecodeFrame(bytes); }
    }

    public sealed class SimulationBaseline
    {
        public readonly uint Epoch, BaselineId;
        public readonly int Tick;
        private readonly byte[] encoded, configuration, stateHash;
        public int EncodedLength { get { return encoded.Length; } }
        public byte[] ConfigurationFingerprint { get { return (byte[])configuration.Clone(); } }
        public byte[] PhysicsHash { get { return (byte[])stateHash.Clone(); } }
        internal byte[] ConfigurationValue { get { return configuration; } }
        internal byte[] HashValue { get { return stateHash; } }
        internal SimulationBaseline(byte[] bytes, uint epoch, uint baselineId, int tick, byte[] config, byte[] hash)
        { encoded = bytes; Epoch = epoch; BaselineId = baselineId; Tick = tick; configuration = config; stateHash = hash; }
        public byte[] Encode() { return (byte[])encoded.Clone(); }
        public static SimulationBaseline Capture(MatchSimulation simulation, uint epoch, uint baselineId)
        { return SimulationStateCodec.CaptureBaseline(simulation, epoch, baselineId); }
        public static SimulationBaseline Decode(byte[] bytes) { return SimulationStateCodec.DecodeBaseline(bytes); }
        // All decoding/validation/restore happens in a fresh instance. A caller
        // swaps it in only after this succeeds, preserving the live baseline.
        public MatchSimulation Restore() { return SimulationStateCodec.RestoreBaseline(encoded); }
    }

    public sealed class SimulationFrameRecorder : IDisposable
    {
        private readonly MatchSimulation simulation;
        private readonly ReplayStateHasher hasher;
        private readonly byte[] configuration;
        private readonly int[] playerIds;
        private readonly PlayerRecord[] rosterPlayers;
        private readonly BallRecord[] rosterBalls;
        private readonly V2[] previousDirections;
        private readonly int[] previousNativePower;
        private uint epoch, baselineId;
        private Pending pending;
        public sealed class Pending
        {
            internal int Tick;
            internal PlayerCommand[] Commands;
            internal bool[] Humans, ControlResets;
            internal SimulationInputIdentity[] Identities;
            internal byte[] Before;
        }
        public SimulationFrameRecorder(MatchSimulation source, uint epoch, uint baselineId)
        {
            if (source == null || epoch == 0 || baselineId == 0) throw new ArgumentException("Invalid frame recorder");
            simulation = source; this.epoch = epoch; this.baselineId = baselineId;
            hasher = new ReplayStateHasher(); configuration = SimulationStateCodec.ConfigurationFingerprint(source.Config);
            playerIds = (int[])source.Config.PlayerIds.Clone();
            rosterPlayers = source.Config.SceneRoster == null ? null : (PlayerRecord[])source.Config.SceneRoster.Players.Clone();
            rosterBalls = source.Config.SceneRoster == null ? null : (BallRecord[])source.Config.SceneRoster.Balls.Clone();
            previousDirections = new V2[source.Config.Players];previousNativePower=new int[source.Config.Players];
            source.ReplayCopyDirections(previousDirections,previousNativePower);
        }
        public SimulationBaseline CaptureBaseline() { ValidateConfiguration(); return SimulationBaseline.Capture(simulation, epoch, baselineId); }
        public void ChangeBaseline(uint nextBaseline)
        {
            if (pending != null || nextBaseline <= baselineId) throw new InvalidOperationException("Baseline must advance outside a pending step");
            baselineId = nextBaseline;
        }
        public Pending Begin(PlayerCommand[] selectedCommands, SimulationInputIdentity[] selectedIdentities = null)
        {
            ValidateConfiguration();
            if (pending != null || simulation.Phase != MatchPhase.Playing) throw new InvalidOperationException("No advanceable frame boundary");
            if (selectedCommands == null || selectedCommands.Length != simulation.Config.Players)
                throw new ArgumentException("One selected command per player is required");
            for (int i = 0; i < selectedCommands.Length; i++) SimulationStateCodec.ValidateCommand(selectedCommands[i]);
            if (selectedIdentities != null && selectedIdentities.Length != selectedCommands.Length) throw new ArgumentException("Input identity length mismatch");
            var resets = new bool[selectedCommands.Length]; simulation.ReplayDetectControlResets(previousDirections,previousNativePower,resets);
            pending = new Pending { ControlResets = resets, Tick = simulation.Tick, Commands = (PlayerCommand[])selectedCommands.Clone(),
                Humans = simulation.ReplayHumanMask(), Identities = selectedIdentities == null ? new SimulationInputIdentity[selectedCommands.Length] :
                    (SimulationInputIdentity[])selectedIdentities.Clone(), Before = hasher.Hash(simulation) };
            return pending;
        }
        public SimulationFrame Complete(Pending selection)
        {
            if (selection == null || !ReferenceEquals(selection, pending)) throw new InvalidOperationException("Unknown frame selection");
            pending = null;
            ValidateConfiguration();
            for (int i = 0; i < selection.Humans.Length; i++)
                if (simulation.IsHumanControlled(i) != selection.Humans[i]) throw new InvalidOperationException("Control ownership changed inside selected step");
            if (simulation.Tick != selection.Tick + 1) throw new InvalidOperationException("Authority did not advance exactly one fixed step");
            var frame = new SimulationFrame(epoch, baselineId, selection.Tick, selection.Commands, selection.Humans, selection.Identities,
                configuration, selection.Before, hasher.Hash(simulation), true, selection.ControlResets);
            simulation.ReplayCopyDirections(previousDirections,previousNativePower);
            return frame;
        }
        public SimulationFrame Step(PlayerCommand[] selectedCommands, SimulationInputIdentity[] identities = null)
        {
            var selection = Begin(selectedCommands, identities);
            try { simulation.Step(selection.Commands); return Complete(selection); }
            catch { pending = null; throw; }
        }
        private void ValidateConfiguration()
        {
            var config = simulation.Config;
            for (int i = 0; i < playerIds.Length; i++)
                if (config.PlayerIds[i] != playerIds[i]) throw new InvalidOperationException("Replay player IDs changed within an epoch");
            if (rosterPlayers == null) return;
            for (int i = 0; i < rosterPlayers.Length; i++)
            {
                var a = rosterPlayers[i]; var b = config.SceneRoster.Players[i];
                if (a.Id != b.Id || a.BallCount != b.BallCount || a.TeamId != b.TeamId || a.X != b.X || a.Y != b.Y || a.Score != b.Score)
                    throw new InvalidOperationException("Replay initial player roster changed within an epoch");
            }
            for (int i = 0; i < rosterBalls.Length; i++)
            {
                var a = rosterBalls[i]; var b = config.SceneRoster.Balls[i];
                if (a.Id != b.Id || a.UserId != b.UserId || a.X != b.X || a.Y != b.Y || a.Score != b.Score)
                    throw new InvalidOperationException("Replay initial ball roster changed within an epoch");
            }
        }
        public void Dispose() { hasher.Dispose(); }
    }
}
