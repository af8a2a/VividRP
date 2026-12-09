using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Samples.WaterLookDev.Editor
{
    /// <summary>
    /// Builds a self-contained Real Ocean LookDev scene (<c>OceanLookDevDemo.unity</c>):
    ///   - Camera-centered watertight Nested Ocean Geometry Clipmap (<see cref="VividOceanClipmapSurface"/>,
    ///     extending seamlessly out to a 12 km horizon in 1 draw call)
    ///   - Forward physically-based <c>VividRP/Material/Water/Ocean</c> material (multi-band choppy swells,
    ///     Specular AA, dual-lobe Sun Glint, backlit Wave-Crest SSS, 3-layer foam, Deep <-> Coastal transition)
    ///   - Sculpted coastal volcanic reef island & sea stacks dipping smoothly from +9m cliffs down through
    ///     turquoise shallow reefs into -18m open ocean
    ///   - UE5-grade <see cref="VividSkyAtmosphere"/> + <see cref="VividGlobalWind"/> + one-click Noon / Sunset presets
    /// </summary>
    public static class OceanLookDevDemoBuilder
    {
        private const string OceanRoot = "Packages/com.vivid.render-pipelines/Samples/WaterLookDev/Ocean";
        private const string IslandMeshPath = OceanRoot + "/CoastalReefIsland_Mesh.asset";
        private const string SeaStackMeshPath = OceanRoot + "/CoastalBasaltSpire_Mesh.asset";
        private const string VesselHullMeshPath = OceanRoot + "/CoastalVesselHull_Mesh.asset";
        private const string RockMatPath = OceanRoot + "/CoastalCliff_Basalt.mat";
        private const string SandMatPath = OceanRoot + "/CoastalShoal_Sand.mat";
        private const string BeaconMatPath = OceanRoot + "/CoastalBeacon_Crimson.mat";
        private const string VesselHullMatPath = OceanRoot + "/CoastalVessel_HullNavy.mat";
        private const string VesselCabinMatPath = OceanRoot + "/CoastalVessel_CabinWhite.mat";
        private const string OceanMatPath = OceanRoot + "/Ocean_OpenSea.mat";
        private const string VolumeProfilePath = OceanRoot + "/OceanLookDev_Volume.asset";
        private const string ScenePath = OceanRoot + "/OceanLookDevDemo.unity";

        [MenuItem("VividRP/Water/Build Real Ocean LookDev Demo")]
        public static void BuildDemoScene()
        {
            EnsureFolder(OceanRoot);

            Shader standardShader = Shader.Find("VividRP/Material/StandardLitSlab");
            Shader oceanShader = Shader.Find("VividRP/Material/Water/Ocean");
            if (standardShader == null || oceanShader == null)
            {
                Debug.LogError("[OceanLookDev] Missing required shaders StandardLitSlab / Water/Ocean.");
                return;
            }

            Mesh islandMesh = CreateOrUpdateCoastalIslandMesh(IslandMeshPath);
            Mesh seaStackMesh = CreateOrUpdateBasaltSpireMesh(SeaStackMeshPath);
            Mesh vesselHullMesh = CreateOrUpdateVesselHullMesh(VesselHullMeshPath);
            Material matRock = CreateOrUpdateLitMaterial(
                RockMatPath, standardShader, new Color(0.24f, 0.23f, 0.22f, 1.0f), metallic: 0.0f, smoothness: 0.24f);
            Material matSand = CreateOrUpdateLitMaterial(
                SandMatPath, standardShader, new Color(0.68f, 0.62f, 0.50f, 1.0f), metallic: 0.0f, smoothness: 0.20f);
            Material matBeacon = CreateOrUpdateLitMaterial(
                BeaconMatPath, standardShader, new Color(0.82f, 0.16f, 0.12f, 1.0f), metallic: 0.06f, smoothness: 0.52f);
            Material matVesselHull = CreateOrUpdateLitMaterial(
                VesselHullMatPath, standardShader, new Color(0.14f, 0.21f, 0.30f, 1.0f), metallic: 0.10f, smoothness: 0.55f);
            Material matVesselCabin = CreateOrUpdateLitMaterial(
                VesselCabinMatPath, standardShader, new Color(0.88f, 0.89f, 0.90f, 1.0f), metallic: 0.04f, smoothness: 0.48f);
            Material matOcean = CreateOrUpdateOceanMaterial(OceanMatPath, oceanShader);
            VolumeProfile volumeProfile = CreateOrUpdateVolumeProfile(VolumeProfilePath);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("OceanLookDev_Root");

            // 1. Coastal Volcanic Island & Shallow Reef Shelf dipping cleanly into deep open ocean
            var env = new GameObject("CoastalReefEnvironment");
            env.transform.SetParent(root.transform, false);

            var islandGo = new GameObject("CoastalReefIsland");
            islandGo.transform.SetParent(env.transform, false);
            islandGo.transform.position = new Vector3(-24.0f, 0.0f, 36.0f);
            islandGo.AddComponent<MeshFilter>().sharedMesh = islandMesh;
            islandGo.AddComponent<MeshRenderer>().sharedMaterial = matSand;
            var islandSpray = islandGo.AddComponent<VividOceanSprayEmitter>();
            islandSpray.kind = VividOceanSprayEmitterKind.ReefCrash;
            islandSpray.radius = 10.9f;
            islandSpray.intensity = 1.45f;
            islandSpray.surfaceYOffset = 0.0f;

            // Sculpted basalt sea stacks & coastal cliff spires (showcase SSR, shoreline surf, shoaling & crashing reef spray)
            CreateSeaStack(env.transform, "SeaStack_MainCliff", seaStackMesh, new Vector3(-24.0f, 3.2f, 38.0f), new Vector3(10.5f, 11.5f, 9.2f), 12.0f, matRock, addReefSpray: false);
            CreateSeaStack(env.transform, "SeaStack_OutcropWest", seaStackMesh, new Vector3(-11.5f, 0.9f, 24.5f), new Vector3(4.2f, 5.2f, 3.8f), 64.0f, matRock, addReefSpray: true, sprayRadius: 3.6f, sprayIntensity: 1.15f);
            CreateSeaStack(env.transform, "SeaStack_ReefSpireEast", seaStackMesh, new Vector3(16.5f, 1.2f, 44.0f), new Vector3(5.8f, 7.6f, 5.2f), 135.0f, matRock, addReefSpray: true, sprayRadius: 4.5f, sprayIntensity: 1.20f);
            CreateSeaStack(env.transform, "SeaStack_FarArch", seaStackMesh, new Vector3(42.0f, 3.5f, 95.0f), new Vector3(15.5f, 15.0f, 12.5f), 218.0f, matRock);

            // Coastal red shrine beacon on the west outcrop (strong warm color cue for SSR & wave refraction)
            var beaconGo = new GameObject("CoastalBeacon");
            beaconGo.transform.SetParent(env.transform, false);
            beaconGo.transform.position = new Vector3(-11.5f, 3.3f, 24.5f);
            CreateBox(beaconGo.transform, "Tower", new Vector3(0.0f, 1.6f, 0.0f), new Vector3(0.95f, 3.2f, 0.95f), matBeacon);
            CreateBox(beaconGo.transform, "Roof", new Vector3(0.0f, 3.4f, 0.0f), new Vector3(1.85f, 0.28f, 1.85f), matRock);

            // 2. Camera-Centered Nested Ocean Geometry Clipmap (12 km horizon, single draw call, 0 B GC)
            var oceanGo = new GameObject("OceanClipmapSurface");
            oceanGo.transform.SetParent(root.transform, false);
            var oceanSurface = oceanGo.AddComponent<VividOceanClipmapSurface>();
            oceanSurface.seaLevelY = 0.0f;
            oceanSurface.ringResolution = 48;
            oceanSurface.baseCellSize = 0.50f;
            oceanSurface.ringCount = 7;
            oceanSurface.horizonRadiusMeters = 6000.0f;
            oceanSurface.followActiveCamera = true;
            oceanSurface.snapStepMultiplier = 4;

            var oceanMr = oceanGo.GetComponent<MeshRenderer>();
            oceanMr.sharedMaterial = matOcean;
            oceanMr.shadowCastingMode = ShadowCastingMode.Off;
            oceanMr.receiveShadows = true;
            oceanSurface.RebuildMeshIfNeeded(force: true);

            // 2b. Phase 2 GPU Compute Multi-Cascade Stockham FFT Ocean Spectrum (JONSWAP/TMA, 4x 256x256)
            var oceanFft = oceanGo.AddComponent<VividOceanSpectrumSettings>();
            oceanFft.enableFftSimulation = true;
            oceanFft.resolution = VividOceanFftResolution.Res256;
            oceanFft.cascadeCount = 4;
            oceanFft.cascadePatchSizes = new Vector4(250.0f, 67.0f, 17.0f, 4.7f);
            oceanFft.windSpeed = 12.0f;
            oceanFft.windDirectionDegrees = 31.0f;
            oceanFft.coupleWithGlobalWind = true;
            oceanFft.globalWindCoupling = 0.75f;
            oceanFft.fetchKilometers = 180.0f;
            oceanFft.waterDepthMeters = 45.0f;
            oceanFft.swell = 0.45f;
            oceanFft.spreadBlend = 0.74f;
            oceanFft.amplitudeScale = 1.0f;
            oceanFft.choppiness = 1.15f;
            oceanFft.timeScale = 1.0f;
            oceanFft.foamBias = 0.36f;
            oceanFft.foamDecayRate = 0.85f;
            oceanFft.foamScale = 1.05f;
            oceanFft.sprayCrestJacobianThreshold = 0.40f;
            oceanFft.enableBuoyancyReadback = true;
            oceanFft.enableUnderwaterOptics = true;
            oceanFft.seaLevelY = 0.0f;

            // 2c. Phase 3 Coastal Patrol Vessel (AsyncGPUReadback Buoyancy + Sliding ShallowWater V-Wake Domain)
            var vesselGo = CreateCoastalVessel(
                root.transform,
                vesselHullMesh,
                matVesselHull,
                matVesselCabin,
                matBeacon,
                matOcean);

            var wakeDomainGo = new GameObject("OceanVesselWakeDomain");
            wakeDomainGo.transform.SetParent(root.transform, false);
            wakeDomainGo.transform.position = new Vector3(0.0f, 0.0f, 0.0f);
            var wakeDomain = wakeDomainGo.AddComponent<VividShallowWaterDomain>();
            wakeDomain.priority = 20;
            wakeDomain.followMode = VividShallowWaterFollowMode.FollowTarget;
            wakeDomain.followTarget = vesselGo.transform;
            wakeDomain.domainSizeMeters = 44.0f;
            wakeDomain.resolution = VividShallowWaterResolution.Res512;
            wakeDomain.waterSurfaceYOffset = 0.0f;
            wakeDomain.waveSpeed = 2.65f;
            wakeDomain.waveDamping = 0.36f;
            wakeDomain.foamDecayRate = 0.42f;
            wakeDomain.substeps = 2;
            wakeDomain.absorbingBorderFraction = 0.10f;
            wakeDomain.maxWaveHeight = 0.28f;
            wakeDomain.outputHeightScale = 1.15f;
            wakeDomain.outputNormalScale = 1.95f;
            wakeDomain.outputFoamScale = 0.88f;
            wakeDomain.enableGlobalSdfObstacles = true;
            wakeDomain.sdfProbeHeightOffset = 0.08f;

            // 3. Physical SkyAtmosphere + Global Volume (Rayleigh/Mie horizon blending!)
            var atmosGo = new GameObject("OceanSkyAtmosphere");
            atmosGo.transform.SetParent(root.transform, false);
            atmosGo.AddComponent<VividSkyAtmosphere>();

            var volGo = new GameObject("GlobalVolume");
            volGo.transform.SetParent(root.transform, false);
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.priority = 10.0f;
            vol.sharedProfile = volumeProfile;

            // 4. Directional Ocean Sun (default: crisp High Noon; switchable via menu/script to Golden Sunset)
            var sunGo = new GameObject("OceanSun_Directional");
            sunGo.transform.SetParent(root.transform, false);
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.shadows = LightShadows.Soft;
            sunGo.AddComponent<VividAdditionalLightData>();
            ApplyNoonLighting(sun, volumeProfile);

            // 5. Unified VividWindSystem Trade Breeze driving ocean swell direction & capillary chop
            var windGo = new GameObject("OceanTradeWind");
            windGo.transform.SetParent(root.transform, false);
            windGo.transform.rotation = Quaternion.LookRotation(new Vector3(0.86f, 0.0f, 0.51f).normalized, Vector3.up);
            var gWind = windGo.AddComponent<VividGlobalWind>();
            gWind.priority = 10;
            gWind.windSpeed = 7.5f;
            gWind.gustStrength = 2.2f;
            gWind.gustFrequency = 0.16f;
            gWind.turbulenceStrength = 0.8f;
            gWind.enableDynamicClipmap = true;

            // 6. LookDev Camera framing foreground swells -> coastal turquoise reef -> sea stacks -> 6 km atmospheric horizon
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(root.transform, false);
            camGo.transform.position = new Vector3(0.0f, 5.2f, -14.0f);
            camGo.transform.LookAt(new Vector3(-2.5f, 1.2f, 45.0f), Vector3.up);
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 46.0f;
            cam.nearClipPlane = 0.15f;
            cam.farClipPlane = 12000.0f;
            cam.backgroundColor = new Color(0.18f, 0.34f, 0.56f, 1.0f);
            camGo.AddComponent<VividAdditionalCameraData>();

            oceanSurface.SnapToCamera(camGo.transform.position);

            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log($"[OceanLookDev] Built Real Ocean LookDev Demo ({oceanSurface.VertexCount} verts, {oceanSurface.TriangleCount} tris, 12 km horizon) at {ScenePath}");
        }

        [MenuItem("VividRP/Water/Ocean Lighting Preset: High Noon")]
        public static void ApplyNoonPresetToActiveScene()
        {
            var sun = FindMainDirectionalLight();
            var vol = Object.FindAnyObjectByType<Volume>();
            if (sun != null)
                ApplyNoonLighting(sun, vol != null ? vol.sharedProfile : null);
        }

        [MenuItem("VividRP/Water/Ocean Lighting Preset: Golden Sunset")]
        public static void ApplySunsetPresetToActiveScene()
        {
            var sun = FindMainDirectionalLight();
            var vol = Object.FindAnyObjectByType<Volume>();
            if (sun != null)
                ApplySunsetLighting(sun, vol != null ? vol.sharedProfile : null);
        }

        [MenuItem("VividRP/Water/Ocean Camera Preset: Above-Water Horizon")]
        public static void ApplyAboveWaterCameraPreset()
        {
            Camera cam = Camera.main;
            if (cam == null) return;
            cam.transform.position = new Vector3(0.0f, 5.2f, -14.0f);
            cam.transform.LookAt(new Vector3(-2.5f, 1.2f, 45.0f), Vector3.up);
        }

        [MenuItem("VividRP/Water/Ocean Camera Preset: Half-Submerged Waterline")]
        public static void ApplyHalfSubmergedCameraPreset()
        {
            Camera cam = Camera.main;
            if (cam == null) return;
            // Right at the ocean surface facing the patrol vessel, coastal reef & bright sky so the live FFT wave crest splits the lens
            cam.transform.position = new Vector3(-3.0f, 0.06f, 2.5f);
            cam.transform.LookAt(new Vector3(-11.0f, -0.15f, 24.5f), Vector3.up);
        }

        [MenuItem("VividRP/Water/Ocean Camera Preset: Underwater Reef & Snell Window")]
        public static void ApplyUnderwaterSnellCameraPreset()
        {
            Camera cam = Camera.main;
            if (cam == null) return;
            // Submerged -3.8m beneath the coastal reef shelf, looking upward across the vessel keel & sandy shoal into Snell's Window & God Rays
            cam.transform.position = new Vector3(-6.5f, -3.6f, 12.0f);
            cam.transform.LookAt(new Vector3(-12.5f, 1.2f, 26.0f), Vector3.up);
        }

        public static void ApplyNoonLighting(Light sun, VolumeProfile profile)
        {
            if (sun == null) return;
            // Forward-right midday sun (36 deg elevation) for sparkling diamond sun glints, turquoise coastal reef & translucent wave-crest SSS
            sun.transform.rotation = Quaternion.Euler(36.0f, 152.0f, 0.0f);
            sun.color = new Color(1.0f, 0.96f, 0.90f, 1.0f);
            sun.intensity = 5.4f;

            if (profile != null && profile.TryGet<AutoExposure>(out var exp))
            {
                exp.exposureCompensation.value = 0.72f;
                EditorUtility.SetDirty(profile);
            }
        }

        public static void ApplySunsetLighting(Light sun, VolumeProfile profile)
        {
            if (sun == null) return;
            // Low backlit horizon sun (~8.5 deg elevation, facing camera!) for dramatic golden sun glitter & backlit emerald-gold wave crests
            sun.transform.rotation = Quaternion.Euler(8.5f, 174.0f, 0.0f);
            sun.color = new Color(1.0f, 0.58f, 0.28f, 1.0f);
            sun.intensity = 6.2f;

            if (profile != null && profile.TryGet<AutoExposure>(out var exp))
            {
                exp.exposureCompensation.value = 0.95f;
                EditorUtility.SetDirty(profile);
            }
        }

        private static Light FindMainDirectionalLight()
        {
            foreach (var l in Object.FindObjectsByType<Light>())
            {
                if (l.type == LightType.Directional)
                    return l;
            }
            return null;
        }

        private static void CreateSeaStack(
            Transform parent,
            string name,
            Mesh rockMesh,
            Vector3 pos,
            Vector3 scale,
            float yawDeg,
            Material mat,
            bool addReefSpray = false,
            float sprayRadius = 4.0f,
            float sprayIntensity = 1.0f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.localScale = scale;
            go.transform.rotation = Quaternion.Euler(3.0f, yawDeg, -2.5f);
            go.AddComponent<MeshFilter>().sharedMesh = rockMesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;

            if (addReefSpray)
            {
                var emitter = go.AddComponent<VividOceanSprayEmitter>();
                emitter.kind = VividOceanSprayEmitterKind.ReefCrash;
                emitter.radius = sprayRadius;
                emitter.intensity = sprayIntensity;
                emitter.surfaceYOffset = 0.0f;
            }
        }

        private static Mesh CreateOrUpdateBasaltSpireMesh(string assetPath)
        {
            const int radialSegs = 20;
            const int heightSegs = 12;

            var verts = new System.Collections.Generic.List<Vector3>();
            var uvs = new System.Collections.Generic.List<Vector2>();
            var tris = new System.Collections.Generic.List<int>();

            for (int y = 0; y <= heightSegs; y++)
            {
                float ty = (float)y / heightSegs;
                float h = Mathf.Lerp(-0.55f, 0.50f, ty);
                // Taper upward with craggy basalt shoulder
                float taper = Mathf.Lerp(0.68f, 0.28f, Mathf.Pow(ty, 1.25f));
                if (y == heightSegs) taper = 0.02f;

                for (int i = 0; i <= radialSegs; i++)
                {
                    float tx = (float)i / radialSegs;
                    float ang = tx * Mathf.PI * 2.0f;
                    float crag = 1.0f
                               + 0.22f * Mathf.Sin(ang * 3.0f + ty * 4.2f)
                               + 0.14f * Mathf.Cos(ang * 5.0f - ty * 6.5f)
                               + 0.08f * Mathf.Sin(ang * 7.0f + ty * 9.0f);
                    float rad = taper * crag;
                    float vx = Mathf.Cos(ang) * rad;
                    float vz = Mathf.Sin(ang) * rad;
                    float vy = h + 0.04f * Mathf.Sin(ang * 4.0f) * (1.0f - ty);
                    verts.Add(new Vector3(vx, vy, vz));
                    uvs.Add(new Vector2(tx * 3.0f, ty * 2.0f));
                }
            }

            int stride = radialSegs + 1;
            for (int y = 0; y < heightSegs; y++)
            {
                for (int i = 0; i < radialSegs; i++)
                {
                    int i0 = y * stride + i;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    tris.Add(i0); tris.Add(i2); tris.Add(i1);
                    tris.Add(i1); tris.Add(i2); tris.Add(i3);
                }
            }

            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            bool isNew = mesh == null;
            if (isNew) mesh = new Mesh();
            mesh.Clear();
            mesh.name = "CoastalBasaltSpire_Mesh";
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();

            if (isNew) AssetDatabase.CreateAsset(mesh, assetPath);
            else EditorUtility.SetDirty(mesh);
            return mesh;
        }

        private static void CreateBox(Transform parent, string name, Vector3 localPos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            Object.DestroyImmediate(go.GetComponent<Collider>());
        }

        private static Mesh CreateOrUpdateCoastalIslandMesh(string assetPath)
        {
            const int n = 80;
            const float size = 90.0f;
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

                    // Broad submerged sandy reef shelf gently rising to a coastal island mound, then plunging cleanly to -24m
                    float r = Mathf.Sqrt(wx * wx + wz * wz);
                    float islandCore = Mathf.Exp(-(r * r) / 175.0f) * 10.5f;
                    float reefShelf = Mathf.Exp(-(r * r) / 680.0f) * 19.5f;
                    float organicRidge = 1.05f * Mathf.Sin(wx * 0.16f) * Mathf.Cos(wz * 0.14f)
                                       + 0.42f * Mathf.Cos((wx - wz) * 0.30f);
                    float edgeDrop = Mathf.SmoothStep(0.0f, 1.0f, Mathf.Clamp01((r - 30.0f) / 14.0f));
                    float wy = Mathf.Lerp(-22.0f + reefShelf + islandCore + organicRidge * Mathf.Clamp01(1.0f - r / 36.0f), -24.0f, edgeDrop);

                    int idx = z * (n + 1) + x;
                    verts[idx] = new Vector3(wx, wy, wz);
                    uvs[idx] = new Vector2(tx * 12.0f, tz * 12.0f);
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

            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            bool isNew = mesh == null;
            if (isNew) mesh = new Mesh();
            mesh.Clear();
            mesh.name = "CoastalReefIsland_Mesh";
            mesh.indexFormat = verts.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();

            if (isNew) AssetDatabase.CreateAsset(mesh, assetPath);
            else EditorUtility.SetDirty(mesh);
            return mesh;
        }

        private static Material CreateOrUpdateLitMaterial(
            string assetPath, Shader shader, Color baseColor, float metallic, float smoothness)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            bool isNew = mat == null;
            if (isNew) mat = new Material(shader);
            else mat.shader = shader;

            mat.SetColor("_BaseColor", baseColor);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);

            if (isNew) AssetDatabase.CreateAsset(mat, assetPath);
            else EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateOceanMaterial(string assetPath, Shader oceanShader)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            bool isNew = mat == null;
            if (isNew) mat = new Material(oceanShader);
            else mat.shader = oceanShader;

            mat.SetFloat("_WaveHeightScale", 0.92f);
            mat.SetFloat("_WaveChoppiness", 0.85f);
            mat.SetFloat("_WaveSpeed", 1.0f);
            mat.SetVector("_WindDirection", new Vector4(0.86f, 0.0f, 0.51f, 0.0f));
            mat.SetFloat("_WindCoupling", 0.75f);
            mat.SetFloat("_CapillaryScale", 2.9f);
            mat.SetFloat("_CapillarySpeed", 1.15f);
            mat.SetFloat("_CapillaryStrength", 0.15f);

            mat.SetColor("_DeepScatterColor", new Color(0.007f, 0.044f, 0.095f, 1.0f));
            mat.SetColor("_ShallowColor", new Color(0.68f, 0.95f, 0.90f, 1.0f));
            mat.SetColor("_AbsorptionColor", new Color(0.025f, 0.28f, 0.34f, 1.0f));
            mat.SetFloat("_AbsorptionDepth", 2.8f);
            mat.SetFloat("_ShallowTransitionDepth", 5.8f);
            mat.SetFloat("_Turbidity", 0.10f);
            mat.SetFloat("_WaterIOR", 1.333f);
            mat.SetFloat("_EdgeFadeDepth", 0.14f);
            mat.SetFloat("_WetShoreDarkening", 0.35f);

            mat.SetColor("_ScatterColor", new Color(0.014f, 0.24f, 0.30f, 1.0f));
            mat.SetColor("_CrestScatterColor", new Color(0.055f, 0.62f, 0.48f, 1.0f));
            mat.SetFloat("_ScatterStrength", 1.15f);
            mat.SetFloat("_ScatterDistortion", 0.42f);
            mat.SetFloat("_ScatterPower", 4.2f);

            mat.SetFloat("_Smoothness", 0.970f);
            mat.SetFloat("_SpecularAAStrength", 0.68f);
            mat.SetFloat("_GlitterStrength", 0.26f);
            mat.SetFloat("_GlitterRoughness", 0.18f);
            mat.SetFloat("_ReflectionIntensity", 1.05f);
            mat.SetFloat("_SSRStrength", 0.75f);
            mat.SetFloat("_SSRMaxDistance", 28.0f);
            mat.SetFloat("_SSRThickness", 0.42f);
            mat.SetFloat("_HorizonRoughness", 0.14f);

            mat.SetFloat("_RefractionStrength", 0.95f);
            mat.SetFloat("_CausticsStrength", 0.45f);
            mat.SetFloat("_CausticsScale", 1.65f);
            mat.SetFloat("_CausticsSpeed", 0.85f);
            mat.SetFloat("_CausticsDepthFade", 3.4f);

            mat.SetColor("_FoamColor", new Color(0.92f, 0.96f, 0.98f, 1.0f));
            mat.SetFloat("_FoamScale", 1.65f);
            mat.SetFloat("_WhitecapThreshold", 0.38f);
            mat.SetFloat("_WhitecapIntensity", 0.85f);
            mat.SetFloat("_WindStreakIntensity", 0.30f);
            mat.SetFloat("_ShoreSurfDepth", 1.15f);
            mat.SetFloat("_ShoreSurfSpeed", 1.85f);
            mat.SetFloat("_ShoreSurfIntensity", 0.78f);
            mat.SetFloat("_LocalWakeScale", 1.10f);
            mat.SetFloat("_DebugMode", 0.0f);

            if (isNew) AssetDatabase.CreateAsset(mat, assetPath);
            else EditorUtility.SetDirty(mat);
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
            exposure.exposureCompensation.value = 0.7f;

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

        private static GameObject CreateCoastalVessel(
            Transform parent,
            Mesh hullMesh,
            Material matHull,
            Material matCabin,
            Material matTrim,
            Material matOcean)
        {
            var vesselGo = new GameObject("CoastalPatrolVessel");
            vesselGo.transform.SetParent(parent, false);

            // Procedural tapered V-hull
            var hullGo = new GameObject("Hull");
            hullGo.transform.SetParent(vesselGo.transform, false);
            hullGo.AddComponent<MeshFilter>().sharedMesh = hullMesh;
            hullGo.AddComponent<MeshRenderer>().sharedMaterial = matHull;

            // Superstructure wheelhouse, accent stripe, and mast
            CreateBox(vesselGo.transform, "CabinLower", new Vector3(0.0f, 1.48f, -0.45f), new Vector3(1.95f, 1.15f, 3.15f), matCabin);
            CreateBox(vesselGo.transform, "CabinBridge", new Vector3(0.0f, 2.25f, -0.25f), new Vector3(1.65f, 0.72f, 2.15f), matCabin);
            CreateBox(vesselGo.transform, "BridgeVisor", new Vector3(0.0f, 2.28f, 0.84f), new Vector3(1.52f, 0.34f, 0.08f), matHull);
            CreateBox(vesselGo.transform, "DeckTrimStripe", new Vector3(0.0f, 1.18f, -0.45f), new Vector3(2.04f, 0.16f, 3.24f), matTrim);
            CreateBox(vesselGo.transform, "RadarMast", new Vector3(0.0f, 3.45f, -0.55f), new Vector3(0.14f, 1.85f, 0.14f), matCabin);
            CreateBox(vesselGo.transform, "MastCrossbar", new Vector3(0.0f, 3.95f, -0.55f), new Vector3(0.95f, 0.10f, 0.12f), matTrim);

            // Zero-GC multi-pontoon GPU FFT buoyancy + coastal cruise autopilot
            var buoyancy = vesselGo.AddComponent<VividOceanBuoyancyBody>();
            buoyancy.seaLevelY = 0.0f;
            buoyancy.oceanMaterial = matOcean;
            buoyancy.waveHeightScale = 0.92f;
            buoyancy.waveChoppinessScale = 0.85f;
            buoyancy.pontoonHalfLength = 3.55f;
            buoyancy.pontoonHalfBeam = 1.35f;
            buoyancy.draftOffsetY = -0.52f;
            buoyancy.heaveStiffness = 16.0f;
            buoyancy.heaveDamping = 4.6f;
            buoyancy.pitchRollResponsiveness = 5.2f;
            buoyancy.maxTiltDegrees = 24.0f;
            buoyancy.waveSurgeWeight = 0.08f;
            buoyancy.enableAutopilotCruise = true;
            buoyancy.cruiseCenterXZ = new Vector2(1.5f, 20.0f);
            buoyancy.cruiseRadiusX = 14.0f;
            buoyancy.cruiseRadiusZ = 10.5f;
            buoyancy.cruiseSpeed = 4.6f;
            buoyancy.initialOrbitAngleDegrees = 205.0f;
            buoyancy.turnBankDegrees = 4.5f;
            buoyancy.InitializeStateFromTransform();

            // Bow cutwater disturber (carves Kelvin V-wake chevrons across live FFT waves)
            var bowGo = new GameObject("BowWakeDisturber");
            bowGo.transform.SetParent(vesselGo.transform, false);
            bowGo.transform.localPosition = new Vector3(0.0f, 0.0f, 3.65f);
            var bowDist = bowGo.AddComponent<VividShallowWaterDisturber>();
            bowDist.mode = VividShallowWaterDisturberMode.MovingDisturber;
            bowDist.radius = 0.88f;
            bowDist.verticalContactRange = new Vector2(-5.0f, 5.0f);
            bowDist.minActivationSpeed = 0.08f;
            bowDist.displacementStrength = 0.55f;
            bowDist.wakeStrength = 3.8f;
            bowDist.foamStrength = 0.65f;
            bowDist.entrySplashStrength = 1.15f;

            // Stern prop-wash disturber (trails frothy white turbulent foam ribbon behind hull)
            var sternGo = new GameObject("SternPropWashDisturber");
            sternGo.transform.SetParent(vesselGo.transform, false);
            sternGo.transform.localPosition = new Vector3(0.0f, 0.0f, -3.55f);
            var sternDist = sternGo.AddComponent<VividShallowWaterDisturber>();
            sternDist.mode = VividShallowWaterDisturberMode.MovingDisturber;
            sternDist.radius = 1.05f;
            sternDist.verticalContactRange = new Vector2(-5.0f, 5.0f);
            sternDist.minActivationSpeed = 0.08f;
            sternDist.displacementStrength = 0.35f;
            sternDist.wakeStrength = 2.2f;
            sternDist.foamStrength = 0.95f;
            sternDist.entrySplashStrength = 0.75f;

            return vesselGo;
        }

        private static Mesh CreateOrUpdateVesselHullMesh(string assetPath)
        {
            const int lengthSegs = 16;
            const int profilePts = 6; // closed loop of 6 segments -> 7 vertices per ring
            int ringStride = profilePts + 1;

            var verts = new System.Collections.Generic.List<Vector3>();
            var uvs = new System.Collections.Generic.List<Vector2>();
            var tris = new System.Collections.Generic.List<int>();

            for (int iz = 0; iz <= lengthSegs; iz++)
            {
                float tz = (float)iz / lengthSegs;
                float z = Mathf.Lerp(-4.2f, 4.4f, tz);

                // Smooth coastal cutter beam & sheer profile
                float beamShape = tz < 0.48f
                    ? Mathf.Lerp(1.22f, 1.56f, Mathf.SmoothStep(0.0f, 1.0f, tz / 0.48f))
                    : 1.56f * Mathf.Pow(Mathf.Clamp01(1.0f - (tz - 0.48f) / 0.52f), 0.72f);
                float w = Mathf.Max(beamShape, 0.02f);

                float deckY = Mathf.Lerp(0.88f, 1.48f, Mathf.Pow(tz, 1.45f));
                float keelY = tz < 0.75f
                    ? Mathf.Lerp(-0.78f, -0.84f, Mathf.Sin(tz / 0.75f * Mathf.PI))
                    : Mathf.Lerp(-0.78f, 0.38f, Mathf.Pow((tz - 0.75f) / 0.25f, 1.4f));
                float chineY = Mathf.Lerp(keelY, deckY, 0.42f);

                Vector3[] ring =
                {
                    new Vector3(0.0f, keelY, z),
                    new Vector3(w * 0.74f, chineY, z),
                    new Vector3(w, deckY, z),
                    new Vector3(0.0f, deckY + 0.07f, z),
                    new Vector3(-w, deckY, z),
                    new Vector3(-w * 0.74f, chineY, z),
                    new Vector3(0.0f, keelY, z)
                };

                for (int ip = 0; ip <= profilePts; ip++)
                {
                    verts.Add(ring[ip]);
                    uvs.Add(new Vector2((float)ip / profilePts, tz * 2.0f));
                }
            }

            // Outward-facing side & deck triangles
            for (int iz = 0; iz < lengthSegs; iz++)
            {
                for (int ip = 0; ip < profilePts; ip++)
                {
                    int i0 = iz * ringStride + ip;
                    int i1 = i0 + 1;
                    int i2 = i0 + ringStride;
                    int i3 = i2 + 1;
                    tris.Add(i0); tris.Add(i1); tris.Add(i2);
                    tris.Add(i1); tris.Add(i3); tris.Add(i2);
                }
            }

            // Flat transom stern cap at iz = 0 facing -Z
            int sternCenterIdx = verts.Count;
            verts.Add(new Vector3(0.0f, 0.12f, -4.2f));
            uvs.Add(new Vector2(0.5f, 0.5f));
            for (int ip = 0; ip < profilePts; ip++)
            {
                tris.Add(sternCenterIdx);
                tris.Add(ip + 1);
                tris.Add(ip);
            }

            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            bool isNew = mesh == null;
            if (isNew) mesh = new Mesh();
            mesh.Clear();
            mesh.name = "CoastalVesselHull_Mesh";
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();

            if (isNew) AssetDatabase.CreateAsset(mesh, assetPath);
            else EditorUtility.SetDirty(mesh);
            return mesh;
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
