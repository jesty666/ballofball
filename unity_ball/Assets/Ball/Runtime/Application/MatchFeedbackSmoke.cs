#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Opt-in rendering fixture. No account, room API, preference or live
    // authority mutation. The optional wire input comes from a real RoomActor.
    public sealed class MatchFeedbackSmoke : MonoBehaviour
    {
        [Serializable] private sealed class Report
        {
            public bool passed;public string stage="setup",failure,platform,unityVersion;
            public string scope="Actual Domain death/respawn + Unity mesh/UI rendering at two landscape sizes; optional real RoomActor wire recording. Not a live mobile/WAN test or a performance claim.";
            public string[] checks;
        }
        private readonly List<string> checks=new List<string>();
        private readonly Report report=new Report();
        private ScreenUI ui;private WorldRenderer world;private IMatchReadModel model;
        private string output;private int owner;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(Argument("-ballMatchFeedbackSmoke")==null) return;
            Application.runInBackground=true;new GameObject("MatchFeedbackSmoke").AddComponent<MatchFeedbackSmoke>();
        }
        private static string Argument(string name)
        {var args=Environment.GetCommandLineArgs();int i=Array.IndexOf(args,name);return i>=0&&i+1<args.Length?args[i+1]:null;}
        private static void Check(bool ok,string code){if(!ok)throw new InvalidOperationException(code);}
        private static MatchSimulation LocalWorld()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Free,players:3,foodCount:0,duration:720,uniformStartMass:true,playerStartMass:400));
            var cp=sim.CaptureCheckpoint();cp.Tick=100;cp.Generation=100;
            Array.Clear(cp.Bodies,0,cp.Bodies.Length);Array.Clear(cp.VirusActive,0,cp.VirusActive.Length);
            for(int i=0;i<3;i++){cp.HumanControlled[i]=true;cp.ProtectionUntil[i]=0;}
            cp.Bodies[0]=Cell(0,400,new V2(125,125),1);cp.Bodies[16]=Cell(1,5000,new V2(125,125),2);
            cp.Bodies[32]=Cell(2,100,new V2(220,220),3);sim.RestoreCheckpoint(cp);return sim;
        }
        private static Body Cell(int owner,float mass,V2 p,int life)
        {return new Body{Active=true,Owner=owner,ExternalId=-1,Mass=mass,Position=p,Previous=p,Generation=life,MergeAt=1000};}
        private void Update()
        {
            if(model==null||world==null||ui==null)return;
            ui.UpdateSafeArea();ui.TickIngestionBanners(0);world.Render(model,1,Time.unscaledDeltaTime,owner);
            var local=model as MatchSimulation;
            if(local!=null)ui.UpdateHud(local,60,0);else ui.UpdateHud((ReplicatedScene)model,60);
        }
        private async Task Capture(string name)
        {
            Canvas.ForceUpdateCanvases();await Task.Delay(80);
            string path=Path.Combine(output,name+".png");ScreenCapture.CaptureScreenshot(path);
            float end=Time.realtimeSinceStartup+5;
            while(!File.Exists(path)&&Time.realtimeSinceStartup<end)await Task.Delay(20);
            Check(File.Exists(path),"screenshot_missing_"+name);
        }
        private CanvasGroup Banner()
        {return GameObject.Find("IngestionBroadcast0").GetComponent<CanvasGroup>();}
        private async Task CheckSize(int width,int height)
        {
            report.stage="render_"+width+"x"+height;Screen.SetResolution(width,height,FullScreenMode.Windowed);
            float end=Time.realtimeSinceStartup+5;
            while((Screen.width!=width||Screen.height!=height)&&Time.realtimeSinceStartup<end)await Task.Delay(30);
            Check(Screen.width==width&&Screen.height==height,"resolution_not_applied");
            string prefix=width+"x"+height;
            ui.Gameplay(new GameInput(),()=>{});var sim=LocalWorld();model=sim;owner=0;
            PlayerIdentity.SetNetworkNames(new[]{"草莓","塔坦","猫猫"});
            sim.Step(new PlayerCommand[3]);Check(!sim.Bodies[0].Active&&sim.LastIngestions.Count==1,"fixture_not_dead");
            foreach(var ingestion in sim.LastIngestions)if(ingestion.EnemyEliminated)ui.ShowIngestion(PlayerIdentity.Name(ingestion.Eater),PlayerIdentity.Name(ingestion.Victim),
                (uint)ingestion.Tick,1,ingestion.Eater,ingestion.Victim);
            await Capture(prefix+"_01_ingestion");
            var banner=Banner();var bannerCorners=new Vector3[4];((RectTransform)banner.transform).GetWorldCorners(bannerCorners);
            Check(bannerCorners[0].x>Screen.width*.15f&&bannerCorners[2].x<Screen.width*.85f&&
                bannerCorners[2].y<Screen.height-45*Screen.height/720f,"banner_not_centered_below_timer");
            Check(!banner.blocksRaycasts&&!banner.interactable&&banner.GetComponentInChildren<Text>().text.Contains("塔坦  吞噬  草莓"),"banner_content_or_input_block");
            var shortRect=(RectTransform)banner.transform;var shortText=banner.GetComponentInChildren<Text>();
            Check(shortRect.rect.width<((RectTransform)shortRect.parent).rect.width*.55f&&shortText.fontSize==21&&
                shortText.cachedTextGenerator.lineCount==1,"short_banner_not_compact_or_larger_font");
            checks.Add(prefix+"_short_width_"+shortRect.rect.width+"_font_"+shortText.fontSize+"_generated_"+shortText.cachedTextGenerator.fontSizeUsedForBestFit);
            Check(GameObject.Find("MatchPopulation").GetComponent<Text>().text=="真人 3","dead_human_removed_from_population");
            int spawn=sim.SpawnVersions[0];while(sim.SpawnVersions[0]==spawn)sim.Step(new PlayerCommand[3]);
            var cp=sim.CaptureCheckpoint();cp.Bodies[0].Position=cp.Bodies[0].Previous=new V2(125,125);
            cp.Bodies[16].Position=cp.Bodies[16].Previous=new V2(210,210);sim.RestoreCheckpoint(cp);
            Check(Mathf.Abs(sim.SpawnProtectionRemaining(0)-3)<.001f,"respawn_duration");
            await Capture(prefix+"_02_respawn_protected");Check(world.VisibleProtectedBodies>0,"protection_mesh_not_rendered");
            ui.TickIngestionBanners(2.6f);Check(banner.alpha>.3f&&banner.alpha<.7f,"banner_did_not_fade");
            await Capture(prefix+"_03_banner_fading");ui.TickIngestionBanners(.5f);Check(banner.alpha==0,"banner_not_hidden");
            int deadline=sim.SpawnProtectionUntilTick(0);while(sim.Tick<deadline)sim.Step(new PlayerCommand[3]);
            await Capture(prefix+"_04_protection_expired");Check(world.VisibleProtectedBodies==0,"expired_protection_still_rendered");
            checks.Add(prefix+"_death_notice_centered_nonblocking_fade_respawn_ring_absolute_expiry");
            await CheckAdaptiveBanners(prefix,sim);
        }
        private async Task CheckAdaptiveBanners(string prefix,MatchSimulation sim)
        {
            ui.Gameplay(new GameInput(),()=>{});
            sim.SetHumanControlled(2,false);ui.UpdateHud(sim,60,0);
            Check(GameObject.Find("MatchPopulation").GetComponent<Text>().text=="真人 2","mixed_local_population");
            ui.ShowIngestion("塔坦","草莓",3000,1,1,0);Canvas.ForceUpdateCanvases();ui.TickIngestionBanners(0);
            float before=((RectTransform)Banner().transform).rect.width;
            ui.ShowIngestion("塔坦","草莓",3001,9,1,0);Canvas.ForceUpdateCanvases();
            Check(((RectTransform)Banner().transform).rect.width>before&&Banner().GetComponentInChildren<Text>().text.EndsWith("×10"),"coalesced_count_width_not_updated");
            float coalesced=((RectTransform)Banner().transform).rect.width;
            ui.ShowIngestion("青青草原上的大熊猫","小鸟堆",3002,1,2,0);
            ui.ShowIngestion(new string('球',24),new string('熊',24),3003,1,0,1);
            Canvas.ForceUpdateCanvases();ui.TickIngestionBanners(0);
            var area=(RectTransform)Banner().transform.parent;
            for(int i=0;i<3;i++)
            {
                var row=GameObject.Find("IngestionBroadcast"+i).GetComponent<RectTransform>();
                Check(row.anchorMin.x==.5f&&row.anchorMax.x==.5f&&row.anchoredPosition.x==0&&row.rect.width<=area.rect.width+.1f,"adaptive_banner_not_centered_or_clamped");
                if(i==2)Check(Mathf.Abs(row.rect.width-coalesced)<.1f,"shifted_notice_width_changed");
            }
            Check(Mathf.Abs(((RectTransform)Banner().transform).rect.width-area.rect.width)<.1f,"long_notice_not_width_limited");
            await Capture(prefix+"_05_adaptive_stack_population");
            // The same live rows must re-clamp after an available-width change.
            float available=area.rect.width;area.sizeDelta=new Vector2(-120,area.sizeDelta.y);
            Canvas.ForceUpdateCanvases();ui.TickIngestionBanners(0);
            Check(Mathf.Abs(((RectTransform)Banner().transform).rect.width-(available-120))<.1f,"resized_notice_kept_old_width");
            area.sizeDelta=new Vector2(0,area.sizeDelta.y);Canvas.ForceUpdateCanvases();ui.TickIngestionBanners(0);
            checks.Add(prefix+"_larger_font_intrinsic_short_width_long_clamp_count_remeasure_stack_resize_human_bot_footer");
            AppearanceSettings.ShowIngestionBanners=false;ui.TickIngestionBanners(0);
            Check(Banner().alpha==0,"disabled_banner_stayed_visible");
            ui.ShowIngestion("关闭期间","不应显示",3010);ui.TickIngestionBanners(0);
            Check(Banner().alpha==0,"disabled_banner_was_queued");
            AppearanceSettings.ShowIngestionBanners=true;ui.TickIngestionBanners(0);
            Check(Banner().alpha==0,"reenabling_replayed_hidden_backlog");
            ui.ShowIngestion("重新开启","新击败事件",3020);ui.TickIngestionBanners(0);
            Check(Banner().alpha==1&&Banner().GetComponentInChildren<Text>().text.Contains("新击败事件"),"reenabled_banner_missing");
            checks.Add(prefix+"_broadcast_toggle_immediate_hide_no_backlog_and_reenable");
            var teams=new MatchSimulation(new MatchConfig(GameMode.Teams,players:40,foodCount:0,duration:720));
            ui.Gameplay(new GameInput(),()=>{});model=teams;owner=0;ui.UpdateHud(teams,60,0);
            Check(GameObject.Find("MatchPopulation").GetComponent<Text>().text=="真人 1","team_population_footer");
            await Capture(prefix+"_06_teams_population");
            checks.Add(prefix+"_eight_team_forty_participant_population");
            await CheckFeedWall(prefix);
        }
        private async Task CheckFeedWall(string prefix)
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Free,players:1,foodCount:0,duration:720,uniformStartMass:true,playerStartMass:400));
            var cp=sim.CaptureCheckpoint();cp.Tick=100;cp.WorldEntityGeneration=100;Array.Clear(cp.VirusActive,0,cp.VirusActive.Length);
            cp.Bodies[0].Position=cp.Bodies[0].Previous=new V2(235,125);
            cp.Pellets[0]=new Pellet {Active=true,Mass=14,Position=new V2(249.5f,125),Previous=new V2(249.5f,125),
                Velocity=new V2(20,5),LifeGeneration=100,SpawnTick=99};
            sim.RestoreCheckpoint(cp);ui.Gameplay(new GameInput(),()=>{});model=sim;owner=0;PlayerIdentity.SetNetworkNames(new[]{"碰边验证"});
            sim.Step(new PlayerCommand[1]);float wall=sim.Pellets[0].Position.X;
            Check(sim.Pellets[0].Active&&sim.Pellets[0].Velocity.X==0&&sim.Pellets[0].Velocity.Y>0,"visual_feed_wall_normal_not_stopped");
            await Capture(prefix+"_07_feed_wall_contact");
            for(int i=0;i<16;i++)sim.Step(new PlayerCommand[1]);
            Check(sim.Pellets[0].Active&&sim.Pellets[0].Position.X==wall&&sim.Pellets[0].Velocity.X==0,"visual_feed_wall_rebounded");
            await Capture(prefix+"_08_feed_wall_slide");
            checks.Add(prefix+"_real_domain_feed_wall_stop_tangent_slide_no_rebound");
        }
        private async Task CheckWire(string directory)
        {
            report.stage="real_actor_wire";var scene=new ReplicatedScene();
            ui.Gameplay(new GameInput(),()=>{});int notices=0;
            string[] files=Directory.GetFiles(directory,"*.bin");Array.Sort(files,StringComparer.Ordinal);
            foreach(string file in files)
            {
                var e=Envelope.Parser.ParseFrom(File.ReadAllBytes(file));
                if(e.Baseline!=null||e.Delta!=null)scene.Apply(e);
                else if(e.Feedback!=null){scene.Feedback.Apply(e.Feedback,e.ServerTick,scene.Config.Players);notices+=e.Feedback.Ingestions.Count;}
                if(scene.Ready)ui.ObserveMatchFeedback(scene);
            }
            Check(scene.Ready&&scene.Feedback.Initialized&&notices==1,"real_wire_not_observed");
            model=scene;owner=scene.ObservedSlot;PlayerIdentity.SetNetworkNames(scene.Names);
            ui.UpdateHud(scene,60);
            Check(scene.HumanPlayerCount==3&&GameObject.Find("MatchPopulation").GetComponent<Text>().text=="真人 3","wire_population_includes_offscreen_spectated_roster");
            Check(Banner().GetComponentInChildren<Text>().text=="草莓  吞噬  塔坦","real_wire_enemy_elimination");
            await Capture("network_wire_outside_aoi_ingestion");
            ui.ObserveMatchFeedback(scene);Check(scene.Feedback.PendingNotices==0,"notice_replayed");
            checks.Add("real_room_actor_wire_scene_feedback_global_notice_without_visible_bodies");
        }
        private async void Start()
        {
            bool oldBanners=AppearanceSettings.ShowIngestionBanners;AppearanceSettings.ShowIngestionBanners=true;
            try
            {
                output=Argument("-ballMatchFeedbackSmoke");Check(Path.IsPathRooted(output),"absolute_output_required");Directory.CreateDirectory(output);
                report.platform=Application.platform.ToString();report.unityVersion=Application.unityVersion;
                var app=FindFirstObjectByType<BallApplication>();Check(app!=null,"app_missing");app.enabled=false;
                ui=(ScreenUI)typeof(BallApplication).GetField("ui",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(app);
                world=new WorldRenderer();await CheckSize(1600,900);await CheckSize(2400,1080);
                string wire=Argument("-ballMatchFeedbackWire");if(wire!=null)await CheckWire(wire);
                ui.ShowIngestion("<size=90>草莓</size>","塔坦",999);
                Check(!Banner().GetComponentInChildren<Text>().supportRichText,"nickname_markup_enabled");checks.Add("literal_nickname_markup");
                report.stage="complete";report.passed=true;
            }
            catch(Exception error){report.failure=error.ToString();Debug.LogError("BALL_MATCH_FEEDBACK_SMOKE "+report.stage+" "+report.failure);}
            finally
            {
                AppearanceSettings.ShowIngestionBanners=oldBanners;
                model=null;world?.Dispose();world=null;PlayerIdentity.SetNetworkNames(null);report.checks=checks.ToArray();
                if(output!=null&&Directory.Exists(output))File.WriteAllText(Path.Combine(output,"report.json"),JsonUtility.ToJson(report,true));
                Debug.Log("BALL_MATCH_FEEDBACK_SMOKE "+(report.passed?"PASS":"FAIL"));Application.Quit(report.passed?0:1);
            }
        }
    }
}
#endif
