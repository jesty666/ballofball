using Ball.Domain;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Ball.Runtime
{
    public sealed class GameInput
    {
        public V2 TouchDirection;
        public bool TouchCentered;
        public bool TargetRelativeFeed = true;
        public bool FeedHeld;
        public bool FastHeldFeed=true;
        private bool feedClicksEnabled;private long feedClockOrigin;
        public bool FeedClicksEnabled {get{return feedClicksEnabled;}set{if(value==feedClicksEnabled)return;feedClicksEnabled=value;BeginFeedClickSession();}}
        private FeedClickGate feedClickGate=new FeedClickGate();
        private readonly System.Collections.Generic.Queue<PlayerCommand> actions=new System.Collections.Generic.Queue<PlayerCommand>(16);
        private bool feedPressed;private long feedPressedAt;
        private static long RealtimeMilliseconds {get{return (long)(Time.realtimeSinceStartupAsDouble*1000);}}
        private long InputMilliseconds {get{return RealtimeMilliseconds-feedClockOrigin;}}
        public void BeginFeedClickSession()
        {
            feedClockOrigin=RealtimeMilliseconds;feedClickGate=new FeedClickGate();RemovePendingFeedClicks();
            feedPressed=false;feedPressedAt=0;FeedHeld=false;
        }
        public void SetFeedPressed(bool pressed)
        {
            if(!FeedClicksEnabled){FeedHeld=pressed;return;}
            if(pressed&&!feedPressed)feedPressedAt=InputMilliseconds;
            feedPressed=pressed;FeedHeld=false;
        }
        public void ClickFeed()
        {
            if(!FeedClicksEnabled)return;
            long now=InputMilliseconds;
            bool keyboard;var axis=MovementDirection(out keyboard);
            if(feedClickGate.TrySelect(now))actions.Enqueue(new PlayerCommand {
                FeedClick=true,FeedClickMilliseconds=now,FeedClickDirection=axis,
                CenteredFeed=!keyboard&&TouchCentered,TargetRelativeFeed=!keyboard&&TargetRelativeFeed });
        }
        public bool KeepLastDirection;
        public bool ImmediateStopRequested { get; private set; }
        public System.Action Stopped;
        private PlayerCommand submittedSteering;
        private float lastSplitInputTime;
        private int splitInputCount;
        private System.DateTime splitInputWindow=System.DateTime.Now;
        public System.Func<bool> SplitAvailable;
        public bool UseSubmittedSteeringForSplits { get; set; }
        public bool NativeSteeringEnabled { get; set; }
        public int PendingActionCount { get { return actions.Count; } }
        public void SetSubmittedSteering(PlayerCommand command)
        { submittedSteering=command; }
        private V2 persistedDirection;
        private V2 presentationDirection;
        private int polledStickFinger = int.MinValue;
        private int traceBudget = 96;
        // Read-only render sampling must not consume action edges or change
        // command submission. Released drags retain TouchDirection.
        public V2 PresentationDirection
        {
            get
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if(profileExclusive)return profileCommand.Direction;
#endif
                bool keyboard; V2 input=MovementDirection(out keyboard);
                return keyboard?input:presentationDirection;
            }
        }
        private V2 MovementDirection(out bool keyboard)
        {
            float x=(Input.GetKey(KeyCode.D)||Input.GetKey(KeyCode.RightArrow)?1:0)-(Input.GetKey(KeyCode.A)||Input.GetKey(KeyCode.LeftArrow)?1:0);
            float y=(Input.GetKey(KeyCode.W)||Input.GetKey(KeyCode.UpArrow)?1:0)-(Input.GetKey(KeyCode.S)||Input.GetKey(KeyCode.DownArrow)?1:0);
            keyboard=x!=0||y!=0;return keyboard?new V2(x,y).Normalized:TouchDirection;
        }
        private readonly System.Collections.Generic.List<RaycastResult> hits=new System.Collections.Generic.List<RaycastResult>(16);
        private PointerEventData touchProbe;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private bool profileExclusive;
        private int profileSplits;
        private PlayerCommand profileCommand;
        public PlayerCommand ProfileCommand { get { return profileCommand; } }
        public void SetProfileCommand(PlayerCommand command)
        { profileExclusive=true; if(command.Split) profileSplits++; command.Split=false; profileCommand=command; }
        public void QueueProfileSplit() { profileSplits++; }
        public void ReleaseProfileControl() { profileExclusive=false; Clear(); }
#endif
        public void RequestSplit()
        { QueueRequestedSplit(Time.realtimeSinceStartup,System.DateTime.Now); }
        private bool QueueRequestedSplit(float now,System.DateTime wallTime)
        {
            if(SplitAvailable!=null&&!SplitAvailable())return false;
            // SelfPlayerEvent's default DivideDamping gate precedes transport.
            // Accepted requests retain their independent reliable snapshots.
            if(!(now-lastSplitInputTime>.12f*.5f))return false;
            if(splitInputCount>=10)
            {
                if((wallTime-splitInputWindow).TotalSeconds<1)return false;
                splitInputCount=0;splitInputWindow=wallTime;
            }
            splitInputCount++;lastSplitInputTime=now;QueueSplit();return true;
        }
        public void QueueSplit()
        {
            bool keyboard;V2 direction=UseSubmittedSteeringForSplits?submittedSteering.Direction:MovementDirection(out keyboard);
            if(!UseSubmittedSteeringForSplits&&NativeSteeringEnabled)
                direction=NativeHumanSteering.Apply(new PlayerCommand {Direction=direction}).Direction;
            actions.Enqueue(new PlayerCommand {Split=true,HasSplitDirection=true,SplitDirection=direction,SplitRatio=.5f});
        }
        private void RemovePendingFeedClicks()
        {
            int count=actions.Count;
            while(count-->0) { PlayerCommand command=actions.Dequeue(); if(!command.FeedClick)actions.Enqueue(command); }
        }
        public void CancelActions()
        {
            FeedHeld=false;feedPressed=false;actions.Clear();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            profileSplits=0;
#endif
        }
        public void Clear() {
            ResetTouch(); ImmediateStopRequested=false;CancelActions(); submittedSteering=new PlayerCommand(); polledStickFinger=int.MinValue;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            profileCommand=new PlayerCommand(); profileSplits=0;
#endif
            if(Stopped!=null) Stopped();
        }
        public bool ConsumeImmediateStopRequest()
        { bool requested=ImmediateStopRequested;ImmediateStopRequested=false;return requested; }
        public void RequestImmediateStop() { ImmediateStopRequested=true; }
        public void BeginTouch()
        {
            // UITouchControl keeps the previous movement/arrow target while a
            // new finger is still inside its drag threshold. The first
            // meaningful drag sample replaces it; merely touching the wheel
            // must not create a transient centered command.
            if (Debug.isDebugBuild && traceBudget > 0) Trace("stick.begin centered=1");
        }
        public void SetTouchDirection(V2 direction, bool centered)
        {
            // Touch movement still feeds through qcore's nullable direction
            // path. The shared target point, rather than the raw stick axis,
            // decides whether separated fragments cross or run parallel.
            SetTouchDirection(direction, centered, true);
        }
        public void SetTouchDirection(V2 direction, bool centered, bool targetRelativeFeed)
        {
            TouchCentered = centered;
            // Keep the presentation direction separate from the control
            // vector. Centering still stops movement, while the arrow remains
            // latched until the stop gesture is released.
            if (centered) TouchDirection = new V2();
            else
            {
                // The official JostickOffset controls when a direction is
                // sent, not how the direction itself is interpolated.
                TouchDirection=direction;
                presentationDirection = direction;
            }
            TargetRelativeFeed = targetRelativeFeed;
            if (!centered) KeepLastDirection = false;
            if (!centered && HasSteeringSample(direction)) persistedDirection = direction;
            if (Debug.isDebugBuild && traceBudget > 0)
                Trace("stick.sample centered="+(centered?1:0)+" dir="+TouchDirection.X.ToString("0.###")+","+TouchDirection.Y.ToString("0.###"));
        }
        public void SetDraggedTouchDirection(V2 direction, bool targetRelativeFeed)
        {
            SetTouchDirection(direction,false,targetRelativeFeed);
            // An accepted drag can return exactly to its origin. That zero is
            // the latest steering sample, not a request to reuse an older one.
            persistedDirection=direction;
        }
        public void ReleaseTouch()
        {
            bool centeredAtRelease = TouchCentered;
            if (centeredAtRelease)
            {
                // A centered release stops movement, but the native arrow
                // remains latched until the page/gameplay state clears it.
                // Do not restore the old control vector for simulation.
                TouchDirection = new V2();
                persistedDirection = new V2();
                KeepLastDirection = false;
                TouchCentered = true;
                TargetRelativeFeed = true;
            }
            else
            {
                // A directional drag keeps its last steering target after
                // release until a later centered tap explicitly stops it.
                if (HasSteeringSample(TouchDirection)) persistedDirection = TouchDirection;
                presentationDirection = persistedDirection;
                TouchDirection = persistedDirection;
                TouchCentered = false;
                KeepLastDirection = HasSteeringSample(TouchDirection);
            }
            if (Debug.isDebugBuild && traceBudget > 0)
                Trace("stick.release dir="+TouchDirection.X.ToString("0.###")+","+TouchDirection.Y.ToString("0.###"));
        }
        private bool HasSteeringSample(V2 direction)
        {
            // A nonzero source can decode to native power zero and still SET.
            return NativeSteeringEnabled ? direction.X!=0f||direction.Y!=0f : direction.LengthSquared>.000001f;
        }
        public void ResetTouch()
        {
            TouchDirection = new V2(); TouchCentered = false; TargetRelativeFeed = true; persistedDirection = new V2(); presentationDirection = new V2(); KeepLastDirection = false;
        }
        public void Poll()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if(profileExclusive) return;
#endif
            if(FeedClicksEnabled){if(Input.GetKeyDown(KeyCode.E))SetFeedPressed(true);if(Input.GetKeyUp(KeyCode.E)){bool click=feedPressed;SetFeedPressed(false);if(click)ClickFeed();}if(feedPressed)FeedHeld=InputMilliseconds-feedPressedAt>=(FastHeldFeed?MatchConfig.HeldFeedMilliseconds:MatchConfig.LegacyHeldFeedMilliseconds);}
            // Split trigger mode is a mobile touch setting; keyboard remains
            // an immediate desktop/debug shortcut.
            if (Input.GetKeyDown(KeyCode.Space)) RequestSplit();
            for(int i=0;i<Input.touchCount;i++)
            {
                Touch touch=Input.GetTouch(i);
                if(touch.phase==TouchPhase.Began&&touch.position.x<Screen.width*.5f&&!TouchHitsUI(touch))
                { polledStickFinger=touch.fingerId; BeginTouch(); }
                else if((touch.phase==TouchPhase.Ended||touch.phase==TouchPhase.Canceled)&&touch.fingerId==polledStickFinger)
                { polledStickFinger=int.MinValue; ReleaseTouch(); }
            }
        }
        private bool TouchHitsUI(Touch touch)
        {
            if(EventSystem.current==null) return false;
            if(touchProbe==null) touchProbe=new PointerEventData(EventSystem.current);
            touchProbe.Reset(); touchProbe.position=touch.position; touchProbe.pointerId=touch.fingerId;
            hits.Clear(); EventSystem.current.RaycastAll(touchProbe,hits); return hits.Count>0;
        }
        public PlayerCommand SteeringOnlyCommand()
        {
            var command=new PlayerCommand { Direction=TouchDirection,KeepLastDirection=KeepLastDirection,
                CenteredFeed=TouchCentered,TargetRelativeFeed=TargetRelativeFeed };
            return NativeSteeringEnabled?NativeHumanSteering.Apply(command):command;
        }
        public PlayerCommand CurrentCommand()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if(profileExclusive) { var result=profileCommand;result.Split=false;result.FeedClick=false;return result; }
#endif
            bool keyboard;V2 direction=MovementDirection(out keyboard);
            PlayerCommand command = new PlayerCommand { Direction = direction, KeepLastDirection = KeepLastDirection,
                CenteredFeed = !keyboard && TouchCentered,
                TargetRelativeFeed = !keyboard && TargetRelativeFeed,
                Feed = FeedHeld || !FeedClicksEnabled&&Input.GetKey(KeyCode.E) };
            command.FastHeldFeed=FastHeldFeed&&command.Feed;
            return NativeSteeringEnabled?NativeHumanSteering.Apply(command):command;
        }
        public PlayerCommand Consume(Camera camera, V2 player)
        {
            PlayerCommand command=CurrentCommand();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if(profileExclusive) { command.Split=profileSplits>0;if(profileSplits>0)profileSplits--;return command; }
#endif
            ApplyNextAction(ref command);
            if (Debug.isDebugBuild && traceBudget > 0)
                Trace("consume dir="+command.Direction.X.ToString("0.###")+","+command.Direction.Y.ToString("0.###")+" centered="+(command.CenteredFeed?1:0)+" feed="+(command.Feed?1:0));
            return command;
        }
        public bool TryConsumeAction(out PlayerCommand command)
        {
            command=CurrentCommand();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if(profileExclusive)
            {
                if(profileSplits==0)return false;
                profileSplits--;command.Split=true;command.HasSplitDirection=true;command.SplitDirection=profileCommand.Direction;
                return true;
            }
#endif
            return ApplyNextAction(ref command);
        }
        private bool ApplyNextAction(ref PlayerCommand command)
        {
            if(actions.Count==0)return false;
            PlayerCommand action=actions.Dequeue();
            command.Split=action.Split;command.HasSplitDirection=action.HasSplitDirection;
            command.SplitDirection=action.SplitDirection;command.SplitRatio=action.SplitRatio;
            if(action.FeedClick)
            {
                command.Feed=false;command.FastHeldFeed=false;command.FeedClick=true;
                command.FeedClickMilliseconds=action.FeedClickMilliseconds;command.FeedClickDirection=action.FeedClickDirection;
                command.CenteredFeed=action.CenteredFeed;command.TargetRelativeFeed=action.TargetRelativeFeed;
            }
            return true;
        }
        private void Trace(string message)
        {
            if (!Debug.isDebugBuild || traceBudget<=0) return;
            traceBudget--; Debug.Log("BALL_INPUT "+message);
        }
    }

    [DefaultExecutionOrder(10)]
    public sealed class HoldButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerClickHandler,
        IPointerEnterHandler,IPointerExitHandler,IInitializePotentialDragHandler,IDragHandler
    {
        public System.Action<bool> Held;
        public System.Action Clicked;
        private int pointer=int.MinValue;
        private int releasedPointer=int.MinValue;
        private Vector2 lastSamplePosition,totalDelta;
        private GameObject pressRaycastTarget,currentRaycastTarget;
        private float pressTime;
        private bool pointerOver,dragStarted,clickEligible;
        private float dragThresholdSquared,clickThresholdSquared;
        public void OnPointerDown(PointerEventData data)
        {
            if(pointer!=int.MinValue)return;
            pointer=data.pointerId;releasedPointer=int.MinValue;lastSamplePosition=data.position;totalDelta=Vector2.zero;pressTime=Time.realtimeSinceStartup;
            pressRaycastTarget=currentRaycastTarget=data.pointerCurrentRaycast.gameObject;
            pointerOver=true;dragStarted=false;clickEligible=true;
            float drag=data.pointerId<0?4:ControlSettings.JoystickDragThresholdPixels;
            float click=data.pointerId<0?10:40;
            dragThresholdSquared=drag*drag;clickThresholdSquared=click*click;
            Held?.Invoke(true);
        }
        public void OnPointerUp(PointerEventData data)
        {
            if(data.pointerId!=pointer)return;
            releasedPointer=clickEligible&&pressRaycastTarget!=null&&data.pointerCurrentRaycast.gameObject==pressRaycastTarget?pointer:int.MinValue;
            pointer=int.MinValue;pressRaycastTarget=currentRaycastTarget=null;Held?.Invoke(false);
        }
        public void OnPointerClick(PointerEventData data)
        { if(data.pointerId!=releasedPointer)return;releasedPointer=int.MinValue;Clicked?.Invoke(); }
        public void OnPointerEnter(PointerEventData data)
        { if(data.pointerId==pointer)pointerOver=true; }
        public void OnPointerExit(PointerEventData data)
        { if(data.pointerId==pointer){pointerOver=false;dragStarted=true;} }
        public void OnInitializePotentialDrag(PointerEventData data) {data.useDragThreshold=false;}
        public void OnDrag(PointerEventData data)
        { ObservePointerSample(data); }
        internal void ObservePointerSample(PointerEventData data)
        {
            if(data.pointerId!=pointer)return;
            if(data.position.x==lastSamplePosition.x&&data.position.y==lastSamplePosition.y&&data.pointerCurrentRaycast.gameObject==currentRaycastTarget)return;
            totalDelta+=data.position-lastSamplePosition;lastSamplePosition=data.position;
            currentRaycastTarget=data.pointerCurrentRaycast.gameObject;
            float distance=totalDelta.sqrMagnitude;
            if(currentRaycastTarget!=pressRaycastTarget||distance>dragThresholdSquared)dragStarted=true;
            if(dragStarted&&distance>clickThresholdSquared)clickEligible=false;
        }
        private void Update() {UpdateClickNotification(Time.realtimeSinceStartup);}
        private void UpdateClickNotification(float now)
        {
            // UICamera clears the click before its optional long-press tooltip.
            // Release is processed first; pointer-up does not add a time gate.
            if(pointer!=int.MinValue&&pointerOver&&currentRaycastTarget==pressRaycastTarget&&!dragStarted&&now-pressTime>1f)clickEligible=false;
        }
        public void Stop() {pointer=releasedPointer=int.MinValue;pressRaycastTarget=currentRaycastTarget=null;clickEligible=false;Held?.Invoke(false);}
        private void OnDisable() { Stop(); }
    }

    public sealed class VirtualStick : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler, IPointerClickHandler, IInitializePotentialDragHandler, IBeginDragHandler
    {
        // qcore receives a null direction while the wheel is centered. The
        // official touch layer uses one drag threshold for this transition;
        // it does not use a second exit threshold.
        public GameInput InputSource;
        public RectTransform Knob;
        public RectTransform Ring;
        private Vector2 center;
        private Vector2 lastSamplePosition,totalDelta;
        private int pointer = int.MinValue;
        private int releasedPointer = int.MinValue;
        private int blockedPressTouchID = int.MinValue;
        private bool dragging;
        private bool clickEligible,clickDragStarted;
        private float pressTime;
        private float clickThresholdSquared;
        private GameObject pressRaycastTarget,lastRaycastTarget;
        private bool targetRelativeFeed = true;
        public bool IsTouching { get { return pointer != int.MinValue; } }
        public bool IsDragging { get { return dragging; } }
        // Names retained alongside the Unity-facing properties for parity
        // with UITouchControl's runtime fields.
        public bool isTouching { get { return IsTouching; } }
        public bool isDraging { get { return IsDragging; } }
        public int touchID { get { return pointer; } }
        internal float DragDistanceSquared { get { return totalDelta.sqrMagnitude; } }
        private void OnEnable() { ControlSettings.ApplyJoystickDragThreshold(); }
        private void Update()
        {
            // Android can drop UI drag callbacks while the floating ring is
            // being shown. Sample the owning finger directly so the last
            // steering vector still reaches GameInput before release.
            if (InputSource == null) return;
            Touch? active = null;
            for (int i = 0; i < Input.touchCount; i++)
            {
                Touch touch = Input.GetTouch(i);
                if (pointer == int.MinValue)
                {
                    if (blockedPressTouchID != int.MinValue)
                    {
                        if (touch.fingerId == blockedPressTouchID && (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled))
                            blockedPressTouchID = int.MinValue;
                        continue;
                    }
                    if (touch.phase == TouchPhase.Began && CanBeginAt(touch.position,touch.fingerId))
                    {
                        pointer = touch.fingerId;
                        BeginPointer(touch.fingerId, touch.position);
                        active = touch;
                    }
                }
                else if (touch.fingerId == pointer) active = touch;
                else if (touch.fingerId == blockedPressTouchID)
                {
                    if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled)
                        blockedPressTouchID = int.MinValue;
                }
                else if (touch.phase == TouchPhase.Began && blockedPressTouchID == int.MinValue && (ControlSettings.FullscreenStick || touch.position.x < Screen.width * .5f))
                    blockedPressTouchID = touch.fingerId;
            }
            if (!active.HasValue)
            {
                // Android may remove the touch before Unity sends Ended or
                // PointerUp. Treat the missing owner as a release so the
                // native last-direction state is preserved.
                if (pointer >= 0) ReleasePointer(false);
                else if(pointer!=int.MinValue)UpdateClickNotification(Time.realtimeSinceStartup,Input.mousePosition);
                return;
            }
            ProcessTouchSample(active.Value.phase,active.Value.position);
        }
        private void ProcessTouchSample(TouchPhase phase,Vector2 position)
        {
            if(pointer==int.MinValue)return;
            if (phase == TouchPhase.Ended || phase == TouchPhase.Canceled)
            {
                bool allowClick=phase==TouchPhase.Ended&&clickEligible&&pressRaycastTarget!=null&&RaycastTargetAt(position,pointer)==pressRaycastTarget;
                ReleasePointer(allowClick);
                return;
            }
            if (phase == TouchPhase.Moved || phase == TouchPhase.Stationary)
            {
                UpdateClickNotification(Time.realtimeSinceStartup,position);
                UpdateFromScreen(position);
            }
        }
        private PointerEventData stickProbe;
        private readonly System.Collections.Generic.List<RaycastResult> stickHits=new System.Collections.Generic.List<RaycastResult>(16);
        public bool CanBeginAt(Vector2 position,int fingerId)
        {
            if((!ControlSettings.FullscreenStick&&position.x>=Screen.width*.5f)||EventSystem.current==null) return false;
            // Use the same click handler as EventSystem release dispatch.
            // A nested button can share our ancestors without owning the wheel.
            return IsClickTargetAt(position,fingerId);
        }
        private bool IsClickTargetAt(Vector2 position,int fingerId)
        {
            GameObject target=RaycastTargetAt(position,fingerId);
            return target!=null&&ExecuteEvents.GetEventHandler<IPointerClickHandler>(target)==gameObject;
        }
        private GameObject RaycastTargetAt(Vector2 position,int fingerId)
        {
            if(EventSystem.current==null)return null;
            if(stickProbe==null)stickProbe=new PointerEventData(EventSystem.current);
            stickProbe.Reset();stickProbe.position=position;stickProbe.pointerId=fingerId;
            stickHits.Clear();EventSystem.current.RaycastAll(stickProbe,stickHits);
            return stickHits.Count>0?stickHits[0].gameObject:null;
        }
        private void UpdateClickNotification(float now,Vector2 position)
        {
            if(pointer==int.MinValue)return;
            ObserveClickDelta(position,RaycastTargetAt(position,pointer));
            if(clickEligible&&!dragging&&!clickDragStarted&&now-pressTime>1f)clickEligible=false;
        }
        internal void ObservePointerSample(PointerEventData data)
        {
            if(data.pointerId!=pointer)return;
            ObserveClickDelta(data.position,data.pointerCurrentRaycast.gameObject);
        }
        private void ObserveClickDelta(Vector2 position,GameObject target)
        {
            // Raw and EventSystem can see the same sample in either order.
            if(position.x==lastSamplePosition.x&&position.y==lastSamplePosition.y&&target==lastRaycastTarget)return;
            totalDelta+=position-lastSamplePosition;lastSamplePosition=position;
            lastRaycastTarget=target;
            float threshold=pointer<0?4f:ControlSettings.JoystickDragThresholdPixels;
            if(target!=pressRaycastTarget||totalDelta.sqrMagnitude>threshold*threshold)clickDragStarted=true;
            if((dragging||clickDragStarted)&&totalDelta.sqrMagnitude>clickThresholdSquared)clickEligible=false;
        }
        public void ReleaseForUI() { releasedPointer=int.MinValue;if(pointer!=int.MinValue)ReleasePointer(false); }
        public void OnPointerDown(PointerEventData data)
        {
            OnPressNew(data);
        }
        public void OnPress(PointerEventData data)
        {
            OnPressNew(data);
        }
        public void OnPressNew(PointerEventData data)
        {
            if(!CanBeginAt(data.position,data.pointerId)) return;
            // The raw-touch fallback and EventSystem can observe the same
            // finger in either order. Treat that duplicate down event as
            // idempotent; it must not clear the saved steering vector.
            if(!ControlSettings.FullscreenStick&&data.position.x>=Screen.width*.5f) return;
            if (pointer != int.MinValue)
            {
                if (pointer != data.pointerId && blockedPressTouchID == int.MinValue)
                    blockedPressTouchID = data.pointerId;
                return;
            }
            // Keep one owner in the default (AntiJoyStick=false) mode.
            if (blockedPressTouchID != int.MinValue) return;
            pointer = data.pointerId;
            dragging = false;
            targetRelativeFeed = true;
            BeginPointer(data.pointerId, data.position, data.pressEventCamera);
        }
        public void OnDrag(PointerEventData data)
        {
            if (data.pointerId != pointer) return;
            OnDragNew(data);
        }
        public void OnBeginDrag(PointerEventData data)
        {
            if (data.pointerId == pointer) OnDragStart(data);
        }
        private void OnDragStart(PointerEventData data)
        {
            // EventSystem has already accepted its screen-pixel threshold.
            dragging=true;
            UpdateClickNotification(Time.realtimeSinceStartup,data.position);
            if(InputSource!=null)InputSource.BeginTouch();
            UpdateFromScreen(data.position, data.pressEventCamera);
        }
        private void OnDragNew(PointerEventData data)
        {
            UpdateClickNotification(Time.realtimeSinceStartup,data.position);
            UpdateFromScreen(data.position, data.pressEventCamera);
        }
        private void BeginPointer(int pointerId, Vector2 position, Camera eventCamera = null)
        {
            pointer = pointerId;
            releasedPointer = int.MinValue;
            dragging = false;
            clickEligible=true;clickDragStarted=false;pressTime=Time.realtimeSinceStartup;
            lastSamplePosition=position;totalDelta=Vector2.zero;
            float clickThreshold=pointerId<0?10f:40f;clickThresholdSquared=clickThreshold*clickThreshold;
            pressRaycastTarget=lastRaycastTarget=RaycastTargetAt(position,pointerId);
            RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)transform,position,eventCamera,out center);
            if(Ring!=null)
            {
                if(ControlSettings.FixedStick) center=Ring.localPosition;
                else Ring.anchorMin=Ring.anchorMax=new Vector2(.5f,.5f);
            }
            if(Ring!=null) { Ring.gameObject.SetActive(true); if(!ControlSettings.FixedStick) Ring.anchoredPosition=center; }
            if(Knob!=null)Knob.anchoredPosition=Vector2.zero;
        }
        private void UpdateFromScreen(Vector2 position, Camera eventCamera = null)
        {
            if(!dragging)
            {
                float dragThreshold=pointer<0?4f:ControlSettings.JoystickDragThresholdPixels;
                float distanceSquared=totalDelta.sqrMagnitude;
                // Before the first accepted drag all earlier raw hits still equal
                // the press hit; UICamera starts immediately on the first change.
                bool changedTarget=RaycastTargetAt(position,pointer)!=pressRaycastTarget;
                if(!changedTarget&&distanceSquared<=dragThreshold*dragThreshold)return;
                dragging=true;
                if(InputSource!=null)InputSource.BeginTouch();
            }
            Vector2 local;
            RectTransform rect = (RectTransform)transform;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, position, eventCamera, out local);
            // Preserve the configured travel geometry; this is independent
            // of the screen-pixel drag-start threshold.
            float ringWidth=Ring!=null&&Ring.rect.width>1f?Ring.rect.width:138f;
            float travel=ringWidth*(90f/138f);
            Vector2 offset=local-center;
            local=center+Vector2.ClampMagnitude(offset, travel);
            if (Knob != null) Knob.anchoredPosition = local-center;
            Vector2 direction = (local-center) / travel;
            // qcore exposes no analog 0.56/0.72 cutoff. Touch feeds always
            // use its nullable/target-relative path. As the target moves
            // farther from the fragment group, the native geometry naturally
            // transitions from crossing to parallel feeds.
            targetRelativeFeed = true;
            if (InputSource != null) InputSource.SetDraggedTouchDirection(new V2(direction.x, direction.y), targetRelativeFeed);
        }
        public void OnPointerUp(PointerEventData data)
        {
            if (data.pointerId == blockedPressTouchID)
            {
                blockedPressTouchID = int.MinValue;
                return;
            }
            if (data.pointerId != pointer) return;
            bool clickCandidate=clickEligible&&pressRaycastTarget!=null&&data.pointerCurrentRaycast.gameObject==pressRaycastTarget;
            ReleasePointer(false);
            if(clickCandidate)releasedPointer=data.pointerId;
        }
        public void OnPointerClick(PointerEventData data)
        {
            if(data.pointerId!=releasedPointer)return;
            releasedPointer=int.MinValue;OnClick();
        }
        private void ReleasePointer(bool allowClick=true)
        {
            pointer=releasedPointer=int.MinValue;
            pressRaycastTarget=lastRaycastTarget=null;
            targetRelativeFeed = true;
            bool shouldClick=allowClick&&clickEligible;dragging=false;
            clickEligible=false;clickDragStarted=false;
            // The native movement controller keeps its last steering vector
            // after the touch ends. Reset only the visual control; a later
            // touch can replace this vector from its first non-center sample.
            if (InputSource != null) InputSource.ReleaseTouch();
            if (Knob != null) Knob.anchoredPosition = Vector2.zero;
            if(Ring!=null) Ring.gameObject.SetActive(ControlSettings.FixedStick);
            if(shouldClick) OnClick();
        }
        public void OnClick()
        {
            if (InputSource != null)
            {
                InputSource.SetTouchDirection(new V2(),true,true);
                InputSource.ReleaseTouch();
                InputSource.RequestImmediateStop();
            }
        }
        public void OnInitializePotentialDrag(PointerEventData data)
        {
            ControlSettings.ApplyJoystickDragThreshold();
            data.useDragThreshold=true;
        }
        private void OnDisable() { ResetJoystick(); }
        public void ResetJoystick()
        {
            pointer = releasedPointer = int.MinValue; blockedPressTouchID = int.MinValue; dragging=false;clickEligible=false;clickDragStarted=false;targetRelativeFeed = true;
            pressRaycastTarget=lastRaycastTarget=null;
            if (Knob != null) Knob.anchoredPosition = Vector2.zero;
            if(Ring!=null) Ring.gameObject.SetActive(ControlSettings.FixedStick);
            if (InputSource != null) InputSource.ResetTouch();
        }
        public void Stop() { ResetJoystick(); }
    }
}
