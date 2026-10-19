#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using Ball.Domain;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;
namespace Ball.Runtime
{
    // Explicit development-only layout fixture; no account or server writes.
    public sealed class MessagesSmoke:MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            bool requested=Array.IndexOf(Environment.GetCommandLineArgs(),"-ballMessagesSmoke")>=0;
            if(Application.platform==RuntimePlatform.Android)
                using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                using(var intent=activity.Call<AndroidJavaObject>("getIntent"))requested=intent.Call<bool>("getBooleanExtra","ballMessagesSmoke",false);
            if(requested)new GameObject("MessagesSmoke").AddComponent<MessagesSmoke>();
        }
        private IEnumerator Start()
        {
            yield return new WaitForSecondsRealtime(2);
            var app=FindObjectOfType<BallApplication>();app.enabled=false;
            var ui=(ScreenUI)typeof(BallApplication).GetField("ui",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(app);
            string folder=Path.Combine(Application.persistentDataPath,"MessagesSmoke");Directory.CreateDirectory(folder);
            var messages=new GuestMessagesDto{total=8,offset=0,limit=6,messages=Enumerable.Range(0,6).Select(i=>new GuestMessageDto{
                id="fixture"+i,authorName=i%2==0?"月亮":"草莓",username="player"+i,content=i==0?"刚才那一局配合得很开心！下次继续一起打团战呀。":"来给你留言啦，一起玩球！",
                createdAt=DateTimeOffset.UtcNow.AddMinutes(-i*17).ToUnixTimeMilliseconds(),likes=i+1,isLiked=i==0,canDelete=i%2==0}).ToArray()};
            ui.NetworkProfile(new ProfileDto{accountId="fixture-owner",username="ball-player",nickname="月亮",isSelf=true},_=>{},()=>{});
            ui.BindProfileMessages(_=>ui.UpdateProfileMessages(messages),_=>{},(_,__)=>{},_=>{});
            FindObjectsOfType<Button>().Single(b=>b.name=="ProfileMessageNav").onClick.Invoke();
            yield return null;Canvas.ForceUpdateCanvases();
            var scroll=FindObjectsOfType<ScrollRect>().Single(s=>s.name=="GuestbookViewport");
            if(scroll.content.rect.height<=scroll.viewport.rect.height)throw new Exception("guestbook_does_not_scroll");
            if(FindObjectsOfType<Button>().Count(b=>b.GetComponentInChildren<Text>()?.text=="删除")!=3)throw new Exception("guestbook_delete_permission_ui");
            ScreenCapture.CaptureScreenshot(Path.Combine(folder,"guestbook.png"));yield return new WaitForEndOfFrame();yield return null;
            ui.NetworkGameplay(new GameInput(),()=>{},()=>{},true,null,()=>{},true);ui.BindSpectatorChat(_=>{});ui.SpectatorChatState(true);
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:300,playerStartMass:50));
            var renderer=new WorldRenderer();renderer.Render(sim,1,1f/60);ui.UpdateHud(sim,60,16.67f);
            ui.ShowSpectatorMessage("草莓","加油！左边有个大球，小心一点～");
            yield return null;Canvas.ForceUpdateCanvases();
            ScreenCapture.CaptureScreenshot(Path.Combine(folder,"spectator.png"));yield return new WaitForEndOfFrame();yield return null;
            ui.TickIngestionBanners(10.5f);
            var group=GameObject.Find("IngestionBroadcast0").GetComponent<CanvasGroup>();
            if(Mathf.Abs(group.alpha-.75f)>.001f)throw new Exception("chat_banner_fade");
            FindObjectsOfType<Button>().Single(b=>b.name=="SpectatorChat").onClick.Invoke();
            yield return null;Canvas.ForceUpdateCanvases();
            if(GameObject.Find("MessageInput").GetComponent<InputField>().characterLimit!=80)throw new Exception("watch_message_limit");
            ScreenCapture.CaptureScreenshot(Path.Combine(folder,"composer.png"));yield return new WaitForEndOfFrame();yield return null;
            if(!ui.CloseTopModal()||GameObject.Find("MessageInput")!=null)throw new Exception("message_composer_back");
            File.WriteAllText(Path.Combine(folder,"report.json"),"{\"passed\":true}");Debug.Log("BALL_MESSAGES_SMOKE PASSED");
        }
    }
}
#endif
