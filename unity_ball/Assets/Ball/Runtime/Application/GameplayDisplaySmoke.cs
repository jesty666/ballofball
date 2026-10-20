#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Ball.Domain;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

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
            Canvas.ForceUpdateCanvases();await Task.Delay(120);string path=Path.Combine(output,name+".png");
            if(File.Exists(path))File.Delete(path);ScreenCapture.CaptureScreenshot(path);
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
        private void VirusVisualSize()
        {
            model=World(GameMode.Practice,1);Array.Clear(model.Bodies,0,model.Bodies.Length);Array.Clear(model.Pellets,0,model.Pellets.Length);Array.Clear(model.VirusActive,0,model.VirusActive.Length);
            model.VirusActive[0]=true;model.Viruses[0]=model.VirusPrevious[0]=new V2(125,125);
            float baseline=0;
            foreach(float score in new[]{100f,114f,198f,30000f})
            {
                model.VirusMass[0]=score;world.Render(model,1,0,0);
                Mesh mesh=Mesh("VirusBatch");Check(mesh.vertexCount==4,"virus_visual_missing");
                float diameter=mesh.bounds.size.x;
                if(baseline==0)baseline=diameter;else Check(Mathf.Abs(diameter-baseline)<.0001f,"virus_visual_radius_grows_with_score");
            }
        }
        private async Task Directions(string prefix)
        {
            model=World(GameMode.Free,2);observed=0;
            model.Bodies[0]=Cell(0,31,400,121,125);model.Bodies[1]=Cell(0,32,200,131,123);model.Bodies[16]=Cell(1,33,300,145,134);
            PlayerIdentity.SetNetworkNames(new[]{"本轮名称","另一位玩家"});
            foreach(var axis in new[]{new V2(1,0),new V2(-1,0),new V2(0,1),new V2(0,-1)})
            {
                model.Bodies[0].Velocity=model.Bodies[1].Velocity=axis;
                world.SetMovementIndicator(-1,new V2());world.SetMovementIndicator(0,axis);world.Render(model,1,0,0);var vertices=Mesh("MovementDirectionBatch").vertices;
                Check(world.VisibleMovementIndicators==2&&vertices.Length>=8&&vertices.Length%2==0,"direction_marker_must_only_cover_own_cells");
                float left=float.MaxValue,right=float.MinValue,bottom=float.MaxValue,top=float.MinValue;
                for(int i=0;i<2;i++)
                {
                    V2 p;Check(world.TryGetBodyPosition(i,out p),"missing_owned_visual");float r=model.Bodies[i].Radius;
                    left=Mathf.Min(left,p.X-r);right=Mathf.Max(right,p.X+r);bottom=Mathf.Min(bottom,p.Y-r);top=Mathf.Max(top,p.Y+r);
                }
                V2 target=MovementTargetRules.FromBounds(left,right,bottom,top,axis);
                for(int i=0;i<2;i++)
                {
                    V2 p;Check(world.TryGetBodyPosition(i,out p),"missing_owned_visual");V2 desired=(target-p).Normalized;
                    Vector3 expected=AppearanceSettings.ThreeDimensional?new Vector3(desired.X,desired.Y,0):
                        Quaternion.Lerp(Quaternion.identity,Quaternion.FromToRotation(Vector3.right,new Vector3(model.Bodies[i].Velocity.X,model.Bodies[i].Velocity.Y,0)),ControlSettings.ArrowRotatePercent)*Vector3.right;
                    V2 actual=Field<V2[]>(world,"movementAxes")[i];
                    Check((actual-new V2(expected.x,expected.y)).Length<.001f,"fresh_arrow_disagrees_with_identity_lerp");
                    Vector3 tip=vertices[i*(vertices.Length/2)];Check((tip.x-p.X)*expected.x+(tip.y-p.Y)*expected.y>0,"direction_marker_disagrees_with_fresh_rotation");
                }
            }
            model.Bodies[0].Velocity=model.Bodies[1].Velocity=new V2(.65f,.75f);
            world.SetMovementIndicator(0,new V2(.65f,.75f));world.Render(model,1,0,0);
            var turning=Field<V2[]>(world,"movementAxes")[0];
            Check(turning.Y<.95f,"arrow_snapped_instead_of_turning");
            await Task.Delay(1400);await Capture(prefix+"-movement-direction");
            world.SetMovementIndicator(0,new V2());world.Render(model,1,0,0);
            Check(world.VisibleMovementIndicators==0&&Mesh("MovementDirectionBatch").vertexCount==0,"explicit_marker_clear_failed");
            world.SetMovementIndicator(0,new V2(1,0));observed=1;world.Render(model,1,0,1);
            Check(world.VisibleMovementIndicators==0,"own_marker_leaked_into_spectated_owner");
            world.SetMovementIndicator(-1,new V2(1,0));observed=0;world.Render(model,1,0,0);Check(world.VisibleMovementIndicators==0,"spectator_marker_visible");
            // Two equal fragments reproduce target crossovers during gentle
            // crossed feeding. Check actual arrow mesh and its stable axes.
            model=World(GameMode.Free,1);model.Bodies[0]=Cell(0,51,600,115,125);model.Bodies[1]=Cell(0,52,600,135,125);
            model.Bodies[0].Velocity=model.Bodies[1].Velocity=new V2(1,0);
            world.SetMovementIndicator(-1,new V2());world.SetMovementIndicator(0,new V2(.37f,0));world.Render(model,1,0,0);
            Check(world.VisibleMovementIndicators==2&&Field<V2[]>(world,"movementAxes")[1].X>.99f,"cross_feed_arrow_disagrees_with_actual_target");
            for(int n=0;n<16;n++)
            {
                float angle=(n%2==0?1:-1)*Mathf.Deg2Rad;
                world.SetMovementIndicator(0,new V2(Mathf.Cos(angle)*.37f,Mathf.Sin(angle)*.37f));world.Render(model,1,0,0);
                Check(Mathf.Abs(Field<V2>(world,"controlDirection").Length-.37f)<.0001f,"turning_inflates_stick_magnitude");
                Check(world.VisibleMovementIndicators==2&&Field<V2[]>(world,"movementAxes")[1].X>0,"gentle_cross_feed_arrow_flickers_or_reverses");
                await Task.Delay(16);
            }
            float physicalRadius=IngestionRules.Radius(600);
            float reach=MovementTargetRules.FromBounds(115-physicalRadius,135+physicalRadius,125-physicalRadius,125+physicalRadius,new V2(1,0)).X-125;
            world.SetMovementIndicator(-1,new V2());
            for(int n=0;n<20;n++)
            {
                // The shared point moves +/-0.02 around the right cell. Keep
                // its arrow visible instead of alternately hiding/flipping.
                world.SetMovementIndicator(0,new V2((10+(n%2==0?.02f:-.02f))/reach,0));world.Render(model,1,0,0);
                Check(world.VisibleMovementIndicators==2&&Field<V2[]>(world,"movementAxes")[1].X>.99f,"near_target_arrow_blinks_or_flips");
                await Task.Delay(16);
            }
            var beforeAxis=Field<V2[]>(world,"movementAxes")[1];
            Quaternion beforeRotation=Field<Quaternion[]>(world,"movementRotations")[1];
            model.Bodies[1].Velocity=new V2(-1,0);
            world.SetMovementIndicator(0,new V2(.1f,0));world.Render(model,1,0,0);
            var afterAxis=Field<V2[]>(world,"movementAxes")[1];
            float rotation=Vector2.Angle(new Vector2(beforeAxis.X,beforeAxis.Y),new Vector2(afterAxis.X,afterAxis.Y));
            if(AppearanceSettings.ThreeDimensional)
                Check(rotation<=540*ControlSettings.ArrowRotateRatio/10*Time.unscaledDeltaTime+.05f,"fragment_arrow_exceeds_rotation_limit");
            else
            {
                Vector3 expected=Quaternion.Lerp(beforeRotation,
                    Quaternion.FromToRotation(Vector3.right,Vector3.left),ControlSettings.ArrowRotatePercent)*Vector3.right;
                Check((afterAxis-new V2(expected.x,expected.y)).Length<.001f,"ordinary_arrow_disagrees_with_captured_quaternion_lerp");
            }
            // Slot reuse restarts at CreateArrow's identity before ArrowUpdate.
            model.Bodies[1].Generation++;world.Render(model,1,0,0);
            Vector3 freshExpected=AppearanceSettings.ThreeDimensional?Vector3.left:
                Quaternion.Lerp(Quaternion.identity,Quaternion.FromToRotation(Vector3.right,Vector3.left),ControlSettings.ArrowRotatePercent)*Vector3.right;
            Check((Field<V2[]>(world,"movementAxes")[1]-new V2(freshExpected.x,freshExpected.y)).Length<.001f,"reused_fragment_inherits_old_arrow");
            await Capture(prefix+"-cross-feed-direction-stability");
            world.SetMovementIndicator(-1,new V2());
            var input=new GameInput();input.BeginTouch();input.SetTouchDirection(new V2(.6f,.8f),false);input.ReleaseTouch();
            V2 held=input.PresentationDirection;
            Check(held.LengthSquared>0&&(held.Normalized-new V2(.6f,.8f)).Length<.0001f,"release_lost_direction_marker");
            input.QueueSplit();for(int i=0;i<10;i++){var sample=input.PresentationDirection;}
            var command=input.Consume(world.Camera,new V2(125,125));Check(command.Split&&(command.Direction-held).Length<.0001f,"render_sample_consumed_split_or_movement");
            input.BeginTouch();input.ReleaseTouch();Check((input.PresentationDirection-held).Length<.0001f,"centered_stop_lost_latched_direction_marker");
        }
        private void FeedPositions()
        {
            model=World(GameMode.Free,1);observed=0;
            model.Bodies[0]=Cell(0,401,400,125,125);
            model.Bodies[0].Velocity=model.Bodies[0].LastVelocity=new V2(1,0);
            typeof(MatchSimulation).GetMethod("ExecuteFeedPulse",Private).Invoke(model,new object[]{0,new V2(1,0),false,null});
            Check(model.Pellets[0].Active&&model.Bodies[0].Mass==386,"actual_feed_birth_fixture_failed");
            V2 fixedPoint=model.Pellets[0].Position;
            // A resting real feed, then the mother approaches it. Rendering
            // must not displace either its birth frame or subsequent frames.
            model.Pellets[0].Velocity=new V2();
            foreach(float gap in new[]{4f,3f,2f,1f})
            {
                model.Bodies[0].Position=model.Bodies[0].Previous=fixedPoint-new V2(gap,0);
                world.Render(model,1,0,0);int life;V2 drawn;
                Check(world.TryGetFeedPosition(0,out life,out drawn)&&(drawn-fixedPoint).Length<.00001f,"approaching_body_pushed_feed_visual");
                Check(model.Pellets[0].Position.X==fixedPoint.X,"renderer_mutated_feed_physics");
            }
            typeof(MatchSimulation).GetMethod("RebuildFoodGrid",Private).Invoke(model,null);
            typeof(MatchSimulation).GetMethod("EatFood",Private).Invoke(model,null);
            world.Render(model,1,0,0);int removedLife;V2 removedPoint;
            Check(!model.Pellets[0].Active&&model.Bodies[0].Mass==400&&!world.TryGetFeedPosition(0,out removedLife,out removedPoint)&&
                Mesh("SporeBatch").vertexCount==0,"consumed_feed_visual_or_mass_was_retained");
            // Two owned cells feed toward one another using saved opposing
            // directions. Both spores must keep their authored positions.
            model=World(GameMode.Free,1);
            model.Bodies[0]=Cell(0,501,400,120,125);model.Bodies[1]=Cell(0,502,400,130,125);
            model.Bodies[0].LastVelocity=new V2(1,0);model.Bodies[1].LastVelocity=new V2(-1,0);
            typeof(MatchSimulation).GetMethod("ExecuteFeedPulse",Private).Invoke(model,new object[]{0,new V2(),false,null});
            world.Render(model,1,0,0);
            for(int slot=0;slot<2;slot++)
            {int life;V2 drawn;Check(model.Pellets[slot].Active&&world.TryGetFeedPosition(slot,out life,out drawn)&&
                (drawn-model.Pellets[slot].Position).Length<.00001f,"mutual_feed_position_changed_by_rendering");}
            var spores=GameObject.Find("WorldPresentation/SporeBatch").GetComponent<MeshRenderer>();
            var balls=GameObject.Find("WorldPresentation/BodyBatch").GetComponent<MeshRenderer>();
            Check(spores.transform.position.z>balls.transform.position.z,"spores_do_not_occlude_behind_ball_surfaces");
        }
        private async Task MovementThroughUI(BallApplication app)
        {
            var input=Field<GameInput>(app,"input");input.Clear();
            ui.NetworkGameplay(input,()=>typeof(BallApplication).GetMethod("PrepareNetworkSettings",Private).Invoke(app,null),()=>{},false,null);
            ui.UpdateSafeArea();Canvas.ForceUpdateCanvases();await Task.Delay(80);
            var stick=Find<VirtualStick>("StickArea");
            Vector2 open=new Vector2(Screen.width*.2f,Screen.height*.25f);
            var rayHits=new List<RaycastResult>();EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current){position=open},rayHits);
            Check(stick.CanBeginAt(open,701),"exposed_stick_surface_rejected_hits="+string.Join(",",rayHits.ConvertAll(hit=>hit.gameObject.name)));

            var pointer=new PointerEventData(EventSystem.current){pointerId=701,position=open};
            stick.OnPointerDown(pointer);pointer.position=open+new Vector2(75,0);stick.OnDrag(pointer);stick.OnPointerUp(pointer);
            V2 moving=input.Consume(world.Camera,new V2()).Direction;
            Check(moving.LengthSquared>0,"drag_release_did_not_latch_movement");
            int savedSensitivity=ControlSettings.JoystickSensitivity;
            bool savedFixed=ControlSettings.FixedStick;
            try
            {
                foreach(bool fixedWheel in new[]{false,true})
                foreach(int sensitivity in new[]{0,50,100})
                {
                    ControlSettings.FixedStick=fixedWheel;ControlSettings.JoystickSensitivity=sensitivity;
                    input.SetTouchDirection(new V2(1,0),false);input.ReleaseTouch();
                    Vector2 tap=fixedWheel?RectTransformUtility.WorldToScreenPoint(null,stick.Ring.position):open;
                    pointer.position=tap;stick.OnPointerDown(pointer);
                    // Two reference pixels of finger jitter must still be a tap.
                    pointer.position=tap+(Vector2)stick.Ring.TransformVector(new Vector3(stick.Ring.rect.width*2f/138f,0,0));
                    stick.OnDrag(pointer);stick.OnPointerUp(pointer);
                    var stopped=input.SteeringOnlyCommand();
                    Check(stopped.Direction.LengthSquared==0&&!stopped.KeepLastDirection&&stopped.CenteredFeed,
                        "short_tap_did_not_stop_fixed="+fixedWheel+"_sensitivity="+sensitivity);
                }
            }
            finally{ControlSettings.FixedStick=savedFixed;ControlSettings.JoystickSensitivity=savedSensitivity;}
            input.SetTouchDirection(moving,false);input.ReleaseTouch();
            int clicks=0;ui.BindMatchVoice(()=>clicks++);ui.UpdateMatchVoice(MatchVoiceButtonState.Ready,0,false);
            var microphone=Find<Button>("MatchMicrophone");
            pointer.position=RectTransformUtility.WorldToScreenPoint(null,microphone.transform.position);
            Check(!stick.CanBeginAt(pointer.position,701),"microphone_touch_can_steal_stick");
            stick.OnPointerDown(pointer);stick.OnPointerUp(pointer);microphone.onClick.Invoke();
            Check(clicks==1&&(input.Consume(world.Camera,new V2()).Direction-moving).Length<.00001f,"microphone_stopped_movement");
            input.QueueSplit();input.SetFeedPressed(true);input.ClickFeed();
            Find<Button>("设置").onClick.Invoke();Canvas.ForceUpdateCanvases();await Task.Delay(80);
            var command=input.Consume(world.Camera,new V2());
            Check((command.Direction-moving).Length<.00001f&&!command.Split&&!command.Feed&&!command.FeedClick,"settings_cleared_steering_or_kept_actions");
            command=input.SteeringOnlyCommand();
            Check((command.Direction-moving).Length<.00001f&&!command.Split&&!command.Feed&&!command.FeedClick,"settings_heartbeat_stops_movement");
            Check(!stick.CanBeginAt(open,701),"settings_overlay_does_not_block_raw_stick");
            FindFirstObjectByType<SettingsPanel>().Close();Canvas.ForceUpdateCanvases();await Task.Delay(80);
            Check((input.Consume(world.Camera,new V2()).Direction-moving).Length<.00001f,"closing_settings_stopped_movement");
            pointer.position=open;stick.OnPointerDown(pointer);stick.OnPointerUp(pointer);
            Check(input.Consume(world.Camera,new V2()).Direction.LengthSquared==0,"explicit_stick_stop_broken");
            input.BeginTouch();input.SetTouchDirection(new V2(1,0),false);input.ReleaseTouch();input.Clear();
            Check(input.Consume(world.Camera,new V2()).Direction.LengthSquared==0,"lifecycle_clear_does_not_stop");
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
                    string prefix=size.x+"x"+size.y;await Names(prefix);VirusVisualSize();TeamColors();await Capture(prefix+"-ally-only-green-prefix");
                    await Directions(prefix);FeedPositions();await MovementThroughUI(app);await Voice(prefix);
                    ui.OpenNetworkSettings(()=>{});await Task.Delay(100);
                    var settings=FindFirstObjectByType<SettingsPanel>();
                    typeof(SettingsPanel).GetMethod("ShowControls",Private).Invoke(settings,null);
                    var sliders=settings.GetComponentsInChildren<Slider>();
                    Check(sliders.Length==4,"control_preferences_are_not_four_sliders");
                    foreach(var slider in sliders)
                    {
                        float saved=slider.value;var track=(RectTransform)slider.transform;
                        var pointer=new PointerEventData(EventSystem.current){button=PointerEventData.InputButton.Left};
                        pointer.position=RectTransformUtility.WorldToScreenPoint(null,track.TransformPoint(new Vector3(track.rect.xMax,0)));
                        slider.OnPointerDown(pointer);slider.OnPointerUp(pointer);
                        Check(slider.value==slider.maxValue,"slider_pointer_drag_did_not_reach_maximum");
                        pointer.position=RectTransformUtility.WorldToScreenPoint(null,track.TransformPoint(new Vector3(track.rect.xMin,0)));
                        slider.OnPointerDown(pointer);slider.OnPointerUp(pointer);
                        Check(slider.value==slider.minValue,"slider_pointer_drag_did_not_reach_minimum");
                        slider.value=saved;
                    }
                    Check(ControlSettings.JoystickSensitivity==Mathf.RoundToInt(sliders[0].value)&&
                        ControlSettings.JoystickResponseSpeed==Mathf.RoundToInt(sliders[1].value)&&
                        ControlSettings.ArrowTurnSpeed==Mathf.RoundToInt(sliders[2].value)&&
                        AppearanceSettings.MergeAnimationOffset==Mathf.RoundToInt(sliders[3].value),"slider_preferences_not_saved");
                    await Capture(prefix+"-control-settings");
                    typeof(SettingsPanel).GetMethod("ShowAudio",Private).Invoke(settings,null);await Task.Delay(80);
                    var audioSliders=settings.GetComponentsInChildren<Slider>();
                    Check(audioSliders.Length==2,"voice_input_output_sliders_missing");
                    int savedInput=MatchVoiceSettings.InputPercent,savedOutput=MatchVoiceSettings.OutputPercent;
                    try
                    {
                        audioSliders[0].value=175;audioSliders[1].value=190;
                        Check(MatchVoiceSettings.InputPercent==175&&MatchVoiceSettings.OutputPercent==190,"voice_gain_preferences_not_saved");
                        using(var voice=new MatchVoice(ui))
                        {
                            var samples=new float[3200];for(int n=0;n<samples.Length;n++)samples[n]=.1f;
                            var clip=AudioClip.Create("Voice gain test",samples.Length,1,16000,false);
                            typeof(MatchVoice).GetField("playing",Private).SetValue(voice,clip);
                            typeof(MatchVoice).GetField("playingSamples",Private).SetValue(voice,samples);
                            typeof(MatchVoice).GetMethod("ApplyPlaybackVolume",Private).Invoke(voice,null);
                            var read=new float[samples.Length];clip.GetData(read,0);
                            Check(Mathf.Abs(read[100]-.19f)<.001f,"voice_output_gain_not_applied_to_clip");
                            audioSliders[1].value=0;
                            typeof(MatchVoice).GetMethod("ApplyPlaybackVolume",Private).Invoke(voice,null);clip.GetData(read,0);
                            Check(read[100]==0,"voice_live_output_mute_failed");
                        }
                        using(var effects=new GameplayAudio())
                        {
                            GameplayAudio.SuppressForVoice(true);
                            Check(Field<AudioSource>(effects,"feedSource").mute,"recording_does_not_suppress_game_speaker");
                            GameplayAudio.SuppressForVoice(false);
                            Check(!Field<AudioSource>(effects,"feedSource").mute,"game_speaker_not_restored");
                        }
                    }
                    finally
                    {
                        GameplayAudio.SuppressForVoice(false);
                        MatchVoiceSettings.InputPercent=savedInput;MatchVoiceSettings.OutputPercent=savedOutput;
                        audioSliders[0].value=savedInput;audioSliders[1].value=savedOutput;
                    }
                    await Capture(prefix+"-voice-audio-settings");settings.Close();await Task.Delay(80);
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
