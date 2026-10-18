#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Opt-in visual fixture. It never logs in or sends social requests.
    public sealed class RelationsLayoutSmoke : MonoBehaviour
    {
        private BallApplication app;
        private ScreenUI ui;
        private FriendsDto data;
        private string folder;
        private int errors;
        private bool returned;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(Array.IndexOf(Environment.GetCommandLineArgs(),"--relations-layout-smoke")<0) return;
            Application.runInBackground=true;
            new GameObject("RelationsLayoutSmoke").AddComponent<RelationsLayoutSmoke>();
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

        private async Task Click(string name)
        {
            Button button=null;
            await Wait(()=> (button=Find<Button>(name))!=null&&button.IsInteractable(),"button "+name);
            button.onClick.Invoke();
            await Task.Delay(90);
            Canvas.ForceUpdateCanvases();
        }

        private string[] VisibleFriends()
        {
            var visible=new List<string>();
            var root=GameObject.Find("ApplicationUI");
            if(root==null) return visible.ToArray();
            foreach(var row in root.GetComponentsInChildren<Transform>())
            {
                if(!row.name.StartsWith("RelationsFriendRow",StringComparison.Ordinal)||!row.gameObject.activeInHierarchy) continue;
                var labels=row.GetComponentsInChildren<Text>();
                foreach(var friend in data.friends)
                    if(Array.Exists(labels,label=>label.gameObject.activeInHierarchy&&label.text!=null&&label.text.Contains(friend.nickname)))
                        visible.Add(friend.nickname);
            }
            return visible.ToArray();
        }

        private static void Check(bool condition,string message)
        { if(!condition) throw new Exception(message); }

        private void ShowFixture()
        {
            ui.NetworkFriends(data,
                username=> { throw new Exception("Visual fixture must not send a friend request"); },
                friend=>ui.NetworkNotice("好友详情",friend.nickname,ShowFixture),
                friend=> { },friend=> { },request=> { },request=> { },friend=> { },
                ShowFixture,()=> { returned=true; app.ShowHome(); });
        }

        private static FriendsDto Fixture()
        {
            string[] names={"橘子队长","蓝莓小队","奶油小熊","薄荷森林","星河漫游","团子同学","海盐饼干","向日葵球","晚风星星","布丁十号"};
            var friends=new FriendDto[names.Length];
            for(int i=0;i<friends.Length;i++)
                friends[i]=new FriendDto { relationId="layout-relation-"+i,accountId="layout-account-"+i,
                    username="layout_"+(i+1).ToString("00"),nickname=names[i],
                    status=i==0?"playing":i==1?"room":i==2||i==3?"lobby":"offline",
                    roomId=i<2?"layout-room-"+i:null };
            return new FriendsDto { friends=friends,
                incoming=new[] { new FriendRequestDto { id="layout-in-1",accountId="layout-visitor-1",username="visitor_01",nickname="草莓棉花糖",createdAt=1720000000000 },
                    new FriendRequestDto { id="layout-in-2",accountId="layout-visitor-2",username="visitor_02",nickname="南瓜小伙伴",createdAt=1720000060000 } },
                outgoing=new[] { new FriendRequestDto { id="layout-out-1",accountId="layout-visitor-3",username="visitor_03",nickname="小小宇航员",createdAt=1720000120000 } } };
        }

        private async Task Capture(string name,int width,int height)
        {
            await Task.Delay(80);
            var root=GameObject.Find("ApplicationUI");
            Check(root!=null,"Application UI missing during capture");
            var canvas=root.GetComponent<Canvas>();
            var cameraObject=new GameObject("RelationsCaptureCamera",typeof(Camera));
            var camera=cameraObject.GetComponent<Camera>();
            camera.enabled=false;
            var renderer=Field<WorldRenderer>("worldRenderer");
            var original=renderer==null?null:renderer.Camera;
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
                // CanvasScaler and responsive layouts observe the capture camera's
                // pixel rect even on Macs that constrain the native window size.
                await Task.Delay(80); Canvas.ForceUpdateCanvases(); camera.Render();
                RenderTexture.active=target;
                pixels.ReadPixels(new Rect(0,0,width,height),0,0); pixels.Apply();
                File.WriteAllBytes(Path.Combine(folder,name+".png"),pixels.EncodeToPNG());
                Debug.Log("BALL_RELATIONS_LAYOUT_CAPTURE "+name+" "+width+"x"+height);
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
            ShowFixture(); await Task.Delay(100);
            await Wait(()=>Find<Button>("RelationsFollowing")!=null,"relations layout");
            foreach(string name in new[] {"RelationsFollowing","RelationsFans","RelationsOfficial","RelationsFind","RelationsRequests","RelationsBack","RelationsSort","RelationsPreviousPage","RelationsNextPage"})
                Check(Find<Button>(name)!=null,"Relations control missing: "+name);
            Check(Find<InputField>("RelationsSearch")!=null,"Relations search missing");
            await Click("RelationsFollowing");
            string pageOne=string.Join("|",VisibleFriends());
            Check(VisibleFriends().Length>0,"Following page has no fixture friends");
            await Capture(prefix+"following",width,height);
            await Click("RelationsNextPage");
            Check(VisibleFriends().Length>0&&string.Join("|",VisibleFriends())!=pageOne,"Next page did not change visible friends");
            await Capture(prefix+"following_page2",width,height);
            await Click("RelationsPreviousPage");
            Check(string.Join("|",VisibleFriends())==pageOne,"Previous page did not restore following list");
            string firstBeforeSort=VisibleFriends()[0];
            await Click("RelationsSort");
            Check(VisibleFriends().Length>0&&VisibleFriends()[0]!=firstBeforeSort,"Nickname sort did not change the first friend row");
            await Capture(prefix+"sorted",width,height);

            var search=Find<InputField>("RelationsSearch");
            search.text="布丁十号";
            await Task.Delay(100);
            var filtered=VisibleFriends();
            Check(filtered.Length==1&&filtered[0]=="布丁十号","Search did not filter the actual friend rows");
            ui.UpdateNetworkFriends(data);
            Check(Find<InputField>("RelationsSearch")==search&&search.text=="布丁十号"&&VisibleFriends().Length==1,
                "Quiet refresh replaced the search field or lost its filter");
            await Capture(prefix+"search",width,height);
            search=Find<InputField>("RelationsSearch");
            Check(search!=null,"Search field disappeared after filtering");
            search.text=""; await Task.Delay(100);

            await Click("RelationsFind");
            await Wait(()=>Find<InputField>("RelationsAddUsername")!=null,"find friend dialog");
            await Capture(prefix+"find",width,height);
            await Click("RelationsModalClose");
            Check(Find<InputField>("RelationsAddUsername")==null,"Find friend dialog remained active after closing");
            await Click("RelationsFans");
            Check(VisibleFriends().Length==0,"Fans placeholder reused the reciprocal friend records");
            await Capture(prefix+"fans",width,height);
            await Click("RelationsOfficial");
            Check(VisibleFriends().Length==0,"Official placeholder reused ordinary friend records");
            await Capture(prefix+"official",width,height);
            await Click("RelationsRequests");
            Check(Find<Button>("RelationsBack")!=null,"Requests lost back navigation");
            var requests=GameObject.Find("ApplicationUI").GetComponentsInChildren<Text>();
            foreach(string nickname in new[] {"草莓棉花糖","南瓜小伙伴","小小宇航员"})
                Check(Array.Exists(requests,label=>label.text!=null&&label.text.Contains(nickname)),"Requests did not render fixture "+nickname);
            await Capture(prefix+"requests",width,height);
            await Click("RelationsModalClose");
            await Click("RelationsBack");
            await Wait(()=>returned&&app.Route==AppRoute.Home,"relations back to home");
            returned=false;
        }

        private async Task VerifyHomeEntry()
        {
            var business=Field<BusinessClient>("business");
            Check(business==null||!business.LoggedIn,"Home auth fixture requires a logged-out application");
            app.ShowHome();
            await Click("关系");
            await Wait(()=>Find<Button>("RelationsFollowing")!=null,"home relations entry");
            Check(Find<InputField>("Username")==null,"Relations entry unexpectedly required login");
            await Click("RelationsFollowing");
            await Capture("2400x1080_home_relations",2400,1080);
            await Click("RelationsFind");
            var username=Find<InputField>("RelationsAddUsername");
            Check(username!=null,"Real relations entry did not open find dialog");
            username.text="layout_person";
            await Click("发送申请");
            await Wait(()=>Find<InputField>("Username")!=null&&Find<InputField>("Password")!=null,"relations login prompt");
            Check(Find<InputField>("RelationsAddUsername")==null,"Find dialog remained behind login prompt");
            await Capture("2400x1080_relations_login",2400,1080);
            await Click("AuthClose");
            await Wait(()=>Find<Button>("RelationsFollowing")!=null&&Find<InputField>("Username")==null,
                "cancel login back to relations");
            Check(Find<InputField>("Password")==null,"Login password field remained after cancelling");
            Check(Find<InputField>("RelationsAddUsername")==null,"Find dialog returned after cancelling login");
            await Capture("2400x1080_relations_login_cancelled",2400,1080);
            await Click("RelationsBack");
            await Wait(()=>app.Route==AppRoute.Home&&Find<Button>("关系")!=null&&Find<Button>("RelationsFollowing")==null,
                "actual relations back to home");
        }

        private async void Start()
        {
            Application.logMessageReceived+=CountError;
            try
            {
                folder=Path.GetFullPath(Argument("--relations-capture-folder",Path.Combine(Application.persistentDataPath,"RelationsLayoutSmoke")));
                Directory.CreateDirectory(folder);
                await Wait(()=> (app=FindObjectOfType<BallApplication>())!=null,"application start");
                await Wait(()=>app.Route==AppRoute.Home,"home startup");
                ui=Field<ScreenUI>("ui"); data=Fixture();
                await VerifySize(1600,720);
                await VerifySize(2400,1080);
                await VerifyHomeEntry();
                Check(errors==0,"Runtime logged errors: "+errors);
                File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS\n1600x720 and 2400x1080\nfollowing, pagination, sort, search and quiet refresh, find dialog, fans, official, requests, back\nactual home relations entry, logged-out login prompt, cancel login back to relations, back to home\n");
                Debug.Log("BALL_RELATIONS_LAYOUT_SMOKE PASSED screenshots="+folder);
                Application.Quit(0);
            }
            catch(Exception error)
            {
                Debug.LogError("BALL_RELATIONS_LAYOUT_SMOKE FAILED "+error);
                Application.Quit(1);
            }
            finally { Application.logMessageReceived-=CountError; }
        }

        private void CountError(string message,string stack,LogType type)
        { if(type==LogType.Error||type==LogType.Exception) errors++; }
    }
}
#endif
