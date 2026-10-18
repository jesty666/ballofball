using Ball.Network.V1;
using Ball.RoomServer;

internal static class SpatialIndexQueryChecks
{
    public static void Run()
    {
        const int scale = SceneReplication.Scale, players = 5;
        int queries = 0; var random = new Random(60616);
        foreach (int worldSize in new[] { 1, 16, 17, 250 })
        foreach (int count in new[] { 0, 1, 63, 64, 65, 127, 128, 129, 3000 })
        {
            var entities = new WorldEntity[count];
            for (int i = 0; i < count; i++)
            {
                int x = random.Next(-50, worldSize + 51) * scale;
                int y = random.Next(-50, worldSize + 51) * scale;
                int span = (i % 31 == 0 ? worldSize * 2 : random.Next(0, 41)) * scale;
                entities[i] = new WorldEntity(new Entity { EntityId = (1UL << 32) | (uint)i + 1,
                    Kind = (EntityKind)(i % 4), OwnerSlot = (uint)(i % (players + 2)) }, x, y, x + span, y + span);
            }
            var index = WorldSpatialIndex.Build(entities, players, worldSize, scale);
            int width = Math.Max(1, (int)Math.Ceiling(worldSize / 16d));
            int Cell(int coordinate) => Math.Clamp(coordinate / (scale * 16), 0, width - 1);
            for (int sample = 0; sample < 30; sample++)
            foreach (int observed in new[] { -1, 0, 4, 5, 300 })
            {
                var view = sample % 5 == 0 ? new ViewRect { MaxX = worldSize * scale, MaxY = worldSize * scale } :
                    new ViewRect { MinX = random.Next(-50, worldSize + 51) * scale - 1,
                        MinY = random.Next(-50, worldSize + 51) * scale + 1,
                        MaxX = random.Next(-50, worldSize + 51) * scale + 1,
                        MaxY = random.Next(-50, worldSize + 51) * scale - 1 };
                int left = Cell(view.MinX), right = Cell(view.MaxX), bottom = Cell(view.MinY), top = Cell(view.MaxY);
                // Independent broad-phase definition: an entity's covered cell
                // rectangle intersects the queried cell rectangle, or it is an
                // explicitly observed owner's body. Linear order is canonical.
                var expected = Enumerable.Range(0, count).Where(i => {
                    var entity = entities[i];
                    return observed >= 0 && observed < players && entity.Record.Kind == EntityKind.Body && entity.Record.OwnerSlot == observed ||
                        left <= right && bottom <= top && Cell(entity.MinX) <= right && Cell(entity.MaxX) >= left &&
                        Cell(entity.MinY) <= top && Cell(entity.MaxY) >= bottom;
                }).ToArray();
                var actual = index.Collect(view, observed).ToArray();
                if (!expected.SequenceEqual(actual) || !actual.SequenceEqual(index.Collect(view, observed)))
                    throw new InvalidOperationException($"Spatial query differs: size={worldSize},count={count},sample={sample},owner={observed}");
                queries += 2;
            }
        }
        Console.WriteLine($"SPATIAL_INDEX_QUERY_CHECKS PASS queries={queries} independent_cell_intersection_reference " +
            "empty_word_boundaries_cross_cell_dedup_owner_only_invalid_owner_inverted_view_clamped_edges_reset_sorted_order");
    }
}
