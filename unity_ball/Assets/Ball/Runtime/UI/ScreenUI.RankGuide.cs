using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        public void ShowRankGuide(RankDto current=null)
        {
            var panel=RewardDialog("段位图鉴",626,1070);panel.name="RankGuide";
            NetworkText(panel,current==null?"赢取星星，向超神出发":"本赛季 · "+current.label,new Vector2(0,201),new Vector2(944,36),22,RewardForest);
            string[] tiers={"青铜","白银","黄金 I · II","白金 I · II","钻石 I · II · III","大师 I · II · III","王者 I · II · III","超神"};
            string[] rules={"2颗星，满星后再加1星晋级","3颗星，满星后再加1星晋级","2个小段，每个小段3颗星","2个小段，每个小段4颗星","3个小段，每个小段5颗星","3个小段，每个小段5颗星","3个小段，每个小段5颗星","1～10段，每100星进阶；10段后继续累计"};
            int[] coins={500,800,1300,2000,3500,5500,8000,12000};
            Color[] tints={new Color(.94f,.88f,.79f),new Color(.86f,.91f,.96f),new Color(1,.94f,.73f),new Color(.81f,.94f,.9f),new Color(.83f,.89f,1),new Color(.91f,.86f,.98f),new Color(1,.89f,.65f),new Color(.99f,.83f,.75f)};
            for(int i=0;i<8;i++) {
                var card=RewardCard(panel,"RankGuideTier"+i,new Vector2(i%2==0?-253:253,124-(i/2)*102),new Vector2(490,92),current!=null&&RankBadge.IndexFor(current)==i?new Color(.82f,.93f,.78f):tints[i],17);
                var disc=Box(card,"RankMedallion",new Vector2(-198,0),new Vector2(74,74),new Color(1,1,.96f,.75f));disc.GetComponent<Image>().sprite=CircleSprite();
                var icon=Box(disc,"TierCrest",Vector2.zero,new Vector2(62,62),Color.white).GetComponent<Image>();icon.sprite=RankBadge.Emblem(i,i>=2&&i<=6?1:0);icon.preserveAspect=true;
                RewardHeading(card,tiers[i],new Vector2(27,20),new Vector2(356,34),24);
                NetworkText(card,rules[i],new Vector2(23,-7),new Vector2(372,26),i==7?14:16,NetworkMuted);
                NetworkText(card,"赛季奖励 "+Beans(coins[i])+" 星豆"+(i==7?"起":""),new Vector2(23,-31),new Vector2(372,24),15,new Color(.59f,.45f,.22f));
            }
            NetworkText(panel,"每月15日北京时间结算 · 按赛季最高段位发奖 · 星豆与收藏永久保留",new Vector2(0,-274),new Vector2(986,34),17,NetworkMuted);
        }
    }
}
