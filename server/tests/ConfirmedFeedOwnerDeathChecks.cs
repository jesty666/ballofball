using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// Actual Domain birth -> verified receipt/scene -> public prediction API.
// Owner absence is an explicit checkpoint boundary fixture, not a claim that
// this test reproduces the enemy collision that caused the captured death.
public static class ConfirmedFeedOwnerDeathChecks
{
    private const double Arrival = 100;

    public static void Run()
    {
        var failures = new List<Exception>();
        void Case(string name, Action check)
        {
            try { check(); }
            catch (Exception error) { failures.Add(new InvalidOperationException(name + ": " + error.Message, error)); }
        }
        Case("live_owner_control", () => BetweenSnapshots(false, false));
        Case("absent_owner_fast_feed", () => BetweenSnapshots(true, false));
        Case("absent_owner_captured_low_speed", () => BetweenSnapshots(true, true));
        Case("live_absent_absent_commits", LiveToAbsentCommits);
        Case("new_spawn_old_live_feed", NewSpawnKeepsOldFeedUnclaimed);
        Case("terminal_reused_life_session", LifeAndSessionFences);
        if (failures.Count != 0) throw new AggregateException("Confirmed feed owner-death presentation regression", failures);
        Console.WriteLine("CONFIRMED_FEED_OWNER_DEATH_CHECKS PASS actual_domain_birth exact_claim_lane " +
            "owner_absent_partial_full_steps low_speed continuous_commits new_spawn_fence " +
            "max_lead silence death_reuse_session canonical_unchanged shared_api_only");
    }

    private sealed record Canonical(ReplicatedScene Scene, Envelope Envelope);

    private sealed class Fixture
    {
        public readonly MatchSimulation World;
        public readonly RoomSpec Spec;
        public readonly ActionBirthReceipt Receipt;
        public readonly int Slot, Life;
        public readonly ulong Entity;
        public readonly bool OwnerAbsent;

        public Fixture(bool ownerAbsent, bool lowSpeed = false)
        {
            OwnerAbsent = ownerAbsent;
            World = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4417, duration: 120,
                players: 1, foodCount: 0, playerStartMass: 1000, uniformStartMass: true));
            World.SetHumanControlled(0, true);
            var cp = World.CaptureCheckpoint(); cp.Tick = 100; Array.Clear(cp.VirusActive);
            cp.Directions[0] = new V2(1, 0);
            cp.Bodies[0].Position = cp.Bodies[0].Previous = new V2(125, 125);
            cp.Bodies[0].Velocity = cp.Bodies[0].LastVelocity = new V2(7, 0);
            cp.Bodies[0].Impulse = cp.Bodies[0].Steering = default;
            cp.Bodies[0].MergeAt = 1000;
            World.RestoreCheckpoint(cp);
            World.Step([new PlayerCommand { Direction = new V2(1, 0), Feed = true }],
                [new SimulationActionSource(1, 0, 1, 1)]);
            var trace = World.CaptureActionTrace(0);
            Check(trace.AttemptCount == 1 && trace.BirthCount == 1 && trace.FeedPulseOpened && trace.Birth(0).PostStepAlive,
                "Real Domain feed did not create one surviving birth");
            var birth = trace.Birth(0); var attempt = trace.Attempt(0);
            Slot = birth.ChildAbsoluteSlot; Life = birth.ChildLifeGeneration;
            Entity = (2ul << 32) | (uint)(Slot + 1);
            Receipt = new ActionBirthReceipt { ReceiptSeq = 1, AppliedTick = (uint)attempt.AppliedTick,
                ActionClockMillis = (ulong)attempt.ActionClockMilliseconds, SpawnVersion = (uint)attempt.SpawnVersion,
                Kind = ActionBirthKind.Feed, FeedStreamSeq = 1, EmissionOrdinal = 1, Disposition = ActionDisposition.Executed };
            Receipt.Births.Add(new ActionBirthMapping { ParentSlot = (uint)birth.ParentAbsoluteSlot,
                ParentLifeGeneration = (uint)birth.ParentLifeGeneration, ChildEntityId = Entity,
                ChildLifeGeneration = (uint)Life, PostStepAlive = true });
            cp = World.CaptureCheckpoint();
            if (ownerAbsent)
            {
                for (int i = 0; i < 16; i++) cp.Bodies[i].Active = false;
                cp.FragmentCounts[0] = cp.CollisionFragmentCounts[0] = cp.AuthoritativeBallCounts[0] = 0;
                cp.PlayerMass[0] = 0; cp.RespawnAt[0] = World.Elapsed + 5;
            }
            if (lowSpeed)
            {
                // Captured late-flight speed remains above the unchanged
                // 0.1 wu/s eligibility threshold. No physical stop is added.
                var feed = cp.Pellets[Slot]; feed.Velocity = new V2(0, .2451171875f); cp.Pellets[Slot] = feed;
            }
            World.RestoreCheckpoint(cp);
            string room = "CONFIRMED-FEED-OWNER-DEATH-" + Guid.NewGuid().ToString("N");
            Spec = new RoomSpec(room, room, 1, "free", 1, 0, 1000,
                [new MemberSpec("feed-owner-death", 0, "Owner")], true, 4417);
        }

        public Canonical Capture(uint session = 1, bool includeReceipt = true)
        {
            var journal = new ActionBirthState { SpawnVersion = (uint)World.SpawnVersions[0], ReceiptFloor = 1,
                ReceiptTip = includeReceipt ? 1u : 0, FeedStreamSeq = includeReceipt ? 1u : 0,
                NextEmissionOrdinal = includeReceipt ? 2u : 0, FeedHeld = false };
            if (includeReceipt) journal.Receipts.Add(Receipt.Clone());
            var owned = new OwnedPredictionState { Physics = ByteString.CopyFrom(World.CaptureOwnedState(0).Encode()),
                ProcessedControlSeq = includeReceipt ? 2u : 0, ActionBirths = journal };
            var view = SceneReplication.Capture(World, Spec, 0, null, owned);
            var baseline = SceneReplication.Baseline(view, World, 0, 1); baseline.IndependentControls = true;
            var envelope = new Envelope { ProtocolVersion = 1, RoomId = Spec.RoomId, RoomGeneration = 1,
                SessionGeneration = session, SubscriptionGeneration = 1, BaselineId = 1,
                ServerTick = (uint)World.Tick, Baseline = baseline };
            var scene = new ReplicatedScene(); scene.Apply(Envelope.Parser.ParseFrom(envelope.ToByteArray()));
            return new Canonical(scene, envelope);
        }
    }

    private static void BetweenSnapshots(bool absent, bool lowSpeed)
    {
        var f = new Fixture(absent, lowSpeed); var canonical = f.Capture(); var scene = canonical.Scene;
        Check(scene.Pellets[f.Slot].Active && scene.Pellets[f.Slot].LifeGeneration == f.Life,
            "Verified scene omitted the actual feed life");
        var kernel = new OwnedPredictionSimulation(); kernel.Install(scene.OwnedState);
        Check(kernel.Step(new PlayerCommand { Direction = new V2(1, 0) }, f.World.Tick + 1) == !absent,
            "Boundary fixture did not exercise the real no-body Step rejection");
        byte[] before = Committed(canonical);
        var p = new NetworkOwnedPrediction(); p.Capture(scene, Arrival, 0); p.Advance(Arrival);
        Check(p.ActionPredictionActive && p.PredictedActionFeedCount == 1 && p.SuppressesBufferedFeed(f.Slot, f.Life),
            "Fixture is not on the exact confirmed-owned feed lane");
        var initial = p.ActionFeedSample(0);
        Check(initial.EntityId == f.Entity && initial.LifeGeneration == f.Life && initial.VisualIdentity != 0,
            "Confirmed feed sample does not carry the real entity/life identity");
        V2 previous = initial.Position;
        foreach (double offset in new[] { .016, .033, .04, .079, .12, .24, .30 })
        {
            p.Advance(Arrival + offset);
            Check(p.Active && p.LeadSeconds <= NetworkOwnedPrediction.MaxLeadSeconds + 1e-9,
                "Confirmed feed escaped the existing prediction lead bound");
            var sample = p.ActionFeedSample(0); var expected = Project(scene.Pellets[f.Slot], p.LeadSeconds);
            float error = (sample.Position - expected).Length;
            Console.WriteLine($"CONFIRMED_FEED_OWNER_DEATH absent={absent} low_speed={lowSpeed} " +
                $"offset={offset:R} lead={p.LeadSeconds:R} error={error:R} " +
                $"displacement={(sample.Position - previous).Length:R} entity={sample.EntityId} life={sample.LifeGeneration}");
            Check(sample.VisualIdentity == initial.VisualIdentity && sample.EntityId == f.Entity && sample.LifeGeneration == f.Life,
                "Between-snapshot advancement changed the claimed visual identity");
            Check(error < .00002f, "Confirmed feed stopped at the latest authority point when its owner had no active bodies");
            if (offset <= .12) Check((sample.Position - previous).Length > .00001f,
                "Moving same-life confirmed feed repeated its position between ordinary rendering frames");
            Check(!absent || !Enumerable.Range(0, 16).Any(slot => p.TryBodySample(slot, out _)),
                "Advancing an old feed invented an owner body");
            previous = sample.Position;
        }
        Check(before.SequenceEqual(Committed(canonical)), "Presentation altered canonical feed, owned physics or acknowledgment/hash");
        p.Advance(Arrival + NetworkOwnedPrediction.MaxStateSilenceSeconds + .001);
        Check(!p.Active && p.PredictedActionFeedCount == 0, "Stale authority continued presenting owned feed predictions");
    }

    private static void LifeAndSessionFences()
    {
        var f = new Fixture(true); var p = new NetworkOwnedPrediction();
        p.Capture(f.Capture().Scene, Arrival, 0); p.Advance(Arrival);
        Check(p.PredictedActionFeedCount == 1, "Terminal fixture did not claim a feed");
        var cp = f.World.CaptureCheckpoint(); cp.Tick++; cp.Pellets[f.Slot].Active = false; f.World.RestoreCheckpoint(cp);
        var dead = f.Capture(); byte[] deadBefore = Committed(dead);
        p.Capture(dead.Scene, Arrival + .04, 0); p.Advance(Arrival + .06);
        Check(p.PredictedActionFeedCount == 0, "Canonical death resurrected the cumulative live birth receipt");
        Check(deadBefore.SequenceEqual(Committed(dead)), "Canonical feed death was mutated by presentation");
        cp = f.World.CaptureCheckpoint(); cp.Tick++; cp.WorldEntityGeneration += 100;
        var feed = cp.Pellets[f.Slot]; feed.Active = true; feed.LifeGeneration = cp.WorldEntityGeneration;
        feed.Position = feed.Previous = new V2(130, 130); cp.Pellets[f.Slot] = feed; f.World.RestoreCheckpoint(cp);
        var reused = f.Capture(); p.Capture(reused.Scene, Arrival + .08, 0); p.Advance(Arrival + .1);
        Check(p.PredictedActionFeedCount == 0 && !p.SuppressesBufferedFeed(f.Slot, feed.LifeGeneration),
            "Old claimed feed identity stole a reused canonical slot's new life");
        var fresh = f.Capture(session: 2, includeReceipt: false); p.Capture(fresh.Scene, Arrival + .12, 0); p.Advance(Arrival + .14);
        Check(p.PredictedActionFeedCount == 0 && !p.SuppressesBufferedFeed(f.Slot, feed.LifeGeneration),
            "New session retained an old action claim");
    }

    private static void LiveToAbsentCommits()
    {
        var f = new Fixture(false); var p = new NetworkOwnedPrediction();
        var live = f.Capture(); byte[] liveBefore = Committed(live);
        p.Capture(live.Scene, Arrival, 0); p.Advance(Arrival); p.Advance(Arrival + .016);
        Check(p.TryBodySample(0, out _) && p.PredictedActionFeedCount == 1,
            "Continuous transition did not start with a displayed owner and claimed feed");
        var initial = p.ActionFeedSample(0); V2 previous = initial.Position;
        f.World.Step([new PlayerCommand { Direction = new V2(1, 0) }]);
        var cp = f.World.CaptureCheckpoint();
        for (int n = 0; n < 16; n++) cp.Bodies[n].Active = false;
        cp.FragmentCounts[0] = cp.CollisionFragmentCounts[0] = cp.AuthoritativeBallCounts[0] = 0;
        cp.PlayerMass[0] = 0; cp.RespawnAt[0] = f.World.Elapsed + 5;
        f.World.RestoreCheckpoint(cp);
        for (int commit = 1; commit <= 2; commit++)
        {
            if (commit == 2) f.World.Step([new PlayerCommand { Direction = new V2(1, 0) }]);
            var canonical = f.Capture(); byte[] before = Committed(canonical);
            Check(canonical.Scene.Bodies.All(body => !body.Active) && canonical.Scene.Pellets[f.Slot].Active &&
                canonical.Scene.Pellets[f.Slot].LifeGeneration == f.Life,
                "Continuous absent commit lost the actual surviving feed or restored an owner");
            double arrival = Arrival + commit * .04;
            p.Capture(canonical.Scene, arrival, 0);
            foreach (double offset in new[] { 0, .016, .033 })
            {
                p.Advance(arrival + offset);
                Check(p.ActionPredictionActive && p.PredictedActionFeedCount == 1 &&
                    p.SuppressesBufferedFeed(f.Slot, f.Life), "Authority refresh dropped the confirmed feed lane");
                var sample = p.ActionFeedSample(0);
                Check(sample.VisualIdentity == initial.VisualIdentity && sample.EntityId == initial.EntityId &&
                    sample.LifeGeneration == initial.LifeGeneration,
                    "Live-to-absent authority transition changed the exact claimed feed identity");
                Check(!Enumerable.Range(0, 16).Any(slot => p.TryBodySample(slot, out _)),
                    "Continuous feed presentation resurrected an absent owner");
                Check(p.LeadSeconds >= 0 && p.LeadSeconds <= NetworkOwnedPrediction.MaxLeadSeconds + 1e-9 &&
                    float.IsFinite(sample.Position.X) && float.IsFinite(sample.Position.Y) &&
                    (sample.Position - Project(canonical.Scene.Pellets[f.Slot], p.LeadSeconds)).Length <= 4.0001f,
                    "Reconciled confirmed feed escaped the bounded clock/correction range");
                // A correction is deliberately allowed after each authority
                // commit; it is not required to equal the bare trajectory.
                float displacement = (sample.Position - previous).Length;
                Check(displacement > .00001f, "Displayed same-life feed froze during live-to-absent authority reconciliation");
                Console.WriteLine($"CONFIRMED_FEED_TRANSITION commit={commit} offset={offset:R} " +
                    $"lead={p.LeadSeconds:R} displacement={displacement:R} entity={sample.EntityId} life={sample.LifeGeneration}");
                previous = sample.Position;
            }
            Check(before.SequenceEqual(Committed(canonical)), "Continuous reconciliation mutated a verified authority commit");
        }
        Check(liveBefore.SequenceEqual(Committed(live)), "Later owner absence mutated the original live authority commit");
    }

    private static void NewSpawnKeepsOldFeedUnclaimed()
    {
        var f = new Fixture(true); var p = new NetworkOwnedPrediction(); var old = f.Capture();
        p.Capture(old.Scene, Arrival, 0); p.Advance(Arrival);
        Check(p.PredictedActionFeedCount == 1 && p.SuppressesBufferedFeed(f.Slot, f.Life),
            "Spawn fence fixture lacks the original claimed feed");
        ulong oldIdentity = p.ActionFeedSample(0).VisualIdentity;
        // Explicit new-spawn authority boundary: keep the old feed alive at
        // the same canonical slot/life and keep its old cumulative receipt.
        var cp = f.World.CaptureCheckpoint(); cp.Tick++; cp.SpawnVersions[0]++; cp.Generation++;
        var body = cp.Bodies[0]; body.Active = true; body.Generation = cp.Generation; body.Mass = 100;
        body.Position = body.Previous = new V2(110, 110); body.Velocity = body.LastVelocity = new V2(7, 0);
        body.Impulse = body.Steering = default; cp.Bodies[0] = body;
        cp.RespawnAt[0] = 0; cp.AuthoritativeBallCounts[0] = cp.CollisionFragmentCounts[0] = 1;
        f.World.RestoreCheckpoint(cp);
        for (int commit = 0; commit < 2; commit++)
        {
            if (commit != 0) f.World.Step([new PlayerCommand { Direction = new V2(1, 0) }]);
            var spawned = f.Capture(); byte[] before = Committed(spawned);
            Check(spawned.Scene.Pellets[f.Slot].Active && spawned.Scene.Pellets[f.Slot].LifeGeneration == f.Life &&
                spawned.Scene.ActionBirths.Receipts.Single().SpawnVersion < spawned.Scene.ActionBirths.SpawnVersion,
                "Spawn boundary did not retain the exact old canonical feed and old-spawn receipt");
            double arrival = Arrival + .04 + commit * .04;
            p.Capture(spawned.Scene, arrival, 0); p.Advance(arrival + .016);
            Check(p.TryBodySample(0, out var current) && current.Generation == body.Generation &&
                p.BodyVisualIdentity(0) != oldIdentity,
                "New spawn inherited the old feed's visual identity or omitted its real body");
            Check(p.PredictedActionFeedCount == 0 && !p.SuppressesBufferedFeed(f.Slot, f.Life),
                "Old-spawn cumulative receipt stole the still-live canonical feed back into the confirmed lane");
            Check(before.SequenceEqual(Committed(spawned)) && spawned.Scene.Pellets[f.Slot].Active,
                "Clearing an old-spawn claim removed or altered the canonical surviving feed");
        }
    }

    private static V2 Project(Pellet authority, double lead)
    {
        if (lead <= 0) return authority.Position;
        int steps = (int)Math.Ceiling(lead / .04 - 1e-8);
        for (int n = 0; n < steps; n++) authority = MatchSimulation.StepProjectile(authority);
        float alpha = (float)Math.Clamp((lead - (steps - 1) * .04) / .04, 0, 1);
        return authority.Previous + (authority.Position - authority.Previous) * alpha;
    }

    private static byte[] Committed(Canonical canonical)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        writer.Write(canonical.Scene.CreateAcknowledgment(canonical.Envelope).ToByteArray());
        writer.Write(canonical.Scene.OwnedState.Encode()); writer.Write(canonical.Scene.ActionBirths.ToByteArray());
        foreach (var feed in canonical.Scene.Pellets)
        {
            writer.Write(feed.Active); writer.Write(feed.LifeGeneration); writer.Write(feed.Mass);
            writer.Write(feed.Position.X); writer.Write(feed.Position.Y); writer.Write(feed.Previous.X); writer.Write(feed.Previous.Y);
            writer.Write(feed.Velocity.X); writer.Write(feed.Velocity.Y); writer.Write(feed.Color);
        }
        return stream.ToArray();
    }

    private static void Check(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
}
