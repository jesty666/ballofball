namespace Ball.Domain
{
    /// <summary>
    /// Zero-copy read contract for presentation and replay consumers.
    /// Implementations own the arrays; consumers must never mutate them.
    /// </summary>
    public interface IMatchReadModel
    {
        MatchConfig Config { get; }
        Body[] Bodies { get; }
        Pellet[] Pellets { get; }
        V2[] Viruses { get; }
        V2[] VirusPrevious { get; }
        V2[] VirusVelocity { get; }
        float[] VirusMass { get; }
        bool[] VirusActive { get; }
        int[] SpawnVersions { get; }
        int StaticFoodVersion { get; }
        int Team(int owner);
        int TeamCount { get; }
        float[] TeamMass { get; }
        V2[] TeamCenters { get; }
        int TeamRank(int owner);
    }
}
