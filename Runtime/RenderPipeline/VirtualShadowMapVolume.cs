using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Scripting.APIUpdating;

namespace VividRP.Runtime
{
    [Serializable]
    [VolumeComponentMenu("VividRP/Shadows/Virtual Shadow Map")]
    [DisplayInfo(name = "Virtual Shadow Map")]
    [MovedFrom(true, sourceNamespace: "VividRP.Runtime", sourceAssembly: "VividRP.Runtime", sourceClassName: "CascadedShadowSettingsVolume")]
    public sealed class VirtualShadowMapVolume : VolumeComponent
    {
        public const int MinShadowResolution = 512;
        public const int MaxShadowResolution = 4096;
        public const int DefaultShadowResolution = 2048;
        public const int DefaultCascadeCount = 4;
        public const float DefaultMaxShadowDistance = 150f;
        public const float DefaultDepthBias = 1.0f;
        public const float DefaultNormalBias = 1.0f;
        public const float DefaultCascadeBorder = 0.2f;

        [Tooltip("Enable directional Virtual Shadow Maps for the main directional light. (Serialized as legacy field enableCSM.)")]
        public BoolParameter enableCSM = new(false);
        /// <summary>
        /// Preferred code alias for <see cref="enableCSM"/> (directional Virtual Shadow Maps master toggle).
        /// </summary>
        public BoolParameter enableDirectionalShadows => enableCSM;
        // Legacy serialized no-op field kept strictly for VolumeProfile asset compatibility.
        // Does NOT activate directional shadows on its own; use enableDirectionalShadows (enableCSM).
        [HideInInspector]
        public BoolParameter enableVirtualShadowMapPrototype = new(true);
        internal bool UseVirtualShadowMaps => true;
        [Tooltip("Unified Point/Spot local-light Virtual Shadow Maps.")]
        public BoolParameter virtualShadowMapLocalLights = new(true);
        [Tooltip("Maximum virtual shadow resolution per Point face / Spot light. Rounded up to a power of two (default 4096 = 32x32 pages, 6 mips).")]
        public ClampedIntParameter virtualShadowMapLocalResolution = new(4096, 512, 16384);
        [Tooltip("UE ResolutionLodBiasLocal: negative requests finer local-light mips, positive requests coarser mips.")]
        public ClampedFloatParameter virtualShadowMapResolutionLodBiasLocal = new(0f, -4f, 4f);
        [Tooltip("Projected screen diameter threshold (pixels) below which a local light downgrades to a Single-Page (Distant) VSM. Zero disables Single-Page downgrade.")]
        public ClampedFloatParameter virtualShadowMapDistantLightPixelThreshold = new(128f, 0f, 1024f);
        [Tooltip("Maximum number of cached Single-Page (Distant) local VSM faces refreshed per frame via Round-Robin. Zero disables periodic distant refresh.")]
        public ClampedIntParameter virtualShadowMapDistantLightRefreshBudget = new(8, 0, 64);
        [Tooltip("Maximum share of the local physical page pool usable by fine (Pass 2) local pages, protecting coarse/Single-Page slots and keeping directional clipmaps isolated.")]
        public ClampedFloatParameter virtualShadowMapLocalFinePageQuotaRatio = new(0.85f, 0.1f, 1.0f);
        [Tooltip("Maximum full multi-mip local VSM projection faces per frame (default 36 = up to 6 full 6-face Point lights or 36 Spot lights). Additional lights automatically downgrade to cached Single-Page (1-tap) VSMs.")]
        public ClampedIntParameter virtualShadowMapLocalFullFaceBudget = new(36, 6, 64);
        [Tooltip("Virtual shadow resolution per projection (default 16384 = 128x128 pages). 0 follows the light's CSM resolution; otherwise rounded up to a power of two (at least 512). Does not resize the physical page budget.")]
        public ClampedIntParameter virtualShadowMapResolution = new(16384, 0, 16384);
        [Tooltip("Maximum resident physical pages shared by the static and dynamic shadow layers (default 2048). Higher budgets retain more fine detail and use more GPU memory.")]
        public ClampedIntParameter virtualShadowMapPhysicalPageBudget = new(VirtualShadowMap.VirtualShadowMapPrototypeRuntime.DefaultPhysicalPageCount, 128, VirtualShadowMap.VirtualShadowMapPrototypeRuntime.MaxPhysicalPageCount);
        [Tooltip("UE Cache.InvalidateUseHZB: reject invalidation pages hidden by previous static shadow depth. Invalid history always invalidates conservatively.")]
        public BoolParameter virtualShadowMapCacheInvalidateUseHZB = new(true);
        [Tooltip("UE Cache.DeformableMeshesInvalidate: invalidate deformable casters every rendered frame, even without transform changes. Disabling this accepts stale deformation shadows.")]
        public BoolParameter virtualShadowMapCacheDeformableMeshesInvalidate = new(true);
        [Tooltip("UE Cache.FramesStaticThreshold: promote a primitive after more than this many frames without invalidation. Independent of its authoring Static flag.")]
        public MinIntParameter virtualShadowMapCacheFramesStaticThreshold = new(100, 0);
        // Retain serialized legacy fields; UE allocation never applies these quotas.
        [HideInInspector]
        public ClampedIntParameter virtualShadowMapPageUpdateBudget = new(0, 0, 1024);
        [HideInInspector]
        public ClampedIntParameter virtualShadowMapRasterVertexBudget = new(0, 0, 16777216);
        // Retain old metre-exponent / view-focus fields without reinterpreting saved assets.
        [HideInInspector] public ClampedIntParameter virtualShadowMapFirstLevel = new(2, -4, 12);
        [HideInInspector] public BoolParameter virtualShadowMapViewCoverage = new(false);
        [Tooltip("UE absolute first clipmap level (centimetres). Level 6 has a 1.28 m coverage radius and 2.56 m projection half-width.")]
        public ClampedIntParameter virtualShadowMapClipmapFirstLevel = new(6, -1, 22);
        [Tooltip("UE absolute last clipmap level, independent of Max Shadow Distance. Default 22; each additional level doubles the extent.")]
        public ClampedIntParameter virtualShadowMapClipmapLastLevel = new(22, -1, 22);
        [Tooltip("UE per-level Z half-range divided by coverage radius. Depth is retained until the camera crosses the 90 percent cache guard.")]
        public MinFloatParameter virtualShadowMapClipmapZRangeScale = new(1000, 1.2f);
        [HideInInspector, Tooltip("Legacy serialized value; UE distance selection and continuous texel dither replace this control.")]
        public BoolParameter virtualShadowMapScreenDensity = new(false);
        [Tooltip("UE pool-pressure LOD bias: target 85% capacity, fast reduction, recovery after 10 frames below the threshold, maximum +2 levels. Sampling keeps its desired level and falls back to resident parents.")]
        public BoolParameter virtualShadowMapPagePressure = new(true);
        [Tooltip("UE CullBackfacingPixels: skip receiver requests facing away from the directional light, with source-angle coverage and a minimum 0.1 dot-product tolerance.")]
        public BoolParameter virtualShadowMapCullBackfacingPixels = new(true);
        [HideInInspector, Tooltip("Legacy serialized value; UE distance selection and continuous texel dither replace this control.")]
        public ClampedFloatParameter virtualShadowMapTargetTexelPixels = new(1, 0.25f, 8);
        [Tooltip("UE distance-based clipmap LOD bias (default -2.0). -1 requests finer levels; +1 requests coarser levels. Includes 1:1 horizontal viewport/projection normalization; total bias is clamped to -2.0 with interior-UV coverage fallback. Does not change resident projection sizes.")]
        public ClampedFloatParameter virtualShadowMapResolutionLodBias = new(-2f, -4, 4);
        [Tooltip("UE raster-load budget in weighted visible HW/SW cluster counts. Vivid counts one HW meshlet per nonempty raster window, excluding overflow padding; SW is zero. Zero disables performance throttling.")]
        public MinFloatParameter virtualShadowMapThrottleLoadBudget = new(0, 0);
        [Tooltip("UE per-VSM load contribution history weight. Higher values change individual clipmap bias more slowly.")]
        public ClampedFloatParameter virtualShadowMapThrottleHistoryWeight = new(0.9f, 0, 1);
        [Tooltip("Maximum directional compute LOD bias. UE default is unlimited; the global +2 cap minus current pool-pressure bias still applies.")]
        public MinFloatParameter virtualShadowMapThrottleMaxBias = new(99999, 0);
        [Tooltip("When SMRT is disabled (hard shadow mode), filter directional VSM with 3x3 area-weighted receiver-plane PCF instead of a single point lookup.")]
        public BoolParameter virtualShadowMapPCF = new(false);
        [HideInInspector, Tooltip("Legacy serialized option; UE directional output uses SMRT or point visibility and scene temporal reconstruction.")]
        public BoolParameter virtualShadowMapStochasticFiltering = new(false);
        [Tooltip("Directional SMRT contact-hardening soft shadows (enabled by default). Uses sin(half Angular Diameter), as UE's directional SourceRadius; zero angle uses the UE point comparison. Uses UE-style fixed-step single-layer tracing and depth-history gap filling. Missing samples try coarser pages, then are skipped; thin or hidden occluders may be missed.")]
        public BoolParameter virtualShadowMapSMRT = new(true);
        [HideInInspector, Tooltip("Legacy value. UE STBN uses the frame index directly.")]
        public BoolParameter virtualShadowMapSMRTJointSampling = new(false);
        [Tooltip("When Screen Space Denoise is active without temporal AA (TAA/TSR/DLSS/FSR3/STP), accumulate a short depth/normal-validated temporal shadow history for SMRT.")]
        public BoolParameter virtualShadowMapSMRTTemporalDenoise = new(false);
        [Tooltip("Use current-frame wave votes to stop after one ray in uniformly lit regions or at least two rays in uniformly shadowed regions. Mixed waves keep the full budget. Invalid ray samples are skipped. Independent of temporal denoising; may change penumbra noise.")]
        public BoolParameter virtualShadowMapSMRTAdaptiveRays = new(true);
        [Tooltip("Maximum rays per shadow estimate. Adaptive Rays can stop uniformly lit/shadowed waves early; disabling it uses the full count.")]
        public ClampedIntParameter virtualShadowMapSMRTRayCount = new(7, 0, 16);
        [Tooltip("UE fixed-step count for the whole ray. Traces from far to near with squared spacing, plus one sample at the receiver (at most N+1 positions). Coarse fallback can probe multiple page tables at each position.")]
        public ClampedIntParameter virtualShadowMapSMRTSamplesPerRay = new(8, 1, 32);
        [Tooltip("UE r.Shadow.Virtual.SMRT.RayCountLocal: maximum SMRT rays per local light (default 4). Decoupled from directional ray count so multi-light scenes scale efficiently.")]
        public ClampedIntParameter virtualShadowMapSMRTRayCountLocal = new(4, 1, 16);
        [Tooltip("UE r.Shadow.Virtual.SMRT.SamplesPerRayLocal: fixed-step samples per local SMRT ray (default 4). Values 2 and 4 select statically unrolled GPU kernels.")]
        public ClampedIntParameter virtualShadowMapSMRTSamplesPerRayLocal = new(4, 0, 16);
        [HideInInspector, Tooltip("Legacy world-length value. Replaced by SMRT Ray Length Scale times view distance.")]
        public ClampedFloatParameter virtualShadowMapSMRTMaxRayLength = new(10, 0.1f, 100);
        [Tooltip("UE directional ray length = this scale times distance from the view origin.")]
        public MinFloatParameter virtualShadowMapSMRTRayLengthScale = new(1.5f, 0);
        [Tooltip("UE maximum depth-history extrapolation slope in centimetres per normalized ray time. Converted to metres for GPU projection. Zero selects the no-slope shader permutation.")]
        public MinFloatParameter virtualShadowMapSMRTExtrapolateMaxSlope = new(5, 0);
        [Tooltip("UE directional texel dither scale. Zero disables ray-origin dither.")]
        public MinFloatParameter virtualShadowMapSMRTTexelDitherScale = new(2, 0);
        [Tooltip("UE zero-based ray index at which all-hit waves may stop. First-ray all-miss exit is always allowed when adaptive rays are enabled.")]
        public ClampedIntParameter virtualShadowMapSMRTAdaptiveRayCount = new(1, 1, 16);
        [HideInInspector, Tooltip("Legacy serialized value; UE distance selection and continuous texel dither replace this control.")]
        public ClampedFloatParameter virtualShadowMapTransition = new(0.2f, 0f, 0.5f);
        [HideInInspector, Tooltip("Legacy serialized value; UE distance selection and continuous texel dither replace this control.")]
        public ClampedFloatParameter virtualShadowMapCoverageTransition = new(0.2f, 0f, 0.5f);
        public ClampedIntParameter cascadeCount = new(DefaultCascadeCount, 1, 4);
        public MinFloatParameter maxShadowDistance = new(DefaultMaxShadowDistance, 0.01f);
        public ClampedFloatParameter cascadeSplit1 = new(0.067f, 0f, 1f);
        public ClampedFloatParameter cascadeSplit2 = new(0.2f, 0f, 1f);
        public ClampedFloatParameter cascadeSplit3 = new(0.467f, 0f, 1f);
        public ClampedFloatParameter cascadeBorder1 = new(DefaultCascadeBorder, 0f, 1f);
        public ClampedFloatParameter cascadeBorder2 = new(DefaultCascadeBorder, 0f, 1f);
        public ClampedFloatParameter cascadeBorder3 = new(DefaultCascadeBorder, 0f, 1f);
        public ClampedFloatParameter cascadeBorder4 = new(DefaultCascadeBorder, 0f, 1f);
        public BoolParameter screenSpaceShadowDenoise = new(false);
        // Legacy serialized fields kept only to avoid breaking existing volume assets.
        [HideInInspector]
        public ClampedIntParameter shadowResolution = new(DefaultShadowResolution, MinShadowResolution, MaxShadowResolution);

        [HideInInspector]
        public ClampedFloatParameter depthBias = new(DefaultDepthBias, 0f, 10f);

        [HideInInspector]
        public ClampedFloatParameter normalBias = new(DefaultNormalBias, 0f, 10f);

        public Vector3 GetCascadeSplitRatios()
        {
            return new Vector3(
                cascadeSplit1.value,
                cascadeSplit2.value,
                cascadeSplit3.value);
        }

        public Vector4 GetCascadeBorderRatios()
        {
            int splitCount = cascadeCount.value;

            return new Vector4(
                InterCascadeToSqRangeBorder(cascadeBorder1.value, 0.0f, splitCount > 1 ? cascadeSplit1.value : 1.0f),
                InterCascadeToSqRangeBorder(cascadeBorder2.value, cascadeSplit1.value, splitCount > 2 ? cascadeSplit2.value : 1.0f),
                InterCascadeToSqRangeBorder(cascadeBorder3.value, cascadeSplit2.value, splitCount > 3 ? cascadeSplit3.value : 1.0f),
                InterCascadeToSqRangeBorder(cascadeBorder4.value, cascadeSplit3.value, 1.0f));
        }

        private static float InterCascadeToSqRangeBorder(float interCascadeBorder, float previousCascadeRelativeRange, float cascadeRelativeRange)
        {
            float rangeBorder = cascadeRelativeRange > 0.0f
                ? (cascadeRelativeRange - previousCascadeRelativeRange) * interCascadeBorder / cascadeRelativeRange
                : 0.0f;

            return 1.0f - (1.0f - rangeBorder) * (1.0f - rangeBorder);
        }

        public bool IsActive()
        {
            return active && enableCSM.value;
        }
    }
}
