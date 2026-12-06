#ifndef VIVIDRP_LIGHT_GRID_COMMON_INCLUDED
#define VIVIDRP_LIGHT_GRID_COMMON_INCLUDED

// ============================================================================
// VividRP UE-Style Analytical Log-Z & Resident Local Light ABI (Shared HLSL)
// ============================================================================

#define VIVID_LOCAL_LIGHT_KIND_POINT 0u
#define VIVID_LOCAL_LIGHT_KIND_SPOT  1u
#define VIVID_LOCAL_LIGHT_KIND_BOX   2u
#define VIVID_LOCAL_LIGHT_KIND_TUBE  3u
#define VIVID_LOCAL_LIGHT_KIND_RECT  4u

#define VIVID_LOCAL_LIGHT_FLAG_KIND_MASK         0x7u
#define VIVID_LOCAL_LIGHT_FLAG_IS_AREA           (1u << 3)
#define VIVID_LOCAL_LIGHT_FLAG_ACTIVE            (1u << 4)
#define VIVID_LOCAL_LIGHT_FLAG_AFFECT_VOLUMETRIC (1u << 5)
#define VIVID_LOCAL_LIGHT_FLAG_CAST_SHADOWS      (1u << 6)
#define VIVID_LOCAL_LIGHT_FLAG_IS_DYNAMIC_ZONE   (1u << 7)
#define VIVID_LOCAL_LIGHT_FLAG_REGIR_ELIGIBLE    (1u << 8)
#define VIVID_LOCAL_LIGHT_FLAG_IS_PREVIEW_SCENE  (1u << 9)
#define VIVID_LOCAL_LIGHT_BUCKET_SHIFT           10u
#define VIVID_LOCAL_LIGHT_BUCKET_MASK            (0x3u << 10)

#define VIVID_LIGHT_BUCKET_SHADOWED_PUNCTUAL     0u
#define VIVID_LIGHT_BUCKET_SHADOWED_AREA         1u
#define VIVID_LIGHT_BUCKET_UNSHADOWED_PUNCTUAL   2u
#define VIVID_LIGHT_BUCKET_UNSHADOWED_AREA       3u

#define VIVID_LIGHT_GRID_MAX_LIGHTS_PER_CELL     255u
#define VIVID_LIGHT_GRID_MAX_PROBES_PER_CELL     16u
#define VIVID_LIGHT_GRID_MAX_COARSE_TILE_LIGHTS  1024u
#define VIVID_LIGHT_GRID_COARSE_THRESHOLD        64u

// Exact 64-byte match with VividRP.Runtime.Lighting.VividLocalLightCullGpuData
struct VividLocalLightCullGpuData
{
    float3 positionWS;
    float  range;

    float3 cullingCenterWS;
    float  cullingRadius;

    float4 rotationWS;

    float3 shapeParams;
    uint   typeAndFlags;

    uint GetKind() { return typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_KIND_MASK; }
    uint GetBucket() { return (typeAndFlags & VIVID_LOCAL_LIGHT_BUCKET_MASK) >> VIVID_LOCAL_LIGHT_BUCKET_SHIFT; }
    bool IsPoint() { return GetKind() == VIVID_LOCAL_LIGHT_KIND_POINT; }
    bool IsSpot() { return GetKind() == VIVID_LOCAL_LIGHT_KIND_SPOT; }
    bool IsBox() { return GetKind() == VIVID_LOCAL_LIGHT_KIND_BOX; }
    bool IsTube() { return GetKind() == VIVID_LOCAL_LIGHT_KIND_TUBE; }
    bool IsRect() { return GetKind() == VIVID_LOCAL_LIGHT_KIND_RECT; }
    bool IsArea() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_IS_AREA) != 0u; }
    bool IsPunctual() { return !IsArea(); }
    bool IsActive() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_ACTIVE) != 0u; }
    bool AffectsVolumetric() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_AFFECT_VOLUMETRIC) != 0u; }
    bool CastsShadows() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_CAST_SHADOWS) != 0u; }
    bool IsDynamicZone() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_IS_DYNAMIC_ZONE) != 0u; }
    bool IsReGIREligible() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_REGIR_ELIGIBLE) != 0u; }
};

// Exact 128-byte match with VividRP.Runtime.Lighting.VividLocalLightShadingGpuData
struct VividLocalLightShadingGpuData
{
    float3 positionWS;
    float  range;

    float3 color;
    uint   typeAndFlags;

    float3 directionWS;
    float  rangeAttenuationScale;

    float3 rightWS;
    float  rangeAttenuationBias;

    float3 upWS;
    float  shadowStrength;

    float4 shapeParams;

    float  volumetricDimmer;
    float  volumetricShadowDimmer;
    float  volumetricFadeDistance;
    uint   renderingLayerMask;

    float  power;
    float  indirectMultiplier;
    float  spotConeAxisScale;
    uint   reserved;

    uint GetKind() { return typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_KIND_MASK; }
    uint GetBucket() { return (typeAndFlags & VIVID_LOCAL_LIGHT_BUCKET_MASK) >> VIVID_LOCAL_LIGHT_BUCKET_SHIFT; }
    bool IsPoint() { return GetKind() == VIVID_LOCAL_LIGHT_KIND_POINT; }
    bool IsSpot() { return GetKind() == VIVID_LOCAL_LIGHT_KIND_SPOT; }
    bool IsBox() { return GetKind() == VIVID_LOCAL_LIGHT_KIND_BOX; }
    bool IsTube() { return GetKind() == VIVID_LOCAL_LIGHT_KIND_TUBE; }
    bool IsRect() { return GetKind() == VIVID_LOCAL_LIGHT_KIND_RECT; }
    bool IsArea() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_IS_AREA) != 0u; }
    bool IsPunctual() { return !IsArea(); }
    bool IsActive() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_ACTIVE) != 0u; }
    bool AffectsVolumetric() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_AFFECT_VOLUMETRIC) != 0u; }
    bool CastsShadows() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_CAST_SHADOWS) != 0u; }
    bool IsDynamicZone() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_IS_DYNAMIC_ZONE) != 0u; }
    bool IsReGIREligible() { return (typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_REGIR_ELIGIBLE) != 0u; }
};

uint VividGetLocalLightKind(uint typeAndFlags)
{
    return typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_KIND_MASK;
}

uint VividGetLocalLightBucket(uint typeAndFlags)
{
    return (typeAndFlags & VIVID_LOCAL_LIGHT_BUCKET_MASK) >> VIVID_LOCAL_LIGHT_BUCKET_SHIFT;
}

// UE-style analytical Log-Z slice index.
// zParams = (X, Y, Z, 1/Z), where:
//   X = (exp2(E) - 1) / (far - near)
//   Y = 1 - near * X
//   Z = sliceCount / E
// For orthographic cameras (isOrthographic != 0), uses uniform linear Z slicing.
uint VividComputeLightGridZSlice(
    float linearViewZ,
    float4 zParams,
    float nearClip,
    float farClip,
    uint sliceCount,
    uint isOrthographic)
{
    if (sliceCount <= 1u)
        return 0u;

    float clampedZ = clamp(linearViewZ, nearClip, farClip);
    float sliceF;
    if (isOrthographic != 0u)
    {
        float t = saturate((clampedZ - nearClip) / max(farClip - nearClip, 1e-4f));
        sliceF = t * (float)sliceCount;
    }
    else
    {
        sliceF = log2(max(clampedZ * zParams.x + zParams.y, 1.0f)) * zParams.z;
    }

    return min((uint)max((int)floor(sliceF), 0), sliceCount - 1u);
}

// Exact analytical inverse of VividComputeLightGridZSlice for slice boundary i in [0 .. sliceCount].
float VividComputeLightGridSliceZ(
    uint sliceBoundaryIndex,
    float4 zParams,
    float nearClip,
    float farClip,
    uint sliceCount,
    uint isOrthographic)
{
    if (sliceBoundaryIndex == 0u)
        return nearClip;
    if (sliceBoundaryIndex >= sliceCount)
        return farClip;

    if (isOrthographic != 0u)
    {
        return lerp(nearClip, farClip, (float)sliceBoundaryIndex / max((float)sliceCount, 1.0f));
    }

    float z = (exp2((float)sliceBoundaryIndex * zParams.w) - zParams.y) / max(zParams.x, 1e-8f);
    return clamp(z, nearClip, farClip);
}

uint VividFlattenLightGridCellIndex(uint2 tileCoord, uint sliceIndex, uint tileCountX, uint tileCountY)
{
    return (sliceIndex * tileCountY + tileCoord.y) * tileCountX + tileCoord.x;
}

uint VividPackLightCellCounts(uint sp, uint sa, uint up, uint ua)
{
    return (sp & 0xFFu)
        | ((sa & 0xFFu) << 8u)
        | ((up & 0xFFu) << 16u)
        | ((ua & 0xFFu) << 24u);
}

void VividUnpackLightCellCounts(uint packedCounts, out uint sp, out uint sa, out uint up, out uint ua)
{
    sp = packedCounts & 0xFFu;
    sa = (packedCounts >> 8u) & 0xFFu;
    up = (packedCounts >> 16u) & 0xFFu;
    ua = (packedCounts >> 24u) & 0xFFu;
}

void VividUnpackQuaternionBasis(float4 q, out float3 rightAxis, out float3 upAxis, out float3 forwardAxis)
{
    float x2 = q.x + q.x;
    float y2 = q.y + q.y;
    float z2 = q.z + q.z;

    float xx = q.x * x2;
    float yy = q.y * y2;
    float zz = q.z * z2;
    float xy = q.x * y2;
    float xz = q.x * z2;
    float yz = q.y * z2;
    float wx = q.w * x2;
    float wy = q.w * y2;
    float wz = q.w * z2;

    rightAxis   = float3(1.0f - (yy + zz), xy + wz, xz - wy);
    upAxis      = float3(xy - wz, 1.0f - (xx + zz), yz + wx);
    forwardAxis = float3(xz + wy, yz - wx, 1.0f - (xx + yy));
}

#endif
