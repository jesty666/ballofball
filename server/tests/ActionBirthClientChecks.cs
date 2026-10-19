using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

// Synthetic journals isolate the real client validation transaction; physics
// bytes/entities come from actual Domain captures. Server birth production is
// separately covered by ActionBirthWireChecks, rather than inferred here.
public static class ActionBirthClientChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    public static async Task Run()
    {
        CumulativeAndAtomic();
        await StreamAllocation();
        await FirstOldFalseDoesNotRekey();
        await UnsubmittedAtomic(false);
        await UnsubmittedAtomic(true);
        Console.WriteLine("ACTION_BIRTH_CLIENT_CHECKS PASS cumulative_skipped_snapshots floor_overlap immutable_copy malformed_atomic same_tick_dead_birth real_ws_queued_streams rapid_release_rehold old_false_no_rekey udp_old_control_drop unsubmitted_atomic");
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static ActionBirthState Empty(uint spawn) => new() { SpawnVersion = spawn, ReceiptFloor = 1 };
    private static ActionBirthReceipt Split(uint sequence, uint action, uint tick, uint spawn) => new()
    { ReceiptSeq = sequence, Kind = ActionBirthKind.Split, SplitActionSeq = action, AppliedTick = tick,
        ActionClockMillis = (tick - 1ul) * 40, SpawnVersion = spawn, Disposition = ActionDisposition.NoBirth };
    private static ActionBirthReceipt Feed(uint sequence, uint stream, uint ordinal, uint tick, uint spawn, int parentLife, bool born) 
    {
        var result = new ActionBirthReceipt { ReceiptSeq = sequence, Kind = ActionBirthKind.Feed, FeedStreamSeq = stream,
            EmissionOrdinal = ordinal, AppliedTick = tick, ActionClockMillis = (tick - 1ul) * 40,
            SpawnVersion = spawn, Disposition = born ? ActionDisposition.Executed : ActionDisposition.NoBirth };
        if (born) result.Births.Add(new ActionBirthMapping { ParentSlot = 0, ParentLifeGeneration = (uint)parentLife,
            ChildEntityId = (2ul << 32) | 1, ChildLifeGeneration = 771, PostStepAlive = false });
        return result;
    }
    private sealed class JournalFixture
    {
        public readonly MatchSimulation Source;
        public readonly RoomSpec Spec;
        public uint Spawn => (uint)Source.SpawnVersions[0];
        public JournalFixture(string room = "BIRTH-CLIENT")
        {
            Source = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 4417, duration: 120,
                players: 1, foodCount: 0, playerStartMass: 1000, uniformStartMass: true));
            Source.SetHumanControlled(0, true);
            var cp = Source.CaptureCheckpoint(); cp.Tick = 100; Array.Clear(cp.VirusActive);
            cp.Bodies[0].Position = cp.Bodies[0].Previous = new V2(125, 125);
            cp.Bodies[0].Velocity = cp.Bodies[0].LastVelocity = default;
            Source.RestoreCheckpoint(cp);
            Spec = new RoomSpec(room, room, 1, "free", 1, 0, 1000, [new MemberSpec("birth-client", 0, "Owner")], true, 4417);
        }
        public void Step() { Array.Clear(Source.VirusActive); Source.Step([new PlayerCommand()]); }
        public ViewSnapshot View(ActionBirthState journal) => SceneReplication.Capture(Source, Spec, 0, null,
            new OwnedPredictionState { Physics = ByteString.CopyFrom(Source.CaptureOwnedState(0).Encode()), ActionBirths = journal });
        public Envelope Baseline(ViewSnapshot view, uint state = 1)
        {
            var result = Wrap(view.Tick); result.Baseline = SceneReplication.Baseline(view, Source, 0, state);
            result.Baseline.IndependentControls = true; return result;
        }
        public Envelope Delta(ViewSnapshot before, ViewSnapshot after, uint baseState, uint state)
        { var result = Wrap(after.Tick); result.Delta = SceneReplication.Delta(before, after, Source, baseState, state, compact: true); return result; }
        private Envelope Wrap(uint tick) => new() { ProtocolVersion = 1, RoomId = Spec.RoomId, RoomGeneration = 1,
            SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1, ServerTick = tick };
    }
    private static void Rehash(Envelope message, ViewSnapshot current)
    {
        var owned = message.Baseline?.OwnedPrediction ?? message.Delta.OwnedPrediction;
        var canonical = new CanonicalState { ServerTick = message.ServerTick, ObservedSlot = current.ObservedSlot,
            View = current.View, OwnedPrediction = owned };
        canonical.Entities.Add(current.OrderedEntities); canonical.Players.Add(current.Players);
        var hash = ByteString.CopyFrom(SHA256.HashData(canonical.ToByteArray()));
        if (message.Baseline is not null) message.Baseline.StateSha256 = hash; else message.Delta.StateSha256 = hash;
    }
    private static byte[] State(ReplicatedScene scene, Envelope identity)
    {
        using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
        w.Write(scene.CreateAcknowledgment(identity).ToByteArray()); w.Write(scene.ServerTick); w.Write(scene.StateId);
        w.Write(scene.OwnedState.Encode()); w.Write(scene.ActionBirths.ToByteArray());
        w.Write(scene.ProcessedOwnedControlSequence); w.Write(scene.ProcessedOwnedSplitSequence);
        foreach (var b in scene.Bodies) { w.Write(b.Active); w.Write(b.Owner); w.Write(b.Generation); w.Write(b.Mass);
            w.Write(b.Position.X); w.Write(b.Position.Y); w.Write(b.Previous.X); w.Write(b.Previous.Y); w.Write(b.Velocity.X); w.Write(b.Velocity.Y); }
        foreach (var p in scene.Pellets) { w.Write(p.Active); w.Write(p.LifeGeneration); w.Write(p.Mass); w.Write(p.Position.X); w.Write(p.Position.Y); }
        foreach (var value in scene.PlayerMass) w.Write(value);
        foreach (var value in scene.SpawnVersions) w.Write(value);
        return stream.ToArray();
    }
    private static void CumulativeAndAtomic()
    {
        var f = new JournalFixture(); var initial = f.View(Empty(f.Spawn)); var baseline = f.Baseline(initial);
        var scene = new ReplicatedScene { AllowLatestState = true }; scene.Apply(baseline);
        Check(scene.ActionBirthReceiptCount == 0 && !scene.TryGetActionBirthReceipt(0, out _), "Empty journal summary was not empty");
        var journal = new ActionBirthState { SpawnVersion = f.Spawn, FeedStreamSeq = 1, FeedHeld = true,
            NextEmissionOrdinal = 2, ReceiptFloor = 1, ReceiptTip = 2 };
        journal.Receipts.Add(Split(1, 1, 101, f.Spawn));
        journal.Receipts.Add(Feed(2, 1, 1, 101, f.Spawn, f.Source.Bodies[0].Generation, true));
        f.Step(); var next = f.View(journal); var delta = f.Delta(initial, next, 1, 3);
        Check(!next.Entities.ContainsKey(journal.Receipts[1].Births[0].ChildEntityId), "Dead birth fixture unexpectedly has a live child");
        scene.Apply(delta);
        Check(scene.ActionBirthReceiptCount == 2 && scene.TryGetActionBirthReceipt(0, out var splitSummary) &&
            splitSummary.ReceiptSeq == 1 && splitSummary.Kind == ActionBirthKind.Split &&
            splitSummary.Disposition == ActionDisposition.NoBirth && splitSummary.BirthCount == 0,
            "Split receipt summary differs from validated journal");
        Check(scene.TryGetActionBirthReceipt(1, out var feedSummary) && feedSummary.ReceiptSeq == 2 &&
            feedSummary.Kind == ActionBirthKind.Feed && feedSummary.Disposition == ActionDisposition.Executed &&
            feedSummary.BirthCount == 1 && !scene.TryGetActionBirthReceipt(-1, out _) &&
            !scene.TryGetActionBirthReceipt(2, out _) && !scene.TryGetActionBirthReceipt(int.MaxValue, out _),
            "Feed summary or index bounds differ from validated journal");
        for (int i = 0; i < 1024; i++) scene.TryGetActionBirthReceipt(i & 1, out _);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread(); uint receiptSum = 0;
        for (int i = 0; i < 100000; i++)
        {
            Check(scene.TryGetActionBirthReceipt(i & 1, out var summary), "Summary receipt disappeared");
            receiptSum += summary.ReceiptSeq;
        }
        long summaryBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Check(receiptSum == 150000 && summaryBytes == 0, "Receipt summary allocated or changed values");
        Console.WriteLine($"ACTION_BIRTH_RECEIPT_SUMMARY reads=100000 bytes={summaryBytes} immutable_values=true");
        Check(scene.StateId == 3 && scene.SkippedStates == 1 && scene.ActionBirths.Receipts.Count == 2 &&
            !scene.ActionBirths.Receipts[1].Births[0].PostStepAlive, "Cumulative receipts did not survive a skipped snapshot / dead birth");
        var exposed = scene.ActionBirths; exposed.Receipts[0].SplitActionSeq = 999;
        delta.Delta.OwnedPrediction.ActionBirths.Receipts[0].SplitActionSeq = 998;
        Check(scene.ActionBirths.Receipts[0].SplitActionSeq == 1, "Journal aliases public getter or incoming protobuf");
        journal.Receipts.Add(Feed(3, 1, 2, 102, f.Spawn, f.Source.Bodies[0].Generation, false));
        journal.ReceiptTip = 3; journal.NextEmissionOrdinal = 3; journal.FeedHeld = false;
        f.Step(); var third = f.View(journal); var thirdMessage = f.Delta(next, third, 3, 4); scene.Apply(thirdMessage);
        var before = State(scene, thirdMessage); int rejected = 0;
        void Reject(string name, Action<ActionBirthState> mutation)
        {
            var malformed = journal.Clone(); mutation(malformed);
            var candidate = f.Delta(third, third, 4, 5); candidate.Delta.OwnedPrediction.ActionBirths = malformed; Rehash(candidate, third);
            bool refused = false;
            try { scene.Apply(Envelope.Parser.ParseFrom(candidate.ToByteArray())); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused, name + " was accepted with a correct outer hash");
            Check(before.SequenceEqual(State(scene, thirdMessage)), name + " partially changed committed scene/hash/journal"); rejected++;
        }
        Reject("reordered receipts", s => { var first = s.Receipts[0]; s.Receipts[0] = s.Receipts[1]; s.Receipts[1] = first; });
        Reject("overlap tampering", s => s.Receipts[0].SplitActionSeq = 77);
        Reject("invalid enum", s => s.Receipts[0].Kind = (ActionBirthKind)99);
        Reject("future tick", s => s.Receipts[0].AppliedTick = 103);
        Reject("wrong action clock", s => s.Receipts[0].ActionClockMillis++);
        Reject("closed same stream reopened", s => s.FeedHeld = true);
        Reject("terminal feed receipt", s => { s.Receipts[2].Disposition = ActionDisposition.Expired;
            s.Receipts[2].AppliedTick = 0; s.Receipts[2].ActionClockMillis = 0; });
        Reject("parent outside owner", s => s.Receipts[1].Births[0].ParentSlot = 16);
        Reject("zero child life", s => s.Receipts[1].Births[0].ChildLifeGeneration = 0);
        Reject("feed child outside capacity", s => s.Receipts[1].Births[0].ChildEntityId =
            (2ul << 32) | (uint)(MatchSimulation.MaxNetworkDynamicFeedSlots + 1));
        Reject("duplicate child/parent", s => s.Receipts[1].Births.Add(s.Receipts[1].Births[0].Clone()));
        Reject("wrong spawn", s => s.SpawnVersion++);
        Reject("feed ordinal not advanced", s => s.NextEmissionOrdinal = 2);
        Reject("receipt gap", s => { s.ReceiptFloor = 5; s.ReceiptTip = 4; s.Receipts.Clear(); });
        Reject("unknown journal field", s => s.MergeFrom(new byte[] { 0xa0, 0x06, 0x01 }));
        Reject("unknown receipt field", s => s.Receipts[0].MergeFrom(new byte[] { 0xa0, 0x06, 0x01 }));
        Reject("unknown birth field", s => s.Receipts[1].Births[0].MergeFrom(new byte[] { 0xa0, 0x06, 0x01 }));
        Reject("too many receipts", s => { for (uint i = 4; i <= 65; i++) s.Receipts.Add(Split(i, i, 102, f.Spawn)); s.ReceiptTip = 65; });
        Reject("too many children", s => { for (uint i = 2; i <= 17; i++) s.Receipts[1].Births.Add(new ActionBirthMapping {
            ParentSlot = 0, ParentLifeGeneration = 1, ChildEntityId = (2ul << 32) | i, ChildLifeGeneration = i }); });
        Reject("byte limit", s => { using var ms = new MemoryStream(); using (var output = new CodedOutputStream(ms, true)) {
            output.WriteTag(100, WireFormat.WireType.LengthDelimited); output.WriteBytes(ByteString.CopyFrom(new byte[65536])); }
            s.MergeFrom(ms.ToArray()); });
        // Floor may retire already-verified receipts, while overlapping records
        // must remain byte-identical. A later snapshot cannot resurrect them.
        var trimmed = journal.Clone(); trimmed.Receipts.RemoveAt(0); trimmed.ReceiptFloor = 2;
        var fourth = f.View(trimmed); var fourthMessage = f.Delta(third, fourth, 4, 5); scene.Apply(fourthMessage);
        Check(scene.ActionBirths.ReceiptFloor == 2 && scene.ActionBirths.ReceiptTip == 3, "Valid overlapping retired window rejected");
        var oldDelta = f.Delta(initial, next, 1, 3); var stable = State(scene, fourthMessage); scene.Apply(oldDelta);
        Check(stable.SequenceEqual(State(scene, fourthMessage)), "Late old latest-state packet rolled back journal");
        var rollback = f.Delta(fourth, third, 5, 6); bool floorRejected = false;
        try { scene.Apply(rollback); } catch (InvalidOperationException) { floorRejected = true; }
        Check(floorRejected && stable.SequenceEqual(State(scene, fourthMessage)), "Retired receipt floor moved backward in a newer scene");
        Console.WriteLine($"ACTION_BIRTH_CLIENT_ATOMIC malformed={rejected} correct_outer_hash=true floor_overlap=true post_step_dead_without_entity=true");
    }
    private static async Task StreamAllocation()
    {
        await using var f = await SocketFixture.Create();
        var submitted = new List<ControlFrame>(); f.Client.ControlSubmitted += frame => submitted.Add(frame.Clone());
        f.Client.Submit(new PlayerCommand { Feed = true });
        Check(f.Client.LastSubmittedFeedStreamSequence == 0, "Stream allocated before a negotiated baseline could queue control");
        f.Client.Submit(new PlayerCommand());
        bool precommitCallback = false;
        f.Client.SceneCommitted += (_, _) => {
            if (precommitCallback) return; precommitCallback = true;
            f.Client.Submit(new PlayerCommand { Feed = true });
            Check(f.Client.LastSubmittedFeedStreamSequence == 0, "Stream allocated before the first commit was actually written");
            f.Client.Submit(new PlayerCommand());
        };
        await f.StartScene();
        Check(precommitCallback, "Fixture did not exercise the initial SceneCommitted callback");
        await f.Until(() => f.Controls.Any(c => !c.FeedHeld && c.FeedStreamSeq == 0), "initial queued release");
        var sendLock = (SemaphoreSlim)typeof(RoomConnection).GetField("sendLock", Private)!.GetValue(f.Client)!;
        await sendLock.WaitAsync();
        try
        {
            int start = submitted.Count;
            f.Client.Submit(new PlayerCommand { Direction = new V2(1, 0), Feed = true });
            f.Client.Submit(new PlayerCommand { Direction = new V2(0, 1), Feed = true });
            f.Client.Submit(new PlayerCommand { Direction = new V2(0, 1), Feed = false });
            f.Client.Submit(new PlayerCommand { Direction = new V2(-1, 0), Feed = true });
            var batch = submitted.Skip(start).ToArray();
            Check(batch.Length == 4 && batch.Select(c => c.FeedStreamSeq).SequenceEqual(new uint[] { 1, 1, 1, 2 }) &&
                batch.Select(c => c.FeedHeld).SequenceEqual(new[] { true, true, false, true }) &&
                f.Client.LastSubmittedFeedStreamSequence == 2, "Queued off/on, held refresh or release/rehold stream identity is wrong");
        }
        finally { sendLock.Release(); }
        await f.Until(() => f.Controls.Any(c => c.FeedHeld && c.FeedStreamSeq == 2 && c.DirectionX < 0), "real coalesced stream2 wire control");
        Check(f.Controls.All(c => c.FeedStreamSeq <= 2), "Writer invented a stream after queue allocation");
        var sender = new DatagramLatestChannel(701); var receiver = new DatagramLatestChannel(701);
        byte[] old = sender.Send(new ControlFrame { ControlSeq = 10, FeedHeld = true, FeedStreamSeq = 1 }.ToByteArray());
        byte[] latest = sender.Send(new ControlFrame { ControlSeq = 13, FeedHeld = true, FeedStreamSeq = 2 }.ToByteArray());
        var delivered = new List<byte[]>(); receiver.Receive(Decode(latest), delivered);
        Check(delivered.Count == 1 && ControlFrame.Parser.ParseFrom(delivered[0]).FeedStreamSeq == 2, "Latest feed stream did not decode");
        receiver.Receive(Decode(old), delivered); Check(delivered.Count == 0, "Old UDP control packet re-exposed a closed feed stream");
        Console.WriteLine("ACTION_BIRTH_CLIENT_STREAM real_ws=true before_baseline=0 queued_streams=1,1,1,2 real_final_stream=2 udp_old_drop=true");
    }
    private static DatagramPacket Decode(byte[] bytes) { Check(DatagramProtocol.TryDecode(bytes, out var packet), "Fixture CRC failed"); return packet; }
    private static async Task FirstOldFalseDoesNotRekey()
    {
        await using var f = await SocketFixture.Create(); await f.StartScene();
        f.Client.Submit(new PlayerCommand { Direction = new V2(1, 0), Feed = true });
        await f.Until(() => f.Controls.Any(c => c.FeedHeld && c.FeedStreamSeq == 1), "first held stream wire sample");
        uint firstControl = f.Client.LastSubmittedControlSequence;
        Check(firstControl > 0 && f.Client.LastSubmittedFeedStreamSequence == 1, "First held stream was not actually queued");
        // Server has advanced before selecting this delayed latest control:
        // its verified journal is still the initial false/stream0/ACK0 state.
        f.Model.Step(); var delayedView = f.Model.View(Empty(f.Model.Spawn));
        await f.Send(f.Model.Delta(f.InitialView!, delayedView, 1, 2));
        await f.Until(() => f.Client.Scene.StateId == 2, "older false journal before first control execution");
        for (int i = 0; i < 5; i++) { f.Client.Pump(); await Task.Delay(2); }
        Check(f.Client.Scene.ProcessedOwnedControlSequence < firstControl && !f.Client.Scene.ActionBirths.FeedHeld &&
            f.Client.LastSubmittedFeedStreamSequence == 1 && f.Controls.All(c => c.FeedStreamSeq <= 1),
            "An older false journal rekeyed a still-unexecuted local first hold");
        Console.WriteLine("ACTION_BIRTH_CLIENT_OLD_FALSE executed_ack=0 first_stream=1 rekey=false real_ws=true");
    }
    private static async Task UnsubmittedAtomic(bool split)
    {
        await using var f = await SocketFixture.Create(); await f.StartScene();
        var before = State(f.Client.Scene, f.Initial!); var state = Empty(f.Model.Spawn);
        if (split) { state.ReceiptTip = 1; state.Receipts.Add(Split(1, 1, 101, f.Model.Spawn)); }
        else { state.FeedStreamSeq = 1; state.NextEmissionOrdinal = 1; }
        f.Model.Step(); var next = f.Model.View(state); var candidate = f.Model.Delta(f.InitialView!, next, 1, 2);
        await f.Send(candidate); await f.Until(() => f.Client.Failure is not null, "unsubmitted identity rejection", allowFailure: true);
        Check(f.Client.Failure!.Contains("unsubmitted") && before.SequenceEqual(State(f.Client.Scene, f.Initial!)),
            "RoomConnection committed an unsubmitted " + (split ? "split receipt" : "feed stream"));
    }
    private sealed class SocketFixture : IAsyncDisposable
    {
        private readonly WebApplication app;
        private readonly CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        private readonly TaskCompletionSource<WebSocket> accepted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<Envelope> received = new();
        public readonly RoomConnection Client = new() { ActionBirths = true, OwnedPrediction = true, IndependentControls = true };
        public readonly JournalFixture Model = new("BIRTH-CLIENT-WS");
        public Envelope? Initial; public ViewSnapshot? InitialView;
        private WebSocket? socket;
        private Exception? receiveError;
        public IEnumerable<ControlFrame> Controls => received.Where(e => e.Control is not null).Select(e => e.Control);
        private SocketFixture(WebApplication app) { this.app = app; }
        public static async Task<SocketFixture> Create()
        {
            var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var app = builder.Build(); app.UseWebSockets(); var f = new SocketFixture(app);
            app.Run(async context => {
                using var ws = await context.WebSockets.AcceptWebSocketAsync(); f.accepted.TrySetResult(ws);
                try
                {
                    var buffer = new byte[8192]; using var stream = new MemoryStream();
                    while (!f.stop.IsCancellationRequested)
                    {
                        stream.SetLength(0); WebSocketReceiveResult result;
                        do { result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), f.stop.Token);
                            if (result.MessageType == WebSocketMessageType.Close) return;
                            stream.Write(buffer, 0, result.Count); } while (!result.EndOfMessage);
                        f.received.Enqueue(Envelope.Parser.ParseFrom(stream.ToArray()));
                    }
                }
                catch (Exception error) when (error is OperationCanceledException or WebSocketException or ObjectDisposedException) { }
                catch (Exception error) { f.receiveError = error; }
            });
            await app.StartAsync(f.stop.Token);
            string endpoint = new UriBuilder(app.Urls.Single()) { Scheme = "ws", Path = "/birth" }.Uri.AbsoluteUri;
            await f.Client.ConnectAsync(endpoint, "isolated-birth-client-fixture", f.Model.Spec.RoomId, 1, f.stop.Token);
            f.socket = await f.accepted.Task.WaitAsync(f.stop.Token);
            await f.Until(() => f.received.Any(e => e.Hello is not null), "real websocket hello");
            Check(f.received.Single(e => e.Hello is not null).Hello.ActionBirths, "Action birth capability absent from real hello");
            return f;
        }
        public async Task StartScene()
        {
            InitialView = Model.View(Empty(Model.Spawn)); Initial = Model.Baseline(InitialView); await Send(Initial);
            await Until(() => Client.Scene.Ready && received.Any(e => e.Committed is not null), "initial scene commit");
            Check(Client.ActionBirthsEnabled && Client.OwnedPredictionEnabled && Client.IndependentControlsEnabled, "Birth capability negotiation failed");
        }
        public Task Send(Envelope message) => socket!.SendAsync(new ArraySegment<byte>(message.ToByteArray()), WebSocketMessageType.Binary, true, stop.Token);
        public async Task Until(Func<bool> condition, string label, bool allowFailure = false)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                Client.Pump();
                if (!allowFailure) Check(Client.Failure is null, label + ": " + Client.Failure);
                if (receiveError is not null) throw receiveError;
                if (watch.Elapsed > TimeSpan.FromSeconds(4)) throw new TimeoutException(label);
                await Task.Delay(2, stop.Token);
            }
        }
        public async ValueTask DisposeAsync()
        { Client.Dispose(); stop.Cancel(); socket?.Abort(); await app.StopAsync(); await app.DisposeAsync(); stop.Dispose(); }
    }
}
