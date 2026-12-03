#ifndef VIVIDRP_SLAB_SURFACE_CONTRACT_INCLUDED
#define VIVIDRP_SLAB_SURFACE_CONTRACT_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividMaterialNodeLibrary.hlsl"

#ifndef VIVID_WPO_DISABLE_GLOBALS_DECLARED
#define VIVID_WPO_DISABLE_GLOBALS_DECLARED
float4 _VividWpoDisableCameraPos;
float _VividGlobalWpoDisableDistance;
#endif

// Smoothly fades World Position Offset from 1 -> 0 over [0.85 * d, d] based on per-instance origin
// distance to the main camera (matching GPU culling VividResolveEffectiveWpoPaddingWS).
float VividComputeWpoDistanceFade(const float3 instancePositionWS, const float materialDisableDistance)
{
    const float matD = isfinite(materialDisableDistance) && materialDisableDistance > 0.0f
        ? materialDisableDistance
        : 0.0f;
    const float globalD = isfinite(_VividGlobalWpoDisableDistance) && _VividGlobalWpoDisableDistance > 0.0f
        ? _VividGlobalWpoDisableDistance
        : 0.0f;
    float disableDist = 0.0f;
    if (matD > 0.0f && globalD > 0.0f)
        disableDist = min(matD, globalD);
    else
        disableDist = matD > 0.0f ? matD : globalD;

    if (disableDist <= 0.0f)
        return 1.0f;

    const float3 refCamPosWS = _VividWpoDisableCameraPos.w > 0.5f
        ? _VividWpoDisableCameraPos.xyz
        : _WorldSpaceCameraPos;
    const float dist = length(instancePositionWS - refCamPosWS);
    if (dist >= disableDist)
        return 0.0f;

    const float fadeStart = disableDist * 0.85f;
    if (dist <= fadeStart)
        return 1.0f;

    const float t = saturate((disableDist - dist) / max(disableDist - fadeStart, 1e-4f));
    return t * t * (3.0f - 2.0f * t);
}

// Signed scalar heightfield displacement (in meters along vertex normal) shared across
// Nanite Tessellation micro-vertex evaluation, Raster WPO fallback, and VSM ShadowCaster.
float VividEvaluateHeightDisplacementScalar(
    const float3 instancePositionWS,
    const float4 vertexColor,
    const float heightSample,
    const float displacementMagnitude,
    const float midLevel,
    const float disableDistance,
    const bool useVertexColorMask)
{
    const float magnitude = max(displacementMagnitude, 0.0f);
    if (magnitude <= 1e-5f)
        return 0.0f;

    float weight = VividComputeWpoDistanceFade(instancePositionWS, disableDistance);
    if (useVertexColorMask)
        weight *= saturate(vertexColor.r);
    if (weight <= 1e-4f)
        return 0.0f;

    const float centeredHeight = clamp(heightSample - saturate(midLevel), -1.0f, 1.0f);
    return centeredHeight * magnitude * weight;
}

// Normal-aligned micro-polygon heightfield displacement helper shared across Raster,
// GPUDriven VisibilityRaster, VSM ShadowCaster, and Standalone Slab Compute Resolve.
// Smoothly fades to zero at disableDistance so GPU culling unlocks SW rasterization & cone culling.
float3 VividEvaluateHeightDisplacementOffset(
    const float3 normalWS,
    const float3 instancePositionWS,
    const float4 vertexColor,
    const float heightSample,
    const float displacementMagnitude,
    const float midLevel,
    const float disableDistance,
    const bool useVertexColorMask)
{
    const float disp = VividEvaluateHeightDisplacementScalar(
        instancePositionWS,
        vertexColor,
        heightSample,
        displacementMagnitude,
        midLevel,
        disableDistance,
        useVertexColorMask);
    return disp != 0.0f ? (SafeNormalize(normalWS) * disp) : 0.0f.xxx;
}

// Unified vertex evaluation context for optional WPO hooks (@vivid-vertex-begin..end),
// shared across VividPreDepth, ShadowCaster, VividGBuffer, and VividVisibilityRaster.
struct VividSlabVertexContext
{
    float3 positionOS;
    float3 positionWS;
    float3 normalOS;
    float3 normalWS;
    float2 uv0;
    float2 uv1;
    float4 vertexColor;
    uint parameterAddress;
    uint resourceAddress;
    uint materialIndex;
    float3 instancePositionWS;
    float shellHeight;
    float shellStep;
    uint shellIndex;
    uint shellCount;
};

// Unified surface evaluation context shared between Raster (.slab.shader Shader MainAsset),
// GPUDriven standalone binned ComputeShader, and GPUDriven Programmable VisibilityRaster.
struct VividSlabEvalContext
{
    float2 uv0;
    float2 uv0Ddx;
    float2 uv0Ddy;
    float2 uv1;
    float4 vertexColor;
    float3 geometryNormalWS;
    float4 geometryTangentWS;
    float3 positionWS;
    float3 positionWSDdx;
    float3 positionWSDdy;
    float4 positionCS;
    uint parameterAddress;
    uint resourceAddress;
    uint materialIndex;
    float shellHeight;
    float shellStep;
    uint shellIndex;
    uint shellCount;
};

// Nonlinear shell height distribution matching VividFurShellRenderer.FillShellHeights:
// h(0) = 0 (base skin), h(N - 1) = 1 (outer tip), h(i) = pow(i / (N - 1), heightPower).
float VividComputeSlabShellHeight(const uint shellIndex, const uint shellCount, const float heightPower)
{
    const uint count = max(shellCount, 1u);
    if (count <= 1u || shellIndex == 0u)
        return 0.0f;
    if (shellIndex >= count - 1u)
        return 1.0f;
    const float u = saturate((float)shellIndex / (float)(count - 1u));
    return pow(u, clamp(heightPower, 0.5f, 2.0f));
}

float VividComputeSlabShellStep(const uint shellCount)
{
    return shellCount > 1u ? rcp((float)(shellCount - 1u)) : 1.0f;
}

// Camera-distance-scaled shell count matching VividFurShellRenderer.ComputeLodShellCount.
// Evaluated from per-instance world origin so every vertex & pixel of an instance agrees.
uint VividComputeSlabLodShellCount(
    const uint baseShellCount,
    const bool enableDistanceLod,
    const float distanceToCamera,
    const float nearDistance,
    const float farDistance,
    const uint minLodShellCount)
{
    const uint clampedBase = max(baseShellCount, 1u);
    if (!enableDistanceLod)
        return clampedBase;

    const uint clampedMin = clamp(minLodShellCount, 1u, clampedBase);
    if (clampedMin >= clampedBase)
        return clampedBase;

    const float nearDist = max(nearDistance, 0.0f);
    const float farDist = max(nearDist + 0.001f, farDistance);
    if (distanceToCamera <= nearDist)
        return clampedBase;
    if (distanceToCamera >= farDist)
        return clampedMin;

    const float t = saturate((distanceToCamera - nearDist) / (farDist - nearDist));
    const uint lodCount = (uint)round(lerp((float)clampedBase, (float)clampedMin, t));
    return clamp(lodCount, clampedMin, clampedBase);
}

// Multi-Closure evaluation result (Phase S2: up to 4 closures, 3 operators -> Substrate Tier 3).
struct VividSlabMultiClosureOutput
{
    uint closureCount;
    VividOpenPBRV2Inputs closures[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];
    VividSubstrateOperatorDesc operators[VIVID_SUBSTRATE_MAX_OPERATORS_PER_PIXEL];
    float ambientOcclusion;
};

VividSlabMultiClosureOutput VividCreateDefaultSlabMultiClosureOutput()
{
    VividSlabMultiClosureOutput mc;
    mc.closureCount = 1u;
    mc.ambientOcclusion = 1.0f;
    [unroll]
    for (uint i = 0u; i < VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL; ++i)
        mc.closures[i] = VividCreateDefaultOpenPBRV2Inputs();
    [unroll]
    for (uint j = 0u; j < VIVID_SUBSTRATE_MAX_OPERATORS_PER_PIXEL; ++j)
        mc.operators[j] = VividCreateDefaultSubstrateOperatorDesc(VIVID_SUBSTRATE_TOPOLOGY_HORIZONTAL_MIX, 0.5f);
    return mc;
}

// Builds a representative TopLayer Surface Summary from a Multi-Closure stack for Lumen GI,
// Lumen Reflections, SSR, and Tile Classification (authoritative multi-lobe shading runs in Tier 3).
VividSurfaceSummaryData VividBuildMultiClosureTopLayerSummary(
    VividSlabMultiClosureOutput mc,
    bool receiveSSR,
    bool receiveDecals)
{
    uint count = clamp(mc.closureCount, 1u, VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL);
    VividOpenPBRV2Inputs top = mc.closures[0];
    [unroll]
    for (uint i = 1u; i < VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL; ++i)
    {
        if (i < count)
        {
            VividSubstrateOperatorDesc op = mc.operators[i - 1u];
            float w = saturate(op.weight);
            top.core.baseColor = lerp(top.core.baseColor, mc.closures[i].core.baseColor, w);
            top.core.baseMetalness = lerp(top.core.baseMetalness, mc.closures[i].core.baseMetalness, w);
            top.core.specularRoughness = lerp(top.core.specularRoughness, mc.closures[i].core.specularRoughness, w);
            top.core.specularIor = lerp(top.core.specularIor, mc.closures[i].core.specularIor, w);
            top.core.normalWS = VividSanitizeSurfaceSummaryNormal(lerp(top.core.normalWS, mc.closures[i].core.normalWS, w));
            float3 curEm = top.core.emissionLuminance * top.core.emissionColor;
            float3 nextEm = mc.closures[i].core.emissionLuminance * mc.closures[i].core.emissionColor;
            float3 blendedEm = lerp(curEm, nextEm, w);
            top.core.emissionLuminance = any(blendedEm > 0.0f) ? 1.0f : 0.0f;
            top.core.emissionColor = blendedEm;
            top.coatWeight = max(top.coatWeight, mc.closures[i].coatWeight * w);
            top.coatRoughness = lerp(top.coatRoughness, mc.closures[i].coatRoughness, w);
        }
    }

    return VividBuildStandardLitSubstrateTopLayerSummary(
        top,
        mc.ambientOcclusion,
        receiveSSR,
        receiveDecals);
}

#if defined(VIVID_SLAB_TARGET_GPUDRIVEN_COMPUTE) || defined(VIVID_SLAB_TARGET_VISIBILITY_RASTER)

float4 VividSlabSampleResourceColor(
    const VividSlabEvalContext ctx,
    const uint resourceSlot,
    const float2 uv)
{
    const VividMaterialResourceData res = PullMaterialResourceData(ctx.resourceAddress + resourceSlot);
    VividSurfaceBindingData binding;
    binding.BaseColorResource = res.BaseColorResource;
    binding.NormalResource = res.NormalResource;
    binding.MaskResource = res.MaskResource;
    binding.Flags = res.SurfaceBindingFlags;
    binding.UVScaleBias = res.UVScaleBias;

    const float2 tiledUv = uv * res.TextureTilingOffset.xy + res.TextureTilingOffset.zw;
    const float2 tiledDdx = ctx.uv0Ddx * res.TextureTilingOffset.xy;
    const float2 tiledDdy = ctx.uv0Ddy * res.TextureTilingOffset.xy;
    #if defined(VIVID_SLAB_TARGET_GPUDRIVEN_COMPUTE)
    const VividSurfaceSampleContext sampleCtx = VividCreateSurfaceSampleContextGrad(
        binding,
        tiledUv,
        tiledDdx,
        tiledDdy,
        ctx.positionCS);
    #else
    const VividSurfaceSampleContext sampleCtx = VividCreateSurfaceSampleContextGrad(
        binding,
        tiledUv,
        tiledDdx,
        tiledDdy);
    #endif
    return VividSampleBaseColorGrad(binding, sampleCtx);
}

float4 VividSlabSampleResourceNormal(
    const VividSlabEvalContext ctx,
    const uint resourceSlot,
    const float2 uv)
{
    const VividMaterialResourceData res = PullMaterialResourceData(ctx.resourceAddress + resourceSlot);
    VividSurfaceBindingData binding;
    binding.BaseColorResource = res.BaseColorResource;
    binding.NormalResource = res.NormalResource;
    binding.MaskResource = res.MaskResource;
    binding.Flags = res.SurfaceBindingFlags;
    binding.UVScaleBias = res.UVScaleBias;

    const float2 tiledUv = uv * res.TextureTilingOffset.xy + res.TextureTilingOffset.zw;
    const float2 tiledDdx = ctx.uv0Ddx * res.TextureTilingOffset.xy;
    const float2 tiledDdy = ctx.uv0Ddy * res.TextureTilingOffset.xy;
    #if defined(VIVID_SLAB_TARGET_GPUDRIVEN_COMPUTE)
    const VividSurfaceSampleContext sampleCtx = VividCreateSurfaceSampleContextGrad(
        binding,
        tiledUv,
        tiledDdx,
        tiledDdy,
        ctx.positionCS);
    #else
    const VividSurfaceSampleContext sampleCtx = VividCreateSurfaceSampleContextGrad(
        binding,
        tiledUv,
        tiledDdx,
        tiledDdy);
    #endif
    return VividSampleNormalGrad(binding, sampleCtx);
}

#define VIVID_SLAB_SAMPLE_2D(texPropName, resourceSlot, uv) \
    VividSlabSampleResourceColor(ctx, (resourceSlot), (uv))

#define VIVID_SLAB_SAMPLE_NORMAL_2D(texPropName, resourceSlot, uv) \
    VividSlabSampleResourceNormal(ctx, (resourceSlot), (uv))

#define VIVID_SLAB_PARAM_FLOAT(propName, wordOffset) \
    VividLoadMaterialFloat(ctx.parameterAddress, (wordOffset))

#define VIVID_SLAB_PARAM_FLOAT2(propName, wordOffset) \
    VividLoadMaterialFloat2(ctx.parameterAddress, (wordOffset))

#define VIVID_SLAB_PARAM_FLOAT3(propName, wordOffset) \
    VividLoadMaterialFloat3(ctx.parameterAddress, (wordOffset))

#define VIVID_SLAB_PARAM_FLOAT4(propName, wordOffset) \
    VividLoadMaterialFloat4(ctx.parameterAddress, (wordOffset))

#if defined(VIVID_SLAB_TARGET_GPUDRIVEN_COMPUTE) && defined(VIVIDRP_GPU_DRIVEN_MATERIAL_SURFACE_INCLUDED)
// Evaluates StandardLit material data (Albedo, RMO/Mask remap, NormalMap + scale, Emission,
// SpecularIOR, ClearCoat) directly from PullMaterialData(ctx.materialIndex) + PullSurfaceBindingData(...)
// for standalone StandardLit .slab.shader ComputeShaders (VT primary + Bindless experimental, zero switch).
void VividSlabEvaluateStandardLitFromMaterialData(
    const VividSlabEvalContext ctx,
    out VividOpenPBRV2Inputs v2Inputs,
    out float ambientOcclusion)
{
    const VividMaterialData materialData = PullMaterialData(ctx.materialIndex);
    const VividSurfaceBindingData surfaceBindingData =
        PullSurfaceBindingData(materialData.SurfaceBindingIndex);
    const VividSlabMaterialData slabData = VividCreateSlabMaterialData(materialData);
    const VividEvaluatedSlabSurface evalSurf = VividEvaluateSlabSurfaceGrad(
        slabData,
        surfaceBindingData,
        ctx.uv0,
        ctx.uv0Ddx,
        ctx.uv0Ddy,
        ctx.positionCS);

    float3 normalWS = SafeNormalize(ctx.geometryNormalWS);
    const float tangentLenSq = dot(ctx.geometryTangentWS.xyz, ctx.geometryTangentWS.xyz);
    const float3 tangentWS = tangentLenSq > 1e-8f
        ? ctx.geometryTangentWS.xyz * rsqrt(tangentLenSq)
        : float3(1.0f, 0.0f, 0.0f);
    const float tangentSign = ctx.geometryTangentWS.w < 0.0f ? -1.0f : 1.0f;
    if (evalSurf.HasNormal != 0u && tangentLenSq > 1e-8f)
    {
        const float3 bitangentWS = cross(normalWS, tangentWS) * tangentSign;
        normalWS = SafeNormalize(
            evalSurf.NormalTS.x * tangentWS
            + evalSurf.NormalTS.y * bitangentWS
            + evalSurf.NormalTS.z * normalWS);
    }

    VividStandardLitSurfaceParams stdParams = VividCreateDefaultStandardLitSurfaceParams();
    stdParams.baseColor = evalSurf.BaseColor;
    stdParams.metallic = evalSurf.Metallic;
    stdParams.smoothness = saturate(1.0f - saturate(evalSurf.PerceptualRoughness));
    stdParams.specularIor = materialData.SpecularIOR > 0.0f ? materialData.SpecularIOR : 1.5f;
    stdParams.clearCoatMask = saturate(materialData.ClearCoatMask);
    stdParams.clearCoatSmoothness = saturate(materialData.ClearCoatSmoothness);
    stdParams.normalWS = normalWS;
    stdParams.coatNormalWS = normalWS;
    stdParams.hasIndependentCoatNormal = 0u;
    stdParams.tangentWS = tangentWS;
    stdParams.tangentHandedness = tangentSign;
    stdParams.emission = max(materialData.Emission.rgb, 0.0f);

    v2Inputs = VividStandardLitToOpenPBRV2Inputs(stdParams);
    ambientOcclusion = evalSurf.AmbientOcclusion;
}
#endif

#else // VIVID_SLAB_TARGET_RASTER

#define VIVID_SLAB_SAMPLE_2D(texPropName, resourceSlot, uv) \
    SAMPLE_TEXTURE2D(texPropName, sampler##texPropName, (uv) * texPropName##_ST.xy + texPropName##_ST.zw)

#define VIVID_SLAB_SAMPLE_NORMAL_2D(texPropName, resourceSlot, uv) \
    SAMPLE_TEXTURE2D(texPropName, sampler##texPropName, (uv) * texPropName##_ST.xy + texPropName##_ST.zw)

#define VIVID_SLAB_PARAM_FLOAT(propName, wordOffset) (propName)
#define VIVID_SLAB_PARAM_FLOAT2(propName, wordOffset) ((propName).xy)
#define VIVID_SLAB_PARAM_FLOAT3(propName, wordOffset) ((propName).xyz)
#define VIVID_SLAB_PARAM_FLOAT4(propName, wordOffset) (propName)

#endif

#endif // VIVIDRP_SLAB_SURFACE_CONTRACT_INCLUDED
