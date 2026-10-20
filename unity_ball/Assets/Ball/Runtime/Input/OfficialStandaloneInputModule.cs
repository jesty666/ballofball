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
                base.ProcessDrag(data);
                return;
            }

            bool accepted = data.dragging || (stick.touchID == data.pointerId && stick.IsDragging);
            if (!accepted && data.useDragThreshold)
            {
                float threshold = data.pointerId < 0 ? 4f : ControlSettings.JoystickDragThresholdPixels;
                if ((data.position - data.pressPosition).sqrMagnitude <= threshold * threshold) return;
            }

            // Keep UGUI's drag/click dispatch, replacing only its integer >= start gate.
            // A raw sample from this owner may already have accepted the drag.
            bool useDragThreshold = data.useDragThreshold;
            try
            {
                data.useDragThreshold = false;
                base.ProcessDrag(data);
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
