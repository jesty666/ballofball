using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Ball.Runtime
{
    public sealed class AppUpdateView
    {
        public string title,subtitle,notes,status,primary,secondary;
        public bool primaryEnabled=true,canDismiss,showProgress;
        public float progress;
    }

    public sealed class AppUpdateController:MonoBehaviour
    {
        private ScreenUI ui;
        private Func<bool> canPrompt;
        private AppUpdateManifest update;
        private CancellationTokenSource operation;
        private bool started,visible,checking,downloading,disposed,required;
        private bool waitingPermission,installing;
        private string readyFile,error;
        private int installedCode;
        private float lastProgress;
        private long previousBytes;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private string fixtureUrl,fixtureCache;
        private int fixtureCode=-1;
        private Func<string> fixtureInstall;
        internal void BeginFixtureCheck(ScreenUI screen,string url,string cache,Func<string> install,int installed=28)
        {Configure(screen,()=>false);fixtureUrl=url;fixtureCache=cache;fixtureCode=installed;fixtureInstall=install;Check(true);}
        internal void StopFixture(){operation?.Cancel();Dismiss();}
#endif
        private bool AndroidTarget {
            get {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if(fixtureCode>=0)return true;
#endif
                return Application.platform==RuntimePlatform.Android;
            }
        }
        private bool AllowLoopback {
            get {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                return fixtureCode>=0;
#else
                return false;
#endif
            }
        }
        private bool Automatic {
            get {
#if UNITY_ANDROID && !UNITY_EDITOR
                return !Debug.isDebugBuild;
#else
                return false;
#endif
            }
        }
        internal void Configure(ScreenUI screen,Func<bool> prompt)
        {ui=screen;canPrompt=prompt;ui.BindAppUpdates(CheckManual);}
        private void Update()
        {
            if(ui==null||disposed)return;
            if(!started&&Automatic&&canPrompt()) {started=true;Check(false);}
            if(!visible&&update!=null&&canPrompt()) {visible=true;Render();}
        }
        private void CheckManual() {Check(true);}
        private async void Check(bool manual)
        {
            if(checking||downloading||installing||disposed)return;
            operation?.Cancel();operation?.Dispose();operation=new CancellationTokenSource();
            var token=operation.Token;started=true;checking=true;required=false;error=null;readyFile=null;waitingPermission=false;update=null;
            if(manual){visible=true;Render();}
            try
            {
                string source=AppUpdateManifest.PublicUrl;
                installedCode=AndroidAppInstaller.InstalledCode;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if(fixtureCode>=0){source=fixtureUrl;installedCode=fixtureCode;}
#endif
                // Desktop may inspect the release but never requests APK installation.
                using(var request=UnityWebRequest.Get(source+"&t="+DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                {
                    request.timeout=15;request.redirectLimit=0;request.SetRequestHeader("Cache-Control","no-cache");request.SendWebRequest();
                    try
                    {
                        while(!request.isDone)
                        {token.ThrowIfCancellationRequested();if(request.downloadedBytes>65536)throw new FormatException("update_size");await Task.Delay(80,token);}
                        token.ThrowIfCancellationRequested();
                        if(request.result!=UnityWebRequest.Result.Success||request.responseCode!=200||request.downloadedBytes>65536)throw new IOException("update_check");
                        var candidate=JsonUtility.FromJson<AppUpdateManifest>(request.downloadHandler.text);candidate.Validate(AllowLoopback);
                        if(AndroidTarget&&candidate.IsNewer(installedCode))
                        {update=candidate;required=candidate.Required(installedCode);}
                    }
                    finally{if(!request.isDone)request.Abort();}
                }
            }
            catch(OperationCanceledException){return;}
            catch(Exception){if(manual)error="暂时无法检查更新，请检查网络后重试。";}
            finally{checking=false;}
            if(disposed||token.IsCancellationRequested)return;
            if(manual){visible=true;Render();}
            else if(update!=null&&canPrompt()){visible=true;Render();}
        }
        private void Render(float progress=0,string progressText=null)
        {
            if(disposed||!visible||ui==null)return;
            var view=new AppUpdateView {title="检查更新",subtitle="当前版本 v"+Application.version,
                notes=update==null?"新版本将通过 GitCode 发布。":string.Join("\n\n",Array.ConvertAll(update.notes,item=>"· "+item)),
                status=error??"",primary="重新检查",secondary="关闭",canDismiss=!required};
            if(checking){view.title="正在检查更新";view.status="正在获取最新版本信息…";view.primary="检查中…";view.primaryEnabled=false;view.canDismiss=true;}
            else if(update!=null)
            {
                view.title=required?"请更新后继续游戏":"发现新版本";
                view.subtitle="v"+Application.version+"  →  v"+update.version+"    ·    "+(update.apkSize/1048576d).ToString("0.0")+" MB";
                view.primary=readyFile==null?"立即更新":waitingPermission?"继续安装":"立即安装";
                view.secondary=required?"退出游戏":"稍后再说";
                if(readyFile==null&&error==null)view.status="下载完成后，点击安装并在系统界面确认。";
                if(readyFile!=null&&error==null)view.status=waitingPermission?"允许安装此来源的应用后，返回点击继续安装。":"下载已校验，点击安装后请在系统界面确认。";
                if(downloading)
                {
                    view.showProgress=true;view.progress=progress;view.status=progressText??"正在下载…";
                    view.primary="下载中…";view.primaryEnabled=false;view.secondary="取消下载";view.canDismiss=false;
                }
                else if(installing){view.primary="校验中…";view.primaryEnabled=false;view.canDismiss=false;view.status="正在检查安装包…";}
            }
            else if(error==null&&!checking)
            {
                view.title=AndroidTarget?"已是最新版本":"Android 版本更新";
                view.notes=AndroidTarget?"当前无需更新，可以继续游戏。":"Android 安装包可在 GitCode 发布页获取。";
                view.primary="完成";
            }
            ui.DisplayAppUpdate(view,Primary,Secondary);
        }
        private async void Primary()
        {
            if(checking||downloading||installing||disposed)return;
            if(update==null){if(error!=null)Check(true);else Dismiss();return;}
            if(readyFile!=null)
            {
                installing=true;Render();
                try
                {
                    if(!await AppUpdateDownload.Matches(readyFile,update,operation.Token)){readyFile=null;error="安装包已失效，请重新下载。";}
                    else {
                    string result;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    if(fixtureCode>=0)result=fixtureInstall();else
#endif
                    result=AndroidAppInstaller.Install(readyFile,update.versionCode);
                    waitingPermission=result=="permission";
                    error=result=="started"||waitingPermission?null:"无法打开安装程序，请重试或前往 GitCode 发布页。";
                    }
                }
                catch(Exception){error="无法打开安装程序，请重试或前往 GitCode 发布页。";}
                finally{installing=false;}
                Render();return;
            }
            operation?.Cancel();operation?.Dispose();operation=new CancellationTokenSource();
            var token=operation.Token;downloading=true;error=null;lastProgress=Time.realtimeSinceStartup;previousBytes=0;Render();
            try
            {
                string directory=AndroidAppInstaller.CacheDirectory;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if(fixtureCode>=0)directory=fixtureCache;
#endif
                readyFile=await AppUpdateDownload.Fetch(update,directory,bytes=> {
                    float now=Time.realtimeSinceStartup,elapsed=Mathf.Max(.08f,now-lastProgress);
                    double speed=Math.Max(0,bytes-previousBytes)/elapsed/1048576d;
                    float fraction=Mathf.Min(.99f,(float)((double)bytes/update.apkSize));
                    Render(fraction,bytes==update.apkSize?"下载完成，正在校验安装包…":
                        "下载中 "+Mathf.FloorToInt(fraction*100)+"%  ·  "+(bytes/1048576d).ToString("0.0")+" / "+(update.apkSize/1048576d).ToString("0.0")+" MB  ·  "+speed.ToString("0.0")+" MB/s");
                    previousBytes=bytes;lastProgress=now;
                },token,AllowLoopback);
            }
            catch(OperationCanceledException){error="下载已取消，点击立即更新可重新下载。";}
            catch(Exception){error="下载失败或文件校验未通过，请重试。";readyFile=null;}
            finally{downloading=false;}
            if(!disposed)Render();
        }
        private void Secondary()
        {
            if(installing)return;
            if(downloading){operation?.Cancel();return;}
            if(required&&update!=null){Application.Quit();return;}
            operation?.Cancel();Dismiss();
        }
        private void Dismiss(){visible=false;update=null;required=false;ui.CloseAppUpdate();}
        private void OnApplicationPause(bool paused){if(paused&&downloading)operation?.Cancel();}
        private void OnDestroy(){disposed=true;operation?.Cancel();operation?.Dispose();}
    }
}
