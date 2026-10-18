using Ball.Network;
using Ball.Network.V1;

// Pure identity checks; they do not exercise the Unity renderer or claim that
// local speculative trajectories match authoritative world collisions.
public static class PredictionBirthLedgerChecks
{
    private static ulong Body(int slot) => (1UL << 32) | (uint)(slot + 1);
    private static ulong Feed(int fullPelletSlot) => (2UL << 32) | (uint)(fullPelletSlot + 1);
    public static void Run()
    {
        RecursiveClaimAndIdempotence();
        PartialEmptyAndShortLife();
        ScopeGapAndConflict();
        PruneKeepsPendingAndLongFeedBounded();
        Console.WriteLine("PREDICTION_BIRTH_LEDGER_CHECKS PASS recursive_parent_stable_ids arbitrary_authority_slots cumulative_duplicate_receipts " +
            "partial_empty_terminal sameframe_dead_child no_life_reuse_claim reset_old_spawn initial_window_floor atomic_conflict_capacity " +
            "pending_parent_prune long_feed_bounded shared_identity_only");
    }

    private static ActionBirthReceipt Split(uint seq,uint action,uint parent,uint parentLife,ulong child,uint childLife,bool alive=true,uint spawn=1) =>
        new() { ReceiptSeq=seq,AppliedTick=100+seq,ActionClockMillis=(99UL+seq)*40,SpawnVersion=spawn,
            Kind=ActionBirthKind.Split,SplitActionSeq=action,Disposition=ActionDisposition.Executed,
            Births={new ActionBirthMapping { ParentSlot=parent,ParentLifeGeneration=parentLife,ChildEntityId=child,ChildLifeGeneration=childLife,PostStepAlive=alive }} };
    private static ActionBirthReceipt Pulse(uint seq,uint stream,uint ordinal,uint parent,uint parentLife,ulong child,uint childLife,bool alive=true,uint spawn=1)
    {
        var r=Split(seq,0,parent,parentLife,child,childLife,alive,spawn);
        r.Kind=ActionBirthKind.Feed; r.FeedStreamSeq=stream; r.EmissionOrdinal=ordinal; return r;
    }
    private static ActionBirthState Journal(uint floor,uint tip,uint spawn=1,uint stream=0,uint next=0,bool held=false,params ActionBirthReceipt[] receipts)
    { var r=new ActionBirthState {SpawnVersion=spawn,ReceiptFloor=floor,ReceiptTip=tip,FeedStreamSeq=stream,NextEmissionOrdinal=next,FeedHeld=held};r.Receipts.Add(receipts);return r; }
    private static PredictionBirthIdentity Identity(PredictionBirthLedger ledger,ulong id)
    { Check(ledger.TryGetIdentity(id,out var identity),"Stable identity disappeared");return identity; }
    private static void RecursiveClaimAndIdempotence()
    {
        var l=new PredictionBirthLedger(); l.Reset(1);
        ulong root=l.GetOrCreateCanonical(Body(0),10),child=l.PredictSplit(1,root),grand=l.PredictSplit(2,child),spore=l.PredictFeed(1,1,grand);
        Check(l.PredictSplit(1,root)==child && l.IdentityCount==4,"Replaying a provisional key allocated another visual");
        var a=Split(1,1,0,10,Body(7),300); var b=Split(2,2,7,300,Body(2),777); var c=Pulse(3,1,1,2,777,Feed(5001),888);
        var journal=Journal(1,3,stream:1,next:2,held:true,receipts:[a,b,c]);
        var result=l.Apply(journal);
        Check(result.ReceiptCount==3 && result.LastReceiptSequence==3 && l.GetOrCreateCanonical(Body(7),300)==child &&
            l.GetOrCreateCanonical(Body(2),777)==grand && l.GetOrCreateCanonical(Feed(5001),888)==spore,
            "Recursive provisional parents did not retain their stable IDs across arbitrary canonical slot/life assignment");
        Check(Identity(l,child).IsClaimed && !Identity(l,child).IsTerminal && Identity(l,grand).ParentStableId==child &&
            Identity(l,spore).ParentStableId==grand && l.TryGetSplitAttempt(1,out var attempt) && attempt.IsTerminal && attempt.FromReceipt,
            "Completed attempt incorrectly terminated a living confirmed child");
        Check(l.Apply(journal.Clone()).ReceiptCount==0 && l.IdentityCount==4,"Duplicate cumulative window created another identity/receipt");
        Check(l.Apply(Journal(1,1,receipts:[a])).ReceiptCount==0 && l.LastReceiptSequence==3,"Older receipt window rolled identity state back");
        var returned=result.ProcessedReceipts;returned[0]=default;
        Check(result.Receipt(0).ReceiptSequence==1,"Caller mutated an apply result backing array");
        journal.Receipts[0].Births[0].ChildLifeGeneration=999;
        MustFail(()=>l.Apply(journal),"receipt_conflict");
        Check(l.GetOrCreateCanonical(Body(7),300)==child && l.LastReceiptSequence==3,"Conflicting duplicate partially mutated ledger");
    }
    private static void PartialEmptyAndShortLife()
    {
        var l=new PredictionBirthLedger();l.Reset(1);
        ulong a=l.GetOrCreateCanonical(Body(0),10),b=l.GetOrCreateCanonical(Body(1),20);
        ulong one=l.PredictSplit(1,a),missing=l.PredictSplit(1,b),orphan=l.PredictSplit(2,missing);
        l.Apply(Journal(1,1,receipts:[Split(1,1,0,10,Body(4),30)]));
        Check(!Identity(l,one).IsTerminal && Identity(l,missing).IsTerminal && Identity(l,missing).Disposition==ActionDisposition.NoBirth &&
            Identity(l,orphan).IsTerminal && l.PredictSplit(1,l.GetOrCreateCanonical(Body(2),40))==0,
            "Partial execution left an absent child/recursive orphan visible or allowed a terminal attempt to replay");
        var noBirth=new ActionBirthReceipt {ReceiptSeq=2,AppliedTick=102,ActionClockMillis=4040,SpawnVersion=1,
            Kind=ActionBirthKind.Split,SplitActionSeq=2,Disposition=ActionDisposition.NoBirth};
        l.Apply(Journal(2,2,receipts:[noBirth]));
        Check(l.TryGetSplitAttempt(2,out var ended)&&ended.IsTerminal&&ended.ReceiptSequence==2,"Empty attempted split lacked receipt-backed terminal status");
        ulong dead=l.PredictFeed(1,1,one);
        l.Apply(Journal(3,3,stream:1,next:2,held:true,receipts:[Pulse(3,1,1,4,30,Feed(2500),91,false)]));
        Check(Identity(l,dead).IsClaimed&&Identity(l,dead).IsTerminal&&!Identity(l,dead).PostStepAlive&&
            l.GetOrCreateCanonical(Feed(2500),91)==dead,"Same-frame dead birth did not resolve exactly once without resurrection");
        ulong newLife=l.GetOrCreateCanonical(Feed(2500),92);
        Check(newLife!=dead&&!Identity(l,newLife).IsTerminal,"Reused entity slot stole the old predicted visual life");
        ulong pending=l.PredictFeed(1,2,one);
        l.Apply(Journal(4,3,stream:1,next:2,held:false));
        Check(Identity(l,pending).IsTerminal&&l.TryGetFeedAttempt(1,2,out var closed)&&closed.IsTerminal&&!closed.FromReceipt,
            "Authoritative release left a future unexecuted pulse visible or pretended it was an executed receipt");
        Check(l.PredictFeed(1,3,one)==0,"An already closed stream manufactured a new future pulse");
        Check(!Identity(l,one).IsTerminal,"Closing feed terminated a separately confirmed body");
    }
    private static void ScopeGapAndConflict()
    {
        var l=new PredictionBirthLedger();l.Reset(2);
        var old=Split(8,1,0,10,Body(4),50,spawn:1);
        var empty=new ActionBirthReceipt {ReceiptSeq=9,AppliedTick=109,ActionClockMillis=4320,SpawnVersion=2,
            Kind=ActionBirthKind.Split,SplitActionSeq=1,Disposition=ActionDisposition.NoBirth};
        l.Apply(Journal(8,9,2,receipts:[old,empty]));
        Check(l.LastReceiptSequence==9&&l.IdentityCount==0&&l.AttemptCount==1&&!l.TryGetCanonical(Body(4),50,out _),
            "First retained window/old-spawn receipt created identities in the current spawn");
        MustFail(()=>l.Apply(Journal(11,10,2)),"receipt_gap");
        Check(l.LastReceiptSequence==9&&l.IdentityCount==0,"Gap failure partially advanced receipt state");
        ulong before=l.GetOrCreateCanonical(Body(0),10);l.Reset(2);
        Check(!l.TryGetIdentity(before,out _)&&l.GetOrCreateCanonical(Body(0),10)!=before,"New session reset reused a visual ID or retained old claims");
        MustFail(()=>l.Apply(Journal(1,0,1)),"spawn_scope");
        var collision=new PredictionBirthLedger();collision.Reset(1);
        ulong root=collision.GetOrCreateCanonical(Body(0),10),pred=collision.PredictSplit(1,root);
        ulong earlyCanonical=collision.GetOrCreateCanonical(Body(4),50);
        MustFail(()=>collision.Apply(Journal(1,1,receipts:[Split(1,1,0,10,Body(4),50)])),"identity_conflict");
        Check(collision.LastReceiptSequence==0&&!Identity(collision,pred).IsClaimed&&collision.GetOrCreateCanonical(Body(4),50)==earlyCanonical,
            "Conflicting preallocated canonical ID silently merged identities or partially committed");
        var self=new PredictionBirthLedger();self.Reset(1);self.GetOrCreateCanonical(Body(0),10);
        MustFail(()=>self.Apply(Journal(1,1,receipts:[Split(1,1,0,10,Body(0),10)])),"identity_conflict");
        Check(self.LastReceiptSequence==0&&self.IdentityCount==1,"Self-parent canonical identity created a cycle or partially committed");
        var cap=new PredictionBirthLedger(3);cap.Reset(1);ulong p=cap.GetOrCreateCanonical(Body(0),1);cap.PredictSplit(1,p);
        MustFail(()=>cap.GetOrCreateCanonical(Body(1),2),"capacity");
        Check(cap.EntryCount==3&&!cap.TryGetCanonical(Body(1),2,out _),"Capacity failure left a half-created canonical identity");
        var atomic=new PredictionBirthLedger(3);atomic.Reset(1);
        MustFail(()=>atomic.Apply(Journal(1,2,receipts:[Split(1,1,0,1,Body(1),2),Split(2,2,1,2,Body(2),3)])),"capacity");
        Check(atomic.IdentityCount==0&&atomic.AttemptCount==0&&atomic.LastReceiptSequence==0,"Apply capacity failure partially claimed an earlier receipt");
    }
    private static void PruneKeepsPendingAndLongFeedBounded()
    {
        var l=new PredictionBirthLedger();l.Reset(1);
        ulong root=l.GetOrCreateCanonical(Body(0),10),child=l.PredictSplit(1,root),grand=l.PredictSplit(2,child);
        l.Prune(1,new HashSet<ulong>{root});
        Check(l.TryGetIdentity(child,out _)&&l.TryGetIdentity(grand,out _)&&l.PredictSplit(2,child)==grand,"Prune removed an off-screen pending parent chain");
        l.Apply(Journal(1,1,receipts:[Split(1,1,0,10,Body(5),50)]));l.Prune(2,new HashSet<ulong>{root});
        Check(l.GetOrCreateCanonical(Body(5),50)==child,"Retiring a parent's completed key broke a pending descendant's canonical resolution");
        l.Apply(Journal(2,2,receipts:[Split(2,2,5,50,Body(8),80)]));l.Prune(3,new HashSet<ulong>{grand});
        Check(l.IdentityCount==1&&l.AttemptCount==0&&l.GetOrCreateCanonical(Body(8),80)==grand,"Prune changed a retained living child's stable ID");
        var feed=new PredictionBirthLedger(8);feed.Reset(1);ulong parent=feed.GetOrCreateCanonical(Body(0),10);
        for (uint i=1;i<=1000;i++)
        {
            ulong visual=feed.PredictFeed(1,i,parent);
            feed.Apply(Journal(i,i,stream:1,next:i+1,held:true,receipts:[Pulse(i,1,i,0,10,Feed(2000),1000+i)]));
            feed.Prune(i+1,new HashSet<ulong>{parent,visual});
            Check(feed.EntryCount==2&&feed.GetOrCreateCanonical(Feed(2000),1000+i)==visual,"Long held feed leaked ended attempts or changed the current claimed visual");
        }
        Check(feed.LastReceiptSequence==1000&&feed.IdentityCount==2,"Long session failed to preserve bounded progress");
    }
    private static void MustFail(Action action,string reason)
    {try {action();}catch(InvalidOperationException e)when(e.Message=="prediction_birth_"+reason){return;}throw new InvalidOperationException("Expected explicit atomic failure: "+reason);}
    private static void Check(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
