using System.Collections.Concurrent;
using System.Diagnostics;
using Ball.Network.V1;

namespace Ball.RoomServer;

public readonly record struct ReceivedControl(ControlFrame Frame, long EnqueuedAt, long AcceptedAt = 0);
public readonly record struct ReceivedSplit(SplitFrame Frame, long EnqueuedAt, uint MailboxMicros, long ArrivedAt);

// Exactly one latest-value slot per admitted peer. Controls never consume the
// action mailbox or allocate slots for unauthenticated/retired connections.
internal sealed class SeparatedInputInbox
{
    private sealed class Slot(IRoomPeer peer, string roomId, uint roomGeneration, uint sessionGeneration, bool player, float worldSize)
    {
        public readonly object Gate = new();
        public readonly IRoomPeer Peer = peer;
        public readonly string RoomId = roomId;
        public readonly uint RoomGeneration = roomGeneration, SessionGeneration = sessionGeneration;
        public readonly bool Player = player;
        public readonly float WorldSize = worldSize;
        public uint Baseline, Subscription, HighestSequence;
        public ReceivedControl? Pending;
    }
    private readonly ConcurrentDictionary<Guid, Slot> slots = new();

    public void Register(IRoomPeer peer, string roomId, uint roomGeneration, uint sessionGeneration, bool player, float worldSize = 250)
        => slots[peer.Id] = new Slot(peer, roomId, roomGeneration, sessionGeneration, player, worldSize);
    public void Remove(Guid peerId) => slots.TryRemove(peerId, out _);
    public void Baseline(Guid peerId, uint baseline, uint subscription)
    {
        if (!slots.TryGetValue(peerId, out var slot)) return;
        lock (slot.Gate) { slot.Baseline = baseline; slot.Subscription = subscription; }
    }
    public void Publish(Guid peerId, Envelope message)
    {
        if (!slots.TryGetValue(peerId, out var slot)) return;
        string? error = null;
        lock (slot.Gate)
        {
            var frame = message.Control;
            if (!slot.Peer.SupportsIndependentControls) error = "input_mode_mismatch";
            else if (!slot.Player && !slot.Peer.SupportsSpectatorCamera) error = "spectator_input";
            else if (message.ProtocolVersion != 1 || message.RoomId != slot.RoomId || message.RoomGeneration != slot.RoomGeneration ||
                message.SessionGeneration != slot.SessionGeneration) error = "wrong_session";
            else if (message.SubscriptionGeneration != slot.Subscription || message.BaselineId == 0 || message.BaselineId > slot.Baseline) return;
            else if (frame is null || frame.ControlSeq == 0 || frame.ControlSeq == uint.MaxValue ||
                frame.Steering is not (SteeringIntent.Stop or SteeringIntent.SetDirection) ||
                frame.DirectionX < -32767 || frame.DirectionX > 32767 || frame.DirectionY < -32767 || frame.DirectionY > 32767 ||
                (frame.Steering == SteeringIntent.Stop && (frame.DirectionX != 0 || frame.DirectionY != 0)) ||
                !SceneReplication.IsValidCameraView(frame.CameraView, slot.WorldSize)) error = "invalid_control";
            else if (!slot.Player && (frame.Steering != SteeringIntent.Stop || frame.FeedHeld || frame.CenteredFeed ||
                frame.TargetRelativeFeed || frame.FeedStreamSeq != 0 || frame.CameraView is null)) error = "spectator_input";
            else if (frame.ControlSeq > slot.HighestSequence)
            {
                slot.HighestSequence = frame.ControlSeq;
                slot.Pending = new ReceivedControl(frame.Clone(), Stopwatch.GetTimestamp());
            }
        }
        // Stop may call Leave; never call transport code while holding the slot.
        if (error is not null) slot.Peer.Stop(error);
    }
    public bool Take(Guid peerId, out ReceivedControl received)
    {
        received = default;
        if (!slots.TryGetValue(peerId, out var slot)) return false;
        lock (slot.Gate)
        {
            if (slot.Pending is not { } pending) return false;
            received = pending; slot.Pending = null; return true;
        }
    }
}
