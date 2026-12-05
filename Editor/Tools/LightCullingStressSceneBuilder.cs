using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Editor.Tools
{
    /// <summary>
    /// Deterministic multi-light stress test scene generator for VividLightGrid &amp; ReflectionProbeCluster
    /// PIX profiling and A/B optimization benchmarks.
    /// Does not modify any pipeline asset or RenderGraph.
    /// </summary>
    public static class LightCullingStressSceneBuilder
    {
        public const string ScenePath = "Assets/Scenes/LightCullingStressTest.unity";
        public const string MaterialPath = "Assets/Scenes/LightCullingStressTest_Neutral.mat";

        private const int Seed = 20261205;
        private const int InFrustumPointCount = 512;
        private const int InFrustumPointShadowed = 32;
        private const int InFrustumSpotCount = 320;
        private const int InFrustumSpotShadowed = 24;
        private const int InFrustumRectCount = 64;
        private const int InFrustumRectShadowed = 4;
        private const int InFrustumTubeCount = 64;
        private const int InFrustumTubeShadowed = 4;
        private const int InFrustumBoxCount = 64;
        private const int OutOfFrustumCount = 512;
        private const int ReflectionProbeCount = 16;

        [MenuItem("VividRP/Diagnostics/Create Light Culling Stress Scene")]
        public static void CreateAndOpen()
        {
            CreateSceneInternal();
        }

        public static string CreateSceneInternal()
        {
            EnsureAssetsScenesFolder();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var rng = new System.Random(Seed);

            // 1. Fixed Main Camera spanning near / mid / far Z-slices
            var cameraGo = new GameObject("Main Camera");
            cameraGo.tag = "MainCamera";
            cameraGo.transform.position = new Vector3(0.0f, 12.0f, -32.0f);
            cameraGo.transform.rotation = Quaternion.LookRotation(
                (new Vector3(0.0f, 4.0f, 30.0f) - cameraGo.transform.position).normalized,
                Vector3.up);
            var camera = cameraGo.AddComponent<Camera>();
            camera.fieldOfView = 60.0f;
            camera.nearClipPlane = 0.2f;
            camera.farClipPlane = 250.0f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.01f, 0.015f, 0.025f, 1.0f);

            // 2. Neutral lit material & opaque receiver geometry across full depth range
            Material neutralMat = GetOrCreateNeutralMaterial();
            var geoRoot = new GameObject("StressGeometry").transform;
            CreatePrimitive(geoRoot, PrimitiveType.Cube, neutralMat, "Floor", new Vector3(0.0f, -0.5f, 25.0f), new Vector3(120.0f, 1.0f, 130.0f));
            CreatePrimitive(geoRoot, PrimitiveType.Cube, neutralMat, "BackWall", new Vector3(0.0f, 14.0f, 88.0f), new Vector3(120.0f, 28.0f, 1.5f));
            CreatePrimitive(geoRoot, PrimitiveType.Cube, neutralMat, "LeftWall", new Vector3(-48.0f, 14.0f, 25.0f), new Vector3(1.5f, 28.0f, 130.0f));
            CreatePrimitive(geoRoot, PrimitiveType.Cube, neutralMat, "RightWall", new Vector3(48.0f, 14.0f, 25.0f), new Vector3(1.5f, 28.0f, 130.0f));

            // Stepped pillars + floating receiver spheres spanning near -> mid -> far clusters
            for (int iz = 0; iz < 8; iz++)
            {
                float z = -14.0f + iz * 13.0f;
                for (int ix = -3; ix <= 3; ix++)
                {
                    float x = ix * 11.5f;
                    float h = 6.0f + ((iz + ix + 16) % 4) * 3.0f;
                    CreatePrimitive(
                        geoRoot,
                        PrimitiveType.Cube,
                        neutralMat,
                        $"Pillar_{iz}_{ix + 3}",
                        new Vector3(x, h * 0.5f, z),
                        new Vector3(2.2f, h, 2.2f));

                    CreatePrimitive(
                        geoRoot,
                        PrimitiveType.Sphere,
                        neutralMat,
                        $"Sphere_{iz}_{ix + 3}",
                        new Vector3(x + 3.5f, 2.0f + ((iz * 3 + ix + 16) % 5) * 3.0f, z + 4.0f),
                        Vector3.one * 2.4f);
                }
            }

            // 3. Soft main directional light
            var dirGo = new GameObject("Directional Light");
            dirGo.transform.rotation = Quaternion.Euler(48.0f, -32.0f, 0.0f);
            var dirLight = dirGo.AddComponent<Light>();
            dirLight.type = LightType.Directional;
            dirLight.color = new Color(0.85f, 0.90f, 1.0f);
            dirLight.intensity = 0.25f;
            dirLight.shadows = LightShadows.Soft;
            dirGo.AddComponent<VividAdditionalLightData>();

            // 4. 1024 In-Frustum Local Lights across all 5 kinds & 4 buckets
            var lightsRoot = new GameObject("StressLights_InFrustum").transform;

            SpawnPointLights(lightsRoot, rng, InFrustumPointCount, InFrustumPointShadowed);
            SpawnSpotLights(lightsRoot, rng, InFrustumSpotCount, InFrustumSpotShadowed);
            SpawnRectLights(lightsRoot, rng, InFrustumRectCount, InFrustumRectShadowed);
            SpawnTubeLights(lightsRoot, rng, InFrustumTubeCount, InFrustumTubeShadowed);
            SpawnBoxLights(lightsRoot, rng, InFrustumBoxCount);

            // 5. 512 Out-of-Frustum Lights behind camera (tests CPU Burst frustum culling isolation)
            var oofRoot = new GameObject("StressLights_OutOfFrustum").transform;
            for (int i = 0; i < OutOfFrustumCount; i++)
            {
                Vector3 pos = new Vector3(
                    NextRange(rng, -60.0f, 60.0f),
                    NextRange(rng, 1.0f, 22.0f),
                    NextRange(rng, -115.0f, -48.0f));
                CreateLocalLight(
                    oofRoot,
                    $"OOF_Point_{i:D3}",
                    LightType.Point,
                    pos,
                    Quaternion.identity,
                    NextWarmCoolColor(rng),
                    NextRange(rng, 4.0f, 10.0f),
                    NextRange(rng, 5.0f, 11.0f),
                    false,
                    60.0f,
                    Vector2.one);
            }

            // 6. 16 Reflection Probes distributed across the hall
            var probesRoot = new GameObject("StressReflectionProbes").transform;
            for (int i = 0; i < ReflectionProbeCount; i++)
            {
                int gx = i % 4;
                int gz = i / 4;
                var probeGo = new GameObject($"StressProbe_{i:D2}");
                probeGo.transform.SetParent(probesRoot, false);
                probeGo.transform.position = new Vector3(-27.0f + gx * 18.0f, 7.0f, -8.0f + gz * 26.0f);
                var probe = probeGo.AddComponent<ReflectionProbe>();
                probe.mode = ReflectionProbeMode.Baked;
                probe.size = new Vector3(24.0f, 18.0f, 32.0f);
                probe.boxProjection = true;
                probe.importance = 1 + (i % 4);
                probe.intensity = 1.0f;
            }

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();

            int totalInFrustum = InFrustumPointCount + InFrustumSpotCount + InFrustumRectCount + InFrustumTubeCount + InFrustumBoxCount;
            string summary = $"Saved {ScenePath}: inFrustum={totalInFrustum} "
                + $"(Point={InFrustumPointCount}[{InFrustumPointShadowed}S], Spot={InFrustumSpotCount}[{InFrustumSpotShadowed}S], "
                + $"Rect={InFrustumRectCount}[{InFrustumRectShadowed}S], Tube={InFrustumTubeCount}[{InFrustumTubeShadowed}S], "
                + $"Box={InFrustumBoxCount}), outOfFrustum={OutOfFrustumCount}, probes={ReflectionProbeCount}.";
            Debug.Log("[LightCullingStressSceneBuilder] " + summary);
            return summary;
        }

        private static void SpawnPointLights(Transform parent, System.Random rng, int count, int shadowedCount)
        {
            for (int i = 0; i < count; i++)
            {
                bool shadowed = i < shadowedCount;
                Vector3 pos = SampleFrustumPosition(rng, shadowed);
                CreateLocalLight(
                    parent,
                    shadowed ? $"Point_Shadow_{i:D3}" : $"Point_{i:D3}",
                    LightType.Point,
                    pos,
                    Quaternion.identity,
                    NextWarmCoolColor(rng),
                    shadowed ? NextRange(rng, 10.0f, 18.0f) : NextRange(rng, 4.0f, 10.0f),
                    shadowed ? NextRange(rng, 9.0f, 16.0f) : NextRange(rng, 4.5f, 13.0f),
                    shadowed,
                    60.0f,
                    Vector2.one);
            }
        }

        private static void SpawnSpotLights(Transform parent, System.Random rng, int count, int shadowedCount)
        {
            for (int i = 0; i < count; i++)
            {
                bool shadowed = i < shadowedCount;
                Vector3 pos = SampleFrustumPosition(rng, shadowed);
                Quaternion rot = Quaternion.Euler(
                    NextRange(rng, 15.0f, 85.0f),
                    NextRange(rng, 0.0f, 360.0f),
                    0.0f);
                CreateLocalLight(
                    parent,
                    shadowed ? $"Spot_Shadow_{i:D3}" : $"Spot_{i:D3}",
                    LightType.Spot,
                    pos,
                    rot,
                    NextWarmCoolColor(rng),
                    shadowed ? NextRange(rng, 14.0f, 24.0f) : NextRange(rng, 6.0f, 14.0f),
                    shadowed ? NextRange(rng, 10.0f, 18.0f) : NextRange(rng, 6.0f, 18.0f),
                    shadowed,
                    NextRange(rng, 28.0f, 85.0f),
                    Vector2.one);
            }
        }

        private static void SpawnRectLights(Transform parent, System.Random rng, int count, int shadowedCount)
        {
            for (int i = 0; i < count; i++)
            {
                bool shadowed = i < shadowedCount;
                Vector3 pos = SampleFrustumPosition(rng, shadowed);
                Quaternion rot = Quaternion.Euler(
                    NextRange(rng, 35.0f, 90.0f),
                    NextRange(rng, 0.0f, 360.0f),
                    0.0f);
                Vector2 areaSize = new Vector2(NextRange(rng, 1.5f, 4.0f), NextRange(rng, 1.0f, 3.0f));
                CreateLocalLight(
                    parent,
                    shadowed ? $"Rect_Shadow_{i:D3}" : $"Rect_{i:D3}",
                    LightType.Rectangle,
                    pos,
                    rot,
                    NextWarmCoolColor(rng),
                    NextRange(rng, 4.0f, 10.0f),
                    NextRange(rng, 7.0f, 16.0f),
                    shadowed,
                    60.0f,
                    areaSize);
            }
        }

        private static void SpawnTubeLights(Transform parent, System.Random rng, int count, int shadowedCount)
        {
            for (int i = 0; i < count; i++)
            {
                bool shadowed = i < shadowedCount;
                Vector3 pos = SampleFrustumPosition(rng, shadowed);
                Quaternion rot = Quaternion.Euler(
                    NextRange(rng, -25.0f, 25.0f),
                    NextRange(rng, 0.0f, 360.0f),
                    NextRange(rng, -20.0f, 20.0f));
                Vector2 areaSize = new Vector2(NextRange(rng, 2.0f, 5.0f), 0.2f);
                CreateLocalLight(
                    parent,
                    shadowed ? $"Tube_Shadow_{i:D3}" : $"Tube_{i:D3}",
                    LightType.Tube,
                    pos,
                    rot,
                    NextWarmCoolColor(rng),
                    NextRange(rng, 4.0f, 10.0f),
                    NextRange(rng, 6.0f, 15.0f),
                    shadowed,
                    60.0f,
                    areaSize);
            }
        }

        private static void SpawnBoxLights(Transform parent, System.Random rng, int count)
        {
            for (int i = 0; i < count; i++)
            {
                Vector3 pos = SampleFrustumPosition(rng, false);
                Quaternion rot = Quaternion.Euler(
                    NextRange(rng, 20.0f, 80.0f),
                    NextRange(rng, 0.0f, 360.0f),
                    0.0f);
                Vector2 areaSize = new Vector2(NextRange(rng, 2.0f, 6.0f), NextRange(rng, 2.0f, 5.0f));
                CreateLocalLight(
                    parent,
                    $"Box_{i:D3}",
                    LightType.Box,
                    pos,
                    rot,
                    NextWarmCoolColor(rng),
                    NextRange(rng, 4.0f, 9.0f),
                    NextRange(rng, 6.0f, 14.0f),
                    false,
                    60.0f,
                    areaSize);
            }
        }

        private static Vector3 SampleFrustumPosition(System.Random rng, bool preferNearMid)
        {
            // Camera at (0, 12, -32) looking toward +Z: keep lights inside the visible hall with strong tile overlap.
            float z = preferNearMid ? NextRange(rng, -18.0f, 42.0f) : NextRange(rng, -20.0f, 82.0f);
            float distFromCam = Mathf.Max(z + 32.0f, 4.0f);
            float halfWidth = Mathf.Min(42.0f, distFromCam * 0.65f);
            float x = NextRange(rng, -halfWidth, halfWidth);
            float y = NextRange(rng, 1.5f, Mathf.Min(22.0f, 5.0f + distFromCam * 0.25f));
            return new Vector3(x, y, z);
        }

        private static void CreateLocalLight(
            Transform parent,
            string name,
            LightType type,
            Vector3 position,
            Quaternion rotation,
            Color color,
            float intensity,
            float range,
            bool castShadows,
            float spotAngle,
            Vector2 areaSize)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = position;
            go.transform.rotation = rotation;

            var light = go.AddComponent<Light>();
            light.type = type;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            light.shadows = castShadows ? LightShadows.Soft : LightShadows.None;
            if (type == LightType.Spot)
            {
                light.spotAngle = spotAngle;
                light.innerSpotAngle = spotAngle * 0.55f;
            }
            else if (type == LightType.Rectangle || type == LightType.Tube || type == LightType.Box)
            {
                light.areaSize = areaSize;
            }

            go.AddComponent<VividAdditionalLightData>();
        }

        private static Color NextWarmCoolColor(System.Random rng)
        {
            float hue = (float)rng.NextDouble();
            float sat = NextRange(rng, 0.35f, 0.85f);
            return Color.HSVToRGB(hue, sat, 1.0f);
        }

        private static float NextRange(System.Random rng, float min, float max)
        {
            return min + (float)rng.NextDouble() * (max - min);
        }

        private static Material GetOrCreateNeutralMaterial()
        {
            var existing = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (existing != null)
                return existing;

            Shader shader = Shader.Find("VividRP/Material/StandardLitSlab")
                ?? Shader.Find("VividRP/Material/StandardLit")
                ?? Shader.Find("Standard");
            var mat = new Material(shader) { name = "LightCullingStressTest_Neutral" };
            mat.SetColor("_BaseColor", new Color(0.55f, 0.57f, 0.60f, 1.0f));
            mat.SetColor("_Color", new Color(0.55f, 0.57f, 0.60f, 1.0f));
            mat.SetFloat("_Metallic", 0.05f);
            mat.SetFloat("_Smoothness", 0.35f);
            AssetDatabase.CreateAsset(mat, MaterialPath);
            return mat;
        }

        private static void CreatePrimitive(
            Transform parent,
            PrimitiveType type,
            Material material,
            string name,
            Vector3 position,
            Vector3 scale)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.position = position;
            go.transform.localScale = scale;
            var mr = go.GetComponent<MeshRenderer>();
            if (mr != null && material != null)
                mr.sharedMaterial = material;
            var col = go.GetComponent<Collider>();
            if (col != null)
                UnityEngine.Object.DestroyImmediate(col);
        }

        private static void EnsureAssetsScenesFolder()
        {
            if (!AssetDatabase.IsValidFolder("Assets/Scenes"))
                AssetDatabase.CreateFolder("Assets", "Scenes");
        }
    }
}
