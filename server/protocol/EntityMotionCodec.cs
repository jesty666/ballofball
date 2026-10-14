using System;
using Ball.Network.V1;

namespace Ball.Network
{
    public static class EntityMotionCodec
    {
        public static EntityMotion? Create(Entity basis, Entity current)
        {
            if (basis.EntityId != current.EntityId || basis.LifeGeneration != current.LifeGeneration ||
                basis.Kind != current.Kind || basis.OwnerSlot != current.OwnerSlot || basis.Color != current.Color)
                return null;
            long dx = (long)current.X - basis.X, dy = (long)current.Y - basis.Y;
            long dvx = (long)current.VelocityX - basis.VelocityX, dvy = (long)current.VelocityY - basis.VelocityY;
            if (dx < int.MinValue || dx > int.MaxValue || dy < int.MinValue || dy > int.MaxValue ||
                dvx < int.MinValue || dvx > int.MaxValue || dvy < int.MinValue || dvy > int.MaxValue) return null;
            return new EntityMotion { EntityId = current.EntityId, LifeGeneration = current.LifeGeneration,
                DeltaX = (int)dx, DeltaY = (int)dy, DeltaVelocityX = (int)dvx, DeltaVelocityY = (int)dvy,
                Mass = current.Mass, MergeTick = current.MergeTick };
        }

        // target must be an independent copy of basis, never the retained base itself.
        public static void Apply(Entity basis, EntityMotion motion, Entity target)
        {
            if (ReferenceEquals(basis, target) || basis.EntityId != motion.EntityId ||
                basis.LifeGeneration != motion.LifeGeneration)
                throw new InvalidOperationException("Invalid entity motion base");
            try
            {
                target.X = checked(basis.X + motion.DeltaX); target.Y = checked(basis.Y + motion.DeltaY);
                target.VelocityX = checked(basis.VelocityX + motion.DeltaVelocityX);
                target.VelocityY = checked(basis.VelocityY + motion.DeltaVelocityY);
            }
            catch (OverflowException) { throw new InvalidOperationException("Entity motion overflow"); }
            target.Mass = motion.Mass; target.MergeTick = motion.MergeTick;
        }
    }
}
