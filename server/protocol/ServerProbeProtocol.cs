using System;
using System.Security.Cryptography;

namespace Ball.Network
{
    // Stateless, fixed-size probe on the game UDP socket. No room or admission
    // is created, no client timestamp is trusted, and replies never amplify.
    public static class ServerProbeProtocol
    {
        public const int Size = 24;
        public static byte[] CreateRequest()
        {
            var packet = new byte[Size];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(packet);
            packet[0]=66; packet[1]=80; packet[2]=78; packet[3]=71;
            packet[4]=1; packet[5]=1; packet[6]=packet[7]=0;
            return packet;
        }
        private static bool Header(byte[] packet, byte kind)
        {
            return packet != null && packet.Length == Size && packet[0]==66 && packet[1]==80 &&
                packet[2]==78 && packet[3]==71 && packet[4]==1 && packet[5]==kind && packet[6]==0 && packet[7]==0;
        }
        public static bool IsRequest(byte[] packet) { return Header(packet, 1); }
        public static byte[] CreateReply(byte[] request)
        {
            if (!IsRequest(request)) throw new ArgumentException("Invalid server probe", nameof(request));
            var reply=(byte[])request.Clone(); reply[5]=2; return reply;
        }
        public static bool MatchesReply(byte[] reply, byte[] request)
        {
            if (!Header(reply, 2) || !IsRequest(request)) return false;
            for (int i=8; i<Size; i++) if (reply[i]!=request[i]) return false;
            return true;
        }
    }
}
