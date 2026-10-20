using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;

namespace Ball.RoomServer;

public sealed record ViewSnapshot(uint Tick, uint ObservedSlot, Dictionary<ulong, Entity> Entities,
    PlayerView[] Players, ViewRect View, ByteString Hash)
{
    private sealed class EntityIndexHolder
    {
        public Dictionary<ulong, Entity>? Value;
        public EntityIndexHolder(Dictionary<ulong, Entity>? value) { Value = value; }
    }
    // A record clone shares this holder until an Entities initializer replaces
    // it, just as the original eager records shared their dictionary reference.
    private EntityIndexHolder entityIndex = new(Entities);
    // The actor consumes ordered arrays, so a per-view lookup index is only
    // needed by legacy callers that actually query this public property.
    public Dictionary<ulong, Entity> Entities
    {
        get
        {
            var existing = Volatile.Read(ref entityIndex.Value);
            if (existing is not null) return existing;
            var ordered = orderedEntities ?? throw new InvalidOperationException("Snapshot has no entity representation");
            var index = new Dictionary<ulong, Entity>(ordered.Length);
            foreach (var entity in ordered) index.Add(entity.EntityId, entity);
            return Interlocked.CompareExchange(ref entityIndex.Value, index, null) ?? index;
        }
        init
        {
            entityIndex = new EntityIndexHolder(value);
            // A record 'with' can replace the dictionary after order was
            // cached. Never carry that old order into the replacement view.
            orderedEntities = null;
        }
    }
    internal bool HasMaterializedEntityIndex => entityIndex.Value is not null;
    // Cache population must not alter record equality or its hash. Dictionary
    // and array identity retain the original public constructor's semantics;
    // protobuf records and ByteString retain their original value comparisons.
    public bool Equals(ViewSnapshot? other) => ReferenceEquals(this, other) || other is not null &&
        Tick == other.Tick && ObservedSlot == other.ObservedSlot &&
        ReferenceEquals(Entities, other.Entities) && ReferenceEquals(Players, other.Players) &&
        EqualityComparer<ViewRect>.Default.Equals(View, other.View) &&
        EqualityComparer<ByteString>.Default.Equals(Hash, other.Hash) &&
        EqualityComparer<OwnedPredictionState?>.Default.Equals(OwnedPrediction, other.OwnedPrediction) && TeamLocations == other.TeamLocations;
    public override int GetHashCode() => HashCode.Combine(Tick, ObservedSlot, Entities, Players, View, Hash, OwnedPrediction, TeamLocations);
    // Immutable after publication, like the entity/player protobuf records.
    // The physics ByteString is a detached copy of the Domain encoding.
    public OwnedPredictionState? OwnedPrediction { get; internal init; }
    public bool TeamLocations { get; internal init; }
    // Entity records are immutable for the lifetime of this snapshot. Keep the
    // canonical order beside the dictionary so each subscriber does not sort
    // the same AOI again while building baselines and deltas.
    private Entity[]? orderedEntities;
    public Entity[] OrderedEntities
    {
        get => orderedEntities ??= Entities.Values.OrderBy(entity => entity.EntityId).ToArray();
        internal init => orderedEntities = value;
    }
    internal static ViewSnapshot FromOrdered(uint tick, uint observed, Entity[] ordered, PlayerView[] players,
        ViewRect view, ByteString hash, OwnedPredictionState? owned, bool teamLocations = false)
        => new(tick, observed, null!, players, view, hash) { OrderedEntities = ordered, OwnedPrediction = owned, TeamLocations = teamLocations };
}

// One workspace per single-threaded actor. Nothing from this reusable message
// is returned in a ViewSnapshot; only the original canonical hash escapes.
// An accidental overlapping use fails rather than sharing mutable hash input.
public sealed class SceneCaptureWorkspace
{
    private readonly CanonicalState canonical = new();
    private int inUse;
    internal CanonicalState Enter()
    {
        if (Interlocked.CompareExchange(ref inUse, 1, 0) != 0)
            throw new InvalidOperationException("Scene capture workspace is already in use");
        return canonical;
    }
    internal void Exit()
    {
        canonical.Entities.Clear(); canonical.Players.Clear();
        canonical.OwnedPrediction = null; canonical.View = null;
        canonical.ServerTick = 0; canonical.ObservedSlot = 0;
        Volatile.Write(ref inUse, 0);
    }
    internal bool IsClear => Volatile.Read(ref inUse) == 0 && canonical.Entities.Count == 0 &&
        canonical.Players.Count == 0 && canonical.OwnedPrediction is null && canonical.View is null &&
        canonical.ServerTick == 0 && canonical.ObservedSlot == 0;
}

// Entity protobuf records are immutable after a simulation tick is published.
// Build them once per tick, then let each subscription only perform AOI filtering.
public sealed record WorldEntity(Entity Record, int MinX, int MinY, int MaxX, int MaxY);

// The actor is single-threaded, so the index can reuse its bit buffer and candidate list
// for each subscription without allocating one collection per AOI projection.
public sealed class WorldSpatialIndex
{
    private const int CellWorldUnits = 16;
    private readonly int scale;
    private readonly int width;
    private readonly int[][] cells;
    private readonly int[][] ownedBodies;
    private readonly ulong[] candidateWords;
    private readonly List<int> candidates = new();

    private WorldSpatialIndex(int scale, int width, int[][] cells, int[][] ownedBodies, int entityCount)
    {
        this.scale = scale; this.width = width; this.cells = cells; this.ownedBodies = ownedBodies;
        candidateWords = new ulong[(entityCount + 63) / 64];
    }

    public static WorldSpatialIndex Build(WorldEntity[] entities, int playerCount, float worldSize, int scale)
    {
        int width = Math.Max(1, (int)Math.Ceiling(worldSize / CellWorldUnits));
        int cellCount = width * width;
        var counts = new int[cellCount];
        var owners = new List<int>[playerCount];
        for (int i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];
            int minX = ClampCell(entity.MinX / scale, width);
            int minY = ClampCell(entity.MinY / scale, width);
            int maxX = ClampCell(entity.MaxX / scale, width);
            int maxY = ClampCell(entity.MaxY / scale, width);
            for (int y = minY; y <= maxY; y++) for (int x = minX; x <= maxX; x++) counts[y * width + x]++;
            if (entity.Record.Kind == EntityKind.Body && entity.Record.OwnerSlot < playerCount)
                (owners[entity.Record.OwnerSlot] ??= new List<int>()).Add(i);
        }
        var cells = new int[cellCount][];
        for (int i = 0; i < counts.Length; i++) cells[i] = new int[counts[i]];
        Array.Clear(counts, 0, counts.Length);
        for (int i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];
            int minX = ClampCell(entity.MinX / scale, width);
            int minY = ClampCell(entity.MinY / scale, width);
            int maxX = ClampCell(entity.MaxX / scale, width);
            int maxY = ClampCell(entity.MaxY / scale, width);
            for (int y = minY; y <= maxY; y++) for (int x = minX; x <= maxX; x++)
                cells[y * width + x][counts[y * width + x]++] = i;
        }
        var owned = new int[playerCount][];
        for (int i = 0; i < owned.Length; i++) owned[i] = owners[i]?.ToArray() ?? Array.Empty<int>();
        return new WorldSpatialIndex(scale, width, cells, owned, entities.Length);
    }

    private static int ClampCell(int worldCoordinate, int width)
    {
        int cell = worldCoordinate / CellWorldUnits;
        return Math.Max(0, Math.Min(width - 1, cell));
    }

    public IReadOnlyList<int> Collect(ViewRect view, int observed)
        => CollectCore(view,observed,null,null);

    private IReadOnlyList<int> CollectCore(ViewRect view,int observed,int[]? anchors,PlayerView[]? players)
    {
        Array.Clear(candidateWords);
        candidates.Clear();
        int minX = ClampCell(view.MinX / scale, width), minY = ClampCell(view.MinY / scale, width);
        int maxX = ClampCell(view.MaxX / scale, width), maxY = ClampCell(view.MaxY / scale, width);
        for (int y = minY; y <= maxY; y++) for (int x = minX; x <= maxX; x++)
            foreach (int index in cells[y * width + x]) candidateWords[index >> 6] |= 1UL << (index & 63);
        if (observed >= 0 && observed < ownedBodies.Length)
            foreach (int index in ownedBodies[observed]) candidateWords[index >> 6] |= 1UL << (index & 63);
        if(anchors is not null&&players is not null&&observed>=0&&observed<players.Length&&players[observed].TeamId>0)
            for(int slot=0;slot<players.Length;slot++)
                if(slot!=observed&&players[slot].TeamId==players[observed].TeamId&&anchors[slot]>=0)
                { int index=anchors[slot];candidateWords[index>>6]|=1UL<<(index&63); }
        // CaptureWorld emits entities in EntityId order. Sorting the reusable
        // set by bit position preserves the previous Sort() order without
        // comparing the same visible indices for every subscriber and tick.
        for (int word = 0; word < candidateWords.Length; word++)
        {
            ulong bits = candidateWords[word];
            while (bits != 0)
            {
                candidates.Add((word << 6) + BitOperations.TrailingZeroCount(bits));
                bits &= bits - 1;
            }
        }
        return candidates;
    }

    // The caller consumes this scratch view before the next projection. No
    // span or mutable candidate list is stored in a published ViewSnapshot.
    internal ReadOnlySpan<int> CollectSpan(ViewRect view, int observed,int[]? anchors=null,PlayerView[]? players=null)
    {
        CollectCore(view, observed,anchors,players);
        return CollectionsMarshal.AsSpan(candidates);
    }
}

public sealed record WorldSnapshot(uint Tick, float WorldSize, WorldEntity[] Entities, PlayerView[] Players,
    ViewRect?[] Views, WorldSpatialIndex Index)
{
    // One real largest cell per player, never a synthetic physics entity.
    // Projection only exports the observed player's positive-team allies.
    internal int[]? TeamAnchors { get; init; }
    // Immutable per-team rosters, shared by all five subscribers on that team.
    // The base roster remains byte-for-byte compatible with legacy decoders.
    internal Dictionary<int, PlayerView[]>? TeamPlayers { get; init; }
    internal PlayerView[] PlayersFor(int observed, bool teamLocations) => teamLocations && TeamPlayers is not null &&
        TeamPlayers.TryGetValue(Players[observed].TeamId, out var roster) ? roster : Players;
}

public static class SceneReplication
{
    public const int Scale = 1024;
    public const int CameraPrefetchWorldUnits = 24;
    public const string SimulationVersion = MatchSimulation.FeedStopSimulationVersion;
    private static int Q(float value) => checked((int)Math.Round(value * Scale, MidpointRounding.AwayFromZero));
    private static uint Mass(float value) => checked((uint)Math.Max(0, Q(value)));

    public static ViewSnapshot Capture(MatchSimulation sim, RoomSpec spec, int observed, ViewRect? lastView,
        OwnedPredictionState? ownedPrediction = null, ViewRect? cameraView = null)
    {
        return Capture(CaptureWorld(sim, spec), observed, lastView, ownedPrediction, cameraView);
    }

    public static ViewSnapshot Capture(WorldSnapshot world, int observed, ViewRect? lastView,
        OwnedPredictionState? ownedPrediction = null, ViewRect? cameraView = null)
        => CaptureCore(world, observed, lastView, ownedPrediction, cameraView, null);

    // Additive API: old public overloads still use an independent hash message.
    public static ViewSnapshot Capture(WorldSnapshot world, int observed, ViewRect? lastView,
        OwnedPredictionState? ownedPrediction, ViewRect? cameraView, SceneCaptureWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return CaptureCore(world, observed, lastView, ownedPrediction, cameraView, workspace);
    }

    public static ViewSnapshot CaptureWithTeamLocations(WorldSnapshot world, int observed, ViewRect? lastView,
        OwnedPredictionState? ownedPrediction = null, ViewRect? cameraView = null)
        => CaptureCore(world, observed, lastView, ownedPrediction, cameraView, null, teamLocations: true);

    internal static ViewSnapshot CapturePrepared(WorldSnapshot world, int observed, ViewRect? lastView,
        OwnedPredictionState? ownedPrediction, ViewRect? cameraView, SceneCaptureWorkspace workspace,
        SceneCanonicalEncoding encoding)
        => CaptureCore(world, observed, lastView, ownedPrediction, cameraView, workspace, encoding);

    internal static ViewSnapshot CapturePreparedWithTeamLocations(WorldSnapshot world, int observed, ViewRect? lastView,
        OwnedPredictionState? ownedPrediction, ViewRect? cameraView, SceneCaptureWorkspace workspace,
        SceneCanonicalEncoding encoding, bool teamLocations)
        => CaptureCore(world, observed, lastView, ownedPrediction, cameraView, workspace, encoding, teamLocations);

    private static ViewSnapshot CaptureCore(WorldSnapshot world, int observed, ViewRect? lastView,
        OwnedPredictionState? ownedPrediction, ViewRect? cameraView, SceneCaptureWorkspace? workspace,
        SceneCanonicalEncoding? encoding = null, bool teamLocations = false)
    {
        if (observed < 0 || observed >= world.Views.Length) throw new ArgumentOutOfRangeException(nameof(observed));
        var players = world.PlayersFor(observed, teamLocations);
        if (!IsValidCameraView(cameraView, world.WorldSize)) throw new InvalidDataException("Invalid reported camera view");
        if (ownedPrediction is not null && (ownedPrediction.Physics.IsEmpty || !ownedPrediction.PackedPhysics.IsEmpty ||
            ownedPrediction.Physics.Length > OwnedSimulationStateCodec.MaxEncodedBytes))
            throw new InvalidDataException("Owner physics image exceeds its negotiated bound");
        if (ownedPrediction?.ActionBirths is { } actionBirths) ValidateActionBirths(actionBirths, world.Tick, observed);
        // Detach the wire record from a caller's mutable protobuf instance.
        var owned = ownedPrediction?.Clone();
        var ownView = world.Views[observed];
        var view = ownView?.Clone() ?? lastView?.Clone() ?? new ViewRect { MinX = 0, MinY = 0,
            MaxX = Q(world.WorldSize), MaxY = Q(world.WorldSize) };
        if (cameraView is not null)
        {
            int edge = Q(world.WorldSize), padding = CameraPrefetchWorldUnits * Scale;
            view.MinX = Math.Max(0, Math.Min(view.MinX, cameraView.MinX - padding));
            view.MinY = Math.Max(0, Math.Min(view.MinY, cameraView.MinY - padding));
            view.MaxX = Math.Min(edge, Math.Max(view.MaxX, cameraView.MaxX + padding));
            view.MaxY = Math.Min(edge, Math.Max(view.MaxY, cameraView.MaxY + padding));
        }
        var indices = world.Index.CollectSpan(view, observed,world.TeamAnchors,world.Players);
        int visibleCount = 0;
        foreach (int index in indices)
        {
            var item = world.Entities[index];
            if (Visible(world,index,view,observed))
                visibleCount++;
        }
        var orderedEntities = new Entity[visibleCount];
        int orderedCount = 0;
        foreach (int index in indices)
        {
            var item = world.Entities[index];
            if (!Visible(world,index,view,observed))
                continue;
            orderedEntities[orderedCount++] = item.Record;
        }
        // CaptureWorld already emits strictly increasing identities. Preserve
        // the public snapshot overload's original order for hand-built worlds,
        // while retaining the duplicate rejection formerly provided by Add.
        bool increasing = true;
        for (int i = 1; i < orderedEntities.Length; i++)
            if (orderedEntities[i - 1].EntityId >= orderedEntities[i].EntityId) { increasing = false; break; }
        if (!increasing)
        {
            var identities = new HashSet<ulong>(orderedEntities.Length);
            foreach (var entity in orderedEntities)
                if (!identities.Add(entity.EntityId))
                    throw new ArgumentException("Duplicate visible entity identity", nameof(world));
        }
        var canonical = workspace?.Enter() ?? new CanonicalState();
        ByteString hash;
        try
        {
            if (encoding is not null) hash = encoding.Hash(world, indices, view, (uint)observed, owned, teamLocations);
            else
            {
                canonical.ServerTick = world.Tick; canonical.ObservedSlot = (uint)observed;
                canonical.View = view; canonical.OwnedPrediction = owned;
                canonical.Entities.Add(orderedEntities); canonical.Players.Add(players);
                hash = HashCanonical(canonical);
            }
        }
        finally { workspace?.Exit(); }
        return ViewSnapshot.FromOrdered(world.Tick, (uint)observed, orderedEntities, players, view, hash, owned, teamLocations);
    }

    internal static bool Visible(WorldSnapshot world,int index,ViewRect view,int observed)
    {
        var item=world.Entities[index];
        if(item.MaxX>=view.MinX&&item.MaxY>=view.MinY&&item.MinX<=view.MaxX&&item.MinY<=view.MaxY) return true;
        int slot=(int)item.Record.OwnerSlot;
        return item.Record.Kind==EntityKind.Body&&world.TeamAnchors is not null&&slot!=observed&&
            slot<world.Players.Length&&observed<world.Players.Length&&world.Players[observed].TeamId>0&&
            world.Players[slot].TeamId==world.Players[observed].TeamId&&world.TeamAnchors[slot]==index;
    }

    // Protobuf rectangles are mutable. Admission validates the complete nested
    // record before updating any ingress watermark, then retains a detached
    // clone. Unknown fields cannot silently acquire future view semantics.
    public static bool IsValidCameraView(ViewRect? view, float worldSize)
    {
        if (view is null) return true;
        int edge = Q(worldSize);
        return view.MinX >= 0 && view.MinY >= 0 && view.MinX < view.MaxX && view.MinY < view.MaxY &&
            view.MaxX <= edge && view.MaxY <= edge && view.Equals(new ViewRect {
                MinX = view.MinX, MinY = view.MinY, MaxX = view.MaxX, MaxY = view.MaxY });
    }

    private static void ValidateActionBirths(ActionBirthState state, uint tick, int owner)
    {
        if (state.CalculateSize() > RoomActor.MaxActionBirthStateBytes || state.Receipts.Count > RoomActor.MaxActionBirthReceipts ||
            state.SpawnVersion == 0 || state.FeedStreamSeq == uint.MaxValue || state.ReceiptTip == uint.MaxValue ||
            state.ReceiptFloor == 0 || (ulong)state.ReceiptFloor > (ulong)state.ReceiptTip + 1 ||
            (ulong)state.Receipts.Count != (ulong)state.ReceiptTip + 1 - state.ReceiptFloor ||
            (state.FeedStreamSeq == 0 ? state.FeedHeld || state.NextEmissionOrdinal != 0 : state.NextEmissionOrdinal == 0))
            throw new InvalidDataException("Invalid bounded action birth journal");
        for (int i = 0; i < state.Receipts.Count; i++)
        {
            var receipt = state.Receipts[i];
            bool split = receipt.Kind == ActionBirthKind.Split;
            bool executed = receipt.Disposition is ActionDisposition.Executed or ActionDisposition.NoBirth;
            if (receipt.ReceiptSeq != state.ReceiptFloor + (uint)i || receipt.SpawnVersion == 0 || receipt.SpawnVersion > state.SpawnVersion ||
                receipt.Kind is not (ActionBirthKind.Split or ActionBirthKind.Feed) ||
                receipt.Disposition is < ActionDisposition.Executed or > ActionDisposition.Rejected ||
                receipt.SplitActionSeq == uint.MaxValue || receipt.FeedStreamSeq == uint.MaxValue || receipt.EmissionOrdinal == uint.MaxValue ||
                receipt.Births.Count > 16 ||
                (split ? receipt.SplitActionSeq == 0 || receipt.FeedStreamSeq != 0 || receipt.EmissionOrdinal != 0 :
                    receipt.SplitActionSeq != 0 || receipt.FeedStreamSeq == 0 || receipt.EmissionOrdinal == 0) ||
                (executed ? receipt.AppliedTick == 0 || receipt.AppliedTick > tick ||
                    receipt.ActionClockMillis != ((ulong)receipt.AppliedTick - 1) * 40 :
                    receipt.AppliedTick != 0 || receipt.ActionClockMillis != 0 || receipt.Births.Count != 0) ||
                (receipt.Disposition == ActionDisposition.NoBirth && receipt.Births.Count != 0) ||
                (receipt.Disposition == ActionDisposition.Executed && receipt.Births.Count == 0))
                throw new InvalidDataException("Invalid action birth receipt");
            var parents = new HashSet<uint>();
            foreach (var birth in receipt.Births)
                if (birth.ParentSlot < owner * 16 || birth.ParentSlot >= (owner + 1) * 16 || birth.ParentLifeGeneration == 0 ||
                    birth.ParentLifeGeneration > int.MaxValue || birth.ChildLifeGeneration == 0 || birth.ChildLifeGeneration > int.MaxValue ||
                    birth.ChildEntityId >> 32 != (split ? 1UL : 2UL) || (uint)birth.ChildEntityId == 0 ||
                    (split && ((uint)birth.ChildEntityId < owner * 16 + 1 || (uint)birth.ChildEntityId > (owner + 1) * 16)) ||
                    !parents.Add(birth.ParentSlot))
                    throw new InvalidDataException("Invalid authoritative birth mapping");
        }
    }

    private static ByteString HashCanonical(CanonicalState canonical)
    {
        int size = canonical.CalculateSize();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(1, size));
        try
        {
            using (var output = new CodedOutputStream(buffer)) canonical.WriteTo(output);
            return ByteString.CopyFrom(SHA256.HashData(buffer.AsSpan(0, size)));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    public static WorldSnapshot CaptureWorld(MatchSimulation sim, RoomSpec spec)
    {
        var entities = new List<WorldEntity>(sim.Bodies.Length + sim.Pellets.Length + sim.Viruses.Length);
        var minX = new float[sim.Config.Players]; var minY = new float[sim.Config.Players];
        var maxX = new float[sim.Config.Players]; var maxY = new float[sim.Config.Players];
        var alive = new bool[sim.Config.Players];
        for (int slot = 0; slot < sim.Config.Players; slot++)
        { minX[slot] = sim.Config.WorldSize; minY[slot] = sim.Config.WorldSize; }
        for (int i = 0; i < sim.Bodies.Length; i++)
        {
            var b = sim.Bodies[i]; if (!b.Active) continue;
            var entity = Make(1, i, b.Generation, EntityKind.Body, b.Position, b.Velocity, b.Mass);
            entity.OwnerSlot = (uint)b.Owner;
            // MergeAt stores a native integer-ms deadline in a float seconds
            // field. Recover milliseconds before taking the first eligible
            // 40ms tick; float division can otherwise add a whole extra tick.
            long mergeMilliseconds = (long)Math.Round(Math.Max(0, b.MergeAt) * 1000d);
            entity.MergeTick = checked((uint)((mergeMilliseconds + 39L) / 40L));
            entities.Add(WithBounds(entity, b.Position, b.Radius));
            if (b.Owner >= 0 && b.Owner < alive.Length)
            {
                alive[b.Owner] = true; var r = b.Radius;
                minX[b.Owner] = Math.Min(minX[b.Owner], b.Position.X - r); minY[b.Owner] = Math.Min(minY[b.Owner], b.Position.Y - r);
                maxX[b.Owner] = Math.Max(maxX[b.Owner], b.Position.X + r); maxY[b.Owner] = Math.Max(maxY[b.Owner], b.Position.Y + r);
            }
        }
        for (int i = 0; i < sim.Pellets.Length; i++)
        {
            var p = sim.Pellets[i]; if (!p.Active) continue;
            var entity = Make(2, i, p.LifeGeneration, i < sim.Config.FoodCount ? EntityKind.Food : EntityKind.Feed,
                p.Position, p.Velocity, p.Mass); entity.Color = (uint)p.Color;
            // Existing owner field is zero for unknown feed provenance and
            // one-based for a known producer. Body owner slots stay zero-based.
            if(i>=sim.Config.FoodCount)entity.OwnerSlot=(uint)(sim.FeedProducerSlots[i-sim.Config.FoodCount]+1);
            entities.Add(WithBounds(entity, p.Position, IngestionRules.Radius(p.Mass)));
        }
        for (int i = 0; i < sim.Viruses.Length; i++)
        {
            if (!sim.VirusActive[i]) continue;
            entities.Add(WithBounds(Make(3, i, sim.VirusGenerations[i], EntityKind.Virus, sim.Viruses[i],
                sim.VirusVelocity[i], sim.VirusMass[i]), sim.Viruses[i], IngestionRules.Radius(sim.VirusMass[i])));
        }
        var names = spec.Members.ToDictionary(member => member.PlayerSlot, member => member.Nickname);
        var players = new PlayerView[sim.Config.Players];
        for (int slot = 0; slot < players.Length; slot++) players[slot] = new PlayerView { Slot = (uint)slot,
            Nickname = names.GetValueOrDefault(slot, "球友" + (slot + 1)), TeamId = sim.Config.ExternalTeamId(slot),
            Mass = Mass(sim.PlayerMass[slot]), SpawnVersion = (uint)sim.SpawnVersions[slot],
            RespawnTicks = (uint)Math.Ceiling(sim.RespawnRemaining(slot) / MatchConfig.Step), Bot = !sim.IsHumanControlled(slot) };
        var views = new ViewRect?[sim.Config.Players];
        for (int slot = 0; slot < views.Length; slot++) if (alive[slot]) views[slot] = new ViewRect {
            MinX = Q(Math.Max(0, minX[slot] - 35)), MinY = Q(Math.Max(0, minY[slot] - 35)),
            MaxX = Q(Math.Min(sim.Config.WorldSize, maxX[slot] + 35)), MaxY = Q(Math.Min(sim.Config.WorldSize, maxY[slot] + 35)) };
        var records = entities.ToArray();
        int[]? anchors=null;
        Dictionary<int, PlayerView[]>? teamPlayers = null;
        if(sim.Config.Mode==GameMode.Teams)
        {
            teamPlayers = new Dictionary<int, PlayerView[]>();
            for (int owner = 0; owner < players.Length; owner++)
            {
                int team = players[owner].TeamId;
                if (team <= 0 || !alive[owner]) continue;
                if (!teamPlayers.TryGetValue(team, out var roster))
                    teamPlayers.Add(team, roster = (PlayerView[])players.Clone());
                var player = players[owner].Clone();
                player.TeamLocation = new TeamLocation {
                    X = Q(Math.Clamp((minX[owner] + maxX[owner]) * .5f, 0, sim.Config.WorldSize)),
                    Y = Q(Math.Clamp((minY[owner] + maxY[owner]) * .5f, 0, sim.Config.WorldSize)) };
                roster[owner] = player;
            }
            anchors=Enumerable.Repeat(-1,sim.Config.Players).ToArray();
            for(int index=0;index<records.Length;index++)
            {
                var record=records[index].Record;if(record.Kind!=EntityKind.Body) continue;
                int owner=(int)record.OwnerSlot,previous=anchors[owner];
                if(previous<0||record.Mass>records[previous].Record.Mass) anchors[owner]=index;
            }
        }
        return new WorldSnapshot((uint)sim.Tick, sim.Config.WorldSize, records, players, views,
            WorldSpatialIndex.Build(records, sim.Config.Players, sim.Config.WorldSize, Scale)) {TeamAnchors=anchors, TeamPlayers=teamPlayers};
    }

    private static WorldEntity WithBounds(Entity entity, V2 position, float radius) => new(entity,
        Q(position.X - radius), Q(position.Y - radius), Q(position.X + radius), Q(position.Y + radius));

    private static Entity Make(uint type, int slot, int generation, EntityKind kind, V2 position, V2 velocity, float mass) =>
        new() { EntityId = ((ulong)type << 32) | (uint)(slot + 1), LifeGeneration = (uint)generation,
            Kind = kind, X = Q(position.X), Y = Q(position.Y), VelocityX = Q(velocity.X), VelocityY = Q(velocity.Y), Mass = Mass(mass) };

    public static SceneBaseline Baseline(ViewSnapshot view, MatchSimulation sim, int controlled, uint stateId, uint viewCoe = 0)
    {
        var result = new SceneBaseline { StateId = stateId, ObservedSlot = view.ObservedSlot, ControlledSlot = controlled,
            PlayersCount = (uint)sim.Config.Players, Mode = sim.Config.Mode == GameMode.Teams ? "teams" : "free",
            DurationTicks = (uint)Math.Ceiling(sim.Config.Duration / MatchConfig.Step), WorldSize = (uint)Q(sim.Config.WorldSize),
            FoodCapacity = (uint)sim.Config.FoodCount, StepMillis = 40, CoordinateScale = Scale, MassScale = Scale,
            SimulationVersion = MatchSimulation.WireSimulationVersion(sim.Config), View = view.View, StateSha256 = view.Hash,
            TeamLocations = view.TeamLocations, ViewCoe = viewCoe,
            InteractionSchedule = (uint)sim.Config.Interactions, DecayPolicy = (uint)sim.Config.Decay,
            VirusCapacityPolicy = (uint)sim.Config.VirusCapacity };
        result.OwnedPrediction = view.OwnedPrediction?.Clone();
        result.Entities.Add(view.OrderedEntities); result.Players.Add(view.Players);
        return result;
    }

    public static Network.V1.SceneDelta Delta(ViewSnapshot previous, ViewSnapshot current,
        MatchSimulation sim, uint baseStateId, uint stateId, bool compact = false, uint viewCoe = 0)
    {
        var result = new Network.V1.SceneDelta { BaseStateId = baseStateId, StateId = stateId, View = current.View, StateSha256 = current.Hash,
            OwnedPrediction = current.OwnedPrediction?.Clone(), ViewCoe = viewCoe };
        // Both snapshots keep immutable entity records in canonical EntityId
        // order. Merge the two arrays once instead of sorting and probing two
        // dictionaries for every subscription on every simulation tick.
        int currentIndex = 0, previousIndex = 0;
        while (currentIndex < current.OrderedEntities.Length || previousIndex < previous.OrderedEntities.Length)
        {
            if (previousIndex >= previous.OrderedEntities.Length ||
                (currentIndex < current.OrderedEntities.Length &&
                 current.OrderedEntities[currentIndex].EntityId < previous.OrderedEntities[previousIndex].EntityId))
            {
                result.Upserts.Add(current.OrderedEntities[currentIndex++]);
                continue;
            }
            if (currentIndex >= current.OrderedEntities.Length ||
                previous.OrderedEntities[previousIndex].EntityId < current.OrderedEntities[currentIndex].EntityId)
            {
                var old = previous.OrderedEntities[previousIndex++];
                result.Removals.Add(new EntityRemoval { EntityId = old.EntityId,
                    LifeGeneration = old.LifeGeneration, Hidden = StillAlive(sim, old) });
                continue;
            }
            var entity = current.OrderedEntities[currentIndex++];
            var basis = previous.OrderedEntities[previousIndex++];
            if (!entity.Equals(basis))
            {
                var motion = compact ? EntityMotionCodec.Create(basis, entity) : null;
                if (motion != null && motion.CalculateSize() < entity.CalculateSize()) result.Motions.Add(motion);
                else result.Upserts.Add(entity);
            }
        }
        for (int i = 0; i < current.Players.Length; i++)
            if (!current.Players[i].Equals(previous.Players[i])) result.Players.Add(current.Players[i]);
        return result;
    }

    private static bool StillAlive(MatchSimulation sim, Entity entity)
    {
        int slot = (int)(entity.EntityId & uint.MaxValue) - 1;
        return entity.Kind switch
        {
            EntityKind.Body => sim.Bodies[slot].Active && sim.Bodies[slot].Generation == entity.LifeGeneration,
            EntityKind.Food or EntityKind.Feed => sim.Pellets[slot].Active && sim.Pellets[slot].LifeGeneration == entity.LifeGeneration,
            EntityKind.Virus => sim.VirusActive[slot] && sim.VirusGenerations[slot] == entity.LifeGeneration,
            _ => false
        };
    }
}
