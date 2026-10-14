using System.Collections.Generic;

namespace Ball.Domain
{
    /// <summary>
    /// Keeps transport sequencing outside MatchSimulation. Snapshots and
    /// deltas mutate through the same boundary, while explicitly numbered
    /// events are applied once.
    /// </summary>
    public sealed class SceneAuthorityAdapter
    {
        private const int MaxRememberedEvents = 4096;
        private readonly HashSet<long> appliedEvents = new HashSet<long>();
        private readonly Queue<long> appliedEventOrder = new Queue<long>();
        private int sceneGeneration;
        public readonly MatchSimulation Simulation;

        public SceneAuthorityAdapter(MatchSimulation simulation)
        { Simulation = simulation; }

        public int SceneGeneration { get { return sceneGeneration; } }

        public void BeginScene(int generation)
        {
            if (generation == sceneGeneration) return;
            sceneGeneration = generation;
            appliedEvents.Clear();
            appliedEventOrder.Clear();
        }

        public void ResetScene()
        {
            sceneGeneration++;
            appliedEvents.Clear();
            appliedEventOrder.Clear();
        }

        public bool ApplyDelta(SceneDelta delta)
        { return Simulation.ApplySceneDelta(delta); }

        public bool ApplyEvent(SceneEvent sceneEvent)
        {
            long key = sceneEvent.EventId < 0 ? -1 : (((long)sceneGeneration << 32) ^ (uint)sceneEvent.EventId);
            if (key >= 0 && appliedEvents.Contains(key)) return false;
            bool applied = Simulation.ApplySceneEvent(sceneEvent);
            if (applied && key >= 0)
            {
                appliedEvents.Add(key);
                appliedEventOrder.Enqueue(key);
                while (appliedEventOrder.Count > MaxRememberedEvents)
                    appliedEvents.Remove(appliedEventOrder.Dequeue());
            }
            return applied;
        }
    }
}
