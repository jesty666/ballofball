using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Ball.Domain;
using Ball.Runtime;
using UnityEditor;
using UnityEngine;

namespace Ball.Editor
{
    public static class OfficialArrowVerification
    {
        private const BindingFlags PrivateInstance=BindingFlags.Instance|BindingFlags.NonPublic;
        private static readonly FieldInfo CachedPercent=typeof(ControlSettings).GetField("arrowRotatePercent",BindingFlags.Static|BindingFlags.NonPublic);
        [Serializable] private sealed class Report
        {
            public bool passed;public int checks;public string error="",unityVersion="";
            public string scope="Actual ordinary 2D WorldRenderer meshes follow each body's current velocity and continuous Unity Transform.localRotation, with the source strict sqrMagnitude > .001 update gate. Every reversal mesh vertex is compared with the XY projection of a real Transform applied to the original curved-tail outline, including shortening, shear and mirroring. Coefficients are seeded at four initialization time steps; real Time.deltaTime sampling and setting refresh are checked separately. Fresh lives start at identity. Explicit visibility and 3D target/hysteresis remain project policies.";
            public int[] initializationFps={30,60,120,144};
            public float[] first90Degrees;
            public float freshProjectDegrees,freshSourceDegrees;
            public List<ReverseSample> reverseSamples=new List<ReverseSample>();
            public List<VelocitySample> velocitySamples=new List<VelocitySample>();
        }
        [Serializable] private sealed class VelocitySample
        {
            public string scenario;public Vector2 stick,velocity,physicalTargetDirection;
            public float actualDegrees,expectedDegrees,targetDegrees;
        }
        [Serializable] private sealed class ReverseSample
        {
            public string sequence;public int frame;public float coefficient;
            public Vector2 target,rawAxis,rawSide;public Quaternion targetRotation,sourceRotation;
            public Vector3 sourceRight,sourceUp;
            public float rawAxisLength,meshLength,expectedMeshLength,meshWidth,expectedMeshWidth,rotationDifference,maximumVertexProjectionError;
        }
        private struct Measurement
        {
            public V2 Axis,Side;public float Length,ExpectedLength,Width,ExpectedWidth,LocalLength,Radius,Gap;
        }
        private static Report report;
        private static void Check(bool value,string reason)
        { report.checks++;if(!value)throw new InvalidOperationException(reason); }
        private static void Near(float actual,float expected,string reason,float tolerance=.00001f)
        { Check(Mathf.Abs(actual-expected)<tolerance,reason+": actual="+actual+" expected="+expected); }
        private static void AngleNear(float actual,float expected,string reason)
        { Check(Mathf.Abs(Mathf.DeltaAngle(actual,expected))<.003f,reason+": actual="+actual+" expected="+expected); }

        [MenuItem("Ball/Verify Official Arrow")]
        public static void Run()
        {
            const string preference="controls.arrowTurnSpeed";
            bool hadPreference=PlayerPrefs.HasKey(preference),saved3D=AppearanceSettings.ThreeDimensional;
            int savedPreference=PlayerPrefs.GetInt(preference);
            float savedCache=(float)CachedPercent.GetValue(null);
            report=new Report{unityVersion=Application.unityVersion};
            try
            {
                AppearanceSettings.ThreeDimensional=false;
                PlayerPrefs.DeleteKey(preference);CachedPercent.SetValue(null,-1f);
                VerifyPresetsAndCache();
                VerifyRenderedTurns();
                VerifyFreshInitializationPolicy();
                VerifyIndependentVelocities();
                VerifyLowSpeedAndLives();
                VerifyLegacy3D();
                VerifyContinuousQuaternion();
                report.passed=true;
            }
            catch(Exception error)
            { report.error=error.ToString();Debug.LogException(error); }
            finally
            {
                if(hadPreference)PlayerPrefs.SetInt(preference,savedPreference);else PlayerPrefs.DeleteKey(preference);
                CachedPercent.SetValue(null,savedCache);AppearanceSettings.ThreeDimensional=saved3D;PlayerPrefs.Save();
                string path=Argument("-officialArrowReport");
                if(string.IsNullOrEmpty(path))path=Path.Combine(Application.persistentDataPath,"OfficialArrowVerification/report.json");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                File.WriteAllText(path,JsonUtility.ToJson(report,true));
            }
            if(!report.passed)
            { if(Application.isBatchMode)EditorApplication.Exit(1);throw new InvalidOperationException(report.error); }
            Debug.Log("OFFICIAL_ARROW_VERIFICATION PASS checks="+report.checks+" actual_mesh quaternion_lerp percentage_cache current_velocity low_speed_hold lifecycle legacy_3d");
        }

        private static void VerifyPresetsAndCache()
        {
            Check(ControlSettings.ArrowTurnSpeed==3,"Fresh arrow preset must be 3");
            Near(ControlSettings.ArrowRotateRatio,10,"Default preset must mean 10 percent");
            float initial=ControlSettings.ArrowRotatePercent;
            Near(initial,Mathf.Lerp(Mathf.Clamp01(Time.deltaTime*16),1,.1f),"First read must sample real scaled Time.deltaTime");
            var world=World();world.Bodies[0]=Cell(0,1,125,125);var renderer=new WorldRenderer();
            try
            {
                CachedPercent.SetValue(null,-1f);Draw(renderer,world,new V2(1,0),1f/60);
                Near((float)CachedPercent.GetValue(null),-1,"A stationary fresh arrow must not initialize the coefficient");
                Near(Quaternion.Angle(Rotation(renderer,0),Quaternion.identity),0,"A stationary fresh arrow must remain identity",.003f);
                world.Bodies[0].Velocity=new V2(0,1);Draw(renderer,world,new V2(1,0),1f/60);
                Near((float)CachedPercent.GetValue(null),Mathf.Lerp(Mathf.Clamp01(Time.deltaTime*16),1,.1f),
                    "The first above-threshold velocity update must capture its coefficient");
            }
            finally{renderer.Dispose();}
            CachedPercent.SetValue(null,.347f);
            Near(ControlSettings.ArrowRotatePercent,.347f,"Reads must retain the captured coefficient");
            float[] percentages={5,7.5f,10,12.5f,15};
            for(int preset=1;preset<=5;preset++)
            {
                CachedPercent.SetValue(null,.347f);ControlSettings.ArrowTurnSpeed=preset;
                Near(ControlSettings.ArrowRotateRatio,percentages[preset-1],"Preset percentage "+preset);
                Near(ControlSettings.ArrowRotatePercent,Mathf.Lerp(Mathf.Clamp01(Time.deltaTime*16),1,percentages[preset-1]/100),
                    "Setting assignment must refresh the coefficient "+preset);
            }
            ControlSettings.ArrowTurnSpeed=3;
            CachedPercent.SetValue(null,.347f);ControlSettings.ArrowTurnSpeed=3;
            Near(ControlSettings.ArrowRotatePercent,Mathf.Lerp(Mathf.Clamp01(Time.deltaTime*16),1,.1f),
                "Assigning the same preset must still refresh the source cache");
        }

        private static MatchSimulation World()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:2,foodCount:0,minimumViruses:0));
            Array.Clear(sim.Bodies,0,sim.Bodies.Length);return sim;
        }
        private static Body Cell(int owner,int life,float x,float y)
        { return new Body{Active=true,Owner=owner,Generation=life,Mass=600,Position=new V2(x,y),Previous=new V2(x,y)}; }
        private static void Draw(WorldRenderer renderer,MatchSimulation world,V2 direction,float delta,int owner=0)
        { renderer.SetMovementIndicator(owner,direction);renderer.Render(world,1,delta,owner); }
        private static void DrawVelocity(WorldRenderer renderer,MatchSimulation world,V2 velocity,float delta)
        { world.Bodies[0].Velocity=velocity;Draw(renderer,world,new V2(1,0),delta); }
        private static Measurement Measure(WorldRenderer renderer,int slot,int visibleIndex=0,Transform reference=null)
        {
            V2 point;Check(renderer.TryGetBodyPosition(slot,out point),"Arrow source body missing");
            var mesh=(Mesh)typeof(WorldRenderer).GetField("directionMesh",PrivateInstance).GetValue(renderer);
            Vector3[] vertices=mesh.vertices;
            Check(vertices.Length>=14*(visibleIndex+1)&&mesh.triangles.Length>0,"Arrow mesh missing its curved-tail geometry");
            int first=visibleIndex*14;
            Vector3 tip=vertices[first],tailCenter=(vertices[first+1]+vertices[first+13])*.5f;
            float radius=((float[])typeof(WorldRenderer).GetField("radii",PrivateInstance).GetValue(renderer))[slot];
            float pixelsPerUnit=Mathf.Max(1,renderer.Camera.pixelHeight)/Mathf.Max(.001f,2*renderer.Camera.orthographicSize);
            float scale=Mathf.Max(1,renderer.Camera.pixelHeight)/720f;
            float length=Mathf.Max(2*radius*pixelsPerUnit*.18f,7*scale)/pixelsPerUnit;
            float gap=3*scale/pixelsPerUnit,reach=radius+gap+length;
            Vector3 sourceRight=reference!=null?reference.right:Rotation(renderer,slot)*Vector3.right;
            Vector3 sourceUp=reference!=null?reference.up:Rotation(renderer,slot)*Vector3.up;
            return new Measurement{Axis=new V2(tip.x-point.X,tip.y-point.Y)/reach,
                Side=new V2(vertices[first+1].x-vertices[first+13].x,vertices[first+1].y-vertices[first+13].y)/(length*1.9f),
                Length=Vector3.Distance(tip,tailCenter),ExpectedLength=length*new Vector2(sourceRight.x,sourceRight.y).magnitude,
                Width=Vector3.Distance(vertices[first+1],vertices[first+13]),ExpectedWidth=length*1.9f*new Vector2(sourceUp.x,sourceUp.y).magnitude,
                LocalLength=length,Radius=radius,Gap=gap};
        }
        private static void CheckMeasurement(WorldRenderer renderer,int slot,Measurement sample)
        {
            V2 cached=((V2[])typeof(WorldRenderer).GetField("movementAxes",PrivateInstance).GetValue(renderer))[slot];
            Quaternion rotation=Rotation(renderer,slot);Vector3 right=rotation*Vector3.right,up=rotation*Vector3.up;
            Near(Quaternion.Dot(rotation,rotation),1,"Full cached arrow rotation lost unit length",.00003f);
            Near((cached-new V2(right.x,right.y)).Length,0,"Raw cached arrow axis differs from its full rotation",.00003f);
            Near((sample.Axis-new V2(right.x,right.y)).Length,0,"Raw mesh direction differs from its full rotation",.00003f);
            Near((sample.Side-new V2(up.x,up.y)).Length,0,"Raw mesh width axis differs from its full rotation",.00003f);
            Near(sample.Length,sample.ExpectedLength,"Arrow projected length differs from the source Transform",.0001f);
            Near(sample.Width,sample.ExpectedWidth,"Arrow projected width differs from the source Transform",.0001f);
        }
        private static float VertexProjectionError(WorldRenderer renderer,int slot,Measurement sample,Transform reference)
        {
            V2 point;Check(renderer.TryGetBodyPosition(slot,out point),"Arrow source body missing for vertex reference");
            reference.position=new Vector3(point.X,point.Y,0);
            var mesh=(Mesh)typeof(WorldRenderer).GetField("directionMesh",PrivateInstance).GetValue(renderer);
            Vector3[] actual=mesh.vertices;float maximum=0;
            for(int vertex=0;vertex<14;vertex++)
            {
                Vector3 local;
                if(vertex==0)local=new Vector3(sample.Radius+sample.Gap+sample.LocalLength,0,0);
                else
                {
                    float t=(vertex-1)/12f;
                    local=new Vector3(sample.Radius+sample.Gap+4*t*(1-t)*sample.LocalLength*.34f,
                        (1-2*t)*sample.LocalLength*.95f,0);
                }
                Vector3 expected=reference.TransformPoint(local);
                maximum=Mathf.Max(maximum,new Vector2(actual[vertex].x-expected.x,actual[vertex].y-expected.y).magnitude);
            }
            return maximum;
        }
        private static V2 Axis(WorldRenderer renderer,int slot,int visibleIndex=0)
        {
            Measurement sample=Measure(renderer,slot,visibleIndex);CheckMeasurement(renderer,slot,sample);
            return sample.Axis;
        }
        private static float Degrees(V2 axis)=>Mathf.Atan2(axis.Y,axis.X)*Mathf.Rad2Deg;
        private static V2 Direction(float degrees)
        { float radians=degrees*Mathf.Deg2Rad;return new V2(Mathf.Cos(radians),Mathf.Sin(radians)); }
        private static float ReferenceTurn(float from,float to,float percent)
        {
            double a=from*Math.PI/360,b=to*Math.PI/360;
            double z0=Math.Sin(a),w0=Math.Cos(a),z1=Math.Sin(b),w1=Math.Cos(b);
            if(z0*z1+w0*w1<0){z1=-z1;w1=-w1;}
            return (float)(Math.Atan2(z0*(1-percent)+z1*percent,w0*(1-percent)+w1*percent)*360/Math.PI);
        }
        private static Quaternion Rotation(WorldRenderer renderer,int slot)
        { return ((Quaternion[])typeof(WorldRenderer).GetField("movementRotations",PrivateInstance).GetValue(renderer))[slot]; }
        private static Quaternion TargetRotation(V2 direction)
        { return Quaternion.FromToRotation(Vector3.right,new Vector3(direction.X,direction.Y,0)); }
        private static void FreshRotation(WorldRenderer renderer,int slot,V2 velocity,string reason)
        {
            Quaternion expected=velocity.LengthSquared>.001f?Quaternion.Lerp(Quaternion.identity,TargetRotation(velocity),.34f):Quaternion.identity;
            Near(Quaternion.Angle(Rotation(renderer,slot),expected),0,reason,.003f);
            Vector3 forward=expected*Vector3.right;V2 actual=Measure(renderer,slot,slot==1?1:0).Axis;
            Near((actual-new V2(forward.x,forward.y)).Length,0,reason+" raw mesh projection",.00003f);
        }

        private static void VerifyContinuousQuaternion()
        {
            V2[][] sequences={
                new[]{new V2(-1,0),new V2(-1,0),new V2(-1,0),new V2(0,1),new V2(0,1),new V2(1,0)},
                new[]{Direction(180),Direction(180),Direction(-180),Direction(-180),Direction(90),Direction(-90)},
                new[]{Direction(170),Direction(179),Direction(-179),Direction(-170),Direction(179),Direction(-179)},
                new[]{Direction(-170),Direction(-179),Direction(179),Direction(170),Direction(-179),Direction(179)}
            };
            string[] names={"exact_left_then_up","positive_negative_180","cross_positive_180","cross_negative_180"};
            string geometryFailure=null;
            for(int sequence=0;sequence<sequences.Length;sequence++)
            {
                var world=World();world.Bodies[0]=Cell(0,1,0,0);
                var renderer=new WorldRenderer();var referenceObject=new GameObject("OfficialArrowRotationReference");
                Transform reference=referenceObject.transform;reference.localRotation=Quaternion.identity;
                try
                {
                    renderer.Camera.aspect=16f/9f;CachedPercent.SetValue(null,.34f);
                    DrawVelocity(renderer,world,new V2(1,0),1f/60);
                    for(int frame=0;frame<sequences[sequence].Length;frame++)
                    {
                        V2 velocity=sequences[sequence][frame];Quaternion target=TargetRotation(velocity);
                        reference.localRotation=Quaternion.Lerp(reference.localRotation,target,.34f);
                        DrawVelocity(renderer,world,velocity,1f/60);
                        Measurement sample=Measure(renderer,0,0,reference);
                        V2 cached=((V2[])typeof(WorldRenderer).GetField("movementAxes",PrivateInstance).GetValue(renderer))[0];
                        float difference=Quaternion.Angle(Rotation(renderer,0),reference.localRotation);
                        float projectionError=VertexProjectionError(renderer,0,sample,reference);
                        report.reverseSamples.Add(new ReverseSample{
                            sequence=names[sequence],frame=frame,coefficient=.34f,target=new Vector2(velocity.X,velocity.Y),
                            targetRotation=target,sourceRotation=reference.localRotation,sourceRight=reference.right,sourceUp=reference.up,
                            rawAxis=new Vector2(cached.X,cached.Y),rawSide=new Vector2(sample.Side.X,sample.Side.Y),rawAxisLength=cached.Length,
                            meshLength=sample.Length,expectedMeshLength=sample.ExpectedLength,
                            meshWidth=sample.Width,expectedMeshWidth=sample.ExpectedWidth,rotationDifference=difference,
                            maximumVertexProjectionError=projectionError});
                        Near(difference,0,"Full quaternion recurrence differs from actual Transform: "+names[sequence]+" frame "+frame,.003f);
                        Near((sample.Axis-new V2(reference.right.x,reference.right.y)).Length,0,
                            "Raw mesh axis differs from Transform.right projection",.00003f);
                        try
                        {
                            CheckMeasurement(renderer,0,sample);
                            Near((sample.Side-new V2(reference.up.x,reference.up.y)).Length,0,
                                "Raw mesh width axis differs from Transform.up projection",.00003f);
                            Near(projectionError,0,"Curved-tail vertices differ from the actual Transform projection",.0001f);
                        }
                        catch(InvalidOperationException error){if(geometryFailure==null)geometryFailure=names[sequence]+" frame "+frame+": "+error.Message;}
                    }
                }
                finally{renderer.Dispose();UnityEngine.Object.DestroyImmediate(referenceObject);}
            }
            Check(geometryFailure==null,"Unity reversal geometry differs from the source Transform projection: "+geometryFailure);
        }

        private static void VerifyFreshInitializationPolicy()
        {
            var world=World();world.Bodies[0]=Cell(0,1,125,125);
            var renderer=new WorldRenderer();var sourceObject=new GameObject("OfficialFreshArrowReference");
            try
            {
                CachedPercent.SetValue(null,.34f);sourceObject.transform.localRotation=Quaternion.identity;
                sourceObject.transform.localRotation=Quaternion.Lerp(sourceObject.transform.localRotation,TargetRotation(new V2(0,1)),.34f);
                DrawVelocity(renderer,world,new V2(0,1),1f/60);
                report.freshProjectDegrees=Degrees(Axis(renderer,0));
                report.freshSourceDegrees=Degrees(new V2(sourceObject.transform.right.x,sourceObject.transform.right.y));
                AngleNear(report.freshProjectDegrees,report.freshSourceDegrees,"Fresh arrow must begin at identity and interpolate on its first update");
                AngleNear(report.freshProjectDegrees,29.899105f,"Fresh arrow first-update golden value");
            }
            finally{renderer.Dispose();UnityEngine.Object.DestroyImmediate(sourceObject);}
        }

        private static void VerifyRenderedTurns()
        {
            // Closed-form normalized quaternion interpolation from 0 to 90
            // degrees, with source initialization deltas of 1/fps.
            float[] coefficients={.58f,.34f,.22f,.2f};
            float[] golden={52.583371f,29.899105f,18.881291f,17.086310f};
            report.first90Degrees=new float[coefficients.Length];
            for(int rate=0;rate<coefficients.Length;rate++)
            {
                var world=World();world.Bodies[0]=Cell(0,1,125,125);
                var renderer=new WorldRenderer();float dt=1f/report.initializationFps[rate];
                try
                {
                    renderer.Camera.aspect=16f/9f;CachedPercent.SetValue(null,coefficients[rate]);
                    DrawVelocity(renderer,world,new V2(1,0),dt);AngleNear(Degrees(Axis(renderer,0)),0,"Fresh life direction");
                    DrawVelocity(renderer,world,new V2(0,1),dt);
                    float current=Degrees(Axis(renderer,0));report.first90Degrees[rate]=current;
                    AngleNear(current,golden[rate],"Actual 90-degree mesh turn at "+report.initializationFps[rate]);
                    // The source uses its cached coefficient even when later
                    // render intervals differ or no simulation time advances.
                    foreach(float nextDelta in new[]{dt*.25f,0,dt*2})
                    {
                        float expected=ReferenceTurn(current,90,coefficients[rate]);
                        DrawVelocity(renderer,world,new V2(0,1),nextDelta);current=Degrees(Axis(renderer,0));
                        AngleNear(current,expected,"Captured coefficient must survive changed render deltas");
                        Near(ControlSettings.ArrowRotatePercent,coefficients[rate],"Renderer refreshed a captured coefficient");
                    }
                    renderer.SetMovementIndicator(-1,new V2());
                    DrawVelocity(renderer,world,Direction(170),dt);
                    float start=Degrees(Axis(renderer,0));DrawVelocity(renderer,world,Direction(-170),dt);
                    AngleNear(Degrees(Axis(renderer,0)),ReferenceTurn(start,-170,coefficients[rate]),"Angle wrap must take the short quaternion path");
                }
                finally{renderer.Dispose();}
            }
        }

        private static void VerifyIndependentVelocities()
        {
            string[] names={"native_main_inertial_turn","split_launch","fragment_separation","wall_rebound"};
            V2[] velocities={new V2(4.501f,.129f),new V2(20,4),new V2(-.3f,.2f),new V2(-.5f,.125f)};
            V2[] sticks={new V2(0,1),new V2(0,1),new V2(1,0),new V2(1,0)};
            for(int i=0;i<names.Length;i++)
            {
                var world=World();world.Bodies[0]=Cell(0,1,125,125);
                world.Bodies[0].Velocity=velocities[i];world.Bodies[0].LastVelocity=new V2(0,-10);
                var renderer=new WorldRenderer();
                try
                {
                    CachedPercent.SetValue(null,.34f);Draw(renderer,world,sticks[i],1f/60);
                    float radius=world.Bodies[0].Radius;
                    V2 target=MovementTargetRules.FromBounds(125-radius,125+radius,125-radius,125+radius,sticks[i]);
                    V2 physicalDirection=(target-world.Bodies[0].Position).Normalized;
                    Vector3 expectedRight=Quaternion.Lerp(Quaternion.identity,TargetRotation(velocities[i]),.34f)*Vector3.right;
                    float expected=Degrees(new V2(expectedRight.x,expectedRight.y));
                    float actual=Degrees(Axis(renderer,0));
                    report.velocitySamples.Add(new VelocitySample{scenario=names[i],stick=new Vector2(sticks[i].X,sticks[i].Y),
                        velocity=new Vector2(velocities[i].X,velocities[i].Y),physicalTargetDirection=new Vector2(physicalDirection.X,physicalDirection.Y),
                        actualDegrees=actual,expectedDegrees=expected,targetDegrees=Degrees(physicalDirection)});
                    FreshRotation(renderer,0,velocities[i],names[i]+" must follow actual velocity independently of stick, shared target and saved heading");
                    Check(Mathf.Abs(Mathf.DeltaAngle(Degrees(velocities[i]),Degrees(physicalDirection)))>5,
                        names[i]+" fixture did not separate velocity from target");
                    if(i==0)AngleNear(actual,.558162f,"Fresh main native packet velocity golden angle");
                    Near(((V2)typeof(WorldRenderer).GetField("controlDirection",PrivateInstance).GetValue(renderer)-sticks[i]).Length,0,
                        "Arrow velocity must not mutate the shared control vector");
                }
                finally{renderer.Dispose();}
            }
        }

        private static void VerifyLowSpeedAndLives()
        {
            var world=World();world.Bodies[0]=Cell(0,11,115,125);world.Bodies[1]=Cell(0,12,135,125);
            world.Bodies[16]=Cell(1,21,140,125);var renderer=new WorldRenderer();
            try
            {
                renderer.Camera.aspect=16f/9f;CachedPercent.SetValue(null,-1f);
                V2 threshold=new V2(.0009f,.03160996735f);
                Check(threshold.LengthSquared==.001f,"Exact squared-speed threshold fixture changed");
                world.Bodies[0].Velocity=world.Bodies[1].Velocity=threshold;
                world.Bodies[1].LastVelocity=new V2(-10,0);
                float radius=world.Bodies[0].Radius;
                float reach=MovementTargetRules.FromBounds(115-radius,135+radius,125-radius,125+radius,new V2(1,0)).X-125;
                for(int i=0;i<8;i++)
                {
                    float magnitude=(10+(i%2==0?.02f:-.02f))/reach;
                    Draw(renderer,world,new V2(magnitude,0),1f/60);
                    Check(renderer.VisibleMovementIndicators==2,"A target crossover hid a fragment arrow");
                    AngleNear(Degrees(Axis(renderer,1,1)),0,"Speed at the strict source threshold must hold identity");
                    Near((float)CachedPercent.GetValue(null),-1,"Low-speed updates must not initialize the percent cache");
                    var control=(V2)typeof(WorldRenderer).GetField("controlDirection",PrivateInstance).GetValue(renderer);
                    Near(control.Length,magnitude,"Turning must preserve shared stick magnitude");
                }
                CachedPercent.SetValue(null,.34f);world.Bodies[0].Velocity=world.Bodies[1].Velocity=new V2(0,1);
                Draw(renderer,world,new V2(.1f,0),1f/60);
                FreshRotation(renderer,1,new V2(0,1),"Above-threshold velocity must turn even when the physical target is behind");
                Quaternion held=Rotation(renderer,1);
                foreach(V2 slow in new[]{new V2(),threshold,new V2(0,-.03f)})
                {
                    world.Bodies[1].Velocity=slow;Draw(renderer,world,new V2(.1f,0),1f/60);
                    Near(Quaternion.Angle(Rotation(renderer,1),held),0,"Low speed must hold the current rotation",.003f);
                }
                world.Bodies[1].Generation++;
                Draw(renderer,world,new V2(.1f,0),1f/60);
                FreshRotation(renderer,1,world.Bodies[1].Velocity,"A stationary reused life must restart at identity");
                world.Bodies[1].Velocity=new V2(0,-1);Draw(renderer,world,new V2(.1f,0),1f/60);
                FreshRotation(renderer,1,new V2(0,-1),"A new life's first moving update must interpolate from identity");
                world.SpawnVersions[0]++;
                world.Bodies[1].Velocity=new V2(0,1);
                Draw(renderer,world,new V2(0,1),1f/60);
                FreshRotation(renderer,1,new V2(0,1),
                    "A new spawn must restart at identity");
                world.Bodies[16].Velocity=new V2(0,-1);
                Draw(renderer,world,new V2(0,-1),1f/60,1);
                Check(renderer.VisibleMovementIndicators==1,"Owner change retained old arrows");
                FreshRotation(renderer,16,new V2(0,-1),"Owner change must start its own identity rotation");
                Draw(renderer,world,new V2(),1f/60,1);
                Check(renderer.VisibleMovementIndicators==0,"Centered input did not clear the arrow mesh");
                world.Bodies[16].Velocity=new V2(0,1);
                Draw(renderer,world,new V2(1,0),1f/60,1);
                FreshRotation(renderer,16,new V2(0,1),"Explicit clear did not reset orientation before the next source update");
                renderer.Render(world,1,1f/60,0);
                Check(renderer.VisibleMovementIndicators==0,"Controlled arrows leaked to another observed owner");
            }
            finally{renderer.Dispose();}
        }

        private static void VerifyLegacy3D()
        {
            AppearanceSettings.ThreeDimensional=true;var world=World();world.Bodies[0]=Cell(0,1,125,125);
            var renderer=new WorldRenderer();
            try
            {
                CachedPercent.SetValue(null,-1f);Draw(renderer,world,new V2(1,0),1f/60);
                Draw(renderer,world,new V2(0,1),1f/60);
                float dt=Mathf.Max(0,Time.unscaledDeltaTime),ratio=ControlSettings.ArrowRotateRatio;
                float expected=Mathf.Min(90*(1-Mathf.Exp(-dt*ratio)),540*ratio/10*dt);
                AngleNear(Degrees(Axis(renderer,0)),expected,"3D interpolation changed");
                Near((float)CachedPercent.GetValue(null),-1,"3D must not initialize the ordinary 2D coefficient");
                world.Bodies[0]=Cell(0,11,115,125);world.Bodies[1]=Cell(0,12,135,125);
                renderer.SetMovementIndicator(-1,new V2());
                float radius=world.Bodies[0].Radius;
                float reach=MovementTargetRules.FromBounds(115-radius,135+radius,125-radius,125+radius,new V2(1,0)).X-125;
                for(int i=0;i<8;i++)
                {
                    Draw(renderer,world,new V2((10+(i%2==0?.02f:-.02f))/reach,0),1f/60);
                    Check(renderer.VisibleMovementIndicators==2,"3D target crossover hid a fragment");
                    AngleNear(Degrees(Axis(renderer,1,1)),0,"3D near-target hysteresis changed");
                }
                Near((float)CachedPercent.GetValue(null),-1,"3D target hysteresis initialized the ordinary coefficient");
            }
            finally{renderer.Dispose();AppearanceSettings.ThreeDimensional=false;}
        }
        private static string Argument(string name)
        { string[] args=Environment.GetCommandLineArgs();for(int i=0;i+1<args.Length;i++)if(args[i]==name)return args[i+1];return null; }
    }
}
