using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.Particle;

namespace VividRP.Samples.ParticleLookDev.Editor
{
    /// <summary>
    /// Builds the VividRP Particle System & Unlit VFX Showcase scene demonstrating:
    ///   Row 1 (Back Terrace — Stages 0-3 Core Pipeline):
    ///     01. Lit Smoke + Backlit Translucency + VSM Shadows + Soft Particles + OldestInFront sorting (CPU Burst)
    ///     02. HDR Emissive Fire + Soft Particles + Dynamic Particle Lights + Turbulence Noise (CPU Burst)
    ///     03. PerParticle Trails + Ribbon Trails with ParticleTrailUnlit (CPU Burst)
    ///     04. Donut Shape + Opaque Lit Mesh Instancing + VSM Shadows + Per-Particle Motion Vectors (CPU Burst)
    ///     05. GPU Compute 20K Fountain + RenderMeshIndirect + Analytical Plane Collision Deflector (Stage 3 GPU)
    ///     06. GPU Compute Stretched Sparks + Edge Curtain + GlobalSDF / ScreenSpaceDepth Collision (Stage 3 GPU)
    ///   Row 2 (Front Gallery — Extended Unlit VFX Shader Showcase):
    ///     07. Noise Dissolve + HDR Burn Edge + Per-Particle CustomData1.x Lifetime Dissolve
    ///     08. Noise UV Distortion + HDR Color Perturbation + Scrolling Plasma Turbulence
    ///     09. Detail Color Map + Main/Detail Dual HDR Tint Multi-Layer Arcane Sigil
    ///     10. Depth-Based Soft Particle Fade A/B Comparison (Left: Hard Cut OFF vs Right: Soft Depth Fade ON)
    ///     11. Full-Stack Unlit VFX Combo (All 5 Features on Particles + Extended ParticleTrailUnlit Ribbons)
    /// </summary>
    public static class ParticleLookDevSceneBuilder
    {
        private const string PackageRoot = "Packages/com.vivid.render-pipelines/Samples/ParticleLookDev";
        private const string MaterialsRoot = PackageRoot + "/Materials";
        private const string TexturesRoot = PackageRoot + "/Textures";
        private const string ScenePath = PackageRoot + "/ParticleLookDev.unity";
        private const string VolumeProfilePath = PackageRoot + "/ParticleLookDev_StudioVolume.asset";

        private const string SoftGlowTexPath = TexturesRoot + "/Particle_SoftGlow.png";
        private const string SoftSmokeTexPath = TexturesRoot + "/Particle_SoftSmoke.png";
        private const string VfxNoiseTexPath = TexturesRoot + "/Particle_VfxNoise.png";
        private const string VfxVoronoiTexPath = TexturesRoot + "/Particle_VfxVoronoi.png";
        private const string VfxDetailRingTexPath = TexturesRoot + "/Particle_VfxDetailRing.png";
        private const string TmpMaterialPath = "Packages/com.vivid.render-pipelines/Samples/FurLookDev/Materials/Studio_TMP_SDF.mat";

        private const float PlinthHeight = 0.55f;
        private const float BackRowElevation = 0.35f;
        private const float StationZ = 1.35f;
        private const float VfxStationZ = -1.75f;
        private static readonly float[] StationX = { -4.5f, -2.7f, -0.9f, 0.9f, 2.7f, 4.5f };
        private static readonly float[] VfxStationX = { -3.6f, -1.8f, 0.0f, 1.8f, 3.6f };

        [MenuItem("VividRP/Particles/Build ParticleLookDev Showcase Scene")]
        public static void BuildShowcaseScene()
        {
            EnsureFolder(PackageRoot);
            EnsureFolder(MaterialsRoot);
            EnsureFolder(TexturesRoot);

            Texture2D softGlowTex = EnsureProceduralTexture(SoftGlowTexPath, isSmoke: false);
            Texture2D softSmokeTex = EnsureProceduralTexture(SoftSmokeTexPath, isSmoke: true);
            Texture2D vfxNoiseTex = EnsureTileableVfxNoiseTexture(VfxNoiseTexPath);
            Texture2D vfxVoronoiTex = EnsureTileableVoronoiTexture(VfxVoronoiTexPath);
            Texture2D vfxDetailRingTex = EnsureDetailRingTexture(VfxDetailRingTexPath);

            Shader standardShader = Shader.Find("VividRP/Material/StandardLitSlab");
            Shader particleUnlitShader = Shader.Find("VividRP/Particles/Unlit");
            Shader particleLitShader = Shader.Find("VividRP/Particles/Lit");
            Shader particleTrailShader = Shader.Find("VividRP/Particles/TrailUnlit");

            if (standardShader == null || particleUnlitShader == null || particleLitShader == null || particleTrailShader == null)
            {
                Debug.LogError(
                    "[ParticleLookDev] Missing required shaders. " +
                    $"Standard={standardShader != null}, Unlit={particleUnlitShader != null}, " +
                    $"Lit={particleLitShader != null}, Trail={particleTrailShader != null}");
                return;
            }

            // Studio surface materials
            Material matFloor = CreateOrUpdateStudioLitMaterial(
                MaterialsRoot + "/ParticleStudio_Floor.mat", standardShader,
                new Color(0.14f, 0.16f, 0.19f, 1.0f), metallic: 0.05f, smoothness: 0.30f);
            Material matWall = CreateOrUpdateStudioLitMaterial(
                MaterialsRoot + "/ParticleStudio_Wall.mat", standardShader,
                new Color(0.08f, 0.09f, 0.11f, 1.0f), metallic: 0.0f, smoothness: 0.14f);
            Material matPlinth = CreateOrUpdateStudioLitMaterial(
                MaterialsRoot + "/ParticleStudio_Plinth.mat", standardShader,
                new Color(0.20f, 0.22f, 0.26f, 1.0f), metallic: 0.12f, smoothness: 0.36f);
            Material matHeaderBar = CreateOrUpdateStudioLitMaterial(
                MaterialsRoot + "/ParticleStudio_HeaderBar.mat", standardShader,
                new Color(0.04f, 0.05f, 0.07f, 1.0f), metallic: 0.0f, smoothness: 0.18f);
            Material matDeflector = CreateOrUpdateStudioLitMaterial(
                MaterialsRoot + "/ParticleStudio_Deflector.mat", standardShader,
                new Color(0.28f, 0.42f, 0.56f, 1.0f), metallic: 0.55f, smoothness: 0.65f);
            Material matObstacle = CreateOrUpdateStudioLitMaterial(
                MaterialsRoot + "/ParticleStudio_Obstacle.mat", standardShader,
                new Color(0.46f, 0.36f, 0.24f, 1.0f), metallic: 0.65f, smoothness: 0.72f);

            // Particle materials
            Material matLitSmoke = CreateOrUpdateParticleLitMaterial(
                MaterialsRoot + "/Particle_01_LitSmoke.mat",
                particleLitShader,
                transparent: true,
                additive: false,
                baseMap: softSmokeTex,
                baseColor: new Color(0.84f, 0.87f, 0.92f, 0.82f),
                emissionColor: Color.black,
                metallic: 0.0f,
                smoothness: 0.12f,
                billboardNormalBlend: 0.78f,
                backlitTranslucency: 0.75f,
                backlitColor: new Color(1.0f, 0.86f, 0.62f, 1.0f),
                backlitWrap: 0.55f,
                shadowOpacityScale: 0.65f,
                softParticles: true,
                softNear: 0.08f,
                softFar: 0.65f);

            Material matHdrFire = CreateOrUpdateParticleUnlitMaterial(
                MaterialsRoot + "/Particle_02_HdrFire.mat",
                particleUnlitShader,
                transparent: true,
                additive: true,
                baseMap: softSmokeTex,
                baseColor: new Color(1.0f, 0.92f, 0.76f, 0.90f),
                emissionColor: new Color(3.4f, 1.25f, 0.22f, 1.0f),
                softParticles: true,
                softNear: 0.05f,
                softFar: 0.45f);

            Material matFireEmbers = CreateOrUpdateParticleUnlitMaterial(
                MaterialsRoot + "/Particle_02_FireEmbers.mat",
                particleUnlitShader,
                transparent: true,
                additive: true,
                baseMap: softGlowTex,
                baseColor: Color.white,
                emissionColor: new Color(4.0f, 1.8f, 0.35f, 1.0f),
                softParticles: false,
                softNear: 0.0f,
                softFar: 0.2f);

            Material matTrailHead = CreateOrUpdateParticleUnlitMaterial(
                MaterialsRoot + "/Particle_03_TrailHead.mat",
                particleUnlitShader,
                transparent: true,
                additive: true,
                baseMap: softGlowTex,
                baseColor: Color.white,
                emissionColor: new Color(0.45f, 2.4f, 3.6f, 1.0f),
                softParticles: false,
                softNear: 0.0f,
                softFar: 0.2f);

            Material matTrailPerParticle = CreateOrUpdateParticleTrailMaterial(
                MaterialsRoot + "/Particle_03_TrailCyan.mat",
                particleTrailShader,
                baseColor: new Color(0.35f, 0.90f, 1.0f, 0.90f),
                emissionColor: new Color(0.30f, 1.90f, 3.00f, 1.0f));

            Material matTrailRibbon = CreateOrUpdateParticleTrailMaterial(
                MaterialsRoot + "/Particle_03_TrailRibbon.mat",
                particleTrailShader,
                baseColor: new Color(1.0f, 0.55f, 0.85f, 0.90f),
                emissionColor: new Color(2.60f, 0.65f, 1.90f, 1.0f));

            Material matOpaqueMeshLit = CreateOrUpdateParticleLitMaterial(
                MaterialsRoot + "/Particle_04_OpaqueMeshLit.mat",
                particleLitShader,
                transparent: false,
                additive: false,
                baseMap: null,
                baseColor: new Color(0.68f, 0.70f, 0.74f, 1.0f),
                emissionColor: Color.black,
                metallic: 0.25f,
                smoothness: 0.62f,
                billboardNormalBlend: 0.0f,
                backlitTranslucency: 0.0f,
                backlitColor: Color.black,
                backlitWrap: 0.25f,
                shadowOpacityScale: 1.0f,
                softParticles: false,
                softNear: 0.0f,
                softFar: 0.1f);

            Material matGpuCyan = CreateOrUpdateParticleUnlitMaterial(
                MaterialsRoot + "/Particle_05_GpuCyan.mat",
                particleUnlitShader,
                transparent: true,
                additive: true,
                baseMap: softGlowTex,
                baseColor: new Color(0.65f, 0.92f, 1.0f, 0.90f),
                emissionColor: new Color(0.24f, 1.55f, 2.80f, 1.0f),
                softParticles: false,
                softNear: 0.0f,
                softFar: 0.2f);

            Material matGpuGold = CreateOrUpdateParticleUnlitMaterial(
                MaterialsRoot + "/Particle_06_GpuGold.mat",
                particleUnlitShader,
                transparent: true,
                additive: true,
                baseMap: softGlowTex,
                baseColor: new Color(1.0f, 0.88f, 0.62f, 0.90f),
                emissionColor: new Color(2.35f, 1.22f, 0.24f, 1.0f),
                softParticles: false,
                softNear: 0.0f,
                softFar: 0.2f);

            // Row 2: Extended Unlit VFX Shader Showcase Materials (Stations 07-11)
            Material matVfxDissolve = CreateOrUpdateParticleVfxMaterial(
                MaterialsRoot + "/Particle_07_VfxDissolve.mat",
                particleUnlitShader,
                additive: false,
                mainMap: softSmokeTex,
                mainHdrColor: new Color(0.28f, 0.30f, 0.36f, 0.96f),
                mainScroll: new Vector2(0.0f, 0.0f),
                detailEnabled: false,
                detailMap: null,
                detailHdrColor: Color.white,
                detailBlendMode: 0,
                detailWeight: 0.0f,
                detailAlphaMode: 0,
                detailScroll: Vector2.zero,
                noiseEnabled: true,
                noiseMap: vfxNoiseTex,
                noiseHdrColor: Color.white,
                noiseUvDistort: 0.045f,
                noiseColorStrength: 0.0f,
                noiseScroll: new Vector2(0.05f, 0.22f),
                noiseAffectDetail: false,
                noiseAffectDissolve: true,
                dissolveEnabled: true,
                dissolveMap: vfxVoronoiTex,
                dissolveEdgeHdrColor: new Color(6.5f, 1.85f, 0.22f, 1.0f),
                dissolveProgress: 0.08f,
                dissolveEdgeWidth: 0.12f,
                dissolveSoftness: 0.035f,
                dissolveScroll: new Vector2(0.0f, 0.14f),
                dissolveUseCustomData: true,
                softParticles: true,
                softNear: 0.04f,
                softFar: 0.45f,
                softContrast: 1.1f);

            Material matVfxNoiseDistort = CreateOrUpdateParticleVfxMaterial(
                MaterialsRoot + "/Particle_08_VfxNoiseDistort.mat",
                particleUnlitShader,
                additive: true,
                mainMap: softSmokeTex,
                mainHdrColor: new Color(0.55f, 0.85f, 2.20f, 0.92f),
                mainScroll: new Vector2(0.0f, 0.0f),
                detailEnabled: true,
                detailMap: vfxVoronoiTex,
                detailHdrColor: new Color(0.85f, 2.10f, 3.60f, 0.85f),
                detailBlendMode: 1, // Add
                detailWeight: 0.72f,
                detailAlphaMode: 0, // Keep Main
                detailScroll: new Vector2(-0.18f, 0.48f),
                noiseEnabled: true,
                noiseMap: vfxNoiseTex,
                noiseHdrColor: new Color(3.60f, 0.55f, 2.95f, 1.0f),
                noiseUvDistort: 0.16f,
                noiseColorStrength: 1.05f,
                noiseScroll: new Vector2(0.14f, 0.52f),
                noiseAffectDetail: true,
                noiseAffectDissolve: false,
                dissolveEnabled: false,
                dissolveMap: null,
                dissolveEdgeHdrColor: Color.black,
                dissolveProgress: 0.0f,
                dissolveEdgeWidth: 0.0f,
                dissolveSoftness: 0.05f,
                dissolveScroll: Vector2.zero,
                dissolveUseCustomData: false,
                softParticles: true,
                softNear: 0.04f,
                softFar: 0.40f,
                softContrast: 1.0f);

            Material matVfxDetailHdr = CreateOrUpdateParticleVfxMaterial(
                MaterialsRoot + "/Particle_09_VfxDetailHdr.mat",
                particleUnlitShader,
                additive: true,
                mainMap: softGlowTex,
                mainHdrColor: new Color(0.22f, 1.30f, 2.85f, 0.94f),
                mainScroll: Vector2.zero,
                detailEnabled: true,
                detailMap: vfxDetailRingTex,
                detailHdrColor: new Color(4.60f, 2.15f, 0.35f, 1.0f),
                detailBlendMode: 1, // Add
                detailWeight: 1.0f,
                detailAlphaMode: 2, // Add alpha so crisp sigil ring shines clearly
                detailScroll: Vector2.zero,
                noiseEnabled: false,
                noiseMap: null,
                noiseHdrColor: Color.white,
                noiseUvDistort: 0.0f,
                noiseColorStrength: 0.0f,
                noiseScroll: Vector2.zero,
                noiseAffectDetail: false,
                noiseAffectDissolve: false,
                dissolveEnabled: false,
                dissolveMap: null,
                dissolveEdgeHdrColor: Color.black,
                dissolveProgress: 0.0f,
                dissolveEdgeWidth: 0.0f,
                dissolveSoftness: 0.05f,
                dissolveScroll: Vector2.zero,
                dissolveUseCustomData: false,
                softParticles: true,
                softNear: 0.05f,
                softFar: 0.35f,
                softContrast: 1.0f);

            Material matVfxSoftOff = CreateOrUpdateParticleVfxMaterial(
                MaterialsRoot + "/Particle_10_VfxSoftOff.mat",
                particleUnlitShader,
                additive: false,
                mainMap: softSmokeTex,
                mainHdrColor: new Color(0.42f, 1.25f, 2.35f, 0.88f),
                mainScroll: Vector2.zero,
                detailEnabled: false,
                detailMap: null,
                detailHdrColor: Color.white,
                detailBlendMode: 0,
                detailWeight: 0.0f,
                detailAlphaMode: 0,
                detailScroll: Vector2.zero,
                noiseEnabled: false,
                noiseMap: null,
                noiseHdrColor: Color.white,
                noiseUvDistort: 0.0f,
                noiseColorStrength: 0.0f,
                noiseScroll: Vector2.zero,
                noiseAffectDetail: false,
                noiseAffectDissolve: false,
                dissolveEnabled: false,
                dissolveMap: null,
                dissolveEdgeHdrColor: Color.black,
                dissolveProgress: 0.0f,
                dissolveEdgeWidth: 0.0f,
                dissolveSoftness: 0.05f,
                dissolveScroll: Vector2.zero,
                dissolveUseCustomData: false,
                softParticles: false,
                softNear: 0.0f,
                softFar: 0.70f,
                softContrast: 1.35f);

            Material matVfxSoftOn = CreateOrUpdateParticleVfxMaterial(
                MaterialsRoot + "/Particle_10_VfxSoftOn.mat",
                particleUnlitShader,
                additive: false,
                mainMap: softSmokeTex,
                mainHdrColor: new Color(0.42f, 1.25f, 2.35f, 0.88f),
                mainScroll: Vector2.zero,
                detailEnabled: false,
                detailMap: null,
                detailHdrColor: Color.white,
                detailBlendMode: 0,
                detailWeight: 0.0f,
                detailAlphaMode: 0,
                detailScroll: Vector2.zero,
                noiseEnabled: false,
                noiseMap: null,
                noiseHdrColor: Color.white,
                noiseUvDistort: 0.0f,
                noiseColorStrength: 0.0f,
                noiseScroll: Vector2.zero,
                noiseAffectDetail: false,
                noiseAffectDissolve: false,
                dissolveEnabled: false,
                dissolveMap: null,
                dissolveEdgeHdrColor: Color.black,
                dissolveProgress: 0.0f,
                dissolveEdgeWidth: 0.0f,
                dissolveSoftness: 0.05f,
                dissolveScroll: Vector2.zero,
                dissolveUseCustomData: false,
                softParticles: true,
                softNear: 0.0f,
                softFar: 0.70f,
                softContrast: 1.35f);

            Material matVfxCombo = CreateOrUpdateParticleVfxMaterial(
                MaterialsRoot + "/Particle_11_VfxCombo.mat",
                particleUnlitShader,
                additive: true,
                mainMap: softSmokeTex,
                mainHdrColor: new Color(0.18f, 1.95f, 1.35f, 0.92f),
                mainScroll: new Vector2(0.0f, 0.0f),
                detailEnabled: true,
                detailMap: vfxDetailRingTex,
                detailHdrColor: new Color(0.45f, 2.80f, 3.80f, 0.90f),
                detailBlendMode: 1, // Add
                detailWeight: 0.85f,
                detailAlphaMode: 0,
                detailScroll: Vector2.zero,
                noiseEnabled: true,
                noiseMap: vfxNoiseTex,
                noiseHdrColor: new Color(1.60f, 3.10f, 0.75f, 1.0f),
                noiseUvDistort: 0.09f,
                noiseColorStrength: 0.65f,
                noiseScroll: new Vector2(0.10f, 0.42f),
                noiseAffectDetail: true,
                noiseAffectDissolve: true,
                dissolveEnabled: true,
                dissolveMap: vfxVoronoiTex,
                dissolveEdgeHdrColor: new Color(4.50f, 4.20f, 0.55f, 1.0f),
                dissolveProgress: 0.05f,
                dissolveEdgeWidth: 0.11f,
                dissolveSoftness: 0.04f,
                dissolveScroll: new Vector2(0.0f, 0.18f),
                dissolveUseCustomData: true,
                softParticles: true,
                softNear: 0.04f,
                softFar: 0.45f,
                softContrast: 1.15f);

            Material matVfxComboTrail = CreateOrUpdateParticleVfxMaterial(
                MaterialsRoot + "/Particle_11_VfxComboTrail.mat",
                particleTrailShader,
                additive: true,
                mainMap: softGlowTex,
                mainHdrColor: new Color(0.25f, 2.30f, 1.55f, 0.95f),
                mainScroll: new Vector2(-0.65f, 0.0f),
                detailEnabled: true,
                detailMap: vfxVoronoiTex,
                detailHdrColor: new Color(1.80f, 3.60f, 0.65f, 0.90f),
                detailBlendMode: 1, // Add
                detailWeight: 0.75f,
                detailAlphaMode: 0,
                detailScroll: new Vector2(-1.10f, 0.15f),
                noiseEnabled: true,
                noiseMap: vfxNoiseTex,
                noiseHdrColor: new Color(0.95f, 2.80f, 2.40f, 1.0f),
                noiseUvDistort: 0.11f,
                noiseColorStrength: 0.55f,
                noiseScroll: new Vector2(-0.85f, 0.25f),
                noiseAffectDetail: true,
                noiseAffectDissolve: true,
                dissolveEnabled: true,
                dissolveMap: vfxNoiseTex,
                dissolveEdgeHdrColor: new Color(3.80f, 3.20f, 0.45f, 1.0f),
                dissolveProgress: 0.24f,
                dissolveEdgeWidth: 0.14f,
                dissolveSoftness: 0.08f,
                dissolveScroll: new Vector2(-0.75f, 0.0f),
                dissolveUseCustomData: false,
                softParticles: true,
                softNear: 0.02f,
                softFar: 0.35f,
                softContrast: 1.0f);

            Material matRampStone = CreateOrUpdateStudioLitMaterial(
                MaterialsRoot + "/ParticleStudio_SoftRamp.mat", standardShader,
                new Color(0.54f, 0.56f, 0.60f, 1.0f), metallic: 0.04f, smoothness: 0.24f);

            VolumeProfile volumeProfile = CreateOrUpdateStudioVolumeProfile();
            AssetDatabase.SaveAssets();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Reload all saved asset references after NewScene
            volumeProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            matFloor = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/ParticleStudio_Floor.mat");
            matWall = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/ParticleStudio_Wall.mat");
            matPlinth = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/ParticleStudio_Plinth.mat");
            matHeaderBar = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/ParticleStudio_HeaderBar.mat");
            matDeflector = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/ParticleStudio_Deflector.mat");
            matObstacle = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/ParticleStudio_Obstacle.mat");
            matRampStone = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/ParticleStudio_SoftRamp.mat");

            matLitSmoke = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_01_LitSmoke.mat");
            matHdrFire = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_02_HdrFire.mat");
            matFireEmbers = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_02_FireEmbers.mat");
            matTrailHead = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_03_TrailHead.mat");
            matTrailPerParticle = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_03_TrailCyan.mat");
            matTrailRibbon = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_03_TrailRibbon.mat");
            matOpaqueMeshLit = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_04_OpaqueMeshLit.mat");
            matGpuCyan = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_05_GpuCyan.mat");
            matGpuGold = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_06_GpuGold.mat");

            matVfxDissolve = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_07_VfxDissolve.mat");
            matVfxNoiseDistort = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_08_VfxNoiseDistort.mat");
            matVfxDetailHdr = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_09_VfxDetailHdr.mat");
            matVfxSoftOff = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_10_VfxSoftOff.mat");
            matVfxSoftOn = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_10_VfxSoftOn.mat");
            matVfxCombo = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_11_VfxCombo.mat");
            matVfxComboTrail = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/Particle_11_VfxComboTrail.mat");

            Material tmpMat = AssetDatabase.LoadAssetAtPath<Material>(TmpMaterialPath);
            Mesh cubeMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

            var studioRoot = new GameObject("ParticleLookDev_Studio");

            // 1. Studio Stage Enclosure (open-top, two-tier terrace so Row 1 & Row 2 are cleanly visible together)
            var room = new GameObject("StudioRoom");
            room.transform.SetParent(studioRoot.transform, false);
            CreateBox(room.transform, "Floor", new Vector3(0.0f, -0.05f, -0.60f), new Vector3(16.0f, 0.1f, 13.5f), matFloor);
            CreateBox(room.transform, "BackRowTerrace", new Vector3(0.0f, BackRowElevation * 0.5f, 1.85f), new Vector3(13.2f, BackRowElevation, 3.1f), matHeaderBar);
            CreateBox(room.transform, "BackWall", new Vector3(0.0f, 2.85f, 3.65f), new Vector3(16.0f, 5.8f, 0.12f), matWall, castShadows: false);
            CreateBox(room.transform, "LeftWall", new Vector3(-8.0f, 2.85f, -0.60f), new Vector3(0.12f, 5.8f, 13.5f), matWall, castShadows: false);
            CreateBox(room.transform, "RightWall", new Vector3(8.0f, 2.85f, -0.60f), new Vector3(0.12f, 5.8f, 13.5f), matWall, castShadows: false);

            // 2. Global Volume
            var volGo = new GameObject("Studio_GlobalVolume");
            volGo.transform.SetParent(studioRoot.transform, false);
            var volume = volGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 10.0f;
            volume.sharedProfile = volumeProfile;

            // 3. Studio Lighting
            var lightsRoot = new GameObject("StudioLights");
            lightsRoot.transform.SetParent(studioRoot.transform, false);

            CreateStudioLight(
                lightsRoot.transform,
                "KeyLight_Directional",
                LightType.Directional,
                new Vector3(3.2f, 5.4f, -4.2f),
                new Vector3(0.0f, 0.8f, 0.0f),
                new Color(1.0f, 0.96f, 0.90f),
                intensity: 3.2f,
                range: 35.0f,
                spotAngle: 60.0f,
                shadows: LightShadows.Soft);

            CreateStudioLight(
                lightsRoot.transform,
                "FillLight_CoolLeft",
                LightType.Point,
                new Vector3(-3.8f, 2.8f, -3.2f),
                Vector3.zero,
                new Color(0.80f, 0.90f, 1.0f),
                intensity: 14.0f,
                range: 16.0f,
                spotAngle: 60.0f,
                shadows: LightShadows.None);

            CreateStudioLight(
                lightsRoot.transform,
                "FillLight_CoolRight",
                LightType.Point,
                new Vector3(2.8f, 2.7f, -3.0f),
                Vector3.zero,
                new Color(0.84f, 0.92f, 1.0f),
                intensity: 12.0f,
                range: 16.0f,
                spotAngle: 60.0f,
                shadows: LightShadows.None);

            // 4. Build Row 1 (Stations 01-06: Core Pipeline Stages 0-3) & Row 2 (Stations 07-11: Unlit VFX Shader Gallery)
            var stationsRoot = new GameObject("ShowcaseStations");
            stationsRoot.transform.SetParent(studioRoot.transform, false);

            BuildStation01_LitSmoke(stationsRoot.transform, StationX[0], matPlinth, matLitSmoke);
            BuildStation02_HdrFireAndLights(stationsRoot.transform, StationX[1], matPlinth, matHdrFire, matFireEmbers);
            BuildStation03_TrailsAndRibbon(stationsRoot.transform, StationX[2], matPlinth, matTrailHead, matTrailPerParticle, matTrailRibbon);
            BuildStation04_DonutMeshLit(stationsRoot.transform, StationX[3], matPlinth, matOpaqueMeshLit, cubeMesh);
            BuildStation05_GpuComputePlanes(stationsRoot.transform, StationX[4], matPlinth, matDeflector, matGpuCyan);
            BuildStation06_GpuStretchSdf(stationsRoot.transform, StationX[5], matPlinth, matObstacle, matGpuGold);

            BuildStation07_VfxNoiseDissolve(stationsRoot.transform, VfxStationX[0], matPlinth, matVfxDissolve);
            BuildStation08_VfxNoiseDistort(stationsRoot.transform, VfxStationX[1], matPlinth, matVfxNoiseDistort);
            BuildStation09_VfxDetailHdrTint(stationsRoot.transform, VfxStationX[2], matPlinth, matVfxDetailHdr);
            BuildStation10_VfxSoftParticlesAB(stationsRoot.transform, VfxStationX[3], matPlinth, matRampStone, matVfxSoftOff, matVfxSoftOn, tmpMat);
            BuildStation11_VfxComboAndTrail(stationsRoot.transform, VfxStationX[4], matPlinth, matVfxCombo, matVfxComboTrail);

            // 5. Wall Title & Station Plaques
            var labelsRoot = new GameObject("StudioLabels");
            labelsRoot.transform.SetParent(studioRoot.transform, false);

            CreateBox(labelsRoot.transform, "TitleBackdropBar", new Vector3(0.0f, 4.10f, 3.56f), new Vector3(12.2f, 0.84f, 0.04f), matHeaderBar);
            CreateStudioLabel(
                labelsRoot.transform,
                "WallTitle",
                new Vector3(0.0f, 4.28f, 3.52f),
                "VIVIDRP PARTICLE SYSTEM & UNLIT VFX SHADER SHOWCASE",
                fontSize: 2.25f,
                width: 11.8f,
                tmpMat);
            CreateStudioLabel(
                labelsRoot.transform,
                "WallSubtitle",
                new Vector3(0.0f, 3.92f, 3.52f),
                "ROW 1 (01-06): LIT+VSM | HDR+LIGHTS | TRAILS | DONUT MESH | GPU 20K | GPU SDF\nROW 2 (07-11): NOISE DISSOLVE | NOISE DISTORT | DETAIL+HDR TINT | SOFT DEPTH A/B | VFX COMBO+TRAIL",
                fontSize: 0.98f,
                width: 11.8f,
                tmpMat);

            string[] stationTitles =
            {
                "01: LIT SMOKE\nBACKLIT + VSM",
                "02: HDR FIRE\nPARTICLE LIGHTS",
                "03: TRAILS\nPER-PARTICLE + RIBBON",
                "04: DONUT MESH\nOPAQUE LIT + MV",
                "05: GPU 20K\nPLANE DEFLECTOR",
                "06: GPU STRETCH\nSDF / DEPTH COLLISION",
            };

            for (int i = 0; i < StationX.Length; i++)
            {
                CreateStudioLabel(
                    labelsRoot.transform,
                    $"Label_0{i + 1}",
                    new Vector3(StationX[i], BackRowElevation + 0.30f, StationZ - 0.56f),
                    stationTitles[i],
                    fontSize: 0.95f,
                    width: 1.55f,
                    tmpMat);
            }

            string[] vfxStationTitles =
            {
                "07: NOISE DISSOLVE\nHDR EDGE + CUSTOMDATA1",
                "08: NOISE DISTORT\nUV WARP + COLOR PERTURB",
                "09: DETAIL + HDR TINT\nMULTI-LAYER SIGIL",
                "10: SOFT PARTICLES\nDEPTH FADE A/B",
                "11: VFX COMBO\nALL 5 + VFX TRAIL",
            };

            for (int i = 0; i < VfxStationX.Length; i++)
            {
                CreateStudioLabel(
                    labelsRoot.transform,
                    $"Label_{i + 7:00}",
                    new Vector3(VfxStationX[i], 0.30f, VfxStationZ - 0.56f),
                    vfxStationTitles[i],
                    fontSize: 0.92f,
                    width: 1.65f,
                    tmpMat);
            }

            // 6. Camera Rigs + Main Camera
            var rigsRoot = new GameObject("CameraRigs");
            rigsRoot.transform.SetParent(studioRoot.transform, false);

            Transform overviewRig = CreateCameraRig(
                rigsRoot.transform,
                "Rig_Overview",
                new Vector3(0.0f, 3.15f, -10.10f),
                new Vector3(0.0f, 1.55f, -0.15f));
            CreateCameraRig(
                rigsRoot.transform,
                "Rig_VfxRow_Overview",
                new Vector3(0.0f, 1.95f, -8.35f),
                new Vector3(0.0f, 1.15f, VfxStationZ));
            CreateCameraRig(
                rigsRoot.transform,
                "Rig_01_LitSmoke",
                new Vector3(StationX[0] + 0.35f, BackRowElevation + 1.45f, StationZ - 2.60f),
                new Vector3(StationX[0], BackRowElevation + 1.35f, StationZ));
            CreateCameraRig(
                rigsRoot.transform,
                "Rig_02_HdrFire",
                new Vector3(StationX[1], BackRowElevation + 1.35f, StationZ - 2.50f),
                new Vector3(StationX[1], BackRowElevation + 1.25f, StationZ));
            CreateCameraRig(
                rigsRoot.transform,
                "Rig_03_Trails",
                new Vector3(StationX[2], BackRowElevation + 1.55f, StationZ - 2.70f),
                new Vector3(StationX[2], BackRowElevation + 1.35f, StationZ));
            CreateCameraRig(
                rigsRoot.transform,
                "Rig_04_DonutMesh",
                new Vector3(StationX[3] - 0.30f, BackRowElevation + 1.45f, StationZ - 2.45f),
                new Vector3(StationX[3], BackRowElevation + 1.35f, StationZ));
            CreateCameraRig(
                rigsRoot.transform,
                "Rig_05_Gpu20K",
                new Vector3(StationX[4] - 0.45f, BackRowElevation + 1.55f, StationZ - 2.85f),
                new Vector3(StationX[4], BackRowElevation + 1.30f, StationZ));
            CreateCameraRig(
                rigsRoot.transform,
                "Rig_06_GpuSdf",
                new Vector3(StationX[5] - 0.35f, BackRowElevation + 1.45f, StationZ - 2.75f),
                new Vector3(StationX[5], BackRowElevation + 1.25f, StationZ));

            CreateCameraRig(
                rigsRoot.transform,
                "Rig_07_VfxDissolve",
                new Vector3(VfxStationX[0] + 0.25f, 1.35f, VfxStationZ - 2.35f),
                new Vector3(VfxStationX[0], 1.25f, VfxStationZ));
            CreateCameraRig(
                rigsRoot.transform,
                "Rig_08_VfxNoiseDistort",
                new Vector3(VfxStationX[1], 1.35f, VfxStationZ - 2.30f),
                new Vector3(VfxStationX[1], 1.25f, VfxStationZ));
            CreateCameraRig(
                rigsRoot.transform,
                "Rig_09_VfxDetailHdr",
                new Vector3(VfxStationX[2], 1.35f, VfxStationZ - 2.25f),
                new Vector3(VfxStationX[2], 1.28f, VfxStationZ));
            CreateCameraRig(
                rigsRoot.transform,
                "Rig_10_VfxSoftParticlesAB",
                new Vector3(VfxStationX[3], 1.48f, VfxStationZ - 2.20f),
                new Vector3(VfxStationX[3], 1.02f, VfxStationZ));
            CreateCameraRig(
                rigsRoot.transform,
                "Rig_11_VfxComboTrail",
                new Vector3(VfxStationX[4] - 0.25f, 1.42f, VfxStationZ - 2.45f),
                new Vector3(VfxStationX[4], 1.28f, VfxStationZ));

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(studioRoot.transform, false);
            camGo.transform.SetPositionAndRotation(overviewRig.position, overviewRig.rotation);
            var camera = camGo.AddComponent<Camera>();
            camera.fieldOfView = 39.0f;
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = 80.0f;
            camera.allowHDR = true;
            camera.allowMSAA = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.02f, 0.025f, 0.035f, 1.0f);
            camGo.AddComponent<VividAdditionalCameraData>();

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();
            Debug.Log("[ParticleLookDev] Successfully built and saved " + ScenePath);
        }

        private static GameObject CreateStationRoot(
            Transform parent,
            string name,
            float x,
            Material matPlinth,
            float z = StationZ,
            float yOffset = BackRowElevation,
            float plinthWidth = 1.10f)
        {
            var station = new GameObject(name);
            station.transform.SetParent(parent, false);
            station.transform.localPosition = new Vector3(x, yOffset, z);

            CreateBox(
                station.transform,
                "Plinth",
                new Vector3(0.0f, PlinthHeight * 0.5f, 0.0f),
                new Vector3(plinthWidth, PlinthHeight, 1.10f),
                matPlinth);

            return station;
        }

        private static void BuildStation01_LitSmoke(Transform parent, float x, Material matPlinth, Material matLitSmoke)
        {
            GameObject station = CreateStationRoot(parent, "Station01_LitSmoke_VSM", x, matPlinth);

            // Warm backlight placed behind the smoke plume to showcase _BacklitTranslucency
            CreateStudioLight(
                station.transform,
                "SmokeBacklight",
                LightType.Point,
                new Vector3(0.0f, PlinthHeight + 0.95f, 0.62f),
                Vector3.zero,
                new Color(1.0f, 0.76f, 0.42f),
                intensity: 18.0f,
                range: 2.6f,
                spotAngle: 60.0f,
                shadows: LightShadows.None);

            var psGo = new GameObject("PS_LitSmoke");
            psGo.transform.SetParent(station.transform, false);
            psGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.06f, 0.0f);
            psGo.transform.localRotation = Quaternion.Euler(-90.0f, 0.0f, 0.0f); // Cone emits along +Z -> +Y

            var ps = psGo.AddComponent<VividParticleSystem>();
            ps.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            ps.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            ps.main.duration = 5.0f;
            ps.main.loop = true;
            ps.main.playOnAwake = true;
            ps.main.startLifetime = 2.6f;
            ps.main.startSpeed = 0.62f;
            ps.main.startSize = 0.48f;
            ps.main.startColor = new Color(0.88f, 0.90f, 0.94f, 0.85f);
            ps.main.maxParticles = 256;

            ps.emission.enabled = true;
            ps.emission.rateOverTime = 26.0f;

            ps.shape.enabled = true;
            ps.shape.shapeType = VividParticleShapeType.Cone;
            ps.shape.radius = 0.14f;
            ps.shape.angle = 16.0f;

            ps.forceOverLifetime.enabled = true;
            ps.forceOverLifetime.space = VividParticleForceSpace.World;
            ps.forceOverLifetime.force = new Vector3(0.04f, 0.18f, 0.0f);

            ps.sizeOverLifetime.enabled = true;
            ps.sizeOverLifetime.size = new AnimationCurve(
                new Keyframe(0.0f, 0.45f),
                new Keyframe(0.35f, 1.05f),
                new Keyframe(1.0f, 1.65f));

            ps.colorOverLifetime.enabled = true;
            ps.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(new Color(0.95f, 0.92f, 0.88f), 0.0f),
                    new GradientColorKey(new Color(0.78f, 0.82f, 0.88f), 0.55f),
                    new GradientColorKey(new Color(0.55f, 0.60f, 0.68f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(0.0f, 0.0f),
                    new GradientAlphaKey(0.85f, 0.18f),
                    new GradientAlphaKey(0.60f, 0.68f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            ps.rotationOverLifetime.enabled = true;
            ps.rotationOverLifetime.angularVelocity = AnimationCurve.Constant(0.0f, 1.0f, 28.0f);

            ps.noise.enabled = true;
            ps.noise.strength = AnimationCurve.Constant(0.0f, 1.0f, 0.28f);
            ps.noise.frequency = 0.85f;
            ps.noise.scrollSpeed = AnimationCurve.Constant(0.0f, 1.0f, 0.45f);

            ps.rendererModule.enabled = true;
            ps.rendererModule.renderMode = VividParticleRenderMode.Billboard;
            ps.rendererModule.material = matLitSmoke;
            ps.rendererModule.colorDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.sizeDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.rotationDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.velocityDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.shadowCastingMode = ShadowCastingMode.On;
            ps.rendererModule.receiveShadows = true;
            ps.rendererModule.sortMode = VividParticleSortMode.OldestInFront;
            ps.rendererModule.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
        }

        private static void BuildStation02_HdrFireAndLights(
            Transform parent,
            float x,
            Material matPlinth,
            Material matHdrFire,
            Material matFireEmbers)
        {
            GameObject station = CreateStationRoot(parent, "Station02_HdrFire_Lights", x, matPlinth);

            // Inactive template GameObject with enabled Light component so VividParticleLightsModule.isActive is true
            // without illuminating the scene statically from the template object itself.
            var lightTemplateGo = new GameObject("ParticleLightTemplate");
            lightTemplateGo.transform.SetParent(station.transform, false);
            lightTemplateGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.35f, 0.0f);
            var templateLight = lightTemplateGo.AddComponent<Light>();
            templateLight.type = LightType.Point;
            templateLight.color = new Color(1.0f, 0.56f, 0.16f);
            templateLight.intensity = 10.0f;
            templateLight.range = 3.2f;
            templateLight.shadows = LightShadows.None;
            templateLight.enabled = true;
            lightTemplateGo.AddComponent<VividAdditionalLightData>();
            lightTemplateGo.SetActive(false);

            // Primary HDR fire column
            var fireGo = new GameObject("PS_HdrFire");
            fireGo.transform.SetParent(station.transform, false);
            fireGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.08f, 0.0f);
            fireGo.transform.localRotation = Quaternion.Euler(-90.0f, 0.0f, 0.0f); // Circle lies flat on XZ

            var fire = fireGo.AddComponent<VividParticleSystem>();
            fire.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            fire.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            fire.main.duration = 4.0f;
            fire.main.loop = true;
            fire.main.playOnAwake = true;
            fire.main.startLifetime = 1.15f;
            fire.main.startSpeed = 0.20f;
            fire.main.startSize = 0.42f;
            fire.main.startColor = Color.white;
            fire.main.maxParticles = 256;

            fire.emission.enabled = true;
            fire.emission.rateOverTime = 44.0f;

            fire.shape.enabled = true;
            fire.shape.shapeType = VividParticleShapeType.Circle;
            fire.shape.radius = 0.22f;
            fire.shape.radiusThickness = 0.85f;

            fire.forceOverLifetime.enabled = true;
            fire.forceOverLifetime.space = VividParticleForceSpace.World;
            fire.forceOverLifetime.force = new Vector3(0.0f, 2.65f, 0.0f);

            fire.sizeOverLifetime.enabled = true;
            fire.sizeOverLifetime.size = new AnimationCurve(
                new Keyframe(0.0f, 0.55f),
                new Keyframe(0.28f, 1.15f),
                new Keyframe(1.0f, 0.12f));

            fire.colorOverLifetime.enabled = true;
            fire.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(new Color(1.0f, 0.96f, 0.72f), 0.0f),
                    new GradientColorKey(new Color(1.0f, 0.48f, 0.08f), 0.35f),
                    new GradientColorKey(new Color(0.85f, 0.14f, 0.03f), 0.75f),
                    new GradientColorKey(new Color(0.25f, 0.04f, 0.01f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(0.0f, 0.0f),
                    new GradientAlphaKey(0.95f, 0.14f),
                    new GradientAlphaKey(0.75f, 0.60f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            fire.noise.enabled = true;
            fire.noise.strength = AnimationCurve.Constant(0.0f, 1.0f, 0.65f);
            fire.noise.frequency = 2.0f;
            fire.noise.scrollSpeed = AnimationCurve.Constant(0.0f, 1.0f, 1.5f);

            fire.lights.enabled = true;
            fire.lights.light = templateLight;
            fire.lights.ratio = 0.25f;
            fire.lights.useParticleColor = true;
            fire.lights.alphaAffectsIntensity = true;
            fire.lights.sizeAffectsRange = true;
            fire.lights.intensityMultiplier = 1.4f;
            fire.lights.rangeMultiplier = 1.0f;
            fire.lights.maxLights = 4;

            fire.rendererModule.enabled = true;
            fire.rendererModule.renderMode = VividParticleRenderMode.Billboard;
            fire.rendererModule.material = matHdrFire;
            fire.rendererModule.colorDataMode = VividParticleGpuDataMode.PerParticle;
            fire.rendererModule.sizeDataMode = VividParticleGpuDataMode.PerParticle;
            fire.rendererModule.shadowCastingMode = ShadowCastingMode.Off;

            // Rising bright sparks/embers
            var embersGo = new GameObject("PS_FireEmbers");
            embersGo.transform.SetParent(station.transform, false);
            embersGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.15f, 0.0f);
            embersGo.transform.localRotation = Quaternion.Euler(-90.0f, 0.0f, 0.0f);

            var embers = embersGo.AddComponent<VividParticleSystem>();
            embers.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            embers.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            embers.main.duration = 4.0f;
            embers.main.loop = true;
            embers.main.playOnAwake = true;
            embers.main.startLifetime = 1.8f;
            embers.main.startSpeed = 1.25f;
            embers.main.startSize = 0.055f;
            embers.main.maxParticles = 128;

            embers.emission.enabled = true;
            embers.emission.rateOverTime = 24.0f;

            embers.shape.enabled = true;
            embers.shape.shapeType = VividParticleShapeType.Cone;
            embers.shape.radius = 0.18f;
            embers.shape.angle = 24.0f;

            embers.noise.enabled = true;
            embers.noise.strength = AnimationCurve.Constant(0.0f, 1.0f, 0.85f);
            embers.noise.frequency = 1.8f;
            embers.noise.scrollSpeed = AnimationCurve.Constant(0.0f, 1.0f, 1.2f);

            embers.colorOverLifetime.enabled = true;
            embers.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(new Color(1.0f, 0.90f, 0.50f), 0.0f),
                    new GradientColorKey(new Color(1.0f, 0.35f, 0.08f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(1.0f, 0.0f),
                    new GradientAlphaKey(0.85f, 0.65f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            embers.rendererModule.enabled = true;
            embers.rendererModule.renderMode = VividParticleRenderMode.Billboard;
            embers.rendererModule.material = matFireEmbers;
            embers.rendererModule.colorDataMode = VividParticleGpuDataMode.PerParticle;
            embers.rendererModule.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void BuildStation03_TrailsAndRibbon(
            Transform parent,
            float x,
            Material matPlinth,
            Material matTrailHead,
            Material matTrailPerParticle,
            Material matTrailRibbon)
        {
            GameObject station = CreateStationRoot(parent, "Station03_Trails_Ribbon", x, matPlinth);

            // 3A: Hemisphere fountain with PerParticle glowing trails
            var fountainGo = new GameObject("PS_PerParticleTrails");
            fountainGo.transform.SetParent(station.transform, false);
            fountainGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.10f, 0.0f);
            fountainGo.transform.localRotation = Quaternion.Euler(-90.0f, 0.0f, 0.0f); // Hemisphere +Z -> +Y

            var fountain = fountainGo.AddComponent<VividParticleSystem>();
            fountain.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            fountain.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            fountain.main.duration = 4.0f;
            fountain.main.loop = true;
            fountain.main.playOnAwake = true;
            fountain.main.startLifetime = 1.35f;
            fountain.main.startSpeed = 2.05f;
            fountain.main.startSize = 0.085f;
            fountain.main.gravityModifier = 0.36f;
            fountain.main.maxParticles = 128;

            fountain.emission.enabled = true;
            fountain.emission.rateOverTime = 16.0f;

            fountain.shape.enabled = true;
            fountain.shape.shapeType = VividParticleShapeType.Hemisphere;
            fountain.shape.radius = 0.12f;
            fountain.shape.radiusThickness = 0.4f;

            fountain.colorOverLifetime.enabled = true;
            fountain.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(new Color(0.55f, 0.98f, 1.0f), 0.0f),
                    new GradientColorKey(new Color(0.20f, 0.62f, 1.0f), 0.65f),
                    new GradientColorKey(new Color(0.32f, 0.22f, 0.95f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(1.0f, 0.0f),
                    new GradientAlphaKey(0.90f, 0.70f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            fountain.trails.enabled = true;
            fountain.trails.mode = VividParticleTrailMode.PerParticle;
            fountain.trails.ratio = 1.0f;
            fountain.trails.lifetimeMultiplier = 0.42f;
            fountain.trails.minimumVertexDistance = 0.035f;
            fountain.trails.worldSpace = true;
            fountain.trails.dieWithParticles = false;
            fountain.trails.inheritParticleColor = true;
            fountain.trails.sizeAffectsWidth = false;
            fountain.trails.widthMultiplier = 0.055f;
            fountain.trails.widthOverTrail = new AnimationCurve(
                new Keyframe(0.0f, 1.0f),
                new Keyframe(1.0f, 0.0f));
            fountain.trails.colorOverTrail = CreateGradient(
                new[]
                {
                    new GradientColorKey(Color.white, 0.0f),
                    new GradientColorKey(new Color(0.25f, 0.65f, 1.0f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(1.0f, 0.0f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            fountain.rendererModule.enabled = true;
            fountain.rendererModule.renderMode = VividParticleRenderMode.Billboard;
            fountain.rendererModule.material = matTrailHead;
            fountain.rendererModule.trailMaterial = matTrailPerParticle;
            fountain.rendererModule.colorDataMode = VividParticleGpuDataMode.PerParticle;
            fountain.rendererModule.shadowCastingMode = ShadowCastingMode.Off;

            // 3B: Smooth rising silk Ribbon trail above the fountain
            var ribbonGo = new GameObject("PS_RibbonTrail");
            ribbonGo.transform.SetParent(station.transform, false);
            ribbonGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.55f, 0.0f);
            ribbonGo.transform.localRotation = Quaternion.Euler(-90.0f, 0.0f, 0.0f);

            var ribbon = ribbonGo.AddComponent<VividParticleSystem>();
            ribbon.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            ribbon.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            ribbon.main.duration = 4.0f;
            ribbon.main.loop = true;
            ribbon.main.playOnAwake = true;
            ribbon.main.startLifetime = 1.55f;
            ribbon.main.startSpeed = 0.05f;
            ribbon.main.startSize = 0.06f;
            ribbon.main.maxParticles = 64;

            ribbon.emission.enabled = true;
            ribbon.emission.rateOverTime = 18.0f;

            ribbon.shape.enabled = true;
            ribbon.shape.shapeType = VividParticleShapeType.Point;

            ribbon.velocityOverLifetime.enabled = true;
            ribbon.velocityOverLifetime.space = VividParticleForceSpace.World;
            ribbon.velocityOverLifetime.x = new AnimationCurve(
                new Keyframe(0.0f, 0.55f),
                new Keyframe(0.33f, -0.55f),
                new Keyframe(0.66f, 0.55f),
                new Keyframe(1.0f, -0.45f));
            ribbon.velocityOverLifetime.y = AnimationCurve.Constant(0.0f, 1.0f, 0.85f);
            ribbon.velocityOverLifetime.z = new AnimationCurve(
                new Keyframe(0.0f, 0.0f),
                new Keyframe(0.25f, 0.45f),
                new Keyframe(0.75f, -0.45f),
                new Keyframe(1.0f, 0.0f));

            ribbon.noise.enabled = true;
            ribbon.noise.strength = AnimationCurve.Constant(0.0f, 1.0f, 0.16f);
            ribbon.noise.frequency = 1.1f;
            ribbon.noise.scrollSpeed = AnimationCurve.Constant(0.0f, 1.0f, 0.65f);

            ribbon.colorOverLifetime.enabled = true;
            ribbon.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(new Color(1.0f, 0.72f, 0.92f), 0.0f),
                    new GradientColorKey(new Color(1.0f, 0.35f, 0.72f), 0.5f),
                    new GradientColorKey(new Color(1.0f, 0.78f, 0.28f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(0.0f, 0.0f),
                    new GradientAlphaKey(0.95f, 0.18f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            ribbon.trails.enabled = true;
            ribbon.trails.mode = VividParticleTrailMode.Ribbon;
            ribbon.trails.ribbonCount = 1;
            ribbon.trails.worldSpace = true;
            ribbon.trails.inheritParticleColor = true;
            ribbon.trails.sizeAffectsWidth = false;
            ribbon.trails.widthMultiplier = 0.055f;
            ribbon.trails.widthOverTrail = new AnimationCurve(
                new Keyframe(0.0f, 0.2f),
                new Keyframe(0.5f, 1.0f),
                new Keyframe(1.0f, 0.2f));

            ribbon.rendererModule.enabled = true;
            ribbon.rendererModule.renderMode = VividParticleRenderMode.None;
            ribbon.rendererModule.trailMaterial = matTrailRibbon;
            ribbon.rendererModule.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void BuildStation04_DonutMeshLit(
            Transform parent,
            float x,
            Material matPlinth,
            Material matOpaqueMeshLit,
            Mesh cubeMesh)
        {
            GameObject station = CreateStationRoot(parent, "Station04_DonutMesh_MotionVectors", x, matPlinth);

            var psGo = new GameObject("PS_DonutMeshLit");
            psGo.transform.SetParent(station.transform, false);
            psGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.88f, 0.0f);
            psGo.transform.localRotation = Quaternion.Euler(22.0f, -18.0f, 0.0f);

            var ps = psGo.AddComponent<VividParticleSystem>();
            ps.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            ps.main.simulationSpace = VividParticleSystemSimulationSpace.Local;
            ps.main.duration = 5.0f;
            ps.main.loop = true;
            ps.main.playOnAwake = true;
            ps.main.startLifetime = 2.4f;
            ps.main.startSpeed = 0.14f;
            ps.main.startSize = 0.11f;
            ps.main.maxParticles = 256;

            ps.emission.enabled = true;
            ps.emission.rateOverTime = 46.0f;

            ps.shape.enabled = true;
            ps.shape.shapeType = VividParticleShapeType.Donut;
            ps.shape.radius = 0.42f;
            ps.shape.donutRadius = 0.11f;
            ps.shape.arc = 360.0f;

            ps.sizeOverLifetime.enabled = true;
            ps.sizeOverLifetime.size = new AnimationCurve(
                new Keyframe(0.0f, 0.0f),
                new Keyframe(0.18f, 1.05f),
                new Keyframe(0.80f, 0.95f),
                new Keyframe(1.0f, 0.0f));

            ps.colorOverLifetime.enabled = true;
            ps.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(new Color(0.24f, 0.88f, 0.82f), 0.0f),
                    new GradientColorKey(new Color(0.32f, 0.56f, 0.96f), 0.50f),
                    new GradientColorKey(new Color(0.96f, 0.72f, 0.28f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(1.0f, 0.0f),
                    new GradientAlphaKey(1.0f, 1.0f),
                });

            ps.rotationOverLifetime.enabled = true;
            ps.rotationOverLifetime.angularVelocity = AnimationCurve.Constant(0.0f, 1.0f, 135.0f);

            ps.noise.enabled = true;
            ps.noise.strength = AnimationCurve.Constant(0.0f, 1.0f, 0.14f);
            ps.noise.frequency = 1.4f;
            ps.noise.scrollSpeed = AnimationCurve.Constant(0.0f, 1.0f, 0.6f);

            ps.rendererModule.enabled = true;
            ps.rendererModule.renderMode = VividParticleRenderMode.Mesh;
            ps.rendererModule.mesh = cubeMesh;
            ps.rendererModule.material = matOpaqueMeshLit;
            ps.rendererModule.colorDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.sizeDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.rotationDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.velocityDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.shadowCastingMode = ShadowCastingMode.On;
            ps.rendererModule.receiveShadows = true;
            ps.rendererModule.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
        }

        private static void BuildStation05_GpuComputePlanes(
            Transform parent,
            float x,
            Material matPlinth,
            Material matDeflector,
            Material matGpuCyan)
        {
            GameObject station = CreateStationRoot(parent, "Station05_GpuCompute_20K_Planes", x, matPlinth);

            // Visible angled deflector board + collision plane transform (+Y normal points up-left toward spray)
            var deflectorHolder = new GameObject("DeflectorPlate");
            deflectorHolder.transform.SetParent(station.transform, false);
            deflectorHolder.transform.localPosition = new Vector3(0.22f, PlinthHeight + 0.68f, 0.0f);
            deflectorHolder.transform.localRotation = Quaternion.Euler(0.0f, 0.0f, 16.0f);
            CreateBox(deflectorHolder.transform, "DeflectorVisual", new Vector3(0.0f, -0.025f, 0.0f), new Vector3(0.62f, 0.05f, 0.56f), matDeflector);

            // Second plane aligned with the plinth top surface so bounced particles skip across the plinth
            var plinthTopPlane = new GameObject("PlinthTopCollisionPlane");
            plinthTopPlane.transform.SetParent(station.transform, false);
            plinthTopPlane.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.02f, 0.0f);

            var psGo = new GameObject("PS_GpuCompute20K");
            psGo.transform.SetParent(station.transform, false);
            psGo.transform.localPosition = new Vector3(-0.18f, PlinthHeight + 1.62f, 0.0f);
            psGo.transform.localRotation = Quaternion.Euler(64.0f, 90.0f, 0.0f); // Aim steeply onto deflector so bounce lands cleanly on Station 05's plinth

            var ps = psGo.AddComponent<VividParticleSystem>();
            ps.main.simulationBackend = VividParticleSimulationBackend.GpuCompute;
            ps.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            ps.main.duration = 5.0f;
            ps.main.loop = true;
            ps.main.playOnAwake = true;
            ps.main.startLifetime = 1.85f;
            ps.main.startSpeed = 1.65f;
            ps.main.startSize = 0.036f;
            ps.main.gravityModifier = 0.52f;
            ps.main.maxParticles = 20000;

            ps.emission.enabled = true;
            ps.emission.rateOverTime = 3600.0f;

            ps.shape.enabled = true;
            ps.shape.shapeType = VividParticleShapeType.Cone;
            ps.shape.radius = 0.06f;
            ps.shape.angle = 14.0f;

            ps.sizeOverLifetime.enabled = true;
            ps.sizeOverLifetime.size = new AnimationCurve(
                new Keyframe(0.0f, 0.85f),
                new Keyframe(0.55f, 1.0f),
                new Keyframe(1.0f, 0.15f));

            ps.colorOverLifetime.enabled = true;
            ps.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(new Color(0.75f, 0.98f, 1.0f), 0.0f),
                    new GradientColorKey(new Color(0.16f, 0.72f, 1.0f), 0.45f),
                    new GradientColorKey(new Color(0.28f, 0.24f, 0.98f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(0.95f, 0.0f),
                    new GradientAlphaKey(0.80f, 0.65f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            ps.noise.enabled = true;
            ps.noise.strength = AnimationCurve.Constant(0.0f, 1.0f, 0.30f);
            ps.noise.frequency = 1.6f;
            ps.noise.scrollSpeed = AnimationCurve.Constant(0.0f, 1.0f, 0.9f);

            ps.collision.enabled = true;
            ps.collision.type = VividParticleCollisionType.Planes;
            ps.collision.bounce = 0.65f;
            ps.collision.dampen = 0.14f;
            ps.collision.lifetimeLoss = 0.06f;
            ps.collision.radiusScale = 0.5f;
            ps.collision.AddPlane(deflectorHolder.transform);
            ps.collision.AddPlane(plinthTopPlane.transform);

            ps.rendererModule.enabled = true;
            ps.rendererModule.renderMode = VividParticleRenderMode.Billboard;
            ps.rendererModule.material = matGpuCyan;
            ps.rendererModule.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void BuildStation06_GpuStretchSdf(
            Transform parent,
            float x,
            Material matPlinth,
            Material matObstacle,
            Material matGpuGold)
        {
            GameObject station = CreateStationRoot(parent, "Station06_GpuStretch_SdfDepth", x, matPlinth);

            // Sculpted sphere obstacle on plinth for GlobalSdf / ScreenSpaceDepth collision
            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphere.name = "ObstacleSphere";
            sphere.transform.SetParent(station.transform, false);
            sphere.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.34f, 0.0f);
            sphere.transform.localScale = Vector3.one * 0.52f;
            sphere.GetComponent<Renderer>().sharedMaterial = matObstacle;
            Object.DestroyImmediate(sphere.GetComponent<Collider>());

            // Edge curtain raining stretched golden sparks down onto the sphere
            var psGo = new GameObject("PS_GpuStretchSdf");
            psGo.transform.SetParent(station.transform, false);
            psGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 1.62f, 0.0f);
            psGo.transform.localRotation = Quaternion.Euler(180.0f, 0.0f, 0.0f); // Edge +Y -> -Y downward

            var ps = psGo.AddComponent<VividParticleSystem>();
            ps.main.simulationBackend = VividParticleSimulationBackend.GpuCompute;
            ps.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            ps.main.duration = 5.0f;
            ps.main.loop = true;
            ps.main.playOnAwake = true;
            ps.main.startLifetime = 1.65f;
            ps.main.startSpeed = 0.55f;
            ps.main.startSize = 0.024f;
            ps.main.gravityModifier = 0.45f;
            ps.main.maxParticles = 12000;

            ps.emission.enabled = true;
            ps.emission.rateOverTime = 1100.0f;

            ps.shape.enabled = true;
            ps.shape.shapeType = VividParticleShapeType.Edge;
            ps.shape.radius = 0.36f;

            ps.colorOverLifetime.enabled = true;
            ps.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(new Color(1.0f, 0.96f, 0.78f), 0.0f),
                    new GradientColorKey(new Color(1.0f, 0.68f, 0.16f), 0.50f),
                    new GradientColorKey(new Color(0.92f, 0.28f, 0.06f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(0.95f, 0.0f),
                    new GradientAlphaKey(0.85f, 0.65f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            ps.noise.enabled = true;
            ps.noise.strength = AnimationCurve.Constant(0.0f, 1.0f, 0.22f);
            ps.noise.frequency = 1.8f;
            ps.noise.scrollSpeed = AnimationCurve.Constant(0.0f, 1.0f, 1.0f);

            ps.collision.enabled = true;
            ps.collision.type = VividParticleCollisionType.GlobalSdf;
            ps.collision.bounce = 0.62f;
            ps.collision.dampen = 0.20f;
            ps.collision.lifetimeLoss = 0.08f;
            ps.collision.radiusScale = 0.8f;
            ps.collision.depthCollisionThickness = 0.45f;

            ps.rendererModule.enabled = true;
            ps.rendererModule.renderMode = VividParticleRenderMode.Stretch;
            ps.rendererModule.stretchLengthScale = 1.45f;
            ps.rendererModule.stretchSpeedScale = 0.16f;
            ps.rendererModule.material = matGpuGold;
            ps.rendererModule.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void BuildStation07_VfxNoiseDissolve(
            Transform parent,
            float x,
            Material matPlinth,
            Material matVfxDissolve)
        {
            GameObject station = CreateStationRoot(
                parent,
                "Station07_Vfx_NoiseDissolve",
                x,
                matPlinth,
                z: VfxStationZ,
                yOffset: 0.0f);

            // Rising billowing volcanic ash/flame plumes driven by CustomData1.x dissolve over lifetime
            var psGo = new GameObject("PS_VfxNoiseDissolve");
            psGo.transform.SetParent(station.transform, false);
            psGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.10f, 0.0f);
            psGo.transform.localRotation = Quaternion.Euler(-90.0f, 0.0f, 0.0f);

            var ps = psGo.AddComponent<VividParticleSystem>();
            ps.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            ps.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            ps.main.duration = 4.0f;
            ps.main.loop = true;
            ps.main.playOnAwake = true;
            ps.main.startLifetime = 2.15f;
            ps.main.startSpeed = 0.58f;
            ps.main.startSize = 0.56f;
            ps.main.startColor = Color.white;
            ps.main.maxParticles = 128;

            ps.emission.enabled = true;
            ps.emission.rateOverTime = 14.0f;

            ps.shape.enabled = true;
            ps.shape.shapeType = VividParticleShapeType.Cone;
            ps.shape.radius = 0.14f;
            ps.shape.angle = 12.0f;

            ps.sizeOverLifetime.enabled = true;
            ps.sizeOverLifetime.size = new AnimationCurve(
                new Keyframe(0.0f, 0.55f),
                new Keyframe(0.30f, 1.05f),
                new Keyframe(1.0f, 1.45f));

            ps.rotationOverLifetime.enabled = true;
            ps.rotationOverLifetime.angularVelocity = AnimationCurve.Constant(0.0f, 1.0f, 36.0f);

            ps.colorOverLifetime.enabled = true;
            ps.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(new Color(1.0f, 0.96f, 0.92f), 0.0f),
                    new GradientColorKey(new Color(0.88f, 0.85f, 0.82f), 0.65f),
                    new GradientColorKey(new Color(0.75f, 0.72f, 0.70f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(0.0f, 0.0f),
                    new GradientAlphaKey(1.0f, 0.12f),
                    new GradientAlphaKey(1.0f, 0.88f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            // Drive shader dissolve progress per-particle via CustomData1.x (0 -> 0.92 across lifetime)
            ps.customData.SetMode(VividParticleCustomDataStream.Custom1, VividParticleCustomDataMode.Vector);
            ps.customData.SetVectorComponentCount(VividParticleCustomDataStream.Custom1, 1);
            ps.customData.SetVector(
                VividParticleCustomDataStream.Custom1,
                0,
                new AnimationCurve(
                    new Keyframe(0.0f, 0.0f),
                    new Keyframe(0.22f, 0.12f),
                    new Keyframe(0.68f, 0.56f),
                    new Keyframe(1.0f, 0.94f)));

            ps.rendererModule.enabled = true;
            ps.rendererModule.renderMode = VividParticleRenderMode.Billboard;
            ps.rendererModule.material = matVfxDissolve;
            ps.rendererModule.colorDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.sizeDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.rotationDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.customData1Enabled = true;
            ps.rendererModule.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void BuildStation08_VfxNoiseDistort(
            Transform parent,
            float x,
            Material matPlinth,
            Material matVfxNoiseDistort)
        {
            GameObject station = CreateStationRoot(
                parent,
                "Station08_Vfx_NoiseDistort",
                x,
                matPlinth,
                z: VfxStationZ,
                yOffset: 0.0f);

            // Swirling arcane plasma column showcasing scrolling UV distortion + HDR noise color perturbation
            var psGo = new GameObject("PS_VfxNoiseDistort");
            psGo.transform.SetParent(station.transform, false);
            psGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.12f, 0.0f);
            psGo.transform.localRotation = Quaternion.Euler(-90.0f, 0.0f, 0.0f);

            var ps = psGo.AddComponent<VividParticleSystem>();
            ps.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            ps.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            ps.main.duration = 4.0f;
            ps.main.loop = true;
            ps.main.playOnAwake = true;
            ps.main.startLifetime = 1.65f;
            ps.main.startSpeed = 0.68f;
            ps.main.startSize = 0.52f;
            ps.main.startColor = Color.white;
            ps.main.maxParticles = 128;

            ps.emission.enabled = true;
            ps.emission.rateOverTime = 18.0f;

            ps.shape.enabled = true;
            ps.shape.shapeType = VividParticleShapeType.Circle;
            ps.shape.radius = 0.16f;
            ps.shape.radiusThickness = 0.65f;

            ps.forceOverLifetime.enabled = true;
            ps.forceOverLifetime.space = VividParticleForceSpace.World;
            ps.forceOverLifetime.force = new Vector3(0.0f, 0.65f, 0.0f);

            ps.sizeOverLifetime.enabled = true;
            ps.sizeOverLifetime.size = new AnimationCurve(
                new Keyframe(0.0f, 0.45f),
                new Keyframe(0.35f, 1.15f),
                new Keyframe(1.0f, 0.40f));

            ps.rotationOverLifetime.enabled = true;
            ps.rotationOverLifetime.angularVelocity = AnimationCurve.Constant(0.0f, 1.0f, -48.0f);

            ps.colorOverLifetime.enabled = true;
            ps.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(new Color(0.95f, 0.90f, 1.0f), 0.0f),
                    new GradientColorKey(new Color(0.85f, 0.72f, 1.0f), 0.55f),
                    new GradientColorKey(new Color(0.55f, 0.25f, 0.95f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(0.0f, 0.0f),
                    new GradientAlphaKey(0.90f, 0.20f),
                    new GradientAlphaKey(0.65f, 0.72f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            ps.rendererModule.enabled = true;
            ps.rendererModule.renderMode = VividParticleRenderMode.Billboard;
            ps.rendererModule.material = matVfxNoiseDistort;
            ps.rendererModule.colorDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.sizeDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.rotationDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void BuildStation09_VfxDetailHdrTint(
            Transform parent,
            float x,
            Material matPlinth,
            Material matVfxDetailHdr)
        {
            GameObject station = CreateStationRoot(
                parent,
                "Station09_Vfx_DetailHdrTint",
                x,
                matPlinth,
                z: VfxStationZ,
                yOffset: 0.0f);

            // Hovering dual-HDR multi-layer arcane sigil core (HDR Cyan Main + HDR Gold Detail Ring)
            var psGo = new GameObject("PS_VfxDetailHdrSigil");
            psGo.transform.SetParent(station.transform, false);
            psGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.76f, 0.0f);

            var ps = psGo.AddComponent<VividParticleSystem>();
            ps.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            ps.main.simulationSpace = VividParticleSystemSimulationSpace.Local;
            ps.main.duration = 4.0f;
            ps.main.loop = true;
            ps.main.playOnAwake = true;
            ps.main.startLifetime = 2.4f;
            ps.main.startSpeed = 0.08f;
            ps.main.startSize = 0.78f;
            ps.main.startColor = Color.white;
            ps.main.maxParticles = 32;

            ps.emission.enabled = true;
            ps.emission.rateOverTime = 4.5f;

            ps.shape.enabled = true;
            ps.shape.shapeType = VividParticleShapeType.Sphere;
            ps.shape.radius = 0.08f;

            ps.sizeOverLifetime.enabled = true;
            ps.sizeOverLifetime.size = new AnimationCurve(
                new Keyframe(0.0f, 0.35f),
                new Keyframe(0.28f, 1.05f),
                new Keyframe(0.75f, 1.15f),
                new Keyframe(1.0f, 0.65f));

            ps.rotationOverLifetime.enabled = true;
            ps.rotationOverLifetime.angularVelocity = AnimationCurve.Constant(0.0f, 1.0f, 52.0f);

            ps.colorOverLifetime.enabled = true;
            ps.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(Color.white, 0.0f),
                    new GradientColorKey(new Color(0.92f, 0.96f, 1.0f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(0.0f, 0.0f),
                    new GradientAlphaKey(0.95f, 0.18f),
                    new GradientAlphaKey(0.85f, 0.74f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            ps.rendererModule.enabled = true;
            ps.rendererModule.renderMode = VividParticleRenderMode.Billboard;
            ps.rendererModule.material = matVfxDetailHdr;
            ps.rendererModule.colorDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.sizeDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.rotationDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void BuildStation10_VfxSoftParticlesAB(
            Transform parent,
            float x,
            Material matPlinth,
            Material matRampStone,
            Material matVfxSoftOff,
            Material matVfxSoftOn,
            Material tmpMat)
        {
            GameObject station = CreateStationRoot(
                parent,
                "Station10_Vfx_SoftParticlesAB",
                x,
                matPlinth,
                z: VfxStationZ,
                yOffset: 0.0f,
                plinthWidth: 1.38f);

            // Angled bright stone ramp intersecting BOTH left (Soft OFF) and right (Soft ON) mist emitters
            var ramp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ramp.name = "SoftParticleRamp";
            ramp.transform.SetParent(station.transform, false);
            ramp.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.44f, 0.06f);
            ramp.transform.localRotation = Quaternion.Euler(46.0f, 0.0f, 0.0f);
            ramp.transform.localScale = new Vector3(1.24f, 0.92f, 0.06f);
            ramp.GetComponent<Renderer>().sharedMaterial = matRampStone;
            Object.DestroyImmediate(ramp.GetComponent<Collider>());

            // Thin center divider fin to visually separate Left (Hard) vs Right (Soft)
            CreateBox(
                station.transform,
                "CenterDivider",
                new Vector3(0.0f, PlinthHeight + 0.44f, 0.04f),
                new Vector3(0.025f, 0.68f, 0.64f),
                matPlinth,
                castShadows: false);

            BuildSoftComparisonEmitter(station.transform, "PS_SoftOff_HardCut", -0.32f, matVfxSoftOff);
            BuildSoftComparisonEmitter(station.transform, "PS_SoftOn_DepthFade", 0.32f, matVfxSoftOn);

            CreateStudioLabel(
                station.transform,
                "SubLabel_HardOff",
                new Vector3(-0.34f, PlinthHeight + 0.04f, -0.50f),
                "HARD (OFF)",
                fontSize: 0.65f,
                width: 0.65f,
                tmpMat);
            CreateStudioLabel(
                station.transform,
                "SubLabel_SoftOn",
                new Vector3(0.34f, PlinthHeight + 0.04f, -0.50f),
                "SOFT (ON)",
                fontSize: 0.65f,
                width: 0.65f,
                tmpMat);
        }

        private static void BuildSoftComparisonEmitter(Transform parent, string name, float localX, Material mat)
        {
            var psGo = new GameObject(name);
            psGo.transform.SetParent(parent, false);
            psGo.transform.localPosition = new Vector3(localX, PlinthHeight + 0.24f, -0.02f);
            psGo.transform.localRotation = Quaternion.Euler(-90.0f, 0.0f, 0.0f);

            var ps = psGo.AddComponent<VividParticleSystem>();
            ps.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            ps.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            ps.main.duration = 4.0f;
            ps.main.loop = true;
            ps.main.playOnAwake = true;
            ps.main.startLifetime = 1.65f;
            ps.main.startSpeed = 0.34f;
            ps.main.startSize = 0.56f;
            ps.main.startColor = Color.white;
            ps.main.maxParticles = 48;

            ps.emission.enabled = true;
            ps.emission.rateOverTime = 9.0f;

            ps.shape.enabled = true;
            ps.shape.shapeType = VividParticleShapeType.Circle;
            ps.shape.radius = 0.06f;

            ps.sizeOverLifetime.enabled = true;
            ps.sizeOverLifetime.size = new AnimationCurve(
                new Keyframe(0.0f, 0.80f),
                new Keyframe(0.50f, 1.10f),
                new Keyframe(1.0f, 1.15f));

            ps.colorOverLifetime.enabled = true;
            ps.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(Color.white, 0.0f),
                    new GradientColorKey(new Color(0.82f, 0.92f, 1.0f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(0.0f, 0.0f),
                    new GradientAlphaKey(0.95f, 0.16f),
                    new GradientAlphaKey(0.85f, 0.72f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            ps.rendererModule.enabled = true;
            ps.rendererModule.renderMode = VividParticleRenderMode.Billboard;
            ps.rendererModule.material = mat;
            ps.rendererModule.colorDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.sizeDataMode = VividParticleGpuDataMode.PerParticle;
            ps.rendererModule.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void BuildStation11_VfxComboAndTrail(
            Transform parent,
            float x,
            Material matPlinth,
            Material matVfxCombo,
            Material matVfxComboTrail)
        {
            GameObject station = CreateStationRoot(
                parent,
                "Station11_Vfx_ComboAndTrail",
                x,
                matPlinth,
                z: VfxStationZ,
                yOffset: 0.0f);

            // 11A: All-5-feature hero burst (HDR main/detail + noise distort + CustomData1 dissolve + soft fade)
            var burstGo = new GameObject("PS_VfxAllFeatures");
            burstGo.transform.SetParent(station.transform, false);
            burstGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.14f, 0.0f);
            burstGo.transform.localRotation = Quaternion.Euler(-90.0f, 0.0f, 0.0f);

            var burst = burstGo.AddComponent<VividParticleSystem>();
            burst.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            burst.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            burst.main.duration = 4.0f;
            burst.main.loop = true;
            burst.main.playOnAwake = true;
            burst.main.startLifetime = 1.90f;
            burst.main.startSpeed = 0.62f;
            burst.main.startSize = 0.54f;
            burst.main.startColor = Color.white;
            burst.main.maxParticles = 96;

            burst.emission.enabled = true;
            burst.emission.rateOverTime = 12.0f;

            burst.shape.enabled = true;
            burst.shape.shapeType = VividParticleShapeType.Cone;
            burst.shape.radius = 0.12f;
            burst.shape.angle = 14.0f;

            burst.sizeOverLifetime.enabled = true;
            burst.sizeOverLifetime.size = new AnimationCurve(
                new Keyframe(0.0f, 0.45f),
                new Keyframe(0.32f, 1.15f),
                new Keyframe(1.0f, 1.35f));

            burst.rotationOverLifetime.enabled = true;
            burst.rotationOverLifetime.angularVelocity = AnimationCurve.Constant(0.0f, 1.0f, 65.0f);

            burst.colorOverLifetime.enabled = true;
            burst.colorOverLifetime.color = CreateGradient(
                new[]
                {
                    new GradientColorKey(new Color(0.95f, 1.0f, 0.96f), 0.0f),
                    new GradientColorKey(new Color(0.65f, 1.0f, 0.85f), 0.60f),
                    new GradientColorKey(new Color(0.45f, 0.95f, 0.72f), 1.0f),
                },
                new[]
                {
                    new GradientAlphaKey(0.0f, 0.0f),
                    new GradientAlphaKey(1.0f, 0.14f),
                    new GradientAlphaKey(0.92f, 0.82f),
                    new GradientAlphaKey(0.0f, 1.0f),
                });

            burst.customData.SetMode(VividParticleCustomDataStream.Custom1, VividParticleCustomDataMode.Vector);
            burst.customData.SetVectorComponentCount(VividParticleCustomDataStream.Custom1, 1);
            burst.customData.SetVector(
                VividParticleCustomDataStream.Custom1,
                0,
                new AnimationCurve(
                    new Keyframe(0.0f, 0.0f),
                    new Keyframe(0.35f, 0.18f),
                    new Keyframe(0.75f, 0.62f),
                    new Keyframe(1.0f, 0.95f)));

            burst.rendererModule.enabled = true;
            burst.rendererModule.renderMode = VividParticleRenderMode.Billboard;
            burst.rendererModule.material = matVfxCombo;
            burst.rendererModule.colorDataMode = VividParticleGpuDataMode.PerParticle;
            burst.rendererModule.sizeDataMode = VividParticleGpuDataMode.PerParticle;
            burst.rendererModule.rotationDataMode = VividParticleGpuDataMode.PerParticle;
            burst.rendererModule.customData1Enabled = true;
            burst.rendererModule.shadowCastingMode = ShadowCastingMode.Off;

            // 11B: Orbiting VFX Ribbon using extended ParticleTrailUnlit (dissolve + noise distort + detail HDR)
            var trailGo = new GameObject("PS_VfxComboTrail");
            trailGo.transform.SetParent(station.transform, false);
            trailGo.transform.localPosition = new Vector3(0.0f, PlinthHeight + 0.25f, 0.0f);

            var trail = trailGo.AddComponent<VividParticleSystem>();
            trail.main.simulationBackend = VividParticleSimulationBackend.Cpu;
            trail.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            trail.main.duration = 4.0f;
            trail.main.loop = true;
            trail.main.playOnAwake = true;
            trail.main.startLifetime = 1.65f;
            trail.main.startSpeed = 0.12f;
            trail.main.startSize = 0.06f;
            trail.main.maxParticles = 48;

            trail.emission.enabled = true;
            trail.emission.rateOverTime = 16.0f;

            trail.shape.enabled = true;
            trail.shape.shapeType = VividParticleShapeType.Circle;
            trail.shape.radius = 0.26f;

            trail.velocityOverLifetime.enabled = true;
            trail.velocityOverLifetime.space = VividParticleForceSpace.World;
            trail.velocityOverLifetime.x = new AnimationCurve(
                new Keyframe(0.0f, 0.72f),
                new Keyframe(0.33f, -0.72f),
                new Keyframe(0.66f, 0.68f),
                new Keyframe(1.0f, -0.60f));
            trail.velocityOverLifetime.y = AnimationCurve.Constant(0.0f, 1.0f, 0.76f);
            trail.velocityOverLifetime.z = new AnimationCurve(
                new Keyframe(0.0f, 0.0f),
                new Keyframe(0.25f, 0.62f),
                new Keyframe(0.75f, -0.62f),
                new Keyframe(1.0f, 0.0f));

            trail.trails.enabled = true;
            trail.trails.mode = VividParticleTrailMode.Ribbon;
            trail.trails.ribbonCount = 1;
            trail.trails.worldSpace = true;
            trail.trails.inheritParticleColor = true;
            trail.trails.sizeAffectsWidth = false;
            trail.trails.widthMultiplier = 0.11f;
            trail.trails.widthOverTrail = new AnimationCurve(
                new Keyframe(0.0f, 0.25f),
                new Keyframe(0.50f, 1.0f),
                new Keyframe(1.0f, 0.15f));

            trail.rendererModule.enabled = true;
            trail.rendererModule.renderMode = VividParticleRenderMode.None;
            trail.rendererModule.trailMaterial = matVfxComboTrail;
            trail.rendererModule.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static Texture2D EnsureTileableVfxNoiseTexture(string assetPath)
        {
            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false, linear: true);
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float r = SampleTileableFbm(u, v, basePeriod: 4, octaves: 4, seed: 13u);
                    float g = SampleTileableFbm(u, v, basePeriod: 4, octaves: 4, seed: 97u);
                    float b = SampleTileableFbm(u, v, basePeriod: 6, octaves: 3, seed: 211u);
                    byte rb = (byte)Mathf.RoundToInt(Mathf.Clamp01(r) * 255.0f);
                    byte gb = (byte)Mathf.RoundToInt(Mathf.Clamp01(g) * 255.0f);
                    byte bb = (byte)Mathf.RoundToInt(Mathf.Clamp01(b) * 255.0f);
                    pixels[y * size + x] = new Color32(rb, gb, bb, 255);
                }
            }

            return SaveGeneratedTextureAsset(
                assetPath,
                tex,
                pixels,
                wrapMode: TextureWrapMode.Repeat,
                sRGB: false,
                alphaIsTransparency: false);
        }

        private static Texture2D EnsureTileableVoronoiTexture(string assetPath)
        {
            const int size = 256;
            const int cells = 6;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false, linear: true);
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                float py = (y / (float)size) * cells;
                for (int x = 0; x < size; x++)
                {
                    float px = (x / (float)size) * cells;
                    int cx = Mathf.FloorToInt(px);
                    int cy = Mathf.FloorToInt(py);
                    float minDist1 = 10.0f;
                    float minDist2 = 10.0f;

                    for (int oy = -1; oy <= 1; oy++)
                    {
                        for (int ox = -1; ox <= 1; ox++)
                        {
                            int gx = ((cx + ox) % cells + cells) % cells;
                            int gy = ((cy + oy) % cells + cells) % cells;
                            float jx = Hash01(gx, gy, 31u);
                            float jy = Hash01(gx, gy, 73u);
                            float dx = (cx + ox + jx) - px;
                            float dy = (cy + oy + jy) - py;
                            float d = Mathf.Sqrt(dx * dx + dy * dy);
                            if (d < minDist1)
                            {
                                minDist2 = minDist1;
                                minDist1 = d;
                            }
                            else if (d < minDist2)
                            {
                                minDist2 = d;
                            }
                        }
                    }

                    // Mix smooth cell distance + fBm breakup for organic ember/plasma dissolve
                    float fbm = SampleTileableFbm(x / (float)size, y / (float)size, basePeriod: 4, octaves: 3, seed: 55u);
                    float cellMask = Mathf.Clamp01(1.0f - minDist1 * 1.12f);
                    float edgeRidge = Mathf.Clamp01((minDist2 - minDist1) * 1.85f);
                    float dissolveVal = Mathf.Clamp01(cellMask * 0.68f + fbm * 0.32f);
                    float veinVal = Mathf.Clamp01(1.0f - edgeRidge);

                    byte r = (byte)Mathf.RoundToInt(dissolveVal * 255.0f);
                    byte g = (byte)Mathf.RoundToInt(veinVal * 255.0f);
                    pixels[y * size + x] = new Color32(r, g, r, r);
                }
            }

            return SaveGeneratedTextureAsset(
                assetPath,
                tex,
                pixels,
                wrapMode: TextureWrapMode.Repeat,
                sRGB: false,
                alphaIsTransparency: false);
        }

        private static Texture2D EnsureDetailRingTexture(string assetPath)
        {
            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false, linear: false);
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                float ny = ((y + 0.5f) / size) * 2.0f - 1.0f;
                for (int x = 0; x < size; x++)
                {
                    float nx = ((x + 0.5f) / size) * 2.0f - 1.0f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float angle = Mathf.Atan2(ny, nx);

                    // Outer crisp arcane ring + inner dashed ring + 6-point star burst
                    float outerRing = Mathf.Exp(-Mathf.Pow((r - 0.72f) / 0.055f, 2.0f));
                    float innerRing = Mathf.Exp(-Mathf.Pow((r - 0.42f) / 0.040f, 2.0f))
                        * (0.45f + 0.55f * Mathf.Clamp01(Mathf.Sin(angle * 12.0f) * 2.0f));
                    float rays = Mathf.Pow(Mathf.Abs(Mathf.Cos(angle * 3.0f)), 10.0f)
                        * Mathf.Clamp01(1.0f - r * 1.10f)
                        * Mathf.Clamp01(r * 3.5f);
                    float coreSpark = Mathf.Exp(-Mathf.Pow(r / 0.14f, 2.0f));

                    float edgeFade = Mathf.Clamp01((0.96f - r) / 0.10f);
                    float intensity = Mathf.Clamp01((outerRing + innerRing * 0.90f + rays * 0.85f + coreSpark * 0.75f) * edgeFade);
                    byte v = (byte)Mathf.RoundToInt(intensity * 255.0f);
                    pixels[y * size + x] = new Color32(v, v, v, v);
                }
            }

            return SaveGeneratedTextureAsset(
                assetPath,
                tex,
                pixels,
                wrapMode: TextureWrapMode.Clamp,
                sRGB: true,
                alphaIsTransparency: true);
        }

        private static float SampleTileableFbm(float u, float v, int basePeriod, int octaves, uint seed)
        {
            float sum = 0.0f;
            float amp = 0.55f;
            float norm = 0.0f;
            int period = basePeriod;
            for (int o = 0; o < octaves; o++)
            {
                sum += SampleTileableValueNoise(u, v, period, seed + (uint)(o * 37)) * amp;
                norm += amp;
                period *= 2;
                amp *= 0.5f;
            }
            return sum / Mathf.Max(norm, 1e-4f);
        }

        private static float SampleTileableValueNoise(float u, float v, int period, uint seed)
        {
            float fx = u * period;
            float fy = v * period;
            int x0 = Mathf.FloorToInt(fx);
            int y0 = Mathf.FloorToInt(fy);
            float tx = fx - x0;
            float ty = fy - y0;
            tx = tx * tx * (3.0f - 2.0f * tx);
            ty = ty * ty * (3.0f - 2.0f * ty);

            int ix0 = ((x0 % period) + period) % period;
            int iy0 = ((y0 % period) + period) % period;
            int ix1 = (ix0 + 1) % period;
            int iy1 = (iy0 + 1) % period;

            float n00 = Hash01(ix0, iy0, seed);
            float n10 = Hash01(ix1, iy0, seed);
            float n01 = Hash01(ix0, iy1, seed);
            float n11 = Hash01(ix1, iy1, seed);

            float nx0 = Mathf.Lerp(n00, n10, tx);
            float nx1 = Mathf.Lerp(n01, n11, tx);
            return Mathf.Lerp(nx0, nx1, ty);
        }

        private static float Hash01(int x, int y, uint seed)
        {
            uint h = (uint)(x * 374761393 + y * 668265263) ^ (seed * 2246822519u);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0x00FFFFFFu) / 16777215.0f;
        }

        private static Texture2D SaveGeneratedTextureAsset(
            string assetPath,
            Texture2D tex,
            Color32[] pixels,
            TextureWrapMode wrapMode,
            bool sRGB,
            bool alphaIsTransparency)
        {
            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            byte[] pngBytes = tex.EncodeToPNG();
            Object.DestroyImmediate(tex);

            string fullPath = Path.GetFullPath(assetPath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllBytes(fullPath, pngBytes);

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(assetPath) is TextureImporter importer)
            {
                bool changed = false;
                if (importer.sRGBTexture != sRGB)
                {
                    importer.sRGBTexture = sRGB;
                    changed = true;
                }
                if (importer.alphaIsTransparency != alphaIsTransparency)
                {
                    importer.alphaIsTransparency = alphaIsTransparency;
                    changed = true;
                }
                if (importer.wrapMode != wrapMode)
                {
                    importer.wrapMode = wrapMode;
                    changed = true;
                }
                if (importer.textureCompression != TextureImporterCompression.Uncompressed)
                {
                    importer.textureCompression = TextureImporterCompression.Uncompressed;
                    changed = true;
                }
                if (changed)
                    importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        private static Material CreateOrUpdateParticleVfxMaterial(
            string path,
            Shader shader,
            bool additive,
            Texture2D mainMap,
            Color mainHdrColor,
            Vector2 mainScroll,
            bool detailEnabled,
            Texture2D detailMap,
            Color detailHdrColor,
            int detailBlendMode,
            float detailWeight,
            int detailAlphaMode,
            Vector2 detailScroll,
            bool noiseEnabled,
            Texture2D noiseMap,
            Color noiseHdrColor,
            float noiseUvDistort,
            float noiseColorStrength,
            Vector2 noiseScroll,
            bool noiseAffectDetail,
            bool noiseAffectDissolve,
            bool dissolveEnabled,
            Texture2D dissolveMap,
            Color dissolveEdgeHdrColor,
            float dissolveProgress,
            float dissolveEdgeWidth,
            float dissolveSoftness,
            Vector2 dissolveScroll,
            bool dissolveUseCustomData,
            bool softParticles,
            float softNear,
            float softFar,
            float softContrast)
        {
            Material mat = LoadOrCreateMaterial(path, shader);
            ConfigureSurfaceBlend(mat, transparent: true, additive: additive, cullMode: 0);

            mat.SetTexture("_UnlitColorMap", mainMap);
            mat.SetColor("_UnlitColor", mainHdrColor);
            mat.SetVector("_MainUVScroll", new Vector4(mainScroll.x, mainScroll.y, 0.0f, 0.0f));
            mat.SetColor("_EmissionColor", Color.black);
            mat.SetFloat("_ApplyPreExposure", 1.0f);
            mat.SetFloat("_FogEnabled", 1.0f);

            mat.SetFloat("_SoftParticlesEnabled", softParticles ? 1.0f : 0.0f);
            mat.SetFloat("_SoftParticlesNearFadeDistance", softNear);
            mat.SetFloat("_SoftParticlesFarFadeDistance", softFar);
            mat.SetFloat("_SoftParticlesContrast", softContrast);

            mat.SetFloat("_DetailEnabled", detailEnabled ? 1.0f : 0.0f);
            mat.SetTexture("_DetailColorMap", detailMap);
            mat.SetColor("_DetailColor", detailHdrColor);
            mat.SetFloat("_DetailBlendMode", detailBlendMode);
            mat.SetFloat("_DetailBlendWeight", detailWeight);
            mat.SetFloat("_DetailAlphaMode", detailAlphaMode);
            mat.SetVector("_DetailUVScroll", new Vector4(detailScroll.x, detailScroll.y, 0.0f, 0.0f));
            CoreUtils.SetKeyword(mat, "_DETAIL_COLOR_MAP_ON", detailEnabled);

            mat.SetFloat("_NoiseDistortionEnabled", noiseEnabled ? 1.0f : 0.0f);
            mat.SetTexture("_NoiseMap", noiseMap);
            mat.SetColor("_NoiseColorTint", noiseHdrColor);
            mat.SetFloat("_NoiseUVDistortion", noiseUvDistort);
            mat.SetFloat("_NoiseColorStrength", noiseColorStrength);
            mat.SetVector("_NoiseUVScroll", new Vector4(noiseScroll.x, noiseScroll.y, 0.0f, 0.0f));
            mat.SetFloat("_NoiseAffectDetail", noiseAffectDetail ? 1.0f : 0.0f);
            mat.SetFloat("_NoiseAffectDissolve", noiseAffectDissolve ? 1.0f : 0.0f);
            CoreUtils.SetKeyword(mat, "_NOISE_DISTORTION_ON", noiseEnabled);

            mat.SetFloat("_DissolveEnabled", dissolveEnabled ? 1.0f : 0.0f);
            mat.SetTexture("_DissolveMap", dissolveMap);
            mat.SetColor("_DissolveEdgeColor", dissolveEdgeHdrColor);
            mat.SetFloat("_DissolveProgress", dissolveProgress);
            mat.SetFloat("_DissolveEdgeWidth", dissolveEdgeWidth);
            mat.SetFloat("_DissolveSoftness", dissolveSoftness);
            mat.SetVector("_DissolveUVScroll", new Vector4(dissolveScroll.x, dissolveScroll.y, 0.0f, 0.0f));
            if (mat.HasProperty("_DissolveUseCustomData"))
                mat.SetFloat("_DissolveUseCustomData", dissolveUseCustomData ? 1.0f : 0.0f);
            CoreUtils.SetKeyword(mat, "_DISSOLVE_ON", dissolveEnabled);

            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Texture2D EnsureProceduralTexture(string assetPath, bool isSmoke)
        {
            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false, linear: false);
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                float ny = ((y + 0.5f) / size) * 2.0f - 1.0f;
                for (int x = 0; x < size; x++)
                {
                    float nx = ((x + 0.5f) / size) * 2.0f - 1.0f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float alpha;

                    if (isSmoke)
                    {
                        // Soft organic cloud puff with multi-octave Perlin modulation
                        float radial = Mathf.Clamp01(1.0f - r);
                        radial = radial * radial * (3.0f - 2.0f * radial);

                        float u = (x / (float)size) * 3.8f + 1.37f;
                        float v = (y / (float)size) * 3.8f + 2.91f;
                        float n0 = Mathf.PerlinNoise(u, v);
                        float n1 = Mathf.PerlinNoise(u * 2.1f + 5.2f, v * 2.1f + 1.7f);
                        float n2 = Mathf.PerlinNoise(u * 4.3f + 9.4f, v * 4.3f + 3.1f);
                        float fbm = n0 * 0.55f + n1 * 0.30f + n2 * 0.15f;

                        alpha = Mathf.Clamp01(radial * Mathf.Lerp(0.45f, 1.35f, fbm));
                        float shade = Mathf.Lerp(0.84f, 1.0f, fbm * radial);
                        byte c = (byte)Mathf.RoundToInt(shade * 255.0f);
                        byte a = (byte)Mathf.RoundToInt(alpha * 255.0f);
                        pixels[y * size + x] = new Color32(c, c, c, a);
                    }
                    else
                    {
                        // Smooth radial glow with bright core and clean zero edge
                        float t = Mathf.Clamp01(1.0f - r);
                        float core = Mathf.Pow(t, 2.2f);
                        float halo = Mathf.Pow(t, 4.5f) * 0.55f;
                        alpha = Mathf.Clamp01(core + halo);
                        byte a = (byte)Mathf.RoundToInt(alpha * 255.0f);
                        pixels[y * size + x] = new Color32(255, 255, 255, a);
                    }
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            byte[] pngBytes = tex.EncodeToPNG();
            Object.DestroyImmediate(tex);

            string fullPath = Path.GetFullPath(assetPath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllBytes(fullPath, pngBytes);

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(assetPath) is TextureImporter importer)
            {
                bool changed = false;
                if (!importer.alphaIsTransparency)
                {
                    importer.alphaIsTransparency = true;
                    changed = true;
                }
                if (importer.wrapMode != TextureWrapMode.Clamp)
                {
                    importer.wrapMode = TextureWrapMode.Clamp;
                    changed = true;
                }
                if (importer.textureCompression != TextureImporterCompression.Uncompressed)
                {
                    importer.textureCompression = TextureImporterCompression.Uncompressed;
                    changed = true;
                }
                if (changed)
                    importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        private static Material CreateOrUpdateStudioLitMaterial(
            string path,
            Shader shader,
            Color baseColor,
            float metallic,
            float smoothness)
        {
            Material mat = LoadOrCreateMaterial(path, shader);
            mat.SetColor("_BaseColor", baseColor);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateParticleUnlitMaterial(
            string path,
            Shader shader,
            bool transparent,
            bool additive,
            Texture2D baseMap,
            Color baseColor,
            Color emissionColor,
            bool softParticles,
            float softNear,
            float softFar)
        {
            Material mat = LoadOrCreateMaterial(path, shader);
            ConfigureSurfaceBlend(mat, transparent, additive, cullMode: 0);
            mat.SetTexture("_UnlitColorMap", baseMap);
            mat.SetColor("_UnlitColor", baseColor);
            mat.SetColor("_EmissionColor", emissionColor);
            mat.SetFloat("_ApplyPreExposure", 1.0f);
            mat.SetFloat("_FogEnabled", 1.0f);
            mat.SetFloat("_SoftParticlesEnabled", softParticles ? 1.0f : 0.0f);
            mat.SetFloat("_SoftParticlesNearFadeDistance", softNear);
            mat.SetFloat("_SoftParticlesFarFadeDistance", softFar);
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateParticleLitMaterial(
            string path,
            Shader shader,
            bool transparent,
            bool additive,
            Texture2D baseMap,
            Color baseColor,
            Color emissionColor,
            float metallic,
            float smoothness,
            float billboardNormalBlend,
            float backlitTranslucency,
            Color backlitColor,
            float backlitWrap,
            float shadowOpacityScale,
            bool softParticles,
            float softNear,
            float softFar)
        {
            Material mat = LoadOrCreateMaterial(path, shader);
            ConfigureSurfaceBlend(mat, transparent, additive, cullMode: transparent ? 0 : 2);
            mat.SetTexture("_UnlitColorMap", baseMap);
            mat.SetColor("_UnlitColor", baseColor);
            mat.SetColor("_EmissionColor", emissionColor);
            mat.SetFloat("_ReceiveShadows", 1.0f);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
            mat.SetFloat("_BillboardNormalBlend", billboardNormalBlend);
            mat.SetFloat("_BacklitTranslucency", backlitTranslucency);
            mat.SetColor("_BacklitColor", backlitColor);
            mat.SetFloat("_BacklitWrap", backlitWrap);
            mat.SetFloat("_ShadowOpacityScale", shadowOpacityScale);
            mat.SetFloat("_ApplyPreExposure", 1.0f);
            mat.SetFloat("_FogEnabled", 1.0f);
            mat.SetFloat("_SoftParticlesEnabled", softParticles ? 1.0f : 0.0f);
            mat.SetFloat("_SoftParticlesNearFadeDistance", softNear);
            mat.SetFloat("_SoftParticlesFarFadeDistance", softFar);
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateParticleTrailMaterial(
            string path,
            Shader shader,
            Color baseColor,
            Color emissionColor)
        {
            Material mat = LoadOrCreateMaterial(path, shader);
            ConfigureSurfaceBlend(mat, transparent: true, additive: true, cullMode: 0);
            mat.SetColor("_UnlitColor", baseColor);
            mat.SetColor("_EmissionColor", emissionColor);
            mat.SetFloat("_ApplyPreExposure", 1.0f);
            mat.SetFloat("_FogEnabled", 1.0f);
            mat.SetFloat("_SoftParticlesEnabled", 0.0f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void ConfigureSurfaceBlend(Material mat, bool transparent, bool additive, int cullMode)
        {
            mat.SetFloat("_CullMode", cullMode);
            mat.DisableKeyword("_ALPHATEST_ON");

            if (!transparent)
            {
                mat.SetFloat("_SurfaceType", 0.0f);
                mat.SetFloat("_BlendMode", 0.0f);
                mat.SetFloat("_SrcBlend", (float)BlendMode.One);
                mat.SetFloat("_DstBlend", (float)BlendMode.Zero);
                mat.SetFloat("_AlphaSrcBlend", (float)BlendMode.One);
                mat.SetFloat("_AlphaDstBlend", (float)BlendMode.Zero);
                mat.SetFloat("_ZWrite", 1.0f);
                mat.SetFloat("_TransparentZWrite", 0.0f);
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.SetOverrideTag("RenderType", "Opaque");
                mat.renderQueue = (int)RenderQueue.Geometry;
                return;
            }

            mat.SetFloat("_SurfaceType", 1.0f);
            mat.SetFloat("_BlendMode", additive ? 2.0f : 0.0f);
            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            mat.SetFloat("_DstBlend", additive ? (float)BlendMode.One : (float)BlendMode.OneMinusSrcAlpha);
            mat.SetFloat("_AlphaSrcBlend", (float)BlendMode.One);
            mat.SetFloat("_AlphaDstBlend", additive ? (float)BlendMode.One : (float)BlendMode.OneMinusSrcAlpha);
            mat.SetFloat("_ZWrite", 0.0f);
            mat.SetFloat("_TransparentZWrite", 0.0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.renderQueue = (int)RenderQueue.Transparent;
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

        private static VolumeProfile CreateOrUpdateStudioVolumeProfile()
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                profile.name = "ParticleLookDev_StudioVolume";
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
            exposure.mode.overrideState = true;
            exposure.mode.value = AutoExposureMode.Manual;
            exposure.applyPhysicalCameraExposure.overrideState = true;
            exposure.applyPhysicalCameraExposure.value = false;
            exposure.manualEV100.overrideState = true;
            exposure.manualEV100.value = 0.0f;
            exposure.exposureCompensation.overrideState = true;
            exposure.exposureCompensation.value = 0.4f;

            var tonemap = GetOrAddVolumeComponent<Tonemapping>(profile);
            tonemap.active = true;
            tonemap.mode.overrideState = true;
            tonemap.mode.value = TonemappingMode.ACES;

            var bloom = GetOrAddVolumeComponent<Bloom>(profile);
            bloom.active = true;
            bloom.threshold.overrideState = true;
            bloom.threshold.value = 1.0f;
            bloom.intensity.overrideState = true;
            bloom.intensity.value = 0.24f;
            bloom.scatter.overrideState = true;
            bloom.scatter.value = 0.65f;

            EditorUtility.SetDirty(profile);
            return profile;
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

        private static Gradient CreateGradient(GradientColorKey[] colorKeys, GradientAlphaKey[] alphaKeys)
        {
            var gradient = new Gradient();
            gradient.SetKeys(colorKeys, alphaKeys);
            return gradient;
        }

        private static void CreateBox(Transform parent, string name, Vector3 pos, Vector3 scale, Material mat, bool castShadows = true)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            var renderer = go.GetComponent<Renderer>();
            renderer.sharedMaterial = mat;
            if (!castShadows)
                renderer.shadowCastingMode = ShadowCastingMode.Off;
            Object.DestroyImmediate(go.GetComponent<Collider>());
        }

        private static void CreateStudioLight(
            Transform parent,
            string name,
            LightType type,
            Vector3 pos,
            Vector3 lookTarget,
            Color color,
            float intensity,
            float range,
            float spotAngle,
            LightShadows shadows)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            if (type == LightType.Spot || type == LightType.Directional)
                go.transform.LookAt(lookTarget, Vector3.up);

            var light = go.AddComponent<Light>();
            light.type = type;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            light.spotAngle = spotAngle;
            light.shadows = shadows;
            go.AddComponent<VividAdditionalLightData>();
        }

        private static Transform CreateCameraRig(Transform parent, string name, Vector3 pos, Vector3 lookTarget)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.LookAt(lookTarget, Vector3.up);
            return go.transform;
        }

        private static TMP_Text CreateStudioLabel(
            Transform parent,
            string name,
            Vector3 pos,
            string content,
            float fontSize,
            float width,
            Material tmpMat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            var tmp = go.AddComponent<TextMeshPro>();
            string fontPath = AssetDatabase.GUIDToAssetPath("1e3843b942b74aabb3c0a44e7a6f5190");
            if (!string.IsNullOrEmpty(fontPath))
            {
                var fontAsset = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(fontPath);
                if (fontAsset != null)
                    tmp.font = fontAsset;
            }
            tmp.text = content;
            tmp.fontSize = fontSize;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = new Color(0.92f, 0.94f, 0.98f, 1.0f);
            tmp.rectTransform.sizeDelta = new Vector2(width, 0.7f);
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

        private static void EnsureFolder(string assetFolderPath)
        {
            if (AssetDatabase.IsValidFolder(assetFolderPath))
                return;

            string parent = Path.GetDirectoryName(assetFolderPath)?.Replace('\\', '/');
            string leaf = Path.GetFileName(assetFolderPath);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
                EnsureFolder(parent);
            if (!string.IsNullOrEmpty(parent))
                AssetDatabase.CreateFolder(parent, leaf);
        }
    }
}
