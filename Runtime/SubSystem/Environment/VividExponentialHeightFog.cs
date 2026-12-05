using System;
using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Matches UE 5.7.4 <c>FExponentialHeightFogData</c> (second fog layer).
    /// </summary>
    [Serializable]
    public struct VividExponentialHeightFogLayer
    {
        [Range(0.0f, 10.0f)]
        [Tooltip("Global density factor for the second fog layer (0 disables the second layer).")]
        public float fogDensity;

        [Range(0.001f, 2.0f)]
        [Tooltip("Height density falloff factor (smaller values produce taller fog transition).")]
        public float fogHeightFalloff;

        [Tooltip("Height offset in meters relative to the component Transform Y position.")]
        public float fogHeightOffsetMeters;

        public static VividExponentialHeightFogLayer Default => new()
        {
            fogDensity = 0.0f,
            fogHeightFalloff = 0.2f,
            fogHeightOffsetMeters = 0.0f
        };

        public void ClampToValidRanges()
        {
            fogDensity = Mathf.Clamp(fogDensity, 0.0f, 10.0f);
            fogHeightFalloff = Mathf.Clamp(fogHeightFalloff, 0.001f, 2.0f);
        }
    }

    /// <summary>
    /// UE 5.7.4 <c>UExponentialHeightFogComponent</c>-aligned scene component unifying
    /// analytical dual-layer Exponential Height Fog (far field) and 3D Froxel Volumetric Fog (near field).
    /// The component's <c>transform.position.y</c> defines the base height of the primary fog layer.
    ///
    /// Unit Conversion Contract (UE cm -> Unity m, verbatim from <c>SceneCore.cpp:403-406</c>):
    /// - Artist-facing <see cref="fogDensity"/> and <see cref="fogHeightFalloff"/> preserve UE5's exact UI range.
    /// - <see cref="DensityPerMeter"/> = <c>fogDensity * 0.1f</c> (equivalent to <c>(fogDensity / 1000) * 100</c>).
    /// - <see cref="HeightFalloffPerMeter"/> = <c>fogHeightFalloff * 0.1f</c> (equivalent to <c>(fogHeightFalloff / 1000) * 100</c>).
    /// - All explicit distance fields are authored directly in Unity meters.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("VividRP/Environment/Exponential Height Fog")]
    public sealed class VividExponentialHeightFog : MonoBehaviour, IVividEnvironmentPriorityComponent
    {
        /// <summary>Converts UE artist FogDensity / FogHeightFalloff to Unity meters (1/m).</summary>
        public const float ArtistParameterToPerMeterScale = 0.1f;

        [Header("Scene Selection")]
        [Tooltip("Higher priority wins when multiple Exponential Height Fog components are active in the same scene.")]
        public int priority = 0;

        [Header("Exponential Height Fog (Primary Layer)")]
        [Range(0.0f, 10.0f)]
        [Tooltip("Global density factor (UE default: 0.02 -> 0.002 / m).")]
        public float fogDensity = 0.02f;

        [Range(0.001f, 2.0f)]
        [Tooltip("Height density falloff factor (UE default: 0.2 -> halves density every 50 m).")]
        public float fogHeightFalloff = 0.2f;

        [Header("Exponential Height Fog (Second Layer)")]
        [Tooltip("Optional second height fog layer; set fogDensity to 0 to disable.")]
        public VividExponentialHeightFogLayer secondFogData = VividExponentialHeightFogLayer.Default;

        [Header("Inscattering & Atmosphere Coupling")]
        [ColorUsage(false, true)]
        [Tooltip("Base fog inscattering luminance. Ignored when Match Volumetric Fog is enabled (uses VolumetricFogEmissive instead).")]
        public Color fogInscatteringLuminance = Color.black;

        [ColorUsage(false, false)]
        [Tooltip("Modulates SkyAtmosphere DistantSkyLightLUT ambient contribution to height fog.")]
        public Color skyAtmosphereAmbientContributionColorScale = Color.white;

        [Tooltip("Matches UE PROJECT_EXPFOG_MATCHES_VFOG: aligns analytical height fog albedo, HG phase, and atmosphere contribution with VolumetricFog for seamless handoff.")]
        public bool matchVolumetricFog = true;

        [Range(0.0f, 1.0f)]
        [Tooltip("Maximum opacity of the analytical height fog (1.0 allows fully opaque distant fog).")]
        public float fogMaxOpacity = 1.0f;

        [Min(0.0f)]
        [Tooltip("Distance from camera in meters where analytical height fog starts.")]
        public float startDistanceMeters = 0.0f;

        [Min(0.0f)]
        [Tooltip("Horizontal XZ distance in meters where height fog stops integrating (0 = unlimited).")]
        public float endDistanceMeters = 0.0f;

        [Min(0.0f)]
        [Tooltip("Scene geometry beyond this distance in meters does not receive height fog (0 = disabled).")]
        public float fogCutoffDistanceMeters = 0.0f;

        [Header("Directional Inscattering (Legacy / Non-Matched Mode)")]
        [Range(2.0f, 64.0f)]
        [Tooltip("Controls the directional inscattering cone sharpness when Match Volumetric Fog is off.")]
        public float directionalInscatteringExponent = 4.0f;

        [Min(0.0f)]
        [Tooltip("Start distance in meters for directional inscattering when Match Volumetric Fog is off (UE default: 100 m).")]
        public float directionalInscatteringStartDistanceMeters = 100.0f;

        [ColorUsage(false, true)]
        [Tooltip("Additional directional inscattering luminance when Match Volumetric Fog is off.")]
        public Color directionalInscatteringLuminance = Color.black;

        [Header("Inscattering Color Cubemap (Optional)")]
        [Tooltip("Optional cubemap overriding fog inscattering color for distant fog.")]
        public Cubemap inscatteringColorCubemap;

        [Range(0.0f, 360.0f)]
        [Tooltip("Rotation angle in degrees around the world Y axis for the inscattering cubemap.")]
        public float inscatteringColorCubemapAngleDeg = 0.0f;

        [ColorUsage(false, false)]
        [Tooltip("Tint applied to the inscattering color cubemap.")]
        public Color inscatteringTextureTint = Color.white;

        [Min(0.0f)]
        [Tooltip("Distance in meters where the cubemap transitions to full directional detail (UE default: 1000 m).")]
        public float fullyDirectionalInscatteringColorDistanceMeters = 1000.0f;

        [Min(0.0f)]
        [Tooltip("Distance in meters where only the coarsest cubemap mip is sampled (UE default: 10 m).")]
        public float nonDirectionalInscatteringColorDistanceMeters = 10.0f;

        [Header("Volumetric Fog")]
        [Tooltip("Enables 3D Froxel Volumetric Fog inside VolumetricFogViewDistanceMeters, with seamless analytical Height Fog beyond.")]
        public bool enableVolumetricFog = true;

        [Range(-0.99f, 0.99f)]
        [Tooltip("Henyey-Greenstein scattering phase anisotropy g (UE default: 0.2).")]
        public float volumetricFogScatteringDistribution = 0.2f;

        [ColorUsage(false, false)]
        [Tooltip("Single-scattering albedo of volumetric fog particles.")]
        public Color volumetricFogAlbedo = Color.white;

        [ColorUsage(false, true)]
        [Tooltip("Emissive luminance density added uniformly to volumetric fog.")]
        public Color volumetricFogEmissive = Color.black;

        [Range(0.1f, 10.0f)]
        [Tooltip("Multiplier applied to volumetric fog extinction.")]
        public float volumetricFogExtinctionScale = 1.0f;

        [Min(1.0f)]
        [Tooltip("Maximum view distance in meters covered by the 3D froxel volume (UE default: 60 m). Analytical Height Fog takes over beyond this distance.")]
        public float volumetricFogViewDistanceMeters = 60.0f;

        [Min(0.0f)]
        [Tooltip("Start distance from camera in meters for volumetric fog.")]
        public float volumetricFogStartDistanceMeters = 0.0f;

        [Min(0.0f)]
        [Tooltip("Soft fade-in distance in meters after VolumetricFogStartDistanceMeters.")]
        public float volumetricFogNearFadeInDistanceMeters = 0.0f;

        [Range(0.0f, 10.0f)]
        [Tooltip("Multiplier for indirect/static ambient probe scattering inside volumetric fog.")]
        public float volumetricFogStaticLightingScatteringIntensity = 1.0f;

        [Tooltip("Overrides sky/directional volumetric light colors with height fog inscattering colors (non-physical art option).")]
        public bool overrideLightColorsWithFogInscatteringColors = false;

        [Header("Volumetric Fog Quality & Temporal")]
        [Range(4, 32)]
        [Tooltip("Screen pixels per froxel cell in XY (UE default: 16; high quality: 8).")]
        public int gridPixelSize = 16;

        [Range(16, 256)]
        [Tooltip("Number of depth slices in the 3D froxel volume (UE default: 64; high quality: 128).")]
        public int gridSizeZ = 64;

        [Range(1.0f, 128.0f)]
        [Tooltip("Controls exponential Z slice distribution (UE default: 32.0). Higher values allocate more slices near the camera.")]
        public float depthDistributionScale = 32.0f;

        [Tooltip("Enables temporal reprojection with conservative depth history fixup and PreExposure compensation.")]
        public bool temporalReprojection = true;

        [Range(0.0f, 0.98f)]
        [Tooltip("History blend factor when temporal reprojection succeeds (UE default: 0.9).")]
        public float historyWeight = 0.9f;

        [Range(0.0f, 2.0f)]
        [Tooltip("Per-pixel jitter amplitude when sampling the 3D froxel volume during composition to hide froxel stair-stepping.")]
        public float upsampleJitterMultiplier = 0.5f;

        [Tooltip("Uses VividRP Global SDF clipmap upward 45-degree cone tracing to compute volumetric sky visibility and prevent indoor skylight leaks.")]
        public bool useGlobalSdfSkyOcclusion = true;

        int IVividEnvironmentPriorityComponent.Priority => priority;

        public float PrimaryDensityPerMeter => Mathf.Max(0.0f, fogDensity) * ArtistParameterToPerMeterScale;
        public float PrimaryHeightFalloffPerMeter => Mathf.Clamp(fogHeightFalloff, 0.001f, 2.0f) * ArtistParameterToPerMeterScale;
        public float PrimaryHeightMeters => transform.position.y;

        public float SecondaryDensityPerMeter => Mathf.Max(0.0f, secondFogData.fogDensity) * ArtistParameterToPerMeterScale;
        public float SecondaryHeightFalloffPerMeter => Mathf.Clamp(secondFogData.fogHeightFalloff, 0.001f, 2.0f) * ArtistParameterToPerMeterScale;
        public float SecondaryHeightMeters => transform.position.y + secondFogData.fogHeightOffsetMeters;

        public bool IsHeightFogContributing()
        {
            return isActiveAndEnabled
                && (fogDensity + secondFogData.fogDensity) > 1e-6f
                && fogMaxOpacity > 1e-6f;
        }

        private void OnEnable()
        {
            VividEnvironmentSceneRegistry.Register(this);
        }

        private void OnDisable()
        {
            VividEnvironmentSceneRegistry.Unregister(this);
        }

        private void OnValidate()
        {
            fogDensity = Mathf.Clamp(fogDensity, 0.0f, 10.0f);
            fogHeightFalloff = Mathf.Clamp(fogHeightFalloff, 0.001f, 2.0f);
            secondFogData.ClampToValidRanges();
            fogMaxOpacity = Mathf.Clamp01(fogMaxOpacity);
            startDistanceMeters = Mathf.Max(0.0f, startDistanceMeters);
            endDistanceMeters = Mathf.Max(0.0f, endDistanceMeters);
            fogCutoffDistanceMeters = Mathf.Max(0.0f, fogCutoffDistanceMeters);
            directionalInscatteringExponent = Mathf.Clamp(directionalInscatteringExponent, 2.0f, 64.0f);
            directionalInscatteringStartDistanceMeters = Mathf.Max(0.0f, directionalInscatteringStartDistanceMeters);
            inscatteringColorCubemapAngleDeg = Mathf.Repeat(inscatteringColorCubemapAngleDeg, 360.0f);
            fullyDirectionalInscatteringColorDistanceMeters = Mathf.Max(0.0f, fullyDirectionalInscatteringColorDistanceMeters);
            nonDirectionalInscatteringColorDistanceMeters = Mathf.Max(0.0f, nonDirectionalInscatteringColorDistanceMeters);
            volumetricFogScatteringDistribution = Mathf.Clamp(volumetricFogScatteringDistribution, -0.99f, 0.99f);
            volumetricFogExtinctionScale = Mathf.Clamp(volumetricFogExtinctionScale, 0.1f, 10.0f);
            volumetricFogViewDistanceMeters = Mathf.Max(1.0f, volumetricFogViewDistanceMeters);
            volumetricFogStartDistanceMeters = Mathf.Max(0.0f, volumetricFogStartDistanceMeters);
            volumetricFogNearFadeInDistanceMeters = Mathf.Max(0.0f, volumetricFogNearFadeInDistanceMeters);
            volumetricFogStaticLightingScatteringIntensity = Mathf.Clamp(volumetricFogStaticLightingScatteringIntensity, 0.0f, 10.0f);
            gridPixelSize = Mathf.Clamp(gridPixelSize, 4, 32);
            gridSizeZ = Mathf.Clamp(gridSizeZ, 16, 256);
            depthDistributionScale = Mathf.Clamp(depthDistributionScale, 1.0f, 128.0f);
            historyWeight = Mathf.Clamp(historyWeight, 0.0f, 0.98f);
            upsampleJitterMultiplier = Mathf.Clamp(upsampleJitterMultiplier, 0.0f, 2.0f);
        }
    }
}
