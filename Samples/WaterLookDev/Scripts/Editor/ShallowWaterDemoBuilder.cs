using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;
using VividRP.Samples.WaterLookDev;

namespace VividRP.Samples.WaterLookDev.Editor
{
    /// <summary>
    /// Builds a self-contained Forward Shallow Water LookDev scene (<c>ShallowWaterDemo.unity</c>):
    ///   - Sloped cobblestone courtyard basin (dry shore at y=+0.18m dipping to y=-0.68m center)
    ///   - Forward-rendered subdivided water plane overlaid at y=0.0m using VividRP/Material/Water/ShallowWater
    ///   - Partially submerged stepping stones and vertical pillars with crimson lantern accents
    ///     for inspecting shoreline feathering, refraction, foreground rejection, caustics, foam, and SSR
    ///   - Ready as the direct testbed for the upcoming 2D Shallow Water Equation (SWE) fluid disturbance system
    /// </summary>
    public static class ShallowWaterDemoBuilder
    {
        private const string DemoRoot = "Packages/com.vivid.render-pipelines/Samples/WaterLookDev/ShallowWater";
        private const string BasinMeshPath = DemoRoot + "/CourtyardBasin_Mesh.asset";
        private const string WaterMeshPath = DemoRoot + "/ShallowWaterPlane_Mesh.asset";
        private const string StoneTexPath = DemoRoot + "/CourtyardStone_Tiles.png";
        private const string BasinMatPath = DemoRoot + "/CourtyardBasin_Stone.mat";
        private const string PillarMatPath = DemoRoot + "/CourtyardPillar_Stone.mat";
        private const string AccentMatPath = DemoRoot + "/CourtyardLantern_Crimson.mat";
        private const string WaderMatPath = DemoRoot + "/WaterWader_Obsidian.mat";
        private const string WaterMatPath = DemoRoot + "/ShallowWater_Courtyard.mat";
        private const string VolumeProfilePath = DemoRoot + "/ShallowWaterDemo_Volume.asset";
        private const string ScenePath = DemoRoot + "/ShallowWaterDemo.unity";

        private const string VastRoot = "Packages/com.vivid.render-pipelines/Samples/WaterLookDev/VastLake";
        private const string VastBasinMeshPath = VastRoot + "/VastLakeBasin_120m_Mesh.asset";
        private const string VastWaterMeshPath = VastRoot + "/VastLakeWater_120m_Mesh.asset";
        private const string VastBasinMatPath = VastRoot + "/VastLakeBasin_Stone.mat";
        private const string VastScenePath = VastRoot + "/VastLakeWaterDemo.unity";

        [MenuItem("VividRP/Water/Build Shallow Water LookDev Demo")]
        public static void BuildDemoScene()
        {
            EnsureFolder(DemoRoot);

            Shader standardShader = Shader.Find("VividRP/Material/StandardLitSlab");
            Shader waterShader = Shader.Find("VividRP/Material/Water/ShallowWater");
            if (standardShader == null || waterShader == null)
            {
                Debug.LogError("[ShallowWaterDemo] Missing required shaders StandardLitSlab / Water/ShallowWater.");
                return;
            }

            Mesh basinMesh = CreateOrUpdateBasinMesh(BasinMeshPath);
            Mesh waterMesh = CreateOrUpdateWaterPlaneMesh(WaterMeshPath, sizeMeters: 14.0f, subdivisions: 64);
            Texture2D stoneTex = CreateOrUpdateStoneTileTexture(StoneTexPath);

            Material matBasin = CreateOrUpdateLitMaterial(
                BasinMatPath, standardShader,
                new Color(0.68f, 0.64f, 0.56f, 1.0f), metallic: 0.0f, smoothness: 0.28f, baseMap: stoneTex, tiling: 6.0f);
            Material matPillar = CreateOrUpdateLitMaterial(
                PillarMatPath, standardShader,
                new Color(0.36f, 0.34f, 0.31f, 1.0f), metallic: 0.0f, smoothness: 0.32f, baseMap: stoneTex, tiling: 2.0f);
            Material matAccent = CreateOrUpdateLitMaterial(
                AccentMatPath, standardShader,
                new Color(0.76f, 0.14f, 0.10f, 1.0f), metallic: 0.08f, smoothness: 0.58f);
            Material matWader = CreateOrUpdateLitMaterial(
                WaderMatPath, standardShader,
                new Color(0.08f, 0.09f, 0.11f, 1.0f), metallic: 0.20f, smoothness: 0.55f);
            Material matWater = CreateOrUpdateWaterMaterial(WaterMatPath, waterShader);
            VolumeProfile volumeProfile = CreateOrUpdateVolumeProfile(VolumeProfilePath);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("ShallowWaterLookDev_Root");

            // 1. Sloped Stone Basin + Stepping Stones + Pillars standing inside water
            var env = new GameObject("CourtyardBasinEnvironment");
            env.transform.SetParent(root.transform, false);

            var basinGo = new GameObject("SlopedStoneBasin");
            basinGo.transform.SetParent(env.transform, false);
            basinGo.AddComponent<MeshFilter>().sharedMesh = basinMesh;
            basinGo.AddComponent<MeshRenderer>().sharedMaterial = matBasin;

            // Back courtyard garden wall (reflects cleanly on the water plane via SSR!)
            CreateBox(env.transform, "CourtyardWall_North", new Vector3(0.0f, 1.45f, 6.4f), new Vector3(14.5f, 2.9f, 0.45f), matPillar);
            CreateBox(env.transform, "CourtyardWall_CrimsonTrim", new Vector3(0.0f, 2.55f, 6.14f), new Vector3(14.0f, 0.24f, 0.12f), matAccent);

            // Pillars emerging through the water surface (verifies SSR, contact foam & foreground rejection)
            CreatePillarWithLantern(env.transform, "WaterPillar_Left", new Vector3(-2.4f, -0.45f, 2.2f), 2.85f, matPillar, matAccent);
            CreatePillarWithLantern(env.transform, "WaterPillar_Right", new Vector3(2.5f, -0.45f, 2.4f), 2.85f, matPillar, matAccent);
            CreatePillarWithLantern(env.transform, "WaterPillar_CenterFar", new Vector3(0.2f, -0.55f, 4.4f), 3.10f, matPillar, matAccent);

            // Stepping stones ranging from submerged (for refraction & caustics) to half-emergent (for shoreline foam & wave reflection)
            CreateCylinder(env.transform, "SteppingStone_SubmergedA", new Vector3(-1.1f, -0.32f, -0.6f), new Vector3(1.15f, 0.14f, 1.05f), matPillar);
            CreateCylinder(env.transform, "SteppingStone_ShallowB", new Vector3(0.35f, -0.14f, 0.25f), new Vector3(1.25f, 0.12f, 1.15f), matPillar);
            var emergentStoneC = CreateCylinder(env.transform, "SteppingStone_EmergentC", new Vector3(1.65f, -0.02f, -0.55f), new Vector3(1.10f, 0.16f, 1.00f), matPillar);
            AddStaticWaterObstacle(emergentStoneC, radius: 0.52f);
            var shoreStoneD = CreateCylinder(env.transform, "SteppingStone_ShoreD", new Vector3(-2.25f, 0.03f, -1.65f), new Vector3(1.30f, 0.12f, 1.10f), matPillar);
            AddStaticWaterObstacle(shoreStoneD, radius: 0.58f);

            // 2. Forward-Rendered Shallow Water Plane + GPU 2D Shallow Water Simulation Domain at y = 0.0m
            var waterGo = new GameObject("ShallowWaterPlane");
            waterGo.transform.SetParent(root.transform, false);
            waterGo.transform.position = Vector3.zero;
            waterGo.AddComponent<MeshFilter>().sharedMesh = waterMesh;
            var waterMr = waterGo.AddComponent<MeshRenderer>();
            waterMr.sharedMaterial = matWater;
            waterMr.shadowCastingMode = ShadowCastingMode.Off;
            waterMr.receiveShadows = true;

            var swDomain = waterGo.AddComponent<VividShallowWaterDomain>();
            swDomain.priority = 10;
            swDomain.followMode = VividShallowWaterFollowMode.FixedToTransform;
            swDomain.domainSizeMeters = 14.0f;
            swDomain.resolution = VividShallowWaterResolution.Res256;
            swDomain.waveSpeed = 2.35f;
            swDomain.waveDamping = 0.72f;
            swDomain.foamDecayRate = 1.15f;
            swDomain.substeps = 2;
            swDomain.outputHeightScale = 0.55f;
            swDomain.outputNormalScale = 1.45f;
            swDomain.outputFoamScale = 1.0f;
            swDomain.editorPreview = true;

            // 2b. Interactive Wading Character Disturber (drag in Edit Mode Scene View or press Play for live Kelvin V-wakes!)
            var waderGo = new GameObject("WaterWaderDisturber");
            waderGo.transform.SetParent(root.transform, false);
            waderGo.transform.position = new Vector3(-1.85f, 0.0f, 0.55f);

            var waderBody = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            waderBody.name = "WaderBody";
            waderBody.transform.SetParent(waderGo.transform, false);
            waderBody.transform.localPosition = new Vector3(0.0f, 0.86f, 0.0f);
            waderBody.transform.localScale = new Vector3(0.50f, 0.88f, 0.50f);
            waderBody.GetComponent<Renderer>().sharedMaterial = matWader;
            Object.DestroyImmediate(waderBody.GetComponent<Collider>());

            var waderSash = GameObject.CreatePrimitive(PrimitiveType.Cube);
            waderSash.name = "CrimsonSash";
            waderSash.transform.SetParent(waderGo.transform, false);
            waderSash.transform.localPosition = new Vector3(0.0f, 0.90f, -0.24f);
            waderSash.transform.localScale = new Vector3(0.40f, 0.14f, 0.12f);
            waderSash.GetComponent<Renderer>().sharedMaterial = matAccent;
            Object.DestroyImmediate(waderSash.GetComponent<Collider>());

            var waderDisturber = waderGo.AddComponent<VividShallowWaterDisturber>();
            waderDisturber.mode = VividShallowWaterDisturberMode.MovingDisturber;
            waderDisturber.radius = 0.42f;
            waderDisturber.verticalContactRange = new Vector2(-0.35f, 0.85f);
            waderDisturber.minActivationSpeed = 0.08f;
            waderDisturber.displacementStrength = 0.42f;
            waderDisturber.wakeStrength = 2.15f;
            waderDisturber.foamStrength = 0.95f;
            waderDisturber.entrySplashStrength = 1.35f;
            waderDisturber.editorPreview = true;
            waderDisturber.editorSettleDuration = 4.2f;

            var waderRunner = waderGo.AddComponent<VividShallowWaterWaderRunner>();
            waderRunner.Disturber = waderDisturber;
            waderRunner.AutoPatrol = true;
            waderRunner.CenterOffset = new Vector3(0.0f, 0.0f, 0.55f);
            waderRunner.SpanX = 2.85f;
            waderRunner.SpanZ = 1.55f;
            waderRunner.CycleSpeed = 0.72f;
            waderRunner.StrideSurge = 0.35f;

            // 3. Daylight Lighting + Global Volume
            var volGo = new GameObject("GlobalVolume");
            volGo.transform.SetParent(root.transform, false);
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.priority = 10.0f;
            vol.sharedProfile = volumeProfile;

            var sunGo = new GameObject("CourtyardSun_Directional");
            sunGo.transform.SetParent(root.transform, false);
            sunGo.transform.rotation = Quaternion.Euler(34.0f, -32.0f, 0.0f);
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = new Color(1.0f, 0.94f, 0.84f, 1.0f);
            sun.intensity = 4.6f;
            sun.shadows = LightShadows.Soft;
            sunGo.AddComponent<VividAdditionalLightData>();

            var fillGo = new GameObject("SkyBounce_Point");
            fillGo.transform.SetParent(root.transform, false);
            fillGo.transform.position = new Vector3(3.5f, 6.0f, -4.5f);
            var fill = fillGo.AddComponent<Light>();
            fill.type = LightType.Point;
            fill.color = new Color(0.65f, 0.82f, 1.0f, 1.0f);
            fill.intensity = 42.0f;
            fill.range = 24.0f;
            fill.shadows = LightShadows.None;
            fillGo.AddComponent<VividAdditionalLightData>();

            // 4. Unified VividWindSystem gentle breeze driving capillary water ripples
            var windGo = new GameObject("CourtyardBreeze_GlobalWind");
            windGo.transform.SetParent(root.transform, false);
            windGo.transform.rotation = Quaternion.LookRotation(new Vector3(0.85f, 0.0f, 0.52f).normalized, Vector3.up);
            var gWind = windGo.AddComponent<VividGlobalWind>();
            gWind.priority = 10;
            gWind.windSpeed = 2.2f;
            gWind.gustStrength = 0.7f;
            gWind.gustFrequency = 0.25f;
            gWind.turbulenceStrength = 0.4f;
            gWind.enableDynamicClipmap = true;

            // 5. LookDev Camera framing dry shoreline -> shallow stones -> deep pool -> reflected pillars & sky
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(root.transform, false);
            camGo.transform.position = new Vector3(-0.35f, 1.95f, -5.95f);
            camGo.transform.LookAt(new Vector3(0.15f, 0.25f, 1.25f), Vector3.up);
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 42.0f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 120.0f;
            cam.backgroundColor = new Color(0.22f, 0.34f, 0.50f, 1.0f);
            camGo.AddComponent<VividAdditionalCameraData>();

            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log($"[ShallowWaterDemo] Built Forward Shallow Water LookDev Demo at {ScenePath}");
        }

        [MenuItem("VividRP/Water/Build Vast Lake Shallow Water Demo (120m)")]
        public static void BuildVastLakeDemoScene()
        {
            EnsureFolder(DemoRoot);
            EnsureFolder(VastRoot);

            Shader standardShader = Shader.Find("VividRP/Material/StandardLitSlab");
            Shader waterShader = Shader.Find("VividRP/Material/Water/ShallowWater");
            if (standardShader == null || waterShader == null)
            {
                Debug.LogError("[VastLakeDemo] Missing required shaders StandardLitSlab / Water/ShallowWater.");
                return;
            }

            Mesh vastBasinMesh = CreateOrUpdateVastLakeBasinMesh(VastBasinMeshPath, sizeMeters: 132.0f, subdivisions: 120);
            Mesh vastWaterMesh = CreateOrUpdateWaterPlaneMesh(VastWaterMeshPath, sizeMeters: 120.0f, subdivisions: 200);
            Texture2D stoneTex = CreateOrUpdateStoneTileTexture(StoneTexPath);

            Material matBasin = CreateOrUpdateLitMaterial(
                VastBasinMatPath, standardShader,
                new Color(0.66f, 0.62f, 0.54f, 1.0f), metallic: 0.0f, smoothness: 0.28f, baseMap: stoneTex, tiling: 36.0f);
            Material matPillar = CreateOrUpdateLitMaterial(
                PillarMatPath, standardShader,
                new Color(0.36f, 0.34f, 0.31f, 1.0f), metallic: 0.0f, smoothness: 0.32f, baseMap: stoneTex, tiling: 2.0f);
            Material matAccent = CreateOrUpdateLitMaterial(
                AccentMatPath, standardShader,
                new Color(0.76f, 0.14f, 0.10f, 1.0f), metallic: 0.08f, smoothness: 0.58f);
            Material matWader = CreateOrUpdateLitMaterial(
                WaderMatPath, standardShader,
                new Color(0.08f, 0.09f, 0.11f, 1.0f), metallic: 0.20f, smoothness: 0.55f);
            Material matWater = CreateOrUpdateWaterMaterial(WaterMatPath, waterShader);
            VolumeProfile volumeProfile = CreateOrUpdateVolumeProfile(VolumeProfilePath);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("VastLakeShallowWater_Root");

            // 1. 120m x 120m Vast Flooded Courtyard & Lake Basin (73x larger area than the 14m courtyard pool!)
            var env = new GameObject("VastLakeEnvironment");
            env.transform.SetParent(root.transform, false);

            var basinGo = new GameObject("VastLakeBed_132m");
            basinGo.transform.SetParent(env.transform, false);
            basinGo.AddComponent<MeshFilter>().sharedMesh = vastBasinMesh;
            basinGo.AddComponent<MeshRenderer>().sharedMaterial = matBasin;

            // Near-center torii / stone pillars + distant cove shrines at (+42, +34) and (-36, -30)
            CreatePillarWithLantern(env.transform, "CenterPillar_West", new Vector3(-3.2f, -0.55f, 3.4f), 3.4f, matPillar, matAccent);
            CreatePillarWithLantern(env.transform, "CenterPillar_East", new Vector3(3.6f, -0.55f, 3.8f), 3.4f, matPillar, matAccent);
            CreateBox(env.transform, "CenterTorii_Beam", new Vector3(0.2f, 2.75f, 3.6f), new Vector3(8.4f, 0.32f, 0.42f), matAccent);

            // Far Northeast Cove (+30m, +26m; ~40m from center, submerged in open lake water!)
            CreatePillarWithLantern(env.transform, "NortheastCove_PillarA", new Vector3(27.2f, -0.55f, 28.2f), 3.6f, matPillar, matAccent);
            CreatePillarWithLantern(env.transform, "NortheastCove_PillarB", new Vector3(32.8f, -0.55f, 28.6f), 3.6f, matPillar, matAccent);
            CreateBox(env.transform, "NortheastCove_Beam", new Vector3(30.0f, 2.95f, 28.4f), new Vector3(7.2f, 0.32f, 0.42f), matAccent);
            var neStone = CreateCylinder(env.transform, "NortheastCove_Stone", new Vector3(31.2f, -0.02f, 25.4f), new Vector3(1.25f, 0.18f, 1.15f), matPillar);
            AddStaticWaterObstacle(neStone, radius: 0.60f);

            // Far Southwest Shoal (-30m, -26m; ~80m from Northeast Cove, submerged in open lake water!)
            CreatePillarWithLantern(env.transform, "SouthwestShoal_PillarA", new Vector3(-32.6f, -0.55f, -23.4f), 3.5f, matPillar, matAccent);
            CreatePillarWithLantern(env.transform, "SouthwestShoal_PillarB", new Vector3(-27.4f, -0.55f, -23.8f), 3.5f, matPillar, matAccent);
            CreateBox(env.transform, "SouthwestShoal_Beam", new Vector3(-30.0f, 2.85f, -23.6f), new Vector3(6.8f, 0.32f, 0.42f), matAccent);

            // Scattered mid-lake stepping stones & rock outcrops across the 120m lake
            var midStoneA = CreateCylinder(env.transform, "LakeRock_A", new Vector3(14.0f, -0.05f, 11.5f), new Vector3(2.2f, 0.45f, 1.8f), matPillar);
            AddStaticWaterObstacle(midStoneA, radius: 1.0f);
            var midStoneB = CreateCylinder(env.transform, "LakeRock_B", new Vector3(-16.5f, -0.04f, 15.0f), new Vector3(2.6f, 0.55f, 2.1f), matPillar);
            AddStaticWaterObstacle(midStoneB, radius: 1.15f);
            var nearStone = CreateCylinder(env.transform, "CenterSteppingStone", new Vector3(1.5f, -0.04f, -0.4f), new Vector3(1.15f, 0.16f, 1.05f), matPillar);
            AddStaticWaterObstacle(nearStone, radius: 0.54f);

            // 2. 120m x 120m Vast Forward Shallow Water Plane
            var waterGo = new GameObject("VastLakeWaterPlane_120m");
            waterGo.transform.SetParent(root.transform, false);
            waterGo.transform.position = Vector3.zero;
            waterGo.AddComponent<MeshFilter>().sharedMesh = vastWaterMesh;
            var waterMr = waterGo.AddComponent<MeshRenderer>();
            waterMr.sharedMaterial = matWater;
            waterMr.shadowCastingMode = ShadowCastingMode.Off;
            waterMr.receiveShadows = true;

            // 3. Interactive Wading Disturber patrolling across the vast lake
            var waderGo = new GameObject("VastLakeWaderDisturber");
            waderGo.transform.SetParent(root.transform, false);
            waderGo.transform.position = new Vector3(-2.4f, 0.0f, 0.6f);

            var waderBody = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            waderBody.name = "WaderBody";
            waderBody.transform.SetParent(waderGo.transform, false);
            waderBody.transform.localPosition = new Vector3(0.0f, 0.86f, 0.0f);
            waderBody.transform.localScale = new Vector3(0.50f, 0.88f, 0.50f);
            waderBody.GetComponent<Renderer>().sharedMaterial = matWader;
            Object.DestroyImmediate(waderBody.GetComponent<Collider>());

            var waderSash = GameObject.CreatePrimitive(PrimitiveType.Cube);
            waderSash.name = "CrimsonSash";
            waderSash.transform.SetParent(waderGo.transform, false);
            waderSash.transform.localPosition = new Vector3(0.0f, 0.90f, -0.24f);
            waderSash.transform.localScale = new Vector3(0.40f, 0.14f, 0.12f);
            waderSash.GetComponent<Renderer>().sharedMaterial = matAccent;
            Object.DestroyImmediate(waderSash.GetComponent<Collider>());

            var waderDisturber = waderGo.AddComponent<VividShallowWaterDisturber>();
            waderDisturber.mode = VividShallowWaterDisturberMode.MovingDisturber;
            waderDisturber.radius = 0.46f;
            waderDisturber.verticalContactRange = new Vector2(-0.35f, 0.85f);
            waderDisturber.minActivationSpeed = 0.08f;
            waderDisturber.displacementStrength = 0.35f;
            waderDisturber.wakeStrength = 2.05f;
            waderDisturber.foamStrength = 0.65f;
            waderDisturber.entrySplashStrength = 1.25f;
            waderDisturber.editorPreview = true;
            waderDisturber.editorSettleDuration = 4.5f;

            var waderRunner = waderGo.AddComponent<VividShallowWaterWaderRunner>();
            waderRunner.Disturber = waderDisturber;
            waderRunner.AutoPatrol = true;
            waderRunner.CenterOffset = new Vector3(0.0f, 0.0f, 0.6f);
            waderRunner.SpanX = 18.0f;
            waderRunner.SpanZ = 10.0f;
            waderRunner.CycleSpeed = 0.24f;
            waderRunner.StrideSurge = 0.25f;

            // Wide 28m x 28m @ 512x512 sliding window locked to the wader:
            // 4x larger simulated area (784 m^2, 14m radius around character) at the EXACT same 5.47 cm/texel precision!
            var swDomain = waterGo.AddComponent<VividShallowWaterDomain>();
            swDomain.priority = 10;
            swDomain.followMode = VividShallowWaterFollowMode.FollowTarget;
            swDomain.followTarget = waderGo.transform;
            swDomain.domainSizeMeters = 28.0f;
            swDomain.resolution = VividShallowWaterResolution.Res512;
            swDomain.waveSpeed = 2.45f;
            swDomain.waveDamping = 0.62f;
            swDomain.foamDecayRate = 1.25f;
            swDomain.substeps = 2;
            swDomain.absorbingBorderFraction = 0.11f;
            swDomain.outputHeightScale = 0.20f;
            swDomain.outputNormalScale = 1.45f;
            swDomain.outputFoamScale = 0.85f;
            swDomain.editorPreview = true;

            // 4. Lighting, Volume & Wind
            var volGo = new GameObject("GlobalVolume");
            volGo.transform.SetParent(root.transform, false);
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.priority = 10.0f;
            vol.sharedProfile = volumeProfile;

            var sunGo = new GameObject("LakeSun_Directional");
            sunGo.transform.SetParent(root.transform, false);
            sunGo.transform.rotation = Quaternion.Euler(32.0f, -34.0f, 0.0f);
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = new Color(1.0f, 0.94f, 0.84f, 1.0f);
            sun.intensity = 4.6f;
            sun.shadows = LightShadows.Soft;
            sunGo.AddComponent<VividAdditionalLightData>();

            var windGo = new GameObject("LakeBreeze_GlobalWind");
            windGo.transform.SetParent(root.transform, false);
            windGo.transform.rotation = Quaternion.LookRotation(new Vector3(0.85f, 0.0f, 0.52f).normalized, Vector3.up);
            var gWind = windGo.AddComponent<VividGlobalWind>();
            gWind.priority = 10;
            gWind.windSpeed = 2.2f;
            gWind.gustStrength = 0.7f;
            gWind.turbulenceStrength = 0.4f;
            gWind.enableDynamicClipmap = true;

            // 5. Vista LookDev Camera
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(root.transform, false);
            camGo.transform.position = new Vector3(-0.4f, 2.35f, -6.4f);
            camGo.transform.LookAt(new Vector3(0.2f, 0.25f, 2.2f), Vector3.up);
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 45.0f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 240.0f;
            cam.backgroundColor = new Color(0.22f, 0.34f, 0.50f, 1.0f);
            camGo.AddComponent<VividAdditionalCameraData>();

            EditorSceneManager.SaveScene(scene, VastScenePath);
            Debug.Log($"[VastLakeDemo] Built 120m x 120m Vast Lake Shallow Water Demo (invariant 5.47cm/texel) at {VastScenePath}");
        }

        private static void CreatePillarWithLantern(
            Transform parent, string name, Vector3 basePos, float height, Material stoneMat, Material accentMat)
        {
            var p = new GameObject(name);
            p.transform.SetParent(parent, false);
            p.transform.position = basePos;
            CreateBox(p.transform, "Shaft", new Vector3(0.0f, height * 0.5f, 0.0f), new Vector3(0.62f, height, 0.62f), stoneMat);
            CreateBox(p.transform, "BasePlinth", new Vector3(0.0f, 0.25f, 0.0f), new Vector3(0.88f, 0.50f, 0.88f), stoneMat);
            CreateBox(p.transform, "CrimsonBand", new Vector3(0.0f, height - 0.38f, 0.0f), new Vector3(0.68f, 0.28f, 0.68f), accentMat);
            AddStaticWaterObstacle(p, radius: 0.44f, verticalSpan: new Vector2(-0.2f, height));
        }

        private static void AddStaticWaterObstacle(GameObject go, float radius, Vector2? verticalSpan = null)
        {
            var obs = go.AddComponent<VividShallowWaterDisturber>();
            obs.mode = VividShallowWaterDisturberMode.StaticObstacle;
            obs.radius = radius;
            obs.verticalContactRange = verticalSpan ?? new Vector2(-0.4f, 0.4f);
            obs.editorPreview = false;
        }

        private static GameObject CreateBox(Transform parent, string name, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            return go;
        }

        private static GameObject CreateCylinder(Transform parent, string name, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            return go;
        }

        private static Mesh CreateOrUpdateBasinMesh(string assetPath)
        {
            const int n = 64;
            const float size = 16.0f;
            float half = size * 0.5f;

            var verts = new Vector3[(n + 1) * (n + 1)];
            var uvs = new Vector2[(n + 1) * (n + 1)];
            var tris = new int[n * n * 6];

            for (int z = 0; z <= n; z++)
            {
                float tz = (float)z / n;
                float wz = Mathf.Lerp(-half, half, tz);
                for (int x = 0; x <= n; x++)
                {
                    float tx = (float)x / n;
                    float wx = Mathf.Lerp(-half, half, tx);

                    // Elliptical shallow courtyard basin: dry rim (+0.20m) sloping down to -0.68m center
                    float rx = wx / 5.4f;
                    float rz = (wz - 0.8f) / 4.8f;
                    float r2 = rx * rx + rz * rz;
                    float basin = Mathf.Exp(-r2 * 1.35f);
                    float microRelief = 0.025f * Mathf.Sin(wx * 1.4f) * Mathf.Cos(wz * 1.3f);
                    float wy = Mathf.Lerp(0.20f, -0.68f, basin) + microRelief;

                    int idx = z * (n + 1) + x;
                    verts[idx] = new Vector3(wx, wy, wz);
                    uvs[idx] = new Vector2(tx, tz);
                }
            }

            int ti = 0;
            for (int z = 0; z < n; z++)
            {
                for (int x = 0; x < n; x++)
                {
                    int i0 = z * (n + 1) + x;
                    int i1 = i0 + 1;
                    int i2 = i0 + (n + 1);
                    int i3 = i2 + 1;
                    tris[ti++] = i0; tris[ti++] = i2; tris[ti++] = i1;
                    tris[ti++] = i1; tris[ti++] = i2; tris[ti++] = i3;
                }
            }

            return SaveMeshAsset(assetPath, "CourtyardBasin_Mesh", verts, uvs, tris);
        }

        private static Mesh CreateOrUpdateVastLakeBasinMesh(string assetPath, float sizeMeters, int subdivisions)
        {
            float half = sizeMeters * 0.5f;
            var verts = new Vector3[(subdivisions + 1) * (subdivisions + 1)];
            var uvs = new Vector2[(subdivisions + 1) * (subdivisions + 1)];
            var tris = new int[subdivisions * subdivisions * 6];

            for (int z = 0; z <= subdivisions; z++)
            {
                float tz = (float)z / subdivisions;
                float wz = Mathf.Lerp(-half, half, tz);
                for (int x = 0; x <= subdivisions; x++)
                {
                    float tx = (float)x / subdivisions;
                    float wx = Mathf.Lerp(-half, half, tx);

                    // Broad 120m shallow lake: outer perimeter rises smoothly to +0.55m shore,
                    // broad interior varies naturally between -0.35m shallow shoals and -0.85m deeper channels,
                    // plus a couple of scenic dry mid-lake islet mounds.
                    float rNorm = Mathf.Sqrt(wx * wx + wz * wz) / 56.0f;
                    float rimRise = Mathf.SmoothStep(0.0f, 1.0f, Mathf.Clamp01((rNorm - 0.84f) / 0.20f)) * 1.15f;
                    float shoalWaves = 0.18f * Mathf.Sin(wx * 0.09f) * Mathf.Cos(wz * 0.08f)
                                     + 0.08f * Mathf.Cos((wx + wz) * 0.16f);

                    // Two scenic dry islets far from the testing zones
                    float island1 = Mathf.Exp(-(Mathf.Pow(wx + 24.0f, 2.0f) + Mathf.Pow(wz - 22.0f, 2.0f)) / 28.0f) * 1.35f;
                    float island2 = Mathf.Exp(-(Mathf.Pow(wx - 26.0f, 2.0f) + Mathf.Pow(wz + 18.0f, 2.0f)) / 24.0f) * 1.25f;

                    float wy = -0.55f + shoalWaves + rimRise + island1 + island2;
                    int idx = z * (subdivisions + 1) + x;
                    verts[idx] = new Vector3(wx, wy, wz);
                    uvs[idx] = new Vector2(tx, tz);
                }
            }

            int ti = 0;
            for (int z = 0; z < subdivisions; z++)
            {
                for (int x = 0; x < subdivisions; x++)
                {
                    int i0 = z * (subdivisions + 1) + x;
                    int i1 = i0 + 1;
                    int i2 = i0 + (subdivisions + 1);
                    int i3 = i2 + 1;
                    tris[ti++] = i0; tris[ti++] = i2; tris[ti++] = i1;
                    tris[ti++] = i1; tris[ti++] = i2; tris[ti++] = i3;
                }
            }

            return SaveMeshAsset(assetPath, "VastLakeBasin_120m_Mesh", verts, uvs, tris);
        }

        private static Mesh CreateOrUpdateWaterPlaneMesh(string assetPath, float sizeMeters, int subdivisions)
        {
            float half = sizeMeters * 0.5f;
            var verts = new Vector3[(subdivisions + 1) * (subdivisions + 1)];
            var uvs = new Vector2[(subdivisions + 1) * (subdivisions + 1)];
            var tris = new int[subdivisions * subdivisions * 6];

            for (int z = 0; z <= subdivisions; z++)
            {
                float tz = (float)z / subdivisions;
                float wz = Mathf.Lerp(-half, half, tz);
                for (int x = 0; x <= subdivisions; x++)
                {
                    float tx = (float)x / subdivisions;
                    float wx = Mathf.Lerp(-half, half, tx);
                    int idx = z * (subdivisions + 1) + x;
                    verts[idx] = new Vector3(wx, 0.0f, wz);
                    uvs[idx] = new Vector2(tx, tz);
                }
            }

            int ti = 0;
            for (int z = 0; z < subdivisions; z++)
            {
                for (int x = 0; x < subdivisions; x++)
                {
                    int i0 = z * (subdivisions + 1) + x;
                    int i1 = i0 + 1;
                    int i2 = i0 + (subdivisions + 1);
                    int i3 = i2 + 1;
                    tris[ti++] = i0; tris[ti++] = i2; tris[ti++] = i1;
                    tris[ti++] = i1; tris[ti++] = i2; tris[ti++] = i3;
                }
            }

            return SaveMeshAsset(assetPath, "ShallowWaterPlane_Mesh", verts, uvs, tris);
        }

        private static Mesh SaveMeshAsset(string assetPath, string name, Vector3[] verts, Vector2[] uvs, int[] tris)
        {
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            bool isNew = mesh == null;
            if (isNew)
                mesh = new Mesh();

            mesh.Clear();
            mesh.name = name;
            mesh.indexFormat = verts.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();

            if (isNew)
                AssetDatabase.CreateAsset(mesh, assetPath);
            else
                EditorUtility.SetDirty(mesh);

            return mesh;
        }

        private static Texture2D CreateOrUpdateStoneTileTexture(string assetPath)
        {
            const int res = 256;
            var tex = new Texture2D(res, res, TextureFormat.RGBA32, mipChain: true);
            var pixels = new Color32[res * res];

            for (int y = 0; y < res; y++)
            {
                for (int x = 0; x < res; x++)
                {
                    float u = (float)x / res;
                    float v = (float)y / res;
                    float gx = (u * 4.0f) % 1.0f;
                    float gy = (v * 4.0f) % 1.0f;
                    int tileX = Mathf.FloorToInt(u * 4.0f);
                    int tileY = Mathf.FloorToInt(v * 4.0f);
                    float tileHash = Mathf.Abs(Mathf.Sin(tileX * 12.9898f + tileY * 78.233f) * 43758.5453f) % 1.0f;

                    bool isMortar = gx < 0.045f || gx > 0.955f || gy < 0.045f || gy > 0.955f;
                    float grain = 0.05f * Mathf.Sin(u * 62.0f) * Mathf.Cos(v * 58.0f);
                    float baseLuma = isMortar ? 0.30f : Mathf.Lerp(0.56f, 0.78f, tileHash) + grain;

                    byte r = (byte)Mathf.Clamp(Mathf.RoundToInt(baseLuma * 242.0f), 0, 255);
                    byte g = (byte)Mathf.Clamp(Mathf.RoundToInt(baseLuma * 228.0f), 0, 255);
                    byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(baseLuma * 204.0f), 0, 255);
                    pixels[y * res + x] = new Color32(r, g, b, 255);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(true);
            byte[] png = tex.EncodeToPNG();
            Object.DestroyImmediate(tex);

            string fullPath = Path.GetFullPath(assetPath);
            File.WriteAllBytes(fullPath, png);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);

            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer != null)
            {
                importer.wrapMode = TextureWrapMode.Repeat;
                importer.sRGBTexture = true;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        private static Material CreateOrUpdateLitMaterial(
            string assetPath,
            Shader shader,
            Color baseColor,
            float metallic,
            float smoothness,
            Texture2D baseMap = null,
            float tiling = 1.0f)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            bool isNew = mat == null;
            if (isNew)
                mat = new Material(shader);
            else
                mat.shader = shader;

            mat.SetColor("_BaseColor", baseColor);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
            if (baseMap != null)
            {
                mat.SetTexture("_BaseMap", baseMap);
                mat.SetTextureScale("_BaseMap", new Vector2(tiling, tiling));
            }

            if (isNew)
                AssetDatabase.CreateAsset(mat, assetPath);
            else
                EditorUtility.SetDirty(mat);

            return mat;
        }

        private static Material CreateOrUpdateWaterMaterial(string assetPath, Shader waterShader)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            bool isNew = mat == null;
            if (isNew)
                mat = new Material(waterShader);
            else
                mat.shader = waterShader;

            mat.SetColor("_ShallowColor", new Color(0.86f, 0.96f, 0.94f, 1.0f));
            mat.SetColor("_DeepColor", new Color(0.04f, 0.20f, 0.25f, 1.0f));
            mat.SetFloat("_AbsorptionDepth", 1.35f);
            mat.SetFloat("_Turbidity", 0.12f);
            mat.SetFloat("_WaterIOR", 1.333f);
            mat.SetFloat("_Smoothness", 0.976f);
            mat.SetFloat("_EdgeFadeDepth", 0.055f);
            mat.SetFloat("_WetShoreDarkening", 0.36f);
            mat.SetFloat("_RefractionStrength", 1.0f);
            mat.SetFloat("_ChromaticDispersion", 0.0018f);
            mat.SetColor("_SubsurfaceScatterColor", new Color(0.08f, 0.52f, 0.46f, 1.0f));
            mat.SetFloat("_SubsurfaceScatterStrength", 0.40f);
            mat.SetFloat("_ReflectionIntensity", 1.15f);
            mat.SetFloat("_SSRStrength", 0.88f);
            mat.SetFloat("_SSRMaxDistance", 14.0f);
            mat.SetFloat("_SSRThickness", 0.22f);
            mat.SetFloat("_SwellAmplitude", 0.005f);
            mat.SetFloat("_SwellFrequency", 1.55f);
            mat.SetFloat("_RippleScale", 3.0f);
            mat.SetFloat("_RippleSpeed", 0.65f);
            mat.SetFloat("_RippleStrength", 0.08f);
            mat.SetFloat("_WindRippleCoupling", 0.85f);
            mat.SetFloat("_CausticsStrength", 0.52f);
            mat.SetFloat("_CausticsScale", 2.35f);
            mat.SetFloat("_CausticsSpeed", 0.85f);
            mat.SetFloat("_CausticsDepthFade", 1.8f);
            mat.SetFloat("_FoamDepth", 0.035f);
            mat.SetFloat("_FoamScale", 7.5f);
            mat.SetFloat("_FoamIntensity", 0.28f);
            mat.SetFloat("_DisturbanceFoamBoost", 0.50f);
            mat.SetFloat("_DebugMode", 0.0f);

            if (isNew)
                AssetDatabase.CreateAsset(mat, assetPath);
            else
                EditorUtility.SetDirty(mat);

            return mat;
        }

        private static VolumeProfile CreateOrUpdateVolumeProfile(string assetPath)
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(assetPath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                profile.name = Path.GetFileNameWithoutExtension(assetPath);
                AssetDatabase.CreateAsset(profile, assetPath);
            }

            var sky = GetOrAdd<SkySettingsVolume>(profile);
            sky.active = true;
            sky.skyType.overrideState = true;
            sky.skyType.value = SkyType.PhysicallyBased;

            var exposure = GetOrAdd<AutoExposure>(profile);
            exposure.active = true;
            exposure.enabled.overrideState = true;
            exposure.enabled.value = true;
            exposure.mode.overrideState = true;
            exposure.mode.value = AutoExposureMode.Manual;
            exposure.applyPhysicalCameraExposure.overrideState = true;
            exposure.applyPhysicalCameraExposure.value = false;
            exposure.manualEV100.overrideState = true;
            exposure.manualEV100.value = 0.0f;
            exposure.exposureCompensation.overrideState = true;
            exposure.exposureCompensation.value = 0.8f;

            var tonemap = GetOrAdd<Tonemapping>(profile);
            tonemap.active = true;
            tonemap.mode.overrideState = true;
            tonemap.mode.value = TonemappingMode.ACES;

            EditorUtility.SetDirty(profile);
            return profile;
        }

        private static T GetOrAdd<T>(VolumeProfile profile) where T : VolumeComponent
        {
            if (profile.TryGet<T>(out var existing) && existing != null)
                return existing;
            var comp = profile.Add<T>(overrides: true);
            comp.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy;
            AssetDatabase.AddObjectToAsset(comp, profile);
            EditorUtility.SetDirty(profile);
            return comp;
        }

        private static void EnsureFolder(string assetPath)
        {
            string fullPath = Path.GetFullPath(assetPath);
            if (!Directory.Exists(fullPath))
                Directory.CreateDirectory(fullPath);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }
    }
}
