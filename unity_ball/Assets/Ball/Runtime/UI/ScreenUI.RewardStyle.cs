using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private static readonly Color RewardForest=new Color(.19f,.43f,.34f),RewardMint=new Color(.28f,.61f,.44f),RewardCream=new Color(.99f,.99f,.93f);
        private RectTransform RewardDialog(string title,float height,float width)
        {
            var panel=HomeModal("",height,width);HomeProfileRound(panel.GetComponent<Image>(),28);panel.GetComponent<Image>().color=RewardCream;
            var shadow=panel.gameObject.AddComponent<Shadow>();shadow.effectDistance=new Vector2(0,-7);shadow.effectColor=new Color(.1f,.26f,.2f,.23f);
            var banner=RewardCard(panel,"RewardHeader",new Vector2(0,height*.5f-43),new Vector2(width-10,76),RewardForest,24);banner.SetAsFirstSibling();
            var text=NetworkText(banner,title,Vector2.zero,new Vector2(width-150,56),30,Color.white);text.fontStyle=FontStyle.Bold;
            var close=panel.Find("关闭");if(close!=null){close.SetAsLastSibling();close.GetComponent<Image>().color=Color.clear;var cross=close.Find("Close");if(cross!=null)cross.GetComponent<Image>().color=Color.white;}
            return panel;
        }
        private RectTransform RewardCard(Transform parent,string name,Vector2 position,Vector2 size,Color color,float radius=18)
        {
            var card=Box(parent,name,position,size,color);HomeProfileRound(card.GetComponent<Image>(),radius);return card;
        }
        private Text RewardHeading(Transform parent,string value,Vector2 position,Vector2 size,int font=24,Color? color=null)
        {var text=NetworkText(parent,value,position,size,font,color??RewardForest);text.fontStyle=FontStyle.Bold;return text;}
        private void RewardCrest(Transform parent,string name,RankDto rank,Vector2 position,float size)
        {
            var halo=new GameObject(name+"Halo",typeof(RectTransform),typeof(RewardHaloGraphic)).GetComponent<RectTransform>();halo.SetParent(parent,false);halo.anchoredPosition=position;halo.sizeDelta=Vector2.one*size*1.6f;halo.GetComponent<RewardHaloGraphic>().raycastTarget=false;
            var image=Box(parent,name,position,Vector2.one*size,Color.white).GetComponent<Image>();image.sprite=RankBadge.EmblemFor(rank);image.preserveAspect=true;image.raycastTarget=false;
        }
    }
}
