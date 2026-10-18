#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Ball.Domain;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Actual Unity rendering, including the mobile 16-bit depth target. Uses
    // only local fixtures and callbacks, never production accounts or rooms.
    public sealed class TeamRosterWorldSmoke:MonoBehaviour
    {
        [Serializable] private sealed class Report {public bool passed;public string failure;public int runtimeErrors,opaqueOverlapSamples;public string[] checks,screenshots;}
        private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        private ScreenUI ui;private WorldRenderer world;private string folder;
        private readonly List<string> checks=new List<string>(),shots=new List<string>(),errors=new List<string>();
        private int samples;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {if(Array.IndexOf(Environment.GetCommandLineArgs(),"-ballTeamRosterWorldSmoke")>=0){Application.runInBackground=true;new GameObject("TeamRosterWorldSmoke").AddComponent<TeamRosterWorldSmoke>();}}
        private static T Field<T>(object value,string name)=>(T)value.GetType().GetField(name,Private).GetValue(value);
        private static void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
        private void Log(string message,string stack,LogType type){if(type==LogType.Error||type==LogType.Exception||type==LogType.Assert)errors.Add(message);}
        private T Find<T>(string name) where T:Component
        {foreach(var value in Field<GameObject>(ui,"root").GetComponentsInChildren<T>())if(value.name==name)return value;return null;}
        private int KickButtons()
        {int count=0;foreach(var value in Field<GameObject>(ui,"root").GetComponentsInChildren<Button>())if(value.name.StartsWith("PartyKick_",StringComparison.Ordinal))count++;return count;}
        private async Task Capture(string name)
        {Canvas.ForceUpdateCanvases();await Task.Delay(100);string path=Path.Combine(folder,name+".png");ScreenCapture.CaptureScreenshot(path);await Task.Delay(150);Check(File.Exists(path),"missing_screenshot");shots.Add(path);}
        private async Task Party()
        {
            int kicks=0;string removed=null;
            var members=new[]{new PartyMemberDto{accountId="captain",username="队长",roundNickname="苹果"},
                new PartyMemberDto{accountId="friend",username="好友",roundNickname="伞"},new PartyMemberDto{accountId="friend2",username="队友",roundNickname="草莓"}};
            var party=new PartyDto{id="fixture",leaderId="captain",capacity=5,state="idle",members=members};
            Action<PartyMemberDto> kick=member=>{kicks++;removed=member.accountId;};
            foreach(var size in new[]{new Vector2Int(1600,900),new Vector2Int(2400,1080)})
            {
                Screen.SetResolution(size.x,size.y,FullScreenMode.Windowed);await Task.Delay(250);ui.UpdateSafeArea();
                ui.NetworkParty(party,"captain",()=>{},()=>{},()=>{},()=>{},null,"苹果",null,kick);
                Check(KickButtons()==2&&Find<Button>("PartyKick_captain")==null,"captain_kick_buttons_or_self_permission");
                Check(Find<Image>("PartyKickIcon")!=null&&Find<Image>("PartyKickIcon").sprite!=null,"captain_kick_missing_visible_X_art");
                Find<Button>("PartyKick_friend").onClick.Invoke();Check(kicks==(size.x==1600?1:2)&&removed=="friend","kick_did_not_target_clicked_member");
                await Capture("party-captain-"+size.x);
                ui.NetworkParty(party,"friend",()=>{},()=>{},()=>{},()=>{},null,"伞",null,kick);
                Check(KickButtons()==0,"non_captain_has_kick_control");
                party.state="matching";ui.NetworkParty(party,"captain",()=>{},()=>{},()=>{},()=>{},null,"苹果",null,kick);
                Check(KickButtons()==0,"matching_party_exposes_mutation");party.state="idle";
            }
            checks.Add("actual_party_X_buttons_target_exact_member_only_captain_idle_no_self_or_matching_controls_two_aspects");
        }
        private Color32[] Pixels(MatchSimulation model,string name=null)
        {
            world.Render(model,1,1,0);world.Camera.orthographicSize=14;world.Camera.transform.position=new Vector3(125,125,-10);
            var target=new RenderTexture(640,360,16,RenderTextureFormat.ARGB32);target.Create();
            var previous=RenderTexture.active;var texture=new Texture2D(640,360,TextureFormat.RGBA32,false);
            try
            {
                world.Camera.targetTexture=target;world.Camera.Render();RenderTexture.active=target;
                texture.ReadPixels(new Rect(0,0,640,360),0,0);texture.Apply();
                if(name!=null){string path=Path.Combine(folder,name+".png");File.WriteAllBytes(path,texture.EncodeToPNG());shots.Add(path);}
                return texture.GetPixels32();
            }
            finally{world.Camera.targetTexture=null;RenderTexture.active=previous;target.Release();Destroy(target);Destroy(texture);}
        }
        private static int Difference(Color32 a,Color32 b)=>Math.Abs(a.r-b.r)+Math.Abs(a.g-b.g)+Math.Abs(a.b-b.b);
        private void Occlusion()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Free,players:3,foodCount:0,minimumViruses:0));
            var cp=sim.CaptureCheckpoint();Array.Clear(cp.Bodies,0,cp.Bodies.Length);Array.Clear(cp.VirusActive,0,cp.VirusActive.Length);Array.Clear(cp.Pellets,0,cp.Pellets.Length);
            cp.Bodies[0]=new Body{Active=true,Owner=0,Generation=1,Mass=1000,Position=new V2(125,125),Previous=new V2(125,125)};
            cp.Bodies[16]=new Body{Active=true,Owner=1,Generation=2,Mass=100,Position=new V2(125,125),Previous=new V2(125,125)};
            cp.ProtectionUntil[0]=0;cp.ProtectionUntil[1]=3;sim.RestoreCheckpoint(cp);
            world=new WorldRenderer();PlayerIdentity.SetMutualSlots(new[]{1});
            var names=new List<string>();var pages=new HashSet<int>();
            foreach(string value in OfficialSkinCatalog.RandomNicknames)
            {OfficialSkinCatalog.Skin skin;if(OfficialSkinCatalog.TryGet(OfficialSkinCatalog.TextureId(OfficialSkinCatalog.MatchName(value)),out skin)&&pages.Add(skin.page))names.Add(value);}
            Check(names.Count>=2,"need_cross_atlas_skin_fixture");
            foreach(var pair in new[]{new[]{"大球测试",names[0]},new[]{names[0],"小球测试"},new[]{names[0],names[1]}})
            {
                PlayerIdentity.SetNetworkNames(new[]{pair[0],pair[1],"敌人"});Pixels(sim);
                sim.Bodies[16].Active=false;Color32[] expected=Pixels(sim);
                sim.Bodies[16].Active=true;Color32[] actual=Pixels(sim,"big-over-small-"+shots.Count);
                int checkedPixels=0;float radius=IngestionRules.Radius(1000)*360/(2*14f)*.78f;
                for(int y=1;y<359;y++)for(int x=1;x<639;x++)
                {
                    if((x-320)*(x-320)+(y-180)*(y-180)>radius*radius)continue;
                    int at=y*640+x;Color32 value=expected[at];
                    if(value.a<254||Difference(value,new Color32(41,41,45,255))<35)continue;
                    Check(Difference(actual[at],value)<=3,"small_body_skin_name_or_protection_pierced_larger_body");checkedPixels++;
                }
                Check(checkedPixels>300,"insufficient_opaque_depth_samples");samples+=checkedPixels;
            }
            sim.Bodies[16].Active=false;sim.VirusActive[0]=true;sim.VirusMass[0]=100;sim.Viruses[0]=sim.VirusPrevious[0]=new V2(125,125);
            sim.VirusActive[0]=false;Color32[] big=Pixels(sim);sim.VirusActive[0]=true;
            Color32[] covered=Pixels(sim,"large-body-over-smaller-virus");
            for(int y=178;y<=182;y++)for(int x=318;x<=322;x++)
            {int at=y*640+x;Check(Difference(big[at],covered[at])<=3,"smaller_virus_covers_larger_body");}
            sim.VirusMass[0]=2000;sim.Bodies[0].Active=false;Color32[] virus=Pixels(sim);
            sim.Bodies[0].Active=true;covered=Pixels(sim,"larger-virus-over-small-body");
            for(int y=178;y<=182;y++)for(int x=318;x<=322;x++)
            {int at=y*640+x;Check(Difference(virus[at],covered[at])<=3,"small_body_or_name_covers_larger_virus");}
            checks.Add("actual_16bit_depth_pixels_larger_body_occludes_smaller_base_skin_name_handshake_protection_shared_virus_body_mass_depth");
        }
        private async void Start()
        {
            string[] args=Environment.GetCommandLineArgs();int at=Array.IndexOf(args,"-ballTeamRosterWorldOutput");
            folder=at>=0?args[at+1]:Path.Combine(Application.persistentDataPath,"team-roster-world");Directory.CreateDirectory(folder);
            var report=new Report();BallApplication app=null;GameObject original=null;bool enabled=false,active=false;string[] names=null;var mutual=new List<int>();
            Application.logMessageReceived+=Log;
            try
            {
                await Task.Delay(400);app=FindFirstObjectByType<BallApplication>();enabled=app.enabled;app.enabled=false;
                original=Field<GameObject>(Field<ScreenUI>(app,"ui"),"root");active=original.activeSelf;original.SetActive(false);
                names=(string[])typeof(PlayerIdentity).GetField("networkNames",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
                for(int owner=0;owner<64;owner++)if(PlayerIdentity.IsMutual(owner))mutual.Add(owner);
                ui=new ScreenUI();await Party();ui.Dispose();ui=null;Occlusion();
                Check(errors.Count==0,"runtime_errors");report.passed=true;
            }
            catch(Exception error){report.failure=error.ToString();}
            finally
            {
                ui?.Dispose();world?.Dispose();PlayerIdentity.SetNetworkNames(names);PlayerIdentity.SetMutualSlots(mutual.ToArray());
                if(original!=null)original.SetActive(active);if(app!=null)app.enabled=enabled;
                report.runtimeErrors=errors.Count;report.opaqueOverlapSamples=samples;report.checks=checks.ToArray();report.screenshots=shots.ToArray();
                Application.logMessageReceived-=Log;File.WriteAllText(Path.Combine(folder,"report.json"),JsonUtility.ToJson(report,true));
                Debug.Log("BALL_TEAM_ROSTER_WORLD_SMOKE "+(report.passed?"PASS":"FAIL "+report.failure));Application.Quit(report.passed?0:1);
            }
        }
    }
}
#endif
