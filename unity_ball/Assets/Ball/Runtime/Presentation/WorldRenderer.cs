using System.Collections.Generic;
using Ball.Domain;
using Ball.Network;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ball.Runtime
{
    public sealed partial class WorldRenderer : System.IDisposable
    {
        public readonly Camera Camera;
        private readonly GameObject root;
        private readonly Mesh foodMesh, bodyMesh, groundMesh, virusMesh,sporeMesh,officialSkinMesh,nameMesh;
        private readonly Mesh mutualMesh;
        private readonly Material mutualMaterial;
        private readonly Material sporeSkinMaterial;
        private readonly Material[] sporeMaterials;
        private readonly float mutualAspect;
        private readonly List<int>[] skinTriangles;
        private readonly Material[] skinMaterials;
        private bool skinsHaveGeometry;
        private int[] nameOwner;
        private string[] nameText;
        private readonly string[] ownerDisplayNames=new string[64],ownerRawNames=new string[64],ownerTeamPrefixes=new string[64];
        // The native scene uses one NGUI UILabel/UIFont draw path. Keep one
        // bounded shared mesh here as the equivalent UIDrawCall batch.
        private const int MaxVisibleNames = 16;
        private const float VirusDisplayRadius = 2.06f*1.17f;
        private readonly int[] visibleNameSlots=new int[MaxVisibleNames],visibleNamePrefixes=new int[MaxVisibleNames];
        private readonly Color[] visibleNameColors=new Color[MaxVisibleNames];
        // The supplied official yuehei asset records m_FontSize=16 and
        // line spacing 18.4375. Requesting a larger atlas raster keeps the
        // same metrics while avoiding blurry glyphs on high-density phones.
        private const int NameFontSize = 64;
        // NGUI UILabel uses ResizeFreely with no max line width. Let the
        // label scale with the ball up to its screen cap, and extend beyond it for long names,
        // instead of shrinking the text to an invented per-ball box.
        private const float NameMinDiameterPixels = 8f;
        private const float NameScreenRatio = .30f;
        private readonly Font nameFont;
        // Keep nicknames white; only the observer's allied team prefix is green.
        private static readonly Color NameColor = Color.white;
        private static readonly Color TeamPrefixColor = new Color(.40f,1f,.30f);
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
        private Body[] presentedBodies;
        private int[] presentedSpawnVersions;
        private double[] presentedBirthTimes;
        private bool[] drawnBodies;
        private float[] radii,bodyDepths;
        private float[] virusDepths;
        private int[] virusOrder;
        private BodyVisualState[] visualStates;
        private uint[] receivedBodyEpochs;
        private NetworkPresentation bodyVisualPresentation;
        private ulong[] renderedStableIdentities;
        private readonly BodyVisualState[] previousOwnedVisualStates=new BodyVisualState[16];
        private readonly ulong[] previousOwnedStableIdentities=new ulong[16];
        private int[] order;
        private bool cameraInitialized;
        private float currentViewScale=1f;
        private int viewScaleSpawnOwner=-1,viewScaleSpawnVersion;
        private CameraViewRadiusState[] cameraViewRadii;
        private int cameraBoundsOwner=-1,cameraBoundsBodyCount;
        private bool playerWasAlive;
        private int spawnVersion;
        private float respawnTransition;
        private float respawnDuration;
        private float respawnSize;
        private float respawnTargetSize;
        private Rect respawnFoodBounds;
        private readonly BodyOrder bodyOrder;
        private Rect foodBounds;
        private Rect arenaGridBounds;
        private float arenaWorldSize;
        private int arenaRebuilds;
        private const float ArenaGridSpacing=2f, ArenaCachePadding=64f;
        private bool threeDimensional;
        // Geometry is depth-tested by mass so every body's base, skin and
        // label occlude consistently when circles overlap.
        private float drawZ;
        // Leave a full decoration band between adjacent bodies, including a
        // 16-bit mobile depth buffer. The old .0005 step let a small body's
        // text/ring/handshake pierce a larger body and could quantize to a tie.
        private const float BodyDepthStep=.006f;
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
        public int VisibleMutualMarkers { get; private set; }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public int ArenaRebuilds { get { return arenaRebuilds; } }
        public Rect ArenaGridBounds { get { return arenaGridBounds; } }
#endif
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
            virusMesh=CreateLayer("VirusBatch",0);
            sporeMesh=CreateLayer("SporeBatch",.75f);
            officialSkinMesh=CreateLayer("OfficialSkins",0);
            protectionMesh=CreateLayer("SpawnProtectionBatch",-.002f);
            root.transform.Find("SpawnProtectionBatch").GetComponent<MeshRenderer>().sortingOrder=4;
            var skinRenderer=root.transform.Find("OfficialSkins").GetComponent<MeshRenderer>();
            skinRenderer.sortingOrder=3;
            skinTriangles=new List<int>[OfficialSkinCatalog.PageCount];
            skinMaterials=new Material[skinTriangles.Length];
            // Empty atlas submeshes use the shared fallback until first visible use.
            for(int i=0;i<skinTriangles.Length;i++) skinTriangles[i]=new List<int>(2048);
            nameFont=Resources.Load<Font>("Fonts/yuehei");
            if (nameFont == null) nameFont=Resources.Load<Font>("Fonts/NotoSansSC-Regular");
            if (nameFont == null) nameFont=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (nameFont != null) Font.textureRebuilt += OnNameTextureRebuilt;
            ballMaterial=new Material(Shader.Find("Ball/Textured")); ballMaterial.mainTexture=Resources.Load<Texture2D>("Art/ball_huihui_1");
            virusMaterial=new Material(Shader.Find("Ball/Textured")); virusMaterial.mainTexture=Resources.Load<Texture2D>("Art/virus");
            foodMaterial=new Material(Shader.Find("Ball/Textured")); foodMaterial.mainTexture=Resources.Load<Texture2D>("Art/food_gradient");
            food3DMaterial=new Material(Shader.Find("Ball/Textured")); food3DMaterial.mainTexture=Resources.Load<Texture2D>("Art/food_star_atlas");
            root.transform.Find("FoodBatch").GetComponent<MeshRenderer>().sharedMaterial=foodMaterial;
            sporeSkinMaterial=new Material(Shader.Find("Ball/Textured"));sporeSkinMaterial.mainTexture=SporeCatalog.Atlas;
            sporeMaterials=new[]{sporeSkinMaterial,sporeSkinMaterial};
            root.transform.Find("SporeBatch").GetComponent<MeshRenderer>().sharedMaterials=sporeMaterials;
            root.transform.Find("BodyBatch").GetComponent<MeshRenderer>().sharedMaterial=ballMaterial;
            root.transform.Find("VirusBatch").GetComponent<MeshRenderer>().sharedMaterial=virusMaterial;
            root.transform.Find("FoodBatch").GetComponent<MeshRenderer>().sortingOrder=0;
            root.transform.Find("SporeBatch").GetComponent<MeshRenderer>().sortingOrder=1;
            root.transform.Find("VirusBatch").GetComponent<MeshRenderer>().sortingOrder=7;
            root.transform.Find("BodyBatch").GetComponent<MeshRenderer>().sortingOrder=3;
            nameMesh=CreateLayer("NameBatch",-.0002f);
            MeshRenderer nameRenderer=root.transform.Find("NameBatch").GetComponent<MeshRenderer>();
            nameMaterial=new Material(Shader.Find("Ball/NameDepth"));
            if(nameFont!=null&&nameFont.material!=null) nameMaterial.mainTexture=nameFont.material.mainTexture;
            nameRenderer.sharedMaterial=nameFont!=null?nameMaterial:material;
            nameRenderer.sortingOrder=5;
            directionMesh=CreateLayer("MovementDirectionBatch",0);
            root.transform.Find("MovementDirectionBatch").GetComponent<MeshRenderer>().sortingOrder=6;
            mutualMesh=CreateLayer("MutualFriendBatch",-.001f);
            var mutualRenderer=root.transform.Find("MutualFriendBatch").GetComponent<MeshRenderer>();
            mutualRenderer.sortingOrder=6;
            var mutualTexture=Resources.Load<Texture2D>("Art/mutual_handshake");
            mutualMaterial=new Material(Shader.Find("Ball/Textured")); mutualMaterial.mainTexture=mutualTexture;
            mutualRenderer.sharedMaterial=mutualMaterial;
            mutualAspect=mutualTexture!=null?(float)mutualTexture.width/Mathf.Max(1,mutualTexture.height):2f;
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
            RebuildArena(new Rect(-ArenaCachePadding,-ArenaCachePadding,250+ArenaCachePadding*2,250+ArenaCachePadding*2),250);
        }
        private void EnsureArena(float worldSize)
        {
            Vector3 center=Camera.transform.position;
            float halfY=Camera.orthographicSize,halfX=halfY*Camera.aspect;
            float left=center.x-halfX,right=center.x+halfX,bottom=center.y-halfY,top=center.y+halfY;
            if(arenaWorldSize==worldSize&&left>=arenaGridBounds.xMin&&right<=arenaGridBounds.xMax&&
                bottom>=arenaGridBounds.yMin&&top<=arenaGridBounds.yMax) return;
            // Decorations follow the real camera, including map exterior.
            // Cache whole grid cells so normal movement never rebuilds it.
            float x=Mathf.Floor(left/ArenaGridSpacing)*ArenaGridSpacing-ArenaCachePadding;
            float y=Mathf.Floor(bottom/ArenaGridSpacing)*ArenaGridSpacing-ArenaCachePadding;
            float maxX=Mathf.Ceil(right/ArenaGridSpacing)*ArenaGridSpacing+ArenaCachePadding;
            float maxY=Mathf.Ceil(top/ArenaGridSpacing)*ArenaGridSpacing+ArenaCachePadding;
            RebuildArena(new Rect(x,y,maxX-x,maxY-y),worldSize);
        }
        private void RebuildArena(Rect bounds,float worldSize)
        {
            Clear(); Color line=new Color(.12f,.12f,.14f,.42f);
            for(float x=bounds.xMin;x<=bounds.xMax;x+=ArenaGridSpacing)
                Rect(x-.012f,bounds.yMin,.024f,bounds.height,line);
            for(float y=bounds.yMin;y<=bounds.yMax;y+=ArenaGridSpacing)
                Rect(bounds.xMin,y-.012f,bounds.width,.024f,line);
            // These four lines still mark the physical map. Extending the
            // decorative grid never changes its playable bounds.
            Color border=new Color(.24f,.40f,.44f);
            Rect(0,0,worldSize,.2f,border); Rect(0,worldSize,worldSize,.2f,border);
            Rect(0,0,.2f,worldSize,border); Rect(worldSize,0,.2f,worldSize,border);
            Commit(groundMesh);arenaGridBounds=bounds;arenaWorldSize=worldSize;arenaRebuilds++;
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
            root.transform.Find("SporeBatch").GetComponent<MeshRenderer>().sharedMaterials=sporeMaterials;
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
        private void AddName(string text, V2 center, float worldFontSize, Color tint, float z, int greenPrefixLength=0)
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
                Color glyphColor=i<greenPrefixLength?TeamPrefixColor:tint;
                for(int q=0;q<4;q++) nameColors.Add(glyphColor);
                nameUvs.Add(glyph.uvBottomLeft); nameUvs.Add(glyph.uvBottomRight);
                nameUvs.Add(glyph.uvTopRight); nameUvs.Add(glyph.uvTopLeft);
                nameTriangles.Add(start); nameTriangles.Add(start+1); nameTriangles.Add(start+2);
                nameTriangles.Add(start); nameTriangles.Add(start+2); nameTriangles.Add(start+3);
                x += glyph.advance * scale;
            }
        }
        private static int PresentedSkinId(IMatchReadModel simulation,int owner)
        {
            if(simulation.Config.Mode!=GameMode.Teams)return PlayerIdentity.SkinId(owner);
            // Only this client's controlled player may opt out. ObservedSlot is
            // someone else's identity when spectating; never override that skin.
            var scene=simulation as ReplicatedScene;
            int localOwner=scene==null?0:scene.ControlledSlot;
            if(localOwner>=0&&owner==localOwner&&AppearanceSettings.ShowPersonalTeamSkin)
                return PlayerIdentity.SkinId(owner);
            return TeamPresentation.SkinId(simulation.Team(owner));
        }

        private string PresentedName(IMatchReadModel simulation,int owner,out int prefixLength)
        {
            string raw=PlayerIdentity.Name(owner);
            string prefix=simulation.Config.Mode==GameMode.Teams?TeamPresentation.Prefix(simulation.Team(owner)):string.Empty;
            if(ownerRawNames[owner]!=raw||ownerTeamPrefixes[owner]!=prefix||ownerDisplayNames[owner]==null)
            {
                ownerRawNames[owner]=raw;ownerTeamPrefixes[owner]=prefix;
                string visible=PlayerIdentity.VisibleName(raw);
                ownerDisplayNames[owner]=string.IsNullOrEmpty(prefix)?visible:prefix+visible;
            }
            prefixLength=prefix.Length;return ownerDisplayNames[owner];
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
        public void RenderAtGameTime(IMatchReadModel simulation, float alpha, float delta, float gameTime)
        { RenderAtGameTime(simulation,alpha,delta,0,null,null,gameTime); }
        private int observedOwner;
        private int[] renderedGenerations;
        private uint[] renderedPresentationEpochs;
        private V2[] renderedFeedPositions;
        private int[] renderedFeedLives;
        private bool[] renderedOwnedFeeds;
        private V2[] previousFeedPositions=System.Array.Empty<V2>();
        private int[] previousFeedLives=System.Array.Empty<int>();
        private bool[] previousOwnedFeeds=System.Array.Empty<bool>();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public bool TryGetFeedPosition(int index,out int life,out V2 position)
        {
            life=0; position=new V2();
            if(renderedFeedLives==null||index<0||index>=renderedFeedLives.Length||renderedFeedLives[index]==0) return false;
            life=renderedFeedLives[index]; position=renderedFeedPositions[index]; return true;
        }
#endif
        public bool TryGetBodyPosition(int index, out V2 position)
        {
            position = new V2();
            if (positions == null || index < 0 || index >= positions.Length || !drawnBodies[index]) return false;
            position = positions[index]; return true;
        }
        public bool TryGetCompassBody(int index,out V2 position,out float radius)
        {
            position=new V2();radius=0;
            if(presentedBodies==null||index<0||index>=presentedBodies.Length||!presentedBodies[index].Active) return false;
            position=positions[index];radius=radii[index];return true;
        }
        private NetworkPresentation compassPresentation;
        public bool TryGetCompassPlayer(IMatchReadModel model,int owner,out V2 position)
        {
            position=default;
            var scene=model as ReplicatedScene;
            if(scene!=null&&(scene.TeamLocationsEnabled&&model.Config.Mode==GameMode.Teams||scene.FriendLocationsEnabled&&model.Config.Mode==GameMode.Free))
            {
                if(!scene.TryGetCompassLocation(owner,out position))return false;
                V2 displayed;
                if(compassPresentation!=null&&compassPresentation.TryTeamLocation(owner,out displayed))position=displayed;
                return true;
            }
            bool found=false;Vector2 min=new Vector2(float.MaxValue,float.MaxValue),max=new Vector2(float.MinValue,float.MinValue);
            for(int id=owner*16;id<(owner+1)*16;id++)
            {
                V2 point;float radius;if(!TryGetCompassBody(id,out point,out radius))continue;
                min=Vector2.Min(min,new Vector2(point.X-radius,point.Y-radius));
                max=Vector2.Max(max,new Vector2(point.X+radius,point.Y+radius));found=true;
            }
            if(found)position=new V2((min.x+max.x)*.5f,(min.y+max.y)*.5f);
            return found;
        }
        public bool TryGetBodyVisual(int index,out NetworkPresentation.BodyPresentationSample sample,out float radius)
        {
            sample=new NetworkPresentation.BodyPresentationSample(); radius=0; V2 position;
            if(!TryGetBodyPosition(index,out position)) return false;
            sample=new NetworkPresentation.BodyPresentationSample { Position=position,Velocity=presentedBodies[index].Velocity,
                LifeGeneration=renderedGenerations[index],Epoch=renderedPresentationEpochs[index],Mass=presentedBodies[index].Mass,
                Owner=presentedBodies[index].Owner,SpawnVersion=presentedSpawnVersions[index],BornAt=presentedBirthTimes[index] };
            sample.VisualIdentity=renderedStableIdentities[index];
            radius=radii[index];
            return true;
        }
        public void Render(IMatchReadModel simulation, float alpha, float delta, int owner)
        { Render(simulation, alpha, delta, owner, null); }
        public void Render(IMatchReadModel simulation, float alpha, float delta, int owner, NetworkPrediction prediction)
        { Render(simulation, alpha, delta, owner, prediction, null); }
        public void Render(IMatchReadModel simulation, float alpha, float delta, int owner, NetworkPrediction prediction,
            NetworkPresentation presentation)
        { RenderCore(simulation,alpha,delta,owner,prediction,presentation,false,0); }
        public void RenderAtGameTime(IMatchReadModel simulation, float alpha, float delta, int owner, NetworkPrediction prediction,
            NetworkPresentation presentation, float gameTime)
        { RenderCore(simulation,alpha,delta,owner,prediction,presentation,true,gameTime); }

        public void CaptureNetworkBodyVisuals(ReplicatedScene scene,NetworkPresentation presentation,float gameTime)
        {
            if(scene==null||!scene.Ready||presentation==null||!presentation.UseLatestOrdinary2D||
                AppearanceSettings.ThreeDimensional)return;
            EnsureBodyStorage(scene.Bodies.Length);
            if(!ReferenceEquals(bodyVisualPresentation,presentation))
            {
                System.Array.Clear(receivedBodyEpochs,0,receivedBodyEpochs.Length);
                bodyVisualPresentation=presentation;
            }
            for(int i=0;i<scene.Bodies.Length;i++)
            {
                NetworkPresentation.BodyPresentationSample sample;
                if(!presentation.TryCommittedBodySample(i,out sample))
                { receivedBodyEpochs[i]=0;continue; }
                if(receivedBodyEpochs[i]!=sample.Epoch)visualStates[i]=new BodyVisualState();
                receivedBodyEpochs[i]=sample.Epoch;
                int fragmentCount=sample.Owner==scene.ControlledSlot
                    ?ActiveFragmentCount(scene,sample.Owner,null):1;
                // Each verified score is received in order. Interpolation is
                // deferred until Render, including when a batch returns to its
                // initial score or an intermediate score snaps immediately.
                visualStates[i].ReceiveAt((ulong)(uint)sample.LifeGeneration,sample.Mass,gameTime,
                    RadiusAnimationThreshold(Camera.orthographicSize,fragmentCount));
            }
        }

        private static float RadiusAnimationThreshold(float cameraSize,int fragmentCount)
        { return cameraSize*.00125f/Mathf.Max(1,fragmentCount); }

        private static int ActiveFragmentCount(IMatchReadModel simulation,int owner,NetworkPrediction prediction)
        {
            if(owner<0||owner>=simulation.Config.Players)return 1;
            int start=owner*MatchConfig.MaxFragments,count=0;
            for(int i=start;i<start+MatchConfig.MaxFragments;i++)
            {
                Body body;
                bool active=prediction!=null&&prediction.Owned.ControlsSlot(i)
                    ?prediction.Owned.TryBodySample(i,out body)
                    :simulation.Bodies[i].Active;
                if(active)count++;
            }
            return count;
        }

        private void EnsureBodyStorage(int count)
        {
            if(positions!=null&&positions.Length==count)return;
            positions=new V2[count]; radii=new float[count]; bodyDepths=new float[count]; visualStates=new BodyVisualState[count]; order=new int[count];
            receivedBodyEpochs=new uint[count];bodyVisualPresentation=null;
            presentedBodies=new Body[count]; presentedSpawnVersions=new int[count]; presentedBirthTimes=new double[count]; drawnBodies=new bool[count];
            renderedGenerations=new int[count];
            renderedPresentationEpochs=new uint[count];
            renderedStableIdentities=new ulong[count];
            nameOwner=new int[count];
            nameText=new string[count];
            for(int i=0;i<count;i++)nameOwner[i]=-1;
        }

        private void RenderCore(IMatchReadModel simulation, float alpha, float delta, int owner, NetworkPrediction prediction,
            NetworkPresentation presentation, bool useGameTime, float gameTime)
        {
            if(owner<0||owner>=simulation.Config.Players) throw new System.ArgumentOutOfRangeException("owner");
            compassPresentation=presentation;
            TeamPresentation.Bind(simulation);
            if(observedOwner!=owner) { observedOwner=owner; playerWasAlive=false; }
            if(threeDimensional!=AppearanceSettings.ThreeDimensional) ApplyAppearance();
            float animationDelta=Mathf.Max(0,delta);
            alpha=Mathf.Clamp01(alpha); delta=Mathf.Clamp(delta,0,.1f);
            // DrawCircle's deadline follows the game clock independently of
            // the bounded motion/prediction step used by this renderer.
            float radiusDelta=threeDimensional?delta:animationDelta;
            if(prediction!=null) prediction.Advance(delta);
            EnsureBodyStorage(simulation.Bodies.Length);
            var replicatedScene=simulation as ReplicatedScene;
            bool controlledOwner=replicatedScene==null||owner==replicatedScene.ControlledSlot;
            int ownedFragmentCount=controlledOwner?ActiveFragmentCount(simulation,owner,prediction):1;
            int bodyCount=0;
            System.Array.Copy(visualStates,owner*16,previousOwnedVisualStates,0,16);
            System.Array.Copy(renderedStableIdentities,owner*16,previousOwnedStableIdentities,0,16);
            bool offlineSpawned=spawnVersion!=simulation.SpawnVersions[owner]||!playerWasAlive;
            for(int i=0;i<simulation.Bodies.Length;i++)
            {
                drawnBodies[i]=false;
                renderedStableIdentities[i]=0;
                Body body=simulation.Bodies[i];
                uint presentationEpoch=0; int presentedSpawn=body.Active?simulation.SpawnVersions[body.Owner]:0; double bornAt=-1;
                V2 point;
                if(presentation!=null)
                {
                    NetworkPresentation.BodyPresentationSample sample;
                    Body ownedBody;
                    if(prediction!=null && prediction.Owned.ControlsSlot(i))
                    {
                        if(!prediction.Owned.TryBodySample(i,out ownedBody))
                        { presentedBodies[i]=new Body(); renderedGenerations[i]=0; renderedPresentationEpochs[i]=0; continue; }
                        if(renderedPresentationEpochs[i]!=0 && renderedPresentationEpochs[i]!=prediction.Owned.PresentationEpoch &&
                            presentedBodies[i].Active && presentedBodies[i].Generation==ownedBody.Generation &&
                            prediction.Owned.BridgeFromRendered(i,ownedBody.Generation,positions[i]))
                        { prediction.Owned.TryBodySample(i,out ownedBody); }
                        // Local births retain their scoped visual identity
                        // when the receipt assigns a different canonical slot.
                        // Shared physics also predicts same-owner merges.
                        sample=new NetworkPresentation.BodyPresentationSample { Owner=ownedBody.Owner,
                            Position=ownedBody.Position,Velocity=ownedBody.Velocity,Mass=ownedBody.Mass,
                            LifeGeneration=ownedBody.Generation,SpawnVersion=simulation.SpawnVersions[owner],Epoch=prediction.Owned.PresentationEpoch,
                            BornAt=prediction.Owned.BodyBirthTime(i) };
                        sample.VisualIdentity=prediction.Owned.BodyVisualIdentity(i);
                    }
                    else
                    {
                        if(prediction!=null && i/16==owner && renderedPresentationEpochs[i]==prediction.Owned.PresentationEpoch && presentedBodies[i].Active)
                            presentation.BridgeOwnedFromRendered(i,presentedBodies[i].Generation,positions[i]);
                        if(!presentation.TryBodySample(i,i/16==owner,out sample))
                        {
                            // A newly committed baseline can be newer than
                            // the first buffered render bracket. Keep an
                            // authoritative active remote body visible until
                            // that bracket catches up instead of blanking the
                            // whole remote roster for one frame.
                            if(!body.Active)
                            { presentedBodies[i]=new Body(); renderedGenerations[i]=0; renderedPresentationEpochs[i]=0; continue; }
                            sample=new NetworkPresentation.BodyPresentationSample
                            { Owner=body.Owner, Position=body.Position, Velocity=body.Velocity,
                              Mass=body.Mass, LifeGeneration=body.Generation,
                              SpawnVersion=simulation.SpawnVersions[body.Owner], Epoch=0, BornAt=-1 };
                        }
                        if(prediction!=null && i/16==owner)
                            sample.VisualIdentity=prediction.Owned.CanonicalBodyVisualIdentity(i,sample.LifeGeneration);
                    }
                    body=new Body { Active=true,Owner=sample.Owner,ExternalId=i,Generation=sample.LifeGeneration,Mass=sample.Mass,Position=sample.Position,Velocity=sample.Velocity };
                    presentationEpoch=sample.Epoch; presentedSpawn=sample.SpawnVersion; bornAt=sample.BornAt; point=sample.Position;
                    renderedStableIdentities[i]=sample.VisualIdentity;
                }
                else
                {
                    if(!body.Active) { presentedBodies[i]=new Body(); renderedGenerations[i]=0; renderedPresentationEpochs[i]=0; continue; }
                    bool newLife=renderedGenerations[i]!=body.Generation||(body.Owner==owner&&offlineSpawned);
                    point=NetworkPrediction.PresentationPosition(body,alpha,body.Owner==owner?prediction:null,newLife);
                }
                positions[i]=point; presentedBodies[i]=body;
                presentedSpawnVersions[i]=presentedSpawn; presentedBirthTimes[i]=bornAt;
                renderedGenerations[i]=body.Generation;
                if(presentation!=null&&presentation.UseLatestOrdinary2D&&renderedStableIdentities[i]==0&&
                    renderedPresentationEpochs[i]!=presentationEpoch&&
                    !(ReferenceEquals(bodyVisualPresentation,presentation)&&receivedBodyEpochs[i]!=0&&receivedBodyEpochs[i]==presentationEpoch))
                    visualStates[i]=new BodyVisualState();
                renderedPresentationEpochs[i]=presentationEpoch;
                if(renderedStableIdentities[i]!=0)
                {
                    visualStates[i]=new BodyVisualState();
                    for(int old=0;old<16;old++) if(previousOwnedStableIdentities[old]==renderedStableIdentities[i])
                    { visualStates[i]=previousOwnedVisualStates[old]; break; }
                }
                float minimumAnimatedRadiusChange=Camera.orthographicSize*.00125f;
                if(!threeDimensional&&controlledOwner&&body.Owner==owner&&ownedFragmentCount>1)
                    minimumAnimatedRadiusChange=RadiusAnimationThreshold(Camera.orthographicSize,ownedFragmentCount);
                ulong visualIdentity=renderedStableIdentities[i]!=0?renderedStableIdentities[i]:(ulong)(uint)body.Generation;
                radii[i]=useGameTime&&!threeDimensional
                    ?visualStates[i].AdvanceAt(visualIdentity,body.Mass,gameTime,minimumAnimatedRadiusChange)
                    :visualStates[i].Advance(visualIdentity,body.Mass,radiusDelta,minimumAnimatedRadiusChange);
                order[bodyCount++]=i;
            }
            // Stable layer order prevents slot reuse from shuffling transparent overlap.
            // A baseline can replace Bodies without changing its capacity.
            bodyOrder.Bodies=presentedBodies;
            System.Array.Sort(order,0,bodyCount,bodyOrder);
            // Reserve room for a body's skin and text before the next larger
            // body. Mass-based depths could be closer than the layer offsets.
            AssignWorldDepths(simulation,bodyCount);
            ActiveBodies=bodyCount;
            V2 center = new V2(); float mass = 0;
            float minX=float.PositiveInfinity,minY=float.PositiveInfinity,maxX=float.NegativeInfinity,maxY=float.NegativeInfinity;
            bool hasPlayerBody = false;
            int visibleSpawnVersion=spawnVersion;
            if(cameraViewRadii==null||cameraViewRadii.Length!=presentedBodies.Length)cameraViewRadii=new CameraViewRadiusState[presentedBodies.Length];
            int ownedCount=0;for(int i=owner*16;i<(owner+1)*16;i++)if(presentedBodies[i].Active)ownedCount++;
            bool resetViewShape=cameraBoundsOwner!=owner||cameraBoundsBodyCount!=ownedCount||!playerWasAlive;
            cameraBoundsOwner=owner;cameraBoundsBodyCount=ownedCount;
            for (int i=owner*16;i<(owner+1)*16;i++) if(presentedBodies[i].Active)
            {
                Body b = presentedBodies[i]; V2 p=positions[i];
                ulong viewIdentity=renderedStableIdentities[i]!=0?renderedStableIdentities[i]:(ulong)(uint)b.Generation;
                // Keep the historical 3D radius state continuous across mode
                // changes. Ordinary 2D bounds use DrawCircle's target radius.
                float legacyViewRadius=cameraViewRadii[i].Advance(b.Owner,presentedSpawnVersions[i],viewIdentity,b.Mass,delta,resetViewShape);
                float r=threeDimensional?legacyViewRadius:BodyVisualState.DisplayRadius(b.Mass);
                hasPlayerBody=true; center += p * b.Mass; mass += b.Mass;
                visibleSpawnVersion=presentedSpawnVersions[i];
                minX=Mathf.Min(minX,p.X-r); minY=Mathf.Min(minY,p.Y-r);
                maxX=Mathf.Max(maxX,p.X+r); maxY=Mathf.Max(maxY,p.Y+r);
            }
            if (hasPlayerBody && mass > 0)
            {
                bool spawned=!playerWasAlive||spawnVersion!=visibleSpawnVersion;
                center /= mass; PlayerCenter = center;
                // PlayerBase.GetPlayerView centers the view on the enclosing
                // rectangle, independent of the mass-weighted steering center.
                float aspect=Mathf.Max(.1f,Camera.aspect);
                float extent=Mathf.Max((maxY-minY)*.5f,(maxX-minX)*.5f/aspect);
                var networkScene=simulation as ReplicatedScene;
                float targetViewScale=networkScene==null?1f:networkScene.ViewScale;
                // Ordinary Relife resets the current scale. Changing the
                // observed owner or accepting a new baseline does not.
                if(viewScaleSpawnOwner==owner&&viewScaleSpawnVersion!=visibleSpawnVersion)currentViewScale=1f;
                viewScaleSpawnOwner=owner;viewScaleSpawnVersion=visibleSpawnVersion;
                currentViewScale=Mathf.Lerp(currentViewScale,targetViewScale,animationDelta);
                float scaledExtent=extent*(threeDimensional?targetViewScale:currentViewScale);
                // CameraFollow.GetOrthAndtarget, ordinary 2D branch. The
                // normal path has no fixed minimum or instant containment
                // correction. ViewCoe applies before the nonlinear response.
                float size=Mathf.Min(scaledExtent*Mathf.Max(8f/Mathf.Sqrt(scaledExtent),1.5f),100f);
                Vector3 target=new Vector3((minX+maxX)*.5f,(minY+maxY)*.5f,-10);
                if(spawned)
                {
                    spawnVersion=visibleSpawnVersion;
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
                    respawnTargetSize=size;
                    respawnTransition=Mathf.Max(0,respawnTransition-delta);
                    float progress=1-respawnTransition/Mathf.Max(.001f,respawnDuration); progress=Mathf.Clamp01(progress); progress=progress*progress*(3-2*progress);
                    Camera.transform.position=target;
                    Camera.orthographicSize=Mathf.Lerp(respawnSize,respawnTargetSize,progress);
                }
                else
                {
                    // DeltaTime5 uses the full render frame, independently of
                    // the bounded motion step above. Retain 3D's prior timing.
                    float cameraDelta=threeDimensional?delta:animationDelta;
                    if(Mathf.Abs(size-Camera.orthographicSize)>.01f)
                        Camera.orthographicSize=Mathf.Lerp(Camera.orthographicSize,size,Mathf.Clamp01(cameraDelta*5f));
                    // Ordinary CameraFollow.Update2D assigns the enclosing
                    // center directly; positions are already presentation samples.
                    Camera.transform.position=target;
                }
            }
            playerWasAlive=hasPlayerBody;
            // No current entity geometry is pending here: all body work
            // above only populated presentation arrays. Arena may safely use
            // the shared mesh lists before the virus/spore/body batches.
            EnsureArena(simulation.Config.WorldSize);
            Clear();
            for(int i=0;i<simulation.Viruses.Length;i++) if(simulation.VirusActive[i])
            {
                var replicated=simulation as ReplicatedScene;
                V2 position=presentation==null || replicated==null
                    ? simulation.VirusPrevious[i]+(simulation.Viruses[i]-simulation.VirusPrevious[i])*alpha
                    : presentation.VirusPosition(i,simulation.Viruses[i],replicated.VirusLifeGeneration(i),true);
                drawZ=virusDepths[i];
                // Wheel score is gameplay state (feed threshold/split mass),
                // not a normal ball's visual radius. Official wheels retain
                // their configured type size while being fed.
                SpriteQuad(position,VirusDisplayRadius,Color.white);
            }
            // Spores stay at the selected authority/prediction sample. The
            // SporeBatch depth already puts them behind ball surfaces; never
            // push their displayed coordinates away from approaching balls.
            Commit(virusMesh); Clear();BeginSporeBatch();
            // Render only visible bodies; simulation continues for the entire arena.
            Vector3 view=Camera.transform.position; float halfY=Camera.orthographicSize,halfX=halfY*Camera.aspect;
            Rect visible=new Rect(view.x-halfX-.8f,view.y-halfY-.8f,halfX*2+1.6f,halfY*2+1.6f);
            int dynamicCount=simulation.Pellets.Length-simulation.Config.FoodCount;
            if(renderedFeedLives==null||renderedFeedLives.Length!=dynamicCount)
            { System.Array.Resize(ref renderedFeedLives,dynamicCount); System.Array.Resize(ref renderedFeedPositions,dynamicCount); System.Array.Resize(ref renderedOwnedFeeds,dynamicCount); }
            if(previousFeedLives.Length!=dynamicCount)
            { System.Array.Resize(ref previousFeedLives,dynamicCount); System.Array.Resize(ref previousFeedPositions,dynamicCount); System.Array.Resize(ref previousOwnedFeeds,dynamicCount); }
            System.Array.Copy(renderedFeedPositions,previousFeedPositions,dynamicCount);
            System.Array.Copy(renderedFeedLives,previousFeedLives,dynamicCount);
            System.Array.Copy(renderedOwnedFeeds,previousOwnedFeeds,dynamicCount);
            for(int i=simulation.Config.FoodCount;i<simulation.Pellets.Length;i++)
            {
                V2 position; float feedMass; int feedColor,feedLife,feedProducer=-1;
                int dynamicIndex=i-simulation.Config.FoodCount;
                bool wasOwnedFeed=renderedOwnedFeeds[dynamicIndex];
                int previousLife=renderedFeedLives[dynamicIndex]; V2 previousPoint=renderedFeedPositions[dynamicIndex];
                renderedFeedLives[dynamicIndex]=0; renderedOwnedFeeds[dynamicIndex]=false;
                if(presentation!=null) {
                    if(wasOwnedFeed && (prediction==null || !prediction.Owned.ActionPredictionActive))
                        presentation.BridgeFeedFromRendered(dynamicIndex,previousLife,previousPoint);
                    NetworkPresentation.FeedPresentationSample sample;
                    if(!presentation.TryFeedSample(i-simulation.Config.FoodCount,out sample)) continue;
                    if(prediction!=null && prediction.Owned.SuppressesBufferedFeed(i,sample.LifeGeneration)) continue;
                    position=sample.Position; feedMass=sample.Mass; feedColor=sample.Color; feedLife=sample.LifeGeneration;
                    feedProducer=sample.ProducerSlot;
                } else {
                    Pellet p=simulation.Pellets[i]; if(!p.Active) continue;
                    position=p.Previous+(p.Position-p.Previous)*alpha; feedMass=p.Mass; feedColor=p.Color; feedLife=p.LifeGeneration;
                }
                float radius=BodyVisualState.DisplayRadius(feedMass);
                if(Mathf.Abs(position.X-view.x)>halfX+radius||Mathf.Abs(position.Y-view.y)>halfY+radius) continue;
                renderedFeedLives[i-simulation.Config.FoodCount]=feedLife;
                renderedFeedPositions[i-simulation.Config.FoodCount]=position;
                DrawSpore(position,radius,FeedSporeSkin(simulation,i,feedLife,feedProducer));
            }
            if(prediction!=null && prediction.Owned.ActionPredictionActive)
                for(int n=0;n<prediction.Owned.PredictedActionFeedCount;n++)
                {
                    var sample=prediction.Owned.ActionFeedSample(n); V2 position=sample.Position;
                    float radius=BodyVisualState.DisplayRadius(sample.Mass);
                    if(Mathf.Abs(position.X-view.x)>halfX+radius||Mathf.Abs(position.Y-view.y)>halfY+radius) continue;
                    if(sample.EntityId!=0)
                    {
                        int slot=(int)(uint)sample.EntityId-1-simulation.Config.FoodCount;
                        if(slot>=0&&slot<dynamicCount)
                        {
                            if(!previousOwnedFeeds[slot] && previousFeedLives[slot]==sample.LifeGeneration &&
                                prediction.Owned.BridgeActionFeedFromRendered(sample.VisualIdentity,sample.LifeGeneration,previousFeedPositions[slot]))
                            { sample=prediction.Owned.ActionFeedSample(n); position=sample.Position; }
                            renderedFeedLives[slot]=sample.LifeGeneration; renderedFeedPositions[slot]=position; renderedOwnedFeeds[slot]=true;
                        }
                    }
                    var ownerScene=simulation as ReplicatedScene;
                    int localOwner=ownerScene==null?0:ownerScene.ControlledSlot;
                    DrawSpore(position,radius,SporeAppearance.ForOwner(localOwner,localOwner));
                }
            CommitSpores();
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
                int i=order[n]; Body b=presentedBodies[i]; float r=radii[i];
                V2 p=positions[i];
                if(Mathf.Abs(p.X-view.x)>halfX+r||Mathf.Abs(p.Y-view.y)>halfY+r) continue;
                drawnBodies[i]=true;
                int team=simulation.Config.Mode==GameMode.Teams?simulation.Team(b.Owner):-1;
                Color tint=team>=0?TeamPresentation.Color(team):Palette[b.Owner%Palette.Length];
                OfficialSkinCatalog.Skin skin;
                if(OfficialSkinCatalog.TryGet(PresentedSkinId(simulation,b.Owner),out skin)) continue;
                drawZ=bodyDepths[i];
                if(threeDimensional) SpriteQuad(p,r,tint); else Disc(p,r,tint,CircleSides(r));
            }
            Commit(bodyMesh);
            // Resolve the visible set first. The shared dynamic font can be
            // rebuilt by UI text even when no nickname changes this frame.
            int namesShown=0;
            for(int n=bodyCount-1;n>=0&&namesShown<MaxVisibleNames;n--)
            {
                int i=order[n]; Body b=presentedBodies[i]; float r=radii[i]; V2 p=positions[i];
                if(Mathf.Abs(p.X-view.x)>halfX+r||Mathf.Abs(p.Y-view.y)>halfY+r) continue;
                float ballPixels=r*Camera.pixelHeight/(2*Camera.orthographicSize);
                float diameterPixels=ballPixels*2f;
                if(diameterPixels<NameMinDiameterPixels||nameFont==null) continue;
                int prefixLength;
                string currentName=PresentedName(simulation,b.Owner,out prefixLength);
                int observerTeam=simulation.Config.ExternalTeamId(owner);
                if(observerTeam<=0||simulation.Config.ExternalTeamId(b.Owner)!=observerTeam)prefixLength=0;
                if(nameOwner[i]!=b.Owner||nameText[i]!=currentName)
                {
                    nameOwner[i]=b.Owner; nameText[i]=currentName;
                }
                visibleNameSlots[namesShown]=i;visibleNamePrefixes[namesShown]=prefixLength;
                visibleNameColors[namesShown]=PlayerIdentity.NameColor(PlayerIdentity.Name(b.Owner)); namesShown++;
            }
            visibleNameCount=namesShown;RefreshNameMesh(true);
            Clear();VisibleMutualMarkers=0;
            for(int n=0;n<bodyCount;n++)
            {
                int i=order[n];Body b=presentedBodies[i];V2 p=positions[i];float r=radii[i];
                if(!PlayerIdentity.IsMutual(b.Owner)||Mathf.Abs(p.X-view.x)>halfX+r||Mathf.Abs(p.Y-view.y)>halfY+r) continue;
                float diameter=r*Camera.pixelHeight/Camera.orthographicSize;
                if(diameter<24) continue;
                float size=Mathf.Min(diameter*.40f,Mathf.Clamp(diameter*.18f,14,28))*2*Camera.orthographicSize/Mathf.Max(1,Camera.pixelHeight);
                drawZ=bodyDepths[i]-.001f;
                Handshake(new V2(p.X,p.Y+r*.60f),size);
                VisibleMutualMarkers++;
            }
            Commit(mutualMesh);
            Clear();
            foreach(List<int> indices in skinTriangles) indices.Clear();
            VisibleSkinBodies=0;
            for(int n=0;n<bodyCount;n++)
            {
                int i=order[n]; Body b=presentedBodies[i];
                float r=radii[i]; V2 p=positions[i];
                if(Mathf.Abs(p.X-view.x)>halfX+r||Mathf.Abs(p.Y-view.y)>halfY+r) continue;
                drawZ=bodyDepths[i];
                OfficialSkinCatalog.Skin skin;
                if(OfficialSkinCatalog.TryGet(PresentedSkinId(simulation,b.Owner),out skin)) { DrawSkin(p,r,skin); VisibleSkinBodies++; }
            }
            CommitSkins();
            RenderSpawnProtection(simulation,bodyCount,view,halfX,halfY);
            RenderMovementIndicators(owner);
        }
        public void Dispose()
        {
            namesDisposed=true;Font.textureRebuilt-=OnNameTextureRebuilt;
            Release(mutualMesh);
            Release(protectionMesh);
            Release(directionMesh);
            Release(root); Release(foodMesh); Release(sporeMesh); Release(bodyMesh); Release(nameMesh); Release(officialSkinMesh);
            Release(groundMesh); Release(virusMesh); Release(material); Release(ballMaterial); Release(virusMaterial);
            Release(foodMaterial); Release(food3DMaterial); Release(nameMaterial); Release(mutualMaterial);
            Release(sporeSkinMaterial);Release(remoteSporeMaterial);worldSporeAtlas?.Dispose();
            foreach(Material skinMaterial in skinMaterials) if(skinMaterial!=null) Release(skinMaterial);
        }
        // One shared textured batch preserves the supplied icon's aspect ratio.
        private void Handshake(V2 p,float s)
        {
            float halfWidth=s*.625f,halfHeight=halfWidth/mutualAspect;
            int n=vertices.Count;
            vertices.Add(new Vector3(p.X-halfWidth,p.Y-halfHeight,drawZ));
            vertices.Add(new Vector3(p.X+halfWidth,p.Y-halfHeight,drawZ));
            vertices.Add(new Vector3(p.X+halfWidth,p.Y+halfHeight,drawZ));
            vertices.Add(new Vector3(p.X-halfWidth,p.Y+halfHeight,drawZ));
            for(int i=0;i<4;i++) colors.Add(Color.white);
            uvs.Add(Vector2.zero);uvs.Add(Vector2.right);uvs.Add(Vector2.one);uvs.Add(Vector2.up);
            triangles.Add(n);triangles.Add(n+1);triangles.Add(n+2);triangles.Add(n);triangles.Add(n+2);triangles.Add(n+3);
        }
        private static void Release(Object value)
        { if(Application.isPlaying) Object.Destroy(value); else Object.DestroyImmediate(value); }
    }
}
