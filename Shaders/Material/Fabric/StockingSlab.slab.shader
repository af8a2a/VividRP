// @vivid-base "Packages/com.vivid.render-pipelines/Shaders/Material/Templates/SubstrateOpaque.slab.template"
//
// VividRP Physically-Based Sheer Stockings / Tights over Skin (.slab.shader, Phase 1).
// - Combines underlying human skin (with Burley Normalized Diffusion inline MFP SSS) and a
//   view-dependent Beer-Lambert Denier sheer nylon/silk fiber layer on a single opaque mesh.
// - Zero transparent sorting artifacts, zero double-mesh interpenetration, full VSM shadows,
//   Lumen GI, and automatic dual-target compilation (Raster GBuffer + GPUDriven ComputeShader).
// - Supports Denier (5D..120D), stretch-to-sheer, anisotropic nylon/silk highlight, grazing
//   micro-filament fuzz sheen, derivative-antialiased procedural micro-knit, and lace/seam patterns.
Shader "VividRP/Material/Fabric/StockingSlab"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [SubEnum(SurfaceOptions, Back, 2, Front, 1, Off (Double Sided), 0)] _Cull("Cull", Float) = 2.0
        [SubToggle(SurfaceOptions, _)] _ReceiveShadows("Receive Shadows", Float) = 1.0
        [SubToggle(SurfaceOptions, _)] _ReceiveSSR("Receive SSR", Float) = 0.0
        [SubToggle(SurfaceOptions, _)] _ReceiveDecals("Receive Decals", Float) = 1.0

        [Main(StockingLayer, _, on, off)] _StockingLayer("Stocking Fiber Layer (Denier & Sheen)", Float) = 1
        [SubEnum(StockingLayer, GGX, 0, Microcylinder, 1)] _ClothClosure("Fiber Reflection", Float) = 0
        [Sub(StockingLayer)] _Denier("Denier (5D Sheer - 80D Opaque)", Range(5.0, 120.0)) = 40.0
        [Sub(StockingLayer)] _DensityScale("Fiber Density Scale", Range(0.25, 2.5)) = 1.0
        [Sub(StockingLayer)] _RimThicknessPower("Grazing Thickening Power", Range(0.5, 4.0)) = 1.0
        [Sub(StockingLayer)] _StretchFactor("Fabric Stretch (Sheerer)", Range(0.0, 1.0)) = 0.0
        [Sub(StockingLayer)] _StockingColor("Stocking Dye Color", Color) = (0.025, 0.025, 0.030, 1.0)
        [Sub(StockingLayer)] _SheenColor("Silk / Nylon Sheen Tint", Color) = (0.48, 0.50, 0.56, 1.0)
        [Sub(StockingLayer)] _Smoothness("Fiber Smoothness", Range(0.0, 1.0)) = 0.64
        [Sub(StockingLayer)] _SilkSpecularBoost("Nylon Specular Boost", Range(0.0, 1.0)) = 0.68
        [Sub(StockingLayer)] _OilGloss("Oil Gloss Finish", Range(0.0, 1.0)) = 0.0
        [Sub(StockingLayer)] _Anisotropy("Knit Anisotropy", Range(-1.0, 1.0)) = 0.68
        [Sub(StockingLayer)] _AnisotropyRotation("Anisotropy Rotation (Rad)", Range(0.0, 6.2831853)) = 0.0
        [Sub(StockingLayer)] _FuzzWeight("Grazing Fuzz Rim Weight", Range(0.0, 1.0)) = 0.42
        [Sub(StockingLayer)] _FuzzRoughness("Grazing Fuzz Roughness", Range(0.12, 1.0)) = 0.45

        [Main(Microcylinder, _, off, off)] _Microcylinder("Microcylinder Cloth", Float) = 0
        [Sub(Microcylinder)] _ThreadIor("Thread IOR", Range(1.01, 2.5)) = 1.539
        [Sub(Microcylinder)] _ThreadShareU("U Share of Covered Area", Range(0, 1)) = 0.9
        [Sub(Microcylinder)] _ThreadCorrelation("Masking Width (Degrees)", Range(15, 25)) = 20
        [Sub(Microcylinder)] _ThreadU("U (Surface Deg, Volume Deg, Kd, Bend Deg)", Vector) = (2.5, 5, 0.1, 0)
        [Sub(Microcylinder)] _ThreadUMaxWidth("U Surface at High Curvature (Deg, 0 = Off)", Range(0, 3.75)) = 0
        [Sub(Microcylinder)] _ThreadUCurveStart("Start Curvature (1/m)", Range(0, 15)) = 5
        [Sub(Microcylinder)] _ThreadUCurveFull("Full Curvature (1/m)", Range(0, 30)) = 18
        [Sub(Microcylinder)] _ThreadUHaloWidth("U Halo Surface Width (Deg)", Range(1, 24)) = 5
        [Sub(Microcylinder)] _ThreadUHaloWeight("U Halo Area Fraction (0 = Off)", Range(0, 0.5)) = 0
        [Sub(Microcylinder)] _ThreadV("V (Surface Deg, Volume Deg, Kd, Bend Deg)", Vector) = (30, 60, 0.7, 25)

        [Main(KnitAndLace, _, on, off)] _KnitAndLace("Micro-Knit & Lace / Seam Pattern", Float) = 1
        [SubToggle(KnitAndLace, _)] _UseProceduralKnit("Procedural Micro-Knit", Float) = 1.0
        [Sub(KnitAndLace)] _ProceduralKnitScale("Micro-Knit Scale", Range(24.0, 512.0)) = 150.0
        [Sub(KnitAndLace)] _KnitIrregularity("Stitch Irregularity", Range(0.0, 1.0)) = 0.0
        [Sub(KnitAndLace)] _KnitBiasStrength("Diagonal Stitch Contrast", Range(0.0, 1.0)) = 0.0
        [Sub(KnitAndLace)] _KnitBiasBalance("Steep Stitch Emphasis", Range(0.0, 1.0)) = 0.0
        [Sub(KnitAndLace)] _ProceduralKnitStrength("Micro-Knit Strength", Range(0.0, 1.0)) = 0.14
        [SubEnum(KnitAndLace, None (Plain Sheer), 0, Back Seam, 1, Diamond Mesh, 2, Floral Lace Motif, 3)] _ProceduralPatternMode("Procedural Pattern", Float) = 0.0
        [Sub(KnitAndLace)] _ProceduralPatternScale("Procedural Pattern Scale", Range(4.0, 64.0)) = 14.0
        [Sub(KnitAndLace)] _ProceduralPatternWeight("Procedural Pattern Opacity", Range(0.0, 1.0)) = 0.92
        [Tex(KnitAndLace)] _PatternMap("Pattern Mask (R: Opaque Lace, G: Density)", 2D) = "black" {}
        [Sub(KnitAndLace)] _PatternMap_ST("Pattern UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Sub(KnitAndLace)] _PatternMapStrength("Pattern Map Strength", Range(0.0, 1.0)) = 0.0
        [Sub(KnitAndLace)] _PatternColor("Lace / Seam Color", Color) = (0.018, 0.018, 0.022, 1.0)

        [Main(SkinUnderlayer, _, on, off)] _SkinUnderlayer("Underlying Skin & Burley SSS", Float) = 1
        [AdvancedHeaderProperty] [MainTexture] [Tex(SkinUnderlayer, _SkinColor)] _BaseMap("Skin Albedo Map", 2D) = "white" {}
        [Advanced] [HideInInspector] [MainColor] _SkinColor("Skin Base Color", Color) = (0.78, 0.58, 0.47, 1.0)
        [Advanced] [TilingOffset(SkinUnderlayer)] _BaseMap_ST("Skin UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Tex(SkinUnderlayer, _BumpScale)] [Normal] _BumpMap("Skin Normal Map", 2D) = "bump" {}
        [HideInInspector] _BumpScale("Normal Scale", Float) = 1.0
        [Sub(SkinUnderlayer)] _SkinRoughness("Skin Epidermis Roughness", Range(0.08, 1.0)) = 0.46
        [Sub(SkinUnderlayer)] _SkinIor("Skin IOR", Range(1.1, 1.8)) = 1.40
        [Sub(SkinUnderlayer)] _SubsurfaceWeight("Skin Subsurface Weight", Range(0.0, 1.0)) = 0.90
        [Sub(SkinUnderlayer)] _SubsurfaceColor("Skin Subsurface Tint", Color) = (0.92, 0.56, 0.44, 1.0)
        [Sub(SkinUnderlayer)] _SubsurfaceRadiusMm("Skin SSS Radius (mm)", Range(0.1, 50.0)) = 4.6
        [Sub(SkinUnderlayer)] _SubsurfaceRadiusScale("Skin SSS RGB Scale", Vector) = (1.0, 0.35, 0.19, 0.0)
        [Sub(SkinUnderlayer)] _SubsurfaceTransmission("Skin Thin Transmission", Range(0.0, 1.0)) = 0.30

        [HideInInspector] _MainTex("BaseMap", 2D) = "white" {}
        [HideInInspector] _Color("Stocking Color", Color) = (0.025, 0.025, 0.030, 1.0)
    }

    SubShader
    {
        // @vivid-use-base-subshader

        HLSLINCLUDE
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSlabIdeContract.hlsl"

        CBUFFER_START(UnityPerMaterial)
    // @vivid-cbuffer-begin
    float _ReceiveShadows;
    float _ReceiveSSR;
    float _ReceiveDecals;
    float _Denier;
    float _DensityScale;
    float _RimThicknessPower;
    float _StretchFactor;
    float4 _StockingColor;
    float4 _SheenColor;
    float _Smoothness;
    float _SilkSpecularBoost;
    float _Anisotropy;
    float _AnisotropyRotation;
    float _FuzzWeight;
    float _FuzzRoughness;
    float _UseProceduralKnit;
    float _ProceduralKnitScale;
    float _ProceduralKnitStrength;
    float _ProceduralPatternMode;
    float _ProceduralPatternScale;
    float _ProceduralPatternWeight;
    float4 _PatternMap_ST;
    float _PatternMapStrength;
    float4 _PatternColor;
    float4 _SkinColor;
    float4 _BaseMap_ST;
    float _BumpScale;
    float _SkinRoughness;
    float _SkinIor;
    float _SubsurfaceWeight;
    float4 _SubsurfaceColor;
    float _SubsurfaceRadiusMm;
    float4 _SubsurfaceRadiusScale;
    float _SubsurfaceTransmission;
    float _OilGloss;
    float _ClothClosure;
    float _ThreadIor;
    float _ThreadShareU;
    float _ThreadCorrelation;
    float4 _ThreadU;
    float4 _ThreadV;
    float _ThreadUMaxWidth;
    float _ThreadUCurveStart;
    float _ThreadUCurveFull;
    float _ThreadUHaloWidth;
    float _ThreadUHaloWeight;
    float _KnitIrregularity;
    float _KnitBiasStrength;
    float _KnitBiasBalance;
    // @vivid-cbuffer-end
        CBUFFER_END

    // @vivid-textures-begin
    TEXTURE2D(_BaseMap);
    SAMPLER(sampler_BaseMap);
    TEXTURE2D(_BumpMap);
    SAMPLER(sampler_BumpMap);
    TEXTURE2D(_PatternMap);
    SAMPLER(sampler_PatternMap);
    // @vivid-textures-end

    // @vivid-surface-begin
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividStockingSurface.hlsl"
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividMicrocylinderClosure.hlsl"

    VividStockingSurfaceParams VividSlabStockingParams(const VividSlabEvalContext ctx, float ambientOcclusion)
    {
        VividStockingSurfaceParams sp = VividCreateDefaultStockingSurfaceParams();

        // Use fine per-pixel screen-space derivatives on Raster targets to avoid 2x2 quad
        // filter-width stair-stepping along curved leg silhouettes (GPUDriven Compute already
        // supplies exact analytical per-pixel barycentric derivatives in ctx.uv0Ddx/uv0Ddy).
        VividSlabEvalContext evalCtx = ctx;
        #if defined(VIVID_SLAB_TARGET_RASTER)
        evalCtx.uv0Ddx = ddx_fine(ctx.uv0);
        evalCtx.uv0Ddy = ddy_fine(ctx.uv0);
        evalCtx.positionWSDdx = ddx_fine(ctx.positionWS);
        evalCtx.positionWSDdy = ddy_fine(ctx.positionWS);
        #endif

        float3 geomNormalWS = SafeNormalize(ctx.geometryNormalWS);
        float3 geomTangentWS = ctx.geometryTangentWS.xyz - geomNormalWS * dot(ctx.geometryTangentWS.xyz, geomNormalWS);
        float tangentLenSq = dot(geomTangentWS, geomTangentWS);
        float tangentSign = ctx.geometryTangentWS.w < 0.0f ? -1.0f : 1.0f;
        float3 unitTangentWS = tangentLenSq > 1e-8f ? geomTangentWS * rsqrt(tangentLenSq) : float3(1.0f, 0.0f, 0.0f);
        float3 unitBitangentWS = cross(geomNormalWS, unitTangentWS) * tangentSign;

        float4 baseMapST = VIVID_SLAB_PARAM(ctx, _BaseMap_ST);
        float2 baseUv = ctx.uv0 * baseMapST.xy + baseMapST.zw;
        float3 skinMapRgb = VIVID_SLAB_SAMPLE_TEX2D(ctx, _BaseMap, baseUv).rgb;
        float4 packedNormal = VIVID_SLAB_SAMPLE_TEX2D(ctx, _BumpMap, baseUv);
        float3 normalTS = UnpackNormalScale(packedNormal, VIVID_SLAB_PARAM(ctx, _BumpScale));

        sp.skinColor = saturate(skinMapRgb * VIVID_SLAB_PARAM(ctx, _SkinColor).rgb);
        sp.skinRoughness = clamp(VIVID_SLAB_PARAM(ctx, _SkinRoughness), 0.08f, 1.0f);
        sp.skinIor = clamp(VIVID_SLAB_PARAM(ctx, _SkinIor), 1.1f, 1.8f);
        sp.skinSubsurfaceWeight = saturate(VIVID_SLAB_PARAM(ctx, _SubsurfaceWeight));
        sp.skinSubsurfaceTint = saturate(VIVID_SLAB_PARAM(ctx, _SubsurfaceColor).rgb);
        sp.skinSubsurfaceRadiusMm = clamp(VIVID_SLAB_PARAM(ctx, _SubsurfaceRadiusMm), 0.1f, 50.0f);
        sp.skinSubsurfaceRadiusScale = max(VIVID_SLAB_PARAM(ctx, _SubsurfaceRadiusScale).rgb, 0.01f.xxx);
        sp.skinSubsurfaceTransmission = saturate(VIVID_SLAB_PARAM(ctx, _SubsurfaceTransmission));

        sp.denier = clamp(VIVID_SLAB_PARAM(ctx, _Denier), 5.0f, 120.0f);
        sp.densityScale = max(VIVID_SLAB_PARAM(ctx, _DensityScale), 0.0f);
        sp.rimThicknessPower = VIVID_SLAB_PARAM(ctx, _RimThicknessPower);
        sp.stretchFactor = saturate(VIVID_SLAB_PARAM(ctx, _StretchFactor));
        sp.stockingColor = saturate(VIVID_SLAB_PARAM(ctx, _StockingColor).rgb);
        sp.stockingSheenColor = saturate(VIVID_SLAB_PARAM(ctx, _SheenColor).rgb);
        sp.stockingSmoothness = saturate(VIVID_SLAB_PARAM(ctx, _Smoothness));
        sp.stockingSpecularBoost = saturate(VIVID_SLAB_PARAM(ctx, _SilkSpecularBoost));
        sp.oilGloss = saturate(VIVID_SLAB_PARAM(ctx, _OilGloss));
        sp.anisotropy = clamp(VIVID_SLAB_PARAM(ctx, _Anisotropy), -1.0f, 1.0f);
        sp.anisotropyRotation = VIVID_SLAB_PARAM(ctx, _AnisotropyRotation);
        sp.fuzzWeight = saturate(VIVID_SLAB_PARAM(ctx, _FuzzWeight));
        sp.fuzzRoughness = clamp(VIVID_SLAB_PARAM(ctx, _FuzzRoughness), 0.12f, 1.0f);
        sp.patternColor = saturate(VIVID_SLAB_PARAM(ctx, _PatternColor).rgb);
        sp.ambientOcclusion = ambientOcclusion;

        sp.viewDirWS = SafeNormalize(_WorldSpaceCameraPos - ctx.positionWS);
        if (VIVID_SLAB_PARAM(ctx, _UseProceduralKnit) > 0.5f)
        {
            // Oblique views lose contrast between the diagonal courses.
            float NdotV = dot(geomNormalWS, sp.viewDirWS);
            float facing = smoothstep(0.54f, 0.84f, NdotV);
            VividApplyProceduralStockingKnit(
                evalCtx,
                VIVID_SLAB_PARAM(ctx, _ProceduralKnitScale),
                VIVID_SLAB_PARAM(ctx, _ProceduralKnitStrength),
                sp.stretchFactor,
                sp.oilGloss,
                normalTS,
                sp.densityScale,
                sp.ambientOcclusion,
                VIVID_SLAB_PARAM(ctx, _KnitIrregularity),
                VIVID_SLAB_PARAM(ctx, _KnitBiasStrength) * facing,
                VIVID_SLAB_PARAM(ctx, _KnitBiasBalance) * smoothstep(0.72f, 0.87f, NdotV));
        }

        uint patternMode = (uint)round(VIVID_SLAB_PARAM(ctx, _ProceduralPatternMode));
        float patternNormalVariance = 0.0f;
        float patternMask = VividEvaluateProceduralStockingPattern(
            evalCtx,
            patternMode,
            VIVID_SLAB_PARAM(ctx, _ProceduralPatternScale),
            VIVID_SLAB_PARAM(ctx, _ProceduralPatternWeight),
            normalTS,
            patternNormalVariance);
        sp.patternNormalVariance = patternNormalVariance;

        float patternMapStrength = saturate(VIVID_SLAB_PARAM(ctx, _PatternMapStrength));
        if (patternMapStrength > 1e-4f)
        {
            float4 patternST = VIVID_SLAB_PARAM(ctx, _PatternMap_ST);
            float2 patternUv = ctx.uv0 * patternST.xy + patternST.zw;
            float4 patternSample = VIVID_SLAB_SAMPLE_TEX2D(ctx, _PatternMap, patternUv);
            patternMask = max(patternMask, saturate(patternSample.r * patternMapStrength));
            sp.densityScale *= lerp(1.0f, lerp(0.5f, 1.5f, saturate(patternSample.g)), patternMapStrength);
        }

        sp.opaquePatternMask = saturate(patternMask);

        float3 normalWS = geomNormalWS;
        if (tangentLenSq > 1e-8f)
        {
            normalWS = SafeNormalize(
                normalTS.x * unitTangentWS
                + normalTS.y * unitBitangentWS
                + normalTS.z * geomNormalWS);
        }

        sp.normalWS = normalWS;
        sp.tangentWS = unitTangentWS;
        sp.tangentHandedness = tangentSign;
        return sp;
    }

    #define VIVID_SLAB_HAS_CUSTOM_POST_SURFACE 1
    void VividSlabPostEvaluateSurface(
        const VividSlabEvalContext ctx,
        inout VividOpenPBRV2Inputs v2,
        inout float ambientOcclusion)
    {
        VividStockingSurfaceParams sp = VividSlabStockingParams(ctx, ambientOcclusion);
        v2 = VividStockingParamsToOpenPBRV2Inputs(sp);
        ambientOcclusion = saturate(sp.ambientOcclusion);
    }

    #define VIVID_SLAB_HAS_CUSTOM_SINGLE_CLOSURE 1
    bool VividSlabUseCustomClosure(const VividSlabEvalContext ctx)
    {
        return VIVID_SLAB_PARAM(ctx, _ClothClosure) > 0.5f;
    }

    VividMicrocylinderThread VividStockingThread(float4 profile)
    {
        VividMicrocylinderThread yarn;
        yarn.gammaS = radians(clamp(profile.x, 0.01f, 180.0f));
        yarn.gammaV = radians(clamp(profile.y, 0.01f, 180.0f));
        yarn.kd = saturate(profile.z);
        yarn.bend = radians(clamp(profile.w, 0.0f, 90.0f));
        return yarn;
    }

    VividSurfaceSummaryData VividSlabWriteCustomClosure(const VividSlabEvalContext ctx,
        uint2 pixelCoord, RWTexture2DArray<uint> closureBuffer, bool writePayload)
    {
        VividStockingSurfaceParams sp = VividSlabStockingParams(ctx, 1.0f);
        float3 visibleSkin, dye;
        VividOpenPBRV2Inputs skin = VividStockingParamsToOpenPBRV2Inputs(sp, visibleSkin, dye);
        // Retain the same transmitted skin, rough diffuse and Burley profile.
        // The entire fiber response, including its color, belongs to Eqs. 2-4.
        skin.core.baseColor = visibleSkin;
        skin.core.specularWeight = 0.0f;
        skin.core.specularColor = 1.0f;
        skin.core.specularRoughness = sp.skinRoughness;
        skin.core.specularIor = sp.skinIor;
        skin.specularAnisotropy = 0.0f;
        skin.fuzzWeight = 0.0f;
        if (writePayload)
        {
            VividMicrocylinderCloth cloth;
            cloth.tangentWS = skin.tangentWS;
            cloth.albedo = dye;
            cloth.eta = clamp(VIVID_SLAB_PARAM(ctx, _ThreadIor), 1.01f, 2.5f);
            cloth.correlationWidth = radians(clamp(VIVID_SLAB_PARAM(ctx, _ThreadCorrelation), 15.0f, 25.0f));
            // Use normal-incidence coverage. Eq. 15 projects the gaps for this view.
            cloth.coverage = 1.0f - (1.0f - sp.opaquePatternMask) * VividEvaluateStockingSkinTransmission(
                1.0f, sp.denier, sp.densityScale, sp.rimThicknessPower, sp.stretchFactor);
            cloth.shareU = saturate(VIVID_SLAB_PARAM(ctx, _ThreadShareU));
            cloth.yarnU = VividStockingThread(VIVID_SLAB_PARAM(ctx, _ThreadU));
            cloth.yarnV = VividStockingThread(VIVID_SLAB_PARAM(ctx, _ThreadV));
            cloth.haloU = float2(radians(VIVID_SLAB_PARAM(ctx, _ThreadUHaloWidth)),
                VIVID_SLAB_PARAM(ctx, _ThreadUHaloWeight));
            VividMicrocylinderCurvature curve;
            curve.maxWidth = radians(VIVID_SLAB_PARAM(ctx, _ThreadUMaxWidth));
            curve.start = VIVID_SLAB_PARAM(ctx, _ThreadUCurveStart);
            curve.full = VIVID_SLAB_PARAM(ctx, _ThreadUCurveFull);
            VividWriteSubstrateMicrocylinder(closureBuffer, pixelCoord, skin, cloth, curve);
        }
        return VividBuildStandardLitSubstrateTopLayerSummary(skin, saturate(sp.ambientOcclusion), true, false);
    }

    // @vivid-surface-end
        ENDHLSL
    }

    CustomEditor "VividRP.Editor.StockingShaderGUI"

    FallBack Off
}
