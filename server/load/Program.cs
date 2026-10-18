using System.Diagnostics;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;

// Capacity coverage keeps fifty real clients in a free room. Team rooms use
// the production eight-team/five-member policy and do not admit fifty players.
const string roomMode = "free";
const int roomPlayers = 50;
int duration = args.Length > 0 ? int.Parse(args[0]) : 60;
int count = args.Length > 1 ? int.Parse(args[1]) : roomPlayers;
if (duration < 20 || duration > 900 || count < 2 || count > roomPlayers) throw new ArgumentOutOfRangeException(nameof(args));
string reportPath = Path.GetFullPath(args.Length > 2 ? args[2] : "room-load.json");
bool weakNetwork = args.Contains("weak",StringComparer.OrdinalIgnoreCase);
bool mobileProfile = args.Contains("mobile",StringComparer.OrdinalIgnoreCase);
bool mobileCapture = args.Contains("mobile-capture",StringComparer.OrdinalIgnoreCase);
bool mobileWifiOff = args.Contains("mobile-wifi-off",StringComparer.OrdinalIgnoreCase);
bool compactDeltas = !args.Contains("compact-off",StringComparer.OrdinalIgnoreCase);
bool timedDatagrams = !args.Contains("timing-off",StringComparer.OrdinalIgnoreCase);
bool gapReports = args.Contains("gap-reports",StringComparer.OrdinalIgnoreCase);
// Explicit comparison mode; production clients request the independent lane.
bool independentControls = !args.Contains("legacy-input",StringComparer.OrdinalIgnoreCase);
if (mobileProfile && !independentControls) throw new ArgumentException("legacy-input is a desktop comparison; the mobile profile uses production independent controls");
string? hostRetryArgument = args.FirstOrDefault(value => value.StartsWith("host-retry-pump-ms=", StringComparison.OrdinalIgnoreCase));
int hostRetryPumpMillis = hostRetryArgument == null ? 10 :
    int.Parse(hostRetryArgument.Substring("host-retry-pump-ms=".Length));
if (hostRetryPumpMillis < 5 || hostRetryPumpMillis > 50) throw new ArgumentOutOfRangeException(nameof(hostRetryPumpMillis));
string? trafficClassArgument = args.FirstOrDefault(value => value.StartsWith("mobile-tos=", StringComparison.OrdinalIgnoreCase));
int mobileTrafficClass = trafficClassArgument == null ? 0 : int.Parse(trafficClassArgument.Substring("mobile-tos=".Length));
if (mobileTrafficClass < 0 || mobileTrafficClass > 255) throw new ArgumentOutOfRangeException(nameof(mobileTrafficClass));
bool actionStress = args.Contains("actions",StringComparer.OrdinalIgnoreCase);
bool udpHarsh = args.Contains("udp-harsh",StringComparer.OrdinalIgnoreCase);
bool udpLoss = udpHarsh || args.Contains("udp-loss",StringComparer.OrdinalIgnoreCase);
bool udpTransport = udpLoss || args.Contains("udp",StringComparer.OrdinalIgnoreCase);
string? mobileHost = args.FirstOrDefault(value => value.StartsWith("mobile-host=", StringComparison.OrdinalIgnoreCase))?.Substring("mobile-host=".Length);
if (udpTransport && weakNetwork) throw new ArgumentException("weak injects TCP stalls; UDP packet loss is covered by DatagramReliabilityChecks");
if (udpLoss && mobileProfile) throw new ArgumentException("udp-loss covers desktop sockets; mobile UDP uses the unmodified LAN path");
if (mobileCapture && (!mobileProfile || !udpTransport)) throw new ArgumentException("mobile-capture requires the mobile UDP profile");
if (udpTransport && mobileProfile && (!IPAddress.TryParse(mobileHost, out var mobileAddress) || IPAddress.IsLoopback(mobileAddress)))
    throw new ArgumentException("UDP mobile profile requires mobile-host=<computer LAN IPv4>");
int startMass = args.Length > 4 && int.TryParse(args[4],out var requestedMass) ? requestedMass : 16000;
if(startMass<1||startMass>30000) throw new ArgumentOutOfRangeException(nameof(startMass));
if (mobileProfile && (count != 50 || duration < 50)) throw new ArgumentException("Mobile profiling requires 50 seats and at least 50 seconds");
if (weakNetwork && duration < 30) throw new ArgumentException("Weak-network verification requires at least 30 seconds");
if (actionStress && duration < 25) throw new ArgumentException("Action stress requires at least 25 seconds");
string project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
string dotnetName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
string localDotnet = Path.Combine(project, "tools/dotnet", dotnetName);
string userDotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", dotnetName);
string dotnet = Environment.GetEnvironmentVariable("BALL_DOTNET") ?? Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ??
    (File.Exists(localDotnet) ? localDotnet : File.Exists(userDotnet) ? userDotnet : dotnetName);
string adbName = OperatingSystem.IsWindows() ? "adb.exe" : "adb";
string defaultAndroidSdk = OperatingSystem.IsWindows()
    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android/Sdk")
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Android/sdk");
string androidSdk = Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT") ?? Environment.GetEnvironmentVariable("ANDROID_HOME") ?? defaultAndroidSdk;
string sdkAdb = Path.Combine(androidSdk, "platform-tools", adbName);
string adb = Environment.GetEnvironmentVariable("BALL_ADB") ?? (File.Exists(sdkAdb) ? sdkAdb : adbName);
string? adbSerial = Environment.GetEnvironmentVariable("BALL_ADB_SERIAL") ?? Environment.GetEnvironmentVariable("ANDROID_SERIAL");
string internalKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
string ticketKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
using var portReservation = new TcpListener(IPAddress.Loopback, 0);
portReservation.Start(); int port = ((IPEndPoint)portReservation.LocalEndpoint).Port; portReservation.Stop();
using var udpReservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
int udpPort = ((IPEndPoint)udpReservation.Client.LocalEndPoint!).Port; udpReservation.Close();
string endpoint = "http://127.0.0.1:" + port;
await using var proxy = new WeakNetworkProxy(port);
if (weakNetwork) proxy.Start();
using var http = new HttpClient { BaseAddress = new Uri(endpoint), Timeout = TimeSpan.FromSeconds(5) };
http.DefaultRequestHeaders.Add("X-Ball-Internal-Key", internalKey);
string checkpointDirectory = Path.Combine(Path.GetTempPath(), "ball-room-load-" + Guid.NewGuid().ToString("N"));
var start = new ProcessStartInfo(dotnet) {
    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
};
string roomServerDll = Environment.GetEnvironmentVariable("BALL_ROOM_SERVER_DLL") ??
    Path.Combine(project, "server/room/bin/Release/net10.0/Ball.RoomServer.dll");
start.ArgumentList.Add(Path.GetFullPath(roomServerDll));
start.ArgumentList.Add("--urls"); start.ArgumentList.Add(endpoint);
start.Environment["BALL_INTERNAL_KEY"] = internalKey; start.Environment["BALL_TICKET_KEY"] = ticketKey;
start.Environment["BALL_UDP_PORT"] = udpPort.ToString();
start.Environment["BALL_BIND_HOST"] = mobileProfile && udpTransport ? "0.0.0.0" : "127.0.0.1";
start.Environment["BALL_UDP_RETRY_PUMP_MS"] = hostRetryPumpMillis.ToString();
start.Environment["BALL_CHECKPOINT_DIR"] = checkpointDirectory;
if (mobileCapture) start.Environment["BALL_UDP_TRACE"] = "1";
using var host = Process.Start(start) ?? throw new InvalidOperationException("Could not start room host");
var serverErrors = new List<string>();
var serverLog = new ConcurrentQueue<string>();
host.OutputDataReceived += (_, e) => {
    if(e.Data != null) { serverLog.Enqueue(e.Data); while(serverLog.Count>256) serverLog.TryDequeue(out var discarded); }
    if (e.Data?.Contains("Room actor stopped") == true || e.Data?.Contains("UDP room host stopped receiving") == true)
        lock(serverErrors) serverErrors.Add(e.Data);
};
host.ErrorDataReceived += (_, e) => { if (e.Data != null) lock(serverErrors) serverErrors.Add(e.Data); };
host.BeginOutputReadLine(); host.BeginErrorReadLine();
var clients = Enumerable.Range(mobileProfile ? 1 : 0, mobileProfile ? count - 1 : count).Select(slot => new Participant(slot)).ToArray();
var udpProxies = udpLoss ? clients.ToDictionary(p => p.Slot, _ => new DatagramLossProxy(udpPort, udpHarsh)) : new Dictionary<int, DatagramLossProxy>();
var failures = new List<string>();
var pumpTimes = new List<double>();
long processed = 0, rejected = 0, superseded = 0, states = 0, peakBodies = 0, peakFeeds = 0;
long processedControls = 0, rejectedControls = 0, supersededControls = 0;
bool rebaselineRecovered = false, reconnected = false;
bool shortStallRecovered = false;
double shortStallRecoveryMillis = 0, longStallRecoveryMillis = 0;
uint shortStallAuthorityLag = 0, longStallAuthorityLag = 0;
bool weakStopRecovered = false;
uint weakStopSentSequence = 0;
double tickRate = 0, allocated = 0, elapsed = 0;
uint firstTick = 0, finalTick = 0;
var clock = new Stopwatch();
long allocatedStart = 0;
long authorityStartedAt = 0;
bool authorityRateMeasured = false;
string[] skinNames = ["指南针", "番茄", "足球", "西瓜", "南瓜", "青蛙"];
JsonElement? mobileReport = null;
JsonElement? replicationWindow = null;
JsonElement? hostRetryMetrics = null;
Process? deviceCapture = null;
Task<string>? captureOutput = null, captureErrors = null;
string? capturePath = null;
string deviceCapturePath = "/data/local/tmp/ball-room-" + udpPort + ".pcap";
ProcessStartInfo AdbInvocation(params string[] arguments) {
    var invocation = new ProcessStartInfo(adb) {
        UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true
    };
    if (!string.IsNullOrWhiteSpace(adbSerial)) {
        invocation.ArgumentList.Add("-s"); invocation.ArgumentList.Add(adbSerial);
    }
    foreach (string argument in arguments) invocation.ArgumentList.Add(argument);
    return invocation;
}
async Task<string> Adb(params string[] arguments) {
    var invocation = AdbInvocation(arguments);
    using var process=Process.Start(invocation) ?? throw new IOException("ADB unavailable");
    var output=process.StandardOutput.ReadToEndAsync(); var error=process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync(); string result=await output; await error;
    if(process.ExitCode!=0) throw new IOException("ADB fixture operation failed: "+arguments[0]);
    return result;
}

string Ticket(int slot) {
    string payload = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new {
        roomId="LOAD", roomGeneration=1, accountId="load-"+slot, playerSlot=slot, role="player",
        expiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30, ticketId=Guid.NewGuid().ToString()
    })).TrimEnd('=').Replace('+','-').Replace('/','_');
    string signature = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(ticketKey),Encoding.ASCII.GetBytes(payload)))
        .TrimEnd('=').Replace('+','-').Replace('/','_');
    return payload+"."+signature;
}
async Task Connect(Participant player) {
    player.PreviousUdpRetries += player.Connection.UdpRetransmissions;
    player.PreviousUdpFragments += player.Connection.UdpReceivedFragments;
    player.PreviousFastRetries += player.Connection.UdpFastRetransmissions;
    player.PreviousGapRequests += player.Connection.UdpExplicitGapRequests;
    player.PreviousSkippedStates += player.Connection.Scene.SkippedStates;
    player.PreviousBaselineCommits += player.Connection.BaselineCommits;
    player.PreviousCompactUpdates += player.Connection.CompactEntityUpdates;
    player.Connection.Dispose(); player.Connection = new RoomConnection { CompactDeltas = compactDeltas, TimedDatagrams = timedDatagrams,
        GapReports = gapReports, IndependentControls = independentControls }; player.LastInput = 0; player.LastControl = 0; player.LastState = 0;
    int sessionNumber=++player.SessionNumber;
    uint lastSubmittedSplit=0;
    var submittedSplits=new Dictionary<uint,uint>();
    var weakStopControls=new HashSet<uint>();
    player.Connection.InputProcessed += result => {
        if (!player.Connection.IndependentControlsEnabled && player.Slot == 0 && weakStopSentSequence != 0 &&
            result.InputSeq == weakStopSentSequence && result.Result == "processed") weakStopRecovered = true;
        player.Results++;
        player.ResultLatencies.Add(player.Connection.LastInputResultLatencyMillis);
        if(result.Result=="processed")
        {
            player.AuthorityQueueLatencies.Add(player.Connection.LastInputQueueMillis);
            player.MailboxLatencies.Add(player.Connection.LastInputMailboxMillis);
            player.SimulationLatencies.Add(player.Connection.LastInputSimulationMillis);
            player.SendQueueLatencies.Add(player.Connection.LastInputSendQueueMillis);
            player.ReceiveQueueLatencies.Add(player.Connection.LastInputReceiveQueueMillis);
            player.TransportLatencies.Add(Math.Max(0, player.Connection.LastInputResultLatencyMillis -
                player.Connection.LastInputQueueMillis - player.Connection.LastInputMailboxMillis -
                player.Connection.LastInputSendQueueMillis - player.Connection.LastInputReceiveQueueMillis));
            player.InputTimings.Add(new Participant.InputTiming(player.Connection.LastInputResultLatencyMillis,
                player.Connection.LastInputMailboxMillis, player.Connection.LastInputQueueMillis,
                player.Connection.LastInputSendQueueMillis, player.Connection.LastInputReceiveQueueMillis,
                player.TransportLatencies[^1]));
        }
        if (submittedSplits.Remove(result.InputSeq,out uint actionSequence))
        {
            ulong action=((ulong)sessionNumber<<32)|actionSequence;
            if (result.Result == "processed") {
                if (!player.AcknowledgedSplits.Add(action)) failures.Add("duplicate_split_result slot="+player.Slot);
                player.SplitResultLatencies.Add(player.Connection.LastInputResultLatencyMillis);
            }
            else if (result.Result == "resync_rejected") player.ResyncRejectedSplits.Add(action);
            else player.FailedSplits.Add(action);
        }
        if (result.Result=="processed") {
            processed++; player.Processed++;
            if (result.InputSeq<=player.LastInput) failures.Add("input_order slot="+player.Slot);
            player.LastInput=result.InputSeq;
        } else if (result.Result == "superseded") { superseded++; player.Superseded++; }
        else rejected++;
    };
    player.Connection.InputSubmitted += input => {
        if (player.Connection.IndependentControlsEnabled && (input.InputSeq == 0 || input.InputSeq != input.SplitActionSeq || input.SplitActionSeq <= lastSubmittedSplit))
            failures.Add("split_submission_sequence slot="+player.Slot);
        if(input.SplitActionSeq>lastSubmittedSplit)
        { submittedSplits.Add(input.InputSeq,input.SplitActionSeq); lastSubmittedSplit=input.SplitActionSeq; }
        if (!player.Connection.IndependentControlsEnabled && weakNetwork && player.Slot == 0 && clock.Elapsed.TotalSeconds >= 6.7 && clock.Elapsed.TotalSeconds < 9.5 &&
            input.Steering == SteeringIntent.Stop && !input.FeedHeld) weakStopSentSequence = input.InputSeq;
    };
    player.Connection.ControlSubmitted += control => {
        player.SubmittedControls++;
        if (weakNetwork && player.Slot == 0 && clock.Elapsed.TotalSeconds >= 6.7 && clock.Elapsed.TotalSeconds < 9.5 &&
            control.Steering == SteeringIntent.Stop && !control.FeedHeld) {
            weakStopControls.Add(control.ControlSeq);
            if (weakStopSentSequence == 0) weakStopSentSequence = control.ControlSeq;
        }
    };
    player.Connection.ControlProcessed += result => {
        player.ControlResults++;
        // Confirmation can skip superseded/lost control sequences. It never
        // acknowledges or drains a reliable split action.
        if (result.ControlSeq <= player.LastControl) failures.Add("control_order slot="+player.Slot);
        player.LastControl = result.ControlSeq;
        if (result.Result == "processed") {
            processedControls++; player.ProcessedControls++;
            if (player.Slot == 0 && weakStopControls.Contains(result.ControlSeq)) weakStopRecovered = true;
            if (player.Connection.LastControlTimingAvailable) {
                double total = player.Connection.LastControlResultLatencyMillis;
                double authority = player.Connection.LastControlQueueMillis;
                double mailbox = player.Connection.LastControlMailboxMillis;
                double sendQueue = player.Connection.LastControlSendQueueMillis;
                double receiveQueue = player.Connection.LastControlReceiveQueueMillis;
                double transport = Math.Max(0, total - authority - mailbox - sendQueue - receiveQueue);
                player.ControlResultLatencies.Add(total); player.ControlAuthorityQueueLatencies.Add(authority);
                player.ControlMailboxLatencies.Add(mailbox); player.ControlSimulationLatencies.Add(player.Connection.LastControlSimulationMillis);
                player.ControlSendQueueLatencies.Add(sendQueue); player.ControlReceiveQueueLatencies.Add(receiveQueue);
                player.ControlTransportLatencies.Add(transport);
                player.ControlTimings.Add(new Participant.InputTiming(total, mailbox, authority, sendQueue, receiveQueue, transport));
            } else player.MissingControlTimings++;
        } else if (result.Result == "superseded") { supersededControls++; player.SupersededControls++; }
        else { rejectedControls++; player.RejectedControls++; }
    };
    player.Connection.ProtocolError += code => { failures.Add("protocol slot="+player.Slot+" code="+code); };
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    int clientPort = weakNetwork && player.Slot == 0 ? proxy.Port : port;
    string address = udpTransport ? "udp://127.0.0.1:" + (udpLoss ? udpProxies[player.Slot].Port : udpPort) : "ws://127.0.0.1:"+clientPort+"/rooms/LOAD";
    await player.Connection.ConnectAsync(address,Ticket(player.Slot),"LOAD",1,timeout.Token);
}
try {
    bool ready = false;
    for (int attempt=0; attempt<100; attempt++) {
        if(host.HasExited) throw new InvalidOperationException("Host exited during startup");
        try { using var health=await http.GetAsync("/health"); if(health.IsSuccessStatusCode) {ready=true;break;} } catch(HttpRequestException) { }
        await Task.Delay(50);
    }
    if(!ready) throw new TimeoutException("Host readiness timed out");
    var specification=new {
        requestId=Guid.NewGuid().ToString(), roomId="LOAD", roomGeneration=1, mode=roomMode, players=roomPlayers,
        foodCount=2850, playerStartMass=startMass, allowSpectators=true,
        members=Enumerable.Range(0,count).Select(slot=>new { accountId="load-"+slot,playerSlot=slot,
            nickname=mobileProfile ? skinNames[slot%skinNames.Length]+" "+slot : "Load "+slot }).ToArray()
    };
    using var prepared=await http.PostAsJsonAsync("/internal/rooms/prepare",specification);
    prepared.EnsureSuccessStatusCode();
    var prepareResponse=await prepared.Content.ReadFromJsonAsync<JsonElement>();
    using var provision=await http.PostAsJsonAsync("/internal/rooms",new {
        spec=specification, permit=prepareResponse.GetProperty("permit")
    });
    provision.EnsureSuccessStatusCode();
    // Join together so later clients do not leave early baselines unpumped
    // throughout a latency-heavy, sequential admission phase.
    await Task.WhenAll(clients.Select(Connect));
    if (mobileProfile) {
        if (mobileCapture) {
            var captureStart = AdbInvocation("shell",
                "su -c 'timeout " + (duration + 10) + " tcpdump -i any -n -s 0 -U -w " + deviceCapturePath + " udp port " + udpPort + "'");
            deviceCapture = Process.Start(captureStart) ?? throw new IOException("Mobile packet capture did not start");
            captureOutput = deviceCapture.StandardOutput.ReadToEndAsync();
            captureErrors = deviceCapture.StandardError.ReadToEndAsync();
            await Task.Delay(700);
            if (deviceCapture.HasExited) throw new IOException("Mobile packet capture exited during startup");
        }
        string fixturePath=Path.Combine(project,"work/network-profile-config.json");
        string devicePath="/storage/emulated/0/Android/data/org.cellgarden.offline/files/";
        if (!udpTransport) await Adb("reverse","tcp:"+port,"tcp:"+port);
        await File.WriteAllTextAsync(fixturePath,JsonSerializer.Serialize(new {
            wifiLowLatency=!mobileWifiOff,
            udpTrafficClass=mobileTrafficClass,
            compactDeltas,
            timedDatagrams,
            gapReports,
            admission=new { endpoint="ws://127.0.0.1:"+port+"/rooms/LOAD",
                udpEndpoint=udpTransport ? "udp://"+mobileHost+":"+udpPort : "",roomId="LOAD",roomGeneration=1,protocolVersion=1,playerSlot=0,role="player",ticket=Ticket(0) }
        }));
        try { await Adb("push",fixturePath,devicePath+"network-profile-config.json"); }
        finally { File.Delete(fixturePath); }
        await Adb("shell","rm","-f",devicePath+"network-profile-report.json",devicePath+"network-profile.png");
        await Adb("shell","am","force-stop","org.cellgarden.offline");
        await Adb("shell","am","start","-n","org.cellgarden.offline/com.unity3d.player.UnityPlayerActivity",
            "--ez","ballNetworkSmoke","false","--ez","ballNetworkProfile","true");
        Console.WriteLine("MOBILE_PROFILE_STARTED seats=50 desktop_clients=49");
    }
    var startingStatuses = await http.GetFromJsonAsync<JsonElement>("/internal/rooms");
    firstTick = startingStatuses.EnumerateArray().Single(room => room.GetProperty("roomId").GetString() == "LOAD").GetProperty("tick").GetUInt32();
    authorityStartedAt = Stopwatch.GetTimestamp();
    clock.Start();
    if (weakNetwork) proxy.BeginImpairment();
    allocatedStart=GC.GetTotalAllocatedBytes();
    long nextInput=0, nextProgress=0;
    uint stalledBaseline=0, shortStallState=0;
    uint downlinkBaseline=0;
    while(clock.Elapsed.TotalSeconds<duration) {
        double seconds=clock.Elapsed.TotalSeconds;
        bool send=clock.ElapsedMilliseconds>=nextInput;
        if(send) nextInput=clock.ElapsedMilliseconds+40;
        long before=Stopwatch.GetTimestamp();
        foreach(var player in clients) {
            // Latest snapshots can recover a short pump stall without a baseline.
            if(player.Slot==(mobileProfile?2:0) && seconds>=10 && seconds<11.5) {
                if(stalledBaseline==0) stalledBaseline=player.Connection.Scene.BaselineId;
                if(shortStallState==0) shortStallState=player.Connection.Scene.StateId;
                continue;
            }
            // Exceed the acknowledged-state age limit separately on the latest lane.
            if(udpTransport && player.Slot==(mobileProfile?2:0) && seconds>=5.5 && seconds<8.5) {
                if(stalledBaseline==0) stalledBaseline=player.Connection.Scene.BaselineId;
                continue;
            }
            // Socket destruction is an explicit interruption, followed by a fresh ticket.
            if(player.Slot==1 && seconds>=14 && !reconnected) {
                uint generation=player.Connection.Scene.SessionGeneration;
                await Connect(player); reconnected=true; player.ExpectedGeneration=generation+1;
            }
            player.PumpPresentation(seconds);
            if(player.Connection.Failure!=null) throw new InvalidOperationException("connection slot="+player.Slot+" "+player.Connection.Failure+
                (udpLoss ? " fixture="+udpProxies[player.Slot].Failure : ""));
            var scene=player.Connection.Scene;
            if(!scene.Ready) continue;
            if(player.Connection.IndependentControlsEnabled != independentControls)
                throw new InvalidOperationException("Independent-control negotiation differs from request slot="+player.Slot);
            finalTick=Math.Max(finalTick,scene.ServerTick);
            if(scene.StateId!=player.LastState) { states++;player.Committed++;player.LastState=scene.StateId; }
            if(player.Slot==(mobileProfile?2:0) && !player.Connection.Resynchronizing) {
                bool shortCandidate=!shortStallRecovered && shortStallState!=0 && seconds>=11.5 && seconds<14.5 && scene.StateId!=shortStallState;
                bool longCandidate=!rebaselineRecovered && stalledBaseline!=0 && scene.BaselineId>stalledBaseline &&
                    seconds>=(udpTransport?8.5:11.5) && seconds<(udpTransport?10:14.5);
                if(shortCandidate || longCandidate) {
                    var statuses=await http.GetFromJsonAsync<JsonElement>("/internal/rooms");
                    uint authorityTick=statuses.EnumerateArray().Single(room=>room.GetProperty("roomId").GetString()=="LOAD").GetProperty("tick").GetUInt32();
                    uint lag=authorityTick>=scene.ServerTick?authorityTick-scene.ServerTick:0;
                    if(lag<=8) {
                        if(shortCandidate) { shortStallRecovered=true; shortStallRecoveryMillis=(seconds-11.5)*1000; shortStallAuthorityLag=lag; }
                        if(longCandidate) { rebaselineRecovered=true; longStallRecoveryMillis=(seconds-(udpTransport?8.5:11.5))*1000; longStallAuthorityLag=lag; }
                    }
                }
            }
            if(player.ExpectedGeneration!=0 && scene.SessionGeneration!=player.ExpectedGeneration) throw new InvalidOperationException("Reconnect generation mismatch");
            int bodies=scene.Bodies.Count(b=>b.Active), feeds=scene.Pellets.Skip(scene.Config.FoodCount).Count(p=>p.Active);
            peakBodies=Math.Max(peakBodies,bodies); peakFeeds=Math.Max(peakFeeds,feeds);
            player.ObserveLifecycle(scene,bodies,feeds);
            if (weakNetwork && player.Slot == 0) {
                if (seconds >= 12 && downlinkBaseline == 0) downlinkBaseline = scene.BaselineId;
                if (seconds >= 13.6 && downlinkBaseline != 0 && scene.BaselineId > downlinkBaseline) player.DownlinkRecovered = true;
            }
            if(send) {
                bool weakStop = weakNetwork && player.Slot == 0 && seconds >= 6.7 && seconds < 9.5;
                if (weakStop && player.StopSubmitted) continue;
                int splitStage=(int)Math.Min(4,Math.Floor(seconds));
                bool split=seconds<6 && player.SplitStage<splitStage;
                if (actionStress)
                {
                    // Repeated stages exercise split slot reuse and the feed
                    // stream together. Use a smaller start mass for merge tests.
                    splitStage=seconds<2 ? 0 : Math.Min(8,1+(int)Math.Floor((seconds-2)/2.5));
                    split=splitStage>player.SplitStage;
                }
                if(split) player.SplitStage=splitStage;
                int splitRequests = split ? 1 : 0;
                if (weakNetwork && player.Slot == 0 && seconds >= 6.1 && seconds < 6.8) {
                    // Ordinary controls no longer fill the six action slots.
                    // A synthetic ten-click burst deliberately fills them and
                    // leaves four reliable splits pending before the new Stop.
                    int stage = independentControls ? 10 : Math.Min(3, 1 + (int)((seconds - 6.1) / .2));
                    if (stage > player.WeakSplitStage) {
                        splitRequests += stage - player.WeakSplitStage;
                        player.WeakSplitStage = stage;
                    }
                }
                player.ExpectedSplits += splitRequests; player.SplitCommands += splitRequests;
                double angle=seconds*.11+player.Slot*.37;
                // Stop is submitted once while the uplink is held. The new
                // control lane may reaffirm it, but later movement cannot
                // provide a false positive for this specific Stop receipt.
                bool feed = actionStress ? seconds >= 2 && seconds < duration - 2 : seconds>=5 && !(weakNetwork && seconds>=6.7 && seconds<8);
                if(weakStop) feed=false;
                if (feed) player.FeedCommands++;
                for (int request = 0; request < Math.Max(1, splitRequests); request++)
                    player.Connection.Submit(new PlayerCommand {
                        Direction=weakStop ? new V2() : new V2((float)Math.Cos(angle),(float)Math.Sin(angle)),
                        Split=request < splitRequests, SplitRatio=.5f, Feed=feed,
                        TargetRelativeFeed=true, CenteredFeed=false
                    });
                if (weakStop) {
                    player.StopSubmitted = true;
                }
                player.PeakInFlight = Math.Max(player.PeakInFlight, player.Connection.InFlightInputCount);
                player.PeakPendingSplits = Math.Max(player.PeakPendingSplits, player.Connection.PendingSplitActionCount);
            }
        }
        pumpTimes.Add(Stopwatch.GetElapsedTime(before).TotalMilliseconds);
        if(clock.ElapsedMilliseconds>=nextProgress) {
            nextProgress=clock.ElapsedMilliseconds+10000;
            Console.WriteLine("LOAD_PROGRESS seconds="+seconds.ToString("F1")+" tick="+finalTick+" processed_inputs="+processed+
                " processed_controls="+processedControls+" states="+states+" peak_visible_bodies="+peakBodies);
        }
        await Task.Delay(5);
    }
    elapsed=clock.Elapsed.TotalSeconds; allocated=GC.GetTotalAllocatedBytes()-allocatedStart;
    tickRate=(finalTick-firstTick)/elapsed;
    if(clients.Any(p=>(independentControls ? p.ProcessedControls : p.Processed)<100||p.Committed<100))
        failures.Add("Client failed to sustain "+(independentControls ? "independent controls" : "legacy inputs")+" and commits");
    if(rejectedControls != 0) failures.Add("Authority rejected independent controls");
    if(clients.Any(p=>p.PresentationChecks==0)) failures.Add("Owned fragment presentation continuity was not exercised");
    if(!rebaselineRecovered) failures.Add("Stalled client did not recover with a new baseline");
    if(!shortStallRecovered) failures.Add("Short pump stall did not recover to within 8 authority ticks in 3 seconds");
    if(!reconnected) failures.Add("Reconnect was not exercised");
    if(udpTransport && clients.Any(p => !p.Connection.UsesUdp || p.PreviousUdpFragments + p.Connection.UdpReceivedFragments == 0))
        failures.Add("UDP fragmented state transport was not exercised for every desktop client");
    if (weakNetwork) {
        var weak = clients[0];
        if (weak.PeakInFlight != 6 || weak.PeakPendingSplits == 0) failures.Add("Input flow-control saturation and queued split actions were not exercised");
        int weakBurstCount = independentControls ? 10 : 3;
        if (weak.WeakSplitStage != weakBurstCount || (!actionStress && weak.ExpectedSplits != 4 + weakBurstCount) ||
            weak.AcknowledgedSplits.Count != weak.ExpectedSplits) failures.Add("Split actions lost while flow-controlled");
        if (!weak.DownlinkRecovered) failures.Add("Downlink stall did not recover through a replacement baseline");
        if (!weakStopRecovered) failures.Add("Pending Stop/feed release did not receive authority execution result after uplink recovery");
    }
    if (clients.Any(player=>player.ExpectedSplits != player.AcknowledgedSplits.Count + player.ResyncRejectedSplits.Count + player.FailedSplits.Count))
        failures.Add("A reliable split action has no accounted result");
    if (clients.Any(player=>player.FailedSplits.Count != 0)) failures.Add("A reliable split action failed or was superseded");
    if (clients.Any(player=>player.ResyncRejectedSplits.Count != 0)) failures.Add("An established-session split action was rejected during resync");
    if (actionStress)
    {
        if (clients.Sum(player=>player.SplitCommands) < count * 4L)
            failures.Add("Action stress did not submit enough split commands");
        if (clients.Sum(player=>player.FeedCommands) < count * 100L)
            failures.Add("Action stress did not submit sustained feed commands");
        if (clients.Sum(player=>player.BodyBirths) == 0 || clients.Sum(player=>player.FeedBirths) == 0)
            failures.Add("Action stress did not observe replicated entity births");
    }
    var roomStatuses=await http.GetFromJsonAsync<JsonElement>("/internal/rooms");
    replicationWindow=roomStatuses.EnumerateArray().Single(room=>room.GetProperty("roomId").GetString()=="LOAD").Clone();
    finalTick=replicationWindow.Value.GetProperty("tick").GetUInt32();
    tickRate=(finalTick-firstTick)/Stopwatch.GetElapsedTime(authorityStartedAt).TotalSeconds;
    authorityRateMeasured=true;
    hostRetryMetrics = await http.GetFromJsonAsync<JsonElement>("/internal/udp-metrics");
    if (hostRetryMetrics.Value.GetProperty("retryPumpMillis").GetInt32() != hostRetryPumpMillis)
        failures.Add("Host retry pump differs from requested interval");
    if(tickRate<23) failures.Add("Authority tick rate below 23Hz: "+tickRate.ToString("F2"));
    if(udpLoss && udpProxies.Values.Any(p => p.Drops == 0 || p.Duplicates == 0 || p.Delayed == 0 || p.Failure != null))
        failures.Add("UDP loss/reorder fixture was not exercised cleanly for every desktop client");
    if(udpHarsh && udpProxies.Values.Any(p => p.BurstDrops == 0 || p.AckDrops == 0))
        failures.Add("UDP burst/ACK loss fixture was not exercised for every desktop client");
    if(replicationWindow.Value.GetProperty("peakUncommittedStates").GetInt32()>
            replicationWindow.Value.GetProperty(udpTransport ? "maxLatestUncommittedStates" : "maxUncommittedStates").GetInt32() ||
        replicationWindow.Value.GetProperty("peakUncommittedBytes").GetInt32()>
            replicationWindow.Value.GetProperty("maxUncommittedDeltaBytes").GetInt32())
        failures.Add("Replication window exceeded fixture state/byte bounds");
    long observedCompact = clients.Sum(p => p.PreviousCompactUpdates + p.Connection.CompactEntityUpdates);
    if(compactDeltas ? observedCompact == 0 : observedCompact != 0)
        failures.Add("Desktop compact updates did not match negotiated mode");
    if (mobileProfile) {
        string mobilePath=Path.Combine(Path.GetDirectoryName(reportPath)!,Path.GetFileNameWithoutExtension(reportPath)+"_mobile.json");
        await Adb("pull","/storage/emulated/0/Android/data/org.cellgarden.offline/files/network-profile-report.json",mobilePath);
        await Adb("pull","/storage/emulated/0/Android/data/org.cellgarden.offline/files/network-profile.png",Path.ChangeExtension(mobilePath,"png"));
        using var mobileJson=JsonDocument.Parse(await File.ReadAllTextAsync(mobilePath));
        mobileReport=mobileJson.RootElement.Clone();
        if(!mobileReport.Value.GetProperty("passed").GetBoolean()) failures.Add("Mobile render profile failed");
        if(!mobileReport.Value.TryGetProperty("independentControls", out var mobileIndependent) || !mobileIndependent.GetBoolean() ||
            !mobileReport.Value.TryGetProperty("processedControls", out var mobileControls) || mobileControls.GetInt64() < 100 ||
            mobileReport.Value.GetProperty("rejectedControls").GetInt64() != 0)
            failures.Add("Mobile independent controls were not negotiated or sustained without rejection");
        if(udpTransport && (!mobileReport.Value.GetProperty("usesUdp").GetBoolean() || mobileReport.Value.GetProperty("udpReceivedFragments").GetInt64() == 0))
            failures.Add("Mobile profile did not use fragmented UDP transport");
        if(udpTransport && mobileReport.Value.GetProperty("latestStatesReceived").GetInt64() == 0)
            failures.Add("Mobile profile did not receive latest-state messages");
        if(udpTransport && timedDatagrams && (!mobileReport.Value.GetProperty("udpTimingEnabled").GetBoolean() ||
            mobileReport.Value.GetProperty("udpEchoSamples").GetInt64() == 0))
            failures.Add("Mobile profile did not negotiate or sample timed datagrams");
        if(mobileReport.Value.TryGetProperty("compactDeltas", out var mobileCompact) && mobileCompact.GetBoolean() != compactDeltas)
            failures.Add("Mobile compact mode differs from fixture request");
        if(mobileReport.Value.TryGetProperty("compactEntityUpdates", out var compactUpdates) &&
            (compactDeltas ? compactUpdates.GetInt64() == 0 : compactUpdates.GetInt64() != 0))
            failures.Add("Mobile compact updates did not match negotiated mode");
        if (mobileCapture) {
            string hostTrace = await http.GetStringAsync("/internal/udp-trace");
            await File.WriteAllTextAsync(Path.ChangeExtension(reportPath, ".host-trace.json"), hostTrace);
        }
    }
    lock(serverErrors) failures.AddRange(serverErrors);
} catch(Exception error) { failures.Add(error.ToString()); }
finally {
    if (clock.IsRunning) {
        elapsed = clock.Elapsed.TotalSeconds; allocated = GC.GetTotalAllocatedBytes() - allocatedStart;
        if(!authorityRateMeasured) tickRate = finalTick>=firstTick ? (finalTick - firstTick) / elapsed : 0;
        clock.Stop();
    }
    foreach(var player in clients) player.Connection.Dispose();
    foreach(var fixture in udpProxies.Values) await fixture.DisposeAsync();
    if(!host.HasExited) {host.Kill();await host.WaitForExitAsync();}
    try { Directory.Delete(checkpointDirectory, true); } catch { }
    if (deviceCapture != null) {
        try {
            await deviceCapture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(duration + 15));
            string captureLog = (await captureOutput!) + (await captureErrors!);
            await File.WriteAllTextAsync(Path.ChangeExtension(reportPath, ".capture.log"), captureLog);
            // timeout closes tcpdump after the bounded fixture. Nonzero timeout
            // status is expected; the capture statistics establish validity.
            if (!captureLog.Contains("packets captured")) throw new IOException("Mobile capture statistics missing");
            capturePath = Path.ChangeExtension(reportPath, ".pcap");
            await Adb("pull", deviceCapturePath, capturePath);
            await Adb("shell", "su -c 'rm -f " + deviceCapturePath + "'");
        } catch (Exception error) { failures.Add("Mobile capture failed: " + error.Message); }
        finally { if (!deviceCapture.HasExited) deviceCapture.Kill(); deviceCapture.Dispose(); }
    }
    if(udpTransport && clients.Any(player => player.Connection.UdpTimingEnabled != timedDatagrams ||
        (timedDatagrams && player.Connection.UdpEchoRoundTripSamples == 0))) failures.Add("Client timing negotiation/sample mismatch");
    if(udpTransport && clients.Any(player => player.Connection.UdpGapReportsEnabled != gapReports)) failures.Add("Client gap-report negotiation mismatch");
    pumpTimes.Sort();
    double Percentile(double p)=>pumpTimes.Count==0?0:pumpTimes[(int)Math.Min(pumpTimes.Count-1,Math.Floor(pumpTimes.Count*p))];
    var report=new {
        passed=failures.Count==0, durationSeconds=elapsed, mode=roomMode, capacityPlayers=roomPlayers,
        clients=count, desktopClients=clients.Length, unconnectedAiSlots=roomPlayers-count, playerStartMass=startMass,targetStepMillis=40, tickRate,
        processedInputs=processed,rejectedInputs=rejected,supersededInputs=superseded,committedStates=states,peakVisibleBodies=peakBodies,peakVisibleFeeds=peakFeeds,
        independentControls, processedControls, rejectedControls, supersededControls,
        inputResultScope=independentControls ? "reliable_split_actions_only" : "legacy_combined_movement_feed_split",
        controlResultScope="independent_latest_held_state; cumulative control sequence is separate from FIFO split acknowledgement",
        presentationHistoryChecks=clients.Sum(p=>p.PresentationChecks),
        udpTransport,udpRetransmissions=clients.Sum(p=>p.PreviousUdpRetries+p.Connection.UdpRetransmissions),
        udpReceivedFragments=clients.Sum(p=>p.PreviousUdpFragments+p.Connection.UdpReceivedFragments),
        udpFastRetransmissions=clients.Sum(p=>p.PreviousFastRetries+p.Connection.UdpFastRetransmissions),
        udpExplicitGapRequests=clients.Sum(p=>p.PreviousGapRequests+p.Connection.UdpExplicitGapRequests),
        commitsPerClientSecond=states/Math.Max(.001,elapsed*clients.Length),
        skippedStates=clients.Sum(p=>p.PreviousSkippedStates+p.Connection.Scene.SkippedStates),
        baselineCommits=clients.Sum(p=>p.PreviousBaselineCommits+p.Connection.BaselineCommits),
        compactEntityUpdates=clients.Sum(p=>p.PreviousCompactUpdates+p.Connection.CompactEntityUpdates),
        udpLoss,udpHarsh,udpImpairment=udpLoss ? new { clients=udpProxies.Count,drops=udpProxies.Values.Sum(p=>p.Drops),
            duplicates=udpProxies.Values.Sum(p=>p.Duplicates),delayed=udpProxies.Values.Sum(p=>p.Delayed),
            burstDrops=udpProxies.Values.Sum(p=>p.BurstDrops),ackDrops=udpProxies.Values.Sum(p=>p.AckDrops),
            scope=udpHarsh ? "Every desktop UDP client, both directions: all surviving data/control delayed 60ms; every 11th data packet adds 160ms jitter; every 17th data packet lost; data positions 80..85 of each 97 arrivals lost in bursts; every 19th ACK-only lost; every 13th surviving data packet duplicated. Data includes reliable and latest-state packets. Not bandwidth throttling or a public network." :
                "Every desktop UDP client: drop every 17th data arrival, duplicate every 13th, delay every 11th by 20ms in both directions; data includes reliable and latest-state packets; not bandwidth throttling or a public network." } : null,
        rebaselineRecovered,shortStallRecovered,shortStallRecoveryMillis,longStallRecoveryMillis,shortStallAuthorityLag,longStallAuthorityLag,
        reconnected,clientHarnessAllocatedBytes=allocated,
        pumpLoopP50Millis=Percentile(.5),pumpLoopP95Millis=Percentile(.95),pumpLoopP99Millis=Percentile(.99),
        recentServerLog=failures.Count == 0 ? null : serverLog.ToArray(),
        perClient=clients.Select(p=>new {slot=p.Slot,processed=p.Processed,superseded=p.Superseded,states=p.Committed,results=p.Results,
            independentControls=p.Connection.IndependentControlsEnabled,
            controls=new {submitted=p.SubmittedControls,processed=p.ProcessedControls,rejected=p.RejectedControls,
                superseded=p.SupersededControls,results=p.ControlResults,missingTimingSamples=p.MissingControlTimings,
                timingSamples=p.ControlResultLatencies.Count,
                lastSubmittedSequence=p.Connection.LastSubmittedControlSequence,lastAcknowledgedSequence=p.Connection.LastAcknowledgedControlSequence,
                resultP50Millis=Participant.TimingPercentile(p.ControlResultLatencies,.5),resultP95Millis=Participant.TimingPercentile(p.ControlResultLatencies,.95),
                resultMaxMillis=Participant.TimingPercentile(p.ControlResultLatencies,1),
                authorityQueueP95Millis=Participant.TimingPercentile(p.ControlAuthorityQueueLatencies,.95),mailboxP95Millis=Participant.TimingPercentile(p.ControlMailboxLatencies,.95),
                simulationP95Millis=Participant.TimingPercentile(p.ControlSimulationLatencies,.95),sendQueueP95Millis=Participant.TimingPercentile(p.ControlSendQueueLatencies,.95),
                receiveQueueP95Millis=Participant.TimingPercentile(p.ControlReceiveQueueLatencies,.95),transportAndHostSendP95Millis=Participant.TimingPercentile(p.ControlTransportLatencies,.95),
                slowProcessedControlTiming=p.ControlTimings.Count==0 ? null : Participant.SlowTiming(p.ControlTimings)},
            expectedSplits=p.ExpectedSplits,acknowledgedSplitActions=p.AcknowledgedSplits.Order().Select(action=>new {session=action>>32,sequence=(uint)action}).ToArray(),
            resyncRejectedSplitActions=p.ResyncRejectedSplits.Order().Select(action=>new {session=action>>32,sequence=(uint)action}).ToArray(),
            failedSplitActions=p.FailedSplits.Order().Select(action=>new {session=action>>32,sequence=(uint)action}).ToArray(),
            peakInFlightInputs=p.PeakInFlight,peakPendingSplitActions=p.PeakPendingSplits,downlinkRecovered=p.DownlinkRecovered,
            presentationHistoryChecks=p.PresentationChecks,
            udpRetransmissions=p.PreviousUdpRetries+p.Connection.UdpRetransmissions,
            udpReceivedFragments=p.PreviousUdpFragments+p.Connection.UdpReceivedFragments,
            udpFastRetransmissions=p.PreviousFastRetries+p.Connection.UdpFastRetransmissions,
            udpRtoMillis=p.Connection.UdpRetryTimeoutMillis,
            udpSmoothedRttMillis=p.Connection.UdpSmoothedRttMillis,
            udpEchoSamples=p.Connection.UdpEchoRoundTripSamples,
            udpTimingEnabled=p.Connection.UdpTimingEnabled,
            udpGapReportsEnabled=p.Connection.UdpGapReportsEnabled,udpExplicitGapRequests=p.PreviousGapRequests+p.Connection.UdpExplicitGapRequests,
            skippedStates=p.PreviousSkippedStates+p.Connection.Scene.SkippedStates,
            baselineCommits=p.PreviousBaselineCommits+p.Connection.BaselineCommits,
            sceneQueueP95Millis=p.SceneQueues.Count==0?0:p.SceneQueues.Order().ElementAt((int)((p.SceneQueues.Count-1)*.95)),
            stateSilenceP95Millis=p.StateSilences.Count==0?0:p.StateSilences.Order().ElementAt((int)((p.StateSilences.Count-1)*.95)),
            commitGapP50Millis=p.GapPercentile(.5),commitGapP95Millis=p.GapPercentile(.95),commitGapP99Millis=p.GapPercentile(.99),
            splitCommands=p.SplitCommands,feedCommands=p.FeedCommands,
            bodyBirths=p.BodyBirths,bodyRemovals=p.BodyRemovals,feedBirths=p.FeedBirths,feedRemovals=p.FeedRemovals,
            peakOwnedBodies=p.PeakOwnedBodies,peakVisibleBodies=p.PeakVisibleBodies,peakVisibleFeeds=p.PeakVisibleFeeds,
            authorityQueueP95Millis=p.AuthorityQueueLatencies.Count==0?0:p.AuthorityQueueLatencies.Order().ElementAt((int)((p.AuthorityQueueLatencies.Count-1)*.95)),
            mailboxP95Millis=Participant.P95(p.MailboxLatencies),simulationP95Millis=Participant.P95(p.SimulationLatencies),
            sendQueueP95Millis=Participant.P95(p.SendQueueLatencies),receiveQueueP95Millis=Participant.P95(p.ReceiveQueueLatencies),
            transportAndHostSendP95Millis=Participant.P95(p.TransportLatencies),
            slowProcessedInputTiming=p.SlowInputTiming(),
            splitResultP95Millis=p.SplitResultLatencies.Count==0?0:p.SplitResultLatencies.Order().ElementAt((int)((p.SplitResultLatencies.Count-1)*.95)),
            inputResultP50Millis=p.Percentile(.5),inputResultP95Millis=p.Percentile(.95),inputResultMaxMillis=p.Percentile(1)}).ToArray(),failures,
        actionTotals=new {splitCommands=clients.Sum(p=>p.SplitCommands),feedCommands=clients.Sum(p=>p.FeedCommands),
            expectedSplits=clients.Sum(p=>p.ExpectedSplits),acknowledgedSplits=clients.Sum(p=>p.AcknowledgedSplits.Count),
            resyncRejectedSplits=clients.Sum(p=>p.ResyncRejectedSplits.Count),failedSplits=clients.Sum(p=>p.FailedSplits.Count),
            bodyBirths=clients.Sum(p=>p.BodyBirths),bodyRemovals=clients.Sum(p=>p.BodyRemovals),
            feedBirths=clients.Sum(p=>p.FeedBirths),feedRemovals=clients.Sum(p=>p.FeedRemovals),
            peakOwnedBodies=clients.Max(p=>p.PeakOwnedBodies)},
        scope="Host loopback, one process driving real shared clients; pump timing includes all desktop clients and is not mobile frame time. udpLoss describes injected datagram impairment; mobile UDP uses LAN. Independent controls and reliable split results are measured separately. WebSocket controls remain subject to TCP head-of-line stalls."
        ,weakNetwork,actionStress, compactDeltas, timedDatagrams, gapReports, hostRetryPumpMillis, hostRetryMetrics, weakStopRecovered, impairment = weakNetwork ? proxy.Measurements : null, mobileProfile,mobileReport,mobileCapture,capturePath,replicationWindow
    };
    Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
    await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(report,new JsonSerializerOptions {WriteIndented=true}));
    await File.WriteAllLinesAsync(Path.Combine(Path.GetDirectoryName(reportPath)!, Path.GetFileNameWithoutExtension(reportPath)+"_server.log"),serverLog);
    Console.WriteLine("BALL_ROOM_LOAD "+(failures.Count==0?"PASS":"FAIL")+" report="+reportPath);
}
if(failures.Count!=0) {foreach(string failure in failures) Console.Error.WriteLine(failure);Environment.ExitCode=1;}

sealed class Participant(int slot) {
    public readonly int Slot=slot;
    public RoomConnection Connection=new();
    public uint LastInput,LastState,ExpectedGeneration;
    public uint LastControl;
    public long Processed,Committed,Superseded;
    public long SubmittedControls,ProcessedControls,RejectedControls,SupersededControls,ControlResults,MissingControlTimings;
    public int SplitStage;
    public int SessionNumber;
    public int WeakSplitStage,ExpectedSplits,PeakInFlight,PeakPendingSplits;
    public long Results;
    public long PreviousUdpRetries,PreviousUdpFragments,PreviousFastRetries,PreviousGapRequests;
    public long PreviousSkippedStates,PreviousBaselineCommits,PreviousCompactUpdates;
    public readonly List<double> SceneQueues = new(), StateSilences = new();
    public readonly List<double> CommitGaps = new();
    public double GapPercentile(double p) {
        if(CommitGaps.Count==0) return 0;
        var ordered=CommitGaps.Order().ToArray();
        return ordered[(int)Math.Min(ordered.Length-1,Math.Floor(ordered.Length*p))];
    }
    public long SplitCommands,FeedCommands,BodyBirths,BodyRemovals,FeedBirths,FeedRemovals;
    public int PeakOwnedBodies,PeakVisibleBodies,PeakVisibleFeeds;
    public bool DownlinkRecovered;
    public bool StopSubmitted;
    public long PresentationChecks;
    private readonly Body[] presentedBodies=new Body[16];
    private uint presentationState,presentationTick,presentationBaseline,presentationSubscription,presentationSession;
    private double presentationArrived;
    private float presentationSpan=MatchConfig.Step;
    private int[] previousBodyGenerations=Array.Empty<int>();
    private int[] previousFeedGenerations=Array.Empty<int>();
    private bool lifecycleInitialized;
    public void ObserveLifecycle(ReplicatedScene scene,int visibleBodies,int visibleFeeds)
    {
        PeakVisibleBodies=Math.Max(PeakVisibleBodies,visibleBodies); PeakVisibleFeeds=Math.Max(PeakVisibleFeeds,visibleFeeds);
        if (previousBodyGenerations.Length != scene.Bodies.Length)
            previousBodyGenerations=Enumerable.Repeat(-1,scene.Bodies.Length).ToArray();
        int feedCount=Math.Max(0,scene.Pellets.Length-scene.Config.FoodCount);
        if (previousFeedGenerations.Length != feedCount)
            previousFeedGenerations=Enumerable.Repeat(-1,feedCount).ToArray();
        int owned=0;
        for (int i=0;i<scene.Bodies.Length;i++)
        {
            var body=scene.Bodies[i]; int current=body.Active?body.Generation:-1;
            if (lifecycleInitialized && current!=previousBodyGenerations[i])
            { if (previousBodyGenerations[i]>=0) BodyRemovals++; if (current>=0) BodyBirths++; }
            if (body.Active && body.Owner==Slot) owned++;
            previousBodyGenerations[i]=current;
        }
        for (int i=scene.Config.FoodCount;i<scene.Pellets.Length;i++)
        {
            var pellet=scene.Pellets[i]; int index=i-scene.Config.FoodCount, current=pellet.Active?pellet.LifeGeneration:-1;
            if (lifecycleInitialized && current!=previousFeedGenerations[index])
            { if (previousFeedGenerations[index]>=0) FeedRemovals++; if (current>=0) FeedBirths++; }
            previousFeedGenerations[index]=current;
        }
        PeakOwnedBodies=Math.Max(PeakOwnedBodies,owned);
        lifecycleInitialized=true;
    }
    public void PumpPresentation(double now) {
        var scene=Connection.Scene;
        float alpha=(float)Math.Clamp((now-presentationArrived)/presentationSpan,0,1);
        bool ready=scene.Ready;
        if(ready) Array.Copy(scene.Bodies,Slot*16,presentedBodies,0,16);
        Connection.Pump(alpha);
        if(scene.Ready) StateSilences.Add(Connection.StateSilenceMillis);
        if(!scene.Ready || (scene.StateId==presentationState && scene.BaselineId==presentationBaseline &&
            scene.SubscriptionGeneration==presentationSubscription && scene.SessionGeneration==presentationSession)) return;
        bool reset=presentationState==0 || scene.BaselineId!=presentationBaseline ||
            scene.SubscriptionGeneration!=presentationSubscription || scene.SessionGeneration!=presentationSession;
        if(!reset) CommitGaps.Add((now-presentationArrived)*1000);
        SceneQueues.Add(Connection.LastSceneQueueMillis);
        if(ready && !reset) for(int i=0;i<16;i++) {
            var old=presentedBodies[i]; var current=scene.Bodies[Slot*16+i];
            if(!old.Active || !current.Active || old.Generation!=current.Generation) continue;
            var expected=old.Previous+(old.Position-old.Previous)*alpha;
            if(current.Previous.X!=expected.X || current.Previous.Y!=expected.Y)
                throw new InvalidOperationException("Presentation continuity mismatch slot="+Slot+" fragment="+i);
            PresentationChecks++;
        }
        presentationSpan=NetworkInterpolation.SmoothSpan(presentationSpan,scene.ServerTick-presentationTick,reset);
        presentationArrived=now; presentationState=scene.StateId; presentationTick=scene.ServerTick;
        presentationBaseline=scene.BaselineId; presentationSubscription=scene.SubscriptionGeneration;
        presentationSession=scene.SessionGeneration;
    }
    public readonly HashSet<ulong> AcknowledgedSplits = new();
    public readonly HashSet<ulong> ResyncRejectedSplits = new();
    public readonly HashSet<ulong> FailedSplits = new();
    public readonly List<double> ResultLatencies = new();
    public readonly List<double> AuthorityQueueLatencies = new(), SplitResultLatencies = new();
    public readonly List<double> MailboxLatencies = new(), SimulationLatencies = new(), SendQueueLatencies = new(),
        ReceiveQueueLatencies = new(), TransportLatencies = new();
    public readonly List<double> ControlResultLatencies = new(), ControlAuthorityQueueLatencies = new(),
        ControlMailboxLatencies = new(), ControlSimulationLatencies = new(), ControlSendQueueLatencies = new(),
        ControlReceiveQueueLatencies = new(), ControlTransportLatencies = new();
    public static double P95(List<double> values) => values.Count == 0 ? 0 :
        values.Order().ElementAt((int)((values.Count - 1) * .95));
    public readonly record struct InputTiming(double Total, double Mailbox, double Authority, double SendQueue,
        double ReceiveQueue, double TransportAndHostSend);
    public readonly List<InputTiming> InputTimings = new();
    public readonly List<InputTiming> ControlTimings = new();
    public object SlowInputTiming() => SlowTiming(InputTimings);
    public static object SlowTiming(List<InputTiming> timings)
    {
        var slow = timings.OrderByDescending(item => item.Total).Take(Math.Max(1, (timings.Count + 19) / 20)).ToArray();
        return new { samples = slow.Length, totalMeanMillis = slow.Length == 0 ? 0 : slow.Average(item => item.Total),
            mailboxMeanMillis = slow.Length == 0 ? 0 : slow.Average(item => item.Mailbox),
            authorityMeanMillis = slow.Length == 0 ? 0 : slow.Average(item => item.Authority),
            sendQueueMeanMillis = slow.Length == 0 ? 0 : slow.Average(item => item.SendQueue),
            receiveQueueMeanMillis = slow.Length == 0 ? 0 : slow.Average(item => item.ReceiveQueue),
            transportAndHostSendMeanMillis = slow.Length == 0 ? 0 : slow.Average(item => item.TransportAndHostSend) };
    }
    public double Percentile(double p) => Percentile(ResultLatencies,p);
    public static double? TimingPercentile(List<double> values,double p) => values.Count==0 ? null : Percentile(values,p);
    public static double Percentile(List<double> values,double p) {
        if (values.Count == 0) return 0;
        var ordered = values.Order().ToArray();
        return ordered[(int)Math.Min(ordered.Length - 1, Math.Floor(ordered.Length * p))];
    }
}
