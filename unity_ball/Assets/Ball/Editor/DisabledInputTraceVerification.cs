using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Ball.Domain;
using Ball.Runtime;
using UnityEditor;
using UnityEngine;

namespace Ball.Editor
{
    // Explicit editor check of public touch APIs. Does not poll Input/GetAxis,
    // consume keyboard input, create a scene, or contact any network service.
    public static class DisabledInputTraceVerification
    {
        [Serializable] private sealed class Report
        {
            public bool passed;
            public string error = "", unityVersion = "";
            public string scope = "Actual GameInput public touch APIs after existing 96-log budget; no Consume, devices, renderer, or whole-game allocation claim.";
            public int traceCount, cycles = 10000;
            public long recurringAllocatedBytes;
        }
        [MenuItem("Ball/Verify Disabled Input Trace Allocation")]
        public static void Verify()
        {
            var report = new Report { unityVersion = Application.unityVersion };
            string path = Argument("-disabledInputTraceReport");
            if (string.IsNullOrEmpty(path)) path = Path.Combine(Application.persistentDataPath, "DisabledInputTraceVerification/report.json");
            CultureInfo previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var logs = new List<string>(96);
            Application.LogCallback callback = (message, stack, type) => { if (message.StartsWith("BALL_INPUT ", StringComparison.Ordinal)) logs.Add(message); };
            try
            {
                Check(Debug.isDebugBuild, "This enabled-log verification requires a development Editor");
                var input = new GameInput();
                Application.logMessageReceived += callback;
                try { for (int n=0; n<24; n++) Cycle(input); }
                finally { Application.logMessageReceived -= callback; }
                report.traceCount = logs.Count;
                Check(logs.Count == 96, "Existing input trace budget changed");
                string[] first = { "BALL_INPUT stick.begin centered=1", "BALL_INPUT stick.sample centered=0 dir=0.5,-0.25",
                    "BALL_INPUT stick.release dir=0.5,-0.25", "BALL_INPUT stick.sample centered=1 dir=0,0", "BALL_INPUT stick.release dir=0,0" };
                for (int n=0; n<logs.Count; n++) Check(logs[n] == first[n%first.Length], "Input trace content/order changed");
                var budget = typeof(GameInput).GetField("traceBudget", BindingFlags.Instance | BindingFlags.NonPublic);
                Check(budget != null && (int)budget.GetValue(input) == 0, "Public touch calls did not exhaust the existing trace budget");
                for (int n=0; n<200; n++) Cycle(input);
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int n=0; n<report.cycles; n++) Cycle(input);
                report.recurringAllocatedBytes = GC.GetAllocatedBytesForCurrentThread()-start;
                Check(report.recurringAllocatedBytes == 0, "Exhausted touch trace still allocated formatted strings");
                Check((int)budget.GetValue(input) == 0, "Disabled trace changed budget state");
                report.passed = true;
                Write(path, report);
                Debug.Log("UNITY_DISABLED_INPUT_TRACE PASS logs="+report.traceCount+" cycles="+report.cycles+" recurring_bytes="+report.recurringAllocatedBytes+" report="+Path.GetFullPath(path));
            }
            catch (Exception error)
            {
                report.error = error.ToString(); Write(path, report); Debug.LogError("UNITY_DISABLED_INPUT_TRACE FAIL "+error);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                throw;
            }
            finally { CultureInfo.CurrentCulture = previous; }
        }
        private static void Cycle(GameInput input)
        {
            input.BeginTouch();
            Check(input.TouchCentered && !input.KeepLastDirection && input.TouchDirection.LengthSquared == 0 && input.TargetRelativeFeed,
                "BeginTouch changed centered/reset state");
            input.SetTouchDirection(new V2(.5f, -.25f), false, true);
            Check(!input.TouchCentered && !input.KeepLastDirection && input.TouchDirection.X == .5f && input.TouchDirection.Y == -.25f && input.TargetRelativeFeed,
                "Directional touch changed input state");
            input.ReleaseTouch();
            Check(!input.TouchCentered && input.KeepLastDirection && input.TouchDirection.X == .5f && input.TouchDirection.Y == -.25f,
                "Directional release lost the latched movement vector");
            input.SetTouchDirection(new V2(.5f, -.25f), true, false);
            Check(input.TouchCentered && input.TouchDirection.LengthSquared == 0 && !input.TargetRelativeFeed,
                "Centered touch did not stop the movement vector");
            input.ReleaseTouch();
            Check(input.TouchCentered && !input.KeepLastDirection && input.TouchDirection.LengthSquared == 0 && input.TargetRelativeFeed,
                "Centered release restarted the previous movement vector");
        }
        private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        private static string Argument(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i=0; i+1<args.Length; i++) if (args[i] == key) return args[i+1];
            return null;
        }
        private static void Write(string path, Report report)
        { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))); File.WriteAllText(path, JsonUtility.ToJson(report, true)); }
    }
}
