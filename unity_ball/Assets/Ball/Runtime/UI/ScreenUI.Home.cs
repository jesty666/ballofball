using System;
using Ball.Domain;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private static readonly Color HomeInk=new Color(.32f,.44f,.27f);
        private static readonly Color HomeGreen=new Color(.49f,.79f,.42f);
        private GameObject homeOverlay;
        private Image homeAvatar;
        private HomeLayoutFit homeFit;
        private bool homeProportional;
        private bool homeStretchWidth;
        private bool homeCentered;
        private Text homeAccount,homeServer,homeConnectionStatus;
        private bool homeServerHasReading;
        private bool homeOnline;
        private RectTransform homeLayout;
        private GameObject homeBackdrop;

        public void Home(UnityAction play,UnityAction online=null,Action<GameMode> selectMode=null,UnityAction relations=null,
            string accountUsername=null,UnityAction account=null,UnityAction onlinePlay=null,Action<GameMode> selectNetworkMode=null,UnityAction fans=null,UnityAction training=null)
        {
            homeRankings=null;
            homeSpectating=null;
            Clear(false);
            var sky=Box(root.transform,"HomeSky",Vector2.zero,Vector2.zero,Color.white);
            sky.anchorMin=Vector2.zero; sky.anchorMax=Vector2.one; sky.offsetMin=sky.offsetMax=Vector2.zero;
            sky.GetComponent<Image>().sprite=Art("Home/sky"); sky.GetComponent<Image>().raycastTarget=false;
            sky.SetAsFirstSibling(); homeBackdrop=sky.gameObject;
            homeLayout=new GameObject("HomeLayout",typeof(RectTransform),typeof(HomeLayoutFit)).GetComponent<RectTransform>();
            homeLayout.SetParent(page,false); homeLayout.sizeDelta=new Vector2(1600,900);
            homeFit=homeLayout.GetComponent<HomeLayoutFit>(); homeFit.ReferenceSize=new Vector2(1600,900);
            homeFit.ExpandWidth=true; homeFit.Fit();
            homeOnline=online!=null; homeProportional=true; homeStretchWidth=false; homeCentered=true;
            var cloud=HomeImage(homeLayout,"NicknameCloud","Home/classic_cloud",832,400,1300,650,Color.white);
            cloud.preserveAspect=false;

            homeProportional=homeStretchWidth=homeCentered=false;
            var rail=HomeBox(homeLayout,"Navigation",32,450,64,900,new Color(.36f,.57f,.32f,.68f));
            var gameTab=HomeButton(rail,"游戏",0,225,64,450,()=>CloseHomeModal(),new Color(.47f,.77f,.40f));
            gameTab.GetComponentInChildren<Text>().text="游\n戏"; gameTab.GetComponentInChildren<Text>().fontSize=30;
            var lobbyTab=HomeButton(rail,"联网大厅",0,-225,64,450,()=>LaunchHome(online),Color.clear);
            lobbyTab.GetComponentInChildren<Text>().text="联\n网\n大\n厅"; lobbyTab.GetComponentInChildren<Text>().fontSize=28;

            AddHomeProfile(accountUsername,account??online);
            var settings=HomeButton(homeLayout,"设置",1540,50,52,52,ShowSettings,Color.clear);
            homeFit.Place(settings.GetComponent<RectTransform>(),new Vector2(1540,-50),1,0);
            HomeImage(settings.transform,"Gear","settings_icon",0,0,34,34,HomeInk,false);
            settings.GetComponentInChildren<Text>().gameObject.SetActive(false);
            AddHomeCommunity(fans);
            AddHomeWallet();
            AddHomeSpectating();
            AddHomeUpdateHistory();

            // Keep one fixed-width group centred in the space beside the left
            // rail. Wide displays add equal margins instead of pulling items apart.
            homeProportional=homeCentered=true; homeStretchWidth=false;
            HomeText(homeLayout,"本轮昵称：",616,180,180,44,28,HomeInk,TextAnchor.MiddleLeft);
            HomeText(homeLayout,"最多14字",1050,180,176,44,19,HomeInk,TextAnchor.MiddleRight);
            var nameRect=HomeBox(homeLayout,"PlayerName",832,246,612,72,new Color(.59f,.68f,.46f));
            SettingsPanel.Round(nameRect.GetComponent<Image>());
            playerNameInput=nameRect.gameObject.AddComponent<InputField>(); playerNameInput.targetGraphic=nameRect.GetComponent<Image>();
            var nameText=Label(nameRect,"",Vector2.zero,Vector2.zero,35,Color.white);
            nameText.rectTransform.anchorMin=Vector2.zero; nameText.rectTransform.anchorMax=Vector2.one;
            nameText.rectTransform.offsetMin=new Vector2(22,6); nameText.rectTransform.offsetMax=new Vector2(-74,-6);
            nameText.alignment=TextAnchor.MiddleLeft; playerNameInput.textComponent=nameText;
            playerNameInput.characterLimit=PlayerIdentity.MaxStoredNameLength; playerNameInput.text=PlayerIdentity.PlayerName;
            playerNameInput.onValueChanged.AddListener(_=>FitHomeNickname());
            playerNameInput.onEndEdit.AddListener(value=> { PlayerIdentity.SetPlayerName(value); playerNameInput.SetTextWithoutNotify(PlayerIdentity.PlayerName); FitHomeNickname(); RefreshHomePortrait(); });
            var shuffle=HomeButton(nameRect,"更换昵称",0,0,60,60,()=> {
                playerNameInput.text=OfficialSkinCatalog.RandomNickname(playerNameInput.text); SaveHomeName(); RefreshHomePortrait();
            },Color.clear);
            Anchor(shuffle.GetComponent<RectTransform>(),new Vector2(1,.5f),new Vector2(-38,0));
            HomeImage(shuffle.transform,"Shuffle","Home/classic_shuffle",0,0,44,44,Color.white,false);
            shuffle.GetComponentInChildren<Text>().gameObject.SetActive(false);
            HomeText(homeLayout,"服务器：",616,315,180,44,28,HomeInk,TextAnchor.MiddleLeft);
            var server=HomeButton(homeLayout,"服务器",832,378,612,72,()=>ShowHomeServers(online),new Color(.59f,.68f,.46f));
            homeServer=server.GetComponentInChildren<Text>(); homeServer.name="HomeServerLatency"; homeServerHasReading=false;
            homeServer.text=homeOnline?"自建服务器 · 检测中…":"服务器未连接"; homeServer.alignment=TextAnchor.MiddleLeft; homeServer.supportRichText=false;
            homeServer.horizontalOverflow=HorizontalWrapMode.Overflow; homeServer.verticalOverflow=VerticalWrapMode.Truncate;
            homeServer.rectTransform.anchorMin=Vector2.zero; homeServer.rectTransform.anchorMax=Vector2.one;
            homeServer.rectTransform.offsetMin=new Vector2(22,6); homeServer.rectTransform.offsetMax=new Vector2(-74,-6); homeServer.fontSize=33;
            var down=HomeImage(server.transform,"Dropdown","Home/classic_down",0,0,38,26,Color.white,false);
            Anchor(down.rectTransform,new Vector2(1,.5f),new Vector2(-40,0));
            homeConnectionStatus=HomeText(homeLayout,"",832,461,612,24,16,HomeInk);
            homeConnectionStatus.name="HomeConnectionStatus";
            // Main actions always use network routes. A previous local mode
            // selection must never change the meaning of the home play button.
            var start=HomeButton(homeLayout,"开始游戏",739.5f,546,427,128,
                ()=>LaunchHome(onlinePlay??(selectNetworkMode==null?online:(UnityAction)(()=>selectNetworkMode(GameMode.Free)))),HomeGreen);
            start.GetComponentInChildren<Text>().text="开始比赛"; start.GetComponentInChildren<Text>().fontSize=58;
            var team=HomeButton(homeLayout,"团战模式",1052,546,172,128,
                ()=>LaunchHome(selectNetworkMode==null?online:(UnityAction)(()=>selectNetworkMode(GameMode.Teams))),HomeGreen);
            team.GetComponentInChildren<Text>().fontSize=26;
            team.GetComponentInChildren<Text>().rectTransform.anchoredPosition=new Vector2(0,-39);
            HomeImage(team.transform,"TeamIcon","Home/classic_team",0,20,65,65,Color.white,false);

            var trainingButton=HomeButton(homeLayout,"训练营",832,654,612,56,()=>LaunchHome(training),new Color(.39f,.65f,.34f));
            trainingButton.interactable=training!=null;trainingButton.GetComponentInChildren<Text>().text="训练营 · 单机练习";
            trainingButton.GetComponentInChildren<Text>().fontSize=26;
            HomeImage(trainingButton.transform,"TrainingTarget","Home/classic_ring",-250,0,36,36,Color.white,false);
            HomeImage(trainingButton.transform,"TrainingTargetInner","Home/classic_ring",-250,0,20,20,Color.white,false);
            HomeImage(trainingButton.transform,"TrainingTargetCenter","Home/circle_mask",-250,0,7,7,Color.white,false);

            homeStretchWidth=false;
            HomeBottom("关系","Home/classic_relations",552,()=>LaunchHome(relations??online));
            HomeBottom("排行榜","Home/classic_ranking",832,ShowHomeRank);
            HomeBottom("魔法屋","Home/classic_magic",1112,ShowHomeSkins);
            // The badge is created with the community header, before these
            // navigation discs. Draw it above every disc/ring/icon and keep
            // its independent fan-navigation hit target.
            if(homeBadgeObject!=null) homeBadgeObject.transform.SetAsLastSibling();
            homeFit.LayoutChanged=()=> { FitHomeNickname(); FitHomeServerLabel(); FitHomeProfile(); FitHomeFansNotice(); };
            FitHomeNickname(); FitHomeServerLabel(); FitHomeProfile(); FitHomeFansNotice();
            RefreshHomePortrait();
        }

        private void FitHomeNickname()
        {
            if(playerNameInput==null||playerNameInput.textComponent==null) return;
            var text=playerNameInput.textComponent;
            var settings=text.GetGenerationSettings(Vector2.zero);
            settings.fontSize=35; settings.resizeTextForBestFit=false;
            float width=text.cachedTextGeneratorForLayout.GetPreferredWidth(playerNameInput.text,settings)/text.pixelsPerUnit;
            float available=Mathf.Max(1,text.rectTransform.rect.width-4);
            text.fontSize=Mathf.Clamp(Mathf.FloorToInt(35*available/Mathf.Max(available,width)),20,35);
            // InputField crops its visible range before Text's automatic
            // best-fit runs. Measure the full nickname first, then recrop.
            playerNameInput.ForceLabelUpdate();
        }

        private void FitHomeServerLabel()
        {
            if(homeServer==null) return;
            var settings=homeServer.GetGenerationSettings(Vector2.zero);
            settings.fontSize=33; settings.resizeTextForBestFit=false;
            float width=homeServer.cachedTextGeneratorForLayout.GetPreferredWidth(homeServer.text,settings)/homeServer.pixelsPerUnit;
            float available=Mathf.Max(1,homeServer.rectTransform.rect.width-4);
            homeServer.fontSize=Mathf.Clamp(Mathf.FloorToInt(33*available/Mathf.Max(available,width)),22,33);
        }

        private RectTransform HomeBox(Transform parent,string name,float x,float y,float w,float h,Color color)
        {
            var rect=Box(parent,name,new Vector2(x,y),new Vector2(w,h),color);
            if(parent==homeLayout) homeFit.Place(rect,new Vector2(x,-y),homeCentered ? .5f : homeProportional ? x/1600f : 0,homeStretchWidth?w/1600f:0);
            return rect;
        }
        private Text HomeText(Transform parent,string value,float x,float y,float w,float h,int size,Color color,TextAnchor alignment=TextAnchor.MiddleCenter)
        {
            var text=Label(parent,value,new Vector2(x,y),new Vector2(w,h),size,color);
            if(parent==homeLayout) homeFit.Place(text.rectTransform,new Vector2(x,-y),homeCentered ? .5f : homeProportional ? x/1600f : 0,homeStretchWidth?w/1600f:0);
            text.alignment=alignment; return text;
        }
        private Image HomeImage(Transform parent,string name,string resource,float x,float y,float w,float h,Color color,bool layout=true)
        {
            var rect=HomeBox(parent,name,x,y,w,h,color);
            var image=rect.GetComponent<Image>(); image.sprite=Art(resource); image.preserveAspect=true; image.raycastTarget=false; return image;
        }
        private Image HomeBall(Transform parent,string name,float x,float y,float diameter)
        {
            var clip=HomeBox(parent,name+"Clip",x,y,diameter,diameter,Color.white);
            clip.GetComponent<Image>().sprite=Art("Home/circle_mask"); clip.GetComponent<Image>().raycastTarget=false;
            clip.gameObject.AddComponent<Mask>().showMaskGraphic=false;
            return HomeImage(clip,name,"ball_huihui_1",0,0,diameter,diameter,Color.white,false);
        }
        private Button HomeButton(Transform parent,string title,float x,float y,float w,float h,UnityAction action,Color color)
        {
            var rect=HomeBox(parent,title,x,y,w,h,color); SettingsPanel.Round(rect.GetComponent<Image>());
            var button=rect.gameObject.AddComponent<Button>(); button.targetGraphic=rect.GetComponent<Image>();
            var colors=button.colors; colors.highlightedColor=Color.white; colors.pressedColor=new Color(.82f,.93f,.75f); button.colors=colors;
            HomeText(rect,title,0,0,w-16,h-8,23,Color.white);
            button.interactable=action!=null; if(action!=null) button.onClick.AddListener(action); return button;
        }
        private void HomeShortcut(string title,string resource,float x,float y,UnityAction action,bool monochrome=false,bool inkIcon=false)
        {
            var button=HomeButton(homeLayout,title,x,y,70,62,action,Color.clear);
            button.GetComponentInChildren<Text>().gameObject.SetActive(false);
            if(monochrome)
            {
                HomeImage(button.transform,"ShortcutDisc","Home/circle_mask",0,0,52,52,new Color(.48f,.75f,.40f,.6f),false);
                HomeImage(button.transform,"ShortcutRing","Home/classic_ring",0,0,49,49,new Color(1f,1f,1f,.6f),false);
            }
            button.targetGraphic=HomeImage(button.transform,title+"Icon",resource,0,0,monochrome?30:52,monochrome?30:52,inkIcon?HomeInk:Color.white,false);
            HomeText(homeLayout,title,x,y+42,92,30,18,HomeInk);
        }
        private void HomeBottom(string title,string resource,float x,UnityAction action)
        {
            var button=HomeButton(homeLayout,title,x,772,148,148,action,Color.clear);
            button.GetComponentInChildren<Text>().gameObject.SetActive(false);
            button.targetGraphic=HomeImage(button.transform,"Disc","Home/circle_mask",0,0,146,146,HomeGreen,false);
            HomeImage(button.transform,"OuterRing","Home/classic_ring",0,0,138,138,new Color(.94f,1f,.79f,.8f),false);
            HomeImage(button.transform,"InnerRing","Home/classic_ring",0,0,120,120,new Color(.94f,1f,.79f,.32f),false);
            HomeImage(button.transform,title+"Icon",resource,0,0,82,82,Color.white,false);
            HomeText(homeLayout,title,x,870,180,44,28,HomeInk);
        }
        private void SaveHomeName()
        { if(playerNameInput!=null) PlayerIdentity.SetPlayerName(playerNameInput.text); }
        private void LaunchHome(UnityAction action)
        { SaveHomeName(); if(action!=null) action(); }
        public bool HomeVisible { get { return homeServer!=null&&homeServer.gameObject.activeInHierarchy; } }
        public void HomeNetworkStatus(string message) { if(homeConnectionStatus!=null) homeConnectionStatus.text=homeOnline?message:"服务器未连接"; }
        public void ResetHomeServerProbe()
        { homeServerHasReading=false; HomeServerProbe(0,false,checking:true); }
        public void HomeServerProbe(double milliseconds,bool reachable,bool checking=false,bool timedOut=false)
        {
            if(homeServer==null||!homeServer.gameObject.activeInHierarchy) return;
            if(!homeOnline) { homeServer.text="服务器未连接"; homeServerHasReading=false; }
            else if(checking) {
                // Keep the latest completed measurement visible during periodic background probes.
                if(homeServerHasReading) return;
                homeServer.text="自建服务器 · 检测中…";
            }
            else if(reachable&&!double.IsNaN(milliseconds)&&!double.IsInfinity(milliseconds)&&milliseconds>=0) {
                string quality=milliseconds<100?"优秀":milliseconds<200?"良好":milliseconds<400?"一般":"较慢";
                string value=milliseconds<1?"<1":Math.Round(milliseconds).ToString("0",System.Globalization.CultureInfo.InvariantCulture);
                homeServer.text="自建服务器 "+value+" ms（"+quality+"）"; homeServerHasReading=true;
            }
            else { homeServer.text=timedOut?"自建服务器 · 检测超时":"自建服务器 · 暂不可达"; homeServerHasReading=false; }
            FitHomeServerLabel();
        }
        private int homeAccountAvatarSkinId;
        public void HomeAccountAvatar(int skinId)
        { homeAccountAvatarSkinId=skinId;RefreshHomePortrait(); }
        private void RefreshHomePortrait()
        { if(homeAvatar!=null) SetAccountAvatar(homeAvatar,homeAccountAvatarSkinId); }
        private bool CloseHomeModal()
        {
            recoveryDismiss=null;
            if(homeOverlay==null) return false;
            relationsModalStatus=null;
            homeOverlay.SetActive(false); UnityEngine.Object.Destroy(homeOverlay); homeOverlay=null; return true;
        }
        private RectTransform HomeModal(string title,float height=360,float width=660)
        {
            CloseHomeModal();
            var dim=Box(page,"HomeModal",Vector2.zero,Vector2.zero,new Color(.10f,.20f,.14f,.5f));
            dim.anchorMin=Vector2.zero; dim.anchorMax=Vector2.one; dim.offsetMin=dim.offsetMax=Vector2.zero; homeOverlay=dim.gameObject;
            var panel=Box(dim,title,Vector2.zero,new Vector2(width,height),new Color(.96f,1f,.88f)); SettingsPanel.Round(panel.GetComponent<Image>());
            HomeText(panel,title,0,height*.5f-46,width-120,48,30,HomeInk);
            var close=HomeButton(panel,"关闭",width*.5f-46,height*.5f-35,44,44,()=>CloseHomeModal(),Color.clear);
            close.GetComponentInChildren<Text>().gameObject.SetActive(false);
            HomeImage(close.transform,"Close","settings_close",0,0,27,27,HomeInk,false); return panel;
        }
        private void ShowHomeServers(UnityAction online)
        {
            var panel=HomeModal("服务器");
            HomeButton(panel,"自建服务器",0,36,510,64,online==null?null:(UnityAction)(()=>CloseHomeModal()),HomeGreen);
            HomeText(panel,"自由模式 · 最多50人 · 12分钟",0,-40,620,36,23,HomeInk);
            HomeText(panel,"团战模式 · 8支队伍，每队5人 · 12分钟",0,-84,680,36,22,HomeInk);
        }
        private void ShowHomeSkins()
        {
            if(homeSpores!=null){SaveHomeName();homeSpores();return;}
            SaveHomeName(); var panel=HomeModal("魔法屋",520);
            var preview=HomeBall(panel,"SkinPreview",0,52,196);
            SkinMenu(panel,new Vector2(0,-96));
            var dropdown=panel.GetComponentInChildren<Dropdown>();
            UnityAction refresh=()=> { RefreshHomePortrait(); preview.sprite=homeAvatar.sprite; };
            refresh(); dropdown.onValueChanged.AddListener(_=>refresh());
            HomeButton(panel,"确定",0,-191,340,56,()=>CloseHomeModal(),HomeGreen);
        }
        private void ShowHomeRank()
        {
            if(TryOpenHomeRankings()) return;
            var panel=HomeModal("段位与排行",530,960);
            string suffix=homeCurrentRank==null?"":" · "+homeCurrentRank.points+(homeCurrentRank.rulesVersion>=2?" 累计星":" 分");
            var rankText=HomeText(panel,homeCurrentRank==null?"登录后查看当前段位":homeCurrentRank.label+suffix,0,128,850,50,34,HomeInk);
            RankBadge.AttachComposite(rankText,homeCurrentRank?.label,"",suffix,homeCurrentRank);
            HomeText(panel,"青铜 → 白银 → 黄金 → 白金 → 钻石 → 大师 → 王者 → 超神",0,52,870,60,24,HomeInk);
            HomeText(panel,"青铜至白金：完成有效匹配 +1 星，5 星晋级。\n钻石／大师／王者：各分 5→1 段，每段 5 星；不扣星。\n自由模式上星名次：前25／前10／前3；团战：前4／前3／前2。\n超神仅第1名 +1 星。提前退出、自建房不计星。",0,-60,860,152,21,HomeInk);
            HomeText(panel,"每局结束后会展示本局的最终排行榜。",0,-183,850,45,24,HomeInk);
        }
    }

    internal sealed class HomeLayoutFit : MonoBehaviour
    {
        public Vector2 ReferenceSize=new Vector2(1600,720);
        public bool ExpandWidth;
        public Action LayoutChanged;
        private Vector2 lastSize;
        private float logicalWidth;
        private sealed class Placement { public RectTransform Rect; public Vector2 Position,Size; public float PositionWeight,WidthWeight; }
        private readonly System.Collections.Generic.List<Placement> placements=new System.Collections.Generic.List<Placement>();
        public void Place(RectTransform child,Vector2 position,float positionWeight,float widthWeight)
        {
            var item=placements.Find(value=>value.Rect==child);
            if(item==null) { item=new Placement { Rect=child,Size=child.sizeDelta }; placements.Add(item); }
            item.Position=position; item.PositionWeight=positionWeight; item.WidthWeight=widthWeight;
            Apply(item);
        }
        private void Apply(Placement item)
        {
            if(item.Rect==null) return;
            float extra=logicalWidth-ReferenceSize.x;
            item.Rect.anchorMin=item.Rect.anchorMax=new Vector2(0,1);
            item.Rect.anchoredPosition=item.Position+new Vector2(extra*item.PositionWeight,0);
            item.Rect.sizeDelta=item.Size+new Vector2(extra*item.WidthWeight,0);
        }
        public void Fit()
        {
            var rect=(RectTransform)transform; var parent=(RectTransform)rect.parent;
            Vector2 size=parent.rect.size;
            if(size==lastSize) return; lastSize=size;
            float scale=Mathf.Min(size.x/ReferenceSize.x,size.y/ReferenceSize.y);
            if(scale<=0) return;
            logicalWidth=ExpandWidth?size.x/scale:ReferenceSize.x;
            rect.sizeDelta=new Vector2(logicalWidth,ReferenceSize.y); rect.localScale=Vector3.one*scale;
            foreach(var item in placements) Apply(item);
            LayoutChanged?.Invoke();
        }
        private void LateUpdate() { Fit(); }
    }
}
