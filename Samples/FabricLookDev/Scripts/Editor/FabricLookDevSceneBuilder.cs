using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Samples.FabricLookDev.Editor
{
    /// <summary>
    /// Builds the VividRP Fabric LookDev studio scene showcasing <c>VividRP/Material/FabricSlab</c>
    /// in Silk mode (<c>_FabricType = 1</c>):
    ///   - 01: Classic Ivory Champagne Satin (high smoothness, warm tinted specular, anisotropic sheen)
    ///   - 02: Classic Imperial Crimson Silk (rich dyed silk specular + fine 3/1 satin weave)
    ///   - 03: Two-Tone Shot Silk: Royal Plum x Burnished Gold (dramatic warm grazing sheen shift)
    ///   - 04: Two-Tone Shot Silk: Peacock Teal x Vivid Magenta (orthogonal anisotropy + cool/warm sheen)
    /// </summary>
    public static class FabricLookDevSceneBuilder
    {
        private const string PackageRoot = "Packages/com.vivid.render-pipelines/Samples/FabricLookDev";
        private const string MeshesRoot = PackageRoot + "/Meshes";
        private const string MaterialsRoot = PackageRoot + "/Materials";
        private const string ScenePath = PackageRoot + "/FabricLookDev.unity";
        private const string DrapeMeshAssetPath = MeshesRoot + "/SilkDrapeCurtain.asset";
        private const string SwatchSphereMeshAssetPath = MeshesRoot + "/SilkSwatchSphere.asset";
        private const string VolumeProfilePath = PackageRoot + "/FabricLookDev_StudioVolume.asset";
        private const string HdriCubemapPath = "Packages/com.vivid.render-pipelines/Editor/SceneTemplates/Indoors/Textures/white_studio_02_4k.exr";
        private const string TmpMaterialPath = "Packages/com.vivid.render-pipelines/Samples/FurLookDev/Materials/Studio_TMP_SDF.mat";

        [MenuItem("VividRP/Fabric/Build FabricLookDev Silk & Shot Silk Studio Scene")]
        public static void BuildStudioScene()
        {
            EnsureFolder(PackageRoot);
            EnsureFolder(MeshesRoot);
            EnsureFolder(MaterialsRoot);

            var standardShader = Shader.Find("VividRP/Material/StandardLitSlab");
            var fabricShader = Shader.Find("VividRP/Material/FabricSlab");
            if (standardShader == null || fabricShader == null)
            {
                Debug.LogError("[FabricLookDev] Required shaders VividRP/Material/StandardLitSlab or VividRP/Material/FabricSlab not found.");
                return;
            }

            CreateOrUpdateSilkDrapeMesh(DrapeMeshAssetPath);
            CreateOrUpdateSwatchSphereMesh(SwatchSphereMeshAssetPath);

            // Studio enclosure & fixture materials
            var matWall = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FabricStudio_Wall.mat", standardShader,
                new Color(0.14f, 0.15f, 0.17f, 1.0f), metallic: 0.0f, smoothness: 0.12f);
            var matFloor = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FabricStudio_Floor.mat", standardShader,
                new Color(0.18f, 0.19f, 0.21f, 1.0f), metallic: 0.0f, smoothness: 0.22f);
            var matPlinth = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FabricStudio_Plinth.mat", standardShader,
                new Color(0.08f, 0.085f, 0.095f, 1.0f), metallic: 0.05f, smoothness: 0.28f);
            var matBrassRod = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FabricStudio_BrushedBrass.mat", standardShader,
                new Color(0.76f, 0.62f, 0.36f, 1.0f), metallic: 0.92f, smoothness: 0.72f);

            // 01: Classic Ivory Champagne Satin (liquid-smooth fine satin)
            CreateOrUpdateSilkMaterial(
                MaterialsRoot + "/Silk_01_ClassicChampagneSatin.mat",
                fabricShader,
                baseColor: new Color(0.80f, 0.71f, 0.59f, 1.0f),
                sheenColor: new Color(1.00f, 0.95f, 0.86f, 1.0f),
                smoothness: 0.80f,
                diffuseRoughness: 0.24f,
                silkSpecularBoost: 0.84f,
                anisotropy: 0.74f,
                anisotropyRotation: 0.0f,
                fuzzWeight: 0.18f,
                fuzzRoughness: 0.42f,
                weaveScale: 196.0f,
                weaveStrength: 0.045f);

            // 02: Classic Imperial Crimson Silk (luminous ruby satin)
            CreateOrUpdateSilkMaterial(
                MaterialsRoot + "/Silk_02_ClassicCrimsonSilk.mat",
                fabricShader,
                baseColor: new Color(0.52f, 0.045f, 0.065f, 1.0f),
                sheenColor: new Color(1.00f, 0.38f, 0.30f, 1.0f),
                smoothness: 0.77f,
                diffuseRoughness: 0.28f,
                silkSpecularBoost: 0.86f,
                anisotropy: 0.78f,
                anisotropyRotation: 0.0f,
                fuzzWeight: 0.26f,
                fuzzRoughness: 0.36f,
                weaveScale: 196.0f,
                weaveStrength: 0.055f);

            // 03: Two-Tone Shot Silk — Royal Plum Warp x Burnished Gold Weft
            CreateOrUpdateSilkMaterial(
                MaterialsRoot + "/Silk_03_ShotSilk_PlumGold.mat",
                fabricShader,
                baseColor: new Color(0.22f, 0.065f, 0.34f, 1.0f),
                sheenColor: new Color(1.00f, 0.76f, 0.18f, 1.0f),
                smoothness: 0.75f,
                diffuseRoughness: 0.30f,
                silkSpecularBoost: 0.92f,
                anisotropy: 0.76f,
                anisotropyRotation: 0.0f,
                fuzzWeight: 0.54f,
                fuzzRoughness: 0.30f,
                weaveScale: 190.0f,
                weaveStrength: 0.065f);

            // 04: Two-Tone Shot Silk — Peacock Teal Warp x Vivid Magenta Weft (orthogonal anisotropy)
            CreateOrUpdateSilkMaterial(
                MaterialsRoot + "/Silk_04_ShotSilk_TealMagenta.mat",
                fabricShader,
                baseColor: new Color(0.03f, 0.35f, 0.38f, 1.0f),
                sheenColor: new Color(0.98f, 0.24f, 0.72f, 1.0f),
                smoothness: 0.76f,
                diffuseRoughness: 0.28f,
                silkSpecularBoost: 0.92f,
                anisotropy: -0.76f,
                anisotropyRotation: 0.0f,
                fuzzWeight: 0.50f,
                fuzzRoughness: 0.28f,
                weaveScale: 190.0f,
                weaveStrength: 0.065f);

            CreateOrUpdateStudioVolumeProfile();
            AssetDatabase.SaveAssets();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Reload saved assets after NewScene
            var drapeMesh = AssetDatabase.LoadAssetAtPath<Mesh>(DrapeMeshAssetPath);
            var sphereMesh = AssetDatabase.LoadAssetAtPath<Mesh>(SwatchSphereMeshAssetPath);
            var volumeProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            matWall = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_Wall.mat");
            matFloor = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_Floor.mat");
            matPlinth = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_Plinth.mat");
            matBrassRod = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_BrushedBrass.mat");
            var mat01 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Silk_01_ClassicChampagneSatin.mat");
            var mat02 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Silk_02_ClassicCrimsonSilk.mat");
            var mat03 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Silk_03_ShotSilk_PlumGold.mat");
            var mat04 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Silk_04_ShotSilk_TealMagenta.mat");
            var tmpMat = AssetDatabase.LoadAssetAtPath<Material>(TmpMaterialPath);

            var studioRoot = new GameObject("FabricLookDev_Studio");

            // 1. Studio Enclosure
            var room = new GameObject("StudioRoom");
            room.transform.SetParent(studioRoot.transform, false);
            CreateBox(room.transform, "Floor", new Vector3(0.0f, -0.05f, 0.0f), new Vector3(8.0f, 0.1f, 6.0f), matFloor);
            CreateBox(room.transform, "Ceiling", new Vector3(0.0f, 3.45f, 0.0f), new Vector3(8.0f, 0.1f, 6.0f), matWall);
            CreateBox(room.transform, "BackWall", new Vector3(0.0f, 1.7f, 2.0f), new Vector3(8.0f, 3.5f, 0.1f), matWall);
            CreateBox(room.transform, "FrontWall", new Vector3(0.0f, 1.7f, -3.5f), new Vector3(8.0f, 3.5f, 0.1f), matWall);
            CreateBox(room.transform, "LeftWall", new Vector3(-4.0f, 1.7f, 0.0f), new Vector3(0.1f, 3.5f, 6.0f), matWall);
            CreateBox(room.transform, "RightWall", new Vector3(4.0f, 1.7f, 0.0f), new Vector3(0.1f, 3.5f, 6.0f), matWall);

            // 2. Global Volume (Fixed EV100 = 0 + ACES + Subtle Calibrated Studio HDRI)
            var volGo = new GameObject("Studio_GlobalVolume");
            volGo.transform.SetParent(studioRoot.transform, false);
            var volume = volGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 10.0f;
            volume.sharedProfile = volumeProfile;

            // 3. Studio Lighting tuned for anisotropic silk specular ribbons & grazing shot-silk sheen
            var lightsRoot = new GameObject("StudioLights");
            lightsRoot.transform.SetParent(studioRoot.transform, false);

            // Primary oblique warm key spot from upper-right (carves crisp anisotropic ribbons across folds)
            CreateStudioLight(
                lightsRoot.transform,
                "KeyLight_ObliqueRight",
                LightType.Spot,
                new Vector3(2.35f, 2.15f, -1.55f),
                new Vector3(0.0f, 0.82f, 0.0f),
                new Color(1.0f, 0.96f, 0.91f),
                intensity: 34.0f,
                range: 12.0f,
                spotAngle: 88.0f);

            // Broad studio rectangular softbox from upper-left (creates silky satin gradients across folds & spheres)
            var softboxGo = new GameObject("Softbox_UpperLeft");
            softboxGo.transform.SetParent(lightsRoot.transform, false);
            softboxGo.transform.position = new Vector3(-1.45f, 1.95f, -1.55f);
            softboxGo.transform.LookAt(new Vector3(0.0f, 0.80f, 0.0f));
            var softbox = softboxGo.AddComponent<Light>();
            softbox.type = LightType.Rectangle;
            softbox.areaSize = new Vector2(1.45f, 0.65f);
            softbox.color = new Color(0.95f, 0.97f, 1.0f);
            softbox.intensity = 10.5f;
            softbox.range = 10.0f;
            softbox.shadows = LightShadows.None;
            softboxGo.AddComponent<VividAdditionalLightData>();

            // Grazing back-left rim light (ignites Shot Silk two-tone grazing fuzz/sheen along fold crests)
            CreateStudioLight(
                lightsRoot.transform,
                "RimLight_BackLeft",
                LightType.Spot,
                new Vector3(-2.10f, 1.90f, 1.25f),
                new Vector3(0.0f, 0.85f, 0.0f),
                new Color(0.92f, 0.95f, 1.0f),
                intensity: 24.0f,
                range: 10.0f,
                spotAngle: 86.0f);

            // Grazing back-right warm rim light (balances fold edge sheen across all 4 stations)
            CreateStudioLight(
                lightsRoot.transform,
                "RimLight_BackRight",
                LightType.Spot,
                new Vector3(2.15f, 1.75f, 1.20f),
                new Vector3(0.25f, 0.80f, 0.0f),
                new Color(1.0f, 0.90f, 0.78f),
                intensity: 20.0f,
                range: 10.0f,
                spotAngle: 86.0f);

            // 4. Four Silk Showcase Stations (2 Classic Silk/Satin on left, 2 Two-Tone Shot Silk on right)
            CreateSilkStation(
                studioRoot.transform,
                "Station01_ClassicChampagneSatin",
                new Vector3(-1.38f, 0.0f, 0.08f),
                yawDeg: 10.0f,
                drapeMesh, sphereMesh, matPlinth, matBrassRod, mat01);

            CreateSilkStation(
                studioRoot.transform,
                "Station02_ClassicCrimsonSilk",
                new Vector3(-0.46f, 0.0f, -0.04f),
                yawDeg: 3.0f,
                drapeMesh, sphereMesh, matPlinth, matBrassRod, mat02);

            CreateSilkStation(
                studioRoot.transform,
                "Station03_ShotSilk_PlumGold",
                new Vector3(0.46f, 0.0f, -0.04f),
                yawDeg: -3.0f,
                drapeMesh, sphereMesh, matPlinth, matBrassRod, mat03);

            CreateSilkStation(
                studioRoot.transform,
                "Station04_ShotSilk_TealMagenta",
                new Vector3(1.38f, 0.0f, 0.08f),
                yawDeg: -10.0f,
                drapeMesh, sphereMesh, matPlinth, matBrassRod, mat04);

            // 5. Studio Labels
            var labelsRoot = new GameObject("StudioLabels");
            labelsRoot.transform.SetParent(studioRoot.transform, false);

            CreateStudioLabel(labelsRoot.transform, "WallTitle", new Vector3(0.0f, 1.92f, 1.45f),
                "VIVIDRP FABRIC SLAB — SILK & SHOT SILK LOOKDEV", 1.10f, tmpMat);
            CreateStudioLabel(labelsRoot.transform, "WallSubtitle", new Vector3(0.0f, 1.72f, 1.45f),
                "LEFT: CLASSIC SILK / SATIN (ANISOTROPIC GGX + 3/1 WEAVE)   |   RIGHT: TWO-TONE SHOT SILK (TINTED SPECULAR + GRAZING SHEEN)", 0.34f, tmpMat);

            CreateStudioLabel(labelsRoot.transform, "Label_01", new Vector3(-1.38f, 0.16f, -0.24f), "01: CHAMPAGNE\nCLASSIC SATIN", 0.30f, tmpMat);
            CreateStudioLabel(labelsRoot.transform, "Label_02", new Vector3(-0.46f, 0.16f, -0.36f), "02: CRIMSON\nIMPERIAL SILK", 0.30f, tmpMat);
            CreateStudioLabel(labelsRoot.transform, "Label_03", new Vector3(0.46f, 0.16f, -0.36f), "03: SHOT SILK\nPLUM x GOLD", 0.30f, tmpMat);
            CreateStudioLabel(labelsRoot.transform, "Label_04", new Vector3(1.38f, 0.16f, -0.24f), "04: SHOT SILK\nTEAL x MAGENTA", 0.30f, tmpMat);

            // 6. Camera Rigs + Main Camera
            var rigsRoot = new GameObject("CameraRigs");
            rigsRoot.transform.SetParent(studioRoot.transform, false);

            var overviewRig = CreateCameraRig(
                rigsRoot.transform, "Rig_Overview",
                new Vector3(0.0f, 0.96f, -3.05f),
                new Vector3(0.0f, 0.78f, 0.0f));
            CreateCameraRig(
                rigsRoot.transform, "Rig_ClassicSilk_CloseUp",
                new Vector3(-0.92f, 0.82f, -1.78f),
                new Vector3(-0.92f, 0.72f, 0.02f));
            CreateCameraRig(
                rigsRoot.transform, "Rig_ShotSilk_CloseUp",
                new Vector3(0.92f, 0.82f, -1.78f),
                new Vector3(0.92f, 0.72f, 0.02f));
            CreateCameraRig(
                rigsRoot.transform, "Rig_PlumGold_DrapeMacro",
                new Vector3(0.18f, 0.82f, -0.92f),
                new Vector3(0.46f, 0.74f, -0.04f));

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(studioRoot.transform, false);
            camGo.transform.SetPositionAndRotation(overviewRig.position, overviewRig.rotation);
            var camera = camGo.AddComponent<Camera>();
            camera.fieldOfView = 35.0f;
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = 50.0f;
            camera.allowHDR = true;
            camera.allowMSAA = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.015f, 0.017f, 0.02f, 1.0f);
            camGo.AddComponent<VividAdditionalCameraData>();

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();
            Debug.Log("[FabricLookDev] Successfully built and saved " + ScenePath);
        }

        private static void CreateSilkStation(
            Transform parent,
            string name,
            Vector3 position,
            float yawDeg,
            Mesh drapeMesh,
            Mesh sphereMesh,
            Material matPlinth,
            Material matRod,
            Material matSilk)
        {
            var station = new GameObject(name);
            station.transform.SetParent(parent, false);
            station.transform.localPosition = position;
            station.transform.localRotation = Quaternion.Euler(0.0f, yawDeg, 0.0f);

            // Base plinth
            const float plinthHeight = 0.30f;
            CreateBox(station.transform, "Plinth", new Vector3(0.0f, plinthHeight * 0.5f, 0.0f), new Vector3(0.76f, plinthHeight, 0.44f), matPlinth);

            // Minimalist brushed brass stand frame holding the draped silk bar
            const float rodHeight = 1.24f;
            const float postHalfX = 0.32f;
            const float postZ = 0.04f;
            float postHeight = rodHeight - plinthHeight;
            CreateCylinder(
                station.transform, "StandPost_Left",
                new Vector3(-postHalfX, plinthHeight + postHeight * 0.5f, postZ),
                new Vector3(0.014f, postHeight * 0.5f, 0.014f), matRod);
            CreateCylinder(
                station.transform, "StandPost_Right",
                new Vector3(postHalfX, plinthHeight + postHeight * 0.5f, postZ),
                new Vector3(0.014f, postHeight * 0.5f, 0.014f), matRod);

            var rodGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            rodGo.name = "TopRod";
            rodGo.transform.SetParent(station.transform, false);
            rodGo.transform.localPosition = new Vector3(0.0f, rodHeight, postZ);
            rodGo.transform.localRotation = Quaternion.Euler(0.0f, 0.0f, 90.0f);
            rodGo.transform.localScale = new Vector3(0.022f, postHalfX + 0.04f, 0.022f);
            rodGo.GetComponent<Renderer>().sharedMaterial = matRod;
            Object.DestroyImmediate(rodGo.GetComponent<Collider>());

            // Draped silk curtain hanging from the top rod down to just above the plinth
            var drapeGo = new GameObject("SilkDrape");
            drapeGo.transform.SetParent(station.transform, false);
            drapeGo.transform.localPosition = new Vector3(0.0f, rodHeight, postZ);
            var drapeMf = drapeGo.AddComponent<MeshFilter>();
            drapeMf.sharedMesh = drapeMesh;
            var drapeMr = drapeGo.AddComponent<MeshRenderer>();
            drapeMr.sharedMaterial = matSilk;

            // Canonical curved swatch sphere perched on the front-right corner of the plinth
            const float sphereRadius = 0.135f;
            CreateCylinder(
                station.transform, "SwatchRing",
                new Vector3(0.20f, plinthHeight + 0.012f, -0.10f),
                new Vector3(0.11f, 0.012f, 0.11f), matRod);

            var sphereGo = new GameObject("SilkSwatchSphere");
            sphereGo.transform.SetParent(station.transform, false);
            sphereGo.transform.localPosition = new Vector3(0.20f, plinthHeight + sphereRadius + 0.012f, -0.10f);
            sphereGo.transform.localScale = Vector3.one * (sphereRadius * 2.0f);
            var sphereMf = sphereGo.AddComponent<MeshFilter>();
            sphereMf.sharedMesh = sphereMesh;
            var sphereMr = sphereGo.AddComponent<MeshRenderer>();
            sphereMr.sharedMaterial = matSilk;
        }

        /// <summary>
        /// Generates a smooth, flowing draped silk curtain hanging from y = 0 down to y = -0.88,
        /// with multi-frequency organic vertical pleats and clean weft-aligned tangents for
        /// continuous anisotropic GGX highlights.
        /// </summary>
        private static void CreateOrUpdateSilkDrapeMesh(string assetPath)
        {
            const int cols = 96;
            const int rows = 72;

            int vertCount = (cols + 1) * (rows + 1);
            var vertices = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            var tangents = new Vector4[vertCount];
            var triangles = new int[cols * rows * 6];

            int idx = 0;
            for (int r = 0; r <= rows; r++)
            {
                float v = (float)r / rows;
                for (int c = 0; c <= cols; c++)
                {
                    float u = (float)c / cols;
                    vertices[idx] = EvaluateDrapePoint(u, v);
                    uvs[idx] = new Vector2(u, v);

                    // Analytical/central-difference weft tangent (dP/du) for seamless anisotropy
                    float du = 0.002f;
                    Vector3 pPrev = EvaluateDrapePoint(Mathf.Clamp01(u - du), v);
                    Vector3 pNext = EvaluateDrapePoint(Mathf.Clamp01(u + du), v);
                    Vector3 t = (pNext - pPrev).normalized;
                    tangents[idx] = new Vector4(t.x, t.y, t.z, 1.0f);
                    idx++;
                }
            }

            int tIdx = 0;
            int stride = cols + 1;
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    int i00 = r * stride + c;
                    int i10 = i00 + 1;
                    int i01 = i00 + stride;
                    int i11 = i01 + 1;

                    // Front face points toward -Z (facing camera)
                    triangles[tIdx++] = i00;
                    triangles[tIdx++] = i10;
                    triangles[tIdx++] = i01;

                    triangles[tIdx++] = i10;
                    triangles[tIdx++] = i11;
                    triangles[tIdx++] = i01;
                }
            }

            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            bool isNew = mesh == null;
            if (isNew)
                mesh = new Mesh { name = "SilkDrapeCurtain" };
            else
                mesh.Clear();

            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.tangents = tangents;
            mesh.RecalculateBounds();

            if (isNew)
                AssetDatabase.CreateAsset(mesh, assetPath);
            else
                EditorUtility.SetDirty(mesh);
        }

        private static Vector3 EvaluateDrapePoint(float u, float v)
        {
            const float halfWidth = 0.27f;
            const float drapeLength = 0.88f;
            const float rodRadius = 0.015f;

            // Smooth wrap over top rod for v in [0, 0.06], then vertical hang
            float xNorm = (u - 0.5f) * 2.0f;
            float foldEnv = SmoothStep(0.04f, 0.26f, v);
            float lowerFlare = 1.0f + 0.07f * SmoothStep(0.25f, 1.0f, v) - 0.04f * Mathf.Sin(v * Mathf.PI);

            float primaryPleat = Mathf.Sin(u * 3.5f * Mathf.PI * 2.0f + 0.45f + 0.45f * Mathf.Sin(v * Mathf.PI)) * 0.048f;
            float biasWave = Mathf.Sin(u * 1.5f * Mathf.PI * 2.0f - v * 2.4f + 0.7f) * 0.024f;
            float fineCrease = Mathf.Sin(u * 7.0f * Mathf.PI * 2.0f + v * 1.2f) * 0.007f;

            float zFold = (primaryPleat + biasWave + fineCrease) * foldEnv;

            // Gentle horizontal gather coupled to pleats so cloth area looks naturally draped
            float xGather = -Mathf.Cos(u * 3.5f * Mathf.PI * 2.0f + 0.45f) * 0.012f * foldEnv;
            float x = xNorm * halfWidth * lowerFlare + xGather;

            float y;
            float z;
            if (v < 0.06f)
            {
                float t = v / 0.06f;
                float angle = Mathf.Lerp(Mathf.PI * 0.5f, 0.0f, t);
                y = Mathf.Sin(angle) * rodRadius;
                z = -Mathf.Cos(angle) * rodRadius + zFold;
            }
            else
            {
                float hangT = (v - 0.06f) / 0.94f;
                float hemScallop = 0.012f * Mathf.Sin(u * 3.5f * Mathf.PI * 2.0f + 0.45f) * SmoothStep(0.65f, 1.0f, v);
                y = -hangT * drapeLength + hemScallop;
                // Gentle forward belly cascade near bottom
                float cascadeForward = -0.022f * SmoothStep(0.45f, 1.0f, v) * SmoothStep(0.45f, 1.0f, v);
                z = -rodRadius + zFold + cascadeForward;
            }

            return new Vector3(x, y, z);
        }

        /// <summary>
        /// Generates a smooth unit-diameter sphere (radius 0.5) with clean lat/long UVs and
        /// exact azimuthal tangents for inspecting anisotropic silk highlight bands.
        /// </summary>
        private static void CreateOrUpdateSwatchSphereMesh(string assetPath)
        {
            const int rings = 48;
            const int slices = 64;
            const float radius = 0.5f;

            int vertCount = (rings + 1) * (slices + 1);
            var vertices = new Vector3[vertCount];
            var normals = new Vector3[vertCount];
            var tangents = new Vector4[vertCount];
            var uvs = new Vector2[vertCount];
            var triangles = new int[rings * slices * 6];

            int v = 0;
            for (int r = 0; r <= rings; r++)
            {
                float tv = (float)r / rings;
                float theta = Mathf.Clamp(tv * Mathf.PI, 0.002f, Mathf.PI - 0.002f);
                float sinT = Mathf.Sin(theta);
                float cosT = Mathf.Cos(theta);

                for (int s = 0; s <= slices; s++)
                {
                    float tu = (float)s / slices;
                    float phi = tu * Mathf.PI * 2.0f;
                    float sinP = Mathf.Sin(phi);
                    float cosP = Mathf.Cos(phi);

                    Vector3 n = new Vector3(sinT * cosP, cosT, sinT * sinP);
                    Vector3 t = new Vector3(-sinP, 0.0f, cosP);

                    vertices[v] = n * radius;
                    normals[v] = n;
                    tangents[v] = new Vector4(t.x, t.y, t.z, 1.0f);
                    uvs[v] = new Vector2(tu, 1.0f - tv);
                    v++;
                }
            }

            int tIdx = 0;
            int stride = slices + 1;
            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < slices; s++)
                {
                    int i00 = r * stride + s;
                    int i10 = i00 + 1;
                    int i01 = i00 + stride;
                    int i11 = i01 + 1;

                    triangles[tIdx++] = i00;
                    triangles[tIdx++] = i10;
                    triangles[tIdx++] = i01;

                    triangles[tIdx++] = i10;
                    triangles[tIdx++] = i11;
                    triangles[tIdx++] = i01;
                }
            }

            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            bool isNew = mesh == null;
            if (isNew)
                mesh = new Mesh { name = "SilkSwatchSphere" };
            else
                mesh.Clear();

            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.tangents = tangents;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();

            if (isNew)
                AssetDatabase.CreateAsset(mesh, assetPath);
            else
                EditorUtility.SetDirty(mesh);
        }

        private static Material CreateOrUpdateSilkMaterial(
            string assetPath,
            Shader fabricShader,
            Color baseColor,
            Color sheenColor,
            float smoothness,
            float diffuseRoughness,
            float silkSpecularBoost,
            float anisotropy,
            float anisotropyRotation,
            float fuzzWeight,
            float fuzzRoughness,
            float weaveScale,
            float weaveStrength)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (mat == null)
            {
                mat = new Material(fabricShader) { name = Path.GetFileNameWithoutExtension(assetPath) };
                AssetDatabase.CreateAsset(mat, assetPath);
            }
            else
            {
                mat.shader = fabricShader;
            }

            mat.SetFloat("_FabricType", 1.0f); // Silk
            mat.SetFloat("_Cull", 0.0f);       // Double-sided
            mat.SetFloat("_ReceiveShadows", 1.0f);
            mat.SetFloat("_ReceiveSSR", 0.0f);
            mat.SetFloat("_ReceiveDecals", 1.0f);

            mat.SetColor("_BaseColor", baseColor);
            mat.SetColor("_Color", baseColor);
            mat.SetVector("_BaseMap_ST", new Vector4(1.0f, 1.0f, 0.0f, 0.0f));
            mat.SetFloat("_Smoothness", smoothness);
            mat.SetFloat("_DiffuseRoughness", diffuseRoughness);
            mat.SetFloat("_OcclusionStrength", 1.0f);
            mat.SetFloat("_BumpScale", 1.0f);
            mat.SetColor("_EmissionColor", Color.black);

            mat.SetColor("_SheenColor", sheenColor);
            mat.SetFloat("_FuzzWeight", fuzzWeight);
            mat.SetFloat("_FuzzRoughness", fuzzRoughness);
            mat.SetFloat("_Anisotropy", anisotropy);
            mat.SetFloat("_AnisotropyRotation", anisotropyRotation);
            mat.SetFloat("_SilkSpecularBoost", silkSpecularBoost);

            mat.SetFloat("_UseThreadMap", 0.0f);
            mat.SetFloat("_UseFuzzMap", 0.0f);
            mat.SetFloat("_UseProceduralWeave", 1.0f);
            mat.SetFloat("_ProceduralWeaveScale", weaveScale);
            mat.SetFloat("_ProceduralWeaveStrength", weaveStrength);

            mat.doubleSidedGI = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateLitMaterial(
            string assetPath,
            Shader shader,
            Color baseColor,
            float metallic,
            float smoothness)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (mat == null)
            {
                mat = new Material(shader) { name = Path.GetFileNameWithoutExtension(assetPath) };
                AssetDatabase.CreateAsset(mat, assetPath);
            }
            else
            {
                mat.shader = shader;
            }

            mat.SetColor("_BaseColor", baseColor);
            mat.SetColor("_Color", baseColor);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void CreateOrUpdateStudioVolumeProfile()
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                profile.name = "FabricLookDev_StudioVolume";
                AssetDatabase.CreateAsset(profile, VolumeProfilePath);
            }

            var hdriCubemap = AssetDatabase.LoadAssetAtPath<Cubemap>(HdriCubemapPath);

            var sky = GetOrAddVolumeComponent<SkySettingsVolume>(profile);
            sky.active = true;
            sky.skyType.overrideState = true;
            sky.skyType.value = hdriCubemap != null ? SkyType.HDRI : SkyType.None;
            sky.updateMode.overrideState = true;
            sky.updateMode.value = SkyUpdateMode.OnChanged;

            if (hdriCubemap != null)
            {
                var hdri = GetOrAddVolumeComponent<HDRISkyVolume>(profile);
                hdri.active = true;
                hdri.skyCubemap.overrideState = true;
                hdri.skyCubemap.value = hdriCubemap;
                hdri.skyIntensityMode.overrideState = true;
                hdri.skyIntensityMode.value = SkyIntensityMode.Exposure;
                hdri.exposure.overrideState = true;
                hdri.exposure.value = -0.85f;
                hdri.multiplier.overrideState = true;
                hdri.multiplier.value = 1.0f;
                hdri.rotation.overrideState = true;
                hdri.rotation.value = 35.0f;
            }

            var exposure = GetOrAddVolumeComponent<AutoExposure>(profile);
            exposure.active = true;
            exposure.enabled.overrideState = true;
            exposure.enabled.value = true;
            exposure.exposureMode.overrideState = true;
            exposure.exposureMode.value = AutoExposureExposureMode.Fixed;
            exposure.fixedExposure.overrideState = true;
            exposure.fixedExposure.value = 0.0f;
            exposure.mode.overrideState = true;
            exposure.mode.value = AutoExposureMode.Manual;
            exposure.manualEV100.overrideState = true;
            exposure.manualEV100.value = 0.0f;
            exposure.exposureCompensation.overrideState = true;
            exposure.exposureCompensation.value = 1.0f;

            var tonemap = GetOrAddVolumeComponent<Tonemapping>(profile);
            tonemap.active = true;
            tonemap.mode.overrideState = true;
            tonemap.mode.value = TonemappingMode.ACES;

            var bloom = GetOrAddVolumeComponent<Bloom>(profile);
            bloom.active = false;
            bloom.intensity.overrideState = true;
            bloom.intensity.value = 0.0f;

            var lumen = GetOrAddVolumeComponent<LumenIndirectDiffuse>(profile);
            lumen.active = true;
            lumen.enabled.overrideState = true;
            lumen.enabled.value = false;

            EditorUtility.SetDirty(profile);
        }

        private static T GetOrAddVolumeComponent<T>(VolumeProfile profile) where T : VolumeComponent
        {
            if (profile.TryGet<T>(out var existing) && existing != null)
                return existing;

            var comp = profile.Add<T>(overrides: true);
            comp.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy;
            AssetDatabase.AddObjectToAsset(comp, profile);
            EditorUtility.SetDirty(profile);
            return comp;
        }

        private static void CreateStudioLight(
            Transform parent,
            string name,
            LightType type,
            Vector3 pos,
            Vector3 target,
            Color color,
            float intensity,
            float range,
            float spotAngle)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            if (type == LightType.Spot)
                go.transform.LookAt(target);
            var light = go.AddComponent<Light>();
            light.type = type;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            light.spotAngle = spotAngle;
            light.shadows = LightShadows.None;
            go.AddComponent<VividAdditionalLightData>();
        }

        private static void CreateBox(Transform parent, string name, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            Object.DestroyImmediate(go.GetComponent<Collider>());
        }

        private static void CreateCylinder(Transform parent, string name, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            Object.DestroyImmediate(go.GetComponent<Collider>());
        }

        private static Transform CreateCameraRig(Transform parent, string name, Vector3 position, Vector3 lookTarget)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = position;
            go.transform.LookAt(lookTarget);
            return go.transform;
        }

        private static TextMeshPro CreateStudioLabel(
            Transform parent,
            string name,
            Vector3 pos,
            string text,
            float fontSize,
            Material tmpMat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.identity;

            var tmp = go.AddComponent<TextMeshPro>();
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = new Color(0.86f, 0.88f, 0.92f, 1.0f);
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.rectTransform.sizeDelta = new Vector2(4.0f, 1.0f);
            if (tmpMat != null)
                tmp.fontSharedMaterial = tmpMat;
            return tmp;
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / Mathf.Max(edge1 - edge0, 1e-5f));
            return t * t * (3.0f - 2.0f * t);
        }

        private static void EnsureFolder(string assetPath)
        {
            if (AssetDatabase.IsValidFolder(assetPath))
                return;

            var parent = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            var folderName = Path.GetFileName(assetPath);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
                EnsureFolder(parent);

            if (!string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(folderName))
                AssetDatabase.CreateFolder(parent, folderName);
        }
    }
}
