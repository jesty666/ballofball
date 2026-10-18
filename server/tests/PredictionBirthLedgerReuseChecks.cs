using Ball.Network;
using Ball.Network.V1;

// Duplicate authority images must preserve validation and all stable IDs while
// avoiding transactional dictionary copies when no identity state can change.
public static class PredictionBirthLedgerReuseChecks
{
    public static void Run()
    {
        ClosedStateAndPrune();
        DuplicateStillValidates();
        EmptySnapshotAllocation();
        Console.WriteLine("PREDICTION_BIRTH_LEDGER_REUSE_CHECKS PASS identical_verified_state_no_copy closed_stream_future_pending " +
            "terminal_parent_cascade_after_prune metadata_change_still_closes malformed_duplicate_atomic no_receipt_capture_alloc_bounded");
    }
    private static ulong Body(int slot)=>(1ul<<32)|(uint)(slot+1);
    private static ActionBirthState Empty(uint floor=1,uint tip=0,uint stream=0,uint next=0,bool held=false)=>
        new() {SpawnVersion=1,ReceiptFloor=floor,ReceiptTip=tip,FeedStreamSeq=stream,NextEmissionOrdinal=next,FeedHeld=held};
    private static ActionBirthReceipt Split()=>new() {ReceiptSeq=1,AppliedTick=101,ActionClockMillis=4000,SpawnVersion=1,
        Kind=ActionBirthKind.Split,SplitActionSeq=1,Disposition=ActionDisposition.Executed,
        Births={new ActionBirthMapping {ParentSlot=0,ParentLifeGeneration=10,ChildEntityId=Body(4),ChildLifeGeneration=30,PostStepAlive=true}}};
    private static PredictionBirthIdentity Identity(PredictionBirthLedger ledger,ulong id)
    {Check(ledger.TryGetIdentity(id,out var value),"Identity disappeared");return value;}
    private static void ClosedStateAndPrune()
    {
        var ledger=new PredictionBirthLedger();ledger.Reset(1);
        ulong root=ledger.GetOrCreateCanonical(Body(0),10),second=ledger.GetOrCreateCanonical(Body(1),20);
        ulong actual=ledger.PredictSplit(1,root),absent=ledger.PredictSplit(1,second),orphan=ledger.PredictSplit(2,absent);
        var journal=Empty(tip:1);journal.Receipts.Add(Split());ledger.Apply(journal);
        Check(Identity(ledger,actual).IsClaimed&&!Identity(ledger,actual).IsTerminal&&Identity(ledger,absent).IsTerminal&&
            Identity(ledger,orphan).IsTerminal,"Initial actual partial split did not cascade an orphan");
        ledger.Prune(2,new HashSet<ulong>{root,actual,absent,orphan});
        var before=Identity(ledger,orphan);var trimmed=Empty(2,1);
        Check(ledger.Apply(trimmed).ReceiptCount==0&&Identity(ledger,orphan).Equals(before)&&
            ledger.GetOrCreateCanonical(Body(4),30)==actual,"Same-tip trimmed window changed a pruned canonical/cascade result");
        Check(ledger.PredictSplit(3,orphan)==0,"A terminal parent created a new descendant");

        // Local prediction can add a future stream between two identical
        // authority images. That future press must remain pending; a state
        // transition actually closing it must still run the slow transaction.
        var closed=Empty(2,1,1,1,false);ledger.Apply(closed);
        Check(ledger.PredictFeed(1,1,root)==0,"Closed stream accepted a speculative future pulse");
        ulong future=ledger.PredictFeed(2,1,root);Check(future!=0,"Future stream did not create a pending visual");
        ledger.Apply(closed.Clone());
        Check(!Identity(ledger,future).IsTerminal,"Identical old closed state cancelled a new future stream");
        ledger.Prune(2,new HashSet<ulong>{root,actual,future});ledger.Apply(closed.Clone());
        Check(!Identity(ledger,future).IsTerminal,"Pruning followed by duplicate authority cancelled a pending future press");
        var newHeld=Empty(2,1,2,1,true);ledger.Apply(newHeld);
        Check(!Identity(ledger,future).IsTerminal,"Opening the pending stream prematurely terminated it");
        var newClosed=newHeld.Clone();newClosed.FeedHeld=false;ledger.Apply(newClosed);
        Check(Identity(ledger,future).IsTerminal&&ledger.TryGetFeedAttempt(2,1,out var status)&&status.IsTerminal&&!status.FromReceipt,
            "Changed held metadata with an unchanged receipt tip skipped required terminal closure");
        var final=Identity(ledger,future);ledger.Apply(newClosed.Clone());
        Check(Identity(ledger,future).Equals(final),"Repeated terminal state changed a stable identity");
    }
    private static void DuplicateStillValidates()
    {
        var ledger=new PredictionBirthLedger();ledger.Reset(1);
        ulong root=ledger.GetOrCreateCanonical(Body(0),10),pending=ledger.PredictSplit(1,root);
        var journal=Empty(tip:1);journal.Receipts.Add(Split());ledger.Apply(journal);
        var original=Identity(ledger,pending);
        void Reject(Action<ActionBirthState> change)
        {
            var bad=journal.Clone();change(bad);bool rejected=false;
            try {ledger.Apply(bad);}catch(InvalidOperationException){rejected=true;}
            Check(rejected&&Identity(ledger,pending).Equals(original)&&ledger.LastReceiptSequence==1,
                "Duplicate fast path bypassed validation/fingerprint checks or mutated identity on failure");
        }
        Reject(j=>j.Receipts[0].Births[0].ChildLifeGeneration++);
        Reject(j=>j.SpawnVersion=2);
        Reject(j=>j.ReceiptFloor=3);
        Reject(j=>j.Receipts[0].AppliedTick=0);
        Reject(j=>j.Receipts[0].Kind=(ActionBirthKind)99);
        Check(ledger.Apply(journal.Clone()).ReceiptCount==0&&ledger.GetOrCreateCanonical(Body(4),30)==pending,
            "A valid cloned duplicate did not preserve the exact claim");
    }
    private static void EmptySnapshotAllocation()
    {
        var ledger=new PredictionBirthLedger();ledger.Reset(1);
        ulong[] roots=new ulong[16];for(int i=0;i<16;i++)roots[i]=ledger.GetOrCreateCanonical(Body(i),10);
        var journal=Empty();ledger.Apply(journal);
        for(int i=0;i<200;i++)ledger.Apply(journal);
        long before=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<2000;i++)ledger.Apply(journal);
        double bytes=(GC.GetAllocatedBytesForCurrentThread()-before)/2000.0;
        Check(bytes<=256,"A no-receipt authority snapshot still allocates transactional ledger dictionaries: "+bytes+" bytes");
        for(int i=0;i<16;i++)Check(ledger.GetOrCreateCanonical(Body(i),10)==roots[i],"Allocation optimization changed a canonical root ID");
        Console.WriteLine($"PREDICTION_BIRTH_LEDGER_DUPLICATE_ALLOCATION bytes_per_call={bytes:F2} identities={ledger.IdentityCount} verified_same_tip=true");
    }
    private static void Check(bool value,string message) {if(!value)throw new InvalidOperationException(message);}
}
