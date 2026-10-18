using System;
using UnityEngine;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private IBusinessSessionStore applicationSessionStore;
        private string endpointStartupNotice;
        private bool CanPersistNetworkPreferences
        {
            get
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (NormalGameplaySmoke.Requested) return false;
#endif
                return networkPersistenceEnabled;
            }
        }

        private IBusinessSessionStore ApplicationSessionStore()
        {
            if (!networkPersistenceEnabled) return null;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (NormalGameplaySmoke.Requested) return NormalGameplaySmoke.SessionStore;
#endif
            return applicationSessionStore ?? (applicationSessionStore = BusinessSessionStore.CreateDefault());
        }

        private void ConfigurePersistedServerEndpoint()
        {
            if (!CanPersistNetworkPreferences) return;
            string saved = PlayerPrefs.HasKey("network.endpoint") ? PlayerPrefs.GetString("network.endpoint") : null;
            int value = PlayerPrefs.GetInt("network.endpoint.origin", 0);
            var origin = value >= 0 && value <= 3 ? (ServerEndpointOrigin)value : ServerEndpointOrigin.Unknown;
            ServerEndpointResolution choice;
            try { choice = DevelopmentServer.Resolve(saved, origin, Math.Max(0, PlayerPrefs.GetInt("network.endpoint.defaultVersion", 0))); }
            catch (ArgumentException)
            {
                endpointStartupNotice = "保存的服务器地址无效，请在账号中重新设置";
                return; // Keep the preference untouched and the valid packaged default in memory.
            }
            businessEndpoint = choice.Endpoint;
            if (!choice.SelectedSavedEndpoint || origin == ServerEndpointOrigin.Custom ||
                !DevelopmentServer.IsTrustedPreviousEndpoint(choice.Endpoint, choice.ConfiguredDefault)) return;

            // Aliases come from this deployment's verified publication history,
            // never arbitrary redirects or a guessed IPv6/port match.
            var copied = BusinessSessionStore.CopyTrustedAlias(ApplicationSessionStore(), choice.Endpoint, choice.ConfiguredDefault);
            businessEndpoint = choice.ConfiguredDefault;
            if (copied == TrustedAliasCopyResult.StorageUnavailable)
            {
                endpointStartupNotice = "服务器地址已更新，保存的登录暂未迁移，可重新登录";
                return; // Retain the old preference/session so a later launch can retry.
            }
            PlayerPrefs.SetString("network.endpoint.previous", choice.Endpoint);
            SaveEndpointPreference(ServerEndpointOrigin.BuiltInDefault);
            PlayerPrefs.Save();
        }

        private void SaveEndpointPreference(ServerEndpointOrigin origin)
        {
            PlayerPrefs.SetString("network.endpoint", businessEndpoint);
            PlayerPrefs.SetInt("network.endpoint.origin", (int)origin);
            PlayerPrefs.SetInt("network.endpoint.defaultVersion", ServerEndpointPolicy.CurrentDefaultVersion);
        }

        private void SaveNetworkLoginPreferences(string username)
        {
            if (!CanPersistNetworkPreferences) return;
            PlayerPrefs.SetString("network.username", username);
            SaveEndpointPreference(businessEndpoint == DevelopmentServer.Endpoint ? ServerEndpointOrigin.BuiltInDefault : ServerEndpointOrigin.Custom);
            PlayerPrefs.Save();
        }
    }
}
