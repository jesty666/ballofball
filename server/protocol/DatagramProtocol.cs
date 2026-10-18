using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Ball.Network
{
    // Shared wire primitive for the optional optimized room transport. The
    // WebSocket path remains the fallback; this layer is intentionally
    // independent of sockets so its wrap and integrity rules are testable.
    public readonly struct DatagramPacket
    {
        public DatagramPacket(uint connectionId, byte flags, ushort sequence, ushort acknowledgement,
            uint acknowledgementBits, byte[] payload, bool hasTiming = false, ulong transmitToken = 0, ulong echoToken = 0)
        {
            ConnectionId = connectionId;
            Flags = flags;
            Sequence = sequence;
            Acknowledgement = acknowledgement;
            AcknowledgementBits = acknowledgementBits;
            Payload = payload ?? Array.Empty<byte>();
            payloadBuffer = Payload;
            PayloadOffset = 0;
            PayloadCount = Payload.Length;
            HasTiming = hasTiming; TransmitToken = transmitToken; EchoToken = echoToken;
        }

        private DatagramPacket(uint connectionId, byte flags, ushort sequence, ushort acknowledgement,
            uint acknowledgementBits, ArraySegment<byte> payload, bool hasTiming, ulong transmitToken, ulong echoToken)
        {
            ConnectionId = connectionId;
            Flags = flags;
            Sequence = sequence;
            Acknowledgement = acknowledgement;
            AcknowledgementBits = acknowledgementBits;
            Payload = Array.Empty<byte>();
            payloadBuffer = payload.Array ?? Array.Empty<byte>();
            PayloadOffset = payload.Array == null ? 0 : payload.Offset;
            PayloadCount = payload.Array == null ? 0 : payload.Count;
            HasTiming = hasTiming; TransmitToken = transmitToken; EchoToken = echoToken;
        }

        public static DatagramPacket Borrowed(uint connectionId, byte flags, ushort sequence, ushort acknowledgement,
            uint acknowledgementBits, ArraySegment<byte> payload, bool hasTiming = false, ulong transmitToken = 0, ulong echoToken = 0)
        {
            return new DatagramPacket(connectionId, flags, sequence, acknowledgement, acknowledgementBits,
                payload, hasTiming, transmitToken, echoToken);
        }

        public uint ConnectionId { get; }
        public byte Flags { get; }
        public ushort Sequence { get; }
        public ushort Acknowledgement { get; }
        public uint AcknowledgementBits { get; }
        public byte[] Payload { get; }
        public int PayloadOffset { get; }
        public int PayloadCount { get; }
        private readonly byte[] payloadBuffer;
        public ArraySegment<byte> PayloadSegment { get { return new ArraySegment<byte>(payloadBuffer ?? Array.Empty<byte>(), PayloadOffset, PayloadCount); } }
        public ReadOnlySpan<byte> PayloadSpan { get { return (payloadBuffer ?? Array.Empty<byte>()).AsSpan(PayloadOffset, PayloadCount); } }
        public bool HasTiming { get; }
        public ulong TransmitToken { get; }
        public ulong EchoToken { get; }
    }

    public static class DatagramProtocol
    {
        public const byte Version = 2;
        public const byte TimedVersion = 3;
        public const byte FlagReliable = 1 << 0;
        public const byte FlagHandshake = 1 << 1;
        public const byte FlagHandshakeAck = 1 << 2;
        public const byte FlagAckOnly = 1 << 3;
        public const byte FlagClose = 1 << 4;
        public const byte FlagAckValid = 1 << 5;
        public const byte FlagFragment = 1 << 6;
        public const byte FlagUnreliable = 1 << 7;
        public const int HeaderBytes = 20;
        public const int TimedHeaderBytes = 36;
        public const int ChecksumBytes = 1;
        public const int MaxPayloadBytes = 1200;
        // IPv6 minimum MTU minus the base IP/UDP and timed protocol headers.
        // Keep the receive limit at 1200 for older peers; new timed sends fit.
        public const int MaxTimedPayloadBytes = 1280 - 40 - 8 - TimedHeaderBytes - ChecksumBytes;
        private const uint Magic = 0x42414C4C; // BALL, network byte order.

        public static byte[] Encode(uint connectionId, byte flags, ushort sequence, ushort acknowledgement,
            uint acknowledgementBits, ReadOnlySpan<byte> payload, bool hasTiming = false, ulong transmitToken = 0, ulong echoToken = 0)
        {
            if (payload.Length > MaxPayloadBytes) throw new ArgumentOutOfRangeException(nameof(payload));
            int headerBytes = hasTiming ? TimedHeaderBytes : HeaderBytes;
            var bytes = new byte[headerBytes + payload.Length + ChecksumBytes];
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0, 4), Magic);
            bytes[4] = hasTiming ? TimedVersion : Version;
            bytes[5] = flags;
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6, 4), connectionId);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10, 2), sequence);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(12, 2), acknowledgement);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(14, 4), acknowledgementBits);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(18, 2), (ushort)payload.Length);
            if (hasTiming)
            {
                BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(20, 8), transmitToken);
                BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(28, 8), echoToken);
            }
            payload.CopyTo(bytes.AsSpan(headerBytes, payload.Length));
            bytes[bytes.Length - 1] = ComputeChecksum(bytes.AsSpan(0, bytes.Length - 1));
            return bytes;
        }

        public static bool TryDecode(ReadOnlySpan<byte> bytes, out DatagramPacket packet)
        {
            if (!TryReadHeader(bytes, out packet)) return false;
            int headerBytes = packet.HasTiming ? TimedHeaderBytes : HeaderBytes;
            packet = new DatagramPacket(packet.ConnectionId, packet.Flags, packet.Sequence, packet.Acknowledgement,
                packet.AcknowledgementBits, bytes.Slice(headerBytes, bytes.Length - headerBytes - ChecksumBytes).ToArray(),
                packet.HasTiming, packet.TransmitToken, packet.EchoToken);
            return true;
        }

        // Header.Payload is empty. The segment borrows the datagram and must
        // be copied before retention in a channel that owns its packet bytes.
        public static bool TryDecodeBorrowed(byte[] bytes, out DatagramPacket header, out ArraySegment<byte> payload)
        {
            payload = default;
            if (!TryReadHeader(bytes, out header)) return false;
            int headerBytes = header.HasTiming ? TimedHeaderBytes : HeaderBytes;
            payload = new ArraySegment<byte>(bytes, headerBytes, bytes.Length - headerBytes - ChecksumBytes);
            return true;
        }

        private static bool TryReadHeader(ReadOnlySpan<byte> bytes, out DatagramPacket packet)
        {
            packet = default;
            if (bytes.Length < HeaderBytes + ChecksumBytes ||
                BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(0, 4)) != Magic ||
                (bytes[4] != Version && bytes[4] != TimedVersion))
                return false;
            bool hasTiming = bytes[4] == TimedVersion;
            int headerBytes = hasTiming ? TimedHeaderBytes : HeaderBytes;
            if (bytes.Length < headerBytes + ChecksumBytes) return false;
            int payloadLength = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(18, 2));
            if (payloadLength > MaxPayloadBytes || bytes.Length != headerBytes + payloadLength + ChecksumBytes ||
                bytes[bytes.Length - 1] != ComputeChecksum(bytes.Slice(0, bytes.Length - 1)))
                return false;
            packet = new DatagramPacket(
                BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(6, 4)), bytes[5],
                BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(10, 2)),
                BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(12, 2)),
                BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(14, 4)),
                Array.Empty<byte>(), hasTiming,
                hasTiming ? BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice(20, 8)) : 0,
                hasTiming ? BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice(28, 8)) : 0);
            return true;
        }

        // This is the reflected form recovered from the official transport
        // path: init 0xff, reflected polynomial 0xe0, xorout 0xff.
        public static byte ComputeChecksum(ReadOnlySpan<byte> bytes)
        {
            byte checksum = 0xff;
            for (int index = 0; index < bytes.Length; index++)
            {
                checksum ^= bytes[index];
                for (int bit = 0; bit < 8; bit++)
                    checksum = (checksum & 1) != 0 ? (byte)((checksum >> 1) ^ 0xe0) : (byte)(checksum >> 1);
            }
            return (byte)(checksum ^ 0xff);
        }
    }

    // Our negotiated ACK extension, not the official game's wire format.
    public static class DatagramGapReport
    {
        public const int HeaderBytes = 8;
        public const int MaxSequences = 64;
        private const uint Magic = 0x47415031; // GAP1, network byte order.

        public static byte[] Capability()
        {
            var payload = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(payload, Magic);
            return payload;
        }

        public static bool IsCapability(ReadOnlySpan<byte> payload)
        { return payload.Length == 4 && BinaryPrimitives.ReadUInt32BigEndian(payload) == Magic; }

        public static byte[] Encode(ushort highestReceived, ReadOnlySpan<ushort> missing)
        {
            if (missing.Length == 0 || missing.Length > MaxSequences) throw new ArgumentOutOfRangeException(nameof(missing));
            var payload = new byte[HeaderBytes + missing.Length * 2];
            BinaryPrimitives.WriteUInt32BigEndian(payload, Magic);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4), highestReceived);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(6), (ushort)missing.Length);
            for (int i = 0; i < missing.Length; i++)
                BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(HeaderBytes + i * 2), missing[i]);
            return payload;
        }

        public static bool TryRead(ReadOnlySpan<byte> payload, out ushort highestReceived, out int count)
        {
            highestReceived = 0; count = 0;
            if (payload.Length < HeaderBytes || BinaryPrimitives.ReadUInt32BigEndian(payload) != Magic) return false;
            highestReceived = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(4));
            count = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(6));
            return count > 0 && count <= MaxSequences && payload.Length == HeaderBytes + count * 2;
        }

        public static ushort Sequence(ReadOnlySpan<byte> payload, int index)
        { return BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(HeaderBytes + index * 2)); }
    }

    public sealed class DatagramAckWindow
    {
        private bool initialized;
        private ushort latest;
        private uint mask;

        public bool HasValue { get { return initialized; } }
        public ushort Latest { get { return latest; } }
        public uint Mask { get { return mask; } }

        public bool Observe(ushort sequence)
        {
            if (!initialized)
            {
                initialized = true;
                latest = sequence;
                mask = 0;
                return true;
            }
            int forward = unchecked((short)(sequence - latest));
            if (forward > 0)
            {
                mask = forward > 32 ? 0 : forward == 32 ? 1u << 31 : (mask << forward) | (1u << (forward - 1));
                latest = sequence;
                return true;
            }
            int behind = unchecked((short)(latest - sequence));
            if (behind >= 1 && behind <= 32)
            {
                uint bit = 1u << (behind - 1);
                bool fresh = (mask & bit) == 0;
                mask |= bit;
                return fresh;
            }
            return false;
        }

        public void GetAcknowledgement(out ushort acknowledgement, out uint acknowledgementBits)
        {
            acknowledgement = latest;
            acknowledgementBits = mask;
        }

        public static bool IsAcknowledged(ushort sequence, ushort acknowledgement, uint acknowledgementBits)
        {
            int behind = unchecked((short)(acknowledgement - sequence));
            return behind == 0 || (behind >= 1 && behind <= 32 && (acknowledgementBits & (1u << (behind - 1))) != 0);
        }
    }

    public enum DatagramTransmissionReason
    {
        ReliableFirst,
        RetryRto,
        RetryFast
    }

    // Local accounting metadata only. AppTag is opaque to the channel and is
    // retained with pending reliable payloads; neither field changes the wire.
    public readonly struct DatagramTransmission
    {
        public DatagramTransmission(byte[] bytes, uint appTag, DatagramTransmissionReason reason)
        { Bytes = bytes; AppTag = appTag; Reason = reason; }

        public byte[] Bytes { get; }
        public uint AppTag { get; }
        public DatagramTransmissionReason Reason { get; }
    }

    // Callers serialize access. Only reliable payloads consume sequence numbers;
    // ACK is the last contiguous packet, bits describe the next 32 packets.
    public sealed class DatagramReliableChannel
    {
        public const int MaxWindow = 4096;
        public const int MaxBufferedBytes = 4 * 1024 * 1024;
        public const int RetryMillis = 100;
        public const int MinimumRetryMillis = 30;
        public const int MaximumRetryMillis = 500;
        private const int FastRetryEvidence = 3;
        public const int MaxAttempts = 12;
        public const int MaxMessageBytes = 256 * 1024;
        private const int FragmentHeaderBytes = 8;
        private sealed class Pending
        {
            public ushort Sequence;
            public byte Flags;
            public byte[] Payload = Array.Empty<byte>();
            public uint AppTag;
            public long SentAt;
            public long DueAt;
            public int RetryDelay;
            public int GapReports;
            public bool FastRetry;
            public bool ExplicitGapRetried;
            public int Attempts;
        }
        private readonly uint connectionId;
        private readonly Dictionary<ushort, Pending> pending = new Dictionary<ushort, Pending>();
        private readonly Dictionary<ushort, DatagramPacket> buffered = new Dictionary<ushort, DatagramPacket>();
        private readonly List<ushort> acknowledged = new List<ushort>();
        private readonly List<ArraySegment<byte>> borrowedDelivered = new List<ArraySegment<byte>>();
        private ushort nextSend, nextReceive;
        private int pendingBytes, bufferedBytes;
        private bool receivedReliable;
        private int smoothedRtt, rttVariance, retryTimeout = RetryMillis;
        private int fastRetryCount;
        private ushort[]? gapSequences;
        private const int TimingHistorySize = 512;
        private struct TimingSample { public ulong Token; public ushort Sequence; public long SentAt; }
        private TimingSample[]? timingHistory;
        private ulong nextTransmitToken = 1, lastReceivedToken;
        private byte[]? assembly;
        private int assemblyOffset;
        public DatagramReliableChannel(uint connectionId, ushort initialSend = 0, ushort initialReceive = 0, bool timed = false, bool gapReports = false)
        {
            this.connectionId = connectionId; nextSend = initialSend; nextReceive = initialReceive;
            if (timed) EnableTiming();
            if (gapReports) EnableGapReports();
        }
        public bool GapReportsEnabled { get { return gapSequences != null; } }
        public long ExplicitGapRequests { get; private set; }
        public void EnableGapReports() { if (gapSequences == null) gapSequences = new ushort[DatagramGapReport.MaxSequences]; }
        public bool TimingEnabled { get { return timingHistory != null; } }
        public long EchoRoundTripSamples { get; private set; }
        public void EnableTiming() { if (timingHistory == null) timingHistory = new TimingSample[TimingHistorySize]; }
        public int PendingCount { get { return pending.Count; } }
        public int BufferedCount { get { return buffered.Count; } }
        // Tracked packet payloads, including fragment headers. These exclude
        // wire headers, reassembly storage and collection/object capacity.
        public int PendingPayloadBytes { get { return pendingBytes; } }
        public int BufferedPayloadBytes { get { return bufferedBytes; } }
        public long Retransmissions { get; private set; }
        public long SentFragments { get; private set; }
        public long ReceivedFragments { get; private set; }
        public long FastRetransmissions { get; private set; }
        public int RetryTimeoutMillis { get { return retryTimeout; } }
        public int SmoothedRttMillis { get { return smoothedRtt; } }
        public int RttVarianceMillis { get { return rttVariance; } }
        public bool HasFastRetries { get { return fastRetryCount != 0; } }

        // Returns the amount of time the caller can sleep before the next
        // retry becomes eligible. A negative value means the window is idle;
        // zero means a fast retry is ready now.
        public int GetRetryWaitMillis(long nowMillis)
        {
            if (fastRetryCount != 0) return 0;
            long due = long.MaxValue;
            foreach (var item in pending.Values)
                if (item.DueAt < due) due = item.DueAt;
            if (due == long.MaxValue) return -1;
            long wait = due - nowMillis;
            if (wait <= 0) return 0;
            return (int)Math.Min(int.MaxValue, wait);
        }

        public List<byte[]> SendMessage(byte[] payload, long nowMillis)
        {
            var packets = new List<byte[]>();
            SendMessage(payload, nowMillis, packets);
            return packets;
        }

        // Collectors are owned by the caller and consumed before the next call.
        public void SendMessage(byte[] payload, long nowMillis, List<byte[]> packets)
        {
            packets.Clear();
            SendMessageCore(payload, nowMillis, packets, null, 0);
        }

        public void SendMessage(byte[] payload, long nowMillis, List<DatagramTransmission> packets, uint appTag = 0)
        {
            packets.Clear();
            SendMessageCore(payload, nowMillis, null, packets, appTag);
        }

        private void SendMessageCore(byte[] payload, long nowMillis, List<byte[]>? packets,
            List<DatagramTransmission>? transmissions, uint appTag)
        {
            if (payload == null || payload.Length > MaxMessageBytes) throw new InvalidDataException("udp_message_limit");
            int payloadLimit = TimingEnabled ? DatagramProtocol.MaxTimedPayloadBytes : DatagramProtocol.MaxPayloadBytes;
            if (payload.Length <= DatagramProtocol.MaxPayloadBytes)
            {
                AddTransmission(packets, transmissions, Send(payload, DatagramProtocol.FlagReliable, nowMillis, appTag),
                    appTag, DatagramTransmissionReason.ReliableFirst);
                return;
            }
            int chunkBytes = payloadLimit - FragmentHeaderBytes;
            int count = (payload.Length + chunkBytes - 1) / chunkBytes;
            if (pending.Count + count > MaxWindow || pendingBytes + payload.Length + count * FragmentHeaderBytes > MaxBufferedBytes)
                throw new InvalidDataException("udp_send_window_limit");
            foreach (var item in pending.Values)
                if (unchecked((ushort)(nextSend - item.Sequence)) + count > MaxWindow) throw new InvalidDataException("udp_send_span_limit");
            if (packets != null && packets.Capacity < count) packets.Capacity = count;
            if (transmissions != null && transmissions.Capacity < count) transmissions.Capacity = count;
            for (int offset = 0; offset < payload.Length; offset += chunkBytes)
            {
                int size = Math.Min(chunkBytes, payload.Length - offset);
                var chunk = new byte[size + FragmentHeaderBytes];
                BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(0, 4), payload.Length);
                BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(4, 4), offset);
                Buffer.BlockCopy(payload, offset, chunk, FragmentHeaderBytes, size);
                AddTransmission(packets, transmissions,
                    Send(chunk, DatagramProtocol.FlagReliable | DatagramProtocol.FlagFragment, nowMillis, appTag),
                    appTag, DatagramTransmissionReason.ReliableFirst);
                SentFragments++;
            }
        }

        public byte[] Send(byte[] payload, byte flags, long nowMillis)
        { return Send(payload, flags, nowMillis, 0); }

        public byte[] Send(byte[] payload, byte flags, long nowMillis, uint appTag)
        {
            if (payload == null || payload.Length > DatagramProtocol.MaxPayloadBytes) throw new InvalidDataException("udp_payload_limit");
            if ((flags & DatagramProtocol.FlagReliable) == 0) return Encode(nextSend, flags, payload, nowMillis);
            if (pending.Count >= MaxWindow || pendingBytes + payload.Length > MaxBufferedBytes)
                throw new InvalidDataException("udp_send_window_limit");
            foreach (var item in pending.Values)
                if (unchecked((ushort)(nextSend - item.Sequence)) >= MaxWindow) throw new InvalidDataException("udp_send_span_limit");
            var entry = new Pending { Sequence = nextSend++, Payload = (byte[])payload.Clone(), Flags = flags, AppTag = appTag,
                SentAt = nowMillis, DueAt = nowMillis + retryTimeout, RetryDelay = retryTimeout, Attempts = 1 };
            pending.Add(entry.Sequence, entry); pendingBytes += payload.Length;
            return Encode(entry.Sequence, entry.Flags, entry.Payload, nowMillis);
        }

        public List<byte[]> Receive(DatagramPacket packet, long? nowMillis = null)
        {
            var delivered = new List<byte[]>();
            Receive(packet, delivered, nowMillis);
            return delivered;
        }

        public void Receive(DatagramPacket packet, List<byte[]> delivered, long? nowMillis = null)
        {
            delivered.Clear();
            ReceiveBorrowed(packet, borrowedDelivered, nowMillis);
            foreach (var payload in borrowedDelivered)
                delivered.Add(payload.AsSpan().ToArray());
        }

        // Delivered segments borrow the datagram backing arrays. The caller
        // must parse or copy them before the next receive call.
        public void ReceiveBorrowed(DatagramPacket packet, List<ArraySegment<byte>> delivered, long? nowMillis = null)
        {
            delivered.Clear();
            if (packet.ConnectionId != connectionId) return;
            if ((packet.Flags & DatagramProtocol.FlagAckValid) != 0 &&
                unchecked((short)(packet.Acknowledgement - (ushort)(nextSend - 1))) <= 0)
            {
                bool hasReport = ValidateGapReport(packet, out ushort highestReported, out int gapCount);
                acknowledged.Clear();
                uint newlyAcknowledgedBits = 0;
                Pending? sample = null;
                foreach (var item in pending.Values)
                {
                    int behind = unchecked((short)(packet.Acknowledgement - item.Sequence));
                    int ahead = unchecked((ushort)(item.Sequence - packet.Acknowledgement - 1));
                    if (behind >= 0 || (ahead < 32 && (packet.AcknowledgementBits & (1u << ahead)) != 0) ||
                        (hasReport && item.Sequence == highestReported))
                    {
                        acknowledged.Add(item.Sequence);
                        if (ahead < 32) newlyAcknowledgedBits |= 1u << ahead;
                        // Our wire has no echoed timestamp. Karn's rule excludes
                        // retransmitted packets; take one fresh sample per ACK.
                        if (item.Attempts == 1 && (sample == null || unchecked((short)(item.Sequence - sample.Sequence)) > 0)) sample = item;
                    }
                }
                if (TimingEnabled && packet.HasTiming)
                    SampleEcho(packet, nowMillis, hasReport, highestReported);
                else if (sample != null && nowMillis.HasValue && nowMillis.Value >= sample.SentAt)
                    UpdateRoundTrip((int)Math.Min(int.MaxValue, nowMillis.Value - sample.SentAt));
                foreach (var item in pending.Values)
                {
                    int behind = unchecked((short)(packet.Acknowledgement - item.Sequence));
                    int ahead = unchecked((ushort)(item.Sequence - packet.Acknowledgement - 1));
                    if (GapReportsEnabled || item.FastRetry || behind >= 0 || ahead >= 31 ||
                        (packet.AcknowledgementBits & (1u << ahead)) != 0) continue;
                    // Count only newly confirmed later packets. Duplicate ACKs
                    // cannot repeatedly promote the same missing packet. Any
                    // later confirmation is in the forward selective bitmap.
                    uint laterBits = newlyAcknowledgedBits >> (ahead + 1);
                    while (laterBits != 0) { item.GapReports++; laterBits &= laterBits - 1; }
                    if (item.GapReports >= FastRetryEvidence) { item.FastRetry = true; fastRetryCount++; }
                }
                foreach (ushort sequence in acknowledged)
                {
                    var item = pending[sequence];
                    if (item.FastRetry) fastRetryCount--;
                    pendingBytes -= item.Payload.Length; pending.Remove(sequence);
                }
                if (hasReport)
                    for (int i = 0; i < gapCount; i++)
                        if (pending.TryGetValue(DatagramGapReport.Sequence(packet.PayloadSpan, i), out var missing) && !missing.ExplicitGapRetried)
                        {
                            // A delayed duplicate report cannot repeatedly retry
                            // the same packet. Subsequent loss uses its RTO.
                            missing.ExplicitGapRetried = true; ExplicitGapRequests++;
                            if (!missing.FastRetry) { missing.FastRetry = true; fastRetryCount++; }
                        }
            }
            if ((packet.Flags & DatagramProtocol.FlagReliable) == 0) return;
            int forward = unchecked((short)(packet.Sequence - nextReceive));
            if (forward < MaxWindow && TimingEnabled && packet.HasTiming && packet.TransmitToken != 0)
                lastReceivedToken = packet.TransmitToken;
            if (forward < 0) return;
            if (forward >= MaxWindow) throw new InvalidDataException("udp_receive_window_limit");
            receivedReliable = true;
            if (!buffered.ContainsKey(packet.Sequence))
            {
                if (bufferedBytes + packet.PayloadCount > MaxBufferedBytes) throw new InvalidDataException("udp_receive_bytes_limit");
                buffered.Add(packet.Sequence, packet); bufferedBytes += packet.PayloadCount;
                if ((packet.Flags & DatagramProtocol.FlagFragment) != 0) ReceivedFragments++;
            }
            while (buffered.TryGetValue(nextReceive, out var ordered))
            {
                buffered.Remove(nextReceive++); bufferedBytes -= ordered.PayloadCount;
                if ((ordered.Flags & DatagramProtocol.FlagFragment) == 0)
                {
                    if (assembly != null) throw new InvalidDataException("udp_fragment_interleaved");
                    delivered.Add(ordered.PayloadSegment);
                }
                else AcceptFragment(ordered.PayloadSpan, delivered);
            }
        }

        private bool ValidateGapReport(DatagramPacket packet, out ushort highest, out int count)
        {
            highest = 0; count = 0;
            if (!GapReportsEnabled || packet.Flags != (DatagramProtocol.FlagAckOnly | DatagramProtocol.FlagAckValid) ||
                !DatagramGapReport.TryRead(packet.PayloadSpan, out highest, out count)) return false;
            int span = unchecked((ushort)(highest - packet.Acknowledgement));
            if (span < 2 || span > MaxWindow || unchecked((short)(highest - (ushort)(nextSend - 1))) > 0) return false;
            int previous = -1;
            for (int i = 0; i < count; i++)
            {
                int ahead = unchecked((ushort)(DatagramGapReport.Sequence(packet.PayloadSpan, i) - packet.Acknowledgement - 1));
                if (ahead <= previous || ahead >= span - 1 ||
                    (ahead < 32 && (packet.AcknowledgementBits & (1u << ahead)) != 0)) return false;
                previous = ahead;
            }
            return true;
        }

        private void AcceptFragment(ReadOnlySpan<byte> payload, List<ArraySegment<byte>> delivered)
        {
            if (payload.Length <= FragmentHeaderBytes) throw new InvalidDataException("udp_fragment_header");
            int total = BinaryPrimitives.ReadInt32BigEndian(payload.Slice(0, 4));
            int offset = BinaryPrimitives.ReadInt32BigEndian(payload.Slice(4, 4));
            int count = payload.Length - FragmentHeaderBytes;
            if (total <= DatagramProtocol.MaxPayloadBytes || total > MaxMessageBytes || offset < 0 || offset > total - count)
                throw new InvalidDataException("udp_fragment_bounds");
            if (assembly == null)
            {
                if (offset != 0) throw new InvalidDataException("udp_fragment_start");
                assembly = new byte[total]; assemblyOffset = 0;
            }
            if (total != assembly.Length || offset != assemblyOffset) throw new InvalidDataException("udp_fragment_order");
            payload.Slice(FragmentHeaderBytes, count).CopyTo(assembly.AsSpan(offset, count)); assemblyOffset += count;
            if (assemblyOffset == total)
            {
                delivered.Add(new ArraySegment<byte>(assembly)); assembly = null; assemblyOffset = 0;
            }
        }

        public List<byte[]> Retry(long nowMillis)
        {
            var packets = new List<byte[]>();
            Retry(nowMillis, packets);
            return packets;
        }

        public void Retry(long nowMillis, List<byte[]> packets)
        {
            packets.Clear();
            RetryCore(nowMillis, packets, null);
        }

        public void Retry(long nowMillis, List<DatagramTransmission> packets)
        {
            packets.Clear();
            RetryCore(nowMillis, null, packets);
        }

        private void RetryCore(long nowMillis, List<byte[]>? packets, List<DatagramTransmission>? transmissions)
        {
            foreach (var item in pending.Values)
            {
                if (!item.FastRetry && nowMillis < item.DueAt) continue;
                if (item.Attempts >= MaxAttempts) throw new InvalidDataException("udp_retransmit_limit");
                var reason = item.FastRetry ? DatagramTransmissionReason.RetryFast : DatagramTransmissionReason.RetryRto;
                if (item.FastRetry) { fastRetryCount--; FastRetransmissions++; }
                item.FastRetry = false; item.GapReports = 0;
                item.RetryDelay = Math.Min(MaximumRetryMillis, item.RetryDelay + retryTimeout / 2);
                item.DueAt = nowMillis + item.RetryDelay;
                item.Attempts++; item.SentAt = nowMillis; Retransmissions++;
                AddTransmission(packets, transmissions, Encode(item.Sequence, item.Flags, item.Payload, nowMillis),
                    item.AppTag, reason);
            }
        }

        private static void AddTransmission(List<byte[]>? packets, List<DatagramTransmission>? transmissions,
            byte[] bytes, uint appTag, DatagramTransmissionReason reason)
        {
            if (packets != null) packets.Add(bytes);
            else transmissions!.Add(new DatagramTransmission(bytes, appTag, reason));
        }

        private void UpdateRoundTrip(int sample)
        {
            // Matches JeUdpSocket::updaterto at RVA 0x8e5a4. Signed shifts
            // deliberately preserve the original rounding for negative deltas.
            if (smoothedRtt != 0)
            {
                int deviation = Math.Abs(sample - smoothedRtt);
                smoothedRtt += (sample - smoothedRtt) >> 3;
                int shift = smoothedRtt - rttVariance <= sample ? 2 : 5;
                rttVariance += (deviation - rttVariance) >> shift;
            }
            else { smoothedRtt = sample; rttVariance = sample >> 1; }
            long estimate = smoothedRtt + Math.Max(10L, 4L * rttVariance);
            retryTimeout = (int)Math.Min(MaximumRetryMillis, Math.Max(MinimumRetryMillis, estimate));
        }

        private void SampleEcho(DatagramPacket packet, long? nowMillis, bool hasReport, ushort highestReported)
        {
            if (packet.EchoToken == 0 || !nowMillis.HasValue) return;
            int index = (int)(packet.EchoToken % TimingHistorySize);
            var sample = timingHistory![index];
            if (sample.Token != packet.EchoToken || nowMillis.Value < sample.SentAt) return;
            int behind = unchecked((short)(packet.Acknowledgement - sample.Sequence));
            int ahead = unchecked((ushort)(sample.Sequence - packet.Acknowledgement - 1));
            if (behind < 0 && (ahead >= 32 || (packet.AcknowledgementBits & (1u << ahead)) == 0) &&
                (!hasReport || sample.Sequence != highestReported)) return;
            // Each transmission has a distinct token, including retries. Keep
            // a bounded history so late original ACKs remain unambiguous.
            timingHistory[index].Token = 0;
            UpdateRoundTrip((int)Math.Min(int.MaxValue, nowMillis.Value - sample.SentAt));
            EchoRoundTripSamples++;
        }

        private byte[] Encode(ushort sequence, byte flags, byte[] payload, long nowMillis)
        {
            ushort ack = unchecked((ushort)(nextReceive - 1)); uint bits = 0;
            int highestAhead = -1;
            if (receivedReliable)
            {
                flags |= DatagramProtocol.FlagAckValid;
                foreach (ushort bufferedSequence in buffered.Keys)
                {
                    int ahead = unchecked((ushort)(bufferedSequence - nextReceive));
                    if (ahead < 32) bits |= 1u << ahead;
                    if (ahead > highestAhead) highestAhead = ahead;
                }
            }
            if (GapReportsEnabled && flags == (DatagramProtocol.FlagAckOnly | DatagramProtocol.FlagAckValid) && payload.Length == 0 && highestAhead > 0)
            {
                int count = 0;
                for (int ahead = 0; ahead < highestAhead && count < gapSequences!.Length; ahead++)
                {
                    ushort missing = unchecked((ushort)(nextReceive + ahead));
                    if (!buffered.ContainsKey(missing)) gapSequences[count++] = missing;
                }
                if (count != 0) payload = DatagramGapReport.Encode(unchecked((ushort)(nextReceive + highestAhead)), gapSequences!.AsSpan(0, count));
            }
            // The 1196..1200-byte single-message band uses the legacy header.
            // Both versions are already accepted after timing negotiation;
            // this keeps the old fragment-total rule (>1200) interoperable
            // while fitting the IPv6 minimum MTU without IP fragmentation.
            bool useTiming = TimingEnabled && payload.Length <= DatagramProtocol.MaxTimedPayloadBytes;
            ulong token = 0;
            if (useTiming && (flags & DatagramProtocol.FlagReliable) != 0)
            {
                if (nextTransmitToken == ulong.MaxValue) throw new InvalidDataException("udp_timing_token_limit");
                token = nextTransmitToken++;
                timingHistory![(int)(token % TimingHistorySize)] = new TimingSample { Token = token, Sequence = sequence, SentAt = nowMillis };
            }
            return DatagramProtocol.Encode(connectionId, flags, sequence, ack, bits, payload, useTiming, token, useTiming ? lastReceivedToken : 0);
        }
    }

    // Latest-value-wins datagram lane. It has an independent sequence space
    // and never enters the reliable retransmission or ordered-delivery window.
    public sealed class DatagramLatestChannel
    {
        private const int ChunkBytes = DatagramProtocol.MaxPayloadBytes - 8;
        private sealed class Assembly
        {
            public byte[] Bytes = Array.Empty<byte>();
            public bool[] Parts = Array.Empty<bool>();
            public int Received, Total, PartCount;
        }
        private readonly Stack<Assembly> assemblyPool = new Stack<Assembly>();
        private readonly List<ArraySegment<byte>> borrowedDelivered = new List<ArraySegment<byte>>();
        private Assembly? deliveredAssembly;
        private readonly Dictionary<ushort, Assembly> assemblies = new Dictionary<ushort, Assembly>();
        private readonly List<ushort> retired = new List<ushort>();
        private bool assemblyHeadInitialized;
        private ushort assemblyHead;
        private readonly uint connectionId;
        private ushort nextSend;
        private bool initialized;
        private ushort latest;

        public DatagramLatestChannel(uint connectionId, ushort initialSend = 0)
        { this.connectionId = connectionId; nextSend = initialSend; }

        public byte[] Send(byte[] payload)
        {
            if (payload == null || payload.Length > DatagramProtocol.MaxPayloadBytes)
                throw new InvalidDataException("udp_latest_payload_limit");
            return DatagramProtocol.Encode(connectionId, DatagramProtocol.FlagUnreliable,
                nextSend++, 0, 0, payload);
        }

        public void SendMessage(byte[] payload, List<byte[]> packets)
        {
            packets.Clear();
            if (payload == null || payload.Length > DatagramReliableChannel.MaxMessageBytes)
                throw new InvalidDataException("udp_latest_message_limit");
            if (payload.Length <= DatagramProtocol.MaxPayloadBytes) { packets.Add(Send(payload)); return; }
            ushort sequence = nextSend++;
            for (int offset = 0; offset < payload.Length; offset += ChunkBytes)
            {
                int count = Math.Min(ChunkBytes, payload.Length - offset);
                var chunk = new byte[count + 8];
                BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(0, 4), payload.Length);
                BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(4, 4), offset);
                Buffer.BlockCopy(payload, offset, chunk, 8, count);
                packets.Add(DatagramProtocol.Encode(connectionId,
                    DatagramProtocol.FlagUnreliable | DatagramProtocol.FlagFragment, sequence, 0, 0, chunk));
            }
        }

        public bool Receive(DatagramPacket packet, List<byte[]> delivered)
        {
            delivered.Clear();
            bool accepted = ReceiveBorrowed(packet, new ArraySegment<byte>(packet.Payload), borrowedDelivered);
            foreach (var payload in borrowedDelivered) delivered.Add(payload.AsSpan().ToArray());
            return accepted;
        }

        // Completed payloads remain valid until the next Receive call. Parse
        // them synchronously; only independently owned messages may be queued.
        public bool ReceiveBorrowed(DatagramPacket packet, ArraySegment<byte> segment, List<ArraySegment<byte>> delivered)
        {
            delivered.Clear();
            if (deliveredAssembly != null) { Recycle(deliveredAssembly); deliveredAssembly = null; }
            if (packet.ConnectionId != connectionId ||
                (packet.Flags & DatagramProtocol.FlagUnreliable) == 0 ||
                (packet.Flags & ~ (DatagramProtocol.FlagUnreliable | DatagramProtocol.FlagFragment)) != 0)
                return false;
            ReadOnlySpan<byte> payload = segment.AsSpan();
            Assembly? completed = null;
            if ((packet.Flags & DatagramProtocol.FlagFragment) != 0)
            {
                if (payload.Length <= 8) throw new InvalidDataException("udp_latest_fragment_header");
                int total = BinaryPrimitives.ReadInt32BigEndian(payload.Slice(0, 4));
                int offset = BinaryPrimitives.ReadInt32BigEndian(payload.Slice(4, 4));
                int count = payload.Length - 8;
                if (total <= DatagramProtocol.MaxPayloadBytes || total > DatagramReliableChannel.MaxMessageBytes ||
                    offset < 0 || offset >= total || offset % ChunkBytes != 0 || count != Math.Min(ChunkBytes, total - offset))
                    throw new InvalidDataException("udp_latest_fragment_bounds");
                if (!assemblyHeadInitialized || unchecked((short)(packet.Sequence - assemblyHead)) > 0)
                {
                    assemblyHeadInitialized = true; assemblyHead = packet.Sequence;
                    Prune(assemblyHead, 7);
                }
                if (unchecked((ushort)(assemblyHead - packet.Sequence)) >= 8) return false;
                if (initialized && unchecked((short)(packet.Sequence - latest)) <= 0) return false;
                Assembly assembly;
                if (!assemblies.TryGetValue(packet.Sequence, out assembly))
                {
                    assembly = assemblyPool.Count == 0 ? new Assembly() : assemblyPool.Pop();
                    if (assembly.Bytes.Length < total) assembly.Bytes = new byte[total];
                    assembly.Total = total; assembly.PartCount = (total + ChunkBytes - 1) / ChunkBytes;
                    if (assembly.Parts.Length < assembly.PartCount) assembly.Parts = new bool[assembly.PartCount];
                    else Array.Clear(assembly.Parts, 0, assembly.Parts.Length);
                    assembly.Received = 0;
                    assemblies.Add(packet.Sequence, assembly);
                }
                if (assembly.Total != total) throw new InvalidDataException("udp_latest_fragment_total");
                int index = offset / ChunkBytes;
                if (assembly.Parts[index]) return false;
                payload.Slice(8).CopyTo(assembly.Bytes.AsSpan(offset, count));
                assembly.Parts[index] = true; assembly.Received++;
                if (assembly.Received != assembly.PartCount) return false;
                completed = assembly; assemblies.Remove(packet.Sequence);
                segment = new ArraySegment<byte>(assembly.Bytes, 0, total);
            }
            else if (initialized && unchecked((short)(packet.Sequence - latest)) <= 0) return false;
            initialized = true; latest = packet.Sequence;
            // Small states advance this lane too. Leaving the reassembly head
            // at the last large state makes a later fragmented state appear
            // older after half a ushort cycle of unfragmented messages.
            if (!assemblyHeadInitialized || unchecked((short)(latest - assemblyHead)) > 0)
            {
                assemblyHeadInitialized = true; assemblyHead = latest;
            }
            deliveredAssembly = completed;
            Prune(latest, 0);
            delivered.Add(segment); return true;
        }

        private void Prune(ushort head, int keepBehind)
        {
            retired.Clear();
            foreach (var pair in assemblies)
            {
                int behind = unchecked((short)(head - pair.Key));
                if (behind >= keepBehind) retired.Add(pair.Key);
            }
            foreach (var key in retired) { Recycle(assemblies[key]); assemblies.Remove(key); }
        }

        private void Recycle(Assembly assembly)
        {
            if (assemblyPool.Count + assemblies.Count < 9) assemblyPool.Push(assembly);
        }
    }
}
