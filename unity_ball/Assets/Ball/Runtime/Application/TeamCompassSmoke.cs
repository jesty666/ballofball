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
    public sealed class TeamCompassSmoke : MonoBehaviour
    {
        [Serializable] private sealed class Report
        {
            public bool passed;public string failure;
            public string scope="Actual Unity HUD/world presentation at two aspects, local fixture. Wire/AOI correctness is tested separately by TeamCompassChecks; this does not claim Android or public-network performance.";
            public string[] checks,screenshots;public int runtimeErrors;
            public int motionFrames;public float maximumMarkerStep;
        }
        private const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
        private ScreenUI ui;private WorldRenderer renderer;private MatchSimulation model;
        private IMatchReadModel displayModel;private NetworkPresentation presentation;private bool manualFrames;
        private int motionFrames;private float maximumMarkerStep;
        private readonly List<string> checks=new List<string>(),screenshots=new List<string>(),errors=new List<string>();
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(Array.IndexOf(Environment.GetCommandLineArgs(),"-ballTeamCompassSmoke")<0)return;
            Application.runInBackground=true;new GameObject("TeamCompassSmoke").AddComponent<TeamCompassSmoke>();
        }
        private static T Field<T>(object target,string name)=> (T)target.GetType().GetField(name,Fields).GetValue(target);
        private static void Require(bool value,string message) {if(!value)throw new InvalidOperationException(message);}
        private void Log(string message,string stack,LogType type)
        {if(type==LogType.Error||type==LogType.Exception||type==LogType.Assert)errors.Add(message);}
        private void Draw()
        {
            var read=displayModel??model;
            ui.UpdateSafeArea();renderer.Render(read,1,1f/120,0,null,presentation);
            var network=read as ReplicatedScene;if(network!=null)ui.UpdateHud(network,60);else ui.UpdateHud(model,60,0);
            ui.UpdateTeammateDirections(read,renderer,0);Canvas.ForceUpdateCanvases();
        }
        private void Update() {if(!manualFrames&&model!=null&&renderer!=null&&ui!=null)Draw();}
        private RectTransform Direction(int owner)
        {
            var directions=Field<Array>(ui,"teamDirections");
            if(directions==null)return null;
            foreach(var item in directions)
                if((int)item.GetType().GetField("Owner").GetValue(item)==owner)return (RectTransform)item.GetType().GetField("Root").GetValue(item);
            return null;
        }
        private static void Place(MatchSimulation sim,int owner,V2 point,int fragment=0,float mass=100)
        {
            int id=owner*16+fragment;sim.Bodies[id]=new Body {Active=true,Owner=owner,ExternalId=id,Mass=mass,Generation=id+1,Position=point,Previous=point};
        }
        private RectTransform[] Visible()
        {
            var root=Field<GameObject>(ui,"root");var found=new List<RectTransform>();
            foreach(var graphic in root.GetComponentsInChildren<TeamDirectionGraphic>())found.Add((RectTransform)graphic.transform.parent);
            return found.ToArray();
        }
        private void Validate(int expected)
        {
            var visible=Visible();Require(visible.Length==expected,"wrong_visible_direction_count_"+visible.Length+"_expected_"+expected);
            var page=Field<RectTransform>(ui,"page");var corners=new Vector3[4];
            foreach(var item in visible)
            {
                item.GetWorldCorners(corners);
                foreach(var corner in corners)
                {
                    Vector2 local=page.InverseTransformPoint(corner);
                    Require(page.rect.Contains(local),"direction_outside_safe_area");
                }
                var text=item.GetComponentInChildren<Text>();Require(text!=null&&!string.IsNullOrEmpty(text.text)&&!text.raycastTarget,"missing_or_intercepting_name");
                var arrow=item.GetComponentInChildren<TeamDirectionGraphic>();Require(!arrow.raycastTarget&&arrow.color.g>.95f,"arrow_not_green_or_intercepting_input");
                var read=displayModel??model;
                int owner=-1;for(int candidate=1;candidate<read.Config.Players;candidate++)if(Direction(candidate)==item)owner=candidate;
                V2 position;
                Require(owner>=1&&renderer.TryGetCompassPlayer(read,owner,out position),"missing_stable_owner_binding");
                renderer.TryGetCompassPlayer(read,owner,out position);
                Vector2 origin,target;
                RectTransformUtility.ScreenPointToLocalPointInRectangle(page,renderer.Camera.pixelRect.center,null,out origin);
                Vector3 pixel=renderer.Camera.WorldToScreenPoint(new Vector3(position.X,position.Y,0));
                RectTransformUtility.ScreenPointToLocalPointInRectangle(page,pixel,null,out target);
                Vector2 bearing=(target-origin).normalized,placed=(item.anchoredPosition-origin).normalized;
                Require(Vector2.Dot(bearing,placed)>.99999f,"arrow_position_on_wrong_bearing_or_side");
                Require(Vector2.Dot(bearing,(Vector2)arrow.transform.right)>.99999f,"arrow_rotation_on_wrong_bearing");
                Require(text.text==PlayerIdentity.Name(owner),"name_belongs_to_another_owner");
                float edgeGap=Mathf.Min(page.rect.width*.5f-Mathf.Abs(item.anchoredPosition.x),page.rect.height*.5f-Mathf.Abs(item.anchoredPosition.y));
                Require(edgeGap<=23.1f,"arrow_has_large_edge_gap");
                var name=(RectTransform)text.transform.parent;
                Vector2 half=page.rect.size*.5f,point=item.anchoredPosition;
                Vector2 expectedName=point+new Vector2(0,point.y< -half.y+80?32:-32);
                expectedName.x=Mathf.Clamp(expectedName.x,-half.x+name.rect.width*.5f+7,half.x-name.rect.width*.5f-7);
                expectedName.y=Mathf.Clamp(expectedName.y,-half.y+21,half.y-21);
                Require((name.anchoredPosition+point-expectedName).sqrMagnitude<.0001f,"name_avoids_or_stacks_away_from_own_arrow");
                Require(!RectTransformUtility.RectangleContainsScreenPoint((RectTransform)text.transform.parent,arrow.transform.position,null),"name_covers_own_pointer_center");
                ((RectTransform)text.transform.parent).GetWorldCorners(corners);
                foreach(var corner in corners)Require(page.rect.Contains(page.InverseTransformPoint(corner)),"name_outside_safe_area");
                var vertices=text.cachedTextGenerator.verts;
                for(int vertex=0;vertex<vertices.Count-4;vertex++)
                {
                    Vector3 world=text.transform.TransformPoint(vertices[vertex].position/text.pixelsPerUnit);
                    Vector2 local=page.InverseTransformPoint(world);
                    Require(page.rect.Contains(local),"actual_name_glyph_outside_safe_area");
                }
            }
        }
        private void HudMessages()
        {
            var status=Field<Text>(ui,"networkHudStatus");
            ui.NetworkHudMessage("大厅连接暂时波动",ScreenUI.NetworkHudSource.Presence);
            Require(status.text=="大厅连接暂时波动","lobby_notice_missing");
            for(int second=0;second<12;second++)
            {
                ui.TickNetworkHudMessage(1);
                ui.NetworkHudMessage("大厅连接暂时波动",ScreenUI.NetworkHudSource.Presence);
            }
            Require(status.text=="","repeated_heartbeat_keeps_notice_visible");
            ui.ClearNetworkHudMessage(ScreenUI.NetworkHudSource.Presence);
            ui.NetworkHudMessage("大厅连接暂时波动",ScreenUI.NetworkHudSource.Presence);
            Require(status.text!="","new_outage_after_recovery_suppressed");
            ui.ClearNetworkHudMessage(ScreenUI.NetworkHudSource.Presence);
            Require(status.text=="","recovery_does_not_clear_own_notice");
            ui.NetworkHudMessage("连接中断，正在重连…",ScreenUI.NetworkHudSource.Recovery,true);
            ui.NetworkHudMessage("大厅连接暂时波动",ScreenUI.NetworkHudSource.Presence);
            ui.ClearNetworkHudMessage(ScreenUI.NetworkHudSource.Presence);
            ui.TickNetworkHudMessage(30);
            Require(status.text=="连接中断，正在重连…","heartbeat_overwrote_or_cleared_actual_reconnect");
            ui.NetworkHudMessage("连接已恢复",ScreenUI.NetworkHudSource.Recovery);
            float timeScale=Time.timeScale;
            try
            {
                Time.timeScale=0;ui.OpenNetworkSettings(()=>{});
                ui.TickNetworkHudMessage(4.1f);
                Require(status.text=="","restored_notice_sticks_while_settings_open_or_paused");
                Require(ui.CloseTopModal(),"settings_did_not_close");
            }
            finally {Time.timeScale=timeScale;}
            ui.NetworkHudMessage("旧对局错误",ScreenUI.NetworkHudSource.Synchronization);
            ui.NetworkGameplay(new GameInput(),()=>{},()=>{},false,null);
            status=Field<Text>(ui,"networkHudStatus");Require(status.text=="","stale_notice_leaked_to_new_page");
            ui.NetworkHudMessage("旧对局错误",ScreenUI.NetworkHudSource.Synchronization);
            Require(status.text=="旧对局错误","new_page_inherited_old_error_suppression");
            ui.ClearNetworkHudMessage(ScreenUI.NetworkHudSource.Synchronization);
            ui.NetworkHudMessage("本次操作未成功");ui.TickNetworkHudMessage(4.1f);
            ui.NetworkHudMessage("本次操作未成功");
            Require(status.text=="本次操作未成功","explicit_user_retry_notice_suppressed_as_background_duplicate");
            ui.ClearNetworkHudMessage(ScreenUI.NetworkHudSource.Notice);
            checks.Add("hud_outages_expire_without_heartbeat_refresh_clear_on_recovery_settings_unscaled_time_and_page_reset_actual_reconnect_remains_visible");
        }
        private async Task Capture(string folder,string name)
        {
            Draw();await Task.Delay(150);Draw();string path=Path.Combine(folder,name+".png");ScreenCapture.CaptureScreenshot(path);
            await Task.Delay(250);Require(File.Exists(path),"screenshot_missing");screenshots.Add(path);
        }
        private async Task Motion(string folder)
        {
            manualFrames=true;RectTransform tracked=null;Vector2 previous=default;
            for(int frame=0;frame<720;frame++)
            {
                float angle=frame*Mathf.PI/360;
                for(int owner=1;owner<=4;owner++)
                {
                    float a=angle+owner*.035f;
                    V2 center=new V2(125+100*Mathf.Cos(a),125+100*Mathf.Sin(a));
                    if(owner==1&&frame%120<30)center=new V2(130,125);
                    Place(model,owner,center);
                    if(owner==2)
                    {
                        Place(model,owner,new V2(center.X-4,center.Y),0,frame%2==0?100:100.001f);
                        Place(model,owner,new V2(center.X+4,center.Y),1,frame%2==0?100.001f:100);
                    }
                }
                Draw();Validate(frame%120<30?3:4);
                RectTransform marker=Direction(2);Require(marker!=null&&marker.gameObject.activeSelf,"tracked_owner_missing_during_motion");
                if(tracked!=null)
                {
                    Require(marker==tracked,"marker_rebound_to_different_teammate_when_neighbor_hidden");
                    float step=(marker.anchoredPosition-previous).magnitude;
                    maximumMarkerStep=Mathf.Max(maximumMarkerStep,step);
                    Require(step<32,"marker_jumped_with_hud_overlap_or_mass_leader_switch_"+step);
                }
                tracked=marker;previous=marker.anchoredPosition;motionFrames++;
                if(frame==140||frame==400)await Capture(folder,"motion-"+frame);
                await Task.Yield();
            }
            checks.Add("720_rendered_motion_samples_correct_ray_rotation_no_opposite_side_jumps_owner_binding_stable_across_neighbor_visibility_and_720_mass_leader_switches");
            // Offset safe-area origin: every placed point must remain on the
            // positive camera-to-target ray, independently of which edge it hits.
            var edges=new Rect(-770,-440,1570,880);var origin=new Vector2(35,-7);
            for(int degrees=0;degrees<360;degrees++)
            {
                var bearing=new Vector2(Mathf.Cos(degrees*Mathf.Deg2Rad),Mathf.Sin(degrees*Mathf.Deg2Rad));
                var point=ScreenUI.CompassRayPoint(origin,bearing,edges);
                Require(Vector2.Dot((point-origin).normalized,bearing)>.99999f&&
                    point.x>=edges.xMin-.01f&&point.x<=edges.xMax+.01f&&point.y>=edges.yMin-.01f&&point.y<=edges.yMax+.01f,"asymmetric_safe_area_reversed_ray");
            }
            checks.Add("360_bearings_offset_camera_and_safe_area_origins");manualFrames=false;
        }
        private async Task NetworkMotion(string folder,string wireFolder)
        {
            if(string.IsNullOrEmpty(wireFolder))return;
            string[] files=Directory.GetFiles(wireFolder,"*.bin");Array.Sort(files,StringComparer.Ordinal);
            Require(files.Length==126,"network_motion_fixture_missing");
            manualFrames=true;var scene=new ReplicatedScene {AllowTeamLocations=true};
            scene.Apply(Envelope.Parser.ParseFrom(File.ReadAllBytes(files[0])));
            displayModel=scene;presentation=new NetworkPresentation();presentation.Capture(scene,0);
            PlayerIdentity.SetNetworkNames(scene.Names);renderer.Dispose();renderer=new WorldRenderer();
            int next=1;Vector2 prior=default;bool havePrior=false;
            for(int frame=1;frame<=600;frame++)
            {
                double now=frame/120d;
                while(next<files.Length&&next*.04+new[]{0,.025,.005,.02,.01}[next%5]<=now)
                {scene.Apply(Envelope.Parser.ParseFrom(File.ReadAllBytes(files[next])));presentation.Capture(scene,next*.04+new[]{0,.025,.005,.02,.01}[next%5]);next++;}
                presentation.Advance(now);Draw();Validate(4);
                var marker=Direction(1);Require(marker!=null&&marker.gameObject.activeSelf,"network_arrow_missing_between_packets");
                if(havePrior)Require((marker.anchoredPosition-prior).magnitude<2,"network_arrow_stepped_at_packet_arrival");
                prior=marker.anchoredPosition;havePrior=true;motionFrames++;
                if(frame==300)await Capture(folder,"network-jitter-motion");
                await Task.Yield();
            }
            checks.Add("600_actual_unity_hud_samples_real_server_wire_canonical_decode_and_shared_network_jitter_playhead_no_packet_arrival_steps");
            displayModel=null;presentation=null;manualFrames=false;
        }
        private async void Start()
        {
            string[] args=Environment.GetCommandLineArgs();int arg=Array.IndexOf(args,"-ballTeamCompassOutput");
            string folder=arg>=0?args[arg+1]:Path.Combine(Application.persistentDataPath,"team-compass-smoke");Directory.CreateDirectory(folder);
            var report=new Report();BallApplication app=null;GameObject previousUI=null,previousWorld=null;
            bool enabled=false,uiActive=false,worldActive=false;string[] names=null;
            Application.logMessageReceived+=Log;
            try
            {
                await Task.Delay(500);app=FindFirstObjectByType<BallApplication>();Require(app!=null,"application_missing");enabled=app.enabled;app.enabled=false;
                previousUI=Field<GameObject>(Field<ScreenUI>(app,"ui"),"root");uiActive=previousUI.activeSelf;previousUI.SetActive(false);
                var prior=Field<WorldRenderer>(app,"worldRenderer");if(prior!=null){previousWorld=Field<GameObject>(prior,"root");worldActive=previousWorld.activeSelf;previousWorld.SetActive(false);}
                names=(string[])typeof(PlayerIdentity).GetField("networkNames",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
                string[] standardNames={"我自己","西边的队友","东边的队友","南边的队友","北边的队友","敌人"};
                PlayerIdentity.SetNetworkNames(standardNames);
                model=new MatchSimulation(new MatchConfig(GameMode.Teams,duration:720,players:6,foodCount:0,teamIds:new[]{1,1,1,1,1,2}));
                Array.Clear(model.Bodies,0,model.Bodies.Length);Array.Clear(model.Pellets,0,model.Pellets.Length);Array.Clear(model.VirusActive,0,model.VirusActive.Length);
                for(int owner=0;owner<6;owner++)model.PlayerMass[owner]=100;
                Place(model,0,new V2(125,125));Place(model,1,new V2(2,125));Place(model,2,new V2(248,125));
                Place(model,3,new V2(125,2));Place(model,4,new V2(125,248));Place(model,5,new V2(248,248));
                ui=new ScreenUI();ui.NetworkGameplay(new GameInput(),()=>{},()=>{},false,null);ui.NetworkLatency(32,true,true,true);renderer=new WorldRenderer();
                foreach(var size in new[]{new Vector2Int(1600,900),new Vector2Int(2400,1080)})
                {
                    Screen.SetResolution(size.x,size.y,FullScreenMode.Windowed);await Task.Delay(300);Draw();Validate(4);
                    await Capture(folder,"four-directions-"+size.x);
                    Place(model,1,new V2(2,247));Place(model,2,new V2(3,248));Place(model,3,new V2(2,246));Place(model,4,new V2(3,247));Draw();Validate(4);
                    await Capture(folder,"clustered-directions-"+size.x);
                    Place(model,1,new V2(247,2));Place(model,2,new V2(248,3));Place(model,3,new V2(247,3));Place(model,4,new V2(248,2));Draw();Validate(4);
                    await Capture(folder,"bottom-corner-directions-"+size.x);
                    string[] longNames=new string[6];for(int owner=0;owner<6;owner++)longNames[owner]="队友名字十二字甲乙丙丁"+owner;
                    PlayerIdentity.SetNetworkNames(longNames);
                    Place(model,1,new V2(2,247));Place(model,2,new V2(3,248));Place(model,3,new V2(2,246));Place(model,4,new V2(3,247));Draw();Validate(4);
                    await Capture(folder,"long-names-"+size.x);PlayerIdentity.SetNetworkNames(standardNames);
                    Place(model,1,new V2(2,125));Place(model,2,new V2(248,125));Place(model,3,new V2(125,2));Place(model,4,new V2(125,248));
                }
                checks.Add("four_green_arrows_close_to_edges_names_inside_safe_area_two_aspects_top_and_bottom_clusters_labels_follow_own_arrows_allowing_overlap");
                // Same bearing must produce overlapping pointers and names;
                // removing a neighbor cannot rearrange the remaining labels.
                for(int owner=1;owner<=4;owner++)Place(model,owner,new V2(2,247));
                Draw();Validate(4);
                var fixedName=(RectTransform)Direction(4).GetComponentInChildren<Text>().transform.parent;
                Vector3 labelPosition=fixedName.position;
                Require((fixedName.position-Direction(1).GetComponentInChildren<Text>().transform.parent.position).sqrMagnitude<.01f,"same_bearing_names_stacked");
                Place(model,1,new V2(130,125));Draw();Validate(3);
                Require((fixedName.position-labelPosition).sqrMagnitude<.01f,"neighbor_visibility_rearranges_name");
                checks.Add("same_bearing_arrows_and_names_overlap_neighbor_visibility_does_not_rearrange_labels");
                HudMessages();
                await Motion(folder);
                model.Bodies[33].Active=false;
                Place(model,1,new V2(2,125));Place(model,2,new V2(248,125));Place(model,3,new V2(125,2));Place(model,4,new V2(125,248));
                Draw();var before=Visible()[0].GetComponentInChildren<TeamDirectionGraphic>().transform.rotation;
                Place(model,1,new V2(2,230));Draw();var after=Visible()[0].GetComponentInChildren<TeamDirectionGraphic>().transform.rotation;
                Require(Quaternion.Angle(before,after)>10,"direction_did_not_follow_motion");checks.Add("actual_arrow_rotation_follows_teammate_motion");
                before=Visible()[1].GetComponentInChildren<TeamDirectionGraphic>().transform.rotation;
                Place(model,0,new V2(125,185));for(int frame=0;frame<30;frame++)Draw();
                after=Visible()[1].GetComponentInChildren<TeamDirectionGraphic>().transform.rotation;
                Require(Quaternion.Angle(before,after)>10,"direction_did_not_follow_camera");
                Place(model,0,new V2(125,125));for(int frame=0;frame<30;frame++)Draw();checks.Add("camera_motion_updates_arrow_bearing");
                Place(model,1,new V2(130,125),1,25);Draw();Validate(3);checks.Add("any_visible_fragment_hides_owners_arrow");
                model.Bodies[16].Active=model.Bodies[17].Active=false;Draw();Validate(3);checks.Add("dead_owner_hidden_enemy_self_excluded");
                var free=new MatchSimulation(new MatchConfig(GameMode.Free,players:6,foodCount:0));
                Array.Clear(free.Bodies,0,free.Bodies.Length);Array.Clear(free.Pellets,0,free.Pellets.Length);Array.Clear(free.VirusActive,0,free.VirusActive.Length);
                Place(free,0,new V2(125,125));Place(free,1,new V2(2,125));Place(free,2,new V2(248,125));Place(free,5,new V2(248,248));
                displayModel=free;PlayerIdentity.SetMutualSlots(new[]{1,2,5});
                PlayerIdentity.SetNetworkNames(new[]{"我自己","月亮","草莓","路人","路人","哈塔"});
                for(int frame=0;frame<30;frame++)Draw();Validate(3);checks.Add("free_mutual_friends_edge_directions");
                await Capture(folder,"free-mutual-friends");
                Place(free,1,new V2(130,125));Draw();Validate(2);checks.Add("visible_free_friend_hides_indicator");
                PlayerIdentity.SetMutualSlots(null);Draw();Validate(0);checks.Add("free_nonmutual_clears_arrows");
                int socialWireArg=Array.IndexOf(args,"-ballSocialCameraFixtures");
                if(socialWireArg>=0)
                {
                    string fixtures=args[socialWireArg+1];
                    var friendScene=new ReplicatedScene{AllowFriendLocations=true};
                    friendScene.Apply(Envelope.Parser.ParseFrom(File.ReadAllBytes(Path.Combine(fixtures,"friend.bin"))));
                    displayModel=friendScene;presentation=new NetworkPresentation();presentation.Capture(friendScene,0);presentation.Advance(.1);
                    PlayerIdentity.SetMutualSlots(new[]{1});PlayerIdentity.SetNetworkNames(friendScene.Names);
                    for(int frame=0;frame<30;frame++)Draw();Validate(1);await Capture(folder,"free-mutual-network");
                    Require(!friendScene.Bodies[16].Active,"friend_location_created_physics_body");checks.Add("actual_server_friend_wire_shared_playhead_hud_no_fake_body");
                    var watchScene=new ReplicatedScene{AllowSpectatorCamera=true};
                    watchScene.Apply(Envelope.Parser.ParseFrom(File.ReadAllBytes(Path.Combine(fixtures,"watch.bin"))));
                    // Match entry constructs a fresh renderer; independent fixture
                    // worlds cannot share a static-food version/cache identity.
                    renderer.Dispose();renderer=new WorldRenderer();
                    displayModel=watchScene;presentation=null;PlayerIdentity.SetMutualSlots(null);PlayerIdentity.SetNetworkNames(watchScene.Names);
                    ui.NetworkGameplay(new GameInput(),()=>{},()=>{},true,null);
                    for(int frame=0;frame<180;frame++)Draw();Validate(0);
                    var food=watchScene.Pellets[0];var pixel=renderer.Camera.WorldToViewportPoint(new Vector3(food.Position.X,food.Position.Y,0));
                    await Capture(folder,"watch-wide-camera");
                    Require(food.Active&&pixel.x>0&&pixel.x<1&&pixel.y>0&&pixel.y<1&&Field<Mesh>(renderer,"foodMesh").vertexCount>0,
                        "watched_wide_camera_edge_food_clipped active="+food.Active+" viewport="+pixel+" camera="+renderer.Camera.orthographicSize+" vertices="+Field<Mesh>(renderer,"foodMesh").vertexCount);
                    checks.Add("actual_watched_large_ball_renderer_edge_food_subscribed_and_visible");
                }
                renderer.Dispose();renderer=new WorldRenderer();
                displayModel=null;presentation=null;PlayerIdentity.SetNetworkNames(standardNames);
                ui.NetworkGameplay(new GameInput(),()=>{},()=>{},false,null);Draw();Validate(3);checks.Add("page_recreation_rebuilds_without_old_arrows");
                int wireArg=Array.IndexOf(args,"-ballTeamCompassWire");await NetworkMotion(folder,wireArg>=0?args[wireArg+1]:null);
                Require(errors.Count==0,"runtime_errors");report.passed=true;
            }
            catch(Exception error){report.failure=error.ToString();}
            finally
            {
                model=null;displayModel=null;ui?.Dispose();renderer?.Dispose();ui=null;renderer=null;
                PlayerIdentity.SetNetworkNames(names);TeamPresentation.Bind(null);
                if(previousUI!=null)previousUI.SetActive(uiActive);if(previousWorld!=null)previousWorld.SetActive(worldActive);if(app!=null)app.enabled=enabled;
                report.checks=checks.ToArray();report.screenshots=screenshots.ToArray();report.runtimeErrors=errors.Count;
                report.motionFrames=motionFrames;report.maximumMarkerStep=maximumMarkerStep;
                Application.logMessageReceived-=Log;File.WriteAllText(Path.Combine(folder,"report.json"),JsonUtility.ToJson(report,true));
                Debug.Log("BALL_TEAM_COMPASS_SMOKE "+(report.passed?"PASS":"FAIL "+report.failure));Application.Quit(report.passed?0:1);
            }
        }
    }
}
#endif
