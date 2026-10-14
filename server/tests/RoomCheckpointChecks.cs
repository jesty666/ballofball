using Ball.RoomServer;
using Microsoft.Extensions.Logging;

public static class RoomCheckpointChecks
{
    public static async Task Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ball-room-checkpoint-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
            var spec = new RoomSpec("ROOM-CHECKPOINT", "ROOM-CHECKPOINT", 1, "free", 1, 12, 1000,
                [new MemberSpec("checkpoint-player", 0, "指南针")], false, 4242);
            var store = new RoomCheckpointStore(directory);
            var first = new RoomRegistry(logs, store);
            var room = first.Provision(spec);
            await Task.Delay(180);
            await store.FlushAsync();
            int beforeTick = room.CurrentTick;
            Check(beforeTick > 0, "Room did not advance before persistence");
            await first.DisposeAsync();

            var restoredStore = new RoomCheckpointStore(directory);
            var restoredRegistry = new RoomRegistry(logs, restoredStore);
            var restored = restoredRegistry.Find(spec.RoomId);
            Check(restored is not null, "Room checkpoint was not loaded");
            Check(restored!.CurrentTick == beforeTick, "Restored tick differs from checkpoint");
            await restoredRegistry.DisposeAsync();
            await restoredStore.DisposeAsync();
            Console.WriteLine("ROOM_CHECKPOINT_CHECKS PASS tick=" + beforeTick);
        }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
            catch (IOException) { }
        }
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
