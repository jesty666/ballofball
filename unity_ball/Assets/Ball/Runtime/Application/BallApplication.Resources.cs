using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        private bool startupAssetsComplete,resourceDownloadRunning;
        private CancellationTokenSource resourceDownload;
        private int resourceRun;
        private bool resourceFullVerification,resourceCatalogChecked;
        private void Start()
        {
            SporeResourceFiles.Configure(Path.Combine(UnityEngine.Application.persistentDataPath,"spore-resources"));
            if(Debug.isDebugBuild&&(!networkPersistenceEnabled||benchmark)){startupAssetsComplete=true;return;}
            DownloadSporeResources();
        }
        private async void DownloadSporeResources()
        {
            if(resourceDownloadRunning)return;resourceDownloadRunning=true;int run=++resourceRun;
            resourceDownload?.Dispose();resourceDownload=new CancellationTokenSource();
            ui.ResourceActions(DownloadSporeResources,SkipSporeResources);
            var progress=new Progress<SporeAssetProgress>(p=>{if(run==resourceRun&&Route==AppRoute.Splash&&resourceDownloadRunning)ui.ResourceProgress(p);});
            try {
                await SporeResourceFiles.Prepare(progress,resourceDownload.Token,resourceFullVerification);
                if(run==resourceRun){startupAssetsComplete=true;CheckSporeResourceCatalog(resourceDownload.Token);}
            }catch(OperationCanceledException) {if(run==resourceRun&&Route==AppRoute.Splash)ui.ResourceError("下载已暂停",DownloadSporeResources,SkipSporeResources);}
            catch(Exception) {if(run==resourceRun&&Route==AppRoute.Splash)ui.ResourceError("资源暂时无法下载",DownloadSporeResources,SkipSporeResources);}
            finally{resourceDownloadRunning=false;}
        }
        private void SkipSporeResources(){resourceRun++;resourceDownload?.Cancel();startupAssetsComplete=true;}
        private async void CheckSporeResourceCatalog(CancellationToken token)
        {
            if(resourceCatalogChecked||resourceFullVerification)return;resourceCatalogChecked=true;
            // Cache a newer descriptor for the next launch. Network availability
            // never delays a fully installed local collection or live gameplay.
            try{await SporeResourceFiles.Descriptor(token);}catch(OperationCanceledException){}catch(Exception){}
        }
        private async void OpenSporeResources()
        {
            NewNetworkPage();ReleaseMatch();Route=AppRoute.Splash;splashTime=0;startupSessionChecked=false;startupAssetsComplete=false;ui.Splash();resourceRun++;resourceDownload?.Cancel();
            while(resourceDownloadRunning)await Task.Delay(20);if(Route==AppRoute.Splash){resourceFullVerification=true;DownloadSporeResources();}
        }
    }
}
