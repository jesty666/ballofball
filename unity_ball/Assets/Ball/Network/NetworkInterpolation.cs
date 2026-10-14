using Ball.Domain;
using System;

namespace Ball.Network
{
    public static class NetworkInterpolation
    {
        public const float MaxTicks = 4f;
        private const float Adaptation = .35f;

        public static float SmoothSpan(float previousSpan, uint tickGap, bool reset)
        {
            float observed = Math.Max(MatchConfig.Step, tickGap * MatchConfig.Step);
            if (reset) return MatchConfig.Step;
            float adapted = previousSpan + (observed - previousSpan) * Adaptation;
            return Math.Min(MatchConfig.Step * MaxTicks, Math.Max(MatchConfig.Step, adapted));
        }
    }
}
