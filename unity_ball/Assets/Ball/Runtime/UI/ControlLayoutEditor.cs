using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed class ControlLayoutEditor : MonoBehaviour
    {
        private const float JoystickKnobRatio = .56f;
        private readonly RectTransform[] items=new RectTransform[3];
        private readonly Text[] captions=new Text[3];
        private readonly Vector2[] positions=new Vector2[3];
        private readonly float[] sizes=new float[3];
        private RectTransform surface;
        private Font font;
        private Text selectedLabel;
        private Slider slider;
        private int selected;
        private bool refreshing,fixedStick;
        private Text modeLabel;
        public void Cancel() { Destroy(gameObject); }
        public static void Open(RectTransform parent,Font font,Func<string,Sprite> art)
        {
            var go=new GameObject("ControlLayoutEditor",typeof(RectTransform),typeof(Image),typeof(ControlLayoutEditor));
            var rect=(RectTransform)go.transform; rect.SetParent(parent,false); rect.anchorMin=Vector2.zero; rect.anchorMax=Vector2.one; rect.offsetMin=rect.offsetMax=Vector2.zero;
            SettingsPanel.PaperBackground(go.GetComponent<Image>());
            var editor=go.GetComponent<ControlLayoutEditor>(); editor.surface=rect; editor.font=font; editor.fixedStick=ControlSettings.FixedStick;
            string[] assets={"joystick_ring","split_button","feed_button"};
            for(int i=0;i<3;i++)
            {
                editor.positions[i]=ControlSettings.Position(i); editor.sizes[i]=ControlSettings.Size(i);
                var item=editor.Box(rect,new Vector2(.5f,.5f),Vector2.zero,Vector2.one,Color.white);
                item.GetComponent<Image>().sprite=art(assets[i]);
                var drag=item.gameObject.AddComponent<LayoutDrag>(); drag.Editor=editor; drag.Index=i; editor.items[i]=item;
                editor.captions[i]=editor.Label(item,new[]{"轮盘","分身","吐球"}[i],Vector2.zero,new Vector2(150,32));
                if(i==0)
                {
                    var knob=editor.Box(item,new Vector2(.5f,.5f),Vector2.zero,Vector2.one*editor.sizes[0]*JoystickKnobRatio,Color.white);
                    knob.GetComponent<Image>().sprite=art("joystick_knob"); knob.GetComponent<Image>().raycastTarget=false;
                }
            }
            var toolbar=editor.Box(rect,new Vector2(.5f,1),new Vector2(0,-55),new Vector2(1080,90),new Color(.08f,.09f,.09f,.98f)); SettingsPanel.Round(toolbar.GetComponent<Image>());
            editor.selectedLabel=editor.Label(toolbar,"",new Vector2(-365,0),new Vector2(190,44));
            var track=editor.Box(toolbar,new Vector2(.5f,.5f),new Vector2(-90,0),new Vector2(300,36),Color.clear);
            var line=editor.Box(track,new Vector2(.5f,.5f),Vector2.zero,new Vector2(300,6),new Color(.4f,.42f,.44f)); line.GetComponent<Image>().raycastTarget=false;
            var handle=editor.Box(track,new Vector2(.5f,.5f),Vector2.zero,new Vector2(28,36),new Color(.68f,.18f,.15f)); SettingsPanel.Round(handle.GetComponent<Image>());
            editor.slider=track.gameObject.AddComponent<Slider>(); editor.slider.handleRect=handle; editor.slider.targetGraphic=handle.GetComponent<Image>();
            editor.slider.onValueChanged.AddListener(value=> { if(editor.refreshing) return; editor.sizes[editor.selected]=value; editor.RefreshItems(); });
            editor.Button(toolbar,"恢复默认",new Vector2(175,0),()=> { editor.fixedStick=false; for(int i=0;i<3;i++) { editor.sizes[i]=i==0?140:i==1?118:100; editor.positions[i]=i==0?new Vector2(.14f,.21f):i==1?new Vector2(.91f,.2f):new Vector2(.81f,.15f); } editor.Select(editor.selected); });
            editor.Button(toolbar,"取消",new Vector2(315,0),editor.Cancel);
            editor.Button(toolbar,"保存",new Vector2(455,0),()=> { for(int i=0;i<3;i++) ControlSettings.Set(i,editor.sizes[i],editor.positions[i]); ControlSettings.FixedStick=editor.fixedStick; Destroy(go); });
            var mode=editor.Button(rect,"",Vector2.zero,()=> { editor.fixedStick=!editor.fixedStick; editor.Select(editor.selected); });
            var modeRect=(RectTransform)mode.transform; modeRect.anchorMin=modeRect.anchorMax=new Vector2(.5f,1); modeRect.anchoredPosition=new Vector2(0,-132); modeRect.sizeDelta=new Vector2(180,40); editor.modeLabel=mode.GetComponentInChildren<Text>();
            Canvas.ForceUpdateCanvases(); editor.Select(0);
        }
        private RectTransform Box(Transform parent,Vector2 anchor,Vector2 offset,Vector2 size,Color color)
        {
            var go=new GameObject("Control",typeof(RectTransform),typeof(Image)); var rect=(RectTransform)go.transform; rect.SetParent(parent,false); rect.anchorMin=rect.anchorMax=anchor; rect.anchoredPosition=offset; rect.sizeDelta=size; go.GetComponent<Image>().color=color; return rect;
        }
        private Text Label(Transform parent,string caption,Vector2 offset,Vector2 size)
        {
            var go=new GameObject("Label",typeof(RectTransform),typeof(Text)); var rect=(RectTransform)go.transform; rect.SetParent(parent,false); rect.sizeDelta=size; rect.anchoredPosition=offset;
            var text=go.GetComponent<Text>(); text.font=font; text.fontSize=20; text.text=caption; text.color=Color.white; text.alignment=TextAnchor.MiddleCenter; text.raycastTarget=false; return text;
        }
        private Button Button(Transform parent,string caption,Vector2 offset,Action action)
        {
            var rect=Box(parent,new Vector2(.5f,.5f),offset,new Vector2(126,44),new Color(.26f,.27f,.26f)); SettingsPanel.Stroke(rect.GetComponent<Image>());
            if(caption=="保存") rect.GetComponent<Image>().color=new Color(.58f,.16f,.13f);
            Label(rect,caption,Vector2.zero,new Vector2(120,40)); var button=rect.gameObject.AddComponent<Button>(); button.targetGraphic=rect.GetComponent<Image>(); button.onClick.AddListener(()=>action()); return button;
        }
        public void Select(int index)
        {
            selected=index; refreshing=true; slider.minValue=index==0?100:60; slider.maxValue=index==0?260:200; slider.value=sizes[index]; refreshing=false;
            modeLabel.text=fixedStick?"轮盘：固定":"轮盘：浮动"; RefreshItems();
        }
        public void Move(int index,Vector2 screen,Camera camera,Vector2 offset)
        {
            Vector2 local; if(!RectTransformUtility.ScreenPointToLocalPointInRectangle(surface,screen,camera,out local)) return; local+=offset;
            Vector2 normalized=new Vector2((local.x-surface.rect.xMin)/surface.rect.width,(local.y-surface.rect.yMin)/surface.rect.height);
            positions[index]=ConstrainPosition(index,normalized); RefreshItems();
        }
        private Vector2 ConstrainPosition(int index,Vector2 normalized)
        {
            float half=sizes[index]*.5f;
            float minX=Mathf.Max(index==0?.08f:.55f,half/surface.rect.width),maxX=Mathf.Min(index==0?.42f:.94f,1-half/surface.rect.width);
            return new Vector2(Mathf.Clamp(normalized.x,minX,maxX),Mathf.Clamp(normalized.y,Mathf.Max(.08f,(half+38)/surface.rect.height),Mathf.Min(.65f,1-half/surface.rect.height)));
        }
        private void RefreshItems()
        {
            selectedLabel.text=new[]{"轮盘","分身","吐球"}[selected]+"  "+Mathf.RoundToInt(sizes[selected]);
            for(int i=0;i<3;i++)
            {
                positions[i]=ConstrainPosition(i,positions[i]); items[i].anchorMin=items[i].anchorMax=positions[i]; items[i].anchoredPosition=Vector2.zero; items[i].sizeDelta=Vector2.one*sizes[i]; items[i].GetComponent<Image>().color=Color.white;
                captions[i].color=i==selected?new Color(.65f,.16f,.13f):new Color(.15f,.16f,.16f);
                ((RectTransform)captions[i].transform).anchoredPosition=new Vector2(0,-sizes[i]*.5f-20);
            }
            ((RectTransform)items[0].GetChild(1)).sizeDelta=Vector2.one*sizes[0]*JoystickKnobRatio;
        }
    }
    public sealed class LayoutDrag : MonoBehaviour,IPointerDownHandler,IDragHandler,IInitializePotentialDragHandler,IPointerUpHandler
    {
        public ControlLayoutEditor Editor;
        public int Index;
        private int pointer=int.MinValue;
        private Vector2 offset;
        public void OnPointerDown(PointerEventData data)
        {
            if(pointer!=int.MinValue) return; pointer=data.pointerId;
            Vector2 local; RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)Editor.transform,data.position,data.pressEventCamera,out local); offset=(Vector2)transform.localPosition-local;
            Editor.Select(Index);
        }
        public void OnDrag(PointerEventData data) { if(pointer==data.pointerId) Editor.Move(Index,data.position,data.pressEventCamera,offset); }
        public void OnPointerUp(PointerEventData data) { if(pointer==data.pointerId) pointer=int.MinValue; }
        public void OnInitializePotentialDrag(PointerEventData data) { data.useDragThreshold=false; }
    }
}
