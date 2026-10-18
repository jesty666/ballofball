using System;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private bool networkSpectatingVisible,spectatingLoading,spectatingAuthPending;
        private string spectatingMode="all";
        private int spectatingOffset,spectatingTotal;
        private float nextSpectatingPoll;
        private void OpenNetworkSpectating(){spectatingMode="all";spectatingOffset=0;ShowNetworkSpectating();}
        private void ShowNetworkSpectating()
        {
            if(business==null||!business.LoggedIn){spectatingAuthPending=true;ShowNetworkAuth(false);ui.NetworkMessage("登录后查看精彩对局");return;}
            NewNetworkPage();ReleaseMatch();Route=AppRoute.Home;networkSpectatingVisible=true;spectatingLoading=false;
            ui.NetworkSpectating(null,spectatingMode,ChangeSpectatingMode,OpenSpectatingProfile,WatchSpectatingPlayer,NextSpectatingBatch,ShowHome);
            RefreshNetworkSpectating();
        }
        private void ChangeSpectatingMode(string mode)
        {if(mode!="all"&&mode!="free"&&mode!="teams")return;spectatingMode=mode;spectatingOffset=0;ShowNetworkSpectating();}
        private void NextSpectatingBatch()
        {if(spectatingLoading)return;spectatingOffset=spectatingOffset+4>=spectatingTotal?0:spectatingOffset+4;RefreshNetworkSpectating();}
        private async void RefreshNetworkSpectating()
        {
            if(spectatingLoading||!networkSpectatingVisible||business==null||!business.LoggedIn)return;
            int generation=networkPageGeneration;var client=business;string mode=spectatingMode;int offset=spectatingOffset;spectatingLoading=true;
            try
            {
                var data=await client.Spectating(mode,offset,networkLifetime.Token);
                if(!NetworkCurrent(generation)||!networkSpectatingVisible||client!=business)return;
                spectatingOffset=data.offset;spectatingTotal=data.total;ui.NetworkMessage("");ui.UpdateNetworkSpectating(data);
            }
            catch(OperationCanceledException){}
            catch(Exception){if(NetworkCurrent(generation)&&networkSpectatingVisible)ui.NetworkSpectatingFailed();}
            finally{if(NetworkCurrent(generation)){spectatingLoading=false;nextSpectatingPoll=UnityEngine.Time.realtimeSinceStartup+5;}}
        }
        private void OpenSpectatingProfile(SpectatingPlayerDto player)
        {if(player!=null)OpenNetworkProfile(player.accountId,ShowNetworkSpectating);}
        private void WatchSpectatingPlayer(SpectatingPlayerDto player)
        {if(player!=null)WatchSelectedGame(player.accountId);}
    }
}
