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
        public bool KeepLastDirection;
        public System.Action Stopped;
        private bool split;
        private V2 persistedDirection;
        private int polledStickFinger = int.MinValue;
        private int traceBudget = 96;
        private readonly System.Collections.Generic.List<RaycastResult> hits=new System.Collections.Generic.List<RaycastResult>(16);
        private PointerEventData touchProbe;
        public void QueueSplit() { split = true; }
        public void Clear() { ResetTouch(); FeedHeld = false; split = false; polledStickFinger=int.MinValue; if(Stopped!=null) Stopped(); }
        public void BeginTouch()
        {
            KeepLastDirection = false;
            TouchDirection = new V2(); TouchCentered = true; TargetRelativeFeed = true;
            Trace("stick.begin centered=1");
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
            // Centering stops movement; an explicit drag keeps its analog
            // movement vector while feed intent is tracked independently.
            TouchDirection = centered ? new V2() : direction;
            TargetRelativeFeed = targetRelativeFeed;
            if (!centered) KeepLastDirection = false;
            if (!centered && direction.LengthSquared > .000001f) persistedDirection = direction;
            Trace("stick.sample centered="+(centered?1:0)+" dir="+TouchDirection.X.ToString("0.###")+","+TouchDirection.Y.ToString("0.###"));
        }
        public void ReleaseTouch()
        {
            bool centeredAtRelease = TouchCentered;
            if (centeredAtRelease)
            {
                // A tap in the left half is the native stop gesture. Do not
                // restore the previous latched direction when that gesture
                // is released, otherwise the next simulation tick resumes
                // the old heading.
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
                TouchDirection = persistedDirection;
                TouchCentered = false;
                KeepLastDirection = TouchDirection.LengthSquared > .000001f;
            }
            Trace("stick.release dir="+TouchDirection.X.ToString("0.###")+","+TouchDirection.Y.ToString("0.###"));
        }
        public void ResetTouch()
        {
            TouchDirection = new V2(); TouchCentered = false; TargetRelativeFeed = true; persistedDirection = new V2(); KeepLastDirection = false;
        }
        public void Poll()
        {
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
        public PlayerCommand Consume(Camera camera, V2 player)
        {
            V2 direction = TouchDirection;
            float x = (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow) ? 1 : 0) - (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow) ? 1 : 0);
            float y = (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow) ? 1 : 0) - (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow) ? 1 : 0);
            if (x != 0 || y != 0) direction = new V2(x,y).Normalized;
            PlayerCommand command = new PlayerCommand { Direction = direction, KeepLastDirection = KeepLastDirection,
                CenteredFeed = x == 0 && y == 0 && TouchCentered,
                TargetRelativeFeed = x == 0 && y == 0 && TargetRelativeFeed,
                Split = split, Feed = FeedHeld || Input.GetKey(KeyCode.E) };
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

    public sealed class VirtualStick : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler, IInitializePotentialDragHandler
    {
        // qcore receives a null direction while the wheel is centered. The
        // touch layer needs a small hysteresis band so phone sampling noise
        // cannot alternate between null and explicit feed directions.
        private const float CenterEnter = .10f;
        private const float CenterExit = .14f;
        public GameInput InputSource;
        public RectTransform Knob;
        public RectTransform Ring;
        private Vector2 center;
        private int pointer = int.MinValue;
        private bool centeredSample = true;
        private bool targetRelativeFeed = true;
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
                    if (touch.phase == TouchPhase.Began && touch.position.x < Screen.width * .5f)
                    {
                        pointer = touch.fingerId;
                        BeginPointer(touch.fingerId, touch.position);
                        active = touch;
                        break;
                    }
                }
                else if (touch.fingerId == pointer) { active = touch; break; }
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
        public void OnPointerDown(PointerEventData data)
        {
            if(data.position.x>=Screen.width*.5f) return;
            // The raw-touch fallback and EventSystem can observe the same
            // finger in either order. Treat that duplicate down event as
            // idempotent; it must not clear the saved steering vector.
            if (pointer != int.MinValue)
            {
                if (pointer == data.pointerId) return;
                return;
            }
            pointer = data.pointerId;
            centeredSample = true;
            targetRelativeFeed = true;
            BeginPointer(data.pointerId, data.position, data.pressEventCamera);
        }
        public void OnDrag(PointerEventData data)
        {
            if (data.pointerId != pointer) return;
            UpdateFromScreen(data.position, data.pressEventCamera);
        }
        private void BeginPointer(int pointerId, Vector2 position, Camera eventCamera = null)
        {
            pointer = pointerId;
            centeredSample = true;
            if (InputSource != null) InputSource.BeginTouch();
            RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)transform,position,eventCamera,out center);
            if(Ring!=null)
            {
                if(ControlSettings.FixedStick) center=Ring.localPosition;
                else Ring.anchorMin=Ring.anchorMax=new Vector2(.5f,.5f);
            }
            if(Ring!=null) { Ring.gameObject.SetActive(true); if(!ControlSettings.FixedStick) Ring.anchoredPosition=center; }
            UpdateFromScreen(position, eventCamera);
        }
        private void UpdateFromScreen(Vector2 position, Camera eventCamera = null)
        {
            Vector2 local;
            RectTransform rect = (RectTransform)transform;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, position, eventCamera, out local);
            float travel=(Ring!=null?Ring.rect.width:200)*.5625f;
            local = Vector2.ClampMagnitude(local-center, travel);
            if (Knob != null) Knob.anchoredPosition = local;
            Vector2 direction = local / travel;
            // Enter the omitted-direction band at a tighter radius and leave
            // it at a wider radius. This keeps a centered feed centered while
            // the finger jitters, yet still lets an intentional drag steer.
            float magnitude = direction.magnitude;
            bool centered = centeredSample ? magnitude < CenterExit : magnitude < CenterEnter;
            centeredSample = centered;
            if(centered) direction=Vector2.zero;
            // qcore exposes no analog 0.56/0.72 cutoff. Touch feeds always
            // use its nullable/target-relative path. As the target moves
            // farther from the fragment group, the native geometry naturally
            // transitions from crossing to parallel feeds.
            targetRelativeFeed = true;
            if (InputSource != null) InputSource.SetTouchDirection(new V2(direction.x, direction.y), centered, targetRelativeFeed);
        }
        public void OnPointerUp(PointerEventData data)
        {
            if (data.pointerId != pointer) return;
            ReleasePointer();
        }
        private void ReleasePointer()
        {
            pointer=int.MinValue;
            centeredSample = true; targetRelativeFeed = true;
            // The native movement controller keeps its last steering vector
            // after the touch ends. Reset only the visual control; a later
            // touch can replace this vector from its first non-center sample.
            if (InputSource != null) InputSource.ReleaseTouch();
            if (Knob != null) Knob.anchoredPosition = Vector2.zero;
            if(Ring!=null) Ring.gameObject.SetActive(ControlSettings.FixedStick);
        }
        public void OnInitializePotentialDrag(PointerEventData data) { data.useDragThreshold=false; }
        private void OnDisable() { Reset(); }
        private void Reset() { pointer = int.MinValue; centeredSample = true; targetRelativeFeed = true; if (Knob != null) Knob.anchoredPosition = Vector2.zero; if(Ring!=null) Ring.gameObject.SetActive(ControlSettings.FixedStick); if (InputSource != null) InputSource.ResetTouch(); }
        public void Stop() { Reset(); }
    }
}
