using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private UnityAction homeWalletAction;
        private Text homeWalletText,sporeWalletText;
        private WalletDto walletData;
        private RectTransform walletDialog;
        private Action<string> seasonAcknowledge;
        private static string Beans(long amount){return amount.ToString("N0",CultureInfo.InvariantCulture);}
        private static void BeanIcon(Transform parent,string name,Vector2 position,float size)
        {
            var rect=new GameObject(name,typeof(RectTransform),typeof(StarBeanGraphic)).GetComponent<RectTransform>();rect.SetParent(parent,false);
            rect.anchoredPosition=position;rect.sizeDelta=new Vector2(size,size);rect.GetComponent<StarBeanGraphic>().raycastTarget=false;
        }
        public void BindHomeWallet(UnityAction action){homeWalletAction=action;}
        private void AddHomeWallet()
        {
            var button=HomeButton(homeLayout,"星豆钱包",86,234,292,48,()=>homeWalletAction?.Invoke(),new Color(.98f,1,.85f,.96f));
            var rect=(RectTransform)button.transform;rect.pivot=new Vector2(0,.5f);HomeProfileRound(button.GetComponent<Image>(),24);
            button.GetComponentInChildren<Text>().gameObject.SetActive(false);
            BeanIcon(rect,"HomeStarBeanIcon",Vector2.zero,34);var icon=(RectTransform)rect.Find("HomeStarBeanIcon");
            icon.anchorMin=icon.anchorMax=new Vector2(0,.5f);icon.anchoredPosition=new Vector2(29,0);
            homeWalletText=Label(rect,"星豆 —",Vector2.zero,new Vector2(220,34),22,HomeInk);homeWalletText.name="HomeStarBeans";
            homeWalletText.alignment=TextAnchor.MiddleLeft;homeWalletText.raycastTarget=false;homeWalletText.supportRichText=false;
            homeWalletText.rectTransform.pivot=new Vector2(0,.5f);Anchor(homeWalletText.rectTransform,new Vector2(0,.5f),new Vector2(54,0));
            HomeWallet(walletData);
        }
        public void HomeWallet(WalletDto data)
        {
            walletData=data;
            string value=data==null?"星豆 —":"星豆 "+Beans(data.balance);
            if(homeWalletText!=null)
            {
                homeWalletText.text=value+(data?.seasonRewards!=null&&data.seasonRewards.Length>0?" · 赛季奖励":"");
                float width=Mathf.Clamp(HomeTextWidth(homeWalletText,22),130,330);
                homeWalletText.rectTransform.sizeDelta=new Vector2(width,34);
                ((RectTransform)homeWalletText.transform.parent).sizeDelta=new Vector2(width+74,48);
                homeWalletText.resizeTextForBestFit=true;homeWalletText.resizeTextMinSize=15;homeWalletText.resizeTextMaxSize=22;
            }
            if(sporeWalletText!=null)sporeWalletText.text=value;
        }
        public void StarBeanWallet(WalletDto data,Action<string> acknowledge)
        {
            seasonAcknowledge=acknowledge;HomeWallet(data);
            walletDialog=RewardDialog("星豆与赛季",608,880);walletDialog.name="StarBeanWallet";DrawWalletDialog();
        }
        public void UpdateStarBeanWallet(WalletDto data)
        {HomeWallet(data);if(walletDialog!=null&&walletDialog.gameObject.activeInHierarchy)DrawWalletDialog();}
        private void DrawWalletDialog()
        {
            var old=walletDialog.Find("WalletBody");if(old!=null){old.gameObject.SetActive(false);UnityEngine.Object.Destroy(old.gameObject);}
            var body=Box(walletDialog,"WalletBody",new Vector2(0,-16),new Vector2(836,502),Color.clear);body.GetComponent<Image>().raycastTarget=false;
            var balance=RewardCard(body,"WalletBalanceCard",new Vector2(-207,141),new Vector2(396,146),new Color(1,.96f,.78f));
            BeanIcon(balance,"WalletStarBeanIcon",new Vector2(-125,15),61);
            var amount=RewardHeading(balance,walletData==null?"读取中…":Beans(walletData.balance),new Vector2(43,18),new Vector2(270,59),36);amount.name="WalletBalance";amount.resizeTextForBestFit=true;amount.resizeTextMinSize=16;amount.resizeTextMaxSize=36;
            NetworkText(balance,"我的星豆 · 永久保留",new Vector2(26,-36),new Vector2(302,30),18,new Color(.57f,.48f,.25f));
            var season=RewardCard(body,"WalletSeasonCard",new Vector2(211,141),new Vector2(396,146),RewardForest);
            RewardHeading(season,walletData?.season?.label??"当前赛季",new Vector2(0,34),new Vector2(360,34),24,Color.white);
            string end=walletData?.season==null?"":DateTimeOffset.FromUnixTimeMilliseconds(walletData.season.endsAt).ToOffset(TimeSpan.FromHours(8)).ToString("M月d日 HH:mm");
            NetworkText(season,end.Length==0?"每月15日结算":end+" 结算",new Vector2(0,-5),new Vector2(360,34),21,new Color(1,.88f,.51f));
            NetworkText(season,"北京时间 · 重置为青铜0星",new Vector2(0,-43),new Vector2(360,28),17,new Color(.82f,.94f,.81f));
            var rank=walletData?.rank??homeCurrentRank;
            var rankCard=RewardCard(body,"WalletCurrentRank",new Vector2(0,24),new Vector2(814,66),new Color(.88f,.95f,.84f));
            var rankText=NetworkText(rankCard,rank?.label??"段位读取中…",new Vector2(-104,0),new Vector2(512,50),24);rankText.alignment=TextAnchor.MiddleLeft;RankBadge.Attach(rankText,rank);
            var guide=NetworkButton(rankCard,"段位图鉴",new Vector2(305,0),new Vector2(155,38),()=>ShowRankGuide(rank),true);guide.name="OpenRankGuide";HomeProfileRound(guide.GetComponent<Image>(),18);guide.GetComponentInChildren<Text>().fontSize=19;
            var rules=RewardCard(body,"WalletEarningRules",new Vector2(-207,-129),new Vector2(396,202),new Color(.95f,.97f,.88f));
            RewardHeading(rules,"每一场，都有收获",new Vector2(0,70),new Vector2(350,34),23);
            NetworkText(rules,"完成匹配对局",new Vector2(-85,23),new Vector2(185,35),20);
            RewardHeading(rules,"60～160",new Vector2(94,23),new Vector2(168,42),30,new Color(.71f,.5f,.14f));
            NetworkText(rules,"名次越高，获得的星豆越多",new Vector2(0,-17),new Vector2(352,30),18,NetworkMuted);
            NetworkText(rules,"赛季按最高段位发放奖励\n星豆与孢子收藏都不会重置",new Vector2(0,-65),new Vector2(352,56),17,NetworkMuted);
            var rewardsCard=RewardCard(body,"WalletSeasonRewards",new Vector2(211,-129),new Vector2(396,202),new Color(.9f,.95f,.85f));
            RewardHeading(rewardsCard,"赛季收获",new Vector2(0,70),new Vector2(350,34),23);
            var rewards=walletData?.seasonRewards;
            if(rewards==null||rewards.Length==0) {
                BeanIcon(rewardsCard,"SeasonGiftBean",new Vector2(-115,-8),65);
                RewardHeading(rewardsCard,"继续向更高段位出发",new Vector2(41,3),new Vector2(252,56),20);
                NetworkText(rewardsCard,"结算后奖励会自动到账",new Vector2(41,-47),new Vector2(266,44),17,NetworkMuted);return;
            }
            var viewport=Box(rewardsCard,"SeasonRewardViewport",new Vector2(0,-22),new Vector2(364,135),Color.clear);viewport.gameObject.AddComponent<RectMask2D>();
            var content=new GameObject("SeasonRewards",typeof(RectTransform)).GetComponent<RectTransform>();content.SetParent(viewport,false);
            content.anchorMin=new Vector2(0,1);content.anchorMax=Vector2.one;content.pivot=new Vector2(.5f,1);content.sizeDelta=new Vector2(0,rewards.Length*100+4);
            var scroll=viewport.gameObject.AddComponent<ScrollRect>();scroll.content=content;scroll.viewport=viewport;scroll.horizontal=false;scroll.movementType=ScrollRect.MovementType.Clamped;
            for(int i=0;i<rewards.Length;i++) {
                var reward=rewards[i];float y=-49-i*100;
                var icon=Box(content,"SeasonRewardRank"+i,new Vector2(-148,y+5),new Vector2(43,43),Color.white).GetComponent<Image>();icon.sprite=RankBadge.EmblemFor(reward.rank);icon.preserveAspect=true;icon.rectTransform.anchorMin=icon.rectTransform.anchorMax=new Vector2(.5f,1);
                var period=NetworkText(content,reward.seasonId+" 赛季",new Vector2(-30,y+25),new Vector2(175,24),16,NetworkMuted);period.rectTransform.anchorMin=period.rectTransform.anchorMax=new Vector2(.5f,1);
                var value=RewardHeading(content,"+"+Beans(reward.amount)+" 星豆",new Vector2(-20,y-3),new Vector2(196,33),22,new Color(.66f,.47f,.14f));value.rectTransform.anchorMin=value.rectTransform.anchorMax=new Vector2(.5f,1);
                var state=NetworkText(content,"已到账 · "+reward.rank?.label,new Vector2(-20,y-29),new Vector2(250,24),13,NetworkMuted);state.rectTransform.anchorMin=state.rectTransform.anchorMax=new Vector2(.5f,1);state.resizeTextForBestFit=true;state.resizeTextMinSize=10;state.resizeTextMaxSize=13;
                var ack=NetworkButton(content,"知道了",new Vector2(133,y+1),new Vector2(86,35),()=>seasonAcknowledge?.Invoke(reward.seasonId),true);ack.name="SeasonRewardAck"+i;ack.GetComponentInChildren<Text>().fontSize=16;
                ((RectTransform)ack.transform).anchorMin=((RectTransform)ack.transform).anchorMax=new Vector2(.5f,1);
            }
        }
    }
}
