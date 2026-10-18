using Ball.Network;
using UnityEngine;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private const double BackgroundMatchSeconds=120;
        private readonly AndroidMatchBackground androidMatchBackground=new AndroidMatchBackground();
        private RoomConnection backgroundConnection;

        private void PauseNetworkMatch()
        {
            ClearNetworkInput();
            if(backgroundConnection!=null) return;
            var connection=roomConnection;
            if(Route==AppRoute.Gameplay&&activeRoom!=null&&!reconnecting&&connection!=null&&
                connection.IsConnected&&connection.Failure==null&&connection.Scene.Ready&&
                (Application.platform!=RuntimePlatform.Android||connection.UsesUdp))
            {
                gameplayAudio?.Reset();
                ui.DiscardIngestionBanners();
                // Unity's Android player stops Update in the real background.
                // The native service holds only a bounded process/CPU lease;
                // a separate network worker handles protocol progress, not UI.
                double began=NetworkNowSeconds;
                bool nativeStarted=androidMatchBackground.TryStart((float)BackgroundMatchSeconds);
                double remaining=BackgroundMatchSeconds-(NetworkNowSeconds-began);
                if(nativeStarted&&remaining>0&&connection.StartBackgroundMaintenance(remaining))
                {
                    backgroundConnection=connection;
                    networkReconnectOnResume=false;
                    return;
                }
                androidMatchBackground.Stop();
            }
            SuspendNetworkConnection();
        }

        private void ResumeNetworkMatch()
        {
            var preserved=backgroundConnection;
            backgroundConnection=null;
            // Join the worker before touching Scene/presentation on this thread.
            bool retained=preserved!=null&&preserved.EndBackgroundMaintenance();
            androidMatchBackground.Stop();
            if(preserved!=null&&ReferenceEquals(preserved,roomConnection))
            {
                if(retained&&preserved.Failure==null&&Route==AppRoute.Gameplay&&activeRoom!=null)
                {
                    input.Clear(); networkPrediction.Reset(); gameplayAudio?.Reset();
                    BindNetworkPresentation(preserved);
                    PlayerIdentity.SetNetworkNames(preserved.Scene.Names);
                    // Resume from the latest authority, never interpolate a
                    // minute of missed motion or replay accumulated effects.
                    if(worldRenderer!=null) worldRenderer.Dispose();
                    worldRenderer=new WorldRenderer();worldRenderer.CullFood=!fullFood;
                    displayedState=displayedTick=displayedBaseline=displayedSubscription=0;
                    sceneArrivedAt=Time.realtimeSinceStartup;interpolationSpan=Ball.Domain.MatchConfig.Step;
                    ui.DiscardIngestionBanners();clock.Reset();
                    networkReconnectOnResume=false;
                    ui.ClearNetworkHudMessage(ScreenUI.NetworkHudSource.Synchronization);
                    return;
                }
                preserved.Dispose();roomConnection=null;
                networkReconnectOnResume=Route==AppRoute.Gameplay&&activeRoom!=null;
            }
            if(networkReconnectOnResume&&Route==AppRoute.Gameplay&&activeRoom!=null&&!reconnecting)
            { networkReconnectOnResume=false;ReconnectNetworkRoom(); }
        }

        private void StopBackgroundMatch()
        {
            var connection=backgroundConnection;
            backgroundConnection=null;
            connection?.EndBackgroundMaintenance();
            androidMatchBackground.Stop();
        }
    }
}
