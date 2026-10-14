namespace Ball.RoomServer;

public interface IRoomPeer
{
    const int MaxEnvelopeBytes = 256 * 1024;
    Guid Id { get; }
    CancellationTokenSource Lifetime { get; }
    string? CloseReason { get; }
    int MaxPayloadBytes { get; }
    bool SupportsLatestState { get; }
    bool SupportsCompactDeltas { get; }
    int MaxLatestPayloadBytes { get; }
    bool Send(byte[] bytes);
    // InputResult and other control feedback may bypass queued scene data.
    // Peers that do not need a separate lane retain the normal behavior.
    bool SendPriority(byte[] bytes) => Send(bytes);
    bool SendLatest(byte[] bytes);
    void Stop(string reason);
}
