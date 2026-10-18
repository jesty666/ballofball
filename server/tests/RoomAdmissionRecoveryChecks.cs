using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network.V1;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

// These checks cross the actual checkpoint file/registry construction boundary.
// A fresh actor in the same process must have the same admission guarantees as
// the actor that wrote its checkpoint; no transport or input queue is restored.
internal static class RoomAdmissionRecoveryChecks
{
    public static async Task Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ball-admission-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        var failures = new List<string>();
        try
        {
            await CheckRetiredAcrossRegistryRestart(Path.Combine(directory, "retired"), logs, failures);
            await CheckUsedTicketAcrossRegistryRestart(Path.Combine(directory, "ticket"), logs, failures);
            await CheckActiveReconnectGeneration(Path.Combine(directory, "generation"), logs, failures);
            if (failures.Count != 0)
                throw new InvalidOperationException("Admission recovery failures: " + string.Join("; ", failures));
            await CheckAcknowledgementBarrier(Path.Combine(directory, "ack"), logs);
            await CheckOverlappingAndCancelledAttachments(Path.Combine(directory, "overlap"), logs);
            await CheckFailedAdmissionWrite(Path.Combine(directory, "failed-write"), logs);
            await CheckDetachedSeatResume(Path.Combine(directory, "detached"), logs);
            await CheckCancelledPendingDoesNotRenewDetached(Path.Combine(directory, "cancel-detached"), logs);
            await CheckLegacyUpgrade(Path.Combine(directory, "legacy"), logs);
            await CheckGenerationExhaustion(Path.Combine(directory, "exhausted"), logs);
            Console.WriteLine("ROOM_ADMISSION_RECOVERY_CHECKS PASS retired_old_and_fresh_ticket used_ticket_replay active_fresh_reconnect session_generation_old_input_isolation ack_durable_without_shutdown slow_io_tick overlap_latest_wins reservation_and_activation_barriers cancellation_no_admission io_failure_no_success unfinished_match_long_resume cancelled_pending_preserves_detach legacy_quarantine_upgrade generation_exhaustion");
        }
        finally
        {
            try { Directory.Delete(directory, true); }
            catch (IOException) { }
        }
    }

    private static RoomSpec Spec(string id) => new(id, id, 1, "free", 1, 0, 1000,
        [new MemberSpec("member", 0, "Recovery member")], false, 4224);

    private static AdmissionClaims Ticket(RoomSpec spec, string id)
    {
        const string key = "admission-recovery-check-32-byte-key";
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            roomId = spec.RoomId, roomGeneration = spec.RoomGeneration, accountId = "member", playerSlot = 0,
            role = "player", expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 55, ticketId = id
        }))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string signature = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(payload)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new Admission(key).Verify(payload + "." + signature);
    }

    private static async Task CheckRetiredAcrossRegistryRestart(string directory, ILoggerFactory logs, List<string> failures)
    {
        var spec = Spec("RECOVERY-RETIRED");
        var ticket = Ticket(spec, "retired-consumed-ticket");
        await using (var store = new RoomCheckpointStore(directory))
        await using (var registry = new RoomRegistry(logs, store))
        {
            var actor = registry.Provision(spec);
            Check(await actor.AttachAsync(new TestPeer(actor), ticket, CancellationToken.None), "Retire fixture admission failed");
            Check(await actor.RetireAsync("member", CancellationToken.None), "Retire fixture failed");
            Check(!await actor.AttachAsync(new TestPeer(actor), ticket, CancellationToken.None), "Retired old ticket was accepted before restart");
            Check(!await actor.AttachAsync(new TestPeer(actor), Ticket(spec, "retired-before-restart-fresh"), CancellationToken.None),
                "Retired fresh ticket was accepted before restart");
        }
        await using (var store = new RoomCheckpointStore(directory))
        await using (var registry = new RoomRegistry(logs, store))
        {
            var actor = registry.Find(spec.RoomId) ?? throw new InvalidOperationException("Retired room checkpoint missing");
            bool oldAccepted = await actor.AttachAsync(new TestPeer(actor), ticket, CancellationToken.None);
            bool freshAccepted = await actor.AttachAsync(new TestPeer(actor), Ticket(spec, "retired-after-restart-fresh"), CancellationToken.None);
            Observe(!oldAccepted, "Retired member's consumed ticket re-entered after restart", failures);
            Observe(!freshAccepted, "Retired member's fresh ticket re-entered after restart", failures);
            Console.WriteLine($"ADMISSION_RECOVERY_TRACE retired oldAccepted={oldAccepted} freshAccepted={freshAccepted} tick={actor.CurrentTick}");
        }
    }

    private static async Task CheckUsedTicketAcrossRegistryRestart(string directory, ILoggerFactory logs, List<string> failures)
    {
        var spec = Spec("RECOVERY-USED-TICKET");
        var ticket = Ticket(spec, "consumed-still-unexpired");
        await using (var store = new RoomCheckpointStore(directory))
        await using (var registry = new RoomRegistry(logs, store))
        {
            var actor = registry.Provision(spec);
            Check(await actor.AttachAsync(new TestPeer(actor), ticket, CancellationToken.None), "Replay fixture admission failed");
            Check(!await actor.AttachAsync(new TestPeer(actor), ticket, CancellationToken.None), "Used ticket was accepted before restart");
        }
        await using (var store = new RoomCheckpointStore(directory))
        await using (var registry = new RoomRegistry(logs, store))
        {
            var actor = registry.Find(spec.RoomId) ?? throw new InvalidOperationException("Replay room checkpoint missing");
            bool replayAccepted = await actor.AttachAsync(new TestPeer(actor), ticket, CancellationToken.None);
            Observe(!replayAccepted, "Consumed unexpired ticket replayed after restart", failures);
            bool freshAccepted = await actor.AttachAsync(new TestPeer(actor), Ticket(spec, "replay-legitimate-fresh"), CancellationToken.None);
            Observe(freshAccepted, "Valid active member could not reconnect with a fresh ticket", failures);
            Console.WriteLine($"ADMISSION_RECOVERY_TRACE used_ticket replayAccepted={replayAccepted} freshAccepted={freshAccepted}");
        }
    }

    private static async Task CheckActiveReconnectGeneration(string directory, ILoggerFactory logs, List<string> failures)
    {
        var spec = Spec("RECOVERY-ACTIVE-GENERATION");
        Envelope initial;
        await using (var store = new RoomCheckpointStore(directory))
        await using (var registry = new RoomRegistry(logs, store))
        {
            var actor = registry.Provision(spec);
            var first = new TestPeer(actor);
            Check(await actor.AttachAsync(first, Ticket(spec, "generation-first"), CancellationToken.None), "Generation fixture admission failed");
            initial = first.Baseline ?? throw new InvalidOperationException("Initial baseline missing");
        }
        await using (var store = new RoomCheckpointStore(directory))
        await using (var registry = new RoomRegistry(logs, store))
        {
            var actor = registry.Find(spec.RoomId) ?? throw new InvalidOperationException("Generation room checkpoint missing");
            var fresh = new TestPeer(actor);
            Check(await actor.AttachAsync(fresh, Ticket(spec, "generation-fresh"), CancellationToken.None), "Active member reconnect rejected");
            var baseline = fresh.Baseline ?? throw new InvalidOperationException("Fresh baseline missing");
            Observe(baseline.SessionGeneration > initial.SessionGeneration, "Session generation reset across restart", failures);
            var command = baseline.Clone();
            command.Baseline = null;
            command.Input = new InputFrame { InputSeq = 1, Steering = SteeringIntent.Stop };
            Check(actor.Receive(fresh.Id, command), "Fresh input could not enter mailbox");
            await WaitFor(() => fresh.Results.Any(message => message.InputResult?.InputSeq == 1), "Fresh control result missing");
            Observe(fresh.Results.Any(message => message.InputResult?.InputSeq == 1 && message.InputResult.Result == "processed"),
                "Restored active member's fresh control did not execute", failures);
            var stale = command.Clone();
            stale.Input.InputSeq = 2;
            stale.SessionGeneration = initial.SessionGeneration;
            actor.Receive(fresh.Id, stale);
            await Task.Delay(120);
            Observe(fresh.CloseReason == "wrong_session", "Old-session input header matched a restored session", failures);
            Console.WriteLine($"ADMISSION_RECOVERY_TRACE generation old={initial.SessionGeneration} fresh={baseline.SessionGeneration} staleClose={fresh.CloseReason ?? "none"}");
        }
    }

    private static async Task CheckAcknowledgementBarrier(string directory, ILoggerFactory logs)
    {
        var spec = Spec("RECOVERY-ACK-BARRIER");
        uint original;
        await using (var store = new RoomCheckpointStore(directory))
        {
            var actor = new RoomActor(spec, logs.CreateLogger("ack-barrier"), store);
            try
            {
                var peer = new TestPeer(actor);
                var ticket = Ticket(spec, "ack-before-stop");
                Check(await actor.AttachAsync(peer, ticket, CancellationToken.None), "Durable attach failed");
                original = peer.Baseline!.SessionGeneration;
                var persisted = store.LoadAll().Single();
                Check(persisted.Admission is not null && persisted.Admission.UsedTickets.ContainsKey(ticket.TicketId) &&
                    persisted.Admission.Generations["member"] == original && persisted.Admission.PendingAdmissions.Count == 0,
                    "Attach success preceded the committed admission checkpoint on disk");
            }
            finally { await actor.StopAsync(false); } // No final save may rescue the admission barrier.
        }
        await using (var store = new RoomCheckpointStore(directory))
        await using (var registry = new RoomRegistry(logs, store))
        {
            var actor = registry.Find(spec.RoomId)!;
            var peer = new TestPeer(actor);
            Check(await actor.AttachAsync(peer, Ticket(spec, "ack-after-crash"), CancellationToken.None) &&
                peer.Baseline!.SessionGeneration > original, "Admission acknowledged before crash was lost without final shutdown save");
        }
        Console.WriteLine("ADMISSION_RECOVERY_BARRIER PASS on_disk_before_ack no_final_save");
    }

    private static async Task CheckOverlappingAndCancelledAttachments(string directory, ILoggerFactory logs)
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int block = 0;
        bool activationOnly = false;
        await using var store = new RoomCheckpointStore(directory, async (envelope, cancellation) =>
        {
            if (activationOnly && envelope.Admission!.PendingAdmissions.Count != 0) return;
            if (Interlocked.CompareExchange(ref block, 2, 1) != 1) return;
            entered.TrySetResult(true); await release.Task.WaitAsync(cancellation);
        });
        await using var registry = new RoomRegistry(logs, store);
        var spec = Spec("RECOVERY-OVERLAP");
        var actor = registry.Provision(spec);
        var original = new TestPeer(actor);
        Check(await actor.AttachAsync(original, Ticket(spec, "overlap-original"), CancellationToken.None), "Overlap initial attach failed");
        var older = new TestPeer(actor); var latest = new TestPeer(actor);
        block = 1;
        Task<bool> first = actor.AttachAsync(older, Ticket(spec, "overlap-older"), CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Task<bool> second = actor.AttachAsync(latest, Ticket(spec, "overlap-latest"), CancellationToken.None);
        try
        {
            int before = actor.CurrentTick;
            await Task.Delay(180);
            Check(actor.CurrentTick >= before + 3 && !first.IsCompleted && !second.IsCompleted &&
                !older.Admitted && !latest.Admitted && original.CloseReason is null,
                "Slow admission IO blocked ticks, admitted early, or closed the previous live session");
        }
        finally { release.TrySetResult(true); }
        bool oldResult = await first.WaitAsync(TimeSpan.FromSeconds(2));
        bool newResult = await second.WaitAsync(TimeSpan.FromSeconds(2));
        Check(!oldResult && newResult && !older.Admitted && latest.Admitted && original.CloseReason == "replaced_session",
            "An overlapping older persistence completion replaced the latest reservation");
        uint overlapGeneration = latest.Baseline!.SessionGeneration;

        entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        activationOnly = true; block = 1;
        var activated = new TestPeer(actor);
        var activation = actor.AttachAsync(activated, Ticket(spec, "activation-second-barrier"), CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        try
        {
            Check(!activation.IsCompleted && !activated.Admitted && latest.CloseReason is null,
                "Reservation persistence bypassed the second active-metadata durability barrier");
        }
        finally { release.TrySetResult(true); }
        Check(await activation.WaitAsync(TimeSpan.FromSeconds(2)) && activated.Admitted && latest.CloseReason == "replaced_session",
            "Durable activation did not replace the prior live session");
        latest = activated; activationOnly = false;

        entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        block = 1;
        using var cancel = new CancellationTokenSource();
        var cancelled = new TestPeer(actor);
        var pending = actor.AttachAsync(cancelled, Ticket(spec, "cancel-during-io"), cancel.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancel.Cancel();
        bool cancelledWait = false;
        try { await pending; }
        catch (OperationCanceledException) { cancelledWait = true; }
        release.TrySetResult(true);
        await store.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2)); await Task.Delay(120);
        Check(cancelledWait && !cancelled.Admitted && latest.CloseReason is null,
            "Cancelled pending attach admitted or closed the existing socket after persistence");

        entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        block = 1;
        var retiring = actor.RetireAsync("member", CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        try { Check(!retiring.IsCompleted, "Retirement acknowledged before durable metadata"); }
        finally { release.TrySetResult(true); }
        Check(await retiring.WaitAsync(TimeSpan.FromSeconds(2)), "Durable retirement failed");
        Check(store.LoadAll().Single().Admission!.RetiredAccounts.Contains("member"), "Retirement success was not on disk");
        Console.WriteLine($"ADMISSION_RECOVERY_OVERLAP PASS older={oldResult} latest={newResult} overlap_generation={overlapGeneration} activation_generation={latest.Baseline!.SessionGeneration} both_phases_wait_disk cancellation_no_mark retire_waits_disk");
    }

    private static async Task CheckFailedAdmissionWrite(string directory, ILoggerFactory logs)
    {
        var spec = Spec("RECOVERY-FAILED-WRITE");
        await using var store = new RoomCheckpointStore(directory);
        await using var registry = new RoomRegistry(logs, store);
        var actor = registry.Provision(spec);
        var original = new TestPeer(actor);
        Check(await actor.AttachAsync(original, Ticket(spec, "io-original"), CancellationToken.None), "IO fixture admission failed");
        string path = Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(spec.RoomId))).ToLowerInvariant() + ".json");
        File.Delete(path); Directory.CreateDirectory(path);
        var rejected = new TestPeer(actor);
        bool reported = false;
        try { await actor.AttachAsync(rejected, Ticket(spec, "io-failed-consumed"), CancellationToken.None); }
        catch (IOException) { reported = true; }
        Check(reported && !rejected.Admitted && original.CloseReason is null, "Failed write falsely admitted or stopped the previous peer");
        int before = actor.CurrentTick;
        await Task.Delay(120);
        Check(actor.CurrentTick > before, "Admission persistence failure stopped the room tick");
        Directory.Delete(path);
        var fresh = new TestPeer(actor);
        Check(await actor.AttachAsync(fresh, Ticket(spec, "io-retry-fresh"), CancellationToken.None), "Writer did not recover for a fresh admission");
        Check(store.LoadAll().Single().Admission!.UsedTickets.ContainsKey("io-failed-consumed"), "A failed reservation's ticket was silently made reusable");
        Console.WriteLine("ADMISSION_RECOVERY_IO PASS disk_failure_reported old_peer_alive actor_keeps_ticking fresh_retry_persists_consumed_reservation");
    }

    public static async Task RunLongResume()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ball-long-resume-" + Guid.NewGuid().ToString("N"));
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        try
        {
            await CheckDetachedSeatResume(Path.Combine(directory, "detached"), logs);
            await CheckCancelledPendingDoesNotRenewDetached(Path.Combine(directory, "cancel-detached"), logs);
            Console.WriteLine("ROOM_LONG_RESUME_CHECKS PASS fresh_ticket_after_29_31_180_600_seconds registry_restart cancellation_durable_identity explicit_retirement");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static async Task CheckDetachedSeatResume(string directory, ILoggerFactory logs)
    {
        // A detached assigned member may resume any unfinished match. Fresh
        // authentication and a new session still fence the old connection.
        foreach (int seconds in new[] { 29, 31, 180, 600 })
        {
            string root = Path.Combine(directory, seconds.ToString());
            var clock = new ManualClock();
            var spec = Spec("RECOVERY-DETACHED-" + seconds);
            long detachedAt;
            await using (var store = new RoomCheckpointStore(root))
            {
                var actor = new RoomActor(spec, logs.CreateLogger("detach-deadline"), store, timeProvider: clock);
                var peer = new TestPeer(actor);
                try
                {
                    Check(await actor.AttachAsync(peer, ClockClaims(spec, "detach-original", clock), CancellationToken.None), "Detach fixture admission failed");
                    actor.Leave(peer.Id);
                    await WaitFor(() => peer.CloseReason is not null, "Leave did not reach actor");
                    await store.FlushAsync();
                    // Stop() marks the peer closed before Remove() queues the
                    // updated admission image. Await that durable image rather
                    // than racing a flush of the preceding snapshot.
                    await WaitFor(() => store.LoadAll().Single().Admission!.LastDetachedAtUnixMs.ContainsKey("member"),
                        "Detached admission image was not persisted");
                    detachedAt = store.LoadAll().Single().Admission!.LastDetachedAtUnixMs["member"];
                }
                finally { await actor.StopAsync(false); }
            }
            clock.Advance(TimeSpan.FromSeconds(seconds));
            await using (var store = new RoomCheckpointStore(root))
            await using (var registry = new RoomRegistry(logs, store, timeProvider: clock))
            {
                var actor = registry.Find(spec.RoomId)!;
                var returning = new TestPeer(actor);
                bool accepted = await actor.AttachAsync(returning, ClockClaims(spec, "detach-fresh", clock), CancellationToken.None);
                Check(accepted && returning.Baseline!.SessionGeneration == 2,
                    "An assigned player could not resume the unfinished match with a fresh fenced session");
                Check(await actor.RetireAsync("member", CancellationToken.None), "Explicit leave fixture did not retire the seat");
                Check(!await actor.AttachAsync(new TestPeer(actor), ClockClaims(spec, "after-explicit-leave", clock), CancellationToken.None),
                    "Explicitly retired member regained the seat under the long-resume policy");
                Console.WriteLine($"ADMISSION_RECOVERY_DETACH seconds={seconds} accepted={accepted} originalDetachedAt={detachedAt}");
            }
        }
    }

    private static async Task CheckCancelledPendingDoesNotRenewDetached(string directory, ILoggerFactory logs)
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int block = 0;
        var spec = Spec("RECOVERY-CANCEL-DETACHED");
        var clock = new ManualClock();
        long originalDetachedAt;
        await using (var store = new RoomCheckpointStore(directory, async (_, cancellation) =>
        {
            if (Interlocked.CompareExchange(ref block, 2, 1) != 1) return;
            entered.TrySetResult(true); await release.Task.WaitAsync(cancellation);
        }))
        {
            var actor = new RoomActor(spec, logs.CreateLogger("cancelled-detached"), store, timeProvider: clock);
            try
            {
                var first = new TestPeer(actor);
                Check(await actor.AttachAsync(first, ClockClaims(spec, "cancel-detached-first", clock), CancellationToken.None), "Cancelled detach fixture admission failed");
                actor.Leave(first.Id);
                await WaitFor(() => first.CloseReason is not null, "Cancelled detach fixture leave missing");
                await store.FlushAsync();
                await WaitFor(() => store.LoadAll().Single().Admission!.LastDetachedAtUnixMs.ContainsKey("member"),
                    "Cancelled-detach admission image was not persisted");
                originalDetachedAt = store.LoadAll().Single().Admission!.LastDetachedAtUnixMs["member"];
                clock.Advance(TimeSpan.FromSeconds(29));
                using var cancel = new CancellationTokenSource();
                var pendingPeer = new TestPeer(actor);
                block = 1;
                var pending = actor.AttachAsync(pendingPeer, ClockClaims(spec, "cancel-at-29", clock), cancel.Token);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
                cancel.Cancel();
                try { await pending; throw new InvalidOperationException("Cancelled reservation returned admission success"); }
                catch (OperationCanceledException) { }
                clock.Advance(TimeSpan.FromSeconds(2));
                release.TrySetResult(true);
                await store.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2));
                await Task.Delay(120); await store.FlushAsync();
                Check(!pendingPeer.Admitted && store.LoadAll().Single().Admission!.LastDetachedAtUnixMs["member"] == originalDetachedAt,
                    "Cancelled reservation removed its original detach stamp from durable metadata");
            }
            finally { release.TrySetResult(true); await actor.StopAsync(false); }
        }
        await using (var store = new RoomCheckpointStore(directory))
        await using (var registry = new RoomRegistry(logs, store, timeProvider: clock))
        {
            var actor = registry.Find(spec.RoomId)!;
            Check(store.LoadAll().Single().Admission!.LastDetachedAtUnixMs["member"] == originalDetachedAt,
                "Restart lost the original detach stamp after a cancelled admission");
            var returning = new TestPeer(actor);
            Check(await actor.AttachAsync(returning, ClockClaims(spec, "after-31-restart", clock), CancellationToken.None) &&
                returning.Baseline!.SessionGeneration == 3,
                "Fresh resume after cancelled admission did not preserve the consumed session generation");
        }
        Console.WriteLine($"ADMISSION_RECOVERY_CANCEL_DETACH PASS reserved_at=29 cancelled_before_phase1_commit originalDetachedAt={originalDetachedAt} restart_fresh_generation3");
    }

    private static async Task CheckLegacyUpgrade(string directory, ILoggerFactory logs)
    {
        var spec = new RoomSpec("RECOVERY-LEGACY", "RECOVERY-LEGACY", 1, "teams", 2, 0, 1000,
            [new MemberSpec("member", 0, "Active"), new MemberSpec("retired", 1, "Retired")]);
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Teams, players: 2, foodCount: 0, uniformStartMass: true));
        simulation.SetHumanControlled(0, true); simulation.SetHumanControlled(1, false);
        for (int i = 0; i < 4; i++) simulation.Step([new PlayerCommand(), new PlayerCommand()]);
        await using (var store = new RoomCheckpointStore(directory))
        { store.Enqueue(spec, simulation.CaptureCheckpoint()); await store.FlushAsync(); }
        var clock = new ManualClock();
        long readyAt;
        await using (var store = new RoomCheckpointStore(directory))
        await using (var registry = new RoomRegistry(logs, store, timeProvider: clock))
        {
            var actor = registry.Find(spec.RoomId)!;
            Check(actor.CurrentTick >= 4, "Legacy simulation was discarded during admission migration");
            Check(!await actor.AttachAsync(new TestPeer(actor), ClockClaims(spec, "legacy-unknown-used", clock), CancellationToken.None),
                "Unknown legacy used-ticket history bypassed the 60-second quarantine");
            await store.FlushAsync();
            var upgraded = store.LoadAll().Single();
            Check(upgraded.FormatVersion == 2 && upgraded.Admission is not null, "Legacy admission migration was not persisted");
            readyAt = upgraded.Admission!.LegacyAdmissionReadyAtUnixMs;
            Check(readyAt == clock.GetUtcNow().ToUnixTimeMilliseconds() + 60_000 && upgraded.Admission.RetiredAccounts.Contains("retired"),
                "Legacy migration guessed an active member retired or lost a known retirement");
        }
        clock.Advance(TimeSpan.FromSeconds(20));
        await using (var store = new RoomCheckpointStore(directory))
        await using (var registry = new RoomRegistry(logs, store, timeProvider: clock))
        {
            var actor = registry.Find(spec.RoomId)!;
            Check(!await actor.AttachAsync(new TestPeer(actor), ClockClaims(spec, "legacy-during-quarantine", clock), CancellationToken.None),
                "Restart shortened the persisted quarantine");
            clock.Advance(TimeSpan.FromSeconds(41));
            var active = new TestPeer(actor);
            Check(await actor.AttachAsync(active, ClockClaims(spec, "legacy-fresh-after-quarantine", clock), CancellationToken.None),
                "Legacy active member could not resume after quarantine");
            Check(active.Baseline!.SessionGeneration > (4 + 1) * 256, "Legacy generation bootstrap reused an old possible generation");
            Check(!await actor.AttachAsync(new TestPeer(actor), ClockClaims(spec, "legacy-retired-fresh", clock) with { AccountId = "retired", PlayerSlot = 1 }, CancellationToken.None),
                "Known legacy retired seat re-entered after quarantine");
            Check(store.LoadAll().Single().Admission!.LegacyAdmissionReadyAtUnixMs == readyAt, "Modern restart reset the legacy quarantine deadline");
            Console.WriteLine($"ADMISSION_RECOVERY_LEGACY PASS tick_preserved quarantine_deadline={readyAt} generation={active.Baseline.SessionGeneration} known_retired_rejected");
        }
    }

    private static async Task CheckGenerationExhaustion(string directory, ILoggerFactory logs)
    {
        var spec = Spec("RECOVERY-EXHAUSTED");
        var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 0));
        await using var store = new RoomCheckpointStore(directory);
        await store.EnqueueDurableAsync(spec, simulation.CaptureCheckpoint(), new RoomAdmissionCheckpoint
        { Generations = new Dictionary<string, uint> { ["member"] = uint.MaxValue } });
        await using var registry = new RoomRegistry(logs, store);
        var actor = registry.Find(spec.RoomId)!;
        Check(!await actor.AttachAsync(new TestPeer(actor), Ticket(spec, "exhausted-fresh"), CancellationToken.None),
            "Session generation overflow wrapped into an old generation");
        Console.WriteLine("ADMISSION_RECOVERY_EXHAUSTION PASS uint_max_rejects_without_wrap");
    }

    // Clock-policy cases test the actor after authentication; the three restart
    // regressions above also exercise real HMAC verification with the wall clock.
    private static AdmissionClaims ClockClaims(RoomSpec spec, string ticket, TimeProvider clock) =>
        new(spec.RoomId, spec.RoomGeneration, "member", 0, "player", clock.GetUtcNow().ToUnixTimeSeconds() + 55, ticket);

    private sealed class ManualClock : TimeProvider
    {
        private long unixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Interlocked.Read(ref unixMs));
        public void Advance(TimeSpan elapsed) => Interlocked.Add(ref unixMs, (long)elapsed.TotalMilliseconds);
    }

    private static void Observe(bool condition, string message, List<string> failures)
    { if (!condition) failures.Add(message); }
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static async Task WaitFor(Func<bool> condition, string failure)
    {
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(5);
        Check(condition(), failure);
    }

    private sealed class TestPeer(RoomActor actor) : IRoomPeer
    {
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public Envelope? Baseline { get; private set; }
        public bool Admitted { get; private set; }
        public ConcurrentQueue<Envelope> Results { get; } = new();
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool SupportsLatestState => true;
        public bool SupportsCompactDeltas => true;
        public void MarkAdmitted() => Admitted = true;
        public bool Send(byte[] bytes)
        {
            var message = Envelope.Parser.ParseFrom(bytes);
            if (message.Baseline is not null) Baseline = message;
            if (message.InputResult is not null) Results.Enqueue(message);
            if (message.Baseline is null && message.Delta is null) return true;
            return actor.Receive(Id, new Envelope { ProtocolVersion = 1, RoomId = message.RoomId, RoomGeneration = message.RoomGeneration,
                SessionGeneration = message.SessionGeneration, SubscriptionGeneration = message.SubscriptionGeneration,
                BaselineId = message.BaselineId, Committed = new StateCommitted {
                    StateId = message.Baseline?.StateId ?? message.Delta!.StateId,
                    StateSha256 = message.Baseline?.StateSha256 ?? message.Delta!.StateSha256 } });
        }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
    }
}
