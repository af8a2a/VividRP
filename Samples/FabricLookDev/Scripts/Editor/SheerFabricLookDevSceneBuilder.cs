using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Samples.FabricLookDev.Editor
{
    /// <summary>
    /// Builds the VividRP Phase 2 Sheer Fabric LookDev studio scene showcasing
    /// <c>VividRP/Material/Fabric/SheerFabric</c> (back-face-first two-pass forward transparency,
    /// grazing opacity thickening, backlit translucency, anisotropic silk specular, grazing sheen,
    /// and distance-aware _OpaqueColorPyramid micro-scatter blur):
    ///   - 01: Bridal Pearl Organza Veil
    ///   - 02: Iridescent Aurora Organza (Cyan-Lavender x Rose-Gold)
    ///   - 03: Crimson Silk Chiffon (Tinted Transmission + Ruby Backlit Glow)
    ///   - 04: Black Embroidered Floral Tulle Veil
    /// </summary>
    public static class SheerFabricLookDevSceneBuilder
    {
        private const string PackageRoot = "Packages/com.vivid.render-pipelines/Samples/FabricLookDev";
        private const string MeshesRoot = PackageRoot + "/Meshes";
        private const string MaterialsRoot = PackageRoot + "/Materials";
        private const string ScenePath = PackageRoot + "/SheerFabricLookDev.unity";
        private const string DrapeMeshAssetPath = MeshesRoot + "/SilkDrapeCurtain.asset";
        private const string SwatchSphereMeshAssetPath = MeshesRoot + "/SilkSwatchSphere.asset";
        private const string VolumeProfilePath = PackageRoot + "/SheerFabricLookDev_StudioVolume.asset";
        private const string HdriCubemapPath = "Packages/com.vivid.render-pipelines/Editor/SceneTemplates/Indoors/Textures/white_studio_02_4k.exr";

        [MenuItem("VividRP/Fabric/Build SheerFabricLookDev Studio Scene")]
        public static void BuildStudioScene()
        {
            EnsureFolder(PackageRoot);
            EnsureFolder(MeshesRoot);
            EnsureFolder(MaterialsRoot);

            var standardShader = Shader.Find("VividRP/Material/StandardLitSlab");
            var sheerShader = Shader.Find("VividRP/Material/Fabric/SheerFabric");
            if (standardShader == null || sheerShader == null)
            {
                Debug.LogError("[SheerFabricLookDev] Required shaders VividRP/Material/StandardLitSlab or VividRP/Material/Fabric/SheerFabric not found.");
                return;
            }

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

            // Behind-the-veil high-contrast reference prop materials (so transparency, blur & tint read immediately)
            var matIvoryPillar = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/SheerRef_IvoryCeramic.mat", standardShader,
                new Color(0.86f, 0.82f, 0.76f, 1.0f), metallic: 0.0f, smoothness: 0.45f);
            var matDarkBand = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/SheerRef_CharcoalBand.mat", standardShader,
                new Color(0.09f, 0.10f, 0.12f, 1.0f), metallic: 0.15f, smoothness: 0.55f);
            var matWarmBeacon = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/SheerRef_WarmBeacon.mat", standardShader,
                new Color(1.0f, 0.88f, 0.72f, 1.0f), metallic: 0.0f, smoothness: 0.35f,
                emission: new Color(2.4f, 1.85f, 1.25f, 1.0f));

            // 01: Bridal Pearl Organza Veil
            CreateOrUpdateSheerMaterial(
                MaterialsRoot + "/Sheer_01_BridalPearlOrganza.mat",
                sheerShader,
                baseColor: new Color(0.92f, 0.90f, 0.86f, 1.0f),
                sheenColor: new Color(1.00f, 0.98f, 0.94f, 1.0f),
                baseOpacity: 0.12f,
                rimOpacityPower: 1.45f,
                maxOpacity: 0.88f,
                smoothness: 0.82f,
                specularBoost: 0.78f,
                anisotropy: 0.72f,
                fuzzWeight: 0.62f,
                fuzzRoughness: 0.34f,
                translucencyStrength: 0.52f,
                translucencyTint: new Color(1.0f, 0.96f, 0.90f, 1.0f),
                translucencyFocus: 0.55f,
                backgroundBlur: 0.28f,
                transmissionTint: new Color(1.0f, 0.99f, 0.97f, 1.0f),
                transmissionTintStrength: 0.10f,
                weaveScale: 195.0f,
                weaveStrength: 0.05f,
                patternMode: 0,
                patternScale: 14.0f,
                patternOpacity: 0.0f,
                patternColor: Color.white);

            // 02: Iridescent Aurora Organza (Ice Cyan-Lavender x Rose-Gold Grazing Sheen)
            CreateOrUpdateSheerMaterial(
                MaterialsRoot + "/Sheer_02_IridescentAuroraOrganza.mat",
                sheerShader,
                baseColor: new Color(0.24f, 0.56f, 0.74f, 1.0f),
                sheenColor: new Color(1.00f, 0.38f, 0.74f, 1.0f),
                baseOpacity: 0.14f,
                rimOpacityPower: 1.45f,
                maxOpacity: 0.90f,
                smoothness: 0.80f,
                specularBoost: 0.90f,
                anisotropy: 0.75f,
                fuzzWeight: 1.15f,
                fuzzRoughness: 0.26f,
                translucencyStrength: 0.48f,
                translucencyTint: new Color(0.62f, 0.86f, 1.00f, 1.0f),
                translucencyFocus: 0.55f,
                backgroundBlur: 0.22f,
                transmissionTint: new Color(0.76f, 0.90f, 1.00f, 1.0f),
                transmissionTintStrength: 0.32f,
                weaveScale: 195.0f,
                weaveStrength: 0.05f,
                patternMode: 0,
                patternScale: 14.0f,
                patternOpacity: 0.0f,
                patternColor: Color.white);

            // 03: Crimson Silk Chiffon (Tinted Transmission + Glowing Ruby Backlit Translucency)
            CreateOrUpdateSheerMaterial(
                MaterialsRoot + "/Sheer_03_CrimsonSilkChiffon.mat",
                sheerShader,
                baseColor: new Color(0.54f, 0.035f, 0.065f, 1.0f),
                sheenColor: new Color(1.00f, 0.36f, 0.32f, 1.0f),
                baseOpacity: 0.22f,
                rimOpacityPower: 1.30f,
                maxOpacity: 0.92f,
                smoothness: 0.72f,
                specularBoost: 0.78f,
                anisotropy: 0.68f,
                fuzzWeight: 0.55f,
                fuzzRoughness: 0.36f,
                translucencyStrength: 0.72f,
                translucencyTint: new Color(1.00f, 0.24f, 0.18f, 1.0f),
                translucencyFocus: 0.52f,
                backgroundBlur: 0.18f,
                transmissionTint: new Color(0.94f, 0.42f, 0.46f, 1.0f),
                transmissionTintStrength: 0.45f,
                weaveScale: 190.0f,
                weaveStrength: 0.06f,
                patternMode: 0,
                patternScale: 14.0f,
                patternOpacity: 0.0f,
                patternColor: Color.white);

            // 04: Black Embroidered Floral Tulle Veil
            CreateOrUpdateSheerMaterial(
                MaterialsRoot + "/Sheer_04_BlackFloralTulle.mat",
                sheerShader,
                baseColor: new Color(0.04f, 0.04f, 0.05f, 1.0f),
                sheenColor: new Color(0.56f, 0.60f, 0.70f, 1.0f),
                baseOpacity: 0.11f,
                rimOpacityPower: 1.22f,
                maxOpacity: 0.94f,
                smoothness: 0.72f,
                specularBoost: 0.72f,
                anisotropy: 0.62f,
                fuzzWeight: 0.52f,
                fuzzRoughness: 0.40f,
                translucencyStrength: 0.45f,
                translucencyTint: new Color(0.65f, 0.68f, 0.76f, 1.0f),
                translucencyFocus: 0.35f,
                backgroundBlur: 0.12f,
                transmissionTint: new Color(0.70f, 0.72f, 0.76f, 1.0f),
                transmissionTintStrength: 0.30f,
                weaveScale: 200.0f,
                weaveStrength: 0.05f,
                patternMode: 3, // Embroidered Floral Veil
                patternScale: 10.0f,
                patternOpacity: 0.94f,
                patternColor: new Color(0.025f, 0.025f, 0.032f, 1.0f));

            CreateOrUpdateStudioVolumeProfile();
            AssetDatabase.SaveAssets();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var drapeMesh = AssetDatabase.LoadAssetAtPath<Mesh>(DrapeMeshAssetPath);
            var sphereMesh = AssetDatabase.LoadAssetAtPath<Mesh>(SwatchSphereMeshAssetPath);
            var volumeProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            matWall = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_Wall.mat");
            matFloor = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_Floor.mat");
            matPlinth = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_Plinth.mat");
            matBrass = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_BrushedBrass.mat");
            matIvoryPillar = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/SheerRef_IvoryCeramic.mat");
            matDarkBand = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/SheerRef_CharcoalBand.mat");
            matWarmBeacon = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/SheerRef_WarmBeacon.mat");
            var mat01 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Sheer_01_BridalPearlOrganza.mat");
            var mat02 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Sheer_02_IridescentAuroraOrganza.mat");
            var mat03 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Sheer_03_CrimsonSilkChiffon.mat");
            var mat04 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Sheer_04_BlackFloralTulle.mat");

            var studioRoot = new GameObject("SheerFabricLookDev_Studio");

            // 1. Studio Enclosure
            var room = new GameObject("StudioRoom");
            room.transform.SetParent(studioRoot.transform, false);
            CreateBox(room.transform, "Floor", new Vector3(0.0f, -0.05f, 0.0f), new Vector3(8.5f, 0.1f, 6.5f), matFloor);
            CreateBox(room.transform, "Ceiling", new Vector3(0.0f, 3.45f, 0.0f), new Vector3(8.5f, 0.1f, 6.5f), matWall);
            CreateBox(room.transform, "BackWall", new Vector3(0.0f, 1.7f, 2.2f), new Vector3(8.5f, 3.5f, 0.1f), matWall);
            CreateBox(room.transform, "FrontWall", new Vector3(0.0f, 1.7f, -3.5f), new Vector3(8.5f, 3.5f, 0.1f), matWall);
            CreateBox(room.transform, "LeftWall", new Vector3(-4.2f, 1.7f, 0.0f), new Vector3(0.1f, 3.5f, 6.5f), matWall);
            CreateBox(room.transform, "RightWall", new Vector3(4.2f, 1.7f, 0.0f), new Vector3(0.1f, 3.5f, 6.5f), matWall);

            // 2. Global Volume
            var volGo = new GameObject("Studio_GlobalVolume");
            volGo.transform.SetParent(studioRoot.transform, false);
            var volume = volGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 10.0f;
            volume.sharedProfile = volumeProfile;

            // 3. Studio Lighting (Front oblique key + broad softbox + STRONG warm/cool backlights to showcase gossamer translucency!)
            var lightsRoot = new GameObject("StudioLights");
            lightsRoot.transform.SetParent(studioRoot.transform, false);

            CreateStudioLight(
                lightsRoot.transform,
                "KeyLight_ObliqueRight",
                LightType.Spot,
                new Vector3(2.40f, 2.15f, -1.65f),
                new Vector3(0.0f, 0.80f, 0.0f),
                new Color(1.0f, 0.96f, 0.92f),
                intensity: 26.0f,
                range: 12.0f,
                spotAngle: 88.0f);

            var softboxGo = new GameObject("Softbox_UpperLeft");
            softboxGo.transform.SetParent(lightsRoot.transform, false);
            softboxGo.transform.position = new Vector3(-1.55f, 1.90f, -1.60f);
            softboxGo.transform.LookAt(new Vector3(0.0f, 0.80f, 0.0f));
            var softbox = softboxGo.AddComponent<Light>();
            softbox.type = LightType.Rectangle;
            softbox.areaSize = new Vector2(1.40f, 0.70f);
            softbox.color = new Color(0.95f, 0.97f, 1.0f);
            softbox.intensity = 9.0f;
            softbox.range = 10.0f;
            softbox.shadows = LightShadows.None;
            softboxGo.AddComponent<VividAdditionalLightData>();

            // Dedicated warm & cool backlights shining THROUGH the sheer drapes toward the camera
            CreateStudioLight(
                lightsRoot.transform,
                "Backlight_CenterWarm",
                LightType.Spot,
                new Vector3(0.15f, 1.35f, 1.55f),
                new Vector3(0.0f, 0.76f, 0.0f),
                new Color(1.0f, 0.90f, 0.76f),
                intensity: 24.0f,
                range: 10.0f,
                spotAngle: 96.0f);

            CreateStudioLight(
                lightsRoot.transform,
                "Backlight_LeftCool",
                LightType.Spot,
                new Vector3(-1.85f, 1.50f, 1.35f),
                new Vector3(-0.70f, 0.80f, 0.0f),
                new Color(0.86f, 0.94f, 1.0f),
                intensity: 28.0f,
                range: 10.0f,
                spotAngle: 90.0f);

            CreateStudioLight(
                lightsRoot.transform,
                "Backlight_RightWarm",
                LightType.Spot,
                new Vector3(1.85f, 1.50f, 1.35f),
                new Vector3(0.70f, 0.80f, 0.0f),
                new Color(1.0f, 0.88f, 0.82f),
                intensity: 28.0f,
                range: 10.0f,
                spotAngle: 90.0f);

            // 4. Four Sheer Fabric Showcase Stations (each with a striped backlit reference column behind the veil!)
            CreateSheerStation(
                studioRoot.transform, "Station01_BridalPearlOrganza",
                new Vector3(-1.38f, 0.0f, 0.06f), yawDeg: 10.0f,
                drapeMesh, sphereMesh, matPlinth, matBrass, matIvoryPillar, matDarkBand, matWarmBeacon, mat01);
            CreateSheerStation(
                studioRoot.transform, "Station02_IridescentAuroraOrganza",
                new Vector3(-0.46f, 0.0f, -0.04f), yawDeg: 3.0f,
                drapeMesh, sphereMesh, matPlinth, matBrass, matIvoryPillar, matDarkBand, matWarmBeacon, mat02);
            CreateSheerStation(
                studioRoot.transform, "Station03_CrimsonSilkChiffon",
                new Vector3(0.46f, 0.0f, -0.04f), yawDeg: -3.0f,
                drapeMesh, sphereMesh, matPlinth, matBrass, matIvoryPillar, matDarkBand, matWarmBeacon, mat03);
            CreateSheerStation(
                studioRoot.transform, "Station04_BlackFloralTulle",
                new Vector3(1.38f, 0.0f, 0.06f), yawDeg: -10.0f,
                drapeMesh, sphereMesh, matPlinth, matBrass, matIvoryPillar, matDarkBand, matWarmBeacon, mat04);

            // 5. Camera Rigs + Main Camera
            var rigsRoot = new GameObject("CameraRigs");
            rigsRoot.transform.SetParent(studioRoot.transform, false);

            var overviewRig = CreateCameraRig(
                rigsRoot.transform, "Rig_Overview",
                new Vector3(0.0f, 0.94f, -3.05f),
                new Vector3(0.0f, 0.78f, 0.0f));
            CreateCameraRig(
                rigsRoot.transform, "Rig_Organza_CloseUp",
                new Vector3(-0.92f, 0.84f, -1.78f),
                new Vector3(-0.92f, 0.74f, 0.02f));
            CreateCameraRig(
                rigsRoot.transform, "Rig_ChiffonTulle_CloseUp",
                new Vector3(0.92f, 0.84f, -1.78f),
                new Vector3(0.92f, 0.74f, 0.02f));
            CreateCameraRig(
                rigsRoot.transform, "Rig_TulleVeilMacro",
                new Vector3(1.12f, 0.82f, -0.88f),
                new Vector3(1.38f, 0.76f, 0.06f));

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
            Debug.Log("[SheerFabricLookDev] Successfully built and saved " + ScenePath);
        }

        private static void CreateSheerStation(
            Transform parent,
            string name,
            Vector3 position,
            float yawDeg,
            Mesh drapeMesh,
            Mesh sphereMesh,
            Material matPlinth,
            Material matBrass,
            Material matIvoryPillar,
            Material matDarkBand,
            Material matWarmBeacon,
            Material matSheer)
        {
            var station = new GameObject(name);
            station.transform.SetParent(parent, false);
            station.transform.localPosition = position;
            station.transform.localRotation = Quaternion.Euler(0.0f, yawDeg, 0.0f);

            const float plinthHeight = 0.30f;
            CreateBox(station.transform, "Plinth", new Vector3(0.0f, plinthHeight * 0.5f, 0.06f), new Vector3(0.76f, plinthHeight, 0.56f), matPlinth);

            // Behind-the-veil striped calibration column + glowing beacon orb (z = +0.20, clearly behind the sheer curtain!)
            const float refZ = 0.21f;
            CreateCylinder(
                station.transform, "BehindPillar_Core",
                new Vector3(-0.04f, plinthHeight + 0.36f, refZ),
                new Vector3(0.14f, 0.36f, 0.14f), matIvoryPillar);
            for (int b = 0; b < 4; b++)
            {
                CreateCylinder(
                    station.transform, $"BehindPillar_Band{b}",
                    new Vector3(-0.04f, plinthHeight + 0.12f + b * 0.16f, refZ),
                    new Vector3(0.148f, 0.028f, 0.148f), matDarkBand);
            }
            var beaconGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            beaconGo.name = "BehindWarmBeacon";
            beaconGo.transform.SetParent(station.transform, false);
            beaconGo.transform.localPosition = new Vector3(-0.04f, plinthHeight + 0.78f, refZ);
            beaconGo.transform.localScale = Vector3.one * 0.11f;
            beaconGo.GetComponent<Renderer>().sharedMaterial = matWarmBeacon;
            Object.DestroyImmediate(beaconGo.GetComponent<Collider>());

            // Minimalist brushed brass curtain frame
            const float rodHeight = 1.24f;
            const float postHalfX = 0.32f;
            const float rodZ = -0.02f;
            float postHeight = rodHeight - plinthHeight;
            CreateCylinder(
                station.transform, "StandPost_Left",
                new Vector3(-postHalfX, plinthHeight + postHeight * 0.5f, rodZ),
                new Vector3(0.014f, postHeight * 0.5f, 0.014f), matBrass);
            CreateCylinder(
                station.transform, "StandPost_Right",
                new Vector3(postHalfX, plinthHeight + postHeight * 0.5f, rodZ),
                new Vector3(0.014f, postHeight * 0.5f, 0.014f), matBrass);

            var rodGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            rodGo.name = "TopRod";
            rodGo.transform.SetParent(station.transform, false);
            rodGo.transform.localPosition = new Vector3(0.0f, rodHeight, rodZ);
            rodGo.transform.localRotation = Quaternion.Euler(0.0f, 0.0f, 90.0f);
            rodGo.transform.localScale = new Vector3(0.022f, postHalfX + 0.04f, 0.022f);
            rodGo.GetComponent<Renderer>().sharedMaterial = matBrass;
            Object.DestroyImmediate(rodGo.GetComponent<Collider>());

            // Primary draped sheer curtain hanging in front of the calibration column
            var drapeGo = new GameObject("SheerDrape");
            drapeGo.transform.SetParent(station.transform, false);
            drapeGo.transform.localPosition = new Vector3(0.0f, rodHeight, rodZ);
            var drapeMf = drapeGo.AddComponent<MeshFilter>();
            drapeMf.sharedMesh = drapeMesh;
            var drapeMr = drapeGo.AddComponent<MeshRenderer>();
            drapeMr.sharedMaterial = matSheer;

            // Hollow sheer swatch sphere showcasing two-pass back-face-first internal curvature & doubled grazing rim!
            if (sphereMesh != null)
            {
                const float sphereRadius = 0.135f;
                CreateCylinder(
                    station.transform, "SwatchRing",
                    new Vector3(0.20f, plinthHeight + 0.012f, -0.14f),
                    new Vector3(0.11f, 0.012f, 0.11f), matBrass);

                // Small solid brass core floating inside the sheer sphere to demonstrate see-through + blur
                var coreGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                coreGo.name = "InnerBrassCore";
                coreGo.transform.SetParent(station.transform, false);
                coreGo.transform.localPosition = new Vector3(0.20f, plinthHeight + sphereRadius + 0.012f, -0.14f);
                coreGo.transform.localScale = Vector3.one * 0.085f;
                coreGo.GetComponent<Renderer>().sharedMaterial = matBrass;
                Object.DestroyImmediate(coreGo.GetComponent<Collider>());

                var sphereGo = new GameObject("SheerSwatchSphere");
                sphereGo.transform.SetParent(station.transform, false);
                sphereGo.transform.localPosition = new Vector3(0.20f, plinthHeight + sphereRadius + 0.012f, -0.14f);
                sphereGo.transform.localScale = Vector3.one * (sphereRadius * 2.0f);
                var sphereMf = sphereGo.AddComponent<MeshFilter>();
                sphereMf.sharedMesh = sphereMesh;
                var sphereMr = sphereGo.AddComponent<MeshRenderer>();
                sphereMr.sharedMaterial = matSheer;
            }
        }

        private static Material CreateOrUpdateSheerMaterial(
            string assetPath,
            Shader shader,
            Color baseColor,
            Color sheenColor,
            float baseOpacity,
            float rimOpacityPower,
            float maxOpacity,
            float smoothness,
            float specularBoost,
            float anisotropy,
            float fuzzWeight,
            float fuzzRoughness,
            float translucencyStrength,
            Color translucencyTint,
            float translucencyFocus,
            float backgroundBlur,
            Color transmissionTint,
            float transmissionTintStrength,
            float weaveScale,
            float weaveStrength,
            int patternMode,
            float patternScale,
            float patternOpacity,
            Color patternColor)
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

            mat.SetOverrideTag("RenderType", "Transparent");
            mat.renderQueue = (int)RenderQueue.Transparent;
            mat.doubleSidedGI = true;

            mat.SetFloat("_BaseOpacity", baseOpacity);
            mat.SetFloat("_RimOpacityPower", rimOpacityPower);
            mat.SetFloat("_MaxOpacity", maxOpacity);
            mat.SetFloat("_ShadowOpacityScale", 0.65f);

            mat.SetColor("_BaseColor", baseColor);
            mat.SetColor("_Color", baseColor);
            mat.SetVector("_BaseMap_ST", new Vector4(1.0f, 1.0f, 0.0f, 0.0f));
            mat.SetFloat("_BumpScale", 1.0f);
            mat.SetFloat("_Smoothness", smoothness);
            mat.SetFloat("_SilkSpecularBoost", specularBoost);
            mat.SetFloat("_Anisotropy", anisotropy);
            mat.SetFloat("_AnisotropyRotation", 0.0f);
            mat.SetColor("_SheenColor", sheenColor);
            mat.SetFloat("_FuzzWeight", fuzzWeight);
            mat.SetFloat("_FuzzRoughness", fuzzRoughness);

            mat.SetFloat("_TranslucencyStrength", translucencyStrength);
            mat.SetColor("_TranslucencyTint", translucencyTint);
            mat.SetFloat("_TranslucencyFocus", translucencyFocus);
            mat.SetFloat("_BackgroundBlur", backgroundBlur);
            mat.SetColor("_TransmissionTint", transmissionTint);
            mat.SetFloat("_TransmissionTintStrength", transmissionTintStrength);
            mat.SetColor("_EmissionColor", Color.black);

            mat.SetFloat("_UseProceduralWeave", 1.0f);
            mat.SetFloat("_ProceduralWeaveScale", weaveScale);
            mat.SetFloat("_ProceduralWeaveStrength", weaveStrength);
            mat.SetFloat("_ProceduralPatternMode", patternMode);
            mat.SetFloat("_ProceduralPatternScale", patternScale);
            mat.SetFloat("_ProceduralPatternOpacity", patternOpacity);
            mat.SetColor("_PatternColor", patternColor);
            mat.SetFloat("_PatternMapStrength", 0.0f);

            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateLitMaterial(
            string assetPath,
            Shader shader,
            Color baseColor,
            float metallic,
            float smoothness,
            Color? emission = null)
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
            if (emission.HasValue)
                mat.SetColor("_EmissionColor", emission.Value);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void CreateOrUpdateStudioVolumeProfile()
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                profile.name = "SheerFabricLookDev_StudioVolume";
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
                hdri.rotation.value = 30.0f;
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
