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

float3 VividDecodeTerrainRVTNormal(float4 packedNormal)
{
    const float2 normalXY = packedNormal.wy * 2.0 - 1.0;
    return float3(normalXY, sqrt(saturate(1.0 - dot(normalXY, normalXY))));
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
    blendWeight = 0.0;
    baseColor = 0.0.xxx;
    normalTS = float3(0.0, 0.0, 1.0);
    mask = 1.0.xxxx;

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

    baseColor = VTApplyLayerColorSpace(vtSample.SampleLayerDirectLod0(0u).rgb, 0u);
    normalTS = VividDecodeTerrainRVTNormal(vtSample.SampleLayerDirectLod0(1u));
    mask = vtSample.SampleLayerDirectLod0(2u);
    return true;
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
    if (_VividTerrainRVTEnabled == 0u || recordIndex >= _VividTerrainRVTRecordCount)
        return false;

    const TerrainRuntimeVirtualTextureRecordGPUData recordData =
        _VividTerrainRVTRecords[recordIndex];
    bool sampledAnyLevel = false;
    [unroll]
    for (int reverseLevelIndex = 2; reverseLevelIndex >= 0; --reverseLevelIndex)
    {
        if ((uint)reverseLevelIndex >= recordData.LevelCount)
            continue;

        const TerrainRuntimeVirtualTextureLevelGPUData levelData =
            _VividTerrainRVTLevels[recordData.LevelStartIndex + (uint)reverseLevelIndex];
        float levelWeight;
        float3 levelBaseColor;
        float3 levelNormalTS;
        float4 levelMask;
        if (!VividTrySampleTerrainRVTLevel(
                levelData,
                terrainUv,
                terrainUvDdx,
                terrainUvDdy,
                positionCS,
                levelWeight,
                levelBaseColor,
                levelNormalTS,
                levelMask))
        {
            continue;
        }

        baseColor = lerp(baseColor, levelBaseColor, levelWeight);
        normalTS = SafeNormalize(lerp(normalTS, levelNormalTS, levelWeight));
        mask = lerp(mask, levelMask, levelWeight);
        sampledAnyLevel = true;
    }
    return sampledAnyLevel;
}

// Read-only height sampling for Nanite Tessellation micro-vertices.
// Samples the finest resident RVT clipmap level (Level 2 -> 1 -> 0) with smooth
// mipBias level attenuation and clipmap window edge feathering, without rejecting
// high-resolution RVT levels via coarse screen-space footprint heuristics.
bool VividResolveTerrainRVTHeight(
    const uint recordIndex,
    const float2 terrainUv,
    const float mipBias,
    inout float4 mask)
{
    if (_VividTerrainRVTEnabled == 0u || recordIndex >= _VividTerrainRVTRecordCount)
        return false;

    const TerrainRuntimeVirtualTextureRecordGPUData recordData =
        _VividTerrainRVTRecords[recordIndex];
    bool sampledAnyLevel = false;
    const float clampedBias = max(mipBias, 0.0f);
    [unroll]
    for (int reverseLevelIndex = 2; reverseLevelIndex >= 0; --reverseLevelIndex)
    {
        if ((uint)reverseLevelIndex >= recordData.LevelCount)
            continue;

        const float levelKeep = saturate((float)(reverseLevelIndex + 1) - clampedBias);
        if (levelKeep <= 1e-4f)
            continue;

        const TerrainRuntimeVirtualTextureLevelGPUData levelData =
            _VividTerrainRVTLevels[recordData.LevelStartIndex + (uint)reverseLevelIndex];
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
        const VividVTPageSample vtSample = VividVT::ResolveLevel(virtualUv, 0u, float4(0.0f, 0.0f, 0.0f, 1.0f));
        if (!vtSample.IsResidentAtRequestedMip())
            continue;

        // 4-tap bilinear pre-filter strictly inside the baked physical page border.
        // Smooths 1-texel height spikes before micro-vertex displacement to prevent
        // Nyquist stair-stepping and vertical cliff stretching at grazing angles.
        const float3 uvw = VTComputePhysicalUVWLayer(virtualUv, vtSample.lower, 2u);
        const uint physicalGroup = VTGetLayerPhysicalGroup(2u);
        const float invPhysSize = rcp(max((float)VT_PHYSICAL_PAGE_SIZE, 1.0f));
        const float borderLimit = max((float)VT_BORDER_SIZE - 0.5f, 0.0f);
        const float filterTexels = min(0.85f + clampedBias * 0.45f, borderLimit);
        const float2 tapOffset = filterTexels * invPhysSize;
        float4 filteredMask;
        if (filterTexels > 1e-3f)
        {
            const float4 m0 = VTSamplePhysicalCacheGroup(physicalGroup, float3(uvw.xy + float2(-tapOffset.x, -tapOffset.y), uvw.z));
            const float4 m1 = VTSamplePhysicalCacheGroup(physicalGroup, float3(uvw.xy + float2( tapOffset.x, -tapOffset.y), uvw.z));
            const float4 m2 = VTSamplePhysicalCacheGroup(physicalGroup, float3(uvw.xy + float2(-tapOffset.x,  tapOffset.y), uvw.z));
            const float4 m3 = VTSamplePhysicalCacheGroup(physicalGroup, float3(uvw.xy + float2( tapOffset.x,  tapOffset.y), uvw.z));
            filteredMask = VTApplyLayerEncoding(0.25f * (m0 + m1 + m2 + m3), 2u);
        }
        else
        {
            filteredMask = vtSample.SampleLayerDirectLod0(2u);
        }

        mask = lerp(mask, filteredMask, levelWeight);
        sampledAnyLevel = true;
    }
    return sampledAnyLevel;
}

#endif
