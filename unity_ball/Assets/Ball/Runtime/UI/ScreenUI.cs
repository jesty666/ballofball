using System;
using Ball.Domain;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI : IDisposable
    {
        // The official control keeps the thumb around 56% of the ring
        // diameter. Keep this shared ratio for the live control and editor.
        private const float JoystickKnobRatio = .56f;
        private readonly GameObject root;
        private readonly Font font;
        private RectTransform page;
        private readonly RectTransform safeArea;
        private Rect lastSafeArea;
        private int lastWidth, lastHeight;
        private Text clock, mass, performance;
        private Text respawn;
        private InputField playerNameInput;
        private readonly Text[] rankingRows=new Text[11];
        private readonly Text[] rankingPlaces=new Text[11];
        private readonly Image[] rankingBadges=new Image[11];
        private readonly RectTransform[] rankingEntries=new RectTransform[11];
        private RectTransform rankingPanel;
        private Text rankingFooter;
        private bool rankingExpanded=true;
        private readonly int[] rankingOrder=new int[64];
        private GameObject settingsOverlay;
        private UnityAction settingsExitGame;
        private GameObject pauseOverlay;
        private UnityAction exitConfirmDismiss;
        public bool HasSettings { get { return settingsOverlay!=null; } }
        public bool CloseTopModal()
        {
            if(appUpdateOverlay!=null){appUpdateDismiss?.Invoke();return true;}
            if(DismissRecoveryDialog()) return true;
            if(exitConfirmDismiss!=null){var dismiss=exitConfirmDismiss;exitConfirmDismiss=null;dismiss();return true;}
            if(messageComposer!=null)
            {messageComposer.gameObject.SetActive(false);UnityEngine.Object.Destroy(messageComposer.gameObject);messageComposer=null;return true;}
            if(networkAuthBack!=null) {
                var back=networkAuthBack; networkAuthBack=null; CloseHomeModal(); back(); return true;
            }
            if(settingsOverlay==null) return CloseHomeModal();
            var editor=settingsOverlay.GetComponentInChildren<ControlLayoutEditor>();
            if(editor!=null) editor.Cancel(); else settingsOverlay.GetComponent<SettingsPanel>().Close();
            return true;
        }
        private RectTransform stickRect,knobRect,splitRect,feedRect,stickActivationRect;
        private VirtualStick stickHandler;
        private static readonly Color Ink = new Color(.09f,.17f,.20f);
        private static readonly Color Accent = new Color(.07f,.55f,.41f);
        private static readonly Color Background = new Color(.94f,.97f,.97f);
        public ScreenUI()
        {
            root = new GameObject("ApplicationUI",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler),typeof(GraphicRaycaster));
            root.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            CanvasScaler scaler=root.GetComponent<CanvasScaler>(); scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution=new Vector2(1280,720); scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;
            safeArea=new GameObject("SafeArea",typeof(RectTransform)).GetComponent<RectTransform>();
            safeArea.SetParent(root.transform,false); UpdateSafeArea();
            font=Resources.Load<Font>("Fonts/yuehei");
            if(font==null) font=Resources.Load<Font>("Fonts/NotoSansSC-Regular");
            if(font==null) font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if(EventSystem.current==null) new GameObject("EventSystem",typeof(EventSystem),typeof(OfficialStandaloneInputModule));
            else OfficialStandaloneInputModule.Configure(EventSystem.current);
            ControlSettings.ApplyJoystickDragThreshold();
        }
        private void Clear(bool background=true)
        {
            ResetNetworkHudMessage();
            if(homeBackdrop!=null) { homeBackdrop.SetActive(false); UnityEngine.Object.Destroy(homeBackdrop); homeBackdrop=null; }
            if(page!=null) { page.gameObject.SetActive(false); UnityEngine.Object.Destroy(page.gameObject); }
            page=Box(safeArea,"Page",Vector2.zero,Vector2.zero,new Color(0,0,0,0));
            page.anchorMin=Vector2.zero; page.anchorMax=Vector2.one; page.offsetMin=Vector2.zero; page.offsetMax=Vector2.zero;
            Image image=page.GetComponent<Image>(); image.color=background?Background:Color.clear; image.raycastTarget=background;
            pauseOverlay=null; settingsExitGame=null; trainingCampHud=false;
            homeOverlay=null; recoveryDismiss=null;
            networkAuthBack=null;
            settingsOverlay=null; stickRect=knobRect=splitRect=feedRect=null; stickHandler=null;
            ClearIngestionBanners();
            ClearTeammateDirections();
            if(appUpdateOverlay!=null)appUpdateOverlay.transform.SetAsLastSibling();
        }
        public void UpdateSafeArea()
        {
            if(appUpdateOverlay!=null)appUpdateOverlay.transform.SetAsLastSibling();
            if(Screen.width==0 || Screen.height==0) return;
            Rect area=Screen.safeArea;
            if(area==lastSafeArea&&Screen.width==lastWidth&&Screen.height==lastHeight) return;
            lastSafeArea=area; lastWidth=Screen.width; lastHeight=Screen.height;
            safeArea.anchorMin=new Vector2(area.xMin/Screen.width,area.yMin/Screen.height);
            safeArea.anchorMax=new Vector2(area.xMax/Screen.width,area.yMax/Screen.height);
            safeArea.offsetMin=safeArea.offsetMax=Vector2.zero;
        }
        private static void Anchor(RectTransform rect, Vector2 anchor, Vector2 offset)
        { rect.anchorMin=rect.anchorMax=anchor; rect.anchoredPosition=offset; }
        private RectTransform Box(Transform parent,string name,Vector2 position,Vector2 size,Color color)
        {
            GameObject go=new GameObject(name,typeof(RectTransform),typeof(Image)); go.transform.SetParent(parent,false);
            RectTransform rect=go.GetComponent<RectTransform>(); rect.anchorMin=rect.anchorMax=new Vector2(.5f,.5f); rect.sizeDelta=size; rect.anchoredPosition=position;
            go.GetComponent<Image>().color=color; return rect;
        }
        private Text Label(Transform parent,string value,Vector2 position,Vector2 size,int fontSize,Color? color=null)
        {
            GameObject go=new GameObject("Label",typeof(RectTransform),typeof(Text)); go.transform.SetParent(parent,false);
            RectTransform rect=go.GetComponent<RectTransform>(); rect.anchorMin=rect.anchorMax=new Vector2(.5f,.5f); rect.sizeDelta=size; rect.anchoredPosition=position;
            Text text=go.GetComponent<Text>(); text.font=font; text.text=value; text.fontSize=fontSize; text.color=color??Ink;
            text.alignment=TextAnchor.MiddleCenter; text.raycastTarget=false; text.horizontalOverflow=HorizontalWrapMode.Wrap; return text;
        }
        private InputField NameField(Transform parent,Vector2 position)
        {
            RectTransform rect=Box(parent,"PlayerName",position,new Vector2(340,52),new Color(1f,1f,1f,.92f));
            SettingsPanel.Round(rect.GetComponent<Image>());
            InputField field=rect.gameObject.AddComponent<InputField>(); field.targetGraphic=rect.GetComponent<Image>();
            Text text=Label(rect,"",Vector2.zero,new Vector2(312,44),22,Ink); text.alignment=TextAnchor.MiddleLeft;
            text.raycastTarget=false; field.textComponent=text; field.text=PlayerIdentity.PlayerName;
            Text placeholder=Label(rect,"输入本局名称",Vector2.zero,new Vector2(312,44),22,new Color(.38f,.45f,.45f,.75f));
            placeholder.alignment=TextAnchor.MiddleLeft; placeholder.raycastTarget=false; field.placeholder=placeholder;
            return field;
        }
        private Button Button(Transform parent,string value,Vector2 position,Vector2 size,UnityAction action,bool primary=false)
        {
            RectTransform rect=Box(parent,value,position,size,primary?Accent:Color.white);
            SettingsPanel.Round(rect.GetComponent<Image>());
            Button button=rect.gameObject.AddComponent<Button>(); button.targetGraphic=rect.GetComponent<Image>();
            ColorBlock colors=button.colors; colors.highlightedColor=new Color(.84f,.93f,.90f); colors.pressedColor=new Color(.64f,.80f,.74f); button.colors=colors;
            Label(rect,value,Vector2.zero,size-new Vector2(16,8),24,primary?Color.white:Ink);
            if(action!=null) button.onClick.AddListener(action); return button;
        }
        public void Splash()
        {
            ShowLaunchPage();
        }
        private void Motif(Transform parent,Vector2 position)
        {
            for(int i=0;i<5;i++)
            {
                RectTransform circle=Box(parent,"Cell",position+new Vector2((i-2)*62,Mathf.Sin(i)*22),new Vector2(40+i*4,40+i*4),new[]{Accent,new Color(.98f,.63f,.25f),new Color(.57f,.47f,.86f),new Color(.95f,.4f,.56f),new Color(.28f,.65f,.94f)}[i]);
                circle.GetComponent<Image>().sprite=Art("ball_huihui_1");
            }
        }
        private static Sprite circleSprite;
        private readonly System.Collections.Generic.Dictionary<string,Sprite> art=new System.Collections.Generic.Dictionary<string,Sprite>();
        private Sprite Art(string name)
        {
            Sprite sprite;
            if(art.TryGetValue(name,out sprite)) return sprite;
            Texture2D texture=Resources.Load<Texture2D>("Art/"+name);
            if(texture==null) throw new InvalidOperationException("Missing art: "+name);
            Vector4 border=Vector4.zero;
            if(name=="settings_panel_bg"||name=="settings_selected_bg"||name=="settings_row_bg")
            {
                float edge=Mathf.Min(texture.width,texture.height)*.3f;
                border=new Vector4(edge,edge,edge,edge);
            }
            sprite=Sprite.Create(texture,new Rect(0,0,texture.width,texture.height),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect,border);
            art.Add(name,sprite); return sprite;
        }
        private void Sky()
        {
            RectTransform background=Box(page,"GodotSky",Vector2.zero,Vector2.zero,Color.white);
            background.anchorMin=Vector2.zero; background.anchorMax=Vector2.one;
            background.offsetMin=background.offsetMax=Vector2.zero;
            background.GetComponent<Image>().sprite=Art("home_sky");
            background.GetComponent<Image>().raycastTarget=false;
            background.SetAsFirstSibling();
        }
        private void TextureButton(Button button,string name)
        {
            button.GetComponent<Image>().sprite=Art(name); button.GetComponent<Image>().type=Image.Type.Simple; button.GetComponent<Image>().color=Color.white;
            foreach(Text label in button.GetComponentsInChildren<Text>()) label.gameObject.SetActive(false);
        }
        private static Sprite CircleSprite()
        {
            if(circleSprite!=null) return circleSprite;
            Texture2D texture=new Texture2D(64,64,TextureFormat.RGBA32,false);
            Color[] pixels=new Color[4096];
            for(int y=0;y<64;y++) for(int x=0;x<64;x++) { float d=new Vector2(x-31.5f,y-31.5f).magnitude; pixels[y*64+x]=new Color(1,1,1,Mathf.Clamp01(32-d)); }
            texture.SetPixels(pixels); texture.Apply(); circleSprite=Sprite.Create(texture,new Rect(0,0,64,64),new Vector2(.5f,.5f)); return circleSprite;
        }
        private void SkinMenu(Transform parent,Vector2 position)
        {
            RectTransform rect=Box(parent,"SkinMenu",position,new Vector2(340,46),Color.white);
            SettingsPanel.Round(rect.GetComponent<Image>());
            var dropdown=rect.gameObject.AddComponent<Dropdown>();
            dropdown.targetGraphic=rect.GetComponent<Image>();
            Text caption=Label(rect,"",new Vector2(-12,0),new Vector2(290,42),20,Ink);
            caption.alignment=TextAnchor.MiddleLeft;
            dropdown.captionText=caption;
            Label(rect,"v",new Vector2(150,0),new Vector2(24,30),20,Ink);
            RectTransform template=Box(rect,"Template",Vector2.zero,new Vector2(340,260),Color.white);
            template.anchorMin=template.anchorMax=new Vector2(.5f,1);
            template.pivot=new Vector2(.5f,0); template.anchoredPosition=new Vector2(0,4);
            var scroll=template.gameObject.AddComponent<ScrollRect>(); scroll.horizontal=false;
            RectTransform viewport=Box(template,"Viewport",Vector2.zero,Vector2.zero,Color.white);
            viewport.anchorMin=Vector2.zero; viewport.anchorMax=Vector2.one; viewport.offsetMin=viewport.offsetMax=Vector2.zero;
            viewport.gameObject.AddComponent<Mask>().showMaskGraphic=false;
            RectTransform content=new GameObject("Content",typeof(RectTransform)).GetComponent<RectTransform>();
            content.SetParent(viewport,false); content.anchorMin=new Vector2(0,1); content.anchorMax=Vector2.one;
            content.pivot=new Vector2(.5f,1); content.sizeDelta=new Vector2(0,42); content.anchoredPosition=Vector2.zero;
            scroll.viewport=viewport; scroll.content=content; scroll.movementType=ScrollRect.MovementType.Clamped;
            RectTransform item=Box(content,"Item",Vector2.zero,new Vector2(340,42),new Color(.90f,.96f,.93f));
            item.anchorMin=new Vector2(0,.5f); item.anchorMax=new Vector2(1,.5f); item.sizeDelta=new Vector2(0,42);
            Toggle toggle=item.gameObject.AddComponent<Toggle>(); toggle.targetGraphic=item.GetComponent<Image>(); toggle.graphic=item.GetComponent<Image>();
            Text label=Label(item,"",Vector2.zero,new Vector2(318,40),20,Ink); label.alignment=TextAnchor.MiddleLeft;
            dropdown.itemText=label; dropdown.template=template;
            var options=new System.Collections.Generic.List<Dropdown.OptionData>();
            options.Add(new Dropdown.OptionData("按名字匹配"));
            int selected=0;
            for(int i=0;i<OfficialSkinCatalog.Skins.Length;i++)
            {
                int id=OfficialSkinCatalog.Skins[i].id;
                options.Add(new Dropdown.OptionData(OfficialSkinCatalog.Title(id)+"  ·  "+id));
                if(id==PlayerIdentity.SelectedSkinId) selected=i+1;
            }
            dropdown.options=options; dropdown.value=selected; dropdown.RefreshShownValue();
            dropdown.onValueChanged.AddListener(index=>PlayerIdentity.SelectSkin(index==0?-1:OfficialSkinCatalog.Skins[index-1].id));
            template.gameObject.SetActive(false);
        }
        private void ShowSettings()
        {
            if(settingsOverlay!=null) return;
            stickHandler?.ReleaseForUI();
            splitRect?.GetComponent<HoldButton>()?.Stop();
            feedRect?.GetComponent<HoldButton>()?.Stop();
            RectTransform dim=Box(page,"Settings",Vector2.zero,Vector2.zero,new Color(.06f,.12f,.09f,.45f));
            dim.anchorMin=Vector2.zero; dim.anchorMax=Vector2.one; dim.offsetMin=dim.offsetMax=Vector2.zero; settingsOverlay=dim.gameObject;
            dim.gameObject.AddComponent<SettingsPanel>().Initialize(font,Art,()=> { settingsOverlay=null; ApplyControlLayout(); },settingsExitGame==null?(Action)null:()=>settingsExitGame());
        }
        private void ApplyControlLayout()
        {
            if(stickRect==null) return;
            stickHandler.ReleaseForUI();
            Vector2 position=ControlSettings.ConstrainPosition(0,ControlSettings.Size(0),ControlSettings.Position(0),page.rect.size);
            // The stick's parent covers half the safe-area width.
            stickRect.anchorMin=stickRect.anchorMax=new Vector2(position.x*2,position.y);
            stickRect.anchoredPosition=Vector2.zero; stickRect.sizeDelta=Vector2.one*ControlSettings.Size(0);
            knobRect.sizeDelta=stickRect.sizeDelta*JoystickKnobRatio;
            stickRect.gameObject.SetActive(ControlSettings.FixedStick);
            if(stickActivationRect!=null)
            {
                stickActivationRect.anchorMin=Vector2.zero; stickActivationRect.anchorMax=ControlSettings.FullscreenStick?Vector2.one:new Vector2(.5f,1);
                stickActivationRect.offsetMin=stickActivationRect.offsetMax=Vector2.zero; stickActivationRect.SetAsFirstSibling();
            }
            Color stickColor=Color.white; stickColor.a=ControlSettings.JoystickOpacity*.01f;
            stickRect.GetComponent<Image>().color=stickColor; knobRect.GetComponent<Image>().color=stickColor;
            Anchor(splitRect,ControlSettings.ConstrainPosition(1,ControlSettings.Size(1),ControlSettings.Position(1),page.rect.size),Vector2.zero); splitRect.sizeDelta=Vector2.one*ControlSettings.Size(1);
            Anchor(feedRect,ControlSettings.ConstrainPosition(2,ControlSettings.Size(2),ControlSettings.Position(2),page.rect.size),Vector2.zero); feedRect.sizeDelta=Vector2.one*ControlSettings.Size(2);
        }
        public void Modes(Action<GameMode> select,UnityAction back)
        {
            Clear(); Sky(); Label(page,"选择模式",new Vector2(0,230),new Vector2(600,65),36);
            string[] names={"自由模式","团战模式","练习模式"}; string[] subtitles={"50 人 · 各自为战","8 支队伍 · 每队 5 人","6 人 · 轻量练习"};
            for(int i=0;i<3;i++)
            {
                GameMode mode=(GameMode)i; float x=(i-1)*340;
                Label(page,names[i],new Vector2(x,65),new Vector2(310,55),30);
                Label(page,subtitles[i],new Vector2(x,5),new Vector2(310,50),20);
                Label(page,i==2?"15:00":"12:00",new Vector2(x,-50),new Vector2(300,45),24,Accent);
                Button(page,"进入",new Vector2(x,-125),new Vector2(250,58),()=>select(mode),true);
            }
            Button(page,"返回主页",new Vector2(0,-260),new Vector2(240,52),back);
        }
        public void Gameplay(GameInput input,UnityAction pause)
        {
            Clear(false);
            settingsExitGame=null;
            respawn=Label(page,"",new Vector2(0,75),new Vector2(520,70),30,Color.white);
            respawn.gameObject.SetActive(false);
            RectTransform weight=Box(page,"Weight",Vector2.zero,new Vector2(190,38),new Color(0,0,0,.5f));
            SettingsPanel.Round(weight.GetComponent<Image>());
            Anchor(weight,new Vector2(0,1),new Vector2(105,-28)); weight.GetComponent<Image>().raycastTarget=false;
            mass=Label(weight,"积分: 50",Vector2.zero,new Vector2(174,36),20,Color.white); mass.alignment=TextAnchor.MiddleLeft;
            clock=Label(page,"15:00",Vector2.zero,new Vector2(150,40),22,new Color(.92f,.94f,.8f));
            Anchor((RectTransform)clock.transform,new Vector2(.5f,1),new Vector2(0,-27));
            BuildIngestionBanners();
            RectTransform ranking=Box(page,"Leaderboard",Vector2.zero,new Vector2(224,290),new Color(0,0,0,.46f));
            rankingPanel=ranking; rankingExpanded=true;
            SettingsPanel.Round(ranking.GetComponent<Image>());
            ranking.pivot=new Vector2(1,1);
            Anchor(ranking,new Vector2(1,1),new Vector2(-12,-12)); ranking.GetComponent<Image>().raycastTarget=false;
            Text title=Label(ranking,"排行榜",Vector2.zero,new Vector2(122,30),18,new Color(.8f,.8f,.8f));
            Anchor((RectTransform)title.transform,new Vector2(0,1),new Vector2(76,-19)); title.alignment=TextAnchor.MiddleLeft;
            RectTransform fold=Box(ranking,"CollapseLeaderboard",Vector2.zero,new Vector2(30,30),Color.clear);
            Anchor(fold,new Vector2(0,1),new Vector2(156,-19));
            Text caret=Label(fold,"▾",Vector2.zero,new Vector2(30,30),20,new Color(.8f,.8f,.8f));
            fold.gameObject.AddComponent<Button>().onClick.AddListener(()=> { rankingExpanded=!rankingExpanded; caret.text=rankingExpanded?"▾":"▸"; });
            Button gear=Button(ranking,"设置",Vector2.zero,new Vector2(30,30),()=> { pause(); ShowSettings(); });
            gameplaySettingsButton=gear;
            Anchor((RectTransform)gear.transform,new Vector2(1,1),new Vector2(-22,-19));
            TextureButton(gear,"settings_icon");
            for(int i=0;i<rankingRows.Length;i++)
            {
                RectTransform row=Box(ranking,"RankRow"+i,Vector2.zero,new Vector2(206,22),Color.clear);
                row.GetComponent<Image>().raycastTarget=false; rankingEntries[i]=row;
                Anchor(row,new Vector2(0,1),new Vector2(112,-49-i*22));
                RectTransform badge=Box(row,"RankBadge",new Vector2(-88,0),new Vector2(25,20),Color.white);
                rankingBadges[i]=badge.GetComponent<Image>(); rankingBadges[i].raycastTarget=false; rankingBadges[i].preserveAspect=true;
                rankingPlaces[i]=Label(row,"",new Vector2(-88,0),new Vector2(28,22),16,new Color(.84f,.84f,.84f));
                rankingRows[i]=Label(row,"",new Vector2(18,0),new Vector2(163,22),17,Color.white);
                rankingRows[i].alignment=TextAnchor.MiddleLeft;
                rankingRows[i].verticalOverflow=VerticalWrapMode.Truncate;
            }
            rankingFooter=Label(ranking,"",Vector2.zero,new Vector2(200,28),15,new Color(.78f,.78f,.78f));
            rankingFooter.name="MatchPopulation";
            rankingFooter.alignment=TextAnchor.MiddleLeft;
            Anchor((RectTransform)rankingFooter.transform,new Vector2(0,0),new Vector2(112,17));
            performance=Label(page,"",Vector2.zero,new Vector2(270,30),14,new Color(.7f,.7f,.7f));
            Anchor((RectTransform)performance.transform,new Vector2(0,1),new Vector2(145,-68));
            RectTransform stick=Box(page,"Joystick",new Vector2(-485,-230),new Vector2(200,200),Color.white); stick.GetComponent<Image>().sprite=Art("joystick_ring");
            Anchor(stick,new Vector2(0,0),new Vector2(180,150));
            RectTransform activation=Box(page,"StickArea",Vector2.zero,Vector2.zero,Color.clear);
            activation.anchorMin=Vector2.zero; activation.anchorMax=new Vector2(.5f,1);
            activation.offsetMin=activation.offsetMax=Vector2.zero;
            activation.SetAsFirstSibling();
            stickActivationRect=activation;
            stick.SetParent(activation,false); stick.anchorMin=stick.anchorMax=new Vector2(.5f,.5f);
            RectTransform knob=Box(stick,"Knob",Vector2.zero,Vector2.one*140*JoystickKnobRatio,Color.white); knob.GetComponent<Image>().sprite=Art("joystick_knob"); knob.GetComponent<Image>().raycastTarget=false;
            stick.GetComponent<Image>().raycastTarget=false;
            VirtualStick handler=activation.gameObject.AddComponent<VirtualStick>(); handler.InputSource=input; handler.Knob=knob; handler.Ring=stick;
            stick.gameObject.SetActive(false);
            input.Stopped=handler.Stop;
            Button split=Button(page,"分裂",new Vector2(505,-220),new Vector2(118,118),null,true); split.GetComponent<Image>().sprite=CircleSprite();
            var splitHold=split.gameObject.AddComponent<HoldButton>();
            splitHold.Held=value=> { if(value&&!ControlSettings.SplitOnRelease) input.RequestSplit(); };
            splitHold.Clicked=()=> { if(ControlSettings.SplitOnRelease) input.RequestSplit(); };
            input.Stopped+=splitHold.Stop;
            Anchor((RectTransform)split.transform,new Vector2(1,0),new Vector2(-135,140));
            TextureButton(split,"split_button");
            Button feed=Button(page,"吐球",new Vector2(355,-255),new Vector2(100,100),null); feed.GetComponent<Image>().sprite=CircleSprite();
            Anchor((RectTransform)feed.transform,new Vector2(1,0),new Vector2(-285,105));
            TextureButton(feed,"feed_button");
            var feedHold=feed.gameObject.AddComponent<HoldButton>();
            feedHold.Held=input.SetFeedPressed;feedHold.Clicked=input.ClickFeed; input.Stopped+=feedHold.Stop;
            stickRect=stick; knobRect=knob; splitRect=(RectTransform)split.transform; feedRect=(RectTransform)feed.transform; stickHandler=handler;
            ApplyControlLayout();
        }
        public void UpdateHud(MatchSimulation simulation,float fps,float milliseconds)
        {
            int humans=0;for(int owner=0;owner<simulation.Config.Players;owner++)if(simulation.IsHumanControlled(owner))humans++;
            UpdateHud(simulation,simulation.PlayerMass,simulation.Remaining,simulation.RespawnRemaining(0),0,humans,0,fps);
        }
        public void UpdateHud(Ball.Network.ReplicatedScene simulation,float fps)
        { UpdateHud(simulation,simulation.PlayerMass,simulation.Remaining,simulation.RespawnRemaining(simulation.ObservedSlot),simulation.ObservedSlot,simulation.HumanPlayerCount,simulation.Feedback.SpectatorCount,fps); }
        private void UpdateHud(IMatchReadModel simulation,float[] playerMass,float remaining,float respawnRemaining,int self,int humans,int spectators,float fps)
        {
            TeamPresentation.Bind(simulation);
            string population="真人 "+humans+(spectators>0?"\n观战人数: "+spectators:"");
            if(trainingCampHud){clock.text="训练营 · 单机";UpdateTrainingTools();}
            else {int seconds=Mathf.CeilToInt(remaining);clock.text=(seconds/60).ToString("00")+":"+(seconds%60).ToString("00");}
            mass.text="积分: "+Mathf.RoundToInt(playerMass[self]);
            bool dead=playerMass[self]<=0;
            respawn.gameObject.SetActive(dead);
            if(dead) respawn.text="已被吞噬  ·  "+Mathf.CeilToInt(respawnRemaining)+" 秒后复活";
            if(simulation.Config.Mode==GameMode.Teams)
            {
                int teamCount=simulation.Config.TeamCount;
                for(int i=0;i<teamCount;i++) rankingOrder[i]=i;
                for(int i=1;i<teamCount;i++)
                {
                    int team=rankingOrder[i],j=i-1;
                    while(j>=0&&simulation.TeamMass[rankingOrder[j]]<simulation.TeamMass[team]) { rankingOrder[j+1]=rankingOrder[j]; j--; }
                    rankingOrder[j+1]=team;
                }
                int selfTeam=simulation.Team(self);
                for(int i=0;i<rankingRows.Length;i++)
                {
                    bool shown=i<teamCount;
                    SetRankVisible(i,shown); if(!shown) continue;
                    int team=rankingOrder[i];
                    SetRank(i,i+1,TeamPresentation.Name(team)+"("+Mathf.RoundToInt(simulation.TeamMass[team])+")",team==selfTeam);
                }
                LayoutRanking(teamCount,population);
                performance.text=Debug.isDebugBuild||AppearanceSettings.ShowPerformance?"FPS: "+Mathf.RoundToInt(fps):"";
                return;
            }
            int count=simulation.Config.Players;
            for(int i=0;i<count;i++) rankingOrder[i]=i;
            for(int i=1;i<count;i++)
            {
                int owner=rankingOrder[i],j=i-1;
                while(j>=0&&playerMass[rankingOrder[j]]<playerMass[owner]) { rankingOrder[j+1]=rankingOrder[j]; j--; }
                rankingOrder[j+1]=owner;
            }
            int selfRank=0; for(int i=0;i<count;i++) if(rankingOrder[i]==self) selfRank=i;
            for(int i=0;i<rankingRows.Length;i++)
            {
                int place=i==10?selfRank:i;
                bool shown=i<Mathf.Min(10,count)||(i==10&&selfRank>=10);
                SetRankVisible(i,shown); if(!shown) continue;
                int owner=rankingOrder[place];
                SetRank(i,place+1,PlayerIdentity.Name(owner)+"("+Mathf.RoundToInt(playerMass[owner])+")",owner==self);
            }
            LayoutRanking(Mathf.Min(10,count)+(selfRank>=10?1:0),population);
            performance.text=Debug.isDebugBuild||AppearanceSettings.ShowPerformance?"FPS: "+Mathf.RoundToInt(fps):"";
        }
        private void SetRankVisible(int row,bool visible)
        { rankingEntries[row].gameObject.SetActive(visible&&rankingExpanded); }
        private void SetRank(int row,int place,string name,bool self)
        {
            bool custom=name!=null&&name.StartsWith("[#",StringComparison.Ordinal);
            rankingRows[row].text=PlayerIdentity.VisibleName(name);
            rankingRows[row].color=custom?PlayerIdentity.NameColor(name):self?new Color(.53f,.96f,.27f):new Color(.87f,.87f,.87f);
            rankingBadges[row].gameObject.SetActive(place<=3);
            if(place<=3) rankingBadges[row].sprite=Art(place==1?"rank_crown":place==2?"rank_silver":"rank_bronze");
            rankingPlaces[row].text=place==1?"":place.ToString();
            rankingPlaces[row].color=place<=3?new Color(.19f,.22f,.24f):new Color(.84f,.84f,.84f);
        }
        private void LayoutRanking(int rows,string footer)
        {
            bool hasSpectators=footer.IndexOf('\n')>=0;
            rankingPanel.sizeDelta=new Vector2(224,rankingExpanded?68+rows*22+(hasSpectators?22:0):38);
            rankingFooter.rectTransform.sizeDelta=new Vector2(200,hasSpectators?50:28);
            rankingFooter.rectTransform.anchoredPosition=new Vector2(112,hasSpectators?28:17);
            rankingFooter.gameObject.SetActive(rankingExpanded); rankingFooter.text=footer;
        }
        public void Pause(bool shown,UnityAction resume,UnityAction leave)
        {
            if(pauseOverlay!=null) { UnityEngine.Object.Destroy(pauseOverlay); pauseOverlay=null; }
            if(!shown) return;
            RectTransform dim=Box(page,"PauseOverlay",Vector2.zero,Vector2.zero,new Color(.03f,.08f,.09f,.9f));
            dim.anchorMin=Vector2.zero; dim.anchorMax=Vector2.one; dim.offsetMin=dim.offsetMax=Vector2.zero; pauseOverlay=dim.gameObject;
            Label(dim,"已暂停",new Vector2(0,110),new Vector2(600,70),38,Color.white);
            Button(dim,"继续游戏",new Vector2(0,0),new Vector2(300,60),resume,true);
            Button(dim,"结束本局",new Vector2(0,-85),new Vector2(300,60),leave);
            Button(dim,"设置",new Vector2(0,-165),new Vector2(300,55),ShowSettings);
        }
        public void Result(MatchResult result,UnityAction home)
        {
            Clear(); Label(page,result.Abandoned?"本局已结束":"时间到",new Vector2(0,220),new Vector2(700,70),40);
            Label(page,"第 "+result.Rank+" 名",new Vector2(0,105),new Vector2(600,85),54,Accent);
            string score=result.Mode==GameMode.Teams?"本队总积分  "+Mathf.RoundToInt(result.TeamScore):"最终积分  "+Mathf.RoundToInt(result.Score);
            Label(page,score+"     最高积分  "+Mathf.RoundToInt(result.PeakMass),new Vector2(0,5),new Vector2(1000,55),25);
            if(result.Mode==GameMode.Teams) Label(page,"获胜队伍  "+TeamPresentation.Name(result.WinnerTeam),new Vector2(0,-55),new Vector2(600,45),24);
            Button(page,"返回主页",new Vector2(0,-190),new Vector2(300,64),home,true);
        }
        public void Dispose() { UnityEngine.Object.Destroy(root); foreach(Sprite sprite in art.Values) UnityEngine.Object.Destroy(sprite); art.Clear(); }
    }
}
