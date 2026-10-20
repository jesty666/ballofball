#if UNITY_EDITOR
using UnityEngine;
using UnityEngine.EventSystems;

namespace Ball.Runtime
{
    public sealed class OfficialJoystickThresholdInput : BaseInput
    {
        private Touch sample;
        private bool hasTouch, hasMouse, mouseDown, mouseUp;
        private Vector2 mouse;

        public void SetTouch(int id, TouchPhase phase, Vector2 position)
        {
            hasTouch = true;
            hasMouse = false;
            sample = new Touch { fingerId = id, phase = phase, position = position, type = TouchType.Direct };
        }

        public void SetMouse(Vector2 position, bool down, bool up)
        {
            hasTouch = false;
            hasMouse = true;
            mouse = position;
            mouseDown = down;
            mouseUp = up;
        }

        public override bool touchSupported { get { return hasTouch; } }
        public override int touchCount { get { return hasTouch ? 1 : 0; } }
        public override Touch GetTouch(int index) { return sample; }
        public override bool mousePresent { get { return hasMouse; } }
        public override Vector2 mousePosition { get { return mouse; } }
        public override Vector2 mouseScrollDelta { get { return Vector2.zero; } }
        public override bool GetMouseButtonDown(int button) { return button == 0 && mouseDown; }
        public override bool GetMouseButtonUp(int button) { return button == 0 && mouseUp; }
        public override bool GetMouseButton(int button) { return button == 0 && hasMouse && !mouseUp; }
        public override float GetAxisRaw(string axisName) { return 0f; }
        public override bool GetButtonDown(string buttonName) { return false; }
    }
}
#endif
