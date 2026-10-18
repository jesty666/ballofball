using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private RectTransform homeProfileCard,homeRankPill;
        private RankBadge homeRankBadge;

        private static void HomeProfileRound(Image image,float radius)
        { SettingsPanel.Round(image);image.pixelsPerUnitMultiplier=8f/radius; }

        private static float HomeTextWidth(Text text,int size)
        {
            var settings=text.GetGenerationSettings(Vector2.zero);settings.fontSize=size;settings.resizeTextForBestFit=false;
            return text.cachedTextGeneratorForLayout.GetPreferredWidth(text.text,settings)/text.pixelsPerUnit;
        }

        private void AddHomeProfile(string username,UnityAction open)
        {
            var button=HomeButton(homeLayout,"账号",86,24,360,116,open,new Color(.96f,.995f,.88f,.96f));
            button.GetComponentInChildren<Text>().gameObject.SetActive(false);
            homeProfileCard=button.GetComponent<RectTransform>();homeProfileCard.pivot=new Vector2(0,1);
            HomeProfileRound(button.GetComponent<Image>(),20);
            var shadow=button.gameObject.AddComponent<Shadow>();shadow.effectColor=new Color(.20f,.39f,.15f,.12f);shadow.effectDistance=new Vector2(0,-3);
            var portrait=Box(button.transform,"HomePortraitRing",Vector2.zero,new Vector2(90,90),new Color(.66f,.83f,.49f));
            Anchor(portrait,new Vector2(0,.5f),new Vector2(58,0));
            portrait.GetComponent<Image>().sprite=CircleSprite();portrait.GetComponent<Image>().raycastTarget=false;
            var inset=Box(portrait,"HomePortraitInset",Vector2.zero,new Vector2(84,84),Color.white);
            inset.GetComponent<Image>().sprite=CircleSprite();inset.GetComponent<Image>().raycastTarget=false;
            homeAvatar=HomeBall(portrait,"Avatar",0,0,78);
            homeAccount=Label(button.transform,string.IsNullOrWhiteSpace(username)?"未登录":username,Vector2.zero,new Vector2(200,38),28,HomeInk);
            homeAccount.name="HomeAccount";homeAccount.fontStyle=FontStyle.Bold;homeAccount.supportRichText=false;
            homeAccount.alignment=TextAnchor.MiddleLeft;homeAccount.rectTransform.pivot=new Vector2(0,.5f);
            Anchor(homeAccount.rectTransform,new Vector2(0,1),new Vector2(116,-38));
            homeAccount.resizeTextForBestFit=true;homeAccount.resizeTextMinSize=14;homeAccount.resizeTextMaxSize=28;
            homeRankPill=Box(button.transform,"HomeRankPill",Vector2.zero,new Vector2(190,32),new Color(.85f,.93f,.72f));
            homeRankPill.pivot=new Vector2(0,.5f);Anchor(homeRankPill,new Vector2(0,1),new Vector2(116,-81));
            HomeProfileRound(homeRankPill.GetComponent<Image>(),16);homeRankPill.GetComponent<Image>().raycastTarget=false;
            homeRank=Label(homeRankPill,string.IsNullOrWhiteSpace(username)?"登录后查看段位":"段位载入中…",Vector2.zero,new Vector2(170,28),20,HomeInk);
            homeRank.name="HomeRank";homeRank.supportRichText=false;homeRank.resizeTextForBestFit=true;homeRank.resizeTextMinSize=14;homeRank.resizeTextMaxSize=20;
            homeRankBadge=RankBadge.Attach(homeRank);
            var arrow=HomeImage(button.transform,"HomeProfileArrow","Home/classic_down",0,0,15,15,new Color(.49f,.65f,.38f),false);
            Anchor(arrow.rectTransform,new Vector2(1,.5f),new Vector2(-23,0));arrow.rectTransform.localRotation=Quaternion.Euler(0,0,90);
            FitHomeProfile();
        }

        private void FitHomeProfile()
        {
            if(homeProfileCard==null||homeAccount==null||homeRank==null||homeRankPill==null)return;
            float rankContent=homeRankBadge!=null?homeRankBadge.PreferredWidth:HomeTextWidth(homeRank,20);
            float width=Mathf.Clamp(Mathf.Ceil(Mathf.Max(HomeTextWidth(homeAccount,28),rankContent+24))+160,300,460);
            homeProfileCard.sizeDelta=new Vector2(width,116);
            homeAccount.rectTransform.sizeDelta=new Vector2(width-160,38);
            float rankWidth=Mathf.Min(Mathf.Ceil(rankContent)+24,width-160);
            homeRankPill.sizeDelta=new Vector2(rankWidth,32);homeRank.rectTransform.sizeDelta=new Vector2(rankWidth-20,28);
        }
    }
}
