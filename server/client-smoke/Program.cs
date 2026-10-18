using Ball.Domain;
using Ball.Network;

if (args.Length != 4) throw new ArgumentException("endpoint ticket roomId generation required");
using var connection = new RoomConnection();
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
await connection.ConnectAsync(args[0], args[1], args[2], uint.Parse(args[3]), timeout.Token);
bool sent = false, executed = false;
connection.InputProcessed += result => { if (result.InputSeq == 1 && result.Result == "processed") executed = true; };
connection.ControlProcessed += result => { if (result.ControlSeq == 1 && result.Result == "processed") executed = true; };
connection.ProtocolError += code => Console.Error.WriteLine("CLIENT_PROTOCOL " + code);
while (!timeout.IsCancellationRequested)
{
    connection.Pump();
    if (connection.Failure != null) throw new InvalidOperationException(connection.Failure);
    if (connection.Scene.Ready && !sent)
    {
        connection.Submit(new PlayerCommand { Direction = new V2(1, 0), SplitRatio = .5f }); sent = true;
    }
    if (executed && connection.Scene.StateId >= 3)
    {
        if (connection.Scene.Config.Mode == GameMode.Teams && !connection.Scene.TeamLocationsEnabled)
            throw new InvalidOperationException("Actual server did not negotiate requested team locations");
        Console.WriteLine("CSHARP_ROOM_CLIENT PASS tick=" + connection.Scene.ServerTick + " state=" + connection.Scene.StateId);
        return;
    }
    await Task.Delay(10, CancellationToken.None);
}
throw new TimeoutException("C# client did not commit continuous scene and execute input");
