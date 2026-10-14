using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Ball.Network;

internal static class ClientFragmentSendChecks
{
    public static async Task Run()
    {
        const uint connectionId = 0x7143;
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var connection = new RoomConnection();
        var sender = new UdpClient(AddressFamily.InterNetwork);
        sender.Connect((IPEndPoint)receiver.Client.LocalEndPoint!);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(RoomConnection).GetField("udpSocket", flags)!.SetValue(connection, sender);
        typeof(RoomConnection).GetField("udpTransport", flags)!.SetValue(connection, true);
        typeof(RoomConnection).GetField("udpChannel", flags)!.SetValue(connection, new DatagramReliableChannel(connectionId));
        var send = typeof(RoomConnection).GetMethod("SendBytesAsync", flags)!;
        var channel = new DatagramReliableChannel(connectionId);
        var delivered = new List<byte[]>();
        int datagrams = 0;
        foreach (int size in new[] { 1, 1200, 1201, 8193 })
        {
            byte[] payload = Enumerable.Range(0, size).Select(index => (byte)(index * 31)).ToArray();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await (Task)send.Invoke(connection, new object[] { payload, deadline.Token })!;
            int count = size <= DatagramProtocol.MaxPayloadBytes ? 1 : (size + 1191) / 1192;
            var packets = new List<DatagramPacket>();
            for (int i = 0; i < count; i++)
            {
                var received = await receiver.ReceiveAsync(deadline.Token);
                if (!DatagramProtocol.TryDecode(received.Buffer, out var packet) || packet.ConnectionId != connectionId)
                    throw new InvalidOperationException("Invalid client fragmented send");
                packets.Add(packet); datagrams++;
            }
            int deliveries = 0;
            foreach (var packet in packets.AsEnumerable().Reverse())
            {
                channel.Receive(packet, delivered);
                foreach (var message in delivered)
                {
                    if (!message.AsSpan().SequenceEqual(payload)) throw new InvalidOperationException("Client fragment payload mismatch");
                    deliveries++;
                }
                channel.Receive(packet, delivered);
                if (delivered.Count != 0) throw new InvalidOperationException("Duplicate client fragment delivered twice");
            }
            if (deliveries != 1) throw new InvalidOperationException("Client fragment message not delivered once");
        }
        Console.WriteLine("CLIENT_FRAGMENT_SEND_CHECKS PASS payloads=1,1200,1201,8193 datagrams=" + datagrams +
            " reverse_order duplicate_once production_send_path");
    }
}
