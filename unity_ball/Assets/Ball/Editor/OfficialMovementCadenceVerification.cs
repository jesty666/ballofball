using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Ball.Runtime;
using Google.Protobuf;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Ball.Editor
{
    public static class OfficialMovementCadenceVerification
    {
        private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        [Serializable] private sealed class Report
        {
            public bool passed;
            public string error="",unityVersion="";
            public string scope="Actual BallApplication Update/FixedUpdate and RoomConnection send queue with a valid canonical scene and a reflected connected UDP fixture; no socket workers or host execution. Real UDP host execution is covered separately by ActionOnlyClientChecks.";
            public int checks,controls,actions,legacyInputs;
        }
        private static Report report;
        private static void Check(bool value,string reason)
        { report.checks++;if(!value)throw new InvalidOperationException(reason); }
        private static void Near(float actual,float expected,string reason)
        { Check(Mathf.Abs(actual-expected)<.00001f,reason+" actual="+actual+" expected="+expected); }

        public static void Run()
        {
            report=new Report{unityVersion=Application.unityVersion};
            const string speedKey="controls.joystickResponseSpeed",versionKey="controls.percentageSettingsVersion";
            int? savedSpeed=PlayerPrefs.HasKey(speedKey)?PlayerPrefs.GetInt(speedKey):(int?)null;
            int? savedVersion=PlayerPrefs.HasKey(versionKey)?PlayerPrefs.GetInt(versionKey):(int?)null;
            float savedFixed=Time.fixedDeltaTime;
            EventSystem oldEvents=EventSystem.current;
            int oldThreshold=oldEvents==null?0:oldEvents.pixelDragThreshold;
            GameObject owner=null;
            BallApplication app=null;
            ScreenUI ui=null;
            WorldRenderer renderer=null;
            RoomConnection connection=null;
            try
            {
                Time.fixedDeltaTime=.02f;
                PlayerPrefs.SetInt(versionKey,3);
                ResetSettingsCache();
                // Inactive ownership suppresses Awake/Start and external startup
                // work. The private production update methods are invoked intact.
                owner=new GameObject("OfficialMovementCadenceFixture");owner.SetActive(false);
                app=owner.AddComponent<BallApplication>();
                GameInput input=Field<GameInput>(app,"input");
                ui=new ScreenUI();ui.Gameplay(input,()=>{});
                renderer=new WorldRenderer();
                connection=CreateConnectedFixture();
                Set(app,"ui",ui);Set(app,"worldRenderer",renderer);Set(app,"roomConnection",connection);
                Set(app,"<Route>k__BackingField",AppRoute.Gameplay);
                Set(app,"networkWifiLatencyEnabled",false);Set(app,"networkSmoothPresentation",false);
                Field<NetworkPrediction>(app,"networkPrediction").Enabled=false;
                Invoke(app,"BindNetworkPresentation",connection);
                var controls=new List<ControlFrame>();
                var actions=new List<InputFrame>();
                connection.ControlSubmitted+=frame=>controls.Add(frame.Clone());
                connection.InputSubmitted+=frame=>actions.Add(frame.Clone());

                int[] settings={0,50,100},expectedSteps={4,3,2};
                for(int setting=0;setting<settings.Length;setting++)
                {
                    ControlSettings.JoystickResponseSpeed=settings[setting];
                    input.Clear();Invoke(app,"ResetNetworkCommandCadence");
                    input.SetTouchDirection(new V2(1,0),false);
                    int count=controls.Count;
                    for(int step=1;step<expectedSteps[setting];step++)
                    {
                        Invoke(app,"FixedUpdate");
                        Check(controls.Count==count,"Movement sent before strict threshold setting="+settings[setting]+" step="+step);
                    }
                    Invoke(app,"FixedUpdate");
                    Check(controls.Count==count+1&&controls[controls.Count-1].DirectionX==32767,
                        "Movement did not send at first fixed step strictly beyond the threshold setting="+settings[setting]);
                    Near(Field<float>(app,"networkHeartbeat"),.02f,"Sending must reset before the fixed-step increment");
                }

                ControlSettings.JoystickResponseSpeed=0;
                int unchangedCount=controls.Count;
                float beforeCredit=Field<float>(app,"networkHeartbeat");
                for(int i=0;i<5;i++)Invoke(app,"FixedUpdate");
                Check(controls.Count==unchangedCount,"Unchanged direction created a movement control");
                Near(Field<float>(app,"networkHeartbeat"),beforeCredit+.1f,"Unchanged steering lost accumulated credit");
                input.SetTouchDirection(new V2(0,1),false);
                Invoke(app,"FixedUpdate");
                Check(controls.Count==unchangedCount+1&&controls[controls.Count-1].DirectionY==32767,
                    "A changed sample did not use retained timing credit");

                // Hold and action edges are processed during the render update,
                // while a newer raw direction is still waiting for FixedUpdate.
                Set(app,"networkHeartbeat",0f);
                input.SetTouchDirection(new V2(-1,0),false);input.FeedHeld=true;
                input.QueueSplit();input.QueueSplit();input.QueueSplit();
                int heldCount=controls.Count;
                Invoke(app,"Update");
                Check(controls.Count==heldCount+1&&controls[controls.Count-1].FeedHeld&&
                    controls[controls.Count-1].DirectionX==0&&controls[controls.Count-1].DirectionY==32767,
                    "A held edge sent an unadmitted raw movement sample");
                Check(actions.Count==3&&input.PendingActionCount==0,"One render frame did not drain all queued actions");
                for(int i=0;i<3;i++)
                    Check(actions[i].SplitActionSeq==(uint)i+1&&actions[i].DirectionX==0&&actions[i].DirectionY==32767,
                        "A split did not retain the most recently submitted steering snapshot");
                Near(Field<float>(app,"networkHeartbeat"),0,"Render actions advanced the movement timer");

                Set(input,"feedClockOrigin",(long)(Time.realtimeSinceStartupAsDouble*1000)-100);
                input.SetFeedPressed(true);input.SetFeedPressed(false);input.ClickFeed();
                Check(input.PendingActionCount==1,"Fixture did not queue a short feed click");
                Invoke(app,"Update");
                Check(actions.Count==4&&actions[3].SplitActionSeq==0&&actions[3].DirectionX==-32767&&actions[3].DirectionY==0,
                    "Feed click did not retain its independent event-time direction");
                Check(!controls[controls.Count-1].FeedHeld&&controls[controls.Count-1].DirectionY==32767,
                    "Releasing held feed advanced a pending movement sample");
                int beforeMovement=controls.Count;
                for(int i=0;i<3;i++)Invoke(app,"FixedUpdate");
                Check(controls.Count==beforeMovement,"Held/action updates bypassed strict movement cadence");
                Invoke(app,"FixedUpdate");
                Check(controls.Count==beforeMovement+1&&controls[controls.Count-1].DirectionX==-32767,
                    "Pending direction did not eventually pass the movement cadence");

                input.SetTouchDirection(new V2(),true);input.RequestImmediateStop();Set(app,"networkHeartbeat",0f);
                Invoke(app,"Update");
                Check(controls[controls.Count-1].Steering==SteeringIntent.Stop&&!input.ConsumeImmediateStopRequest(),
                    "Explicit click-stop did not bypass cadence exactly once");
                Check(connection.Failure==null,"Fixture connection failed: "+connection.Failure);
                VerifyFeedClickSessions(app,input,connection);
                VerifySplitAvailability(app,input,connection);
                VerifyRequestedSplitCadence(app,input,controls,actions);
                VerifyLegacyActionCadence(app,input,connection);
                report.controls=controls.Count;report.actions=actions.Count;report.passed=true;
            }
            catch(Exception error)
            { report.error=(error is TargetInvocationException&&error.InnerException!=null?error.InnerException:error).ToString();Debug.LogError(report.error); }
            finally
            {
                if(app!=null){Set(app,"roomConnection",null);Set(app,"worldRenderer",null);Set(app,"ui",null);}
                connection?.Dispose();renderer?.Dispose();OfficialInputVerification.DestroyUI(ui);
                if(owner!=null)UnityEngine.Object.DestroyImmediate(owner);
                if(oldEvents==null&&EventSystem.current!=null)UnityEngine.Object.DestroyImmediate(EventSystem.current.gameObject);
                else if(oldEvents!=null)oldEvents.pixelDragThreshold=oldThreshold;
                Restore(speedKey,savedSpeed);Restore(versionKey,savedVersion);PlayerPrefs.Save();ResetSettingsCache();Time.fixedDeltaTime=savedFixed;
                string path=Argument("-officialMovementCadenceReport");
                if(string.IsNullOrEmpty(path))path=Path.GetFullPath(Path.Combine(Application.dataPath,"../../work/official-feel-20261020/movement-cadence.json"));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));File.WriteAllText(path,JsonUtility.ToJson(report,true));
            }
            if(!report.passed){if(Application.isBatchMode)EditorApplication.Exit(1);throw new InvalidOperationException(report.error);}
            Debug.Log("OFFICIAL_MOVEMENT_CADENCE_VERIFICATION PASS checks="+report.checks+" strict_greater retained_credit held_action_isolation render_frame_fifo immediate_stop click_session split_availability legacy_action_cadence");
        }

        private static void VerifyFeedClickSessions(BallApplication app,GameInput input,RoomConnection original)
        {
            RoomConnection replacement=CreateConnectedFixture();
            try
            {
                input.BeginFeedClickSession();
                input.SetSubmittedSteering(new PlayerCommand{Direction=new V2(1,0)});
                Invoke(app,"BindNetworkPresentation",original);input.QueueSplit();
                PlayerCommand split;
                Check(input.TryConsumeAction(out split)&&split.Split&&split.SplitDirection.X==1,
                    "Rebinding the same connection cleared submitted split steering");
                for(int i=0;i<10;i++)
                {
                    QueueFeedClick(input,10+i*70);
                    Check(input.PendingActionCount==i+1,"Click session fixture did not fill the ten-click quota");
                }
                Invoke(app,"PrepareNetworkSettings");
                QueueFeedClick(input,710);
                Check(input.PendingActionCount==0,"Opening settings renewed the click quota");
                Invoke(app,"ClearNetworkInput");
                QueueFeedClick(input,780);
                Check(input.PendingActionCount==0,"Clearing controls renewed the click quota");
                Invoke(app,"BindNetworkPresentation",original);
                QueueFeedClick(input,850);
                Check(input.PendingActionCount==0,"Rebinding the same connection renewed the click quota");

                input.FeedHeld=true;
                Set(app,"roomConnection",replacement);Invoke(app,"BindNetworkPresentation",replacement);
                long age=(long)(Time.realtimeSinceStartupAsDouble*1000)-Field<long>(input,"feedClockOrigin");
                Check(age>=0&&age<100&&!input.FeedHeld,"A different connection did not begin a relative click session");
                QueueFeedClick(input,10);
                Check(input.PendingActionCount==1,"A new connection inherited the old ten-click quota");
                Invoke(app,"BindNetworkPresentation",replacement);
                Check(input.PendingActionCount==1,"An unchanged connection dropped its pending click");
            }
            finally
            {
                Set(app,"roomConnection",original);Invoke(app,"BindNetworkPresentation",original);
                input.Clear();Invoke(app,"ResetNetworkCommandCadence");replacement.Dispose();
            }
        }
        private static void QueueFeedClick(GameInput input,long milliseconds)
        {
            Set(input,"feedClockOrigin",(long)(Time.realtimeSinceStartupAsDouble*1000)-milliseconds);
            input.SetFeedPressed(true);input.SetFeedPressed(false);input.ClickFeed();
        }
        private static void VerifySplitAvailability(BallApplication app,GameInput input,RoomConnection connection)
        {
            float savedLast=Field<float>(input,"lastSplitInputTime");
            int savedCount=Field<int>(input,"splitInputCount");
            DateTime savedWindow=Field<DateTime>(input,"splitInputWindow");
            MatchSimulation savedMatch=app.Match;
            var start=new DateTime(2026,10,20,12,0,0);
            try
            {
                Check(input.SplitAvailable!=null&&ReferenceEquals(input.SplitAvailable.Target,app)&&input.SplitAvailable(),
                    "Production BallApplication did not bind split availability to its live controlled scene");
                input.Clear();Set(input,"lastSplitInputTime",0f);Set(input,"splitInputCount",0);Set(input,"splitInputWindow",start);
                float lastAlive=0;
                for(int i=0;i<9;i++)
                {
                    lastAlive=.1f+i*.07f;
                    Check(RequestSplitAt(input,lastAlive,start.AddSeconds(lastAlive)),"Living split fixture lost an admitted request");
                }
                Check(input.PendingActionCount==9,"Living requests did not retain their reliable FIFO entries");
                input.CancelActions();
                connection.Scene.Apply(CreateSceneFixture(true,false,2,11,1));
                Check(!input.SplitAvailable(),"A committed death still exposed a live controlled ball");
                float lastDead=0;
                for(int i=0;i<20;i++)
                {
                    lastDead=.73f+i*.007f;
                    Check(!RequestSplitAt(input,lastDead,start.AddSeconds(lastDead)),"Death spam entered split admission");
                }
                input.Clear();
                Check(input.PendingActionCount==0&&Field<int>(input,"splitInputCount")==9&&
                    Field<DateTime>(input,"splitInputWindow")==start,"Death spam or control clear changed the persistent split quota");
                Near(Field<float>(input,"lastSplitInputTime"),lastAlive,"Death spam advanced the last accepted split time");

                connection.Scene.Apply(CreateSceneFixture(true,true,3,12,2));
                Check(input.SplitAvailable(),"A committed respawn did not restore split availability");
                float revivedAt=lastDead+.04f;
                Check(RequestSplitAt(input,revivedAt,start.AddSeconds(revivedAt))&&input.PendingActionCount==1&&
                    Field<int>(input,"splitInputCount")==10,"A legal split 40ms after death spam was blocked or the old quota was reset");
                input.Clear();
                Check(!RequestSplitAt(input,.98f,start.AddMilliseconds(980))&&Field<int>(input,"splitInputCount")==10,
                    "Respawn or control clear renewed the ten-request quota");

                connection.Scene.Apply(CreateSceneFixture(true,true,4,13,2,-1));
                Check(!input.SplitAvailable(),"A spectator borrowed the observed player's live ball");
                connection.Scene.Apply(CreateSceneFixture(true,true,5,14,2));

                var local=new MatchSimulation(new MatchConfig(GameMode.Practice,players:2,foodCount:0,minimumViruses:0));
                Set(app,"roomConnection",null);Set(app,"<Match>k__BackingField",local);
                Check(input.SplitAvailable(),"The production availability binding ignored a local live player");
                for(int i=0;i<local.Bodies.Length;i++)if(local.Bodies[i].Owner==0)local.Bodies[i].Active=false;
                Check(!input.SplitAvailable(),"Other local players or stale mass counted as the controlled player's live ball");
                local.Bodies[0].Active=true;
                Check(input.SplitAvailable(),"The production availability binding did not observe local revival");
            }
            finally
            {
                Set(app,"roomConnection",connection);Set(app,"<Match>k__BackingField",savedMatch);input.Clear();
                Set(input,"lastSplitInputTime",savedLast);Set(input,"splitInputCount",savedCount);Set(input,"splitInputWindow",savedWindow);
            }
        }
        private static bool RequestSplitAt(GameInput input,float now,DateTime wallTime)
        { return (bool)typeof(GameInput).GetMethod("QueueRequestedSplit",Private).Invoke(input,new object[]{now,wallTime}); }
        private static void VerifyRequestedSplitCadence(BallApplication app,GameInput input,List<ControlFrame> controls,List<InputFrame> actions)
        {
            input.Clear();Invoke(app,"ResetNetworkCommandCadence");ControlSettings.JoystickResponseSpeed=0;
            input.SetTouchDirection(new V2(1,0),false);
            for(int i=0;i<4;i++)Invoke(app,"FixedUpdate");
            int beforeControl=controls.Count,beforeAction=actions.Count;
            Set(app,"networkHeartbeat",0f);input.SetTouchDirection(new V2(-1,0),false);
            Set(input,"lastSplitInputTime",Time.realtimeSinceStartup);
            input.RequestSplit();Invoke(app,"Update");
            Check(actions.Count==beforeAction&&controls.Count==beforeControl,"A rejected split changed transport or steering");
            Near(Field<float>(app,"networkHeartbeat"),0,"A rejected split advanced movement cadence");
            Set(input,"lastSplitInputTime",Time.realtimeSinceStartup-.061f);
            input.RequestSplit();Invoke(app,"Update");
            Check(actions.Count==beforeAction+1&&actions[beforeAction].SplitActionSeq!=0&&actions[beforeAction].DirectionX==32767,
                "An admitted split did not retain the submitted steering snapshot");
            Check(controls.Count==beforeControl,"An admitted split forced the pending raw steering sample");
            Near(Field<float>(app,"networkHeartbeat"),0,"An admitted split advanced movement cadence");
            for(int i=0;i<4;i++)Invoke(app,"FixedUpdate");
            Check(controls.Count==beforeControl+1&&controls[controls.Count-1].DirectionX==-32767,
                "A split admission changed the later strict movement send");
        }
        private static void VerifyLegacyActionCadence(BallApplication app,GameInput input,RoomConnection original)
        {
            RoomConnection legacy=CreateConnectedFixture(false);
            var inputs=new List<InputFrame>();legacy.InputSubmitted+=frame=>inputs.Add(frame.Clone());
            try
            {
                Set(app,"roomConnection",legacy);Invoke(app,"BindNetworkPresentation",legacy);
                input.Clear();Invoke(app,"ResetNetworkCommandCadence");ControlSettings.JoystickResponseSpeed=0;
                input.SetTouchDirection(new V2(1,0),false);
                for(int i=0;i<4;i++)Invoke(app,"FixedUpdate");
                Check(inputs.Count==1&&inputs[0].DirectionX==32767,"Legacy fixture did not admit initial steering");

                Set(app,"networkHeartbeat",0f);input.SetTouchDirection(new V2(-1,0),false);
                input.QueueSplit();input.QueueSplit();Invoke(app,"Update");
                Check(inputs.Count==1&&input.PendingActionCount==2,"Legacy render update consumed a split before movement admission");
                for(int i=0;i<3;i++)Invoke(app,"FixedUpdate");
                Check(inputs.Count==1&&input.PendingActionCount==2,"Legacy split bypassed the strict movement threshold");
                Invoke(app,"FixedUpdate");
                Check(inputs.Count==3&&input.PendingActionCount==0,"Legacy cadence did not drain queued splits");
                for(int i=1;i<3;i++)
                    Check(inputs[i].SplitActionSeq==(uint)i&&inputs[i].DirectionX==-32767&&inputs[i].DirectionY==0,
                        "Legacy split did not combine the admitted raw movement sample");
                Near(Field<float>(app,"networkHeartbeat"),.02f,"Legacy split must reset before the fixed-step increment");
                Invoke(app,"Update");
                Check(inputs.Count==3,"Legacy split left a spurious continuous-command change");

                Set(app,"networkHeartbeat",0f);input.QueueSplit();Invoke(app,"Update");
                Check(inputs.Count==3&&input.PendingActionCount==1,"Unchanged legacy steering consumed an action early");
                for(int i=0;i<4;i++)Invoke(app,"FixedUpdate");
                Check(inputs.Count==4&&inputs[3].SplitActionSeq==3&&inputs[3].DirectionX==-32767,
                    "An action without a direction change remained queued");

                Set(app,"networkHeartbeat",0f);
                input.SetProfileCommand(new PlayerCommand{Direction=new V2(-1,0),TargetRelativeFeed=true,Split=true});
                Check(input.PendingActionCount==0,"Profile fixture must exercise an action outside the ordinary queue count");
                Invoke(app,"Update");
                Check(inputs.Count==4,"Legacy profile action bypassed cadence");
                for(int i=0;i<4;i++)Invoke(app,"FixedUpdate");
                Check(inputs.Count==5&&inputs[4].SplitActionSeq==4&&inputs[4].DirectionX==-32767,
                    "Legacy profile split was lost when the ordinary queue was empty");
                Check(legacy.Failure==null,"Legacy fixture failed: "+legacy.Failure);
                report.legacyInputs=inputs.Count;
            }
            finally
            {
                input.ReleaseProfileControl();Set(app,"roomConnection",original);Invoke(app,"BindNetworkPresentation",original);
                Invoke(app,"ResetNetworkCommandCadence");legacy.Dispose();
            }
        }
        private static RoomConnection CreateConnectedFixture(bool independent=true)
        {
            var result=new RoomConnection();result.Scene.Apply(CreateSceneFixture(independent));
            Set(result,"udpTransport",true);Set(result,"udpSocket",new UdpClient(new IPEndPoint(IPAddress.Loopback,0)));
            Set(result,"initialCommitSent",1);Set(result,"<IndependentControlsEnabled>k__BackingField",independent);
            Set(result,"<FeedClicksEnabled>k__BackingField",independent);Set(result,"<HeldFeed80Enabled>k__BackingField",independent);
            return result;
        }
        private static Envelope CreateSceneFixture(bool independent,bool alive=true,uint stateId=1,uint tick=10,uint spawnVersion=1,int controlledSlot=0)
        {
            var entity=new Entity{EntityId=(1ul<<32)|1,LifeGeneration=spawnVersion,X=102400,Y=102400,Mass=4096000};
            var player=new PlayerView{Nickname="Player",Mass=alive?4096000u:0u,SpawnVersion=spawnVersion,RespawnTicks=alive?0u:75u};
            var view=new ViewRect{MaxX=256000,MaxY=256000};
            var canonical=new CanonicalState{ServerTick=tick,View=view};if(alive)canonical.Entities.Add(entity);canonical.Players.Add(player);
            ByteString hash;
            using(var sha=SHA256.Create())hash=ByteString.CopyFrom(sha.ComputeHash(canonical.ToByteArray()));
            var message=new Envelope{ProtocolVersion=1,RoomId="UNITY-CADENCE",RoomGeneration=1,SessionGeneration=1,
                SubscriptionGeneration=1,BaselineId=1,ServerTick=tick,
                Baseline=new SceneBaseline{StateId=stateId,PlayersCount=1,ControlledSlot=controlledSlot,Mode="free",DurationTicks=22500,WorldSize=256000,
                    StepMillis=40,CoordinateScale=1024,MassScale=1024,SimulationVersion=MatchSimulation.SimulationVersion,
                    View=view,StateSha256=hash,IndependentControls=independent,FeedClicks=independent,HeldFeed80=independent}};
            if(alive)message.Baseline.Entities.Add(entity);message.Baseline.Players.Add(player);
            return message;
        }
        private static T Field<T>(object target,string name)
        { return (T)target.GetType().GetField(name,Private).GetValue(target); }
        private static void Set(object target,string name,object value)
        { target.GetType().GetField(name,Private).SetValue(target,value); }
        private static void Invoke(object target,string name,params object[] args)
        { target.GetType().GetMethod(name,Private).Invoke(target,args); }
        private static void Restore(string key,int? value)
        { if(value.HasValue)PlayerPrefs.SetInt(key,value.Value);else PlayerPrefs.DeleteKey(key); }
        private static void ResetSettingsCache()
        { typeof(ControlSettings).GetField("percentageSettingsMigrated",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,false); }
        private static string Argument(string key)
        { string[] args=Environment.GetCommandLineArgs();for(int i=0;i+1<args.Length;i++)if(args[i]==key)return args[i+1];return null; }
    }
}
