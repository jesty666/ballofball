using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using Ball.Network.V1;
using Google.Protobuf;

namespace Ball.Network
{
    public readonly struct PredictionBirthIdentity
    {
        public readonly ulong StableId, EntityId, ParentStableId;
        public readonly uint LifeGeneration, SpawnVersion, ReceiptSequence, SplitActionSequence, FeedStreamSequence, EmissionOrdinal;
        public readonly bool IsClaimed, IsTerminal, PostStepAlive, HasBirthKey;
        public readonly ActionBirthKind Kind;
        public readonly ActionDisposition Disposition;
        internal PredictionBirthIdentity(ulong id, uint spawn, ulong parent, ActionBirthKind kind, uint split, uint stream, uint ordinal,
            bool keyed, ulong entity, uint life, bool claimed, bool terminal, uint receipt, ActionDisposition disposition, bool alive)
        { StableId=id; SpawnVersion=spawn; ParentStableId=parent; Kind=kind; SplitActionSequence=split; FeedStreamSequence=stream;
            EmissionOrdinal=ordinal; HasBirthKey=keyed; EntityId=entity; LifeGeneration=life; IsClaimed=claimed;
            IsTerminal=terminal; ReceiptSequence=receipt; Disposition=disposition; PostStepAlive=alive; }
        internal PredictionBirthIdentity Claim(ulong entity,uint life,uint receipt,bool alive,ulong parent,ActionBirthKind kind,uint split,uint stream,uint ordinal)
        { return new PredictionBirthIdentity(StableId,SpawnVersion,parent,kind,split,stream,ordinal,
            true,entity,life,true,!alive,receipt,ActionDisposition.Executed,alive); }
        internal PredictionBirthIdentity End(uint receipt, ActionDisposition disposition)
        { return new PredictionBirthIdentity(StableId,SpawnVersion,ParentStableId,Kind,SplitActionSequence,FeedStreamSequence,EmissionOrdinal,
            HasBirthKey,EntityId,LifeGeneration,IsClaimed,true,receipt,disposition,PostStepAlive); }
    }

    public readonly struct PredictionBirthAttempt
    {
        public readonly ActionBirthKind Kind;
        public readonly ActionDisposition Disposition;
        public readonly uint SpawnVersion, SplitActionSequence, FeedStreamSequence, EmissionOrdinal, ReceiptSequence, AppliedTick;
        public readonly bool IsTerminal, FromReceipt;
        internal PredictionBirthAttempt(ActionBirthKind kind,uint spawn,uint split,uint stream,uint ordinal,uint receipt,
            uint tick,ActionDisposition disposition,bool terminal,bool fromReceipt)
        { Kind=kind; SpawnVersion=spawn; SplitActionSequence=split; FeedStreamSequence=stream; EmissionOrdinal=ordinal;
            ReceiptSequence=receipt; AppliedTick=tick; Disposition=disposition; IsTerminal=terminal; FromReceipt=fromReceipt; }
    }

    public sealed class PredictionBirthApplyResult
    {
        public readonly uint LastReceiptSequence;
        private readonly PredictionBirthAttempt[] receipts;
        internal PredictionBirthApplyResult(uint sequence,PredictionBirthAttempt[] observed)
        { LastReceiptSequence=sequence; receipts=observed; }
        public int ReceiptCount { get { return receipts.Length; } }
        public PredictionBirthAttempt Receipt(int index) { return receipts[index]; }
        public PredictionBirthAttempt[] ProcessedReceipts { get { return (PredictionBirthAttempt[])receipts.Clone(); } }
    }

    // Session/spawn-scoped visual identities only. No physical state, positions,
    // masses, global generation guesses, or canonical entity activity live here.
    // Apply a verified journal BEFORE seeding newly observed canonical children.
    public sealed class PredictionBirthLedger
    {
        public const int DefaultCapacity = 4096;
        private const int ReceiptWindow = 64;
        private readonly int capacity;
        private sealed class Data
        {
            public uint Spawn, LastReceipt, FeedStream, FeedNext;
            public bool FirstWindow=true, FeedHeld;
            public ulong NextId=1;
            public Dictionary<ulong,PredictionBirthIdentity> Identities;
            public Dictionary<CanonicalKey,ulong> Canonical;
            public Dictionary<BirthKey,ulong> Births;
            public Dictionary<AttemptKey,PredictionBirthAttempt> Attempts;
            public Dictionary<uint,byte[]> Fingerprints;
            public Data()
            {
                Identities=new Dictionary<ulong,PredictionBirthIdentity>(); Canonical=new Dictionary<CanonicalKey,ulong>();
                Births=new Dictionary<BirthKey,ulong>(); Attempts=new Dictionary<AttemptKey,PredictionBirthAttempt>();
                Fingerprints=new Dictionary<uint,byte[]>();
            }
            private Data(Data source)
            {
                Spawn=source.Spawn; LastReceipt=source.LastReceipt; FeedStream=source.FeedStream; FeedNext=source.FeedNext;
                FeedHeld=source.FeedHeld; FirstWindow=source.FirstWindow; NextId=source.NextId;
                Identities=new Dictionary<ulong,PredictionBirthIdentity>(source.Identities);
                Canonical=new Dictionary<CanonicalKey,ulong>(source.Canonical);
                Births=new Dictionary<BirthKey,ulong>(source.Births);
                Attempts=new Dictionary<AttemptKey,PredictionBirthAttempt>(source.Attempts);
                Fingerprints=new Dictionary<uint,byte[]>(source.Fingerprints);
            }
            public Data Copy()
            { return new Data(this); }
        }
        private readonly struct CanonicalKey : IEquatable<CanonicalKey>
        {
            public readonly ulong Entity; public readonly uint Life;
            public CanonicalKey(ulong entity,uint life) { Entity=entity; Life=life; }
            public bool Equals(CanonicalKey x) { return Entity==x.Entity && Life==x.Life; }
            public override bool Equals(object x) { return x is CanonicalKey && Equals((CanonicalKey)x); }
            public override int GetHashCode() { return unchecked(Entity.GetHashCode()*397^(int)Life); }
        }
        private readonly struct AttemptKey : IEquatable<AttemptKey>
        {
            public readonly ActionBirthKind Kind; public readonly uint Split,Stream,Ordinal;
            public AttemptKey(ActionBirthKind kind,uint split,uint stream,uint ordinal) { Kind=kind; Split=split; Stream=stream; Ordinal=ordinal; }
            public bool Equals(AttemptKey x) { return Kind==x.Kind && Split==x.Split && Stream==x.Stream && Ordinal==x.Ordinal; }
            public override bool Equals(object x) { return x is AttemptKey && Equals((AttemptKey)x); }
            public override int GetHashCode() { return unchecked((((int)Kind*397^(int)Split)*397^(int)Stream)*397^(int)Ordinal); }
        }
        private readonly struct BirthKey : IEquatable<BirthKey>
        {
            public readonly AttemptKey Attempt; public readonly ulong Parent;
            public BirthKey(AttemptKey attempt,ulong parent) { Attempt=attempt; Parent=parent; }
            public bool Equals(BirthKey x) { return Attempt.Equals(x.Attempt) && Parent==x.Parent; }
            public override bool Equals(object x) { return x is BirthKey && Equals((BirthKey)x); }
            public override int GetHashCode() { return unchecked(Attempt.GetHashCode()*397^Parent.GetHashCode()); }
        }
        private Data data=new Data();
        public PredictionBirthLedger(int capacity=DefaultCapacity)
        { if (capacity<1 || capacity>DefaultCapacity) throw new ArgumentOutOfRangeException("capacity"); this.capacity=capacity; }
        public uint SpawnVersion { get { return data.Spawn; } }
        public uint LastReceiptSequence { get { return data.LastReceipt; } }
        public int IdentityCount { get { return data.Identities.Count; } }
        public int AttemptCount { get { return data.Attempts.Count; } }
        public int EntryCount { get { return data.Identities.Count+data.Attempts.Count; } }
        public void Reset(uint spawnVersion=0)
        { data=new Data { Spawn=spawnVersion,NextId=data.NextId }; }
        public ulong GetOrCreateCanonical(ulong entityId,uint lifeGeneration)
        { RequireScope(data); ValidateCanonical(entityId,lifeGeneration); return Canonical(data,entityId,lifeGeneration); }
        public bool TryGetCanonical(ulong entityId,uint lifeGeneration,out ulong stableId)
        { return data.Canonical.TryGetValue(new CanonicalKey(entityId,lifeGeneration),out stableId); }
        public bool TryGetIdentity(ulong stableId,out PredictionBirthIdentity identity)
        { return data.Identities.TryGetValue(stableId,out identity); }
        public bool TryGetAttempt(ActionBirthKind kind,uint splitActionSequence,uint feedStreamSequence,uint emissionOrdinal,out PredictionBirthAttempt attempt)
        { return data.Attempts.TryGetValue(new AttemptKey(kind,splitActionSequence,feedStreamSequence,emissionOrdinal),out attempt); }
        public bool TryGetSplitAttempt(uint sequence,out PredictionBirthAttempt attempt)
        { return TryGetAttempt(ActionBirthKind.Split,sequence,0,0,out attempt); }
        public bool TryGetFeedAttempt(uint stream,uint ordinal,out PredictionBirthAttempt attempt)
        { return TryGetAttempt(ActionBirthKind.Feed,0,stream,ordinal,out attempt); }
        // The caller supplies currently retained authority/replay/visual IDs.
        // Retiring a birth key never changes an active child's canonical ID.
        // Pending keys retain their parents and children even off screen.
        public void Prune(uint receiptFloor,ICollection<ulong> retainedStableIds)
        {
            if (retainedStableIds==null) throw new ArgumentNullException("retainedStableIds");
            if (receiptFloor==0 || (ulong)receiptFloor>(ulong)data.LastReceipt+1) throw Failure("receipt_gap");
            Data next=data.Copy(); var keep=new HashSet<ulong>(retainedStableIds);
            var retired=new HashSet<AttemptKey>();
            foreach (var pair in next.Attempts)
                if (pair.Value.IsTerminal && pair.Value.ReceiptSequence<receiptFloor) retired.Add(pair.Key);
            foreach (var key in new List<BirthKey>(next.Births.Keys))
            {
                var identity=next.Identities[next.Births[key]];
                bool retainedPending=keep.Contains(identity.StableId) && !identity.IsClaimed && !identity.IsTerminal;
                if (retired.Contains(key.Attempt) && !retainedPending) next.Births.Remove(key);
            }
            foreach (var key in retired) next.Attempts.Remove(key);
            foreach (var pair in next.Births)
            { keep.Add(pair.Key.Parent); keep.Add(pair.Value); }
            foreach (ulong id in new List<ulong>(next.Identities.Keys)) if (!keep.Contains(id)) next.Identities.Remove(id);
            foreach (var key in new List<CanonicalKey>(next.Canonical.Keys))
                if (!next.Identities.ContainsKey(next.Canonical[key])) next.Canonical.Remove(key);
            data=next;
        }
        public ulong PredictSplit(uint actionSequence,ulong parentStableId)
        { return Predict(new AttemptKey(ActionBirthKind.Split,actionSequence,0,0),parentStableId); }
        public ulong PredictFeed(uint stream,uint ordinal,ulong parentStableId)
        { return Predict(new AttemptKey(ActionBirthKind.Feed,0,stream,ordinal),parentStableId); }
        private ulong Predict(AttemptKey attempt,ulong parent)
        {
            RequireScope(data); ValidateAttempt(attempt);
            PredictionBirthIdentity parentIdentity;
            if (!data.Identities.TryGetValue(parent,out parentIdentity)) throw Failure("unknown_parent");
            ulong existing; var key=new BirthKey(attempt,parent);
            if (data.Births.TryGetValue(key,out existing)) return existing;
            PredictionBirthAttempt status;
            // A receipt can resolve an attempt before a late local replay.
            // Zero explicitly suppresses that missing birth or an orphan.
            if (parentIdentity.IsTerminal || (data.Attempts.TryGetValue(attempt,out status) && status.IsTerminal)) return 0;
            if (attempt.Kind==ActionBirthKind.Feed && (attempt.Stream<data.FeedStream ||
                (attempt.Stream==data.FeedStream && (!data.FeedHeld || attempt.Ordinal<data.FeedNext)))) return 0;
            Ensure(data,1+(data.Attempts.ContainsKey(attempt)?0:1));
            ulong id=Allocate(data);
            data.Identities.Add(id,new PredictionBirthIdentity(id,data.Spawn,parent,attempt.Kind,attempt.Split,attempt.Stream,attempt.Ordinal,
                true,0,0,false,false,0,ActionDisposition.Executed,false));
            data.Births.Add(key,id);
            if (!data.Attempts.ContainsKey(attempt)) data.Attempts.Add(attempt,new PredictionBirthAttempt(attempt.Kind,data.Spawn,
                attempt.Split,attempt.Stream,attempt.Ordinal,0,0,ActionDisposition.Executed,false,false));
            return id;
        }

        public PredictionBirthApplyResult Apply(ActionBirthState journal)
        {
            if (journal==null) throw new ArgumentNullException("journal");
            ValidateWindow(journal);
            if (data.Spawn!=0 && journal.SpawnVersion!=data.Spawn) throw Failure("spawn_scope");
            // Verify duplicated records before ignoring an older delivery.
            foreach (var receipt in journal.Receipts)
            { byte[] known; if (data.Fingerprints.TryGetValue(receipt.ReceiptSeq,out known) && !Same(known,Fingerprint(receipt))) throw Failure("receipt_conflict"); }
            if (!data.FirstWindow && journal.ReceiptTip<data.LastReceipt)
                return new PredictionBirthApplyResult(data.LastReceipt,Array.Empty<PredictionBirthAttempt>());
            if (!data.FirstWindow && journal.ReceiptFloor>data.LastReceipt+1) throw Failure("receipt_gap");
            if (!data.FirstWindow && (journal.FeedStreamSeq<data.FeedStream ||
                (journal.FeedStreamSeq==data.FeedStream && (journal.NextEmissionOrdinal<data.FeedNext ||
                    (!data.FeedHeld && journal.FeedHeld))))) throw Failure("feed_state_regression");
            // A new authority tick often carries the same cumulative action
            // journal. Validation and duplicate identity checks above still
            // run. No receipt/feed transition remains that can terminate an
            // attempt: Predict already rejects closed streams/terminal parents,
            // and Prune never changes those states. Preserve pending future
            // streams while avoiding a complete transactional dictionary copy.
            if (!data.FirstWindow && journal.ReceiptTip==data.LastReceipt && journal.FeedStreamSeq==data.FeedStream &&
                journal.NextEmissionOrdinal==data.FeedNext && journal.FeedHeld==data.FeedHeld)
                return new PredictionBirthApplyResult(data.LastReceipt,Array.Empty<PredictionBirthAttempt>());
            Data next=data.Copy(); if (next.Spawn==0) next.Spawn=journal.SpawnVersion;
            if (next.FirstWindow) next.LastReceipt=journal.ReceiptFloor-1;
            var observed=new List<PredictionBirthAttempt>();
            foreach (var receipt in journal.Receipts)
            {
                if (receipt.ReceiptSeq<=next.LastReceipt) continue;
                if (receipt.ReceiptSeq!=next.LastReceipt+1) throw Failure("receipt_gap");
                var attempt=new AttemptKey(receipt.Kind,receipt.SplitActionSeq,receipt.FeedStreamSeq,receipt.EmissionOrdinal);
                var status=new PredictionBirthAttempt(receipt.Kind,receipt.SpawnVersion,attempt.Split,attempt.Stream,attempt.Ordinal,
                    receipt.ReceiptSeq,receipt.AppliedTick,receipt.Disposition,true,true);
                observed.Add(status);
                if (receipt.SpawnVersion==next.Spawn) Resolve(next,attempt,receipt,status);
                next.LastReceipt=receipt.ReceiptSeq; next.Fingerprints[receipt.ReceiptSeq]=Fingerprint(receipt);
            }
            next.FirstWindow=false;
            next.FeedStream=journal.FeedStreamSeq; next.FeedNext=journal.NextEmissionOrdinal; next.FeedHeld=journal.FeedHeld;
            CloseFeedAttempts(next,journal);
            CascadeUnclaimed(next);
            foreach (uint sequence in new List<uint>(next.Fingerprints.Keys))
                if ((ulong)sequence+ReceiptWindow<=next.LastReceipt) next.Fingerprints.Remove(sequence);
            data=next;
            return new PredictionBirthApplyResult(data.LastReceipt,observed.ToArray());
        }

        private void Resolve(Data next,AttemptKey attempt,ActionBirthReceipt receipt,PredictionBirthAttempt status)
        {
            PredictionBirthAttempt previous;
            if (next.Attempts.TryGetValue(attempt,out previous) && previous.FromReceipt && previous.ReceiptSequence!=receipt.ReceiptSeq)
                throw Failure("attempt_conflict");
            if (!next.Attempts.ContainsKey(attempt)) Ensure(next,1);
            next.Attempts[attempt]=status;
            var claimed=new HashSet<ulong>();
            foreach (var mapping in receipt.Births)
            {
                ulong parent=Canonical(next,(1UL<<32)|(mapping.ParentSlot+1UL),mapping.ParentLifeGeneration);
                ulong id;
                if (!next.Births.TryGetValue(new BirthKey(attempt,parent),out id))
                    id=Canonical(next,mapping.ChildEntityId,mapping.ChildLifeGeneration);
                var identity=next.Identities[id];
                if (id==parent) throw Failure("identity_conflict");
                var canonical=new CanonicalKey(mapping.ChildEntityId,mapping.ChildLifeGeneration);
                ulong bound;
                if (next.Canonical.TryGetValue(canonical,out bound) && bound!=id) throw Failure("identity_conflict");
                if (identity.IsClaimed && (identity.EntityId!=mapping.ChildEntityId || identity.LifeGeneration!=mapping.ChildLifeGeneration))
                    throw Failure("identity_conflict");
                if (identity.HasBirthKey && (identity.ParentStableId!=parent || identity.Kind!=attempt.Kind ||
                    identity.SplitActionSequence!=attempt.Split || identity.FeedStreamSequence!=attempt.Stream || identity.EmissionOrdinal!=attempt.Ordinal))
                    throw Failure("identity_conflict");
                next.Canonical[canonical]=id;
                next.Births[new BirthKey(attempt,parent)]=id;
                next.Identities[id]=identity.Claim(mapping.ChildEntityId,mapping.ChildLifeGeneration,receipt.ReceiptSeq,mapping.PostStepAlive,
                    parent,attempt.Kind,attempt.Split,attempt.Stream,attempt.Ordinal);
                claimed.Add(id);
            }
            foreach (var pair in next.Births)
                if (pair.Key.Attempt.Equals(attempt) && !claimed.Contains(pair.Value))
                {
                    var identity=next.Identities[pair.Value];
                    if (identity.IsClaimed) throw Failure("identity_conflict");
                    next.Identities[pair.Value]=identity.End(receipt.ReceiptSeq,
                        receipt.Disposition==ActionDisposition.Executed?ActionDisposition.NoBirth:receipt.Disposition);
                }
        }
        private void CloseFeedAttempts(Data next,ActionBirthState journal)
        {
            foreach (var key in new List<AttemptKey>(next.Attempts.Keys))
            {
                var status=next.Attempts[key];
                if (key.Kind!=ActionBirthKind.Feed || status.IsTerminal) continue;
                bool closed=key.Stream<journal.FeedStreamSeq || (key.Stream==journal.FeedStreamSeq && !journal.FeedHeld);
                if (!closed) continue;
                next.Attempts[key]=new PredictionBirthAttempt(key.Kind,next.Spawn,0,key.Stream,key.Ordinal,0,0,ActionDisposition.Cancelled,true,false);
                foreach (var birth in next.Births)
                    if (birth.Key.Attempt.Equals(key) && !next.Identities[birth.Value].IsClaimed)
                        next.Identities[birth.Value]=next.Identities[birth.Value].End(0,ActionDisposition.Cancelled);
            }
        }
        private static void CascadeUnclaimed(Data next)
        {
            bool changed;
            do
            {
                changed=false;
                foreach (var pair in next.Births)
                {
                    var identity=next.Identities[pair.Value];
                    if (identity.IsClaimed || identity.IsTerminal || !next.Identities[pair.Key.Parent].IsTerminal) continue;
                    var parent=next.Identities[pair.Key.Parent];
                    next.Identities[pair.Value]=identity.End(parent.ReceiptSequence,ActionDisposition.Cancelled); changed=true;
                }
            } while (changed);
        }
        private ulong Canonical(Data next,ulong entity,uint life)
        {
            var key=new CanonicalKey(entity,life); ulong id;
            if (next.Canonical.TryGetValue(key,out id)) return id;
            Ensure(next,1); id=Allocate(next);
            next.Canonical.Add(key,id); next.Identities.Add(id,new PredictionBirthIdentity(id,next.Spawn,0,ActionBirthKind.Split,
                0,0,0,false,entity,life,true,false,0,ActionDisposition.Executed,false));
            return id;
        }
        private void Ensure(Data next,int additional)
        { if (next.Identities.Count+next.Attempts.Count+additional>capacity) throw Failure("capacity"); }
        private static ulong Allocate(Data next)
        { if (next.NextId==0 || next.NextId==ulong.MaxValue) throw Failure("capacity"); return next.NextId++; }
        private static void RequireScope(Data next) { if (next.Spawn==0) throw Failure("spawn_scope"); }
        private static void ValidateAttempt(AttemptKey key)
        {
            if (key.Kind==ActionBirthKind.Split ? key.Split==0 || key.Split==uint.MaxValue || key.Stream!=0 || key.Ordinal!=0 :
                key.Kind!=ActionBirthKind.Feed || key.Split!=0 || key.Stream==0 || key.Stream==uint.MaxValue || key.Ordinal==0 || key.Ordinal==uint.MaxValue)
                throw Failure("invalid_attempt");
        }
        private static void ValidateCanonical(ulong entity,uint life)
        { if ((entity>>32!=1 && entity>>32!=2) || (uint)entity==0 || life==0 || life>int.MaxValue) throw Failure("invalid_canonical_life"); }
        private static void ValidateWindow(ActionBirthState journal)
        {
            if (journal.SpawnVersion==0 || journal.ReceiptTip==uint.MaxValue || journal.ReceiptFloor==0 ||
                journal.Receipts.Count>ReceiptWindow || (ulong)journal.ReceiptFloor>(ulong)journal.ReceiptTip+1 ||
                (ulong)journal.Receipts.Count!=(ulong)journal.ReceiptTip+1-journal.ReceiptFloor || journal.CalculateSize()>64*1024 ||
                journal.FeedStreamSeq==uint.MaxValue || (journal.FeedStreamSeq==0 ? journal.FeedHeld || journal.NextEmissionOrdinal!=0 : journal.NextEmissionOrdinal==0))
                throw Failure("receipt_gap");
            for (int i=0;i<journal.Receipts.Count;i++)
            {
                var receipt=journal.Receipts[i]; var attempt=new AttemptKey(receipt.Kind,receipt.SplitActionSeq,receipt.FeedStreamSeq,receipt.EmissionOrdinal);
                ValidateAttempt(attempt);
                if (receipt.ReceiptSeq!=journal.ReceiptFloor+(uint)i || receipt.SpawnVersion==0 || receipt.SpawnVersion>journal.SpawnVersion ||
                    receipt.Disposition<ActionDisposition.Executed || receipt.Disposition>ActionDisposition.Rejected || receipt.Births.Count>16 ||
                    (receipt.Disposition==ActionDisposition.Executed ? receipt.Births.Count==0 : receipt.Births.Count!=0) ||
                    (receipt.Disposition==ActionDisposition.Executed || receipt.Disposition==ActionDisposition.NoBirth ?
                        receipt.AppliedTick==0 || receipt.ActionClockMillis!=((ulong)receipt.AppliedTick-1)*40 :
                        receipt.AppliedTick!=0 || receipt.ActionClockMillis!=0) ||
                    (receipt.Kind==ActionBirthKind.Feed && receipt.FeedStreamSeq==journal.FeedStreamSeq && receipt.EmissionOrdinal>=journal.NextEmissionOrdinal))
                    throw Failure("invalid_receipt");
                var parents=new HashSet<uint>();
                foreach (var mapping in receipt.Births)
                {
                    ValidateCanonical(mapping.ChildEntityId,mapping.ChildLifeGeneration);
                    if (mapping.ParentSlot>=1024 || mapping.ParentLifeGeneration==0 || mapping.ParentLifeGeneration>int.MaxValue ||
                        mapping.ChildEntityId>>32!=(receipt.Kind==ActionBirthKind.Split?1UL:2UL) || !parents.Add(mapping.ParentSlot))
                        throw Failure("invalid_receipt");
                }
            }
        }
        private static byte[] Fingerprint(ActionBirthReceipt receipt)
        { using (var hash=SHA256.Create()) return hash.ComputeHash(receipt.ToByteArray()); }
        private static bool Same(byte[] x,byte[] y)
        { if (x.Length!=y.Length) return false; for (int i=0;i<x.Length;i++) if (x[i]!=y[i]) return false; return true; }
        private static InvalidOperationException Failure(string reason)
        { return new InvalidOperationException("prediction_birth_"+reason); }
    }
}
