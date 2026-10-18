using System;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private bool avatarSaving;
        private async void SaveProfileAvatar(int skinId)
        {
            if(avatarSaving||currentProfile==null||!currentProfile.isSelf||business==null||!business.LoggedIn)return;
            var client=business;int generation=networkPageGeneration;avatarSaving=true;ui.AvatarSaveState(true);
            try
            {
                var updated=await client.SaveAvatar(skinId,networkLifetime.Token);
                if(client!=business||!NetworkCurrent(generation))return;
                currentProfile.avatarSkinId=updated.avatarSkinId;
                client.Session.account.avatarSkinId=updated.avatarSkinId;
                if(communityOverview!=null)communityOverview.avatarSkinId=updated.avatarSkinId;
                ui.AvatarSaved(currentProfile);nextCommunityPoll=0;
            }
            catch(Exception)
            {if(client==business&&NetworkCurrent(generation))ui.AvatarSaveState(false,"头像暂未保存成功，请重试");}
            finally{avatarSaving=false;}
        }
    }
}
