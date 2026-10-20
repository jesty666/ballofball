using System;
using System.Collections.Generic;
using System.IO;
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
    public static class OfficialVirusCapacityVerification
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const float VirusRadius = 2.06f * 1.17f;
        private static readonly string[] PreferenceKeys = {
            "appearance.3d", "appearance.mergeAnimationOffset", "camera.smoothRespawn"
        };

        [Serializable]
        private sealed class Report
        {
            public bool passed;
            public int checks;
            public string error = "", unityVersion = "";
            public int[] highSlots = { 64, 128 };
            public int[] onscreenChangedPixels = new int[2];
            public int[] offscreenChangedPixels = new int[2];
            public string[] continuityModes = { "latest", "buffered" };
            public int[] continuityFrames = new int[2];
            public float[] maxCameraSizeError = new float[2];
            public float[] maxCameraPositionError = new float[2];
            public float[] maxBodyRadiusError = new float[2];
            public float[] maxExistingVirusPositionError = new float[2];
            public string scope = "Actual ReplicatedScene, NetworkPresentation and WorldRenderer across virus storage 64/128/192. Latest and buffered continuity, absolute body-radius and camera state, high-slot mesh/depth/lifecycle, and Camera.Render viewport pixel comparison.";
        }

        private sealed class Lane : IDisposable
        {
            public readonly ReplicatedScene Scene = new ReplicatedScene { AllowVirusCapacityV1 = true };
            public readonly NetworkPresentation Presentation;
            public readonly WorldRenderer Renderer = new WorldRenderer();
            private readonly Dictionary<ulong, uint> previousLives = new Dictionary<ulong, uint>();
            private uint state;

            public Lane(bool latest)
            {
                Presentation = new NetworkPresentation(latest);
                Renderer.Camera.aspect = 16f / 9f;
            }

            public void Apply(uint tick, List<Entity> entities)
            {
                entities.Sort((a, b) => a.EntityId.CompareTo(b.EntityId));
                var players = new[] { new PlayerView { Slot = 0, SpawnVersion = 1 },
                    new PlayerView { Slot = 1, SpawnVersion = 1 } };
                var view = new ViewRect { MaxX = 250 * 1024, MaxY = 250 * 1024 };
                var canonical = new CanonicalState { ServerTick = tick, View = view };
                canonical.Entities.Add(entities);
                canonical.Players.Add(players);
                ByteString hash;
                using (var sha = SHA256.Create()) hash = ByteString.CopyFrom(sha.ComputeHash(canonical.ToByteArray()));
                var envelope = new Envelope { ProtocolVersion = 1, RoomId = "VIRUS-CAPACITY-EDITOR",
                    RoomGeneration = 1, SessionGeneration = 1, SubscriptionGeneration = 1,
                    BaselineId = 1, ServerTick = tick };
                if (state == 0)
                {
                    envelope.Baseline = new SceneBaseline { StateId = ++state, PlayersCount = 2,
                        ControlledSlot = 0, Mode = "free", DurationTicks = 22500, WorldSize = 250 * 1024,
                        StepMillis = 40, CoordinateScale = 1024, MassScale = 1024,
                        SimulationVersion = MatchSimulation.SimulationVersion, View = view,
                        VirusCapacityPolicy = (uint)VirusCapacityPolicy.ExpandBlocks64V1, StateSha256 = hash };
                    envelope.Baseline.Entities.Add(entities);
                    envelope.Baseline.Players.Add(players);
                }
                else
                {
                    envelope.Delta = new Ball.Network.V1.SceneDelta { BaseStateId = state, StateId = ++state,
                        View = view, StateSha256 = hash };
                    envelope.Delta.Upserts.Add(entities);
                    envelope.Delta.Players.Add(players);
                    var current = new HashSet<ulong>();
                    foreach (Entity entity in entities) current.Add(entity.EntityId);
                    foreach (var pair in previousLives)
                        if (!current.Contains(pair.Key)) envelope.Delta.Removals.Add(new EntityRemoval {
                            EntityId = pair.Key, LifeGeneration = pair.Value });
                }
                Scene.Apply(envelope);
                previousLives.Clear();
                foreach (Entity entity in entities) previousLives.Add(entity.EntityId, entity.LifeGeneration);
                Presentation.Capture(Scene, tick * .04);
                Presentation.Advance(tick * .04);
            }

            public void Draw(float gameTime)
            { Renderer.RenderAtGameTime(Scene, 1, .04f, 0, null, Presentation, gameTime); }

            public void Dispose() { Renderer.Dispose(); }
        }

        private static Report report;

        private static void Check(bool condition, string reason)
        {
            report.checks++;
            if (!condition) throw new InvalidOperationException(reason);
        }

        private static void Near(float actual, float expected, string reason)
        { Check(Mathf.Abs(actual - expected) < .00005f, reason + " actual=" + actual + " expected=" + expected); }

        [MenuItem("Ball/Verify Official Virus Capacity")]
        public static void Run()
        {
            report = new Report { unityVersion = Application.unityVersion };
            var saved = new Dictionary<string, int?>();
            foreach (string key in PreferenceKeys)
                saved[key] = PlayerPrefs.HasKey(key) ? PlayerPrefs.GetInt(key) : (int?)null;
            try
            {
                AppearanceSettings.ThreeDimensional = false;
                AppearanceSettings.MergeAnimationOffset = 0;
                AppearanceSettings.SmoothRespawn = false;
                VerifyContinuity(true);
                VerifyContinuity(false);
                for (int n = 0; n < report.highSlots.Length; n++) VerifyHighSlot(report.highSlots[n], n);
                report.passed = true;
                Debug.Log("OFFICIAL_VIRUS_CAPACITY PASS checks=" + report.checks +
                    " actual_renderer high_slots_65_129 depth viewport_pixels lifecycle latest_buffered camera radius_clock");
            }
            catch (Exception error)
            {
                report.error = error.ToString();
                Debug.LogError("OFFICIAL_VIRUS_CAPACITY FAIL " + error);
                throw;
            }
            finally
            {
                foreach (var pair in saved)
                {
                    if (pair.Value.HasValue) PlayerPrefs.SetInt(pair.Key, pair.Value.Value);
                    else PlayerPrefs.DeleteKey(pair.Key);
                }
                PlayerPrefs.Save();
                string path = Argument("-officialVirusCapacityReport");
                if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, JsonUtility.ToJson(report, true));
            }
        }

        private static Entity Body(int slot, int mass)
        {
            return new Entity { EntityId = (1ul << 32) | (uint)(slot + 1), Kind = EntityKind.Body,
                OwnerSlot = (uint)(slot / 16), LifeGeneration = 1, X = 100 * 1024,
                Y = (slot == 0 ? 100 : 104) * 1024, Mass = (uint)(mass * 1024) };
        }

        private static Entity Virus(int slot, uint life, float x, float y, int mass = 1000)
        {
            return new Entity { EntityId = (3ul << 32) | (uint)(slot + 1), Kind = EntityKind.Virus,
                LifeGeneration = life, X = (int)(x * 1024), Y = (int)(y * 1024), Mass = (uint)(mass * 1024) };
        }

        private static List<Entity> ContinuityEntities(uint tick, bool expanded)
        {
            var entities = new List<Entity> { Body(0, 1000), Body(16, tick < 4 ? 1000 : 4000),
                Virus(1, 1, 109 + tick * .04f, 110) };
            if (expanded && tick >= 8) entities.Add(Virus(64, 1, 111, 100));
            if (expanded && tick >= 12) entities.Add(Virus(128, 1, 104, 112));
            return entities;
        }

        private static void VerifyContinuity(bool latest)
        {
            using (var expanded = new Lane(latest))
            using (var reference = new Lane(latest))
            {
                int metric = latest ? 0 : 1;
                uint remoteEpoch = 0;
                double remoteBornAt = 0;
                for (uint tick = 1; tick <= 55; tick++)
                {
                    string label = "latest=" + latest + " tick=" + tick;
                    expanded.Apply(tick, ContinuityEntities(tick, true));
                    reference.Apply(tick, ContinuityEntities(tick, false));
                    expanded.Draw(tick * .04f);
                    reference.Draw(tick * .04f);
                    int expectedCapacity = tick < 8 ? 64 : tick < 12 ? 128 : 192;
                    Check(expanded.Scene.Viruses.Length == expectedCapacity, "Unexpected block capacity " + label);
                    Check(expanded.Presentation.BufferedSnapshotCount == reference.Presentation.BufferedSnapshotCount,
                        "Virus growth reset the snapshot history " + label);
                    NetworkPresentation.BodyPresentationSample actual, expected;
                    float actualRadius, expectedRadius;
                    Check(expanded.Renderer.TryGetBodyVisual(16, out actual, out actualRadius), "Expanded remote body missing " + label);
                    Check(reference.Renderer.TryGetBodyVisual(16, out expected, out expectedRadius), "Reference remote body missing " + label);
                    Near(actualRadius, expectedRadius, "Virus growth restarted the absolute radius clock " + label);
                    Near(actual.Position.X, expected.Position.X, "Virus growth moved the existing body X " + label);
                    Near(actual.Position.Y, expected.Position.Y, "Virus growth moved the existing body Y " + label);
                    Check(actual.Epoch == expected.Epoch && actual.BornAt == expected.BornAt,
                        "Virus growth replaced the existing body life " + label);
                    if (actual.Epoch != 0 && remoteEpoch == 0) { remoteEpoch = actual.Epoch; remoteBornAt = actual.BornAt; }
                    if (remoteEpoch != 0) Check(actual.Epoch == remoteEpoch && actual.BornAt == remoteBornAt,
                        "An unchanged body acquired a new epoch or birth timestamp " + label);
                    Near(expanded.Renderer.Camera.orthographicSize, reference.Renderer.Camera.orthographicSize,
                        "Virus growth restarted the ordinary camera response " + label);
                    Near(expanded.Renderer.Camera.transform.position.x, reference.Renderer.Camera.transform.position.x,
                        "Virus growth moved the ordinary camera X " + label);
                    Near(expanded.Renderer.Camera.transform.position.y, reference.Renderer.Camera.transform.position.y,
                        "Virus growth moved the ordinary camera Y " + label);
                    Vector3[] actualMesh = Field<Mesh>(expanded.Renderer, "virusMesh").vertices;
                    Vector3[] referenceMesh = Field<Mesh>(reference.Renderer, "virusMesh").vertices;
                    Check(actualMesh.Length == (tick < 8 ? 4 : tick < 12 ? 8 : 12) && referenceMesh.Length == 4,
                        "The high slot did not reach the actual VirusBatch " + label);
                    Vector3 actualLow = QuadCenter(actualMesh, 0), expectedLow = QuadCenter(referenceMesh, 0);
                    Near(actualLow.x, expectedLow.x, "Virus growth moved an existing rendered virus X " + label);
                    Near(actualLow.y, expectedLow.y, "Virus growth moved an existing rendered virus Y " + label);
                    report.continuityFrames[metric]++;
                    report.maxBodyRadiusError[metric] = Mathf.Max(report.maxBodyRadiusError[metric], Mathf.Abs(actualRadius - expectedRadius));
                    report.maxCameraSizeError[metric] = Mathf.Max(report.maxCameraSizeError[metric],
                        Mathf.Abs(expanded.Renderer.Camera.orthographicSize - reference.Renderer.Camera.orthographicSize));
                    report.maxCameraPositionError[metric] = Mathf.Max(report.maxCameraPositionError[metric],
                        (expanded.Renderer.Camera.transform.position - reference.Renderer.Camera.transform.position).magnitude);
                    report.maxExistingVirusPositionError[metric] = Mathf.Max(report.maxExistingVirusPositionError[metric],
                        Vector2.Distance(new Vector2(actualLow.x, actualLow.y), new Vector2(expectedLow.x, expectedLow.y)));
                    if (tick == 8 || tick == 12)
                        Check(actualRadius < BodyVisualState.DisplayRadius(4000) - .5f,
                            "Growth fixture no longer has an in-progress radius animation " + label);
                }
            }
        }

        private static void VerifyHighSlot(int slot, int metric)
        {
            using (var lane = new Lane(true))
            using (var empty = new Lane(true))
            {
                uint tick = 0;
                void Apply(Entity virus)
                {
                    tick++;
                    var entities = new List<Entity> { Body(0, 1000) };
                    if (virus != null) entities.Add(virus);
                    lane.Apply(tick, entities);
                    empty.Apply(tick, new List<Entity> { Body(0, 1000) });
                    lane.Draw(tick * .04f);
                    empty.Draw(tick * .04f);
                }
                Apply(Virus(slot, 1, 110, 100));
                Mesh mesh = Field<Mesh>(lane.Renderer, "virusMesh");
                Check(mesh.vertexCount == 4 && mesh.triangles.Length == 6, "High virus slot is missing actual quad " + slot);
                Vector3 center = QuadCenter(mesh.vertices, 0);
                Near(center.x, 110, "High-slot mesh X " + slot);
                Near(center.y, 100, "High-slot mesh Y " + slot);
                Near(mesh.bounds.size.x, VirusRadius * 2, "Virus visual radius changed with capacity " + slot);
                Check(mesh.vertices[0].z < Field<float[]>(lane.Renderer, "bodyDepths")[0],
                    "Equal-mass virus must render above the body " + slot);
                Check(Field<GameObject>(lane.Renderer, "root").transform.Find("VirusBatch").GetComponent<MeshRenderer>()
                    .sharedMaterial.mainTexture != null, "Actual virus texture is missing");
                report.onscreenChangedPixels[metric] = PixelDifference(lane.Renderer, empty.Renderer);
                Check(report.onscreenChangedPixels[metric] > 20, "Visible high-slot virus did not change actual camera pixels " + slot);

                Apply(Virus(slot, 1, 110, 100, 500));
                Check(Field<float[]>(lane.Renderer, "bodyDepths")[0] < mesh.vertices[0].z,
                    "A strictly larger body must render above the high-slot virus " + slot);
                Apply(Virus(slot, 1, 110, 100, 2000));
                Check(mesh.vertices[0].z < Field<float[]>(lane.Renderer, "bodyDepths")[0],
                    "A larger high-slot virus must render above the body " + slot);

                Apply(null);
                Check(mesh.vertexCount == 0 && !lane.Scene.VirusActive[slot], "Removed high-slot virus left old geometry " + slot);
                Apply(Virus(slot, 2, 104, 108));
                center = QuadCenter(mesh.vertices, 0);
                Check(lane.Scene.VirusLifeGeneration(slot) == 2 && mesh.vertexCount == 4,
                    "Reused high slot retained the old life or duplicate geometry " + slot);
                Near(center.x, 104, "Reused virus slot inherited old position X " + slot);
                Near(center.y, 108, "Reused virus slot inherited old position Y " + slot);

                Apply(null);
                Apply(Virus(slot, 3, 240, 240));
                center = QuadCenter(mesh.vertices, 0);
                Near(center.x, 240, "Offscreen reused virus inherited old-life X " + slot);
                Near(center.y, 240, "Offscreen reused virus inherited old-life Y " + slot);
                Vector3 viewport = lane.Renderer.Camera.WorldToViewportPoint(center);
                Check(viewport.x > 1 && viewport.y > 1, "Viewport fixture is not outside the actual camera " + slot);
                report.offscreenChangedPixels[metric] = PixelDifference(lane.Renderer, empty.Renderer);
                Check(report.offscreenChangedPixels[metric] == 0, "Offscreen high-slot virus escaped actual camera clipping " + slot);
            }
        }

        private static Vector3 QuadCenter(Vector3[] vertices, int first)
        { return (vertices[first] + vertices[first + 1] + vertices[first + 2] + vertices[first + 3]) * .25f; }

        private static int PixelDifference(WorldRenderer actual, WorldRenderer expected)
        {
            GameObject actualRoot = Field<GameObject>(actual, "root"), expectedRoot = Field<GameObject>(expected, "root");
            bool actualActive = actualRoot.activeSelf, expectedActive = expectedRoot.activeSelf;
            RenderTexture previous = RenderTexture.active;
            var target = new RenderTexture(256, 144, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1 };
            var image = new Texture2D(256, 144, TextureFormat.RGBA32, false);
            Color32[] Read(WorldRenderer renderer)
            {
                RenderTexture oldTarget = renderer.Camera.targetTexture;
                try
                {
                    renderer.Camera.targetTexture = target;
                    renderer.Camera.Render();
                    RenderTexture.active = target;
                    image.ReadPixels(new Rect(0, 0, 256, 144), 0, 0);
                    image.Apply(false);
                    return image.GetPixels32();
                }
                finally { renderer.Camera.targetTexture = oldTarget; }
            }
            try
            {
                actualRoot.SetActive(true); expectedRoot.SetActive(false);
                Color32[] actualPixels = Read(actual);
                actualRoot.SetActive(false); expectedRoot.SetActive(true);
                Color32[] expectedPixels = Read(expected);
                int changed = 0;
                for (int n = 0; n < actualPixels.Length; n++)
                    if (!actualPixels[n].Equals(expectedPixels[n])) changed++;
                return changed;
            }
            finally
            {
                actualRoot.SetActive(actualActive); expectedRoot.SetActive(expectedActive);
                RenderTexture.active = previous;
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(image);
            }
        }

        private static T Field<T>(object target, string name)
        { return (T)target.GetType().GetField(name, Private).GetValue(target); }

        private static string Argument(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int n = 0; n + 1 < args.Length; n++) if (args[n] == key) return args[n + 1];
            return null;
        }
    }
}
