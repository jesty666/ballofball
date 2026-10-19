using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private sealed class IngestionBanner
        {
            public CanvasGroup Group;
            public Text Label;
            public RectTransform Rect;
            public float PreferredWidth;
            public string Eater,Victim,SocialText;
            public bool Social,Chat;
            public SocialNoticeKind SocialKind;
            public uint Tick,Bodies;
            public int EaterSlot,VictimSlot;
            public float Age;
        }
        private readonly IngestionBanner[] ingestionBanners=new IngestionBanner[3];
        private RectTransform ingestionArea;
        private float ingestionAreaWidth;
        private const float BannerHold=2.2f,BannerFade=.8f;
        private const float SocialHold=6f,SocialFade=1f;
        private const int BannerFontSize=21;
        private const float BannerPadding=20,BannerHeight=38;

        private void ClearIngestionBanners()
        {
            for(int i=0;i<ingestionBanners.Length;i++) ingestionBanners[i]=null;
            ingestionArea=null;ingestionAreaWidth=-1;
        }
        private void BuildIngestionBanners()
        {
            RectTransform area=Box(page,"IngestionBroadcasts",Vector2.zero,new Vector2(0,122),Color.clear);
            ingestionArea=area;
            area.anchorMin=new Vector2(.23f,1);area.anchorMax=new Vector2(.77f,1);
            area.pivot=new Vector2(.5f,1);area.sizeDelta=new Vector2(0,122);area.anchoredPosition=new Vector2(0,-53);
            area.GetComponent<Image>().raycastTarget=false;
            for(int i=0;i<ingestionBanners.Length;i++)
            {
                RectTransform row=Box(area,"IngestionBroadcast"+i,Vector2.zero,new Vector2(0,BannerHeight),new Color(.06f,.13f,.16f,.72f));
                row.anchorMin=row.anchorMax=new Vector2(.5f,1);row.pivot=new Vector2(.5f,1);
                row.anchoredPosition=new Vector2(0,-i*(BannerHeight+4));
                row.GetComponent<Image>().raycastTarget=false;SettingsPanel.Round(row.GetComponent<Image>());
                CanvasGroup group=row.gameObject.AddComponent<CanvasGroup>();group.interactable=false;group.blocksRaycasts=false;group.alpha=0;
                Text text=Label(row,"",Vector2.zero,Vector2.zero,BannerFontSize,new Color(.93f,1f,.96f));
                RectTransform tr=(RectTransform)text.transform;tr.anchorMin=Vector2.zero;tr.anchorMax=Vector2.one;
                tr.offsetMin=new Vector2(BannerPadding,0);tr.offsetMax=new Vector2(-BannerPadding,0);
                text.supportRichText=false;text.resizeTextForBestFit=true;text.resizeTextMinSize=16;text.resizeTextMaxSize=BannerFontSize;
                text.horizontalOverflow=HorizontalWrapMode.Wrap;text.verticalOverflow=VerticalWrapMode.Truncate;
                ingestionBanners[i]=new IngestionBanner { Group=group,Label=text,Rect=row,Age=BannerHold+BannerFade };
            }
        }
        public void ObserveMatchFeedback(ReplicatedScene scene)
        {
            MatchIngestionNotice notice;
            while(scene.Feedback.TryDequeue(out notice))
            {
                // A stalled/returning client never drains a backlog of old
                // combat notifications over the restored live match.
                if(scene.ServerTick>notice.Tick+75) continue;
                ShowIngestion(notice.EaterName,notice.VictimName,notice.Tick,notice.Bodies,notice.EaterSlot,notice.VictimSlot);
            }
            MatchSocialNotice social;
            while(scene.Feedback.TryDequeueSocial(out social))
            {
                if(scene.ServerTick>social.Tick+75)continue;
                ShowSocialNotice(social.ActorName,social.Kind);
            }
        }
        public void DiscardIngestionBanners()
        {
            foreach(var banner in ingestionBanners)
            {
                if(banner==null||banner.Group==null) continue;
                banner.Age=12;banner.Group.alpha=0;
            }
        }
        public void ShowIngestion(string eater,string victim,uint tick,uint bodies=1,int eaterSlot=-1,int victimSlot=-1)
        {
            if(!AppearanceSettings.ShowIngestionBanners||ingestionBanners[0]==null) return;
            foreach(var banner in ingestionBanners)
                if(!banner.Social&&banner.Age<BannerHold+BannerFade&&banner.Eater==eater&&banner.Victim==victim&&banner.EaterSlot==eaterSlot&&
                    banner.VictimSlot==victimSlot&&tick>=banner.Tick&&tick-banner.Tick<=15)
                {
                    banner.Tick=tick;banner.Bodies+=bodies;banner.Age=0;banner.Group.alpha=1;SetBannerText(banner);return;
                }
            ShiftMatchBanners();
            var current=ingestionBanners[0];current.Eater=eater;current.Victim=victim;current.Tick=tick;
            current.EaterSlot=eaterSlot;current.VictimSlot=victimSlot;
            current.Social=false;current.Chat=false;current.SocialText=null;current.Bodies=bodies;current.Age=0;current.Group.alpha=1;SetBannerText(current);
        }
        public void ShowSocialNotice(string name,SocialNoticeKind kind)
        {
            if(ingestionBanners[0]==null)return;
            ShiftMatchBanners();
            var banner=ingestionBanners[0];banner.Social=true;banner.Chat=false;banner.SocialKind=kind;
            banner.SocialText=name+(kind==SocialNoticeKind.Watching?" 正在偷窥你":" 因你而加入比赛");
            banner.Age=0;banner.Group.alpha=1;SetBannerText(banner);
        }
        private void ShiftMatchBanners()
        {
            for(int i=ingestionBanners.Length-1;i>0;i--)
            {
                var to=ingestionBanners[i];var from=ingestionBanners[i-1];
                to.Eater=from.Eater;to.Victim=from.Victim;to.Tick=from.Tick;to.Bodies=from.Bodies;to.Age=from.Age;
                to.Social=from.Social;to.Chat=from.Chat;to.SocialKind=from.SocialKind;to.SocialText=from.SocialText;to.Rect.GetComponent<Image>().color=from.Rect.GetComponent<Image>().color;
                to.Label.color=from.Label.color;to.EaterSlot=from.EaterSlot;to.VictimSlot=from.VictimSlot;
                to.Label.text=from.Label.text;to.Group.alpha=from.Group.alpha;to.PreferredWidth=from.PreferredWidth;FitIngestionBanner(to);
            }
        }
        private void SetBannerText(IngestionBanner banner)
        {
            banner.Rect.GetComponent<Image>().color=banner.Chat?new Color(.30f,.12f,.55f,.94f):!banner.Social?new Color(.06f,.13f,.16f,.72f):
                banner.SocialKind==SocialNoticeKind.Watching?new Color(.03f,.38f,.66f,.96f):new Color(.66f,.19f,.40f,.96f);
            banner.Label.color=banner.Chat?new Color(1f,.94f,.69f):!banner.Social?new Color(.93f,1f,.96f):
                banner.SocialKind==SocialNoticeKind.Watching?new Color(.72f,1f,1f):new Color(1f,.94f,.62f);
            banner.Label.text=banner.Social?banner.SocialText:banner.Eater+"  吞噬  "+banner.Victim+(banner.Bodies>1?"  ×"+banner.Bodies:"");
            // Measure once at the intended font size, independently of the
            // previous row width/best-fit result. Short notices stay compact.
            var settings=banner.Label.GetGenerationSettings(Vector2.zero);
            settings.resizeTextForBestFit=false;settings.horizontalOverflow=HorizontalWrapMode.Overflow;
            settings.verticalOverflow=VerticalWrapMode.Overflow;
            banner.PreferredWidth=banner.Label.cachedTextGeneratorForLayout.GetPreferredWidth(banner.Label.text,settings)/banner.Label.pixelsPerUnit+BannerPadding*2;
            FitIngestionBanner(banner);
        }
        private void FitIngestionBanner(IngestionBanner banner)
        {
            if(ingestionArea==null) return;
            float width=Mathf.Min(Mathf.Max(1,ingestionArea.rect.width),Mathf.Max(96,Mathf.Ceil(banner.PreferredWidth)));
            float height=BannerHeight;
            if(banner.Chat)
            {
                var settings=banner.Label.GetGenerationSettings(new Vector2(Mathf.Max(1,width-BannerPadding*2),0));
                settings.resizeTextForBestFit=false;settings.horizontalOverflow=HorizontalWrapMode.Wrap;settings.verticalOverflow=VerticalWrapMode.Overflow;
                height=Mathf.Max(BannerHeight,banner.Label.cachedTextGeneratorForLayout.GetPreferredHeight(banner.Label.text,settings)/banner.Label.pixelsPerUnit+10);
            }
            banner.Rect.sizeDelta=new Vector2(width,height);
        }
        public void TickIngestionBanners(float delta)
        {
            // A rotation, safe-area or aspect-ratio change only requires a
            // new clamp; it does not regenerate every label each frame.
            if(ingestionArea!=null&&!Mathf.Approximately(ingestionAreaWidth,ingestionArea.rect.width))
            {
                ingestionAreaWidth=ingestionArea.rect.width;
                foreach(var banner in ingestionBanners)if(banner!=null)FitIngestionBanner(banner);
            }
            foreach(var banner in ingestionBanners)
            {
                if(banner==null||banner.Group==null) continue;
                if(!banner.Social&&!AppearanceSettings.ShowIngestionBanners)
                {banner.Age=BannerHold+BannerFade;banner.Group.alpha=0;continue;}
                banner.Age+=Mathf.Max(0,delta);
                float hold=banner.Chat?10:banner.Social?SocialHold:BannerHold,fade=banner.Chat?2:banner.Social?SocialFade:BannerFade;
                banner.Group.alpha=banner.Age>=hold+fade?0:1-Mathf.Clamp01((banner.Age-hold)/fade);
            }
            float y=0;
            foreach(var banner in ingestionBanners)
                if(banner!=null&&banner.Rect!=null){banner.Rect.anchoredPosition=new Vector2(0,-y);y+=banner.Rect.sizeDelta.y+4;}
        }
    }
}
