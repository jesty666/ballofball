using System;
using System.IO;

namespace Ball.Domain
{
    // Exact owned physics, not AOI render coordinates. Struct access returns
    // copies; no caller can mutate a captured or decoded state's arrays.
    public sealed class OwnedSimulationState
    {
        public const int CodecVersion = 4, MaxEncodedBytes = 16 * 1024, MaxPredictedFeeds = 128, MaxLeadSteps = 16;
        private const uint Magic = 0x314e574f;
        public readonly int PhysicsRevision, Tick, AuthoritativeTick, Owner, PlayerCount, SpawnVersion;
        public readonly GameMode Mode;
        public readonly MatchPhase Phase;
        public readonly float Duration, RespawnAt, ProtectionUntil, FeedAt, PlayerMass;
        public readonly V2 Direction, Center, MovementTarget;
        public readonly int NativePowerRaw;
        public readonly int AuthoritativeBallCount, FragmentCount, CollisionFragmentCount, Generation, WorldEntityGeneration, FoodVersion;
        public readonly bool HumanControlled, AuthoritativeBallCountKnown, AuthoritativeHydrating;
        public readonly bool FeedStopsAtBoundary;
        public readonly InteractionSchedule Interactions;
        public readonly DecayPolicy Decay;
        public readonly ulong NextBallOrderKey;
        private readonly Body[] bodies;
        private readonly Pellet[] feeds;
        private readonly int[] teams;
        private enum ArrayOwnership { DefensiveCopy, DecoderExclusive }
        public float WorldSize { get { return 250f; } }
        public int StepMillis { get { return 40; } }
        public Body GetBody(int localSlot) { return BodyAt(localSlot); }
        public int PredictedFeedCount { get { return feeds.Length; } }
        public Body BodyAt(int slot) { return bodies[slot]; }
        public Pellet PredictedFeedAt(int slot) { return feeds[slot]; }
        public Body[] CopyBodies() { return (Body[])bodies.Clone(); }
        public Pellet[] CopyPredictedFeeds() { return (Pellet[])feeds.Clone(); }
        internal void CopyBodiesTo(Body[] destination,int offset) { Array.Copy(bodies,0,destination,offset,bodies.Length); }
        internal void CopyFeedsTo(Pellet[] destination) { Array.Copy(feeds,destination,feeds.Length); }
        internal bool MatchesConfig(MatchConfig config)
        {
            if(config.Mode!=Mode || config.Players!=PlayerCount || config.Duration!=Duration || config.FeedStopsAtBoundary!=FeedStopsAtBoundary ||
                config.Interactions!=Interactions || config.Decay!=Decay) return false;
            for(int i=0;i<teams.Length;i++) if(config.ExternalTeamId(i)!=teams[i]) return false;
            return true;
        }
        internal int[] CopyTeams() { return (int[])teams.Clone(); }
        internal OwnedSimulationState(int tick, int authoritativeTick, int owner, int players, int spawn, GameMode mode, MatchPhase phase,
            float duration, V2 direction, V2 center, V2 target, float respawn, float protection, float feedAt, float mass,
            int count, int fragments, int collisionFragments, bool human, bool known, bool hydrating,
            int generation, int worldGeneration, int foodVersion, Body[] bodies, Pellet[] feeds, int[] teams, bool feedStopsAtBoundary=true,
            InteractionSchedule interactions=InteractionSchedule.LegacyGlobal, DecayPolicy decay=DecayPolicy.Legacy, ulong nextBallOrderKey=1,
            int nativePowerRaw=NativeSteeringRules.RawPowerAbsent)
            : this(tick,authoritativeTick,owner,players,spawn,mode,phase,duration,direction,center,target,respawn,protection,feedAt,mass,
                count,fragments,collisionFragments,human,known,hydrating,generation,worldGeneration,foodVersion,bodies,feeds,teams,
                feedStopsAtBoundary,interactions,decay,nextBallOrderKey,nativePowerRaw,ArrayOwnership.DefensiveCopy)
        { }
        private OwnedSimulationState(int tick, int authoritativeTick, int owner, int players, int spawn, GameMode mode, MatchPhase phase,
            float duration, V2 direction, V2 center, V2 target, float respawn, float protection, float feedAt, float mass,
            int count, int fragments, int collisionFragments, bool human, bool known, bool hydrating,
            int generation, int worldGeneration, int foodVersion, Body[] bodies, Pellet[] feeds, int[] teams, bool feedStopsAtBoundary,
            InteractionSchedule interactions, DecayPolicy decay, ulong nextBallOrderKey, int nativePowerRaw, ArrayOwnership ownership)
        {
            PhysicsRevision = MatchSimulation.PhysicsRevision; Tick = tick; AuthoritativeTick = authoritativeTick;
            Owner = owner; PlayerCount = players; SpawnVersion = spawn; Mode = mode; Phase = phase; Duration = duration;
            Direction = direction; Center = center; MovementTarget = target; RespawnAt = respawn; ProtectionUntil = protection; FeedAt = feedAt; PlayerMass = mass;
            NativePowerRaw=nativePowerRaw;
            AuthoritativeBallCount = count; FragmentCount = fragments; CollisionFragmentCount = collisionFragments;
            HumanControlled = human; AuthoritativeBallCountKnown = known; AuthoritativeHydrating = hydrating;
            Generation = generation; WorldEntityGeneration = worldGeneration; FoodVersion = foodVersion;
            FeedStopsAtBoundary = feedStopsAtBoundary;
            Interactions=interactions;Decay=decay;NextBallOrderKey=nextBallOrderKey;
            // Only Decode can transfer arrays that it allocated locally and
            // never exposed. Existing callers retain defensive-copy semantics.
            this.bodies = bodies == null || ownership == ArrayOwnership.DecoderExclusive ? bodies : (Body[])bodies.Clone();
            this.feeds = feeds == null || ownership == ArrayOwnership.DecoderExclusive ? feeds : (Pellet[])feeds.Clone();
            this.teams = teams == null || ownership == ArrayOwnership.DecoderExclusive ? teams : (int[])teams.Clone();
            Validate();
        }
        private void Validate()
        {
            if(!NativeSteeringRules.IsValidPowerRaw(NativePowerRaw)||(!HumanControlled&&NativePowerRaw>=0))
                throw new InvalidDataException("Invalid owned native steering power");
            if(Interactions<InteractionSchedule.LegacyGlobal||Interactions>InteractionSchedule.MainPerBallV1||
                Decay<DecayPolicy.Legacy||Decay>DecayPolicy.SporeFloor30)
                throw new InvalidDataException("Invalid owned physics policies");
            if (Tick < 0 || Tick > 2160000 || AuthoritativeTick < 0 || AuthoritativeTick > Tick || Tick - AuthoritativeTick > MaxLeadSteps ||
                PlayerCount < 1 || PlayerCount > 64 || Owner < 0 || Owner >= PlayerCount || SpawnVersion < 0 ||
                (int)Mode < 0 || (int)Mode > 2 || (int)Phase < 0 || (int)Phase > 2 ||
                !Finite(Duration) || Duration <= 0 || Duration > 86400 ||
                bodies == null || bodies.Length != MatchConfig.MaxFragments || feeds == null || feeds.Length > MaxPredictedFeeds || teams == null || teams.Length != PlayerCount ||
                AuthoritativeBallCount < 0 || AuthoritativeBallCount > 16 || FragmentCount < 0 || FragmentCount > 16 || CollisionFragmentCount < 0 || CollisionFragmentCount > 16 ||
                Generation < 0 || Generation > int.MaxValue-512 || WorldEntityGeneration < 0 || WorldEntityGeneration > int.MaxValue-512 || FoodVersion < 0 || FoodVersion > int.MaxValue-512 || !Finite(PlayerMass) || PlayerMass < 0 || PlayerMass > 480000 ||
                !Finite(RespawnAt) || RespawnAt < -1 || RespawnAt > 100000 || !TimeValue(ProtectionUntil) || !TimeValue(FeedAt) ||
                !Vector(Direction, 2) || !Vector(Center, 10000) || !Vector(MovementTarget, 10000))
                throw new InvalidDataException("Invalid owned simulation state layout or scalar");
            int active = 0;
            foreach (var body in bodies)
            {
                if (body.Owner < 0 || body.Owner >= PlayerCount || (body.Active && body.Owner != Owner) || body.ExternalId < -1 ||
                    !Finite(body.Mass) || body.Mass < 0 || body.Mass > 30000 || (body.Active && (body.Mass <= 0 || body.Generation <= 0)) ||
                    body.Generation < 0 || body.Generation > Generation || !TimeValue(body.MergeAt) ||
                    !Vector(body.Position, 10000) || !Vector(body.Previous, 10000) || !Vector(body.Impulse, 10000) ||
                    !Vector(body.Velocity, 1024) || !Vector(body.LastVelocity, 1024) || !Vector(body.Steering, 10000))
                    throw new InvalidDataException("Invalid owned body");
                if (body.Active) active++;
            }
            if (active != FragmentCount) throw new InvalidDataException("Owned fragment count is incomplete");
            if(Interactions==InteractionSchedule.MainPerBallV1)SimulationStateCodec.ValidateBallOrder(bodies,NextBallOrderKey);
            else
            {
                if(NextBallOrderKey!=1)throw new InvalidDataException("Noncanonical legacy ball order counter");
                foreach(var body in bodies)if(body.OrderKey!=0)throw new InvalidDataException("Noncanonical legacy ball order key");
            }
            foreach (var pellet in feeds)
                if (!pellet.Active || !Finite(pellet.Mass) || pellet.Mass <= 0 || pellet.Mass > 30000 || pellet.Color < 0 || pellet.Color > 5 ||
                    pellet.SpawnTick < AuthoritativeTick || pellet.SpawnTick > Tick || pellet.LifeGeneration <= 0 || pellet.LifeGeneration > WorldEntityGeneration ||
                    !Vector(pellet.Position,10000) || !Vector(pellet.Previous,10000) || !Vector(pellet.Velocity,10000))
                    throw new InvalidDataException("Invalid locally predicted feed");
            foreach (int team in teams) if (team < 0) throw new InvalidDataException("Invalid owned team roster");
            CreateKernelConfig();
        }
        internal MatchConfig CreateKernelConfig()
        {
            try
            {
                bool defaults=true;
                for(int i=0;i<teams.Length;i++)
                {
                    if(Mode!=GameMode.Teams && teams[i]!=0) throw new InvalidDataException("Non-team owned roster");
                    if(teams[i]!=i/TeamRules.MaxMembersPerTeam+1) defaults=false;
                }
                // A default small team match can contain one team; passing it
                // as an explicit roster would hit MatchConfig's two-team gate.
                int[] roster=Mode==GameMode.Teams&&!defaults?(int[])teams.Clone():null;
                var config=new MatchConfig(Mode,duration:Duration,players:PlayerCount,foodCount:0,teamIds:roster,
                    uniformStartMass:true,allowLegacyTeamCapacity:Mode==GameMode.Teams&&PlayerCount>40,feedStopsAtBoundary:FeedStopsAtBoundary,
                    interactions:Interactions,decay:Decay);
                if(config.Players!=PlayerCount) throw new InvalidDataException("Owned player capacity changed");
                for(int i=0;i<teams.Length;i++) if(config.ExternalTeamId(i)!=teams[i]) throw new InvalidDataException("Owned team roster changed");
                return config;
            }
            catch(ArgumentException e) { throw new InvalidDataException("Invalid owned match configuration",e); }
        }
        private static bool TimeValue(float n) { return Finite(n) && n >= 0 && n <= 100000; }
        private static bool Finite(float n) { return !float.IsNaN(n) && !float.IsInfinity(n); }
        private static bool Vector(V2 n,float limit) { return Finite(n.X) && Finite(n.Y) && Math.Abs(n.X)<=limit && Math.Abs(n.Y)<=limit; }
        public byte[] Encode()
        {
            using (var stream = new MemoryStream()) using (var w = new BinaryWriter(stream))
            {
                bool policies=Interactions!=InteractionSchedule.LegacyGlobal||Decay!=DecayPolicy.Legacy;
                int codec=NativePowerRaw>=0?CodecVersion:policies?3:FeedStopsAtBoundary?2:1;
                w.Write(Magic); w.Write(codec); w.Write(PhysicsRevision);
                w.Write(Tick); w.Write(AuthoritativeTick); w.Write(Owner); w.Write(PlayerCount); w.Write(SpawnVersion); w.Write((int)Mode); w.Write((int)Phase); w.Write(Duration);
                SimulationStateCodec.WriteVector(w,Direction); SimulationStateCodec.WriteVector(w,Center); SimulationStateCodec.WriteVector(w,MovementTarget);
                w.Write(RespawnAt); w.Write(ProtectionUntil); w.Write(FeedAt); w.Write(PlayerMass);
                w.Write(AuthoritativeBallCount); w.Write(FragmentCount); w.Write(CollisionFragmentCount);
                w.Write(HumanControlled); w.Write(AuthoritativeBallCountKnown); w.Write(AuthoritativeHydrating);
                w.Write(Generation); w.Write(WorldEntityGeneration); w.Write(FoodVersion);
                SimulationStateCodec.WriteBodies(w,bodies); SimulationStateCodec.WritePellets(w,feeds); SimulationStateCodec.WriteInts(w,teams);
                if(codec>=2)w.Write(FeedStopsAtBoundary);
                if(codec>=3)
                {
                    w.Write((byte)Interactions);w.Write((byte)Decay);
                    SimulationStateCodec.WriteBallOrder(w,bodies,NextBallOrderKey);
                }
                if(codec>=4)w.Write(NativePowerRaw);
                w.Flush(); if (stream.Length > MaxEncodedBytes) throw new InvalidDataException("Owned state byte limit"); return stream.ToArray();
            }
        }
        public static OwnedSimulationState Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > MaxEncodedBytes) throw new InvalidDataException("Owned state byte limit");
            try
            {
                using (var stream = new MemoryStream(bytes,false)) using (var r = new BinaryReader(stream))
                {
                    if (r.ReadUInt32()!=Magic)throw new InvalidDataException("Unsupported owned state magic");
                    int codec=r.ReadInt32();
                    if ((codec<1||codec>CodecVersion) || r.ReadInt32()!=MatchSimulation.PhysicsRevision)
                        throw new InvalidDataException("Unsupported owned state physics or codec");
                    int tick=r.ReadInt32(), origin=r.ReadInt32(), owner=r.ReadInt32(), players=r.ReadInt32(), spawn=r.ReadInt32();
                    var mode=(GameMode)r.ReadInt32(); var phase=(MatchPhase)r.ReadInt32(); float duration=r.ReadSingle();
                    V2 direction=ReadVector(r),center=ReadVector(r),target=ReadVector(r);
                    float respawn=r.ReadSingle(),protection=r.ReadSingle(),feedAt=r.ReadSingle(),mass=r.ReadSingle();
                    int count=r.ReadInt32(),fragments=r.ReadInt32(),collision=r.ReadInt32();
                    bool human=ReadBool(r),known=ReadBool(r),hydrating=ReadBool(r);
                    int generation=r.ReadInt32(),worldGeneration=r.ReadInt32(),foodVersion=r.ReadInt32();
                    if(r.ReadInt32()!=16) throw new InvalidDataException("Owned body layout");
                    var bodies=new Body[16];
                    for(int i=0;i<16;i++) bodies[i]=new Body { Active=ReadBool(r),Owner=r.ReadInt32(),ExternalId=r.ReadInt32(),Mass=r.ReadSingle(),MergeAt=r.ReadSingle(),
                        Position=ReadVector(r),Previous=ReadVector(r),Impulse=ReadVector(r),Velocity=ReadVector(r),LastVelocity=ReadVector(r),Steering=ReadVector(r),Generation=r.ReadInt32() };
                    int n=r.ReadInt32(); if(n<0||n>MaxPredictedFeeds) throw new InvalidDataException("Owned predicted feed limit");
                    var feeds=new Pellet[n];
                    for(int i=0;i<n;i++) feeds[i]=new Pellet { Position=ReadVector(r),Previous=ReadVector(r),Velocity=ReadVector(r),Mass=r.ReadSingle(),Active=ReadBool(r),Color=r.ReadInt32(),SpawnTick=r.ReadInt32(),LifeGeneration=r.ReadInt32() };
                    n=r.ReadInt32(); if(n<1||n>64||n!=players) throw new InvalidDataException("Owned roster layout");
                    var teams=new int[n]; for(int i=0;i<n;i++) teams[i]=r.ReadInt32();
                    bool stops=codec>=2&&ReadBool(r);
                    if(codec==2&&!stops)throw new InvalidDataException("Noncanonical owned feed boundary rule");
                    InteractionSchedule interactions=InteractionSchedule.LegacyGlobal;
                    DecayPolicy decay=DecayPolicy.Legacy;
                    ulong nextBallOrderKey=1;
                    if(codec>=3)
                    {
                        interactions=(InteractionSchedule)r.ReadByte();decay=(DecayPolicy)r.ReadByte();
                        if(codec==3&&interactions==InteractionSchedule.LegacyGlobal&&decay==DecayPolicy.Legacy)
                            throw new InvalidDataException("Noncanonical owned physics policy codec");
                        nextBallOrderKey=SimulationStateCodec.ReadBallOrder(r,bodies);
                    }
                    int nativePowerRaw=codec>=4?r.ReadInt32():NativeSteeringRules.RawPowerAbsent;
                    if(codec>=4&&nativePowerRaw<0)throw new InvalidDataException("Noncanonical owned native steering codec");
                    if(stream.Position!=stream.Length) throw new InvalidDataException("Trailing owned state bytes");
                    return new OwnedSimulationState(tick,origin,owner,players,spawn,mode,phase,duration,direction,center,target,respawn,protection,feedAt,mass,
                        count,fragments,collision,human,known,hydrating,generation,worldGeneration,foodVersion,bodies,feeds,teams,
                        stops,interactions,decay,nextBallOrderKey,nativePowerRaw,ArrayOwnership.DecoderExclusive);
                }
            }
            catch(EndOfStreamException e) { throw new InvalidDataException("Truncated owned state",e); }
        }
        private static bool ReadBool(BinaryReader r) { byte b=r.ReadByte(); if(b>1) throw new InvalidDataException("Invalid owned bool"); return b!=0; }
        private static V2 ReadVector(BinaryReader r) { return new V2(r.ReadSingle(),r.ReadSingle()); }
    }
    public static class OwnedSimulationStateCodec
    {
        public const int MaxEncodedBytes=OwnedSimulationState.MaxEncodedBytes;
        public static byte[] Encode(OwnedSimulationState state)
        { if(state==null) throw new ArgumentNullException("state"); return state.Encode(); }
        public static OwnedSimulationState Decode(byte[] bytes) { return OwnedSimulationState.Decode(bytes); }
        public static bool TryDecode(byte[] bytes,out OwnedSimulationState state)
        {
            try { state=Decode(bytes); return true; }
            catch(InvalidDataException) { state=null; return false; }
        }
    }

}
