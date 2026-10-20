#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class NormalGameplaySmoke
    {
        private ActionCapture actionCapture;
        private void Update() { if(actionCapture!=null) actionCapture.Drive(); }
        private void LateUpdate() { if(actionCapture!=null) actionCapture.Sample(); }
        private async Task CaptureNormalActions(RoomDto room)
        {
            double seconds=NumberArgument("-ballNormalGameplayActionSeconds",45,45,120);
            double warmup=NumberArgument("-ballNormalGameplayWarmupSeconds",2,0,15);
            deadline=Math.Max(deadline,Time.realtimeSinceStartup+(float)(seconds+warmup+60));
            int peer=-1;
            foreach(var member in room.members) if(member.accountId!=accountId) { peer=member.playerSlot; break; }
            actionCapture=new ActionCapture(this,peer,seconds,warmup);
            report.performanceReport="normal-gameplay-performance.json";
            report.stage="normal_continuous_ui_actions";
            bool complete=await actionCapture.Completion;
            await actionCapture.Write(output);
            Check(complete,"normal_continuous_action_coverage_failed");
        }
        private static double NumberArgument(string key,double fallback,double min,double max)
        {
            string raw=Argument(key); if(raw==null)return fallback;
            double value;
            Check(double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out value)&&
                !double.IsNaN(value)&&!double.IsInfinity(value)&&value>=min&&value<=max,"normal_invalid_duration");
            return value;
        }
        private sealed class ActionCapture
        {
            private const int FrameCapacity=18000,BodyCapacity=FrameCapacity*32,ReceiptCapacity=4096;
            private const float WallGuardDistance=18;
            private const double WallGuardCooldown=.5,TurnIntentHold=.25;
            private static readonly string[] Phases={"straight","split_spam","feed_to_mass_limit","invalid_split_spam",
                "center_stop","turn_90","turn_180","feed_held","straight_end"};
            private static readonly double[] PhaseEnds={2,5,10,18,22,28,34,41,45};
            private readonly NormalGameplaySmoke driver;
            private readonly BallApplication app;
            private readonly RoomConnection connection;
            private readonly VirtualStick stick;
            private readonly HoldButton split,feed;
            private readonly PointerEventData stickPointer,splitPointer,feedPointer;
            private readonly Frame[] frames=new Frame[FrameCapacity];
            private readonly Geometry[] bodies=new Geometry[BodyCapacity];
            private readonly Receipt[] receipts=new Receipt[ReceiptCapacity];
            private readonly FeedFrameCapture feeds=new FeedFrameCapture();
            private readonly TaskCompletionSource<bool> completed=new TaskCompletionSource<bool>();
            private readonly int owner,peer;
            private readonly double started,duration,warmup;
            private ProfilerRecorder allocations;
            private readonly Summary summary;
            private bool running=true,feeding;
            private int phase=-2,eventFlags,splitSerial,frameCount,bodyCount,receiptCount,measuredFrames,previousErrors;
            private double lastFrame,nextSplit,firstMeasured,lastMeasured,allocatedSum;
            private long firstReceived,firstSent;
            private int firstGc0,firstGc1,firstGc2;
            private uint session,spawn;
            private float controlX,controlY;
            private bool controlCentered,controlFeed;
            private V2 uiDirection,lastMovingDirection=new V2(1,0),phaseIntentBase,phaseIntentDirection,guardFrom,guardTo;
            private int guardSerial,guardEvents,intentSerial,intentDegrees;
            private double guardAllowedAt,lastGuardAt=double.NegativeInfinity;
            public Task<bool> Completion { get { return completed.Task; } }
            [Serializable] private sealed class Stats
            {
                public int count;
                public double mean,p50,p95,p99,max;
                public static Stats From(double[] values,int count)
                {
                    var result=new Stats {count=count}; if(count==0)return result;
                    double sum=0;for(int i=0;i<count;i++)sum+=values[i];
                    Array.Sort(values,0,count);result.mean=sum/count;
                    result.p50=values[(int)Math.Floor((count-1)*.50)]; result.p95=values[(int)Math.Floor((count-1)*.95)];
                    result.p99=values[(int)Math.Floor((count-1)*.99)]; result.max=values[count-1];return result;
                }
            }
            [Serializable] private sealed class Summary
            {
                public bool passed,executionCoverage,completeWindow,gcRecorderValid,usesUdp,ownedMovementRequested,ownedActionRequested,
                    ownedMovementNegotiated,ownedActionNegotiated,independentControls,packedOwnedPhysicsRequested,packedOwnedPhysicsNegotiated;
                public string roomId,failure,scenario="normal-business-ui-actions",device,graphicsApi;
                public string captureInputPolicy="authority-bounds-inward-ui-v1: moving phase entries choose an inward cardinal heading; turn90 rotates the preceding actual UI heading by the more inward +/-90, turn180 reverses it. Turn intent is held for .25s before guard; an outward front edge within18wu uses the same cached VirtualStick UI events to turn inward, at most once per .5s. Stop phase is never guarded. No position/mass/AI change, row exclusion or retroactive change to prior captures.";
                public bool wallGuardEnabled=true,requiresOfflineInvalidSplitMovingCoverage=true;
                public string scope="Real normal application/default factory/business free matchmaking; every LateUpdate retained, including warmup, action, inactive slots, deaths and slow frames. Geometry is actual submitted renderer body/canonical-or-claimed feed output. Unclaimed provisional feed geometry is not exposed by FeedFrameCapture and is not asserted. UI request times are not physical touch-to-photon; latest submitted control may lag the UI. Receipt phase is observation-arrival phase, not authority execution phase. Raw traces and receipt/network counters include warmup; frame/GC/alloc summary uses the measurement window. GC/alloc are whole-process Unity frame counters observed at LateUpdate including this bounded observer, not call-stack attribution; marker completion may lag a frame. Arrays/cached UI events/recorder allocated before warmup; CSV/JSON/sorts written only after measurement. PASS denotes capture/input/receipt coverage, never a smoothness or FPS threshold. No wall/body-life/phase/slow-frame exclusion or forced positions/mass/AI. Single process window; peer can leave AOI. Render submit timings exclude GPU.";
                public string actionTraceFile="network-profile-actions.csv",feedTraceFile="network-profile-feeds.csv",frameTraceFile="normal-gameplay-frames.csv",receiptTraceFile="normal-gameplay-receipts.csv";
                public string[] actionPhasesVisited;
                public int width,height,controlledSlot,peerOwnerSlot,samples,actionTraceFrames,actionTraceRows,actionTraceDroppedFrames,
                    feedTraceFrames,feedTraceRows,feedTraceDroppedRows,receiptRows,receiptDroppedRows,requestedSplitActions,
                    requestedSplitsBelowMassThreshold,requestedSplitsAtFragmentLimit,actualNoBirthSplits,noBirthSplitsObservedInInvalidPhase,
                    feedBirths,splitBirths,feedNoBirthPulses,feedHeldFrames,stopFrames,ownedMovementPredictionFrames,ownedActionPredictionFrames,
                    ownerAbsentFrames,sessionChanges,spawnChanges,unityErrors,gcCollections,gcCollections1,gcCollections2,
                    wallGuardTurns,turn90IntentEvents,turn180IntentEvents;
                public double requestedMeasurementSeconds,warmupSeconds,measuredSeconds,framesPerSecond,managedAllocatedBytesPerFrameMean;
                public double wallGuardDistanceWorld=WallGuardDistance,wallGuardCooldownSeconds=WallGuardCooldown,turnIntentHoldSeconds=TurnIntentHold;
                public uint firstTick,lastTick,firstState,lastState;
                public long receivedBytes,sentBytes,claimedActionVisuals;
                public Stats frameIntervalMillis,pumpMillis,renderSubmitMillis,applicationUpdateMillis,stateSilenceMillis,ownLeadMillis;
                public int[] phaseFrames=new int[9],phaseBelowMassRequests=new int[9],phaseOwnerPresentFrames=new int[9],phaseHeldFeedFrames=new int[9];
            }
            private struct Frame
            {
                public double now,time,measured,delta,buffer,lead,silence,allocated,pump,render,update;
                public int phase,events,splitSerial,firstBody,bodyCount,ownCount,peerCount,largestOwn,largestPeer,gc0,gc1,gc2;
                public uint tick,state,baseline,session,spawn;
                public float x,y,cameraX,cameraY,cameraSize,aspect,uiX,uiY;
                public float intentBaseX,intentBaseY,intentX,intentY,guardFromX,guardFromY,guardToX,guardToY;
                public float boundsMinX,boundsMinY,boundsMaxX,boundsMaxY;
                public int guardSerial,guardEvents,intentSerial,intentDegrees;
                public int minX,minY,maxX,maxY;
                public bool centered,feed,ready,owned,actions,allocValid,boundsValid;
            }
            private struct AuthorityBounds
            {
                public bool Valid;
                public float MinX,MinY,MaxX,MaxY;
            }
            private struct Geometry
            {
                public int owner,slot,life,renderLife,renderSpawn;
                public uint epoch,renderEpoch;
                public ulong identity;
                public bool active,rendered;
                public V2 authority,velocity,position;
                public float mass,radius,renderMass,renderRadius;
                public double renderTime,bornAt;
            }
            private struct Receipt
            {
                public uint sequence,tick,session;
                public double time;
                public int phase,kind,disposition,birthCount;
            }
            public ActionCapture(NormalGameplaySmoke driver,int peer,double duration,double warmup)
            {
                this.driver=driver; app=driver.app; connection=driver.connection;this.peer=peer;
                this.duration=duration;this.warmup=warmup;owner=connection.Scene.ControlledSlot;
                stick=Find<VirtualStick>("StickArea");split=Find<Button>("分裂").GetComponent<HoldButton>();feed=Find<Button>("吐球").GetComponent<HoldButton>();
                Check(stick!=null&&stick.Ring!=null&&split!=null&&feed!=null,"normal_capture_ui_missing");
                stickPointer=Pointer(-9201,Vector2.zero);splitPointer=Pointer(-9202,Vector2.zero);feedPointer=Pointer(-9203,Vector2.zero);
                session=connection.Scene.SessionGeneration;spawn=(uint)connection.Scene.OwnedState.SpawnVersion;
                summary=new Summary {roomId=connection.Scene.RoomId,device=SystemInfo.deviceModel,graphicsApi=SystemInfo.graphicsDeviceType.ToString(),
                    width=Screen.width,height=Screen.height,controlledSlot=owner,peerOwnerSlot=peer,usesUdp=connection.UsesUdp,
                    ownedMovementRequested=connection.OwnedPrediction,ownedActionRequested=connection.ActionBirths,
                    ownedMovementNegotiated=connection.OwnedPredictionEnabled,ownedActionNegotiated=connection.ActionBirthsEnabled,
                    independentControls=connection.IndependentControlsEnabled,requestedMeasurementSeconds=duration,warmupSeconds=warmup,
                    packedOwnedPhysicsRequested=connection.PackedOwnedPhysics,packedOwnedPhysicsNegotiated=connection.PackedOwnedPhysicsEnabled,
                    firstTick=connection.Scene.ServerTick,firstState=connection.Scene.StateId};
                allocations=ProfilerRecorder.StartNew(ProfilerCategory.Memory,"GC Allocated In Frame",1);
                summary.gcRecorderValid=allocations.Valid;previousErrors=driver.report.unityErrors;
                firstReceived=connection.ReceivedBytes;firstSent=connection.SentBytes;
                started=lastFrame=Time.realtimeSinceStartupAsDouble;
            }
            public void ObserveControl(ControlFrame frame)
            { if(!running)return;controlX=frame.DirectionX/32767f;controlY=frame.DirectionY/32767f;controlCentered=frame.CenteredFeed;controlFeed=frame.FeedHeld; }
            public void ObserveReceipt(ReplicatedScene scene,ActionBirthReceiptSummary value)
            {
                if(!running)return;
                if(receiptCount<receipts.Length)receipts[receiptCount++]=new Receipt {sequence=value.ReceiptSeq,tick=scene.ServerTick,
                    session=scene.SessionGeneration,time=Time.realtimeSinceStartupAsDouble-started,phase=phase,kind=(int)value.Kind,
                    disposition=(int)value.Disposition,birthCount=value.BirthCount};
                else summary.receiptDroppedRows++;
                if(value.Kind==ActionBirthKind.Split)
                {
                    if(value.Disposition==ActionDisposition.NoBirth) { summary.actualNoBirthSplits++;if(phase==3)summary.noBirthSplitsObservedInInvalidPhase++; }
                    if(value.Disposition==ActionDisposition.Executed)summary.splitBirths+=value.BirthCount;
                }
                else
                {
                    if(value.Disposition==ActionDisposition.NoBirth)summary.feedNoBirthPulses++;
                    if(value.Disposition==ActionDisposition.Executed)summary.feedBirths+=value.BirthCount;
                }
            }
            public void Drive()
            {
                if(!running)return;
                try
                {
                    if(!Live()) { Complete("normal_capture_connection_or_route_lost");return; }
                    double now=Time.realtimeSinceStartupAsDouble,measured=now-started-warmup;
                    AuthorityBounds bounds=ReadAuthorityBounds();
                    int next=-1;
                    if(measured>=0) { double nominal=measured*45/duration;next=0;while(next<8&&nominal>=PhaseEnds[next])next++; }
                    if(next!=phase)
                    {
                        phase=next;eventFlags|=1;
                        phaseIntentBase=lastMovingDirection;intentSerial++;intentDegrees=phase==5?90:phase==6?180:0;
                        if(phase==4)phaseIntentDirection=new V2();
                        else if(phase==5)
                        {
                            V2 left=new V2(-phaseIntentBase.Y,phaseIntentBase.X),right=new V2(phaseIntentBase.Y,-phaseIntentBase.X);
                            V2 inward=TowardCenter(bounds);
                            bool turnLeft=left.X*inward.X+left.Y*inward.Y>=right.X*inward.X+right.Y*inward.Y;
                            phaseIntentDirection=turnLeft?left:right;intentDegrees=turnLeft?90:-90;
                            summary.turn90IntentEvents++;
                        }
                        else if(phase==6) {phaseIntentDirection=phaseIntentBase*-1;summary.turn180IntentEvents++;}
                        else phaseIntentDirection=InwardDirection(bounds,lastMovingDirection);
                        uiDirection=phaseIntentDirection;
                        if(uiDirection.LengthSquared>0)lastMovingDirection=uiDirection;
                        guardAllowedAt=now+(intentDegrees==0?0:TurnIntentHold);
                        SteerCached(uiDirection);HoldFeed(phase==2||phase==7);
                    }
                    ApplyWallGuard(bounds,now);
                    if((phase==1||phase==3)&&measured>=nextSplit)
                    {
                        nextSplit=measured+(phase==1?.8:.16);splitSerial++;eventFlags|=2;summary.requestedSplitActions++;
                        bool eligible=false;int count=0;
                        foreach(var body in connection.Scene.Bodies)if(body.Active&&body.Owner==owner) {count++;if(body.Mass>36)eligible=true;}
                        if(!eligible&&count>0) {summary.requestedSplitsBelowMassThreshold++;summary.phaseBelowMassRequests[phase]++;}
                        if(count>=16)summary.requestedSplitsAtFragmentLimit++;
                        split.OnPointerDown(splitPointer);split.OnPointerUp(splitPointer);split.OnPointerClick(splitPointer);
                    }
                }
                catch { Complete("normal_capture_input_failed"); }
            }
            private bool Live()
            { return app!=null&&app.Route==AppRoute.Gameplay&&connection.IsConnected&&connection.Failure==null&&connection.Scene.Ready&&connection.Scene.RoomId==summary.roomId; }
            private AuthorityBounds ReadAuthorityBounds()
            {
                var bounds=new AuthorityBounds();
                var current=connection.Scene.Bodies;
                int first=owner*16,end=Math.Min(current.Length,first+16);
                for(int slot=first;slot>=0&&slot<end;slot++)
                {
                    var body=current[slot];if(!body.Active||body.Owner!=owner)continue;
                    // MatchSimulation clamps the center with half the body
                    // radius. Use actual authority, not a smoothed camera or
                    // a speculative rendered fragment, for this input policy.
                    float margin=body.Radius*.5f,x=body.Position.X,y=body.Position.Y;
                    if(float.IsNaN(x)||float.IsInfinity(x)||float.IsNaN(y)||float.IsInfinity(y)||float.IsNaN(margin)||float.IsInfinity(margin))
                        return new AuthorityBounds();
                    if(!bounds.Valid) {bounds.Valid=true;bounds.MinX=x-margin;bounds.MaxX=x+margin;bounds.MinY=y-margin;bounds.MaxY=y+margin;}
                    else {bounds.MinX=Math.Min(bounds.MinX,x-margin);bounds.MaxX=Math.Max(bounds.MaxX,x+margin);bounds.MinY=Math.Min(bounds.MinY,y-margin);bounds.MaxY=Math.Max(bounds.MaxY,y+margin);}
                }
                return bounds;
            }
            private static V2 TowardCenter(AuthorityBounds bounds)
            {
                return bounds.Valid?new V2(125-(bounds.MinX+bounds.MaxX)*.5f,125-(bounds.MinY+bounds.MaxY)*.5f):new V2();
            }
            private static V2 InwardDirection(AuthorityBounds bounds,V2 fallback)
            {
                V2 center=TowardCenter(bounds);
                if(!bounds.Valid||center.LengthSquared<.0001f)return fallback.LengthSquared>0?fallback:new V2(1,0);
                return Math.Abs(center.X)>=Math.Abs(center.Y)?new V2(center.X>=0?1:-1,0):new V2(0,center.Y>=0?1:-1);
            }
            private void ApplyWallGuard(AuthorityBounds bounds,double now)
            {
                if(phase==4||!bounds.Valid||now<guardAllowedAt||now-lastGuardAt<WallGuardCooldown)return;
                bool outward=uiDirection.X>0&&250-bounds.MaxX<WallGuardDistance||uiDirection.X<0&&bounds.MinX<WallGuardDistance||
                    uiDirection.Y>0&&250-bounds.MaxY<WallGuardDistance||uiDirection.Y<0&&bounds.MinY<WallGuardDistance;
                if(!outward)return;
                V2 next=InwardDirection(bounds,uiDirection*-1);
                // A wide fragment group can straddle the center while its
                // leading edge touches a wall. Still turn away in that case.
                if((next-uiDirection).LengthSquared<.0001f)next=uiDirection*-1;
                guardFrom=uiDirection;guardTo=next;uiDirection=lastMovingDirection=next;
                guardSerial++;guardEvents|=1;summary.wallGuardTurns++;lastGuardAt=now;
                SteerCached(uiDirection);
            }
            private void SteerCached(V2 direction)
            {
                Vector2 center=RectTransformUtility.WorldToScreenPoint(null,stick.Ring.position);
                Check(center.x<Screen.width*.5f,"normal_capture_stick_outside_touch_area");
                stickPointer.position=center;stick.OnPointerDown(stickPointer);
                stickPointer.position=RectTransformUtility.WorldToScreenPoint(null,stick.Ring.TransformPoint(new Vector3(direction.X,direction.Y,0)*stick.Ring.rect.width*.5625f));
                stick.OnDrag(stickPointer);stick.OnPointerUp(stickPointer);
            }
            private void HoldFeed(bool held)
            {
                if(held==feeding)return;feeding=held;
                if(held)feed.OnPointerDown(feedPointer);else {feed.OnPointerUp(feedPointer);feed.OnPointerClick(feedPointer);}
            }
            public void Sample()
            {
                if(!running)return;
                if(!Live()) {Complete("normal_capture_connection_or_route_lost");return;}
                if(frameCount>=frames.Length||bodyCount+32>bodies.Length) {summary.actionTraceDroppedFrames++;Complete("normal_capture_capacity");return;}
                double now=Time.realtimeSinceStartupAsDouble,elapsed=now-started;
                var scene=connection.Scene;var camera=app.ProfileCamera;var cameraPosition=camera.transform.position;var view=scene.View;
                var state=scene.OwnedState;
                AuthorityBounds bounds=ReadAuthorityBounds();
                var frame=new Frame {now=now,time=elapsed,measured=elapsed-warmup,delta=now-lastFrame,phase=phase,events=eventFlags,splitSerial=splitSerial,
                    firstBody=bodyCount,largestOwn=-1,largestPeer=-1,tick=scene.ServerTick,state=scene.StateId,baseline=scene.BaselineId,
                    session=scene.SessionGeneration,spawn=state==null?0:(uint)state.SpawnVersion,x=controlX,y=controlY,centered=controlCentered,feed=controlFeed,
                    uiX=uiDirection.X,uiY=uiDirection.Y,cameraX=cameraPosition.x,cameraY=cameraPosition.y,cameraSize=camera.orthographicSize,aspect=camera.aspect,
                    guardSerial=guardSerial,guardEvents=guardEvents,intentSerial=intentSerial,intentDegrees=intentDegrees,
                    intentBaseX=phaseIntentBase.X,intentBaseY=phaseIntentBase.Y,intentX=phaseIntentDirection.X,intentY=phaseIntentDirection.Y,
                    guardFromX=guardFrom.X,guardFromY=guardFrom.Y,guardToX=guardTo.X,guardToY=guardTo.Y,
                    boundsValid=bounds.Valid,boundsMinX=bounds.MinX,boundsMinY=bounds.MinY,boundsMaxX=bounds.MaxX,boundsMaxY=bounds.MaxY,
                    minX=view==null?0:view.MinX,minY=view==null?0:view.MinY,maxX=view==null?0:view.MaxX,maxY=view==null?0:view.MaxY,ready=scene.Ready,
                    buffer=app.ProfilePresentationDelayMillis,lead=app.ProfileOwnLeadMillis,silence=connection.StateSilenceMillis,
                    owned=app.ProfileOwnedPredictionActive,actions=app.ProfileOwnedActionPredictionActive,
                    pump=app.NetworkPumpMillis,render=app.NetworkRenderMillis,update=app.NetworkUpdateMillis,
                    allocValid=allocations.Valid,allocated=allocations.Valid?allocations.LastValue:-1,
                    gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2)};
                float ownLargest=0,peerLargest=0;
                for(int slot=0;slot<scene.Bodies.Length;slot++)
                {
                    int bodyOwner=slot/16;if(bodyOwner!=owner&&bodyOwner!=peer)continue;
                    var body=scene.Bodies[slot];NetworkPresentation.BodyPresentationSample visual;float radius;
                    bool rendered=app.TryProfileBodyVisual(slot,out visual,out radius);
                    bodies[bodyCount++]=new Geometry {owner=bodyOwner,slot=slot,life=body.Generation,epoch=app.ProfileBodyPresentationEpoch(slot),
                        active=body.Active,rendered=rendered,authority=body.Position,velocity=body.Velocity,mass=body.Mass,radius=body.Active?body.Radius:0,
                        position=visual.Position,renderLife=rendered?visual.LifeGeneration:0,renderEpoch=rendered?visual.Epoch:0,
                        renderSpawn=rendered?visual.SpawnVersion:0,renderMass=rendered?visual.Mass:0,renderRadius=radius,
                        renderTime=app.ProfileBodyRenderTime(bodyOwner),bornAt=rendered?visual.BornAt:-1,identity=visual.VisualIdentity};
                    if(!body.Active)continue;
                    if(bodyOwner==owner) {frame.ownCount++;if(body.Mass>ownLargest){ownLargest=body.Mass;frame.largestOwn=slot;}}
                    else {frame.peerCount++;if(body.Mass>peerLargest){peerLargest=body.Mass;frame.largestPeer=slot;}}
                }
                frame.bodyCount=bodyCount-frame.firstBody;frames[frameCount++]=frame;eventFlags=guardEvents=0;lastFrame=now;
                feeds.Sample(app,elapsed,phase);
                if(frame.session!=session){summary.sessionChanges++;session=frame.session;}
                if(frame.spawn!=spawn){summary.spawnChanges++;spawn=frame.spawn;}
                if(frame.measured>=0)
                {
                    if(measuredFrames==0){firstMeasured=now;firstGc0=frame.gc0;firstGc1=frame.gc1;firstGc2=frame.gc2;}
                    measuredFrames++;lastMeasured=now;if(frame.allocated>=0)allocatedSum+=frame.allocated;
                    if(phase>=0) {summary.phaseFrames[phase]++;if(frame.ownCount>0)summary.phaseOwnerPresentFrames[phase]++;if(frame.feed&&frame.ownCount>0)summary.phaseHeldFeedFrames[phase]++;}
                    if(frame.ownCount==0)summary.ownerAbsentFrames++;
                    if(frame.feed)summary.feedHeldFrames++;if(frame.centered)summary.stopFrames++;
                    if(frame.owned)summary.ownedMovementPredictionFrames++;if(frame.actions)summary.ownedActionPredictionFrames++;
                }
                if(frame.measured>=duration)Complete(null);
            }
            private void Complete(string failure)
            {
                if(!running)return;running=false;
                summary.failure=failure;summary.completeWindow=frameCount>0&&frames[frameCount-1].measured>=duration;
                try {HoldFeed(false);SteerCached(new V2());} catch {summary.failure=summary.failure??"normal_capture_input_release_failed";}
                summary.actionTraceFrames=frameCount;summary.actionTraceRows=bodyCount;summary.samples=measuredFrames;
                summary.receiptRows=receiptCount;summary.feedTraceFrames=feeds.Frames;summary.feedTraceRows=feeds.Count;summary.feedTraceDroppedRows=feeds.Dropped;
                summary.measuredSeconds=measuredFrames>1?lastMeasured-firstMeasured:0;
                summary.framesPerSecond=summary.measuredSeconds>0?(measuredFrames-1)/summary.measuredSeconds:0;
                summary.managedAllocatedBytesPerFrameMean=allocations.Valid&&measuredFrames>0?allocatedSum/measuredFrames:-1;
                summary.gcCollections=measuredFrames>0?GC.CollectionCount(0)-firstGc0:-1;summary.gcCollections1=measuredFrames>0?GC.CollectionCount(1)-firstGc1:-1;summary.gcCollections2=measuredFrames>0?GC.CollectionCount(2)-firstGc2:-1;
                summary.unityErrors=driver.report.unityErrors-previousErrors;summary.lastTick=connection.Scene.ServerTick;summary.lastState=connection.Scene.StateId;
                summary.receivedBytes=connection.ReceivedBytes-firstReceived;summary.sentBytes=connection.SentBytes-firstSent;
                summary.claimedActionVisuals=driver.Owned.ClaimedActionVisuals;
                summary.actionPhasesVisited=new string[9];bool phasesComplete=true;
                for(int i=0;i<9;i++){summary.actionPhasesVisited[i]=summary.phaseFrames[i]>0?Phases[i]:"missing:"+Phases[i];if(summary.phaseFrames[i]==0||summary.phaseOwnerPresentFrames[i]==0)phasesComplete=false;}
                summary.executionCoverage=phasesComplete&&summary.phaseBelowMassRequests[3]>0&&summary.noBirthSplitsObservedInInvalidPhase>0&&
                    summary.phaseHeldFeedFrames[2]>0&&summary.phaseHeldFeedFrames[7]>0&&summary.stopFrames>0&&summary.ownerAbsentFrames==0;
                summary.passed=summary.failure==null&&summary.completeWindow&&summary.executionCoverage&&summary.actionTraceDroppedFrames==0&&
                    summary.feedTraceDroppedRows==0&&summary.receiptDroppedRows==0&&summary.unityErrors==0&&summary.gcRecorderValid&&summary.sessionChanges==0;
                if(!summary.passed&&summary.failure==null)summary.failure=!summary.executionCoverage?"normal_capture_actual_action_coverage_missing":"normal_capture_integrity_or_counter_failed";
                allocations.Dispose();completed.TrySetResult(summary.passed);
            }
            public void StopAfterDriverFailure() {if(running)Complete("normal_driver_failed_during_capture");}
            public async Task Write(string output)
            {
                Summarize();
                await WriteActions(Path.Combine(output,summary.actionTraceFile));
                WriteFrames(Path.Combine(output,summary.frameTraceFile));WriteReceipts(Path.Combine(output,summary.receiptTraceFile));
                feeds.Write(Path.Combine(output,summary.feedTraceFile));
                File.WriteAllText(Path.Combine(output,"normal-gameplay-performance.json"),JsonUtility.ToJson(summary,true));
            }
            private void Summarize()
            {
                var dt=new double[measuredFrames];var pump=new double[measuredFrames];var render=new double[measuredFrames];
                var update=new double[measuredFrames];var silence=new double[measuredFrames];var lead=new double[measuredFrames];int n=0,intervals=0;
                for(int i=0;i<frameCount;i++)if(frames[i].measured>=0)
                {
                    var f=frames[i];if(n>0)dt[intervals++]=f.delta*1000;
                    pump[n]=f.pump;render[n]=f.render;update[n]=f.update;silence[n]=f.silence;lead[n]=f.lead;n++;
                }
                summary.frameIntervalMillis=Stats.From(dt,intervals);summary.pumpMillis=Stats.From(pump,n);summary.renderSubmitMillis=Stats.From(render,n);
                summary.applicationUpdateMillis=Stats.From(update,n);summary.stateSilenceMillis=Stats.From(silence,n);summary.ownLeadMillis=Stats.From(lead,n);
            }
            private static void Number(TextWriter writer,double value) {writer.Write(',');writer.Write(value.ToString("R",CultureInfo.InvariantCulture));}
            private static void Word(TextWriter writer,string value){writer.Write(',');writer.Write(value);}
            private static string Phase(int value){return value<0?"warmup":Phases[value];}
            private async Task WriteActions(string path)
            {
                using(var writer=new StreamWriter(path,false,new UTF8Encoding(false),65536))
                {
                    writer.WriteLine("frame,elapsed_seconds,measurement_seconds,delta_seconds,phase,event_flags_1_phase_enter_2_split_request,split_request_serial,command_x,command_y,centered,feed,server_tick,state,baseline,own_count,peer_count,largest_own_slot,largest_peer_slot,owner,body_slot,life,presentation_epoch,active,rendered,authority_x,authority_y,authority_vx,authority_vy,mass,radius,render_x,render_y,camera_x,camera_y,camera_size,buffer_ms,own_lead_ms,render_life,render_epoch,render_mass,render_radius,render_spawn_version,render_time_seconds,render_born_at,visual_identity,camera_aspect,scene_view_min_x,scene_view_min_y,scene_view_max_x,scene_view_max_y,scene_ready");
                    for(int i=0;i<frameCount;i++)
                    {
                        var f=frames[i];
                        for(int n=f.firstBody;n<f.firstBody+f.bodyCount;n++)
                        {
                            var b=bodies[n];writer.Write(i);Number(writer,f.time);Number(writer,f.measured);Number(writer,f.delta);Word(writer,Phase(f.phase));
                            Number(writer,f.events);Number(writer,f.splitSerial);Number(writer,f.x);Number(writer,f.y);Number(writer,f.centered?1:0);Number(writer,f.feed?1:0);
                            Number(writer,f.tick);Number(writer,f.state);Number(writer,f.baseline);Number(writer,f.ownCount);Number(writer,f.peerCount);Number(writer,f.largestOwn);Number(writer,f.largestPeer);
                            Number(writer,b.owner);Number(writer,b.slot);Number(writer,b.life);Number(writer,b.epoch);Number(writer,b.active?1:0);Number(writer,b.rendered?1:0);
                            Number(writer,b.authority.X);Number(writer,b.authority.Y);Number(writer,b.velocity.X);Number(writer,b.velocity.Y);Number(writer,b.mass);Number(writer,b.radius);
                            Number(writer,b.position.X);Number(writer,b.position.Y);Number(writer,f.cameraX);Number(writer,f.cameraY);Number(writer,f.cameraSize);Number(writer,f.buffer);Number(writer,f.lead);
                            Number(writer,b.renderLife);Number(writer,b.renderEpoch);Number(writer,b.renderMass);Number(writer,b.renderRadius);Number(writer,b.renderSpawn);
                            Number(writer,b.renderTime);Number(writer,b.bornAt);Word(writer,b.identity.ToString(CultureInfo.InvariantCulture));Number(writer,f.aspect);
                            Number(writer,f.minX);Number(writer,f.minY);Number(writer,f.maxX);Number(writer,f.maxY);Number(writer,f.ready?1:0);writer.WriteLine();
                        }
                        if((i&63)==63){writer.Flush();await Task.Yield();}
                    }
                }
            }
            private void WriteFrames(string path)
            {
                using(var writer=new StreamWriter(path,false,new UTF8Encoding(false),65536))
                {
                    writer.WriteLine("frame,elapsed_seconds,measurement_seconds,delta_seconds,phase,allocated_bytes_recorder_last_value,allocation_counter_valid,gc0_total,gc1_total,gc2_total,pump_ms,render_submit_ms,application_update_ms,state_silence_ms,own_lead_ms,buffer_ms,owned_active,owned_actions_active,session_generation,spawn_version,ui_requested_x,ui_requested_y,control_x,control_y,control_centered,control_feed,server_tick,state,own_count,peer_count,wall_guard_serial,wall_guard_events_1_turn,phase_intent_serial,phase_turn_intent_degrees,phase_intent_base_x,phase_intent_base_y,phase_intent_x,phase_intent_y,wall_guard_from_x,wall_guard_from_y,wall_guard_to_x,wall_guard_to_y,authority_bounds_valid,authority_bounds_min_x,authority_bounds_min_y,authority_bounds_max_x,authority_bounds_max_y");
                    for(int i=0;i<frameCount;i++)
                    {
                        var f=frames[i];writer.Write(i);Number(writer,f.time);Number(writer,f.measured);Number(writer,f.delta);Word(writer,Phase(f.phase));
                        Number(writer,f.allocated);Number(writer,f.allocValid?1:0);Number(writer,f.gc0);Number(writer,f.gc1);Number(writer,f.gc2);Number(writer,f.pump);
                        Number(writer,f.render);Number(writer,f.update);Number(writer,f.silence);Number(writer,f.lead);Number(writer,f.buffer);Number(writer,f.owned?1:0);Number(writer,f.actions?1:0);
                        Number(writer,f.session);Number(writer,f.spawn);Number(writer,f.uiX);Number(writer,f.uiY);Number(writer,f.x);Number(writer,f.y);Number(writer,f.centered?1:0);Number(writer,f.feed?1:0);
                        Number(writer,f.tick);Number(writer,f.state);Number(writer,f.ownCount);Number(writer,f.peerCount);
                        Number(writer,f.guardSerial);Number(writer,f.guardEvents);Number(writer,f.intentSerial);Number(writer,f.intentDegrees);
                        Number(writer,f.intentBaseX);Number(writer,f.intentBaseY);Number(writer,f.intentX);Number(writer,f.intentY);
                        Number(writer,f.guardFromX);Number(writer,f.guardFromY);Number(writer,f.guardToX);Number(writer,f.guardToY);
                        Number(writer,f.boundsValid?1:0);Number(writer,f.boundsMinX);Number(writer,f.boundsMinY);Number(writer,f.boundsMaxX);Number(writer,f.boundsMaxY);writer.WriteLine();
                    }
                }
            }
            private void WriteReceipts(string path)
            {
                using(var writer=new StreamWriter(path,false,new UTF8Encoding(false),65536))
                {
                    writer.WriteLine("elapsed_seconds,arrival_phase,receipt_seq,session_generation,observed_server_tick,kind_0_split_1_feed,disposition_0_executed_1_no_birth_2_expired_3_cancelled_4_rejected,birth_count");
                    for(int i=0;i<receiptCount;i++)
                    {
                        var r=receipts[i];writer.Write(r.time.ToString("R",CultureInfo.InvariantCulture));Word(writer,Phase(r.phase));Number(writer,r.sequence);Number(writer,r.session);
                        Number(writer,r.tick);Number(writer,r.kind);Number(writer,r.disposition);Number(writer,r.birthCount);writer.WriteLine();
                    }
                }
            }
        }
    }
}
#endif
