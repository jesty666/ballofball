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
    bool SupportsIndependentControls => false;
    bool SupportsOwnedPrediction => false;
    bool SupportsPhysicsPolicies => false;
    bool SupportsNativeSteering => false;
    bool SupportsVirusCapacityV1 => false;
    bool SupportsActionBirths => false;
    bool SupportsPackedOwnedPhysics => false;
    bool SupportsEnemyBodyIngestions => false;
    bool SupportsMatchFeedback => false;
    bool SupportsTeamLocations => false;
    bool SupportsFriendLocations => false;
    bool SupportsSpectatorCamera => false;
    bool SupportsSocialNotices => false;
    bool SupportsRoomVoice => false;
    bool SupportsVoiceFloor => false;
    bool SupportsSpectatorCounts => false;
    bool SupportsFeedClicks => false;
    bool SupportsHeldFeed80 => false;
    RuntimePeerMetrics? RuntimeMetrics => null;
    int MaxLatestPayloadBytes { get; }
    // The actor publishes admission before the first baseline can be sent.
    // Transport ACKs must not imply admission while AttachAsync is still queued.
    void MarkAdmitted() { }
    bool Send(byte[] bytes);
    bool Send(byte[] bytes, RuntimeAppClass kind) => Send(bytes);
    // InputResult and other control feedback may bypass queued scene data.
    // Peers that do not need a separate lane retain the normal behavior.
    bool SendPriority(byte[] bytes) => Send(bytes);
    bool SendPriority(byte[] bytes, RuntimeAppClass kind) => SendPriority(bytes);
    bool SendLatest(byte[] bytes);
    bool SendLatest(byte[] bytes, RuntimeAppClass kind) => SendLatest(bytes);
    void Stop(string reason);
}
