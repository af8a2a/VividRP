#ifndef VIVIDRP_TERRAIN_RUNTIME_VIRTUAL_TEXTURE_SAMPLING_INCLUDED
#define VIVIDRP_TERRAIN_RUNTIME_VIRTUAL_TEXTURE_SAMPLING_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VirtualTexture/VividVirtualTextureSampling.hlsl"

struct TerrainRuntimeVirtualTextureRecordGPUData
{
    uint LevelStartIndex;
    uint LevelCount;
    uint Revision;
    uint Padding0;
    float4 WorldToTerrainUvX;
    float4 WorldToTerrainUvY;
    float4 WorldToTerrainLocalY;
    float2 LocalHeightRange;
    float2 Padding1;
};

struct TerrainRuntimeVirtualTextureLevelGPUData
{
    uint2 AtlasPageOrigin;
    int2 WindowPageOrigin;
    uint2 TotalPageCount;
    uint2 Padding0;
};

StructuredBuffer<TerrainRuntimeVirtualTextureRecordGPUData> _VividTerrainRVTRecords;
StructuredBuffer<TerrainRuntimeVirtualTextureLevelGPUData> _VividTerrainRVTLevels;
uint _VividTerrainRVTRecordCount;
uint _VividTerrainRVTEnabled;

#define VIVID_TERRAIN_RVT_RECEIVE_DECALS (1u << 0)
#define VIVID_TERRAIN_RVT_HAS_DECAL_CACHE (1u << 1)

struct VividTerrainRVTResolvedPageCache
{
    uint Valid;
    uint LevelIndex;
    uint FullCoverage;
    float2 MaskPhysicalUv;
    uint MaskPhysicalSlice;
    float2 TotalPageCount;
};

float3 VividDecodeTerrainRVTNormal(float4 packedNormal)
{
    const float2 normalXY = packedNormal.wy * 2.0 - 1.0;
    return float3(normalXY, sqrt(saturate(1.0 - dot(normalXY, normalXY))));
}

// Fast Lod0 physical atlas sampler for Terrain RVT: _VTPhysicalCacheParams is always populated
// by VirtualTextureFeedbackBindingUtility.BindSpaceGlobals, avoiding dead .GetDimensions() +
// integer division/modulo fallback code that bloats instruction cache and VGPRs.
float4 VividSampleTerrainRVTPhysicalAtlasLod0(
    const uint physicalGroup,
    const float2 physicalUv,
    const uint physicalSlice)
{
    const uint clampedGroup = min(physicalGroup, 3u);
    const float4 cacheParams = _VTPhysicalCacheParams[clampedGroup];
    const float2 atlasUv = VTComputePhysicalAtlasUvFast(physicalUv, physicalSlice, cacheParams);
    UNITY_BRANCH
    if (clampedGroup == 1u)
        return SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache1, sampler_VTPhysicalCache, atlasUv, 0.0);
    UNITY_BRANCH
    if (clampedGroup == 2u)
        return SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache2, sampler_VTPhysicalCache, atlasUv, 0.0);
    UNITY_BRANCH
    if (clampedGroup == 3u)
        return SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache3, sampler_VTPhysicalCache, atlasUv, 0.0);
    return SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache, sampler_VTPhysicalCache, atlasUv, 0.0);
}

// Low-VGPR 4-tap box-filtered Mask + analytic height gradient on a single physical group.
// Uses sequential single-temp accumulation (no uv0..3 / t1 / h4 arrays) so peak VGPR stays <= 10.
void VividSampleTerrainRVTPhysicalCache4TapMaskAndGrad(
    const uint physicalGroup,
    const float2 physicalUv,
    const uint physicalSlice,
    const float filterTexels,
    out float4 avgMask,
    out float2 dH_dTexel)
{
    const uint clampedGroup = min(physicalGroup, 3u);
    const float4 cacheParams = _VTPhysicalCacheParams[clampedGroup];
    const float2 centerAtlasUv = VTComputePhysicalAtlasUvFast(physicalUv, physicalSlice, cacheParams);
    const float2 atlasOffset = filterTexels * cacheParams.xy;

    float4 sumMask;
    float2 dH;
    UNITY_BRANCH
    if (clampedGroup == 2u)
    {
        float4 t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache2, sampler_VTPhysicalCache, centerAtlasUv - atlasOffset, 0.0);
        sumMask = t;
        float h = saturate(t.b);
        dH = float2(-h, -h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache2, sampler_VTPhysicalCache, centerAtlasUv + float2(atlasOffset.x, -atlasOffset.y), 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(h, -h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache2, sampler_VTPhysicalCache, centerAtlasUv + float2(-atlasOffset.x, atlasOffset.y), 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(-h, h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache2, sampler_VTPhysicalCache, centerAtlasUv + atlasOffset, 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(h, h);
    }
    else UNITY_BRANCH if (clampedGroup == 1u)
    {
        float4 t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache1, sampler_VTPhysicalCache, centerAtlasUv - atlasOffset, 0.0);
        sumMask = t;
        float h = saturate(t.b);
        dH = float2(-h, -h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache1, sampler_VTPhysicalCache, centerAtlasUv + float2(atlasOffset.x, -atlasOffset.y), 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(h, -h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache1, sampler_VTPhysicalCache, centerAtlasUv + float2(-atlasOffset.x, atlasOffset.y), 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(-h, h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache1, sampler_VTPhysicalCache, centerAtlasUv + atlasOffset, 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(h, h);
    }
    else UNITY_BRANCH if (clampedGroup == 3u)
    {
        float4 t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache3, sampler_VTPhysicalCache, centerAtlasUv - atlasOffset, 0.0);
        sumMask = t;
        float h = saturate(t.b);
        dH = float2(-h, -h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache3, sampler_VTPhysicalCache, centerAtlasUv + float2(atlasOffset.x, -atlasOffset.y), 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(h, -h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache3, sampler_VTPhysicalCache, centerAtlasUv + float2(-atlasOffset.x, atlasOffset.y), 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(-h, h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache3, sampler_VTPhysicalCache, centerAtlasUv + atlasOffset, 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(h, h);
    }
    else
    {
        float4 t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache, sampler_VTPhysicalCache, centerAtlasUv - atlasOffset, 0.0);
        sumMask = t;
        float h = saturate(t.b);
        dH = float2(-h, -h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache, sampler_VTPhysicalCache, centerAtlasUv + float2(atlasOffset.x, -atlasOffset.y), 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(h, -h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache, sampler_VTPhysicalCache, centerAtlasUv + float2(-atlasOffset.x, atlasOffset.y), 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(-h, h);

        t = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache, sampler_VTPhysicalCache, centerAtlasUv + atlasOffset, 0.0);
        sumMask += t;
        h = saturate(t.b);
        dH += float2(h, h);
    }

    avgMask = 0.25f * sumMask;
    dH_dTexel = dH * rcp(max(4.0f * filterTexels, 1e-4f));
}

float4 VividSampleTerrainRVTPhysicalCache4Tap(
    const uint physicalGroup,
    const float2 physicalUv,
    const uint physicalSlice,
    const float filterTexels,
    out float4 tap0,
    out float4 tap1,
    out float4 tap2,
    out float4 tap3)
{
    const uint clampedGroup = min(physicalGroup, 3u);
    const float4 cacheParams = _VTPhysicalCacheParams[clampedGroup];
    const float2 centerAtlasUv = VTComputePhysicalAtlasUvFast(physicalUv, physicalSlice, cacheParams);
    const float2 atlasOffset = filterTexels * cacheParams.xy;
    const float2 uv0 = centerAtlasUv + float2(-atlasOffset.x, -atlasOffset.y);
    const float2 uv1 = centerAtlasUv + float2( atlasOffset.x, -atlasOffset.y);
    const float2 uv2 = centerAtlasUv + float2(-atlasOffset.x,  atlasOffset.y);
    const float2 uv3 = centerAtlasUv + float2( atlasOffset.x,  atlasOffset.y);
    if (clampedGroup == 1u)
    {
        tap0 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache1, sampler_VTPhysicalCache, uv0, 0.0);
        tap1 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache1, sampler_VTPhysicalCache, uv1, 0.0);
        tap2 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache1, sampler_VTPhysicalCache, uv2, 0.0);
        tap3 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache1, sampler_VTPhysicalCache, uv3, 0.0);
    }
    else if (clampedGroup == 2u)
    {
        tap0 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache2, sampler_VTPhysicalCache, uv0, 0.0);
        tap1 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache2, sampler_VTPhysicalCache, uv1, 0.0);
        tap2 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache2, sampler_VTPhysicalCache, uv2, 0.0);
        tap3 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache2, sampler_VTPhysicalCache, uv3, 0.0);
    }
    else if (clampedGroup == 3u)
    {
        tap0 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache3, sampler_VTPhysicalCache, uv0, 0.0);
        tap1 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache3, sampler_VTPhysicalCache, uv1, 0.0);
        tap2 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache3, sampler_VTPhysicalCache, uv2, 0.0);
        tap3 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache3, sampler_VTPhysicalCache, uv3, 0.0);
    }
    else
    {
        tap0 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache, sampler_VTPhysicalCache, uv0, 0.0);
        tap1 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache, sampler_VTPhysicalCache, uv1, 0.0);
        tap2 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache, sampler_VTPhysicalCache, uv2, 0.0);
        tap3 = SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache, sampler_VTPhysicalCache, uv3, 0.0);
    }

    return 0.25f * (tap0 + tap1 + tap2 + tap3);
}

bool VividTrySampleTerrainRVTLevelEx(
    const TerrainRuntimeVirtualTextureLevelGPUData levelData,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    out float blendWeight,
    out float3 baseColor,
    out float3 normalTS,
    out float4 mask,
    out float2 maskPhysicalUv,
    out uint maskPhysicalSlice,
    out float2 resolvedTotalPageCount)
{
    blendWeight = 0.0;
    baseColor = 0.0.xxx;
    normalTS = float3(0.0, 0.0, 1.0);
    mask = 1.0.xxxx;
    maskPhysicalUv = 0.0.xx;
    maskPhysicalSlice = 0u;
    resolvedTotalPageCount = 1.0.xx;

    const float2 totalPageCount = max((float2)levelData.TotalPageCount, 1.0.xx);
    float2 scaledPage = saturate(terrainUv) * totalPageCount;
    scaledPage = min(scaledPage, totalPageCount - 1e-5);
    const int2 logicalPage = (int2)floor(scaledPage);
    const int2 localPage = logicalPage - levelData.WindowPageOrigin;
    if (any(localPage < 0) || any(localPage >= 8))
        return false;

    const float2 totalTexelCount = totalPageCount * VT_PAGE_SIZE;
    const float texelFootprint = max(
        length(terrainUvDdx * totalTexelCount),
        length(terrainUvDdy * totalTexelCount));
    const float detailWeight = saturate(2.0 - texelFootprint);
    const float2 windowPosition = scaledPage - (float2)levelData.WindowPageOrigin;
    const float edgeDistance = min(
        min(windowPosition.x, windowPosition.y),
        min(8.0 - windowPosition.x, 8.0 - windowPosition.y));
    blendWeight = min(detailWeight, saturate(edgeDistance));
    if (blendWeight <= 0.0)
        return false;

    const uint2 ringPage = (uint2)logicalPage & 7u;
    const uint2 atlasPage = levelData.AtlasPageOrigin + ringPage;
    const float2 virtualUv =
        (float2(atlasPage) + frac(scaledPage)) / float2(VT_VIRTUAL_PAGE_COUNT_X, VT_VIRTUAL_PAGE_COUNT_Y);
    const VividVTPageSample vtSample = VividVT::ResolveLevel(virtualUv, 0u, positionCS);
    if (!vtSample.IsResidentAtRequestedMip())
        return false;

    const float2 physicalUv = VTComputePageLocalPhysicalUv(virtualUv, vtSample.lower.resolvedMip);
    const uint physicalPageId = vtSample.lower.physicalPageId;

    // Layer 0: BaseColor
    const uint group0 = VTGetLayerPhysicalGroup(0u);
    const uint group0Count = VTGetPhysicalGroupLayerCount(group0);
    const uint slice0 = physicalPageId * group0Count + min(VTGetLayerPhysicalLayer(0u), group0Count - 1u);
    baseColor = VTApplyLayerColorSpace(
        VividSampleTerrainRVTPhysicalAtlasLod0(group0, physicalUv, slice0).rgb,
        0u);

    // Layer 1: Normal (skip intermediate BC5 Z sqrt since VividDecodeTerrainRVTNormal reconstructs Z)
    const uint group1 = VTGetLayerPhysicalGroup(1u);
    const uint group1Count = VTGetPhysicalGroupLayerCount(group1);
    const uint slice1 = physicalPageId * group1Count + min(VTGetLayerPhysicalLayer(1u), group1Count - 1u);
    const float4 rawNormal = VividSampleTerrainRVTPhysicalAtlasLod0(group1, physicalUv, slice1);
    const float2 normalXY = (VTGetLayerEncoding(1u) == 2u ? rawNormal.rg : rawNormal.wy) * 2.0f - 1.0f;
    normalTS = float3(normalXY, sqrt(saturate(1.0f - dot(normalXY, normalXY))));

    // Layer 2: Mask (R=Metallic, G=AO, B=Height, A=Smoothness)
    const uint group2 = VTGetLayerPhysicalGroup(2u);
    const uint group2Count = VTGetPhysicalGroupLayerCount(group2);
    const uint slice2 = physicalPageId * group2Count + min(VTGetLayerPhysicalLayer(2u), group2Count - 1u);
    mask = VTApplyLayerEncoding(
        VividSampleTerrainRVTPhysicalAtlasLod0(group2, physicalUv, slice2),
        2u);

    maskPhysicalUv = physicalUv;
    maskPhysicalSlice = slice2;
    resolvedTotalPageCount = totalPageCount;
    return true;
}

bool VividTrySampleTerrainRVTLevel(
    const TerrainRuntimeVirtualTextureLevelGPUData levelData,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    out float blendWeight,
    out float3 baseColor,
    out float3 normalTS,
    out float4 mask)
{
    float2 unusedMaskUv;
    uint unusedMaskSlice;
    float2 unusedTotalPages;
    return VividTrySampleTerrainRVTLevelEx(
        levelData,
        terrainUv,
        terrainUvDdx,
        terrainUvDdy,
        positionCS,
        blendWeight,
        baseColor,
        normalTS,
        mask,
        unusedMaskUv,
        unusedMaskSlice,
        unusedTotalPages);
}

// Single-pass front-to-back Terrain RVT surface + analytic 4-tap height gradient resolve.
// Fuses Layer 2 4-tap Mask/Height+Grad directly into the Level 0->1->2 surface loop,
// eliminating the second 3-level RVT loop, second VividVT::ResolveLevel, 8-VGPR RVTPageCache,
// and 1 redundant Layer-2 texture fetch per displaced pixel.
bool VividResolveTerrainRVTFrontToBackFused(
    const uint recordIndex,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    const bool computeDispGrad,
    const float dispMipBias,
    out float3 accumBaseColor,
    out float3 accumNormalTS,
    out float4 accumMask,
    out float remainingWeight,
    out float2 accumDispGradUV)
{
    accumBaseColor = 0.0.xxx;
    accumNormalTS = 0.0.xxx;
    accumMask = 0.0.xxxx;
    remainingWeight = 1.0f;
    accumDispGradUV = 0.0.xx;

    if (_VividTerrainRVTEnabled == 0u || recordIndex >= _VividTerrainRVTRecordCount)
        return false;

    const TerrainRuntimeVirtualTextureRecordGPUData recordData =
        _VividTerrainRVTRecords[recordIndex];

    bool sampledAnyLevel = false;
    [loop]
    for (uint levelIndex = 0u; levelIndex < 3u; ++levelIndex)
    {
        if (levelIndex >= recordData.LevelCount)
            break;

        const TerrainRuntimeVirtualTextureLevelGPUData levelData =
            _VividTerrainRVTLevels[recordData.LevelStartIndex + levelIndex];

        const float2 totalPageCount = max((float2)levelData.TotalPageCount, 1.0.xx);
        float2 scaledPage = saturate(terrainUv) * totalPageCount;
        scaledPage = min(scaledPage, totalPageCount - 1e-5);
        const int2 logicalPage = (int2)floor(scaledPage);
        const int2 localPage = logicalPage - levelData.WindowPageOrigin;
        if (any(localPage < 0) || any(localPage >= 8))
            continue;

        const float2 totalTexelCount = totalPageCount * (float)VT_PAGE_SIZE;
        const float texelFootprint = max(
            length(terrainUvDdx * totalTexelCount),
            length(terrainUvDdy * totalTexelCount));
        const float detailWeight = saturate(2.0f - texelFootprint);
        const float2 windowPosition = scaledPage - (float2)levelData.WindowPageOrigin;
        const float edgeDistance = min(
            min(windowPosition.x, windowPosition.y),
            min(8.0f - windowPosition.x, 8.0f - windowPosition.y));
        const float levelWeight = min(detailWeight, saturate(edgeDistance));
        if (levelWeight <= 0.0f)
            continue;

        // Precompute filterTexels before VTResolveLevel so texelFootprint dies immediately.
        const float filterTexels = computeDispGrad
            ? min(max(0.85f + max(dispMipBias, 0.0f) * 0.45f, 0.5f * texelFootprint), max((float)VT_BORDER_SIZE - 0.5f, 0.0f))
            : 0.0f;

        const uint2 ringPage = (uint2)logicalPage & 7u;
        const uint2 atlasPage = levelData.AtlasPageOrigin + ringPage;
        const float2 virtualUv =
            (float2(atlasPage) + frac(scaledPage)) / float2(VT_VIRTUAL_PAGE_COUNT_X, VT_VIRTUAL_PAGE_COUNT_Y);
        const VividVTPageSample vtSample = VividVT::ResolveLevel(virtualUv, 0u, positionCS);
        if (!vtSample.IsResidentAtRequestedMip())
            continue;

        const float2 physicalUv = VTComputePageLocalPhysicalUv(virtualUv, vtSample.lower.resolvedMip);
        const uint physicalPageId = vtSample.lower.physicalPageId;
        const float contrib = remainingWeight * levelWeight;

        // Fetch uniform layer group params right before each sample to avoid holding 9 extra live uints.
        {
            const uint group0 = VTGetLayerPhysicalGroup(0u);
            const uint group0Count = VTGetPhysicalGroupLayerCount(group0);
            const uint slice0 = physicalPageId * group0Count + min(VTGetLayerPhysicalLayer(0u), group0Count - 1u);
            accumBaseColor += VTApplyLayerColorSpace(
                VividSampleTerrainRVTPhysicalAtlasLod0(group0, physicalUv, slice0).rgb,
                0u) * contrib;
        }

        {
            const uint group1 = VTGetLayerPhysicalGroup(1u);
            const uint group1Count = VTGetPhysicalGroupLayerCount(group1);
            const uint slice1 = physicalPageId * group1Count + min(VTGetLayerPhysicalLayer(1u), group1Count - 1u);
            const float4 rawNormal = VividSampleTerrainRVTPhysicalAtlasLod0(group1, physicalUv, slice1);
            const float2 normalXY = (VTGetLayerEncoding(1u) == 2u ? rawNormal.rg : rawNormal.wy) * 2.0f - 1.0f;
            accumNormalTS += float3(normalXY, sqrt(saturate(1.0f - dot(normalXY, normalXY)))) * contrib;
        }

        {
            const uint group2 = VTGetLayerPhysicalGroup(2u);
            const uint group2Count = VTGetPhysicalGroupLayerCount(group2);
            const uint slice2 = physicalPageId * group2Count + min(VTGetLayerPhysicalLayer(2u), group2Count - 1u);
            if (computeDispGrad && filterTexels > 1e-3f)
            {
                float4 avgMask;
                float2 dH_dTexel;
                VividSampleTerrainRVTPhysicalCache4TapMaskAndGrad(
                    group2,
                    physicalUv,
                    slice2,
                    filterTexels,
                    avgMask,
                    dH_dTexel);
                accumMask += VTApplyLayerEncoding(avgMask, 2u) * contrib;
                accumDispGradUV += (dH_dTexel * totalTexelCount) * contrib;
            }
            else
            {
                accumMask += VTApplyLayerEncoding(
                    VividSampleTerrainRVTPhysicalAtlasLod0(group2, physicalUv, slice2),
                    2u) * contrib;
            }
        }

        remainingWeight *= (1.0f - levelWeight);
        sampledAnyLevel = true;

        if (remainingWeight <= 1e-4f)
        {
            remainingWeight = 0.0f;
            break;
        }
    }
    return sampledAnyLevel;
}

// Front-to-back (finest Level 0 -> 1 -> 2) Terrain RVT surface composition with early-out
// once remainingWeight drops to zero, avoiding redundant coarser-level and Composite fetches.
bool VividResolveTerrainRVTFrontToBack(
    const uint recordIndex,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    out float3 accumBaseColor,
    out float3 accumNormalTS,
    out float4 accumMask,
    out float remainingWeight,
    out VividTerrainRVTResolvedPageCache pageCache)
{
    accumBaseColor = 0.0.xxx;
    accumNormalTS = 0.0.xxx;
    accumMask = 0.0.xxxx;
    remainingWeight = 1.0f;
    pageCache = (VividTerrainRVTResolvedPageCache)0;

    if (_VividTerrainRVTEnabled == 0u || recordIndex >= _VividTerrainRVTRecordCount)
        return false;

    const TerrainRuntimeVirtualTextureRecordGPUData recordData =
        _VividTerrainRVTRecords[recordIndex];
    bool sampledAnyLevel = false;
    [loop]
    for (uint levelIndex = 0u; levelIndex < 3u; ++levelIndex)
    {
        if (levelIndex >= recordData.LevelCount)
            break;

        const TerrainRuntimeVirtualTextureLevelGPUData levelData =
            _VividTerrainRVTLevels[recordData.LevelStartIndex + levelIndex];
        float levelWeight;
        float3 levelBaseColor;
        float3 levelNormalTS;
        float4 levelMask;
        float2 levelMaskUv;
        uint levelMaskSlice;
        float2 levelTotalPages;
        if (!VividTrySampleTerrainRVTLevelEx(
                levelData,
                terrainUv,
                terrainUvDdx,
                terrainUvDdy,
                positionCS,
                levelWeight,
                levelBaseColor,
                levelNormalTS,
                levelMask,
                levelMaskUv,
                levelMaskSlice,
                levelTotalPages))
        {
            continue;
        }

        const bool isFirstHit = (pageCache.Valid == 0u);
        if (isFirstHit)
        {
            pageCache.Valid = 1u;
            pageCache.LevelIndex = levelIndex;
            pageCache.FullCoverage = (levelWeight >= (1.0f - 1e-4f)) ? 1u : 0u;
            pageCache.MaskPhysicalUv = levelMaskUv;
            pageCache.MaskPhysicalSlice = levelMaskSlice;
            pageCache.TotalPageCount = levelTotalPages;
        }

        const float contrib = remainingWeight * levelWeight;
        accumBaseColor += levelBaseColor * contrib;
        accumNormalTS += levelNormalTS * contrib;
        accumMask += levelMask * contrib;
        remainingWeight *= (1.0f - levelWeight);
        sampledAnyLevel = true;

        if (remainingWeight <= 1e-4f)
        {
            remainingWeight = 0.0f;
            break;
        }
    }
    return sampledAnyLevel;
}

bool VividResolveTerrainRVT(
    const uint recordIndex,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    inout float3 baseColor,
    inout float3 normalTS,
    inout float4 mask)
{
    float3 accumBaseColor;
    float3 accumNormalTS;
    float4 accumMask;
    float remainingWeight;
    VividTerrainRVTResolvedPageCache unusedCache;
    if (!VividResolveTerrainRVTFrontToBack(
            recordIndex,
            terrainUv,
            terrainUvDdx,
            terrainUvDdy,
            positionCS,
            accumBaseColor,
            accumNormalTS,
            accumMask,
            remainingWeight,
            unusedCache))
    {
        return false;
    }

    if (remainingWeight > 0.0f)
    {
        baseColor = accumBaseColor + baseColor * remainingWeight;
        normalTS = SafeNormalize(accumNormalTS + normalTS * remainingWeight);
        mask = accumMask + mask * remainingWeight;
    }
    else
    {
        baseColor = accumBaseColor;
        normalTS = SafeNormalize(accumNormalTS);
        mask = accumMask;
    }
    return true;
}

// Read-only height sampling for Nanite Tessellation micro-vertices.
// Walks front-to-back (finest Level 0 -> 1 -> 2) with early-out once covered,
// using the 2-arg read-only VividVT::ResolveLevel overload (zero VT feedback writes).
bool VividResolveTerrainRVTHeightFrontToBack(
    const uint recordIndex,
    const float2 terrainUv,
    const float mipBias,
    out float4 accumMask,
    out float remainingWeight)
{
    accumMask = 0.0.xxxx;
    remainingWeight = 1.0f;

    if (_VividTerrainRVTEnabled == 0u || recordIndex >= _VividTerrainRVTRecordCount)
        return false;

    const TerrainRuntimeVirtualTextureRecordGPUData recordData =
        _VividTerrainRVTRecords[recordIndex];
    bool sampledAnyLevel = false;
    const float clampedBias = max(mipBias, 0.0f);
    const uint physicalGroup = VTGetLayerPhysicalGroup(2u);
    const uint groupLayerCount = VTGetPhysicalGroupLayerCount(physicalGroup);
    const uint physicalLayer = min(VTGetLayerPhysicalLayer(2u), groupLayerCount - 1u);
    const float borderLimit = max((float)VT_BORDER_SIZE - 0.5f, 0.0f);
    const float filterTexels = min(0.85f + clampedBias * 0.45f, borderLimit);

    [loop]
    for (uint levelIndex = 0u; levelIndex < 3u; ++levelIndex)
    {
        if (levelIndex >= recordData.LevelCount)
            break;

        const float levelKeep = saturate((float)(levelIndex + 1u) - clampedBias);
        if (levelKeep <= 1e-4f)
            continue;

        const TerrainRuntimeVirtualTextureLevelGPUData levelData =
            _VividTerrainRVTLevels[recordData.LevelStartIndex + levelIndex];
        const float2 totalPageCount = max((float2)levelData.TotalPageCount, 1.0.xx);
        float2 scaledPage = saturate(terrainUv) * totalPageCount;
        scaledPage = min(scaledPage, totalPageCount - 1e-5);
        const int2 logicalPage = (int2)floor(scaledPage);
        const int2 localPage = logicalPage - levelData.WindowPageOrigin;
        if (any(localPage < 0) || any(localPage >= 8))
            continue;

        const float2 windowPosition = scaledPage - (float2)levelData.WindowPageOrigin;
        const float edgeDistance = min(
            min(windowPosition.x, windowPosition.y),
            min(8.0 - windowPosition.x, 8.0 - windowPosition.y));
        const float levelWeight = min(levelKeep, saturate(edgeDistance));
        if (levelWeight <= 0.0f)
            continue;

        const uint2 ringPage = (uint2)logicalPage & 7u;
        const uint2 atlasPage = levelData.AtlasPageOrigin + ringPage;
        const float2 virtualUv =
            (float2(atlasPage) + frac(scaledPage)) / float2(VT_VIRTUAL_PAGE_COUNT_X, VT_VIRTUAL_PAGE_COUNT_Y);
        const VividVTPageSample vtSample = VividVT::ResolveLevel(virtualUv, 0u);
        if (!vtSample.IsResidentAtRequestedMip())
            continue;

        const float2 physicalUv = VTComputePageLocalPhysicalUv(virtualUv, vtSample.lower.resolvedMip);
        const uint physicalSlice = vtSample.lower.physicalPageId * groupLayerCount + physicalLayer;
        float4 filteredMask;
        if (filterTexels > 1e-3f)
        {
            float4 m0, m1, m2, m3;
            filteredMask = VTApplyLayerEncoding(
                VividSampleTerrainRVTPhysicalCache4Tap(
                    physicalGroup,
                    physicalUv,
                    physicalSlice,
                    filterTexels,
                    m0,
                    m1,
                    m2,
                    m3),
                2u);
        }
        else
        {
            filteredMask = VTApplyLayerEncoding(
                VividSampleTerrainRVTPhysicalAtlasLod0(physicalGroup, physicalUv, physicalSlice),
                2u);
        }

        const float contrib = remainingWeight * levelWeight;
        accumMask += filteredMask * contrib;
        remainingWeight *= (1.0f - levelWeight);
        sampledAnyLevel = true;

        if (remainingWeight <= 1e-4f)
        {
            remainingWeight = 0.0f;
            break;
        }
    }
    return sampledAnyLevel;
}

bool VividResolveTerrainRVTHeight(
    const uint recordIndex,
    const float2 terrainUv,
    const float mipBias,
    inout float4 mask)
{
    float4 accumMask;
    float remainingWeight;
    if (!VividResolveTerrainRVTHeightFrontToBack(
            recordIndex,
            terrainUv,
            mipBias,
            accumMask,
            remainingWeight))
    {
        return false;
    }

    mask = remainingWeight > 0.0f
        ? (accumMask + mask * remainingWeight)
        : accumMask;
    return true;
}

// Single-pass front-to-back read-only RVT height + analytic 4-tap box gradient in terrainUv space.
// Reuses cachedPage from VividResolveTerrainRVTFrontToBack when levelIndex matches (0 extra PT loads).
bool VividResolveTerrainRVTHeightAndGrad(
    const uint recordIndex,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float mipBias,
    const VividTerrainRVTResolvedPageCache cachedPage,
    const float fallbackHeight,
    out float height01,
    out float2 gradTerrainUV)
{
    height01 = fallbackHeight;
    gradTerrainUV = 0.0.xx;

    if (_VividTerrainRVTEnabled == 0u || recordIndex >= _VividTerrainRVTRecordCount)
        return false;

    bool sampledAnyLevel = false;
    float accumHeight = 0.0f;
    float2 accumGradUV = 0.0.xx;
    float remainingWeight = 1.0f;

    const float clampedBias = max(mipBias, 0.0f);
    const uint physicalGroup = VTGetLayerPhysicalGroup(2u);
    const uint groupLayerCount = VTGetPhysicalGroupLayerCount(physicalGroup);
    const uint physicalLayer = min(VTGetLayerPhysicalLayer(2u), groupLayerCount - 1u);
    const float borderLimit = max((float)VT_BORDER_SIZE - 0.5f, 0.0f);
    const float baseFilterTexels = 0.85f + clampedBias * 0.45f;
    const bool useLevel0CachedFastPath =
        cachedPage.Valid != 0u
        && cachedPage.LevelIndex == 0u
        && cachedPage.FullCoverage != 0u
        && clampedBias <= 1e-4f;

    uint levelStartIndex = 0u;
    uint levelCount = 1u;
    if (!useLevel0CachedFastPath)
    {
        const TerrainRuntimeVirtualTextureRecordGPUData recordData =
            _VividTerrainRVTRecords[recordIndex];
        levelStartIndex = recordData.LevelStartIndex;
        levelCount = recordData.LevelCount;
    }

    [loop]
    for (uint levelIndex = 0u; levelIndex < 3u; ++levelIndex)
    {
        if (levelIndex >= levelCount)
            break;

        float levelWeight;
        float2 totalPageCount;
        float2 physicalUv;
        uint physicalSlice;

        if (useLevel0CachedFastPath)
        {
            // Fast path: surface resolve already hit Level 0 with 100% coverage and mipBias == 0.
            // Skip RVT record/level loads, clipmap window checks, and page table lookup entirely
            // while sharing the single 4-tap sampler call site below.
            levelWeight = 1.0f;
            totalPageCount = cachedPage.TotalPageCount;
            physicalUv = cachedPage.MaskPhysicalUv;
            physicalSlice = cachedPage.MaskPhysicalSlice;
        }
        else
        {
            const float levelKeep = saturate((float)(levelIndex + 1u) - clampedBias);
            if (levelKeep <= 1e-4f)
                continue;

            const TerrainRuntimeVirtualTextureLevelGPUData levelData =
                _VividTerrainRVTLevels[levelStartIndex + levelIndex];
            totalPageCount = max((float2)levelData.TotalPageCount, 1.0.xx);
            float2 scaledPage = saturate(terrainUv) * totalPageCount;
            scaledPage = min(scaledPage, totalPageCount - 1e-5);
            const int2 logicalPage = (int2)floor(scaledPage);
            const int2 localPage = logicalPage - levelData.WindowPageOrigin;
            if (any(localPage < 0) || any(localPage >= 8))
                continue;

            const float2 windowPosition = scaledPage - (float2)levelData.WindowPageOrigin;
            const float edgeDistance = min(
                min(windowPosition.x, windowPosition.y),
                min(8.0 - windowPosition.x, 8.0 - windowPosition.y));
            levelWeight = min(levelKeep, saturate(edgeDistance));
            if (levelWeight <= 0.0f)
                continue;

            if (cachedPage.Valid != 0u && cachedPage.LevelIndex == levelIndex)
            {
                physicalUv = cachedPage.MaskPhysicalUv;
                physicalSlice = cachedPage.MaskPhysicalSlice;
            }
            else
            {
                const uint2 ringPage = (uint2)logicalPage & 7u;
                const uint2 atlasPage = levelData.AtlasPageOrigin + ringPage;
                const float2 virtualUv =
                    (float2(atlasPage) + frac(scaledPage)) / float2(VT_VIRTUAL_PAGE_COUNT_X, VT_VIRTUAL_PAGE_COUNT_Y);
                const VividVTPageSample vtSample = VividVT::ResolveLevel(virtualUv, 0u);
                if (!vtSample.IsResidentAtRequestedMip())
                    continue;

                physicalUv = VTComputePageLocalPhysicalUv(virtualUv, vtSample.lower.resolvedMip);
                physicalSlice = vtSample.lower.physicalPageId * groupLayerCount + physicalLayer;
            }
        }

        const float2 totalTexelCount = totalPageCount * (float)VT_PAGE_SIZE;
        const float texelFootprint = max(
            length(terrainUvDdx * totalTexelCount),
            length(terrainUvDdy * totalTexelCount));
        const float filterTexels = min(max(baseFilterTexels, 0.5f * texelFootprint), borderLimit);

        float levelHeight;
        float2 levelGradUV = 0.0.xx;
        if (filterTexels > 1e-3f)
        {
            float4 m0, m1, m2, m3;
            const float4 avgMask = VividSampleTerrainRVTPhysicalCache4Tap(
                physicalGroup,
                physicalUv,
                physicalSlice,
                filterTexels,
                m0,
                m1,
                m2,
                m3);
            levelHeight = saturate(avgMask.b);

            const float h0 = saturate(m0.b);
            const float h1 = saturate(m1.b);
            const float h2 = saturate(m2.b);
            const float h3 = saturate(m3.b);
            const float invSpan = rcp(max(4.0f * filterTexels, 1e-4f));
            const float2 dH_dTexel = float2(
                ((h1 + h3) - (h0 + h2)) * invSpan,
                ((h2 + h3) - (h0 + h1)) * invSpan);
            levelGradUV = dH_dTexel * totalTexelCount;
        }
        else
        {
            levelHeight = saturate(
                VividSampleTerrainRVTPhysicalAtlasLod0(physicalGroup, physicalUv, physicalSlice).b);
        }

        const float contrib = remainingWeight * levelWeight;
        accumHeight += levelHeight * contrib;
        accumGradUV += levelGradUV * contrib;
        remainingWeight *= (1.0f - levelWeight);
        sampledAnyLevel = true;

        if (remainingWeight <= 1e-4f)
        {
            remainingWeight = 0.0f;
            break;
        }
    }

    if (!sampledAnyLevel)
        return false;

    height01 = remainingWeight > 0.0f
        ? saturate(accumHeight + fallbackHeight * remainingWeight)
        : saturate(accumHeight);
    gradTerrainUV = accumGradUV;
    return true;
}

#endif
