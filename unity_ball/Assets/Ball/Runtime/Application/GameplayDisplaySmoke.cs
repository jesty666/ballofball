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
    // Opt-in real rendering. Uses local worlds and synthetic UI states only;
    // does not record audio, request permission or use production accounts.
    public sealed class GameplayDisplaySmoke:MonoBehaviour
    {
        [Serializable] private sealed class Report
        {
            public bool passed;public string failure,unityVersion;public int checks,runtimeErrors;
            public string scope="Actual Mac Unity meshes/UI at two landscape aspects. Voice UI preview is synthetic; separate two-client test exercises real playback.";
            public float[] nominalNameReferencePixels;public string[] screenshots;
        }
        private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        private static readonly MethodInfo RefreshFixtureTotals=typeof(MatchSimulation).GetMethod("UpdateMass",Private);
        private ScreenUI ui;private WorldRenderer world;private MatchSimulation model;private int observed;
        private string output;private int checks;private readonly List<string> shots=new List<string>(),errors=new List<string>();
        private readonly List<float> nameSizes=new List<float>();
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {if(Array.IndexOf(Environment.GetCommandLineArgs(),"-ballGameplayDisplaySmoke")>=0){Application.runInBackground=true;new GameObject("GameplayDisplaySmoke").AddComponent<GameplayDisplaySmoke>();}}
        private static T Field<T>(object value,string name)=>(T)value.GetType().GetField(name,Private).GetValue(value);
        private void Check(bool value,string reason){checks++;if(!value)throw new InvalidOperationException(reason);}
        private T Find<T>(string name) where T:Component
        {foreach(var item in Field<RectTransform>(ui,"page").GetComponentsInChildren<T>(true))if(item.name==name)return item;throw new InvalidOperationException("missing_"+name);}
        private Mesh Mesh(string name)=>GameObject.Find("WorldPresentation/"+name).GetComponent<MeshFilter>().sharedMesh;
        private void Log(string text,string stack,LogType type){if(type==LogType.Error||type==LogType.Exception||type==LogType.Assert)errors.Add(text);}
        private void Update()
        {if(world==null||model==null)return;RefreshFixtureTotals.Invoke(model,null);world.Render(model,1,Time.unscaledDeltaTime,observed);ui?.UpdateSafeArea();ui?.UpdateHud(model,60,0);}
        private async Task Capture(string name)
        {
            Canvas.ForceUpdateCanvases();await Task.Delay(120);string path=Path.Combine(output,name+".png");ScreenCapture.CaptureScreenshot(path);
            double end=Time.realtimeSinceStartup+5;while(!File.Exists(path)&&Time.realtimeSinceStartup<end)await Task.Delay(20);
            Check(File.Exists(path),"missing_screenshot");shots.Add(path);
        }
        private MatchSimulation World(GameMode mode,int players)
        {
            var sim=new MatchSimulation(new MatchConfig(mode,players:players,foodCount:0,minimumViruses:0,duration:720,playerStartMass:50,uniformStartMass:true));
            var cp=sim.CaptureCheckpoint();Array.Clear(cp.Bodies,0,cp.Bodies.Length);Array.Clear(cp.Pellets,0,cp.Pellets.Length);
            Array.Clear(cp.VirusActive,0,cp.VirusActive.Length);Array.Clear(cp.ProtectionUntil,0,cp.ProtectionUntil.Length);
            sim.RestoreCheckpoint(cp);return sim;
        }
        private static Body Cell(int owner,int life,float mass,float x,float y)
        {return new Body{Active=true,Owner=owner,Generation=life,Mass=mass,Position=new V2(x,y),Previous=new V2(x,y),MergeAt=1000};}
        private async Task Names(string prefix)
        {
            observed=0;world.SetMovementIndicator(-1,new V2());
            PlayerIdentity.SetNetworkNames(new[]{"字号上限测试"});
            float huge=0;
            foreach(float mass in new[]{50f,100f,1000f,8000f,30000f})
            {
                model=World(GameMode.Free,1);model.Bodies[0]=Cell(0,(int)mass,mass,125,125);
                world.Camera.orthographicSize=16;world.Render(model,1,0,0);await Task.Delay(100);
                var font=Field<Font>(world,"nameFont");float lo=float.MaxValue,hi=float.MinValue;
                foreach(char ch in "字号上限测试")
                {CharacterInfo glyph;Check(font.GetCharacterInfo(ch,out glyph,64),"missing_name_glyph");lo=Mathf.Min(lo,glyph.minY);hi=Mathf.Max(hi,glyph.maxY);}
                var mesh=Mesh("NameBatch");Check(mesh.vertexCount=="字号上限测试".Length*4,"missing_name_geometry");
                float worldFont=mesh.bounds.size.y*64/(hi-lo);
                float reference=worldFont/(2*world.Camera.orthographicSize)*900;
                nameSizes.Add(reference);Check(reference<=42.05f,"giant_name_exceeds_screen_cap");
                if(mass==50||mass==100)
                    Check(Mathf.Abs(worldFont-BodyVisualState.DisplayRadius(mass)*2*.30f)<.005f,"ordinary_ball_name_scaling_changed");
                if(mass==8000)huge=reference;
                if(mass==30000)Check(Mathf.Abs(reference-huge)<.05f,"capped_font_still_grows_with_mass");
            }
            await Capture(prefix+"-giant-name-cap");
        }
        private void TeamColors()
        {
            model=World(GameMode.Teams,10);observed=0;
            model.Bodies[0]=Cell(0,21,500,117,125);model.Bodies[16]=Cell(1,22,400,129,130);model.Bodies[80]=Cell(5,23,300,138,121);
            PlayerIdentity.SetNetworkNames(new[]{"自己","同队好友","空位","空位","空位","敌方玩家"});
            world.Render(model,1,0,observed);VerifyColors(0);
            observed=5;world.Render(model,1,0,observed);VerifyColors(5);
            observed=0;world.Render(model,1,0,observed);VerifyColors(0);
        }
        private void VerifyColors(int viewer)
        {
            var mesh=Mesh("NameBatch");var vertices=mesh.vertices;var colors=mesh.colors;
            var depths=Field<float[]>(world,"bodyDepths");var slots=Field<int[]>(world,"visibleNameSlots");
            var displayed=Field<string[]>(world,"nameText");int count=Field<int>(world,"visibleNameCount");
            Check(count==3,"fixture_names_culled");
            for(int n=0;n<count;n++)
            {
                int slot=slots[n],owner=slot/16,green=0,white=0;
                for(int i=0;i<vertices.Length;i++)if(Mathf.Abs(vertices[i].z-depths[slot])<.00001f)
                {
                    if(colors[i].g>.95f&&colors[i].r<.5f)green++;
                    else if(colors[i].r>.99f&&colors[i].g>.99f&&colors[i].b>.99f)white++;
                }
                int prefix=TeamPresentation.Prefix(model.Team(owner)).Length;
                bool ally=model.Team(owner)==model.Team(viewer);
                Check(green==(ally?prefix*4:0)&&white==(displayed[slot].Length-(ally?prefix:0))*4,"team_prefix_color_not_relative_to_viewer");
            }
        }
        private async Task Directions(string prefix)
        {
            model=World(GameMode.Free,2);observed=0;
            model.Bodies[0]=Cell(0,31,400,121,125);model.Bodies[1]=Cell(0,32,200,131,123);model.Bodies[16]=Cell(1,33,300,145,134);
            PlayerIdentity.SetNetworkNames(new[]{"本轮名称","另一位玩家"});
            foreach(var axis in new[]{new V2(1,0),new V2(-1,0),new V2(0,1),new V2(0,-1)})
            {
                world.SetMovementIndicator(0,axis);world.Render(model,1,0,0);var vertices=Mesh("MovementDirectionBatch").vertices;
                Check(world.VisibleMovementIndicators==2&&vertices.Length>=8&&vertices.Length%2==0,"direction_marker_must_only_cover_own_cells");
                for(int i=0;i<2;i++)
                {V2 p;Check(world.TryGetBodyPosition(i,out p),"missing_owned_visual");Vector3 tip=vertices[i*(vertices.Length/2)];Check((tip.x-p.X)*axis.X+(tip.y-p.Y)*axis.Y>0,"direction_marker_points_opposite_input");}
            }
            world.SetMovementIndicator(0,new V2(.65f,.75f));world.Render(model,1,0,0);await Capture(prefix+"-movement-direction");
            world.SetMovementIndicator(0,new V2());world.Render(model,1,0,0);
            Check(world.VisibleMovementIndicators==2&&Mesh("MovementDirectionBatch").vertexCount>0,"centered_input_cleared_official_direction_marker");
            world.SetMovementIndicator(0,new V2(1,0));observed=1;world.Render(model,1,0,1);
            Check(world.VisibleMovementIndicators==0,"own_marker_leaked_into_spectated_owner");
            world.SetMovementIndicator(-1,new V2(1,0));observed=0;world.Render(model,1,0,0);Check(world.VisibleMovementIndicators==0,"spectator_marker_visible");
            var input=new GameInput();input.BeginTouch();input.SetTouchDirection(new V2(.6f,.8f),false);input.ReleaseTouch();
            Check(input.PresentationDirection.X==.6f&&input.PresentationDirection.Y==.8f,"release_lost_direction_marker");
            input.QueueSplit();for(int i=0;i<10;i++){var sample=input.PresentationDirection;}
            var command=input.Consume(world.Camera,new V2(125,125));Check(command.Split&&command.Direction.X==.6f,"render_sample_consumed_split_or_movement");
            input.BeginTouch();input.ReleaseTouch();Check(input.PresentationDirection.X==.6f&&input.PresentationDirection.Y==.8f,"centered_stop_kept_official_direction_marker");
        }
        private async Task Voice(string prefix)
        {
            ui.NetworkGameplay(new GameInput(),()=>{},()=>{},false,null);
            ui.UpdateMatchVoice(MatchVoiceButtonState.Unavailable,0,false);
            await Capture(prefix+"-microphone-centered");
            ui.UpdateMatchVoice(MatchVoiceButtonState.Busy,0,false);ui.MatchVoiceNotice(null);
            Check(!Find<Button>("MatchMicrophone").interactable&&Find<Text>("MatchVoiceCaption").text==""&&
                !Find<RectTransform>("MatchVoiceNotice").gameObject.activeInHierarchy,"remote_lease_should_only_disable_button");
            await Capture(prefix+"-remote-recording-silent");
            ui.MatchVoicePlayback("测试好友");
            Check(Find<Text>("MatchVoiceBroadcastText").text=="测试好友"&&Find<RectTransform>("MatchVoiceNotice").sizeDelta.y==52&&
                Find<RectTransform>("MatchVoiceBroadcastIcon").gameObject.activeInHierarchy,"horizontal_playback_name_icon_banner");
            await Capture(prefix+"-voice-playback-banner");
            ui.MatchVoicePlayback("这是一个较长的本轮昵称");await Capture(prefix+"-voice-playback-long-name");
            ui.MatchVoiceNotice("你正在说话（4）",true);ui.UpdateMatchVoice(MatchVoiceButtonState.Recording,4,false);
            await Capture(prefix+"-own-recording-preview");ui.MatchVoiceNotice(null);
            Check(!Find<RectTransform>("MatchVoiceNotice").gameObject.activeInHierarchy,"voice_banner_cleanup");
        }
        private async void Start()
        {
            var report=new Report{unityVersion=Application.unityVersion};BallApplication app=null;GameObject original=null;bool appEnabled=false,rootActive=false;
            string[] savedNames=null;Application.logMessageReceived+=Log;
            string[] args=Environment.GetCommandLineArgs();int at=Array.IndexOf(args,"-ballGameplayDisplayOutput");
            output=at>=0?args[at+1]:Path.Combine(Application.persistentDataPath,"gameplay-display");Directory.CreateDirectory(output);
            try
            {
                await Task.Delay(400);app=FindFirstObjectByType<BallApplication>();appEnabled=app.enabled;app.enabled=false;
                original=Field<GameObject>(Field<ScreenUI>(app,"ui"),"root");rootActive=original.activeSelf;original.SetActive(false);
                savedNames=(string[])typeof(PlayerIdentity).GetField("networkNames",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
                ui=new ScreenUI();world=new WorldRenderer();
                foreach(var size in new[]{new Vector2Int(1600,900),new Vector2Int(2400,1080)})
                {
                    Screen.SetResolution(size.x,size.y,FullScreenMode.Windowed);await Task.Delay(300);Check(Screen.width==size.x&&Screen.height==size.y,"resolution_not_applied");
                    ui.NetworkGameplay(new GameInput(),()=>{},()=>{},false,null);ui.UpdateSafeArea();
                    string prefix=size.x+"x"+size.y;await Names(prefix);TeamColors();await Capture(prefix+"-ally-only-green-prefix");
                    await Directions(prefix);await Voice(prefix);
                    ui.NetworkGameplay(new GameInput(),()=>{},()=>{},true,null,()=>{},true);
                    await Capture(prefix+"-spectator-with-join");
                    ui.NetworkGameplay(new GameInput(),()=>{},()=>{},true,null);
                    await Capture(prefix+"-spectator-exit-only");
                }
                Check(errors.Count==0,"runtime_errors");report.passed=true;
            }
            catch(Exception error){report.failure=error.ToString();}
            finally
            {
                model=null;world?.Dispose();ui?.Dispose();PlayerIdentity.SetNetworkNames(savedNames);
                if(original!=null)original.SetActive(rootActive);if(app!=null)app.enabled=appEnabled;
                report.checks=checks;report.runtimeErrors=errors.Count;report.nominalNameReferencePixels=nameSizes.ToArray();report.screenshots=shots.ToArray();
                Application.logMessageReceived-=Log;File.WriteAllText(Path.Combine(output,"report.json"),JsonUtility.ToJson(report,true));
                Debug.Log("BALL_GAMEPLAY_DISPLAY_SMOKE "+(report.passed?"PASS":"FAIL "+report.failure));Application.Quit(report.passed?0:1);
            }
        }
    }
}
#endif
