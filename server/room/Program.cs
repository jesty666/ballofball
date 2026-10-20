using System.Net.WebSockets;
using System.Net;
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
builder.Services.AddSingleton(new RoomCreationPermitStore(Path.Combine(checkpointDirectory, "creation-operations")));
builder.Services.AddSingleton<RoomRegistry>();
var app = builder.Build();
var roomRegistry = app.Services.GetRequiredService<RoomRegistry>();
var admission = app.Services.GetRequiredService<Admission>();
var udpPort = int.TryParse(builder.Configuration["BALL_UDP_PORT"], out var configuredUdpPort) ? configuredUdpPort : 7082;
var udpTrace = builder.Configuration["BALL_UDP_TRACE"] == "1" ? new UdpTraceBuffer() : null;
var retryPumpMillis = int.Parse(builder.Configuration["BALL_UDP_RETRY_PUMP_MS"] ?? UdpRoomHost.DefaultRetryPumpMillis.ToString());
var runtimeTransports = new RuntimeTransportRegistry();
var bindHost = builder.Configuration["BALL_BIND_HOST"] ?? "127.0.0.1";
// Bind public IPv6 UDP to the advertised local address. A wildcard UDP
// socket can otherwise reply from a temporary address that connected clients reject.
var udpBindHost = builder.Configuration["BALL_UDP_BIND_HOST"] ?? bindHost;
if (!IPAddress.TryParse(udpBindHost, out var bindAddress))
    throw new InvalidOperationException("BALL_UDP_BIND_HOST (or BALL_BIND_HOST fallback) must be an IPv4 or IPv6 address");
await using var udpHost = new UdpRoomHost(udpPort, roomRegistry, admission, app.Logger, udpTrace, retryPumpMillis,
    bindAddress, runtimeTransports);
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
app.MapRoomVoice();
app.MapRoomChat();
app.MapGet("/health", () => Results.Json(new { status = roomRegistry.Healthy?"ok":"degraded", protocolVersion = 1, udpPort = udpHost.Port,
    udpBindHost = udpHost.BindHost, udpDualMode = udpHost.DualMode, simulationVersion = SceneReplication.SimulationVersion },statusCode:roomRegistry.Healthy?200:503));
app.MapGet("/internal/rooms", (RoomRegistry registry) => registry.Status());
app.MapGet("/internal/spectating", (RoomRegistry registry) => registry.Spectating());
app.MapGet("/internal/rooms/{id}/{generation:int}/participants", async Task<IResult>
    (string id, uint generation, RoomRegistry registry, HttpContext context) =>
{
    var actor = registry.Find(id);
    if (actor is null || actor.Spec.RoomGeneration != generation) return Results.NotFound();
    if(actor.IsFaulted)return Results.Json(new{code="room_unavailable"},statusCode:503);
    try { return Results.Ok(await actor.ParticipantsAsync(context.RequestAborted)); }
    catch(Exception error) when(error is IOException or System.Threading.Channels.ChannelClosedException)
    {return Results.Json(new{code="room_unavailable"},statusCode:503);}
});
app.MapPost("/internal/rooms/{id}/{generation:int}/participants", async Task<IResult>
    (string id, uint generation, RoomLateJoinRequest request, RoomRegistry registry, HttpContext context) =>
{
    var actor = registry.Find(id);
    if (actor is null || actor.Spec.RoomGeneration != generation) return Results.NotFound(new { code = "room_not_running" });
    if(actor.IsFaulted)return Results.Json(new{code="room_unavailable"},statusCode:503);
    try { return Results.Ok(await actor.AdmitLatePlayerAsync(request.AccountId, request.Nickname, request.TargetAccountId, context.RequestAborted)); }
    catch (ArgumentException) { return Results.BadRequest(new { code = "invalid_participant" }); }
    catch (InvalidOperationException error) { return Results.Conflict(new { code = error.Message }); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Threading.Channels.ChannelClosedException)
    { return Results.Json(new { code = "participant_persistence_unavailable" }, statusCode: 503); }
});
app.MapGet("/internal/room-history/{id}/{generation:int}", (string id, uint generation, string requestId, RoomCheckpointStore store) =>
{
    var snapshot = store.PlayerHistory.Read(id, generation, requestId);
    return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
});
app.MapGet("/internal/room-history", (int? offset, int? limit, RoomCheckpointStore store) =>
    Operation(() => store.PlayerHistory.List(offset ?? 0, limit ?? 50)));
app.MapGet("/internal/udp-metrics", () => udpHost.RetryMetrics);
app.MapGet("/internal/runtime-metrics", () => new { schemaVersion = 1, sampledAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
    process = RuntimeTransportRegistry.ProcessSnapshot(), rooms = roomRegistry.RuntimeMetrics(), transport = runtimeTransports.Snapshot(),
    checkpoint = app.Services.GetRequiredService<RoomCheckpointStore>().RuntimeMetrics });
if (udpTrace != null) app.MapGet("/internal/udp-trace", () => udpTrace.Snapshot());
IResult Operation(Func<object> work)
{
    try { return Results.Ok(work()); }
    catch (ArgumentException error) { return Results.BadRequest(new { code = "invalid_room", message = error.Message }); }
    catch (RoomOperationFencedException) { return Results.Conflict(new { code = "operation_fenced" }); }
    catch (RoomCreationCapacityException) { return Results.Json(new { code = "creation_capacity" }, statusCode: 503); }
    catch (RoomClosingException) { return Results.Json(new { code = "room_closing" }, statusCode: 503); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
    { return Results.Json(new { code = "room_persistence_unavailable" }, statusCode: 503); }
    catch (InvalidOperationException error) { return Results.Conflict(new { code = "room_conflict", message = error.Message }); }
}
app.MapPost("/internal/rooms/prepare", (RoomSpec specification, RoomRegistry registry) =>
    Operation(() => new { permit = registry.Prepare(specification) }));
app.MapPost("/internal/rooms/reconcile-or-fence", (RoomReconcileRequest expected, RoomRegistry registry) =>
    Operation(() => registry.ReconcileOrFence(expected)));
app.MapPost("/internal/rooms", (RoomCreationRequest request, RoomRegistry registry) =>
    Operation(() => registry.Provision(request).Status));
app.MapDelete("/internal/rooms/{id}/{generation:int}", async (string id, uint generation, RoomRegistry registry) =>
{
    try { return await registry.RemoveAsync(id, generation) ? Results.NoContent() : Results.NotFound(); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
    { return Results.Json(new { code = "room_persistence_unavailable" }, statusCode: 503); }
});
app.MapPost("/internal/rooms/{id}/retire", async (string id, Dictionary<string, string> body,
    HttpContext context, RoomRegistry registry) =>
{
    var room = registry.Find(id);
    if (room is null || !body.TryGetValue("accountId", out var accountId)) return Results.NotFound();
    if(room.IsFaulted)return Results.Json(new{code="room_unavailable"},statusCode:503);
    try { return await room.RetireAsync(accountId, context.RequestAborted) ? Results.NoContent() : Results.NotFound(); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Threading.Channels.ChannelClosedException)
    { return Results.Json(new { code = "room_persistence_unavailable" }, statusCode: 503); }
});
app.MapGet("/rooms/{id}", async (string id, HttpContext context, RoomRegistry registry, Admission admission) =>
{
    var room = registry.Find(id);
    if (room is null) { context.Response.StatusCode = 404; return; }
    if(room.IsFaulted){context.Response.StatusCode=503;return;}
    if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = 400; return; }
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var peer = new Peer(socket, runtimeTransports);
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
        peer.SupportsMatchFeedback = hello.Hello.MatchFeedback;
        peer.SupportsTeamLocations = hello.Hello.TeamLocations;
        peer.SupportsFriendLocations = hello.Hello.FriendLocations;
        peer.SupportsSpectatorCamera = hello.Hello.SpectatorCamera && hello.Hello.IndependentControls;
        peer.SupportsSocialNotices = hello.Hello.MatchFeedback && hello.Hello.SocialNotices;
        peer.SupportsRoomVoice = hello.Hello.RoomVoice;
        peer.SupportsVoiceFloor = hello.Hello.RoomVoice && hello.Hello.VoiceFloorControl;
        peer.SupportsSpectatorCounts = hello.Hello.MatchFeedback && hello.Hello.SpectatorCounts;
        peer.SupportsIndependentControls = hello.Hello.IndependentControls;
        peer.SupportsFeedClicks=hello.Hello.FeedClicks&&hello.Hello.IndependentControls;
        peer.SupportsHeldFeed80=hello.Hello.HeldFeed80&&hello.Hello.IndependentControls;
        peer.SupportsOwnedPrediction = hello.Hello.OwnedPrediction;
        peer.SupportsPhysicsPolicies = hello.Hello.PhysicsPolicies;
        peer.SupportsNativeSteering = hello.Hello.NativeSteering && hello.Hello.IndependentControls;
        peer.SupportsVirusCapacityV1 = hello.Hello.VirusCapacityV1;
        peer.SupportsEnemyBodyIngestions = hello.Hello.EnemyBodyIngestions &&
            hello.Hello.OwnedPrediction && hello.Hello.IndependentControls;
        peer.SupportsActionBirths = hello.Hello.ActionBirths;
        peer.SupportsPackedOwnedPhysics = hello.Hello.PackedOwnedPhysics &&
            hello.Hello.OwnedPrediction && hello.Hello.IndependentControls;
        try
        {
            if (!await room.AttachAsync(peer, claims, helloTimeout.Token)) throw new InvalidDataException("Admission rejected");
        }
        catch (IOException) { peer.Stop("admission_persistence_unavailable"); return; }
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
