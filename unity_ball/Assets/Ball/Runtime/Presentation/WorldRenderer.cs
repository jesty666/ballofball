using System.Collections.Generic;
using Ball.Domain;
using Ball.Network;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ball.Runtime
{
    public sealed class WorldRenderer : System.IDisposable
    {
        public readonly Camera Camera;
        private readonly GameObject root;
        private readonly Mesh foodMesh, bodyMesh, groundMesh, virusMesh,sporeMesh,officialSkinMesh,nameMesh;
        private readonly List<int>[] skinTriangles;
        private readonly Material[] skinMaterials;
        private bool skinsHaveGeometry;
        private int[] nameOwner;
        private string[] nameText;
        // The native scene uses one NGUI UILabel/UIFont draw path. Keep one
        // bounded shared mesh here as the equivalent UIDrawCall batch.
        private const int MaxVisibleNames = 16;
        // The supplied official yuehei asset records m_FontSize=16 and
        // line spacing 18.4375. Requesting a larger atlas raster keeps the
        // same metrics while avoiding blurry glyphs on high-density phones.
        private const int NameFontSize = 64;
        // NGUI UILabel uses ResizeFreely with no max line width. Let the
        // label scale with the ball and extend beyond it for long names,
        // instead of shrinking the text to an invented per-ball box.
        private const float NameMinDiameterPixels = 8f;
        private const float NameScreenRatio = .30f;
        private readonly Font nameFont;
        // The gameplay name label uses the neutral white variant for every
        // owner; team/player color is already communicated by the ball.
        private static readonly Color NameColor = Color.white;
        private readonly Material material;
        private readonly Material ballMaterial,virusMaterial,foodMaterial;
        private readonly Material food3DMaterial;
        private readonly Material nameMaterial;
        private readonly List<Vector2> uvs=new List<Vector2>(50000);
        private readonly List<Vector3> vertices = new List<Vector3>(50000);
        private readonly List<Color> colors = new List<Color>(50000);
        private readonly List<int> triangles = new List<int>(100000);
        private readonly List<Vector3> nameVertices = new List<Vector3>(1024);
        private readonly List<Color> nameColors = new List<Color>(1024);
        private readonly List<Vector2> nameUvs = new List<Vector2>(1024);
        private readonly List<int> nameTriangles = new List<int>(1536);
        private readonly Vector2[] circle = new Vector2[129];
        private readonly Vector2[][] foodPolygons=new Vector2[4][];
        private static readonly Color[] Palette = { new Color(.25f,.87f,.65f), new Color(1,.56f,.32f), new Color(.63f,.51f,.98f), new Color(1,.38f,.55f), new Color(.27f,.7f,1), new Color(.97f,.85f,.34f) };
        private int foodVersion = -1;
        private readonly List<int> cachedFoodIds=new List<int>(10000);
        private readonly List<V2> cachedFoodPositions=new List<V2>(10000);
        private V2[] positions;
        private float[] radii,bodyDepths;
        private BodyVisualState[] visualStates;
        private int[] order;
        private bool cameraInitialized;
        private bool playerWasAlive;
        private int spawnVersion;
        private float respawnTransition;
        private float respawnDuration;
        private float respawnSize;
        private float respawnTargetSize;
        private Rect respawnFoodBounds;
        private readonly BodyOrder bodyOrder;
        private Rect foodBounds;
        private bool threeDimensional;
        // Geometry is depth-tested by mass so every body's base, skin and
        // label occlude consistently when circles overlap.
        private float drawZ;
        private sealed class BodyOrder : IComparer<int>
        {
            public Body[] Bodies;
            // Keep a stable small-to-large order for equal-depth ties. The
            // actual overlap is resolved by the per-body depth values.
            public int Compare(int a,int b) { int result=Bodies[a].Mass.CompareTo(Bodies[b].Mass); return result==0?a.CompareTo(b):result; }
        }
        public V2 PlayerCenter { get; private set; }
        public bool CullFood=true;
        public int ActiveBodies { get; private set; }
        public int VisibleSkinBodies { get; private set; }
        public int FoodMeshRebuilds { get; private set; }
        public WorldRenderer()
        {
            bodyOrder=new BodyOrder();
            root = new GameObject("WorldPresentation");
            GameObject cameraObject = new GameObject("MatchCamera"); cameraObject.transform.SetParent(root.transform);
            Camera = cameraObject.AddComponent<Camera>(); Camera.orthographic = true; Camera.orthographicSize = 20;
            Camera.transform.position = new Vector3(125,125,-10); Camera.clearFlags = CameraClearFlags.SolidColor;
            Camera.backgroundColor = new Color(41/255f,41/255f,45/255f); Camera.nearClipPlane = .1f; Camera.farClipPlane = 100;
            Camera.transparencySortMode=TransparencySortMode.Orthographic;
            Camera.allowMSAA=true;
            material = new Material(Shader.Find("Ball/VertexColor"));
            foodMesh = CreateLayer("FoodBatch", 1); bodyMesh = CreateLayer("BodyBatch", 0); groundMesh = CreateLayer("Arena", 2);
            virusMesh=CreateLayer("VirusBatch",.5f);
            sporeMesh=CreateLayer("SporeBatch",.75f);
            officialSkinMesh=CreateLayer("OfficialSkins",0);
            var skinRenderer=root.transform.Find("OfficialSkins").GetComponent<MeshRenderer>();
            skinRenderer.sortingOrder=3;
            skinTriangles=new List<int>[OfficialSkinCatalog.PageCount];
            skinMaterials=new Material[skinTriangles.Length];
            // Empty atlas submeshes use the shared fallback until first visible use.
            for(int i=0;i<skinTriangles.Length;i++) skinTriangles[i]=new List<int>(2048);
            nameFont=Resources.Load<Font>("Fonts/yuehei");
            if (nameFont == null) nameFont=Resources.Load<Font>("Fonts/NotoSansSC-Regular");
            if (nameFont == null) nameFont=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (nameFont != null)
            {
                for (int owner = 0; owner < 64; owner++)
                    nameFont.RequestCharactersInTexture(PlayerIdentity.Name(owner), NameFontSize, FontStyle.Normal);
            }
            ballMaterial=new Material(Shader.Find("Ball/Textured")); ballMaterial.mainTexture=Resources.Load<Texture2D>("Art/ball_huihui_1");
            virusMaterial=new Material(Shader.Find("Ball/Textured")); virusMaterial.mainTexture=Resources.Load<Texture2D>("Art/virus");
            foodMaterial=new Material(Shader.Find("Ball/Textured")); foodMaterial.mainTexture=Resources.Load<Texture2D>("Art/food_gradient");
            food3DMaterial=new Material(Shader.Find("Ball/Textured")); food3DMaterial.mainTexture=Resources.Load<Texture2D>("Art/food_star_atlas");
            root.transform.Find("FoodBatch").GetComponent<MeshRenderer>().sharedMaterial=foodMaterial;
            root.transform.Find("SporeBatch").GetComponent<MeshRenderer>().sharedMaterial=ballMaterial;
            root.transform.Find("BodyBatch").GetComponent<MeshRenderer>().sharedMaterial=ballMaterial;
            root.transform.Find("VirusBatch").GetComponent<MeshRenderer>().sharedMaterial=virusMaterial;
            root.transform.Find("FoodBatch").GetComponent<MeshRenderer>().sortingOrder=0;
            root.transform.Find("SporeBatch").GetComponent<MeshRenderer>().sortingOrder=1;
            root.transform.Find("VirusBatch").GetComponent<MeshRenderer>().sortingOrder=2;
            root.transform.Find("BodyBatch").GetComponent<MeshRenderer>().sortingOrder=3;
            nameMesh=CreateLayer("NameBatch",-.0002f);
            MeshRenderer nameRenderer=root.transform.Find("NameBatch").GetComponent<MeshRenderer>();
            nameMaterial=new Material(Shader.Find("Ball/NameDepth"));
            if(nameFont!=null&&nameFont.material!=null) nameMaterial.mainTexture=nameFont.material.mainTexture;
            nameRenderer.sharedMaterial=nameFont!=null?nameMaterial:material;
            nameRenderer.sortingOrder=5;
            for (int i = 0; i <= 128; i++) { float a = i * Mathf.PI * 2 / 128; circle[i] = new Vector2(Mathf.Cos(a),Mathf.Sin(a)); }
            for(int shape=0;shape<4;shape++)
            {
                int sides=shape+3; foodPolygons[shape]=new Vector2[sides];
                for(int i=0;i<sides;i++)
                {
                    float angle=-Mathf.PI*.5f+i*Mathf.PI*2/sides;
                    foodPolygons[shape][i]=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                }
            }
            ApplyAppearance();
            Clear(); Color line = new Color(.12f,.12f,.14f,.42f);
            // A tighter static grid matches the reference while remaining a
            // one-time mesh build, so it does not add per-frame allocations.
            for (float i = 0; i <= 250; i += 2.0f) { Rect(i-.012f,0,.024f,250,line); Rect(0,i-.012f,250,.024f,line); }
            Color border = new Color(.24f,.40f,.44f); Rect(0,0,250,.2f,border); Rect(0,250,250,.2f,border); Rect(0,0,.2f,250,border); Rect(250,0,.2f,250,border);
            Commit(groundMesh);
        }
        private Mesh CreateLayer(string name, float z)
        {
            GameObject layer = new GameObject(name); layer.transform.SetParent(root.transform); layer.transform.localPosition = new Vector3(0,0,z);
            Mesh mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 }; mesh.MarkDynamic();
            layer.AddComponent<MeshFilter>().sharedMesh = mesh; layer.AddComponent<MeshRenderer>().sharedMaterial = material; return mesh;
        }
        private void Clear() { vertices.Clear(); colors.Clear(); triangles.Clear(); uvs.Clear(); drawZ=0; }
        private void ClearNameMesh() { nameVertices.Clear(); nameColors.Clear(); nameTriangles.Clear(); nameUvs.Clear(); }
        private void ApplyAppearance()
        {
            threeDimensional=AppearanceSettings.ThreeDimensional;
            root.transform.Find("BodyBatch").GetComponent<MeshRenderer>().sharedMaterial=threeDimensional?ballMaterial:material;
            root.transform.Find("SporeBatch").GetComponent<MeshRenderer>().sharedMaterial=threeDimensional?ballMaterial:material;
            root.transform.Find("FoodBatch").GetComponent<MeshRenderer>().sharedMaterial=threeDimensional?food3DMaterial:foodMaterial;
            foodVersion=-1; cachedFoodIds.Clear(); cachedFoodPositions.Clear();
        }
        private void FoodPolygon(V2 p,int variant)
        {
            int sides=3+variant/22, start=vertices.Count;
            for(int i=0;i<sides;i++)
            {
                Vector2 unit=foodPolygons[variant/22][i];
                vertices.Add(new Vector3(p.X+unit.x*.32f,p.Y+unit.y*.32f)); colors.Add(Color.white);
                uvs.Add(new Vector2(unit.y*.3333f+.4f,(variant%22)*12/255f));
            }
            for(int i=1;i<sides-1;i++) { triangles.Add(start); triangles.Add(start+i); triangles.Add(start+i+1); }
        }
        private void SpriteQuad(V2 p,float radius,Color color)
        {
            Rect(p.X-radius,p.Y-radius,radius*2,radius*2,color);
        }
        private void Food3D(V2 p,int variant)
        {
            int start=uvs.Count; SpriteQuad(p,.7f,Color.white);
            Vector2 origin=new Vector2(variant/4,variant%4)*.25f;
            for(int i=start;i<uvs.Count;i++) uvs[i]=origin+uvs[i]*.25f;
        }
        private void Rect(float x,float y,float width,float height,Color color)
        {
            int n = vertices.Count; vertices.Add(new Vector3(x,y,drawZ)); vertices.Add(new Vector3(x+width,y,drawZ)); vertices.Add(new Vector3(x+width,y+height,drawZ)); vertices.Add(new Vector3(x,y+height,drawZ));
            for (int i=0;i<4;i++) colors.Add(color);
            uvs.Add(new Vector2(0,0)); uvs.Add(new Vector2(1,0)); uvs.Add(new Vector2(1,1)); uvs.Add(new Vector2(0,1));
            triangles.Add(n); triangles.Add(n+1); triangles.Add(n+2); triangles.Add(n); triangles.Add(n+2); triangles.Add(n+3);
        }
        private void Disc(V2 p,float radius,Color color,int sides = 128,bool spiked = false)
        {
            int start = vertices.Count; vertices.Add(new Vector3(p.X,p.Y,drawZ)); colors.Add(color);
            uvs.Add(new Vector2(.5f,.5f));
            int stride = 128 / sides;
            for (int i=0;i<=sides;i++)
            {
                float r = spiked && i % 2 == 1 ? radius * .78f : radius;
                Vector2 v = circle[i * stride] * r;
                vertices.Add(new Vector3(p.X+v.x,p.Y+v.y,drawZ)); colors.Add(color);
                uvs.Add(v/(radius*2)+new Vector2(.5f,.5f));
                if (i < sides) { triangles.Add(start); triangles.Add(start+i+1); triangles.Add(start+i+2); }
            }
        }
        private void DrawSkin(V2 p,float r,OfficialSkinCatalog.Skin skin)
        {
            int start=uvs.Count,triangleStart=triangles.Count;
            Disc(p,r,Color.white,CircleSides(r));
            Vector2 origin=new Vector2(skin.u,skin.v),size=new Vector2(skin.width,skin.height);
            for(int i=start;i<uvs.Count;i++) uvs[i]=origin+Vector2.Scale(uvs[i],size);
            List<int> indices=skinTriangles[skin.page];
            for(int i=triangleStart;i<triangles.Count;i++) indices.Add(triangles[i]);
            triangles.RemoveRange(triangleStart,triangles.Count-triangleStart);
        }
        private void CommitSkins()
        {
            if(vertices.Count==0&&!skinsHaveGeometry) return;
            officialSkinMesh.Clear();
            officialSkinMesh.SetVertices(vertices); officialSkinMesh.SetColors(colors); officialSkinMesh.SetUVs(0,uvs);
            officialSkinMesh.subMeshCount=skinTriangles.Length;
            bool materialChanged=false;
            for(int i=0;i<skinTriangles.Length;i++)
            {
                officialSkinMesh.SetTriangles(skinTriangles[i],i,false);
                if(skinTriangles[i].Count>0&&skinMaterials[i]==null)
                {
                    skinMaterials[i]=new Material(Shader.Find("Ball/Textured"));
                    skinMaterials[i].mainTexture=OfficialSkinCatalog.Atlas(i);
                    materialChanged=true;
                }
            }
            if(materialChanged)
            {
                var assigned=new Material[skinMaterials.Length];
                for(int i=0;i<assigned.Length;i++) assigned[i]=skinMaterials[i]!=null?skinMaterials[i]:material;
                root.transform.Find("OfficialSkins").GetComponent<MeshRenderer>().sharedMaterials=assigned;
            }
            officialSkinMesh.RecalculateBounds();
            skinsHaveGeometry=vertices.Count>0;
        }
        private int CircleSides(float radius)
        {
            float pixels=radius*Camera.pixelHeight/(2*Camera.orthographicSize);
            if(pixels<=12) return 16;
            if(pixels<=48) return 32;
            if(pixels<=160) return 64;
            return 128;
        }
        private void Commit(Mesh mesh)
        { mesh.Clear(); mesh.SetVertices(vertices); mesh.SetColors(colors); mesh.SetUVs(0,uvs); mesh.SetTriangles(triangles,0,false); mesh.RecalculateBounds(); }
        private void CommitNames()
        { nameMesh.Clear(); nameMesh.SetVertices(nameVertices); nameMesh.SetColors(nameColors); nameMesh.SetUVs(0,nameUvs); nameMesh.SetTriangles(nameTriangles,0,false); nameMesh.RecalculateBounds(); }
        private void AddName(string text, V2 center, float worldFontSize, Color tint, float z)
        {
            if (nameFont == null || string.IsNullOrEmpty(text)) return;
            float scale = worldFontSize / NameFontSize;
            float width = 0, minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < text.Length; i++)
            {
                CharacterInfo glyph;
                if (!nameFont.GetCharacterInfo(text[i], out glyph, NameFontSize, FontStyle.Normal)) continue;
                width += glyph.advance * scale;
                minY = Mathf.Min(minY, glyph.minY); maxY = Mathf.Max(maxY, glyph.maxY);
            }
            if (width <= 0 || minY == float.MaxValue) return;
            float x = center.X - width * .5f;
            // NGUI centers the single-line label using the font line box, not
            // the ink bounds of whichever glyphs happen to be in the name.
            float importedSize = Mathf.Max(1, nameFont.fontSize);
            float ascent = nameFont.ascent > 0 ? nameFont.ascent * NameFontSize / importedSize : NameFontSize * .895f;
            float lineHeight = nameFont.lineHeight > 0 ? nameFont.lineHeight * NameFontSize / importedSize : NameFontSize * 1.15f;
            float baseline = center.Y + (lineHeight * .5f - ascent) * scale;
            for (int i = 0; i < text.Length; i++)
            {
                CharacterInfo glyph;
                if (!nameFont.GetCharacterInfo(text[i], out glyph, NameFontSize, FontStyle.Normal)) continue;
                float x0=x+glyph.minX*scale, x1=x+glyph.maxX*scale;
                float y0=baseline+glyph.minY*scale, y1=baseline+glyph.maxY*scale;
                int start=nameVertices.Count;
                nameVertices.Add(new Vector3(x0,y0,z)); nameVertices.Add(new Vector3(x1,y0,z));
                nameVertices.Add(new Vector3(x1,y1,z)); nameVertices.Add(new Vector3(x0,y1,z));
                for(int q=0;q<4;q++) nameColors.Add(tint);
                nameUvs.Add(glyph.uvBottomLeft); nameUvs.Add(glyph.uvBottomRight);
                nameUvs.Add(glyph.uvTopRight); nameUvs.Add(glyph.uvTopLeft);
                nameTriangles.Add(start); nameTriangles.Add(start+1); nameTriangles.Add(start+2);
                nameTriangles.Add(start); nameTriangles.Add(start+2); nameTriangles.Add(start+3);
                x += glyph.advance * scale;
            }
        }
        private bool CachedFoodChanged(IMatchReadModel simulation)
        {
            int index=0;
            for(int i=0;i<simulation.Config.FoodCount;i++)
            {
                Pellet pellet=simulation.Pellets[i];
                if(!pellet.Active||!foodBounds.Contains(new Vector2(pellet.Position.X,pellet.Position.Y))) continue;
                if(index>=cachedFoodIds.Count||cachedFoodIds[index]!=i||cachedFoodPositions[index].X!=pellet.Position.X||cachedFoodPositions[index].Y!=pellet.Position.Y) return true;
                index++;
            }
            return index!=cachedFoodIds.Count;
        }
        public void Render(IMatchReadModel simulation, float alpha, float delta)
        {
            Render(simulation, alpha, delta, 0, null);
        }
        private int observedOwner;
        public void Render(IMatchReadModel simulation, float alpha, float delta, int owner)
        { Render(simulation, alpha, delta, owner, null); }
        public void Render(IMatchReadModel simulation, float alpha, float delta, int owner, NetworkPrediction prediction)
        {
            if(owner<0||owner>=simulation.Config.Players) throw new System.ArgumentOutOfRangeException("owner");
            if(observedOwner!=owner) { observedOwner=owner; playerWasAlive=false; }
            if(threeDimensional!=AppearanceSettings.ThreeDimensional) ApplyAppearance();
            alpha=Mathf.Clamp01(alpha); delta=Mathf.Clamp(delta,0,.1f);
            if(prediction!=null) prediction.Advance(delta);
            if(positions==null||positions.Length!=simulation.Bodies.Length)
            {
                int count=simulation.Bodies.Length;
                positions=new V2[count]; radii=new float[count]; bodyDepths=new float[count]; visualStates=new BodyVisualState[count]; order=new int[count];
                nameOwner=new int[count];
                nameText=new string[count];
                for(int i=0;i<count;i++) nameOwner[i]=-1;
                bodyOrder.Bodies=simulation.Bodies;
            }
            int bodyCount=0;
            bool spawned=spawnVersion!=simulation.SpawnVersions[owner]||!playerWasAlive;
            for(int i=0;i<simulation.Bodies.Length;i++) if(simulation.Bodies[i].Active)
            {
                Body body=simulation.Bodies[i];
                // A new life has no position history in the old camera space.
                positions[i]=body.Owner==owner&&spawned?body.Position:body.Previous+(body.Position-body.Previous)*alpha;
                if(body.Owner==owner&&!spawned&&prediction!=null) positions[i]+=prediction.Offset(body);
                radii[i]=visualStates[i].Advance(body.Generation,body.Mass,delta);
                order[bodyCount++]=i;
            }
            // Stable layer order prevents slot reuse from shuffling transparent overlap.
            System.Array.Sort(order,0,bodyCount,bodyOrder);
            // Reserve room for a body's skin and text before the next larger
            // body. Mass-based depths could be closer than the layer offsets.
            for(int n=0;n<bodyCount;n++) bodyDepths[order[n]]=-.002f-n*.0005f;
            ActiveBodies=bodyCount;
            V2 center = new V2(); float mass = 0;
            float minX=float.PositiveInfinity,minY=float.PositiveInfinity,maxX=float.NegativeInfinity,maxY=float.NegativeInfinity;
            bool hasPlayerBody = false;
            for (int i=owner*16;i<(owner+1)*16;i++) if(simulation.Bodies[i].Active)
            {
                Body b = simulation.Bodies[i]; V2 p=positions[i]; float r=radii[i]; hasPlayerBody=true; center += p * b.Mass; mass += b.Mass;
                minX=Mathf.Min(minX,p.X-r); minY=Mathf.Min(minY,p.Y-r);
                maxX=Mathf.Max(maxX,p.X+r); maxY=Mathf.Max(maxY,p.Y+r);
            }
            if (hasPlayerBody && mass > 0)
            {
                center /= mass; PlayerCenter = center;
                // PlayerBase.GetPlayerView centers the view on the enclosing
                // rectangle, independent of the mass-weighted steering center.
                float aspect=Mathf.Max(.1f,Camera.aspect);
                float extent=Mathf.Max((maxY-minY)*.5f,(maxX-minX)*.5f/aspect);
                // CameraFollow.GetOrthAndtarget, ordinary 2D branch. Keep the
                // existing minimum zoom and owned-fragment visibility guard.
                float size=Mathf.Max(16f,Mathf.Min(extent*Mathf.Max(8f/Mathf.Sqrt(extent),1.5f),100f));
                Vector3 target=new Vector3((minX+maxX)*.5f,(minY+maxY)*.5f,-10);
                if(spawned)
                {
                    spawnVersion=simulation.SpawnVersions[owner];
                    // Re-anchor immediately; only the new spawn's local zoom
                    // eases. Neither position nor size inherits the death view.
                    respawnDuration=.85f;
                    respawnTransition=AppearanceSettings.SmoothRespawn && cameraInitialized ? respawnDuration : 0;
                    respawnSize=size*1.06f;
                    respawnTargetSize=size;
                    Camera.transform.position=target;
                    cameraInitialized=true;
                    respawnFoodBounds=UnityEngine.Rect.MinMaxRect(
                        target.x-Mathf.Max(respawnSize,size)*Camera.aspect-6,
                        target.y-Mathf.Max(respawnSize,size)-6,
                        target.x+Mathf.Max(respawnSize,size)*Camera.aspect+6,
                        target.y+Mathf.Max(respawnSize,size)+6);
                }
                if(!cameraInitialized||(spawned&&respawnTransition==0))
                { Camera.transform.position=target; Camera.orthographicSize=size; cameraInitialized=true; }
                else if(respawnTransition>0)
                {
                    respawnTransition=Mathf.Max(0,respawnTransition-delta);
                    float progress=1-respawnTransition/Mathf.Max(.001f,respawnDuration); progress=Mathf.Clamp01(progress); progress=progress*progress*(3-2*progress);
                    Camera.transform.position=target;
                    Camera.orthographicSize=Mathf.Max(extent,Mathf.Lerp(respawnSize,respawnTargetSize,progress));
                }
                else
                {
                    // CameraFollow.Update2D + BOBGameData.UpdateTime: one
                    // per-render-frame Lerp, Clamp01(delta * 5), no zoom snap
                    // threshold or retained maximum from previous snapshots.
                    if(Mathf.Abs(size-Camera.orthographicSize)>.01f)
                        Camera.orthographicSize=Mathf.Lerp(Camera.orthographicSize,size,Mathf.Clamp01(delta*5f));
                    Camera.transform.position=target;
                }
                // Only a genuinely out-of-view fragment requires an immediate
                // containment correction (e.g. a new split), not the padded
                // target exceeding an arbitrary growth threshold.
                Camera.orthographicSize=Mathf.Max(Camera.orthographicSize,extent);
            }
            playerWasAlive=hasPlayerBody;
            Clear();
            for(int i=0;i<simulation.Viruses.Length;i++) if(simulation.VirusActive[i])
                SpriteQuad(simulation.VirusPrevious[i]+(simulation.Viruses[i]-simulation.VirusPrevious[i])*alpha,BodyVisualState.DisplayRadius(simulation.VirusMass[i])*1.17f,Color.white);
            Commit(virusMesh); Clear();
            // Render only visible bodies; simulation continues for the entire arena.
            Vector3 view=Camera.transform.position; float halfY=Camera.orthographicSize,halfX=halfY*Camera.aspect;
            Rect visible=new Rect(view.x-halfX-.8f,view.y-halfY-.8f,halfX*2+1.6f,halfY*2+1.6f);
            for(int i=simulation.Config.FoodCount;i<simulation.Pellets.Length;i++) if(simulation.Pellets[i].Active)
            {
                Pellet p=simulation.Pellets[i]; V2 position=p.Previous+(p.Position-p.Previous)*alpha;
                float radius=BodyVisualState.DisplayRadius(p.Mass);
                if(Mathf.Abs(position.X-view.x)>halfX+radius||Mathf.Abs(position.Y-view.y)>halfY+radius) continue;
                if(threeDimensional) SpriteQuad(position,radius,Palette[p.Color%6]);
                else Disc(position,radius,Palette[p.Color%6],CircleSides(radius));
            }
            Commit(sporeMesh);
            bool outsideFoodCache=!foodBounds.Contains(visible.min)||!foodBounds.Contains(visible.max);
            bool foodChanged=foodVersion!=simulation.StaticFoodVersion;
            if(outsideFoodCache || (foodChanged&&(foodVersion<0||CachedFoodChanged(simulation))))
            {
                foodBounds=CullFood?new Rect(visible.x-5,visible.y-5,visible.width+10,visible.height+10):new Rect(-1,-1,252,252);
                if(CullFood&&respawnTransition>0) foodBounds=UnityEngine.Rect.MinMaxRect(Mathf.Min(foodBounds.xMin,respawnFoodBounds.xMin),Mathf.Min(foodBounds.yMin,respawnFoodBounds.yMin),Mathf.Max(foodBounds.xMax,respawnFoodBounds.xMax),Mathf.Max(foodBounds.yMax,respawnFoodBounds.yMax));
                Clear(); cachedFoodIds.Clear(); cachedFoodPositions.Clear();
                for(int i=0;i<simulation.Config.FoodCount;i++) if(simulation.Pellets[i].Active)
                {
                    Pellet p=simulation.Pellets[i];
                    if(foodBounds.Contains(new Vector2(p.Position.X,p.Position.Y)))
                    { cachedFoodIds.Add(i); cachedFoodPositions.Add(p.Position); if(threeDimensional) Food3D(p.Position,(i*37)%16); else FoodPolygon(p.Position,(i*37)%88); }
                }
                Commit(foodMesh); foodVersion=simulation.StaticFoodVersion; FoodMeshRebuilds++;
            }
            foodVersion=simulation.StaticFoodVersion;
            Clear();
            for(int n=0;n<bodyCount;n++)
            {
                int i=order[n]; Body b=simulation.Bodies[i]; float r=radii[i];
                V2 p=positions[i];
                if(Mathf.Abs(p.X-view.x)>halfX+r||Mathf.Abs(p.Y-view.y)>halfY+r) continue;
                int team=simulation.Config.Mode==GameMode.Teams?simulation.Team(b.Owner):-1;
                Color tint=team>=0?TeamPresentation.Color(team):Palette[b.Owner%Palette.Length];
                OfficialSkinCatalog.Skin skin;
                if(OfficialSkinCatalog.TryGet(PlayerIdentity.SkinId(b.Owner),out skin)) continue;
                drawZ=bodyDepths[i];
                if(threeDimensional) SpriteQuad(p,r,tint); else Disc(p,r,tint,CircleSides(r));
            }
            Commit(bodyMesh);
            ClearNameMesh();
            // Build one shared glyph mesh. Text/name changes request glyphs
            // from the atlas once; subsequent frames only rewrite the small
            // visible set's positions, matching NGUI's shared UIDrawCall path.
            int namesShown=0;
            for(int n=bodyCount-1;n>=0&&namesShown<MaxVisibleNames;n--)
            {
                int i=order[n]; Body b=simulation.Bodies[i]; float r=radii[i]; V2 p=positions[i];
                if(Mathf.Abs(p.X-view.x)>halfX+r||Mathf.Abs(p.Y-view.y)>halfY+r) continue;
                float ballPixels=r*Camera.pixelHeight/(2*Camera.orthographicSize);
                float diameterPixels=ballPixels*2f;
                if(diameterPixels<NameMinDiameterPixels||nameFont==null) continue;
                string currentName=PlayerIdentity.Name(b.Owner);
                if(nameOwner[i]!=b.Owner||nameText[i]!=currentName)
                {
                    nameOwner[i]=b.Owner; nameText[i]=currentName;
                    nameFont.RequestCharactersInTexture(nameText[i],NameFontSize,FontStyle.Normal);
                }
                // The native UILabel is attached to the ball transform, so
                // its printed size follows the projected ball diameter. It
                // has no shrink-to-fit/max-width setting in the exported
                // prefab; long names may therefore cross the rim as in the
                // reference client.
                float namePixels=diameterPixels*NameScreenRatio;
                float targetScale=namePixels*2*Camera.orthographicSize/Mathf.Max(1,Camera.pixelHeight);
                AddName(nameText[i],p,targetScale,NameColor,bodyDepths[i]); namesShown++;
            }
            CommitNames();
            Clear();
            foreach(List<int> indices in skinTriangles) indices.Clear();
            VisibleSkinBodies=0;
            for(int n=0;n<bodyCount;n++)
            {
                int i=order[n]; Body b=simulation.Bodies[i];
                float r=radii[i]; V2 p=positions[i];
                if(Mathf.Abs(p.X-view.x)>halfX+r||Mathf.Abs(p.Y-view.y)>halfY+r) continue;
                drawZ=bodyDepths[i];
                OfficialSkinCatalog.Skin skin;
                if(OfficialSkinCatalog.TryGet(PlayerIdentity.SkinId(b.Owner),out skin)) { DrawSkin(p,r,skin); VisibleSkinBodies++; }
            }
            CommitSkins();
        }
        public void Dispose()
        {
            Release(root); Release(foodMesh); Release(sporeMesh); Release(bodyMesh); Release(nameMesh); Release(officialSkinMesh);
            Release(groundMesh); Release(virusMesh); Release(material); Release(ballMaterial); Release(virusMaterial);
            Release(foodMaterial); Release(food3DMaterial); Release(nameMaterial);
            foreach(Material skinMaterial in skinMaterials) if(skinMaterial!=null) Release(skinMaterial);
        }
        private static void Release(Object value)
        { if(Application.isPlaying) Object.Destroy(value); else Object.DestroyImmediate(value); }
    }
}
