using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.RoomServer;

// The reflection setter deliberately also compiles against the archived domain
// DLL. RunLegacyRepro then executes the same real simulation counterexample
// before and after the new optional command fields are available.
internal static class SeparatedSplitDirectionChecks
{
    private static readonly FieldInfo? HasDirection = typeof(PlayerCommand).GetField("HasSplitDirection");
    private static readonly FieldInfo? Direction = typeof(PlayerCommand).GetField("SplitDirection");
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };

    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
    private static void Near(V2 actual, V2 expected, string message, float tolerance = .00002f)
    { Check((actual - expected).Length <= tolerance, message + $" actual={actual.X:F6},{actual.Y:F6} expected={expected.X:F6},{expected.Y:F6}"); }
    private static PlayerCommand WithDirection(PlayerCommand command, V2 direction, bool present = true)
    {
        object boxed = command;
        HasDirection?.SetValue(boxed, present);
        Direction?.SetValue(boxed, direction);
        return (PlayerCommand)boxed;
    }
    private static MatchSimulation Fixture(int players = 1)
    {
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4364,
            players: players, foodCount: 0, playerStartMass: 400, uniformStartMass: true));
        for (int owner = 0; owner < players; owner++) simulation.SetHumanControlled(owner, true);
        Array.Clear(simulation.VirusActive);
        simulation.Bodies[0].Position = simulation.Bodies[0].Previous = new V2(100, 100);
        simulation.Bodies[0].Velocity = new V2(.3f, 0);
        simulation.Bodies[0].LastVelocity = new V2(-1, 0);
        return simulation;
    }
    private static string Snapshot(MatchSimulation simulation)
        => JsonSerializer.Serialize(simulation.CaptureCheckpoint(), Json);
    private static int FeedCount(MatchSimulation simulation)
        => simulation.Pellets.Count(pellet => pellet.Active);

    // On the old domain the latest Stop makes a centered target, and the
    // mother's saved -X direction is used instead of the captured +X click.
    // Previous is the actual native child birth point, before tick movement.
    public static void RunLegacyRepro()
    {
        var simulation = Fixture();
        simulation.Step(WithDirection(new PlayerCommand { Split = true }, new V2(1, 0)));
        Check(simulation.Bodies[1].Active, "Separated split counterexample did not create a child");
        float birthOffsetX = simulation.Bodies[1].Previous.X - 100;
        Console.WriteLine($"SEPARATED_SPLIT_REPRO optionalFields={HasDirection != null && Direction != null} latest=Stop captured=+X saved=-X childBirthOffsetX={birthOffsetX:F6}");
        Check(birthOffsetX > 0, "A historical +X split used the newer Stop/saved -X direction");
        Near(simulation.CaptureCheckpoint().Directions[0], new V2(), "Historical split restarted held movement");
        Check(FeedCount(simulation) == 0, "Historical split started feed");
    }

    // Capture this with the archived DLL, then compare with the new DLL using
    // exactly the same command list. It includes the complete checkpoint and
    // replicated canonical hash at every tick, including AI split/movement.
    public static void RunLegacyFingerprint()
        => Console.WriteLine("SEPARATED_SPLIT_LEGACY_FINGERPRINT " + LegacyFingerprint());
    private static string LegacyFingerprint()
    {
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 77,
            players: 3, foodCount: 24, playerStartMass: 400, uniformStartMass: true));
        var spec = new RoomSpec("LEGACY-SPLIT", "LEGACY-SPLIT", 1, "free", 3, 24, 400,
            [new MemberSpec("legacy", 0, "legacy")]);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int tick = 1; tick <= 80; tick++)
        {
            simulation.Step(new PlayerCommand {
                Direction = tick < 27 ? new V2(.7f, .2f) : tick < 54 ? new V2(-.6f, .4f) : new V2(),
                KeepLastDirection = tick > 60, Split = tick is 7 or 21 or 47,
                Feed = tick % 4 == 0, TargetRelativeFeed = true, SplitRatio = .5f
            });
            hash.AppendData(Encoding.UTF8.GetBytes(Snapshot(simulation)));
            hash.AppendData(SceneReplication.Capture(simulation, spec, 0, null).Hash.ToByteArray());
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    public static void Run()
    {
        Check(HasDirection?.FieldType == typeof(bool) && Direction?.FieldType == typeof(V2),
            "Optional independent split direction fields are missing");
        RunLegacyRepro();
        LatestDirectionAndFeed();
        LatestStopAndCenteredFeed();
        MultipleMothers(new V2(0, .05f));
        MultipleMothers(new V2());
        NativeFallbackAndStationaryGate();
        LegacyFlagAndSameDirection();
        InvalidVectorsAreAtomic();
        RunLegacyFingerprint();
        Console.WriteLine("SEPARATED_SPLIT_DIRECTION_CHECKS PASS historical_split_latest_stop reverse_feed centered_feed per_mother_shared_target explicit_zero native_velocity_gate saved_fallback legacy_flag_ignored same_direction_exact_snapshot canonical_hash invalid_vector_atomic");
    }

    private static void LatestDirectionAndFeed()
    {
        foreach (bool targetRelative in new[] { false, true })
        {
            var simulation = Fixture();
            simulation.Step(WithDirection(new PlayerCommand { Direction = new V2(-1, 0), Split = true,
                Feed = true, TargetRelativeFeed = targetRelative }, new V2(1, 0)));
            Check(simulation.Bodies[1].Active && simulation.Bodies[1].Previous.X > 100,
                "New reverse steering replaced historical split direction");
            // Birth and survival are separate: main allows a newborn feed to
            // be ingested by another fragment during this same frame.
            var feed = simulation.Pellets.Where(pellet => pellet.SpawnTick == simulation.Tick && pellet.LifeGeneration > 0).ToArray();
            Check(feed.Length == 2 && feed.All(pellet => pellet.Velocity.X < 0),
                "Historical +X split replaced the latest -X feed target");
            Near(simulation.CaptureCheckpoint().Directions[0], new V2(-1, 0), "Historical split changed held direction");
            simulation.Step(new PlayerCommand { KeepLastDirection = true });
            Near(simulation.CaptureCheckpoint().Directions[0], new V2(-1, 0), "Historical direction leaked into the following tick");
        }
    }

    private static void LatestStopAndCenteredFeed()
    {
        var simulation = Fixture();
        simulation.Step(WithDirection(new PlayerCommand { Split = true, Feed = true,
            CenteredFeed = true, TargetRelativeFeed = true }, new V2(1, 0)));
        Check(simulation.Bodies[1].Previous.X > 100, "Centered feed redirected the historical split");
        var feed = simulation.Pellets.Where(pellet => pellet.SpawnTick == simulation.Tick && pellet.LifeGeneration > 0).ToArray();
        Check(feed.Length == 2 && feed[0].Velocity.X > 0 && feed[1].Velocity.X < 0,
            "Centered latest feed did not aim from each fragment toward its current scene center");
        Near(simulation.CaptureCheckpoint().Directions[0], new V2(), "Split replaced the latest centered Stop");
        // Stop changes the held target. It must not cancel the native physical
        // launch velocity of an already accepted split.
        Check(simulation.Bodies[1].Velocity.Length > 1, "Latest Stop cancelled the accepted split impulse");
    }

    private static void MultipleMothers(V2 historicalDirection)
    {
        var simulation = Fixture();
        simulation.Bodies[0].Mass = 200;
        simulation.Bodies[0].Position = simulation.Bodies[0].Previous = new V2(90, 100);
        simulation.Bodies[1] = simulation.Bodies[0];
        simulation.Bodies[1].Generation += 100;
        simulation.Bodies[1].Position = simulation.Bodies[1].Previous = new V2(130, 100);
        V2 target = SceneTarget(simulation, historicalDirection);
        V2 firstExpected = (target - simulation.Bodies[0].Position).Normalized;
        V2 secondExpected = (target - simulation.Bodies[1].Position).Normalized;
        Check(firstExpected.X > .8f && secondExpected.X < -.8f,
            "Multi-mother fixture does not distinguish shared target from a common joystick axis");
        simulation.Step(WithDirection(new PlayerCommand { Direction = new V2(0, -1), Split = true }, historicalDirection));
        Check(simulation.Bodies[2].Active && simulation.Bodies[3].Active, "Each eligible mother did not split once");
        Near((simulation.Bodies[2].Previous - new V2(90, 100)).Normalized, firstExpected,
            "First mother did not use the pre-action historical scene target");
        Near((simulation.Bodies[3].Previous - new V2(130, 100)).Normalized, secondExpected,
            "Second mother reused a common launch axis or recomputed geometry after the first birth");
        Near(simulation.CaptureCheckpoint().Directions[0], new V2(0, -1), "Multi-mother action changed latest movement");
    }

    private static void NativeFallbackAndStationaryGate()
    {
        var simulation = Fixture();
        simulation.Bodies[0].LastVelocity = new V2(-.6f, .8f);
        simulation.Step(WithDirection(new PlayerCommand { Direction = new V2(1, 0), Split = true }, new V2()));
        Near((simulation.Bodies[1].Previous - new V2(100, 100)).Normalized, new V2(-.6f, .8f),
            "Explicit centered split did not preserve native saved-direction fallback");
        simulation = Fixture();
        simulation.Bodies[0].Velocity = new V2();
        simulation.Step(WithDirection(new PlayerCommand { Direction = new V2(1, 0), Split = true }, new V2(1, 0)));
        Check(simulation.Bodies[1].Active,
            "Main FixedScene saved velocity did not permit a split with zero current velocity");
        simulation = Fixture();
        simulation.Bodies[0].Velocity = simulation.Bodies[0].LastVelocity = new V2();
        simulation.Step(WithDirection(new PlayerCommand { Direction = new V2(1, 0), Split = true }, new V2(1, 0)));
        Check(!simulation.Bodies[1].Active && simulation.Bodies[0].Mass == 400,
            "Historical direction bypassed the main current-and-saved zero-velocity gate");
    }

    private static void LegacyFlagAndSameDirection()
    {
        foreach (V2 direction in new[] { new V2(), new V2(.1f, .03f), new V2(-1, .2f), new V2(1, 1) })
        {
            var legacy = Fixture();
            var ignored = Fixture();
            var separated = Fixture();
            var command = new PlayerCommand { Direction = direction, Split = true, Feed = true,
                TargetRelativeFeed = true, SplitRatio = .25f };
            legacy.Step(command);
            ignored.Step(WithDirection(command, new V2(float.NaN, float.PositiveInfinity), present: false));
            separated.Step(WithDirection(command, direction));
            Check(Snapshot(legacy) == Snapshot(ignored), "HasSplitDirection=false changed the complete legacy snapshot");
            Check(Snapshot(legacy) == Snapshot(separated), "Same current/historical direction changed native split/feed trajectory");
            var spec = new RoomSpec("LEGACY", "LEGACY", 1, "free", 1, 0, 400, [new("p", 0, "p")]);
            Check(SceneReplication.Capture(legacy, spec, 0, null).Hash.Equals(SceneReplication.Capture(ignored, spec, 0, null).Hash),
                "Ignoring an absent split direction changed canonical hash");
        }
    }

    private static void InvalidVectorsAreAtomic()
    {
        var invalid = new[] { new V2(float.NaN, 0), new V2(0, float.NaN), new V2(float.PositiveInfinity, 0),
            new V2(0, float.NegativeInfinity), new V2(1.001f, 0), new V2(0, -1.001f) };
        foreach (V2 direction in invalid)
        {
            var simulation = Fixture(players: 2);
            string before = Snapshot(simulation);
            var commands = new[] { new PlayerCommand { Direction = new V2(1, 0), Split = true, Feed = true },
                WithDirection(new PlayerCommand(), direction) };
            bool rejected = false;
            try { simulation.Step(commands); } catch (ArgumentOutOfRangeException) { rejected = true; }
            Check(rejected && Snapshot(simulation) == before,
                "An invalid later player's split vector was accepted or partially advanced the batch");
            rejected = false;
            try { simulation.Step(WithDirection(new PlayerCommand { Split = true, Feed = true }, direction)); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            Check(rejected && Snapshot(simulation) == before, "Local invalid split vector changed simulation state");
        }
    }

    private static V2 SceneTarget(MatchSimulation simulation, V2 direction)
    {
        var active = simulation.Bodies.Where(body => body.Active && body.Owner == 0).ToArray();
        float left = active.Min(body => body.Position.X - body.Radius), right = active.Max(body => body.Position.X + body.Radius);
        float bottom = active.Min(body => body.Position.Y - body.Radius), top = active.Max(body => body.Position.Y + body.Radius);
        float extent = Math.Max((right - left) * .375f, (top - bottom) * .5f);
        float view = Math.Max(10, Math.Min(100, extent * Math.Max(8 / (float)Math.Sqrt(extent), 1.5f))) * 1.1f;
        return new V2((left + right) * .5f, (bottom + top) * .5f) + direction * view;
    }
}
