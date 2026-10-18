using System;
using System.Threading.Tasks;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private bool resumeLookupRunning;
        private double reconnectPausedSeconds, reconnectPauseBegan;

        // Recovery's retry budget counts foreground time. A second trip to
        // the background must not exhaust it while Unity is suspended.
        private double NetworkRecoveryNow
        {
            get
            {
                double now = NetworkNowSeconds;
                return now - reconnectPausedSeconds - (applicationPaused ? now - reconnectPauseBegan : 0);
            }
        }
        private void TrackRecoveryPause(bool paused)
        {
            if (paused == applicationPaused) return;
            if (paused) reconnectPauseBegan = NetworkNowSeconds;
            else reconnectPausedSeconds += Math.Max(0, NetworkNowSeconds - reconnectPauseBegan);
        }

        private async Task OfferUnfinishedNetworkMatch(BusinessClient client)
        {
            if (resumeLookupRunning || client == null || !client.LoggedIn || Route != AppRoute.Home || !ui.HomeVisible) return;
            int generation = networkPageGeneration;
            resumeLookupRunning = true;
            try
            {
                var me = await client.Me(networkLifetime.Token);
                if (client != business || !NetworkCurrent(generation) || Route != AppRoute.Home || !ui.HomeVisible) return;
                if (me.room == null || me.room.state != "running" || string.IsNullOrEmpty(me.room.id)) return;
                var retained = me.room;
                activeRoom = retained;
                networkTeamFlow = retained.matched && me.party != null;
                ui.NetworkResumeMatch(retained, () =>
                {
                    if (client == business && NetworkCurrent(generation)) RetryRetainedNetworkRoom(retained, false);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                // Login already succeeded. Keep the saved session and its
                // membership; Start Game can retry the same account-state read.
            }
            finally { resumeLookupRunning = false; }
        }

        private async void RetryRetainedNetworkRoom(RoomDto room, bool spectator)
        {
            if (room == null) { ShowHome(); return; }
            if (business == null || !business.LoggedIn) { ShowNetworkAuth(false); return; }
            activeRoom = room;
            await EnterNetworkRoom(spectator);
        }

        private void ShowNetworkRecoveryFailure(string message)
        {
            var retained = activeRoom;
            bool spectator = networkSpectator;
            int generation = networkPageGeneration;
            ui.NetworkRoomRecovery(message, () =>
            {
                if (NetworkCurrent(generation)) RetryRetainedNetworkRoom(retained, spectator);
            }, ShowHome);
        }

        private static string NetworkRecoveryMessage(Exception error)
        {
            if (error is BusinessException businessError)
            {
                if (businessError.Status == 401) return "登录状态暂时无法恢复，请返回主页重新登录后再试。";
                if (businessError.Status == 403) return "暂时无法恢复这个对局，请返回主页确认对局状态。";
                if (businessError.Status == 404 || businessError.Message == "room_not_running")
                    return "本局可能已经结束，返回主页后可以重新确认。";
                if (businessError.Message == "baseline_timeout") return "场景同步超时，可以重新连接。";
            }
            return "网络连接暂时中断。可以重试连接，也可以稍后从主页返回上局。";
        }
    }
}
