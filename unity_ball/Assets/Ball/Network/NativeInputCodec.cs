using Ball.Domain;
using Ball.Network.V1;

namespace Ball.Network
{
#if BALL_ROOM_SERVER
    internal static class NativeInputCodec
#else
    public static class NativeInputCodec
#endif
    {
        public static bool TryDecodeControl(ControlFrame frame, out PlayerCommand command)
        {
            command = new PlayerCommand();
            if (frame == null || frame.Steering != SteeringIntent.Stop && frame.Steering != SteeringIntent.SetDirection ||
                frame.DirectionX < -32767 || frame.DirectionX > 32767 || frame.DirectionY < -32767 || frame.DirectionY > 32767)
                return false;
            var native = frame.NativeSteering;
            if (native != null)
            {
                if (frame.Steering != SteeringIntent.SetDirection || frame.DirectionX != 0 || frame.DirectionY != 0 ||
                    native.Way > 360 || native.Power > 100 ||
                    new NativeSteering { Way = native.Way, Power = native.Power }.CalculateSize() != native.CalculateSize())
                    return false;
                command.HasNativeSteering = true;
                command.NativeWay = (int)native.Way; command.NativePower = (int)native.Power;
                command.Direction = NativeSteeringRules.DecodeDirection(command.NativeWay, command.NativePower);
            }
            else
            {
                if (frame.Steering == SteeringIntent.Stop && (frame.DirectionX != 0 || frame.DirectionY != 0)) return false;
                if (frame.Steering == SteeringIntent.SetDirection)
                    command.Direction = new V2(frame.DirectionX / 32767f, frame.DirectionY / 32767f);
            }
            command.Feed = frame.FeedHeld;
            command.CenteredFeed = frame.CenteredFeed; command.TargetRelativeFeed = frame.TargetRelativeFeed;
            return true;
        }

        public static bool TryDecodeActionDirection(SplitFrame frame, out V2 direction)
        {
            direction = new V2();
            if (frame == null || frame.DirectionX < -32767 || frame.DirectionX > 32767 ||
                frame.DirectionY < -32767 || frame.DirectionY > 32767) return false;
            var captured = frame.CapturedDirection;
            if (captured == null)
            {
                direction = new V2(frame.DirectionX / 32767f, frame.DirectionY / 32767f);
                return true;
            }
            if (frame.DirectionX != 0 || frame.DirectionY != 0 || !captured.HasX || !captured.HasY ||
                !FiniteUnit(captured.X) || !FiniteUnit(captured.Y) ||
                new CapturedDirection { X = captured.X, Y = captured.Y }.CalculateSize() != captured.CalculateSize()) return false;
            direction = new V2(captured.X, captured.Y);
            return true;
        }

        private static bool FiniteUnit(float value)
        { return !float.IsNaN(value) && !float.IsInfinity(value) && value >= -1f && value <= 1f; }
    }
}
