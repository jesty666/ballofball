using System;

namespace Ball.Domain
{
    public sealed partial class MatchSimulation : IMatchReadModel
    {
        // Main Player::Update gives each player ball two 20ms half steps.
        // Scene::UpdateFeedWheel instead advances feeds/ordinary wheels once
        // with the full 40ms dt and the default Q20 coefficient 907018 (~.865).
        // qcore's 20ms/.93 projectile path belongs to a different native build.
        private const float OfficialMoveDt = .02f;
        private const float OfficialProjectileDt = .04f;
        private const float OfficialProjectileDamping = .865f;
        // The UI turns the wheel into an exact zero inside this dead zone.
        // Keep the same intent in the domain layer for network/keyboard input:
        // small residual vectors still use qcore's target-relative direction,
        // which is what makes separated fragments cross their feeds.
        // The touch layer may quantize a near-center stick value to zero, but
        // qcore's Feed fallback has a much smaller geometric threshold. Keep
        // these concerns separate: 0.12 is input intent, 0.01 is native
        // target-vector significance.
        private const float FeedTargetVectorEpsilon = .01f;
        // Main FixedScene::ResetTogetherTime (0xb2700) uses radius*14000
        // milliseconds with ordinary TogetherCoeff=1. Scene::Update stores
        // frame*40 at [0x88]. qcore's matching immediate is the double 1e9
        // (0x41cdcd6500000000), not the previously misread 986316800.
        private const int OfficialSplitProtectionSecondsPerRadius = 14;
        // BallPlayer::Move after EatSelfBall uses radius*8 for the receiver
        // and radius*2 for each remaining sibling. Each deadline is capped
        // at now+radius*8. This min assignment can also lower a deadline
        // that lies farther in the future; it is not a max/extension-only rule.
        private const int OfficialMergeDelayReceiverSecondsPerRadius = 8;
        private const int OfficialMergeDelaySiblingSecondsPerRadius = 2;
        private const long NativeFixScale = 1L << 20;
        // qcore starts with a small feed object pool and grows it when the
        // active scene exhausts the pool. The array remains reusable so normal
        // play does not allocate on every feed birth.
        public const int InitialDynamicFeedCapacity = 128;
        public const int LegacyDynamicFeedCapacity = 1024;
        public const int MaxNetworkDynamicFeedSlots = 10000;
        public const int LegacyVirusCapacity = 64;
        public const int VirusCapacityBlockSize = 64;
        public const int MaxNetworkVirusSlots = 10000;
        public readonly MatchConfig Config;
        // Assigned by the Unity runtime only in development builds. Keeping
        // diagnostics as a callback leaves the deterministic domain assembly
        // free of Unity dependencies and makes editor tests unaffected.
        public Action<string> DebugTrace;
        private int debugTraceBudget = 128;
        public readonly Body[] Bodies;
        public Pellet[] Pellets { get; private set; }
        public V2[] Viruses { get; private set; }
        public V2[] VirusPrevious { get; private set; }
        public V2[] VirusVelocity { get; private set; }
        public float[] VirusMass { get; private set; }
        public bool[] VirusActive { get; private set; }
        public int[] VirusGenerations { get; private set; }
        public readonly float[] PlayerMass;
        public readonly float[] TeamMass;
        public readonly V2[] TeamCenters;
        // Mirrors the official scene player's ballnum. A value is authoritative
        // only after a SceneRoster/AddPlayer boundary supplies it; local-only
        // matches use the live body count as a deterministic fallback.
        public readonly int[] AuthoritativeBallCounts;
        public readonly int[] SpawnVersions;
        MatchConfig IMatchReadModel.Config { get { return Config; } }
        Body[] IMatchReadModel.Bodies { get { return Bodies; } }
        Pellet[] IMatchReadModel.Pellets { get { return Pellets; } }
        V2[] IMatchReadModel.Viruses { get { return Viruses; } }
        V2[] IMatchReadModel.VirusPrevious { get { return VirusPrevious; } }
        V2[] IMatchReadModel.VirusVelocity { get { return VirusVelocity; } }
        float[] IMatchReadModel.VirusMass { get { return VirusMass; } }
        bool[] IMatchReadModel.VirusActive { get { return VirusActive; } }
        int[] IMatchReadModel.SpawnVersions { get { return SpawnVersions; } }
        int IMatchReadModel.StaticFoodVersion { get { return StaticFoodVersion; } }
        int IMatchReadModel.TeamCount { get { return Config.TeamCount; } }
        float[] IMatchReadModel.TeamMass { get { return TeamMass; } }
        V2[] IMatchReadModel.TeamCenters { get { return TeamCenters; } }
        public float RespawnRemaining(int owner)
        { return fragmentCounts[owner]>0?0:Math.Max(0,(respawnAt[owner]<0?Elapsed+3:respawnAt[owner])-Elapsed); }
        public MatchPhase Phase { get; private set; }
        public MatchResult Result { get; private set; }
        public int Tick { get; private set; }
        public int FoodVersion { get; private set; }
        public int StaticFoodVersion { get; private set; }
        public float Elapsed { get { return Math.Min(Config.Duration, Tick * MatchConfig.Step); } }
        public float Remaining { get { return Math.Max(0, Config.Duration - Elapsed); } }
        private readonly SpatialGrid foodGrid, bodyGrid;
        private readonly V2[] directions;
        private readonly int[] nativePowerRaw;
        private readonly bool[] humanControlled;
        private readonly float[] respawnAt, protectionUntil, feedAt;
        private readonly int[] fragmentCounts;
        private readonly bool[] authoritativeBallCountKnown;
        private readonly bool[] authoritativeHydrating;
        private float peak;
        private int generation;
        private int worldEntityGeneration;
        private ulong nextBallOrderKey=1;
        private readonly V2[] centers;
        private readonly V2[] movementTargets;
        private readonly int[] collisionFragmentCounts;
        private int[] wheelBreakSlots;
        private int[] legacyWheelSlots,legacyWheelGenerations;
        // Break and movement need independent snapshots because eating a
        // virus can construct new bodies while movement is being traversed.
        private readonly int[] splitBallOrder;
        // Cosmetic provenance only. It never participates in physics/replay
        // bytes; unknown legacy feeds use -1. Slots are overwritten on birth.
        public int[] FeedProducerSlots { get; private set; }
        private V2[] wheelBreakAxes;

        public MatchSimulation(MatchConfig config)
        {
            Config = config; Phase = MatchPhase.Playing; random = new Random(config.Seed);
            InitializePlayerStatistics();
            Bodies = new Body[config.Players * MatchConfig.MaxFragments];
            int dynamicFeedCapacity = config.DynamicFeedExpansion ? InitialDynamicFeedCapacity : LegacyDynamicFeedCapacity;
            Pellets = new Pellet[config.FoodCount + dynamicFeedCapacity];
            FeedProducerSlots = new int[dynamicFeedCapacity];
            for(int i=0;i<FeedProducerSlots.Length;i++)FeedProducerSlots[i]=-1;
            Viruses = new V2[LegacyVirusCapacity];
            VirusPrevious=new V2[LegacyVirusCapacity]; VirusVelocity=new V2[LegacyVirusCapacity]; VirusMass=new float[LegacyVirusCapacity]; VirusActive=new bool[LegacyVirusCapacity];
            VirusGenerations=new int[LegacyVirusCapacity];
            legacyWheelSlots=new int[LegacyVirusCapacity];legacyWheelGenerations=new int[LegacyVirusCapacity];
            PlayerMass = new float[config.Players]; TeamMass = new float[config.TeamCount]; TeamCenters = new V2[config.TeamCount]; directions = new V2[config.Players];
            nativePowerRaw=new int[config.Players];
            for(int owner=0;owner<nativePowerRaw.Length;owner++)nativePowerRaw[owner]=NativeSteeringRules.RawPowerAbsent;
            humanControlled = new bool[config.Players]; humanControlled[0] = true;
            AuthoritativeBallCounts = new int[config.Players]; authoritativeBallCountKnown = new bool[config.Players];
            authoritativeHydrating = new bool[config.Players];
            SpawnVersions=new int[config.Players];
            respawnAt = new float[config.Players]; protectionUntil = new float[config.Players];
            feedAt = new float[config.Players]; fragmentCounts = new int[config.Players];
            collisionFragmentCounts = new int[config.Players];
            centers=new V2[config.Players];
            movementTargets=new V2[config.Players];
            wheelBreakSlots=new int[1024]; wheelBreakAxes=new V2[1024];
            splitBallOrder=new int[MatchConfig.MaxFragments];
            foodGrid = new SpatialGrid(Pellets.Length, config.WorldSize);
            bodyGrid = new SpatialGrid(Bodies.Length, config.WorldSize);
            InitializeMainInteractions();
            InitializeAI();
            for (int i = 0; i < config.FoodCount; i++) SpawnFood(i);
            for (int i = 0; i < config.Players; i++)
            {
                if(IsTrainingTarget(i)){humanControlled[i]=true;continue;}
                SpawnPlayer(i);
            }
            if (config.SceneRoster != null) ApplySceneRoster(config.SceneRoster);
            for (int i = 0; i < config.MinimumViruses; i++) SpawnVirus(FreeVirusSlot());
            RebuildFoodGrid(); UpdateMass(); peak = PlayerMass[0];
        }
        public int Team(int owner) { return Config.TeamId(owner); }
        public int BallCountForRules(int owner)
        {
            if (owner < 0 || owner >= Config.Players) return 0;
            return authoritativeBallCountKnown[owner] ? AuthoritativeBallCounts[owner] : fragmentCounts[owner];
        }
        public bool HasAuthoritativeBallCount(int owner)
        { return owner >= 0 && owner < Config.Players && authoritativeBallCountKnown[owner]; }
        public bool IsAuthoritativeHydrating(int owner)
        { return owner >= 0 && owner < Config.Players && authoritativeHydrating[owner]; }
        public int FindBodyByExternalId(int externalId)
        {
            if (externalId < 0) return -1;
            for (int i = 0; i < Bodies.Length; i++) if (Bodies[i].Active && Bodies[i].ExternalId == externalId) return i;
            return -1;
        }
        private int OwnerForExternalId(int externalId)
        {
            for (int i = 0; i < Config.PlayerIds.Length; i++) if (Config.PlayerIds[i] == externalId) return i;
            return -1;
        }
        private void SetAuthoritativeBallCount(int owner, int count, bool known)
        {
            if (owner < 0 || owner >= Config.Players) return;
            AuthoritativeBallCounts[owner] = Math.Max(0, Math.Min(MatchConfig.MaxFragments, count));
            authoritativeBallCountKnown[owner] = known;
        }
        private void AdjustAuthoritativeBallCount(int owner, int delta)
        {
            if (owner < 0 || owner >= Config.Players || !authoritativeBallCountKnown[owner]) return;
            SetAuthoritativeBallCount(owner, AuthoritativeBallCounts[owner] + delta, true);
        }
        public bool ApplySceneDelta(SceneDelta delta)
        {
            if (Phase == MatchPhase.Finished) return false;
            if (delta.Kind == SceneDeltaKind.AddPlayer)
            {
                int owner = -1;
                for (int i = 0; i < Config.PlayerIds.Length; i++) if (Config.PlayerIds[i] == delta.UserId) { owner = i; break; }
                if (owner < 0 || !Config.MatchesExternalTeam(owner, delta.TeamId)) return false;
                UpdateMass();
                if (fragmentCounts[owner] != 0) return false;
                int ballCount = delta.BallCount < 0 ? 1 : delta.BallCount;
                SetAuthoritativeBallCount(owner, ballCount, true);
                authoritativeHydrating[owner] = ballCount > 1;
                if (ballCount == 0)
                {
                    SpawnVersions[owner]++; respawnAt[owner] = Elapsed + 3; protectionUntil[owner] = Elapsed;
                    return true;
                }
                if (ballCount > 1)
                {
                    int clearStart = owner * MatchConfig.MaxFragments;
                    for (int i = clearStart; i < clearStart + MatchConfig.MaxFragments; i++) Bodies[i].Active = false;
                    SpawnVersions[owner]++; protectionUntil[owner] = Elapsed + 2; respawnAt[owner] = -1;
                    UpdateMass(); return true;
                }
                float mass = Math.Max(1, Math.Min(30000, delta.Score));
                V2 position = Clamp(new V2(delta.X, delta.Y), IngestionRules.Radius(mass) * .5f);
                int slot = owner * MatchConfig.MaxFragments;
                Bodies[slot] = new Body { Active = true, Owner = owner, ExternalId = -1, Mass = mass, Position = position, Previous = position, Generation = ++generation, OrderKey=AllocateBallOrderKey() };
                SpawnVersions[owner]++; protectionUntil[owner] = Elapsed + 2; respawnAt[owner] = -1;
                UpdateMass(); return true;
            }
            if (delta.Kind == SceneDeltaKind.MoveBall || delta.Kind == SceneDeltaKind.RemoveBall || delta.Kind == SceneDeltaKind.Score)
            {
                int id = FindBodyByExternalId(delta.BallId);
                if (id < 0) return false;
                int requestedOwner = delta.UserId < 0 ? -1 : OwnerForExternalId(delta.UserId);
                if (delta.UserId >= 0 && (requestedOwner < 0 || Bodies[id].Owner != requestedOwner)) return false;
                Body body = Bodies[id];
                if (delta.Kind == SceneDeltaKind.MoveBall)
                {
                    body.Previous = body.Position;
                    body.Position = Clamp(new V2(delta.X, delta.Y), body.Radius * .5f);
                    body.Velocity = new V2();
                }
                else if (delta.Kind == SceneDeltaKind.RemoveBall)
                {
                    body.Active = false;
                    AdjustAuthoritativeBallCount(body.Owner, -1);
                }
                else body.Mass = Math.Max(1, Math.Min(30000, delta.Score));
                Bodies[id] = body; UpdateMass(); return true;
            }
            if (delta.Kind == SceneDeltaKind.AddBall)
            {
                int owner = -1;
                for (int i = 0; i < Config.PlayerIds.Length; i++) if (Config.PlayerIds[i] == delta.UserId) { owner = i; break; }
                if (owner < 0 || FindBodyByExternalId(delta.BallId) >= 0) return false;
                int slot = FindUnidentifiedBody(owner);
                bool replacePlaceholder = slot >= 0;
                if (slot < 0) slot = FreeSlot(owner);
                if (slot < 0) return false;
                if(!CanImportBallOrderKey(delta.BallId,slot))return false;
                int activeBefore = ActiveFragmentCount(owner);
                float mass = Math.Max(1, Math.Min(30000, delta.Score));
                V2 position = Clamp(new V2(delta.X, delta.Y), IngestionRules.Radius(mass) * .5f);
                Bodies[slot] = new Body { Active = true, Owner = owner, ExternalId = delta.BallId, Mass = mass, Position = position, Previous = position, Generation = ++generation, OrderKey=AllocateBallOrderKey(delta.BallId) };
                if (authoritativeBallCountKnown[owner])
                {
                    if (!replacePlaceholder && activeBefore >= AuthoritativeBallCounts[owner])
                        AdjustAuthoritativeBallCount(owner, 1);
                    authoritativeHydrating[owner] = ActiveFragmentCount(owner) < AuthoritativeBallCounts[owner];
                }
                else AdjustAuthoritativeBallCount(owner, 1);
                UpdateMass(); return true;
            }
            if (delta.Kind == SceneDeltaKind.AddFeed)
            {
                int slot = FreePelletSlot(); if (slot < 0) return false;
                float mass = Math.Max(1, Math.Min(30000, delta.Score));
                V2 position = Clamp(new V2(delta.X, delta.Y), IngestionRules.Radius(mass) * .5f);
                int owner = -1;
                for (int i = 0; i < Config.PlayerIds.Length; i++) if (Config.PlayerIds[i] == delta.UserId) { owner = i; break; }
                int color = owner < 0 ? 0 : (Config.Mode == GameMode.Teams ? Team(owner) : owner) % 6;
                FeedProducerSlots[slot-Config.FoodCount]=owner;
                Pellets[slot] = new Pellet { Active = true, Position = position, Previous = position, Mass = mass, Color = color, SpawnTick = -1, LifeGeneration = ++worldEntityGeneration };
                FoodVersion++; return true;
            }
            if (delta.Kind == SceneDeltaKind.AddWheel)
            {
                int slot = FreeVirusSlot(); if (slot < 0) return false;
                float mass = Math.Max(1, Math.Min(30000, delta.Score));
                V2 position = Clamp(new V2(delta.X, delta.Y), IngestionRules.Radius(mass) * .5f);
                Viruses[slot] = VirusPrevious[slot] = position;
                VirusMass[slot] = mass; VirusVelocity[slot] = new V2(); VirusActive[slot] = true;
                VirusGenerations[slot] = ++worldEntityGeneration;
                return true;
            }
            throw new InvalidOperationException("Scene delta kind is not a body-state update: " + delta.Kind);
        }

        /// <summary>
        /// Applies the atomic result represented by qcore MsgEat. A local
        /// collision and a later RecvEventMsg can describe the same ingestion;
        /// the inactive consumed ball makes the second application harmless.
        /// </summary>
        public bool ApplySceneEvent(SceneEvent sceneEvent)
        {
            if (Phase == MatchPhase.Finished || sceneEvent.Kind != SceneEventKind.Eat) return false;
            int eater = FindBodyByExternalId(sceneEvent.EaterBallId);
            int consumed = FindBodyByExternalId(sceneEvent.ConsumedBallId);
            if (eater < 0 || consumed < 0 || eater == consumed) return false;
            int eaterOwner = sceneEvent.EaterUserId < 0 ? Bodies[eater].Owner : OwnerForExternalId(sceneEvent.EaterUserId);
            int consumedOwner = sceneEvent.ConsumedUserId < 0 ? Bodies[consumed].Owner : OwnerForExternalId(sceneEvent.ConsumedUserId);
            if (eaterOwner < 0 || consumedOwner < 0 || Bodies[eater].Owner != eaterOwner || Bodies[consumed].Owner != consumedOwner)
                return false;
            if (authoritativeHydrating[eaterOwner] || authoritativeHydrating[consumedOwner]) return false;
            if (eaterOwner == consumedOwner) return false;
            int targetCount = BallCountForRules(consumedOwner);
            if (!TeamRules.CanConsume(Config.Mode, Config.ExternalTeamId(eaterOwner), Config.ExternalTeamId(consumedOwner), targetCount))
                return false;
            Body receiver = Bodies[eater], target = Bodies[consumed];
            if (!IngestionRules.CanEat(receiver.Mass, receiver.Position, target.Mass, target.Position)) return false;
            receiver.Mass = Math.Min(30000, receiver.Mass + target.Mass);
            target.Active = false;
            Bodies[eater] = receiver; Bodies[consumed] = target;
            RecordPlayerIngestion(receiver.Owner, target.Owner);
            AdjustAuthoritativeBallCount(consumedOwner, -1);
            UpdateMass();
            return true;
        }
        public int TeamRank(int owner)
        { return Config.Mode == GameMode.Teams ? TeamRules.Rank(TeamMass, Team(owner)) : Rank(owner); }
        public int Rank(int owner)
        { int rank = 1; for (int i = 0; i < PlayerMass.Length; i++) if (PlayerMass[i] > PlayerMass[owner]) rank++; return rank; }
        public void SetPaused(bool paused) { if (Phase != MatchPhase.Finished) Phase = paused ? MatchPhase.Paused : MatchPhase.Playing; }
        public void Finish(bool abandoned = false)
        {
            if (Phase == MatchPhase.Finished) return;
            UpdateMass();
            int winner = Config.Mode == GameMode.Teams ? TeamRules.Winner(TeamMass) : -1;
            int rank = Config.Mode == GameMode.Teams ? TeamRank(0) : Rank(0);
            float teamScore = Config.Mode == GameMode.Teams ? TeamMass[Team(0)] : PlayerMass[0];
            Result = new MatchResult(Config.Mode, PlayerMass[0], teamScore, peak, Elapsed, rank, winner, abandoned);
            Phase = MatchPhase.Finished;
        }
        public void Step(PlayerCommand command)
        {
            ValidateSplitDirection(command);
            StepCommands(null, command);
        }
        public bool IsHumanControlled(int owner)
        {
            if (owner < 0 || owner >= Config.Players) throw new ArgumentOutOfRangeException("owner");
            return humanControlled[owner];
        }
        public int GetNativePowerRaw(int owner)
        {
            if(owner<0||owner>=Config.Players)throw new ArgumentOutOfRangeException("owner");
            return nativePowerRaw[owner];
        }
        private void ClearSteering(int owner)
        { directions[owner]=new V2();nativePowerRaw[owner]=NativeSteeringRules.RawPowerAbsent; }
        private void ApplySteering(int owner,PlayerCommand command)
        {
            if(command.HasNativeSteering)
            {
                directions[owner]=command.Direction;
                nativePowerRaw[owner]=NativeSteeringRules.GetPowerRaw(command.NativePower);
            }
            else if(command.Direction.LengthSquared>.000001f)
            {
                directions[owner]=command.Direction.LengthSquared>1?command.Direction.Normalized:command.Direction;
                nativePowerRaw[owner]=NativeSteeringRules.RawPowerAbsent;
            }
            else if(!command.KeepLastDirection)ClearSteering(owner);
        }
        private float MovementPower(int owner)
        { return nativePowerRaw[owner]>=0?nativePowerRaw[owner]/(float)NativeSteeringRules.Scale:directions[owner].Length; }
        public void SetHumanControlled(int owner, bool enabled)
        {
            if (owner < 0 || owner >= Config.Players) throw new ArgumentOutOfRangeException("owner");
            if (humanControlled[owner] == enabled) return;
            humanControlled[owner] = enabled;
            ClearSteering(owner);
        }
        public void Step(PlayerCommand[] commands)
        {
            if (commands == null || commands.Length != Config.Players)
                throw new ArgumentException("One command per player is required", "commands");
            // Reject the complete batch before advancing the simulation.
            for (int owner = 0; owner < commands.Length; owner++)
            {
                PlayerCommand command = commands[owner];
                ValidateSplitDirection(command);
                if (float.IsNaN(command.Direction.X) || float.IsInfinity(command.Direction.X) ||
                    float.IsNaN(command.Direction.Y) || float.IsInfinity(command.Direction.Y) ||
                    Math.Abs(command.Direction.X) > 1 || Math.Abs(command.Direction.Y) > 1 ||
                    float.IsNaN(command.SplitRatio) || float.IsInfinity(command.SplitRatio) ||
                    command.SplitRatio < 0 || command.SplitRatio >= 1)
                    throw new ArgumentOutOfRangeException("commands", "Invalid player command");
            }
            StepCommands(commands, new PlayerCommand());
        }
        private static void ValidateSplitDirection(PlayerCommand command)
        {
            NativeSteeringRules.ValidateCommand(command);
            if(command.FeedClick)SimulationStateCodec.ValidateCommand(command);
            if (command.HasSplitDirection &&
                (float.IsNaN(command.SplitDirection.X) || float.IsInfinity(command.SplitDirection.X) ||
                 float.IsNaN(command.SplitDirection.Y) || float.IsInfinity(command.SplitDirection.Y) ||
                 Math.Abs(command.SplitDirection.X) > 1 || Math.Abs(command.SplitDirection.Y) > 1))
                throw new ArgumentOutOfRangeException("commands", "Invalid split direction");
        }
        private void StepCommands(PlayerCommand[] commands, PlayerCommand localCommand)
        {
            ingestions.Clear();
            BeginBirthStep();
            if (Phase != MatchPhase.Playing) { CompleteBirthStep(); return; }
            Tick++;
            RecordAliveTick();
            PlayerCommand command = commands == null ? localCommand : commands[0];
            if (DebugTrace != null && debugTraceBudget > 0 &&
                (command.Feed || command.Split || command.CenteredFeed || command.Direction.LengthSquared > .0001f))
                Trace("step tick="+Tick+" dir="+command.Direction.X.ToString("0.###")+","+command.Direction.Y.ToString("0.###")+" centered="+(command.CenteredFeed?1:0)+" split="+(command.Split?1:0)+" feed="+(command.Feed?1:0));
            for (int i = 0; i < Bodies.Length; i++) if (Bodies[i].Active) Bodies[i].Previous = Bodies[i].Position;
            for (int owner = 0; owner < Config.Players; owner++) if (humanControlled[owner])
            {
                PlayerCommand input = commands == null ? (owner == 0 ? localCommand : new PlayerCommand()) : commands[owner];
                ApplySteering(owner,input);
            }
            UpdateMovementTargets();
            // Main ExecSyncMsg dispatches input actions before Scene::Update
            // advances its frame clock. AI and collision actions below run
            // inside the update and continue to use the current tick.
            long inputActionMilliseconds = (Tick - 1L) * 40L;
            for (int owner = 0; owner < Config.Players; owner++) if (humanControlled[owner])
            {
                PlayerCommand input = commands == null ? (owner == 0 ? localCommand : new PlayerCommand()) : commands[owner];
                if (input.Split)
                {
                    if (input.HasSplitDirection) SplitWithHistoricalTarget(owner, input.SplitDirection, input.SplitRatio, true, inputActionMilliseconds);
                    else SplitWithHistoricalTarget(owner, directions[owner], input.SplitRatio, false, inputActionMilliseconds);
                    UpdateMass();
                    UpdateMovementTargets();
                }
                if(input.FeedClick) ExecuteFeedPulseKind(owner,input.FeedClickDirection,input.CenteredFeed||input.TargetRelativeFeed,inputActionMilliseconds,SimulationBirthKind.FeedClick);
                else if (input.Feed) FeedWithInterval(owner, directions[owner], input.CenteredFeed || input.TargetRelativeFeed, inputActionMilliseconds,input.FastHeldFeed?MatchConfig.HeldFeedMilliseconds:MatchConfig.LegacyHeldFeedMilliseconds);
            }
            UpdateAI();
            AdvanceMovement();
            ResolveInteractions();
            ReplenishWorld();
            UpdateRespawns();
            UpdateMass(); peak = Math.Max(peak, PlayerMass[0]);
            if (Remaining <= .00001f) Finish();
            CompleteBirthStep();
        }
        private void AdvanceMovement()
        {
            UpdateMass(); UpdateMovementTargets();
            // Main captures the wheel list, then moves and feeds each wheel
            // before Player::Update. Each accepted feed may split immediately.
            if(Config.Interactions==InteractionSchedule.MainPerBallV1)AdvanceMainWorldProjectiles();
            else { MoveSpores(); MoveViruses(); FeedViruses(); }
            if(Config.Interactions==InteractionSchedule.MainPerBallV1)MoveMainBodies(true);
            else MoveBodies();
        }
        private void ResolveInteractions()
        {
            if(Config.Interactions==InteractionSchedule.MainPerBallV1)return;
            RebuildFoodGrid(); EatFood(); ResolveBodies(); HitViruses();
        }
        private void ReplenishWorld()
        {
            if (Tick % 3 == 0)
            {
                int added = 0;
                // The persisted population rule also identifies its refill
                // budget. Legacy/missing eight-virus worlds retain their
                // exact cadence; new free worlds are only slightly faster.
                int batch=Config.Mode==GameMode.Teams&&Config.MinimumViruses>8?60:
                    Config.Mode==GameMode.Free&&Config.MinimumViruses==14?36:30;
                for (int i = 0; i < Config.FoodCount && added < batch; i++)
                    if (!Pellets[i].Active) { SpawnFood(i); added++; }
                if (added > 0) { FoodVersion++; StaticFoodVersion++; }
            }
            if(Tick%25==0)
            {
                int count=0;
                for(int v=0;v<Viruses.Length;v++)if(VirusActive[v])count++;
                int budget=Config.Mode==GameMode.Teams&&Config.MinimumViruses>8?6:
                    Config.Mode==GameMode.Free&&Config.MinimumViruses==14?2:1;
                int remaining=Math.Min(Config.MinimumViruses-count,budget);
                while(remaining>0)
                {int slot=FreeVirusSlot();if(slot<0)break;SpawnVirus(slot);remaining--;}
            }
        }
        private void UpdateRespawns()
        {
            UpdateMass();
            for (int i = 0; i < Config.Players; i++)
            {
                if(IsTrainingTarget(i))continue;
                if (fragmentCounts[i] > 0) { respawnAt[i] = -1; continue; }
                if (respawnAt[i] < 0) respawnAt[i] = Elapsed + 3;
                if (Elapsed >= respawnAt[i]) SpawnPlayer(i, true);
            }
        }
        private V2 RandomPosition(float margin)
        { float extent = Config.WorldSize - 2 * margin; return new V2(margin + (float)NextRandomDouble() * extent, margin + (float)NextRandomDouble() * extent); }
        private void SpawnFood(int id)
        { Pellets[id] = new Pellet { Active = true, Position = RandomPosition(1), Mass = 1, Color = NextRandomInt(6), SpawnTick = -1, LifeGeneration = ++worldEntityGeneration }; }
        private void SpawnPlayer(int owner, bool respawn = false)
        {
            if(Config.HumanSupportGrowthCycle) aiSupportPhases[owner]=BotSupportPhase.None;
            SpawnVersions[owner]++;
            int id = owner * MatchConfig.MaxFragments;
            V2 p = RandomPosition(12);
            if (owner == 0 && Tick == 0) p = new V2(125,125);
            float mass = owner == 0 || Config.UniformStartMass ? Config.PlayerStartMass : 100;
            Bodies[id] = new Body { Active = true, Owner = owner, ExternalId = -1, Mass = mass, Position = p, Previous = p,Generation=++generation,OrderKey=AllocateBallOrderKey() };
            ResetDifficultyAI(owner);
            if (authoritativeBallCountKnown[owner]) SetAuthoritativeBallCount(owner, 1, true);
            // Historical replays keep their exact float operation order;
            // the new 3-second product rule uses an exact authority deadline.
            protectionUntil[owner] = respawn && Config.RespawnProtectionTicks == 50 ? Elapsed + 2 :
                (Tick + (respawn ? Config.RespawnProtectionTicks : 50)) * MatchConfig.Step; respawnAt[owner] = -1;
        }
        private void ApplySceneRoster(SceneRoster roster)
        {
            for (int owner = 0; owner < Config.Players; owner++)
                for (int fragment = 0; fragment < MatchConfig.MaxFragments; fragment++) Bodies[owner * MatchConfig.MaxFragments + fragment].Active = false;
            for (int owner = 0; owner < roster.Players.Length; owner++)
            {
                PlayerRecord player = roster.Players[owner];
                SetAuthoritativeBallCount(owner, player.BallCount, true);
                authoritativeHydrating[owner] = false;
                int count = 0;
                for (int i = 0; i < roster.Balls.Length && count < MatchConfig.MaxFragments; i++)
                {
                    BallRecord ball = roster.Balls[i];
                    if (ball.UserId != player.Id) continue;
                    float mass = Math.Max(1, ball.Score);
                    V2 position = Clamp(new V2(ball.X, ball.Y), IngestionRules.Radius(mass) * .5f);
                    Bodies[owner * MatchConfig.MaxFragments + count++] = new Body { Active = true, Owner = owner, ExternalId = ball.Id, Mass = mass, Position = position, Previous = position, Generation = ++generation, OrderKey=AllocateBallOrderKey(ball.Id) };
                }
                if (count == 0 && player.BallCount > 0)
                {
                    V2 position = Clamp(new V2(player.X, player.Y), IngestionRules.Radius(Math.Max(1, player.Score)) * .5f);
                    Bodies[owner * MatchConfig.MaxFragments] = new Body { Active = true, Owner = owner, ExternalId = -1, Mass = Math.Max(1, player.Score), Position = position, Previous = position, Generation = ++generation, OrderKey=AllocateBallOrderKey() };
                }
            }
        }
        private void UpdateMass()
        {
            Array.Clear(PlayerMass, 0, PlayerMass.Length); Array.Clear(TeamMass, 0, TeamMass.Length); Array.Clear(TeamCenters, 0, TeamCenters.Length); Array.Clear(fragmentCounts, 0, fragmentCounts.Length);
            Array.Clear(centers,0,centers.Length);
            for (int i = 0; i < Bodies.Length; i++) if (Bodies[i].Active)
            { PlayerMass[Bodies[i].Owner] += Bodies[i].Mass; if (Config.Mode == GameMode.Teams) { int team=Team(Bodies[i].Owner); TeamMass[team] += Bodies[i].Mass; TeamCenters[team] += Bodies[i].Position*Bodies[i].Mass; } fragmentCounts[Bodies[i].Owner]++; centers[Bodies[i].Owner]+=Bodies[i].Position*Bodies[i].Mass; }
            for(int i=0;i<centers.Length;i++) if(PlayerMass[i]>0) centers[i]/=PlayerMass[i];
            for(int i=0;i<TeamCenters.Length;i++) if(TeamMass[i]>0) TeamCenters[i]/=TeamMass[i];
        }
        private int FreeSlot(int owner)
        { int start = owner * 16; for (int i = start; i < start + 16; i++) if (!Bodies[i].Active) return i; return -1; }

        private int CaptureBallListSnapshot(int owner)
        {
            int start = owner * MatchConfig.MaxFragments;
            int count = 0;
            for (int slot = start; slot < start + MatchConfig.MaxFragments; slot++)
            {
                if (!Bodies[slot].Active) continue;
                int insert = count++;
                // Legacy preserves its historical birth order; main uses
                // the explicit persisted unsigned BallList ordering key.
                while (insert > 0 && (Config.Interactions==InteractionSchedule.MainPerBallV1
                    ? Bodies[splitBallOrder[insert-1]].OrderKey>Bodies[slot].OrderKey
                    : Bodies[splitBallOrder[insert-1]].Generation>Bodies[slot].Generation))
                {
                    splitBallOrder[insert] = splitBallOrder[insert - 1];
                    insert--;
                }
                splitBallOrder[insert] = slot;
            }
            return count;
        }
        private int FindUnidentifiedBody(int owner)
        {
            int start = owner * MatchConfig.MaxFragments;
            for (int i = start; i < start + MatchConfig.MaxFragments; i++)
                if (Bodies[i].Active && Bodies[i].ExternalId < 0) return i;
            return -1;
        }
        private int FreePelletSlot()
        {
            for (int i = Config.FoodCount; i < Pellets.Length; i++) if (!Pellets[i].Active) return i;
            if (!Config.DynamicFeedExpansion || FeedProducerSlots.Length >= MaxNetworkDynamicFeedSlots) return -1;
            int oldLength = Pellets.Length;
            EnsureDynamicFeedCapacity(FeedProducerSlots.Length + 1);
            return oldLength;
        }
        private void EnsureDynamicFeedCapacity(int requested)
        {
            if (requested <= FeedProducerSlots.Length) return;
            if (!Config.DynamicFeedExpansion)
                throw new InvalidOperationException("Dynamic feed expansion is disabled");
            if (requested > MaxNetworkDynamicFeedSlots)
                throw new InvalidOperationException("Dynamic feed capacity exceeded");
            int capacity = Math.Max(InitialDynamicFeedCapacity, FeedProducerSlots.Length);
            while (capacity < requested)
            {
                int next = capacity < 1024 ? capacity * 2 : capacity + Math.Max(128, capacity / 2);
                if (next <= capacity || next > MaxNetworkDynamicFeedSlots) { capacity = MaxNetworkDynamicFeedSlots; break; }
                capacity = next;
            }
            var pellets = Pellets;
            Array.Resize(ref pellets, Config.FoodCount + capacity);
            Pellets = pellets;
            int old = FeedProducerSlots.Length;
            var producers = FeedProducerSlots;
            Array.Resize(ref producers, capacity);
            FeedProducerSlots = producers;
            for (int i = old; i < capacity; i++) FeedProducerSlots[i] = -1;
            foodGrid.EnsureCapacity(Pellets.Length);
        }
        private int FreeVirusSlot()
        {
            for(int i=0;i<VirusActive.Length;i++)if(!VirusActive[i])return i;
            if(Config.VirusCapacity==VirusCapacityPolicy.Legacy64)return -1;
            int slot=Viruses.Length;EnsureVirusCapacity(slot+1);return slot;
        }
        private void EnsureVirusCapacity(int requested)
        {
            if(requested<=Viruses.Length)return;
            if(requested>VirusCapacityRules.GetCapacityLimit(Config.VirusCapacity))
                throw new InvalidOperationException("Virus capacity exceeded");
            int capacity=Math.Min(MaxNetworkVirusSlots,((requested+VirusCapacityBlockSize-1)/VirusCapacityBlockSize)*VirusCapacityBlockSize);
            var positions=Viruses;var previous=VirusPrevious;var velocities=VirusVelocity;
            var masses=VirusMass;var active=VirusActive;var generations=VirusGenerations;
            Array.Resize(ref positions,capacity);Array.Resize(ref previous,capacity);Array.Resize(ref velocities,capacity);
            Array.Resize(ref masses,capacity);Array.Resize(ref active,capacity);Array.Resize(ref generations,capacity);
            Viruses=positions;VirusPrevious=previous;VirusVelocity=velocities;
            VirusMass=masses;VirusActive=active;VirusGenerations=generations;
            EnsureVirusScratchCapacity();
        }
        private void EnsureVirusScratchCapacity()
        {
            if(legacyWheelSlots.Length<Viruses.Length)Array.Resize(ref legacyWheelSlots,Viruses.Length);
            if(legacyWheelGenerations.Length<Viruses.Length)Array.Resize(ref legacyWheelGenerations,Viruses.Length);
            if(Config.Interactions!=InteractionSchedule.MainPerBallV1)return;
            if(mainVirusOrder.Length<Viruses.Length)Array.Resize(ref mainVirusOrder,Viruses.Length);
            if(mainEligibleViruses.Length<Viruses.Length)Array.Resize(ref mainEligibleViruses,Viruses.Length);
            if(mainWheelGenerations.Length<Viruses.Length)Array.Resize(ref mainWheelGenerations,Viruses.Length);
            mainVirusGrid.EnsureCapacity(Viruses.Length);
        }
        private void Split(int owner, V2 direction, float requestedRatio)
        {
            SplitWithHistoricalTarget(owner, direction, requestedRatio, false);
        }
        private void SplitWithHistoricalTarget(int owner, V2 direction, float requestedRatio, bool hasSplitDirection, long? actionMilliseconds = null)
        {
            int birthAttempt = BeginBirthAttempt(owner, SimulationBirthKind.Split, actionMilliseconds ?? Tick * 40L);
            UpdateMovementTargets();
            // Capture one shared scene target before any parent changes mass
            // or a child is added. Each mother derives its own launch axis
            // toward that target. Neither directions nor movementTargets is
            // changed by a historical action, so feed and subsequent movement
            // continue to use the newest held state.
            V2 splitTarget = new V2();
            if (hasSplitDirection)
            {
                V2 capturedDirection = direction.LengthSquared <= .000001f ? new V2() :
                    direction.LengthSquared > 1 ? direction.Normalized : direction;
                splitTarget = CalculateMovementTarget(owner, capturedDirection);
            }
            float ratio = requestedRatio > 0 ? Math.Min(1, requestedRatio) : .5f;
            // Player::Break snapshots BallList, then calls BallPlayer::Break
            // in that insertion order. Newborn fragments are appended to the
            // live list but are absent from this fixed snapshot.
            int count = CaptureBallListSnapshot(owner);
            for (int n = 0; n < count; n++)
            {
                int i = splitBallOrder[n]; if (!Bodies[i].Active || Bodies[i].Mass <= 36) continue;
                // Break derives one axis per cell from the scene movement target.
                // The analog command only changes that target; it is not itself
                // the launch axis. This matters when fragments are on opposite
                // sides of the player's view.
                V2 axis = hasSplitDirection ? ActionAxisTowardTarget(i, splitTarget) : ActionAxis(i);
                if(axis.LengthSquared < .001f) continue;
                int slot = FreeSlot(owner); if (slot < 0) break;
                ulong childOrderKey=AllocateBallOrderKey();
                Body parent = Bodies[i];
                float oldMass = parent.Mass;
                parent.Mass = oldMass * (1 - ratio);
                float parentRadius = parent.Radius;
                // Break does not make the newborn immediately mergeable. The
                // grace uses the same radius-scaled timing already used by
                // the native wheel burst path in this simulation.
                float parentMergeDeadline = NativeMergeDeadline(parent.Mass, OfficialSplitProtectionSecondsPerRadius, actionMilliseconds);
                // Break resets the mother's native merge timestamp after the
                // post-split score update. Do not retain an older deadline;
                // qcore writes the new radius-scaled value unconditionally.
                parent.MergeAt = parentMergeDeadline;
                Bodies[i] = parent;

                // BallPlayer::Break constructs the child at parent.position +
                // the post-split parent.radius * axis, then launches it using
                // the child's radius. SetPowerByPos copies the parent's
                // steering vector and marks the child active; the native Break
                // body then advances the position by the launch velocity.
                Body child = parent;
                child.Mass = oldMass * ratio;
                // Main FixedScene::Break calls ResetTogetherTime separately
                // for the child. qcore's asymmetric mother-radius write is a
                // different path and must not replace this child-radius rule.
                child.MergeAt = NativeMergeDeadline(child.Mass, OfficialSplitProtectionSecondsPerRadius, actionMilliseconds);
                child.Impulse = new V2();
                child.Velocity = axis * ((child.Radius + 7) * 5);
                // Feed's low-direction fallback reads the child's saved
                // direction. Preserve the actual Break launch axis instead
                // of inheriting the mother's pre-split history.
                child.LastVelocity = axis;
                child.Steering = parent.Steering;
                child.ExternalId=-1; child.Generation=++generation;
                child.OrderKey=childOrderKey;
                V2 spawn = Clamp(parent.Position + axis * parentRadius, child.Radius * .5f);
                // The native `child + 0x50` write is a separate movement
                // cache (`spawn + velocity`), not the current position at
                // `child + 0x18`. Keep the fragment at its constructed birth
                // point; the regular 0.02 movement step advances it.
                child.Previous = spawn;
                child.Position = spawn;
                Bodies[slot] = child;
                RecordBirth(owner, birthAttempt, i, parent.Generation, slot, child.Generation);
                AdjustAuthoritativeBallCount(owner, 1);
            }
            // Split is executed inside the AI planning pass, before the
            // normal end-of-tick mass refresh. Refresh the live fragment
            // count immediately so the newborn participates in the same
            // group steering/projection pass instead of getting one frame
            // of independent launch movement.
            UpdateMass();
            UpdateMovementTargets();
        }
        private void Feed(int owner, V2 direction, bool targetRelativeFeed = false, long? actionMilliseconds = null)
        {
            FeedWithInterval(owner,direction,targetRelativeFeed,actionMilliseconds,MatchConfig.LegacyHeldFeedMilliseconds);
        }
        private void FeedWithInterval(int owner,V2 direction,bool targetRelativeFeed,long? actionMilliseconds,int intervalMilliseconds)
        {
            long nowMilliseconds = actionMilliseconds ?? Tick * 40L;
            if (!TrySelectHeldFeedPulse(owner, nowMilliseconds,intervalMilliseconds))
            {
                // A held input is still observed on a blocked step, but no
                // emission ordinal opens. Keep the existing trace contract.
                BeginBirthAttempt(owner, SimulationBirthKind.Feed, nowMilliseconds);
                return;
            }
            ExecuteFeedPulse(owner, direction, targetRelativeFeed, nowMilliseconds);
        }
        private bool TrySelectHeldFeedPulse(int owner, long nowMilliseconds,int intervalMilliseconds)
        {
            // Compatibility input policy, not a native BallPlayer cooldown.
            // Original SceneMgr uses separate, server-configured send gates;
            // their live settings/UI mapping are not yet available here.
            if (nowMilliseconds < MergeDeadlineMilliseconds(feedAt[owner])) return false;
            feedAt[owner] = (nowMilliseconds + intervalMilliseconds) / 1000f;
            return true;
        }
        private void ExecuteFeedPulse(int owner, V2 direction, bool targetRelativeFeed = false, long? actionMilliseconds = null)
        { ExecuteFeedPulseKind(owner,direction,targetRelativeFeed,actionMilliseconds,SimulationBirthKind.Feed); }
        private void ExecuteFeedPulseKind(int owner, V2 direction, bool targetRelativeFeed, long? actionMilliseconds,SimulationBirthKind kind)
        {
            long nowMilliseconds = actionMilliseconds ?? Tick * 40L;
            int birthAttempt = BeginBirthAttempt(owner, kind, nowMilliseconds);
            OpenBirthFeedPulse(owner, birthAttempt);
            for (int i = owner * 16; i < (owner + 1) * 16; i++)
            {
                if (!Bodies[i].Active || Bodies[i].Mass <= 32 || !HasActionMotion(Bodies[i])) continue;
                // BallPlayer::Feed normalizes the command vector and, when it
                // is below qcore's 0.01 band, falls back to this fragment's
                // saved direction at [0x98]. Do not rebuild the axis from the
                // player target here: split fragments carry opposite saved
                // directions, which is what produces the crossing feed.
                V2 axis = FeedAxis(i, direction, targetRelativeFeed);
                if(axis.LengthSquared<.001f) continue;
                if (DebugTrace != null && debugTraceBudget > 0)
                    Trace("feed tick="+Tick+" body="+i+" targetRelative="+(targetRelativeFeed?1:0)+" pos="+Bodies[i].Position.X.ToString("0.###")+","+Bodies[i].Position.Y.ToString("0.###")+" target="+movementTargets[Bodies[i].Owner].X.ToString("0.###")+","+movementTargets[Bodies[i].Owner].Y.ToString("0.###")+" axis="+axis.X.ToString("0.###")+","+axis.Y.ToString("0.###"));
                int p = FreePelletSlot();
                if (p >= Config.FoodCount)
                {
                    Bodies[i].Mass -= 14;
                    // BallPlayer::Feed places the new feed on the parent's
                    // radius. Main BallMove then integrates it once with
                    // the full 40ms dt and the default .865 coefficient.
                    float parentRadius=Bodies[i].Radius;
                    float feedRadius=IngestionRules.Radius(14);
                    V2 requestedBirth=Bodies[i].Position + axis * parentRadius;
                    V2 birth=Clamp(requestedBirth, feedRadius*.5f);
                    // BallPlayer::Feed constructs BallFeed first, then reads
                    // the new BallFeed radius at [0x28] for its launch.
                    // This is the feed radius, not the parent's radius.
                    V2 launch=axis*((feedRadius+7)*5);
                    if(requestedBirth.X!=birth.X) launch.X=Config.FeedStopsAtBoundary?0:-launch.X;
                    if(requestedBirth.Y!=birth.Y) launch.Y=Config.FeedStopsAtBoundary?0:-launch.Y;
                    FeedProducerSlots[p-Config.FoodCount]=owner;
                    Pellets[p] = new Pellet { Active = true, Mass = 14, Color = (Config.Mode == GameMode.Teams ? Team(owner) : owner) % 6,
                        Position=birth,Previous=birth,Velocity=launch,SpawnTick=Tick,LifeGeneration=++worldEntityGeneration };
                    RecordBirth(owner, birthAttempt, i, Bodies[i].Generation, p, Pellets[p].LifeGeneration);
                    FoodVersion++;
                }
            }
        }
        private V2 Clamp(V2 p, float radius)
        { return new V2(Math.Max(radius, Math.Min(Config.WorldSize - radius, p.X)), Math.Max(radius, Math.Min(Config.WorldSize - radius, p.Y))); }
        private V2 ActionAxis(int id)
        {
            return ActionAxisTowardTarget(id, movementTargets[Bodies[id].Owner]);
        }
        private V2 ActionAxisTowardTarget(int id, V2 target)
        {
            if(!HasActionMotion(Bodies[id])) return new V2();
            // BallPlayer::Break computes target - position. It falls back to
            // the body's saved direction only when that offset is below the
            // native 0.01 threshold, then normalizes and uses +X as the final
            // zero-vector fallback.
            V2 axis=target-Bodies[id].Position;
            if(axis.Length < .01f) axis=Bodies[id].LastVelocity;
            V2 normalized=axis.Normalized;
            return normalized.LengthSquared>0?normalized:new V2(1,0);
        }
        private V2 ActionAxis(int id,V2 direction)
        {
            if(!HasActionMotion(Bodies[id])) return new V2();
            V2 axis=direction;
            V2 normalized=axis.Normalized;
            return normalized.LengthSquared>0?normalized:new V2(1,0);
        }
        private static bool HasActionMotion(Body body)
        {
            // Main FixedScene::Break/Feed allow the saved velocity when the
            // current one is zero. Both are measured in Q20 before the gate;
            // an entirely motionless newborn cannot split or feed via +X.
            return HasNativeMagnitude(body.Velocity) || HasNativeMagnitude(body.LastVelocity);
        }
        private static bool HasNativeMagnitude(V2 velocity)
        {
            long x = (long)(velocity.X * (double)NativeFixScale);
            long y = (long)(velocity.Y * (double)NativeFixScale);
            return (x * x >> 20) + (y * y >> 20) > 0;
        }
        private static long NativeMergeDelayMilliseconds(float mass, int secondsPerRadius)
        {
            // The original mass constants and lookup-based RawSqrt matter:
            // rounding the float physics radius can move readiness a tick.
            return NativeMergeClock.DelayMilliseconds(mass, secondsPerRadius);
        }
        private float NativeMergeDeadline(float mass, int secondsPerRadius, long? actionMilliseconds = null)
        {
            return ((actionMilliseconds ?? Tick * 40L) + NativeMergeDelayMilliseconds(mass, secondsPerRadius)) / 1000f;
        }
        private static long MergeDeadlineMilliseconds(float seconds)
        {
            // MergeAt remains seconds in snapshots/checkpoints. Round only
            // its float storage error back to the native integer-ms value.
            return (long)Math.Round(seconds * 1000d);
        }
        private bool MergeDeadlineReady(float deadline)
        {
            // Main Move branches to EatSelfBall at equality, not one tick
            // later. Compare the same integer-ms clock as the original.
            return Tick * 40L >= MergeDeadlineMilliseconds(deadline);
        }
        private V2 FeedAxis(int id, V2 direction, bool targetRelativeFeed)
        {
            Body body = Bodies[id];
            // Feed receives a nullable direction in qcore. The touch layer
            // keeps that direction omitted throughout the drag, so native
            // Feed aims from the player's target ([0xa0]) to this fragment.
            // That target-relative vector is what makes separated fragments
            // cross at small drags and become parallel only when geometry
            // moves the shared target far enough. Only a genuinely tiny
            // target-relative vector falls back to the saved direction [0x98].
            V2 axis = targetRelativeFeed
                ? movementTargets[body.Owner] - body.Position
                : direction;
            // qcore only falls back to the saved fragment direction when the
            // supplied vector (or the target-relative vector) is genuinely
            // below 0.01. Direct explicit commands remain explicit; touch
            // input reaches this branch with targetRelativeFeed set.
            if (axis.Length < FeedTargetVectorEpsilon) axis = body.LastVelocity;
            V2 normalized = axis.Normalized;
            return normalized.LengthSquared > 0 ? normalized : new V2(1, 0);
        }
        private void Trace(string message)
        {
            if (DebugTrace == null || debugTraceBudget <= 0) return;
            debugTraceBudget--; DebugTrace("BALL_SIM "+message);
        }
        private void UpdateMovementTargets()
        {
            for(int owner=0;owner<Config.Players;owner++)
                movementTargets[owner]=CalculateMovementTarget(owner,directions[owner]);
        }
        private V2 CalculateMovementTarget(int owner, V2 direction)
        {
            float left=float.MaxValue,right=float.MinValue,bottom=float.MaxValue,top=float.MinValue;
            for(int i=owner*16;i<(owner+1)*16;i++) if(Bodies[i].Active)
            {
                Body b=Bodies[i]; float r=b.Radius;
                left=Math.Min(left,b.Position.X-r); right=Math.Max(right,b.Position.X+r);
                bottom=Math.Min(bottom,b.Position.Y-r); top=Math.Max(top,b.Position.Y+r);
            }
            return MovementTargetRules.FromBounds(left,right,bottom,top,direction);
        }
        private V2 OwnSeparation(int id)
        {
            Body b=Bodies[id]; V2 force=new V2(); float r=b.Radius;
            bool ordered=Config.Interactions==InteractionSchedule.MainPerBallV1;
            int count=ordered?CaptureMainBallSnapshot(b.Owner,mainSiblingOrder):MatchConfig.MaxFragments;
            for(int n=0;n<count;n++)
            {
                int j=ordered?mainSiblingOrder[n].Slot:b.Owner*16+n;
                if(ordered&&!IsMainSnapshotLive(mainSiblingOrder[n]))continue;
                if(j==id||!Bodies[j].Active) continue;
                Body sibling=Bodies[j];
                if (!IsSameOwnerPair(b,sibling)) continue;
                // BallPlayer::Move probes the same-owner pair first. Before
                // either deadline, the native overlap spring keeps protected
                // fragments apart. The current moving ball is always the
                // receiver; a smaller current ball cannot reverse the call.
                bool mergeReady = MergeDeadlineReady(b.MergeAt) && MergeDeadlineReady(sibling.MergeAt);
                if (mergeReady)
                {
                    if (!authoritativeHydrating[b.Owner] &&
                        IngestionRules.CanMerge(b.Mass,b.Position,sibling.Mass,sibling.Position))
                    {
                        Bodies[id].Mass = Math.Min(30000,b.Mass+sibling.Mass);
                        Bodies[j].Active = false;
                        AdjustAuthoritativeBallCount(b.Owner,-1);
                        ExtendMergeDeadlinesAfterMerge(b.Owner,id);
                        // SetScore changes the receiver immediately. Later
                        // siblings observe its new radius and live deadlines,
                        // while force already accumulated above is preserved.
                        b=Bodies[id]; r=b.Radius;
                    }
                    // Ready-but-not-near pairs receive no protected spring.
                    continue;
                }
                V2 offset=sibling.Position-b.Position; float distance=offset.Length;
                float gap=distance-r-sibling.Radius;
                // Main Move (0xb1afc) uses (2*gap-0.4)/radius along the
                // sibling offset. Protected siblings repel until a 0.2 gap;
                // qcore's older +0.4 spring attracts near-touching siblings
                // and must not be mixed into this main-scene path.
                if(gap<=.2f&&distance>.0001f) force+=offset/distance*((2*gap-.4f)/r);
            }
            return force;
        }
        private void MoveBodies()
        {
            if(Config.Interactions==InteractionSchedule.MainPerBallV1){MoveMainBodies(false);return;}
            for (int i = 0; i < Bodies.Length; i++) if (Bodies[i].Active)
            {
                if(IsTrainingTarget(Bodies[i].Owner))continue;
                // Native movement integrates steering twice per 40 ms tick.
                for(int half=0;half<2;half++)MoveBodyHalfStep(i);
                ApplyBodyDecay(i,PlayerMass[Bodies[i].Owner]);
            }
        }
        private void MoveBodyHalfStep(int id)
        {
            V2 separation=OwnSeparation(id);
            Body b=Bodies[id];
            // A self merge changes this same half step's radius and speed.
            float speed=Math.Min(9,1+13/(b.Radius+1));
            V2 offset=movementTargets[b.Owner]-b.Position;
            V2 desired=offset.Normalized*Math.Min(1,offset.Length/b.Radius)*(Math.Min(MovementPower(b.Owner),.7f)+.3f);
            b.Steering=desired;
            b.Velocity+=((desired+separation)*speed-b.Velocity)*.1f;
            V2 next=b.Position+b.Velocity*OfficialMoveDt;
            b.Position=Clamp(next,b.Radius*.5f);
            if(next.X!=b.Position.X)b.Velocity.X*=-.1f;
            if(next.Y!=b.Position.Y)b.Velocity.Y*=-.1f;
            if(b.Velocity.LengthSquared>=1f)b.LastVelocity=b.Velocity;
            Bodies[id]=b;
        }
        private void ApplyBodyDecay(int id,float ownerMass)
        {
            Body b=Bodies[id];
            if(Tick%25!=0||b.Mass<=10)return;
            if(Config.Decay==DecayPolicy.Legacy)
                b.Mass*=1-(.0023f+.0025f*Math.Max(0,ownerMass/6500-1));
            else if(ownerMass>IngestionRules.MinimumMassToEatSpore)
            {
                float otherMass=ownerMass-b.Mass;
                float decayed=b.Mass*(1-(.0023f+.0025f*Math.Max(0,ownerMass/6500-1)));
                b.Mass=Math.Max(decayed,IngestionRules.MinimumMassToEatSpore-otherMass);
            }
            Bodies[id]=b;
        }
        private void MoveSpores()
        {
            for(int i=Config.FoodCount;i<Pellets.Length;i++) if(Pellets[i].Active)
            {
                Pellets[i]=StepProjectile(Pellets[i],Config.FeedStopsAtBoundary);
            }
        }
        // Shared authority/prediction flight. New matches cancel only the
        // outward wall-normal velocity; legacy replay keeps native rebound.
        public static Pellet StepProjectile(Pellet pellet,bool stopAtBoundary=true)
        {
            if(!pellet.Active) return pellet;
            pellet.Previous=pellet.Position;
            pellet.Velocity*=OfficialProjectileDamping;
            V2 next=pellet.Position+pellet.Velocity*OfficialProjectileDt;
            float radius=IngestionRules.Radius(pellet.Mass)*.5f;
            V2 bounded=new V2(Math.Max(radius,Math.Min(250f-radius,next.X)),Math.Max(radius,Math.Min(250f-radius,next.Y)));
            if(next.X!=bounded.X) pellet.Velocity.X=stopAtBoundary?0:pellet.Velocity.X*-.1f;
            if(next.Y!=bounded.Y) pellet.Velocity.Y=stopAtBoundary?0:pellet.Velocity.Y*-.1f;
            pellet.Position=bounded;
            // Preserve the original Q20 magnitude stop gate, not a float
            // length threshold. Keep all arithmetic in its original order.
            if(!HasNativeMagnitude(pellet.Velocity)) pellet.Velocity=new V2();
            return pellet;
        }
        private void RebuildFoodGrid()
        { foodGrid.Clear(); for (int i = 0; i < Pellets.Length; i++) if (Pellets[i].Active) foodGrid.Insert(i, Pellets[i].Position); }
        private void EatFood()
        {
            bool changed = false, staticChanged = false;
            for (int i = 0; i < Bodies.Length; i++) if (Bodies[i].Active)
            {
                if(IsTrainingTarget(Bodies[i].Owner))continue;
                Body b = Bodies[i]; float r = b.Radius;
                int x0 = foodGrid.Cell(b.Position.X - r), x1 = foodGrid.Cell(b.Position.X + r);
                int y0 = foodGrid.Cell(b.Position.Y - r), y1 = foodGrid.Cell(b.Position.Y + r);
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                    for (int id = foodGrid.First(x, y); id >= 0; id = foodGrid.Next(id))
                        if (Pellets[id].Active && IngestionRules.CanEat(b.Mass,b.Position,Pellets[id].Mass,Pellets[id].Position))
                        { b.Mass = Math.Min(30000,b.Mass+Pellets[id].Mass); Pellets[id].Active = false; changed = true; if(id<Config.FoodCount) staticChanged=true; }
                Bodies[i] = b;
            }
            if (changed) FoodVersion++;
            if (staticChanged) StaticFoodVersion++;
        }
        private void ResolveBodies()
        {
            // Freeze the official player ball counts for this collision pass.
            // A same-team target with two balls must not become eligible for a
            // second candidate merely because the first candidate was removed
            // earlier in this tick.
            Array.Copy(fragmentCounts, collisionFragmentCounts, fragmentCounts.Length);
            for (int owner = 0; owner < Config.Players; owner++)
                if (authoritativeBallCountKnown[owner]) collisionFragmentCounts[owner] = AuthoritativeBallCounts[owner];

            // Same-owner merges already ran at the BallPlayer::Move boundary.
            // Keep this pass separate from Player::EatBall so a merged
            // fragment is never reconsidered as an enemy/team candidate in
            // the same traversal.
            ResolveCrossOwnerIngestion();
        }

        private void BuildBodyGrid(out float maxRadius)
        {
            bodyGrid.Clear(); maxRadius = 0;
            for (int i = 0; i < Bodies.Length; i++) if (Bodies[i].Active)
            {
                bodyGrid.Insert(i, Bodies[i].Position);
                maxRadius = Math.Max(maxRadius, Bodies[i].Radius);
            }
        }

        private void ExtendMergeDeadlinesAfterMerge(int owner, int receiver)
        {
            int start = owner * MatchConfig.MaxFragments;
            for (int sibling = start; sibling < start + MatchConfig.MaxFragments; sibling++)
            {
                if (!Bodies[sibling].Active) continue;
                Body body = Bodies[sibling];
                bool isReceiver = sibling == receiver;
                long increment = NativeMergeDelayMilliseconds(body.Mass,
                    isReceiver ? OfficialMergeDelayReceiverSecondsPerRadius : OfficialMergeDelaySiblingSecondsPerRadius);
                long cap = Tick * 40L + NativeMergeDelayMilliseconds(body.Mass, OfficialMergeDelayReceiverSecondsPerRadius);
                // Main Move uses min(old+increment, now+cap), not max.
                // This preserves the official cap while still extending a
                // sibling that was already inside a longer protection window.
                body.MergeAt = Math.Min(MergeDeadlineMilliseconds(body.MergeAt) + increment, cap) / 1000f;
                Bodies[sibling] = body;
            }
        }

        private void ResolveCrossOwnerIngestion()
        {
            float maxRadius; BuildBodyGrid(out maxRadius);
            for (int i = 0; i < Bodies.Length; i++) if (Bodies[i].Active)
            {
                Body a = Bodies[i]; float range = a.Radius + maxRadius;
                for (int y = bodyGrid.Cell(a.Position.Y - range); y <= bodyGrid.Cell(a.Position.Y + range); y++)
                for (int x = bodyGrid.Cell(a.Position.X - range); x <= bodyGrid.Cell(a.Position.X + range); x++)
                for (int j = bodyGrid.First(x, y); j >= 0; j = bodyGrid.Next(j))
                {
                    if (j <= i || !Bodies[i].Active || !Bodies[j].Active) continue;
                    // Keep the collision decision tied to the current body
                    // state when one receiver consumes several candidates.
                    a = Bodies[i];
                    Body b = Bodies[j];
                    // Player::render only submits different-owner candidates.
                    // Same-owner fragments can merge above, never be eaten here.
                    if (!IsCrossOwnerPair(a, b)) continue;
                    if (authoritativeHydrating[a.Owner] || authoritativeHydrating[b.Owner]) continue;
                    if (Elapsed < protectionUntil[a.Owner] || Elapsed < protectionUntil[b.Owner]) continue;
                    int big = a.Mass >= b.Mass ? i : j, small = big == i ? j : i;
                    int targetFragments = collisionFragmentCounts[Bodies[small].Owner];
                    if (!TeamRules.CanConsume(Config.Mode, Config.ExternalTeamId(Bodies[big].Owner), Config.ExternalTeamId(Bodies[small].Owner), targetFragments)) continue;
                    if (IngestionRules.CanEat(Bodies[big].Mass, Bodies[big].Position, Bodies[small].Mass, Bodies[small].Position))
                    {
                        ConsumeCrossOwnerBody(big,small);
                        // Native Player::render advances past an erased item in
                        // the target player's ball iterator. Same-team passes
                        // therefore consume at most the initial count minus
                        // one and always preserve the final fragment.
                        if (Config.Mode == GameMode.Teams &&
                            Config.ExternalTeamId(Bodies[big].Owner) != 0 &&
                            Config.ExternalTeamId(Bodies[big].Owner) == Config.ExternalTeamId(Bodies[small].Owner))
                            collisionFragmentCounts[Bodies[small].Owner] = Math.Max(0, targetFragments - 1);
                    }
                }
            }
        }
        private bool IsSameOwnerPair(Body a, Body b)
        {
            return a.Owner >= 0 && a.Owner < Config.Players &&
                b.Owner >= 0 && b.Owner < Config.Players && a.Owner == b.Owner;
        }
        private bool IsCrossOwnerPair(Body a, Body b)
        {
            return a.Owner >= 0 && a.Owner < Config.Players &&
                b.Owner >= 0 && b.Owner < Config.Players && a.Owner != b.Owner;
        }
        private int ActiveFragmentCount(int owner)
        {
            int count = 0;
            int start = owner * MatchConfig.MaxFragments;
            for (int i = start; i < start + MatchConfig.MaxFragments; i++) if (Bodies[i].Active) count++;
            return count;
        }
        private static bool IngestionOverlap(Body receiver,Body consumed)
        {
            return IngestionRules.Overlaps(receiver.Position,receiver.Radius,consumed.Position,consumed.Radius);
        }
        private void HitViruses()
        {
            for (int v = 0; v < Viruses.Length; v++) if(VirusActive[v])
                for (int i = 0; i < Bodies.Length; i++) if(Bodies[i].Active&&!IsTrainingTarget(Bodies[i].Owner))
                    if (IngestionRules.CanEat(Bodies[i].Mass,Bodies[i].Position,VirusMass[v],Viruses[v]))
                    {
                        Bodies[i].Mass=Math.Min(30000,Bodies[i].Mass+VirusMass[v]); VirusActive[v]=false;
                        BurstVirus(i);
                        break;
                    }
        }
        private void SpawnVirus(int slot)
        { Viruses[slot]=VirusPrevious[slot]=RandomPosition(8); VirusMass[slot]=100; VirusVelocity[slot]=new V2(); VirusActive[slot]=true; VirusGenerations[slot]=++worldEntityGeneration; }
        private void MoveViruses()
        {
            for(int v=0;v<Viruses.Length;v++) if(VirusActive[v])
            {
                VirusPrevious[v]=Viruses[v]; VirusVelocity[v]*=OfficialProjectileDamping;
                V2 next=Viruses[v]+VirusVelocity[v]*OfficialProjectileDt;
                float margin=IngestionRules.Radius(VirusMass[v])*.5f;
                V2 bounded=Clamp(next,margin);
                if(next.X!=bounded.X) VirusVelocity[v].X*=-.1f;
                if(next.Y!=bounded.Y) VirusVelocity[v].Y*=-.1f;
                Viruses[v]=bounded;
                if(!HasNativeMagnitude(VirusVelocity[v])) VirusVelocity[v]=new V2();
            }
        }
        private void FeedViruses()
        {
            // Cell::render queues every above-threshold feed, then executes breaks.
            int pending=0;
            EnsureVirusScratchCapacity();
            int count=0;
            for(int v=0;v<Viruses.Length;v++)if(VirusActive[v])
            {legacyWheelSlots[count]=v;legacyWheelGenerations[count++]=VirusGenerations[v];}
            for(int index=0;index<count;index++)
            {
                int v=legacyWheelSlots[index];
                if(!VirusActive[v]||VirusGenerations[v]!=legacyWheelGenerations[index])continue;
                for(int p=Config.FoodCount;p<Pellets.Length;p++) if(Pellets[p].Active&&IngestionRules.CanEat(VirusMass[v],Viruses[v],Pellets[p].Mass,Pellets[p].Position))
                {
                    V2 axis=Pellets[p].Velocity.Normalized;
                    VirusMass[v]=Math.Min(30000,VirusMass[v]+Pellets[p].Mass); Pellets[p].Active=false; FoodVersion++;
                    if(VirusMass[v]>200)
                    {
                        if(pending==wheelBreakSlots.Length)
                        {Array.Resize(ref wheelBreakSlots,pending*2);Array.Resize(ref wheelBreakAxes,pending*2);}
                        wheelBreakSlots[pending]=v; wheelBreakAxes[pending++]=axis;
                    }
                    else VirusVelocity[v]=axis*(IngestionRules.Radius(VirusMass[v])+7);
                }
            }
            for(int i=0;i<pending;i++) BreakWheel(wheelBreakSlots[i],wheelBreakAxes[i]);
        }
        private void BreakWheel(int parent,V2 axis)
        {
            int slot=FreeVirusSlot();
            if(slot<0) return;
            BreakWheelIntoSlot(parent,axis,slot);
        }
        private void BreakWheelIntoSlot(int parent,V2 axis,int slot)
        {
            if(axis.LengthSquared==0) axis=VirusVelocity[parent].Normalized;
            VirusMass[parent]*=.5f; float radius=IngestionRules.Radius(VirusMass[parent]);
            VirusActive[slot]=true; VirusMass[slot]=VirusMass[parent];
            VirusGenerations[slot]=++worldEntityGeneration;
            Viruses[slot]=VirusPrevious[slot]=Clamp(Viruses[parent]+axis*radius,radius*.5f);
            VirusVelocity[slot]=axis*((radius+7)*3.5f);
        }
        private void BurstVirus(int id)
        {
            Body mother=Bodies[id]; int count=0;
            for(int i=mother.Owner*16;i<(mother.Owner+1)*16;i++) if(Bodies[i].Active) count++;
            int pieces=Math.Min(Math.Min((int)(mother.Mass/20),10),17-count);
            if(pieces<2) return;
            float childMass=Math.Min(mother.Mass/pieces,50); mother.Mass-=childMass*(pieces-1);
            mother.MergeAt=NativeMergeDeadline(mother.Mass,OfficialSplitProtectionSecondsPerRadius); Bodies[id]=mother;
            LowerMainMinimumBodyMass(mother.Owner,Math.Min(mother.Mass,childMass));
            double stepDegrees=360d/(pieces-1);
            for(int n=0;n<pieces-1;n++)
            {
                int slot=FreeSlot(mother.Owner); if(slot<0) break;
                double angle=n*stepDegrees*Math.PI/180; V2 axis=new V2((float)Math.Cos(angle),(float)Math.Sin(angle));
                Body child=new Body {Active=true,Owner=mother.Owner,ExternalId=-1,Mass=childMass,Generation=++generation,LastVelocity=axis,OrderKey=AllocateBallOrderKey()};
                child.Position=child.Previous=Clamp(mother.Position+axis*mother.Radius,child.Radius*.5f);
                child.Velocity=axis*(56+8*child.Radius);
                child.MergeAt=NativeMergeDeadline(child.Mass,OfficialSplitProtectionSecondsPerRadius);
                Bodies[slot]=child;
                AdjustAuthoritativeBallCount(mother.Owner, 1);
            }
        }
    }
}
