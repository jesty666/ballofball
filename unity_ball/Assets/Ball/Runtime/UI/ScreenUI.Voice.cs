using System;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public enum MatchVoiceButtonState{Unavailable,Ready,Permission,Recording,Encoding,Sending,Claiming,Busy}
    public sealed partial class ScreenUI
    {
        private Button voiceButton;
        private Button gameplaySettingsButton;
        private MatchMicrophoneGraphic voiceIcon,voiceBroadcastIcon;
        private Text voiceCaption,voiceNotice,voiceCountdown;
        private Action voiceClick;
        private int voiceRemainingTenth=-1;
        private MatchVoiceButtonState voiceButtonState;
        public void BindMatchVoice(Action click){voiceClick=click;}
        private void BuildMatchVoice()
        {
            if(rankingPanel!=null)rankingPanel.anchoredPosition=new Vector2(-12,-12);
            if(gameplaySettingsButton!=null)
            {
                gameplaySettingsButton.transform.SetParent(page,false);((RectTransform)gameplaySettingsButton.transform).sizeDelta=new Vector2(36,36);
                Anchor((RectTransform)gameplaySettingsButton.transform,new Vector2(1,1),new Vector2(-34,-31));
            }
            voiceButton=Button(page,"",Vector2.zero,new Vector2(76,76),()=>voiceClick?.Invoke());voiceButton.name="MatchMicrophone";
            Anchor((RectTransform)voiceButton.transform,new Vector2(0,1),new Vector2(75,-96));
            voiceButton.GetComponent<Image>().sprite=CircleSprite();voiceButton.GetComponent<Image>().color=new Color(.05f,.12f,.13f,.8f);
            voiceButton.transition=Selectable.Transition.None;voiceButton.GetComponentInChildren<Text>().text="";
            var icon=new GameObject("MicrophoneIcon",typeof(RectTransform),typeof(MatchMicrophoneGraphic));icon.transform.SetParent(voiceButton.transform,false);
            voiceIcon=icon.GetComponent<MatchMicrophoneGraphic>();voiceIcon.raycastTarget=false;((RectTransform)icon.transform).sizeDelta=new Vector2(48,48);icon.transform.localScale=Vector3.one*1.4f;
            voiceCountdown=Label((RectTransform)voiceButton.transform,"",Vector2.zero,new Vector2(70,70),32,Color.white);
            voiceCountdown.name="MatchVoiceCountdown";voiceCountdown.raycastTarget=false;voiceCountdown.gameObject.SetActive(false);
            voiceCaption=Label(voiceButton.transform,"语音准备中",new Vector2(0,-53),new Vector2(146,24),13,new Color(.65f,.75f,.70f));voiceCaption.name="MatchVoiceCaption";
            voiceCaption.raycastTarget=false;
            var weight=page.Find("Weight") as RectTransform;
            if(weight!=null)weight.anchoredPosition=new Vector2(105,-28);
            if(performance!=null)
            {
                performance.name="MatchFps";performance.rectTransform.sizeDelta=new Vector2(110,30);performance.fontSize=16;performance.alignment=TextAnchor.MiddleRight;
                Anchor(performance.rectTransform,new Vector2(1,1),new Vector2(-447,-28));
            }
            var bubble=Box(page,"MatchVoiceNotice",Vector2.zero,new Vector2(300,108),Color.clear);
            Anchor(bubble,new Vector2(.5f,1),new Vector2(0,-104));bubble.GetComponent<Image>().raycastTarget=false;
            SettingsPanel.Round(bubble.GetComponent<Image>());
            var broadcast=new GameObject("MatchVoiceBroadcastIcon",typeof(RectTransform),typeof(MatchMicrophoneGraphic));broadcast.transform.SetParent(bubble,false);
            voiceBroadcastIcon=broadcast.GetComponent<MatchMicrophoneGraphic>();voiceBroadcastIcon.raycastTarget=false;voiceBroadcastIcon.color=new Color(.55f,1f,.25f);
            ((RectTransform)broadcast.transform).sizeDelta=new Vector2(68,68);broadcast.transform.localScale=Vector3.one*1.8f;
            voiceNotice=Label(bubble,"",new Vector2(0,-56),new Vector2(278,30),21,Color.white);voiceNotice.name="MatchVoiceBroadcastText";voiceNotice.supportRichText=false;voiceNotice.raycastTarget=false;
            voiceNotice.resizeTextForBestFit=true;voiceNotice.resizeTextMinSize=16;voiceNotice.resizeTextMaxSize=21;bubble.gameObject.SetActive(false);
            voiceButtonState=(MatchVoiceButtonState)(-1);UpdateMatchVoice(MatchVoiceButtonState.Unavailable,0,false);
        }
        public void UpdateMatchVoice(MatchVoiceButtonState state,float remaining,bool spectator)
        {
            if(voiceButton==null)return;
            if(state!=voiceButtonState)
            {
                voiceButtonState=state;voiceRemainingTenth=-1;
                bool recording=state==MatchVoiceButtonState.Recording;
                voiceIcon.gameObject.SetActive(!recording);voiceCountdown.gameObject.SetActive(recording);
                voiceButton.interactable=state==MatchVoiceButtonState.Ready||state==MatchVoiceButtonState.Recording;
                voiceIcon.color=state==MatchVoiceButtonState.Recording?Color.white:state==MatchVoiceButtonState.Ready?new Color(.55f,.97f,.61f):new Color(.48f,.58f,.52f);
                voiceButton.GetComponent<Image>().color=state==MatchVoiceButtonState.Recording?new Color(.82f,.22f,.24f,.95f):new Color(.05f,.12f,.13f,.80f);
                voiceCaption.text=state==MatchVoiceButtonState.Ready?"":state==MatchVoiceButtonState.Permission?"等待麦克风授权":
                    state==MatchVoiceButtonState.Encoding?"正在处理…":state==MatchVoiceButtonState.Sending?"正在发送…":state==MatchVoiceButtonState.Claiming?"正在申请发言…":
                    state==MatchVoiceButtonState.Busy?"":spectator?"观战仅收听":"语音暂不可用";
            }
            if(state==MatchVoiceButtonState.Recording)
            {
                int tenth=Mathf.CeilToInt(remaining*10);if(tenth!=voiceRemainingTenth)
                {
                    voiceRemainingTenth=tenth;voiceCaption.text="再点结束发言";voiceCountdown.text=Mathf.CeilToInt(remaining).ToString();
                    voiceNotice.text="你正在说话（"+Mathf.CeilToInt(remaining)+"）";
                }
            }
            voiceIcon.Progress=state==MatchVoiceButtonState.Recording?1-Mathf.Clamp01(remaining/5):0;
        }
        public void MatchVoiceNotice(string text,bool speaking=false)
        {ShowMatchVoiceNotice(text,speaking,false);}
        public void MatchVoicePlayback(string name)
        {ShowMatchVoiceNotice(name,true,true);}
        private void ShowMatchVoiceNotice(string text,bool speaking,bool playback)
        {
            if(voiceNotice==null)return;
            voiceNotice.text=text??"";voiceNotice.transform.parent.gameObject.SetActive(!string.IsNullOrEmpty(text));
            voiceBroadcastIcon.gameObject.SetActive(speaking);
            float preferredWidth=voiceNotice.preferredWidth;
            float width=Mathf.Clamp(preferredWidth+(playback?88:40),playback?220:180,page.rect.width*.58f);
            var bubble=(RectTransform)voiceNotice.transform.parent;
            bubble.sizeDelta=new Vector2(width,playback?52:speaking?108:42);
            bubble.GetComponent<Image>().color=playback?new Color(.04f,.10f,.12f,.90f):Color.clear;
            var icon=(RectTransform)voiceBroadcastIcon.transform;
            icon.localScale=Vector3.one*(playback?1:1.8f);icon.sizeDelta=playback?new Vector2(30,30):new Vector2(68,68);
            float textWidth=playback?Mathf.Min(preferredWidth,width-88):width-28;
            // Center the icon and its close label together, including short names.
            icon.anchoredPosition=playback?new Vector2(-(44+textWidth)*.5f+15,0):Vector2.zero;
            voiceNotice.rectTransform.sizeDelta=new Vector2(textWidth,30);
            voiceNotice.rectTransform.anchoredPosition=new Vector2(playback?22:0,speaking&&!playback?-56:0);
            voiceNotice.alignment=playback?TextAnchor.MiddleLeft:TextAnchor.MiddleCenter;
            bool visible=!string.IsNullOrEmpty(text);
            if(ingestionArea!=null)ingestionArea.anchoredPosition=new Vector2(0,visible?(speaking&&!playback?-196:-136):-53);
            if(networkHudStatus!=null)networkHudStatus.rectTransform.anchoredPosition=new Vector2(0,visible?(speaking&&!playback?-332:-272):-68);
        }
    }
}
