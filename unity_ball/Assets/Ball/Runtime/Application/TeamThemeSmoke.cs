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
    // Local presentation fixture only: no business client or packets. Restore
    // the personal-team-skin preference after exercising actual UI/rendering.
    public sealed class TeamThemeSmoke : MonoBehaviour
    {
        [Serializable] private sealed class ThemeRow { public int team,skinId,members; public string name,prefix; }
        [Serializable] private sealed class Report
        {
            public bool passed,cleanupPassed;
            public string failure,platform,unityVersion;
            public string scope="Opt-in real Unity mesh/atlas/HUD rendering from a local 40-slot fixture. Overview shows eight visible team representatives; hidden members remain in the HUD roster. No API, network/session agreement, gameplay simulation, OS lifecycle, device or performance acceptance.";
            public int teamOwnersChecked,freeOwnersChecked,nameSkinOverrides,glyphsChecked,greenVertices,whiteVertices,runtimeErrors;
            public float maximumAdvanceCenterError;
            public ThemeRow[] themes;
            public string[] checks,screenshots;
        }
        private const BindingFlags InstancePrivate=BindingFlags.Instance|BindingFlags.NonPublic;
        private const BindingFlags StaticPrivate=BindingFlags.Static|BindingFlags.NonPublic;
        private readonly Report report=new Report();
        private readonly List<string> checks=new List<string>(),screenshots=new List<string>();
        private readonly List<string> runtimeErrors=new List<string>();
        private ScreenUI ui;
        private WorldRenderer renderer;
        private GameObject fixtureUI,fixtureWorld;
        private string folder;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(Array.IndexOf(Environment.GetCommandLineArgs(),"-ballTeamThemeSmoke")<0)return;
            Application.runInBackground=true;
            new GameObject("TeamThemeSmoke").AddComponent<TeamThemeSmoke>();
        }
        private static string Argument(string name,string fallback)
        {
            var args=Environment.GetCommandLineArgs();int index=Array.IndexOf(args,name);
            return index>=0&&index+1<args.Length?args[index+1]:fallback;
        }
        private static void Require(bool value,string message) {if(!value)throw new InvalidOperationException(message);}
        private static FieldInfo StaticField(string name)
        {
            var field=typeof(PlayerIdentity).GetField(name,StaticPrivate);
            Require(field!=null,"missing_identity_field_"+name);return field;
        }
        private static T Private<T>(object target,string name)
        {
            var field=target.GetType().GetField(name,InstancePrivate);
            Require(field!=null,"missing_private_field_"+name);return (T)field.GetValue(target);
        }
        private int PresentedSkin(IMatchReadModel model,int owner)
        {
            var method=typeof(WorldRenderer).GetMethod("PresentedSkinId",StaticPrivate);
            Require(method!=null,"missing_presented_skin_selector");return (int)method.Invoke(null,new object[]{model,owner});
        }
        private void OnLog(string condition,string trace,LogType type)
        {if(type==LogType.Error||type==LogType.Exception||type==LogType.Assert)runtimeErrors.Add(condition);}
        private bool Cleanup(Action action)
        {
            try{action();return true;}
            catch(Exception error){report.passed=false;report.failure=(report.failure??"")+"\ncleanup: "+error;return false;}
        }
        private static string[] Names()
        {
            var names=new string[40];string[] keys={"西瓜","塔坦","熊猫","足球","草莓"};
            for(int owner=0;owner<names.Length;owner++)names[owner]=keys[owner%keys.Length]+"[原名]"+owner.ToString("00");
            return names;
        }
        private static MatchSimulation Model(GameMode mode)
        {
            var model=new MatchSimulation(new MatchConfig(mode,players:40,foodCount:0,playerStartMass:300,uniformStartMass:true));
            Array.Clear(model.Bodies,0,model.Bodies.Length);Array.Clear(model.VirusActive,0,model.VirusActive.Length);
            Array.Clear(model.Pellets,0,model.Pellets.Length);
            for(int owner=0;owner<40;owner++)model.PlayerMass[owner]=300;
            for(int team=0;team<model.TeamMass.Length;team++)model.TeamMass[team]=1500;
            return model;
        }
        private static void SetBody(MatchSimulation model,int owner,V2 point)
        {
            int index=owner*MatchConfig.MaxFragments;
            model.Bodies[index]=new Body {Active=true,Owner=owner,ExternalId=index,Generation=1,Mass=300,Position=point,Previous=point};
        }
        private static void Isolate(MatchSimulation model,int owner)
        {Array.Clear(model.Bodies,0,model.Bodies.Length);SetBody(model,owner,new V2(125,125));}

        private void VerifyAtlas(IMatchReadModel model,int owner,int expected)
        {
            Require(PresentedSkin(model,owner)==expected,"wrong_presented_skin_"+owner);
            OfficialSkinCatalog.Skin skin;
            Require(OfficialSkinCatalog.TryGet(expected,out skin),"unavailable_fixture_skin_"+expected);
            var mesh=Private<Mesh>(renderer,"officialSkinMesh");
            Require(renderer.VisibleSkinBodies==1&&mesh.vertexCount>3,"actual_skin_geometry_missing_"+owner);
            var materials=Private<Material[]>(renderer,"skinMaterials");
            Require(materials[skin.page]!=null&&materials[skin.page].mainTexture==OfficialSkinCatalog.Atlas(skin.page)&&
                materials[skin.page].shader.name=="Ball/Textured","actual_atlas_material_mismatch_"+owner);
            for(int page=0;page<mesh.subMeshCount;page++)
                Require((mesh.GetTriangles(page).Length>0)==(page==skin.page),"wrong_skin_atlas_submesh_"+owner);
            Ball.Network.NetworkPresentation.BodyPresentationSample sample;float radius;
            Require(renderer.TryGetBodyVisual(owner*MatchConfig.MaxFragments,out sample,out radius)&&radius>0,"skin_body_not_visible");
            var vertices=mesh.vertices;var uv=mesh.uv;
            Require(uv.Length==vertices.Length,"skin_uv_count");
            for(int i=0;i<vertices.Length;i++)
            {
                var expectedUV=new Vector2(skin.u+((vertices[i].x-sample.Position.X)/(radius*2)+.5f)*skin.width,
                    skin.v+((vertices[i].y-sample.Position.Y)/(radius*2)+.5f)*skin.height);
                Require((uv[i]-expectedUV).sqrMagnitude<.000001f,"actual_skin_uv_mismatch_"+owner);
            }
        }
        private static bool SameColor(Color actual,Color expected)
        {return Mathf.Abs(actual.r-expected.r)<.002f&&Mathf.Abs(actual.g-expected.g)<.002f&&Mathf.Abs(actual.b-expected.b)<.002f&&Mathf.Abs(actual.a-expected.a)<.002f;}
        private MatchSimulation fontStressModel;
        private void Update()
        {if(fontStressModel!=null&&renderer!=null)renderer.Render(fontStressModel,1,Time.unscaledDeltaTime,0);}
        private async Task VerifyNameAtlasRetention(MatchSimulation model,string raw)
        {
            Isolate(model,0);fontStressModel=model;
            var font=Private<Font>(renderer,"nameFont");int rebuilt=0;
            Action<Font> changed=value=>{if(value==font)rebuilt++;};Font.textureRebuilt+=changed;
            try
            {
                for(int pass=0;pass<10;pass++)
                {
                    // Keep the same player nickname across real player
                    // frames, then make shared UI glyphs grow/repack its atlas.
                    await Task.Delay(65);renderer.Render(model,1,.04f,0);
                    char[] pressure=new char[384];for(int i=0;i<pressure.Length;i++)pressure[i]=(char)(0x4e00+(pass*384+i)%3500);
                    font.RequestCharactersInTexture(new string(pressure),30+pass*7,FontStyle.Normal);
                    VerifyName(model,0,raw,TeamPresentation.Prefix(model.Team(0)));
                    renderer.Render(model,1,.04f,0);
                    VerifyName(model,0,raw,TeamPresentation.Prefix(model.Team(0)));
                }
                Require(rebuilt>0,"font_stress_did_not_rebuild_native_atlas");
                checks.Add("unchanged_name_retained_across_actual_shared_font_atlas_rebuilds_"+rebuilt+"_immediate_uv_repair");
            }
            finally {fontStressModel=null;Font.textureRebuilt-=changed;}
        }
        private void VerifyName(IMatchReadModel model,int owner,string raw,string prefix)
        {
            string expected=prefix+raw;
            Require(PlayerIdentity.Name(owner)==raw,"raw_nickname_mutated_"+owner);
            Require(Private<string[]>(renderer,"nameText")[owner*MatchConfig.MaxFragments]==expected,"rendered_name_not_literal_"+owner);
            var mesh=Private<Mesh>(renderer,"nameMesh");var font=Private<Font>(renderer,"nameFont");
            var vertices=mesh.vertices;var colors=mesh.colors;var uv=mesh.uv;
            Require(vertices.Length==expected.Length*4&&colors.Length==vertices.Length&&uv.Length==vertices.Length,
                "missing_or_extra_name_glyph_"+owner);
            Ball.Network.NetworkPresentation.BodyPresentationSample sample;float radius;
            Require(renderer.TryGetBodyVisual(owner*MatchConfig.MaxFragments,out sample,out radius),"name_body_not_visible");
            float scale=0,totalAdvance=0;
            for(int i=0;i<expected.Length;i++)
            {
                CharacterInfo glyph;
                Require(font.GetCharacterInfo(expected[i],out glyph,64,FontStyle.Normal),"font_missing_literal_glyph_"+(int)expected[i]);
                if(scale==0&&glyph.maxX!=glyph.minX)scale=(vertices[i*4+1].x-vertices[i*4].x)/(glyph.maxX-glyph.minX);
                totalAdvance+=glyph.advance;
                Color expectedColor=i<prefix.Length?new Color(.40f,1f,.30f):Color.white;
                for(int q=0;q<4;q++)Require(SameColor(colors[i*4+q],expectedColor),"glyph_color_boundary_"+owner+"_"+i);
                Require((uv[i*4]-glyph.uvBottomLeft).sqrMagnitude<.000001f&&
                    (uv[i*4+1]-glyph.uvBottomRight).sqrMagnitude<.000001f&&
                    (uv[i*4+2]-glyph.uvTopRight).sqrMagnitude<.000001f&&
                    (uv[i*4+3]-glyph.uvTopLeft).sqrMagnitude<.000001f,"literal_glyph_atlas_mismatch");
                report.glyphsChecked++;
                if(i<prefix.Length)report.greenVertices+=4;else report.whiteVertices+=4;
            }
            Require(scale>0,"invalid_name_scale");
            CharacterInfo first;font.GetCharacterInfo(expected[0],out first,64,FontStyle.Normal);
            float origin=vertices[0].x-first.minX*scale;
            float error=Mathf.Abs(origin+totalAdvance*scale*.5f-sample.Position.X);
            report.maximumAdvanceCenterError=Mathf.Max(report.maximumAdvanceCenterError,error);
            Require(error<.002f,"whole_name_advance_not_centered_"+owner);
            // Check the existing native font line-box baseline, not ink bounds.
            float imported=Mathf.Max(1,font.fontSize);
            float ascent=font.ascent>0?font.ascent*64/imported:64*.895f;
            float line=font.lineHeight>0?font.lineHeight*64/imported:64*1.15f;
            Require(Mathf.Abs(vertices[0].y-first.minY*scale-(sample.Position.Y+(line*.5f-ascent)*scale))<.002f,
                "name_line_box_baseline_changed");
        }
        private void VerifyHud(MatchSimulation model)
        {
            ui.UpdateHud(model,60,0);
            var rows=Private<Text[]>(ui,"rankingRows");var expected=new HashSet<string>();
            for(int team=0;team<8;team++)expected.Add(TeamPresentation.Name(team)+"(5)");
            for(int i=0;i<rows.Length;i++)
            {
                Require(rows[i].gameObject.activeInHierarchy==(i<8),"wrong_team_hud_row_count");
                if(i<8)Require(expected.Remove(rows[i].text),"team_hud_theme_name_or_member_count_mismatch");
            }
            Require(expected.Count==0,"team_hud_missing_theme");
            Require(Private<Text>(ui,"rankingFooter").text=="真人 1","team_hud_wrong_40_slot_roster");
        }
        private void Overview(MatchSimulation model)
        {
            Array.Clear(model.Bodies,0,model.Bodies.Length);
            var offsets=new[]{new V2(0,0),new V2(-27,18),new V2(0,22),new V2(27,18),new V2(-28,-4),new V2(28,-4),new V2(-19,-22),new V2(19,-22)};
            for(int team=0;team<8;team++)SetBody(model,team*5,new V2(125+offsets[team].X,125+offsets[team].Y));
        }
        private async Task Capture(string name,int width,int height,MatchSimulation model,bool teams)
        {
            var cameraObject=new GameObject("TeamThemeCaptureCamera",typeof(Camera));var camera=cameraObject.GetComponent<Camera>();
            camera.CopyFrom(renderer.Camera);camera.transform.SetPositionAndRotation(renderer.Camera.transform.position,renderer.Camera.transform.rotation);
            camera.enabled=false;camera.aspect=width/(float)height;
            var target=RenderTexture.GetTemporary(width,height,24);var previous=RenderTexture.active;
            var pixels=new Texture2D(width,height,TextureFormat.RGB24,false);var canvas=fixtureUI.GetComponent<Canvas>();
            var mode=canvas.renderMode;var oldCamera=canvas.worldCamera;float oldPlane=canvas.planeDistance;
            try
            {
                camera.targetTexture=target;renderer.Camera.targetTexture=target;renderer.Camera.aspect=width/(float)height;
                // Only the fixture camera is affected. A saved smooth-respawn
                // preference must not replace the overview zoom during Render.
                typeof(WorldRenderer).GetField("respawnTransition",InstancePrivate).SetValue(renderer,0f);
                renderer.Camera.orthographicSize=teams?42:16;renderer.Render(model,1,0,0);
                Require(renderer.VisibleSkinBodies==(teams?8:1),"capture_wrong_visible_skin_body_count");
                if(teams)for(int team=0;team<8;team++)
                {
                    Ball.Network.NetworkPresentation.BodyPresentationSample sample;float radius;
                    Require(renderer.TryGetBodyVisual(team*5*MatchConfig.MaxFragments,out sample,out radius),"overview_team_not_visible_"+team);
                }
                camera.CopyFrom(renderer.Camera);camera.enabled=false;
                camera.transform.SetPositionAndRotation(renderer.Camera.transform.position,renderer.Camera.transform.rotation);
                canvas.renderMode=RenderMode.ScreenSpaceCamera;canvas.worldCamera=camera;canvas.planeDistance=5;
                Canvas.ForceUpdateCanvases();await Task.Delay(100);Canvas.ForceUpdateCanvases();
                if(teams)VerifyHud(model);
                camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,width,height),0,0);pixels.Apply();
                string filename=width+"x"+height+"_"+name+".png";File.WriteAllBytes(Path.Combine(folder,filename),pixels.EncodeToPNG());screenshots.Add(filename);
            }
            finally
            {
                canvas.renderMode=mode;canvas.worldCamera=oldCamera;canvas.planeDistance=oldPlane;
                renderer.Camera.targetTexture=null;camera.targetTexture=null;RenderTexture.active=previous;
                RenderTexture.ReleaseTemporary(target);Destroy(pixels);Destroy(cameraObject);
            }
        }

        private async void Start()
        {
            BallApplication app=null;GameObject originalUI=null,originalWorld=null;
            bool appEnabled=false,appStateSaved=false,uiActive=false,worldActive=false,savedIdentity=false;
            IMatchReadModel originalModel=null;string[] originalNames=null;int[] originalSkins=null;
            int originalSelected=0,originalPlayerSkin=0;var mutual=new bool[64];
            string originalName=null;string savedNamePreference=null;int savedSkinPreference=0;
            bool originalPersonalSkin=AppearanceSettings.ShowPersonalTeamSkin;
            bool hadPersonalSkin=PlayerPrefs.HasKey("appearance.personalTeamSkin");
            report.platform=Application.platform.ToString();report.unityVersion=Application.unityVersion;
            Application.logMessageReceived+=OnLog;
            try
            {
                AppearanceSettings.ShowPersonalTeamSkin=false;
                folder=Path.GetFullPath(Argument("-ballTeamThemeOutput",Path.Combine(Application.persistentDataPath,"TeamThemeSmoke")));
                Directory.CreateDirectory(folder);
                double deadline=Time.realtimeSinceStartupAsDouble+12;
                while((app=FindObjectOfType<BallApplication>())==null||app.Route!=AppRoute.Home)
                {Require(Time.realtimeSinceStartupAsDouble<deadline,"application_home_timeout");await Task.Delay(25);}
                originalName=PlayerIdentity.PlayerName;originalSelected=PlayerIdentity.SelectedSkinId;
                originalPlayerSkin=(int)StaticField("playerSkinId").GetValue(null);
                originalNames=(string[])StaticField("networkNames").GetValue(null);originalSkins=(int[])StaticField("networkSkins").GetValue(null);
                for(int i=0;i<64;i++)mutual[i]=PlayerIdentity.IsMutual(i);
                savedNamePreference=PlayerPrefs.GetString("player.displayName","");savedSkinPreference=PlayerPrefs.GetInt("player.skinId",-1);savedIdentity=true;
                originalModel=app.ProfileConnection!=null?(IMatchReadModel)app.ProfileConnection.Scene:app.Match;
                appEnabled=app.enabled;appStateSaved=true;app.enabled=false;
                originalUI=Private<GameObject>(Private<ScreenUI>(app,"ui"),"root");uiActive=originalUI.activeSelf;originalUI.SetActive(false);
                var previousRenderer=Private<WorldRenderer>(app,"worldRenderer");
                if(previousRenderer!=null){originalWorld=Private<GameObject>(previousRenderer,"root");worldActive=originalWorld.activeSelf;originalWorld.SetActive(false);}
                ui=new ScreenUI();fixtureUI=Private<GameObject>(ui,"root");fixtureUI.name="TeamThemeFixtureUI";
                renderer=new WorldRenderer();fixtureWorld=Private<GameObject>(renderer,"root");fixtureWorld.name="TeamThemeFixtureWorld";
                ui.NetworkGameplay(new GameInput(),()=>{},()=>{},false,null);
                var teams=Model(GameMode.Teams);var names=Names();PlayerIdentity.SetNetworkNames(names);PlayerIdentity.SetMutualSlots(null);
                TeamPresentation.Bind(teams);report.themes=new ThemeRow[8];var unique=new HashSet<int>();
                for(int team=0;team<8;team++)
                {
                    int skin=TeamPresentation.SkinId(team);Require(unique.Add(skin)&&skin>=0,"team_skins_not_eight_unique");
                    report.themes[team]=new ThemeRow {team=team,skinId=skin,members=5,name=TeamPresentation.Name(team),prefix=TeamPresentation.Prefix(team)};
                    bool overridden=false;
                    for(int member=0;member<5;member++)
                    {
                        int owner=team*5+member;
                        Require(PresentedSkin(teams,owner)==skin,"same_team_has_different_skin");
                        if(PlayerIdentity.SkinId(owner)!=skin){overridden=true;report.nameSkinOverrides++;}
                    }
                    Require(overridden,"fixture_did_not_exercise_name_skin_override_"+team);
                }
                checks.Add("eight_distinct_real_skins_same_team_five_members");
                for(int owner=0;owner<40;owner++)
                {
                    Isolate(teams,owner);renderer.Render(teams,1,.04f,owner);
                    VerifyName(teams,owner,names[owner],TeamPresentation.Prefix(teams.Team(owner)));
                    VerifyAtlas(teams,owner,TeamPresentation.SkinId(teams.Team(owner)));report.teamOwnersChecked++;
                }
                checks.Add("forty_world_names_literal_prefix_green_nickname_white_advance_centered_atlas_uv_bound");
                await VerifyNameAtlasRetention(teams,names[0]);
                int selected=-1;foreach(var skin in OfficialSkinCatalog.Skins)if(skin.id!=TeamPresentation.SkinId(0)){selected=skin.id;break;}
                Require(selected>=0,"contrasting_selected_skin_missing");PlayerIdentity.SetNetworkNames(null);
                StaticField("selectedSkinId").SetValue(null,selected);StaticField("playerSkinId").SetValue(null,selected);
                Isolate(teams,0);renderer.Render(teams,1,.04f,0);VerifyAtlas(teams,0,TeamPresentation.SkinId(0));
                Require(PlayerIdentity.SkinId(0)==selected&&PresentedSkin(teams,0)!=selected,"team_failed_to_override_selected_skin");
                checks.Add("team_actual_atlas_overrides_selected_skin_without_saved_setting_write");
                AppearanceSettings.ShowPersonalTeamSkin=true;
                renderer.Render(teams,1,.04f,0);VerifyAtlas(teams,0,selected);
                for(int other=1;other<=5;other++)
                {
                    Isolate(teams,other);renderer.Render(teams,1,.04f,0);
                    VerifyAtlas(teams,other,TeamPresentation.SkinId(teams.Team(other)));
                }
                // A network player's seat need not be zero. Spectating has no
                // controlled seat even when its observed player has a name skin.
                var networkViewer=new Ball.Network.ReplicatedScene();
                typeof(Ball.Network.ReplicatedScene).GetProperty("Config").SetValue(networkViewer,teams.Config);
                typeof(Ball.Network.ReplicatedScene).GetProperty("ControlledSlot").SetValue(networkViewer,7);
                Require(PresentedSkin(networkViewer,7)==PlayerIdentity.SkinId(7),"nonzero_controlled_seat_personal_skin_missing");
                Require(PresentedSkin(networkViewer,0)==TeamPresentation.SkinId(teams.Team(0)),"other_network_owner_skin_overridden");
                typeof(Ball.Network.ReplicatedScene).GetProperty("ControlledSlot").SetValue(networkViewer,-1);
                Require(PresentedSkin(networkViewer,7)==TeamPresentation.SkinId(teams.Team(7)),"spectator_overrode_watched_skin");
                AppearanceSettings.ShowPersonalTeamSkin=false;
                Isolate(teams,0);renderer.Render(teams,1,.04f,0);VerifyAtlas(teams,0,TeamPresentation.SkinId(0));
                checks.Add("personal_team_skin_self_only_live_mesh_toggle_teammates_enemies_nonzero_seat_spectator_exclusion");
                PlayerIdentity.SetNetworkNames(names);Overview(teams);renderer.Render(teams,1,.04f,0);VerifyHud(teams);
                await Capture("teams",1600,900,teams,true);await Capture("teams",2400,1080,teams,true);
                AppearanceSettings.ShowPersonalTeamSkin=true;
                Isolate(teams,0);renderer.Render(teams,1,.04f,0);VerifyAtlas(teams,0,PlayerIdentity.SkinId(0));
                Overview(teams);await Capture("teams-personal",1600,900,teams,true);
                AppearanceSettings.ShowPersonalTeamSkin=false;
                checks.Add("forty_slot_eight_team_hud_matches_world_theme_names_at_two_target_aspects");
                var free=Model(GameMode.Free);
                for(int owner=0;owner<40;owner++)
                {
                    Isolate(free,owner);renderer.Render(free,1,.04f,owner);
                    Require(TeamPresentation.Prefix(owner).Length==0,"free_kept_team_prefix");
                    VerifyName(free,owner,names[owner],"");VerifyAtlas(free,owner,PlayerIdentity.SkinId(owner));report.freeOwnersChecked++;
                }
                Isolate(free,0);renderer.Render(free,1,.04f,0);ui.UpdateHud(free,60,0);
                await Capture("free",1600,900,free,false);await Capture("free",2400,1080,free,false);
                checks.Add("return_to_free_keeps_literal_raw_name_white_glyphs_and_ordinary_name_skin");
                AppearanceSettings.ShowPersonalTeamSkin=true;
                PlayerIdentity.SetNetworkNames(null);renderer.Render(free,1,.04f,0);VerifyAtlas(free,0,selected);
                checks.Add("free_actual_atlas_restores_in_memory_selected_skin");
                Require(PlayerIdentity.PlayerName==originalName&&PlayerPrefs.GetString("player.displayName","")==savedNamePreference&&
                    PlayerPrefs.GetInt("player.skinId",-1)==savedSkinPreference,"fixture_changed_saved_identity");
                Require(runtimeErrors.Count==0,"runtime_error_"+string.Join(" | ",runtimeErrors));report.passed=true;
            }
            catch(Exception error){report.failure=error.ToString();report.passed=false;}
            finally
            {
                AppearanceSettings.ShowPersonalTeamSkin=originalPersonalSkin;
                if(!hadPersonalSkin){PlayerPrefs.DeleteKey("appearance.personalTeamSkin");PlayerPrefs.Save();}
                bool cleaned=Cleanup(()=>
                {
                    if(fixtureUI!=null)fixtureUI.SetActive(false);if(fixtureWorld!=null)fixtureWorld.SetActive(false);
                });
                cleaned&=Cleanup(()=>{if(ui!=null)ui.Dispose();});
                cleaned&=Cleanup(()=>{if(renderer!=null)renderer.Dispose();});
                cleaned&=Cleanup(()=>
                {
                    if(savedIdentity)
                    {
                        StaticField("networkNames").SetValue(null,originalNames);StaticField("networkSkins").SetValue(null,originalSkins);
                        StaticField("selectedSkinId").SetValue(null,originalSelected);StaticField("playerSkinId").SetValue(null,originalPlayerSkin);
                        var slots=(bool[])StaticField("MutualSlots").GetValue(null);Array.Copy(mutual,slots,mutual.Length);
                        Require(PlayerIdentity.PlayerName==originalName&&PlayerIdentity.SelectedSkinId==originalSelected,"identity_cleanup_mismatch");
                    }
                });
                cleaned&=Cleanup(()=>{if(savedIdentity)TeamPresentation.Bind(originalModel);});
                cleaned&=Cleanup(()=>
                {
                    if(originalUI!=null)originalUI.SetActive(uiActive);if(originalWorld!=null)originalWorld.SetActive(worldActive);
                    if(app!=null&&appStateSaved)app.enabled=appEnabled;
                });
                report.cleanupPassed=cleaned;
                report.runtimeErrors=runtimeErrors.Count;report.checks=checks.ToArray();report.screenshots=screenshots.ToArray();
                if(runtimeErrors.Count>0){report.passed=false;report.failure=(report.failure??"")+"\nruntime: "+string.Join(" | ",runtimeErrors);}
                Application.logMessageReceived-=OnLog;
                if(folder!=null)File.WriteAllText(Path.Combine(folder,"report.json"),JsonUtility.ToJson(report,true));
                if(report.passed)Debug.Log("BALL_TEAM_THEME_SMOKE PASSED output="+folder);
                else Debug.LogError("BALL_TEAM_THEME_SMOKE FAILED "+report.failure);
                Application.Quit(report.passed?0:1);
            }
        }
    }
}
#endif
