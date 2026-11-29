using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Samples.EyeLookDev.Editor
{
    /// <summary>
    /// Builds the VividRP Native Substrate Realistic Eye LookDev studio scene featuring:
    ///   - Anatomically accurate procedural eyeball mesh with protruding corneal dome along +Z
    ///   - Hero Macro Eyeball (Oceanic Blue-Amber heterochromia iris, Snell parallax, cornea caustics,
    ///     LTC rectangular softbox catchlight, and inline Christensen-Burley Sclera SSS)
    ///   - 4 Calibration Eyeballs showcasing iris pigment, dynamic pupil dilation/contraction, and caustic focus.
    /// </summary>
    public static class EyeLookDevSceneBuilder
    {
        private const string PackageRoot = "Packages/com.vivid.render-pipelines/Samples/EyeLookDev";
        private const string MeshesRoot = PackageRoot + "/Meshes";
        private const string MaterialsRoot = PackageRoot + "/Materials";
        private const string ScenePath = PackageRoot + "/EyeLookDev.unity";
        private const string MeshAssetPath = MeshesRoot + "/AnatomicalEyeball.asset";
        private const string VolumeProfilePath = PackageRoot + "/EyeLookDev_StudioVolume.asset";
        private const string TmpMaterialPath = "Packages/com.vivid.render-pipelines/Samples/FurLookDev/Materials/Studio_TMP_SDF.mat";

        [MenuItem("VividRP/Eye/Build EyeLookDev Studio Scene")]
        public static void BuildStudioScene()
        {
            EnsureFolder(PackageRoot);
            EnsureFolder(MeshesRoot);
            EnsureFolder(MaterialsRoot);

            var standardShader = Shader.Find("VividRP/Material/StandardLitSlab");
            var eyeShader = Shader.Find("VividRP/Material/Eye/SubstrateEye");
            if (standardShader == null || eyeShader == null)
            {
                Debug.LogError("[EyeLookDev] Required shaders VividRP/Material/StandardLit or VividRP/Material/Eye/SubstrateEye not found.");
                return;
            }

            CreateOrUpdateAnatomicalEyeballMesh(MeshAssetPath);

            // Studio enclosure materials (refined dark studio for strong corneal catchlights and clean iris contrast)
            var matWall = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/EyeStudio_Wall.mat", standardShader,
                new Color(0.11f, 0.12f, 0.14f, 1.0f), metallic: 0.0f, smoothness: 0.14f);
            var matFloor = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/EyeStudio_Floor.mat", standardShader,
                new Color(0.15f, 0.16f, 0.18f, 1.0f), metallic: 0.0f, smoothness: 0.25f);
            var matPlinth = CreateOrUpdateLitMaterial(
                MaterialsRoot + "/EyeStudio_Plinth.mat", standardShader,
                new Color(0.08f, 0.09f, 0.11f, 1.0f), metallic: 0.05f, smoothness: 0.24f);

            // Hero: Oceanic Blue-Amber Heterochromia Iris (classic photorealistic macro reference)
            CreateOrUpdateEyeMaterial(
                MaterialsRoot + "/Eye_Hero_OceanicBlue.mat",
                eyeShader,
                outerColor: new Color(0.11f, 0.36f, 0.56f, 1.0f),
                innerColor: new Color(0.72f, 0.45f, 0.14f, 1.0f),
                limbusColor: new Color(0.03f, 0.06f, 0.10f, 1.0f),
                pupilScale: 1.0f,
                causticStrength: 2.15f,
                refractionDepthScale: 1.35f,
                corneaRoughness: 0.024f,
                irisBrightness: 1.25f,
                veinStrength: 0.45f,
                seed: 1.0f);

            // Station 01: Warm Hazel Amber
            CreateOrUpdateEyeMaterial(
                MaterialsRoot + "/Eye_01_HazelAmber.mat",
                eyeShader,
                outerColor: new Color(0.28f, 0.36f, 0.16f, 1.0f),
                innerColor: new Color(0.80f, 0.46f, 0.12f, 1.0f),
                limbusColor: new Color(0.06f, 0.08f, 0.04f, 1.0f),
                pupilScale: 1.0f,
                causticStrength: 2.0f,
                refractionDepthScale: 1.25f,
                corneaRoughness: 0.025f,
                irisBrightness: 1.25f,
                veinStrength: 0.40f,
                seed: 4.2f);

            // Station 02: Emerald Green (Dilated Pupil)
            CreateOrUpdateEyeMaterial(
                MaterialsRoot + "/Eye_02_EmeraldDilated.mat",
                eyeShader,
                outerColor: new Color(0.10f, 0.44f, 0.26f, 1.0f),
                innerColor: new Color(0.65f, 0.55f, 0.14f, 1.0f),
                limbusColor: new Color(0.02f, 0.08f, 0.05f, 1.0f),
                pupilScale: 1.48f,
                causticStrength: 2.10f,
                refractionDepthScale: 1.30f,
                corneaRoughness: 0.024f,
                irisBrightness: 1.25f,
                veinStrength: 0.38f,
                seed: 7.7f);

            // Station 03: Deep Chestnut Brown (Contracted Pupil — highlights caustic crescent!)
            CreateOrUpdateEyeMaterial(
                MaterialsRoot + "/Eye_03_DeepBrownContracted.mat",
                eyeShader,
                outerColor: new Color(0.24f, 0.11f, 0.045f, 1.0f),
                innerColor: new Color(0.46f, 0.22f, 0.07f, 1.0f),
                limbusColor: new Color(0.04f, 0.02f, 0.01f, 1.0f),
                pupilScale: 0.62f,
                causticStrength: 2.60f,
                refractionDepthScale: 1.25f,
                corneaRoughness: 0.022f,
                irisBrightness: 1.35f,
                veinStrength: 0.44f,
                seed: 11.3f);

            // Station 04: High-Contrast Ice Blue (Deep Corneal Parallax)
            CreateOrUpdateEyeMaterial(
                MaterialsRoot + "/Eye_04_IceBlueParallax.mat",
                eyeShader,
                outerColor: new Color(0.22f, 0.54f, 0.72f, 1.0f),
                innerColor: new Color(0.55f, 0.68f, 0.74f, 1.0f),
                limbusColor: new Color(0.04f, 0.10f, 0.18f, 1.0f),
                pupilScale: 0.92f,
                causticStrength: 2.20f,
                refractionDepthScale: 1.65f,
                corneaRoughness: 0.020f,
                irisBrightness: 1.22f,
                veinStrength: 0.36f,
                seed: 15.9f);

            CreateOrUpdateStudioVolumeProfile();
            AssetDatabase.SaveAssets();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Reload all saved assets after NewScene
            var eyeMesh = AssetDatabase.LoadAssetAtPath<Mesh>(MeshAssetPath);
            var volumeProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            matWall = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/EyeStudio_Wall.mat");
            matFloor = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/EyeStudio_Floor.mat");
            matPlinth = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/EyeStudio_Plinth.mat");
            var matHero = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Eye_Hero_OceanicBlue.mat");
            var mat01 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Eye_01_HazelAmber.mat");
            var mat02 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Eye_02_EmeraldDilated.mat");
            var mat03 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Eye_03_DeepBrownContracted.mat");
            var mat04 = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Eye_04_IceBlueParallax.mat");
            var tmpMat = AssetDatabase.LoadAssetAtPath<Material>(TmpMaterialPath);

            var studioRoot = new GameObject("EyeLookDev_Studio");

            // 1. Studio Enclosure
            var room = new GameObject("StudioRoom");
            room.transform.SetParent(studioRoot.transform, false);
            CreateBox(room.transform, "Floor", new Vector3(0.0f, -0.05f, 0.0f), new Vector3(6.0f, 0.1f, 5.0f), matFloor);
            CreateBox(room.transform, "Ceiling", new Vector3(0.0f, 3.25f, 0.0f), new Vector3(6.0f, 0.1f, 5.0f), matWall);
            CreateBox(room.transform, "BackWall", new Vector3(0.0f, 1.6f, 2.2f), new Vector3(6.0f, 3.3f, 0.1f), matWall);
            CreateBox(room.transform, "FrontWall", new Vector3(0.0f, 1.6f, -2.5f), new Vector3(6.0f, 3.3f, 0.1f), matWall);
            CreateBox(room.transform, "LeftWall", new Vector3(-3.0f, 1.6f, 0.0f), new Vector3(0.1f, 3.3f, 5.0f), matWall);
            CreateBox(room.transform, "RightWall", new Vector3(3.0f, 1.6f, 0.0f), new Vector3(0.1f, 3.3f, 5.0f), matWall);

            // 2. Global Volume (Fixed EV100 = 0 + ACES)
            var volGo = new GameObject("Studio_GlobalVolume");
            volGo.transform.SetParent(studioRoot.transform, false);
            var volume = volGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 10.0f;
            volume.sharedProfile = volumeProfile;

            // 3. Studio Lighting (Oblique Key Spot -> opposite-side iris caustic crescent + LTC Rectangular Softbox Catchlight!)
            var lightsRoot = new GameObject("StudioLights");
            lightsRoot.transform.SetParent(studioRoot.transform, false);

            // Primary oblique key spotlight from upper-right (creates crisp right catchlight + luminous LEFT iris caustic crescent!)
            CreateStudioLight(
                lightsRoot.transform,
                "KeyLight_ObliqueRight",
                LightType.Spot,
                new Vector3(1.85f, 1.55f, -0.75f),
                new Vector3(0.0f, 0.85f, 0.0f),
                new Color(1.0f, 0.96f, 0.91f),
                intensity: 44.0f,
                range: 9.0f,
                spotAngle: 78.0f);

            // Studio rectangular softbox area light on upper-left for authentic photographer's catchlight window reflection
            var softboxGo = new GameObject("Softbox_UpperLeft");
            softboxGo.transform.SetParent(lightsRoot.transform, false);
            softboxGo.transform.position = new Vector3(-0.75f, 1.38f, -1.05f);
            softboxGo.transform.LookAt(new Vector3(0.0f, 0.85f, 0.0f));
            var softbox = softboxGo.AddComponent<Light>();
            softbox.type = LightType.Rectangle;
            softbox.areaSize = new Vector2(0.45f, 0.32f);
            softbox.color = new Color(0.96f, 0.98f, 1.0f);
            softbox.intensity = 14.0f;
            softbox.range = 8.0f;
            softbox.shadows = LightShadows.None;
            softboxGo.AddComponent<VividAdditionalLightData>();

            // Subtle warm grazing rim light to reveal sclera Burley SSS translucency
            CreateStudioLight(
                lightsRoot.transform,
                "RimLight_BackWarm",
                LightType.Spot,
                new Vector3(-1.35f, 1.40f, 0.95f),
                new Vector3(0.0f, 0.82f, 0.0f),
                new Color(1.0f, 0.84f, 0.72f),
                intensity: 26.0f,
                range: 8.0f,
                spotAngle: 82.0f);

            // Low cool ambient fill so shadow side keeps sculpted contrast
            CreateStudioLight(
                lightsRoot.transform,
                "AmbientFill_FrontLow",
                LightType.Point,
                new Vector3(0.0f, 0.45f, -1.45f),
                Vector3.zero,
                new Color(0.84f, 0.90f, 1.0f),
                intensity: 5.5f,
                range: 7.0f,
                spotAngle: 60.0f);

            // 4. Hero Centerpiece Macro Eyeball (mesh +Z is cornea -> rotate 180 deg Y to look at camera!)
            CreateEyeballStation(
                studioRoot.transform,
                "Hero_MacroEyeball",
                new Vector3(0.0f, 0.0f, 0.16f),
                plinthHeight: 0.66f,
                plinthRadius: 0.24f,
                eyeballDiameter: 0.44f,
                gazeEuler: new Vector3(-4.0f, 174.0f, 0.0f),
                eyeMesh: eyeMesh,
                matPlinth: matPlinth,
                matEye: matHero);

            // 5. Four Calibration Eyeballs in front arc
            CreateEyeballStation(
                studioRoot.transform, "Station01_HazelAmber",
                new Vector3(-0.78f, 0.0f, -0.18f), 0.44f, 0.14f, 0.24f, new Vector3(-2.0f, 166.0f, 0.0f),
                eyeMesh, matPlinth, mat01);
            CreateEyeballStation(
                studioRoot.transform, "Station02_EmeraldDilated",
                new Vector3(-0.28f, 0.0f, -0.34f), 0.44f, 0.14f, 0.24f, new Vector3(-2.0f, 175.0f, 0.0f),
                eyeMesh, matPlinth, mat02);
            CreateEyeballStation(
                studioRoot.transform, "Station03_DeepBrownContracted",
                new Vector3(0.28f, 0.0f, -0.34f), 0.44f, 0.14f, 0.24f, new Vector3(-2.0f, 185.0f, 0.0f),
                eyeMesh, matPlinth, mat03);
            CreateEyeballStation(
                studioRoot.transform, "Station04_IceBlueParallax",
                new Vector3(0.78f, 0.0f, -0.18f), 0.44f, 0.14f, 0.24f, new Vector3(-2.0f, 194.0f, 0.0f),
                eyeMesh, matPlinth, mat04);

            // 6. Studio Labels
            var labelsRoot = new GameObject("StudioLabels");
            labelsRoot.transform.SetParent(studioRoot.transform, false);

            CreateStudioLabel(labelsRoot.transform, "WallTitle", new Vector3(0.0f, 1.68f, 1.35f),
                "VIVIDRP NATIVE SUBSTRATE EYE LOOKDEV", 0.92f, tmpMat);
            var telemetryText = CreateStudioLabel(labelsRoot.transform, "WallTelemetry", new Vector3(0.0f, 1.50f, 1.35f),
                "SUBSTRATE EYE CLOSURE (36 B/PX)  |  SCLERA BURLEY SSS: ON  |  COMPOSITE", 0.36f, tmpMat);

            CreateStudioLabel(labelsRoot.transform, "Label_01", new Vector3(-0.78f, 0.32f, -0.34f), "01: HAZEL\nNATURAL", 0.28f, tmpMat);
            CreateStudioLabel(labelsRoot.transform, "Label_02", new Vector3(-0.28f, 0.32f, -0.50f), "02: EMERALD\nDILATED", 0.28f, tmpMat);
            CreateStudioLabel(labelsRoot.transform, "Label_03", new Vector3(0.28f, 0.32f, -0.50f), "03: BROWN\nCONTRACTED", 0.28f, tmpMat);
            CreateStudioLabel(labelsRoot.transform, "Label_04", new Vector3(0.78f, 0.32f, -0.34f), "04: ICE BLUE\nDEEP PARALLAX", 0.28f, tmpMat);

            // 7. Camera Rigs + Main Camera
            var rigsRoot = new GameObject("CameraRigs");
            rigsRoot.transform.SetParent(studioRoot.transform, false);

            var overviewRig = CreateCameraRig(rigsRoot.transform, "Rig_Overview", new Vector3(0.0f, 0.96f, -2.18f), new Vector3(0.0f, 0.78f, 0.0f));
            var macroHeroRig = CreateCameraRig(rigsRoot.transform, "Rig_MacroHeroCloseUp", new Vector3(0.04f, 0.90f, -0.64f), new Vector3(0.0f, 0.88f, 0.16f));
            var obliqueProfileRig = CreateCameraRig(rigsRoot.transform, "Rig_ObliqueParallaxProfile", new Vector3(-0.56f, 0.92f, -0.42f), new Vector3(0.0f, 0.88f, 0.16f));
            var fourPresetsRig = CreateCameraRig(rigsRoot.transform, "Rig_FourIrisPresetsRow", new Vector3(0.0f, 0.62f, -1.78f), new Vector3(0.0f, 0.56f, -0.26f));

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(studioRoot.transform, false);
            camGo.transform.SetPositionAndRotation(overviewRig.position, overviewRig.rotation);
            var camera = camGo.AddComponent<Camera>();
            camera.fieldOfView = 35.0f;
            camera.nearClipPlane = 0.04f;
            camera.farClipPlane = 50.0f;
            camera.allowHDR = true;
            camera.allowMSAA = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.015f, 0.017f, 0.02f, 1.0f);
            camGo.AddComponent<VividAdditionalCameraData>();

            // 8. Interactive Controller
            var controller = studioRoot.AddComponent<VividEyeLookDevController>();
            controller.StudioCamera = camera;
            controller.StudioVolume = volume;
            controller.StudioLabelsRoot = labelsRoot;
            controller.StatusTelemetryText = telemetryText;
            controller.OverviewRig = overviewRig;
            controller.MacroHeroCloseUpRig = macroHeroRig;
            controller.ObliqueParallaxProfileRig = obliqueProfileRig;
            controller.FourIrisPresetsRowRig = fourPresetsRig;
            controller.ActiveCameraPreset = EyeLookDevCameraPreset.Overview;
            controller.DebugMode = EyeLookDevDebugMode.Composite;
            controller.EnableScleraSss = true;
            controller.ShowStudioLabels = true;
            controller.ApplySettings();

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();
            Debug.Log("[EyeLookDev] Successfully built and saved " + ScenePath);
        }

        /// <summary>
        /// Generates a smooth high-resolution anatomical eyeball mesh (radius 0.5, visual axis along +Z)
        /// featuring a subtle realistic anterior corneal bulge protruding forward inside r < 0.48 * R.
        /// </summary>
        private static void CreateOrUpdateAnatomicalEyeballMesh(string assetPath)
        {
            const int rings = 48;
            const int slices = 72;
            const float radius = 0.5f;
            const float irisNormR = 0.48f;
            const float cornealBulge = 0.055f; // realistic ~1.3 mm corneal dome protrusion on a 12 mm eye

            int vertCount = (rings + 1) * (slices + 1);
            var vertices = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            var triangles = new int[rings * slices * 6];

            int v = 0;
            for (int r = 0; r <= rings; ++r)
            {
                float vFrac = r / (float)rings;
                float theta = vFrac * Mathf.PI; // 0 at +Z pole (cornea center), PI at -Z pole (optic nerve)
                float sinT = Mathf.Sin(theta);
                float cosT = Mathf.Cos(theta);

                // Smooth anatomical corneal dome protrusion around the +Z pole
                float bulge = 0.0f;
                if (cosT > 0.0f && sinT < irisNormR + 0.08f)
                {
                    float t = Mathf.Clamp01(1.0f - sinT / (irisNormR + 0.06f));
                    bulge = t * t * (3.0f - 2.0f * t) * cornealBulge;
                }

                for (int s = 0; s <= slices; ++s)
                {
                    float uFrac = s / (float)slices;
                    float phi = uFrac * Mathf.PI * 2.0f;
                    float x = sinT * Mathf.Cos(phi) * radius;
                    float y = sinT * Mathf.Sin(phi) * radius;
                    float z = (cosT + bulge) * radius;

                    vertices[v] = new Vector3(x, y, z);
                    // Front-projected planar UV around cornea +Z for clean optional texture mapping
                    uvs[v] = new Vector2(x / (radius * 2.0f) + 0.5f, y / (radius * 2.0f) + 0.5f);
                    v++;
                }
            }

            int ti = 0;
            int stride = slices + 1;
            for (int r = 0; r < rings; ++r)
            {
                for (int s = 0; s < slices; ++s)
                {
                    int i0 = r * stride + s;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;

                    // Outward clockwise winding in Unity left-handed space around +Z pole
                    triangles[ti++] = i0;
                    triangles[ti++] = i2;
                    triangles[ti++] = i1;

                    triangles[ti++] = i1;
                    triangles[ti++] = i2;
                    triangles[ti++] = i3;
                }
            }

            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            bool isNew = mesh == null;
            if (isNew)
                mesh = new Mesh { name = "AnatomicalEyeball" };
            else
                mesh.Clear();

            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();

            if (isNew)
                AssetDatabase.CreateAsset(mesh, assetPath);
            else
                EditorUtility.SetDirty(mesh);
        }

        private static void CreateEyeballStation(
            Transform parent,
            string name,
            Vector3 localPos,
            float plinthHeight,
            float plinthRadius,
            float eyeballDiameter,
            Vector3 gazeEuler,
            Mesh eyeMesh,
            Material matPlinth,
            Material matEye)
        {
            var station = new GameObject(name);
            station.transform.SetParent(parent, false);
            station.transform.localPosition = localPos;

            CreateCylinder(
                station.transform,
                "Plinth",
                new Vector3(0.0f, plinthHeight * 0.5f, 0.0f),
                new Vector3(plinthRadius * 2.0f, plinthHeight * 0.5f, plinthRadius * 2.0f),
                matPlinth);

            var eyeGo = new GameObject("Eyeball");
            eyeGo.transform.SetParent(station.transform, false);
            eyeGo.transform.localPosition = new Vector3(0.0f, plinthHeight + eyeballDiameter * 0.5f, 0.0f);
            eyeGo.transform.localRotation = Quaternion.Euler(gazeEuler);
            eyeGo.transform.localScale = Vector3.one * eyeballDiameter;
            eyeGo.AddComponent<MeshFilter>().sharedMesh = eyeMesh;
            eyeGo.AddComponent<MeshRenderer>().sharedMaterial = matEye;
        }

        private static Material CreateOrUpdateEyeMaterial(
            string path,
            Shader shader,
            Color outerColor,
            Color innerColor,
            Color limbusColor,
            float pupilScale,
            float causticStrength,
            float refractionDepthScale,
            float corneaRoughness,
            float irisBrightness,
            float veinStrength,
            float seed)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.shader = shader;
            }

            mat.SetFloat("_EyeRadius", 0.5f);
            mat.SetFloat("_IrisRadius", 0.48f);
            mat.SetFloat("_LimbusWidth", 0.052f);
            mat.SetFloat("_IrisDepthOffset", 0.14f);
            mat.SetFloat("_RefractionDepthScale", refractionDepthScale);
            mat.SetFloat("_IrisConcavity", 0.78f);
            mat.SetFloat("_PupilRadius", 0.29f);
            mat.SetFloat("_PupilScale", pupilScale);
            mat.SetFloat("_CorneaIOR", 1.376f);
            mat.SetFloat("_CorneaRoughness", corneaRoughness);
            mat.SetFloat("_ScleraRoughness", 0.12f);
            mat.SetFloat("_CausticStrength", causticStrength);
            mat.SetFloat("_LimbusDarkening", 0.78f);
            mat.SetFloat("_EyelidShadowStrength", 0.30f);

            mat.SetColor("_IrisOuterColor", outerColor);
            mat.SetColor("_IrisInnerColor", innerColor);
            mat.SetColor("_LimbusColor", limbusColor);
            mat.SetFloat("_IrisBrightness", irisBrightness);
            mat.SetFloat("_IrisNormalScale", 0.90f);
            mat.SetFloat("_ProceduralDetailStrength", 1.0f);
            mat.SetFloat("_IrisFiberScale", 46.0f);
            mat.SetFloat("_IrisSeed", seed);

            mat.SetColor("_ScleraColor", new Color(0.93f, 0.89f, 0.85f, 1.0f));
            mat.SetColor("_ScleraCornerTint", new Color(0.76f, 0.34f, 0.30f, 1.0f));
            mat.SetFloat("_ScleraNormalScale", 0.32f);
            mat.SetFloat("_ScleraVeinStrength", veinStrength);
            mat.SetFloat("_ScleraSubsurfaceWeight", 0.85f);
            mat.SetColor("_ScleraSubsurfaceColor", new Color(0.92f, 0.44f, 0.36f, 1.0f));
            mat.SetFloat("_ScleraSubsurfaceRadius", 0.0085f);
            mat.SetVector("_ScleraSubsurfaceRadiusScale", new Vector4(1.0f, 0.42f, 0.28f, 0.0f));

            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateLitMaterial(
            string path,
            Shader shader,
            Color baseColor,
            float metallic,
            float smoothness)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.shader = shader;
            }

            mat.SetColor("_BaseColor", baseColor);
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
                profile.name = "EyeLookDev_StudioVolume";
                AssetDatabase.CreateAsset(profile, VolumeProfilePath);
            }

            var sky = GetOrAddVolumeComponent<SkySettingsVolume>(profile);
            sky.active = true;
            sky.skyType.overrideState = true;
            sky.skyType.value = SkyType.None;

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

        private static TMP_Text CreateStudioLabel(Transform parent, string name, Vector3 pos, string text, float fontSize, Material tmpMat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.identity;
            var tmp = go.AddComponent<TextMeshPro>();
            var fontPath = AssetDatabase.GUIDToAssetPath("1e3843b942b74aabb3c0a44e7a6f5190");
            if (!string.IsNullOrEmpty(fontPath))
            {
                var fontAsset = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(fontPath);
                if (fontAsset != null)
                    tmp.font = fontAsset;
            }
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = new Color(0.92f, 0.94f, 0.98f, 1.0f);
            tmp.rectTransform.sizeDelta = new Vector2(4.4f, 0.6f);
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            if (tmpMat != null)
                tmp.fontSharedMaterial = tmpMat;
            var tmpRenderer = go.GetComponent<MeshRenderer>();
            if (tmpRenderer != null)
            {
                tmpRenderer.rayTracingMode = UnityEngine.Experimental.Rendering.RayTracingMode.Off;
                tmpRenderer.shadowCastingMode = ShadowCastingMode.Off;
            }
            return tmp;
        }

        private static Transform CreateCameraRig(Transform parent, string name, Vector3 pos, Vector3 lookTarget)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.LookAt(lookTarget);
            return go.transform;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
                return;
            string parent = Path.GetDirectoryName(path)?.Replace("\\", "/");
            string name = Path.GetFileName(path);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
                EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, name);
        }
    }
}
