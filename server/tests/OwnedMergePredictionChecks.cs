using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Predictor = Ball.Network.NetworkOwnedPrediction;

// Main original-instruction cases are pinned in
// work/native-selfmerge-recheck-20261016. Position expectations below come
// from actual shared physics; original case outputs independently constrain
// local merge timing, target removal, receiver identity and summed mass.
// Official main runs this inside confirmed frame updates. Advancing it here
// is our bounded owner-only hypothesis, never a claim of official ahead-time.
public static class OwnedMergePredictionChecks
{
    private sealed record SceneFixture(ReplicatedScene Scene, Envelope Envelope);
    public static void Run()
    {
        var failures = new List<Exception>();
        void Case(string name, Action check)
        {
            try { check(); }
            catch (Exception error) { failures.Add(new InvalidOperationException(name + ": " + error.Message, error)); }
        }
        Case("main_native_immediate_100_plus50", () => OriginalNativeCase(false));
        Case("main_native_second_half_crossing", () => OriginalNativeCase(true));
        Case("sixth_step_merge_and_authority_counterevidence", SixthStepAndCorrection);
        if (failures.Count > 0) throw new AggregateException("Owned self-merge presentation regression", failures);
        Console.WriteLine("OWNED_MERGE_PREDICTION_CHECKS PASS original_main_cases2_5 sixth_step_continues same_receiver_life conserved_mass canonical_hash_unchanged authority_reversal new_life_reset");
    }

    private static MatchSimulation World(float firstMass, float secondMass, V2 firstPosition, V2 secondPosition,
        V2 firstVelocity, V2 secondVelocity, float mergeAt, int tick)
    {
        var source = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4417, duration: 120,
            players: 1, foodCount: 0, playerStartMass: firstMass, uniformStartMass: true));
        source.SetHumanControlled(0, true);
        var state = source.CaptureCheckpoint(); state.Tick = tick;
        var first = state.Bodies[0];
        first.Mass = firstMass; first.Generation = 1; first.Position = first.Previous = firstPosition;
        first.Velocity = first.LastVelocity = firstVelocity; first.Impulse = first.Steering = default; first.MergeAt = mergeAt;
        var second = first; second.Mass = secondMass; second.Generation = 2;
        second.Position = second.Previous = secondPosition; second.Velocity = second.LastVelocity = secondVelocity;
        state.Bodies[0] = first; state.Bodies[1] = second; state.Generation = 2;
        state.Directions[0] = new V2(1, 0); Array.Clear(state.VirusActive);
        source.RestoreCheckpoint(state); return source;
    }
    private static SceneFixture Scene(MatchSimulation source, string room, uint session = 1)
    {
        var spec = new RoomSpec(room, room, 1, "free", 1, 0, source.Config.PlayerStartMass,
            [new MemberSpec("merge-player", 0, "Merge")], true, 4417);
        var owned = new OwnedPredictionState { Physics = ByteString.CopyFrom(source.CaptureOwnedState(0).Encode()) };
        var view = SceneReplication.Capture(source, spec, 0, null, owned);
        var message = new Envelope { ProtocolVersion = 1, RoomId = room, RoomGeneration = 1,
            SessionGeneration = session, SubscriptionGeneration = 1, BaselineId = 1, ServerTick = (uint)source.Tick,
            Baseline = SceneReplication.Baseline(view, source, 0, 1) };
        message.Baseline.IndependentControls = true;
        var scene = new ReplicatedScene(); scene.Apply(Envelope.Parser.ParseFrom(message.ToByteArray()));
        return new SceneFixture(scene, message);
    }
    private static byte[] CanonicalReadModel(SceneFixture fixture)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        writer.Write(fixture.Scene.CreateAcknowledgment(fixture.Envelope).ToByteArray());
        writer.Write(fixture.Scene.OwnedState.Encode());
        writer.Write(fixture.Scene.PlayerMass[0]); writer.Write(fixture.Scene.SpawnVersions[0]);
        foreach (var body in fixture.Scene.Bodies)
        {
            writer.Write(body.Active); writer.Write(body.Owner); writer.Write(body.Generation); writer.Write(body.Mass); writer.Write(body.MergeAt);
            writer.Write(body.Position.X); writer.Write(body.Position.Y); writer.Write(body.Previous.X); writer.Write(body.Previous.Y);
            writer.Write(body.Velocity.X); writer.Write(body.Velocity.Y);
        }
        return stream.ToArray();
    }
    private static void OriginalNativeCase(bool crossing)
    {
        // Same geometry and masses as original-main cases2/5. The oracle's
        // optional owner speed calculation was skipped, so motion below is
        // compared to the real shared kernel, not to its fixture speedscale1.
        var source = World(100, 50, new V2(100, 100), new V2(crossing ? 101.7f : 100, 100),
            new V2(10, 0), default, 0, 25);
        var baseline = source.CaptureOwnedState(0); var expected = new OwnedPredictionSimulation(); expected.Install(baseline);
        Check(expected.Step(new PlayerCommand { Direction = new V2(1, 0) }, 26), "Shared original-case step failed");
        Check(expected.GetBody(0).Active && !expected.GetBody(1).Active && expected.GetBody(0).Mass == 150 &&
            expected.GetBody(0).Generation == 1, "Shared kernel disagrees with original-main merge mutation");
        var fixture = Scene(source, crossing ? "MERGE-ORIGINAL-CROSS" : "MERGE-ORIGINAL-NEAR");
        byte[] canonical = CanonicalReadModel(fixture);
        var prediction = new Predictor(); prediction.Capture(fixture.Scene, 100, 0); prediction.Advance(100); prediction.Advance(100.04);
        Check(prediction.TryBodySample(0, out var receiver) && !prediction.TryBodySample(1, out _) && prediction.ControlsSlot(1),
            "Main local self-merge stayed fenced behind authority topology");
        SameBody(expected.GetBody(0), receiver, true, "Original-main merge presentation");
        Check(receiver.Generation == baseline.GetBody(0).Generation && receiver.Owner == 0 && receiver.Mass == 150,
            "Self-merge invented a receiver life/owner or lost summed mass");
        Check(canonical.SequenceEqual(CanonicalReadModel(fixture)) && fixture.Scene.Bodies[1].Active && fixture.Scene.Bodies[0].Mass == 100,
            "Local merge altered committed server readmodel/hash instead of presentation only");
    }

    private static void SixthStepAndCorrection()
    {
        var source = World(4000, 100, new V2(125, 125), new V2(125.2f, 125), new V2(14, 0), new V2(14, 0), 4.24f, 100);
        var baseline = source.CaptureOwnedState(0); var reference = new OwnedPredictionSimulation(); reference.Install(baseline);
        for (int step = 1; step <= 5; step++) Check(reference.Step(new PlayerCommand { Direction = new V2(1, 0) }, 100 + step), "Future-merge setup step failed");
        Check(reference.GetBody(1).Active, "Sixth-step fixture merged before its native deadline");
        Check(reference.Step(new PlayerCommand { Direction = new V2(1, 0) }, 106) && !reference.GetBody(1).Active && reference.GetBody(0).Mass == 4100,
            "Real shared fixture did not merge at step6");
        var fixture = Scene(source, "MERGE-SIXTH"); byte[] canonical = CanonicalReadModel(fixture);
        var prediction = new Predictor(); prediction.Capture(fixture.Scene, 100, 0);
        Body previous = default; double previousLead = -1; bool seenMerge = false; float maximumJump = 0;
        for (int frame = 0; frame <= 18; frame++)
        {
            prediction.Advance(100 + frame * .016);
            Check(prediction.TryBodySample(0, out var receiver), "Self-merge removed its receiver");
            int steps = (int)Math.Ceiling(prediction.LeadSeconds / .04 - 1e-8);
            var actualKernel = new OwnedPredictionSimulation(); actualKernel.Install(baseline);
            for (int step = 1; step <= steps; step++) Check(actualKernel.Step(new PlayerCommand { Direction = new V2(1, 0) }, 100 + step), "Reference short hypothesis refused");
            bool expectedSibling = actualKernel.GetBody(1).Active;
            Check(prediction.TryBodySample(1, out var sibling) == expectedSibling,
                "Step6 active topology differs from actual self-merge physics");
            Check(receiver.Generation == 1 && receiver.Owner == 0 && receiver.Mass == actualKernel.GetBody(0).Mass,
                "Receiver identity/mass did not follow actual self-merge kernel");
            float total = receiver.Mass + (expectedSibling ? sibling.Mass : 0);
            Check(total == 4100, "Owned render samples lost/doubled self-merge mass");
            if (expectedSibling) Check(sibling.Generation == 2 && sibling.Owner == 0, "Sibling borrowed a fake new life");
            else seenMerge = true;
            float alpha = steps == 0 ? 1 : (float)Math.Clamp((prediction.LeadSeconds - (steps - 1) * .04) / .04, 0, 1);
            Body exact = actualKernel.GetBody(0);
            V2 position = steps == 0 ? baseline.GetBody(0).Position : exact.Previous + (exact.Position - exact.Previous) * alpha;
            Check((receiver.Position - position).Length < .001f, "Receiver stopped on a last-compatible trajectory instead of integrating its merged state");
            if (frame > 0)
            {
                maximumJump = Math.Max(maximumJump, (receiver.Position - previous.Position).Length);
                Check(receiver.Position.X >= previous.Position.X - .001f, "A local merge pulled its moving receiver backward");
                if (seenMerge && prediction.LeadSeconds > previousLead + .001)
                    Check(receiver.Position.X > previous.Position.X + .00001f, "Step6 merge froze receiver despite advancing prediction time");
            }
            Check(canonical.SequenceEqual(CanonicalReadModel(fixture)), "Prediction mutated canonical hash/scene data");
            previous = receiver; previousLead = prediction.LeadSeconds;
        }
        Check(seenMerge && maximumJump < .45f, "Sixth-step self-merge was hidden or introduced a large receiver snap");
        // A newer verified scene can contradict the local merge hypothesis.
        // Both original lives must reappear; never persist a speculative eat.
        var counter = source.CaptureCheckpoint(); counter.Tick = 101;
        for (int i = 0; i < 2; i++) { var body = counter.Bodies[i]; body.MergeAt = 1000; counter.Bodies[i] = body; }
        counter.Bodies[1].Position = counter.Bodies[1].Previous = new V2(135, 125);
        var counterSource = new MatchSimulation(source.Config); counterSource.RestoreCheckpoint(counter);
        var contrary = Scene(counterSource, "MERGE-SIXTH");
        prediction.Capture(contrary.Scene, 100.29, 0); prediction.Advance(100.29);
        Check(prediction.TryBodySample(0, out var restoredReceiver) && prediction.TryBodySample(1, out var restoredSibling) &&
            restoredReceiver.Generation == 1 && restoredReceiver.Mass == 4000 && restoredSibling.Generation == 2 && restoredSibling.Mass == 100,
            "New authoritative counterevidence did not reverse a speculative self-merge");
        Check(contrary.Scene.Bodies[1].Active && contrary.Scene.Bodies[0].Mass == 4000, "Reversal corrupted authority");
        // A real authoritative life replacement clears old corrections and
        // speculative inactive state even when the local slot is reused.
        var life = counterSource.CaptureCheckpoint(); life.Tick = 102; life.Generation = 3; life.SpawnVersions[0]++;
        var replacement = life.Bodies[0]; replacement.Generation = 3; replacement.Mass = 100;
        replacement.Position = replacement.Previous = new V2(20, 20); replacement.Velocity = replacement.LastVelocity = replacement.Steering = replacement.Impulse = default;
        life.Bodies[0] = replacement; life.Bodies[1].Active = false; life.Directions[0] = default;
        var lifeSource = new MatchSimulation(source.Config); lifeSource.RestoreCheckpoint(life);
        prediction.Capture(Scene(lifeSource, "MERGE-SIXTH").Scene, 100.30, 0); prediction.Advance(100.30);
        Check(prediction.TryBodySample(0, out var fresh) && fresh.Generation == 3 && fresh.Mass == 100 &&
            (fresh.Position - new V2(20, 20)).Length < .001f && !prediction.TryBodySample(1, out _),
            "New authoritative life retained old merge/correction state");
        prediction.Reset(); Check(!prediction.TryBodySample(0, out _) && prediction.PendingControlCount == 0, "Reset kept speculative merge state");
        prediction.Capture(Scene(source, "MERGE-NEW-SESSION", 2).Scene, 200, 0); prediction.Advance(200);
        Check(prediction.TryBodySample(0, out var resetReceiver) && prediction.TryBodySample(1, out var resetSibling) &&
            resetReceiver.Generation == 1 && resetReceiver.Mass == 4000 && resetSibling.Generation == 2 && resetSibling.Mass == 100 &&
            (resetReceiver.Position - source.Bodies[0].Position).Length < .001f,
            "New session inherited a previous session's merged topology or correction");
        Console.WriteLine("OWNED_SELF_MERGE_SAMPLE native_cases=2,5 future_step=6 max_jump=" + maximumJump.ToString("0.000000"));
    }
    private static void SameBody(Body expected, Body actual, bool position, string reason)
    {
        Check(expected.Active == actual.Active && expected.Generation == actual.Generation && expected.Owner == actual.Owner &&
            expected.Mass == actual.Mass && Math.Abs(expected.MergeAt - actual.MergeAt) < .001f &&
            (!position || (expected.Position - actual.Position).Length < .001f) && (expected.Velocity - actual.Velocity).Length < .001f, reason);
    }
    private static void Check(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
}
