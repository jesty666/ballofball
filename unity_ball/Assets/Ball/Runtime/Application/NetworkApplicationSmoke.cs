#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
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
        private Button FindButton(string text,string rowText=null)
        {
            var root=GameObject.Find("ApplicationUI");
            if(root==null) return null;
            foreach(var button in root.GetComponentsInChildren<Button>())
            {
                if(!button.isActiveAndEnabled||!button.IsInteractable()||
                    (button.name!=text&&!Array.Exists(button.GetComponentsInChildren<Text>(),label=>label.text==text))) continue;
                if(rowText!=null)
                {
                    var row=button.transform.parent;
                    while(row!=null&&!row.name.StartsWith("NetworkRow",StringComparison.Ordinal)&&
                        !row.name.StartsWith("RelationsFriendRow",StringComparison.Ordinal)&&
                        !row.name.StartsWith("RelationsSocialRow",StringComparison.Ordinal)&&
                        !row.name.StartsWith("SocialSearchPlayer",StringComparison.Ordinal)&&
                        !row.name.StartsWith("PartyCandidate",StringComparison.Ordinal)) row=row.parent;
                    if(row==null||!Array.Exists(row.GetComponentsInChildren<Text>(),label=>label.text==rowText||
                        (label.text!=null&&label.text.StartsWith(rowText+"  @",StringComparison.Ordinal)))) continue;
                }
                return button;
            }
            return null;
        }
        private async Task Click(string text,string rowText=null)
        {
            Button button=null;
            await Wait(()=>!Field<bool>("networkOperation")&&(button=FindButton(text,rowText))!=null,
                "button "+text+(rowText==null?"":" for "+rowText));
            button.onClick.Invoke();
        }
        private async Task ExitCurrentGame()
        {
            await Click("设置"); await Click("退出游戏"); await Click("ExitCurrentGame");
        }
        private async Task<ProfileHistoryDto> HistoryContaining(BusinessClient reader,string accountId,string roomId,string mode)
        {
            float deadline=Time.realtimeSinceStartup+20;
            do
            {
                var history=await reader.History(accountId,0,CancellationToken.None);
                var record=Array.Find(history.records??new HistoryEntryDto[0],entry=>entry!=null&&entry.roomId==roomId);
                if(record!=null)
                {
                    if(record.source!="matchmaking"||record.mode!=mode||record.outcome!="left"||
                        !record.hasRank||record.rank<1||record.rankScope!=(mode=="teams"?"team":"player")||
                        !record.hasEndedAt||record.endedAtUnixMs<=0||float.IsNaN(record.elapsedSeconds)||
                        float.IsInfinity(record.elapsedSeconds)||record.elapsedSeconds<=0||!record.hasFinalMass||record.finalMass<0)
                        throw new Exception("Authoritative history source/rank/time fields are invalid for "+mode);
                    return history;
                }
                guestSocket?.Pump(); watcherSocket?.Pump(); await Task.Delay(200);
            } while(Time.realtimeSinceStartup<deadline);
            throw new Exception("Timed out waiting for authoritative history for "+mode);
        }
        private Task WaitForLobby(string label)
        {
            // Home keeps its own "联机大厅" shortcut visible behind login.
            // /me begins after networkOperation resets, so that caption alone
            // cannot prove authentication and the lobby refresh have finished.
            return Wait(()=>Field<bool>("networkLobbyVisible")&&!Field<bool>("networkOperation")&&
                Field<BusinessClient>("business")!=null&&Field<BusinessClient>("business").LoggedIn&&
                FindButton("在线玩家")!=null,label);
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
        private static bool HomeAccountIs(string username)
        {
            var account=GameObject.Find("HomeAccount");
            var label=account==null?null:account.GetComponent<Text>();
            return label!=null&&label.text==username;
        }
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
                await Click("开始游戏");
                await Wait(()=>Array.Exists(FindObjectsOfType<InputField>(),field=>field.name=="Username"),"default server requires authentication");
                if(Field<string>("pendingHomeNetworkMode")!="free"||app.Match!=null)
                    throw new Exception("Default home start entered local practice or lost server intent");
                app.ShowHome();
                Debug.Log("BALL_HOME_DEFAULT_SERVER PASSED");
                string suffix=DateTime.UtcNow.Ticks.ToString(), password=Guid.NewGuid().ToString("N");
                string guestName="番茄"+password.Substring(0,6), watcherName="足球"+password.Substring(0,6);
                app.ShowNetworkAuth(true);
                Set("Username","u"+suffix); Set("Password",password);
                await Capture("register"); await Click("注册并登录");
                await WaitForLobby("registration lobby");
                await Capture("lobby");
                var host=Field<BusinessClient>("business");
                string hostAccountId=host.Session.account.id;
                app.ShowHome();
                await Wait(()=>HomeAccountIs(host.Session.account.username),"home authenticated username");
                var homeName=Array.Find(FindObjectsOfType<InputField>(),field=>field.name=="PlayerName");
                if(homeName==null) throw new Exception("Home nickname field missing");
                string originalName=PlayerIdentity.PlayerName;
                try
                {
                    homeName.text="临时比赛昵称"; homeName.onEndEdit.Invoke(homeName.text);
                    if(PlayerIdentity.PlayerName!="临时比赛昵称") throw new Exception("Home nickname edit was not saved");
                    if(!HomeAccountIs(host.Session.account.username)) throw new Exception("Nickname edit replaced authenticated home username");
                    await Capture("home_authenticated");
                }
                finally { homeName.text=originalName; homeName.onEndEdit.Invoke(homeName.text); }
                Debug.Log("BALL_HOME_ACCOUNT_IDENTITY PASSED");
                await Click("开始游戏");
                await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")!=null,"home free matchmaking");
                var freeRoom=Field<RoomDto>("activeRoom");
                if(freeRoom.mode!="free"||freeRoom.capacity!=MatchConfig.MaxFreePlayers||
                    Field<RoomConnection>("roomConnection").Scene.Config.Players!=MatchConfig.MaxFreePlayers)
                    throw new Exception("Home start did not allocate the 50-player free mode");
                await Capture("home_free_matched");
                string freeRoomId=freeRoom.id;
                await ExitCurrentGame(); await WaitForLobby("leave home free match");
                Debug.Log("BALL_HOME_FREE_MATCH PASSED capacity=50");
                guest=new BusinessClient(this,host.Endpoint); watcher=new BusinessClient(this,host.Endpoint);
                await guest.Register("g"+suffix,guestName,password,CancellationToken.None);
                await watcher.Register("w"+suffix,watcherName,password,CancellationToken.None);
                // Direct follows create durable directional follower notices.
                // The main UI now follows back rather than approving legacy requests.
                await guest.Follow(hostAccountId,true,CancellationToken.None);
                var incomingOverview=await host.Overview(CancellationToken.None);
                if(incomingOverview.unreadFollowers!=1) throw new Exception("Direct follow did not create a new-follower notification");
                var incomingRelations=await host.SocialRelations(0,0,CancellationToken.None);
                var newFan=Array.Find(incomingRelations.followers??new SocialPlayerDto[0],value=>value.accountId==guest.Session.account.id);
                if(newFan==null||!newFan.isNew||string.IsNullOrEmpty(newFan.eventId)||newFan.mutual||!newFan.followsYou)
                    throw new Exception("New follower direction or persistent event identity is invalid");
                app.ShowHome();
                await Wait(()=>FindButton("HomeRelationsBadge")!=null,"home new-follower notification",15000);
                await Capture("home_new_follower"); await Click("HomeRelationsBadge");
                await Click("RelationsFans");
                await Wait(()=>!Field<bool>("networkOperation")&&FindButton("SocialFollow",guestName)!=null,"new follower row");
                await Capture("new_follower");
                await Click("SocialFollow",guestName);
                ProfileDto reciprocal=null;
                for(int attempt=0;attempt<50;attempt++)
                {
                    await Task.Delay(100);reciprocal=await host.Profile(guest.Session.account.id,CancellationToken.None);
                    if(reciprocal.isMutual&&reciprocal.isFollowing&&reciprocal.isFollowedBy) break;
                }
                if(reciprocal==null||!reciprocal.isMutual) throw new Exception("Following back through the fans UI did not establish mutual edges");
                var reciprocalOverview=await guest.Overview(CancellationToken.None);
                if(reciprocalOverview.unreadFollowers!=1) throw new Exception("Following back did not notify the original follower");
                await Wait(()=>!Field<bool>("networkOperation")&&FindButton("SocialProfile",guestName)!=null,"mutual fan profile button");
                await Capture("mutual_followers");
                await Click("SocialProfile",guestName); await Wait(()=>TextExists("个人资料")&&Field<ProfileDto>("currentProfile")!=null&&
                    Field<ProfileDto>("currentProfile").accountId==guest.Session.account.id,"friend profile page");
                var shownProfile=Field<ProfileDto>("currentProfile");
                if(shownProfile.rank==null||string.IsNullOrEmpty(shownProfile.rank.label)) throw new Exception("Profile omitted its persisted text rank");
                await Capture("friend_detail"); await Click("返回");
                await Wait(()=>FindButton("RelationsFollowing")!=null&&!Field<bool>("networkOperation"),"friend detail return");
                await Click("RelationsBack");
                app.ShowHome();await Click("联机大厅");await WaitForLobby("social return to lobby");
                Debug.Log("BALL_DIRECTIONAL_FOLLOW_UI PASSED new_follower=1 reciprocal_notice=1 mutual=true rank="+shownProfile.rank.label);
                await guest.Heartbeat(CancellationToken.None);
                await Click("在线玩家"); await Wait(()=>Field<bool>("networkLobbyOnline")&&!Field<bool>("networkOperation")&&TextExists(guestName),"online query");
                if(!Field<bool>("networkLobbyOnline")||!TextExists(guestName)) throw new Exception("Online tab did not show guest");
                await Capture("online");
                var custom=await watcher.Create("teams","smoke 独立自建房",true,CancellationToken.None);
                if(custom.matched||custom.members.Length!=1||custom.capacity!=40||(await watcher.Party(CancellationToken.None)).party!=null)
                    throw new Exception("Custom room API became a matchmaking party");
                await watcher.Leave(custom.id,CancellationToken.None);
                Debug.Log("BALL_CUSTOM_ROOM_SEPARATE PASSED capacity=40");
                app.ShowHome(); await Click("团战模式");
                await Wait(()=>Field<bool>("networkPartyVisible")&&Field<PartyDto>("currentParty")!=null&&
                    FindButton("开始团战匹配")!=null&&!Field<bool>("networkOperation"),"home five-person party entry");
                if(Field<RoomDto>("activeRoom")!=null||Field<string>("matchingId")!=null)
                    throw new Exception("Team entry unexpectedly created a room or began matchmaking");
                var party=Field<PartyDto>("currentParty");
                if(party.capacity!=5||party.members.Length!=1||party.state!="idle"||party.leaderId!=host.Session.account.id)
                    throw new Exception("Home team entry did not create an independent one-person party");
                await Capture("team_entry");
                // A second user who already opened teams has an idle solo
                // party. Acceptance must atomically replace it, not reject a
                // normal UI entry or silently dissolve an established group.
                var guestSolo=await guest.CreateParty(CancellationToken.None);
                var roster=GameObject.Find("TeamRoster");
                if(roster==null||roster.transform.childCount!=5||roster.transform.Find("TeamSeat3")==null)
                    throw new Exception("Party UI does not show exactly five seats with self in the center");
                await Click("TeamSeat2");
                await Wait(()=>GameObject.Find("PartyInviteDrawer")!=null&&!Field<bool>("networkOperation"),"plus opens invite drawer");
                await Capture("party_invite_all");
                await Click("PartyCandidates近期");
                await Wait(()=>!Field<bool>("networkOperation")&&TextContains("暂无最近对局的玩家"),"real recent-opponents tab has no fabricated contacts");
                await Capture("party_invite_recent_empty");
                await Click("PartyCandidates好友");
                await Wait(()=>!Field<bool>("networkOperation")&&FindButton("InvitePartyCandidate",guestName)!=null,"mutual invite candidate");
                await Capture("party_invite_friends");
                await Click("InvitePartyCandidate",guestName);
                await Wait(()=>!Field<bool>("networkOperation")&&TextContains(guestName),"invite sent");
                var invites=new PartyInvitesDto();
                for(int attempt=0;attempt<50;attempt++)
                {
                    await Task.Delay(100); invites=await guest.PartyInvites(CancellationToken.None);
                    if(Array.Exists(invites.invites??new PartyInviteDto[0],value=>value.status=="pending")) break;
                }
                var pendingInvite=Array.Find(invites.invites??new PartyInviteDto[0],value=>value.status=="pending"&&value.partyId==party.id);
                if(pendingInvite==null) throw new Exception("Party invite was not created");
                var joined=await guest.AcceptPartyInvite(pendingInvite.id,CancellationToken.None);
                if(joined.party.id!=party.id||joined.party.id==guestSolo.id||joined.party.members.Length!=2||joined.party.capacity!=5)
                    throw new Exception("Accepted party invite did not replace the idle solo roster");
                await Click("PartyCandidatesClose"); await Wait(()=>Field<bool>("networkPartyVisible")&&GameObject.Find("PartyInviteDrawer")==null,"close drawer to party");
                await Wait(()=>Field<PartyDto>("currentParty").members.Length==2,"party membership poll");
                if(Field<RoomDto>("activeRoom")!=null) throw new Exception("Inviting a teammate created a custom room");
                await Capture("party"); await Click("开始团战匹配");
                await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")!=null,"host game");
                if(Field<RoomConnection>("roomConnection").Scene.Config.Players!=40||Field<RoomConnection>("roomConnection").Scene.TeamCount!=8)
                    throw new Exception("Team game baseline did not contain eight five-player teams");
                string room=Field<RoomDto>("activeRoom").id;
                var guestMe=await guest.Me(CancellationToken.None);
                if(guestMe.match==null||guestMe.match.state!="assigned"||guestMe.match.partyId!=party.id||guestMe.match.roomId!=room||
                    !guestMe.match.hasPopulation||guestMe.match.matchedPlayers!=2||guestMe.match.targetPlayers!=40)
                    throw new Exception("Party member did not discover the shared real two-human matching result through /me");
                var assigned=await guest.Room(room,CancellationToken.None);
                var guestMember=Array.Find(assigned.members??new RoomMemberDto[0],value=>value.accountId==guest.Session.account.id);
                var hostMember=Array.Find(assigned.members??new RoomMemberDto[0],value=>value.accountId==host.Session.account.id);
                if(!assigned.matched||guestMember==null||hostMember==null||guestMember.team!=hostMember.team||guestMember.playerSlot==hostMember.playerSlot)
                    throw new Exception("Matchmaking split the invited party or reused one player slot");
                Debug.Log("BALL_HOME_TEAM_INVITE_START PASSED teams=8 capacity=40 humans=2 party_capacity=5 team="+guestMember.team);
                var mutualRoom=await host.RoomSocial(room,CancellationToken.None);
                if(mutualRoom.roomGeneration!=assigned.generation||!Array.Exists(mutualRoom.mutualSlots??new int[0],value=>value==guestMember.playerSlot))
                    throw new Exception("Authoritative room relationships omitted the mutual teammate's player slot");
                Debug.Log("BALL_ROOM_MUTUAL_MARKER PASSED slot="+guestMember.playerSlot);
                guestSocket=await Connect(guest,room,"player"); watcherSocket=await Connect(watcher,room,"watch");
                if(guestSocket.Scene.ControlledSlot!=guestMember.playerSlot||watcherSocket.Scene.ControlledSlot!=-1)
                    throw new Exception("Fixture identity mismatch");
                var connection=Field<RoomConnection>("roomConnection"); uint tick=connection.Scene.ServerTick;
                var input=Field<GameInput>("input");
                bool independentControls=connection.IndependentControlsEnabled;
                int processedContinuous=0,rejectedCommands=0;
                uint lastSubmittedSplit=0;
                var submittedSplits=new Dictionary<uint,uint>();
                var processedSplits=new HashSet<uint>();
                connection.InputSubmitted+=frame=> {
                    if(frame.SplitActionSeq>lastSubmittedSplit) {
                        submittedSplits.Add(frame.InputSeq,frame.SplitActionSeq); lastSubmittedSplit=frame.SplitActionSeq;
                    }
                };
                connection.InputProcessed+=result=> {
                    if(result.Result!="processed"&&result.Result!="superseded") rejectedCommands++;
                    if(!independentControls&&result.Result=="processed") processedContinuous++;
                    uint split;
                    if(submittedSplits.TryGetValue(result.InputSeq,out split)) {
                        if(result.Result=="processed"&&result.SplitActionSeq==split) processedSplits.Add(result.InputSeq);
                        else rejectedCommands++;
                    }
                };
                connection.ControlProcessed+=result=> {
                    if(result.Result=="processed") processedContinuous++;
                    else if(result.Result!="superseded") rejectedCommands++;
                };
                input.SetTouchDirection(new V2(.3f,.15f),false); input.QueueSplit(); input.FeedHeld=true;
                for(int i=0;i<60;i++)
                {
                    guestSocket.Submit(new PlayerCommand { Direction=new V2(-.2f,.1f),Split=i==0,Feed=true });
                    guestSocket.Pump(); watcherSocket.Pump(); await Task.Delay(40);
                }
                if(connection.Scene.ServerTick<=tick+20||processedContinuous<10||rejectedCommands!=0)
                    throw new Exception("Continuous control/state processing failed or a command was rejected");
                if(submittedSplits.Count!=1||processedSplits.Count!=1)
                    throw new Exception("The smoke's specific reliable split did not receive exactly one processed result");
                await Wait(()=>connection.HasRoundTripSample&&connection.RoundTripMillis>0,"actual room round trip",5000);
                await Wait(()=>Array.Exists(FindObjectsOfType<Text>(),label=>label.name=="NetworkLatency"&&label.text.Contains(" ms")),"live in-game latency label");
                Debug.Log("BALL_LIVE_ROOM_LATENCY PASSED samples="+connection.RoundTripSampleCount);
                if(Application.platform==RuntimePlatform.Android&&!app.NetworkWifiLockHeld)
                    throw new Exception("Foreground network match did not acquire Wi-Fi lock");
                Debug.Log("BALL_WIFI_LIFECYCLE foreground held="+app.NetworkWifiLockHeld+" mode="+app.NetworkWifiLockMode);
                input.Clear(); await Capture("gameplay");
                var ui=Field<ScreenUI>("ui"); await Click("设置");
                tick=connection.Scene.ServerTick; uint settingsSession=connection.Scene.SessionGeneration;
                float settingsStarted=Time.realtimeSinceStartup;
                while(Time.realtimeSinceStartup-settingsStarted<20)
                {
                    guestSocket.Pump(); watcherSocket.Pump();
                    if(Field<RoomConnection>("roomConnection")!=connection||connection.Scene.SessionGeneration!=settingsSession||
                        Field<RoomDto>("activeRoom").id!=room||connection.Failure!=null||!connection.Scene.Ready||!ui.HasSettings)
                        throw new Exception("Settings replaced, disconnected or hid the live authority session");
                    await Task.Delay(100);
                }
                if(connection.Scene.ServerTick<tick+300) throw new Exception("Authority stopped advancing during 20-second settings overlay");
                Debug.Log("BALL_NETWORK_SETTINGS_CONTINUITY PASSED seconds="+(Time.realtimeSinceStartup-settingsStarted).ToString("F2")+
                    " session="+settingsSession+" start_tick="+tick+" end_tick="+connection.Scene.ServerTick);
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
                if(Field<RoomConnection>("roomConnection")==connection) throw new Exception("Background resume reused the disposed RoomConnection");
                connection=Field<RoomConnection>("roomConnection");
                if(input.FeedHeld||input.TouchDirection.LengthSquared!=0||input.KeepLastDirection)
                    throw new Exception("Background restored stale held input");
                int resumedSplits=0;
                connection.InputSubmitted+=frame=> { if(frame.SplitActionSeq!=0||frame.FeedHeld) resumedSplits++; };
                connection.ControlSubmitted+=frame=> { if(frame.FeedHeld) resumedSplits++; };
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
                await ExitCurrentGame();
                await Wait(()=>Field<bool>("networkPartyVisible")&&Field<PartyDto>("currentParty")!=null&&!Field<bool>("networkOperation"),"leave team game to party");
                if(Field<RoomDto>("activeRoom")!=null) throw new Exception("Team exit retained its active room");
                if(Field<PartyDto>("currentParty").state!="playing") throw new Exception("Leaving before a teammate incorrectly unlocked the party");
                app.ShowHome(); await Click("联机大厅"); await WaitForLobby("team entry back to lobby");
                if(app.NetworkWifiLockHeld) throw new Exception("Lobby retained Wi-Fi lock");
                Debug.Log("BALL_WIFI_LIFECYCLE lobby held="+app.NetworkWifiLockHeld);
                var me=await host.Me(CancellationToken.None);
                if(me.room!=null&&!string.IsNullOrEmpty(me.room.id)) throw new Exception("Leave did not retire room membership");
                app.ShowHome(); await Click("开始游戏"); await Wait(()=>Field<string>("matchingId")!=null,"match submission");
                await Click("返回"); await WaitForLobby("match cancellation");
                me=await host.Me(CancellationToken.None);
                if(me.match!=null&&!string.IsNullOrEmpty(me.match.id)&&me.match.state!="cancelled") throw new Exception("Match cancellation failed");
                await guest.Heartbeat(CancellationToken.None);
                await Click("退出账号"); await Wait(()=>app.Route==AppRoute.Home&&TextExists("开始比赛")&&!host.LoggedIn,"host logout");
                app.ShowNetworkAuth(false); Set("Username","w"+suffix); Set("Password",password); await Click("登录游戏");
                await WaitForLobby("existing account login");
                await guest.Heartbeat(CancellationToken.None);
                await Click("在线玩家"); await Wait(()=>Field<bool>("networkLobbyOnline")&&!Field<bool>("networkOperation")&&FindButton("观战",guestName)!=null,"spectator online query");
                await Click("观战",guestName);
                await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")!=null&&
                    Field<RoomConnection>("roomConnection").Scene.ObservedSlot==guestMember.playerSlot,"online selected player watch");
                if(Field<RoomConnection>("roomConnection").Scene.ControlledSlot!=-1) throw new Exception("Spectator gained player input authority");
                await Capture("spectator"); await Click("›");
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
                await ExitCurrentGame(); await WaitForLobby("spectator leave");
                me=await guest.Me(CancellationToken.None);
                if(me.room==null||me.room.id!=room) throw new Exception("Spectator exit retired target membership");
                await Click("退出账号"); await Wait(()=>app.Route==AppRoute.Home&&TextExists("开始比赛")&&!Field<BusinessClient>("business").LoggedIn,"watcher logout");
                app.ShowNetworkAuth(false); Set("Username","u"+suffix); Set("Password",password); await Click("登录游戏");
                await WaitForLobby("host relogin");
                app.ShowHome(); await Click("开始游戏");
                await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomConnection>("roomConnection")!=null,"successful matching",20000);
                await Capture("matched"); await ExitCurrentGame();
                await WaitForLobby("matched game leave");
                await guest.Leave(room,CancellationToken.None);
                var hostHistory=await HistoryContaining(Field<BusinessClient>("business"),hostAccountId,room,"teams");
                var guestHistory=await HistoryContaining(Field<BusinessClient>("business"),guest.Session.account.id,room,"teams");
                var freeHistory=await HistoryContaining(Field<BusinessClient>("business"),hostAccountId,freeRoomId,"free");
                var friendProfile=await Field<BusinessClient>("business").Profile(guest.Session.account.id,CancellationToken.None);
                if(friendProfile.accountId!=guest.Session.account.id||friendProfile.username!=guest.Session.account.username||friendProfile.nickname!=guestName||
                    friendProfile.statistics==null||friendProfile.statistics.recordedMatches<1||friendProfile.statistics.departedMatches<1||
                    friendProfile.statistics.scope!="recorded_authoritative_matches_only")
                    throw new Exception("Friend profile did not expose the actual identity and authoritative statistics");
                File.WriteAllText(Path.Combine(folder,"history-host-teams.json"),JsonUtility.ToJson(hostHistory,true));
                File.WriteAllText(Path.Combine(folder,"history-friend-teams.json"),JsonUtility.ToJson(guestHistory,true));
                File.WriteAllText(Path.Combine(folder,"history-host-free.json"),JsonUtility.ToJson(freeHistory,true));
                File.WriteAllText(Path.Combine(folder,"profile-friend.json"),JsonUtility.ToJson(friendProfile,true));
                var realRecent=await Field<BusinessClient>("business").InviteCandidates("recent",0,CancellationToken.None);
                if(!Array.Exists(realRecent.players??new SocialPlayerDto[0],value=>value.accountId==guest.Session.account.id&&value.isRecent&&value.mutual))
                    throw new Exception("Actual authoritative team result did not expose the recent mutual player for invitations");
                Debug.Log("BALL_RECENT_PLAYERS_INVITE PASSED total="+realRecent.total);
                Debug.Log("BALL_NETWORK_HISTORY_PROFILE PASSED source=matchmaking rank_scope=team/player ended_at=authoritative friend="+guest.Session.account.username);
                await guest.Logout(CancellationToken.None); await watcher.Logout(CancellationToken.None);
                await Click("退出账号"); await Wait(()=>app.Route==AppRoute.Home&&TextExists("开始比赛")&&!Field<BusinessClient>("business").LoggedIn,"logout");
                if(!HomeAccountIs("未登录")) throw new Exception("Home retained authenticated username after logout");
                Debug.Log("BALL_HOME_ACCOUNT_LOGOUT PASSED");
                if(errors!=0) throw new Exception("Runtime logged errors: "+errors);
                Debug.Log("BALL_NETWORK_APPLICATION_SMOKE PASSED continuous="+processedContinuous+" split_results="+processedSplits.Count+
                    " rejected="+rejectedCommands+" input_scope="+(independentControls?"split_only":"legacy_combined")+" screenshots="+folder);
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
