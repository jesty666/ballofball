#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Ball.Domain;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Opt-in visual fixture. The account is sample data; every route callback
    // stays inside the fixture and never logs in or sends network requests.
    public sealed class HomeLayoutSmoke : MonoBehaviour
    {
        private const string SampleAccount="orange_player";
        private static readonly string[] HomeButtons={"关系","排行榜","魔法屋","团战模式","联网大厅","设置","关于","更新记录","观战大厅","账号","开始游戏"};
        private BallApplication app;
        private ScreenUI ui;
        private string folder;
        private int errors,playCount,onlineCount,onlineStartCount,relationsCount,accountCount,modeCount,networkModeCount,fansCount;
        private GameMode lastMode;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(Array.IndexOf(Environment.GetCommandLineArgs(),"--home-layout-smoke")<0) return;
            Application.runInBackground=true;
            new GameObject("HomeLayoutSmoke").AddComponent<HomeLayoutSmoke>();
        }

        private static string Argument(string name,string fallback)
        {
            var args=Environment.GetCommandLineArgs();
            int index=Array.IndexOf(args,name);
            return index>=0&&index+1<args.Length?args[index+1]:fallback;
        }

        private T Field<T>(string name)
        {
            var field=typeof(BallApplication).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic);
            if(field==null) throw new Exception("Application field missing: "+name);
            return (T)field.GetValue(app);
        }

        private async Task Wait(Func<bool> condition,string label,int timeoutMillis=8000)
        {
            float deadline=Time.realtimeSinceStartup+timeoutMillis/1000f;
            while(!condition())
            {
                if(Time.realtimeSinceStartup>deadline) throw new Exception("Timeout: "+label);
                await Task.Delay(20);
            }
        }

        private static T Find<T>(string name) where T:Component
        {
            var root=GameObject.Find("ApplicationUI");
            if(root!=null)
                foreach(var item in root.GetComponentsInChildren<T>())
                    if(item.name==name&&item.gameObject.activeInHierarchy) return item;
            return null;
        }

        private static void Check(bool condition,string message)
        { if(!condition) throw new Exception(message); }

        private async Task Click(string name)
        {
            Button button=null;
            await Wait(()=> (button=Find<Button>(name))!=null&&button.IsInteractable(),"button "+name);
            button.onClick.Invoke();
            await Task.Delay(90);
            Canvas.ForceUpdateCanvases();
        }

        private void ShowFixture(string username=SampleAccount)
        {
            // This isolated legacy home fixture must not call the live app's
            // collection API. The collection route has its own SporeHouseSmoke.
            ui.BindHomeSpores(null);
            ui.Home(()=>playCount++,()=>onlineCount++,mode=> { modeCount++; lastMode=mode; },
                ()=>relationsCount++,username,()=>accountCount++,()=>onlineStartCount++,mode=> { networkModeCount++; lastMode=mode; },()=>fansCount++);
            ui.HomeCommunity(new RankDto { tier="黄金",label="黄金",tierIndex=2,points=260,rulesVersion=1 },1);
            ui.BindHomeSpectating(()=>onlineCount++);
        }

        private static void VerifyAccount(string expected)
        {
            var account=Find<Text>("HomeAccount");
            Check(account!=null,"Home account label missing");
            Check(account.text==expected,"Home account is not the login username: "+account.text);
        }

        private static void VerifyHomeControls()
        {
            foreach(string name in HomeButtons)
                Check(Find<Button>(name)!=null,"Home control missing: "+name);
            Check(Find<Button>("聊天")==null&&Find<Button>("联机大厅")==null,
                "Retired chat or duplicate bottom lobby shortcut remains");
            Check(Find<Button>("联网大厅").transform.parent.name=="Navigation","Lobby entry is not on the left rail");
            Check(Find<Button>("更多")==null,"Removed More button remains");
            Check(Find<InputField>("PlayerName")!=null,"Round nickname input missing");
            foreach(string name in new[] {"宠物岛","GreenMascot","BlueMascot","PortraitIsland"})
                Check(Find<Transform>(name)==null,"Removed home promotion remains: "+name);
        }

        private static void VerifyHomeControlsInFrame(Camera camera)
        {
            var corners=new Vector3[4];
            foreach(string name in HomeButtons)
            {
                var button=Find<Button>(name);
                if(button==null) continue;
                ((RectTransform)button.transform).GetWorldCorners(corners);
                foreach(var corner in corners)
                {
                    var point=camera.WorldToViewportPoint(corner);
                    Check(point.x>=-.005f&&point.x<=1.005f&&point.y>=-.005f&&point.y<=1.005f,
                        "Home control clipped at capture aspect: "+name+" "+point);
                }
            }
            var layout=Find<RectTransform>("HomeLayout");
            float expected=camera.WorldToViewportPoint(layout.TransformPoint(new Vector3(32,0,0))).x;
            var relation=Find<Button>("关系").transform.position;
            var rank=Find<Button>("排行榜").transform.position;
            var magic=Find<Button>("魔法屋").transform.position;
            float left=camera.WorldToViewportPoint(relation).x;
            float middle=camera.WorldToViewportPoint(rank).x;
            float right=camera.WorldToViewportPoint(magic).x;
            Check(Mathf.Abs(middle-expected)<.002f&&Mathf.Abs((left+right)*.5f-expected)<.002f,
                "Home bottom navigation is not centred beside the left rail");
            Check(Mathf.Abs((middle-left)-(right-middle))<.002f,"Home bottom navigation gaps differ");
            Find<Button>("服务器").GetComponent<RectTransform>().GetWorldCorners(corners);
            float formLeft=camera.WorldToViewportPoint(corners[0]).x;
            Find<Button>("服务器").GetComponent<RectTransform>().GetWorldCorners(corners);
            float formRight=camera.WorldToViewportPoint(corners[2]).x;
            Check(Mathf.Abs((formLeft+formRight)*.5f-expected)<.002f,"Home primary controls are not centred with navigation");
        }

        private async Task Capture(string name,int width,int height,bool verifyHomeBounds=false,Camera captureWorld=null,bool verifyInvitationBounds=false)
        {
            await Task.Delay(80);
            var root=GameObject.Find("ApplicationUI");
            Check(root!=null,"Application UI missing during capture");
            var canvas=root.GetComponent<Canvas>();
            var cameraObject=new GameObject("HomeCaptureCamera",typeof(Camera));
            var camera=cameraObject.GetComponent<Camera>();
            camera.enabled=false;
            var renderer=Field<WorldRenderer>("worldRenderer");
            var original=captureWorld!=null?captureWorld:renderer==null?null:renderer.Camera;
            if(original!=null)
            {
                camera.CopyFrom(original);
                camera.transform.SetPositionAndRotation(original.transform.position,original.transform.rotation);
                camera.enabled=false;
            }
            else { camera.clearFlags=CameraClearFlags.SolidColor; camera.backgroundColor=Color.black; }
            var target=RenderTexture.GetTemporary(width,height,24);
            var previous=RenderTexture.active;
            var pixels=new Texture2D(width,height,TextureFormat.RGB24,false);
            var mode=canvas.renderMode; var oldCamera=canvas.worldCamera; float oldPlane=canvas.planeDistance;
            try
            {
                camera.targetTexture=target;
                canvas.renderMode=RenderMode.ScreenSpaceCamera; canvas.worldCamera=camera; canvas.planeDistance=5;
                Canvas.ForceUpdateCanvases();
                // Match the target aspect even when macOS constrains the native window.
                await Task.Delay(80); Canvas.ForceUpdateCanvases();
                if(verifyHomeBounds) VerifyHomeControlsInFrame(camera);
                if(verifyInvitationBounds) VerifyInvitationNotificationBounds(camera);
                camera.Render(); RenderTexture.active=target;
                pixels.ReadPixels(new Rect(0,0,width,height),0,0); pixels.Apply();
                File.WriteAllBytes(Path.Combine(folder,name+".png"),pixels.EncodeToPNG());
                Debug.Log("BALL_HOME_LAYOUT_CAPTURE "+name+" "+width+"x"+height);
            }
            finally
            {
                canvas.renderMode=mode; canvas.worldCamera=oldCamera; canvas.planeDistance=oldPlane;
                RenderTexture.active=previous; camera.targetTexture=null;
                RenderTexture.ReleaseTemporary(target); Destroy(pixels); Destroy(cameraObject);
            }
        }

        private async Task VerifySize(int width,int height)
        {
            Screen.SetResolution(width,height,FullScreenMode.Windowed);
            await Task.Delay(400);
            string prefix=width+"x"+height+"_";
            ui.Splash();ui.UpdateLaunch(.4f);await Task.Delay(100);
            Check(Find<Text>("LaunchTitle")?.text=="球"&&Find<RawImage>("LaunchBackdrop")?.texture!=null,
                "Custom launch artwork or title is missing");
            await Capture(prefix+"launch",width,height);
            PlayerIdentity.SetPlayerName("橘子小队");
            ShowFixture(); await Task.Delay(100);
            VerifyHomeControls(); VerifyAccount(SampleAccount);
            await Capture(prefix+"home",width,height,true);
            await VerifyHomeIdentity(prefix,width,height);
            await VerifyRankBadges(prefix,width,height);
            await VerifyHomeServerProbe(prefix,width,height);
            await VerifyAbout(prefix,width,height);
            await VerifyUpdateHistory(prefix,width,height);
            await VerifyInvitationNotification(prefix,width,height);
            await VerifyControlLayout(prefix,width,height);

            int before=accountCount; await Click("账号");
            Check(accountCount==before+1,"Account entry did not invoke its route callback");
            before=relationsCount; await Click("关系");
            Check(relationsCount==before+1,"Relations entry did not invoke its route callback");
            before=onlineCount; await Click("联网大厅");
            Check(onlineCount==before+1,"Lobby entry did not invoke its route callback");
            before=onlineStartCount; int localBefore=playCount; await Click("开始游戏");
            Check(onlineStartCount==before+1&&playCount==localBefore,"Default start did not use the server callback");

            var nickname=Find<InputField>("PlayerName");
            nickname.text="这是一个十四字的比赛用昵称哦"; nickname.onEndEdit.Invoke(nickname.text);
            Check(PlayerIdentity.PlayerName=="这是一个十四字的比赛用昵称哦","Round nickname edit was not saved");
            Check(nickname.textComponent.text==nickname.text,"Long round nickname was cropped from the visible input text");
            VerifyAccount(SampleAccount);
            await Capture(prefix+"nickname_edited",width,height,true);
            nickname.text="这是一个十四字的比赛用昵称哦多一个";nickname.onEndEdit.Invoke(nickname.text);
            Check(nickname.characterLimit==PlayerIdentity.MaxStoredNameLength&&nickname.text=="这是一个十四字的比赛用昵称哦"&&
                PlayerIdentity.PlayerName==nickname.text,"Home pasted nickname exceeded fourteen characters");
            Check(PlayerIdentity.NormalizePlayerName(new string('甲',13)+"😀后续")==new string('甲',13),
                "Truncating a stored nickname broke a surrogate pair");
            await Click("更换昵称");
            Check(PlayerIdentity.PlayerName==Find<InputField>("PlayerName").text,"Random round nickname was not saved");
            VerifyAccount(SampleAccount);

            before=networkModeCount; await Click("团战模式");
            Check(networkModeCount==before+1&&lastMode==GameMode.Teams,"Team shortcut did not use server teams mode");
            ShowFixture(); await Task.Delay(100);
            await Click("服务器");
            Check(Find<Button>("本地练习")==null,"Home server menu still suggests local matchmaking");
            ui.CloseTopModal();
            before=onlineStartCount; localBefore=playCount; await Click("开始游戏");
            Check(onlineStartCount==before+1&&playCount==localBefore,"Home primary start stopped using free server matchmaking");

            await Click("魔法屋");
            Check(Find<Dropdown>("SkinMenu")!=null,"Magic house did not show the skin selector");
            VerifyAccount(SampleAccount);
            await Capture(prefix+"magic_house",width,height);
            await Click("确定");
            Check(Find<Transform>("HomeModal")==null,"Magic house remained open after confirmation");

            ShowFixture(null); await Task.Delay(100);
            VerifyHomeControls(); VerifyAccount("未登录");
            nickname=Find<InputField>("PlayerName");
            nickname.text="游客昵称"; nickname.onEndEdit.Invoke(nickname.text);
            VerifyAccount("未登录");
            await Capture(prefix+"logged_out",width,height,true);
            await VerifyNetworkScreens(prefix,width,height);
        }

        private async Task VerifyHomeServerProbe(string prefix,int width,int height)
        {
            var label=Find<Text>("HomeServerLatency");
            Check(label!=null&&label.text.Contains("检测中"),"Initial server button did not explain its pending probe");
            ui.HomeServerProbe(18,true);
            Check(label.text=="自建服务器 18 ms（优秀）","Server button did not show its actual completed latency sample");
            Check(Find<Text>("HomeServerMeasurement")==null&&Find<Text>("HomeServerScope")==null,
                "Removed HTTP/UDP measurement explanation is still displayed on the home page");
            string completed=label.text; ui.HomeServerProbe(0,false,checking:true);
            Check(label.text==completed,"Background probe flickered away a completed latency reading");
            await Capture(prefix+"home_server_latency",width,height,true); VerifyHomeServerLabelFits();
            ui.ResetHomeServerProbe();
            Check(label.text.Contains("检测中")&&!label.text.Contains("18 ms"),"Changing server endpoint retained the previous endpoint's latency sample");
            ui.HomeServerProbe(42,true); Check(label.text.Contains("42 ms"),"A fresh endpoint probe did not replace the cleared latency sample");
            ui.HomeServerProbe(2987,true); Check(label.text.Contains("2987 ms")&&label.text.Contains("较慢"),"Slow UDP sample was not displayed honestly");
            VerifyHomeServerLabelFits();
            ui.HomeServerProbe(0,false,timedOut:true);
            Check(label.text.Contains("检测超时")&&!label.text.Contains("ms"),"A timeout retained a stale latency number");
            ui.HomeNetworkStatus("正在自动登录…");
            Check(label.text.Contains("检测超时"),"Login status overwrote the server button measurement");
            await Capture(prefix+"home_server_timeout",width,height,true); VerifyHomeServerLabelFits();
            ui.HomeNetworkStatus(""); ui.HomeServerProbe(0,false);
            Check(label.text.Contains("暂不可达"),"Unreachable HTTP service was presented as a valid latency");
            ui.HomeServerProbe(0,false,checking:true); Check(label.text.Contains("检测中"),"Retry without a completed sample had no pending label");
            ui.HomeServerProbe(.25,true); Check(label.text.Contains("<1 ms"),"Submillisecond probe was rounded into an invented zero millisecond sample");
            ui.HomeServerProbe(18,true);
        }

        private async Task VerifyInvitationNotification(string prefix,int width,int height)
        {
            bool appWasEnabled=app.enabled;int accepted=0,rejected=0;
            // This is a pure visual/callback fixture. Temporarily stop the
            // real app's account poll from hiding deliberately fake invites.
            // No route/session is assigned and no invitation request is sent.
            app.enabled=false;
            try
            {
                var invite=new PartyInviteDto {id="layout_invitation",partyId="layout_party",inviterId="layout_captain",
                    inviterUsername="night_owl",inviterNickname="夜猫队长",inviterRankLabel="王者",
                    inviteeId="layout_self",status="pending",createdAt=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    expiresAt=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+120000};
                ui.PartyInvitationNotification(invite,()=>accepted++,()=>rejected++,2);
                var card=Find<RectTransform>("PartyInvitationNotification");
                Check(card!=null&&ui.PartyInvitationNotificationVisible,"Fixture invitation card is missing");
                Check(card.parent.name=="SafeArea"&&card.sizeDelta==new Vector2(500,214)&&
                    card.anchorMin==new Vector2(1,0)&&card.anchorMax==new Vector2(1,0)&&card.pivot==new Vector2(1,0),
                    "Invitation card changed size or is not anchored to the safe-area bottom right");
                Check(Find<Text>("InvitationInviterName").text=="night_owl"&&Find<Text>("InvitationInviterRank").text=="王者",
                    "Invitation identity or supplied rank is missing");
                ui.PartyInvitationNotificationBusy(true);
                Check(!Find<Button>("AcceptPartyInvitationNotification").IsInteractable()&&
                    !Find<Button>("RejectPartyInvitationNotification").IsInteractable()&&accepted==0&&rejected==0,
                    "Busy invitation enabled an action or invoked its callback");
                ui.PartyInvitationNotificationBusy(false);
                // A normal page replacement must not destroy the independent
                // card. Raising it matches the app's non-gameplay update hook.
                ShowFixture();ui.RaisePartyInvitationNotification();Canvas.ForceUpdateCanvases();
                Check(Find<RectTransform>("PartyInvitationNotification")==card&&Find<Button>("账号").IsInteractable(),
                    "Page replacement removed the invitation or blocked the underlying page");
                await Capture(prefix+"party_invitation_bottom_right",width,height,true,null,true);
                await Click("AcceptPartyInvitationNotification");Check(accepted==1&&rejected==0,"Invitation accept callback was not invoked exactly once");
                await Click("RejectPartyInvitationNotification");Check(accepted==1&&rejected==1,"Invitation reject callback was not invoked exactly once");
                ui.HidePartyInvitationNotification();
                Check(!ui.PartyInvitationNotificationVisible&&Find<Transform>("PartyInvitationNotification")==null,
                    "Dismissed invitation retained a visible card or input target");
            }
            finally {ui.HidePartyInvitationNotification();app.enabled=appWasEnabled;}
        }

        private static void VerifyInvitationNotificationBounds(Camera camera)
        {
            var card=Find<RectTransform>("PartyInvitationNotification");
            Check(card!=null,"Invitation disappeared before visual bounds verification");
            var safe=(RectTransform)card.parent;var corners=new Vector3[4];card.GetWorldCorners(corners);
            var localBottomLeft=safe.InverseTransformPoint(corners[0]);var localTopRight=safe.InverseTransformPoint(corners[2]);
            Check(localBottomLeft.x>=safe.rect.xMin-.1f&&localBottomLeft.y>=safe.rect.yMin-.1f&&
                localTopRight.x<=safe.rect.xMax+.1f&&localTopRight.y<=safe.rect.yMax+.1f,
                "Bottom-right invitation extends outside the safe area");
            Check(Mathf.Abs(localBottomLeft.y-safe.rect.yMin-20)<.1f&&Mathf.Abs(safe.rect.xMax-localTopRight.x-20)<.1f,
                "Invitation lost its constant safe-area bottom/right inset at this screen aspect");
            foreach(var corner in corners)
            {
                var point=camera.WorldToViewportPoint(corner);
                Check(point.x>=-.005f&&point.x<=1.005f&&point.y>=-.005f&&point.y<=1.005f,
                    "Bottom-right invitation is clipped by the capture viewport: "+point);
            }
        }

        private static void VerifyHomeServerLabelFits()
        {
            Canvas.ForceUpdateCanvases(); var label=Find<Text>("HomeServerLatency");
            var settings=label.GetGenerationSettings(Vector2.zero); settings.resizeTextForBestFit=false;
            float preferred=label.cachedTextGeneratorForLayout.GetPreferredWidth(label.text,settings)/label.pixelsPerUnit;
            Check(preferred<=label.rectTransform.rect.width+1,"Server latency label overflowed its reserved width");
            var arrow=Find<Button>("服务器").transform.Find("Dropdown").GetComponent<RectTransform>();
            var textCorners=new Vector3[4]; var arrowCorners=new Vector3[4];
            label.rectTransform.GetWorldCorners(textCorners); arrow.GetWorldCorners(arrowCorners);
            Check(textCorners[2].x<arrowCorners[0].x,"Server latency label overlaps the dropdown arrow");
        }

        private async Task VerifyHomeIdentity(string prefix,int width,int height)
        {
            float shortNotice=Find<Button>("新粉丝提醒").GetComponent<RectTransform>().rect.width;
            var rank=new RankDto { tier="钻石",label="钻石5 · 2星",tierIndex=4,points=22,stars=2,rulesVersion=2,division=5 };
            ui.HomeCommunity(rank,12345);Canvas.ForceUpdateCanvases();
            var badge=Find<Transform>("HomeRelationsBadge");
            Check(badge!=null&&badge.GetSiblingIndex()>Find<Button>("关系").transform.GetSiblingIndex(),
                "Unread relations badge is behind its navigation disc");
            Check(badge.GetComponentInChildren<Text>().text=="99+","Large follower badge count was lost");
            Check(Find<Button>("新粉丝提醒").GetComponent<RectTransform>().rect.width>shortNotice,
                "Follower notice did not grow with its count");
            Check(Find<Text>("HomeRank").text==rank.label,"Star rank was displayed as legacy points");
            await Capture(prefix+"home_profile_many_followers",width,height,true);
            ShowFixture("这是一个用来检查长账号名字显示的测试用户");
            ui.HomeCommunity(new RankDto {label="超神12345星",rulesVersion=2},1);
            await Capture(prefix+"home_profile_long_account",width,height,true);
            var card=Find<Button>("账号").GetComponent<RectTransform>();var label=Find<Text>("HomeAccount");
            Check(label.rectTransform.anchoredPosition.x+label.rectTransform.rect.width<=card.rect.width-43,
                "Long home account text extends into its navigation arrow");
            ShowFixture("bob123123");ui.HomeCommunity(new RankDto {label="黄金2星",rulesVersion=2},1);
            ui.HomeAccountAvatar(OfficialSkinCatalog.Skins[0].id+1);
            await Capture(prefix+"home_profile_compact",width,height,true);
            Check(Find<Button>("新粉丝提醒").GetComponent<RectTransform>().rect.width<300,
                "Single-follower notice retained an oversized fixed width");
            ShowFixture();ui.HomeAccountAvatar(0);
        }

        private static Button ControlCaption(Transform scope,string caption)
        {
            foreach(var button in scope.GetComponentsInChildren<Button>())
                if(button.GetComponentInChildren<Text>()?.text==caption)return button;
            throw new Exception("Control editor command missing: "+caption);
        }

        private async Task VerifyRankBadges(string prefix,int width,int height)
        {
            var cases=new[] {
                new RankDto {tier="青铜",label="青铜",stars=0,points=0,starSlots=2,rulesVersion=3},
                new RankDto {tier="白银",label="白银 · 2星",stars=2,points=5,starSlots=3,rulesVersion=3},
                new RankDto {tier="黄金",label="黄金II · 3星",stars=3,points=14,division=2,starSlots=3,rulesVersion=3},
                new RankDto {tier="白金",label="白金II · 4星",stars=4,points=24,division=2,starSlots=4,rulesVersion=3},
                new RankDto {tier="钻石",label="钻石III · 3星",stars=3,points=40,division=3,starSlots=5,rulesVersion=3},
                new RankDto {tier="大师",label="大师II · 2星",stars=2,points=51,division=2,starSlots=5,rulesVersion=3},
                new RankDto {tier="王者",label="王者III · 4星",stars=4,points=77,division=3,starSlots=5,rulesVersion=3},
                new RankDto {tier="超神",label="超神10段 12345星",stars=12345,points=13324,supergodStage=10,starSlots=0,rulesVersion=3}
            };
            for(int i=0;i<cases.Length;i++)
            {
                ui.HomeCommunity(cases[i],1);Canvas.ForceUpdateCanvases();var badge=Find<Text>("HomeRank").GetComponent<RankBadge>();
                Check(badge!=null&&badge.TierIndex==i&&badge.StarCount==cases[i].stars&&badge.StarSlots==cases[i].starSlots,"Rank emblem or star count changed the server's rank: "+i);
                var picture=badge.transform.Find("RankVisual/RankTierIcon").GetComponent<Image>();
                Check(picture.sprite!=null&&picture.preserveAspect&&!picture.raycastTarget,"Rank icon resource, aspect or hit testing is incorrect");
                Check(picture.sprite.rect.y==0&&picture.sprite.rect.height==picture.sprite.texture.height,"Rank artwork was cropped");
                if(i==7){
                    Check(badge.transform.Find("RankVisual/RankTierLabel").GetComponent<Text>().text=="超神10阶","Supergod stage caption changed");
                    Check(badge.transform.Find("RankVisual/RankStar1").gameObject.activeSelf&&!badge.transform.Find("RankVisual/RankStar2").gameObject.activeSelf,"Supergod must show one numeric star");
                    Check(badge.transform.Find("RankVisual/RankStarCount").GetComponent<Text>().text=="12345","Supergod count was capped or lost");
                }
            }
            ui.HomeCommunity(new RankDto {tier="黄金",label="黄金",points=260,rulesVersion=1},1);
            Check(Find<Text>("HomeRank").GetComponent<RankBadge>().StarSlots==0,"Legacy score was turned into a fabricated star count");
            ui.HomeCommunity(new RankDto {label="段位资料暂缺",rulesVersion=2},1);
            Check(Find<Text>("HomeRank").enabled&&Find<Text>("HomeRank").GetComponent<RankBadge>().TierIndex<0,"Unknown rank fabricated a bronze badge");
            ShowFixture("bob123123");ui.HomeCommunity(cases[2],1);await Capture(prefix+"home_rank_stars",width,height,true);
            ui.ShowRankGuide(cases[2]);
            await Capture(prefix+"rank_icons_gallery",width,height);
            ui.CloseTopModal();ShowFixture();
            var change=new RankChangeDto {known=true,promoted=true,starsAwarded=1,before=new RankDto {tier="白金",label="白金II · 4星",stars=4,points=24,division=2,starSlots=4,rulesVersion=3},
                after=new RankDto {tier="钻石",label="钻石I",stars=0,points=25,division=1,starSlots=5,rulesVersion=3}};
            Check(ui.ShowFinalRankChange(change,new CurrencyRewardDto {currency="星豆",amount=160}),"Real rank-change dialog did not open for supplied immutable reward");
            Check(Find<Text>("FinalRankAfter").GetComponent<RankBadge>().RankName=="钻石I"&&Find<Text>("FinalRankStars").text=="本局 +1 星","Promotion icon or awarded stars changed the supplied reward");
            await Capture(prefix+"rank_promotion_icons",width,height);ui.CloseTopModal();ShowFixture();
            await VerifyEconomyViews(prefix,width,height,cases);
        }
        private async Task VerifyEconomyViews(string prefix,int width,int height,RankDto[] ranks)
        {
            var wallet=new WalletDto {currency="星豆",balance=12345,season=new SeasonDto {id="2026-10",label="2026年10月赛季",endsAt=1794672000000},
                seasonRewards=new[] {new SeasonRewardDto {seasonId="2026-09",amount=8000,rank=ranks[6]}}};
            ShowFixture("bob123123");ui.HomeCommunity(ranks[2],0);ui.HomeWallet(wallet);
            await Capture(prefix+"home_star_beans",width,height,true);
            ui.StarBeanWallet(wallet,id=>{});await Capture(prefix+"season_reward_wallet",width,height);ui.CloseTopModal();
            var data=new SporeCollectionDto {wallet=wallet,total=SporeCatalog.Items.Length,ownedCount=5,equippedId=0,
                progressNote="示例数据 · 星豆与孢子以服务端确认为准",items=new SporeItemDto[SporeCatalog.Items.Length]};
            int[] shopIds={8,11,14,19,22,24,28,30,32,35,38,42,46,51,55,59,64,70};
            for(int i=0;i<data.items.Length;i++)data.items[i]=new SporeItemDto {id=i,name=SporeCatalog.Items[i].name,
                owned=i<5,acquisition=i<5?"free":Array.IndexOf(shopIds,i)>=0?"shop":"task",price=Array.IndexOf(shopIds,i)>=0?800:0,
                target=i<5?0:10,task=i<5?"免费使用":Array.IndexOf(shopIds,i)>=0?"商店兑换 · 800 星豆":"完成匹配对局 10局"};
            int purchased=-1;
            ui.SporeHouse(data,id=>{},()=>{},()=>{},id=>{purchased=id;data.items[id].owned=true;data.ownedCount++;wallet.balance-=data.items[id].price;ui.UpdateSporeHouse(data);});
            await Click("SporeShopTab");await Click("SporeCard8");await Capture(prefix+"spore_star_bean_shop",width,height);
            await Click("EquipSpore");await Capture(prefix+"spore_purchase_confirm",width,height);await Click("ConfirmSporePurchase");
            Check(purchased==8&&wallet.balance==11545,"Shop confirmation failed to use confirmed purchase response");
            await Capture(prefix+"spore_purchase_owned",width,height);ShowFixture();
        }
        private static LayoutDrag ControlItem(ControlLayoutEditor editor,int index)
        {
            foreach(var drag in editor.GetComponentsInChildren<LayoutDrag>())if(drag.Index==index)return drag;
            throw new Exception("Control editor item missing: "+index);
        }
        private static void CheckControlTop(RectTransform surface,RectTransform item)
        {
            var top=surface.InverseTransformPoint(item.TransformPoint(new Vector3(0,item.rect.height*.5f)));
            Check(Mathf.Abs(top.y-surface.rect.yMax)<.1f,"Action button does not meet the real top edge: "+item.name);
            Check(item.anchorMin.y>.65f,"Action button is still restricted to the old lower region");
        }
        private static void DragControlToTop(ControlLayoutEditor editor,int index)
        {
            var drag=ControlItem(editor,index);var surface=(RectTransform)editor.transform;var item=(RectTransform)drag.transform;
            var start=RectTransformUtility.WorldToScreenPoint(null,item.position);
            var data=new PointerEventData(EventSystem.current) {pointerId=110+index,position=start,pressPosition=start,button=PointerEventData.InputButton.Left};
            var hits=new System.Collections.Generic.List<RaycastResult>();EventSystem.current.RaycastAll(data,hits);
            Check(hits.Count>0&&hits[0].gameObject.GetComponentInParent<LayoutDrag>()==drag,"Toolbar or another control blocks the start of the drag");
            data.pointerPressRaycast=hits[0];
            ExecuteEvents.Execute(drag.gameObject,data,ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(drag.gameObject,data,ExecuteEvents.initializePotentialDrag);
            data.position=RectTransformUtility.WorldToScreenPoint(null,surface.TransformPoint(new Vector3(
                surface.rect.xMin+surface.rect.width*(index==1?.90f:.62f),surface.rect.yMax+100)));
            ExecuteEvents.Execute(drag.gameObject,data,ExecuteEvents.dragHandler);
            ExecuteEvents.Execute(drag.gameObject,data,ExecuteEvents.pointerUpHandler);
            CheckControlTop(surface,item);
            // The final point overlaps the old full-width toolbar. Verify the
            // icon remains the real raycast target and can be picked up again.
            data.position=RectTransformUtility.WorldToScreenPoint(null,item.position);hits.Clear();EventSystem.current.RaycastAll(data,hits);
            Check(hits.Count>0&&hits[0].gameObject.GetComponentInParent<LayoutDrag>()==drag,"The relocated action is hidden behind the toolbar");
        }
        private async Task VerifyControlLayout(string prefix,int width,int height)
        {
            var keys=new string[9];var values=new float[9];var had=new bool[9];
            for(int i=0;i<3;i++)for(int axis=0;axis<3;axis++)
            {
                int slot=i*3+axis;keys[slot]="controls."+new[]{"size.","x.","y."}[axis]+i;
                had[slot]=PlayerPrefs.HasKey(keys[slot]);values[slot]=PlayerPrefs.GetFloat(keys[slot]);
            }
            bool hadFixed=PlayerPrefs.HasKey("controls.fixed");int fixedValue=PlayerPrefs.GetInt("controls.fixed");
            try
            {
                ControlSettings.Set(1,118,new Vector2(.91f,.2f));ControlSettings.Set(2,100,new Vector2(.81f,.15f));
                ShowFixture();await Click("设置");var settings=Find<SettingsPanel>("Settings");
                ControlCaption(settings.transform,"控制").onClick.Invoke();await Task.Delay(80);
                ControlCaption(settings.transform,"自定义布局").onClick.Invoke();await Task.Delay(80);Canvas.ForceUpdateCanvases();
                var editor=Find<ControlLayoutEditor>("ControlLayoutEditor");
                for(int index=1;index<=2;index++)
                {
                    editor.Select(index);editor.GetComponentInChildren<Slider>().value=240;Canvas.ForceUpdateCanvases();
                    DragControlToTop(editor,index);
                }
                await Capture(prefix+"control_layout_top_edge",width,height);
                ControlCaption(editor.transform,"保存").onClick.Invoke();await Task.Delay(90);
                for(int index=1;index<=2;index++)Check(ControlSettings.Position(index).y>.65f&&ControlSettings.Size(index)==240,
                    "Saving moved the action back into the old 65-percent region");
                ControlCaption(settings.transform,"自定义布局").onClick.Invoke();await Task.Delay(80);Canvas.ForceUpdateCanvases();
                editor=Find<ControlLayoutEditor>("ControlLayoutEditor");
                for(int index=1;index<=2;index++)CheckControlTop((RectTransform)editor.transform,(RectTransform)ControlItem(editor,index).transform);
                await Capture(prefix+"control_layout_reopened",width,height);
                float savedY=ControlSettings.Position(1).y;
                editor.Select(1);editor.GetComponentInChildren<Slider>().value=60;
                ControlCaption(editor.transform,"取消").onClick.Invoke();await Task.Delay(80);
                Check(ControlSettings.Size(1)==240&&ControlSettings.Position(1).y==savedY,"Cancelling changed the saved top-edge position or size");
                ui.CloseTopModal();await Task.Delay(80);
                ui.Gameplay(new GameInput(),()=>{});Canvas.ForceUpdateCanvases();
                foreach(var name in new[]{"分裂","吐球"})
                {
                    var item=Find<Button>(name).GetComponent<RectTransform>();CheckControlTop((RectTransform)item.parent,item);
                }
                await Capture(prefix+"controls_gameplay_top_edge",width,height);
                // A shorter safe-area view must constrain presentation only,
                // without rewriting the user's saved normalized position.
                var shorter=ControlSettings.ConstrainPosition(1,240,ControlSettings.Position(1),new Vector2(1280,600));
                Check(Mathf.Abs(shorter.y-.8f)<.0001f&&ControlSettings.Position(1).y==savedY,"Viewport fitting clipped the button or changed saved preferences");
            }
            finally
            {
                for(int i=0;i<keys.Length;i++) {if(had[i])PlayerPrefs.SetFloat(keys[i],values[i]);else PlayerPrefs.DeleteKey(keys[i]);}
                if(hadFixed)PlayerPrefs.SetInt("controls.fixed",fixedValue);else PlayerPrefs.DeleteKey("controls.fixed");
                PlayerPrefs.Save();ui.CloseTopModal();await Task.Delay(80);ShowFixture();
            }
        }

        private async Task VerifyUpdateHistory(string prefix,int width,int height)
        {
            await Click("更新记录");
            var viewport=Find<RectTransform>("UpdateHistoryViewport");
            var scroll=viewport.GetComponent<ScrollRect>();
            var panel=Find<RectTransform>("UpdateHistoryDialog");
            var close=Find<Button>("关闭").GetComponent<RectTransform>();
            Vector3 fixedClose=close.position;
            Check(scroll.content.rect.height>viewport.rect.height,"Update history does not overflow for scrolling");
            Check(viewport.GetComponent<RectMask2D>()!=null,"Update history viewport is not clipped");
            await Capture(prefix+"update_history_top",width,height);
            // Use the actual ScrollRect pointer handlers, including its clamp,
            // rather than only moving the content transform for the screenshot.
            Vector2 start=RectTransformUtility.WorldToScreenPoint(null,viewport.position);
            var pointer=new PointerEventData(EventSystem.current) { button=PointerEventData.InputButton.Left,position=start };
            scroll.OnInitializePotentialDrag(pointer);scroll.OnBeginDrag(pointer);
            pointer.position=start+Vector2.up*(scroll.content.rect.height*4);
            scroll.OnDrag(pointer);scroll.OnEndDrag(pointer);scroll.StopMovement();
            Canvas.ForceUpdateCanvases();
            Check(scroll.verticalNormalizedPosition<.01f,"Update history touch drag did not reach the oldest entry");
            Check(Vector3.Distance(fixedClose,close.position)<.01f,"Update history close button moved with the list");
            var last=Find<RectTransform>("UpdateEntry_1.0.13");
            Check(RectTransformUtility.RectangleContainsScreenPoint(viewport,RectTransformUtility.WorldToScreenPoint(null,last.position)),
                "Oldest update history entry is outside the scroll viewport");
            await Capture(prefix+"update_history_bottom",width,height);
            await Click("关闭");
            Check(Find<Transform>("UpdateHistoryDialog")==null,"Update history close button did not close the dialog");
            await Click("更新记录");
            Check(Find<RectTransform>("UpdateHistoryViewport").GetComponent<ScrollRect>().verticalNormalizedPosition>.99f,
                "Reopened update history did not start with the latest version");
            ui.CloseTopModal();
        }

        private async Task VerifyAbout(string prefix,int width,int height)
        {
            Check(Find<Transform>("HomeRelationsBadge")!=null&&Find<Button>("新粉丝提醒")!=null,"Unread follower banner or relations badge missing");
            int before=fansCount; await Click("新粉丝提醒"); Check(fansCount==before+1,"New follower banner did not request fans");
            var rank=new RankDto { tier="黄金",label="黄金",tierIndex=2,points=260,rulesVersion=1 };
            ui.HomeCommunity(rank,1); await Click("关闭新粉丝提醒");
            Check(Find<Button>("新粉丝提醒")==null&&Find<Transform>("HomeRelationsBadge")!=null,
                "Dismissing the follower banner hid the relations badge or left the banner active");
            ui.HomeCommunity(rank,0); ui.HomeCommunity(rank,1);
            Check(Find<Button>("新粉丝提醒")!=null&&Find<Transform>("HomeRelationsBadge")!=null,
                "A new follower with the same unread count stayed hidden after the previous count was cleared");
            Check(Find<Text>("HomeRank").text.Contains("黄金"),"Home did not display supplied text-only rank");
            await Click("关于");
            var warning=Find<Text>("AboutIpv6Requirement");
            Check(warning!=null&&warning.supportRichText&&warning.text.Contains("<b>")&&warning.text.Contains("<color=")&&warning.text.Contains("IPv6"),
                "About did not prominently format the IPv6 requirement");
            Check(Find<Button>("CopyIpv6TestAddress")!=null,"IPv6 test address copy button missing");
            Check(Array.Exists(Find<Transform>("HomeModal").GetComponentsInChildren<Text>(),text=>text.text.Contains("群交流：1058198488")),"About community group was missing");
            await Capture(prefix+"about_ipv6",width,height);
            await Click("CopyIpv6TestAddress"); Check(GUIUtility.systemCopyBuffer==ScreenUI.Ipv6TestAddress,"IPv6 test URL was not copied exactly");
            await Click("复制群号"); Check(GUIUtility.systemCopyBuffer=="1058198488","Community group was not copied exactly");
            ui.CloseTopModal(); Check(Find<Transform>("HomeModal")==null,"About dialog did not close");
        }

        private async Task VerifyPartyDrawer(string prefix,int width,int height,PartyDto party,AccountDto account)
        {
            int invitations=0,lastOffset=-1; string lastFilter="";
            var candidates=new[] {
                new SocialPlayerDto { accountId="fixture_friend",username="fixture_friend",nickname="互关好友",rankLabel="大师",status="lobby",isFriend=true,mutual=true,canInvite=true },
                new SocialPlayerDto { accountId="fixture_recent",username="fixture_recent",nickname="上一局的队友",rankLabel="青铜",status="lobby",isRecent=true,canInvite=true },
                new SocialPlayerDto { accountId="fixture_busy",username="fixture_busy",nickname="正在对局的朋友",rankLabel="超神 2 星",status="playing",isFriend=true,canInvite=false },
                new SocialPlayerDto { accountId="fixture_offline",username="fixture_offline",nickname="离线的朋友",rankLabel="黄金",status="offline",isFriend=true,canInvite=true }
            };
            Action<string> filter=null;
            Action<int> page=offset=>lastOffset=offset;
            filter=value=> {
                lastFilter=value;
                var selected=value=="friends"?new[] {candidates[0],candidates[2]}:value=="recent"?new[] {candidates[1]}:candidates;
                ui.UpdateNetworkPartyCandidates(new PartyCandidatesDto { players=selected,total=value=="all"?9:selected.Length,offset=0,limit=7 });
            };
            ui.NetworkPartyCandidates(new PartyCandidatesDto { players=candidates,total=9,offset=0,limit=7 },player=> {
                invitations++;player.inviteRetryAt=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+5000;player.invited=true;
                ui.UpdateNetworkPartyCandidates(new PartyCandidatesDto { players=candidates,total=9,offset=0,limit=7 });
            },filter,page);
            Check(Find<Transform>("PartyInviteDrawer")!=null,"Party invitation drawer missing");
            Check(Find<Button>("PartyCandidates附近")==null&&Find<Button>("召集")==null,"Removed invitation features remain");
            await Capture(prefix+"party_invite_all",width,height);
            await Click("InvitePartyCandidate"); Check(invitations==1&&candidates[0].invited,"Candidate invite callback was not used");
            var invite=Find<Button>("InvitePartyCandidate");long retryAt=candidates[0].inviteRetryAt;
            Check(retryAt>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()&&!invite.IsInteractable()&&
                invite.GetComponentInChildren<Text>().text.Contains("秒后重邀"),"Sent invitation did not show a disabled five-second cooldown");
            var busy=Find<Transform>("PartyCandidate2").GetComponentInChildren<Button>();
            Check(!busy.IsInteractable()&&invitations==1,"Busy candidate became invitable or changed the invitation callback count");
            var offline=Find<Transform>("PartyCandidate3").GetComponentInChildren<Button>();
            Check(!offline.IsInteractable()&&offline.GetComponentInChildren<Text>().text=="离线",
                "Offline candidate remained invitable despite explicit offline presence");
            ui.TickNetworkPartyCandidateCooldowns(retryAt-1);
            Check(!invite.IsInteractable()&&invite.GetComponentInChildren<Text>().text=="1秒后重邀"&&invitations==1,
                "Invitation cooldown ended before its server deadline");
            // Advance only the explicit view clock; do not sleep five seconds
            // or change the application/server clock for this visual fixture.
            ui.TickNetworkPartyCandidateCooldowns(retryAt);
            Check(invite.IsInteractable()&&!candidates[0].invited&&invite.GetComponentInChildren<Text>().text=="邀请",
                "Invitation did not become available again at its five-second deadline");
            Check(!busy.IsInteractable(),"Cooldown expiry enabled a candidate whose server eligibility is false");
            Check(!offline.IsInteractable()&&offline.GetComponentInChildren<Text>().text=="离线",
                "Cooldown expiry enabled the offline candidate");
            invite.onClick.Invoke();
            Check(invitations==2&&candidates[0].invited&&!Find<Button>("InvitePartyCandidate").IsInteractable(),
                "Re-invitation did not invoke exactly one callback and restart its cooldown");
            await Click("下一页"); Check(lastOffset==7,"Party candidate pagination did not request server offset");
            await Click("PartyCandidates好友"); Check(lastFilter=="friends","Friend invitation filter was not requested");
            await Capture(prefix+"party_invite_friends",width,height);
            await Click("PartyCandidates近期"); Check(lastFilter=="recent","Recent opponents filter was not requested");
            await Capture(prefix+"party_invite_recent",width,height);
            ui.NetworkParty(party,account.id,()=>{},()=>{},()=>{},()=>{},()=>{});
            Check(Find<Transform>("PartyInviteDrawer")!=null,"Party roster polling closed the invitation drawer");
            Check(Find<Button>("PartyCandidates近期").GetComponent<Image>().color.g>.8f,"Party roster update lost the active invitation filter");
            await Click("PartyCandidatesClose"); Check(Find<Transform>("PartyInviteDrawer")==null,"Party drawer did not close to its original roster");
        }

        private async Task VerifyPartyNickname(string prefix,int width,int height,PartyDto original,AccountDto account)
        {
            string savedName=PlayerIdentity.PlayerName;int edits=0;var names=PartyFixtureSkinNames();
            UnityEngine.Events.UnityAction noop=()=>{};
            Action<string> changed=value=>{edits++;PlayerIdentity.SetPlayerName(value);};
            var self=new PartyMemberDto {accountId=account.id,username=account.username,nickname="账号资料昵称",roundNickname=names[0],isLeader=true};
            var peer=new PartyMemberDto {accountId="layout_skin_peer",username="skin_peer",nickname="另一账号资料昵称",roundNickname=names[1]};
            var first=new PartyDto {id=original.id+"_edit",leaderId=account.id,state="idle",version=1,capacity=5,members=new[] {self,peer}};
            try
            {
                PlayerIdentity.SetPlayerName(names[0]);
                ui.NetworkParty(first,account.id,noop,noop,noop,noop,noop,names[0],changed);
                var field=Find<InputField>("PartyRoundNickname");
                Check(field!=null&&field.IsInteractable()&&field.characterLimit==PlayerIdentity.MaxStoredNameLength&&field.text==names[0],
                    "Party round nickname is not an editable 14-character input");
                VerifyPartyNameSkin("TeamSeat3",names[0]);VerifyPartyNameSkin("TeamSeat1",names[1]);
                field.ActivateInputField();await Wait(()=>ui.PartyNicknameEditing,"party nickname focus");
                field.text=names[1];
                Check(ui.PartyRoundNickname==names[1]&&edits==0,"Nickname draft was not readable or was committed on every key");
                VerifyPartyNameSkin("TeamSeat3",names[1]);
                var earlier=new PartyDto {id=first.id,leaderId=account.id,state="idle",version=2,capacity=5,
                    members=new[] {self,peer,new PartyMemberDto {accountId="layout_third",username="third",roundNickname=names[0]}}};
                var latest=new PartyDto {id=first.id,leaderId=account.id,state="idle",version=3,capacity=5,
                    members=new[] {self,peer,earlier.members[2],new PartyMemberDto {accountId="layout_fourth",username="fourth",roundNickname=names[1]}}};
                ui.NetworkParty(earlier,account.id,noop,noop,noop,noop,noop,"过期名字",changed);
                ui.NetworkParty(latest,account.id,noop,noop,noop,noop,noop,"更早的名字",changed);
                Check(Find<InputField>("PartyRoundNickname")==field&&field.isFocused&&field.text==names[1]&&edits==0,
                    "Party refresh replaced the focused input, lost its draft or submitted it early");
                field.DeactivateInputField();
                Check(edits==1&&PlayerIdentity.PlayerName==names[1]&&Find<InputField>("PartyRoundNickname").text==names[1],
                    "Ending nickname edit did not commit once before applying the deferred roster");
                Check(Find<Transform>("TeamParty").GetComponentInChildren<Text>().text.Contains("(4/5)"),
                    "Nickname commit applied an earlier roster instead of the latest deferred refresh");
                VerifyPartyNameSkin("TeamSeat3",names[1]);VerifyPartyNameSkin("TeamSeat1",names[1]);
                await Capture(prefix+"team_party_editable_nickname_skin",width,height);
                latest.state="matching";ui.NetworkParty(latest,account.id,noop,noop,noop,noop,noop,PlayerIdentity.PlayerName,changed);
                Check(!Find<InputField>("PartyRoundNickname").IsInteractable(),"A matching party allowed its nickname to be edited");
            }
            finally
            {
                PlayerIdentity.SetPlayerName(savedName);
                ui.NetworkParty(original,account.id,noop,noop,noop,noop,noop,savedName);
            }
        }

        private static string[] PartyFixtureSkinNames()
        {
            string first=null;int firstId=-1;
            foreach(var rule in OfficialSkinCatalog.Rules)
            {
                if(rule.type!=0)continue;
                foreach(var name in rule.keys)
                {
                    if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>12)continue;
                    string value=name.Trim();int id=OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(value));
                    OfficialSkinCatalog.Skin skin;if(!OfficialSkinCatalog.TryGet(id,out skin))continue;
                    if(first==null){first=value;firstId=id;}else if(id!=firstId)return new[] {first,value};
                }
            }
            throw new Exception("Party preview fixture requires two distinct available name skins");
        }

        private static void VerifyPartyNameSkin(string seat,string nickname)
        {
            var image=Find<Transform>(seat).Find("TeamAvatarClip/TeamAvatar").GetComponent<Image>();OfficialSkinCatalog.Skin skin;
            Check(OfficialSkinCatalog.TryGet(OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(nickname)),out skin),
                "Expected party name skin was unavailable");
            var texture=OfficialSkinCatalog.Atlas(skin.page);var uv=skin.UV;
            var expected=new Rect(uv.x*texture.width,uv.y*texture.height,uv.width*texture.width,uv.height*texture.height);
            Check(image.sprite!=null&&image.sprite.texture==texture&&
                Mathf.Abs(image.sprite.rect.x-expected.x)<.02f&&Mathf.Abs(image.sprite.rect.y-expected.y)<.02f&&
                Mathf.Abs(image.sprite.rect.width-expected.width)<.02f&&Mathf.Abs(image.sprite.rect.height-expected.height)<.02f,
                "Party avatar did not use its round nickname's matched atlas region: "+seat);
        }

        private async Task VerifyRelationsCommunity(string prefix,int width,int height)
        {
            const long asOf=1792206000000;
            var players=new SocialPlayerDto[9];
            var rankLabels=new[]{"白银","白金II · 1星","超神1段 41星","青铜 · 1星","青铜","钻石I · 3星","白金II · 4星","超神10段 12345星","王者III · 4星"};
            for(int i=0;i<players.Length;i++) players[i]=new SocialPlayerDto {
                accountId="social_fixture_"+i,username="player_"+i,nickname=i==0?"新来的粉丝":"一起打球的朋友 "+i,
                rankLabel=rankLabels[i],status=i==0?"playing":i%3==0?"lobby":"offline",following=i+1,followers=i+2,
                isFollowing=i!=0,followsYou=true,mutual=i!=0,isNew=i==0,eventId=i==0?"fixture_event_new":""
            };
            players[0].latestMatchAt=asOf-10*60000;players[0].latestMatchRank=3;
            players[1].lastActiveAt=asOf-10*60000;
            players[2].lastActiveAt=asOf-5*3600000;
            players[3].returnedAt=asOf-2*60000;
            players[4].lastActiveAt=asOf-6L*86400000;
            players[5].lastActiveAt=asOf-31L*86400000;
            players[6].status="offline";
            var expected=new[] {"10分钟前获得第3名","10分钟前在线","5小时前在线","2分钟前重出江湖了","6天前在线","好久没上线～","暂无动态"};
            for(int i=0;i<expected.Length;i++)Check(ScreenUI.RelationsRecentActivity(players[i],asOf)==expected[i],
                "Recent activity did not preserve authoritative timestamps or unknown data: "+i);
            var boundary=new SocialPlayerDto {status="offline",lastActiveAt=asOf-30L*86400000};
            Check(ScreenUI.RelationsRecentActivity(boundary,asOf)=="好久没上线～","Thirty-day absence boundary is incorrect");
            boundary.lastActiveAt=asOf-59999;
            Check(ScreenUI.RelationsRecentActivity(boundary,asOf)=="刚刚在线","Sub-minute activity is incorrect");
            boundary.lastActiveAt=asOf+1000;
            Check(ScreenUI.RelationsRecentActivity(boundary,asOf)=="暂无动态","Future timestamps became invented activity");
            int followerViews=0,followed=0,profileOpened=0,pageTab=-1,pageOffset=-1,searchOffset=-1;
            var data=new SocialRelationsDto { following=SocialSlice(players,0,7),followers=SocialSlice(players,0,7),
                followingCount=9,followersCount=9,followingOffset=0,followersOffset=0,limit=7,unreadFollowers=1,asOf=asOf };
            Action<SocialPlayerDto,bool> follow=(player,enabled)=> {
                followed++; player.isFollowing=enabled; player.mutual=enabled&&player.followsYou; ui.UpdateNetworkSocialRelations(data);
            };
            Action<int> searchPage=offset=> {
                searchOffset=offset; ui.UpdateNetworkSocialSearch(new SocialSearchDto { players=SocialSlice(players,offset,3),offset=offset,total=9,limit=3 });
            };
            Action<string> search=query=>ui.UpdateNetworkSocialSearch(new SocialSearchDto { players=SocialSlice(players,0,3),offset=0,total=9,limit=3 },searchPage);
            Action<int,int> page=(tab,offset)=> {
                pageTab=tab; pageOffset=offset;
                if(tab==1) { data.followersOffset=offset; data.followers=SocialSlice(players,offset,7); }
                else { data.followingOffset=offset; data.following=SocialSlice(players,offset,7); }
                ui.UpdateNetworkSocialRelations(data);
            };
            ui.NetworkSocialRelations(data,player=>profileOpened++,follow,search,()=>{},()=>{},0,()=>followerViews++,page);
            Check(Find<Button>("RelationsOfficial")==null,"Social UI exposed the unused official certification tab");
            Check(Find<Text>("RelationsRecentActivity")?.text==expected[0],"Social page is still showing follow/fan totals instead of recent activity");
            await Capture(prefix+"relations_following",width,height);
            var ranks=GameObject.Find("ApplicationUI").GetComponentsInChildren<RankBadge>();
            foreach(var badge in ranks)if(badge.name=="RelationsRank"){
                Check(badge.GetComponent<Text>().color==Color.white&&badge.GetComponent<Text>().alignment==TextAnchor.MiddleLeft,"Relations ranks must be white and left aligned");
                if(badge.TierIndex==7)Check(badge.StarCount==41&&badge.transform.Find("RankVisual/RankStarCount").gameObject.activeSelf,"Label-only supergod lost numeric count");
                if(badge.GetComponent<Text>().text=="青铜 · 1星")Check(badge.StarCount==1&&badge.StarSlots==2,"Label-only v3 rank lost its bright/dark stars");
            }
            await Click("RelationsFans"); Check(followerViews==1,"Visible NEW follower page was not acknowledged");
            Check(Find<Transform>("FollowerNew")!=null,"New follower row has no NEW badge");
            await Capture(prefix+"relations_fans_new",width,height);
            await Click("SocialFollow"); Check(followed==1&&players[0].mutual,"Follower return-follow did not create mutual UI state");
            await Click("SocialProfile"); Check(profileOpened==1,"Social player card did not invoke the profile callback");
            await Click("RelationsNextPage"); Check(pageTab==1&&pageOffset==7,"Fans pagination did not request the server offset");
            Check(Find<Text>("RelationsCount")==null||Find<Transform>("RelationsSocialRow1")!=null,"Fans page did not render its actual second page");
            await Capture(prefix+"relations_fans_page2",width,height);
            await Click("RelationsPreviousPage"); Check(pageOffset==0,"Fans previous page did not return to offset zero");
            await Click("RelationsFind");
            Check(Find<Button>("附近的人")==null&&Find<Button>("感兴趣的人")==null&&Find<Transform>("QRCode")==null,"Removed people-search features remain");
            Find<InputField>("SocialSearchQuery").text="player";
            await Click("SocialSearchSubmit");
            Check(Find<Transform>("SocialSearchPlayer0")!=null,"Player search did not render its supplied results");
            await Capture(prefix+"relations_find_player",width,height);
            int before=followed; await Click("SearchFollow"); Check(followed==before+1,"Search follow button did not use the callback");
            await Click("下一页"); Check(searchOffset==3,"Player-search pagination did not use the supplied page size");
            ui.CloseTopModal(); Check(Find<Transform>("SocialSearchDialog")==null,"Player search did not close back to relations");
        }

        private static SocialPlayerDto[] SocialSlice(SocialPlayerDto[] players,int offset,int limit)
        {
            int count=Mathf.Min(limit,Mathf.Max(0,players.Length-offset)); var page=new SocialPlayerDto[count];
            Array.Copy(players,offset,page,0,count); return page;
        }

        private async Task VerifyNetworkScreens(string prefix,int width,int height)
        {
            var account=new AccountDto { id="layout_self",username=SampleAccount,nickname="橘子小队" };
            var members=new[] {
                new RoomMemberDto { accountId=account.id,nickname=account.nickname,team=1,playerSlot=0,ready=true },
                new RoomMemberDto { accountId="layout_guest",nickname="一起打球的朋友",team=1,playerSlot=1,ready=false }
            };
            var room=new RoomDto { id="LAYOUT01",name="橘子小队的房间",mode="teams",hostId=account.id,state="waiting",
                generation=2,version=1,capacity=40,allowSpectators=true,members=members };
            UnityEngine.Events.UnityAction noop=()=>{};
            ui.NetworkLobby(account,false,_=>{},noop,noop,noop,noop);
            ui.NetworkRooms(new RoomsDto { rooms=new[] {room,new RoomDto { id="LAYOUT02",name="一起玩自由模式",mode="free",state="running",capacity=50,members=members }} },_=>{},_=>{});
            await Capture(prefix+"network_lobby",width,height);
            ui.NetworkLobby(account,true,_=>{},noop,noop,noop,noop);
            ui.NetworkOnline(new OnlineDto { total=2,players=new[] {
                new OnlinePlayerDto { accountId=account.id,nickname=account.nickname,status="online" },
                new OnlinePlayerDto { accountId="layout_guest",nickname="一起打球的朋友",status="playing",roomId=room.id }
            }},0,_=>{},_=>{});
            await Capture(prefix+"network_online",width,height);
            await VerifySpectatingScreens(prefix,width,height);
            ui.NetworkCreate((mode,name,watch)=>{},noop);
            await Capture(prefix+"network_create",width,height);
            await VerifySocialScreens(prefix,width,height,account);
            ui.NetworkRoom(room,account.id,(ready,team)=>{},noop,noop,noop);
            await Capture(prefix+"network_room",width,height);
            ui.NetworkStateRetry("服务器暂时没有响应，刚才的操作结果仍待确认。",noop,noop);
            await Capture(prefix+"network_retry",width,height);
            ShowFixture();
            ui.NetworkAuth("http://[2409:8a38:80a2:dee0:18f3:5ab0:b901:8815]:7080",false,_=>{},(server,user,nick,password)=>{},noop);
            await Capture(prefix+"network_login",width,height);
            ui.CloseTopModal();
            ShowFixture();
        }

        private async Task VerifySocialScreens(string prefix,int width,int height,AccountDto account)
        {
            // All values below are explicit visual fixtures. No business client,
            // account mutation or match request is created by these callbacks.
            UnityEngine.Events.UnityAction noop=()=>{};
            int invited=0,matched=0,left=0,inbox=0,cancelled=0;
            var party=new PartyDto { id="layout_party",leaderId=account.id,state="idle",capacity=5,version=1,aiDifficulty=2,members=new[] {
                new PartyMemberDto { accountId=account.id,username=account.username,nickname=account.nickname,isLeader=true },
                new PartyMemberDto { accountId="layout_guest",username="guest_player",nickname="一起打球的朋友",isLeader=false }
            }};
            ui.NetworkParty(party,account.id,()=>invited++,()=>matched++,()=>left++,noop,()=>inbox++);
            Check(Find<Transform>("TeamRoster").childCount==5,"Party did not have exactly five own-team seats");
            Check(Find<Transform>("TeamChoice1")==null&&Find<Button>("创建队伍")==null&&Find<Button>("准备")==null,
                "Party page exposed custom-room creation, team selection or readiness");
            Check(Find<Transform>("TeamSeat3").Find("TeamAvatarClip")!=null,"The local party member is not in the centre seat");
            Check(Find<Transform>("PartyAILabel")==null&&Find<Button>("PartyAI1")==null&&Find<Button>("PartyAI2")==null&&Find<Button>("PartyAI3")==null,
                "Party page exposed manual AI labels or controls");
            await Capture(prefix+"team_party",width,height);
            await VerifyPartyNickname(prefix,width,height,party,account);
            await VerifyPartyDrawer(prefix,width,height,party,account);
            ui.NetworkParty(party,account.id,()=>invited++,()=>matched++,()=>left++,noop,()=>inbox++);
            await Click("TeamSeat2"); Check(invited==1,"Empty own-team seat did not request a party invite");
            Check(Find<Button>("组队邀请")==null&&Find<Button>("邀请好友")==null&&inbox==0,
                "Party page retained redundant top invitation shortcuts");
            await Click("开始团战匹配"); Check(matched==1,"Party leader did not invoke the explicit matchmaking callback");
            await Click("离开队伍"); Check(left==1,"Party leave callback was missing");
            ui.NetworkParty(party,"layout_guest",noop,noop,noop,noop,noop);
            Check(!Find<Button>("开始团战匹配").interactable,"A nonleader could start party matchmaking");
            Check(!Find<Button>("TeamSeat2").interactable,"A nonleader could invite from an empty party seat");
            Check(Find<Button>("PartyAI1")==null&&Find<Button>("PartyAI2")==null&&Find<Button>("PartyAI3")==null,"Nonleader page showed manual AI strength");
            party.state="matching";ui.NetworkParty(party,account.id,noop,noop,noop,noop,noop);
            Check(Find<Button>("PartyAI1")==null&&Find<Button>("PartyAI2")==null&&Find<Button>("PartyAI3")==null,"Matching page showed manual AI strength");
            party.state="playing"; ui.NetworkParty(party,account.id,noop,noop,noop,noop,noop);
            Check(!Find<Button>("开始团战匹配").interactable&&!Find<Button>("离开队伍").interactable&&
                Find<Text>("PartyState").text.Contains("队友仍在对局中"),"An active party could requeue or leave before teammates returned");
            party.state="busy"; ui.NetworkParty(party,account.id,noop,noop,noop,noop,noop);
            Check(!Find<Button>("开始团战匹配").interactable&&!Find<Button>("TeamSeat2").interactable&&!Find<Button>("离开队伍").interactable,
                "A busy party exposed idle-only operations");
            var progress=new MatchProgressDto { id="layout_match",mode="free",state="queued",elapsedSeconds=12,
                queuedPlayers=51,targetPlayers=50,hasPopulation=true };
            ui.NetworkMatching(progress,()=>cancelled++);
            Check(Find<Text>("MatchingPopulation").text=="当前排队 51 人",
                "Global queue population was mislabeled as one room's occupancy");
            Check(Find<Text>("MatchingSlots").text=="自由模式每局最多 50 人","Match capacity was not separate from queue population");
            string before=Find<Text>("MatchingElapsed").text;
            await Task.Delay(1200);
            Check(Find<Text>("MatchingElapsed").text!=before,"Matching wait time did not advance between HTTP polls");
            await Capture(prefix+"matching",width,height);
            ui.UpdateNetworkMatching(new MatchProgressDto { id=progress.id,mode="free",state="queued",elapsedSeconds=15,hasPopulation=false,targetPlayers=50 });
            Check(Find<Text>("MatchingPopulation").text.Contains("--"),"Unknown queue population became a fabricated number");
            await Click("取消匹配"); Check(cancelled==1,"Matching cancel callback was not invoked");
            ui.NetworkMatching(new MatchProgressDto { id="layout_party_match",mode="teams",state="queued",elapsedSeconds=20,
                queuedPlayers=7,targetPlayers=40,hasPopulation=true },null);
            Check(!Find<Button>("取消匹配").interactable&&Find<Button>("取消匹配").GetComponentInChildren<Text>().text=="等待队长取消",
                "Nonleader matchmaking cancellation was available or unexplained");

            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var records=new HistoryEntryDto[6];
            for(int index=0;index<records.Length;index++) records[index]=new HistoryEntryDto {
                id="layout_result_"+index,nickname=index==1?"一起打球的朋友":"橘子小队",
                mode=index%2==0?"free":"teams",source=index%2==0?"matchmaking":"custom",
                outcome=index==1||index==5?"left":"finished",rankScope=index%2==0?"player":"team",
                rank=index+1,hasRank=true,finalMass=index==1?0:2048-index*160,hasFinalMass=index!=2,
                bodyIngestions=21-index,hasBodyIngestions=index!=1,aliveSeconds=200+index*12,hasAliveSeconds=index!=1,
                endedAtUnixMs=now-index*86400000L,hasEndedAt=true
            };
            var profile=new ProfileDto { accountId="layout_profile",username="guest_player",nickname="一起打球的朋友",
                game=new PlayerGameDto {status="playing",roomId="fixture",mode="free",canJoin=true,canWatch=true,targetAccountId="layout_profile"},
                signature="和朋友一起，把每一场打得更好",following=3,followers=2,likes=4,isFollowing=false,isLiked=false,isSelf=false,
                statistics=new ProfileStatisticsDto { recordedMatches=6,completedMatches=4,departedMatches=2,wins=1,
                    bestCompletedRank=1,hasBestCompletedRank=true,largestFinalMass=2048,hasLargestFinalMass=true,
                    hasBodyIngestions=false,hasPlayerEliminations=false,hasAliveSeconds=false },
                history=FixtureHistory(records,0)
            };
            int followed=0,liked=0,requestedOffset=-1,joined=0,watched=0;
            Action<int> page=offset=> { requestedOffset=offset; profile.history=FixtureHistory(records,offset); ui.UpdateNetworkProfile(profile); };
            ui.NetworkProfile(profile,page,noop,value=> { followed++; profile.isFollowing=value; ui.UpdateNetworkProfile(profile); },
                value=> { liked++; profile.isLiked=value; ui.UpdateNetworkProfile(profile); },()=>joined++,()=>watched++);
            foreach(string removed in new[] {"照片","收藏","留言","个人成就","个人荣誉"})
                Check(Find<Button>(removed)==null,"Removed profile feature remains: "+removed);
            Check(Find<Text>("ProfileSocialCount0").text=="3"&&Find<Text>("ProfileSocialCount1").text=="2"&&Find<Text>("ProfileSocialCount2").text=="4",
                "Profile replaced the supplied social counts");
            await Capture(prefix+"profile_home",width,height);
            await Click("ProfileJoinGame");await Click("ProfileWatchGame");
            Check(joined==1&&watched==1,"Profile gameplay actions did not invoke selected player callbacks");
            profile.game.mode="teams";profile.game.canJoin=false;ui.UpdateNetworkProfile(profile);
            Check(Find<Button>("ProfileJoinGame")==null&&Find<Button>("ProfileWatchGame")!=null,"Team profile allowed late join or hid spectating");
            profile.game.mode="free";profile.game.canJoin=true;ui.UpdateNetworkProfile(profile);
            await Click("ProfileFollow"); await Click("ProfileLike");
            Check(followed==1&&liked==1&&profile.isFollowing&&profile.isLiked,"Profile social actions did not use real callbacks");
            await Click("ProfileGameNav");
            Check(Find<Text>("ProfileStatisticValue6").text=="--","Unknown accumulated survival time was shown as zero");
            await Capture(prefix+"profile_details",width,height);
            await Click("ProfileHistoryTab");
            Check(Find<Transform>("ProfileHistoryRows").childCount==4,"First history page omitted or fabricated records");
            var zeroMass=Find<Transform>("ProfileHistoryRow1").GetComponentsInChildren<Text>();
            Check(Array.Exists(zeroMass,text=>text.text=="0")&&Array.Exists(zeroMass,text=>text.text=="--"),
                "Actual zero mass and unknown metrics were not distinguished");
            await Capture(prefix+"profile_history",width,height);
            await Click("ProfileHistoryNext");
            Check(requestedOffset==4&&Find<Transform>("ProfileHistoryRows").childCount==2&&!Find<Button>("ProfileHistoryNext").interactable,
                "History pagination did not request the true next offset");
            await Capture(prefix+"profile_history_page2",width,height);
            profile.history=new ProfileHistoryDto { accountId=profile.accountId,offset=0,limit=4,total=0,records=new HistoryEntryDto[0] };
            ui.UpdateNetworkProfile(profile);
            Check(Find<Transform>("ProfileHistoryRows").childCount==1,"Empty history contained fabricated match rows");
            await Capture(prefix+"profile_history_empty",width,height);
            await VerifyRelationsCommunity(prefix,width,height);
            await VerifyFinalResults(prefix,width,height);
            await VerifyMutualWorld(prefix,width,height);
        }

        private async Task VerifySpectatingScreens(string prefix,int width,int height)
        {
            int profile=-1,watch=-1,next=0;string mode=null;
            var data=new SpectatingDto{mode="all",offset=0,limit=4,total=9,players=new SpectatingPlayerDto[4]};
            for(int i=0;i<4;i++)data.players[i]=new SpectatingPlayerDto{accountId="spectate-"+i,
                username=i==0?"正在发育的小球":i==3?"名字比较长也要显示完整的球友":"一起打球的朋友"+(i+1),
                mode=i%2==0?"free":"teams",rankLabel=i==0?"钻石5 · 2星":"白银 · 3星",spectatorCount=i+2,
                avatarSkinId=OfficialSkinCatalog.Skins[i].id+1};
            ui.NetworkSpectating(data,"all",value=>mode=value,p=>profile=Array.IndexOf(data.players,p),
                p=>watch=Array.IndexOf(data.players,p),()=>next++,()=>{});
            await Capture(prefix+"spectating_four_cards",width,height);
            await Click("SpectatingCard2");Check(profile==2&&watch==-1,"Spectating card did not open its own profile");
            await Click("SpectatingWatch1");Check(watch==1&&profile==2,"Spectating action used wrong card or invoked profile");
            await Click("SpectatingFilter_teams");Check(mode=="teams","Spectating mode callback missing");
            await Click("SpectatingNext");Check(next==1,"Spectating next batch callback missing");
            ui.UpdateNetworkSpectating(new SpectatingDto{mode="teams",limit=4,total=0,players=Array.Empty<SpectatingPlayerDto>()});
            Check(Find<Text>("SpectatingEmpty").text.Contains("没有可观战"),"Empty spectating page invented players");
            await Capture(prefix+"spectating_empty",width,height);
            ui.NetworkSpectatingFailed();Check(Find<Button>("SpectatingNext").interactable,"Spectating failure blocked retry");
            await Capture(prefix+"spectating_retry",width,height);
        }

        private async Task VerifyFinalResults(string prefix,int width,int height)
        {
            int exited=0;
            var rank=new RankDto { tier="白银",label="白银",tierIndex=1,points=120,rulesVersion=1 };
            ui.NetworkFinalResult(new FinalResultDto { state="pending",rank=rank },"layout_self",()=>exited++);
            Check(Find<Text>("FinalResultState")!=null&&!string.IsNullOrWhiteSpace(Find<Text>("FinalResultState").text),"Pending final result did not explain its state");
            Check(VisibleFinalRows()==0,"Pending final result fabricated leaderboard rows");
            await Capture(prefix+"final_result_pending",width,height);
            var freeRows=new FinalLeaderboardRowDto[50];
            for(int i=0;i<freeRows.Length;i++) freeRows[i]=new FinalLeaderboardRowDto {
                playerSlot=i,rank=i+1,accountId=i==0?"layout_self":i==1?"layout_friend":null,nickname=i==0?"橘子小队":i==1?"一起打球的朋友":"AI 球球 "+(i+1),isAi=i>1,
                finalMass=6000-i*73,bodyIngestions=45-i/2,playerEliminations=i%4,aliveSeconds=720-i*2,
                hasBodyIngestions=i!=2,hasPlayerEliminations=i!=2,hasAliveSeconds=i!=2
            };
            var free=new FinalResultDto { state="ready",rank=rank,board=new FinalLeaderboardDto {
                schemaVersion=1,roomId="fixture_final_free",roomGeneration=1,requestId="fixture_free_run",mode="free",phase="finished",rankScope="player",
                elapsedSeconds=720,tick=18000,endedAtUnixMs=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),hasEndedAt=true,rows=freeRows,teams=new FinalLeaderboardTeamDto[0]
            }};
            ui.UpdateNetworkFinalResult(free);
            Check(VisibleFinalRows()==10,"Free result first page did not show ten actual players");
            Check(Find<Text>("FinalSelfMarker")!=null&&Find<Text>("FinalSelfMarker").text.Contains("我"),"Final result did not mark the current player");
            Check(Array.Exists(Find<Transform>("FinalResultRow2").GetComponentsInChildren<Text>(),text=>text.text.Contains("--")),"Final result turned unknown authoritative metrics into zero");
            Check(Find<Text>("FinalCurrentRank")!=null&&Find<Text>("FinalCurrentRank").text.Contains("白银"),"Final result omitted actual current text rank");
            await Capture(prefix+"final_result_free",width,height);
            for(int i=0;i<4;i++) await Click("FinalResultNext");
            Check(Find<Transform>("FinalResultRow49")!=null&&!Find<Button>("FinalResultNext").interactable,"Final result pagination omitted the fiftieth seat");
            await Capture(prefix+"final_result_free_page5",width,height);
            var teamRows=new FinalLeaderboardRowDto[40]; var teams=new FinalLeaderboardTeamDto[8];
            for(int team=1;team<=8;team++) {
                teams[team-1]=new FinalLeaderboardTeamDto { teamId=team,rank=team,finalMass=9000-team*350 };
                for(int member=0;member<5;member++) { int slot=(team-1)*5+member;
                    teamRows[slot]=new FinalLeaderboardRowDto { playerSlot=slot,teamId=team,rank=team,accountId=slot==12?"layout_self":null,
                        nickname=slot==12?"橘子小队":"第"+team+"队成员"+(member+1),isAi=slot!=12,finalMass=1800-team*70,
                        bodyIngestions=24,playerEliminations=1,aliveSeconds=700,hasBodyIngestions=true,hasPlayerEliminations=true,hasAliveSeconds=true };
                }
            }
            ui.NetworkFinalResult(new FinalResultDto { state="ready",rank=rank,board=new FinalLeaderboardDto {
                schemaVersion=1,roomId="fixture_final_teams",roomGeneration=1,requestId="fixture_team_run",mode="teams",phase="finished",rankScope="team",
                elapsedSeconds=720,tick=18000,rows=teamRows,teams=teams
            }},"layout_self",()=>exited++);
            Check(Find<Button>("FinalTeamChoice8")!=null&&Find<Transform>("FinalResultRow12")!=null,"Team result omitted one of eight teams or did not initially select the player's team");
            Check(VisibleFinalRows()==5,"Team result did not show the selected team's five players");
            await Capture(prefix+"final_result_teams",width,height);
            await Click("FinalTeamChoice8"); Check(VisibleFinalRows()==5&&Find<Transform>("FinalResultRow39")!=null,"Final team selection did not show that team's five actual members");
            await Capture(prefix+"final_result_team8",width,height);
            await Click("FinalResultExit"); Check(exited==1,"Final leaderboard exit callback was not invoked");
        }

        private static int VisibleFinalRows()
        {
            int count=0; var root=GameObject.Find("ApplicationUI");
            if(root!=null) foreach(var item in root.GetComponentsInChildren<Transform>())
                if(item.gameObject.activeInHierarchy&&item.name.StartsWith("FinalResultRow",StringComparison.Ordinal)) count++;
            return count;
        }

        private async Task VerifyMutualWorld(string prefix,int width,int height)
        {
            var savedNamesField=typeof(PlayerIdentity).GetField("networkNames",BindingFlags.Static|BindingFlags.NonPublic);
            var savedNames=savedNamesField==null?null:(string[])savedNamesField.GetValue(null);
            var savedMutual=new System.Collections.Generic.List<int>();
            for(int i=0;i<64;i++) if(PlayerIdentity.IsMutual(i)) savedMutual.Add(i);
            WorldRenderer renderer=null;
            try
            {
                var model=new MatchSimulation(new MatchConfig(GameMode.Free,players:3,foodCount:0,playerStartMass:300,uniformStartMass:true));
                Array.Clear(model.Bodies,0,model.Bodies.Length); Array.Clear(model.VirusActive,0,model.VirusActive.Length);
                for(int owner=0;owner<3;owner++) {
                    var position=new V2(116+owner*12,125);
                    model.Bodies[owner*MatchConfig.MaxFragments]=new Body { Active=true,Owner=owner,ExternalId=owner*MatchConfig.MaxFragments,
                        Generation=1,Mass=300,Position=position,Previous=position };
                    model.PlayerMass[owner]=300;
                }
                PlayerIdentity.SetNetworkNames(new[] {"我","互关好友","单向关注"}); PlayerIdentity.SetMutualSlots(new[] {1});
                renderer=new WorldRenderer(); renderer.Camera.aspect=width/(float)height;
                ui.NetworkGameplay(new GameInput(),()=>{},()=>{},false,null); ui.UpdateHud(model,60,0); ui.NetworkLatency(18,true,true,true);
                ui.NetworkHudMessage("视觉示例：互关好友的握手位于球内上方，右侧仅单向关注");
                renderer.Render(model,1,.04f,0);
                Check(renderer.VisibleMutualMarkers==1,"World drew a handshake for a nonmutual slot or omitted the mutual slot");
                var meshField=typeof(WorldRenderer).GetField("mutualMesh",BindingFlags.Instance|BindingFlags.NonPublic);
                var mesh=meshField==null?null:(Mesh)meshField.GetValue(renderer);
                var texture=Resources.Load<Texture2D>("Art/mutual_handshake");
                Check(texture!=null&&texture.width==64&&texture.height==32,"Supplied 64x32 handshake bitmap resource missing or resized");
                var materialField=typeof(WorldRenderer).GetField("mutualMaterial",BindingFlags.Instance|BindingFlags.NonPublic);
                var material=materialField==null?null:(Material)materialField.GetValue(renderer);
                Check(material!=null&&material.mainTexture==texture&&material.shader!=null&&material.shader.name=="Ball/Textured",
                    "Handshake batch is not bound to the supplied bitmap and textured shader");
                Ball.Network.NetworkPresentation.BodyPresentationSample sample=new Ball.Network.NetworkPresentation.BodyPresentationSample(); float radius=0;
                Check(mesh!=null&&mesh.vertexCount>0&&renderer.TryGetBodyVisual(MatchConfig.MaxFragments,out sample,out radius),"Mutual body or shared handshake mesh missing");
                Check(mesh.bounds.size.y>0&&Mathf.Abs(mesh.bounds.size.x/mesh.bounds.size.y-texture.width/(float)texture.height)<.002f,
                    "Handshake geometry stretches the supplied bitmap aspect ratio");
                var uv=mesh.uv;
                Check(mesh.vertexCount==4&&uv.Length==4&&(uv[0]-Vector2.zero).sqrMagnitude<.000001f&&
                    (uv[1]-Vector2.right).sqrMagnitude<.000001f&&(uv[2]-Vector2.one).sqrMagnitude<.000001f&&
                    (uv[3]-Vector2.up).sqrMagnitude<.000001f,"Handshake quad does not sample the full bitmap exactly once");
                // Geometry is in world coordinates. Keep the handshake inside the circle, above the centred nickname.
                Check(Mathf.Abs(mesh.bounds.center.x-sample.Position.X)<.02f&&mesh.bounds.min.y>sample.Position.Y+radius*.30f,
                    "Handshake is not horizontally centred inside the ball above its nickname");
                foreach(var vertex in mesh.vertices) {
                    float dx=vertex.x-sample.Position.X,dy=vertex.y-sample.Position.Y;
                    Check(dx*dx+dy*dy<radius*radius,"Handshake vertex extends outside the mutual ball circle");
                }
                await Capture(prefix+"world_mutual_handshake",width,height,false,renderer.Camera);
                PlayerIdentity.SetMutualSlots(new[] {2}); renderer.Render(model,1,.04f,0);
                Check(renderer.VisibleMutualMarkers==1&&Mathf.Abs(mesh.bounds.center.x-model.Bodies[2*MatchConfig.MaxFragments].Position.X)<.02f,
                    "Changing mutual slot left a stale marker on the previous player");
                PlayerIdentity.SetMutualSlots(null); renderer.Render(model,1,.04f,0);
                Check(renderer.VisibleMutualMarkers==0&&mesh.vertexCount==0,"Clearing mutual relations left stale world handshakes");
                ui.NetworkHudMessage("视觉示例：清除互关后，不显示握手标记");
                await Capture(prefix+"world_mutual_cleared",width,height,false,renderer.Camera);
            }
            finally
            {
                if(renderer!=null) renderer.Dispose();
                PlayerIdentity.SetNetworkNames(savedNames); PlayerIdentity.SetMutualSlots(savedMutual.ToArray());
            }
        }

        private static ProfileHistoryDto FixtureHistory(HistoryEntryDto[] all,int offset)
        {
            int count=Mathf.Min(4,Mathf.Max(0,all.Length-offset));
            var records=new HistoryEntryDto[count]; Array.Copy(all,offset,records,0,count);
            return new ProfileHistoryDto { accountId="layout_profile",offset=offset,limit=4,total=all.Length,records=records };
        }

        private async void Start()
        {
            string originalName=PlayerIdentity.PlayerName; int originalSkin=PlayerIdentity.SelectedSkinId;
            string originalClipboard=GUIUtility.systemCopyBuffer;
            Application.logMessageReceived+=CountError;
            try
            {
                folder=Path.GetFullPath(Argument("--home-capture-folder",Path.Combine(Application.persistentDataPath,"HomeLayoutSmoke")));
                Directory.CreateDirectory(folder);
                await Wait(()=> (app=FindObjectOfType<BallApplication>())!=null,"application start");
                await Wait(()=>app.Route==AppRoute.Home,"home startup");
                ui=Field<ScreenUI>("ui");
                await VerifySize(1600,900);
                await VerifySize(2400,1080);
                Check(errors==0,"Runtime logged errors: "+errors);
                File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS\n1600x900 and 2400x1080\nSample account: orange_player (fixture only)\nCentred home primary controls and bottom navigation, no More button, unclipped controls, account versus round nickname, random nickname, logged-out state\nAccount, relations, lobby, default server free start, team shortcut and magic house callbacks\nNetwork lobby, online, custom room create/room, centred own-five-seat party, preserved invitation drawer with all/friends/recent filters and server paging, five-second invitation cooldown and exact callback retry count with busy/offline candidates disabled, editable 14-character party nickname, focused draft retained across latest deferred roster refresh and own/teammate name-skin atlas previews, live matching clock and queue count scope\nHome server button completed/slow/submillisecond UDP latency display fixture, pending retry and timeout states, removed HTTP/UDP explanation, unclipped text and separate arrow\nAbout rich-text IPv6 requirement, exact URL/group clipboard copy and restored original clipboard; real rank and unread-follower home badge\nInvitation notification fixed fixture: safe-area bottom-right anchor/insets and viewport bounds at both aspects, unchanged 500x214 size, cross-page preservation, busy gating and exact accept/reject callbacks without API requests\nFollowing/fans tabs, NEW badge acknowledgement, return-follow, profile/search cards and server pagination\nProfile home/social callbacks, detailed data, null-versus-zero history values, paging and empty history\nFinal leaderboard pending state, all 50 free seats over five pages, unknown metric display, current player marker, all eight team choices with own five teammates and exit callback\nWorld handshake shared-mesh fixture: supplied 64x32 bitmap bound to textured material, full UVs and 2:1 aspect preserved, only mutual owner, horizontally centred inside the ball above its nickname, every vertex within its circle, slot changes and stale marker clearing\nAll new social/matching/result/world screenshots use explicit fixture data and callbacks without business API calls\n");
                Debug.Log("BALL_HOME_LAYOUT_SMOKE PASSED screenshots="+folder);
                Application.Quit(0);
            }
            catch(Exception error)
            {
                Debug.LogError("BALL_HOME_LAYOUT_SMOKE FAILED "+error);
                Application.Quit(1);
            }
            finally
            {
                GUIUtility.systemCopyBuffer=originalClipboard;
                PlayerIdentity.SetPlayerName(originalName); PlayerIdentity.SelectSkin(originalSkin);
                Application.logMessageReceived-=CountError;
            }
        }

        private void CountError(string message,string stack,LogType type)
        { if(type==LogType.Error||type==LogType.Exception) errors++; }
    }
}
#endif
