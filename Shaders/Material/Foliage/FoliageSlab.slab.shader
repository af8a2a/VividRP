// @vivid-base "Packages/com.vivid.render-pipelines/Shaders/Material/Templates/SubstrateOpaque.slab.template"
// @vivid-wpo-padding _WindPrimaryAmplitude * 2.5 + _WindFlutterAmplitude + 0.04
//
// VividRP Two-Sided Foliage Material (.slab.shader, Dual-Target: Raster + GPUDriven VisibilityBuffer).
// Aligns with Unreal Engine 5 Two-Sided Foliage shading model via frozen Substrate ABI v1
// (VIVID_SUBSTRATE_FLAG_THIN_WALLED + VIVID_SUBSTRATE_FEATURE_SUBSURFACE):
//   - @vivid-vertex-begin..end:   Dual-frequency wind WPO (low-frequency canopy gust sway +
//                                 high-frequency leaf-tip flutter) with exact previous-frame WPO
//                                 (_LastTimeParameters.x) for ghost-free MotionVectors & TSR.
//   - @vivid-coverage-begin..end: Alpha-test coverage with mip-distance cutoff relaxation and
//                                 centered spatio-temporal IGN fringe dithering (temporally locked
//                                 in ShadowCaster for VSM/CSM stability).
//   - @vivid-surface-begin..end:  Albedo + macro world-space color variation, tangent normal +
//                                 canopy upward normal softening (reduces cross-card hard creases),
//                                 UV-footprint geometric specular anti-aliasing, ORM/Specular map
//                                 support, waxy cuticle grazing fuzz sheen, and UE 5 TwoSidedBxDF
//                                 backlit transmission payload.
Shader "VividRP/Material/Foliage/FoliageSlab"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [SubEnum(SurfaceOptions, Off (Double Sided), 0, Back, 2, Front, 1)] _Cull("Cull Mode", Float) = 0.0
        [SubToggle(SurfaceOptions, _)] _AlphaClip("Alpha Clipping", Float) = 1.0
        [Sub(SurfaceOptions)] _Cutoff("Alpha Cutoff", Range(0.01, 0.99)) = 0.5
        [Sub(SurfaceOptions)] _MipAlphaCoverageScale("Mip Alpha Coverage Preservation", Range(0.0, 1.0)) = 0.55
        [Sub(SurfaceOptions)] _EdgeDitherStrength("Alpha Edge Dither (TSR)", Range(0.0, 1.0)) = 0.20
        [SubToggle(SurfaceOptions, _)] _TemporalDither("Temporal IGN Jitter (TSR)", Float) = 1.0
        [SubToggle(SurfaceOptions, _)] _ReceiveShadows("Receive Shadows", Float) = 1.0
        [SubToggle(SurfaceOptions, _)] _ReceiveSSR("Receive SSR", Float) = 0.0
        [SubToggle(SurfaceOptions, _)] _ReceiveDecals("Receive Decals", Float) = 0.0

        [Main(FoliageSurface, _, on, off)] _FoliageSurface("Foliage Surface Inputs", Float) = 1
        [Tex(FoliageSurface)] _BaseMap("Base Map (RGB: Albedo, A: Opacity)", 2D) = "white" {}
        [Sub(FoliageSurface)] _BaseMap_ST("Base UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Sub(FoliageSurface)] _BaseColor("Base Color Tint", Color) = (1.0, 1.0, 1.0, 1.0)
        [SubToggle(FoliageSurface, _)] _UseVertexColorTint("Multiply VertexColor.RGB Tint", Float) = 0.0
        [Tex(FoliageSurface)] [Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        [Sub(FoliageSurface)] _BumpScale("Normal Scale", Range(0.0, 2.0)) = 1.0
        [SubToggle(FoliageSurface, _)] _UseSpecMap("Use ORM / Specular Map (G: Roughness)", Float) = 0.0
        [SubToggle(FoliageSurface, _)] _SpecMapHasAO("Specular Map Has AO in R", Float) = 0.0
        [Tex(FoliageSurface)] _SpecMap("ORM / Specular Map (R: AO, G: Roughness)", 2D) = "white" {}
        [Sub(FoliageSurface)] _Roughness("Roughness", Range(0.08, 1.0)) = 0.55
        [Sub(FoliageSurface)] _RoughnessScale("ORM Roughness Scale", Range(0.1, 2.0)) = 1.0
        [Sub(FoliageSurface)] _OcclusionStrength("Occlusion Strength", Range(0.0, 1.0)) = 0.65
        [Sub(FoliageSurface)] _SpecularIor("Cuticle Specular IOR", Range(1.1, 1.8)) = 1.45
        [Sub(FoliageSurface)] _SpecularAAStrength("Specular Anti-Aliasing", Range(0.0, 1.0)) = 0.50

        [Main(FoliageSubsurface, _, on, off)] _FoliageSubsurface("Two-Sided Transmission (UE5)", Float) = 1
        [Sub(FoliageSubsurface)] _SubsurfaceWeight("Transmission Weight", Range(0.0, 1.0)) = 0.75
        [Sub(FoliageSubsurface)] _SubsurfaceColor("Chlorophyll Transmission Tint", Color) = (0.78, 0.96, 0.24, 1.0)
        [Sub(FoliageSubsurface)] _SubsurfaceColorBlend("Tint Blend", Range(0.0, 1.0)) = 0.85
        [Sub(FoliageSubsurface)] _SubsurfaceTransmission("Shadow Scatter Floor", Range(0.0, 1.0)) = 0.35
        [Tex(FoliageSubsurface)] _ThicknessMap("Thickness / Transmission Mask (R)", 2D) = "white" {}

        [Main(FoliageShaping, _, on, off)] _FoliageShaping("Canopy Shading & Variation", Float) = 1
        [Sub(FoliageShaping)] _CanopyNormalBlend("Canopy Upward Normal Blend", Range(0.0, 1.0)) = 0.22
        [Sub(FoliageShaping)] _FuzzWeight("Waxy Cuticle Fuzz Sheen", Range(0.0, 1.0)) = 0.12
        [Sub(FoliageShaping)] _FuzzRoughness("Cuticle Fuzz Roughness", Range(0.15, 1.0)) = 0.62
        [Sub(FoliageShaping)] _FuzzColor("Cuticle Fuzz Color", Color) = (0.72, 0.82, 0.56, 1.0)
        [Sub(FoliageShaping)] _ColorVariationStrength("World Color Variation", Range(0.0, 0.5)) = 0.12
        [Sub(FoliageShaping)] _ColorVariationScale("World Variation Scale (1/m)", Range(0.05, 5.0)) = 0.65

        [Main(FoliageWind, _, on, off)] _FoliageWind("Dual-Frequency Wind WPO", Float) = 1
        [Sub(FoliageWind)] _WorldWindInfluence("World Wind Influence (VividWindSystem)", Range(0.0, 2.0)) = 1.0
        [Sub(FoliageWind)] _WindDirection("Wind Direction (XZ)", Vector) = (1.0, 0.0, 0.35, 0.0)
        [Sub(FoliageWind)] _WindStrength("Wind Strength", Range(0.0, 2.0)) = 0.35
        [Sub(FoliageWind)] _WindPrimaryAmplitude("Primary Sway Amplitude (m)", Range(0.0, 0.25)) = 0.020
        [Sub(FoliageWind)] _WindPrimaryFrequency("Primary Sway Frequency", Range(0.1, 6.0)) = 1.15
        [Sub(FoliageWind)] _WindPrimaryWaveScale("Primary Gust Scale (1/m)", Range(0.05, 4.0)) = 0.45
        [Sub(FoliageWind)] _GustVariation("Crosswind Gust Variation", Range(0.0, 1.0)) = 0
        [Sub(FoliageWind)] _WindFlutterAmplitude("Leaf Flutter Amplitude (m)", Range(0.0, 0.08)) = 0.007
        [Sub(FoliageWind)] _WindFlutterFrequency("Leaf Flutter Frequency", Range(0.5, 16.0)) = 4.8
        [Sub(FoliageWind)] _WindFlutterSpatialScale("Leaf Flutter Scale (1/m)", Range(0.5, 16.0)) = 5.5
        [Sub(FoliageWind)] _WindHeightAttenuation("Base Anchor Height (m)", Range(0.0, 2.0)) = 0.25
        [Sub(FoliageWind)] _WpoDisableDistance("WPO Disable Distance (m, 0=Off)", Float) = 0.0
        [SubToggle(FoliageWind, _)] _PerInstanceWindSampling("Per-Instance Wind Field Sampling", Float) = 1.0
        [Sub(FoliageWind)] _WindClipmapDetailDistance("3D Wind Clipmap Distance (m, 0=Always)", Float) = 35.0
        [SubToggle(FoliageWind, _)] _UseVertexColorWindMask("Use VertexColor.R Wind Mask", Float) = 0.0

        [HideInInspector] _MainTex("MainTex Alias", 2D) = "white" {}
        [HideInInspector] _Color("Color Alias", Color) = (1.0, 1.0, 1.0, 1.0)
    }

    SubShader
    {
        // @vivid-use-base-subshader

        HLSLINCLUDE
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSlabIdeContract.hlsl"

        CBUFFER_START(UnityPerMaterial)
    // @vivid-cbuffer-begin
    float _AlphaClip;
    float _Cutoff;
    float _MipAlphaCoverageScale;
    float _EdgeDitherStrength;
    float _TemporalDither;
    float _ReceiveShadows;
    float _ReceiveSSR;
    float _ReceiveDecals;
    float4 _BaseMap_ST;
    float4 _BaseColor;
    float _UseVertexColorTint;
    float _BumpScale;
    float _UseSpecMap;
    float _SpecMapHasAO;
    float _Roughness;
    float _RoughnessScale;
    float _OcclusionStrength;
    float _SpecularIor;
    float _SpecularAAStrength;
    float _SubsurfaceWeight;
    float4 _SubsurfaceColor;
    float _SubsurfaceColorBlend;
    float _SubsurfaceTransmission;
    float _CanopyNormalBlend;
    float _FuzzWeight;
    float _FuzzRoughness;
    float4 _FuzzColor;
    float _ColorVariationStrength;
    float _ColorVariationScale;
    float _WorldWindInfluence;
    float4 _WindDirection;
    float _WindStrength;
    float _WindPrimaryAmplitude;
    float _WindPrimaryFrequency;
    float _WindPrimaryWaveScale;
    float _GustVariation;
    float _WindFlutterAmplitude;
    float _WindFlutterFrequency;
    float _WindFlutterSpatialScale;
    float _WindHeightAttenuation;
    float _WpoDisableDistance;
    float _PerInstanceWindSampling;
    float _WindClipmapDetailDistance;
    float _UseVertexColorWindMask;
    // @vivid-cbuffer-end
        CBUFFER_END

    // @vivid-textures-begin
    TEXTURE2D(_BaseMap);
    SAMPLER(sampler_BaseMap);
    TEXTURE2D(_BumpMap);
    SAMPLER(sampler_BumpMap);
    TEXTURE2D(_SpecMap);
    SAMPLER(sampler_SpecMap);
    TEXTURE2D(_ThicknessMap);
    SAMPLER(sampler_ThicknessMap);
    // @vivid-textures-end

    // @vivid-vertex-begin
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Wind/VividWindSampling.hlsl"
    #define VIVID_SLAB_HAS_VERTEX_OFFSET 1
    #define VIVID_SLAB_HAS_PREV_VERTEX_OFFSET 1

    float3 VividSampleFoliageWorldWindWS(const VividSlabVertexContext ctx)
    {
        const bool perInstance = VIVID_SLAB_PARAM(ctx, _PerInstanceWindSampling) > 0.5f;
        const float3 samplePosWS = perInstance ? ctx.instancePositionWS : ctx.positionWS;
        const float detailDist = max(VIVID_SLAB_PARAM(ctx, _WindClipmapDetailDistance), 0.0f);
        if (detailDist <= 0.0f)
            return VividSampleWindVelocityWS(samplePosWS);

        const float3 refCamPosWS = _VividWpoDisableCameraPos.w > 0.5f
            ? _VividWpoDisableCameraPos.xyz
            : _WorldSpaceCameraPos;
        const float dist = length(samplePosWS - refCamPosWS);
        if (dist >= detailDist)
            return VividEvaluateGlobalWindWS(samplePosWS);

        const float fadeStart = detailDist * 0.85f;
        if (dist <= fadeStart)
            return VividSampleWindVelocityWS(samplePosWS);

        const float t = saturate((dist - fadeStart) / max(detailDist - fadeStart, 1e-4f));
        const float blend = t * t * (3.0f - 2.0f * t);
        return lerp(
            VividSampleWindVelocityWS(samplePosWS),
            VividEvaluateGlobalWindWS(samplePosWS),
            blend);
    }

    float3 VividEvaluateFoliageWindOffset(const VividSlabVertexContext ctx, float timeSeconds, bool usePrevFrame)
    {
        float windStrength = max(VIVID_SLAB_PARAM(ctx, _WindStrength), 0.0f);
        float worldWindInfluence = max(VIVID_SLAB_PARAM(ctx, _WorldWindInfluence), 0.0f);
        float primaryAmp = max(VIVID_SLAB_PARAM(ctx, _WindPrimaryAmplitude), 0.0f);
        float flutterAmp = max(VIVID_SLAB_PARAM(ctx, _WindFlutterAmplitude), 0.0f);
        if ((windStrength <= 1e-4f && worldWindInfluence <= 1e-4f) || (primaryAmp <= 1e-5f && flutterAmp <= 1e-5f))
            return 0.0f.xxx;

        float wpoFade = usePrevFrame
            ? VividComputePrevWpoDistanceFade(ctx.instancePositionWS, VIVID_SLAB_PARAM(ctx, _WpoDisableDistance))
            : VividComputeWpoDistanceFade(ctx.instancePositionWS, VIVID_SLAB_PARAM(ctx, _WpoDisableDistance));
        if (VIVID_SLAB_PARAM(ctx, _UseVertexColorWindMask) > 0.5f)
            wpoFade *= saturate(ctx.vertexColor.r);
        if (wpoFade <= 1e-4f)
            return 0.0f.xxx;

        // Sample unified scene-wide VividWindSystem (per-instance wave-uniform + distance-gated 3D Clipmap -> L0 Analytic)
        float3 worldWindVel = worldWindInfluence > 1e-4f
            ? VividSampleFoliageWorldWindWS(ctx)
            : 0.0f.xxx;
        float worldWindSpeed = length(worldWindVel);
        bool hasWorldWind = worldWindInfluence > 1e-4f && worldWindSpeed > 1e-4f;

        float3 rawWindDir = VIVID_SLAB_PARAM(ctx, _WindDirection).xyz;
        float2 windXZ = rawWindDir.xz;
        float windLenSq = dot(windXZ, windXZ);
        float3 windDir = windLenSq > 1e-6f
            ? float3(windXZ.x, 0.0f, windXZ.y) * rsqrt(windLenSq)
            : float3(1.0f, 0.0f, 0.0f);

        float2 prevailingWind = windDir.xz;
        if (hasWorldWind)
        {
            float2 wwXZ = worldWindVel.xz;
            float wwLenSq = dot(wwXZ, wwXZ);
            if (wwLenSq > 1e-6f)
            {
                float3 wwDir = float3(wwXZ.x, 0.0f, wwXZ.y) * rsqrt(wwLenSq);
                float dirBlend = saturate(worldWindSpeed * 0.25f * worldWindInfluence);
                windDir = SafeNormalize(lerp(windDir, wwDir, dirBlend));
            }
        }
        float3 windRight = float3(-windDir.z, 0.0f, windDir.x);

        // Softly anchor plant roots near local Y == 0 while preserving sway on hanging/centered foliage.
        float anchorHeight = max(VIVID_SLAB_PARAM(ctx, _WindHeightAttenuation), 0.0f);
        float heightRatio = anchorHeight > 1e-4f ? saturate(abs(ctx.positionOS.y) / anchorHeight) : 1.0f;
        float heightWeight = lerp(0.15f, 1.0f, heightRatio * heightRatio);

        float worldSpeedFactor = hasWorldWind
            ? (1.0f - exp(-worldWindSpeed * 0.14f * worldWindInfluence))
            : 0.0f;
        float effectiveStrength = windStrength + worldSpeedFactor * 1.25f;
        if (effectiveStrength <= 1e-4f)
            return 0.0f.xxx;

        // Soft-saturated steady 3D bend along local VividWindSystem vector (responds to GlobalWind + LocalWindZones + SDF wake)
        float3 worldBendOffset = 0.0f.xxx;
        if (hasWorldWind)
        {
            float3 windUnit3D = worldWindVel / worldWindSpeed;
            float bendMag = primaryAmp * 1.35f * worldSpeedFactor * heightWeight;
            worldBendOffset = windUnit3D * bendMag;
        }

        // 1. Low-frequency traveling canopy gust sway
        float primaryFreq = max(VIVID_SLAB_PARAM(ctx, _WindPrimaryFrequency), 0.05f);
        float primaryWaveScale = max(VIVID_SLAB_PARAM(ctx, _WindPrimaryWaveScale), 0.01f);
        float gustPhase = timeSeconds * primaryFreq - dot(ctx.positionWS.xz, windDir.xz) * primaryWaveScale;
        float variation = saturate(VIVID_SLAB_PARAM(ctx, _GustVariation));
        if (variation > 0.0f)
        {
            // Transport the gust on the stable prevailing axis. Local deflection still
            // steers the bend without making the phase jump when the wind field changes.
            float along = dot(ctx.positionWS.xz, prevailingWind);
            float across = dot(ctx.positionWS.xz, float2(-prevailingWind.y, prevailingWind.x));
            float front = sin(across * 0.39f - along * 0.12f + timeSeconds * 0.43f);
            float pulse = sin(timeSeconds * 0.72f - along * 0.19f + front);
            float travel = timeSeconds * primaryFreq - along * primaryWaveScale;
            gustPhase = lerp(gustPhase, travel + front * 1.28f + ctx.positionWS.y * 0.17f, variation);
            effectiveStrength *= lerp(1.0f, 0.75f + 0.25f * pulse + 0.19f * worldSpeedFactor, variation);
            wpoFade *= lerp(1.0f, smoothstep(0.0f, 0.44f, heightRatio), variation);
        }
        float gustMain = sin(gustPhase) * 0.65f + sin(gustPhase * 1.73f + 1.1f) * 0.35f;
        float gustCross = sin(gustPhase * 0.87f + 2.3f) * 0.25f;
        float3 primaryOffset = (windDir * gustMain + windRight * gustCross + float3(0.0f, -abs(gustMain) * 0.15f, 0.0f))
            * (primaryAmp * heightWeight);

        // 2. High-frequency per-leaf tip flutter
        float flutterFreq = max(VIVID_SLAB_PARAM(ctx, _WindFlutterFrequency), 0.1f);
        float flutterSpatialScale = max(VIVID_SLAB_PARAM(ctx, _WindFlutterSpatialScale), 0.1f);
        float leafPhase = dot(ctx.positionWS, float3(1.13f, 2.37f, 1.71f)) * flutterSpatialScale;
        float flutterPhase = timeSeconds * flutterFreq + leafPhase;
        float flutterWave = sin(flutterPhase) * 0.60f + cos(flutterPhase * 2.17f + 0.7f) * 0.40f;
        float3 flutterDir = SafeNormalize(ctx.normalWS + windRight * 0.35f + float3(0.0f, 0.25f, 0.0f));
        float3 flutterOffset = flutterDir * (flutterWave * flutterAmp * (0.40f + 0.60f * heightWeight));

        return ((primaryOffset + flutterOffset) * effectiveStrength + worldBendOffset) * wpoFade;
    }

    float3 VividSlabEvaluateVertexOffset(const VividSlabVertexContext ctx)
    {
        return VividEvaluateFoliageWindOffset(ctx, _TimeParameters.x, false);
    }

    float3 VividSlabEvaluatePreviousVertexOffset(const VividSlabVertexContext ctx)
    {
        #if defined(VIVID_SLAB_TARGET_RASTER)
            return VividEvaluateFoliageWindOffset(ctx, _LastTimeParameters.x, true);
        #else
            return VividSlabEvaluateVertexOffset(ctx);
        #endif
    }
    // @vivid-vertex-end

    // @vivid-coverage-begin
    #define VIVID_SLAB_HAS_CUSTOM_COVERAGE 1
    // VividPreDepth, ShadowCaster, and VisibilityRaster evaluate coverage + clip(alpha - cutoff),
    // while VividGBuffer and MotionVectors reuse PreDepth via ZWrite Off + ZTest Equal + [earlydepthstencil]
    // (avoids redundant alpha sampling and prevents D3D12 early-Z depth writes before clip() in MotionVectors).
    #define VIVID_SLAB_GBUFFER_PREDEPTH_EARLY_Z 1

    float VividFoliageInterleavedGradientNoise(float2 pixelCoord, float2 jitterXY, bool temporalEnabled)
    {
        float2 temporalShift = temporalEnabled
            ? (jitterXY * float2(173.0f, 251.0f))
            : 0.0f.xx;
        float2 coord = floor(pixelCoord) + temporalShift;
        return frac(52.9829189f * frac(dot(coord, float2(0.06711056f, 0.00583715f))));
    }

    void VividSlabEvaluateCoverage(
        const VividSlabEvalContext ctx,
        out float alpha,
        out float cutoff)
    {
        if (VIVID_SLAB_PARAM(ctx, _AlphaClip) < 0.5f)
        {
            alpha = 1.0f;
            cutoff = 0.0f;
            return;
        }

        float4 baseMapST = VIVID_SLAB_PARAM(ctx, _BaseMap_ST);
        float2 uv = ctx.uv0 * baseMapST.xy + baseMapST.zw;
        float2 ddxUv = ctx.uv0Ddx * baseMapST.xy;
        float2 ddyUv = ctx.uv0Ddy * baseMapST.xy;
        alpha = VIVID_SLAB_SAMPLE_TEX2D_GRAD(ctx, _BaseMap, uv, ddxUv, ddyUv).a;

        float baseCutoff = clamp(VIVID_SLAB_PARAM(ctx, _Cutoff), 0.01f, 0.99f);
        float mipCoverageScale = saturate(VIVID_SLAB_PARAM(ctx, _MipAlphaCoverageScale));

        // Preserve foliage canopy coverage across mip levels (inspired by UE bPreserveArea):
        // relax alpha cutoff slightly as UV footprint grows at distance so canopies do not thin out.
        float uvFootprint = sqrt(max(dot(ddxUv, ddxUv), dot(ddyUv, ddyUv)));
        float approxMip = max(0.0f, log2(max(uvFootprint * 1024.0f, 1.0f)));
        float mipRelax = min(mipCoverageScale * approxMip * 0.065f, 0.55f);
        float effectiveCutoff = max(0.05f, baseCutoff * (1.0f - mipRelax));

        // Centered spatio-temporal IGN dithering across the semi-transparent alpha fringe for soft TSR edges.
        // Temporally locked in ShadowCaster so VSM/CSM pages stay camera-independent and flicker-free.
        float edgeDither = saturate(VIVID_SLAB_PARAM(ctx, _EdgeDitherStrength));
        if (edgeDither > 1e-4f)
        {
            #if defined(VIVIDRP_SHADERPASS_SHADOW_CASTER)
                bool useTemporalDither = false;
            #else
                bool useTemporalDither = VIVID_SLAB_PARAM(ctx, _TemporalDither) > 0.5f;
            #endif
            float ign = VividFoliageInterleavedGradientNoise(ctx.positionCS.xy, _JitterParams.xy, useTemporalDither);
            float halfBand = edgeDither * 0.35f;
            cutoff = clamp(effectiveCutoff + (ign - 0.5f) * (2.0f * halfBand), 0.02f, 0.98f);
        }
        else
        {
            cutoff = effectiveCutoff;
        }
    }
    // @vivid-coverage-end

    // @vivid-surface-begin
    #define VIVID_SLAB_HAS_CUSTOM_POST_SURFACE 1
    #define VIVID_SLAB_THIN_WALLED_TRANSMISSION 1

    float VividFoliageHash31(float3 p)
    {
        p = frac(p * float3(0.1031f, 0.1030f, 0.0973f));
        p += dot(p, p.yxz + 33.33f);
        return frac((p.x + p.y) * p.z);
    }

    float VividFoliageValueNoise3D(float3 p)
    {
        float3 i = floor(p);
        float3 f = frac(p);
        f = f * f * (3.0f - 2.0f * f);

        float n000 = VividFoliageHash31(i + float3(0.0f, 0.0f, 0.0f));
        float n100 = VividFoliageHash31(i + float3(1.0f, 0.0f, 0.0f));
        float n010 = VividFoliageHash31(i + float3(0.0f, 1.0f, 0.0f));
        float n110 = VividFoliageHash31(i + float3(1.0f, 1.0f, 0.0f));
        float n001 = VividFoliageHash31(i + float3(0.0f, 0.0f, 1.0f));
        float n101 = VividFoliageHash31(i + float3(1.0f, 0.0f, 1.0f));
        float n011 = VividFoliageHash31(i + float3(0.0f, 1.0f, 1.0f));
        float n111 = VividFoliageHash31(i + float3(1.0f, 1.0f, 1.0f));

        float nx00 = lerp(n000, n100, f.x);
        float nx10 = lerp(n010, n110, f.x);
        float nx01 = lerp(n001, n101, f.x);
        float nx11 = lerp(n011, n111, f.x);
        return lerp(lerp(nx00, nx10, f.y), lerp(nx01, nx11, f.y), f.z);
    }

    void VividSlabPostEvaluateSurface(
        const VividSlabEvalContext ctx,
        inout VividOpenPBRV2Inputs v2,
        inout float ambientOcclusion)
    {
        float4 baseMapST = VIVID_SLAB_PARAM(ctx, _BaseMap_ST);
        float2 uv = ctx.uv0 * baseMapST.xy + baseMapST.zw;

        VIVID_SLAB_TEX_CACHE_DECL(vtSampleCache);
        float4 baseSample = VIVID_SLAB_SAMPLE_TEX2D_CACHED(ctx, vtSampleCache, _BaseMap, uv);
        float4 packedNormal = VIVID_SLAB_SAMPLE_TEX2D_CACHED(ctx, vtSampleCache, _BumpMap, uv);
        float3 baseTint = saturate(VIVID_SLAB_PARAM(ctx, _BaseColor).rgb);
        float bumpScale = clamp(VIVID_SLAB_PARAM(ctx, _BumpScale), 0.0f, 2.0f);
        bool useSpecMap = VIVID_SLAB_PARAM(ctx, _UseSpecMap) > 0.5f;
        bool specMapHasAO = VIVID_SLAB_PARAM(ctx, _SpecMapHasAO) > 0.5f;
        float baseRoughness = clamp(VIVID_SLAB_PARAM(ctx, _Roughness), 0.08f, 1.0f);
        float roughnessScale = clamp(VIVID_SLAB_PARAM(ctx, _RoughnessScale), 0.1f, 2.0f);
        float occlusionStrength = saturate(VIVID_SLAB_PARAM(ctx, _OcclusionStrength));
        float specularIor = clamp(VIVID_SLAB_PARAM(ctx, _SpecularIor), 1.1f, 1.8f);
        float specAAStrength = saturate(VIVID_SLAB_PARAM(ctx, _SpecularAAStrength));

        float sssWeight = saturate(VIVID_SLAB_PARAM(ctx, _SubsurfaceWeight));
        float3 sssTint = saturate(VIVID_SLAB_PARAM(ctx, _SubsurfaceColor).rgb);
        float sssColorBlend = saturate(VIVID_SLAB_PARAM(ctx, _SubsurfaceColorBlend));
        float sssTrans = saturate(VIVID_SLAB_PARAM(ctx, _SubsurfaceTransmission));

        float canopyNormalBlend = saturate(VIVID_SLAB_PARAM(ctx, _CanopyNormalBlend));
        float fuzzWeight = saturate(VIVID_SLAB_PARAM(ctx, _FuzzWeight));
        float fuzzRoughness = clamp(VIVID_SLAB_PARAM(ctx, _FuzzRoughness), 0.15f, 1.0f);
        float3 fuzzColor = saturate(VIVID_SLAB_PARAM(ctx, _FuzzColor).rgb);
        float colorVarStrength = saturate(VIVID_SLAB_PARAM(ctx, _ColorVariationStrength));
        float colorVarScale = max(VIVID_SLAB_PARAM(ctx, _ColorVariationScale), 0.05f);

        float3 leafAlbedo = saturate(baseSample.rgb * baseTint);
        if (VIVID_SLAB_PARAM(ctx, _UseVertexColorTint) > 0.5f)
            leafAlbedo = saturate(leafAlbedo * saturate(ctx.vertexColor.rgb));

        // Subtle macro world-space hue/value variation to break up repeated foliage cards.
        float variationSigned = 0.0f;
        if (colorVarStrength > 1e-4f)
        {
            float nMacro = VividFoliageValueNoise3D(ctx.positionWS * colorVarScale);
            float nMid = VividFoliageValueNoise3D(ctx.positionWS * (colorVarScale * 2.3f) + 7.13f);
            variationSigned = (nMacro * 0.7f + nMid * 0.3f) * 2.0f - 1.0f;
            float3 warmShift = float3(1.0f + variationSigned * colorVarStrength * 0.65f,
                                      1.0f + variationSigned * colorVarStrength * 0.35f,
                                      1.0f - variationSigned * colorVarStrength * 0.45f);
            leafAlbedo = saturate(leafAlbedo * warmShift);
        }

        // Tangent-space normal evaluation with canopy upward softening and view-hemisphere guard.
        float3 geomN = SafeNormalize(ctx.geometryNormalWS);
        float3 tangentProj = ctx.geometryTangentWS.xyz - geomN * dot(ctx.geometryTangentWS.xyz, geomN);
        float tangentLenSq = dot(tangentProj, tangentProj);
        float tangentSign = ctx.geometryTangentWS.w < 0.0f ? -1.0f : 1.0f;
        float3 T = tangentLenSq > 1e-8f ? tangentProj * rsqrt(tangentLenSq) : float3(1.0f, 0.0f, 0.0f);
        float3 B = cross(geomN, T) * tangentSign;

        float3 normalTS = UnpackNormalScale(packedNormal, bumpScale);
        float3 worldN = SafeNormalize(T * normalTS.x + B * normalTS.y + geomN * normalTS.z);

        // Soften harsh cross-card fold discontinuities on upper-facing leaves without dragging
        // horizontal or downward-facing underside leaves toward +Y (which triggers backlit grazing washout).
        if (canopyNormalBlend > 1e-4f)
        {
            float upwardMask = saturate(geomN.y * 0.85f + 0.15f);
            float3 canopyN = SafeNormalize(geomN + float3(0.0f, 0.75f * upwardMask, 0.0f));
            worldN = SafeNormalize(lerp(worldN, canopyN, canopyNormalBlend * upwardMask));
        }

        // Guard grazing view angles so normal-map / canopy tilt never drops OpenPBR V2 lighting to black
        // or pins underside leaves to an extreme ~87 deg Schlick Fresnel mirror spike.
        float3 viewDirWS = SafeNormalize(_WorldSpaceCameraPos - ctx.positionWS);
        float rawNdotV = dot(worldN, viewDirWS);
        if (rawNdotV < 0.18f)
            worldN = SafeNormalize(worldN + viewDirWS * (0.18f - rawNdotV));

        // Optional ORM / Specular map (Bistro format: G = Roughness, optional R = AO).
        float effectiveRoughness = baseRoughness;
        if (useSpecMap)
        {
            float4 orm = VIVID_SLAB_SAMPLE_TEX2D_CACHED(ctx, vtSampleCache, _SpecMap, uv);
            if (specMapHasAO)
                ambientOcclusion *= lerp(1.0f, saturate(orm.r), occlusionStrength);
            effectiveRoughness = clamp(orm.g * roughnessScale, 0.12f, 0.98f);
        }

        // Dual-target geometric Specular AA (works identically in Raster and GPUDriven Compute):
        // increase effective roughness proportional to UV footprint and normal-map tilt variance.
        if (specAAStrength > 1e-4f)
        {
            float2 ddxUv = ctx.uv0Ddx * baseMapST.xy;
            float2 ddyUv = ctx.uv0Ddy * baseMapST.xy;
            float uvFootprint = sqrt(max(dot(ddxUv, ddxUv), dot(ddyUv, ddyUv)));
            float normalTilt = saturate(1.0f - saturate(normalTS.z));
            float variance = saturate(uvFootprint * 24.0f) * (0.18f + 0.55f * normalTilt) * specAAStrength;
            effectiveRoughness = clamp(sqrt(saturate(effectiveRoughness * effectiveRoughness + variance)), 0.12f, 0.98f);
        }

        float thicknessMask = saturate(VIVID_SLAB_SAMPLE_TEX2D_CACHED(ctx, vtSampleCache, _ThicknessMap, uv).r);

        // Botanical abaxial (leaf underside) & grazing-angle foliage micro-roughness guard:
        // real leaf undersides (spongy stomata) are matte rather than waxy, and foliage cards at
        // grazing view angles exhibit dense micro-shadowing instead of smooth white Fresnel mirrors.
        float grazingMask = saturate((0.45f - rawNdotV) / 0.35f);
        float abaxialMask = saturate((0.15f - geomN.y) * 1.6f);
        float lookingUpMask = saturate((-viewDirWS.y) * 2.4f + 0.15f);
        float matteMask = saturate(max(abaxialMask * lookingUpMask, grazingMask * (0.45f + 0.55f * lookingUpMask)));
        effectiveRoughness = lerp(effectiveRoughness, max(effectiveRoughness, 0.90f), matteMask * 0.92f);

        // OpenPBR V2 Core (leaf diffuse + waxy cuticle specular)
        v2.core.baseWeight = 1.0f;
        v2.core.baseColor = leafAlbedo;
        v2.core.baseDiffuseRoughness = 0.35f;
        v2.core.baseMetalness = 0.0f;
        v2.core.specularWeight = lerp(1.0f, 0.15f, matteMask);
        v2.core.specularColor = 1.0f.xxx;
        v2.core.specularRoughness = effectiveRoughness;
        v2.core.specularIor = specularIor;
        v2.core.normalWS = worldN;

        v2.coatWeight = 0.0f;
        v2.coatNormalWS = worldN;
        v2.hasIndependentCoatNormal = 0u;

        // Subtle waxy cuticle / velvet fuzz sheen at grazing leaf edges
        v2.fuzzWeight = fuzzWeight * lerp(1.0f, 0.12f, matteMask);
        v2.fuzzColor = saturate(lerp(fuzzColor, leafAlbedo, 0.35f));
        v2.fuzzRoughness = fuzzRoughness;

        // UE 5 Two-Sided Foliage subsurface transmission payload (THIN_WALLED + SUBSURFACE).
        // Multiply by leafAlbedo to preserve leaf venation, petal hues, and energy conservation.
        float effectiveSssWeight = saturate(sssWeight * thicknessMask);
        float3 modulatedSssColor = saturate(leafAlbedo * lerp(1.0f.xxx, sssTint, sssColorBlend));
        v2.subsurfaceWeight = effectiveSssWeight;
        v2.subsurfaceColor = modulatedSssColor;
        v2.subsurfaceMfpMeters = 0.002f.xxx;
        v2.subsurfaceTransmissionScale = sssTrans;
    }
    // @vivid-surface-end
        ENDHLSL
    }

    CustomEditor "VividRP.Editor.FoliageShaderGUI"

    FallBack Off
}
