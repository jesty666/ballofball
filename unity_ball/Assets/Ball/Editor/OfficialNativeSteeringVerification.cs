using System;
using System.Collections;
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

namespace Ball.Editor
{
    public static class OfficialNativeSteeringVerification
    {
        private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        [Serializable] private sealed class Report
        {
            public bool passed;
            public int checks;
            public string error="",unityVersion="";
            public string scope="Actual Unity sender operations, shared control/action decoder, GameInput captures, RoomConnection queues, BallApplication cadence copies, and native Owned replay with no action capability.";
        }
        private static Report report;
        private static void Check(bool value,string reason)
        {report.checks++;if(!value)throw new InvalidOperationException(reason);}
        private static bool Exact(float a,float b)
        {return BitConverter.SingleToInt32Bits(a)==BitConverter.SingleToInt32Bits(b);}
        private static bool Exact(V2 a,V2 b) {return Exact(a.X,b.X)&&Exact(a.Y,b.Y);}
        private static PlayerCommand Native(int way,int power)
        {return new PlayerCommand {HasNativeSteering=true,NativeWay=way,NativePower=power,Direction=NativeSteeringRules.DecodeDirection(way,power)};}

        [MenuItem("Ball/Verify Official Native Steering")]
        public static void Run()
        {
            report=new Report {unityVersion=Application.unityVersion};
            try
            {
                VerifySender();VerifyDecoder();VerifyInput();VerifyConnection();VerifyApplication();VerifyPrediction();
                report.passed=true;
                Debug.Log("BALL_OFFICIAL_NATIVE_STEERING PASS checks="+report.checks+" sender exact_actions queue_atomicity cadence native_owned_keep no_action_replay");
            }
            catch(Exception error){report.error=error.ToString();Debug.LogError("BALL_OFFICIAL_NATIVE_STEERING FAIL "+error);throw;}
            finally
            {
                string path=Argument("-officialNativeSteeringReport");
                if(!string.IsNullOrEmpty(path))File.WriteAllText(path,JsonUtility.ToJson(report,true));
            }
        }
        private static void VerifySender()
        {
            V2[] axes={new V2(1,0),new V2(0,1),new V2(-1,0),new V2(0,-1),new V2(1,.000001f),new V2(.005f,0),new V2(.019f,0),
                new V2(Mathf.Cos(30.9f*Mathf.Deg2Rad),Mathf.Sin(30.9f*Mathf.Deg2Rad))};
            int[] ways={0,270,180,90,360,0,0,329},powers={100,100,100,100,100,0,1,100};
            for(int i=0;i<axes.Length;i++)
            {
                var command=NativeHumanSteering.Apply(new PlayerCommand {Direction=axes[i]});
                Check(command.HasNativeSteering&&command.NativeWay==ways[i]&&command.NativePower==powers[i],"Unity sender boundary "+i);
                Check(Exact(command.Direction,NativeSteeringRules.DecodeDirection(ways[i],powers[i])),"Sender bypassed exact integer decode "+i);
                var again=NativeHumanSteering.Apply(command);
                Check(again.NativeWay==command.NativeWay&&again.NativePower==command.NativePower&&Exact(again.Direction,command.Direction),"Repeated adapter application requantized "+i);
            }
            Check(!NativeHumanSteering.Apply(new PlayerCommand()).HasNativeSteering,"Raw STOP became a native zero SET");
        }
        private static void VerifyDecoder()
        {
            for(int way=0;way<=360;way++)for(int power=0;power<=100;power++)
            {
                var frame=new ControlFrame {Steering=SteeringIntent.SetDirection,NativeSteering=new NativeSteering {Way=(uint)way,Power=(uint)power}};
                Check(NativeInputCodec.TryDecodeControl(frame,out var command)&&command.HasNativeSteering&&command.NativeWay==way&&command.NativePower==power&&
                    Exact(command.Direction,NativeSteeringRules.DecodeDirection(way,power)),"Native wire decode "+way+","+power);
            }
            var mixed=new ControlFrame {Steering=SteeringIntent.SetDirection,NativeSteering=new NativeSteering {Way=360,Power=100},DirectionX=1};
            Check(!NativeInputCodec.TryDecodeControl(mixed,out _),"Mixed raw/native control admitted");
            mixed.DirectionX=0;mixed.Steering=SteeringIntent.Stop;
            Check(!NativeInputCodec.TryDecodeControl(mixed,out _),"Native STOP admitted");
            mixed.Steering=SteeringIntent.KeepDirection;
            Check(!NativeInputCodec.TryDecodeControl(mixed,out _),"Wire KEEP admitted");
            mixed.Steering=SteeringIntent.SetDirection;mixed.NativeSteering.Way=361;
            Check(!NativeInputCodec.TryDecodeControl(mixed,out _),"Out-of-range native way admitted");
            mixed.NativeSteering=new NativeSteering {Power=101};
            Check(!NativeInputCodec.TryDecodeControl(mixed,out _),"Out-of-range native power admitted");
            mixed.NativeSteering=NativeSteering.Parser.ParseFrom(new byte[]{24,1});
            Check(!NativeInputCodec.TryDecodeControl(mixed,out _),"Unknown nested steering field admitted");
            Check(NativeInputCodec.TryDecodeControl(new ControlFrame {Steering=SteeringIntent.SetDirection,DirectionX=32767,DirectionY=32767},out var raw)&&
                Exact(raw.Direction,new V2(1,1))&&!raw.HasNativeSteering,"Shared decoder normalized historical raw selected command");
            float negativeZero=BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));
            var action=new SplitFrame {ActionSeq=1,CapturedDirection=new CapturedDirection {X=negativeZero,Y=.12345679f}};
            action=SplitFrame.Parser.ParseFrom(action.ToByteArray());
            Check(NativeInputCodec.TryDecodeActionDirection(action,out var direction)&&Exact(direction,new V2(negativeZero,.12345679f)),"Captured vector float bits/presence lost");
            action.DirectionX=1;Check(!NativeInputCodec.TryDecodeActionDirection(action,out _),"Mixed action admitted");action.DirectionX=0;
            action.CapturedDirection.ClearY();Check(!NativeInputCodec.TryDecodeActionDirection(action,out _),"Absent captured Y admitted");
            action.CapturedDirection.Y=float.NaN;Check(!NativeInputCodec.TryDecodeActionDirection(action,out _),"NaN captured axis admitted");
            action.CapturedDirection.Y=float.PositiveInfinity;Check(!NativeInputCodec.TryDecodeActionDirection(action,out _),"Infinite captured axis admitted");
            action.CapturedDirection.Y=1.0001f;Check(!NativeInputCodec.TryDecodeActionDirection(action,out _),"Out-of-range captured axis admitted");
            action.CapturedDirection=CapturedDirection.Parser.ParseFrom(new byte[]{13,0,0,0,0,21,0,0,0,0,24,1});
            Check(!NativeInputCodec.TryDecodeActionDirection(action,out _),"Unknown captured field admitted");
        }
        private static void VerifyInput()
        {
            var input=new GameInput();input.SetTouchDirection(new V2(.019f,0),false);
            Check(!input.CurrentCommand().HasNativeSteering,"Standalone GameInput changed explicitly raw callers");
            input.NativeSteeringEnabled=true;
            Check(input.CurrentCommand().NativePower==1,"Human input adapter not enabled");
            input.SetTouchDirection(new V2(1,.000001f),false);input.ReleaseTouch();
            Check(input.CurrentCommand().HasNativeSteering&&input.CurrentCommand().NativeWay==360,"Release reinterpreted a native zero vector as STOP");
            input.QueueSplit();Check(input.TryConsumeAction(out var split)&&split.HasSplitDirection&&Exact(split.SplitDirection,new V2()),"Local split did not capture decoded steering");
            var admitted=Native(329,73);input.UseSubmittedSteeringForSplits=true;input.SetSubmittedSteering(admitted);
            input.SetTouchDirection(new V2(-1,0),false);input.QueueSplit();
            Check(input.TryConsumeAction(out split)&&Exact(split.SplitDirection,admitted.Direction),"Later movement replaced admitted split snapshot");
            input.FeedClicksEnabled=true;Set(input,"feedClockOrigin",(long)(Time.realtimeSinceStartupAsDouble*1000)-2000);
            var feedAxis=new V2(.12345679f,-.33333334f);input.SetTouchDirection(feedAxis,false);input.ClickFeed();
            Check(input.TryConsumeAction(out var click)&&click.FeedClick&&Exact(click.FeedClickDirection,feedAxis),"Feed click invented movement quantization");
            input.SetProfileCommand(new PlayerCommand {Direction=feedAxis});
            Check(!input.CurrentCommand().HasNativeSteering&&Exact(input.CurrentCommand().Direction,feedAxis),"Raw profile input was converted");
            input.ReleaseProfileControl();Check(!input.CurrentCommand().HasNativeSteering,"Clear retained native metadata");
            VerifySmallRelease(true);VerifySmallRelease(false);
        }
        private static void VerifySmallRelease(bool native)
        {
            var input=new GameInput {NativeSteeringEnabled=native};
            input.SetTouchDirection(new V2(.5f,0),false);
            input.SetTouchDirection(new V2(.0005f,0),false);
            var before=input.CurrentCommand();
            Check(native ? before.HasNativeSteering&&before.NativePower==0&&Exact(before.Direction,new V2()) :
                !before.HasNativeSteering&&Exact(before.Direction,new V2(.0005f,0)),"Small source fixture lost its pre-release contract native="+native);
            input.ReleaseTouch();var after=input.CurrentCommand();
            Check(native ? after.HasNativeSteering&&after.NativePower==0&&Exact(after.Direction,new V2())&&Exact(input.TouchDirection,new V2(.0005f,0)) :
                !after.HasNativeSteering&&Exact(after.Direction,new V2(.5f,0)),"Small release restored the wrong cached source native="+native);
            Check(input.KeepLastDirection,"Directional source release did not retain its latch native="+native);
            input.SetTouchDirection(new V2(),false);input.ReleaseTouch();after=input.CurrentCommand();
            Check(native ? after.HasNativeSteering&&after.NativePower==0&&Exact(input.TouchDirection,new V2(.0005f,0)) :
                !after.HasNativeSteering&&Exact(after.Direction,new V2(.5f,0)),"Exact-zero noncenter release changed raw KEEP fallback native="+native);
        }
        private static void VerifyConnection()
        {
            using(var connection=ConnectedFixture())
            {
                var splits=new List<SplitFrame>();var controls=new List<ControlFrame>();
                connection.SplitSubmitted+=frame=>splits.Add(frame);connection.ControlSubmitted+=frame=>controls.Add(frame);
                var command=Native(329,73);command.Split=command.HasSplitDirection=true;command.SplitDirection=command.Direction;
                connection.Submit(command);
                connection.Submit(new PlayerCommand {KeepLastDirection=true});
                var held=Field<PlayerCommand>(connection,"latestCommand");
                Check(held.HasNativeSteering&&held.NativeWay==329&&held.NativePower==73&&Exact(held.Direction,command.Direction),"Unsent KEEP lost native steering");
                int count=connection.PendingSplitActionCount;ulong revision=Field<ulong>(connection,"commandRevision");
                var invalid=Native(0,100);invalid.Direction=new V2(1,0);invalid.Split=true;
                Reject(()=>connection.Submit(invalid),"Inconsistent typed movement admitted");
                invalid=Native(0,100);invalid.KeepLastDirection=true;
                Reject(()=>connection.Submit(invalid),"Native KEEP mixture admitted");
                invalid=Native(0,100);invalid.Split=invalid.HasSplitDirection=true;invalid.SplitDirection=new V2(float.NaN,0);
                Reject(()=>connection.Submit(invalid),"Invalid exact action admitted with movement");
                invalid=new PlayerCommand {Split=true,FeedClick=true,HasSplitDirection=true,SplitDirection=new V2(1,0),FeedClickDirection=new V2(0,float.PositiveInfinity)};
                Reject(()=>connection.SubmitAction(invalid),"Invalid second action admitted first FIFO action");
                Check(connection.PendingSplitActionCount==count&&Field<ulong>(connection,"commandRevision")==revision&&
                    Field<PlayerCommand>(connection,"latestCommand").NativeWay==329,"Rejected command partly mutated queues/latest");
                Set(connection,"initialCommitSent",1);connection.Submit(Native(360,100));
                Check(controls.Count==1&&controls[0].Steering==SteeringIntent.SetDirection&&controls[0].NativeSteering.Way==360&&
                    controls[0].DirectionX==0&&controls[0].DirectionY==0,"Native zero vector was sent as STOP/raw");
                Check(splits.Count==1&&splits[0].CapturedDirection!=null&&NativeInputCodec.TryDecodeActionDirection(splits[0],out var captured)&&
                    Exact(captured,command.SplitDirection),"Queued action lost exact captured vector");
                connection.Submit(new PlayerCommand());
                Check(controls[controls.Count-1].Steering==SteeringIntent.Stop&&controls[controls.Count-1].NativeSteering==null,"STOP retained typed movement");
            }
            var scene=new ReplicatedScene();Reject(()=>scene.Apply(SceneFixture()),"Unconsented native baseline admitted");
            Check(!scene.Ready,"Rejected capability partly committed scene");scene.AllowNativeSteering=true;scene.Apply(SceneFixture());
            var changed=SceneFixture();changed.Baseline.StateId=2;changed.Baseline.NativeSteering=false;
            Reject(()=>scene.Apply(changed),"Native capability changed inside a session");
            Check(scene.NativeSteeringEnabled&&scene.StateId==1,"Rejected renegotiation mutated committed scene");
        }
        private static void VerifyApplication()
        {
            var owner=new GameObject("NativeSteeringApplicationFixture");owner.SetActive(false);
            try
            {
                var app=owner.AddComponent<BallApplication>();var submitted=Native(360,100);
                Set(app,"hasLastNetworkCommand",true);Set(app,"lastNetworkCommand",submitted);
                Check(!(bool)Invoke(app,"NetworkDirectionChanged",submitted),"Identical native sample changed cadence");
                Check((bool)Invoke(app,"NetworkDirectionChanged",Native(360,99)),"Independent power change lost at zero vector");
                Check((bool)Invoke(app,"NetworkDirectionChanged",new PlayerCommand()),"Native/raw discriminator lost at zero vector");
                var copy=(PlayerCommand)Invoke(app,"WithSubmittedMovement",Native(90,20));
                Check(copy.HasNativeSteering&&copy.NativeWay==360&&copy.NativePower==100,"Action edge replaced admitted typed steering");
                var frame=new ControlFrame {ControlSeq=1,Steering=SteeringIntent.SetDirection,NativeSteering=new NativeSteering {Way=329,Power=73}};
                Invoke(app,"CapturePredictionControl",frame);
                var input=Field<GameInput>(app,"input");input.UseSubmittedSteeringForSplits=true;input.QueueSplit();
                Check(input.TryConsumeAction(out var split)&&Exact(split.SplitDirection,NativeSteeringRules.DecodeDirection(329,73)),"Application submitted split cache requantized direction");
            }
            finally {UnityEngine.Object.DestroyImmediate(owner);}
        }
        private static void VerifyPrediction()
        {
            var match=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,minimumViruses:0));
            match.Step(Native(360,100));var authority=match.CaptureOwnedState(0);
            var prediction=new NetworkOwnedPrediction();Set(prediction,"authority",authority);Set(prediction,"initialized",true);
            Set(prediction,"arrival",0d);Set(prediction,"renderTime",authority.Tick*.04);Set(prediction,"desiredLead",.04d);
            var initial=(PlayerCommand)Invoke(prediction,"InitialReplayCommand");
            Check(initial.KeepLastDirection&&!initial.HasNativeSteering&&Exact(initial.Direction,new V2()),"Native baseline was recreated as raw zero STOP");
            prediction.Advance(.04);
            Check(Field<OwnedPredictionSimulation>(prediction,"simulation").Capture().NativePowerRaw==authority.NativePowerRaw,"No-action replay cleared installed native power");
            prediction.Submit(new ControlFrame {ControlSeq=1,Steering=SteeringIntent.SetDirection,NativeSteering=new NativeSteering {Way=360,Power=37}},.041);
            prediction.Advance(.08);
            Check(Field<OwnedPredictionSimulation>(prediction,"simulation").Capture().NativePowerRaw==NativeSteeringRules.GetPowerRaw(37),"No-action replay dropped queued native command");
            Set(prediction,"actionsEnabled",true);
            float negativeZero=BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));
            prediction.Submit(new SplitFrame {ActionSeq=1,CapturedDirection=new CapturedDirection {X=negativeZero,Y=.12345679f}},.08);
            var sample=((IList)Field<object>(prediction,"splits"))[0];
            Check(Exact((V2)sample.GetType().GetField("Direction").GetValue(sample),new V2(negativeZero,.12345679f)),"Prediction action decoder lost exact captured vector");
        }
        private static RoomConnection ConnectedFixture()
        {
            var result=new RoomConnection();result.Scene.AllowNativeSteering=true;result.Scene.Apply(SceneFixture());
            Set(result,"udpTransport",true);Set(result,"udpSocket",new UdpClient(new IPEndPoint(IPAddress.Loopback,0)));
            Set(result,"<IndependentControlsEnabled>k__BackingField",true);Set(result,"<NativeSteeringEnabled>k__BackingField",true);Set(result,"<FeedClicksEnabled>k__BackingField",true);
            return result;
        }
        private static Envelope SceneFixture()
        {
            var entity=new Entity {EntityId=(1ul<<32)|1,LifeGeneration=1,X=102400,Y=102400,Mass=4096000};
            var player=new PlayerView {Nickname="Player",Mass=4096000,SpawnVersion=1};var view=new ViewRect {MaxX=256000,MaxY=256000};
            var canonical=new CanonicalState {ServerTick=10,View=view};canonical.Entities.Add(entity);canonical.Players.Add(player);
            ByteString hash;using(var sha=SHA256.Create())hash=ByteString.CopyFrom(sha.ComputeHash(canonical.ToByteArray()));
            var message=new Envelope {ProtocolVersion=1,RoomId="UNITY-NATIVE",RoomGeneration=1,SessionGeneration=1,SubscriptionGeneration=1,BaselineId=1,ServerTick=10,
                Baseline=new SceneBaseline {StateId=1,PlayersCount=1,ControlledSlot=0,Mode="free",DurationTicks=22500,WorldSize=256000,StepMillis=40,
                    CoordinateScale=1024,MassScale=1024,SimulationVersion=MatchSimulation.SimulationVersion,View=view,StateSha256=hash,IndependentControls=true,NativeSteering=true}};
            message.Baseline.Entities.Add(entity);message.Baseline.Players.Add(player);return message;
        }
        private static void Reject(Action action,string message)
        {
            bool rejected=false;try{action();}catch(ArgumentException){rejected=true;}catch(InvalidOperationException){rejected=true;}
            Check(rejected,message);
        }
        private static T Field<T>(object target,string name){return (T)target.GetType().GetField(name,Private).GetValue(target);}
        private static void Set(object target,string name,object value){target.GetType().GetField(name,Private).SetValue(target,value);}
        private static object Invoke(object target,string name,params object[] args){return target.GetType().GetMethod(name,Private).Invoke(target,args);}
        private static string Argument(string key)
        {string[] args=Environment.GetCommandLineArgs();for(int i=0;i+1<args.Length;i++)if(args[i]==key)return args[i+1];return null;}
    }
}
