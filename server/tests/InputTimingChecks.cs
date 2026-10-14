using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.RoomServer;
using Microsoft.Extensions.Logging;

internal static class InputTimingChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    public static async Task Run()
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        await using var registry = new RoomRegistry(logs);
        var room = registry.Provision(new RoomSpec("TIMING", "TIMING", 1, "free", 1, 0, 1000,
            [new MemberSpec("timing-player", 0, "Timing")]));
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string payload = Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
            roomId = room.Spec.RoomId, roomGeneration = 1, accountId = "timing-player", playerSlot = 0, role = "player",
            expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, ticketId = Guid.NewGuid().ToString("N")
        })));
        string ticket = payload + "." + Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(payload)));
        await using var host = new UdpRoomHost(0, registry, new Admission(key), logs.CreateLogger("input-timing"));
        using var connection = new RoomConnection();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await connection.ConnectAsync($"udp://127.0.0.1:{host.Port}", ticket, room.Spec.RoomId, 1, deadline.Token);
        while (!connection.Scene.Ready)
        { connection.Pump(); await Task.Delay(5, deadline.Token); }
        for (int i = 0; i < 24; i++) { connection.Pump(); await Task.Delay(5, deadline.Token); }
        double sendQueue = 0, receiveQueue = 0, mailbox = 0, authority = 0, simulation = 0, total = 0;
        bool measured = false;
        connection.InputProcessed += result => {
            if (result.InputSeq != 1) return;
            Check(result.Result == "processed", "Timing input was rejected");
            sendQueue = connection.LastInputSendQueueMillis;
            receiveQueue = connection.LastInputReceiveQueueMillis;
            mailbox = connection.LastInputMailboxMillis;
            authority = connection.LastInputQueueMillis;
            simulation = connection.LastInputSimulationMillis;
            total = connection.LastInputResultLatencyMillis;
            measured = true;
        };
        var sendLock = (SemaphoreSlim)typeof(RoomConnection).GetField("sendLock", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(connection)!;
        await sendLock.WaitAsync(deadline.Token);
        try
        {
            connection.Submit(new PlayerCommand { Direction = new V2(1, 0), Split = true, Feed = true });
            await Task.Delay(70, deadline.Token);
        }
        finally { sendLock.Release(); }
        // Keep the background socket worker running while holding the UI pump.
        await Task.Delay(150, deadline.Token);
        while (!measured) { connection.Pump(); await Task.Delay(5, deadline.Token); }
        Check(connection.Failure == null, "Timing socket failed: " + connection.Failure);
        Check(sendQueue >= 55, "Blocked send lock did not appear in client send queue timing");
        Check(receiveQueue >= 40, "Paused UI pump did not appear in result receive queue timing");
        Check(mailbox >= 0 && authority >= 0 && simulation >= 0 && simulation <= authority,
            "Host timing intervals overlap incorrectly");
        Check(sendQueue + receiveQueue + mailbox + authority <= total + 1,
            "Independent timing intervals exceed end-to-end latency");
        using var status = JsonDocument.Parse(JsonSerializer.Serialize(room.Status));
        Check(status.RootElement.GetProperty("ProcessedInputs").GetInt64() >= 1,
            "Room status did not count the processed input");
        Check(status.RootElement.GetProperty("SplitActions").GetInt64() >= 1 &&
            status.RootElement.GetProperty("FeedActions").GetInt64() >= 1,
            "Room status did not count action inputs");
        Check(status.RootElement.GetProperty("MaxInputSimulationMicros").GetInt64() >= 0,
            "Room status omitted simulation timing");
        Console.WriteLine($"INPUT_TIMING_CHECKS PASS send_queue={sendQueue:F2} receive_queue={receiveQueue:F2} " +
            $"mailbox={mailbox:F2} authority={authority:F2} simulation={simulation:F2} total={total:F2} " +
            "production_udp split_feed client_lock ui_pause");
    }
}
