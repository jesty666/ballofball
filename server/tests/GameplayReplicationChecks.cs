using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

internal static class GameplayReplicationChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    private sealed class Fixture
    {
        public readonly MatchSimulation Simulation;
        public readonly PlayerCommand[] Commands = new PlayerCommand[3];
        public readonly ReplicatedScene[] Clients = [new(), new(), new()];
        public readonly Ball.Network.V1.SceneDelta?[] LastDeltas = new Ball.Network.V1.SceneDelta?[3];
        private readonly ViewSnapshot?[] sent = new ViewSnapshot?[3];
        private readonly uint[] states = new uint[3];
        private readonly uint[] baselines = new uint[3];
        private readonly RoomSpec spec;
        private readonly bool compact;
        public int Commits { get; private set; }

        public Fixture(GameMode mode = GameMode.Free, bool compact = false)
        {
            this.compact = compact;
            Simulation = new MatchSimulation(new MatchConfig(mode, players: 3, foodCount: 6,
                playerStartMass: 400, uniformStartMass: true));
            spec = new RoomSpec("LIFECYCLE", "LIFECYCLE", 1, mode == GameMode.Teams ? "teams" : "free", 3, 6, 400,
                [new("a", 0, "指南针"), new("b", 1, "番茄"), new("c", 2, "足球")]);
            // Expire spawn protection without modifying the production clock/rules.
            for (int owner = 0; owner < 3; owner++) Simulation.SetHumanControlled(owner, true);
            for (int tick = 0; tick < 52; tick++) Step();
            for (int owner = 0; owner < 3; owner++) Place(owner * 16, new V2(90 + owner * 12, 100));
            for (int index = 0; index < Simulation.Config.FoodCount; index++)
                Simulation.Pellets[index].Position = new V2(10 + index * 3, 10);
            Deliver();
        }

        public void Place(int slot, V2 position)
        {
            Simulation.Bodies[slot].Position = Simulation.Bodies[slot].Previous = position;
            Simulation.Bodies[slot].Velocity = new V2();
        }

        public void Step(bool viruses = false)
        {
            if (!viruses) Array.Clear(Simulation.VirusActive);
            Simulation.Step(Commands);
            Array.Clear(Commands);
        }

        public Ball.Network.V1.SceneDelta? Deliver(bool baseline = false)
        {
            var world = SceneReplication.CaptureWorld(Simulation, spec);
            Ball.Network.V1.SceneDelta? first = null;
            for (int observer = 0; observer < Clients.Length; observer++)
            {
                var view = SceneReplication.Capture(world, observer, sent[observer]?.View);
                uint state = ++states[observer];
                var envelope = new Envelope { ProtocolVersion = 1, RoomId = spec.RoomId, RoomGeneration = 1,
                    SessionGeneration = 1, SubscriptionGeneration = 1, ServerTick = world.Tick };
                if (baseline || sent[observer] is null)
                {
                    baselines[observer]++;
                    envelope.Baseline = SceneReplication.Baseline(view, Simulation, observer, state);
                    LastDeltas[observer] = null;
                }
                else
                {
                    envelope.Delta = SceneReplication.Delta(sent[observer]!, view, Simulation, state - 1, state, compact);
                    LastDeltas[observer] = envelope.Delta;
                    if (observer == 0) first = envelope.Delta;
                }
                envelope.BaselineId = baselines[observer];
                // Include the actual production serialization and parser, not only DTO projection.
                var reply = Clients[observer].Apply(Envelope.Parser.ParseFrom(envelope.ToByteArray()));
                Check(reply.Committed.StateId == state && reply.Committed.StateSha256.Equals(view.Hash), "Gameplay commit mismatch");
                Verify(Simulation, view, Clients[observer]);
                sent[observer] = view; Commits++;
            }
            return first;
        }

        private static void Verify(MatchSimulation simulation, ViewSnapshot view, ReplicatedScene client)
        {
            const float tolerance = 1f / SceneReplication.Scale;
            Check(client.HumanPlayerCount == Enumerable.Range(0,simulation.Config.Players).Count(simulation.IsHumanControlled),
                "Human population differs from the complete authoritative roster");
            for (int owner = 0; owner < simulation.Config.Players; owner++)
            {
                Check(Math.Abs(client.PlayerMass[owner] - simulation.PlayerMass[owner]) <= tolerance, "Player mass not authoritative");
                Check(client.SpawnVersions[owner] == simulation.SpawnVersions[owner], "Respawn generation mismatch");
                Check(Math.Abs(client.RespawnSeconds[owner] - simulation.RespawnRemaining(owner)) <= MatchConfig.Step + .0001f,
                    "Respawn countdown mismatch");
            }
            for (int slot = 0; slot < simulation.Bodies.Length; slot++)
            {
                var source = simulation.Bodies[slot]; var target = client.Bodies[slot];
                bool visible = view.Entities.ContainsKey((1ul << 32) | (uint)(slot + 1));
                Check(target.Active == visible && (!visible || source.Active), "Body existence mismatch");
                if (!visible) continue;
                Check(target.Owner == source.Owner && target.Generation == source.Generation, "Body ownership/life mismatch");
                Check(Math.Abs(target.Position.X - source.Position.X) <= tolerance && Math.Abs(target.Position.Y - source.Position.Y) <= tolerance &&
                    Math.Abs(target.Mass - source.Mass) <= tolerance &&
                    Math.Abs(target.Velocity.X - source.Velocity.X) <= tolerance && Math.Abs(target.Velocity.Y - source.Velocity.Y) <= tolerance,
                    "Body position, mass or velocity mismatch");
                Check(target.MergeAt + .0001f >= source.MergeAt && target.MergeAt - source.MergeAt <= MatchConfig.Step + .0001f,
                    "Merge deadline changed by replication");
            }
            for (int slot = 0; slot < simulation.Pellets.Length; slot++)
            {
                var source = simulation.Pellets[slot]; var target = client.Pellets[slot];
                bool visible = view.Entities.ContainsKey((2ul << 32) | (uint)(slot + 1));
                Check(target.Active == visible && (!visible || source.Active), "Food/feed existence mismatch");
                if (!visible) continue;
                Check(target.LifeGeneration == source.LifeGeneration && target.Color == source.Color &&
                    Math.Abs(target.Mass - source.Mass) <= tolerance && Math.Abs(target.Position.X - source.Position.X) <= tolerance &&
                    Math.Abs(target.Position.Y - source.Position.Y) <= tolerance, "Food/feed projection mismatch");
            }
            for (int slot = 0; slot < simulation.Viruses.Length; slot++)
            {
                bool visible = view.Entities.ContainsKey((3ul << 32) | (uint)(slot + 1));
                Check(client.VirusActive[slot] == visible, "Virus existence mismatch");
                if (visible) Check(simulation.VirusActive[slot] && Math.Abs(client.VirusMass[slot] - simulation.VirusMass[slot]) <= tolerance &&
                    Math.Abs(client.Viruses[slot].X - simulation.Viruses[slot].X) <= tolerance &&
                    Math.Abs(client.Viruses[slot].Y - simulation.Viruses[slot].Y) <= tolerance, "Virus projection mismatch");
            }
        }
    }

    public static void Run()
    {
        RunMode(false); RunMode(true);
    }

    private static void RunMode(bool compact)
    {
        int commits = 0;
        var food = new Fixture(compact: compact);
        int oldFoodLife = food.Simulation.Pellets[0].LifeGeneration;
        food.Simulation.Pellets[0].Position = food.Simulation.Bodies[0].Position;
        food.Step();
        Check(!food.Simulation.Pellets[0].Active, "Food contact fixture did not consume food");
        // Publish the visible food before contact in a separate fixture below; this one also tests a slot that was outside AOI.
        food.Deliver(); food.Step(); food.Deliver();
        Check(food.Simulation.Pellets[0].Active && food.Simulation.Pellets[0].LifeGeneration != oldFoodLife, "Food did not respawn with a fresh life");
        food.Simulation.Pellets[0].Position = food.Simulation.Bodies[0].Position + new V2(10, 0);
        food.Deliver(true); food.Simulation.Pellets[0].Position = food.Simulation.Bodies[0].Position;
        food.Step(); var eatenFood = food.Deliver()!;
        Check(eatenFood.Removals.Any(record => record.EntityId == (2ul << 32 | 1) && !record.Hidden), "Food ingestion was encoded as AOI hide");
        commits += food.Commits;

        var actions = new Fixture(compact: compact);
        actions.Commands[0] = new PlayerCommand { Direction = new V2(1, 0) };
        actions.Step(); actions.Deliver();
        actions.Commands[0] = new PlayerCommand { Direction = new V2(1, 0), Split = true, SplitRatio = .5f };
        actions.Step(); var split = actions.Deliver()!;
        Check(actions.Simulation.Bodies.Take(16).Count(body => body.Active) == 2 &&
            split.Upserts.Any(entity => entity.Kind == EntityKind.Body && entity.EntityId == (1ul << 32 | 2)),
            "Split birth absent from serialized delta");
        // The native scene permits feed ingestion in its birth tick. Publish
        // the split first, then launch perpendicular to the siblings' split
        // axis so both real spores survive for the replication observation.
        actions.Commands[0] = new PlayerCommand { Direction = new V2(0, 1), Feed = true };
        actions.Step(); var fed = actions.Deliver()!;
        int splitBodies=actions.Simulation.Bodies.Take(16).Count(body => body.Active), splitFeeds=actions.Simulation.Pellets.Skip(6).Count(pellet => pellet.Active);
        Check(splitBodies == 2 && splitFeeds == 2, "Split/feed fixture did not keep expected entities bodies="+splitBodies+" feeds="+splitFeeds);
        Check(fed.Upserts.Count(entity => entity.Kind == EntityKind.Feed) == 2 &&
            actions.Simulation.Pellets.Skip(6).Where(pellet => pellet.Active).All(pellet => pellet.SpawnTick == actions.Simulation.Tick),
            "Live feed births absent from serialized delta");
        int feedLife = actions.Simulation.Pellets[6].LifeGeneration;
        actions.Simulation.Pellets[6].Position = actions.Simulation.Bodies[16].Position;
        actions.Simulation.Pellets[6].Velocity = new V2();
        actions.Step(); var consumedFeed = actions.Deliver()!;
        Check(consumedFeed.Removals.Any(record => record.EntityId == (2ul << 32 | 7) && !record.Hidden), "Feed ingestion was encoded as AOI hide");
        for (int tick = 0; tick < 5; tick++) actions.Step();
        actions.Commands[0] = new PlayerCommand { Direction = new V2(0, 1), Feed = true };
        actions.Step(); var reusedFeed = actions.Deliver()!;
        Check(actions.Simulation.Pellets[6].Active && actions.Simulation.Pellets[6].LifeGeneration != feedLife &&
            reusedFeed.Upserts.Any(entity => entity.Kind == EntityKind.Feed && entity.EntityId == (2ul << 32 | 7) &&
                entity.LifeGeneration == actions.Simulation.Pellets[6].LifeGeneration), "Feed slot reused without a serialized new life");
        commits += actions.Commits;

        var merge = new Fixture(compact: compact);
        merge.Place(16, new V2(180, 180)); merge.Place(32, new V2(210, 210));
        merge.Commands[0] = new PlayerCommand { Direction = new V2(1, 0) }; merge.Step();
        merge.Commands[0] = new PlayerCommand { Direction = new V2(1, 0), Split = true, SplitRatio = .5f };
        merge.Step(); merge.Deliver();
        Check(merge.Simulation.Bodies.Take(16).Count(body => body.Active) == 2, "Merge fixture did not split");
        float deadline = merge.Simulation.Bodies.Take(16).Where(body => body.Active).Max(body => body.MergeAt);
        merge.Place(0, new V2(90, 100)); merge.Place(1, new V2(90, 100)); merge.Step(); merge.Deliver();
        Check(merge.Simulation.Bodies.Take(16).Count(body => body.Active) == 2, "Protected fragments merged early");
        while (merge.Simulation.Elapsed <= deadline + MatchConfig.Step) merge.Step();
        foreach (int slot in Enumerable.Range(0, 16).Where(slot => merge.Simulation.Bodies[slot].Active)) merge.Place(slot, new V2(90, 100));
        merge.Step(); var merged = merge.Deliver()!;
        Check(merge.Simulation.Bodies.Take(16).Count(body => body.Active) == 1 &&
            merged.Removals.Any(record => record.EntityId >> 32 == 1 && !record.Hidden), "Protected split fragments did not merge/replicate");
        commits += merge.Commits;

        var death = new Fixture(compact: compact);
        // Off-screen AI and a human waiting to respawn still occupy one seat
        // each. A later bot-to-human replacement arrives through PlayerView.
        death.Simulation.SetHumanControlled(2,false);death.Place(32,new V2(240,240));death.Deliver();
        Check(death.Clients.All(client=>client.HumanPlayerCount==2),"Mixed population missing outside AOI");
        int oldLife = death.Simulation.Bodies[16].Generation, oldSpawn = death.Simulation.SpawnVersions[1];
        death.Simulation.Bodies[16].Mass = 40; death.Place(16, death.Simulation.Bodies[0].Position);
        death.Step(); var eatenBody = death.Deliver()!;
        Check(!death.Simulation.Bodies[16].Active && death.Simulation.RespawnRemaining(1) > 0 &&
            eatenBody.Removals.Any(record => record.EntityId == (1ul << 32 | 17) && !record.Hidden), "Enemy eat/death not replicated");
        Check(death.Clients.All(client=>client.HumanPlayerCount==2),"Dead human stopped occupying a human seat");
        death.Simulation.SetHumanControlled(2,true);death.Deliver();
        Check(death.Clients.All(client=>client.HumanPlayerCount==3),"Bot replacement not reflected in population");
        for (int tick = 0; tick < 90 && death.Simulation.SpawnVersions[1] == oldSpawn; tick++) death.Step();
        death.Deliver();
        Check(death.Simulation.SpawnVersions[1] == oldSpawn + 1 && death.Simulation.Bodies[16].Generation != oldLife,
            "Respawn did not replace old body life");
        Check(death.Clients[1].Bodies[16].Previous.Equals(death.Clients[1].Bodies[16].Position), "Respawn borrowed dead body's interpolation history");
        // Skip the entire eat/respawn interval for another source: same slot must still be a fresh lifetime.
        var delayed = new Fixture(compact: compact);
        oldSpawn = delayed.Simulation.SpawnVersions[1]; delayed.Simulation.Bodies[16].Mass = 40;
        delayed.Place(16, delayed.Simulation.Bodies[0].Position); delayed.Step();
        for (int tick = 0; tick < 90 && delayed.Simulation.SpawnVersions[1] == oldSpawn; tick++) delayed.Step();
        delayed.Deliver(); var replacement = delayed.LastDeltas[1]!;
        Check(replacement.Upserts.Any(entity => entity.EntityId == (1ul << 32 | 17)) &&
            delayed.Clients[1].Bodies[16].Previous.Equals(delayed.Clients[1].Bodies[16].Position), "Delayed lifetime replacement retained old display point");
        delayed.Deliver(true); commits += death.Commits + delayed.Commits;

        var virus = new Fixture(compact: compact);
        virus.Simulation.VirusActive[0] = true; virus.Simulation.VirusMass[0] = 100;
        virus.Simulation.Viruses[0] = virus.Simulation.VirusPrevious[0] = new V2(100, 100);
        virus.Deliver(true); virus.Place(0, new V2(100, 100)); virus.Step(true);
        var burst = virus.Deliver()!;
        Check(!virus.Simulation.VirusActive[0] && virus.Simulation.Bodies.Take(16).Count(body => body.Active) > 2 &&
            burst.Removals.Any(record => record.EntityId == (3ul << 32 | 1) && !record.Hidden), "Virus burst did not replicate deletion and fragments");
        commits += virus.Commits;

        var team = new Fixture(GameMode.Teams, compact);
        team.Simulation.Bodies[16].Mass = 40; team.Place(16, team.Simulation.Bodies[0].Position);
        team.Step(); team.Deliver();
        Check(team.Simulation.Bodies[16].Active, "Team final fragment was eaten");
        commits += team.Commits;
        Console.WriteLine("GAMEPLAY_REPLICATION_CHECKS PASS compact=" + compact + " observers=3 commits=" + commits +
            " food_feed_ingestion slot_reuse split_feed protected_merge enemy_death_respawn delayed_life_replacement virus_burst team_final_fragment");
    }
}
