using System;
using System.Collections;
using System.IO;
using Ball.Domain;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    // Enabled explicitly in development players; exercises real rendering and route lifecycle.
    public sealed class RuntimeSmoke : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(Debug.isDebugBuild && (Array.IndexOf(Environment.GetCommandLineArgs(),"-ballSmoke")>=0||Array.IndexOf(Environment.GetCommandLineArgs(),"-ballSettingsSmoke")>=0||Array.IndexOf(Environment.GetCommandLineArgs(),"-ballRespawnSmoke")>=0))
            {
                Application.runInBackground=true;
                new GameObject("RuntimeSmoke").AddComponent<RuntimeSmoke>();
            }
        }
        private IEnumerator Start()
        {
            int failures=0;
            Application.logMessageReceived+=(message,trace,type)=> { if(type==LogType.Exception||type==LogType.Error) failures++; };
            string folder=Path.Combine(Application.dataPath,"../Smoke"); Directory.CreateDirectory(folder);
            yield return new WaitForSecondsRealtime(2);
            BallApplication app=FindObjectOfType<BallApplication>();
            if(app==null) { Debug.LogError("SMOKE application missing"); Application.Quit(1); yield break; }
            if(Array.IndexOf(Environment.GetCommandLineArgs(),"-ballRespawnSmoke")>=0)
            {
                yield return VerifyRespawn(app,folder);
                Debug.Log("BALL_RESPAWN_SMOKE "+(failures==0?"PASSED":"FAILED")); Application.Quit(failures==0?0:1); yield break;
            }
            if(app.Route!=AppRoute.Home) Debug.LogError("SMOKE splash did not reach home");
            yield return Capture(folder,"home");
            bool settingsOnly=Array.IndexOf(Environment.GetCommandLineArgs(),"-ballSettingsSmoke")>=0;
            if(!settingsOnly) yield return VerifyHome(folder);
            yield return VerifySettings(folder);
            if(settingsOnly)
            { Debug.Log("BALL_SETTINGS_SMOKE "+(failures==0?"PASSED":"FAILED")); Application.Quit(failures==0?0:1); yield break; }
            foreach(GameMode mode in Enum.GetValues(typeof(GameMode)))
            {
                Click(GameObject.Find("ApplicationUI").transform,"开始游戏");
                if(app.Route!=AppRoute.ModeSelect) Debug.LogError("SMOKE home button did not open modes");
                yield return Capture(folder,"modes-"+mode);
                Click(GameObject.Find("ApplicationUI").transform,"进入",(int)mode);
                if(app.Route!=AppRoute.Gameplay||app.Match==null||app.Match.Config.Mode!=mode||app.Match.Config.Duration!=900)
                { Debug.LogError("SMOKE mode button started wrong match"); Application.Quit(1); yield break; }
                if(mode==GameMode.Teams && (app.Match.Config.TeamCount!=10||app.Match.Config.Players!=50))
                { Debug.LogError("SMOKE team mode did not create ten teams with five members each"); Application.Quit(1); yield break; }
                yield return new WaitForSecondsRealtime(2);
                if(mode==GameMode.Teams)
                {
                    float teamMass=0, playerMass=0;
                    for(int team=0;team<app.Match.TeamMass.Length;team++) teamMass+=app.Match.TeamMass[team];
                    for(int owner=0;owner<app.Match.PlayerMass.Length;owner++) playerMass+=app.Match.PlayerMass[owner];
                    if(Mathf.Abs(teamMass-playerMass)>.01f) { Debug.LogError("SMOKE team mass aggregate diverged"); Application.Quit(1); yield break; }
                }
                yield return Capture(folder,"game-"+mode);
                app.TogglePause(); int tick=app.Match.Tick;
                yield return new WaitForSecondsRealtime(.2f);
                if(app.Match.Tick!=tick) Debug.LogError("SMOKE paused clock advanced");
                yield return Capture(folder,"pause-"+mode);
                Click(GameObject.Find("ApplicationUI").transform,"设置");
                var matchSettings=FindObjectOfType<SettingsPanel>();
                if(matchSettings==null) Debug.LogError("SMOKE paused settings missing");
                app.TogglePause(); yield return new WaitForSecondsRealtime(.2f);
                if(app.Match.Phase!=MatchPhase.Paused||app.Match.Tick!=tick) Debug.LogError("SMOKE settings allowed hidden match to resume");
                Click(matchSettings.transform,"控制"); Click(matchSettings.transform,"自定义布局");
                float savedSize=ControlSettings.Size(0);
                var matchEditor=FindObjectOfType<ControlLayoutEditor>();
                matchEditor.GetComponentInChildren<Slider>().value=savedSize==300?240:300;
                matchEditor.Cancel(); yield return null;
                if(ControlSettings.Size(0)!=savedSize||app.Match.Tick!=tick) Debug.LogError("SMOKE editor cancel persisted draft or advanced clock");
                matchSettings.Close(); yield return null;
                Click(GameObject.Find("ApplicationUI").transform,"继续游戏");
                if(app.Match.Phase!=MatchPhase.Playing) Debug.LogError("SMOKE resume button did not resume");
                // Render a true 15-minute terminal state without waiting 15 real minutes.
                MatchSimulation running=app.Match;
                float deadline=Time.realtimeSinceStartup+60;
                while(running.Phase!=MatchPhase.Finished)
                {
                    if(Time.realtimeSinceStartup>deadline)
                    { Debug.LogError("SMOKE timed out at "+mode+" phase="+running.Phase); Application.Quit(1); yield break; }
                    // This explicitly enabled harness owns pause state during fast-forward.
                    if(running.Phase==MatchPhase.Paused) running.SetPaused(false);
                    for(int i=0;i<500&&running.Phase==MatchPhase.Playing;i++) running.Step(new PlayerCommand { Direction=new V2(1,0),Split=i%100==0,Feed=true });
                    if(running.Phase!=MatchPhase.Finished) yield return null;
                }
                app.ShowResult(); yield return Capture(folder,"result-"+mode);
                if(app.Route!=AppRoute.Result||app.LastResult.Elapsed!=900) Debug.LogError("SMOKE result invalid");
                int finishedTick=running.Tick; running.Step(new PlayerCommand {Split=true,Feed=true});
                if(running.Tick!=finishedTick||running.Remaining!=0||running.Result.Abandoned) Debug.LogError("SMOKE terminal match advanced or marked abandoned");
                Click(GameObject.Find("ApplicationUI").transform,"返回主页"); yield return null;
                if(app.Route!=AppRoute.Home) Debug.LogError("SMOKE result button did not return home");
                if(app.Match!=null||FindObjectsOfType<Camera>().Length!=0) Debug.LogError("SMOKE match resource leak");
            }
            Debug.Log("BALL_SMOKE "+(failures==0?"PASSED":"FAILED")); Application.Quit(failures==0?0:1);
        }
        private IEnumerator Capture(string folder,string name)
        {
            yield return null;
            var canvas=GameObject.Find("ApplicationUI").GetComponent<Canvas>();
            Camera worldCamera=null;
            foreach(var candidate in FindObjectsOfType<Camera>()) if(candidate.enabled) { worldCamera=candidate; break; }
            float previousPlane=canvas.planeDistance;
            var cameraObject=new GameObject("SmokeCaptureCamera",typeof(Camera));
            var camera=cameraObject.GetComponent<Camera>(); camera.enabled=false;
            camera.clearFlags=CameraClearFlags.SolidColor; camera.backgroundColor=Color.black;
            var target=RenderTexture.GetTemporary(Screen.width,Screen.height,24);
            RenderTexture previous=RenderTexture.active;
            var pixels=new Texture2D(Screen.width,Screen.height,TextureFormat.RGB24,false);
            try
            {
                canvas.renderMode=RenderMode.ScreenSpaceCamera; canvas.worldCamera=camera;
                if(worldCamera!=null)
                {
                    camera.CopyFrom(worldCamera); camera.enabled=false;
                }
                canvas.planeDistance=5;
                camera.targetTexture=target; Canvas.ForceUpdateCanvases(); camera.Render();
                RenderTexture.active=target; pixels.ReadPixels(new Rect(0,0,target.width,target.height),0,0); pixels.Apply();
                File.WriteAllBytes(Path.Combine(folder,name+".png"),pixels.EncodeToPNG());
            }
            finally
            {
                canvas.renderMode=RenderMode.ScreenSpaceOverlay; canvas.worldCamera=null;
                canvas.planeDistance=previousPlane;
                RenderTexture.active=previous; camera.targetTexture=null;
                RenderTexture.ReleaseTemporary(target); Destroy(pixels); Destroy(cameraObject);
            }
            yield return null;
        }
        private IEnumerator VerifyRespawn(BallApplication app,string folder)
        {
            bool original=AppearanceSettings.SmoothRespawn;
            try
            {
                AppearanceSettings.SmoothRespawn=false;
                app.StartMatch(new MatchConfig(GameMode.Practice,players:1));
                Array.Clear(app.Match.VirusActive,0,app.Match.VirusActive.Length);
                yield return new WaitForSecondsRealtime(.3f);
                for(int i=0;i<16;i++) app.Match.Bodies[i].Active=false;
                yield return new WaitForSecondsRealtime(.3f);
                bool message=false;
                foreach(var text in GameObject.Find("ApplicationUI").GetComponentsInChildren<Text>()) if(text.text.Contains("秒后复活")) message=true;
                if(!message) Debug.LogError("SMOKE missing death countdown");
                yield return Capture(folder,"respawn-countdown");
                int version=app.Match.SpawnVersions[0];
                float deadline=Time.realtimeSinceStartup+5;
                while(app.Match.SpawnVersions[0]==version&&Time.realtimeSinceStartup<deadline) yield return null;
                if(app.Match.SpawnVersions[0]==version) Debug.LogError("SMOKE respawn deadline missed");
                yield return new WaitForSecondsRealtime(.3f);
                foreach(var text in GameObject.Find("ApplicationUI").GetComponentsInChildren<Text>()) if(text.text.Contains("秒后复活")) Debug.LogError("SMOKE death UI persisted while alive");
                yield return Capture(folder,"respawn-alive");
                app.ShowHome();
            }
            finally { AppearanceSettings.SmoothRespawn=original; }
        }
        private static void Click(Transform scope,string caption,int occurrence=0)
        {
            foreach(Button button in scope.GetComponentsInChildren<Button>())
            {
                Text text=button.GetComponentInChildren<Text>();
                if((button.name==caption||(text!=null&&text.text==caption)) && occurrence--==0) { button.onClick.Invoke(); return; }
            }
            throw new InvalidOperationException("SMOKE missing button: "+caption);
        }
        private static Text FindText(Transform scope,string caption)
        {
            foreach(Text text in scope.GetComponentsInChildren<Text>()) if(text.text==caption) return text;
            return null;
        }
        private IEnumerator VerifyHome(string folder)
        {
            Transform scope=GameObject.Find("ApplicationUI").transform;
            string originalName=PlayerIdentity.PlayerName; int originalSkin=PlayerIdentity.SelectedSkinId;
            try
            {
                var field=GameObject.Find("PlayerName").GetComponent<InputField>();
                field.text="指南针"; field.onEndEdit.Invoke(field.text);
                if(PlayerIdentity.PlayerName!="指南针") Debug.LogError("SMOKE home nickname was not saved");
                PlayerIdentity.SelectSkin(-1); field.onEndEdit.Invoke(field.text);
                yield return Capture(folder,"home-compass");
                Click(scope,"魔法屋");
                var modal=GameObject.Find("HomeModal");
                if(modal==null||modal.GetComponentInChildren<Dropdown>()==null) Debug.LogError("SMOKE home skin picker missing");
                yield return Capture(folder,"home-skins");
                Click(modal.transform,"确定"); yield return null;
                Click(scope,"服务器"); modal=GameObject.Find("HomeModal");
                Click(modal.transform,"自建服务器"); yield return null;
                if(GameObject.Find("服务器").GetComponentInChildren<Text>().text!="自建服务器") Debug.LogError("SMOKE home server switch failed");
                Click(scope,"服务器"); Click(GameObject.Find("HomeModal").transform,"本地练习"); yield return null;
                Click(scope,"排行榜"); Click(GameObject.Find("HomeModal").transform,"关闭"); yield return null;
                if(GameObject.Find("HomeModal")!=null) Debug.LogError("SMOKE home modal was not closed");
            }
            finally
            {
                PlayerIdentity.SelectSkin(originalSkin);
                var field=GameObject.Find("PlayerName").GetComponent<InputField>(); field.text=originalName; field.onEndEdit.Invoke(originalName);
            }
        }
        private IEnumerator VerifySettings(string folder)
        {
            float originalSize=ControlSettings.Size(0); Vector2 originalPosition=ControlSettings.Position(0);
            int originalFrameRate=AppearanceSettings.TargetFrameRate;
            bool hadFrameRate=PlayerPrefs.HasKey("appearance.frameRate");
            bool originalPersonalSkin=AppearanceSettings.ShowPersonalTeamSkin;
            bool hadPersonalSkin=PlayerPrefs.HasKey("appearance.personalTeamSkin");
            try
            {
                PlayerPrefs.DeleteKey("appearance.frameRate"); AppearanceSettings.ApplyFrameRate();
                if(AppearanceSettings.TargetFrameRate!=60||AppearanceSettings.FrameRateIndex!=0||Application.targetFrameRate!=60)
                    Debug.LogError("SMOKE fresh frame rate default is not 60");
                foreach(int retired in new[]{30,90,0})
                {
                    PlayerPrefs.SetInt("appearance.frameRate",retired); AppearanceSettings.ApplyFrameRate();
                    if(AppearanceSettings.TargetFrameRate!=60||PlayerPrefs.GetInt("appearance.frameRate")!=60||
                        Application.targetFrameRate!=60||AppearanceSettings.FrameRateIndex!=0)
                        Debug.LogError("SMOKE retired/invalid frame rate did not migrate to 60: "+retired);
                }
                Click(GameObject.Find("ApplicationUI").transform,"设置");
                var overlay=FindObjectOfType<SettingsPanel>();
                if(overlay==null||overlay.GetComponentInChildren<Image>()==null) Debug.LogError("SMOKE settings overlay missing visual root");
                yield return Capture(folder,"settings-graphics");
                var settings=FindObjectOfType<SettingsPanel>();
                int[] frameRates=AppearanceSettings.FrameRateValues;
                string[] frameRateLabels=AppearanceSettings.FrameRateLabels;
                if(frameRates.Length!=3||frameRates[0]!=60||frameRates[1]!=120||frameRates[2]!=144||frameRateLabels.Length!=3)
                    throw new InvalidOperationException("SMOKE frame rate options are not 60/120/144");
                for(int i=0;i<frameRates.Length;i++)
                {
                    Click(settings.transform,frameRateLabels[i]); yield return null;
                    if(Application.targetFrameRate!=frameRates[i]||AppearanceSettings.TargetFrameRate!=frameRates[i]||
                        PlayerPrefs.GetInt("appearance.frameRate")!=frameRates[i]||AppearanceSettings.FrameRateIndex!=i||
                        QualitySettings.vSyncCount!=0||UnityEngine.Rendering.OnDemandRendering.renderFrameInterval!=1)
                        Debug.LogError("SMOKE frame rate choice did not apply and persist: "+frameRates[i]);
                }
                yield return Capture(folder,"settings-144-selected");
                Click(settings.transform,"镜头"); yield return Capture(folder,"settings-camera");
                Click(settings.transform,"画质"); yield return null;
                var extreme=FindText(settings.transform,frameRateLabels[frameRateLabels.Length-1]);
                if(extreme==null||!extreme.transform.parent.Find("Selection/Check").gameObject.activeSelf)
                    Debug.LogError("SMOKE frame rate selection lost after changing tabs");
                Click(settings.transform,""); yield return null;
                Click(GameObject.Find("ApplicationUI").transform,"设置"); yield return null;
                settings=FindObjectOfType<SettingsPanel>();
                extreme=FindText(settings.transform,frameRateLabels[frameRateLabels.Length-1]);
                if(extreme==null||!extreme.transform.parent.Find("Selection/Check").gameObject.activeSelf)
                    Debug.LogError("SMOKE reopened settings lost frame rate selection");
                AppearanceSettings.TargetFrameRate=originalFrameRate;
                Click(settings.transform,"其他");yield return null;
                var personalOptions=settings.GetComponentsInChildren<Button>();
                foreach(var button in personalOptions)if(button.name=="PersonalTeamSkinOption1")button.onClick.Invoke();
                if(!AppearanceSettings.ShowPersonalTeamSkin||PlayerPrefs.GetInt("appearance.personalTeamSkin",0)!=1)
                    throw new InvalidOperationException("SMOKE personal team skin option did not persist");
                yield return Capture(folder,"settings-personal-team-skin");
                Click(settings.transform,"画质");yield return null;Click(settings.transform,"其他");yield return null;
                foreach(var button in settings.GetComponentsInChildren<Button>())if(button.name=="PersonalTeamSkinOption1"&&
                    !button.transform.Find("Selection/Check").gameObject.activeSelf)
                    throw new InvalidOperationException("SMOKE personal skin selection lost after changing tabs");
                Click(settings.transform,"控制"); yield return Capture(folder,"settings-controls");
                Click(settings.transform,"自定义布局"); yield return Capture(folder,"settings-layout");
                var editor=FindObjectOfType<ControlLayoutEditor>();
                editor.GetComponentInChildren<Slider>().value=originalSize==300?240:300;
                Click(editor.transform,"取消"); yield return null;
                if(ControlSettings.Size(0)!=originalSize||ControlSettings.Position(0)!=originalPosition)
                    Debug.LogError("SMOKE cancelling layout changed persisted controls");
                Click(settings.transform,"自定义布局"); yield return null;
                editor=FindObjectOfType<ControlLayoutEditor>();
                editor.GetComponentInChildren<Slider>().value=240;
                Click(editor.transform,"保存"); yield return null;
                if(ControlSettings.Size(0)!=240) Debug.LogError("SMOKE layout save did not persist size");
                Click(settings.transform,"自定义布局"); yield return Capture(folder,"settings-layout-saved");
                editor=FindObjectOfType<ControlLayoutEditor>();
                if(editor.GetComponentInChildren<Slider>().value!=240) Debug.LogError("SMOKE reopened layout lost saved size");
                Click(editor.transform,"取消"); yield return null;
                Click(settings.transform,""); yield return null;
                if(FindObjectOfType<SettingsPanel>()!=null||FindObjectOfType<ControlLayoutEditor>()!=null)
                    Debug.LogError("SMOKE settings close leaked overlay");
                yield return Capture(folder,"settings-return-home");
            }
            finally
            {
                ControlSettings.Set(0,originalSize,originalPosition); AppearanceSettings.TargetFrameRate=originalFrameRate;
                AppearanceSettings.ShowPersonalTeamSkin=originalPersonalSkin;
                if(!hadPersonalSkin)PlayerPrefs.DeleteKey("appearance.personalTeamSkin");
                if(!hadFrameRate) { PlayerPrefs.DeleteKey("appearance.frameRate"); PlayerPrefs.Save(); }
                PlayerPrefs.Save();
            }
        }
    }
}
