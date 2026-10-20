using System;

namespace Ball.Domain
{
    // Main FixedScene BallMove::canEat (0x99d54) and Player::EatSelfBall
    // geometry (0xaa460). Keep these scalar decisions in the original Q20
    // domain; Body.Radius remains the existing float presentation/motion API.
    public static class IngestionRules
    {
        private const long Scale = 1L << 20;
        private const long FractionMask = Scale - 1;
        private const long TargetRadiusRatio = 314572; // Original Q20 0.3.
        private const long CloseDistanceSquared = 513802; // Original Q20 0.49.
        private const float MaxMass = 30000;
        private const float MaxCoordinate = 250; // Current MatchConfig.WorldSize.
        // Dynamic spores emitted by Feed carry 14 points. Keep decay above the
        // product's minimum useful growth state so a player can always eat one.
        public const float MinimumMassToEatSpore = 30f;

        public static float Radius(float mass) { return (float)Math.Sqrt(.042f*mass+.15f); }
        public static bool CanEat(float receiverMass,V2 receiverPosition,float consumedMass,V2 consumedPosition)
        {
            if (!ValidMass(receiverMass) || !ValidMass(consumedMass)) return false;
            long receiverScore = Raw(receiverMass), consumedScore = Raw(consumedMass);
            // The native gate is target + Q20(target * 0.3), with a strict
            // comparison. Replacing this with double 1.3 rejects 130/100.
            return receiverScore > consumedScore + MultiplyRatio(consumedScore) &&
                OverlapsRaw(receiverPosition,NativeMergeClock.RadiusRaw(receiverMass),
                    consumedPosition,NativeMergeClock.RadiusRaw(consumedMass));
        }

        // BallPlayer::Move uses the same isNear geometry for same-owner
        // fragments, but its mass gate is only receiver >= target.  Keeping
        // this separate from CanEat prevents a split child from entering the
        // enemy/team ingestion path or being rejected by the 1.3 ratio.
        public static bool CanMerge(float receiverMass,V2 receiverPosition,float consumedMass,V2 consumedPosition)
        {
            return ValidMass(receiverMass) && ValidMass(consumedMass) &&
                Raw(receiverMass) >= Raw(consumedMass) &&
                OverlapsRaw(receiverPosition,NativeMergeClock.RadiusRaw(receiverMass),
                    consumedPosition,NativeMergeClock.RadiusRaw(consumedMass));
        }
        public static bool Overlaps(V2 receiver,float receiverRadius,V2 consumed,float consumedRadius)
        {
            return Finite(receiverRadius) && receiverRadius >= 0 && receiverRadius <= MaxCoordinate &&
                Finite(consumedRadius) && consumedRadius >= 0 && consumedRadius <= MaxCoordinate &&
                OverlapsRaw(receiver,Raw(receiverRadius),consumed,Raw(consumedRadius));
        }

        private static bool OverlapsRaw(V2 receiver,long receiverRadius,V2 consumed,long consumedRadius)
        {
            if (!ValidCoordinate(receiver.X) || !ValidCoordinate(receiver.Y) ||
                !ValidCoordinate(consumed.X) || !ValidCoordinate(consumed.Y)) return false;
            // Original positions are Q20 fields. Quantize each position before
            // subtracting; subtracting floats first changes translated edges.
            long x = Raw(receiver.X) - Raw(consumed.X);
            long y = Raw(receiver.Y) - Raw(consumed.Y);
            if (Math.Abs(x) + Math.Abs(y) > 2 * (receiverRadius + consumedRadius)) return false;
            long distanceSquared = SquareRaw(x) + SquareRaw(y);
            if (distanceSquared < CloseDistanceSquared) return true;
            long threshold = receiverRadius - MultiplyRatio(consumedRadius);
            return distanceSquared < SquareRaw(threshold);
        }

        private static long Raw(float value) { return (long)(value * (double)Scale); }
        private static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        private static bool ValidMass(float value) { return Finite(value) && value >= 1f / Scale && value <= MaxMass; }
        private static bool ValidCoordinate(float value) { return Finite(value) && Math.Abs(value) <= MaxCoordinate; }
        private static long MultiplyRatio(long value)
        {
            return (value >> 20) * TargetRadiusRatio +
                ((value & FractionMask) * TargetRadiusRatio >> 20);
        }
        private static long SquareRaw(long value)
        {
            // Match the signed whole/fraction sequence in the ARM64 function,
            // including a separate truncation for each squared component.
            long fraction = value & FractionMask;
            return (value + fraction) * (value >> 20) + (fraction * fraction >> 20);
        }
    }
}
