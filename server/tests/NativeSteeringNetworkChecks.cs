using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

public static class NativeSteeringNetworkChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static async Task Run()
    {
        foreach (bool udp in new[] { true, false })
        {
            await CheckMovementAndCapturedActions(udp);
            foreach (bool packing in new[] { false, true }) await CheckPausedTakeover(udp, packing);
            await CheckInvalidIngress(udp);
            await using var legacy = await Fixture.Create(udp, paused: true);
            using var client = await legacy.Connect(native: true, independent: false);
            Check(!client.NativeSteeringEnabled && !client.OwnedPredictionEnabled,
                "Non-independent connection negotiated the native control lane");
        }
        Console.WriteLine("NATIVE_STEERING_NETWORK_CHECKS PASS real_udp_ws native_negotiation exact_split_feed_float_bits " +
            "selected_frame_replay mixed_unnegotiated_invalid_atomic paused_native_takeover frozen_old_session_owned " +
            "rebaseline_after_raw_clear native_codec4_recovery packing_on_off legacy_nonindependent " +
            "real_control_lease_expiry fresh_native_prediction_recovery");
    }

    private static PlayerCommand Native(int way, int power) => new()
    {
        HasNativeSteering = true, NativeWay = way, NativePower = power,
        Direction = NativeSteeringRules.DecodeDirection(way, power)
    };

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException("Native steering network: " + message); }

    private static bool Same(V2 left, V2 right) => BitConverter.SingleToInt32Bits(left.X) == BitConverter.SingleToInt32Bits(right.X) &&
        BitConverter.SingleToInt32Bits(left.Y) == BitConverter.SingleToInt32Bits(right.Y);

    private static async Task CheckMovementAndCapturedActions(bool udp)
    {
        await using var f = await Fixture.Create(udp, audited: true);
        using var client = await f.Connect(native: true);
        Check(client.NativeSteeringEnabled && client.Scene.NativeSteeringEnabled && client.OwnedPredictionEnabled &&
            client.FeedClicksEnabled, "New peer did not negotiate native movement/actions over " + f.Transport);
        var results = new List<InputResult>(); client.InputProcessed += r => results.Add(r.Clone());
        client.Submit(Native(0, 100));
        await f.Until(client, () => client.Scene.ProcessedOwnedControlSequence > 0 &&
            client.Scene.OwnedState.NativePowerRaw == NativeSteeringRules.GetPowerRaw(100) &&
            client.Scene.Bodies.Any(b => b.Active && b.Owner == 0 && b.Velocity.LengthSquared >= 1), "native move");

        var split = new V2(.12345678f, BitConverter.Int32BitsToSingle(unchecked((int)0x80000000)));
        var feed = new V2(.31415927f, -.27182818f);
        client.SubmitAction(new PlayerCommand { Split = true, HasSplitDirection = true, SplitDirection = split,
            FeedClick = true, FeedClickDirection = feed, FeedClickMilliseconds = 100 });
        client.Submit(Native(180, 100));
        await f.Until(client, () => results.Count >= 2 && client.Scene.ProcessedOwnedControlSequence >= 2, "captured split and feed");
        Check(results.Take(2).All(r => r.Result == "processed") && results[0].SplitActionSeq != 0 &&
            results[1].SplitActionSeq == 0 && results[1].FeedClickBorn, "Actual reliable FIFO changed split/click semantics");
        var splitFrame = f.FrameAt(results[0].AppliedTick);
        var splitCommand = splitFrame.Command(0);
        Check(splitCommand.Split && splitCommand.HasSplitDirection && Same(splitCommand.SplitDirection, split),
            "Actual selected split lost its captured single bits or negative zero");
        var feedFrame = f.FrameAt(results[1].AppliedTick);
        var feedCommand = feedFrame.Command(0);
        Check(feedCommand.FeedClick && Same(feedCommand.FeedClickDirection, feed),
            "Actual selected click lost its captured single bits");
        Check(splitCommand.HasNativeSteering && feedCommand.HasNativeSteering &&
            splitCommand.NativePower == 100 && feedCommand.NativePower == 100,
            "An action overwrote the held independent movement scalar");
        Check(client.Scene.OwnedState.FragmentCount > 1, "Actual split did not create fragments");

        var zero = new V2(BitConverter.Int32BitsToSingle(unchecked((int)0x80000000)), 0);
        client.SubmitAction(new PlayerCommand { Split = true, HasSplitDirection = true, SplitDirection = zero });
        await f.Until(client, () => results.Count >= 3, "explicit zero captured split");
        var zeroCommand = f.FrameAt(results[2].AppliedTick).Command(0);
        Check(zeroCommand.HasSplitDirection && Same(zeroCommand.SplitDirection, zero),
            "Explicit zero action capture became an absent capture");
        Check(!f.Audit!.Snapshot.Failed, "Actual selected native/action frames failed replay: " + f.Audit.Snapshot.Failure);

        client.Submit(Native(360, 100));
        uint seq = client.LastSubmittedControlSequence;
        await f.Until(client, () => client.Scene.ProcessedOwnedControlSequence >= seq &&
            client.Scene.OwnedState.NativePowerRaw == 1048500 && Same(client.Scene.OwnedState.Direction, new V2()),
            "zero-vector positive-power SET");
        Check(BitConverter.ToInt32(client.Scene.OwnedState.Encode(), 4) == 4, "Native owner did not use codec 4");
        client.Submit(new PlayerCommand()); seq = client.LastSubmittedControlSequence;
        await f.Until(client, () => client.Scene.ProcessedOwnedControlSequence >= seq &&
            client.Scene.OwnedState.NativePowerRaw == -1, "STOP clears scalar");

        var lease = Stopwatch.StartNew();
        client.Submit(Native(0, 100)); seq = client.LastSubmittedControlSequence;
        await f.Until(client, () => client.Scene.ProcessedOwnedControlSequence == seq &&
            client.Scene.OwnedState.NativePowerRaw == 1048500, "install native state before idle lease");
        await f.Until(client, () =>
        {
            if (client.Scene.OwnedState.NativePowerRaw >= 0) return false;
            Check(lease.Elapsed >= TimeSpan.FromSeconds(3), "Native control lease cleared before three seconds");
            Check(Same(client.Scene.OwnedState.Direction, new V2()) && f.Simulation.GetNativePowerRaw(0) == -1,
                "Expired native lease did not clear both authority steering fields");
            return true;
        }, "three-second native control lease expires while pumping");
        Check(client.LastSubmittedControlSequence == seq && client.Scene.ProcessedOwnedControlSequence == seq &&
            client.IsConnected && client.OwnedPredictionEnabled, "Idle Pump refreshed controls or lost Owned negotiation");

        var prediction = new NetworkOwnedPrediction();
        prediction.Capture(client.Scene, 100, .08);
        byte[] stopped = client.Scene.OwnedState.Encode();
        void CaptureFreshControl(ControlFrame control) => prediction.Submit(control, 100.001);
        client.ControlSubmitted += CaptureFreshControl;
        client.Submit(Native(360, 100));
        client.ControlSubmitted -= CaptureFreshControl;
        uint fresh = client.LastSubmittedControlSequence;
        prediction.Advance(100.04);
        var kernel = (OwnedPredictionSimulation)typeof(NetworkOwnedPrediction).GetField("simulation", Private)!.GetValue(prediction)!;
        Check(fresh > seq && prediction.Active && prediction.TryBodySample(0, out _) &&
            kernel.Capture().NativePowerRaw == 1048500 && stopped.SequenceEqual(client.Scene.OwnedState.Encode()),
            "Fresh native control after lease expiry did not predict without changing authority");
        await f.Until(client, () => client.Scene.ProcessedOwnedControlSequence == fresh &&
            client.Scene.OwnedState.NativePowerRaw == 1048500 && Same(client.Scene.OwnedState.Direction, new V2()),
            "fresh native control restores scalar after lease expiry");
        prediction.Capture(client.Scene, 100.04, .08); prediction.Advance(100.08);
        Check(prediction.Active && prediction.PendingControlCount == 0 && kernel.Capture().NativePowerRaw == 1048500 &&
            BitConverter.ToInt32(client.Scene.OwnedState.Encode(), 4) == 4,
            "Fresh native authority reconciliation lost scalar or processed watermark");
        Check(!f.Audit.Snapshot.Failed, "Lease expiry/recovery failed selected-frame replay: " + f.Audit.Snapshot.Failure);
        Console.WriteLine($"NATIVE_STEERING_LEASE PASS transport={f.Transport} elapsed_ms={lease.Elapsed.TotalMilliseconds:F0} " +
            $"expired_control={seq} restored_control={fresh} pending_prediction_cleared");
    }

    private static async Task CheckPausedTakeover(bool udp, bool packing)
    {
        await using var f = await Fixture.Create(udp, paused: true, nativeInitial: true);
        using var native = await f.Connect(native: true, packing: packing);
        int initialTick = f.Actor.CurrentTick;
        var exact = f.Simulation.CaptureOwnedState(0).Encode();
        Check(native.Scene.OwnedState.Encode().SequenceEqual(exact) && BitConverter.ToInt32(exact, 4) == 4 &&
            native.PackedOwnedPhysicsEnabled == packing, "Paused new peer lost exact native owner baseline");
        uint firstSession = native.Scene.SessionGeneration;

        using var old = await f.Connect(native: false, packing: packing);
        Check(old.Scene.SessionGeneration > firstSession && f.Actor.CurrentTick == initialTick &&
            f.Simulation.GetNativePowerRaw(0) == 1048500,
            "Takeover fixture cleared native state or advanced before the old peer's first baseline");
        Check(!old.NativeSteeringEnabled && old.Scene.OwnedState is null && !old.OwnedPredictionEnabled &&
            !old.ActionBirthsEnabled && !old.PackedOwnedPhysicsEnabled && !old.EnemyBodyIngestionsEnabled,
            "Old peer received native Owned state or an incompatible owner extension");
        int commits = 0;
        old.SceneCommitted += (_, _) =>
        {
            commits++;
            Check(old.Scene.OwnedState is null && !old.OwnedPredictionEnabled && !old.ActionBirthsEnabled &&
                !old.PackedOwnedPhysicsEnabled, "Owned eligibility changed inside an old session");
        };
        old.Submit(new PlayerCommand { Direction = new V2(1, 0) });
        await f.Until(old, () => old.LastSubmittedControlSequence > 0 &&
            f.PendingControlSequence() == old.LastSubmittedControlSequence, "old raw control queued while paused");
        Check(f.Actor.CurrentTick == initialTick && f.Simulation.GetNativePowerRaw(0) == 1048500,
            "A pending old raw control changed physics before resume");
        f.Simulation.SetPaused(false);
        await f.Until(old, () => old.Scene.ServerTick >= initialTick + 3 && f.Simulation.GetNativePowerRaw(0) == -1,
            "raw authority fallback clears native state after resume");
        Check(commits > 0, "No authority fallback deltas committed");
        // Resync has an explicit 200ms admission rate gate. Three resumed
        // ticks can complete earlier, so wait on that authoritative timestamp.
        await f.Until(old, f.CanRequestResync, "resync admission cadence");
        uint baseline = old.Scene.BaselineId;
        string? resyncError = null;
        void CaptureResyncError(string error) => resyncError = error;
        old.ProtocolError += CaptureResyncError;
        await f.SendReliable(old, e => e.Resync = new ResyncRequest { Reason = "native_compatibility_fixture" });
        await f.Until(old, () =>
        {
            Check(resyncError is null, "Old-session resync rejected: " + resyncError);
            return old.Scene.BaselineId > baseline && old.BaselineCommits >= 2;
        }, "old-session rebaseline");
        old.ProtocolError -= CaptureResyncError;
        Check(old.Scene.OwnedState is null && !old.OwnedPredictionEnabled,
            "A rebaseline enabled Owned after the old session's scalar cleared");

        using var recovered = await f.Connect(native: true, packing: packing);
        Check(recovered.NativeSteeringEnabled && recovered.OwnedPredictionEnabled,
            "New native session inherited the old session's compatibility downgrade");
        recovered.Submit(Native(360, 100));
        await f.Until(recovered, () => recovered.Scene.OwnedState.NativePowerRaw == 1048500, "new session codec4 recovery");
        Check(BitConverter.ToInt32(recovered.Scene.OwnedState.Encode(), 4) == 4,
            "New native session failed to restore codec 4");
    }

    private static async Task CheckInvalidIngress(bool udp)
    {
        await using var f = await Fixture.Create(udp, paused: true, nativeInitial: true);
        var cases = new (string Label, bool Capable, ControlFrame? Control, SplitFrame? Action)[]
        {
            ("mixed native/raw", true, new() { Steering = SteeringIntent.SetDirection, DirectionX = 1,
                NativeSteering = new() { Way = 360, Power = 100 } }, null),
            ("unnegotiated native", false, new() { Steering = SteeringIntent.SetDirection,
                NativeSteering = new() { Way = 360, Power = 100 } }, null),
            ("native STOP", true, new() { Steering = SteeringIntent.Stop, NativeSteering = new() { Power = 1 } }, null),
            ("native way range", true, new() { Steering = SteeringIntent.SetDirection, NativeSteering = new() { Way = 361 } }, null),
            ("native power range", true, new() { Steering = SteeringIntent.SetDirection, NativeSteering = new() { Power = 101 } }, null),
            ("mixed exact/raw action", true, null, new() { DirectionY = 1, CapturedDirection = new() { X = 0, Y = 0 } }),
            ("unnegotiated capture", false, null, new() { CapturedDirection = new() { X = 0, Y = 0 } }),
            ("partial capture", true, null, new() { CapturedDirection = new() { X = 0 } }),
            ("NaN capture", true, null, new() { CapturedDirection = new() { X = float.NaN, Y = 0 } }),
            ("capture range", true, null, new() { CapturedDirection = new() { X = 0, Y = 1.001f } })
        };
        foreach (var test in cases)
        {
            using var client = await f.Connect(native: test.Capable);
            var peer = f.CurrentPeer();
            using var hasher = new ReplayStateHasher();
            byte[] before = hasher.Hash(f.Simulation);
            if (test.Control is { } control)
            {
                control.ControlSeq = 1;
                f.SendControl(client, control);
            }
            else await f.SendReliable(client, e => { e.Split = test.Action!.Clone(); e.Split.ActionSeq = 1; });
            await f.UntilClosed(peer, test.Control is null ? "invalid_input" : "invalid_control", test.Label);
            Check(before.SequenceEqual(hasher.Hash(f.Simulation)) && f.Actor.CurrentTick == 100 &&
                f.Simulation.GetNativePowerRaw(0) == 1048500, test.Label + " mutated paused authority");
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ILoggerFactory logs = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Error));
        private readonly CancellationTokenSource stop = new(TimeSpan.FromSeconds(40));
        private readonly string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        private readonly ConcurrentQueue<Exception> errors = new();
        private readonly ConcurrentQueue<IRoomPeer> websocketPeers = new();
        private RoomRegistry registry = null!;
        private UdpRoomHost? host;
        private WebApplication? web;
        private string endpoint = "";
        public readonly string Room = "NATIVE-" + Guid.NewGuid().ToString("N");
        public RoomActor Actor = null!;
        public MatchSimulation Simulation = null!;
        public RoomReplayAudit? Audit;
        public string Transport => host is null ? "WS" : "UDP";

        public static async Task<Fixture> Create(bool udp, bool paused = false, bool nativeInitial = false, bool audited = false)
        {
            var f = new Fixture();
            try
            {
                var config = new MatchConfig(GameMode.Free, seed: 4721, players: 1, foodCount: 0,
                    playerStartMass: 1000, uniformStartMass: true);
                var source = new MatchSimulation(config); source.SetHumanControlled(0, true);
                var cp = source.CaptureCheckpoint(); cp.Tick = 100; Array.Clear(cp.VirusActive);
                cp.Bodies[0].Position = cp.Bodies[0].Previous = new V2(125, 125);
                cp.Bodies[0].Velocity = cp.Bodies[0].LastVelocity = new V2(7, 0);
                if (nativeInitial) cp.NativePowerRaw = [1048500];
                cp.Phase = (int)(paused ? MatchPhase.Paused : MatchPhase.Playing);
                var spec = new RoomSpec(f.Room, f.Room, 1, "free", 1, 0, 1000,
                    [new MemberSpec("native-owner", 0, "Native")], false, 4721);
                f.Audit = audited ? new RoomReplayAudit() : null;
                f.Actor = new RoomActor(spec, f.logs.CreateLogger("native-actor"), checkpoint: cp,
                    admission: new RoomAdmissionCheckpoint(), replayAudit: f.Audit);
                f.Simulation = (MatchSimulation)typeof(RoomActor).GetField("simulation", Private)!.GetValue(f.Actor)!;
                f.registry = new RoomRegistry(f.logs);
                // Fixture-only access installs the audited/restored actor in the
                // real registry without adding production mutation/test APIs.
                var rooms = (ConcurrentDictionary<string, RoomActor>)typeof(RoomRegistry).GetField("rooms", Private)!.GetValue(f.registry)!;
                Check(rooms.TryAdd(f.Room, f.Actor), "Fixture room registration failed");
                if (udp)
                {
                    f.host = new UdpRoomHost(0, f.registry, new Admission(f.key), f.logs.CreateLogger("native-udp"),
                        bindAddress: IPAddress.Loopback);
                    f.endpoint = "udp://127.0.0.1:" + f.host.Port;
                }
                else
                {
                    var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
                    builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
                    f.web = builder.Build(); f.web.UseWebSockets(); f.web.Run(f.ServeWebSocket);
                    await f.web.StartAsync(f.stop.Token);
                    f.endpoint = new UriBuilder(f.web.Urls.Single()) { Scheme = "ws", Path = "/native" }.Uri.AbsoluteUri;
                }
                return f;
            }
            catch { await f.DisposeAsync(); throw; }
        }

        public async Task<RoomConnection> Connect(bool native, bool packing = true, bool independent = true)
        {
            var client = new RoomConnection { NativeSteering = native, IndependentControls = independent,
                OwnedPrediction = true, ActionBirths = true, PhysicsPolicies = true, PackedOwnedPhysics = packing,
                FeedClicks = true };
            try
            {
                await client.ConnectAsync(endpoint, Ticket(), Room, 1, stop.Token);
                await Until(client, () => client.Scene.Ready && client.BaselineCommits > 0, "first baseline commit");
                return client;
            }
            catch { client.Dispose(); throw; }
        }

        private string Ticket()
        {
            static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string payload = B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { roomId = Room, roomGeneration = 1,
                accountId = "native-owner", playerSlot = 0, role = "player",
                expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60, ticketId = Guid.NewGuid().ToString("N") })));
            return payload + "." + B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(payload)));
        }

        private async Task ServeWebSocket(Microsoft.AspNetCore.Http.HttpContext context)
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var peer = new Peer(socket); var sending = peer.RunSendAsync(); websocketPeers.Enqueue(peer);
            try
            {
                var bytes = await peer.ReceiveAsync(stop.Token); Check(bytes is not null, "Missing WS hello");
                var hello = Envelope.Parser.ParseFrom(bytes!);
                Check(hello.Hello is not null && hello.RoomId == Room && hello.RoomGeneration == 1, "Invalid WS hello");
                var h = hello.Hello!;
                peer.SupportsCompactDeltas = h.CompactDeltas; peer.SupportsIndependentControls = h.IndependentControls;
                peer.SupportsOwnedPrediction = h.OwnedPrediction && h.IndependentControls;
                peer.SupportsPhysicsPolicies = h.PhysicsPolicies;
                peer.SupportsNativeSteering = h.NativeSteering && h.IndependentControls;
                peer.SupportsActionBirths = h.ActionBirths && h.OwnedPrediction && h.IndependentControls;
                peer.SupportsPackedOwnedPhysics = h.PackedOwnedPhysics && h.OwnedPrediction && h.IndependentControls;
                peer.SupportsEnemyBodyIngestions = h.EnemyBodyIngestions && h.OwnedPrediction && h.IndependentControls;
                peer.SupportsFeedClicks = h.FeedClicks && h.IndependentControls;
                peer.SupportsHeldFeed80 = h.HeldFeed80 && h.IndependentControls;
                Check(await Actor.AttachAsync(peer, new Admission(key).Verify(h.Ticket), stop.Token), "WS actor rejected admission");
                while (!peer.Lifetime.IsCancellationRequested)
                {
                    bytes = await peer.ReceiveAsync(stop.Token); if (bytes is null) break;
                    Check(Actor.Receive(peer.Id, Envelope.Parser.ParseFrom(bytes)), "WS actor ingress queue full");
                }
            }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException or ObjectDisposedException) { }
            catch (Exception e) { errors.Enqueue(e); }
            finally { Actor.Leave(peer.Id); peer.Stop("fixture_complete"); await sending; }
        }

        private object CurrentSession()
        {
            var sessions = (IDictionary)typeof(RoomActor).GetField("sessions", Private)!.GetValue(Actor)!;
            return sessions.Values.Cast<object>().Single();
        }

        public IRoomPeer CurrentPeer()
        {
            var session = CurrentSession();
            return (IRoomPeer)session.GetType().GetField("Peer")!.GetValue(session)!;
        }

        public uint PendingControlSequence()
        {
            var session = CurrentSession();
            var pending = (ReceivedControl?)session.GetType().GetField("PendingControl")!.GetValue(session);
            return pending?.Frame.ControlSeq ?? 0;
        }

        public bool CanRequestResync()
        {
            var session = CurrentSession();
            long lastBaseline = (long)session.GetType().GetField("LastBaseline")!.GetValue(session)!;
            return Stopwatch.GetElapsedTime(lastBaseline) >= TimeSpan.FromMilliseconds(200);
        }

        private Envelope Wrap(RoomConnection client) => new()
        {
            ProtocolVersion = 1, RoomId = Room, RoomGeneration = 1, SessionGeneration = client.Scene.SessionGeneration,
            SubscriptionGeneration = client.Scene.SubscriptionGeneration, BaselineId = client.Scene.BaselineId
        };

        public async Task SendReliable(RoomConnection client, Action<Envelope> fill)
        {
            var e = Wrap(client); fill(e);
            await (Task)typeof(RoomConnection).GetMethod("SendAsync", Private)!.Invoke(client, [e, stop.Token])!;
        }

        public void SendControl(RoomConnection client, ControlFrame frame)
        {
            var timingType = typeof(RoomConnection).GetNestedType("SentInput", BindingFlags.NonPublic)!;
            object timing = Activator.CreateInstance(timingType, nonPublic: true)!;
            timingType.GetField("Sequence")!.SetValue(timing, frame.ControlSeq);
            timingType.GetField("SentAt")!.SetValue(timing, Stopwatch.GetTimestamp());
            // Use the actual latest-value sender so UDP reaches native input
            // validation rather than rejecting a control on its reliable lane.
            typeof(RoomConnection).GetMethod("QueueControl", Private)!.Invoke(client, [frame, timing]);
        }

        public SimulationFrame FrameAt(uint tick)
        {
            var trace = Audit!.TraceCapture() ?? throw new InvalidOperationException("Native action audit unavailable: " + Audit.Snapshot.Failure);
            for (int i = 0; i < trace.FrameCount; i++) if (trace.Frame(i).AfterTick == tick) return trace.Frame(i);
            throw new InvalidOperationException("Actual selected native frame missing at tick " + tick);
        }

        public async Task Until(RoomConnection client, Func<bool> done, string label)
        {
            var timer = Stopwatch.StartNew();
            while (!done())
            {
                client.Pump(); Check(client.Failure is null, Transport + " " + label + ": " + client.Failure);
                if (errors.TryDequeue(out var error)) throw error;
                Check(!Actor.IsFaulted, Transport + " actor faulted during " + label);
                if (timer.Elapsed > TimeSpan.FromSeconds(6)) throw new TimeoutException("Native " + Transport + ": " + label);
                await Task.Delay(2, stop.Token);
            }
            Check(client.Failure is null, Transport + " " + label + ": " + client.Failure);
        }

        public async Task UntilClosed(IRoomPeer peer, string reason, string label)
        {
            var timer = Stopwatch.StartNew();
            while (peer.CloseReason is null)
            {
                if (errors.TryDequeue(out var error)) throw error;
                if (timer.Elapsed > TimeSpan.FromSeconds(4)) throw new TimeoutException(Transport + " accepted " + label);
                await Task.Delay(2, stop.Token);
            }
            Check(peer.CloseReason == reason, Transport + " " + label + " closed for " + peer.CloseReason + ", expected " + reason);
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel(); foreach (var peer in websocketPeers) peer.Stop("fixture_complete");
            if (host is not null) await host.DisposeAsync();
            if (web is not null) { await web.StopAsync(); await web.DisposeAsync(); }
            if (registry is not null) await registry.DisposeAsync(); else if (Actor is not null) await Actor.DisposeAsync();
            Audit?.Dispose(); foreach (var peer in websocketPeers) peer.Lifetime.Dispose();
            logs.Dispose(); stop.Dispose();
        }
    }
}
