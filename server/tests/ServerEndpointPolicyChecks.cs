using Ball.Runtime;

public static class ServerEndpointPolicyChecks
{
    private const string Resource = "https://game.example.invalid/service";
    private const string EnvironmentDefault = "http://[2001:db8::80]:17080";
    private const string Historical = "http://[240e:460:8070:3f2f:7:c2a0:f3c:7051]:7080";
    private static int assertions;

    public static void Run()
    {
        assertions = 0;
        Normalization(); Defaults(); SavedSelection(); HistoricalPlans(); InvalidMetadata();
        Console.WriteLine("SERVER_ENDPOINT_POLICY_CHECKS PASS assertions=" + assertions +
            " scope=pure_no_preferences_no_session_migration_no_network");
    }

    private static void Check(bool value, string message)
    { assertions++; if (!value) throw new InvalidOperationException(message); }

    private static void Reject(Action action, string code)
    {
        try { action(); throw new InvalidOperationException("Policy unexpectedly accepted " + code); }
        catch (ArgumentException error) { Check(error.Message.Contains(code, StringComparison.Ordinal), "Policy reported a different failure"); }
    }

    private static void Normalization()
    {
        var cases = new (string Input, string Expected)[]
        {
            (" HTTP://EXAMPLE.COM:80/// ", "http://example.com"),
            ("https://EXAMPLE.COM:443/api/v1///", "https://example.com/api/v1"),
            ("https://EXAMPLE.COM:8443/api/v1/", "https://example.com:8443/api/v1"),
            ("http://[2001:DB8::1]:7080/", "http://[2001:db8::1]:7080"),
            ("https://example.com/service/a%20b/", "https://example.com/service/a%20b"),
            ("http://localhost:7080/", "http://localhost:7080")
        };
        foreach (var item in cases)
        {
            Check(ServerEndpointPolicy.TryNormalize(item.Input, out string normalized), "Valid URL rejected");
            Check(normalized == item.Expected && ServerEndpointPolicy.Normalize(item.Input) == item.Expected,
                "Host/default port/path/trailing slash normalization changed");
            Check(ServerEndpointPolicy.Normalize(normalized) == normalized, "Normalization is not idempotent");
        }
        string?[] invalid = { null, "", " ", "/relative", "ws://example.com", "ftp://example.com",
            "http://user:password@example.com", "https://user@example.com", "https://example.com/?query=1",
            "https://example.com/#fragment", "https://[invalid-ipv6]:7080", "http://example.com:99999" };
        foreach (string? input in invalid)
        {
            Check(!ServerEndpointPolicy.TryNormalize(input!, out string rejected) && rejected is null, "Invalid URL produced a normalized value");
            Reject(() => ServerEndpointPolicy.Normalize(input!), "invalid_endpoint");
        }
        // This is a frozen independent description of the old BusinessClient
        // check, not a call back into the new helper. It protects the handoff.
        foreach (string? input in invalid.Concat(cases.Select(value => value.Input)))
        {
            bool oldAccepted = LegacyBusinessNormalize(input, out string? oldValue);
            bool newAccepted = ServerEndpointPolicy.TryNormalize(input!, out string newValue);
            Check(oldAccepted == newAccepted && oldValue == newValue, "Policy drifted from existing BusinessClient URI semantics");
        }
    }

    private static bool LegacyBusinessNormalize(string? endpoint, out string? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) return false;
        value = uri.GetLeftPart(UriPartial.Path).TrimEnd('/'); return true;
    }

    private static ServerEndpointResolution Resolve(bool development = false, string? environment = null, string? resource = Resource,
        string? saved = null, ServerEndpointOrigin origin = ServerEndpointOrigin.Unknown, int version = 0)
        => ServerEndpointPolicy.Resolve(development, environment!, resource!, saved!, origin, version);

    private static void Defaults()
    {
        foreach (string? ignored in new[] { EnvironmentDefault, "not-a-url", null, " " })
        {
            var release = Resolve(environment: ignored);
            Check(release.Endpoint == Resource && release.ConfiguredDefault == Resource && !release.SelectedSavedEndpoint &&
                release.SelectedOrigin == ServerEndpointOrigin.BuiltInDefault, "Release did not use the bundled resource exclusively");
        }
        var development = Resolve(true, EnvironmentDefault);
        Check(development.Endpoint == EnvironmentDefault && development.SelectedOrigin == ServerEndpointOrigin.DevelopmentEnvironment,
            "Development override was ignored");
        Check(Resolve(true, " ").Endpoint == Resource && Resolve(true).Endpoint == Resource, "Absent development override did not use resource");
        Check(Resolve(true, EnvironmentDefault, resource: null).Endpoint == EnvironmentDefault, "Valid DEV override unexpectedly requires inactive resource");
        Reject(() => Resolve(environment: EnvironmentDefault, resource: null), "invalid_resource_endpoint");
        Reject(() => Resolve(resource: " "), "invalid_resource_endpoint");
        Reject(() => Resolve(resource: "https://user@example.com"), "invalid_resource_endpoint");
        Reject(() => Resolve(true, "bad-url"), "invalid_environment_endpoint");
        Check(Resolve(resource: "http://127.0.0.1:7080").Endpoint == "http://127.0.0.1:7080", "Explicit local configuration should remain valid");
    }

    private static void SavedSelection()
    {
        foreach (var origin in new[] { ServerEndpointOrigin.Unknown, ServerEndpointOrigin.Custom, ServerEndpointOrigin.BuiltInDefault })
        foreach (bool development in new[] { false, true })
        {
            var result = Resolve(development, EnvironmentDefault, saved: " HTTPS://CUSTOM.EXAMPLE:443/my-service/// ", origin: origin);
            Check(result.Endpoint == "https://custom.example/my-service" && result.SelectedSavedEndpoint && result.SelectedOrigin == origin,
                "A saved endpoint or its provenance was overwritten");
            Check(result.ConfiguredDefault == (development ? EnvironmentDefault : Resource), "Saved selection discarded the configured default plan");
            Check(!result.Plan.DefaultChangeCandidate && !result.Plan.CanMigrateSession, "Arbitrary saved server became a migration candidate");
        }
        Reject(() => Resolve(saved: ""), "invalid_saved_endpoint");
        Reject(() => Resolve(saved: " "), "invalid_saved_endpoint");
        Reject(() => Resolve(saved: "https://example.com/#bad"), "invalid_saved_endpoint");
        Reject(() => Resolve(saved: "https://user@example.com"), "invalid_saved_endpoint");
    }

    private static void HistoricalPlans()
    {
        foreach (string historical in new[] { Historical, "http://127.0.0.1:7080",
            "http://[240e:460:8064:36a3:1031:80fe:d3a9:ba1c]:7080", "http://[2409:8a38:80a2:dee0:18f3:5ab0:b901:8815]:7080" })
        {
            Check(ServerEndpointPolicy.IsKnownHistoricalBuiltInDefault(historical + "/"), "Exact historical built-in default was not recognized");
            var result = Resolve(saved: historical, origin: ServerEndpointOrigin.BuiltInDefault);
            Check(result.Endpoint == historical && result.Plan.HistoricalBuiltInMatch && result.Plan.DefaultVersionChanged &&
                result.Plan.DefaultChangeCandidate && result.Plan.RequiresDeploymentIdentityVerification && !result.Plan.CanMigrateSession,
                "Historical default did not produce a verification-only plan while preserving selection");
            foreach (var origin in new[] { ServerEndpointOrigin.Unknown, ServerEndpointOrigin.Custom })
            {
                var retained = Resolve(saved: historical, origin: origin);
                Check(retained.Endpoint == historical && retained.Plan.HistoricalBuiltInMatch && !retained.Plan.DefaultChangeCandidate &&
                    !retained.Plan.CanMigrateSession && retained.SelectedOrigin == origin, "Unknown/custom provenance was silently reclassified or migrated");
            }
        }
        foreach (string unrelated in new[] { Historical + "/different-service", Historical.Replace(":7080", ":17080"),
            Historical.Replace("http:", "https:"), "http://localhost:7080", "http://127.0.0.2:7080", EnvironmentDefault })
            Check(!ServerEndpointPolicy.IsKnownHistoricalBuiltInDefault(unrelated), "Historical matching was broader than an exact endpoint alias");
        var current = Resolve(resource: Historical, saved: Historical, origin: ServerEndpointOrigin.BuiltInDefault);
        Check(!current.Plan.DefaultChangeCandidate && !current.Plan.RequiresDeploymentIdentityVerification, "Unchanged URL requested migration");
        foreach (int version in new[] { ServerEndpointPolicy.CurrentDefaultVersion, ServerEndpointPolicy.CurrentDefaultVersion + 1 })
        {
            var retained = Resolve(saved: Historical, origin: ServerEndpointOrigin.BuiltInDefault, version: version);
            Check(!retained.Plan.DefaultVersionChanged && !retained.Plan.DefaultChangeCandidate && retained.SavedDefaultVersion == version &&
                retained.CurrentDefaultVersion == 1 && retained.Endpoint == Historical, "Current/future preference version was downgraded or migrated");
        }
        var absent = Resolve();
        Check(absent.Plan.SavedEndpoint is null && !absent.Plan.HistoricalBuiltInMatch && !absent.Plan.DefaultVersionChanged &&
            !absent.Plan.DefaultChangeCandidate && !absent.Plan.CanMigrateSession, "Absent saved state created a migration plan");
    }

    private static void InvalidMetadata()
    {
        Reject(() => Resolve(origin: (ServerEndpointOrigin)(-1)), "savedOrigin");
        Reject(() => Resolve(origin: (ServerEndpointOrigin)99), "savedOrigin");
        Reject(() => Resolve(version: -1), "savedDefaultVersion");
        try { ServerEndpointPolicy.Normalize("https://fixture-user:fixture-password@example.com"); }
        catch (ArgumentException error)
        { Check(!error.Message.Contains("fixture-password", StringComparison.Ordinal), "Failure disclosed the original endpoint"); }
    }
}
