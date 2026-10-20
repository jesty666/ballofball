using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Ball.Domain;
using Ball.Runtime;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Ball.Editor
{
    public static class OfficialStickGeometryVerification
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly string[] PreferenceKeys = {
            "controls.percentageSettingsVersion", "controls.joystickSensitivity",
            "controls.joystickResponseSpeed", "controls.fixed"
        };

        [Serializable]
        private sealed class Report
        {
            public bool passed;
            public int checks;
            public string error = "", unityVersion = "";
            public string scope = "Actual ScreenUI/VirtualStick accepted drag returns to its exact base center before pointer-up, raw terminal phase, or UI release. Overlay null-camera component callbacks with a WorldSpace render/raycast fixture. Native/raw and fixed/floating variants; direct noncenter raw-zero fallback remains a separate compatibility contract.";
        }

        private static Report report;

        private static void Check(bool condition, string reason)
        {
            report.checks++;
            if (!condition) throw new InvalidOperationException(reason);
        }

        private static bool Zero(V2 value) { return value.X == 0f && value.Y == 0f; }

        [MenuItem("Ball/Verify Official Stick Geometry")]
        public static void Run()
        {
            report = new Report { unityVersion = Application.unityVersion };
            var saved = new Dictionary<string, int?>();
            foreach (string key in PreferenceKeys)
                saved[key] = PlayerPrefs.HasKey(key) ? PlayerPrefs.GetInt(key) : (int?)null;
            EventSystem oldEvents = EventSystem.current;
            int oldThreshold = oldEvents == null ? 0 : oldEvents.pixelDragThreshold;
            ScreenUI ui = null;
            Camera camera = null;
            try
            {
                foreach (string key in PreferenceKeys) PlayerPrefs.DeleteKey(key);
                ResetSettingsCache();
                ControlSettings.JoystickSensitivity = 0;
                VerifyUnspecifiedZeroCompatibility(false);
                VerifyUnspecifiedZeroCompatibility(true);
                var input = new GameInput();
                ui = new ScreenUI();
                ui.Gameplay(input, () => { });
                camera = OfficialInputVerification.PrepareCanvas(ui);
                VirtualStick stick = Field<VirtualStick>(ui, "stickHandler");
                foreach (bool native in new[] { false, true })
                foreach (bool fixedStick in new[] { false, true })
                foreach (string release in new[] { "pointer_up", "raw_ended", "raw_canceled", "ui_release" })
                    VerifyAcceptedCenter(stick, input, native, fixedStick, release);
                report.passed = true;
                Debug.Log("OFFICIAL_STICK_GEOMETRY PASS checks=" + report.checks + " accepted_center_release raw_zero_compatibility native_raw fixed_floating");
            }
            catch (Exception error)
            {
                report.error = error.ToString();
                Debug.LogError("OFFICIAL_STICK_GEOMETRY FAIL " + error);
                throw;
            }
            finally
            {
                OfficialInputVerification.DestroyUI(ui);
                if (camera != null) UnityEngine.Object.DestroyImmediate(camera.gameObject);
                if (oldEvents == null && EventSystem.current != null)
                {
                    EventSystem events = EventSystem.current;
                    typeof(EventSystem).GetMethod("OnDisable", Private).Invoke(events, null);
                    UnityEngine.Object.DestroyImmediate(events.gameObject);
                }
                else if (oldEvents != null) oldEvents.pixelDragThreshold = oldThreshold;
                foreach (var pair in saved)
                {
                    if (pair.Value.HasValue) PlayerPrefs.SetInt(pair.Key, pair.Value.Value);
                    else PlayerPrefs.DeleteKey(pair.Key);
                }
                PlayerPrefs.Save();
                ResetSettingsCache();
                string path = Argument("-officialStickGeometryReport");
                if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, JsonUtility.ToJson(report, true));
            }
        }

        private static void VerifyUnspecifiedZeroCompatibility(bool native)
        {
            var input = new GameInput { NativeSteeringEnabled = native };
            input.SetTouchDirection(new V2(.5f, 0f), false);
            input.SetTouchDirection(new V2(), false);
            input.ReleaseTouch();
            Check(input.TouchDirection.X == .5f && input.KeepLastDirection,
                "An unspecified noncenter zero changed the existing fallback contract native=" + native);
        }

        private static void VerifyAcceptedCenter(VirtualStick stick, GameInput input,
            bool native, bool fixedStick, string release)
        {
            string label = "native=" + native + " fixed=" + fixedStick + " release=" + release;
            input.Clear();
            input.NativeSteeringEnabled = native;
            ControlSettings.FixedStick = fixedStick;
            stick.ResetJoystick();
            // Integral fixture coordinates make the screen/local round-trip exact.
            stick.Ring.anchorMin = stick.Ring.anchorMax = new Vector2(.5f, .5f);
            stick.Ring.anchoredPosition = new Vector2(-80f, 0f);
            Canvas.ForceUpdateCanvases();
            Vector2 start = fixedStick
                ? (Vector2)RectTransformUtility.WorldToScreenPoint(null, stick.Ring.position)
                : new Vector2(Screen.width * .25f, Screen.height * .5f);
            const int pointerId = 931;
            var data = new PointerEventData(EventSystem.current) { pointerId = pointerId, position = start };
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(data, hits);
            Check(hits.Count > 0 && stick.CanBeginAt(start, pointerId), "Fixture lost its actual activation surface " + label);
            // ScreenUI is Overlay. The fixture's WorldSpace camera renders and
            // raycasts, but must not become the component callbacks' press camera.
            if (fixedStick)
            {
                Check(data.pressEventCamera == null, "Overlay component fixture acquired a press camera " + label);
                Vector2 eventCenter;
                RectTransform activation = (RectTransform)stick.transform;
                bool eventMapped = RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    activation, start, data.pressEventCamera, out eventCenter);
                Vector2 expectedCenter = stick.Ring.localPosition;
                string geometry = label + " screen=" + Coordinates(start)
                    + " expected=" + Coordinates(expectedCenter) + " event=" + Coordinates(eventCenter);
                Check(eventMapped && eventCenter.x == expectedCenter.x && eventCenter.y == expectedCenter.y,
                    "Fixed fixture event-camera sample is not the exact center " + geometry);
                Debug.Log("OFFICIAL_STICK_CENTER_PROJECTION PASS " + geometry);
            }
            stick.OnPointerDown(data);
            Check(stick.IsTouching && !stick.IsDragging, "Press did not acquire an idle wheel " + label);
            data.position = start + Vector2.right * 80f;
            stick.OnDrag(data);
            Check(stick.IsDragging && input.TouchDirection.X > 0f,
                "The preceding accepted nonzero drag was not sampled " + label);
            data.position = start;
            stick.OnDrag(data);
            Check(stick.IsDragging && Zero(input.TouchDirection), "Accepted exact center did not produce zero " + label
                + " actual=" + Coordinates(new Vector2(input.TouchDirection.X, input.TouchDirection.Y)));
            PlayerCommand centered = input.CurrentCommand();
            Check(Zero(centered.Direction) && !centered.KeepLastDirection,
                "The sampled center was not a STOP before release " + label);
            if (release == "pointer_up")
            {
                stick.OnPointerUp(data);
                stick.OnPointerClick(data);
            }
            else if (release == "ui_release") stick.ReleaseForUI();
            else
            {
                TouchPhase phase = release == "raw_ended" ? TouchPhase.Ended : TouchPhase.Canceled;
                typeof(VirtualStick).GetMethod("ProcessTouchSample", Private).Invoke(stick, new object[] { phase, start });
            }
            Check(!stick.IsTouching && !stick.IsDragging, "Terminal input retained the pointer " + label);
            PlayerCommand after = input.CurrentCommand();
            Check(Zero(input.TouchDirection) && Zero(after.Direction) && !after.KeepLastDirection,
                "Accepted center release restored the earlier nonzero steering " + label + " actual=" + after.Direction.X + "," + after.Direction.Y);
            Check(!input.ConsumeImmediateStopRequest(), "A completed drag generated a click-only force-send " + label);
        }

        private static T Field<T>(object target, string name)
        { return (T)target.GetType().GetField(name, Private).GetValue(target); }

        private static string Coordinates(Vector2 value)
        { return "(" + value.x.ToString("R", CultureInfo.InvariantCulture) + "," + value.y.ToString("R", CultureInfo.InvariantCulture) + ")"; }

        private static void ResetSettingsCache()
        { typeof(ControlSettings).GetField("percentageSettingsMigrated", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, false); }

        private static string Argument(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == key) return args[i + 1];
            return null;
        }
    }
}
