using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Samples.FabricLookDev.Editor
{
    /// <summary>
    /// Builds the VividRP Sheer Stocking LookDev studio scene showcasing <c>VividRP/Material/Fabric/StockingSlab</c>
    /// (Phase 1 deferred Skin + Burley Inline SSS + Beer-Lambert Denier nylon/silk hosiery):
    ///   - 01: 15D Ultra-Sheer Black Silk Hose (warm luminous skin center, crisp dark rim, classic back seam)
    ///   - 02: 40D Classic Semi-Sheer Black (iconic 40D smoky-sheer transition & anisotropic nylon highlight)
    ///   - 03: 80D Opaque Velvet Espresso Tights (rich matte velvet-tights density with soft fuzz rim)
    ///   - 04: 25D Sheer Black Floral Lace (ornamental diamond trellis + floral lace medallion over sheer base)
    ///   - 05: 8D Oil Gloss Black (open knit with a narrow longitudinal glint over pale skin)
    /// </summary>
    public static partial class StockingLookDevSceneBuilder
    {
        private const string PackageRoot = "Packages/com.vivid.render-pipelines/Samples/FabricLookDev";
        private const string MeshesRoot = PackageRoot + "/Meshes";
        private const string MaterialsRoot = PackageRoot + "/Materials";
        private const string ScenePath = PackageRoot + "/StockingLookDev.unity";
        private const string OilGlossMaterialPath = MaterialsRoot + "/Stocking_05_8D_OilGlossBlack.mat";
        private const string OilGlossStation = "Station05_8D_OilGlossBlack";
        private const string OilGlossRig = "Rig_8D_OilGloss_CloseUp";
        private const string OverviewRig = "Rig_Overview";
        private const string LegFormMeshAssetPath = MeshesRoot + "/StockingLegForm.asset";
        private const string SwatchSphereMeshAssetPath = MeshesRoot + "/SilkSwatchSphere.asset";
        private const string VolumeProfilePath = PackageRoot + "/StockingLookDev_StudioVolume.asset";
        private const string HdriCubemapPath = "Packages/com.vivid.render-pipelines/Editor/SceneTemplates/Indoors/Textures/white_studio_02_4k.exr";
        private const string TmpMaterialPath = "Packages/com.vivid.render-pipelines/Samples/FurLookDev/Materials/Studio_TMP_SDF.mat";

        [MenuItem("VividRP/Fabric/Build StockingLookDev Studio Scene")]
        public static void BuildStudioScene()
        {
            EnsureFolder(PackageRoot);
            EnsureFolder(MeshesRoot);
            EnsureFolder(MaterialsRoot);

            var standardShader = Shader.Find("VividRP/Material/StandardLitSlab");
            var stockingShader = Shader.Find("VividRP/Material/Fabric/StockingSlab");
            if (standardShader == null || stockingShader == null)
            {
                Debug.LogError("[StockingLookDev] Required shaders VividRP/Material/StandardLitSlab or VividRP/Material/Fabric/StockingSlab not found.");
                return;
            }

            CreateOrUpdateLegFormMesh(LegFormMeshAssetPath);

            var matWall = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FabricStudio_Wall.mat", standardShader,
                new Color(0.14f, 0.15f, 0.17f, 1.0f), metallic: 0.0f, smoothness: 0.12f);
            var matFloor = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FabricStudio_Floor.mat", standardShader,
                new Color(0.18f, 0.19f, 0.21f, 1.0f), metallic: 0.0f, smoothness: 0.22f);
            var matPlinth = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FabricStudio_Plinth.mat", standardShader,
                new Color(0.08f, 0.085f, 0.095f, 1.0f), metallic: 0.05f, smoothness: 0.28f);
            var matBrass = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/FabricStudio_BrushedBrass.mat", standardShader,
                new Color(0.76f, 0.62f, 0.36f, 1.0f), metallic: 0.92f, smoothness: 0.72f);

            // Warm natural human skin base shared by the original four comparisons
            var skinBase = new Color(0.80f, 0.59f, 0.48f, 1.0f);

            // 01: 15D Ultra-Sheer Black Silk Hose (with subtle couture back seam)
            CreateOrUpdateStockingMaterial(
                MaterialsRoot + "/Stocking_01_15D_UltraSheerBlack.mat",
                stockingShader,
                skinColor: skinBase,
                denier: 15.0f,
                rimThicknessPower: 1.05f,
                stretchFactor: 0.12f,
                stockingColor: new Color(0.020f, 0.020f, 0.026f, 1.0f),
                sheenColor: new Color(0.58f, 0.58f, 0.66f, 1.0f),
                smoothness: 0.72f,
                specularBoost: 0.78f,
                anisotropy: 0.74f,
                fuzzWeight: 0.36f,
                fuzzRoughness: 0.42f,
                knitScale: 165.0f,
                knitStrength: 0.10f,
                patternMode: 1, // Back Seam
                patternScale: 14.0f,
                patternWeight: 0.92f,
                patternColor: new Color(0.014f, 0.014f, 0.018f, 1.0f));

            // 02: 40D Classic Semi-Sheer Black
            CreateOrUpdateStockingMaterial(
                MaterialsRoot + "/Stocking_02_40D_ClassicBlack.mat",
                stockingShader,
                skinColor: skinBase,
                denier: 40.0f,
                rimThicknessPower: 1.0f,
                stretchFactor: 0.08f,
                stockingColor: new Color(0.018f, 0.018f, 0.024f, 1.0f),
                sheenColor: new Color(0.48f, 0.50f, 0.58f, 1.0f),
                smoothness: 0.62f,
                specularBoost: 0.68f,
                anisotropy: 0.68f,
                fuzzWeight: 0.46f,
                fuzzRoughness: 0.46f,
                knitScale: 155.0f,
                knitStrength: 0.12f,
                patternMode: 0, // Plain Sheer
                patternScale: 14.0f,
                patternWeight: 0.0f,
                patternColor: new Color(0.015f, 0.015f, 0.020f, 1.0f));

            // 03: 80D Opaque Matte Velvet Tights (Deep Espresso)
            CreateOrUpdateStockingMaterial(
                MaterialsRoot + "/Stocking_03_80D_OpaqueVelvet.mat",
                stockingShader,
                skinColor: skinBase,
                denier: 82.0f,
                rimThicknessPower: 0.95f,
                stretchFactor: 0.0f,
                stockingColor: new Color(0.048f, 0.028f, 0.024f, 1.0f),
                sheenColor: new Color(0.36f, 0.27f, 0.24f, 1.0f),
                smoothness: 0.30f,
                specularBoost: 0.34f,
                anisotropy: 0.28f,
                fuzzWeight: 0.62f,
                fuzzRoughness: 0.56f,
                knitScale: 140.0f,
                knitStrength: 0.14f,
                patternMode: 0,
                patternScale: 14.0f,
                patternWeight: 0.0f,
                patternColor: new Color(0.035f, 0.020f, 0.018f, 1.0f));

            // 04: 25D Sheer Black Floral Lace
            CreateOrUpdateStockingMaterial(
                MaterialsRoot + "/Stocking_04_25D_FloralLace.mat",
                stockingShader,
                skinColor: skinBase,
                denier: 24.0f,
                rimThicknessPower: 1.02f,
                stretchFactor: 0.10f,
                stockingColor: new Color(0.020f, 0.020f, 0.028f, 1.0f),
                sheenColor: new Color(0.55f, 0.56f, 0.64f, 1.0f),
                smoothness: 0.66f,
                specularBoost: 0.72f,
                anisotropy: 0.64f,
                fuzzWeight: 0.42f,
                fuzzRoughness: 0.42f,
                knitScale: 165.0f,
                knitStrength: 0.09f,
                patternMode: 3, // Floral Lace Motif
                patternScale: 9.0f,
                patternWeight: 0.95f,
                patternColor: new Color(0.015f, 0.015f, 0.022f, 1.0f));

            CreateOrUpdateOilGlossMaterial(stockingShader);
            CreateOrUpdateStudioVolumeProfile();
            AssetDatabase.SaveAssets();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var legFormMesh = AssetDatabase.LoadAssetAtPath<Mesh>(LegFormMeshAssetPath);
            var sphereMesh = AssetDatabase.LoadAssetAtPath<Mesh>(SwatchSphereMeshAssetPath);
            var volumeProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            matWall = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_Wall.mat");
            matFloor = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_Floor.mat");
            matPlinth = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_Plinth.mat");
            matBrass = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_BrushedBrass.mat");
            var mat01 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Stocking_01_15D_UltraSheerBlack.mat");
            var mat02 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Stocking_02_40D_ClassicBlack.mat");
            var mat03 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Stocking_03_80D_OpaqueVelvet.mat");
            var mat04 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Stocking_04_25D_FloralLace.mat");
            var mat05 = AssetDatabase.LoadAssetAtPath<Material>(OilGlossMaterialPath);
            var tmpMat = AssetDatabase.LoadAssetAtPath<Material>(TmpMaterialPath);

            var studioRoot = new GameObject("StockingLookDev_Studio");

            // 1. Studio Enclosure
            var room = new GameObject("StudioRoom");
            room.transform.SetParent(studioRoot.transform, false);
            CreateBox(room.transform, "Floor", new Vector3(0.0f, -0.05f, 0.0f), new Vector3(8.0f, 0.1f, 6.0f), matFloor);
            CreateBox(room.transform, "Ceiling", new Vector3(0.0f, 3.45f, 0.0f), new Vector3(8.0f, 0.1f, 6.0f), matWall);
            CreateBox(room.transform, "BackWall", new Vector3(0.0f, 1.7f, 2.0f), new Vector3(8.0f, 3.5f, 0.1f), matWall);
            CreateBox(room.transform, "FrontWall", new Vector3(0.0f, 1.7f, -3.5f), new Vector3(8.0f, 3.5f, 0.1f), matWall);
            CreateBox(room.transform, "LeftWall", new Vector3(-4.0f, 1.7f, 0.0f), new Vector3(0.1f, 3.5f, 6.0f), matWall);
            CreateBox(room.transform, "RightWall", new Vector3(4.0f, 1.7f, 0.0f), new Vector3(0.1f, 3.5f, 6.0f), matWall);

            // 2. Global Volume
            var volGo = new GameObject("Studio_GlobalVolume");
            volGo.transform.SetParent(studioRoot.transform, false);
            var volume = volGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 10.0f;
            volume.sharedProfile = volumeProfile;

            // 3. Studio Lighting (Oblique key + vertical softbox for longitudinal nylon highlight + dual rim lights for fuzz sheen)
            var lightsRoot = new GameObject("StudioLights");
            lightsRoot.transform.SetParent(studioRoot.transform, false);

            CreateStudioLight(
                lightsRoot.transform,
                "KeyLight_ObliqueRight",
                LightType.Spot,
                new Vector3(2.20f, 1.95f, -1.65f),
                new Vector3(0.0f, 0.78f, 0.0f),
                new Color(1.0f, 0.96f, 0.92f),
                intensity: 30.0f,
                range: 12.0f,
                spotAngle: 86.0f);

            // Tall vertical studio strip softbox on left — produces signature vertical silk-hose specular band!
            var stripBoxGo = new GameObject("StripSoftbox_FrontLeft");
            stripBoxGo.transform.SetParent(lightsRoot.transform, false);
            stripBoxGo.transform.position = new Vector3(-1.35f, 1.18f, -1.50f);
            stripBoxGo.transform.LookAt(new Vector3(0.0f, 0.78f, 0.0f));
            var stripBox = stripBoxGo.AddComponent<Light>();
            stripBox.type = LightType.Rectangle;
            stripBox.areaSize = new Vector2(0.45f, 1.50f);
            stripBox.color = new Color(0.96f, 0.98f, 1.0f);
            stripBox.intensity = 12.0f;
            stripBox.range = 10.0f;
            stripBox.shadows = LightShadows.None;
            stripBoxGo.AddComponent<VividAdditionalLightData>();

            // Grazing back-left & back-right rim lights to ignite the grazing nylon fuzz rim
            CreateStudioLight(
                lightsRoot.transform,
                "RimLight_BackLeft",
                LightType.Spot,
                new Vector3(-2.15f, 1.55f, 1.15f),
                new Vector3(-0.20f, 0.78f, 0.0f),
                new Color(0.90f, 0.94f, 1.0f),
                intensity: 28.0f,
                range: 10.0f,
                spotAngle: 84.0f);

            CreateStudioLight(
                lightsRoot.transform,
                "RimLight_BackRight",
                LightType.Spot,
                new Vector3(2.15f, 1.55f, 1.15f),
                new Vector3(0.20f, 0.78f, 0.0f),
                new Color(1.0f, 0.93f, 0.86f),
                intensity: 26.0f,
                range: 10.0f,
                spotAngle: 84.0f);

            // 4. Shallow arc with the oil gloss sample facing the overview camera.
            CreateStockingStation(
                studioRoot.transform, "Station01_15D_UltraSheer",
                new Vector3(-1.26f, 0.0f, 0.14f), yawDeg: 10.0f,
                legFormMesh, sphereMesh, matPlinth, matBrass, mat01);
            CreateStockingStation(
                studioRoot.transform, "Station02_40D_ClassicBlack",
                new Vector3(-0.63f, 0.0f, -0.01f), yawDeg: 5.0f,
                legFormMesh, sphereMesh, matPlinth, matBrass, mat02);
            CreateStockingStation(
                studioRoot.transform, OilGlossStation,
                new Vector3(0.0f, 0.0f, -0.06f), yawDeg: 0.0f,
                legFormMesh, sphereMesh, matPlinth, matBrass, mat05);
            CreateStockingStation(
                studioRoot.transform, "Station03_80D_OpaqueVelvet",
                new Vector3(0.63f, 0.0f, -0.01f), yawDeg: -5.0f,
                legFormMesh, sphereMesh, matPlinth, matBrass, mat03);
            CreateStockingStation(
                studioRoot.transform, "Station04_25D_FloralLace",
                new Vector3(1.26f, 0.0f, 0.14f), yawDeg: -10.0f,
                legFormMesh, sphereMesh, matPlinth, matBrass, mat04);

            // 5. Camera Rigs + Main Camera
            var rigsRoot = new GameObject("CameraRigs");
            rigsRoot.transform.SetParent(studioRoot.transform, false);

            var overviewRig = CreateCameraRig(
                rigsRoot.transform, OverviewRig,
                new Vector3(0.0f, 0.86f, -3.01f),
                new Vector3(0.0f, 0.64f, 0.0f));
            CreateCameraRig(
                rigsRoot.transform, "Rig_Sheer15D_40D_CloseUp",
                new Vector3(-1.15f, 0.84f, -1.66f),
                new Vector3(-1.15f, 0.745f, 0.0f));
            CreateCameraRig(
                rigsRoot.transform, "Rig_80D_Lace_CloseUp",
                new Vector3(1.18f, 0.84f, -1.66f),
                new Vector3(1.18f, 0.745f, 0.0f));
            CreateCameraRig(
                rigsRoot.transform, "Rig_LaceMacro",
                new Vector3(1.02f, 0.84f, -0.60f),
                new Vector3(1.26f, 0.78f, 0.14f));
            CreateCameraRig(
                rigsRoot.transform, OilGlossRig,
                new Vector3(0.0f, 1.03f, -0.435f),
                new Vector3(-0.07f, 0.85f, -0.115f)).Rotate(0.0f, 0.0f, -40.0f);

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
            Debug.Log("[StockingLookDev] Successfully built and saved " + ScenePath);
        }

        [MenuItem("VividRP/Fabric/Stocking LookDev/Overview")]
        private static void FrameOverview() => FrameStockingRig(OverviewRig);

        [MenuItem("VividRP/Fabric/Stocking LookDev/8D Oil Gloss Close-Up")]
        private static void FrameOilGloss() => FrameStockingRig(OilGlossRig);

        private static void FrameStockingRig(string rigName)
        {
            var scene = SceneManager.GetActiveScene();
            var studio = scene.path == ScenePath ? GetStockingStudio(scene) : null;
            var camera = studio?.Find("Main Camera")?.GetComponent<Camera>();
            var rig = studio?.Find("CameraRigs/" + rigName);
            if (camera == null || rig == null)
            {
                Debug.LogWarning("[StockingLookDev] Open the StockingLookDev studio scene first.");
                return;
            }

            camera.transform.SetPositionAndRotation(rig.position, rig.rotation);
            camera.GetComponent<VividAdditionalCameraData>().ResetPostProcessingHistory();
            EditorApplication.QueuePlayerLoopUpdate();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }

        private static Transform GetStockingStudio(Scene scene)
        {
            foreach (var root in scene.GetRootGameObjects())
                if (root.name == "StockingLookDev_Studio")
                    return root.transform;
            return null;
        }

        private static void CreateStockingStation(
            Transform parent,
            string name,
            Vector3 position,
            float yawDeg,
            Mesh legFormMesh,
            Mesh sphereMesh,
            Material matPlinth,
            Material matBrass,
            Material matStocking)
        {
            var station = new GameObject(name);
            station.transform.SetParent(parent, false);
            station.transform.localPosition = position;
            station.transform.localRotation = Quaternion.Euler(0.0f, yawDeg, 0.0f);

            const float plinthHeight = 0.30f;
            CreateBox(station.transform, "Plinth", new Vector3(0.0f, plinthHeight * 0.5f, 0.0f), new Vector3(0.58f, plinthHeight, 0.44f), matPlinth);

            // Brass mounting collar at base of mannequin leg form
            CreateCylinder(
                station.transform, "BaseCollar",
                new Vector3(-0.07f, plinthHeight + 0.018f, 0.02f),
                new Vector3(0.16f, 0.018f, 0.16f), matBrass);

            var legGo = new GameObject("StockingLegForm");
            legGo.transform.SetParent(station.transform, false);
            legGo.transform.localPosition = new Vector3(-0.07f, plinthHeight + 0.032f, 0.02f);
            var legMf = legGo.AddComponent<MeshFilter>();
            legMf.sharedMesh = legFormMesh;
            var legMr = legGo.AddComponent<MeshRenderer>();
            legMr.sharedMaterial = matStocking;

            // Brass cap ring at top of mannequin form
            CreateCylinder(
                station.transform, "TopCap",
                new Vector3(-0.07f, plinthHeight + 0.032f + 0.86f, 0.02f),
                new Vector3(0.285f, 0.015f, 0.285f), matBrass);

            if (sphereMesh != null)
            {
                const float sphereRadius = 0.125f;
                CreateCylinder(
                    station.transform, "SwatchRing",
                    new Vector3(0.17f, plinthHeight + 0.012f, -0.09f),
                    new Vector3(0.10f, 0.012f, 0.10f), matBrass);

                var sphereGo = new GameObject("StockingSwatchSphere");
                sphereGo.transform.SetParent(station.transform, false);
                sphereGo.transform.localPosition = new Vector3(0.17f, plinthHeight + sphereRadius + 0.012f, -0.09f);
                sphereGo.transform.localScale = Vector3.one * (sphereRadius * 2.0f);
                var sphereMf = sphereGo.AddComponent<MeshFilter>();
                sphereMf.sharedMesh = sphereMesh;
                var sphereMr = sphereGo.AddComponent<MeshRenderer>();
                sphereMr.sharedMaterial = matStocking;
            }
        }

        /// <summary>
        /// Generates a smooth sculpted anatomical calf/thigh mannequin form (height 0.86 m) with
        /// continuous circumferential U (u = 0 front, u = 0.5 back seam) and smooth tangents for
        /// clean Beer-Lambert grazing thickening and longitudinal anisotropic silk-hose sheen.
        /// </summary>
        private static void CreateOrUpdateLegFormMesh(string assetPath)
        {
            const int slices = 72;
            const int rings = 64;
            const float height = 0.86f;

            int vertCount = (rings + 1) * (slices + 1);
            var vertices = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            var tangents = new Vector4[vertCount];
            var triangles = new int[rings * slices * 6];

            int idx = 0;
            for (int r = 0; r <= rings; r++)
            {
                float v = (float)r / rings;
                float y = v * height;

                // Anatomical ankle -> sculpted calf -> tapered knee -> upper thigh profile
                float radius = EvaluateLegRadius(v);
                float zOffset = EvaluateLegCenterZ(v);

                for (int s = 0; s <= slices; s++)
                {
                    float u = (float)s / slices;
                    // u = 0 faces -Z (front toward camera), u = 0.5 faces +Z (back seam)
                    float phi = u * Mathf.PI * 2.0f;
                    float sinP = Mathf.Sin(phi);
                    float cosP = Mathf.Cos(phi);

                    // Subtle natural cross-section ovality (slightly deeper front-to-back in calf)
                    float rx = radius * 0.94f;
                    float rz = radius * 1.04f;
                    vertices[idx] = new Vector3(sinP * rx, y, -cosP * rz + zOffset);
                    uvs[idx] = new Vector2(u, v);

                    // Circumferential knit tangent (dP/du)
                    Vector3 t = new Vector3(cosP * rx, 0.0f, sinP * rz).normalized;
                    tangents[idx] = new Vector4(t.x, t.y, t.z, 1.0f);
                    idx++;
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

                    // Outward-facing normals
                    triangles[tIdx++] = i00;
                    triangles[tIdx++] = i01;
                    triangles[tIdx++] = i10;

                    triangles[tIdx++] = i10;
                    triangles[tIdx++] = i01;
                    triangles[tIdx++] = i11;
                }
            }

            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            bool isNew = mesh == null;
            if (isNew)
                mesh = new Mesh { name = "StockingLegForm" };
            else
                mesh.Clear();

            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            // U=0 and U=1 are split for texturing. Keep the front-facing seam smooth so a
            // narrow anisotropic highlight can cross it without dropping out.
            var normals = mesh.normals;
            for (int r = 0; r <= rings; r++)
            {
                int first = r * stride;
                int last = first + slices;
                normals[first] = normals[last] = (normals[first] + normals[last]).normalized;
            }
            mesh.normals = normals;
            mesh.tangents = tangents;
            mesh.RecalculateBounds();

            if (isNew)
                AssetDatabase.CreateAsset(mesh, assetPath);
            else
                EditorUtility.SetDirty(mesh);
        }

        private static float EvaluateLegRadius(float v)
        {
            // v=0 ankle (~0.068), v=0.38 calf bulge (~0.108), v=0.64 knee taper (~0.094), v=1.0 upper thigh (~0.128)
            float baseTaper = Mathf.Lerp(0.066f, 0.126f, v);
            float calfBulge = 0.026f * Mathf.Exp(-Mathf.Pow((v - 0.36f) / 0.17f, 2.0f));
            float kneeIndent = -0.011f * Mathf.Exp(-Mathf.Pow((v - 0.65f) / 0.11f, 2.0f));
            return baseTaper + calfBulge + kneeIndent;
        }

        private static float EvaluateLegCenterZ(float v)
        {
            // Subtle organic S-curve along vertical axis (calf projects slightly back +Z, knee gently forward -Z)
            return 0.018f * Mathf.Exp(-Mathf.Pow((v - 0.36f) / 0.18f, 2.0f))
                 - 0.012f * Mathf.Exp(-Mathf.Pow((v - 0.66f) / 0.14f, 2.0f));
        }

        private static void CreateOrUpdateOilGlossMaterial(Shader shader)
        {
            // U runs around the form. Negative anisotropy puts the broad axis along V, leaving
            // a narrow reflection across the leg while following its changing slope lengthwise.
            CreateOrUpdateStockingMaterial(
                OilGlossMaterialPath, shader,
                skinColor: new Color(0.99f, 0.835f, 0.83f, 1.0f),
                denier: 8.0f,
                rimThicknessPower: 4.0f,
                stretchFactor: 0.14f,
                stockingColor: new Color(0.018f, 0.014f, 0.045f, 1.0f),
                sheenColor: new Color(0.90f, 0.89f, 0.93f, 1.0f),
                smoothness: 0.42f,
                specularBoost: 0.98f,
                anisotropy: -0.935f,
                fuzzWeight: 0.04f,
                fuzzRoughness: 0.42f,
                knitScale: 240.0f,
                knitStrength: 0.35f,
                patternMode: 0,
                patternScale: 14.0f,
                patternWeight: 0.0f,
                patternColor: new Color(0.015f, 0.015f, 0.020f, 1.0f),
                oilGloss: 1.0f);
        }

        private static Material CreateOrUpdateStockingMaterial(
            string assetPath,
            Shader shader,
            Color skinColor,
            float denier,
            float rimThicknessPower,
            float stretchFactor,
            Color stockingColor,
            Color sheenColor,
            float smoothness,
            float specularBoost,
            float anisotropy,
            float fuzzWeight,
            float fuzzRoughness,
            float knitScale,
            float knitStrength,
            int patternMode,
            float patternScale,
            float patternWeight,
            Color patternColor,
            float oilGloss = 0.0f)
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

            mat.SetFloat("_Cull", 2.0f);
            mat.SetFloat("_ReceiveShadows", 1.0f);
            mat.SetFloat("_ReceiveSSR", 0.0f);
            mat.SetFloat("_ReceiveDecals", 1.0f);

            mat.SetFloat("_Denier", denier);
            mat.SetFloat("_DensityScale", 1.0f);
            mat.SetFloat("_RimThicknessPower", rimThicknessPower);
            mat.SetFloat("_StretchFactor", stretchFactor);
            mat.SetColor("_StockingColor", stockingColor);
            mat.SetColor("_Color", stockingColor);
            mat.SetColor("_SheenColor", sheenColor);
            mat.SetFloat("_Smoothness", smoothness);
            mat.SetFloat("_SilkSpecularBoost", specularBoost);
            mat.SetFloat("_OilGloss", oilGloss);
            mat.SetFloat("_Anisotropy", anisotropy);
            mat.SetFloat("_AnisotropyRotation", 0.0f);
            mat.SetFloat("_FuzzWeight", fuzzWeight);
            mat.SetFloat("_FuzzRoughness", fuzzRoughness);

            mat.SetFloat("_UseProceduralKnit", 1.0f);
            mat.SetFloat("_ProceduralKnitScale", knitScale);
            mat.SetFloat("_ProceduralKnitStrength", knitStrength);
            mat.SetFloat("_ProceduralPatternMode", patternMode);
            mat.SetFloat("_ProceduralPatternScale", patternScale);
            mat.SetFloat("_ProceduralPatternWeight", patternWeight);
            mat.SetFloat("_PatternMapStrength", 0.0f);
            mat.SetColor("_PatternColor", patternColor);

            mat.SetColor("_SkinColor", skinColor);
            mat.SetVector("_BaseMap_ST", new Vector4(1.0f, 1.0f, 0.0f, 0.0f));
            mat.SetFloat("_BumpScale", 1.0f);
            mat.SetFloat("_SkinRoughness", 0.46f);
            mat.SetFloat("_SkinIor", 1.40f);
            mat.SetFloat("_SubsurfaceWeight", 0.90f);
            mat.SetColor("_SubsurfaceColor", new Color(0.92f, 0.56f, 0.44f, 1.0f));
            mat.SetFloat("_SubsurfaceRadiusMm", 4.6f);
            mat.SetVector("_SubsurfaceRadiusScale", new Vector4(1.0f, 0.35f, 0.19f, 0.0f));
            mat.SetFloat("_SubsurfaceTransmission", 0.30f);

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
                profile.name = "StockingLookDev_StudioVolume";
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
                hdri.exposure.value = -1.0f;
                hdri.multiplier.overrideState = true;
                hdri.multiplier.value = 1.0f;
                hdri.rotation.overrideState = true;
                hdri.rotation.value = 25.0f;
            }

            var exposure = GetOrAddVolumeComponent<AutoExposure>(profile);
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
