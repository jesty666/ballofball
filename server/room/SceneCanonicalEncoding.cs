using System.Buffers;
using System.Security.Cryptography;
using Ball.Network.V1;
using Google.Protobuf;

namespace Ball.RoomServer;

// Actor-private, single-threaded scratch storage. Prepare only an immutable
// CaptureWorld result owned by that actor. Public Capture overloads deliberately
// do not use this cache: their callers may mutate protobuf records between calls.
internal sealed class SceneCanonicalEncoding
{
    private WorldSnapshot? preparedWorld;
    private byte[] worldBytes = [];
    private int[] entityOffsets = [];
    private int worldLength, playersOffset;
    private sealed class EncodedRoster { public byte[] Bytes = []; public int Length; }
    private readonly Dictionary<int, EncodedRoster> teamPlayers = new();

    internal void Prepare(WorldSnapshot world)
    {
        if (ReferenceEquals(preparedWorld, world)) return;
        preparedWorld = null;
        int size = 0;
        foreach (var item in world.Entities)
            size = checked(size + 1 + CodedOutputStream.ComputeMessageSize(item.Record));
        foreach (var player in world.Players)
            size = checked(size + 1 + CodedOutputStream.ComputeMessageSize(player));
        if (worldBytes.Length < size) Array.Resize(ref worldBytes, Math.Max(size, worldBytes.Length * 2));
        if (entityOffsets.Length < world.Entities.Length + 1)
            Array.Resize(ref entityOffsets, Math.Max(world.Entities.Length + 1, entityOffsets.Length * 2));
        // Preserve generated protobuf encoding, including nested unknown fields.
        // Only the enclosing CanonicalState field tags are supplied here.
        int cursor = 0;
        for (int i = 0; i < world.Entities.Length; i++)
        {
            entityOffsets[i] = cursor;
            var record = world.Entities[i].Record;
            WriteMessage(worldBytes, ref cursor, 26, record, record.CalculateSize()); // entities = 3
        }
        playersOffset = entityOffsets[world.Entities.Length] = cursor;
        foreach (var player in world.Players)
            WriteMessage(worldBytes, ref cursor, 34, player, player.CalculateSize()); // players = 4
        if (cursor != size) throw new InvalidDataException("Canonical world size changed during encoding");
        worldLength = size;
        if (world.TeamPlayers is not null)
            foreach (var pair in world.TeamPlayers)
            {
                if (!teamPlayers.TryGetValue(pair.Key, out var encoded)) teamPlayers.Add(pair.Key, encoded = new());
                int length = 0;
                foreach (var player in pair.Value) length = checked(length + 1 + CodedOutputStream.ComputeMessageSize(player));
                if (encoded.Bytes.Length < length) Array.Resize(ref encoded.Bytes, Math.Max(length, encoded.Bytes.Length * 2));
                int offset = 0;
                foreach (var player in pair.Value) WriteMessage(encoded.Bytes, ref offset, 34, player, player.CalculateSize());
                encoded.Length = offset;
            }
        preparedWorld = world;
    }

    internal ByteString Hash(WorldSnapshot world, ReadOnlySpan<int> indices, ViewRect view,
        uint observed, OwnedPredictionState? owned, bool teamLocations = false)
    {
        if (!ReferenceEquals(preparedWorld, world))
            throw new InvalidOperationException("Canonical world encoding is not prepared for this snapshot");
        int viewSize = view.CalculateSize(), ownedSize = owned?.CalculateSize() ?? 0;
        bool scoped = !ReferenceEquals(world.PlayersFor((int)observed, teamLocations), world.Players);
        var roster = scoped ? teamPlayers[world.Players[observed].TeamId] : null;
        int playerLength = roster?.Length ?? worldLength - playersOffset;
        int size = checked(playerLength +
            (world.Tick == 0 ? 0 : 1 + CodedOutputStream.ComputeUInt32Size(world.Tick)) +
            (observed == 0 ? 0 : 1 + CodedOutputStream.ComputeUInt32Size(observed)) +
            1 + CodedOutputStream.ComputeLengthSize(viewSize) + viewSize +
            (owned is null ? 0 : 1 + CodedOutputStream.ComputeLengthSize(ownedSize) + ownedSize));
        foreach (int index in indices)
            if (SceneReplication.Visible(world,index,view,(int)observed))
                size = checked(size + entityOffsets[index + 1] - entityOffsets[index]);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(1, size));
        try
        {
            int cursor = 0;
            if (world.Tick != 0) { buffer[cursor++] = 8; WriteUInt32(buffer, ref cursor, world.Tick); }
            if (observed != 0) { buffer[cursor++] = 16; WriteUInt32(buffer, ref cursor, observed); }
            foreach (int index in indices)
            {
                if (!SceneReplication.Visible(world,index,view,(int)observed)) continue;
                int start = entityOffsets[index], length = entityOffsets[index + 1] - start;
                worldBytes.AsSpan(start, length).CopyTo(buffer.AsSpan(cursor)); cursor += length;
            }
            if (roster is null) worldBytes.AsSpan(playersOffset, playerLength).CopyTo(buffer.AsSpan(cursor));
            else roster.Bytes.AsSpan(0, playerLength).CopyTo(buffer.AsSpan(cursor));
            cursor += playerLength;
            WriteMessage(buffer, ref cursor, 42, view, viewSize); // view = 5, including empty presence
            if (owned is not null) WriteMessage(buffer, ref cursor, 50, owned, ownedSize); // owned_prediction = 6
            if (cursor != size) throw new InvalidDataException("Canonical view size changed during encoding");
            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(buffer.AsSpan(0, size), digest);
            return ByteString.CopyFrom(digest);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static bool Visible(WorldEntity item, ViewRect view) => item.MaxX >= view.MinX && item.MaxY >= view.MinY &&
        item.MinX <= view.MaxX && item.MinY <= view.MaxY;

    private static void WriteUInt32(byte[] buffer, ref int cursor, uint value)
    {
        while (value >= 128) { buffer[cursor++] = (byte)(value | 128); value >>= 7; }
        buffer[cursor++] = (byte)value;
    }

    private static void WriteMessage(byte[] buffer, ref int cursor, byte tag, IMessage message, int size)
    {
        buffer[cursor++] = tag;
        WriteUInt32(buffer, ref cursor, (uint)size);
        message.WriteTo(buffer.AsSpan(cursor, size)); cursor += size;
    }
}
