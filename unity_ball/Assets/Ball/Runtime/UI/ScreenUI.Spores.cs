using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private UnityAction homeSpores;
        private SporeCollectionDto sporeData;
        private SporeViewDto sporeView;
        private Action<int> sporeEquip,sporePurchase,sporeRedeem;
        private Action<SporeViewDto> sporeQueryChanged;
        private RectTransform sporeGrid;
        private Image sporePreview;
        private Text sporeTitle,sporeTask,sporeProgress,sporeMessage,sporeCount,sporePager;
        private Image sporeProgressFill;
        private Button sporeOwnedTab,sporeLockedTab,sporeShopTab,sporeAchievementTab,sporeUse,sporeRedeemButton,sporePrevious,sporeNext,sporeCategory,sporeSort;
        private int sporeSelection;
        private bool sporeBusy,sporeLoading;
        private InputField sporeSearch;
        private static readonly string[] SporeCategories={"all","classic","rose","sun","forest","ocean","violet","snow","shadow","rainbow"};
        private static readonly string[] SporeCategoryNames={"全部风格","经典收藏","樱色","暖阳","森野","海盐","幻紫","霜白","星墨","虹彩"};
        private static readonly string[] SporeSorts={"default","newest","priceAsc","priceDesc"},SporeSortNames={"精选推荐","最新上架","价格从低到高","价格从高到低"};
        public void BindHomeSpores(UnityAction action){homeSpores=action;}
        public void SporeHouse(SporeCollectionDto data,Action<int> equip,UnityAction back,UnityAction refresh,Action<int> purchase=null,
            Action<SporeViewDto> queryChanged=null,Action<int> redeem=null,UnityAction resources=null)
        {
            NetworkPage("魔法屋","收藏喜欢的孢子，让每一次吐球都特别",back);
            var emblem=networkLayout.Find("NetworkEmblem/NetworkIcon");if(emblem!=null)emblem.GetComponent<Image>().sprite=Art("Home/classic_magic");
            sporeData=null;sporeEquip=equip;sporePurchase=purchase;sporeRedeem=redeem;sporeQueryChanged=queryChanged;
            sporeView=new SporeViewDto();sporeBusy=sporeLoading=false;sporeSelection=-1;
            sporeShopTab=NetworkButton(networkLayout,"星豆商店",new Vector2(-467,205),new Vector2(178,46),()=>SporeTab("shop"));sporeShopTab.name="SporeShopTab";
            sporeAchievementTab=NetworkButton(networkLayout,"成就兑换",new Vector2(-279,205),new Vector2(178,46),()=>SporeTab("achievements"));sporeAchievementTab.name="SporeAchievementTab";
            sporeOwnedTab=NetworkButton(networkLayout,"已拥有",new Vector2(-91,205),new Vector2(178,46),()=>SporeTab("owned"));sporeOwnedTab.name="SporeOwnedTab";
            sporeLockedTab=NetworkButton(networkLayout,"未拥有",new Vector2(97,205),new Vector2(178,46),()=>SporeTab("locked"));sporeLockedTab.name="SporeLockedTab";
            sporeSearch=NetworkField("SporeSearch","搜索名称或素材编号",new Vector2(-430,149),new Vector2(252,38),limit:64);
            sporeSearch.textComponent.fontSize=18;((Text)sporeSearch.placeholder).fontSize=17;
            sporeSearch.onEndEdit.AddListener(value=>{sporeView.query=value.Trim();SporeRequest(true);});
            sporeCategory=NetworkButton(networkLayout,"全部风格",new Vector2(-224,149),new Vector2(144,38),()=>{int i=(Array.IndexOf(SporeCategories,sporeView.category)+1)%SporeCategories.Length;sporeView.category=SporeCategories[i];SporeRequest(true);});
            sporeSort=NetworkButton(networkLayout,"精选推荐",new Vector2(-44,149),new Vector2(200,38),()=>{int i=(Array.IndexOf(SporeSorts,sporeView.sort)+1)%SporeSorts.Length;sporeView.sort=SporeSorts[i];SporeRequest(true);});
            sporeCategory.GetComponentInChildren<Text>().fontSize=17;sporeSort.GetComponentInChildren<Text>().fontSize=17;
            var viewport=Box(networkLayout,"SporeViewport",new Vector2(-190,-66),new Vector2(752,374),new Color(.85f,.95f,.75f,.52f));
            HomeProfileRound(viewport.GetComponent<Image>(),18);viewport.gameObject.AddComponent<RectMask2D>();
            sporeGrid=new GameObject("SporeGrid",typeof(RectTransform)).GetComponent<RectTransform>();sporeGrid.SetParent(viewport,false);
            sporeGrid.anchorMin=new Vector2(0,1);sporeGrid.anchorMax=Vector2.one;sporeGrid.pivot=new Vector2(.5f,1);sporeGrid.sizeDelta=new Vector2(0,374);
            var detail=Box(networkLayout,"SporeDetail",new Vector2(388,-28),new Vector2(344,512),new Color(.97f,1,.9f,.98f));HomeProfileRound(detail.GetComponent<Image>(),24);
            var detailShadow=detail.gameObject.AddComponent<Shadow>();detailShadow.effectColor=new Color(.18f,.4f,.23f,.12f);detailShadow.effectDistance=new Vector2(0,-4);
            var wallet=NetworkButton(detail,"",new Vector2(0,216),new Vector2(306,43),()=>homeWalletAction?.Invoke());wallet.name="SporeWallet";HomeProfileRound(wallet.GetComponent<Image>(),20);
            wallet.GetComponentInChildren<Text>().gameObject.SetActive(false);BeanIcon(wallet.transform,"SporeStarBeanIcon",new Vector2(-122,0),30);
            sporeWalletText=NetworkText(wallet.transform,"星豆 —",new Vector2(17,0),new Vector2(237,34),22);sporeWalletText.resizeTextForBestFit=true;sporeWalletText.resizeTextMinSize=14;sporeWalletText.resizeTextMaxSize=22;
            var glow=Box(detail,"SporePreviewCircle",new Vector2(0,73),new Vector2(170,170),new Color(.8f,.91f,.66f,.5f));glow.GetComponent<Image>().sprite=CircleSprite();
            sporePreview=Box(glow,"SporePreview",Vector2.zero,new Vector2(142,142),Color.white).GetComponent<Image>();sporePreview.preserveAspect=true;
            sporeTitle=NetworkText(detail,"孢子收藏",new Vector2(0,-30),new Vector2(304,42),27);sporeTitle.fontStyle=FontStyle.Bold;
            sporeTask=NetworkText(detail,"",new Vector2(0,-79),new Vector2(300,53),18,NetworkMuted);
            var bar=Box(detail,"SporeProgressTrack",new Vector2(0,-114),new Vector2(274,6),new Color(.82f,.91f,.71f));
            sporeProgressFill=Box(bar,"SporeProgressFill",Vector2.zero,Vector2.zero,NetworkGreen).GetComponent<Image>();
            sporeProgressFill.rectTransform.anchorMin=Vector2.zero;sporeProgressFill.rectTransform.anchorMax=Vector2.one;sporeProgressFill.rectTransform.offsetMin=sporeProgressFill.rectTransform.offsetMax=Vector2.zero;
            sporeProgress=NetworkText(detail,"",new Vector2(0,-136),new Vector2(300,30),17,NetworkMuted);
            sporeRedeemButton=NetworkButton(detail,"成就兑换",new Vector2(0,-176),new Vector2(292,39),()=>sporeRedeem?.Invoke(sporeSelection));sporeRedeemButton.name="RedeemSpore";sporeRedeemButton.GetComponentInChildren<Text>().fontSize=18;
            sporeUse=NetworkButton(detail,"使用孢子",new Vector2(0,-225),new Vector2(292,45),()=>{
                var item=SelectedSpore();if(item!=null&&!item.owned&&item.price>0)ConfirmSporePurchase(item);else sporeEquip?.Invoke(sporeSelection);},true);sporeUse.name="EquipSpore";
            HomeProfileRound(sporeUse.GetComponent<Image>(),20);
            sporePrevious=NetworkButton(networkLayout,"上一页",new Vector2(-476,-281),new Vector2(148,38),()=>SporePage(-1));sporePrevious.name="SporePrevious";
            sporeNext=NetworkButton(networkLayout,"下一页",new Vector2(94,-281),new Vector2(148,38),()=>SporePage(1));sporeNext.name="SporeNext";
            sporePager=NetworkText(networkLayout,"",new Vector2(-190,-281),new Vector2(400,36),18);
            sporeCount=NetworkText(detail,"",new Vector2(0,172),new Vector2(300,25),16,NetworkMuted);
            NetworkButton(networkLayout,"刷新",new Vector2(124,149),new Vector2(114,38),refresh).GetComponentInChildren<Text>().fontSize=17;
            if(resources!=null)NetworkButton(networkLayout,"资源管理",new Vector2(389,-317),new Vector2(174,34),resources).GetComponentInChildren<Text>().fontSize=17;
            sporeMessage=NetworkText(networkLayout,"正在读取收藏…",new Vector2(-190,-323),new Vector2(752,40),16,NetworkMuted);
            UpdateSporeHouse(data);
        }
        private void SporeTab(string filter){sporeView.filter=filter;sporeSelection=-1;SporeRequest(true);}
        private void SporePage(int direction){sporeView.offset=Mathf.Max(0,sporeView.offset+direction*sporeView.limit);sporeSelection=-1;SporeRequest(false);}
        private void SporeRequest(bool reset)
        {
            if(reset)sporeView.offset=0;
            if(sporeQueryChanged!=null){SporeHouseLoading(true);sporeQueryChanged(sporeView);}else{DrawSporeGrid();ShowSporeDetail();}
        }
        public void UpdateSporeHouse(SporeCollectionDto data)
        {
            if(sporeGrid==null||!sporeGrid.gameObject.activeInHierarchy)return;sporeData=data;
            if(data!=null){if(data.limit>0&&data.filter!="legacy"&&!string.IsNullOrEmpty(data.filter)){sporeView.offset=data.offset;sporeView.limit=data.limit;}
                sporeCount.text="收藏 "+data.ownedCount+" / "+data.total;sporeMessage.text=data.progressNote;HomeWallet(data.wallet);}
            DrawSporeGrid();ShowSporeDetail();
        }
        private SporeItemDto SelectedSpore(){return sporeData?.items==null?null:Array.Find(sporeData.items,s=>s!=null&&s.id==sporeSelection);}
        private SporeItemDto[] VisibleSpores(out int count)
        {
            if(sporeData?.items==null){count=0;return Array.Empty<SporeItemDto>();}
            if(!string.IsNullOrEmpty(sporeData.filter)&&sporeData.filter!="legacy"){count=sporeData.filteredTotal;return sporeData.items;}
            var found=new List<SporeItemDto>();string query=(sporeView.query??"").Trim().ToLowerInvariant();
            foreach(var item in sporeData.items)if(item!=null&&(sporeView.filter=="shop"?item.price>0:sporeView.filter=="owned"?item.owned:sporeView.filter=="locked"?!item.owned:item.achievementTarget>0)&&
                (sporeView.category=="all"||(item.category??"classic")==sporeView.category)&&
                (query.Length==0||(item.name??"").ToLowerInvariant().Contains(query)||(item.resource??"").ToLowerInvariant().Contains(query)))found.Add(item);
            if(sporeView.sort=="newest")found.Sort((a,b)=>b.id-a.id);else if(sporeView.sort=="priceAsc")found.Sort((a,b)=>a.price-b.price);else if(sporeView.sort=="priceDesc")found.Sort((a,b)=>b.price-a.price);
            count=found.Count;int offset=Mathf.Min(sporeView.offset,Mathf.Max(0,(count-1)/sporeView.limit)*sporeView.limit);sporeView.offset=offset;
            return found.GetRange(offset,Mathf.Min(sporeView.limit,count-offset)).ToArray();
        }
        private static Color SporeRarity(int rarity)
        {return rarity>=4?new Color(.95f,.76f,.32f):rarity==3?new Color(.86f,.63f,.86f):rarity==2?new Color(.65f,.72f,.96f):rarity==1?new Color(.59f,.84f,.81f):new Color(.77f,.87f,.59f);}
        private void DrawSporeGrid()
        {
            for(int i=sporeGrid.childCount-1;i>=0;i--){sporeGrid.GetChild(i).gameObject.SetActive(false);UnityEngine.Object.Destroy(sporeGrid.GetChild(i).gameObject);}
            var buttons=new[]{sporeShopTab,sporeAchievementTab,sporeOwnedTab,sporeLockedTab};var filters=new[]{"shop","achievements","owned","locked"};
            for(int i=0;i<4;i++){buttons[i].GetComponent<Image>().color=sporeView.filter==filters[i]?new Color(.29f,.62f,.42f):NetworkPale;buttons[i].GetComponentInChildren<Text>().color=sporeView.filter==filters[i]?Color.white:NetworkInk;buttons[i].GetComponentInChildren<Text>().fontSize=21;}
            sporeCategory.GetComponentInChildren<Text>().text=SporeCategoryNames[Mathf.Max(0,Array.IndexOf(SporeCategories,sporeView.category))];sporeSort.GetComponentInChildren<Text>().text=SporeSortNames[Mathf.Max(0,Array.IndexOf(SporeSorts,sporeView.sort))];
            var items=VisibleSpores(out int total);if(items.Length>0&&!Array.Exists(items,s=>s.id==sporeSelection))sporeSelection=items[0].id;
            int index=0;foreach(var item in items)
            {
                int id=item.id;if(index>=48)break;
                var card=NetworkButton(sporeGrid,"",Vector2.zero,new Vector2(174,115),()=>{sporeSelection=id;DrawSporeGrid();ShowSporeDetail();});card.name="SporeCard"+id;
                var rect=(RectTransform)card.transform;rect.anchorMin=rect.anchorMax=new Vector2(.5f,1);rect.anchoredPosition=new Vector2(-282+(index%4)*188,-65-(index/4)*123);
                HomeProfileRound(card.GetComponent<Image>(),15);card.GetComponentInChildren<Text>().gameObject.SetActive(false);card.GetComponent<Image>().color=id==sporeSelection?new Color(.71f,.88f,.68f):new Color(.97f,1,.91f);
                var accent=Box(rect,"SporeCardAccent",new Vector2(-79,0),new Vector2(4,76),SporeRarity(item.rarity));HomeProfileRound(accent.GetComponent<Image>(),2);accent.GetComponent<Image>().raycastTarget=false;
                var icon=Box(rect,"SporeIcon",new Vector2(0,20),new Vector2(68,68),Color.white).GetComponent<Image>();icon.sprite=SporeCatalog.Icon(id);icon.preserveAspect=true;icon.raycastTarget=false;
                var label=NetworkText(rect,item.name??"孢子",new Vector2(0,-25),new Vector2(164,26),17);label.raycastTarget=false;label.resizeTextForBestFit=true;label.resizeTextMinSize=13;label.resizeTextMaxSize=17;
                string tag=item.owned?sporeData.equippedId==id?"使用中":"已拥有":sporeView.filter=="achievements"?item.achievementProgress+"/"+item.achievementTarget:item.price>0?Beans(item.price)+" 星豆":"任务解锁";
                var caption=NetworkText(rect,tag,new Vector2(0,-46),new Vector2(164,22),14,NetworkMuted);caption.raycastTarget=false;
                if(!SporeCatalog.ResourceReady(id))NetworkText(rect,"待下载",new Vector2(56,44),new Vector2(58,18),11,NetworkMuted).raycastTarget=false;
                else if(item.canRedeem&&!item.owned)NetworkText(rect,"可兑换",new Vector2(56,44),new Vector2(58,18),11,new Color(.25f,.58f,.4f)).raycastTarget=false;
                index++;
            }
            sporeGrid.sizeDelta=new Vector2(0,Mathf.Max(374,((index+3)/4)*123+8));
            if(index==0)NetworkText(sporeGrid,sporeData==null?"正在打开孢子收藏…":"没有找到符合条件的孢子",new Vector2(0,-142),new Vector2(650,80),23);
            sporePager.text=total==0?"暂无收藏":(sporeView.offset/sporeView.limit+1)+" / "+Mathf.Max(1,(total+sporeView.limit-1)/sporeView.limit)+" 页 · "+total+" 款";
            sporePrevious.interactable=!sporeLoading&&sporeView.offset>0;sporeNext.interactable=!sporeLoading&&sporeView.offset+sporeView.limit<total;
        }
        private void ShowSporeDetail()
        {
            var item=SelectedSpore();bool selected=item!=null,available=selected&&SporeCatalog.ResourceReady(item.id);sporePreview.gameObject.SetActive(selected);
            if(selected)sporePreview.sprite=SporeCatalog.Icon(item.id);sporeTitle.text=selected?item.name:"孢子收藏";
            bool achievement=selected&&item.achievementTarget>0&&!item.owned;
            sporeTask.text=selected?item.owned?"已永久收藏 · 随时切换使用":achievement?item.achievementTask:item.target==0?item.price>0?"使用星豆兑换，永久收入收藏":"这款孢子可以免费使用":item.task:"挑选一款喜欢的孢子";
            sporeProgress.text=!selected?"":!available?"完成资源下载后可使用":item.owned?"已拥有":achievement?"成就进度 "+item.achievementProgress+" / "+item.achievementTarget:item.price>0?"拥有 "+Beans(sporeData.wallet?.balance??0)+" 星豆":item.progress+" / "+item.target;
            sporeProgressFill.transform.parent.gameObject.SetActive(selected&&!item.owned&&(achievement||item.price==0));
            sporeProgressFill.rectTransform.anchorMax=new Vector2(!selected?0:item.owned?1:achievement?Mathf.Clamp01((float)item.achievementProgress/Mathf.Max(1,item.achievementTarget)):Mathf.Clamp01((float)item.progress/Mathf.Max(1,item.target)),1);
            bool equipped=selected&&sporeData.equippedId==item.id;
            sporeUse.GetComponentInChildren<Text>().text=sporeBusy?"正在保存…":sporeLoading?"读取中…":equipped?"使用中":!available&&selected?"等待资源下载":selected&&!item.owned?(item.price>0?Beans(item.price)+" 星豆兑换":"完成任务后解锁"):"使用孢子";
            sporeUse.interactable=!sporeBusy&&!sporeLoading&&selected&&available&&!equipped&&(item.owned?sporeEquip!=null:item.price>0&&sporePurchase!=null);
            sporeRedeemButton.gameObject.SetActive(achievement);sporeRedeemButton.GetComponentInChildren<Text>().text=selected&&item.canRedeem?"成就达成 · 免费兑换":"完成成就后可免费兑换";
            sporeRedeemButton.interactable=achievement&&available&&item.canRedeem&&!sporeBusy&&!sporeLoading&&sporeRedeem!=null;
        }
        private void ConfirmSporePurchase(SporeItemDto item)
        {
            if(sporeBusy||item.owned||item.price<=0)return;
            var panel=RewardDialog("收入孢子收藏",420,650);panel.name="SporePurchaseDialog";
            var icon=Box(panel,"PurchaseSporePreview",new Vector2(-168,28),new Vector2(132,132),Color.white).GetComponent<Image>();icon.sprite=SporeCatalog.Icon(item.id);icon.preserveAspect=true;
            NetworkText(panel,item.name,new Vector2(64,66),new Vector2(346,45),27).fontStyle=FontStyle.Bold;
            BeanIcon(panel,"PurchaseStarBeanIcon",new Vector2(-70,10),32);NetworkText(panel,Beans(item.price)+" 星豆",new Vector2(80,10),new Vector2(260,40),27);
            NetworkText(panel,"永久拥有 · 兑换后可立即使用",new Vector2(62,-40),new Vector2(350,34),18,NetworkMuted);
            NetworkText(panel,"当前星豆："+(sporeData?.wallet==null?"—":Beans(sporeData.wallet.balance)),new Vector2(0,-98),new Vector2(570,34),18,NetworkMuted);
            var confirm=NetworkButton(panel,"确认兑换",new Vector2(0,-155),new Vector2(310,50),()=>{CloseHomeModal();sporePurchase?.Invoke(item.id);},true);confirm.name="ConfirmSporePurchase";HomeProfileRound(confirm.GetComponent<Image>(),24);
        }
        public void SporeHouseLoading(bool loading)
        {
            sporeLoading=loading;if(sporeUse==null)return;ShowSporeDetail();
            VisibleSpores(out int total);
            sporePrevious.interactable=!loading&&sporeView.offset>0;
            sporeNext.interactable=!loading&&sporeView.offset+sporeView.limit<total;
        }
        public void SporeHouseBusy(bool busy){sporeBusy=busy;if(sporeUse!=null)ShowSporeDetail();}
        public void SporeHouseError(string message){if(sporeMessage!=null)sporeMessage.text=message;}
    }
}
