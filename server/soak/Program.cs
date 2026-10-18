using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Ball.Soak;

return await SoakRunner.Run(args);

internal static class SoakRunner
{
    public static async Task<int> Run(string[] arguments)
    {
        if (arguments is ["--check-configuration"]) { SoakConfigurationChecks.Run(); return 0; }
        SoakConfiguration configuration;
        try { configuration = SoakConfiguration.Parse(arguments); }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
        Directory.CreateDirectory(configuration.Output);
        using var evidence = new Evidence(configuration.Output);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, value) => { value.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancel;
        var host = new PrivateHost(configuration);
        var runClock = Stopwatch.StartNew();
        string runId = Guid.NewGuid().ToString("N");
        var rounds = new List<object>();
        object? denseSeed = null;
        JsonElement? finalRuntime = null;
        bool completed = false;
        double activeSeconds = 0, allReadySeconds = 0;
        var manifest = new { schemaVersion = 1, runId, scenario = configuration.Scenario, runScope = configuration.Scope,
            requested = new { configuration.Clients, configuration.Rounds, configuration.RoundSeconds, configuration.StartMass,
                mode = configuration.Mode, capacityPlayers = configuration.Players,
                rulesVersion = SoakConfiguration.RulesVersion, durationSeconds = SoakConfiguration.DurationSeconds,
                payload = configuration.Payload, workload = configuration.Workload, cameraAspect = configuration.CameraAspect,
                ownedPacking = configuration.OwnedPacking,
                unconnectedAiSlots = configuration.Players - configuration.Clients },
            platform = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            artifacts = Fingerprints(configuration),
            thresholds = new { cleanTickRatePer60Seconds = 24, recoverySeconds = 5, authorityRecoveryLagTicks = 8,
                reliableActionsExactlyOnce = true, rejectedControls = 0, rejectedSplits = 0,
                denseAtLeastBodies = configuration.MaximumBodies, denseMinimumCoverageFraction = .8,
                denseMinimumPostStepBirths = configuration.SeedBodies, denseAdditionalBodyThresholds = new[] { configuration.SeedBodies, configuration.MaximumBodies } },
            scopeNotes = "Private child host, selected free50/teams40 capacity, rules v2, shared UDP clients, no Unity/ADB/user service. Three 600s rounds retain production 720s simulation duration, not one 30-minute actor. Normal payload requests owned/action plus a steady camera bounds/zoom model at explicit aspect; not actual Unity presented-camera timing. Dense is synthetic starting layout plus real native runtime actions. No Android FPS/WAN/multi-host capacity claim." };
        await WriteJson(Path.Combine(configuration.Output, "manifest.json"), manifest);
        try
        {
            RoomSpec? preloaded = null;
            if (configuration.Dense) {
                preloaded = Spec(configuration, runId, 1);
                denseSeed = await DenseFixture.Write(host.CheckpointDirectory, configuration.Output, preloaded);
                evidence.Event("dense_seed", denseSeed);
            }
            await host.Start(cancellation.Token);
            evidence.Event("host_started", new { pid = host.Pid, endpoint = host.Endpoint, udpPort = host.UdpPort,
                identityScope = "Owned child PID; the runner never restarts or replaces this process" });
            for (int index = 1; index <= configuration.Rounds; index++)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                var result = await Round(configuration, host, evidence, runClock, preloaded ?? Spec(configuration, runId, index), index, cancellation.Token);
                rounds.Add(result.Report); activeSeconds += result.ActiveSeconds; allReadySeconds += result.AllReadySeconds;
                if (evidence.FailureCount != 0) break;
            }
            finalRuntime = await host.Metrics(cancellation.Token);
            if (host.RuntimeErrors != 0) evidence.Fail("private_host_runtime_error");
            completed = rounds.Count == configuration.Rounds && evidence.FailureCount == 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { evidence.Fail("cancelled_incomplete"); }
        catch (Exception error) { evidence.Fail("runner:" + error.GetType().Name + ":" + error.Message); }
        finally
        {
            Console.CancelKeyPress -= cancel;
            await host.DisposeAsync();
            evidence.Event("host_stopped", new { pid = host.Pid, exited = host.Stopped, exitCode = host.ExitCode, requestedStop = true });
        }
        bool fullSoak = configuration.FullSoakRequested && completed && activeSeconds >= 1800;
        var report = new { schemaVersion = 1, runId, scenario = configuration.Scenario, scope = configuration.Scope,
            passed = completed && evidence.FailureCount == 0, completed, fullThirtyMinuteSoakQualified = fullSoak,
            failures = evidence.Failures, failureCount = evidence.FailureCount,
            requested = new { clients = configuration.Clients, rounds = configuration.Rounds, roundSeconds = configuration.RoundSeconds,
                mode = configuration.Mode, capacityPlayers = configuration.Players,
                rulesVersion = SoakConfiguration.RulesVersion, durationSeconds = SoakConfiguration.DurationSeconds,
                payload = configuration.Payload, workload = configuration.Workload, cameraAspect = configuration.CameraAspect,
                ownedPacking = configuration.OwnedPacking },
            host = new { pid = host.Pid, bootId = runId + ":" + host.Pid, wallSeconds = host.WallSeconds, restarts = 0,
                identityScope = "Runner-observed owned child process identity, not the room creation-permit boot epoch" },
            duration = new { activeMeasurementSeconds = activeSeconds, transitionSeconds = Math.Max(0, host.WallSeconds - activeSeconds),
                allClientsReadySeconds = allReadySeconds, readyCoverageScope = "1Hz interval-weighted samples; all planned recovery intervals remain in the active duration" },
            samples = evidence.Samples, denseSeed, rounds, finalRuntime,
            artifactManifest = "manifest.json", rawSamples = "samples.jsonl", rawEvents = "events.jsonl",
            scopeNotes = "Artifact hashes identify this private host and harness only. They do not backdate verification of previously delivered APKs. Runtime histograms are bounded; JSONL contains all one-second windows, including startup/drain/recovery and fixture failures." };
        await WriteJson(Path.Combine(configuration.Output, "report.json"), report);
        Console.WriteLine("BALL_ROOM_SOAK " + (report.passed ? "PASS" : "FAIL") + " scope=" + configuration.Scope + " report=" + Path.Combine(configuration.Output, "report.json"));
        return report.passed ? 0 : 1;
    }

    private static RoomSpec Spec(SoakConfiguration configuration, string run, int index)
        => new("soak-request-" + run + "-" + index, "SOAK-" + run[..12] + "-" + index, (uint)index,
            configuration.Mode, configuration.Players, 2850, configuration.StartMass,
            Enumerable.Range(0, configuration.Clients).Select(slot => new MemberSpec("soak-" + run[..12] + "-" + index + "-" + slot, slot, "Soak " + slot)).ToArray(), false, 4364 + index, SoakConfiguration.DurationSeconds);

    private sealed record RoundResult(object Report, double ActiveSeconds, double AllReadySeconds);
    private static async Task<RoundResult> Round(SoakConfiguration configuration, PrivateHost host, Evidence evidence,
        Stopwatch runClock, RoomSpec spec, int index, CancellationToken cancellation)
    {
        var players = Enumerable.Range(0, configuration.Clients).Select(slot => new SoakParticipant(slot, host, spec, evidence,
            configuration, () => runClock.Elapsed.TotalSeconds, cancellation)).ToArray();
        JsonElement? start = null, end = null;
        JsonElement startStatus = default;
        double activeSeconds = 0, allReadySeconds = 0;
        bool deleted = false;
        try
        {
            await host.Provision(spec, cancellation);
            evidence.Event("round_provisioned", new { roundIndex = index, spec.RoomId, spec.RoomGeneration, spec.RequestId,
                restoredDenseSeed = configuration.Dense, creation = "positive prepare/provision; unique identity per round" });
            startStatus = await host.RoomStatus(spec, cancellation);
            evidence.Event("split_attempt_start_status", new { roundIndex = index, roomId = spec.RoomId, status = startStatus });
            foreach (var player in players) player.StartConnection();
            var join = Stopwatch.StartNew();
            Task<JsonElement>? joiningMetrics = null;
            JsonElement latest = default;
            double nextJoinSample = 0, lastJoinWritten = -1;
            while (join.Elapsed.TotalSeconds < 15)
            {
                cancellation.ThrowIfCancellationRequested();
                foreach (var player in players) { player.Pump(0); player.Drive(-1); }
                if (players.Any(player => player.Failed)) throw new InvalidOperationException("initial_client_join_failed");
                if (joiningMetrics is null && join.Elapsed.TotalSeconds >= nextJoinSample) joiningMetrics = host.Metrics(cancellation);
                if (joiningMetrics is { IsCompleted: true }) {
                    latest = await joiningMetrics; joiningMetrics = null; nextJoinSample = join.Elapsed.TotalSeconds + .2;
                    ObserveAuthority(players, latest, spec);
                    if (join.Elapsed.TotalSeconds - lastJoinWritten >= 1) {
                        RecordSample(evidence, host, runClock, spec, index, players, latest, 0, "joining", join.Elapsed.TotalSeconds, 0);
                        lastJoinWritten = join.Elapsed.TotalSeconds;
                    }
                    if (players.All(player => player.Ready) && CommittedPlayers(latest, spec) == configuration.Clients) break;
                }
                await Task.Delay(5, cancellation);
            }
            if (!players.All(player => player.Ready) || latest.ValueKind == JsonValueKind.Undefined || CommittedPlayers(latest, spec) != configuration.Clients)
                throw new TimeoutException("Requested-client baseline commit barrier was not reached");
            start = latest;
            var startRoom = Room(latest, spec);
            uint firstTick = Tick(startRoom), authorityTick = firstTick;
            if (configuration.Dense && Int(startRoom.GetProperty("authority").GetProperty("current"), "bodies") != configuration.SeedBodies)
                throw new InvalidOperationException("fixture_insufficient:seed_changed_before_synchronized_runtime_split");
            evidence.Event("round_commit_barrier", new { roundIndex = index, roomId = spec.RoomId, committedClients = configuration.Clients,
                sampleTick = firstTick, initialPostStepBodies = Int(startRoom.GetProperty("authority").GetProperty("current"), "bodies") });
            var active = Stopwatch.StartNew();
            RecordSample(evidence, host, runClock, spec, index, players, latest, 0, "active_start", 0, authorityTick);
            double nextSample = 0, lastSampleAt = 0, windowStarted = 0, nextReconnect = configuration.RoundSeconds < 25 ? 8 : 20;
            double nextShort = 5, nextLong = 12;
            int reconnectOrdinal = 0;
            uint windowTick = firstTick, previousDriverTick = players[0].Connection.Scene.ServerTick;
            bool denseWaveReleased = !configuration.Dense;
            Task<JsonElement>? sampleRequest = null;
            while (active.Elapsed.TotalSeconds < configuration.RoundSeconds)
            {
                cancellation.ThrowIfCancellationRequested();
                if (host.Exited) throw new IOException("Private host exited");
                double seconds = active.Elapsed.TotalSeconds;
                foreach (var player in players) player.Pump(authorityTick);
                if (!denseWaveReleased && seconds >= .6 && players[0].Connection.Scene.ServerTick != previousDriverTick) {
                    denseWaveReleased = true;
                    evidence.Event("dense_split_wave_released", new { roundIndex = index, seconds, lastObservedTick = players[0].Connection.Scene.ServerTick,
                        committedClients = configuration.Clients, scope = "One driver pass submits all requested native split events after an observed authority tick; actual applied ticks are recorded separately" });
                }
                previousDriverTick = players[0].Connection.Scene.ServerTick;
                if (seconds >= nextShort && nextShort < configuration.RoundSeconds - 5) { players[^1].BeginStall(1.5); nextShort += 120; }
                if (seconds >= nextLong && nextLong < configuration.RoundSeconds - 7) { players[^2].BeginStall(3.1); nextLong += 120; }
                if (seconds >= nextReconnect && nextReconnect < configuration.RoundSeconds - 5) {
                    players[((index - 1) * 20 + reconnectOrdinal++) % players.Length].BeginReconnect(); nextReconnect += 30;
                }
                foreach (var player in players) player.Drive(denseWaveReleased ? seconds : -1);
                if (players.Any(player => player.Failed) || evidence.FailureCount != 0) throw new InvalidOperationException("unexpected_client_or_measurement_failure");
                if (sampleRequest is null && seconds >= nextSample) { sampleRequest = host.Metrics(cancellation); nextSample = seconds + 1; }
                if (sampleRequest is { IsCompleted: true })
                {
                    latest = await sampleRequest; sampleRequest = null;
                    var room = Room(latest, spec); authorityTick = Tick(room);
                    ObserveAuthority(players, latest, spec);
                    double sampledAt = active.Elapsed.TotalSeconds, span = sampledAt - lastSampleAt;
                    if (players.All(player => player.Ready)) allReadySeconds += span;
                    if (lastSampleAt != 0 && span > 2.5) evidence.Fail("sample_gap_over_2_5_seconds");
                    lastSampleAt = sampledAt;
                    RecordSample(evidence, host, runClock, spec, index, players, latest, sampledAt, "active", sampledAt, authorityTick);
                    if (sampledAt - windowStarted >= 60) {
                        double rate = (authorityTick - windowTick) / (sampledAt - windowStarted);
                        evidence.Event("closed_window", new { roundIndex = index, startSeconds = windowStarted, endSeconds = sampledAt,
                            tickRate = rate, participants = players.Select(player => player.CloseWindow()).ToArray() });
                        if (rate < 24) evidence.Fail("authority_tick_rate_below_24_in_60s_window");
                        windowStarted = sampledAt; windowTick = authorityTick;
                    }
                }
                await Task.Delay(5, cancellation);
            }
            // Retain a request that was already in flight, then explicitly
            // request a fresh end snapshot. Never treat the old request as the
            // final authority boundary. Clients continue active input while it
            // completes; that real interval is included in activeSeconds.
            if (sampleRequest is not null) {
                while (!sampleRequest.IsCompleted) {
                    foreach (var player in players) { player.Pump(authorityTick); player.Drive(active.Elapsed.TotalSeconds); }
                    await Task.Delay(5, cancellation);
                }
                latest = await sampleRequest; authorityTick = Tick(Room(latest, spec));
                ObserveAuthority(players, latest, spec);
                RecordSample(evidence, host, runClock, spec, index, players, latest, active.Elapsed.TotalSeconds,
                    "active", active.Elapsed.TotalSeconds, authorityTick);
            }
            var finalRequest = host.Metrics(cancellation);
            while (!finalRequest.IsCompleted) {
                foreach (var player in players) { player.Pump(authorityTick); player.Drive(active.Elapsed.TotalSeconds); }
                await Task.Delay(5, cancellation);
            }
            end = await finalRequest; activeSeconds = active.Elapsed.TotalSeconds;
            var endRoom = Room(end.Value, spec); authorityTick = Tick(endRoom);
            ObserveAuthority(players, end.Value, spec);
            if (players.All(player => player.Ready)) allReadySeconds += Math.Max(0, activeSeconds - lastSampleAt);
            RecordSample(evidence, host, runClock, spec, index, players, end.Value, activeSeconds, "active_end", activeSeconds, authorityTick);
            double tickRate = (Tick(endRoom) - firstTick) / activeSeconds;
            if (tickRate < 24) evidence.Fail("authority_tick_rate_below_24_round");
            evidence.Event("closed_window", new { roundIndex = index, startSeconds = windowStarted, endSeconds = activeSeconds,
                partial = true, participants = players.Select(player => player.CloseWindow()).ToArray() });
            foreach (var player in players) player.BeginFinalStop();
            var drain = Stopwatch.StartNew();
            Task<JsonElement>? drainRequest = null; double nextDrainSample = 0;
            do {
                foreach (var player in players) { player.Pump(authorityTick); player.Drive(activeSeconds, true); }
                if (drainRequest is null && drain.Elapsed.TotalSeconds >= nextDrainSample) drainRequest = host.Metrics(cancellation);
                if (drainRequest is { IsCompleted: true }) {
                    latest = await drainRequest; drainRequest = null; nextDrainSample = drain.Elapsed.TotalSeconds + 1;
                    authorityTick = Tick(Room(latest, spec));
                    ObserveAuthority(players, latest, spec);
                    RecordSample(evidence, host, runClock, spec, index, players, latest, activeSeconds,
                        "draining", drain.Elapsed.TotalSeconds, authorityTick);
                }
                await Task.Delay(5, cancellation);
            } while (drain.Elapsed.TotalSeconds < 5 && players.Any(player => player.Connection.InFlightInputCount != 0 ||
                player.Connection.PendingSplitActionCount != 0 || player.FinalStopSequence == 0));
            if (drainRequest is not null) {
                latest = await drainRequest;
                ObserveAuthority(players, latest, spec);
                RecordSample(evidence, host, runClock, spec, index, players, latest, activeSeconds,
                    "draining", drain.Elapsed.TotalSeconds, Tick(Room(latest, spec)));
            }
            foreach (var player in players) if (player.FinalStopSequence == 0 || player.Connection.InFlightInputCount != 0 || player.Connection.PendingSplitActionCount != 0)
                evidence.Fail("final_stop_or_action_drain_incomplete:slot=" + player.Slot);
            foreach (var player in players)
            {
                if (player.Statistics.SplitRequested != player.Statistics.SplitSubmitted || player.Statistics.SplitSubmitted != player.Statistics.SplitProcessed)
                    evidence.Fail("unaccounted_reliable_split:slot=" + player.Slot);
                if (player.Statistics.ControlProcessed < configuration.RoundSeconds * 8 || player.Statistics.ControlRejected != 0 || player.Statistics.SplitRejected != 0)
                    evidence.Fail("continuous_control_or_split_rejection:slot=" + player.Slot);
                if (player.Statistics.StopProcessed == 0 || configuration.MixedActions && player.Statistics.FeedSubmitted == 0)
                    evidence.Fail("stop_or_feed_phase_missing:slot=" + player.Slot);
                if (configuration.NormalPayload && player.Statistics.CameraControls == 0) evidence.Fail("normal_camera_payload_missing:slot=" + player.Slot);
            }
            var endStatus = await host.RoomStatus(spec, cancellation);
            long selectedSplitAttempts = endStatus.GetProperty("splitActions").GetInt64()-startStatus.GetProperty("splitActions").GetInt64();
            long submittedSplitAttempts = players.Sum(player=>player.Statistics.SplitSubmitted);
            bool splitAttemptsMatched = selectedSplitAttempts == submittedSplitAttempts;
            evidence.Event("split_attempt_end_status", new { roundIndex = index, roomId = spec.RoomId, status = endStatus,
                selectedSplitAttempts, submittedSplitAttempts, matched = splitAttemptsMatched });
            if (!splitAttemptsMatched) evidence.Fail("authority_selected_split_attempt_count_mismatch");
            object? density = null;
            if (configuration.Dense)
            {
                density = DenseCoverage(startRoom, endRoom, activeSeconds, configuration);
                double coverage = CoverageWall(endRoom, configuration.MaximumBodies) - CoverageWall(startRoom, configuration.MaximumBodies);
                long births = Transition(endRoom, "bodyBorn") - Transition(startRoom, "bodyBorn");
                if (!denseWaveReleased || births < configuration.SeedBodies || coverage / (activeSeconds * 1000) < .8)
                    evidence.Fail("fixture_insufficient:dense_birth_or_full_16_body_per_owner_time_coverage");
            }
            return new RoundResult(new { roundIndex = index, roomId = spec.RoomId, generation = spec.RoomGeneration, requestId = spec.RequestId,
                mode = spec.Mode, capacityPlayers = spec.Players,
                activeSeconds, firstTick, lastTick = Tick(endRoom), tickRate, allClientsReadySeconds = allReadySeconds, density,
                startRuntime = start, endRuntime = end,
                perClient = players.Select(player => new { slot = player.Slot, metrics = player.Statistics.Snapshot(), finalStopSequence = player.FinalStopSequence }).ToArray(),
                splitAttemptEvidence = new { startStatus, endStatus, selectedSplitAttempts, submittedSplitAttempts, matched = splitAttemptsMatched,
                    scope = "Actor-selected split command attempts after FIFO/sequence deduplication, independent of mass/native child birth; paired with strict per-session submitted/result sequence checks. Not a count of successful physical splits." },
                initialBarrierCommitted = configuration.Clients, baselineDurationRemainsProductionSeconds = SoakConfiguration.DurationSeconds,
                deletionScope = "finally awaits strict DELETE before next round" }, activeSeconds, allReadySeconds);
        }
        finally
        {
            foreach (var player in players) player.Dispose();
            try { await host.Delete(spec, CancellationToken.None); deleted = true; }
            catch (Exception error) { evidence.Fail("round_delete:" + error.GetType().Name); }
            JsonElement? afterDelete = null;
            try {
                var cleanup = Stopwatch.StartNew(); double nextCleanupSample = 0;
                do {
                    afterDelete = await host.Metrics(CancellationToken.None);
                    bool remaining = afterDelete.Value.GetProperty("rooms").EnumerateArray().Any(value => value.GetProperty("roomId").GetString() == spec.RoomId) ||
                        afterDelete.Value.GetProperty("transport").GetProperty("activePeers").EnumerateArray().Any(value => value.GetProperty("roomId").GetString() == spec.RoomId);
                    if (cleanup.Elapsed.TotalSeconds >= nextCleanupSample || !remaining) {
                        RecordSample(evidence, host, runClock, spec, index, players, afterDelete.Value, activeSeconds,
                            "deleted", cleanup.Elapsed.TotalSeconds, 0);
                        nextCleanupSample = cleanup.Elapsed.TotalSeconds + 1;
                    }
                    if (!remaining) break;
                    if (cleanup.Elapsed.TotalSeconds >= 3) { evidence.Fail("room_or_peer_remained_after_delete"); break; }
                    await Task.Delay(50);
                } while (true);
            } catch (Exception error) { evidence.Fail("cleanup_metrics:" + error.GetType().Name); }
            evidence.Event("round_cleanup", new { roundIndex = index, roomId = spec.RoomId, roomGeneration = spec.RoomGeneration, deleted, runtime = afterDelete });
        }
    }

    private static void RecordSample(Evidence evidence, PrivateHost host, Stopwatch runClock, RoomSpec spec, int index,
        SoakParticipant[] players, JsonElement runtime, double roundSeconds, string phase, double phaseSeconds, uint authorityTick)
        => evidence.Sample(new { schemaVersion = 1, kind = "sample", roundIndex = index, roomId = spec.RoomId, roomGeneration = spec.RoomGeneration,
            wallSeconds = runClock.Elapsed.TotalSeconds, roundSeconds, phase, phaseSeconds, hostPid = host.Pid,
            clients = new { requested = players.Length, ready = players.Count(player => player.Ready),
                connected = players.Count(player => player.Connected), reconnecting = players.Count(player => player.Reconnecting),
                stalled = players.Count(player => player.Stalled) },
            server = runtime, participants = players.Select(player => player.Sample(authorityTick)).ToArray() });

    private static void ObserveAuthority(SoakParticipant[] players, JsonElement runtime, RoomSpec spec)
    { uint tick = Tick(Room(runtime, spec)); foreach (var player in players) player.ObserveAuthority(tick); }

    private static object DenseCoverage(JsonElement start, JsonElement end, double seconds, SoakConfiguration configuration)
        => new { seedBodies = Int(start.GetProperty("authority").GetProperty("current"), "bodies"),
            postStepBodyBorn = Transition(end, "bodyBorn") - Transition(start, "bodyBorn"),
            postStepFeedBorn = Transition(end, "feedBorn") - Transition(start, "feedBorn"),
            targetBodies = configuration.MaximumBodies, requiredWallCoverage = .8,
            thresholds = new[] { configuration.SeedBodies, configuration.MaximumBodies }.Select(threshold => new { atLeastBodies = threshold,
                ticks = CoverageTicks(end, threshold) - CoverageTicks(start, threshold),
                wallMillis = CoverageWall(end, threshold) - CoverageWall(start, threshold),
                fraction = (CoverageWall(end, threshold) - CoverageWall(start, threshold)) / (seconds * 1000),
                longestConsecutiveTicks = Coverage(end, threshold).GetProperty("longestConsecutiveTicks").GetInt64(),
                longestConsecutiveWallMillis = Coverage(end, threshold).GetProperty("longestConsecutiveWallMillis").GetDouble() }).ToArray(),
            scope = "Adjacent postStep identity and coverage samples, not every physical spawn/remove instruction. Seed is excluded by start/end counter deltas; no peak-only acceptance." };
    private static JsonElement Coverage(JsonElement room, int threshold)
    {
        foreach (var value in room.GetProperty("authority").GetProperty("coverage").EnumerateArray())
            if (Int(value, "atLeastBodies") == threshold) return value;
        throw new InvalidOperationException("Authoritative per-tick coverage missing for required body threshold " + threshold);
    }
    private static double CoverageWall(JsonElement room, int threshold) => Coverage(room, threshold).GetProperty("wallMillis").GetDouble();
    private static long CoverageTicks(JsonElement room, int threshold) => Coverage(room, threshold).GetProperty("ticks").GetInt64();
    private static long Transition(JsonElement room, string name) => room.GetProperty("authority").GetProperty("transitions").GetProperty(name).GetInt64();
    private static int Int(JsonElement value, string field) => value.GetProperty(field).GetInt32();
    private static uint Tick(JsonElement room) => room.GetProperty("sampleTick").GetUInt32();
    private static JsonElement Room(JsonElement metrics, RoomSpec spec)
        => metrics.GetProperty("rooms").EnumerateArray().Single(value => value.GetProperty("roomId").GetString() == spec.RoomId && value.GetProperty("roomGeneration").GetUInt32() == spec.RoomGeneration);
    private static int CommittedPlayers(JsonElement metrics, RoomSpec spec)
        => metrics.GetProperty("transport").GetProperty("activePeers").EnumerateArray().Count(value => value.GetProperty("roomId").GetString() == spec.RoomId &&
            value.GetProperty("roomGeneration").GetUInt32() == spec.RoomGeneration && value.GetProperty("role").GetString() == "player" && value.GetProperty("firstCommitted").GetBoolean());
    private static object Fingerprints(SoakConfiguration configuration)
    {
        var files = new Dictionary<string, string> { ["selectedRoomHost"] = configuration.HostDll,
            ["harness"] = Assembly.GetExecutingAssembly().Location, ["client"] = typeof(RoomConnection).Assembly.Location,
            ["domain"] = typeof(MatchSimulation).Assembly.Location, ["protocol"] = typeof(Envelope).Assembly.Location };
        foreach (string name in new[] { "Ball.Domain.dll", "Ball.Protocol.dll" }) {
            string path = Path.Combine(Path.GetDirectoryName(configuration.HostDll)!, name);
            if (File.Exists(path)) files["hostDependency:" + name] = path;
        }
        return files.Select(pair => new { role = pair.Key, path = pair.Value,
            bytes = new FileInfo(pair.Value).Length, sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pair.Value))).ToLowerInvariant() }).ToArray();
    }
    private static Task WriteJson(string path, object value)
        => File.WriteAllTextAsync(path, JsonSerializer.Serialize(value, new JsonSerializerOptions(SoakConfiguration.Json) { WriteIndented = true }));
}
