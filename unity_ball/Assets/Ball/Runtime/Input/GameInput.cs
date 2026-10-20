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
        public bool FeedClicksEnabled {get{return feedClicksEnabled;}set{if(value==feedClicksEnabled)return;feedClicksEnabled=value;feedClockOrigin=RealtimeMilliseconds;feedClickGate=new FeedClickGate();feedClicks.Clear();feedPressed=false;FeedHeld=false;}}
        private FeedClickGate feedClickGate=new FeedClickGate();
        private readonly System.Collections.Generic.Queue<PlayerCommand> feedClicks=new System.Collections.Generic.Queue<PlayerCommand>();
        private bool feedPressed;private long feedPressedAt;
        private static long RealtimeMilliseconds {get{return (long)(Time.realtimeSinceStartupAsDouble*1000);}}
        private long InputMilliseconds {get{return RealtimeMilliseconds-feedClockOrigin;}}
        public void SetFeedPressed(bool pressed)
        {
            if(!FeedClicksEnabled){FeedHeld=pressed;return;}
            if(pressed&&!feedPressed){
                feedPressedAt=InputMilliseconds;
                bool keyboard;var axis=MovementDirection(out keyboard);
                if(feedClickGate.TrySelect(feedPressedAt)&&feedClicks.Count<16)feedClicks.Enqueue(new PlayerCommand {
                    FeedClick=true,FeedClickMilliseconds=feedPressedAt,FeedClickDirection=axis,
                    CenteredFeed=!keyboard&&TouchCentered,TargetRelativeFeed=!keyboard&&TargetRelativeFeed });
            }
            feedPressed=pressed;FeedHeld=false;
        }
        public bool KeepLastDirection;
        public bool ImmediateStopRequested { get; private set; }
        public System.Action Stopped;
        private bool split;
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
        private bool profileExclusive,profileSplit;
        private PlayerCommand profileCommand;
        public PlayerCommand ProfileCommand { get { return profileCommand; } }
        public void SetProfileCommand(PlayerCommand command)
        { profileExclusive=true; if(command.Split) profileSplit=true; command.Split=false; profileCommand=command; }
        public void QueueProfileSplit() { profileSplit=true; }
        public void ReleaseProfileControl() { profileExclusive=false; Clear(); }
#endif
        public void QueueSplit() { split = true; }
        public void CancelActions() { FeedHeld=false;feedPressed=false;feedClicks.Clear();split=false; }
        public void Clear() {
            ResetTouch(); ImmediateStopRequested=false;FeedHeld = false;feedPressed=false;feedClicks.Clear(); split = false; polledStickFinger=int.MinValue;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            profileCommand=new PlayerCommand(); profileSplit=false;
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
            if (!centered && direction.LengthSquared > .000001f) persistedDirection = direction;
            if (Debug.isDebugBuild && traceBudget > 0)
                Trace("stick.sample centered="+(centered?1:0)+" dir="+TouchDirection.X.ToString("0.###")+","+TouchDirection.Y.ToString("0.###"));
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
                if (TouchDirection.LengthSquared > .000001f) persistedDirection = TouchDirection;
                presentationDirection = persistedDirection;
                TouchDirection = persistedDirection;
                TouchCentered = false;
                KeepLastDirection = TouchDirection.LengthSquared > .000001f;
            }
            if (Debug.isDebugBuild && traceBudget > 0)
                Trace("stick.release dir="+TouchDirection.X.ToString("0.###")+","+TouchDirection.Y.ToString("0.###"));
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
            if(FeedClicksEnabled){if(Input.GetKeyDown(KeyCode.E))SetFeedPressed(true);if(Input.GetKeyUp(KeyCode.E))SetFeedPressed(false);if(feedPressed)FeedHeld=InputMilliseconds-feedPressedAt>=(FastHeldFeed?MatchConfig.HeldFeedMilliseconds:MatchConfig.LegacyHeldFeedMilliseconds);}
            // Split trigger mode is a mobile touch setting; keyboard remains
            // an immediate desktop/debug shortcut.
            if (Input.GetKeyDown(KeyCode.Space)) split = true;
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
            return new PlayerCommand { Direction=TouchDirection,KeepLastDirection=KeepLastDirection,
                CenteredFeed=TouchCentered,TargetRelativeFeed=TargetRelativeFeed };
        }
        public PlayerCommand Consume(Camera camera, V2 player)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if(profileExclusive) { var result=profileCommand; result.Split=profileSplit; profileSplit=split=false; return result; }
#endif
            bool keyboard;V2 direction=MovementDirection(out keyboard);
            PlayerCommand command = new PlayerCommand { Direction = direction, KeepLastDirection = KeepLastDirection,
                CenteredFeed = !keyboard && TouchCentered,
                TargetRelativeFeed = !keyboard && TargetRelativeFeed,
                Split = split, Feed = FeedHeld || !FeedClicksEnabled&&Input.GetKey(KeyCode.E) };
            command.FastHeldFeed=FastHeldFeed&&command.Feed;
            if(FeedClicksEnabled&&feedClicks.Count>0){var click=feedClicks.Dequeue();command.Feed=false;command.FeedClick=true;command.FeedClickMilliseconds=click.FeedClickMilliseconds;command.FeedClickDirection=click.FeedClickDirection;command.CenteredFeed=click.CenteredFeed;command.TargetRelativeFeed=click.TargetRelativeFeed;}
            if (Debug.isDebugBuild && traceBudget > 0)
                Trace("consume dir="+command.Direction.X.ToString("0.###")+","+command.Direction.Y.ToString("0.###")+" centered="+(command.CenteredFeed?1:0)+" feed="+(command.Feed?1:0));
            split = false; return command;
        }
        private void Trace(string message)
        {
            if (!Debug.isDebugBuild || traceBudget<=0) return;
            traceBudget--; Debug.Log("BALL_INPUT "+message);
        }
    }

    public sealed class HoldButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
    {
        public System.Action<bool> Held;
        private int pointer=int.MinValue;
        public void OnPointerDown(PointerEventData data)
        { if(pointer!=int.MinValue) return; pointer=data.pointerId; if (Held != null) Held(true); }
        public void OnPointerUp(PointerEventData data)
        { if(data.pointerId!=pointer) return; pointer=int.MinValue; if (Held != null) Held(false); }
        public void Stop() { pointer=int.MinValue; if (Held != null) Held(false); }
        private void OnDisable() { Stop(); }
    }

    public sealed class VirtualStick : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler, IInitializePotentialDragHandler, IBeginDragHandler
    {
        // qcore receives a null direction while the wheel is centered. The
        // official touch layer uses one drag threshold for this transition;
        // it does not use a second exit threshold.
        public GameInput InputSource;
        public RectTransform Knob;
        public RectTransform Ring;
        private Vector2 center;
        private Vector2 pressScreenPosition;
        private int pointer = int.MinValue;
        private int blockedPressTouchID = int.MinValue;
        private bool dragging;
        private bool tapCandidate;
        private bool targetRelativeFeed = true;
        public bool IsTouching { get { return pointer != int.MinValue; } }
        public bool IsDragging { get { return dragging; } }
        // Names retained alongside the Unity-facing properties for parity
        // with UITouchControl's runtime fields.
        public bool isTouching { get { return IsTouching; } }
        public bool isDraging { get { return IsDragging; } }
        public int touchID { get { return pointer; } }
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
                else if (touch.phase == TouchPhase.Began && blockedPressTouchID == int.MinValue && touch.position.x < Screen.width * .5f)
                    blockedPressTouchID = touch.fingerId;
            }
            if (!active.HasValue)
            {
                // Android may remove the touch before Unity sends Ended or
                // PointerUp. Treat the missing owner as a release so the
                // native last-direction state is preserved.
                if (pointer != int.MinValue) ReleasePointer();
                return;
            }
            Touch sample = active.Value;
            if (sample.phase == TouchPhase.Ended || sample.phase == TouchPhase.Canceled)
            {
                ReleasePointer();
                return;
            }
            if (sample.phase == TouchPhase.Moved || sample.phase == TouchPhase.Stationary)
                UpdateFromScreen(sample.position);
        }
        private PointerEventData stickProbe;
        private readonly System.Collections.Generic.List<RaycastResult> stickHits=new System.Collections.Generic.List<RaycastResult>(16);
        public bool CanBeginAt(Vector2 position,int fingerId)
        {
            if(position.x>=Screen.width*.5f||EventSystem.current==null) return false;
            if(stickProbe==null)stickProbe=new PointerEventData(EventSystem.current);
            stickProbe.Reset();stickProbe.position=position;stickProbe.pointerId=fingerId;
            stickHits.Clear();EventSystem.current.RaycastAll(stickProbe,stickHits);
            // Only the exposed activation surface owns a new touch. Buttons,
            // settings and other overlays must never become centered stop taps.
            return stickHits.Count>0&&stickHits[0].gameObject.GetComponentInParent<VirtualStick>()==this;
        }
        public void ReleaseForUI() { if(pointer!=int.MinValue)ReleasePointer(); }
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
            if(data.position.x>=Screen.width*.5f) return;
            if (pointer != int.MinValue)
            {
                if (pointer != data.pointerId && blockedPressTouchID == int.MinValue)
                    blockedPressTouchID = data.pointerId;
                return;
            }
            // UITouchControl blocks a second press instead of handing the
            // joystick to a new finger while the original press is active.
            if (blockedPressTouchID != int.MinValue) return;
            pointer = data.pointerId;
            dragging = false;
            tapCandidate = true;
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
            // Keep the official drag phase separate from the movement
            // threshold; a begin-drag event alone is not yet a direction.
            UpdateFromScreen(data.position, data.pressEventCamera);
        }
        private void OnDragNew(PointerEventData data)
        {
            UpdateFromScreen(data.position, data.pressEventCamera);
        }
        private void BeginPointer(int pointerId, Vector2 position, Camera eventCamera = null)
        {
            pointer = pointerId;
            dragging = false;
            tapCandidate = true;
            pressScreenPosition=position;
            RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)transform,position,eventCamera,out center);
            if(Ring!=null)
            {
                if(ControlSettings.FixedStick) center=Ring.localPosition;
                else Ring.anchorMin=Ring.anchorMax=new Vector2(.5f,.5f);
            }
            if(Ring!=null) { Ring.gameObject.SetActive(true); if(!ControlSettings.FixedStick) Ring.anchoredPosition=center; }
            if(Knob!=null)Knob.anchoredPosition=Vector2.zero;
            UpdateFromScreen(position, eventCamera);
        }
        private void UpdateFromScreen(Vector2 position, Camera eventCamera = null)
        {
            if(!dragging)
            {
                float dragThreshold=ControlSettings.JoystickDragThresholdPixels;
                if((position-pressScreenPosition).sqrMagnitude<dragThreshold*dragThreshold)return;
                dragging=true;
                if(InputSource!=null)InputSource.BeginTouch();
            }
            Vector2 local;
            RectTransform rect = (RectTransform)transform;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, position, eventCamera, out local);
            // Official UITouchControl uses Back radius 69 and MaxLength 90:
            // the knob center can travel beyond the visible ring before the
            // normalized direction reaches full strength.
            float ringWidth=Ring!=null&&Ring.rect.width>1f?Ring.rect.width:138f;
            float travel=ringWidth*(90f/138f);
            Vector2 offset=local-center;
            local=center+Vector2.ClampMagnitude(offset, travel);
            if (Knob != null) Knob.anchoredPosition = local-center;
            Vector2 direction = (local-center) / travel;
            float magnitude = direction.magnitude;
            // Keep the native tap/drag phase separate from the normalized
            // movement vector. Sensitivity changes only screen-space drag start.
            if (magnitude > .12f) tapCandidate = false;
            bool centered = false;
            // qcore exposes no analog 0.56/0.72 cutoff. Touch feeds always
            // use its nullable/target-relative path. As the target moves
            // farther from the fragment group, the native geometry naturally
            // transitions from crossing to parallel feeds.
            targetRelativeFeed = true;
            if (InputSource != null) InputSource.SetTouchDirection(new V2(direction.x, direction.y), centered, targetRelativeFeed);
        }
        public void OnPointerUp(PointerEventData data)
        {
            if (data.pointerId == blockedPressTouchID)
            {
                blockedPressTouchID = int.MinValue;
                return;
            }
            if (data.pointerId != pointer) return;
            ReleasePointer();
        }
        private void ReleasePointer()
        {
            pointer=int.MinValue;
            targetRelativeFeed = true;
            bool wasDragging=dragging; dragging=false;
            if(!wasDragging || tapCandidate) OnClick();
            // The native movement controller keeps its last steering vector
            // after the touch ends. Reset only the visual control; a later
            // touch can replace this vector from its first non-center sample.
            if (InputSource != null) InputSource.ReleaseTouch();
            if (Knob != null) Knob.anchoredPosition = Vector2.zero;
            if(Ring!=null) Ring.gameObject.SetActive(ControlSettings.FixedStick);
        }
        public void OnClick()
        {
            if (InputSource != null)
            {
                InputSource.SetTouchDirection(new V2(),true,true);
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
            pointer = int.MinValue; blockedPressTouchID = int.MinValue; dragging=false; tapCandidate=false; targetRelativeFeed = true;
            if (Knob != null) Knob.anchoredPosition = Vector2.zero;
            if(Ring!=null) Ring.gameObject.SetActive(ControlSettings.FixedStick);
            if (InputSource != null) InputSource.ResetTouch();
        }
        public void Stop() { ResetJoystick(); }
    }
}
