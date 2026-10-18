#nullable disable
using System;

namespace Ball.Runtime
{
    public enum ServerEndpointOrigin
    {
        Unknown = 0,
        BuiltInDefault = 1,
        Custom = 2,
        DevelopmentEnvironment = 3
    }

    // A historical URL match is evidence of an old bundled default, not
    // evidence that another origin owns the same accounts/session database.
    public sealed class ServerEndpointMigrationPlan
    {
        public string SavedEndpoint { get; private set; }
        public string ConfiguredDefault { get; private set; }
        public bool HistoricalBuiltInMatch { get; private set; }
        public bool DefaultVersionChanged { get; private set; }
        public bool DefaultChangeCandidate { get; private set; }
        public bool RequiresDeploymentIdentityVerification { get; private set; }
        public bool CanMigrateSession { get { return false; } }

        internal ServerEndpointMigrationPlan(string saved, string configured, ServerEndpointOrigin origin, int version)
        {
            SavedEndpoint = saved;
            ConfiguredDefault = configured;
            HistoricalBuiltInMatch = saved != null && ServerEndpointPolicy.IsKnownHistoricalBuiltInDefault(saved);
            DefaultVersionChanged = saved != null && version < ServerEndpointPolicy.CurrentDefaultVersion;
            DefaultChangeCandidate = HistoricalBuiltInMatch && DefaultVersionChanged &&
                origin == ServerEndpointOrigin.BuiltInDefault && !string.Equals(saved, configured, StringComparison.Ordinal);
            RequiresDeploymentIdentityVerification = DefaultChangeCandidate;
        }
    }

    public sealed class ServerEndpointResolution
    {
        public string Endpoint { get; private set; }
        public string ConfiguredDefault { get; private set; }
        public ServerEndpointOrigin SelectedOrigin { get; private set; }
        public bool SelectedSavedEndpoint { get; private set; }
        public int SavedDefaultVersion { get; private set; }
        public int CurrentDefaultVersion { get { return ServerEndpointPolicy.CurrentDefaultVersion; } }
        public ServerEndpointMigrationPlan Plan { get; private set; }

        internal ServerEndpointResolution(string endpoint, string configured, ServerEndpointOrigin origin,
            bool selectedSaved, int version, ServerEndpointMigrationPlan plan)
        {
            Endpoint = endpoint;
            ConfiguredDefault = configured;
            SelectedOrigin = origin;
            SelectedSavedEndpoint = selectedSaved;
            SavedDefaultVersion = version;
            Plan = plan;
        }
    }

    // Pure policy: no Unity APIs, preferences, storage, network access or token
    // handling. Resolve reports a plan but always preserves a valid saved URL.
    public static class ServerEndpointPolicy
    {
        public const int CurrentDefaultVersion = 1;
        private static readonly string[] HistoricalBuiltInDefaults =
        {
            "http://127.0.0.1:7080",
            "http://[240e:460:8064:36a3:1031:80fe:d3a9:ba1c]:7080",
            "http://[2409:8a38:80a2:dee0:18f3:5ab0:b901:8815]:7080",
            "http://[240e:460:8070:3f2f:7:c2a0:f3c:7051]:7080"
        };

        public static bool TryNormalize(string value, out string normalized)
        {
            normalized = null;
            Uri uri;
            // Keep this contract identical to BusinessClient's original URI
            // check: retain service paths, normalize Uri host/default port and
            // strip only trailing '/'. Do not broaden accepted URL components.
            if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
                !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) return false;
            normalized = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            return true;
        }

        public static string Normalize(string value)
        {
            string normalized;
            if (!TryNormalize(value, out normalized)) throw new ArgumentException("invalid_endpoint", "value");
            return normalized;
        }

        public static bool IsKnownHistoricalBuiltInDefault(string value)
        {
            string normalized;
            if (!TryNormalize(value, out normalized)) return false;
            for (int i = 0; i < HistoricalBuiltInDefaults.Length; i++)
                if (string.Equals(normalized, HistoricalBuiltInDefaults[i], StringComparison.Ordinal)) return true;
            return false;
        }

        public static ServerEndpointResolution Resolve(bool development, string environmentEndpoint, string resourceEndpoint,
            string savedEndpoint, ServerEndpointOrigin savedOrigin, int savedDefaultVersion)
        {
            if ((int)savedOrigin < (int)ServerEndpointOrigin.Unknown || (int)savedOrigin > (int)ServerEndpointOrigin.DevelopmentEnvironment)
                throw new ArgumentOutOfRangeException("savedOrigin");
            if (savedDefaultVersion < 0) throw new ArgumentOutOfRangeException("savedDefaultVersion");

            bool environmentDefault = development && !string.IsNullOrWhiteSpace(environmentEndpoint);
            string configured;
            if (!TryNormalize(environmentDefault ? environmentEndpoint : resourceEndpoint, out configured))
                throw new ArgumentException(environmentDefault ? "invalid_environment_endpoint" : "invalid_resource_endpoint",
                    environmentDefault ? "environmentEndpoint" : "resourceEndpoint");

            // null means absent. A present but empty/invalid saved preference
            // is reported, never silently discarded or replaced with localhost.
            bool hasSaved = savedEndpoint != null;
            string saved = null;
            if (hasSaved && !TryNormalize(savedEndpoint, out saved))
                throw new ArgumentException("invalid_saved_endpoint", "savedEndpoint");
            var plan = new ServerEndpointMigrationPlan(saved, configured, savedOrigin, savedDefaultVersion);
            return new ServerEndpointResolution(hasSaved ? saved : configured, configured,
                hasSaved ? savedOrigin : environmentDefault ? ServerEndpointOrigin.DevelopmentEnvironment : ServerEndpointOrigin.BuiltInDefault,
                hasSaved, savedDefaultVersion, plan);
        }
    }
}
