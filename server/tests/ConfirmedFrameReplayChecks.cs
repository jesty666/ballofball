using Ball.Domain;
using Ball.RoomServer;
using System.Diagnostics;
using System.Text.Json;

public static class ConfirmedFrameReplayChecks
{
    private const uint Epoch = 73, Baseline = 1;
    public static void Run()
    {
        CheckConfigurationAndBaseline();
        CheckFullStateHashAndRandomReset();
        CheckContinuousReplay();
        CheckGapsAndOwnership();
        CheckHashFailureAndAtomicBaseline();
        CheckBoundedLog();
        CheckReviewBoundaries();
        MeasureLargeMap();
        Console.WriteLine("CONFIRMED_FRAME_REPLAY_CHECKS PASS custom_CSharp_only same_runtime_AI full_physics_hash no_Unity_no_transport");
    }
    private static void CheckConfigurationAndBaseline()
    {
        var roster = new SceneRoster(new[] {
            new PlayerRecord(101, 1, 4, 90, 90, 100), new PlayerRecord(205, 1, 9, 130, 130, 200)
        }, new[] { new BallRecord(71, 101, 90, 90, 100), new BallRecord(85, 205, 130, 130, 200) });
        var configurations = new[] {
            new MatchConfig(GameMode.Free, seed: 111, players: 4, foodCount: 16),
            new MatchConfig(GameMode.Teams, seed: 112, players: 4, foodCount: 16), // Default single team must rebuild with null.
            new MatchConfig(GameMode.Teams, seed: 113, players: 4, foodCount: 16, teamIds: new[] { 7, 7, 19, 19 }),
            new MatchConfig(GameMode.Teams, seed: 114, foodCount: 16, sceneRoster: roster),
            new MatchConfig(GameMode.Teams, seed: 115, players: 50, foodCount: 16, allowLegacyTeamCapacity: true)
        };
        foreach (var config in configurations)
        {
            var source = new MatchSimulation(config);
            for (int i = 0; i < 7; i++) source.Step(Commands(config.Players, i));
            var baseline = SimulationBaseline.Capture(source, Epoch, Baseline);
            byte[] bytes = baseline.Encode();
            var decoded = SimulationBaseline.Decode(bytes); var restored = decoded.Restore();
            EqualHash(source, restored, "configuration baseline");
            Check(SimulationStateCodec.ConfigurationFingerprint(config).SequenceEqual(decoded.ConfigurationFingerprint), "Configuration fingerprint mismatch");
            Check(restored.Config.SceneRoster?.Players[0].Id == config.SceneRoster?.Players[0].Id, "SceneRoster identity was lost");
            bytes[0] ^= 1;
            EqualHash(source, baseline.Restore(), "encoded baseline ownership");
        }
        var one = configurations[0]; var other = new MatchConfig(GameMode.Free, seed: one.Seed + 1, players: 4, foodCount: 16);
        Check(!SimulationStateCodec.ConfigurationFingerprint(one).SequenceEqual(SimulationStateCodec.ConfigurationFingerprint(other)), "Seed is missing from configuration fingerprint");
        var terminal = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 117, duration: .12f, players: 3, foodCount: 16));
        using (var terminalRecorder = new SimulationFrameRecorder(terminal, Epoch, Baseline))
        using (var terminalReplay = new ConfirmedSimulationReplay(Epoch))
        {
            terminalReplay.InstallBaseline(terminalRecorder.CaptureBaseline());
            while (terminal.Phase == MatchPhase.Playing)
                Check(terminalReplay.Receive(terminalRecorder.Step(new PlayerCommand[3])).Disposition == SimulationReplayDisposition.Applied, "Terminal frame did not replay");
            EqualHash(terminal, SimulationBaseline.Decode(terminalRecorder.CaptureBaseline().Encode()).Restore(), "finished result baseline");
            Check(terminalReplay.Simulation.Result != null && terminalReplay.Simulation.Phase == MatchPhase.Finished, "Terminal replay lost final physics result");
        }
        Console.WriteLine("CONFIRMED_BASELINE_CONFIG PASS cases=" + configurations.Length + " default_single_team custom_teams scene_roster legacy_capacity immutable_bytes");
    }
    private static void CheckFullStateHashAndRandomReset()
    {
        var config = new MatchConfig(GameMode.Free, seed: 921, players: 4, foodCount: 512);
        var source = new MatchSimulation(config);
        for (int i = 0; i < 30; i++) source.Step(Commands(config.Players, i));
        using var cached = new ReplayStateHasher();
        byte[] original = cached.Hash(source);
        var changedHistory = source.CaptureCheckpoint();
        Check(changedHistory.RandomOperations.Length > 1024, "RNG digest fixture did not cross a complete block");
        changedHistory.RandomOperations[0] ^= 1;
        source.RestoreCheckpoint(changedHistory);
        byte[] changed = cached.Hash(source);
        using (var fresh = new ReplayStateHasher()) Check(changed.SequenceEqual(fresh.Hash(source)), "Same-instance same-count RNG restore reused a stale digest");
        Check(!original.SequenceEqual(changed), "RNG operation history is absent from complete physics hash");

        var mutations = new (string Name, Action<MatchSimulationCheckpoint> Change)[] {
            ("last velocity", c => c.Bodies[0].LastVelocity.X += .03125f),
            ("steering", c => c.Bodies[0].Steering.Y += .03125f),
            ("previous position", c => c.Bodies[0].Previous.X += .03125f),
            ("impulse", c => c.Bodies[0].Impulse.X += .03125f),
            ("merge deadline", c => c.Bodies[0].MergeAt += .04f),
            ("pellet spawn tick", c => c.Pellets[0].SpawnTick++),
            ("virus previous", c => c.VirusPrevious[0].X += .03125f),
            ("directions", c => c.Directions[0].X += .03125f),
            ("centers", c => c.Centers[0].Y += .03125f),
            ("movement targets", c => c.MovementTargets[0].Y += .03125f),
            ("human mask", c => c.HumanControlled[1] = !c.HumanControlled[1]),
            ("feed timer", c => c.FeedAt[0] += .04f),
            ("respawn timer", c => c.RespawnAt[0] += .04f),
            ("protection timer", c => c.ProtectionUntil[0] += .04f),
            ("AI target", c => c.AITargets[0] = c.AITargets[0] == -1 ? 1 : -1),
            ("AI target life", c => c.AITargetGenerations[0]++),
            ("AI cooldown", c => c.AIActionAt[0] += .04f),
            ("AI intent", c => c.AIIntents[0] = (BotIntent)(((int)c.AIIntents[0] + 1) % 6)),
            ("AI split counter", c => c.AISplitActions++),
            ("AI support counter", c => c.AISupportFeeds++),
            ("private statistics", c => c.PlayerAliveTicks[0]++),
            ("RNG prefix", c => c.RandomOperations[0] ^= 1)
        };
        foreach (var (name, mutate) in mutations)
        {
            var checkpoint = source.CaptureCheckpoint();
            byte[] before = cached.Hash(config, checkpoint); mutate(checkpoint);
            Check(!before.SequenceEqual(cached.Hash(config, checkpoint)), "Full physics hash omitted " + name);
        }
        using (var full = new ReplayStateHasher())
            Check(full.Hash(source).SequenceEqual(full.Hash(config, source.CaptureCheckpoint())), "Live and checkpoint canonical field orders differ");
        Console.WriteLine("CONFIRMED_PHYSICS_HASH PASS private_mutations=" + mutations.Length + " same_count_rng_restore_invalidation");
    }
    private static void CheckContinuousReplay()
    {
        var config = new MatchConfig(GameMode.Free, seed: 973, players: 4, foodCount: 16, playerStartMass: 100, uniformStartMass: true);
        var source = new MatchSimulation(config);
        source.SetHumanControlled(2, true); source.SetHumanControlled(3, true); Array.Clear(source.VirusActive);
        Place(source, 0, 100, new V2(15, 15)); Place(source, 1, 1000, new V2(100, 100), new V2(3, 0));
        Place(source, 2, 100, new V2(115, 100)); Place(source, 3, 100, new V2(116.5f, 100));
        source.Step(new PlayerCommand[config.Players]);
        Check(source.AISplitActions > 0, "Replay fixture did not execute a real bot split");
        using var recorder = new SimulationFrameRecorder(source, Epoch, Baseline);
        using var replay = new ConfirmedSimulationReplay(Epoch, maxRecoveryFrames: 31);
        replay.InstallBaseline(recorder.CaptureBaseline());
        long encodedBytes = 0;
        for (int i = 0; i < 600; i++)
        {
            if (i == 70) source.SetHumanControlled(2, false);
            if (i == 140) source.SetHumanControlled(2, true);
            var selected = Commands(config.Players, i);
            var ids = new SimulationInputIdentity[config.Players]; ids[0] = new(4, (uint)i + 1, selected[0].Split ? (uint)i + 1 : 0);
            var frame = recorder.Step(selected, ids); encodedBytes += frame.EncodedLength;
            var decoded = SimulationFrame.Decode(frame.Encode());
            var result = replay.Receive(decoded);
            Check(result.Disposition == SimulationReplayDisposition.Applied && result.AppliedFrames == 1, "Continuous replay did not apply one frame");
            Check(replay.ConfirmedTick == source.Tick, "Replay ACK advanced incorrectly");
            EqualHash(source, replay.Simulation, "continuous tick " + source.Tick);
        }
        Console.WriteLine("CONFIRMED_CONTINUOUS PASS frames=600 real_AI_split mask_switches=2 anchor_rotation=31 encoded_bytes=" + encodedBytes);
    }
    private static void CheckGapsAndOwnership()
    {
        var source = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 222, players: 3, foodCount: 16));
        using var recorder = new SimulationFrameRecorder(source, Epoch, Baseline);
        var baseline = recorder.CaptureBaseline();
        var selected = Commands(3, 2); var identities = new SimulationInputIdentity[3]; identities[0] = new(9, 3, 1);
        var selection = recorder.Begin(selected, identities); source.Step(selected); var first = recorder.Complete(selection);
        selected[0].Direction.X = 99; identities[0] = default;
        var frames = new List<SimulationFrame> { first };
        for (int i = 0; i < 5; i++) frames.Add(recorder.Step(Commands(3, i + 3)));
        using var replay = new ConfirmedSimulationReplay(Epoch, maxPendingFrames: 8);
        replay.InstallBaseline(baseline);
        Check(replay.Receive(frames[2]).Disposition == SimulationReplayDisposition.BufferedGap && replay.ConfirmedTick == 0, "Missing frame advanced simulation");
        Check(replay.MissingFromTick == 1 && replay.MissingThroughTick == 2, "Wrong gap request range");
        Check(replay.Receive(frames[2]).Disposition == SimulationReplayDisposition.Duplicate && replay.PendingFrames == 1, "Buffered duplicate expanded queue");
        Check(replay.Receive(frames[0]).AppliedFrames == 1 && replay.ConfirmedTick == 1, "Contiguous prefix was not applied");
        Check(replay.Receive(frames[1]).AppliedFrames == 2 && replay.ConfirmedTick == 3, "Out-of-order suffix was not drained after repair");
        Check(replay.Receive(frames[0]).Disposition == SimulationReplayDisposition.Duplicate, "Applied duplicate was replayed");
        Check(frames[0].Command(0).Direction.X != 99 && frames[0].InputIdentity(0).SessionGeneration == 9, "Frame retained caller-owned command arrays");
        byte[] encoded = frames[0].Encode(); encoded[^1] ^= 1;
        byte[] hash = frames[0].AfterHash; hash[0] ^= 1;
        Check(replay.Receive(frames[0]).Disposition == SimulationReplayDisposition.Duplicate, "Encoded/hash getters exposed mutable frame storage");
        Check(replay.Receive(Copy(frames[3], epoch: Epoch - 1)).Disposition == SimulationReplayDisposition.WrongIdentity && replay.ConfirmedTick == 3, "Old epoch advanced replay");
        Check(replay.Receive(Copy(frames[3], baseline: 2)).Disposition == SimulationReplayDisposition.WrongIdentity, "Wrong baseline advanced replay");
        using var overflowing = new ConfirmedSimulationReplay(Epoch, maxPendingFrames: 1, maxPendingBytes: frames[1].EncodedLength);
        overflowing.InstallBaseline(baseline);
        Check(overflowing.Receive(frames[1]).Disposition == SimulationReplayDisposition.BufferedGap, "Bounded gap fixture did not queue");
        Check(overflowing.Receive(frames[2]).Disposition == SimulationReplayDisposition.LimitExceeded && overflowing.ConfirmedTick == 0 &&
            overflowing.PendingFrames == 0 && overflowing.NeedsBaseline, "Overflow advanced or retained unbounded frames");
        using var byteLimited = new ConfirmedSimulationReplay(Epoch, maxPendingFrames: 8, maxPendingBytes: frames[1].EncodedLength - 1);
        byteLimited.InstallBaseline(baseline);
        Check(byteLimited.Receive(frames[1]).Disposition == SimulationReplayDisposition.LimitExceeded && byteLimited.ConfirmedTick == 0, "Pending byte limit was not enforced");
        Console.WriteLine("CONFIRMED_GAP_FENCING PASS no_gap_advance reordered_repair duplicate old_epoch old_baseline count_and_byte_overflow command_ownership");
    }
    private static void CheckHashFailureAndAtomicBaseline()
    {
        var source = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 333, players: 3, foodCount: 16));
        using var recorder = new SimulationFrameRecorder(source, Epoch, Baseline);
        var baseline = recorder.CaptureBaseline();
        var first = recorder.Step(Commands(3, 1)); var second = recorder.Step(Commands(3, 2));
        using var replay = new ConfirmedSimulationReplay(Epoch);
        replay.InstallBaseline(baseline); replay.Receive(first);
        byte[] confirmed = replay.PhysicsHash;
        byte[] badHash = second.AfterHash; badHash[0] ^= 1;
        Check(replay.Receive(Copy(second, after: badHash)).Disposition == SimulationReplayDisposition.HashMismatch && replay.ConfirmedTick == 1,
            "Diverged simulation was acknowledged");
        Check(confirmed.SequenceEqual(replay.PhysicsHash), "Hash failure changed confirmed digest");
        using (var fresh = new ReplayStateHasher()) Check(confirmed.SequenceEqual(fresh.Hash(replay.Simulation)), "Hash failure left mutated physics visible");
        recorder.ChangeBaseline(2); var newBaseline = recorder.CaptureBaseline();
        byte[] truncated = newBaseline.Encode()[..^1];
        bool rejected = false;
        try { replay.InstallBaseline(truncated); } catch (Exception e) when (e is ArgumentException or InvalidDataException) { rejected = true; }
        Check(rejected && replay.ConfirmedTick == 1 && confirmed.SequenceEqual(replay.PhysicsHash), "Malformed baseline partially replaced live world");
        byte[] corrupt = newBaseline.Encode(); corrupt[^1] = 3;
        rejected = false;
        try { replay.InstallBaseline(corrupt); } catch (Exception e) when (e is ArgumentException or InvalidDataException) { rejected = true; }
        Check(rejected && replay.BaselineId == 1 && replay.ConfirmedTick == 1, "Invalid baseline statistics marker was accepted");
        var rng = source.CaptureCheckpoint().RandomOperations;
        var needle = new byte[rng.Length + 4]; BitConverter.GetBytes(rng.Length).CopyTo(needle, 0); rng.CopyTo(needle, 4);
        corrupt = newBaseline.Encode(); int randomOffset = FindUnique(corrupt, needle) + 4;
        corrupt[randomOffset] = 2;
        rejected = false;
        try { replay.InstallBaseline(corrupt); } catch (Exception e) when (e is ArgumentException or InvalidDataException) { rejected = true; }
        Check(rejected && replay.ConfirmedTick == 1 && confirmed.SequenceEqual(replay.PhysicsHash), "Unknown RNG operation partially replaced live world");
        corrupt = newBaseline.Encode(); int stateStart = FindUnique(corrupt, newBaseline.PhysicsHash) + 32;
        corrupt[stateStart + 20] ^= 1; // Valid finite Peak bits, wrong encoded full-state hash.
        rejected = false;
        try { replay.InstallBaseline(corrupt); } catch (Exception e) when (e is ArgumentException or InvalidDataException) { rejected = true; }
        Check(rejected && replay.ConfirmedTick == 1, "A validly encoded but hash-corrupt physics baseline was accepted");
        corrupt = newBaseline.Encode(); BitConverter.GetBytes(int.MaxValue).CopyTo(corrupt, stateStart + 32);
        rejected = false;
        try { replay.InstallBaseline(corrupt); } catch (Exception e) when (e is ArgumentException or InvalidDataException) { rejected = true; }
        Check(rejected && replay.ConfirmedTick == 1, "Unbounded baseline array length was accepted");
        Check(replay.InstallBaseline(newBaseline) && replay.ConfirmedTick == 2 && !replay.NeedsBaseline, "Fresh baseline did not recover shadow");
        Check(!replay.InstallBaseline(baseline) && replay.ConfirmedTick == 2, "Old baseline rolled the cursor backwards");
        Console.WriteLine("CONFIRMED_ATOMIC_RECOVERY PASS post_hash_rollback unknown_rng hash_corruption array_limit malformed_and_old_baselines_rejected fresh_baseline_recovers");
    }
    private static void CheckReviewBoundaries()
    {
        var config = new MatchConfig(GameMode.Free, seed: 512, players: 3, foodCount: 16);
        var source = new MatchSimulation(config);
        using var recorder = new SimulationFrameRecorder(source, Epoch, Baseline);
        var original = recorder.CaptureBaseline();
        using var replay = new ConfirmedSimulationReplay(Epoch, maxRecoveryFrames: 1);
        replay.InstallBaseline(original);
        var commands = new PlayerCommand[3]; commands[0].Direction = new V2(1, 0);
        Check(replay.Receive(recorder.Step(commands)).Disposition == SimulationReplayDisposition.Applied, "Boundary setup did not apply");
        source.SetHumanControlled(0, false); source.SetHumanControlled(0, true);
        commands[0] = new PlayerCommand { KeepLastDirection = true };
        var reset = recorder.Step(commands);
        Check(reset.ControlDirectionReset(0) && reset.HumanControlled(0), "Same-frame reconnect steering reset was not captured");
        Check(replay.Receive(SimulationFrame.Decode(reset.Encode())).Disposition == SimulationReplayDisposition.Applied,
            "Same-frame detach/reattach final mask lost steering reset");
        EqualHash(source, replay.Simulation, "same-frame reconnect");
        Check(!replay.InstallBaseline(SimulationBaseline.Capture(original.Restore(), Epoch, 2)) && replay.ConfirmedTick == 2,
            "New baseline ID rolled confirmed tick backward");
        var incompatible = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 999, players: 3, foodCount: 16));
        incompatible.Step(new PlayerCommand[3]); incompatible.Step(new PlayerCommand[3]);
        Check(!replay.InstallBaseline(SimulationBaseline.Capture(incompatible, Epoch, 2)) && replay.ConfirmedTick == 2,
            "New baseline ID changed configuration within the same epoch");
        byte[] confirmed = replay.PhysicsHash;
        replay.Simulation.Bodies[0].LastVelocity.Y += .125f; // Intentional public-world fault injection.
        var next = recorder.Step(commands);
        Check(replay.Receive(next).Disposition == SimulationReplayDisposition.HashMismatch && replay.NeedsBaseline && replay.ConfirmedTick == 2,
            "Injected drift advanced ACK");
        using (var hash = new ReplayStateHasher())
            Check(hash.Hash(replay.Simulation).SequenceEqual(confirmed), "Anchor rotation captured unvalidated drift");

        var changed = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 513, players: 3, foodCount: 16));
        using var recorder2 = new SimulationFrameRecorder(changed, Epoch, Baseline);
        changed.Config.PlayerIds[0] = 83;
        bool rejected = false;
        try { recorder2.Step(new PlayerCommand[3]); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected && changed.Tick == 0, "Mutable config drift was published or advanced by recorder.Step");
        changed.Config.PlayerIds[0] = 0;
        var pending = recorder2.Begin(new PlayerCommand[3]); changed.Step(new PlayerCommand[3]); changed.SetHumanControlled(1, true);
        rejected = false;
        try { recorder2.Complete(pending); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "Ownership mutation inside a selected step was published");
        var signedZero = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 514, players: 3, foodCount: 16));
        var signedCheckpoint = signedZero.CaptureCheckpoint();
        signedCheckpoint.Directions[0] = new V2(BitConverter.Int32BitsToSingle(unchecked((int)0x80000000)), 0);
        signedZero.RestoreCheckpoint(signedCheckpoint);
        using (var signedRecorder = new SimulationFrameRecorder(signedZero, Epoch, Baseline))
        using (var signedReplay = new ConfirmedSimulationReplay(Epoch))
        {
            signedReplay.InstallBaseline(signedRecorder.CaptureBaseline());
            signedZero.SetHumanControlled(0, false); signedZero.SetHumanControlled(0, true);
            var signedFrame = signedRecorder.Step(new[] { new PlayerCommand { KeepLastDirection = true }, default, default });
            Check(signedFrame.ControlDirectionReset(0) && signedReplay.Receive(signedFrame).Disposition == SimulationReplayDisposition.Applied,
                "IEEE negative-zero steering clear was not preserved in canonical replay");
        }
        Console.WriteLine("CONFIRMED_REVIEW_BOUNDARIES PASS new_id_old_tick config_epoch_drift same_frame_reconnect explicit_control_reset validated_anchor config_and_mask_TOCTOU_guard IEEE_signed_zero");
    }
    private static void CheckBoundedLog()
    {
        var source = new MatchSimulation(new MatchConfig(GameMode.Free, seed: 444, players: 3, foodCount: 16));
        using var recorder = new SimulationFrameRecorder(source, Epoch, Baseline);
        var all = new List<SimulationFrame>();
        for (int i = 0; i < 6; i++) all.Add(recorder.Step(Commands(3, i)));
        var log = new ConfirmedFrameLog(Epoch, Baseline, 0, maxFrames: 3, maxBytes: all[0].EncodedLength * 2);
        foreach (var frame in all) Check(log.Append(frame), "Frame log rejected bounded ordinary frame");
        Check(log.Count == 2 && log.RetainedBytes <= all[0].EncodedLength * 2 && log.FirstTick == 5, "Frame log violated frame/byte bound");
        Check(log.Read(Epoch, Baseline, 1, 2).Status == ConfirmedFrameRangeStatus.MissingPrefix, "Evicted log prefix was returned");
        var range = log.Read(Epoch, Baseline, 5, 2);
        Check(range.Status == ConfirmedFrameRangeStatus.Available && range.Frames.Count == 2 && range.NextTick == 7, "Log gap range is incomplete");
        Check(log.Read(Epoch, Baseline, 5).Frames.Count == 2, "Default range count did not respect a smaller log capacity");
        byte[] copy = range.Frames[0].Encode(); copy[0] = 0;
        Check(log.Read(Epoch, Baseline, 5, 2).Frames[0].AfterTick == 5, "Log returned mutable storage");
        Check(log.Append(all[^1]) && log.Count == 2, "Log duplicate was retained twice");
        var one = new ConfirmedFrameLog(Epoch, Baseline, 0, maxFrames: 1, maxBytes: all[0].EncodedLength - 1);
        Check(!one.Append(all[0]) && one.LastTick == 0 && one.RetainedBytes == 0, "Oversized frame advanced log");
        bool gapRejected = false; try { one.Append(all[1]); } catch (InvalidOperationException) { gapRejected = true; }
        // Oversized frames reject before gap inspection; use a normal-capacity log.
        var gapLog = new ConfirmedFrameLog(Epoch, Baseline, 0);
        try { gapLog.Append(all[1]); } catch (InvalidOperationException) { gapRejected = true; }
        Check(gapRejected && gapLog.LastTick == 0, "Log accepted a gap");
        Check(log.Read(Epoch - 1, Baseline, 5, 2).Status == ConfirmedFrameRangeStatus.WrongIdentity, "Log leaked old epoch range");
        Console.WriteLine("CONFIRMED_BOUNDED_LOG PASS encoded_bytes frames eviction immutable gap_range identity");
    }
    private static void MeasureLargeMap()
    {
        var config = new MatchConfig(GameMode.Free, seed: 519, players: 60, foodCount: 2850, playerStartMass: 1000, uniformStartMass: true);
        var source = new MatchSimulation(config);
        using var recorder = new SimulationFrameRecorder(source, Epoch, Baseline);
        var selected = Commands(config.Players, 1);
        for (int i = 0; i < 20; i++) recorder.Step(selected);
        using var hasher = new ReplayStateHasher(); hasher.Hash(source);
        var samples = new double[120]; long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < samples.Length; i++)
        { long start = Stopwatch.GetTimestamp(); hasher.Hash(source); samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
        long hashAllocated = GC.GetAllocatedBytesForCurrentThread() - allocated; Array.Sort(samples);
        var log = new ConfirmedFrameLog(Epoch, Baseline, source.Tick, maxFrames: 64, maxBytes: 1024 * 1024);
        var initial = recorder.CaptureBaseline(); var plain = initial.Restore();
        using var largeShadow = new ConfirmedSimulationReplay(Epoch); largeShadow.InstallBaseline(initial);
        long plainAllocatedStart = GC.GetAllocatedBytesForCurrentThread(); var plainTimer = Stopwatch.StartNew();
        for (int i = 0; i < 120; i++) plain.Step(selected);
        plainTimer.Stop(); long plainAllocated = GC.GetAllocatedBytesForCurrentThread() - plainAllocatedStart;
        long recordAllocated = 0, shadowAllocated = 0, recordTicks = 0, shadowTicks = 0;
        for (int i = 0; i < 120; i++)
        {
            long beforeAlloc = GC.GetAllocatedBytesForCurrentThread(), started = Stopwatch.GetTimestamp();
            var frame = recorder.Step(selected); log.Append(frame);
            recordTicks += Stopwatch.GetTimestamp() - started; recordAllocated += GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;
            beforeAlloc = GC.GetAllocatedBytesForCurrentThread(); started = Stopwatch.GetTimestamp();
            Check(largeShadow.Receive(frame).Disposition == SimulationReplayDisposition.Applied, "Large-map shadow diverged");
            shadowTicks += Stopwatch.GetTimestamp() - started; shadowAllocated += GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;
        }
        EqualHash(source, plain, "recorder must not alter authority physics");
        EqualHash(source, largeShadow.Simulation, "large-map complete shadow");
        var baselineTimer = Stopwatch.StartNew(); var baseline = recorder.CaptureBaseline();
        using var replay = new ConfirmedSimulationReplay(Epoch); replay.InstallBaseline(baseline); baselineTimer.Stop();
        // Synthetic long-lived RNG history isolates cache scaling from gameplay
        // population changes. It is not a 900-second production load claim.
        var longState = source.CaptureCheckpoint(); Array.Resize(ref longState.RandomOperations, 1000000);
        source.RestoreCheckpoint(longState);
        var firstLongTimer = Stopwatch.StartNew(); hasher.Hash(source); firstLongTimer.Stop();
        var longSamples = new double[120]; long longAllocatedStart = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < longSamples.Length; i++)
        { long start = Stopwatch.GetTimestamp(); hasher.Hash(source); longSamples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
        long longAllocated = GC.GetAllocatedBytesForCurrentThread() - longAllocatedStart; Array.Sort(longSamples);
        var longBaselineTimer = Stopwatch.StartNew(); var longBaseline = recorder.CaptureBaseline();
        using (var longReplay = new ConfirmedSimulationReplay(Epoch)) longReplay.InstallBaseline(longBaseline);
        longBaselineTimer.Stop();
        var report = new {
            scope = "Opt-in headless .NET only; 60 players / 2850 food; no Unity/Android/network throughput or cross-runtime determinism claim",
            hashSamples = samples.Length, hashMedianMs = samples[samples.Length / 2], hashP95Ms = samples[(int)(samples.Length * .95)],
            hashAllocatedBytesPerCall = hashAllocated / samples.Length,
            recordStepAndLogFrames = 120, recordStepAndLogMeanMs = recordTicks * 1000.0 / Stopwatch.Frequency / 120,
            recordStepAndLogAllocatedBytesPerFrame = recordAllocated / 120, retainedFrames = log.Count, retainedEncodedBytes = log.RetainedBytes,
            domainOnlyMeanMs = plainTimer.Elapsed.TotalMilliseconds / 120, domainOnlyAllocatedBytesPerFrame = plainAllocated / 120,
            fullShadowReplayMeanMs = shadowTicks * 1000.0 / Stopwatch.Frequency / 120, fullShadowAllocatedBytesPerFrame = shadowAllocated / 120,
            baselineBytes = baseline.EncodedLength, captureAndInstallMs = baselineTimer.Elapsed.TotalMilliseconds,
            syntheticRngOperations = longState.RandomOperations.Length, firstLongHistoryHashMs = firstLongTimer.Elapsed.TotalMilliseconds,
            longHistoryHashMedianMs = longSamples[60], longHistoryHashP95Ms = longSamples[114], longHistoryHashAllocatedBytesPerCall = longAllocated / 120,
            longHistoryBaselineBytes = longBaseline.EncodedLength, longHistoryCaptureAndInstallMs = longBaselineTimer.Elapsed.TotalMilliseconds,
            physicsRevision = MatchSimulation.PhysicsRevision, aiStateRevision = MatchSimulation.AIStateRevision,
            simulationVersion = MatchSimulation.SimulationVersion
        };
        string directory = Path.Combine(FindRoot(), "work", "confirmed-frame-foundation-20261015"); Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "performance.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("CONFIRMED_PERFORMANCE " + JsonSerializer.Serialize(report));
    }
    private static SimulationFrame Copy(SimulationFrame frame, uint? epoch = null, uint? baseline = null, byte[]? after = null)
    {
        var commands = new PlayerCommand[frame.PlayerCount]; var humans = new bool[frame.PlayerCount]; var resets = new bool[frame.PlayerCount]; var identities = new SimulationInputIdentity[frame.PlayerCount];
        for (int i = 0; i < commands.Length; i++) { commands[i] = frame.Command(i); humans[i] = frame.HumanControlled(i); resets[i] = frame.ControlDirectionReset(i); identities[i] = frame.InputIdentity(i); }
        return new SimulationFrame(epoch ?? frame.Epoch, baseline ?? frame.BaselineId, frame.BeforeTick, commands, humans, identities,
            frame.ConfigurationFingerprint, frame.BeforeHash, after ?? frame.AfterHash, resets);
    }
    private static PlayerCommand[] Commands(int players, int tick)
    {
        var selected = new PlayerCommand[players];
        selected[0] = new PlayerCommand { Direction = new V2((tick % 11 - 5) * .1f, (tick % 7 - 3) * .1f),
            Feed = tick % 5 == 0, Split = tick % 37 == 0, SplitRatio = .5f, TargetRelativeFeed = true };
        return selected;
    }
    private static void Place(MatchSimulation simulation, int owner, float mass, V2 position, V2 velocity = default)
    {
        int id = owner * MatchConfig.MaxFragments; Body body = simulation.Bodies[id];
        body.Mass = mass; body.Position = body.Previous = position; body.Velocity = body.LastVelocity = velocity; body.MergeAt = 0; simulation.Bodies[id] = body;
    }
    private static void EqualHash(MatchSimulation left, MatchSimulation right, string stage)
    {
        using var a = new ReplayStateHasher(); using var b = new ReplayStateHasher();
        Check(a.Hash(left).SequenceEqual(b.Hash(right)), "Complete physics state mismatch: " + stage);
    }
    private static string FindRoot()
    {
        var path = new DirectoryInfo(Environment.CurrentDirectory);
        while (path != null) { if (File.Exists(Path.Combine(path.FullName, "server", "domain", "Ball.Domain.csproj"))) return path.FullName; path = path.Parent; }
        throw new InvalidOperationException("Run checks from repository root");
    }
    private static int FindUnique(byte[] bytes, byte[] needle)
    {
        int found = -1;
        for (int i = 0; i <= bytes.Length - needle.Length; i++)
        {
            if (!bytes.AsSpan(i, needle.Length).SequenceEqual(needle)) continue;
            Check(found == -1, "Baseline corruption fixture found ambiguous byte sequence"); found = i;
        }
        Check(found >= 0, "Baseline corruption fixture could not locate explicit encoded field"); return found;
    }
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
