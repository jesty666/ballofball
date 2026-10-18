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

internal static class BackgroundMaintenanceChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool condition, string reason)
    { if (!condition) throw new InvalidOperationException("Background maintenance: " + reason); }

    public static async Task Run()
    {
        // Both fixtures use real authority/transport loops, but deliberately
        // stop the client's main-thread Pump for over two heartbeat periods.
        await Task.WhenAll(CheckAuthority(true), CheckAuthority(false), CheckAuthority(false, legacy: true));
        await CheckDeferredCallbacks();
        await CheckTimeoutAndDisposal();
        Console.WriteLine("BACKGROUND_MAINTENANCE_CHECKS PASS real_udp_ws_6s_without_update scene_ack_heartbeat_session_retained neutral_controls legacy_full_window_stop queued_splits_cancelled no_hidden_actions no_background_callbacks latest_scene_once final_receive_burst_drained feedback_not_replayed terminal_error_once bounded_timeout frozen_worker_deadline stale_scene_rejected dedicated_threads bounded_resume_backlog dispose_handoff_race");
    }

    private static async Task CheckAuthority(bool udp, bool legacy = false)
    {
        string id = udp ? "BACKGROUND-UDP" : legacy ? "BACKGROUND-LEGACY" : "BACKGROUND-WS";
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Error));
        await using var registry = new RoomRegistry(logs);
        var actor = registry.Provision(new RoomSpec(id, id, 1, "free", 2, 0, 1000,
            [new MemberSpec("background", 0, "后台验证")]));
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var admission = new Admission(key);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var datagrams = udp ? new UdpRoomHost(0, registry, admission,
            logs.CreateLogger("background"), bindAddress: IPAddress.Loopback) : null;
        WebApplication? listener = null;
        var serverFailure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            string endpoint;
            if (udp) endpoint = $"udp://127.0.0.1:{datagrams!.Port}/rooms/{id}";
            else
            {
                var builder = WebApplication.CreateBuilder();
                builder.Logging.ClearProviders();
                builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
                listener = builder.Build(); listener.UseWebSockets();
                listener.Run(async context =>
                {
                    using var socket = await context.WebSockets.AcceptWebSocketAsync();
                    var peer = new Peer(socket);
                    var sending = peer.RunSendAsync();
                    try
                    {
                        var bytes = await peer.ReceiveAsync(stop.Token);
                        var hello = Envelope.Parser.ParseFrom(bytes!);
                        peer.SupportsCompactDeltas = hello.Hello.CompactDeltas;
                        peer.SupportsIndependentControls = hello.Hello.IndependentControls;
                        peer.SupportsOwnedPrediction = hello.Hello.OwnedPrediction;
                        peer.SupportsActionBirths = hello.Hello.ActionBirths;
                        peer.SupportsEnemyBodyIngestions = hello.Hello.EnemyBodyIngestions;
                        peer.SupportsPackedOwnedPhysics = hello.Hello.PackedOwnedPhysics;
                        peer.SupportsMatchFeedback = hello.Hello.MatchFeedback;
                        peer.SupportsTeamLocations = hello.Hello.TeamLocations;
                        Check(await actor.AttachAsync(peer, admission.Verify(hello.Hello.Ticket), stop.Token),
                            "WebSocket fixture admission failed");
                        while (!peer.Lifetime.IsCancellationRequested)
                        {
                            bytes = await peer.ReceiveAsync(stop.Token);
                            if (bytes == null) break;
                            Check(actor.Receive(peer.Id, Envelope.Parser.ParseFrom(bytes)), "Authority receive queue full");
                        }
                    }
                    catch (Exception error) when (error is WebSocketException or OperationCanceledException) { }
                    catch (Exception error) { serverFailure.TrySetResult(error); }
                    finally
                    {
                        actor.Leave(peer.Id); peer.Stop("fixture_complete");
                        socket.Abort(); await sending; peer.Lifetime.Dispose();
                    }
                });
                await listener.StartAsync(stop.Token);
                endpoint = new UriBuilder(listener.Urls.Single()) { Scheme = "ws", Path = "/rooms/" + id }.Uri.AbsoluteUri;
            }
            using var client = new RoomConnection { IndependentControls = !legacy, OwnedPrediction = !legacy, ActionBirths = !legacy,
                TimedDatagrams = true, GapReports = true };
            await client.ConnectAsync(endpoint, Sign(key, id), id, 1, stop.Token);
            await Until(client, () => client.Scene.Ready && client.BaselineCommits > 0, stop.Token);
            client.Submit(new PlayerCommand { Direction = new V2(1, 0), Feed = true });
            await Until(client, () => legacy ? client.LastAcknowledgedInputSequence > 0 : client.LastAcknowledgedControlSequence > 0, stop.Token);
            if (legacy)
            {
                // Fill the old FIFO result window without pumping its results,
                // then add unsent splits. The pause must discard those actions
                // and flush exactly one Stop after the window opens in background.
                for (int i = 0; i < 6; i++) client.Submit(new PlayerCommand { Direction = new V2(1, 0), Feed = true });
                client.Submit(new PlayerCommand { Direction = new V2(1, 0), Feed = true, Split = true });
                client.Submit(new PlayerCommand { Direction = new V2(1, 0), Feed = true, Split = true });
                Check(client.InFlightInputCount == 6 && client.PendingSplitActionCount == 2, "Legacy fixture did not fill FIFO");
            }
            uint generation = client.Scene.SessionGeneration;
            uint before = client.Scene.ServerTick;
            int callbacks = 0;
            bool hidden = false;
            client.SceneCommitted += (_, _) => { if (hidden) Interlocked.Increment(ref callbacks); };
            client.ProtocolError += _ => { if (hidden) Interlocked.Increment(ref callbacks); };
            client.MatchEnded += _ => { if (hidden) Interlocked.Increment(ref callbacks); };
            client.ControlSubmitted += _ => { if (hidden) Interlocked.Increment(ref callbacks); };
            client.InputSubmitted += _ => { if (hidden) Interlocked.Increment(ref callbacks); };
            client.ControlProcessed += _ => { if (hidden) Interlocked.Increment(ref callbacks); };
            client.InputProcessed += _ => { if (hidden) Interlocked.Increment(ref callbacks); };
            Check(client.StartBackgroundMaintenance(12), "Could not start healthy " + id);
            hidden = true;
            Check(client.BackgroundThreadId != 0 && client.BackgroundThreadId != Environment.CurrentManagedThreadId,
                "Background pump did not use a dedicated thread");
            if (udp)
            {
                foreach (string field in new[] { "receiverThread", "senderThread", "udpRetryThread" })
                {
                    var io = (Thread)typeof(RoomConnection).GetField(field, Private)!.GetValue(client)!;
                    Check(io is { IsAlive: true, IsThreadPoolThread: false }, "UDP IO depends on suspended ThreadPool: " + field);
                }
            }
            uint control = client.LastSubmittedControlSequence, action = client.LastSubmittedInputSequence;
            // Some desktop players continue calling Update while unfocused.
            // These calls must not become a competing scene owner or actions.
            for (int i = 0; i < 13; i++)
            {
                client.Pump();
                client.Submit(new PlayerCommand { Direction = new V2(-1, 0), Feed = true, Split = true });
                await Task.Delay(500, stop.Token);
            }
            Check(callbacks == 0, "Unity/prediction callback escaped during " + id);
            Check(client.LastSubmittedControlSequence == control && client.LastSubmittedInputSequence == action + (legacy ? 1u : 0u) &&
                client.PendingSplitActionCount == 0, "Hidden input advanced an action identity in " + id);
            Check(client.BackgroundMaintenanceIterations > 100 && client.BackgroundPumpAgeMillis < 2000,
                "Dedicated background pump stopped progressing in " + id);
            Check(client.EndBackgroundMaintenance(), "Short background session failed: " + client.Failure);
            Check(!client.IsBackgroundMaintenanceActive && callbacks == 0, "End did not quiesce without callbacks");
            hidden = false;
            Check(client.Scene.ServerTick >= before + 120 && client.Scene.SessionGeneration == generation &&
                client.Failure == null && client.Scene.Feedback.PendingNotices == 0,
                "Background did not retain latest authority state/session in " + id);
            Check(client.ReceivedEnvelopes > 20 && client.SentEnvelopes > 10,
                "Authority state acknowledgments stopped in " + id);
            client.Pump();
            // A preserved feed hold would keep creating pellets until the
            // control lease expires. The background start must send Stop.
            if (legacy) Check(client.LastAcknowledgedInputSequence == action + 1, "Queued legacy Stop was not acknowledged");
            else Check(client.Scene.ActionBirths is { FeedHeld: false }, "Feed hold survived background handoff in " + id);
            await Until(client, () => client.RoundTripSampleCount >= 2, stop.Token);
            Check(!serverFailure.Task.IsCompleted, "Authority fixture failed: " +
                (serverFailure.Task.IsCompleted ? serverFailure.Task.Result.ToString() : ""));
            Console.WriteLine($"BACKGROUND_TRANSPORT_CHECK PASS {(udp ? "udp" : legacy ? "legacy-ws" : "ws")} ticks={client.Scene.ServerTick - before} session={generation} received={client.ReceivedEnvelopes} sent={client.SentEnvelopes} background_callbacks={callbacks}");
            client.Dispose();
        }
        finally
        {
            stop.Cancel();
            if (listener != null) { await listener.StopAsync(); await listener.DisposeAsync(); }
        }
    }

    private static async Task CheckDeferredCallbacks()
    {
        await using var fixture = await WireFixture.Create();
        var client = fixture.Client;
        int scenes = 0, errors = 0, ended = 0, processed = 0;
        client.SceneCommitted += (_, _) => scenes++;
        client.ProtocolError += reason => { Check(reason == "fixture_warning", "Wrong deferred protocol reason"); errors++; };
        client.MatchEnded += reason => { Check(reason == "fixture_end", "Wrong deferred end reason"); ended++; };
        client.InputProcessed += _ => processed++;
        Check(client.StartBackgroundMaintenance(5), "Wire fixture could not start");
        // Deterministically stop only the scheduled worker while retaining its
        // ownership barrier. Real WebSocket receive remains active: this is the
        // last burst that can arrive between its final turn and resume/End.
        await QuiesceWorker(client);
        long receivedBefore = client.ReceivedEnvelopes;
        var notice = Header();
        notice.ServerTick = 1;
        notice.Feedback = new MatchFeedback { Sequence = 2, Ingestions = {
            new IngestionNotice { EaterSlot = 0, VictimSlot = 1, EaterName = "a", VictimName = "b", Bodies = 1, EventTick = 1 } } };
        await fixture.Send(notice);
        var baseline = Baseline(2, 1); await fixture.Send(baseline);
        var error = Header(); error.Error = new ProtocolError { Code = "fixture_warning" }; await fixture.Send(error);
        var terminal = Header(); terminal.Ended = new RoomEnded { Reason = "fixture_end" };
        await fixture.Send(terminal); await fixture.Send(terminal);
        await UntilReceived(client, receivedBefore + 5);
        Check(client.Scene.StateId == 1 && client.Scene.Feedback.Sequence == 1,
            "Receive fixture accidentally pumped before End");
        Check(client.EndBackgroundMaintenance(), "Terminal wire connection was needlessly closed");
        Check(scenes == 0 && errors == 0 && ended == 0 && processed == 0 &&
            client.Scene.StateId == 2 && client.Scene.Feedback.Sequence == 2 && client.Scene.Feedback.PendingNotices == 0,
            "Background feedback/callbacks were replayed or latest scene missing");
        client.Pump(); client.Pump();
        Check(scenes == 1 && errors == 1 && ended == 1 && processed == 0,
            "Deferred scene/error/end was not delivered exactly once on the caller's Pump");
    }

    private static async Task CheckTimeoutAndDisposal()
    {
        using (var unready = new RoomConnection())
        {
            Check(!unready.StartBackgroundMaintenance(), "Unready connection started background work");
            foreach (double invalid in new[] { 0.0, -1, 121, double.NaN, double.PositiveInfinity })
            {
                bool rejected = false;
                try { unready.StartBackgroundMaintenance(invalid); } catch (ArgumentOutOfRangeException) { rejected = true; }
                Check(rejected, "Unbounded maintenance duration accepted");
            }
        }
        await using (var fixture = await WireFixture.Create())
        {
            Check(fixture.Client.StartBackgroundMaintenance(.12), "Timeout fixture failed to start");
            await Task.Delay(220);
            Check(!fixture.Client.EndBackgroundMaintenance() && !fixture.Client.IsConnected &&
                !fixture.Client.IsBackgroundMaintenanceActive && fixture.Client.Failure == "background_maintenance_timeout",
                "Expired maintenance did not yield a reconnectable, closed transport");
        }
        await using (var fixture = await WireFixture.Create())
        {
            Check(fixture.Client.StartBackgroundMaintenance(120), "Frozen-worker fixture failed to start");
            await QuiesceWorker(fixture.Client);
            // A fully frozen Android process cannot run the worker's timer.
            // Advance only the stored lease deadline, then resume immediately;
            // End itself must detect expiry before cancellation hides it.
            typeof(RoomConnection).GetField("backgroundDeadlineAt", Private)!.SetValue(fixture.Client,
                Stopwatch.GetTimestamp() - Stopwatch.Frequency);
            Check(!fixture.Client.EndBackgroundMaintenance() && !fixture.Client.IsConnected &&
                fixture.Client.Failure == "background_maintenance_timeout",
                "Frozen worker cancellation bypassed the 120-second deadline");
        }
        await using (var fixture = await WireFixture.Create())
        {
            Check(fixture.Client.StartBackgroundMaintenance(120), "Stale-scene fixture failed to start");
            await QuiesceWorker(fixture.Client);
            typeof(RoomConnection).GetField("backgroundStartedAt", Private)!.SetValue(fixture.Client,
                Stopwatch.GetTimestamp() - 30L * Stopwatch.Frequency);
            // Receipt timestamps can look fresh after a runtime freeze. An old
            // authoritative tick must still reject the supposedly live socket.
            long receivedBefore = fixture.Client.ReceivedEnvelopes;
            await fixture.Send(Baseline(2, 1));
            await UntilReceived(fixture.Client, receivedBefore + 1);
            Check(!fixture.Client.EndBackgroundMaintenance() && fixture.Client.Failure == "background_scene_stale",
                "Frozen transport retained a fresh-looking but stale authority scene");
        }
        await using (var fixture = await WireFixture.Create())
        {
            Check(fixture.Client.StartBackgroundMaintenance(120), "Backlog fixture failed to start");
            await QuiesceWorker(fixture.Client);
            long receivedBefore = fixture.Client.ReceivedEnvelopes;
            var reply = Header(); reply.Heartbeat = new Heartbeat { ProbeId = 7, Reply = true };
            for (int i = 0; i < 1000; i++) await fixture.Send(reply);
            await UntilReceived(fixture.Client, receivedBefore + 1000);
            var elapsed = Stopwatch.StartNew();
            Check(!fixture.Client.EndBackgroundMaintenance() &&
                fixture.Client.Failure == "background_resume_backlog" && !fixture.Client.IsConnected,
                "Large receive backlog escaped the bounded handoff budget");
            Check(elapsed.Elapsed < TimeSpan.FromSeconds(2), "End waited indefinitely for incoming traffic");
        }
        await using (var fixture = await WireFixture.Create())
        {
            Check(fixture.Client.StartBackgroundMaintenance(5), "Disposal fixture failed to start");
            var raced = Task.WhenAll(Task.Run(() => fixture.Client.EndBackgroundMaintenance()),
                Task.Run(() => fixture.Client.Dispose()), Task.Run(() => fixture.Client.Pump()),
                Task.Run(() => fixture.Client.Submit(new PlayerCommand { Split = true })));
            await raced.WaitAsync(TimeSpan.FromSeconds(2));
            fixture.Client.EndBackgroundMaintenance(); fixture.Client.Dispose();
            Check(!fixture.Client.IsConnected && !fixture.Client.IsBackgroundMaintenanceActive &&
                !fixture.Client.StartBackgroundMaintenance(5), "Disposed transport regained a background owner");
        }
    }

    private static async Task QuiesceWorker(RoomConnection client)
    {
        var cancellation = (CancellationTokenSource)typeof(RoomConnection).GetField("backgroundCancellation", Private)!.GetValue(client)!;
        var worker = (Task)typeof(RoomConnection).GetField("backgroundWorker", Private)!.GetValue(client)!;
        cancellation.Cancel();
        await worker.WaitAsync(TimeSpan.FromSeconds(2));
        Check(client.IsBackgroundMaintenanceActive, "Fixture unexpectedly released the ownership barrier");
    }
    private static async Task UntilReceived(RoomConnection client, long count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (client.ReceivedEnvelopes < count)
        {
            Check(client.Failure == null, "Receive burst failed before handoff: " + client.Failure);
            await Task.Delay(2, timeout.Token);
        }
    }
    private static async Task Until(RoomConnection client, Func<bool> done, CancellationToken token)
    {
        while (!done())
        {
            client.Pump(); Check(client.Failure == null, client.Failure ?? "unknown failure");
            await Task.Delay(5, token);
        }
    }
    private static string Sign(string key, string room)
    {
        static string Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string payload = Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { roomId = room, roomGeneration = 1,
            accountId = "background", playerSlot = 0, role = "player", expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30,
            ticketId = Guid.NewGuid().ToString("N") })));
        return payload + "." + Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(payload)));
    }
    private static Envelope Header() => new() { ProtocolVersion = 1, RoomId = "BACKGROUND-WIRE", RoomGeneration = 1,
        SessionGeneration = 1, SubscriptionGeneration = 1, BaselineId = 1 };
    private static Envelope Baseline(uint state = 1, int tick = 0)
    {
        var sim = new MatchSimulation(new MatchConfig(GameMode.Free, players: 2, foodCount: 0));
        for (int i = 0; i < tick; i++) sim.Step(new PlayerCommand[2]);
        var spec = new RoomSpec("BACKGROUND-WIRE", "BACKGROUND-WIRE", 1, "free", 2, 0, 400, []);
        var snapshot = SceneReplication.Capture(SceneReplication.CaptureWorld(sim, spec), 0, null);
        var message = Header(); message.ServerTick = (uint)tick;
        message.Baseline = SceneReplication.Baseline(snapshot, sim, -1, state);
        return message;
    }

    private sealed class WireFixture : IAsyncDisposable
    {
        public readonly RoomConnection Client = new();
        private readonly WebApplication listener;
        private readonly TaskCompletionSource<WebSocket> accepted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private WebSocket server = null!;
        private WireFixture(WebApplication listener) { this.listener = listener; }
        public static async Task<WireFixture> Create()
        {
            var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var listener = builder.Build(); listener.UseWebSockets();
            var fixture = new WireFixture(listener);
            listener.Run(async context =>
            {
                using var upgraded = await context.WebSockets.AcceptWebSocketAsync();
                fixture.accepted.TrySetResult(upgraded);
                await fixture.release.Task;
            });
            await listener.StartAsync();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            string endpoint = new UriBuilder(listener.Urls.Single()) { Scheme = "ws" }.Uri.AbsoluteUri;
            await fixture.Client.ConnectAsync(endpoint, "isolated-wire", "BACKGROUND-WIRE", 1, deadline.Token);
            fixture.server = await fixture.accepted.Task.WaitAsync(deadline.Token);
            // Drain client ACK/heartbeat sends so a slow test machine cannot
            // accidentally fill its TCP receive buffer during the handoff test.
            _ = Task.Run(async () =>
            {
                var bytes = new byte[32 * 1024];
                try { while (fixture.server.State == WebSocketState.Open) await fixture.server.ReceiveAsync(bytes, CancellationToken.None); }
                catch (Exception error) when (error is WebSocketException or ObjectDisposedException) { }
            });
            await fixture.Send(Baseline());
            var initial = Header(); initial.Feedback = new MatchFeedback { Sequence = 1, Initial = true };
            await fixture.Send(initial);
            await Until(fixture.Client, () => fixture.Client.Scene.Ready && fixture.Client.Scene.Feedback.Initialized, deadline.Token);
            return fixture;
        }
        public async Task Send(Envelope message) => await server.SendAsync(message.ToByteArray(), WebSocketMessageType.Binary,
            true, CancellationToken.None);
        public async ValueTask DisposeAsync()
        {
            Client.Dispose(); Client.EndBackgroundMaintenance();
            server.Abort(); release.TrySetResult();
            await listener.StopAsync(); await listener.DisposeAsync();
        }
    }
}
