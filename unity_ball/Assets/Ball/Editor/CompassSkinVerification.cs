using System;
using System.IO;
using Ball.Domain;
using Ball.Runtime;
using UnityEditor;
using UnityEngine;

namespace Ball.Editor
{
    public static class CompassSkinVerification
    {
        private const string TexturePath="Assets/Ball/Runtime/Resources/Art/official_compass_28.png";
        private static void Check(bool value,string message) { if(!value) throw new Exception(message); }

        public static void BuildAndroid()
        {
            Verify();
            ProjectTools.BuildAndroid();
        }

        public static void Verify()
        {
            foreach(string atlasPath in Directory.GetFiles("Assets/Ball/Runtime/Resources/Art/NameSkins","atlas_*.png"))
            {
                var atlasImporter=(TextureImporter)AssetImporter.GetAtPath(atlasPath);
                atlasImporter.textureType=TextureImporterType.Default;
                atlasImporter.filterMode=FilterMode.Bilinear; atlasImporter.wrapMode=TextureWrapMode.Clamp;
                atlasImporter.mipmapEnabled=false; atlasImporter.maxTextureSize=2048;
                atlasImporter.textureCompression=TextureImporterCompression.Uncompressed;
                var android=atlasImporter.GetPlatformTextureSettings("Android");
                android.overridden=true; android.maxTextureSize=2048;
                android.format=TextureImporterFormat.ASTC_4x4; android.compressionQuality=100;
                atlasImporter.SetPlatformTextureSettings(android);
                atlasImporter.SaveAndReimport();
            }
            var importer=(TextureImporter)AssetImporter.GetAtPath(TexturePath);
            Check(importer!=null,"Official compass texture was not imported");
            importer.textureType=TextureImporterType.Default;
            importer.filterMode=FilterMode.Bilinear;
            importer.wrapMode=TextureWrapMode.Clamp;
            importer.mipmapEnabled=false;
            importer.maxTextureSize=256;
            importer.textureCompression=TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();
            var texture=Resources.Load<Texture2D>("Art/official_compass_28");
            Check(texture!=null&&texture.width==256&&texture.height==256,"Official compass resolution changed");
            string oldName=PlayerIdentity.PlayerName;
            int oldSkin=PlayerIdentity.SelectedSkinId;
            bool old3D=AppearanceSettings.ThreeDimensional;
            var target=new RenderTexture(1280,720,24);
            target.Create();
            WorldRenderer renderer=null;
            try
            {
                PlayerIdentity.SelectSkin(-1);
                foreach(string name in new[]{"指南针","我的指南针","指南針","COMPASS","boussole","brújula"})
                {
                    PlayerIdentity.SetPlayerName(name);
                    Check(PlayerIdentity.SkinId(0)==28,"Official compass alias failed: "+name);
                }
                PlayerIdentity.SetPlayerName("普通名字");
                Check(PlayerIdentity.SkinId(0)==-1,"Unknown name selected compass");
                PlayerIdentity.SetPlayerName("指南针");
                var simulation=new MatchSimulation(new MatchConfig(GameMode.Practice,players:2,foodCount:0));
                Array.Clear(simulation.Bodies,0,simulation.Bodies.Length);
                Array.Clear(simulation.VirusActive,0,simulation.VirusActive.Length);
                simulation.Bodies[0]=Cell(0,1200,new V2(120,125));
                simulation.Bodies[1]=Cell(0,300,new V2(132,125));
                renderer=new WorldRenderer();
                renderer.Camera.targetTexture=target;
                foreach(bool mode in new[]{false,true})
                {
                    AppearanceSettings.ThreeDimensional=mode;
                    renderer.Render(simulation,1,0);
                    var skin=GameObject.Find("WorldPresentation/OfficialSkins");
                    OfficialSkinCatalog.Skin compass;
                    Check(OfficialSkinCatalog.TryGet(28,out compass),"Compass missing from catalog");
                    Check(skin!=null&&skin.GetComponent<MeshRenderer>().sharedMaterials[compass.page].mainTexture==OfficialSkinCatalog.Atlas(compass.page),"Compass material missing");
                    Check(skin.transform.localPosition.z==0,"Compass overlays body depth");
                    var mesh=skin.GetComponent<MeshFilter>().sharedMesh;
                    Check(mesh.vertexCount>0,"Split compass geometry missing");
                    // Compare an off-label point to the original pixels: catches tint,
                    // flipped UVs, accidental 3D lighting and square corner leakage.
                    var frame=Capture(renderer.Camera,target);
                    var source=new Texture2D(2,2,TextureFormat.RGBA32,false);
                    source.LoadImage(File.ReadAllBytes(TexturePath));
                    float radius=BodyVisualState.DisplayRadius(1200);
                    V2 sample=new V2(120-radius*.45f,125+radius*.45f);
                    Check(Distance(Pixel(frame,renderer.Camera,sample),source.GetPixelBilinear(.275f,.725f))<.10f,"Compass pixels differ from official texture");
                    Check(Distance(Pixel(frame,renderer.Camera,new V2(120+radius*.86f,125+radius*.86f)),renderer.Camera.backgroundColor)<.12f,"Opaque texture corners escaped circle");
                    Directory.CreateDirectory("Builds/Smoke");
                    File.WriteAllBytes("Builds/Smoke/compass_"+(mode?"3d":"2d")+".png",frame.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(source);
                    UnityEngine.Object.DestroyImmediate(frame);
                }
                // A nearly equal larger plain ball must cover the textured skin.
                // This specifically detects a constant skin-layer depth offset.
                simulation.Bodies[16]=Cell(1,1201,new V2(120,125));
                renderer.Render(simulation,1,0);
                var overlap=Capture(renderer.Camera,target);
                simulation.Bodies[0]=default(Body);
                renderer.Render(simulation,1,0);
                var plain=Capture(renderer.Camera,target);
                for(int y=-4;y<=4;y++) for(int x=-4;x<=4;x++)
                {
                    V2 point=new V2(120+x,125+y);
                    Check(Distance(Pixel(overlap,renderer.Camera,point),Pixel(plain,renderer.Camera,point))<.03f,"Small compass or name leaks through larger ball");
                }
                // Reverse the overlap to exercise procedural skin and name
                // hiding beneath the slightly larger textured body as well.
                simulation.Bodies[0]=Cell(0,1202,new V2(120,125));
                renderer.Render(simulation,1,0);
                UnityEngine.Object.DestroyImmediate(overlap);
                overlap=Capture(renderer.Camera,target);
                simulation.Bodies[16]=default(Body);
                renderer.Render(simulation,1,0);
                UnityEngine.Object.DestroyImmediate(plain);
                plain=Capture(renderer.Camera,target);
                for(int y=-4;y<=4;y++) for(int x=-4;x<=4;x++)
                {
                    V2 point=new V2(120+x,125+y);
                    Check(Distance(Pixel(overlap,renderer.Camera,point),Pixel(plain,renderer.Camera,point))<.03f,"Small procedural skin or name leaks through larger compass");
                }
                UnityEngine.Object.DestroyImmediate(overlap);
                UnityEngine.Object.DestroyImmediate(plain);
                Debug.Log("BALL_COMPASS_VERIFY PASSED aliases, shared texture, split, UV, 2D/3D, circle clipping, occlusion");
                VerifyAllSkins(renderer,simulation,target);
            }
            finally
            {
                if(renderer!=null) renderer.Dispose();
                target.Release(); UnityEngine.Object.DestroyImmediate(target);
                PlayerIdentity.SetPlayerName(oldName);
                PlayerIdentity.SelectSkin(oldSkin);
                AppearanceSettings.ThreeDimensional=old3D;
            }
        }
        private static void VerifyAllSkins(WorldRenderer renderer,MatchSimulation simulation,RenderTexture target)
        {
            Check(OfficialSkinCatalog.Skins.Length==316,"Official registry texture coverage changed");
            Check(OfficialSkinCatalog.Rules.Length==227,"IconConfig coverage changed");
            foreach(var rule in OfficialSkinCatalog.Rules)
                foreach(string key in rule.keys)
                    if(!string.IsNullOrEmpty(key))
                    {
                        int match=OfficialSkinCatalog.MatchName(key,rule.type);
                        if(rule.type==3) Check(match==-1,"Type 3 metadata became name skin");
                        // Official code lowercases the input only. Preserve
                        // uppercase config anomalies instead of normalizing keys.
                        else Check(match>=0||key!=key.ToLower(),"Configured lowercase keyword missing: "+key);
                    }
            Check(OfficialSkinCatalog.MatchName("万圣塔坦")==188,"Keyword precedence ignored config order");
            Check(OfficialSkinCatalog.MatchName("番茄")==83,"Ordinary tomato matched special-mode skin");
            Check(OfficialSkinCatalog.MatchName("番茄",1)==221,"Special-mode tomato rules lost");
            Check(OfficialSkinCatalog.MatchName("黑洞军团")!=999999,"Excluded metadata became skin");
            Array.Clear(simulation.Bodies,0,simulation.Bodies.Length);
            simulation.Bodies[0]=Cell(0,1200,new V2(120,125));
            var names=GameObject.Find("WorldPresentation/NameBatch"); names.SetActive(false);
            float radius=BodyVisualState.DisplayRadius(1200);
            int checkedPixels=0;
            Debug.Log("BALL_SKIN_SAMPLING target="+EditorUserBuildSettings.activeBuildTarget+" atlas_format="+OfficialSkinCatalog.Atlas(0).format);
            var original=new GameObject("OriginalSkinReference",typeof(MeshFilter),typeof(MeshRenderer));
            var referenceMaterial=new Material(Shader.Find("Ball/Textured"));
            original.GetComponent<MeshRenderer>().sharedMaterial=referenceMaterial;
            var batched=GameObject.Find("WorldPresentation/OfficialSkins");
            foreach(var skin in OfficialSkinCatalog.Skins)
            {
                original.SetActive(false); batched.SetActive(true);
                PlayerIdentity.SelectSkin(skin.id);
                renderer.Render(simulation,1,0);
                var source=new Texture2D(2,2,TextureFormat.RGBA32,false);
                source.LoadImage(File.ReadAllBytes("../official_assets_20261011/name_skins/textures/"+skin.id+".png"));
                var frame=Capture(renderer.Camera,target);
                // The direct reference uses the official unit-circle UV formula.
                // GPU-to-GPU comparison handles subpixel coverage at fine lines.
                var referenceMesh=UnityEngine.Object.Instantiate(batched.GetComponent<MeshFilter>().sharedMesh);
                Vector3[] positions=referenceMesh.vertices;
                var referenceUvs=new Vector2[positions.Length];
                for(int i=0;i<positions.Length;i++) referenceUvs[i]=new Vector2((positions[i].x-120)/(2*radius)+.5f,(positions[i].y-125)/(2*radius)+.5f);
                referenceMesh.uv=referenceUvs;
                int[] indices=referenceMesh.triangles;
                referenceMesh.subMeshCount=1; referenceMesh.SetTriangles(indices,0);
                original.GetComponent<MeshFilter>().sharedMesh=referenceMesh;
                source.filterMode=FilterMode.Bilinear; source.wrapMode=TextureWrapMode.Clamp;
                referenceMaterial.mainTexture=source;
                original.SetActive(true); batched.SetActive(false);
                var direct=Capture(renderer.Camera,target);
                foreach(Vector2 unit in new[]{new Vector2(-.45f,.45f),new Vector2(.45f,.45f),new Vector2(-.45f,-.45f),new Vector2(.45f,-.45f),Vector2.zero})
                {
                    var point=new V2(120+unit.x*radius,125+unit.y*radius);
                    Color actual=Pixel(frame,renderer.Camera,point),expected=Pixel(direct,renderer.Camera,point);
                    float difference=Distance(actual,expected);
                    float averageDifference=Distance(PixelArea(frame,renderer.Camera,point),PixelArea(direct,renderer.Camera,point));
                    if(difference>=.15f||averageDifference>=.05f)
                    {
                        File.WriteAllBytes("Builds/Smoke/skin_failed_atlas.png",frame.EncodeToPNG());
                        File.WriteAllBytes("Builds/Smoke/skin_failed_direct.png",direct.EncodeToPNG());
                    }
                    // Android atlases use ASTC; allow local compression error
                    // against the original while also checking a small footprint.
                    Check(difference<.15f&&averageDifference<.05f,"Official skin pixel/UV mismatch: "+skin.id+" unit="+unit+" expected="+expected+" actual="+actual+" delta="+difference+" average_delta="+averageDifference);
                    checkedPixels++;
                }
                UnityEngine.Object.DestroyImmediate(referenceMesh); UnityEngine.Object.DestroyImmediate(direct);
                UnityEngine.Object.DestroyImmediate(source); UnityEngine.Object.DestroyImmediate(frame);
            }
            batched.SetActive(true);
            UnityEngine.Object.DestroyImmediate(original); UnityEngine.Object.DestroyImmediate(referenceMaterial);
            names.SetActive(true);
            // Exercise the full fragment capacity with real mixed atlas pages.
            var stress=new MatchSimulation(new MatchConfig(GameMode.Free,players:40,foodCount:0));
            Array.Clear(stress.VirusActive,0,stress.VirusActive.Length);
            for(int owner=0;owner<40;owner++) for(int fragment=0;fragment<16;fragment++)
            {
                int id=owner*16+fragment;
                stress.Bodies[id]=Cell(owner,64,new V2(121+(id%25)*.32f,121+(id/25)*.32f));
            }
            PlayerIdentity.SelectSkin(28);
            renderer.Render(stress,1,0);
            var mesh=GameObject.Find("WorldPresentation/OfficialSkins").GetComponent<MeshFilter>().sharedMesh;
            Check(renderer.ActiveBodies==640&&mesh.vertexCount>640,"Mixed skin stress did not render fragments");
            double[] times=new double[180]; var watch=new System.Diagnostics.Stopwatch();
            for(int tick=0;tick<times.Length;tick++) { watch.Restart(); renderer.Render(stress,1,0); watch.Stop(); times[tick]=watch.Elapsed.TotalMilliseconds; }
            Array.Sort(times);
            var gallery=new MatchSimulation(new MatchConfig(GameMode.Free,players:12,foodCount:0));
            Array.Clear(gallery.Bodies,0,gallery.Bodies.Length); Array.Clear(gallery.VirusActive,0,gallery.VirusActive.Length);
            for(int owner=0;owner<12;owner++) gallery.Bodies[owner*16]=Cell(owner,300,new V2(110+(owner%4)*9,116+(owner/4)*9));
            renderer.Render(gallery,1,0);
            renderer.Camera.transform.position=new Vector3(123.5f,125,-10); renderer.Camera.orthographicSize=18;
            var picture=Capture(renderer.Camera,target); File.WriteAllBytes("Builds/Smoke/official_skin_gallery.png",picture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(picture);
            Debug.Log("BALL_ALL_SKINS_VERIFY PASSED textures="+OfficialSkinCatalog.Skins.Length+" rules="+OfficialSkinCatalog.Rules.Length+" pixels="+checkedPixels+" stress_bodies=640 render_p95_ms="+times[171].ToString("F3"));
        }
        private static Body Cell(int owner,float mass,V2 position)
        { return new Body { Active=true,Owner=owner,Mass=mass,Position=position,Previous=position,Generation=1 }; }
        private static Texture2D Capture(Camera camera,RenderTexture target)
        {
            camera.Render();
            var previous=RenderTexture.active;
            RenderTexture.active=target;
            var frame=new Texture2D(target.width,target.height,TextureFormat.RGB24,false);
            frame.ReadPixels(new Rect(0,0,target.width,target.height),0,0); frame.Apply();
            RenderTexture.active=previous;
            return frame;
        }
        private static Color Pixel(Texture2D frame,Camera camera,V2 position)
        {
            Vector3 screen=camera.WorldToScreenPoint(new Vector3(position.X,position.Y,0));
            return frame.GetPixel(Mathf.RoundToInt(screen.x),Mathf.RoundToInt(screen.y));
        }
        private static Color PixelArea(Texture2D frame,Camera camera,V2 position)
        {
            Vector3 screen=camera.WorldToScreenPoint(new Vector3(position.X,position.Y,0));
            int px=Mathf.RoundToInt(screen.x),py=Mathf.RoundToInt(screen.y);
            Color total=Color.clear;
            for(int y=-2;y<=2;y++) for(int x=-2;x<=2;x++) total+=frame.GetPixel(px+x,py+y);
            return total/25;
        }
        private static float Distance(Color a,Color b)
        { return Mathf.Max(Mathf.Abs(a.r-b.r),Mathf.Abs(a.g-b.g),Mathf.Abs(a.b-b.b)); }
    }
}
