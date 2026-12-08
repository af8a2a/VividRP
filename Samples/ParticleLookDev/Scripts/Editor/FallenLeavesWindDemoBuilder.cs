using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.Particle;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Samples.ParticleLookDev.Editor
{
    /// <summary>
    /// Builds a self-contained AAA Fallen Leaves x VividWindSystem interaction demo scene:
    ///   - Procedural 3D cupped maple/broadleaf mesh (lying in XZ with +Y normal)
    ///   - Procedural veined autumn leaf albedo/alpha + tangent-space normal maps
    ///   - Double-sided Alpha-Clip ParticleLit material with warm backlit translucency & VSM shadows
    ///   - GPU Compute aerodynamic leaf emitters (Canopy Drift + Ground Carpet Lift-Off)
    ///   - VividGlobalWind (travelling gusts + 3D turbulence + L1 2-cascade clipmap) + Vortex Whirlwind Zone
    /// </summary>
    public static class FallenLeavesWindDemoBuilder
    {
        private const string DemoRoot = "Packages/com.vivid.render-pipelines/Samples/ParticleLookDev/FallenLeaves";
        private const string MeshAssetPath = DemoRoot + "/AutumnLeaf_MapleMesh.asset";
        private const string AlbedoTexPath = DemoRoot + "/AutumnLeaf_AlbedoAlpha.png";
        private const string NormalTexPath = DemoRoot + "/AutumnLeaf_Normal.png";
        private const string LeafMatPath = DemoRoot + "/Particle_FallenLeaf_Lit.mat";
        private const string GroundMatPath = DemoRoot + "/Courtyard_StoneFloor.mat";
        private const string PillarMatPath = DemoRoot + "/Courtyard_StonePillar.mat";
        private const string VolumeProfilePath = DemoRoot + "/FallenLeavesWindDemo_Volume.asset";
        private const string ScenePath = DemoRoot + "/FallenLeavesWindDemo.unity";

        [MenuItem("VividRP/Particles/Build Fallen Leaves Wind Interaction Demo")]
        public static void BuildDemoScene()
        {
            EnsureFolder(DemoRoot);

            Mesh leafMesh = CreateOrUpdateCuppedLeafMesh(MeshAssetPath);
            Texture2D leafAlbedo = CreateOrUpdateLeafAlbedoTexture(AlbedoTexPath);
            Texture2D leafNormal = CreateOrUpdateLeafNormalTexture(NormalTexPath);

            Shader standardShader = Shader.Find("VividRP/Material/StandardLitSlab");
            Shader particleLitShader = Shader.Find("VividRP/Particles/Lit");
            if (standardShader == null || particleLitShader == null)
            {
                Debug.LogError("[FallenLeavesDemo] Missing required shaders StandardLitSlab / Particles/Lit.");
                return;
            }

            Material matLeaf = CreateOrUpdateLeafMaterial(LeafMatPath, particleLitShader, leafAlbedo, leafNormal);
            Material matFloor = CreateOrUpdateLitMaterial(
                GroundMatPath, standardShader,
                new Color(0.22f, 0.21f, 0.19f, 1.0f), metallic: 0.0f, smoothness: 0.26f);
            Material matPillar = CreateOrUpdateLitMaterial(
                PillarMatPath, standardShader,
                new Color(0.32f, 0.30f, 0.27f, 1.0f), metallic: 0.05f, smoothness: 0.32f);
            VolumeProfile volumeProfile = CreateOrUpdateVolumeProfile(VolumeProfilePath);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Reload all assets after NewScene so native handles remain valid
            leafMesh = AssetDatabase.LoadAssetAtPath<Mesh>(MeshAssetPath);
            matLeaf = AssetDatabase.LoadAssetAtPath<Material>(LeafMatPath);
            matFloor = AssetDatabase.LoadAssetAtPath<Material>(GroundMatPath);
            matPillar = AssetDatabase.LoadAssetAtPath<Material>(PillarMatPath);
            volumeProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);

            var root = new GameObject("FallenLeavesWindDemo_Root");

            // 1. Courtyard floor & architectural stone bollards / curb
            var env = new GameObject("Courtyard_Environment");
            env.transform.SetParent(root.transform, false);

            var floorPlaneAnchor = new GameObject("GroundCollisionPlane");
            floorPlaneAnchor.transform.SetParent(env.transform, false);
            floorPlaneAnchor.transform.position = Vector3.zero;
            floorPlaneAnchor.transform.rotation = Quaternion.identity;

            CreatePrimitiveBox(env.transform, "StoneFloor", new Vector3(0.0f, -0.1f, 0.0f), new Vector3(26.0f, 0.2f, 26.0f), matFloor);
            CreatePrimitiveBox(env.transform, "BackGardenWall", new Vector3(0.0f, 1.4f, 7.5f), new Vector3(24.0f, 2.8f, 0.4f), matPillar);
            CreatePrimitiveBox(env.transform, "StoneBollard_Left", new Vector3(-2.6f, 0.65f, 1.6f), new Vector3(0.55f, 1.3f, 0.55f), matPillar);
            CreatePrimitiveBox(env.transform, "StoneBollard_Right", new Vector3(2.8f, 0.65f, 2.0f), new Vector3(0.55f, 1.3f, 0.55f), matPillar);
            CreatePrimitiveBox(env.transform, "StoneBench", new Vector3(-0.2f, 0.28f, 3.6f), new Vector3(2.6f, 0.56f, 0.75f), matPillar);

            // 2. Golden-hour lighting + global volume
            var volGo = new GameObject("GlobalVolume");
            volGo.transform.SetParent(root.transform, false);
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.priority = 10.0f;
            vol.sharedProfile = volumeProfile;

            var sunGo = new GameObject("AutumnSun_Directional");
            sunGo.transform.SetParent(root.transform, false);
            sunGo.transform.rotation = Quaternion.Euler(26.0f, -38.0f, 0.0f);
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = new Color(1.0f, 0.86f, 0.64f, 1.0f);
            sun.intensity = 4.2f;
            sun.shadows = LightShadows.Soft;
            sunGo.AddComponent<VividAdditionalLightData>();

            var fillGo = new GameObject("SkyFill_Point");
            fillGo.transform.SetParent(root.transform, false);
            fillGo.transform.position = new Vector3(-4.0f, 6.5f, -5.0f);
            var fill = fillGo.AddComponent<Light>();
            fill.type = LightType.Point;
            fill.color = new Color(0.68f, 0.80f, 1.0f, 1.0f);
            fill.intensity = 65.0f;
            fill.range = 28.0f;
            fill.shadows = LightShadows.None;
            fillGo.AddComponent<VividAdditionalLightData>();

            // 3. Unified VividWindSystem: Global Wind (travelling gusts + turbulence) + Vortex Whirlwind Zone
            var windRoot = new GameObject("VividWindField");
            windRoot.transform.SetParent(root.transform, false);

            var globalWindGo = new GameObject("AutumnGlobalWind");
            globalWindGo.transform.SetParent(windRoot.transform, false);
            globalWindGo.transform.rotation = Quaternion.LookRotation(new Vector3(1.0f, 0.0f, 0.18f).normalized, Vector3.up);
            var gWind = globalWindGo.AddComponent<VividGlobalWind>();
            gWind.priority = 10;
            gWind.windSpeed = 3.2f;
            gWind.gustStrength = 3.8f;
            gWind.gustFrequency = 0.22f;
            gWind.gustSpatialScale = 14.0f;
            gWind.turbulenceStrength = 1.15f;
            gWind.turbulenceFrequency = 0.65f;
            gWind.turbulenceScale = 3.5f;
            gWind.enableDynamicClipmap = true;
            gWind.enableGlobalSdfDeflection = true;

            var vortexGo = new GameObject("WhirlwindVortexZone");
            vortexGo.transform.SetParent(windRoot.transform, false);
            vortexGo.transform.position = new Vector3(0.4f, 1.1f, 0.6f);
            var vortex = vortexGo.AddComponent<VividLocalWindZone>();
            vortex.mode = VividLocalWindMode.Vortex;
            vortex.shape = VividLocalWindShape.Sphere;
            vortex.radius = 3.4f;
            vortex.edgeFalloff = 0.45f;
            vortex.strength = 10.5f;
            vortex.pulseMagnitude = 2.0f;
            vortex.pulseFrequency = 0.35f;
            vortex.vortexInwardPull = 2.8f;
            vortex.vortexUpdraft = 3.6f;
            vortex.turbulence = 0.85f;

            // 4. GPU Aerodynamic Leaf Emitter A: Canopy Falling Leaves
            var canopyGo = new GameObject("CanopyLeaves_GpuParticles");
            canopyGo.transform.SetParent(root.transform, false);
            canopyGo.transform.position = new Vector3(-2.5f, 4.4f, 0.5f);
            ConfigureLeafParticleSystem(
                canopyGo.AddComponent<VividParticleSystem>(),
                leafMesh,
                matLeaf,
                floorPlaneAnchor.transform,
                maxParticles: 2400,
                rateOverTime: 180.0f,
                initialBurst: 400,
                startLifetime: 14.0f,
                startSize: 0.19f,
                boxSize: new Vector3(10.0f, 1.2f, 6.5f),
                liftOffWindSpeed: 2.8f);

            // 5. GPU Aerodynamic Leaf Emitter B: Ground Carpet (settles flat & lifts off in gusts/vortex)
            var carpetGo = new GameObject("GroundCarpetLeaves_GpuParticles");
            carpetGo.transform.SetParent(root.transform, false);
            carpetGo.transform.position = new Vector3(0.0f, 0.14f, 0.5f);
            ConfigureLeafParticleSystem(
                carpetGo.AddComponent<VividParticleSystem>(),
                leafMesh,
                matLeaf,
                floorPlaneAnchor.transform,
                maxParticles: 2000,
                rateOverTime: 85.0f,
                initialBurst: 900,
                startLifetime: 18.0f,
                startSize: 0.18f,
                boxSize: new Vector3(9.5f, 0.10f, 6.5f),
                liftOffWindSpeed: 3.1f);

            // 6. Main LookDev Camera
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(root.transform, false);
            camGo.transform.position = new Vector3(0.0f, 2.35f, -6.2f);
            camGo.transform.LookAt(new Vector3(0.2f, 1.25f, 0.8f), Vector3.up);
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 42.0f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 120.0f;
            cam.backgroundColor = new Color(0.11f, 0.13f, 0.17f, 1.0f);
            camGo.AddComponent<VividAdditionalCameraData>();

            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log($"[FallenLeavesDemo] Built AAA Fallen Leaves x Wind Interaction Demo at {ScenePath}");
        }

        private static void ConfigureLeafParticleSystem(
            VividParticleSystem ps,
            Mesh leafMesh,
            Material leafMat,
            Transform groundPlane,
            int maxParticles,
            float rateOverTime,
            int initialBurst,
            float startLifetime,
            float startSize,
            Vector3 boxSize,
            float liftOffWindSpeed)
        {
            ps.main.simulationBackend = VividParticleSimulationBackend.GpuCompute;
            ps.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            ps.main.maxParticles = maxParticles;
            ps.main.duration = 20.0f;
            ps.main.loop = true;
            ps.main.startLifetime = startLifetime;
            ps.main.startSpeed = 0.15f;
            ps.main.startSize = startSize;
            ps.main.gravityModifier = 0.38f;
            ps.main.startColor = new Color(0.96f, 0.64f, 0.24f, 1.0f);

            ps.emission.enabled = true;
            ps.emission.rateOverTime = rateOverTime;
            ps.emission.bursts = new[] { new VividParticleBurst(0.0f, initialBurst) };

            ps.shape.enabled = true;
            ps.shape.shapeType = VividParticleShapeType.Box;
            ps.shape.boxSize = boxSize;

            // Smooth size fade-in and fade-out at end of lifetime
            ps.sizeOverLifetime.enabled = true;
            ps.sizeOverLifetime.size = new AnimationCurve(
                new Keyframe(0.0f, 0.35f),
                new Keyframe(0.06f, 1.0f),
                new Keyframe(0.88f, 1.0f),
                new Keyframe(1.0f, 0.0f));

            // Subtle ambient turbulence in addition to VividWindSystem
            ps.noise.enabled = true;
            ps.noise.strength = AnimationCurve.Constant(0.0f, 1.0f, 0.35f);
            ps.noise.frequency = 0.45f;
            ps.noise.scrollSpeed = AnimationCurve.Constant(0.0f, 1.0f, 0.35f);

            // AAA Thin-Plate Leaf Aerodynamics + VividWindSystem Coupling
            ps.externalForces.enabled = true;
            ps.externalForces.multiplier = AnimationCurve.Constant(0.0f, 1.0f, 1.0f);
            ps.externalForces.aerodynamicLeaves = true;
            ps.externalForces.normalDrag = 5.0f;
            ps.externalForces.tangentDrag = 0.72f;
            ps.externalForces.liftStrength = 2.8f;
            ps.externalForces.flutterStrength = 2.4f;
            ps.externalForces.tumbleTorque = 3.8f;
            ps.externalForces.groundFriction = 6.2f;
            ps.externalForces.liftOffWindSpeed = liftOffWindSpeed;
            ps.externalForces.sizeVariation = 0.32f;
            ps.externalForces.colorVariation = 0.65f;

            // Analytical ground collision (leaves settle flat on y=0 and lift off in gusts/vortices)
            ps.collision.enabled = true;
            ps.collision.type = VividParticleCollisionType.Planes;
            ps.collision.bounce = 0.05f;
            ps.collision.dampen = 0.65f;
            ps.collision.lifetimeLoss = 0.0f;
            ps.collision.radiusScale = 0.18f;
            ps.collision.minKillSpeed = 0.0f;
            ps.collision.maxKillSpeed = 1000.0f;
            ps.collision.AddPlane(groundPlane);

            // 3D Lit Translucent Leaf Mesh Renderer
            ps.rendererModule.enabled = true;
            ps.rendererModule.renderMode = VividParticleRenderMode.Mesh;
            ps.rendererModule.mesh = leafMesh;
            ps.rendererModule.material = leafMat;
            ps.rendererModule.shadowCastingMode = ShadowCastingMode.On;
            ps.rendererModule.receiveShadows = true;
            ps.rendererModule.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
        }

        /// <summary>
        /// Builds a gently cupped 3D leaf blade mesh lying in the XZ plane (+Y normal)
        /// with organic midrib arch and curled lateral margins (3x5 grid = 24 triangles).
        /// </summary>
        public static Mesh CreateOrUpdateCuppedLeafMesh(string assetPath)
        {
            const int cols = 4; // 3 segments across width
            const int rows = 5; // 4 segments along length
            var verts = new Vector3[cols * rows];
            var uvs = new Vector2[cols * rows];
            var tris = new int[(cols - 1) * (rows - 1) * 6];

            for (int r = 0; r < rows; r++)
            {
                float v = r / (float)(rows - 1); // 0 = stem base (-Z), 1 = tip (+Z)
                float z = (v - 0.48f) * 1.15f;
                // Natural longitudinal arch: slight lift in center, drooping stem/tip
                float archY = Mathf.Sin(v * Mathf.PI) * 0.09f - (v - 0.5f) * (v - 0.5f) * 0.08f;

                for (int c = 0; c < cols; c++)
                {
                    float u = c / (float)(cols - 1); // 0..1 across width
                    float nx = (u - 0.5f) * 2.0f;    // -1..+1
                    float x = nx * 0.52f;
                    // Gentle V-fold cupping along midrib + subtle organic twist
                    float cupY = Mathf.Abs(nx) * 0.07f + nx * (v - 0.5f) * 0.04f;
                    int idx = r * cols + c;
                    verts[idx] = new Vector3(x, archY + cupY, z);
                    uvs[idx] = new Vector2(u, v);
                }
            }

            int t = 0;
            for (int r = 0; r < rows - 1; r++)
            {
                for (int c = 0; c < cols - 1; c++)
                {
                    int i0 = r * cols + c;
                    int i1 = i0 + 1;
                    int i2 = i0 + cols;
                    int i3 = i2 + 1;
                    tris[t++] = i0; tris[t++] = i2; tris[t++] = i1;
                    tris[t++] = i1; tris[t++] = i2; tris[t++] = i3;
                }
            }

            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if (mesh == null)
            {
                mesh = new Mesh { name = "AutumnLeaf_MapleMesh" };
                mesh.vertices = verts;
                mesh.uv = uvs;
                mesh.triangles = tris;
                mesh.RecalculateNormals();
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                AssetDatabase.CreateAsset(mesh, assetPath);
            }
            else
            {
                mesh.Clear();
                mesh.vertices = verts;
                mesh.uv = uvs;
                mesh.triangles = tris;
                mesh.RecalculateNormals();
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                EditorUtility.SetDirty(mesh);
            }

            return mesh;
        }

        private static Texture2D CreateOrUpdateLeafAlbedoTexture(string assetPath)
        {
            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, false);
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                float v = (y + 0.5f) / size;
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    float alpha = EvaluateMapleLeafAlpha(u, v, out float veinMask, out float edgeDist);

                    // Rich autumn base (neutral-warm white-gold so per-leaf GPU tint spans gold/amber/crimson cleanly)
                    float centerToEdge = Mathf.Clamp01(edgeDist * 2.2f);
                    Color baseCol = Color.Lerp(
                        new Color(0.86f, 0.36f, 0.14f, 1.0f), // warm crimson-orange edges
                        new Color(0.98f, 0.78f, 0.32f, 1.0f), // golden-amber core
                        centerToEdge);

                    // Darken midrib & lateral veins slightly for tactile botanical detail
                    Color veinCol = new Color(0.45f, 0.22f, 0.08f, 1.0f);
                    Color finalCol = Color.Lerp(baseCol, veinCol, veinMask * 0.55f);

                    // Subtle mottled autumn leaf speckles
                    float speckle = Mathf.Sin(u * 37.0f + Mathf.Cos(v * 29.0f) * 2.5f) * 0.5f + 0.5f;
                    finalCol.r = Mathf.Clamp01(finalCol.r * (0.92f + 0.14f * speckle));
                    finalCol.g = Mathf.Clamp01(finalCol.g * (0.90f + 0.14f * speckle));
                    finalCol.b = Mathf.Clamp01(finalCol.b * (0.88f + 0.12f * speckle));

                    pixels[y * size + x] = new Color32(
                        (byte)Mathf.RoundToInt(finalCol.r * 255.0f),
                        (byte)Mathf.RoundToInt(finalCol.g * 255.0f),
                        (byte)Mathf.RoundToInt(finalCol.b * 255.0f),
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(alpha) * 255.0f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            File.WriteAllBytes(assetPath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(assetPath) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.Default;
                importer.alphaIsTransparency = true;
                importer.sRGBTexture = true;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        private static Texture2D CreateOrUpdateLeafNormalTexture(string assetPath)
        {
            const int size = 256;
            var height = new float[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = (y + 0.5f) / size;
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    EvaluateMapleLeafAlpha(u, v, out float veinMask, out float edgeDist);
                    height[y * size + x] = veinMask * 0.45f + Mathf.Sin(edgeDist * 14.0f) * 0.08f;
                }
            }

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                int ym = Mathf.Max(0, y - 1);
                int yp = Mathf.Min(size - 1, y + 1);
                for (int x = 0; x < size; x++)
                {
                    int xm = Mathf.Max(0, x - 1);
                    int xp = Mathf.Min(size - 1, x + 1);
                    float dx = (height[y * size + xp] - height[y * size + xm]) * 2.2f;
                    float dy = (height[yp * size + x] - height[ym * size + x]) * 2.2f;
                    Vector3 n = new Vector3(-dx, -dy, 1.0f).normalized;
                    pixels[y * size + x] = new Color32(
                        (byte)Mathf.RoundToInt((n.x * 0.5f + 0.5f) * 255.0f),
                        (byte)Mathf.RoundToInt((n.y * 0.5f + 0.5f) * 255.0f),
                        (byte)Mathf.RoundToInt((n.z * 0.5f + 0.5f) * 255.0f),
                        255);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            File.WriteAllBytes(assetPath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(assetPath) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.NormalMap;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        private static float EvaluateMapleLeafAlpha(float u, float v, out float veinMask, out float edgeDist)
        {
            // Center of maple palmate lobes around (0.5, 0.36)
            float px = (u - 0.5f) * 2.0f;
            float py = (v - 0.36f) * 2.0f;

            // Stem at bottom center
            bool inStem = Mathf.Abs(px) < 0.032f && v >= 0.04f && v <= 0.38f;
            float r = Mathf.Sqrt(px * px + py * py);
            float angle = Mathf.Atan2(py, px); // -PI..PI, top = +PI/2

            // 5-lobe maple polar radius with gentle serrated teeth
            float aFromTop = angle - Mathf.PI * 0.5f;
            float lobeMain = Mathf.Exp(-Mathf.Pow(aFromTop / 0.38f, 2.0f)) * 0.92f;
            float lobeMidL = Mathf.Exp(-Mathf.Pow((aFromTop - 0.92f) / 0.34f, 2.0f)) * 0.78f;
            float lobeMidR = Mathf.Exp(-Mathf.Pow((aFromTop + 0.92f) / 0.34f, 2.0f)) * 0.78f;
            float lobeLowL = Mathf.Exp(-Mathf.Pow((aFromTop - 1.72f) / 0.28f, 2.0f)) * 0.44f;
            float lobeLowR = Mathf.Exp(-Mathf.Pow((aFromTop + 1.72f) / 0.28f, 2.0f)) * 0.44f;
            float serration = 0.035f * Mathf.Sin(aFromTop * 26.0f);
            float maxR = 0.22f + Mathf.Max(lobeMain, Mathf.Max(Mathf.Max(lobeMidL, lobeMidR), Mathf.Max(lobeLowL, lobeLowR))) + serration;
            if (py < -0.22f)
                maxR *= Mathf.Clamp01(1.0f + (py + 0.22f) * 2.4f);

            float signedDist = maxR - r;
            edgeDist = Mathf.Max(0.0f, signedDist);
            float bladeAlpha = Mathf.Clamp01(signedDist * 28.0f + 0.5f);
            float alpha = inStem ? Mathf.Max(bladeAlpha, 1.0f) : bladeAlpha;

            // Central midrib + 2 main lateral lobe veins + fine herringbone veins
            float dCenter = Mathf.Abs(px);
            float midrib = Mathf.Exp(-Mathf.Pow(dCenter / 0.022f, 2.0f)) * (v > 0.06f && v < 0.86f ? 1.0f : 0.0f);
            float sideRayL = Mathf.Abs(px * 0.72f + py * 0.69f);
            float sideRayR = Mathf.Abs(-px * 0.72f + py * 0.69f);
            float sideVeins = (Mathf.Exp(-Mathf.Pow(sideRayL / 0.018f, 2.0f)) + Mathf.Exp(-Mathf.Pow(sideRayR / 0.018f, 2.0f)))
                * (py > -0.05f && r < 0.72f ? 0.85f : 0.0f);
            float fineVeins = Mathf.Pow(Mathf.Abs(Mathf.Sin((py - Mathf.Abs(px) * 1.15f) * 28.0f)), 10.0f) * 0.35f;
            veinMask = Mathf.Clamp01(midrib + sideVeins + fineVeins);

            return alpha;
        }

        private static Material CreateOrUpdateLeafMaterial(string path, Shader shader, Texture2D albedo, Texture2D normal)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.shader = shader;
            }

            // Opaque Alpha-Clip + Double-Sided + Backlit Translucency + VSM Shadows
            mat.SetFloat("_SurfaceType", 0.0f);
            mat.SetFloat("_BlendMode", 0.0f);
            mat.SetFloat("_SrcBlend", (float)BlendMode.One);
            mat.SetFloat("_DstBlend", (float)BlendMode.Zero);
            mat.SetFloat("_AlphaSrcBlend", (float)BlendMode.One);
            mat.SetFloat("_AlphaDstBlend", (float)BlendMode.Zero);
            mat.SetFloat("_ZWrite", 1.0f);
            mat.SetFloat("_CullMode", 0.0f); // Double-sided
            mat.SetFloat("_DoubleSidedEnable", 1.0f);
            mat.SetFloat("_AlphaCutoffEnable", 1.0f);
            mat.SetFloat("_AlphaCutoff", 0.45f);
            mat.SetFloat("_Cutoff", 0.45f);
            mat.EnableKeyword("_ALPHATEST_ON");
            mat.SetOverrideTag("RenderType", "TransparentCutout");
            mat.renderQueue = (int)RenderQueue.AlphaTest;

            mat.SetTexture("_UnlitColorMap", albedo);
            mat.SetTexture("_MainTex", albedo);
            mat.SetColor("_UnlitColor", Color.white);
            mat.SetColor("_Color", Color.white);
            mat.SetTexture("_BumpMap", normal);
            mat.SetFloat("_BumpScale", 1.0f);
            mat.SetFloat("_Metallic", 0.0f);
            mat.SetFloat("_Smoothness", 0.34f);
            mat.SetFloat("_ReceiveShadows", 1.0f);
            mat.SetFloat("_ShadowOpacityScale", 1.0f);
            mat.SetFloat("_BacklitTranslucency", 0.85f);
            mat.SetColor("_BacklitColor", new Color(1.0f, 0.72f, 0.26f, 1.0f));
            mat.SetFloat("_BacklitWrap", 0.48f);
            mat.SetColor("_EmissionColor", Color.black);

            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateLitMaterial(string path, Shader shader, Color color, float metallic, float smoothness)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.shader = shader;
            }

            mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static VolumeProfile CreateOrUpdateVolumeProfile(string path)
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                profile.name = Path.GetFileNameWithoutExtension(path);
                AssetDatabase.CreateAsset(profile, path);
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
            exposure.exposureCompensation.value = 1.0f;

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

        private static void CreatePrimitiveBox(Transform parent, string name, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
        }

        private static void EnsureFolder(string folderPath)
        {
            if (AssetDatabase.IsValidFolder(folderPath))
                return;
            string parent = Path.GetDirectoryName(folderPath)?.Replace('\\', '/');
            string leaf = Path.GetFileName(folderPath);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
                EnsureFolder(parent);
            if (!string.IsNullOrEmpty(parent))
                AssetDatabase.CreateFolder(parent, leaf);
        }
    }
}
