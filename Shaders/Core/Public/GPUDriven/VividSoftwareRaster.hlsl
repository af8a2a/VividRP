#ifndef VIVID_SOFTWARE_RASTER_INCLUDED
#define VIVID_SOFTWARE_RASTER_INCLUDED

// Micro-polygon compute software rasterizer helpers (SM 5.0+ 32-bit atomics).
// Designed for small opaque fixed-function meshlets that do not cross near/far clip planes.
// Uses Reversed-Z (1 = near, 0 = far) so unsigned 32-bit InterlockedMax selects the closest depth.

static const uint VIVID_SW_RASTER_TRI_BITS = 7u;
static const uint VIVID_SW_RASTER_TRI_MASK = (1u << VIVID_SW_RASTER_TRI_BITS) - 1u;
static const uint VIVID_SW_RASTER_MASKED_QUEUE_BIT = 0x80000000u;
static const int VIVID_SW_RASTER_MAX_TRI_EXTENT = 128;

uint VividPackSwVisibility32(const uint requestIndex, const uint triangleIndex, const bool isMaskedQueue)
{
    const uint packed = ((requestIndex + 1u) << VIVID_SW_RASTER_TRI_BITS) | (triangleIndex & VIVID_SW_RASTER_TRI_MASK);
    return isMaskedQueue ? (packed | VIVID_SW_RASTER_MASKED_QUEUE_BIT) : packed;
}

uint VividPackSwVisibility32(const uint requestIndex, const uint triangleIndex)
{
    return VividPackSwVisibility32(requestIndex, triangleIndex, false);
}

void VividUnpackSwVisibility32(
    const uint packedVis,
    out bool isMaskedQueue,
    out uint requestIndex,
    out uint triangleIndex)
{
    isMaskedQueue = (packedVis & VIVID_SW_RASTER_MASKED_QUEUE_BIT) != 0u;
    const uint unmasked = packedVis & ~VIVID_SW_RASTER_MASKED_QUEUE_BIT;
    requestIndex = (unmasked >> VIVID_SW_RASTER_TRI_BITS) - 1u;
    triangleIndex = unmasked & VIVID_SW_RASTER_TRI_MASK;
}

void VividUnpackSwVisibility32(const uint packedVis, out uint requestIndex, out uint triangleIndex)
{
    bool unusedIsMasked;
    VividUnpackSwVisibility32(packedVis, unusedIsMasked, requestIndex, triangleIndex);
}

#if defined(VIVID_INSTANCE_FRUSTUM_CULL_INCLUDED)
bool VividIsSwRasterClusterSmallEnough(
    const VividInstanceCullBounds bounds,
    const float4x4 viewProjection,
    const float2 viewportSize,
    const float maxClusterPixels)
{
    if (maxClusterPixels <= 0.0f
        || !bounds.Valid
        || !all(isfinite(viewportSize))
        || any(viewportSize < 1.0f))
    {
        return false;
    }

    const float4 centerCS = mul(viewProjection, float4(bounds.CenterWS, 1.0f));
    const float4 axisX = mul(viewProjection, float4(bounds.AxisX, 0.0f));
    const float4 axisY = mul(viewProjection, float4(bounds.AxisY, 0.0f));
    const float4 axisZ = mul(viewProjection, float4(bounds.AxisZ, 0.0f));

    float2 minPx = viewportSize;
    float2 maxPx = 0.0f;

    [unroll]
    for (uint cornerIndex = 0u; cornerIndex < 8u; ++cornerIndex)
    {
        const float sx = (cornerIndex & 1u) != 0u ? 1.0f : -1.0f;
        const float sy = (cornerIndex & 2u) != 0u ? 1.0f : -1.0f;
        const float sz = (cornerIndex & 4u) != 0u ? 1.0f : -1.0f;
        const float4 clip = centerCS + sx * axisX + sy * axisY + sz * axisZ;

        // Require all 8 affine box corners strictly inside near/far clip range so
        // compute software rasterization never needs near-plane polygon clipping.
        if (clip.w <= 1e-4f || clip.z <= 0.0f || clip.z >= clip.w)
            return false;

        float2 ndc = clip.xy / clip.w;
        #if UNITY_UV_STARTS_AT_TOP
        ndc.y = -ndc.y;
        #endif
        const float2 px = (ndc * 0.5f + 0.5f) * viewportSize;
        minPx = min(minPx, px);
        maxPx = max(maxPx, px);
    }

    const float2 span = maxPx - minPx;
    return max(span.x, span.y) <= maxClusterPixels;
}

bool VividIsSwRasterEligible(
    const VividInstanceCullBounds bounds,
    const uint rasterBinIndex,
    const float wpoPadWS,
    const float4x4 viewProjection,
    const float2 viewportSize,
    const float maxClusterPixels)
{
    // Route opaque fixed-function bins (Default, CullFront, CullOff, CullFront|CullOff)
    // without active WPO displacement padding.
    if (wpoPadWS > 0.0f || rasterBinIndex >= VIVIDRENDERERLISTID_ALPHA_TEST)
        return false;

    return VividIsSwRasterClusterSmallEnough(
        bounds,
        viewProjection,
        viewportSize,
        maxClusterPixels);
}

bool VividIsSwMaskedRasterEligible(
    const VividInstanceCullBounds bounds,
    const uint materialIndex,
    const uint rasterBinIndex,
    const float wpoPadWS,
    const float4x4 viewProjection,
    const float2 viewportSize,
    const float maxClusterPixels)
{
    // Route masked (AlphaClip) micro-polygon clusters without active WPO displacement:
    //   1) Fixed-function AlphaTest bins (4..7), or
    //   2) Single-shell AlphaClip programmable Slabs (e.g. FoliageSlab beyond WpoDisableDistance).
    if (wpoPadWS > 0.0f)
        return false;

    const bool fixedFunctionAlphaTest =
        rasterBinIndex >= VIVIDRENDERERLISTID_ALPHA_TEST
        && rasterBinIndex < VIVIDRENDERERLISTID_COUNT;
    const bool slabStaticMaskedFallback =
        VividMaterialAllowsStaticMaskedSwFallback(materialIndex, wpoPadWS);
    if (!fixedFunctionAlphaTest && !slabStaticMaskedFallback)
        return false;

    return VividIsSwRasterClusterSmallEnough(
        bounds,
        viewProjection,
        viewportSize,
        maxClusterPixels);
}
#endif

bool VividSwIsTopLeftEdge(const float2 a, const float2 b)
{
    // In +Y-down screen space with positive signed area (det > 0),
    // top edges go right (dy == 0 && dx > 0) and left edges go up (dy < 0).
    return (b.y < a.y) || (b.y == a.y && b.x > a.x);
}

bool VividSwSetupTriangle(
    float3 v0,
    float3 v1,
    float3 v2,
    const uint cullMode, // 0 = Back, 1 = Front, 2 = Off
    const float projectionFlipSign,
    const int2 viewportSize,
    out float3 outV0,
    out float3 outV1,
    out float3 outV2,
    out float outInvDet,
    out int2 outMinPx,
    out int2 outMaxPx,
    out bool outSwappedV1V2)
{
    outV0 = v0;
    outV1 = v1;
    outV2 = v2;
    outInvDet = 0.0f;
    outMinPx = int2(0, 0);
    outMaxPx = int2(-1, -1);
    outSwappedV1V2 = false;

    float det = (v1.x - v0.x) * (v2.y - v0.y) - (v1.y - v0.y) * (v2.x - v0.x);
    if (!isfinite(det) || abs(det) <= 1e-6f)
        return false;

    const float orientedDet = det * projectionFlipSign;
    if (cullMode == 0u && orientedDet <= 0.0f)
        return false;
    if (cullMode == 1u && orientedDet >= 0.0f)
        return false;

    // Normalize to positive signed area (det > 0) so edge equations & top-left rule are uniform.
    if (det < 0.0f)
    {
        const float3 tmp = v1;
        v1 = v2;
        v2 = tmp;
        det = -det;
        outSwappedV1V2 = true;
    }

    const float2 minF = min(v0.xy, min(v1.xy, v2.xy));
    const float2 maxF = max(v0.xy, max(v1.xy, v2.xy));
    if (!all(isfinite(minF)) || !all(isfinite(maxF)))
        return false;

    const int2 minPx = max(int2(0, 0), (int2)ceil(minF - 0.5f));
    const int2 maxPx = min(viewportSize - 1, (int2)floor(maxF - 0.5f));
    if (minPx.x > maxPx.x || minPx.y > maxPx.y)
        return false;

    const int2 extent = maxPx - minPx + 1;
    if (extent.x > VIVID_SW_RASTER_MAX_TRI_EXTENT || extent.y > VIVID_SW_RASTER_MAX_TRI_EXTENT)
        return false;

    outV0 = v0;
    outV1 = v1;
    outV2 = v2;
    outInvDet = rcp(det);
    outMinPx = minPx;
    outMaxPx = maxPx;
    return true;
}

bool VividSwSetupTriangle(
    float3 v0,
    float3 v1,
    float3 v2,
    const uint cullMode,
    const float projectionFlipSign,
    const int2 viewportSize,
    out float3 outV0,
    out float3 outV1,
    out float3 outV2,
    out float outInvDet,
    out int2 outMinPx,
    out int2 outMaxPx)
{
    bool unusedSwapped;
    return VividSwSetupTriangle(
        v0,
        v1,
        v2,
        cullMode,
        projectionFlipSign,
        viewportSize,
        outV0,
        outV1,
        outV2,
        outInvDet,
        outMinPx,
        outMaxPx,
        unusedSwapped);
}

#endif
