using System;
using System.Threading;
using System.Threading.Tasks;

namespace Ball.Network
{
    public sealed class RoomConnectionTicket
    {
        public string Endpoint, UdpEndpoint, Ticket, RoomId;
        public uint RoomGeneration;
    }

    public static class RoomConnector
    {
        // Admission is one-use across both transports. A lost UDP handshake
        // can follow successful admission, so fallback always obtains a new
        // ticket rather than guessing whether the authority consumed it.
        public static async Task<RoomConnection> ConnectAsync(RoomConnectionTicket ticket,
            Func<CancellationToken, Task<RoomConnectionTicket>> freshTicket,
            Func<bool, RoomConnection> createConnection, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!string.IsNullOrEmpty(ticket.UdpEndpoint))
            {
                RoomConnection udp = createConnection(true);udp.VoiceHttpEndpoint=ticket.Endpoint;
                try
                {
                    await udp.ConnectAsync(ticket.UdpEndpoint, ticket.Ticket, ticket.RoomId, ticket.RoomGeneration, cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    return udp;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                { udp.Dispose(); throw; }
                catch { udp.Dispose(); }
                cancellation.ThrowIfCancellationRequested();
                ticket = await freshTicket(cancellation);
                cancellation.ThrowIfCancellationRequested();
            }
            RoomConnection reliable = createConnection(false);reliable.VoiceHttpEndpoint=ticket.Endpoint;
            try
            {
                await reliable.ConnectAsync(ticket.Endpoint, ticket.Ticket, ticket.RoomId, ticket.RoomGeneration, cancellation);
                cancellation.ThrowIfCancellationRequested();
                return reliable;
            }
            catch { reliable.Dispose(); throw; }
        }
    }
}
