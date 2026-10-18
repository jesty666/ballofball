using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class UdpIpv6Checks
{
    public static async Task Run()
    {
        Check(Socket.OSSupportsIPv6, "This host cannot run the required IPv6 socket checks");
        await CheckListener(IPAddress.IPv6Loopback, [IPAddress.IPv6Loopback]);
        await CheckListener(IPAddress.IPv6Any, [IPAddress.IPv6Loopback, IPAddress.Loopback]);
        await CheckListener(null, [IPAddress.Loopback]);
        Console.WriteLine("UDP_IPV6_CHECKS PASS native_ipv6 dual_stack_ipv4_ipv6 canonical_peer_address scope_port_isolation default_ipv4 shutdown_rebind");
    }

    private static async Task CheckListener(IPAddress? bind, IPAddress[] targets)
    {
        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        var directory = Path.Combine(Path.GetTempPath(), "ball-udp-ipv6-check-" + Guid.NewGuid().ToString("N"));
        var store = new RoomCheckpointStore(directory);
        var registry = new RoomRegistry(logs, store);
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var host = new UdpRoomHost(0, registry, new Admission(key), logs.CreateLogger("udp-ipv6"), bindAddress: bind);
        var clients = new List<WireClient>();
        try
        {
            Check(host.BindHost == (bind ?? IPAddress.Any).ToString() && host.DualMode == IPAddress.IPv6Any.Equals(bind),
                "UDP listener did not honor the explicit bind address and dual-mode policy");
            const string roomId = "IPV6-SOCKET";
            var members = targets.Select((_, slot) => new MemberSpec("player-" + slot, slot, "Player " + slot)).ToArray();
            registry.Provision(new RoomSpec(roomId, roomId, 1, "free", members.Length, 0, 1000, members));
            for (int slot = 0; slot < targets.Length; slot++)
            {
                var client = new WireClient(targets[slot], host.Port, (uint)(100 + slot));
                clients.Add(client);
                await client.Hello(roomId, Ticket(key, roomId, members[slot]));
                Check(client.Scene.Ready && client.Scene.ControlledSlot == slot, "IPv6/IPv4 client did not commit a valid baseline");
            }
            var peers = (ConcurrentDictionary<uint, UdpRoomHost.UdpPeer>)typeof(UdpRoomHost)
                .GetField("peers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
            foreach (var client in clients)
            {
                await client.Move();
                var peer = peers[client.ConnectionId];
                Check(peer.Matches(client.Local) && !peer.Matches(new IPEndPoint(client.Local.Address, (client.Local.Port + 1) % 65536)),
                    "UDP peer address matching lost source-port isolation");
                if (client.Local.AddressFamily == AddressFamily.InterNetwork)
                {
                    Check(peer.Matches(new IPEndPoint(client.Local.Address.MapToIPv6(), client.Local.Port)) &&
                        !peer.Matches(new IPEndPoint(IPAddress.Parse("127.0.0.2"), client.Local.Port)),
                        "IPv4-mapped IPv6 peer normalization changed endpoint identity");
                    if (host.DualMode) Check(peer.Remote.Address.IsIPv4MappedToIPv6,
                        "Dual-mode listener did not receive IPv4 through its mapped IPv6 address");
                }
                else
                {
                    var wrongScope = new IPAddress(client.Local.Address.GetAddressBytes(), client.Local.Address.ScopeId + 1);
                    Check(!peer.Matches(new IPEndPoint(wrongScope, client.Local.Port)) &&
                        !peer.Matches(new IPEndPoint(IPAddress.Parse("::2"), client.Local.Port)),
                        "Native IPv6 matching ignored address or interface scope");
                }
            }
            await host.DisposeAsync();
            Check(peers.IsEmpty, "IPv6 UDP shutdown retained active peers");
            using var rebound = new UdpClient((bind ?? IPAddress.Any).AddressFamily);
            if (bind?.AddressFamily == AddressFamily.InterNetworkV6) rebound.Client.DualMode = host.DualMode;
            rebound.Client.Bind(new IPEndPoint(bind ?? IPAddress.Any, host.Port));
        }
        finally
        {
            foreach (var client in clients) client.Dispose();
            await host.DisposeAsync();
            await registry.DisposeAsync();
            await store.DisposeAsync();
            Directory.Delete(directory, true);
        }
    }

    private static string Ticket(string key, string room, MemberSpec member)
    {
        static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var payload = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { roomId = room, roomGeneration = 1,
            member.AccountId, member.PlayerSlot, role = "player", expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30,
            ticketId = Guid.NewGuid().ToString("N") }, new JsonSerializerOptions(JsonSerializerDefaults.Web))));
        return payload + "." + Encode(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(payload)));
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    private sealed class WireClient : IDisposable
    {
        private readonly UdpClient socket;
        private readonly DatagramReliableChannel channel;
        private readonly Queue<Envelope> incoming = new();
        private readonly List<byte[]> packets = new();
        private readonly List<byte[]> delivered = new();
        public uint ConnectionId { get; }
        public IPEndPoint Local { get; }
        public ReplicatedScene Scene { get; } = new();

        public WireClient(IPAddress remote, int port, uint connectionId)
        {
            ConnectionId = connectionId; channel = new DatagramReliableChannel(connectionId);
            socket = new UdpClient(remote.AddressFamily);
            socket.Client.Bind(new IPEndPoint(remote.AddressFamily == AddressFamily.InterNetworkV6 ?
                IPAddress.IPv6Loopback : IPAddress.Loopback, 0));
            socket.Connect(new IPEndPoint(remote, port));
            Local = (IPEndPoint)socket.Client.LocalEndPoint!;
        }

        public async Task Hello(string room, string ticket)
        {
            var hello = new Envelope { ProtocolVersion = 1, RoomId = room, RoomGeneration = 1, Hello = new RoomHello { Ticket = ticket } };
            var packet = channel.Send(hello.ToByteArray(), DatagramProtocol.FlagReliable | DatagramProtocol.FlagHandshake, Now);
            await socket.SendAsync(packet, packet.Length);
            await ReceiveUntil(message => message.Baseline is not null && Scene.Ready);
        }

        public async Task Move()
        {
            var input = new Envelope { ProtocolVersion = 1, RoomId = Scene.RoomId, RoomGeneration = Scene.RoomGeneration,
                SessionGeneration = Scene.SessionGeneration, SubscriptionGeneration = Scene.SubscriptionGeneration,
                BaselineId = Scene.BaselineId, Input = new InputFrame { InputSeq = 1,
                    Steering = SteeringIntent.SetDirection, DirectionX = 32767 } };
            await Send(input);
            var result = await ReceiveUntil(message => message.InputResult?.InputSeq == 1);
            Check(result.InputResult.Result == "processed" && result.InputResult.AppliedTick > 0,
                "IPv6/IPv4 reliable movement did not reach the authoritative simulation");
        }

        private async Task<Envelope> ReceiveUntil(Func<Envelope, bool> predicate)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (true)
            {
                while (incoming.TryDequeue(out var message)) if (predicate(message)) return message;
                var datagram = await socket.ReceiveAsync(timeout.Token);
                Check(DatagramProtocol.TryDecode(datagram.Buffer, out var packet) && packet.ConnectionId == ConnectionId,
                    "IPv6/IPv4 fixture received an invalid or foreign datagram");
                channel.Receive(packet, delivered, Now);
                if ((packet.Flags & DatagramProtocol.FlagReliable) != 0)
                {
                    var ack = channel.Send([], DatagramProtocol.FlagAckOnly, Now);
                    await socket.SendAsync(ack, ack.Length);
                }
                foreach (var payload in delivered)
                {
                    if (payload.Length == 0) continue;
                    var message = Envelope.Parser.ParseFrom(payload);
                    if (message.Baseline is not null || message.Delta is not null)
                    {
                        var committed = Scene.Apply(message);
                        if (committed is not null) await Send(committed);
                    }
                    incoming.Enqueue(message);
                }
            }
        }

        private async Task Send(Envelope message)
        {
            channel.SendMessage(message.ToByteArray(), Now, packets);
            foreach (var packet in packets) await socket.SendAsync(packet, packet.Length);
        }

        private static long Now => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        public void Dispose() => socket.Dispose();
    }
}
