using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Ball.Domain
{
    // Explicit binary field order; no reflection, JSON or quantized view state.
    // Format changes require a revision. Float values retain their IEEE bits.
    public static class SimulationStateCodec
    {
        public const int FormatRevision = 1;
        public const int MaxBaselineBytes = 16 * 1024 * 1024;
        public const int MaxRandomOperations = 2 * 1024 * 1024;
        private const uint BaselineMagic = 0x31425243, FrameMagic = 0x31465243;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly byte[] VersionBytes = Utf8.GetBytes(MatchSimulation.ReplayRulesVersion);
        private static readonly byte[] LegacyVersionBytes = Utf8.GetBytes(MatchSimulation.SimulationVersion);
        private static readonly byte[] LegacyRespawnVersionBytes = Utf8.GetBytes(MatchSimulation.LegacyRespawnRulesVersion);
        private static readonly byte[] FeedStopVersionBytes = Utf8.GetBytes(MatchSimulation.FeedStopSimulationVersion);
        private const string HumanSupportSuffix = "-humanfeed";
        private const string HumanGrowthSuffix = "-humanfeed-cycle1";
        private const string IndependentBotsSuffix = "-independentbots1", VirusCountPrefix = "-viruses";
        private const string TeamBotsPrefix="-teambots1-";
        private const string DynamicFeedSuffix = "-dynamicfeeds1";
        private const string VirusPoolSuffix = "-viruspool1";
        private const string InteractionsSuffix = "-interactions1", DecayFloorSuffix = "-decayfloor1";
        private const string TrainingTargetsSuffix = "-trainingtargets1";
        public static byte[] Digest(byte[] bytes) { using (var sha = SHA256.Create()) return sha.ComputeHash(bytes); }
        internal static void RequireDigest(byte[] digest)
        { if (digest == null || digest.Length != 32) throw new ArgumentException("A SHA256 digest is required"); }
        internal static bool Same(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int different = 0; for (int i = 0; i < a.Length; i++) different |= a[i] ^ b[i];
            return different == 0;
        }
        public static byte[] ConfigurationFingerprint(MatchConfig config)
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream, Utf8, true))
            { WriteConfiguration(w, config); w.Flush(); return Digest(stream.ToArray()); }
        }
        internal static void WriteConfiguration(BinaryWriter w, MatchConfig c)
        {
            w.Write(FormatRevision); w.Write(MatchSimulation.PhysicsRevision); w.Write(MatchSimulation.AIStateRevision);
            var version = c.FeedStopsAtBoundary ? (c.RespawnProtectionTicks==50?FeedStopVersionBytes:VersionBytes) :
                (c.RespawnProtectionTicks==50?LegacyVersionBytes:LegacyRespawnVersionBytes);
            // Preserve byte-identical legacy configuration fingerprints. The
            // additive rule tag selects the new authority/local bot policy;
            // it changes neither player physics nor the frame wire format.
            if(c.HumanTeammateSupport) version=Utf8.GetBytes(Utf8.GetString(version)+
                (c.HumanSupportGrowthCycle?HumanGrowthSuffix:HumanSupportSuffix));
            if(c.IndependentBotTeams)version=Utf8.GetBytes(Utf8.GetString(version)+IndependentBotsSuffix);
            if(c.AIDifficulty!=BotDifficulty.Legacy)version=Utf8.GetBytes(Utf8.GetString(version)+TeamBotsPrefix+((int)c.AIDifficulty).ToString(System.Globalization.CultureInfo.InvariantCulture));
            if(c.DynamicFeedExpansion)version=Utf8.GetBytes(Utf8.GetString(version)+DynamicFeedSuffix);
            if(c.VirusCapacity==VirusCapacityPolicy.ExpandBlocks64V1)version=Utf8.GetBytes(Utf8.GetString(version)+VirusPoolSuffix);
            if(c.MinimumViruses!=8)version=Utf8.GetBytes(Utf8.GetString(version)+VirusCountPrefix+c.MinimumViruses.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if(c.TrainingTargets)version=Utf8.GetBytes(Utf8.GetString(version)+TrainingTargetsSuffix);
            if(c.Interactions==InteractionSchedule.MainPerBallV1)version=Utf8.GetBytes(Utf8.GetString(version)+InteractionsSuffix);
            if(c.Decay==DecayPolicy.SporeFloor30)version=Utf8.GetBytes(Utf8.GetString(version)+DecayFloorSuffix);
            w.Write(version.Length); w.Write(version); w.Write(MatchConfig.Step);
            w.Write((int)c.Mode); w.Write(c.Players); w.Write(c.FoodCount); w.Write(c.Seed);
            w.Write(c.Duration); w.Write(c.WorldSize); w.Write(c.PlayerStartMass); w.Write(c.UniformStartMass); w.Write(c.TeamCount);
            for (int i = 0; i < c.Players; i++)
            { w.Write(c.PlayerIds[i]); w.Write(c.TeamId(i)); w.Write(c.ExternalTeamId(i)); }
            w.Write(c.SceneRoster != null);
            if (c.SceneRoster == null) return;
            w.Write(c.SceneRoster.Players.Length);
            foreach (var p in c.SceneRoster.Players)
            { w.Write(p.Id); w.Write(p.BallCount); w.Write(p.TeamId); w.Write(p.X); w.Write(p.Y); w.Write(p.Score); }
            w.Write(c.SceneRoster.Balls.Length);
            foreach (var b in c.SceneRoster.Balls)
            { w.Write(b.Id); w.Write(b.UserId); w.Write(b.X); w.Write(b.Y); w.Write(b.Score); }
        }
        private static MatchConfig ReadConfiguration(BinaryReader r)
        {
            if (r.ReadInt32() != FormatRevision || r.ReadInt32() != MatchSimulation.PhysicsRevision ||
                r.ReadInt32() != MatchSimulation.AIStateRevision) throw new InvalidDataException("Unsupported replay rules");
            string rules = ReadString(r);
            bool decayFloor=rules.EndsWith(DecayFloorSuffix,StringComparison.Ordinal);
            if(decayFloor)rules=rules.Substring(0,rules.Length-DecayFloorSuffix.Length);
            bool mainInteractions=rules.EndsWith(InteractionsSuffix,StringComparison.Ordinal);
            if(mainInteractions)rules=rules.Substring(0,rules.Length-InteractionsSuffix.Length);
            bool trainingTargets=rules.EndsWith(TrainingTargetsSuffix,StringComparison.Ordinal);
            if(trainingTargets)rules=rules.Substring(0,rules.Length-TrainingTargetsSuffix.Length);
            int minimumViruses=8,virusAt=rules.LastIndexOf(VirusCountPrefix,StringComparison.Ordinal);
            if(virusAt>=0)
            {
                if(!int.TryParse(rules.Substring(virusAt+VirusCountPrefix.Length),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out minimumViruses)||minimumViruses<0||minimumViruses>64)
                    throw new InvalidDataException("Unsupported virus population rule");
                rules=rules.Substring(0,virusAt);
            }
            bool virusPool=rules.EndsWith(VirusPoolSuffix,StringComparison.Ordinal);
            if(virusPool)rules=rules.Substring(0,rules.Length-VirusPoolSuffix.Length);
            bool dynamicFeeds=rules.EndsWith(DynamicFeedSuffix,StringComparison.Ordinal);
            if(dynamicFeeds)rules=rules.Substring(0,rules.Length-DynamicFeedSuffix.Length);
            int difficulty=0,botAt=rules.LastIndexOf(TeamBotsPrefix,StringComparison.Ordinal);
            if(botAt>=0)
            {
                if(!int.TryParse(rules.Substring(botAt+TeamBotsPrefix.Length),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out difficulty)||difficulty<1||difficulty>3)
                    throw new InvalidDataException("Unsupported team AI policy");
                rules=rules.Substring(0,botAt);
            }
            bool independentBots=rules.EndsWith(IndependentBotsSuffix,StringComparison.Ordinal);
            if(independentBots)rules=rules.Substring(0,rules.Length-IndependentBotsSuffix.Length);
            bool growthCycle=rules.EndsWith(HumanGrowthSuffix,StringComparison.Ordinal);
            bool humanSupport=growthCycle||rules.EndsWith(HumanSupportSuffix,StringComparison.Ordinal);
            if(humanSupport)rules=rules.Substring(0,rules.Length-(growthCycle?HumanGrowthSuffix.Length:HumanSupportSuffix.Length));
            if ((rules != MatchSimulation.ReplayRulesVersion && rules != MatchSimulation.SimulationVersion &&
                rules != MatchSimulation.LegacyRespawnRulesVersion && rules != MatchSimulation.FeedStopSimulationVersion) ||
                ReadFloat(r) != MatchConfig.Step) throw new InvalidDataException("Unsupported replay rules");
            int mode = r.ReadInt32(), players = r.ReadInt32(), food = r.ReadInt32(), seed = r.ReadInt32();
            if (mode < 0 || mode > (int)GameMode.Practice || players < 1 || players > 64 || food < 0 || food > 10000)
                throw new InvalidDataException("Invalid replay configuration");
            float duration = ReadFloat(r), world = ReadFloat(r), startMass = ReadFloat(r);
            bool uniform = ReadBool(r); int teams = r.ReadInt32();
            var ids = new int[players]; var compact = new int[players]; var external = new int[players];
            for (int i = 0; i < players; i++)
            { ids[i] = r.ReadInt32(); compact[i] = r.ReadInt32(); external[i] = r.ReadInt32(); }
            bool defaults = true;
            for (int i = 0; i < players; i++) defaults &= external[i] == i / TeamRules.MaxMembersPerTeam + 1;
            SceneRoster roster = null;
            if (ReadBool(r))
            {
                ReadCount(r, players); var ps = new PlayerRecord[players];
                for (int i = 0; i < ps.Length; i++) ps[i] = new PlayerRecord(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                int count = ReadLength(r, players * MatchConfig.MaxFragments); var bs = new BallRecord[count];
                for (int i = 0; i < count; i++) bs[i] = new BallRecord(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                roster = new SceneRoster(ps, bs);
            }
            bool teamMode = mode == (int)GameMode.Teams;
            var result = new MatchConfig((GameMode)mode, seed, duration, players, food, startMass,
                teamMode && (!defaults || roster != null) ? external : null, roster, uniform,
                teamMode && (players > TeamRules.TeamCount * TeamRules.MaxMembersPerTeam || teams > TeamRules.TeamCount),
                rules == MatchSimulation.SimulationVersion || rules == MatchSimulation.FeedStopSimulationVersion ? 2 : 3,
                rules == MatchSimulation.ReplayRulesVersion || rules == MatchSimulation.FeedStopSimulationVersion,humanSupport,growthCycle,independentBots,minimumViruses,(BotDifficulty)difficulty,dynamicFeeds,
                trainingTargets:trainingTargets,
                interactions:mainInteractions?InteractionSchedule.MainPerBallV1:InteractionSchedule.LegacyGlobal,
                decay:decayFloor?DecayPolicy.SporeFloor30:DecayPolicy.Legacy,
                virusCapacity:virusPool?VirusCapacityPolicy.ExpandBlocks64V1:VirusCapacityPolicy.Legacy64);
            if (result.Players != players || result.WorldSize != world || result.TeamCount != teams)
                throw new InvalidDataException("Replay configuration does not reconstruct exactly");
            for (int i = 0; i < players; i++) if (result.PlayerIds[i] != ids[i] || result.TeamId(i) != compact[i] || result.ExternalTeamId(i) != external[i])
                throw new InvalidDataException("Replay roster does not reconstruct exactly");
            return result;
        }
        internal static SimulationBaseline CaptureBaseline(MatchSimulation sim, uint epoch, uint baseline)
        {
            if (sim == null || epoch == 0 || baseline == 0) throw new ArgumentException("Invalid replay baseline identity");
            using (var hash = new ReplayStateHasher())
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream, Utf8, true))
            {
                byte[] stateHash = hash.Hash(sim);
                w.Write(BaselineMagic); w.Write(epoch); w.Write(baseline); WriteConfiguration(w, sim.Config);
                w.Write(stateHash); sim.WriteReplayState(w, null); w.Flush();
                if (stream.Length > MaxBaselineBytes) throw new InvalidDataException("Replay baseline byte limit exceeded");
                return new SimulationBaseline(stream.ToArray(), epoch, baseline, sim.Tick, ConfigurationFingerprint(sim.Config), stateHash);
            }
        }
        public static SimulationBaseline DecodeBaseline(byte[] bytes)
        {
            uint epoch, baseline; MatchConfig config; MatchSimulationCheckpoint state; byte[] hash;
            ReadBaseline(bytes, out epoch, out baseline, out config, out state, out hash);
            // Semantic and hash validation uses a disposable candidate, never a live world.
            RestoreValidated(config, state, hash);
            return new SimulationBaseline((byte[])bytes.Clone(), epoch, baseline, state.Tick, ConfigurationFingerprint(config), hash);
        }
        internal static MatchSimulation RestoreBaseline(byte[] bytes)
        {
            uint epoch, baseline; MatchConfig config; MatchSimulationCheckpoint state; byte[] hash;
            ReadBaseline(bytes, out epoch, out baseline, out config, out state, out hash);
            return RestoreValidated(config, state, hash);
        }
        private static MatchSimulation RestoreValidated(MatchConfig config, MatchSimulationCheckpoint checkpoint, byte[] expected)
        {
            using (var beforeRestore = new ReplayStateHasher())
                if (!Same(beforeRestore.Hash(config, checkpoint), expected))
                    throw new InvalidDataException("Replay encoded checkpoint hash mismatch");
            var candidate = new MatchSimulation(config);
            candidate.RestoreCheckpoint(checkpoint);
            using (var hash = new ReplayStateHasher())
                if (!Same(hash.Hash(candidate), expected)) throw new InvalidDataException("Replay baseline physics hash mismatch");
            return candidate;
        }
        private static void ReadBaseline(byte[] bytes, out uint epoch, out uint baseline, out MatchConfig config,
            out MatchSimulationCheckpoint state, out byte[] hash)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > MaxBaselineBytes) throw new InvalidDataException("Replay baseline byte limit");
            try
            {
                using (var stream = new MemoryStream(bytes, false))
                using (var r = new BinaryReader(stream, Utf8, true))
                {
                    if (r.ReadUInt32() != BaselineMagic) throw new InvalidDataException("Invalid replay baseline format");
                    epoch = r.ReadUInt32(); baseline = r.ReadUInt32();
                    if (epoch == 0 || baseline == 0) throw new InvalidDataException("Invalid replay baseline identity");
                    config = ReadConfiguration(r); hash = ReadBytes(r, 32);
                    state = ReadState(r, config);
                    if (stream.Position != stream.Length) throw new InvalidDataException("Trailing replay baseline bytes");
                    ValidateState(state, config);
                }
            }
            catch (EndOfStreamException e) { throw new InvalidDataException("Truncated replay baseline", e); }
        }
        private static MatchSimulationCheckpoint ReadState(BinaryReader r, MatchConfig config)
        {
            int n = config.Players, t = config.TeamCount, b = n * MatchConfig.MaxFragments;
            var c = new MatchSimulationCheckpoint();
            c.InteractionSchedule=(int)config.Interactions;c.DecayPolicy=(int)config.Decay;
            c.VirusCapacityPolicy=config.VirusCapacity==VirusCapacityPolicy.Legacy64?(int?)null:(int)config.VirusCapacity;
            c.HumanTeammateSupport = config.HumanTeammateSupport;
            c.HumanSupportGrowthCycle = config.HumanSupportGrowthCycle;
            c.IndependentBotTeams = config.IndependentBotTeams;c.MinimumViruses = config.MinimumViruses;
            c.AIDifficulty=config.AIDifficulty==BotDifficulty.Legacy?(int?)null:(int)config.AIDifficulty;
            c.PhysicsRevision = r.ReadInt32();
            c.Tick = r.ReadInt32();
            c.FoodVersion = r.ReadInt32();
            c.StaticFoodVersion = r.ReadInt32();
            c.Phase = r.ReadInt32();
            c.Peak = ReadFloat(r);
            c.Generation = r.ReadInt32();
            c.WorldEntityGeneration = r.ReadInt32();
            c.Bodies = ReadBodies(r, b);
            c.Pellets = ReadPellets(r, config.FoodCount, MatchSimulation.MaxNetworkDynamicFeedSlots);
            int virusCapacity=ReadLength(r,VirusCapacityRules.GetCapacityLimit(config.VirusCapacity));
            if(!VirusCapacityRules.IsValidCapacity(config.VirusCapacity,virusCapacity))
                throw new InvalidDataException("Replay virus capacity differs from its policy");
            c.Viruses=new V2[virusCapacity];
            for(int slot=0;slot<virusCapacity;slot++)c.Viruses[slot]=ReadVector(r);
            c.VirusPrevious = ReadVectors(r, virusCapacity);
            c.VirusVelocity = ReadVectors(r, virusCapacity);
            c.VirusMass = ReadFloats(r, virusCapacity);
            c.VirusActive = ReadBools(r, virusCapacity);
            c.VirusGenerations = ReadInts(r, virusCapacity);
            c.PlayerMass = ReadFloats(r, n);
            c.TeamMass = ReadFloats(r, t);
            c.TeamCenters = ReadVectors(r, t);
            c.AuthoritativeBallCounts = ReadInts(r, n);
            c.SpawnVersions = ReadInts(r, n);
            c.Directions = ReadVectors(r, n);
            c.Centers = ReadVectors(r, n);
            c.MovementTargets = ReadVectors(r, n);
            c.HumanControlled = ReadBools(r, n);
            c.AuthoritativeBallCountKnown = ReadBools(r, n);
            c.AuthoritativeHydrating = ReadBools(r, n);
            c.RespawnAt = ReadFloats(r, n);
            c.ProtectionUntil = ReadFloats(r, n);
            c.FeedAt = ReadFloats(r, n);
            c.FragmentCounts = ReadInts(r, n);
            c.CollisionFragmentCounts = ReadInts(r, n);
            c.AIStateRevision = r.ReadInt32(); c.AITargets = ReadInts(r, b); c.AITargetGenerations = ReadInts(r, b);
            c.AIActionAt = ReadFloats(r, n); c.AIIntents = new BotIntent[n]; ReadCount(r, n);
            for (int i = 0; i < n; i++) c.AIIntents[i] = (BotIntent)r.ReadInt32();
            c.AISplitActions = r.ReadInt32(); c.AISupportFeeds = r.ReadInt32();
            if(config.HumanSupportGrowthCycle)
            {
                ReadCount(r,n); c.AISupportPhases=new BotSupportPhase[n];
                for(int i=0;i<n;i++) c.AISupportPhases[i]=(BotSupportPhase)r.ReadInt32();
            }
            if(config.AIDifficulty!=BotDifficulty.Legacy)ReadBotPlans(r,c,n,t*2);
            c.RandomOperations = ReadBytes(r, ReadLength(r, MaxRandomOperations));
            c.Result = ReadResult(r);
            c.PlayerBodyIngestions = ReadInts(r, n); c.PlayerEliminations = ReadInts(r, n); c.PlayerAliveTicks = ReadInts(r, n);
            byte complete = r.ReadByte(); if (complete > 2) throw new InvalidDataException("Invalid statistics marker");
            c.PlayerStatisticsComplete = complete == 0 ? (bool?)null : complete == 2;
            if(config.Interactions==InteractionSchedule.MainPerBallV1)c.NextBallOrderKey=ReadBallOrder(r,c.Bodies);
            if(r.BaseStream.Position<r.BaseStream.Length)c.NativePowerRaw=ReadNativePower(r,n,c.HumanControlled);
            return c;
        }
        internal static void WriteCheckpointState(BinaryWriter w, MatchSimulationCheckpoint c, ReplayRandomDigest randomDigest)
        {
            w.Write(c.PhysicsRevision);
            w.Write(c.Tick);
            w.Write(c.FoodVersion);
            w.Write(c.StaticFoodVersion);
            w.Write(c.Phase);
            w.Write(c.Peak);
            w.Write(c.Generation);
            w.Write(c.WorldEntityGeneration);
            SimulationStateCodec.WriteBodies(w, c.Bodies);
            SimulationStateCodec.WritePellets(w, c.Pellets);
            SimulationStateCodec.WriteVectors(w, c.Viruses);
            SimulationStateCodec.WriteVectors(w, c.VirusPrevious);
            SimulationStateCodec.WriteVectors(w, c.VirusVelocity);
            SimulationStateCodec.WriteFloats(w, c.VirusMass);
            SimulationStateCodec.WriteBools(w, c.VirusActive);
            SimulationStateCodec.WriteInts(w, c.VirusGenerations);
            SimulationStateCodec.WriteFloats(w, c.PlayerMass);
            SimulationStateCodec.WriteFloats(w, c.TeamMass);
            SimulationStateCodec.WriteVectors(w, c.TeamCenters);
            SimulationStateCodec.WriteInts(w, c.AuthoritativeBallCounts);
            SimulationStateCodec.WriteInts(w, c.SpawnVersions);
            SimulationStateCodec.WriteVectors(w, c.Directions);
            SimulationStateCodec.WriteVectors(w, c.Centers);
            SimulationStateCodec.WriteVectors(w, c.MovementTargets);
            SimulationStateCodec.WriteBools(w, c.HumanControlled);
            SimulationStateCodec.WriteBools(w, c.AuthoritativeBallCountKnown);
            SimulationStateCodec.WriteBools(w, c.AuthoritativeHydrating);
            SimulationStateCodec.WriteFloats(w, c.RespawnAt);
            SimulationStateCodec.WriteFloats(w, c.ProtectionUntil);
            SimulationStateCodec.WriteFloats(w, c.FeedAt);
            SimulationStateCodec.WriteInts(w, c.FragmentCounts);
            SimulationStateCodec.WriteInts(w, c.CollisionFragmentCounts);
            w.Write(c.AIStateRevision); WriteInts(w, c.AITargets); WriteInts(w, c.AITargetGenerations);
            WriteFloats(w, c.AIActionAt); w.Write(c.AIIntents.Length);
            foreach (BotIntent intent in c.AIIntents) w.Write((int)intent);
            w.Write(c.AISplitActions); w.Write(c.AISupportFeeds);
            if(c.HumanSupportGrowthCycle==true)
            {
                w.Write(c.AISupportPhases.Length);
                foreach(var phase in c.AISupportPhases) w.Write((int)phase);
            }
            if((c.AIDifficulty??0)!=0)WriteBotPlans(w,c.BotPlans,c.BotTeamPlans,c.AIFoodGoals,c.AIRecoveries,c.AIHarvests,c.AITeamTransfers);
            randomDigest.Write(w, c.RandomOperations, c.RandomOperations);
            w.Write(c.Result != null);
            if (c.Result != null)
            {
                w.Write((int)c.Result.Mode); w.Write(c.Result.Score); w.Write(c.Result.TeamScore); w.Write(c.Result.PeakMass); w.Write(c.Result.Elapsed);
                w.Write(c.Result.Rank); w.Write(c.Result.WinnerTeam); w.Write(c.Result.Abandoned);
            }
            WriteInts(w, c.PlayerBodyIngestions); WriteInts(w, c.PlayerEliminations); WriteInts(w, c.PlayerAliveTicks);
            w.Write((byte)(c.PlayerStatisticsComplete == null ? 0 : c.PlayerStatisticsComplete.Value ? 2 : 1));
            if((c.InteractionSchedule??0)==(int)InteractionSchedule.MainPerBallV1)WriteBallOrder(w,c.Bodies,c.NextBallOrderKey);
            WriteNativePower(w,c.NativePowerRaw,c.Directions.Length,c.HumanControlled);
        }
        private const uint NativePowerTag=0x3154534e;
        internal static bool HasNativePower(int[] powers)
        {
            if(powers!=null)foreach(int power in powers)if(power>=0)return true;
            return false;
        }
        internal static bool ValidateNativePower(int[] powers,int players,bool[] humans)
        {
            if(powers==null)return false;
            if(powers.Length!=players||humans==null||humans.Length!=players)
                throw new InvalidDataException("Invalid native steering state layout");
            bool present=false;
            for(int owner=0;owner<players;owner++)
            {
                int power=powers[owner];
                if(!NativeSteeringRules.IsValidPowerRaw(power)||(!humans[owner]&&power>=0))
                    throw new InvalidDataException("Invalid native steering state power");
                present|=power>=0;
            }
            return present;
        }
        internal static void WriteNativePower(BinaryWriter w,int[] powers,int players,bool[] humans)
        {
            if(!ValidateNativePower(powers,players,humans))return;
            w.Write(NativePowerTag);w.Write(1);WriteInts(w,powers);
        }
        private static int[] ReadNativePower(BinaryReader r,int players,bool[] humans)
        {
            if(r.ReadUInt32()!=NativePowerTag||r.ReadInt32()!=1)
                throw new InvalidDataException("Unsupported native steering state trailer");
            int[] powers=ReadInts(r,players);
            if(!ValidateNativePower(powers,players,humans))throw new InvalidDataException("Noncanonical all-raw native steering trailer");
            return powers;
        }
        private static void ValidateState(MatchSimulationCheckpoint c, MatchConfig config)
        {
            if(c.NativePowerRaw!=null&&!ValidateNativePower(c.NativePowerRaw,config.Players,c.HumanControlled))
                throw new InvalidDataException("Noncanonical native steering state");
            if((c.InteractionSchedule??0)!=(int)config.Interactions||(c.DecayPolicy??0)!=(int)config.Decay)
                throw new InvalidDataException("Replay physics policies differ from configuration");
            if((c.VirusCapacityPolicy??0)!=(int)config.VirusCapacity)
                throw new InvalidDataException("Replay virus capacity policy differs from configuration");
            try { VirusCapacityRules.ValidateCheckpoint(c); }
            catch(ArgumentException e) { throw new InvalidDataException("Invalid replay virus pool",e); }
            if(config.Interactions==InteractionSchedule.MainPerBallV1)ValidateBallOrder(c.Bodies,c.NextBallOrderKey);
            if (c.PhysicsRevision != MatchSimulation.PhysicsRevision || c.AIStateRevision != MatchSimulation.AIStateRevision ||
                c.Tick < 0 || c.FoodVersion < 0 || c.StaticFoodVersion < 0 || c.Phase < 0 || c.Phase > (int)MatchPhase.Finished ||
                c.Peak < 0 || c.Generation < 0 || c.WorldEntityGeneration < 0 || c.PlayerStatisticsComplete == null)
                throw new InvalidDataException("Invalid complete replay state");
            foreach (byte op in c.RandomOperations) if (op > 1) throw new InvalidDataException("Invalid replay random operation");
            foreach (var body in c.Bodies)
                if (body.Owner < 0 || body.Owner >= config.Players || body.ExternalId < -1 || body.Mass < 0 || body.MergeAt < 0 ||
                    body.Generation < 0 || body.Generation > c.Generation || (body.Active && (body.Generation == 0 || body.Mass <= 0)))
                    throw new InvalidDataException("Invalid replay body");
            foreach (var pellet in c.Pellets)
                if (pellet.Mass < 0 || pellet.Color < 0 || pellet.SpawnTick < -1 || pellet.SpawnTick > c.Tick ||
                    pellet.LifeGeneration < 0 || pellet.LifeGeneration > c.WorldEntityGeneration || (pellet.Active && (pellet.Mass <= 0 || pellet.LifeGeneration == 0)))
                    throw new InvalidDataException("Invalid replay pellet");
            for (int i = 0; i < c.VirusMass.Length; i++)
                if (c.VirusMass[i] < 0 || c.VirusGenerations[i] < 0 || c.VirusGenerations[i] > c.WorldEntityGeneration ||
                    (c.VirusActive[i] && (c.VirusMass[i] <= 0 || c.VirusGenerations[i] == 0)))
                    throw new InvalidDataException("Invalid replay virus");
            for (int i = 0; i < config.Players; i++)
                if (c.PlayerMass[i] < 0 || c.AuthoritativeBallCounts[i] < 0 || c.AuthoritativeBallCounts[i] > MatchConfig.MaxFragments ||
                    c.SpawnVersions[i] < 0 || c.RespawnAt[i] < -1 || c.ProtectionUntil[i] < 0 || c.FeedAt[i] < 0 ||
                    c.FragmentCounts[i] < 0 || c.FragmentCounts[i] > MatchConfig.MaxFragments ||
                    c.CollisionFragmentCounts[i] < 0 || c.CollisionFragmentCounts[i] > MatchConfig.MaxFragments)
                    throw new InvalidDataException("Invalid replay player");
            foreach (float value in c.TeamMass) if (value < 0) throw new InvalidDataException("Invalid replay team mass");
            if (c.Result != null && ((int)c.Result.Mode != (int)config.Mode || c.Result.Score < 0 || c.Result.TeamScore < 0 ||
                c.Result.PeakMass < 0 || c.Result.Elapsed < 0 || c.Result.Rank < 1 || c.Result.Rank > config.Players ||
                (config.Mode == GameMode.Teams ? c.Result.WinnerTeam < 0 || c.Result.WinnerTeam >= config.TeamCount : c.Result.WinnerTeam != -1)))
                throw new InvalidDataException("Invalid replay result");
        }
        internal static byte[] EncodeFrame(SimulationFrame frame)
        {
            using (var stream = new MemoryStream(checked(124 + 40 * frame.PlayerCount)))
            using (var w = new BinaryWriter(stream, Utf8, true))
            {
                bool clicks=false,fast=false,native=false;
                foreach(var command in frame.CommandsValue){clicks|=command.FeedClick;fast|=command.FastHeldFeed;native|=command.HasNativeSteering;}
                w.Write(FrameMagic); w.Write(native?4:fast?3:clicks?2:FormatRevision); w.Write(frame.Epoch); w.Write(frame.BaselineId);
                w.Write(frame.BeforeTick); w.Write(frame.AfterTick); w.Write(frame.ConfigurationValue); w.Write(frame.BeforeValue); w.Write(frame.AfterValue);
                w.Write(frame.PlayerCount);
                for (int i = 0; i < frame.PlayerCount; i++)
                {
                    var c = frame.CommandsValue[i]; WriteVector(w, c.Direction); w.Write(c.Split); w.Write(c.Feed); w.Write(c.HasSplitDirection);
                    WriteVector(w, c.SplitDirection); w.Write(c.KeepLastDirection); w.Write(c.CenteredFeed); w.Write(c.TargetRelativeFeed); w.Write(c.SplitRatio);
                    if(clicks||fast||native){w.Write(c.FeedClick);WriteVector(w,c.FeedClickDirection);w.Write(c.FeedClickMilliseconds);}
                    if(fast||native)w.Write(c.FastHeldFeed);
                    w.Write(frame.HumanValue[i]); w.Write(frame.ControlResetValue[i]); var id = frame.IdentitiesValue[i];
                    w.Write(id.SessionGeneration); w.Write(id.ControlSequence); w.Write(id.ActionSequence);
                }
                if(native)foreach(var c in frame.CommandsValue)
                { w.Write(c.HasNativeSteering);if(c.HasNativeSteering){w.Write(c.NativeWay);w.Write(c.NativePower);} }
                w.Flush(); return clicks||fast||native?stream.ToArray():stream.GetBuffer();
            }
        }
        internal static SimulationFrame DecodeFrame(byte[] bytes)
        {
            if (bytes == null || bytes.Length > 8192) throw new InvalidDataException("Replay frame byte limit");
            try
            {
                using (var stream = new MemoryStream(bytes, false))
                using (var r = new BinaryReader(stream, Utf8, true))
                {
                    if (r.ReadUInt32() != FrameMagic) throw new InvalidDataException("Invalid replay frame format");
                    int format=r.ReadInt32();if(format!=FormatRevision&&format!=2&&format!=3&&format!=4)throw new InvalidDataException("Invalid replay frame format");
                    uint epoch = r.ReadUInt32(), baseline = r.ReadUInt32(); int beforeTick = r.ReadInt32(), afterTick = r.ReadInt32();
                    if (beforeTick < 0 || beforeTick == int.MaxValue || afterTick != beforeTick + 1) throw new InvalidDataException("Non-contiguous replay frame");
                    byte[] config = ReadBytes(r, 32), before = ReadBytes(r, 32), after = ReadBytes(r, 32);
                    int n = ReadLength(r, 64); var commands = new PlayerCommand[n]; var humans = new bool[n]; var resets = new bool[n]; var identities = new SimulationInputIdentity[n];
                    for (int i = 0; i < n; i++)
                    {
                        commands[i] = new PlayerCommand { Direction = ReadVector(r), Split = ReadBool(r), Feed = ReadBool(r), HasSplitDirection = ReadBool(r),
                            SplitDirection = ReadVector(r), KeepLastDirection = ReadBool(r), CenteredFeed = ReadBool(r), TargetRelativeFeed = ReadBool(r), SplitRatio = ReadFloat(r) };
                        if(format>=2){commands[i].FeedClick=ReadBool(r);commands[i].FeedClickDirection=ReadVector(r);commands[i].FeedClickMilliseconds=r.ReadInt64();}
                        if(format>=3)commands[i].FastHeldFeed=ReadBool(r);
                        humans[i] = ReadBool(r); resets[i] = ReadBool(r); identities[i] = new SimulationInputIdentity(r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32());
                    }
                    if(format>=4)
                    {
                        bool native=false;
                        for(int i=0;i<n;i++)
                        {
                            commands[i].HasNativeSteering=ReadBool(r);
                            if(commands[i].HasNativeSteering)
                            {
                                native=true;commands[i].NativeWay=r.ReadInt32();commands[i].NativePower=r.ReadInt32();
                                try { NativeSteeringRules.ValidateCommand(commands[i]); }
                                catch(ArgumentException e) { throw new InvalidDataException("Invalid replay native steering",e); }
                            }
                        }
                        if(!native)throw new InvalidDataException("Noncanonical native steering frame");
                    }
                    if (stream.Position != stream.Length) throw new InvalidDataException("Trailing replay frame bytes");
                    return new SimulationFrame(epoch, baseline, beforeTick, commands, humans, identities, config, before, after, resets);
                }
            }
            catch (EndOfStreamException e) { throw new InvalidDataException("Truncated replay frame", e); }
        }
        internal static void ValidateCommand(PlayerCommand c)
        {
            NativeSteeringRules.ValidateCommand(c);
            if(c.FeedClick&&(c.Feed||c.FeedClickMilliseconds<0)||!Finite(c.FeedClickDirection.X)||!Finite(c.FeedClickDirection.Y)||Math.Abs(c.FeedClickDirection.X)>1||Math.Abs(c.FeedClickDirection.Y)>1)throw new ArgumentException("Invalid feed click");
            if (!Finite(c.Direction.X) || !Finite(c.Direction.Y) || Math.Abs(c.Direction.X) > 1 || Math.Abs(c.Direction.Y) > 1 ||
                !Finite(c.SplitDirection.X) || !Finite(c.SplitDirection.Y) || Math.Abs(c.SplitDirection.X) > 1 || Math.Abs(c.SplitDirection.Y) > 1 ||
                !Finite(c.SplitRatio) || c.SplitRatio < 0 || c.SplitRatio >= 1)
                throw new ArgumentException("Invalid selected replay command");
        }
        private static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        private static float ReadFloat(BinaryReader r) { float n = r.ReadSingle(); if (!Finite(n)) throw new InvalidDataException("Non-finite replay float"); return n; }
        private static bool ReadBool(BinaryReader r) { byte n = r.ReadByte(); if (n > 1) throw new InvalidDataException("Invalid replay boolean"); return n != 0; }
        private static int ReadLength(BinaryReader r, int maximum) { int n = r.ReadInt32(); if (n < 0 || n > maximum) throw new InvalidDataException("Replay collection length limit"); return n; }
        private static void ReadCount(BinaryReader r, int expected) { if (r.ReadInt32() != expected) throw new InvalidDataException("Replay array length mismatch"); }
        private static byte[] ReadBytes(BinaryReader r, int length) { byte[] bytes = r.ReadBytes(length); if (bytes.Length != length) throw new EndOfStreamException(); return bytes; }
        private static void WriteString(BinaryWriter w, string s) { byte[] b = Utf8.GetBytes(s); w.Write(b.Length); w.Write(b); }
        private static string ReadString(BinaryReader r) { return Utf8.GetString(ReadBytes(r, ReadLength(r, 256))); }
        internal static void WriteVector(BinaryWriter w, V2 v) { w.Write(v.X); w.Write(v.Y); }
        private static V2 ReadVector(BinaryReader r) { return new V2(ReadFloat(r), ReadFloat(r)); }
        internal static void WriteInts(BinaryWriter w, int[] a) { w.Write(a.Length); foreach (int n in a) w.Write(n); }
        private static int[] ReadInts(BinaryReader r, int n) { ReadCount(r, n); var a = new int[n]; for (int i = 0; i < n; i++) a[i] = r.ReadInt32(); return a; }
        internal static void WriteFloats(BinaryWriter w, float[] a) { w.Write(a.Length); foreach (float n in a) w.Write(n); }
        private static float[] ReadFloats(BinaryReader r, int n) { ReadCount(r, n); var a = new float[n]; for (int i = 0; i < n; i++) a[i] = ReadFloat(r); return a; }
        internal static void WriteBools(BinaryWriter w, bool[] a) { w.Write(a.Length); foreach (bool n in a) w.Write(n); }
        private static bool[] ReadBools(BinaryReader r, int n) { ReadCount(r, n); var a = new bool[n]; for (int i = 0; i < n; i++) a[i] = ReadBool(r); return a; }
        internal static void WriteVectors(BinaryWriter w, V2[] a) { w.Write(a.Length); foreach (V2 n in a) WriteVector(w, n); }
        private static V2[] ReadVectors(BinaryReader r, int n) { ReadCount(r, n); var a = new V2[n]; for (int i = 0; i < n; i++) a[i] = ReadVector(r); return a; }
        internal static void WriteBotPlans(BinaryWriter w,BotPlan[] plans,BotTeamPlan[] teams,int food,int recoveries,int harvests,int transfers)
        {
            w.Write(plans.Length);
            foreach(var p in plans)
            {
                w.Write((int)p.Goal);w.Write(p.Target);w.Write(p.TargetGeneration);w.Write(p.Partner);w.Write(p.TurnSign);
                WriteVector(w,p.Destination);WriteVector(w,p.ProgressPosition);WriteVector(w,p.EscapeDirection);
                w.Write(p.Until);w.Write(p.ProgressAt);w.Write(p.EscapeUntil);w.Write(p.NextCooperateAt);
            }
            w.Write(teams.Length);
            foreach(var p in teams)
            {
                w.Write(p.Leader);w.Write(p.Focus);w.Write(p.FocusGeneration);w.Write(p.Harvester);w.Write(p.Virus);w.Write(p.VirusGeneration);
                w.Write(p.LeaderUntil);w.Write(p.HarvestUntil);w.Write(p.NextHarvestAt);
            }
            w.Write(food);w.Write(recoveries);w.Write(harvests);w.Write(transfers);
        }
        private static void ReadBotPlans(BinaryReader r,MatchSimulationCheckpoint c,int count,int teams)
        {
            ReadCount(r,count);c.BotPlans=new BotPlan[count];
            for(int i=0;i<count;i++)c.BotPlans[i]=new BotPlan {
                Goal=(BotGoal)r.ReadInt32(),Target=r.ReadInt32(),TargetGeneration=r.ReadInt32(),Partner=r.ReadInt32(),TurnSign=r.ReadInt32(),
                Destination=ReadVector(r),ProgressPosition=ReadVector(r),EscapeDirection=ReadVector(r),
                Until=ReadFloat(r),ProgressAt=ReadFloat(r),EscapeUntil=ReadFloat(r),NextCooperateAt=ReadFloat(r)};
            ReadCount(r,teams);c.BotTeamPlans=new BotTeamPlan[teams];
            for(int i=0;i<teams;i++)c.BotTeamPlans[i]=new BotTeamPlan {
                Leader=r.ReadInt32(),Focus=r.ReadInt32(),FocusGeneration=r.ReadInt32(),Harvester=r.ReadInt32(),Virus=r.ReadInt32(),VirusGeneration=r.ReadInt32(),
                LeaderUntil=ReadFloat(r),HarvestUntil=ReadFloat(r),NextHarvestAt=ReadFloat(r)};
            c.AIFoodGoals=r.ReadInt32();c.AIRecoveries=r.ReadInt32();c.AIHarvests=r.ReadInt32();c.AITeamTransfers=r.ReadInt32();
        }
        internal static void WriteBodies(BinaryWriter w, Body[] a)
        {
            w.Write(a.Length); foreach (var b in a)
            { w.Write(b.Active); w.Write(b.Owner); w.Write(b.ExternalId); w.Write(b.Mass); w.Write(b.MergeAt);
                WriteVector(w, b.Position); WriteVector(w, b.Previous); WriteVector(w, b.Impulse);
                WriteVector(w, b.Velocity); WriteVector(w, b.LastVelocity); WriteVector(w, b.Steering); w.Write(b.Generation); }
        }
        internal static void WriteBallOrder(BinaryWriter w,Body[] bodies,ulong next)
        {
            foreach(var body in bodies)w.Write(body.OrderKey);
            w.Write(next);
        }
        internal static ulong ReadBallOrder(BinaryReader r,Body[] bodies)
        {
            for(int i=0;i<bodies.Length;i++)bodies[i].OrderKey=r.ReadUInt64();
            return r.ReadUInt64();
        }
        internal static void ValidateBallOrder(Body[] bodies,ulong next)
        {
            if(next<MatchSimulation.FirstLocalBallOrderKey)throw new InvalidDataException("Invalid next ball order key");
            var live=new HashSet<ulong>();
            foreach(var body in bodies)
                if(body.OrderKey>=next||(body.Active&&(body.OrderKey==0||!live.Add(body.OrderKey))))
                    throw new InvalidDataException("Invalid ball order identity");
        }
        private static Body[] ReadBodies(BinaryReader r, int n)
        {
            ReadCount(r, n); var a = new Body[n]; for (int i = 0; i < n; i++)
                a[i] = new Body { Active = ReadBool(r), Owner = r.ReadInt32(), ExternalId = r.ReadInt32(), Mass = ReadFloat(r), MergeAt = ReadFloat(r),
                    Position = ReadVector(r), Previous = ReadVector(r), Impulse = ReadVector(r), Velocity = ReadVector(r), LastVelocity = ReadVector(r),
                    Steering = ReadVector(r), Generation = r.ReadInt32() }; return a;
        }
        internal static void WritePellets(BinaryWriter w, Pellet[] a)
        {
            w.Write(a.Length); foreach (var p in a)
            { WriteVector(w, p.Position); WriteVector(w, p.Previous); WriteVector(w, p.Velocity);
                w.Write(p.Mass); w.Write(p.Active); w.Write(p.Color); w.Write(p.SpawnTick); w.Write(p.LifeGeneration); }
        }
        private static Pellet[] ReadPellets(BinaryReader r, int minimum, int maximumDynamic)
        {
            int n = ReadLength(r, checked(minimum + maximumDynamic));
            if (n < minimum) throw new InvalidDataException("Replay pellet storage omits static food");
            var a = new Pellet[n]; for (int i = 0; i < n; i++)
                a[i] = new Pellet { Position = ReadVector(r), Previous = ReadVector(r), Velocity = ReadVector(r), Mass = ReadFloat(r),
                    Active = ReadBool(r), Color = r.ReadInt32(), SpawnTick = r.ReadInt32(), LifeGeneration = r.ReadInt32() }; return a;
        }
        internal static void WriteResult(BinaryWriter w, MatchResult result)
        {
            w.Write(result != null); if (result == null) return;
            w.Write((int)result.Mode); w.Write(result.Score); w.Write(result.TeamScore); w.Write(result.PeakMass); w.Write(result.Elapsed);
            w.Write(result.Rank); w.Write(result.WinnerTeam); w.Write(result.Abandoned);
        }
        private static MatchResultCheckpoint ReadResult(BinaryReader r)
        {
            if (!ReadBool(r)) return null;
            return new MatchResultCheckpoint { Mode = (GameMode)r.ReadInt32(), Score = ReadFloat(r), TeamScore = ReadFloat(r), PeakMass = ReadFloat(r),
                Elapsed = ReadFloat(r), Rank = r.ReadInt32(), WinnerTeam = r.ReadInt32(), Abandoned = ReadBool(r) };
        }
    }
}

