using System;
using Ball.Runtime;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Ball.Editor
{
    // Runs for every build entry, including builds started in Unity's own UI.
    public sealed class ServerConfigurationBuildCheck : IPreprocessBuildWithReport
    {
        public int callbackOrder { get { return 0; } }
        public void OnPreprocessBuild(BuildReport report)
        {
            string endpoint;
            try { endpoint = DevelopmentServer.PackagedEndpoint; }
            catch (Exception) { throw new BuildFailedException("Packaged DevelopmentServer.json must contain a valid HTTP(S) businessEndpoint."); }
            bool development = (report.summary.options & BuildOptions.Development) != 0;
            if (new Uri(endpoint).Scheme == "http" &&
                PlayerSettings.insecureHttpOption != InsecureHttpOption.AlwaysAllowed &&
                !(development && PlayerSettings.insecureHttpOption == InsecureHttpOption.DevelopmentOnly))
                throw new BuildFailedException("The packaged HTTP server is blocked by this build's transport policy. Configure HTTPS or an explicit supported HTTP build policy before building.");
            Debug.Log("BALL_SERVER_BUILD_CONFIG endpoint=" + endpoint + " development=" + development +
                " http_policy=" + PlayerSettings.insecureHttpOption);
        }
    }
}
