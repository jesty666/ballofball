using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class RoomAdmissionChecks
{
    public static async Task Run()
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        await using var actor = new RoomActor(new RoomSpec("ADMISSION", "ADMISSION", 1, "free", 2, 0, 1000,
            [new MemberSpec("player", 0, "Player"), new MemberSpec("late-player", 1, "Late player")]),
            logs.CreateLogger("room-admission"));
        AdmissionClaims Claims(string account, bool watcher = true) => new("ADMISSION", 1, account,
            watcher ? -1 : account == "late-player" ? 1 : 0, watcher ? "watch" : "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30,
            Guid.NewGuid().ToString("N"),watcher?"player":null);
        var player = new TestPeer(actor);
        Check(await actor.AttachAsync(player, Claims("player", false), CancellationToken.None), "Player admission failed");
        var initial = player.LastBaseline!;
        // Only one watcher is live at a time, but the per-account generation
        // history reaches its cap over the lifetime of this room.
        for (int i = 0; i < 255; i++)
        {
            var watcher = new TestPeer(actor);
            Check(await actor.AttachAsync(watcher, Claims("watcher-" + i), CancellationToken.None),
                "Watcher admission failed before account history reached its bound");
            actor.Leave(watcher.Id);
        }
        Check(!await actor.AttachAsync(new TestPeer(actor), Claims("new-watcher"), CancellationToken.None),
            "New account exceeded the bounded generation history");
        Check(await actor.AttachAsync(new TestPeer(actor), Claims("late-player", false), CancellationToken.None),
            "Assigned member could not enter for the first time after watcher history filled");
        var reconnected = new TestPeer(actor);
        Check(await actor.AttachAsync(reconnected, Claims("player", false), CancellationToken.None),
            "Existing player could not reconnect when generation history was full");
        Check(reconnected.LastBaseline!.SessionGeneration == initial.SessionGeneration + 1 &&
            player.CloseReason == "replaced_session", "Player reconnect did not isolate the previous session");
        var returningWatcher = new TestPeer(actor);
        Check(await actor.AttachAsync(returningWatcher, Claims("watcher-0"), CancellationToken.None) &&
            returningWatcher.LastBaseline!.SessionGeneration == 2,
            "Existing watcher could not return when generation history was full");
        Console.WriteLine("ROOM_ADMISSION_CHECKS PASS watcher_history_bound reserved_member_first_admission existing_player_and_watcher_reconnect new_session_generation");
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    private sealed class TestPeer(RoomActor actor) : IRoomPeer
    {
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public Envelope? LastBaseline { get; private set; }
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool SupportsLatestState => true;
        public bool SupportsCompactDeltas => true;
        public bool Send(byte[] bytes)
        {
            var message = Envelope.Parser.ParseFrom(bytes);
            if (message.Baseline is not null) LastBaseline = message;
            if (message.Baseline is not null || message.Delta is not null)
            {
                var ack = new Envelope { ProtocolVersion = 1, RoomId = message.RoomId, RoomGeneration = message.RoomGeneration,
                    SessionGeneration = message.SessionGeneration, SubscriptionGeneration = message.SubscriptionGeneration,
                    BaselineId = message.BaselineId, Committed = new StateCommitted {
                        StateId = message.Baseline?.StateId ?? message.Delta.StateId,
                        StateSha256 = message.Baseline?.StateSha256 ?? message.Delta.StateSha256 } };
                return actor.Receive(Id, ack);
            }
            return true;
        }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
    }
}
