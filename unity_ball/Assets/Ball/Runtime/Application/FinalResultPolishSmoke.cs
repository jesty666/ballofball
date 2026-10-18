#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Isolated loopback HTTP responses exercise the actual Unity BusinessClient,
    // final-result application callbacks, buttons, and modal lifecycle.
    public sealed class FinalResultPolishSmoke:MonoBehaviour
    {
        [Serializable] private sealed class Report {public bool passed;public string failure;public string[] checks,screenshots;public int runtimeErrors;}
        private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        private readonly List<string> checks=new List<string>(),shots=new List<string>(),errors=new List<string>();
        private BallApplication app;private ScreenUI ui;private HttpListener listener;private Task serve;
        private string folder,finalJson,followedJson,sessionJson;private volatile bool followed;private volatile int leaveStatus=404;private int follows,leaves;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {if(Array.IndexOf(Environment.GetCommandLineArgs(),"-ballFinalResultPolishSmoke")>=0){Application.runInBackground=true;new GameObject("FinalResultPolishSmoke").AddComponent<FinalResultPolishSmoke>();}}
        private static void Check(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
        private T Read<T>(string name)=>(T)typeof(BallApplication).GetField(name,Private).GetValue(app);
        private void Write(string name,object value)=>typeof(BallApplication).GetField(name,Private).SetValue(app,value);
        private void Call(string name,params object[] args)=>typeof(BallApplication).GetMethod(name,Private).Invoke(app,args);
        private T Find<T>(string name) where T:Component
        {
            var root=(GameObject)typeof(ScreenUI).GetField("root",Private).GetValue(ui);
            foreach(var c in root.GetComponentsInChildren<T>())if(c.name==name)return c;
            return null;
        }
        private async Task Until(Func<bool> condition,string reason)
        {float deadline=Time.realtimeSinceStartup+8;while(!condition()&&Time.realtimeSinceStartup<deadline)await Task.Delay(20);Check(condition(),reason);}
        private async Task Capture(string name)
        {Canvas.ForceUpdateCanvases();await Task.Delay(120);string path=Path.Combine(folder,name+".png");ScreenCapture.CaptureScreenshot(path);await Task.Delay(200);Check(File.Exists(path),"missing_screenshot");shots.Add(path);}
        private void Log(string message,string stack,LogType kind)
        {if(kind==LogType.Error||kind==LogType.Exception||kind==LogType.Assert)errors.Add(message);}
        private FinalResultDto Data()
        {
            var rows=new FinalLeaderboardRowDto[40];var teams=new FinalLeaderboardTeamDto[8];
            for(int i=0;i<40;i++)rows[i]=new FinalLeaderboardRowDto {accountId=i==0?"polish-self":i==1?"polish-friend":null,
                nickname=i==0?"我的本轮名字":i==1?"队友本轮名字":"球友"+i,playerSlot=i,teamId=i/5+1,rank=i/5+1,
                isAi=i>=2,finalMass=8000-i*90,hasBodyIngestions=true,bodyIngestions=30-i/2,
                hasPlayerEliminations=true,playerEliminations=2,hasAliveSeconds=true,aliveSeconds=720,aliveTicks=18000};
            for(int i=0;i<8;i++)teams[i]=new FinalLeaderboardTeamDto {teamId=i+1,rank=i+1,finalMass=39000-i*2250};
            return new FinalResultDto {state="ready",rank=new RankDto {label="白银",tier="白银",tierIndex=1,points=5,rulesVersion=2},
                rankChange=new RankChangeDto {known=true,promoted=true,starsAwarded=1,before=new RankDto {label="青铜4星",points=4},after=new RankDto {label="白银",points=5}},
                board=new FinalLeaderboardDto {roomId="EXPIRED",requestId="polish-final",roomGeneration=1,mode="teams",phase="finished",rows=rows,teams=teams}};
        }
        private async Task Serve()
        {
            while(listener.IsListening)
            {
                HttpListenerContext c;
                try{c=await listener.GetContextAsync();}catch(Exception){return;}
                string path=c.Request.Url.AbsolutePath,json="{}";int status=200;
                if(path=="/v1/auth/login")json=sessionJson;
                else if(path.EndsWith("/final",StringComparison.Ordinal))json=followed?followedJson:finalJson;
                else if(path=="/v1/players/polish-friend/follow") {followed=true;Interlocked.Increment(ref follows);json="{\"isFollowing\":true}";}
                else if(path.EndsWith("/leave",StringComparison.Ordinal)) {Interlocked.Increment(ref leaves);status=leaveStatus;json=status==404?"{\"code\":\"room_not_found\"}":"{\"code\":\"room_backend_unavailable\"}";}
                else if(path=="/v1/rooms")json="{\"rooms\":[]}";
                byte[] bytes=Encoding.UTF8.GetBytes(json);c.Response.StatusCode=status;c.Response.ContentType="application/json";c.Response.ContentLength64=bytes.Length;
                try{await c.Response.OutputStream.WriteAsync(bytes,0,bytes.Length);}finally{c.Response.Close();}
            }
        }
        private void Prepare()
        {
            Write("networkTeamFlow",false);Write("networkOperation",false);
            Write("activeRoom",new RoomDto {id="EXPIRED",generation=1,requestId="polish-final",mode="teams",state="finished"});
            Call("ShowNetworkFinalResult","duration");
        }
        private async void Start()
        {
            string[] args=Environment.GetCommandLineArgs();int index=Array.IndexOf(args,"-ballFinalResultPolishOutput");
            folder=index>=0?args[index+1]:Path.Combine(Application.persistentDataPath,"final-result-polish");Directory.CreateDirectory(folder);
            var report=new Report();BusinessClient client=null,previous=null;bool enabled=false;
            CancellationTokenSource previousLifetime=null,testLifetime=null;
            Application.logMessageReceived+=Log;
            try
            {
                await Task.Delay(500);app=FindFirstObjectByType<BallApplication>();Check(app!=null,"app_missing");enabled=app.enabled;app.enabled=false;
                Call("NewNetworkPage");Call("ReleaseMatch");ui=Read<ScreenUI>("ui");previous=Read<BusinessClient>("business");
                previousLifetime=Read<CancellationTokenSource>("networkLifetime");testLifetime=new CancellationTokenSource();Write("networkLifetime",testLifetime);
                var data=Data();finalJson=JsonUtility.ToJson(data);data.board.rows[1].isFollowing=true;followedJson=JsonUtility.ToJson(data);
                sessionJson=JsonUtility.ToJson(new SessionDto {account=new AccountDto {id="polish-self",username="polish",nickname="测试玩家"},accessToken="loopback-only-access",refreshToken="loopback-only-refresh"});
                var portFinder=new TcpListener(IPAddress.Loopback,0);portFinder.Start();int port=((IPEndPoint)portFinder.LocalEndpoint).Port;portFinder.Stop();
                listener=new HttpListener();listener.Prefixes.Add("http://127.0.0.1:"+port+"/");listener.Start();serve=Serve();
                client=new BusinessClient(app,"http://127.0.0.1:"+port);await client.Login("fixture","unused",CancellationToken.None);Write("business",client);
                PlayerPrefs.DeleteKey("Ball.LastRankNotice.polish-self");
                Screen.SetResolution(1600,900,FullScreenMode.Windowed);await Task.Delay(200);Prepare();
                await Until(()=>Find<Transform>("FinalRankDialog")!=null,"promotion_dialog_missing");
                Check(Find<Text>("FinalRankAfter").text=="白银"&&Find<Text>("FinalRankStars").text=="本局 +1 星","rank_or_award_wrong");await Capture("rank-promotion");
                Find<Button>("FinalRankContinue").onClick.Invoke();await Task.Delay(60);
                for(int team=1;team<=8;team++)
                {
                    var button=Find<Button>("FinalTeamChoice"+team);Check(button!=null,"team_missing");
                    string expected=TeamPresentation.MatchName("EXPIRED",1,team);
                    Check(Array.Exists(button.GetComponentsInChildren<Text>(),t=>t.text==expected),"wrong_per_match_team_name");
                    Check(!Array.Exists(button.GetComponentsInChildren<Text>(),t=>t.text=="第"+team+"队"),"generic_team_number_retained");
                }
                Check(Find<Button>("FinalFollow0")==null&&Find<Button>("FinalFollow2")==null&&Find<Button>("FinalFollow1")!=null,"self_or_ai_follow_button");
                Find<Button>("FinalFollow1").onClick.Invoke();await Until(()=>Find<Button>("FinalFollow1")!=null&&!Find<Button>("FinalFollow1").interactable&&Find<Button>("FinalFollow1").GetComponentInChildren<Text>().text=="已关注","follow_not_committed");
                Check(follows==1,"duplicate_follow");await Capture("team-result-1600");
                checks.Add("real_follow_HTTP_and_button human_only self_and_ai_excluded exact_match_team_names_all_eight");
                Prepare();await Until(()=>Find<Transform>("FinalResultRow1")!=null,"result_reload_missing");await Task.Delay(200);
                Check(Find<Transform>("FinalRankDialog")==null,"same_match_rank_popup_replayed");checks.Add("promotion_award_modal_and_persisted_once_per_match");
                Screen.SetResolution(2400,1080,FullScreenMode.Windowed);await Task.Delay(250);ui.UpdateSafeArea();await Capture("team-result-2400");
                Find<Button>("FinalResultExit").onClick.Invoke();await Until(()=>Read<RoomDto>("activeRoom")==null&&Read<bool>("networkLobbyVisible"),"expired_room_exit_did_not_return_to_lobby");
                await Until(()=>!Read<bool>("networkOperation"),"lobby_refresh_stuck");
                Check(!Find<Text>("NetworkStatus").text.Contains("退出房间失败"),"expired_room_error_exposed");
                Prepare();await Until(()=>Find<Button>("FinalResultClose")!=null,"close_button_missing");await Task.Delay(100);Find<Button>("FinalResultClose").onClick.Invoke();
                await Until(()=>Read<RoomDto>("activeRoom")==null&&Read<bool>("networkLobbyVisible"),"expired_room_X_did_not_return_to_lobby");
                leaveStatus=503;Prepare();await Until(()=>Find<Button>("FinalResultExit")!=null,"failure_fixture_missing");await Task.Delay(100);Find<Button>("FinalResultExit").onClick.Invoke();
                await Until(()=>Find<Text>("NetworkTitle")!=null&&Find<Text>("NetworkTitle").text=="操作结果待确认","real_503_departure_error_was_hidden");
                Check(Read<RoomDto>("activeRoom")!=null&&leaves==3&&client.NeedsMutationReconciliation,"departure_did_not_keep_real_failure_state");
                checks.Add("actual_application_bottom_exit_and_top_X_absorb_real_HTTP404_room_not_found_503_retains_reconciliation");
                Check(errors.Count==0,"runtime_errors");report.passed=true;
            }
            catch(Exception error){report.failure=error.ToString();}
            finally
            {
                listener?.Stop();listener?.Close();client?.Dispose();PlayerPrefs.DeleteKey("Ball.LastRankNotice.polish-self");
                testLifetime?.Cancel();testLifetime?.Dispose();
                if(app!=null){Write("business",previous);Write("networkLifetime",previousLifetime);app.enabled=enabled;}
                report.checks=checks.ToArray();report.screenshots=shots.ToArray();report.runtimeErrors=errors.Count;
                Application.logMessageReceived-=Log;File.WriteAllText(Path.Combine(folder,"report.json"),JsonUtility.ToJson(report,true));
                Debug.Log("BALL_FINAL_POLISH_SMOKE "+(report.passed?"PASS":"FAIL "+report.failure));Application.Quit(report.passed?0:1);
            }
        }
    }
}
#endif
