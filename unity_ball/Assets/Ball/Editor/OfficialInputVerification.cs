using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Ball.Domain;
using Ball.Runtime;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ball.Editor
{
    public static class OfficialInputVerification
    {
        private static readonly string[] PreferenceKeys={"controls.percentageSettingsVersion","controls.joystickSensitivity",
            "controls.joystickResponseSpeed","controls.splitOnRelease","controls.fixed"};
        [Serializable] private sealed class Report
        {
            public bool passed;
            public string error="",unityVersion="";
            public string scope="Actual GameInput, ScreenUI button wiring, HoldButton, VirtualStick, EventSystem raycast and StandaloneInputModule release dispatch; raw terminal phases and ongoing stationary long presses use the production sample handler. Outside/nested targets run both raw-first and EventSystem-first orders; missing-owner handling invokes its actual Update. No device or network timing claim.";
            public int checks;
        }
        private static Report report;
        private static void Check(bool condition,string message)
        { report.checks++;if(!condition)throw new InvalidOperationException(message); }
        private static void Near(float actual,float expected,string message)
        { Check(Mathf.Abs(actual-expected)<.00001f,message+" actual="+actual+" expected="+expected); }

        [MenuItem("Ball/Verify Official Input")]
        public static void Run()
        {
            report=new Report{unityVersion=Application.unityVersion};
            var saved=new Dictionary<string,int?>();
            foreach(string key in PreferenceKeys)saved[key]=PlayerPrefs.HasKey(key)?PlayerPrefs.GetInt(key):(int?)null;
            float fixedStep=Time.fixedDeltaTime;
            EventSystem oldEvents=EventSystem.current;
            int oldThreshold=oldEvents==null?0:oldEvents.pixelDragThreshold;
            ScreenUI ui=null;
            Camera uiCamera=null;
            try
            {
                foreach(string key in PreferenceKeys)PlayerPrefs.DeleteKey(key);
                ResetSettingsCache();
                Check(ControlSettings.JoystickSensitivity==0&&ControlSettings.JoystickResponseSpeed==0,"Fresh settings must use source defaults");
                Check(ControlSettings.SplitOnRelease,"Fresh split must use OnClick");
                Near(ControlSettings.JoystickDragThresholdPixels,40,"Default screen drag threshold");
                Near(ControlSettings.JoystickResponseInterval,.04f,"Default movement-send threshold");
                ControlSettings.JoystickSensitivity=100;ControlSettings.JoystickResponseSpeed=100;
                Near(ControlSettings.JoystickDragThresholdPixels,0,"Maximum sensitivity must allow zero threshold");
                Near(ControlSettings.JoystickResponseInterval,.01f,"Maximum response endpoint");
                ControlSettings.JoystickSensitivity=50;ControlSettings.JoystickResponseSpeed=50;
                Near(ControlSettings.JoystickDragThresholdPixels,20,"Sensitivity midpoint must remain in pixels");
                Near(ControlSettings.JoystickResponseInterval,.025f,"Response midpoint");
                PlayerPrefs.SetInt("controls.percentageSettingsVersion",2);
                PlayerPrefs.SetInt("controls.joystickSensitivity",0);PlayerPrefs.SetInt("controls.joystickResponseSpeed",100);
                ResetSettingsCache();
                Near(ControlSettings.JoystickDragThresholdPixels,40,"Version 2 saved threshold migration");
                Near(ControlSettings.JoystickResponseInterval,.01f,"Version 2 saved response migration");
                Check(PlayerPrefs.GetInt("controls.percentageSettingsVersion")==3,"Migration must be persistent and versioned");

                VerifyActions();
                VerifySplitAdmission();
                ControlSettings.JoystickSensitivity=0;ControlSettings.FixedStick=false;ControlSettings.SplitOnRelease=true;
                var input=new GameInput();
                ui=new ScreenUI();ui.Gameplay(input,()=>{});uiCamera=PrepareCanvas(ui);
                var split=Field<RectTransform>(ui,"splitRect").GetComponent<HoldButton>();
                var data=ButtonPointer(split,41);
                split.OnPointerDown(data);Check(input.PendingActionCount==0,"OnClick mode split fired on pointer down");
                split.OnPointerUp(data);Check(input.PendingActionCount==0,"OnClick mode split fired before click notification");
                split.OnPointerClick(data);Check(input.PendingActionCount==1,"ScreenUI OnClick split did not queue");
                PlayerCommand command;Check(input.TryConsumeAction(out command)&&command.Split,"Queued click split missing");
                split.OnPointerClick(data);Check(input.PendingActionCount==0,"Duplicate click notification replayed a split");
                split.OnPointerDown(data);split.Stop();split.OnPointerClick(data);
                Check(input.PendingActionCount==0,"Button cancellation generated a split");
                ControlSettings.SplitOnRelease=false;
                Set(input,"lastSplitInputTime",Time.realtimeSinceStartup);
                split.OnPointerDown(data);Check(input.PendingActionCount==0,"OnPress bypassed the split input gate");
                split.OnPointerUp(data);split.OnPointerClick(data);
                Set(input,"lastSplitInputTime",Time.realtimeSinceStartup-.061f);
                split.OnPointerDown(data);Check(input.PendingActionCount==1,"OnPress split did not fire immediately");
                split.OnPointerUp(data);split.OnPointerClick(data);
                Check(input.PendingActionCount==1,"OnPress mode emitted a second split on click");
                input.CancelActions();
                VerifyFeedButton(Field<RectTransform>(ui,"feedRect").GetComponent<HoldButton>(),input);
                VerifyStick(Field<VirtualStick>(ui,"stickHandler"),input);
                VerifyStickDragThresholdDispatch(Field<VirtualStick>(ui,"stickHandler"),input);
                VerifyReleaseDispatch(Field<VirtualStick>(ui,"stickHandler"),input);
                report.passed=true;
            }
            catch(Exception error)
            { report.error=error.ToString();Debug.LogException(error); }
            finally
            {
                DestroyUI(ui);
                if(uiCamera!=null)UnityEngine.Object.DestroyImmediate(uiCamera.gameObject);
                if(oldEvents==null&&EventSystem.current!=null)
                {
                    EventSystem events=EventSystem.current;
                    typeof(EventSystem).GetMethod("OnDisable",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(events,null);
                    UnityEngine.Object.DestroyImmediate(events.gameObject);
                }
                else if(oldEvents!=null)oldEvents.pixelDragThreshold=oldThreshold;
                foreach(var pair in saved) { if(pair.Value.HasValue)PlayerPrefs.SetInt(pair.Key,pair.Value.Value);else PlayerPrefs.DeleteKey(pair.Key); }
                PlayerPrefs.Save();ResetSettingsCache();Time.fixedDeltaTime=fixedStep;
                string path=Argument("-officialInputReport");
                if(string.IsNullOrEmpty(path))path=Path.Combine(Application.persistentDataPath,"OfficialInputVerification/report.json");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                File.WriteAllText(path,JsonUtility.ToJson(report,true));
            }
            if(!report.passed)
            { if(Application.isBatchMode)EditorApplication.Exit(1);throw new InvalidOperationException(report.error); }
            Debug.Log("OFFICIAL_INPUT_VERIFICATION PASS checks="+report.checks+" actual_screen_ui actions_fifo click_cancel screen_pixel_drag latched_release");
        }
        private static void VerifyActions()
        {
            var input=new GameInput();
            input.SetTouchDirection(new V2(1,0),false);input.QueueSplit();
            input.SetTouchDirection(new V2(0,1),false);input.QueueSplit();
            input.SetTouchDirection(new V2(-1,0),false);input.QueueSplit();
            Check(input.PendingActionCount==3,"Rapid splits collapsed into one bool");
            input.FeedHeld=true;
            PlayerCommand current=input.CurrentCommand();
            Check(current.Direction.X==-1&&current.Feed&&!current.Split&&!current.FeedClick&&input.PendingActionCount==3,
                "Read-only current command consumed an action or lost held state");
            current=input.CurrentCommand();
            Check(current.Direction.X==-1&&input.PendingActionCount==3,"Repeated current command changed the FIFO");
            PlayerCommand action;
            Check(input.TryConsumeAction(out action)&&action.HasSplitDirection&&action.SplitDirection.X==1,"First split lost its event direction");
            Check(input.TryConsumeAction(out action)&&action.SplitDirection.Y==1,"Second split lost order or direction");
            Check(input.TryConsumeAction(out action)&&action.SplitDirection.X==-1,"Third split lost order or direction");
            Check(!input.TryConsumeAction(out action),"Action replayed after FIFO drained");
            input.QueueSplit();input.FeedClicksEnabled=true;
            typeof(GameInput).GetField("feedClockOrigin",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(input,(long)(Time.realtimeSinceStartupAsDouble*1000)-100);
            input.SetFeedPressed(true);input.SetFeedPressed(false);input.ClickFeed();input.QueueSplit();
            Check(input.PendingActionCount==3,"Feed mode transition dropped a split or click");
            Check(input.TryConsumeAction(out action)&&action.Split,"Split preceding click changed order");
            input.SetTouchDirection(new V2(0,-1),false);
            Check(input.TryConsumeAction(out action)&&action.FeedClick&&action.FeedClickDirection.X==-1,"Feed click snapshot was replaced by newer steering");
            Check(input.TryConsumeAction(out action)&&action.Split,"Split following click changed order");
            input.UseSubmittedSteeringForSplits=true;input.SetSubmittedSteering(new PlayerCommand{Direction=new V2(.5f,0)});input.QueueSplit();
            Check(input.TryConsumeAction(out action)&&action.SplitDirection.X==.5f,"Opt-in submitted split snapshot missing");
            input.QueueSplit();input.CancelActions();
            Check(input.PendingActionCount==0&&input.TouchDirection.Y==-1,"CancelActions changed latched steering");
            input.SetProfileCommand(new PlayerCommand{Direction=new V2(.25f,.5f),Split=true,Feed=true});
            input.QueueProfileSplit();input.QueueProfileSplit();
            current=input.CurrentCommand();
            Check(!current.Split&&current.Feed&&current.Direction.Y==.5f,"Profile current command exposed or consumed a split");
            for(int i=0;i<3;i++)
                Check(input.TryConsumeAction(out action)&&action.Split&&action.HasSplitDirection&&action.SplitDirection.X==.25f,
                    "Profile split FIFO collapsed or lost its direction");
            Check(!input.TryConsumeAction(out action),"Profile split replayed after drain");
            input.ReleaseProfileControl();
            Check(input.CurrentCommand().Direction.LengthSquared==0,"Profile release did not restore ordinary input");
        }
        private static void VerifySplitAdmission()
        {
            var input=new GameInput();
            var start=new DateTime(2026,10,20,12,0,0);
            Set(input,"splitInputWindow",start);
            input.SetTouchDirection(new V2(1,0),false);
            Check(!RequestSplitAt(input,.06f,start),"Split admitted at the strict 60ms boundary");
            for(int i=0;i<10;i++)
            {
                input.SetTouchDirection(new V2(i%2==0?1:-1,0),false);
                Check(RequestSplitAt(input,.061f+i*.07f,start.AddMilliseconds(i*70)),"Legal split was rejected inside the ten-action counter window");
            }
            Check(input.PendingActionCount==10,"Legal split snapshots collapsed before transport");
            Check(!RequestSplitAt(input,.9f,start.AddMilliseconds(999)),"Split quota admitted an eleventh action before one second");
            Check(RequestSplitAt(input,.95f,start.AddSeconds(1)),"Split quota did not reset at the one-second boundary");
            Check(!RequestSplitAt(input,.96f,start.AddSeconds(1)),"Rapid split escaped the independent interval gate");
            input.CancelActions();input.Clear();
            Check(!RequestSplitAt(input,.96f,start.AddSeconds(1)),"Clearing controls renewed split admission");
            input.FeedClicksEnabled=true;
            Set(input,"feedClockOrigin",(long)(Time.realtimeSinceStartupAsDouble*1000)-100);
            input.SetFeedPressed(true);input.SetFeedPressed(false);input.ClickFeed();
            PlayerCommand action;
            Check(input.TryConsumeAction(out action)&&action.FeedClick,"Split admission incorrectly blocked the independent FeedType click gate");
            input.BeginFeedClickSession();
            Check(!RequestSplitAt(input,.96f,start.AddSeconds(1)),"A feed connection session refreshed the persistent split gate");
        }
        private static bool RequestSplitAt(GameInput input,float now,DateTime wallTime)
        { return (bool)typeof(GameInput).GetMethod("QueueRequestedSplit",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(input,new object[]{now,wallTime}); }
        private static void VerifyFeedButton(HoldButton feed,GameInput input)
        {
            input.FeedClicksEnabled=true;
            Set(input,"feedClockOrigin",(long)(Time.realtimeSinceStartupAsDouble*1000)-100);
            var data=ButtonPointer(feed,61);
            input.SetTouchDirection(new V2(1,0),false);
            feed.OnPointerDown(data);
            Check(input.PendingActionCount==0&&!input.FeedHeld,"Feed pointer down generated a click or an immediate hold");
            input.SetTouchDirection(new V2(0,1),false);feed.OnPointerUp(data);
            Check(input.PendingActionCount==0&&!input.FeedHeld,"Feed pointer up generated a click before its notification");
            feed.OnPointerClick(data);
            PlayerCommand action;
            Check(input.TryConsumeAction(out action)&&action.FeedClick&&action.FeedClickDirection.Y==1,"Feed OnClick lost its event-time direction");
            feed.OnPointerClick(data);Check(input.PendingActionCount==0,"Duplicate feed click replayed an action");
            feed.OnPointerDown(data);feed.Stop();feed.OnPointerUp(data);feed.OnPointerClick(data);
            Check(input.PendingActionCount==0&&!input.FeedHeld,"Canceled feed press generated a click or retained hold");

            Set(input,"feedClockOrigin",(long)(Time.realtimeSinceStartupAsDouble*1000)-200);
            feed.OnPointerDown(data);Set(input,"feedPressedAt",0L);input.Poll();
            Check(input.FeedHeld&&input.PendingActionCount==0,"The selected 80ms hold policy depended on a click");
            feed.OnPointerUp(data);Check(!input.FeedHeld&&input.PendingActionCount==0,"Held release generated a click before notification");
            feed.OnPointerClick(data);Check(input.TryConsumeAction(out action)&&action.FeedClick,"A short sustained hold lost its later click notification");

            var module=EventSystem.current.GetComponent<StandaloneInputModule>();
            typeof(BaseInputModule).GetMethod("OnEnable",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(module,null);
            data=new PointerEventData(EventSystem.current){pointerId=62,position=RectTransformUtility.WorldToScreenPoint(null,feed.transform.position),
                pointerCurrentRaycast=new RaycastResult{gameObject=feed.gameObject}};
            Dispatch(module,data,true,false);data.pointerCurrentRaycast=new RaycastResult();Dispatch(module,data,false,true);
            Check(input.PendingActionCount==0&&!input.FeedHeld,"Actual canceled EventSystem release generated a feed click");

            data.pointerCurrentRaycast=RaycastAt(data.position,data.pointerId);
            Check(ExecuteEvents.GetEventHandler<IPointerClickHandler>(data.pointerCurrentRaycast.gameObject)==feed.gameObject,
                "Feed fixture failed to restore its real raw target after cancellation");
            input.BeginFeedClickSession();
            Set(input,"feedClockOrigin",(long)(Time.realtimeSinceStartupAsDouble*1000)-100);
            feed.OnPointerDown(data);Set(feed,"pressTime",1f);HoldUpdate(feed,2f);feed.OnPointerUp(data);feed.OnPointerClick(data);
            Check(input.TryConsumeAction(out action)&&action.FeedClick,"The exact one-second long-press boundary suppressed a click");
            feed.OnPointerDown(data);Set(input,"feedPressedAt",0L);input.Poll();
            Set(feed,"pressTime",1f);HoldUpdate(feed,2.001f);
            Check(input.FeedHeld&&input.PendingActionCount==0,"Long-press click cancellation stopped the independent held stream");
            feed.OnPointerUp(data);feed.OnPointerClick(data);
            Check(!input.FeedHeld&&input.PendingActionCount==0,"A processed long press emitted an extra release click");
            feed.OnPointerDown(data);data.position+=Vector2.right*41;feed.OnDrag(data);feed.OnPointerUp(data);feed.OnPointerClick(data);
            Check(input.PendingActionCount==0,"A drag beyond the official click-distance threshold generated a feed click");
            Set(input,"feedClockOrigin",(long)(Time.realtimeSinceStartupAsDouble*1000)-300);
            feed.OnPointerDown(data);Set(feed,"pressTime",1f);feed.OnPointerExit(data);
            data.position+=Vector2.right*5;feed.OnDrag(data);HoldUpdate(feed,2.001f);feed.OnPointerEnter(data);
            feed.OnPointerUp(data);feed.OnPointerClick(data);
            Check(input.TryConsumeAction(out action)&&action.FeedClick,"Leaving and re-entering within click distance conflated drag state with click cancellation");
        }
        private static void HoldUpdate(HoldButton button,float now)
        { typeof(HoldButton).GetMethod("UpdateClickNotification",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(button,new object[]{now}); }
        private static PointerEventData ButtonPointer(HoldButton button,int id)
        {
            Vector2 position=RectTransformUtility.WorldToScreenPoint(null,button.transform.position);
            var data=new PointerEventData(EventSystem.current){pointerId=id,position=position,pointerCurrentRaycast=RaycastAt(position,id)};
            Check(data.pointerCurrentRaycast.gameObject!=null&&
                ExecuteEvents.GetEventHandler<IPointerClickHandler>(data.pointerCurrentRaycast.gameObject)==button.gameObject,
                "Button callback fixture missed its actual raw target");
            return data;
        }
        private static void VerifyStick(VirtualStick stick,GameInput input)
        {
            Vector2 start=new Vector2(Screen.width*.25f,Screen.height*.4f);
            var hits=new List<RaycastResult>();
            var data=new PointerEventData(EventSystem.current){pointerId=42,position=start};
            EventSystem.current.RaycastAll(data,hits);
            Check(stick.CanBeginAt(start,42),"Actual EventSystem did not expose the wheel activation surface screen="+Screen.width+"x"+Screen.height+
                " rect="+((RectTransform)stick.transform).rect+" depth="+stick.GetComponent<Graphic>()?.depth+" hits="+hits.Count);
            data.pointerPressRaycast=data.pointerCurrentRaycast=hits[0];
            input.SetTouchDirection(new V2(1,0),false);
            stick.OnPointerDown(data);Check(!stick.IsDragging,"Pointer down became a drag");
            data.position=start+Vector2.right*39;data.pointerCurrentRaycast=RaycastAt(data.position,data.pointerId);
            Check(data.pointerCurrentRaycast.gameObject==data.pointerPressRaycast.gameObject,"Direct strict-distance fixture changed its raw target");
            stick.OnDrag(data);
            Check(!stick.IsDragging&&input.TouchDirection.X==1,"Below-threshold movement replaced latched steering");
            data.position=start+Vector2.right*41;data.pointerCurrentRaycast=RaycastAt(data.position,data.pointerId);
            Check(data.pointerCurrentRaycast.gameObject==data.pointerPressRaycast.gameObject,"Direct beyond-distance fixture changed its raw target");
            stick.OnDrag(data);
            Check(stick.IsDragging&&input.TouchDirection.X>0,"Screen-pixel drag did not activate");
            float latched=input.TouchDirection.X;stick.OnPointerUp(data);
            Check(input.KeepLastDirection&&input.TouchDirection.X==latched&&!input.ConsumeImmediateStopRequest(),"Directional release stopped steering");
            ControlSettings.JoystickSensitivity=100;
            data.position=start;data.pointerCurrentRaycast=RaycastAt(start,data.pointerId);stick.OnPointerDown(data);Check(!stick.IsDragging,"Zero threshold started a stationary press");
            data.position=start+Vector2.right;data.pointerCurrentRaycast=RaycastAt(data.position,data.pointerId);
            Check(data.pointerCurrentRaycast.gameObject==data.pointerPressRaycast.gameObject,"Direct small-drag fixture changed its raw target");
            stick.OnDrag(data);Check(stick.IsDragging&&input.TouchDirection.X>0,"Zero-threshold direct drag did not sample its direction");
            stick.OnPointerUp(data);stick.OnPointerClick(data);
            Check(input.TouchDirection.LengthSquared==0&&!input.KeepLastDirection&&input.ConsumeImmediateStopRequest(),"Small accepted drag lost its independent click stop");
            input.SetTouchDirection(new V2(1,0),false);
            data.pointerCurrentRaycast=RaycastAt(start,data.pointerId);
            data.position=start;stick.OnPointerDown(data);stick.OnPointerUp(data);
            Check(input.TouchDirection.X>0&&!input.ConsumeImmediateStopRequest(),"Pointer-up generated a stop before a click notification");
            stick.OnPointerClick(data);
            Check(input.TouchDirection.LengthSquared==0&&input.ConsumeImmediateStopRequest(),"Centered click did not request the immediate stop path");
            Check(!input.ConsumeImmediateStopRequest(),"Immediate stop request was not consumed once");
            input.SetTouchDirection(new V2(0,1),false);stick.OnPointerDown(data);stick.ReleaseForUI();
            Check(input.TouchDirection.Y==1&&!input.ConsumeImmediateStopRequest(),"Opening settings turned an untouched press into a stop");
        }
        private static void VerifyStickDragThresholdDispatch(VirtualStick stick,GameInput input)
        {
            ControlSettings.JoystickSensitivity=0;
            var module=EventSystem.current.GetComponent<StandaloneInputModule>();
            typeof(BaseInputModule).GetMethod("OnEnable",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(module,null);
            Vector2 start=new Vector2(Screen.width*.25f,Screen.height*.4f);
            float threshold=ControlSettings.JoystickDragThresholdPixels;
            Check(threshold==40&&EventSystem.current.pixelDragThreshold==40,"Drag-threshold fixture did not apply both 40px settings");
            Vector2 equal=start+Vector2.right*threshold,beyond=start+Vector2.right*(threshold+.01f);
            Check(ExecuteEvents.GetEventHandler<IPointerClickHandler>(RaycastAt(equal,84).gameObject)==stick.gameObject&&
                ExecuteEvents.GetEventHandler<IPointerClickHandler>(RaycastAt(beyond,84).gameObject)==stick.gameObject,
                "Drag-threshold fixture left the original wheel target");
            Check(RaycastAt(equal,84).gameObject==RaycastAt(start,84).gameObject&&
                RaycastAt(beyond,84).gameObject==RaycastAt(start,84).gameObject,
                "Strict-distance fixture changed its raw target and bypassed the distance gate");

            var data=Press(module,stick,input,start,84);
            RawSample(stick,TouchPhase.Moved,equal);
            Check(stick.IsTouching&&!stick.IsDragging&&input.TouchDirection.X==0&&input.TouchDirection.Y==1,
                "Raw movement started a drag at the exact screen-pixel threshold");
            RawSample(stick,TouchPhase.Moved,beyond);
            Check(stick.IsDragging&&input.TouchDirection.X>0,
                "Raw movement just beyond the screen-pixel threshold did not start a drag");
            RawSample(stick,TouchPhase.Canceled,beyond);data.pointerCurrentRaycast=new RaycastResult();Dispatch(module,data,false,true);

            data=Press(module,stick,input,start,85);
            data.position=equal;data.delta=equal-start;data.pointerCurrentRaycast=RaycastAt(equal,85);
            module.GetType().GetMethod("ProcessDrag",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(module,new object[]{data});
            Check(!data.dragging&&!stick.IsDragging&&input.TouchDirection.Y==1,
                "The production EventSystem started a drag at the exact screen-pixel threshold");
            data.position=beyond;data.delta=beyond-equal;data.pointerCurrentRaycast=RaycastAt(beyond,85);
            module.GetType().GetMethod("ProcessDrag",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(module,new object[]{data});
            Check(data.dragging&&stick.IsDragging&&input.TouchDirection.X>0,
                "The production EventSystem did not accept a drag beyond its float threshold");
            float acceptedMagnitude=input.TouchDirection.LengthSquared;
            data.position=start+Vector2.right;data.delta=data.position-beyond;data.pointerCurrentRaycast=RaycastAt(data.position,85);
            module.GetType().GetMethod("ProcessDrag",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(module,new object[]{data});
            Check(data.dragging&&stick.IsDragging&&input.TouchDirection.X>0&&input.TouchDirection.LengthSquared<acceptedMagnitude,
                "An accepted EventSystem drag stopped updating below the start threshold");
            Dispatch(module,data,false,true);
            Check(input.KeepLastDirection&&!input.ConsumeImmediateStopRequest(),"Accepted boundary drag release generated a stop");
        }
        private static void VerifyReleaseDispatch(VirtualStick stick,GameInput input)
        {
            ControlSettings.JoystickSensitivity=0;
            var module=EventSystem.current.GetComponent<StandaloneInputModule>();
            Check(module!=null,"Release verification requires the production StandaloneInputModule");
            typeof(BaseInputModule).GetMethod("OnEnable",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(module,null);
            Vector2 start=new Vector2(Screen.width*.25f,Screen.height*.4f);

            var data=Press(module,stick,input,start,51);
            // GetTouchPointerEventData clears this raycast for TouchPhase.Canceled.
            // Execute the actual module release path, including its click decision.
            data.pointerCurrentRaycast=new RaycastResult();Dispatch(module,data,false,true);
            Check(!stick.IsTouching&&input.TouchDirection.Y==1&&!input.ConsumeImmediateStopRequest(),
                "EventSystem-first cancellation stopped latched steering");
            RawSample(stick,TouchPhase.Canceled,start);
            Check(input.TouchDirection.Y==1&&!input.ConsumeImmediateStopRequest(),"A later raw cancellation replayed a stop");

            data=Press(module,stick,input,start,52);Dispatch(module,data,false,true);
            Check(!stick.IsTouching&&input.TouchCentered&&input.TouchDirection.LengthSquared==0&&!input.KeepLastDirection&&input.ConsumeImmediateStopRequest(),
                "Actual normal EventSystem release did not produce an explicit stop");
            RawSample(stick,TouchPhase.Ended,start);
            Check(!input.ConsumeImmediateStopRequest(),"EventSystem-first normal release produced a duplicate raw stop");

            data=Press(module,stick,input,start,53);RawSample(stick,TouchPhase.Ended,start);
            Check(input.TouchCentered&&!input.KeepLastDirection&&input.ConsumeImmediateStopRequest(),"Raw-first normal release lost its stop");
            Dispatch(module,data,false,true);
            Check(!input.ConsumeImmediateStopRequest(),"Raw-first normal release produced a duplicate EventSystem stop");

            data=Press(module,stick,input,start,54);RawSample(stick,TouchPhase.Canceled,start);
            Check(!stick.IsTouching&&input.TouchDirection.Y==1&&!input.ConsumeImmediateStopRequest(),"Raw-first cancellation stopped latched steering");
            data.pointerCurrentRaycast=new RaycastResult();Dispatch(module,data,false,true);
            Check(input.TouchDirection.Y==1&&!input.ConsumeImmediateStopRequest(),"A canceled raw release gained an EventSystem stop");

            data=Press(module,stick,input,start,55);
            Check(Input.touchCount==0,"Missing-owner verification requires no native touches");
            typeof(VirtualStick).GetMethod("Update",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(stick,null);
            Check(!stick.IsTouching&&input.TouchDirection.Y==1&&!input.ConsumeImmediateStopRequest(),"Missing owner stopped latched steering");
            Dispatch(module,data,false,true);
            Check(!input.ConsumeImmediateStopRequest(),"A late release after a missing owner generated a stop");

            data=Press(module,stick,input,start,56);stick.OnPointerUp(data);stick.ReleaseForUI();stick.OnPointerClick(data);
            Check(input.TouchDirection.Y==1&&!input.ConsumeImmediateStopRequest(),"UI cancellation left a pending click-stop");

            data=Press(module,stick,input,start,57);stick.OnPointerUp(data);
            var next=Press(module,stick,input,start,58,false);stick.OnPointerClick(data);
            Check(stick.touchID==58&&input.TouchDirection.Y==1&&!input.ConsumeImmediateStopRequest(),"A new press retained the old pending click");
            Dispatch(module,next,false,true);
            Check(input.ConsumeImmediateStopRequest(),"A stale earlier click suppressed the new normal click");

            data=Press(module,stick,input,start,59);stick.OnPointerUp(data);input.Clear();input.SetTouchDirection(new V2(0,1),false);
            stick.OnPointerClick(data);
            Check(input.TouchDirection.Y==1&&!input.ConsumeImmediateStopRequest(),"Reset retained a pending click-stop");
            VerifyOutsideReleaseDispatch(module,stick,input);
            VerifyWheelLongPressDispatch(module,stick,input,start);
        }
        private static void VerifyOutsideReleaseDispatch(StandaloneInputModule module,VirtualStick stick,GameInput input)
        {
            var corners=new Vector3[4];((RectTransform)stick.transform).GetWorldCorners(corners);
            Camera camera=stick.GetComponentInParent<Canvas>().worldCamera;
            Vector2 right=(RectTransformUtility.WorldToScreenPoint(camera,corners[3])-RectTransformUtility.WorldToScreenPoint(camera,corners[0])).normalized;
            Vector2 edge=RectTransformUtility.WorldToScreenPoint(camera,Vector3.Lerp(corners[3],corners[2],.4f));
            Vector2 inside=edge-right*6,outside=edge+right*6;
            Check((outside-inside).sqrMagnitude<ControlSettings.JoystickDragThresholdPixels*ControlSettings.JoystickDragThresholdPixels,
                "Outside-release fixture crossed the movement threshold");
            for(int order=0;order<2;order++)
                VerifyNonClickRelease(module,stick,input,inside,outside,70+order,order==0);

            GameObject child=null;
            try
            {
                Vector2 start=new Vector2(Screen.width*.25f,Screen.height*.4f),end=start+Vector2.right*12;
                child=new GameObject("NestedReleaseClickTarget",typeof(RectTransform),typeof(CanvasRenderer),typeof(Image),typeof(Button));
                var rect=(RectTransform)child.transform;rect.SetParent(stick.transform,false);rect.anchorMin=rect.anchorMax=new Vector2(.5f,.5f);
                Vector2 local;RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)stick.transform,end,camera,out local);
                rect.anchoredPosition=local;rect.sizeDelta=new Vector2(12,12);
                Image image=child.GetComponent<Image>();image.color=Color.clear;image.raycastTarget=true;
                Canvas.ForceUpdateCanvases();image.Rebuild(CanvasUpdate.PreRender);
                // Late-created graphics need a rendered Canvas depth in ExecuteMethod fixtures.
                camera.Render();Canvas.ForceUpdateCanvases();
                RaycastResult hit=RaycastAt(end,72);
                GameObject clickTarget=ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit.gameObject);
                Check(image.depth>=0&&!image.canvasRenderer.cull,
                    "Nested target fixture was not rendered: depth="+image.depth+" culled="+image.canvasRenderer.cull);
                Check(hit.gameObject!=null&&hit.gameObject.GetComponentInParent<VirtualStick>()==stick&&clickTarget==child,
                    "Nested target fixture did not distinguish ancestry from actual click ownership: hit="+
                    (hit.gameObject==null?"null":hit.gameObject.name)+" click="+(clickTarget==null?"null":clickTarget.name)+" depth="+image.depth);
                Check(!stick.CanBeginAt(end,72),"A nested button was accepted as a wheel activation surface");
                for(int order=0;order<2;order++)VerifyNonClickRelease(module,stick,input,start,end,72+order,order==0);
            }
            finally{if(child!=null)UnityEngine.Object.DestroyImmediate(child);}

            Vector2 center=new Vector2(Screen.width*.25f,Screen.height*.4f);
            for(int order=0;order<2;order++)
            {
                var data=Press(module,stick,input,center,74+order);RawSample(stick,TouchPhase.Moved,center+Vector2.right*50);
                V2 direction=input.TouchDirection;Check(stick.IsDragging&&direction.LengthSquared>0,"Dragged release fixture never acquired steering");
                data.position=outside;data.pointerCurrentRaycast=RaycastAt(outside,data.pointerId);
                if(order==0){RawSample(stick,TouchPhase.Ended,outside);Dispatch(module,data,false,true);}
                else{Dispatch(module,data,false,true);RawSample(stick,TouchPhase.Ended,outside);}
                Check((input.TouchDirection-direction).LengthSquared<.000001f&&input.KeepLastDirection&&!input.ConsumeImmediateStopRequest(),
                    "Outside release changed an already dragged direction order="+order);
            }
            // A release-only frame does not run UGUI's ProcessDrag. Preserve
            // that behavior even if no prior Moved sample reported the jump.
            for(int order=0;order<2;order++)
            {
                var data=Press(module,stick,input,center,76+order);Vector2 end=center+Vector2.right*50;
                data.position=end;data.pointerCurrentRaycast=RaycastAt(end,data.pointerId);
                if(order==0){RawSample(stick,TouchPhase.Ended,end);Dispatch(module,data,false,true);}
                else{Dispatch(module,data,false,true);RawSample(stick,TouchPhase.Ended,end);}
                Check(input.TouchDirection.LengthSquared==0&&input.ConsumeImmediateStopRequest(),
                    "A release-only displacement invented a drag in one processing order="+order);
            }
        }
        private static void VerifyNonClickRelease(StandaloneInputModule module,VirtualStick stick,GameInput input,Vector2 start,Vector2 end,int id,bool rawFirst)
        {
            var data=Press(module,stick,input,start,id);
            Check(!stick.IsDragging&&!data.dragging&&input.TouchDirection.Y==1,
                "A non-click release fixture began dragging before its target changed");
            data.position=end;data.delta=end-start;data.pointerCurrentRaycast=RaycastAt(end,id);
            Check(data.delta.sqrMagnitude>0&&data.delta.sqrMagnitude<ControlSettings.JoystickDragThresholdPixels*ControlSettings.JoystickDragThresholdPixels&&
                data.pointerCurrentRaycast.gameObject!=data.pointerPressRaycast.gameObject,
                "Non-click release fixture requires an actual changed raw target below the distance threshold");
            Check(ExecuteEvents.GetEventHandler<IPointerClickHandler>(data.pointerCurrentRaycast.gameObject)!=stick.gameObject,
                "Release fixture remained on the wheel click handler");
            if(rawFirst)
            {
                RawSample(stick,TouchPhase.Moved,end);
                Check(stick.IsDragging&&!data.dragging,"Raw-first changed-target movement did not accept before the module");
            }
            module.GetType().GetMethod("ProcessDrag",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(module,new object[]{data});
            Check(data.dragging&&stick.IsDragging&&stick.touchID==id&&data.pointerDrag==stick.gameObject,
                "Real module changed-target drag did not retain the original wheel owner");
            if(!rawFirst)RawSample(stick,TouchPhase.Moved,end);
            V2 direction=input.TouchDirection;
            Check(direction.LengthSquared>0&&!input.TouchCentered&&!input.ConsumeImmediateStopRequest(),
                "Changed-target movement failed to produce steering before the non-click release");
            if(rawFirst){RawSample(stick,TouchPhase.Ended,end);Dispatch(module,data,false,true);}
            else{Dispatch(module,data,false,true);RawSample(stick,TouchPhase.Ended,end);}
            Check(!stick.IsTouching&&input.KeepLastDirection&&(input.TouchDirection-direction).LengthSquared<.000001f&&!input.ConsumeImmediateStopRequest(),
                "A non-wheel release changed accepted steering or generated a stop rawFirst="+rawFirst+" pointer="+id);
        }
        private static void VerifyWheelLongPressDispatch(StandaloneInputModule module,VirtualStick stick,GameInput input,Vector2 start)
        {
            for(int order=0;order<2;order++)
            {
                var data=Press(module,stick,input,start,80+order);
                Set(stick,"pressTime",Time.realtimeSinceStartup-1.01f);RawSample(stick,TouchPhase.Stationary,start);
                Check(!stick.IsDragging&&input.TouchDirection.Y==1,"A stationary long press changed steering before release");
                if(order==0){RawSample(stick,TouchPhase.Ended,start);Dispatch(module,data,false,true);}
                else{Dispatch(module,data,false,true);RawSample(stick,TouchPhase.Ended,start);}
                Check(!stick.IsTouching&&input.TouchDirection.Y==1&&!input.ConsumeImmediateStopRequest(),
                    "A processed stationary long press generated a stop order="+order);
            }
            var exact=Press(module,stick,input,start,82);Set(stick,"pressTime",1f);
            typeof(VirtualStick).GetMethod("UpdateClickNotification",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(stick,new object[]{2f,start});
            Dispatch(module,exact,false,true);
            Check(input.ConsumeImmediateStopRequest(),"The exact one-second wheel deadline suppressed a click");
            var unprocessed=Press(module,stick,input,start,83);Set(stick,"pressTime",Time.realtimeSinceStartup-2f);
            Dispatch(module,unprocessed,false,true);
            Check(input.ConsumeImmediateStopRequest(),"Wheel pointer-up added an elapsed-time check without an ongoing timeout frame");
        }
        private static RaycastResult RaycastAt(Vector2 position,int id)
        {
            var data=new PointerEventData(EventSystem.current){pointerId=id,position=position};
            var hits=new List<RaycastResult>();EventSystem.current.RaycastAll(data,hits);
            return hits.Count==0?new RaycastResult():hits[0];
        }
        private static PointerEventData Press(StandaloneInputModule module,VirtualStick stick,GameInput input,Vector2 position,int id,bool clear=true)
        {
            if(clear)input.Clear();input.SetTouchDirection(new V2(0,1),false);
            var data=new PointerEventData(EventSystem.current){pointerId=id,position=position};
            var hits=new List<RaycastResult>();EventSystem.current.RaycastAll(data,hits);
            Check(hits.Count>0,"Release fixture lost the actual wheel raycast");
            data.pointerCurrentRaycast=hits[0];Dispatch(module,data,true,false);
            Check(stick.touchID==id,"Actual module press did not acquire the wheel owner");
            return data;
        }
        private static void Dispatch(StandaloneInputModule module,PointerEventData data,bool pressed,bool released)
        { typeof(StandaloneInputModule).GetMethod("ProcessTouchPress",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(module,new object[]{data,pressed,released}); }
        private static void RawSample(VirtualStick stick,TouchPhase phase,Vector2 position)
        { typeof(VirtualStick).GetMethod("ProcessTouchSample",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(stick,new object[]{phase,position}); }
        private static T Field<T>(object target,string name)
        { return (T)target.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(target); }
        private static void Set(object target,string name,object value)
        { target.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).SetValue(target,value); }
        internal static Camera PrepareCanvas(ScreenUI ui)
        {
            if(Screen.width<100||Screen.height<100)throw new InvalidOperationException("UI verification requires a nonzero screen");
            GameObject root=Field<GameObject>(ui,"root");
            // ExecuteMethod runs outside Play Mode, so EventSystem's normal
            // OnEnable registration must be completed explicitly by the fixture.
            if(EventSystem.current==null)
            {
                EventSystem events=UnityEngine.Object.FindObjectOfType<EventSystem>();
                typeof(EventSystem).GetMethod("OnEnable",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(events,null);
                EventSystem.current=events;
            }
            typeof(BaseRaycaster).GetMethod("OnEnable",BindingFlags.Instance|BindingFlags.NonPublic)
                .Invoke(root.GetComponent<GraphicRaycaster>(),null);
            var cameraObject=new GameObject("InputVerificationCamera",typeof(Camera));
            Camera camera=cameraObject.GetComponent<Camera>();
            camera.orthographic=true;camera.orthographicSize=Screen.height*.5f;camera.aspect=(float)Screen.width/Screen.height;
            Vector3 screenCenter=new Vector3(Screen.width*.5f,Screen.height*.5f,0);
            camera.transform.position=screenCenter+new Vector3(0,0,-100);camera.nearClipPlane=.1f;camera.farClipPlane=1000;
            camera.pixelRect=new Rect(0,0,Screen.width,Screen.height);
            root.GetComponent<CanvasScaler>().enabled=false;
            Canvas canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.worldCamera=camera;
            // Match Overlay's screen/world coordinates so raw null-camera and
            // EventSystem camera samples use the same local pointer geometry.
            RectTransform rootRect=(RectTransform)root.transform;rootRect.position=screenCenter;rootRect.localScale=Vector3.one;
            rootRect.sizeDelta=new Vector2(Screen.width,Screen.height);
            RectTransform safe=Field<RectTransform>(ui,"safeArea");safe.anchorMin=Vector2.zero;safe.anchorMax=Vector2.one;safe.offsetMin=safe.offsetMax=Vector2.zero;
            Canvas.ForceUpdateCanvases();
            foreach(Graphic graphic in root.GetComponentsInChildren<Graphic>())graphic.Rebuild(CanvasUpdate.PreRender);
            camera.Render();Canvas.ForceUpdateCanvases();
            RectTransform activation=(RectTransform)Field<VirtualStick>(ui,"stickHandler").transform;
            Vector2 start=new Vector2(Mathf.Floor(Screen.width*.25f),Mathf.Floor(Screen.height*.4f));
            float maximumError=0;
            foreach(RectTransform rect in new[]{rootRect,activation})
            foreach(Vector2 point in new[]{start,start+Vector2.right*2f,start+Vector2.right*80f})
            {
                Vector2 rawLocal,eventLocal;
                bool rawMapped=RectTransformUtility.ScreenPointToLocalPointInRectangle(rect,point,null,out rawLocal);
                bool eventMapped=RectTransformUtility.ScreenPointToLocalPointInRectangle(rect,point,camera,out eventLocal);
                float error=(rawLocal-eventLocal).sqrMagnitude;maximumError=Mathf.Max(maximumError,error);
                if(!rawMapped||!eventMapped||error>.00000001f)
                    throw new InvalidOperationException("Input Canvas raw/event camera projection differs: target="+rect.name+
                        " screen="+point+" raw="+rawLocal+" event="+eventLocal);
            }
            Debug.Log("OFFICIAL_INPUT_CANVAS_PROJECTION PASS samples=6 maxSquaredError="+maximumError);
            return camera;
        }
        internal static void DestroyUI(ScreenUI ui)
        {
            if(ui==null)return;
            GameObject root=Field<GameObject>(ui,"root");
            typeof(BaseRaycaster).GetMethod("OnDisable",BindingFlags.Instance|BindingFlags.NonPublic)
                .Invoke(root.GetComponent<GraphicRaycaster>(),null);
            UnityEngine.Object.DestroyImmediate(root);
            var sprites=Field<Dictionary<string,Sprite>>(ui,"art");
            foreach(Sprite sprite in sprites.Values)if(sprite!=null)UnityEngine.Object.DestroyImmediate(sprite);
            sprites.Clear();
        }
        private static void ResetSettingsCache()
        { typeof(ControlSettings).GetField("percentageSettingsMigrated",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,false); }
        private static string Argument(string key)
        { string[] args=Environment.GetCommandLineArgs();for(int i=0;i+1<args.Length;i++)if(args[i]==key)return args[i+1];return null; }
    }
}
