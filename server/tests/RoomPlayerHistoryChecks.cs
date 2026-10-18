using Ball.Domain;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

internal static class RoomPlayerHistoryChecks
{
    public static async Task Run()
    {
        CheckDomainStatistics();
        await CheckDurableRetirement();
        await CheckNaturalEndAndShutdown();
        await CheckOutboxWriteFailure();
        Console.WriteLine("ROOM_PLAYER_HISTORY_CHECKS PASS authoritative_body_ingestion last_body_elimination alive_ticks checkpoint_legacy_unknown immutable_exit durable_outbox restart_delete natural_end shutdown_resume write_failure_isolation delete_retry");
    }

    private static void CheckDomainStatistics()
    {
        var config = new MatchConfig(GameMode.Free, players: 3, foodCount: 0, playerStartMass: 400, uniformStartMass: true);
        var simulation = new MatchSimulation(config);
        Array.Clear(simulation.VirusActive);
        for (int owner = 0; owner < 3; owner++) simulation.SetHumanControlled(owner, true);
        var commands = new PlayerCommand[3];
        for (int tick = 0; tick < 52; tick++) simulation.Step(commands);
        simulation.Bodies[0] = new Body { Active = true, Owner = 0, Mass = 1000,
            Position = new V2(100, 100), Previous = new V2(100, 100), Generation = 1 };
        simulation.Bodies[16] = new Body { Active = true, Owner = 1, Mass = 100, MergeAt = 1000,
            Position = new V2(100, 100), Previous = new V2(100, 100), Generation = 2 };
        simulation.Bodies[17] = new Body { Active = true, Owner = 1, Mass = 100, MergeAt = 1000,
            Position = new V2(100.1f, 100), Previous = new V2(100.1f, 100), Generation = 3 };
        simulation.Bodies[32] = new Body { Active = true, Owner = 2, Mass = 400,
            Position = new V2(200, 200), Previous = new V2(200, 200), Generation = 4 };
        simulation.Step(commands);
        var eater = simulation.GetPlayerMatchStatistics(0);
        var victim = simulation.GetPlayerMatchStatistics(1);
        Check(eater.Complete && eater.BodyIngestions == 2 && eater.PlayerEliminations == 1,
            "Two opponent fragments were not distinguished from one last-body elimination");
        Check(victim.AliveTicks == 53 && !simulation.Bodies[16].Active && !simulation.Bodies[17].Active,
            "Victim alive duration did not include the tick in which its final body was consumed");
        simulation.Step(commands);
        Check(simulation.GetPlayerMatchStatistics(1).AliveTicks == 53, "Respawn wait counted as alive time");
        simulation.Pellets[0] = new Pellet { Active = true, Mass = 14, SpawnTick = -1, Position = simulation.Bodies[0].Position };
        simulation.Bodies[1] = new Body { Active = true, Owner = 0, Mass = 100,
            Position = simulation.Bodies[0].Position, Previous = simulation.Bodies[0].Position, Generation = 5 };
        simulation.Step(commands);
        Check(simulation.GetPlayerMatchStatistics(0).BodyIngestions == 2 && simulation.GetPlayerMatchStatistics(0).PlayerEliminations == 1,
            "Own merge or pellet ingestion contaminated opponent statistics");

        var checkpoint = simulation.CaptureCheckpoint();
        var restored = new MatchSimulation(config); restored.RestoreCheckpoint(checkpoint);
        Check(restored.GetPlayerMatchStatistics(0).BodyIngestions == 2 && restored.GetPlayerMatchStatistics(1).AliveTicks == 53,
            "Checkpoint lost authoritative player statistics");
        checkpoint.PlayerBodyIngestions = checkpoint.PlayerEliminations = checkpoint.PlayerAliveTicks = null!;
        checkpoint.PlayerStatisticsComplete = null;
        restored.RestoreCheckpoint(checkpoint);
        Check(!restored.GetPlayerMatchStatistics(0).Complete && restored.GetPlayerMatchStatistics(0).BodyIngestions is null,
            "Legacy checkpoint manufactured zero ingestion counts");
        restored.Step(commands);
        var again = new MatchSimulation(config); again.RestoreCheckpoint(restored.CaptureCheckpoint());
        Check(again.GetPlayerMatchStatistics(0).PlayerEliminations is null && again.GetPlayerMatchStatistics(1).AliveTicks is null,
            "New captures upgraded incomplete legacy statistics into full-match coverage");
    }

    private static async Task CheckDurableRetirement()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ball-player-history-" + Guid.NewGuid().ToString("N"));
        var spec = new RoomSpec("history-start", "PLAYER-HISTORY", 1, "free", 1, 0, 400,
            [new MemberSpec("history-player", 0, "真实昵称")]);
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        try
        {
            var store = new RoomCheckpointStore(directory);
            var actor = new RoomActor(spec, logs.CreateLogger("player-history"), store);
            await Task.Delay(100);
            Check(await actor.RetireAsync("history-player", CancellationToken.None), "Retirement failed");
            var first = store.PlayerHistory.Read(spec.RoomId, 1, spec.RequestId)!;
            Check(first.StartedAtUnixMs is > 0 && first.Results.Length == 1 && first.Results[0].Outcome == "left" &&
                first.Results[0].Nickname == "真实昵称" && first.Results[0].EndedAtUnixMs is > 0,
                "Retirement returned without a durable identity-bound result");
            await Task.Delay(80);
            Check(await actor.RetireAsync("history-player", CancellationToken.None), "Repeated retirement was not idempotent");
            Check(store.PlayerHistory.Read(spec.RoomId, 1, spec.RequestId)!.Results.Single() == first.Results.Single(),
                "Repeated departure changed the first exit rank/mass/time");
            await actor.DisposeAsync(); await store.DisposeAsync();
            await using var restoredStore = new RoomCheckpointStore(directory);
            var persisted = restoredStore.LoadAll().Single();
            await using var restored = new RoomActor(spec, logs.CreateLogger("restored-history"), restoredStore,
                persisted.Checkpoint, persisted.Admission);
            Check(restoredStore.PlayerHistory.Read(spec.RoomId, 1, spec.RequestId)!.Results.Single() == first.Results.Single(),
                "Room host restart replaced the frozen departure result");
            restoredStore.Delete(spec.RoomId);
            Check(restoredStore.PlayerHistory.Read(spec.RoomId, 1, spec.RequestId)!.Results.Length == 1,
                "Room deletion removed the result reconciliation outbox");
            Check(restoredStore.PlayerHistory.Read(spec.RoomId, 2, spec.RequestId) is null,
                "Result lookup ignored room generation");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static void Check(bool condition, string reason)
    { if (!condition) throw new InvalidOperationException(reason); }

    private static async Task CheckOutboxWriteFailure()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ball-history-failure-" + Guid.NewGuid().ToString("N"));
        var spec = new RoomSpec("failure-start", "HISTORY-FAILURE", 1, "free", 1, 0, 400, [new MemberSpec("player", 0, "写入恢复")]);
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Critical));
        try
        {
            await using var store = new RoomCheckpointStore(directory);
            await using var registry = new RoomRegistry(logs, store);
            var actor = registry.Provision(spec);
            string path = Directory.GetFiles(Path.Combine(directory, "player-history"), "*.json").Single();
            File.Delete(path); Directory.CreateDirectory(path);
            bool failed = false;
            try { await actor.RetireAsync("player", CancellationToken.None); }
            catch (IOException) { failed = true; }
            Check(failed, "Retire reported success before the result was durable");
            int before = actor.CurrentTick;
            await Task.Delay(100);
            Check(actor.CurrentTick > before, "A single result write failure stopped the actor");
            failed = false;
            try { await registry.RemoveAsync(spec.RoomId, 1); }
            catch (IOException) { failed = true; }
            Check(failed, "Room deletion succeeded while player results were not durable");
            Directory.Delete(path);
            Check(await registry.RemoveAsync(spec.RoomId, 1), "DELETE could not retry a failed history flush after storage recovery");
            Check(store.PlayerHistory.Read(spec.RoomId, 1, spec.RequestId)!.Results.Single().Outcome == "left",
                "Recovered deletion lost the authoritative result");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static async Task CheckNaturalEndAndShutdown()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ball-history-end-" + Guid.NewGuid().ToString("N"));
        var spec = new RoomSpec("end-start", "HISTORY-END", 1, "free", 1, 0, 400, [new MemberSpec("player", 0, "结算")]);
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        try
        {
            await using var store = new RoomCheckpointStore(directory);
            var actor = new RoomActor(spec, logs.CreateLogger("history-shutdown"), store);
            long? createdAt = store.PlayerHistory.Read(spec.RoomId, 1, spec.RequestId)!.StartedAtUnixMs;
            await actor.DisposeAsync();
            Check(store.PlayerHistory.Read(spec.RoomId, 1, spec.RequestId)!.Results.Length == 0,
                "Normal host shutdown manufactured a player departure");
            var saved = store.LoadAll().Single();
            var restored = new RoomActor(spec, logs.CreateLogger("history-resume"), store, saved.Checkpoint, saved.Admission);
            Check(store.PlayerHistory.Read(spec.RoomId, 1, spec.RequestId)!.StartedAtUnixMs == createdAt,
                "Host restart reset match creation time");
            await restored.StopAsync(false);
            Check(store.PlayerHistory.Read(spec.RoomId, 1, spec.RequestId)!.Results.Length == 0,
                "Stopping without a final checkpoint manufactured a player departure");
            await using var registry = new RoomRegistry(logs, store);
            Check(await registry.RemoveAsync(spec.RoomId, 1), "Explicit registry deletion failed");
            Check(store.PlayerHistory.Read(spec.RoomId, 1, spec.RequestId)!.Results.Single().Outcome == "left",
                "Explicit room removal did not freeze the remaining participant result");

            var endSpec = spec with { RoomId = "NATURAL-END", RequestId = "natural-end-start" };
            var simulation = new MatchSimulation(new MatchConfig(GameMode.Free, players: 1, foodCount: 0, playerStartMass: 400));
            var checkpoint = simulation.CaptureCheckpoint(); checkpoint.Tick = 22499;
            var admission = new RoomAdmissionCheckpoint { History = new RoomHistoryCheckpoint { StartedAtUnixMs = 1234 } };
            await using var ending = new RoomActor(endSpec, logs.CreateLogger("history-end"), store, checkpoint, admission);
            DateTime timeout = DateTime.UtcNow.AddSeconds(2);
            RoomHistorySnapshot? terminal;
            do { await Task.Delay(10); terminal = store.PlayerHistory.Read(endSpec.RoomId, 1, endSpec.RequestId); }
            while (terminal!.Results.Length == 0 && DateTime.UtcNow < timeout);
            var finished = terminal!.Results.Single();
            Check(finished.Outcome == "finished" && finished.Tick == 22500 && finished.StartedAtUnixMs == 1234 &&
                finished.EndedAtUnixMs is > 0 && finished.BodyIngestions == 0 && finished.AliveTicks == 1,
                "Natural end did not emit an authoritative durable result before stopping its tick");

            var legacySpec = spec with { RoomId = "LEGACY-END", RequestId = "legacy-end-start" };
            checkpoint.Phase = (int)MatchPhase.Finished; checkpoint.Tick = 22500;
            checkpoint.PlayerBodyIngestions = checkpoint.PlayerEliminations = checkpoint.PlayerAliveTicks = null!;
            checkpoint.PlayerStatisticsComplete = null;
            await using var legacy = new RoomActor(legacySpec, logs.CreateLogger("history-legacy-end"), store, checkpoint);
            var old = store.PlayerHistory.Read(legacySpec.RoomId, 1, legacySpec.RequestId)!.Results.Single();
            Check(old.Outcome == "finished" && old.BodyIngestions is null && old.PlayerEliminations is null && old.AliveTicks is null &&
                old.StartedAtUnixMs is null && old.EndedAtUnixMs is null,
                "Restoring an old finished checkpoint fabricated a time or unknown full-match statistic");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
