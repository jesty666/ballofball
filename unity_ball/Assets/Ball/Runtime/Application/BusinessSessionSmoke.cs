#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Ball.Runtime
{
    // Explicit isolated fixture: no PlayerPrefs, room creation or user-key access.
    public sealed class BusinessSessionSmoke : MonoBehaviour
    {
        [Serializable] private sealed class Report
        {
            public bool passed;
            public string platform, scope, failure;
            public string[] checks;
        }
        private sealed class NamespaceStore : IBusinessSessionStore
        {
            private readonly IBusinessSessionStore inner;
            private readonly string suffix;
            public NamespaceStore(IBusinessSessionStore inner, string suffix) { this.inner = inner; this.suffix = suffix; }
            private string Key(string endpoint) => endpoint + "#session-smoke-" + suffix;
            public bool TryLoad(string endpoint, out SavedBusinessSession value) => inner.TryLoad(Key(endpoint), out value);
            public void Save(string endpoint, SavedBusinessSession value) => inner.Save(Key(endpoint), value);
            public void Delete(string endpoint) => inner.Delete(Key(endpoint));
        }
        private sealed class DeleteFailureStore : IBusinessSessionStore
        {
            private readonly MemoryBusinessSessionStore memory = new MemoryBusinessSessionStore();
            public bool failDelete;
            public bool TryLoad(string endpoint, out SavedBusinessSession value) => memory.TryLoad(endpoint, out value);
            public void Save(string endpoint, SavedBusinessSession value) => memory.Save(endpoint, value);
            public void Delete(string endpoint)
            { if (failDelete) throw new InvalidOperationException("fixture_delete_denied"); memory.Delete(endpoint); }
        }
        private readonly List<BusinessClient> clients = new List<BusinessClient>();
        private readonly List<string> checks = new List<string>();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private NamespaceStore platformStore;
        private string endpoint, normalizedEndpoint, output;
        public static bool Requested
        {
            get
            {
                bool value = Array.IndexOf(Environment.GetCommandLineArgs(), "-ballSessionSmoke") >= 0;
                if (Application.platform == RuntimePlatform.Android)
                    using (var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    using (var activity = unity.GetStatic<AndroidJavaObject>("currentActivity"))
                    using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
                        value = intent.Call<bool>("getBooleanExtra", "ballSessionSmoke", false);
                return value;
            }
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (!Requested) return;
            Application.runInBackground = true;
            new GameObject("BusinessSessionSmoke").AddComponent<BusinessSessionSmoke>();
        }
        private static string Argument(string name, string fallback)
        {
            var args = Environment.GetCommandLineArgs(); int index = Array.IndexOf(args, "-" + name);
            string value = index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
            if (Application.platform == RuntimePlatform.Android)
                using (var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unity.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
                    value = intent.Call<string>("getStringExtra", name);
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
        private static void Check(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); }
        private BusinessClient Client(IBusinessSessionStore store, string address = null)
        { var client = new BusinessClient(this, address ?? endpoint, store); clients.Add(client); return client; }
        private static async Task Canceled(Task action)
        {
            try { await action; throw new InvalidOperationException("Canceled session operation completed"); }
            catch (OperationCanceledException) { }
        }
        private async void Start()
        {
            bool passed = false; string failure = null;
            string run = Guid.NewGuid().ToString("N");
            endpoint = Argument("ballSessionEndpoint", DevelopmentServer.Endpoint);
            output = Argument("ballSessionOutput", Path.Combine(Application.persistentDataPath, "session-smoke-" + run));
            try
            {
                Directory.CreateDirectory(output);
                string username = "session_" + run.Substring(0, 14), password = "Session_" + Guid.NewGuid().ToString("N");
                var memory = new MemoryBusinessSessionStore();
                var first = Client(memory); normalizedEndpoint = first.Endpoint;
                await first.Register(username, "Session Smoke", password, lifetime.Token);
                SavedBusinessSession saved;
                Check(first.LoggedIn && memory.TryLoad(normalizedEndpoint, out saved), "Login did not persist an opted-in session");
                string original = first.Session.refreshToken; first.Dispose();
                Check(memory.TryLoad(normalizedEndpoint, out saved), "Dispose deleted a saved session");
                var ordinary = new BusinessClient(this, endpoint); clients.Add(ordinary);
                Check(!await ordinary.RestoreSavedSession(lifetime.Token), "Ordinary client unexpectedly enabled persistence");
                Check(Client(memory, normalizedEndpoint + "/").Endpoint == normalizedEndpoint,
                    "Equivalent endpoint URLs did not normalize to one storage key");
                var restored = Client(memory);
                Check(await restored.RestoreSavedSession(lifetime.Token) && restored.Session.account.username == username,
                    "A fresh client did not restore without a password");
                Check(memory.TryLoad(normalizedEndpoint, out saved) && saved.refreshToken != original,
                    "Refresh rotation was not saved");
                checks.Add("explicit_memory_login_dispose_restore_rotation");

                var wrongEndpoint = Client(memory, normalizedEndpoint + "/different-service");
                Check(!await wrongEndpoint.RestoreSavedSession(lifetime.Token), "Saved session leaked into another endpoint");
                Check(memory.TryLoad(normalizedEndpoint, out saved), "Endpoint isolation removed the original session");
                checks.Add("endpoint_isolation");

                var expiredStore = new MemoryBusinessSessionStore();
                expiredStore.Save(normalizedEndpoint, new SavedBusinessSession { refreshToken = "expired-fixture", refreshExpiresAt = 1 });
                var expired = Client(expiredStore);
                Check(!await expired.RestoreSavedSession(lifetime.Token) && !expiredStore.TryLoad(normalizedEndpoint, out saved),
                    "Expired refresh token was not removed");
                var invalidStore = new MemoryBusinessSessionStore();
                invalidStore.Save(normalizedEndpoint, new SavedBusinessSession { refreshToken = "invalid-session-smoke-token",
                    refreshExpiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600 });
                var invalid = Client(invalidStore);
                Check(!await invalid.RestoreSavedSession(lifetime.Token) && !invalidStore.TryLoad(normalizedEndpoint, out saved),
                    "Rejected refresh token was not removed");
                checks.Add("expiry_and_server_401_clear");

                var unavailableStore = new MemoryBusinessSessionStore();
                const string unavailableEndpoint = "http://127.0.0.1:1";
                unavailableStore.Save(unavailableEndpoint, new SavedBusinessSession { refreshToken = "offline-fixture",
                    refreshExpiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600 });
                var unavailable = Client(unavailableStore, unavailableEndpoint);
                try { await unavailable.RestoreSavedSession(lifetime.Token); throw new InvalidOperationException("Unavailable endpoint unexpectedly restored"); }
                catch (BusinessException error) { Check(error.Status != 401, "Unavailable endpoint became an authentication failure"); }
                Check(!unavailable.LoggedIn && unavailableStore.TryLoad(unavailableEndpoint, out saved),
                    "Temporary network failure deleted the saved session");
                checks.Add("network_failure_retains_saved_session");

                await restored.Logout(lifetime.Token);
                Check(!restored.LoggedIn && !memory.TryLoad(normalizedEndpoint, out saved), "Logout retained the saved session");
                Check(!await Client(memory).RestoreSavedSession(lifetime.Token), "Logout could be restored");
                checks.Add("logout_clears_restore");

                await Client(memory).Login(username, password, lifetime.Token);
                var concurrent = Client(memory);
                Task<bool> restoring = concurrent.RestoreSavedSession(lifetime.Token);
                await concurrent.Logout(lifetime.Token);
                await Canceled(restoring);
                Check(!concurrent.LoggedIn && !memory.TryLoad(normalizedEndpoint, out saved),
                    "An in-flight restore wrote back after logout");
                checks.Add("restore_logout_generation_guard");

                await Client(memory).Login(username, password, lifetime.Token);
                var canceled = Client(memory);
                using (var cancel = new CancellationTokenSource())
                {
                    Task<bool> restoringCanceled = canceled.RestoreSavedSession(cancel.Token); cancel.Cancel();
                    await Canceled(restoringCanceled);
                }
                Check(!canceled.LoggedIn && memory.TryLoad(normalizedEndpoint, out saved), "Cancellation wrote back or deleted saved credentials");
                var disposed = Client(memory); Task<bool> restoringDisposed = disposed.RestoreSavedSession(lifetime.Token);
                disposed.Dispose(); await Canceled(restoringDisposed);
                Check(!disposed.LoggedIn, "Disposed restore wrote back a session");
                checks.Add("restore_cancellation_dispose_guard");

                var failing = new DeleteFailureStore(); var guarded = new GuardedSessionStore(failing);
                string guardedEndpoint = normalizedEndpoint + "#logout-guard-smoke-" + run;
                try
                {
                    guarded.Save(guardedEndpoint, new SavedBusinessSession { refreshToken = "guard-fixture", refreshExpiresAt = long.MaxValue });
                    failing.failDelete = true;
                    try { guarded.Delete(guardedEndpoint); throw new Exception("Deletion failure fixture did not fail"); }
                    catch (InvalidOperationException) { }
                    Check(!new GuardedSessionStore(failing).TryLoad(guardedEndpoint, out saved),
                        "Delete failure allowed the saved session to restore");
                    guarded.Save(guardedEndpoint, new SavedBusinessSession { refreshToken = "new-explicit-login", refreshExpiresAt = long.MaxValue });
                    Check(guarded.TryLoad(guardedEndpoint, out saved), "Explicit save did not clear the logout guard");
                }
                finally { failing.failDelete = false; guarded.Delete(guardedEndpoint); }
                checks.Add("delete_failure_guard_explicit_login_unblocks");

                // The platform implementation sees an isolated namespace only;
                // all HTTP calls continue to use the actual server endpoint.
                platformStore = new NamespaceStore(BusinessSessionStore.CreateDefault(), run);
                var native = Client(platformStore);
                await native.Login(username, password, lifetime.Token); native.Dispose();
                Check(platformStore.TryLoad(normalizedEndpoint, out saved), "Platform secure storage failed to save/read");
                var nativeRestored = Client(platformStore);
                Check(await nativeRestored.RestoreSavedSession(lifetime.Token) && nativeRestored.Session.account.username == username,
                    "Platform stored session did not restore");
                await nativeRestored.Logout(lifetime.Token);
                Check(!platformStore.TryLoad(normalizedEndpoint, out saved), "Platform secure storage did not delete");
                checks.Add("platform_secure_store_http_restore_delete");
                memory.Delete(normalizedEndpoint);
                passed = true;
            }
            catch (Exception error) { failure = error.GetType().Name + ": " + error.Message; }
            finally
            {
                foreach (var client in clients) client.Dispose();
                if (platformStore != null && normalizedEndpoint != null)
                    try { platformStore.Delete(normalizedEndpoint); } catch (Exception) { }
                var report = new Report { passed = passed, failure = failure, platform = Application.platform.ToString(),
                    scope = "Isolated test account; real HTTP refresh; opt-in memory and isolated platform storage; no user keys, preferences or rooms",
                    checks = checks.ToArray() };
                try { Directory.CreateDirectory(output); File.WriteAllText(Path.Combine(output, "result.json"), JsonUtility.ToJson(report, true)); }
                catch (Exception) { passed = false; }
                if (passed) Debug.Log("BALL_BUSINESS_SESSION_SMOKE PASSED checks=" + checks.Count);
                else Debug.LogError("BALL_BUSINESS_SESSION_SMOKE FAILED " + (failure ?? "report_write_failed"));
                Application.Quit(passed ? 0 : 1);
            }
        }
        private void OnDestroy() { lifetime.Cancel(); foreach (var client in clients) client.Dispose(); }
    }
}
#endif
