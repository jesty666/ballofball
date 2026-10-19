using System;
using System.Collections.Generic;
using Ball.Domain;
using Ball.Network.V1;

namespace Ball.Network
{
    // Validate and copy a complete cumulative journal before committing any
    // scene state. A receipt is identity metadata, never an entity upsert.
    internal static class ActionBirthCodec
    {
        public const int MaxReceipts = 64, MaxBytes = 64 * 1024;
        public static ActionBirthState ValidateCopy(ActionBirthState source, int owner, int foodCapacity,
            uint tick, uint spawn, ActionBirthState previous)
        {
            if (source == null) return null;
            if (owner < 0 || source.CalculateSize() > MaxBytes || source.SpawnVersion == 0 || source.SpawnVersion != spawn ||
                source.ReceiptTip == uint.MaxValue || source.ReceiptFloor == 0 || source.ReceiptFloor > source.ReceiptTip + 1 ||
                source.Receipts.Count > MaxReceipts || (ulong)source.Receipts.Count != (ulong)source.ReceiptTip + 1 - source.ReceiptFloor ||
                (source.FeedStreamSeq == 0 && (source.FeedHeld || source.NextEmissionOrdinal != 0)) ||
                source.FeedStreamSeq == uint.MaxValue || (source.FeedStreamSeq != 0 && source.NextEmissionOrdinal == 0))
                throw new InvalidOperationException("Invalid action birth journal layout");
            if (previous != null && (source.ReceiptTip < previous.ReceiptTip || source.ReceiptFloor < previous.ReceiptFloor || source.ReceiptFloor > previous.ReceiptTip + 1 ||
                source.FeedStreamSeq < previous.FeedStreamSeq || source.SpawnVersion < previous.SpawnVersion ||
                (source.FeedStreamSeq == previous.FeedStreamSeq && (source.NextEmissionOrdinal < previous.NextEmissionOrdinal ||
                    !previous.FeedHeld && source.FeedHeld))))
                throw new InvalidOperationException("Action birth journal gap or rollback");
            var result = new ActionBirthState { SpawnVersion = source.SpawnVersion, FeedStreamSeq = source.FeedStreamSeq,
                FeedHeld = source.FeedHeld, NextEmissionOrdinal = source.NextEmissionOrdinal,
                ReceiptFloor = source.ReceiptFloor, ReceiptTip = source.ReceiptTip };
            uint sequence = source.ReceiptFloor;
            foreach (var receipt in source.Receipts)
            {
                if (receipt.ReceiptSeq != sequence++ || receipt.SpawnVersion == 0 || receipt.SpawnVersion > spawn ||
                    receipt.Kind != ActionBirthKind.Split && receipt.Kind != ActionBirthKind.Feed ||
                    receipt.Disposition < ActionDisposition.Executed || receipt.Disposition > ActionDisposition.Rejected || receipt.Births.Count > 16)
                    throw new InvalidOperationException("Invalid action birth receipt");
                bool executed = receipt.Disposition == ActionDisposition.Executed || receipt.Disposition == ActionDisposition.NoBirth;
                if ((executed && (receipt.AppliedTick == 0 || receipt.AppliedTick > tick || receipt.ActionClockMillis != (receipt.AppliedTick - 1ul) * 40ul)) ||
                    (!executed && (receipt.AppliedTick != 0 || receipt.ActionClockMillis != 0 || receipt.Births.Count != 0)) ||
                    (receipt.Disposition == ActionDisposition.Executed && receipt.Births.Count == 0) ||
                    (receipt.Disposition == ActionDisposition.NoBirth && receipt.Births.Count != 0) ||
                    (receipt.Kind == ActionBirthKind.Split && (receipt.SplitActionSeq == 0 || receipt.SplitActionSeq == uint.MaxValue || receipt.FeedStreamSeq != 0 || receipt.EmissionOrdinal != 0)) ||
                    (receipt.Kind == ActionBirthKind.Feed && (!executed || receipt.SplitActionSeq != 0 || receipt.FeedStreamSeq == 0 || receipt.EmissionOrdinal == 0 ||
                        receipt.FeedStreamSeq > source.FeedStreamSeq ||
                        (receipt.FeedStreamSeq == source.FeedStreamSeq && receipt.EmissionOrdinal >= source.NextEmissionOrdinal))))
                    throw new InvalidOperationException("Invalid action birth execution identity");
                var copy = new ActionBirthReceipt { ReceiptSeq = receipt.ReceiptSeq, AppliedTick = receipt.AppliedTick,
                    SpawnVersion = receipt.SpawnVersion, Kind = receipt.Kind, SplitActionSeq = receipt.SplitActionSeq,
                    FeedStreamSeq = receipt.FeedStreamSeq, EmissionOrdinal = receipt.EmissionOrdinal,
                    Disposition = receipt.Disposition, ActionClockMillis = receipt.ActionClockMillis };
                var parents = new HashSet<uint>(); var children = new HashSet<ulong>();
                foreach (var birth in receipt.Births)
                {
                    uint type = (uint)(birth.ChildEntityId >> 32), slot = (uint)birth.ChildEntityId;
                    if (birth.ParentSlot < owner * 16 || birth.ParentSlot >= (owner + 1) * 16 ||
                        birth.ParentLifeGeneration == 0 || birth.ParentLifeGeneration > int.MaxValue ||
                        birth.ChildLifeGeneration == 0 || birth.ChildLifeGeneration > int.MaxValue ||
                        !parents.Add(birth.ParentSlot) || !children.Add(birth.ChildEntityId) ||
                        (receipt.Kind == ActionBirthKind.Split && (type != 1 || slot < owner * 16 + 1 || slot > (owner + 1) * 16 || slot == birth.ParentSlot + 1)) ||
                        (receipt.Kind == ActionBirthKind.Feed && (type != 2 || slot <= foodCapacity || slot > foodCapacity + MatchSimulation.MaxNetworkDynamicFeedSlots)))
                        throw new InvalidOperationException("Invalid action birth parent or child");
                    var mapping = new ActionBirthMapping { ParentSlot = birth.ParentSlot, ParentLifeGeneration = birth.ParentLifeGeneration,
                        ChildEntityId = birth.ChildEntityId, ChildLifeGeneration = birth.ChildLifeGeneration, PostStepAlive = birth.PostStepAlive };
                    if (mapping.CalculateSize() != birth.CalculateSize()) throw new InvalidOperationException("Unknown action birth mapping fields");
                    copy.Births.Add(mapping);
                }
                if (copy.CalculateSize() != receipt.CalculateSize()) throw new InvalidOperationException("Unknown action birth receipt fields");
                result.Receipts.Add(copy);
            }
            if (result.CalculateSize() != source.CalculateSize()) throw new InvalidOperationException("Unknown action birth journal fields");
            // A repeated cumulative window cannot rewrite receipts that the
            // client already verified, even if its outer scene hash changes.
            if (previous != null)
                foreach (var old in previous.Receipts)
                    if (old.ReceiptSeq >= result.ReceiptFloor)
                    {
                        int index = (int)(old.ReceiptSeq - result.ReceiptFloor);
                        if (index >= result.Receipts.Count || !old.Equals(result.Receipts[index]))
                            throw new InvalidOperationException("Conflicting action birth receipt");
                    }
            return result;
        }
    }
}
