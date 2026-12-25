#ifndef VIVIDRP_VIRTUAL_TEXTURE_INCLUDED
#define VIVIDRP_VIRTUAL_TEXTURE_INCLUDED

#ifndef VIVID_VT_MAX_MIPS
#define VIVID_VT_MAX_MIPS 16
#endif

#ifndef VIVID_VT_MAX_ANISOTROPY
#define VIVID_VT_MAX_ANISOTROPY 8.0
#endif

StructuredBuffer<uint> _VTPageTable;
TEXTURE2D(_VTPhysicalCache);
TEXTURE2D(_VTPhysicalCache1);
TEXTURE2D(_VTPhysicalCache2);
TEXTURE2D(_VTPhysicalCache3);
SAMPLER(sampler_VTPhysicalCache);
float4 _VTLayerFallbacks[4];
float4 _VTPhysicalCacheParams[4]; // xy = invAtlasSize, z = tileCountX, w = invTileCountX

#if defined(VIVID_VT_ENABLE_FEEDBACK_RW_COMPUTE)
#ifndef VIVID_VT_ENABLE_FEEDBACK_RW
#define VIVID_VT_ENABLE_FEEDBACK_RW 1
#endif
globallycoherent RWStructuredBuffer<uint4> _VTFeedbackRequests;
RWStructuredBuffer<uint> _VTFeedbackCounter;
globallycoherent RWStructuredBuffer<uint4> _VTFeedbackResidentHash;
#elif defined(VIVID_VT_ENABLE_FEEDBACK_RW)
globallycoherent RWStructuredBuffer<uint4> _VTFeedbackRequests : register(u5);
RWStructuredBuffer<uint> _VTFeedbackCounter : register(u6);
globallycoherent RWStructuredBuffer<uint4> _VTFeedbackResidentHash : register(u7);
#else
StructuredBuffer<uint4> _VTFeedbackRequests;
StructuredBuffer<uint> _VTFeedbackCounter;
StructuredBuffer<uint4> _VTFeedbackResidentHash;
#endif

float _VTSpaceParams[33];
float _VTMipOffsets[VIVID_VT_MAX_MIPS];
int _VTDebugMode;
int _VTFeedbackEnabled;
int _VTFeedbackFrameIndex;
int _VTFeedbackSampleRate;
int _VTFeedbackRequestCapacity;
int _VTFeedbackResidentHashCapacity;
float4 _VTFeedbackViewParams;
float _VTAdaptiveMipBias;

#define VT_SPACE_ID               ((int)_VTSpaceParams[0])
#define VT_PAGE_SIZE              ((int)_VTSpaceParams[1])
#define VT_BORDER_SIZE            ((int)_VTSpaceParams[2])
#define VT_PHYSICAL_PAGE_SIZE     ((int)_VTSpaceParams[3])
#define VT_VIRTUAL_PAGE_COUNT_X   ((int)_VTSpaceParams[4])
#define VT_VIRTUAL_PAGE_COUNT_Y   ((int)_VTSpaceParams[5])
#define VT_MIP_COUNT              ((int)_VTSpaceParams[6])
#define VT_CACHE_PAGE_COUNT       ((int)_VTSpaceParams[7])
#define VT_FEEDBACK_CAPACITY      ((int)_VTSpaceParams[8])
#define VT_PAGE_TABLE_ENTRY_COUNT ((int)_VTSpaceParams[9])
#define VT_PHYSICAL_PAGE_WIDTH    ((int)_VTSpaceParams[10])
#define VT_PHYSICAL_PAGE_HEIGHT   ((int)_VTSpaceParams[11])
#define VT_LAYER_COUNT            ((int)_VTSpaceParams[12])
#define VT_BASE_COLOR_LAYER       ((int)_VTSpaceParams[13])
#define VT_NORMAL_LAYER           ((int)_VTSpaceParams[14])
#define VT_MASK_LAYER             ((int)_VTSpaceParams[15])
#define VT_LAYER0_SRGB            ((int)_VTSpaceParams[16])
#define VT_LAYER1_SRGB            ((int)_VTSpaceParams[17])
#define VT_LAYER2_SRGB            ((int)_VTSpaceParams[18])
#define VT_LAYER3_SRGB            ((int)_VTSpaceParams[19])
#define VT_PHYSICAL_GROUP0_LAYER_COUNT ((int)_VTSpaceParams[20])
#define VT_PHYSICAL_GROUP1_LAYER_COUNT ((int)_VTSpaceParams[21])
#define VT_PHYSICAL_GROUP2_LAYER_COUNT ((int)_VTSpaceParams[22])
#define VT_PHYSICAL_GROUP3_LAYER_COUNT ((int)_VTSpaceParams[23])
#define VT_LAYER0_PHYSICAL_GROUP  ((int)_VTSpaceParams[24])
#define VT_LAYER1_PHYSICAL_GROUP  ((int)_VTSpaceParams[25])
#define VT_LAYER2_PHYSICAL_GROUP  ((int)_VTSpaceParams[26])
#define VT_LAYER3_PHYSICAL_GROUP  ((int)_VTSpaceParams[27])
#define VT_LAYER0_PHYSICAL_LAYER  ((int)_VTSpaceParams[28])
#define VT_LAYER1_PHYSICAL_LAYER  ((int)_VTSpaceParams[29])
#define VT_LAYER2_PHYSICAL_LAYER  ((int)_VTSpaceParams[30])
#define VT_LAYER3_PHYSICAL_LAYER  ((int)_VTSpaceParams[31])
#define VT_LAYER_ENCODING_WORD    ((int)_VTSpaceParams[32])
#define VT_FEEDBACK_REQUEST_COUNTER_INDEX 0
#define VT_FEEDBACK_FALLBACK_SAMPLE_COUNTER_INDEX 1
#define VT_FEEDBACK_RESIDENT_ACCESS_COUNTER_INDEX 2
#define VT_FEEDBACK_FAULT_OVERFLOW_COUNTER_INDEX 3
#define VT_FEEDBACK_RESIDENT_OVERFLOW_COUNTER_INDEX 4
#define VT_FEEDBACK_RESIDENT_FALLBACK_COUNTER_INDEX 5
#define VT_FEEDBACK_WEIGHTED_RESOLVED_SAMPLE_COUNTER_INDEX 6
#define VT_FEEDBACK_ACCEPTED_FAULT_COUNTER_INDEX 7
#define VT_FEEDBACK_RESIDENT_HASH_LOCK_BIT 0x80000000u
#define VT_FEEDBACK_RESIDENT_HASH_EPOCH_MASK 0x7FFFFFFFu
#define VT_FEEDBACK_RESIDENT_HASH_MAX_PROBES 16u
#define VT_FEEDBACK_OUTPUT_OVERFLOW_SENTINEL 0xFFFFFFFFu
#define VT_FEEDBACK_HASH_RESIDENT_PUBLISHED_BIT 0x80000000u
#define VT_FEEDBACK_HASH_OUTPUT_INDEX_MASK 0x7FFFFFFFu
#define VT_PAGE_TABLE_PHYSICAL_PAGE_ID_BITS 20u
#define VT_PAGE_TABLE_RESOLVED_MIP_BITS 6u
#define VT_PAGE_TABLE_PHYSICAL_PAGE_ID_MASK ((1u << VT_PAGE_TABLE_PHYSICAL_PAGE_ID_BITS) - 1u)
#define VT_PAGE_TABLE_RESOLVED_MIP_MASK ((1u << VT_PAGE_TABLE_RESOLVED_MIP_BITS) - 1u)
#define VT_PAGE_TABLE_RESIDENT_BIT 26u
#define VT_PAGE_TABLE_FALLBACK_BIT 27u
#define VT_PAGE_TABLE_PENDING_UPLOAD_BIT 28u
#define VT_PAGE_TABLE_LOCKED_BIT 29u
#define VT_PAGE_TABLE_TRANSITION_PHASE_BIT 30u
#define VT_PAGE_TABLE_TRANSITION_PHASE_MASK 3u

struct VTResolvedAddress
{
    uint physicalPageId;
    uint resolvedMip;
    bool resident;
    bool fallback;
    bool pendingUpload;
    bool locked;
    uint transitionPhase;
    bool valid;
};

struct VTMipRange
{
    float level;
    uint lowerMip;
    uint upperMip;
    float blend;
};

uint VTGetPageCount(uint baseCount, uint mip)
{
    return max(1u, baseCount >> mip);
}

uint2 VTGetPageCoord(float2 virtualUv, uint mip)
{
    uint pageCountX = VTGetPageCount((uint)VT_VIRTUAL_PAGE_COUNT_X, mip);
    uint pageCountY = VTGetPageCount((uint)VT_VIRTUAL_PAGE_COUNT_Y, mip);
    float2 clampedUv = saturate(virtualUv);
    uint2 pageCoord;
    pageCoord.x = min((uint)(clampedUv.x * pageCountX), pageCountX - 1u);
    pageCoord.y = min((uint)(clampedUv.y * pageCountY), pageCountY - 1u);
    return pageCoord;
}

float2 VTComputePageLocalUv(float2 virtualUv, uint mip, uint2 pageCoord)
{
    float2 pageCount = float2(
        VTGetPageCount((uint)VT_VIRTUAL_PAGE_COUNT_X, mip),
        VTGetPageCount((uint)VT_VIRTUAL_PAGE_COUNT_Y, mip));
    float2 pageUv = saturate(virtualUv) * pageCount;
    return saturate(pageUv - float2(pageCoord.x, pageCoord.y));
}

uint VTGetFlatPageIndex(uint2 pageCoord, uint mip)
{
    uint pageCountX = VTGetPageCount((uint)VT_VIRTUAL_PAGE_COUNT_X, mip);
    return (uint)_VTMipOffsets[mip] + pageCoord.y * pageCountX + pageCoord.x;
}

float VTMipLevelAniso2D(float2 dUVdx, float2 dUVdy)
{
    float px = max(dot(dUVdx, dUVdx), 1e-8);
    float py = max(dot(dUVdy, dUVdy), 1e-8);
    float minLevel = 0.5 * log2(min(px, py));
    float maxLevel = 0.5 * log2(max(px, py));
    float maxAnisotropy = min(
        VIVID_VT_MAX_ANISOTROPY,
        max((float)VT_BORDER_SIZE, 1.0));
    float anisoBias = min(maxLevel - minLevel, log2(maxAnisotropy));
    return maxLevel - anisoBias;
}

float VTComputeRequestedMipLevel(float2 virtualUv)
{
    float2 virtualTexelCount = float2(
        max((float)(VT_VIRTUAL_PAGE_COUNT_X * VT_PAGE_SIZE), 1.0),
        max((float)(VT_VIRTUAL_PAGE_COUNT_Y * VT_PAGE_SIZE), 1.0));
    float2 dx = ddx(virtualUv * virtualTexelCount);
    float2 dy = ddy(virtualUv * virtualTexelCount);
    float requestedMip = VTMipLevelAniso2D(dx, dy) + max(_VTAdaptiveMipBias, 0.0);
    return clamp(requestedMip, 0.0, (float)max(VT_MIP_COUNT - 1, 0));
}

float VTComputeRequestedMipLevelGrad(float2 virtualUvDdx, float2 virtualUvDdy, uint maxMip)
{
    float2 virtualTexelCount = float2(
        max((float)(VT_VIRTUAL_PAGE_COUNT_X * VT_PAGE_SIZE), 1.0),
        max((float)(VT_VIRTUAL_PAGE_COUNT_Y * VT_PAGE_SIZE), 1.0));
    float2 dx = virtualUvDdx * virtualTexelCount;
    float2 dy = virtualUvDdy * virtualTexelCount;
    float requestedMip = VTMipLevelAniso2D(dx, dy) + max(_VTAdaptiveMipBias, 0.0);
    uint clampedMaxMip = min(maxMip, (uint)max(VT_MIP_COUNT - 1, 0));
    return clamp(requestedMip, 0.0, (float)clampedMaxMip);
}

uint VTComputeRequestedMip(float2 virtualUv)
{
    return (uint)floor(VTComputeRequestedMipLevel(virtualUv));
}

VTMipRange VTComputeRequestedMipRange(float2 virtualUv)
{
    float mipLevel = VTComputeRequestedMipLevel(virtualUv);
    uint maxMip = (uint)max(VT_MIP_COUNT - 1, 0);
    uint lowerMip = min((uint)floor(mipLevel), maxMip);
    uint upperMip = min(lowerMip + 1u, maxMip);

    VTMipRange range;
    range.level = mipLevel;
    range.lowerMip = lowerMip;
    range.upperMip = upperMip;
    float blend = upperMip == lowerMip ? 0.0 : saturate(mipLevel - (float)lowerMip);
    if (blend <= 1e-4)
    {
        range.upperMip = lowerMip;
        blend = 0.0;
    }
    else if (blend >= 1.0 - 1e-4)
    {
        range.lowerMip = upperMip;
        blend = 0.0;
    }
    range.blend = blend;
    return range;
}

VTMipRange VTComputeRequestedMipRangeGrad(
    float2 virtualUv,
    float2 virtualUvDdx,
    float2 virtualUvDdy,
    uint maxMip)
{
    float mipLevel = VTComputeRequestedMipLevelGrad(virtualUvDdx, virtualUvDdy, maxMip);
    uint clampedMaxMip = min(maxMip, (uint)max(VT_MIP_COUNT - 1, 0));
    uint lowerMip = min((uint)floor(mipLevel), clampedMaxMip);
    uint upperMip = min(lowerMip + 1u, clampedMaxMip);

    VTMipRange range;
    range.level = mipLevel;
    range.lowerMip = lowerMip;
    range.upperMip = upperMip;
    float blend = upperMip == lowerMip ? 0.0 : saturate(mipLevel - (float)lowerMip);
    if (blend <= 1e-4)
    {
        range.upperMip = lowerMip;
        blend = 0.0;
    }
    else if (blend >= 1.0 - 1e-4)
    {
        range.lowerMip = upperMip;
        blend = 0.0;
    }
    range.blend = blend;
    return range;
}

VTResolvedAddress VTResolveAddress(float2 virtualUv, uint requestedMip)
{
    uint clampedMip = min(requestedMip, (uint)max(VT_MIP_COUNT - 1, 0));
    uint2 pageCoord = VTGetPageCoord(virtualUv, clampedMip);
    uint flatIndex = VTGetFlatPageIndex(pageCoord, clampedMip);
    uint packedEntry = _VTPageTable[flatIndex];

    VTResolvedAddress resolved;
    resolved.physicalPageId = packedEntry & VT_PAGE_TABLE_PHYSICAL_PAGE_ID_MASK;
    resolved.resolvedMip =
        (packedEntry >> VT_PAGE_TABLE_PHYSICAL_PAGE_ID_BITS) & VT_PAGE_TABLE_RESOLVED_MIP_MASK;
    resolved.resident = (packedEntry & (1u << VT_PAGE_TABLE_RESIDENT_BIT)) != 0u;
    resolved.fallback = (packedEntry & (1u << VT_PAGE_TABLE_FALLBACK_BIT)) != 0u;
    resolved.pendingUpload = (packedEntry & (1u << VT_PAGE_TABLE_PENDING_UPLOAD_BIT)) != 0u;
    resolved.locked = (packedEntry & (1u << VT_PAGE_TABLE_LOCKED_BIT)) != 0u;
    resolved.transitionPhase =
        (packedEntry >> VT_PAGE_TABLE_TRANSITION_PHASE_BIT) & VT_PAGE_TABLE_TRANSITION_PHASE_MASK;
    resolved.valid = resolved.resident || resolved.fallback;
    return resolved;
}

uint VTGetPhysicalGroupLayerCount(uint physicalGroup)
{
    uint clampedGroup = min(physicalGroup, 3u);
    return max((uint)(int)_VTSpaceParams[20u + clampedGroup], 1u);
}

uint VTGetLayerPhysicalGroup(uint layerIndex)
{
    uint clampedLayer = min(layerIndex, 3u);
    return (uint)max((int)_VTSpaceParams[24u + clampedLayer], 0);
}

uint VTGetLayerPhysicalLayer(uint layerIndex)
{
    uint clampedLayer = min(layerIndex, 3u);
    return (uint)max((int)_VTSpaceParams[28u + clampedLayer], 0);
}

float2 VTComputePageLocalPhysicalUv(float2 virtualUv, uint resolvedMip)
{
    uint2 resolvedPageCoord = VTGetPageCoord(virtualUv, resolvedMip);
    float2 localUv = VTComputePageLocalUv(virtualUv, resolvedMip, resolvedPageCoord);
    // Hardware texture filtering already applies the half-texel center convention.
    // Address page edges on the gutter boundary so bilinear sampling spans baked borders.
    float2 texelCoord = localUv * (float)VT_PAGE_SIZE + (float)VT_BORDER_SIZE;
    return texelCoord * rcp(max((float)VT_PHYSICAL_PAGE_SIZE, 1.0));
}

float2 VTComputeResolvedTexelGradient(float2 virtualUvGradient, uint resolvedMip)
{
    float2 pageCount = float2(
        VTGetPageCount((uint)VT_VIRTUAL_PAGE_COUNT_X, resolvedMip),
        VTGetPageCount((uint)VT_VIRTUAL_PAGE_COUNT_Y, resolvedMip));
    return virtualUvGradient * pageCount * (float)VT_PAGE_SIZE;
}

float3 VTComputePhysicalUVWLayer(float2 virtualUv, VTResolvedAddress resolved, uint layerIndex)
{
    if (!resolved.valid)
        return float3(0.0, 0.0, 0.0);

    float2 physicalUv = VTComputePageLocalPhysicalUv(virtualUv, resolved.resolvedMip);
    uint physicalGroup = VTGetLayerPhysicalGroup(layerIndex);
    uint groupLayerCount = VTGetPhysicalGroupLayerCount(physicalGroup);
    uint physicalLayer = min(VTGetLayerPhysicalLayer(layerIndex), groupLayerCount - 1u);
    uint physicalSlice = resolved.physicalPageId * groupLayerCount + physicalLayer;
    return float3(physicalUv, (float)physicalSlice);
}

float2 VTComputePhysicalAtlasUv(float3 uvw, uint2 atlasDimensions)
{
    uint physicalPageSize = max((uint)VT_PHYSICAL_PAGE_SIZE, 1u);
    uint tileCountX = max(atlasDimensions.x / physicalPageSize, 1u);
    uint tileIndex = (uint)max(uvw.z, 0.0);
    uint2 tileCoord = uint2(tileIndex % tileCountX, tileIndex / tileCountX);
    float2 atlasTexelCoord = float2(tileCoord * physicalPageSize)
        + saturate(uvw.xy) * (float)physicalPageSize;
    return atlasTexelCoord / max(float2(atlasDimensions), float2(1.0, 1.0));
}

float2 VTComputePhysicalAtlasUvFast(float2 physicalUv, uint tileIndex, float4 cacheParams)
{
    float physicalPageSize = max((float)VT_PHYSICAL_PAGE_SIZE, 1.0);
    uint tileCountX = max((uint)cacheParams.z, 1u);
    uint tileY = (uint)((float)tileIndex * cacheParams.w);
    if ((tileY + 1u) * tileCountX <= tileIndex)
        tileY++;
    uint tileX = tileIndex - tileY * tileCountX;
    float2 atlasTexelCoord = (float2((float)tileX, (float)tileY) + saturate(physicalUv)) * physicalPageSize;
    return atlasTexelCoord * cacheParams.xy;
}

float2 VTComputePhysicalAtlasGradient(
    float2 virtualUvGradient,
    uint resolvedMip,
    uint2 atlasDimensions)
{
    return VTComputeResolvedTexelGradient(virtualUvGradient, resolvedMip)
        / max(float2(atlasDimensions), float2(1.0, 1.0));
}

float4 VTSamplePhysicalCacheGroupPreparedLod0(
    uint physicalGroup,
    float2 physicalUv,
    uint physicalSlice)
{
    uint clampedGroup = min(physicalGroup, 3u);
    float4 cacheParams = _VTPhysicalCacheParams[clampedGroup];
    float2 atlasUv;
    if (cacheParams.z > 0.0)
    {
        atlasUv = VTComputePhysicalAtlasUvFast(physicalUv, physicalSlice, cacheParams);
    }
    else
    {
        uint width = 1u;
        uint height = 1u;
        if (clampedGroup == 1u)
            _VTPhysicalCache1.GetDimensions(width, height);
        else if (clampedGroup == 2u)
            _VTPhysicalCache2.GetDimensions(width, height);
        else if (clampedGroup == 3u)
            _VTPhysicalCache3.GetDimensions(width, height);
        else
            _VTPhysicalCache.GetDimensions(width, height);
        atlasUv = VTComputePhysicalAtlasUv(float3(physicalUv, (float)physicalSlice), uint2(width, height));
    }

    if (clampedGroup == 1u)
        return SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache1, sampler_VTPhysicalCache, atlasUv, 0.0);
    if (clampedGroup == 2u)
        return SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache2, sampler_VTPhysicalCache, atlasUv, 0.0);
    if (clampedGroup == 3u)
        return SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache3, sampler_VTPhysicalCache, atlasUv, 0.0);
    return SAMPLE_TEXTURE2D_LOD(_VTPhysicalCache, sampler_VTPhysicalCache, atlasUv, 0.0);
}

float4 VTSamplePhysicalCacheGroup(uint physicalGroup, float3 uvw)
{
    return VTSamplePhysicalCacheGroupPreparedLod0(physicalGroup, uvw.xy, (uint)max(uvw.z, 0.0));
}

float4 VTSamplePhysicalCacheGroupGradPrepared(
    uint physicalGroup,
    float2 physicalUv,
    uint physicalSlice,
    float2 texelDdx,
    float2 texelDdy)
{
    uint clampedGroup = min(physicalGroup, 3u);
    float4 cacheParams = _VTPhysicalCacheParams[clampedGroup];
    float2 atlasUv = VTComputePhysicalAtlasUvFast(physicalUv, physicalSlice, cacheParams);
    float2 atlasDdx = texelDdx * cacheParams.xy;
    float2 atlasDdy = texelDdy * cacheParams.xy;

    if (clampedGroup == 1u)
        return _VTPhysicalCache1.SampleGrad(sampler_VTPhysicalCache, atlasUv, atlasDdx, atlasDdy);
    if (clampedGroup == 2u)
        return _VTPhysicalCache2.SampleGrad(sampler_VTPhysicalCache, atlasUv, atlasDdx, atlasDdy);
    if (clampedGroup == 3u)
        return _VTPhysicalCache3.SampleGrad(sampler_VTPhysicalCache, atlasUv, atlasDdx, atlasDdy);
    return _VTPhysicalCache.SampleGrad(sampler_VTPhysicalCache, atlasUv, atlasDdx, atlasDdy);
}

float4 VTSamplePhysicalCacheGroupGrad(
    uint physicalGroup,
    float3 uvw,
    float2 virtualUvDdx,
    float2 virtualUvDdy,
    uint resolvedMip)
{
    uint clampedGroup = min(physicalGroup, 3u);
    float4 cacheParams = _VTPhysicalCacheParams[clampedGroup];
    float2 texelDdx = VTComputeResolvedTexelGradient(virtualUvDdx, resolvedMip);
    float2 texelDdy = VTComputeResolvedTexelGradient(virtualUvDdy, resolvedMip);
    if (cacheParams.z > 0.0)
    {
        return VTSamplePhysicalCacheGroupGradPrepared(
            clampedGroup,
            uvw.xy,
            (uint)max(uvw.z, 0.0),
            texelDdx,
            texelDdy);
    }

    uint width = 1u;
    uint height = 1u;
    if (clampedGroup == 1u)
        _VTPhysicalCache1.GetDimensions(width, height);
    else if (clampedGroup == 2u)
        _VTPhysicalCache2.GetDimensions(width, height);
    else if (clampedGroup == 3u)
        _VTPhysicalCache3.GetDimensions(width, height);
    else
        _VTPhysicalCache.GetDimensions(width, height);
    uint2 dimensions = uint2(width, height);
    float2 invDims = rcp(max(float2(dimensions), float2(1.0, 1.0)));
    float2 atlasUv = VTComputePhysicalAtlasUv(uvw, dimensions);
    float2 atlasDdx = texelDdx * invDims;
    float2 atlasDdy = texelDdy * invDims;

    if (clampedGroup == 1u)
        return _VTPhysicalCache1.SampleGrad(sampler_VTPhysicalCache, atlasUv, atlasDdx, atlasDdy);
    if (clampedGroup == 2u)
        return _VTPhysicalCache2.SampleGrad(sampler_VTPhysicalCache, atlasUv, atlasDdx, atlasDdy);
    if (clampedGroup == 3u)
        return _VTPhysicalCache3.SampleGrad(sampler_VTPhysicalCache, atlasUv, atlasDdx, atlasDdy);
    return _VTPhysicalCache.SampleGrad(sampler_VTPhysicalCache, atlasUv, atlasDdx, atlasDdy);
}

float3 VTComputePhysicalUVW(float2 virtualUv, VTResolvedAddress resolved)
{
    return VTComputePhysicalUVWLayer(virtualUv, resolved, 0u);
}

float4 VTSamplePhysicalCache(float2 virtualUv, VTResolvedAddress resolved)
{
    if (!resolved.valid)
        return float4(1.0, 0.0, 1.0, 1.0);

    float3 uvw = VTComputePhysicalUVW(virtualUv, resolved);
    return VTSamplePhysicalCacheGroup(VTGetLayerPhysicalGroup(0u), uvw);
}

float4 VTGetLayerFallback(uint layerIndex)
{
    return _VTLayerFallbacks[min(layerIndex, 3u)];
}

int VTGetLayerSRGB(uint layerIndex)
{
    uint clampedLayer = min(layerIndex, 3u);
    return (int)_VTSpaceParams[16u + clampedLayer];
}

uint VTGetLayerEncoding(uint layerIndex)
{
    uint clampedLayer = min(layerIndex, 3u);
    return ((uint)VT_LAYER_ENCODING_WORD >> (clampedLayer * 2u)) & 0x3u;
}

float4 VTApplyLayerEncoding(float4 value, uint layerIndex)
{
    // BC5 stores the normal's canonical X/Y channels in R/G. Reconstruct the
    // encoded Z component so the existing XYZ normal decoder remains unchanged.
    if (VTGetLayerEncoding(layerIndex) == 2u)
    {
        float2 normalXY = value.rg * 2.0 - 1.0;
        float normalZ = sqrt(saturate(1.0 - dot(normalXY, normalXY)));
        return float4(value.r, value.g, normalZ * 0.5 + 0.5, value.r);
    }

    return value;
}

float3 VTSRGBToLinear(float3 value)
{
    float3 low = value / 12.92;
    float3 high = pow((value + 0.055) / 1.055, 2.4);
    float3 useLow = step(value, float3(0.04045, 0.04045, 0.04045));
    return lerp(high, low, useLow);
}

float3 VTApplyLayerColorSpace(float3 value, uint layerIndex)
{
    UNITY_BRANCH
    if (VTGetLayerSRGB(layerIndex) != 0)
        return VTSRGBToLinear(saturate(value));
    return value;
}

float4 VTSamplePhysicalCacheLayer(float2 virtualUv, VTResolvedAddress resolved, uint layerIndex)
{
    if (!resolved.valid)
        return VTGetLayerFallback(layerIndex);

    float3 uvw = VTComputePhysicalUVWLayer(virtualUv, resolved, layerIndex);
    float4 value = VTSamplePhysicalCacheGroup(VTGetLayerPhysicalGroup(layerIndex), uvw);
    return VTApplyLayerEncoding(value, layerIndex);
}

float4 VTSamplePhysicalCacheLayerGrad(
    float2 virtualUv,
    float2 virtualUvDdx,
    float2 virtualUvDdy,
    VTResolvedAddress resolved,
    uint layerIndex)
{
    if (!resolved.valid)
        return VTGetLayerFallback(layerIndex);

    float3 uvw = VTComputePhysicalUVWLayer(virtualUv, resolved, layerIndex);
    float4 value = VTSamplePhysicalCacheGroupGrad(
        VTGetLayerPhysicalGroup(layerIndex),
        uvw,
        virtualUvDdx,
        virtualUvDdy,
        resolved.resolvedMip);
    return VTApplyLayerEncoding(value, layerIndex);
}

bool VTResolvedAddressMatches(VTResolvedAddress left, VTResolvedAddress right)
{
    return left.valid == right.valid
        && left.physicalPageId == right.physicalPageId
        && left.resolvedMip == right.resolvedMip
        && left.resident == right.resident
        && left.fallback == right.fallback
        && left.pendingUpload == right.pendingUpload
        && left.locked == right.locked
        && left.transitionPhase == right.transitionPhase;
}

VTResolvedAddress VTFindStableTransitionAncestor(
    float2 virtualUv,
    VTResolvedAddress resolved)
{
    VTResolvedAddress ancestor = resolved;
    uint firstAncestorMip = resolved.resolvedMip + 1u;
    [loop]
    for (uint mip = firstAncestorMip; mip < (uint)VT_MIP_COUNT; mip++)
    {
        VTResolvedAddress candidate = VTResolveAddress(virtualUv, mip);
        if (!candidate.valid
            || (candidate.physicalPageId == resolved.physicalPageId
                && candidate.resolvedMip == resolved.resolvedMip))
        {
            continue;
        }

        ancestor = candidate;
        if (candidate.locked
            || candidate.transitionPhase >= VT_PAGE_TABLE_TRANSITION_PHASE_MASK)
        {
            break;
        }
    }

    return ancestor;
}

VTResolvedAddress VTResolveTransitionedAddress(
    float2 virtualUv,
    VTResolvedAddress resolved)
{
    if (!resolved.valid
        || resolved.locked
        || resolved.transitionPhase >= VT_PAGE_TABLE_TRANSITION_PHASE_MASK)
    {
        return resolved;
    }

    VTResolvedAddress ancestor = VTFindStableTransitionAncestor(virtualUv, resolved);
    if (!ancestor.valid
        || (ancestor.physicalPageId == resolved.physicalPageId
            && ancestor.resolvedMip == resolved.resolvedMip))
    {
        return resolved;
    }

    return ancestor;
}

float4 VTSamplePhysicalCacheTransitioned(
    float2 virtualUv,
    VTResolvedAddress resolved)
{
    if (!resolved.valid
        || resolved.locked
        || resolved.transitionPhase >= VT_PAGE_TABLE_TRANSITION_PHASE_MASK)
    {
        return VTSamplePhysicalCache(virtualUv, resolved);
    }

    VTResolvedAddress ancestor = VTFindStableTransitionAncestor(virtualUv, resolved);
    if (!ancestor.valid
        || (ancestor.physicalPageId == resolved.physicalPageId
            && ancestor.resolvedMip == resolved.resolvedMip))
    {
        return VTSamplePhysicalCache(virtualUv, resolved);
    }

    // The page table normally materializes the ancestor selected at transition start.
    // Keep this fallback for malformed or legacy phase-zero entries.
    return VTSamplePhysicalCache(virtualUv, ancestor);
}

float4 VTSamplePhysicalCacheLayerTransitioned(
    float2 virtualUv,
    VTResolvedAddress resolved,
    uint layerIndex)
{
    if (!resolved.valid
        || resolved.locked
        || resolved.transitionPhase >= VT_PAGE_TABLE_TRANSITION_PHASE_MASK)
    {
        return VTSamplePhysicalCacheLayer(virtualUv, resolved, layerIndex);
    }

    VTResolvedAddress ancestor = VTFindStableTransitionAncestor(virtualUv, resolved);
    if (!ancestor.valid
        || (ancestor.physicalPageId == resolved.physicalPageId
            && ancestor.resolvedMip == resolved.resolvedMip))
    {
        return VTSamplePhysicalCacheLayer(virtualUv, resolved, layerIndex);
    }

    return VTSamplePhysicalCacheLayer(virtualUv, ancestor, layerIndex);
}

float4 VTSamplePhysicalCacheLayerTransitionedGrad(
    float2 virtualUv,
    float2 virtualUvDdx,
    float2 virtualUvDdy,
    VTResolvedAddress resolved,
    uint layerIndex)
{
    if (!resolved.valid
        || resolved.locked
        || resolved.transitionPhase >= VT_PAGE_TABLE_TRANSITION_PHASE_MASK)
    {
        return VTSamplePhysicalCacheLayerGrad(
            virtualUv, virtualUvDdx, virtualUvDdy, resolved, layerIndex);
    }

    VTResolvedAddress ancestor = VTFindStableTransitionAncestor(virtualUv, resolved);
    if (!ancestor.valid
        || (ancestor.physicalPageId == resolved.physicalPageId
            && ancestor.resolvedMip == resolved.resolvedMip))
    {
        return VTSamplePhysicalCacheLayerGrad(
            virtualUv, virtualUvDdx, virtualUvDdy, resolved, layerIndex);
    }

    return VTSamplePhysicalCacheLayerGrad(
        virtualUv, virtualUvDdx, virtualUvDdy, ancestor, layerIndex);
}

float4 VTSamplePhysicalCacheTrilinear(
    float2 virtualUv,
    VTResolvedAddress lowerResolved,
    VTResolvedAddress upperResolved,
    float mipBlend)
{
    if (VTResolvedAddressMatches(lowerResolved, upperResolved))
        return VTSamplePhysicalCacheTransitioned(virtualUv, lowerResolved);

    float4 lowerColor = VTSamplePhysicalCacheTransitioned(virtualUv, lowerResolved);
    float4 upperColor = VTSamplePhysicalCacheTransitioned(virtualUv, upperResolved);

    if (!lowerResolved.valid)
        lowerColor = upperColor;
    if (!upperResolved.valid)
        upperColor = lowerColor;

    return lerp(lowerColor, upperColor, saturate(mipBlend));
}

float4 VTSamplePhysicalCacheTrilinearLayer(
    float2 virtualUv,
    VTResolvedAddress lowerResolved,
    VTResolvedAddress upperResolved,
    float mipBlend,
    uint layerIndex)
{
    if (VTResolvedAddressMatches(lowerResolved, upperResolved))
        return VTSamplePhysicalCacheLayerTransitioned(virtualUv, lowerResolved, layerIndex);

    float4 lowerColor = VTSamplePhysicalCacheLayerTransitioned(
        virtualUv, lowerResolved, layerIndex);
    float4 upperColor = VTSamplePhysicalCacheLayerTransitioned(
        virtualUv, upperResolved, layerIndex);

    if (!lowerResolved.valid)
        lowerColor = upperColor;
    if (!upperResolved.valid)
        upperColor = lowerColor;

    return lerp(lowerColor, upperColor, saturate(mipBlend));
}

float4 VTSamplePhysicalCacheTrilinearLayerGrad(
    float2 virtualUv,
    float2 virtualUvDdx,
    float2 virtualUvDdy,
    VTResolvedAddress lowerResolved,
    VTResolvedAddress upperResolved,
    float mipBlend,
    uint layerIndex)
{
    if (VTResolvedAddressMatches(lowerResolved, upperResolved))
    {
        return VTSamplePhysicalCacheLayerTransitionedGrad(
            virtualUv,
            virtualUvDdx,
            virtualUvDdy,
            lowerResolved,
            layerIndex);
    }

    float4 lowerColor = VTSamplePhysicalCacheLayerTransitionedGrad(
        virtualUv, virtualUvDdx, virtualUvDdy, lowerResolved, layerIndex);
    float4 upperColor = VTSamplePhysicalCacheLayerTransitionedGrad(
        virtualUv, virtualUvDdx, virtualUvDdy, upperResolved, layerIndex);

    if (!lowerResolved.valid)
        lowerColor = upperColor;
    if (!upperResolved.valid)
        upperColor = lowerColor;

    return lerp(lowerColor, upperColor, saturate(mipBlend));
}

uint VTResolveLayerIndex(int configuredLayerIndex, uint fallbackLayerIndex)
{
    if (configuredLayerIndex < 0)
        return fallbackLayerIndex;

    uint layerIndex = (uint)configuredLayerIndex;
    return min(layerIndex, max((uint)VT_LAYER_COUNT, 1u) - 1u);
}

float4 VTSampleBaseColor(
    float2 virtualUv,
    VTResolvedAddress lowerResolved,
    VTResolvedAddress upperResolved,
    float mipBlend)
{
    uint layerIndex = VTResolveLayerIndex(VT_BASE_COLOR_LAYER, 0u);
    float4 color = VTSamplePhysicalCacheTrilinearLayer(
        virtualUv,
        lowerResolved,
        upperResolved,
        mipBlend,
        layerIndex);
    color.rgb = VTApplyLayerColorSpace(color.rgb, layerIndex);
    return color;
}

float3 VTSampleNormal(
    float2 virtualUv,
    VTResolvedAddress lowerResolved,
    VTResolvedAddress upperResolved,
    float mipBlend)
{
    if (VT_NORMAL_LAYER < 0)
        return float3(0.0, 0.0, 1.0);

    uint layerIndex = VTResolveLayerIndex(VT_NORMAL_LAYER, 0u);
    float3 encodedNormal = VTSamplePhysicalCacheTrilinearLayer(
        virtualUv,
        lowerResolved,
        upperResolved,
        mipBlend,
        layerIndex).xyz;
    return normalize(encodedNormal * 2.0 - 1.0);
}

float4 VTSampleMask(
    float2 virtualUv,
    VTResolvedAddress lowerResolved,
    VTResolvedAddress upperResolved,
    float mipBlend)
{
    if (VT_MASK_LAYER < 0)
        return float4(1.0, 1.0, 1.0, 1.0);

    uint layerIndex = VTResolveLayerIndex(VT_MASK_LAYER, 0u);
    return VTSamplePhysicalCacheTrilinearLayer(virtualUv, lowerResolved, upperResolved, mipBlend, layerIndex);
}

uint2 VTEncodeFeedbackKey(uint2 pageCoord, uint mip)
{
    uint low = (uint)(VT_SPACE_ID & 0xFFFF) | ((pageCoord.x & 0xFFFFu) << 16u);
    uint high = ((pageCoord.x >> 16u) & 0xFu) | ((pageCoord.y & 0xFFFFFu) << 4u) | ((mip & 0xFFu) << 24u);
    return uint2(low, high);
}

uint VTFeedbackHash(uint2 virtualTexel, uint mip)
{
    uint hash = virtualTexel.x * 73856093u;
    hash ^= virtualTexel.y * 19349663u;
    hash ^= mip * 83492791u;
    hash ^= (uint)max(_VTFeedbackFrameIndex, 0) * 2654435761u;
    return hash;
}

uint VTFeedbackResidentKeyHash(uint2 key)
{
    uint hash = key.x * 0x9E3779B9u;
    hash ^= key.y + 0x85EBCA6Bu + (hash << 6u) + (hash >> 2u);
    hash ^= hash >> 16u;
    hash *= 0x7FEB352Du;
    hash ^= hash >> 15u;
    return hash;
}

uint VTFeedbackResidentEpoch()
{
    uint epoch = ((uint)max(_VTFeedbackFrameIndex, 0) + 1u)
        & VT_FEEDBACK_RESIDENT_HASH_EPOCH_MASK;
    return max(epoch, 1u);
}

void VTRecordFeedbackOverflow(bool residentAccess)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    uint overflowCounterIndex = residentAccess
        ? VT_FEEDBACK_RESIDENT_OVERFLOW_COUNTER_INDEX
        : VT_FEEDBACK_FAULT_OVERFLOW_COUNTER_INDEX;
    uint previousOverflowCount = 0u;
    InterlockedAdd(
        _VTFeedbackCounter[overflowCounterIndex],
        1u,
        previousOverflowCount);
#endif
}

void VTAppendCompactedFeedback(uint2 key, bool residentAccess)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    uint requestIndex = 0u;
    InterlockedAdd(
        _VTFeedbackCounter[VT_FEEDBACK_REQUEST_COUNTER_INDEX],
        1u,
        requestIndex);
    uint requestCapacity = (uint)max(_VTFeedbackRequestCapacity, 0);
    if (requestIndex >= requestCapacity)
    {
        VTRecordFeedbackOverflow(residentAccess);
        return;
    }

    _VTFeedbackRequests[requestIndex] = uint4(
        key,
        residentAccess ? 0u : 1u,
        residentAccess ? 1u : 0u);
    if (residentAccess)
    {
        uint previousResidentAccessCount = 0u;
        InterlockedAdd(
            _VTFeedbackCounter[VT_FEEDBACK_RESIDENT_ACCESS_COUNTER_INDEX],
            1u,
            previousResidentAccessCount);
    }
    else
    {
        uint previousAcceptedFaultCount = 0u;
        InterlockedAdd(
            _VTFeedbackCounter[VT_FEEDBACK_ACCEPTED_FAULT_COUNTER_INDEX],
            1u,
            previousAcceptedFaultCount);
    }
#endif
}

void VTAccumulateCompactedFeedback(uint outputIndex, bool residentAccess)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    if (residentAccess)
    {
        if (_VTFeedbackRequests[outputIndex].w != 0u)
            return;

        uint previousResidentAccess = 0u;
        InterlockedCompareExchange(
            _VTFeedbackRequests[outputIndex].w,
            0u,
            1u,
            previousResidentAccess);
        if (previousResidentAccess == 0u)
        {
            uint previousResidentAccessCount = 0u;
            InterlockedAdd(
                _VTFeedbackCounter[VT_FEEDBACK_RESIDENT_ACCESS_COUNTER_INDEX],
                1u,
                previousResidentAccessCount);
        }
    }
    else
    {
        uint previousFaultHitCount = 0u;
        InterlockedAdd(
            _VTFeedbackRequests[outputIndex].z,
            1u,
            previousFaultHitCount);
        uint previousAcceptedFaultCount = 0u;
        InterlockedAdd(
            _VTFeedbackCounter[VT_FEEDBACK_ACCEPTED_FAULT_COUNTER_INDEX],
            1u,
            previousAcceptedFaultCount);
    }
#endif
}

void VTWriteCompactedFeedback(uint2 key, bool residentAccess)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    uint capacity = (uint)max(_VTFeedbackResidentHashCapacity, 0);
    if (capacity == 0u)
    {
        VTRecordFeedbackOverflow(residentAccess);
        return;
    }

    uint epoch = VTFeedbackResidentEpoch();
    uint lockedEpoch = epoch | VT_FEEDBACK_RESIDENT_HASH_LOCK_BIT;
    uint slotMask = capacity - 1u;
    uint initialSlot = VTFeedbackResidentKeyHash(key) & slotMask;

    [loop]
    for (uint probe = 0u; probe < VT_FEEDBACK_RESIDENT_HASH_MAX_PROBES; probe++)
    {
        uint slot = (initialSlot + probe) & slotMask;
        uint state = _VTFeedbackResidentHash[slot].z;
        if (state == epoch)
        {
            DeviceMemoryBarrier();
            uint4 entry = _VTFeedbackResidentHash[slot];
            if (all(entry.xy == key))
            {
                uint rawW = entry.w;
                if (rawW == VT_FEEDBACK_OUTPUT_OVERFLOW_SENTINEL)
                {
                    VTRecordFeedbackOverflow(residentAccess);
                }
                else if (residentAccess && (rawW & VT_FEEDBACK_HASH_RESIDENT_PUBLISHED_BIT) != 0u)
                {
                    return;
                }
                else
                {
                    uint outputIndexPlusOne = rawW & VT_FEEDBACK_HASH_OUTPUT_INDEX_MASK;
                    if (outputIndexPlusOne > 0u)
                        VTAccumulateCompactedFeedback(outputIndexPlusOne - 1u, residentAccess);
                }
                return;
            }

            continue;
        }

        if (state == lockedEpoch)
        {
            // Never spin on a pixel-shader lane. The lock owner may be masked in the
            // same wave. Faults use a compact-record fallback and are merged again on CPU;
            // resident refresh is best effort and the lock owner already records it.
            if (!residentAccess)
                VTAppendCompactedFeedback(key, false);
            return;
        }

        uint observedState = 0u;
        InterlockedCompareExchange(
            _VTFeedbackResidentHash[slot].z,
            state,
            lockedEpoch,
            observedState);
        bool wonSlot = observedState == state;
        if (wonSlot)
        {
            uint requestIndex = 0u;
            InterlockedAdd(
                _VTFeedbackCounter[VT_FEEDBACK_REQUEST_COUNTER_INDEX],
                1u,
                requestIndex);
            uint requestCapacity = (uint)max(_VTFeedbackRequestCapacity, 0);
            uint outputIndexPlusOne = requestIndex < requestCapacity
                ? requestIndex + 1u
                : VT_FEEDBACK_OUTPUT_OVERFLOW_SENTINEL;

            _VTFeedbackResidentHash[slot].xy = key;
            if (outputIndexPlusOne != VT_FEEDBACK_OUTPUT_OVERFLOW_SENTINEL)
            {
                _VTFeedbackRequests[requestIndex] = uint4(
                    key,
                    residentAccess ? 0u : 1u,
                    residentAccess ? 1u : 0u);
            }
            uint encodedOutputW = outputIndexPlusOne == VT_FEEDBACK_OUTPUT_OVERFLOW_SENTINEL
                ? VT_FEEDBACK_OUTPUT_OVERFLOW_SENTINEL
                : (outputIndexPlusOne | (residentAccess ? VT_FEEDBACK_HASH_RESIDENT_PUBLISHED_BIT : 0u));
            _VTFeedbackResidentHash[slot].w = encodedOutputW;
            DeviceMemoryBarrier();
            uint publishedState = 0u;
            InterlockedCompareExchange(
                _VTFeedbackResidentHash[slot].z,
                lockedEpoch,
                epoch,
                publishedState);

            if (outputIndexPlusOne == VT_FEEDBACK_OUTPUT_OVERFLOW_SENTINEL)
            {
                VTRecordFeedbackOverflow(residentAccess);
            }
            else if (residentAccess)
            {
                uint previousResidentAccessCount = 0u;
                InterlockedAdd(
                    _VTFeedbackCounter[VT_FEEDBACK_RESIDENT_ACCESS_COUNTER_INDEX],
                    1u,
                    previousResidentAccessCount);
            }
            else
            {
                uint previousAcceptedFaultCount = 0u;
                InterlockedAdd(
                    _VTFeedbackCounter[VT_FEEDBACK_ACCEPTED_FAULT_COUNTER_INDEX],
                    1u,
                    previousAcceptedFaultCount);
            }
            return;
        }

        // Do not depend on lock-owner scheduling. If another wave still owns the slot,
        // keep every fault through a fallback record rather than risking a lock-dependent
        // loss. CPU aggregation removes these rare duplicates.
        DeviceMemoryBarrier();
        uint4 resolvedEntry = _VTFeedbackResidentHash[slot];
        if (resolvedEntry.z == epoch)
        {
            if (all(resolvedEntry.xy == key))
            {
                uint rawW = resolvedEntry.w;
                if (rawW == VT_FEEDBACK_OUTPUT_OVERFLOW_SENTINEL)
                {
                    VTRecordFeedbackOverflow(residentAccess);
                }
                else if (residentAccess && (rawW & VT_FEEDBACK_HASH_RESIDENT_PUBLISHED_BIT) != 0u)
                {
                    return;
                }
                else
                {
                    uint outputIndexPlusOne = rawW & VT_FEEDBACK_HASH_OUTPUT_INDEX_MASK;
                    if (outputIndexPlusOne > 0u)
                        VTAccumulateCompactedFeedback(outputIndexPlusOne - 1u, residentAccess);
                }
                return;
            }

            continue;
        }

        if (!residentAccess)
            VTAppendCompactedFeedback(key, false);
        return;
    }

    if (!residentAccess)
        VTAppendCompactedFeedback(key, false);
#endif
}

bool VTShouldWriteFeedback(float2 virtualUv, uint requestedMip)
{
    uint sampleRate = (uint)max(_VTFeedbackSampleRate, 1);
    if (sampleRate <= 1u)
        return true;

    uint2 virtualTexelCount = uint2(
        max(VT_VIRTUAL_PAGE_COUNT_X * VT_PAGE_SIZE, 1),
        max(VT_VIRTUAL_PAGE_COUNT_Y * VT_PAGE_SIZE, 1));
    float2 virtualTexelCountFloat = float2(
        (float)virtualTexelCount.x,
        (float)virtualTexelCount.y);
    uint2 virtualTexel = min(
        (uint2)(saturate(virtualUv) * virtualTexelCountFloat),
        virtualTexelCount - 1u);
    return (VTFeedbackHash(virtualTexel, requestedMip) % sampleRate) == 0u;
}

bool VTShouldWriteFeedback(float4 svPosition, float2 virtualUv, uint requestedMip)
{
    if (_VTFeedbackViewParams.w == 0.0)
        return VTShouldWriteFeedback(virtualUv, requestedMip);

    uint tileMask = (uint)max(_VTFeedbackViewParams.x, 0.0);
    uint tileShift = (uint)max(_VTFeedbackViewParams.y, 0.0);
    if (tileMask == 0u)
        return true;

    uint2 pixelTilePos = (uint2)svPosition.xy & tileMask;
    uint pixelTileIndex = (pixelTilePos.y << tileShift) + pixelTilePos.x;
    return pixelTileIndex == (uint)max(_VTFeedbackViewParams.z, 0.0);
}

void VTWriteFeedbackRequest(float2 virtualUv, uint clampedMip, bool deduplicateResidentAccess)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    uint2 pageCoord = VTGetPageCoord(virtualUv, clampedMip);
    uint2 key = VTEncodeFeedbackKey(pageCoord, clampedMip);
#if defined(VIVID_VT_ENABLE_FEEDBACK_WAVE_OPS)
    uint2 firstKey = WaveReadLaneFirst(key);
    bool firstIsResident = WaveReadLaneFirst(deduplicateResidentAccess);
    bool matchesFirstResident = firstIsResident && deduplicateResidentAccess && all(key == firstKey);
    if (matchesFirstResident && !WaveIsFirstLane())
        return;
#endif
    VTWriteCompactedFeedback(key, deduplicateResidentAccess);
#endif
}

void VTWriteFeedback(float2 virtualUv, uint requestedMip)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    if (_VTFeedbackEnabled == 0)
        return;

    uint clampedMip = min(requestedMip, (uint)max(VT_MIP_COUNT - 1, 0));
    if (!VTShouldWriteFeedback(virtualUv, clampedMip))
        return;

    VTWriteFeedbackRequest(virtualUv, clampedMip, false);
#endif
}

void VTWriteFeedback(float2 virtualUv, uint requestedMip, float4 svPosition)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    if (_VTFeedbackEnabled == 0)
        return;

    uint clampedMip = min(requestedMip, (uint)max(VT_MIP_COUNT - 1, 0));
    if (!VTShouldWriteFeedback(svPosition, virtualUv, clampedMip))
        return;

    VTWriteFeedbackRequest(virtualUv, clampedMip, false);
#endif
}

void VTWriteAccessFeedback(
    float2 virtualUv,
    uint requestedMip,
    VTResolvedAddress resolved,
    float4 svPosition)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    if (_VTFeedbackEnabled == 0)
        return;

    uint clampedMip = min(requestedMip, (uint)max(VT_MIP_COUNT - 1, 0));
    if (!VTShouldWriteFeedback(svPosition, virtualUv, clampedMip))
        return;

    // Fault hit counts are accumulated in the compact record for demand prioritization.
    // Resident hits retain one bit per virtual page and frame to refresh the physical LRU.
    VTWriteFeedbackRequest(virtualUv, clampedMip, resolved.resident);
#endif
}

void VTWriteResolvedSampleStatusWeighted(uint sampleRate, VTResolvedAddress resolved)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
#if defined(VIVID_VT_ENABLE_FEEDBACK_WAVE_OPS)
    uint waveResolved = WaveActiveSum(sampleRate);
    uint waveFallback = WaveActiveSum(resolved.fallback ? sampleRate : 0u);
    uint waveResidentFallback = WaveActiveSum((resolved.fallback && resolved.resident) ? sampleRate : 0u);
    if (WaveIsFirstLane())
    {
        uint prev = 0u;
        InterlockedAdd(
            _VTFeedbackCounter[VT_FEEDBACK_WEIGHTED_RESOLVED_SAMPLE_COUNTER_INDEX],
            waveResolved,
            prev);
        if (waveFallback > 0u)
        {
            InterlockedAdd(
                _VTFeedbackCounter[VT_FEEDBACK_FALLBACK_SAMPLE_COUNTER_INDEX],
                waveFallback,
                prev);
        }
        if (waveResidentFallback > 0u)
        {
            InterlockedAdd(
                _VTFeedbackCounter[VT_FEEDBACK_RESIDENT_FALLBACK_COUNTER_INDEX],
                waveResidentFallback,
                prev);
        }
    }
#else
    uint previousResolvedSampleCount = 0u;
    InterlockedAdd(
        _VTFeedbackCounter[VT_FEEDBACK_WEIGHTED_RESOLVED_SAMPLE_COUNTER_INDEX],
        sampleRate,
        previousResolvedSampleCount);

    if (!resolved.fallback)
        return;

    uint previousFallbackSampleCount = 0u;
    InterlockedAdd(
        _VTFeedbackCounter[VT_FEEDBACK_FALLBACK_SAMPLE_COUNTER_INDEX],
        sampleRate,
        previousFallbackSampleCount);
    if (resolved.resident)
    {
        uint previousResidentFallbackSampleCount = 0u;
        InterlockedAdd(
            _VTFeedbackCounter[VT_FEEDBACK_RESIDENT_FALLBACK_COUNTER_INDEX],
            sampleRate,
            previousResidentFallbackSampleCount);
    }
#endif
#endif
}

void VTWriteFallbackSample(VTResolvedAddress resolved)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    if (_VTFeedbackEnabled == 0 || !resolved.fallback)
        return;

    uint previousFallbackSampleCount = 0u;
    InterlockedAdd(
        _VTFeedbackCounter[VT_FEEDBACK_FALLBACK_SAMPLE_COUNTER_INDEX],
        1u,
        previousFallbackSampleCount);
    if (resolved.resident)
    {
        uint previousResidentFallbackSampleCount = 0u;
        InterlockedAdd(
            _VTFeedbackCounter[VT_FEEDBACK_RESIDENT_FALLBACK_COUNTER_INDEX],
            1u,
            previousResidentFallbackSampleCount);
    }
#endif
}

void VTWriteFallbackSampleWeighted(uint sampleRate, bool resident)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    uint previousFallbackSampleCount = 0u;
    InterlockedAdd(
        _VTFeedbackCounter[VT_FEEDBACK_FALLBACK_SAMPLE_COUNTER_INDEX],
        sampleRate,
        previousFallbackSampleCount);
    if (resident)
    {
        uint previousResidentFallbackSampleCount = 0u;
        InterlockedAdd(
            _VTFeedbackCounter[VT_FEEDBACK_RESIDENT_FALLBACK_COUNTER_INDEX],
            sampleRate,
            previousResidentFallbackSampleCount);
    }
#endif
}

void VTWriteResolvedSampleStatus(
    float2 virtualUv,
    uint requestedMip,
    VTResolvedAddress resolved,
    float4 svPosition)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    if (_VTFeedbackEnabled == 0)
        return;

    uint clampedMip = min(requestedMip, (uint)max(VT_MIP_COUNT - 1, 0));
    uint sampleRate = (uint)max(_VTFeedbackSampleRate, 1);
    if (!VTShouldWriteFeedback(svPosition, virtualUv, clampedMip))
        return;

    VTWriteResolvedSampleStatusWeighted(sampleRate, resolved);
#endif
}

void VTWriteFallbackSample(float2 virtualUv, uint requestedMip, VTResolvedAddress resolved)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    if (_VTFeedbackEnabled == 0 || !resolved.fallback)
        return;

    uint clampedMip = min(requestedMip, (uint)max(VT_MIP_COUNT - 1, 0));
    uint sampleRate = (uint)max(_VTFeedbackSampleRate, 1);
    if (!VTShouldWriteFeedback(virtualUv, clampedMip))
        return;

    VTWriteFallbackSampleWeighted(sampleRate, resolved.resident);
#endif
}

void VTWriteFallbackSample(float2 virtualUv, uint requestedMip, VTResolvedAddress resolved, float4 svPosition)
{
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    if (_VTFeedbackEnabled == 0 || !resolved.fallback)
        return;

    uint clampedMip = min(requestedMip, (uint)max(VT_MIP_COUNT - 1, 0));
    uint sampleRate = (uint)max(_VTFeedbackSampleRate, 1);
    if (!VTShouldWriteFeedback(svPosition, virtualUv, clampedMip))
        return;

    VTWriteFallbackSampleWeighted(sampleRate, resolved.resident);
#endif
}

#endif
