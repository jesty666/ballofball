using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;

var builder = WebApplication.CreateBuilder(args);
var internalKey = builder.Configuration["BALL_INTERNAL_KEY"] ?? throw new InvalidOperationException("BALL_INTERNAL_KEY is required");
var ticketKey = builder.Configuration["BALL_TICKET_KEY"] ?? throw new InvalidOperationException("BALL_TICKET_KEY is required");
if (Encoding.UTF8.GetByteCount(internalKey) < 32 || Encoding.UTF8.GetByteCount(ticketKey) < 32)
    throw new InvalidOperationException("Server keys must contain at least32 UTF-8 bytes");
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 64 * 1024);
builder.Services.AddSingleton(new Admission(ticketKey));
var checkpointDirectory = builder.Configuration["BALL_CHECKPOINT_DIR"] ??
    Path.Combine(AppContext.BaseDirectory, "checkpoints");
builder.Services.AddSingleton(new RoomCheckpointStore(checkpointDirectory));
builder.Services.AddSingleton<RoomRegistry>();
var app = builder.Build();
var roomRegistry = app.Services.GetRequiredService<RoomRegistry>();
var admission = app.Services.GetRequiredService<Admission>();
var udpPort = int.TryParse(builder.Configuration["BALL_UDP_PORT"], out var configuredUdpPort) ? configuredUdpPort : 7082;
var udpTrace = builder.Configuration["BALL_UDP_TRACE"] == "1" ? new UdpTraceBuffer() : null;
var retryPumpMillis = int.Parse(builder.Configuration["BALL_UDP_RETRY_PUMP_MS"] ?? UdpRoomHost.DefaultRetryPumpMillis.ToString());
await using var udpHost = new UdpRoomHost(udpPort, roomRegistry, admission, app.Logger, udpTrace, retryPumpMillis);
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10) });
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/internal"))
    {
        var received = Encoding.UTF8.GetBytes(context.Request.Headers["X-Ball-Internal-Key"].ToString());
        if (!CryptographicOperations.FixedTimeEquals(received, Encoding.UTF8.GetBytes(internalKey)))
        { context.Response.StatusCode = 401; return; }
    }
    await next();
});
app.MapGet("/health", () => new { status = "ok", protocolVersion = 1, udpPort = udpHost.Port, simulationVersion = SceneReplication.SimulationVersion });
app.MapGet("/internal/rooms", (RoomRegistry registry) => registry.Status());
app.MapGet("/internal/udp-metrics", () => udpHost.RetryMetrics);
if (udpTrace != null) app.MapGet("/internal/udp-trace", () => udpTrace.Snapshot());
app.MapPost("/internal/rooms", (RoomSpec specification, RoomRegistry registry) =>
{
    try { return Results.Ok(registry.Provision(specification).Status); }
    catch (ArgumentException error) { return Results.BadRequest(new { code = "invalid_room", message = error.Message }); }
    catch (InvalidOperationException error) { return Results.Conflict(new { code = "room_conflict", message = error.Message }); }
});
app.MapDelete("/internal/rooms/{id}/{generation:int}", async (string id, uint generation, RoomRegistry registry) =>
    await registry.RemoveAsync(id, generation) ? Results.NoContent() : Results.NotFound());
app.MapPost("/internal/rooms/{id}/retire", async (string id, Dictionary<string, string> body,
    HttpContext context, RoomRegistry registry) =>
{
    var room = registry.Find(id);
    if (room is null || !body.TryGetValue("accountId", out var accountId)) return Results.NotFound();
    return await room.RetireAsync(accountId, context.RequestAborted) ? Results.NoContent() : Results.NotFound();
});
app.MapGet("/rooms/{id}", async (string id, HttpContext context, RoomRegistry registry, Admission admission) =>
{
    var room = registry.Find(id);
    if (room is null) { context.Response.StatusCode = 404; return; }
    if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = 400; return; }
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var peer = new Peer(socket);
    var sendTask = peer.RunSendAsync();
    try
    {
        using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        helloTimeout.CancelAfter(TimeSpan.FromSeconds(5));
        var helloBytes = await peer.ReceiveAsync(helloTimeout.Token);
        if (helloBytes is null) return;
        var hello = Envelope.Parser.ParseFrom(helloBytes);
        if (hello.ProtocolVersion != 1 || hello.RoomId != id || hello.RoomGeneration != room.Spec.RoomGeneration ||
            hello.PayloadCase != Envelope.PayloadOneofCase.Hello) throw new InvalidDataException("RoomHello required");
        var claims = admission.Verify(hello.Hello.Ticket);
        peer.SupportsCompactDeltas = hello.Hello.CompactDeltas;
        if (!await room.AttachAsync(peer, claims, helloTimeout.Token)) throw new InvalidDataException("Admission rejected");
        while (!peer.Lifetime.IsCancellationRequested)
        {
            var bytes = await peer.ReceiveAsync(context.RequestAborted);
            if (bytes is null) break;
            if (bytes.Length > 16 * 1024) throw new InvalidDataException("Inbound room message too large");
            if (!room.Receive(peer.Id, Envelope.Parser.ParseFrom(bytes))) throw new InvalidDataException("Room input queue full");
        }
    }
    catch (Exception error) when (error is InvalidDataException or InvalidProtocolBufferException or FormatException or
        System.Text.Json.JsonException or OperationCanceledException or WebSocketException or System.Threading.Channels.ChannelClosedException)
    { peer.Stop("invalid_or_closed_connection"); }
    finally
    {
        room.Leave(peer.Id); peer.Stop("socket_closed"); await sendTask;
        using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try { await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, peer.CloseReason, closeTimeout.Token); }
            catch (Exception error) when (error is OperationCanceledException or WebSocketException) { socket.Abort(); }
        }
        peer.Lifetime.Dispose();
    }
});
await app.RunAsync();
