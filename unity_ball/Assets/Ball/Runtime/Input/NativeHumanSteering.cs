using Ball.Domain;
using UnityEngine;

namespace Ball.Runtime
{
    public static class NativeHumanSteering
    {
        public static PlayerCommand Apply(PlayerCommand command)
        {
            if(command.HasNativeSteering)return command;
            V2 direction = command.Direction;
            if (direction.X == 0f && direction.Y == 0f) return command;
            Vector2 unit = new Vector2(direction.X, direction.Y);
            float magnitude = Mathf.Clamp01(unit.magnitude);
            int power = (int)(magnitude * 100f);
            unit.Normalize();
            float angle = Vector3.Angle(Vector3.right, unit);
            int way = (int)(unit.y > 0f ? 360f - angle : angle);
            command.HasNativeSteering = true; command.NativeWay = way; command.NativePower = power;
            command.Direction = NativeSteeringRules.DecodeDirection(way, power);
            command.KeepLastDirection = false;
            return command;
        }
    }
}
