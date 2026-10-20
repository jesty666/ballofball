#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Ball.Domain;
using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed class TrainingCampSmoke:MonoBehaviour
    {
        private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        [Serializable] private sealed class Report {public bool passed;public string failure,scope="Actual Mac Unity offline home route, solo Domain controls and rendered UI at two landscape aspects. No Android phone test.";public int checks,runtimeErrors;}
        private BallApplication app;private ScreenUI ui;private string output;private int checks,errors;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install(){if(Array.IndexOf(Environment.GetCommandLineArgs(),"-ballTrainingCampSmoke")>=0){Application.runInBackground=true;new GameObject("TrainingCampSmoke").AddComponent<TrainingCampSmoke>();}}
        private void Check(bool value,string reason){checks++;if(!value)throw new InvalidOperationException(reason);}
        private T Field<T>(string name)=>(T)typeof(BallApplication).GetField(name,Private).GetValue(app);
        private Button Button(string name)
        {
            foreach(var button in typeof(ScreenUI).GetField("root",Private).GetValue(ui) is GameObject root?root.GetComponentsInChildren<Button>(true):new Button[0])
                if(button.name==name&&button.gameObject.activeInHierarchy)return button;
            throw new InvalidOperationException("missing_button_"+name);
        }
        private static int Fragments(MatchSimulation sim){int count=0;foreach(var body in sim.Bodies)if(body.Active&&body.Owner==0)count++;return count;}
        private async Task Capture(string name)
        {
            ui.UpdateSafeArea();Canvas.ForceUpdateCanvases();await Task.Delay(100);
            string path=Path.Combine(output,name+".png");if(File.Exists(path))File.Delete(path);ScreenCapture.CaptureScreenshot(path);
            float until=Time.realtimeSinceStartup+5;while(!File.Exists(path)&&Time.realtimeSinceStartup<until)await Task.Delay(20);
            Check(File.Exists(path),"missing_screenshot");
        }
        private void Log(string message,string stack,LogType type){if(type==LogType.Error||type==LogType.Exception||type==LogType.Assert)errors++;}
        private async void Start()
        {
            var report=new Report();Application.logMessageReceived+=Log;
            var args=Environment.GetCommandLineArgs();int at=Array.IndexOf(args,"-ballTrainingCampOutput");
            output=at<0?Path.Combine(Application.persistentDataPath,"training-camp"):args[at+1];Directory.CreateDirectory(output);
            try
            {
                await Task.Delay(300);app=FindFirstObjectByType<BallApplication>();app.enabled=false;ui=Field<ScreenUI>("ui");
                typeof(BallApplication).GetField("businessEndpoint",Private).SetValue(app,"http://127.0.0.1:1");
                foreach(var size in new[]{new Vector2Int(1600,900),new Vector2Int(2400,1080)})
                {
                    Screen.SetResolution(size.x,size.y,FullScreenMode.Windowed);await Task.Delay(250);app.ShowHome();await Capture(size.x+"-home");
                    var entry=Button("训练营");Check(entry.interactable,"offline_training_requires_login");entry.onClick.Invoke();
                    Check(app.TrainingCampActive&&app.Route==AppRoute.Gameplay&&app.Match.Config.TrainingTargets&&app.Match.PlayerMass[0]==1500,"offline_entry_did_not_create_solo1500");
                    Check(Field<BusinessClient>("business")==null&&Field<Ball.Network.RoomConnection>("roomConnection")==null,"training_created_a_network_client");
                    Check(GameObject.Find("WorldPresentation")!=null,"training_world_not_rendered");await Capture(size.x+"-training");
                    app.Match.Bodies[0].Velocity=app.Match.Bodies[0].LastVelocity=new V2(1,0);
                    app.Match.Step(new PlayerCommand{Direction=new V2(1,0),Split=true});
                    Check(Fragments(app.Match)>1,"training_split_failed");
                    app.Match.Step(new PlayerCommand{Direction=new V2(1,0),Feed=true});int count=Fragments(app.Match);
                    Button("重置体重").onClick.Invoke();Check(app.Match.PlayerMass[0]==1500&&Fragments(app.Match)==count,"reset_button_did_not_preserve_fragments_and_restore1500");
                    await Capture(size.x+"-training-split");float total=app.Match.PlayerMass[0];
                    Button("清空分身").onClick.Invoke();Check(Fragments(app.Match)==1&&Mathf.Abs(app.Match.PlayerMass[0]-total)<.01f,"clear_button_lost_total_score");
                    Button("添加球球").onClick.Invoke();
                    Check(app.Match.Bodies[16].Active&&app.Match.Bodies[16].Owner!=0&&app.Match.Bodies[16].Mass==600,"add_ball_button_did_not_create_enemy600");
                    Field<WorldRenderer>("worldRenderer").Render(app.Match,1,0);await Capture(size.x+"-training-target600");
                    app.Match.Bodies[0].Position=app.Match.Bodies[0].Previous=app.Match.Bodies[16].Position;
                    for(int step=0;step<55;step++)app.Match.Step(new PlayerCommand());
                    Check(!app.Match.Bodies[16].Active&&app.Match.PlayerMass[0]>2000,"added_training_target_not_edible");
                    Button("添加球球").onClick.Invoke();
                    app.Match.Bodies[0].Mass=100;app.Match.Bodies[0].Position=app.Match.Bodies[0].Previous=app.Match.Bodies[16].Position;
                    app.Match.Step(new PlayerCommand());
                    Check(!app.Match.Bodies[0].Active&&app.Match.Bodies[16].Active&&app.Match.Bodies[16].Mass>=700,"training_target_cannot_eat_smaller_learner");
                    int tick=app.Match.Tick;app.enabled=true;await Task.Delay(600);app.enabled=false;
                    Check(app.Match.Tick>tick&&app.Match.Config.TrainingTargets&&Field<Ball.Network.RoomConnection>("roomConnection")==null,"offline_training_clock_or_transport_invalid");
                    Button("退出训练").onClick.Invoke();Check(app.Route==AppRoute.Home&&app.Match==null&&!app.TrainingCampActive,"training_exit_did_not_release_local_world");
                }
                Check(errors==0,"runtime_errors");report.passed=true;
            }
            catch(Exception error){report.failure=error.ToString();}
            finally{if(app!=null)app.enabled=false;report.checks=checks;report.runtimeErrors=errors;Application.logMessageReceived-=Log;File.WriteAllText(Path.Combine(output,"report.json"),JsonUtility.ToJson(report,true));Debug.Log("BALL_TRAINING_CAMP_SMOKE "+(report.passed?"PASS":"FAIL "+report.failure));Application.Quit(report.passed?0:1);}
        }
    }
}
#endif
