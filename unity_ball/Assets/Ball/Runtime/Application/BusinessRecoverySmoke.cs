#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Opt-in fixture with fresh accounts and no saved-session/PlayerPrefs writes.
    // Its local HTTP proxy forwards each mutation, then loses the success reply.
    public sealed class BusinessRecoverySmoke : MonoBehaviour
    {
        [Serializable] private sealed class Configuration { public string endpoint, reportPath; }
        [Serializable] private sealed class Result { public bool passed; public string failure; public string[] checks; }
        private BallApplication app;
        private Configuration config;
        private readonly List<BusinessClient> clients=new List<BusinessClient>();
        private readonly List<string> checks=new List<string>();
        private string lastUsername,lastPassword;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var args=Environment.GetCommandLineArgs(); int index=Array.IndexOf(args,"-ballBusinessRecoverySmoke");
            if(index<0||index+1>=args.Length) return;
            var fixture=new GameObject("BusinessRecoverySmoke").AddComponent<BusinessRecoverySmoke>();
            fixture.config=JsonUtility.FromJson<Configuration>(File.ReadAllText(args[index+1]));
            Application.runInBackground=true;
        }
        private T Field<T>(string name) => (T)typeof(BallApplication).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(app);
        private void SetField(string name,object value) => typeof(BallApplication).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).SetValue(app,value);
        private object Invoke(string name,params object[] arguments) => typeof(BallApplication).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(app,arguments);
        private async Task Wait(Func<bool> condition,string message)
        {
            float deadline=Time.realtimeSinceStartup+15;
            while(!condition()) { if(Time.realtimeSinceStartup>deadline) throw new Exception("Timeout: "+message); await Task.Delay(20); }
        }
        private Button Button(string label) => Array.Find(FindObjectsOfType<Button>(),button=>button.IsInteractable()&&
            Array.Exists(button.GetComponentsInChildren<Text>(),text=>text.text==label));
        private async Task<BusinessClient> Client(string scenario)
        {
            var client=new BusinessClient(this,config.endpoint+"/case/"+scenario);
            clients.Add(client);
            string suffix=Guid.NewGuid().ToString("N").Substring(0,20);
            lastUsername="r"+suffix; lastPassword=Guid.NewGuid().ToString("N");
            await client.Register(lastUsername,"恢复验证",lastPassword,CancellationToken.None);
            app.ShowHome(); Field<BusinessClient>("business")?.Dispose();
            SetField("business",client); SetField("businessEndpoint",client.Endpoint);
            return client;
        }
        private async Task ShowRoom(BusinessClient client)
        {
            var room=await client.Create("free","状态确认验证",true,CancellationToken.None);
            SetField("activeRoom",room); Invoke("ShowNetworkRoom");
            await Wait(()=>Field<bool>("networkRoomVisible")&&!Field<bool>("networkOperation"),"room page");
        }
        private async void Start()
        {
            var result=new Result();
            try
            {
                await Task.Delay(1600); app=FindObjectOfType<BallApplication>();
                if(app==null||Field<bool>("networkPersistenceEnabled")) throw new Exception("Isolated application fixture required");
                SetField("networkLifetime",new CancellationTokenSource());
                var client=await Client("create"); Invoke("ShowNetworkCreate");
                Invoke("CreateNetworkRoom","free","丢失响应验证",true);
                await Wait(()=>Button("重新确认")!=null,"failed /me retry UI");
                if(!client.NeedsMutationReconciliation) throw new Exception("Unknown create result was unlocked");
                try { await client.Create("free","禁止重复建房",true,CancellationToken.None); throw new Exception("Blind create sent"); }
                catch(BusinessException error) when(error.Message=="operation_needs_reconciliation") { }
                await client.Heartbeat(CancellationToken.None);
                Button("重新确认").onClick.Invoke();
                await Wait(()=>Field<bool>("networkRoomVisible")&&!Field<bool>("networkOperation"),"same created room restored");
                var me=await client.Me(CancellationToken.None);
                if(client.NeedsMutationReconciliation||me.room==null||me.room.id!=Field<RoomDto>("activeRoom").id)
                    throw new Exception("Created room identity was not restored");
                checks.Add("create_reply_lost_read_failed_blocked_replay_retry_same_room");
                await client.Leave(me.room.id,CancellationToken.None);
                await client.Logout(CancellationToken.None);

                client=await Client("room-read"); Invoke("ShowNetworkCreate");
                Invoke("CreateNetworkRoom","free","房间读取失败验证",true);
                await Wait(()=>Button("重新确认")!=null,"room refresh retry after successful /me");
                if(client.NeedsMutationReconciliation) throw new Exception("Successful /me did not confirm the mutation");
                Button("重新确认").onClick.Invoke();
                await Wait(()=>Field<bool>("networkRoomVisible")&&!Field<bool>("networkOperation"),"room refresh recovered without replay");
                checks.Add("me_success_room_get_failed_read_only_retry_same_room");
                await client.Leave(Field<RoomDto>("activeRoom").id,CancellationToken.None);
                await client.Logout(CancellationToken.None);

                client=await Client("ready"); await ShowRoom(client);
                Invoke("SetNetworkReady",true,0);
                await Wait(()=>Field<bool>("networkRoomVisible")&&!Field<bool>("networkOperation")&&
                    Array.Exists(Field<RoomDto>("activeRoom").members,member=>member.accountId==client.Session.account.id&&member.ready),"ready result restored");
                if(client.NeedsMutationReconciliation) throw new Exception("Ready result still unknown");
                checks.Add("ready_reply_lost_restored_ready_same_room");
                await client.Leave(Field<RoomDto>("activeRoom").id,CancellationToken.None);
                await client.Logout(CancellationToken.None);

                client=await Client("leave"); await ShowRoom(client);
                Invoke("LeaveNetworkRoom");
                await Wait(()=>Field<bool>("networkLobbyVisible")&&!Field<bool>("networkOperation"),"leave result restored");
                me=await client.Me(CancellationToken.None);
                if((me.room!=null&&!string.IsNullOrEmpty(me.room.id))||client.NeedsMutationReconciliation) throw new Exception("Leave result not reconciled");
                checks.Add("leave_204_reply_lost_restored_empty_membership");
                await client.Logout(CancellationToken.None);

                client=await Client("cancel"); Invoke("StartNetworkMatch","teams");
                await Wait(()=>!string.IsNullOrEmpty(Field<string>("matchingId")),"queued match");
                Invoke("CancelNetworkMatch");
                await Wait(()=>Field<bool>("networkLobbyVisible")&&!Field<bool>("networkOperation")&&!client.NeedsMutationReconciliation,"cancel result restored");
                me=await client.Me(CancellationToken.None);
                if(me.match!=null&&(me.match.state=="queued"||me.match.state=="assigning"||me.match.state=="assigned"))
                    throw new Exception("Cancellation retained an active attempt");
                checks.Add("cancel_reply_lost_polling_did_not_bypass_reconciliation");
                await client.Logout(CancellationToken.None);

                client=await Client("pending-intent");
                var existing=await client.Match("teams",CancellationToken.None);
                SetField("pendingHomeNetworkMode","teams"); Invoke("RestoreNetworkSession");
                await Wait(()=>Field<string>("matchingId")==existing.id,"restore existing match from home intent");
                if(Field<string>("pendingHomeNetworkMode")!=null) throw new Exception("Home start intent leaked into an existing match");
                await client.CancelMatch(existing.id,CancellationToken.None);
                Invoke("RestoreNetworkSession");
                await Wait(()=>Field<bool>("networkLobbyVisible")&&!Field<bool>("networkOperation"),"terminal attempt did not automatically rematch");
                checks.Add("existing_match_consumed_home_intent_terminal_recovery_did_not_rematch");
                await client.Logout(CancellationToken.None);

                client=await Client("auth-expired"); await ShowRoom(client);
                Invoke("SetNetworkReady",true,0);
                await Wait(()=>!client.LoggedIn&&Array.Exists(FindObjectsOfType<InputField>(),field=>field.name=="Username"),"revoked session returns to login");
                if(Field<bool>("networkRoomVisible")) throw new Exception("Revoked session retained unusable room page");
                checks.Add("real_session_revocation_ready_refresh_401_returns_to_login");
                var cleanupClient=new BusinessClient(this,config.endpoint+"/case/auth-cleanup"); clients.Add(cleanupClient);
                await cleanupClient.Login(lastUsername,lastPassword,CancellationToken.None);
                me=await cleanupClient.Me(CancellationToken.None);
                if(me.room!=null&&!string.IsNullOrEmpty(me.room.id)) await cleanupClient.Leave(me.room.id,CancellationToken.None);
                await cleanupClient.Logout(CancellationToken.None);
                result.passed=true;
            }
            catch(Exception error) { result.failure=error.ToString(); }
            finally
            {
                if(app!=null) app.ShowHome();
                foreach(var client in clients)
                {
                    if(!client.LoggedIn) { client.Dispose(); continue; }
                    try
                    {
                        var me=await client.Me(CancellationToken.None);
                        if(me.match!=null&&(me.match.state=="queued"||me.match.state=="assigning"))
                            await client.CancelMatch(me.match.id,CancellationToken.None);
                        if(me.room!=null&&!string.IsNullOrEmpty(me.room.id)) await client.Leave(me.room.id,CancellationToken.None);
                        await client.Logout(CancellationToken.None);
                    }
                    catch(Exception cleanup) { result.passed=false; result.failure+=" Cleanup: "+cleanup.Message; }
                    client.Dispose();
                }
                result.checks=checks.ToArray();
                File.WriteAllText(config.reportPath,JsonUtility.ToJson(result,true));
                Debug.Log("BALL_BUSINESS_RECOVERY_SMOKE "+(result.passed?"PASSED":"FAILED")+" checks="+checks.Count);
                Application.Quit(result.passed?0:1);
            }
        }
    }
}
#endif
