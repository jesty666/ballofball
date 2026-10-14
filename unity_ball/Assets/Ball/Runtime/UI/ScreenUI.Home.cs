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
        private Image homePortrait,homeAvatar;
        private Text homeAccount,homeServer;
        private bool homeOnline;
        private RectTransform homeLayout;
        private GameObject homeBackdrop;

        public void Home(UnityAction play,UnityAction online=null,Action<GameMode> selectMode=null)
        {
            Clear(false);
            var sky=Box(root.transform,"HomeSky",Vector2.zero,Vector2.zero,Color.white);
            sky.anchorMin=Vector2.zero; sky.anchorMax=Vector2.one; sky.offsetMin=sky.offsetMax=Vector2.zero;
            sky.GetComponent<Image>().sprite=Art("Home/sky"); sky.GetComponent<Image>().raycastTarget=false;
            sky.SetAsFirstSibling(); homeBackdrop=sky.gameObject;
            homeLayout=new GameObject("HomeLayout",typeof(RectTransform),typeof(HomeLayoutFit)).GetComponent<RectTransform>();
            homeLayout.SetParent(page,false); homeLayout.sizeDelta=new Vector2(1600,720);
            homeLayout.gameObject.GetComponent<HomeLayoutFit>().Fit();
            homeOnline=false;

            HomeImage(homeLayout,"NicknameCloud","Home/classic_cloud",1014,316,760,485,Color.white);
            HomeImage(homeLayout,"GreenMascot","Home/classic_mascot_green",970,108,168,144,Color.white);
            HomeImage(homeLayout,"BlueMascot","Home/classic_mascot_blue",1305,233,94,94,Color.white);
            HomeImage(homeLayout,"PortraitIsland","Home/reference_island",470,513,440,168,Color.white);

            var rail=HomeBox(homeLayout,"Navigation",32,360,64,720,new Color(.36f,.57f,.32f,.68f));
            var gameTab=HomeButton(rail,"游戏",0,180,64,360,()=>CloseHomeModal(),new Color(.47f,.77f,.40f));
            gameTab.GetComponentInChildren<Text>().text="游\n戏"; gameTab.GetComponentInChildren<Text>().fontSize=28;
            var chatTab=HomeButton(rail,"聊天",0,-180,64,360,()=>LaunchHome(online),Color.clear);
            chatTab.GetComponentInChildren<Text>().text="聊\n天"; chatTab.GetComponentInChildren<Text>().fontSize=28;

            var profile=HomeBox(homeLayout,"ProfilePanel",300,70,430,88,new Color(.08f,.18f,.24f,.82f));
            SettingsPanel.Round(profile.GetComponent<Image>());
            var profileShadow=profile.gameObject.AddComponent<Shadow>();
            profileShadow.effectColor=new Color(0,.08f,.12f,.28f); profileShadow.effectDistance=new Vector2(0,3);
            HomeImage(homeLayout,"AvatarFrame","Home/avatar_frame",102,72,62,62,Color.white);
            homeAvatar=HomeBall(homeLayout,"Avatar",102,72,52);
            homeAccount=HomeText(homeLayout,PlayerIdentity.PlayerName,330,43,190,30,22,Color.white,TextAnchor.MiddleLeft);
            homeAccount.resizeTextForBestFit=true; homeAccount.resizeTextMinSize=14; homeAccount.resizeTextMaxSize=25;
            HomeImage(homeLayout,"Rank","rank_bronze",210,78,24,24,Color.white);
            HomeText(homeLayout,"青铜",250,78,70,24,17,Color.white,TextAnchor.MiddleLeft);
            HomeText(homeLayout,"★ ★",318,78,70,24,17,new Color(1f,.82f,.22f),TextAnchor.MiddleLeft);
            var experience=HomeBox(homeLayout,"Experience",210,108,260,7,new Color(.02f,.08f,.11f,.62f));
            experience.GetComponent<Image>().raycastTarget=false;
            HomeBox(experience,"ExperienceFill",0,0,156,7,new Color(1f,.79f,.16f,.98f)).GetComponent<Image>().raycastTarget=false;
            HomeShortcut("组队大厅","Home/party",1180,54,()=>LaunchHome(online));
            HomeShortcut("观战频道","Home/classic_watch",1360,54,()=>LaunchHome(online),false,true);
            HomeShortcut("找朋友","Home/classic_team",1450,54,()=>LaunchHome(online),false,true);
            var settings=HomeButton(homeLayout,"设置",1540,54,58,58,ShowSettings,Color.clear);
            HomeImage(settings.transform,"Gear","settings_icon",0,0,36,36,HomeInk,false);
            settings.GetComponentInChildren<Text>().gameObject.SetActive(false);

            HomeImage(homeLayout,"PortraitRing","Home/circle_mask",470,285,344,344,new Color(.14f,.28f,.22f,.95f));
            HomeImage(homeLayout,"PortraitInner","Home/circle_mask",470,285,234,234,new Color(.39f,.49f,.23f,.65f));
            homePortrait=HomeBall(homeLayout,"BallPreview",470,285,236);
            var portraitButton=homePortrait.gameObject.AddComponent<Button>(); portraitButton.targetGraphic=homePortrait;
            homePortrait.raycastTarget=true; portraitButton.onClick.AddListener(ShowHomeSkins);

            HomeText(homeLayout,"本轮昵称：",812,193,180,36,21,HomeInk,TextAnchor.MiddleLeft);
            var nameRect=HomeBox(homeLayout,"PlayerName",908,233,398,50,Color.white);
            nameRect.GetComponent<Image>().sprite=Art("Home/name_bg"); nameRect.GetComponent<Image>().color=new Color(.61f,.70f,.48f);
            SettingsPanel.Round(nameRect.GetComponent<Image>());
            playerNameInput=nameRect.gameObject.AddComponent<InputField>(); playerNameInput.targetGraphic=nameRect.GetComponent<Image>();
            var nameText=Label(nameRect,"",new Vector2(-25,0),new Vector2(320,46),27,Color.white);
            nameText.alignment=TextAnchor.MiddleLeft; playerNameInput.textComponent=nameText;
            playerNameInput.characterLimit=12; playerNameInput.text=PlayerIdentity.PlayerName;
            playerNameInput.onEndEdit.AddListener(value=> { PlayerIdentity.SetPlayerName(value); playerNameInput.SetTextWithoutNotify(PlayerIdentity.PlayerName); RefreshHomePortrait(); });
            var shuffle=HomeButton(nameRect,"更换昵称",171,0,46,46,()=> {
                string[] names={"指南针","番茄","西瓜","青蛙","塔坦","咕噜","足球"};
                playerNameInput.text=names[UnityEngine.Random.Range(0,names.Length)]; SaveHomeName(); RefreshHomePortrait();
            },Color.clear);
            HomeImage(shuffle.transform,"Shuffle","Home/classic_shuffle",0,0,33,33,Color.white,false); shuffle.GetComponentInChildren<Text>().gameObject.SetActive(false);
            HomeText(homeLayout,"服务器：",812,285,180,36,21,HomeInk,TextAnchor.MiddleLeft);
            var server=HomeButton(homeLayout,"服务器",908,326,398,50,()=>ShowHomeServers(online),new Color(.61f,.70f,.48f));
            homeServer=server.GetComponentInChildren<Text>(); homeServer.text="本地练习"; homeServer.alignment=TextAnchor.MiddleLeft;
            homeServer.rectTransform.anchoredPosition=new Vector2(-20,0);
            homeServer.rectTransform.sizeDelta=new Vector2(316,46); homeServer.fontSize=25;
            HomeImage(server.transform,"Dropdown","Home/classic_down",170,0,26,18,Color.white,false);
            var lobby=HomeButton(homeLayout,"联机大厅",1309,326,124,50,()=>LaunchHome(online),HomeGreen);
            lobby.GetComponentInChildren<Text>().fontSize=21;

            var start=HomeButton(homeLayout,"开始游戏",908,426,398,90,()=>LaunchHome(homeOnline?online:play),HomeGreen);
            start.GetComponentInChildren<Text>().text="开始比赛"; start.GetComponentInChildren<Text>().fontSize=42;

            HomeBottom("宠物岛","Home/classic_pets",470,ShowHomeSkins);
            HomeBottom("关系","Home/classic_relations",700,()=>LaunchHome(online));
            HomeBottom("排行榜","Home/classic_ranking",930,ShowHomeRank);
            HomeBottom("魔法屋","Home/classic_magic",1160,ShowHomeSkins);
            HomeShortcut("联机","Home/party",1484,580,()=>LaunchHome(online));
            HomeText(homeLayout,"球球实验场",1455,692,190,28,16,new Color(.30f,.43f,.27f,.72f));
            RefreshHomePortrait();
        }

        private RectTransform HomeBox(Transform parent,string name,float x,float y,float w,float h,Color color)
        {
            var rect=Box(parent,name,new Vector2(x,y),new Vector2(w,h),color);
            if(parent==homeLayout) { rect.anchorMin=rect.anchorMax=new Vector2(0,1); rect.anchoredPosition=new Vector2(x,-y); }
            return rect;
        }
        private Text HomeText(Transform parent,string value,float x,float y,float w,float h,int size,Color color,TextAnchor alignment=TextAnchor.MiddleCenter)
        {
            var text=Label(parent,value,new Vector2(x,y),new Vector2(w,h),size,color);
            if(parent==homeLayout) { text.rectTransform.anchorMin=text.rectTransform.anchorMax=new Vector2(0,1); text.rectTransform.anchoredPosition=new Vector2(x,-y); }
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
            var button=HomeButton(homeLayout,title,x,615,110,110,action,Color.clear);
            button.GetComponentInChildren<Text>().gameObject.SetActive(false);
            button.targetGraphic=HomeImage(button.transform,"Disc","Home/circle_mask",0,0,108,108,HomeGreen,false);
            HomeImage(button.transform,"OuterRing","Home/classic_ring",0,0,102,102,new Color(.94f,1f,.79f,.8f),false);
            HomeImage(button.transform,"InnerRing","Home/classic_ring",0,0,88,88,new Color(.94f,1f,.79f,.32f),false);
            HomeImage(button.transform,title+"Icon",resource,0,0,61,61,Color.white,false);
            HomeText(homeLayout,title,x,687,140,34,24,HomeInk);
        }
        private void SaveHomeName()
        { if(playerNameInput!=null) PlayerIdentity.SetPlayerName(playerNameInput.text); }
        private void LaunchHome(UnityAction action)
        { SaveHomeName(); if(action!=null) action(); }
        private void RefreshHomePortrait()
        {
            OfficialSkinCatalog.Skin skin; Sprite sprite=Art("ball_huihui_1");
            if(OfficialSkinCatalog.TryGet(PlayerIdentity.SkinId(0),out skin))
            {
                string key="home_skin_"+skin.id;
                if(!art.TryGetValue(key,out sprite))
                {
                    var texture=OfficialSkinCatalog.Atlas(skin.page); var uv=skin.UV;
                    sprite=Sprite.Create(texture,new Rect(uv.x*texture.width,uv.y*texture.height,uv.width*texture.width,uv.height*texture.height),new Vector2(.5f,.5f),100);
                    art.Add(key,sprite);
                }
            }
            homePortrait.sprite=homeAvatar.sprite=sprite; homeAccount.text=PlayerIdentity.PlayerName;
        }
        private bool CloseHomeModal()
        {
            if(homeOverlay==null) return false;
            homeOverlay.SetActive(false); UnityEngine.Object.Destroy(homeOverlay); homeOverlay=null; return true;
        }
        private RectTransform HomeModal(string title,float height=360)
        {
            CloseHomeModal();
            var dim=Box(page,"HomeModal",Vector2.zero,Vector2.zero,new Color(.10f,.20f,.14f,.5f));
            dim.anchorMin=Vector2.zero; dim.anchorMax=Vector2.one; dim.offsetMin=dim.offsetMax=Vector2.zero; homeOverlay=dim.gameObject;
            var panel=Box(dim,title,Vector2.zero,new Vector2(660,height),new Color(.96f,1f,.88f)); SettingsPanel.Round(panel.GetComponent<Image>());
            HomeText(panel,title,0,height*.5f-46,540,48,30,HomeInk);
            var close=HomeButton(panel,"关闭",284,height*.5f-35,44,44,()=>CloseHomeModal(),Color.clear);
            close.GetComponentInChildren<Text>().gameObject.SetActive(false);
            HomeImage(close.transform,"Close","settings_close",0,0,27,27,HomeInk,false); return panel;
        }
        private void ShowHomeServers(UnityAction online)
        {
            var panel=HomeModal("服务器");
            HomeButton(panel,"本地练习",0,36,510,64,()=> { homeOnline=false; homeServer.text="本地练习"; CloseHomeModal(); },HomeGreen);
            HomeButton(panel,"自建服务器",0,-45,510,64,online==null?null:(UnityAction)(()=> { homeOnline=true; homeServer.text="自建服务器"; CloseHomeModal(); }),HomeGreen);
        }
        private void ShowHomeActivities(UnityAction play,Action<GameMode> selectMode)
        {
            var panel=HomeModal("更多玩法",420);
            string[] titles={"自由模式","团战模式","练习模式"};
            for(int i=0;i<3;i++)
            {
                GameMode mode=(GameMode)i;
                HomeButton(panel,titles[i],0,75-i*82,510,64,()=>LaunchHome(selectMode==null?play:(UnityAction)(()=>selectMode(mode))),HomeGreen);
            }
        }
        private void ShowHomeSkins()
        {
            SaveHomeName(); var panel=HomeModal("魔法屋",520);
            var preview=HomeBall(panel,"SkinPreview",0,52,196);
            SkinMenu(panel,new Vector2(0,-96));
            var dropdown=panel.GetComponentInChildren<Dropdown>();
            UnityAction refresh=()=> { RefreshHomePortrait(); preview.sprite=homePortrait.sprite; };
            refresh(); dropdown.onValueChanged.AddListener(_=>refresh());
            HomeButton(panel,"确定",0,-191,340,56,()=>CloseHomeModal(),HomeGreen);
        }
        private void ShowHomeRank()
        {
            var panel=HomeModal("排行榜");
            HomeImage(panel,"RankEmblem","Home/ranking",0,18,96,96,Color.white,false);
            HomeText(panel,"暂无赛季排名",0,-70,500,42,24,HomeInk);
        }
    }

    internal sealed class HomeLayoutFit : MonoBehaviour
    {
        private Vector2 lastSize;
        public void Fit()
        {
            var rect=(RectTransform)transform; var parent=(RectTransform)rect.parent;
            Vector2 size=parent.rect.size;
            if(size==lastSize) return; lastSize=size;
            float scale=Mathf.Min(size.x/1600f,size.y/720f); rect.localScale=Vector3.one*scale;
        }
        private void LateUpdate() { Fit(); }
    }
}
