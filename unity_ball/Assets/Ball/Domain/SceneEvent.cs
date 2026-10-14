using System;

namespace Ball.Domain
{
    public enum SceneEventKind
    {
        Eat
    }

    /// <summary>
    /// Event boundary for RecvEventMsg. qcore MsgEat is constructed with the
    /// eater and consumed ball IDs; owner IDs are retained here so the
    /// adapter can enforce ownership before mutating state.
    /// </summary>
    public struct SceneEvent
    {
        public readonly SceneEventKind Kind;
        public readonly long EventId;
        public readonly int EaterUserId, EaterBallId, ConsumedUserId, ConsumedBallId;

        private SceneEvent(SceneEventKind kind, long eventId, int eaterUserId, int eaterBallId,
            int consumedUserId, int consumedBallId)
        {
            // qcore MsgEat carries two ball IDs. User IDs may be absent and
            // are recovered from the active scene roster by the adapter.
            if (eventId < -1 || eaterUserId < -1 || eaterBallId < 0 || consumedUserId < -1 || consumedBallId < 0)
                throw new ArgumentOutOfRangeException();
            Kind = kind; EventId = eventId; EaterUserId = eaterUserId; EaterBallId = eaterBallId;
            ConsumedUserId = consumedUserId; ConsumedBallId = consumedBallId;
        }

        public static SceneEvent Eat(int eaterUserId, int eaterBallId, int consumedUserId, int consumedBallId)
        { return Eat(-1, eaterUserId, eaterBallId, consumedUserId, consumedBallId); }

        public static SceneEvent Eat(long eventId, int eaterUserId, int eaterBallId, int consumedUserId, int consumedBallId)
        { return new SceneEvent(SceneEventKind.Eat, eventId, eaterUserId, eaterBallId, consumedUserId, consumedBallId); }

        public static SceneEvent EatByBallIds(int eaterBallId, int consumedBallId)
        { return EatByBallIds(-1, eaterBallId, consumedBallId); }

        public static SceneEvent EatByBallIds(long eventId, int eaterBallId, int consumedBallId)
        { return new SceneEvent(SceneEventKind.Eat, eventId, -1, eaterBallId, -1, consumedBallId); }
    }
}
