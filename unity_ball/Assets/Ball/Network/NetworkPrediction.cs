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
        private bool stopping;
        private V2 stopDirection;
        private float age;
        private uint stateId;
        private readonly V2[] displayOffsets = new V2[16];
        private readonly int[] displayGenerations = new int[16];
        private readonly float[] displaySpeeds = new float[16];
        public NetworkOwnedPrediction Owned { get; } = new NetworkOwnedPrediction();

        public bool Enabled { get; set; } = true;
        public uint StateId { get { return stateId; } }
        public float Age { get { return age; } }

        public void Reset(bool clearOwned = true)
        {
            if (clearOwned) Owned.Reset();
            command = new PlayerCommand(); hasCommand = stopping = false; age = 0; stateId = 0;
            Array.Clear(displayOffsets, 0, displayOffsets.Length);
            Array.Clear(displayGenerations, 0, displayGenerations.Length);
            Array.Clear(displaySpeeds, 0, displaySpeeds.Length);
        }

        public void SetCommand(PlayerCommand next)
        {
            bool moving = next.Direction.LengthSquared > .000001f && !next.CenteredFeed && !next.Split && !next.Feed;
            if (!moving && hasCommand && age > 0)
            { stopping = true; stopDirection = command.Direction.Normalized; }
            if (moving) stopping = false;
            // Actions continue to use authority only. A plain release decays
            // its display offset instead of removing it in a single frame.
            if (next.CenteredFeed || next.Split || next.Feed) { stopping = false; age = 0; }
            command = next;
            hasCommand = moving;
        }

        public void OnAuthoritativeState(uint nextStateId)
        {
            if (nextStateId == 0 || nextStateId == stateId) return;
            stateId = nextStateId;
            age = 0; stopping = false;
        }

        public void Advance(float delta)
        {
            float elapsed = Math.Max(0, Math.Min(.1f, delta));
            if (!Enabled) { age = 0; stopping = false; return; }
            if (!hasCommand) { age = stopping ? Math.Max(0, age - elapsed) : 0; return; }
            age = Math.Min(MaxAge, age + elapsed);
        }

        public V2 Offset(Body body)
        {
            if (!Enabled || (!hasCommand && !stopping) || !body.Active || age <= 0) return new V2();
            V2 direction = stopping ? stopDirection : command.Direction.Normalized;
            if (direction.LengthSquared <= .000001f) return new V2();
            // The room already replicates the authoritative velocity. Using
            // the size-based speed cap here starts a small body at its final
            // speed while the native steering filter is still ramping up,
            // making tiny fragments outrun their server state on screen.
            float velocity = body.Velocity.X * direction.X + body.Velocity.Y * direction.Y;
            if (velocity <= 0) return new V2();
            return direction * Math.Min(.75f, velocity * age);
        }

        // Historical vector-lead implementation retained for regression
        // comparisons. The buffered renderer uses the trajectory playhead
        // below: actions and steering never add/remove a second motion vector.
        public V2 DisplayOffset(Body body, float leadSeconds, float delta, bool newLife = false)
        {
            int slot = body.ExternalId % 16;
            if (slot < 0) return new V2();
            if (displayGenerations[slot] != body.Generation || newLife)
            {
                displayGenerations[slot] = body.Generation;
                displayOffsets[slot] = new V2();
                displaySpeeds[slot] = 0;
                return new V2();
            }
            if (!Enabled) { displayOffsets[slot] = new V2(); return new V2(); }
            V2 target = new V2();
            if (Enabled && hasCommand && body.Active)
            {
                V2 direction = command.Direction.Normalized;
                float speed = Math.Max(0, body.Velocity.X * direction.X + body.Velocity.Y * direction.Y);
                target = direction * Math.Min(.75f, speed * Math.Max(0, Math.Min(MaxAge, leadSeconds)));
            }
            V2 difference = target - displayOffsets[slot];
            // A stop consumes the lead at movement speed rather than deleting
            // it in one frame. The authoritative buffered path catches up as
            // that offset decays. Actions remain server-authoritative.
            if (body.Velocity.Length > .1f) displaySpeeds[slot] = body.Velocity.Length;
            float maxChange = Math.Max(.1f, displaySpeeds[slot]) * Math.Max(0, Math.Min(.1f, delta));
            float length = difference.Length;
            displayOffsets[slot] += length <= maxChange ? difference : difference * (maxChange / length);
            if (target.LengthSquared == 0 && displayOffsets[slot].LengthSquared == 0) displaySpeeds[slot] = 0;
            return displayOffsets[slot];
        }

        public static V2 PresentationPosition(Body body, float alpha, NetworkPrediction prediction = null, bool newLife = false)
        {
            if (newLife) return body.Position;
            alpha = Math.Max(0, Math.Min(1, alpha));
            V2 position = body.Previous + (body.Position - body.Previous) * alpha;
            return prediction == null ? position : position + prediction.Offset(body);
        }

        public static V2 BufferedPresentationPosition(int index, Body body, NetworkPresentation presentation,
            NetworkPrediction prediction = null)
        {
            return prediction != null && prediction.Enabled
                ? presentation.OwnedBodyPosition(index, body) : presentation.BodyPosition(index, body);
        }
    }
}
