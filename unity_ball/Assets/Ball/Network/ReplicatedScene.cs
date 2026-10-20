using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using Ball.Domain;
using Ball.Network.V1;
using Google.Protobuf;

namespace Ball.Network
{
    public readonly struct ActionBirthReceiptSummary
    {
        public readonly uint ReceiptSeq;
        public readonly uint SpawnVersion;
        public readonly ActionDisposition Disposition;
        public readonly ActionBirthKind Kind;
        public readonly int BirthCount;

        internal ActionBirthReceiptSummary(ActionBirthReceipt receipt)
        {
            ReceiptSeq = receipt.ReceiptSeq;
            SpawnVersion = receipt.SpawnVersion;
            Disposition = receipt.Disposition;
            Kind = receipt.Kind;
            BirthCount = receipt.Births.Count;
        }
    }

    public sealed class ReplicatedScene : IMatchReadModel, ISpawnProtectionReadModel
    {
        public MatchFeedbackState Feedback { get; } = new MatchFeedbackState();
        public float SpawnProtectionRemaining(int owner)
        { return Ready&&owner>=0&&owner<SpawnVersions.Length?Feedback.ProtectionRemaining(owner,SpawnVersions[owner],ServerTick):0; }
        public MatchConfig Config { get; private set; }
        public Body[] Bodies { get; private set; }
        public Pellet[] Pellets { get; private set; }
        public int[] FeedProducerSlots { get; private set; }
        public V2[] Viruses { get; private set; }
        public V2[] VirusPrevious { get; private set; }
        public V2[] VirusVelocity { get; private set; }
        public float[] VirusMass { get; private set; }
        public bool[] VirusActive { get; private set; }
        public int[] SpawnVersions { get; private set; }
        public int StaticFoodVersion { get; private set; }
        public int TeamCount { get { return Config.TeamCount; } }
        public float[] TeamMass { get; private set; }
        public V2[] TeamCenters { get; private set; }
        public float[] PlayerMass { get; private set; }
        public float[] RespawnSeconds { get; private set; }
        public string[] Names { get; private set; }
        public uint ServerTick { get; private set; }
        public uint StateId { get; private set; }
        public int ObservedSlot { get; private set; }
        public int ControlledSlot { get; private set; }
        public string RoomId { get; private set; }
        public uint RoomGeneration { get; private set; }
        public uint SessionGeneration { get; private set; }
        public uint SubscriptionGeneration { get; private set; }
        public uint BaselineId { get; private set; }
        public OwnedSimulationState OwnedState { get; private set; }
        public uint ProcessedOwnedControlSequence { get; private set; }
        public uint ProcessedOwnedSplitSequence { get; private set; }
        private ActionBirthState actionBirths;
        public bool ActionBirthsEnabled { get { return actionBirths != null; } }
        public bool AllowEnemyBodyIngestions { get; set; }
        public bool HasEnemyBodyIngestions { get; private set; }
        public uint EnemyBodyIngestions { get; private set; }
        public bool AllowPackedOwnedPhysics { get; set; }
        public bool AllowPhysicsPolicies { get; set; }
        public bool AllowNativeSteering { get; set; }
        public bool AllowVirusCapacityV1 { get; set; }
        public bool NativeSteeringEnabled { get; private set; }
        public bool PackedOwnedPhysicsEnabled { get; private set; }
        public bool AllowFriendLocations { get; set; }
        public bool AllowSpectatorCamera { get; set; }
        public bool FriendLocationsEnabled { get; private set; }
        public bool SpectatorCameraEnabled { get; private set; }
        private Dictionary<uint, PlayerLocation> friendLocations = new Dictionary<uint, PlayerLocation>();
        public bool TryGetFriendLocation(int owner, out V2 position)
        {
            position = default; PlayerLocation value;
            if (!Ready || !FriendLocationsEnabled || !friendLocations.TryGetValue((uint)owner, out value)) return false;
            position = new V2(value.X / (float)coordinateScale, value.Y / (float)coordinateScale); return true;
        }
        public bool TryGetCompassLocation(int owner, out V2 position)
        {
            return Config.Mode == GameMode.Teams ? TryGetTeamLocation(owner, out position) : TryGetFriendLocation(owner, out position);
        }
        public bool AllowTeamLocations { get; set; }
        public bool TeamLocationsEnabled { get; private set; }
        public bool TryGetTeamLocation(int owner, out V2 position)
        {
            position = default;
            PlayerView player;
            if (!Ready || !TeamLocationsEnabled || owner < 0 || !players.TryGetValue((uint)owner, out player) || player.TeamLocation == null) return false;
            position = new V2(player.TeamLocation.X / (float)coordinateScale, player.TeamLocation.Y / (float)coordinateScale);
            return true;
        }
        public ActionBirthState ActionBirths { get { return actionBirths == null ? null : actionBirths.Clone(); } }
        // Scalar observation must not clone a cumulative journal or expose the
        // private protobuf objects used by presentation and validation.
        public int ActionBirthReceiptCount { get { return actionBirths == null ? 0 : actionBirths.Receipts.Count; } }
        public bool TryGetActionBirthReceipt(int index, out ActionBirthReceiptSummary value)
        {
            if (actionBirths == null || (uint)index >= (uint)actionBirths.Receipts.Count)
            {
                value = default;
                return false;
            }
            value = new ActionBirthReceiptSummary(actionBirths.Receipts[index]);
            return true;
        }
        // Only validated copies enter this slot. Network presentation reads
        // the immutable snapshot; callers outside this assembly receive clones.
        internal ActionBirthState VerifiedActionBirths { get { return actionBirths; } }
        public ViewRect View { get; private set; }
        public uint ViewCoe { get; private set; }
        public float ViewScale { get { return ViewCoe==0?1f:ViewCoe*.01f; } }
        public bool Ready { get { return Config != null; } }
        // Count the complete committed roster, including dead/off-screen or
        // disconnected human seats. Bodies and AOI are not participant counts.
        public int HumanPlayerCount
        {
            get { int count=0;foreach(var player in players.Values)if(!player.Bot)count++;return count; }
        }
        public bool HeldFeed80Enabled {get;private set;}
        public float Remaining { get { return Ready ? Math.Max(0, Config.Duration - ServerTick * MatchConfig.Step) : 0; } }
        private Dictionary<ulong, Entity> entities = new Dictionary<ulong, Entity>();
        private Dictionary<uint, PlayerView> players = new Dictionary<uint, PlayerView>();
        private Dictionary<ulong, Entity> stagingEntities = new Dictionary<ulong, Entity>();
        private Dictionary<uint, PlayerView> stagingPlayers = new Dictionary<uint, PlayerView>();
        private const int MaxEntityRecords = 64 * 16 + 10000 + MatchSimulation.MaxNetworkDynamicFeedSlots + MatchSimulation.MaxNetworkVirusSlots;
        private readonly Stack<Entity> entityPool = new Stack<Entity>();
        private readonly Stack<PlayerView> playerPool = new Stack<PlayerView>();
        private readonly HashSet<ulong> changedEntities = new HashSet<ulong>();
        private readonly HashSet<uint> changedPlayers = new HashSet<uint>();
        private readonly List<Entity> sortedEntities = new List<Entity>();
        private readonly List<PlayerView> sortedPlayers = new List<PlayerView>();
        private readonly CanonicalState canonical = new CanonicalState();
        private byte[] canonicalBytes = new byte[4096];
        // Hashing runs once for every committed scene state. Reuse the
        // stateful implementation because Apply is main-thread confined.
        private readonly SHA256 canonicalHash = SHA256.Create();
        private uint coordinateScale, massScale;
        private ByteString stateHash;
        public bool AllowLatestState { get; set; }
        public long SkippedStates { get; private set; }
        private sealed class RetainedState
        {
            public uint Id;
            public Dictionary<ulong, Entity> Entities;
            public Dictionary<uint, PlayerView> Players;
        }
        private readonly Queue<RetainedState> history = new Queue<RetainedState>();
        private readonly Dictionary<uint, RetainedState> historyById = new Dictionary<uint, RetainedState>();
        private const int MaxRetainedStates = 64;
        private sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
        {
            public bool Equals(T left, T right) { return ReferenceEquals(left, right); }
            public int GetHashCode(T value) { return RuntimeHelpers.GetHashCode(value); }
        }
        private readonly Dictionary<Entity, int> retainedEntities = new Dictionary<Entity, int>(new ReferenceComparer<Entity>());
        private readonly Dictionary<PlayerView, int> retainedPlayers = new Dictionary<PlayerView, int>(new ReferenceComparer<PlayerView>());
        private bool[] virusKnown = new bool[MatchSimulation.LegacyVirusCapacity];
        private uint[] virusGenerations = new uint[MatchSimulation.LegacyVirusCapacity];
        public uint VirusLifeGeneration(int index) { return virusGenerations[index]; }
        private struct PresentationPoint { public V2 Position; public bool Active; }
        private PresentationPoint[] bodyPresentation, feedPresentation, virusPresentation;
        private bool presentationCaptured;
        private uint presentationState;

        public void BeginPresentationFrame(float alpha, NetworkPrediction prediction = null)
        {
            if (!Ready) return;
            alpha = Math.Max(0, Math.Min(1, alpha));
            if (bodyPresentation == null || bodyPresentation.Length != Bodies.Length)
                bodyPresentation = new PresentationPoint[Bodies.Length];
            int dynamicFeedCount = Math.Max(0, Pellets.Length - Config.FoodCount);
            if (feedPresentation == null || feedPresentation.Length != dynamicFeedCount) feedPresentation = new PresentationPoint[dynamicFeedCount];
            if (virusPresentation == null || virusPresentation.Length != Viruses.Length)
                virusPresentation = new PresentationPoint[Viruses.Length];
            for (int i = 0; i < Bodies.Length; i++)
                bodyPresentation[i] = new PresentationPoint { Active = Bodies[i].Active,
                    Position = NetworkPrediction.PresentationPosition(Bodies[i], alpha,
                        Bodies[i].Owner == ControlledSlot ? prediction : null) };
            for (int i = Config.FoodCount; i < Pellets.Length; i++)
                feedPresentation[i - Config.FoodCount] = new PresentationPoint { Active = Pellets[i].Active,
                    Position = Pellets[i].Previous + (Pellets[i].Position - Pellets[i].Previous) * alpha };
            for (int i = 0; i < Viruses.Length; i++)
                virusPresentation[i] = new PresentationPoint { Active = VirusActive[i],
                    Position = VirusPrevious[i] + (Viruses[i] - VirusPrevious[i]) * alpha };
            presentationState = StateId; presentationCaptured = true;
        }

        public void EndPresentationFrame()
        {
            if (!presentationCaptured) return;
            presentationCaptured = false;
            if (presentationState == StateId) return;
            // Canonical records stay authoritative. Only presentation history
            // starts at the old displayed point after a batch of commits.
            for (int i = 0; i < Bodies.Length; i++)
                if (Bodies[i].Active && bodyPresentation[i].Active) Bodies[i].Previous = bodyPresentation[i].Position;
            for (int i = Config.FoodCount; i < Pellets.Length; i++)
                if (Pellets[i].Active && feedPresentation[i - Config.FoodCount].Active)
                    Pellets[i].Previous = feedPresentation[i - Config.FoodCount].Position;
            for (int i = 0; i < Viruses.Length; i++)
                if (VirusActive[i] && virusPresentation[i].Active) VirusPrevious[i] = virusPresentation[i].Position;
        }

        public int Team(int owner) { return Config.TeamId(owner); }
        public int TeamRank(int owner)
        {
            int team = Team(owner), rank = 1;
            foreach (float mass in TeamMass) if (mass > TeamMass[team]) rank++;
            return rank;
        }
        public float RespawnRemaining(int owner) { return RespawnSeconds[owner]; }

        public Envelope Apply(Envelope message)
        {
            return Apply(message, true);
        }

        // The network pump can defer ACK materialization until it has
        // consumed a scene burst. Direct callers keep the original behavior.
        public Envelope Apply(Envelope message, bool createAcknowledgment)
        {
            if (message.ProtocolVersion != 1 || string.IsNullOrEmpty(message.RoomId) || message.RoomGeneration == 0 ||
                message.SessionGeneration == 0 || message.SubscriptionGeneration == 0 || message.BaselineId == 0)
                throw new InvalidOperationException("Invalid scene identity");
            if (Ready && (message.RoomId != RoomId || message.RoomGeneration != RoomGeneration || message.SessionGeneration != SessionGeneration))
                throw new InvalidOperationException("Scene session changed without replacing the read model");
            if (Ready && (message.SubscriptionGeneration < SubscriptionGeneration ||
                (message.SubscriptionGeneration == SubscriptionGeneration && message.BaselineId < BaselineId))) return null;

            Dictionary<ulong, Entity> candidateEntities;
            Dictionary<uint, PlayerView> candidatePlayers;
            MatchConfig candidateConfig = Config;
            uint candidateState, candidateCoordinates = coordinateScale, candidateMass = massScale;
            int candidateObserved = ObservedSlot, candidateControlled = ControlledSlot;
            ViewRect candidateView;
            ByteString candidateHash;
            OwnedPredictionState candidateOwned;
            bool baseline = message.PayloadCase == Envelope.PayloadOneofCase.Baseline;
            if (baseline && (message.Baseline.VirusCapacityPolicy > 1 ||
                message.Baseline.VirusCapacityPolicy == 1 && !AllowVirusCapacityV1))
                throw new InvalidOperationException("Unsupported or unnegotiated virus capacity policy");
            if (Ready && baseline && (uint)Config.VirusCapacity != message.Baseline.VirusCapacityPolicy)
                throw new InvalidOperationException("Virus capacity policy changed inside a session");
            if (baseline && (message.Baseline.InteractionSchedule > 1 || message.Baseline.DecayPolicy > 1))
                throw new InvalidOperationException("Unsupported physics policies");
            if (Ready && baseline && ((uint)Config.Interactions != message.Baseline.InteractionSchedule ||
                (uint)Config.Decay != message.Baseline.DecayPolicy))
                throw new InvalidOperationException("Physics policies changed inside a session");
            if (baseline && message.Baseline.OwnedPrediction != null && !AllowPhysicsPolicies &&
                (message.Baseline.InteractionSchedule != 0 || message.Baseline.DecayPolicy != 0))
                throw new InvalidOperationException("Unnegotiated physics policies");
            bool candidatePacking = baseline ? message.Baseline.PackedOwnedPhysics : PackedOwnedPhysicsEnabled;
            bool candidateNative = baseline ? message.Baseline.NativeSteering : NativeSteeringEnabled;
            if(candidateNative&&(!AllowNativeSteering||baseline&&!message.Baseline.IndependentControls))
                throw new InvalidOperationException("Unnegotiated native steering");
            if(Ready&&candidateNative!=NativeSteeringEnabled)
                throw new InvalidOperationException("Native steering capability changed inside a session");
            bool candidateTeamLocations = baseline ? message.Baseline.TeamLocations : TeamLocationsEnabled;
            bool candidateFriends = baseline ? message.Baseline.FriendLocations : FriendLocationsEnabled;
            bool candidateSpectatorCamera = baseline ? message.Baseline.SpectatorCamera : SpectatorCameraEnabled;
            if (candidateFriends && !AllowFriendLocations || candidateSpectatorCamera && !AllowSpectatorCamera)
                throw new InvalidOperationException("Unnegotiated compass/camera capability");
            if (Ready && (candidateFriends != FriendLocationsEnabled || candidateSpectatorCamera != SpectatorCameraEnabled))
                throw new InvalidOperationException("Compass/camera capability changed inside a session");
            if (candidateTeamLocations && !AllowTeamLocations) throw new InvalidOperationException("Unnegotiated team locations");
            if (Ready && baseline && message.SubscriptionGeneration == SubscriptionGeneration && message.BaselineId == BaselineId &&
                message.Baseline.StateId <= StateId)
            {
                if (message.Baseline.StateId == StateId && message.Baseline.StateSha256.Equals(stateHash))
                    return createAcknowledgment ? Acknowledge(message, StateId, stateHash) : null;
                throw new InvalidOperationException("Stale baseline state");
            }
            if (baseline)
            {
                var source = message.Baseline;
                if(source.HeldFeed80&&!source.IndependentControls)throw new InvalidOperationException("Invalid held feed capability");
                if (source.StateId == 0 || source.PlayersCount < 1 || source.PlayersCount > 64 || source.StepMillis != 40 ||
                    source.CoordinateScale != 1024 || source.MassScale != 1024 || source.WorldSize != 250 * 1024 ||
                    source.DurationTicks == 0 || source.DurationTicks > 100000 || source.FoodCapacity > 10000 ||
                    source.Mode != "teams" && source.Mode != "free" ||
                    source.SimulationVersion != MatchSimulation.SimulationVersion && source.SimulationVersion != MatchSimulation.FeedStopSimulationVersion ||
                    source.ObservedSlot >= source.PlayersCount || source.ControlledSlot < -1 || source.ControlledSlot >= source.PlayersCount)
                    throw new InvalidOperationException("Unsupported baseline configuration");
                candidateConfig = new MatchConfig(source.Mode == "teams" ? GameMode.Teams : GameMode.Free,
                    players: (int)source.PlayersCount, foodCount: (int)source.FoodCapacity, duration: source.DurationTicks * MatchConfig.Step,
                    allowLegacyTeamCapacity: source.Mode=="teams" && source.PlayersCount>TeamRules.TeamCount*TeamRules.MaxMembersPerTeam,
                    feedStopsAtBoundary:source.SimulationVersion==MatchSimulation.FeedStopSimulationVersion,
                    interactions: (InteractionSchedule)source.InteractionSchedule,
                    decay: (DecayPolicy)source.DecayPolicy,
                    virusCapacity: (VirusCapacityPolicy)source.VirusCapacityPolicy);
                candidateEntities = stagingEntities; candidatePlayers = stagingPlayers;
                ResetStaging();
                foreach (var entity in source.Entities)
                    if (candidateEntities.ContainsKey(entity.EntityId)) throw new InvalidOperationException("Duplicate baseline entity");
                    else { Validate(entity, candidateConfig); candidateEntities.Add(entity.EntityId, Copy(entity)); }
                foreach (var player in source.Players)
                    if (candidatePlayers.ContainsKey(player.Slot)) throw new InvalidOperationException("Duplicate baseline player");
                    else { Validate(player, candidateConfig); candidatePlayers.Add(player.Slot, Copy(player)); }
                candidateState = source.StateId; candidateCoordinates = source.CoordinateScale; candidateMass = source.MassScale;
                candidateObserved = (int)source.ObservedSlot; candidateControlled = source.ControlledSlot;
                candidateView = source.View; candidateHash = source.StateSha256;
                candidateOwned = source.OwnedPrediction;
                if (candidatePacking && (!AllowPackedOwnedPhysics || !source.IndependentControls ||
                    candidateOwned == null || candidateControlled < 0 || candidateObserved != candidateControlled))
                    throw new InvalidOperationException("Unnegotiated owned packing");
            }
            else
            {
                if (message.PayloadCase != Envelope.PayloadOneofCase.Delta || !Ready || message.SubscriptionGeneration != SubscriptionGeneration ||
                    message.BaselineId != BaselineId) throw new InvalidOperationException("Delta without matching baseline");
                var source = message.Delta;
                if (AllowLatestState && source.StateId < StateId) return null;
                if (source.StateId == StateId)
                {
                    if (!source.StateSha256.Equals(stateHash)) throw new InvalidOperationException("Duplicate state hash mismatch");
                    return createAcknowledgment ? Acknowledge(message, StateId, stateHash) : null;
                }
                Dictionary<ulong, Entity> baseEntities = entities;
                Dictionary<uint, PlayerView> basePlayers = players;
                if (AllowLatestState && source.BaseStateId != StateId)
                {
                    if (!historyById.TryGetValue(source.BaseStateId, out var retained))
                        throw new InvalidOperationException("Delta base gap");
                    baseEntities = retained.Entities; basePlayers = retained.Players;
                }
                if ((!AllowLatestState && source.BaseStateId != StateId) || source.StateId <= StateId ||
                    source.BaseStateId == 0 || source.BaseStateId >= source.StateId || message.ServerTick < ServerTick)
                    throw new InvalidOperationException("Delta base gap");
                candidateEntities = stagingEntities; candidatePlayers = stagingPlayers;
                ResetStaging();
                foreach (var pair in baseEntities) candidateEntities.Add(pair.Key, pair.Value);
                foreach (var pair in basePlayers) candidatePlayers.Add(pair.Key, pair.Value);
                changedEntities.Clear(); changedPlayers.Clear();
                foreach (var removal in source.Removals)
                {
                    Entity existing;
                    if (!changedEntities.Add(removal.EntityId) || !candidateEntities.TryGetValue(removal.EntityId, out existing) ||
                        existing.LifeGeneration != removal.LifeGeneration) throw new InvalidOperationException("Invalid entity removal");
                    candidateEntities.Remove(removal.EntityId);
                }
                foreach (var entity in source.Upserts)
                {
                    if (!changedEntities.Add(entity.EntityId)) throw new InvalidOperationException("Duplicate entity change");
                    Validate(entity, candidateConfig);
                    candidateEntities[entity.EntityId] = Copy(entity);
                }
                foreach (var motion in source.Motions)
                {
                    Entity basis;
                    if (!changedEntities.Add(motion.EntityId) || !baseEntities.TryGetValue(motion.EntityId, out basis) ||
                        basis.LifeGeneration != motion.LifeGeneration)
                        throw new InvalidOperationException("Invalid entity motion base");
                    var record = Copy(basis);
                    candidateEntities[motion.EntityId] = record;
                    EntityMotionCodec.Apply(basis, motion, record);
                    Validate(record, candidateConfig);
                }
                foreach (var player in source.Players)
                {
                    if (!changedPlayers.Add(player.Slot)) throw new InvalidOperationException("Duplicate player change");
                    Validate(player, candidateConfig);
                    candidatePlayers[player.Slot] = Copy(player);
                }
                candidateState = source.StateId; candidateView = source.View; candidateHash = source.StateSha256;
                candidateOwned = source.OwnedPrediction;
            }
            if (candidateView == null || candidateView.MinX < 0 || candidateView.MinY < 0 ||
                candidateView.MaxX > 250 * 1024 || candidateView.MaxY > 250 * 1024 || candidateView.MinX > candidateView.MaxX ||
                candidateView.MinY > candidateView.MaxY || candidatePlayers.Count != candidateConfig.Players)
                throw new InvalidOperationException("Invalid view or player roster");
            // New records validate before copying; retained private records
            // already validated against the unchanged delta configuration.
            var privateView = new ViewRect { MinX = candidateView.MinX, MinY = candidateView.MinY,
                MaxX = candidateView.MaxX, MaxY = candidateView.MaxY };
            if (privateView.CalculateSize() != candidateView.CalculateSize()) throw new InvalidOperationException("Unknown canonical view fields");
            candidateView = privateView;
            foreach (var player in candidatePlayers.Values)
                if (player.TeamLocation != null && (!candidateTeamLocations || candidateConfig.Mode != GameMode.Teams ||
                    player.TeamId <= 0 || player.TeamId != candidateConfig.ExternalTeamId(candidateObserved) || player.RespawnTicks != 0 ||
                    player.TeamLocation.X < 0 || player.TeamLocation.X > 250 * 1024 || player.TeamLocation.Y < 0 || player.TeamLocation.Y > 250 * 1024))
                    throw new InvalidOperationException("Invalid or private team location");
            OwnedSimulationState decodedOwned = null;
            if (candidateOwned != null)
            {
                bool packed = !candidateOwned.PackedPhysics.IsEmpty;
                if ((baseline && !message.Baseline.IndependentControls) || candidateControlled < 0 || candidateObserved != candidateControlled ||
                    (packed ? !candidatePacking || !candidateOwned.Physics.IsEmpty : candidateOwned.Physics.IsEmpty) ||
                    candidateOwned.Physics.Length > OwnedSimulationStateCodec.MaxEncodedBytes)
                    throw new InvalidOperationException("Invalid owned physics identity");
                // Copy only known fields, just as for canonical entities.
                var known = new OwnedPredictionState { Physics = candidateOwned.Physics, PackedPhysics = candidateOwned.PackedPhysics,
                    ProcessedControlSeq = candidateOwned.ProcessedControlSeq, ProcessedSplitSeq = candidateOwned.ProcessedSplitSeq,
                    ActionBirths = ActionBirthCodec.ValidateCopy(candidateOwned.ActionBirths, candidateControlled, candidateConfig.FoodCount,
                        message.ServerTick, candidatePlayers[(uint)candidateControlled].SpawnVersion, actionBirths) };
                if (candidateOwned.HasEnemyBodyIngestions)
                {
                    if (!AllowEnemyBodyIngestions || candidateOwned.EnemyBodyIngestions > int.MaxValue)
                        throw new InvalidOperationException("Unnegotiated or invalid enemy ingestion counter");
                    known.EnemyBodyIngestions = candidateOwned.EnemyBodyIngestions;
                    if (Ready && HasEnemyBodyIngestions && known.EnemyBodyIngestions < EnemyBodyIngestions)
                        throw new InvalidOperationException("Enemy ingestion counter moved backwards");
                }
                if (known.CalculateSize() != candidateOwned.CalculateSize())
                    throw new InvalidOperationException("Unknown owned physics fields");
                // Expand only a bounded private candidate. Hashing and physics
                // validation retain the original raw image byte for byte.
                byte[] physicsBytes = packed ? OwnedPhysicsPacking.Unpack(known.PackedPhysics) : known.Physics.ToByteArray();
                if (packed)
                {
                    known.Physics = ByteString.CopyFrom(physicsBytes);
                    known.PackedPhysics = ByteString.Empty;
                }
                candidateOwned = known;
                decodedOwned = OwnedSimulationStateCodec.Decode(physicsBytes);
                if(decodedOwned.NativePowerRaw>=0&&!candidateNative)
                    throw new InvalidOperationException("Unnegotiated native owned physics");
                if (decodedOwned.FeedStopsAtBoundary!=candidateConfig.FeedStopsAtBoundary ||
                    decodedOwned.Interactions != candidateConfig.Interactions ||
                    decodedOwned.Decay != candidateConfig.Decay ||
                    decodedOwned.Tick != message.ServerTick || decodedOwned.AuthoritativeTick != message.ServerTick ||
                    decodedOwned.Owner != candidateControlled || decodedOwned.PlayerCount != candidateConfig.Players ||
                    decodedOwned.Mode != candidateConfig.Mode || decodedOwned.PredictedFeedCount != 0 ||
                    decodedOwned.SpawnVersion != candidatePlayers[(uint)candidateControlled].SpawnVersion ||
                    Math.Abs(decodedOwned.Duration - candidateConfig.Duration) > .001f)
                    throw new InvalidOperationException("Owned physics and scene disagree");
                for (int slot = 0; slot < 16; slot++)
                {
                    var body = decodedOwned.GetBody(slot);
                    ulong id = (1ul << 32) | (uint)(candidateControlled * 16 + slot + 1);
                    bool visible = candidateEntities.TryGetValue(id, out var entity);
                    if (visible != body.Active || (visible && (entity.LifeGeneration != body.Generation ||
                        entity.X != QuantizeOwned(body.Position.X) || entity.Y != QuantizeOwned(body.Position.Y) ||
                        entity.VelocityX != QuantizeOwned(body.Velocity.X) || entity.VelocityY != QuantizeOwned(body.Velocity.Y) ||
                        entity.Mass != QuantizeOwned(body.Mass))))
                        throw new InvalidOperationException("Owned body and canonical entity disagree");
                }
                if (Ready && (candidateOwned.ProcessedControlSeq < ProcessedOwnedControlSequence ||
                    candidateOwned.ProcessedSplitSeq < ProcessedOwnedSplitSequence))
                    throw new InvalidOperationException("Owned input confirmation moved backwards");
            }
            if (Ready && (candidateOwned != null) != (OwnedState != null))
                throw new InvalidOperationException("Owned capability changed inside a session");
            if (Ready && (candidateOwned != null && candidateOwned.HasEnemyBodyIngestions) != HasEnemyBodyIngestions)
                throw new InvalidOperationException("Enemy ingestion capability changed inside a session");
            if (Ready && candidatePacking != PackedOwnedPhysicsEnabled)
                throw new InvalidOperationException("Owned packing capability changed inside a session");
            if (Ready && candidateTeamLocations != TeamLocationsEnabled)
                throw new InvalidOperationException("Team location capability changed inside a session");
            if (Ready && (candidateOwned != null && candidateOwned.ActionBirths != null) != ActionBirthsEnabled)
                throw new InvalidOperationException("Action birth capability changed inside a session");
            var incomingFriends = baseline ? message.Baseline.Friends : message.Delta.Friends;
            if (incomingFriends.Count > 63 || incomingFriends.Count != 0 &&
                (!candidateFriends || candidateConfig.Mode != GameMode.Free || candidateControlled < 0))
                throw new InvalidOperationException("Invalid friend location scope");
            var candidateFriendsBySlot = new Dictionary<uint, PlayerLocation>(incomingFriends.Count);
            foreach (var value in incomingFriends)
            {
                PlayerView player;
                if (value.Slot >= candidateConfig.Players || value.Slot == candidateControlled ||
                    !candidatePlayers.TryGetValue(value.Slot, out player) || player.Bot || player.RespawnTicks != 0 ||
                    player.SpawnVersion != value.SpawnVersion || value.X < 0 || value.X > 250 * 1024 ||
                    value.Y < 0 || value.Y > 250 * 1024 || candidateFriendsBySlot.ContainsKey(value.Slot))
                    throw new InvalidOperationException("Invalid friend location");
                var copy = new PlayerLocation { Slot = value.Slot, X = value.X, Y = value.Y, SpawnVersion = value.SpawnVersion };
                if (copy.CalculateSize() != value.CalculateSize()) throw new InvalidOperationException("Unknown friend location fields");
                candidateFriendsBySlot.Add(copy.Slot, copy);
            }
            ByteString actual = Hash(message.ServerTick, (uint)candidateObserved, candidateView, candidateEntities, candidatePlayers, candidateOwned);
            if (!actual.Equals(candidateHash)) throw new InvalidOperationException("Scene hash mismatch");

            // Nothing mutates the committed read model until the complete candidate validates.
            if (baseline){Allocate(candidateConfig);HeldFeed80Enabled=message.Baseline.HeldFeed80;}
            if (AllowLatestState && !baseline && candidateState > StateId + 1) SkippedStates += candidateState - StateId - 1;
            Config = candidateConfig; coordinateScale = candidateCoordinates; massScale = candidateMass;
            // Publish camera metadata only after the complete state validates.
            ViewCoe = baseline ? message.Baseline.ViewCoe : message.Delta.ViewCoe;
            stagingEntities = entities; stagingPlayers = players;
            entities = candidateEntities; players = candidatePlayers; StateId = candidateState; ServerTick = message.ServerTick;
            stateHash = actual;
            OwnedState = decodedOwned;
            ProcessedOwnedControlSequence = candidateOwned == null ? 0 : candidateOwned.ProcessedControlSeq;
            ProcessedOwnedSplitSequence = candidateOwned == null ? 0 : candidateOwned.ProcessedSplitSeq;
            actionBirths = candidateOwned == null ? null : candidateOwned.ActionBirths;
            HasEnemyBodyIngestions = candidateOwned != null && candidateOwned.HasEnemyBodyIngestions;
            EnemyBodyIngestions = HasEnemyBodyIngestions ? candidateOwned.EnemyBodyIngestions : 0;
            PackedOwnedPhysicsEnabled = candidatePacking;
            NativeSteeringEnabled = candidateNative;
            TeamLocationsEnabled = candidateTeamLocations;
            FriendLocationsEnabled = candidateFriends; SpectatorCameraEnabled = candidateSpectatorCamera;
            friendLocations = candidateFriendsBySlot;
            ControlledSlot = candidateControlled; ObservedSlot = candidateObserved; View = candidateView;
            RoomId = message.RoomId; RoomGeneration = message.RoomGeneration; SessionGeneration = message.SessionGeneration;
            SubscriptionGeneration = message.SubscriptionGeneration; BaselineId = message.BaselineId;
            if (AllowLatestState)
            {
                if (baseline)
                {
                    while (history.Count != 0)
                    {
                        var old = history.Dequeue();
                        historyById.Remove(old.Id);
                        Release(old);
                    }
                }
                RetainedState retained;
                if (history.Count >= MaxRetainedStates)
                {
                    retained = history.Dequeue();
                    historyById.Remove(retained.Id);
                    Release(retained);
                }
                else retained = new RetainedState { Entities = new Dictionary<ulong, Entity>(entities.Count),
                    Players = new Dictionary<uint, PlayerView>(players.Count) };
                retained.Id = StateId;
                foreach (var pair in entities)
                {
                    retained.Entities.Add(pair.Key, pair.Value);
                    retainedEntities.TryGetValue(pair.Value, out var count); retainedEntities[pair.Value] = count + 1;
                }
                foreach (var pair in players)
                {
                    retained.Players.Add(pair.Key, pair.Value);
                    retainedPlayers.TryGetValue(pair.Value, out var count); retainedPlayers[pair.Value] = count + 1;
                }
                history.Enqueue(retained); historyById.Add(retained.Id, retained);
            }
            Project(baseline, stagingEntities);
            return createAcknowledgment ? Acknowledge(message, StateId, actual) : null;
        }

        public bool IsCurrentState(Envelope message)
        {
            if (!Ready || message == null || message.RoomId != RoomId ||
                message.RoomGeneration != RoomGeneration ||
                message.SessionGeneration != SessionGeneration ||
                message.SubscriptionGeneration != SubscriptionGeneration ||
                message.BaselineId != BaselineId)
                return false;
            if (message.PayloadCase == Envelope.PayloadOneofCase.Baseline)
                return message.Baseline.StateId == StateId;
            if (message.PayloadCase == Envelope.PayloadOneofCase.Delta)
                return message.Delta.StateId == StateId;
            return false;
        }

        public Envelope CreateAcknowledgment(Envelope message)
        {
            return IsCurrentState(message) ? Acknowledge(message, StateId, stateHash) : null;
        }

        private static int CompareEntities(Entity a, Entity b) { return a.EntityId.CompareTo(b.EntityId); }
        private static int ComparePlayers(PlayerView a, PlayerView b) { return a.Slot.CompareTo(b.Slot); }
        private static int QuantizeOwned(float value) { return checked((int)Math.Round(value * 1024, MidpointRounding.AwayFromZero)); }

        private void Release(RetainedState retained)
        {
            foreach (var pair in retained.Entities)
            {
                int count = retainedEntities[pair.Value] - 1;
                if (count != 0) retainedEntities[pair.Value] = count;
                else
                {
                    retainedEntities.Remove(pair.Value);
                    Entity live, staged;
                    if ((!entities.TryGetValue(pair.Key, out live) || !ReferenceEquals(live, pair.Value)) &&
                        (!stagingEntities.TryGetValue(pair.Key, out staged) || !ReferenceEquals(staged, pair.Value)) && entityPool.Count < MaxEntityRecords)
                        entityPool.Push(pair.Value);
                }
            }
            foreach (var pair in retained.Players)
            {
                int count = retainedPlayers[pair.Value] - 1;
                if (count != 0) retainedPlayers[pair.Value] = count;
                else
                {
                    retainedPlayers.Remove(pair.Value);
                    PlayerView live, staged;
                    if ((!players.TryGetValue(pair.Key, out live) || !ReferenceEquals(live, pair.Value)) &&
                        (!stagingPlayers.TryGetValue(pair.Key, out staged) || !ReferenceEquals(staged, pair.Value)) && playerPool.Count < 64)
                    { pair.Value.Nickname = string.Empty; playerPool.Push(pair.Value); }
                }
            }
            retained.Entities.Clear(); retained.Players.Clear();
        }

        private void ResetStaging()
        {
            // Unchanged records are shared by both dictionaries. Only retired
            // versions (including a rejected candidate) may return to the pool.
            foreach (var pair in stagingEntities)
            {
                Entity current;
                if ((!entities.TryGetValue(pair.Key, out current) || !ReferenceEquals(current, pair.Value)) &&
                    !retainedEntities.ContainsKey(pair.Value) && entityPool.Count < MaxEntityRecords)
                    entityPool.Push(pair.Value);
            }
            foreach (var pair in stagingPlayers)
            {
                PlayerView current;
                if ((!players.TryGetValue(pair.Key, out current) || !ReferenceEquals(current, pair.Value)) &&
                    !retainedPlayers.ContainsKey(pair.Value) && playerPool.Count < 64)
                {
                    pair.Value.Nickname = string.Empty;
                    playerPool.Push(pair.Value);
                }
            }
            stagingEntities.Clear(); stagingPlayers.Clear();
        }

        private Entity Copy(Entity source)
        {
            var record = entityPool.Count == 0 ? new Entity() : entityPool.Pop();
            record.EntityId = source.EntityId; record.LifeGeneration = source.LifeGeneration;
            record.Kind = source.Kind; record.OwnerSlot = source.OwnerSlot;
            record.X = source.X; record.Y = source.Y; record.VelocityX = source.VelocityX; record.VelocityY = source.VelocityY;
            record.Mass = source.Mass; record.Color = source.Color; record.MergeTick = source.MergeTick;
            // Protocol v1 hashes only known canonical fields. Do not silently
            // discard unknown protobuf fields while copying into a pooled record.
            if (record.CalculateSize() != source.CalculateSize())
            {
                if (entityPool.Count < MaxEntityRecords) entityPool.Push(record);
                throw new InvalidOperationException("Unknown canonical entity fields");
            }
            return record;
        }

        private PlayerView Copy(PlayerView source)
        {
            var record = playerPool.Count == 0 ? new PlayerView() : playerPool.Pop();
            record.Slot = source.Slot; record.Nickname = source.Nickname; record.TeamId = source.TeamId;
            record.Mass = source.Mass; record.SpawnVersion = source.SpawnVersion; record.RespawnTicks = source.RespawnTicks; record.Bot = source.Bot;
            if (source.TeamLocation == null) record.TeamLocation = null;
            else
            {
                var location = record.TeamLocation ?? new TeamLocation();
                location.X = source.TeamLocation.X; location.Y = source.TeamLocation.Y;
                if (location.CalculateSize() != source.TeamLocation.CalculateSize())
                    throw new InvalidOperationException("Unknown canonical team location fields");
                record.TeamLocation = location;
            }
            if (record.CalculateSize() != source.CalculateSize())
            {
                record.Nickname = string.Empty;
                if (playerPool.Count < 64) playerPool.Push(record);
                throw new InvalidOperationException("Unknown canonical player fields");
            }
            return record;
        }

        private static void Validate(PlayerView player, MatchConfig config)
        {
            if (player.Slot >= config.Players || player.TeamId != config.ExternalTeamId((int)player.Slot) ||
                player.Nickname.Length > 32 || player.RespawnTicks > 1000) throw new InvalidOperationException("Invalid player record");
        }

        private ByteString Hash(uint tick, uint observed, ViewRect view,
            Dictionary<ulong, Entity> candidateEntities, Dictionary<uint, PlayerView> candidatePlayers, OwnedPredictionState owned)
        {
            sortedEntities.Clear(); sortedPlayers.Clear();
            foreach (var entity in candidateEntities.Values) sortedEntities.Add(entity);
            foreach (var player in candidatePlayers.Values) sortedPlayers.Add(player);
            sortedEntities.Sort(CompareEntities); sortedPlayers.Sort(ComparePlayers);
            canonical.ServerTick = tick; canonical.ObservedSlot = observed; canonical.View = view;
            canonical.OwnedPrediction = owned;
            canonical.Entities.Clear(); canonical.Players.Clear();
            canonical.Entities.Add(sortedEntities); canonical.Players.Add(sortedPlayers);
            int size = canonical.CalculateSize();
            if (canonicalBytes.Length < size) Array.Resize(ref canonicalBytes, Math.Max(size, canonicalBytes.Length * 2));
            using (var output = new CodedOutputStream(canonicalBytes)) canonical.WriteTo(output);
            return ByteString.CopyFrom(canonicalHash.ComputeHash(canonicalBytes, 0, size));
        }

        private static void Validate(Entity entity, MatchConfig config)
        {
            uint type = (uint)(entity.EntityId >> 32), slot = (uint)entity.EntityId;
            uint capacity = entity.Kind == EntityKind.Body ? (uint)(config.Players * 16) :
                entity.Kind == EntityKind.Virus ? (uint)VirusCapacityRules.GetCapacityLimit(config.VirusCapacity) :
                checked((uint)(config.FoodCount + MatchSimulation.MaxNetworkDynamicFeedSlots));
            uint expectedType = entity.Kind == EntityKind.Body ? 1u : entity.Kind == EntityKind.Virus ? 3u : 2u;
            if (entity.Kind < EntityKind.Body || entity.Kind > EntityKind.Virus || type != expectedType || slot < 1 || slot > capacity ||
                entity.LifeGeneration < 1 || entity.LifeGeneration > int.MaxValue || entity.Mass < 1 || entity.Mass > 30000 * 1024u ||
                entity.X < 0 || entity.Y < 0 || entity.X > 250 * 1024 || entity.Y > 250 * 1024 || entity.Color > 5 ||
                (entity.Kind == EntityKind.Body && (entity.OwnerSlot >= config.Players || entity.OwnerSlot != (slot - 1) / 16)) ||
                (entity.Kind == EntityKind.Food && slot > config.FoodCount) ||
                (entity.Kind == EntityKind.Feed && (slot <= config.FoodCount || entity.OwnerSlot>config.Players))) throw new InvalidOperationException("Invalid entity record");
        }

        private static Envelope Acknowledge(Envelope message, uint stateId, ByteString hash)
        {
            return new Envelope { ProtocolVersion = 1, RoomId = message.RoomId, RoomGeneration = message.RoomGeneration,
                SessionGeneration = message.SessionGeneration, SubscriptionGeneration = message.SubscriptionGeneration, BaselineId = message.BaselineId,
                Committed = new StateCommitted { StateId = stateId, StateSha256 = hash } };
        }

        private void Allocate(MatchConfig config)
        {
            presentationCaptured = false;
            Bodies = new Body[config.Players * 16]; Pellets = new Pellet[config.FoodCount + MatchSimulation.InitialDynamicFeedCapacity];
            FeedProducerSlots=new int[MatchSimulation.InitialDynamicFeedCapacity];for(int i=0;i<FeedProducerSlots.Length;i++)FeedProducerSlots[i]=-1;
            int capacity = MatchSimulation.LegacyVirusCapacity;
            Viruses = new V2[capacity]; VirusPrevious = new V2[capacity]; VirusVelocity = new V2[capacity];
            VirusMass = new float[capacity]; VirusActive = new bool[capacity];
            virusKnown = new bool[capacity]; virusGenerations = new uint[capacity]; virusPresentation = null;
            SpawnVersions = new int[config.Players]; PlayerMass = new float[config.Players]; Names = new string[config.Players];
            RespawnSeconds = new float[config.Players]; TeamMass = new float[config.TeamCount]; TeamCenters = new V2[config.TeamCount];
            StaticFoodVersion++;
        }

        private void EnsureVirusCapacity(int requested)
        {
            if (requested <= Viruses.Length) return;
            int limit = VirusCapacityRules.GetCapacityLimit(Config.VirusCapacity);
            if (requested > limit) throw new InvalidOperationException("Virus capacity exceeded");
            int capacity = Math.Min(limit, checked((requested + MatchSimulation.VirusCapacityBlockSize - 1) /
                MatchSimulation.VirusCapacityBlockSize * MatchSimulation.VirusCapacityBlockSize));
            // Publish the synchronized arrays only after every allocation succeeds.
            var positions = Viruses; var previous = VirusPrevious; var velocity = VirusVelocity;
            var mass = VirusMass; var active = VirusActive; var known = virusKnown; var generations = virusGenerations;
            var presentation = virusPresentation;
            Array.Resize(ref positions, capacity); Array.Resize(ref previous, capacity); Array.Resize(ref velocity, capacity);
            Array.Resize(ref mass, capacity); Array.Resize(ref active, capacity); Array.Resize(ref known, capacity);
            Array.Resize(ref generations, capacity);
            if (presentation != null) Array.Resize(ref presentation, capacity);
            Viruses = positions; VirusPrevious = previous; VirusVelocity = velocity; VirusMass = mass; VirusActive = active;
            virusKnown = known; virusGenerations = generations; virusPresentation = presentation;
        }

        private void EnsurePelletCapacity(int slot)
        {
            if (slot < Pellets.Length) return;
            int requested = checked(slot - Config.FoodCount + 1);
            int capacity = Math.Max(MatchSimulation.InitialDynamicFeedCapacity, Pellets.Length - Config.FoodCount);
            while (capacity < requested)
            {
                int next = capacity < 1024 ? capacity * 2 : capacity + Math.Max(128, capacity / 2);
                if (next <= capacity || next > MatchSimulation.MaxNetworkDynamicFeedSlots)
                { capacity = MatchSimulation.MaxNetworkDynamicFeedSlots; break; }
                capacity = next;
            }
            if (requested > capacity) throw new InvalidOperationException("Dynamic feed capacity exceeded");
            var pellets = Pellets;
            Array.Resize(ref pellets, Config.FoodCount + capacity);
            Pellets = pellets;
            int old = FeedProducerSlots.Length;
            var producers = FeedProducerSlots;
            Array.Resize(ref producers, capacity);
            FeedProducerSlots = producers;
            for (int i = old; i < capacity; i++) FeedProducerSlots[i] = -1;
            if (presentationCaptured && (feedPresentation == null || feedPresentation.Length != capacity))
                Array.Resize(ref feedPresentation, capacity);
        }

        private void Project(bool baseline, Dictionary<ulong, Entity> previousEntities)
        {
            for (int i = 0; i < Bodies.Length; i++) { Bodies[i].Active = false; Bodies[i].Previous = Bodies[i].Position; }
            bool foodChanged = baseline;
            for (int i = 0; i < Config.FoodCount; i++)
                if (Pellets[i].Active && !entities.ContainsKey((2ul << 32) | (uint)(i + 1))) foodChanged = true;
            for (int i = 0; i < Pellets.Length; i++) { Pellets[i].Active = false; Pellets[i].Previous = Pellets[i].Position; }
            for (int i = 0; i < Viruses.Length; i++) { VirusActive[i] = false; VirusPrevious[i] = Viruses[i]; }
            Array.Clear(TeamMass, 0, TeamMass.Length); Array.Clear(TeamCenters, 0, TeamCenters.Length);
            foreach (var entity in entities.Values)
            {
                int slot = (int)(uint)entity.EntityId - 1;
                if (entity.Kind == EntityKind.Food || entity.Kind == EntityKind.Feed) EnsurePelletCapacity(slot);
                if (entity.Kind == EntityKind.Virus) EnsureVirusCapacity(slot + 1);
                var position = new V2(entity.X / (float)coordinateScale, entity.Y / (float)coordinateScale);
                var velocity = new V2(entity.VelocityX / (float)coordinateScale, entity.VelocityY / (float)coordinateScale);
                float mass = entity.Mass / (float)massScale;
                if (entity.Kind == EntityKind.Body)
                {
                    Entity previousBody;
                    bool continuous = !baseline && previousEntities.TryGetValue(entity.EntityId, out previousBody) && previousBody.LifeGeneration == entity.LifeGeneration;
                    if (presentationCaptured && !continuous) bodyPresentation[slot].Active = false;
                    var previous = continuous ? Bodies[slot].Previous : position;
                    Bodies[slot] = new Body { Active = true, Owner = (int)entity.OwnerSlot, ExternalId = slot,
                        Generation = (int)entity.LifeGeneration, Position = position, Previous = previous, Velocity = velocity,
                        Mass = mass, MergeAt = entity.MergeTick * MatchConfig.Step };
                    if (Config.Mode == GameMode.Teams) TeamCenters[Team((int)entity.OwnerSlot)] += position * mass;
                }
                else if (entity.Kind == EntityKind.Food || entity.Kind == EntityKind.Feed)
                {
                    var old = Pellets[slot];
                    Entity previousFood;
                    bool known = previousEntities.TryGetValue(entity.EntityId, out previousFood);
                    bool continuous = !baseline && known && previousFood.LifeGeneration == entity.LifeGeneration;
                    if (entity.Kind == EntityKind.Food && (!known || !entity.Equals(previousFood))) foodChanged = true;
                    if (presentationCaptured && entity.Kind == EntityKind.Feed && !continuous) feedPresentation[slot - Config.FoodCount].Active = false;
                    Pellets[slot] = new Pellet { Active = true, Position = position, Previous = continuous ? old.Previous : position,
                        Velocity = velocity, Mass = mass, Color = (int)entity.Color, LifeGeneration = (int)entity.LifeGeneration };
                    if(entity.Kind==EntityKind.Feed)FeedProducerSlots[slot-Config.FoodCount]=(int)entity.OwnerSlot-1;
                }
                else
                {
                    bool continuous = virusKnown[slot] && virusGenerations[slot] == entity.LifeGeneration;
                    if (!continuous) VirusPrevious[slot] = position;
                    if (presentationCaptured && !continuous) virusPresentation[slot].Active = false;
                    virusGenerations[slot] = entity.LifeGeneration;
                    virusKnown[slot] = true; Viruses[slot] = position; VirusVelocity[slot] = velocity; VirusMass[slot] = mass; VirusActive[slot] = true;
                }
            }
            foreach (var player in players.Values)
            {
                int slot = (int)player.Slot; Names[slot] = player.Nickname; PlayerMass[slot] = player.Mass / (float)massScale;
                SpawnVersions[slot] = (int)player.SpawnVersion; RespawnSeconds[slot] = player.RespawnTicks * MatchConfig.Step;
                if (Config.Mode == GameMode.Teams) TeamMass[Team(slot)] += PlayerMass[slot];
            }
            for (int i = 0; i < TeamCenters.Length; i++) if (TeamMass[i] > 0) TeamCenters[i] /= TeamMass[i];
            for (int i = 0; i < virusKnown.Length; i++) if (!VirusActive[i]) virusKnown[i] = false;
            if (foodChanged) StaticFoodVersion++;
        }
    }
}
