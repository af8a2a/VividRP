using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Editor;
using VividRP.Editor.RenderGraph;
using VividRP.Editor.Toon;
using VividRP.Runtime;
using VividRP.Runtime.ToonCharacter;

namespace VividRP.Samples.ToonLookDev.Editor
{
    /// <summary>
    /// Builds the VividRP Route A Stylized / Toon Character LookDev studio scene and clones
    /// a dedicated Toon RenderGraph asset wired with all 4 Toon passes:
    ///   - ToonBangDepthPass -> ToonCharacterForwardPass -> ToonOutlinePass -> ToonEyeOverlayPass
    ///
    /// Showcases all 5 requested character material categories and all 4 stylized features:
    ///   1. Hero Anime Bust Proxy (VividToonCharacterController + UV7 smooth normals):
    ///      - Face (ToonSkin Face SDF + High-Precision Bang Shadow + Blush + Warm SSS Band)
    ///      - Front Bangs (ToonBang Angel Ring + BangDepth + Stencil Bit 6 BangMask)
    ///      - Back & Side Hair (ToonHair Angel Ring, no BangMask)
    ///      - Eyes (ToonEye Sclera + Iris Parallax/Caustic/Catchlight + Brow/Lash Hair-Over-Eye Overlay)
    ///      - Neck/Shoulders (ToonSkin Body) + Sailor Tunic (ToonLit Cloth) + Emblem (ToonLit Metal MatCap)
    ///   2. Material & Feature Calibration Row:
    ///      - Bang / Hair / Eye Iris / Body Skin / Cloth / Metal / Stocking spheres
    ///      - Hard-edged UV7-baked Cube proving zero seam cracks on inverted-hull outlines
    /// </summary>
    public static class ToonLookDevSceneBuilder
    {
        public const string PackageRoot = "Packages/com.vivid.render-pipelines/Samples/ToonLookDev";
        public const string MeshesRoot = PackageRoot + "/Meshes";
        public const string MaterialsRoot = PackageRoot + "/Materials";
        public const string TexturesRoot = PackageRoot + "/Textures";
        public const string ScenePath = PackageRoot + "/ToonLookDev.unity";
        public const string RenderGraphPath = PackageRoot + "/ToonCharacterRenderGraph.vrdg";
        public const string VolumeProfilePath = PackageRoot + "/ToonLookDev_StudioVolume.asset";
        private const string StandardRenderGraphFallback = "Assets/Standard Vivid Render Graph.vrdg";

        [MenuItem("VividRP/Toon/Build ToonLookDev Studio Scene & RenderGraph")]
        public static void BuildStudioSceneAndGraph()
        {
            BuildToonRenderGraphAsset();
            BuildStudioScene();
        }

        [MenuItem("VividRP/Toon/Create or Update ToonCharacterRenderGraph.vrdg")]
        public static RenderGraphData BuildToonRenderGraphAsset()
        {
            EnsureFolder(PackageRoot);

            string sourceGraphPath = ResolveSourceRenderGraphPath();
            ToonRenderGraphUtility.CloneAndAddToonPasses(sourceGraphPath, RenderGraphPath);
            var graphAsset = AssetDatabase.LoadAssetAtPath<RenderGraphData>(RenderGraphPath);
            Debug.Log($"[ToonLookDev] Built Toon RenderGraph asset at '{RenderGraphPath}' (cloned from '{sourceGraphPath}', loaded={graphAsset != null}).");
            return graphAsset;
        }

        public static void BuildStudioScene()
        {
            EnsureFolder(PackageRoot);
            EnsureFolder(MeshesRoot);
            EnsureFolder(MaterialsRoot);
            EnsureFolder(TexturesRoot);

            var standardShader = Shader.Find("VividRP/Material/StandardLitSlab");
            var toonLitShader = Shader.Find("VividRP/Material/Toon/ToonLit");
            var toonSkinShader = Shader.Find("VividRP/Material/Toon/ToonSkin");
            var toonBangShader = Shader.Find("VividRP/Material/Toon/ToonBang");
            var toonHairShader = Shader.Find("VividRP/Material/Toon/ToonHair");
            var toonEyeShader = Shader.Find("VividRP/Material/Toon/ToonEye");

            if (standardShader == null || toonLitShader == null || toonSkinShader == null
                || toonBangShader == null || toonHairShader == null || toonEyeShader == null)
            {
                Debug.LogError("[ToonLookDev] One or more required shaders (StandardLitSlab / Toon*) could not be found.");
                return;
            }

            // 1. Procedural Textures (Face SDF, Skin Mask, Hair Mask, Anime Iris, Metal MatCap, Ramp Atlas)
            Texture2D faceSdfTex = CreateOrUpdateFaceSdfTexture(TexturesRoot + "/ToonLookDev_FaceSDF.png");
            Texture2D skinMaskTex = CreateOrUpdateSkinMaskTexture(TexturesRoot + "/ToonLookDev_SkinMask.png");
            Texture2D hairMaskTex = CreateOrUpdateHairMaskTexture(TexturesRoot + "/ToonLookDev_HairMask.png");
            Texture2D irisTex = CreateOrUpdateIrisTexture(TexturesRoot + "/ToonLookDev_Iris.png");
            Texture2D matCapTex = CreateOrUpdateMetalMatCapTexture(TexturesRoot + "/ToonLookDev_MetalMatCap.png");
            Texture2D rampAtlasTex = CreateOrUpdateRampAtlasTexture(TexturesRoot + "/ToonLookDev_RampAtlas.png");

            // 2. UV7 Smooth-Normal Baked Proxy Meshes
            Mesh headMesh = CreateAndBakeAnimeHeadMesh(MeshesRoot + "/ToonProxy_Head_UV7.asset");
            Mesh bangMesh = CreateAndBakeBangStrandMesh(MeshesRoot + "/ToonProxy_BangStrand_UV7.asset");
            Mesh backHairMesh = CreateAndBakeBackHairMesh(MeshesRoot + "/ToonProxy_BackHair_UV7.asset");
            Mesh browMesh = CreateAndBakeEyebrowArcMesh(MeshesRoot + "/ToonProxy_EyebrowArc_UV7.asset");
            Mesh eyeQuadMesh = CreateAndBakeEyeDiscMesh(MeshesRoot + "/ToonProxy_EyeDisc_UV7.asset");
            Mesh sphereUv7 = CreateAndBakePrimitiveMesh(PrimitiveType.Sphere, MeshesRoot + "/ToonProxy_Sphere_UV7.asset");
            Mesh cubeUv7 = CreateAndBakePrimitiveMesh(PrimitiveType.Cube, MeshesRoot + "/ToonProxy_Cube_UV7.asset");
            Mesh capsuleUv7 = CreateAndBakePrimitiveMesh(PrimitiveType.Capsule, MeshesRoot + "/ToonProxy_Capsule_UV7.asset");

            // 3. Studio Background Materials (bright neutral anime studio cyclorama so dark outlines & bright rim both pop)
            Material matWall = CreateOrUpdatePbrMaterial(
                MaterialsRoot + "/ToonStudio_Wall.mat", standardShader,
                new Color(0.56f, 0.60f, 0.68f, 1.0f), 0.0f, 0.14f);
            Material matFloor = CreateOrUpdatePbrMaterial(
                MaterialsRoot + "/ToonStudio_Floor.mat", standardShader,
                new Color(0.42f, 0.45f, 0.52f, 1.0f), 0.0f, 0.22f);
            Material matPlinth = CreateOrUpdatePbrMaterial(
                MaterialsRoot + "/ToonStudio_Plinth.mat", standardShader,
                new Color(0.24f, 0.27f, 0.34f, 1.0f), 0.05f, 0.26f);

            // 4. All 5 Stylized Character Material Categories
            Material matBang = CreateOrUpdateHairMaterial(
                MaterialsRoot + "/Toon_01_Bang.mat", toonBangShader, hairMaskTex, rampAtlasTex,
                baseColor: new Color(0.36f, 0.32f, 0.62f, 1.0f),
                shadowTint: new Color(0.46f, 0.38f, 0.64f, 1.0f),
                specColor: new Color(0.95f, 0.92f, 1.0f, 1.0f),
                tipColor: new Color(0.92f, 0.78f, 0.74f, 1.0f),
                tipStrength: 0.22f,
                outlineWidth: 1.4f,
                rimIntensity: 0.75f);

            Material matBackHair = CreateOrUpdateHairMaterial(
                MaterialsRoot + "/Toon_02_BackHair.mat", toonHairShader, hairMaskTex, rampAtlasTex,
                baseColor: new Color(0.36f, 0.32f, 0.62f, 1.0f),
                shadowTint: new Color(0.46f, 0.38f, 0.64f, 1.0f),
                specColor: new Color(0.95f, 0.92f, 1.0f, 1.0f),
                tipColor: new Color(0.62f, 0.45f, 0.78f, 1.0f),
                tipStrength: 0.25f,
                outlineWidth: 2.0f,
                rimIntensity: 0.95f);

            Material matEyeIris = CreateOrUpdateEyeMaterial(
                MaterialsRoot + "/Toon_03a_EyeIris.mat", toonEyeShader, partIndex: 0,
                baseMap: irisTex, matCap: matCapTex, baseColor: Color.white,
                overlayAlpha: 0.48f, bangShadowStrength: 0.48f);

            Material matEyeSclera = CreateOrUpdateEyeMaterial(
                MaterialsRoot + "/Toon_03b_EyeSclera.mat", toonEyeShader, partIndex: 1,
                baseMap: null, matCap: null, baseColor: new Color(0.98f, 0.97f, 0.99f, 1.0f),
                overlayAlpha: 0.0f, bangShadowStrength: 0.72f);

            Material matEyeBrow = CreateOrUpdateEyeMaterial(
                MaterialsRoot + "/Toon_03c_EyeBrowLash.mat", toonEyeShader, partIndex: 2,
                baseMap: null, matCap: null, baseColor: new Color(0.16f, 0.11f, 0.26f, 1.0f),
                overlayAlpha: 0.88f, bangShadowStrength: 0.0f);

            Material matSkinFace = CreateOrUpdateSkinMaterial(
                MaterialsRoot + "/Toon_04a_SkinFace.mat", toonSkinShader, isFace: true,
                faceSdf: faceSdfTex, skinMask: skinMaskTex, rampAtlas: rampAtlasTex);

            Material matSkinBody = CreateOrUpdateSkinMaterial(
                MaterialsRoot + "/Toon_04b_SkinBody.mat", toonSkinShader, isFace: false,
                faceSdf: null, skinMask: null, rampAtlas: rampAtlasTex);

            Material matCloth = CreateOrUpdateToonLitMaterial(
                MaterialsRoot + "/Toon_05a_ClothNavy.mat", toonLitShader, presetIndex: 0,
                rampAtlas: rampAtlasTex, matCap: null,
                baseColor: new Color(0.24f, 0.32f, 0.58f, 1.0f),
                shadowTint: new Color(0.45f, 0.44f, 0.66f, 1.0f),
                rimColor: new Color(0.85f, 0.95f, 1.0f, 1.0f),
                rimIntensity: 1.15f, rimWidthPx: 2.6f, outlineWidth: 2.1f);

            Material matMetal = CreateOrUpdateToonLitMaterial(
                MaterialsRoot + "/Toon_05b_MetalGold.mat", toonLitShader, presetIndex: 1,
                rampAtlas: rampAtlasTex, matCap: matCapTex,
                baseColor: new Color(0.95f, 0.74f, 0.28f, 1.0f),
                shadowTint: new Color(0.60f, 0.40f, 0.18f, 1.0f),
                rimColor: new Color(1.0f, 0.94f, 0.72f, 1.0f),
                rimIntensity: 1.0f, rimWidthPx: 2.2f, outlineWidth: 1.8f);

            Material matStocking = CreateOrUpdateToonLitMaterial(
                MaterialsRoot + "/Toon_05c_Stocking.mat", toonLitShader, presetIndex: 3,
                rampAtlas: rampAtlasTex, matCap: null,
                baseColor: new Color(0.14f, 0.13f, 0.20f, 1.0f),
                shadowTint: new Color(0.35f, 0.32f, 0.48f, 1.0f),
                rimColor: new Color(0.92f, 0.88f, 1.0f, 1.0f),
                rimIntensity: 0.95f, rimWidthPx: 2.4f, outlineWidth: 1.9f);

            // 5. Build Studio Scene
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("ToonLookDev_Studio");

            // Studio backdrop & floor
            var env = new GameObject("Environment");
            env.transform.SetParent(root.transform, false);
            CreatePrimitive(env.transform, "StudioFloor", PrimitiveType.Cube,
                new Vector3(0.0f, -0.05f, 0.0f), Quaternion.identity, new Vector3(14.0f, 0.1f, 12.0f), matFloor);
            CreatePrimitive(env.transform, "StudioBackWall", PrimitiveType.Cube,
                new Vector3(0.0f, 3.0f, 3.2f), Quaternion.identity, new Vector3(14.0f, 6.5f, 0.2f), matWall);
            CreatePrimitive(env.transform, "HeroPlinth", PrimitiveType.Cylinder,
                new Vector3(0.0f, 0.22f, 0.0f), Quaternion.identity, new Vector3(1.55f, 0.22f, 1.55f), matPlinth);

            // Hero Anime Character Bust (centerpiece: showcases Face SDF, Bang Shadow, Hair-Over-Eye, Angel Ring, Outline, Rim)
            BuildHeroCharacterBust(
                root.transform,
                headMesh, bangMesh, backHairMesh, browMesh, eyeQuadMesh, capsuleUv7, sphereUv7,
                matSkinFace, matSkinBody, matBang, matBackHair, matEyeSclera, matEyeIris, matEyeBrow, matCloth, matMetal);

            // Material Calibration Row (left & right of Hero Bust)
            BuildCalibrationShowcase(
                root.transform,
                sphereUv7, cubeUv7,
                matPlinth, matBang, matBackHair, matEyeIris, matSkinBody, matCloth, matMetal, matStocking);

            // Lighting: Key Directional (warm 3/4 sun from viewer's front-right-above) + Cool Fill Point Light
            var lightsRoot = new GameObject("Lighting");
            lightsRoot.transform.SetParent(root.transform, false);

            var keyLightGo = new GameObject("KeyDirectionalLight");
            keyLightGo.transform.SetParent(lightsRoot.transform, false);
            // Forward = (-0.745, -0.438, +0.502) => Light comes FROM (+0.745, +0.438, -0.502): front-right-above onto -Z face & back wall!
            keyLightGo.transform.rotation = Quaternion.Euler(26.0f, -56.0f, 0.0f);
            var keyLight = keyLightGo.AddComponent<Light>();
            keyLight.type = LightType.Directional;
            keyLight.color = new Color(1.0f, 0.97f, 0.93f, 1.0f);
            keyLight.intensity = 2.4f;
            keyLight.shadows = LightShadows.Soft;
            keyLightGo.AddComponent<VividAdditionalLightData>();

            var fillLightGo = new GameObject("CoolFillPointLight");
            fillLightGo.transform.SetParent(lightsRoot.transform, false);
            fillLightGo.transform.position = new Vector3(-2.4f, 2.0f, -1.2f);
            var fillLight = fillLightGo.AddComponent<Light>();
            fillLight.type = LightType.Point;
            fillLight.color = new Color(0.62f, 0.80f, 1.0f, 1.0f);
            fillLight.intensity = 2.2f;
            fillLight.range = 9.0f;
            fillLight.shadows = LightShadows.None;
            fillLightGo.AddComponent<VividAdditionalLightData>();

            // Global Studio Volume (KhronosPBR Tonemapping + VividToonRenderingVolume + Manual Exposure)
            CreateOrUpdateStudioVolumeProfile();
            var volGo = new GameObject("GlobalVolume");
            volGo.transform.SetParent(root.transform, false);
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.sharedProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);

            // Main Camera (frames both Hero Bust and all 8 Calibration Stations cleanly)
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.position = new Vector3(0.0f, 1.38f, -4.55f);
            camGo.transform.LookAt(new Vector3(0.0f, 1.15f, 0.0f));
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 35.0f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100.0f;
            cam.backgroundColor = new Color(0.42f, 0.46f, 0.54f, 1.0f);
            var addCam = camGo.AddComponent<VividAdditionalCameraData>();
            addCam.antialiasing = VividAntialiasingMode.None;

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[ToonLookDev] Built studio scene at '{ScenePath}'.");
        }

        private static void BuildHeroCharacterBust(
            Transform parent,
            Mesh headMesh, Mesh bangMesh, Mesh backHairMesh, Mesh browMesh, Mesh eyeDiscMesh,
            Mesh capsuleUv7, Mesh sphereUv7,
            Material matFace, Material matBody, Material matBang, Material matBackHair,
            Material matSclera, Material matIris, Material matBrow,
            Material matCloth, Material matMetal)
        {
            // Hero faces -Z (toward camera at Z = -3.55)
            var hero = new GameObject("HeroToonCharacter");
            hero.transform.SetParent(parent, false);
            hero.transform.position = new Vector3(0.0f, 0.44f, 0.0f);

            // Upper torso / stylized sailor tunic
            CreateCustomMeshObject(hero.transform, "Outfit_Tunic", capsuleUv7,
                new Vector3(0.0f, 0.42f, 0.02f), Quaternion.identity, new Vector3(0.68f, 0.46f, 0.44f), matCloth);
            // Sailor collar flare
            CreateCustomMeshObject(hero.transform, "Outfit_Collar", sphereUv7,
                new Vector3(0.0f, 0.72f, 0.0f), Quaternion.identity, new Vector3(0.76f, 0.22f, 0.50f), matCloth);
            // Gold emblem brooch (ToonLit Metal + MatCap)
            CreateCustomMeshObject(hero.transform, "Outfit_GoldBrooch", sphereUv7,
                new Vector3(0.0f, 0.64f, -0.24f), Quaternion.identity, new Vector3(0.14f, 0.14f, 0.07f), matMetal);

            // Neck & shoulders (ToonSkin Body)
            CreateCustomMeshObject(hero.transform, "Body_Neck", capsuleUv7,
                new Vector3(0.0f, 0.86f, 0.0f), Quaternion.identity, new Vector3(0.20f, 0.20f, 0.20f), matBody);

            // Head Bone (drives VividToonCharacterController Face SDF basis!)
            var headBone = new GameObject("HeadBone");
            headBone.transform.SetParent(hero.transform, false);
            headBone.transform.localPosition = new Vector3(0.0f, 1.24f, 0.0f);

            // Face Head (ToonSkin Face)
            CreateCustomMeshObject(headBone.transform, "Head_Face", headMesh,
                Vector3.zero, Quaternion.identity, new Vector3(0.37f, 0.43f, 0.36f), matFace);

            // Eyes (facing -Z): Viewer-left at -X (covered by long bang for Hair-Over-Eye), Viewer-right at +X (open to show crisp iris + bang shadow)
            BuildEyeAssembly(headBone.transform, "Eye_Right_ViewerLeft", -0.140f, -0.025f, -0.340f, +14f, eyeDiscMesh, browMesh, matSclera, matIris, matBrow);
            BuildEyeAssembly(headBone.transform, "Eye_Left_ViewerRight", +0.140f, -0.025f, -0.340f, -14f, eyeDiscMesh, browMesh, matSclera, matIris, matBrow);

            // Sculpted top crown hair cap bridging back hair seamlessly into bang roots (no bald forehead gap)
            CreateCustomMeshObject(headBone.transform, "Hair_TopCrown", sphereUv7,
                new Vector3(0.0f, 0.28f, 0.02f), Quaternion.identity, new Vector3(0.78f, 0.46f, 0.76f), matBackHair);

            // Layered Front Bangs (ToonBang: casts sharp bang shadow onto lit forehead/cheek/sclera & reveals brow/eye via Stencil Bit 6!)
            // Roots tuck cleanly into Hair_TopCrown and arch forward (+X rotation swings -Y toward -Z) over the forehead:
            //   - Viewer-left bangs drape down across the eyebrow AND iris (showcases Hair-Over-Eye overlay!)
            //   - Center + Viewer-right bangs frame the lit forehead & upper brow so the open eye and sharp bang shadow on the lit cheek are unmistakable!
            CreateCustomMeshObject(headBone.transform, "Bang_CenterSwept", bangMesh,
                new Vector3(0.02f, 0.42f, -0.23f), Quaternion.Euler(21f, -5f, -12f), new Vector3(0.155f, 0.50f, 0.085f), matBang);
            CreateCustomMeshObject(headBone.transform, "Bang_OverLeftEye_Main", bangMesh,
                new Vector3(-0.13f, 0.41f, -0.23f), Quaternion.Euler(22f, 16f, 4f), new Vector3(0.200f, 0.62f, 0.095f), matBang);
            CreateCustomMeshObject(headBone.transform, "Bang_OverLeftEye_Outer", bangMesh,
                new Vector3(-0.25f, 0.36f, -0.18f), Quaternion.Euler(18f, 34f, 12f), new Vector3(0.165f, 0.60f, 0.090f), matBang);
            CreateCustomMeshObject(headBone.transform, "Bang_OverRightBrow_Short", bangMesh,
                new Vector3(+0.14f, 0.42f, -0.22f), Quaternion.Euler(22f, -16f, -6f), new Vector3(0.175f, 0.36f, 0.085f), matBang);
            CreateCustomMeshObject(headBone.transform, "Bang_RightTempleLock", bangMesh,
                new Vector3(+0.25f, 0.37f, -0.17f), Quaternion.Euler(18f, -34f, -12f), new Vector3(0.165f, 0.58f, 0.090f), matBang);

            // Back Hair Dome & Twin Side Locks (ToonHair: matching Angel Ring, thicker outline, NO BangMask)
            CreateCustomMeshObject(headBone.transform, "Hair_BackCrown", backHairMesh,
                new Vector3(0.0f, 0.04f, 0.03f), Quaternion.identity, new Vector3(0.45f, 0.50f, 0.45f), matBackHair);
            CreateCustomMeshObject(headBone.transform, "Hair_SideLockLeft", bangMesh,
                new Vector3(-0.35f, 0.24f, -0.08f), Quaternion.Euler(6f, 65f, 8f), new Vector3(0.19f, 0.74f, 0.12f), matBackHair);
            CreateCustomMeshObject(headBone.transform, "Hair_SideLockRight", bangMesh,
                new Vector3(+0.35f, 0.24f, -0.08f), Quaternion.Euler(6f, -65f, -8f), new Vector3(0.19f, 0.74f, 0.12f), matBackHair);

            // Attach VividToonCharacterController and configure head axes (facing -Z => forward = (0,0,-1), right = (-1,0,0), up = (0,1,0))
            var ctrl = hero.AddComponent<VividToonCharacterController>();
            var so = new SerializedObject(ctrl);
            so.FindProperty("m_HeadBone").objectReferenceValue = headBone.transform;
            so.FindProperty("m_HeadLocalForward").vector3Value = Vector3.back;
            so.FindProperty("m_HeadLocalRight").vector3Value = Vector3.left;
            so.FindProperty("m_HeadLocalUp").vector3Value = Vector3.up;
            so.FindProperty("m_CharacterId").intValue = 1;
            so.ApplyModifiedPropertiesWithoutUndo();
            ctrl.RebuildBindings();
            ctrl.PushPerObjectData();
        }

        private static void BuildEyeAssembly(
            Transform headBone, string name, float x, float y, float z, float yawDeg,
            Mesh eyeDiscMesh, Mesh browMesh,
            Material matSclera, Material matIris, Material matBrow)
        {
            var eyeRoot = new GameObject(name);
            eyeRoot.transform.SetParent(headBone, false);
            eyeRoot.transform.localPosition = new Vector3(x, y, z);
            eyeRoot.transform.localRotation = Quaternion.Euler(0.0f, yawDeg, 0.0f);

            // Sclera oval
            CreateCustomMeshObject(eyeRoot.transform, "Sclera", eyeDiscMesh,
                new Vector3(0.0f, 0.0f, 0.008f), Quaternion.identity, new Vector3(0.088f, 0.068f, 0.025f), matSclera);
            // Iris disc slightly in front of sclera
            CreateCustomMeshObject(eyeRoot.transform, "Iris", eyeDiscMesh,
                new Vector3(0.0f, -0.002f, -0.003f), Quaternion.identity, new Vector3(0.056f, 0.062f, 0.02f), matIris);
            // Bold Upper Eyelash
            CreateCustomMeshObject(eyeRoot.transform, "UpperEyelash", browMesh,
                new Vector3(0.0f, 0.056f, -0.008f), Quaternion.identity, new Vector3(0.105f, 0.028f, 0.025f), matBrow);
            // Eyebrow arc sitting cleanly above eye (overlapped by bangs to showcase Hair-Over-Eye!)
            CreateCustomMeshObject(eyeRoot.transform, "Eyebrow", browMesh,
                new Vector3(0.0f, 0.135f, -0.004f), Quaternion.Euler(0.0f, 0.0f, x < 0 ? 6f : -6f),
                new Vector3(0.115f, 0.022f, 0.022f), matBrow);
        }

        private static void BuildCalibrationShowcase(
            Transform parent, Mesh sphereUv7, Mesh cubeUv7,
            Material matPlinth, Material matBang, Material matHair, Material matIris,
            Material matBodySkin, Material matCloth, Material matMetal, Material matStocking)
        {
            var calRoot = new GameObject("MaterialCalibrationRow");
            calRoot.transform.SetParent(parent, false);

            // Left wing: Bang, General Hair, Eye Iris, Body Skin
            AddCalibrationStation(calRoot.transform, "Swatch_01_Bang", sphereUv7, matBang, matPlinth, new Vector3(-2.35f, 0.65f, 0.35f), 0.44f);
            AddCalibrationStation(calRoot.transform, "Swatch_02_Hair", sphereUv7, matHair, matPlinth, new Vector3(-1.60f, 0.65f, 0.15f), 0.44f);
            AddCalibrationStation(calRoot.transform, "Swatch_03_EyeIris", sphereUv7, matIris, matPlinth, new Vector3(-1.20f, 1.38f, 0.45f), 0.40f);
            AddCalibrationStation(calRoot.transform, "Swatch_04_BodySkin", sphereUv7, matBodySkin, matPlinth, new Vector3(-1.95f, 1.38f, 0.60f), 0.40f);

            // Right wing: Cloth, Metal MatCap, Stocking, and Hard-Edged UV7-Baked Cube (proving seamless outline!)
            AddCalibrationStation(calRoot.transform, "Swatch_05a_Cloth", sphereUv7, matCloth, matPlinth, new Vector3(+1.55f, 0.65f, 0.15f), 0.44f);
            AddCalibrationStation(calRoot.transform, "Swatch_05b_MetalGold", sphereUv7, matMetal, matPlinth, new Vector3(+2.30f, 0.65f, 0.35f), 0.44f);
            AddCalibrationStation(calRoot.transform, "Swatch_05c_Stocking", sphereUv7, matStocking, matPlinth, new Vector3(+1.25f, 1.38f, 0.45f), 0.40f);

            var cubeGo = CreateCustomMeshObject(calRoot.transform, "Swatch_UV7SmoothOutlineCube", cubeUv7,
                new Vector3(+2.05f, 1.38f, 0.55f), Quaternion.Euler(22f, 34f, 12f), Vector3.one * 0.36f, matCloth);
            CreatePrimitive(calRoot.transform, "Swatch_UV7Cube_Plinth", PrimitiveType.Cylinder,
                new Vector3(+2.05f, 0.50f, 0.55f), Quaternion.identity, new Vector3(0.42f, 0.50f, 0.42f), matPlinth);
            _ = cubeGo;
        }

        private static void AddCalibrationStation(
            Transform parent, string name, Mesh mesh, Material mat, Material plinthMat, Vector3 pos, float diameter)
        {
            CreateCustomMeshObject(parent, name, mesh, pos, Quaternion.Euler(0.0f, 180.0f, 0.0f), Vector3.one * diameter, mat);
            float plinthHeight = Mathf.Max(pos.y - diameter * 0.55f, 0.05f);
            CreatePrimitive(parent, name + "_Plinth", PrimitiveType.Cylinder,
                new Vector3(pos.x, plinthHeight * 0.5f, pos.z), Quaternion.identity,
                new Vector3(diameter * 0.85f, plinthHeight * 0.5f, diameter * 0.85f), plinthMat);
        }

        // --------------------------------------------------------------------
        // Procedural UV7-Baked Meshes
        // --------------------------------------------------------------------

        private static Mesh CreateAndBakePrimitiveMesh(PrimitiveType type, string assetPath)
        {
            var temp = GameObject.CreatePrimitive(type);
            try
            {
                var mesh = UnityEngine.Object.Instantiate(temp.GetComponent<MeshFilter>().sharedMesh);
                mesh.name = Path.GetFileNameWithoutExtension(assetPath);
                FillUniformVertexColor(mesh, Color.white);
                mesh.RecalculateTangents();
                var opts = ToonSmoothNormalBakeOptions.Default;
                ToonSmoothNormalBaker.BakeToUv7(mesh, in opts, out _);
                return SaveOrReplaceMeshAsset(mesh, assetPath);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(temp);
            }
        }

        private static Mesh CreateAndBakeAnimeHeadMesh(string assetPath)
        {
            const int rings = 28;
            const int slices = 36;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var colors = new List<Color>();
            var tris = new List<int>();

            for (int r = 0; r <= rings; r++)
            {
                float v = r / (float)rings; // 0 = bottom chin, 1 = crown
                float phi = (v - 0.5f) * Mathf.PI;
                float y = Mathf.Sin(phi);
                float ringR = Mathf.Cos(phi);

                // Subtle anime chin taper below y < 0
                float chinTaper = y < 0.0f ? Mathf.Lerp(1.0f, 0.72f, Mathf.Pow(-y, 1.35f)) : 1.0f;

                for (int s = 0; s <= slices; s++)
                {
                    float u = s / (float)slices;
                    float theta = u * Mathf.PI * 2.0f;
                    float x = Mathf.Sin(theta) * ringR * chinTaper;
                    float z = -Mathf.Cos(theta) * ringR * chinTaper;

                    // Subtle nose/jaw shaping on front hemisphere (z < 0)
                    if (z < 0.0f)
                        z *= 1.02f;

                    verts.Add(new Vector3(x, y, z));

                    // Planar front-projected UV for clean symmetric Face SDF & Cheek Blush mapping
                    float frontU = Mathf.Clamp01(0.5f + x * 0.52f);
                    float frontV = Mathf.Clamp01(0.5f + y * 0.52f);
                    uvs.Add(new Vector2(frontU, frontV));

                    // Taper outline Z-offset slightly around face front center so facial contours stay crisp
                    float frontFaceCenter = z < 0.0f ? Mathf.Clamp01(-z) : 0.0f;
                    colors.Add(new Color(0.85f, 0.35f + 0.5f * frontFaceCenter, 1.0f, 1.0f));
                }
            }

            int stride = slices + 1;
            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < slices; s++)
                {
                    int i0 = r * stride + s;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    tris.Add(i0); tris.Add(i2); tris.Add(i1);
                    tris.Add(i1); tris.Add(i2); tris.Add(i3);
                }
            }

            var mesh = new Mesh { name = Path.GetFileNameWithoutExtension(assetPath) };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var opts = ToonSmoothNormalBakeOptions.Default;
            ToonSmoothNormalBaker.BakeToUv7(mesh, in opts, out _);
            return SaveOrReplaceMeshAsset(mesh, assetPath);
        }

        private static Mesh CreateAndBakeBangStrandMesh(string assetPath)
        {
            // Sculpted curved 3D anime bang lock tapering smoothly to a pointed tip at y = -1.0
            const int segsY = 14;
            const int segsRing = 10;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var colors = new List<Color>();
            var tris = new List<int>();

            for (int iy = 0; iy <= segsY; iy++)
            {
                float t = iy / (float)segsY; // 0 = root (top), 1 = pointed tip (bottom)
                float y = -t;
                float width = Mathf.Sin(Mathf.Pow(1.0f - t, 0.72f) * Mathf.PI * 0.85f) * 0.55f + 0.04f * (1.0f - t);
                float thickness = Mathf.Lerp(0.32f, 0.05f, t);
                // Curve smoothly outward over forehead then gently back toward cheeks so Angel Ring arcs cleanly across brow
                float curveZ = -Mathf.Sin(t * Mathf.PI * 0.90f) * 0.42f;

                for (int ir = 0; ir <= segsRing; ir++)
                {
                    float u = ir / (float)segsRing;
                    float angle = u * Mathf.PI * 2.0f;
                    float x = Mathf.Cos(angle) * width;
                    float z = Mathf.Sin(angle) * thickness + curveZ;

                    verts.Add(new Vector3(x, y, z));
                    // Map front/back width gently into [0..0.28] U span so each lock gets 2-3 cohesive anime hair strands instead of dense stripes
                    float strandU = Mathf.Clamp01(0.5f + x * 0.42f) * 0.28f;
                    uvs.Add(new Vector2(strandU, 1.0f - t));
                    // R tapers outline width toward sharp bang tip (eliminates black blobs at tips!), A drives tip tint blend
                    float outlineWeight = Mathf.Lerp(0.95f, 0.18f, Mathf.Pow(t, 1.5f));
                    colors.Add(new Color(outlineWeight, 0.45f, Mathf.Lerp(0.78f, 1.0f, t), t));
                }
            }

            int stride = segsRing + 1;
            for (int iy = 0; iy < segsY; iy++)
            {
                for (int ir = 0; ir < segsRing; ir++)
                {
                    int i0 = iy * stride + ir;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    tris.Add(i0); tris.Add(i1); tris.Add(i2);
                    tris.Add(i1); tris.Add(i3); tris.Add(i2);
                }
            }

            var mesh = new Mesh { name = Path.GetFileNameWithoutExtension(assetPath) };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var opts = ToonSmoothNormalBakeOptions.Default;
            ToonSmoothNormalBaker.BakeToUv7(mesh, in opts, out _);
            return SaveOrReplaceMeshAsset(mesh, assetPath);
        }

        private static Mesh CreateAndBakeBackHairMesh(string assetPath)
        {
            // Voluminous sculpted dome covering crown, sides, and back of head (leaves front face open)
            const int rings = 22;
            const int slices = 30;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var colors = new List<Color>();
            var tris = new List<int>();

            for (int r = 0; r <= rings; r++)
            {
                float v = r / (float)rings;
                float phi = Mathf.Lerp(-0.42f * Mathf.PI, 0.50f * Mathf.PI, v);
                float y = Mathf.Sin(phi);
                float ringR = Mathf.Cos(phi);
                // Slight outward bob flare at lower hair edge
                float flare = y < -0.1f ? 1.0f + (-y - 0.1f) * 0.25f : 1.0f;

                for (int s = 0; s <= slices; s++)
                {
                    float u = s / (float)slices;
                    // Wrap from -130 deg to +130 deg around +Z (back) so front face (-Z) stays open
                    float theta = Mathf.Lerp(-0.72f * Mathf.PI, 0.72f * Mathf.PI, u);
                    float x = Mathf.Sin(theta) * ringR * flare;
                    float z = Mathf.Cos(theta) * ringR * flare;
                    verts.Add(new Vector3(x, y, z));
                    uvs.Add(new Vector2(u, v));
                    colors.Add(new Color(1.0f, 0.35f, 1.0f, 1.0f - v));
                }
            }

            int stride = slices + 1;
            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < slices; s++)
                {
                    int i0 = r * stride + s;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    tris.Add(i0); tris.Add(i1); tris.Add(i2);
                    tris.Add(i1); tris.Add(i3); tris.Add(i2);
                }
            }

            var mesh = new Mesh { name = Path.GetFileNameWithoutExtension(assetPath) };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var opts = ToonSmoothNormalBakeOptions.Default;
            ToonSmoothNormalBaker.BakeToUv7(mesh, in opts, out _);
            return SaveOrReplaceMeshAsset(mesh, assetPath);
        }

        private static Mesh CreateAndBakeEyeDiscMesh(string assetPath)
        {
            // Gently domed front-facing disc (-Z normal) for anime sclera/iris
            const int rings = 6;
            const int slices = 24;
            var verts = new List<Vector3> { new(0.0f, 0.0f, -0.18f) };
            var uvs = new List<Vector2> { new(0.5f, 0.5f) };
            var colors = new List<Color> { Color.white };
            var tris = new List<int>();

            for (int r = 1; r <= rings; r++)
            {
                float rf = r / (float)rings;
                float z = -0.18f * Mathf.Cos(rf * Mathf.PI * 0.5f);
                for (int s = 0; s < slices; s++)
                {
                    float angle = (s / (float)slices) * Mathf.PI * 2.0f;
                    float x = Mathf.Cos(angle) * rf;
                    float y = Mathf.Sin(angle) * rf;
                    verts.Add(new Vector3(x, y, z));
                    uvs.Add(new Vector2(0.5f + x * 0.5f, 0.5f + y * 0.5f));
                    colors.Add(Color.white);
                }
            }

            for (int s = 0; s < slices; s++)
            {
                int next = (s + 1) % slices;
                tris.Add(0);
                tris.Add(1 + next);
                tris.Add(1 + s);
            }

            for (int r = 1; r < rings; r++)
            {
                int rowA = 1 + (r - 1) * slices;
                int rowB = 1 + r * slices;
                for (int s = 0; s < slices; s++)
                {
                    int next = (s + 1) % slices;
                    // Clockwise when viewed from -Z => front-facing normal toward -Z (matches center fan!)
                    tris.Add(rowA + s);
                    tris.Add(rowB + next);
                    tris.Add(rowA + next);
                    tris.Add(rowA + s);
                    tris.Add(rowB + s);
                    tris.Add(rowB + next);
                }
            }

            var mesh = new Mesh { name = Path.GetFileNameWithoutExtension(assetPath) };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var opts = ToonSmoothNormalBakeOptions.Default;
            ToonSmoothNormalBaker.BakeToUv7(mesh, in opts, out _);
            return SaveOrReplaceMeshAsset(mesh, assetPath);
        }

        private static Mesh CreateAndBakeEyebrowArcMesh(string assetPath)
        {
            const int segs = 12;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var colors = new List<Color>();
            var tris = new List<int>();

            for (int i = 0; i <= segs; i++)
            {
                float t = i / (float)segs;
                float x = (t - 0.5f) * 2.0f;
                float archY = Mathf.Sin(t * Mathf.PI) * 0.65f;
                float halfH = (0.35f + 0.65f * Mathf.Sin(t * Mathf.PI)) * 0.5f;
                float curveZ = (x * x) * 0.45f;

                verts.Add(new Vector3(x, archY - halfH, curveZ));
                verts.Add(new Vector3(x, archY + halfH, curveZ));
                uvs.Add(new Vector2(t, 0.0f));
                uvs.Add(new Vector2(t, 1.0f));
                colors.Add(Color.white);
                colors.Add(Color.white);
            }

            for (int i = 0; i < segs; i++)
            {
                int a = i * 2;
                int b = a + 1;
                int c = a + 2;
                int d = a + 3;
                // Front-facing toward -Z
                tris.Add(a); tris.Add(b); tris.Add(c);
                tris.Add(b); tris.Add(d); tris.Add(c);
            }

            var mesh = new Mesh { name = Path.GetFileNameWithoutExtension(assetPath) };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var opts = ToonSmoothNormalBakeOptions.Default;
            ToonSmoothNormalBaker.BakeToUv7(mesh, in opts, out _);
            return SaveOrReplaceMeshAsset(mesh, assetPath);
        }

        // --------------------------------------------------------------------
        // Procedural LookDev Textures
        // --------------------------------------------------------------------

        private static Texture2D CreateOrUpdateFaceSdfTexture(string path)
        {
            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, linear: true);
            for (int y = 0; y < size; y++)
            {
                float v = y / (float)(size - 1);
                // Anime stylized cheek/nose SDF profile: smoothly sweeps from left to right with a subtle nose bridge kink
                float noseBridge = Mathf.Exp(-Mathf.Pow((v - 0.50f) / 0.14f, 2.0f)) * 0.08f;
                float chinCurve = Mathf.Pow(Mathf.Clamp01(0.45f - v), 1.6f) * 0.14f;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)(size - 1);
                    float sdf = Mathf.Clamp01(u * 0.92f + 0.04f + noseBridge - chinCurve);
                    tex.SetPixel(x, y, new Color(sdf, sdf, sdf, 1.0f));
                }
            }
            tex.Apply();
            return WritePngTexture(tex, path, isSRGB: false, clamp: true);
        }

        private static Texture2D CreateOrUpdateSkinMaskTexture(string path)
        {
            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, linear: true);
            for (int y = 0; y < size; y++)
            {
                float v = y / (float)(size - 1);
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)(size - 1);
                    // R: Twin soft cheek blush ovals
                    float blushL = Mathf.Exp(-(Mathf.Pow((u - 0.30f) / 0.09f, 2f) + Mathf.Pow((v - 0.39f) / 0.055f, 2f)));
                    float blushR = Mathf.Exp(-(Mathf.Pow((u - 0.70f) / 0.09f, 2f) + Mathf.Pow((v - 0.39f) / 0.055f, 2f)));
                    float blush = Mathf.Clamp01(blushL + blushR);

                    // G: Soft lower-lip highlight
                    float lip = Mathf.Exp(-(Mathf.Pow((u - 0.50f) / 0.055f, 2f) + Mathf.Pow((v - 0.28f) / 0.022f, 2f)));

                    tex.SetPixel(x, y, new Color(blush, lip, 1.0f, 1.0f));
                }
            }
            tex.Apply();
            return WritePngTexture(tex, path, isSRGB: false, clamp: true);
        }

        private static Texture2D CreateOrUpdateHairMaskTexture(string path)
        {
            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, linear: true);
            for (int y = 0; y < size; y++)
            {
                float v = y / (float)(size - 1); // 0 = tip, 1 = root
                float angelBand = Mathf.Exp(-Mathf.Pow((v - 0.60f) / 0.16f, 2f));
                float ao = Mathf.Lerp(0.75f, 0.42f, Mathf.Pow(v, 2.2f)); // Slightly darker hair root
                float tipFade = Mathf.Clamp01((0.35f - v) / 0.35f);

                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)(size - 1);
                    // Multi-frequency vertical strand noise for crisp jagged anime Angel Ring
                    float strand = 0.5f
                        + 0.26f * Mathf.Sin(u * Mathf.PI * 20.0f)
                        + 0.14f * Mathf.Sin(u * Mathf.PI * 44.0f + 1.3f)
                        + 0.06f * Mathf.Sin(u * Mathf.PI * 84.0f + 2.7f);
                    tex.SetPixel(x, y, new Color(Mathf.Clamp01(strand), ao, angelBand, tipFade));
                }
            }
            tex.Apply();
            return WritePngTexture(tex, path, isSRGB: false, clamp: false);
        }

        private static Texture2D CreateOrUpdateIrisTexture(string path)
        {
            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, linear: false);
            Color limbus = new(0.06f, 0.08f, 0.22f, 1.0f);
            Color upperIris = new(0.14f, 0.26f, 0.62f, 1.0f);
            Color lowerIris = new(0.28f, 0.78f, 0.96f, 1.0f);
            Color pupilCol = new(0.05f, 0.06f, 0.16f, 1.0f);

            for (int y = 0; y < size; y++)
            {
                float v = y / (float)(size - 1);
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)(size - 1);
                    float dx = (u - 0.5f) * 2.0f;
                    float dy = (v - 0.5f) * 2.0f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float angle = Mathf.Atan2(dy, dx);

                    float stroma = 0.5f + 0.5f * Mathf.Sin(angle * 28.0f + r * 6.0f);
                    Color baseGrad = Color.Lerp(lowerIris, upperIris, Mathf.Clamp01(v * 1.15f - 0.05f));
                    baseGrad *= Mathf.Lerp(0.85f, 1.15f, stroma * 0.45f);

                    // Dark limbus outer border
                    float limbusMask = HlslSmoothStep(0.74f, 0.94f, r);
                    Color col = Color.Lerp(baseGrad, limbus, limbusMask);

                    // Oval pupil center
                    float pupilR = Mathf.Sqrt(dx * dx * 1.25f + dy * dy * 0.9f);
                    float pupilMask = 1.0f - HlslSmoothStep(0.28f, 0.39f, pupilR);
                    col = Color.Lerp(col, pupilCol, pupilMask);

                    tex.SetPixel(x, y, col);
                }
            }
            tex.Apply();
            return WritePngTexture(tex, path, isSRGB: true, clamp: true);
        }

        private static Texture2D CreateOrUpdateMetalMatCapTexture(string path)
        {
            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, linear: false);
            for (int y = 0; y < size; y++)
            {
                float ny = (y / (float)(size - 1)) * 2.0f - 1.0f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x / (float)(size - 1)) * 2.0f - 1.0f;
                    float r2 = nx * nx + ny * ny;
                    float nz = Mathf.Sqrt(Mathf.Max(1.0f - r2, 0.0f));
                    // Crisp stylized studio horizon band + bright key reflection dot
                    float band = HlslSmoothStep(-0.15f, 0.22f, ny + nx * 0.25f);
                    float hotSpot = Mathf.Exp(-(Mathf.Pow(nx - 0.32f, 2f) + Mathf.Pow(ny - 0.42f, 2f)) * 18.0f);
                    float rimBounce = Mathf.Pow(1.0f - nz, 2.5f) * 0.45f;
                    Color sky = new(1.0f, 0.94f, 0.78f, 1.0f);
                    Color ground = new(0.24f, 0.16f, 0.10f, 1.0f);
                    Color c = Color.Lerp(ground, sky, band) + Color.white * (hotSpot * 1.1f) + new Color(0.75f, 0.85f, 1.0f) * rimBounce;
                    c.a = 1.0f;
                    tex.SetPixel(x, y, c);
                }
            }
            tex.Apply();
            return WritePngTexture(tex, path, isSRGB: true, clamp: true);
        }

        private static Texture2D CreateOrUpdateRampAtlasTexture(string path)
        {
            const int w = 256;
            const int h = 16;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, linear: false);
            for (int y = 0; y < h; y++)
            {
                int row = y / 4; // 0=Skin, 1=Hair, 2=Cloth, 3=Metal
                for (int x = 0; x < w; x++)
                {
                    float u = x / (float)(w - 1);
                    Color c;
                    if (row == 0) // Skin: warm peach terminator band
                    {
                        float s = HlslSmoothStep(0.42f, 0.56f, u);
                        float mid = Mathf.Exp(-Mathf.Pow((u - 0.49f) / 0.055f, 2f));
                        c = Color.Lerp(new Color(0.76f, 0.56f, 0.62f), Color.white, s);
                        c = Color.Lerp(c, new Color(0.98f, 0.62f, 0.54f), mid * 0.42f);
                    }
                    else if (row == 1) // Hair: cool violet shadow step
                    {
                        float s = HlslSmoothStep(0.45f, 0.55f, u);
                        c = Color.Lerp(new Color(0.50f, 0.42f, 0.72f), Color.white, s);
                    }
                    else if (row == 2) // Cloth: clean crisp 2-tone cel
                    {
                        float s = HlslSmoothStep(0.47f, 0.53f, u);
                        c = Color.Lerp(new Color(0.46f, 0.44f, 0.70f), Color.white, s);
                    }
                    else // Metal: multi-band anime metallic ramp
                    {
                        float s1 = HlslSmoothStep(0.32f, 0.38f, u);
                        float s2 = HlslSmoothStep(0.68f, 0.76f, u);
                        c = Color.Lerp(new Color(0.42f, 0.28f, 0.16f), new Color(0.88f, 0.74f, 0.44f), s1);
                        c = Color.Lerp(c, new Color(1.0f, 0.98f, 0.90f), s2);
                    }
                    c.a = 1.0f;
                    tex.SetPixel(x, y, c);
                }
            }
            tex.Apply();
            return WritePngTexture(tex, path, isSRGB: true, clamp: true);
        }

        private static Texture2D WritePngTexture(Texture2D tex, string assetPath, bool isSRGB, bool clamp)
        {
            byte[] png = tex.EncodeToPNG();
            UnityEngine.Object.DestroyImmediate(tex);
            File.WriteAllBytes(assetPath, png);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);

            if (AssetImporter.GetAtPath(assetPath) is TextureImporter importer)
            {
                importer.sRGBTexture = isSRGB;
                importer.mipmapEnabled = false;
                importer.wrapMode = clamp ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        // --------------------------------------------------------------------
        // Material & Volume Helpers
        // --------------------------------------------------------------------

        private static Material CreateOrUpdatePbrMaterial(string path, Shader shader, Color color, float metallic, float smoothness)
        {
            var mat = LoadOrCreateMaterial(path, shader);
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateHairMaterial(
            string path, Shader shader, Texture2D hairMask, Texture2D rampAtlas,
            Color baseColor, Color shadowTint, Color specColor, Color tipColor,
            float tipStrength, float outlineWidth, float rimIntensity)
        {
            var mat = LoadOrCreateMaterial(path, shader);
            mat.SetColor("_BaseColor", baseColor);
            mat.SetTexture("_HairMaskMap", hairMask);
            mat.SetTexture("_RampAtlas", rampAtlas);
            mat.SetFloat("_UseRampAtlas", 1.0f);
            mat.SetFloat("_RampRowIndex", 0.375f);
            mat.SetColor("_ShadowTint", shadowTint);
            mat.SetColor("_HairSpecularColor", specColor);
            mat.SetFloat("_HairPrimaryIntensity", 1.15f);
            mat.SetFloat("_HairPrimaryPower", 48.0f);
            mat.SetFloat("_HairPrimaryShift", -0.18f);
            mat.SetFloat("_HairSecondaryIntensity", 0.42f);
            mat.SetFloat("_HairShiftNoiseScale", 0.34f);
            mat.SetFloat("_HairSpecThreshold", 0.48f);
            mat.SetFloat("_HairSpecSoftness", 0.07f);
            mat.SetColor("_HairTipTintColor", tipColor);
            mat.SetFloat("_HairTipTintStrength", tipStrength);
            mat.SetColor("_RimColor", new Color(0.86f, 0.90f, 1.0f, 1.0f));
            mat.SetFloat("_RimIntensity", rimIntensity);
            mat.SetFloat("_RimWidthPx", 2.2f);
            mat.SetColor("_OutlineColor", new Color(0.14f, 0.10f, 0.26f, 1.0f));
            mat.SetFloat("_OutlineWidth", outlineWidth);
            mat.SetFloat("_OutlineZOffset", 0.6f);
            ToonMaterialUtility.SetupToonMaterial(mat);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateEyeMaterial(
            string path, Shader shader, int partIndex,
            Texture2D baseMap, Texture2D matCap, Color baseColor,
            float overlayAlpha, float bangShadowStrength)
        {
            var mat = LoadOrCreateMaterial(path, shader);
            mat.SetFloat("_ToonEyePart", partIndex);
            mat.DisableKeyword("_TOONEYEPART_IRIS");
            mat.DisableKeyword("_TOONEYEPART_SCLERA");
            mat.DisableKeyword("_TOONEYEPART_BROWLASH");
            if (partIndex == 0) mat.EnableKeyword("_TOONEYEPART_IRIS");
            else if (partIndex == 1) mat.EnableKeyword("_TOONEYEPART_SCLERA");
            else mat.EnableKeyword("_TOONEYEPART_BROWLASH");

            if (baseMap != null) mat.SetTexture("_BaseMap", baseMap);
            if (matCap != null) mat.SetTexture("_MatCapMap", matCap);
            mat.SetColor("_BaseColor", baseColor);
            mat.SetFloat("_EyeOverlayAlpha", overlayAlpha);
            mat.SetFloat("_BangShadowStrength", bangShadowStrength);
            mat.SetFloat("_BangShadowOffset", 1.15f);
            mat.SetFloat("_CatchlightIntensity", partIndex == 0 ? 1.15f : 0.0f);
            mat.SetFloat("_IrisCausticStrength", partIndex == 0 ? 0.85f : 0.0f);
            mat.SetFloat("_IrisMinBrightness", partIndex == 0 ? 0.25f : 0.0f);
            ToonMaterialUtility.SetupToonMaterial(mat);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateSkinMaterial(
            string path, Shader shader, bool isFace,
            Texture2D faceSdf, Texture2D skinMask, Texture2D rampAtlas)
        {
            var mat = LoadOrCreateMaterial(path, shader);
            mat.SetFloat("_ToonSkinMode", isFace ? 0.0f : 1.0f);
            mat.DisableKeyword("_TOONSKINMODE_FACE");
            mat.DisableKeyword("_TOONSKINMODE_BODY");
            mat.DisableKeyword("_TOONSKINMODE_STOCKING");
            mat.EnableKeyword(isFace ? "_TOONSKINMODE_FACE" : "_TOONSKINMODE_BODY");

            mat.SetColor("_BaseColor", new Color(1.0f, 0.90f, 0.85f, 1.0f));
            mat.SetTexture("_RampAtlas", rampAtlas);
            mat.SetFloat("_UseRampAtlas", 1.0f);
            mat.SetFloat("_RampRowIndex", 0.125f);
            mat.SetColor("_ShadowTint", new Color(0.88f, 0.68f, 0.68f, 1.0f));
            mat.SetFloat("_SkinSssBandStrength", 0.34f);
            mat.SetColor("_OutlineColor", new Color(0.45f, 0.24f, 0.22f, 1.0f));
            mat.SetFloat("_OutlineWidth", isFace ? 1.35f : 1.75f);
            mat.SetFloat("_OutlineZOffset", isFace ? 1.0f : 0.5f);
            mat.SetFloat("_RimIntensity", isFace ? 0.45f : 0.75f);
            mat.SetFloat("_RimWidthPx", isFace ? 1.8f : 2.2f);

            if (isFace)
            {
                if (faceSdf != null) mat.SetTexture("_FaceSDFMap", faceSdf);
                if (skinMask != null) mat.SetTexture("_SkinMaskMap", skinMask);
                mat.SetFloat("_UseFaceSDF", 1.0f);
                mat.SetFloat("_FaceSDFSoftness", 0.040f);
                mat.SetFloat("_BlushStrength", 0.46f);
                mat.SetFloat("_BangShadowOffset", 1.65f);
                mat.SetFloat("_BangShadowStrength", 0.96f);
                mat.SetColor("_BangShadowTint", new Color(0.56f, 0.42f, 0.64f, 1.0f));
                mat.SetFloat("_EnvShadowWeight", 0.18f);
            }
            else
            {
                mat.SetFloat("_EnvShadowWeight", 0.75f);
            }

            ToonMaterialUtility.SetupToonMaterial(mat);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateToonLitMaterial(
            string path, Shader shader, int presetIndex,
            Texture2D rampAtlas, Texture2D matCap,
            Color baseColor, Color shadowTint, Color rimColor,
            float rimIntensity, float rimWidthPx, float outlineWidth)
        {
            var mat = LoadOrCreateMaterial(path, shader);
            mat.SetFloat("_ToonMaterialType", presetIndex);
            mat.DisableKeyword("_TOONMATERIALTYPE_CLOTH");
            mat.DisableKeyword("_TOONMATERIALTYPE_METAL");
            mat.DisableKeyword("_TOONMATERIALTYPE_SILK");
            mat.DisableKeyword("_TOONMATERIALTYPE_STOCKING");
            if (presetIndex == 0) mat.EnableKeyword("_TOONMATERIALTYPE_CLOTH");
            else if (presetIndex == 1) mat.EnableKeyword("_TOONMATERIALTYPE_METAL");
            else if (presetIndex == 2) mat.EnableKeyword("_TOONMATERIALTYPE_SILK");
            else mat.EnableKeyword("_TOONMATERIALTYPE_STOCKING");

            mat.SetColor("_BaseColor", baseColor);
            mat.SetTexture("_RampAtlas", rampAtlas);
            mat.SetFloat("_UseRampAtlas", 1.0f);
            mat.SetFloat("_RampRowIndex", presetIndex == 1 ? 0.875f : 0.625f);
            mat.SetColor("_ShadowTint", shadowTint);
            if (matCap != null) mat.SetTexture("_MatCapMap", matCap);
            mat.SetFloat("_MatCapIntensity", presetIndex == 1 ? 1.1f : 0.0f);
            mat.SetFloat("_SpecularIntensity", presetIndex == 1 ? 1.35f : 0.45f);
            mat.SetColor("_RimColor", rimColor);
            mat.SetFloat("_RimIntensity", rimIntensity);
            mat.SetFloat("_RimWidthPx", rimWidthPx);
            mat.SetColor("_OutlineColor", new Color(0.14f, 0.12f, 0.22f, 1.0f));
            mat.SetFloat("_OutlineWidth", outlineWidth);
            ToonMaterialUtility.SetupToonMaterial(mat);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void CreateOrUpdateStudioVolumeProfile()
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                profile.name = "ToonLookDev_StudioVolume";
                AssetDatabase.CreateAsset(profile, VolumeProfilePath);
            }

            var toonVol = GetOrAddVolumeComponent<VividToonRenderingVolume>(profile);
            toonVol.active = true;
            toonVol.enableToonRendering.overrideState = true;
            toonVol.enableToonRendering.value = true;
            toonVol.enableBangDepthShadow.overrideState = true;
            toonVol.enableBangDepthShadow.value = true;
            toonVol.useStencilBangShadow.overrideState = true;
            toonVol.useStencilBangShadow.value = true;
            toonVol.enableOutline.overrideState = true;
            toonVol.enableOutline.value = true;
            toonVol.enableEyeOverlay.overrideState = true;
            toonVol.enableEyeOverlay.value = true;
            toonVol.maxDirectLuminance.overrideState = true;
            toonVol.maxDirectLuminance.value = 2.6f;
            toonVol.minAmbientFloor.overrideState = true;
            toonVol.minAmbientFloor.value = 0.12f;
            toonVol.outlineGlobalScale.overrideState = true;
            toonVol.outlineGlobalScale.value = 1.0f;
            toonVol.rimGlobalScale.overrideState = true;
            toonVol.rimGlobalScale.value = 1.0f;
            toonVol.bangShadowGlobalStrength.overrideState = true;
            toonVol.bangShadowGlobalStrength.value = 1.0f;
            toonVol.eyeOverlayGlobalAlpha.overrideState = true;
            toonVol.eyeOverlayGlobalAlpha.value = 1.0f;
            toonVol.eyeOverlayMaxDepthGapMeters.overrideState = true;
            toonVol.eyeOverlayMaxDepthGapMeters.value = 0.20f;

            var sky = GetOrAddVolumeComponent<SkySettingsVolume>(profile);
            sky.active = true;
            sky.skyType.overrideState = true;
            sky.skyType.value = SkyType.None;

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
            exposure.exposureCompensation.value = 0.25f;

            var tonemap = GetOrAddVolumeComponent<Tonemapping>(profile);
            tonemap.active = true;
            tonemap.mode.overrideState = true;
            tonemap.mode.value = TonemappingMode.KhronosPBR;

            var bloom = GetOrAddVolumeComponent<Bloom>(profile);
            bloom.active = false;

            var vsm = GetOrAddVolumeComponent<VirtualShadowMapVolume>(profile);
            vsm.active = true;
            vsm.screenSpaceShadowDenoise.overrideState = true;
            vsm.screenSpaceShadowDenoise.value = true;
            vsm.virtualShadowMapSMRTTemporalDenoise.overrideState = true;
            vsm.virtualShadowMapSMRTTemporalDenoise.value = false;

            EditorUtility.SetDirty(profile);
        }

        private static string ResolveSourceRenderGraphPath()
        {
            if (GraphicsSettings.currentRenderPipeline is VividRenderPipelineAsset rp && rp.RenderGraphAsset != null)
            {
                string activePath = AssetDatabase.GetAssetPath(rp.RenderGraphAsset);
                if (!string.IsNullOrEmpty(activePath) && File.Exists(activePath)
                    && !string.Equals(activePath, RenderGraphPath, StringComparison.OrdinalIgnoreCase))
                {
                    return activePath;
                }
            }

            return StandardRenderGraphFallback;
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

        private static Material LoadOrCreateMaterial(string path, Shader shader)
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
            return mat;
        }

        private static Mesh SaveOrReplaceMeshAsset(Mesh mesh, string assetPath)
        {
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if (existing != null)
            {
                EditorUtility.CopySerialized(mesh, existing);
                UnityEngine.Object.DestroyImmediate(mesh);
                EditorUtility.SetDirty(existing);
                return existing;
            }

            AssetDatabase.CreateAsset(mesh, assetPath);
            return mesh;
        }

        private static float HlslSmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / Mathf.Max(edge1 - edge0, 1e-6f));
            return t * t * (3.0f - 2.0f * t);
        }

        private static void FillUniformVertexColor(Mesh mesh, Color color)
        {
            var colors = new Color[mesh.vertexCount];
            for (int i = 0; i < colors.Length; i++)
                colors[i] = color;
            mesh.colors = colors;
        }

        private static GameObject CreateCustomMeshObject(
            Transform parent, string name, Mesh mesh, Vector3 localPos, Quaternion localRot, Vector3 localScale, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = localScale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return go;
        }

        private static void CreatePrimitive(
            Transform parent, string name, PrimitiveType type, Vector3 localPos, Quaternion localRot, Vector3 localScale, Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = localScale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            UnityEngine.Object.DestroyImmediate(go.GetComponent<Collider>());
        }

        private static void EnsureFolder(string assetPath)
        {
            if (AssetDatabase.IsValidFolder(assetPath))
                return;
            string parent = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            string folderName = Path.GetFileName(assetPath);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
                EnsureFolder(parent);
            if (!string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(folderName))
                AssetDatabase.CreateFolder(parent, folderName);
        }
    }
}
