using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.RoomServer;

namespace Ball.Soak;

internal sealed class PrivateHost : IAsyncDisposable
{
    private readonly SoakConfiguration configuration;
    private readonly string internalKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly string ticketKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly StreamWriter log;
    private readonly object logGate = new();
    private Process? process;
    private int processId;
    private readonly Stopwatch lifetime = new();
    private int runtimeErrors;
    public readonly HttpClient Http;
    public readonly int UdpPort;
    public readonly string CheckpointDirectory = Path.Combine(Path.GetTempPath(), "ball-private-soak-" + Guid.NewGuid().ToString("N"));
    public string Endpoint => Http.BaseAddress!.AbsoluteUri;
    public int Pid => processId;
    public int? ExitCode { get; private set; }
    public bool Stopped { get; private set; }
    public bool Exited => process?.HasExited ?? true;
    public int RuntimeErrors => Volatile.Read(ref runtimeErrors);
    public double WallSeconds => lifetime.Elapsed.TotalSeconds;

    public PrivateHost(SoakConfiguration configuration)
    {
        this.configuration = configuration;
        int port;
        using (var reservation = new TcpListener(IPAddress.Loopback, 0))
        { reservation.Start(); port = ((IPEndPoint)reservation.LocalEndpoint).Port; }
        using (var reservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            UdpPort = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
        Http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = TimeSpan.FromSeconds(5) };
        Http.DefaultRequestHeaders.Add("X-Ball-Internal-Key", internalKey);
        log = new StreamWriter(new FileStream(Path.Combine(configuration.Output, "server.log"), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        Directory.CreateDirectory(CheckpointDirectory);
    }

    public async Task Start(CancellationToken cancellation)
    {
        var start = new ProcessStartInfo(configuration.Dotnet)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(configuration.HostDll); start.ArgumentList.Add("--urls"); start.ArgumentList.Add(Endpoint);
        start.Environment["BALL_INTERNAL_KEY"] = internalKey; start.Environment["BALL_TICKET_KEY"] = ticketKey;
        start.Environment["BALL_UDP_PORT"] = UdpPort.ToString(); start.Environment["BALL_BIND_HOST"] = "127.0.0.1";
        start.Environment["BALL_UDP_BIND_HOST"] = "127.0.0.1"; start.Environment["BALL_CHECKPOINT_DIR"] = CheckpointDirectory;
        start.Environment["BALL_UDP_TRACE"] = "0";
        process = Process.Start(start) ?? throw new IOException("Private child host failed to start");
        processId = process.Id;
        process.OutputDataReceived += (_, value) => AppendLog(value.Data);
        process.ErrorDataReceived += (_, value) => AppendLog(value.Data);
        process.BeginOutputReadLine(); process.BeginErrorReadLine(); lifetime.Start();
        for (int attempt = 0; attempt < 160; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (process.HasExited) throw new IOException("Private child host exited during startup");
            try
            {
                using var response = await Http.GetAsync("/health", cancellation);
                if (response.IsSuccessStatusCode)
                {
                    using var metrics = await Http.GetAsync("/internal/runtime-metrics", cancellation);
                    metrics.EnsureSuccessStatusCode(); return;
                }
            }
            catch (HttpRequestException) { }
            await Task.Delay(50, cancellation);
        }
        throw new TimeoutException("Private child host did not become ready");
    }
    private void AppendLog(string? line)
    {
        if (line is null) return;
        if (line.Contains("Room actor stopped", StringComparison.Ordinal) || line.Contains("UDP room host stopped receiving", StringComparison.Ordinal))
            Interlocked.Increment(ref runtimeErrors);
        // No configuration, headers, ticket or opaque credentials are logged.
        lock (logGate) { log.WriteLine(line); log.Flush(); }
    }
    public string Ticket(RoomSpec spec, int slot)
    {
        var member = spec.Members.Single(value => value.PlayerSlot == slot);
        string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new { roomId = spec.RoomId, roomGeneration = spec.RoomGeneration,
            accountId = member.AccountId, playerSlot = slot, role = "player", expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30,
            ticketId = Guid.NewGuid().ToString("N") }));
        return payload + "." + Encode(HMACSHA256.HashData(Encoding.UTF8.GetBytes(ticketKey), Encoding.ASCII.GetBytes(payload)));
    }
    public async Task Provision(RoomSpec spec, CancellationToken cancellation)
    {
        using var prepared = await Http.PostAsJsonAsync("/internal/rooms/prepare", spec, SoakConfiguration.Json, cancellation);
        prepared.EnsureSuccessStatusCode();
        var permit = (await prepared.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("permit");
        using var response = await Http.PostAsJsonAsync("/internal/rooms", new { spec, permit }, SoakConfiguration.Json, cancellation);
        response.EnsureSuccessStatusCode();
    }
    public async Task Delete(RoomSpec spec, CancellationToken cancellation)
    {
        using var response = await Http.DeleteAsync($"/internal/rooms/{Uri.EscapeDataString(spec.RoomId)}/{spec.RoomGeneration}", cancellation);
        response.EnsureSuccessStatusCode();
    }
    public async Task<JsonElement> Metrics(CancellationToken cancellation)
        => await Http.GetFromJsonAsync<JsonElement>("/internal/runtime-metrics", SoakConfiguration.Json, cancellation);
    public async Task<JsonElement> RoomStatus(RoomSpec spec, CancellationToken cancellation)
    {
        var rooms = await Http.GetFromJsonAsync<JsonElement>("/internal/rooms", SoakConfiguration.Json, cancellation);
        return rooms.EnumerateArray().Single(value => value.GetProperty("roomId").GetString() == spec.RoomId &&
            value.GetProperty("roomGeneration").GetUInt32() == spec.RoomGeneration);
    }
    public async ValueTask DisposeAsync()
    {
        if (process is not null)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync(); process.WaitForExit(); ExitCode = process.ExitCode; Stopped = true; process.Dispose();
        }
        lifetime.Stop(); Http.Dispose();
        lock (logGate) log.Dispose();
        try { Directory.Delete(CheckpointDirectory, true); } catch (IOException) { }
    }
}
