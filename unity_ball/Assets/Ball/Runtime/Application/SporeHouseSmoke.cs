#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Ball.Domain;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Explicit fixture: isolated MemoryStore account when endpoint is supplied.
    public sealed class SporeHouseSmoke:MonoBehaviour
    {
        [Serializable] private sealed class Report
        {public bool passed,liveApi,equipPersisted,cleanupPassed,physicsUnchanged;
            public string failure,scope="Two landscape Unity layouts, static atlas/texture batch and optional real account HTTP equip. Not an Android or network-performance test.";
            public int textureCount,freeCount;}
        private ScreenUI ui;private WorldRenderer world;private MatchSimulation model;private string output;private BusinessClient client;private string room;
        private readonly Report report=new Report();
        private static string Arg(string key){var a=Environment.GetCommandLineArgs();int i=Array.IndexOf(a,key);return i>=0&&i+1<a.Length?a[i+1]:null;}
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)] private static void Install()
        {if(Arg("-ballSporeHouseSmoke")!=null){Application.runInBackground=true;new GameObject("SporeHouseSmoke").AddComponent<SporeHouseSmoke>();}}
        private static void Check(bool b,string code){if(!b)throw new InvalidOperationException(code);}
        private void Update(){if(model!=null&&world!=null)world.Render(model,1,Time.unscaledDeltaTime,0);ui?.UpdateSafeArea();}
        private async Task Capture(string name)
        {Canvas.ForceUpdateCanvases();await Task.Delay(120);var file=Path.Combine(output,name+".png");ScreenCapture.CaptureScreenshot(file);
            float end=Time.realtimeSinceStartup+5;while(!File.Exists(file)&&Time.realtimeSinceStartup<end)await Task.Delay(30);Check(File.Exists(file),"capture_"+name);}
        private SporeCollectionDto Fixture()
        {
            var items=new SporeItemDto[SporeCatalog.Items.Length];for(int i=0;i<SporeCatalog.Items.Length;i++){var s=SporeCatalog.Items[i];items[i]=new SporeItemDto{id=i,name=s.name,task=s.task,target=s.target,metric=s.metric,owned=i<5,progress=i==5?4:0};}
            return new SporeCollectionDto{equippedId=0,ownedCount=5,total=SporeCatalog.Items.Length,items=items,progressNote="任务统计已完成的匹配对局，提前退出与自建房不计入；历史有效对局也会累计。"};
        }
        private async Task Layout(int width,int height)
        {
            Screen.SetResolution(width,height,FullScreenMode.Windowed);float end=Time.realtimeSinceStartup+5;
            while((Screen.width!=width||Screen.height!=height)&&Time.realtimeSinceStartup<end)await Task.Delay(30);
            Check(Screen.width==width&&Screen.height==height,"resolution");
            var data=Fixture();int chosen=-1;
            ui.SporeHouse(data,id=>{chosen=id;data.equippedId=id;ui.UpdateSporeHouse(data);},()=>{},()=>{});
            Check(GameObject.Find("SporeGrid").transform.childCount==5,"owned_count");
            await Capture(width+"_01_owned");
            GameObject.Find("SporeCard3").GetComponent<Button>().onClick.Invoke();
            Check(GameObject.Find("EquipSpore").GetComponent<Button>().interactable,"free_skin_locked");
            GameObject.Find("EquipSpore").GetComponent<Button>().onClick.Invoke();Check(chosen==3,"equip_callback");
            await Capture(width+"_02_equipped");
            GameObject.Find("SporeLockedTab").GetComponent<Button>().onClick.Invoke();await Task.Delay(30);
            Check(GameObject.Find("SporeGrid").transform.childCount==SporeCatalog.Items.Length-5,"locked_count");
            Check(!GameObject.Find("EquipSpore").GetComponent<Button>().interactable,"locked_skin_equip_allowed");
            await Capture(width+"_03_tasks");
            GameObject.Find("SporeViewport").GetComponent<ScrollRect>().verticalNormalizedPosition=0;
            await Capture(width+"_04_last_row");
            GameObject.Find("SporeCard70").GetComponent<Button>().onClick.Invoke();
            Check(GameObject.Find("SporePreview").GetComponent<Image>().sprite==SporeCatalog.Icon(70),"new_spore_preview_wrong_atlas_region");
            Check(!GameObject.Find("EquipSpore").GetComponent<Button>().interactable,"new_spore_unlock_bypassed");
            await Capture(width+"_05_new_spore_detail");
        }
        private async Task Live(string endpoint)
        {
            client=new BusinessClient(this,endpoint,new MemoryBusinessSessionStore());
            string suffix=Guid.NewGuid().ToString("N").Substring(0,12);
            await client.Register("spore_"+suffix,"孢子测试",Guid.NewGuid().ToString("N"),CancellationToken.None);
            var data=await client.Spores(CancellationToken.None);Check(data.items.Length==SporeCatalog.Items.Length&&data.ownedCount==5,"live_collection");
            var complete=new TaskCompletionSource<bool>();
            ui.SporeHouse(data,async id=>{try{data=await client.EquipSpore(id,CancellationToken.None);ui.UpdateSporeHouse(data);complete.SetResult(true);}catch(Exception e){complete.SetException(e);}},()=>{},()=>{});
            GameObject.Find("SporeCard4").GetComponent<Button>().onClick.Invoke();GameObject.Find("EquipSpore").GetComponent<Button>().onClick.Invoke();
            Check(await Task.WhenAny(complete.Task,Task.Delay(12000))==complete.Task,"live_equip_timeout");await complete.Task;
            Check(data.equippedId==4,"live_equip");
            Check((await client.Spores(CancellationToken.None)).equippedId==4,"live_loadout_readback");report.equipPersisted=true;
            var created=await client.Create("free","孢子验证-"+suffix,false,CancellationToken.None);room=created.id;
            var social=await client.RoomSocial(room,CancellationToken.None);
            Check(social.sporeSlots!=null&&Array.Exists(social.sporeSlots,s=>s.id==4),"live_room_loadout");
            await Capture("live_api_equipped");report.liveApi=true;
        }
        private async Task Gameplay()
        {
            model=new MatchSimulation(new MatchConfig(GameMode.Free,players:2,foodCount:0,uniformStartMass:true,playerStartMass:400));
            Array.Clear(model.Bodies,0,model.Bodies.Length);Array.Clear(model.VirusActive,0,model.VirusActive.Length);
            for(int i=0;i<3;i++){model.Pellets[i]=new Pellet{Active=true,Mass=200,Position=new V2(120+i*5,125),Previous=new V2(120+i*5,125),LifeGeneration=100+i};model.FeedProducerSlots[i]=i<2?i:-1;}
            SporeAppearance.SetEquipped(70);SporeAppearance.SetRoom(new[]{new SporeSlotDto{slot=0,id=70},new SporeSlotDto{slot=1,id=48}});
            world=new WorldRenderer();world.Camera.orthographicSize=9;world.Camera.transform.position=new Vector3(125,125,-10);
            ui.Gameplay(new GameInput(),()=>{});
            using(var hash=new ReplayStateHasher()){
                var before=Convert.ToBase64String(hash.Hash(model));world.Render(model,1,0,0);
                var mesh=GameObject.Find("SporeBatch").GetComponent<MeshFilter>().sharedMesh;
                Check(mesh.vertexCount==12,"spores_not_one_quad_each");var uv=mesh.uv;
                foreach(var pair in new[]{new[]{0,70},new[]{4,48},new[]{8,0}}){var r=SporeCatalog.Items[pair[1]].UV;Check(Mathf.Abs(uv[pair[0]].x-r.x)<.00001f&&Mathf.Abs(uv[pair[0]].y-r.y)<.00001f,"producer_texture_mismatch");}
                Check(Convert.ToBase64String(hash.Hash(model))==before,"render_changed_physics");report.physicsUnchanged=true;
            }
            await Capture("gameplay_three_spores");
        }
        private async void Start()
        {
            try {
                output=Arg("-ballSporeHouseSmoke");Check(Path.IsPathRooted(output),"absolute_output");Directory.CreateDirectory(output);
                var app=FindFirstObjectByType<BallApplication>();app.enabled=false;
                ui=(ScreenUI)typeof(BallApplication).GetField("ui",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(app);
                report.textureCount=SporeCatalog.Items.Length;report.freeCount=5;
                for(int i=0;i<SporeCatalog.Items.Length;i++)Check(SporeCatalog.Icon(i)!=null,"missing_icon_"+i);
                await Layout(1600,900);await Layout(2400,1080);
                string endpoint=Arg("-ballSporeEndpoint");if(endpoint!=null)await Live(endpoint);
                await Gameplay();report.passed=true;
            }catch(Exception e){report.failure=e.ToString();Debug.LogError(e);}
            finally{
                model=null;world?.Dispose();
                try{if(client!=null&&client.LoggedIn){if(room!=null)await client.Leave(room,CancellationToken.None);await client.Logout(CancellationToken.None);}report.cleanupPassed=true;}
                catch(Exception e){report.cleanupPassed=false;report.failure=(report.failure??"")+" cleanup:"+e.Message;report.passed=false;}
                client?.Dispose();if(output!=null)File.WriteAllText(Path.Combine(output,"report.json"),JsonUtility.ToJson(report,true));
                Debug.Log("BALL_SPORE_HOUSE "+(report.passed?"PASS":"FAIL"));Application.Quit(report.passed?0:1);
            }
        }
    }
}
#endif
