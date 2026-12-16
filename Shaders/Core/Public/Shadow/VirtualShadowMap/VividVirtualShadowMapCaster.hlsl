#ifndef VIVIDRP_VIRTUAL_SHADOW_MAP_CASTER_INCLUDED
#define VIVIDRP_VIRTUAL_SHADOW_MAP_CASTER_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapAddressing.hlsl"

int _VSMPrototypePageSize;
int _VSMPrototypeCasterLayer;
int _VSMProjectionIndex;
int _VSMUnityPagesPerAxis;
float4 _VSMRasterOrigin;
int _VSMUncachedPageRectBoundsEnabled;
#if SHADER_TARGET >= 45
StructuredBuffer<uint4> _VSMUncachedPageRectBounds;
#endif

// Uniform per-tile GPU early-cull for Unity compatibility raster tiles (Directional + Local):
// rejects every vertex before WPO/transforms/rasterization when the tile overlaps zero dirty pages
// in _VSMUncachedPageRectBounds (zero CPU readback, 100% cache-coherent).
bool VividVSMShouldCullUnityTile()
{
#if SHADER_TARGET >= 45
    if (_VSMUncachedPageRectBoundsEnabled != 0)
    {
        int tileSize = (int)_VSMRasterOrigin.z;
        if (tileSize > 0)
        {
            uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
            uint2 tileMinPage = (uint2)_VSMRasterOrigin.xy / pageSize;
            uint2 tileMaxPage = ((uint2)_VSMRasterOrigin.xy + (uint)tileSize - 1u) / pageSize;
            uint boundRectIndex = _VSMUnityPagesPerAxis > 0
                ? (uint)_VSMRasterOrigin.w
                : (uint)_VSMProjectionIndex;
            uint4 uncachedRect = _VSMUncachedPageRectBounds[boundRectIndex * 2u + (uint)_VSMPrototypeCasterLayer];
            if (uncachedRect.x > uncachedRect.z || uncachedRect.y > uncachedRect.w
                || tileMaxPage.x < uncachedRect.x || tileMinPage.x > uncachedRect.z
                || tileMaxPage.y < uncachedRect.y || tileMinPage.y > uncachedRect.w)
            {
                return true;
            }
        }
    }
#endif
    return false;
}

#if defined(VIVID_VSM_CASTER) || defined(VIVID_VSM_PAGE_CASTER)
RWTexture2DArray<uint> _VSMPrototypePhysicalPage : register(u0);
StructuredBuffer<uint> _VSMPrototypePageTable;
StructuredBuffer<uint4> _VSMPrototypePageMetadata;
StructuredBuffer<uint2> _VSMPageReceiverMasks;
int _VSMReceiverMaskEnabled;
int _VSMPrototypeVirtualResolution;
int _VSMPrototypePagesPerAxis;
int _VSMPrototypePhysicalPagesPerRow;
int _VSMUnityPageTableBase;
int _VSMUnityVirtualResolution;

static const uint kVividVSMPageDirty = 1u << 2;
static const uint kVividVSMPageDynamicDirty = 1u << 15;
static const uint kVividVSMPageDeferred = 1u << 17;

// UE receiver masks reject dynamic caster bounds before raster. Once accepted,
// geometry writes all covered texels, including those outside receiver cells.
// Static geometry bypasses masks so cached static pages remain complete.
bool VividVSMCasterReceiverSphere(uint page, float4 sphereWS, float4x4 worldToShadow)
{
    if (_VSMReceiverMaskEnabled == 0 || _VSMPrototypeCasterLayer == 0) return true;
    float4 center = mul(worldToShadow, float4(sphereWS.xyz, 1));
    float inverseW = rcp(max(abs(center.w), 1e-6));
    float2 radius = sphereWS.w * float2(length(worldToShadow[0].xyz), length(worldToShadow[1].xyz)) * inverseW;
    uint resolution = (uint)_VSMPrototypeVirtualResolution;
    uint2 low = VividVSMUVToVirtualTexel(center.xy * inverseW - radius, resolution);
    uint2 high = VividVSMUVToVirtualTexel(center.xy * inverseW + radius, resolution);
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    uint2 coord = uint2(page % axis, (page / axis) % axis);
    return VividVSMReceiverMaskOverlapsRect(_VSMPageReceiverMasks[page], coord, low, high,
        (uint)_VSMPrototypePageSize);
}

bool VividTryResolveVSMPhysicalTexel(
    float4 positionCS,
    uint cascadeIndex,
    out uint2 physicalTexel)
{
    physicalTexel = 0u;

    const bool useExplicitLayout = _VSMUnityPagesPerAxis > 0;
    const uint virtualResolution = (uint)max(
        useExplicitLayout ? _VSMUnityVirtualResolution : _VSMPrototypeVirtualResolution,
        1);
    const uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
    const uint pagesPerAxis = (uint)max(
        useExplicitLayout ? _VSMUnityPagesPerAxis : _VSMPrototypePagesPerAxis,
        1);
    const uint2 virtualTexel = VividVSMRasterPositionToVirtualTexel(
        positionCS.xy,
        virtualResolution);
    const uint2 virtualPage = virtualTexel / pageSize;
    const uint2 texelInPage = virtualTexel % pageSize;
    const uint pagesPerCascade = pagesPerAxis * pagesPerAxis;
    const uint pageTableIndex = useExplicitLayout
        ? (uint)_VSMUnityPageTableBase + virtualPage.y * pagesPerAxis + virtualPage.x
        : cascadeIndex * pagesPerCascade + virtualPage.y * pagesPerAxis + virtualPage.x;
    const uint encodedPhysicalPage = _VSMPrototypePageTable[pageTableIndex];
    if (!VividVSMPageTableIsRenderable(encodedPhysicalPage))
        return false;
    if ((_VSMPrototypePageMetadata[pageTableIndex].x & kVividVSMPageDeferred) != 0u)
        return false;
    if ((_VSMPrototypePageMetadata[pageTableIndex].x
            & (_VSMPrototypeCasterLayer == 0 ? kVividVSMPageDirty : kVividVSMPageDynamicDirty)) == 0u)
    {
        return false;
    }

    const uint2 physicalPage = VividVSMPageTableAddress(encodedPhysicalPage);
    physicalTexel = physicalPage * pageSize + texelInPage;
    return true;
}

// UE reversed-depth visibility: a single atomic max, no hidden-layer insertion.
void VividInsertVSMDepth(uint2 texel, uint depth)
{
    uint slice = _VSMPrototypeCasterLayer == 0
        ? VIVID_VSM_STATIC_DEPTH_SLICE : VIVID_VSM_FINAL_DEPTH_SLICE;
    InterlockedMax(_VSMPrototypePhysicalPage[uint3(texel, slice)], depth);
}

void VividWriteVSMDepth(float4 positionCS, uint cascadeIndex)
{
    uint2 physicalTexel;
    if (!VividTryResolveVSMPhysicalTexel(
            positionCS,
            cascadeIndex,
            physicalTexel))
        return;

    VividInsertVSMDepth(physicalTexel, asuint(saturate(positionCS.z)));
}

void VividWriteVSMDepth(float4 positionCS)
{
    // SV_Position is tile-local on the compatibility path, not virtual-map-local.
    positionCS.xy += _VSMRasterOrigin.xy;
    const uint boundResolution = (uint)max(
        _VSMUnityPagesPerAxis > 0 ? _VSMUnityVirtualResolution : _VSMPrototypeVirtualResolution,
        1);
    if (any(positionCS.xy >= (float)boundResolution))
        return;
    VividWriteVSMDepth(positionCS, (uint)_VSMProjectionIndex);
}
// Resolve a page-local texel using the request identity, independent of the DSV.
bool VividTryResolveVSMPagePhysicalTexel(
    float4 positionCS, uint virtualPageIndex, out uint2 physicalTexel)
{
    physicalTexel = 0u;
    uint encodedPage = _VSMPrototypePageTable[virtualPageIndex];
    if (!VividVSMPageTableIsRenderable(encodedPage))
        return false;
    if ((_VSMPrototypePageMetadata[virtualPageIndex].x & kVividVSMPageDeferred) != 0u)
        return false;
    if ((_VSMPrototypePageMetadata[virtualPageIndex].x
            & (_VSMPrototypeCasterLayer == 0 ? kVividVSMPageDirty : kVividVSMPageDynamicDirty)) == 0u)
        return false;
    physicalTexel = VividVSMPageTableAddress(encodedPage) * (uint)_VSMPrototypePageSize
        + (uint2)positionCS.xy;
    return true;
}

// Mip-aware window physical texel resolution for unified Directional + Point + Spot VSMs.
bool VividTryResolveVSMWindowPhysicalTexelAxis(float4 positionCS, uint originPage,
    uint2 extent, uint mipBase, uint axis, out uint2 physicalTexel)
{
    physicalTexel = 0u;
    uint pageSize = (uint)_VSMPrototypePageSize;
    if (any(positionCS.xy < 0.0) || any(positionCS.xy >= (float2)(extent * pageSize))) return false;
    uint2 localTexel = (uint2)positionCS.xy;
    uint2 pageOffset = localTexel / pageSize;
    uint localOrigin = originPage - mipBase;
    uint2 origin = uint2(localOrigin % axis, localOrigin / axis);
    if (any(origin + pageOffset >= axis)) return false;
    uint page = originPage + pageOffset.y * axis + pageOffset.x;
    if ((_VSMPrototypePageMetadata[page].x & (1u << 1u)) == 0u) return false;
    positionCS.xy = (float2)(localTexel % pageSize);
    return VividTryResolveVSMPagePhysicalTexel(positionCS, page, physicalTexel);
}

// A window can contain unmapped, clean or deferred holes. Resolve each
// fragment independently, after derivatives but before coverage and UAV writes.
bool VividTryResolveVSMWindowPhysicalTexel(float4 positionCS, uint originPage,
    uint2 extent, out uint2 physicalTexel)
{
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    uint perLevel = axis * axis;
    uint mipBase = (originPage / perLevel) * perLevel;
    return VividTryResolveVSMWindowPhysicalTexelAxis(positionCS, originPage, extent, mipBase, axis, physicalTexel);
}

void VividWriteVSMPageDepth(float4 positionCS, uint virtualPageIndex)
{
    uint2 physicalTexel;
    if (VividTryResolveVSMPagePhysicalTexel(positionCS, virtualPageIndex, physicalTexel))
        VividInsertVSMDepth(physicalTexel, asuint(saturate(positionCS.z)));
}
#else
void VividWriteVSMDepth(float4 positionCS, uint cascadeIndex)
{
}

void VividWriteVSMDepth(float4 positionCS)
{
}
#endif

#endif
