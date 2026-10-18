using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private readonly Image[] launchDots=new Image[3];
        private Text launchResourceTitle,launchResourceDetail,launchResourcePercent;
        private bool resourceActionsBound;
        private Image launchResourceFill;private Button launchResourceRetry,launchResourceSkip;
        private void ShowLaunchPage()
        {
            Clear(false);resourceActionsBound=false;
            homeBackdrop=new GameObject("LaunchBackdrop",typeof(RectTransform),typeof(RawImage),typeof(AspectRatioFitter));
            homeBackdrop.transform.SetParent(root.transform,false);homeBackdrop.transform.SetAsFirstSibling();
            var texture=Resources.Load<Texture2D>("Art/Launch/launch_background");
            var image=homeBackdrop.GetComponent<RawImage>();image.texture=texture;image.raycastTarget=false;
            var fit=homeBackdrop.GetComponent<AspectRatioFitter>();fit.aspectMode=AspectRatioFitter.AspectMode.EnvelopeParent;
            fit.aspectRatio=texture.width/(float)texture.height;
            var title=Label(page,"球",new Vector2(0,165),new Vector2(920,124),92,new Color(.13f,.33f,.22f));
            title.name="LaunchTitle";title.fontStyle=FontStyle.Bold;
            var shadow=title.gameObject.AddComponent<Shadow>();shadow.effectColor=new Color(1,1,.88f,.7f);shadow.effectDistance=new Vector2(0,-3);
            var badge=Box(page,"LaunchEdition",new Vector2(0,91),new Vector2(264,39),new Color(.96f,1,.82f,.82f));
            SettingsPanel.Round(badge.GetComponent<Image>());
            Label(badge,"AI 自制精简版",Vector2.zero,new Vector2(250,34),23,new Color(.24f,.43f,.29f));
            var foot=Box(page,"LaunchStatus",new Vector2(0,-224),new Vector2(636,144),new Color(.97f,1,.87f,.96f));
            HomeProfileRound(foot.GetComponent<Image>(),24);
            launchResourceTitle=Label(foot,"正在准备游戏…",new Vector2(-38,43),new Vector2(496,34),23,new Color(.19f,.37f,.24f));launchResourceTitle.alignment=TextAnchor.MiddleLeft;
            launchResourcePercent=Label(foot,"",new Vector2(249,43),new Vector2(80,34),20,new Color(.3f,.49f,.29f));
            var bar=Box(foot,"ResourceProgressTrack",new Vector2(0,7),new Vector2(574,12),new Color(.82f,.9f,.66f));HomeProfileRound(bar.GetComponent<Image>(),6);
            launchResourceFill=Box(bar,"ResourceProgressFill",Vector2.zero,Vector2.zero,new Color(.27f,.66f,.43f)).GetComponent<Image>();HomeProfileRound(launchResourceFill,6);
            launchResourceFill.rectTransform.anchorMin=Vector2.zero;launchResourceFill.rectTransform.anchorMax=new Vector2(0,1);launchResourceFill.rectTransform.offsetMin=launchResourceFill.rectTransform.offsetMax=Vector2.zero;
            launchResourceDetail=Label(foot,"需要支持 IPv6 的网络",new Vector2(0,-29),new Vector2(574,34),17,new Color(.4f,.54f,.37f));
            launchResourceRetry=NetworkButton(page,"重试下载",new Vector2(-140,-324),new Vector2(240,48),null,true);
            launchResourceSkip=NetworkButton(page,"先用内置资源进入",new Vector2(140,-324),new Vector2(280,48),null);
            launchResourceRetry.gameObject.SetActive(false);launchResourceSkip.gameObject.SetActive(false);
            for(int i=0;i<launchDots.Length;i++)
            {
                launchDots[i]=Box(page,"LaunchDot"+i,new Vector2((i-1)*18,-124),new Vector2(8,8),new Color(.25f,.56f,.34f)).GetComponent<Image>();
                launchDots[i].sprite=CircleSprite();launchDots[i].raycastTarget=false;
            }
            UpdateLaunch(0);
        }
        public void ResourceProgress(SporeAssetProgress progress)
        {
            if(launchResourceTitle==null)return;launchResourceTitle.text=progress.message;launchResourceDetail.text=progress.detail;
            float value=progress.total>0?Mathf.Clamp01((float)progress.done/progress.total):0;
            launchResourceFill.rectTransform.anchorMax=new Vector2(value,1);launchResourcePercent.text=progress.known?Mathf.RoundToInt(value*100)+"%":"";
            launchResourceRetry.gameObject.SetActive(false);launchResourceSkip.gameObject.SetActive(resourceActionsBound);
        }
        public void ResourceActions(UnityEngine.Events.UnityAction retry,UnityEngine.Events.UnityAction skip)
        {resourceActionsBound=true;launchResourceRetry.onClick.RemoveAllListeners();launchResourceRetry.onClick.AddListener(retry);launchResourceSkip.onClick.RemoveAllListeners();launchResourceSkip.onClick.AddListener(skip);launchResourceSkip.gameObject.SetActive(true);}
        public void ResourceError(string message,UnityEngine.Events.UnityAction retry,UnityEngine.Events.UnityAction skip)
        {
            if(launchResourceTitle==null)return;launchResourceTitle.text=message;launchResourceDetail.text="已完成的分包会保留，可稍后继续下载";launchResourcePercent.text="";
            launchResourceRetry.onClick.RemoveAllListeners();launchResourceRetry.onClick.AddListener(retry);launchResourceSkip.onClick.RemoveAllListeners();launchResourceSkip.onClick.AddListener(skip);
            launchResourceRetry.gameObject.SetActive(true);launchResourceSkip.gameObject.SetActive(true);
        }
        public void UpdateLaunch(float seconds)
        {
            for(int i=0;i<launchDots.Length;i++)if(launchDots[i]!=null)
            {
                float wave=(Mathf.Sin(seconds*5-i*.8f)+1)*.5f;
                launchDots[i].rectTransform.anchoredPosition=new Vector2((i-1)*18,-124+wave*4);
                launchDots[i].color=new Color(.18f,.46f,.26f,.4f+wave*.6f);
            }
        }
    }
}
