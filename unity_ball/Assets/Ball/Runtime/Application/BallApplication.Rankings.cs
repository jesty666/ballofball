using System;
using UnityEngine.Events;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private bool networkRankingsVisible,rankingsLoading;
        private int rankingsOffset;

        private void OpenNetworkRankings()
        {rankingsOffset=0;ShowNetworkRankings();}
        private void ShowNetworkRankings()
        {
            if(business==null||!business.LoggedIn) {ShowNetworkAuth(false);ui.NetworkMessage("登录后查看全服排行榜");return;}
            NewNetworkPage();ReleaseMatch();Route=AppRoute.Home;networkRankingsVisible=true;rankingsLoading=false;
            ui.NetworkRankings(null,OpenRankingProfile,PageNetworkRankings,RefreshNetworkRankings,ShowHome,business.Session.account.id);
            RefreshNetworkRankings();
        }
        private void PageNetworkRankings(int offset)
        {if(rankingsLoading)return;rankingsOffset=Math.Max(0,offset);RefreshNetworkRankings();}
        private async void RefreshNetworkRankings()
        {
            if(rankingsLoading||!networkRankingsVisible||business==null||!business.LoggedIn) return;
            int generation=networkPageGeneration,offset=rankingsOffset;var client=business;rankingsLoading=true;
            try
            {
                var data=await client.Rankings(offset,networkLifetime.Token);
                if(NetworkCurrent(generation)&&networkRankingsVisible&&client==business&&offset==rankingsOffset)
                    ui.UpdateNetworkRankings(data);
            }
            catch(Exception error)
            {if(NetworkCurrent(generation)&&networkRankingsVisible) ui.NetworkMessage("排行榜读取失败："+error.Message);}
            finally {if(NetworkCurrent(generation)) rankingsLoading=false;}
        }
        private void OpenRankingProfile(GlobalRankingPlayerDto player)
        {if(player!=null&&!string.IsNullOrEmpty(player.accountId)) OpenNetworkProfile(player.accountId,ShowNetworkRankings);}
        private void ShowOnlinePlayerProfile(OnlinePlayerDto player)
        {if(player!=null&&!string.IsNullOrEmpty(player.accountId)) OpenNetworkProfile(player.accountId,()=>ShowNetworkLobby(true));}
    }
}
