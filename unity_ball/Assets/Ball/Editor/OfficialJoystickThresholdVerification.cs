using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Ball.Domain;
using Ball.Runtime;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ball.Editor
{
    public static class OfficialJoystickThresholdVerification
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly string[] PreferenceKeys = {
            "controls.percentageSettingsVersion", "controls.joystickSensitivity",
            "controls.joystickResponseSpeed", "controls.fixed"
        };

        [Serializable]
        private sealed class CaseResult
        {
            public string name, moduleType, error = "";
            public bool passed;
            public int checks;
        }

        [Serializable]
        private sealed class Report
        {
            public bool passed;
            public int checks, failures;
            public string error = "", unityVersion;
            public string scope = "Actual ScreenUI and StandaloneInputModule.Process with BaseInput.inputOverride touch/mouse samples and production raycasts. Independent strict drag and click distances, raw-object release identity, changed-target admission and return, accepted-center continuity, release-only positions, existing-module initialization and other-UI base behavior. Raw-first Began invokes the same private BeginPointer entry used by Update before actual module dispatch; raw movement/release invokes ProcessTouchSample. Canceled releases retain the project's no-click compatibility. No device or network timing measurement.";
            public string officialEvidence = "GameSettingSystemPanel.SetTouchThresholdShow stores Lerp(40,0,percent*.01) directly into Single touchDragThreshold; ProcessTouch reads touch +0x44 or mouse +0x3c then squares it; ProcessPress 0x2491d10 fcmp / 0x2491d18 b.le implements strict >. Its separate target-change branch compares MouseOrTouch.last +0x38 / current +0x40 and starts at 0x2491bdc. runtime-ui-fields samples mouseDragThreshold=4.";
            public string installedUgui = "Library/PackageCache/com.unity.ugui@1.0.0/Runtime/EventSystem/InputModules/PointerInputModule.cs:337 uses >= integer pixelDragThreshold; :352 declares protected virtual ProcessDrag. StandaloneInputModule.cs:310 calls it for active touches and :556 for mouse.";
            public List<CaseResult> cases = new List<CaseResult>();
        }

        private static Report report;
        private static CaseResult current;

        private static void Check(bool condition, string reason)
        {
            report.checks++;
            current.checks++;
            if (!condition) throw new InvalidOperationException(reason);
        }

        private static bool Zero(V2 value) { return value.X == 0f && value.Y == 0f; }

        [MenuItem("Ball/Verify Official Joystick Threshold")]
        public static void Run()
        {
            report = new Report { unityVersion = Application.unityVersion };
            var saved = new Dictionary<string, int?>();
            foreach (string key in PreferenceKeys)
                saved[key] = PlayerPrefs.HasKey(key) ? PlayerPrefs.GetInt(key) : (int?)null;
            var registered = new List<EventSystem>((List<EventSystem>)typeof(EventSystem)
                .GetField("m_EventSystems", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null));
            CursorLockMode oldCursor = Cursor.lockState;
            try
            {
                foreach (EventSystem events in registered) Invoke(events, "OnDisable");
                Cursor.lockState = CursorLockMode.None;
                foreach (string key in PreferenceKeys) PlayerPrefs.DeleteKey(key);
                ResetSettingsCache();

                Verify("default_touch_exact_40_then_beyond", false, f => VerifyTouchBoundary(f, 0, 40f, 40.01f, false));
                Verify("fractional_39_6_accepts_39_8", false, f => VerifyTouchBoundary(f, 1, 39.5f, 39.8f, true));
                Verify("fractional_39_2_rejects_39_1", false, f => VerifyTouchBoundary(f, 2, 39.1f, 39.3f, true));
                Verify("zero_threshold_began_stays_idle_then_moves", false, f => VerifyTouchBoundary(f, 100, 0f, .01f, true));
                foreach (int sensitivity in new[] { 0, 100 })
                {
                    int percent = sensitivity;
                    Verify("mouse_strict_4_sensitivity_" + percent, false, f => VerifyMouseBoundary(f, percent));
                }
                foreach (bool native in new[] { false, true })
                foreach (bool rawFirst in new[] { false, true })
                {
                    bool useNative = native, useRawFirst = rawFirst;
                    Verify("accepted_center_native_" + native + "_raw_first_" + rawFirst, false,
                        f => VerifyAcceptedCenter(f, useNative, useRawFirst));
                }
                foreach (string release in new[] { "normal", "canceled", "outside" })
                foreach (bool rawFirst in new[] { false, true })
                {
                    string kind = release;
                    bool useRawFirst = rawFirst;
                    Verify("touch_release_" + kind + "_raw_first_" + rawFirst, false,
                        f => VerifyTouchRelease(f, kind, useRawFirst));
                }
                Verify("mouse_normal_click_stop", false, f => VerifyMouseRelease(f, false));
                Verify("mouse_outside_release_latches", false, f => VerifyMouseRelease(f, true));
                Verify("other_ui_touch_keeps_base_integer_equal_gate", false, f => VerifyOtherUI(f, false));
                Verify("other_ui_mouse_keeps_base_integer_equal_gate", false, f => VerifyOtherUI(f, true));
                Verify("existing_plain_module_float_boundary", true, f => VerifyTouchBoundary(f, 1, 39.5f, 39.8f, true));
                Verify("existing_plain_module_configuration_and_idempotence", true, VerifyExistingModule);
                foreach (bool rawFirst in new[] { false, true })
                {
                    bool useRawFirst = rawFirst;
                    Verify("changed_target_small_motion_raw_first_" + rawFirst, false,
                        f => VerifyChangedTarget(f, false, false, useRawFirst));
                    Verify("changed_target_stationary_occluder_raw_first_" + rawFirst, false,
                        f => VerifyChangedTarget(f, true, false, useRawFirst));
                    Verify("changed_child_same_handler_raw_first_" + rawFirst, false,
                        f => VerifyChangedTarget(f, false, true, useRawFirst));
                    Verify("changed_target_return_original_raw_first_" + rawFirst, false,
                        f => VerifyChangedTarget(f, false, true, useRawFirst, false, true));
                    Verify("initial_began_raw_first_" + rawFirst, false,
                        f => VerifyInitialTouchOrder(f, useRawFirst));
                    Verify("different_raw_same_handler_release_raw_first_" + rawFirst, false,
                        f => VerifyDifferentRawRelease(f, false, useRawFirst));
                    foreach (float distance in new[] { 39.99f, 40f, 40.01f })
                    {
                        float pixels = distance;
                        bool click = distance != 40.01f;
                        Verify("touch_click_distance_" + distance + "_raw_first_" + rawFirst, false,
                            f => VerifyClickDistance(f, false, pixels, click, useRawFirst));
                    }
                    Verify("touch_click_over_then_center_raw_first_" + rawFirst, false,
                        f => VerifyClickDistanceRoundTrip(f, false, useRawFirst));
                    Verify("touch_release_only_far_raw_first_" + rawFirst, false,
                        f => VerifyReleaseOnlyPosition(f, false, false, useRawFirst));
                    Verify("touch_release_only_center_raw_first_" + rawFirst, false,
                        f => VerifyReleaseOnlyPosition(f, false, true, useRawFirst));
                    Verify("touch_accumulated_single_click_distance_raw_first_" + rawFirst, false,
                        f => VerifyAccumulatedSingleDistance(f, useRawFirst));
                    Verify("touch_small_drag_release_event_order_raw_first_" + rawFirst, false,
                        f => VerifySmallDragReleaseOrder(f, useRawFirst));
                    Verify("touch_small_drag_long_press_raw_first_" + rawFirst, false,
                        f => VerifySmallDragLongPress(f, useRawFirst));
                }
                Verify("touch_zero_delta_target_return_long_press", false,
                    f => VerifyChangedTarget(f, true, true, false, false, true, true));
                foreach (float distance in new[] { 9.99f, 10f, 10.01f })
                {
                    float pixels = distance;
                    bool click = distance != 10.01f;
                    Verify("mouse_click_distance_" + distance, false,
                        f => VerifyClickDistance(f, true, pixels, click, false));
                }
                Verify("mouse_click_over_then_center", false, f => VerifyClickDistanceRoundTrip(f, true, false));
                Verify("mouse_release_only_far", false, f => VerifyReleaseOnlyPosition(f, true, false, false));
                Verify("mouse_release_only_center", false, f => VerifyReleaseOnlyPosition(f, true, true, false));
                Verify("mouse_changed_target_small_motion", false, f => VerifyChangedTarget(f, false, false, false, true));
                Verify("mouse_changed_target_stationary_occluder", false, f => VerifyChangedTarget(f, true, false, false, true));
                Verify("mouse_changed_child_same_handler", false, f => VerifyChangedTarget(f, false, true, false, true));
                Verify("mouse_changed_target_return_original", false, f => VerifyChangedTarget(f, false, true, false, true, true));
                Verify("mouse_different_raw_same_handler_release", false, f => VerifyDifferentRawRelease(f, true, false));
                Verify("hold_touch_same_handler_child_stationary_long_press", false, f => VerifyHoldChangedChild(f, false));
                Verify("hold_mouse_same_handler_child_stationary_long_press", false, f => VerifyHoldChangedChild(f, true));
                Verify("hold_touch_different_raw_same_handler_release", false, f => VerifyHoldDifferentRawRelease(f, false));
                Verify("hold_mouse_different_raw_same_handler_release", false, f => VerifyHoldDifferentRawRelease(f, true));
                VerifyForeignModule();
                VerifyMixedModules(true);
                VerifyMixedModules(false);
                report.passed = report.failures == 0;
            }
            catch (Exception error)
            {
                report.failures++;
                report.error = error.ToString();
            }
            finally
            {
                foreach (EventSystem events in registered)
                    if (events != null) Invoke(events, "OnEnable");
                if (registered.Count > 0 && registered[0] != null) EventSystem.current = registered[0];
                Cursor.lockState = oldCursor;
                foreach (var pair in saved)
                {
                    if (pair.Value.HasValue) PlayerPrefs.SetInt(pair.Key, pair.Value.Value);
                    else PlayerPrefs.DeleteKey(pair.Key);
                }
                PlayerPrefs.Save();
                ResetSettingsCache();
                string path = Argument("-officialJoystickThresholdReport");
                if (string.IsNullOrEmpty(path))
                    path = Path.Combine(Application.persistentDataPath, "OfficialJoystickThresholdVerification/report.json");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                File.WriteAllText(path, JsonUtility.ToJson(report, true));
            }
            if (!report.passed)
            {
                Debug.LogError("OFFICIAL_JOYSTICK_THRESHOLD FAIL failures=" + report.failures + " " + report.error);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                throw new InvalidOperationException(report.error);
            }
            Debug.Log("OFFICIAL_JOYSTICK_THRESHOLD PASS cases=" + report.cases.Count + " checks=" + report.checks);
        }

        private static void Verify(string name, bool existingPlain, Action<Fixture> action)
        {
            current = new CaseResult { name = name };
            report.cases.Add(current);
            try
            {
                using (var fixture = new Fixture(existingPlain))
                {
                    current.moduleType = fixture.Module.GetType().FullName;
                    action(fixture);
                }
                current.passed = true;
            }
            catch (Exception error) { RecordFailure(error); }
        }

        private static void RecordFailure(Exception error)
        {
            current.error = error.ToString();
            report.failures++;
            if (report.error.Length == 0) report.error = current.name + ": " + error;
            Debug.LogWarning("OFFICIAL_JOYSTICK_THRESHOLD CASE FAIL " + current.name + " " + error.Message);
        }

        private static void VerifyTouchBoundary(Fixture f, int sensitivity, float belowOrEqual, float beyond, bool expectClick)
        {
            ControlSettings.JoystickSensitivity = sensitivity;
            f.Press(false);
            Check(!f.Stick.IsDragging && !f.Pointer.dragging, "A touch began without movement started dragging");
            f.Touch(TouchPhase.Moved, f.Start + Vector2.right * belowOrEqual);
            f.SameRawTarget();
            Check(!f.Pointer.dragging && !f.Stick.IsDragging && f.Input.TouchDirection.Y == 1f,
                "Same-target touch began too early: percent=" + sensitivity + " distance=" + belowOrEqual +
                " floatThreshold=" + ControlSettings.JoystickDragThresholdPixels);
            Check(f.Pointer.useDragThreshold, "The module did not restore useDragThreshold below the boundary");
            f.Touch(TouchPhase.Moved, f.Start + Vector2.right * beyond);
            f.SameRawTarget();
            Check(f.Pointer.dragging && f.Stick.IsDragging && f.Input.TouchDirection.X > 0f,
                "Same-target touch beyond the float threshold did not start dragging: percent=" + sensitivity +
                " distance=" + beyond + " floatThreshold=" + ControlSettings.JoystickDragThresholdPixels);
            Check(f.Pointer.useDragThreshold, "The module did not restore useDragThreshold after accepting a drag");
            V2 acceptedDirection = f.Input.TouchDirection;
            f.Touch(TouchPhase.Ended, f.Start + Vector2.right * beyond);
            VerifyReleasedDirection(f, acceptedDirection, expectClick);
        }

        private static void VerifyMouseBoundary(Fixture f, int sensitivity)
        {
            ControlSettings.JoystickSensitivity = sensitivity;
            f.Press(true);
            f.Mouse(f.Start + Vector2.right * 4f, false, false);
            f.SameRawTarget();
            Check(!f.Pointer.dragging && !f.Stick.IsDragging && f.Input.TouchDirection.Y == 1f,
                "Mouse dragging started at the exact 4px threshold percent=" + sensitivity);
            f.Mouse(f.Start + Vector2.right * 4.01f, false, false);
            f.SameRawTarget();
            Check(f.Pointer.dragging && f.Stick.IsDragging && f.Input.TouchDirection.X > 0f,
                "Mouse movement beyond 4px used the touch threshold percent=" + sensitivity);
            Check(f.Pointer.useDragThreshold, "Mouse acceptance leaked useDragThreshold=false");
            V2 accepted = f.Input.TouchDirection;
            f.Mouse(f.Start + Vector2.right * 4.01f, false, true);
            VerifyReleasedDirection(f, accepted, true);
        }

        private static void VerifyReleasedDirection(Fixture f, V2 accepted, bool expectClick)
        {
            Check(!f.Stick.IsTouching && !f.Stick.IsDragging, "Release retained the wheel owner or drag state");
            if (expectClick)
                Check(Zero(f.Input.TouchDirection) && f.Input.TouchCentered && !f.Input.KeepLastDirection &&
                    f.Input.ConsumeImmediateStopRequest(), "An eligible small drag did not finish with the click stop");
            else
            {
                bool keep = f.Input.NativeSteeringEnabled ? !Zero(accepted) : accepted.LengthSquared > .000001f;
                Check((f.Input.TouchDirection - accepted).LengthSquared < .00000001f &&
                    f.Input.KeepLastDirection == keep && !f.Input.ConsumeImmediateStopRequest(),
                    "An ineligible release changed the last sampled direction or generated a click stop");
            }
            Check(!f.Input.ConsumeImmediateStopRequest(), "Release generated a duplicate immediate stop");
        }

        private static void VerifyInitialTouchOrder(Fixture f, bool rawFirst)
        {
            ControlSettings.JoystickSensitivity = 0;
            f.Press(false, rawFirst);
            f.SameRawTarget();
            Check(!f.Pointer.dragging && !f.Stick.IsDragging && f.Input.TouchDirection.Y == 1f,
                "Initial Began was mistaken for a changed-target movement rawFirst=" + rawFirst);
            f.Move(false, f.Start + Vector2.right * 2f, rawFirst);
            f.SameRawTarget();
            Check(!f.Pointer.dragging && !f.Stick.IsDragging && f.Input.TouchDirection.Y == 1f,
                "Duplicate raw/module Began altered the following same-target strict gate");
            f.Release(false, f.Start + Vector2.right * 2f, rawFirst);
            VerifyReleasedDirection(f, new V2(0f, 1f), true);
        }

        private static void VerifyClickDistance(Fixture f, bool mouse, float distance, bool expectClick, bool rawFirst)
        {
            ControlSettings.JoystickSensitivity = 100;
            f.Press(mouse);
            Vector2 position = f.Start + Vector2.right * distance;
            f.Move(mouse, position, rawFirst);
            f.SameRawTarget();
            Check(f.Pointer.dragging && f.Stick.IsDragging && f.Input.TouchDirection.X > 0f,
                "Click-distance fixture did not first accept its independent small drag");
            V2 accepted = f.Input.TouchDirection;
            f.Release(mouse, position, rawFirst);
            VerifyReleasedDirection(f, accepted, expectClick);
        }

        private static void VerifyClickDistanceRoundTrip(Fixture f, bool mouse, bool rawFirst)
        {
            ControlSettings.JoystickSensitivity = 100;
            f.Press(mouse);
            f.Move(mouse, f.Start + Vector2.right * (mouse ? 10.01f : 40.01f), rawFirst);
            f.SameRawTarget();
            Check(f.Pointer.dragging && f.Stick.IsDragging && f.Input.TouchDirection.X > 0f,
                "Click-distance round trip did not first cross the independent click gate");
            f.Move(mouse, f.Start, rawFirst);
            f.SameRawTarget();
            Check(Zero(f.Input.TouchDirection), "A real return-to-center movement did not replace the previous direction");
            f.Release(mouse, f.Start, rawFirst);
            VerifyReleasedDirection(f, new V2(), false);
        }

        private static void VerifyReleaseOnlyPosition(Fixture f, bool mouse, bool returnToCenter, bool rawFirst)
        {
            ControlSettings.JoystickSensitivity = 100;
            f.Press(mouse);
            Vector2 sampled = f.Start + Vector2.right * (returnToCenter ? 80f : mouse ? 5f : 1f);
            f.Move(mouse, sampled, rawFirst);
            f.SameRawTarget();
            Check(f.Pointer.dragging && f.Stick.IsDragging && f.Input.TouchDirection.X > 0f,
                "Release-only fixture did not first sample its accepted direction");
            V2 accepted = f.Input.TouchDirection;
            Vector2 terminal = returnToCenter ? f.Start : f.Start + Vector2.right * 80f;
            Check(f.RaycastTarget(terminal) == f.Pointer.pointerPressRaycast.gameObject,
                "Release-only fixture changed raw targets instead of isolating the terminal position");
            f.Release(mouse, terminal, rawFirst);
            VerifyReleasedDirection(f, accepted, !returnToCenter);
        }

        private static void VerifyAccumulatedSingleDistance(Fixture f, bool rawFirst)
        {
            ControlSettings.JoystickSensitivity = 100;
            f.Start = new Vector2(80f, f.Start.y);
            Vector2 middle = new Vector2(40.000004f, f.Start.y);
            Vector2 end = new Vector2(120f, f.Start.y);
            Vector2 firstDelta = middle - f.Start;
            Vector2 secondDelta = end - middle;
            Vector2 accumulated = firstDelta + secondDelta;
            // Single accumulation differs from subtracting the absolute endpoints.
            Check(firstDelta.x == -39.999996f && secondDelta.x == 80f &&
                accumulated.x == 40.000004f && accumulated.sqrMagnitude > 1600f &&
                (end - f.Start).sqrMagnitude == 1600f,
                "The accumulated-Single fixture no longer distinguishes the two distance calculations");
            Check(f.Stick.CanBeginAt(f.Start, f.PointerId), "The absolute-x80 fixture missed the real wheel admission surface");
            f.Press(false, rawFirst);
            f.Move(false, middle, rawFirst);
            f.SameRawTarget();
            Check(f.Pointer.delta == firstDelta && f.Pointer.dragging && f.Stick.IsDragging && f.Input.TouchDirection.X < 0f,
                "The first Single sample did not travel through the real input module as specified");
            f.Move(false, end, rawFirst);
            f.SameRawTarget();
            Check(f.Pointer.delta == secondDelta && f.Input.TouchDirection.X > 0f,
                "The second Single sample did not preserve its rounded per-frame delta");
            V2 accepted = f.Input.TouchDirection;
            f.Release(false, end, rawFirst);
            VerifyReleasedDirection(f, accepted, false);
        }

        private static void VerifySmallDragReleaseOrder(Fixture f, bool rawFirst)
        {
            ControlSettings.JoystickSensitivity = 100;
            f.Press(false);
            Vector2 position = f.Start + Vector2.right;
            f.Move(false, position, rawFirst);
            f.SameRawTarget();
            V2 accepted = f.Input.TouchDirection;
            Check(f.Pointer.dragging && f.Stick.IsDragging && accepted.X > 0f,
                "Release-order fixture did not first accept its small direction");
            Check(Debug.isDebugBuild && Field<int>(f.Input, "traceBudget") >= 8,
                "Release-order observation requires an active debug build and enough existing input trace budget");
            string oldRelease = "BALL_INPUT stick.release dir=" + accepted.X.ToString("0.###") + "," + accepted.Y.ToString("0.###");
            const string zeroRelease = "BALL_INPUT stick.release dir=0,0";
            Check(oldRelease != zeroRelease, "Release-order fixture's nonzero direction rounded to a zero trace");
            var messages = new List<string>();
            Application.LogCallback collect = (condition, stackTrace, type) =>
            {
                if (condition.StartsWith("BALL_INPUT stick.", StringComparison.Ordinal)) messages.Add(condition);
            };
            Application.logMessageReceived += collect;
            try { f.Release(false, position, rawFirst); }
            finally { Application.logMessageReceived -= collect; }
            string actual = string.Join(" | ", messages.ToArray());
            Check(messages.Count == 3, "Release must produce exactly old-direction release, centered click sample, zero release: " + actual);
            Check(messages[0] == oldRelease && messages[1] == "BALL_INPUT stick.sample centered=1 dir=0,0" &&
                messages[2] == zeroRelease, "Release dispatched the click before releasing its previous direction: " + actual);
            VerifyReleasedDirection(f, accepted, true);
        }

        private static void VerifySmallDragLongPress(Fixture f, bool rawFirst)
        {
            ControlSettings.JoystickSensitivity = 100;
            f.Press(false);
            Vector2 position = f.Start + Vector2.right;
            f.Move(false, position, rawFirst);
            f.SameRawTarget();
            Check(f.Pointer.dragging && f.Stick.IsDragging && f.Input.TouchDirection.X > 0f,
                "Small-drag long-press fixture did not accept its independent drag");
            V2 accepted = f.Input.TouchDirection;
            SetStickLongPressTime(f.Stick, position);
            f.Release(false, position, rawFirst);
            VerifyReleasedDirection(f, accepted, true);
        }

        private static void SetStickLongPressTime(VirtualStick stick, Vector2 position)
        {
            typeof(VirtualStick).GetField("pressTime", Private).SetValue(stick, 1f);
            typeof(VirtualStick).GetMethod("UpdateClickNotification", Private).Invoke(stick, new object[] { 2.001f, position });
        }

        private static void VerifyAcceptedCenter(Fixture f, bool native, bool rawFirst)
        {
            ControlSettings.JoystickSensitivity = 0;
            f.Input.NativeSteeringEnabled = native;
            f.Press(false);
            Vector2 accepted = f.Start + Vector2.right * 80f;
            if (rawFirst)
            {
                Raw(f.Stick, TouchPhase.Moved, accepted);
                Check(f.Stick.IsDragging && !f.Pointer.dragging && f.Input.TouchDirection.X > 0f,
                    "The raw-first fixture failed to accept before UGUI");
            }
            else f.Touch(TouchPhase.Moved, accepted);
            f.SameRawTarget();
            f.Touch(TouchPhase.Moved, f.Start + Vector2.right);
            f.SameRawTarget();
            Check(f.Pointer.dragging && f.Stick.IsDragging && f.Input.TouchDirection.X > 0f,
                "An accepted drag was gated again when it returned below its starting threshold");
            Check(f.Input.TouchDirection.LengthSquared < .01f,
                "Accepted low-amplitude movement did not replace the preceding large vector");
            f.Touch(TouchPhase.Moved, f.Start);
            f.SameRawTarget();
            Check(f.Pointer.dragging && f.Stick.IsDragging && Zero(f.Input.TouchDirection),
                "An accepted UGUI drag did not update its exact center");
            f.Touch(TouchPhase.Ended, f.Start);
            PlayerCommand command = f.Input.CurrentCommand();
            Check(!f.Stick.IsTouching && Zero(command.Direction) && !command.KeepLastDirection,
                "Release restored an earlier nonzero direction after the accepted center");
            Check(!f.Input.ConsumeImmediateStopRequest(), "Returning a drag to center generated a click-only stop");
        }

        private static void VerifyTouchRelease(Fixture f, string release, bool rawFirst)
        {
            ControlSettings.JoystickSensitivity = 0;
            f.Press(false);
            Vector2 end = release == "outside" ? new Vector2(Screen.width * .75f, f.Start.y) : f.Start;
            TouchPhase phase = release == "canceled" ? TouchPhase.Canceled : TouchPhase.Ended;
            if (release == "outside")
                Check(!f.Stick.CanBeginAt(end, f.PointerId), "The outside-release fixture still hit the wheel");
            if (rawFirst) Raw(f.Stick, phase, end);
            else f.Touch(phase, end);
            if (release == "normal")
                Check(f.Input.TouchCentered && Zero(f.Input.TouchDirection) && f.Input.ConsumeImmediateStopRequest(),
                    "A normal same-target click did not stop after pointer-up");
            else
                Check(f.Input.TouchDirection.Y == 1f && !f.Input.ConsumeImmediateStopRequest(),
                    "A canceled/outside release generated a click stop");
            if (rawFirst) f.Touch(phase, end);
            else Raw(f.Stick, phase, end);
            Check(!f.Stick.IsTouching && !f.Input.ConsumeImmediateStopRequest(),
                "The later input source replayed a completed release or click");
            Check(release == "normal" ? Zero(f.Input.TouchDirection) : f.Input.TouchDirection.Y == 1f,
                "The terminal position was incorrectly sampled as a movement update");
        }

        private static void VerifyMouseRelease(Fixture f, bool outside)
        {
            ControlSettings.JoystickSensitivity = 0;
            f.Press(true);
            Vector2 end = outside ? new Vector2(Screen.width * .75f, f.Start.y) : f.Start;
            f.Mouse(end, false, true);
            Check(!f.Stick.IsTouching, "Mouse release retained the wheel owner");
            Check(outside ? f.Input.TouchDirection.Y == 1f && !f.Input.ConsumeImmediateStopRequest()
                : Zero(f.Input.TouchDirection) && f.Input.TouchCentered && f.Input.ConsumeImmediateStopRequest(),
                "Mouse same-target/outside release changed the existing click contract");
        }

        private static GameObject CreateOccluder(Fixture f, Vector2 position, bool sameHandlerChild, Transform owner = null)
        {
            GameObject overlay = new GameObject("E040TargetOccluder", typeof(RectTransform), typeof(Image));
            RectTransform rect = overlay.GetComponent<RectTransform>();
            rect.SetParent(sameHandlerChild ? owner ?? f.Stick.transform : Field<GameObject>(f.UI, "root").transform, false);
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            RectTransform parent = (RectTransform)rect.parent;
            Vector2 center, corner;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, position, f.Camera, out center);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, position + new Vector2(12f, 20f), f.Camera, out corner);
            rect.localPosition = new Vector3(center.x, center.y, 0f);
            rect.sizeDelta = new Vector2(Mathf.Abs(corner.x - center.x) * 2f, Mathf.Abs(corner.y - center.y) * 2f);
            rect.SetAsLastSibling();
            RefreshCanvas(f, overlay.GetComponent<Image>());
            Check(f.RaycastTarget(position) == overlay, "Target fixture did not create the actual top raw raycast hit");
            return overlay;
        }

        private static void RefreshCanvas(Fixture f, Graphic graphic = null)
        {
            Canvas.ForceUpdateCanvases();
            if (graphic != null) graphic.Rebuild(CanvasUpdate.PreRender);
            f.Camera.Render();
            Canvas.ForceUpdateCanvases();
        }

        private static void VerifyDifferentRawRelease(Fixture f, bool mouse, bool rawFirst)
        {
            f.Press(mouse);
            GameObject original = f.Pointer.pointerPressRaycast.gameObject;
            GameObject overlay = CreateOccluder(f, f.Start, true);
            try
            {
                Check(ExecuteEvents.GetEventHandler<IPointerClickHandler>(overlay) == f.Stick.gameObject && overlay != original,
                    "Release fixture did not distinguish the common click handler from the exact original raw target");
                Check(!f.Pointer.dragging && !f.Stick.IsDragging,
                    "Release-only changed-target fixture accidentally delivered a preceding movement");
                f.Release(mouse, f.Start, rawFirst);
                VerifyReleasedDirection(f, new V2(0f, 1f), false);
            }
            finally { UnityEngine.Object.DestroyImmediate(overlay); }
        }

        private static void VerifyChangedTarget(Fixture f, bool stationary, bool sameHandlerChild, bool rawFirst,
            bool mouse = false, bool returnToOriginal = false, bool longPressAfterReturn = false)
        {
            ControlSettings.JoystickSensitivity = 0;
            f.Press(mouse);
            Check(!f.Pointer.dragging && !f.Stick.IsDragging && f.Input.TouchDirection.Y == 1f,
                "A new press started dragging before any target change");
            GameObject initialTarget = f.Pointer.pointerPressRaycast.gameObject;
            Check(initialTarget == f.Pointer.pointerCurrentRaycast.gameObject && initialTarget == f.Stick.gameObject,
                "Changed-target fixture did not begin on the actual StickArea raw target");

            Vector2 position = stationary ? f.Start : f.Start + Vector2.right * 2f;
            GameObject overlay = CreateOccluder(f, position, sameHandlerChild);
            try
            {
                GameObject actualTarget = f.RaycastTarget(position);
                Check(actualTarget == overlay && actualTarget != initialTarget,
                    "Changed-target fixture did not produce an actual new top raycast hit");
                Check(!sameHandlerChild || ExecuteEvents.GetEventHandler<IPointerClickHandler>(actualTarget) == f.Stick.gameObject,
                    "The changed-child fixture did not retain the same owning click handler");
                Check((position - f.Start).sqrMagnitude < ControlSettings.JoystickDragThresholdPixels * ControlSettings.JoystickDragThresholdPixels,
                    "The target-change fixture accidentally exceeded the ordinary drag threshold");

                TouchPhase phase = stationary ? TouchPhase.Stationary : TouchPhase.Moved;
                if (rawFirst && !mouse)
                {
                    Raw(f.Stick, phase, position);
                    Check(f.Stick.IsDragging && f.Input.TouchDirection.Y != 1f,
                        "Changed raw target did not start the owning raw drag below the distance threshold");
                    if (mouse) f.Mouse(position, false, false);
                    else f.Touch(phase, position);
                }
                else
                {
                    if (mouse) f.Mouse(position, false, false);
                    else f.Touch(phase, position);
                    Check(f.Pointer.pointerCurrentRaycast.gameObject == overlay &&
                        (stationary ? f.Pointer.delta == Vector2.zero : f.Pointer.delta.sqrMagnitude > 0f),
                        "The real input dispatcher did not observe the intended changed target and delta");
                    Check(f.Pointer.dragging && f.Stick.IsDragging && f.Input.TouchDirection.Y != 1f,
                        "Changed raw target did not start the actual module drag below the distance threshold");
                    if (!mouse) Raw(f.Stick, phase, position);
                }
                Check(f.Pointer.dragging && f.Stick.IsDragging && f.Stick.touchID == f.PointerId &&
                    f.Pointer.pointerDrag == f.Stick.gameObject && f.Pointer.pointerPressRaycast.gameObject == initialTarget,
                    "The later input source lost original press target or stole the accepted wheel owner");
                Check(stationary ? Zero(f.Input.TouchDirection) : f.Input.TouchDirection.X > 0f && f.Input.TouchDirection.Y == 0f,
                    "Target-change admission failed to sample the actual low-amplitude wheel position");
                V2 accepted = f.Input.TouchDirection;
                if (returnToOriginal)
                {
                    overlay.SetActive(false);
                    RefreshCanvas(f);
                    Check(f.RaycastTarget(position) == initialTarget, "Return fixture did not restore the original raw target");
                    f.Move(mouse, position, rawFirst, TouchPhase.Stationary);
                    f.SameRawTarget();
                }
                if (longPressAfterReturn) SetStickLongPressTime(f.Stick, position);
                f.Release(mouse, position, rawFirst);
                VerifyReleasedDirection(f, accepted, returnToOriginal);
            }
            finally { UnityEngine.Object.DestroyImmediate(overlay); }
        }

        private static void VerifyHoldChangedChild(Fixture f, bool mouse)
        {
            HoldButton button = Field<RectTransform>(f.UI, "feedRect").GetComponent<HoldButton>();
            int clicks = 0;
            bool held = false;
            button.Clicked = () => clicks++;
            button.Held = value => held = value;
            Vector2 position = RectTransformUtility.WorldToScreenPoint(f.Camera, button.transform.position);
            if (mouse) f.Mouse(position, true, false);
            else f.Touch(TouchPhase.Began, position);
            GameObject original = f.Pointer.pointerPressRaycast.gameObject;
            Check(original == button.gameObject && held, "Hold fixture did not press the actual button raw target");
            GameObject overlay = CreateOccluder(f, position, true, button.transform);
            try
            {
                Check(ExecuteEvents.GetEventHandler<IPointerClickHandler>(overlay) == button.gameObject,
                    "Hold child fixture changed click ownership instead of only the raw object");
                if (mouse) f.Mouse(position, false, false);
                else f.Touch(TouchPhase.Stationary, position);
                Check(f.Pointer.delta == Vector2.zero && f.Pointer.pointerCurrentRaycast.gameObject == overlay,
                    "Hold fixture did not observe a stationary changed raw hit through the real module");
                typeof(HoldButton).GetField("pressTime", Private).SetValue(button, 1f);
                typeof(HoldButton).GetMethod("UpdateClickNotification", Private).Invoke(button, new object[] { 2.001f });
                overlay.SetActive(false);
                RefreshCanvas(f);
                Check(f.RaycastTarget(position) == original, "Hold fixture did not return to the original raw target");
                if (mouse) f.Mouse(position, false, true);
                else f.Touch(TouchPhase.Ended, position);
                Check(!held && clicks == 1, "A same-handler raw target change failed to preserve click through the long-press timeout");
            }
            finally { UnityEngine.Object.DestroyImmediate(overlay); }
        }

        private static void VerifyHoldDifferentRawRelease(Fixture f, bool mouse)
        {
            HoldButton button = Field<RectTransform>(f.UI, "feedRect").GetComponent<HoldButton>();
            int clicks = 0;
            bool held = false;
            button.Clicked = () => clicks++;
            button.Held = value => held = value;
            Vector2 position = RectTransformUtility.WorldToScreenPoint(f.Camera, button.transform.position);
            if (mouse) f.Mouse(position, true, false);
            else f.Touch(TouchPhase.Began, position);
            GameObject original = f.Pointer.pointerPressRaycast.gameObject;
            Check(original == button.gameObject && held, "Hold raw-release fixture did not press the real button");
            GameObject overlay = CreateOccluder(f, position, true, button.transform);
            try
            {
                Check(overlay != original && ExecuteEvents.GetEventHandler<IPointerClickHandler>(overlay) == button.gameObject,
                    "Hold raw-release fixture did not preserve the handler while replacing the raw target");
                if (mouse) f.Mouse(position, false, true);
                else f.Touch(TouchPhase.Ended, position);
                Check(!held && clicks == 0, "A different raw release target generated a click on the shared HoldButton handler");
            }
            finally { UnityEngine.Object.DestroyImmediate(overlay); }
        }

        private static void VerifyOtherUI(Fixture f, bool mouse)
        {
            ControlSettings.JoystickSensitivity = 0;
            GameObject target = new GameObject("OtherUIDragTarget", typeof(RectTransform), typeof(Image), typeof(EventTrigger));
            RectTransform rect = target.GetComponent<RectTransform>();
            rect.SetParent(Field<GameObject>(f.UI, "root").transform, false);
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            rect.sizeDelta = new Vector2(200f, 200f);
            rect.anchoredPosition = new Vector2(Screen.width * .25f, -Screen.height * .1f);
            var trigger = target.GetComponent<EventTrigger>();
            int begins = 0, drags = 0;
            var begin = new EventTrigger.Entry { eventID = EventTriggerType.BeginDrag };
            begin.callback.AddListener(_ => begins++);
            var drag = new EventTrigger.Entry { eventID = EventTriggerType.Drag };
            drag.callback.AddListener(_ => drags++);
            trigger.triggers.Add(begin);
            trigger.triggers.Add(drag);
            Canvas.ForceUpdateCanvases();
            target.GetComponent<Image>().Rebuild(CanvasUpdate.PreRender);
            f.Camera.Render();
            Vector2 start = RectTransformUtility.WorldToScreenPoint(f.Camera, rect.position);
            if (mouse) f.Mouse(start, true, false);
            else f.Touch(TouchPhase.Began, start);
            Check(f.Pointer.pointerDrag == target, "Other-UI fixture missed its actual drag handler");
            if (mouse) f.Mouse(start + Vector2.right * 4.01f, false, false);
            else f.Touch(TouchPhase.Moved, start + Vector2.right * 39.9f);
            Check(f.Pointer.pointerCurrentRaycast.gameObject == f.Pointer.pointerPressRaycast.gameObject,
                "Other-UI below-distance fixture changed its raw target");
            Check(!f.Pointer.dragging && begins == 0, "The wheel float/mouse gate changed other UI's base threshold");
            if (mouse) f.Mouse(start + Vector2.right * 40f, false, false);
            else f.Touch(TouchPhase.Moved, start + Vector2.right * 40f);
            Check(f.Pointer.pointerCurrentRaycast.gameObject == f.Pointer.pointerPressRaycast.gameObject,
                "Other-UI equal-distance fixture changed its raw target");
            Check(f.Pointer.dragging && begins == 1 && drags == 1,
                "Other UI no longer uses the base integer >=40 drag threshold");
            if (mouse) f.Mouse(start + Vector2.right * 40f, false, true);
            else f.Touch(TouchPhase.Ended, start + Vector2.right * 40f);
        }

        private static void VerifyExistingModule(Fixture f)
        {
            Check(f.Module.GetType() != typeof(StandaloneInputModule), "An existing plain module was not configured for wheel float thresholds");
            Check(f.Module.horizontalAxis == "E035Horizontal" && f.Module.verticalAxis == "E035Vertical" &&
                f.Module.submitButton == "E035Submit" && f.Module.cancelButton == "E035Cancel" &&
                f.Module.inputActionsPerSecond == 13f && f.Module.repeatDelay == .37f,
                "Configuring an existing plain module lost its navigation settings");
            Check(f.Module.inputOverride == f.Driver, "Configuring an existing plain module lost its inputOverride");
            ScreenUI another = null;
            try
            {
                another = new ScreenUI();
                int enabled = 0;
                foreach (BaseInputModule module in f.Events.GetComponents<BaseInputModule>())
                    if (module.enabled) enabled++;
                Check(enabled == 1 && f.Module.enabled, "Repeated ScreenUI initialization enabled duplicate input modules");
                Check(EnabledStandalone(f.Events) == f.Module, "Repeated initialization replaced an already suitable module");
                f.Driver.SetTouch(f.PointerId, TouchPhase.Began, f.Start);
                Invoke(f.Events, "Update");
                Check(f.Events.currentInputModule == f.Module,
                    "EventSystem.Update did not select the configured module for an actual pending touch");
                VerifyHoverDispatch(f.UI, f.Camera, f.Module, f.Driver, false);
            }
            finally { OfficialInputVerification.DestroyUI(another); }
        }

        private static void SetParentHover(StandaloneInputModule module, bool enabled)
        {
            var serialized = new SerializedObject(module);
            SerializedProperty setting = serialized.FindProperty("m_SendPointerHoverToParent");
            if (setting == null) throw new InvalidOperationException("Installed UGUI has no serialized parent-hover setting");
            setting.boolValue = enabled;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void VerifyHoverDispatch(ScreenUI ui, Camera camera, StandaloneInputModule module,
            OfficialJoystickThresholdInput driver, bool parentHover)
        {
            GameObject parent = new GameObject("ExistingModuleHoverParent", typeof(RectTransform), typeof(EventTrigger));
            try
            {
                RectTransform rect = parent.GetComponent<RectTransform>();
                rect.SetParent(Field<GameObject>(ui, "root").transform, false);
                rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
                rect.sizeDelta = new Vector2(200f, 200f);
                rect.anchoredPosition = new Vector2(Screen.width * .25f, -Screen.height * .1f);
                GameObject child = new GameObject("ExistingModuleHoverChild", typeof(RectTransform), typeof(Image), typeof(EventTrigger));
                RectTransform childRect = child.GetComponent<RectTransform>();
                childRect.SetParent(rect, false);
                childRect.anchorMin = childRect.anchorMax = new Vector2(.5f, .5f);
                childRect.sizeDelta = new Vector2(160f, 160f);
                int parentEnters = 0, parentExits = 0, childEnters = 0, childExits = 0;
                AddHoverEvent(parent, EventTriggerType.PointerEnter, () => parentEnters++);
                AddHoverEvent(parent, EventTriggerType.PointerExit, () => parentExits++);
                AddHoverEvent(child, EventTriggerType.PointerEnter, () => childEnters++);
                AddHoverEvent(child, EventTriggerType.PointerExit, () => childExits++);
                Canvas.ForceUpdateCanvases();
                child.GetComponent<Image>().Rebuild(CanvasUpdate.PreRender);
                camera.Render();
                Vector2 start = RectTransformUtility.WorldToScreenPoint(camera, childRect.position);
                driver.SetMouse(start, false, false);
                module.Process();
                var pointer = (PointerEventData)typeof(PointerInputModule)
                    .GetMethod("GetLastPointerEventData", Private).Invoke(module, new object[] { -1 });
                Check(pointer != null && pointer.pointerCurrentRaycast.gameObject == child,
                    "Parent-hover fixture did not raycast its actual child target");
                Check(childEnters == 1 && parentEnters == (parentHover ? 1 : 0),
                    "Configuring an existing module changed actual parent pointer-enter dispatch: child=" +
                    childEnters + " parent=" + parentEnters + " expectedParentHover=" + parentHover);
                driver.SetMouse(new Vector2(-100f, -100f), false, false);
                module.Process();
                Check(childExits == 1 && parentExits == (parentHover ? 1 : 0),
                    "Configuring an existing module changed actual parent pointer-exit dispatch: child=" +
                    childExits + " parent=" + parentExits + " expectedParentHover=" + parentHover);
            }
            finally { UnityEngine.Object.DestroyImmediate(parent); }
        }

        private static void AddHoverEvent(GameObject target, EventTriggerType kind, Action callback)
        {
            var entry = new EventTrigger.Entry { eventID = kind };
            entry.callback.AddListener(_ => callback());
            target.GetComponent<EventTrigger>().triggers.Add(entry);
        }

        private static void VerifyForeignModule()
        {
            current = new CaseResult { name = "existing_non_standalone_module_preserved" };
            report.cases.Add(current);
            EventSystem events = null;
            ScreenUI ui = null, another = null;
            try
            {
                events = CreateEvents(typeof(OfficialJoystickThresholdForeignModule));
                var foreign = events.GetComponent<OfficialJoystickThresholdForeignModule>();
                current.moduleType = foreign.GetType().FullName;
                ui = new ScreenUI();
                another = new ScreenUI();
                Check(foreign != null && foreign.enabled && foreign.gameObject == events.gameObject,
                    "ScreenUI disabled/replaced the existing non-Standalone module");
                Check(events.GetComponents<BaseInputModule>().Length == 1,
                    "ScreenUI added a competing module to a third-party non-Standalone EventSystem");
                current.passed = true;
            }
            catch (Exception error) { RecordFailure(error); }
            finally
            {
                OfficialInputVerification.DestroyUI(another);
                OfficialInputVerification.DestroyUI(ui);
                DestroyEvents(events);
            }
        }

        private static void VerifyMixedModules(bool disabledOfficial)
        {
            current = new CaseResult { name = disabledOfficial
                ? "existing_mixed_disabled_official_enabled_plain"
                : "existing_mixed_plain_first_both_enabled" };
            report.cases.Add(current);
            EventSystem events = null;
            ScreenUI ui = null;
            Camera camera = null;
            try
            {
                events = CreateEvents(disabledOfficial ? typeof(OfficialStandaloneInputModule) : typeof(StandaloneInputModule));
                OfficialStandaloneInputModule official;
                StandaloneInputModule plain;
                if (disabledOfficial)
                {
                    official = events.GetComponent<OfficialStandaloneInputModule>();
                    official.enabled = false;
                    plain = events.gameObject.AddComponent<StandaloneInputModule>();
                }
                else
                {
                    plain = events.GetComponent<StandaloneInputModule>();
                    official = events.gameObject.AddComponent<OfficialStandaloneInputModule>();
                }
                Check(plain.enabled && official.enabled == !disabledOfficial,
                    "Mixed-module fixture lost its initial enabled states");
                plain.horizontalAxis = "E035PlainHorizontal";
                plain.inputActionsPerSecond = 17f;
                official.horizontalAxis = "E035OfficialHorizontal";
                official.inputActionsPerSecond = 23f;
                SetParentHover(plain, false);
                if (!disabledOfficial)
                    Check(events.GetComponents<BaseInputModule>()[0] == plain,
                        "The enabled plain module is not first in the mixed-module fixture");
                var driver = events.gameObject.AddComponent<OfficialJoystickThresholdInput>();
                plain.inputOverride = official.inputOverride = driver;
                Invoke(plain, "OnEnable");
                Invoke(official, "OnEnable");
                driver.SetTouch(936, TouchPhase.Began,
                    new Vector2(Mathf.Floor(Screen.width * .25f), Mathf.Floor(Screen.height * .4f)));
                events.UpdateModules();
                Invoke(events, "Update");
                Check(events.currentInputModule == plain,
                    "Mixed-module fixture did not actually select the plain module before ScreenUI initialization");

                ui = new ScreenUI();
                ui.Gameplay(new GameInput(), () => { });
                camera = OfficialInputVerification.PrepareCanvas(ui);
                events.sendNavigationEvents = false;
                driver.SetTouch(936, TouchPhase.Began,
                    new Vector2(Mathf.Floor(Screen.width * .25f), Mathf.Floor(Screen.height * .4f)));
                Invoke(events, "Update");
                current.moduleType = events.currentInputModule == null ? "null" : events.currentInputModule.GetType().FullName;
                int enabled = 0;
                foreach (BaseInputModule module in events.GetComponents<BaseInputModule>())
                    if (module.enabled) enabled++;
                Check(enabled == 1 && official.enabled && events.currentInputModule == official,
                    "Mixed-module configuration did not leave/select only the existing Official module: enabled=" +
                    enabled + " officialEnabled=" + official.enabled + " selected=" + current.moduleType);
                Check(official.horizontalAxis == (disabledOfficial ? "E035PlainHorizontal" : "E035OfficialHorizontal") &&
                    official.inputActionsPerSecond == (disabledOfficial ? 17f : 23f),
                    "Mixed-module configuration did not preserve the enabled module's existing settings");
                if (!disabledOfficial) VerifyHoverDispatch(ui, camera, official, driver, true);
                current.passed = true;
            }
            catch (Exception error) { RecordFailure(error); }
            finally
            {
                OfficialInputVerification.DestroyUI(ui);
                if (camera != null) UnityEngine.Object.DestroyImmediate(camera.gameObject);
                DestroyEvents(events);
            }
        }

        private sealed class Fixture : IDisposable
        {
            public ScreenUI UI;
            public Camera Camera;
            public EventSystem Events;
            public StandaloneInputModule Module;
            public OfficialJoystickThresholdInput Driver;
            public readonly GameInput Input = new GameInput();
            public VirtualStick Stick;
            public PointerEventData Pointer;
            public int PointerId = 935;
            public Vector2 Start;

            public Fixture(bool existingPlain)
            {
                try
                {
                    ControlSettings.FixedStick = false;
                    ControlSettings.JoystickSensitivity = 0;
                    if (existingPlain)
                    {
                        Events = CreateEvents(typeof(StandaloneInputModule));
                        var plain = Events.GetComponent<StandaloneInputModule>();
                        plain.horizontalAxis = "E035Horizontal";
                        plain.verticalAxis = "E035Vertical";
                        plain.submitButton = "E035Submit";
                        plain.cancelButton = "E035Cancel";
                        plain.inputActionsPerSecond = 13f;
                        plain.repeatDelay = .37f;
                        SetParentHover(plain, false);
                        Driver = Events.gameObject.AddComponent<OfficialJoystickThresholdInput>();
                        plain.inputOverride = Driver;
                    }
                    EventSystem[] previousEvents = UnityEngine.Object.FindObjectsOfType<EventSystem>();
                    UI = new ScreenUI();
                    if (!existingPlain)
                    {
                        foreach (EventSystem events in UnityEngine.Object.FindObjectsOfType<EventSystem>())
                        {
                            if (Array.IndexOf(previousEvents, events) >= 0) continue;
                            Check(Events == null, "ScreenUI created multiple EventSystems for the fresh fixture");
                            Events = events;
                        }
                        Check(Events != null, "ScreenUI did not create a new owned EventSystem");
                        Invoke(Events, "OnDisable");
                        Invoke(Events, "OnEnable");
                        EventSystem.current = Events;
                    }
                    UI.Gameplay(Input, () => { });
                    Camera = OfficialInputVerification.PrepareCanvas(UI);
                    Check(EventSystem.current == Events, "Canvas preparation selected an unrelated EventSystem");
                    Events.sendNavigationEvents = false;
                    Module = EnabledStandalone(Events);
                    Check(Module != null, "ScreenUI has no enabled Standalone module for the real input pipeline");
                    Invoke(Module, "OnEnable");
                    if (Driver == null) Driver = Events.gameObject.AddComponent<OfficialJoystickThresholdInput>();
                    // Existing-module preservation is checked before any fixture repair.
                    if (!existingPlain) Module.inputOverride = Driver;
                    Stick = Field<VirtualStick>(UI, "stickHandler");
                    Start = new Vector2(Mathf.Floor(Screen.width * .25f), Mathf.Floor(Screen.height * .4f));
                }
                catch { Dispose(); throw; }
            }

            public void Press(bool mouse, bool rawFirst = false)
            {
                Input.Clear();
                Input.SetTouchDirection(new V2(0f, 1f), false);
                PointerId = mouse ? -1 : 935;
                if (mouse) Mouse(Start, true, false);
                else if (rawFirst)
                {
                    Check(Stick.CanBeginAt(Start, PointerId), "Raw-first Began did not hit the actual activation surface");
                    typeof(VirtualStick).GetMethod("BeginPointer", Private).Invoke(Stick, new object[] { PointerId, Start, null });
                    Vector2 originalCenter = Field<Vector2>(Stick, "center");
                    GameObject originalTarget = Field<GameObject>(Stick, "pressRaycastTarget");
                    float originalTime = Field<float>(Stick, "pressTime");
                    Raw(Stick, TouchPhase.Began, Start);
                    Touch(TouchPhase.Began, Start);
                    Check(Field<Vector2>(Stick, "center") == originalCenter &&
                        Field<GameObject>(Stick, "pressRaycastTarget") == originalTarget &&
                        Field<float>(Stick, "pressTime") == originalTime && Input.TouchDirection.Y == 1f,
                        "Module Began replaced the already-admitted raw press geometry, target, time or steering");
                }
                else Touch(TouchPhase.Began, Start);
                SameRawTarget();
                Check(Stick.touchID == PointerId && Pointer.pointerDrag == Stick.gameObject,
                    "Actual module press did not acquire the wheel and drag handler");
            }

            public void Move(bool mouse, Vector2 position, bool rawFirst = false, TouchPhase phase = TouchPhase.Moved)
            {
                if (mouse) { Mouse(position, false, false); return; }
                if (rawFirst) Raw(Stick, phase, position);
                Touch(phase, position);
                if (!rawFirst) Raw(Stick, phase, position);
            }

            public void Release(bool mouse, Vector2 position, bool rawFirst = false)
            {
                if (mouse) { Mouse(position, false, true); return; }
                if (rawFirst) Raw(Stick, TouchPhase.Ended, position);
                Touch(TouchPhase.Ended, position);
                if (!rawFirst) Raw(Stick, TouchPhase.Ended, position);
            }

            public void Touch(TouchPhase phase, Vector2 position)
            {
                Driver.SetTouch(PointerId, phase, position);
                Module.Process();
                CapturePointer();
            }

            public void Mouse(Vector2 position, bool down, bool up)
            {
                PointerId = -1;
                Driver.SetMouse(position, down, up);
                Module.Process();
                CapturePointer();
            }

            private void CapturePointer()
            {
                PointerEventData data = (PointerEventData)typeof(PointerInputModule)
                    .GetMethod("GetLastPointerEventData", Private).Invoke(Module, new object[] { PointerId });
                if (data != null) Pointer = data;
            }

            public void SameStickTarget()
            {
                Check(Pointer != null && ExecuteEvents.GetEventHandler<IPointerClickHandler>(Pointer.pointerCurrentRaycast.gameObject) == Stick.gameObject,
                    "Same-target fixture left the actual wheel click target");
            }

            public void SameRawTarget()
            {
                SameStickTarget();
                Check(Pointer.pointerCurrentRaycast.gameObject != null &&
                    Pointer.pointerCurrentRaycast.gameObject == Pointer.pointerPressRaycast.gameObject,
                    "Strict-distance fixture changed its raw target and could bypass the distance gate");
            }

            public GameObject RaycastTarget(Vector2 position)
            {
                var probe = new PointerEventData(Events) { pointerId = PointerId, position = position };
                var hits = new List<RaycastResult>();
                Events.RaycastAll(probe, hits);
                return hits.Count == 0 ? null : hits[0].gameObject;
            }

            public void Dispose()
            {
                OfficialInputVerification.DestroyUI(UI);
                if (Camera != null) UnityEngine.Object.DestroyImmediate(Camera.gameObject);
                DestroyEvents(Events);
                UI = null;
                Events = null;
            }
        }

        private static EventSystem CreateEvents(Type moduleType)
        {
            var go = new GameObject("E035EventSystem", typeof(EventSystem), moduleType);
            EventSystem events = go.GetComponent<EventSystem>();
            Invoke(events, "OnDisable");
            Invoke(events, "OnEnable");
            EventSystem.current = events;
            return events;
        }

        private static void DestroyEvents(EventSystem events)
        {
            if (events == null) return;
            Invoke(events, "OnDisable");
            UnityEngine.Object.DestroyImmediate(events.gameObject);
        }

        private static StandaloneInputModule EnabledStandalone(EventSystem events)
        {
            foreach (StandaloneInputModule module in events.GetComponents<StandaloneInputModule>())
                if (module.enabled) return module;
            return null;
        }

        private static void Raw(VirtualStick stick, TouchPhase phase, Vector2 position)
        { typeof(VirtualStick).GetMethod("ProcessTouchSample", Private).Invoke(stick, new object[] { phase, position }); }

        private static T Field<T>(object target, string name)
        { return (T)target.GetType().GetField(name, Private).GetValue(target); }

        private static void Invoke(object target, string method)
        { target.GetType().GetMethod(method, Private).Invoke(target, null); }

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
