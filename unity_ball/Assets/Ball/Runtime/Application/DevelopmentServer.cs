using System;
using UnityEngine;

namespace Ball.Runtime
{
    public static class DevelopmentServer
    {
        [Serializable]
        private sealed class Configuration
        { public string businessEndpoint; public string[] trustedPreviousEndpoints; }

        public static string Endpoint
        {
            get { return Resolve(null, ServerEndpointOrigin.Unknown, 0).Endpoint; }
        }

        // Every build reads its packaged endpoint. Only development builds
        // accept an environment override; absence/invalid config is explicit.
        public static string PackagedEndpoint
        { get { return ServerEndpointPolicy.Resolve(false, null, Load().businessEndpoint, null, ServerEndpointOrigin.Unknown, 0).Endpoint; } }

        public static ServerEndpointResolution Resolve(string saved, ServerEndpointOrigin origin, int version)
        { return ServerEndpointPolicy.Resolve(Debug.isDebugBuild, Environment.GetEnvironmentVariable("BALL_SERVER_URL"),
            Load().businessEndpoint, saved, origin, version); }

        public static bool IsTrustedPreviousEndpoint(string source, string destination)
        {
            var config = Load();
            string oldEndpoint, newEndpoint, packaged;
            if (!ServerEndpointPolicy.TryNormalize(source, out oldEndpoint) ||
                !ServerEndpointPolicy.TryNormalize(destination, out newEndpoint) ||
                !ServerEndpointPolicy.TryNormalize(config.businessEndpoint, out packaged) || newEndpoint != packaged ||
                oldEndpoint == newEndpoint || config.trustedPreviousEndpoints == null) return false;
            foreach (string alias in config.trustedPreviousEndpoints)
            {
                string normalized;
                if (ServerEndpointPolicy.TryNormalize(alias, out normalized) && normalized == oldEndpoint) return true;
            }
            return false;
        }

        private static Configuration Load()
        {
            var asset = Resources.Load<TextAsset>("DevelopmentServer");
            return asset == null ? new Configuration() : JsonUtility.FromJson<Configuration>(asset.text) ?? new Configuration();
        }
    }
}
