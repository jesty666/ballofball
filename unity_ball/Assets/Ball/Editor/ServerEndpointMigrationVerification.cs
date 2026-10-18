using System;
using System.IO;
using Ball.Runtime;
using UnityEditor;
using UnityEngine;

namespace Ball.Editor
{
    public static class ServerEndpointMigrationVerification
    {
        [Serializable] private sealed class Report
        {
            public bool passed;
            public int checks;
            public string error = "", unityVersion = "";
            public string scope = "Synthetic memory/fault stores and UUID logout guards; on macOS also actual Keychain probe/copy/load/logout/save using new UUID fixture keys only. No user keys, real tokens or network.";
        }
        [MenuItem("Ball/Verify Trusted Endpoint Alias Copy")]
        public static void Run()
        {
            var report = new Report { unityVersion = Application.unityVersion };
            string output = Argument("-endpointMigrationReport") ?? Path.Combine(Application.persistentDataPath, "EndpointMigrationVerification/report.json");
            try
            {
                ServerEndpointMigrationChecks.Run();
                report.checks = ServerEndpointMigrationChecks.CheckCount; report.passed = true;
                Write(output, report);
                Debug.Log("UNITY_ENDPOINT_MIGRATION PASS checks=" + report.checks + " report=" + Path.GetFullPath(output));
            }
            catch (Exception error)
            {
                // Synthetic test errors contain no user/session values.
                report.error = error.GetType().Name + ": " + error.Message;
                report.checks = ServerEndpointMigrationChecks.CheckCount;
                Write(output, report); Debug.LogError("UNITY_ENDPOINT_MIGRATION FAIL " + report.error);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                throw;
            }
        }
        private static string Argument(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == key) return args[i + 1];
            return null;
        }
        private static void Write(string output, Report report)
        {
            string full = Path.GetFullPath(output);
            Directory.CreateDirectory(Path.GetDirectoryName(full)); File.WriteAllText(full, JsonUtility.ToJson(report, true));
        }
    }
}
