using System;
using Ball.Domain;

namespace Ball.Network
{
    // Short display-only extrapolation for the controlled player's movement.
    // It never changes ReplicatedScene or sends a second command to the server.
    public sealed class NetworkPrediction
    {
        public const float MaxAge = .10f;
        private PlayerCommand command;
        private bool hasCommand;
        private float age;
        private uint stateId;

        public bool Enabled { get; set; } = true;
        public uint StateId { get { return stateId; } }
        public float Age { get { return age; } }

        public void Reset()
        {
            command = new PlayerCommand(); hasCommand = false; age = 0; stateId = 0;
        }

        public void SetCommand(PlayerCommand next)
        {
            command = next;
            hasCommand = next.Direction.LengthSquared > .000001f && !next.CenteredFeed && !next.Split && !next.Feed;
        }

        public void OnAuthoritativeState(uint nextStateId)
        {
            if (nextStateId == 0 || nextStateId == stateId) return;
            stateId = nextStateId;
            age = 0;
        }

        public void Advance(float delta)
        {
            if (!Enabled || !hasCommand) { age = 0; return; }
            age = Math.Min(MaxAge, age + Math.Max(0, Math.Min(.1f, delta)));
        }

        public V2 Offset(Body body)
        {
            if (!Enabled || !hasCommand || !body.Active || age <= 0) return new V2();
            V2 direction = command.Direction.Normalized;
            if (direction.LengthSquared <= .000001f) return new V2();
            // The room already replicates the authoritative velocity. Using
            // the size-based speed cap here starts a small body at its final
            // speed while the native steering filter is still ramping up,
            // making tiny fragments outrun their server state on screen.
            float velocity = body.Velocity.X * direction.X + body.Velocity.Y * direction.Y;
            if (velocity <= 0) return new V2();
            return direction * Math.Min(.75f, velocity * age);
        }
    }
}
