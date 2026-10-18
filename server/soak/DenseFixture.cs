using System.Security.Cryptography;
using Ball.Domain;
using Ball.RoomServer;

namespace Ball.Soak;

internal static class DenseFixture
{
    // This is an explicitly synthetic initial layout, not a production spawn
    // rule. Native splits create the eight mothers and their actual merge
    // deadlines. Runtime clients must create the other eight per owner.
    public static async Task<object> Write(string directory, string output, RoomSpec spec)
    {
        if (spec.Mode is not ("free" or "teams") || (spec.Mode == "teams" ? spec.Players != 40 : spec.Players is not (50 or 60)))
            throw new ArgumentException("Dense seed requires a supported full-capacity room", nameof(spec));
        var template = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4364, players: 1,
            foodCount: 0, playerStartMass: 8192, uniformStartMass: true));
        Array.Clear(template.VirusActive);
        template.Step(new PlayerCommand { Direction = new V2(1, 0) });
        for (int action = 0; action < 3; action++)
            template.Step(new PlayerCommand { Direction = new V2(1, 0), Split = true });
        if (template.Bodies.Count(body => body.Active) != 8) throw new InvalidOperationException("Native eight-mother seed failed");

        var simulation = new MatchSimulation(new MatchConfig(spec.Mode == "teams" ? GameMode.Teams : GameMode.Free, seed: spec.Seed, duration:spec.DurationSeconds, players: spec.Players,
            foodCount: spec.FoodCount, playerStartMass: spec.PlayerStartMass, uniformStartMass: true));
        var checkpoint = simulation.CaptureCheckpoint();
        checkpoint.Tick = template.Tick; checkpoint.Generation = 0;
        Array.Clear(checkpoint.Bodies);
        for (int owner = 0; owner < spec.Players; owner++)
        {
            checkpoint.HumanControlled[owner] = true;
            checkpoint.Directions[owner] = new V2();
            for (int fragment = 0; fragment < 8; fragment++)
            {
                var body = template.Bodies[fragment];
                // Eight disjoint regions, sized for the selected player count.
                // This synthetic layout does not prevent later real ingestion.
                int rowsPerRegion = (spec.Players + 4) / 5;
                int column = (fragment % 4) * 5 + (owner % 5 + fragment * 2) % 5;
                int row = (fragment / 4) * rowsPerRegion + (owner / 5 + fragment * 3) % rowsPerRegion;
                float spacing = 234f / Math.Max(20, rowsPerRegion * 2);
                body.Owner = owner; body.ExternalId = -1; body.Generation = ++checkpoint.Generation;
                body.Position = body.Previous = new V2(8 + column * spacing, 8 + row * spacing);
                checkpoint.Bodies[owner * 16 + fragment] = body;
            }
        }
        // Keep eight native viruses active, but put this seed's hazards outside
        // the dense layout. Nothing removes/repositions them after startup.
        int virus = 0;
        for (int index = 0; index < checkpoint.VirusActive.Length; index++)
            if (checkpoint.VirusActive[index])
            {
                V2 position = new(2 + (virus % 4) * 82, virus < 4 ? 2 : 248);
                checkpoint.Viruses[index] = checkpoint.VirusPrevious[index] = position; virus++;
            }
        simulation.RestoreCheckpoint(checkpoint);
        checkpoint = simulation.CaptureCheckpoint();
        if (checkpoint.Bodies.Count(body => body.Active) != spec.Players * 8 || checkpoint.Bodies.Any(body => body.Active && body.Mass != 1024))
            throw new InvalidOperationException("Dense seed is not eight native 1024-mass mothers per owner");
        await using (var store = new RoomCheckpointStore(directory))
            await store.EnqueueDurableAsync(spec, checkpoint, new RoomAdmissionCheckpoint());
        byte[] seed = await File.ReadAllBytesAsync(Directory.GetFiles(directory, "*.json").Single());
        await File.WriteAllBytesAsync(Path.Combine(output, "dense-seed.json"), seed);
        return new { initialBodies = spec.Players * 8, targetBodies = spec.Players * 16, mode = spec.Mode, players = spec.Players, mothersPerOwner = 8, motherMass = 1024,
            ownerMass = 8192, nativePreparationSteps = template.Tick, nativePreparationSplits = 3,
            layout = "Eight regions on a capacity-scaled in-world lattice; each owner occupies all eight regions", checkpointFormat = 2, sha256 = Convert.ToHexString(SHA256.HashData(seed)).ToLowerInvariant(),
            scope = "Synthetic starting positions and peripheral hazards; native split mass, velocity, generations and merge deadlines. No runtime replenishment, merge extension, collision override or mass injection." };
    }
}
