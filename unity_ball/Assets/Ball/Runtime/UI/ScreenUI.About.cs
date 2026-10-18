using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        public const string Ipv6TestAddress="https://v6test.ipgg.cn/";
        private Text homeRank,homeFansText,homeFansBadge;
        private Text homeFansView;
        private GameObject homeFansBanner,homeBadgeObject;
        private int dismissedFanCount=-1;
        private RankDto homeCurrentRank;
        private void AddHomeCommunity(UnityAction fans)
        {
            var about=HomeButton(homeLayout,"关于",1468,50,52,52,ShowAbout,Color.clear);
            homeFit.Place(about.GetComponent<RectTransform>(),new Vector2(1468,-50),1,0);
            about.GetComponentInChildren<Text>().text="ⓘ"; about.GetComponentInChildren<Text>().color=HomeInk;
            about.GetComponentInChildren<Text>().fontSize=38;
            // Use a reliable Latin glyph rather than depending on an emoji font.
            about.GetComponentInChildren<Text>().text="i";
            var banner=HomeButton(homeLayout,"新粉丝提醒",86,178,250,44,fans,new Color(.97f,1f,.87f,.98f));
            var bannerRect=banner.GetComponent<RectTransform>();bannerRect.pivot=new Vector2(0,.5f);
            HomeProfileRound(banner.GetComponent<Image>(),22);
            homeFansBanner=banner.gameObject; homeFansText=banner.GetComponentInChildren<Text>();
            homeFansText.name="HomeFansCount";homeFansText.color=HomeInk;homeFansText.fontSize=22;homeFansText.supportRichText=false;
            homeFansText.alignment=TextAnchor.MiddleLeft;homeFansText.rectTransform.pivot=new Vector2(0,.5f);
            Anchor(homeFansText.rectTransform,new Vector2(0,.5f),new Vector2(32,0));
            var dot=Box(banner.transform,"HomeFansDot",new Vector2(19,0),new Vector2(6,6),HomeGreen);
            Anchor(dot,new Vector2(0,.5f),new Vector2(19,0));dot.GetComponent<Image>().sprite=CircleSprite();dot.GetComponent<Image>().raycastTarget=false;
            homeFansView=Label(banner.transform,"查看",Vector2.zero,new Vector2(44,32),20,new Color(.29f,.53f,.22f));
            homeFansView.name="HomeFansView";homeFansView.fontStyle=FontStyle.Bold;homeFansView.rectTransform.pivot=new Vector2(0,.5f);
            var close=HomeButton(banner.transform,"关闭新粉丝提醒",0,0,44,44,()=> { dismissedFanCount=homeUnreadFans; homeFansBanner.SetActive(false); },Color.clear);
            Anchor(close.GetComponent<RectTransform>(),new Vector2(1,.5f),new Vector2(-22,0));
            close.GetComponentInChildren<Text>().gameObject.SetActive(false);
            HomeImage(close.transform,"Close","settings_close",0,0,14,14,new Color(.48f,.60f,.39f),false);
            var badge=HomeBox(homeLayout,"HomeRelationsBadge",607,716,38,38,new Color(.96f,.25f,.36f));
            homeFit.Place(badge,new Vector2(607,-716),.5f,0);
            badge.GetComponent<Image>().sprite=CircleSprite();badge.GetComponent<Image>().raycastTarget=true;
            var badgeButton=badge.gameObject.AddComponent<Button>();badgeButton.targetGraphic=badge.GetComponent<Image>();if(fans!=null) badgeButton.onClick.AddListener(fans);
            homeBadgeObject=badge.gameObject;homeFansBadge=HomeText(badge,"",0,0,36,36,20,Color.white);
            homeFansBadge.resizeTextForBestFit=true;homeFansBadge.resizeTextMinSize=14;homeFansBadge.resizeTextMaxSize=20;
            HomeCommunity(null,0);
        }
        private int homeUnreadFans;
        public void HomeCommunity(RankDto rank,int unread)
        {
            homeUnreadFans=Mathf.Max(0,unread);
            if(homeUnreadFans==0) dismissedFanCount=-1;
            homeCurrentRank=rank;
            if(homeRank!=null&&homeRank.gameObject.activeInHierarchy&&rank!=null&&!string.IsNullOrEmpty(rank.label))
            { homeRank.text=rank.rulesVersion>=2?rank.label:rank.label+" · "+rank.points+" 分";homeRankBadge?.SetRank(rank,homeRank.text);FitHomeProfile(); }
            if(homeFansText!=null) {homeFansText.text=homeUnreadFans+" 位新粉丝";FitHomeFansNotice();}
            if(homeFansBanner!=null) homeFansBanner.SetActive(homeUnreadFans>0&&dismissedFanCount!=homeUnreadFans);
            if(homeBadgeObject!=null) { homeBadgeObject.SetActive(homeUnreadFans>0);homeBadgeObject.transform.SetAsLastSibling(); }
            if(homeFansBadge!=null) homeFansBadge.text=homeUnreadFans>99?"99+":homeUnreadFans.ToString();
        }
        private void FitHomeFansNotice()
        {
            if(homeFansBanner==null||homeFansText==null||homeFansView==null)return;
            float countWidth=Mathf.Ceil(HomeTextWidth(homeFansText,22))+2,viewWidth=Mathf.Ceil(HomeTextWidth(homeFansView,20))+2;
            homeFansBanner.GetComponent<RectTransform>().sizeDelta=new Vector2(102+countWidth+viewWidth,44);
            homeFansText.rectTransform.sizeDelta=new Vector2(countWidth,34);
            homeFansView.rectTransform.sizeDelta=new Vector2(viewWidth,32);
            Anchor(homeFansView.rectTransform,new Vector2(0,.5f),new Vector2(46+countWidth,0));
        }
        public void ShowAbout()
        {
            var panel=HomeModal("关于",650,1010);
            var warning=Label(panel,"<b><color=#D8552D>重要：本版本需要支持 IPv6 的网络</color></b>",new Vector2(0,195),new Vector2(920,54),30,HomeInk);
            warning.name="AboutIpv6Requirement";
            Label(panel,"当前服务器仅提供公网 IPv6 连接。请先确认手机的 Wi-Fi 或移动网络能够访问 IPv6，\n不支持 IPv6 的网络将无法登录、匹配或进入对局。",new Vector2(0,135),new Vector2(900,76),23,HomeInk);
            var copy=Button(panel,"复制 IPv6 检测地址",new Vector2(-194,62),new Vector2(390,54),()=>{ GUIUtility.systemCopyBuffer=Ipv6TestAddress; warning.text="<b><color=#D8552D>IPv6 检测地址已复制，请在浏览器中检测</color></b>"; },true);
            copy.name="CopyIpv6TestAddress";
            Button(panel,"打开检测网页",new Vector2(236,62),new Vector2(330,54),()=>Application.OpenURL(Ipv6TestAddress));
            Label(panel,Ipv6TestAddress,new Vector2(0,17),new Vector2(900,34),21,HomeInk);
            var description=Label(panel,"球球大作战 · AI 自制精简版\n\n这是由 AI 辅助开发的非官方自制作品。\n围绕吞噬成长、分身、吐球与多人协作，探索轻量的联机体验。\n当前提供自由匹配、五人团战、好友互关、对局记录与星级段位。\n\n界面布局与部分 UI 素材借鉴原作官方风格，素材权利归原权利人。\n本项目与原作官方无隶属或合作关系。\n欢迎交流玩法、反馈问题，一起完善持续迭代中的小项目。",new Vector2(0,-112),new Vector2(900,210),20,HomeInk);
            description.name="AboutDescription"; description.alignment=TextAnchor.UpperLeft;
            description.resizeTextForBestFit=true; description.resizeTextMinSize=18; description.resizeTextMaxSize=20;
            var group=Label(panel,"群交流：1058198488",new Vector2(-90,-249),new Vector2(680,40),27,HomeInk);group.fontStyle=FontStyle.Bold;
            Button(panel,"复制群号",new Vector2(332,-249),new Vector2(190,40),()=>GUIUtility.systemCopyBuffer="1058198488");
            Label(panel,"当前版本 v"+Application.version,new Vector2(-184,-300),new Vector2(510,32),19,HomeInk).alignment=TextAnchor.MiddleLeft;
            var check=Button(panel,"检查更新",new Vector2(332,-300),new Vector2(190,38),appUpdateCheck==null?(UnityAction)null:()=>{CloseHomeModal();appUpdateCheck();},true);
            check.name="CheckAppUpdate";
        }
    }
}
