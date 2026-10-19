using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

// Integration of actual shared physics, canonical scene decoding and the real
// NetworkOwnedPrediction public API. It is not an oracle for official native
// ahead-time behavior, enemy prediction, or Unity render/touch latency.
public static class OwnedActionPredictionChecks
{
    private static readonly V2 Right = new(1, 0);
    public static void Run()
    {
        var failures = new List<Exception>();
        void Case(string name, Action check) { try { check(); } catch (Exception error) { failures.Add(new InvalidOperationException(name + ": " + error.Message, error)); } }
        Case("split_preview_claim", SplitPreviewClaim);
        Case("recursive_split_claim", RecursiveSplitClaim);
        Case("held_feed_kernel_ordinals",()=>HeldFeed(false));
        Case("held_feed80_kernel_ordinals",()=>HeldFeed(true));
        Case("invalid_feed_mass", InvalidFeed);
        Case("split_no_birth", () => TerminalSplit(false));
        Case("split_expired", () => TerminalSplit(true));
        Case("claimed_feed_fast_lane_death_reuse", ClaimedFeed);
        Case("claimed_feed_wall_stop_legacy_rebound", ClaimedFeedWall);
        Case("same_frame_dead_birth", SameFrameDead);
        Case("feed_aoi_return", FeedAoiReturn);
        Case("session_reset_silence", ScopeReset);
        if (failures.Count != 0) throw new AggregateException("Owned action integration regression", failures);
        Console.WriteLine("OWNED_ACTION_PREDICTION_CHECKS PASS actual_shared_physics split_preview arbitrary_canonical_slots_generation recursive_parent_claim held_80ms_and_legacy120ms_pulses no_birth_expiry sameframe_dead feed_claim_fastlane death_life_reuse canonical_unchanged scope_reset_silence");
    }
    private static void Check(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    private static ControlFrame Control(uint seq = 1, bool feed = false, uint stream = 0) => new()
    { ControlSeq = seq, Steering = SteeringIntent.SetDirection, DirectionX = 32767, FeedHeld = feed, FeedStreamSeq = stream };
    private static SplitFrame Split(uint seq = 1) => new() { ActionSeq = seq, DirectionX = 32767 };
    private static PlayerCommand Command(bool split = false, bool feed = false) => new()
    { Direction = Right, Split = split, HasSplitDirection = split, SplitDirection = Right, SplitRatio = split ? .5f : 0, Feed = feed };
    private sealed record Canonical(ReplicatedScene Scene, Envelope Envelope);
    private sealed class Fixture
    {
        public readonly MatchSimulation World;
        public readonly RoomSpec Spec;
        public readonly List<ActionBirthReceipt> Receipts = new();
        public readonly NetworkOwnedPrediction Prediction = new();
        public Canonical Initial;
        public uint Stream, Next; public bool Held;private readonly bool fastHeld;
        public uint Spawn => (uint)World.SpawnVersions[0];
        public Fixture(float mass = 400, int players = 1, bool enemyEats = false,V2? birthPosition=null,bool feedStopsAtBoundary=true,bool fastHeld=false)
        {
            this.fastHeld=fastHeld;
            World = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4417, duration: 120,
                players: players, foodCount: 0, playerStartMass: mass, uniformStartMass: true,feedStopsAtBoundary:feedStopsAtBoundary));
            for (int p = 0; p < players; p++) World.SetHumanControlled(p, true);
            var cp = World.CaptureCheckpoint(); cp.Tick = 100; cp.Generation = 100; cp.WorldEntityGeneration = 100;
            Array.Clear(cp.VirusActive); cp.Directions[0] = Right;
            for (int p = 0; p < players; p++)
            {
                var body = cp.Bodies[p * 16]; body.Generation = 10 + p;
                body.Position = body.Previous = p == 0 ? birthPosition??new V2(125, 125) : new V2(enemyEats ? 132 : 220, enemyEats ? 125 : 220);
                body.Velocity = body.LastVelocity = p == 0 ? new V2(7, 0) : default;
                body.Impulse = body.Steering = default; body.MergeAt = 1000;
                if (p != 0 && enemyEats) body.Mass = 20000;
                cp.Bodies[p * 16] = body;
            }
            World.RestoreCheckpoint(cp);
            string room = "OWNED-ACTIONS-" + Guid.NewGuid().ToString("N");
            Spec = new RoomSpec(room, room, 1, "free", players, 0, mass,
                Enumerable.Range(0, players).Select(p => new MemberSpec("owner" + p, p, "Player" + p)).ToArray(), true, 4417);
            Initial = Capture(); Prediction.Capture(Initial.Scene, 100, 0); Prediction.Advance(100);
        }
        public ActionBirthState Journal()
        {
            var state = new ActionBirthState { SpawnVersion = Spawn, ReceiptFloor = 1, ReceiptTip = (uint)Receipts.Count,
                FeedStreamSeq = Stream, FeedHeld = Held, NextEmissionOrdinal = Next };
            state.Receipts.Add(Receipts.Select(r => r.Clone())); return state;
        }
        public Canonical Capture(uint control = 0, uint split = 0, uint session = 1)
        {
            var owned = new OwnedPredictionState { Physics = ByteString.CopyFrom(World.CaptureOwnedState(0).Encode()),
                ProcessedControlSeq = control, ProcessedSplitSeq = split, ActionBirths = Journal() };
            var view = SceneReplication.Capture(World, Spec, 0, null, owned);
            var envelope = new Envelope { ProtocolVersion = 1, RoomId = Spec.RoomId, RoomGeneration = 1, SessionGeneration = session,
                SubscriptionGeneration = 1, BaselineId = 1, ServerTick = (uint)World.Tick,
                Baseline = SceneReplication.Baseline(view, World, 0, 1) };
            envelope.Baseline.IndependentControls = true;envelope.Baseline.HeldFeed80=fastHeld;
            var scene = new ReplicatedScene(); scene.Apply(Envelope.Parser.ParseFrom(envelope.ToByteArray()));
            return new Canonical(scene, envelope);
        }
        public SimulationActionTrace Step(bool split = false, bool feed = false, uint splitSequence = 0, uint ordinal = 0)
        {
            var commands = new PlayerCommand[World.Config.Players]; commands[0] = Command(split, feed);commands[0].FastHeldFeed=feed&&fastHeld;
            var sources = new SimulationActionSource[World.Config.Players];
            sources[0] = new SimulationActionSource(1, splitSequence, feed ? Stream : 0, feed ? ordinal : 0);
            Array.Clear(World.VirusActive); World.Step(commands, sources); return World.CaptureActionTrace(0);
        }
        public void Add(SimulationActionTrace trace, Dictionary<int, int>? childRemap = null)
        {
            for (int n = 0; n < trace.AttemptCount; n++)
            {
                var attempt = trace.Attempt(n);
                if (attempt.Kind == SimulationBirthKind.Feed && !attempt.FeedPulseOpened) continue;
                var receipt = new ActionBirthReceipt { ReceiptSeq = (uint)Receipts.Count + 1, AppliedTick = (uint)attempt.AppliedTick,
                    ActionClockMillis = (ulong)attempt.ActionClockMilliseconds, SpawnVersion = (uint)attempt.SpawnVersion,
                    Kind = attempt.Kind == SimulationBirthKind.Split ? ActionBirthKind.Split : ActionBirthKind.Feed,
                    SplitActionSeq = attempt.Source.SplitActionSequence, FeedStreamSeq = attempt.Source.FeedStreamSequence,
                    EmissionOrdinal = attempt.Source.FeedEmissionOrdinal,
                    Disposition = attempt.BirthCount == 0 ? ActionDisposition.NoBirth : ActionDisposition.Executed };
                for (int b = 0; b < attempt.BirthCount; b++)
                {
                    var birth = trace.Birth(attempt.FirstBirthIndex + b);
                    int slot = childRemap is not null && childRemap.TryGetValue(birth.ChildAbsoluteSlot, out int mapped) ? mapped : birth.ChildAbsoluteSlot;
                    receipt.Births.Add(new ActionBirthMapping { ParentSlot = (uint)birth.ParentAbsoluteSlot,
                        ParentLifeGeneration = (uint)birth.ParentLifeGeneration, ChildEntityId = Entity(birth.Kind, slot),
                        ChildLifeGeneration = (uint)birth.ChildLifeGeneration, PostStepAlive = birth.PostStepAlive });
                }
                Receipts.Add(receipt);
                if (attempt.Kind == SimulationBirthKind.Feed) Next++;
            }
        }
        public void AdvanceGeneration(int generation)
        { var cp = World.CaptureCheckpoint(); cp.Generation = generation; cp.WorldEntityGeneration = generation; World.RestoreCheckpoint(cp); }
        public void MoveChildren(Dictionary<int, int> remap, bool feed = false)
        {
            // Deliberately permute actual Domain outputs, preserving physical
            // values, to exercise canonical identity assignment independently
            // from this replay's first-free-slot/global counters.
            var cp = World.CaptureCheckpoint();
            if (feed)
            {
                int required = remap.Values.Max() + 1;
                if (required > cp.Pellets.Length)
                {
                    Array.Resize(ref cp.Pellets, required);
                    int previous = cp.FeedProducerSlots.Length;
                    Array.Resize(ref cp.FeedProducerSlots, required - World.Config.FoodCount);
                    Array.Fill(cp.FeedProducerSlots, -1, previous, cp.FeedProducerSlots.Length - previous);
                }
                var copied = remap.ToDictionary(p => p.Value, p => cp.Pellets[p.Key]);
                foreach (int old in remap.Keys) cp.Pellets[old].Active = false;
                foreach (var item in copied) cp.Pellets[item.Key] = item.Value;
            }
            else
            {
                var copied = remap.ToDictionary(p => p.Value, p => cp.Bodies[p.Key]);
                foreach (int old in remap.Keys) cp.Bodies[old].Active = false;
                foreach (var item in copied) cp.Bodies[item.Key] = item.Value;
            }
            World.RestoreCheckpoint(cp);
        }
    }
    private static ulong Entity(SimulationBirthKind kind, int slot) => ((kind == SimulationBirthKind.Split ? 1ul : 2ul) << 32) | (uint)(slot + 1);
    private static byte[] Committed(Canonical canonical)
    {
        var scene = canonical.Scene; using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
        w.Write(scene.CreateAcknowledgment(canonical.Envelope).ToByteArray()); w.Write(scene.OwnedState.Encode()); w.Write(scene.ActionBirths.ToByteArray());
        foreach (var b in scene.Bodies) { w.Write(b.Active); w.Write(b.Owner); w.Write(b.Generation); w.Write(b.Mass);
            w.Write(b.Position.X); w.Write(b.Position.Y); w.Write(b.Previous.X); w.Write(b.Previous.Y); w.Write(b.Velocity.X); w.Write(b.Velocity.Y); }
        foreach (var p in scene.Pellets) { w.Write(p.Active); w.Write(p.LifeGeneration); w.Write(p.Mass); w.Write(p.Position.X); w.Write(p.Position.Y); }
        return stream.ToArray();
    }
    private static int Visible(NetworkOwnedPrediction p) => Enumerable.Range(0, 16).Count(i => p.TryBodySample(i, out _));
    private static void SameBody(Body expected, Body sample, string label)
    { Check(expected.Active == sample.Active && expected.Owner == sample.Owner && expected.Generation == sample.Generation &&
        expected.Mass == sample.Mass && (expected.Position - sample.Position).Length <= .001f &&
        (expected.Velocity - sample.Velocity).Length <= .001f, label); }
    private static void SplitPreviewClaim()
    {
        var f = new Fixture(); var p = f.Prediction; byte[] unchanged = Committed(f.Initial);
        p.Submit(Control(), 100); p.Submit(Split(), 100); p.Submit(Split(), 100);
        p.Advance(100.04); var trace = f.Step(split: true, splitSequence: 1);
        Check(trace.BirthCount == 1 && Visible(p) == 2 && p.PendingSplitCount == 1, "Real split did not preview exactly once");
        var birth = trace.Birth(0); Check(p.TryBodySample(birth.ChildAbsoluteSlot, out var preview), "Predicted child absent");
        SameBody(f.World.Bodies[birth.ChildAbsoluteSlot], preview, "Preview differs from full Domain split movement");
        ulong visual = p.BodyVisualIdentity(birth.ChildAbsoluteSlot); Check(visual != 0, "Provisional split lacks stable visual identity");
        Check(unchanged.SequenceEqual(Committed(f.Initial)) && !f.Initial.Scene.Bodies[1].Active, "Split preview mutated canonical scene/hash");
        // Copy the actual split result into a different canonical slot/life.
        // This deliberate identity permutation preserves real physical values;
        // it is not a claim that identical world inputs pick arbitrary slots.
        var cp = f.World.CaptureCheckpoint(); cp.Bodies[birth.ChildAbsoluteSlot].Generation = 501; cp.Generation = 501;
        f.World.RestoreCheckpoint(cp);
        var remap = new Dictionary<int, int> { [birth.ChildAbsoluteSlot] = 7 }; f.MoveChildren(remap);
        f.Add(trace, remap); f.Receipts[0].Births[0].ChildLifeGeneration = 501;
        var current = f.Capture(control: 1, split: 1); byte[] committed = Committed(current);
        p.Capture(current.Scene, 100.04, 0); p.Advance(100.04);
        Check(Visible(p) == 2 && p.TryBodySample(7, out var claimed) && claimed.Generation == 501 && p.BodyVisualIdentity(7) == visual &&
            !p.TryBodySample(1, out _) && p.PendingSplitCount == 0, "Different canonical slot/life did not claim original split visual");
        Check(committed.SequenceEqual(Committed(current)), "Claim changed canonical physics/hash");
    }
    private static void RecursiveSplitClaim()
    {
        var f = new Fixture(); var p = f.Prediction;
        p.Submit(Control(), 100); p.Submit(Split(1), 100); p.Submit(Split(2), 100.04); p.Advance(100.08);
        // Unpermuted full authority is the independent expected physics side.
        var expected = new Fixture(); var one = expected.Step(split: true, splitSequence: 1); var two = expected.Step(split: true, splitSequence: 2);
        Check(one.BirthCount == 1 && two.BirthCount == 2 && Visible(p) == 4 && p.PendingSplitCount == 2, "Repeated split setup did not produce four real fragments");
        foreach (int slot in Enumerable.Range(0, 16).Where(i => expected.World.Bodies[i].Active))
        { Check(p.TryBodySample(slot, out var sample), "Recursive preview body absent"); SameBody(expected.World.Bodies[slot], sample, "Recursive preview differs from full Domain"); }
        ulong firstVisual = p.BodyVisualIdentity(one.Birth(0).ChildAbsoluteSlot);
        ulong rootGrand = p.BodyVisualIdentity(two.CopyBirths().Single(b => b.ParentAbsoluteSlot == 0).ChildAbsoluteSlot);
        ulong childGrand = p.BodyVisualIdentity(two.CopyBirths().Single(b => b.ParentAbsoluteSlot == one.Birth(0).ChildAbsoluteSlot).ChildAbsoluteSlot);
        Check(new[] { firstVisual, rootGrand, childGrand }.Distinct().Count() == 3 && firstVisual != 0, "Recursive provisional identities collapsed");
        f.AdvanceGeneration(1500); var first = f.Step(split: true, splitSequence: 1);
        var firstMap = new Dictionary<int, int> { [first.Birth(0).ChildAbsoluteSlot] = 7 }; f.MoveChildren(firstMap); f.Add(first, firstMap);
        var second = f.Step(split: true, splitSequence: 2);
        var secondMap = new Dictionary<int, int>();
        foreach (var b in second.CopyBirths()) secondMap[b.ChildAbsoluteSlot] = b.ParentAbsoluteSlot == 0 ? 4 : 10;
        f.MoveChildren(secondMap); f.Add(second, secondMap);
        var current = f.Capture(control: 1, split: 2); byte[] unchanged = Committed(current);
        p.Capture(current.Scene, 100.08, 0); p.Advance(100.08);
        Check(Visible(p) == 4 && p.PendingSplitCount == 0 && p.BodyVisualIdentity(7) == firstVisual &&
            p.BodyVisualIdentity(4) == rootGrand && p.BodyVisualIdentity(10) == childGrand,
            "Recursive child of an unconfirmed parent lost stable identity across canonical slot/global-generation changes");
        Check(unchanged.SequenceEqual(Committed(current)), "Recursive claim changed canonical state");
    }
    private static void HeldFeed(bool fast)
    {
        var f = new Fixture(1000,fastHeld:fast); var p = f.Prediction; f.Stream = f.Next = 1; f.Held = true;
        p.Submit(Control(feed: true, stream: 1), 100); int pulses = 0; byte[] initialBytes = Committed(f.Initial);
        for (int n = 1; n <= 6; n++)
        {
            var trace = f.Step(feed: true, ordinal: (uint)pulses + 1); if (trace.FeedPulseOpened) { pulses++; f.Add(trace); }
            p.Advance(100 + n * .04);
            Check(p.PredictedActionFeedCount == f.World.Pellets.Count(feed => feed.Active), "Held preview feed count differs from actual full Domain");
            Check(p.TryBodySample(0, out var body) && body.Mass == f.World.Bodies[0].Mass, "Held feed deducted incorrect parent mass");
            Check(initialBytes.SequenceEqual(Committed(f.Initial)), "Held feed replay mutated committed baseline/hash");
            for (int i = 0; i < p.PredictedActionFeedCount; i++)
            {
                var sample = p.ActionFeedSample(i); var actual = f.World.Pellets.Where(x => x.Active).ElementAt(i);
                Check(sample.EntityId == 0 && sample.VisualIdentity != 0 && sample.Mass == actual.Mass &&
                    (sample.Position - actual.Position).Length < .001f, "Provisional feed movement differs from actual full Domain");
            }
        }
        Check(pulses == (fast?3:2) && f.Receipts.Select(r => r.EmissionOrdinal).SequenceEqual(Enumerable.Range(1,pulses).Select(i=>(uint)i)) &&
            f.Receipts[1].AppliedTick - f.Receipts[0].AppliedTick == (fast?2:3), "Actual kernel did not open the selected feed gate / contiguous ordinals");
        Console.WriteLine("OWNED_ACTION_FEED actual_pulse_ticks=" + string.Join(",", f.Receipts.Select(r => r.AppliedTick)) +
            " actual_ordinals=" + string.Join(",", f.Receipts.Select(r => r.EmissionOrdinal)) + " preview_spores=" + p.PredictedActionFeedCount);
    }
    private static void InvalidFeed()
    {
        var f = new Fixture(30); var p = f.Prediction; f.Stream = f.Next = 1; f.Held = true; p.Submit(Control(feed: true, stream: 1), 100);
        for (int n = 1; n <= 6; n++)
        {
            var trace = f.Step(feed: true, ordinal: f.Next); f.Add(trace); p.Advance(100 + n * .04);
            Check(p.PredictedActionFeedCount == 0 && p.TryBodySample(0, out var b) && b.Mass == 30, "Invalid mass invented a spore or deducted mass");
        }
        Check(f.Receipts.Count == 2 && f.Receipts.All(r => r.Disposition == ActionDisposition.NoBirth && r.Births.Count == 0) && f.Next == 3,
            "Invalid feed mass failed to consume only actual opened-pulse ordinals");
    }
    private static void TerminalSplit(bool expired)
    {
        var f = new Fixture(); var p = f.Prediction; p.Submit(Control(), 100); p.Submit(Split(), 100); p.Advance(100.04);
        Check(Visible(p) == 2, "Terminal fixture did not first show an actual predicted split");
        if (expired)
        {
            f.Step(); f.Receipts.Add(new ActionBirthReceipt { ReceiptSeq = 1, SpawnVersion = f.Spawn,
                Kind = ActionBirthKind.Split, SplitActionSeq = 1, Disposition = ActionDisposition.Expired });
        }
        else
        {
            var cp = f.World.CaptureCheckpoint(); cp.Bodies[0].Mass = 30; f.World.RestoreCheckpoint(cp);
            var trace = f.Step(split: true, splitSequence: 1); Check(trace.BirthCount == 0, "Authority no-birth mass setup still split"); f.Add(trace);
        }
        var current = f.Capture(control: 1, split: expired ? 0u : 1u); var unchanged = Committed(current);
        p.Capture(current.Scene, 100.04, 0); p.Advance(100.04);
        Check(Visible(p) == 1 && p.PendingSplitCount == 0 && p.TryBodySample(0, out var authoritative) &&
            authoritative.Mass == f.World.Bodies[0].Mass, "NoBirth/Expired receipt left a split preview or changed its mother's mass");
        p.Submit(Split(), 100.05); p.Advance(100.08);
        bool parentSampled = p.TryBodySample(0, out var afterDuplicate);
        Console.WriteLine($"OWNED_ACTION_TERMINAL expired={expired} pending={p.PendingSplitCount} visible={Visible(p)} mass={afterDuplicate.Mass} authority_mass={f.World.Bodies[0].Mass}");
        Check(Visible(p) == 1 && p.PendingSplitCount == 0 && parentSampled &&
            afterDuplicate.Mass == f.World.Bodies[0].Mass, "A duplicate already-terminal split replayed physics / reappeared after its receipt");
        Check(unchanged.SequenceEqual(Committed(current)), "Terminal outcome mutated authority");
    }
    private static void ClaimedFeedWall()
    {
        foreach(bool stops in new[]{false,true})
        {
            var f=new Fixture(400,birthPosition:new V2(243,125),feedStopsAtBoundary:stops);var p=f.Prediction;
            f.Stream=f.Next=1;f.Held=true;p.Submit(Control(feed:true,stream:1),100);p.Advance(100.04);
            Check(p.PredictedActionFeedCount==1,"Wall fixture did not produce provisional feed");
            ulong identity=p.ActionFeedSample(0).VisualIdentity;
            var trace=f.Step(feed:true,ordinal:1);Check(trace.BirthCount==1&&trace.Birth(0).PostStepAlive,"Wall fixture was eaten before claim");
            int slot=trace.Birth(0).ChildAbsoluteSlot;f.Add(trace,new Dictionary<int,int>());
            var canonical=f.Capture(control:1);byte[] unchanged=Committed(canonical);
            p.Capture(canonical.Scene,100.04,0);p.Advance(100.04);p.Submit(Control(seq:2),100.04);
            var projected=canonical.Scene.Pellets[slot];
            for(int step=1;step<=3;step++)
            {
                projected=MatchSimulation.StepProjectile(projected,stops);p.Advance(100.04+step*.04);
                bool found=false;for(int i=0;i<p.PredictedActionFeedCount;i++)
                {
                    var sample=p.ActionFeedSample(i);if(sample.VisualIdentity!=identity)continue;found=true;
                    Check((sample.Position-projected.Position).Length<.002f,"Claimed wall trajectory differs from shared authority");
                }
                Check(found,"Wall contact removed or duplicated the claimed visual identity");
            }
            Check(stops?projected.Velocity.X==0:projected.Velocity.X<0,"Wall fixture never exercised the selected collision rule");
            Check(unchanged.SequenceEqual(Committed(canonical)),"Wall prediction changed canonical scene");
        }
    }
    private static void ClaimedFeed()
    {
        var f = new Fixture(1000); var p = f.Prediction; f.Stream = f.Next = 1; f.Held = true;
        p.Submit(Control(feed: true, stream: 1), 100); p.Advance(100.04);
        Check(p.PredictedActionFeedCount == 1, "Feed claim fixture did not first preview a spore"); ulong identity = p.ActionFeedSample(0).VisualIdentity;
        f.AdvanceGeneration(1600); var trace = f.Step(feed: true, ordinal: 1); Check(trace.BirthCount == 1 && trace.Birth(0).PostStepAlive, "Full Domain spore did not survive claim fixture");
        int physical = trace.Birth(0).ChildAbsoluteSlot; var map = new Dictionary<int, int> { [physical] = 700 }; f.MoveChildren(map, feed: true); f.Add(trace, map);
        var current = f.Capture(control: 1); byte[] unchanged = Committed(current);
        p.Capture(current.Scene, 100.04, 0); p.Advance(100.04);
        Check(p.PredictedActionFeedCount == 1, "Claim caused a feed duplicate or a zero-frame presentation hole");
        var claimed = p.ActionFeedSample(0); int life = trace.Birth(0).ChildLifeGeneration;
        Check(claimed.VisualIdentity == identity && claimed.EntityId == Entity(SimulationBirthKind.Feed, 700) &&
            claimed.LifeGeneration == life && p.SuppressesBufferedFeed(700, life), "Confirmed fast-lane feed did not inherit provisional visual identity");
        p.Advance(100.08); var projected = MatchSimulation.StepProjectile(current.Scene.Pellets[700]);
        Check(p.PredictedActionFeedCount == 1 && p.ActionFeedSample(0).VisualIdentity == identity &&
            (p.ActionFeedSample(0).Position - projected.Position).Length < .001f, "Claimed feed froze / double-integrated instead of using real projectile step");
        Check(unchanged.SequenceEqual(Committed(current)), "Claimed feed projection mutated canonical pellet/hash");
        var cp = f.World.CaptureCheckpoint(); cp.Tick = 102; cp.Pellets[700].Active = false; f.World.RestoreCheckpoint(cp); f.Held = false;
        var dead = f.Capture(control: 2); p.Capture(dead.Scene, 100.08, 0); p.Advance(100.08);
        Check(p.PredictedActionFeedCount == 0, "Current canonical death resurrected an earlier live birth receipt");
        cp = f.World.CaptureCheckpoint(); cp.Tick = 103; cp.WorldEntityGeneration = 1700;
        var reused = cp.Pellets[700]; reused.Active = true; reused.LifeGeneration = 1700; reused.Position = reused.Previous = new V2(150, 150); cp.Pellets[700] = reused;
        f.World.RestoreCheckpoint(cp); var newLife = f.Capture(control: 2); p.Capture(newLife.Scene, 100.12, 0); p.Advance(100.12);
        Check(p.PredictedActionFeedCount == 0 && !p.SuppressesBufferedFeed(700, 1700), "Reused canonical feed slot stole/resurrected an old preview identity");
    }
    private static void SameFrameDead()
    {
        var f = new Fixture(1000, 2, enemyEats: true); var p = f.Prediction; f.Stream = f.Next = 1; f.Held = true;
        p.Submit(Control(feed: true, stream: 1), 100); p.Advance(100.04);
        Check(p.PredictedActionFeedCount == 1, "Same-frame death fixture lacks the pre-authority local spore");
        var trace = f.Step(feed: true, ordinal: 1); f.Add(trace);
        Check(trace.BirthCount == 1 && !trace.Birth(0).PostStepAlive && !f.World.Pellets[trace.Birth(0).ChildAbsoluteSlot].Active,
            "Actual full-world enemy interaction did not consume the newborn in its birth tick");
        var current = f.Capture(control: 1); byte[] unchanged = Committed(current);
        p.Capture(current.Scene, 100.04, 0); p.Advance(100.04);
        Check(p.PredictedActionFeedCount == 0, "PostStepAlive=false did not end the provisional feed visual");
        Check(unchanged.SequenceEqual(Committed(current)), "Dead birth reconciliation altered canonical state");
    }
    private static Canonical HideFeed(Canonical full, ulong entity)
    {
        var envelope = full.Envelope.Clone(); var baseline = envelope.Baseline;
        var record = baseline.Entities.Single(e => e.EntityId == entity); baseline.Entities.Remove(record);
        baseline.View = new ViewRect { MinX = 120 * 1024, MinY = 120 * 1024, MaxX = 126 * 1024, MaxY = 130 * 1024 };
        Check(record.X > baseline.View.MaxX, "AOI fixture did not actually put feed outside the filtered view");
        var canonical = new CanonicalState { ServerTick = envelope.ServerTick, ObservedSlot = baseline.ObservedSlot,
            View = baseline.View, OwnedPrediction = baseline.OwnedPrediction };
        canonical.Entities.Add(baseline.Entities.OrderBy(e => e.EntityId)); canonical.Players.Add(baseline.Players.OrderBy(p => p.Slot));
        baseline.StateSha256 = ByteString.CopyFrom(System.Security.Cryptography.SHA256.HashData(canonical.ToByteArray()));
        var scene = new ReplicatedScene(); scene.Apply(Envelope.Parser.ParseFrom(envelope.ToByteArray()));
        return new Canonical(scene, envelope);
    }
    private static void FeedAoiReturn()
    {
        var f = new Fixture(1000); var p = f.Prediction; f.Stream = f.Next = 1; f.Held = true;
        p.Submit(Control(feed: true, stream: 1), 100); p.Advance(100.04);
        Check(p.PredictedActionFeedCount == 1, "AOI fixture lacks actual feed preview");
        ulong identity = p.ActionFeedSample(0).VisualIdentity;
        var trace = f.Step(feed: true, ordinal: 1); f.Add(trace);
        Check(trace.BirthCount == 1 && trace.Birth(0).PostStepAlive, "AOI fixture feed did not survive real physics");
        int slot = trace.Birth(0).ChildAbsoluteSlot, life = trace.Birth(0).ChildLifeGeneration;
        ulong entity = Entity(SimulationBirthKind.Feed, slot);
        var hidden = HideFeed(f.Capture(control: 1), entity); byte[] hiddenBytes = Committed(hidden);
        p.Capture(hidden.Scene, 100.04, 0); p.Advance(100.04);
        Check(!hidden.Scene.Pellets[slot].Active && p.PredictedActionFeedCount == 0, "Filtered entity leaked an action visual outside current AOI");
        f.Step(feed: true, ordinal: f.Next); var returned = f.Capture(control: 1); byte[] returnedBytes = Committed(returned);
        Check(returned.Scene.ActionBirths.ReceiptTip == hidden.Scene.ActionBirths.ReceiptTip && returned.Scene.Pellets[slot].Active,
            "AOI return fixture changed receipt tip or failed to reintroduce same canonical life");
        p.Capture(returned.Scene, 100.08, 0); p.Advance(100.08);
        var fast = Enumerable.Range(0, p.PredictedActionFeedCount).Select(p.ActionFeedSample).Where(sample => sample.EntityId == entity && sample.LifeGeneration == life).ToArray();
        bool buffered = !p.SuppressesBufferedFeed(slot, life);
        Check(fast.Length + (buffered ? 1 : 0) == 1, "AOI same-tip return is entirely hidden or duplicated across fast/buffered lanes");
        if (fast.Length == 1) Check(fast[0].VisualIdentity == identity, "AOI return lost the claimed feed's stable visual identity");
        Check(hiddenBytes.SequenceEqual(Committed(hidden)) && returnedBytes.SequenceEqual(Committed(returned)), "AOI reconciliation changed canonical/hash");
    }
    private static void ScopeReset()
    {
        var f = new Fixture(); var p = f.Prediction; p.Submit(Control(feed: true, stream: 1), 100); p.Submit(Split(), 100); p.Advance(100.04);
        Check(Visible(p) >= 2 && p.PendingSplitCount == 1, "Scope fixture lacks real pending actions");
        p.Advance(100.5); Check(!p.ActionPredictionActive && p.PredictedActionFeedCount == 0 && !p.TryBodySample(0, out _), "Stale authority continued showing preview ghosts");
        p.Reset(); Check(p.PendingSplitCount == 0 && p.PredictedActionFeedCount == 0 && p.BodyVisualIdentity(0) == 0, "Explicit reset retained action identities");
        var nextSession = f.Capture(session: 2); p.Capture(nextSession.Scene, 200, 0); p.Advance(200);
        Check(p.ActionPredictionActive && Visible(p) == 1 && p.PendingSplitCount == 0 && p.PredictedActionFeedCount == 0, "New session inherited previous pending split/feed");
        p.Submit(Split(), 200); p.Advance(200.04); Check(Visible(p) == 2, "Fresh session cannot reuse a fresh action sequence");
        var cp = f.World.CaptureCheckpoint(); cp.Tick = 101; cp.SpawnVersions[0]++;
        cp.Bodies[0].Generation = 99; cp.Generation = 999; cp.Bodies[0].Position = cp.Bodies[0].Previous = new V2(20, 20);
        f.World.RestoreCheckpoint(cp); var respawn = f.Capture(session: 2); byte[] respawnBytes = Committed(respawn);
        p.Capture(respawn.Scene, 200.04, 0); p.Advance(200.04);
        Check(Visible(p) == 1 && p.PendingSplitCount == 0 && p.PredictedActionFeedCount == 0 &&
            p.TryBodySample(0, out var fresh) && fresh.Generation == 99 && (fresh.Position - new V2(20, 20)).Length < .001f,
            "New authoritative spawn inherited a pending action or old visual correction");
        p.Submit(Split(1), 200.05); p.Advance(200.08);
        Check(Visible(p) == 1 && p.PendingSplitCount == 0, "Respawn reused an old action sequence from the same session");
        p.Submit(Split(2), 200.08); p.Advance(200.12);
        Check(Visible(p) == 2 && p.PendingSplitCount == 1, "Respawn blocked a genuinely new split sequence");
        Check(respawnBytes.SequenceEqual(Committed(respawn)), "Post-respawn actions mutated canonical/hash");
    }
}
