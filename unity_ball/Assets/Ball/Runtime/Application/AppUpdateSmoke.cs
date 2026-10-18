#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Real UnityWebRequest / streamed-file / UI checks against an isolated local
    // HTTP fixture. Installation results are simulated; no Android permission is granted.
    public sealed class AppUpdateSmoke:MonoBehaviour
    {
        private ScreenUI ui;
        private AppUpdateController updater;
        private string folder,endpoint;
        private int checks,errors,installs;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(Array.IndexOf(Environment.GetCommandLineArgs(),"--app-update-smoke")<0)return;
            Application.runInBackground=true;new GameObject("AppUpdateSmoke").AddComponent<AppUpdateSmoke>();
        }
        private static string Argument(string name)
        {var args=Environment.GetCommandLineArgs();int at=Array.IndexOf(args,name);return at>=0&&at+1<args.Length?args[at+1]:null;}
        private static T Find<T>(string name)where T:Component
        {foreach(var item in GameObject.Find("ApplicationUI").GetComponentsInChildren<T>())if(item.name==name)return item;return null;}
        private void Check(bool value,string message){if(!value)throw new Exception(message);checks++;}
        private static async Task Wait(Func<bool> predicate,float timeout=15)
        {float deadline=Time.realtimeSinceStartup+timeout;while(!predicate()){if(Time.realtimeSinceStartup>deadline)throw new TimeoutException("update fixture wait");await Task.Delay(40);}}
        private string PrimaryText {get {return Find<Button>("AppUpdatePrimary")?.GetComponentInChildren<Text>().text;}}
        private string Status {get {return Find<Text>("AppUpdateStatus")?.text??"";}}
        private async Task Click(string name)
        {var button=Find<Button>(name);Check(button!=null&&button.interactable,"button unavailable "+name);button.onClick.Invoke();await Task.Delay(50);}
        private void Begin(string scenario)
        {
            string cache=Path.Combine(folder,"cache",scenario);Directory.CreateDirectory(cache);
            foreach(string file in Directory.GetFiles(cache))File.Delete(file);
            updater.BeginFixtureCheck(ui,endpoint+"/manifest?case="+scenario,cache,()=>++installs==1?"permission":"started");
        }
        private async Task Capture(string name,int width,int height)
        {
            var canvas=GameObject.Find("ApplicationUI").GetComponent<Canvas>();var go=new GameObject("UpdateCapture",typeof(Camera));
            var camera=go.GetComponent<Camera>();camera.enabled=false;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;
            var target=RenderTexture.GetTemporary(width,height,24);var previous=RenderTexture.active;
            var pixels=new Texture2D(width,height,TextureFormat.RGB24,false);var mode=canvas.renderMode;var oldCamera=canvas.worldCamera;float plane=canvas.planeDistance;
            try {
                camera.targetTexture=target;canvas.renderMode=RenderMode.ScreenSpaceCamera;canvas.worldCamera=camera;canvas.planeDistance=5;
                Canvas.ForceUpdateCanvases();await Task.Delay(80);Canvas.ForceUpdateCanvases();camera.Render();RenderTexture.active=target;
                pixels.ReadPixels(new Rect(0,0,width,height),0,0);pixels.Apply();File.WriteAllBytes(Path.Combine(folder,name+".png"),pixels.EncodeToPNG());
            } finally {
                canvas.renderMode=mode;canvas.worldCamera=oldCamera;canvas.planeDistance=plane;RenderTexture.active=previous;
                camera.targetTexture=null;RenderTexture.ReleaseTemporary(target);Destroy(pixels);Destroy(go);
            }
        }
        private async Task Size(int width,int height)
        {
            Screen.SetResolution(width,height,FullScreenMode.Windowed);await Task.Delay(250);string prefix=width+"x"+height+"_";
            Begin("good");await Wait(()=>PrimaryText=="立即更新");
            Check(Find<Button>("AppUpdateClose")!=null,"optional close missing");
            await Capture(prefix+"update_available",width,height);
            var viewport=Find<RectTransform>("AppUpdateNotesViewport");var scroll=viewport.GetComponent<ScrollRect>();
            Check(scroll.content.rect.height>viewport.rect.height,"long release notes are not scrollable");
            scroll.verticalNormalizedPosition=0;await Capture(prefix+"update_notes_bottom",width,height);
            await Click("AppUpdatePrimary");await Wait(()=>Find<RectTransform>("AppUpdateProgressFill")?.rect.width>25);
            await Capture(prefix+"update_downloading",width,height);
            await Wait(()=>PrimaryText=="立即安装");
            Check(File.Exists(Path.Combine(folder,"cache/good/ball-update-29.apk")),"verified APK was not atomically committed");
            Check(!File.Exists(Path.Combine(folder,"cache/good/ball-update-29.apk.part")),"partial file retained after success");
            await Capture(prefix+"update_ready",width,height);
            if(installs==0){await Click("AppUpdatePrimary");await Wait(()=>PrimaryText=="继续安装");await Click("AppUpdatePrimary");await Wait(()=>PrimaryText=="立即安装");}
            updater.StopFixture();
        }
        private async void Start()
        {
            Application.logMessageReceived+=Log;
            try {
                folder=Path.GetFullPath(Argument("--app-update-output"));endpoint=Argument("--app-update-endpoint");Directory.CreateDirectory(folder);
                BallApplication app=null;await Wait(()=> (app=FindObjectOfType<BallApplication>())!=null&&app.Route==AppRoute.Home);
                ui=(ScreenUI)typeof(BallApplication).GetField("ui",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(app);
                updater=app.GetComponent<AppUpdateController>();
                var prompt=(Func<bool>)typeof(AppUpdateController).GetField("canPrompt",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(updater);
                foreach(string field in new[]{"networkOperation","restoringSavedSession","pendingHomeNetworkMode"})
                {
                    var state=typeof(BallApplication).GetField(field,BindingFlags.NonPublic|BindingFlags.Instance);object saved=state.GetValue(app);
                    try{state.SetValue(app,field=="pendingHomeNetworkMode"?(object)"free":true);Check(!prompt(),"update can interrupt "+field);}
                    finally{state.SetValue(app,saved);}
                }
                if(Array.IndexOf(Environment.GetCommandLineArgs(),"--app-update-public")>=0)
                {
                    updater.BeginFixtureCheck(ui,AppUpdateManifest.PublicUrl,Path.Combine(folder,"public-cache"),()=>"unsupported",27);
                    await Wait(()=>PrimaryText=="立即更新");await Click("AppUpdatePrimary");await Wait(()=>PrimaryText=="立即安装"||Status.Contains("失败"),660);
                    Check(PrimaryText=="立即安装","public GitCode download failed");
                    await Capture("public_update_download_verified",1600,900);updater.StopFixture();
                    File.WriteAllText(Path.Combine(folder,"result.json"),"{\"status\":\"PASS\",\"publicGitcodeReadAndDownload\":true,\"nativeInstallerInvoked\":false}");
                    Debug.Log("BALL_APP_UPDATE_PUBLIC PASSED");Application.Quit(0);return;
                }
                await Size(1600,900);await Size(2400,1080);
                Begin("mandatory");await Wait(()=>PrimaryText=="立即更新");
                Check(Find<Button>("AppUpdateClose")==null,"mandatory update has a close button");
                ui.CloseTopModal();Check(Find<Transform>("AppUpdateOverlay")!=null,"Back dismissed mandatory update");
                ui.Home(()=>{});Check(Find<Transform>("AppUpdateOverlay")!=null,"page change dismissed mandatory update");
                await Capture("mandatory_update",2400,1080);updater.StopFixture();
                foreach(string scenario in new[]{"current","disabled"}){
                    Begin(scenario);await Wait(()=>PrimaryText=="完成");Check(Status=="","current/disabled update is not usable");updater.StopFixture();
                }
                Begin("flaky");await Wait(()=>Status.Contains("无法检查"));await Click("AppUpdatePrimary");await Wait(()=>PrimaryText=="立即更新");updater.StopFixture();
                Begin("cancel");await Wait(()=>PrimaryText=="立即更新");await Click("AppUpdatePrimary");await Task.Delay(180);await Click("AppUpdateSecondary");
                await Wait(()=>PrimaryText=="立即更新");Check(Directory.GetFiles(Path.Combine(folder,"cache/cancel")).Length==0,"cancel retained an installable/partial file");updater.StopFixture();
                foreach(string scenario in new[]{"corrupt","truncated","redirect"}){
                    Begin(scenario);await Wait(()=>PrimaryText=="立即更新");await Click("AppUpdatePrimary");await Wait(()=>Status.Contains("校验未通过"));
                    Check(Directory.GetFiles(Path.Combine(folder,"cache",scenario)).Length==0,"failed file retained "+scenario);updater.StopFixture();
                }
                Begin("html");await Wait(()=>Status.Contains("无法检查"));Check(PrimaryText=="重新检查","HTML response became installable");updater.StopFixture();
                Begin("invalid");await Wait(()=>Status.Contains("无法检查"));Check(PrimaryText=="重新检查","invalid manifest became installable");
                await Capture("update_error_retry",2400,1080);updater.StopFixture();
                Check(installs==2,"invalid/canceled downloads reached the simulated installer");
                Check(errors==0,"runtime errors "+errors);
                File.WriteAllText(Path.Combine(folder,"result.json"),"{\"status\":\"PASS\",\"checks\":"+checks+",\"runtimeErrors\":"+errors+",\"realMicrophoneOrInstaller\":false}");
                Debug.Log("BALL_APP_UPDATE_SMOKE PASSED checks="+checks);Application.Quit(0);
            }catch(Exception error){Debug.LogError("BALL_APP_UPDATE_SMOKE FAILED "+error);Application.Quit(1);}
            finally{Application.logMessageReceived-=Log;}
        }
        private void Log(string message,string stack,LogType type){if(type==LogType.Error||type==LogType.Exception)errors++;}
    }
}
#endif
