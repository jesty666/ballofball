using System;
using Ball.Domain;
using Ball.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Ball.Editor
{
    public static class GameplayRegression
    {
        private static void Check(bool condition,string message) { if(!condition) throw new Exception(message); }
        public static void VerifyMovementOnly()
        { VerifyMovement();Debug.Log("BALL_MOVEMENT_ONLY_REGRESSION PASSED"); }
        public static void Verify()
        {
            VerifyReadModelContract();
            VerifySceneRosterContract();
            VerifyTeams();
            VerifyTeamCapacity();
            VerifyTeamAIDecision();
            VerifyBotTactics();
            VerifyBotMovementMatchesPlayer();
            VerifyMatchClock();
            VerifyMovement();
            VerifyNativeMainActionClock();
            VerifyNativeMainProtectedSpring();
            VerifyNativeMainSavedDirection();
            VerifyNativeMainMergeScheduling();
            VerifyProjectileBorders();
            VerifyProjectileDistance();
            VerifyNativeMainProjectileBirth();
            VerifyCrossFeed(); VerifyIngestion();
            VerifyVisualRadius();
            VerifySporeIngestion();
            VerifyViruses();
            VerifyRespawnDelay();
            VerifyRespawnCamera();
            VerifyCameraKeepsOwnedFragmentsVisible();
            VerifyCameraExpansionIsContinuous();
            VerifyVisibleFoodCache();
            VerifyIngestionMassCap();
            VerifyDecaySporeFloor();
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,foodCount:0,players:1));
            for(int i=0;i<sim.Viruses.Length;i++) sim.Viruses[i]=new V2(10,10);
            float total=sim.PlayerMass[0];
            sim.Step(new PlayerCommand {Direction=new V2(1,0)});
            sim.Step(new PlayerCommand { Direction=new V2(1,0),Split=true });
            Check(sim.Bodies[0].Active&&sim.Bodies[1].Active,"Split did not create two bodies");
            Check(sim.Bodies[0].Mass+sim.Bodies[1].Mass==total,"Split lost mass");
            Check(sim.Bodies[0].Generation!=sim.Bodies[1].Generation,"Split reused presentation identity");
            Check(sim.Bodies[1].Position.X>sim.Bodies[0].Position.X,"Split failed to launch forward");
            sim.Bodies[0].Position=sim.Bodies[0].Previous=new V2(100,100);
            sim.Bodies[1].Position=sim.Bodies[1].Previous=new V2(100,120);
            sim.Bodies[0].Velocity=sim.Bodies[0].LastVelocity=new V2(1,0);
            sim.Bodies[1].Velocity=sim.Bodies[1].LastVelocity=new V2(1,0);
            sim.Step(new PlayerCommand { Direction=new V2(1,0),Feed=true });
            int count=0; float mass=0; int first=-1;
            for(int i=0;i<sim.Pellets.Length;i++) if(sim.Pellets[i].Active) { count++; mass+=sim.Pellets[i].Mass; if(first<0) first=i; }
            Check(count==2&&mass==28,"Feed must emit once per fragment");
            Check(sim.StaticFoodVersion==0,"Spore birth invalidated static bean mesh cache");
            Check(Math.Abs(sim.PlayerMass[0]+mass-total)<.001f,"Feed mass conservation failed");
            float x=sim.Pellets[first].Position.X;
            float expectedSpeed=(IngestionRules.Radius(14)+7)*5*.865f;
            Check(Math.Abs(sim.Pellets[first].Velocity.X-expectedSpeed)<.001f,"Feed launch does not match BallPlayer::Feed plus Move");
            sim.Step(new PlayerCommand { Direction=new V2(1,0),Feed=true });
            Check(sim.Pellets[first].Position.X>x,"Spore has no ballistic motion");
            int after=0; foreach(Pellet p in sim.Pellets) if(p.Active) after++;
            Check(after==count,"Held feed bypassed cadence");
            for(int i=0;i<600;i++) sim.Step(new PlayerCommand());
            int fragments=0; foreach(Body b in sim.Bodies) if(b.Active) fragments++;
            Check(fragments==1,"Released fragments did not rejoin after their native merge deadlines");
            VerifyInput();
            UnityEngine.Debug.Log("BALL_GAMEPLAY_REGRESSION PASSED");
        }
        public static void VerifyInputOnly()
        { VerifyInput();Debug.Log("BALL_INPUT_ONLY_REGRESSION PASSED"); }
        private static void VerifyInput()
        {
            string[] keys={"controls.fixed","controls.joystickSensitivity","controls.joystickResponseSpeed","controls.percentageSettingsVersion"};
            var saved=new System.Collections.Generic.Dictionary<string,int?>();
            foreach(string key in keys)saved[key]=PlayerPrefs.HasKey(key)?PlayerPrefs.GetInt(key):(int?)null;
            EventSystem oldEvents=EventSystem.current;
            int oldThreshold=oldEvents==null?0:oldEvents.pixelDragThreshold;
            ScreenUI ui=null;Camera camera=null;
            try
            {
                ControlSettings.FixedStick=false;
                var input=new GameInput();ui=new ScreenUI();ui.Gameplay(input,()=>{});
                camera=OfficialInputVerification.PrepareCanvas(ui);
                var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                var stick=(VirtualStick)typeof(ScreenUI).GetField("stickHandler",flags).GetValue(ui);
                var hold=((RectTransform)typeof(ScreenUI).GetField("feedRect",flags).GetValue(ui)).GetComponent<HoldButton>();
                var activation=(RectTransform)stick.transform;
                Vector2 start=new Vector2(Screen.width*.25f,Screen.height*.4f),localStart;
                Check(RectTransformUtility.ScreenPointToLocalPointInRectangle(activation,start,camera,out localStart),
                    "Actual wheel activation surface did not map the pointer to local coordinates");
                float travel=stick.Ring.rect.width*(90f/138f);
                Func<float,Vector2> at=x=>RectTransformUtility.WorldToScreenPoint(camera,activation.TransformPoint(localStart+new Vector2(x,0)));
                var pointer=new PointerEventData(EventSystem.current) { pointerId=1,position=start };
                var hits=new System.Collections.Generic.List<RaycastResult>();EventSystem.current.RaycastAll(pointer,hits);
                Check(hits.Count>0&&stick.CanBeginAt(start,1),"Actual EventSystem did not expose the wheel activation surface");
                pointer.pointerPressRaycast=pointer.pointerCurrentRaycast=hits[0];
                hold.OnPointerDown(pointer); Check(input.FeedHeld,"Feed hold did not engage");
                input.Clear(); Check(!input.FeedHeld,"Input clear retained feed hold");
                hold.OnPointerDown(new PointerEventData(EventSystem.current) {pointerId=2});
                Check(input.FeedHeld,"New touch remained blocked after input clear");
                hold.OnPointerUp(pointer); Check(input.FeedHeld,"Stale release cleared newer feed touch");
                input.Clear();
                stick.OnPointerDown(pointer);pointer.position=at(travel*.75f);stick.OnDrag(pointer);
                Check(stick.IsDragging&&Math.Abs(input.TouchDirection.X-.75f)<.001f,"Actual wheel geometry did not produce the expected partial direction");
                stick.OnPointerUp(new PointerEventData(EventSystem.current) { pointerId=2 });
                Check(Math.Abs(input.TouchDirection.X-.75f)<.001f&&!input.TouchCentered,"Unrelated touch cleared stick");
                stick.OnPointerUp(pointer); Check(Math.Abs(input.TouchDirection.X-.75f)<.001f&&!input.TouchCentered,"Stick release did not preserve the native steering vector");
                var releaseCommand=input.Consume(null,new V2());
                var releaseSim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
                Array.Clear(releaseSim.VirusActive,0,releaseSim.VirusActive.Length);
                float releaseX=releaseSim.Bodies[0].Position.X;
                releaseSim.Step(releaseCommand); releaseSim.Step(releaseCommand);
                Check(releaseSim.Bodies[0].Position.X>releaseX,"Released stick did not keep the last steering direction");
                var retained = new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
                Array.Clear(retained.VirusActive,0,retained.VirusActive.Length);
                retained.Step(new PlayerCommand { Direction = new V2(1,0) });
                float retainedX = retained.Bodies[0].Position.X;
                retained.Step(new PlayerCommand { KeepLastDirection = true });
                Check(retained.Bodies[0].Position.X > retainedX,"Release retention flag did not preserve movement after a zero sample");
                pointer.position=start; stick.OnPointerDown(pointer);
                Check(Math.Abs(input.TouchDirection.X-.75f)<.001f&&!input.TouchCentered,
                    "A pending wheel press cleared the previous steering target");
                pointer.position=at(travel*1.25f); stick.OnDrag(pointer);
                Check(Math.Abs(input.TouchDirection.X-1)<.001f,"Stick travel did not reach full strength");
                pointer.position=at(4); stick.OnDrag(pointer);
                Check(Math.Abs(input.TouchDirection.X-4/travel)<.001f&&!input.TouchCentered,
                    "An active small drag acquired an extra normalized dead zone");
                pointer.position=at(9); stick.OnDrag(pointer);
                Check(Math.Abs(input.TouchDirection.X-9/travel)<.001f&&!input.TouchCentered,
                    "An active near-center drag lost its proportional direction");
                pointer.position=at(16.875f); stick.OnDrag(pointer);
                Check(input.TouchDirection.LengthSquared>0&&!input.TouchCentered&&input.TargetRelativeFeed,
                    "A wheel drag left the native target-relative feed path");
                pointer.position=at(9); stick.OnDrag(pointer);
                Check(Math.Abs(input.TouchDirection.X-9/travel)<.001f&&!input.TouchCentered,
                    "Returning an active drag near center generated a click-stop");
                hold.OnPointerDown(new PointerEventData(EventSystem.current) { pointerId=2 });
                var draggedCommand = input.Consume(null,new V2());
                Check(!draggedCommand.CenteredFeed&&draggedCommand.TargetRelativeFeed&&draggedCommand.Feed,
                    "A second-finger feed lost active wheel direction intent");
                hold.OnPointerUp(new PointerEventData(EventSystem.current) { pointerId=2 });
                stick.OnPointerUp(pointer);
                input.FeedHeld=true;
                var releasedDragCommand=input.Consume(null,new V2());
                Check(!releasedDragCommand.CenteredFeed&&Math.Abs(releasedDragCommand.Direction.X-9/travel)<.001f&&releasedDragCommand.KeepLastDirection,
                    "Releasing a small accepted drag stopped its latched steering");
                input.FeedHeld=false;
                // A centered tap is an explicit stop. It must clear the
                // previous latched heading when the pointer is released.
                stick.OnPointerUp(pointer);
                pointer.position=start; stick.OnPointerDown(pointer);
                Check(Math.Abs(input.TouchDirection.X-9/travel)<.001f&&!input.TouchCentered,"A pending tap cleared latched steering before click");
                hits.Clear();EventSystem.current.RaycastAll(pointer,hits);
                Check(hits.Count>0&&hits[0].gameObject==pointer.pointerPressRaycast.gameObject,"Centered tap fixture changed its original raw target");
                pointer.pointerCurrentRaycast=hits[0];
                stick.OnPointerUp(pointer);stick.OnPointerClick(pointer);
                Check(input.TouchDirection.LengthSquared==0&&input.TouchCentered&&!input.KeepLastDirection,
                    "Centered release restored the previous steering vector");
                var stoppedCommand=input.Consume(null,new V2());
                Check(stoppedCommand.CenteredFeed&&stoppedCommand.Direction.LengthSquared==0&&!stoppedCommand.KeepLastDirection,
                    "Centered stop emitted a stale movement command");
                pointer.position=start; stick.OnPointerDown(pointer);
                pointer.position=at(Mathf.Max(40,ControlSettings.JoystickDragThresholdPixels+1)); stick.OnDrag(pointer);
                Check(input.TouchDirection.LengthSquared>0&&!input.TouchCentered,"Intentional movement was swallowed after the screen drag threshold");
                var slightDragCommand=input.Consume(null,new V2());
                Check(slightDragCommand.Direction.LengthSquared>0 && slightDragCommand.TargetRelativeFeed,
                    "A slight wheel drag left the native target-relative feed path");
                pointer.position=at(65); stick.OnDrag(pointer);
                var mediumDragCommand=input.Consume(null,new V2());
                Check(mediumDragCommand.Direction.LengthSquared>0 && mediumDragCommand.TargetRelativeFeed,
                    "A medium wheel drag left the native target-relative feed path");
                pointer.position=at(85); stick.OnDrag(pointer);
                var outerDragCommand=input.Consume(null,new V2());
                Check(outerDragCommand.Direction.LengthSquared>0 && outerDragCommand.TargetRelativeFeed,
                    "An outer wheel drag left the native target-relative feed path");
                input.Clear(); Check(input.TouchDirection.LengthSquared==0,"Pause failed to reset stick");
                pointer.position=new Vector2(Screen.width*.75f,start.y); stick.OnPointerDown(pointer);
                pointer.position+=new Vector2(travel*1.25f,0); stick.OnDrag(pointer);
                Check(input.TouchDirection.LengthSquared==0&&!input.TouchCentered,"Right half activated joystick");
                pointer.position=start; stick.OnPointerDown(pointer);
                pointer.position=at(travel*1.25f); stick.OnDrag(pointer);
                var rightPointer=new PointerEventData(EventSystem.current) { pointerId=2,position=new Vector2(Screen.width*.75f,start.y) };
                stick.OnPointerDown(rightPointer); stick.OnPointerUp(rightPointer);
                Check(Math.Abs(input.TouchDirection.X-1)<.001f&&!input.TouchCentered,"Right half stole active joystick");
                var blockedPointer=new PointerEventData(EventSystem.current) { pointerId=3,position=start };
                stick.OnPointerDown(blockedPointer); stick.OnDrag(blockedPointer); stick.OnPointerUp(blockedPointer);
                Check(stick.touchID==pointer.pointerId&&Math.Abs(input.TouchDirection.X-1)<.001f,
                    "A second left-side touch stole the active joystick");
                stick.OnPointerUp(pointer);
                input.Clear();
                input.QueueSplit(); Check(input.Consume(null,new V2()).Split,"Split command missing");
                Check(!input.Consume(null,new V2()).Split,"Split command repeated on catch-up tick");
            }
            finally
            {
                OfficialInputVerification.DestroyUI(ui);
                if(camera!=null)UnityEngine.Object.DestroyImmediate(camera.gameObject);
                if(oldEvents==null&&EventSystem.current!=null)
                {
                    var events=EventSystem.current;
                    typeof(EventSystem).GetMethod("OnDisable",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(events,null);
                    UnityEngine.Object.DestroyImmediate(events.gameObject);
                }
                else if(oldEvents!=null)oldEvents.pixelDragThreshold=oldThreshold;
                foreach(var pair in saved){if(pair.Value.HasValue)PlayerPrefs.SetInt(pair.Key,pair.Value.Value);else PlayerPrefs.DeleteKey(pair.Key);}
                PlayerPrefs.Save();
                typeof(ControlSettings).GetField("percentageSettingsMigrated",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic).SetValue(null,false);
            }
        }

        private static void VerifyDecaySporeFloor()
        {
            foreach(var schedule in new[]{InteractionSchedule.LegacyGlobal,InteractionSchedule.MainPerBallV1})
            foreach(var decay in new[]{DecayPolicy.Legacy,DecayPolicy.SporeFloor30})
            {
                var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:31,
                    minimumViruses:0,interactions:schedule,decay:decay));
                for(int i=0;i<4000;i++)sim.Step(new PlayerCommand());
                if(decay==DecayPolicy.Legacy)
                    Check(sim.PlayerMass[0]<IngestionRules.MinimumMassToEatSpore,
                        "Historical decay unexpectedly acquired the spore floor");
                else
                {
                    Check(sim.PlayerMass[0]>=IngestionRules.MinimumMassToEatSpore-.001f,
                        "Mass decay crossed the minimum spore-eating floor");
                    Check(IngestionRules.CanEat(sim.PlayerMass[0],new V2(100,100),14,new V2(100,100)),
                        "Decay floor no longer permits eating a 14-point spore");
                }
            }
        }

        public static void VerifyCameraOnly()
        {
            VerifyRespawnCamera();
            VerifyCameraKeepsOwnedFragmentsVisible();
            VerifyCameraExpansionIsContinuous();
            UnityEngine.Debug.Log("BALL_CAMERA_VERIFY PASSED");
        }

        private static void VerifyReadModelContract()
        {
            var simulation = new MatchSimulation(new MatchConfig(GameMode.Practice, foodCount: 0, players: 1));
            IMatchReadModel view = simulation;
            Check(view.Bodies.Length == simulation.Bodies.Length, "Read model did not expose body storage");
            Check(view.Pellets.Length == simulation.Pellets.Length, "Read model did not expose pellet storage");
            Check(view.Team(0) == 0, "Read model team lookup changed");
        }

        private static void VerifyNativeMainActionClock()
        {
            // Independent main FixedScene ARM64 SetScore -> RawSqrt ->
            // ResetTogetherTime oracle: mass 50 -> radiusRaw 1572860 ->
            // 20999ms. Its float physics radius rounds to 1.5 instead.
            // ExecSyncMsg dispatches the first action at the previous clock
            // zero, then Scene::Update advances to frame 1 / 40ms.
            var split = new MatchSimulation(new MatchConfig(GameMode.Practice, players:1, foodCount:0, playerStartMass:100));
            Array.Clear(split.VirusActive, 0, split.VirusActive.Length);
            split.Bodies[0].Velocity = new V2(1,0);
            split.Step(new PlayerCommand { Direction=new V2(1,0), Split=true });
            Check(Math.Abs(split.Bodies[0].MergeAt-20.999f)<.0001f &&
                Math.Abs(split.Bodies[1].MergeAt-20.999f)<.0001f,
                "Main ResetTogetherTime did not retain 14 seconds per radius in integer milliseconds");

            // Real native counterexample: using float radius for mass 690
            // produces 75561ms and delays readiness from tick 1889 to 1890.
            var crossing = new MatchSimulation(new MatchConfig(GameMode.Practice, players:1, foodCount:0, playerStartMass:1380));
            Array.Clear(crossing.VirusActive, 0, crossing.VirusActive.Length);
            crossing.Bodies[0].Velocity = new V2(1,0);
            crossing.Step(new PlayerCommand {Direction=new V2(1,0), Split=true});
            Check(Math.Abs(crossing.Bodies[1].MergeAt-75.560f)<.0001f,
                "Native mass-to-radius clock chain moved the mass-690 readiness to the next fixed tick");

            foreach (float deadline in new[]{.039f, .040f, .041f})
            {
                var merge = new MatchSimulation(new MatchConfig(GameMode.Practice, players:1, foodCount:0));
                Array.Clear(merge.VirusActive, 0, merge.VirusActive.Length);
                merge.Bodies[0] = new Body {Active=true, Owner=0, Mass=100,
                    Position=new V2(125,125), Previous=new V2(125,125), MergeAt=deadline};
                merge.Bodies[1] = new Body {Active=true, Owner=0, Mass=50,
                    Position=new V2(125,125), Previous=new V2(125,125), MergeAt=deadline, Generation=2};
                merge.Step(new PlayerCommand());
                Check(merge.Bodies[1].Active == (deadline>.040f),
                    "Main Move deadline equality did not follow its unsigned <= millisecond gate");
            }
        }

        private static void VerifyNativeMainMergeScheduling()
        {
            // Two complete original main Move calls: mass100 at (100,100),
            // mass50 at (101.7,100), ready deadlines and current velocity10.
            // First Move enters near; second Move merges before integration.
            // Keep float motion here: compare the confirmed timing window,
            // not the entire native fixed-point trajectory/owner speed path.
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            Array.Clear(simulation.VirusActive,0,simulation.VirusActive.Length);
            simulation.Bodies[0]=new Body {Active=true,Owner=0,Mass=100,
                Position=new V2(100,100),Previous=new V2(100,100),Velocity=new V2(10,0),MergeAt=0,Generation=1};
            simulation.Bodies[1]=new Body {Active=true,Owner=0,Mass=50,
                Position=new V2(101.7f,100),Previous=new V2(101.7f,100),MergeAt=0,Generation=2};
            Check(!IngestionRules.CanMerge(100,simulation.Bodies[0].Position,50,simulation.Bodies[1].Position),
                "Half-step merge fixture starts inside the near gate");
            simulation.Step(new PlayerCommand {Direction=new V2(.7f,0)});
            Check(simulation.Bodies[0].Active&&!simulation.Bodies[1].Active&&simulation.Bodies[0].Mass==150,
                "Second half-step did not merge a pair brought near by the first");
            Check(Math.Abs(simulation.Bodies[0].MergeAt-20.317f)<.0001f,
                "Half-step merge did not preserve the original mass150 renewal deadline");
        }

        private static void VerifyNativeMainProtectedSpring()
        {
            // Original main Move prefix 0xb17b0..0xb1ea4, true RawSqrt/GOT,
            // r=1, sibling on +X, both protected. Only allocation/copy/free
            // boundaries are stubbed in native-movement-structure.json.
            float[] gaps={-.5f,-.2f,-.1f,0f,.1f,.19f,.2f,.21f};
            float[] nativeForces={-1.399998665f,-.800003052f,-.600002289f,-.399999619f,
                -.200002670f,-.020002365f,-.000001907f,0f};
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            var separation=typeof(MatchSimulation).GetMethod("OwnSeparation",flags);
            float mass=(1f-.15f)/.042f;
            for(int sample=0;sample<gaps.Length;sample++)
            {
                var simulation=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:mass));
                Array.Clear(simulation.VirusActive,0,simulation.VirusActive.Length);
                simulation.Bodies[0].Position=simulation.Bodies[0].Previous=new V2(125,125);
                simulation.Bodies[0].MergeAt=100;
                simulation.Bodies[1]=new Body {Active=true,Owner=0,Mass=mass,
                    Position=new V2(127+gaps[sample],125),Previous=new V2(127+gaps[sample],125),MergeAt=100,Generation=2};
                V2 force=(V2)separation.Invoke(simulation,new object[]{0});
                // Motion stays float: this tolerance covers translated
                // positions and normalization, not a reversed spring sign.
                Check(Math.Abs(force.X-nativeForces[sample])<.0001f&&Math.Abs(force.Y)<.000001f,
                    "Protected sibling spring differs from original main Move sample="+sample);
                if(gaps[sample]==0)
                {
                    simulation.Step(new PlayerCommand());
                    Check(simulation.Bodies[0].Position.X<125&&simulation.Bodies[1].Position.X>127,
                        "Touching protected siblings attracted instead of separating during movement");
                }
            }
        }

        private static void VerifyNativeMainSavedDirection()
        {
            // Full original main Move: mass100/current(0,.1)/saved(1,0),
            // strength .01 and target(125,145). After two Q20 half steps:
            // velocity=(0,.388038635), saved remains (1,0).
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(simulation.VirusActive,0,simulation.VirusActive.Length);
            simulation.Bodies[0].Position=simulation.Bodies[0].Previous=new V2(125,125);
            simulation.Bodies[0].Velocity=new V2(0,.1f);
            simulation.Bodies[0].LastVelocity=new V2(1,0);
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            ((V2[])typeof(MatchSimulation).GetField("directions",flags).GetValue(simulation))[0]=new V2(0,.01f);
            ((V2[])typeof(MatchSimulation).GetField("movementTargets",flags).GetValue(simulation))[0]=new V2(125,145);
            typeof(MatchSimulation).GetProperty("Tick").SetValue(simulation,1,null);
            typeof(MatchSimulation).GetMethod("MoveBodies",flags).Invoke(simulation,null);
            Check(Math.Abs(simulation.Bodies[0].Velocity.Y-.388038635f)<.0001f&&
                simulation.Bodies[0].LastVelocity.X==1&&simulation.Bodies[0].LastVelocity.Y==0,
                "Slow main movement replaced the saved feed heading below speed one");
            simulation.Step(new PlayerCommand {Feed=true,CenteredFeed=true});
            int emitted=0;
            foreach(Pellet pellet in simulation.Pellets) if(pellet.Active)
            {
                emitted++;
                Check(pellet.Velocity.X>0&&Math.Abs(pellet.Velocity.Y)<.00001f,
                    "Near-center feed followed the tiny current velocity instead of the native saved heading");
            }
            Check(emitted==1,"Saved-heading feed fixture failed to emit");
        }

        private static void VerifyMatchClock()
        {
            var clock = new MatchClock();
            clock.Add(0.10f);
            Check(clock.CanStep(), "Clock did not accumulate a fixed step");
            clock.ConsumeStep();
            Check(Math.Abs(clock.Accumulator - 0.06f) < .0001f, "Clock consumed the wrong step");
            clock.Add(1f);
            Check(Math.Abs(clock.Accumulator - MatchClock.MaxAccumulation) < .0001f, "Clock did not cap catch-up debt");
            clock.Reset();
            Check(clock.Accumulator == 0f && !clock.CanStep(), "Clock reset left stale debt");
        }
        private static void VerifyIngestionMassCap()
        {
            var food=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:1,playerStartMass:30000));
            Array.Clear(food.VirusActive,0,food.VirusActive.Length);
            food.Pellets[0]=new Pellet {Active=true,Mass=1,Position=food.Bodies[0].Position};
            food.Pellets[1]=new Pellet {Active=true,Mass=14,Position=food.Bodies[0].Position};
            food.Step(new PlayerCommand());
            Check(food.Bodies[0].Mass==30000&&!food.Pellets[0].Active&&!food.Pellets[1].Active,"Food ingestion exceeded native maxBallScore or stopped consuming at cap");
            var enemy=new MatchSimulation(new MatchConfig(GameMode.Free,players:2,foodCount:0));
            Array.Clear(enemy.VirusActive,0,enemy.VirusActive.Length);
            for(int i=0;i<51;i++)
            {
                enemy.Bodies[0].Position=new V2(30,30); enemy.Bodies[16].Position=new V2(220,220);
                enemy.Step(new PlayerCommand());
            }
            enemy.Bodies[0].Mass=29990; enemy.Bodies[16].Mass=100;
            enemy.Bodies[0].Position=enemy.Bodies[16].Position=new V2(125,125);
            enemy.Step(new PlayerCommand());
            Check(enemy.Bodies[0].Mass==30000&&!enemy.Bodies[16].Active,"Enemy ingestion exceeded native maxBallScore");
        }
        private static void VerifyRespawnCamera()
        {
            bool original=AppearanceSettings.SmoothRespawn;
            try
            {
                foreach(bool smooth in new[]{false,true})
                {
                    AppearanceSettings.SmoothRespawn=smooth;
                    var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:2850));
                    Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
                    var renderer=new WorldRenderer();
                    try
                    {
                        renderer.Render(sim,1,.02f); int version=sim.SpawnVersions[0];
                        sim.Bodies[1]=sim.Bodies[0];
                        sim.Bodies[1].Position=sim.Bodies[1].Previous=new V2(220,220);
                        sim.Bodies[1].Generation++;
                        renderer.Render(sim,1,.02f);
                        sim.Bodies[1].Active=false;
                        sim.Bodies[0].Active=false; sim.Step(new PlayerCommand());
                        Check(sim.RespawnRemaining(0)>2.99f,"Respawn UI deadline missing");
                        renderer.Render(sim,1,.02f);
                        for(int i=0;i<75;i++) sim.Step(new PlayerCommand());
                        Check(sim.SpawnVersions[0]==version+1,"Respawn identity did not advance");
                        sim.Bodies[0].Position=sim.Bodies[0].Previous=new V2(220,30);
                        sim.Bodies[0].Previous=new V2(20,220);
                        int rebuilds=renderer.FoodMeshRebuilds;
                        float beforeRespawnSize=renderer.Camera.orthographicSize;
                        renderer.Render(sim,.1f,.02f);
                        float localRespawnDistance=(renderer.Camera.transform.position-new Vector3(220,30,-10)).magnitude;
                        Check(localRespawnDistance<.001f,"Respawn camera did not re-anchor at the spawn point");
                        Check(renderer.Camera.orthographicSize<beforeRespawnSize*1.75f,"Respawn camera zoomed out to cover the death-to-spawn corridor");
                        Check(renderer.Camera.orthographicSize<=16f*1.12f+.001f,"Respawn camera retained the distant death view scale");
                        sim.Bodies[0].Previous=sim.Bodies[0].Position;
                        for(int i=0;i<50;i++)
                        {
                            renderer.Render(sim,1,.02f);
                            Check((renderer.Camera.transform.position-new Vector3(220,30,-10)).sqrMagnitude<.00001f,
                                "Respawn camera moved away from the local spawn during its zoom transition");
                        }
                        for(int i=0;i<80;i++)
                        {
                            renderer.Render(sim,1,.02f);
                            Check(renderer.Camera.orthographicSize<=16f*1.12f+.001f,"Respawn camera reused pre-death zoom overshoot");
                        }
                        Check((renderer.Camera.transform.position-new Vector3(220,30,-10)).sqrMagnitude<.00001f,"Respawn camera transition did not finish");
                        Check(sim.RespawnRemaining(0)==0,"Living player retained respawn countdown");
                        Check(renderer.FoodMeshRebuilds-rebuilds<=1,"Camera travel repeatedly rebuilt unchanged food geometry");
                        sim.Bodies[0].Active=false;
                        renderer.Render(sim,.1f,.02f);
                        sim.Bodies[0].Active=true;
                        sim.Bodies[0].Position=new V2(30,200);
                        sim.Bodies[0].Previous=new V2(220,30);
                        renderer.Render(sim,.1f,.02f);
                        Check((renderer.Camera.transform.position-new Vector3(30,200,-10)).sqrMagnitude<.00001f,
                            "Revival without a version update interpolated from the death point");
                        sim.Bodies[0].Position=sim.Bodies[0].Previous=new V2(220,30);
                        if(smooth)
                        {
                            sim.SpawnVersions[0]++;
                            renderer.Render(sim,1,.02f);
                            float beforeSplit=renderer.Camera.orthographicSize;
                            sim.Bodies[1]=sim.Bodies[0];
                            sim.Bodies[1].Position=sim.Bodies[1].Previous=new V2(220,70);
                            sim.Bodies[1].Generation++;
                            renderer.Render(sim,1,.02f);
                            Check(Mathf.Abs(renderer.Camera.orthographicSize-beforeSplit)<2,
                                "An immediate split bypassed the respawn zoom transition");
                            for(int i=0;i<100;i++)renderer.Render(sim,1,.02f);
                            Check(Mathf.Abs(renderer.Camera.transform.position.y-70)+BodyVisualState.DisplayRadius(sim.Bodies[1].Mass)
                                <=renderer.Camera.orthographicSize+.001f,"Respawn zoom did not settle on the new split bounds");
                        }
                        Debug.Log("BALL_RESPAWN_CAMERA smooth="+smooth+" food_rebuilds="+(renderer.FoodMeshRebuilds-rebuilds));
                    }
                    finally { renderer.Dispose(); }
                }
            }
            finally { AppearanceSettings.SmoothRespawn=original; }
        }
        private static void VerifyCameraKeepsOwnedFragmentsVisible()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
            Body large=sim.Bodies[0]; large.Active=true; large.Owner=0; large.Mass=1200;
            large.Position=large.Previous=new V2(125,72); large.Generation=1; sim.Bodies[0]=large;
            Body small=large; small.Mass=25; small.Position=small.Previous=new V2(125,178); small.Generation=2; sim.Bodies[1]=small;
            var renderer=new WorldRenderer();
            try
            {
                renderer.Render(sim,1,.02f);
                float halfY=renderer.Camera.orthographicSize;
                float halfX=halfY*Mathf.Max(.1f,renderer.Camera.aspect);
                for(int i=0;i<2;i++)
                {
                    Body body=sim.Bodies[i]; float radius=BodyVisualState.DisplayRadius(body.Mass);
                    float dx=Mathf.Abs(body.Position.X-renderer.Camera.transform.position.x)+radius;
                    float dy=Mathf.Abs(body.Position.Y-renderer.Camera.transform.position.y)+radius;
                    Check(dx<=halfX+.001f&&dy<=halfY+.001f,"Camera clipped an owned fragment after a vertical split");
                }
                // A horizontal spread exercises the aspect-ratio branch too.
                large.Position=large.Previous=new V2(48,125); sim.Bodies[0]=large;
                small.Position=small.Previous=new V2(202,125); sim.Bodies[1]=small;
                renderer.Render(sim,1,.02f);
                halfY=renderer.Camera.orthographicSize; halfX=halfY*Mathf.Max(.1f,renderer.Camera.aspect);
                for(int i=0;i<2;i++)
                {
                    Body body=sim.Bodies[i]; float radius=BodyVisualState.DisplayRadius(body.Mass);
                    Check(Mathf.Abs(body.Position.X-renderer.Camera.transform.position.x)+radius<=halfX+.001f,
                        "Camera clipped an owned fragment after a horizontal split");
                }
            }
            finally { renderer.Dispose(); }
        }
        private static void VerifyCameraExpansionIsContinuous()
        {
            foreach(int fps in new[]{30,60,90,120,144})
            foreach(bool horizontal in new[]{false,true})
            {
                var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
                Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
                V2 axis=horizontal?new V2(1,0):new V2(0,1);
                V2 origin=new V2(125,125);
                Body large=sim.Bodies[0]; large.Mass=900; large.Generation=1;
                large.Position=large.Previous=origin; sim.Bodies[0]=large;
                Body small=large; small.Mass=25; small.Generation=2;
                small.Position=small.Previous=origin+axis*17; sim.Bodies[1]=small;
                var renderer=new WorldRenderer();
                try
                {
                    renderer.Camera.aspect=16f/9f;
                    float delta=1f/fps;
                    renderer.Render(sim,1,delta);
                    float initial=renderer.Camera.orthographicSize, previous=initial, peakStep=0;
                    // 25 Hz authoritative positions, rendered at four display
                    // rates. Both balls move; the smaller one pulls ahead.
                    for(int frame=1;frame<=fps*6;frame++)
                    {
                        float time=frame*delta;
                        int tick=Mathf.FloorToInt(time/.04f);
                        float before=tick*.04f, after=before+.04f, alpha=(time-before)/.04f;
                        large.Previous=origin+axis*(before*3); large.Position=origin+axis*(after*3);
                        small.Previous=origin+axis*(17+before*10); small.Position=origin+axis*(17+after*10);
                        sim.Bodies[0]=large; sim.Bodies[1]=small;
                        renderer.Render(sim,alpha,delta);
                        float current=renderer.Camera.orthographicSize;
                        Check(current+0.0001f>=previous,"Camera view contracted during continuous separation");
                        Check(current-previous<=12f*delta,"Camera view snapped during ordinary fragment movement");
                        if(frame>fps*2) Check(current-previous>.0001f,"Expanding camera stalled between snapshots");
                        peakStep=Mathf.Max(peakStep,current-previous);
                        foreach(Body body in new[]{large,small})
                        {
                            V2 point=body.Previous+(body.Position-body.Previous)*alpha;
                            float radius=BodyVisualState.DisplayRadius(body.Mass);
                            Check(Mathf.Abs(point.Y-renderer.Camera.transform.position.y)+radius<=current+.001f &&
                                Mathf.Abs(point.X-renderer.Camera.transform.position.x)+radius<=current*renderer.Camera.aspect+.001f,
                                "Continuous expansion clipped an owned fragment");
                        }
                        previous=current;
                    }
                    Check(previous>initial+5,"Expansion fixture did not grow the camera view");
                    // Stop, then remove the child. The camera must converge
                    // without retaining a stale maximum or jumping inward.
                    large.Previous=large.Position; small.Previous=small.Position;
                    sim.Bodies[0]=large; sim.Bodies[1]=small;
                    for(int frame=0;frame<fps*2;frame++) renderer.Render(sim,1,delta);
                    previous=renderer.Camera.orthographicSize;
                    sim.Bodies[1].Active=false;
                    float singleRadius=BodyVisualState.DisplayRadius(large.Mass);
                    float singleView=Mathf.Min(singleRadius*Mathf.Max(8/Mathf.Sqrt(singleRadius),1.5f),100);
                    renderer.Render(sim,1,delta);
                    Check(renderer.Camera.orthographicSize<previous && renderer.Camera.orthographicSize>singleView,
                        "Removed fragment did not start a smooth camera contraction");
                    for(int frame=0;frame<fps*2;frame++) renderer.Render(sim,1,delta);
                    Check(Mathf.Abs(renderer.Camera.orthographicSize-singleView)<.02f,"Camera retained an obsolete expanded view");
                    Debug.Log("BALL_CAMERA_CONTINUITY fps="+fps+" horizontal="+horizontal+" peak_step="+peakStep.ToString("F4"));
                }
                finally { renderer.Dispose(); }
            }
            VerifyOfficialCameraResponse();
        }
        private static void VerifyOfficialCameraResponse()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
            sim.Bodies[0].Mass=900; sim.Bodies[0].Position=sim.Bodies[0].Previous=new V2(125,125);
            sim.Bodies[1]=sim.Bodies[0]; sim.Bodies[1].Mass=25; sim.Bodies[1].Generation++;
            sim.Bodies[1].Position=sim.Bodies[1].Previous=new V2(125,142);
            var renderer=new WorldRenderer();
            try
            {
                renderer.Camera.aspect=16f/9f;
                renderer.Render(sim,1,1f/60f);
                float previous=renderer.Camera.orthographicSize;
                sim.Bodies[1].Position=sim.Bodies[1].Previous=new V2(125,158);
                float bottom=125-BodyVisualState.DisplayRadius(900), top=158+BodyVisualState.DisplayRadius(25);
                // Ordinary CameraFollow: extent * max(8/sqrt(extent), 1.5),
                // then Lerp with BOBGameData.DeltaTime5 on this render frame.
                float extent=(top-bottom)*.5f, target=extent*Mathf.Max(8/Mathf.Sqrt(extent),1.5f);
                renderer.Render(sim,1,1f/60f);
                Check(Mathf.Abs(renderer.Camera.orthographicSize-Mathf.Lerp(previous,target,5f/60f))<.0001f,
                    "Camera did not use the recovered ordinary Update2D response");
                Check(Mathf.Abs(renderer.Camera.transform.position.y-(top+bottom)*.5f)<.0001f,
                    "Camera used the steering mass center instead of the owned view rectangle center");
                Check(Mathf.Abs(renderer.PlayerCenter.Y-(125*900+158*25)/925f)<.0001f,
                    "Camera sizing changed the mass-weighted input center");
            }
            finally { renderer.Dispose(); }
            VerifyOfficialSingleBodyZoom();
        }
        private static void VerifyOfficialSingleBodyZoom()
        {
            foreach(float mass in new[]{25f,50f})
            {
                var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:mass));
                Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
                sim.Bodies[0].Mass=mass;
                sim.Bodies[0].Position=sim.Bodies[0].Previous=new V2(125,125);
                var renderer=new WorldRenderer();
                try
                {
                    renderer.Camera.aspect=16f/9f;
                    renderer.Render(sim,1,1f/60f);
                    float radius=BodyVisualState.DisplayRadius(mass);
                    float target=Mathf.Min(radius*Mathf.Max(8/Mathf.Sqrt(radius),1.5f),100);
                    Check(Mathf.Abs(renderer.Camera.orthographicSize-target)<.0001f,
                        "Single small ball did not use the recovered official camera target at mass="+mass);
                    Check(renderer.Camera.orthographicSize<16f,
                        "Single small ball retained the removed client zoom floor at mass="+mass);
                }
                finally { renderer.Dispose(); }
            }
        }
        private static void VerifyVisibleFoodCache()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Free,players:2,foodCount:1));
            Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
            sim.Bodies[16].Position=sim.Bodies[16].Previous=new V2(20,20);
            sim.Pellets[0]=new Pellet {Active=true,Mass=1,Position=new V2(20,20),Previous=new V2(20,20)};
            var renderer=new WorldRenderer();
            try
            {
                renderer.Render(sim,1,.02f); int rebuilds=renderer.FoodMeshRebuilds;
                sim.Step(new PlayerCommand());
                Check(!sim.Pellets[0].Active&&sim.StaticFoodVersion>0,"Offscreen food fixture did not invalidate domain state");
                renderer.Render(sim,1,.02f);
                Check(renderer.FoodMeshRebuilds==rebuilds,"Offscreen food forced visible geometry upload");
                sim.Pellets[0]=new Pellet {Active=true,Mass=1,Position=new V2(125,125),Previous=new V2(125,125)};
                // Advance to a replenishment tick to publish a real food version change.
                sim.Pellets[0].Active=false;
                sim.Step(new PlayerCommand()); sim.Step(new PlayerCommand());
                sim.Pellets[0].Position=sim.Pellets[0].Previous=new V2(130,125);
                renderer.Render(sim,1,.02f);
                Check(renderer.FoodMeshRebuilds==rebuilds+1,"Visible replacement food was not uploaded");
            }
            finally { renderer.Dispose(); }
        }
        private static void VerifyProjectileBorders()
        {
            foreach(float sign in new[]{-1f,1f})
            {
                // This fixture verifies the native legacy reflection coefficient;
                // new-room stopped-feed behavior has separate domain checks.
                var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,feedStopsAtBoundary:false));
                Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
                float feedMargin=IngestionRules.Radius(14)*.5f;
                V2 start=new V2(sign<0?feedMargin:250-feedMargin,50);
                sim.Pellets[0]=new Pellet {Active=true,Mass=14,Position=start,Previous=start,Velocity=new V2(sign*10,2)};
                float wheelMargin=IngestionRules.Radius(100)*.5f;
                sim.VirusActive[0]=true; sim.VirusMass[0]=100;
                sim.Viruses[0]=new V2(50,sign<0?wheelMargin:250-wheelMargin);
                sim.VirusVelocity[0]=new V2(2,sign*10);
                sim.Step(new PlayerCommand());
                Check(Math.Abs(sim.Pellets[0].Velocity.X+sign*.865f)<.00001f,"Spore wall reflection differs from main native coefficient");
                Check(Math.Abs(sim.Pellets[0].Velocity.Y-1.73f)<.00001f,"Spore wall changed tangential velocity");
                Check(sim.Pellets[0].Position.X==start.X,"Spore wall margin differs from half radius");
                Check(Math.Abs(sim.VirusVelocity[0].Y+sign*.865f)<.00001f,"Wheel wall reflection differs from main native coefficient");
                Check(Math.Abs(sim.VirusVelocity[0].X-1.73f)<.00001f,"Wheel wall changed tangential velocity");
            }
        }
        private static void VerifyProjectileDistance()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
            sim.Bodies[0].Velocity=sim.Bodies[0].LastVelocity=new V2(1,0);
            sim.Step(new PlayerCommand {Direction=new V2(1,0),Feed=true});
            int slot=-1; for(int i=sim.Config.FoodCount;i<sim.Pellets.Length;i++) if(sim.Pellets[i].Active) {slot=i;break;}
            Check(slot>=0,"Distance fixture failed to emit feed");
            float before=sim.Pellets[slot].Position.X; sim.Step(new PlayerCommand());
            float distance=sim.Pellets[slot].Position.X-before;
            float expected=sim.Pellets[slot].Velocity.X*.04f;
            Check(Math.Abs(distance-expected)<.0001f,"Feed did not travel the main full 40ms projectile step");
            before=sim.Pellets[slot].Position.X;
            for(int tick=0;tick<120&&sim.Pellets[slot].Velocity.LengthSquared>.0001f;tick++) sim.Step(new PlayerCommand());
            // Main .865 damping produces a finite geometric travel
            // distance; it is deliberately longer than the old guessed .10
            // launch, while remaining bounded by the arena.
            Check(sim.Pellets[slot].Active&&sim.Pellets[slot].Position.X-before>2f,"Feed launch was still using the old short impulse");
        }
        private static void VerifyNativeMainProjectileBirth()
        {
            // Original Feed + entire UpdateFeedWheel: a 100-mass producer
            // creates mass14 at its post-feed radius, then advances it once.
            var flight=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(flight.VirusActive,0,flight.VirusActive.Length);
            flight.Bodies[0].Velocity=flight.Bodies[0].LastVelocity=new V2(1,0);
            flight.Step(new PlayerCommand {Direction=new V2(1,0),Feed=true});
            Check(flight.Pellets[0].Active,"Ordinary newborn feed was immediately swallowed by its producer");
            Check(Math.Abs(flight.Pellets[0].Velocity.X-35641541f/1048576)<.0001f,
                "Main newborn feed did not receive its full-tick .865 damping");
            Check(Math.Abs(flight.Pellets[0].Position.X-134531458d/1048576)<.0001,
                "Main newborn feed used the qcore 20ms flight boundary");

            // Native Cell::EatByPlayer does not test birth tick or producer.
            // The birth marker remains available for presentation identity.
            foreach(bool sameProducer in new[]{true,false})
            {
                var overlap=new MatchSimulation(new MatchConfig(GameMode.Practice,players:2,foodCount:0));
                overlap.SetHumanControlled(0,true);overlap.SetHumanControlled(1,true);
                Array.Clear(overlap.VirusActive,0,overlap.VirusActive.Length);
                for(int i=0;i<overlap.Bodies.Length;i++) overlap.Bodies[i].Active=false;
                int owner=sameProducer?0:1;
                overlap.Bodies[owner*16]=new Body {Active=true,Owner=owner,Mass=100,Position=new V2(125,125),Previous=new V2(125,125)};
                overlap.Pellets[0]=new Pellet {Active=true,Mass=14,Position=new V2(125,125),Previous=new V2(125,125),SpawnTick=1};
                overlap.Step(new PlayerCommand());
                Check(!overlap.Pellets[0].Active&&overlap.Bodies[owner*16].Mass==114,
                    "Newborn feed received artificial same-frame player immunity");
            }
            // Whole native UpdateFeedWheel consumes the freshly created feed
            // in the first update (virus 180 ->194), before player traversal.
            var virus=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(virus.VirusActive,0,virus.VirusActive.Length);
            virus.Bodies[0].Velocity=virus.Bodies[0].LastVelocity=new V2(1,0);
            virus.VirusActive[0]=true;virus.VirusMass[0]=180;virus.Viruses[0]=new V2(134531458f/1048576,125);
            virus.Step(new PlayerCommand {Direction=new V2(1,0),Feed=true});
            Check(!virus.Pellets[0].Active&&virus.VirusMass[0]==194,
                "Newborn feed received artificial same-frame virus immunity");
            Check(virus.VirusPrevious[0].X==virus.Viruses[0].X,
                "A wheel newly pushed by feed moved again in the birth traversal");
        }
        private static void VerifyRespawnDelay()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
            sim.Step(new PlayerCommand());
            sim.Bodies[0].Active=false;
            sim.Step(new PlayerCommand());
            float diedAt=sim.Elapsed;
            for(int i=0;i<74;i++) sim.Step(new PlayerCommand());
            Check(!sim.Bodies[0].Active,"Respawn occurred before three seconds from death detection");
            sim.Step(new PlayerCommand());
            Check(sim.Bodies[0].Active&&Math.Abs(sim.Elapsed-diedAt-3)<.0001f,"Respawn did not occur at three-second deadline");
            sim.Bodies[0].Active=false;
            sim.Step(new PlayerCommand());
            Check(!sim.Bodies[0].Active,"Second death reused previous respawn deadline");
        }
        private static void VerifyViruses()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:1000));
            Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
            sim.VirusActive[0]=true; sim.VirusMass[0]=100; sim.Viruses[0]=new V2(40,40);
            for(int p=0;p<7;p++) sim.Pellets[p]=new Pellet {Active=true,Mass=14,Position=new V2(40,40),Velocity=new V2(1,0)};
            sim.Step(new PlayerCommand());
            Check(sim.VirusMass[0]==198&&!sim.VirusActive[1],"Wheel burst before mass exceeded 200");
            Check(sim.VirusVelocity[0].X>0,"Fed wheel did not move along projectile axis");
            sim.Pellets[7]=new Pellet {Active=true,Mass=14,Position=sim.Viruses[0],Velocity=new V2(1,0)};
            sim.Step(new PlayerCommand());
            Check(sim.VirusActive[1]&&sim.VirusMass[0]==106&&sim.VirusMass[1]==106,"Wheel birth failed mass conservation");
            Check(sim.VirusVelocity[1].X>0,"New wheel lacks launch velocity");
            Check(Math.Abs(sim.VirusVelocity[1].Length-(IngestionRules.Radius(106)+7)*3.5f)<.0001f,"qcore new wheel impulse differs from (radius+7)*3.5");
            var newborn=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            Array.Clear(newborn.VirusActive,0,newborn.VirusActive.Length);
            newborn.VirusActive[0]=true; newborn.VirusMass[0]=198; newborn.Viruses[0]=new V2(40,40);
            newborn.Pellets[0]=new Pellet {Active=true,Mass=14,Position=new V2(40,40),Velocity=new V2(1,0)};
            newborn.Pellets[1]=new Pellet {Active=true,Mass=14,Position=new V2(40+IngestionRules.Radius(106)*1.7f,40)};
            newborn.Step(new PlayerCommand());
            Check(newborn.VirusActive[1]&&newborn.VirusMass[1]==106&&newborn.Pellets[1].Active,"Newborn wheel absorbed feed in its birth traversal");
            var queued=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            Array.Clear(queued.VirusActive,0,queued.VirusActive.Length);
            queued.VirusActive[0]=true; queued.VirusMass[0]=198; queued.Viruses[0]=new V2(40,40);
            for(int p=0;p<2;p++) queued.Pellets[p]=new Pellet {Active=true,Mass=14,Position=new V2(40,40),Velocity=new V2(1,0)};
            queued.Step(new PlayerCommand());
            Check(queued.VirusActive[2]&&queued.VirusMass[0]==56.5f&&queued.VirusMass[1]==113&&queued.VirusMass[2]==56.5f,"Above-threshold feeds must queue breaks before changing parent mass");
            Check(!queued.Pellets[0].Active&&!queued.Pellets[1].Active,"Queued wheel feed did not consume both projectiles");
            var burst=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:1000));
            Array.Clear(burst.VirusActive,0,burst.VirusActive.Length);
            burst.VirusActive[0]=true; burst.VirusMass[0]=100; burst.Viruses[0]=burst.Bodies[0].Position;
            burst.Step(new PlayerCommand());
            int count=0; float mass=0;
            foreach(Body body in burst.Bodies) if(body.Active) { count++; mass+=body.Mass; }
            Check(count==10&&Math.Abs(mass-1100)<.001f&&!burst.VirusActive[0],"Stationary virus ingestion did not create ordinary ten-piece burst");
            for(int i=1;i<10;i++) Check(burst.Bodies[i].MergeAt<burst.Bodies[0].MergeAt,"qcore burst child did not receive its own radius deadline");
            var seven=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:60));
            Array.Clear(seven.VirusActive,0,seven.VirusActive.Length);
            seven.VirusActive[0]=true; seven.VirusMass[0]=40; seven.Viruses[0]=seven.Bodies[0].Position;
            seven.Step(new PlayerCommand());
            Check(seven.Bodies[4].Active,"Five-piece burst failed");
            var fractional=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:120));
            Array.Clear(fractional.VirusActive,0,fractional.VirusActive.Length);
            fractional.VirusActive[0]=true; fractional.VirusMass[0]=40; fractional.Viruses[0]=fractional.Bodies[0].Position;
            fractional.Step(new PlayerCommand());
            V2 axis=fractional.Bodies[2].Velocity.Normalized;
            double expected=2*Math.PI/7;
            Check(Math.Abs(axis.X-Math.Cos(expected))<.00001&&Math.Abs(axis.Y-Math.Sin(expected))<.00001,"qcore burst angle truncated to integer degrees");
            var capped=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            Array.Clear(capped.VirusActive,0,capped.VirusActive.Length);
            for(int i=0;i<16;i++) capped.Bodies[i]=new Body {Active=true,Owner=0,Mass=i==0?500:20,Position=new V2(125+i*.01f,125),MergeAt=1000};
            capped.VirusActive[0]=true; capped.VirusMass[0]=100; capped.Viruses[0]=new V2(125,125);
            capped.Step(new PlayerCommand());
            count=0; mass=0; foreach(Body body in capped.Bodies) if(body.Active) {count++; mass+=body.Mass;}
            Check(count==16&&Math.Abs(mass-900)<.01f&&!capped.VirusActive[0],"Full fragment group lost wheel score or exceeded capacity");
            var partial=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            Array.Clear(partial.VirusActive,0,partial.VirusActive.Length);
            partial.Bodies[0]=new Body {Active=true,Owner=0,Mass=500,Position=new V2(125,125),MergeAt=1000};
            for(int i=1;i<15;i++) partial.Bodies[i]=new Body {Active=true,Owner=0,Mass=20,Position=new V2(20+i*10,30),MergeAt=1000};
            partial.VirusActive[0]=true; partial.VirusMass[0]=100; partial.Viruses[0]=new V2(125,125);
            partial.Step(new PlayerCommand());
            count=0; mass=0; foreach(Body body in partial.Bodies) if(body.Active) {count++; mass+=body.Mass;}
            Check(count==16&&Math.Abs(mass-880)<.01f&&partial.Bodies[15].Mass==50,"One free fragment slot failed burst capacity or mass conservation");
            UnityEngine.Debug.Log("BALL_WHEEL_REGRESSION PASSED");
        }
        private static void VerifySporeIngestion()
        {
            V2 origin=new V2(125,125);
            // Main's Q20 coefficient is 314572, slightly below exact 0.3;
            // the original strict gate therefore permits 130 to consume 100.
            Check(IngestionRules.CanEat(130,origin,100,origin),"Main Q20 mass boundary rejected 130/100");
            float outer=IngestionRules.Radius(100)-IngestionRules.Radius(14)*.15f;
            Check(!IngestionRules.CanEat(100,origin,14,origin+new V2(outer,0)),"Spore consumed before native overlap");
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            for(int i=0;i<sim.Viruses.Length;i++) sim.Viruses[i]=new V2(10,10);
            sim.Bodies[0].Position=sim.Bodies[0].Previous=origin;
            sim.Pellets[0]=new Pellet {Active=true,Mass=14,Position=origin+new V2(outer,0),Previous=origin+new V2(outer,0)};
            sim.Step(new PlayerCommand());
            Check(sim.Pellets[0].Active&&sim.PlayerMass[0]==100,"Outer spore was swallowed early");
            sim.Pellets[0].Position=origin+new V2(.6f,0);
            sim.Step(new PlayerCommand());
            Check(!sim.Pellets[0].Active&&sim.PlayerMass[0]==114,"Near spore failed immediate mass transfer");
        }
        private static void VerifyMovement()
        {
            var splitThreshold=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:36));
            Array.Clear(splitThreshold.VirusActive,0,splitThreshold.VirusActive.Length);
            splitThreshold.Bodies[0].Velocity=splitThreshold.Bodies[0].LastVelocity=new V2(1,0);
            splitThreshold.Step(new PlayerCommand {Direction=new V2(1,0),Split=true});
            Check(!splitThreshold.Bodies[1].Active,"Official Break threshold accepted mass 36");
            var splitAboveThreshold=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:36.01f));
            Array.Clear(splitAboveThreshold.VirusActive,0,splitAboveThreshold.VirusActive.Length);
            splitAboveThreshold.Bodies[0].Velocity=splitAboveThreshold.Bodies[0].LastVelocity=new V2(1,0);
            splitAboveThreshold.Step(new PlayerCommand {Direction=new V2(1,0),Split=true});
            Check(splitAboveThreshold.Bodies[1].Active,"Official Break threshold rejected mass just above 36");

            var spawn=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(spawn.VirusActive,0,spawn.VirusActive.Length);
            V2 spawnOrigin=spawn.Bodies[0].Position;
            spawn.Bodies[0].Velocity=spawn.Bodies[0].LastVelocity=new V2(1,0);
            spawn.Step(new PlayerCommand {Direction=new V2(1,0),Split=true});
            float postSplitParentRadius=spawn.Bodies[0].Radius;
            Check(Math.Abs(spawn.Bodies[1].Previous.X-(spawnOrigin.X+postSplitParentRadius))<.001f,
                "Split birth used the post-split parent radius");

            var perCell=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(perCell.VirusActive,0,perCell.VirusActive.Length);
            var perCellSetup=perCell.CaptureCheckpoint();
            perCellSetup.Bodies[0].Position=perCellSetup.Bodies[0].Previous=new V2(70,125);
            // Generation orders the project's BallList snapshot. The added mother must
            // follow the first mother so child slots identify the asserted axes.
            perCellSetup.Bodies[1]=new Body {Active=true,Owner=0,Generation=++perCellSetup.Generation,Mass=100,Position=new V2(180,125),Previous=new V2(180,125),Velocity=new V2(1,0),LastVelocity=new V2(1,0)};
            perCellSetup.Bodies[0].Velocity=perCellSetup.Bodies[0].LastVelocity=new V2(1,0);
            perCell.RestoreCheckpoint(perCellSetup);
            perCell.Step(new PlayerCommand {Direction=new V2(0,1),Split=true});
            Check(perCell.Bodies[2].Active&&perCell.Bodies[3].Active&&perCell.Bodies[2].Velocity.X>0&&perCell.Bodies[3].Velocity.X<0,
                "Each fragment used its own target-derived split axis");
            Check(perCell.Bodies[2].LastVelocity.X>0&&perCell.Bodies[3].LastVelocity.X<0,
                "Split children did not retain their native launch axes for centered feed fallback");

            var idle=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            idle.Step(new PlayerCommand {Direction=new V2(1,0),Split=true,Feed=true});
            Check(!idle.Bodies[1].Active,"Stationary body split without action velocity");
            foreach(Pellet pellet in idle.Pellets)
                Check(!pellet.Active,"A body with neither current nor saved action velocity fed via the +X fallback");
            var stopped=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            Array.Clear(stopped.VirusActive,0,stopped.VirusActive.Length);
            stopped.Bodies[0].LastVelocity=new V2(1,0);
            stopped.Step(new PlayerCommand {Direction=new V2(1,0),Split=true});
            Check(stopped.Bodies[1].Active,"Main Break rejected its saved-velocity fallback");
            var stoppedFeed=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            Array.Clear(stoppedFeed.VirusActive,0,stoppedFeed.VirusActive.Length);
            stoppedFeed.Bodies[0].LastVelocity=new V2(1,0);
            stoppedFeed.Step(new PlayerCommand {Direction=new V2(1,0),Feed=true});
            int stoppedFeeds=0;
            foreach(Pellet pellet in stoppedFeed.Pellets) if(pellet.Active)
            { stoppedFeeds++; Check(pellet.Velocity.X>0&&Math.Abs(pellet.Velocity.Y)<.0001f,"Stationary feed lost its explicit axis"); }
            Check(stoppedFeeds==1,"Main Feed rejected its saved-velocity fallback");
            foreach(float splitMass in new[]{100f,1000f,10000f})
            {
                var launch=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:splitMass));
                Array.Clear(launch.VirusActive,0,launch.VirusActive.Length);
                launch.Bodies[0].Velocity=launch.Bodies[0].LastVelocity=new V2(1,0);
                launch.Step(new PlayerCommand {Direction=new V2(1,0),Split=true});
                Body child=launch.Bodies[1];
                Check(child.Active&&child.Position.X>launch.Bodies[0].Position.X,"Split trajectory did not preserve official forward launch");
                Check(Math.Abs(child.Mass-splitMass*.5f)<.001f&&Math.Abs(launch.PlayerMass[0]-splitMass)<.001f,"Split trajectory fixture lost mass");
            }
            var splitGrace=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(splitGrace.VirusActive,0,splitGrace.VirusActive.Length);
            splitGrace.Bodies[0].Velocity=splitGrace.Bodies[0].LastVelocity=new V2(1,0);
            splitGrace.Step(new PlayerCommand {Direction=new V2(1,0),Split=true});
            Check(splitGrace.Bodies[0].Active&&splitGrace.Bodies[1].Active,
                "Split child was merged by its parent on the birth tick");
            for(int i=0;i<5;i++) splitGrace.Step(new PlayerCommand());
            Check(splitGrace.Bodies[0].Active&&splitGrace.Bodies[1].Active,
                "Split merge grace expired while fragments were still separating");
            Check(Math.Abs(splitGrace.Bodies[0].MergeAt-20.999f)<.0001f &&
                Math.Abs(splitGrace.Bodies[1].MergeAt-20.999f)<.0001f,
                "Split protection did not match the main native 14-second radius window");

            // Even if movement or a network correction puts the two own
            // fragments on the same point, the native Move path keeps both
            // alive until both per-fragment deadlines expire. This guards
            // against routing a same-owner pair through Player::EatBall.
            var forcedOverlap=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(forcedOverlap.VirusActive,0,forcedOverlap.VirusActive.Length);
            forcedOverlap.Bodies[0].Velocity=forcedOverlap.Bodies[0].LastVelocity=new V2(1,0);
            forcedOverlap.Step(new PlayerCommand {Direction=new V2(1,0),Split=true});
            V2 overlapPoint=new V2(125,125);
            forcedOverlap.Bodies[0].Position=forcedOverlap.Bodies[0].Previous=overlapPoint;
            forcedOverlap.Bodies[1].Position=forcedOverlap.Bodies[1].Previous=overlapPoint;
            long protectedUntilMilliseconds=(long)Math.Round(forcedOverlap.Bodies[0].MergeAt*1000d);
            while((forcedOverlap.Tick+1L)*40L<protectedUntilMilliseconds)
            {
                forcedOverlap.Step(new PlayerCommand());
                Check(forcedOverlap.Bodies[0].Active&&forcedOverlap.Bodies[1].Active,
                    "Same-owner overlap entered enemy ingestion before native deadline");
            }
            for(int tick=0;tick<80&&forcedOverlap.Bodies[0].Active&&forcedOverlap.Bodies[1].Active;tick++)
                forcedOverlap.Step(new PlayerCommand());
            int forcedOverlapCount=0; for(int i=0;i<16;i++) if(forcedOverlap.Bodies[i].Active) forcedOverlapCount++;
            Check(forcedOverlapCount==1,
                "Same-owner overlap did not merge after both native protection deadlines");

            // BallPlayer::Move extends the merge deadline of the remaining
            // owned siblings after one merge. Without this native post-merge
            // cooldown, a large parent can consume a second newborn in the
            // same traversal and look like it ate its own split chain.
            var siblingCooldown=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:200));
            Array.Clear(siblingCooldown.VirusActive,0,siblingCooldown.VirusActive.Length);
            siblingCooldown.Bodies[0]=new Body {Active=true,Owner=0,Mass=200,Position=new V2(125,125),Previous=new V2(125,125),MergeAt=0};
            siblingCooldown.Bodies[1]=new Body {Active=true,Owner=0,Mass=100,Position=new V2(125,125),Previous=new V2(125,125),MergeAt=0,Generation=2};
            siblingCooldown.Bodies[2]=new Body {Active=true,Owner=0,Mass=50,Position=new V2(125,125),Previous=new V2(125,125),MergeAt=0,Generation=3};
            siblingCooldown.Step(new PlayerCommand());
            int siblingCount=0, remainingSibling=-1;
            for(int i=1;i<3;i++) if(siblingCooldown.Bodies[i].Active) { siblingCount++; remainingSibling=i; }
            Check(siblingCount==1,
                "Same-owner merge did not preserve exactly one third sibling");
            Check(remainingSibling>=0,"Same-owner merge lost every remaining sibling");
            float expectedSiblingDeadline=siblingCooldown.Bodies[remainingSibling].Radius*2f;
            Check(Math.Abs(siblingCooldown.Bodies[remainingSibling].MergeAt-expectedSiblingDeadline)<.01f,
                "Native post-merge sibling cooldown was not applied");

            // A separated sibling must not be forced into an immediate merge
            // merely because its deadline has elapsed; only the official
            // isNear geometry may consume it.
            var postDeadlineSeparation=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(postDeadlineSeparation.VirusActive,0,postDeadlineSeparation.VirusActive.Length);
            postDeadlineSeparation.Bodies[0]=new Body {Active=true,Owner=0,Mass=70,Position=new V2(100,125),Previous=new V2(100,125),Velocity=new V2(0,1),LastVelocity=new V2(0,1),MergeAt=.2f};
            postDeadlineSeparation.Bodies[1]=new Body {Active=true,Owner=0,Mass=30,Position=new V2(106,125),Previous=new V2(106,125),Velocity=new V2(0,-1),LastVelocity=new V2(0,-1),MergeAt=.2f,Generation=2};
            for(int tick=0;tick<5;tick++) postDeadlineSeparation.Step(new PlayerCommand {Direction=new V2()});
            Check(postDeadlineSeparation.Bodies[0].Active&&postDeadlineSeparation.Bodies[1].Active,
                "Post-deadline same-owner separation collapsed a non-near sibling into its parent");

            // Break writes separate deadlines after constructing the mother
            // and child. An asymmetric split must keep the smaller child
            // protected for its own radius window. Main Move permits merging
            // at the exact deadline; qcore's older path has different gating.
            var asymmetric = new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:200));
            Array.Clear(asymmetric.VirusActive,0,asymmetric.VirusActive.Length);
            asymmetric.Bodies[0].Velocity=asymmetric.Bodies[0].LastVelocity=new V2(1,0);
            asymmetric.Step(new PlayerCommand {Direction=new V2(1,0),Split=true,SplitRatio=.25f});
            Check(asymmetric.Bodies[0].Active&&asymmetric.Bodies[1].Active,
                "Asymmetric split merged a fragment during its protection window");
            Check(asymmetric.Bodies[1].MergeAt<asymmetric.Bodies[0].MergeAt,
                "Asymmetric split copied the mother deadline to the child");
            int protectedCount=0;
            for(int i=0;i<16;i++) if(asymmetric.Bodies[i].Active) protectedCount++;
            for(int tick=0;tick<48;tick++)
            {
                asymmetric.Step(new PlayerCommand());
                int countNow=0; for(int i=0;i<16;i++) if(asymmetric.Bodies[i].Active) countNow++;
                Check(countNow==protectedCount,
                    "Same-owner fragment disappeared before qcore merge deadline tick="+tick);
            }

            // Once both native deadlines have elapsed, a normal split pair
            // that is allowed to return to the shared target must merge on
            // its own. This is the user-visible automatic rejoin path.
            var automaticMerge=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(automaticMerge.VirusActive,0,automaticMerge.VirusActive.Length);
            automaticMerge.Bodies[0].Velocity=automaticMerge.Bodies[0].LastVelocity=new V2(1,0);
            automaticMerge.Step(new PlayerCommand {Direction=new V2(1,0),Split=true});
            int splitBirthCount=0; for(int i=0;i<16;i++) if(automaticMerge.Bodies[i].Active) splitBirthCount++;
            Check(splitBirthCount==2,"Automatic-merge fixture did not create exactly two fragments");
            for(int tick=0;tick<600&&automaticMerge.Bodies[1].Active;tick++) automaticMerge.Step(new PlayerCommand());
            int automaticCount=0; for(int i=0;i<16;i++) if(automaticMerge.Bodies[i].Active) automaticCount++;
            Check(automaticCount==1,"Split fragments did not automatically merge after their native deadlines elapsed="+automaticMerge.Elapsed.ToString("F2")+" mergeAt0="+automaticMerge.Bodies[0].MergeAt.ToString("F2")+" mergeAt1="+automaticMerge.Bodies[1].MergeAt.ToString("F2")+" p0="+automaticMerge.Bodies[0].Position.X.ToString("F2")+","+automaticMerge.Bodies[0].Position.Y.ToString("F2")+" p1="+automaticMerge.Bodies[1].Position.X.ToString("F2")+","+automaticMerge.Bodies[1].Position.Y.ToString("F2")+" v0="+automaticMerge.Bodies[0].Velocity.X.ToString("F2")+","+automaticMerge.Bodies[0].Velocity.Y.ToString("F2")+" v1="+automaticMerge.Bodies[1].Velocity.X.ToString("F2")+","+automaticMerge.Bodies[1].Velocity.Y.ToString("F2"));

            // A second split while the first pair is protected must retain all
            // fragments. This catches the old short deadline that made a
            // parent appear to eat its own newborn during rapid input.
            var chainedSplit=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:400));
            Array.Clear(chainedSplit.VirusActive,0,chainedSplit.VirusActive.Length);
            chainedSplit.Bodies[0].Velocity=chainedSplit.Bodies[0].LastVelocity=new V2(1,0);
            chainedSplit.Step(new PlayerCommand {Direction=new V2(1,0),Split=true});
            chainedSplit.Step(new PlayerCommand {Direction=new V2(0,1),Split=true});
            int protectedFragments=0;
            for(int i=0;i<16;i++) if(chainedSplit.Bodies[i].Active) protectedFragments++;
            Check(protectedFragments>=3,"Rapid split lost a protected fragment to same-owner ingestion");

            foreach(float strength in new[]{0f,.005f,.01f,.03f,.08f,.11f,.12f})
            {
                var crossFeed=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
                Array.Clear(crossFeed.VirusActive,0,crossFeed.VirusActive.Length);
                crossFeed.Bodies[0].Position=crossFeed.Bodies[0].Previous=new V2(100,100);
                crossFeed.Bodies[0].Velocity=crossFeed.Bodies[0].LastVelocity=new V2(1,0);
                crossFeed.Bodies[1]=new Body {Active=true,Owner=0,Mass=100,Position=new V2(100,120),Previous=new V2(100,120),Velocity=new V2(-1,0),LastVelocity=new V2(-1,0)};
                for(int i=0;i<crossFeed.Pellets.Length;i++) crossFeed.Pellets[i].Active=false;
                crossFeed.Step(new PlayerCommand {Direction=new V2(0,strength),Feed=true});
                int right=0,left=0,up=0,down=0,feedCount=0;
                for(int i=0;i<crossFeed.Pellets.Length;i++) if(crossFeed.Pellets[i].Active)
                {
                    feedCount++;
                    if(crossFeed.Pellets[i].Velocity.X>0) right++;
                    if(crossFeed.Pellets[i].Velocity.X<0) left++;
                    if(crossFeed.Pellets[i].Velocity.Y>0) up++;
                    if(crossFeed.Pellets[i].Velocity.Y<0) down++;
                }
                if(strength<.01f) Check(feedCount==2&&left==1&&right==1&&up==0&&down==0,
                    "Native sub-threshold explicit feed did not use each fragment's saved direction="+strength);
                else Check(feedCount==2&&left==0&&right==0&&up==2,
                    "Native explicit feed axis was not preserved strength="+strength);
            }
            // The touch layer can preserve the centered intent separately
            // from the sampled vector. A residual vector must still use the
            // native target-relative fallback when that flag is set.
            var centeredIntent=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(centeredIntent.VirusActive,0,centeredIntent.VirusActive.Length);
            centeredIntent.Bodies[0].Position=centeredIntent.Bodies[0].Previous=new V2(100,100);
            centeredIntent.Bodies[0].Velocity=centeredIntent.Bodies[0].LastVelocity=new V2(1,0);
            centeredIntent.Bodies[1]=new Body {Active=true,Owner=0,Mass=100,Position=new V2(100,120),Previous=new V2(100,120),Velocity=new V2(-1,0),LastVelocity=new V2(-1,0)};
            centeredIntent.Step(new PlayerCommand {Direction=new V2(0,.15f),CenteredFeed=true,Feed=true});
            int intentUp=0,intentDown=0;
            foreach(Pellet pellet in centeredIntent.Pellets) if(pellet.Active)
            { if(pellet.Velocity.Y>0) intentUp++; if(pellet.Velocity.Y<0) intentDown++; }
            Check(intentUp==1&&intentDown==1,"Centered touch intent was overridden by an analog residual");
            var slightIntent=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(slightIntent.VirusActive,0,slightIntent.VirusActive.Length);
            slightIntent.Bodies[0].Position=slightIntent.Bodies[0].Previous=new V2(100,100);
            slightIntent.Bodies[0].Velocity=slightIntent.Bodies[0].LastVelocity=new V2(1,0);
            slightIntent.Bodies[1]=new Body {Active=true,Owner=0,Mass=100,Position=new V2(100,120),Previous=new V2(100,120),Velocity=new V2(-1,0),LastVelocity=new V2(-1,0)};
            slightIntent.Step(new PlayerCommand {Direction=new V2(0,.15f),TargetRelativeFeed=true,Feed=true});
            int slightUp=0, slightDown=0;
            foreach(Pellet pellet in slightIntent.Pellets) if(pellet.Active)
            { if(pellet.Velocity.Y>0) slightUp++; if(pellet.Velocity.Y<0) slightDown++; }
            Check(slightUp==1&&slightDown==1,"Slight wheel drag did not produce crossing feeds");

            // Break and Feed can arrive in the same fixed step. The target
            // used by Feed must be recomputed after Break so the new pair
            // still aims toward the shared center and crosses.
            var splitAndFeed=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:100));
            Array.Clear(splitAndFeed.VirusActive,0,splitAndFeed.VirusActive.Length);
            splitAndFeed.Bodies[0].Position=splitAndFeed.Bodies[0].Previous=new V2(100,100);
            splitAndFeed.Bodies[0].Velocity=splitAndFeed.Bodies[0].LastVelocity=new V2(1,0);
            splitAndFeed.Step(new PlayerCommand {Direction=new V2(),CenteredFeed=true,Split=true,Feed=true});
            int splitFeedLeft=0,splitFeedRight=0,splitFeedCount=0;
            // Close crossing feeds can be consumed by the sibling in this
            // same native frame. Inspect emitted identities, including those
            // already inactive, instead of inventing a visibility grace tick.
            foreach(Pellet pellet in splitAndFeed.Pellets) if(pellet.Mass==14&&pellet.SpawnTick==splitAndFeed.Tick)
            {
                splitFeedCount++;
                if(pellet.Velocity.X<0) splitFeedLeft++;
                if(pellet.Velocity.X>0) splitFeedRight++;
            }
            Check(splitFeedCount==2&&splitFeedLeft==1&&splitFeedRight==1,
                "Same-tick split plus centered feed lost the native crossing target");
            var wall=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            float margin=wall.Bodies[0].Radius*.5f;
            wall.Bodies[0].Position=new V2(250-margin,125); wall.Bodies[0].Velocity=new V2(50,0);
            wall.Step(new PlayerCommand {Direction=new V2(1,0)});
            Check(wall.Bodies[0].Velocity.X<0,"Wall failed to reflect velocity");
            Check(wall.Bodies[0].Position.X<=250-margin,"Wall clamp escaped half-radius margin");
            var merge=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            for(int v=0;v<merge.Viruses.Length;v++) merge.Viruses[v]=new V2(10,10);
            merge.Bodies[1]=new Body {Active=true,Owner=0,Mass=200,Position=new V2(127.5f,125),Previous=new V2(127.5f,125),Generation=2};
            merge.Step(new PlayerCommand());
            Check(merge.Bodies[0].Active&&merge.Bodies[1].Active,"Merge predicate consumed insufficient overlap");
            merge.Bodies[0].Position=merge.Bodies[1].Position-new V2(.1f,0);
            merge.Step(new PlayerCommand());
            Check(!merge.Bodies[0].Active&&merge.Bodies[1].Active,"Merge did not preserve larger receiver");
            Check(Math.Abs(merge.Bodies[1].Mass-300)<.001f,"Merge mass conservation failed");
            var separating=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            for(int v=0;v<separating.Viruses.Length;v++) separating.Viruses[v]=new V2(10,10);
            separating.Bodies[0].Mass=200; separating.Bodies[0].Position=separating.Bodies[0].Previous=new V2(100,100);
            separating.Bodies[0].Velocity=new V2(-20,0); separating.Bodies[0].MergeAt=0;
            separating.Bodies[1]=new Body {Active=true,Owner=0,Mass=100,Position=new V2(106,100),Previous=new V2(106,100),Velocity=new V2(20,0),MergeAt=0,Generation=2};
            separating.Step(new PlayerCommand());
            Check(separating.Bodies[0].Active&&separating.Bodies[1].Active,"Separated fragments were merged without native isNear overlap");
            // Speeds independently measured by executing original ARM64
            // SetMaxSpeed with A=13/B=1 and the ordinary multiplier 1.
            float[] nativeMasses={1f,2f,5f,10f,30f,100f,1000f,30000f};
            float[] nativeSpeeds={9f,9f,9f,8.407479f,6.943035f,5.213030f,2.735113f,1.356177f};
            for(int sample=0;sample<nativeMasses.Length;sample++)
            {
                float mass=nativeMasses[sample];
                var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:mass));
                for(int v=0;v<sim.Viruses.Length;v++) sim.Viruses[v]=new V2(10,10);
                sim.Step(new PlayerCommand {Direction=new V2(1,0)});
                Check(Math.Abs(sim.Bodies[0].Velocity.X-nativeSpeeds[sample]*.19f)<.0001f,
                    "First movement tick differs from native two-half-step speed");
                Check(Math.Abs(sim.Bodies[0].Position.X-125-nativeSpeeds[sample]*.0058f)<.0001f,
                    "First movement displacement differs from native integration");
                // MatchSimulation applies the native steering filter twice per
                // fixed tick.  The smallest-radius speed cap therefore needs
                // a few extra ticks to settle before comparing steady state.
                for(int i=0;i<48;i++) sim.Step(new PlayerCommand { Direction=new V2(1,0) });
                float speed=Math.Min(9,1+13/(sim.Bodies[0].Radius+1));
                Check(Math.Abs(sim.Bodies[0].Velocity.X-speed)<.04f,"Full input failed to reach mass-dependent speed");
                Check(Math.Abs(sim.Bodies[0].Velocity.Y)<.0001f,"Straight movement drifted sideways");
                sim.Step(new PlayerCommand { Direction=new V2(-1,0) });
                Check(sim.Bodies[0].Velocity.X>0&&sim.Bodies[0].Velocity.X<speed,"Turning lost velocity continuity");
            }
            var smallest=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:1));
            for(int v=0;v<smallest.Viruses.Length;v++) smallest.Viruses[v]=new V2(10,10);
            for(int i=0;i<48;i++) smallest.Step(new PlayerCommand {Direction=new V2(1,0)});
            Check(smallest.Bodies[0].Velocity.X>8.99f&&smallest.Bodies[0].Velocity.X<=9,
                "Small fragment exceeded the native whole-curve cap of 9");
            var slow=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            for(int i=0;i<24;i++) slow.Step(new PlayerCommand { Direction=new V2(.2f,0) });
            float expected=Math.Min(9,1+13/(slow.Bodies[0].Radius+1))*.5f;
            Check(Math.Abs(slow.Bodies[0].Velocity.X-expected)<.04f,"Analog input strength curve differs from reference");
            var gentle=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:30000));
            Array.Clear(gentle.VirusActive,0,gentle.VirusActive.Length);
            for(int i=0;i<24;i++) gentle.Step(new PlayerCommand {Direction=new V2(0,.03f)});
            Check(gentle.Bodies[0].Velocity.Length<1&&gentle.Bodies[0].LastVelocity.LengthSquared==0,
                "Slow large body initialized a saved heading before reaching the main speed-one threshold");
            gentle.Step(new PlayerCommand {Feed=true});
            bool gentleFeed=false;
            foreach(var pellet in gentle.Pellets) if(pellet.Active)
            {
                gentleFeed=true;
                Check(pellet.Velocity.X>0&&Math.Abs(pellet.Velocity.Y)<.0001f,
                    "Neutral feed did not use main +X when no saved heading had been established");
            }
            Check(gentleFeed,"Neutral low-speed feed failed to emit");
            for(int i=0;i<24;i++) gentle.Step(new PlayerCommand {Direction=new V2(0,-.03f)});
            Check(gentle.Bodies[0].Velocity.Y<0&&gentle.Bodies[0].LastVelocity.LengthSquared==0,
                "Slow reversal overwrote the main saved-heading threshold");
            for(int i=0;i<24;i++) gentle.Step(new PlayerCommand {Direction=new V2(0,-1)});
            Check(gentle.Bodies[0].LastVelocity.Y<=-1,
                "Main saved heading did not refresh after the reversed motion reached speed one");
        }
        private static void VerifyCrossFeed()
        {
            foreach(float strength in new[] {0f,.005f,.01f,.03f,.08f,.1f,.11f,.12f})
            {
                var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
                for(int v=0;v<sim.Viruses.Length;v++) sim.Viruses[v]=new V2(10,10);
                sim.Bodies[0].Position=new V2(100,100); sim.Bodies[0].Mass=100;
                sim.Bodies[0].Velocity=sim.Bodies[0].LastVelocity=new V2(1,0);
                sim.Bodies[0].MergeAt=100;
                sim.Bodies[1]=new Body {Active=true,Owner=0,Mass=100,Position=new V2(110,100),Previous=new V2(110,100),Velocity=new V2(-1,0),LastVelocity=new V2(-1,0),MergeAt=100,Generation=2};
                sim.Step(new PlayerCommand {Direction=new V2(0,strength),Feed=true});
                int right=0,left=0;
                int up=0;
                int down=0;
                foreach(Pellet pellet in sim.Pellets) if(pellet.Active)
                { if(pellet.Velocity.X>0) right++; if(pellet.Velocity.X<0) left++; if(pellet.Velocity.Y>0) up++; if(pellet.Velocity.Y<0) down++; }
                if(strength<.01f) Check(left==1&&right==1,"Sub-threshold explicit feed did not use saved fragment axes strength="+strength+" left="+left+" right="+right+" up="+up+" down="+down);
                else Check(left==0&&right==0&&up==2,"Feed did not preserve the supplied action axis strength="+strength+" left="+left+" right="+right+" up="+up);
            }
        }
        private static void VerifyTeams()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Teams,players:6,foodCount:0,teamIds:new[]{1,2,3,1,2,3}));
            var explicitRoster=new MatchConfig(GameMode.Teams,players:6,foodCount:0,teamIds:new[]{101,205,309,309,205,101});
            Check(explicitRoster.TeamId(0)==0&&explicitRoster.TeamId(3)==2&&explicitRoster.TeamId(5)==0,"External team IDs were not normalized into stable local slots");
            var twoTeam=new MatchConfig(GameMode.Teams,players:6,foodCount:0,teamIds:new[]{101,205,101,205,101,205});
            Check(twoTeam.TeamCount==2&&twoTeam.TeamId(0)==0&&twoTeam.TeamId(1)==1,"Explicit two-team roster was not preserved");
            bool rejectedMissing=false;
            try { new MatchConfig(GameMode.Teams,players:6,foodCount:0,teamIds:new[]{101,101,101,101,101,101}); }
            catch(ArgumentException) { rejectedMissing=true; }
            Check(rejectedMissing,"Roster with one team was accepted");
            bool rejectedExtra=false;
            try { new MatchConfig(GameMode.Teams,players:11,foodCount:0,teamIds:new[]{101,205,309,412,518,623,734,845,956,1001,1002}); }
            catch(ArgumentException) { rejectedExtra=true; }
            Check(rejectedExtra,"Roster with more than ten teams was accepted");
            bool rejectedNegative=false;
            try { new MatchConfig(GameMode.Teams,players:6,foodCount:0,teamIds:new[]{101,205,-1,101,205,101}); }
            catch(ArgumentOutOfRangeException) { rejectedNegative=true; }
            Check(rejectedNegative,"Negative external team ID was accepted");
            Array.Clear(sim.Bodies,0,sim.Bodies.Length);
            sim.Bodies[0]=new Body {Active=true,Owner=0,Mass=180,Position=new V2(30,30),Previous=new V2(30,30)};
            sim.Bodies[16]=new Body {Active=true,Owner=1,Mass=100,Position=new V2(125,125),Previous=new V2(125,125)};
            sim.Bodies[48]=new Body {Active=true,Owner=3,Mass=240,Position=new V2(220,220),Previous=new V2(220,220)};
            Check(sim.Team(0)==0&&sim.Team(3)==0&&sim.Team(1)==1,"Team assignment is not stable");
            Check(TeamRules.Friendly(sim.Team(0),sim.Team(3))&&!TeamRules.Friendly(sim.Team(0),sim.Team(1)),"Friendly-fire rule disagrees with team assignment");
            Check(sim.Config.ExternalTeamId(0)==1&&sim.Config.ExternalTeamId(3)==1&&sim.Config.ExternalTeamId(1)==2,
                "Default roster did not preserve positive official team IDs");
            Check(!TeamRules.CanConsume(GameMode.Teams,101,101,1)&&TeamRules.CanConsume(GameMode.Teams,101,101,2),
                "Official positive team ID last-ball gate changed");
            Check(TeamRules.CanConsume(GameMode.Teams,0,0,2),
                "Official teamid zero was incorrectly treated as a friendly team");
            sim.Step(new PlayerCommand());
            Check(sim.TeamMass.Length==3&&sim.TeamMass[0]>sim.TeamMass[1]&&sim.TeamCenters[0].X>100,"Team mass/center aggregation lost members");
            sim.Finish();
            Check(sim.Result.WinnerTeam==0&&sim.Result.Rank==1&&sim.Result.TeamScore==sim.TeamMass[0],"Team result did not rank or score the winning team");
            // A teammate can be eaten down to one fragment; the final
            // fragment is protected while enemy ingestion keeps the normal rule.
            VerifyTeamCollision(true, true);
            VerifyTeamCollision(true, false);
            VerifyTeamCollision(false, false);
            VerifyTeamCollisionSnapshot();
            VerifyAuthoritativeTeamBallCount();
            VerifyTeamRespawn();
        }
        private static void VerifyTeamCapacity()
        {
            var ids=new int[40];
            for(int i=0;i<ids.Length;i++) ids[i]=100+i/5;
            var full=new MatchConfig(GameMode.Teams,players:40,foodCount:0,teamIds:ids);
            Check(full.TeamCount==8,"Current team mode should support eight teams");
            bool rejectedMemberOverflow=false;
            try
            {
                var overflow=new int[41];
                for(int i=0;i<overflow.Length;i++) overflow[i]=200+i/5;
                new MatchConfig(GameMode.Teams,players:41,foodCount:0,teamIds:overflow);
            }
            catch(ArgumentOutOfRangeException) { rejectedMemberOverflow=true; }
            Check(rejectedMemberOverflow,"More than forty team players was accepted");
            bool rejectedSixth=false;
            try { new MatchConfig(GameMode.Teams,players:6,foodCount:0,teamIds:new[]{301,301,301,301,301,301}); }
            catch(ArgumentException) { rejectedSixth=true; }
            Check(rejectedSixth,"A sixth member was accepted into one team");
            bool rejectedNinth=false;
            try
            {
                var ninth=new int[9];
                for(int i=0;i<ninth.Length;i++) ninth[i]=400+i;
                new MatchConfig(GameMode.Teams,players:9,foodCount:0,teamIds:ninth);
            }
            catch(ArgumentException) { rejectedNinth=true; }
            Check(rejectedNinth,"A ninth team was accepted");
        }
        private static void VerifyTeamAIDecision()
        {
            var ids=new[]{1,2,3};
            var flee=new MatchSimulation(new MatchConfig(GameMode.Teams,players:3,foodCount:0,teamIds:ids));
            for(int i=0;i<flee.Viruses.Length;i++) flee.VirusActive[i]=false;
            Array.Clear(flee.Bodies,0,flee.Bodies.Length);
            flee.Bodies[16]=new Body {Active=true,Owner=1,Mass=100,Position=new V2(100,100),Previous=new V2(100,100)};
            flee.Bodies[32]=new Body {Active=true,Owner=2,Mass=300,Position=new V2(108,100),Previous=new V2(108,100),Velocity=new V2(-1,0)};
            flee.Step(new PlayerCommand());
            Check(flee.Bodies[16].Velocity.X<0,"AI did not flee from a predicted larger enemy");

            var chase=new MatchSimulation(new MatchConfig(GameMode.Teams,players:3,foodCount:0,teamIds:ids));
            for(int i=0;i<chase.Viruses.Length;i++) chase.VirusActive[i]=false;
            Array.Clear(chase.Bodies,0,chase.Bodies.Length);
            chase.Bodies[16]=new Body {Active=true,Owner=1,Mass=300,Position=new V2(100,100),Previous=new V2(100,100)};
            chase.Bodies[32]=new Body {Active=true,Owner=2,Mass=100,Position=new V2(112,100),Previous=new V2(112,100)};
            chase.Step(new PlayerCommand());
            Check(chase.Bodies[16].Velocity.X>0,"AI did not pursue a safe smaller enemy");

            var team=new MatchSimulation(new MatchConfig(GameMode.Teams,players:3,foodCount:0,teamIds:new[]{1,1,2}));
            for(int i=0;i<team.Viruses.Length;i++) team.VirusActive[i]=false;
            Array.Clear(team.Bodies,0,team.Bodies.Length);
            team.Bodies[16]=new Body {Active=true,Owner=1,Mass=100,Position=new V2(100,100),Previous=new V2(100,100)};
            team.Bodies[17]=new Body {Active=true,Owner=1,Mass=100,Position=new V2(100,105),Previous=new V2(100,105)};
            team.Bodies[32]=new Body {Active=true,Owner=2,Mass=300,Position=new V2(108,100),Previous=new V2(108,100)};
            team.Step(new PlayerCommand());
            Check(team.Bodies[16].Velocity.X<0&&team.Bodies[17].Velocity.X<0,"AI fragments did not retreat together");
        }
        private static MatchSimulation BotScenario(bool teammates=false)
        {
            // Retain legacy tactical coverage; the new human-donation policy
            // has its own complete authority/replay regression fixtures.
            var sim=new MatchSimulation(new MatchConfig(GameMode.Teams,players:3,foodCount:0,teamIds:teammates?new[]{1,1,2}:new[]{1,2,3},humanTeammateSupport:false));
            Array.Clear(sim.Bodies,0,sim.Bodies.Length); Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
            return sim;
        }
        private static Body BotBody(int owner,float mass,float x,float y)
        { return new Body {Active=true,Owner=owner,Mass=mass,Position=new V2(x,y),Previous=new V2(x,y),Velocity=new V2(1,0)}; }
        private static void VerifyBotTactics()
        {
            foreach(bool swap in new[]{false,true})
            {
                var protectChild=BotScenario();
                protectChild.Bodies[16]=BotBody(1,900,100,100);
                protectChild.Bodies[17]=BotBody(1,100,110,100);
                protectChild.Bodies[16].MergeAt=protectChild.Bodies[17].MergeAt=100;
                protectChild.Bodies[32]=BotBody(2,300,120,100);
                protectChild.Bodies[32].MergeAt=100;
                if(swap)
                {
                    Body first=protectChild.Bodies[16];
                    protectChild.Bodies[16]=protectChild.Bodies[17]; protectChild.Bodies[17]=first;
                }
                protectChild.Step(new PlayerCommand());
                Check(protectChild.IntentForBot(1)==BotIntent.Retreat,"A large sibling overrode the endangered child's retreat decision");
                Check(protectChild.Bodies[16].Steering.X<0&&protectChild.Bodies[17].Steering.X<0,
                    "AI siblings disagreed on escape direction depending on slot order");
                VerifySharedBotTarget(protectChild,1);
            }
            var returnGroup=BotScenario();
            returnGroup.Bodies[16]=BotBody(1,500,100,125);
            returnGroup.Bodies[17]=BotBody(1,100,110,125);
            returnGroup.Step(new PlayerCommand());
            Check(returnGroup.IntentForBot(1)==BotIntent.Regroup,"AI separated-fragment fixture did not regroup");
            Check(returnGroup.Bodies[16].Steering.X>0&&returnGroup.Bodies[17].Steering.X<0,
                "AI centered input did not steer both fragments inward");
            for(int tick=0;tick<250;tick++) returnGroup.Step(new PlayerCommand());
            int regroupCount=0;
            for(int i=16;i<32;i++) if(returnGroup.Bodies[i].Active) regroupCount++;
            Check(regroupCount==1,"AI merge-ready fragments did not return and merge");
            float expectedRegroupMass=600*(float)Math.Pow(1-.0023f,returnGroup.Tick/25);
            Check(Math.Abs(returnGroup.PlayerMass[1]-expectedRegroupMass)<.01f,"AI regroup merge lost mass beyond scheduled decay");

            var attack=BotScenario();
            attack.Bodies[16]=BotBody(1,600,100,100); attack.Bodies[32]=BotBody(2,100,112,100);
            attack.Step(new PlayerCommand());
            Check(attack.AISplitActions==1&&attack.Bodies[17].Active,"Safe split interception did not execute");
            Check(Math.Abs(attack.PlayerMass[1]-600)<.01f,"AI split lost mass");
            for(int tick=0;tick<20;tick++)
            {
                attack.Step(new PlayerCommand());
                if(!attack.Bodies[16].Active||!attack.Bodies[17].Active) break;
                VerifySharedBotTarget(attack,1);
            }

            // A virus burst gives each child a radial launch impulse. The
            // launch is intentionally visible, but the AI must still keep
            // the burst as one controllable group instead of sending every
            // child toward its own radial target.
            var burst=BotScenario();
            burst.Bodies[16]=BotBody(1,800,125,125);
            burst.VirusActive[0]=true; burst.VirusMass[0]=100; burst.Viruses[0]=new V2(125,125);
            burst.Step(new PlayerCommand());
            int burstCount=0;
            for(int i=16;i<32;i++) if(burst.Bodies[i].Active) burstCount++;
            Check(burstCount>1,"AI virus burst did not create a controllable fragment group");
            for(int tick=0;tick<30;tick++) burst.Step(new PlayerCommand());
            V2 burstCenter=new V2(); float burstMass=0;
            for(int i=16;i<32;i++) if(burst.Bodies[i].Active)
            { burstCenter+=burst.Bodies[i].Position*burst.Bodies[i].Mass; burstMass+=burst.Bodies[i].Mass; }
            burstCenter=burstMass>0?burstCenter/burstMass:new V2();
            float maxBurstSpread=0;
            for(int i=16;i<32;i++) if(burst.Bodies[i].Active)
                maxBurstSpread=Math.Max(maxBurstSpread,(burst.Bodies[i].Position-burstCenter).Length);
            Check(maxBurstSpread<45,"AI virus-burst fragments abandoned their shared group spread="+maxBurstSpread.ToString("F2"));

            var blocked=BotScenario();
            blocked.Bodies[16]=BotBody(1,600,100,100); blocked.Bodies[32]=BotBody(2,100,112,100);
            blocked.VirusActive[0]=true; blocked.VirusMass[0]=100; blocked.Viruses[0]=new V2(110,100);
            blocked.Step(new PlayerCommand());
            Check(blocked.AISplitActions==0,"AI split through a virus corridor");

            var risk=BotScenario();
            risk.Bodies[16]=BotBody(1,600,100,100); risk.Bodies[32]=BotBody(2,100,112,100);
            risk.Bodies[0]=BotBody(0,500,117,101);
            risk.Step(new PlayerCommand());
            Check(risk.AISplitActions==0,"AI exposed half-mass fragments to a larger enemy");

            var support=BotScenario(true);
            support.Bodies[0]=BotBody(0,600,100,100); support.Bodies[16]=BotBody(1,200,90,100);
            support.Bodies[32]=BotBody(2,100,120,100);
            support.Step(new PlayerCommand());
            Check(support.AISupportFeeds==1,"Assistant bot did not feed its engaged team leader");
            float loose=0; foreach(Pellet p in support.Pellets) if(p.Active) loose+=p.Mass;
            Check(Math.Abs(support.PlayerMass[1]+loose-200)<.01f,"Support feed lost mass");
            for(int tick=0;tick<5;tick++) support.Step(new PlayerCommand());
            Check(support.PlayerMass[0]>600,"Team leader did not receive support feed");

            var prepare=BotScenario(true);
            prepare.Bodies[0]=BotBody(0,300,100,100); prepare.Bodies[16]=BotBody(1,300,87,100);
            prepare.Bodies[32]=BotBody(2,240,121,100);
            prepare.Step(new PlayerCommand());
            Check(prepare.AISupportFeeds==1,"Team did not pool mass to prepare an attack against a comparable enemy");

            // Pooling with an AI leader belongs to old checkpoints/replays;
            // new pure-bot teams use the independent policy.
            var botTeam=new MatchSimulation(new MatchConfig(GameMode.Teams,players:3,foodCount:0,teamIds:new[]{2,1,1},independentBotTeams:false));
            Array.Clear(botTeam.Bodies,0,botTeam.Bodies.Length); Array.Clear(botTeam.VirusActive,0,botTeam.VirusActive.Length);
            botTeam.Bodies[0]=BotBody(0,100,120,100); botTeam.Bodies[16]=BotBody(1,600,100,100);
            botTeam.Bodies[32]=BotBody(2,200,90,100);
            botTeam.Step(new PlayerCommand());
            Check(botTeam.AISupportFeeds==1&&botTeam.IntentForBot(2)==BotIntent.Support,"AI teammates did not coordinate with an AI leader");

            var stolenFeed=BotScenario(true);
            stolenFeed.Bodies[0]=BotBody(0,600,100,100); stolenFeed.Bodies[16]=BotBody(1,200,90,100);
            stolenFeed.Bodies[32]=BotBody(2,100,95,100);
            stolenFeed.Step(new PlayerCommand());
            Check(stolenFeed.AISupportFeeds==0,"Support bot fed an enemy blocking the path to its teammate");

            var regroup=BotScenario();
            regroup.Bodies[16]=BotBody(1,100,100,100); regroup.Bodies[17]=BotBody(1,100,110,100);
            regroup.Step(new PlayerCommand());
            Check(regroup.IntentForBot(1)==BotIntent.Regroup,"Merge-ready bot did not regroup");
            Check(regroup.Bodies[16].Velocity.X>0&&regroup.Bodies[17].Velocity.X<1,"Regroup did not bring fragments together");
            Debug.Log("BALL_BOT_TACTICS PASSED");
        }
        private static void VerifySharedBotTarget(MatchSimulation sim,int owner)
        {
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            var targets=(V2[])typeof(MatchSimulation).GetField("movementTargets",flags).GetValue(sim);
            for(int id=owner*16;id<(owner+1)*16;id++) if(sim.Bodies[id].Active)
            {
                Body b=sim.Bodies[id];
                V2 offset=targets[owner]-(b.Position-b.Velocity*.02f);
                if(offset.LengthSquared<.001f||b.Steering.LengthSquared<.001f) continue;
                V2 a=offset.Normalized,c=b.Steering.Normalized;
                Check(a.X*c.X+a.Y*c.Y>.999f,"AI fragment steered away from the shared owner target");
            }
        }
        private static void VerifyBotMovementMatchesPlayer()
        {
            var human=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0));
            var bot=BotScenario();
            Array.Clear(human.Bodies,0,human.Bodies.Length);
            Array.Clear(human.VirusActive,0,human.VirusActive.Length);
            for(int i=0;i<2;i++)
            {
                human.Bodies[i]=BotBody(0,i==0?600:100,100+i*10,100+i*5);
                human.Bodies[i].Velocity=new V2(i==0?2:15,i==0?-1:12);
                bot.Bodies[16+i]=human.Bodies[i]; bot.Bodies[16+i].Owner=1;
            }
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            var directionField=typeof(MatchSimulation).GetField("directions",flags);
            ((V2[])directionField.GetValue(human))[0]=new V2(.6f,.8f);
            ((V2[])directionField.GetValue(bot))[1]=new V2(.6f,.8f);
            var split=typeof(MatchSimulation).GetMethod("Split",flags);
            split.Invoke(human,new object[]{0,new V2(.6f,.8f),.5f});
            split.Invoke(bot,new object[]{1,new V2(.6f,.8f),.5f});
            var move=typeof(MatchSimulation).GetMethod("AdvanceMovement",flags);
            for(int tick=0;tick<50;tick++)
            {
                if(tick==25)
                {
                    ((V2[])directionField.GetValue(human))[0]=new V2();
                    ((V2[])directionField.GetValue(bot))[1]=new V2();
                }
                move.Invoke(human,null); move.Invoke(bot,null);
                for(int i=0;i<16;i++) if(human.Bodies[i].Active)
                {
                    Body a=human.Bodies[i],b=bot.Bodies[16+i];
                    Check(b.Active&&(a.Position-b.Position).LengthSquared<.000001f&&
                        (a.Velocity-b.Velocity).LengthSquared<.000001f,
                        "AI used different split/movement physics from a human owner");
                }
                VerifySharedBotTarget(bot,1);
            }
            Debug.Log("BALL_AI_PLAYER_PHYSICS PASSED");
        }
        private static void VerifySceneRosterContract()
        {
            var sourcePlayers=new[]{new PlayerRecord(10,2,101,20,30,120),new PlayerRecord(11,1,205,40,50,80),new PlayerRecord(12,1,309,70,80,90)};
            var sourceBalls=new[]{new BallRecord(7,10,20,30,60),new BallRecord(8,10,22,30,60),new BallRecord(9,11,40,50,80),new BallRecord(10,12,70,80,90)};
            var roster=new SceneRoster(sourcePlayers,sourceBalls);
            sourcePlayers[0]=new PlayerRecord(99,0,999,0,0,0);
            Check(roster.Players[0].Id==10&&roster.Balls[0].UserId==10,"Scene roster did not own a defensive copy");
            Check(roster.ExternalTeamIds()[1]==205,"Scene roster lost external team ID");
            bool rejectedCount=false;
            try { new SceneRoster(new[]{new PlayerRecord(1,2,101,0,0,10)},new[]{new BallRecord(1,1,0,0,10)}); }
            catch(ArgumentException) { rejectedCount=true; }
            Check(rejectedCount,"Scene roster accepted a player/ball count mismatch");
            var config=new MatchConfig(GameMode.Teams,foodCount:0,sceneRoster:roster);
            var simulation=new MatchSimulation(config);
            Check(simulation.Config.Players==3&&simulation.Config.PlayerIds[0]==10&&simulation.Config.PlayerIds[2]==12&&simulation.Team(0)==0&&simulation.Team(2)==2,"Scene roster identity or teams were not mapped into match config");
            Check(simulation.Bodies[0].Mass==60&&simulation.Bodies[0].ExternalId==7&&simulation.Bodies[1].Mass==60&&simulation.Bodies[1].ExternalId==8&&simulation.Bodies[16].Mass==80&&simulation.Bodies[32].Position.X==70,"Scene roster balls were not applied to initial simulation state");
            Check(simulation.FindBodyByExternalId(10)==32&&simulation.FindBodyByExternalId(999)==-1,"Scene ball identity lookup failed");
            Check(simulation.ApplySceneDelta(SceneDelta.MoveBall(12,10,75,80)),"Scene move delta was not applied");
            Check(simulation.Bodies[32].Position.X==75&&simulation.Bodies[32].Velocity.LengthSquared==0,"Scene move delta produced invalid body state");
            Check(simulation.ApplySceneDelta(SceneDelta.SetScore(12,10,120))&&simulation.Bodies[32].Mass==120,"Scene score delta was not applied");
            Check(simulation.ApplySceneDelta(SceneDelta.SetScore(10,88))&&simulation.Bodies[32].Mass==88,"Official ball-only score delta was not applied");
            Check(simulation.ApplySceneDelta(SceneDelta.RemoveBall(12,10))&&!simulation.Bodies[32].Active,"Scene remove delta was not applied");
            Check(!simulation.ApplySceneDelta(SceneDelta.AddPlayer(12,1,205,75,80,90)),"AddPlayer accepted a mismatched external team");
            Check(simulation.ApplySceneDelta(SceneDelta.AddPlayer(12,1,309,75,80,90)),"Official AddPlayer scene delta was not applied");
            Check(simulation.Bodies[32].Active&&simulation.Bodies[32].Mass==90&&simulation.Bodies[32].Position.X==75,"AddPlayer did not restore the player base ball");
            Check(simulation.HasAuthoritativeBallCount(2)&&simulation.BallCountForRules(2)==1,"AddPlayer did not preserve official ballnum");
            Check(!simulation.ApplySceneDelta(SceneDelta.AddBall(12,7,75,80,120)),"Duplicate scene ball was accepted");
            Check(simulation.ApplySceneDelta(SceneDelta.AddFeed(12,90,90,14)),"Official AddFeed scene delta was not applied");
            int dynamicFeed=-1; for(int i=simulation.Config.FoodCount;i<simulation.Pellets.Length;i++) if(simulation.Pellets[i].Active) { dynamicFeed=i; break; }
            Check(dynamicFeed>=0&&simulation.Pellets[dynamicFeed].Mass==14,"AddFeed did not create a dynamic feed");
            Check(simulation.ApplySceneDelta(SceneDelta.AddWheel(4,100,100,100)),"Official AddWheel scene delta was not applied");
            bool wheelFound=false; for(int i=0;i<simulation.VirusActive.Length;i++) if(simulation.VirusActive[i]&&simulation.VirusMass[i]==100) { wheelFound=true; break; }
            Check(wheelFound,"AddWheel did not create a dynamic wheel");
            VerifySceneDeltas();
            VerifySceneAuthorityEvents();
            VerifySceneHydration();
        }
        private static void VerifySceneDeltas()
        {
            SceneDelta feed=SceneDelta.AddFeed(10,20,30,14), wheel=SceneDelta.AddWheel(4,40,50,100), score=SceneDelta.SetScore(10,7,88);
            Check(feed.Kind==SceneDeltaKind.AddFeed&&wheel.Kind==SceneDeltaKind.AddWheel&&score.Kind==SceneDeltaKind.Score,"Scene delta factory lost official event kinds");
            Check(feed.UserId==10&&wheel.UserId==4&&score.BallId==7&&score.Score==88,"Scene delta fields were mapped incorrectly");
            SceneDelta player=SceneDelta.AddPlayer(10,2,101,20,30,120);
            Check(player.Kind==SceneDeltaKind.AddPlayer&&player.BallCount==2,"AddPlayer lost official ballnum");
        }
        private static void VerifySceneAuthorityEvents()
        {
            var players=new[]{new PlayerRecord(10,1,101,0,0,300),new PlayerRecord(11,2,101,0,0,100),new PlayerRecord(12,1,205,0,0,80)};
            var balls=new[]{new BallRecord(1,10,125,125,300),new BallRecord(2,11,125,125,100),new BallRecord(3,11,220,220,20),new BallRecord(4,12,220,220,80)};
            var authority=new SceneAuthorityAdapter(new MatchSimulation(new MatchConfig(GameMode.Teams,players:3,foodCount:0,sceneRoster:new SceneRoster(players,balls))));
            Check(authority.ApplyEvent(SceneEvent.Eat(7,10,1,11,2)),"Scene MsgEat did not apply the first friendly ingestion");
            Check(!authority.ApplyEvent(SceneEvent.Eat(7,10,1,11,2)),"Duplicate numbered MsgEat was applied twice");
            Check(!authority.Simulation.Bodies[16].Active&&authority.Simulation.Bodies[17].Active,"Friendly event removed the wrong target ball or cleared the protected last ball");
            Check(authority.Simulation.BallCountForRules(1)==1&&Math.Abs(authority.Simulation.Bodies[0].Mass-400)<.001f,"Friendly event did not update mass and authoritative ball count");
            Check(!authority.ApplyEvent(SceneEvent.Eat(8,10,1,11,3)),"Friendly event consumed the final target ball");
            Check(!authority.ApplyEvent(SceneEvent.Eat(8,10,1,11,2)),"Already removed friendly target was not idempotent");

            var byBallId = new SceneAuthorityAdapter(new MatchSimulation(new MatchConfig(GameMode.Teams,players:3,foodCount:0,sceneRoster:new SceneRoster(players,balls))));
            Check(byBallId.ApplyEvent(SceneEvent.EatByBallIds(7,1,2)),"MsgEat with only ball IDs was not resolved through the scene roster");
            Check(Math.Abs(byBallId.Simulation.Bodies[0].Mass-400)<.001f,"Ball-only MsgEat did not update the receiver mass");
            byBallId.BeginScene(12);
            Check(byBallId.SceneGeneration==12,"Scene generation did not advance for a new snapshot");
        }
        private static void VerifySceneHydration()
        {
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Teams,players:3,foodCount:0));
            for(int i=0;i<MatchConfig.MaxFragments;i++) simulation.Bodies[i].Active=false;
            Check(simulation.ApplySceneDelta(SceneDelta.AddPlayer(0,2,1,100,100,200)),"Multi-ball AddPlayer was rejected during hydration");
            Check(simulation.IsAuthoritativeHydrating(0)&&simulation.BallCountForRules(0)==2,
                "Multi-ball AddPlayer did not enter authoritative hydration");
            int active=0; for(int i=0;i<MatchConfig.MaxFragments;i++) if(simulation.Bodies[i].Active) active++;
            Check(active==0,"Hydrating AddPlayer created a collidable placeholder ball");
            Check(simulation.ApplySceneDelta(SceneDelta.AddBall(0,101,100,100,120)),"First AddBall did not hydrate");
            Check(simulation.IsAuthoritativeHydrating(0)&&simulation.BallCountForRules(0)==2,
                "Hydration count changed after the first AddBall");
            Check(simulation.ApplySceneDelta(SceneDelta.AddBall(0,102,110,100,80)),"Second AddBall did not hydrate");
            Check(!simulation.IsAuthoritativeHydrating(0)&&simulation.BallCountForRules(0)==2,
                "Hydration did not close at the official ballnum");
            active=0; for(int i=0;i<MatchConfig.MaxFragments;i++) if(simulation.Bodies[i].Active) active++;
            Check(active==2,"Hydration produced the wrong active body count");

            var single=new MatchSimulation(new MatchConfig(GameMode.Teams,players:3,foodCount:0));
            for(int i=0;i<MatchConfig.MaxFragments;i++) single.Bodies[i].Active=false;
            Check(single.ApplySceneDelta(SceneDelta.AddPlayer(0,1,1,100,100,200)),"Single-ball AddPlayer was rejected");
            Check(single.ApplySceneDelta(SceneDelta.AddBall(0,103,100,100,200)),"AddBall did not replace the unqualified AddPlayer body");
            Check(single.BallCountForRules(0)==1,"Replacing the AddPlayer body double-counted the ball");
            active=0; for(int i=0;i<MatchConfig.MaxFragments;i++) if(single.Bodies[i].Active) active++;
            Check(active==1&&single.FindBodyByExternalId(103)>=0,"Qualified AddBall left a duplicate placeholder");
        }
        private static void VerifyTeamCollision(bool sameTeam, bool targetHasSibling)
        {
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Teams,players:6,foodCount:0,teamIds:new[]{1,2,3,1,2,3}));
            for(int v=0;v<simulation.Viruses.Length;v++) simulation.VirusActive[v]=false;
            for(int i=0;i<51;i++) simulation.Step(new PlayerCommand());
            Array.Clear(simulation.Bodies,0,simulation.Bodies.Length);
            int otherOwner=sameTeam?3:1;
            simulation.Bodies[0]=new Body {Active=true,Owner=0,Mass=140,Position=new V2(125,125),Previous=new V2(125,125)};
            simulation.Bodies[otherOwner*16]=new Body {Active=true,Owner=otherOwner,Mass=100,Position=new V2(125,125),Previous=new V2(125,125)};
            if (targetHasSibling)
                simulation.Bodies[otherOwner*16+1]=new Body {Active=true,Owner=otherOwner,Mass=20,Position=new V2(220,220),Previous=new V2(220,220)};
            simulation.Step(new PlayerCommand());
            bool shouldRemain = sameTeam && !targetHasSibling;
            Check(simulation.Bodies[otherOwner*16].Active==shouldRemain,"Team collision policy did not enforce last-fragment friendly ingestion");
            if (sameTeam && targetHasSibling)
                Check(simulation.Bodies[otherOwner*16+1].Active,"Friendly ingestion cleared the protected final fragment");
        }
        private static void VerifyTeamCollisionSnapshot()
        {
            // A same-team receiver touches two fragments of one target in the
            // same tick. Native iterator advancement consumes one and leaves
            // the final fragment protected; a frozen count would consume both.
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Teams,players:6,foodCount:0,teamIds:new[]{1,2,3,1,2,3}));
            for(int v=0;v<simulation.Viruses.Length;v++) simulation.VirusActive[v]=false;
            for(int i=0;i<51;i++) simulation.Step(new PlayerCommand());
            Array.Clear(simulation.Bodies,0,simulation.Bodies.Length);
            simulation.Bodies[0]=new Body {Active=true,Owner=0,Mass=1000,Position=new V2(125,125),Previous=new V2(125,125)};
            // Keep the target fragments apart so qcore's same-owner merge
            // pass cannot legitimately reduce them to one before the team
            // gate is evaluated.
            simulation.Bodies[48]=new Body {Active=true,Owner=3,Mass=100,Position=new V2(120,125),Previous=new V2(120,125)};
            simulation.Bodies[49]=new Body {Active=true,Owner=3,Mass=100,Position=new V2(130,125),Previous=new V2(130,125)};
            simulation.Step(new PlayerCommand());
            Check(simulation.Bodies[48].Active!=simulation.Bodies[49].Active,
                "Same-team collision pass did not leave exactly one final fragment");
        }
        private static void VerifyAuthoritativeTeamBallCount()
        {
            var players=new[]{
                new PlayerRecord(10,1,101,20,20,140),
                new PlayerRecord(11,2,101,40,40,120),
                new PlayerRecord(12,1,205,80,80,100)};
            var balls=new[]{
                new BallRecord(1,10,20,20,140),
                new BallRecord(2,11,40,40,100),
                new BallRecord(3,11,200,200,20),
                new BallRecord(4,12,80,80,100)};
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Teams,players:3,foodCount:0,sceneRoster:new SceneRoster(players,balls)));
            for(int v=0;v<simulation.Viruses.Length;v++) simulation.VirusActive[v]=false;
            Check(simulation.HasAuthoritativeBallCount(1)&&simulation.BallCountForRules(1)==2,
                "Scene roster did not expose the official target ballnum");
            for(int i=0;i<51;i++) simulation.Step(new PlayerCommand());
            simulation.Bodies[0]=new Body {Active=true,Owner=0,Mass=300,Position=new V2(125,125),Previous=new V2(125,125)};
            simulation.Bodies[16]=new Body {Active=true,Owner=1,ExternalId=2,Mass=100,Position=new V2(125,125),Previous=new V2(125,125)};
            simulation.Bodies[17]=new Body {Active=true,Owner=1,ExternalId=3,Mass=20,Position=new V2(220,220),Previous=new V2(220,220)};
            simulation.Step(new PlayerCommand());
            Check(!simulation.Bodies[16].Active&&simulation.Bodies[17].Active,
                "Same-team target with authoritative two-ball count did not stop at one ball");
            var finalBall = new MatchSimulation(simulation.Config);
            for(int v=0;v<finalBall.Viruses.Length;v++) finalBall.VirusActive[v]=false;
            Check(!finalBall.ApplySceneDelta(SceneDelta.RemoveBall(12,3)),"Wrong player removed another player's ball");
            Check(finalBall.ApplySceneDelta(SceneDelta.RemoveBall(11,3))&&finalBall.BallCountForRules(1)==1,
                "DelBall did not reduce the official target ballnum");
            finalBall.Bodies[0]=new Body {Active=true,Owner=0,Mass=300,Position=new V2(125,125),Previous=new V2(125,125)};
            finalBall.Bodies[16]=new Body {Active=true,Owner=1,ExternalId=2,Mass=100,Position=new V2(125,125),Previous=new V2(125,125)};
            finalBall.Step(new PlayerCommand());
            Check(finalBall.Bodies[16].Active,"Same-team last-ball target was incorrectly consumed after DelBall");
        }
        private static void VerifyTeamRespawn()
        {
            var simulation=new MatchSimulation(new MatchConfig(GameMode.Teams,players:6,foodCount:0,teamIds:new[]{1,2,3,1,2,3}));
            for(int v=0;v<simulation.Viruses.Length;v++) simulation.VirusActive[v]=false;
            simulation.Bodies[0].Active=false;
            simulation.Bodies[48].Active=false;
            simulation.Step(new PlayerCommand());
            Check(simulation.TeamMass[simulation.Team(0)]==0,"Dead team member remained in aggregate team mass");
            for(int i=0;i<74;i++) simulation.Step(new PlayerCommand());
            Check(!simulation.Bodies[0].Active,"Team member respawned before the three-second deadline");
            simulation.Step(new PlayerCommand());
            Check(simulation.Bodies[0].Active&&simulation.TeamMass[simulation.Team(0)]>0,"Team member respawn did not restore aggregate state");
        }
        private static void VerifyIngestion()
        {
            foreach(float receiverMass in new[] {129.999f,130f,130.1f})
            {
                var sim=new MatchSimulation(new MatchConfig(GameMode.Free,players:2,foodCount:0));
                for(int i=0;i<51;i++)
                {
                    sim.Bodies[0].Position=new V2(30,30); sim.Bodies[16].Position=new V2(220,220);
                    sim.Step(new PlayerCommand());
                }
                for(int v=0;v<sim.Viruses.Length;v++) sim.Viruses[v]=new V2(10,10);
                sim.Bodies[0].Active=sim.Bodies[16].Active=true;
                sim.Bodies[0].Mass=receiverMass; sim.Bodies[16].Mass=100;
                sim.Bodies[0].Position=sim.Bodies[16].Position=new V2(125,125);
                sim.Bodies[0].Velocity=sim.Bodies[16].Velocity=new V2();
                sim.Step(new PlayerCommand());
                // Main compares against target+Q20(target*314572/Q20).
                // For target 100 the strict threshold is below 130, while
                // 129.999 remains below it. Exact decimal 1.3 is not its gate.
                bool consumed=receiverMass>=130f;
                Check(sim.Bodies[16].Active!=consumed,"Main Q20 ingestion mass boundary changed: receiver="+receiverMass);
                if(consumed) Check(Math.Abs(sim.Bodies[0].Mass-(receiverMass+100))<.001f,"Enemy ingestion lost mass");
            }
        }
        private static void VerifyVisualRadius()
        {
            var state=new BodyVisualState();
            float initial=state.Advance(1,1000,0);
            Check(Math.Abs(initial-6.43f)<.0001f,"Display radius quantization differs from recovered formula");
            float shrinking=state.Advance(1,500,1f/60);
            Check(shrinking<initial&&shrinking>BodyVisualState.DisplayRadius(500),"Split radius jumped to its target");
            float growing=state.Advance(1,1500,1f/60);
            Check(growing>shrinking&&growing<BodyVisualState.DisplayRadius(1500),"Merge retarget lost radius continuity");
            for(int i=0;i<120;i++) state.Advance(1,1500,1f/60);
            Check(Math.Abs(state.Radius-BodyVisualState.DisplayRadius(1500))<.0001f,"Radius never settled");
            Check(state.Advance(2,50,0)==BodyVisualState.DisplayRadius(50),"Reused slot inherited old radius animation");
        }
    }
}
