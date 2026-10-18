using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

// Real world capture, canonical wire decoding and the actual actor selection
// boundary. The camera rectangles are display inputs, not a copied camera or
// physics implementation. No timer race is used to decide when an input ran.
public static class CameraViewAoiChecks
{
    private const int Q = 1024;
    private static readonly ulong FoodId = (2ul << 32) | 1;
    private static readonly ulong FeedId = (2ul << 32) | 5;
    private static readonly ulong EnemyId = (1ul << 32) | 17;
    private static void Check(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    private static ViewRect Rect(int x0, int y0, int x1, int y1) => new() {
        MinX = x0 * Q, MinY = y0 * Q, MaxX = x1 * Q, MaxY = y1 * Q };
    private static ViewRect Camera(bool spread) => spread ? Rect(0, 48, 250, 202) : Rect(80, 104, 170, 146);

    public static async Task Run()
    {
        CaptureAndRawScene(false);
        CaptureAndRawScene(true);
        await ActualActor(false);
        await ActualActor(true);
        await InvalidIngress();
        LaneScope();
        Console.WriteLine("CAMERA_VIEW_AOI_CHECKS PASS real_domain_wide_and_vertical_split food_enemy_feed_edges padded_clipped_union " +
            "legacy_canonical_unchanged raw_baseline_compact_delta_hash malformed_atomic selected_not_received coalesced_clone " +
            "expired_no_view_or_ack same_session_baseline_preserved new_session_clear independent_players_only");
    }

    private static RoomSpec Spec(string id = "CAMERA-AOI") => new(id, id, 1, "free", 2, 4, 1000,
        [new MemberSpec("camera-owner", 0, "Owner"), new MemberSpec("camera-enemy", 1, "Enemy")], true, 4417);
    private static MatchSimulation Simulation(bool spread)
    {
        var sim = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4417, duration: 120,
            players: 2, foodCount: 4, playerStartMass: 1000, uniformStartMass: true));
        sim.SetHumanControlled(0, true); sim.SetHumanControlled(1, true);
        var cp = sim.CaptureCheckpoint(); cp.Tick = 100; Array.Clear(cp.Bodies); Array.Clear(cp.Pellets); Array.Clear(cp.VirusActive);
        cp.Bodies[0] = new Body { Active = true, Owner = 0, Mass = 1000, Generation = 1,
            Position = new V2(125, spread ? 80 : 125), Previous = new V2(125, spread ? 80 : 125), MergeAt = 1000 };
        if (spread) cp.Bodies[1] = new Body { Active = true, Owner = 0, Mass = 1000, Generation = 2,
            Position = new V2(125, 170), Previous = new V2(125, 170), MergeAt = 1000 };
        float x = spread ? 30 : 169;
        cp.Bodies[16] = new Body { Active = true, Owner = 1, Mass = 30, Generation = 3,
            Position = new V2(x, 130), Previous = new V2(x, 130), MergeAt = 1000 };
        cp.Generation = 3;
        cp.Pellets[0] = new Pellet { Active = true, Mass = 1, LifeGeneration = 1, Position = new V2(x, 120), Previous = new V2(x, 120) };
        cp.Pellets[4] = new Pellet { Active = true, Mass = 14, LifeGeneration = 2, Position = new V2(x, 125), Previous = new V2(x, 125), SpawnTick = 100 };
        sim.RestoreCheckpoint(cp); return sim;
    }
    private static void HasEdges(ViewSnapshot view, string context)
    {
        Check(view.Entities.ContainsKey(FoodId) && view.Entities[FoodId].Kind == EntityKind.Food, context + " missed visible edge food");
        Check(view.Entities.ContainsKey(FeedId) && view.Entities[FeedId].Kind == EntityKind.Feed, context + " missed visible edge feed");
        Check(view.Entities.ContainsKey(EnemyId) && view.Entities[EnemyId].Kind == EntityKind.Body, context + " missed visible edge enemy");
    }
    private static ByteString Hash(ViewSnapshot view, ViewRect? rectangle = null)
    {
        var canonical = new CanonicalState { ServerTick = view.Tick, ObservedSlot = view.ObservedSlot,
            View = rectangle ?? view.View, OwnedPrediction = view.OwnedPrediction };
        canonical.Entities.Add(view.OrderedEntities); canonical.Players.Add(view.Players);
        return ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray()));
    }
    private static Envelope Wrap(RoomSpec spec, uint tick, uint baseline = 1) => new() { ProtocolVersion = 1,
        RoomId = spec.RoomId, RoomGeneration = 1, SessionGeneration = 1, SubscriptionGeneration = 1,
        BaselineId = baseline, ServerTick = tick };
    private static void CaptureAndRawScene(bool spread)
    {
        var sim = Simulation(spread); var spec = Spec(); var world = SceneReplication.CaptureWorld(sim, spec);
        var old = SceneReplication.Capture(world, 0, null);
        Check(!old.Entities.ContainsKey(FoodId) && !old.Entities.ContainsKey(FeedId) && !old.Entities.ContainsKey(EnemyId),
            "Fixture did not reproduce the real old AOI omission");
        var expectedLegacy = world.Views[0]!;
        var legacyEntities = world.Entities.Where(e => e.MaxX >= expectedLegacy.MinX && e.MaxY >= expectedLegacy.MinY &&
            e.MinX <= expectedLegacy.MaxX && e.MinY <= expectedLegacy.MaxY).Select(e => e.Record).OrderBy(e => e.EntityId).ToArray();
        var legacyCanonical = new CanonicalState { ServerTick = world.Tick, ObservedSlot = 0, View = expectedLegacy.Clone() };
        legacyCanonical.Entities.Add(legacyEntities); legacyCanonical.Players.Add(world.Players);
        Check(old.Hash.Equals(ByteString.CopyFrom(SHA256.HashData(legacyCanonical.ToByteArray()))) &&
            old.Hash.Equals(SceneReplication.Capture(world, 0, null, null, null).Hash), "Null camera changed legacy canonical bytes");
        var input = Camera(spread); var saved = input.Clone();
        var view = SceneReplication.Capture(world, 0, null, cameraView: input);
        HasEdges(view, spread ? "Vertical two-fragment camera" : "Wide camera");
        Check(view.View.MinX == Math.Max(0, Math.Min(expectedLegacy.MinX, saved.MinX - 24 * Q)) &&
            view.View.MaxX == Math.Min(250 * Q, Math.Max(expectedLegacy.MaxX, saved.MaxX + 24 * Q)) &&
            view.View.MinY == Math.Max(0, Math.Min(expectedLegacy.MinY, saved.MinY - 24 * Q)) &&
            view.View.MaxY == Math.Min(250 * Q, Math.Max(expectedLegacy.MaxY, saved.MaxY + 24 * Q)), "Camera union/padding/world clip differs");
        Check(view.Entities.ContainsKey((1ul << 32) | 1) && (!spread || view.Entities.ContainsKey((1ul << 32) | 2)),
            "Reported camera could exclude an authoritative own fragment");
        byte[] frozen = view.View.ToByteArray(); input.MinX = 200 * Q; input.MaxX = 201 * Q;
        Check(view.View.ToByteArray().SequenceEqual(frozen) && view.Hash.Equals(Hash(view)), "Caller mutation changed captured view/hash");

        var initial = Wrap(spec, old.Tick); initial.Baseline = SceneReplication.Baseline(old, sim, 0, 1);
        initial.Baseline.IndependentControls = true;
        var scene = new ReplicatedScene(); scene.Apply(Envelope.Parser.ParseFrom(initial.ToByteArray()));
        var cp = sim.CaptureCheckpoint(); cp.Tick++; sim.RestoreCheckpoint(cp);
        var expanded = SceneReplication.Capture(sim, spec, 0, old.View, cameraView: saved);
        var delta = Wrap(spec, expanded.Tick); delta.Delta = SceneReplication.Delta(old, expanded, sim, 1, 2, compact: true);
        scene.Apply(Envelope.Parser.ParseFrom(delta.ToByteArray()));
        Check(scene.Pellets[0].Active && scene.Pellets[4].Active && scene.Bodies[16].Active &&
            scene.View.Equals(expanded.View) && scene.CreateAcknowledgment(delta).Committed.StateSha256.Equals(expanded.Hash),
            "Raw compact camera delta did not commit canonical edge entities");
        var full = Wrap(spec, expanded.Tick, 2); full.Baseline = SceneReplication.Baseline(expanded, sim, 0, 3);
        full.Baseline.IndependentControls = true;
        scene.Apply(Envelope.Parser.ParseFrom(full.ToByteArray()));
        Check(scene.Pellets[0].Active && scene.Pellets[4].Active && scene.Bodies[16].Active && scene.View.Equals(expanded.View),
            "Raw expanded baseline lost edge entities");
        var cp2 = sim.CaptureCheckpoint(); cp2.Tick++; sim.RestoreCheckpoint(cp2);
        var next = SceneReplication.Capture(sim, spec, 0, expanded.View, cameraView: saved);
        var nextMessage = Wrap(spec, next.Tick, 2); nextMessage.Delta = SceneReplication.Delta(expanded, next, sim, 3, 4, compact: true);
        byte[] before = ClientState(scene, full);
        var badViews = new[] { Rect(20, 10, 10, 20), Rect(0, 0, 251, 250), Rect(-1, 0, 250, 250), next.View.Clone() };
        badViews[^1].MergeFrom(new byte[] { 0xa0, 0x06, 1 });
        foreach (var bad in badViews)
        {
            var malformed = nextMessage.Clone(); malformed.Delta.View = bad; malformed.Delta.StateSha256 = Hash(next, bad);
            bool rejected = false;
            try { scene.Apply(Envelope.Parser.ParseFrom(malformed.ToByteArray())); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected && ClientState(scene, full).SequenceEqual(before), "Bad rehashed camera view partially changed the raw client scene");
        }
        scene.Apply(Envelope.Parser.ParseFrom(nextMessage.ToByteArray()));
        Check(scene.StateId == 4 && scene.View.Equals(next.View), "Rejected view poisoned a later valid compact delta");
        foreach (var malformed in badViews)
        {
            bool rejected = false;
            try { SceneReplication.Capture(world, 0, null, cameraView: malformed); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Direct capture accepted a malformed camera view");
        }
    }
    private static byte[] ClientState(ReplicatedScene scene, Envelope identity)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        writer.Write(scene.CreateAcknowledgment(identity).ToByteArray()); writer.Write(scene.StateId); writer.Write(scene.ServerTick);
        writer.Write(scene.View.ToByteArray());
        foreach (var b in scene.Bodies) { writer.Write(b.Active); writer.Write(b.Generation); writer.Write(b.Position.X); writer.Write(b.Position.Y); writer.Write(b.Mass); }
        foreach (var p in scene.Pellets) { writer.Write(p.Active); writer.Write(p.LifeGeneration); writer.Write(p.Position.X); writer.Write(p.Position.Y); writer.Write(p.Mass); }
        return stream.ToArray();
    }

    private static async Task ActualActor(bool spread)
    {
        await using var f = await ActorFixture.Create(spread);
        var legacy = f.Capture(); f.Commit(f.Initial);
        var camera = Camera(spread); var expectedCamera = camera.Clone();
        f.Control(1, Rect(100, 110, 140, 140)); f.Control(2, camera);
        camera.MinX = 249 * Q; camera.MaxX = 250 * Q;
        f.Call("DrainControls");
        Check(f.Capture().Hash.Equals(legacy.Hash) && f.Get("CameraView") is null && f.UInt("LastControlSeq") == 2 &&
            f.UInt("ExecutedControlSeq") == 0, "Received/coalesced camera escaped execution boundary or input clone");
        f.Call("Step"); var expanded = f.Capture(); HasEdges(expanded, "Actual selected actor control");
        Check(((ViewRect)f.Get("CameraView")!).Equals(expectedCamera) && f.UInt("ExecutedControlSeq") == 2,
            "Actual selected latest control did not commit its exact detached camera");
        f.Call("Publish", f.Session); var delta = f.Peer.History.Last(e => e.Delta is not null);
        var scene = new ReplicatedScene(); scene.Apply(Envelope.Parser.ParseFrom(f.Initial.ToByteArray()));
        scene.Apply(Envelope.Parser.ParseFrom(delta.ToByteArray()));
        Check(scene.View.Equals(expanded.View) && scene.Pellets[0].Active && scene.Pellets[4].Active && scene.Bodies[16].Active,
            "Actual actor wire delta did not cover the real camera edge");
        f.Commit(delta);
        f.Control(1, Rect(100, 110, 140, 140)); f.Call("DrainControls");
        Check(f.Get("PendingControl") is null && ((ViewRect)f.Get("CameraView")!).Equals(expectedCamera) &&
            f.UInt("ExecutedControlSeq") == 2, "A reordered old control replaced the selected camera");
        f.Control(3, Rect(100, 110, 140, 140)); f.Call("DrainControls"); f.Set("LastControlActivity", OldStamp());
        f.Call("Step");
        Check(f.UInt("ExecutedControlSeq") == 2 && ((ViewRect)f.Get("CameraView")!).Equals(expectedCamera) &&
            f.Peer.History.Any(e => e.ControlResult?.ControlSeq == 3 && e.ControlResult.Result == "input_expired"),
            "Expired camera report changed executed input/view state");
        f.Call("BeginBaseline", f.Session); var rebound = f.Peer.History.Last(e => e.Baseline is not null);
        Check(rebound.Baseline.View.Equals(f.Capture().View) && ((ViewRect)f.Get("CameraView")!).Equals(expectedCamera),
            "Same-session baseline reset the last actually selected camera");
        f.Commit(rebound);
        f.Control(4, null); f.Call("DrainControls"); f.Call("Step");
        Check(f.Get("CameraView") is null && f.Capture().View.Equals(SceneReplication.Capture(f.Simulation, f.Actor.Spec, 0, null).View),
            "A selected camera omission failed to return to legacy coverage");
        // Session construction is the real new-admission path: viewport state
        // is not durable and cannot leak from a disconnected generation.
        var sessionType = f.Session.GetType();
        object fresh = Activator.CreateInstance(sessionType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [new BarrierPeer(), new AdmissionClaims(f.Actor.Spec.RoomId, 1, "camera-owner", 0, "player", long.MaxValue, "replacement"), 2u, 0], null)!;
        Check(f.Field(fresh, "CameraView") is null, "A new session inherited a previous camera view");
        ((IDisposable)f.Field(fresh, "Peer")!).Dispose();
    }
    private static async Task InvalidIngress()
    {
        var bad = new[] { Rect(1, 1, 1, 2), Rect(2, 1, 1, 2), Rect(0, 0, 250, 251), Rect(-1, 0, 1, 1),
            new ViewRect { MaxX = int.MaxValue, MaxY = int.MaxValue }, Rect(0, 0, 250, 250) };
        bad[^1].MergeFrom(new byte[] { 0xa0, 0x06, 1 });
        foreach (var view in bad)
        {
            await using var f = await ActorFixture.Create(false); f.Commit(f.Initial);
            f.Control(1, Rect(80, 104, 170, 146));
            f.Control(99, view);
            Check(f.Peer.CloseReason == "invalid_control", "Invalid camera ingress was not rejected");
            // Inspect ingress before the stopped transport is discarded: bad
            // geometry must not overwrite the valid pending/control watermark.
            var inbox = f.Actor.GetType().GetField("controls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(f.Actor)!;
            var slots = inbox.GetType().GetField("slots", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(inbox)!;
            var slot = slots.GetType().GetProperty("Item")!.GetValue(slots, [f.Peer.Id])!;
            Check((uint)f.Field(slot, "HighestSequence")! == 1, "Malformed geometry advanced the inbox watermark");
            f.Call("DrainControls");
            var pending = (ReceivedControl)f.Get("PendingControl")!;
            Check(pending.Frame.ControlSeq == 1 && pending.Frame.CameraView.Equals(Rect(80, 104, 170, 146)) &&
                f.UInt("ExecutedControlSeq") == 0 && f.Get("CameraView") is null,
                "Malformed camera replaced a valid pending control or mutated executed/held metadata");
            Check(f.UInt("FeedStreamSeq") == 0 && !(bool)f.Get("FeedStreamHeld")!, "Malformed camera changed held action metadata");
        }
    }

    private static void LaneScope()
    {
        var type = typeof(RoomActor).Assembly.GetType("Ball.RoomServer.SeparatedInputInbox")!;
        foreach (bool player in new[] { true, false })
        {
            using var peer = new BarrierPeer(independent: !player);
            var inbox = Activator.CreateInstance(type)!;
            type.GetMethod("Register")!.Invoke(inbox, [peer, "CAMERA-SCOPE", 1u, 1u, player, 250f]);
            type.GetMethod("Baseline")!.Invoke(inbox, [peer.Id, 1u, 1u]);
            var e = new Envelope { ProtocolVersion = 1, RoomId = "CAMERA-SCOPE", RoomGeneration = 1,
                SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1,
                Control = new ControlFrame { ControlSeq = 1, CameraView = Rect(0, 0, 250, 250) } };
            type.GetMethod("Publish")!.Invoke(inbox, [peer.Id, e]);
            Check(peer.CloseReason == (player ? "input_mode_mismatch" : "spectator_input"),
                "Legacy/spectator gained the independent player camera lane");
        }
    }

    private static long OldStamp() => Stopwatch.GetTimestamp() - (long)(Stopwatch.Frequency * 3.25);
    private sealed class ActorFixture : IAsyncDisposable
    {
        private readonly ILoggerFactory logs;
        private readonly Task<bool> attachment;
        public readonly RoomActor Actor;
        public readonly BarrierPeer Peer;
        public readonly Envelope Initial;
        public object Session { get; }
        public MatchSimulation Simulation { get; }
        private ActorFixture(ILoggerFactory logs, RoomActor actor, BarrierPeer peer, Task<bool> attachment)
        {
            this.logs = logs; Actor = actor; Peer = peer; this.attachment = attachment;
            Initial = peer.History.Single(e => e.Baseline is not null);
            Session = ((IDictionary)Field(actor, "sessions")!)[peer.Id]!;
            Simulation = (MatchSimulation)Field(actor, "simulation")!; Simulation.SetHumanControlled(1, true);
        }
        public static async Task<ActorFixture> Create(bool spread)
        {
            var logs = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Error)); var peer = new BarrierPeer();
            string id = "CAMERA-" + Guid.NewGuid().ToString("N");
            var actor = new RoomActor(Spec(id), logs.CreateLogger("camera-aoi"), checkpoint: CameraViewAoiChecks.Simulation(spread).CaptureCheckpoint(),
                admission: new RoomAdmissionCheckpoint());
            var claims = new AdmissionClaims(id, 1, "camera-owner", 0, "player", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, Guid.NewGuid().ToString("N"));
            var attaching = actor.AttachAsync(peer, claims, CancellationToken.None);
            try
            {
                var arrived = await Task.WhenAny(peer.Barrier.Task, attaching).WaitAsync(TimeSpan.FromSeconds(5));
                if (arrived == attaching && !await attaching) throw new InvalidOperationException("Camera fixture admission rejected");
                await peer.Barrier.Task.WaitAsync(TimeSpan.FromSeconds(5)); return new ActorFixture(logs, actor, peer, attaching);
            }
            catch { peer.Release.Set(); await actor.DisposeAsync(); peer.Dispose(); logs.Dispose(); throw; }
        }
        public Envelope Wrap() => new() { ProtocolVersion = 1, RoomId = Initial.RoomId, RoomGeneration = Initial.RoomGeneration,
            SessionGeneration = Initial.SessionGeneration, SubscriptionGeneration = Initial.SubscriptionGeneration, BaselineId = UInt("BaselineId") };
        public void Control(uint seq, ViewRect? camera)
        {
            var e = Wrap(); e.Control = new ControlFrame { ControlSeq = seq, CameraView = camera };
            Check(Actor.Receive(Peer.Id, e), "Real camera control was not admitted");
        }
        public void Commit(Envelope e)
        {
            var commit = Wrap(); commit.Committed = new StateCommitted { StateId = e.Baseline?.StateId ?? e.Delta.StateId,
                StateSha256 = e.Baseline?.StateSha256 ?? e.Delta.StateSha256 };
            Call("Handle", Session, commit, Stopwatch.GetTimestamp());
            Check((bool)Get("HasCommittedBaseline")!, "Real camera baseline commit failed");
        }
        public ViewSnapshot Capture() => (ViewSnapshot)Call("CaptureView", Session, null)!;
        public object? Field(object value, string name) => value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(value);
        public object? Get(string name) => Field(Session, name);
        public uint UInt(string name) => (uint)Get(name)!;
        public void Set(string name, object value) => Session.GetType().GetField(name)!.SetValue(Session, value);
        public object? Call(string name, params object?[] args)
        {
            try { return typeof(RoomActor).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Actor, args); }
            catch (TargetInvocationException e) when (e.InnerException is not null) { ExceptionDispatchInfo.Capture(e.InnerException).Throw(); throw; }
        }
        public async ValueTask DisposeAsync()
        {
            var stopping = Actor.DisposeAsync().AsTask(); Peer.Release.Set();
            try { await stopping.WaitAsync(TimeSpan.FromSeconds(5)); await attachment.WaitAsync(TimeSpan.FromSeconds(5)); }
            finally { Peer.Dispose(); logs.Dispose(); }
        }
    }
    private sealed class BarrierPeer(bool independent = true) : IRoomPeer, IDisposable
    {
        private int blocked;
        public readonly ConcurrentQueue<Envelope> History = new();
        public readonly TaskCompletionSource Barrier = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim Release = new();
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool SupportsLatestState => false;
        public bool SupportsCompactDeltas => true;
        public bool SupportsIndependentControls => independent;
        public bool Send(byte[] bytes)
        {
            var e = Envelope.Parser.ParseFrom(bytes); History.Enqueue(e);
            if (e.Baseline is not null && Interlocked.CompareExchange(ref blocked, 1, 0) == 0)
            { Barrier.TrySetResult(); Check(Release.Wait(TimeSpan.FromSeconds(30)), "Camera actor barrier timed out"); }
            return true;
        }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
        public void Dispose() { Release.Set(); Release.Dispose(); Lifetime.Dispose(); }
    }
}
