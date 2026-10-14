using System.Buffers;
using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;

namespace Ball.RoomServer;

public sealed record ViewSnapshot(uint Tick, uint ObservedSlot, Dictionary<ulong, Entity> Entities,
    PlayerView[] Players, ViewRect View, ByteString Hash)
{
    // Entity records are immutable for the lifetime of this snapshot. Keep the
    // canonical order beside the dictionary so each subscriber does not sort
    // the same AOI again while building baselines and deltas.
    private Entity[]? orderedEntities;
    public Entity[] OrderedEntities
    {
        get => orderedEntities ??= Entities.Values.OrderBy(entity => entity.EntityId).ToArray();
        internal init => orderedEntities = value;
    }
}

// Entity protobuf records are immutable after a simulation tick is published.
// Build them once per tick, then let each subscription only perform AOI filtering.
public sealed record WorldEntity(Entity Record, int MinX, int MinY, int MaxX, int MaxY);

// The actor is single-threaded, so the index can reuse its mark buffer and candidate list
// for each subscription without allocating one collection per AOI projection.
public sealed class WorldSpatialIndex
{
    private const int CellWorldUnits = 16;
    private readonly int scale;
    private readonly int width;
    private readonly int[][] cells;
    private readonly int[][] ownedBodies;
    private readonly int[] marks;
    private readonly List<int> candidates = new();
    private int queryVersion;

    private WorldSpatialIndex(int scale, int width, int[][] cells, int[][] ownedBodies, int entityCount)
    {
        this.scale = scale; this.width = width; this.cells = cells; this.ownedBodies = ownedBodies;
        marks = new int[entityCount];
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
    {
        if (++queryVersion == int.MaxValue) { Array.Clear(marks, 0, marks.Length); queryVersion = 1; }
        candidates.Clear();
        int minX = ClampCell(view.MinX / scale, width), minY = ClampCell(view.MinY / scale, width);
        int maxX = ClampCell(view.MaxX / scale, width), maxY = ClampCell(view.MaxY / scale, width);
        for (int y = minY; y <= maxY; y++) for (int x = minX; x <= maxX; x++)
            foreach (int index in cells[y * width + x]) if (marks[index] != queryVersion)
            { marks[index] = queryVersion; candidates.Add(index); }
        if (observed >= 0 && observed < ownedBodies.Length)
            foreach (int index in ownedBodies[observed]) if (marks[index] != queryVersion)
            { marks[index] = queryVersion; candidates.Add(index); }
        // CaptureWorld emits entities in EntityId order. Sorting the reusable
        // index list lets Capture build its canonical array directly without
        // allocating an OrderBy iterator and a second temporary array.
        candidates.Sort();
        return candidates;
    }
}

public sealed record WorldSnapshot(uint Tick, float WorldSize, WorldEntity[] Entities, PlayerView[] Players,
    ViewRect?[] Views, WorldSpatialIndex Index);

public static class SceneReplication
{
    public const int Scale = 1024;
    public const string SimulationVersion = "ball-domain-network-1";
    private static int Q(float value) => checked((int)Math.Round(value * Scale, MidpointRounding.AwayFromZero));
    private static uint Mass(float value) => checked((uint)Math.Max(0, Q(value)));

    public static ViewSnapshot Capture(MatchSimulation sim, RoomSpec spec, int observed, ViewRect? lastView)
    {
        return Capture(CaptureWorld(sim, spec), observed, lastView);
    }

    public static ViewSnapshot Capture(WorldSnapshot world, int observed, ViewRect? lastView)
    {
        if (observed < 0 || observed >= world.Views.Length) throw new ArgumentOutOfRangeException(nameof(observed));
        var ownView = world.Views[observed];
        var view = ownView?.Clone() ?? lastView?.Clone() ?? new ViewRect { MinX = 0, MinY = 0,
            MaxX = Q(world.WorldSize), MaxY = Q(world.WorldSize) };
        var indices = world.Index.Collect(view, observed);
        int visibleCount = 0;
        foreach (int index in indices)
        {
            var item = world.Entities[index];
            if (item.MaxX >= view.MinX && item.MaxY >= view.MinY && item.MinX <= view.MaxX && item.MinY <= view.MaxY)
                visibleCount++;
        }
        var entities = new Dictionary<ulong, Entity>(visibleCount);
        var orderedEntities = new Entity[visibleCount];
        int orderedCount = 0;
        foreach (int index in indices)
        {
            var item = world.Entities[index];
            if (item.MaxX < view.MinX || item.MaxY < view.MinY || item.MinX > view.MaxX || item.MinY > view.MaxY)
                continue;
            entities.Add(item.Record.EntityId, item.Record);
            orderedEntities[orderedCount++] = item.Record;
        }
        var canonical = new CanonicalState { ServerTick = world.Tick, ObservedSlot = (uint)observed, View = view };
        canonical.Entities.Add(orderedEntities); canonical.Players.Add(world.Players);
        return new ViewSnapshot(world.Tick, (uint)observed, entities, world.Players, view,
            HashCanonical(canonical)) { OrderedEntities = orderedEntities };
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
            entity.OwnerSlot = (uint)b.Owner; entity.MergeTick = (uint)Math.Ceiling(Math.Max(0, b.MergeAt) / MatchConfig.Step);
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
        return new WorldSnapshot((uint)sim.Tick, sim.Config.WorldSize, records, players, views,
            WorldSpatialIndex.Build(records, sim.Config.Players, sim.Config.WorldSize, Scale));
    }

    private static WorldEntity WithBounds(Entity entity, V2 position, float radius) => new(entity,
        Q(position.X - radius), Q(position.Y - radius), Q(position.X + radius), Q(position.Y + radius));

    private static Entity Make(uint type, int slot, int generation, EntityKind kind, V2 position, V2 velocity, float mass) =>
        new() { EntityId = ((ulong)type << 32) | (uint)(slot + 1), LifeGeneration = (uint)generation,
            Kind = kind, X = Q(position.X), Y = Q(position.Y), VelocityX = Q(velocity.X), VelocityY = Q(velocity.Y), Mass = Mass(mass) };

    public static SceneBaseline Baseline(ViewSnapshot view, MatchSimulation sim, int controlled, uint stateId)
    {
        var result = new SceneBaseline { StateId = stateId, ObservedSlot = view.ObservedSlot, ControlledSlot = controlled,
            PlayersCount = (uint)sim.Config.Players, Mode = sim.Config.Mode == GameMode.Teams ? "teams" : "free",
            DurationTicks = (uint)Math.Ceiling(sim.Config.Duration / MatchConfig.Step), WorldSize = (uint)Q(sim.Config.WorldSize),
            FoodCapacity = (uint)sim.Config.FoodCount, StepMillis = 40, CoordinateScale = Scale, MassScale = Scale,
            SimulationVersion = SimulationVersion, View = view.View, StateSha256 = view.Hash };
        result.Entities.Add(view.OrderedEntities); result.Players.Add(view.Players);
        return result;
    }

    public static Network.V1.SceneDelta Delta(ViewSnapshot previous, ViewSnapshot current,
        MatchSimulation sim, uint baseStateId, uint stateId, bool compact = false)
    {
        var result = new Network.V1.SceneDelta { BaseStateId = baseStateId, StateId = stateId, View = current.View, StateSha256 = current.Hash };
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
