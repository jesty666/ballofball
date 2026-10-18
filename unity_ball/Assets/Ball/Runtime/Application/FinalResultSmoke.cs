#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Ball.Network;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Explicit development fixture only. The external runner owns the isolated
    // server/checkpoint timeline; this client never edits or submits game results.
    public sealed class FinalResultSmoke : MonoBehaviour
    {
        [Serializable] private sealed class RoomIdentity
        { public string roomId,requestId; public uint generation; }
        [Serializable] private sealed class Passed
        {
            public bool passed=true,selfHighlighted;
            public string roomId,requestId,rankLabel;
            public uint generation;
            public int seatCount,visitedSeatCount,pages,selfSlot;public long rankPoints;
            public float elapsedSeconds;
        }
        [Serializable] private sealed class Failed { public bool passed=false; public string error; }
        private BallApplication app;
        private string folder;
        private bool completed;
        private float started;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(!Debug.isDebugBuild||Array.IndexOf(Environment.GetCommandLineArgs(),"-ballFinalResultSmoke")<0) return;
            Application.runInBackground=true;
            new GameObject("FinalResultSmoke").AddComponent<FinalResultSmoke>();
        }
        private static T Private<T>(object target,string name)
        {
            if(target==null) throw new Exception("Missing fixture target for "+name);
            var field=target.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic);
            if(field==null) throw new Exception("Missing fixture field "+name);
            return (T)field.GetValue(target);
        }
        private T Field<T>(string name) { return Private<T>(app,name); }
        private static string Argument(string name)
        {
            var args=Environment.GetCommandLineArgs();
            for(int index=0;index<args.Length;index++) {
                if(args[index]==name&&index+1<args.Length) return args[index+1];
                if(args[index].StartsWith(name+"=",StringComparison.Ordinal)) return args[index].Substring(name.Length+1);
            }
            return null;
        }
        private static T Find<T>(string name) where T:Component
        {
            foreach(var item in FindObjectsOfType<T>()) if(item.name==name&&item.gameObject.activeInHierarchy) return item;
            return null;
        }
        private static Button ButtonNamed(string name)
        {
            foreach(var button in FindObjectsOfType<Button>())
                if(button.isActiveAndEnabled&&button.IsInteractable()&&(button.name==name||
                    Array.Exists(button.GetComponentsInChildren<Text>(),text=>text.text==name))) return button;
            return null;
        }
        private async Task Wait(Func<bool> condition,string label)
        {
            while(!condition()) {
                if(completed||Time.realtimeSinceStartup-started>=60) throw new Exception("Timeout: "+label);
                await Task.Delay(20);
            }
        }
        private async Task Click(string name)
        {
            Button button=null;
            await Wait(()=>!Field<bool>("networkOperation")&&(button=ButtonNamed(name))!=null,"button "+name);
            button.onClick.Invoke(); await Task.Delay(40);
        }
        private static void Set(string name,string value)
        {
            var field=Find<InputField>(name);
            if(field==null) throw new Exception("Missing field "+name);
            field.text=value;
        }
        private void Save(string name,object value)
        {
            string path=Path.Combine(folder,name),temporary=path+".tmp";
            File.WriteAllText(temporary,JsonUtility.ToJson(value,true));
            if(File.Exists(path)) File.Delete(path);
            File.Move(temporary,path);
        }
        private void Fail(Exception error)
        {
            if(completed) return;completed=true;
            try {if(!string.IsNullOrEmpty(folder)) Save("failed.json",new Failed {error=error.GetType().Name+": "+error.Message});}
            catch(Exception) { /* An unwritable artifact folder still exits with failure. */ }
            Debug.LogError("BALL_FINAL_RESULT_SMOKE FAILED "+error);Application.Quit(1);
        }
        private async Task Watchdog()
        {
            await Task.Delay(60000);
            if(!completed) Fail(new Exception("60-second natural final-result fixture deadline exceeded"));
        }
        private async void Start()
        {
            started=Time.realtimeSinceStartup;
            try {
                folder=Path.GetFullPath(Argument("--final-smoke-folder")??Path.Combine(Application.dataPath,"../FinalResultSmoke"));
                Directory.CreateDirectory(folder);_ = Watchdog();
                await Task.Delay(1800);app=FindObjectOfType<BallApplication>();
                if(app==null||Field<bool>("networkPersistenceEnabled")) throw new Exception("Fixture must disable real session persistence");
                app.ShowNetworkAuth(true);
                await Wait(()=>Find<InputField>("Username")!=null,"registration UI");
                string username="final"+DateTime.UtcNow.Ticks,password=Guid.NewGuid().ToString("N");
                Set("Username",username);Set("Password",password);await Click("注册并登录");
                await Wait(()=>Field<bool>("networkLobbyVisible")&&!Field<bool>("networkOperation")&&
                    Field<BusinessClient>("business")!=null&&Field<BusinessClient>("business").LoggedIn,"registered lobby");
                var client=Field<BusinessClient>("business");string selfId=client.Session.account.id;
                app.ShowHome();await Click("开始游戏");
                await Wait(()=>app.Route==AppRoute.Gameplay&&Field<RoomDto>("activeRoom")!=null&&
                    Field<RoomConnection>("roomConnection")!=null&&Field<RoomConnection>("roomConnection").Scene.Ready,"real free-match gameplay");
                var room=Field<RoomDto>("activeRoom");
                if(room.mode!="free"||room.capacity!=60||!room.matched) throw new Exception("Fixture did not join real 60-seat free matchmaking");
                Save("ready.json",new RoomIdentity {roomId=room.id,generation=room.generation,requestId=room.requestId});
                Debug.Log("BALL_FINAL_RESULT_SMOKE READY room="+room.id+" generation="+room.generation);
                // The parent runner restarts only its private authority after
                // advancing that fixture's durable tick near natural duration.
                await Wait(()=>app.Route==AppRoute.Result&&Find<RectTransform>("FinalResultContent")!=null,"natural result route");
                var ui=Field<ScreenUI>("ui");FinalResultDto result=null;
                await Wait(()=>{
                    result=Private<FinalResultDto>(ui,"finalResultData");
                    return result!=null&&result.state=="ready"&&result.board!=null&&result.board.rows!=null&&
                        Find<Text>("FinalCurrentRank")!=null;
                },"authoritative final UI data");
                var board=result.board;
                if(board.roomId!=room.id||board.roomGeneration!=room.generation||board.requestId!=room.requestId||
                    board.mode!="free"||board.phase!="finished"||board.rows.Length!=60)
                    throw new Exception("Final board identity, phase or 60-seat population is invalid");
                if(result.rank==null||result.rank.points<=0||string.IsNullOrEmpty(result.rank.label))
                    throw new Exception("Natural ranked match did not award persisted rank points");
                var slots=new HashSet<int>();FinalLeaderboardRowDto self=null;
                foreach(var row in board.rows) {
                    if(row==null||row.playerSlot<0||row.playerSlot>=60||!slots.Add(row.playerSlot)) throw new Exception("Final board has duplicate/missing slots");
                    if(row.accountId==selfId) {if(self!=null) throw new Exception("Final board duplicated self");self=row;}
                }
                if(self==null) throw new Exception("Final board omitted authenticated self");
                var visited=new HashSet<int>();bool highlighted=false;
                for(int page=0;page<6;page++) {
                    await Task.Delay(60);
                    foreach(var row in FindObjectsOfType<RectTransform>())
                        if(row.gameObject.activeInHierarchy&&row.name.StartsWith("FinalResultRow",StringComparison.Ordinal)) {
                            int slot;if(int.TryParse(row.name.Substring("FinalResultRow".Length),out slot)) visited.Add(slot);
                        }
                    var marker=Find<Text>("FinalSelfMarker");
                    if(marker!=null) {
                        var parent=marker.transform.parent;
                        var image=parent.GetComponent<Image>();
                        if(parent.name!="FinalResultRow"+self.playerSlot||image==null||
                            Mathf.Abs(image.color.r-.72f)>.01f||Mathf.Abs(image.color.g-.91f)>.01f)
                            throw new Exception("Final self row is not correctly highlighted");
                        highlighted=true;await Capture("final-self.png");
                    }
                    if(page==0) await Capture("final-page-1.png");
                    if(page<5) await Click("FinalResultNext");
                }
                var pagination=Find<Text>("FinalResultPage");var next=Find<Button>("FinalResultNext");
                if(visited.Count!=60||!highlighted||pagination==null||pagination.text!="6 / 6"||next==null||next.interactable)
                    throw new Exception("Final UI did not expose six complete pages and the highlighted self");
                await Capture("final-page-6.png");
                await Click("FinalResultExit");
                await Wait(()=>app.Route==AppRoute.Home&&Field<bool>("networkLobbyVisible")&&!Field<bool>("networkOperation"),"normal final leave to lobby");
                await Click("退出账号");
                await Wait(()=>app.Route==AppRoute.Home&&!Field<BusinessClient>("business").LoggedIn,"normal final logout");
                Save("passed.json",new Passed {roomId=room.id,generation=room.generation,requestId=room.requestId,
                    seatCount=board.rows.Length,visitedSeatCount=visited.Count,pages=6,selfSlot=self.playerSlot,selfHighlighted=highlighted,
                    rankPoints=result.rank.points,rankLabel=result.rank.label,elapsedSeconds=Time.realtimeSinceStartup-started});
                completed=true;Debug.Log("BALL_FINAL_RESULT_SMOKE PASSED seats=60 pages=6 self_highlight=true rank_points="+result.rank.points);Application.Quit(0);
            } catch(Exception error) {Fail(error);}
        }
        private async Task Capture(string name)
        {
            await Task.Delay(40);
            var canvas=GameObject.Find("ApplicationUI").GetComponent<Canvas>();
            var cameraObject=new GameObject("FinalCaptureCamera",typeof(Camera));var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;
            var renderer=Field<WorldRenderer>("worldRenderer");var original=renderer==null?null:renderer.Camera;
            if(original!=null) {camera.CopyFrom(original);camera.transform.SetPositionAndRotation(original.transform.position,original.transform.rotation);camera.enabled=false;}
            else {camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;}
            var target=RenderTexture.GetTemporary(Screen.width,Screen.height,24);var previous=RenderTexture.active;
            var pixels=new Texture2D(Screen.width,Screen.height,TextureFormat.RGB24,false);
            var mode=canvas.renderMode;var oldCamera=canvas.worldCamera;float oldPlane=canvas.planeDistance;
            try {
                canvas.renderMode=RenderMode.ScreenSpaceCamera;canvas.worldCamera=camera;canvas.planeDistance=5;camera.targetTexture=target;
                Canvas.ForceUpdateCanvases();camera.Render();RenderTexture.active=target;
                pixels.ReadPixels(new Rect(0,0,target.width,target.height),0,0);pixels.Apply();File.WriteAllBytes(Path.Combine(folder,name),pixels.EncodeToPNG());
            } finally {
                canvas.renderMode=mode;canvas.worldCamera=oldCamera;canvas.planeDistance=oldPlane;RenderTexture.active=previous;
                camera.targetTexture=null;RenderTexture.ReleaseTemporary(target);Destroy(pixels);Destroy(cameraObject);
            }
        }
    }
}
#endif
