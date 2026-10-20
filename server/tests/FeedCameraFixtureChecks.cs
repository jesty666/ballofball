using System.Security.Cryptography;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// Exports a continuous real authority stream. Only Setup changes world state;
// every later birth, flight, ingestion and mass change comes from Domain.Step.
internal static class FeedCameraFixtureChecks
{
    private const double LocalStartSeconds = 100;
    private const int FeedTick = 5;
    private static readonly V2 Right = new(1, 0);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static void Run(string directory)
    {
        directory = Path.GetFullPath(directory);
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new InvalidOperationException("Feed-camera evidence directory must be empty: " + directory);
        Directory.CreateDirectory(directory);
        var scenarios = new[] { Export(directory, "one-cell", 1, 100, 54), Export(directory, "two-cell", 2, 250, 70) };
        var manifest = new Manifest(1, 40, LocalStartSeconds,
            "Real MainPerBallV1 Step actions, native integer action clock, held80, " +
            "SceneReplication baseline and consecutive compact deltas. Each validated state is immediately acknowledged. " +
            "No world mass, position or life is assigned after initial setup. Display/camera assertions belong to Unity.", scenarios);
        File.WriteAllText(Path.Combine(directory, "feed-camera-fixtures.json"), JsonSerializer.Serialize(manifest, Json) + Environment.NewLine);
        Console.WriteLine("FEED_CAMERA_FIXTURE_CHECKS PASS scenarios=2 baselines=2 compact_deltas=" +
            scenarios.Sum(s => s.Frames.Length - 1) + " real_births=3 natural_reingestions=3 " +
            "continuous_wire owned_images action_receipts processed_controls native_action_clock " +
            "main_per_ball decay_legacy held80 no_post_setup_world_writes output=" + directory);
    }

    private static Scenario Export(string directory, string id, int fragments, float mass, int lastReturnTick)
    {
        string scenarioDirectory = Path.Combine(directory, id);
        Directory.CreateDirectory(scenarioDirectory);
        var simulation = Setup(fragments, mass);
        var spec = new RoomSpec(id, "FEED-CAMERA-" + id, 1, "free", 2, 0, mass,
            [new("owner", 0, "Camera"), new("remote", 1, "Remote")], Seed: 1973, DurationSeconds: 600,
            InteractionSchedule: (int)InteractionSchedule.MainPerBallV1, DecayPolicy: (int)DecayPolicy.Legacy,
            VirusCapacityPolicy: (int)VirusCapacityPolicy.ExpandBlocks64V1);
        var scene = new ReplicatedScene
        {
            AllowLatestState = true, AllowPhysicsPolicies = true,
            AllowVirusCapacityV1 = true, AllowNativeSteering = true
        };
        var receipts = new List<ActionBirthReceipt>();
        var birthsByLife = new Dictionary<(int Slot, int Life), BirthRow>();
        var frames = new List<FrameRow>();
        ViewSnapshot? previous = null;
        uint state = 0, stream = 0, nextOrdinal = 0, receiptTip = 0;
        bool held = false;
        int births = 0, deaths = 0, motions = 0;
        float maximumFlightDistance = 0;

        ActionBirthState Journal()
        {
            var journal = new ActionBirthState
            {
                SpawnVersion = (uint)simulation.SpawnVersions[0], FeedStreamSeq = stream,
                FeedHeld = held, NextEmissionOrdinal = nextOrdinal, ReceiptTip = receiptTip,
                ReceiptFloor = receipts.Count == 0 ? receiptTip + 1 : receipts[0].ReceiptSeq
            };
            journal.Receipts.Add(receipts.Select(r => r.Clone()));
            return journal;
        }

        FrameRow Publish(SubmitRow submit, BirthRow[] born, DeathRow[] removed, float predictedMass)
        {
            var owned = new OwnedPredictionState
            {
                Physics = ByteString.CopyFrom(simulation.CaptureOwnedState(0).Encode()),
                ProcessedControlSeq = submit.HasControl ? submit.Control!.ControlSeq : 0,
                ProcessedSplitSeq = 0, ActionBirths = Journal()
            };
            var current = SceneReplication.Capture(simulation, spec, 0, previous?.View, owned);
            var envelope = new Envelope
            {
                ProtocolVersion = 1, RoomId = spec.RoomId, RoomGeneration = 1,
                SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1,
                ServerTick = current.Tick
            };
            if (previous is null)
            {
                envelope.Baseline = SceneReplication.Baseline(current, simulation, 0, ++state);
                envelope.Baseline.IndependentControls = true;
                envelope.Baseline.HeldFeed80 = true;
                envelope.Baseline.FeedClicks = true;
                envelope.Baseline.NativeSteering = true;
            }
            else
            {
                envelope.Delta = SceneReplication.Delta(previous, current, simulation, state, ++state, compact: true);
                Check(envelope.Delta.BaseStateId + 1 == envelope.Delta.StateId, "Non-consecutive delta chain");
                motions += envelope.Delta.Motions.Count;
            }
            byte[] wire = envelope.ToByteArray();
            var parsed = Envelope.Parser.ParseFrom(wire);
            var acknowledgment = scene.Apply(parsed);
            Check(acknowledgment.Committed.StateId == state && acknowledgment.Committed.StateSha256.Equals(current.Hash),
                "Exported wire failed real client canonical acknowledgment");
            Check(scene.OwnedState.Tick == simulation.Tick && scene.ProcessedOwnedControlSequence == owned.ProcessedControlSeq &&
                scene.OwnedState.Encode().AsSpan().SequenceEqual(owned.Physics.Span), "Wire owned image/watermark changed");
            Check(scene.Config.Interactions == InteractionSchedule.MainPerBallV1 && scene.Config.Decay == DecayPolicy.Legacy &&
                scene.Config.VirusCapacity == VirusCapacityPolicy.ExpandBlocks64V1 && scene.HeldFeed80Enabled &&
                scene.NativeSteeringEnabled && scene.ActionBirthsEnabled, "Fixture capabilities were not committed");
            string relative = id + "/" + simulation.Tick.ToString("D4") + (previous is null ? "-baseline.pb" : ".pb");
            File.WriteAllBytes(Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar)), wire);
            var row = new FrameRow(relative, Convert.ToHexString(SHA256.HashData(wire)), simulation.Tick,
                LocalStartSeconds + simulation.Tick * .04, simulation.Tick, Math.Max(0, (simulation.Tick - 1L) * 40),
                state, submit, owned.ProcessedControlSeq, owned.ProcessedSplitSeq,
                owned.ActionBirths.ReceiptFloor, owned.ActionBirths.ReceiptTip, nextOrdinal,
                born, removed, ReadBodies(simulation), ReadFeeds(simulation), simulation.PlayerMass[0], predictedMass,
                simulation.PlayerMass[0] - predictedMass);
            previous = current;
            // Scene.Apply returned the exact matching StateCommitted above.
            // Mirror immediate receipt retirement without changing physics.
            receipts.Clear();
            return row;
        }

        frames.Add(Publish(new SubmitRow(false, LocalStartSeconds, null), [], [], simulation.PlayerMass[0]));
        var initialBodies = ReadBodies(simulation);
        int endTick = lastReturnTick + 8;
        for (int tick = 1; tick <= endTick; tick++)
        {
            var control = new ControlFrame
            {
                ControlSeq = (uint)tick, Steering = SteeringIntent.SetDirection, DirectionX = 32767,
                FeedHeld = tick == FeedTick, FeedStreamSeq = tick < FeedTick ? 0u : 1u
            };
            Check(NativeInputCodec.TryDecodeControl(control, out var command), "Fixture control failed the real input decoder");
            command.FastHeldFeed = control.FeedHeld;
            if (control.FeedStreamSeq > stream) { stream = control.FeedStreamSeq; nextOrdinal = 1; }
            held = control.FeedHeld;
            var source = new SimulationActionSource(1, 0, stream, nextOrdinal);
            var predictor = new OwnedPredictionSimulation();
            predictor.Install(simulation.CaptureOwnedState(0));
            Check(predictor.Step(command, tick, source), "One-step owner kernel rejected the fixture command");
            float predictedMass = predictor.Capture().PlayerMass;
            var beforeFeeds = simulation.Pellets.Select((pellet, slot) => (pellet, slot))
                .Where(p => p.pellet.Active).ToDictionary(p => (p.slot, p.pellet.LifeGeneration), p => p.pellet);

            simulation.Step([command, new PlayerCommand { KeepLastDirection = true }], [source, default]);
            var trace = simulation.CaptureActionTrace(0);
            Check(trace.Tick == tick && trace.Owner == 0, "Trace does not identify its real authority step");
            var born = ReadBirths(trace, simulation);
            foreach (var birth in born)
            {
                Check(birth.AuthorityTick == FeedTick && birth.ActionClockMillis == 160 && birth.PostStepAlive,
                    "Fixture birth did not occur through the intended real held pulse");
                birthsByLife.Add((birth.Slot, birth.LifeGeneration), birth);
                births++;
            }
            for (int attemptIndex = 0; attemptIndex < trace.AttemptCount; attemptIndex++)
            {
                var attempt = trace.Attempt(attemptIndex);
                Check(attempt.Kind == SimulationBirthKind.Feed && attempt.Source.SessionGeneration == 1,
                    "Fixture generated an unexpected action kind or scope");
                if (!attempt.FeedPulseOpened) continue;
                Check(attempt.Source.FeedStreamSequence == stream && attempt.Source.FeedEmissionOrdinal == nextOrdinal,
                    "Real pulse ordinal differs from the selected held stream");
                receipts.Add(Receipt(trace, attempt, ++receiptTip));
                nextOrdinal++;
            }
            var removed = new List<DeathRow>();
            foreach (var prior in beforeFeeds)
            {
                var current = simulation.Pellets[prior.Key.slot];
                if (current.Active && current.LifeGeneration == prior.Key.LifeGeneration) continue;
                Check(birthsByLife.TryGetValue(prior.Key, out var birth) && tick > birth.AuthorityTick + 1,
                    "Feed vanished without a real earlier flight life");
                removed.Add(new DeathRow(birth!.EntityId, prior.Key.slot, prior.Key.LifeGeneration,
                    birth.AuthorityTick, tick, prior.Value.Mass, "natural-reingest", Vector(prior.Value.Position), Vector(current.Position)));
                deaths++;
            }
            float recoveredMass = simulation.PlayerMass[0] - predictedMass;
            Check(Math.Abs(recoveredMass - removed.Sum(r => r.Mass)) < .002f,
                "Natural feed removal does not match authority's extra ingested mass");
            Check(ReadBodies(simulation).Length == fragments, "Natural fixture changed its owner fragment count");
            foreach (var feed in simulation.Pellets.Select((pellet, slot) => (pellet, slot)).Where(p => p.pellet.Active))
            {
                Check(birthsByLife.TryGetValue((feed.slot, feed.pellet.LifeGeneration), out var birth), "Untraced world feed appeared");
                maximumFlightDistance = Math.Max(maximumFlightDistance,
                    (feed.pellet.Position - new V2(birth!.Position.X, birth.Position.Y)).Length);
            }
            var submit = new SubmitRow(true, LocalStartSeconds + (tick - 1) * .04 + .000001,
                new ControlRow(control.ControlSeq, (int)control.Steering, control.DirectionX, control.DirectionY,
                    control.FeedHeld, control.FeedStreamSeq, control.CenteredFeed, control.TargetRelativeFeed));
            frames.Add(Publish(submit, born, removed.ToArray(), predictedMass));
        }
        Check(births == fragments && deaths == fragments && !simulation.Pellets.Any(p => p.Active) && maximumFlightDistance > 1,
            "Natural birth/flight/reingestion chain was incomplete");
        Check(motions > 0, "Continuous compact stream did not contain compact motion records");
        int[] returnTicks = frames.Where(f => f.Deaths.Length != 0).Select(f => f.AuthorityTick).ToArray();
        Check(returnTicks.SequenceEqual(fragments == 1 ? [54] : new[] { 69, 70 }), "Natural recovery timeline changed");
        return new Scenario(id, fragments, 0, 2, 1973, 600, mass, initialBodies,
            new Policies(1, 0, 1, true, true, true, MatchSimulation.WireSimulationVersion(simulation.Config)),
            FeedTick, returnTicks, maximumFlightDistance, frames.ToArray());
    }

    private static MatchSimulation Setup(int fragments, float mass)
    {
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 1973, duration: 600,
            players: 2, foodCount: 0, playerStartMass: mass, uniformStartMass: true, minimumViruses: 0,
            interactions: InteractionSchedule.MainPerBallV1, decay: DecayPolicy.Legacy,
            virusCapacity: VirusCapacityPolicy.ExpandBlocks64V1));
        simulation.SetHumanControlled(0, true); simulation.SetHumanControlled(1, true);
        var initial = simulation.CaptureCheckpoint();
        float halfGap = fragments == 1 ? 0 : IngestionRules.Radius(mass) + .2f;
        initial.Bodies[0] = InitialBody(initial.Bodies[0], mass, new V2(125, 125 - halfGap));
        initial.Bodies[16] = InitialBody(initial.Bodies[16], 100, new V2(230, 230));
        initial.Bodies[16].Velocity = initial.Bodies[16].LastVelocity = initial.Bodies[16].Steering = default;
        if (fragments == 2)
        {
            initial.Bodies[1] = InitialBody(new Body { Active = true, Owner = 0, ExternalId = -1,
                Generation = ++initial.Generation, OrderKey = initial.NextBallOrderKey++ }, mass, new V2(125, 125 + halfGap));
            initial.FragmentCounts[0] = initial.CollisionFragmentCounts[0] = 2;
        }
        initial.Directions[0] = Right;
        simulation.RestoreCheckpoint(initial);
        return simulation;
    }

    private static Body InitialBody(Body body, float mass, V2 position)
    {
        body.Active = true; body.Mass = mass; body.Position = body.Previous = position;
        body.Velocity = body.LastVelocity = body.Steering = Right; body.Impulse = default; body.MergeAt = 10000;
        return body;
    }

    private static ActionBirthReceipt Receipt(SimulationActionTrace trace, SimulationActionAttempt attempt, uint sequence)
    {
        var result = new ActionBirthReceipt
        {
            ReceiptSeq = sequence, AppliedTick = (uint)attempt.AppliedTick, SpawnVersion = (uint)attempt.SpawnVersion,
            Kind = ActionBirthKind.Feed, FeedStreamSeq = attempt.Source.FeedStreamSequence,
            EmissionOrdinal = attempt.Source.FeedEmissionOrdinal, ActionClockMillis = (ulong)attempt.ActionClockMilliseconds,
            Disposition = attempt.BirthCount == 0 ? ActionDisposition.NoBirth : ActionDisposition.Executed
        };
        for (int n = 0; n < attempt.BirthCount; n++)
        {
            var birth = trace.Birth(attempt.FirstBirthIndex + n);
            result.Births.Add(new ActionBirthMapping { ParentSlot = (uint)birth.ParentAbsoluteSlot,
                ParentLifeGeneration = (uint)birth.ParentLifeGeneration, ChildEntityId = FeedEntityId(birth.ChildAbsoluteSlot),
                ChildLifeGeneration = (uint)birth.ChildLifeGeneration, PostStepAlive = birth.PostStepAlive });
        }
        return result;
    }

    private static BirthRow[] ReadBirths(SimulationActionTrace trace, MatchSimulation simulation) =>
        trace.CopyBirths().Select(b => new BirthRow(FeedEntityId(b.ChildAbsoluteSlot), b.ChildAbsoluteSlot,
            b.ChildLifeGeneration, b.ParentAbsoluteSlot, b.ParentLifeGeneration, b.AppliedTick,
            b.ActionClockMilliseconds, b.PostStepAlive, Vector(simulation.Pellets[b.ChildAbsoluteSlot].Position))).ToArray();

    private static BodyRow[] ReadBodies(MatchSimulation simulation) => Enumerable.Range(0, MatchConfig.MaxFragments)
        .Where(slot => simulation.Bodies[slot].Active).Select(slot =>
        {
            var body = simulation.Bodies[slot];
            return new BodyRow(slot, body.Owner, body.Generation, body.Mass, body.Radius,
                Vector(body.Position), Vector(body.Previous), Vector(body.Velocity));
        }).ToArray();

    private static FeedRow[] ReadFeeds(MatchSimulation simulation) => simulation.Pellets
        .Select((pellet, slot) => (pellet, slot)).Where(p => p.pellet.Active).Select(p =>
            new FeedRow(FeedEntityId(p.slot), p.slot, p.pellet.LifeGeneration, p.pellet.Mass, p.pellet.SpawnTick,
                Vector(p.pellet.Position), Vector(p.pellet.Previous), Vector(p.pellet.Velocity))).ToArray();

    private static ulong FeedEntityId(int slot) => (2UL << 32) | (uint)(slot + 1);
    private static VectorRow Vector(V2 vector) => new(vector.X, vector.Y);
    private static void Check(bool condition, string reason)
    { if (!condition) throw new InvalidOperationException("Feed-camera fixture: " + reason); }

    private sealed record Manifest(int Format, int StepMillis, double LocalStartSeconds, string Scope, Scenario[] Scenarios);
    private sealed record Scenario(string Id, int FragmentCount, int InitialTick, int Players, int Seed,
        int DurationSeconds, float InitialMassPerCell, BodyRow[] InitialBodies, Policies Policies,
        int FeedTick, int[] ReturnTicks, float MaximumFlightDistance, FrameRow[] Frames);
    private sealed record Policies(int InteractionSchedule, int DecayPolicy, int VirusCapacityPolicy,
        bool HeldFeed80, bool NativeSteering, bool FeedClicks, string SimulationVersion);
    private sealed record FrameRow(string File, string Sha256, int LocalStep, double LocalTimeSeconds,
        int AuthorityTick, long ActionClockMillis, uint StateId, SubmitRow Submit, uint ProcessedControlSeq,
        uint ProcessedSplitSeq, uint ReceiptFloor, uint ReceiptTip, uint NextEmissionOrdinal,
        BirthRow[] Births, DeathRow[] Deaths, BodyRow[] Bodies, FeedRow[] Feeds,
        float AuthorityMass, float OneStepOwnedMass, float NaturalRecoveredMass);
    private sealed record SubmitRow(bool HasControl, double LocalTimeSeconds, ControlRow? Control);
    private sealed record ControlRow(uint ControlSeq, int Steering, int DirectionX, int DirectionY,
        bool FeedHeld, uint FeedStreamSeq, bool CenteredFeed, bool TargetRelativeFeed);
    private sealed record VectorRow(float X, float Y);
    private sealed record BodyRow(int Slot, int Owner, int LifeGeneration, float Mass, float Radius,
        VectorRow Position, VectorRow Previous, VectorRow Velocity);
    private sealed record FeedRow(ulong EntityId, int Slot, int LifeGeneration, float Mass, int SpawnTick,
        VectorRow Position, VectorRow Previous, VectorRow Velocity);
    private sealed record BirthRow(ulong EntityId, int Slot, int LifeGeneration, int ParentSlot, int ParentLifeGeneration,
        int AuthorityTick, long ActionClockMillis, bool PostStepAlive, VectorRow Position);
    private sealed record DeathRow(ulong EntityId, int Slot, int LifeGeneration, int BirthTick, int AuthorityTick,
        float Mass, string Reason, VectorRow PreviousPosition, VectorRow Position);
}
