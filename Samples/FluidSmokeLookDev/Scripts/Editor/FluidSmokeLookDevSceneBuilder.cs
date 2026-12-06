using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Samples.FluidSmokeLookDev.Editor
{
    /// <summary>
    /// Builds the VividRP Real-Time Interactive Fluid Smoke &amp; UE 5.7.4 HeterogeneousVolumes LookDev scene:
    ///   - Station 1 (Left-Center): Hero white/gray interactive smoke plume with a sweeping metallic sphere
    ///     collider (obstacle deflection + trailing vortex wake) and foreground depth-occlusion reference pillar.
    ///   - Station 2 (Right-Center): Dark charcoal soot plume with temperature-driven HDR ember emission
    ///     and an internal warm punctual light demonstrating local light inscattering.
    /// </summary>
    public static class FluidSmokeLookDevSceneBuilder
    {
        private const string PackageRoot = "Packages/com.vivid.render-pipelines/Samples/FluidSmokeLookDev";
        private const string MaterialsRoot = PackageRoot + "/Materials";
        private const string ScenePath = PackageRoot + "/FluidSmokeLookDev.unity";

        [MenuItem("VividRP/Fluid Smoke/Build FluidSmokeLookDev Scene")]
        public static void BuildLookDevScene()
        {
            EnsureFolder(PackageRoot);
            EnsureFolder(MaterialsRoot);

            var standardShader = Shader.Find("VividRP/Material/StandardLitSlab");
            if (standardShader == null)
            {
                Debug.LogError("[FluidSmokeLookDev] Missing required shader 'VividRP/Material/StandardLitSlab'.");
                return;
            }

            var matFloor = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FluidSmokeStudio_Floor.mat", standardShader,
                new Color(0.11f, 0.125f, 0.15f, 1.0f), metallic: 0.05f, smoothness: 0.28f);
            var matWall = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FluidSmokeStudio_Wall.mat", standardShader,
                new Color(0.065f, 0.075f, 0.095f, 1.0f), metallic: 0.0f, smoothness: 0.14f);
            var matPlinth = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FluidSmokeStudio_Plinth.mat", standardShader,
                new Color(0.18f, 0.20f, 0.24f, 1.0f), metallic: 0.15f, smoothness: 0.38f);
            var matPillar = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FluidSmokeStudio_Pillar.mat", standardShader,
                new Color(0.22f, 0.25f, 0.30f, 1.0f), metallic: 0.20f, smoothness: 0.42f);
            var matAgitator = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FluidSmokeStudio_Agitator.mat", standardShader,
                new Color(0.88f, 0.42f, 0.16f, 1.0f), metallic: 0.72f, smoothness: 0.78f);
            var matBrazier = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FluidSmokeStudio_Brazier.mat", standardShader,
                new Color(0.14f, 0.11f, 0.10f, 1.0f), metallic: 0.60f, smoothness: 0.45f);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // 1. Camera
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.position = new Vector3(0.35f, 3.15f, -9.8f);
            camGo.transform.LookAt(new Vector3(0.40f, 2.75f, 0.0f), Vector3.up);
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 42.0f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 200.0f;
            cam.allowHDR = true;
            cam.clearFlags = CameraClearFlags.Skybox;
            camGo.AddComponent<VividAdditionalCameraData>();

            // 2. UE 5.7.4 Environment Rig + Studio Lighting
            var envRoot = new GameObject("Environment");
            var skyAtmosGo = new GameObject("Sky Atmosphere");
            skyAtmosGo.transform.SetParent(envRoot.transform, false);
            skyAtmosGo.AddComponent<VividSkyAtmosphere>();

            var skyLightGo = new GameObject("Sky Light");
            skyLightGo.transform.SetParent(envRoot.transform, false);
            var skyLight = skyLightGo.AddComponent<VividSkyLight>();
            skyLight.sourceType = VividSkyLightSourceType.CapturedScene;
            skyLight.intensity = 0.85f;
            skyLight.volumetricScatteringIntensity = 1.0f;
            skyLight.realTimeCapture = true;

            var fogGo = new GameObject("Exponential Height Fog");
            fogGo.transform.SetParent(envRoot.transform, false);
            var heightFog = fogGo.AddComponent<VividExponentialHeightFog>();
            heightFog.fogDensity = 0.004f;
            heightFog.enableVolumetricFog = true;
            heightFog.volumetricFogViewDistanceMeters = 60.0f;

            var windGo = new GameObject("Global Wind (Gentle Cross-Breeze)");
            windGo.transform.SetParent(envRoot.transform, false);
            windGo.transform.position = new Vector3(0.0f, 3.0f, 0.0f);
            windGo.transform.rotation = Quaternion.Euler(0.0f, 90.0f, 0.0f); // +X breeze
            var globalWind = windGo.AddComponent<VividGlobalWind>();
            globalWind.windSpeed = 0.85f;
            globalWind.gustStrength = 0.55f;
            globalWind.gustFrequency = 0.25f;
            globalWind.gustSpatialScale = 14.0f;
            globalWind.turbulenceStrength = 0.35f;
            globalWind.turbulenceFrequency = 0.45f;
            globalWind.turbulenceScale = 4.0f;
            globalWind.enableDynamicClipmap = true;
            globalWind.enableGlobalSdfDeflection = true;

            var vortexGo = new GameObject("Local Vortex Wind Zone (Toggle On to Swirl)");
            vortexGo.transform.SetParent(envRoot.transform, false);
            vortexGo.transform.position = new Vector3(-2.0f, 3.2f, 0.0f);
            var vortex = vortexGo.AddComponent<VividLocalWindZone>();
            vortex.mode = VividLocalWindMode.Vortex;
            vortex.shape = VividLocalWindShape.Sphere;
            vortex.radius = 2.6f;
            vortex.edgeFalloff = 0.45f;
            vortex.strength = 4.5f;
            vortex.vortexInwardPull = 1.2f;
            vortex.vortexUpdraft = 1.0f;
            vortex.turbulence = 0.4f;
            vortexGo.SetActive(false);

            var sunGo = new GameObject("Directional Sun Key");
            sunGo.transform.SetParent(envRoot.transform, false);
            sunGo.transform.rotation = Quaternion.Euler(36.0f, -44.0f, 0.0f);
            var sunLight = sunGo.AddComponent<Light>();
            sunLight.type = LightType.Directional;
            sunLight.color = new Color(1.0f, 0.94f, 0.84f);
            sunLight.intensity = 4.2f;
            sunLight.shadows = LightShadows.Soft;

            var rimLightGo = new GameObject("Cool Rim Point Light");
            rimLightGo.transform.SetParent(envRoot.transform, false);
            rimLightGo.transform.position = new Vector3(-5.8f, 4.6f, 2.5f);
            var rimLight = rimLightGo.AddComponent<Light>();
            rimLight.type = LightType.Point;
            rimLight.color = new Color(0.55f, 0.78f, 1.0f);
            rimLight.intensity = 22.0f;
            rimLight.range = 14.0f;
            rimLight.shadows = LightShadows.None;

            // 3. Studio Architecture (floor, backdrop wall, plinths, foreground depth pillar)
            var studioRoot = new GameObject("Studio Architecture");
            CreateBox("Studio Floor", studioRoot.transform, new Vector3(0.0f, -0.25f, 0.0f), new Vector3(26.0f, 0.5f, 22.0f), matFloor);
            CreateBox("Backdrop Wall", studioRoot.transform, new Vector3(0.0f, 5.5f, 5.8f), new Vector3(26.0f, 11.5f, 0.5f), matWall);
            CreateBox("Left Wing Wall", studioRoot.transform, new Vector3(-11.5f, 5.5f, 0.0f), new Vector3(0.5f, 11.5f, 14.0f), matWall);
            CreateBox("Right Wing Wall", studioRoot.transform, new Vector3(11.5f, 5.5f, 0.0f), new Vector3(0.5f, 11.5f, 14.0f), matWall);

            // Foreground depth-occlusion reference pillar (to inspect crisp Reversed-Z intersection with smoke)
            CreateCylinder("Foreground Depth Pillar", studioRoot.transform, new Vector3(-4.1f, 2.2f, -2.2f), new Vector3(0.55f, 2.2f, 0.55f), matPillar);

            // 4. Station 1: Hero Interactive White/Gray Smoke Plume + Sweeping Agitator Sphere
            var station1 = new GameObject("Station 01 - Hero Interactive Smoke");
            CreateCylinder("Nozzle Plinth", station1.transform, new Vector3(-2.0f, 0.30f, 0.0f), new Vector3(1.5f, 0.30f, 1.5f), matPlinth);

            var vol1Go = new GameObject("Fluid Smoke Volume (Hero)");
            vol1Go.transform.SetParent(station1.transform, false);
            vol1Go.transform.position = new Vector3(-2.0f, 3.40f, 0.0f);
            var vol1 = vol1Go.AddComponent<VividFluidSmokeVolume>();
            vol1.boundsSize = new Vector3(5.6f, 6.4f, 5.6f);
            vol1.gridResolution = new Vector3Int(64, 72, 64);
            vol1.velocityResolutionScale = VividFluidVelocityResolutionScale.Half;
            vol1.openBoundaries = VividFluidBoundaryMask.OpenSidesAndTop;
            vol1.simulateInEditMode = true;
            vol1.fixedDeltaTime = 1.0f / 60.0f;
            vol1.maxSubsteps = 2;
            vol1.advectionMethod = VividFluidAdvectionMethod.MacCormack;
            vol1.buoyancy = 1.65f;
            vol1.densityDissipation = 0.22f;
            vol1.temperatureDissipation = 0.55f;
            vol1.velocityDissipation = 0.06f;
            vol1.vorticityStrength = 2.4f;
            vol1.pressureIterations = 20;
            vol1.enableGlobalSdfCollision = true;
            vol1.windInfluence = 1.0f;
            vol1.ambientWindVelocity = Vector3.zero;
            vol1.windTurbulenceAmplitude = 0.15f;
            vol1.windTurbulenceFrequency = 0.35f;
            vol1.smokeAlbedo = new Color(0.88f, 0.90f, 0.93f, 1.0f);
            vol1.extinctionScale = 3.8f;
            vol1.scatteringPhaseG = 0.25f;
            vol1.indirectInscatteringFactor = 1.15f;
            vol1.lightingCacheResolution = new Vector3Int(32, 36, 32);
            vol1.stepFactor = 1.0f;
            vol1.shadowStepFactor = 1.8f;
            vol1.maxStepCount = 256;
            vol1.downsampleFactor = VividHvDownsampleFactor.Half;
            vol1.upsampleMode = VividHvUpsampleMode.Bilinear;
            vol1.filterMode = VividHvFilterMode.Bilateral;
            vol1.jitter = true;
            vol1.useExistenceMask = true;

            var emit1Go = new GameObject("Smoke Emitter (Nozzle)");
            emit1Go.transform.SetParent(station1.transform, false);
            emit1Go.transform.position = new Vector3(-2.0f, 0.95f, 0.0f);
            var emit1 = emit1Go.AddComponent<VividFluidSmokeEmitter>();
            emit1.targetVolume = vol1;
            emit1.shape = VividFluidPrimitiveShape.Sphere;
            emit1.radius = 0.55f;
            emit1.edgeSoftness = 0.40f;
            emit1.densityRate = 7.5f;
            emit1.temperature = 2.8f;
            emit1.localInitialVelocity = new Vector3(0.0f, 1.6f, 0.0f);
            emit1.noiseAmplitude = 0.65f;
            emit1.noiseFrequency = 2.1f;

            var agitatorGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            agitatorGo.name = "Interactive Collider Sphere (Drag or Auto-Sweep)";
            agitatorGo.transform.SetParent(station1.transform, false);
            agitatorGo.transform.position = new Vector3(-2.0f, 2.65f, 0.0f);
            agitatorGo.transform.localScale = Vector3.one * 0.92f;
            agitatorGo.GetComponent<MeshRenderer>().sharedMaterial = matAgitator;

            var col1 = agitatorGo.AddComponent<VividFluidSmokeCollider>();
            col1.targetVolume = vol1;
            col1.shape = VividFluidPrimitiveShape.Sphere;
            col1.radius = 0.50f;
            col1.paddingMeters = 0.26f;
            col1.isSolid = true;
            col1.velocityScale = 1.85f;
            col1.dragStrength = 1.0f;

            var mover = agitatorGo.AddComponent<FluidSmokeLookDevAgitator>();
            mover.autoMove = true;
            mover.animateInEditMode = true;
            mover.centerPosition = new Vector3(-2.0f, 2.65f, 0.0f);
            mover.amplitude = new Vector3(1.55f, 0.25f, 0.35f);
            mover.angularSpeed = 1.65f;

            // 5. Station 2: Hot Ember / Dark Soot Chimney + Warm Local Point Light
            var station2 = new GameObject("Station 02 - Hot Ember & Soot Plume");
            CreateCylinder("Brazier Plinth", station2.transform, new Vector3(2.8f, 0.32f, 0.0f), new Vector3(1.4f, 0.32f, 1.4f), matBrazier);

            var vol2Go = new GameObject("Fluid Smoke Volume (Ember Soot)");
            vol2Go.transform.SetParent(station2.transform, false);
            vol2Go.transform.position = new Vector3(2.8f, 3.25f, 0.0f);
            var vol2 = vol2Go.AddComponent<VividFluidSmokeVolume>();
            vol2.boundsSize = new Vector3(4.8f, 6.0f, 4.8f);
            vol2.gridResolution = new Vector3Int(56, 64, 56);
            vol2.velocityResolutionScale = VividFluidVelocityResolutionScale.Half;
            vol2.openBoundaries = VividFluidBoundaryMask.OpenSidesAndTop;
            vol2.simulateInEditMode = true;
            vol2.fixedDeltaTime = 1.0f / 60.0f;
            vol2.maxSubsteps = 2;
            vol2.advectionMethod = VividFluidAdvectionMethod.MacCormack;
            vol2.buoyancy = 2.15f;
            vol2.densityDissipation = 0.26f;
            vol2.temperatureDissipation = 0.95f;
            vol2.velocityDissipation = 0.07f;
            vol2.vorticityStrength = 2.8f;
            vol2.pressureIterations = 20;
            vol2.enableGlobalSdfCollision = true;
            vol2.windInfluence = 0.85f;
            vol2.ambientWindVelocity = Vector3.zero;
            vol2.windTurbulenceAmplitude = 0.20f;
            vol2.windTurbulenceFrequency = 0.45f;
            vol2.smokeAlbedo = new Color(0.28f, 0.27f, 0.27f, 1.0f);
            vol2.extinctionScale = 4.6f;
            vol2.scatteringPhaseG = 0.15f;
            vol2.emissionColor = new Color(5.5f, 1.45f, 0.20f, 1.0f);
            vol2.emissionTemperatureThreshold = 1.45f;
            vol2.emissionTemperatureScale = 1.65f;
            vol2.indirectInscatteringFactor = 1.0f;
            vol2.lightingCacheResolution = new Vector3Int(32, 36, 32);
            vol2.stepFactor = 1.0f;
            vol2.shadowStepFactor = 1.8f;
            vol2.maxStepCount = 256;
            vol2.downsampleFactor = VividHvDownsampleFactor.Half;
            vol2.upsampleMode = VividHvUpsampleMode.Bilinear;
            vol2.filterMode = VividHvFilterMode.Bilateral;
            vol2.jitter = true;
            vol2.useExistenceMask = true;

            var emit2Go = new GameObject("Ember Emitter (Brazier)");
            emit2Go.transform.SetParent(station2.transform, false);
            emit2Go.transform.position = new Vector3(2.8f, 0.85f, 0.0f);
            var emit2 = emit2Go.AddComponent<VividFluidSmokeEmitter>();
            emit2.targetVolume = vol2;
            emit2.shape = VividFluidPrimitiveShape.Sphere;
            emit2.radius = 0.52f;
            emit2.edgeSoftness = 0.45f;
            emit2.densityRate = 8.5f;
            emit2.temperature = 4.2f;
            emit2.localInitialVelocity = new Vector3(0.0f, 1.75f, 0.0f);
            emit2.noiseAmplitude = 0.75f;
            emit2.noiseFrequency = 2.6f;

            var emberLightGo = new GameObject("Ember Point Light");
            emberLightGo.transform.SetParent(station2.transform, false);
            emberLightGo.transform.position = new Vector3(2.8f, 1.35f, -0.45f);
            var emberLight = emberLightGo.AddComponent<Light>();
            emberLight.type = LightType.Point;
            emberLight.color = new Color(1.0f, 0.48f, 0.12f);
            emberLight.intensity = 28.0f;
            emberLight.range = 8.0f;
            emberLight.shadows = LightShadows.None;

            AssetDatabase.SaveAssets();
            EditorSceneManager.SaveScene(scene, ScenePath);
            Selection.activeGameObject = agitatorGo;

            // Frame SceneView cleanly to match Main Camera
            var sv = SceneView.lastActiveSceneView;
            if (sv != null)
            {
                sv.LookAtDirect(new Vector3(0.40f, 2.75f, 0.0f), camGo.transform.rotation, 9.8f);
                sv.Repaint();
            }

            Debug.Log($"[FluidSmokeLookDev] Built and saved LookDev scene at '{ScenePath}'.");
        }

        private static GameObject CreateBox(string name, Transform parent, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.localScale = scale;
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
            go.isStatic = true;
            return go;
        }

        private static GameObject CreateCylinder(string name, Transform parent, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.localScale = scale;
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
            go.isStatic = true;
            return go;
        }

        private static Material CreateOrUpdateLitMaterial(string path, Shader shader, Color baseColor, float metallic, float smoothness)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
            }

            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseColor);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void EnsureFolder(string assetPath)
        {
            if (AssetDatabase.IsValidFolder(assetPath))
                return;

            var parent = System.IO.Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            var leaf = System.IO.Path.GetFileName(assetPath);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
                EnsureFolder(parent);
            if (!string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(leaf))
                AssetDatabase.CreateFolder(parent, leaf);
        }
    }
}
