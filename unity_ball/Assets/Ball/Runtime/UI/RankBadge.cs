using System;
using System.Globalization;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Presentation only. Server rank labels/fields remain authoritative; this
    // component never converts points, awards stars or imports season rules.
    public sealed class RankBadge : MonoBehaviour
    {
        private static readonly string[] Tiers={"青铜","白银","黄金","白金","钻石","大师","王者","超神"};
        private static readonly string[] Assets={"bronze","silver","gold","platinum","diamond","master","king","supergod"};
        private static readonly Dictionary<string,Sprite> Icons=new Dictionary<string,Sprite>();
        private static Sprite starOn,starOff;
        private Text source,title,count,tail,lead;
        private RectTransform group;
        private Image icon;
        private readonly Image[] stars=new Image[5];
        private RankDto explicitRank;
        private string lastText,suffix="",prefix="",labelOverride,rankName,displayTitle;
        private int lastSize,tierIndex=-1,starSlots;
        private long starCount;
        private string assetName;
        private bool knownStars,refreshing,showIcon=true;
        public bool ShowIcon {get{return showIcon;}set{showIcon=value;Refresh();}}
        private Color lastColor;
        private TextAnchor lastAlignment;
        private float preferredWidth,nativeHeight;

        public int TierIndex {get{Sync();return tierIndex;}}
        public long StarCount {get{Sync();return starCount;}}
        public int StarSlots {get{Sync();return starSlots;}}
        public string RankName {get{Sync();return rankName;}}
        public float PreferredWidth {get{Sync();return preferredWidth;}}
        public string Suffix
        {
            get{return suffix;}
            set{value=value??"";if(suffix==value)return;suffix=value;Refresh();}
        }

        public static RankBadge Attach(Text text,RankDto rank=null)
        {
            var badge=text.GetComponent<RankBadge>();
            if(badge==null)badge=text.gameObject.AddComponent<RankBadge>();
            if(badge.source==null)badge.Initialize(text);
            badge.SetRank(rank,text.text);return badge;
        }
        public static RankBadge AttachComposite(Text text,string rankLabel,string prefix,string suffix="",RankDto rank=null)
        {
            var badge=Attach(text,rank);badge.labelOverride=rankLabel;badge.prefix=prefix??"";badge.suffix=suffix??"";badge.Refresh();return badge;
        }
        public void SetRank(RankDto rank,string label=null)
        {
            explicitRank=rank;labelOverride=null;prefix=suffix="";
            source.text=label??rank?.label??"段位暂无";
            Refresh();
        }
        private static Sprite AssetSprite(string name)
        {
            var texture=Resources.Load<Texture2D>("Art/Rank/"+name);
            if(texture==null)return null;
            var sprite=Sprite.Create(texture,new Rect(0,0,texture.width,texture.height),
                new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect);
            sprite.name="Rank_"+name;return sprite;
        }
        private static Sprite TierSprite(int index,string name=null)
        {
            string key=name??Assets[index];
            if(!Icons.TryGetValue(key,out var sprite)||sprite==null){sprite=AssetSprite(key);Icons[key]=sprite;}
            return sprite;
        }
        public static int IndexFor(RankDto rank)
        {
            string value=rank?.tier??rank?.label??"";for(int i=0;i<Tiers.Length;i++)if(value.StartsWith(Tiers[i],StringComparison.Ordinal))return i;
            return Mathf.Clamp(rank?.tierIndex??0,0,7);
        }
        public static Sprite EmblemFor(RankDto rank){return Emblem(IndexFor(rank),rank?.division??0);}
        public static Sprite Emblem(int tier,int division=0)
        {
            tier=Mathf.Clamp(tier,0,7);string name=Assets[tier];if(tier>=2&&tier<=6){if(division==2)name+="_ii";else if(division==3)name+="_iii";}
            return TierSprite(tier,name);
        }
        private RectTransform Node(string name)
        {
            var rect=new GameObject(name,typeof(RectTransform)).GetComponent<RectTransform>();rect.SetParent(group,false);
            rect.anchorMin=rect.anchorMax=new Vector2(0,.5f);rect.pivot=new Vector2(0,.5f);return rect;
        }
        private Image Picture(string name)
        {
            var image=Node(name).gameObject.AddComponent<Image>();image.preserveAspect=true;image.raycastTarget=false;return image;
        }
        private Text Caption(string name)
        {
            var label=Node(name).gameObject.AddComponent<Text>();label.font=source.font;label.alignment=TextAnchor.MiddleLeft;
            label.supportRichText=false;label.horizontalOverflow=HorizontalWrapMode.Overflow;
            label.verticalOverflow=VerticalWrapMode.Overflow;label.raycastTarget=false;return label;
        }
        private void Initialize(Text text)
        {
            source=text;source.raycastTarget=false;
            group=new GameObject("RankVisual",typeof(RectTransform)).GetComponent<RectTransform>();group.SetParent(transform,false);
            lead=Caption("RankPrefix");icon=Picture("RankTierIcon");title=Caption("RankTierLabel");
            for(int i=0;i<stars.Length;i++)stars[i]=Picture("RankStar"+(i+1));
            count=Caption("RankStarCount");tail=Caption("RankSuffix");
            if(starOn==null)starOn=AssetSprite("star_on");if(starOff==null)starOff=AssetSprite("star_off");
        }
        private void LateUpdate(){Sync();}
        private void OnEnable(){if(source!=null)Refresh();}
        private void OnRectTransformDimensionsChange(){if(source!=null)Fit();}
        private void Sync()
        {
            if(source==null||refreshing)return;
            if(lastText!=source.text){explicitRank=null;labelOverride=null;prefix=suffix="";Refresh();}
            else if(lastSize!=source.fontSize||lastColor!=source.color||lastAlignment!=source.alignment)Refresh();
        }
        private static bool ReadNumber(string text,out long number)
        {return long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out number)&&number>=0;}
        private void ReadRank()
        {
            tierIndex=-1;starCount=0;starSlots=0;knownStars=false;rankName=labelOverride??source.text;displayTitle=null;assetName=null;
            string canonical=labelOverride??explicitRank?.label??source.text;
            string compact=(canonical??"").Trim().Replace(" ","").Replace("\u00a0","");
            for(int i=0;i<Tiers.Length;i++)if(compact.StartsWith(Tiers[i],StringComparison.Ordinal)){tierIndex=i;break;}
            if(tierIndex<0)return;
            assetName=Assets[tierIndex];
            if(explicitRank?.rulesVersion==1)return;
            string rest=compact.Substring(Tiers[tierIndex].Length);long number;
            if(tierIndex==7)
            {
                // One star + numeric count, never a row per star. Canonical
                // labels and the server's uncapped stage-10 count stay intact.
                var stageMatch=Regex.Match(rest,@"^(\d+)(?:段|阶)");
                var countMatch=Regex.Match(rest,@"(\d+)星$");
                int stage=explicitRank?.supergodStage??0;
                if(stage<=0&&stageMatch.Success)int.TryParse(stageMatch.Groups[1].Value,out stage);
                rankName=canonical;knownStars=explicitRank?.rulesVersion>=2||countMatch.Success;
                starCount=explicitRank?.stars??(countMatch.Success&&ReadNumber(countMatch.Groups[1].Value,out number)?number:0);
                if(explicitRank!=null&&explicitRank.rulesVersion<3&&countMatch.Success&&ReadNumber(countMatch.Groups[1].Value,out number))starCount=number;
                displayTitle=knownStars?Tiers[7]+(stage>0?stage.ToString(CultureInfo.InvariantCulture)+"阶":""):canonical;return;
            }
            if(explicitRank?.rulesVersion>=3 || rest.StartsWith("I",StringComparison.Ordinal)||Regex.IsMatch(rest,@"^·\d+星$"))
            {
                int division=explicitRank?.division??(rest.StartsWith("III",StringComparison.Ordinal)?3:rest.StartsWith("II",StringComparison.Ordinal)?2:rest.StartsWith("I",StringComparison.Ordinal)?1:0);
                string roman=division==1?"I":division==2?"II":division==3?"III":"";
                rankName=Tiers[tierIndex]+roman;displayTitle=Tiers[tierIndex]+(roman.Length>0?" "+roman:"");
                starSlots=explicitRank!=null?Mathf.Clamp(explicitRank.starSlots,0,5):tierIndex==0?2:tierIndex<=2?3:tierIndex==3?4:5;
                var match=Regex.Match(rest,@"(?:·)?(\d+)星$");
                starCount=explicitRank?.stars??(match.Success&&ReadNumber(match.Groups[1].Value,out number)?number:0);
                knownStars=true;
                if(division==2)assetName+="_ii";else if(division==3)assetName+="_iii";
                return;
            }
            int oldDivision=0;
            if(rest.Length==0)knownStars=true;
            else if(tierIndex>=4&&tierIndex<=6&&rest.Length>=4&&rest[0]>='1'&&rest[0]<='5'&&rest[1]=='·'&&
                rest.EndsWith("星",StringComparison.Ordinal)&&ReadNumber(rest.Substring(2,rest.Length-3),out number)&&number<5)
            {oldDivision=rest[0]-'0';starCount=number;knownStars=true;}
            else if(rest.EndsWith("星",StringComparison.Ordinal)&&ReadNumber(rest.Substring(0,rest.Length-1),out number)&&number<=5)
            {starCount=number;knownStars=true;}
            if(!knownStars)return;
            rankName=Tiers[tierIndex]+(oldDivision>0?oldDivision.ToString(CultureInfo.InvariantCulture):"");
            starSlots=explicitRank?.rulesVersion==2?5:tierIndex==0?2:tierIndex<=2?3:tierIndex==3?4:5;
        }
        private float Width(string text,int fontSize)
        {
            var settings=source.GetGenerationSettings(Vector2.zero);settings.fontSize=fontSize;settings.resizeTextForBestFit=false;
            return Mathf.Ceil(source.cachedTextGeneratorForLayout.GetPreferredWidth(text,settings)/source.pixelsPerUnit);
        }
        private static void Place(RectTransform rect,float x,float width,float height)
        {rect.anchoredPosition=new Vector2(x,0);rect.sizeDelta=new Vector2(width,height);}
        private void Refresh()
        {
            if(source==null||refreshing)return;refreshing=true;
            try
            {
                lastText=source.text;lastSize=source.fontSize;lastColor=source.color;lastAlignment=source.alignment;
                ReadRank();
                bool visual=tierIndex>=0&&TierSprite(tierIndex,assetName)!=null;
                source.enabled=!visual;group.gameObject.SetActive(visual);
                if(!visual){preferredWidth=Width(source.text,source.fontSize);return;}
                float size=source.fontSize,iconSize=size*1.4f,starSize=size,gap=Mathf.Max(3,size*.2f),x=0;
                nativeHeight=Mathf.Max(iconSize,size*1.35f);
                lead.gameObject.SetActive(prefix.Length>0);
                if(prefix.Length>0)
                {
                    lead.font=source.font;lead.fontSize=source.fontSize;lead.color=source.color;lead.text=prefix;
                    float leadWidth=Width(prefix,source.fontSize)+1;Place(lead.rectTransform,x,leadWidth,nativeHeight);x+=leadWidth+gap;
                }
                icon.gameObject.SetActive(showIcon);if(showIcon){icon.sprite=TierSprite(tierIndex,assetName);Place(icon.rectTransform,x,iconSize,iconSize);x+=iconSize+gap;}
                title.font=source.font;title.fontSize=source.fontSize;title.color=source.color;title.text=displayTitle??rankName;
                float titleWidth=Width(title.text,source.fontSize)+1;Place(title.rectTransform,x,titleWidth,nativeHeight);x+=titleWidth;
                bool counted=tierIndex==7&&knownStars;
                for(int i=0;i<stars.Length;i++)
                {
                    bool shown=counted?i==0:knownStars&&i<starSlots;stars[i].gameObject.SetActive(shown);if(!shown)continue;
                    x+=i==0?gap*1.5f:gap*.7f;stars[i].sprite=counted||i<starCount?starOn:starOff;
                    Place(stars[i].rectTransform,x,starSize,starSize);x+=starSize;
                }
                count.gameObject.SetActive(counted);
                if(counted)
                {
                    count.font=source.font;count.fontSize=source.fontSize;count.color=source.color;
                    count.text=starCount.ToString(CultureInfo.InvariantCulture);x+=gap;
                    float countWidth=Width(count.text,source.fontSize)+1;Place(count.rectTransform,x,countWidth,nativeHeight);x+=countWidth;
                }
                tail.gameObject.SetActive(suffix.Length>0);
                if(suffix.Length>0)
                {
                    tail.font=source.font;tail.fontSize=Mathf.Max(12,Mathf.RoundToInt(size*.85f));tail.color=source.color;tail.text=suffix;x+=gap;
                    float tailWidth=Width(suffix,tail.fontSize)+1;Place(tail.rectTransform,x,tailWidth,nativeHeight);x+=tailWidth;
                }
                preferredWidth=x;Fit();
            }
            finally{refreshing=false;}
        }
        private void Fit()
        {
            if(group==null||!group.gameObject.activeSelf||preferredWidth<=0)return;
            var area=(RectTransform)transform;float align=(int)source.alignment%3==0?0:(int)source.alignment%3==2?1:.5f;
            group.anchorMin=group.anchorMax=group.pivot=new Vector2(align,.5f);group.anchoredPosition=Vector2.zero;
            group.sizeDelta=new Vector2(preferredWidth,nativeHeight);
            float scale=Mathf.Min(1,Mathf.Max(0,area.rect.width)/preferredWidth,Mathf.Max(0,area.rect.height)/nativeHeight);
            group.localScale=Vector3.one*scale;
        }
    }
}
