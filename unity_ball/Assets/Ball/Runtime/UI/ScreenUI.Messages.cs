using System;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private Button profileMessageNav;
        private GuestMessagesDto profileMessages;
        private Action<int> profileMessagesLoad;
        private Action<string> profileMessagePost;
        private Action<GuestMessageDto,bool> profileMessageLike;
        private Action<GuestMessageDto> profileMessageDelete;
        private RectTransform messageComposer;
        public void BindProfileMessages(Action<int> load,Action<string> post,Action<GuestMessageDto,bool> like,Action<GuestMessageDto> remove)
        {profileMessagesLoad=load;profileMessagePost=post;profileMessageLike=like;profileMessageDelete=remove;}
        public void UpdateProfileMessages(GuestMessagesDto data)
        {profileMessages=data;if(profileSection==2)DrawProfileContent();}
        private void DrawProfileMessages()
        {
            var ink=new Color(.22f,.35f,.25f);
            var muted=new Color(.45f,.56f,.43f);
            var heading=Box(profileBody,"GuestbookHeading",new Vector2(0,211),new Vector2(930,100),new Color(.98f,1f,.91f,.94f));
            SettingsPanel.Round(heading.GetComponent<Image>());
            var seal=Box(heading,"MessageSeal",new Vector2(-413,0),new Vector2(60,60),new Color(.80f,.91f,.64f));
            seal.GetComponent<Image>().sprite=CircleSprite();
            NetworkText(seal,"言",Vector2.zero,new Vector2(52,52),28,ink);
            var title=NetworkText(heading,"球友留言",new Vector2(-216,17),new Vector2(290,38),30,ink);
            title.alignment=TextAnchor.MiddleLeft;title.fontStyle=FontStyle.Bold;
            NetworkText(heading,"留下一句招呼，下次一起玩球",new Vector2(-176,-22),new Vector2(370,28),18,muted).alignment=TextAnchor.MiddleLeft;
            var count=NetworkText(heading,profileMessages==null?"读取中…":profileMessages.total+" 条留言",new Vector2(156,4),new Vector2(140,32),20,muted);
            var write=NetworkButton(heading,"＋ 写留言",new Vector2(345,0),new Vector2(192,54),()=>OpenMessageComposer("写留言",120,profileMessagePost),true);
            SettingsPanel.Round(write.GetComponent<Image>());
            var viewport=Box(profileBody,"GuestbookViewport",new Vector2(0,-35),new Vector2(930,368),Color.clear);
            viewport.gameObject.AddComponent<RectMask2D>();
            var content=Box(viewport,"GuestbookRows",Vector2.zero,new Vector2(930,0),Color.clear);
            content.anchorMin=content.anchorMax=new Vector2(.5f,1);content.pivot=new Vector2(.5f,1);content.anchoredPosition=Vector2.zero;
            content.GetComponent<Image>().raycastTarget=false;
            var scroll=viewport.gameObject.AddComponent<ScrollRect>();scroll.viewport=viewport;scroll.content=content;scroll.horizontal=false;scroll.movementType=ScrollRect.MovementType.Clamped;
            var rows=profileMessages?.messages??new GuestMessageDto[0];float top=3;
            foreach(var entry in rows)
            {
                var row=Box(content,"GuestbookRow",Vector2.zero,new Vector2(910,122),new Color(.98f,1f,.94f,.97f));
                row.anchorMin=row.anchorMax=new Vector2(.5f,1);SettingsPanel.Round(row.GetComponent<Image>());
                var shadow=row.gameObject.AddComponent<Shadow>();shadow.effectColor=new Color(.26f,.45f,.24f,.10f);shadow.effectDistance=new Vector2(0,-3);
                var text=NetworkText(row,entry.content,Vector2.zero,new Vector2(652,60),22,ink);
                text.alignment=TextAnchor.UpperLeft;text.supportRichText=false;text.horizontalOverflow=HorizontalWrapMode.Wrap;
                float textHeight=Mathf.Max(31,text.preferredHeight+6),rowHeight=Mathf.Max(126,textHeight+88);
                row.sizeDelta=new Vector2(910,rowHeight);row.anchoredPosition=new Vector2(0,-top-rowHeight*.5f);
                float upper=rowHeight*.5f;
                var avatar=Box(row,"AuthorMonogram",new Vector2(-410,upper-37),new Vector2(52,52),entry.isLiked?new Color(.93f,.84f,.66f):new Color(.80f,.90f,.70f));
                avatar.GetComponent<Image>().sprite=CircleSprite();
                string name=string.IsNullOrWhiteSpace(entry.authorName)?"球友":entry.authorName;
                var initial=NetworkText(avatar,System.Globalization.StringInfo.GetNextTextElement(name),Vector2.zero,new Vector2(44,44),25,ink);initial.supportRichText=false;
                var author=NetworkText(row,name,new Vector2(-235,upper-27),new Vector2(270,30),23,ink);
                author.alignment=TextAnchor.MiddleLeft;author.supportRichText=false;author.fontStyle=FontStyle.Bold;
                var username=NetworkText(row,"@"+entry.username,new Vector2(-235,upper-54),new Vector2(270,23),16,muted);
                username.alignment=TextAnchor.MiddleLeft;username.supportRichText=false;
                if(entry.createdAt>0)
                {
                    string date=DateTimeOffset.FromUnixTimeMilliseconds(entry.createdAt).ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm");
                    NetworkText(row,date,new Vector2(192,upper-29),new Vector2(160,26),17,muted).alignment=TextAnchor.MiddleRight;
                }
                text.rectTransform.sizeDelta=new Vector2(652,textHeight);text.rectTransform.anchoredPosition=new Vector2(-44,upper-76-textHeight*.5f);
                var like=NetworkButton(row,(entry.isLiked?"♥ ":"♡ ")+entry.likes,new Vector2(354,upper-34),new Vector2(130,42),()=>profileMessageLike?.Invoke(entry,!entry.isLiked));
                like.GetComponent<Image>().color=entry.isLiked?new Color(1f,.88f,.83f):new Color(.91f,.96f,.85f);
                like.GetComponentInChildren<Text>().color=entry.isLiked?new Color(.71f,.36f,.30f):muted;
                SettingsPanel.Round(like.GetComponent<Image>());
                if(entry.canDelete)
                {
                    var remove=NetworkButton(row,"删除",new Vector2(371,-upper+28),new Vector2(92,34),()=>profileMessageDelete?.Invoke(entry));
                    remove.GetComponent<Image>().color=Color.clear;remove.GetComponentInChildren<Text>().fontSize=17;remove.GetComponentInChildren<Text>().color=muted;
                }
                top+=rowHeight+14;
            }
            content.sizeDelta=new Vector2(930,Mathf.Max(368,top));
            if(rows.Length==0)
            {
                var empty=NetworkText(content,profileMessages==null?"正在读取留言…":"这里还很安静\n写下第一条留言，打个招呼吧",new Vector2(0,-150),new Vector2(800,110),25,muted);
                empty.rectTransform.anchorMin=empty.rectTransform.anchorMax=new Vector2(.5f,1);
            }
            int offset=profileMessages?.offset??0,total=profileMessages?.total??0;
            var footer=Box(profileBody,"GuestbookPagination",new Vector2(0,-253),new Vector2(930,52),new Color(.96f,1f,.88f,.85f));
            SettingsPanel.Round(footer.GetComponent<Image>());
            var prev=NetworkButton(footer,"‹ 上一页",new Vector2(-337,0),new Vector2(170,40),()=>profileMessagesLoad?.Invoke(Mathf.Max(0,offset-6)));
            prev.interactable=offset>0;prev.GetComponent<Image>().color=Color.clear;
            NetworkText(footer,"第 "+(offset/6+1)+" / "+Mathf.Max(1,(total+5)/6)+" 页",Vector2.zero,new Vector2(200,36),19,muted);
            var next=NetworkButton(footer,"下一页 ›",new Vector2(337,0),new Vector2(170,40),()=>profileMessagesLoad?.Invoke(offset+6));
            next.interactable=offset+rows.Length<total;next.GetComponent<Image>().color=Color.clear;
        }
        public void OpenMessageComposer(string title,int limit,Action<string> submit)
        {
            if(messageComposer!=null)return;
            var overlay=Box(page,"MessageComposerOverlay",Vector2.zero,new Vector2(10000,10000),new Color(0,0,0,.55f));messageComposer=overlay;
            var card=Box(overlay,"MessageComposer",Vector2.zero,new Vector2(820,290),new Color(.93f,.99f,.83f));SettingsPanel.Round(card.GetComponent<Image>());
            NetworkText(card,title,new Vector2(0,98),new Vector2(700,44),30,NetworkInk);
            var input=NetworkField(card,"MessageInput","说点什么吧…",new Vector2(0,15),new Vector2(736,72),"",false,limit);
            input.textComponent.supportRichText=false;
            NetworkText(card,"最多 "+limit+" 字",new Vector2(-270,-40),new Vector2(190,28),18,NetworkMuted);
            Action close=()=>{if(overlay!=null){overlay.gameObject.SetActive(false);UnityEngine.Object.Destroy(overlay.gameObject);}messageComposer=null;};
            NetworkButton(card,"取消",new Vector2(-185,-94),new Vector2(270,52),()=>close());
            var send=NetworkButton(card,"发送",new Vector2(185,-94),new Vector2(270,52),()=>{string value=input.text.Trim();if(value.Length==0)return;close();submit?.Invoke(value);},true);
            input.onValueChanged.AddListener(value=>send.interactable=!string.IsNullOrWhiteSpace(value));send.interactable=false;
            input.ActivateInputField();
        }
    }
}
