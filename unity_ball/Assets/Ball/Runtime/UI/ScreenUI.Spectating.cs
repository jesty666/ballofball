using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private UnityAction homeSpectating;
        private readonly RectTransform[] spectatingCards=new RectTransform[4];
        private readonly Image[] spectatingAvatars=new Image[4];
        private readonly Text[] spectatingNames=new Text[4],spectatingRanks=new Text[4],spectatingModes=new Text[4],spectatingViewers=new Text[4];
        private readonly int[] spectatingAvatarIds=new int[4];
        private SpectatingPlayerDto[] spectatingPlayers=Array.Empty<SpectatingPlayerDto>();
        private Action<SpectatingPlayerDto> spectatingProfile,spectatingWatch;
        private Text spectatingEmpty,spectatingPage;
        private Button spectatingNext;
        public void BindHomeSpectating(UnityAction open){homeSpectating=open;}
        private void AddHomeSpectating()
        {
            var button=HomeButton(homeLayout,"观战大厅",1396,50,52,52,()=>{SaveHomeName();homeSpectating?.Invoke();},Color.clear);
            homeFit.Place(button.GetComponent<RectTransform>(),new Vector2(1396,-50),1,0);
            button.GetComponentInChildren<Text>().gameObject.SetActive(false);
            var icon=new GameObject("HomeSpectatingIcon",typeof(RectTransform),typeof(TelevisionGraphic));icon.transform.SetParent(button.transform,false);
            icon.GetComponent<RectTransform>().sizeDelta=new Vector2(38,38);icon.GetComponent<TelevisionGraphic>().color=HomeInk;
            icon.GetComponent<TelevisionGraphic>().raycastTarget=false;
        }
        public void NetworkSpectating(SpectatingDto data,string mode,Action<string> filter,Action<SpectatingPlayerDto> profile,
            Action<SpectatingPlayerDto> watch,UnityAction next,UnityAction back)
        {
            NetworkPage("观战大厅","发现正在进行的对局",back);
            spectatingProfile=profile;spectatingWatch=watch;
            string[] modes={"all","free","teams"},labels={"全部","自由模式","团战模式"};
            for(int i=0;i<modes.Length;i++)
            {
                string selected=modes[i];var tab=NetworkButton(networkLayout,labels[i],new Vector2(-477+i*174,202),new Vector2(162,46),()=>filter?.Invoke(selected),mode==selected);
                tab.name="SpectatingFilter_"+selected;
            }
            for(int i=0;i<4;i++)
            {
                int slot=i;
                var card=Box(networkLayout,"SpectatingCard"+i,new Vector2(-420+i*280,-38),new Vector2(256,420),new Color(.83f,.94f,.76f,.96f));
                SettingsPanel.Round(card.GetComponent<Image>());spectatingCards[i]=card;
                var detail=card.gameObject.AddComponent<Button>();detail.targetGraphic=card.GetComponent<Image>();
                detail.onClick.AddListener(()=>{if(slot<spectatingPlayers.Length)spectatingProfile?.Invoke(spectatingPlayers[slot]);});
                var ring=Box(card,"AvatarRing",new Vector2(0,104),new Vector2(140,140),new Color(.98f,1f,.85f));
                ring.GetComponent<Image>().sprite=CircleSprite();ring.GetComponent<Image>().raycastTarget=false;
                spectatingAvatars[i]=HomeBall(card,"SpectatingAvatar"+i,0,104,128);spectatingAvatars[i].raycastTarget=false;spectatingAvatarIds[i]=-1;
                spectatingNames[i]=NetworkText(card,"",new Vector2(0,20),new Vector2(232,42),25);
                spectatingNames[i].supportRichText=false;spectatingNames[i].resizeTextForBestFit=true;spectatingNames[i].resizeTextMinSize=16;spectatingNames[i].resizeTextMaxSize=25;
                spectatingRanks[i]=NetworkText(card,"",new Vector2(0,-19),new Vector2(232,30),18,NetworkMuted);
                RankBadge.Attach(spectatingRanks[i]);
                spectatingModes[i]=NetworkText(card,"",new Vector2(0,-56),new Vector2(232,32),21);
                spectatingViewers[i]=NetworkText(card,"",new Vector2(0,-91),new Vector2(232,32),20,NetworkMuted);
                var play=NetworkButton(card,"观战",new Vector2(0,-153),new Vector2(212,54),()=>{if(slot<spectatingPlayers.Length)spectatingWatch?.Invoke(spectatingPlayers[slot]);},true);
                play.name="SpectatingWatch"+i;
            }
            spectatingEmpty=NetworkText(networkLayout,"",new Vector2(0,-20),new Vector2(1000,116),27,NetworkMuted);spectatingEmpty.name="SpectatingEmpty";
            spectatingNext=NetworkButton(networkLayout,"换一批",new Vector2(0,-286),new Vector2(236,48),next,true);spectatingNext.name="SpectatingNext";
            spectatingPage=NetworkText(networkLayout,"",new Vector2(384,-286),new Vector2(326,38),19,NetworkMuted);spectatingPage.name="SpectatingPagination";
            networkStatus.rectTransform.anchoredPosition=new Vector2(0,-334);networkStatus.rectTransform.sizeDelta=new Vector2(1100,28);networkStatus.fontSize=16;
            UpdateNetworkSpectating(data);
        }
        public void UpdateNetworkSpectating(SpectatingDto data)
        {
            if(spectatingEmpty==null||!spectatingEmpty.gameObject.activeInHierarchy)return;
            spectatingPlayers=data?.players??Array.Empty<SpectatingPlayerDto>();
            for(int i=0;i<4;i++)
            {
                bool shown=i<spectatingPlayers.Length;spectatingCards[i].gameObject.SetActive(shown);if(!shown)continue;
                var player=spectatingPlayers[i];spectatingNames[i].text=string.IsNullOrEmpty(player.username)?player.nickname:player.username;
                spectatingRanks[i].text=player.rankLabel;spectatingModes[i].text=player.mode=="teams"?"团战模式":"自由模式";
                spectatingViewers[i].text=player.spectatorCount+" 人正在观战";
                if(spectatingAvatarIds[i]!=player.avatarSkinId){spectatingAvatarIds[i]=player.avatarSkinId;SetAccountAvatar(spectatingAvatars[i],player.avatarSkinId);}
            }
            spectatingEmpty.text=data==null?"正在寻找精彩对局…":spectatingPlayers.Length==0?"当前没有可观战的对局\n稍后再来看看吧":"";
            spectatingPage.text=data==null||data.total==0?"":(data.offset/4+1)+" / "+Mathf.Max(1,(data.total+3)/4)+" 批  · 共 "+data.total+" 人";
            spectatingNext.interactable=data!=null;
        }
        public void NetworkSpectatingFailed()
        {
            if(spectatingEmpty==null||!spectatingEmpty.gameObject.activeInHierarchy)return;
            if(spectatingPlayers.Length==0)spectatingEmpty.text="暂时无法读取对局\n点击下方重试";
            spectatingNext.interactable=true;NetworkMessage("暂时无法获取观战列表，请稍后重试。");
        }
    }
}
