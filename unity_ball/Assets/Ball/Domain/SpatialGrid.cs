using System;

namespace Ball.Domain
{
    // Intrusive lists avoid allocating per-cell collections during every tick.
    public sealed class SpatialGrid
    {
        private readonly int[] heads;
        private int[] next;
        private readonly int width;
        private readonly float cellSize;
        public SpatialGrid(int capacity, float worldSize, float cellSize = 5)
        {
            this.cellSize = cellSize; width = (int)Math.Ceiling(worldSize / cellSize);
            heads = new int[width * width]; next = new int[capacity]; Clear();
        }
        public int Cell(float x) { return Math.Max(0, Math.Min(width - 1, (int)(x / cellSize))); }
        public void Clear() { for (int i = 0; i < heads.Length; i++) heads[i] = -1; }
        public void EnsureCapacity(int capacity)
        {
            if (capacity <= next.Length) return;
            Array.Resize(ref next, capacity);
        }
        public void Insert(int id, V2 position)
        { int cell = Cell(position.Y) * width + Cell(position.X); next[id] = heads[cell]; heads[cell] = id; }
        public int First(int x, int y) { return heads[y * width + x]; }
        public int Next(int id) { return next[id]; }
    }
}
