using UnityEngine;
using UnityEngine.EventSystems;

namespace Ball.Runtime
{
    public sealed class OfficialStandaloneInputModule : StandaloneInputModule
    {
        protected override void ProcessDrag(PointerEventData data)
        {
            VirtualStick stick = data.pointerDrag == null ? null : data.pointerDrag.GetComponent<VirtualStick>();
            if (stick == null)
            {
                HoldButton button = data.pointerDrag == null ? null : data.pointerDrag.GetComponent<HoldButton>();
                if (button != null) button.ObservePointerSample(data);
                base.ProcessDrag(data);
                return;
            }

            stick.ObservePointerSample(data);
            bool ownsPointer = stick.touchID == data.pointerId;
            bool accepted = data.dragging || (ownsPointer && stick.IsDragging);
            bool changedTarget = !accepted && ownsPointer &&
                data.pointerCurrentRaycast.gameObject != data.pointerPressRaycast.gameObject;
            if (!accepted && !changedTarget && data.useDragThreshold)
            {
                float threshold = data.pointerId < 0 ? 4f : ControlSettings.JoystickDragThresholdPixels;
                float distance = ownsPointer ? stick.DragDistanceSquared : (data.position - data.pressPosition).sqrMagnitude;
                if (distance <= threshold * threshold) return;
            }

            // A raw sample from this owner may already have accepted the drag.
            bool useDragThreshold = data.useDragThreshold;
            try
            {
                data.useDragThreshold = false;
                if (!data.dragging && (accepted || changedTarget) && !data.IsPointerMoving())
                {
                    // UGUI skips zero-delta frames, but a new raw target can
                    // start the official drag even while the finger is still.
                    if (Cursor.lockState == CursorLockMode.Locked) return;
                    ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.beginDragHandler);
                    data.dragging = true;
                    if (data.pointerPress != data.pointerDrag)
                    {
                        ExecuteEvents.Execute(data.pointerPress, data, ExecuteEvents.pointerUpHandler);
                        data.eligibleForClick = false;
                        data.pointerPress = null;
                        data.rawPointerPress = null;
                    }
                    ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.dragHandler);
                }
                else base.ProcessDrag(data);
            }
            finally { data.useDragThreshold = useDragThreshold; }
        }

        public static void Configure(EventSystem events)
        {
            BaseInputModule[] modules = events.GetComponents<BaseInputModule>();
            OfficialStandaloneInputModule configured = null;
            StandaloneInputModule previous = null;
            foreach (BaseInputModule module in modules)
            {
                if (module is OfficialStandaloneInputModule)
                    configured = (OfficialStandaloneInputModule)module;
                else if (module.GetType() == typeof(StandaloneInputModule))
                {
                    if (previous == null || (!previous.enabled && module.enabled))
                        previous = (StandaloneInputModule)module;
                }
                else return;
            }
            bool copyPrevious = configured == null || (!configured.enabled && previous != null && previous.enabled);
            if (configured == null) configured = events.gameObject.AddComponent<OfficialStandaloneInputModule>();
            if (previous == null) return;
            if (copyPrevious)
            {
                // Include inherited serialized UGUI settings such as parent-hover dispatch.
                JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(previous), configured);
                configured.inputOverride = previous.inputOverride;
                configured.enabled = previous.enabled;
            }
            foreach (BaseInputModule module in modules)
            {
                if (module.GetType() != typeof(StandaloneInputModule)) continue;
                module.enabled = false;
                if (Application.isPlaying) Object.Destroy(module);
                else Object.DestroyImmediate(module);
            }
            events.UpdateModules();
        }
    }
}
