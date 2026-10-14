using System;

namespace Ball.Domain
{
    // Ordinary double-precision qcore canEat/isNear path; Q20 libscene is a separate version.
    public static class IngestionRules
    {
        public static float Radius(float mass) { return (float)Math.Sqrt(.042f*mass+.15f); }
        public static bool CanEat(float receiverMass,V2 receiverPosition,float consumedMass,V2 consumedPosition)
        {
            return (double)receiverMass>(double)consumedMass*1.3d &&
                Overlaps(receiverPosition,Radius(receiverMass),consumedPosition,Radius(consumedMass));
        }

        // BallPlayer::Move uses the same isNear geometry for same-owner
        // fragments, but its mass gate is only receiver >= target.  Keeping
        // this separate from CanEat prevents a split child from entering the
        // enemy/team ingestion path or being rejected by the 1.3 ratio.
        public static bool CanMerge(float receiverMass,V2 receiverPosition,float consumedMass,V2 consumedPosition)
        {
            return (double)receiverMass >= (double)consumedMass &&
                Overlaps(receiverPosition,Radius(receiverMass),consumedPosition,Radius(consumedMass));
        }
        public static bool Overlaps(V2 receiver,float receiverRadius,V2 consumed,float consumedRadius)
        {
            // qcore BallMove::isNear (0x1b4458) first rejects by the
            // Manhattan distance, then accepts either the fixed close
            // distance or the squared receiver-radius gate.
            V2 offset=receiver-consumed;
            if(Math.Abs(offset.X)+Math.Abs(offset.Y)>2*(receiverRadius+consumedRadius)) return false;
            float distanceSquared=offset.LengthSquared;
            if(distanceSquared<.49f) return true;
            float threshold=receiverRadius-consumedRadius*.3f;
            return distanceSquared<threshold*threshold;
        }
    }
}
