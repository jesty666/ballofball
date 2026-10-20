using System;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed class SettingsPanel : MonoBehaviour
    {
        private Font font;
        private RectTransform content;
        private Action closed;
        private Func<string,Sprite> art;
        private Button graphicsTab,controlsTab,cameraTab,audioTab,otherTab,exitTab;
        private ScrollRect settingsScroll;
        private Action exitGame;
        private bool closing;
        private const float SettingsViewportHalfHeight=216f;
        public void Close() { if(closing) return; closing=true; PlayerPrefs.Save(); closed?.Invoke(); Destroy(gameObject); }
        private static readonly Color Ink=new Color(.43f,.51f,.34f);
        private static readonly Color Wash=new Color(.96f,.99f,.87f);
        private static readonly Color Green=new Color(.48f,.78f,.36f);
        public static Sprite Paper { get; private set; }
        public static void PaperBackground(Image image)
        {
            if(Paper==null)
            {
                var texture=new Texture2D(256,256,TextureFormat.RGBA32,false);
                var pixels=new Color[256*256];
                for(int y=0;y<256;y++) for(int x=0;x<256;x++)
                {
                    float fiber=((x*73+y*37+x*y*13)%101)/100f;
                    float shade=.945f+fiber*.025f;
                    pixels[y*256+x]=new Color(shade,shade+.003f,shade,1);
                }
                texture.SetPixels(pixels); texture.Apply(false,true);
                Paper=Sprite.Create(texture,new Rect(0,0,256,256),new Vector2(.5f,.5f));
            }
            image.sprite=Paper; image.type=Image.Type.Simple; image.color=Color.white;
        }
        public static Sprite InkStroke { get; private set; }
        public static void Stroke(Image image)
        {
            if(InkStroke==null)
            {
                var texture=new Texture2D(256,32,TextureFormat.RGBA32,false);
                var pixels=new Color[256*32];
                for(int y=0;y<32;y++) for(int x=0;x<256;x++)
                {
                    float center=16+Mathf.Sin(x*.041f)*2;
                    float edge=Mathf.Clamp01((1-Mathf.Abs(y-center)/12)*3);
                    float taper=Mathf.Clamp01(Mathf.Min(x,255-x)/18f);
                    float grain=((x*37+y*19)%23)/23f;
                    pixels[y*256+x]=new Color(1,1,1,edge*taper*(.65f+grain*.35f));
                }
                texture.SetPixels(pixels); texture.Apply();
                InkStroke=Sprite.Create(texture,new Rect(0,0,256,32),new Vector2(.5f,.5f));
            }
            image.sprite=InkStroke; image.type=Image.Type.Simple;
        }
        public static Sprite Rounded { get; private set; }
        public static void Round(Image image)
        {
            if(Rounded==null)
            {
                var texture=new Texture2D(32,32,TextureFormat.RGBA32,false);
                var pixels=new Color[1024];
                for(int py=0;py<32;py++) for(int px=0;px<32;px++)
                {
                    float dx=Mathf.Max(Mathf.Abs(px-15.5f)-7.5f,0),dy=Mathf.Max(Mathf.Abs(py-15.5f)-7.5f,0);
                    pixels[py*32+px]=new Color(1,1,1,Mathf.Clamp01(8-Mathf.Sqrt(dx*dx+dy*dy)));
                }
                texture.SetPixels(pixels); texture.Apply();
                Rounded=Sprite.Create(texture,new Rect(0,0,32,32),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect,new Vector4(9,9,9,9));
            }
            image.sprite=Rounded; image.type=Image.Type.Sliced;
        }
        public void Initialize(Font textFont,Func<string,Sprite> art,Action onClose,Action onExit=null)
        {
            font=textFont; closed=onClose; this.art=art; exitGame=onExit;
            var background=Panel(transform,Vector2.zero,new Vector2(1120,630),Wash);
            background.SetAsFirstSibling();
            TextAt(transform,"游戏设置",new Vector2(-360,263),new Vector2(310,58),34);
            var underline=Panel(transform,new Vector2(-411,235),new Vector2(205,4),Ink);
            underline.GetComponent<Image>().raycastTarget=false;
            var close=Command(transform,"",new Vector2(514,265),new Vector2(54,54),Close);
            close.GetComponent<Image>().sprite=art("settings_close"); close.GetComponent<Image>().type=Image.Type.Simple;
            close.GetComponent<Image>().color=Ink;
            var tabStrip=Panel(transform,new Vector2(0,187),new Vector2(1080,62),new Color(.80f,.86f,.69f));
            tabStrip.GetComponent<Image>().raycastTarget=false;
            graphicsTab=Command(tabStrip,"画质",new Vector2(-450,0),new Vector2(178,56),ShowGraphics);
            controlsTab=Command(tabStrip,"控制",new Vector2(-270,0),new Vector2(178,56),ShowControls);
            cameraTab=Command(tabStrip,"镜头",new Vector2(-90,0),new Vector2(178,56),ShowCamera);
            audioTab=Command(tabStrip,"音效",new Vector2(90,0),new Vector2(178,56),ShowAudio);
            otherTab=Command(tabStrip,"其他",new Vector2(270,0),new Vector2(178,56),ShowOther);
            if(exitGame!=null) exitTab=Command(tabStrip,"退出游戏",new Vector2(450,0),new Vector2(178,56),ShowExit);
            // Keep a fixed viewport below the tabs and put all tab content in
            // a taller scrollable rect. This prevents the expanded control
            // settings from falling outside the card on short screens.
            var viewport=Panel(transform,new Vector2(0,-67),new Vector2(1080,432),Color.clear);
            viewport.GetComponent<Image>().raycastTarget=true;
            viewport.gameObject.AddComponent<RectMask2D>();
            var scroll=viewport.gameObject.AddComponent<ScrollRect>(); settingsScroll=scroll;
            scroll.horizontal=false; scroll.vertical=true; scroll.movementType=ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity=42; scroll.inertia=true; scroll.decelerationRate=.12f;
            content=new GameObject("SettingsScrollContent",typeof(RectTransform)).GetComponent<RectTransform>();
            content.SetParent(viewport,false); content.anchorMin=content.anchorMax=new Vector2(.5f,.5f);
            content.pivot=new Vector2(.5f,.5f); content.sizeDelta=new Vector2(1080,900); content.anchoredPosition=new Vector2(0,120);
            scroll.viewport=viewport; scroll.content=content; scroll.verticalNormalizedPosition=.5f;
            ShowGraphics();
        }
        private RectTransform Panel(Transform parent,Vector2 position,Vector2 dimensions,Color color)
        {
            var go=new GameObject("Panel",typeof(RectTransform),typeof(Image)); go.transform.SetParent(parent,false);
            var rect=(RectTransform)go.transform; rect.sizeDelta=dimensions; rect.anchoredPosition=ContentPosition(parent,position);
            var image=go.GetComponent<Image>(); image.color=color; Round(image); return rect;
        }
        private Text TextAt(Transform parent,string caption,Vector2 position,Vector2 dimensions,int fontSize=22)
        {
            var go=new GameObject("Text",typeof(RectTransform),typeof(Text)); go.transform.SetParent(parent,false);
            var rect=(RectTransform)go.transform; rect.sizeDelta=dimensions; rect.anchoredPosition=ContentPosition(parent,position);
            var text=go.GetComponent<Text>(); text.font=font; text.fontSize=fontSize; text.text=caption; text.color=Ink;
            text.alignment=TextAnchor.MiddleLeft; text.raycastTarget=false; return text;
        }
        private Button Command(Transform parent,string caption,Vector2 position,Vector2 dimensions,Action action)
        {
            var rect=Panel(parent,position,dimensions,Wash);
            var button=rect.gameObject.AddComponent<Button>(); button.targetGraphic=rect.GetComponent<Image>();
            var label=TextAt(rect,caption,Vector2.zero,dimensions-new Vector2(12,4),22); label.alignment=TextAnchor.MiddleCenter;
            ColorBlock colors=button.colors; colors.highlightedColor=new Color(.91f,.96f,.84f); colors.pressedColor=new Color(.80f,.90f,.69f); button.colors=colors;
            button.onClick.AddListener(()=>action()); return button;
        }
        private Vector2 ContentPosition(Transform parent,Vector2 position)
        { return position; }
        private void ClearContent()
        { for(int i=content.childCount-1;i>=0;i--) { var child=content.GetChild(i).gameObject; child.SetActive(false); Destroy(child); } }
        private Button[] Options(string title,float row,string[] names,int chosen,Action<int> select,float rowHeight=99,float optionSpacing=0)
        {
            Row(title,row,rowHeight);
            var buttons=new Button[names.Length];
            float spacing=optionSpacing>0?optionSpacing:names.Length==5?110:(names.Length==4?154:190);
            float buttonHeight=Mathf.Min(72,rowHeight-8);
            for(int i=0;i<names.Length;i++)
            {
                int index=i;
                buttons[i]=Command(content,names[i],new Vector2(-194+(spacing-10)*.5f+i*spacing,row),new Vector2(spacing-10,buttonHeight),()=>
                {
                    select(index);
                    for(int j=0;j<buttons.Length;j++) MarkOption(buttons[j],j==index);
                });
                buttons[i].GetComponent<Image>().color=Color.clear;
                var label=buttons[i].GetComponentInChildren<Text>();
                var labelRect=(RectTransform)label.transform;
                labelRect.anchoredPosition=new Vector2(19,0); labelRect.sizeDelta=new Vector2(spacing-58,buttonHeight-4);
                label.alignment=TextAnchor.MiddleLeft; label.fontSize=names[i].Contains("\n")?20:22;
                var box=Panel(buttons[i].transform,new Vector2(-(spacing-10)*.5f+20,0),new Vector2(36,36),new Color(.61f,.70f,.49f));
                box.name="Selection"; box.GetComponent<Image>().raycastTarget=false;
                var tick=new GameObject("Check",typeof(RectTransform)); tick.transform.SetParent(box,false);
                var shortStroke=Panel(tick.transform,new Vector2(-7,-2),new Vector2(15,5),Color.white);
                shortStroke.localRotation=Quaternion.Euler(0,0,-45);
                var longStroke=Panel(tick.transform,new Vector2(4,2),new Vector2(27,5),Color.white);
                longStroke.localRotation=Quaternion.Euler(0,0,45);
                shortStroke.GetComponent<Image>().raycastTarget=longStroke.GetComponent<Image>().raycastTarget=false;
                MarkOption(buttons[i],i==chosen);
            }
            return buttons;
        }
        private void Row(string title,float row,float height=99)
        {
            var border=Panel(content,new Vector2(0,row),new Vector2(1074,height),Color.white);
            border.GetComponent<Image>().raycastTarget=false;
            border.GetComponent<Image>().sprite=art("settings_row_bg"); border.GetComponent<Image>().type=Image.Type.Sliced;
            TextAt(content,title,new Vector2(-357,row),new Vector2(252,Mathf.Min(62,height-4)),title.Contains("\n")?20:24);
        }
        private void MarkOption(Button button,bool selected)
        {
            var image=button.GetComponent<Image>();
            image.color=Color.clear;
            var selection=button.transform.Find("Selection");
            selection.Find("Check").gameObject.SetActive(selected);
        }
        private void MarkTab(Button button,bool selected)
        {
            var image=button.GetComponent<Image>();
            image.sprite=art(selected?"settings_selected_bg":"settings_panel_bg"); image.type=Image.Type.Sliced;
            image.color=selected?new Color(.76f,1f,.50f):Wash;
            button.GetComponentInChildren<Text>().color=Ink;
        }
        private void SelectTab(Button selected)
        {
            MarkTab(graphicsTab,graphicsTab==selected); MarkTab(controlsTab,controlsTab==selected); MarkTab(cameraTab,cameraTab==selected);
            MarkTab(audioTab,audioTab==selected); MarkTab(otherTab,otherTab==selected);
            if(exitTab!=null) MarkTab(exitTab,exitTab==selected);
            ClearContent();
            if(settingsScroll!=null)
            {
                settingsScroll.StopMovement(); settingsScroll.verticalNormalizedPosition=.5f; content.anchoredPosition=new Vector2(0,120);
            }
        }
        private void ShowExit()
        {
            SelectTab(exitTab);
            var message=TextAt(content,"退出当前对局并返回大厅",new Vector2(0,65),new Vector2(850,70),28);
            message.alignment=TextAnchor.MiddleCenter;
            var exit=Command(content,"退出游戏",new Vector2(0,-55),new Vector2(340,76),()=>{ if(closing) return; var action=exitGame; Close(); action?.Invoke(); });
            exit.gameObject.name="ExitCurrentGame";
            exit.GetComponent<Image>().color=Green; exit.GetComponentInChildren<Text>().color=Color.white;
        }
        private void ShowGraphics()
        {
            SelectTab(graphicsTab);
            string[] frameRateLabels=AppearanceSettings.FrameRateLabels;
            Options("帧率",150,frameRateLabels,AppearanceSettings.FrameRateIndex,i=>AppearanceSettings.TargetFrameRate=AppearanceSettings.FrameRateForIndex(i));
            Options("材质风格",50,new[]{"2D","3D"},AppearanceSettings.ThreeDimensional?1:0,i=>AppearanceSettings.ThreeDimensional=i==1);
            int[] levels={0,2,4,8}; int current=Array.IndexOf(levels,AppearanceSettings.AntiAliasing);
            Options("抗锯齿",-50,new[]{"关闭","2×","4×","8×"},current,i=>AppearanceSettings.AntiAliasing=levels[i]);
            Options("显示性能",-150,new[]{"关闭","开启"},AppearanceSettings.ShowPerformance?1:0,i=>AppearanceSettings.ShowPerformance=i==1);
        }
        private void ShowControls()
        {
            SelectTab(controlsTab);
            // Keep the expanded control list inside the fixed settings card.
            // The card is not clipped, so rows below its lower edge become
            // untouchable on phones instead of scrolling naturally.
            const float firstRow=130,step=48;
            Options("轮盘模式",firstRow,new[]{"浮动","固定"},ControlSettings.FixedStick?1:0,i=>ControlSettings.FixedStick=i==1,54);
            Options("摇杆触控范围",firstRow-step,new[]{"左半屏","全屏"},ControlSettings.FullscreenStick?1:0,i=>ControlSettings.FullscreenStick=i==1,54,270);
            SliderOption("摇杆透明度",firstRow-step*2,ControlSettings.JoystickOpacity,20,100,v=>ControlSettings.JoystickOpacity=Mathf.RoundToInt(v),true);
            SliderOption("摇杆灵敏度",firstRow-step*3,ControlSettings.JoystickSensitivity,0,100,v=>ControlSettings.JoystickSensitivity=Mathf.RoundToInt(v),true);
            SliderOption("摇杆响应速度",firstRow-step*4,ControlSettings.JoystickResponseSpeed,0,100,v=>ControlSettings.JoystickResponseSpeed=Mathf.RoundToInt(v),true);
            Options("分身触发方式",firstRow-step*5,new[]{"按下分身","按下后抬起分身"},ControlSettings.SplitOnRelease?1:0,i=>ControlSettings.SplitOnRelease=i==1,54,270);
            SliderOption("箭头转向速度",firstRow-step*6,ControlSettings.ArrowTurnSpeed,1,5,v=>ControlSettings.ArrowTurnSpeed=Mathf.RoundToInt(v));
            SliderOption("合球动画",firstRow-step*7,AppearanceSettings.MergeAnimationOffset,AppearanceSettings.MinimumMergeAnimationOffset,AppearanceSettings.MaximumMergeAnimationOffset,v=>AppearanceSettings.MergeAnimationOffset=Mathf.RoundToInt(v));
            float layoutRow=firstRow-step*8;
            Row("按键布局",layoutRow,54);
            string[] assets={"joystick_ring","split_button","feed_button"};
            for(int i=0;i<3;i++)
            {
                var preview=Panel(content,new Vector2(-95+i*140,layoutRow),new Vector2(42,42),Color.white);
                preview.GetComponent<Image>().sprite=art(assets[i]); preview.GetComponent<Image>().type=Image.Type.Simple;
                preview.GetComponent<Image>().raycastTarget=false;
            }
            var customize=Command(content,"自定义布局",new Vector2(365,layoutRow),new Vector2(240,44),()=>ControlLayoutEditor.Open((RectTransform)transform,font,art));
            customize.GetComponent<Image>().color=Green; customize.GetComponentInChildren<Text>().color=Color.white;
        }
        private void SliderOption(string title,float row,float value,float minimum,float maximum,UnityEngine.Events.UnityAction<float> changed,bool percentage=false)
        {
            Row(title,row,54);
            var track=Panel(content,new Vector2(80,row),new Vector2(460,44),Color.clear);
            track.name="ControlSlider_"+title;Round(track.GetComponent<Image>());
            var rail=Panel(track,Vector2.zero,new Vector2(460,8),new Color(.70f,.78f,.58f));
            rail.GetComponent<Image>().raycastTarget=false;
            var fill=Panel(rail,Vector2.zero,Vector2.zero,Green);
            fill.anchorMin=Vector2.zero;fill.anchorMax=Vector2.one;fill.sizeDelta=Vector2.zero;
            fill.GetComponent<Image>().raycastTarget=false;
            // Slider stretches its visuals vertically. Separate visual parents
            // keep the thin rail and thumb independent of the larger hit area.
            var handleArea=new GameObject("HandleArea",typeof(RectTransform)).GetComponent<RectTransform>();
            handleArea.SetParent(track,false);handleArea.sizeDelta=new Vector2(460,0);
            var handle=Panel(handleArea,Vector2.zero,new Vector2(26,26),Ink);Round(handle.GetComponent<Image>());
            var slider=track.gameObject.AddComponent<Slider>();slider.minValue=minimum;slider.maxValue=maximum;slider.wholeNumbers=true;
            slider.handleRect=handle;slider.targetGraphic=handle.GetComponent<Image>();slider.fillRect=fill;slider.value=value;
            slider.onValueChanged.AddListener(v=>{changed(v);PlayerPrefs.Save();});
            var label=TextAt(content,FormatSliderValue(value,percentage),new Vector2(390,row),new Vector2(80,48),22);label.alignment=TextAnchor.MiddleCenter;
            slider.onValueChanged.AddListener(v=>label.text=FormatSliderValue(v,percentage));
        }
        private static string FormatSliderValue(float value,bool percentage)
        { return percentage ? Mathf.RoundToInt(value)+"%" : Mathf.RoundToInt(value).ToString(); }
        private void ShowCamera()
        {
            SelectTab(cameraTab);
            Options("复活镜头",150,new[]{"直接切换","平滑过渡"},AppearanceSettings.SmoothRespawn?1:0,i=>AppearanceSettings.SmoothRespawn=i==1);
            Options("镜头跟随",50,new[]{"平滑","灵敏"},PlayerPrefs.GetInt("camera.followMode",0),i=>{ PlayerPrefs.SetInt("camera.followMode",i); PlayerPrefs.Save(); });
            Options("死亡视野",-50,new[]{"保持","轻微拉远"},PlayerPrefs.GetInt("camera.deathZoom",0),i=>{ PlayerPrefs.SetInt("camera.deathZoom",i); PlayerPrefs.Save(); });
        }
        private void ShowAudio()
        {
            SelectTab(audioTab);
            Options("背景音乐",180,new[]{"关闭","开启"},PlayerPrefs.GetInt("audio.music",1),i=>{ PlayerPrefs.SetInt("audio.music",i); PlayerPrefs.Save(); },62);
            Options("游戏音效",110,new[]{"关闭","开启"},PlayerPrefs.GetInt("audio.effects",1),i=>{ PlayerPrefs.SetInt("audio.effects",i); PlayerPrefs.Save(); },62);
            Options("局内语音",40,new[]{"关闭","开启"},MatchVoiceSettings.ReceiveEnabled?1:0,i=>MatchVoiceSettings.ReceiveEnabled=i==1,62);
            SliderOption("麦克风输入",-30,MatchVoiceSettings.InputPercent,0,200,v=>MatchVoiceSettings.InputPercent=Mathf.RoundToInt(v),true);
            SliderOption("语音播放音量",-100,MatchVoiceSettings.OutputPercent,0,200,v=>MatchVoiceSettings.OutputPercent=Mathf.RoundToInt(v),true);
            var note=TextAt(content,"录音时自动静音游戏音效，减少外放串音；建议佩戴耳机",new Vector2(0,-175),new Vector2(970,48),19);
            note.alignment=TextAnchor.MiddleCenter;
        }
        private void ShowOther()
        {
            SelectTab(otherTab);
            Options("球球名字",172,new[]{"隐藏","显示"},PlayerPrefs.GetInt("appearance.showNames",1),i=>{ PlayerPrefs.SetInt("appearance.showNames",i); PlayerPrefs.Save(); },80);
            Options("触感反馈",88,new[]{"关闭","开启"},PlayerPrefs.GetInt("input.haptics",1),i=>{ PlayerPrefs.SetInt("input.haptics",i); PlayerPrefs.Save(); },80);
            Options("省电模式",4,new[]{"关闭","开启"},PlayerPrefs.GetInt("power.saver",0),i=>{ PlayerPrefs.SetInt("power.saver",i); PlayerPrefs.Save(); },80);
            Options("吞噬广播",-80,new[]{"关闭","开启"},AppearanceSettings.ShowIngestionBanners?1:0,i=>AppearanceSettings.ShowIngestionBanners=i==1,80);
            var personalSkin=Options("团战个人皮肤\n仅改变自己的显示",-164,new[]{"关闭","开启"},AppearanceSettings.ShowPersonalTeamSkin?1:0,i=>AppearanceSettings.ShowPersonalTeamSkin=i==1,80);
            for(int i=0;i<personalSkin.Length;i++)personalSkin[i].name="PersonalTeamSkinOption"+i;
        }
    }
}
