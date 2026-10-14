#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Ball.Domain;
using Ball.Network;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Explicit development fixture, using the real UI, HTTP API and room sockets.
    public sealed class NetworkApplicationSmoke : MonoBehaviour
    {
        private BallApplication app;
        private BusinessClient guest, watcher;
        private RoomConnection guestSocket, watcherSocket, replacement;
        private int errors;
        private string folder;
        private static bool deviceBackgroundSmoke;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            bool enabled=Array.IndexOf(Environment.GetCommandLineArgs(),"-ballNetworkSmoke")>=0;
            if(Application.platform==RuntimePlatform.Android)
                using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))
                using(var intent=activity.Call<AndroidJavaObject>("getIntent"))
                {
                    enabled=intent.Call<bool>("getBooleanExtra","ballNetworkSmoke",false);
                    deviceBackgroundSmoke=intent.Call<bool>("getBooleanExtra","ballNetworkBackgroundSmoke",false);
                }
            if(enabled)
            { Application.runInBackground=true; new GameObject("NetworkApplicationSmoke").AddComponent<NetworkApplicationSmoke>(); }
        }
        private T Field<T>(string name)
        { return (T)typeof(BallApplication).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(app); }
        private void Click(string text)
        {
            foreach(var button in GameObject.Find("ApplicationUI").GetComponentsInChildren<Button>())
                if(button.interactable && (button.name==text||Array.Exists(button.GetComponentsInChildren<Text>(),label=>label.text==text)))
                { button.onClick.Invoke(); return; }
            throw new Exception("Button not found: "+text);
        }
        private static void Set(string name,string text)
        {
            foreach(var field in FindObjectsOfType<InputField>()) if(field.name==name) { field.text=text; return; }
            throw new Exception("Field not found: "+name);
        }
        private static void InvokeLifecycle(BallApplication target,string method,bool value)
        {
            var info=typeof(BallApplication).GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic);
            if(info==null) throw new Exception("Lifecycle method not found: "+method);
            info.Invoke(target,new object[]{value});
        }
        private async Task Wait(Func<bool> condition,string label,int timeout=15000)
        {
            float deadline=Time.realtimeSinceStartup+timeout/1000f;
            while(!condition())
            {
                guestSocket?.Pump(); watcherSocket?.Pump(); replacement?.Pump();
                if(Time.realtimeSinceStartup>deadline)
                    throw new Exception("Timeout: "+label+" UI="+string.Join("|",Array.ConvertAll(FindObjectsOfType<Text>(),item=>item.text)));
                await Task.Delay(20);
            }
        }
        private static bool TextExists(string text)
        { return Array.Exists(FindObjectsOfType<Text>(),label=>label.text==text); }
        private static bool TextContains(string text)
        { return Array.Exists(FindObjectsOfType<Text>(),label=>label.text!=null&&label.text.Contains(text)); }
        private async Task Capture(string name)
        {
            await Task.Delay(40);
            var canvas=GameObject.Find("ApplicationUI").GetComponent<Canvas>();
            var cameraObject=new GameObject("NetworkCaptureCamera",typeof(Camera));
            var camera=cameraObject.GetComponent<Camera>(); camera.enabled=false;
            var renderer=Field<WorldRenderer>("worldRenderer");
            var originalCamera=renderer==null?null:renderer.Camera;
            if(originalCamera!=null)
            { camera.CopyFrom(originalCamera); camera.transform.SetPositionAndRotation(originalCamera.transform.position,originalCamera.transform.rotation); camera.enabled=false; }
            else { camera.clearFlags=CameraClearFlags.SolidColor; camera.backgroundColor=Color.black; }
            var target=RenderTexture.GetTemporary(Screen.width,Screen.height,24);
            var previous=RenderTexture.active;
            var pixels=new Texture2D(Screen.width,Screen.height,TextureFormat.RGB24,false);
            var mode=canvas.renderMode; var oldCamera=canvas.worldCamera; float oldPlane=canvas.planeDistance;
            try
            {
                canvas.renderMode=RenderMode.ScreenSpaceCamera; canvas.worldCamera=camera; canvas.planeDistance=5;
                camera.targetTexture=target; Canvas.ForceUpdateCanvases(); camera.Render();
                RenderTexture.active=target; pixels.ReadPixels(new Rect(0,0,target.width,target.height),0,0); pixels.Apply();
                File.WriteAllBytes(Path.Combine(folder,name+".png"),pixels.EncodeToPNG());
            }
            finally
            {
                canvas.renderMode=mode; canvas.worldCamera=oldCamera; canvas.planeDistance=oldPlane;
                RenderTexture.active=previous; camera.targetTexture=null; RenderTexture.ReleaseTemporary(target);
                Destroy(pixels); Destroy(cameraObject);
            }
        }
        private async Task<RoomConnection> Connect(BusinessClient client,string room,string role)
        {
            var ticket=await client.Ticket(room,role,CancellationToken.None);
            var connection=new RoomConnection();
            try
            {
                await connection.ConnectAsync(ticket.endpoint,ticket.ticket,ticket.roomId,ticket.roomGeneration,CancellationToken.None);
                await Wait(()=> { connection.Pump(); return connection.Scene.Ready; },"fixture baseline");
                return connection;
            }
            catch { connection.Dispose(); throw; }
        }
        private async void Start()
        {
            Application.logMessageReceived+=CountError;
            folder=Application.platform==RuntimePlatform.Android?Path.Combine(Application.persistentDataPath,"NetworkSmoke"):
                Path.GetFullPath(Path.Combine(Application.dataPath,"../NetworkSmoke"));
            Directory.CreateDirectory(folder);
            try
            {
                await Task.Delay(1800); app=FindObjectOfType<BallApplication>();
                if(app==null) throw new Exception("Application missing");
                string suffix=DateTime.UtcNow.Ticks.ToString(), password=Guid.NewGuid().ToString("N");
                app.ShowNetworkAuth(true);
                Set("Username","u"+suffix); Set("Password",password); Set("Nickname","指南针");
                await Capture("register"); Click("注册并登录");
                await Wait(()=>TextExists("联机大厅")&&!Field<bool>("networkOperation"),"registration lobby");
                await Capture("lobby");
                var host=Field<BusinessClient>("business");
                guest=new BusinessClient(this,host.Endpoint); watcher=new BusinessClient(this,host.Endpoint);
                await guest.Register("g"+suffix,"番茄",password,CancellationToken.None);
                await watcher.Register("w"+suffix,"足球",password,CancellationToken.None);
                // Exercise the real social UI before opening the room. The
                // server tests cover the API contract; this verifies that an
                // incoming request reaches the page and that the detail view
                // returns to the live friend list without a stale refresh.
                await guest.AddFriend("u"+suffix,CancellationToken.None);
                Click("好友");
                await Wait(()=>!Field<bool>("networkOperation")&&TextContains("番茄"),"friend request list");
                Click("接受");
                FriendDto acceptedFriend=null;
                for(int attempt=0;attempt<50;attempt++)
                {
                    await Task.Delay(100);
                    var friends=await host.Friends(CancellationToken.None);
                    acceptedFriend=Array.Find(friends.friends??new FriendDto[0],value=>value.accountId==guest.Session.account.id);
                    if(acceptedFriend!=null) break;
                }
                if(acceptedFriend==null) throw new Exception("Friend request was not accepted from UI");
                await Wait(()=>!Field<bool>("networkOperation")&&TextContains("番茄"),"friend list after accept");
                Click("详情"); await Wait(()=>TextExists("好友详情"),"friend detail page");
                await Capture("friend_detail"); Click("返回");
                await Wait(()=>TextContains("我的好友")&&!Field<bool>("networkOperation"),"friend detail return");
                Click("返回"); await Wait(()=>TextExists("联机大厅")&&TextExists("在线玩家")&&!Field<bool>("networkOperation"),"friends back to lobby");
                Click("在线玩家"); await Wait(()=>!Field<bool>("networkOperation"),"online query");
                if(!Field<bool>("networkLobbyOnline")||!TextExists("番茄")) throw new Exception("Online tab did not show guest");
                await Capture("online"); Click("创建房间"); Set("RoomName","联机验证房间"); Click("创建");
                await Wait(()=>Field<bool>("networkRoomVisible"),"create room");
                string room=Field<RoomDto>("activeRoom").id;
                // Send a team invite through the room UI, then accept it from
                // the second business client. The host page must observe the
                // membership change through its normal room poll.
                Click("邀请好友"); await Wait(()=>TextContains("番茄"),"invite friend list"); Click("邀请");
                await Wait(()=>!Field<bool>("networkOperation")&&TextContains("番茄"),"invite sent");
                var invites=new RoomInvitesDto();
                for(int attempt=0;attempt<50;attempt++)
                {
                    await Task.Delay(100); invites=await guest.RoomInvites(CancellationToken.None);
                    if(Array.Exists(invites.invites??new RoomInviteDto[0],value=>value.status=="pending")) break;
                }
                var pendingInvite=Array.Find(invites.invites??new RoomInviteDto[0],value=>value.status=="pending");
                if(pendingInvite==null) throw new Exception("Team invite was not created");
                var joined=await guest.AcceptRoomInvite(pendingInvite.id,CancellationToken.None);
                var guestMember=Array.Find(joined.room.members??new RoomMemberDto[0],value=>value.accountId==guest.Session.account.id);
                if(guestMember==null) throw new Exception("Accepted invite did not add guest member");
                Click("返回"); await Wait(()=>Field<bool>("networkRoomVisible"),"invite return to room");
                await Wait(()=>Field<RoomDto>("activeRoom").members.Length==2,"member poll");
                Click("准备"); await Wait(()=>Field<bool>("networkRoomVisible")&&!Field<bool>("networkOperation"),"host ready");
                await guest.Ready(room,true,guestMember.team,CancellationToken.None);
                await Wait(()=>Array.TrueForAll(Field<RoomDto>("activeRoom").members,member=>member.ready),"ready poll");
                await Capture("room"); Click("开始对局");
                await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")!=null,"host game");
                guestSocket=await Connect(guest,room,"player"); watcherSocket=await Connect(watcher,room,"watch");
                if(guestSocket.Scene.ControlledSlot!=guestMember.playerSlot||watcherSocket.Scene.ControlledSlot!=-1)
                    throw new Exception("Fixture identity mismatch");
                var connection=Field<RoomConnection>("roomConnection"); uint tick=connection.Scene.ServerTick;
                var input=Field<GameInput>("input"); input.SetTouchDirection(new V2(.3f,.15f),false); input.QueueSplit(); input.FeedHeld=true;
                int processed=0; connection.InputProcessed+=result=>processed++;
                for(int i=0;i<60;i++)
                {
                    guestSocket.Submit(new PlayerCommand { Direction=new V2(-.2f,.1f),Split=i==0,Feed=true });
                    guestSocket.Pump(); watcherSocket.Pump(); await Task.Delay(40);
                }
                if(connection.Scene.ServerTick<=tick+20||processed<10) throw new Exception("No continuous input/state processing");
                if(Application.platform==RuntimePlatform.Android&&!app.NetworkWifiLockHeld)
                    throw new Exception("Foreground network match did not acquire Wi-Fi lock");
                Debug.Log("BALL_WIFI_LIFECYCLE foreground held="+app.NetworkWifiLockHeld+" mode="+app.NetworkWifiLockMode);
                input.Clear(); await Capture("gameplay");
                var ui=Field<ScreenUI>("ui"); ui.OpenNetworkSettings(()=>input.Clear());
                tick=connection.Scene.ServerTick; await Task.Delay(400);
                if(Field<RoomConnection>("roomConnection")!=connection||connection.Scene.ServerTick<=tick)
                    throw new Exception("Settings left or paused authority connection");
                await Capture("settings"); ui.CloseTopModal();
                uint resumeGeneration=connection.Scene.SessionGeneration;
                uint suspendVersion=Field<uint>("networkSuspendVersion");
                input.SetTouchDirection(new V2(.3f,.15f),false); input.FeedHeld=true; input.QueueSplit();
                if(deviceBackgroundSmoke)
                {
                    Debug.Log("BALL_NETWORK_BACKGROUND_READY session="+resumeGeneration);
                    await Wait(()=>Field<uint>("networkSuspendVersion")>suspendVersion,"ADB HOME pause",30000);
                    if(Field<bool>("applicationPaused")&&Field<RoomConnection>("roomConnection")!=null)
                        throw new Exception("Background did not release room socket");
                    if(app.NetworkWifiLockHeld) throw new Exception("Background retained Wi-Fi lock");
                    await Wait(()=>!Field<bool>("applicationPaused"),"ADB foreground resume",25000);
                }
                else
                {
                    InvokeLifecycle(app,"OnApplicationPause",true);
                    await Task.Delay(120);
                    if(Field<RoomConnection>("roomConnection")!=null) throw new Exception("Background did not release room socket");
                    if(app.NetworkWifiLockHeld) throw new Exception("Background retained Wi-Fi lock");
                    InvokeLifecycle(app,"OnApplicationPause",false);
                }
                await Wait(()=>Field<RoomConnection>("roomConnection")!=null&&
                    Field<RoomConnection>("roomConnection").Scene.Ready&&
                    Field<RoomConnection>("roomConnection").Scene.SessionGeneration>resumeGeneration,
                    "background resume recovery",25000);
                connection=Field<RoomConnection>("roomConnection");
                if(input.FeedHeld||input.TouchDirection.LengthSquared!=0||input.KeepLastDirection)
                    throw new Exception("Background restored stale held input");
                int resumedSplits=0;
                connection.InputSubmitted+=frame=> { if(frame.SplitActionSeq!=0||frame.FeedHeld) resumedSplits++; };
                await Task.Delay(280);
                if(Application.platform==RuntimePlatform.Android&&!app.NetworkWifiLockHeld)
                    throw new Exception("Resumed match did not reacquire Wi-Fi lock");
                Debug.Log("BALL_WIFI_LIFECYCLE resumed held="+app.NetworkWifiLockHeld);
                if(resumedSplits!=0) throw new Exception("Background replayed stale split/feed actions");
                Debug.Log("BALL_NETWORK_BACKGROUND_RECOVERED old_session="+resumeGeneration+" new_session="+connection.Scene.SessionGeneration+" stale_actions="+resumedSplits+" device="+deviceBackgroundSmoke);
                await Capture("background_recovered");
                if(deviceBackgroundSmoke)
                {
                    // The fixture owns two extra sockets outside BallApplication.
                    // Android may close them while the process is backgrounded;
                    // reconnect them before the later watch assertions.
                    guestSocket?.Dispose(); guestSocket=await Connect(guest,room,"player");
                    watcherSocket?.Dispose(); watcherSocket=await Connect(watcher,room,"watch");
                    Debug.Log("BALL_NETWORK_BACKGROUND_FIXTURE_SOCKETS_READY");
                }
                uint oldSession=connection.Scene.SessionGeneration;
                replacement=await Connect(host,room,"player");
                await Wait(()=>Field<RoomConnection>("roomConnection")!=null&&Field<RoomConnection>("roomConnection").Scene.SessionGeneration>oldSession,
                    "automatic reconnect",25000);
                replacement.Dispose(); replacement=null; await Capture("reconnected");
                watcherSocket.Watch(guestMember.playerSlot,1);
                await Wait(()=>watcherSocket.Scene.ObservedSlot==guestMember.playerSlot,"watch target");
                guestSocket.Dispose(); guestSocket=null; watcherSocket.Dispose(); watcherSocket=null;
                Click("返回大厅"); await Wait(()=>TextExists("联机大厅")&&!Field<bool>("networkOperation"),"leave game");
                if(app.NetworkWifiLockHeld) throw new Exception("Lobby retained Wi-Fi lock");
                Debug.Log("BALL_WIFI_LIFECYCLE lobby held="+app.NetworkWifiLockHeld);
                var me=await host.Me(CancellationToken.None);
                if(me.room!=null&&!string.IsNullOrEmpty(me.room.id)) throw new Exception("Leave did not retire room membership");
                Click("自由匹配"); await Wait(()=>Field<string>("matchingId")!=null,"match submission");
                Click("返回"); await Wait(()=>TextExists("联机大厅")&&!Field<bool>("networkOperation"),"match cancellation");
                me=await host.Me(CancellationToken.None);
                if(me.match!=null&&!string.IsNullOrEmpty(me.match.id)&&me.match.state!="cancelled") throw new Exception("Match cancellation failed");
                await guest.Heartbeat(CancellationToken.None);
                Click("退出账号"); await Wait(()=>app.Route==AppRoute.Home&&TextExists("开始比赛")&&!host.LoggedIn,"host logout");
                app.ShowNetworkAuth(false); Set("Username","w"+suffix); Set("Password",password); Click("登录");
                await Wait(()=>TextExists("联机大厅")&&!Field<bool>("networkOperation"),"existing account login");
                Click("在线玩家"); await Wait(()=>!Field<bool>("networkOperation"),"spectator online query");
                Click("观战");
                await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")!=null&&
                    Field<RoomConnection>("roomConnection").Scene.ObservedSlot==guestMember.playerSlot,"online selected player watch");
                if(Field<RoomConnection>("roomConnection").Scene.ControlledSlot!=-1) throw new Exception("Spectator gained player input authority");
                await Capture("spectator"); Click("›");
                await Wait(()=>Field<RoomConnection>("roomConnection").Scene.ObservedSlot!=guestMember.playerSlot,"spectator UI next target");
                var spectatorBefore=Field<RoomConnection>("roomConnection");
                int spectatorTarget=spectatorBefore.Scene.ObservedSlot;
                uint spectatorGeneration=spectatorBefore.Scene.SessionGeneration;
                InvokeLifecycle(app,"OnApplicationPause",true); await Task.Delay(120); InvokeLifecycle(app,"OnApplicationPause",false);
                await Wait(()=>Field<RoomConnection>("roomConnection")!=null&&
                    Field<RoomConnection>("roomConnection").Scene.SessionGeneration>spectatorGeneration&&
                    Field<RoomConnection>("roomConnection").Scene.ObservedSlot==spectatorTarget,"spectator background target recovery",25000);
                if(Field<RoomConnection>("roomConnection").Scene.ControlledSlot!=-1) throw new Exception("Background granted spectator control");
                Debug.Log("BALL_NETWORK_SPECTATOR_RESUME PASSED target="+spectatorTarget);
                Click("返回大厅"); await Wait(()=>TextExists("联机大厅")&&!Field<bool>("networkOperation"),"spectator leave");
                me=await guest.Me(CancellationToken.None);
                if(me.room==null||me.room.id!=room) throw new Exception("Spectator exit retired target membership");
                Click("退出账号"); await Wait(()=>app.Route==AppRoute.Home&&TextExists("开始比赛")&&!Field<BusinessClient>("business").LoggedIn,"watcher logout");
                app.ShowNetworkAuth(false); Set("Username","u"+suffix); Set("Password",password); Click("登录");
                await Wait(()=>TextExists("联机大厅")&&!Field<bool>("networkOperation"),"host relogin");
                Click("自由匹配");
                await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")!=null,"successful matching",20000);
                await Capture("matched"); Click("返回大厅");
                await Wait(()=>TextExists("联机大厅")&&!Field<bool>("networkOperation"),"matched game leave");
                await guest.Leave(room,CancellationToken.None);
                await guest.Logout(CancellationToken.None); await watcher.Logout(CancellationToken.None);
                Click("退出账号"); await Wait(()=>app.Route==AppRoute.Home&&TextExists("开始比赛")&&!Field<BusinessClient>("business").LoggedIn,"logout");
                if(errors!=0) throw new Exception("Runtime logged errors: "+errors);
                Debug.Log("BALL_NETWORK_APPLICATION_SMOKE PASSED processed="+processed+" screenshots="+folder);
                Application.Quit(0);
            }
            catch(Exception error) { Debug.LogError("BALL_NETWORK_APPLICATION_SMOKE FAILED "+error); Application.Quit(1); }
            finally { guestSocket?.Dispose(); watcherSocket?.Dispose(); replacement?.Dispose(); guest?.Dispose(); watcher?.Dispose(); }
        }
        private void CountError(string message,string stack,LogType type)
        { if(type==LogType.Error||type==LogType.Exception) errors++; }
    }
}
#endif
