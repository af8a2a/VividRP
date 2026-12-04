#ifndef VIVIDRP_CLUSTERED_DECAL_FORWARD_INCLUDED
#define VIVIDRP_CLUSTERED_DECAL_FORWARD_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Decal/VividClusteredDecalCore.hlsl"

// Forward / Transparent Clustered Decal evaluation helper.
// Uses hardware quad derivatives ddx(positionWS) / ddy(positionWS) directly in fragment shaders,
// sharing the exact same GPU-driven cluster grid, DrawOrder sort, and Texture2DArray/Bindless
// sampling core as ClusteredDecalResolve.compute.
void VividEvaluateClusteredDecalsForward(
    float2 positionCSxy,
    float3 positionWS,
    float3 baseNormalWS,
    uint surfaceLayerMask,
    out VividDecalAccumulator acc)
{
    uint2 pixelCoord = (uint2)max(positionCSxy, 0.0f.xx);
    float3 dPosDx = ddx(positionWS);
    float3 dPosDy = ddy(positionWS);
    VividEvaluateClusteredDecals(
        pixelCoord,
        positionWS,
        dPosDx,
        dPosDy,
        baseNormalWS,
        surfaceLayerMask,
        acc);
}

void VividApplyClusteredDecalsToForwardSurface(
    VividDecalAccumulator acc,
    inout float3 baseColor,
    inout float3 normalWS,
    inout float perceptualRoughness,
    inout float3 emissive,
    inout float surfaceOpacity)
{
    if (!acc.hasAnyEffect)
        return;

    baseColor = lerp(baseColor * acc.stainMultiplier, acc.baseColor, acc.baseColorWeight);

    if (acc.normalWeight > 0.0f)
        normalWS = VividSanitizeSurfaceSummaryNormal(acc.normalWS);

    if (acc.roughnessWeight > 0.0f)
        perceptualRoughness = lerp(perceptualRoughness, acc.roughness, acc.roughnessWeight);

    if (acc.wetnessCoatWeight > 1e-4f)
        perceptualRoughness = lerp(perceptualRoughness, min(perceptualRoughness, acc.wetnessCoatRoughness), acc.wetnessCoatWeight);

    // Opaque decals (e.g. frosted logos, dirt, blood on glass/curtains) naturally increase surface opacity.
    surfaceOpacity = saturate(1.0f - (1.0f - surfaceOpacity) * (1.0f - acc.opaqueCoverage));
    emissive = emissive * saturate(1.0f - acc.opaqueCoverage) + acc.emissiveAdd;
}

#endif // VIVIDRP_CLUSTERED_DECAL_FORWARD_INCLUDED
