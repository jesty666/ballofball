using System;
using System.IO;
using Google.Protobuf;

namespace Ball.Network.V1
{
    // Transport-only, independently decodable image. The expanded bytes must
    // still pass the original owned physics decoder and canonical scene hash.
    public static class OwnedPhysicsPacking
    {
        public const int MaxExpandedBytes = 16 * 1024;
        private const int HeaderBytes = 3;
        private const byte ZeroRun = 1, NonZeroMask8 = 2;

        // A null result means use the original raw physics field. Measuring
        // both candidates allocates nothing; only a winning payload is copied.
        public static ByteString? TryPack(ByteString raw)
        {
            if (raw == null) throw new ArgumentNullException("raw");
            if (raw.Length < 1 || raw.Length > MaxExpandedBytes)
                throw new InvalidDataException("Owned physics expansion byte limit");
            ReadOnlySpan<byte> source = raw.Span;
            int runLength = MeasureRuns(source), maskLength = MeasureMasks(source);
            bool runs = runLength <= maskLength;
            int length = runs ? runLength : maskLength;
            if (length >= raw.Length) return null;
            var result = new byte[length];
            result[0] = runs ? ZeroRun : NonZeroMask8;
            result[1] = (byte)raw.Length; result[2] = (byte)(raw.Length >> 8);
            if (runs) WriteRuns(source, result); else WriteMasks(source, result);
            return ByteString.CopyFrom(result);
        }

        public static byte[] Unpack(ByteString packed)
        {
            if (packed == null || packed.Length < HeaderBytes || packed.Length >= MaxExpandedBytes)
                throw new InvalidDataException("Owned packed physics byte limit");
            ReadOnlySpan<byte> source = packed.Span;
            if (source[0] != ZeroRun && source[0] != NonZeroMask8)
                throw new InvalidDataException("Unknown owned physics packing algorithm");
            int length = source[1] | source[2] << 8;
            if (length < 1 || length > MaxExpandedBytes || packed.Length >= length)
                throw new InvalidDataException("Invalid owned physics expanded length");
            // Reject the full malformed payload before allocating an expanded
            // buffer; the second pass writes only previously validated ranges.
            ValidateAndWrite(source, length, null);
            var result = new byte[length];
            ValidateAndWrite(source, length, result);
            return result;
        }

        private static int MeasureRuns(ReadOnlySpan<byte> source)
        {
            int read = 0, length = HeaderBytes;
            while (read < source.Length)
            {
                bool zero = source[read] == 0; int start = read++;
                while (read < source.Length && read - start < 128 && (source[read] == 0) == zero) read++;
                length += 1 + (zero ? 0 : read - start);
            }
            return length;
        }
        private static int MeasureMasks(ReadOnlySpan<byte> source)
        {
            int length = HeaderBytes + (source.Length + 7) / 8;
            for (int i = 0; i < source.Length; i++) if (source[i] != 0) length++;
            return length;
        }
        private static void WriteRuns(ReadOnlySpan<byte> source, byte[] output)
        {
            int read = 0, written = HeaderBytes;
            while (read < source.Length)
            {
                bool zero = source[read] == 0; int start = read++;
                while (read < source.Length && read - start < 128 && (source[read] == 0) == zero) read++;
                int count = read - start;
                output[written++] = (byte)((zero ? 128 : 0) | (count - 1));
                if (!zero) { source.Slice(start, count).CopyTo(output.AsSpan(written, count)); written += count; }
            }
        }
        private static void WriteMasks(ReadOnlySpan<byte> source, byte[] output)
        {
            int read = 0, written = HeaderBytes;
            while (read < source.Length)
            {
                int maskAt = written++, count = Math.Min(8, source.Length - read); byte mask = 0;
                for (int i = 0; i < count; i++)
                    if (source[read + i] != 0) { mask |= (byte)(1 << i); output[written++] = source[read + i]; }
                output[maskAt] = mask; read += count;
            }
        }
        private static void ValidateAndWrite(ReadOnlySpan<byte> source, int length, byte[]? output)
        {
            int read = HeaderBytes, written = 0;
            if (source[0] == ZeroRun)
            {
                int previousKind = -1, previousCount = 0;
                while (written < length)
                {
                    if (read >= source.Length) throw new InvalidDataException("Truncated owned physics run");
                    int token = source[read++], count = (token & 127) + 1, kind = token >> 7;
                    if (count > length - written) throw new InvalidDataException("Owned physics run overrun");
                    if (kind == previousKind && previousCount != 128) throw new InvalidDataException("Noncanonical owned physics runs");
                    if (kind == 0)
                    {
                        if (count > source.Length - read) throw new InvalidDataException("Truncated owned physics literal");
                        for (int i = 0; i < count; i++)
                            if (source[read + i] == 0) throw new InvalidDataException("Noncanonical zero owned physics literal");
                        if (output != null) source.Slice(read, count).CopyTo(output.AsSpan(written, count));
                        read += count;
                    }
                    written += count; previousKind = kind; previousCount = count;
                }
            }
            else
            {
                while (written < length)
                {
                    if (read >= source.Length) throw new InvalidDataException("Truncated owned physics mask");
                    int count = Math.Min(8, length - written), mask = source[read++];
                    if ((mask >> count) != 0) throw new InvalidDataException("Owned physics tail mask overrun");
                    for (int i = 0; i < count; i++)
                        if ((mask & (1 << i)) != 0)
                        {
                            if (read >= source.Length) throw new InvalidDataException("Truncated owned physics mask literal");
                            if (source[read] == 0) throw new InvalidDataException("Noncanonical owned physics mask literal");
                            if (output != null) output[written + i] = source[read];
                            read++;
                        }
                    written += count;
                }
            }
            if (read != source.Length) throw new InvalidDataException("Trailing owned packed physics bytes");
        }
    }
}
