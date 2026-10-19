using System;
using UnityEngine;
using UnityEngine.UI;
namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private Action<string> spectatorChatSend;
        private Button spectatorChatButton;
        public void BindSpectatorChat(Action<string> send){spectatorChatSend=send;}
        public void SpectatorChatState(bool enabled){if(spectatorChatButton!=null)spectatorChatButton.interactable=enabled;}
        public void ShowSpectatorMessage(string name,string message)
        {
            if(ingestionBanners[0]==null)return;
            ShiftMatchBanners();var banner=ingestionBanners[0];
            banner.Social=true;banner.Chat=true;banner.SocialText=name+"："+message;
            banner.Age=0;banner.Group.alpha=1;SetBannerText(banner);
            TickIngestionBanners(0);
        }
    }
}
