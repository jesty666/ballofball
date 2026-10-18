#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Ball.Domain;
using UnityEngine;
using UnityEngine.UI;
namespace Ball.Runtime
{
    // Explicit development fixture, private loopback API, separate resource directory.
    public sealed class SporeResourceSmoke:MonoBehaviour
    {
        [Serializable] private sealed class Fixture {public int purchaseId,achievementId;public RankChangeDto rankChange;public CurrencyRewardDto currencyReward;}
        [Serializable] private sealed class Report {public bool passed,installerRejections,cachedStart,damagedPackRepaired,fastNoImageSweep,manualFullCheck,purchaseEquip,achievementRedeem,worldBatch,atlasBounded,physicsUnchanged;public int total,packs,downloadReports,cachedDownloadReports,repairDownloadPacks;public long downloadBytes,cachedStartMillis,fullCheckMillis;public string failure;}
        private sealed class CallbackProgress:IProgress<SporeAssetProgress>{private readonly Action<SporeAssetProgress> action;public CallbackProgress(Action<SporeAssetProgress> a){action=a;}public void Report(SporeAssetProgress p){action(p);}}
        private string output;private ScreenUI ui;private BusinessClient client;private SporeCollectionDto data;private SporeViewDto view=new SporeViewDto();private Task pending=Task.CompletedTask;
        private WorldRenderer world;private readonly Report report=new Report();
        private static string Arg(string key){var a=Environment.GetCommandLineArgs();int i=Array.IndexOf(a,key);return i>=0&&i+1<a.Length?a[i+1]:null;}
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]private static void Install(){if(Arg("-ballSporeResourceSmoke")!=null){Application.runInBackground=true;new GameObject("SporeResourceSmoke").AddComponent<SporeResourceSmoke>();}}
        private static void Check(bool value,string code){if(!value)throw new InvalidOperationException(code);}
        private static void Reject(Action action,string code){bool rejected=false;try{action();}catch(IOException){rejected=true;}catch(InvalidDataException){rejected=true;}catch(OperationCanceledException){rejected=true;}Check(rejected,code);}
        private void Update(){ui?.UpdateSafeArea();}
        private async Task Capture(string name,Camera original=null)
        {
            await Task.Delay(100);var canvas=GameObject.Find("ApplicationUI").GetComponent<Canvas>();
            var go=new GameObject("ResourceCapture",typeof(Camera));var camera=go.GetComponent<Camera>();camera.enabled=false;
            if(original!=null){camera.CopyFrom(original);camera.transform.SetPositionAndRotation(original.transform.position,original.transform.rotation);camera.enabled=false;}else{camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;}
            var target=RenderTexture.GetTemporary(1600,900,24);var active=RenderTexture.active;var image=new Texture2D(1600,900,TextureFormat.RGB24,false);
            var mode=canvas.renderMode;var previousCamera=canvas.worldCamera;float plane=canvas.planeDistance;
            try{camera.targetTexture=target;canvas.renderMode=RenderMode.ScreenSpaceCamera;canvas.worldCamera=camera;canvas.planeDistance=5;Canvas.ForceUpdateCanvases();await Task.Delay(80);camera.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,1600,900),0,0);image.Apply();File.WriteAllBytes(Path.Combine(output,name+".png"),image.EncodeToPNG());}
            finally{canvas.renderMode=mode;canvas.worldCamera=previousCamera;canvas.planeDistance=plane;RenderTexture.active=active;camera.targetTexture=null;RenderTexture.ReleaseTemporary(target);Destroy(image);Destroy(go);}
        }
        private void InstallerChecks()
        {
            string folder=Path.Combine(output,"installer-fixtures");SporeResourceFiles.Configure(folder);
            var image=new Texture2D(128,128,TextureFormat.RGBA32,false);byte[] png=image.EncodeToPNG();Destroy(image);
            var item=new RemoteSporeItem {id=71,pack=0,bytes=png.Length,width=128,height=128,sha256=SporeResourceFiles.Hash(png)};
            var manifest=new SporeResourceManifest {items=new[]{item}};
            Func<string[],byte[]> zip=names=>{using(var memory=new MemoryStream()){using(var archive=new ZipArchive(memory,ZipArchiveMode.Create,true))foreach(string name in names){var entry=archive.CreateEntry(name);using(var stream=entry.Open())stream.Write(png,0,png.Length);}return memory.ToArray();}};
            Func<byte[],SporeResourcePack> pack=bytes=>new SporeResourcePack {id=0,sha256=SporeResourceFiles.Hash(bytes),bytes=bytes.Length};
            string file=Path.Combine(folder,"fixture.zip");var good=zip(new[]{"71.png"});File.WriteAllBytes(file,good);var valid=pack(good);
            SporeResourceFiles.Install(manifest,valid,file,CancellationToken.None);Check(SporeResourceFiles.VerifyPack(manifest,valid,CancellationToken.None),"valid_install");
            foreach(var names in new[]{new[]{"../71.png"},new[]{"71.png","71.png"},new[]{"72.png"}}){byte[] bad=zip(names);File.WriteAllBytes(file,bad);Reject(()=>SporeResourceFiles.Install(manifest,pack(bad),file,CancellationToken.None),"unsafe_archive_accepted");Check(SporeResourceFiles.VerifyPack(manifest,valid,CancellationToken.None),"prior_pack_removed");}
            File.WriteAllBytes(file,good);using(var cancelled=new CancellationTokenSource()){cancelled.Cancel();Reject(()=>SporeResourceFiles.Install(manifest,valid,file,cancelled.Token),"cancel_ignored");}
            good[good.Length/2]^=1;File.WriteAllBytes(file,good);Reject(()=>SporeResourceFiles.Install(manifest,valid,file,CancellationToken.None),"tamper_accepted");
            Check(SporeResourceFiles.VerifyPack(manifest,valid,CancellationToken.None),"good_pack_lost");
            var badManifest=JsonUtility.FromJson<SporeResourceManifest>(JsonUtility.ToJson(SporeCatalog.BundledManifest));badManifest.items[0].resource="bz_changed";
            Reject(()=>badManifest.Validate(SporeCatalog.BundledManifest),"changed_identity_accepted");
            badManifest=JsonUtility.FromJson<SporeResourceManifest>(JsonUtility.ToJson(SporeCatalog.BundledManifest));badManifest.packs[0].url="http://example.com/resource.zip";
            Reject(()=>badManifest.Validate(SporeCatalog.BundledManifest),"insecure_pack_accepted");report.installerRejections=true;
        }
        private async Task Resources()
        {
            SporeResourceFiles.Configure(Path.Combine(output,"cache"));ui.Splash();ui.ResourceActions(()=>{},()=>{});
            SporeAssetProgress last=null;var downloaded=new HashSet<string>();
            var progress=new Progress<SporeAssetProgress>(p=>{last=p;ui.ResourceProgress(p);if(p.message=="下载孢子资源"){report.downloadReports++;downloaded.Add(p.detail.Split('·').Last());}});
            var task=SporeResourceFiles.Prepare(progress,CancellationToken.None);bool captured=false;
            while(!task.IsCompleted){if(!captured&&last!=null&&last.message=="下载孢子资源"&&last.done>1048576){await Capture("startup_resources");captured=true;}await Task.Delay(100);}
            await task;await Task.Delay(100);report.total=SporeCatalog.Items.Length;report.packs=SporeCatalog.Manifest.packs.Length;report.downloadBytes=SporeCatalog.Manifest.packs.Sum(p=>p.bytes);
            Check(report.total==6265&&report.packs==14,"catalog_count");foreach(var item in SporeCatalog.Manifest.items)Check(SporeCatalog.ResourceReady(item.id),"missing_remote_"+item.id);await Capture("startup_complete");
            int cachedDownloads=0,fullChecks=0;string cacheRoot=Path.Combine(output,"cache");SporeResourceFiles.Configure(cacheRoot);
            var timer=System.Diagnostics.Stopwatch.StartNew();
            await SporeResourceFiles.Prepare(new CallbackProgress(p=>{if(p.message=="下载孢子资源")Interlocked.Increment(ref cachedDownloads);if(p.message=="校验本地孢子")Interlocked.Increment(ref fullChecks);}),CancellationToken.None);
            timer.Stop();report.cachedStartMillis=timer.ElapsedMilliseconds;Check(fullChecks==0,"cached_start_swept_images");report.fastNoImageSweep=true;
            Check(cachedDownloads==0,"cache_downloaded_again");report.cachedDownloadReports=cachedDownloads;report.cachedStart=true;
            string image=SporeResourceFiles.ImagePath(71);byte[] bytes=File.ReadAllBytes(image);bytes[bytes.Length/2]^=1;File.WriteAllBytes(image,bytes);
            Reject(()=>SporeResourceFiles.ReadImage(71),"lazy_image_hash_missing");Check(!SporeCatalog.ResourceReady(71),"corrupt_pack_still_ready");
            SporeResourceFiles.Configure(cacheRoot);
            var repairs=new HashSet<string>();await SporeResourceFiles.Prepare(new Progress<SporeAssetProgress>(p=>{if(p.message=="下载孢子资源")repairs.Add(p.detail.Split('·').Last());}),CancellationToken.None);await Task.Delay(100);
            Check(repairs.Count==1,"repair_redownloaded_wrong_pack_count");Check(SporeResourceFiles.Hash(File.ReadAllBytes(image))==SporeCatalog.Manifest.items[0].sha256,"repair_image_hash");report.repairDownloadPacks=repairs.Count;report.damagedPackRepaired=true;
            fullChecks=0;timer.Restart();await SporeResourceFiles.Prepare(new CallbackProgress(p=>{if(p.message=="校验本地孢子")Interlocked.Increment(ref fullChecks);if(p.message=="下载孢子资源")throw new InvalidOperationException("good_manual_check_downloaded");}),CancellationToken.None,true);timer.Stop();
            Check(fullChecks>14,"manual_check_not_full");report.fullCheckMillis=timer.ElapsedMilliseconds;report.manualFullCheck=true;
            ui.ResourceError("下载已暂停",()=>{},()=>{});await Capture("startup_retry");
            using(var atlas=new SporeWorldAtlas()){
                atlas.Begin();var regions=new HashSet<Rect>();for(int i=71;i<135;i++){Check(atlas.Region(i,out var region),"atlas_slot");regions.Add(region);}Check(regions.Count==64,"atlas_reused_pinned_slot");Check(!atlas.Region(135,out var ignored),"atlas_evicted_current_frame");atlas.Commit();Check(atlas.Texture.width==1024&&atlas.Texture.height==1024,"atlas_budget");atlas.Begin();Check(atlas.Region(135,out ignored),"atlas_did_not_reuse_old_slot");atlas.Commit();report.atlasBounded=true;
            }
            for(int i=71;i<151;i++)Check(SporeCatalog.Icon(i)!=SporeCatalog.Icon(0),"remote_preview_fallback");
            var cache=typeof(SporeRemoteImages).GetField("icons",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null) as System.Collections.IDictionary;Check(cache.Count<=64,"preview_cache_unbounded");
        }
        private async Task Refresh(){data=await client.Spores(view,CancellationToken.None);ui.UpdateSporeHouse(data);ui.SporeHouseLoading(false);}
        private async Task Purchase(int id){await client.PurchaseSpore(id,CancellationToken.None);await Refresh();}
        private async Task Equip(int id){await client.EquipSpore(id,CancellationToken.None);await Refresh();}
        private async Task Redeem(int id){await client.RedeemSpore(id,CancellationToken.None);await Refresh();}
        private async Task Click(string name){var go=GameObject.Find(name);Check(go!=null,"button_missing_"+name);var button=go.GetComponent<Button>();Check(button!=null&&button.interactable,"button_disabled_"+name);pending=Task.CompletedTask;button.onClick.Invoke();await pending;await Task.Delay(80);}
        private async Task Search(string resource){var search=GameObject.Find("SporeSearch").GetComponent<InputField>();search.text=resource;search.onEndEdit.Invoke(resource);await pending;await Task.Delay(80);}
        private async Task Shop(Fixture fixture)
        {
            string endpoint=Arg("-ballSporeResourceApi");Check(Uri.TryCreate(endpoint,UriKind.Absolute,out var uri)&&uri.IsLoopback,"fixture_api_not_loopback");
            client=new BusinessClient(this,endpoint,new MemoryBusinessSessionStore());await client.Login("resource_fixture","fixture-only-local-123",CancellationToken.None);
            data=await client.Spores(view,CancellationToken.None);Check(data.items.Length==12&&data.total==6265,"bounded_shop_page");
            ui.SporeHouse(data,id=>pending=Equip(id),()=>{},()=>pending=Refresh(),id=>pending=Purchase(id),v=>{view=v;pending=Refresh();},id=>pending=Redeem(id));
            Check(GameObject.Find("SporeGrid").transform.childCount<=12,"unbounded_shop_widgets");await Capture("shop_featured");await Click("SporeNext");Check(data.offset==12,"next_page");await Click("SporePrevious");
            await Search(SporeCatalog.Items[fixture.purchaseId].resource);var chosen=Array.Find(data.items,i=>i.id==fixture.purchaseId);Check(chosen!=null&&!chosen.owned,"purchase_fixture");long before=data.wallet.balance;
            await Click("SporeCard"+fixture.purchaseId);await Click("EquipSpore");await Capture("shop_purchase_confirm");await Click("ConfirmSporePurchase");
            Check(data.wallet.balance==before-chosen.price&&Array.Find(data.items,i=>i.id==fixture.purchaseId).owned,"purchase_balance");
            await Click("EquipSpore");Check(data.equippedId==fixture.purchaseId,"remote_equip");Check((await client.Spores(CancellationToken.None)).equippedId==fixture.purchaseId,"legacy_equipment_persistence");
            await client.PurchaseSpore(fixture.purchaseId,CancellationToken.None);Check((await client.Wallet(CancellationToken.None)).balance==data.wallet.balance,"purchase_double_debit");report.purchaseEquip=true;await Capture("shop_equipped");
            await Click("SporeAchievementTab");await Search(SporeCatalog.Items[fixture.achievementId].resource);Check(Array.Find(data.items,i=>i.id==fixture.achievementId).canRedeem,"achievement_not_eligible");before=data.wallet.balance;
            await Capture("shop_achievement");await Click("RedeemSpore");Check(data.wallet.balance==before&&Array.Find(data.items,i=>i.id==fixture.achievementId).owned,"achievement_debit");await client.RedeemSpore(fixture.achievementId,CancellationToken.None);report.achievementRedeem=true;await Capture("shop_achievement_owned");
            ui.Home(()=>{},accountUsername:"resource_fixture");var wallet=await client.Wallet(CancellationToken.None);ui.HomeCommunity(wallet.rank,0);ui.StarBeanWallet(wallet,id=>{});await Capture("season_wallet");ui.CloseTopModal();
            ui.ShowRankGuide(wallet.rank);await Capture("rank_guide");ui.CloseTopModal();Check(ui.ShowFinalRankChange(fixture.rankChange,fixture.currencyReward),"promotion_missing");
            Check(GameObject.Find("FinalRankCrest").GetComponent<Image>().sprite==RankBadge.Emblem(4,1),"promotion_wrong_crest");await Capture("rank_promotion");ui.CloseTopModal();
        }
        private async Task World(Fixture fixture)
        {
            var model=new MatchSimulation(new MatchConfig(GameMode.Free,players:2,foodCount:0,uniformStartMass:true,playerStartMass:400));
            Array.Clear(model.Bodies,0,model.Bodies.Length);Array.Clear(model.VirusActive,0,model.VirusActive.Length);
            for(int i=0;i<3;i++){model.Pellets[i]=new Pellet{Active=true,Mass=200,Position=new V2(120+i*5,125),Previous=new V2(120+i*5,125),LifeGeneration=100+i};model.FeedProducerSlots[i]=i<2?i:-1;}
            SporeAppearance.SetEquipped(fixture.purchaseId);SporeAppearance.SetRoom(new[]{new SporeSlotDto{slot=0,id=fixture.purchaseId},new SporeSlotDto{slot=1,id=fixture.achievementId}});
            world=new WorldRenderer();world.Camera.orthographicSize=9;world.Camera.transform.position=new Vector3(125,125,-10);ui.Gameplay(new GameInput(),()=>{});
            using(var hash=new ReplayStateHasher()){var before=Convert.ToBase64String(hash.Hash(model));world.Render(model,1,0,0);var batch=GameObject.Find("SporeBatch");var mesh=batch.GetComponent<MeshFilter>().sharedMesh;
                Check(mesh.vertexCount==12&&mesh.subMeshCount==2&&mesh.GetTriangles(0).Length==6&&mesh.GetTriangles(1).Length==12,"remote_batch_submeshes");Check(batch.GetComponent<MeshRenderer>().sharedMaterials[1].mainTexture.width==1024,"world_atlas_missing");
                Check(Convert.ToBase64String(hash.Hash(model))==before,"cosmetic_changed_physics");report.worldBatch=report.physicsUnchanged=true;await Capture("world_new_spores",world.Camera);}
        }
        private async void Start()
        {
            try{output=Arg("-ballSporeResourceSmoke");Check(Path.IsPathRooted(output),"output_path");Directory.CreateDirectory(output);var app=FindFirstObjectByType<BallApplication>();app.enabled=false;ui=(ScreenUI)typeof(BallApplication).GetField("ui",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(app);Screen.SetResolution(1600,900,FullScreenMode.Windowed);
                InstallerChecks();await Resources();var fixture=JsonUtility.FromJson<Fixture>(File.ReadAllText(Arg("-ballSporeFinal")));await Shop(fixture);await World(fixture);report.passed=true;
            }catch(Exception e){report.failure=e.ToString();Debug.LogError(e);}
            finally{world?.Dispose();try{if(client!=null&&client.LoggedIn)await client.Logout(CancellationToken.None);}catch(Exception e){report.failure=(report.failure??"")+" logout:"+e.Message;report.passed=false;}client?.Dispose();if(output!=null)File.WriteAllText(Path.Combine(output,"report.json"),JsonUtility.ToJson(report,true));Debug.Log("BALL_SPORE_RESOURCES "+(report.passed?"PASS":"FAIL"));Application.Quit(report.passed?0:1);}
        }
    }
}
#endif
