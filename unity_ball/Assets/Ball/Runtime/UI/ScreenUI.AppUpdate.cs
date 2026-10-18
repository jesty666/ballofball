using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private UnityAction appUpdateCheck,appUpdateDismiss;
        private GameObject appUpdateOverlay;
        private Text appUpdateTitle,appUpdateSubtitle,appUpdateNotes,appUpdateStatus;
        private Button appUpdatePrimary,appUpdateSecondary,appUpdateClose;
        private RectTransform appUpdateFill,appUpdateProgress;
        public void BindAppUpdates(UnityAction check){appUpdateCheck=check;}
        public bool HasModal {get {return homeOverlay!=null||settingsOverlay!=null||appUpdateOverlay!=null;}}
        public void CloseAppUpdate()
        {
            if(appUpdateOverlay!=null){appUpdateOverlay.SetActive(false);UnityEngine.Object.Destroy(appUpdateOverlay);appUpdateOverlay=null;}
            appUpdateDismiss=null;
        }
        public void DisplayAppUpdate(AppUpdateView view,UnityAction primary,UnityAction secondary)
        {
            if(appUpdateOverlay==null)
            {
                var dim=Box(safeArea,"AppUpdateOverlay",Vector2.zero,Vector2.zero,new Color(.10f,.20f,.14f,.6f));
                dim.anchorMin=Vector2.zero;dim.anchorMax=Vector2.one;dim.offsetMin=dim.offsetMax=Vector2.zero;appUpdateOverlay=dim.gameObject;
                float width=Mathf.Min(860,safeArea.rect.width-48),height=Mathf.Min(620,safeArea.rect.height-40);
                var panel=Box(dim,"AppUpdateDialog",Vector2.zero,new Vector2(width,height),new Color(.96f,1f,.88f));HomeProfileRound(panel.GetComponent<Image>(),22);
                appUpdateTitle=Label(panel,"",new Vector2(0,height*.5f-48),new Vector2(width-140,46),32,HomeInk);
                appUpdateSubtitle=Label(panel,"",new Vector2(0,height*.5f-94),new Vector2(width-80,30),20,HomeInk);
                var heading=Label(panel,"更新内容",new Vector2(0,height*.5f-136),new Vector2(width-80,32),20,HomeInk);heading.alignment=TextAnchor.MiddleLeft;
                var viewport=Box(panel,"AppUpdateNotesViewport",new Vector2(0,20),new Vector2(width-80,height-360),new Color(.86f,.94f,.77f,.6f));
                HomeProfileRound(viewport.GetComponent<Image>(),12);viewport.gameObject.AddComponent<RectMask2D>();
                appUpdateNotes=Label(viewport,"",Vector2.zero,new Vector2(width-112,0),22,HomeInk);
                appUpdateNotes.name="AppUpdateNotes";appUpdateNotes.supportRichText=false;appUpdateNotes.alignment=TextAnchor.UpperLeft;appUpdateNotes.lineSpacing=1.2f;
                appUpdateNotes.rectTransform.pivot=new Vector2(.5f,1);Anchor(appUpdateNotes.rectTransform,new Vector2(.5f,1),new Vector2(0,-14));
                var scroll=viewport.gameObject.AddComponent<ScrollRect>();scroll.viewport=viewport;scroll.content=appUpdateNotes.rectTransform;
                scroll.horizontal=false;scroll.vertical=true;scroll.movementType=ScrollRect.MovementType.Clamped;scroll.scrollSensitivity=32;
                var barRect=Box(panel,"AppUpdateNotesScrollbar",new Vector2(width*.5f-28,20),new Vector2(6,height-360),new Color(.43f,.61f,.30f,.14f));
                HomeProfileRound(barRect.GetComponent<Image>(),3);
                var handle=Box(barRect,"Handle",Vector2.zero,Vector2.zero,new Color(.48f,.72f,.36f));HomeProfileRound(handle.GetComponent<Image>(),3);
                var bar=barRect.gameObject.AddComponent<Scrollbar>();bar.direction=Scrollbar.Direction.BottomToTop;bar.handleRect=handle;bar.targetGraphic=handle.GetComponent<Image>();
                scroll.verticalScrollbar=bar;scroll.verticalScrollbarVisibility=ScrollRect.ScrollbarVisibility.AutoHide;
                appUpdateProgress=Box(panel,"AppUpdateProgress",new Vector2(0,-height*.5f+146),new Vector2(width-80,9),new Color(.78f,.87f,.66f));
                HomeProfileRound(appUpdateProgress.GetComponent<Image>(),4);
                appUpdateFill=Box(appUpdateProgress,"AppUpdateProgressFill",Vector2.zero,Vector2.zero,HomeGreen);
                appUpdateFill.pivot=new Vector2(0,.5f);Anchor(appUpdateFill,new Vector2(0,.5f),Vector2.zero);HomeProfileRound(appUpdateFill.GetComponent<Image>(),4);
                appUpdateStatus=Label(panel,"",new Vector2(0,-height*.5f+112),new Vector2(width-80,54),19,HomeInk);appUpdateStatus.name="AppUpdateStatus";
                appUpdatePrimary=Button(panel,"",new Vector2(128,-height*.5f+54),new Vector2(246,52),primary,true);appUpdatePrimary.name="AppUpdatePrimary";
                appUpdatePrimary.GetComponent<Image>().color=HomeGreen;HomeProfileRound(appUpdatePrimary.GetComponent<Image>(),18);
                appUpdateSecondary=Button(panel,"",new Vector2(-153,-height*.5f+54),new Vector2(230,52),secondary);appUpdateSecondary.name="AppUpdateSecondary";
                HomeProfileRound(appUpdateSecondary.GetComponent<Image>(),18);
                var web=Button(panel,"GitCode 发布页",new Vector2(0,-height*.5f+13),new Vector2(190,24),()=>Application.OpenURL(AppUpdateManifest.ReleasesUrl));
                web.name="AppUpdateReleasePage";web.GetComponent<Image>().color=Color.clear;
                var webText=web.GetComponentInChildren<Text>();webText.fontSize=16;webText.color=HomeInk;webText.rectTransform.sizeDelta=new Vector2(190,28);
                appUpdateClose=Button(panel,"",new Vector2(width*.5f-34,height*.5f-34),new Vector2(44,44),secondary);
                appUpdateClose.name="AppUpdateClose";appUpdateClose.GetComponent<Image>().color=Color.clear;
                HomeImage(appUpdateClose.transform,"Close","settings_close",0,0,22,22,HomeInk,false);
            }
            appUpdateOverlay.transform.SetAsLastSibling();appUpdateDismiss=view.canDismiss?secondary:null;
            appUpdateTitle.text=view.title;appUpdateSubtitle.text=view.subtitle;appUpdateStatus.text=view.status;
            if(appUpdateNotes.text!=view.notes)
            {
                appUpdateNotes.text=view.notes;appUpdateNotes.rectTransform.sizeDelta=new Vector2(appUpdateNotes.rectTransform.sizeDelta.x,Mathf.Ceil(appUpdateNotes.preferredHeight)+28);
                appUpdateNotes.rectTransform.anchoredPosition=new Vector2(0,-14);
            }
            appUpdatePrimary.GetComponentInChildren<Text>().text=view.primary;appUpdatePrimary.interactable=view.primaryEnabled;
            appUpdateSecondary.GetComponentInChildren<Text>().text=view.secondary;appUpdateClose.gameObject.SetActive(view.canDismiss);
            appUpdatePrimary.onClick.RemoveAllListeners();if(primary!=null)appUpdatePrimary.onClick.AddListener(primary);
            appUpdateSecondary.onClick.RemoveAllListeners();if(secondary!=null)appUpdateSecondary.onClick.AddListener(secondary);
            appUpdateClose.onClick.RemoveAllListeners();if(secondary!=null)appUpdateClose.onClick.AddListener(secondary);
            appUpdateProgress.gameObject.SetActive(view.showProgress);appUpdateFill.sizeDelta=new Vector2(appUpdateProgress.rect.width*Mathf.Clamp01(view.progress),9);
        }
    }
}
