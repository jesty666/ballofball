using System;
using System.Threading.Tasks;
namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private int guestbookOffset;
        private async void LoadProfileMessages(int offset)
        {
            if(currentProfile==null)return;int generation=networkPageGeneration;string owner=currentProfile.accountId;
            try{var data=await business.ProfileMessages(owner,offset,networkLifetime.Token);
                if(NetworkCurrent(generation)&&currentProfile?.accountId==owner){if(data.messages.Length==0&&offset>0){LoadProfileMessages(Math.Max(0,offset-6));return;}guestbookOffset=data.offset;ui.UpdateProfileMessages(data);}}
            catch(Exception error){if(NetworkCurrent(generation))ui.NetworkMessage("留言读取失败："+error.Message);}
        }
        private async void PostProfileMessage(string text){await MutateProfileMessage(()=>business.PostProfileMessage(currentProfile.accountId,text,networkLifetime.Token),true);}
        private async void LikeProfileMessage(GuestMessageDto entry,bool enabled){await MutateProfileMessage(()=>business.LikeProfileMessage(currentProfile.accountId,entry.id,enabled,networkLifetime.Token),false);}
        private async void DeleteProfileMessage(GuestMessageDto entry){await MutateProfileMessage(()=>business.DeleteProfileMessage(currentProfile.accountId,entry.id,networkLifetime.Token),false);}
        private async Task MutateProfileMessage(Func<Task<MessageResultDto>> mutation,bool first)
        {
            if(currentProfile==null||networkOperation)return;int generation=networkPageGeneration;networkOperation=true;
            try{await mutation();if(NetworkCurrent(generation)){networkOperation=false;LoadProfileMessages(first?0:guestbookOffset);}}
            catch(Exception error){if(NetworkCurrent(generation)){networkOperation=false;ui.NetworkMessage(error.Message=="message_cooldown"?"留言间隔为5秒，请稍后再发。":"操作失败，请稍后重试。");}}
        }
    }
}
