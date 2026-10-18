using System;
using System.IO;
using Ball.Domain;
using Ball.Runtime;
using UnityEditor;
using UnityEngine;

namespace Ball.Editor
{
    // Explicit mesh/camera regression. No startup hook or device operation.
    public static class ArenaGridVerification
    {
        [Serializable] private sealed class Report
        {
            public bool passed,physicsUnchanged;
            public string error="",unityVersion="",scope="Real WorldRenderer arena cache/mesh coverage; no camera or physics rule changes.";
            public int checks,steadyFrames,initialRebuilds,afterWideRebuilds,afterCachedMoveRebuilds,afterOutsideMoveRebuilds,fragmentRebuilds;
            public Rect wideView,wideGrid,fragmentView,fragmentGrid;
            public float fragmentHalfHeight;
        }
        private static Report current;

        [MenuItem("Ball/Verify Arena Grid Coverage")]
        public static void Run()
        {
            string path=Argument("-arenaGridReport");
            if(string.IsNullOrEmpty(path)) path=Path.Combine(Application.persistentDataPath,"ArenaGridVerification/report.json");
            current=new Report {unityVersion=Application.unityVersion};
            bool original3D=AppearanceSettings.ThreeDimensional;
            try
            {
                AppearanceSettings.ThreeDimensional=false;
                VerifyWideCamera();
                VerifyOwnedContainment();
                current.passed=true;
                Write(path);
                Debug.Log("UNITY_ARENA_GRID PASS checks="+current.checks+" steady_frames="+current.steadyFrames+" report="+Path.GetFullPath(path));
            }
            catch(Exception error)
            {
                current.error=error.ToString();Write(path);Debug.LogError("UNITY_ARENA_GRID FAIL "+error);
                if(Application.isBatchMode) EditorApplication.Exit(1);
                throw;
            }
            finally {AppearanceSettings.ThreeDimensional=original3D;}
        }

        private static MatchSimulation EmptySimulation()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:1000));
            Array.Clear(sim.Bodies,0,sim.Bodies.Length);Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
            return sim;
        }
        private static void VerifyWideCamera()
        {
            var sim=EmptySimulation();var renderer=new WorldRenderer();
            using(var hasher=new ReplayStateHasher())
            try
            {
                string before=Convert.ToBase64String(hasher.Hash(sim));
                renderer.Camera.aspect=2712f/1220f;
                renderer.Camera.orthographicSize=73.27f;
                renderer.Camera.transform.position=new Vector3(75.4f,125,-10);
                var cameraBefore=renderer.Camera.transform.position;
                current.initialRebuilds=renderer.ArenaRebuilds;
                renderer.Render(sim,1,1f/60f,0);
                current.wideView=View(renderer.Camera);current.wideGrid=renderer.ArenaGridBounds;
                current.afterWideRebuilds=renderer.ArenaRebuilds;
                Check(current.wideView.xMin<-87,"Wide fixture failed to expose the reported left exterior");
                Check(renderer.Camera.orthographicSize==73.27f&&renderer.Camera.transform.position==cameraBefore,"Grid changed camera framing");
                Check(current.afterWideRebuilds==current.initialRebuilds+1,"Wide exterior did not rebuild exactly once");
                Check(Covers(current.wideGrid,current.wideView),"Decorative grid does not cover actual wide camera view");
                Check(current.wideView.xMin-current.wideGrid.xMin>=64&&current.wideGrid.xMax-current.wideView.xMax>=64&&
                    current.wideView.yMin-current.wideGrid.yMin>=64&&current.wideGrid.yMax-current.wideView.yMax>=64,"Grid cache lost its 64-unit padding");
                Check(Aligned(current.wideGrid.xMin)&&Aligned(current.wideGrid.yMin)&&Aligned(current.wideGrid.xMax)&&Aligned(current.wideGrid.yMax),"Grid cache is not aligned to 2-unit cells");
                VerifyBorders();
                for(int i=0;i<240;i++) renderer.Render(sim,1,1f/60f,0);
                current.steadyFrames+=240;
                Check(renderer.ArenaRebuilds==current.afterWideRebuilds,"Stationary view rebuilt arena geometry");
                renderer.Camera.transform.position=cameraBefore+new Vector3(30,0,0);
                renderer.Render(sim,1,1f/60f,0);
                current.afterCachedMoveRebuilds=renderer.ArenaRebuilds;
                Check(renderer.ArenaRebuilds==current.afterWideRebuilds,"Movement inside cache rebuilt arena geometry");
                renderer.Camera.transform.position=cameraBefore+new Vector3(200,0,0);
                renderer.Render(sim,1,1f/60f,0);
                current.afterOutsideMoveRebuilds=renderer.ArenaRebuilds;
                Check(renderer.ArenaRebuilds==current.afterWideRebuilds+1&&Covers(renderer.ArenaGridBounds,View(renderer.Camera)),"Leaving cache did not rebuild and cover the new view");
                VerifyBorders();
                Check(Convert.ToBase64String(hasher.Hash(sim))==before,"Arena rendering changed physics state");
                current.physicsUnchanged=true;
            }
            finally {renderer.Dispose();}
        }
        private static void VerifyOwnedContainment()
        {
            var sim=new MatchSimulation(new MatchConfig(GameMode.Practice,players:1,foodCount:0,playerStartMass:2000));
            Array.Clear(sim.VirusActive,0,sim.VirusActive.Length);
            // Native split eligibility uses current/saved motion. A fresh
            // spawn must actually move before this fixture requests a split.
            sim.Step(new PlayerCommand {Direction=new V2(1,0)});
            sim.Step(new PlayerCommand {Direction=new V2(1,0),Split=true});
            Check(sim.Bodies[0].Active&&sim.Bodies[1].Active,"Containment fixture did not produce a real split");
            sim.Bodies[0].Position=sim.Bodies[0].Previous=new V2(5,5);
            sim.Bodies[1].Position=sim.Bodies[1].Previous=new V2(245,245);
            var renderer=new WorldRenderer();
            using(var hasher=new ReplayStateHasher())
            try
            {
                string before=Convert.ToBase64String(hasher.Hash(sim));
                renderer.Camera.aspect=2712f/1220f;renderer.Render(sim,1,1f/60f,0);
                current.fragmentView=View(renderer.Camera);current.fragmentGrid=renderer.ArenaGridBounds;
                current.fragmentHalfHeight=renderer.Camera.orthographicSize;current.fragmentRebuilds=renderer.ArenaRebuilds;
                Check(current.fragmentHalfHeight>125,"Fixture did not exercise the owned containment safety beyond normal zoom");
                Check(current.fragmentView.xMin<0&&current.fragmentView.xMax>250&&Covers(current.fragmentGrid,current.fragmentView),"Extreme fragment view is outside decorative grid");
                for(int i=0;i<2;i++)
                {
                    V2 point;Check(renderer.TryGetBodyPosition(i,out point),"Grid rebuild corrupted the later body geometry batch");
                    float r=BodyVisualState.DisplayRadius(sim.Bodies[i].Mass);
                    Check(point.X-r>=current.fragmentView.xMin-.001f&&point.X+r<=current.fragmentView.xMax+.001f&&
                        point.Y-r>=current.fragmentView.yMin-.001f&&point.Y+r<=current.fragmentView.yMax+.001f,"Arena change clipped an owned fragment");
                }
                VerifyBorders();
                for(int i=0;i<240;i++) renderer.Render(sim,1,1f/60f,0);
                current.steadyFrames+=240;
                Check(renderer.ArenaRebuilds==current.fragmentRebuilds,"Steady extreme-fragment view rebuilt arena geometry");
                Check(Convert.ToBase64String(hasher.Hash(sim))==before,"Fragment arena rendering changed physics state");
            }
            finally {renderer.Dispose();}
        }
        private static void VerifyBorders()
        {
            var mesh=GameObject.Find("WorldPresentation/Arena").GetComponent<MeshFilter>().sharedMesh;
            var vertices=mesh.vertices;var colors=mesh.colors;int offset=vertices.Length-16;
            var expected=new[]{new Rect(0,0,250,.2f),new Rect(0,250,250,.2f),new Rect(0,0,.2f,250),new Rect(250,0,.2f,250)};
            Check(offset>=0&&mesh.triangles.Length>0,"Arena mesh has no committed geometry");
            for(int i=0;i<4;i++)
            {
                Rect r=expected[i];int j=offset+i*4;
                Check(vertices[j]==new Vector3(r.xMin,r.yMin,0)&&vertices[j+1]==new Vector3(r.xMax,r.yMin,0)&&
                    vertices[j+2]==new Vector3(r.xMax,r.yMax,0)&&vertices[j+3]==new Vector3(r.xMin,r.yMax,0),"True map border moved away from 0/250");
                Check(colors[j]==new Color(.24f,.40f,.44f),"Map border lost its distinct color");
            }
        }
        private static Rect View(Camera camera)
        {var p=camera.transform.position;float y=camera.orthographicSize,x=y*camera.aspect;return Rect.MinMaxRect(p.x-x,p.y-y,p.x+x,p.y+y);}
        private static bool Covers(Rect a,Rect b)
        {return a.xMin<=b.xMin&&a.yMin<=b.yMin&&a.xMax>=b.xMax&&a.yMax>=b.yMax;}
        private static bool Aligned(float value){return Mathf.Abs(value*.5f-Mathf.Round(value*.5f))<.00001f;}
        private static void Check(bool condition,string reason){current.checks++;if(!condition)throw new InvalidDataException(reason);}
        private static string Argument(string name){string[] args=Environment.GetCommandLineArgs();for(int i=0;i+1<args.Length;i++)if(args[i]==name)return args[i+1];return null;}
        private static void Write(string path){path=Path.GetFullPath(path);Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllText(path,JsonUtility.ToJson(current,true));}
    }
}
