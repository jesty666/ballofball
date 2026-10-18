using System;
namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private bool seasonAckRunning;
        private async void OpenStarBeanWallet()
        {
            if(business==null||!business.LoggedIn){ShowNetworkAuth(false);return;}
            int generation=networkPageGeneration;var client=business;
            ui.StarBeanWallet(communityOverview?.wallet,id=>AcknowledgeSeasonReward(id,generation));
            try {var data=await client.Wallet(networkLifetime.Token);if(NetworkCurrent(generation)&&client==business)ApplyWallet(data,true);}
            catch(Exception){/* Keep the last confirmed balance; normal refresh can retry. */}
        }
        private void ApplyWallet(WalletDto data,bool dialog=false)
        {
            if(communityOverview!=null)communityOverview.wallet=data;
            if(dialog)ui.UpdateStarBeanWallet(data);else ui.HomeWallet(data);
        }
        private async void AcknowledgeSeasonReward(string id,int generation)
        {
            if(seasonAckRunning||business==null||!business.LoggedIn||!NetworkCurrent(generation))return;
            seasonAckRunning=true;var client=business;
            try {var data=await client.AcknowledgeSeason(id,networkLifetime.Token);if(client==business&&NetworkCurrent(generation))ApplyWallet(data,true);}
            catch(Exception){/* Rewards were already credited; acknowledgement is safely retryable. */}
            finally{seasonAckRunning=false;}
        }
    }
}
